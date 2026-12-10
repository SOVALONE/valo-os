// valo.exe — the top bar (stage 2 of the move to C#), replaces Zebar's bar.html.
//   valo.exe bar
// Data from Windows directly (clock, battery, sound, network, media, tray icons). Theme, settings, weather, focus timer
// and helper events still live in the Zebar widgets: the dock writes them to %LOCALAPPDATA%\valo\bar-state.json
// (through valo-shell), and the bar sends commands back through bar-inbox.txt (menu, control centre, helper commands).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace Valo {
    // ---------------------------------------------------------------- bridge to the Zebar widgets
    static class BarState {
        static readonly string file = Path.Combine(Paths.Data, "bar-state.json");
        static DateTime stamp;
        public static Dictionary<string, object> S = new Dictionary<string, object>();
        public static int Version;   // the bar and the dock share this class (one process): each keeps the version it has seen
        public static bool Changed(ref int seen) { Load(); if (seen == Version) return false; seen = Version; return true; }
        public static bool Load() {
            try {
                if (!File.Exists(file)) return false;
                DateTime t = File.GetLastWriteTimeUtc(file); if (t == stamp) return false;
                string txt = File.ReadAllText(file, Encoding.UTF8);
                var s = new JavaScriptSerializer { MaxJsonLength = 4 << 20 }.Deserialize<Dictionary<string, object>>(txt);
                if (s == null) return false;
                S = s; stamp = t; Version++; return true;
            } catch { return false; }
        }
        public static object Get(params string[] path) {
            object o = S;
            foreach (string k in path) { var d = o as Dictionary<string, object>; if (d == null || !d.ContainsKey(k)) return null; o = d[k]; }
            return o;
        }
        public static string Str(params string[] path) { object o = Get(path); return o == null ? null : Convert.ToString(o, System.Globalization.CultureInfo.InvariantCulture); }
        public static bool Bool(params string[] path) { object o = Get(path); return o is bool && (bool)o; }
        public static double Num(double def, params string[] path) { object o = Get(path); if (o == null) return def; try { return Convert.ToDouble(o, System.Globalization.CultureInfo.InvariantCulture); } catch { return def; } }
    }
    static class Bridge {
        static readonly string inbox = Path.Combine(Paths.Data, "bar-inbox.txt");
        public static void Send(string cmd, string arg) {
            if (Hub.Active) { Hub.Post(cmd, arg); return; }   // 1.33.0: the hub lives in this process
            string line = new JavaScriptSerializer().Serialize(new Dictionary<string, object> { { "cmd", cmd }, { "arg", arg } });
            for (int i = 0; i < 5; i++) { try { File.AppendAllText(inbox, line + "\n", new UTF8Encoding(false)); return; } catch { Thread.Sleep(30); } }
        }
        public static void Open(string target) { try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); } catch { } }
        public static void Ps(string file, string args) {
            try {
                var si = new ProcessStartInfo("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + Path.Combine(Paths.Pack, file) + "\" " + args) { UseShellExecute = false, CreateNoWindow = true };
                Process.Start(si);
            } catch { }
        }
    }

    // ---------------------------------------------------------------- theme (themes.js values, resolved by the dock)
    class Theme {
        public Color Bg = Css("rgba(30,26,31,.92)"), Solid = Css("#1e1a1f"), Chip = Css("#2a2329"), Hi = Css("#3a2f37"), Accent = Css("#f2a7bb"), Accent2 = Css("#e07a96"),
            Text = Css("#f5e6ea"), Muted = Css("#9c8a93"), Ink = Css("#1e1a1f"), Border = Css("rgba(242,167,187,.25)");
        public float Radius = 12, ChipRadius = 8; public bool Sticky, Glass, Shadow = true; public int Size = 100;
        public static Theme FromState() {
            var t = new Theme();
            Func<string, Color, Color> c = (k, d) => { string v = BarState.Str("vars", k); return v == null ? d : Css(v, d); };
            t.Bg = c("bg", t.Bg); t.Solid = c("solid", t.Solid); t.Chip = c("chip", t.Chip); t.Hi = c("hi", t.Hi); t.Accent = c("accent", t.Accent); t.Accent2 = c("accent2", t.Accent2);
            t.Text = c("text", t.Text); t.Muted = c("muted", t.Muted); t.Ink = c("ink", t.Ink); t.Border = c("border", t.Border);
            t.Radius = Px(BarState.Str("vars", "radius"), 12); t.ChipRadius = Px(BarState.Str("vars", "chipRadius"), 8);
            t.Shadow = BarState.Str("vars", "shadow") != "none";
            t.Sticky = BarState.Bool("theme", "sticky"); t.Glass = BarState.Bool("glass");
            t.Size = (int)BarState.Num(100, "theme", "size"); if (t.Size != 75 && t.Size != 50) t.Size = 100;
            return t;
        }
        static float Px(string s, float d) { if (s == null) return d; float v; return float.TryParse(s.Replace("px", "").Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) ? v : d; }
        public static Color Css(string s) { return Css(s, Color.Magenta); }
        public static Color Css(string s, Color d) {
            try {
                s = s.Trim();
                if (s.StartsWith("#")) {
                    string h = s.Substring(1); if (h.Length == 3) h = "" + h[0] + h[0] + h[1] + h[1] + h[2] + h[2];
                    int v = Convert.ToInt32(h.Substring(0, 6), 16); int a = h.Length >= 8 ? Convert.ToInt32(h.Substring(6, 2), 16) : 255;
                    return Color.FromArgb(a, (v >> 16) & 255, (v >> 8) & 255, v & 255);
                }
                if (s.StartsWith("rgb")) {
                    string[] p = s.Substring(s.IndexOf('(') + 1).TrimEnd(')').Split(',');
                    var ci = System.Globalization.CultureInfo.InvariantCulture;
                    int a = p.Length > 3 ? (int)Math.Round(double.Parse(p[3].Trim(), ci) * 255) : 255;
                    return Color.FromArgb(Math.Max(0, Math.Min(255, a)), int.Parse(p[0].Trim()), int.Parse(p[1].Trim()), int.Parse(p[2].Trim()));
                }
            } catch { }
            return d;
        }
        public static Color Mix(Color a, Color b, float t) { return Color.FromArgb((int)(a.A + (b.A - a.A) * t), (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t)); }
    }

    // ---------------------------------------------------------------- Windows data
    static class Sound {
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorCo { }
        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator { int EnumAudioEndpoints(int f, int s, out IntPtr d); int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device); }
        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice { int Activate(ref Guid iid, int ctx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o); }
        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioEndpointVolume {
            int RegisterControlChangeNotify(IntPtr n); int UnregisterControlChangeNotify(IntPtr n); int GetChannelCount(out uint c);
            int SetMasterVolumeLevel(float db, ref Guid ctx); int SetMasterVolumeLevelScalar(float v, ref Guid ctx);
            int GetMasterVolumeLevel(out float db); int GetMasterVolumeLevelScalar(out float v);
            int SetChannelVolumeLevel(uint ch, float db, ref Guid ctx); int SetChannelVolumeLevelScalar(uint ch, float v, ref Guid ctx);
            int GetChannelVolumeLevel(uint ch, out float db); int GetChannelVolumeLevelScalar(uint ch, out float v);
            int SetMute([MarshalAs(UnmanagedType.Bool)] bool m, ref Guid ctx); int GetMute([MarshalAs(UnmanagedType.Bool)] out bool m);
        }
        static Guid ctx = Guid.Empty;
        static IAudioEndpointVolume Ep() {
            try {
                IMMDevice d; if (((IMMDeviceEnumerator)new MMDeviceEnumeratorCo()).GetDefaultAudioEndpoint(0, 1, out d) != 0 || d == null) return null;
                Guid iid = typeof(IAudioEndpointVolume).GUID; object o; d.Activate(ref iid, 23, IntPtr.Zero, out o);
                return (IAudioEndpointVolume)o;
            } catch { return null; }
        }
        // -1 = no output device
        public static int Get(out bool muted) {
            muted = false; var v = Ep(); if (v == null) return -1;
            float f; v.GetMasterVolumeLevelScalar(out f); v.GetMute(out muted); Marshal.ReleaseComObject(v);
            return (int)Math.Round(f * 100);
        }
        public static void Set(int pct) { var v = Ep(); if (v == null) return; v.SetMasterVolumeLevelScalar(Math.Max(0, Math.Min(100, pct)) / 100f, ref ctx); Marshal.ReleaseComObject(v); }
        public static void Mute(bool m) { var v = Ep(); if (v == null) return; v.SetMute(m, ref ctx); Marshal.ReleaseComObject(v); }
    }

    static class Net {
        [DllImport("wlanapi.dll")] static extern int WlanOpenHandle(uint ver, IntPtr r, out uint neg, out IntPtr h);
        [DllImport("wlanapi.dll")] static extern int WlanCloseHandle(IntPtr h, IntPtr r);
        [DllImport("wlanapi.dll")] static extern int WlanEnumInterfaces(IntPtr h, IntPtr r, out IntPtr list);
        [DllImport("wlanapi.dll")] static extern int WlanQueryInterface(IntPtr h, ref Guid g, int op, IntPtr r, out int size, out IntPtr data, IntPtr type);
        [DllImport("wlanapi.dll")] static extern void WlanFreeMemory(IntPtr p);
        // kind: 0 offline, 1 wifi, 2 ethernet
        public static int Kind; public static string Ssid = ""; public static int Signal = 100;
        public static void Refresh() {
            int kind = 0;
            try {
                foreach (var n in NetworkInterface.GetAllNetworkInterfaces()) {
                    if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback || n.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    var ip = n.GetIPProperties(); if (ip.GatewayAddresses.Count == 0 || ip.GatewayAddresses.All(g => g.Address.ToString() == "0.0.0.0")) continue;
                    string d = (n.Description + " " + n.Name).ToLowerInvariant();
                    if (d.Contains("virtual") || d.Contains("vpn") || d.Contains("tailscale") || d.Contains("radmin") || d.Contains("hyper-v")) continue;
                    if (n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211) { kind = 1; break; }
                    if (kind == 0) kind = 2;
                }
            } catch { }
            if (kind == 1) Wifi();
            Kind = kind;
        }
        static void Wifi() {
            IntPtr h; uint neg; if (WlanOpenHandle(2, IntPtr.Zero, out neg, out h) != 0) return;
            try {
                IntPtr list; if (WlanEnumInterfaces(h, IntPtr.Zero, out list) != 0) return;
                int n = Marshal.ReadInt32(list, 0);
                for (int i = 0; i < n; i++) {
                    IntPtr item = list + 8 + i * 532;   // WLAN_INTERFACE_INFO: GUID + WCHAR[256] + state
                    Guid g = (Guid)Marshal.PtrToStructure(item, typeof(Guid));
                    if (Marshal.ReadInt32(item, 528) != 1) continue;   // wlan_interface_state_connected
                    int size; IntPtr data;
                    if (WlanQueryInterface(h, ref g, 7, IntPtr.Zero, out size, out data, IntPtr.Zero) == 0) {   // current_connection
                        // WLAN_CONNECTION_ATTRIBUTES: state, mode, profile[256 WCHAR], then WLAN_ASSOCIATION_ATTRIBUTES (DOT11_SSID: len + 32 bytes ...)
                        int ao = 4 + 4 + 512; int sl = Marshal.ReadInt32(data, ao);
                        byte[] b = new byte[Math.Min(32, Math.Max(0, sl))]; Marshal.Copy(data + ao + 4, b, 0, b.Length);
                        Ssid = Encoding.UTF8.GetString(b);
                        Signal = Marshal.ReadInt32(data, ao + 4 + 32 + 4 + 6 + 2 + 4 + 4);   // ... bssid[6] + pad, bssType? -> wlanSignalQuality
                        WlanFreeMemory(data);
                    }
                    break;
                }
                WlanFreeMemory(list);
            } finally { WlanCloseHandle(h, IntPtr.Zero); }
        }
    }

    // now playing (Windows media sessions), polled on its own thread
    static class Media {
        public static volatile bool Has, Playing; public static string Title = "", Artist = "", Album = "";
        // timeline (1.33.0, desktop widget): position at the player's last report + track length, seconds
        public static double Pos, Len; public static DateTime PosAt = DateTime.UtcNow;
        public static double Now() { double p = Pos + (Playing ? (DateTime.UtcNow - PosAt).TotalSeconds : 0); return Len > 0 ? Math.Min(p, Len) : p; }
        static Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager mgr;
        static T Wait<T>(Windows.Foundation.IAsyncOperation<T> op) { int i = 0; while (op.Status == Windows.Foundation.AsyncStatus.Started && i++ < 300) Thread.Sleep(10); return op.GetResults(); }
        public static void Start() {
            var t = new Thread(() => {
                while (true) {
                    try {
                        if (mgr == null) mgr = Wait(Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager.RequestAsync());
                        var s = mgr.GetCurrentSession();
                        if (s == null) { Has = false; }
                        else {
                            var p = Wait(s.TryGetMediaPropertiesAsync());
                            Title = p.Title ?? ""; Artist = p.Artist ?? ""; Album = p.AlbumTitle ?? "";
                            Playing = s.GetPlaybackInfo().PlaybackStatus == Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                            try {
                                var tl = s.GetTimelineProperties();
                                Len = (tl.EndTime - tl.StartTime).TotalSeconds; Pos = (tl.Position - tl.StartTime).TotalSeconds; PosAt = tl.LastUpdatedTime.UtcDateTime;
                                if (PosAt > DateTime.UtcNow || PosAt.Year < 2000) PosAt = DateTime.UtcNow;
                            } catch { Len = 0; }
                            Has = Title.Length > 0 || Artist.Length > 0;
                        }
                    } catch { Has = false; mgr = null; }
                    Thread.Sleep(1000);
                }
            });
            t.IsBackground = true; t.Start();
        }
        public static void Do(string what) {
            new Thread(() => {
                try {
                    var s = mgr == null ? null : mgr.GetCurrentSession(); if (s == null) return;
                    if (what == "prev") Wait(s.TrySkipPreviousAsync()); else if (what == "next") Wait(s.TrySkipNextAsync()); else Wait(s.TryTogglePlayPauseAsync());
                } catch { }
            }) { IsBackground = true }.Start();
        }
    }

    // ---------------------------------------------------------------- the bar window
    class Chip {
        public string Id, Glyph, Text, Tip; public Color? GlyphColor, TextColor, Bg; public bool Bold, Icon; public string[] Glyphs;
        public RectangleF R; public RectangleF Prev, Next;
    }

    class BarForm : Form {
        [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, ref Point pt, ref Size sz, IntPtr src, ref Point sp, int key, ref BLEND b, int f);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
        [DllImport("shell32.dll")] static extern uint SHAppBarMessage(uint msg, ref APPBARDATA d);
        [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLEND { public byte Op, Flags, Alpha, Format; }
        [StructLayout(LayoutKind.Sequential)] struct APPBARDATA { public int cbSize; public IntPtr hWnd; public uint cb; public uint edge; public W.RECT rc; public IntPtr lParam; }

        Theme th = new Theme(); float s = 1f; int W_, H_;
        readonly List<Chip> chips = new List<Chip>(); Chip logo, clock, trayToggle; readonly List<KeyValuePair<RectangleF, TrayIcon>> trayRects = new List<KeyValuePair<RectangleF, TrayIcon>>();
        string hover; bool trayOpen, appbar, gameHidden; Point mouse;
        readonly ToolTip tip = new ToolTip { InitialDelay = 500, ReshowDelay = 200, AutoPopDelay = 8000, ShowAlways = true };
        string tipShown = ""; FontFamily ff; uint abMsg;
        int batPct = -1; bool batCharge, batNone; int vol = -1; bool muted; long pomoDone; string pomoPhase;
        string lastSig = ""; int stateSeen = -1;

        public BarForm() {
            Text = "valo bar"; FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; TopMost = true;
            foreach (string n in new[] { "JetBrainsMono Nerd Font", "JetBrainsMono NF", "JetBrainsMonoNL Nerd Font", "Consolas" }) {
                try { ff = new FontFamily(n); break; } catch { }
            }
            abMsg = RegisterWindowMessage("valo-bar-appbar");
        }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessage(string s);
        protected override CreateParams CreateParams {
            get { var cp = base.CreateParams; cp.ExStyle |= 0x80000 | 0x80 | 0x08000000 | 0x8; return cp; }   // LAYERED | TOOLWINDOW | NOACTIVATE | TOPMOST
        }
        protected override bool ShowWithoutActivation { get { return true; } }

        protected override void OnLoad(EventArgs e) {
            base.OnLoad(e);
            BarState.Load(); th = Theme.FromState();
            Place();
            try { TrayHost.Start(); TrayHost.Changed += () => { if (IsHandleCreated) BeginInvoke((Action)Draw); }; } catch (Exception x) { Log.Write("tray: " + x.Message); }
            Media.Start();
            RefreshBattery(); RefreshSound(); Net.Refresh();
            var fast = new System.Windows.Forms.Timer { Interval = 500 };
            fast.Tick += delegate { Tick(); }; fast.Start();
            var slow = new System.Windows.Forms.Timer { Interval = 5000 };
            slow.Tick += delegate { RefreshBattery(); new Thread(() => { Net.Refresh(); }) { IsBackground = true }.Start(); }; slow.Start();
            Draw();
        }

        // window: full width of the primary screen, height of the chosen style
        int LogicalH() { return !th.Sticky ? 44 : th.Size == 75 ? 33 : th.Size == 50 ? 22 : 44; }
        void Place() {
            Rectangle m = Screen.PrimaryScreen.Bounds;
            using (Graphics g = CreateGraphics()) s = g.DpiX / 96f;
            W_ = m.Width; H_ = (int)Math.Round(LogicalH() * s);
            W.SetWindowPos(Handle, new IntPtr(-1), m.Left, m.Top, W_, H_, 0x10);
            AppBar(m);
        }
        // Explorer reserves the strip (maximized windows stay below the bar); without Explorer the kiosk keeper does it
        void AppBar(Rectangle m) {
            var d = new APPBARDATA { cbSize = Marshal.SizeOf(typeof(APPBARDATA)), hWnd = Handle, cb = abMsg, edge = 1 };
            if (!appbar) { SHAppBarMessage(0, ref d); appbar = true; }   // ABM_NEW
            d.rc = new W.RECT { L = m.Left, T = m.Top, R = m.Right, B = m.Top + H_ };
            SHAppBarMessage(2, ref d);   // ABM_QUERYPOS
            d.rc.B = d.rc.T + H_; SHAppBarMessage(3, ref d);   // ABM_SETPOS
            if (d.rc.T != m.Top) W.SetWindowPos(Handle, new IntPtr(-1), m.Left, m.Top, W_, H_, 0x10);
        }
        protected override void WndProc(ref Message msg) {
            if (abMsg != 0 && msg.Msg == (int)abMsg && msg.WParam.ToInt32() == 1) { BeginInvoke((Action)(() => AppBar(Screen.PrimaryScreen.Bounds))); }   // ABN_POSCHANGED
            if (msg.Msg == 0x112 && ((long)msg.WParam & 0xFFF0) == 0xF020) return;   // SC_MINIMIZE: never
            if (msg.Msg == 0x7E || msg.Msg == 0x2E0) BeginInvoke((Action)(() => { Place(); Draw(); }));   // display / DPI change
            base.WndProc(ref msg);
        }
        protected override void OnFormClosing(FormClosingEventArgs e) {
            var d = new APPBARDATA { cbSize = Marshal.SizeOf(typeof(APPBARDATA)), hWnd = Handle }; SHAppBarMessage(1, ref d);   // ABM_REMOVE
            base.OnFormClosing(e);
        }

        void RefreshBattery() {
            var p = SystemInformation.PowerStatus;
            batNone = (p.BatteryChargeStatus & BatteryChargeStatus.NoSystemBattery) != 0 || p.BatteryChargeStatus == BatteryChargeStatus.Unknown;
            batPct = (int)Math.Round(p.BatteryLifePercent * 100); batCharge = p.PowerLineStatus == PowerLineStatus.Online;
        }
        void RefreshSound() { try { vol = Sound.Get(out muted); } catch { vol = -1; } }

        void Tick() {
            if (!gameHidden && W.IsIconic(Handle)) { W.ShowWindow(Handle, 4); Place(); Draw(); }   // somebody minimized all windows: the bar stays
            if (BarState.Changed(ref stateSeen)) {
                var nt = Theme.FromState();
                bool resize = nt.Sticky != th.Sticky || nt.Size != th.Size; th = nt;
                if (resize) Place();
                bool game = BarState.Bool("ev", "game", "on");
                if (game != gameHidden) { gameHidden = game; if (game) Hide(); else { Show(); Place(); } }
            }
            RefreshSound();
            Pomo();
            Draw();
        }

        // focus timer: the bar moves it to the next phase (as bar.html did)
        void Pomo() {
            object p = BarState.Get("pomo"); var d = p as Dictionary<string, object>; if (d == null) { if (pomoPhase != null) { pomoPhase = null; Bridge.Ps("valo-game.ps1", "-Dnd 0"); } return; }
            long end = (long)BarState.Num(0, "pomo", "endAt"); string phase = BarState.Str("pomo", "phase");
            long now = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalMilliseconds;
            if (end <= now && pomoDone != end) {
                pomoDone = end;
                string next = phase == "work" ? "break" : "work";
                int mins = next == "work" ? (int)BarState.Num(25, "pomo", "work") : (int)BarState.Num(5, "pomo", "brk");
                var nd = new Dictionary<string, object>(d); nd["phase"] = next; nd["endAt"] = now + mins * 60000L;
                Bridge.Send("pomo", new JavaScriptSerializer().Serialize(nd));
                Bridge.Ps("valo-toast.ps1", "-Title \"valo.os · фокус\" -Text \"" + (next == "break" ? "Час перерви — " + mins + " хв" : "Перерва закінчилась — фокус " + mins + " хв") + "\"");
            }
            if (phase != pomoPhase) { pomoPhase = phase; Bridge.Ps("valo-game.ps1", "-Dnd " + (phase == "work" ? "1" : "0")); }
        }

        static string G(int cp) { return char.ConvertFromUtf32(cp); }
        static long NowMs() { return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalMilliseconds; }

        // the chips of bar.html, right to left
        List<Chip> Build() {
            var L = new List<Chip>();
            Func<string, Dictionary<string, object>> ev = k => BarState.Get("ev", k) as Dictionary<string, object>;
            Func<string, bool> pref = k => { object o = BarState.Get("prefs", k); return o is bool ? (bool)o : true; };
            // battery
            var bat = new Chip { Id = "bat", Tip = "Центр керування" };
            if (batNone || batPct < 0 || batPct > 100) { bat.Glyph = G(0xF06A5); bat.Text = "мережа"; }
            else {
                int lvl = Math.Max(1, Math.Min(9, (int)Math.Round(batPct / 10.0)));
                bat.Glyph = batCharge ? G(0xF0084) : batPct >= 95 ? G(0xF0079) : G(0xF007A + lvl - 1);
                bat.Text = batPct + "%"; if (!batCharge && batPct <= 15) bat.TextColor = th.Accent2;
            }
            L.Add(bat);
            // sound
            var v = new Chip { Id = "vol", Tip = "Звук: коліщатко — гучність, клік — центр керування, середня кнопка — вимкнути" };
            if (vol < 0) { v.Glyph = G(0xF0581); v.Text = "--"; }
            else { v.Glyph = muted || vol == 0 ? G(0xF0581) : vol < 34 ? G(0xF057F) : vol < 67 ? G(0xF0580) : G(0xF057E); v.Text = muted ? "тихо" : vol + "%"; if (muted) v.GlyphColor = th.Muted; }
            L.Add(v);
            // network
            var n = new Chip { Id = "net", Tip = "Центр керування" };
            if (Net.Kind == 0) { n.Glyph = G(0xF05AA); n.Text = "офлайн"; n.GlyphColor = th.Muted; }
            else if (Net.Kind == 1) { int q = Net.Signal; n.Glyph = q < 25 ? G(0xF091F) : q < 50 ? G(0xF0922) : q < 75 ? G(0xF0925) : G(0xF0928); n.Text = Net.Ssid.Length > 0 ? Net.Ssid : "wi-fi"; }
            else { n.Glyph = G(0xF0200); n.Text = "ethernet"; }
            L.Add(n);
            // tray (drawn separately)
            L.Add(new Chip { Id = "tray", Tip = "Приховані піктограми" });
            // now playing
            if (Media.Has) {
                var m = new Chip { Id = "media", Glyph = G(Media.Playing ? 0xF075A : 0xF03E4), Text = Media.Title + (Media.Artist.Length > 0 ? (Media.Title.Length > 0 ? " · " : "") + Media.Artist : ""), Tip = "Клік — пауза / відтворення, ПКМ — центр керування" };
                if (!Media.Playing) m.GlyphColor = th.Muted;
                L.Add(m);
            }
            // weather
            string wg = BarState.Str("weather", "glyph");
            if (wg != null) L.Add(new Chip { Id = "wx", Glyph = wg, Text = BarState.Str("weather", "temp") + "°", Tip = BarState.Str("weather", "tip") });
            // focus timer
            if (BarState.Get("pomo") is Dictionary<string, object>) {
                long left = (long)BarState.Num(0, "pomo", "endAt") - NowMs(); if (left < 0) left = 0;
                bool brk = BarState.Str("pomo", "phase") == "break";
                L.Add(new Chip { Id = "pomo", Glyph = G(0xF0517), GlyphColor = brk ? (Color?)th.Accent2 : null, Bold = true, Text = (brk ? "перерва " : "") + (left / 60000) + ":" + (left / 1000 % 60).ToString("00"), Tip = "Фокус: клік — зупинити" });
            }
            // keyboard layout
            var lang = ev("lang"); if (lang != null && pref("langChip")) L.Add(new Chip { Id = "lng", Text = Convert.ToString(lang["code"]), Bold = true, Tip = "Мова вводу — клік, щоб змінити" });
            // network speed
            var ns = ev("net");
            if (ns != null && BarState.Bool("prefs", "netChip") && NowMs() - (long)BarState.Num(0, "ev", "net", "ts") < 5000)
                L.Add(new Chip { Id = "netc", Glyph = G(0xF06C0), Text = "↓ " + Rate(BarState.Num(0, "ev", "net", "down")) + "  ↑ " + Rate(BarState.Num(0, "ev", "net", "up")), Tip = "Швидкість мережі" });
            // privacy: mic muted, apps using mic / camera / location
            var gl = new List<string>(); var tips = new List<string>();
            var mic = ev("mic"); if (mic != null && mic.ContainsKey("mute") && mic["mute"] is bool && (bool)mic["mute"]) { gl.Add(G(0xF036D)); tips.Add("Мікрофон вимкнено — клік або Win+Alt+K, щоб увімкнути"); }
            var pr = ev("privacy");
            if (pr != null && pref("privacy")) {
                foreach (var x in new[] { new[] { "mic", "Мікрофон", "983916" }, new[] { "cam", "Камера", "983296" }, new[] { "loc", "Місцезнаходження", "983886" } }) {
                    var a = pr.ContainsKey(x[0]) ? pr[x[0]] as ArrayList : null;
                    if (a != null && a.Count > 0) { gl.Add(G(int.Parse(x[2]))); tips.Add(x[1] + ": " + string.Join(", ", a.Cast<object>().Select(o => Convert.ToString(o)))); }
                }
            }
            if (gl.Count > 0) L.Add(new Chip { Id = "priv", Glyphs = gl.ToArray(), GlyphColor = Theme.Css("#ffb454"), Tip = string.Join("\n", tips) });
            // screen recording
            var rec = ev("rec");
            if (rec != null && rec.ContainsKey("on") && rec["on"] is bool && (bool)rec["on"]) {
                long since = (long)BarState.Num(NowMs(), "ev", "rec", "ts"); long sec = Math.Max(0, (NowMs() - since) / 1000);
                bool blink = DateTime.Now.Millisecond < 500;
                L.Add(new Chip { Id = "recc", Glyph = G(0xF044A), GlyphColor = Color.FromArgb(blink ? 255 : 64, 255, 77, 109), Bg = Theme.Mix(th.Chip, Color.FromArgb(255, 255, 77, 109), .3f), Bold = true, Text = (sec / 60) + ":" + (sec % 60).ToString("00"), Tip = "Запис екрана — клік, щоб зупинити (або Win+Shift+R)" });
            }
            return L;
        }
        static string Rate(double b) { return b > 1048576 ? (b / 1048576).ToString("0.0") + " МБ/с" : b > 1024 ? Math.Round(b / 1024) + " КБ/с" : Math.Round(b) + " Б/с"; }

        // sizes (bar.html: default / .s75 / .s50 — the smaller ones only for the sticky bar)
        float ChipH { get { return P(th.Sticky && th.Size == 75 ? 23 : th.Sticky && th.Size == 50 ? 17 : 26); } }
        float Fs { get { return P(th.Sticky && th.Size == 75 ? 11 : th.Sticky && th.Size == 50 ? 10 : 12); } }
        float Ic { get { return P(th.Sticky && th.Size == 75 ? 13 : th.Sticky && th.Size == 50 ? 11 : 15); } }
        float PadX { get { return P(th.Sticky && th.Size == 75 ? 8 : th.Sticky && th.Size == 50 ? 6 : 10); } }
        float Gap { get { return P(th.Sticky && th.Size == 75 ? 6 : th.Sticky && th.Size == 50 ? 4 : 8); } }
        float ClockFs { get { return P(th.Sticky && th.Size == 75 ? 12 : th.Sticky && th.Size == 50 ? 11 : 13); } }
        float LogoSz { get { return ChipH; } }
        float P(float v) { return v * s; }

        void Draw() {
            if (!IsHandleCreated || W_ <= 0 || H_ <= 0) return;
            List<Chip> L = Build();
            string sig = string.Join("|", L.Select(c => c.Id + c.Glyph + c.Text + (c.GlyphColor.HasValue ? c.GlyphColor.Value.ToArgb().ToString() : "") + (c.Glyphs != null ? string.Join("", c.Glyphs) : ""))) + DateTime.Now.ToString("HH:mm") + hover + trayOpen + th.Accent + th.Bg + th.Sticky + th.Size + TrayHost.Icons.Count + W_ + H_;
            lock (TrayHost.Icons) sig += string.Join(",", TrayHost.Icons.Select(i => i.Key + (i.Image != null ? i.Image.GetHashCode() : 0)));
            if (sig == lastSig) return; lastSig = sig;

            using (var bmp = new Bitmap(W_, H_, System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
            using (var g = Graphics.FromImage(bmp)) {
                g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                // the bar plate
                RectangleF bar = th.Sticky ? new RectangleF(0, 0, W_, H_) : new RectangleF(P(18), P(8), W_ - P(36), P(36) - 1);
                if (th.Sticky) {
                    using (var b = new SolidBrush(th.Bg)) g.FillRectangle(b, bar);
                    using (var pen = new Pen(th.Border, 1)) g.DrawLine(pen, 0, H_ - 0.5f, W_, H_ - 0.5f);
                } else {
                    using (var path = Round(bar, P(th.Radius))) {
                        if (th.Shadow) for (int i = 3; i >= 1; i--) using (var sp = Round(RectangleF.Inflate(bar, i * s, i * s), P(th.Radius) + i * s)) using (var sb = new SolidBrush(Color.FromArgb(14, 0, 0, 0))) g.FillPath(sb, sp);
                        using (var b = new SolidBrush(th.Bg)) g.FillPath(b, path);
                        if (th.Glass) using (var lg = new LinearGradientBrush(bar, Color.FromArgb(40, 255, 255, 255), Color.FromArgb(10, 255, 255, 255), 60f)) g.FillPath(lg, path);
                        using (var pen = new Pen(th.Border, 1)) g.DrawPath(pen, path);
                    }
                }
                float pad = P(th.Sticky ? 14 : 10), cy = bar.Top + bar.Height / 2;
                // logo
                float ls = LogoSz;
                logo = new Chip { Id = "logo", R = new RectangleF(bar.Left + pad, cy - ls / 2, ls, ls), Tip = "valo.os" };
                DrawLogo(g, logo.R, hover == "logo");
                // clock
                using (var fc = new Font(ff, ClockFs, FontStyle.Bold, GraphicsUnit.Pixel)) {
                    string hh = DateTime.Now.ToString("HH"), mm = DateTime.Now.ToString("mm");
                    SizeF a = Measure(g, hh, fc), c = Measure(g, ":", fc), b2 = Measure(g, mm, fc);
                    float x = W_ / 2f - (a.Width + c.Width + b2.Width) / 2;
                    clock = new Chip { Id = "clock", R = new RectangleF(x - P(6), cy - ChipH / 2, a.Width + c.Width + b2.Width + P(12), ChipH), Tip = ClockTip() };
                    DrawText(g, hh, fc, th.Text, x, cy); DrawText(g, ":", fc, th.Accent, x + a.Width, cy); DrawText(g, mm, fc, th.Text, x + a.Width + c.Width, cy);
                }
                // chips, from the right edge
                float right = bar.Right - pad;
                chips.Clear(); trayRects.Clear();
                using (var f = new Font(ff, Fs, FontStyle.Regular, GraphicsUnit.Pixel))
                using (var fb = new Font(ff, Fs, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var fi = new Font(ff, Ic, FontStyle.Regular, GraphicsUnit.Pixel)) {
                    foreach (Chip c in L) {
                        float w = c.Id == "tray" ? TrayWidth() : ChipWidth(g, c, c.Bold ? fb : f, fi);
                        c.R = new RectangleF(right - w, cy - ChipH / 2, w, ChipH);
                        if (c.Id == "tray") DrawTray(g, c.R); else DrawChip(g, c, c.Bold ? fb : f, fi);
                        chips.Add(c);
                        right -= w + Gap;
                    }
                }
                Push(bmp);
            }
        }
        string ClockTip() { string t = BarState.Str("clocksTip"); return (t ?? "") + "\n\nклік — центр керування"; }

        float ChipWidth(Graphics g, Chip c, Font f, Font fi) {
            float w = PadX * 2;
            if (c.Glyphs != null) { foreach (string x in c.Glyphs) w += Measure(g, x, fi).Width; return w + (c.Glyphs.Length - 1) * P(6); }
            if (c.Glyph != null) w += Measure(g, c.Glyph, fi).Width;
            if (!string.IsNullOrEmpty(c.Text)) {
                float tw = Measure(g, c.Text, f).Width;
                if (c.Id == "media") tw = Math.Min(tw, P(200));
                if (c.Id == "netc") tw = Math.Max(tw, P(92));
                w += tw + (c.Glyph != null ? P(6) : 0);
            }
            if (c.Id == "media" && hover != null && hover.StartsWith("media")) w += (Ic + P(6)) * 2 + P(4);
            return w;
        }
        void DrawChip(Graphics g, Chip c, Font f, Font fi) {
            bool hv = hover != null && hover.StartsWith(c.Id);
            using (var path = Round(c.R, P(th.ChipRadius))) using (var b = new SolidBrush(c.Bg ?? (hv ? th.Hi : th.Chip))) g.FillPath(b, path);
            float x = c.R.Left + PadX, cy = c.R.Top + c.R.Height / 2;
            Color gc = c.GlyphColor ?? th.Accent;
            if (c.Glyphs != null) { foreach (string gl in c.Glyphs) { DrawText(g, gl, fi, gc, x, cy); x += Measure(g, gl, fi).Width + P(6); } return; }
            if (c.Glyph != null) { DrawText(g, c.Glyph, fi, gc, x, cy); x += Measure(g, c.Glyph, fi).Width + P(6); }
            if (!string.IsNullOrEmpty(c.Text)) {
                if (c.Id == "media") {
                    float max = P(200); var r = new RectangleF(x, c.R.Top, Math.Min(max, Measure(g, c.Text, f).Width + 2), c.R.Height);
                    using (var sf = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter, LineAlignment = StringAlignment.Center })
                    using (var b = new SolidBrush(th.Text)) g.DrawString(c.Text, f, b, r, sf);
                    x += r.Width;
                    if (hover != null && hover.StartsWith("media")) {
                        x += P(4);
                        c.Prev = new RectangleF(x, cy - Ic / 2 - P(2), Ic + P(6), Ic + P(4)); c.Next = new RectangleF(x + Ic + P(6), c.Prev.Top, Ic + P(6), Ic + P(4));
                        foreach (var t in new[] { new KeyValuePair<RectangleF, string>(c.Prev, G(0xF04AE)), new KeyValuePair<RectangleF, string>(c.Next, G(0xF04AD)) }) {
                            if (t.Key.Contains(mouse)) using (var p = Round(t.Key, P(4))) using (var hb = new SolidBrush(th.Hi)) g.FillPath(hb, p);
                            DrawText(g, t.Value, fi, th.Accent, t.Key.Left + P(3), cy);
                        }
                    }
                } else DrawText(g, c.Text, f, c.TextColor ?? th.Text, c.Id == "netc" ? c.R.Right - PadX - Measure(g, c.Text, f).Width : x, cy);
            }
        }
        float TrayWidth() {
            float w = ChipH;
            if (trayOpen) { int n; lock (TrayHost.Icons) n = TrayHost.Icons.Count(i => !i.Hidden && i.Image != null); if (n > 0) w += n * (Ic + P(1) + P(4)) + P(8); }
            return w;
        }
        void DrawTray(Graphics g, RectangleF r) {
            using (var path = Round(r, P(th.ChipRadius))) using (var b = new SolidBrush(th.Chip)) g.FillPath(b, path);
            trayToggle = new Chip { Id = "tray", R = new RectangleF(r.Right - ChipH, r.Top, ChipH, ChipH), Tip = "Приховані піктограми" };
            if (hover == "tray") using (var p = Round(trayToggle.R, P(th.ChipRadius))) using (var hb = new SolidBrush(th.Hi)) g.FillPath(hb, p);
            using (var fi = new Font(ff, Ic, FontStyle.Regular, GraphicsUnit.Pixel)) {
                string chev = G(trayOpen ? 0xF0142 : 0xF0141);
                SizeF cs = Measure(g, chev, fi); DrawText(g, chev, fi, th.Accent, trayToggle.R.Left + (ChipH - cs.Width) / 2, trayToggle.R.Top + ChipH / 2);
            }
            if (!trayOpen) return;
            float x = r.Left + P(6), sz = Ic + P(1);
            List<TrayIcon> icons; lock (TrayHost.Icons) icons = TrayHost.Icons.Where(i => !i.Hidden && i.Image != null).ToList();
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            foreach (var t in icons) {
                var ir = new RectangleF(x, r.Top + (r.Height - sz) / 2, sz, sz);
                if (hover == "ti:" + t.Key) using (var p = Round(RectangleF.Inflate(ir, P(1), P(1)), P(4))) using (var hb = new SolidBrush(th.Hi)) g.FillPath(hb, p);
                try { g.DrawImage(t.Image, ir); } catch { }
                trayRects.Add(new KeyValuePair<RectangleF, TrayIcon>(ir, t));
                x += sz + P(4);
            }
        }

        void DrawLogo(Graphics g, RectangleF r, bool hv) {
            if (hv) r = RectangleF.Inflate(r, r.Width * .03f, r.Height * .03f);
            using (var p = Round(r, Math.Min(P(th.ChipRadius) - 1, P(7)))) using (var b = new SolidBrush(th.Accent)) g.FillPath(b, p);
            // the valo mark: three blades + three-leaf knot (logo.svg, viewBox -118 -150 236 236)
            var st = g.Save();
            float k = (r.Width * 23f / 26f) / 236f;
            g.TranslateTransform(r.Left + r.Width / 2, r.Top + r.Height / 2 + 32 * k); g.ScaleTransform(k, k);
            using (var ink = new SolidBrush(th.Ink)) using (var acc = new Pen(th.Accent, 3.5f)) {
                for (int i = 0; i < 3; i++) {
                    var bp = new GraphicsPath();
                    bp.AddBezier(0, -130, 1, -62, 3, -38, 23, -23); bp.AddBezier(23, -23, 17, -27, 12, -29, 9, -29);
                    bp.AddBezier(9, -29, 4, -29, 1, -26, 0, -23); bp.AddBezier(0, -23, -1, -26, -4, -29, -9, -29);
                    bp.AddBezier(-9, -29, -12, -29, -17, -27, -23, -23); bp.AddBezier(-23, -23, -3, -38, -1, -62, 0, -130); bp.CloseFigure();
                    using (var mtx = new Matrix()) { mtx.Rotate(120 * i); bp.Transform(mtx); }
                    g.FillPath(ink, bp); bp.Dispose();
                }
                var knot = new[] { new PointF(0, 12), new PointF(10.4f, -6), new PointF(-10.4f, -6) };
                foreach (var c in knot) g.DrawEllipse(acc, c.X - 12.5f, c.Y - 12.5f, 25, 25);
                foreach (var c in knot) g.FillEllipse(ink, c.X - 12.5f, c.Y - 12.5f, 25, 25);
                using (var ln = new Pen(th.Accent, 3f) { StartCap = LineCap.Round, EndCap = LineCap.Round }) { g.DrawLine(ln, 0, 0, 0, -14); g.DrawLine(ln, 0, 0, 12.1f, 7); g.DrawLine(ln, 0, 0, -12.1f, 7); }
            }
            g.Restore(st);
        }

        static void Cc(string mode) { if (!ValoCc.Toggle(mode)) Bridge.Send("cc", null); }
        internal static GraphicsPath Round(RectangleF r, float rad) {
            var p = new GraphicsPath(); float d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
            if (d <= 0.5f) { p.AddRectangle(r); return p; }
            p.AddArc(r.Left, r.Top, d, d, 180, 90); p.AddArc(r.Right - d, r.Top, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90); p.CloseFigure();
            return p;
        }
        static readonly StringFormat SF = (StringFormat)StringFormat.GenericTypographic.Clone();
        internal static SizeF Measure(Graphics g, string t, Font f) { SF.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces; return g.MeasureString(t, f, 10000, SF); }
        internal static void DrawText(Graphics g, string t, Font f, Color c, float x, float cy) {
            SizeF sz = Measure(g, t, f);
            using (var b = new SolidBrush(c)) g.DrawString(t, f, b, x, cy - sz.Height / 2, SF);
        }

        void Push(Bitmap bmp) {
            IntPtr sdc = GetDC(IntPtr.Zero), mdc = CreateCompatibleDC(sdc), hb = bmp.GetHbitmap(Color.FromArgb(0)), old = SelectObject(mdc, hb);
            var sz = new Size(bmp.Width, bmp.Height); var src = new Point(0, 0); var dst = new Point(Left, Top);
            var bl = new BLEND { Op = 0, Flags = 0, Alpha = 255, Format = 1 };
            UpdateLayeredWindow(Handle, sdc, ref dst, ref sz, mdc, ref src, 0, ref bl, 2);
            SelectObject(mdc, old); DeleteObject(hb); DeleteDC(mdc); ReleaseDC(IntPtr.Zero, sdc);
        }

        // ---------- mouse
        string HitTest(Point p) {
            if (logo != null && logo.R.Contains(p)) return "logo";
            if (clock != null && clock.R.Contains(p)) return "clock";
            foreach (var t in trayRects) if (RectangleF.Inflate(t.Key, P(2), P(2)).Contains(p)) return "ti:" + t.Value.Key;
            if (trayToggle != null && trayToggle.R.Contains(p)) return "tray";
            foreach (var c in chips) if (c.R.Contains(p)) { if (c.Id == "media") return c.Prev.Contains(p) ? "mediaPrev" : c.Next.Contains(p) ? "mediaNext" : "media"; return c.Id; }
            return null;
        }
        protected override void OnMouseMove(MouseEventArgs e) {
            mouse = e.Location; string h = HitTest(e.Location);
            if (h != hover) { hover = h; Cursor = h != null ? Cursors.Hand : Cursors.Default; Draw(); ShowTip(); }
        }
        protected override void OnMouseLeave(EventArgs e) { hover = null; tip.Hide(this); tipShown = ""; Draw(); }
        void ShowTip() {
            string t = null;
            if (hover == "logo") t = "valo.os"; else if (hover == "clock") t = clock.Tip;
            else if (hover != null && hover.StartsWith("ti:")) { var ti = trayRects.FirstOrDefault(x => "ti:" + x.Value.Key == hover).Value; if (ti != null) t = ti.Tip; }
            else if (hover == "tray") t = "Приховані піктограми";
            else if (hover != null) { var c = chips.FirstOrDefault(x => hover.StartsWith(x.Id)); if (c != null) t = c.Tip; }
            if (string.IsNullOrEmpty(t)) { tip.Hide(this); tipShown = ""; return; }
            if (t == tipShown) return; tipShown = t;
            tip.Show(t, this, mouse.X, H_ + 4, 6000);
        }
        protected override void OnMouseClick(MouseEventArgs e) {
            string h = HitTest(e.Location); if (h == null) return;
            bool L = e.Button == MouseButtons.Left, R = e.Button == MouseButtons.Right, M = e.Button == MouseButtons.Middle;
            if (h.StartsWith("ti:")) { var ti = trayRects.FirstOrDefault(x => "ti:" + x.Value.Key == h).Value; if (ti != null) TrayHost.Click(ti, e.Button, Cursor.Position, false); return; }
            switch (h) {
                case "logo": if (L) { if (!StartMenu.Toggle("main")) Bridge.Send("menu", null); } else if (R) ValoSettings.Show(null); break;
                case "clock": case "wx": if (L) Cc("day"); break;
                case "net": if (L) Cc("quick"); else if (R) Bridge.Open("ms-availablenetworks:"); break;
                case "bat": if (L) Cc("quick"); else if (R) Bridge.Open("ms-settings:powersleep"); break;
                case "vol": if (L) Cc("quick"); else if (R) Bridge.Open("ms-settings:sound"); else if (M) { bool m; Sound.Get(out m); Sound.Mute(!m); RefreshSound(); Draw(); } break;
                case "media": if (L) Media.Do("toggle"); else if (R) Cc("quick"); break;
                case "mediaPrev": if (L) Media.Do("prev"); break;
                case "mediaNext": if (L) Media.Do("next"); break;
                case "tray": if (L) { trayOpen = !trayOpen; Draw(); } break;
                case "pomo": if (L) Bridge.Send("pomo", null); break;
                case "lng": if (L) Bridge.Send("helper", "nextlang"); break;
                case "recc": if (L) Bridge.Send("helper", "recstop"); break;
                case "priv": if (L) { if (BarState.Bool("ev", "mic", "mute")) Bridge.Send("helper", "mic mute 0"); else Bridge.Open("ms-settings:privacy"); } break;
            }
        }
        protected override void OnMouseDoubleClick(MouseEventArgs e) {
            string h = HitTest(e.Location);
            if (h != null && h.StartsWith("ti:") && e.Button == MouseButtons.Left) { var ti = trayRects.FirstOrDefault(x => "ti:" + x.Value.Key == h).Value; if (ti != null) TrayHost.Click(ti, e.Button, Cursor.Position, true); }
        }
        protected override void OnMouseWheel(MouseEventArgs e) {
            if (HitTest(e.Location) != "vol") return;
            bool m; int v = Sound.Get(out m); if (v < 0) return;
            Sound.Set(v + (e.Delta > 0 ? 5 : -5)); RefreshSound(); Draw();
        }
    }

    static class Bar {
        public static void Run() {
            bool created; var mx = new Mutex(true, "valo-bar", out created);
            if (!created) {   // a restart: the old bar may still be closing — wait for it instead of leaving no bar at all
                try { created = mx.WaitOne(12000); } catch (AbandonedMutexException) { created = true; }
                if (!created) return;
            }
            W.SetProcessDPIAware();
            Application.EnableVisualStyles();
            Log.Write("bar start" + (Dock.Enabled ? " + dock" : ""));
            if (Dock.Enabled) { try { new DockForm().Show(); } catch (Exception e) { Log.Write("dock: " + e); } }   // the C# dock (1.25.0) lives in the bar process
            try { ValoConsole.Init(); } catch (Exception e) { Log.Write("console: " + e); }   // the C# console (1.27.0)
            try { StartMenu.Init(); ValoSettings.Init(); ValoCc.Init(); ValoOverview.Init(); } catch (Exception e) { Log.Write("menu: " + e); }   // the C# start menu (1.26.0)
            try { Hub.Init(); DeskWidgets.Init(); Saver.Init(); } catch (Exception e) { Log.Write("hub: " + e); }   // 1.33.0: valo.exe instead of Zebar's hidden widgets
            Application.Run(new BarForm());
            GC.KeepAlive(mx);
        }
        public static bool Running() { Mutex m; if (Mutex.TryOpenExisting("valo-bar", out m)) { m.Dispose(); return true; } return false; }
        // close the running bar (and dock) and start it again, e.g. after the dock was switched on / off
        public static void Restart() {
            IntPtr bw = W.FindWindowEx(IntPtr.Zero, IntPtr.Zero, null, "valo bar");
            if (bw != IntPtr.Zero) W.PostMessage(bw, 0x10, IntPtr.Zero, IntPtr.Zero);
            for (int i = 0; i < 100 && Running(); i++) Thread.Sleep(100);
            Process.Start(new ProcessStartInfo(Paths.Exe, "bar") { UseShellExecute = true });
        }
        // valo.exe bar install: this bar starts at sign-in instead of Zebar's bar.html (Zebar keeps the other widgets)
        // valo.exe bar remove:  back to Zebar's bar (rollback, uninstall)
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        static readonly string PresetFile = Path.Combine(Paths.Data, "bar-zebar-preset.txt");
        public static string Command(string sub) {
            var js = new JavaScriptSerializer();
            Dictionary<string, object> s = null; ArrayList list = null;
            try { s = js.Deserialize<Dictionary<string, object>>(File.ReadAllText(Paths.ZebarSettings)); list = s["startupConfigs"] as ArrayList; } catch { }
            Dictionary<string, object> zbar = null;
            if (list != null) foreach (object o in list) { var c = o as Dictionary<string, object>; if (c != null && Convert.ToString(c["pack"]) == "quill" && Convert.ToString(c["widget"]) == "bar") { zbar = c; break; } }
            if (sub == "install") {
                using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey)) k.SetValue("valo-core", "\"" + Paths.Exe + "\" bar");
                if (zbar != null) {
                    Directory.CreateDirectory(Paths.Data);
                    File.WriteAllText(PresetFile, Convert.ToString(zbar["preset"]));
                    list.Remove(zbar);
                    File.WriteAllText(Paths.ZebarSettings, js.Serialize(s), new UTF8Encoding(false));
                }
                if (!Running()) Process.Start(new ProcessStartInfo(Paths.Exe, "bar") { UseShellExecute = true });
                return "{\"ok\":true,\"bar\":\"valo.exe\",\"zebarBarRemoved\":" + (zbar != null ? "true" : "false") + "}";
            }
            if (sub == "restart") { Restart(); return "{\"ok\":true}"; }
            if (sub == "remove") {
                using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey)) k.DeleteValue("valo-core", false);
                if (zbar == null && list != null) {
                    string pre = "host"; try { pre = File.ReadAllText(PresetFile).Trim(); } catch { }
                    list.Insert(0, new Dictionary<string, object> { { "pack", "quill" }, { "widget", "bar" }, { "preset", pre == "" ? "host" : pre } });
                    File.WriteAllText(Paths.ZebarSettings, js.Serialize(s), new UTF8Encoding(false));
                }
                IntPtr bw = W.FindWindowEx(IntPtr.Zero, IntPtr.Zero, null, "valo bar");
                if (bw != IntPtr.Zero) W.PostMessage(bw, 0x10, IntPtr.Zero, IntPtr.Zero);   // WM_CLOSE -> the bar process ends
                return "{\"ok\":true,\"bar\":\"zebar\"}";
            }
            return "{\"ok\":true,\"running\":" + (Running() ? "true" : "false") + ",\"zebarBar\":" + (zbar != null ? "true" : "false") + "}";
        }
    }
}
