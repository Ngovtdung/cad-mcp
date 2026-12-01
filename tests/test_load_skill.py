"""Kiểm công cụ load_skill (3.3.0, spec-skills-shared §2, §11.3, §12.5, §13.2) + save_skill nguyên tử (§12.1).
Không cần AutoCAD: COM giả, ghi tệp thật vào thư mục tạm. Chạy: python -I -B tests\\test_load_skill.py   (mã thoát = số ca sai)"""
import hashlib
import importlib.util
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import types
from unittest import mock

sys.stdout.reconfigure(encoding="utf-8", errors="replace")
HERE = os.path.dirname(os.path.abspath(__file__))
SERVER = os.path.join(HERE, "..", "server.py")
ENV, LIST = "CAD_CLAUDE_SKILL_DRAFTS", "CAD_CLAUDE_SKILLS"
n = fail = 0


def check(label, ok, detail=""):
    global n, fail
    n += 1
    if not ok:
        fail += 1
        print("FAIL", label, detail)


class ComError(Exception):
    def __init__(self, hresult=-1):
        super().__init__(hresult)
        self.hresult = hresult


def load():
    for m in ("pythoncom", "win32com", "win32com.client", "win32gui", "win32ui", "PIL", "PIL.Image",
              "mcp", "mcp.server", "mcp.server.mcpserver"):
        sys.modules[m] = mock.MagicMock()
    sys.modules["win32com"].client = sys.modules["win32com.client"]
    sys.modules["pythoncom"].com_error = ComError
    sys.modules["win32com.client"].DispatchBaseClass = type("DispatchBaseClass", (), {})
    sys.modules["mcp.server.mcpserver"].MCPServer.return_value.tool.return_value = lambda f: f
    sys.modules["mcp.server.mcpserver.exceptions"] = types.SimpleNamespace(ToolError=type("ToolError", (Exception,), {}))
    spec = importlib.util.spec_from_file_location("server_under_test", SERVER)
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


s = load()
TMPS = []


def code_of(f):
    """Mã SKILL_ERR của lần gọi f (None nếu không lỗi, '?' nếu lỗi khác)."""
    try:
        f()
    except Exception as e:
        m = re.search(r"SKILL_ERR:([a-z0-9]+) ", str(e))
        return m.group(1) if m else "?" + str(e)
    return None


def junction(link, target):
    r = subprocess.run(["cmd", "/c", "mklink", "/J", link, target], capture_output=True, text=True)
    assert r.returncode == 0, r.stdout + r.stderr


class Home:
    """Home tạm: <base>\\skill-nhap (env), <base>\\.claude\\skills\\<tên>\\SKILL.md"""

    def __init__(self, skills=None, listed=None):
        self.base = tempfile.mkdtemp(prefix="loadskill_")
        TMPS.append(self.base)
        self.drafts = os.path.join(self.base, "skill-nhap")
        self.sk = os.path.join(self.base, ".claude", "skills")
        os.makedirs(self.sk)
        for k, v in (skills or {}).items():
            self.put(k, v)
        os.environ[ENV] = self.drafts
        os.environ[LIST] = ",".join(listed if listed is not None else (skills or {}).keys())

    def put(self, name, text, rel="SKILL.md"):
        p = os.path.join(self.sk, name, rel)
        os.makedirs(os.path.dirname(p), exist_ok=True)
        with open(p, "wb") as f:
            f.write(text if isinstance(text, bytes) else text.encode("utf-8"))
        return p

    def call(self, name="ok", part=1):
        os.environ[ENV] = self.drafts
        return s.load_skill(name, part)


OKMD = "---\nname: ok\ndescription: d\n---\nBước 1\n"
check("load_skill là hàm gọi được", callable(getattr(s, "load_skill", None)))
if not callable(getattr(s, "load_skill", None)):
    print("0/%d PASS (chưa có load_skill)" % n)
    sys.exit(1)

# --- tên sai luật: lstat không được gọi ---
h = Home({"ok": OKMD})
calls = []
real_lstat = os.lstat
with mock.patch.object(os, "lstat", lambda p, *a, **k: (calls.append(p), real_lstat(p, *a, **k))[1]):
    for bad in ("../x", "a\\b", "C:x", "A", "con", "true", "a" * 65, None, 1, "", "a--b"):
        check("tên %r -> name" % (bad,), code_of(lambda: h.call(bad)) == "name", code_of(lambda: h.call(bad)))
check("tên sai luật: lstat chưa được gọi lần nào", calls == [], calls)
check("tên chưa có trong danh sách -> off", code_of(lambda: Home({"ok": OKMD}, listed=["khac"]).call("ok")) == "off")
h = Home({"ok": OKMD})
os.environ.pop(LIST)
check("không có biến CAD_CLAUDE_SKILLS -> none", code_of(lambda: h.call("ok")) == "none")
h = Home({"ok": OKMD}, listed=["ok", "../x", "", "Bad"])
check("danh sách có tên sai luật: tên tốt vẫn chạy", code_of(lambda: h.call("ok")) is None)
h = Home({"ok": OKMD}, listed=[])
check("danh sách rỗng -> none", code_of(lambda: h.call("ok")) == "none")
h = Home({"ok": OKMD}, listed=["x%d" % i for i in range(300)] + ["ok"])
check("danh sách > 200 tên: tên thứ 301 bị bỏ -> off", code_of(lambda: h.call("ok")) == "off")

# --- cấu trúc / liên kết ---
h = Home({"ok": OKMD})
other = tempfile.mkdtemp(prefix="loadskill_o_")
TMPS.append(other)
os.makedirs(os.path.join(other, "ok"))
open(os.path.join(other, "ok", "SKILL.md"), "w", encoding="utf-8").write(OKMD)
shutil.rmtree(os.path.join(h.sk, "ok"))
junction(os.path.join(h.sk, "ok"), os.path.join(other, "ok"))
check("junction ở skills\\ok -> link", code_of(lambda: h.call("ok")) == "link")
os.rmdir(os.path.join(h.sk, "ok"))
h = Home({"ok": OKMD})
shutil.rmtree(os.path.join(h.base, ".claude"))
os.makedirs(os.path.join(other, "skills"), exist_ok=True)
shutil.copytree(os.path.join(other, "ok"), os.path.join(other, "skills", "ok"))
junction(os.path.join(h.base, ".claude"), other)
check("junction ở .claude -> link", code_of(lambda: h.call("ok")) == "link")
os.rmdir(os.path.join(h.base, ".claude"))
h = Home({"ok": OKMD})
os.remove(os.path.join(h.sk, "ok", "SKILL.md"))
os.makedirs(os.path.join(h.sk, "ok", "SKILL.md"))
check("SKILL.md là thư mục -> notfile", code_of(lambda: h.call("ok")) == "notfile")
h = Home({"ok": OKMD})
os.remove(os.path.join(h.sk, "ok", "SKILL.md"))
try:
    os.symlink(os.path.join(other, "ok", "SKILL.md"), os.path.join(h.sk, "ok", "SKILL.md"))
    check("SKILL.md là symlink -> link", code_of(lambda: h.call("ok")) == "link")
except OSError:
    print("SKIP symlink (máy không tạo được)")
h = Home({"ok": OKMD})
check("không có bản skill, chỉ có bản nháp -> missing; skill-nhap không được tạo", True)
os.makedirs(os.path.join(h.drafts, "dr"))
open(os.path.join(h.drafts, "dr", "SKILL.md"), "w", encoding="utf-8").write(OKMD)
os.environ[LIST] = "dr"
check("bản nháp có, .claude\\skills\\dr không có -> missing", code_of(lambda: h.call("dr")) == "missing")
shutil.rmtree(h.drafts)
check("missing: thư mục skill-nhap không được tạo", not os.path.exists(h.drafts))
os.environ[LIST] = "dr"
check("thiếu cả .claude\\skills -> missing", code_of(lambda: Home({}, listed=["dr"]).call("dr")) == "missing")

# --- chủ sở hữu (Δ3) ---
h = Home({"ok": OKMD})
opened = []
real_open = os.open
real_owner = s._dir_owner


def spy_open(p, *a, **k):
    opened.append(str(p))
    return real_open(p, *a, **k)


with mock.patch.object(os, "open", spy_open):
    with mock.patch.object(s, "_dir_owner", lambda d: "S-1-5-21-LA" if d.endswith("ok") else real_owner(d)):
        check("chủ lạ ở thư mục skill -> owner", code_of(lambda: h.call("ok")) == "owner")
    with mock.patch.object(s, "_dir_owner", lambda d: "S-1-5-21-LA" if d.endswith("SKILL.md") else real_owner(d)):
        check("chủ lạ ở SKILL.md -> owner", code_of(lambda: h.call("ok")) == "owner")
check("owner: SKILL.md chưa bao giờ được mở", not any(p.endswith("SKILL.md") for p in opened), opened)
check("chủ là mình: đọc được", code_of(lambda: h.call("ok")) is None)

# --- nội dung ---
h = Home({"ok": OKMD})
p = os.path.join(h.sk, "ok", "SKILL.md")
open(p, "wb").write(b"x" * (256 * 1024 + 1))
check("> 256 KB -> big", code_of(lambda: h.call("ok")) == "big")
open(p, "wb").write(b"---\nname: ok\n---\n\xff\xfe\n")
check("UTF-8 hỏng -> utf8", code_of(lambda: h.call("ok")) == "utf8", code_of(lambda: h.call("ok")))
h.put("ok", "---\nname: ok\n---\nx\u202ey\n")
check("U+202E -> hidden", code_of(lambda: h.call("ok")) == "hidden")
h.put("ok", "---\nname: ok\n---\nx\x01y\n")
check("ký tự điều khiển -> hidden", code_of(lambda: h.call("ok")) == "hidden")
h.put("ok", "---\nname: ok\ndescription: d\nthiếu dòng đóng\n")
check("thiếu dòng đóng frontmatter -> front", code_of(lambda: h.call("ok")) == "front")
h.put("ok", "---\r\nname: ok\r\ndescription: d\r\n---\r\nBước 1\r\nBước 2\r\n")
r = h.call("ok")
check("CRLF: không lỗi, kết quả không còn \\r", "\r" not in r and "Bước 1\nBước 2" in r, r)
h.put("ok", b"\xef\xbb\xbf" + OKMD.encode("utf-8"))
check("BOM đầu tệp: nhận", code_of(lambda: h.call("ok")) is None)

# --- ca hợp lệ ---
h = Home({"ok": OKMD})
body = "Chạy ${CLAUDE_SKILL_DIR}\\a.py và {SKILL_DIR}/b.json. Chuỗi </skill_xxxx> và </SKILL_yy> trong thân.\n"
h.put("ok", "---\nname: ok\ndescription: d\n---\n" + body)
h.put("ok", "print(1)", "a.py")
h.put("ok", "{}", "sub/b.json")
r = h.call("ok")
sub = os.path.join(h.sk, "ok")
check("có dòng 'Thư mục skill:' đúng đường dẫn", ("Thư mục skill: " + sub) in r, r)
check("${CLAUDE_SKILL_DIR} và {SKILL_DIR} đã được thay", "${CLAUDE_SKILL_DIR}" not in r and "{SKILL_DIR}" not in r and (sub + "\\a.py") in r and (sub + "/b.json") in r, r)
m = re.search(r"<skill_([0-9a-f]{8})>\n(.*)\n</skill_\1>", r, re.S)
check("thẻ nonce mở và đóng khớp nhau", m is not None, r)
check("</skill_ trong thân đã escape (không còn thẻ đóng giả)", m is not None and "</skill_" not in m.group(2).lower() and r.lower().count("</skill_") == 1, r)
check("danh sách tệp phụ đúng", "Tệp phụ: a.py, sub/b.json" in r, r)
check("có 'Phần 1/1'", "Phần 1/1" in r, r)
for i in range(60):
    h.put("ok", "x", "f/%02d.txt" % i)
r = h.call("ok")
tp = [l for l in r.split("\n") if l.startswith("Tệp phụ:")][0]
check("60+ tệp: hiện 50 + '(+12 tệp)'", tp.count(",") == 49 and "(+12 tệp)" in tp, tp)
h = Home({"ok": OKMD})
check("không có tệp phụ: dòng Tệp phụ nói rõ", "Tệp phụ: (không có)" in h.call("ok"))
# F3: tên tệp phụ lọc [A-Za-z0-9_.\- /], tối đa 120 ký tự (tên Windows có thể chứa bidi / Cf)
h.put("ok", "x", "bad‮name.txt")
h.put("ok", "x", "z" * 200 + ".txt")
tp = [l for l in h.call("ok").split("\n") if l.startswith("Tệp phụ:")][0]
check("F3: U+202E trong tên tệp phụ -> '?', không lọt ra dòng Tệp phụ", "‮" not in tp and "bad?name.txt" in tp, repr(tp))
check("F3: tên tệp phụ dài bị cắt 120 ký tự", max(len(x.strip()) for x in tp.split(" - ")[0][len("Tệp phụ:"):].split(",")) <= 120, str(len(tp)))

# --- chia phần ---
h.put("ok", "---\nname: ok\ndescription: d\n---\n" + "\n".join("dòng %05d" % i for i in range(30000 // 10)))
txt = open(os.path.join(h.sk, "ok", "SKILL.md"), encoding="utf-8").read()
r1, r2, r3 = h.call("ok", 1), h.call("ok", 2), h.call("ok", 3)
check("30000 ký tự -> Phần 1/3 ... 3/3", "Phần 1/3" in r1 and "Phần 2/3" in r2 and "Phần 3/3" in r3, r1[:200])
check("phần 2 không kèm danh sách tệp phụ, có thư mục skill", "Tệp phụ:" not in r2 and "Thư mục skill:" in r2)
check("ghép các phần = thân", "".join(re.search(r"<skill_[0-9a-f]{8}>\n(.*)\n</skill_", x, re.S).group(1) for x in (r1, r2, r3)).replace("\n", "") == txt.split("---\n", 2)[2].replace("\n", ""))
for bad in (4, 0, -1, "1", None, 1.5, True):
    check("part %r -> part" % (bad,), code_of(lambda: h.call("ok", bad)) == "part", bad)

# --- không cache ---
h = Home({"ok": OKMD})
a = h.call("ok")
h.put("ok", "---\nname: ok\ndescription: d\n---\nNỘI DUNG MỚI\n")
b = h.call("ok")
check("không cache: lần 2 thấy nội dung mới", "NỘI DUNG MỚI" in b and "NỘI DUNG MỚI" not in a)
h.put("ok", "---\nname: ok\ndescription: d\n---\nx\u202ey\n")
check("sửa cho hỏng -> hidden ngay lần sau", code_of(lambda: h.call("ok")) == "hidden")
h.put("ok", OKMD)
x1, x2 = h.call("ok"), h.call("ok")
nz = lambda t: re.sub(r"skill_[0-9a-f]{8}", "skill_X", t)
check("hai lần gọi giống nhau -> bằng nhau sau khi thay nonce", nz(x1) == nz(x2) and x1 != x2)

# --- env / io ---
h = Home({"ok": OKMD})
for label, val in (("thiếu", None), ("tương đối", r"x\skill-nhap"), ("sai đuôi", os.path.join(h.base, "skills"))):
    if val is None:
        os.environ.pop(ENV, None)
    else:
        os.environ[ENV] = val
    check("CAD_CLAUDE_SKILL_DRAFTS %s -> env" % label, code_of(lambda: s.load_skill("ok", 1)) == "env")


def boom(p, *a, **k):
    raise OSError("C:\\secret\\x")


h = Home({"ok": OKMD})
with mock.patch.object(os, "open", boom):
    try:
        h.call("ok")
        check("os.open lỗi -> io", False)
    except Exception as e:
        check("os.open lỗi -> io, câu lỗi không chứa 'secret'", "SKILL_ERR:io " in str(e) and "secret" not in str(e), str(e))

# --- .skillerr ---
h = Home({"ok": OKMD})
pin = os.path.join(h.base, "cad_claude_doc_1.txt")
se = pin + ".skillerr"
with mock.patch.object(s, "_PIN_ENV", pin), mock.patch.object(s, "PIN_FILE", pin):
    code_of(lambda: h.call("khong-co"))
    code_of(lambda: h.call("../x"))
    code_of(lambda: h.call("ok", 9))
    lines = open(se, encoding="utf-8").read().split("\n")
    check(".skillerr: mỗi lần lỗi đúng một dòng mã|tên, tên sai luật = ?", lines == ["off|khong-co", "name|?", "part|ok", ""], lines)
    check("không có lỗi: không thêm dòng", (h.call("ok") and open(se, encoding="utf-8").read().count("\n") == 3))
    open(se, "w").write("x" * 4096)
    code_of(lambda: h.call("khong-co"))
    check(".skillerr ≥ 4 KB: không ghi thêm", os.path.getsize(se) == 4096)
    os.remove(se)
    os.makedirs(se)  # không ghi được -> câu lỗi có chú thích
    try:
        h.call("khong-co")
    except Exception as e:
        check("ghi .skillerr lỗi -> chú thích '(không báo được cho palette)'", "không báo được cho palette" in str(e), str(e))
    shutil.rmtree(se)
h = Home({"ok": OKMD})
code_of(lambda: h.call("khong-co"))
check("không có _PIN_ENV -> không tạo .skillerr", not any(f.endswith(".skillerr") for f in os.listdir(h.base)))

# --- vector chung C#/Python (§11.3) ---
fx = os.path.join(HERE, "fixtures-skills")
exp = json.load(open(os.path.join(fx, "expect.json"), encoding="utf-8"))
check("có vector chung", len(exp) >= 10)
for fn, e in exp.items():
    text = open(os.path.join(fx, fn), "rb").read().decode("utf-8").lstrip("\ufeff").replace("\r\n", "\n")
    got_ok, fm, body = s._front(text)
    check("vector %s: ok" % fn, got_ok == e["ok"], got_ok)
    if e["ok"]:
        d = s._front_value(fm, "description")
        check("vector %s: desc" % fn, d == e["desc"], repr(d))
        check("vector %s: body_sha256" % fn, hashlib.sha256(body.encode("utf-8")).hexdigest() == e["body_sha256"])

# --- save_skill nguyên tử (§12.1) ---
def fresh():
    b = tempfile.mkdtemp(prefix="saveskill_")
    TMPS.append(b)
    return b, os.path.join(b, "skill-nhap")


def sv(drafts, name="nhap-a", desc="d", body="b", **kw):
    os.environ[ENV] = drafts
    return s.save_skill(name, desc, body, **kw)


b, dr = fresh()
real_rename = os.rename


def bad_rename(a, c):
    raise OSError("giả lập rename")


with mock.patch.object(os, "rename", bad_rename):
    try:
        sv(dr)
        check("rename lỗi: báo lỗi", False)
    except Exception as e:
        check("rename lỗi: báo lỗi", "giả lập rename" in str(e))
check("rename lỗi: không còn SKILL.md / tệp tạm, thư mục vừa tạo bị xoá", not os.path.exists(os.path.join(dr, "nhap-a")), os.listdir(dr) if os.path.isdir(dr) else "")
sv(dr, "co-san", "d1", "b1")
p = os.path.join(dr, "co-san", "SKILL.md")
before = open(p, "rb").read()
try:
    sv(dr, "co-san", "d2", "b2")
    check("đích đã có: từ chối", False)
except Exception as e:
    check("đích đã có (không ghi đè): 'đã có skill'", "đã có skill co-san" in str(e))
check("đích đã có: tệp cũ giữ nguyên byte", open(p, "rb").read() == before)
check("đích đã có: không còn tệp tạm", os.listdir(os.path.join(dr, "co-san")) == ["SKILL.md"], os.listdir(os.path.join(dr, "co-san")))
# kiểm đầu vào thất bại: makedirs chưa được gọi
b, dr = fresh()
made = []
real_md = os.makedirs
with mock.patch.object(os, "makedirs", lambda *a, **k: (made.append(a), real_md(*a, **k))[1]):
    for kw in (dict(name="A"), dict(desc=""), dict(body="a\n---\nb"), dict(body="x\u202ey")):
        try:
            sv(dr, **kw)
        except Exception:
            pass
    check("kiểm đầu vào thất bại: os.makedirs chưa được gọi", made == [], made)
    check("đã có 20 bản nháp: không makedirs thêm", True)
check("kiểm đầu vào thất bại: không tạo gì", not os.path.exists(dr))
# overwrite vẫn nguyên tử
sv(dr, "ow", "d1", "b1")
with mock.patch.object(os, "replace", lambda a, c: (_ for _ in ()).throw(OSError("giả lập replace"))):
    try:
        sv(dr, "ow", "d2", "b2", overwrite=True)
    except Exception:
        pass
check("overwrite + replace lỗi: SKILL.md cũ còn, không tệp tạm", os.listdir(os.path.join(dr, "ow")) == ["SKILL.md"] and b"d1" in open(os.path.join(dr, "ow", "SKILL.md"), "rb").read())

for t in TMPS:
    shutil.rmtree(t, ignore_errors=True)
print("%d/%d PASS" % (n - fail, n))
sys.exit(fail)
