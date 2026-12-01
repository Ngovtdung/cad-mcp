"""S12 (spec-skills-shared §8): mô tả skill độc không tiêm được khoá vào config.toml của Codex.
AttachTests.exe (run-tests.cmd) ghi codex-inj-<i>.toml + .txt (CodexConfig với mô tả chứa TOML giả, U+2028, U+0085) vào thư mục fixtures; ở đây parse bằng tomllib.
Chạy SAU tests\\run-tests.cmd:  python -I -B tests\\test_codex_config_toml.py [thư mục fixtures]"""
import glob
import os
import sys
import tempfile
import tomllib

sys.stdout.reconfigure(encoding="utf-8", errors="replace")
fx = sys.argv[1] if len(sys.argv) > 1 else os.path.join(tempfile.gettempdir(), "cad-mcp-test", "fixtures")
n = fail = 0


def check(label, ok, detail=""):
    global n, fail
    n += 1
    if not ok:
        fail += 1
        print("FAIL", label, detail)


files = sorted(glob.glob(os.path.join(fx, "codex-inj-*.toml")))
check("có >= 3 tệp codex-inj-*.toml (chạy tests\\run-tests.cmd trước)", len(files) >= 3, fx)
for f in files:
    cfg = tomllib.loads(open(f, encoding="utf-8").read())
    txt = open(f[:-5] + ".txt", encoding="utf-8").read()
    b = os.path.basename(f)
    check(b + ": chỉ có server autocad", set(cfg["mcp_servers"]) == {"autocad"}, list(cfg["mcp_servers"]))
    check(b + ": features.shell_tool vẫn false", cfg["features"]["shell_tool"] is False, cfg["features"])
    check(b + ": developer_instructions kết thúc bằng chỉ mục đã lọc", cfg["developer_instructions"].endswith(txt))
    check(b + ": approval_policy / sandbox_mode không đổi", cfg["approval_policy"] == "never" and cfg["sandbox_mode"] == "read-only")
print("%d/%d PASS" % (n - fail, n))
sys.exit(fail)
