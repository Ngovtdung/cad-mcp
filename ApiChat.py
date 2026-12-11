"""One palette turn. Credentials arrive on a private pipe and never enter MCP."""
import asyncio
import http.client
import json
import os
import sys

ROUTES = {
    "gemini-api": ("generativelanguage.googleapis.com", "/v1beta/openai/chat/completions"),
    "deepseek": ("api.deepseek.com", "/chat/completions"),
    "openrouter": ("openrouter.ai", "/api/v1/chat/completions"),
}
# Only typed drawing operations. Never execute shell, Python or command strings.
TOOLS = frozenset("""info list_entities get_entity list_blocks line circle polyline text
    arc rectangle mtext ellipse dim_aligned dim_radial hatch insert_block create_block
    set_props move copy rotate scale mirror offset array_rect array_polar layer auto_dim
    load_skill""".split())
LIMIT = 8 * 1024 * 1024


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


async def chat(session, config, blocks, request=completion):
    catalog = await session.list_tools()
    tools = [{"type": "function", "function": {"name": t.name, "description": t.description,
              "parameters": t.input_schema}} for t in catalog.tools if t.name in TOOLS]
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
    messages = [{"role": "system", "content": config["system"]}, {"role": "user", "content": content}]
    for _ in range(16):
        reply = await asyncio.to_thread(request, config["provider"], config["key"],
                                        {"model": config["model"], "messages": messages, "tools": tools})
        calls = reply.get("tool_calls")
        if not calls:
            answer = reply.get("content")
            if not isinstance(answer, str) or not answer.strip():
                raise ProviderError("Nhà cung cấp trả về nội dung trống.")
            return answer.replace(config["key"], "[đã ẩn]")
        if len(calls) > 16 or any(c["function"]["name"] not in names for c in calls):
            raise ProviderError("Đã chặn yêu cầu công cụ ngoài danh sách AutoCAD.")
        messages.append(reply)
        for call in calls:
            fn = call["function"]
            args = json.loads(fn["arguments"])
            if not isinstance(args, dict):
                raise ValueError("arguments")
            result = await session.call_tool(fn["name"], args, read_timeout_seconds=90)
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
