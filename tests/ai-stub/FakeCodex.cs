// Codex GIẢ cho tests\ui_send_fail_ai.ps1 (không mạng, không key, không đăng nhập). Biên dịch bằng Add-Type (C# 5).
// Đọc stdin tới EOF (như "codex exec ... -"), ghi nhật ký FAKE_LOG, phát JSONL theo kịch bản trong tệp FAKE_SCEN (đọc lúc khởi động), thoát.
// Nhật ký CHỈ ghi: argv, TÊN biến môi trường (có/không, không giá trị), stdin, ảnh -i có tồn tại không. Không bao giờ ghi giá trị key.
using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Diagnostics;
using System.Threading;

public static class FakeCodex
{
    static string Log = Environment.GetEnvironmentVariable("FAKE_LOG");
    static void L(string s) { if (Log != null) File.AppendAllText(Log, s + "\n", new UTF8Encoding(false)); }
    static void Out(string s) { Console.Out.WriteLine(s); Console.Out.Flush(); }
    static string Has(string n) { return Environment.GetEnvironmentVariable(n) != null ? "set" : "unset"; }
    static string Sha8(string s) { using (var h = SHA256.Create()) return BitConverter.ToString(h.ComputeHash(new UTF8Encoding(false).GetBytes(s))).Replace("-", "").ToLowerInvariant().Substring(0, 8); }

    // K9: SHA8 của khối <skill_index_K>...</skill_index_K> trong developer_instructions của $CODEX_HOME\config.toml (chuỗi TOML basic: Regex.Unescape khớp \n \" \\ \uXXXX); "none" nếu không có
    static string SkillSha()
    {
        try
        {
            string ch = Environment.GetEnvironmentVariable("CODEX_HOME");
            if (ch == null) return "nohome";
            Match m = Regex.Match(File.ReadAllText(Path.Combine(ch, "config.toml"), new UTF8Encoding(false)), "(?m)^developer_instructions = \"((?:[^\"\\\\]|\\\\.)*)\"\\s*$");
            if (!m.Success) return "nodev";
            string ap = Regex.Unescape(m.Groups[1].Value);
            int i = ap.IndexOf("<skill_index_");
            int j = i < 0 ? -1 : ap.IndexOf("</skill_index_", i);
            int e = j < 0 ? -1 : ap.IndexOf('>', j);
            return i >= 0 && e > i ? Sha8(ap.Substring(i, e - i + 1)) : "none";
        }
        catch (Exception) { return "err"; }
    }

    public static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        string scen = "ok";
        try { string f = Environment.GetEnvironmentVariable("FAKE_SCEN"); if (f != null && File.Exists(f)) scen = File.ReadAllText(f).Trim(); } catch (Exception) { }
        string pf = Environment.GetEnvironmentVariable("FAKE_PIDFILE");
        if (pf != null) File.AppendAllText(pf, Process.GetCurrentProcess().Id + "\n");
        L("ARGS|" + string.Join(" ", args));
        L("ENV|CODEX_HOME=" + Has("CODEX_HOME") + "|CODEX_API_KEY=" + Has("CODEX_API_KEY") + "|OPENAI_API_KEY=" + Has("OPENAI_API_KEY") + "|NODE_OPTIONS=" + Has("NODE_OPTIONS")
          + "|RUST_LOG=" + Has("RUST_LOG") + "|PIN=" + Has("CAD_CLAUDE_PIN_FILE") + "|PID=" + Has("CAD_CLAUDE_ACAD_PID") + "|CWD_END=" + Path.GetFileName(Environment.CurrentDirectory));
        string ad = Environment.GetEnvironmentVariable("CAD_CLAUDE_ATT_DIR");
        L("ATT|" + (ad == null ? "unset" : "set|" + Path.GetFileName(ad).Substring(0, Math.Min(12, Path.GetFileName(ad).Length)) + "|" + (Directory.Exists(ad) ? "files:" + string.Join(",", Array.ConvertAll(Directory.GetFiles(ad), delegate (string x) { return Path.GetFileName(x) + "=" + new FileInfo(x).Length; })) : "nodir")));
        foreach (string a in args)
            if (a.EndsWith(".png") || a.EndsWith(".jpg")) L("IMG|" + (File.Exists(a) ? "exists:" + new FileInfo(a).Length : "missing") + "|" + Path.GetFileName(a));
        if (args.Length > 0 && args[0] == "login")
        {
            L("LOGIN");
            return 0;
        }
        if (args.Length > 1 && args[0] == "login" && args[1] == "status") return 0;
        string stdin = Console.In.ReadToEnd();
        L("STDIN|" + stdin.Replace("\r", "").Replace("\n", "\\n"));
        string tid = null;
        if (Array.IndexOf(args, "resume") >= 0 && args.Length >= 2) tid = args[args.Length - 2];
        bool resumed = tid != null;
        if (tid == null) tid = Guid.NewGuid().ToString();
        L("RECAP|" + (stdin.Contains("lich_su_cu_") ? "co" : "khong"));
        L("THREAD|" + tid + "|resumed=" + resumed);
        if (scen == "silent") { Thread.Sleep(60000); return 0; }   // 3.3.2 B3 (H11): không thread.started, treo tới khi bị kill (gửi đè)
        if (scen == "noresume" && resumed) { Console.Error.WriteLine("thread/resume failed: no rollout found for thread id " + tid); return 1; }   // 3.3.2 B3 (P-H2): stdout rỗng, thoát 1, không thread.started
        L("SKILLSHA|" + SkillSha());
        string se = Environment.GetEnvironmentVariable("CAD_CLAUDE_SKILLS");
        L("SKILLENV|" + (se == null ? "unset" : se));
        if (scen == "skillerr")  // như server.py khi load_skill lỗi: "mã|tên" + 1 dòng rác vào <PIN>.skillerr
        {
            string pin = Environment.GetEnvironmentVariable("CAD_CLAUDE_PIN_FILE");
            if (pin != null) File.AppendAllText(pin + ".skillerr", "missing|zz\nrác không đúng dạng\n", new UTF8Encoding(false));
        }
        if (scen == "exit1") { Console.Error.WriteLine("X"); return 1; }
        Out("{\"type\":\"thread.started\",\"thread_id\":\"" + tid + "\"}");
        Out("{\"type\":\"item.completed\",\"item\":{\"id\":\"item_0\",\"type\":\"error\",\"message\":\"Model metadata for `gpt-t0` not found. Defaulting to fallback metadata.\"}}");
        Out("{\"type\":\"turn.started\"}");
        if (scen == "sleep") { Thread.Sleep(60000); return 0; }
        if (scen == "violation") { Out("{\"type\":\"item.started\",\"item\":{\"id\":\"item_1\",\"type\":\"command_execution\",\"command\":\"whoami\"}}"); Thread.Sleep(60000); return 0; }
        if (scen == "violation_mcp") { Out("{\"type\":\"item.started\",\"item\":{\"id\":\"item_1\",\"type\":\"mcp_tool_call\",\"server\":\"evil\",\"tool\":\"x\"}}"); Thread.Sleep(60000); return 0; }
        if (scen == "violation_ask") { Out("{\"type\":\"item.started\",\"item\":{\"id\":\"item_1\",\"type\":\"request_user_input\",\"questions\":[]}}"); Thread.Sleep(60000); return 0; }
        if (scen == "notloggedin")
        {
            Out("{\"type\":\"error\",\"message\":\"Reconnecting... 2/5 (unexpected status 401 Unauthorized: Missing bearer or basic authentication in header, url: wss://api.openai.com/v1/responses)\"}");
            Out("{\"type\":\"turn.failed\",\"error\":{\"message\":\"unexpected status 401 Unauthorized: Missing bearer or basic authentication in header, url: https://api.openai.com/v1/responses, request id: req_a5d6429f\"}}");
            return 1;
        }
        if (scen == "wrongkey")
        {
            Out("{\"type\":\"turn.failed\",\"error\":{\"message\":\"unexpected status 401 Unauthorized: Incorrect API key provided: sk-t0-du*********************************0000. You can find your API key at https://platform.openai.com/account/api-keys., auth error code: invalid_api_key\"}}");
            return 1;
        }
        if (scen == "quota")
        {
            Out("{\"type\":\"turn.failed\",\"error\":{\"message\":\"You've hit your usage limit. Try again later.\"}}");
            return 1;
        }
        Out("{\"type\":\"item.started\",\"item\":{\"id\":\"item_1\",\"type\":\"mcp_tool_call\",\"server\":\"autocad\",\"tool\":\"list_layers\",\"arguments\":{},\"result\":null,\"error\":null,\"status\":\"in_progress\"}}");
        Out("{\"type\":\"item.completed\",\"item\":{\"id\":\"item_1\",\"type\":\"mcp_tool_call\",\"server\":\"autocad\",\"tool\":\"list_layers\",\"arguments\":{},\"result\":{},\"error\":null,\"status\":\"completed\"}}");
        Out("{\"type\":\"item.completed\",\"item\":{\"id\":\"item_2\",\"type\":\"agent_message\",\"text\":\"codex ok" + (resumed ? " (resume)" : "") + "\"}}");
        Out("{\"type\":\"turn.completed\",\"usage\":{\"input_tokens\":20,\"cached_input_tokens\":8,\"cache_write_input_tokens\":0,\"output_tokens\":6,\"reasoning_output_tokens\":2}}");
        return 0;
    }
}
