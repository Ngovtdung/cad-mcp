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
