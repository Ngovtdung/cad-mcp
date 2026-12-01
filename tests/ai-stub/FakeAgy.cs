// Antigravity (agy) ACP GIẢ cho tests\ui_send_fail_ai.ps1 (không mạng, không key, không đăng nhập thật). Biên dịch bằng Add-Type (C# 5). Giữ ấm: đọc dòng JSON-RPC cho tới khi stdin đóng.
// Dạng sự kiện theo P2b/P2c đã đo (docs\spec-antigravity.md §8, §10): tool_call{toolCallId,name:"mcp_autocad_<tool>",kind:"other",title,status}, request_permission toolCall{name,kind} + options allow/deny,
// session/new trả configOptions (model, thought_level) + _meta.antigravity.tier. Nhật ký FAKE_LOG chỉ ghi: method, id, cờ có/không của biến môi trường (KHÔNG ghi giá trị bí mật), PID, session id.
// Kịch bản đọc từ tệp FAKE_SCEN MỖI lượt prompt. Chỉ khai báo kịch bản ở đây; test nào dùng xem tests\ui_send_fail_ai.ps1.
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Diagnostics;
using System.Threading;

public static class FakeAgy
{
    static string Log = Environment.GetEnvironmentVariable("CAD_FAKE_LOG");
    static int turns = 0;
    static FileStream crashHold;   // bug 3.3.0 (gui de): agy that mo crashes\crash_<pid>_<guid>.log luc khoi dong va giu suot doi tien trinh
    static void L(string s) { if (Log != null) File.AppendAllText(Log, s + "\n", new UTF8Encoding(false)); }
    static void Out(string s) { Console.Out.WriteLine(s); Console.Out.Flush(); }
    static string Has(string n) { return Environment.GetEnvironmentVariable(n) != null ? "set" : "unset"; }
    static string Scen()
    {
        try { string f = Environment.GetEnvironmentVariable("CAD_FAKE_SCEN"); if (f != null && File.Exists(f)) return File.ReadAllText(f).Trim(); } catch (Exception) { }
        return "ok";
    }
    static string Upd(string sid, string u) { return "{\"jsonrpc\":\"2.0\",\"method\":\"session/update\",\"params\":{\"sessionId\":\"" + sid + "\",\"update\":" + u + "}}"; }
    static string EnvSha(string line, string n) { Match m = Regex.Match(line, "\"name\"\\s*:\\s*\"" + n + "\"\\s*,\\s*\"value\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\""); return m.Success ? Sha8(Regex.Unescape(m.Groups[1].Value)) : "absent"; }
    static string Sha8(string s) { using (var h = SHA256.Create()) return BitConverter.ToString(h.ComputeHash(new UTF8Encoding(false).GetBytes(s))).Replace("-", "").ToLowerInvariant().Substring(0, 8); }
    static string Tool(string id, string name, string kind, string status) { return "{\"sessionUpdate\":\"tool_call\",\"toolCallId\":\"" + id + "\",\"name\":\"" + name + "\",\"kind\":\"" + kind + "\",\"title\":\"Run " + name + "\",\"status\":\"" + status + "\"}"; }
    static string Perm(int id, string sid, string name, string kind)
    {
        return "{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"method\":\"session/request_permission\",\"params\":{\"sessionId\":\"" + sid + "\",\"toolCall\":{\"toolCallId\":\"p" + id + "\""
            + (name == null ? "" : ",\"name\":\"" + name + "\"") + (kind == null ? "" : ",\"kind\":\"" + kind + "\"") + "},\"options\":[{\"optionId\":\"allow\",\"kind\":\"allow_once\"},{\"optionId\":\"deny\",\"kind\":\"reject_once\"}]}}";
    }

    const string Cfg = "\"configOptions\":[{\"id\":\"model\",\"options\":[{\"value\":\"gemini-4-neon\"},{\"value\":\"gemini-3.8-flash\"}]},{\"id\":\"thought_level\",\"options\":[{\"value\":\"low\"},{\"value\":\"high\"}]}],"
        + "\"_meta\":{\"antigravity\":{\"tier\":{\"name\":\"Google AI Pro\",\"id\":\"g1-pro-tier\"}}}";

    // ghi METa / SKILLSHA / SKILLENV / MCPENV từ dòng session/new|load
    static void LogSession(string line)
    {
        Match sp = Regex.Match(line, "\"systemPrompt\"\\s*:\\s*\\{\\s*\"append\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
        L("META|systemPrompt=" + (sp.Success ? "present" : "absent"));
        if (sp.Success)
        {
            string ap = Regex.Unescape(sp.Groups[1].Value.Replace("\\u003c", "<").Replace("\\u003e", ">"));
            int i = ap.IndexOf("<skill_index_");
            int j = i < 0 ? -1 : ap.IndexOf("</skill_index_", i);
            int e = j < 0 ? -1 : ap.IndexOf('>', j);
            L("SKILLSHA|" + (i >= 0 && e > i ? Sha8(ap.Substring(i, e - i + 1)) : "none"));
        }
        Match ev = Regex.Match(line, "\"name\"\\s*:\\s*\"CAD_CLAUDE_SKILLS\"\\s*,\\s*\"value\"\\s*:\\s*\"([^\"]*)\"");
        L("SKILLENV|" + (ev.Success ? ev.Groups[1].Value : "unset"));
        Match gk = Regex.Match(line, "\"name\"\\s*:\\s*\"GEMINI_API_KEY\"\\s*,\\s*\"value\"\\s*:\\s*\"([^\"]*)\"");
        Match up = Regex.Match(line, "\"name\"\\s*:\\s*\"USERPROFILE\"\\s*,\\s*\"value\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
        L("MCPENV|GEMINI_API_KEY=" + (!gk.Success ? "absent" : gk.Groups[1].Value == "" ? "empty" : "set") + "|USERPROFILE=" + (up.Success ? (up.Groups[1].Value.Contains("agy-home") ? "other" : "real") : "absent"));
        L("MCPENVB|TEMP=" + EnvSha(line, "TEMP") + "|TMP=" + EnvSha(line, "TMP") + "|PATH=" + EnvSha(line, "PATH"));
    }

    // 3.3.1 (spec-login-autolink §4.1): ACP authenticate theo kịch bản login_*. Luôn quay lại vòng đọc stdin (agy thật không tự thoát)
    const string LeakUrl = "https://accounts.google.com/o/oauth2/auth?client_id=x&state=ST4TE&redirect_uri=y", LeakCode = "code=4/0AbLEAK", LeakMail = "leak.user@example.com";
    static void Auth(string line)
    {
        int pid = Process.GetCurrentProcess().Id;
        Match mi = Regex.Match(line, "\"methodId\"\\s*:\\s*\"([^\"]*)\"");
        L("AUTH|PID=" + pid + "|" + mi.Groups[1].Value + "|meta=" + (line.Contains("\"_meta\"") ? "present" : "absent"));
        string sc = Scen();
        if (sc == "login_ok")
        {
            Process.Start(new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName, "--browser-standin") { UseShellExecute = false });   // giả trình duyệt (D2)
            Thread.Sleep(1000);
            Out("{\"jsonrpc\":\"2.0\",\"id\":2,\"result\":{\"_meta\":{\"antigravity\":{\"tier\":{\"name\":\"Google AI Pro\",\"id\":\"g1-pro-tier\"}}}}}");
        }
        else if (sc == "login_error") Out("{\"jsonrpc\":\"2.0\",\"id\":2,\"error\":{\"code\":-32000,\"message\":\"Authentication failed\"}}");
        else if (sc == "login_error_leak")
        {
            foreach (string x in new[] { LeakUrl, LeakCode, LeakMail }) { Console.Error.WriteLine(x); Out(x); }
            Out("{\"jsonrpc\":\"2.0\",\"id\":2,\"error\":{\"code\":\"abc\",\"message\":\"" + LeakUrl + " " + LeakCode + " " + LeakMail + "\"}}");
        }
        else if (sc == "login_paste") Console.Error.WriteLine("Then paste the authorization code, or the full URL of the page you land on, and press Enter:");
        else if (sc == "login_paste_stdout") Out("Then paste the authorization code, or the full URL of the page you land on, and press Enter:");
        else if (sc == "login_paste_json") Out("{\"jsonrpc\":\"2.0\",\"method\":\"x/info\",\"params\":{\"message\":\"Then paste the authorization code, or the full URL of the page you land on\"}}");   // 3.3.1 F7: lời đòi dán mã nằm TRONG một notification JSON (không id, không session/)
        else if (sc == "login_spoof") Out("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"x\",\"params\":{}}");
        else if (sc == "login_update") Out(Upd("s", Tool("run_command__1", "run_command", "execute", "in_progress")));
        // login_hang (và mọi kịch bản khác): không làm gì
    }

    public static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        Console.InputEncoding = new UTF8Encoding(false);
        // 3.3.1: giả trình duyệt do agy mở (rundll32 -> trình duyệt). KIỂM ĐẦU TIÊN: không ghi PIDFILE / START, không đọc stdin, sống 20 s
        if (Array.IndexOf(args, "--browser-standin") >= 0) { L("BROWSER|PID=" + Process.GetCurrentProcess().Id); Thread.Sleep(20000); return 0; }
        string pf = Environment.GetEnvironmentVariable("CAD_FAKE_PIDFILE");
        if (pf != null) File.AppendAllText(pf, Process.GetCurrentProcess().Id + "\n");
        string up = Environment.GetEnvironmentVariable("USERPROFILE");
        L("START|PID=" + Process.GetCurrentProcess().Id + "|ARGS=" + string.Join(" ", args));
        L("ENV|USERPROFILE=" + (up == null ? "unset" : Path.GetFileName(up.TrimEnd('\\'))) + "|GEMINI_API_KEY=" + Has("GEMINI_API_KEY") + "|NO_BROWSER=" + Has("NO_BROWSER") + "|GEMINI_CLI_HOME=" + Has("GEMINI_CLI_HOME")
          + "|NODE_OPTIONS=" + Has("NODE_OPTIONS") + "|CLOUD_CODE_URL=" + Has("CLOUD_CODE_URL") + "|FOO=" + Has("FOO") + "|PIN=" + Has("CAD_CLAUDE_PIN_FILE") + "|CWD_END=" + Path.GetFileName(Environment.CurrentDirectory) + "|ATT=" + Has("CAD_CLAUDE_ATT_DIR"));
        if (Environment.GetEnvironmentVariable("CAD_FAKE_CRASHHOLD") == "1")
        {
            int gi = Array.IndexOf(args, "--gemini-dir");
            if (gi >= 0 && gi + 1 < args.Length)
            {
                string cd = Path.Combine(args[gi + 1], "antigravity-cli", "crashes");
                Directory.CreateDirectory(cd);
                crashHold = new FileStream(Path.Combine(cd, "crash_" + Process.GetCurrentProcess().Id + "_" + Guid.NewGuid().ToString("N") + ".log"), FileMode.Create, FileAccess.Write, FileShare.Read);
                L("CRASHHOLD|held");
            }
        }
        if (Array.IndexOf(args, "--login") >= 0) { L("LOGIN|argv"); if (Scen() == "console_hold") Thread.Sleep(30000); return 0; }   // 3.3.1: console_hold = cửa sổ đăng nhập còn mở
        string sid = null;
        string line;
        while ((line = Console.In.ReadLine()) != null)
        {
            L("IN|PID=" + Process.GetCurrentProcess().Id);   // 3.3.1: đếm số dòng stdin (đăng nhập ẩn chỉ được ghi đúng 2 dòng)
            Match mm = Regex.Match(line, "\"method\"\\s*:\\s*\"([^\"]+)\"");
            Match im = Regex.Match(line, "\"id\"\\s*:\\s*(\\d+)");
            if (!mm.Success)
            {
                string oid = Regex.Match(line, "\"optionId\":\"([^\"]*)\"").Groups[1].Value;
                if (im.Success && int.Parse(im.Groups[1].Value) >= 900 && line.Contains("\"outcome\"")) L("PERMREPLY|" + (oid != "" ? oid : line.Contains("cancelled") ? "cancelled" : "?"));
                else L("REPLY|" + oid + "|" + (line.Contains("cancelled") ? "cancelled" : "") + (line.Contains("-32601") ? "-32601" : ""));
                continue;
            }
            string m = mm.Groups[1].Value, id = im.Success ? im.Groups[1].Value : "0";
            L("RPC|" + m + "|" + id);
            if (m == "authenticate") { Auth(line); continue; }
            if (m == "initialize" && Scen() == "silent_init") { Console.Error.WriteLine("startup warning: still warming up"); continue; }
            if (m == "initialize")
                Out("{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"result\":{\"protocolVersion\":1,\"agentCapabilities\":{\"loadSession\":true,\"promptCapabilities\":{\"image\":true,\"audio\":false,\"embeddedContext\":true}},"
                    + "\"authMethods\":[{\"id\":\"oauth-personal\"},{\"id\":\"gemini-api-key\"}],\"_meta\":{\"antigravity\":{\"tier\":true,\"systemPrompt\":{\"append\":true}}}}}");
            else if (m == "session/new")
            {
                sid = Guid.NewGuid().ToString();
                L("NEW|" + sid + "|mcp=" + (line.Contains("\"name\":\"autocad\"") ? "autocad" : "none"));
                LogSession(line);
                if (Scen() == "notloggedin" || Scen() == "logged_out") { if (Scen() == "notloggedin") Console.Error.WriteLine("You are not logged into Antigravity."); Out("{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"error\":{\"code\":-32000,\"message\":\"Authentication required\"}}"); continue; }
                if (Scen() == "badsid") { Out("{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"result\":{\"sessionId\":\"khong-phai-guid\"}}"); continue; }
                Out("{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"result\":{\"sessionId\":\"" + sid + "\"," + Cfg + "}}");
            }
            else if (m == "session/load")
            {
                sid = Regex.Match(line, "\"sessionId\"\\s*:\\s*\"([^\"]+)\"").Groups[1].Value;
                L("LOAD|" + sid);
                LogSession(line);
                if (Scen() == "loadempty") { Out("{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"result\":{" + Cfg + "}}"); continue; }   // 3.3.2 B3 (P-H1 D): sid không có thật -> OK, KHÔNG phát lại gì
                if (Scen() == "loadfail") { Out("{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"error\":{\"code\":-32603,\"message\":\"Session not found\"}}"); continue; }
                // replay lịch sử TRƯỚC phản hồi: gồm cả tool_call built-in (không được tính là vi phạm khi đang Loading)
                Out(Upd(sid, "{\"sessionUpdate\":\"user_message_chunk\",\"content\":{\"type\":\"text\",\"text\":\"cu\"}}"));
                Out(Upd(sid, Tool("run_command__1", "run_command", "execute", "in_progress")));
                Out(Upd(sid, "{\"sessionUpdate\":\"agent_message_chunk\",\"content\":{\"type\":\"text\",\"text\":\"TRA-LOI-CU\"}}"));
                Out("{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"result\":{" + Cfg + "}}");
            }
            else if (m == "session/set_config_option")
            {
                Match cm = Regex.Match(line, "\"configId\"\\s*:\\s*\"([^\"]*)\""), vm = Regex.Match(line, "\"value\"\\s*:\\s*\"([^\"]*)\"");
                L("SETCFG|" + cm.Groups[1].Value + "|" + vm.Groups[1].Value);
                if (Scen() == "badcfg") Out("{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"error\":{\"code\":-32602,\"message\":\"invalid config\"}}");
                else Out("{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"result\":{}}");
            }
            else if (m == "session/prompt")
            {
                turns++;
                string sc = Scen();
                L("PROMPT|PID=" + Process.GetCurrentProcess().Id + "|turn=" + turns + "|sid=" + sid + "|image=" + line.Contains("\"mimeType\":\"image/png\"") + "|pdf=" + line.Contains("\"mimeType\":\"application/pdf\"")
                  + "|resource=" + line.Contains("\"resource\"") + "|scen=" + sc);
                L("NUDGEDET|foreign=" + line.Contains("X_y") + "|generic=" + line.Contains("tool d\u1ef1ng s\u1eb5n") + "|search=" + line.Contains("tool search_web"));   // 3.3.1 L1: câu nhắc không chứa tên tool lạ
                L("RECAP|" + (line.Contains("lich_su_cu_") ? "co" : "khong"));   // 3.3.2 B3
                L("NUDGE|" + (line.Contains("mcp_autocad_*") ? "present" : "absent"));   // bug 3.3.0 guard: "mcp_autocad_*" chỉ có trong câu nhắc sau vi phạm (tin nhắn thường không có); không ghi chữ
                Out(Upd(sid, "{\"sessionUpdate\":\"available_commands_update\",\"availableCommands\":[]}"));
                if (sc == "sleep") { Thread.Sleep(60000); continue; }
                if (sc == "quota") { Out("{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"error\":{\"code\":429,\"message\":\"RESOURCE_EXHAUSTED: Quota exceeded for quota metric\"}}"); continue; }
                if (sc == "noteligible") { Out("{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"error\":{\"code\":403,\"message\":\"Eligibility check failed: not eligible\"}}"); continue; }
                if (sc == "violation_foreign") { Out(Upd(sid, Tool("X_y_l\u1ea1__1", "X_y_l\u1ea1", "other", "completed"))); Thread.Sleep(60000); continue; }   // 3.3.1 L1: tên tool lạ (có ký tự ngoài bảng chữ)
                if (sc == "violation_search") { Out(Upd(sid, Tool("search_web__1", "search_web", "other", "completed"))); Thread.Sleep(60000); continue; }
                if (sc == "swarm_inprogress") { Out(Upd(sid, Tool("swarm__1", "swarm", "other", "in_progress"))); Thread.Sleep(60000); continue; }
                if (sc == "tc_kind_edit") { Out(Upd(sid, Tool("mcp_autocad_x__1", "mcp_autocad_x", "edit", "in_progress"))); Thread.Sleep(60000); continue; }
                if (sc == "upd_unknown") { Out(Upd(sid, "{\"sessionUpdate\":\"subagent_update\",\"content\":{}}")); Thread.Sleep(60000); continue; }
                if (sc == "tcu_unknown_id") { Out(Upd(sid, "{\"sessionUpdate\":\"tool_call_update\",\"toolCallId\":\"khong-co\",\"status\":\"completed\"}")); Thread.Sleep(60000); continue; }
                if (sc == "tcu_rename")
                {
                    Out(Upd(sid, Tool("mcp_autocad_x__1", "mcp_autocad_x", "other", "in_progress")));
                    Out(Upd(sid, "{\"sessionUpdate\":\"tool_call_update\",\"toolCallId\":\"mcp_autocad_x__1\",\"name\":\"run_command\",\"status\":\"in_progress\"}"));
                    Thread.Sleep(60000); continue;
                }
                if (sc == "perm_shell") { Out(Perm(900, sid, "run_command", "execute")); Thread.Sleep(60000); continue; }
                if (sc == "perm_read_outside") { Out(Perm(900, sid, "read_file", "read")); Thread.Sleep(60000); continue; }
                if (sc == "perm_noname") { Out(Perm(900, sid, null, "other")); Thread.Sleep(60000); continue; }
                if (sc == "perm_fake_autocad") { Out(Perm(900, sid, "mcp_autocad_x; rm", "other")); Thread.Sleep(60000); continue; }
                if (sc == "perm_autocad") { Out(Perm(900, sid, "mcp_autocad_x", "other")); Out("{\"jsonrpc\":\"2.0\",\"id\":902,\"method\":\"fs/read_text_file\",\"params\":{\"path\":\"x\"}}"); Thread.Sleep(300); }
                if (sc == "skillerr")
                {
                    string pin = Environment.GetEnvironmentVariable("CAD_CLAUDE_PIN_FILE");
                    if (pin != null) File.AppendAllText(pin + ".skillerr", "missing|zz\nrác không đúng dạng\n", new UTF8Encoding(false));
                }
                if (sc != "text")
                {
                    string tc = "mcp_autocad_get_drawing_info__" + turns;
                    Out(Upd(sid, Tool(tc, "mcp_autocad_get_drawing_info", "other", "in_progress")));
                    Out(Upd(sid, "{\"sessionUpdate\":\"tool_call_update\",\"toolCallId\":\"" + tc + "\",\"status\":\"completed\"}"));
                }
                if (sc != "toolonly")  // toolonly: lượt chỉ gọi tool, không có chữ trả lời (R1: không được in lại câu của lượt trước)
                {
                    Out(Upd(sid, "{\"sessionUpdate\":\"agent_message_chunk\",\"content\":{\"type\":\"text\",\"text\":\"google \"}}"));
                    Out(Upd(sid, "{\"sessionUpdate\":\"agent_message_chunk\",\"content\":{\"type\":\"text\",\"text\":\"ok " + turns + "\"}}"));
                }
                Out(Upd(sid, "{\"sessionUpdate\":\"usage_update\",\"used\":1,\"size\":2}"));
                Out("{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"result\":{\"stopReason\":\"end_turn\",\"usage\":{\"inputTokens\":20,\"outputTokens\":6,\"cachedReadTokens\":8,\"totalTokens\":26}}}");
            }
        }
        return 0;
    }
}
