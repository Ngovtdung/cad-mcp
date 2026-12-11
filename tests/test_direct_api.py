"""Offline transport tests, including tool discovery through the bundled MCP server."""
import asyncio
import contextlib
import importlib.util
import io
import json
import os
from pathlib import Path
import sys
from unittest.mock import patch

root = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location("api_chat", root / "ApiChat.py")
api = importlib.util.module_from_spec(spec)
spec.loader.exec_module(api)
secret = "synthetic-credential-for-tests"

class Connection:
    status = 200
    def __init__(self, host, timeout):
        self.host = host
    def request(self, method, path, data, headers):
        assert (self.host, path) == expected
        assert headers["Authorization"] == "Bearer " + secret and secret.encode() not in data
        assert method == "POST"
    def getresponse(self):
        return self
    def read(self, size):
        assert self.status == 200, "error body must never be read"
        return json.dumps({"choices": [{"message": {"content": secret}}]}).encode()
    def close(self):
        pass

for provider, expected in api.ROUTES.items():
    with patch.object(api.http.client, "HTTPSConnection", Connection):
        for Connection.status in (200, 302, 401, 429, 500):
            try:
                api.completion(provider, secret, {})
                assert Connection.status == 200
            except api.ProviderError as err:
                assert str(err) == "HTTP " + str(Connection.status)

async def integration():
    from mcp import ClientSession, StdioServerParameters, stdio_client
    params = StdioServerParameters(command=sys.executable, args=["-I", str(root / "server.py")])
    with open(os.devnull, "w") as quiet:
        async with stdio_client(params, errlog=quiet) as (r, w):
            async with ClientSession(r, w) as session:
                await session.initialize()
                catalog = {t.name for t in (await session.list_tools()).tools}
                assert {"info", "line", "circle"} <= catalog
                assert not {"command", "run_python"} & catalog
                for name in ("command", "run_python"):
                    blocked = await session.call_tool(name, {})
                    assert blocked.is_error
                def fake(provider, key, data):
                    listed = {t["function"]["name"] for t in data["tools"]}
                    assert "circle" in listed and not {"command", "run_python"} & listed
                    assert secret not in json.dumps(data)
                    return {"content": "reply " + key}
                config = dict(provider="deepseek", key=secret, model="unused", system="test")
                blocks = [{"type":"text", "text":"test"}]
                assert await api.chat(session, config, blocks, fake) == "reply [đã ẩn]"
                def tool_round(provider, key, data):
                    if data["messages"][-1]["role"] == "tool":
                        assert data["messages"][-1]["content"]
                        return {"content": "ok"}
                    return {"role": "assistant", "tool_calls": [{"id": "1", "type": "function",
                            "function": {"name": "load_skill", "arguments": '{"name":"nonexistent"}'}}]}
                assert await api.chat(session, config, blocks, tool_round) == "ok"
                assert "summarize_handles" in catalog
                from unittest.mock import AsyncMock
                from types import SimpleNamespace
                handles = [format(i, "X") for i in range(1, 208)]
                counts = {"entities":207, "block_references":{"BRACKET":12}}
                cad = AsyncMock()
                cad.call_tool.return_value = SimpleNamespace(is_error=False, content=[SimpleNamespace(text=json.dumps(counts))])
                active = dict(config, question="đếm xem đúng số lượng chưa?", handles=",".join(handles), selection_count=207)
                reply = await api.chat(cad, active, [{"type":"text","text":"Trích 5 tin cũ: chọn 154 đối tượng"}], None)
                assert "207/207" in reply and "BRACKET × 12" in reply and "154" not in reply
                cad.call_tool.assert_awaited_once_with("summarize_handles", {"handles":handles}, read_timeout_seconds=90)
                cad.list_tools.assert_not_awaited()
                rounds = 0
                def loop_then_answer(provider, key, data):
                    nonlocal rounds
                    rounds += 1
                    if "tools" not in data:
                        return {"content":"partial findings"}
                    return {"role":"assistant","tool_calls":[{"id":str(rounds),"type":"function",
                            "function":{"name":"load_skill","arguments":'{"name":"nonexistent"}'}}]}
                assert await api.chat(session, config, blocks, loop_then_answer) == "partial findings"
                assert rounds == 17
                marker = '<｜DSML｜tool_calls><｜DSML｜invoke name="run_python">'
                steps = 0
                def malformed_then_text(provider, key, data):
                    nonlocal steps
                    steps += 1
                    if "tools" in data:
                        return {"content":marker}
                    return {"content":"Cần bảng kê để đối chiếu 205 đối tượng."}
                comparison = dict(active, question="đối chiếu với bản vẽ xem đúng số lượng không?",
                                  handles=",".join(handles[:205]), selection_count=205)
                cad.reset_mock()
                cad.list_tools.return_value = await session.list_tools()
                cad.call_tool.return_value = SimpleNamespace(is_error=False, content=[
                    SimpleNamespace(type="text", text='{"entities":205,"types":{"AcDbPolyline":205}}')])
                answer = await api.chat(cad, comparison, blocks, malformed_then_text)
                assert steps == 3 and "205" in answer and "DSML" not in answer
                cad.call_tool.assert_awaited_once_with("summarize_handles", {"handles":handles[:205]}, read_timeout_seconds=90)
                try:
                    await api.chat(session, config, blocks, lambda *args: {"content":marker})
                except api.ProviderError as err:
                    assert "DSML" not in str(err)
                else:
                    raise AssertionError("displayed internal tool markup")
                attempts = 0
                def retry_batch(provider, key, data):
                    nonlocal attempts
                    attempts += 1
                    if attempts == 1:
                        return {"tool_calls": [{"function": {"name": "get_entity"}}] * 207}
                    if attempts == 2:
                        assert "16" in data["messages"][-1]["content"]
                        return {"role":"assistant", "tool_calls":[{"id":"retry", "type":"function",
                                "function":{"name":"mcp__autocad__load_skill", "arguments":'{"name":"nonexistent"}'}}]}
                    assert data["messages"][-1]["role"] == "tool"
                    return {"content":"recovered"}
                assert await api.chat(session, config, blocks, retry_batch) == "recovered"
                def forbidden(*args):
                    return {"tool_calls": [{"function": {"name": "run_python"}}]}
                try:
                    await api.chat(session, config, blocks, forbidden)
                except api.ProviderError:
                    pass
                else:
                    raise AssertionError("unexpected tool dispatch")

asyncio.run(integration())
print("PASS: fixed routes, header-only key, redirects and HTTP errors, real MCP discovery, echo masking, tool allowlist")
