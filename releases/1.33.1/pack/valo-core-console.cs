// valo.exe — the console (fullscreen game mode for a gamepad or the TV), replaces Zebar's console.html. Runs inside the bar
// process once `valo.exe console install` has switched it on. Opened by Win+Shift+G / the Xbox button / View+Menu (the helper's
// {"type":"console"} through the pipe "valo-dock") and by the start menu.
// Tabs: library (valo-console.ps1: Steam, Epic, GOG, «Ігри valo»), valo games (valo-games.ps1), media apps (valo-media.ps1),
// system. Quick menu (X / Menu), phone gamepads (valo-pad.ps1), interface sounds. Input: XInput gamepads, keyboard, mouse.
// Its own state (hidden games, recently played, sounds) lives in %LOCALAPPDATA%\valo\console.json.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Media;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace Valo {
    // run a pack script hidden, hand its stdout (JSON) to the UI thread
    static class PackPs {
        public static void Run(Control ui, string file, string args, Action<object> done) {
            ThreadPool.QueueUserWorkItem(_ => {
                string o = "";
                try {
                    var si = new ProcessStartInfo("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + Path.Combine(Paths.Pack, file) + "\" " + args) {
                        UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = new UTF8Encoding(false) };
                    using (var p = Process.Start(si)) { o = p.StandardOutput.ReadToEnd(); p.WaitForExit(); }
                } catch (Exception e) { Log.Write("ps " + file + ": " + e.Message); }
                object j = null; try { j = new JavaScriptSerializer { MaxJsonLength = 64 << 20 }.DeserializeObject(o.Trim()); } catch { }
                try { if (ui.IsHandleCreated) ui.BeginInvoke((Action)(() => { if (done != null) done(j); var cf = ui as ConsoleForm; if (cf != null) cf.Kick(); else ui.Invalidate(); })); } catch { }
            });
        }
        public static string Arg(string v) { return "\"" + (v ?? "").Replace("\"", "\\\"") + "\""; }
        public static string S(object d, string k) { var m = d as Dictionary<string, object>; object o; return m != null && m.TryGetValue(k, out o) && o != null ? Convert.ToString(o, CultureInfo.InvariantCulture) : null; }
        public static bool B(object d, string k) { var m = d as Dictionary<string, object>; object o; return m != null && m.TryGetValue(k, out o) && o is bool && (bool)o; }
        public static Image DataImage(string uri) {
            if (string.IsNullOrEmpty(uri)) return null;
            try { int i = uri.IndexOf(','); using (var ms = new MemoryStream(Convert.FromBase64String(i >= 0 ? uri.Substring(i + 1) : uri))) return new Bitmap(Image.FromStream(ms)); } catch { return null; }
        }
    }

    static class XPad {
        [StructLayout(LayoutKind.Sequential)] public struct STATE { public uint Packet; public ushort Buttons; public byte LT, RT; public short LX, LY, RX, RY; }
        [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")] static extern int Get14(int i, out STATE s);
        [DllImport("xinput9_1_0.dll", EntryPoint = "XInputGetState")] static extern int Get91(int i, out STATE s);
        static int ver = 0;
        public static bool Get(int i, out STATE s) {
            s = new STATE();
            try { if (ver <= 1) { ver = 1; return Get14(i, out s) == 0; } } catch { ver = 2; }
            try { return Get91(i, out s) == 0; } catch { return false; }
        }
    }

    class CGame { public string Key, Name, Src; public long Last; public Image Cover, Thumb; public Color? Tint; public bool TintDone; }
    struct FontLease : IDisposable { readonly Font f; public FontLease(Font f) { this.f = f; } public void Dispose() { } public static implicit operator Font(FontLease l) { return l.f; } }
    class CCard { public int Glyph; public string T, S, Act, Live; public Color? C; public bool Danger, Vol; }

    class ConsoleForm : Form {
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

        Theme th = new Theme(); int stateSeen = -1; FontFamily ff; string fontUi = "Segoe UI";
        readonly System.Windows.Forms.Timer frame = new System.Windows.Forms.Timer { Interval = 16 };
        long shownAt, animUntil, lastPaint;
        public void Kick(int ms = 450) { long u = Environment.TickCount + ms; if (u > animUntil) animUntil = u; if (Visible) Invalidate(); } string tab = "lib"; static readonly string[] TABS = { "lib", "vg", "media", "sys" };
        static readonly string[] TABN = { "Головна", "Ігри valo", "Медіа", "Система" }; static readonly int[] TABG = { 0xF02DC, 0xF0297, 0xF040A, 0xF0493 };
        // library
        List<CGame> games = new List<CGame>(); List<CGame> view = new List<CGame>(); int sel; bool libLoaded;
        readonly Dictionary<string, Image[]> heroCache = new Dictionary<string, Image[]>(); string bgKey = ""; Image heroLogo; Bitmap logoScaled; Image wall;
        float shelfX, shelfXTo; float[] tileK = new float[0];
        // other tabs
        Dictionary<string, object> vg; int vsel, msel, ssel; Dictionary<string, object> mediaSt = new Dictionary<string, object>();
        bool quick, phone, volEdit, session, mediaSession; int qsel; long launchedAt; object padInfo; List<object> pads = new List<object>(); int padPrev; Image padQr;
        string confirmT, confirmS; Action confirmFn; string toastT; long toastAt; string launchT; Image launchImg; Color launchC; long launchAt = -1;
        // backdrop
        Bitmap bgNow, bgOld; long bgSwap; Color gCol; float pillX, pillW;
        // state file
        static readonly string stFile = Path.Combine(Paths.Data, "console.json");
        List<string> hidden = new List<string>(); Dictionary<string, long> recent = new Dictionary<string, long>(); bool showHidden, sounds = true;
        readonly Random rnd = new Random();
        // input
        readonly Dictionary<string, long> held = new Dictionary<string, long>(); bool padSeen; bool padMode;
        readonly List<KeyValuePair<RectangleF, Action>> clicks = new List<KeyValuePair<RectangleF, Action>>();

        public ConsoleForm() {
            Text = "valo console"; FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; TopMost = true;
            DoubleBuffered = true; KeyPreview = true; BackColor = Color.FromArgb(7, 7, 10); AutoScaleMode = AutoScaleMode.None;
            foreach (string n in new[] { "JetBrainsMono Nerd Font", "JetBrainsMono NF", "Symbols Nerd Font", "Consolas" }) { try { ff = new FontFamily(n); break; } catch { } }
            foreach (string n in new[] { "Segoe UI Variable Display", "Segoe UI" }) { try { using (new FontFamily(n)) { fontUi = n; break; } } catch { } }
            frame.Tick += delegate { PollPad(); if (Visible && (Environment.TickCount < animUntil || Environment.TickCount - lastPaint > 10000)) Invalidate(); };
            LoadSt();
        }
        protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ExStyle |= 0x80; return cp; } }   // TOOLWINDOW
        protected override void WndProc(ref Message m) {
            if (m.Msg == 0x112 && ((long)m.WParam & 0xFFF0) == 0xF020) return;
            base.WndProc(ref m);
        }
        protected override void OnFormClosing(FormClosingEventArgs e) { if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide2(false); } base.OnFormClosing(e); }

        // ---------- state
        void LoadSt() {
            Dictionary<string, object> d = null;
            try { if (File.Exists(stFile)) d = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(stFile)) as Dictionary<string, object>; } catch { }
            if (d == null) { BarState.Load(); d = BarState.Get("console") as Dictionary<string, object>; }   // first run: what console.html kept in localStorage
            if (d == null) return;
            object o;
            if (d.TryGetValue("hidden", out o) && o is IEnumerable) hidden = ((IEnumerable)o).Cast<object>().Select(x => Convert.ToString(x)).ToList();
            if (d.TryGetValue("recent", out o) && o is Dictionary<string, object>) foreach (var kv in (Dictionary<string, object>)o) { try { recent[kv.Key] = Convert.ToInt64(kv.Value); } catch { } }
            showHidden = PackPs.B(d, "showHidden"); sounds = !(d.ContainsKey("sounds") && d["sounds"] is bool && !(bool)d["sounds"]);
        }
        void SaveSt() {
            try {
                Directory.CreateDirectory(Paths.Data);
                File.WriteAllText(stFile, new JavaScriptSerializer().Serialize(new Dictionary<string, object> { { "hidden", hidden }, { "recent", recent }, { "showHidden", showHidden }, { "sounds", sounds } }), new UTF8Encoding(false));
            } catch { }
        }

        // ---------- show / hide
        public void Toggle() { if (Visible) Hide2(false); else Show2(); }
        public void Show2() {
            if (Visible) return;
            if (BarState.Changed(ref stateSeen) || stateSeen < 0) th = Theme.FromState();
            if (!File.Exists(stFile)) LoadSt();   // hidden / recent games from console.html arrive with the hub's state
            Bounds = Screen.PrimaryScreen.Bounds;
            session = false; quick = false; phone = false; confirmFn = null; launchAt = -1; volEdit = false;
            shownAt = Environment.TickCount; Kick(1600);
            Show(); keybd_event(0x12, 0, 0, UIntPtr.Zero); keybd_event(0x12, 0, 2, UIntPtr.Zero); SetForegroundWindow(Handle); Activate();
            frame.Start(); Sfx("open");
            if (wall == null) PackPs.Run(this, "valo-console.ps1", "-Wall", o => { wall = PackPs.DataImage(PackPs.S(o, "img")); if (tab != "lib" || view.Count == 0) SetBg(null, null); });
            SetTab(tab); LoadLib(); if (tab == "vg") LoadVg();
        }
        public void Hide2(bool keepSession) {
            if (!Visible) return;
            if (!keepSession) { session = false; mediaSession = false; }
            quick = false; phone = false; frame.Stop(); Hide();
        }
        public void OnHelper(Dictionary<string, object> m) {
            string type = PackPs.S(m, "type");
            if (type == "media") {
                string c = PackPs.S(m, "closed"); if (c == null) return;
                mediaSt[c] = false;
                if (mediaSession && !Visible) { mediaSession = false; tab = "media"; Show2(); }
            } else if (type == "game" && !PackPs.B(m, "on") && session && !Visible && Environment.TickCount - launchedAt > 8000) Show2();
        }

        // ---------- sounds: short sine sweeps (quiet)
        static readonly Dictionary<string, byte[]> wavs = new Dictionary<string, byte[]>();
        SoundPlayer player;
        void Sfx(string kind) {
            if (!sounds) return;
            try {
                byte[] w;
                if (!wavs.TryGetValue(kind, out w)) {
                    double[] P = kind == "move" ? new[] { 880, 1040, .035, .025 } : kind == "ok" ? new[] { 660, 1320, .09, .05 } : kind == "back" ? new[] { 520, 330, .08, .04 } : kind == "tab" ? new[] { 740, 990, .06, .035 } : new[] { 392, 784, .25, .05 };
                    wavs[kind] = w = Wav(P[0], P[1], P[2], P[3] * 3.2);
                }
                if (player != null) player.Stop();
                player = new SoundPlayer(new MemoryStream(w)); player.Play();
            } catch { }
        }
        static byte[] Wav(double f0, double f1, double dur, double vol) {
            int rate = 44100, n = (int)(rate * (dur + 0.07)); var ms = new MemoryStream(); var bw = new BinaryWriter(ms);
            bw.Write(Encoding.ASCII.GetBytes("RIFF")); bw.Write(36 + n * 2); bw.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); bw.Write(16); bw.Write((short)1); bw.Write((short)1);
            bw.Write(rate); bw.Write(rate * 2); bw.Write((short)2); bw.Write((short)16); bw.Write(Encoding.ASCII.GetBytes("data")); bw.Write(n * 2);
            double ph = 0;
            for (int i = 0; i < n; i++) {
                double t = (double)i / rate, k = Math.Min(1, t / dur), f = f0 * Math.Pow(f1 / f0, k);
                ph += 2 * Math.PI * f / rate;
                double env = t < 0.008 ? t / 0.008 : Math.Exp(-(t - 0.008) * 6 / (dur + 0.06));
                bw.Write((short)(Math.Sin(ph) * env * vol * 32767));
            }
            return ms.ToArray();
        }

        void Toast(string t) { toastT = t; toastAt = Environment.TickCount; Kick(2300); }
        static string Ago(long sec) {
            if (sec <= 0) return "ще не запускали тут";
            long d = (long)Math.Floor((Unix() - sec) / 86400.0);
            return d <= 0 ? "грали сьогодні" : d == 1 ? "грали вчора" : d < 30 ? "грали " + d + " дн. тому" : "грали " + (d / 30) + " міс. тому";
        }
        static long Unix() { return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds; }

        // ---------- library
        void LoadLib() {
            PackPs.Run(this, "valo-console.ps1", "-List", o => {
                var l = (o as Dictionary<string, object>) != null && ((Dictionary<string, object>)o).ContainsKey("games") ? ((Dictionary<string, object>)o)["games"] as object[] : null;
                var old = games.ToDictionary(g => g.Key ?? "", g => g);
                var ng = new List<CGame>();
                if (l != null) foreach (object x in l) {
                    string key = PackPs.S(x, "key"); if (key == null) continue;
                    CGame g; if (!old.TryGetValue(key, out g)) { g = new CGame { Key = key }; string cv = PackPs.S(x, "cover"); g.Cover = PackPs.DataImage(cv); }
                    g.Name = PackPs.S(x, "name") ?? key; g.Src = PackPs.S(x, "src") ?? ""; long last; long.TryParse(PackPs.S(x, "last"), out last); g.Last = last;
                    ng.Add(g);
                }
                games = ng; libLoaded = true; if (tab == "lib") RenderLib(true);
            });
        }
        void RenderLib(bool keepKey) {
            string cur = sel < view.Count ? view[sel].Key : null;
            view = games.Where(g => showHidden || !hidden.Contains(g.Key)).OrderByDescending(g => Math.Max(g.Last, recent.ContainsKey(g.Key) ? recent[g.Key] : 0)).ThenBy(g => g.Name, StringComparer.Create(Smart.UK, true)).ToList();
            if (keepKey && cur != null) { int i = view.FindIndex(g => g.Key == cur); if (i >= 0) sel = i; }
            sel = Math.Max(0, Math.Min(sel, view.Count - 1));
            if (tileK.Length != view.Count) tileK = new float[view.Count];
            bgKey = ""; FocusLib();
        }
        long LastOf(CGame g) { return Math.Max(g.Last, recent.ContainsKey(g.Key) ? recent[g.Key] : 0); }
        void FocusLib() {
            if (view.Count == 0) { SetBg(null, null); gCol = th.Accent; return; }
            var g = view[sel];
            if (bgKey == g.Key) return;
            bgKey = g.Key; string k = g.Key;
            if (!g.TintDone) { g.TintDone = true; g.Tint = TintOf(g.Cover); }
            gCol = g.Tint ?? th.Accent;
            Image[] c;
            if (heroCache.TryGetValue(k, out c)) { logoScaled = null; heroLogo = c[1]; SetBg(c[0] ?? g.Cover, gCol); return; }
            logoScaled = null; heroLogo = null; SetBg(g.Cover, gCol);
            if (k.StartsWith("steam:")) {
                var t = new System.Windows.Forms.Timer { Interval = 160 };
                t.Tick += delegate {
                    t.Stop(); t.Dispose(); if (bgKey != k) return;
                    PackPs.Run(this, "valo-console.ps1", "-Hero " + PackPs.Arg(k), o => {
                        var im = PackPs.DataImage(PackPs.S(o, "img")); var lg = PackPs.DataImage(PackPs.S(o, "logo"));
                        heroCache[k] = new[] { im, lg };
                        if (bgKey == k) { logoScaled = null; heroLogo = lg; if (im != null) SetBg(im, gCol); }
                    });
                };
                t.Start();
            } else heroCache[k] = new Image[] { null, null };
        }
        static Image Thumb(CGame gi, float w, float h) {
            int W2 = Math.Max(1, (int)w), H2 = Math.Max(1, (int)h);
            if (gi.Thumb == null || gi.Thumb.Width != W2) {
                var b = new Bitmap(W2, H2, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(b)) { g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.DrawImage(gi.Cover, 0, 0, W2, H2); }
                gi.Thumb = b;
            }
            return gi.Thumb;
        }
        static Color? TintOf(Image img) {
            if (img == null) return null;
            try {
                using (var b = new Bitmap(24, 24)) {
                    using (var g = Graphics.FromImage(b)) g.DrawImage(img, 0, 0, 24, 24);
                    double best = -1; Color? outc = null;
                    for (int y = 0; y < 24; y++) for (int x = 0; x < 24; x++) {
                        Color c = b.GetPixel(x, y); int mx = Math.Max(c.R, Math.Max(c.G, c.B)), mn = Math.Min(c.R, Math.Min(c.G, c.B));
                        double sc = (mx > 0 ? (mx - mn) / (double)mx : 0) * (mx / 255.0);
                        if (mx > 60 && sc > best) { best = sc; outc = c; }
                    }
                    if (outc == null || best <= .2) return null;
                    Color o = outc.Value; double k = Math.Min(1.4, 235.0 / Math.Max(o.R, Math.Max(o.G, o.B)));
                    return Color.FromArgb(Math.Min(255, (int)(o.R * k)), Math.Min(255, (int)(o.G * k)), Math.Min(255, (int)(o.B * k)));
                }
            } catch { return null; }
        }
        void Play() {
            if (sel >= view.Count) return; var g = view[sel];
            Sfx("ok"); launchT = g.Name; launchImg = g.Cover; launchC = gCol; launchAt = Environment.TickCount;
            recent[g.Key] = Unix(); SaveSt();
            PackPs.Run(this, "valo-console.ps1", "-Launch " + PackPs.Arg(g.Key), o => {
                if (!PackPs.B(o, "ok")) { launchAt = -1; Toast("Не вдалося запустити"); return; }
                session = true; launchedAt = Environment.TickCount;
                var t = new System.Windows.Forms.Timer { Interval = 2600 }; t.Tick += delegate { t.Stop(); t.Dispose(); launchAt = -1; Hide2(true); }; t.Start();
            });
        }
        void ToggleHide() {
            if (sel >= view.Count) return; var g = view[sel]; bool on = hidden.Contains(g.Key);
            if (on) hidden.Remove(g.Key); else hidden.Add(g.Key); SaveSt();
            Toast(on ? "«" + g.Name + "» знову в бібліотеці" : "«" + g.Name + "» сховано (Система → показати сховані)");
            RenderLib(false);
        }

        // ---------- valo games
        void LoadVg() { PackPs.Run(this, "valo-games.ps1", "-List", o => { vg = o as Dictionary<string, object> ?? new Dictionary<string, object>(); }); }
        object[] VgList() { return vg != null && vg.ContainsKey("games") ? vg["games"] as object[] ?? new object[0] : new object[0]; }
        List<string> VgInst() { var a = vg != null && vg.ContainsKey("installed") ? vg["installed"] as object[] : null; return a == null ? new List<string>() : a.Select(x => Convert.ToString(x)).ToList(); }
        void VgAct() {
            var l = VgList(); if (vsel >= l.Length) return; var g = l[vsel];
            string id = PackPs.S(g, "id"), kind = PackPs.S(g, "kind"), name = PackPs.S(g, "name"); bool have = VgInst().Contains(id);
            Sfx("ok");
            if (kind == "link") { PackPs.Run(this, "valo-games.ps1", "-Site " + PackPs.Arg(id), null); Hide2(false); return; }
            if (have) { view = new List<CGame> { new CGame { Key = "valo:" + id, Name = name } }; sel = 0; Play(); RenderLib(false); return; }
            Toast("Завантажую «" + name + "»…");
            PackPs.Run(this, "valo-games.ps1", "-Install " + PackPs.Arg(id), o => {
                if (PackPs.B(o, "ok")) { Toast("Готово: «" + name + "» у бібліотеці"); LoadVg(); LoadLib(); } else Toast("Не вдалося завантажити");
            });
        }

        // ---------- media apps
        static readonly object[][] MEDIA = {
            new object[] { "yt", 0xF05C3, "YouTube", "#ff4040", "Версія для телевізора: стрілки, A — вибрати, B — назад. Увійти можна кодом з телефона." },
            new object[] { "music", 0xF04C7, "Spotify", "#1ed760", "Музика й подкасти: лівий стік — курсор, A — натиснути, правий — прокрутка." },
            new object[] { "netflix", 0xF0746, "Netflix", "#e50914", "Фільми й серіали: лівий стік — курсор, A — натиснути, X — пауза / грати." },
            new object[] { "web", 0xF059F, "Браузер", "#5aa9ff", "Будь-які сайти: стік — курсор, Menu — адреса, Y — клавіатура, LB / RB — вкладки." },
        };
        void LoadMedia() { PackPs.Run(this, "valo-media.ps1", "-Status", o => { var d = o as Dictionary<string, object>; if (d != null) mediaSt = d; }); }
        bool MediaOn(string id) { object o; return mediaSt.TryGetValue(id, out o) && o != null && !(o is bool && !(bool)o) && Convert.ToString(o) != "0"; }
        void MediaAct() {
            var x = MEDIA[msel]; string id = (string)x[0];
            Sfx("ok"); launchT = (string)x[2]; launchImg = null; launchC = Theme.Css((string)x[3]); launchAt = Environment.TickCount;
            PackPs.Run(this, "valo-media.ps1", "-Open " + id, o => {
                if (!PackPs.B(o, "ok")) { launchAt = -1; Toast(PackPs.S(o, "error") ?? "Не вдалося відкрити"); return; }
                mediaSt[id] = true; mediaSession = true;
                var t = new System.Windows.Forms.Timer { Interval = PackPs.B(o, "again") ? 400 : 1400 }; t.Tick += delegate { t.Stop(); t.Dispose(); launchAt = -1; Hide2(true); }; t.Start();
            });
        }
        void MediaClose() {
            var x = MEDIA[msel]; string id = (string)x[0]; if (!MediaOn(id)) return;
            Sfx("back"); PackPs.Run(this, "valo-media.ps1", "-Close " + id, o => { mediaSt[id] = false; Toast((string)x[2] + " закрито"); });
        }

        // ---------- system + quick menu
        int Vol() { bool m; return Sound.Get(out m); }
        void SetVol(int d) { Sound.Set(Math.Max(0, Math.Min(100, Vol() + d))); Sfx("move"); }
        static ProcessStartInfo Cmd(string f, string a) { return new ProcessStartInfo(f, a) { CreateNoWindow = true, UseShellExecute = false }; }
        void Sleep() { try { Process.Start(Cmd("rundll32.exe", "powrprof.dll,SetSuspendState 0,1,0")); } catch { } }
        List<CCard> SysCards() {
            return new List<CCard> {
                new CCard { Glyph = 0xF057E, T = "Гучність", Vol = true, S = Vol() + "%" + (volEdit ? "  ·  ← → змінити, A — готово" : "  ·  A — змінити") },
                new CCard { Glyph = 0xF0379, T = "На робочий стіл", S = "вийти з консолі" },
                new CCard { Glyph = 0xF0208, T = "Сховані ігри", S = showHidden ? "показуються (A — сховати)" : "не показуються (A — показати)" },
                new CCard { Glyph = 0xF0297, T = "Геймпади з телефона", S = "QR-код: телефон стане геймпадом Xbox" },
                new CCard { Glyph = 0xF0450, T = "Оновити бібліотеку", S = "знайти нові ігри" },
                new CCard { Glyph = 0xF075A, T = "Звуки інтерфейсу", S = sounds ? "увімкнено (A — вимкнути)" : "вимкнено (A — увімкнути)" },
                new CCard { Glyph = 0xF04B2, T = "Сон" },
                new CCard { Glyph = 0xF0709, T = "Перезавантажити", Danger = true },
                new CCard { Glyph = 0xF0425, T = "Вимкнути", Danger = true },
            };
        }
        void SysAct() {
            Sfx("ok");
            switch (ssel) {
                case 0: volEdit = !volEdit; break;
                case 1: Hide2(false); break;
                case 2: showHidden = !showHidden; SaveSt(); RenderLib(false); break;
                case 3: OpenPad(); break;
                case 4: Toast("Шукаю ігри…"); LoadLib(); break;
                case 5: sounds = !sounds; SaveSt(); Sfx("ok"); break;
                case 6: Ask("Сон", "Перевести ПК у сон?", Sleep); break;
                case 7: Ask("Перезавантажити", "Перезавантажити ПК?", () => { try { Process.Start(Cmd("shutdown.exe", "/r /t 0")); } catch { } }); break;
                case 8: Ask("Вимкнути", "Вимкнути ПК?", () => { try { Process.Start(Cmd("shutdown.exe", "/s /t 0")); } catch { } }); break;
            }
        }
        void Ask(string t, string s, Action fn) { confirmT = t; confirmS = s; confirmFn = fn; }
        static readonly object[][] QUICK = {
            new object[] { 0xF057E, "Гучність" }, new object[] { 0xF040A, "Музика: пауза / грати" }, new object[] { 0xF04AD, "Наступна пісня" },
            new object[] { 0xF0297, "Геймпад з телефона" }, new object[] { 0xF0379, "На робочий стіл" }, new object[] { 0xF04B2, "Сон" }, new object[] { 0xF0425, "Вимкнути" },
        };
        void QuickAct() {
            Sfx("ok");
            switch (qsel) {
                case 1: Media.Do("toggle"); break;
                case 2: Media.Do("next"); break;
                case 3: quick = false; OpenPad(); break;
                case 4: quick = false; Hide2(false); break;
                case 5: Ask("Сон", "Перевести ПК у сон?", Sleep); break;
                case 6: Ask("Вимкнути", "Вимкнути ПК?", () => { try { Process.Start(Cmd("shutdown.exe", "/s /t 0")); } catch { } }); break;
            }
        }

        // ---------- phone gamepads
        System.Windows.Forms.Timer padTimer;
        void OpenPad() {
            phone = true; padInfo = null; padQr = null; pads = new List<object>(); padPrev = 0; Sfx("open");
            PackPs.Run(this, "valo-pad.ps1", "-Start", o => {
                if (!phone) return; padInfo = o ?? new Dictionary<string, object>();
                string qr = PackPs.S(o, "qr"); if (qr != null) padQr = PackPs.DataImage(qr);
                PollPads();
            });
        }
        void PollPads() {
            if (!phone) return;
            PackPs.Run(this, "valo-pad.ps1", "-Status", o => {
                if (!phone) return;
                var l = (o as Dictionary<string, object>) != null && ((Dictionary<string, object>)o).ContainsKey("pads") ? ((Dictionary<string, object>)o)["pads"] as object[] : null;
                pads = l == null ? new List<object>() : l.ToList();
                if (pads.Count > padPrev) { Sfx("ok"); var p = pads.FirstOrDefault(x => PackPs.S(x, "slot") == pads.Count.ToString()); Toast((PackPs.S(p, "name") ?? "Телефон") + " під’єднано"); }
                padPrev = pads.Count;
                if (padTimer == null) { padTimer = new System.Windows.Forms.Timer { Interval = 1500 }; padTimer.Tick += delegate { padTimer.Stop(); PollPads(); }; }
                padTimer.Start();
            });
        }
        void ClosePad() { phone = false; if (padTimer != null) padTimer.Stop(); Sfx("back"); }

        // ---------- tabs + input
        void SetTab(string t) {
            tab = t;
            if (t == "lib") RenderLib(true);
            else { bgKey = ""; gCol = th.Accent; SetBg(null, null); if (t == "vg" && vg == null) LoadVg(); if (t == "media") LoadMedia(); }
        }
        void Act(string a) {
            if (!Visible) return;
            Kick(launchAt >= 0 ? 3000 : 600);
            if (confirmFn != null) {
                if (a == "a") { Sfx("ok"); var f = confirmFn; confirmFn = null; f(); }
                else if (a == "b") { Sfx("back"); confirmFn = null; }
                return;
            }
            if (phone) { if (a == "a" || a == "b" || a == "x" || a == "menu") ClosePad(); return; }
            if (quick) {
                if (a == "b" || a == "x" || a == "menu") { quick = false; Sfx("back"); }
                else if (a == "up" && qsel > 0) { qsel--; Sfx("move"); }
                else if (a == "down" && qsel < QUICK.Length - 1) { qsel++; Sfx("move"); }
                else if ((a == "left" || a == "right") && qsel == 0) SetVol(a == "left" ? -5 : 5);
                else if (a == "a") QuickAct();
                return;
            }
            if (a == "x" || a == "menu") { quick = true; qsel = 0; Sfx("open"); return; }
            if (a == "lb" || a == "rb") { int i = Array.IndexOf(TABS, tab); Sfx("tab"); SetTab(TABS[(i + (a == "rb" ? 1 : TABS.Length - 1)) % TABS.Length]); return; }
            if (a == "b" && volEdit) { volEdit = false; Sfx("back"); return; }
            if (a == "b") { Sfx("back"); if (tab != "lib") SetTab("lib"); else Hide2(false); return; }
            if (tab == "lib") {
                if (a == "left" && sel > 0) { sel--; Sfx("move"); FocusLib(); }
                else if (a == "right" && sel < view.Count - 1) { sel++; Sfx("move"); FocusLib(); }
                else if (a == "a") Play();
                else if (a == "y") { Sfx("ok"); ToggleHide(); }
                return;
            }
            if (tab == "sys" && volEdit) { if (a == "left" || a == "right") SetVol(a == "left" ? -5 : 5); else if (a == "a") volEdit = false; return; }
            int n = tab == "vg" ? VgList().Length : tab == "media" ? MEDIA.Length : SysCards().Count;
            int cols = tab == "media" ? 4 : GridCols(); int cur = tab == "vg" ? vsel : tab == "media" ? msel : ssel, i0 = cur;
            if (a == "left") cur--; else if (a == "right") cur++; else if (a == "up") cur -= cols; else if (a == "down") cur += cols;
            else if (a == "a") { if (tab == "vg") VgAct(); else if (tab == "media") MediaAct(); else SysAct(); return; }
            else if (a == "y") { if (tab == "media") MediaClose(); return; }
            cur = Math.Max(0, Math.Min(n - 1, cur)); if (cur != i0) Sfx("move");
            if (tab == "vg") vsel = cur; else if (tab == "media") msel = cur; else ssel = cur;
        }
        int GridCols() { float w = Width - VW(8.8f) + VW(4); return Math.Max(1, (int)Math.Round(w / (VH(36)))); }
        protected override bool ProcessCmdKey(ref Message msg, Keys k) {
            string a = null;
            switch (k & Keys.KeyCode) {
                case Keys.Left: a = "left"; break; case Keys.Right: a = "right"; break; case Keys.Up: a = "up"; break; case Keys.Down: a = "down"; break;
                case Keys.Enter: case Keys.Space: a = "a"; break; case Keys.Escape: case Keys.Back: a = "b"; break;
                case Keys.Y: a = "y"; break; case Keys.X: case Keys.Tab: a = "x"; break;
                case Keys.Q: case Keys.PageUp: a = "lb"; break; case Keys.E: case Keys.PageDown: a = "rb"; break;
            }
            if (a != null && (k & (Keys.Control | Keys.Alt)) == 0) { padMode = false; Act(a); return true; }
            return base.ProcessCmdKey(ref msg, k);
        }
        void PollPad() {
            var state = new HashSet<string>(); bool any = false;
            for (int i = 0; i < 4; i++) {
                XPad.STATE s; if (!XPad.Get(i, out s)) continue; any = true;
                ushort b = s.Buttons;
                if ((b & 0x1000) != 0) state.Add("a"); if ((b & 0x2000) != 0) state.Add("b"); if ((b & 0x4000) != 0) state.Add("x"); if ((b & 0x8000) != 0) state.Add("y");
                if ((b & 0x0100) != 0) state.Add("lb"); if ((b & 0x0200) != 0) state.Add("rb"); if ((b & 0x0010) != 0 && (b & 0x0020) == 0) state.Add("menu");
                if ((b & 1) != 0 || s.LY > 18000) state.Add("up"); if ((b & 2) != 0 || s.LY < -18000) state.Add("down");
                if ((b & 4) != 0 || s.LX < -18000) state.Add("left"); if ((b & 8) != 0 || s.LX > 18000) state.Add("right");
            }
            padSeen = any;
            if (!Visible || !ContainsFocus) { held.Clear(); return; }
            long now = Environment.TickCount;
            foreach (string a in state) {
                long t;
                if (!held.TryGetValue(a, out t)) { held[a] = now + 380; padMode = true; Act(a); }
                else if ((a == "left" || a == "right" || a == "up" || a == "down") && now > t) { held[a] = now + 110; Act(a); }
            }
            foreach (string a in held.Keys.ToList()) if (!state.Contains(a)) held.Remove(a);
        }
        protected override void OnMouseMove(MouseEventArgs e) { if (padMode) { padMode = false; } }
        protected override void OnMouseClick(MouseEventArgs e) {
            if (e.Button != MouseButtons.Left) return;
            Kick();
            for (int i = clicks.Count - 1; i >= 0; i--) if (clicks[i].Key.Contains(e.Location)) { clicks[i].Value(); return; }
        }
        protected override void OnMouseWheel(MouseEventArgs e) { Kick(); if (tab == "lib") Act(e.Delta > 0 ? "left" : "right"); }

        // ---------- backdrop: game art + tint + darkening gradients, composed once per game
        void SetBg(Image img, Color? tint) {
            Kick(800);
            if (img == null) img = wall;
            var b = new Bitmap(Math.Max(1, Width), Math.Max(1, Height), PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(b)) {
                g.Clear(Color.FromArgb(7, 7, 10)); g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                if (img != null) {
                    float sc = Math.Max(b.Width / (float)img.Width, b.Height / (float)img.Height) * 1.04f, dw = img.Width * sc, dh = img.Height * sc;
                    g.DrawImage(img, (b.Width - dw) / 2, (b.Height - dh) * 0.3f, dw, dh);
                }
                Color tc = tint ?? th.Accent;
                using (var p = new GraphicsPath()) {
                    var er = new RectangleF(b.Width * 0.85f - b.Width * 0.8f, b.Height * 0.1f - b.Height * 0.7f, b.Width * 1.6f, b.Height * 1.4f); p.AddEllipse(er);
                    using (var pb = new PathGradientBrush(p) { CenterColor = Color.FromArgb(66, tc), SurroundColors = new[] { Color.FromArgb(0, tc) } }) g.FillRectangle(pb, 0, 0, b.Width, b.Height);
                }
                using (var lg = new LinearGradientBrush(new Rectangle(0, 0, b.Width, b.Height), Color.Black, Color.Black, 0f)) {
                    var cb = new ColorBlend { Positions = new[] { 0f, .34f, .68f, 1f }, Colors = new[] { Color.FromArgb(245, 7, 7, 10), Color.FromArgb(199, 7, 7, 10), Color.FromArgb(64, 7, 7, 10), Color.FromArgb(25, 7, 7, 10) } };
                    lg.InterpolationColors = cb; g.FillRectangle(lg, 0, 0, b.Width, b.Height);
                }
                using (var lg = new LinearGradientBrush(new Rectangle(0, 0, b.Width, b.Height), Color.Black, Color.Black, 270f)) {
                    var cb = new ColorBlend { Positions = new[] { 0f, .06f, .4f, .72f, 1f }, Colors = new[] { Color.FromArgb(250, 7, 7, 10), Color.FromArgb(250, 7, 7, 10), Color.FromArgb(140, 7, 7, 10), Color.FromArgb(0, 7, 7, 10), Color.FromArgb(0, 7, 7, 10) } };
                    lg.InterpolationColors = cb; g.FillRectangle(lg, 0, 0, b.Width, b.Height);
                }
            }
            if (bgOld != null) bgOld.Dispose();
            bgOld = bgNow; bgNow = b; bgSwap = Environment.TickCount;
        }

        // ---------- drawing
        float VH(float v) { return Height * v / 100f; }
        float VW(float v) { return Width * v / 100f; }
        readonly Dictionary<string, Font> fonts = new Dictionary<string, Font>();
        FontLease UF(float vh, FontStyle st = FontStyle.Regular) { return Fnt(fontUi, null, vh, st); }
        FontLease GF(float vh) { return Fnt(null, ff, vh, FontStyle.Regular); }
        FontLease Fnt(string name, FontFamily fam, float vh, FontStyle st) {
            float px = Math.Max(1, (float)Math.Round(VH(vh) * 2) / 2); string key = (name ?? "nf") + px + st; Font f;
            if (!fonts.TryGetValue(key, out f)) fonts[key] = f = fam != null ? new Font(fam, px, st, GraphicsUnit.Pixel) : new Font(name, px, st, GraphicsUnit.Pixel);
            return new FontLease(f);
        }
        static string Gl(int cp) { return char.ConvertFromUtf32(cp); }
        static readonly StringFormat SF = (StringFormat)StringFormat.GenericTypographic.Clone();
        static SizeF M(Graphics g, string t, Font f) { SF.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces; return g.MeasureString(t ?? "", f, 100000, SF); }
        static void T(Graphics g, string t, Font f, Color c, float x, float cy) { var sz = M(g, t, f); using (var b = new SolidBrush(c)) g.DrawString(t ?? "", f, b, x, cy - sz.Height / 2, SF); }
        static void TC(Graphics g, string t, Font f, Color c, float cx, float cy) { var sz = M(g, t, f); T(g, t, f, c, cx - sz.Width / 2, cy); }
        static GraphicsPath RR(RectangleF r, float rad) { return BarForm.Round(r, rad); }
        void Fill(Graphics g, RectangleF r, float rad, Color c) { using (var p = RR(r, rad)) using (var b = new SolidBrush(c)) g.FillPath(b, p); }
        void Glass(Graphics g, RectangleF r, float rad) {
            using (var p = RR(r, rad)) {
                using (var b = new SolidBrush(Color.FromArgb(150, 16, 16, 22))) g.FillPath(b, p);
                using (var b = new SolidBrush(Color.FromArgb(19, 255, 255, 255))) g.FillPath(b, p);
                using (var pen = new Pen(Color.FromArgb(41, 255, 255, 255), 1)) g.DrawPath(pen, p);
            }
        }
        static string Fit(Graphics g, string t, Font f, float w) {
            if (t == null) return ""; if (M(g, t, f).Width <= w) return t;
            int lo = 0, hi = t.Length; while (lo < hi) { int mid = (lo + hi + 1) / 2; if (M(g, t.Substring(0, mid) + "…", f).Width <= w) lo = mid; else hi = mid - 1; }
            return t.Substring(0, lo) + "…";
        }
        static float Ease(float t) { t = Math.Max(0, Math.Min(1, t)); return 1 - (float)Math.Pow(1 - t, 3); }

        protected override void OnPaint(PaintEventArgs e) {
            var g = e.Graphics; clicks.Clear(); lastPaint = Environment.TickCount;
            g.CompositingQuality = CompositingQuality.HighSpeed;
            g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit; g.InterpolationMode = InterpolationMode.HighQualityBilinear; g.PixelOffsetMode = PixelOffsetMode.Half;
            long now = Environment.TickCount; float since = (now - shownAt) / 1000f;
            if (bgNow == null) SetBg(null, null);
            float fade = Ease((now - bgSwap) / 700f);
            if (bgOld != null && fade < 1) g.DrawImageUnscaled(bgOld, 0, 0);
            if (fade >= 1) { g.CompositingMode = CompositingMode.SourceCopy; g.DrawImageUnscaled(bgNow, 0, 0); g.CompositingMode = CompositingMode.SourceOver; }
            else using (var ia = new ImageAttributes()) { ia.SetColorMatrix(new ColorMatrix { Matrix33 = fade }); g.DrawImage(bgNow, new Rectangle(0, 0, Width, Height), 0, 0, Width, Height, GraphicsUnit.Pixel, ia); }
            Color gc = tab == "lib" ? gCol : th.Accent;
            // boot: the mark assembles, then the UI rises
            if (since < 1.2f) DrawBoot(g, since);
            float k = Ease((since - 0.85f) / 0.5f);
            if (k <= 0) return;
            var st = g.Save(); g.TranslateTransform(0, VH(2) * (1 - k));
            DrawHeader(g, gc);
            if (tab == "lib") DrawLib(g, gc); else DrawGrid(g, gc);
            DrawHints(g);
            g.Restore(st);
            if (quick) DrawQuick(g, gc);
            if (phone) DrawPad(g, gc);
            if (launchAt >= 0) { DrawLaunch(g); animUntil = Math.Max(animUntil, now + 100); }
            if (confirmFn != null) DrawConfirm(g);
            if (toastT != null && now - toastAt < 2200) {
                using (var f = UF(1.9f, FontStyle.Bold)) { var sz = M(g, toastT, f); var r = new RectangleF((Width - sz.Width) / 2 - VW(2), Height - VH(11) - VH(5), sz.Width + VW(4), VH(5)); Glass(g, r, r.Height / 2); TC(g, toastT, f, Color.White, Width / 2f, r.Top + r.Height / 2); }
            }
            if (k < 1) using (var b = new SolidBrush(Color.FromArgb((int)(255 * (1 - k)), 7, 7, 10))) g.FillRectangle(b, 0, 0, Width, Height);
        }
        void Flower(Graphics g, float cx, float cy, float size, Color c, float spin, float scale) {
            var st = g.Save(); g.TranslateTransform(cx, cy); float k = size / 260f * scale; g.ScaleTransform(k, k);
            using (var b = new SolidBrush(c)) {
                for (int i = 0; i < 3; i++) {
                    var s2 = g.Save(); g.RotateTransform(i * 120 + spin);
                    using (var p = new GraphicsPath()) { p.AddBezier(0, -130, 1, -62, 3, -38, 23, -23); p.AddBezier(23, -23, 12, -30, 4, -28, 0, -23); p.AddBezier(0, -23, -4, -28, -12, -30, -23, -23); p.AddBezier(-23, -23, -3, -38, -1, -62, 0, -130); g.FillPath(b, p); }
                    g.Restore(s2);
                }
                foreach (var pt in new[] { new PointF(0, 12), new PointF(10.4f, -6), new PointF(-10.4f, -6) }) g.FillEllipse(b, pt.X - 12.5f, pt.Y - 12.5f, 25, 25);
            }
            g.Restore(st);
        }
        void DrawBoot(Graphics g, float t) {
            int a = (int)(255 * (1 - Ease((t - 0.9f) / 0.3f)));
            using (var b = new SolidBrush(Color.FromArgb(a, 7, 7, 10))) g.FillRectangle(b, 0, 0, Width, Height);
            float k = Ease(t / 0.7f);
            Flower(g, Width / 2f, Height / 2f, VH(13), Color.FromArgb(a, th.Accent), -90 * (1 - k), 0.2f + 0.8f * k);
            float rk = Math.Max(0, Math.Min(1, (t - 0.45f) / 0.7f));
            if (rk > 0 && rk < 1) using (var pen = new Pen(Color.FromArgb((int)(a * 0.9f * (1 - rk)), th.Accent), 2)) { float r = VH(13) * 60 / 260 * (0.6f + 1.8f * rk) * 2; g.DrawEllipse(pen, Width / 2f - r, Height / 2f - r, r * 2, r * 2); }
            float wk = Ease((t - 0.5f) / 0.5f);
            using (var f = UF(2.2f, FontStyle.Regular)) T(g, "V A L O", f, Color.FromArgb((int)(a * 0.8f * wk), 255, 255, 255), Width / 2f - M(g, "V A L O", f).Width / 2, Height / 2f + VH(10));
        }
        void DrawHeader(Graphics g, Color gc) {
            float top = VH(3.6f), left = VW(4.4f), h = VH(6), cy = top + h / 2;
            Flower(g, left + VH(1.9f), cy, VH(3.8f), th.Accent, 0, 1);
            using (var f = UF(2.5f, FontStyle.Bold)) T(g, "valo", f, Color.White, left + VH(3.8f) + VW(.9f), cy - VH(.7f));
            using (var f = UF(1.2f, FontStyle.Bold)) T(g, "К О Н С О Л Ь", f, Color.FromArgb(128, 255, 255, 255), left + VH(3.8f) + VW(.9f), cy + VH(1.3f));
            // nav
            float nx = left + VW(11), nh = VH(5.6f), ny = cy - nh / 2;
            using (var fb = UF(1.9f, FontStyle.Bold)) using (var fg = GF(2.1f)) using (var fk = UF(1.2f, FontStyle.Bold)) {
                float w = VW(1.2f) + M(g, "LB", fk).Width + VW(.6f);
                var widths = TABN.Select((n, i) => VW(3) + M(g, n, fb).Width + VW(.6f) + VH(2.4f)).ToArray();
                float total = w + widths.Sum() + VW(.6f) + M(g, "RB", fk).Width + VW(1.2f);
                Glass(g, new RectangleF(nx, ny, total, nh), nh / 2);
                T(g, "LB", fk, Color.FromArgb(140, 255, 255, 255), nx + VW(.8f), cy); float x = nx + w;
                int ti = Array.IndexOf(TABS, tab);
                float tx = x + widths.Take(ti).Sum(); pillX = pillX == 0 ? tx : pillX + (tx - pillX) * .25f; pillW = pillW == 0 ? widths[ti] : pillW + (widths[ti] - pillW) * .25f;
                for (int i = 0; i < 3; i++) using (var b = new SolidBrush(Color.FromArgb(25 - i * 8, gc))) using (var p = RR(new RectangleF(pillX - i * 3, ny + VH(.5f) - i * 3 + VH(.6f), pillW + i * 6, nh - VH(1) + i * 6), nh / 2)) g.FillPath(b, p);
                Fill(g, new RectangleF(pillX, ny + VH(.5f), pillW, nh - VH(1)), nh / 2, Color.White);
                for (int i = 0; i < TABS.Length; i++) {
                    bool on = i == ti; Color c = on ? Color.FromArgb(11, 11, 14) : Color.FromArgb(158, 255, 255, 255);
                    T(g, Gl(TABG[i]), fg, c, x + VW(1.5f), cy); T(g, TABN[i], fb, c, x + VW(1.5f) + VH(2.4f) + VW(.6f), cy);
                    string tt = TABS[i]; clicks.Add(new KeyValuePair<RectangleF, Action>(new RectangleF(x, ny, widths[i], nh), () => { Sfx("tab"); SetTab(tt); }));
                    x += widths[i];
                }
                T(g, "RB", fk, Color.FromArgb(140, 255, 255, 255), x + VW(.6f), cy);
            }
            // status + close
            float right = Width - VW(4.4f), cs = VH(4.6f);
            var xr = new RectangleF(right - cs, cy - cs / 2, cs, cs);
            Glass(g, xr, cs / 2); using (var f = UF(1.9f)) TC(g, "✕", f, Color.White, xr.Left + cs / 2, cy);
            clicks.Add(new KeyValuePair<RectangleF, Action>(xr, () => Hide2(false)));
            using (var f = UF(1.7f, FontStyle.Bold)) using (var fs = UF(1.7f)) using (var fg = GF(2f)) {
                DateTime d = DateTime.Now; string clock = d.ToString("HH:mm"), date = d.ToString("ddd, d MMM", Smart.UK), vol = Vol() + "%";
                float w = VW(1.4f) * 2 + VH(2) + VW(.45f) + VW(1.4f) + VH(2) + VW(.45f) + M(g, vol, f).Width + VW(1.4f) + M(g, clock, f).Width + VW(.5f) + M(g, date, fs).Width;
                var r = new RectangleF(xr.Left - VW(1) - w, cy - VH(2.6f), w, VH(5.2f)); Glass(g, r, r.Height / 2);
                float x = r.Left + VW(1.4f);
                T(g, Gl(0xF0297), fg, Color.FromArgb(padSeen ? 210 : 90, 255, 255, 255), x, cy); x += VH(2) + VW(.45f) + VW(1.4f);
                T(g, Gl(0xF057E), fg, Color.FromArgb(210, 255, 255, 255), x, cy); x += VH(2) + VW(.45f);
                T(g, vol, f, Color.White, x, cy); x += M(g, vol, f).Width + VW(1.4f);
                T(g, clock, f, Color.White, x, cy); x += M(g, clock, f).Width + VW(.5f);
                T(g, date, fs, Color.FromArgb(128, 255, 255, 255), x, cy);
            }
        }
        void DrawLib(Graphics g, Color gc) {
            float left = VW(4.4f), bottom = Height - VH(3.2f) - VH(5.5f);
            float tileW = VH(14), tileH = VH(21), shelfY = bottom - VH(4.4f) - tileH;
            using (var f = UF(1.45f, FontStyle.Bold)) using (var f2 = UF(1.6f, FontStyle.Bold)) {
                T(g, "Н Е Щ О Д А В Н І", f, Color.FromArgb(140, 255, 255, 255), left, shelfY - VH(4.6f));
                string cnt = view.Count == 0 ? "" : view.Count + " " + (view.Count == 1 ? "гра" : view.Count < 5 ? "гри" : "ігор");
                T(g, cnt, f2, Color.FromArgb(150, 255, 255, 255), left + M(g, "Н Е Щ О Д А В Н І", f).Width + VW(1), shelfY - VH(4.6f));
            }
            float heroBottom = shelfY - VH(8);
            if (view.Count == 0) {
                using (var f = UF(1.35f, FontStyle.Bold)) DrawTag(g, "VALO", f, left, heroBottom - VH(19), true, gc);
                using (var f = UF(7.4f, FontStyle.Bold)) T(g, libLoaded ? (games.Count > 0 ? "Усі ігри сховані" : "Ігор не знайдено") : "Шукаю ігри…", f, Color.White, left, heroBottom - VH(11));
                using (var f = UF(1.9f)) T(g, "Steam, Epic, GOG і «Ігри valo» з’являться тут самі", f, Color.FromArgb(180, 255, 255, 255), left, heroBottom - VH(4));
                return;
            }
            var gm = view[Math.Min(sel, view.Count - 1)];
            // hero
            float y = heroBottom - VH(6.5f);
            using (var f = UF(2, FontStyle.Bold)) {
                var pr = Btn(g, f, "A", Color.FromArgb(116, 214, 138), "Грати", left, y, false, gc); clicks.Add(new KeyValuePair<RectangleF, Action>(pr, Play));
                var mr = Btn(g, f, "X", Color.FromArgb(124, 176, 245), "Швидке меню", pr.Right + VW(1), y, true, gc); clicks.Add(new KeyValuePair<RectangleF, Action>(mr, () => Act("x")));
            }
            using (var f = UF(1.9f)) using (var fg = GF(1.9f)) { T(g, Gl(0xF0150), fg, gc, left, y - VH(3)); T(g, Ago(LastOf(gm)), f, Color.FromArgb(180, 255, 255, 255), left + VH(2.6f), y - VH(3)); }
            float titleBottom = y - VH(5.6f);
            if (heroLogo != null) {
                float mw = VW(34), mh = VH(17), sc = Math.Min(mw / heroLogo.Width, mh / heroLogo.Height), w = heroLogo.Width * sc, h = heroLogo.Height * sc;
                if (logoScaled == null || logoScaled.Width != (int)w) { logoScaled = new Bitmap(Math.Max(1, (int)w), Math.Max(1, (int)h), PixelFormat.Format32bppPArgb); using (var lg = Graphics.FromImage(logoScaled)) { lg.InterpolationMode = InterpolationMode.HighQualityBicubic; lg.DrawImage(heroLogo, 0, 0, logoScaled.Width, logoScaled.Height); } }
                g.DrawImageUnscaled(logoScaled, (int)left, (int)(titleBottom - h));
                titleBottom -= h;
            } else using (var f = UF(7.4f, FontStyle.Bold)) {
                string n = Fit(g, gm.Name, f, VW(50)); var sz = M(g, n, f);
                using (var sh = new SolidBrush(Color.FromArgb(90, 0, 0, 0))) g.DrawString(n, f, sh, left + 2, titleBottom - sz.Height + 4, SF);
                using (var b = new SolidBrush(Color.White)) g.DrawString(n, f, b, left, titleBottom - sz.Height, SF);
                titleBottom -= sz.Height;
            }
            using (var f = UF(1.35f, FontStyle.Bold)) {
                float tx = DrawTag(g, (gm.Src ?? "").ToUpper(Smart.UK), f, left, titleBottom - VH(4.4f), true, gc);
                if (hidden.Contains(gm.Key)) DrawTag(g, "СХОВАНО", f, tx + VW(.6f), titleBottom - VH(4.4f), false, gc);
            }
            // shelf
            float step = tileW + VW(1.2f);
            shelfXTo = Math.Max(0, sel * step - (Width - left * 2) * 0.06f);
            shelfX += (shelfXTo - shelfX) * .22f;
            if (tileK.Length != view.Count) tileK = new float[view.Count];
            var order = Enumerable.Range(0, view.Count).OrderBy(i => i == sel ? 1 : 0);
            foreach (int i in order) {
                float x = left + i * step - shelfX; if (x > Width + tileW || x < -tileW * 2) { tileK[i] = i == sel ? 1 : 0; continue; }
                tileK[i] += ((i == sel ? 1f : 0f) - tileK[i]) * .25f; float k = tileK[i];
                float sc = 1 + .2f * k, w = tileW * sc, h = tileH * sc; var r = new RectangleF(x + tileW / 2 - w / 2, shelfY + tileH / 2 - h / 2 - VH(1) * k, w, h);
                var gi = view[i]; float rad = VH(1.4f);
                using (var b = new SolidBrush(Color.FromArgb(110, 0, 0, 0))) using (var p = RR(new RectangleF(r.X, r.Y + VH(1), r.Width, r.Height), rad)) g.FillPath(b, p);
                if (k > .05f) for (int j = 3; j >= 1; j--) using (var b = new SolidBrush(Color.FromArgb((int)(28 * k), gc))) using (var p = RR(RectangleF.Inflate(r, VH(.9f) * j, VH(.9f) * j), rad + VH(.9f) * j)) g.FillPath(b, p);
                using (var p = RR(r, rad)) {
                    var s2 = g.Save(); g.SetClip(p, CombineMode.Intersect);
                    if (gi.Cover != null) { var im = g.InterpolationMode; g.InterpolationMode = InterpolationMode.Bilinear; g.DrawImage(Thumb(gi, tileW * 1.2f, tileH * 1.2f), r); g.InterpolationMode = im; }
                    else {
                        using (var lb = new LinearGradientBrush(r, Theme.Mix(Color.FromArgb(34, 34, 34), gc, .3f), Color.FromArgb(20, 20, 24), 70f)) g.FillRectangle(lb, r);
                        using (var f = UF(1.9f, FontStyle.Bold)) using (var b = new SolidBrush(Color.White)) g.DrawString(gi.Name, f, b, new RectangleF(r.Left + VH(1.1f), r.Top + r.Height * .55f, r.Width - VH(2.2f), r.Height * .45f));
                    }
                    if (k < .99f) using (var b = new SolidBrush(Color.FromArgb((int)(100 * (1 - k)), 0, 0, 0))) g.FillRectangle(b, r);
                    if (hidden.Contains(gi.Key)) using (var f = UF(1.05f, FontStyle.Bold)) { var sz = M(g, "сховано", f); var br = new RectangleF(r.Left + VH(.8f), r.Top + VH(.8f), sz.Width + VW(1), VH(2)); Fill(g, br, br.Height / 2, Color.FromArgb(140, 0, 0, 0)); T(g, "сховано", f, Color.White, br.Left + VW(.5f), br.Top + br.Height / 2); }
                    g.Restore(s2);
                    using (var pen = new Pen(k > .5f ? Color.White : Color.FromArgb(30, 255, 255, 255), k > .5f ? VH(.35f) : 1)) g.DrawPath(pen, p);
                }
                int ii = i; clicks.Add(new KeyValuePair<RectangleF, Action>(r, () => { if (sel == ii) Play(); else { sel = ii; Sfx("move"); FocusLib(); } }));
            }
        }
        float DrawTag(Graphics g, string t, Font f, float x, float y, bool colored, Color gc) {
            var sz = M(g, t, f); var r = new RectangleF(x, y, sz.Width + VW(1.8f), VH(2.8f));
            using (var p = RR(r, r.Height / 2)) {
                using (var b = new SolidBrush(colored ? Color.FromArgb(72, gc) : Color.FromArgb(36, 255, 255, 255))) g.FillPath(b, p);
                using (var pen = new Pen(colored ? Color.FromArgb(140, gc) : Color.FromArgb(41, 255, 255, 255))) g.DrawPath(pen, p);
            }
            T(g, t, f, Color.White, r.Left + VW(.9f), r.Top + r.Height / 2);
            return r.Right;
        }
        RectangleF Btn(Graphics g, Font f, string key, Color kc, string text, float x, float y, bool alt, Color gc) {
            using (var fk = UF(1.3f, FontStyle.Bold)) {
                float kw = Math.Max(VH(2.6f), M(g, key, fk).Width + VW(.7f)), w = VW(2.4f) * 2 + kw + VW(.8f) + M(g, text, f).Width, h = VH(5.2f);
                var r = new RectangleF(x, y, w, h);
                if (alt) Glass(g, r, h / 2);
                else { using (var b = new SolidBrush(Color.FromArgb(60, gc))) using (var p = RR(new RectangleF(r.X, r.Y + VH(.8f), r.Width, r.Height), h / 2)) g.FillPath(b, p); Fill(g, r, h / 2, Color.White); }
                var kr = new RectangleF(x + VW(2.4f), y + (h - VH(2.6f)) / 2, kw, VH(2.6f)); Fill(g, kr, kr.Height / 2, kc);
                TC(g, key, fk, Color.FromArgb(11, 11, 14), kr.Left + kr.Width / 2, kr.Top + kr.Height / 2);
                T(g, text, f, alt ? Color.White : Color.FromArgb(11, 11, 14), kr.Right + VW(.8f), y + h / 2);
                return r;
            }
        }
        void DrawGrid(Graphics g, Color gc) {
            float left = VW(4.4f), y = VH(3.6f) + VH(6) + VH(4);
            string title = tab == "vg" ? "Ігри valo" : tab == "media" ? "Медіа" : "Система";
            string sub = tab == "vg" ? "Ігри від нас і друзів — завантажуються одним натиском" : tab == "media" ? "YouTube, Spotify, Netflix і браузер — на весь екран, керування геймпадом" : "Звук, бібліотека і живлення";
            using (var f = UF(4.2f, FontStyle.Bold)) { var sz = M(g, title, f); using (var b = new SolidBrush(Color.White)) g.DrawString(title, f, b, left, y, SF); y += sz.Height + VH(.4f); }
            using (var f = UF(1.8f)) { T(g, sub, f, Color.FromArgb(153, 255, 255, 255), left, y + VH(1)); y += VH(3); }
            var cards = new List<CCard>(); int cur;
            if (tab == "vg") {
                cur = vsel; var inst = VgInst();
                if (vg == null) { using (var f = UF(2.2f)) TC(g, "Завантаження…", f, Color.FromArgb(153, 255, 255, 255), Width / 2f, Height / 2f); return; }
                foreach (var o in VgList()) {
                    string id = PackPs.S(o, "id"), kind = PackPs.S(o, "kind"); bool have = inst.Contains(id);
                    cards.Add(new CCard { Glyph = kind == "link" ? 0xF059F : have ? 0xF040A : 0xF01DA, T = PackPs.S(o, "name"), S = string.Join(" — ", new[] { PackPs.S(o, "by"), PackPs.S(o, "desc") }.Where(s => !string.IsNullOrEmpty(s))), Act = kind == "link" ? "A — відкрити сайт гри" : have ? "A — грати" : "A — завантажити" });
                }
                if (cards.Count == 0) { using (var f = UF(2.2f)) TC(g, "Поки порожньо або немає інтернету", f, Color.FromArgb(153, 255, 255, 255), Width / 2f, Height / 2f); return; }
            } else if (tab == "media") {
                cur = msel;
                foreach (var x in MEDIA) { bool on = MediaOn((string)x[0]); cards.Add(new CCard { Glyph = (int)x[1], T = (string)x[2], S = (string)x[4], C = Theme.Css((string)x[3]), Act = on ? "A — повернутися  ·  Y — закрити" : "A — відкрити", Live = on ? "ВІДКРИТО" : null }); }
            } else { cur = ssel; cards = SysCards(); }
            int cols = tab == "media" ? 4 : GridCols(); float gap = VH(1.8f), cw = (Width - left * 2 - gap * (cols - 1)) / cols, ch = tab == "media" ? VH(30) : VH(16);
            y += VH(2);
            for (int i = 0; i < cards.Count; i++) {
                int row = i / cols, col = i % cols; var c = cards[i];
                var r = new RectangleF(left + col * (cw + gap), y + row * (ch + gap), cw, ch);
                if (r.Bottom > Height - VH(9)) break;
                bool on = i == cur; Color cc = c.C ?? gc;
                if (on) r = new RectangleF(r.X - r.Width * .0125f, r.Y - VH(.6f) - r.Height * .0125f, r.Width * 1.025f, r.Height * 1.025f);
                if (on) for (int j = 3; j >= 1; j--) using (var b = new SolidBrush(Color.FromArgb(24, cc))) using (var p = RR(RectangleF.Inflate(r, VH(.8f) * j, VH(.8f) * j), VH(2) + VH(.8f) * j)) g.FillPath(b, p);
                Glass(g, r, VH(2));
                if (c.C != null) using (var p = RR(r, VH(2))) using (var pb = new LinearGradientBrush(r, Color.FromArgb(70, cc), Color.FromArgb(0, cc), 135f)) g.FillPath(pb, p);
                if (on) { using (var p = RR(r, VH(2))) { using (var b = new SolidBrush(Color.FromArgb(18, 255, 255, 255))) g.FillPath(b, p); using (var pen = new Pen(Color.White, VH(.3f))) g.DrawPath(pen, p); } }
                if (tab == "sys" && c.Vol && volEdit) using (var p = RR(r, VH(2))) using (var pen = new Pen(gc, VH(.4f))) g.DrawPath(pen, p);
                float px = r.Left + VW(1.6f), py = r.Top + VH(2.4f);
                bool big = tab == "media";
                using (var f = GF(big ? 7 : 3.6f)) { var sz = M(g, Gl(c.Glyph), f); T(g, Gl(c.Glyph), f, c.Danger ? Color.FromArgb(255, 122, 122) : cc, px, py + sz.Height / 2); py += sz.Height + VH(.8f); }
                using (var f = UF(big ? 3.4f : 2.3f, FontStyle.Bold)) { T(g, Fit(g, c.T, f, r.Width - VW(3.2f)), f, Color.White, px, py + VH(big ? 2 : 1.4f)); py += VH(big ? 4.4f : 3.2f); }
                if (!string.IsNullOrEmpty(c.S)) using (var f = UF(big ? 1.75f : 1.6f)) using (var b = new SolidBrush(Color.FromArgb(153, 255, 255, 255))) g.DrawString(c.S, f, b, new RectangleF(px, py, r.Width - VW(3.2f), r.Bottom - py - VH(4)));
                if (c.Vol) { var br = new RectangleF(px, r.Bottom - VH(3), r.Width - VW(3.2f), VH(.8f)); Fill(g, br, br.Height / 2, Color.FromArgb(36, 255, 255, 255)); Fill(g, new RectangleF(br.X, br.Y, br.Width * Vol() / 100f, br.Height), br.Height / 2, gc); }
                if (c.Act != null) using (var f = UF(1.55f, FontStyle.Bold)) T(g, c.Act, f, c.C != null ? Theme.Mix(cc, Color.White, .35f) : gc, px, r.Bottom - VH(2.4f));
                if (c.Live != null) using (var f = UF(1.3f, FontStyle.Bold)) { var sz = M(g, c.Live, f); var lr = new RectangleF(r.Right - VW(1.4f) - sz.Width - VW(1.4f), r.Top + VH(2.2f), sz.Width + VW(1.4f), VH(2.6f)); Fill(g, lr, lr.Height / 2, cc); T(g, c.Live, f, Color.FromArgb(11, 11, 14), lr.Left + VW(.7f), lr.Top + lr.Height / 2); }
                int ii = i; clicks.Add(new KeyValuePair<RectangleF, Action>(r, () => { if (tab == "vg") vsel = ii; else if (tab == "media") msel = ii; else ssel = ii; Act("a"); }));
            }
        }
        void DrawHints(Graphics g) {
            string[][] H;
            if (phone) H = new[] { new[] { "b", "B", "Готово" } };
            else if (quick) H = new[] { new[] { "a", "A", "Вибрати" }, new[] { "b", "B", "Закрити меню" } };
            else if (tab == "lib") H = new[] { new[] { "a", "A", "Грати" }, new[] { "x", "X", "Швидке меню" }, new[] { "y", "Y", "Сховати / показати" }, new[] { "b", "B", "Закрити" }, new[] { "w", "LB  RB", "Розділи" } };
            else if (tab == "media") H = new[] { new[] { "a", "A", "Відкрити" }, new[] { "y", "Y", "Закрити застосунок" }, new[] { "x", "X", "Меню" }, new[] { "b", "B", "Назад" }, new[] { "w", "LB  RB", "Розділи" } };
            else H = new[] { new[] { "a", "A", "Вибрати" }, new[] { "x", "X", "Меню" }, new[] { "b", "B", "Назад" }, new[] { "w", "LB  RB", "Розділи" } };
            using (var f = UF(1.6f)) using (var fk = UF(1.3f, FontStyle.Bold)) {
                var ws = H.Select(h => Math.Max(VH(2.6f), M(g, h[1], fk).Width + VW(.7f)) + VW(.5f) + M(g, h[2], f).Width).ToArray();
                float w = ws.Sum() + VW(1.8f) * (H.Length - 1) + VW(2.8f), hh = VH(4.4f), y = Height - VH(3.2f) - hh, x = Width - VW(4.4f) - w;
                Glass(g, new RectangleF(x, y, w, hh), hh / 2); x += VW(1.4f);
                for (int i = 0; i < H.Length; i++) {
                    var h = H[i]; Color kc = h[0] == "a" ? Color.FromArgb(116, 214, 138) : h[0] == "b" ? Color.FromArgb(243, 123, 123) : h[0] == "x" ? Color.FromArgb(124, 176, 245) : h[0] == "y" ? Color.FromArgb(243, 211, 106) : Color.FromArgb(217, 255, 255, 255);
                    float kw = Math.Max(VH(2.6f), M(g, h[1], fk).Width + VW(.7f)); var kr = new RectangleF(x, y + (hh - VH(2.6f)) / 2, kw, VH(2.6f));
                    Fill(g, kr, h[0] == "w" ? VH(.7f) : kr.Height / 2, kc); TC(g, h[1], fk, Color.FromArgb(11, 11, 14), kr.Left + kw / 2, kr.Top + kr.Height / 2);
                    T(g, h[2], f, Color.FromArgb(191, 255, 255, 255), kr.Right + VW(.5f), y + hh / 2);
                    string act = h[0] == "w" ? "rb" : h[0]; clicks.Add(new KeyValuePair<RectangleF, Action>(new RectangleF(x, y, ws[i], hh), () => Act(act)));
                    x += ws[i] + VW(1.8f);
                }
            }
        }
        void DrawQuick(Graphics g, Color gc) {
            using (var b = new SolidBrush(Color.FromArgb(90, 0, 0, 0))) g.FillRectangle(b, 0, 0, Width, Height);
            clicks.Add(new KeyValuePair<RectangleF, Action>(new RectangleF(0, 0, Width, Height), () => { quick = false; Sfx("back"); }));
            float w = Math.Max(VW(30), VH(46)); var r = new RectangleF(Width - VW(1.6f) - w, VH(2.4f), w, Height - VH(4.8f));
            using (var p = RR(r, VH(2.6f))) { using (var b = new SolidBrush(Color.FromArgb(235, 18, 18, 24))) g.FillPath(b, p); using (var pen = new Pen(Color.FromArgb(41, 255, 255, 255))) g.DrawPath(pen, p); }
            clicks.Add(new KeyValuePair<RectangleF, Action>(r, () => { }));
            float x = r.Left + VW(1.8f), y = r.Top + VH(3), iw = r.Width - VW(3.6f);
            using (var fg = GF(2.8f)) T(g, Gl(0xF0297), fg, gc, x, y + VH(1.6f));
            using (var f = UF(2.8f, FontStyle.Bold)) T(g, "Швидке меню", f, Color.White, x + VH(3.6f), y + VH(1.6f)); y += VH(5);
            if (Media.Has && (Media.Title.Length > 0 || Media.Artist.Length > 0)) {
                var nr = new RectangleF(x, y, iw, VH(11)); Fill(g, nr, VH(1.8f), Color.FromArgb(15, 255, 255, 255));
                var ar = new RectangleF(nr.Left + VW(1.2f), nr.Top + VH(1.5f), VH(8), VH(8)); Fill(g, ar, VH(1.2f), Color.FromArgb(26, 255, 255, 255));
                using (var fg = GF(3)) TC(g, Gl(0xF075A), fg, gc, ar.Left + ar.Width / 2, ar.Top + ar.Height / 2);
                using (var f = UF(1.9f, FontStyle.Bold)) T(g, Fit(g, Media.Title, f, nr.Right - ar.Right - VW(2.4f)), f, Color.White, ar.Right + VW(1.2f), nr.Top + nr.Height / 2 - VH(1.2f));
                using (var f = UF(1.5f)) T(g, Fit(g, Media.Artist.Replace(" - Topic", ""), f, nr.Right - ar.Right - VW(2.4f)), f, Color.FromArgb(153, 255, 255, 255), ar.Right + VW(1.2f), nr.Top + nr.Height / 2 + VH(1.4f));
                y += VH(12.4f);
            }
            for (int i = 0; i < QUICK.Length; i++) {
                if (i == 4) { using (var b = new SolidBrush(Color.FromArgb(26, 255, 255, 255))) g.FillRectangle(b, x, y + VH(.6f), iw, 1); y += VH(1.4f); }
                var ir = new RectangleF(x, y, iw, VH(7.2f));
                if (i == qsel) { Fill(g, ir, VH(1.6f), Color.FromArgb(36, 255, 255, 255)); using (var p = RR(ir, VH(1.6f))) using (var pen = new Pen(Color.White, VH(.25f))) g.DrawPath(pen, p); }
                int glyph = i == 1 && Media.Playing ? 0xF03E4 : (int)QUICK[i][0];
                using (var fg = GF(2.6f)) TC(g, Gl(glyph), fg, gc, ir.Left + VW(1.2f) + VH(1.5f), ir.Top + ir.Height / 2);
                float tx = ir.Left + VW(2.4f) + VH(3);
                string sub = i == 0 ? (volEdit ? "← → змінити" : "← → або A") : i == 1 ? (Media.Playing ? "грає" : "на паузі") : i == 3 ? "показати QR-код" : null;
                using (var f = UF(1.9f, FontStyle.Bold)) T(g, (string)QUICK[i][1], f, Color.White, tx, ir.Top + ir.Height / 2 - (sub != null ? VH(1.1f) : 0));
                if (sub != null) using (var f = UF(1.45f)) T(g, sub, f, Color.FromArgb(140, 255, 255, 255), tx, ir.Top + ir.Height / 2 + VH(1.3f));
                if (i == 0) {
                    using (var f = UF(1.7f, FontStyle.Bold)) { string v = Vol() + "%"; var sz = M(g, v, f); T(g, v, f, Color.White, ir.Right - VW(1.2f) - sz.Width, ir.Top + ir.Height / 2);
                        var br = new RectangleF(tx + VW(7), ir.Top + ir.Height / 2 - VH(.45f), ir.Right - VW(2.2f) - sz.Width - tx - VW(7), VH(.9f));
                        Fill(g, br, br.Height / 2, Color.FromArgb(36, 255, 255, 255)); Fill(g, new RectangleF(br.X, br.Y, br.Width * Vol() / 100f, br.Height), br.Height / 2, gc); }
                }
                int ii = i; clicks.Add(new KeyValuePair<RectangleF, Action>(ir, () => { qsel = ii; if (ii == 0) return; QuickAct(); }));
                y += VH(7.8f);
            }
        }
        void DrawPad(Graphics g, Color gc) {
            using (var b = new SolidBrush(Color.FromArgb(200, 5, 5, 8))) g.FillRectangle(b, 0, 0, Width, Height);
            clicks.Add(new KeyValuePair<RectangleF, Action>(new RectangleF(0, 0, Width, Height), ClosePad));
            float qs = VH(38), iw = VH(44), w = qs + VW(4) + iw + VW(8), h = VH(52);
            var r = new RectangleF((Width - w) / 2, (Height - h) / 2, w, h); Glass(g, r, VH(3));
            var qr = new RectangleF(r.Left + VW(4), r.Top + (h - qs) / 2, qs, qs);
            for (int j = 3; j >= 1; j--) using (var b = new SolidBrush(Color.FromArgb(22, gc))) using (var p = RR(RectangleF.Inflate(qr, VH(1) * j, VH(1) * j), VH(2.4f) + VH(1) * j)) g.FillPath(b, p);
            Fill(g, qr, VH(2.4f), Color.White);
            if (padQr != null) { var im = g.InterpolationMode; g.InterpolationMode = InterpolationMode.NearestNeighbor; g.DrawImage(padQr, RectangleF.Inflate(qr, -qs * .04f, -qs * .04f)); g.InterpolationMode = im; }
            float x = qr.Right + VW(4), y = r.Top + VH(5);
            using (var f = UF(4, FontStyle.Bold)) { T(g, "Геймпад з телефона", f, Color.White, x, y + VH(2)); y += VH(6); }
            using (var f = UF(1.85f)) foreach (var s in new[] { "1. Телефон у тій самій Wi‑Fi, що й ПК", "2. Відскануй QR камерою телефона", "3. Натисни «Почати грати» і поверни телефон" }) { T(g, s, f, Color.FromArgb(191, 255, 255, 255), x, y + VH(1.5f)); y += VH(3.1f); }
            y += VH(1);
            string url = padInfo == null ? "запускаю…" : PackPs.S(padInfo, "url") ?? "";
            using (var f = UF(1.5f)) { T(g, Fit(g, url, f, iw), f, Color.FromArgb(115, 255, 255, 255), x, y + VH(1)); y += VH(4); }
            Color[] PC = { Theme.Css("#5aa9ff"), Theme.Css("#f37b7b"), Theme.Css("#74d68a"), Theme.Css("#f3d36a") };
            float sw = (iw - VH(1.2f)) / 2, sh = VH(6);
            for (int i = 1; i <= 4; i++) {
                var p = pads.FirstOrDefault(o => PackPs.S(o, "slot") == i.ToString());
                var sr = new RectangleF(x + ((i - 1) % 2) * (sw + VH(1.2f)), y + ((i - 1) / 2) * (sh + VH(1.2f)), sw, sh);
                using (var pp = RR(sr, VH(1.4f))) {
                    using (var b = new SolidBrush(p != null ? Color.FromArgb(36, PC[i - 1]) : Color.FromArgb(13, 255, 255, 255))) g.FillPath(b, pp);
                    using (var pen = new Pen(p != null ? PC[i - 1] : Color.FromArgb(38, 255, 255, 255)) { DashStyle = p != null ? DashStyle.Solid : DashStyle.Dash }) g.DrawPath(pen, pp);
                }
                using (var b = new SolidBrush(p != null ? PC[i - 1] : Color.FromArgb(51, 255, 255, 255))) g.FillEllipse(b, sr.Left + VW(1), sr.Top + sh / 2 - VH(.7f), VH(1.4f), VH(1.4f));
                using (var f = UF(1.7f, FontStyle.Bold)) T(g, "Гравець " + i, f, p != null ? Color.White : Color.FromArgb(115, 255, 255, 255), sr.Left + VW(1) + VH(2.2f), sr.Top + sh / 2 - VH(1));
                using (var f = UF(1.3f)) T(g, Fit(g, p != null ? PackPs.S(p, "name") : "вільно", f, sw - VW(2) - VH(2.2f)), f, Color.FromArgb(153, 255, 255, 255), sr.Left + VW(1) + VH(2.2f), sr.Top + sh / 2 + VH(1.2f));
            }
            y += sh * 2 + VH(3);
            string warn = padInfo == null ? null : PackPs.S(padInfo, "qr") == null ? "ПК не в мережі Wi‑Fi або дротовій мережі — телефону нікуди під’єднатися." : !PackPs.B(padInfo, "vigem") ? "Не знайдено драйвер ViGEmBus — телефон під’єднається, але гри його не побачать." : null;
            if (warn != null) using (var f = UF(1.6f)) using (var b = new SolidBrush(Theme.Css("#f3d36a"))) g.DrawString(warn, f, b, new RectangleF(x, y, iw, VH(6)));
        }
        void DrawLaunch(Graphics g) {
            float k = Ease((Environment.TickCount - launchAt) / 350f);
            using (var b = new SolidBrush(Color.FromArgb((int)(240 * k), Theme.Mix(Color.FromArgb(7, 7, 10), launchC, .18f)))) g.FillRectangle(b, 0, 0, Width, Height);
            float sc = .7f + .3f * Ease((Environment.TickCount - launchAt) / 600f), w = VH(22) * sc, h = VH(33) * sc;
            var r = new RectangleF((Width - w) / 2, Height / 2f - VH(20) - h / 2 + VH(8), w, h);
            for (int j = 3; j >= 1; j--) using (var b = new SolidBrush(Color.FromArgb((int)(30 * k), launchC))) using (var p = RR(RectangleF.Inflate(r, VH(1.6f) * j, VH(1.6f) * j), VH(2) + VH(1.6f) * j)) g.FillPath(b, p);
            using (var p = RR(r, VH(2))) {
                var s2 = g.Save(); g.SetClip(p, CombineMode.Intersect);
                if (launchImg != null) g.DrawImage(launchImg, r); else using (var lb = new LinearGradientBrush(r, launchC, Color.FromArgb(16, 16, 20), 70f)) g.FillRectangle(lb, r);
                g.Restore(s2); using (var pen = new Pen(Color.FromArgb((int)(255 * k), 255, 255, 255), VH(.35f))) g.DrawPath(pen, p);
            }
            using (var f = UF(4.2f, FontStyle.Bold)) TC(g, launchT, f, Color.FromArgb((int)(255 * k), 255, 255, 255), Width / 2f, r.Bottom + VH(6));
            using (var f = UF(1.9f)) {
                string t = "запускаю…"; var sz = M(g, t, f); float cx = Width / 2f + VH(1.6f), cy = r.Bottom + VH(10.5f);
                T(g, t, f, Color.FromArgb((int)(153 * k), 255, 255, 255), cx - sz.Width / 2, cy);
                float ang = (Environment.TickCount % 800) / 800f * 360; var sr = new RectangleF(cx - sz.Width / 2 - VH(3.2f), cy - VH(1.1f), VH(2.2f), VH(2.2f));
                using (var pen = new Pen(Color.FromArgb(51, 255, 255, 255), VH(.35f))) g.DrawEllipse(pen, sr);
                using (var pen = new Pen(Color.White, VH(.35f))) g.DrawArc(pen, sr, ang, 90);
            }
        }
        void DrawConfirm(Graphics g) {
            using (var b = new SolidBrush(Color.FromArgb(140, 0, 0, 0))) g.FillRectangle(b, 0, 0, Width, Height);
            float w = Math.Max(VH(44), VW(26)), h = VH(26); var r = new RectangleF((Width - w) / 2, (Height - h) / 2, w, h);
            using (var p = RR(r, VH(2.6f))) { using (var b = new SolidBrush(Color.FromArgb(240, 24, 24, 30))) g.FillPath(b, p); using (var pen = new Pen(Color.FromArgb(41, 255, 255, 255))) g.DrawPath(pen, p); }
            using (var f = UF(3, FontStyle.Bold)) TC(g, confirmT, f, Color.White, r.Left + w / 2, r.Top + VH(6));
            using (var f = UF(1.8f)) TC(g, confirmS, f, Color.FromArgb(153, 255, 255, 255), r.Left + w / 2, r.Top + VH(10));
            using (var f = UF(2, FontStyle.Bold)) {
                float bw = VW(10); var yes = Btn(g, f, "A", Color.FromArgb(116, 214, 138), "Так", r.Left + w / 2 - VW(.5f) - bw, r.Top + VH(15), false, th.Accent);
                var no = Btn(g, f, "B", Color.FromArgb(243, 123, 123), "Ні", yes.Right + VW(1), r.Top + VH(15), true, th.Accent);
                clicks.Add(new KeyValuePair<RectangleF, Action>(new RectangleF(0, 0, Width, Height), () => { }));
                clicks.Add(new KeyValuePair<RectangleF, Action>(yes, () => Act("a"))); clicks.Add(new KeyValuePair<RectangleF, Action>(no, () => Act("b")));
            }
        }
    }

    // ---------------------------------------------------------------- switch: Zebar's console.html <-> this console
    static class ValoConsole {
        public static readonly string Flag = Path.Combine(Paths.Data, "console-cs");
        public static bool Enabled { get { return File.Exists(Flag); } }
        static ConsoleForm form;
        public static void Init() {
            Bridge.Send("consolecs", Enabled ? "1" : "0");
            if (!Enabled) return;
            form = new ConsoleForm(); var h = form.Handle;
            HelperPipe.Message += m => {
                object t; if (!m.TryGetValue("type", out t)) return; string ty = Convert.ToString(t);
                if (ty != "console" && ty != "media" && ty != "game") return;
                try { form.BeginInvoke((Action)(() => { if (ty == "console") form.Toggle(); else form.OnHelper(m); })); } catch { }
            };
            HelperPipe.Start();
        }
        public static bool Toggle() { if (form == null) return false; form.Toggle(); return true; }
        public static string Command(string sub) {
            if (sub == "install" || sub == "remove") {
                bool was = Enabled;
                if (sub == "install") { Directory.CreateDirectory(Paths.Data); File.WriteAllText(Flag, "1"); } else { try { File.Delete(Flag); } catch { } }
                Bridge.Send("consolecs", sub == "install" ? "1" : "0");
                if (was != Enabled && Bar.Running()) Bar.Restart();
                return "{\"ok\":true,\"console\":\"" + (Enabled ? "valo.exe" : "zebar") + "\"}";
            }
            return "{\"ok\":true,\"enabled\":" + (Enabled ? "true" : "false") + "}";
        }
    }
}
