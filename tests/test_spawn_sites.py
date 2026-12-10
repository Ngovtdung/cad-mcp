"""Mọi tiến trình claude / codex / gemini của palette phải tạo qua ClaudeUi.NewPsi (spec-3.1.0 Task 5, spec-multi-provider §7.2). python -I -B tests\\test_spawn_sites.py"""
import os, re, sys
sys.stdout.reconfigure(encoding="utf-8", errors="replace")  # console cp1252 không in được tiếng Việt
src =open(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "ClaudePalette.cs"), encoding="utf-8-sig").read()
fail = 0
cases = 0


def check(label, ok):
    global fail, cases
    cases += 1
    if not ok:
        fail += 1
        print("FAIL", label)


sites = [m.start() for m in re.finditer(r"new ProcessStartInfo\(", src)]
fn = src.find("static ProcessStartInfo NewPsi(")
end = src.find("\n        }\n", fn)
body = src[fn:end] if fn >= 0 else ""
ck0 = src.find("static int RunCmdkey(")   # 3.3.1 S7: cmdkey.exe /delete (không qua NewPsi: không phải claude/codex/agy)
check("đúng 1 chỗ new ProcessStartInfo ngoài RunCmdkey, nằm trong NewPsi; chỗ còn lại (nếu có) chỉ trong RunCmdkey", fn >= 0 and fn < sites[0] < end and (len(sites) == 1 or (len(sites) == 2 and ck0 >= 0 and ck0 < sites[1])))
check("NewPsi gọi Attach.AuthEnv", "Attach.AuthEnv(" in body)
check("NewPsi đọc chế độ qua AuthModeValue(provider)", "AuthModeValue(provider)" in body)
check("NewPsi nhận provider đã đọc 1 lần (ProviderValue ở nơi gọi, không đọc lại trong NewPsi)", "static ProcessStartInfo NewPsi(string provider," in src and "ProviderValue()" not in body)
check("NewPsi qua cổng SpawnProblem (H1, H2) TRƯỚC khi tạo psi", "Prov.SpawnProblem(" in body and body.find("Prov.SpawnProblem(") < body.find("new ProcessStartInfo("))
check("NewPsi: env riêng codex/gemini qua Prov.ProviderEnv SAU AuthEnv (xoá biến xác thực rồi mới đặt CODEX_HOME/GEMINI_CLI_HOME)",
      "Prov.ProviderEnv(" in body and body.find("Attach.AuthEnv(") < body.find("Prov.ProviderEnv("))
check("NewPsi: RuntimeScrub (M2) qua ProviderEnv; riêng Google khi realProfile (console /login, trạng thái) dựng env danh sách trắng tại chỗ; claude không đụng", body.count("RuntimeScrub") == 1 and "provider == Prov.Gemini && realProfile" in body and "provider != Prov.Claude" in body[body.find("Prov.ProviderEnv(") - 80:body.find("Prov.ProviderEnv(")])
check("NewPsi: Google không có chế độ API key (KeyProblem luôn lỗi; ProviderEnv ném lỗi khi có key), NewPsi kiểm agy.exe (SHA-256 + chữ ký) khi không ExeOverride", "Prov.AgyExeProblem(exe)" in body and "ExeOverride == null" in body)
check("NewPsi: Unprotect/KeyProblem theo provider", "Prov.Unprotect(provider," in body and "Prov.KeyProblem(provider," in body)
check("không lùi về ANTHROPIC_API_KEY của Windows", 'GetEnvironmentVariable("ANTHROPIC_API_KEY")' not in src)
check("auth login qua NewPsi", re.search(r'NewPsi\(Prov\.Claude, exe, "auth login", out', src) is not None)
check("auth status qua NewPsi", re.search(r'NewPsi\(Prov\.Claude, exe, "auth status --json", out', src) is not None)
check("chat qua NewPsi (provider của Live: prov)", re.search(r"NewPsi\(prov, exe, args, out", src) is not None)
check("mọi lời gọi NewPsi nêu provider rõ ràng (không còn dạng NewPsi(exe, ...))", len(re.findall(r"NewPsi\(exe\b", src)) == 0 and len(re.findall(r"NewPsi\(", src)) == 8)   # 3.3.1: +1 ở HiddenLoginStart
check("Live.Key có AuthStamp(provider)", re.search(r"string key = exe \+ .*AuthStamp\(prov\)", src) is not None)
check("Live chỉ mang chế độ (Api), không mang key", "public bool Api;" in src and "L.Secret" not in src)
check("không còn tệp session", "SessionFile" not in src and "cad_claude_session" not in src)


def body_of(sig):
    i = src.find(sig)
    return src[i:src.find("\n        }\n", i)] if i >= 0 else ""


# 3.1.0 review M2: key không nằm lại trong Process.StartInfo của tiến trình ấm
check("DropKey xoá ANTHROPIC_API_KEY khỏi psi", 'Remove("ANTHROPIC_API_KEY")' in body_of("static void DropKey("))
check("Spawn xoá key trong finally sau Process.Start", "finally { DropKey(psi); }" in body_of("Live Spawn("))
# M4: chế độ chỉ đọc 1 lần (NewPsi); auth login / status dừng khi NewPsi trả api; AuthMode sai kiểu = giá trị lạ
check("auth login dừng khi api", re.search(r'NewPsi\(Prov\.Claude, exe, "auth login", out api\);\s*if \(api\) \{ DropKey\(psi\);', src) is not None)
check("auth status dừng khi api", re.search(r'NewPsi\(Prov\.Claude, exe, "auth status --json", out api\);\s*if \(api\) \{ DropKey\(psi\);', src) is not None)
check("Login không đọc chế độ lần hai", "AuthModeValue(" not in body_of("void Login("))
check("AccountInfo không đọc chế độ lần hai", "AuthModeValue(" not in body_of("static string AccountInfo()"))
am = body_of("static string AuthModeValue(string p)")
check("AuthModeValue đọc giá trị thô theo provider, sai kiểu = lạ", "GetValue(Prov.AuthModeName(p))" in am and "Load(" not in am and "Prov.AuthModeFor(p, raw)" in am)
pv = body_of("static string ProviderValue()")
check("ProviderValue đọc giá trị thô, sai kiểu / lạ = null", 'GetValue("Provider")' in pv and "Prov.Parse(raw)" in pv and "Load(" not in pv)
check("StartTurn đọc provider đúng 1 lần và chặn provider lạ trước khi spawn", body_of("void StartTurn(").count("ProviderValue()") == 1 and "prov == null" in body_of("void StartTurn("))
check("DropKey xoá cả CODEX_API_KEY", 'Remove("CODEX_API_KEY")' in body_of("static void DropKey("))

# spec-3.1.0 §9 S1: ảnh lỗi phải phân biệt được phiên bản palette; mọi nhánh trả về của AccountInfo đều có tiền tố
ai = body_of("static string AccountInfo()")
check("AccountInfo ghi phiên bản palette", "GetName().Version" in ai)
check("AccountInfo: mọi return đi qua tiền tố phiên bản", ai.count("return ") > 0 and ai.count("return ") == ai.count("return v + "))

# spec-3.1.0 §9 S3: bộ lọc xác thực của claude-cli.ps1 (status) phải trùng tập literal của Attachments.IsAuthVar
here = os.path.dirname(os.path.abspath(__file__))
cs = open(os.path.join(here, "..", "Attachments.cs"), encoding="utf-8-sig").read()
ps = open(os.path.join(here, "..", "installer", "claude-cli.ps1"), encoding="ascii").read()


def lits(text, pat):
    m = re.search(pat, text)
    return set(re.findall(r"""["']([^"']+)["']""", m.group(1))) if m else set()


for nm in ("AuthPrefixes", "AuthNames"):
    c = lits(cs, r"string\[\] " + nm + r" = \{([^}]*)\}")
    p = lits(ps, r"\$" + nm + r" = @\(([^)]*)\)")
    check("claude-cli.ps1 $" + nm + " trùng Attachments.cs (" + str(len(c)) + " literal)", len(c) > 0 and c == p)
sb = ps[ps.find("if ($Mode -eq 'status')"):ps.find("elseif ($Mode -eq 'verify')")]
check("status lọc EnvironmentVariables bằng Test-AuthVar trước Start()", "Test-AuthVar" in sb and sb.find("Test-AuthVar") < sb.find("$p.Start()"))
check("status thật sự Remove khoá khỏi .EnvironmentVariables", ".EnvironmentVariables.Remove(" in sb and sb.find(".EnvironmentVariables.Remove(") < sb.find("$p.Start()"))
check("claude-cli.ps1 thuần ASCII", ps.isascii())

# spec-multi-provider §6: ai-cli.ps1 (status-codex / login-codex / --version) cũng xoá đúng tập biến xác thực của Attachments.IsAuthVar khỏi env tiến trình con
ai = open(os.path.join(here, "..", "installer", "ai-cli.ps1"), encoding="ascii").read()
for nm in ("AuthPrefixes", "AuthNames"):
    c = lits(cs, r"string\[\] " + nm + r" = \{([^}]*)\}")
    p = lits(ai, r"\$" + nm + r" = @\(([^)]*)\)")
    check("ai-cli.ps1 $" + nm + " trùng Attachments.cs (" + str(len(c)) + " literal)", len(c) > 0 and c == p)
check("ai-cli.ps1: Invoke-Capture và login-codex xoá biến xác thực khỏi .EnvironmentVariables trước Start()",
      ai.count("Test-AuthVar ([string]$k)") == 2 and ai.count(".EnvironmentVariables.Remove(") == 2
      and ai.find(".EnvironmentVariables.Remove(", ai.find("function Invoke-Capture")) < ai.find("$p.Start()", ai.find("function Invoke-Capture"))
      and ai.find(".EnvironmentVariables.Remove(", ai.find("$Mode -eq 'login-codex'")) < ai.rfind("$p.Start()"))
check("ai-cli.ps1: không npm, không đổi PATH, không Invoke-Expression", not re.search(r"(?i)\bnpm\b|SetEnvironmentVariable|Invoke-Expression|\biex\b|\$env:PATH", "\n".join(l for l in ai.replace("registry.npmjs.org", "").splitlines() if not l.lstrip().startswith("#"))))   # bỏ dòng chú thích
# spec-multi-provider §5.3 + review L6: server.py (_AUTH_*) = cùng danh sách + tiền tố bridge sẵn có.
sv = open(os.path.join(here, "..", "server.py"), encoding="utf-8-sig").read()
for nm, extra in (("AuthPrefixes", {"CAD_CLAUDE_BRIDGE_"}), ("AuthNames", set())):
    c = lits(cs, r"string\[\] " + nm + r" = \{([^}]*)\}")
    m = re.search(r"_" + nm.replace("Auth", "AUTH_").upper() + r" = \(([^)]*)\)", sv)
    p = set(re.findall(r"""["']([^"']+)["']""", m.group(1))) if m else set()
    check("server.py _" + nm.replace("Auth", "AUTH_").upper() + " = Attachments.cs + " + str(len(extra)) + " tiền tố bridge", len(c) > 0 and p == c | extra)
check("danh sách xác thực có biến của Codex và Gemini", {"OPENAI_", "CODEX_", "GEMINI_", "GOOGLE_GEMINI_", "GOOGLE_VERTEX_"} <= lits(cs, r"string\[\] AuthPrefixes = \{([^}]*)\}")
      and {"GOOGLE_API_KEY", "GOOGLE_APPLICATION_CREDENTIALS"} <= lits(cs, r"string\[\] AuthNames = \{([^}]*)\}"))

# review H1/H2/M1/M2: thể hiện trong mã (kiểm hành vi nằm ở tests\AttachTests.cs / ProviderTests.cs)
pr = open(os.path.join(here, "..", "Providers.cs"), encoding="utf-8-sig").read()
check("Providers.cs không đặt GEMINI_API_KEY vào env", re.search(r'\[\s*"GEMINI_API_KEY"\s*\]\s*=', pr) is None and re.search(r'\[\s*"GEMINI_API_KEY"\s*\]\s*=', src) is None)
check("không có --with-api-key ở bất kỳ nguồn nào", all("--with-api-key" not in t for t in (src, pr, cs, ps)))
check("R3: ProviderEnv Google dựng env theo danh sách trắng (AgyEnv, 4 biến profile = agy-home\\profile); không còn GEMINI_CLI_* / NO_BROWSER", "AgyEnv(env, AgyProfile(home))" in pr and "GEMINI_CLI_" not in pr and "NO_BROWSER" not in pr)
check("H1/R1: SpawnProblem gọi CodexMachineConfigProblem + AgyMachineConfigProblem", "CodexMachineConfigProblem(programData)" in pr and "AgyMachineConfigProblem(programData)" in pr)
check("L5: SpawnProblem gọi AgyWorkProblem(AgyWork(home)) (không floor: đi tới gốc ổ); không còn GeminiEnvFileProblem / GeminiMachineConfigProblem", "AgyWorkProblem(AgyWork(home))" in pr and "AgyWorkProblem(AgyWork(home), home)" not in pr and "GeminiEnvFileProblem" not in pr and "GeminiMachineConfigProblem" not in pr)
check("M1: PrepareHome khoá cả codex-home lẫn agy-home bằng LockDir", "LockDir(CodexHome(home))" in pr and "LockDir(AgyHome(home))" in pr)
check("M2: ProviderEnv gọi RuntimeScrub; palette chỉ gọi Prov.RuntimeScrub ở nhánh Google realProfile", "RuntimeScrub(env)" in pr and src.count("Prov.RuntimeScrub(") == 1)

check("Spawn: codex/gemini PrepareHome SAU NewPsi, TRƯỚC Process.Start; lỗi PrepareHome thì DropKey", body_of("Live Spawn(").find("NewPsi(prov") < body_of("Live Spawn(").find("Prov.PrepareHome(") < body_of("Live Spawn(").find("Process.Start(psi)")
      and "catch (Exception) { DropKey(psi); throw; }" in body_of("Live Spawn("))
check("Spawn: ENABLE_TOOL_SEARCH chỉ cho claude (env của Claude không đổi, codex/gemini không bị đặt thêm)", 'if (Prov.UsesClaudeCli(prov)) psi.EnvironmentVariables["ENABLE_TOOL_SEARCH"]' in body_of("Live Spawn("))
check("T6/§10: Google không bao giờ authenticate ở bắt tay / Live: không còn AcpAuthenticate / KeyOk / \"authenticate\" ở nguồn Providers.cs + ClaudePalette.cs; AcpHandshake không có authenticate", "AcpAuthenticate" not in pr and "AcpAuthenticate" not in src and "KeyOk" not in src and "authenticate" not in body_of("void AcpHandshake("))
# 3.3.1 lô A (spec-login-autolink §4.3): "authenticate" chỉ ở AcpAuthOAuth; không LoginAcpArgs
ai0 = pr.find("public static string AcpAuthOAuth(int id)")
aa = pr[ai0:pr.find("; }", ai0)] if ai0 >= 0 else ""   # thân một dòng: { return "..."; }
check("3.3.1 §4.3: 'authenticate' xuất hiện đúng 1 lần trong Providers.cs, nằm trong AcpAuthOAuth; thân không có oauth-business / gemini-api-key / agent-platform / _meta",
      pr.count("authenticate") == 1 and aa != "" and "authenticate" in aa and not any(x in aa for x in ("oauth-business", "gemini-api-key", "agent-platform", "_meta")))
check("3.3.1 S1: không có LoginAcpArgs ở bất kỳ nguồn nào", "LoginAcpArgs" not in src and "LoginAcpArgs" not in pr)
# 3.3.1 lô C (spec-login-autolink §4.3, S1-S5, D2): đăng nhập Google ẨN = agy acp + authenticate; /login code = console cũ
hl = body_of("void HiddenLoginStart(")
la_ = body_of("void LoginAi(")
lg = body_of("void Login(")
check("3.3.1 §4.3: AcpAuthOAuth( gọi đúng 1 lần ở ClaudePalette.cs, trong HiddenLoginStart; không có trong AcpHandshake / AgyStatus / Spawn / Write",
      hl != "" and src.count("AcpAuthOAuth(") == 1 and "Prov.AcpAuthOAuth(2)" in hl and all("AcpAuthOAuth" not in body_of(x) for x in ("void AcpHandshake(", "static string AgyStatus(", "Live Spawn(", "void Write(")))
check("3.3.1 S1 §4.3: nhánh ẩn dùng Prov.Args(Prov.Gemini, Home, null, null, null, null) đúng như AgyStatus, CreateNoWindow = true, NewPsi( trước Process.Start(; không --login",
      "Prov.Args(Prov.Gemini, Home, null, null, null, null)" in hl and "Prov.Args(Prov.Gemini, Home, null, null, null, null)" in body_of("static string AgyStatus(") and "CreateNoWindow = true" in hl
      and 0 <= hl.find("NewPsi(") < hl.find("Process.Start(") and "LoginArgs" not in hl and "--login" not in hl)
check("3.3.1 §4.3: Prov.LoginArgs(Home) chỉ nằm trong nhánh /login code (LoginAi), sau nhánh ẩn", src.count("Prov.LoginArgs(Home)") == 1 and "Prov.LoginArgs(Home)" in la_ and 0 <= la_.find("HiddenLoginStart(") < la_.find("Prov.LoginArgs(Home)"))
check("3.3.1 S4 §4.3: trong HiddenLoginStart .Assign( đứng trước mọi StandardInput.Write; Process.Start trước Assign; ProcJob tạo TRƯỚC Process.Start",
      hl.find("TryCreate(true)") < hl.find("Process.Start(") < hl.find(".Assign(") < hl.find("StandardInput.Write("))
check("3.3.1 §4.3 / D2: TryCreate(true) đúng 1 lần, trong HiddenLoginStart; dòng tạo Live vẫn ProcJob.TryCreate()", src.count("TryCreate(true)") == 1 and "TryCreate(true)" in hl and "Job = ProcJob.TryCreate()," in body_of("Live Spawn("))
check("3.3.1 S2: stdin của đăng nhập ẩn chỉ nhận đúng hai dòng hằng AcpInitialize(1) + AcpAuthOAuth(2) (2 lần StandardInput.Write, không trả lời request nào)",
      hl.count("StandardInput.Write(") == 2 and "Prov.AcpInitialize(1)" in hl and 0 <= hl.find("Prov.AcpInitialize(1)") < hl.find("Prov.AcpAuthOAuth(2)") and "StandardInput.Close" not in hl)
fh = body_of("static int Finish(")
check("3.3.1 S5: Finish chỉ cho MỘT người thắng: CompareExchange(ref h.Done, 1, 0) là câu đầu thân hàm", "Interlocked.CompareExchange(ref h.Done, 1, 0)" in fh and fh.find("Interlocked.CompareExchange(ref h.Done, 1, 0)") < fh.find("EndHidden("))
check("3.3.1 S4: EndHidden = Job.Kill(3000) rồi WaitForExit; slot chỉ xoá khi đã chết (CompareExchange(ref hidden, null, h))", "Job.Kill(3000)" in body_of("static bool EndHidden(") and "WaitDead(" in body_of("static bool EndHidden(") and "WaitForExit(" in body_of("static bool WaitDead(") and "Interlocked.CompareExchange(ref hidden, null, h)" in body_of("static bool EndHidden("))
check("3.3.1 S2/S3: luồng đọc không hiện error.message / stderr: không có Note(...Message...), kết quả lấy từ id == 2 và Prov.AgyPasteRe; spoof = method có id hoặc session/",
      hl.count("AgyPasteRe") >= 2 and 'Convert.ToString(Get(d, "id")) == "2"' in hl and 'StartsWith("session/"' in hl and "Prov.AuthHint(Prov.Gemini, " in hl)
check("3.3.1 §3.1: Login() kiểm theo thứ tự hidden != null (CancelHidden) → AnyConsoleLogin → logoutBusy TRƯỚC khi gọi LoginAi / claude auth login",
      0 <= lg.find("hidden != null") < lg.find("AnyConsoleLogin(this)") < lg.find("logoutBusy") < lg.find("LoginAi(") and "CancelHidden(" in lg)
check("3.3.1 §3.1: Shutdown() kết thúc đăng nhập ẩn của ui chủ (Finish(h, ...Cancel...))", "hidden" in body_of("public void Shutdown(") and "Finish(" in body_of("public void Shutdown("))
check("3.3.1 S8: LoginTimeout chỉ đọc TestHooks.LoginTimeoutMs trong biểu thức có TestHooks.Home != null; hằng sản phẩm 300000", "TestHooks.Home != null && TestHooks.LoginTimeoutMs > 0" in src and "LoginTimeoutProd = 300000" in src and src.count("TestHooks.LoginTimeoutMs") == 2)
# 3.3.1 lô D (spec-login-autolink §3.2, S6-S8, A3): /logout Google = cmdkey /delete:gemini:antigravity (chỉ qua RunCmdkey, có móc test)
rc = body_of("static int RunCmdkey(")
rc_first = rc[rc.find("{") + 1:].strip() if rc else ""
check("3.3.1 S8 §4.3: RunCmdkey có câu ĐẦU TIÊN là if (TestHooks.Home != null) {... return TestHooks.CmdkeyExit; }, Process.Start( đứng SAU nó, ProcessStartInfo dựng từ CmdkeyExe + CmdkeyArgs",
      rc != "" and rc_first.startswith("if (TestHooks.Home != null)") and "return TestHooks.CmdkeyExit;" in rc[:rc.find("Process.Start(")] and 0 < rc.find("if (TestHooks.Home != null)") < rc.find("Process.Start(") and "new ProcessStartInfo(CmdkeyExe, CmdkeyArgs)" in rc)
check("3.3.1 S7: CmdkeyExe = Path.Combine(Environment.SystemDirectory, \"cmdkey.exe\"); args = MỘT hằng \"/delete:\" + Prov.AgyKeyringTarget; WorkingDirectory = SystemDirectory; WaitForExit(5000) quá hạn -> Kill",
      'CmdkeyExe = Path.Combine(Environment.SystemDirectory, "cmdkey.exe")' in src and 'const string CmdkeyArgs = "/delete:" + Prov.AgyKeyringTarget;' in src and "WorkingDirectory = Environment.SystemDirectory" in rc and "WaitForExit(5000)" in rc and "Kill()" in rc)
cm_lines = [l for l in src.splitlines() if "cmdkey" in l.lower()]
check("3.3.1 §4.3: 'cmdkey' chỉ xuất hiện trong RunCmdkey + hằng CmdkeyExe (và chú thích); không CredRead / CredEnumerate; RunCmdkey được gọi đúng 1 lần ngoài định nghĩa",
      all((any(k in l for k in ("CmdkeyExe", "CmdkeyArgs", "RunCmdkey(")) or l.strip().startswith("//") or l in rc) for l in cm_lines) and src.count("RunCmdkey()") == 2 and "CredRead" not in src and "CredEnumerate" not in src)
check("3.3.1 S8: TestHooks.Confirm (đúng 2 chỗ: Logout, ConfirmDelete) chỉ đọc trong biểu thức có TestHooks.Home != null; LoginTimeoutMs đã kiểm ở lô C",
      src.count("TestHooks.Confirm") == 2 and len(re.findall(r"TestHooks\.Home != null\) *(?:yes =|return) TestHooks\.Confirm == 1", src)) == 2)   # 3.3.2 B4: thêm ConfirmDelete (xoá lịch sử), cùng luật
# 3.3.2 QC B4 (a-1, a-3): móc test chỉ có hiệu lực khi có harness; xoá lịch sử chỉ sau hộp xác nhận, kho .claude chỉ rẽ nhánh theo TestHooks.Home
hsrc = open(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "History.cs"), encoding="utf-8-sig").read()
check("a-1: History.FaultOpen / FaultAppend chỉ được gọi trong biểu thức có TestHooks.Home != null (3 chỗ gọi: 2 mở, 1 ghi); không có chỗ nào đọc trần",
      re.findall(r"(?<!TestHooks\.Home != null && )Fault(?:Open|Append) != null", hsrc) == [] and hsrc.count("TestHooks.Home != null && FaultOpen != null) FaultOpen(path)") == 2
      and hsrc.count("TestHooks.Home != null && FaultAppend != null) FaultAppend(r)") == 1)
tag_lines = [l.strip() for l in src.splitlines() if "TestAfterGate" in l and not l.strip().startswith("//")]
check("a-1: ClaudeUi.TestAfterGate chỉ đọc kèm TestHooks.Home != null (đúng 2 dòng mã: khai báo + chỗ dùng)",
      len(tag_lines) == 2 and any("TestHooks.Home != null ? TestAfterGate : null" in l for l in tag_lines))
check("a-3: ClaudeProfileDir chỉ rẽ nhánh theo TestHooks.Home (<Home>\\.claude) hoặc %USERPROFILE%\\.claude, đúng 1 chỗ đọc TestHooks; chỉ 2 chỗ gọi (xoá một / xoá hết)",
      re.search(r'static string ClaudeProfileDir\(\) \{ return TestHooks\.Home != null \? Path\.Combine\(Home, "\.claude"\) : Path\.Combine\(Environment\.GetFolderPath\(Environment\.SpecialFolder\.UserProfile\), "\.claude"\); \}', src) is not None
      and src.count("ClaudeProfileDir()") == 4)   # khai bao + xoa mot + xoa het + xoa hoi thoai chua luu (m-2, sau ConfirmDelete)
dd1, dd2 = body_of("void DeleteDrawingHistory("), body_of("void DeleteAllHistory(")
check("a-3: History.DeleteOne / DeleteAll chỉ được gọi ở 2 hàm xoá, SAU AnyTurnRunning rồi ConfirmDelete (hộp xác nhận)",
      src.count("History.DeleteOne(") == 1 and src.count("History.DeleteAll(") == 1 and dd1 != "" and dd2 != ""
      and 0 <= dd1.find("AnyTurnRunning()") < dd1.find("ConfirmDelete(") < dd1.find("History.DeleteOne(")
      and 0 <= dd2.find("AnyTurnRunning()") < dd2.find("ConfirmDelete(") < dd2.find("History.DeleteAll("))
# 3.3.2 F3: mọi handler `+= (s, e) =>` gắn trong ctor ClaudeUi đi qua Guard (ngoại lệ lọt ra vòng lặp thông điệp = AutoCAD sập); ngoại lệ phải có chú thích `guard-ok: lý do` ngay dòng `+=`
ci_ = src.find("public ClaudeUi(Func<string> docName, int serial)")
ctor_ = src[ci_:src.find("ShowHotkeys(true);", ci_)]
bad_ = []
for m_ in re.finditer(r"\+= \(s, e\) =>", ctor_):
    ln_ = ctor_[ctor_.rfind("\n", 0, m_.start()) + 1:ctor_.find("\n", m_.end())]
    if "guard-ok:" in ln_: continue
    if not re.match(r"\s*(Guard\(|\{\s*(if \([^)]*\)\s*\{\s*)?e\.Handled = true;\s*Guard\()", ctor_[m_.end():]): bad_.append(ln_.strip()[:80])
check("F3: mọi `+= (s, e) =>` trong ctor ClaudeUi qua Guard (hoặc chú thích guard-ok: lý do)" + ("  KHÔNG BỌC: " + " | ".join(bad_) if bad_ else ""), ci_ > 0 and ctor_.count("+= (s, e) =>") >= 30 and not bad_)
sd2 = body_of("void Send(")
check("3.3.1 §3.2: Send bắt ĐÚNG \"/logout\" (OrdinalIgnoreCase) ngay sau dòng /login, TRƯỚC luật gạch chéo, chỉ khi ProviderValue() == Prov.Gemini",
      0 <= sd2.find('prompt.Equals("/logout", StringComparison.OrdinalIgnoreCase) && ProviderValue() == Prov.Gemini') and sd2.find('"/login"') < sd2.find('"/logout"') < sd2.find("SlashSkill(") and "Logout()" in sd2)
lo = body_of("void Logout(")
check("3.3.1 S6 §3.2: Logout theo thứ tự busy -> AnyConsoleLogin -> xác nhận (mặc định Không) -> CancelHidden(null) -> StopGeminiAll -> LoginGen++ -> logoutBusy=1; luồng nền: RunCmdkey -> xoá acp-auth-state.json -> AccountInfoAi -> finally logoutBusy = 0",
      lo != "" and 0 <= lo.find("logoutBusy != 0") < lo.find("AnyConsoleLogin(this)") < lo.find("yes") < lo.find("Interlocked.CompareExchange(ref logoutBusy, 1, 0)") < lo.find("AnyConsoleLogin(this)", lo.find("Interlocked.CompareExchange(ref logoutBusy, 1, 0)")) < lo.find("CancelHidden(null)") < lo.find("Commands.StopGeminiAll(this)") < lo.find("Interlocked.Increment(ref LoginGen)") < lo.find("RunCmdkey()") < lo.find("acp-auth-state.json") < lo.find("AccountInfoAi(Prov.Gemini)") < lo.find("finally", lo.find("RunCmdkey()"))
      and "Interlocked.Exchange(ref logoutBusy, 1)" not in lo and "finally { Interlocked.Exchange(ref logoutBusy, 0); }" in lo[lo.find("AccountInfoAi(Prov.Gemini)"):lo.find(".Start()")] and "Prov.AgyNotLoggedIn" in lo and "Đã đăng xuất Google" in lo and "Chưa đăng xuất được" in lo)
cl = body_of("static bool ConfirmLogout(")
check("3.3.1 S6 + A6: hộp xác nhận /logout mặc định = Không (Button2), có cửa sổ chủ (AcadWindow), chữ cảnh báo IDE cũng bị đăng xuất", cl != "" and "MessageBoxDefaultButton.Button2" in cl and "AcadWindow()" in cl and "Antigravity IDE" in cl and "MessageBoxButtons.YesNo" in cl)
sg = body_of("internal void StopGemini(")
check("3.3.1 S6: Commands.StopGeminiAll(self) duyệt mọi ui (AllUis) gọi StopGemini; StopGemini: live Google -> Stop(true, \"stopped\") + KillLive()", "StopGemini()" in src[src.find("internal static void StopGeminiAll("):src.find("internal static void StopGeminiAll(") + 300] and "AllUis(self)" in src[src.find("internal static void StopGeminiAll("):src.find("internal static void StopGeminiAll(") + 300] and "Prov.Gemini" in sg and 'Stop(true, "stopped")' in sg and "KillLive()" in sg)
sp_ = body_of("Live Spawn(")
check("3.3.1 A3: Live Spawn chặn Google khi logoutBusy != 0 (ném 'Đang đăng xuất Google, đợi xong rồi gửi.') TRƯỚC NewPsi(prov", 0 <= sp_.find("logoutBusy != 0") < sp_.find("Đang đăng xuất Google, đợi xong rồi gửi.") < sp_.find("NewPsi(prov") and "prov == Prov.Gemini" in sp_[:sp_.find("NewPsi(prov")])
# 3.3.1 fix batch F1-F7 (review kỹ thuật + bảo mật)
eh = body_of("static bool EndHidden(")
check("F1: EndHidden chạy trong lock (h) (hai luồng: UI huỷ + luồng đọc), Dispose nằm trong lock; chỉ bắt lỗi cụ thể qua WaitDead, không để lỗi lọt ra Send", "lock (h)" in eh and eh.find("lock (h)") < eh.find("Job.Kill(3000)") < eh.find("P.Dispose()") and "static bool WaitDead(" in src and "catch (InvalidOperationException) { exited = true; }" not in eh)
check("F2: /logout đặt logoutBusy bằng CompareExchange(1, 0) SAU hộp xác nhận, kiểm lại console, trả logoutBusy = 0 khi từ chối / không dừng được đăng nhập ẩn",
      lo.count("Interlocked.Exchange(ref logoutBusy, 0)") == 2 and "if (Interlocked.CompareExchange(ref logoutBusy, 1, 0) != 0)" in lo)
check("M1: Logout trả logoutBusy = 0 ở finally nếu chưa giao cho luồng nền (handed); đường từ chối không tự reset; luồng nền bắt catch (Exception)",
      "bool handed = false;" in lo and "handed = true;" in lo and "if (!handed) Interlocked.Exchange(ref logoutBusy, 0)" in lo
      and lo.find("handed = true;") < lo.find("if (!handed) Interlocked.Exchange(ref logoutBusy, 0)") and lo.find(".Start();") < lo.find("handed = true;") and lo.count("handed = true;") == 1 and "{ Interlocked.Exchange(ref logoutBusy, 0); Note(" not in lo and "catch (IOException)" not in lo)
check("F3: N_notdead chỉ in MỘT lần: Logout không tự Note(N_notdead) (CancelHidden đã in), dùng kết quả CancelHidden", "N_notdead" not in lo and "!CancelHidden(null)" in lo and "bool CancelHidden(" in src)
check("F4: nhánh Assign thất bại: kill bọc catch (Exception), không bỏ mồ côi agy ngoài Job", "try { p.Kill(); } catch (Exception) { }" in hl[hl.find("job.Assign(p)"):hl.find("h = new HiddenLogin")] and "N_nojob" in hl[hl.find("job.Assign(p)"):hl.find("h = new HiddenLogin")])
ch = body_of("bool CancelHidden(")
check("F5: huỷ từ cửa sổ khác: ui chủ của slot cũng nhận ghi chú kết cục (PostNote(h.Owner, N_cancel)), ui gọi giữ ghi chú riêng", "PostNote(h.Owner, N_cancel)" in ch and "ReferenceEquals(h.Owner, this)" in ch)
check("F6: nguồn ClaudePalette.cs không tự dựng dòng authenticate (không có chuỗi method\\\":\\\"authenticate)", 'method\\":\\"authenticate' not in src)
check("F7: AgyPasteRe so trên dòng stdout THÔ trước nhánh JSON (dòng JSON chứa lời đòi dán mã cũng kích PasteFlow)", 0 <= hl.find("AgyPasteRe.IsMatch(line)") < hl.find("Core.ParseJson(line"))
check("reader: vi phạm -> Violation (kill) và dừng đọc", 'if (evType == "violation" && L.State != null) { Violation(L, (Get(ev, "why") as string) ?? "khac", Get(ev, "tool") as string, Get(ev, "kind") as string); return; }' in body_of("void ReadLoop("))
check("Violation: kill, bỏ session id, nhật ký, một dòng đỏ", all(x in body_of("void Violation(") for x in ("L.Kill();", "SetSession(null, L.Provider, \"viol\"", "() => ReferenceEquals(L, live) || (L.Sid != null && L.Sid == sessionId))", "t.Perf.End(null)", "LogTurn(t)", "định dùng công cụ ngoài AutoCAD")))
check("ảnh tạm codex: CreateNew + xoá khi tiến trình kết thúc (Read) + CleanStalePins", "FileMode.CreateNew" in body_of("List<string> WriteTempImages(") and "DeleteFiles(L.Temps)" in body_of("void Read(Live L)")
      and "Attach.ImgTempPid(" in body_of("static void CleanStalePins("))
check("StartTurnAi: codex không bao giờ giữ ấm; resume chỉ truyền cho codex (gemini dùng session/load)", "L.Warmable" in body_of("void StartTurnAi(") and "prov == Prov.Codex ? sid : null" in body_of("void StartTurnAi("))
check("OnDone: không giữ ấm cho codex; gemini bắt tay lỗi -> KillLive", "!L.Warmable" in body_of("void OnDone(") and "L.State.Failed" in body_of("void OnDone("))
check("sessionProv: session id chỉ dùng khi cùng provider", "sessionProv ?? Prov.Claude" in src and "SetSession(sid, L.Provider, null, () => ReferenceEquals(L, live))" in src and "sessionProv = sid != null ? p : null" in body_of("void SetSession("))   # 3.3.2: id gán qua SetSession (D13)
check("Login: codex/gemini mở console qua NewPsi + PrepareHome, không có --with-api-key", "NewPsi(p, exe," in body_of("void LoginAi(") and "Prov.PrepareHome(" in body_of("void LoginAi("))
# spec-gemini-pro-ultra Pha A (A1, A2): console /login của Gemini mở trình duyệt; tiến trình ACP nền vẫn NO_BROWSER
la = body_of("void LoginAi(")
check("D13: LoginAi Google = agy acp --login --gemini-dir (Prov.LoginArgs), profile THẬT (realProfile = p == Prov.Gemini), PrepareHome không dọn (clean=false), không NO_BROWSER / OAUTH_CALLBACK_HOST", "void LoginAi(string p, bool code)" in src and "Prov.LoginArgs(Home)" in la and "out api, p == Prov.Gemini)" in la and "NO_BROWSER" not in la and "acp --login --gemini-dir" in pr and la.find("NewPsi(") < la.find("Process.Start("))
check("R3: danh sách trắng agy không giữ OAUTH_* / CLOUD_CODE_* / AGY_* / ANTIGRAVITY_* / JETSKI_*", "OAUTH" not in pr[pr.find("AgyKeep"):pr.find("AgyKeep") + 900] and all(x in pr for x in ('"AGY_"', '"ANTIGRAVITY_"', '"JETSKI_"', '"CLOUD_CODE_"')))
check("LOW: nguồn không đọc Credential Manager (CredRead / CredEnumerate); AccountInfoAi không in email", all("CredRead" not in x and "CredEnumerate" not in x for x in (src, pr, cs)) and "email" not in body_of("static string AgyStatus("))
sd = body_of("void Send(")
check("A2: /login code (không phân biệt hoa thường) -> Login(code=true); /login -> Login(false); menu giữ Login()",
      'prompt.Equals("/login code", StringComparison.OrdinalIgnoreCase)' in sd and "Login(loginCode)" in sd and "LoginAi(lp, code)" in body_of("void Login("))
check("T11: không còn Code Assist / gemini.js / Gemini CLI trong chữ UI + Providers; có cảnh báo điều khoản §6 và câu run_python đọc được token", "Code Assist" not in src and "Code Assist" not in pr and "gemini.js" not in src and "Gemini CLI" not in src and "điều khoản Antigravity §6" in src and "run_python) có thể đọc token Antigravity" in src)
check("AccountInfoAi: mọi return có tiền tố phiên bản", body_of("static string AccountInfoAi(").count("return ") == body_of("static string AccountInfoAi(").count("return v + "))
check("PDF codex (§2.5): CAD_CLAUDE_ATT_DIR chỉ cho Codex có PDF (Spawn), KHÔNG có ở Gemini/Claude; thư mục tạo qua FreshLockedDir (LockDir) rồi CreateNew; xoá ở NewChat/Shutdown/CleanStalePins",
      "CAD_CLAUDE_ATT_DIR" in body_of("Live Spawn(") and "attEnv = prov == Prov.Codex" in body_of("Live Spawn(") and "CAD_CLAUDE_ATT_DIR" not in body_of("void AcpHandshake(")
      and "Prov.FreshLockedDir(AttDir)" in body_of("void EnsureAttDir(") and "EnsureAttDir();" in body_of("Dictionary<string, string> CopyPdfs(") and "EnsureAttDir();" in body_of("List<string> WriteTempImages(") and "Path.Combine(AttDir, \"cad_claude_img_\"" in body_of("List<string> WriteTempImages(") and "FileMode.CreateNew" in body_of("Dictionary<string, string> CopyPdfs(")
      and "DeleteAttDir()" in body_of("public void NewChat(") and "DeleteAttDir()" in body_of("public void Shutdown(") and "Attach.AttDirPid(" in body_of("static void CleanStalePins("))
check("PDF codex: chép PDF chạy trong writer (Write), trước BuildInput; palette không đếm trang", "CopyPdfs(t)" in body_of("void Write(") and "PdfPageCount" not in src and "pypdfium" not in src.lower())
# review bảo mật sau code C1: ai-cli.ps1 qua cổng H1 + scrub M2 như palette
pv = open(os.path.join(here, "..", "Providers.cs"), encoding="utf-8-sig").read()
for nm in ("ScrubPrefixes", "ScrubKeep", "ScrubNames"):
    c = lits(pv, r"string\[\] " + nm + r" = \{([^}]*)\}")
    p = lits(ai, r"\$" + nm + r" = @\(([^)]*)\)")
    check("ai-cli.ps1 $" + nm + " trùng Providers.cs (" + str(len(c)) + " literal)", len(c) > 0 and c == p)
check("ai-cli.ps1: cả 2 chỗ spawn xoá thêm biến scrub (Test-ScrubVar) cùng vòng Test-AuthVar", ai.count("(Test-AuthVar ([string]$k)) -or (Test-ScrubVar ([string]$k))") == 2)
st_i, lg_i = ai.find("if ($Mode -eq 'status-codex')"), ai.find("elseif ($Mode -eq 'login-codex')")
check("status-codex: Test-CodexMachineConfig đứng TRƯỚC Invoke-Capture $Path", 0 < st_i < ai.find("Test-CodexMachineConfig", st_i) < ai.find("Invoke-Capture $Path", st_i) < lg_i)
check("login-codex: Test-CodexMachineConfig (Stop-With 4) đứng TRƯỚC Lock-Dir và $p.Start()", lg_i < ai.find("if (Test-CodexMachineConfig) { Stop-With 4", lg_i) < ai.find("Lock-Dir $home1", lg_i) < ai.find("$p.Start()", lg_i))
check("Test-CodexMachineConfig: lỗi/liên kết/GetFolderPath rỗng = có vấn đề (fail-closed)", "catch { return $true }" in ai and "ReparsePoint) { return $true }" in ai and "IsNullOrEmpty($pd)) { return $true }" in ai)

# vòng review kỹ thuật 2 (mục 3-9)
check("errlog/violation chỉ nhận khi có ProvState (codex/gemini), không từ stream của Claude", 'evType == "errlog" && L.State != null' in src and 'evType == "violation" && L.State != null' in src)
check("RefreshProviderUi chỉ quét skill khi Cài đặt đang mở", "SettingsSection\")).IsExpanded) RefreshSkillStatus()" in body_of("void RefreshProviderUi("))
check("stdin chỉ đóng khi !Warmable hoặc (không Job và là Claude): Gemini ấm giữ stdin", "if (!L.Warmable || (L.Job == null && Prov.UsesClaudeCli(L.Provider))) L.P.StandardInput.Close();" in body_of("void Write("))
check("OnDone: Job == null với ProvState -> KillLive", "L.State != null && (L.State.Failed || (L.Provider == Prov.Gemini && L.Job == null))) KillLive();" in body_of("void OnDone("))
check("AcpHandshake: kiểm session id sau session/new; session/load lỗi -> session/new + ghi chú", "!Attach.IsSessionId(st.Sid)" in body_of("void AcpHandshake(") and "st.LoadFailed" in body_of("void AcpHandshake(") and "Không mở lại được cuộc trò chuyện cũ" in body_of("void AcpHandshake("))
check("result lỗi khi chưa ghi (bắt tay hỏng): chip về hàng chờ", "isErr && !t.Written && L.State != null" in body_of("void ReadLoop("))
check("Died: codex/gemini chưa gửi được + có lỗi ghi -> lý do gửi thắng đuôi stderr", "!Prov.UsesClaudeCli(t.Provider) && !t.Written && we != null" in body_of("void Died("))
lk = pv[pv.find("public static void LockDir("):pv.find("public static bool OwnerOk(DirectorySecurity sec)")]
fr = pv[pv.find("public static void FreshLockedDir("):pv.find("public static string PdfFileName(")]
check("C3: LockDir kiểm chủ + liên kết TRƯỚC SetAccessControl; FreshLockedDir kiểm chủ trước khi xoá", 0 < lk.find("OwnerOk(") < lk.find("di.SetAccessControl(sec)") and "IsReparsePoint(dir)" in lk and 0 < fr.find("OwnerOk(") < fr.find("Directory.Delete(dir, true)"))
ld = ai[ai.find("function Lock-Dir"):ai.find("function Test-CodexExe")]
check("ai-cli.ps1 Lock-Dir (C3): sau Create đọc lại, từ chối liên kết + chủ lạ (Administrators chỉ khi token quản trị) TRƯỚC SetAccessControl",
      0 < ld.find("$di.Create($sec)") < ld.rfind("New-Object IO.DirectoryInfo $D") < ld.find("ReparsePoint") < ld.find("GetOwner(") < ld.find("IsInRole(") < ld.find("thuoc tai khoan khac") < ld.rfind("$di.SetAccessControl($sec)"))
# 3.3.0 K3 (plan-skills-shared): Claude dùng cơ chế chung, không còn dấu vết của cơ chế 3.1.1 + mã chết skill_init
for old in ("CLAUDE_CODE_DISABLE_CLAUDE_MDS", "setting-sources project", "SkillSwitches", "disableAllHooks", "SkillEventOk", "skill_init"):
    check("K3: không còn '" + old + "' ở ClaudePalette.cs / Attachments.cs / Providers.cs", all(old not in t for t in (src, cs, pr)))
check("K3: Spawn đặt CAD_CLAUDE_SKILLS từ skillEnv", 'psi.EnvironmentVariables["CAD_CLAUDE_SKILLS"] = skillEnv' in body_of("Live Spawn("))
# 3.3.0 K6 / spec §13.5: không catch rỗng chung (Exception / trần) trong thân các hàm skill; không còn chữ cũ; menu Kiểm tra skill
for fnm in ("void ShowSkillStatus(", "void ApplySkillState(", "void CheckSkillsUi(", "void ShowSkillErr(", "void OpenSkillFolder(", "void NewSkillFile(", "void ImportSkillUi(", "SkillState ScanForTurn("):
    b = body_of(fnm)
    check("K6: " + fnm + "...) có thân và không có catch rỗng", b != "" and re.search(r"catch\s*(\(\s*Exception[^)]*\))?\s*\{\s*\}", b) is None)
check("K6: không còn 'Skill chỉ dùng với Claude'", "Skill chỉ dùng với Claude" not in src)
check("K6: menu có MenuCheckSkills gắn CheckSkillsUi (qua Guard từ 3.3.2)", 'FindName("MenuCheckSkills")).Click += (s, e) => Guard(() => CheckSkillsUi());' in src)
# 3.3.2 hotfix (docs\spec-332-hotfix.md): Separator có Style riêng; handler mở menu nằm trong Guard; nút icon HistBtn
xsrc = open(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "ClaudePalette.xaml"), encoding="utf-8-sig").read()
check("F1: mọi <Separator> trong XAML có Style DarkSep (Style TargetType Separator); không có <Separator/> trần",
      "<Style x:Key='DarkSep' TargetType='Separator'>" in xsrc and "<Separator/>" not in xsrc and len(re.findall(r"<Separator ", xsrc)) == len(re.findall(r"<Separator Style='\{StaticResource DarkSep\}'/>", xsrc)) >= 1)
check("F3: Guard bắt mọi ngoại lệ và báo Note; handler mở menu Quản lý đặt skillMenu.IsOpen = true BÊN TRONG Guard, e.Handled ngoài Guard",
      "void Guard(Action a)" in src and "Lỗi palette: " in body_of("void Guard(")
      and re.search(r"manage\.MouseLeftButtonUp \+= \(s, e\) =>\s*\{\s*e\.Handled = true;\s*Guard\(\(\) => \{[^}]*skillMenu\.IsOpen = true; \}\);", src) is not None)
check("F2: không còn FillOldChats / submenu; ShowOldChats mở ContextMenu phẳng riêng (oldMenu), LeaveSoon là method dùng cho Closed",
      "FillOldChats" not in src and "void ShowOldChats(FrameworkElement target)" in src and "ContextMenu oldMenu;" in src and "void LeaveSoon()" in src and "oldMenu.Closed += (s, e) => Guard(LeaveSoon);" in src)
check("F4: HistBtn (IconBtn, E81C) trong XAML sau CaptureBtn; Click -> Guard(() => ShowOldChats(histBtn))",
      "x:Name='HistBtn' Style='{StaticResource IconBtn}' Content='&#xE81C;'" in xsrc and xsrc.find("x:Name='CaptureBtn'") < xsrc.find("x:Name='HistBtn'")
      and "histBtn.Click += (s, e) => Guard(() => ShowOldChats(histBtn));" in src)

# review 3.3.0 S1: tiến trình agy ấm được dùng lại cũng phải qua cổng SpawnProblem (cấu hình cấp máy / .agents xuất hiện sau khi đã spawn); lỗi -> KillLive + ném
sta = body_of("void StartTurnAi(")
check("S1: StartTurnAi gọi Prov.SpawnProblem TRƯỚC khi quyết giữ ấm; có vấn đề -> KillLive() + throw",
      "Prov.SpawnProblem(prov, Home, Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData))" in sta
      and 0 < sta.find("Prov.SpawnProblem(") < sta.find("bool warm =") and re.search(r"SpawnProblem\([^;]*;\s*if \(\w+ != null\) \{ KillLive\(\); throw new Exception\(\w+\); \}", sta) is not None)
# review 3.3.0 S4: agy chỉ nhận các biến CAD_CLAUDE_* có tên; ai-cli.ps1 trùng Providers.cs; không có tiền tố "CAD_" trần / BRIDGE
for nm in ("AgyKeep", "AgyKeepPrefix"):
    c = lits(pv, r"string\[\] " + nm + r" = \{([^}]*)\}")
    p_ = lits(ai, r"(?m)\$" + nm + r" = @\((.*)\)\s*$")  # AgyKeep có 'ProgramFiles(x86)': lấy tới ')' cuối dòng
    check("S4: ai-cli.ps1 $" + nm + " trùng Providers.cs (" + str(len(c)) + " literal)", len(c) > 0 and c == p_)
kp = lits(pv, r"string\[\] AgyKeepPrefix = \{([^}]*)\}")
kn = lits(pv, r"string\[\] AgyKeep = \{([^}]*)\}")
check("S4: AgyKeepPrefix không có 'CAD_' trần; không giữ CAD_CLAUDE_BRIDGE_*", "CAD_" not in kp and not any(x.startswith("CAD_CLAUDE_BRIDGE") for x in kn | kp) and {"CAD_CLAUDE_PIN_FILE", "CAD_CLAUDE_ACAD_PID", "CAD_CLAUDE_SKILL_DRAFTS", "CAD_CLAUDE_ATT_DIR", "CAD_CLAUDE_SKILLS"} <= kn)
# review 3.3.0 T4: xoá / đọc .skillerr có thể ném UnauthorizedAccessException (không chỉ IOException) -> không được thoát khỏi OnDone / Send
for fnm in ("void ShowSkillErr(", "SkillState ScanForTurn("):
    b_ = body_of(fnm)
    check("T4: " + fnm + "...) bắt cả IOException lẫn UnauthorizedAccessException quanh tệp .skillerr", "catch (IOException" in b_ and "catch (UnauthorizedAccessException" in b_ or "when (ex is IOException || ex is UnauthorizedAccessException)" in b_)
check("T3: DeletePin và CleanStalePins cũng xoá <PinFile>.skillerr (không để sót trong %TEMP%)", ".skillerr" in body_of("internal void DeletePin(") and ".skillerr" in body_of("static void CleanStalePins("))
check("T4: con MCP của Google nhận TEMP / TMP / PATH thật của palette (chỉ cho server.py, không cho agy)", all('"%s"' % v in body_of("void AcpHandshake(") for v in ("TEMP", "TMP", "PATH")))
pv_ = pv
check("T5: AgyKeepPrefix không có CAD_FAKE_; chữ CAD_FAKE_ chỉ ở nhánh có TestHooks.Home", "CAD_FAKE_" not in re.search(r"AgyKeepPrefix = \{([^}]*)\}", pv_).group(1) and all("TestHooks.Home" in l for l in pv_.splitlines() if "\"CAD_FAKE_\"" in l))
print(f"{cases - fail}/{cases} PASS")
sys.exit(fail)
