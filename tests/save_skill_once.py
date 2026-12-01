"""Gọi save_skill (server.py thật; COM / mcp giả như test_save_skill.py) MỘT lần cho tests\\ui_send_fail_ai.ps1 (S10: save_skill chỉ ghi bản nháp, không đụng agy-home / codex-home).
python -I -B tests\\save_skill_once.py <tên>   (đặt CAD_CLAUDE_SKILL_DRAFTS = <Home>\\skill-nhap). In 'OK' + mã thoát 0 nếu lưu được."""
import importlib.util
import os
import sys
import types
from unittest import mock

sys.stdout.reconfigure(encoding="utf-8", errors="replace")
for m in ("pythoncom", "win32com", "win32com.client", "win32gui", "win32ui", "PIL", "PIL.Image", "mcp", "mcp.server", "mcp.server.mcpserver"):
    sys.modules[m] = mock.MagicMock()
sys.modules["win32com"].client = sys.modules["win32com.client"]
sys.modules["pythoncom"].com_error = type("ComError", (Exception,), {})
sys.modules["win32com.client"].DispatchBaseClass = type("DispatchBaseClass", (), {})
sys.modules["mcp.server.mcpserver"].MCPServer.return_value.tool.return_value = lambda f: f  # tool vẫn là hàm
sys.modules["mcp.server.mcpserver.exceptions"] = types.SimpleNamespace(ToolError=type("ToolError", (Exception,), {}))
spec = importlib.util.spec_from_file_location("server_under_test", os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "server.py"))
s = importlib.util.module_from_spec(spec)
spec.loader.exec_module(s)
s.save_skill(sys.argv[1], "Bản nháp thử.", "# Thử\n\nBước 1\n")
print("OK")
