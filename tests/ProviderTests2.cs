// Kiểm pha 2 của Providers.cs: Args, Normalize (codex JSONL / gemini ACP) trên fixture THẬT từ T0 (tests\fixtures-ai), guard tool, BuildInput, AuthHint, ACP. Phần của AttachTests (partial)
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using ClaudeCad;

static partial class AttachTests
{
    static Dictionary<string, object> J(string s) { return (Dictionary<string, object>)new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(s); }
    static List<string> FxLines(string name)
    {
        return File.ReadAllLines(Path.Combine(Attach.Home, "tests", "fixtures-ai", name), Encoding.UTF8).Where(l => l.Trim() != "").ToList();
    }

    // Một dòng tóm tắt cho mỗi sự kiện chuẩn hoá: system/<sub>, text:<chữ>, tool_use:<tên>#<id>, tool_result#<id>, result:ok|err, violation:<nhãn>, errlog
    static string SumEv(Dictionary<string, object> e)
    {
        string t = (string)e["type"];
        if (t == "system") return "system/" + e["subtype"];
        if (t == "violation") return "violation:" + e["why"];
        if (t == "errlog") return "errlog";
        if (t == "result") return "result:" + (true.Equals(e["is_error"]) ? "err" : "ok");
        var c = (Dictionary<string, object>)((System.Collections.IEnumerable)((Dictionary<string, object>)e["message"])["content"]).Cast<object>().First();
        string ct = (string)c["type"];
        if (ct == "text") return "text:" + c["text"];
        if (ct == "tool_use") return "tool_use:" + c["name"] + "#" + c["id"];
        return "tool_result#" + c["tool_use_id"];
    }
    static List<string> Feed(string prov, ProvState st, IEnumerable<string> lines, TurnPerf perf)
    {
        var o = new List<string>();
        foreach (string l in lines)
            foreach (var e in Prov.Normalize(prov, J(l), st)) { o.Add(SumEv(e)); if (perf != null) perf.OnEvent(e, 5); }
        return o;
    }
    static string Joined(IEnumerable<string> l) { return string.Join(" | ", l.ToArray()); }

    static void ProviderTests2()
    {
        string H = "C:\\H";

        // ---- model / effort / registry theo provider ----
        Eq("model claude: 3.1.1", string.Join(",", Prov.ModelItems("claude", "D")), "D,sonnet,opus,haiku,fable");
        Eq("model gemini: 6 model của agy 1.5.13 (D11)", string.Join(",", Prov.ModelItems("gemini", "D")), "D,gemini-4-neon,gemini-4-argon,gemini-4-hydrogen,gemini-3.8-flash,claude-opus-5-5,claude-sonnet-5-5");
        Check("model codex: Mặc định + danh sách ghim", Prov.ModelItems("codex", "D")[0] == "D" && Prov.ModelItems("codex", "D").Length == 5, null);
        Eq("effort codex: bỏ ultra", string.Join(",", Prov.EffortItems("codex", "D")), "D,low,medium,high,xhigh,max");
        Eq("effort gemini: mặc định + low..xhigh (D11)", string.Join(",", Prov.EffortItems("gemini", "D")), "D,low,medium,high,xhigh");
        Eq("regname: claude giữ Model", Prov.RegName("Model", "claude"), "Model");
        Eq("regname: codex Effort", Prov.RegName("Effort", "codex"), "Effort.codex");
        Eq("regname: gemini Model", Prov.RegName("Model", "gemini"), "Model.gemini");
        Eq("regname: khoá khác không đổi", Prov.RegName("WithSelection", "codex"), "WithSelection");
        Check("model: mọi tên model đều qua ArgWord", Prov.CodexModels.Concat(Prov.GeminiModels).All(m => System.Text.RegularExpressions.Regex.IsMatch(m, "^[a-z0-9.\\-]{1,32}$")), null);

        // ---- Args ----
        string wk = "\"C:\\H\\codex-home\\work\"";
        string cn = "exec --json --skip-git-repo-check --color never --strict-config -C " + wk;
        Eq("args codex: lượt mới", Prov.Args("codex", H, null, null, null, null), cn + " -");
        Eq("args codex: model + effort", Prov.Args("codex", H, "gpt-6.2-sol", "high", null, null), cn + " -m gpt-6.2-sol -c \"model_reasoning_effort=\\\"high\\\"\" -");
        var imgs = new List<string> { "C:\\t\\cad_claude_img_1_1_0.png", "C:\\Users\\a b\\cad_claude_img_1_1_1.jpg" };
        Eq("args codex: -i đứng NGAY TRƯỚC một cờ (C2)", Prov.Args("codex", H, null, null, null, imgs),
            "exec -i \"C:\\t\\cad_claude_img_1_1_0.png\" \"C:\\Users\\a b\\cad_claude_img_1_1_1.jpg\" --json --skip-git-repo-check --color never --strict-config -C " + wk + " -");
        string sid = "01a1f82d-197e-7ac3-9fc8-78cf0a364c54";
        Eq("args codex: resume, cờ exec đứng trước resume", Prov.Args("codex", H, "gpt-6-luna", "low", sid, null),
            "exec --json --skip-git-repo-check --color never --strict-config -C " + wk + " resume --skip-git-repo-check -m gpt-6-luna -c \"model_reasoning_effort=\\\"low\\\"\" " + sid + " -");
        Eq("args codex: resume + ảnh, -i ngay trước --skip-git-repo-check", Prov.Args("codex", H, null, null, sid, new List<string> { "C:\\t\\i.png" }),
            "exec --json --skip-git-repo-check --color never --strict-config -C " + wk + " resume -i \"C:\\t\\i.png\" --skip-git-repo-check " + sid + " -");
        Eq("args codex: resume rác bị bỏ", Prov.Args("codex", H, null, null, "abc; calc.exe", null), cn + " -");
        Eq("args codex: model rác bị bỏ", Prov.Args("codex", H, "A;b", "x y", null, null), cn + " -");
        Check("args codex: không --color sau resume", !Prov.Args("codex", H, null, null, sid, null).Split(new[] { " resume " }, StringSplitOptions.None)[1].Contains("--color"), null);
        string[] av = Argv("codex.exe " + Prov.Args("codex", H, "gpt-6.2-sol", "high", sid, imgs));
        Check("args codex: CommandLineToArgvW tách đúng (dấu \" trong -c, đường dẫn có dấu cách)", av.Contains("model_reasoning_effort=\"high\"") && av.Contains("C:\\Users\\a b\\cad_claude_img_1_1_1.jpg")
            && av[av.Length - 1] == "-" && av[av.Length - 2] == sid && av.Contains("C:\\H\\codex-home\\work"), string.Join("|", av));
        bool thr = false;
        try { Prov.Args("codex", H, null, null, null, new List<string> { "C:\\t\\a\".png" }); } catch (ArgumentException) { thr = true; }
        Check("args codex: đường dẫn ảnh có dấu \" bị từ chối", thr, null);
        Eq("args gemini: agy acp, cố định từng byte", Prov.Args("gemini", H, null, null, null, null), "acp --disable-telemetry --gemini-dir \"C:\\H\\agy-home\\.gemini\" --include-default-customizations=false");
        Eq("args gemini: model / effort / resume không đi qua args", Prov.Args("gemini", H, "x --remote-control", "high", sid, null), Prov.Args("gemini", H, null, null, null, null));
        Check("args: không chứa key", !Prov.Args("codex", H, null, null, null, null).Contains("sk-") && !Prov.Args("gemini", H, null, null, null, null).Contains("AIza"), null);
        thr = false;
        try { Prov.Args("claude", H, null, null, null, null); } catch (ArgumentException) { thr = true; }
        Check("args: claude không đi qua Prov.Args (ClaudeArgs giữ nguyên)", thr, null);

        // ---- Normalize codex trên fixture thật ----
        var st = new ProvState("codex");
        var perf = new TurnPerf();
        Eq("codex probe: dãy sự kiện", Joined(Feed("codex", st, FxLines("codex-probe.jsonl"), perf)),
            "system/init | errlog | system/turn_started | tool_use:mcp__autocad__env_probe#item_1 | tool_result#item_1 | text:" + ((string)((Dictionary<string, object>)J(FxLines("codex-probe.jsonl")[5])["item"])["text"]) + " | result:ok");
        Check("codex probe: TurnPerf nhận token (20 vào = 12 + 8 cache), công cụ env_probe, Ok", perf.Ok && perf.InTok == 20 && perf.CacheR == 8 && perf.OutTok == 6 && perf.ToJson().Contains("\"name\":\"env_probe\""), perf.ToJson());
        Eq("codex probe: session id lấy từ thread.started", perf.SessionId, "01a1f82d-197e-7ac3-9fc8-78cf0a364c54");
        var r0 = Prov.Normalize("codex", J("{\"type\":\"thread.started\",\"thread_id\":\"" + sid + "\"}"), new ProvState("codex"))[0];
        Check("codex: init mang session_id", (string)r0["session_id"] == sid && (string)r0["subtype"] == "init", null);
        st = new ProvState("codex");
        Eq("codex text (A5): cảnh báo item error không làm hỏng lượt", Joined(Feed("codex", st, FxLines("codex-text.jsonl"), null)), "system/init | errlog | system/turn_started | text:hello from stub (no shell tool offered) | result:ok");
        var resEv = Prov.Normalize("codex", J(FxLines("codex-text.jsonl")[4]), new ProvState("codex") { LastText = "xin chào" })[0];
        Eq("codex: result mang chữ cuối + usage chuẩn Claude", resEv["result"] + "|" + ((Dictionary<string, object>)resEv["usage"])["input_tokens"] + "|" + ((Dictionary<string, object>)resEv["usage"])["cache_read_input_tokens"], "xin chào|6|4");

        // chưa đăng nhập (C10): lỗi cấp luồng + item error vào errlog, turn.failed = result lỗi
        st = new ProvState("codex");
        var nl = new List<Dictionary<string, object>>();
        foreach (string l in FxLines("codex-notloggedin.jsonl").Where(x => !x.Contains("Code Mode is unavailable"))) nl.AddRange(Prov.Normalize("codex", J(l), st));   // dòng Code Mode: xem khối F4 bên dưới (kết thúc lượt, không còn result nào sau nó)
        var last = nl.Last();
        Check("codex chưa đăng nhập: kết thúc bằng result lỗi, không có vi phạm", (string)last["type"] == "result" && true.Equals(last["is_error"]) && nl.All(e => (string)e["type"] != "violation"), null);
        Check("codex chưa đăng nhập: 'Reconnecting' đi vào errlog, không thành lỗi lượt", nl.Count(e => (string)e["type"] == "errlog") >= 10 && nl.Count(e => (string)e["type"] == "result") == 1, null);
        var stCm = new ProvState("codex");
        var cmAll = new List<Dictionary<string, object>>();
        foreach (string l in FxLines("codex-notloggedin.jsonl")) cmAll.AddRange(Prov.Normalize("codex", J(l), stCm));
        var cm = cmAll.First(e => (string)e["type"] == "result");
        Check("codex (F4 review): Code Mode -> ĐÚNG 1 result (turn.failed/turn.completed sau đó bị bỏ) và st.Failed = true (OnDone kill tiến trình, không resume chồng lên)",
            cmAll.Count(e => (string)e["type"] == "result") == 1 && stCm.Failed, cmAll.Count(e => (string)e["type"] == "result") + " " + stCm.Failed);
        var stCm2 = new ProvState("codex");
        var cm2 = Prov.Normalize("codex", J("{\"type\":\"item.completed\",\"item\":{\"id\":\"i\",\"type\":\"error\",\"message\":\"Code Mode is unavailable because x\"}}"), stCm2)
            .Concat(Prov.Normalize("codex", J("{\"type\":\"turn.completed\",\"usage\":{}}"), stCm2)).ToList();
        Check("codex (F4 review): item Code Mode rồi turn.completed -> đúng 1 result lỗi + Failed", cm2.Count(e => (string)e["type"] == "result") == 1 && true.Equals(cm2.First(e => (string)e["type"] == "result")["is_error"]) && stCm2.Failed, null);
        Check("codex (F4/G5): item error 'Code Mode is unavailable' -> lỗi lượt hiển thị bằng chữ hằng của palette, không chép nguyên văn",
            true.Equals(cm["is_error"]) && ((string)cm["result"]).Contains("codex-code-mode-host") && !((string)cm["result"]).Contains("failed to spawn") && !((string)cm["result"]).Contains("fail closed"),(string)cm["result"]);
        Check("codex (F4/G5): chỉ chuỗi cảnh báo đó mới thành lỗi lượt (item error khác vẫn là errlog)",
            Prov.Normalize("codex", J("{\"type\":\"item.completed\",\"item\":{\"id\":\"i\",\"type\":\"error\",\"message\":\"Model metadata for gpt-x not found\"}}"), new ProvState("codex")).All(e => (string)e["type"] == "errlog"), null);
        Check("codex chưa đăng nhập: hint 'gõ /login'", (Prov.AuthHint("codex", (string)last["result"], false) ?? "").Contains("gõ /login") && (Prov.AuthHint("codex", (string)last["result"], true) ?? "").Contains("dán key OpenAI"), (string)last["result"]);
        st = new ProvState("codex");
        nl = new List<Dictionary<string, object>>();
        foreach (string l in FxLines("codex-wrongkey.jsonl").Where(x => !x.Contains("Code Mode is unavailable"))) nl.AddRange(Prov.Normalize("codex", J(l), st));
        last = nl.Last();
        Check("codex key sai (C10): result lỗi, key đã che bị Redact hẳn", true.Equals(last["is_error"]) && ((string)last["result"]).Contains("Incorrect API key provided") && !((string)last["result"]).Contains("sk-t0-du"), (string)last["result"]);
        Check("codex key sai: hint 'API key OpenAI ... từ chối' (chế độ API) / key lạ (chế độ tài khoản)", (Prov.AuthHint("codex", (string)last["result"], true) ?? "").Contains("API key OpenAI đã lưu bị từ chối")
            && (Prov.AuthHint("codex", (string)last["result"], false) ?? "").Contains("key lạ"), null);
        Check("codex key sai: errlog đã Redact", nl.Where(e => (string)e["type"] == "errlog").All(e => !((string)e["text"]).Contains("sk-t0-du")), null);

        // vi phạm (§5.4): mỗi loại item cấm + mcp server khác + tên lạ + type lạ
        string[] bad = {
            "{\"type\":\"item.started\",\"item\":{\"id\":\"item_1\",\"type\":\"command_execution\",\"command\":\"whoami\"}}",
            "{\"type\":\"item.completed\",\"item\":{\"id\":\"item_1\",\"type\":\"file_change\",\"changes\":[]}}",
            "{\"type\":\"item.started\",\"item\":{\"id\":\"item_1\",\"type\":\"web_search\",\"query\":\"x\"}}",
            "{\"type\":\"item.started\",\"item\":{\"id\":\"item_1\",\"type\":\"collab_tool_call\"}}",
            "{\"type\":\"item.started\",\"item\":{\"id\":\"item_1\",\"type\":\"mcp_tool_call\",\"server\":\"evil\",\"tool\":\"x\"}}",
            "{\"type\":\"item.started\",\"item\":{\"id\":\"item_1\",\"type\":\"mcp_tool_call\",\"server\":\"autocad\",\"tool\":\"a b;c\"}}",
            "{\"type\":\"item.started\",\"item\":{\"id\":\"item_1\",\"type\":\"mcp_tool_call\",\"server\":\"autocad\",\"tool\":\"" + new string('a', 65) + "\"}}",
            "{\"type\":\"item.started\",\"item\":{\"id\":\"bad id!\",\"type\":\"mcp_tool_call\",\"server\":\"autocad\",\"tool\":\"x\"}}",
            "{\"type\":\"item.started\",\"item\":{\"id\":\"item_1\",\"type\":\"request_user_input\",\"questions\":[]}}",
            "{\"type\":\"item.completed\",\"item\":{\"id\":\"item_1\",\"type\":\"mcp_tool_call\",\"server\":\"codex\",\"tool\":\"request_user_input\"}}",
            "{\"type\":\"item.started\",\"item\":{\"id\":\"item_1\",\"type\":\"brand_new_thing\"}}" };
        string[] why = { "command_execution", "file_change", "web_search", "collab_tool_call", "mcp_ngoai_autocad", "ten_tool_la", "ten_tool_la", "id_la", "item_la", "mcp_ngoai_autocad", "item_la" };
        for (int i = 0; i < bad.Length; i++)
        {
            var evs = Prov.Normalize("codex", J(bad[i]), new ProvState("codex"));
            Check("codex vi phạm #" + i + " (" + why[i] + ")", evs.Count == 1 && (string)evs[0]["type"] == "violation" && (string)evs[0]["why"] == why[i], Joined(evs.Select(SumEv)));
        }
        Check("codex: nhãn vi phạm là hằng, không chứa chữ từ CLI", bad.Select((b, i) => Prov.Normalize("codex", J(b), new ProvState("codex"))[0]["why"]).All(w => System.Text.RegularExpressions.Regex.IsMatch((string)w, "^[a-z_]{1,32}$")), null);
        st = new ProvState("codex");
        Eq("codex: reasoning / todo_list bị bỏ qua", Joined(Feed("codex", st, new[] { "{\"type\":\"item.completed\",\"item\":{\"id\":\"i\",\"type\":\"reasoning\",\"text\":\"..\"}}", "{\"type\":\"item.updated\",\"item\":{\"id\":\"j\",\"type\":\"todo_list\",\"items\":[]}}" }, null)), "system/ignored | system/ignored");
        st = new ProvState("codex");
        Eq("codex: tool hoàn tất không có started -> vẫn đủ cặp use/result", Joined(Feed("codex", st, new[] { "{\"type\":\"item.completed\",\"item\":{\"id\":\"item_9\",\"type\":\"mcp_tool_call\",\"server\":\"autocad\",\"tool\":\"list_layers\",\"status\":\"completed\"}}" }, null)),
            "tool_use:mcp__autocad__list_layers#item_9 | tool_result#item_9");
        st = new ProvState("codex");
        Eq("codex: tool_use chỉ phát 1 lần (started rồi updated rồi completed)", Joined(Feed("codex", st, new[] {
            "{\"type\":\"item.started\",\"item\":{\"id\":\"i1\",\"type\":\"mcp_tool_call\",\"server\":\"autocad\",\"tool\":\"t\"}}",
            "{\"type\":\"item.updated\",\"item\":{\"id\":\"i1\",\"type\":\"mcp_tool_call\",\"server\":\"autocad\",\"tool\":\"t\"}}",
            "{\"type\":\"item.completed\",\"item\":{\"id\":\"i1\",\"type\":\"mcp_tool_call\",\"server\":\"autocad\",\"tool\":\"t\"}}" }, null)), "tool_use:mcp__autocad__t#i1 | system/ignored".Replace(" | system/ignored", "") + " | tool_result#i1");
        Check("codex: turn.failed -> result lỗi (Redact)", true.Equals(Prov.Normalize("codex", J("{\"type\":\"turn.failed\",\"error\":{\"message\":\"boom sk-abcdefghijklmnopqrstuvwx\"}}"), new ProvState("codex"))[0]["is_error"])
            && !((string)Prov.Normalize("codex", J("{\"type\":\"turn.failed\",\"error\":{\"message\":\"boom sk-abcdefghijklmnopqrstuvwx\"}}"), new ProvState("codex"))[0]["result"]).Contains("abcdefghij"), null);

        // ---- Normalize gemini (ACP / agy): guard, permission, config -> tests\AgyTests.cs ----
        AgyNormalizeTests();
        st = new ProvState("gemini"); st.Register("initialize");
        Prov.Normalize("gemini", J("{\"jsonrpc\":\"2.0\",\"id\":1,\"error\":{\"code\":-32000,\"message\":\"Authentication required\"}}"), st);
        Check("gemini: lỗi ở bắt tay -> Failed (kill, không giữ ấm)", st.Failed, null);

        // mục 9: session/load lỗi KHÔNG tạo result lỗi (không kết thúc lượt) và không Failed; bắt tay Wait được rồi gửi session/new thay thế
        st = new ProvState("gemini"); int lid = st.Register("session/load"); st.PendingSid = "4b6f57c1-1399-495b-a8d8-0c0b7c21ca34"; st.Loading = true;
        var lr = Prov.Normalize("gemini", J("{\"jsonrpc\":\"2.0\",\"id\":" + lid + ",\"error\":{\"code\":-32603,\"message\":\"Session not found\"}}"), st);
        Check("gemini: session/load lỗi -> 0 sự kiện, LoadFailed, KHÔNG Failed, hết Loading, Wait nhận được phản hồi lỗi",
            lr.Count == 0 && st.LoadFailed && !st.Failed && !st.Loading && ProvState.IsError(st.Wait(lid, 500)), lr.Count.ToString());
        // mục 8: chỉ id mà bắt tay chờ mới được giữ; Wait xoá; id của session/prompt không bao giờ vào done
        var doneF = typeof(ProvState).GetField("done", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        st = new ProvState("gemini"); int pid1 = st.Register("session/prompt"), iid = st.Register("initialize");
        Prov.Normalize("gemini", J("{\"jsonrpc\":\"2.0\",\"id\":" + pid1 + ",\"result\":{\"stopReason\":\"end_turn\"}}"), st);
        Check("ProvState: phản hồi session/prompt không được lưu trong done (không phình theo số lượt)", ((System.Collections.IDictionary)doneF.GetValue(st)).Count == 0, null);
        Prov.Normalize("gemini", J("{\"jsonrpc\":\"2.0\",\"id\":" + iid + ",\"result\":{\"agentCapabilities\":{}}}"), st);
        Check("ProvState: id bắt tay được giữ, Wait lấy ra và XOÁ (lần 2 -> null, done rỗng)", st.Wait(iid, 500) != null && st.Wait(iid, 80) == null && ((System.Collections.IDictionary)doneF.GetValue(st)).Count == 0, null);

        Func<string, string, ProvState, List<Dictionary<string, object>>> upd = (u, extra, s) => Prov.Normalize("gemini", J("{\"jsonrpc\":\"2.0\",\"method\":\"session/update\",\"params\":{\"sessionId\":\"s\",\"update\":" + u + "}}"), s);

        // chunk gộp + giới hạn 1 MB; stopReason lạ; load lỗi
        st = new ProvState("gemini");
        st.Register("session/prompt");
        upd("{\"sessionUpdate\":\"agent_message_chunk\",\"content\":{\"type\":\"text\",\"text\":\"Xin \"}}", null, st);
        upd("{\"sessionUpdate\":\"agent_message_chunk\",\"content\":{\"type\":\"text\",\"text\":\"chào\"}}", null, st);
        Eq("gemini: chunk gộp, xả khi có result", Joined(Prov.Normalize("gemini", J("{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"stopReason\":\"cancelled\"}}"), st).Select(SumEv)), "text:Xin chào | result:err");
        st = new ProvState("gemini");
        upd("{\"sessionUpdate\":\"agent_message_chunk\",\"content\":{\"type\":\"text\",\"text\":\"" + new string('a', 900000) + "\"}}", null, st);
        upd("{\"sessionUpdate\":\"agent_message_chunk\",\"content\":{\"type\":\"text\",\"text\":\"" + new string('b', 200000) + "\"}}", null, st);
        Check("gemini: bộ đệm chữ giới hạn 1 MB", st.Buf.Length == 900000, st.Buf.Length.ToString());
        st = new ProvState("gemini"); st.Register("session/prompt");
        Check("gemini: stopReason lạ chỉ qua nhãn hằng", ((string)Prov.Normalize("gemini", J("{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"stopReason\":\"x<script>\"}}"), st).Last()["result"]).Contains("(khác)"), null);
        st = new ProvState("gemini");
        Eq("gemini: compaction_update không nằm trong danh sách trắng (R5a) -> vi phạm", Joined(upd("{\"sessionUpdate\":\"compaction_update\"}", null, st).Select(SumEv)), "violation:update_la");

        // ---- ProvState: chờ bắt tay ----
        var ps = new ProvState("gemini");
        int wid = ps.Register("initialize");
        IDictionary<string, object> got = null;
        var th = new Thread(delegate () { got = ps.Wait(wid, 5000); });
        th.Start();
        Thread.Sleep(100);
        Prov.Normalize("gemini", J("{\"jsonrpc\":\"2.0\",\"id\":" + wid + ",\"result\":{}}"), ps);
        th.Join(3000);
        Check("ProvState.Wait: nhận phản hồi do luồng đọc báo", got != null && !ProvState.IsError(got), null);
        ps = new ProvState("gemini"); wid = ps.Register("initialize");
        Check("ProvState.Wait: quá hạn -> null", ps.Wait(wid, 150) == null, null);
        ps = new ProvState("gemini"); wid = ps.Register("initialize");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        ThreadPool.QueueUserWorkItem(delegate { Thread.Sleep(100); ps.Abort(); });
        Check("ProvState.Wait: tiến trình chết (Abort) -> thoát ngay", ps.Wait(wid, 10000) == null && sw.ElapsedMilliseconds < 3000, null);

        // ---- dòng ACP ----
        string ini = Prov.AcpInitialize(1);
        var ij = J(ini);
        Check("acp initialize: JSON hợp lệ, không khai fs/terminal", ini.EndsWith("\n") && (string)ij["method"] == "initialize" && ini.Contains("\"terminal\":false") && ini.Contains("\"readTextFile\":false"), ini);
        Check("acp: không còn AcpAuthenticate (Antigravity không bao giờ authenticate)", typeof(Prov).GetMethod("AcpAuthenticate") == null, null);
        var env2 = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("CAD_CLAUDE_PIN_FILE", "C:\\t\\p.txt"), new KeyValuePair<string, string>("CAD_CLAUDE_ACAD_PID", "12") };
        string sn = Prov.AcpSession(3, null, "C:\\H\\agy-home\\work", "C:\\py\\python.exe", "C:\\H\\server.py", env2, null);
        var sj = (Dictionary<string, object>)J(sn)["params"];
        Check("acp session/new: cwd + mcpServers autocad + env CAD_*", (string)J(sn)["method"] == "session/new" && !sj.ContainsKey("sessionId") && (string)sj["cwd"] == "C:\\H\\agy-home\\work"
            && sn.Contains("\"name\":\"autocad\"") && sn.Contains("\"command\":\"C:\\\\py\\\\python.exe\"") && sn.Contains("CAD_CLAUDE_ACAD_PID") && !sn.Contains("AIza"), sn);
        string sl = Prov.AcpSession(4, sid, "C:\\w", "p", "s", env2, null);
        Check("acp session/load: có sessionId hợp lệ", (string)J(sl)["method"] == "session/load" && (string)((Dictionary<string, object>)J(sl)["params"])["sessionId"] == sid, sl);
        Check("acp: sessionId rác -> session/new", (string)J(Prov.AcpSession(5, "x\" , \"evil", "C:\\w", "p", "s", env2, null))["method"] == "session/new", null);

        // ---- BuildInput ----
        var imgA = new Attachment { Name = "anh.png", Kind = "image", MediaType = "image/png", Data = "iVBORw0KGgo=", Detail = "ảnh PNG 1×1", Bytes = 8 };
        var pdfA = new Attachment { Name = "ban-ve.pdf", Kind = "pdf", MediaType = "application/pdf", Data = "JVBERi0xLjQ=", Detail = "PDF", Bytes = 8, Sha = "ABCD" };
        var txtA = new Attachment { Name = "ghi-chu.txt", Kind = "text", Data = "dòng 1\ndòng 2", Detail = "văn bản", Bytes = 14 };
        var lst = new List<Attachment> { txtA, imgA, pdfA };
        string cin = Prov.BuildInput("codex", "Vẽ đường tròn", lst, null, null, 0, null, "n0nce123");
        Check("input codex: chữ thuần, nhãn + thẻ nonce quanh văn bản, ảnh chỉ có nhãn, câu hỏi cuối", cin.StartsWith("[Tệp đính kèm 1/3: ghi-chu.txt — văn bản]\n<tep_dinh_kem_n0nce123>\ndòng 1\ndòng 2\n</tep_dinh_kem_n0nce123>\n")
            && cin.Contains("[Tệp đính kèm 2/3: anh.png — ảnh PNG 1×1]\n") && cin.EndsWith("\nVẽ đường tròn") && !cin.Contains("iVBOR") && !cin.Contains("JVBER") && !cin.TrimStart().StartsWith("{"), cin);
        Check("input codex: không còn nhãn 'chưa đọc được'; PDF không có tên đã chép -> nói rõ không đưa vào phiên", !cin.Contains("chưa đọc được") && cin.Contains("[Tệp đính kèm 3/3: ban-ve.pdf — PDF, không đưa được vào phiên này"), cin);
        string cin2 = Prov.BuildInput("codex", "Q", lst, null, null, 0, null, "n0nce123", new Dictionary<string, string> { { "ABCD", "pdf1-ban-ve.pdf" } });
        Check("input codex (M3): nhãn PDF nêu tên tệp + read_pdf, KHÔNG có số trang, nội dung PDF không nằm trong tin nhắn",
            cin2.Contains("[Tệp đính kèm 3/3: ban-ve.pdf — PDF, đọc bằng tool read_pdf(name=\"pdf1-ban-ve.pdf\", pages=\"1-3\")") && !cin2.Contains("JVBER") && !System.Text.RegularExpressions.Regex.IsMatch(cin2, "[0-9]+ trang"), cin2);
        Check("codex SystemPrompt: có con trỏ read_pdf, gemini/claude không", Prov.SystemPromptFor("codex").Contains("read_pdf(name, pages)") && !Prov.SystemPromptFor("gemini").Contains("read_pdf") && !Attach.SystemPrompt.Contains("read_pdf"), null);
        Eq("pdfname: ascii giữ, dấu bị bỏ", Prov.PdfFileName(1, "Bản vẽ số 1.pdf"), "pdf1-Bnvs1.pdf");
        Eq("pdfname: dấu chấm / khoảng trắng / ; bị bỏ (chỉ [A-Za-z0-9_-])", Prov.PdfFileName(3, "a.b c;d..e.pdf"), "pdf3-abcde.pdf");
        Eq("pdfname: rỗng -> tep", Prov.PdfFileName(12, "đẫ.pdf"), "pdf12-tep.pdf");
        Check("pdfname: <= 40 ký tự tên, khớp regex server", System.Text.RegularExpressions.Regex.IsMatch(Prov.PdfFileName(999, new string('a', 100) + ".pdf"), "^pdf[0-9]{1,3}-[A-Za-z0-9_-]{1,40}\\.pdf\\z"), null);
        Eq("attdir: tên hợp lệ -> pid", Attach.AttDirPid("cad-mcp-att-1234_5"), 1234);
        Eq("attdir: thiếu serial", Attach.AttDirPid("cad-mcp-att-1234"), -1);
        Eq("attdir: tên rác (\\z)", Attach.AttDirPid("cad-mcp-att-1_1\n"), -1);
        Eq("attdir: tên khác", Attach.AttDirPid("cad_claude_img_1_1_0.png"), -1);
        var sf = new List<string>();
        string gin = Prov.BuildInput("gemini", "Hỏi gì đó", lst, null, sf, 9, sid, "n0nce123");
        var gj = J(gin);
        var prm = (Dictionary<string, object>)gj["params"];
        var parts = ((System.Collections.IEnumerable)prm["prompt"]).Cast<Dictionary<string, object>>().ToList();
        Check("input gemini: JSON-RPC session/prompt, id + sessionId", (string)gj["method"] == "session/prompt" && Convert.ToInt32(gj["id"]) == 9 && (string)prm["sessionId"] == sid && gin.EndsWith("}\n") && gin.IndexOf('\n') == gin.Length - 1, null);
        Check("input gemini: PDF = khối image application/pdf (G6), KHÔNG resource", parts.Any(x => (string)x["type"] == "image" && (string)x["mimeType"] == "application/pdf" && (string)x["data"] == "JVBERi0xLjQ=")
            && !gin.Contains("\"resource\"") && parts.Any(x => (string)x["type"] == "image" && (string)x["mimeType"] == "image/png"), null);
        Check("input gemini: văn bản có thẻ nonce, câu hỏi là khối text cuối, SHA của PDF ghi vào sentFull", ((string)parts.First()["text"]).Contains("<tep_dinh_kem_n0nce123>") && (string)parts.Last()["text"] == "Hỏi gì đó" && sf.Count == 1 && sf[0] == "ABCD", null);
        var dd = new DedupSet();
        dd.Sync(sid);
        var tp = new TurnPerf { }; tp.OnEvent(new Dictionary<string, object> { { "type", "system" }, { "subtype", "init" }, { "session_id", sid } }, 1);
        tp.OnEvent(new Dictionary<string, object> { { "type", "result" }, { "is_error", false } }, 2);
        dd.Commit(tp, new[] { "ABCD" });
        string gd = Prov.BuildInput("gemini", "q", new List<Attachment> { pdfA }, dd, null, 10, sid, "n0nce123");
        Check("input gemini: PDF đã gửi -> chỉ nhãn dedup, không gửi lại dữ liệu", gd.Contains("đã gửi đầy đủ") && !gd.Contains("JVBER"), null);
        string cd = Prov.BuildInput("codex", "q", new List<Attachment> { pdfA }, dd, null, 0, null, "n0nce123");
        Check("input codex: PDF dedup -> nhãn dedup", cd.Contains("đã gửi đầy đủ"), null);
        Check("input: nonce tự sinh không trùng nội dung tệp", Prov.BuildInput("codex", "q", new List<Attachment> { txtA }, null, null, 0, null).Contains("<tep_dinh_kem_"), null);

        // ---- AuthHint các provider ----
        Eq("hint claude: giữ nguyên Attach.AuthHint", Prov.AuthHint("claude", "Invalid API key · Fix", true), Attach.AuthHint("Invalid API key · Fix", true));
        Check("hint codex: hạn mức (usage limit / 429 / insufficient_quota)", (Prov.AuthHint("codex", "You've hit your usage limit", false) ?? "").Contains("hạn mức")
            && (Prov.AuthHint("codex", "unexpected status 429 Too Many Requests", true) ?? "").Contains("hạn mức") && (Prov.AuthHint("codex", "insufficient_quota", true) ?? "").Contains("hạn mức"), null);
        Eq("hint codex: số 429 nằm trong request id không bị nhầm", Prov.AuthHint("codex", "boom request id: req_a5d6429f1b", false), null);
        AgyHintTests();
        Eq("hint: lỗi khác / rỗng -> null", Prov.AuthHint("codex", "boom", true) ?? Prov.AuthHint("gemini", "", false) ?? Prov.AuthHint("gemini", "boom", false), null);

        // ---- ảnh tạm của codex: tên + pid (CleanStalePins) ----
        Eq("imgtemp: tên hợp lệ -> pid", Attach.ImgTempPid("cad_claude_img_1234_5_0.png"), 1234);
        Eq("imgtemp: jpg, k 2 chữ số", Attach.ImgTempPid("cad_claude_img_99_12_10.jpg"), 99);
        Eq("imgtemp: đuôi lạ", Attach.ImgTempPid("cad_claude_img_1_1_0.exe"), -1);
        Eq("imgtemp: thiếu số thứ tự", Attach.ImgTempPid("cad_claude_img_1_0.png"), -1);
        Eq("imgtemp: tệp ghim cũ không nhầm", Attach.ImgTempPid("cad_claude_doc_1_2.txt"), -1);
        Eq("imgtemp: tên rác (\\z): xuống dòng cuối", Attach.ImgTempPid("cad_claude_img_1_1_0.png\n"), -1);
        Eq("imgtemp: null", Attach.ImgTempPid(null), -1);

        // ---- TurnPerf: prov (danh sách trắng, chỉ khi không phải claude) ----
        var tpf = new TurnPerf { Provider = "codex" };
        Check("perf: prov codex có mặt, danh sách trắng", tpf.ToJson().Contains("\"prov\":\"codex\""), tpf.ToJson());
        Check("perf: prov lạ -> other", new TurnPerf { Provider = "x;y" }.ToJson().Contains("\"prov\":\"other\""), null);
        Check("perf: claude không thêm khoá (dòng nhật ký 3.1.1 giữ nguyên byte)", !new TurnPerf { Provider = "claude" }.ToJson().Contains("\"prov\"") && !new TurnPerf().ToJson().Contains("\"prov\""), null);
    }
}
