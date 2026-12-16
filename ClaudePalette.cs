// Palette Claude cho AutoCAD, giao diện theo palette Properties: gợi ý lệnh (như Claude trong Excel), hội thoại, cài đặt. Giao diện: ClaudePalette.xaml.
// Chạy Claude Code headless, dùng MCP autocad (server.py) để đọc/sửa bản vẽ.
// Build: build.cmd (máy dev; installer\ClaudePalette.csproj: net46 cho AutoCAD 2018-2024, net8 cho 2025-2026, net10 cho 2027+). Phát hành: installer\pack_setup.py -> Setup.exe.
// Lệnh: CLAUDE (ẩn/hiện palette), CLAUDENEW (hội thoại mới), CLAUDECHUP (chụp vùng). Phím tắt: Hotkeys.cs.
using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
#if !NET
using System.Web.Script.Serialization;
#endif
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Acad = Autodesk.AutoCAD.ApplicationServices.Application;
using Acw = Autodesk.AutoCAD.Windows;
using Adw = Autodesk.Windows;

[assembly: Autodesk.AutoCAD.Runtime.CommandClass(typeof(ClaudeCad.Commands))]
[assembly: Autodesk.AutoCAD.Runtime.ExtensionApplication(typeof(ClaudeCad.Commands))]

namespace ClaudeCad
{
    public class Commands : Autodesk.AutoCAD.Runtime.IExtensionApplication
    {
        static Acw.PaletteSet ps;
        static ContentControl host;  // nội dung palette = Page của bản vẽ đang mở
        // ponytail: mỗi bản vẽ một ClaudeUi + một claude.exe (rảnh 10 phút tự tắt); nhiều bản vẽ cùng chạy ~N×300 MB. Thêm giới hạn khi có phản ánh
        static readonly Dictionary<object, ClaudeUi> uis = new Dictionary<object, ClaudeUi>();
        static readonly object NoDoc = new object();  // khi không có bản vẽ nào
        static int serial;

        // UI của bản vẽ đang mở (tạo khi cần). Chỉ gọi từ luồng UI của AutoCAD
        static ClaudeUi Ui
        {
            get
            {
                var d = Acad.DocumentManager.MdiActiveDocument;
                object k = d != null ? (object)d : NoDoc;
                ClaudeUi u;
                if (!uis.TryGetValue(k, out u))
                {
                    Func<string> name;
                    if (d != null) name = () => d.Name; else name = () => null;
                    u = new ClaudeUi(name, ++serial);
                    try { if (d != null) u.WatchSave(d.Database); } catch (Exception) { }   // 3.3.2: SaveComplete -> ghi dồn lịch sử của bản vẽ chưa lưu
                    uis[k] = u;
                }
                return u;
            }
        }

        // đổi chế độ / key / đăng nhập xong: tiến trình rảnh của MỌI bản vẽ không còn khớp -> kill (tiến trình đang chạy lượt thì giữ)
        // 3.3.1: ui của cửa sổ gọi + mọi ui đã tạo (bỏ trùng tham chiếu): dùng cho "có console đăng nhập đang mở" và dừng Live Google của mọi bản vẽ
        internal static List<ClaudeUi> AllUis(ClaudeUi self) { var l = new List<ClaudeUi> { self }; foreach (var u in uis.Values) if (!l.Any(x => ReferenceEquals(x, u))) l.Add(u); return l; }

        internal static void StopGeminiAll(ClaudeUi self) { foreach (var u in AllUis(self)) u.StopGemini(); }   // 3.3.1 /logout: mọi Live Google ở MỌI ui
        internal static void KillIdleAll() { foreach (var u in uis.Values.ToList()) { try { u.KillIdle(); } catch (Exception) { } } }

        static void Swap()
        {
            if (host == null) return;
            var u = Ui;
            if (ReferenceEquals(host.Content, u.Page)) return;
            SetKeepFocus(false);  // không mang bàn phím theo khi đổi bản vẽ
            host.Content = u.Page;
            u.SyncSettings();
        }

        static void OnDocCurrent(object s, Autodesk.AutoCAD.ApplicationServices.DocumentCollectionEventArgs e) { try { Swap(); } catch (Exception) { } }

        static void OnDocDestroyed(object s, Autodesk.AutoCAD.ApplicationServices.DocumentDestroyedEventArgs e) { try { Swap(); } catch (Exception) { } }

        static void OnDocClosing(object s, Autodesk.AutoCAD.ApplicationServices.DocumentCollectionEventArgs e)
        {
            try
            {
                ClaudeUi u;
                if (e.Document == null || !uis.TryGetValue(e.Document, out u)) return;
                uis.Remove(e.Document);
                if (host != null && ReferenceEquals(host.Content, u.Page)) host.Content = null;
                u.Shutdown();  // kill claude + python của bản vẽ này, xoá tệp ghim, dừng worker
            }
            catch (Exception) { }
        }

        public void Initialize()
        {
            // palette đang mở lúc thoát AutoCAD -> tự mở lại lần sau (như palette có sẵn của CAD)
            Acad.BeginQuit += (s, e) => ClaudeUi.Save("Visible", ps != null && ps.Visible ? "1" : "0");
            if (ClaudeUi.Load("Visible", "0") == "1") Acad.Idle += ShowOnIdle;
            // nút trên Ribbon (tab Add-ins, cạnh D2P). Đổi workspace thì Ribbon dựng lại -> thêm lại
            if (Adw.ComponentManager.Ribbon != null) AddRibbon();
            else Adw.ComponentManager.ItemInitialized += OnRibbonReady;
            Acad.SystemVariableChanged += (s, e) => { if (e.Name == "WSCURRENT") AddRibbon(); };
            // phím tắt (spec-hotkeys §5, 3.1 Q2): cả phím chụp vùng lẫn ẩn/hiện xử lý trong OnPreTranslate -> chỉ chạy khi AutoCAD đang nhận phím
            // BeginQuit chạy trước hộp "Lưu thay đổi?" (huỷ thoát vẫn còn phím) -> gỡ ở QuitWillStart. Mỗi bước một try: lỗi bước này không chặn bước kia
            try { Acad.QuitWillStart += (s, e) => { StopHotkeys(); ShutdownUi(); }; } catch (Exception) { }  // I1: kill claude ở đây và ở Terminate, KHÔNG ở BeginQuit (còn huỷ thoát được)
            try { Acad.PreTranslateMessage += OnPreTranslate; } catch (Exception) { }
            try { ClaudeUi.ApplyHotkeys(); }
            catch (Exception ex) { Hotkeys.StartError = "không đọc được phím tắt: " + ex.Message; }
        }

        public void Terminate() { StopHotkeys(); ShutdownUi(); }

        static void ShutdownUi()
        {
            foreach (var u in uis.Values.ToList()) { try { u.Shutdown(); } catch (Exception) { } }
            uis.Clear();
        }

        static void StopHotkeys()
        {
            try { Acad.PreTranslateMessage -= OnPreTranslate; } catch (Exception) { }
            try { Hotkeys.Stop(); } catch (Exception) { }
        }

        internal static bool PaletteVisible { get { return ps != null && ps.Visible; } }

        // Phím ẩn/hiện palette và phím chụp vùng: chỉ trong AutoCAD (như Ctrl+1). Spec §6.3, 3.1 Q2. Chạy cho MỌI thông điệp -> lọc rẻ trước.
        static void OnPreTranslate(object s, Autodesk.AutoCAD.ApplicationServices.PreTranslateMessageEventArgs e)
        {
            try
            {
                var m = e.Message;
                if (m.message != 0x100 && m.message != 0x104) return;  // WM_KEYDOWN / WM_SYSKEYDOWN
                if ((m.lParam.ToInt64() & 0x40000000) != 0 || Hotkeys.Suspended) return;  // giữ phím (lặp) / đang đặt phím trong Cài đặt
                int vk = (int)m.wParam.ToInt64(), mods = Hotkeys.CurrentMods();
                if (Hotkeys.CaptureKey.Matches(vk, mods))
                {
                    if (!Native.IsWindowEnabled(Acad.MainWindow.Handle)) return;  // hộp thoại modal: để phím tới hộp thoại
                    e.Handled = true;
                    IntPtr fg = Native.GetForegroundWindow();
                    Dispatcher.CurrentDispatcher.BeginInvoke(new Action(() => StartCapture(fg)));
                    return;
                }
                if (!Hotkeys.ToggleKey.Matches(vk, mods)) return;
                if (!Native.IsWindowEnabled(Acad.MainWindow.Handle)) return;  // hộp thoại modal đang mở: để phím tới hộp thoại
                e.Handled = true;
                Dispatcher.CurrentDispatcher.BeginInvoke(new Action(TogglePanel));
            }
            catch (Exception) { }
        }

        static void TogglePanel()
        {
            try
            {
                if (ps != null && ps.Visible) { ReleaseFocus(); ps.Visible = false; }  // trả bàn phím về vùng vẽ rồi ẩn
                else ShowPanel();
            }
            catch (Exception) { }
        }

        // phím tắt (returnTo = cửa sổ đứng trước) hoặc lệnh CLAUDECHUP (IntPtr.Zero). Spec §6.1.
        static void StartCapture(IntPtr returnTo)
        {
            try
            {
                if (!Native.IsWindowEnabled(Acad.MainWindow.Handle)) { System.Media.SystemSounds.Beep.Play(); return; }  // AutoCAD đang mở hộp thoại modal
                EnsurePanel();
                Swap();
                Ui.CaptureRegion(returnTo);
            }
            catch (Exception ex) { try { Ui.Error("Không chụp được màn hình: " + ex.Message); } catch (Exception) { } }
        }

        // Bàn phím: chỉ giữ khi đang gõ trong ô chat. KeepFocus=true thường trực làm Enter/Space/Esc của lệnh CAD
        // chạy vào ô chat (vd COPY kẹt ở "Select objects", Esc không hủy được lệnh).
        internal static void SetKeepFocus(bool on)
        {
            if (ps != null && ps.KeepFocus != on) ps.KeepFocus = on;
        }

        // Chuột rời palette -> nhả bàn phím về vùng vẽ
        internal static void ReleaseFocus()
        {
            SetKeepFocus(false);
            try { Autodesk.AutoCAD.Internal.Utils.SetFocusToDwgView(); } catch { }
        }

        // Q2: ẩn palette khi chụp vùng, chụp xong hiện lại
        internal static void SetPaletteVisible(bool on)
        {
            if (ps != null && ps.Visible != on) ps.Visible = on;
        }

        static void OnRibbonReady(object s, Adw.RibbonItemEventArgs e)
        {
            if (Adw.ComponentManager.Ribbon == null) return;
            Adw.ComponentManager.ItemInitialized -= OnRibbonReady;
            AddRibbon();
        }

        static void AddRibbon()
        {
            var rc = Adw.ComponentManager.Ribbon;
            if (rc == null) return;
            var tab = rc.Tabs.FirstOrDefault(t => t.Id == "ID_TabAddins" || t.Title == "Add-ins")
                ?? rc.Tabs.FirstOrDefault(t => t.Id == "CLAUDE_TAB");
            if (tab == null)  // workspace không có tab Add-ins -> tab riêng
            {
                tab = new Adw.RibbonTab { Title = "Claude AI", Id = "CLAUDE_TAB" };
                rc.Tabs.Add(tab);
            }
            if (tab.Panels.Any(p => p.Source != null && p.Source.Id == "CLAUDE_PANEL")) return;
            var src = new Adw.RibbonPanelSource { Title = "Claude AI", Id = "CLAUDE_PANEL" };
            src.Items.Add(new Adw.RibbonButton
            {
                Text = "Claude AI", ShowText = true, ShowImage = true, Size = Adw.RibbonItemSize.Large, Orientation = Orientation.Vertical,
                LargeImage = IconFrame(32), Image = IconFrame(16), ToolTip = "Mở palette Claude (lệnh CLAUDE)", CommandHandler = new Cmd(ShowPanel)
            });
            var row = new Adw.RibbonRowPanel();
            row.Items.Add(SmallButton("Hội thoại mới", "", "#3DDC4A", () => { ShowPanel(); Ui.NewChat(); }));
            row.Items.Add(new Adw.RibbonRowBreak());
            row.Items.Add(SmallButton("Sửa gợi ý lệnh", "", "#4DA3FF", () => { ShowPanel(); Ui.EditSuggestions(); }));
            src.Items.Add(row);
            tab.Panels.Add(new Adw.RibbonPanel { Source = src });
        }

        static Adw.RibbonButton SmallButton(string text, string glyph, string color, Action run)
        {
            return new Adw.RibbonButton
            {
                Text = text, ShowText = true, ShowImage = true, Size = Adw.RibbonItemSize.Standard, Orientation = Orientation.Horizontal,
                Image = Glyph(glyph, color), CommandHandler = new Cmd(run)
            };
        }

        static ImageSource IconFrame(int size)
        {
            string ico = Path.Combine(ClaudeUi.DllDir, "icon.ico");
            if (!File.Exists(ico)) return null;
            var dec = new IconBitmapDecoder(new Uri(ico), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            return dec.Frames.OrderBy(f => Math.Abs(f.PixelWidth - size)).First();
        }

        // icon 16px vẽ từ font Segoe MDL2 Assets
        static ImageSource Glyph(string ch, string color)
        {
            var tb = new TextBlock { Text = ch, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 14, Foreground = ClaudeUi.BrushOf(color),
                TextAlignment = TextAlignment.Center, Width = 16, Height = 16 };
            tb.Measure(new Size(16, 16));
            tb.Arrange(new Rect(0, 0, 16, 16));
            var bmp = new RenderTargetBitmap(16, 16, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(tb);
            return bmp;
        }

        class Cmd : ICommand
        {
            readonly Action run;
            public Cmd(Action run) { this.run = run; }
            public event EventHandler CanExecuteChanged { add { } remove { } }
            public bool CanExecute(object p) { return true; }
            public void Execute(object p) { run(); }
        }

        static void ShowOnIdle(object s, EventArgs e)
        {
            Acad.Idle -= ShowOnIdle;
            ShowPanel();
        }

        [Autodesk.AutoCAD.Runtime.CommandMethod("CLAUDE")]
        public void Claude() { TogglePanel(); }

        [Autodesk.AutoCAD.Runtime.CommandMethod("CLAUDECHUP")]
        public void ClaudeChup() { StartCapture(IntPtr.Zero); }

        [Autodesk.AutoCAD.Runtime.CommandMethod("CLAUDENEW")]
        public void ClaudeNew()
        {
            ShowPanel();
            Ui.NewChat();
        }

        static void EnsurePanel()
        {
            if (ps != null) return;
            host = new ContentControl();
            Acad.DocumentManager.DocumentBecameCurrent += OnDocCurrent;  // đăng ký một lần (EnsurePanel chỉ dựng ps một lần)
            Acad.DocumentManager.DocumentToBeDestroyed += OnDocClosing;
            Acad.DocumentManager.DocumentDestroyed += OnDocDestroyed;  // đóng bản vẽ cuối: không còn DocumentBecameCurrent -> tự đổi sang UI "không có bản vẽ"
            // GUID cố định -> AutoCAD nhớ vị trí dock/kích thước giữa các lần mở
            ps = new Acw.PaletteSet("CLAUDE AI", new Guid("6f0c2c3e-6a55-4b0e-9a3c-2b7f1f3c8d41"));
            ps.Style = Acw.PaletteSetStyles.ShowAutoHideButton | Acw.PaletteSetStyles.ShowCloseButton | Acw.PaletteSetStyles.ShowPropertiesMenu;
            ps.DockEnabled = Acw.DockSides.Left | Acw.DockSides.Right;
            ps.MinimumSize = new System.Drawing.Size(280, 420);
            ps.Size = new System.Drawing.Size(380, 760);
            ps.KeepFocus = false;  // chỉ bật khi ô chat có focus (xem SetKeepFocus / ReleaseFocus)
            string ico = Path.Combine(ClaudeUi.DllDir, "icon.ico");
            if (File.Exists(ico)) ps.Icon = new System.Drawing.Icon(ico);
            ps.AddVisual("Claude", host, true);
        }

        static void ShowPanel()
        {
            EnsurePanel();
            Swap();
            ps.Visible = true;
        }
    }

    // Phần không phụ thuộc AutoCAD/WPF, không trường static: tìm thư mục cài, tìm claude.exe, đọc JSON.
    // Kiểm bằng installer\test_core.ps1 trên DLL net46 và net8. C# 5 (csc của tests\ cũng biên dịch tệp này).
    public static class Core
    {
        // Chỉ nhận "X:\..." — loại tương đối, "\x" theo ổ hiện hành, "C:x", UNC "\\srv\share"
        public static bool IsDriveAbs(string p)
        {
            return p != null && p.Length >= 3 && ((p[0] >= 'A' && p[0] <= 'Z') || (p[0] >= 'a' && p[0] <= 'z'))
                && p[1] == ':' && p[2] == '\\';
        }

        // Home = thư mục chứa server.py + mcp.json. Setup (và build.cmd máy dev) ghi HKCU\Software\ClaudeCad\Home.
        // Nhận khi là "X:\..." và có mcp.json; không thì %LOCALAPPDATA%\cad-mcp (nơi Setup cài).
        public static string ResolveHome(string reg, string localAppData)
        {
            if (IsDriveAbs(reg))
            {
                try { if (File.Exists(Path.Combine(reg, "mcp.json"))) return reg.TrimEnd('\\'); }
                catch (ArgumentException) { }
            }
            return Path.Combine(localAppData, "cad-mcp");
        }

        // claude.exe: %USERPROFILE%\.local\bin (bộ cài chính thức) rồi các mục PATH dạng "X:\...".
        // Không bao giờ trả tên trần "claude": không chạy nhầm tệp trong thư mục hiện hành của AutoCAD. null = chưa cài.
        public static string FindClaude(string userProfile, string pathVar)
        {
            var dirs = new List<string>();
            if (!string.IsNullOrEmpty(userProfile)) dirs.Add(Path.Combine(userProfile, @".local\bin"));
            dirs.AddRange((pathVar ?? "").Split(';'));
            foreach (string d in dirs)
            {
                string t = d.Trim().Trim('"').Trim();
                if (!IsDriveAbs(t)) continue;
                try
                {
                    string p = Path.Combine(t, "claude.exe");
                    if (File.Exists(p)) return p;
                }
                catch (ArgumentException) { }  // mục PATH có ký tự sai (.NET Framework)
            }
            return null;
        }

        // Như JavaScriptSerializer.DeserializeObject: object -> Dictionary<string, object>, mảng -> IEnumerable,
        // chuỗi/số/bool/null; JSON hỏng -> ném lỗi. .NET 8 không có System.Web.Extensions -> System.Text.Json.
        public static object ParseJson(string s)
        {
#if NET
            using (var d = System.Text.Json.JsonDocument.Parse(s, new System.Text.Json.JsonDocumentOptions { MaxDepth = 256 })) return FromJson(d.RootElement);
#else
            return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(s);
#endif
        }

#if NET
        static object FromJson(System.Text.Json.JsonElement e)
        {
            switch (e.ValueKind)
            {
                case System.Text.Json.JsonValueKind.Object:
                    var o = new Dictionary<string, object>();
                    foreach (var p in e.EnumerateObject()) o[p.Name] = FromJson(p.Value);
                    return o;
                case System.Text.Json.JsonValueKind.Array:
                    var a = new List<object>();
                    foreach (var x in e.EnumerateArray()) a.Add(FromJson(x));
                    return a;
                case System.Text.Json.JsonValueKind.String:
                    return e.GetString();
                case System.Text.Json.JsonValueKind.Number:
                    long l;
                    if (e.TryGetInt64(out l)) return l;
                    return e.GetDouble();
                case System.Text.Json.JsonValueKind.True:
                    return true;
                case System.Text.Json.JsonValueKind.False:
                    return false;
                default:
                    return null;
            }
        }
#endif
    }

    // Chỉ cho tests\ui_send_fail_ai.ps1: registry + Home riêng của harness (không đụng cài đặt thật của user). Sản phẩm không bao giờ đặt
    // TestHooks: định nghĩa ở Providers.cs (Prov.AgyEnv đọc Home; tests\AttachTests.exe không biên dịch ClaudePalette.cs)

    public class ClaudeUi
    {
        // server.py, mcp.json, goi_y.txt, xls2tsv.py. Xem Core.ResolveHome
        public static readonly string Home = TestHooks.Home ?? Core.ResolveHome(Load("Home", null), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        public static readonly string DllDir = Path.GetDirectoryName(typeof(ClaudeUi).Assembly.Location);
        static readonly string SuggestFile = Path.Combine(Home, "goi_y.txt");
        // Tìm lại mỗi lần dùng: cài Claude Code sau khi đã mở AutoCAD vẫn nhận
        internal static string ExeOverride = null;  // chỉ cho tests\ui_send_fail.ps1 (claude giả); sản phẩm không bao giờ đặt
        static string Exe
        {
            get { return ExeOverride ?? Core.FindClaude(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.GetEnvironmentVariable("PATH")); }
        }
        const string NoClaude = "Không tìm thấy claude.exe (Claude Code). Chạy lại Setup để cài, hoặc xem Hướng dẫn sử dụng, mục Xử lý sự cố.";
        const string Default = "Mặc định";
        const string DefaultSuggestions = @"; Mỗi dòng là một gợi ý lệnh cho Claude. Dòng bắt đầu bằng ; bị bỏ qua.
Ghi kích thước tất cả các cạnh của polyline đang chọn
Tính tổng chiều dài các đối tượng đang chọn
Tính diện tích từng polyline kín đang chọn và tổng diện tích
Đếm số lượng từng loại block trong bản vẽ
Liệt kê các layer và số đối tượng trên mỗi layer
Chuyển các text đang chọn sang layer TEXT màu vàng
Tìm và xoá các đối tượng trùng nhau (cùng loại, cùng vị trí)
Vẽ khung bản vẽ A3 tỉ lệ 1:100 tại gốc toạ độ
Chụp màn hình bản vẽ và cho biết đang có gì
Zoom toàn bộ bản vẽ rồi lưu file
";
        // màu lấy từ palette Properties của AutoCAD (xem ClaudePalette.xaml); viền xanh = màu nhấn #0696D7 của CAD
        static readonly Brush Dim = BrushOf("#A9B1BE"), Red = BrushOf("#FF8A80"), Warn = BrushOf("#EBCB8B"), Bubble = BrushOf("#2E3440"), BubbleEdge = BrushOf("#0696D7"), OkDot = BrushOf("#3DDC84"), InfoDot = BrushOf("#6CB6FF");

        public readonly FrameworkElement Page;
        readonly TextBox input;
        readonly TextBlock hint, status, modelLabel, sugCount;
        readonly string defaultInputHint;
        readonly StackPanel log, suggestions;
        readonly ScrollViewer logScroll;
        readonly Button stopBtn;
        readonly ComboBox model, effort, withSel, provider;
        bool syncingCombo;                // đổi ItemsSource của Model/Effort khi đổi provider: không ghi registry
        static int imgSeq;                // số thứ tự ảnh tạm của codex (-i)
        readonly TextBox hkCapture, hkToggle;
        string shownToggleError;
        string shownHotkeyError;  // lỗi phím chụp vùng đã ghi vào hội thoại (không ghi lặp)
        List<string> allSuggestions = new List<string>();
        volatile Live live;  // tiến trình claude đang giữ (đang chạy hoặc ấm giữa 2 tin nhắn), null = không có (T4)
        Turn turn;           // lượt đang chạy (chỉ luồng UI), null = rảnh; sự kiện của lượt đã dừng/bị đè/xong bị bỏ qua
        string phase = "";   // giai đoạn hiện tại cho bộ đếm trên thanh trạng thái
        readonly DispatcherTimer tick, idleTimer;  // tick: 500 ms khi có lượt đang chạy; idleTimer: kill tiến trình ấm sau 10 phút rảnh
        readonly DedupSet dedup = new DedupSet();  // T6: PDF đã gửi đầy đủ trong phiên (SHA-256, chỉ trong RAM)
        readonly object writeGate = new object(), sessionGate = new object();
        const int IdleMinutes = 10;
        Process login;  // cửa sổ "claude auth login" đang mở (chỉ cho mở 1 cửa sổ)
        int steps;
        string last;
        bool filling;  // đang điền gợi ý vào ô nhập -> không lọc lại danh sách (giữ nguyên chỗ để bấm đúp)
        readonly WrapPanel chips;
        readonly UIElement dropHint;
        readonly List<Attachment> pending = new List<Attachment>();  // tệp chờ gửi + chip "đang đọc" (Kind = "loading")
        readonly Dictionary<Attachment, CancellationTokenSource> loading = new Dictionary<Attachment, CancellationTokenSource>();
        readonly BlockingCollection<Action> jobs = new BlockingCollection<Action>();
        Thread worker;   // 1 luồng nền STA cho mọi việc đọc/giải mã tệp (R5)
        int shotNo;      // đánh số anh-dan-N / chup-vung-N
        bool modal;      // đang mở hộp chọn tệp / chụp vùng -> MouseLeave không giật focus
        // 3.1.1 Agent Skills. Skill của người dùng: <Home>\.claude\skills. Bản nháp AI soạn (máy chủ ghi, CAD_CLAUDE_SKILL_DRAFTS): <Home>\skill-nhap, ngoài .claude
        static readonly string SkillsDir = Path.Combine(Home, ".claude", "skills");
        static readonly string DraftsDir = Path.Combine(Home, "skill-nhap");
        TextBlock skillStatus;        // chữ trạng thái hàng Skill ở Cài đặt (Attach.SkillStatusText)
        ContextMenu skillMenu;        // menu "Quản lý ▾"
        ContextMenu oldMenu;          // danh sách hội thoại cũ (D14): ContextMenu phẳng riêng, mở từ mục menu và nút HistBtn
        SkillState skillState = new SkillState();  // kết quả quét mới nhất (StartTurn / RefreshSkillStatus): MỘT đối tượng cho prompt, env, Key, hàng Skill, /tên
        string badStamp;              // Attach.BadNotice: dòng vàng chỉ hiện khi tập skill bị bỏ đổi
        string lastDrafts = "";       // danh sách bản nháp đã báo (không lặp lại mỗi lượt)
        const int CaptureSettleMs = 300;  // chờ AutoCAD vẽ lại sau khi ẩn palette (nút hiệu chỉnh)

        readonly string PinFile;          // %TEMP%\cad_claude_doc_<pid>_<n>.txt
        readonly string AttDir;           // %TEMP%\cad-mcp-att-<pid>_<serial>: PDF cho Codex (read_pdf); tạo khi cần, khoá ACL, xoá ở Mới / đổi provider / Shutdown
        readonly object attGate = new object();
        bool attMade;
        int attSeq;
        readonly Dictionary<string, string> attNames = new Dictionary<string, string>();   // SHA PDF -> tên tệp đã chép (cùng nội dung dùng lại tên)
        readonly Func<string> docName;    // tên bản vẽ của UI này; null = ngoài AutoCAD (harness): tab đang mở như 3.0.x
        // bug 3.3.0 guard: sau vi phạm của Google, lượt KẾ TIẾP (do user gửi, không tự chạy lại) nhận MỘT lần câu nhắc "tool <X> không có". Chữ X đã qua Diag. Xoá khi Mới / đổi provider
        string agyNudge;
        string sessionProv;               // provider đã cấp sessionId: id của provider này không dùng cho provider kia
        string sessionId;                 // F4: không còn tệp session. 3.3.2: id nạp từ <Home>\history khi mở bản vẽ (D9), chỉ gán qua SetSession (D13)
        bool sidFromDisk;                 // sessionId nạp từ tệp lịch sử (D9): bên chỉ đọc phải bỏ (I1.1). Chỉ đọc / ghi trong sessionGate
        // 3.3.2 lịch sử theo bản vẽ (docs\spec-chat-history.md, lô B2). Một History (tay ghi) mỗi ClaudeUi, mở lười ở bản ghi u trong Send (I1.1). Hai khoá CÓ lồng nhau, chỉ theo chiều histGate -> sessionGate (HistRekey); SetSession / HistRoCheck nhả khoá này trước khi lấy khoá kia, không bao giờ lồng ngược
        static string histDir, histInitWhy; static bool histInited;   // histInitWhy: ex.Message của History.Init khi lỗi (ghi chú cho người dùng)
        static readonly object histInitGate = new object();
        readonly object histGate = new object();
        History hist;                     // null = chưa mở tay ghi
        string histKey;                   // null = bản vẽ chưa lưu (bản ghi chỉ ở RAM: histRam)
        int histConv = 1;                 // số hội thoại hiện tại (c)
        bool histOn, histConvOpen, histRo, histNoted, histConvHasA, histConvViol;   // histConvViol (RAM): hội thoại hiện tại đã có Violation -> không bao giờ trích (lấp lối lọt: when() sai, viol treo trong dirtyS, histRam đầy); xoá ở Mới   // histConvHasA: hội thoại hiện tại có bản ghi a (D11 loadempty)
        volatile bool recapPending;       // D12: lượt kế mở PHIÊN MỚI và cần trích tin cũ (D9 khác provider, D10 đổi provider, D11 mất phiên). Mới = false
        string histRoWhy;                 // câu ghi chú khi chỉ đọc (một lần)
        readonly List<HRec> histRam = new List<HRec>();
        static int histWipeEpoch;         // tăng mỗi khi "Xoá toàn bộ lịch sử" được xác nhận: RAM của ui đã Shutdown (histShut) từ trước đó bị bỏ, không ghi ra tệp khi SaveComplete tới
        int shutEpoch;                    // histWipeEpoch lúc Shutdown đặt histShut
        bool histShut;                    // (trong histGate) Shutdown đã chạy khi bản vẽ còn chưa lưu mà RAM còn bản ghi: SaveComplete (nếu người dùng trả lời "Có") ghi dồn nốt rồi gỡ đăng ký
        bool histRamNoted;               // đã ghi chú "bản vẽ chưa lưu" (mỗi ClaudeUi một lần; chỉ luồng UI, ở Send)
        Autodesk.AutoCAD.DatabaseServices.Database saveDb;   // CSDL của bản vẽ đã đăng ký SaveComplete (WatchSave); Shutdown gỡ

        public ClaudeUi() : this(null, 0) { }

        // 3.3.0: chạy MỘT lần (cờ Migrated330): Google chỉ còn tài khoản (Antigravity); xoá khoá API cũ + model / effort cũ. Trả ghi chú cho người dùng (hoặc null)
        static string RunMigrations()
        {
            try { using (var k = Registry.CurrentUser.CreateSubKey(RegKey)) return Prov.MigrateGoogle(k); }
            catch (Exception) { return null; }  // registry không ghi được: thôi, lần sau thử lại (không có cờ)
        }

        public ClaudeUi(Func<string> docName, int serial)
        {
            this.docName = docName;
            string migNote = RunMigrations();
            PinFile = Path.Combine(Path.GetTempPath(), "cad_claude_doc_" + PidOfThis().ToString(CultureInfo.InvariantCulture)
                + "_" + serial.ToString(CultureInfo.InvariantCulture) + ".txt");
            AttDir = Path.Combine(Path.GetTempPath(), "cad-mcp-att-" + PidOfThis().ToString(CultureInfo.InvariantCulture) + "_" + serial.ToString(CultureInfo.InvariantCulture));
            try { File.Delete(PinFile); } catch (Exception) { }  // F4: không dùng tệp sót lại / đặt sẵn
            Page =(FrameworkElement)XamlReader.Load(typeof(ClaudeUi).Assembly.GetManifestResourceStream("ClaudePalette.xaml"));
            input = (TextBox)Page.FindName("Input");
            hint = (TextBlock)Page.FindName("Hint");
            defaultInputHint = hint.Text;
            status = (TextBlock)Page.FindName("Status");
            modelLabel = (TextBlock)Page.FindName("ModelLabel");
            sugCount = (TextBlock)Page.FindName("SugCount");
            log = (StackPanel)Page.FindName("Log");
            suggestions = (StackPanel)Page.FindName("Suggestions");
            logScroll = (ScrollViewer)Page.FindName("LogScroll");
            stopBtn = (Button)Page.FindName("StopBtn");
            chips = (WrapPanel)Page.FindName("Chips");
            dropHint = (UIElement)Page.FindName("DropHint");
            Attach.Home = Home;
            tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            tick.Tick += (s, e) =>   // guard-ok: có try/catch riêng (D5)
            {
                try
                {
                    var t = turn;
                    if (t == null) { tick.Stop(); return; }
                    status.Text = phase + " · " + Sec(t.Sw.ElapsedMilliseconds);
                }
                catch (Exception) { }  // D5: không để ngoại lệ thoát ra khỏi Tick (sập AutoCAD)
            };
            ThreadPool.QueueUserWorkItem(_ => CleanStalePins());
            idleTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(IdleMinutes) };
            idleTimer.Tick += (s, e) =>   // guard-ok: có try/catch riêng
            {
                try { idleTimer.Stop(); if (turn == null) KillLive(); }
                catch (Exception) { }
            };

            // Enter gửi (đang chạy thì đè lệnh mới), Shift+Enter xuống dòng, Esc dừng, Ctrl+V / Shift+Insert: tệp/ảnh thành chip, chữ dán như cũ
            input.PreviewKeyDown += (s, e) =>   // guard-ok: từng nhánh tự gọi Guard, e.Handled đặt ngoài Guard
            {
                if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0) { e.Handled = true; Guard(() => Send(input.Text)); }
                else if (e.Key == Key.Escape) { e.Handled = true; Guard(() => Stop(true, "stopped")); }
                else if ((e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control) || (e.Key == Key.Insert && Keyboard.Modifiers == ModifierKeys.Shift))
                {
                    bool took = false;
                    Guard(() =>
                    {
                        IDataObject d;
                        try { d = Clipboard.GetDataObject(); }
                        catch (Exception ex) { AddText("Không đọc được clipboard: " + ex.Message, Red); took = true; return; }
                        if (SafeTake(d, true)) took = true;
                    });
                    if (took) e.Handled = true;
                }
            };
            input.TextChanged += (s, e) => Guard(() =>
            {
                hint.Visibility = input.Text == "" ? Visibility.Visible : Visibility.Collapsed;
                if (!filling) FilterSuggestions();
            });
            // gõ trong ô chat: giữ bàn phím; chuột rời palette: trả bàn phím cho AutoCAD
            // (bỏ qua khi đang mở danh sách combo - danh sách là cửa sổ popup, chuột vào đó cũng tính là rời Page)
            input.GotKeyboardFocus += (s, e) => Guard(() => Commands.SetKeepFocus(true));
            Page.MouseLeave += (s, e) => Guard(() => LeaveFocus());
            // ô chữ trong hội thoại tự nuốt lăn chuột -> cuộn khung hội thoại ở đây
            logScroll.PreviewMouseWheel += (s, e) => { e.Handled = true; Guard(() => logScroll.ScrollToVerticalOffset(logScroll.VerticalOffset - e.Delta / 3.0)); };
            ((Button)Page.FindName("SendBtn")).Click += (s, e) => Guard(() => Send(input.Text));
            ((Button)Page.FindName("NewBtn")).Click += (s, e) => Guard(() => NewChat());
            stopBtn.Click += (s, e) => Guard(() => Stop(true, "stopped"));
            ((Button)Page.FindName("AttachBtn")).Click += (s, e) => Guard(() => PickFiles());
            ((Button)Page.FindName("CaptureBtn")).Click += (s, e) => Guard(() => CaptureRegion(IntPtr.Zero));
            var histBtn = (Button)Page.FindName("HistBtn");
            histBtn.Click += (s, e) => Guard(() => ShowOldChats(histBtn));
            // kéo tệp vào bất kỳ chỗ nào của palette: sự kiện Preview ở gốc chạy trước TextBox/ScrollViewer
            Page.PreviewDragEnter += (s, e) => Guard(() => OnDragOver(e));   // OnDragOver tự đặt e.Effects / e.Handled như cũ
            Page.PreviewDragOver += (s, e) => Guard(() => OnDragOver(e));
            Page.PreviewDragLeave += (s, e) => Guard(() => ShowDropHint(false));  // cả khi Esc huỷ kéo
            Page.PreviewDrop += (s, e) =>   // guard-ok: có try/catch riêng
            {
                ShowDropHint(false);
                try
                {
                    if (HasFiles(e.Data)) { e.Handled = true; SafeTake(e.Data, false); input.Focus(); }  // R-A2: thả = chuột ở trên palette, an toàn để lấy focus
                }
                catch (Exception ex) { AddText("Lỗi kéo thả: " + ex.Message, Red); }
            };

            string p0 = ProviderValue() ?? Prov.Claude;
            model = Combo("Model", Prov.ModelItems(p0, Default), Default);
            effort = Combo("Effort", Prov.EffortItems(p0, Default), Default);
            withSel = Combo("WithSelection", new[] { "Có", "Không" }, "Có");
            provider = (ComboBox)Page.FindName("Provider");
            provider.ItemsSource = Prov.LabelList();
            authMode = (ComboBox)Page.FindName("AuthMode");
            SelectProviderLabel();
            SelectAuthLabel();
            provider.SelectionChanged += (s, e) => Guard(() =>
            {
                if (syncingProvider || provider.SelectedIndex < 0) return;
                string np = Prov.All[provider.SelectedIndex];
                if (np == ProviderValue()) return;
                ClearKeyBox();
                Save("Provider", np);
                ReloadProviderCombos();
                RefreshProviderUi();
                Commands.KillIdleAll();  // mọi bản vẽ: tiến trình ấm của provider cũ không dùng lại được
                ResetSession();          // session id của provider này không dùng được ở provider kia. Giữ log + tệp chờ (D10)
                SelectAuthLabel();
                keyOpen = NeedsKeyEntry();
                RefreshAuth();
                Note("— Đã chuyển sang " + Prov.Short(np) + ": AI bắt đầu phiên mới, kèm trích tin cũ —", HorizontalAlignment.Left);
            });
            authMode.SelectionChanged += (s, e) => Guard(() =>
            {
                string p = ProviderValue();
                if (syncingAuth || p == null || authMode.SelectedIndex < 0) return;
                Save(Prov.AuthModeName(p), Prov.AuthFromIndex(p, authMode.SelectedIndex));
                keyOpen = NeedsKeyEntry();
                AuthChanged();
            });
            ((UIElement)Page.FindName("ApiKeyHeader")).MouseLeftButtonUp += (s, e) => { e.Handled = true; Guard(() => SetKeyOpen(!keyOpen)); };
            ((Button)Page.FindName("ApiKeySave")).Click += (s, e) => Guard(() => SaveKey());
            ((Button)Page.FindName("ApiKeyPaste")).Click += (s, e) => Guard(() => PasteKey());
            ((Button)Page.FindName("ApiKeyClear")).Click += (s, e) => Guard(() => { string pv = SelectedKeyProvider(); if (pv != null) { Delete(Prov.BlobName(pv == Prov.Gemini ? Prov.GeminiApi : pv)); ClearKeyBox(); keyOpen = NeedsKeyEntry(); AuthChanged(); } });
            var keyBox = (PasswordBox)Page.FindName("ApiKeyBox");
            var keyHint = (TextBlock)Page.FindName("ApiKeyHint");
            keyBox.PasswordChanged += (s, e) => Guard(() =>
            {
                using (var value = keyBox.SecurePassword)
                    keyHint.Visibility = value.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            });
            keyBox.GotKeyboardFocus += (s, e) => Guard(() => Commands.SetKeepFocus(true));  // như ô chat / ô phím tắt: không có thì AutoCAD nuốt phím gõ vào ô
            keyBox.KeyDown += (s, e) => { if (e.Key == Key.Enter) { e.Handled = true; Guard(() => SaveKey()); } };
            keyOpen = NeedsKeyEntry();
            RefreshAuth();
            hkCapture = HotkeyBox("HotkeyCapture");
            hkToggle = HotkeyBox("HotkeyToggle");
            ((UIElement)Page.FindName("EditSuggestions")).MouseLeftButtonUp += (s, e) => Guard(() => EditSuggestions());
            ((UIElement)Page.FindName("ReloadSuggestions")).MouseLeftButtonUp += (s, e) => Guard(() => LoadSuggestions());
            // hàng Skill: chữ trạng thái + link "Quản lý ▾" mở menu (ba handler skill giữ nguyên, chỉ đổi nơi gọi)
            skillStatus = (TextBlock)Page.FindName("SkillStatus");
            skillMenu = (ContextMenu)Page.FindName("SkillMenu");
            var manage = (TextBlock)Page.FindName("SkillManage");
            // F3 (3.3.2): IsOpen = true nằm TRONG Guard (chính chỗ này từng ném InvalidOperationException làm sập AutoCAD); e.Handled đặt ngoài Guard
            manage.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                Guard(() => { AnchorMenu(skillMenu, manage, false, Page.ActualWidth - 8); skillMenu.IsOpen = true; });
            };
            ((MenuItem)Page.FindName("MenuOpenSkills")).Click += (s, e) => Guard(() => OpenSkillFolder());
            ((MenuItem)Page.FindName("MenuNewSkill")).Click += (s, e) => Guard(() => NewSkillFile());
            ((MenuItem)Page.FindName("MenuImportSkill")).Click += (s, e) => Guard(() => ImportSkillUi());
            ((MenuItem)Page.FindName("MenuCheckSkills")).Click += (s, e) => Guard(() => CheckSkillsUi());
            ((MenuItem)Page.FindName("MenuDelHist")).Click += (s, e) => Guard(() => DeleteDrawingHistory());
            ((MenuItem)Page.FindName("MenuDelAll")).Click += (s, e) => Guard(() => DeleteAllHistory());
            var oldChats = (MenuItem)Page.FindName("MenuOldChats");
            skillMenu.Opened += (s, e) => Guard(() => oldChats.IsEnabled = OldConvs().Count > 0);   // D14: mục mờ khi không có hội thoại cũ
            oldChats.Click += (s, e) => Guard(() => Page.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => Guard(() => ShowOldChats(manage)))));   // BeginInvoke: SkillMenu đóng xong rồi mới mở menu mới
            ((MenuItem)Page.FindName("MenuLogin")).Click += (s, e) => Guard(() => { Stop(true, "stopped"); KillLive(); Login(); });
            ((MenuItem)Page.FindName("MenuCheck")).Click += (s, e) => Guard(() => CheckLogin());
            ((Expander)Page.FindName("SettingsSection")).Expanded += (s, e) => Guard(() => RefreshSkillStatus());
            skillMenu.Closed += (s, e) => Guard(LeaveSoon);
            foreach (var cb in new[] { provider, model, effort, withSel, authMode }) cb.DropDownClosed += (s, e) => Guard(LeaveSoon);

            UpdateLabels();
            if (migNote != null) Note(migNote, HorizontalAlignment.Left);
            LoadSuggestions();
            RefreshProviderUi();
            HistRestore();  // D8: lịch sử bản vẽ (hoặc lời chào nếu chưa có)
            ShowHotkeys(true);  // lỗi đăng ký phím lúc khởi động hiện sau lời chào
        }

        // menu / combo đóng khi chuột đã ở ngoài palette (bấm vào bản vẽ, Esc): MouseLeave đã chạy lúc popup còn mở nên không ai nhả bàn phím -> nhả ở đây.
        // Mức Input: Click của MenuItem chạy trước (ImportSkillUi kịp đặt modal)
        void LeaveSoon() { Page.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => { if (!Page.IsMouseOver) LeaveFocus(); })); }

        // Chuột rời palette, hoặc combo / menu vừa đóng khi chuột đã ở ngoài: trả bàn phím cho AutoCAD (quyết định ở Attach.LeaveAction).
        // Combo và menu là popup giữ capture: MouseLeave chạy lúc chúng còn mở nên bị bỏ qua, nên khi đóng phải gọi lại ở đây
        void LeaveFocus()
        {
            bool open = (model != null && model.IsDropDownOpen) || (effort != null && effort.IsDropDownOpen)
                || (withSel != null && withSel.IsDropDownOpen) || (authMode != null && authMode.IsDropDownOpen) || (provider != null && provider.IsDropDownOpen) || (skillMenu != null && skillMenu.IsOpen);
            int a = Attach.LeaveAction(modal, Page.IsKeyboardFocusWithin, open);
            if (a == Attach.LeaveKeepOff) Commands.SetKeepFocus(false);
            else if (a == Attach.LeaveRelease) Commands.ReleaseFocus();
        }

        public static Brush BrushOf(string hex) { return (Brush)new BrushConverter().ConvertFromString(hex); }

        static string RegKey { get { return TestHooks.RegKey ?? @"Software\ClaudeCad"; } }
        public static string Load(string name, string def)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(RegKey)) return k.GetValue(name) as string ?? def;
        }
        public static void Save(string name, string value)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(RegKey)) k.SetValue(name, value);
        }
        public static void Delete(string name)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(RegKey)) k.DeleteValue(name, false);
        }

        // ---------- đăng nhập: tài khoản Claude / API key (spec-3.1.0 §B) ----------

        const string AccountMode = Prov.AccountMode, ApiKeyMode = Prov.ApiKeyMode;  // mã lưu registry (F2c)
        internal static int LoginGen;  // tăng khi "claude auth login" xong
        readonly ComboBox authMode;
        bool syncingAuth, syncingProvider, keyOpen;

        // spec-multi-provider §3: registry "Provider" (claude|codex|gemini). Thiếu = claude; giá trị lạ / sai kiểu = null -> không spawn (fail-closed)
        static string ProviderValue()
        {
            object raw;
            using (var k = Registry.CurrentUser.CreateSubKey(RegKey)) raw = k.GetValue("Provider");
            return Prov.Parse(raw);
        }
        // null = giá trị lạ -> không spawn (fail-closed). Chưa có giá trị: cả 3 = account (Google / Antigravity chỉ đăng nhập tài khoản, không có API key; giá trị apikey cũ của Gemini được MigrateGoogle đổi về account). Registry: AuthMode (claude), AuthMode.codex, AuthMode.gemini
        static string AuthModeValue(string p)
        {
            object raw;
            using (var k = Registry.CurrentUser.CreateSubKey(RegKey)) raw = k.GetValue(Prov.AuthModeName(p));
            return Prov.AuthModeFor(p, raw);  // chỉ khi KHÔNG có giá trị mới ra mặc định; sai kiểu (không phải chuỗi) = lạ
        }
        // N1: provider + chế độ thô + băm chuỗi blob của provider (KHÔNG giải mã) + lần đăng nhập -> đổi gì thì tiến trình ấm không còn khớp Key
        static string AuthStamp(string p) { return p + ":" + (Load(Prov.AuthModeName(p), "") ?? "") + ":" + Attach.Sha8(Load(Prov.BlobName(p), "")) + ":" + LoginGen; }
        static bool HasKeyBlob(string p) { return !string.IsNullOrEmpty(Load(Prov.BlobName(p), null)); }  // N2: không giải mã
        static string ApiPython() { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"cad-mcp\python\python.exe"); }
        static string OfficialClaude() { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @".local\bin\claude.exe"); }

        // MỌI tiến trình claude (chat, auth status, auth login) tạo ở đây. Đọc chế độ đúng 1 lần, trả ra qua api. Lỗi -> ném, không spawn.
        // M2: key chỉ cần tại Process.Start; xoá khỏi psi để nó không nằm trong Process.StartInfo suốt đời tiến trình ấm
        static void DropKey(ProcessStartInfo psi) { psi.EnvironmentVariables.Remove("ANTHROPIC_API_KEY"); psi.EnvironmentVariables.Remove("CODEX_API_KEY"); }

        // MỌI tiến trình claude / codex / gemini tạo ở đây (provider đọc 1 lần ở nơi gọi). Nhánh claude: đúng mã 3.1.1.
        // codex/gemini: cổng Prov.SpawnProblem (H1, H2), env riêng Prov.ProviderEnv (M2, CODEX_HOME / GEMINI_CLI_HOME...). Gemini: key KHÔNG vào env (chỉ qua stdin ACP)
        // realProfile (chỉ Google: console /login, trạng thái): giữ 4 biến profile THẬT (Edge mở hồ sơ mới khi profile bị đổi, spec §8 Q9); mặc định = profile agy-home\profile
        static ProcessStartInfo NewPsi(string provider, string exe, string args, out bool api, bool realProfile = false)
        {
            string mode = AuthModeValue(provider);
            if (mode == null) throw new Exception("Cài đặt Đăng nhập có giá trị lạ: chọn lại " + Prov.AuthLabels(provider)[0] + " trong Cài đặt.");
            api = mode == ApiKeyMode;
            string key = null;
            if (api && !Prov.Direct(provider))
            {
                // N6: key chỉ đưa cho exe của bộ cài chính thức, không lấy từ PATH (ExeOverride: chỉ harness test). Google không có chế độ API key (AuthModeFor luôn account)
                if (ExeOverride == null && !string.Equals(exe, provider == Prov.Claude ? OfficialClaude() : Prov.Exe(provider, Home), StringComparison.OrdinalIgnoreCase))
                    throw new Exception(provider == Prov.Claude ? "Chế độ API key chỉ dùng claude.exe cài ở %USERPROFILE%\\.local\\bin (bộ cài chính thức). Chạy lại Setup."
                        : "Chế độ API key chỉ dùng " + Prov.Short(provider) + " CLI do Setup cài trong thư mục của palette. Chạy lại Setup.");
                string blob = Load(Prov.BlobName(provider), null);
                if (string.IsNullOrEmpty(blob)) throw new Exception("Chưa có API key: dán key vào Cài đặt → Đăng nhập → API key rồi bấm Lưu.");
                key = Prov.Unprotect(provider, blob);
                if (key == null || Prov.KeyProblem(provider, key) != null)  // F2a: hỏng -> không spawn, không tự xoá
                    throw new Exception("API key đã lưu bị hỏng hoặc không giải mã được (đổi máy / đổi tài khoản Windows?): dán lại key trong Cài đặt → Đăng nhập → API key.");
            }
            string bad = Prov.SpawnProblem(provider, Home, Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));  // R1 (cấu hình Antigravity cấp máy), H1, L5
            if (bad != null) throw new Exception(bad);
            if (provider == Prov.Gemini && ExeOverride == null)
            {
                string eb = Prov.AgyExeProblem(exe);  // D9: đúng bản ghim + chữ ký Google LLC, mỗi phiên palette một lần
                if (eb != null) throw new Exception(eb);
            }
            var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, WorkingDirectory = Prov.WorkDir(provider, Home) ?? Home };
            if (Prov.Direct(provider))
            {
                if (!api || !string.Equals(exe, ApiPython(), StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Sai cấu hình tiến trình API.");
                psi.EnvironmentVariables.Clear();
                foreach (string name in new[] { "SystemRoot", "SystemDrive", "TEMP", "TMP", "USERPROFILE", "LOCALAPPDATA", "APPDATA" })
                {
                    string value = Environment.GetEnvironmentVariable(name);
                    if (value != null) psi.EnvironmentVariables[name] = value;
                }
                return psi;
            }
            Attach.AuthEnv(psi.EnvironmentVariables, provider == Prov.Claude ? key : null);
            if (provider == Prov.Gemini && realProfile) { Prov.RuntimeScrub(psi.EnvironmentVariables); Prov.AgyEnv(psi.EnvironmentVariables, null); }
            else if (provider != Prov.Claude) Prov.ProviderEnv(psi.EnvironmentVariables, provider, Home, key);
            return psi;
        }

        ComboBox Combo(string name, string[] items, string def)
        {
            var c = (ComboBox)Page.FindName(name);
            c.ItemsSource = items;
            string v = Load(RegName(name), def);
            c.SelectedItem = items.Contains(v) ? v : def;
            c.SelectionChanged += (s, e) =>
            {
                if (syncingCombo || c.SelectedItem == null) return;
                Save(RegName(name), (string)c.SelectedItem);
                UpdateLabels();
                if ((name == "Model" || name == "Effort") && turn == null) KillLive();  // I1: args đổi -> không dùng lại tiến trình ấm
            };
            return c;
        }

        // Cài đặt lưu chung (registry), mỗi UI có ô riêng: đổi bản vẽ thì nạp lại để ô không hiện giá trị cũ
        internal void SyncSettings()
        {
            ReloadProviderCombos();
            SyncCombo(withSel, "WithSelection", "Có");
            SelectProviderLabel();
            RefreshProviderUi();
            SelectAuthLabel();
            keyOpen = NeedsKeyEntry();
            RefreshAuth();
            ClearKeyBox();  // M5: key đang gõ dở không đi theo sang bản vẽ khác
            UpdateLabels();
            ShowHotkeys(false);  // phím tắt lưu chung: vẽ lại ô của UI này
        }

        static void SyncCombo(ComboBox c, string name, string def)
        {
            string v = Load(RegName(name), def);
            c.SelectedItem = ((string[])c.ItemsSource).Contains(v) ? v : def;
        }

        // Model / Mức suy nghĩ lưu riêng theo provider (Model, Model.codex, Model.gemini...)
        static string RegName(string name) { return Prov.RegName(name, ProviderValue()); }

        void ReloadProviderCombos()
        {
            string p = ProviderValue() ?? Prov.Claude;
            syncingCombo = true;
            try
            {
                model.ItemsSource = Prov.ModelItems(p, Default);
                effort.ItemsSource = Prov.EffortItems(p, Default);
                SyncCombo(model, "Model", Default);
                SyncCombo(effort, "Effort", Default);
            }
            finally { syncingCombo = false; }
            UpdateLabels();
        }

        // Nhãn menu Quản lý ▾ theo provider (skill dùng được với mọi provider)
        void RefreshProviderUi()
        {
            string p = ProviderValue() ?? Prov.Claude;
            ((MenuItem)Page.FindName("MenuLogin")).Header = "Đăng nhập " + Prov.Short(p) + "…";
            if (((Expander)Page.FindName("SettingsSection")).IsExpanded) RefreshSkillStatus();  // chưa mở thì không quét ổ đĩa; mở ra sẽ quét (Expanded)
        }

        void CheckLogin()
        {
            string p = ProviderValue();
            if (p == null) { Note("Giá trị Nhà cung cấp lạ: chọn lại trong Cài đặt.", HorizontalAlignment.Left); return; }
            ThreadPool.QueueUserWorkItem(_ =>
            {
                string s = AccountInfoFor(p);
                try { Page.Dispatcher.BeginInvoke((Action)(() => Note(s, HorizontalAlignment.Left))); } catch (Exception) { }
            });
        }

        void SelectProviderLabel()
        {
            string p = ProviderValue();
            syncingProvider = true;
            try { provider.SelectedIndex = p == null ? -1 : Array.IndexOf(Prov.All, p); }  // lạ -> trống, user phải chọn lại
            finally { syncingProvider = false; }
        }

        // Combo Đăng nhập đổi nhãn theo provider (Google / Antigravity: chỉ tài khoản)
        void SelectAuthLabel()
        {
            string p = ProviderValue() ?? Prov.Claude;
            string m = AuthModeValue(p);
            syncingAuth = true;
            try
            {
                authMode.ItemsSource = Prov.AuthLabels(p);
                authMode.SelectedIndex = m == null ? -1 : Prov.AuthIndex(p, m);  // lạ -> trống, user phải chọn lại
            }
            finally { syncingAuth = false; }
        }

        void ClearKeyBox() { ((PasswordBox)Page.FindName("ApiKeyBox")).Clear(); }  // M5

        void SaveKey()
        {
            var box = (PasswordBox)Page.FindName("ApiKeyBox");
            string k = (box.Password ?? "").Trim();
            box.Clear();
            SaveKeyText(k);
        }

        // M3a: không phụ thuộc focus bàn phím (AutoCAD hay nuốt Ctrl+V). Không hiển thị, không log nội dung clipboard
        void PasteKey()
        {
            string k;
            try { k = (Clipboard.GetText() ?? "").Trim(); }
            catch (Exception) { ShowAuthStatus("Không đọc được clipboard (đang bị chương trình khác giữ). Thử lại.", true, true); return; }
            if (k == "") { ShowAuthStatus("Clipboard không có chữ: sao chép API key rồi bấm Dán & lưu.", true, true); return; }
            SaveKeyText(k);
        }

        // đường lưu duy nhất: Prov.KeyProblem -> Prov.Protect -> registry (mỗi provider một giá trị + entropy riêng)
        string SelectedKeyProvider()
        {
            string selected = Prov.FromLabel(provider.SelectedItem as string);
            return selected == ProviderValue() ? selected : null;
        }

        void SaveKeyText(string k)
        {
            string pv = SelectedKeyProvider();
            if (pv == null) { ShowAuthStatus("Giá trị Nhà cung cấp lạ: chọn lại Claude, Codex hoặc Google.", true, true); return; }
            string target = pv == Prov.Gemini ? Prov.GeminiApi : pv;
            string p = Prov.KeyProblem(target, k);
            if (p != null) { ShowAuthStatus(p, true, true); return; }
            try
            {
                Save(Prov.BlobName(target), Prov.Protect(target, k));
                Save(Prov.AuthModeName(target), ApiKeyMode);
            }
            catch (Exception ex) { ShowAuthStatus("Không lưu được key: " + Attach.Redact(ex.Message), true, true); return; }
            if (target != pv) provider.SelectedIndex = Array.IndexOf(Prov.All, target);
            SelectAuthLabel();
            ClearKeyBox();
            keyOpen = false;
            AuthChanged();
        }

        void AuthChanged() { Commands.KillIdleAll(); RefreshAuth(); }  // mọi bản vẽ, không chỉ bản vẽ này
        internal void KillIdle() { if (turn == null) KillLive(); }

        bool NeedsKeyEntry()
        {
            string p = ProviderValue();
            if (p == null) return false;
            string m = AuthModeValue(p);
            string target = p == Prov.Gemini ? Prov.GeminiApi : p;
            return m == ApiKeyMode && !HasKeyBlob(target);
        }

        internal void SetKeyOpen(bool open)
        {
            keyOpen = open;
            if (!open) ClearKeyBox();
            RefreshAuth();
        }

        void ShowAuthStatus(string text, bool error, bool openDrawer = false)
        {
            var st = (TextBlock)Page.FindName("AuthStatus");
            st.Text = text;
            st.Foreground = error ? Red : Dim;
            if (openDrawer && ProviderValue() != null)
            {
                keyOpen = true;
                ((UIElement)Page.FindName("ApiKeyVal")).Visibility = Visibility.Visible;
                ((UIElement)Page.FindName("ApiKeyTriRight")).Visibility = Visibility.Collapsed;
                ((UIElement)Page.FindName("ApiKeyTriDown")).Visibility = Visibility.Visible;
                ((TextBlock)Page.FindName("ApiKeyToggleLink")).Text = "Ẩn";
            }
        }

        internal void RefreshAuth()
        {
            string p = ProviderValue();
            hint.Text = p == Prov.DeepSeek ? "DeepSeek chỉ đọc. Để sửa bản vẽ, bắt đầu tin nhắn bằng “Sửa CAD:”." : defaultInputHint;
            var sum = (TextBlock)Page.FindName("ApiKeySummary");
            var dot = (System.Windows.Shapes.Ellipse)Page.FindName("ApiKeyDot");
            var link = (TextBlock)Page.FindName("ApiKeyToggleLink");
            if (p == null)
            {
                keyOpen = false;
                ((UIElement)Page.FindName("ApiKeyVal")).Visibility = Visibility.Collapsed;
                ((UIElement)Page.FindName("ApiKeyTriRight")).Visibility = Visibility.Visible;
                ((UIElement)Page.FindName("ApiKeyTriDown")).Visibility = Visibility.Collapsed;
                ((TextBlock)Page.FindName("KeyCaption")).Text = "API key";
                sum.Text = "Lỗi cài đặt";
                sum.Foreground = Red;
                dot.Fill = Red;
                link.Text = "";
                ClearKeyBox();
                ShowAuthStatus("Giá trị Nhà cung cấp lạ: chọn lại Claude, Codex hoặc Google.", true);
                return;
            }
            string m = AuthModeValue(p);
            string target = p == Prov.Gemini ? Prov.GeminiApi : p;
            bool saved = HasKeyBlob(target);
            ((UIElement)Page.FindName("ApiKeyVal")).Visibility = keyOpen ? Visibility.Visible : Visibility.Collapsed;
            ((UIElement)Page.FindName("ApiKeyTriRight")).Visibility = keyOpen ? Visibility.Collapsed : Visibility.Visible;
            ((UIElement)Page.FindName("ApiKeyTriDown")).Visibility = keyOpen ? Visibility.Visible : Visibility.Collapsed;
            ((Button)Page.FindName("ApiKeyClear")).Visibility = saved ? Visibility.Visible : Visibility.Collapsed;
            ((TextBlock)Page.FindName("KeyCaption")).Text = "API key " + Prov.Short(target);
            ((TextBlock)Page.FindName("ApiKeyHint")).Text = saved ? "Nhập key mới để thay thế" : "Nhập hoặc dán key tại đây";
            link.Text = keyOpen ? "Ẩn" : (saved ? "Đổi" : "Nhập");
            if (m == null)
            {
                sum.Text = "Chọn lại đăng nhập";
                sum.Foreground = Red;
                dot.Fill = Red;
                ShowAuthStatus("Chọn lại cách đăng nhập.", true);
            }
            else if (ExeOverride == null && !Prov.Installed(p, Home) && p != Prov.Gemini)
            {
                sum.Text = saved ? "Đã lưu (thiếu CLI)" : "Thiếu CLI";
                sum.Foreground = Red;
                dot.Fill = Red;
                ShowAuthStatus("Chưa cài " + Prov.Short(p) + " CLI. Chạy lại Setup để kết nối.", true);
            }
            else if (p == Prov.Gemini)
            {
                sum.Text = "Tài khoản Google";
                sum.Foreground = Dim;
                dot.Fill = InfoDot;
                ShowAuthStatus("Lưu key để chuyển sang Gemini API.", false);
            }
            else if (m == AccountMode)
            {
                sum.Text = saved ? "Tài khoản (có key)" : "Dùng tài khoản";
                sum.Foreground = Dim;
                dot.Fill = InfoDot;
                ShowAuthStatus("Đang dùng tài khoản. Lưu key để chuyển sang API.", false);
            }
            else
            {
                sum.Text = saved ? "Đã lưu key" : "Chưa lưu key";
                sum.Foreground = saved ? (Brush)Page.FindResource("Text") : Warn;
                dot.Fill = saved ? OkDot : Warn;
                ShowAuthStatus(saved ? "Đã lưu key cho " + Prov.Short(target) + "." : "Chưa lưu API key.", false);
            }
        }

        void UpdateLabels()
        {
            string m = (string)model.SelectedItem, ef = (string)effort.SelectedItem;
            modelLabel.Text = (m == Default ? "model mặc định" : m) + (ef == Default ? "" : " · " + ef);
        }

        // ---------- phím tắt (spec-hotkeys §6-8) ----------

        public static void ApplyHotkeys()
        {
            Hotkeys.Apply(Load("HotkeyCapture", Hotkeys.DefaultCapture), Load("HotkeyToggle", Hotkeys.DefaultToggle));
        }

        internal void Error(string msg) { AddText(msg, Red); }

        TextBox HotkeyBox(string name)
        {
            var box = (TextBox)Page.FindName(name);
            // bấm vào ô = chuột đang trên palette -> giữ bàn phím được (R-A2). Nhả phím toàn hệ thống để bấm lại đúng tổ hợp đang dùng.
            box.GotKeyboardFocus += (s, e) =>
            {
                Commands.SetKeepFocus(true);
                Hotkeys.Suspend(true);
                box.Text = "Bấm tổ hợp phím…";
                box.Foreground = Dim;
            };
            box.LostKeyboardFocus += (s, e) =>
            {
                try { Hotkeys.Suspend(false); ShowHotkeys(true); }
                catch (Exception ex) { AddText("Phím tắt: " + ex.Message, Red); }
            };
            box.PreviewKeyDown += (s, e) =>
            {
                e.Handled = true;
                if (e.IsRepeat) return;  // giữ phím: không báo lỗi lặp
                try
                {
                    Key k = e.Key == Key.System ? e.SystemKey : e.Key == Key.ImeProcessed ? e.ImeProcessedKey
                        : e.Key == Key.DeadCharProcessed ? e.DeadCharProcessedKey : e.Key;
                    if (k == Key.Escape) { DropFocus(box); return; }
                    if (ApplyHotkeyInput(name, k, Keyboard.Modifiers)) DropFocus(box);  // mất focus -> đăng ký lại ngay
                }
                catch (Exception ex) { AddText("Phím tắt: " + ex.Message, Red); }
            };
            ((UIElement)Page.FindName(name + "Clear")).MouseLeftButtonUp += (s, e) => ClearHotkey(name);
            return box;
        }

        // xoá cả focus logic: nếu không, kích hoạt lại palette trả focus vào ô -> tự vào chế độ bấm phím (và nhả phím chụp vùng)
        static void DropFocus(TextBox box)
        {
            FocusManager.SetFocusedElement(FocusManager.GetFocusScope(box), null);
            Commands.ReleaseFocus();
        }

        // true = đã nhận (lưu + áp dụng); false = mới bấm phím bổ trợ, hoặc bị từ chối (đã báo đỏ)
        internal bool ApplyHotkeyInput(string name, Key key, ModifierKeys mods)
        {
            if (key == Key.LeftCtrl || key == Key.RightCtrl || key == Key.LeftAlt || key == Key.RightAlt
                || key == Key.LeftShift || key == Key.RightShift || key == Key.LWin || key == Key.RWin) return false;
            if (key == Key.Back) return false;  // UniKey dùng Backspace sửa dấu: bỏ qua. Tắt bằng Delete hoặc ×
            if (key == Key.Delete && mods == ModifierKeys.None) { ClearHotkey(name); return true; }
            int vk = KeyInterop.VirtualKeyFromKey(key);
            if (vk == 0) return false;  // Key.None / VK_PACKET (bộ gõ chèn phím): không được thành "tắt"
            var k = new HotKey((int)mods, vk);
            bool global = name == "HotkeyCapture";
            string err = HotKey.Problem(k, global);
            HotKey other = global ? Hotkeys.ToggleKey : Hotkeys.CaptureKey;
            if (err == null && other.Matches(k.Vk, k.Mods)) err = k + " đang dùng cho phím " + (global ? "ẩn/hiện palette." : "chụp vùng.");
            if (err != null) { AddText("Phím tắt: " + err, Red); return false; }
            Save(name, k.ToString());
            ApplyHotkeys();
            ShowHotkeys(true);
            return true;
        }

        internal void ClearHotkey(string name)
        {
            Save(name, "");
            ApplyHotkeys();
            ShowHotkeys(false);
        }

        internal void ShowHotkeys(bool log)
        {
            string err = Hotkeys.CaptureError;
            Paint(hkCapture, Hotkeys.CaptureKey, err);
            string terr = Hotkeys.ToggleError;
            Paint(hkToggle, Hotkeys.ToggleKey, terr);
            if (log && err != null && err != shownHotkeyError) AddText("Phím chụp vùng: " + err, Red);
            if (log && terr != null && terr != shownToggleError) AddText("Phím ẩn/hiện palette: " + terr, Red);
            shownHotkeyError = err;
            shownToggleError = terr;
        }

        void Paint(TextBox b, HotKey k, string err)
        {
            if (b.IsKeyboardFocused) return;  // đang chờ bấm phím
            b.Text = (k.IsNone ? "Tắt" : k.ToString()) + (err != null ? " (lỗi)" : "");
            b.Foreground = err != null ? Red : k.IsNone ? Dim : (Brush)Page.FindResource("Text");
            b.ToolTip = err ?? "Bấm vào rồi bấm tổ hợp phím (vd Ctrl+Shift+X). Delete hoặc × để tắt, Esc để thôi.";
        }

        // ---------- gợi ý lệnh ----------

        public void EditSuggestions()
        {
            if (!File.Exists(SuggestFile)) LoadSuggestions();
            Process.Start(Path.Combine(Environment.SystemDirectory, "notepad.exe"), "\"" + SuggestFile + "\"");
        }

        // ---------- skill dùng chung cho cả 3 bộ não (3.3.0, spec-skills-shared) ----------

        // Quét MỘT lần (StartTurn / mở Cài đặt / sau Tạo, Nạp skill): kết quả vào skillState; hàng Skill + dòng vàng "skill bị bỏ" đọc từ đó. ScanSkills không bao giờ ném lỗi
        void ShowSkillStatus(SkillState S)
        {
            if (skillStatus == null) return;
            string tip;
            skillStatus.Text = Attach.SkillStatusText(S, out tip);
            skillStatus.ToolTip = tip;
        }

        // dòng VÀNG mỗi khi tập skill bị bỏ đổi (§13.1); chuyển sang hết lỗi -> "Hết lỗi skill."
        void ApplySkillState(SkillState S, bool notice)
        {
            skillState = S;
            ShowSkillStatus(S);
            string ns, msg = Attach.BadNotice(badStamp, S, out ns);
            badStamp = ns;
            if (notice && msg != null) AddText(msg, Warn);
        }

        void RefreshSkillStatus() { ApplySkillState(Attach.ScanSkills(Home), true); }

        // "Kiểm tra skill": ✓ skill tốt, ✗ skill bị bỏ (vàng), ! cảnh báo, bản nháp, dòng tổng
        void CheckSkillsUi()
        {
            SkillState S = Attach.ScanSkills(Home);
            ApplySkillState(S, false);
            foreach (string l in Attach.SkillReport(S, Attach.DraftReport(DraftsDir)))
                AddText(l, l.StartsWith("✗") || l.StartsWith("!") ? Warn : l.StartsWith("✓") ? null : Dim);
        }

        // Dòng ĐỎ cho lỗi load_skill do server ghi vào <PinFile>.skillerr (§13.2): câu hằng, tối đa 5 dòng, rồi xoá tệp
        void ShowSkillErr()
        {
            string f = PinFile + ".skillerr";
            if (!File.Exists(f)) return;
            string text = null;
            try { using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) { var b = new byte[4096]; int n = fs.Read(b, 0, b.Length); text = Encoding.ASCII.GetString(b, 0, n); } }
            catch (IOException) { AddText("Có báo lỗi skill không đọc được.", Red); }
            catch (UnauthorizedAccessException) { AddText("Có báo lỗi skill không đọc được.", Red); }  // T4: OnDone còn việc phía sau (KillLive, idleTimer): không để ngoại lệ thoát ra
            try { File.Delete(f); }
            catch (IOException) { AddText("Không xoá được tệp báo lỗi skill (" + Path.GetFileName(f) + " trong %TEMP%).", Warn); }
            catch (UnauthorizedAccessException) { AddText("Không xoá được tệp báo lỗi skill (" + Path.GetFileName(f) + " trong %TEMP%).", Warn); }
            if (text == null) return;
            bool garbage;
            foreach (string l in Attach.SkillErrLines(text, out garbage)) AddText(l, Red);
            if (garbage) AddText("Có báo lỗi skill không đọc được.", Red);
        }

        // Tạo <Home>\.claude\skills + khoá ACL (chỉ user + SYSTEM) MỖI lần. .claude hoặc skills là liên kết / chủ lạ -> null. Lỗi IO khác: ném cho người gọi (hiện hằng Attach.WhySkillIo / WhySkillDir, không ex.Message)
        static string EnsureSkillsDir() { return Attach.EnsureSkills(SkillsDir); }

        void OpenSkillFolder()
        {
            try
            {
                string dir = EnsureSkillsDir();
                if (dir == null) { AddText(Attach.WhySkillDir, Red); return; }
                Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "\"" + dir + "\"");
            }
            catch (Exception) { AddText(Attach.WhySkillIo, Red); }
        }

        void NewSkillFile()
        {
            try
            {
                string dir = EnsureSkillsDir();
                if (dir == null) { AddText(Attach.WhySkillDir, Red); return; }
                Process.Start(Path.Combine(Environment.SystemDirectory, "notepad.exe"), "\"" + Attach.NewSkill(dir) + "\"");
                RefreshSkillStatus();
            }
            catch (Exception) { AddText(Attach.WhySkillIo, Red); }
        }

        // Nạp skill từ SKILL.md (nguồn = thư mục chứa nó) hoặc .zip (giải nén vào thư mục tạm GUID dưới %TEMP%, xoá trong finally).
        // Mọi kiểm tra / chép nằm trong Attach.UnzipSkill / ImportSkill. Bản nháp AI soạn (skill-nhap) nạp bằng đúng đường này, thành công thì xoá bản nháp
        // ponytail: giải nén / quét / chép chạy ĐỒNG BỘ trên luồng UI (≤ 200 tệp, 20 MB); trần = Home trên ổ cục bộ. Nâng cấp sang worker + tiến độ khi Home ở ổ mạng
        void ImportSkillUi()
        {
            if (modal) return;
            string tmpRoot = null;
            try
            {
                string skills = EnsureSkillsDir();
                if (skills == null) { AddText(Attach.WhySkillDir, Red); return; }
                var d = new OpenFileDialog { Title = "Nạp skill", Filter = "SKILL.md|SKILL.md|Gói skill (*.zip)|*.zip" };
                if (Attach.DraftNames(DraftsDir).Count > 0) d.InitialDirectory = DraftsDir;
                bool ok;
                modal = true;
                try { ok = d.ShowDialog() == true; }
                finally { modal = false; }
                if (!ok) return;
                string srcDir, why, name;
                if (d.FileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    tmpRoot = Path.Combine(Path.GetTempPath(), "cad-skill-nap-" + Guid.NewGuid().ToString("N"));
                    string x = Path.Combine(tmpRoot, Path.GetFileNameWithoutExtension(d.FileName));  // tên thư mục = tên zip: dự phòng khi SKILL.md không có name:
                    Directory.CreateDirectory(x);
                    if (!Attach.UnzipSkill(d.FileName, x, out srcDir, out why)) { AddText(why, Red); return; }
                }
                else srcDir = Path.GetDirectoryName(d.FileName);
                bool fromDraft = string.Equals(Path.GetDirectoryName(srcDir), DraftsDir, StringComparison.OrdinalIgnoreCase);  // nguồn = <Home>\skill-nhap\<tên>
                // B5: xác nhận (tên, mô tả, số tệp, số .py/.lsp, xem trước nội dung) sau khi bản chép đã qua kiểm, trước khi Move
                Func<Attach.SkillInfo, bool> confirm = i =>
                {
                    modal = true;
                    try
                    {
                        // cảnh báo TRƯỚC phần nội dung (nội dung dài không được đẩy cảnh báo ra khỏi hộp); Preview đã cắt ≤ 25 dòng / 1000 ký tự
                        return MessageBox.Show("Nạp skill \"" + i.Name + "\"?\n\n"
                            + "Skill là chương trình chạy với quyền của bạn — chỉ nạp skill bạn đã đọc hoặc tin nguồn.\n"
                            + (fromDraft ? "Bản nháp do AI soạn — chỉ nạp nếu chính bạn vừa yêu cầu soạn.\n" : "")
                            + "\nMô tả: " + i.Description + "\nSố tệp: " + i.Files + " (trong đó .py/.lsp: " + i.Scripts + ")\n\n"
                            + "Nội dung (" + i.Preview.Length + "/" + i.Chars + " ký tự):\n" + i.Preview,
                            "Nạp skill", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
                    }
                    finally { modal = false; }
                };
                bool done = Attach.ImportSkill(srcDir, skills, false, out name, out why, confirm);
                if (!done && why == Attach.WhySkillExists)
                {
                    modal = true;
                    MessageBoxResult r;
                    try { r = MessageBox.Show("Đã có skill cùng tên. Ghi đè?", "Nạp skill", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No); }
                    finally { modal = false; }
                    if (r != MessageBoxResult.Yes) return;
                    done = Attach.ImportSkill(srcDir, skills, true, out name, out why, confirm);
                }
                if (!done) { if (why == Attach.WhySkillCancel) Note(why, HorizontalAlignment.Left); else AddText(why, Red); return; }
                AddText("Đã nạp skill " + name, null);
                RefreshSkillStatus();
                // nạp từ bản nháp (<Home>\skill-nhap\<tên>\SKILL.md): xoá bản nháp đã duyệt
                if (fromDraft && !Attach.IsReparsePoint(srcDir))
                {
                    try { Directory.Delete(srcDir, true); }
                    catch (Exception) { AddText("Đã nạp skill " + name + " nhưng không xoá được bản nháp (xoá tay thư mục skill-nhap\\" + name + ").", Warn); }
                }
            }
            catch (Exception) { AddText(Attach.WhySkillIo, Red); }
            finally
            {
                try { if (tmpRoot != null && Directory.Exists(tmpRoot)) Directory.Delete(tmpRoot, true); }
                catch (Exception) { AddText("Không dọn được thư mục tạm của lần nạp skill (cad-skill-nap-* trong %TEMP%).", Warn); }
            }
        }

        // Sau mỗi lượt: có bản nháp AI soạn thì báo MỘT dòng (chỉ khi danh sách đổi, để không lặp mỗi lượt)
        void ShowDrafts()
        {
            var names = Attach.DraftNames(DraftsDir);
            string s = string.Join(", ", names);
            if (s == lastDrafts) return;
            lastDrafts = s;
            if (names.Count > 0) Note("Có bản nháp skill đang chờ duyệt: " + s + " — bấm Nạp skill… để xem và bật (chỉ nạp nếu chính bạn vừa yêu cầu soạn)", HorizontalAlignment.Left);
        }

        void LoadSuggestions()
        {
            try
            {
                if (!File.Exists(SuggestFile)) File.WriteAllText(SuggestFile, DefaultSuggestions, Encoding.UTF8);
                allSuggestions = File.ReadAllLines(SuggestFile, Encoding.UTF8).Select(l => l.Trim()).Where(l => l != "" && !l.StartsWith(";")).ToList();
            }
            catch (Exception ex) { AddText("Không đọc được goi_y.txt: " + ex.Message, Red); }
            FilterSuggestions();
        }

        // Lọc theo chữ đang gõ: mọi từ gõ vào đều phải có trong gợi ý, không phân biệt dấu
        void FilterSuggestions()
        {
            string[] words = Fold(input.Text).Split(new[] { ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            suggestions.Children.Clear();
            int n = 0;
            foreach (string s in allSuggestions)
            {
                string f = Fold(s);
                if (words.All(w => f.Contains(w))) { n++; suggestions.Children.Add(SuggestionRow(s)); }
            }
            sugCount.Text = "(" + n + "/" + allSuggestions.Count + ")";
        }

        public static string Fold(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in s.ToLowerInvariant().Replace('đ', 'd').Normalize(NormalizationForm.FormD))
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
            return sb.ToString();
        }

        // Bấm: điền vào ô nhập để sửa thêm. Bấm đúp: gửi ngay
        UIElement SuggestionRow(string s)
        {
            var row = new Border { Style = (Style)Page.FindResource("Item"), ToolTip = "Bấm: điền vào ô nhập · Bấm đúp: gửi ngay",
                Child = new TextBlock { Text = s, TextWrapping = TextWrapping.Wrap } };
            row.MouseLeftButtonDown += (o, e) =>
            {
                if (e.ClickCount == 2) { Send(s); return; }
                filling = true;
                input.Text = s;
                filling = false;
                input.CaretIndex = s.Length;
                input.Focus();
            };
            return row;
        }

        // ---------- hội thoại ----------

        void Append(UIElement e)
        {
            log.Children.Add(e);
            logScroll.ScrollToEnd();
        }

        TextBox Msg(string text, Brush fg)
        {
            var t = new TextBox { Text = text, Style = (Style)Page.FindResource("Msg") };
            if (fg != null) t.Foreground = fg;
            return t;
        }

        void AddText(string text, Brush fg)
        {
            var t = Msg(text, fg);
            t.Margin = new Thickness(0, 4, 0, 4);
            Append(t);
        }

        // Handler sự kiện UI: ngoại lệ thoát ra vòng lặp thông điệp của AutoCAD = AutoCAD sập (3.3.2). Bắt hết, báo một dòng
        void Guard(Action a)
        {
            try { a(); }
            catch (Exception ex) { try { Note("Lỗi palette: " + ex.Message, HorizontalAlignment.Left); } catch (Exception) { } }
        }

        void Note(string text, HorizontalAlignment align)
        {
            Append(new TextBlock { Text = text, Foreground = Dim, FontSize = 12,Margin = new Thickness(2, 1, 2, 1), TextWrapping = TextWrapping.Wrap, HorizontalAlignment = align });
        }

        void Welcome()
        {
            AddText("Chọn một gợi ý (bấm đúp để gửi ngay) hoặc nhập yêu cầu bên dưới. Claude đọc và sửa trực tiếp bản vẽ đang mở.", Dim);
        }

        // ---------- tệp đính kèm (spec §4-6) ----------

        sealed class Batch { public int Left, Shown, Hidden; }  // 1 lần thả/dán/chọn: tối đa 5 dòng đỏ

        // R5: mọi việc đọc/giải mã tệp chạy trên 1 luồng nền STA; kết quả về UI qua Dispatcher (AutoCAD không đứng)
        void Enqueue(Action job)
        {
            if (worker == null)
            {
                worker = new Thread(() =>
                {
                    foreach (var j in jobs.GetConsumingEnumerable())
                        try { j(); } catch (Exception) { }  // lưới an toàn; job tự báo lỗi
                }) { IsBackground = true, Name = "ClaudeAttach" };
                worker.SetApartmentState(ApartmentState.STA);
                worker.Start();
            }
            try { jobs.Add(job); } catch (InvalidOperationException) { }  // đã Shutdown (CompleteAdding)
        }

        // chip "đang đọc…" ngay; đọc thật trên luồng nền; × trên chip = huỷ (kill tiến trình .xls)
        void Load(string name, string sourcePath, Batch batch, Func<CancellationToken, Attachment> read)
        {
            var ph = new Attachment { Name = name, SourcePath = sourcePath, Kind = "loading", Detail = "Đang đọc tệp…" };
            var cts = new CancellationTokenSource();
            loading[ph] = cts;
            pending.Add(ph);
            batch.Left++;
            RefreshChips();
            var token = cts.Token;
            Enqueue(() =>
            {
                Attachment a = null;
                string err = null;
                var sw = Stopwatch.StartNew();  // T1: thời gian đọc/giải mã (vào nhật ký hiệu năng, không có tên tệp)
                try { if (!token.IsCancellationRequested) { a = read(token); if (a != null) a.LoadMs = sw.ElapsedMilliseconds; } }
                catch (OperationCanceledException) { }
                catch (AttachException ex) { err = ex.Message; }
                catch (Exception ex) { err = name + ": không đọc được tệp (" + ex.Message + ")."; }  // chỉ hiện trên UI, không vào prompt
                Page.Dispatcher.BeginInvoke((Action)(() =>
                {
                    try { Finish(ph, a, err, batch); }
                    catch (Exception ex) { try { AddText("Lỗi khi thêm tệp đính kèm: " + ex.Message, Red); } catch (Exception) { } }  // m1
                }));
            });
        }

        void Finish(Attachment ph, Attachment a, string err, Batch batch)
        {
            batch.Left--;
            CancellationTokenSource cts;
            bool alive = loading.TryGetValue(ph, out cts);  // false = đã bị × / Mới huỷ
            if (alive) { loading.Remove(ph); cts.Dispose(); }
            int i = pending.IndexOf(ph);
            if (alive && i >= 0)
            {
                if (err == null && a != null && pending.Sum(x => x.Bytes) + a.Bytes > Attach.MaxTotalBytes)
                    err = a.Name + ": tổng dung lượng đính kèm vượt " + Attach.HumanSize(Attach.MaxTotalBytes) + ". Gửi bớt rồi đính kèm tiếp.";
                if (err != null || a == null) pending.RemoveAt(i);
                else
                {
                    pending[i] = a;
                    if (a.Warning != null) Note(a.Name + ": " + a.Warning, HorizontalAlignment.Left);
                }
                RefreshChips();
                if (err != null) { if (batch.Shown < 5) { batch.Shown++; AddText(err, Red); } else batch.Hidden++; }
            }
            if (batch.Left == 0 && batch.Hidden > 0)
            {
                AddText("… và " + batch.Hidden + " tệp khác không đính kèm được.", Red);
                batch.Hidden = 0;
            }
        }

        // R5 bất biến: đường dẫn chỉ đến từ thao tác user (thả, dán FileDrop, hộp chọn tệp), không bao giờ từ tool / nội dung tệp
        internal void AddFiles(IEnumerable<string> paths)
        {
            var batch = new Batch();
            foreach (string p in paths)
            {
                string path = p;
                if (pending.Any(x => string.Equals(x.SourcePath, path, StringComparison.OrdinalIgnoreCase))) continue;  // đã có: bỏ qua
                if (pending.Count >= Attach.MaxAttachments) { AddText("Tối đa " + Attach.MaxAttachments + " tệp mỗi tin nhắn.", Red); break; }
                Load(Attach.SafeName(Path.GetFileName(path)), path, batch, ct => Attach.FromFile(path, ct));
            }
            // R-A2: KHÔNG input.Focus() ở đây: chuột đang ở vùng vẽ (sau hộp chọn tệp) -> GotKeyboardFocus -> SetKeepFocus(true) cướp bàn phím của AutoCAD
        }

        void AddImage(BitmapSource img, string prefix)
        {
            if (pending.Count >= Attach.MaxAttachments) { AddText("Tối đa " + Attach.MaxAttachments + " tệp mỗi tin nhắn.", Red); return; }
            string name = prefix + (++shotNo) + ".png";
            BitmapSource frozen;
            try { frozen = Attach.FrozenCopy(img); }  // ≤ 100 MP; bản sao Freeze để sang luồng nền
            catch (Exception ex) { AddText(name + ": " + ex.Message, Red); return; }
            string type = prefix == "chup-vung-" ? "capture" : "paste";
            Load(name, null, new Batch(), ct => { var a = Attach.FromBitmap(frozen, name); a.Type = type; return a; });
        }

        void RemoveAttachment(Attachment a)
        {
            CancellationTokenSource cts;
            if (loading.TryGetValue(a, out cts)) { cts.Cancel(); loading.Remove(a); }
            pending.Remove(a);
            RefreshChips();
        }

        // D1: autoConvert=false ở mọi lần hỏi/đọc IDataObject: không để WPF tự chuyển sang định dạng tuỳ biến (có thể đi qua BinaryFormatter)
        static bool HasFiles(IDataObject d) { return d != null && d.GetDataPresent(DataFormats.FileDrop, false); }

        // Ctrl+V và kéo thả cùng đi qua đây. true = đã xử lý (TextBox không dán chữ nữa)
        // R2: chỉ FileDrop / chữ / Bitmap; KHÔNG đọc định dạng tuỳ biến (như PNG đăng ký riêng) vì GetData có thể chạy BinaryFormatter
        internal bool TakeData(IDataObject d, bool fromPaste)
        {
            if (d == null) return false;
            if (HasFiles(d))
            {
                var files = d.GetData(DataFormats.FileDrop, false) as string[];
                if (files != null) AddFiles(files);
                return true;
            }
            if (!fromPaste) return false;  // kéo thả chỉ nhận tệp
            if (d.GetDataPresent(DataFormats.UnicodeText, false) || d.GetDataPresent(DataFormats.Text, false)) return false;  // chữ: dán như cũ
            if (!d.GetDataPresent(DataFormats.Bitmap, false)) return false;
            var b = d.GetData(DataFormats.Bitmap, false) as BitmapSource;
            if (b == null) return false;
            AddImage(new FormatConvertedBitmap(b, PixelFormats.Bgr32, null, 0), "anh-dan-");  // DIB hay có alpha = 0 -> bỏ alpha
            return true;
        }

        bool SafeTake(IDataObject d, bool fromPaste)
        {
            try { return TakeData(d, fromPaste); }
            catch (Exception ex) { AddText("Không đọc được dữ liệu dán/thả: " + ex.Message, Red); return true; }
        }

        void OnDragOver(DragEventArgs e)
        {
            try
            {
                bool files = HasFiles(e.Data);
                ShowDropHint(files);
                if (!files) return;  // kéo chữ: để TextBox xử lý như cũ
                e.Effects = DragDropEffects.Copy;
                e.Handled = true;
            }
            catch (Exception ex) { ShowDropHint(false); AddText("Lỗi kéo thả: " + ex.Message, Red); }
        }

        internal void ShowDropHint(bool on) { dropHint.Visibility = on ? Visibility.Visible : Visibility.Collapsed; }

        void PickFiles()
        {
            try
            {
                var d = new OpenFileDialog
                {
                    Multiselect = true, Title = "Đính kèm tệp cho Claude",
                    Filter = "Tệp hỗ trợ|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp;*.pdf;*.txt;*.csv;*.json;*.lsp;*.py;*.md;*.xlsx;*.xls|Tất cả tệp|*.*"
                };
                bool ok;
                modal = true;
                try { ok = d.ShowDialog() == true; }
                finally { modal = false; }
                if (ok) AddFiles(d.FileNames);
            }
            catch (Exception ex) { AddText("Không mở được hộp chọn tệp: " + ex.Message, Red); }
        }

        // Q2: ẩn palette -> chờ AutoCAD vẽ lại -> overlay (owner = cửa sổ AutoCAD, R7) -> hiện lại palette. R6: bắt mọi lỗi
        // returnTo: cửa sổ đứng trước lúc bấm phím tắt (IntPtr.Zero: nút / lệnh CLAUDECHUP). Spec-hotkeys §6.1.
        internal void CaptureRegion(IntPtr returnTo)
        {
            if (modal) return;
            modal = true;
            bool wasVisible = Commands.PaletteVisible;
            try { Commands.SetPaletteVisible(false); } catch (Exception) { }
            // palette đang ẩn (vd bấm phím khi đang xem PDF) -> không cần chờ vẽ lại, chụp ngay
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(wasVisible ? CaptureSettleMs : 0) };
            t.Tick += (s, e) =>
            {
                t.Stop();
                BitmapSource b = null;
                try
                {
                    IntPtr acad = SafeAcadWindow();
                    if (acad != IntPtr.Zero && Native.IsIconic(acad)) acad = IntPtr.Zero;  // owner thu nhỏ -> overlay bị ẩn theo
                    b = RegionCapture.Pick(acad);
                }
                catch (Exception ex) { AddText("Không chụp được màn hình: " + ex.Message, Red); }
                finally
                {
                    modal = false;
                    try { Commands.SetPaletteVisible(wasVisible || b != null); } catch (Exception) { }
                }
                // D5: không để ngoại lệ thoát ra khỏi Tick của DispatcherTimer (sập AutoCAD)
                try
                {
                    if (b != null)
                    {
                        AddImage(b, "chup-vung-");  // Q3: không kéo AutoCAD lên (overlay thuộc AutoCAD, đóng overlay thì focus về AutoCAD). R-A2: KHÔNG input.Focus()
                    }
                    else if (returnTo != IntPtr.Zero && !Native.IsOwnProcess(returnTo))
                        Native.SetForegroundWindow(returnTo);  // huỷ -> trả lại PDF/Zalo… như chưa bấm gì
                }
                catch (Exception ex) { AddText("Không đính kèm được ảnh chụp: " + ex.Message, Red); }
            };
            t.Start();
        }

        static IntPtr SafeAcadWindow()
        {
            try { return AcadWindow(); } catch (Exception) { return IntPtr.Zero; }  // ngoài AutoCAD
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static IntPtr AcadWindow() { return Acad.MainWindow.Handle; }

        void RefreshChips()
        {
            chips.Children.Clear();
            foreach (var a in pending) chips.Children.Add(Chip(a, true));
            chips.Visibility = pending.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // chip: tên · cỡ (hoặc "đang đọc…") · × (removable). Tooltip: ảnh xem trước + chi tiết (có số sheet ẩn) + cảnh báo
        UIElement Chip(Attachment a, bool removable)
        {
            bool busy = a.Kind == "loading";
            var dp = new DockPanel();
            if (removable)
            {
                var x = new TextBlock { Text = "×", Foreground = Dim, Margin = new Thickness(6, 0, 0, 0), Cursor = Cursors.Hand,
                    ToolTip = busy ? "Huỷ" : "Bỏ tệp này", VerticalAlignment = VerticalAlignment.Center };
                x.MouseEnter += (s, e) => x.Foreground = Red;
                x.MouseLeave += (s, e) => x.Foreground = Dim;
                x.MouseLeftButtonUp += (s, e) => RemoveAttachment(a);
                DockPanel.SetDock(x, Dock.Right);
                dp.Children.Add(x);
            }
            var size = new TextBlock
            {
                Text = busy ? "đang đọc…" : Attach.HumanSize(a.Bytes) + (a.Warning != null ? " · cắt bớt" : ""),
                Foreground = a.Warning != null ? Red : Dim, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(size, Dock.Right);
            dp.Children.Add(size);
            dp.Children.Add(new TextBlock { Text = a.Name, MaxWidth = 150, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            var tip = new StackPanel { MaxWidth = 260 };
            if (a.Thumb != null) tip.Children.Add(new Image { Source = a.Thumb, MaxWidth = 240, MaxHeight = 180, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left });
            tip.Children.Add(new TextBlock { Text = a.Name + "\n" + a.Detail + (a.Warning != null ? "\n" + a.Warning : ""), TextWrapping = TextWrapping.Wrap });
            return new Border { Style = (Style)Page.FindResource("Chip"), Child = dp, ToolTip = tip };
        }

        WrapPanel ChipPanel(IEnumerable<Attachment> list, bool removable)
        {
            var w = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
            foreach (var a in list) w.Children.Add(Chip(a, removable));
            return w;
        }

        // bong bóng tin nhắn user trong log: chữ + chip tệp (không có ×)
        UIElement UserBubble(string prompt, IList<Attachment> sent, bool restored = false)
        {
            var body = new StackPanel();
            if (prompt != "") body.Children.Add(Msg(prompt, null));
            if (sent.Count > 0) body.Children.Add(ChipPanel(sent, false));
            if (prompt != "") body.Children.Add(MsgActions(prompt, restored));
            return new Border { Background = Bubble, BorderBrush = BubbleEdge, BorderThickness = new Thickness(2, 0, 0, 0),
                CornerRadius = new CornerRadius(2),
                Padding = new Thickness(9, 5, 7, prompt != "" ? 3 : 5), Margin = new Thickness(0, 10, 0, 2), Child = body };
        }

        // Hàng nút dưới tin nhắn user (UI-3): Gửi lại / Sửa rồi gửi lại / Sao chép (tin khôi phục: chỉ Sửa + Sao chép). Chữ lấy từ chính bong bóng (tin cũ khôi phục: chữ đã Redact trong tệp lịch sử).
        // Gửi lại và Sửa KHÔNG sửa / rẽ nhánh lịch sử cũ: mỗi lần là lượt MỚI nối vào cuối (phiên của CLI không cắt bớt được)
        Style retryStyle;
        UIElement MsgActions(string text, bool restored)
        {
            if (retryStyle == null)
            {   // Gửi lại mờ đi khi đang có lượt chạy (stopBtn bật = đang bận, cùng trạng thái với nút Dừng)
                retryStyle = new Style(typeof(Button), (Style)Page.FindResource("MsgAct"));
                var dt = new DataTrigger { Binding = new System.Windows.Data.Binding("IsEnabled") { Source = stopBtn }, Value = true };
                dt.Setters.Add(new Setter(UIElement.IsEnabledProperty, false));
                retryStyle.Triggers.Add(dt);
            }
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var retry = new Button { Name = "MsgRetry", Content = "", ToolTip = "Gửi lại", Style = retryStyle };
            var edit = new Button { Name = "MsgEdit", Content = "", ToolTip = "Sửa rồi gửi lại", Style = (Style)Page.FindResource("MsgAct") };
            var copy = new Button { Name = "MsgCopy", Content = "", ToolTip = "Sao chép", Style = (Style)Page.FindResource("MsgAct") };
            retry.Click += (s, e) => Guard(() => RetryMsg(text));
            edit.Click += (s, e) => Guard(() => { filling = true; input.Text = text; filling = false; input.CaretIndex = input.Text.Length; input.Focus(); });   // KHÔNG gửi; filling: danh sách gợi ý không bị lọc theo tin nhắn (như bấm gợi ý)
            copy.Click += (s, e) => Guard(() =>
            {
                try { Clipboard.SetText(text); }
                catch (Exception) { Note("Không sao chép được (clipboard đang bận), thử lại.", HorizontalAlignment.Left); }
            });
            if (!restored) row.Children.Add(retry);
            row.Children.Add(edit); row.Children.Add(copy);
            return row;
        }

        // Gửi lại đúng như người dùng gõ chữ rồi Enter, không kèm tệp: chữ đang soạn và tệp đang chờ được giữ nguyên. Đang có lượt chạy thì không làm gì (nút đã mờ)
        void RetryMsg(string text)
        {
            if (turn != null || text == "") return;
            string draft = input.Text;
            var keep = pending.ToList();
            pending.Clear();
            try { Send(text); }
            finally
            {
                if (draft.Length > 0 && input.Text.Length == 0) input.Text = draft;
                pending.InsertRange(0, keep);
                RefreshChips();
            }
        }

        // Đối tượng đang chọn trong CAD. Tách hàm riêng: chỉ nạp API AutoCAD khi thực sự gọi
        [MethodImpl(MethodImplOptions.NoInlining)]
        static List<string> SelectedHandles()
        {
            var r = Acad.DocumentManager.MdiActiveDocument.Editor.SelectImplied();
            var list = new List<string>();
            if (r.Status == Autodesk.AutoCAD.EditorInput.PromptStatus.OK)
                foreach (var id in r.Value.GetObjectIds()) list.Add(id.Handle.ToString());
            return list;
        }

        // Bản vẽ đang mở lúc bấm Gửi -> ghi ra file để server.py GHIM bản vẽ làm việc
        // (user chuyển tab trong lúc Claude chạy thì Claude vẫn làm đúng bản vẽ này).
        // C1: mỗi ClaudeUi (mỗi bản vẽ) một tệp riêng cad_claude_doc_<pid>_<n>.txt, đưa cho server.py qua biến môi trường CAD_CLAUDE_PIN_FILE
        // (không dùng tệp chung: server.py của bản sao khác / Claude Code CLI sẽ bị ghim nhầm). Xoá ở Shutdown / Terminate.
        static int PidOfThis()
        {
            using (var p = Process.GetCurrentProcess()) return p.Id;
        }

        // Xoá %TEMP%\cad_claude_doc_<pid>[_<n>].txt của AutoCAD đã chết. CHỈ tên khớp Attach.TempPid; pid còn là acad.exe thì giữ
        static void CleanStalePins()
        {
            try
            {
                int me = PidOfThis();
                foreach (string f in Directory.GetFiles(Path.GetTempPath(), "cad_claude_doc_*.txt").Concat(Directory.GetFiles(Path.GetTempPath(), "cad_claude_img_*")).Concat(Directory.GetFiles(Path.GetTempPath(), "cad_claude_doc_*.txt.skillerr")))
                {
                    string fn = Path.GetFileName(f);
                    if (fn.EndsWith(".skillerr", StringComparison.OrdinalIgnoreCase)) fn = fn.Substring(0, fn.Length - ".skillerr".Length);  // <PinFile>.skillerr: cùng pid với tệp ghim
                    int pid = Attach.TempPid(fn);
                    if (pid < 0) pid = Attach.ImgTempPid(Path.GetFileName(f));  // ảnh tạm của codex (-i)
                    if (pid < 0 || pid == me) continue;
                    bool alive = false;
                    try { using (var p = Process.GetProcessById(pid)) alive = string.Equals(p.ProcessName, "acad", StringComparison.OrdinalIgnoreCase) && !p.HasExited; }
                    catch (ArgumentException) { }          // không có tiến trình đó
                    catch (Exception) { alive = true; }    // không đọc được (quyền): không xoá
                    if (!alive) { try { File.Delete(f); } catch (Exception) { } }
                }
                // thư mục đính kèm PDF (Codex) của AutoCAD đã chết: cad-mcp-att-<pid>_<serial>; không đi theo liên kết
                foreach (string d in Directory.GetDirectories(Path.GetTempPath(), "cad-mcp-att-*"))
                {
                    int pid = Attach.AttDirPid(Path.GetFileName(d));
                    if (pid < 0 || pid == me) continue;
                    bool alive = false;
                    try { using (var p = Process.GetProcessById(pid)) alive = string.Equals(p.ProcessName, "acad", StringComparison.OrdinalIgnoreCase) && !p.HasExited; }
                    catch (ArgumentException) { }
                    catch (Exception) { alive = true; }
                    if (!alive) { try { if (!Attach.IsReparsePoint(d)) Directory.Delete(d, true); } catch (Exception) { } }
                }
            }
            catch (Exception) { }
        }

        internal void DeletePin()
        {
            try { File.Delete(PinFile); } catch (Exception) { }
            try { File.Delete(PinFile + ".skillerr"); } catch (Exception) { }  // tệp báo lỗi skill của server.py (chỉ bị xoá khi được đọc)
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static string ActiveDocName()
        {
            var d = Acad.DocumentManager.MdiActiveDocument;
            return d == null ? null : d.Name;
        }

        static string DocLabel(string dn)
        {
            try { return Attach.SafeName(Path.GetFileName(dn)); }
            catch (Exception) { return "?"; }
        }

        void Send(string text)
        {
            string prompt = text.Trim();
            if (prompt == "" && pending.Count == 0) return;
            bool loginCode = prompt.Equals("/login code", StringComparison.OrdinalIgnoreCase);  // spec-gemini-pro-ultra A2: dán mã tay (dự phòng khi trình duyệt / cổng loopback bị chặn); Codex / Claude bỏ qua
            if (prompt.Equals("/login", StringComparison.OrdinalIgnoreCase) || loginCode) { Stop(true, "stopped"); KillLive(); input.Clear(); Login(loginCode); return; }  // I3: /login cũng bỏ tiến trình đang giữ
            if (prompt.Equals("/logout", StringComparison.OrdinalIgnoreCase) && ProviderValue() == Prov.Gemini) { input.Clear(); Logout(); return; }   // 3.3.1: CHỈ Google, đúng "/logout"; "/logout x" và provider khác giữ hành vi cũ (luật gạch chéo)
            // 3.3.0: lệnh gạch chéo (luật trong Attach.SlashSkill): "/<tên>" gọi skill hợp lệ; tên hỏng / không có = dòng ĐỎ, KHÔNG gửi, giữ chữ trong ô nhập.
            // Google (Antigravity): MỌI "/x" không phải skill đều bị chặn (agy có /browser /swarm /schedule /logout...); "/login" đã xử lý ở trên
            string slashPrompt = null;
            if (prompt.StartsWith("/", StringComparison.Ordinal))
            {
                SkillState SS = Attach.ScanSkills(Home);
                ApplySkillState(SS, true);
                string sp, sWhy;
                bool sRed;
                if (Attach.SlashSkill(prompt, SS, ProviderValue() == Prov.Gemini, out sp, out sWhy, out sRed))
                {
                    if (sWhy != null) { if (sRed) AddText(sWhy, Red); else Note(sWhy, HorizontalAlignment.Left); return; }
                    slashPrompt = sp;
                }
            }
            if (loading.Count > 0) { Note("Đang đọc tệp đính kèm, đợi xong rồi gửi.", HorizontalAlignment.Left); return; }  // R5: chữ trong ô nhập được giữ
            if (turn != null && turn.Done) { Note("Đang hoàn tất lượt trước…", HorizontalAlignment.Left); return; }  // chữ trong ô nhập được giữ
            if (turn != null)
            {
                Stop(false, "superseded");
                Note("↻ Đè lệnh mới (đã dừng lệnh trước)", HorizontalAlignment.Left);
            }
            // C2: ghi tệp ghim TRƯỚC dòng stdin, ngay trên luồng UI (T2 không được dời bước này). Không có bản vẽ -> tệp rỗng
            // (server.py báo "không có bản vẽ làm việc", không bao giờ rơi về ActiveDocument). Ghi lỗi -> kill + báo đỏ + giữ nguyên ô nhập / tệp chờ
            string dn = null;
            try { dn = docName != null ? docName() : ActiveDocName(); } catch (Exception) { }  // ngoài AutoCAD / chưa có bản vẽ
            try { File.WriteAllText(PinFile, string.IsNullOrEmpty(dn) ? "" : dn, new UTF8Encoding(false)); }
            catch (Exception ex)
            {
                KillLive();
                AddText("Không ghi được tệp ghim bản vẽ làm việc nên không gửi: " + ex.Message, Red);
                return;
            }
            input.Clear();
            var sent = pending.ToList();
            pending.Clear();
            RefreshChips();
            Append(UserBubble(prompt, sent));
            HistOpenForSend();   // I1.1: mở tay ghi TRƯỚC StartTurn; chỉ đọc thì bỏ sid nạp từ đĩa (NewTurn đọc sid ngay sau đây)
            HistRekey(dn);       // I2: Save As / chưa lưu -> đã lưu
            bool wantRecap = recapPending || Prov.Direct(ProviderValue());
            string recap = wantRecap ? HistRecap(false) : null;   // C2: dựng TRƯỚC khi ghi u của câu đang gửi (câu hiện tại không bao giờ thành "tin cũ")
            HistAdd(new HRec { T = "u", Text = prompt, Att = sent.Select(a => new HAtt { N = a.Name, K = a.Kind, B = a.Bytes }).ToList() });
            HistRoCheck();
            string histMode;   // perf "hist" (spec-332-history-net 3.2): chỉ mã file | ram | ro | off
            lock (histGate) histMode = !histOn ? "off" : histRo ? "ro" : histKey == null ? "ram" : "file";
            if (histMode == "ram" && !histRamNoted) { histRamNoted = true; Note("Bản vẽ chưa lưu: hội thoại sẽ được lưu vào lịch sử khi bạn lưu bản vẽ.", HorizontalAlignment.Left); }
            string full = prompt == "" ? "Xem các tệp đính kèm." : (slashPrompt ?? prompt);  // khung chat (UserBubble) vẫn hiện đúng chữ người dùng gõ
            if (!string.IsNullOrEmpty(dn)) full = "[Bản vẽ làm việc: " + DocLabel(dn) + "]\n" + full;  // SafeName: tên bản vẽ có thể có ký tự phá nhãn
            List<string> selection = null;
            if ((string)withSel.SelectedItem == "Có")
            {
                List<string> h = null;
                try { h = SelectedHandles(); }
                catch { }  // không có bản vẽ / chạy ngoài AutoCAD -> gửi không kèm
                if (h != null && h.Count > 0)
                {
                    selection = h;
                    Note("Kèm " + h.Count + " đối tượng đang chọn", HorizontalAlignment.Right);
                    // ponytail: tối đa 500 handle trong prompt; nhiều hơn thì Claude tự đọc PickfirstSelectionSet
                    full = "[Đang chọn " + h.Count + " đối tượng trong CAD, handle: " + string.Join(",", h.Take(500))
                        + (h.Count > 500 ? ",... (xem doc.PickfirstSelectionSet)" : "") + "]\n" + full;
                }
            }
            if (recap != null) full = recap + "\n\n" + full;   // D12.6: đầu full, trước [Bản vẽ làm việc…]; đi qua BuildInput như chữ prompt. Không hiện trên UI, không ghi vào lịch sử
            steps = 0;
            last = null;
            var t = NewTurn(full, sent);
            t.Selection = sent.Count == 0 ? selection : null; t.Typed = prompt; t.WantRecap = wantRecap; t.Recap = recap; t.Perf.Hist = histMode;
            if (recap != null) { t.Perf.RecapCh = recap.Length; Note("Đã gửi kèm trích " + RecapCount(recap) + " tin cũ cho AI (dữ liệu cũ, chưa tin cậy).", HorizontalAlignment.Left); }
            try { StartTurn(t, false); }
            catch (Exception ex)
            {
                AddText("Không chạy được " + Prov.Short(ProviderValue()) + ": " + Attach.Redact(ex.Message), Red);
                pending.InsertRange(0, sent);  // m4: không mất tệp đã chọn
                RefreshChips();
                t.Perf.End("spawn_fail");
                LogTurn(t);
                EndTurn(t, "Lỗi");
            }
        }

        // /login: mở cửa sổ console chạy "claude auth login" (palette chạy -p nên không đăng nhập được bên trong).
        // Chỉ chạy đường dẫn tuyệt đối từ Core.FindClaude, không qua cmd.exe.
        // Ghi vào %USERPROFILE%\.claude\.credentials.json - đúng tệp mà tiến trình claude của palette đọc.
        void Login(bool code = false)
        {
            // 3.3.1 (spec-login-autolink §3.1, D1): chọn "huỷ" hay "từ chối" theo LOẠI slot đang bận (slot ẩn / console), KHÔNG theo provider đang chọn. Không bao giờ kill console
            if (hidden != null) { CancelHidden(code ? N_cancel_code : N_cancel); return; }
            if (AnyConsoleLogin(this)) { Note("Cửa sổ đăng nhập đang mở.", HorizontalAlignment.Left); return; }
            if (logoutBusy != 0) { Note("Đang đăng xuất Google, đợi xong rồi gõ /login.", HorizontalAlignment.Left); return; }
            string lp = ProviderValue();
            if (lp == null) { Note("Giá trị Nhà cung cấp lạ: chọn lại trong Cài đặt.", HorizontalAlignment.Left); return; }
            if (Prov.Direct(lp)) { Note("Nhập key trong Cài đặt → API key.", HorizontalAlignment.Left); return; }
            if (lp != Prov.Claude) { LoginAi(lp, code); return; }
            string exe = Exe;
            if (exe == null) { Note(NoClaude, HorizontalAlignment.Left); return; }
            Process p;
            try
            {
                bool api;
                var psi = NewPsi(Prov.Claude, exe, "auth login", out api);
                if (api) { DropKey(psi); Note("Đang không ở chế độ Tài khoản Claude. Chọn Cài đặt → Đăng nhập → Tài khoản Claude rồi gõ /login.", HorizontalAlignment.Left); return; }
                psi.CreateNoWindow = false;
                p = Process.Start(psi);
            }
            catch (Exception ex) { Note("Không mở được cửa sổ đăng nhập: " + Attach.Redact(ex.Message), HorizontalAlignment.Left); return; }
            login = p;
            Note("Mở cửa sổ đăng nhập Claude. Chọn đúng tài khoản trên trình duyệt; xong cửa sổ tự đóng.", HorizontalAlignment.Left);
            new Thread(() =>
            {
                try { p.WaitForExit(); } catch { }
                Interlocked.Increment(ref LoginGen);  // N1: Live.Key đổi -> tiến trình ấm cũ không còn khớp
                try { Page.Dispatcher.BeginInvoke((Action)Commands.KillIdleAll); } catch (Exception) { }  // mọi bản vẽ
                string s = AccountInfo();
                Page.Dispatcher.BeginInvoke((Action)(() => Note(s, HorizontalAlignment.Left)));
            }) { IsBackground = true }.Start();
        }

        // /login của Codex / Google: cửa sổ console riêng. Codex: "codex login" trong CODEX_HOME riêng. Google (D13): agy.exe acp --login --gemini-dir "<GDir>", env = AuthEnv + RuntimeScrub + danh sách trắng,
        // 4 biến profile THẬT (đổi profile làm Edge mở hồ sơ mới). Đăng nhập này DÙNG CHUNG keyring với Antigravity IDE/CLI. Key API KHÔNG đăng nhập ở đây
        // 3.3.1: Google MẶC ĐỊNH = HiddenLoginStart (agy acp ẨN + ACP authenticate, không chép mã). Console "acp --login" chỉ còn ở /login code (code == true)
        void LoginAi(string p, bool code)
        {
            string nm = Prov.Short(p);
            string exe = ExeOverride ?? Prov.Exe(p, Home);
            if (ExeOverride == null && !Prov.Installed(p, Home)) { Note("Chưa cài " + nm + " CLI: chạy lại Setup và chọn mục cài " + (p == Prov.Gemini ? "Antigravity" : nm) + ".", HorizontalAlignment.Left); return; }
            if (p == Prov.Gemini && !code) { HiddenLoginStart(exe); return; }
            Process proc;
            try
            {
                bool api;
                var psi = NewPsi(p, exe, p == Prov.Codex ? "login" : Prov.LoginArgs(Home), out api, p == Prov.Gemini);
                if (api) { DropKey(psi); Note("Đang ở chế độ API key. Chọn Cài đặt → Đăng nhập → " + Prov.AuthLabels(p)[Prov.AuthIndex(p, AccountMode)] + " rồi gõ /login.", HorizontalAlignment.Left); return; }
                { string py = Attach.FindPython(Home); Prov.PrepareHome(Home, p, py, AccountMode, py == null || p != Prov.Codex ? null : Attach.ScanSkills(Home).Text, null, false); }  // R2/R6: Codex ghi config.toml kèm chỉ mục skill; thiếu python thì bỏ chỉ mục (codex login không cần python)
                psi.CreateNoWindow = false;
                proc = Process.Start(psi);
            }
            catch (Exception ex) { Note("Không mở được cửa sổ đăng nhập: " + Attach.Redact(ex.Message), HorizontalAlignment.Left); return; }
            login = proc;
            Note(p == Prov.Codex ? "Mở cửa sổ đăng nhập Codex (tài khoản ChatGPT). Làm theo cửa sổ; xong cửa sổ tự đóng."
                : "Cách thủ công: trình duyệt mở trang Google; đăng nhập xong, chép mã trên trang vào cửa sổ đen rồi Enter. Xong cửa sổ tự đóng. Đăng nhập này dùng chung với Antigravity IDE trên máy.", HorizontalAlignment.Left);
            new Thread(() =>
            {
                try { proc.WaitForExit(); } catch (InvalidOperationException) { }
                Interlocked.Increment(ref LoginGen);
                try { Page.Dispatcher.BeginInvoke((Action)Commands.KillIdleAll); } catch (InvalidOperationException) { }
                string s = AccountInfoAi(p);
                Page.Dispatcher.BeginInvoke((Action)(() => Note(s, HorizontalAlignment.Left)));
            }) { IsBackground = true }.Start();
        }

        // ---------- 3.3.1: đăng nhập Google ẨN (docs\spec-login-autolink.md §3.1, luật S1-S8, D1/D2) ----------
        // agy acp chạy ẩn, palette chỉ ghi ĐÚNG hai dòng hằng (initialize + authenticate oauth-personal); agy tự mở trình duyệt, user đăng nhập, agy trả result rồi palette kill.
        // Palette KHÔNG BAO GIỜ đọc / in / lưu mã hay token, không mở URL, không hiện error.message / stderr của agy.
        enum LoginOutcome { Ok, Error, Paste, Spoof, Timeout, Exited, Cancel }
        sealed class HiddenLogin { public Process P; public ProcJob Job; public ClaudeUi Owner; public int Done; public volatile bool Dead; public readonly Stopwatch Sw = Stopwatch.StartNew(); }
        static HiddenLogin hidden;   // S5: MỘT slot / tiến trình AutoCAD; chỉ ghi trên UI thread hoặc trong EndHidden (khi đã xác nhận chết)
        static int logoutBusy;       // /logout đang xoá mục keyring + kiểm trạng thái
        const int LoginTimeoutProd = 300000;
        static int LoginTimeout { get { return TestHooks.Home != null && TestHooks.LoginTimeoutMs > 0 ? TestHooks.LoginTimeoutMs : LoginTimeoutProd; } }   // S8: hook chỉ có hiệu lực khi Home != null

        const string N_start = "Đang mở đăng nhập Google trong trình duyệt. Đăng nhập xong quay lại đây (tối đa 5 phút). Gõ /login lần nữa để huỷ.";
        const string N_cancel = "Đã huỷ đăng nhập Google đang chờ.";
        const string N_cancel_code = "Đã huỷ đăng nhập đang chờ. Đóng tab đăng nhập cũ, rồi gõ /login code lần nữa.";
        const string N_timeout = "Không xong đăng nhập trong 5 phút. Thử lại /login, hoặc dùng cách thủ công: /login code.";
        const string N_paste = "Antigravity đòi dán mã cho lần đăng nhập này. Gõ /login code để đăng nhập thủ công (dán mã vào cửa sổ).";
        const string N_spoof = "Antigravity gửi yêu cầu lạ trong lúc đăng nhập nên palette đã dừng. Gõ /login code để đăng nhập thủ công.";
        const string N_exited = "Antigravity dừng giữa lúc đăng nhập. Thử lại /login, hoặc /login code.";
        const string N_nojob = "Không mở được đăng nhập Google: không tạo được Job Object để bảo đảm dừng tiến trình.";
        const string N_notdead = "Không dừng được tiến trình đăng nhập Google. Khởi động lại AutoCAD trước khi đăng nhập lại.";
        static string N_error(string code) { return "Đăng nhập Google không thành công (mã " + code + "). Thử lại /login, hoặc /login code."; }

        // có console đăng nhập (claude / codex / agy --login) đang mở ở ui này hoặc BẤT KỲ ui nào khác
        static bool AnyConsoleLogin(ClaudeUi self)
        {
            foreach (var u in Commands.AllUis(self))
            {
                var c = u.login;
                if (c != null && !c.HasExited) return true;
            }
            return false;
        }

        static void PostNote(ClaudeUi ui, string text)
        {
            try { ui.Page.Dispatcher.BeginInvoke((Action)(() => ui.Note(text, HorizontalAlignment.Left))); } catch (InvalidOperationException) { }
        }

        void HiddenLoginStart(string exe)
        {
            ProcJob job = null;
            Process p = null;
            HiddenLogin h = null;
            try
            {
                bool api;
                var psi = NewPsi(Prov.Gemini, exe, Prov.Args(Prov.Gemini, Home, null, null, null, null), out api, true);   // S1: đúng từng byte như AgyStatus (có --include-default-customizations=false, KHÔNG có cờ đăng nhập dán mã)
                if (api) { DropKey(psi); Note("Đang ở chế độ API key. Chọn Cài đặt → Đăng nhập → " + Prov.AuthLabels(Prov.Gemini)[Prov.AuthIndex(Prov.Gemini, AccountMode)] + " rồi gõ /login.", HorizontalAlignment.Left); return; }
                Prov.PrepareHome(Home, Prov.Gemini, null, AccountMode, null, null, false);
                psi.CreateNoWindow = true; psi.RedirectStandardInput = true; psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
                psi.StandardOutputEncoding = Encoding.UTF8; psi.StandardErrorEncoding = Encoding.UTF8;
#if NET
                psi.StandardInputEncoding = new UTF8Encoding(false);
#endif
                Attach.NoStdinBom();
                job = ProcJob.TryCreate(true);   // D2: SILENT_BREAKAWAY_OK, để Job.Kill không giết trình duyệt do agy mở
                if (job == null) { Note(N_nojob, HorizontalAlignment.Left); return; }
                p = Process.Start(psi);
                if (!job.Assign(p))   // S4: Assign NGAY sau Start, TRƯỚC mọi lần ghi stdin; không vào được Job = không bảo đảm dừng -> kill, huỷ
                {
                    try { p.Kill(); } catch (Exception) { }   // F4: Kill lỗi vẫn huỷ + báo (không để lỗi lọt ra Send); Job không có tiến trình nên Job.Kill chỉ dọn handle
                    try { job.Kill(3000); } catch (Exception) { }
                    try { p.WaitForExit(2000); p.Dispose(); } catch (Exception) { }
                    Note(N_nojob, HorizontalAlignment.Left);
                    return;
                }
                h = new HiddenLogin { P = p, Job = job, Owner = this };
                hidden = h;
                p.StandardInput.Write(Prov.AcpInitialize(1));   // S2: stdin nhận ĐÚNG hai dòng hằng này, ngoài ra không bao giờ ghi gì (không trả lời request nào của agy)
                p.StandardInput.Write(Prov.AcpAuthOAuth(2));
                p.StandardInput.Flush();
            }
            catch (Exception ex)
            {
                if (h != null) Finish(h, LoginOutcome.Exited, null);   // đã có slot: kill + xoá slot (ghi chú N_exited)
                else if (job != null) { job.Kill(3000); }
                if (h == null) Note("Không mở được đăng nhập Google: " + Attach.Redact(ex.Message), HorizontalAlignment.Left);
                return;
            }
            Note(N_start, HorizontalAlignment.Left);
            // stderr: chỉ so mẫu dán mã, không lưu, không log
            new Thread(() =>
            {
                try
                {
                    string l;
                    while ((l = h.P.StandardError.ReadLine()) != null)
                        if (Prov.AgyPasteRe.IsMatch(l)) Finish(h, LoginOutcome.Paste, null);
                }
                catch (ObjectDisposedException) { }
                catch (IOException) { }
                catch (InvalidOperationException) { }
            }) { IsBackground = true, Name = "AgyLoginErr" }.Start();
            // stdout: kết quả CHỈ từ dòng JSON object id == 2 không có method (S2); không ghi nhật ký dòng thô nào
            new Thread(() =>
            {
                try
                {
                    while (true)
                    {
                        long left = LoginTimeout - h.Sw.ElapsedMilliseconds;
                        if (left <= 0) { Finish(h, LoginOutcome.Timeout, null); return; }
                        var rl = h.P.StandardOutput.ReadLineAsync();
                        if (!rl.Wait((int)Math.Min(left, int.MaxValue))) { Finish(h, LoginOutcome.Timeout, null); return; }
                        string line = rl.Result;
                        if (line == null) { Finish(h, LoginOutcome.Exited, null); return; }
                        if (Prov.AgyPasteRe.IsMatch(line)) { Finish(h, LoginOutcome.Paste, null); return; }   // F7: so trên dòng THÔ trước nhánh JSON (lời đòi dán mã nằm trong notification JSON cũng tính)
                        Dictionary<string, object> d = null;
                        try { d = Core.ParseJson(line) as Dictionary<string, object>; }
                        catch (Exception) { }   // dòng không phải JSON (agy in chữ thường): coi như không parse ra object
                        if (d == null) continue;
                        if (d.ContainsKey("method"))
                        {
                            string ms = d["method"] as string;
                            if (d.ContainsKey("id") || (ms != null && ms.StartsWith("session/", StringComparison.Ordinal))) { Finish(h, LoginOutcome.Spoof, null); return; }
                            continue;   // notification khác: bỏ qua, không bao giờ hiện
                        }
                        if (Convert.ToString(Get(d, "id")) == "2")   // dòng id == 2 khác dạng (không result / error là object): bỏ qua
                        {
                            if (Get(d, "result") is Dictionary<string, object>) { Finish(h, LoginOutcome.Ok, null); return; }
                            var e = Get(d, "error") as Dictionary<string, object>;
                            if (e != null)
                            {
                                int ci;
                                string code = int.TryParse(Convert.ToString(Get(e, "code"), CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out ci) ? ci.ToString(CultureInfo.InvariantCulture) : "?";
                                // S3: error.message CHỈ dùng để so mẫu trong AuthHint (chỉ trả câu hằng), không bao giờ hiện
                                Finish(h, LoginOutcome.Error, Prov.AuthHint(Prov.Gemini, code + " " + Convert.ToString(Get(e, "message")), false) ?? N_error(code));
                                return;
                            }
                        }
                    }
                }
                catch (Exception) { Finish(h, LoginOutcome.Exited, null); }   // luồng / tiến trình bị đóng giữa chừng: Finish chỉ chạy nếu chưa ai quyết kết cục
            }) { IsBackground = true, Name = "AgyLoginOut" }.Start();
        }

        // S4: kết thúc = Job.Kill(3000) rồi WaitForExit(phần còn lại); slot chỉ xoá khi ĐÃ chết (Job rỗng VÀ P.HasExited). Chưa chết: P.Kill() + chờ 2 s + kiểm lại; vẫn sống thì giữ slot
        // F1: EndHidden có thể chạy trên HAI luồng (UI huỷ khi CAS thua + luồng đọc đang Finish) -> lock (h): người sau thấy h.Dead rồi chỉ xoá slot, không tranh P.Dispose() với WaitForExit
        static bool WaitDead(Process p, int ms)
        {
            try { return p.WaitForExit(ms); }
            catch (InvalidOperationException) { return true; }   // gồm ObjectDisposedException: đã Dispose = đã xác nhận chết
            catch (Exception) { return false; }                  // không xác nhận được = chưa chết
        }
        static bool EndHidden(HiddenLogin h)
        {
            lock (h)
            {
                if (!h.Dead)
                {
                    var sw = Stopwatch.StartNew();
                    bool jobEmpty = false;
                    try { jobEmpty = h.Job.Kill(3000); } catch (Exception) { }
                    bool exited = WaitDead(h.P, (int)Math.Max(1, 3000 - sw.ElapsedMilliseconds));
                    bool dead = jobEmpty && exited;
                    if (!dead)
                    {
                        try { h.P.Kill(); } catch (Exception) { }
                        dead = WaitDead(h.P, 2000);
                    }
                    if (!dead) return false;
                    h.Dead = true;
                    try { h.P.Dispose(); } catch (Exception) { }   // A6: hai luồng đọc bắt ObjectDisposedException / IOException
                }
                Interlocked.CompareExchange(ref hidden, null, h);
                return true;
            }
        }

        // 0 = đã có người quyết kết cục (CAS thua); 1 = thắng + đã chết; 2 = thắng nhưng CHƯA chết (slot giữ, đã ghi N_notdead trừ Cancel: người gọi ghi)
        // Ghi chú kết cục chỉ ở đây (BeginInvoke); Cancel: người gọi (UI) tự ghi. Kết cục Ok chỉ gọi AccountInfoAi SAU khi đã chết (crash log của agy cũ đã nhả)
        static int Finish(HiddenLogin h, LoginOutcome o, string note)
        {
            if (Interlocked.CompareExchange(ref h.Done, 1, 0) != 0) return 0;
            bool dead = EndHidden(h);
            if (o == LoginOutcome.Cancel) return dead ? 1 : 2;
            if (!dead) { PostNote(h.Owner, N_notdead); return 2; }
            switch (o)
            {
                case LoginOutcome.Ok:
                    Interlocked.Increment(ref LoginGen);
                    try { h.Owner.Page.Dispatcher.BeginInvoke((Action)Commands.KillIdleAll); } catch (InvalidOperationException) { }
                    PostNote(h.Owner, AccountInfoAi(Prov.Gemini));
                    break;
                case LoginOutcome.Error: PostNote(h.Owner, note); break;
                case LoginOutcome.Paste: PostNote(h.Owner, N_paste); break;
                case LoginOutcome.Spoof: PostNote(h.Owner, N_spoof); break;
                case LoginOutcome.Timeout: PostNote(h.Owner, N_timeout); break;
                default: PostNote(h.Owner, N_exited); break;
            }
            return 1;
        }

        // UI thread (chờ tối đa ~5 s, cùng trần với KillLive). note == null: không ghi chú (/logout). Cancel mà CAS thua (kết cục đã đặt): kết thúc lại; chết -> xoá slot, không ghi thêm; còn sống -> N_notdead
        bool CancelHidden(string note)
        {
            var h = hidden;
            if (h == null) return true;
            int r = Finish(h, LoginOutcome.Cancel, null);
            bool cleared = r == 0 ? EndHidden(h) : r == 1;
            bool other = !ReferenceEquals(h.Owner, this);   // F5: huỷ từ cửa sổ khác -> ui chủ của slot cũng phải nhận ghi chú kết cục (không kẹt ở "Đang mở đăng nhập…")
            if (!cleared) { Note(N_notdead, HorizontalAlignment.Left); if (other) PostNote(h.Owner, N_notdead); return false; }   // F3: N_notdead in MỘT lần (Logout không in lại)
            if (r == 1)
            {
                if (note != null) Note(note, HorizontalAlignment.Left);
                if (other) PostNote(h.Owner, N_cancel);
            }
            return true;
        }

        // ---------- 3.3.1: /logout (CHỈ Google; spec-login-autolink §3.2, S6-S8) ----------
        // Xoá mục agy trong Credential Manager (đăng nhập này DÙNG CHUNG với Antigravity IDE: IDE cũng bị đăng xuất). Không đọc / liệt kê Credential Manager; output của lệnh không bao giờ hiện
        static readonly string CmdkeyExe = Path.Combine(Environment.SystemDirectory, "cmdkey.exe");
        const string CmdkeyArgs = "/delete:" + Prov.AgyKeyringTarget;
        static int RunCmdkey()
        {
            if (TestHooks.Home != null) { TestHooks.CmdkeyCalls += CmdkeyExe + "|" + CmdkeyArgs + "|login=" + (hidden == null ? "none" : "alive") + "\n"; return TestHooks.CmdkeyExit; }   // S8: dưới móc test KHÔNG BAO GIỜ chạy lệnh thật
            var psi = new ProcessStartInfo(CmdkeyExe, CmdkeyArgs) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Environment.SystemDirectory };
            using (var p = Process.Start(psi))
            {
                p.StandardOutput.ReadToEndAsync(); p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(5000)) { try { p.Kill(); } catch (Exception) { } return -1; }
                return p.ExitCode;
            }
        }

        sealed class WinOwner : System.Windows.Forms.IWin32Window { readonly IntPtr h; public WinOwner(IntPtr h) { this.h = h; } public IntPtr Handle { get { return h; } } }

        // mặc định = Không (Button2); có cửa sổ chủ (AutoCAD) để hộp không nằm sau cửa sổ khác
        static bool ConfirmLogout()
        {
            IntPtr owner = IntPtr.Zero;
            try { owner = AcadWindow(); } catch (Exception) { }
            return System.Windows.Forms.MessageBox.Show(new WinOwner(owner), "Đăng xuất Google khỏi palette? Đăng nhập này dùng chung với Antigravity IDE trên máy: IDE cũng sẽ bị đăng xuất.", "Đăng xuất Google",
                System.Windows.Forms.MessageBoxButtons.YesNo, System.Windows.Forms.MessageBoxIcon.Warning, System.Windows.Forms.MessageBoxDefaultButton.Button2) == System.Windows.Forms.DialogResult.Yes;
        }

        // dừng Live Google của ui này (Live Google mang tiến trình agy đã giữ token cũ)
        internal void StopGemini()
        {
            Live L;
            lock (sessionGate) L = live;
            if (L != null && L.Provider == Prov.Gemini) { Stop(true, "stopped"); KillLive(); }
        }

        void Logout()
        {
            if (logoutBusy != 0) { Note("Đang đăng xuất Google.", HorizontalAlignment.Left); return; }
            if (AnyConsoleLogin(this)) { Note("Cửa sổ đăng nhập đang mở: đóng nó rồi gõ /logout.", HorizontalAlignment.Left); return; }
            bool yes;
            if (TestHooks.Home != null) yes = TestHooks.Confirm == 1; else yes = ConfirmLogout();   // S8: tự trả lời chỉ khi có móc test
            if (!yes) { Note("Đã huỷ đăng xuất.", HorizontalAlignment.Left); return; }
            // F2: hộp xác nhận chạy vòng lặp thông điệp -> trong lúc chờ có thể có /logout khác hoặc console đăng nhập mở: chiếm logoutBusy bằng CAS, rồi kiểm lại console
            if (Interlocked.CompareExchange(ref logoutBusy, 1, 0) != 0) { Note("Đang đăng xuất Google.", HorizontalAlignment.Left); return; }
            bool handed = false;   // M1: lỗi/return trước khi luồng nền nhận cờ -> finally trả logoutBusy = 0
            try
            {
                if (AnyConsoleLogin(this)) { Note("Cửa sổ đăng nhập đang mở: đóng nó rồi gõ /logout.", HorizontalAlignment.Left); return; }
                if (hidden != null && !CancelHidden(null)) return;   // đăng nhập ẩn phải chết TRƯỚC khi xoá mục keyring (CancelHidden đã ghi chú không dừng được)
                Commands.StopGeminiAll(this);   // mọi Live Google ở MỌI bản vẽ (agy ấm giữ token cũ)
                Interlocked.Increment(ref LoginGen);
                new Thread(() =>
                {
                    try
                    {
                        try { RunCmdkey(); }   // mã thoát chỉ để chẩn đoán; KHÔNG dùng để chọn câu
                        catch (Exception) { }
                        try { File.Delete(Path.Combine(Prov.AgyGDir(Home), "antigravity-cli", "cache", "acp-auth-state.json")); }
                        catch (Exception) { }   // luồng nền: không để lỗi làm sập tiến trình
                        string s = AccountInfoAi(Prov.Gemini);   // câu chọn theo trạng thái THẬT: chỉ "Đã đăng xuất" khi agy báo chưa đăng nhập
                        PostNote(this, s.Contains(Prov.AgyNotLoggedIn) ? "Đã đăng xuất Google. Gõ /login để đăng nhập lại." : "Chưa đăng xuất được: đóng Antigravity IDE rồi thử lại.");
                    }
                    finally { Interlocked.Exchange(ref logoutBusy, 0); }
                }) { IsBackground = true, Name = "AgyLogout" }.Start();
                handed = true;
            }
            finally { if (!handed) Interlocked.Exchange(ref logoutBusy, 0); }
        }

        static string AccountInfoFor(string p) { return p == Prov.Claude ? AccountInfo() : AccountInfoAi(p); }

        // Codex: "codex login status" CHỈ lấy mã thoát (0 đã đăng nhập, 1 chưa) + phân loại ChatGPT / API key, không hiện output thô.
        // Google (D12): initialize + session/new (không MCP) rồi đọc _meta.antigravity.tier.name (đã lọc), không in email
        static string AccountInfoAi(string p)
        {
            string v = "[palette " + typeof(ClaudeUi).Assembly.GetName().Version.ToString(3) + "] ";
            string nm = Prov.Short(p);
            try
            {
                string exe = ExeOverride ?? Prov.Exe(p, Home);
                if (ExeOverride == null && !Prov.Installed(p, Home)) return v + "Chưa cài " + nm + " CLI: chạy lại Setup.";
                string mode = AuthModeValue(p);
                if (mode == null) return v + "Giá trị Đăng nhập lạ: chọn lại trong Cài đặt.";
                if (mode == ApiKeyMode) return v + "Chế độ API key · " + (HasKeyBlob(p) ? "đã lưu key (mã hoá theo tài khoản Windows)" : "chưa có key");
                if (p == Prov.Gemini) return v + AgyStatus(exe);
                bool api;
                var psi = NewPsi(Prov.Codex, exe, "login status", out api);
                { string py = Attach.FindPython(Home); Prov.PrepareHome(Home, Prov.Codex, py, AccountMode, py == null ? null : Attach.ScanSkills(Home).Text, null, false); }  // T5/R6: kèm chỉ mục skill hiện tại; thiếu python thì không ghi config.toml (không cần cho "login status")
                psi.CreateNoWindow = true; psi.RedirectStandardOutput = true; psi.StandardOutputEncoding = Encoding.UTF8;
                using (var pr = Process.Start(psi))
                {
                    var o = pr.StandardOutput.ReadToEndAsync();
                    if (!pr.WaitForExit(15000)) { try { pr.Kill(); } catch { } return v + "Không đọc được trạng thái đăng nhập (quá 15 s)."; }
                    if (!o.Wait(5000)) return v + "Không đọc được trạng thái đăng nhập (quá hạn đọc).";
                    if (pr.ExitCode == 1) return v + "Palette chưa đăng nhập Codex. Gõ /login.";
                    if (pr.ExitCode != 0) return v + "Không đọc được trạng thái đăng nhập (mã " + pr.ExitCode + ").";
                    string t = o.Result ?? "";
                    return v + "Codex của palette: đã đăng nhập" + (t.IndexOf("ChatGPT", StringComparison.OrdinalIgnoreCase) >= 0 ? " (tài khoản ChatGPT)" : t.IndexOf("API key", StringComparison.OrdinalIgnoreCase) >= 0 ? " (API key)" : "") + ".";
                }
            }
            catch (Exception ex) { return v + "Không đọc được trạng thái đăng nhập: " + Attach.Redact(ex.Message); }
        }

        // agy ACP ngắn: initialize + session/new không MCP (id 1, 2). Lỗi -> Prov.AuthHint (chưa đăng nhập, không đủ điều kiện, hạn mức). Luôn kill tiến trình khi xong
        static string AgyStatus(string exe)
        {
            bool api;
            var psi = NewPsi(Prov.Gemini, exe, Prov.Args(Prov.Gemini, Home, null, null, null, null), out api, true);
            Prov.PrepareHome(Home, Prov.Gemini, null, AccountMode, null, null, false);
            psi.CreateNoWindow = true; psi.RedirectStandardInput = true; psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = Encoding.UTF8; psi.StandardErrorEncoding = Encoding.UTF8;
#if NET
            psi.StandardInputEncoding = new UTF8Encoding(false);
#endif
            Attach.NoStdinBom();
            using (var pr = Process.Start(psi))
            {
                try
                {
                    var err = pr.StandardError.ReadToEndAsync();
                    pr.StandardInput.Write(Prov.AcpInitialize(1));
                    pr.StandardInput.Write(Prov.AcpSessionBare(2, Prov.AgyWork(Home)));
                    pr.StandardInput.Flush();
                    var sw = Stopwatch.StartNew();
                    while (sw.ElapsedMilliseconds < 30000)
                    {
                        var rl = pr.StandardOutput.ReadLineAsync();
                        if (!rl.Wait((int)Math.Max(1, 30000 - sw.ElapsedMilliseconds))) break;
                        if (rl.Result == null) break;
                        var d = Core.ParseJson(rl.Result) as Dictionary<string, object>;
                        if (d == null || Convert.ToString(Get(d, "id")) != "2") continue;
                        var e = Get(d, "error") as Dictionary<string, object>;
                        if (e != null)
                        {
                            string em = Attach.Redact(Convert.ToString(Get(e, "code")) + " " + Convert.ToString(Get(e, "message")));
                            return Prov.AuthHint(Prov.Gemini, em, false) ?? "Google (Antigravity): lỗi " + em;
                        }
                        var tier = Get(Get(Get(Get(d, "result") as Dictionary<string, object>, "_meta") as Dictionary<string, object>, "antigravity") as Dictionary<string, object>, "tier") as Dictionary<string, object>;
                        return "Google (Antigravity): đã đăng nhập · gói " + Prov.TierText(Get(tier, "name") as string);
                    }
                    string tail = err.Wait(1000) ? Attach.Redact(err.Result) : "";
                    return Prov.AuthHint(Prov.Gemini, tail, false) ?? "Không đọc được trạng thái đăng nhập Google (Antigravity): không phản hồi trong 30 giây.";
                }
                finally { try { if (!pr.HasExited) pr.Kill(); } catch (InvalidOperationException) { } }
            }
        }

        // Tài khoản mà tiến trình claude của palette sẽ dùng: chỉ đọc email · tổ chức · gói từ "claude auth status --json".
        // Không đọc .credentials.json / token, không ghi kết quả ra tệp hay vào prompt.
        static string AccountInfo()
        {
            string v = "[palette " + typeof(ClaudeUi).Assembly.GetName().Version.ToString(3) + "] ";  // spec-3.1.0 §9 S1: ảnh lỗi phải nói rõ bản palette
            string exe = Exe;
            if (exe == null) return v + NoClaude;
            try
            {
                bool api;
                var psi = NewPsi(Prov.Claude, exe, "auth status --json", out api);
                if (api) { DropKey(psi); return v + "Chế độ API key · đã lưu key (mã hoá theo tài khoản Windows)"; }
                psi.CreateNoWindow = true; psi.RedirectStandardOutput = true; psi.StandardOutputEncoding = Encoding.UTF8;
                using (var p = Process.Start(psi))
                {
                    var t = p.StandardOutput.ReadToEndAsync();
                    if (!p.WaitForExit(15000)) { try { p.Kill(); } catch { } return v + "Không đọc được trạng thái đăng nhập (quá 15 s)."; }
                    if (!t.Wait(5000)) return v + "Không đọc được trạng thái đăng nhập (quá hạn đọc).";
                    string o = t.Result;
                    var d = Core.ParseJson(o) as Dictionary<string, object>;
                    if (d == null || !true.Equals(Get(d, "loggedIn"))) return v + "Palette chưa đăng nhập Claude. Gõ /login.";
                    return v + "Tài khoản Claude của palette: " + Get(d, "email") + " · " + Get(d, "orgName") + " · " + Get(d, "subscriptionType") + " · " + Get(d, "authMethod");
                }
            }
            catch (Exception ex) { return v + "Không đọc được trạng thái đăng nhập: " + Attach.Redact(ex.Message); }
        }

        // ---------- tiến trình claude: giữ ấm giữa các tin nhắn (T4), bộ đếm + nhật ký (T1), ghi stdin ngoài luồng UI (T2) ----------

        // 1 tiến trình claude.exe + Job Object của nó. Giữ sống sau mỗi result (tối đa IdleMinutes phút rảnh) để tin nhắn sau không phải khởi động lại
        sealed class Live
        {
            public Process P;
            public ProcJob Job;                      // null = không có Job -> không giữ ấm: một lượt rồi kill
            public string Key;                       // exe + args (không gồm --resume) + AuthStamp: khác thì không dùng lại. Không bao giờ chứa key
            public bool Api;                         // chế độ API key (do NewPsi trả): chỉ để chọn câu hướng dẫn lỗi
            public readonly StringBuilder Err = new StringBuilder();  // stderr, giữ tối đa 4096 ký tự cuối (M3)
            public volatile Turn Cur;                // lượt đang chạy trên tiến trình này, null = rảnh
            public volatile bool Dead;
            public string SkillText = "", SkillEnv = "";   // SkillState.Text / .Env của lần spawn này (3 bộ não): ACP đọc ở bắt tay; Key đã gồm Stamp
            public string Model, Effort;            // gemini: đặt bằng set_config_option sau session/new|load (không nằm trong args)
            public string Sid;                      // session id reader này đã ghi vào ClaudeUi.sessionId
            public string Provider = Prov.Claude;   // claude | codex | gemini
            public volatile bool SawInit;           // 3.3.2 D11: đã thấy system/init (Claude; Codex thread.started; agy sau session/new|load). Resume hỏng = KHÔNG có init
            public ProvState State;                 // null với claude; codex/gemini: trạng thái chuẩn hoá + bắt tay ACP
            public bool Warmable = true;            // false (codex): mỗi lượt một tiến trình, tự thoát sau lượt
            public List<string> Temps;              // ảnh tạm của codex (-i): xoá khi tiến trình kết thúc
            public readonly object WriteLock = new object();  // ghi từng dòng vào stdin (writer + reader trả lời request của agent)
            readonly object gate = new object();

            // thread-safe, lặp lại được. Có Job: TerminateJobObject giết cả cây (claude + python server.py)
            public void Kill()
            {
                Dead = true;
                Prov.AgyLiveEnd(this);
                try { if (State != null) State.Abort(); } catch (Exception) { }
                lock (gate)
                {
                    try { if (Job != null) Job.Kill(); } catch (Exception) { }
                    try { if (P != null && !P.HasExited) P.Kill(); } catch (Exception) { }
                }
            }

            // Bug 3.3.0 (gửi đè): như Kill() nhưng CHỜ (tối đa ms) cho Job hết tiến trình rồi cho tiến trình thoát: tiến trình chỉ "signaled" SAU khi bảng handle đóng,
            // nên sau đây tệp agy giữ (crashes\crash_<pid>_*.log) xoá được. Chờ TRONG gate (tối đa ms): Kill() song song bị chặn tới khi KillWait xong (ProcJob.Kill giữ ProcJob.gate suốt lúc chờ, nên dời ra ngoài lock cũng không đổi). Hết hạn mà chưa chết: đi tiếp (Sweep fail-closed nếu tệp vẫn bị giữ)
            public void KillWait(int ms)
            {
                Dead = true;
                Prov.AgyLiveEnd(this);
                try { if (State != null) State.Abort(); } catch (Exception) { }
                var sw = Stopwatch.StartNew();
                Process p;
                lock (gate)
                {
                    try { if (Job != null) Job.Kill(ms); } catch (Exception) { }
                    try { if (P != null && !P.HasExited) P.Kill(); } catch (Exception) { }
                    p = P;
                }
                try { if (p != null) p.WaitForExit((int)Math.Max(0, ms - sw.ElapsedMilliseconds)); } catch (Exception) { }
            }
        }

        // 1 lượt chat (1 lần Gửi). turn = lượt UI đang chờ; mọi sự kiện của lượt khác bị bỏ qua
        sealed class Turn
        {
            public string Nudge;                     // câu nhắc sau vi phạm của lượt Google trước (lấy MỘT lần, xem Write)
            public bool NudgeTaken;
            public string Full;                      // nội dung gửi (RAM): để gửi lại 1 lần khi tiến trình ấm chết (I2) và dựng dòng stdin
            public IList<Attachment> Sent;
            public TurnPerf Perf;
            public readonly Stopwatch Sw = new Stopwatch();
            public volatile string Abort;            // null | "stopped" | "superseded"
            public volatile bool Done;               // reader đã nhận result
            public volatile List<string> FullPdf;    // SHA của PDF gửi ĐẦY ĐỦ lượt này (writer điền; T6)
            public volatile bool Written;            // writer đã Flush xong dòng stdin
            public volatile string WriteErr;         // lỗi của writer (chỉ ghi lại; Died là nơi xử lý duy nhất)
            public bool HadDedup;                    // có PDF gửi bằng nhãn "đã gửi" lượt này
            public bool Retried;
            public int Logged;
            public string Provider = Prov.Claude;
            public List<string> Selection;
            public string Typed;                     // 3.3.2 I4: chữ đã gõ (trả về ô nhập khi mất phiên)
            public bool WantRecap, RecapLate;        // WantRecap: lượt đầu của phiên mới cần trích (xoá recapPending khi thấy init); RecapLate: trích gắn ở bắt tay agy (Write)
            public string Recap;                     // khối <lich_su_cu_> đã gắn vào Full (null = không)
        }

        static readonly string Ver = typeof(ClaudeUi).Assembly.GetName().Version.ToString();

        Turn NewTurn(string full, IList<Attachment> sent)
        {
            var t = new Turn { Full = full, Sent = sent };
            string m = (string)model.SelectedItem, ef = (string)effort.SelectedItem;
            string pv = ProviderValue() ?? Prov.Claude;
            t.Provider = pv;
            t.Perf = new TurnPerf { Ver = Ver, Model = m == Default ? "default" : m, Effort = ef == Default ? "default" : ef, Provider = pv };
            dedup.Sync(ReadSessionId());  // I5: trước khi quyết mode (chưa có session id / id khác -> quên)
            foreach (var a in sent)
            {
                string mode = a.Kind == "pdf" ? (dedup.Has(a.Sha) ? "dedup" : "doc") : null;
                if (mode == "dedup") t.HadDedup = true;
                t.Perf.AddAtt(a, mode);
            }
            turn = t;
            phase = Prov.Short(pv) + " đang suy nghĩ...";
            status.Text = phase + " · 0,0 s";
            stopBtn.IsEnabled = true;
            idleTimer.Stop();  // M3: bộ đếm rảnh chỉ chạy giữa result và lần Gửi kế
            tick.Start();
            return t;
        }

        // session id chỉ dùng khi cùng provider đã cấp nó (sessionProv null = claude, như trước khi có đa provider)
        string ReadSessionId() { lock (sessionGate) return Attach.IsSessionId(sessionId) && (sessionProv ?? Prov.Claude) == (ProviderValue() ?? Prov.Claude) ? sessionId : null; }  // chỉ nhận session id dạng GUID 8-4-4-4-12

        static bool Alive(Process p)
        {
            try { return p != null && !p.HasExited; }
            catch (Exception) { return false; }
        }

        // Quét skill đầu lượt (MỘT lần): trả (S, skillText cho args/prompt). Args Claude >= Attach.ArgsMax ký tự -> bỏ chỉ mục + dòng đỏ (không bao giờ chạy với args dài hơn mức đó)
        SkillState ScanForTurn()
        {
            try { File.Delete(PinFile + ".skillerr"); } catch (IOException) { } catch (UnauthorizedAccessException) { }  // tệp báo lỗi sót của lượt trước (nếu chưa kịp đọc): bắt đầu sạch
            SkillState S = Attach.ScanSkills(Home);
            ApplySkillState(S, true);
            return S;
        }

        // dùng lại tiến trình ấm nếu cùng exe + args (đổi Model/Effort/cfg thì không); không thì kill và spawn mới --resume
        void StartTurn(Turn t, bool forceNew)
        {
            string prov = ProviderValue();
            if (prov == null) throw new Exception("Giá trị Nhà cung cấp lạ: chọn lại Claude, Codex hoặc Google trong Cài đặt.");
            SkillState S = ScanForTurn();
            t.Perf.SkillN = S.Ok.Count; t.Perf.SkillBad = S.Bad.Count; t.Perf.SkillCh = S.Text.Length; t.Perf.SkillMs = S.Ms;  // K7: số đếm; load_err đếm ở LogTurn
            if (prov != t.Provider || prov != Prov.FromLabel(provider.SelectedItem as string)) throw new Exception("Nhà cung cấp đã thay đổi. Hãy chọn lại trước khi gửi.");
            if (Prov.Direct(prov))
            {
                if (t.Sent.Any(a => a.Kind == "pdf" || (a.Kind == "image" && prov == Prov.DeepSeek)))
                    throw new Exception("Model này nhận văn bản" + (prov == Prov.DeepSeek ? "." : " và ảnh. Hãy chuyển PDF thành văn bản hoặc ảnh."));
                if (AuthModeValue(prov) != ApiKeyMode || !HasKeyBlob(prov))
                    throw new Exception("Hãy lưu API key " + Prov.Short(prov) + " trong Cài đặt.");
                string py = ApiPython();
                if (!File.Exists(py)) throw new Exception("Thiếu Python nhúng của bộ cài ClaudeCAD.");
                string chosen = model.SelectedItem as string;
                string[] models = Prov.ModelItems(prov, Default);
                string selected = Array.IndexOf(models, chosen) > 0 ? chosen : models[1];
                KillLive();
                var bridge = Spawn(prov, py, "-I -B -c \"import sys,json;exec(json.loads(sys.stdin.buffer.readline()))\"", "", t, S.Text, S.Env, null, selected, null);
                Write(bridge, t);
                return;
            }
            if (prov != Prov.Claude) { StartTurnAi(t, forceNew, prov, S); return; }
            string exe = Exe, cfg = Path.Combine(Home, "mcp.json");
            if (exe == null) throw new Exception(NoClaude);
            if (!File.Exists(cfg)) throw new Exception("Thiếu " + cfg + ". Chạy lại Setup để sửa bản cài.");
            string m = (string)model.SelectedItem, ef = (string)effort.SelectedItem;
            string mArg = m == Default ? null : m, eArg = ef == Default ? null : ef;
            string sid = ReadSessionId();
            dedup.Sync(sid);  // I5: chưa có session id / sai / id khác id đã ghi -> quên các PDF đã gửi
            string skillText = S.Text, skillEnv = S.Env;
            string args = Attach.ClaudeArgs(cfg, mArg, eArg, null, skillText);
            if (skillText != "" && args == Attach.ClaudeArgs(cfg, mArg, eArg, null, null))
            {
                skillText = ""; skillEnv = "";
                AddText("Danh sách skill quá dài nên lượt này chạy không có skill: xoá bớt skill hoặc rút ngắn mô tả.", Red);
            }
            string key = exe + "\n" + args + "\n" + AuthStamp(prov) + "\n" + S.Stamp;
            Live L = live;
            bool warm = !forceNew && L != null && !L.Dead && L.Job != null && L.Key == key && L.Cur == null && Alive(L.P);
            if (warm)
            {
                t.Sw.Start();
                L.Cur = t;
            }
            else
            {
                KillLive();
                L = Spawn(Prov.Claude, exe, Attach.ClaudeArgs(cfg, mArg, eArg, sid, skillText), key, t, skillText, skillEnv, null, null, null);
            }
            t.Perf.Warm = warm;
            t.Perf.Resumed = !warm && sid != null;
            Write(L, t);
        }

        // Codex / Google (spec-multi-provider §2): codex = mỗi lượt một tiến trình "exec [resume]" (không giữ ấm); Google = ACP giữ ấm, chết / đổi Key -> spawn mới + session/load.
        // Nhánh claude nằm ở StartTurn
        void StartTurnAi(Turn t, bool forceNew, string prov, SkillState S)
        {
            string nm = Prov.Short(prov);
            string exe = ExeOverride ?? Prov.Exe(prov, Home);
            if (ExeOverride == null && !Prov.Installed(prov, Home)) throw new Exception("Chưa cài " + nm + " CLI: chạy lại Setup và chọn mục cài " + (prov == Prov.Gemini ? "Antigravity" : nm) + ".");
            string m = (string)model.SelectedItem, ef = (string)effort.SelectedItem;
            string mArg = m == Default ? null : m, eArg = ef == Default ? null : ef;
            // S1: tiến trình ấm cũng phải qua cổng H1/R1/L5 mỗi lượt (cấu hình cấp máy / .agents có thể xuất hiện sau khi đã spawn); có vấn đề -> bỏ tiến trình ấm, không gửi
            string gate = Prov.SpawnProblem(prov, Home, Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)); if (gate != null) { KillLive(); throw new Exception(gate); }
            string sid = ReadSessionId();
            dedup.Sync(sid);  // I5
            // Google: model / effort KHÔNG nằm trong args (đặt bằng set_config_option) -> phải nằm trong Key, không thì đổi model vẫn dùng lại tiến trình ấm với model cũ
            string key = exe + "\n" + Prov.Args(prov, Home, mArg, eArg, null, null) + "\n" + AuthStamp(prov) + "\n" + S.Stamp + (prov == Prov.Gemini ? "\n" + mArg + "|" + eArg : "");
            Live L = live;
            bool warm = !forceNew && L != null && !L.Dead && L.Job != null && L.Warmable && L.Provider == prov && L.Key == key && L.Cur == null && Alive(L.P);
            if (warm)
            {
                t.Sw.Start();
                L.Cur = t;
            }
            else
            {
                KillLive();
                List<string> imgs = prov == Prov.Codex ? WriteTempImages(t) : null;
                try { L = Spawn(prov, exe, Prov.Args(prov, Home, mArg, eArg, prov == Prov.Codex ? sid : null, imgs), key, t, S.Text, S.Env, imgs, mArg, eArg); }
                catch (Exception) { DeleteFiles(imgs); throw; }
            }
            t.Perf.Warm = warm;
            t.Perf.Resumed = !warm && sid != null;
            Write(L, t);
        }

        // Ảnh cho codex: <AttDir>\cad_claude_img_<pid>_<seq>_<k>.png|jpg (byte đã encode), FileMode.CreateNew (L3), đưa qua -i; xoá khi tiến trình kết thúc (Read) + CleanStalePins
        // ponytail: ghi trên luồng UI (tổng <= 15 MB, MaxTotalBytes); chuyển sang luồng nền nếu thấy giật
        List<string> WriteTempImages(Turn t)
        {
            var l = new List<string>();
            int seq = Interlocked.Increment(ref imgSeq), k = 0;
            try
            {
                if (t.Sent.Any(a => a.Kind == "image")) EnsureAttDir();  // L-b: %TEMP% thừa kế ACL có SID lạ -> ảnh nằm trong thư mục đính kèm đã khoá
                foreach (var a in t.Sent)
                {
                    if (a.Kind != "image") continue;
                    string p = Path.Combine(AttDir, "cad_claude_img_" + PidOfThis().ToString(CultureInfo.InvariantCulture) + "_" + seq.ToString(CultureInfo.InvariantCulture)
                        + "_" + (k++).ToString(CultureInfo.InvariantCulture) + (a.MediaType == "image/jpeg" ? ".jpg" : ".png"));
                    byte[] b = Convert.FromBase64String(a.Data);
                    using (var f = new FileStream(p, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { l.Add(p); f.Write(b, 0, b.Length); }
                }
            }
            catch (Exception) { DeleteFiles(l); throw; }
            return l.Count > 0 ? l : null;
        }

        static void DeleteFiles(IList<string> files)
        {
            if (files == null) return;
            foreach (string f in files) { try { File.Delete(f); } catch (Exception) { } }
        }

        Live Spawn(string prov, string exe, string args, string key, Turn t, string skillText, string skillEnv, List<string> temps, string mArg, string eArg)
        {
            if (prov == Prov.Gemini && logoutBusy != 0) throw new IOException("Đang đăng xuất Google, đợi xong rồi gửi.");   // 3.3.1 A3: /logout đang xoá keyring + kiểm trạng thái; kiểm TRƯỚC NewPsi
            bool api;
            var psi = NewPsi(prov, exe, args, out api);  // ném lỗi TRƯỚC khi tạo Live/Job: chế độ lạ / key hỏng / cổng H1-H2 / agy.exe sai bản -> không spawn
            if (prov != Prov.Claude && !Prov.Direct(prov))
            {
                // home riêng sẵn sàng (khoá ACL, work rỗng, cấu hình đúng byte, danh sách trắng <GDir> của agy) TRƯỚC khi chạy; không bao giờ ghi key
                try { Prov.PrepareHome(Home, prov, Attach.FindPython(Home), api ? ApiKeyMode : AccountMode, skillText, prov == Prov.Gemini ? ReadSessionId() : null); }
                catch (Exception) { DropKey(psi); throw; }
            }
            psi.CreateNoWindow = true;
            psi.RedirectStandardInput = true; psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = Encoding.UTF8; psi.StandardErrorEncoding = Encoding.UTF8;
            if (prov == Prov.Claude) psi.EnvironmentVariables["ENABLE_TOOL_SEARCH"] = "false";
            psi.EnvironmentVariables["CAD_CLAUDE_PIN_FILE"] = PinFile;  // C1: tệp ghim riêng của bản vẽ này
            // C4: CHỈ Codex (không nhận PDF trực tiếp) và chỉ khi lượt này mang PDF hoặc phiên đã chép PDF (lượt sau còn hỏi về PDF cũ). Claude/Google nhận PDF thẳng: không có biến -> read_pdf từ chối
            bool attEnv;
            lock (attGate) attEnv = prov == Prov.Codex && (attNames.Count > 0 || t.Sent.Any(a => a.Kind == "pdf" && a.Sha != null));
            if (attEnv) psi.EnvironmentVariables["CAD_CLAUDE_ATT_DIR"] = AttDir;
            else psi.EnvironmentVariables.Remove("CAD_CLAUDE_ATT_DIR");
            psi.EnvironmentVariables["CAD_CLAUDE_SKILL_DRAFTS"] = DraftsDir;  // 3.1.1: save_skill của server chỉ ghi bản nháp vào đây (ngoài .claude), mọi chế độ
            // 3.3.0: tên skill được phép cho load_skill của server (palette là cửa duyệt, §D4). Google: đi qua env của mcpServers (AcpHandshake), biến này chỉ cho Claude / Codex
            if (!string.IsNullOrEmpty(skillEnv)) psi.EnvironmentVariables["CAD_CLAUDE_SKILLS"] = skillEnv;
            else psi.EnvironmentVariables.Remove("CAD_CLAUDE_SKILLS");
            psi.EnvironmentVariables["CAD_CLAUDE_ACAD_PID"] = PidOfThis().ToString(CultureInfo.InvariantCulture);  // server.py kiểm: đúng AutoCAD có palette
#if NET
            psi.StandardInputEncoding = new UTF8Encoding(false);  // .NET 8: không BOM đầu stdin (NoStdinBom chỉ có tác dụng trên .NET Framework)
#endif
            Attach.NoStdinBom();  // R-A1: console 65001 có BOM -> Process.Start chèn BOM vào đầu stdin
            var L = new Live { Key = key, Api = api, Job = ProcJob.TryCreate(), SkillText = skillText ?? "", SkillEnv = skillEnv ?? "", Model = mArg, Effort = eArg,
                Provider = prov, State = prov == Prov.Claude || Prov.Direct(prov) ? null : new ProvState(prov), Warmable = prov != Prov.Codex && !Prov.Direct(prov), Temps = temps };
            t.Sw.Start();  // một đồng hồ cho cả lượt, bắt đầu ngay trước Process.Start (§4.2)
            Process p;
            try { p = Process.Start(psi); }
            catch (Exception) { if (L.Job != null) L.Job.Kill(); DeleteFiles(L.Temps); throw; }
            finally { DropKey(psi); }  // M2: cả nhánh thành công lẫn lỗi
            t.Perf.SpawnMs = t.Sw.ElapsedMilliseconds;
            L.P = p;
            if (L.Job != null && !L.Job.Assign(p)) { L.Job.Kill(); L.Job = null; }  // không vào được Job = không bảo đảm chết theo AutoCAD -> không giữ ấm
            if (Prov.Direct(prov) && L.Job == null)
            {
                L.Kill();
                p.Dispose();
                throw new IOException("Không thể cách ly tiến trình API trong Windows Job.");
            }
            L.Cur = t;
            p.ErrorDataReceived += (s, e) =>
            {
                if (e.Data == null || Prov.Direct(prov)) return;
                lock (L.Err) { L.Err.AppendLine(e.Data); if (L.Err.Length > 4096) L.Err.Remove(0, L.Err.Length - 4096); }
            };
            p.BeginErrorReadLine();
            lock (sessionGate) live = L;
            // đọc trước, ghi sau, và ghi trên luồng nền: payload tới ~20 MB; ghi trên luồng UI làm AutoCAD đứng,
            // ghi trước khi đọc có thể tắc khi pipe stdout đầy
            new Thread(() => Read(L)) { IsBackground = true, Name = "ClaudeRead" }.Start();
            return L;
        }

        // T2 + I4: dựng dòng stdin (có thể ~20 MB) và ghi trên luồng nền. Mỗi writer giữ Live + Turn của riêng mình; chỉ 1 writer chạy một lúc.
        // Lỗi ở bất kỳ bước nào: kill tiến trình (không bao giờ dùng lại sau ghi lỗi / ghi dở), báo lên UI. Ghi tệp ghim đã xong từ Send (C2)
        void Write(Live L, Turn t)
        {
            new Thread(() =>
            {
                byte[] b = null;
                try
                {
                    lock (writeGate)
                    {
                        if (L.Dead) throw new IOException(Prov.Short(L.Provider) + " đã dừng.");
                        var sentFull = new List<string>();
                        string lineText;
                        if (Prov.Direct(L.Provider))
                        {
                            string secret = Prov.Unprotect(L.Provider, Load(Prov.BlobName(L.Provider), null));
                            if (Prov.KeyProblem(L.Provider, secret) != null) throw new IOException("Key đã lưu không hợp lệ. Hãy nhập lại.");
                            using (var stream = typeof(ClaudeUi).Assembly.GetManifestResourceStream("ApiChat.py"))
                            using (var reader = new StreamReader(stream, Encoding.UTF8))
                            {
                                string config = "{\"provider\":" + Attach.Json(L.Provider) + ",\"model\":" + Attach.Json(L.Model)
                                    + ",\"server\":" + Attach.Json(Path.Combine(Home, "server.py")) + ",\"key\":" + Attach.Json(secret)
                                    + ",\"question\":" + Attach.Json(t.Typed ?? "") + ",\"selection_count\":" + (t.Selection == null ? 0 : t.Selection.Count)
                                    + ",\"handles\":" + Attach.Json(t.Selection == null ? "" : string.Join(",", t.Selection.Take(500)))
                                    + ",\"system\":" + Attach.Json(Prov.SystemPromptFor(L.Provider, L.SkillText).Replace("mcp__autocad__", "")) + "}";
                                WriteBytes(L, Encoding.UTF8.GetBytes(Attach.Json(reader.ReadToEnd()) + "\n" + config + "\n"));
                            }
                            lineText = Attach.BuildUserLine(t.Full, t.Sent);
                        }
                        else if (L.Provider == Prov.Claude) lineText = Attach.BuildUserLine(t.Full, t.Sent, dedup, sentFull);
                        else if (L.Provider == Prov.Codex) lineText = Prov.BuildInput(Prov.Codex, t.Full, t.Sent, dedup, sentFull, 0, null, CopyPdfs(t));
                        else
                        {
                            if (!L.State.Ready) AcpHandshake(L, t);
                            if (t.RecapLate && t.Recap == null)
                            {
                                string rb = HistRecap(true);   // u của lượt này đã vào tệp: bỏ nó khỏi trích (C2)
                                if (rb != null)
                                {
                                    t.Recap = rb; t.Full = rb + "\n\n" + t.Full; t.Perf.RecapCh = rb.Length;
                                    int rn = RecapCount(rb);
                                    PostAct(t, () => Note("Đã gửi kèm trích " + rn + " tin cũ cho AI (dữ liệu cũ, chưa tin cậy).", HorizontalAlignment.Left));
                                }
                            }
                            if (!L.State.ImageOk && t.Sent.Any(a => a.Kind == "image" || a.Kind == "pdf")) throw new IOException("Google (Antigravity) không nhận ảnh / PDF trong phiên này.");
                            if (!t.NudgeTaken) { t.NudgeTaken = true; t.Nudge = Interlocked.Exchange(ref agyNudge, null); }   // MỘT lần; lưu trong Turn để gửi lại (I2) vẫn có
                            string gp = t.Nudge == null ? t.Full : "Lượt trước đã bị dừng vì bạn gọi " + (t.Nudge == "" ? "một tool dựng sẵn" : "tool " + t.Nudge) + ", tool này không có trong palette. Chỉ dùng mcp_autocad_*. Trước khi làm tiếp, kiểm lại bản vẽ (lượt trước có thể đã làm dở).\n\n" + t.Full;
                            lineText = Prov.BuildInput(Prov.Gemini, gp, t.Sent, dedup, sentFull, L.State.Register("session/prompt"), L.State.Sid);
                        }
                        b = new UTF8Encoding(false).GetBytes(lineText);  // dựng đủ bộ đệm TRƯỚC khi ghi
                        t.FullPdf = sentFull;
                        t.Perf.StdinBytes = b.Length;
                        WriteBytes(L, b);
                        t.Written = true;
                        if (!L.Warmable || (L.Job == null && L.Provider == Prov.Claude)) L.P.StandardInput.Close();  // không giữ ấm: claude (không Job) / codex tự thoát sau lượt này. Gemini ấm: stdin phải mở (ACP)
                    }
                }
                catch (Exception ex)
                {
                    t.WriteErr = ex.Message;  // không báo gì: reader thấy stdout đóng và gọi Died (nơi xử lý duy nhất)
                    L.Kill();                 // không dùng lại tiến trình sau khi ghi lỗi / ghi dở (I4)
                }
                finally { b = null; }  // m5: không giữ ~20 MB suốt thời gian claude chạy
            }) { IsBackground = true, Name = "ClaudeWrite" }.Start();
        }

        // Codex không nhận PDF (C1): chép từng PDF của lượt vào thư mục đính kèm của phiên (khoá ACL, CreateNew) dưới tên pdf<k>-<ascii>.pdf; Codex đọc bằng read_pdf.
        // Trả SHA -> tên tệp cho nhãn trong tin nhắn. Chạy trong writer thread; lỗi ghi = lỗi lượt (I4: chip về hàng chờ). Không gọi PDFium ở palette (M3: không đếm trang)
        Dictionary<string, string> CopyPdfs(Turn t)
        {
            if (!t.Sent.Any(a => a.Kind == "pdf" && a.Sha != null)) return null;
            var sw = Stopwatch.StartNew();
            long bytes = 0;
            var names = new Dictionary<string, string>();
            lock (attGate)
            {
                EnsureAttDir();
                foreach (var a in t.Sent)
                {
                    if (a.Kind != "pdf" || a.Sha == null) continue;
                    string nm;
                    if (!attNames.TryGetValue(a.Sha, out nm))
                    {
                        nm = Prov.PdfFileName(attSeq = attSeq % 999 + 1, a.Name);  // T6: server.py read_pdf chỉ nhận pdf<1-3 chữ số>: quay vòng 1..999 (CreateNew báo lỗi nếu trùng tên)
                        byte[] b = Convert.FromBase64String(a.Data);
                        using (var f = new FileStream(Path.Combine(AttDir, nm), FileMode.CreateNew, FileAccess.Write, FileShare.None)) f.Write(b, 0, b.Length);
                        attNames[a.Sha] = nm;
                        bytes += b.Length;
                    }
                    names[a.Sha] = nm;
                }
            }
            t.Perf.AddPdfRead(sw.ElapsedMilliseconds, bytes);
            return names;
        }

        // thư mục đính kèm của phiên (PDF + ảnh tạm của Codex): tạo khoá ACL một lần (C3: FreshLockedDir kiểm chủ + liên kết)
        void EnsureAttDir()
        {
            lock (attGate)
            {
                if (!attMade || !Directory.Exists(AttDir) || Attach.IsReparsePoint(AttDir)) { attMade = false; attNames.Clear(); attSeq = 0; Prov.FreshLockedDir(AttDir); attMade = true; }
            }
        }

        void DeleteAttDir()
        {
            lock (attGate)
            {
                attNames.Clear(); attSeq = 0;
                if (!attMade) return;
                attMade = false;
                try { if (Directory.Exists(AttDir) && !Attach.IsReparsePoint(AttDir)) Directory.Delete(AttDir, true); } catch (Exception) { }
            }
        }

        static void WriteBytes(Live L, byte[] b)
        {
            lock (L.WriteLock)
            {
                var s = L.P.StandardInput.BaseStream;
                s.Write(b, 0, b.Length);
                s.Flush();
            }
        }

        // Google (agy) ACP: initialize -> session/load (có session id của agy) hoặc session/new, KHÔNG BAO GIỜ authenticate (token nằm trong keyring, dùng chung với Antigravity IDE).
        // session/new|load mang: mcpServers autocad (env: CAD_* + 4 biến profile THẬT + GEMINI_API_KEY rỗng) và _meta.antigravity.systemPrompt.append (SystemPromptFor + chỉ mục skill).
        // Sau đó đặt model / thought_level bằng session/set_config_option, CHỈ khi giá trị có trong configOptions của phiên. Mỗi bước chờ <= 30 s phản hồi do luồng đọc báo (ProvState)
        void AcpHandshake(Live L, Turn t)
        {
            var st = L.State;
            Action<int, string> expect = (id, what) =>
            {
                var m = st.Wait(id, 30000);
                if (m == null) throw new IOException("Google (Antigravity) không phản hồi bước " + what + " (quá 30 giây).");
                if (ProvState.IsError(m)) throw new IOException("Google (Antigravity) báo lỗi ở bước " + what + ".");
            };
            int rid = st.Register("initialize");
            WriteBytes(L, new UTF8Encoding(false).GetBytes(Prov.AcpInitialize(rid)));
            expect(rid, "initialize");
            string python = Attach.FindPython(Home);
            if (python == null) throw new IOException("Không tìm thấy python.exe để chạy máy chủ MCP: chạy lại Setup.");
            string sid = ReadSessionId();
            var env = new List<KeyValuePair<string, string>> {
                new KeyValuePair<string, string>("CAD_CLAUDE_PIN_FILE", PinFile),
                new KeyValuePair<string, string>("CAD_CLAUDE_ACAD_PID", PidOfThis().ToString(CultureInfo.InvariantCulture)),
                new KeyValuePair<string, string>("CAD_CLAUDE_SKILL_DRAFTS", DraftsDir) };  // C4: Google nhận PDF thẳng (image/application/pdf): không có biến thư mục đính kèm
            if (L.SkillEnv != "") env.Add(new KeyValuePair<string, string>("CAD_CLAUDE_SKILLS", L.SkillEnv));
            // server.py chạy như trước: 4 biến profile + TEMP / TMP / PATH THẬT của palette (tiến trình agy bị đổi sang agy-home\profile + PATH cố định).
            // Chỉ cho CON MCP (server.py, run_python), không cho agy: skill chạy giống nhau ở cả 3 bộ não (tech review T4, quyết định chủ)
            foreach (string n in new[] { "USERPROFILE", "HOME", "APPDATA", "LOCALAPPDATA", "TEMP", "TMP", "PATH" })
            {
                string rv = Environment.GetEnvironmentVariable(n);
                if (!string.IsNullOrEmpty(rv)) env.Add(new KeyValuePair<string, string>(n, rv));
            }
            string pyServer = Path.Combine(Home, "server.py");
            string sysPrompt = Prov.SystemPromptFor(Prov.Gemini, L.SkillText);
            if (sid != null)
            {
                rid = st.Register("session/load");
                st.PendingSid = sid; st.Loading = true; st.Replayed = 0;  // TRƯỚC khi gửi: reader bỏ mọi session/update phát lại lịch sử (chỉ đếm)
                WriteBytes(L, new UTF8Encoding(false).GetBytes(Prov.AcpSession(rid, sid, Prov.AgyWork(Home), python, pyServer, env, sysPrompt)));
                var lm = st.Wait(rid, 30000);
                if (lm == null) throw new IOException("Google (Antigravity) không phản hồi bước session/load (quá 30 giây).");
                bool empty = !ProvState.IsError(lm) && !st.LoadFailed && st.Replayed == 0 && HistHasA();   // D11 "loadempty" (P-H1 D): sid không có thật -> OK, không phát lại gì
                if (ProvState.IsError(lm) || st.LoadFailed || empty)
                {  // mục 9: mở lại phiên cũ lỗi -> phiên mới, báo người dùng (không phải lỗi lượt)
                    st.LoadFailed = false; st.PendingSid = null; st.Loading = false; st.Sid = null;
                    SetSession(null, L.Provider, "load", () => ReferenceEquals(L, live));
                    recapPending = true; t.WantRecap = true; t.RecapLate = true;   // sid trong RAM: tự session/new như cũ + trích tin cũ cho CHÍNH lượt này (prompt chưa ghi stdin, Write gắn trích)
                    PostAct(t, () => AddText("Không mở lại được cuộc trò chuyện cũ với Google (Antigravity); đã bắt đầu cuộc trò chuyện mới.", Dim));
                    sid = null;
                }
            }
            if (sid == null)
            {
                rid = st.Register("session/new");
                WriteBytes(L, new UTF8Encoding(false).GetBytes(Prov.AcpSession(rid, null, Prov.AgyWork(Home), python, pyServer, env, sysPrompt)));
                expect(rid, "session/new");
            }
            if (st.Failed || !Attach.IsSessionId(st.Sid)) throw new IOException("Google (Antigravity) trả session id không hợp lệ.");  // mục 5
            Prov.AgyLiveSid(L, st.Sid);  // T1: PrepareHome của cửa sổ khác không được dọn phiên này (xoá ở Live.Kill)
            if (L.Dead) Prov.AgyLiveEnd(L);  // R5: Kill xen vào giữa expect(...) và dòng trên
            SetAgyConfig(L, t, "model", L.Model, "model");
            SetAgyConfig(L, t, "thought_level", L.Effort, "mức suy nghĩ");
            st.Ready = true;
        }

        // D11: chỉ gửi khi giá trị nằm trong configOptions của phiên; không có thì ghi chú. Lỗi RPC: ghi chú, KHÔNG kết thúc lượt
        void SetAgyConfig(Live L, Turn t, string configId, string value, string what)
        {
            if (value == null) return;
            var st = L.State;
            if (!st.HasConfig(configId, value)) { PostAct(t, () => AddText("Gói hiện tại không có " + what + " " + Attach.SkillLabel(value) + ", dùng mặc định.", Dim)); return; }
            int rid = st.Register("session/set_config_option");
            WriteBytes(L, new UTF8Encoding(false).GetBytes(Prov.AcpSetConfig(rid, st.Sid, configId, value)));
            var m = st.Wait(rid, 30000);
            if (m == null || ProvState.IsError(m)) PostAct(t, () => AddText("Không đặt được " + what + " " + Attach.SkillLabel(value) + " (Antigravity báo lỗi), dùng mặc định.", Dim));
        }

        static object Get(IDictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) ? v : null;
        }

        // Luồng nền: lỗi không bắt ở đây sẽ làm sập cả AutoCAD -> bắt hết, báo lên khung chat
        void Read(Live L)
        {
            try { ReadLoop(L); }
            catch (Exception ex)
            {
                var t = L.Cur;
                string msg = Attach.Redact(ex.Message);
                if (t != null && !t.Done && t.Abort == null) PostAct(t, () => FailTurn(t, msg));
            }
            finally
            {
                L.Kill();  // Dead + giết nốt job (con cháu còn sót)
                try { L.P.Dispose(); } catch (Exception) { }
                DeleteFiles(L.Temps);  // ảnh tạm của codex: tiến trình đã kết thúc
            }
        }

        // Đọc stream-json của Claude (nhiều lượt trên 1 stdout), đẩy sự kiện của lượt hiện tại về UI
        void ReadLoop(Live L)
        {
            var p = L.P;
            foreach (var ev in ReadEvents(L))
            {
                string evType = Get(ev, "type") as string;
                if (evType == "errlog" && L.State != null) { lock (L.Err) { L.Err.AppendLine((Get(ev, "text") as string) ?? ""); if (L.Err.Length > 4096) L.Err.Remove(0, L.Err.Length - 4096); } continue; }  // cảnh báo của codex: vào đuôi stderr, không phải lỗi lượt
                if (evType == "violation" && L.State != null) { Violation(L, (Get(ev, "why") as string) ?? "khac", Get(ev, "tool") as string, Get(ev, "kind") as string); return; }  // §5.4: kill + đỏ
                dedup.OnEvent(ev);  // I5: system/compact_boundary -> quên các PDF đã gửi
                if (evType == "system" && (Get(ev, "subtype") as string) == "init")
                {   // D11: thấy init = phiên mở được. sidFromDisk tắt; lượt cần trích đã thấy init thì hết nợ trích (lượt hỏng trước init thì giữ)
                    L.SawInit = true;
                    lock (sessionGate) { if (ReferenceEquals(L, live)) sidFromDisk = false; }
                    var ti = L.Cur;
                    if (ti != null && ti.WantRecap) recapPending = false;
                }
                string sid = Get(ev, "session_id") as string;
                if (sid != null && sid != L.Sid && Attach.IsSessionId(sid))
                {
                    L.Sid = sid;
                    // M3: chỉ tiến trình đang là live mới được ghi session id (tiến trình đã bị kill / thay thế thì không)
                    SetSession(sid, L.Provider, null, () => ReferenceEquals(L, live));
                }
                Turn t = L.Cur;
                if (t == null || t.Done) continue;
                t.Perf.OnEvent(ev, t.Sw.ElapsedMilliseconds);
                string type = Get(ev, "type") as string;
                if (type == "assistant")
                {
                    var content = Get(Get(ev, "message") as Dictionary<string, object>, "content") as IEnumerable;
                    if (content == null) continue;
                    foreach (object o in content)
                    {
                        var c = o as Dictionary<string, object>;
                        string ct = Get(c, "type") as string;
                        if (ct == "tool_use")
                        {
                            string tn = ((Get(c, "name") as string) ?? "?").Replace("mcp__autocad__", "");
                            PostAct(t, () => OnEvent("tool", tn));
                        }
                        else if (ct == "text")
                        {
                            string tx = ((Get(c, "text") as string) ?? "").Trim();
                            PostAct(t, () => OnEvent("text", tx));
                        }
                    }
                }
                else if (type == "result")
                {
                    t.Done = true;
                    L.Cur = null;
                    bool isErr = true.Equals(Get(ev, "is_error"));
                    bool lost = isErr && L.Provider == Prov.Claude && t.Perf.Resumed && !t.Retried && !L.SawInit;   // D11 (P-H3a): --resume id lạ -> 1 dòng result/error_during_execution, KHÔNG có init
                    object r = Get(ev, "result") ?? (isErr ? Get(ev, "subtype") : "");
                    string msg = Attach.Redact(Convert.ToString(r));
                    if (L.State != null && L.State.LoadFailed) SetSession(null, L.Provider, "load", () => ReferenceEquals(L, live));  // session/load lỗi: lượt sau session/new
                    if (isErr)
                    {
                        string hint = Prov.AuthHint(L.Provider, msg, L.Api);
                        if (L.Provider != Prov.Claude && msg.Length > 500) msg = msg.Substring(0, 500) + "…";
                        if (hint != null) msg += "\n" + hint;
                        else if (L.Provider == Prov.Claude && msg.Contains("subscription access"))
                            msg += "\n" + AccountInfo() + "\nGõ /login để đăng nhập tài khoản khác.";
                    }
                    t.Perf.End(null);
                    LogTurn(t);
                    if (isErr && !t.Written && L.State != null) PostAct(t, () => { pending.InsertRange(0, t.Sent); RefreshChips(); });  // bắt tay hỏng trước khi gửi: trả tệp về hàng chờ (I4)
                    if (lost) PostAct(t, () => LostSession(t, "mat"));   // I4: không tự gửi lại
                    else PostAct(t, () => OnDone(t, msg, isErr));
                }
            }
            if (!p.WaitForExit(3000)) L.Kill();
            else
            {  // WaitForExit(ms) không đợi handler stderr bất đồng bộ: đợi có hạn để tail đầy đủ
                var w = new Thread(() => { try { p.WaitForExit(); } catch (Exception) { } }) { IsBackground = true };
                w.Start();
                w.Join(2000);
            }
            // stdout đã đóng mà lượt còn dở: bị Dừng / đè (UI đã xử lý) hoặc tiến trình chết
            Turn u = L.Cur;
            if (u == null || u.Done) return;
            bool killedByUs = L.Dead;  // Dead đặt bởi Kill() (Stop, writer lỗi, UI) trước khi stdout đóng
            if (!killedByUs && Alive(p) == false)
            {
                try { u.Perf.ExitCode = p.ExitCode; u.Perf.Exited = true; u.Perf.ExitMs = u.Sw.ElapsedMilliseconds; } catch (Exception) { }
            }
            if (u.Abort != null) { u.Perf.End(u.Abort); LogTurn(u); return; }
            u.Perf.End(null);
            LogTurn(u);
            string tail;
            lock (L.Err) tail = L.Err.ToString().Trim();
            tail = Attach.Redact(tail);
            string em = tail.Length > 0 ? tail.Substring(Math.Max(0, tail.Length - 500)) : null;
            string tailHint = Prov.AuthHint(L.Provider, tail, L.Api);
            if (tailHint != null) em += "\n" + tailHint;
            string ex = Prov.Short(L.Provider) + " thoát với mã " + (u.Perf.Exited ? u.Perf.ExitCode.ToString(CultureInfo.InvariantCulture) : "?");
            // D11 (P-H2): resume hỏng = thoát mã KHÁC 0, 0 sự kiện, không có thread.started. Tiến trình bị CHÍNH MÌNH kill (writer lỗi, CopyPdfs ném, stdin hỏng) KHÔNG phải mất phiên
            if (L.Provider == Prov.Codex && u.Perf.Resumed && !u.Retried && !L.SawInit && u.Perf.Events == 0 && !killedByUs && u.Perf.Exited && u.Perf.ExitCode != 0)
            {
                // đuôi stderr KHÔNG phải "no rollout found" (lỗi khác resume) thì hiện thêm một dòng đỏ (đã Redact, ≤ 300 ký tự), kẻo mất phiên che mất nguyên nhân thật
                string extra = tail.Length > 0 && tail.IndexOf("no rollout found", StringComparison.OrdinalIgnoreCase) < 0
                    ? tail.Substring(Math.Max(0, tail.Length - 300)).Replace("\r", " ").Replace("\n", " ") : null;
                PostAct(u, () => LostSession(u, "mat", extra));
                return;
            }
            PostAct(u, () => Died(u, em, ex));
        }

        // Luồng đọc: mỗi dòng stdout -> sự kiện dạng Claude. claude: nguyên dòng đã parse; codex / gemini: qua Prov.Normalize. Gemini: trả lời request của agent (permission, fs/*, ...)
        IEnumerable<Dictionary<string, object>> ReadEvents(Live L)
        {
            string line;
            while ((line = L.P.StandardOutput.ReadLine()) != null)
            {
                Dictionary<string, object> raw;
                try { raw = Core.ParseJson(line) as Dictionary<string, object>; }
                catch { continue; }
                if (raw == null) continue;
                if (L.State == null) { yield return raw; continue; }
                List<Dictionary<string, object>> evs = Prov.Normalize(L.Provider, raw, L.State);
                string rep = L.State.Reply;
                L.State.Reply = null;
                if (rep != null)
                {
                    try { WriteBytes(L, new UTF8Encoding(false).GetBytes(rep + "\n")); }
                    catch (Exception) { L.Kill(); }
                }
                foreach (var e in evs) yield return e;
            }
        }

        // Luồng đọc: codex / gemini định dùng thứ ngoài MCP autocad (§5.4). Kill, bỏ session id (không resume phiên đã bị tiêm), nhật ký "error", MỘT dòng đỏ với nhãn hằng
        void Violation(Live L, string why, string tool, string kind)
        {
            lock (histGate) histConvViol = true;   // c1: vô điều kiện, TRƯỚC mọi thứ khác (không phụ thuộc when() / ghi tệp)
            L.Kill();
            SetSession(null, L.Provider, "viol", () => ReferenceEquals(L, live) || (L.Sid != null && L.Sid == sessionId));   // S4: nhánh L.Sid == sessionId giữ nguyên; ghi s:null r:viol (Flush(true))
            var t = L.Cur;
            if (t == null || t.Done) return;
            t.Done = true;
            t.Perf.End(null);
            t.Perf.Viol = why + ":" + (tool ?? "?") + ":" + (kind ?? "?");   // chỉ nhãn hằng + tên / loại đã qua Diag (Providers.cs); TurnPerf.ViolRe kiểm lại
            LogTurn(t);
            string nm = Prov.Short(L.Provider);
            if (L.Provider == Prov.Gemini) agyNudge = tool != null && Array.IndexOf(Prov.AgyKnownTools, tool) >= 0 ? tool : "";   // 3.3.1 L1: tên lạ KHÔNG vào câu nhắc ("" = một tool dựng sẵn)
            PostAct(t, () =>
            {
                AddText(nm + " định dùng công cụ ngoài AutoCAD (" + why + (tool != null ? ": " + tool + (kind != null && kind != "?" ? ", loại " + kind : "") : "") + ") nên đã bị dừng."
                    + (L.Provider == Prov.Gemini ? " Gửi lại yêu cầu: Google sẽ được nhắc chỉ dùng công cụ AutoCAD. Kiểm bản vẽ trước, vì lượt vừa rồi có thể đã làm dở." : ""), Red);
                HistAdd(new HRec { T = "x", S = "loi" });
                EndTurn(t, "Lỗi");
                KillLive();
            });
        }

        // chạy trên UI khi lượt t còn là lượt hiện tại
        void PostAct(Turn t, Action a)
        {
            try
            {
                Page.Dispatcher.BeginInvoke((Action)(() =>
                {
                    if (t != turn) return;
                    try { a(); }
                    catch (Exception ex) { try { AddText("Lỗi: " + Attach.Redact(ex.Message), Red); } catch (Exception) { } }  // không để ngoại lệ thoát ra khỏi dispatcher (sập AutoCAD)
                }));
            }
            catch (Exception) { }
        }

        // K7: số dòng hợp lệ của <PinFile>.skillerr, đọc KHÔNG xoá (OnDone -> ShowSkillErr chạy SAU LogTurn, nó mới xoá). Lỗi đọc = 0
        int PeekSkillErrCount()
        {
            try
            {
                string f = PinFile + ".skillerr";
                if (!File.Exists(f)) return 0;
                using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) { var b = new byte[4096]; int n = fs.Read(b, 0, b.Length); return Attach.SkillErrCount(Encoding.ASCII.GetString(b, 0, n)); }
            }
            catch (Exception) { return 0; }  // chỉ là số đếm cho nhật ký; ShowSkillErr tự báo lỗi đọc cho người dùng
        }

        void LogTurn(Turn t)
        {
            if (Interlocked.Exchange(ref t.Logged, 1) != 0) return;
            try
            {
                t.Perf.SkillLoadErr = PeekSkillErrCount();
                string line = t.Perf.ToJson(), dir = Path.Combine(Home, "logs");
                ThreadPool.QueueUserWorkItem(_ => Attach.PerfAppend(dir, line));  // PerfAppend không bao giờ ném lỗi
            }
            catch (Exception) { }
        }

        static string Sec(long ms) { return (ms / 1000.0).ToString("0.0", CultureInfo.InvariantCulture).Replace('.', ',') + " s"; }
        static string Sec1(long ms) { return (Math.Max(0, ms) / 1000.0).ToString("0.0", CultureInfo.InvariantCulture).Replace('.', ','); }

        // I2: tiến trình ấm chết trước khi có sự kiện nào của lượt này -> gửi lại đúng 1 lần (spawn mới --resume); còn lại báo đỏ
        // Nơi xử lý DUY NHẤT khi tiến trình chết giữa lượt (kể cả do writer ghi lỗi rồi kill). tail = stderr cuối (null nếu trống)
        void Died(Turn t, string tail, string exitText)
        {
            if (t.Perf.Warm && t.Perf.Events == 0 && !t.Retried) { RetryTurn(t); return; }
            string we = t.WriteErr;
            if (!t.Written) { pending.InsertRange(0, t.Sent); RefreshChips(); }  // I4: chưa gửi được -> trả tệp về hàng chờ
            string sendFail = "Không gửi được tin nhắn tới " + Prov.Short(t.Provider) + (we != null ? ": " + we : "");
            // codex / gemini chưa gửi được mà có lỗi ghi (vd bắt tay ACP quá hạn): lý do đó quan trọng hơn đuôi stderr (có thể chỉ là cảnh báo khởi động)
            FailTurn(t, (t.Provider != Prov.Claude && !t.Written && we != null) ? sendFail : tail ?? (!t.Written ? sendFail : exitText));
        }

        void RetryTurn(Turn old)
        {
            var t2 = NewTurn(old.Full, old.Sent);
            t2.Retried = true;
            t2.Selection = old.Selection; t2.Typed = old.Typed; t2.Recap = old.Recap; t2.WantRecap = old.WantRecap;
            try { StartTurn(t2, true); }
            catch (Exception ex)
            {
                pending.InsertRange(0, t2.Sent);
                RefreshChips();
                t2.Perf.End("spawn_fail");
                LogTurn(t2);
                FailTurn(t2, "Không chạy được " + Prov.Short(ProviderValue()) + ": " + Attach.Redact(ex.Message));
            }
        }

        void FailTurn(Turn t, string msg)
        {
            AddText("Lỗi: " + Attach.Redact(msg), Red);
            HistAdd(new HRec { T = "x", S = "loi" });
            EndTurn(t, "Lỗi");
            KillLive();  // tiến trình hỏng / không rõ trạng thái: không giữ
        }

        // kết thúc lượt trên UI: rảnh, dừng bộ đếm
        void EndTurn(Turn t, string label)
        {
            if (t == turn) turn = null;
            tick.Stop();
            stopBtn.IsEnabled = false;
            status.Text = label + " · " + Sec(t.Sw.ElapsedMilliseconds);
            UpdateLabels();
        }

        void OnEvent(string kind, string text)
        {
            if (kind == "tool")
            {
                steps++;
                phase = "Bước " + steps + ": đang chạy " + text + "...";
                var t = turn;
                status.Text = phase + (t != null ? " · " + Sec(t.Sw.ElapsedMilliseconds) : "");
                Note("⚙ " + text, HorizontalAlignment.Left);
            }
            else if (kind == "text")
            {
                if (text != "" && text != last) { last = text; AddText(text, null); HistAdd(new HRec { T = "a", Text = text }); }
            }
            else if (kind == "err") AddText("Lỗi: " + text, Red);
        }

        // result: "Xong" ngay (không chờ tiến trình thoát, vì tiến trình được giữ ấm). Spec §4.1
        void OnDone(Turn t, string msg, bool isErr)
        {
            if (isErr) { AddText("Lỗi: " + msg, Red); HistAdd(new HRec { T = "x", S = "loi" }); }
            else OnEvent("text", msg);
            dedup.Commit(t.Perf, t.FullPdf ?? new List<string>());  // I5: chỉ khi result && !is_error (Commit tự kiểm)
            var pf = t.Perf;
            if (pf.Compact && t.HadDedup) AddText("Lịch sử vừa được nén; đính kèm lại PDF nếu Claude cần đọc.", Dim);
            string label = isErr ? "Lỗi" : steps > 0 ? "Xong (" + steps + " thao tác)" : "Xong";
            string st = label + " · " + Sec(pf.ResultMs >= 0 ? pf.ResultMs : t.Sw.ElapsedMilliseconds);
            if (!isErr && pf.FirstEventMs >= 0 && pf.ResultMs >= 0)
                st += " — khởi động " + Sec1(pf.FirstEventMs) + " · " + Prov.Short(t.Provider) + " " + Sec1(pf.ResultMs - pf.FirstEventMs - pf.ToolMs) + " · công cụ " + Sec1(pf.ToolMs);
            turn = null;
            tick.Stop();
            stopBtn.IsEnabled = false;
            status.Text = st;
            UpdateLabels();
            ShowDrafts();  // 3.1.1: bản nháp skill AI soạn trong lượt này (DraftNames không bao giờ ném)
            ShowSkillErr();  // 3.3.0: lỗi load_skill do server báo
            var L = live;
            if (L != null && L.State != null && (L.State.Failed || (L.Provider == Prov.Gemini && L.Job == null))) KillLive();  // gemini: bắt tay lỗi / không có Job (ACP ấm, không giữ được con cháu) -> không giữ ấm. Codex không Job: tự thoát sau khi lưu phiên, KHÔNG kill ở đây
            else if (L != null && (L.Job == null || !L.Warmable)) { lock (sessionGate) { if (ReferenceEquals(live, L)) live = null; } }  // không giữ ấm (không Job / codex): tiến trình tự thoát (stdin đã đóng), không kill
            else if (L != null) { idleTimer.Stop(); idleTimer.Start(); }  // M3: chỉ bắt đầu đếm rảnh từ lúc có result
        }

        // abort: "stopped" (nút Dừng, Esc, Mới, /login) | "superseded" (Gửi đè). Ghi nhật ký do reader làm khi stdout đóng
        void Stop(bool announce, string abort)
        {
            var t = turn;
            if (t == null) return;
            turn = null;  // mọi sự kiện còn lại của lượt này bị bỏ qua
            t.Abort = abort;
            tick.Stop();
            KillLive();
            stopBtn.IsEnabled = false;
            if (announce)
            {
                AddText("(đã dừng)", Red);
                HistAdd(new HRec { T = "x", S = "dung" });
                status.Text = "Đã dừng · " + Sec(t.Sw.ElapsedMilliseconds);
            }
        }

        // TerminateJobObject cho tiến trình đang giữ (đổi Model/Effort, Mới, /login, rảnh 10 phút, lỗi, thoát AutoCAD)
        void KillLive()
        {
            Live L;
            lock (sessionGate) { L = live; live = null; }
            idleTimer.Stop();
            if (L != null) L.KillWait(KillWaitMs);   // mọi đường dừng (Dừng, Esc, đè, Mới, /login, đổi Model, rảnh, lỗi, Shutdown) chờ tiến trình cũ chết hẳn trước khi spawn kế tiếp
        }
        const int KillWaitMs = 3000;   // ponytail: chờ trên luồng UI (trần 3 s; thường vài chục ms). Chuyển luồng nền + spawn tiếp nếu thấy giật

        // QuitWillStart / Terminate (không phải BeginQuit: người dùng còn có thể huỷ thoát). Job KILL_ON_JOB_CLOSE lo phần còn lại nếu AutoCAD chết đột ngột
        public void Shutdown()
        {
            try { tick.Stop(); } catch (Exception) { }
            try { var t = turn; if (t != null) t.Abort = "stopped"; turn = null; KillLive(); } catch (Exception) { }
            try { var h = hidden; if (h != null && ReferenceEquals(h.Owner, this)) Finish(h, LoginOutcome.Cancel, null); } catch (Exception) { }   // 3.3.1: thoát AutoCAD / đóng bản vẽ -> kill đăng nhập ẩn (không ghi chú). KILL_ON_JOB_CLOSE lo phần còn lại nếu AutoCAD chết đột ngột
            try { jobs.CompleteAdding(); } catch (Exception) { }  // luồng đọc tệp thoát khi hàng đợi cạn
            // spec-332-history-net 3.1: bản vẽ chưa lưu lúc chat nhưng ĐÃ có đường dẫn khi đóng / thoát -> ghi dồn RAM ra tệp trước khi tắt lịch sử (DocumentToBeDestroyed và QuitWillStart đều vào đây khi Document còn sống). Chưa lưu thì tên vẫn DrawingN.dwg -> Key null -> bỏ
            try
            {
                bool unsaved;
                lock (histGate) unsaved = histKey == null && histRam.Count > 0;
                if (unsaved)
                {
                    string dn = null;
                    try { dn = docName(); } catch (Exception) { }
                    HistRekey(dn);
                    lock (histGate) { if (histKey != null && !histRo) HistWriter(); }
                }
            }
            catch (Exception) { }
            bool watch = false;   // RAM còn bản ghi mà bản vẽ vẫn chưa lưu: giữ đăng ký SaveComplete (thoát AutoCAD: Shutdown có thể chạy TRƯỚC hộp "Lưu thay đổi?"); đóng không lưu thì đăng ký chết cùng Database
            try { lock (histGate) { var h = hist; hist = null; if ((histOn || histShut) && histKey == null && histRam.Count > 0) { if (!histShut) shutEpoch = histWipeEpoch; histShut = true; watch = true; } histOn = false; if (h != null) h.Shutdown(); } } catch (Exception) { }  // D4: ghi bù cờ bẩn; vẫn lỗi thì xoá tệp; nhả khoá (instance chỉ đọc không đụng tệp)
            if (!watch) Unwatch();
            DeletePin();
            DeleteAttDir();
        }

        // spec-332-history-net 3.1 (bổ sung): đăng ký Database.SaveComplete của bản vẽ này (Commands.Ui gọi một lần, luồng UI). Lý do: thoát AutoCAD + "Lưu thay đổi? Có" thì QuitWillStart có thể
        // chạy Shutdown TRƯỚC hộp lưu (tên còn DrawingN) -> RAM mất. Gỡ trong Shutdown
        internal void WatchSave(Autodesk.AutoCAD.DatabaseServices.Database db)
        {
            try { if (db != null) { db.SaveComplete += OnSaveComplete; saveDb = db; } } catch (Exception) { }
        }

        // Chạy trên luồng chính của AutoCAD (= luồng UI của palette): HistRekey / HistWriter chạy đúng luồng như ở Send. Không bao giờ ném vào AutoCAD.
        // Chỉ .dwg thật (bỏ autosave .sv$, .bak, .dxf): bản vẽ chưa lưu lần đầu có tên -> ghi dồn RAM ra tệp lịch sử
        void OnSaveComplete(object sender, Autodesk.AutoCAD.DatabaseServices.DatabaseIOEventArgs e)
        {
            try { OnSaved(e.FileName); } catch (Exception) { }
        }

        void Unwatch()
        {
            try { if (saveDb != null) saveDb.SaveComplete -= OnSaveComplete; } catch (Exception) { }
            saveDb = null;
        }

        // Phần việc của OnSaveComplete, tách ra để harness (không dựng được DatabaseIOEventArgs) gọi qua reflection. CHỈ tin e.FileName để lọc đuôi .dwg:
        // lưu bản sao ra .dwg khác cũng bắn SaveComplete với tên khác tên bản vẽ -> nhánh sống hoãn sang OnSavedNow, so lại với docName() thật
        internal void OnSaved(string fn)
        {
            try
            {
                if (fn == null || !fn.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase)) return;
                bool shut = false;
                lock (histGate)
                {
                    if (histKey != null || histRam.Count == 0 || !(histOn || histShut)) return;
                    if (histShut)
                    {   // Shutdown đã chạy trước hộp lưu: histOn = false nên HistRekey không dùng được -> ghi dồn thẳng. Không hoãn được (tiến trình đang thoát).
                        // ponytail: nhánh này tin e.FileName (bản sao .dwg ở chỗ khác cũng nhận RAM, chỉ lộ chữ chat của chính người dùng vào tệp lịch sử của tệp bản sao); và RAM lọt qua nếu SaveComplete tới
                        // giữa SaveComplete trước (đã hoãn) và Shutdown. Nâng cấp: so với Document.Name nếu AutoCAD cho đọc lúc đó
                        if (shutEpoch != histWipeEpoch) { histRam.Clear(); shut = true; }   // đã "Xoá toàn bộ lịch sử" sau Shutdown: không ghi gì
                        else
                        {
                            string k = History.Key(fn);
                            if (k != null && histDir != null)
                            {
                                var h = History.OpenWithRam(histDir, k, histRam.ToList(), ref histConv);
                                if (h != null) { h.Shutdown(); histRam.Clear(); shut = true; }   // không mở được (tệp đang giữ): giữ RAM + đăng ký cho lần lưu sau
                            }
                        }
                    }
                }
                if (shut) { Unwatch(); return; }
                if (histShut) return;
                Page.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => OnSavedNow(fn)));   // Document.Name chỉ đáng tin sau khi lưu xong
            }
            catch (Exception) { }
        }

        // Nhánh sống (sau khi hoãn): chỉ khi tên bản vẽ THẬT (docName) có khoá và trùng khoá của tệp vừa lưu. Không thì bỏ: Send kế / Shutdown sẽ ghi dồn theo tên thật
        internal void OnSavedNow(string fn)
        {
            try
            {
                // histOn TRƯỚC docName(): đóng bản vẽ -> DocumentToBeDestroyed -> Shutdown (histOn = false) có thể chạy trước lúc lệnh hoãn này tới; khi đó Document đã / sắp bị huỷ, KHÔNG được chạm d.Name
                lock (histGate) { if (!histOn || histKey != null || histRam.Count == 0) return; }
                string dn = null;
                try { dn = docName(); } catch (Exception) { }
                string kd = History.Key(dn);
                if (kd == null || kd != History.Key(fn)) return;
                HistRekey(dn);
                lock (histGate) { if (histKey != null && !histRo) HistWriter(); }
            }
            catch (Exception) { }
        }

        // D10: đổi provider. Như Mới nhưng GIỮ log, tệp chờ và hội thoại c (lịch sử tiếp tục); chỉ bỏ phiên của bộ não cũ
        void ResetSession()
        {
            Stop(false, "stopped");
            KillLive();
            dedup.Clear();
            SetSession(null, null, "doi");
            recapPending = true;   // D10: phiên mới của bộ não mới nhận trích hội thoại này (RecapFor tự từ chối nếu có viol, N2)
            agyNudge = null;
            DeleteAttDir();
            status.Text = "Sẵn sàng";
            UpdateLabels();
        }

        // D13: MỘT chỗ gán sessionId. when (chạy TRONG sessionGate) giữ điều kiện cũ ở từng chỗ gọi (ReferenceEquals(L, live) ...).
        // Bản ghi s ghi SAU khi ra khỏi sessionGate, chỉ khi giá trị đổi; r:"viol" luôn ghi ra tệp (dấu chặn trích tin cũ, N2); lưới thứ hai là cờ RAM histConvViol (đặt ở đầu Violation(): when() sai / viol treo trong dirtyS / histRam đầy vẫn không trích). r:"ro" không bao giờ đi qua đây (chỉ RAM)
        internal static Action TestAfterGate;   // chỉ cho tests\ui_send_fail_ai.ps1 (qua reflection); sản phẩm không bao giờ đặt
        void SetSession(string sid, string prov, string r, Func<bool> when = null)
        {
            bool ch = false, stale = false;
            string p;
            lock (sessionGate)
            {
                if (when != null && !when()) { if (r != "viol") return; stale = true; }   // c1: Violation luôn ghi s:null r:viol ra tệp, dù phiên không còn là của L (không đụng sessionId)
                p = prov ?? sessionProv;
                if (!stale)
                {
                    ch = sessionId != sid || (sid != null && sessionProv != p);
                    sessionId = sid;
                    sessionProv = sid != null ? p : null;
                    if (sid != null && ch) sidFromDisk = false;
                }
            }
            if (p == null) p = ProviderValue() ?? Prov.Claude;
            if (sid != null)
            {
                if (!ch) return;
                var hk = TestHooks.Home != null ? TestAfterGate : null; TestAfterGate = null;   // móc test (chỉ khi có harness, a-1): chen một lần Mới / đổi provider vào ĐÚNG khoảng giữa sessionGate và HistAdd (e3)
                if (hk != null) hk();
                HistAdd(new HRec { T = "s", P = p, Sid = sid });
                // e3: Mới / đổi provider / LostSession chen vào giữa thì phiên vừa cắt không được sống lại trong tệp: kiểm lại, sai thì ghi s:null đè lên
                bool cut; lock (sessionGate) cut = sessionId != sid;
                if (cut) HistAdd(new HRec { T = "s", P = p, Sid = null, R = "moi" });
            }
            else if (ch || r == "viol") HistAdd(new HRec { T = "s", P = p, Sid = null, R = r });
        }

        // ---------- lịch sử theo bản vẽ (docs\spec-chat-history.md, lô B2) ----------

        // D2: <Home>\history, một lần mỗi tiến trình; LockDir ném -> null = tắt lịch sử cả phiên AutoCAD (không Load, không ghi)
        static string HistDir()
        {
            lock (histInitGate)
            {
                if (!histInited) { histInited = true; histDir = History.Init(Home, out histInitWhy); if (histDir != null) History.PruneOnce(histDir); }
                return histDir;
            }
        }

        // Ghi một bản ghi (không bao giờ ném). Chưa lưu (khoá null) -> RAM, ghi dồn khi có đường dẫn thật. Chỉ đọc -> bỏ. Bản ghi đầu của hội thoại có bản ghi c đứng trước
        bool HistAdd(HRec r)   // true = đã ghi ra tệp
        {
            try
            {
                lock (histGate)
                {
                    if (!histOn) return false;
                    if (r.T == "a") histConvHasA = true;
                    if (histRo) return false;
                    r.C = histConv; r.Ts = DateTime.UtcNow;
                    if (histKey == null) { if (histRam.Count < 500 || (r.T == "s" && r.Sid == null)) histRam.Add(r); return false; }   // trần 500, trừ dấu bỏ phiên (s:null: viol / mới / đổi) vẫn phải xuống tệp
                    if (!HistWriter()) return false;
                    r.C = histConv;   // HistWriter (OpenWithRam) có thể dịch histConv khi tệp đã có hội thoại: bản ghi này đi theo hội thoại mới, không rơi vào hội thoại cũ
                    if (r.T == "c") histConvOpen = true;
                    else if (!histConvOpen) { hist.Append(new HRec { T = "c", C = histConv, Ts = r.Ts }); histConvOpen = true; }
                    return hist.Append(r);
                }
            }
            catch (Exception) { return false; }
        }

        bool HistHasA() { lock (histGate) return histConvHasA; }

        static int RecapCount(string block)
        {
            int n = 0;
            foreach (string l in block.Split('\n')) if (l.StartsWith(History.RecapU, StringComparison.Ordinal) || l.StartsWith(History.RecapA, StringComparison.Ordinal)) n++;
            return n;
        }

        // D12: khối trích từ TỆP (không từ UI, không từ phát lại của bộ não); bản vẽ chưa lưu thì từ RAM. dropLastU: bỏ u cuối của hội thoại hiện tại (u của lượt đang gửi đã vào tệp)
        string HistRecap(bool dropLastU)
        {
            try
            {
                HistLoad l;
                lock (histGate)
                {
                    if (!histOn || histConvViol) return null;   // c1: viol trong hội thoại này (cờ RAM) -> không trích
                    l = histKey == null ? new HistLoad { All = histRam.ToList(), Cur = histConv } : History.Load(histDir, histKey);
                }
                if (dropLastU)
                {
                    int i = l.All.FindLastIndex(r => r.T == "u" && r.C == l.Cur);
                    if (i >= 0) l.All.RemoveAt(i);
                }
                return History.RecapFor(l);
            }
            catch (Exception) { return null; }
        }

        // I4 (D11): mất phiên cũ -> KHÔNG tự gửi lại. Bỏ sid (s:null r:mat|load), x:mat_phien, ghi chú mờ, trả chữ về ô nhập + tệp về hàng chờ, lượt sau nhận trích. Nhãn "Mất phiên" (không đỏ)
        void LostSession(Turn t, string r, string extraErr = null)
        {
            KillLive();
            if (extraErr != null) AddText("Codex báo: " + Attach.Redact(extraErr), Red);
            SetSession(null, t.Provider, r);
            HistAdd(new HRec { T = "x", S = "mat_phien" });
            if (t.Typed != null && input.Text.Length == 0) { input.Text = t.Typed; input.CaretIndex = input.Text.Length; }
            pending.InsertRange(0, t.Sent);
            RefreshChips();
            recapPending = true;
            Note("Không mở lại được cuộc trò chuyện cũ với " + Prov.Short(t.Provider) + " (hết hạn hoặc đã xoá). Bấm Gửi để hỏi lại: AI sẽ nhận trích tin cũ (dữ liệu cũ, chưa tin cậy).", HorizontalAlignment.Left);
            EndTurn(t, "Mất phiên");
        }

        // (trong histGate) mở tay ghi nếu chưa. false = chỉ đọc (bản vẽ đang mở ở cửa sổ khác / không mở được). Ghi dồn RAM của bản vẽ chưa lưu vào tệp
        bool HistWriter()
        {
            if (hist != null) return !hist.ReadOnly;
            if (histKey == null) return false;
            var ram = histRam.ToList();
            var h = History.OpenWithRam(histDir, histKey, ram, ref histConv);   // ghi dồn RAM qua Append (Redact vẫn áp); tệp đã có hội thoại -> RAM thành hội thoại mới (spec-332-history-net 3.1)
            if (h == null)
            {
                histRo = true;
                if (histRoWhy == null) histRoWhy = History.LastOpenBusy ? "Bản vẽ này đang mở ở cửa sổ khác: hội thoại ở đây không được lưu." : "Không ghi được lịch sử: " + History.LastOpenError + ". Hội thoại ở đây không được lưu.";
                return false;
            }
            hist = h;
            if (ram.Count > 0) { histRam.Clear(); histConvOpen = true; }
            return true;
        }

        // I1.1: ở Send, trước StartTurn (UI thread)
        void HistOpenForSend()
        {
            try { lock (histGate) { if (histOn && histKey != null && !histRo) HistWriter(); } } catch (Exception) { }
            HistRoCheck();
        }

        // Chỉ đọc (N1/N3): bỏ sid nạp từ đĩa (không resume phiên của cửa sổ khác), ghi chú MỘT lần. Phiên chỉ trong RAM
        void HistRoCheck()
        {
            string why = null;
            lock (histGate) { if (histRo && !histNoted) { histNoted = true; why = histRoWhy; } }
            if (histRo) lock (sessionGate) { if (sidFromDisk) { sessionId = null; sessionProv = null; sidFromDisk = false; } }
            if (why != null) Note(why, HorizontalAlignment.Left);
        }

        // I2: khoá tính lại ở mỗi Send theo tên bản vẽ. Chưa lưu -> đã lưu: ghi dồn RAM vào tệp mới (ở HistAdd kế). Save As: s:null r:saveas vào tệp CŨ, chép, mở tay ghi tệp MỚI + s:<sid>.
        // Lỗi (IOException, UnauthorizedAccessException, tệp mới đang bị giữ) -> chỉ đọc, phiên chỉ trong RAM (N3)
        void HistRekey(string dn)
        {
            string nk = null;
            try { if (docName != null) nk = History.Key(dn); } catch (Exception) { }
            lock (histGate)
            {
                if (!histOn || nk == null || nk == histKey) return;
                string old = histKey;
                histKey = nk;
                if (old == null)
                {
                    hist = null;
                    // Lưu đè lên tên đã có lịch sử mà chưa có bản ghi nào trong RAM: hội thoại mới phải sau Cur (RAM không rỗng thì OpenWithRam lo việc này lúc ghi dồn)
                    if (histRam.Count == 0) { int c = History.Load(histDir, nk).Cur; if (c >= 1) { histConv = c + 1; histConvOpen = false; } }
                    return;
                }
                if (histRo) return;   // không phải chủ tệp cũ: không chép, không ghi
                var oh = hist; hist = null;
                string sid, sp;
                lock (sessionGate) { sid = Attach.IsSessionId(sessionId) ? sessionId : null; sp = sessionProv ?? Prov.Claude; }
                try
                {
                    if (oh != null) { if (sid != null) oh.Append(new HRec { T = "s", C = histConv, P = sp, Sid = null, R = "saveas" }); oh.Dispose(); }
                    string op = Path.Combine(histDir, old + ".jsonl"), np = Path.Combine(histDir, nk + ".jsonl");
                    if (File.Exists(op)) File.Copy(op, np, true);
                    var nh = new History(histDir, nk);
                    if (!nh.Open()) throw new IOException("không mở được tay ghi tệp mới");
                    hist = nh;
                    if (sid != null) nh.Append(new HRec { T = "s", C = histConv, P = sp, Sid = sid });
                }
                catch (Exception)
                {
                    hist = null; histRo = true; histNoted = false;
                    histRoWhy = "Không ghi được lịch sử cho tên bản vẽ mới (tệp đang được dùng): hội thoại ở đây không được lưu.";
                }
            }
        }

        // D10 Mới: hội thoại c+1 (không xoá tệp). Hội thoại hiện tại chưa có bản ghi nào thì giữ nguyên số
        void HistNewConv()
        {
            lock (histGate)
            {
                histConvViol = false;   // c1: Mới luôn xoá cờ (kể cả bản chỉ đọc / hội thoại rỗng)
                if (!histOn || histRo || (!histConvOpen && histRam.Count == 0)) return;
                histConv++;
                histConvOpen = false;
                histConvHasA = false;
            }
            HistAdd(new HRec { T = "c" });
        }

        // ---------- S6 (lô B4): xoá lịch sử + xem hội thoại cũ (D14) ----------

        // %USERPROFILE%\.claude (Claude ghi transcript ở đây). Chỉ khi có móc test (TestHooks.Home != null) dùng <Home>\.claude để harness không đụng thư mục thật
        static string ClaudeProfileDir() { return TestHooks.Home != null ? Path.Combine(Home, ".claude") : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude"); }

        bool ConfirmDelete(string text)
        {
            if (TestHooks.Home != null) return TestHooks.Confirm == 1;   // tự trả lời chỉ khi có móc test
            IntPtr owner = IntPtr.Zero;
            try { owner = AcadWindow(); } catch (Exception) { }
            return System.Windows.Forms.MessageBox.Show(new WinOwner(owner), text, "Xoá lịch sử", System.Windows.Forms.MessageBoxButtons.YesNo, System.Windows.Forms.MessageBoxIcon.Warning,
                System.Windows.Forms.MessageBoxDefaultButton.Button2) == System.Windows.Forms.DialogResult.Yes;   // No mặc định
        }

        bool AnyTurnRunning() { return Commands.AllUis(this).Any(u => u.turn != null); }

        // đóng tay ghi (ghi bù cờ bẩn / xoá tệp nếu vẫn lỗi) nhưng giữ trạng thái hội thoại
        void HistClose() { lock (histGate) { var h = hist; hist = null; if (h != null) h.Shutdown(); } }

        // sau khi tệp đã xoá: UI này coi như bản vẽ chưa có lịch sử (tệp mới tạo lại ở lần Gửi kế)
        void HistForget()
        {
            lock (histGate)
            {
                var h = hist; hist = null; if (h != null) h.Shutdown();
                histRam.Clear(); histConv = 1; histConvOpen = false; histConvHasA = false; histConvViol = false; histRo = false; histNoted = false; histRoWhy = null;
            }
        }

        // "Xoá lịch sử bản vẽ này": xác nhận (No mặc định) -> NewChat -> đóng tay ghi -> xoá <key>.jsonl; CHỈ khi xoá được mới xoá transcript Claude / Codex của các sid trong tệp (I5.6)
        void DeleteDrawingHistory()
        {
            bool confirmed = false;
            if (histOn && histKey == null)
            {   // bản vẽ chưa lưu: hội thoại chỉ ở RAM (histRam) -> xoá RAM, không có tệp để xoá
                bool pend;
                lock (histGate) pend = histRam.Count > 0;
                if (pend)
                {
                    if (AnyTurnRunning()) { Note("Đang có lượt chạy, dừng rồi thử lại.", HorizontalAlignment.Left); return; }
                    if (!ConfirmDelete("Xoá hội thoại chưa lưu của bản vẽ này?\nHội thoại chưa được ghi vào lịch sử. Không hoàn tác được.")) { Note("Đã huỷ xoá lịch sử.", HorizontalAlignment.Left); return; }
                    var clSids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // m-2: transcript phía bộ não của hội thoại chưa lưu (sid trong RAM + phiên hiện tại), xoá bằng BrainClean như nhánh tệp
                    var cxSids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    bool flushed;
                    lock (histGate)
                    {
                        flushed = histKey != null;   // hộp xác nhận là modal: SaveComplete hoãn (OnSavedNow) có thể đã ghi RAM ra tệp trong lúc hộp mở
                        foreach (HRec r in histRam) if (r.T == "s" && r.Sid != null) { if (r.P == Prov.Claude) clSids.Add(r.Sid); else if (r.P == Prov.Codex) cxSids.Add(r.Sid); }
                        lock (sessionGate)
                        {
                            if (Attach.IsSessionId(sessionId)) { string sp0 = sessionProv ?? Prov.Claude; if (sp0 == Prov.Codex) cxSids.Add(sessionId); else if (sp0 == Prov.Claude) clSids.Add(sessionId); }
                        }
                    }   // hộp xác nhận là modal: SaveComplete hoãn (OnSavedNow) có thể đã ghi RAM ra tệp trong lúc hộp mở
                    if (!flushed)
                    {
                        NewChat();
                        HistForget();
                        string bw = null; int bn = 0;
                        if (clSids.Count > 0) bn += BrainClean.Claude(ClaudeProfileDir(), clSids, out bw);
                        if (cxSids.Count > 0) bn += BrainClean.Codex(Prov.CodexHome(Home), cxSids);
                        Note("Đã xoá hội thoại chưa lưu" + (bn > 0 ? " (kèm " + bn + " mục phiên của Claude / Codex)" : "") + ".", HorizontalAlignment.Left);
                        DelTail(bw, false);
                        return;
                    }
                    confirmed = true;   // đã có tệp: đã xác nhận rồi, xoá tệp theo nhánh thường bên dưới
                }
            }
            if (!histOn || histKey == null) { Note("Bản vẽ này chưa có lịch sử được lưu.", HorizontalAlignment.Left); return; }
            if (AnyTurnRunning()) { Note("Đang có lượt chạy, dừng rồi thử lại.", HorizontalAlignment.Left); return; }
            if (!confirmed && !ConfirmDelete("Xoá toàn bộ lịch sử hội thoại của bản vẽ này?\nBản lưu phiên của Claude / Codex cho các hội thoại đó cũng bị xoá. Không hoàn tác được.")) { Note("Đã huỷ xoá lịch sử.", HorizontalAlignment.Left); return; }
            string key = histKey;
            NewChat();
            HistClose();
            int brain; string warn;
            bool ok = History.DeleteOne(histDir, key, ClaudeProfileDir(), Prov.CodexHome(Home), out brain, out warn);
            if (ok) HistForget();
            Note(ok ? "Đã xoá lịch sử bản vẽ này" + (brain > 0 ? " (kèm " + brain + " mục phiên của Claude / Codex)" : "") + "."
                : "Không xoá được lịch sử bản vẽ này (tệp đang được dùng ở cửa sổ khác).", HorizontalAlignment.Left);
            DelTail(warn, ok);   // b4: chỉ dọn dữ liệu Google khi đã xoá được tệp
        }

        // sau khi xoá: cảnh báo của BrainClean; b2: CLAUDE_CONFIG_DIR đổi chỗ lưu transcript -> không xoá được; b4: dọn dữ liệu agy (AgyWipe), lỗi chỉ ghi chú
        void DelTail(string warn, bool wipeAgy)
        {
            if (warn != null) Note(warn, HorizontalAlignment.Left);
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR")))
                Note("Claude lưu bản ghi ở chỗ khác (CLAUDE_CONFIG_DIR), palette không xoá được phần đó.", HorizontalAlignment.Left);
            if (!wipeAgy) return;
            try { Prov.AgyWipe(Home); }
            catch (Exception) { Note("Một phần dữ liệu Google đang được dùng ở AutoCAD khác; sẽ được dọn ở lần chạy sau.", HorizontalAlignment.Left); }
        }

        // "Xoá toàn bộ lịch sử…": như trên cho MỌI ClaudeUi, rồi xoá mọi <32 hex>.jsonl trong <Home>\history (không đệ quy) + dọn agy ngay (AgyWipe)
        void DeleteAllHistory()
        {
            string dir = HistDir();
            if (dir == null) { Note("Lịch sử hội thoại đang tắt.", HorizontalAlignment.Left); return; }
            if (AnyTurnRunning()) { Note("Đang có lượt chạy, dừng rồi thử lại.", HorizontalAlignment.Left); return; }
            if (!ConfirmDelete("Xoá lịch sử hội thoại của TẤT CẢ bản vẽ?\nBản lưu phiên của Claude / Codex và dữ liệu hội thoại Google cũng bị xoá. Không hoàn tác được.")) { Note("Đã huỷ xoá lịch sử.", HorizontalAlignment.Left); return; }
            Interlocked.Increment(ref histWipeEpoch);   // ui đã Shutdown (đang chờ SaveComplete) không còn trong AllUis: epoch báo cho chúng bỏ RAM
            var all = Commands.AllUis(this);
            foreach (var u in all) { u.NewChat(); u.HistClose(); }   // NewChat -> KillLive: agyLive rỗng trong tiến trình này
            int busy, brain; string warn;
            int n = History.DeleteAll(dir, ClaudeProfileDir(), Prov.CodexHome(Home), out busy, out brain, out warn);
            foreach (var u in all) u.HistForget();
            Note("Đã xoá " + n + "; " + busy + " tệp đang dùng ở AutoCAD khác." + (brain > 0 ? " Kèm " + brain + " mục phiên của Claude / Codex." : ""), HorizontalAlignment.Left);
            DelTail(warn, true);
        }

        // D14: ≤ 20 hội thoại mới nhất trừ hiện tại: "dd/MM HH:mm · <40 ký tự đầu của u đầu tiên (SafeName)> · N tin". Chỉ đọc tệp
        internal List<KeyValuePair<int, string>> OldConvs()
        {
            var res = new List<KeyValuePair<int, string>>();
            try
            {
                int cur;
                lock (histGate) { if (!histOn || histKey == null) return res; cur = histConv; }
                HistLoad l = History.Load(histDir, histKey);
                foreach (int c in l.All.Select(r => r.C).Distinct().Where(c => c != cur).OrderByDescending(c => c).ToList())
                {
                    var recs = l.All.Where(r => r.C == c).ToList();
                    int n = recs.Count(r => r.T == "u" || r.T == "a");
                    if (n == 0) continue;
                    HRec first = recs.FirstOrDefault(r => r.T == "u");
                    string head = first == null ? "" : Attach.SafeName(first.Text ?? "");
                    if (head.Length > 40) head = head.Substring(0, 40);
                    DateTime? ts = recs[0].Ts;
                    res.Add(new KeyValuePair<int, string>(c, (ts.HasValue ? ts.Value.ToLocalTime().ToString("dd/MM HH:mm", CultureInfo.InvariantCulture) : "??/?? ??:??") + " · " + head + " · " + n + " tin"));
                    if (res.Count >= 20) break;
                }
            }
            catch (Exception) { }
            return res;
        }

        // Neo menu vào nút bấm: mép PHẢI menu trùng mép phải nút (palette dựa vào mép phải màn hình: Placement=Bottom canh mép trái, menu rộng bị WPF đẩy trái sang vùng bản vẽ).
        // Chỉ dùng kích thước do callback đưa (cùng đơn vị, không lệ thuộc DPI). maxW > 0: trần rộng (DIP) để chữ dài không nới menu
        internal static void AnchorMenu(ContextMenu m, FrameworkElement target, bool above, double maxW)
        {
            m.PlacementTarget = target;
            m.Placement = System.Windows.Controls.Primitives.PlacementMode.Custom;
            m.CustomPopupPlacementCallback = (popup, tgt, off) => new[] { new System.Windows.Controls.Primitives.CustomPopupPlacement(new Point(tgt.Width - popup.Width, above ? -popup.Height : tgt.Height), System.Windows.Controls.Primitives.PopupPrimaryAxis.Horizontal) };
            if (maxW > 0) m.MaxWidth = maxW;
        }

        // D14: danh sách hội thoại cũ là ContextMenu phẳng riêng (DarkMenuItem không có Popup nên không làm submenu được). Dùng cho mục menu và nút HistBtn
        void ShowOldChats(FrameworkElement target)
        {
            string why = null;
            List<KeyValuePair<int, string>> list = null;
            lock (histGate) { if (!histOn || histKey == null) why = "Bản vẽ chưa lưu (hoặc lịch sử đang tắt) nên chưa có hội thoại cũ."; }
            if (why == null) { list = OldConvs(); if (list.Count == 0) why = "Chưa có hội thoại cũ của bản vẽ này."; }
            if (why != null) { Note(why, HorizontalAlignment.Left); return; }
            oldMenu = new ContextMenu { Style = (Style)Page.FindResource("DarkMenu"), ItemContainerStyle = (Style)Page.FindResource("DarkMenuItem") };
            AnchorMenu(oldMenu, target, ReferenceEquals(target, Page.FindName("HistBtn")), Page.ActualWidth - 8);   // ⟲ ở hàng nút DƯỚI palette: mở LÊN trên nút; "Quản lý ▾" ở trên: mở xuống
            foreach (var kv in list)
            {
                int c = kv.Key;
                var mi = new MenuItem { Header = new TextBlock { Text = kv.Value, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = kv.Value } };   // TextBlock: "_" trong chữ không thành phím tắt
                mi.Click += (s, e) => Guard(() => ViewOldConv(c));
                oldMenu.Items.Add(mi);
            }
            oldMenu.Closed += (s, e) => Guard(LeaveSoon);
            oldMenu.IsOpen = true;
        }

        // D14: thêm vào log một khối CHỈ XEM (TextBox / TextBlock, Opacity 0.7). Không đổi sessionId, không đổi c, không gửi gì cho AI, không ghi gì vào tệp
        internal void ViewOldConv(int c)
        {
            try
            {
                lock (histGate) { if (!histOn || histKey == null || c == histConv) return; }
                var recs = History.Load(histDir, histKey).All.Where(r => r.C == c && (r.T == "u" || r.T == "a" || r.T == "x")).ToList();
                if (recs.Count == 0) { Note("Không đọc được hội thoại cũ này.", HorizontalAlignment.Left); return; }
                int from = recs.Count, chars = 0;
                while (from > 0 && recs.Count - from < History.MaxShowRecs && chars + (recs[from - 1].Text ?? "").Length <= History.MaxShowChars) { from--; chars += (recs[from].Text ?? "").Length; }
                DateTime? ts = recs[0].Ts;
                Note("— Hội thoại cũ " + (ts.HasValue ? ts.Value.ToLocalTime().ToString("dd/MM HH:mm", CultureInfo.InvariantCulture) : "") + " (chỉ xem, AI không nhận) —", HorizontalAlignment.Left);
                if (from > 0) Note("(" + from + " tin cũ hơn không hiện)", HorizontalAlignment.Left);
                for (int i = from; i < recs.Count; i++)
                {
                    UIElement e = HistElement(recs[i]);
                    if (e != null) { e.Opacity = 0.7; Append(e); }
                }
                Note("— Hết —", HorizontalAlignment.Left);
            }
            catch (Exception) { }
        }

        // D8 + D9 (ctor): hiện hội thoại hiện tại (mờ) giữa hai dòng phân cách, nạp sid của bản ghi s cuối; không có gì thì Welcome
        void HistRestore()
        {
            string key = null;
            try { if (docName != null) key = History.Key(docName()); } catch (Exception) { }
            if (docName != null && HistDir() == null) Note("Không bật được lịch sử hội thoại (thư mục lưu không an toàn): hội thoại không được lưu" + (histInitWhy != null ? ": " + histInitWhy : "."), HorizontalAlignment.Left);
            histOn = docName != null && HistDir() != null;
            histKey = histOn ? key : null;
            if (!histOn || key == null) { Welcome(); return; }
            HistLoad l = History.Load(histDir, key);
            if (l.Cur >= 1) { histConv = l.Cur; histConvOpen = true; histConvHasA = l.All.Any(r => r.C == l.Cur && r.T == "a"); }
            string cur = ProviderValue() ?? Prov.Claude, note = null;
            HRec ls = l.All.LastOrDefault(r => r.T == "s" && r.C == l.Cur);
            if (cur == Prov.Gemini || (ls != null && ls.P == Prov.Gemini))
            {   // D9 rev 3.2 (D7 bỏ): Google KHÔNG nối lại phiên qua khởi động lại AutoCAD: không bao giờ nạp sid; có tin cũ thì phiên mới kèm trích
                if (l.All.Any(r => r.C == l.Cur && (r.T == "u" || r.T == "a")))
                {
                    note = "Google bắt đầu phiên mới sau khi mở lại bản vẽ, kèm trích tin cũ (dữ liệu cũ).";
                    recapPending = true;
                }
            }
            else if (ls != null && ls.Sid != null)
            {
                if (ls.P == cur) lock (sessionGate) { sessionId = ls.Sid; sessionProv = ls.P; sidFromDisk = true; }
                else { note = "Lần trước dùng " + Prov.Short(ls.P) + ". Đang dùng " + Prov.Short(cur) + ": AI bắt đầu phiên mới, kèm trích tin cũ (dữ liệu cũ)."; recapPending = true; }
            }
            if (l.Show.Count > 0)
            {
                DateTime? ts = l.Show[l.Show.Count - 1].Ts;
                Note("— Lịch sử lần trước" + (ts.HasValue ? " · " + ts.Value.ToLocalTime().ToString("dd/MM HH:mm", CultureInfo.InvariantCulture) : "") + " —", HorizontalAlignment.Left);
                if (l.Hidden > 0) Note("(" + l.Hidden + " tin cũ hơn không hiện)", HorizontalAlignment.Left);
                foreach (HRec r in l.Show)
                {
                    UIElement e = HistElement(r);
                    if (e != null) { e.Opacity = 0.7; Append(e); }
                }
                Note("— Hết lịch sử —", HorizontalAlignment.Left);
            }
            else Welcome();
            int older = l.All.Where(r => r.C != l.Cur).Select(r => r.C).Distinct().Count();
            if (older > 0) Note("Còn " + older + " hội thoại cũ hơn: Quản lý ▾ → Hội thoại cũ của bản vẽ này", HorizontalAlignment.Left);
            if (note != null) Note(note, HorizontalAlignment.Left);
        }

        UIElement HistElement(HRec r)
        {
            if (r.T == "u")
            {
                var att = new List<Attachment>();
                if (r.Att != null) foreach (HAtt a in r.Att) att.Add(new Attachment { Name = a.N, Kind = a.K, Bytes = a.B, Detail = "Tệp đính kèm cũ: chỉ còn tên, AI không đọc lại được" });   // D6: không ×, không ảnh
                return UserBubble(r.Text ?? "", att, true);   // tin khôi phục từ đĩa: không có Gửi lại (chữ từ đĩa luôn qua ô nhập trước khi gửi)
            }
            if (r.T != "a" && r.T != "x") return null;
            var m = Msg(r.T == "a" ? r.Text ?? "" : r.S == "dung" ? "(đã dừng)" : r.S == "mat_phien" ? "(mất phiên)" : "(lỗi)", r.T == "a" ? null : Red);
            m.Margin = new Thickness(0, 4, 0, 4);
            return m;
        }

        public void NewChat()
        {
            Stop(false, "stopped");
            KillLive();  // trước khi xoá session id: reader của tiến trình cũ không ghi lại được nữa
            dedup.Clear();
            foreach (var c in loading.Values) c.Cancel();  // dừng việc đọc (kill tiến trình .xls)
            loading.Clear();
            pending.Clear();
            RefreshChips();
            SetSession(null, null, "moi");   // D10: s:null r:moi vào hội thoại CŨ, rồi mở hội thoại c+1 (không xoá tệp)
            HistNewConv();
            recapPending = false;            // D12.1: không bao giờ trích sau Mới
            agyNudge = null;
            DeleteAttDir();  // PDF của hội thoại cũ (Codex) không ở lại sau Mới / đổi provider
            log.Children.Clear();
            Welcome();
            status.Text = "Sẵn sàng";
            UpdateLabels();
        }
    }
}
