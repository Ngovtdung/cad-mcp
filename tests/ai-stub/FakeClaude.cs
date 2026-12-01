// Claude GIẢ (stream-json) cho tests\ui_send_fail.ps1 + tests\ui_send_fail_ai.ps1 (không mạng, không đăng nhập). Biên dịch bằng Add-Type (C# 5). Giữ ấm: mỗi dòng stdin = 1 lượt, chạy tới khi stdin đóng.
// Nhật ký FAKE_LOG (chỉ ghi số đếm / băm, KHÔNG ghi nội dung prompt): START|PID, SKILLSHA|<8 hex>|none (SHA-256 của khối <skill_index_K>...</skill_index_K> trong --append-system-prompt),
// SKILLENV|<CAD_CLAUDE_SKILLS>|unset, PROMPT|PID|turn|scen. FAKE_PIDFILE: mỗi lượt ghi 1 dòng pid. Kịch bản đọc từ tệp FAKE_SCEN MỖI lượt: "ok" | "skillerr"
// (skillerr = ghi "missing|zz" + 1 dòng rác vào <CAD_CLAUDE_PIN_FILE>.skillerr như server.py khi load_skill lỗi, rồi trả kết quả).
// 3.3.2 B3: kịch bản "noresume" (đọc lúc khởi động): có --resume -> sau dòng stdin đầu, ĐÚNG 1 dòng result/error_during_execution (is_error, num_turns 0, session_id = id lạ), stderr "No conversation found
// with session ID: <id>", thoát 1, KHÔNG có init (P-H3a). Nhật ký RECAP|co|khong: dòng stdin có khối <lich_su_cu_> hay không (chỉ cờ, không nội dung).
// 3.3.2: phát system/init với session_id (GUID cố định, hoặc id của --resume) ngay khi khởi động, như claude thật; nhật ký RESUME|<id của --resume | none>.
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Diagnostics;

public static class FakeClaude
{
    static string Log = Environment.GetEnvironmentVariable("FAKE_LOG");
    static void L(string s) { if (Log != null) File.AppendAllText(Log, s + "\n", new UTF8Encoding(false)); }
    static string Sha8(string s) { using (var h = SHA256.Create()) return BitConverter.ToString(h.ComputeHash(new UTF8Encoding(false).GetBytes(s))).Replace("-", "").ToLowerInvariant().Substring(0, 8); }
    static string Scen()
    {
        try { string f = Environment.GetEnvironmentVariable("FAKE_SCEN"); if (f != null && File.Exists(f)) return File.ReadAllText(f).Trim(); } catch (Exception) { }
        return "ok";
    }

    public static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        int pid = Process.GetCurrentProcess().Id;
        L("START|PID=" + pid);
        Match rm = Regex.Match(Environment.CommandLine, "--resume ([0-9a-fA-F-]{36})");
        L("RESUME|" + (rm.Success ? rm.Groups[1].Value : "none"));
        string sid = rm.Success ? rm.Groups[1].Value : "c1a0de00-0000-4000-8000-00000000f4c1";
        if (rm.Success && Scen() == "noresume")
        {
            string first = Console.In.ReadLine();
            string pf0 = Environment.GetEnvironmentVariable("FAKE_PIDFILE");
            if (pf0 != null) File.AppendAllText(pf0, pid + "\n");
            L("PROMPT|PID=" + pid + "|turn=1|scen=noresume");
            L("RECAP|" + (first != null && first.Contains("lich_su_cu_") ? "co" : "khong"));
            Console.Out.WriteLine("{\"type\":\"result\",\"subtype\":\"error_during_execution\",\"is_error\":true,\"num_turns\":0,\"session_id\":\"" + sid + "\"}");
            Console.Out.Flush();
            Console.Error.WriteLine("No conversation found with session ID: " + sid);
            return 1;
        }
        Console.Out.WriteLine("{\"type\":\"system\",\"subtype\":\"init\",\"session_id\":\"" + sid + "\"}");
        Console.Out.Flush();
        Match am = Regex.Match(Environment.CommandLine, "--append-system-prompt \"([^\"]*)\"");
        string ap = am.Success ? am.Groups[1].Value : "";
        int i = ap.IndexOf("<skill_index_");
        int j = i < 0 ? -1 : ap.IndexOf("</skill_index_", i);
        int e = j < 0 ? -1 : ap.IndexOf('>', j);
        L("SKILLSHA|" + (i >= 0 && e > i ? Sha8(ap.Substring(i, e - i + 1)) : "none"));
        string se = Environment.GetEnvironmentVariable("CAD_CLAUDE_SKILLS");
        L("SKILLENV|" + (se == null ? "unset" : se));
        string pf = Environment.GetEnvironmentVariable("FAKE_PIDFILE");
        int turns = 0;
        string line;
        while ((line = Console.In.ReadLine()) != null)
        {
            turns++;
            string sc = Scen();
            if (pf != null) File.AppendAllText(pf, pid + "\n");
            L("PROMPT|PID=" + pid + "|turn=" + turns + "|scen=" + sc);
            L("RECAP|" + (line.Contains("lich_su_cu_") ? "co" : "khong"));
            if (sc == "skillerr")
            {
                string pin = Environment.GetEnvironmentVariable("CAD_CLAUDE_PIN_FILE");
                if (pin != null) File.AppendAllText(pin + ".skillerr", "missing|zz\nrác không đúng dạng\n", new UTF8Encoding(false));
            }
            Console.Out.WriteLine("{\"type\":\"assistant\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"claude ok " + turns + "\"}]}}");
            Console.Out.WriteLine("{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":false,\"result\":\"ok\",\"duration_ms\":1,\"duration_api_ms\":1,\"num_turns\":1,\"usage\":{\"input_tokens\":1,\"output_tokens\":1}}");
            Console.Out.Flush();
        }
        return 0;
    }
}
