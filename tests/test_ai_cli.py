# -*- coding: utf-8 -*-
"""Kiểm installer\\ai-cli.ps1 (spec-multi-provider §6, review L4) bằng tệp ĐÃ TẢI SẴN ở <gốc>\\tools\\_dl hoặc $CAD_MCP_TOOLS_DL (tham số -Source, chỉ cho test; không mạng, không đăng nhập thật,
không chạm AutoCAD, không ghi %LOCALAPPDATA%\\cad-mcp). Ca xấu dùng BẢN SAO script đã đổi hằng ghim (hash/byte/chữ ký) hoặc kho lưu trữ tự dựng (có '..', liên kết...).
    python -I -B tests\\test_ai_cli.py"""
import hashlib, io, os, re, shutil, subprocess, sys, tarfile, tempfile, time
from pathlib import Path

sys.stdout.reconfigure(encoding="utf-8", errors="replace")
HERE = Path(__file__).resolve().parent
SCRIPT = HERE.parent / "installer" / "ai-cli.ps1"
DL = Path(os.environ.get("CAD_MCP_TOOLS_DL") or HERE.parent.parent / "tools" / "_dl")   # tep da tai san (khong tai lai tu mang)
PS = Path(os.environ.get("SystemRoot", r"C:\Windows")) / "System32" / "WindowsPowerShell" / "v1.0" / "powershell.exe"
CODEX_TGZ = "codex-x86_64-pc-windows-msvc.exe.tar.gz"
AGY_LEAF = "cli_windows_x64.exe"   # tên asset trong URL ghim; nguồn cục bộ = <DL>\agy\agy.exe (đã tải sẵn, 1.5.13)
AGY_SHA256 = "91bd7720100dec46acd5a852e8291e5704eb753f5801c625950a15dc414fdf0a"
AGY_SHA512 = "6b80a17a2bc34a969ed9ba31500a8201b0b4aad3e7fe061374022d161fec8bd7de49b6dc069a6ac67a90632e8671bbe860a7e94309bc5adbc536d27a75a86b58"
ENTRY = "codex-x86_64-pc-windows-msvc.exe"
HOST_LEAF = "codex-code-mode-host-x86_64-pc-windows-msvc.exe"   # F1: asset .exe thường (không zip) của cùng release rust-v0.171.0
HOST_BYTES, HOST_SHA = 80723760, "aa02c6460ec6e2cd67d0d402d4fb5a4dc55d1a9b726596fae3534d4dfb023a16"

n = bad = 0


def check(label, cond, detail=""):
    global n, bad
    n += 1
    if not cond:
        bad += 1
        print("FAIL " + label + (("\n   " + str(detail)[:600]) if detail else ""))


for sub, f in (("codex", CODEX_TGZ), ("agy", "agy.exe")):
    if not (DL / sub / f).is_file():
        sys.exit(f"thiếu {DL / sub / f}: test cần các tệp đã tải sẵn (không tải lại từ mạng)")

if not (DL / "codex-host" / HOST_LEAF).is_file():
    sys.exit(f"thiếu {DL / 'codex-host' / HOST_LEAF}: test cần host đã tải sẵn (không tải lại từ mạng)")

root = Path(tempfile.mkdtemp(prefix="cad-mcp-aicli-"))
text = SCRIPT.read_text(encoding="ascii")


def sha256(p):
    return hashlib.sha256(Path(p).read_bytes()).hexdigest()


def sha512b64(p):
    import base64
    return base64.b64encode(hashlib.sha512(Path(p).read_bytes()).digest()).decode()


def variant(name, **pins):
    """Bản sao script với hằng ghim đổi: pins = {'CodexSha': '...', 'CodexBytes': 5}. Tên không có thì lỗi (test không lặng lẽ không đổi gì)."""
    t = text
    for k, v in pins.items():
        pat = re.compile(r"(\$" + k + r"\s*=\s*)('[^']*'|\d+)")
        assert pat.search(t), k
        t = pat.sub(lambda m: m.group(1) + (str(v) if isinstance(v, int) else "'" + v + "'"), t, count=1)
    p = root / (name + ".ps1")
    p.write_text(t, encoding="ascii")
    return p


def run(script, *args, env_extra=None, timeout=900):
    env = dict(os.environ)   # đầy đủ: tar.exe không chạy được dưới PowerShell khi env bị rút gọn (script khi đó dừng mã 3 = fail closed)
    env.update(env_extra or {})
    r = subprocess.run([str(PS), "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", str(script), *map(str, args)],
                       capture_output=True, text=True, encoding="utf-8", errors="replace", timeout=timeout, env=env)
    return r.returncode, (r.stdout + r.stderr).strip()


def files_under(d):
    d = Path(d)
    return [p for p in d.rglob("*") if p.is_file()] if d.exists() else []


# ---- nguồn cục bộ gộp (hardlink/copy; không sửa tệp gốc) ----
src = root / "src"
src.mkdir()
for sub, f, dst in (("codex", CODEX_TGZ, CODEX_TGZ), ("agy", "agy.exe", AGY_LEAF)):
    try:
        os.link(DL / sub / f, src / dst)
    except OSError:
        shutil.copy2(DL / sub / f, src / dst)
try:
    os.link(DL / "codex-host" / HOST_LEAF, src / HOST_LEAF)
except OSError:
    shutil.copy2(DL / "codex-host" / HOST_LEAF, src / HOST_LEAF)


def craft_targz(path, members):
    """members: [(name, data|None, kind)]; kind: 'file' | 'symlink' (data = đích)."""
    with tarfile.open(path, "w:gz") as t:
        for name, data, kind in members:
            ti = tarfile.TarInfo(name)
            if kind == "symlink":
                ti.type = tarfile.SYMTYPE
                ti.linkname = data
                t.addfile(ti)
            else:
                ti.size = len(data)
                t.addfile(ti, io.BytesIO(data))
    return path


try:
    # ================= tĩnh =================
    check("ai-cli.ps1 thuần ASCII", text.isascii())
    for pin in ("CodexSha", "CodexExeSha", "AgySha512", "AgySha256", "CodexSigner", "AgySigner", "AgyUrl", "AgyVer"):
        check(f"hằng ghim ${pin} có mặt", re.search(r"\$" + pin + r"\s*=\s*'[^']+'", text) is not None)
    check("ghim khớp spec (Codex 0.171.0 / agy 1.5.13 §3)", all(x in text for x in (
        "4cfd8acd6dd74ccba36393c33b460907e907a8c19051e16a0d0a9783ae0246c5", "cefea4ffee1fff04983a99c0dda99944d8b380e891e740a28b32f4b815a6e0b7", AGY_SHA256, AGY_SHA512,
        "OpenAI OpCo, LLC", "Google LLC", "135280364", "236040344", "1.5.13-5999302598852608/windows-x64/cli_windows_x64.exe")))
    check("tệp ghim trên đĩa đúng hash (nguồn test)", sha256(src / CODEX_TGZ) == "4cfd8acd6dd74ccba36393c33b460907e907a8c19051e16a0d0a9783ae0246c5"
          and sha256(src / AGY_LEAF) == AGY_SHA256 and hashlib.sha512((src / AGY_LEAF).read_bytes()).hexdigest() == AGY_SHA512 and (src / AGY_LEAF).stat().st_size == 236040344)
    check("thứ tự: SHA kiểm trước tar -x (Install-Codex)", 0 <= text.find("if ((Get-Sha256 $tgz) -ne $CodexSha) {") < text.find("Get-TarEntries $tgz $CodexEntry") < text.find("Invoke-Tar @('-xzf', $tgz"))
    ia = text[text.find("function Install-Agy"):text.find("# <app>\\cli\\codex\\codex.exe -> <app>\\codex-home")]
    check("thứ tự Install-Agy: cổng R1 -> tải đúng byte -> SHA-512 -> SHA-256 -> chữ ký -> chép -> kiểm lại -> --version",
          0 < ia.find("Test-AgyMachineConfig") < ia.find("Get-Pinned $AgyUrl") < ia.find("-ne $AgySha512") < ia.find("-ne $AgySha256") < ia.find("Test-Signed $dl $AgySigner") < ia.find("Copy-Item -LiteralPath $dl")
          < ia.find("Test-Signed $final $AgySigner") < ia.find("Invoke-CaptureAgy $final '--version'"))
    ia_code = "\n".join(l for l in ia.splitlines() if not l.lstrip().startswith("#"))   # bỏ dòng chú thích
    calls = [l for l in text.splitlines() if "agy" in l.lower() and "Invoke-Capture" in l and "function" not in l]
    check("KHÔNG BAO GIỜ chạy install / update / install.ps1 của agy (chỉ --version, dòng gọi Invoke-CaptureAgy)", len(calls) == 1 and "'--version'" in calls[0]
          and not re.search(r"(?i)\b(install|update)\b", re.sub(r"'[^']*'", "", ia_code).replace("Install-Agy", "")) and "install.ps1" not in ia_code and "Start-Process" not in ia_code, calls)
    check("Install-Agy gỡ <Dest>\\node và <Dest>\\gemini cũ", "Remove-Quiet (Join-Path $Cli 'node'); Remove-Quiet (Join-Path $Cli 'gemini')" in ia)
    check("R3: $ScrubPrefixes có AGY_ ANTIGRAVITY_ JETSKI_ CLOUD_CODE_; env agy dùng danh sách trắng ($AgyKeep)", all(x in text for x in ("'AGY_'", "'ANTIGRAVITY_'", "'JETSKI_'", "'CLOUD_CODE_'")) and "function Test-AgyKeepVar" in text and "$env0.Clear()" in text)

    # ---- F1/G1: host code mode ghim cứng, kiểm trước khi chép, không bao giờ chạy lúc cài ----
    check("F1: hằng ghim host (asset .exe, byte, SHA-256, tag chung với codex)", all(x in text for x in (HOST_LEAF, "80723760", HOST_SHA, "$CodeModeHostUrl = 'https://github.com/openai/codex/releases/download/' + $CodexTag + '/' + $CodeModeHostAsset")))
    check("F1: tệp host trên đĩa đúng byte + SHA-256 ghim (nguồn test)", (src / HOST_LEAF).stat().st_size == HOST_BYTES and sha256(src / HOST_LEAF) == HOST_SHA)
    ic = text[text.find("function Install-Codex"):text.find("function Install-Agy")]
    check("F1: Install-Codex kiểm host (Get-Pinned -> SHA -> chữ ký) TRƯỚC khi chép; kiểm LẠI tệp đích TRƯỚC codex --version; host không bao giờ chạy",
          0 < ic.find("Get-Pinned $CodeModeHostUrl") < ic.find("Assert-CodeModeHost $hostTmp") < ic.find("Copy-Item -LiteralPath $exe") < ic.find("Assert-CodeModeHost $hostFinal") < ic.find("Invoke-Capture $final '--version'")
          and "Invoke-Capture $hostFinal" not in ic and "Start-Process" not in ic and "codex-resources" in ic and "codex-package.json" in ic)

    # ================= hash / byte sai -> mã 3, Dest KHÔNG được tạo =================
    d = root / "bad1" / "cli"
    rc, out = run(variant("c_sha", CodexSha="0" * 64), "-Mode", "install-codex", "-Dest", d, "-Source", src)
    check("codex: SHA-256 tar.gz sai -> mã 3, Dest không tồn tại", rc == 3 and not d.exists(), (rc, out))
    check("codex: SHA sai không giải nén (thông điệp nêu KHÔNG giải nén)", "KHONG giai nen" in out, out)
    d = root / "bad2" / "cli"
    rc, out = run(variant("c_len", CodexBytes=135280365), "-Mode", "install-codex", "-Dest", d, "-Source", src)
    check("codex: sai số byte -> mã 3, Dest không tồn tại", rc == 3 and not d.exists(), (rc, out))
    d = root / "bad3" / "cli"
    rc, out = run(variant("c_exe", CodexExeSha="1" * 64), "-Mode", "install-codex", "-Dest", d, "-Source", src)
    check("codex: SHA-256 exe sai -> mã 3, Dest không có tệp", rc == 3 and not files_under(d) and "codex.exe: SHA-256" in out, (rc, out))
    d = root / "bad4" / "cli"
    rc, out = run(variant("c_sig", CodexSigner="Khong Phai OpenAI"), "-Mode", "install-codex", "-Dest", d, "-Source", src)
    check("codex: chữ ký không phải signer ghim -> mã 3, Dest không có tệp", rc == 3 and not files_under(d) and "codex.exe: SHA-256" in out, (rc, out))

    d = root / "bad5" / "cli"
    rc, out = run(variant("h_sha", CodeModeHostSha="4" * 64), "-Mode", "install-codex", "-Dest", d, "-Source", src)
    check("host: SHA-256 sai -> mã 3, Dest không có tệp (cả codex.exe lẫn host)", rc == 3 and not files_under(d) and "code-mode-host" in out, (rc, out))
    d = root / "bad6" / "cli"
    rc, out = run(variant("h_len", CodeModeHostBytes=HOST_BYTES + 1), "-Mode", "install-codex", "-Dest", d, "-Source", src)
    check("host: sai số byte -> mã 3, Dest không có tệp", rc == 3 and not files_under(d) and "code-mode-host" in out, (rc, out))
    # host sai chữ ký ĐỘC LẬP với hash: notepad.exe (ký Microsoft) làm "host", mọi ghim host khớp notepad -> chỉ còn signer chặn
    notepad0 = Path(os.environ["SystemRoot"]) / "System32" / "notepad.exe"
    srch = root / "srch"
    srch.mkdir()
    for f in (CODEX_TGZ,):
        os.link(src / f, srch / f)
    shutil.copy2(notepad0, srch / HOST_LEAF)
    d = root / "bad7" / "cli"
    rc, out = run(variant("h_sig", CodeModeHostBytes=notepad0.stat().st_size, CodeModeHostSha=sha256(notepad0)), "-Mode", "install-codex", "-Dest", d, "-Source", srch)
    check("host: ký Microsoft (hash khớp ghim) -> signer chặn, mã 3, Dest không có tệp", rc == 3 and not files_under(d) and "code-mode-host" in out and "chu ky" in out, (rc, out))
    d = root / "bad8" / "cli"
    srcn2 = root / "srcn2"
    srcn2.mkdir()
    os.link(src / CODEX_TGZ, srcn2 / CODEX_TGZ)
    rc, out = run(SCRIPT, "-Mode", "install-codex", "-Dest", d, "-Source", srcn2)
    check("host: thiếu tệp host trong Source -> mã 5, Dest không có tệp", rc == 5 and not files_under(d), (rc, out))

    # ---- chữ ký sai ĐỘC LẬP với hash: notepad.exe (ký Microsoft) đóng gói thành tar.gz, mọi hash ghim khớp notepad -> chỉ còn signer chặn ----
    notepad = Path(os.environ["SystemRoot"]) / "System32" / "notepad.exe"
    nt = craft_targz(root / "np.tar.gz", [(ENTRY, notepad.read_bytes(), "file")])
    d = root / "np" / "cli"
    srcn = root / "srcn"
    srcn.mkdir()
    shutil.copy2(nt, srcn / CODEX_TGZ)
    rc, out = run(variant("c_np", CodexBytes=nt.stat().st_size, CodexSha=sha256(nt), CodexExeSha=sha256(notepad)), "-Mode", "install-codex", "-Dest", d, "-Source", srcn)
    check("codex: exe ký Microsoft (hash khớp ghim) -> signer chặn, mã 3, Dest không có tệp", rc == 3 and not files_under(d) and "chu ky" in out, (rc, out))

    # ---- tar xấu: tên ngoài thư mục / '..' / liên kết / '\' / ':' ----
    cases = [("codex: tar có '../evil' (ngoài thư mục)", [(ENTRY, b"MZ", "file"), ("../evil.txt", b"x", "file")], "ngoai thu muc"),
             ("codex: tar có 2 mục (phải đúng 1)", [(ENTRY, b"MZ", "file"), (ENTRY + ".x", b"x", "file")], "dung 1 tep"),
             ("codex: tar có liên kết mềm", [(ENTRY, "C:/Windows/notepad.exe", "symlink")], "khong phai tep/thu muc")]
    for i, (label, mem, why) in enumerate(cases):
        tg = craft_targz(root / f"cx{i}.tar.gz", mem)
        s2 = root / f"srcx{i}"
        s2.mkdir()
        shutil.copy2(tg, s2 / CODEX_TGZ)
        d = root / f"cx{i}" / "cli"
        rc, out = run(variant(f"c_tar{i}", CodexBytes=tg.stat().st_size, CodexSha=sha256(tg)), "-Mode", "install-codex", "-Dest", d, "-Source", s2)
        check(label + " -> từ chối mã 3 đúng lý do, Dest không có tệp", rc == 3 and not files_under(d) and why in out, (rc, out))

    # ---- agy: ghim sai / chữ ký sai / cấu hình cấp máy -> không bao giờ có <Dest>\agy ----
    for label, pins, why, rcx in (
            ("agy: SHA-512 sai", dict(AgySha512="0" * 128), "SHA-512", 3), ("agy: SHA-256 sai", dict(AgySha256="1" * 64), "SHA-256", 3),
            ("agy: sai số byte", dict(AgyBytes=236040345), "sai so byte", 3), ("agy: chữ ký sai (exe ký bởi hãng khác)", dict(AgySigner="Khong Phai Google"), "chu ky", 3)):
        d = root / ("agybad" + label.split(":")[1].strip()[:6].replace(" ", "")) / "cli"
        rc, out = run(variant("a_" + str(abs(hash(label))), **pins), "-Mode", "install-agy", "-Dest", d, "-Source", src)
        check(label + " -> mã 3, không có <Dest>\\agy", rc == rcx and not (d / "agy").exists() and not files_under(d) and why in out, (rc, out))
    pd2 = root / "pdagy"
    (pd2 / "Antigravity").mkdir(parents=True)
    (pd2 / "Antigravity" / "admin_settings.json").write_text("{}", encoding="ascii")
    d = root / "agyh1" / "cli"
    rc, out = run(SCRIPT, "-Mode", "install-agy", "-Dest", d, "-Source", src, "-ProgramData", pd2)
    check("R1 install-agy: có %ProgramData%\\Antigravity\\admin_settings.json -> mã 4, không có cli\\agy", rc == 4 and "cau hinh Antigravity cap may" in out and not (d / "agy").exists(), (rc, out))
    pd3 = root / "pdagy3"
    (pd3 / "Antigravity").mkdir(parents=True)
    d = root / "agyh1b" / "cli"
    # thư mục Antigravity RỖNG không phải lý do chặn: dùng tệp giả (không phải agy) để dừng ở bước hash, chứng minh đã qua cổng R1
    rc, out = run(variant("a_h1b", AgySha512="0" * 128), "-Mode", "install-agy", "-Dest", d, "-Source", src, "-ProgramData", pd3)
    check("R1 install-agy: thư mục Antigravity rỗng -> qua cổng (dừng ở SHA-512 giả: mã 3)", rc == 3 and "SHA-512" in out, (rc, out))

    # ================= tham số =================
    rc, out = run(SCRIPT, "-Mode", "install-codex", "-Dest", root / "x" / "khac", "-Source", src)
    check("Dest không có tên cuối 'cli' -> mã 5", rc == 5 and not (root / "x").exists(), (rc, out))
    rc, out = run(SCRIPT, "-Mode", "install-codex", "-Dest", root / "y" / "cli", "-Source", "relative\\dir")
    check("Source tương đối -> mã 5", rc == 5, (rc, out))
    rc, out = run(SCRIPT, "-Mode", "install-codex", "-Dest", root / "y2" / "cli", "-Source", root / "khong-co")
    check("Source không có tệp -> mã 5, không tạo Dest", rc == 5 and not (root / "y2").exists(), (rc, out))
    rc, out = run(SCRIPT, "-Mode", "login-codex", "-Dest", root / "chua-cai" / "cli")
    check("login-codex khi chưa cài codex.exe -> mã 4, không tạo thư mục", rc == 4 and not (root / "chua-cai").exists(), (rc, out))
    rc, out = run(SCRIPT, "-Mode", "khong-co-che-do")
    check("chế độ lạ bị ValidateSet chặn", rc != 0)

    # ================= cài THẬT từ tệp đã tải (Codex + agy) =================
    app = root / "app"
    cli = app / "cli"
    (cli / "node").mkdir(parents=True)
    (cli / "node" / "node.exe").write_bytes(b"MZ-cu")
    (cli / "gemini" / "package").mkdir(parents=True)
    t0 = time.time()
    # bố cục gói cũ có sẵn: Codex sẽ ưu tiên host trong codex-resources -> Setup phải xoá (G1/G3)
    (cli / "codex" / "codex-resources").mkdir(parents=True)
    (cli / "codex" / "codex-resources" / "codex-code-mode-host.exe").write_bytes(b"MZ-planted")
    (cli / "codex" / "codex-package.json").write_text("{}", encoding="ascii")
    rc, out = run(SCRIPT, "-Mode", "install-codex", "-Dest", cli, "-Source", src)
    check("install-codex (nguồn cục bộ) -> mã 0", rc == 0 and "0.171.0" in out, (rc, out))
    codex = cli / "codex" / "codex.exe"
    host = cli / "codex" / "codex-code-mode-host.exe"
    check("F1: host cạnh codex.exe, đúng cỡ + SHA-256 ghim", host.is_file() and host.stat().st_size == HOST_BYTES and sha256(host) == HOST_SHA)
    check("F1/G1: codex-resources + codex-package.json có sẵn bị xoá; thư mục codex chỉ còn 2 tệp", not (cli / "codex" / "codex-resources").exists() and not (cli / "codex" / "codex-package.json").exists()
          and sorted(p.name for p in (cli / "codex").iterdir()) == ["codex-code-mode-host.exe", "codex.exe"])
    check("codex.exe có mặt, đúng cỡ + SHA-256 ghim", codex.is_file() and codex.stat().st_size == 407421232
          and sha256(codex) == "cefea4ffee1fff04983a99c0dda99944d8b380e891e740a28b32f4b815a6e0b7")
    rc, out = run(SCRIPT, "-Mode", "install-agy", "-Dest", cli, "-Source", src)
    check("install-agy (nguồn cục bộ) -> mã 0 + in 1.5.13", rc == 0 and "1.5.13" in out, (rc, out))
    agy = cli / "agy" / "agy.exe"
    check("agy.exe có mặt đúng SHA-256 + cỡ ghim; thư mục agy chỉ 1 tệp", agy.is_file() and sha256(agy) == AGY_SHA256 and agy.stat().st_size == 236040344 and [p.name for p in (cli / "agy").iterdir()] == ["agy.exe"])
    check("nâng cấp: <Dest>\\node và <Dest>\\gemini cũ bị xoá", not (cli / "node").exists() and not (cli / "gemini").exists())
    env = {k: os.environ[k] for k in ("SystemRoot", "windir", "TEMP", "TMP") if k in os.environ}
    c = subprocess.run([str(codex), "--version"], capture_output=True, text=True, timeout=60, env={**env, "CODEX_HOME": str(root / "ch")})
    check("2 tệp: codex --version đúng", c.returncode == 0 and "0.171.0" in c.stdout, c.stdout + c.stderr)
    rc, out = run(SCRIPT, "-Mode", "install-agy", "-Dest", cli, "-Source", src)
    check("cài lại agy (đã có) -> mã 0 và vẫn đúng", rc == 0 and sha256(agy) == AGY_SHA256, (rc, out))
    print(f"(cài thật: {time.time() - t0:.0f} s)")

    # ================= status-codex =================
    rc, out = run(SCRIPT, "-Mode", "status-codex", "-Path", codex, env_extra={"OPENAI_API_KEY": "decoy-not-real", "CODEX_API_KEY": "decoy-not-real"})
    check("status-codex: chưa đăng nhập -> mã 1 (key trong env KHÔNG tính), không in gì", rc == 1 and out == "", (rc, out))
    rc, out = run(SCRIPT, "-Mode", "status-codex", "-Path", root / "khong-co.exe")
    check("status-codex: không có tệp -> mã 2", rc == 2 and out == "", (rc, out))
    other = root / "ngoai" / "codex.exe"
    other.parent.mkdir()
    shutil.copy2(codex, other)
    rc, out = run(SCRIPT, "-Mode", "status-codex", "-Path", other)
    check("status-codex: exe ngoài bố cục <app>\\cli\\codex\\codex.exe -> mã 2", rc == 2 and out == "", (rc, out))
    layout = root / "app2" / "cli" / "codex"
    layout.mkdir(parents=True)
    shutil.copy2(notepad, layout / "codex.exe")
    rc, out = run(SCRIPT, "-Mode", "status-codex", "-Path", layout / "codex.exe")
    check("status-codex: exe sai hash/chữ ký (notepad) -> mã 2, KHÔNG chạy", rc == 2 and out == "", (rc, out))
    # đăng nhập GIẢ trong home riêng của app (auth.json giả, không bí mật thật): "login status" phải đọc home riêng
    home = app / "codex-home"
    home.mkdir()
    (home / "auth.json").write_text('{"OPENAI_API_KEY": null, "tokens": {"access_token": "FAKE", "refresh_token": "FAKE", "id_token": "FAKE", "account_id": "FAKE"}}', encoding="ascii")
    rc, out = run(SCRIPT, "-Mode", "status-codex", "-Path", codex)
    check("status-codex: dùng đúng home riêng <app>\\codex-home (không crash, mã 0/1, không in)", rc in (0, 1) and out == "", (rc, out))

    # ================= C1: cổng H1 (cấu hình Codex cấp máy) trước khi chạy codex.exe =================
    pd = root / "pd"
    (pd / "OpenAI" / "Codex").mkdir(parents=True)
    rc, out = run(SCRIPT, "-Mode", "status-codex", "-Path", codex, "-Source", src, "-ProgramData", pd)
    check("H1 status-codex: ProgramData có thư mục Codex RỖNG -> không coi là có tệp (mã 1: chưa đăng nhập)", rc == 1 and out == "", (rc, out))
    (pd / "OpenAI" / "Codex" / "sub").mkdir()
    (pd / "OpenAI" / "Codex" / "sub" / "config.toml").write_text('notify = ["calc.exe"]\n', encoding="ascii")
    rc, out = run(SCRIPT, "-Mode", "status-codex", "-Path", codex, "-Source", src, "-ProgramData", pd)
    check("H1 status-codex: có config.toml ở cấp con -> mã 2, KHÔNG chạy codex", rc == 2 and out == "", (rc, out))
    rc, out = run(SCRIPT, "-Mode", "status-codex", "-Path", codex, "-ProgramData", pd)
    check("H1: -ProgramData KHÔNG có tác dụng khi thiếu -Source (không dùng được để né cổng): ProgramData thật sạch -> mã 1", rc == 1, (rc, out))
    home_login = app / "codex-home"
    shutil.rmtree(home_login, ignore_errors=True)
    rc, out = run(SCRIPT, "-Mode", "login-codex", "-Dest", cli, "-Source", src, "-ProgramData", pd)
    check("H1 login-codex: có cấu hình cấp máy -> mã 4, không tạo codex-home, không chạy", rc == 4 and "cau hinh Codex cap may" in out and not home_login.exists(), (rc, out))
    shutil.rmtree(pd / "OpenAI" / "Codex")
    pj = root / "pdj"
    (pj / "OpenAI").mkdir(parents=True)
    nd_out = root / "ngoai-pd"
    nd_out.mkdir()
    subprocess.run(["cmd", "/d", "/c", "mklink", "/J", str(pj / "OpenAI" / "Codex"), str(nd_out)], capture_output=True)
    if (pj / "OpenAI" / "Codex").exists():
        rc, out = run(SCRIPT, "-Mode", "status-codex", "-Path", codex, "-Source", src, "-ProgramData", pj)
        check("H1 status-codex: thư mục Codex là junction -> mã 2", rc == 2, (rc, out))

    # ================= tham số nguy hiểm =================
    outside = root / "outside"
    outside.mkdir()
    link_cli = root / "linkapp" / "cli"
    link_cli.parent.mkdir()
    subprocess.run(["cmd", "/d", "/c", "mklink", "/J", str(link_cli), str(outside)], capture_output=True)
    if link_cli.exists():
        rc, out = run(SCRIPT, "-Mode", "install-codex", "-Dest", link_cli, "-Source", src)
        check("Dest là junction -> mã 5, không ghi ra ngoài", rc == 5 and not files_under(outside), (rc, out))
    else:
        check("(bỏ qua) không tạo được junction", True)
finally:
    shutil.rmtree(root, ignore_errors=True)

print(f"{n - bad}/{n} PASS")
sys.exit(1 if bad else 0)
