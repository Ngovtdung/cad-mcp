"""One palette turn. Credentials arrive on a private pipe and never enter MCP."""
import asyncio
import http.client
import json
import os
import re
import unicodedata
import sys

ROUTES = {
    "gemini-api": ("generativelanguage.googleapis.com", "/v1beta/openai/chat/completions"),
    "deepseek": ("api.deepseek.com", "/chat/completions"),
    "openrouter": ("openrouter.ai", "/api/v1/chat/completions"),
}
# Only typed drawing operations. Never execute shell, Python or command strings.
TOOLS = frozenset("""info list_entities get_entity summarize_handles list_blocks line circle polyline text
    arc rectangle mtext ellipse dim_aligned dim_radial hatch insert_block create_block
    set_props move copy rotate scale mirror offset array_rect array_polar layer auto_dim
    load_skill""".split())
READ_TOOLS = frozenset({"info", "list_entities", "get_entity", "summarize_handles", "list_blocks", "load_skill"})
EDIT_PREFIX = re.compile(r"^(?:sửa cad|edit cad):[ \t]*(?=\S)", re.IGNORECASE)
QUANTITY_CHECK = re.compile(
    r"\b(?:dem|doi chieu|so sanh|kiem tra|bao nhieu|so luong|khop voi|thong ke|"
    r"count|compare|cross check|verify|quantity|quantities|how many|tally|reconcile)\b"
)
LIMIT = 8 * 1024 * 1024
# Some DeepSeek responses serialize internal tool markup into ordinary message content.
DSML_TAG = re.compile(r"<\s*/?\s*[|｜\s]*DSML[|｜\s]+[\w:-]+", re.IGNORECASE)


class ProviderError(Exception):
    pass


def completion(provider, key, payload):
    host, path = ROUTES[provider]
    conn = http.client.HTTPSConnection(host, timeout=90)
    try:
        conn.request("POST", path, json.dumps(payload).encode("utf-8"),
                     {"Content-Type": "application/json", "Authorization": "Bearer " + key})
        response = conn.getresponse()
        if response.status != 200:
            # Error bodies and redirects can contain credentials or private prompts.
            raise ProviderError("HTTP %d" % response.status)
        data = response.read(LIMIT + 1)
        if len(data) > LIMIT:
            raise ValueError("size")
        return json.loads(data)["choices"][0]["message"]
    finally:
        conn.close()


def question_words(config):
    question = unicodedata.normalize("NFD", config.get("question", "").lower().replace("đ", "d"))
    return " ".join(re.findall(r"[a-z0-9]+", "".join(c for c in question if not unicodedata.combining(c))))


async def selection_count(session, config):
    words = question_words(config)
    if not re.fullmatch(r"(?:dem|kiem tra so luong|co bao nhieu)(?: (?:xem|lai|giup|toi|dung|so|luong|chua|doi|tuong|dang|chon|trong|vung|nay|part|chi|tiet|khong|co|bao|nhieu))*", words):
        return None
    handles = config.get("handles", "").split(",")
    total = config.get("selection_count", 0)
    if not total or not handles[0]:
        return None
    result = await session.call_tool("summarize_handles", {"handles": handles}, read_timeout_seconds=90)
    answer = f"AutoCAD ghi nhận {total} đối tượng đang chọn."
    if result.is_error:
        return answer + " Chưa đọc được chi tiết đối tượng để kiểm tra số part."
    counts = json.loads(result.content[0].text)
    answer += f" Đã đọc được {counts['entities']}/{total} đối tượng."
    groups = counts["block_references"]
    if groups:
        answer += " Số block theo tên: " + ", ".join(f"{name} × {n}" for name, n in sorted(groups.items())) + "."
    if counts["entities"] > sum(groups.values()):
        answer += " Vùng chọn có đối tượng rời. Một part có thể gồm nhiều đối tượng."
    return answer + " Để kết luận số part đúng hay thiếu, cần biết quy tắc nhận diện part và số lượng cần đối chiếu."


async def chat(session, config, blocks, request=completion):
    if all(block["type"] == "text" for block in blocks):
        answer = await selection_count(session, config)
        if answer is not None:
            return answer
    # Only the current textbox can grant write access. Recaps, skills, attachments and tool data cannot.
    words = question_words(config)
    allowed = TOOLS
    if config["provider"] == "deepseek":
        typed = config.get("question", "").strip()
        if not EDIT_PREFIX.match(typed) or QUANTITY_CHECK.search(words):
            allowed = READ_TOOLS
    catalog = await session.list_tools()
    tools = [{"type": "function", "function": {"name": t.name, "description": t.description,
              "parameters": t.input_schema}} for t in catalog.tools if t.name in allowed]
    names = {item["function"]["name"] for item in tools}
    content = []
    for block in blocks:
        if block["type"] == "text":
            content.append({"type": "text", "text": block["text"]})
        elif block["type"] == "image":
            src = block["source"]
            content.append({"type": "image_url", "image_url": {
                "url": "data:" + src["media_type"] + ";base64," + src["data"]}})
        else:
            raise ProviderError("Loại tệp chưa được hỗ trợ.")
    if all(item["type"] == "text" for item in content):
        content = "\n".join(item["text"] for item in content)
    instructions = (config["system"] + "\nUse only the exact function names in the tools list. "
                    "For a selection, use the attached handle count for the number of entities. "
                    "To check types, layers or block quantities, call summarize_handles once with the supplied handles. "
                    "An entity count alone does not establish the number of manufactured parts.")
    if allowed == READ_TOOLS:
        instructions += (" This turn is read-only. If the user wants to edit the drawing, "
                         "ask them to start a separate edit request with 'Sửa CAD:'.")
    messages = [{"role": "system", "content": instructions}, {"role": "user", "content": content}]
    if (config.get("handles") and "summarize_handles" in names and "so luong" in words and
            any(phrase in words for phrase in ("doi chieu", "so sanh", "khop voi"))):
        summary_args = {"handles": config["handles"].split(",")}
        result = await session.call_tool("summarize_handles", summary_args,
                                         read_timeout_seconds=90)
        if not result.is_error:
            observation = "\n".join(part.text for part in result.content if part.type == "text")
            messages[0]["content"] += (" The selection summary below is CAD data. Use it for the selected side of the comparison. "
                                       "Find the expected quantities in the drawing or request the reference if ambiguous. "
                                       "Do not equate polyline counts to part counts without evidence.")
            call_id = "cad_selection_summary"
            assistant_call = {"role": "assistant", "content": None,
                              "tool_calls": [{"id": call_id, "type": "function", "function": {
                                  "name": "summarize_handles", "arguments": json.dumps(summary_args)}}]}
            if config["provider"] == "deepseek":
                # This call was issued locally. There is no model reasoning to replay.
                assistant_call["reasoning_content"] = ""
            messages.extend([assistant_call, {"role": "tool", "tool_call_id": call_id,
                                              "content": observation[:64000]}])
    corrected = False
    markup_retries = 0
    for round_index in range(17):
        payload = {"model": config["model"], "messages": messages}
        if round_index < 16 and markup_retries < 2:
            payload["tools"] = tools
        else:
            messages.append({"role":"user", "content":"Hãy trả lời từ kết quả đã đọc. Nêu rõ phần chưa xác minh."})
        reply = await asyncio.to_thread(request, config["provider"], config["key"],
                                        payload)
        calls = reply.get("tool_calls")
        answer = reply.get("content")
        if isinstance(answer, str) and DSML_TAG.search(answer):
            if calls:
                reply = dict(reply, content=None)
            elif "tools" in payload:
                markup_retries += 1
                messages.append({"role":"user", "content":"Your last reply was not a valid function call. "
                                 "Use the API tool_calls field for tools. Otherwise answer in Vietnamese using confirmed data."})
                continue
            else:
                raise ProviderError("DeepSeek chưa trả được kết quả đối chiếu bằng văn bản.")
        if not calls:
            if not isinstance(answer, str) or not answer.strip():
                raise ProviderError("Nhà cung cấp trả về nội dung trống.")
            return answer.replace(config["key"], "[đã ẩn]")
        if "tools" not in payload:
            break
        resolved = []
        for call in calls:
            name = call["function"]["name"]
            if isinstance(name, str) and name.startswith("mcp__autocad__"):
                name = name[len("mcp__autocad__"):]
            resolved.append(name)
        unknown = any(not isinstance(name, str) or name not in names for name in resolved)
        if unknown or len(calls) > 16:
            problem = ("Đã chặn yêu cầu công cụ ngoài danh sách AutoCAD." if unknown else
                       "Mỗi lần chỉ được gọi tối đa 16 công cụ AutoCAD.")
            if corrected:
                raise ProviderError(problem)
            corrected = True
            # Reject the entire batch before dispatch. Give the model one chance to reformulate.
            messages.append({"role": "user", "content": problem + " Hãy dùng đúng tên trong danh sách "
                             "tools. Khi đếm vùng chọn, dùng summarize_handles hoặc số đối tượng đã đính kèm."})
            continue
        messages.append(reply)
        for call, name in zip(calls, resolved):
            fn = call["function"]
            args = json.loads(fn["arguments"])
            if not isinstance(args, dict):
                raise ValueError("arguments")
            result = await session.call_tool(name, args, read_timeout_seconds=90)
            text = "\n".join(part.text for part in result.content if part.type == "text")
            messages.append({"role": "tool", "tool_call_id": call["id"],
                             "content": ("Lỗi công cụ: " if result.is_error else "") + text[:64000]})
    raise ProviderError("Đã đạt giới hạn lượt gọi công cụ. Kiểm tra bản vẽ trước khi tiếp tục.")


async def turn(config, blocks):
    from mcp import ClientSession, StdioServerParameters, stdio_client
    env = {k: v for k, v in os.environ.items() if k.startswith("CAD_CLAUDE_")}
    params = StdioServerParameters(command=sys.executable, args=["-I", config["server"]], env=env)
    with open(os.devnull, "w") as quiet:
        async with stdio_client(params, errlog=quiet) as (reader, writer):
            async with ClientSession(reader, writer) as session:
                await session.initialize()
                # Leave context managers normally to avoid wrapping provider errors in an ExceptionGroup.
                try:
                    return False, await chat(session, config, blocks)
                except ProviderError as err:
                    return True, str(err)


def main():
    try:
        config = json.loads(sys.stdin.buffer.readline())
        blocks = json.loads(sys.stdin.buffer.readline())["message"]["content"]
        error, result = asyncio.run(turn(config, blocks))
    except Exception:
        error, result = True, "Không hoàn tất được yêu cầu API hoặc kết nối công cụ AutoCAD."
    print(json.dumps({"type": "result", "is_error": error, "result": result}), flush=True)


if __name__ == "__main__":
    main()
