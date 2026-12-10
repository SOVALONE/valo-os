// valo.exe — desktop widgets and the screensaver in C# (1.33.0), instead of Zebar's desk.html and saver.html.
//   DeskWidgets: one layered window on the right under every other window (lifted on Win+D): clock, music, weather, system,
//                battery, network, calendar, upcoming, progress, world clocks, note, proverb. prefs.deskWidgets + prefs.deskW[id].
//   Saver:       after prefs.saverMin idle minutes (the helper's "idle" event): the theme's picture slowly drifting + a big clock.
// Both only in the hub mode (valo.exe instead of Zebar).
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
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace Valo {
    static class DeskWidgets {
        static DeskForm form;
        public static void Init() {
            if (!Hub.Active) return;
            form = new DeskForm();
            Hub.Event += (ty, m) => { if (ty == "desktop" && form != null) form.Lift(Jx.B(m, "on", false)); };
        }
        // dev: render the widgets into a PNG (works while the PC is locked)
        public static string Shot(string file, bool all) {
            Store.Load(); BarState.Load(); DeskForm.ForceAll = all;
            using (var f = new DeskForm(true)) { var bmp = f.Render(); bmp.Save(file, ImageFormat.Png); bmp.Dispose(); }
            return "{\"ok\":true}";
        }
    }

    class DeskHit { public RectangleF R; public Action Do; }

    class DeskForm : Form {
        [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, ref Point pt, ref Size sz, IntPtr src, ref Point sp, int key, ref BLEND b, int f);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint f);
        [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
        [StructLayout(LayoutKind.Sequential)] struct MEMSTAT { public uint len, load; public ulong total, avail, pageTotal, pageAvail, virtTotal, virtAvail, ext; }
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMSTAT m);
        [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLEND { public byte Op, Flags, Alpha, Format; }

        static readonly Dictionary<string, bool> DEF = new Dictionary<string, bool> {
            { "clock", true }, { "music", true }, { "weather", true }, { "sys", true }, { "battery", false }, { "net", false }, { "cal", true }, { "events", true }, { "prog", true }, { "clocks", true }, { "note", true }, { "quote", false } };
        static readonly string[] PROVERBS = {
            "Без труда нема плода.", "Вік живи — вік учись.", "Хто рано встає, тому Бог дає.", "Не кажи «гоп», поки не перескочиш.",
            "Тихіше їдеш — далі будеш.", "Що посієш, те й пожнеш.", "Терпи, козаче, отаманом будеш.", "Під лежачий камінь вода не тече.",
            "Сім раз відміряй, а раз відріж.", "Діло майстра величає.", "Не той друг, хто медом маже, а той, хто правду каже.",
            "Слово — не горобець, вилетить — не впіймаєш.", "Добре слово і залізні ворота відчиняє.", "Очі бояться, а руки роблять.",
            "Умілі руки не знають скуки.", "Всякому овочу свій час.", "Краще синиця в жмені, ніж журавель у небі.",
            "Де згода в сімействі, там і мир, і тишина.", "Згода будує, а незгода руйнує.", "Наука в ліс не веде, а з лісу виводить.",
            "Не святі горшки ліплять.", "Хто шукає, той знаходить.", "Гуртом і батька легше бити.", "Без верби і калини нема України." };
        static readonly CultureInfo UK = new CultureInfo("uk-UA");

        readonly bool offscreen;
        Theme th = new Theme(); float s = 1f; FontFamily ff; string style = "glass";
        readonly Dictionary<string, Font> fonts = new Dictionary<string, Font>();
        readonly System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer { Interval = 1000 };
        List<DeskHit> hits = new List<DeskHit>(); bool lifted, shown; int seen = -1;
        // data
        long lastIdle, lastTotal; float cpu, ram, disk, swap; string diskName = "C:";
        long netRx, netTx; DateTime netAt; double rxRate, txRate;
        Image art; string artKey = ""; Color? tint;

        public DeskForm() : this(false) { }
        public DeskForm(bool shot) {
            offscreen = shot;
            Text = "valo desk"; FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            foreach (string n in new[] { "JetBrainsMono Nerd Font", "JetBrainsMono NF", "Symbols Nerd Font" }) { try { ff = new FontFamily(n); break; } catch { } }
            if (ff == null) ff = FontFamily.GenericSansSerif;
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) s = g.DpiX / 96f;
            if (shot) { s = 1f; Sample(); return; }
            tick.Tick += (a, b) => { try { Tick(); } catch (Exception e) { Log.Write("desk: " + e.Message); } };
            tick.Start(); Sample(); Tick();
        }
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ExStyle |= 0x80000 | 0x80 | 0x08000000; return cp; } }   // layered, tool window, no activate
        // stay under every window (like Rainmeter's "on desktop"), unless Win+D lifted us
        protected override void WndProc(ref Message m) {
            if (m.Msg == 0x46 && !lifted) {   // WM_WINDOWPOSCHANGING
                int flags = Marshal.ReadInt32(m.LParam, IntPtr.Size * 2 + 16);
                if ((flags & 0x4) == 0) Marshal.WriteIntPtr(m.LParam, IntPtr.Size, new IntPtr(1));   // not SWP_NOZORDER -> HWND_BOTTOM
            }
            if (m.Msg == 0x21) { m.Result = new IntPtr(3); return; }   // WM_MOUSEACTIVATE -> MA_NOACTIVATE
            base.WndProc(ref m);
        }
        public void Lift(bool on) {
            if (on == lifted || !IsHandleCreated) return; lifted = on;
            if (on) SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x13);   // HWND_TOPMOST
            else { SetWindowPos(Handle, new IntPtr(-2), 0, 0, 0, 0, 0x13); SetWindowPos(Handle, new IntPtr(1), 0, 0, 0, 0, 0x13); }
        }

        float P(float v) { return v * s; }
        Font F(float px, FontStyle st = FontStyle.Regular, string fam = "Segoe UI") {
            string k = fam + px + st; Font f;
            if (!fonts.TryGetValue(k, out f)) { try { f = fam == "glyph" ? new Font(ff, P(px), st, GraphicsUnit.Pixel) : new Font(fam, P(px), st, GraphicsUnit.Pixel); } catch { f = new Font("Segoe UI", P(px), st, GraphicsUnit.Pixel); } fonts[k] = f; }
            return f;
        }
        Font Gl(float px) { return F(px, FontStyle.Regular, "glyph"); }
        static Dictionary<string, object> Prefs() { return Store.Obj("valo.prefs"); }
        public static bool ForceAll;   // dev: desk-shot <file> all
        static bool On(string id) { if (ForceAll) return true; object o; var d = Jx.D(Prefs(), "deskW"); return d.TryGetValue(id, out o) && o is bool ? (bool)o : (DEF.ContainsKey(id) ? DEF[id] : true); }

        void Tick() {
            if (BarState.Changed(ref seen)) th = Theme.FromState();
            bool want = Jx.B(Prefs(), "deskWidgets", false);
            if (want != shown) {
                shown = want;
                if (want) { th = Theme.FromState(); Show(); SetWindowPos(Handle, new IntPtr(1), 0, 0, 0, 0, 0x13); } else Hide();
            }
            if (!shown) return;
            Sample(); Art();
            var bmp = Render(); Push(bmp); bmp.Dispose();
        }

        // ---- data
        void Sample() {
            long idle, kern, user;
            if (GetSystemTimes(out idle, out kern, out user)) {
                long total = kern + user;
                if (lastTotal > 0 && total > lastTotal) cpu = 100f * (1 - (float)(idle - lastIdle) / (total - lastTotal));
                lastIdle = idle; lastTotal = total;
            }
            var m = new MEMSTAT { len = (uint)Marshal.SizeOf(typeof(MEMSTAT)) };
            if (GlobalMemoryStatusEx(ref m)) { ram = m.load; swap = m.pageTotal > 0 ? 100f * (m.pageTotal - m.pageAvail) / m.pageTotal : 0; }
            try {
                string sys = Path.GetPathRoot(Environment.SystemDirectory); var d = new DriveInfo(sys);
                disk = 100f * (1 - (float)d.AvailableFreeSpace / d.TotalSize); diskName = sys.TrimEnd('\\');
            } catch { }
            if (shown && !On("net")) return;   // the adapter list is the costly part
            try {
                long rx = 0, tx = 0;
                foreach (var n in NetworkInterface.GetAllNetworkInterfaces()) {
                    if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    var st = n.GetIPv4Statistics(); rx += st.BytesReceived; tx += st.BytesSent;
                }
                double dt = (DateTime.UtcNow - netAt).TotalSeconds;
                if (netRx > 0 && dt > 0.2) { rxRate = Math.Max(0, (rx - netRx) / dt); txRate = Math.Max(0, (tx - netTx) / dt); }
                netRx = rx; netTx = tx; netAt = DateTime.UtcNow;
            } catch { }
        }
        void Art() {
            string key = Media.Has ? Media.Title + "|" + Media.Artist : "";
            if (key == artKey) return;
            artKey = key; if (art != null) { art.Dispose(); art = null; } tint = null;
            if (key == "") return;
            PackPs.Run(this, "valo-cc.ps1", "-Action art", j => {
                string a = PackPs.S(j, "art"); if (a == null || key != artKey) return;
                art = PackPs.DataImage(a); tint = Tint(art as Bitmap);
            });
        }
        // the most colourful part of the cover
        static Color? Tint(Bitmap b) {
            if (b == null) return null;
            try {
                using (var sm = new Bitmap(b, 24, 24)) {
                    Color best = Color.Empty; double bs = -1;
                    for (int y = 0; y < 24; y++) for (int x = 0; x < 24; x++) {
                        Color c = sm.GetPixel(x, y); int mx = Math.Max(c.R, Math.Max(c.G, c.B)), mn = Math.Min(c.R, Math.Min(c.G, c.B));
                        double sat = mx > 0 ? (mx - mn) / (double)mx : 0, sc = sat * mx / 255.0;
                        if (mx > 70 && sc > bs) { bs = sc; best = c; }
                    }
                    if (bs < 0.18) return null;
                    double k = Math.Min(255.0 / Math.Max(best.R, Math.Max(best.G, best.B)), 1.35);
                    return Color.FromArgb(Math.Min(255, (int)(best.R * k)), Math.Min(255, (int)(best.G * k)), Math.Min(255, (int)(best.B * k)));
                }
            } catch { return null; }
        }

        // ---- drawing
        const float CW = 320, PAD = 16, GAP = 12;
        Color CardBg() {
            if (style == "solid") return Color.FromArgb(245, th.Solid);
            if (style == "clear") return Color.Transparent;
            bool light = th.Solid.GetBrightness() > 0.5f;
            return Color.FromArgb(light ? 170 : 150, th.Solid);
        }
        public Bitmap Render() {
            style = Jx.S(Prefs(), "deskStyle", "glass");
            var scr = Screen.PrimaryScreen.WorkingArea;
            int W = (int)P(CW + 24), H = Math.Max(200, offscreen ? 2000 : scr.Height - (int)P(30));
            var bmp = new Bitmap(W, H, PixelFormat.Format32bppPArgb);
            float y = P(4); hits = new List<DeskHit>();
            using (var g = Graphics.FromImage(bmp)) {
                g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit; g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                float x = P(12);
                foreach (string id in new[] { "clock", "music", "weather", "sys", "battery", "net", "cal", "events", "prog", "clocks", "note", "quote" }) {
                    if (!On(id)) continue;
                    float h = Card(g, id, x, y, true);   // measure
                    if (h <= 0) continue;
                    if (y + h > H - P(4)) break;
                    Panel(g, id, x, y, h);
                    Card(g, id, x, y, false);
                    y += h + P(GAP);
                }
            }
            int used = Math.Max(1, (int)Math.Ceiling(y));
            if (offscreen) { var c = bmp.Clone(new Rectangle(0, 0, W, Math.Min(H, used)), PixelFormat.Format32bppArgb); bmp.Dispose(); return c; }
            Size = new Size(W, used); Location = new Point(scr.Right - W - (int)P(18), scr.Top + (int)P(14));
            return bmp;
        }
        void Panel(Graphics g, string id, float x, float y, float h) {
            var r = new RectangleF(x, y, P(CW), h); float rad = P(Math.Max(10, Math.Min(22, th.Radius + 4)));
            Color bg = CardBg();
            if (id == "music" && tint.HasValue && style != "clear") bg = Color.FromArgb(bg.A, Theme.Mix(bg, tint.Value, 0.28f));
            if (style == "clear") return;
            using (var p = BarForm.Round(r, rad)) {
                // soft shadow
                for (int i = 3; i >= 1; i--) using (var sp = BarForm.Round(new RectangleF(r.X - i, r.Y - i + 2 * i, r.Width + 2 * i, r.Height + 2 * i), rad + i)) using (var sb = new SolidBrush(Color.FromArgb(10, 0, 0, 0))) g.FillPath(sb, sp);
                using (var b = new SolidBrush(bg)) g.FillPath(b, p);
                if (style == "glass") {
                    using (var lg = new LinearGradientBrush(r, Color.FromArgb(34, 255, 255, 255), Color.FromArgb(4, 255, 255, 255), 70f)) g.FillPath(lg, p);
                    using (var pen = new Pen(Color.FromArgb(46, 255, 255, 255), 1f)) g.DrawPath(pen, p);
                }
            }
        }
        // draws one card (or only measures it): returns its height, 0 = nothing to show
        float Card(Graphics g, string id, float x, float y, bool measure) {
            float w = P(CW), ix = x + P(PAD), iw = w - P(PAD * 2), iy = y + P(PAD);
            Color tx = style == "clear" ? Color.White : th.Text, mu = style == "clear" ? Color.FromArgb(210, 255, 255, 255) : th.Muted, ac = th.Accent;
            DateTime n = DateTime.Now;
            switch (id) {
                case "clock": {
                    if (!measure) {
                        Txt(g, n.ToString("HH:mm"), F(64, FontStyle.Regular, "Segoe UI Light"), tx, ix - P(3), iy - P(8));
                        Txt(g, Cap(n.ToString("dddd, d MMMM", UK)), F(16), mu, ix, iy + P(70));
                        Hit(x, y, w, P(124), () => ValoCc.Toggle("day"));
                    }
                    return P(124);
                }
                case "music": {
                    if (!Media.Has) return 0;
                    float h = P(PAD * 2 + 64 + 14 + 6 + 16 + 34);
                    if (measure) return h;
                    Color acc = tint ?? ac;
                    var ar = new RectangleF(ix, iy, P(64), P(64));
                    using (var p = BarForm.Round(ar, P(10))) {
                        if (art != null) { var st = g.Save(); g.SetClip(p); g.DrawImage(art, ar); g.Restore(st); }
                        else { using (var b = new SolidBrush(Color.FromArgb(60, acc))) g.FillPath(b, p); Ctr(g, G(0xF075A), Gl(28), acc, ar); }
                    }
                    float tx0 = ix + P(78), tw = iw - P(78);
                    Txt(g, Media.Playing ? "ЗАРАЗ ГРАЄ" : "ПАУЗА", F(11, FontStyle.Bold), acc, tx0, iy + P(2));
                    Txt(g, Fit(g, Media.Title.Length > 0 ? Media.Title : "Без назви", F(16, FontStyle.Bold), tw), F(16, FontStyle.Bold), tx, tx0, iy + P(18));
                    string sub = Media.Artist.Replace(" - Topic", ""); if (Media.Album.Length > 0) sub += (sub.Length > 0 ? " · " : "") + Media.Album;
                    Txt(g, Fit(g, sub, F(13), tw), F(13), mu, tx0, iy + P(42));
                    float py = iy + P(64 + 16);
                    if (Media.Len > 1) {
                        double pos = Media.Now();
                        using (var b = new SolidBrush(Color.FromArgb(50, tx))) using (var p = BarForm.Round(new RectangleF(ix, py, iw, P(4)), P(2))) g.FillPath(b, p);
                        float pw = (float)(iw * Math.Max(0, Math.Min(1, pos / Media.Len)));
                        if (pw > 1) using (var b = new SolidBrush(acc)) using (var p = BarForm.Round(new RectangleF(ix, py, pw, P(4)), P(2))) g.FillPath(b, p);
                        Txt(g, Mmss(pos), F(11), mu, ix, py + P(8)); var ls = Mmss(Media.Len); Txt(g, ls, F(11), mu, ix + iw - Msr(g, ls, F(11)).Width, py + P(8));
                    }
                    float by = py + P(24), cx = ix + iw / 2;
                    Btn(g, G(0xF04AE), cx - P(54), by, P(30), tx, () => Media.Do("prev"));
                    using (var b = new SolidBrush(acc)) g.FillEllipse(b, cx - P(17), by - P(2), P(34), P(34));
                    Btn(g, G(Media.Playing ? 0xF03E4 : 0xF040A), cx - P(17), by - P(2), P(34), th.Ink, () => Media.Do("toggle"));
                    Btn(g, G(0xF04AD), cx + P(24), by, P(30), tx, () => Media.Do("next"));
                    return h;
                }
                case "weather": {
                    var wc = Weather.Cached(); var cur = Jx.D(wc, "cur"); if (cur.Count == 0) return 0;
                    var dl = Jx.D(wc, "daily"); var tl = Jx.L(Jx.V(dl, "time")); string today = n.ToString("yyyy-MM-dd");
                    var days = new List<int>(); for (int i = 0; i < tl.Count && days.Count < 4; i++) if (string.CompareOrdinal(Convert.ToString(tl[i]), today) > 0) days.Add(i);
                    float h = P(PAD * 2 + 52) + (days.Count > 0 ? P(70) : 0);
                    if (measure) return h;
                    int code = (int)Jx.N(cur, "weather_code", 0); bool day = Jx.N(cur, "is_day", 1) != 0;
                    Txt(g, Weather.Glyph(code, day), Gl(40), ac, ix - P(2), iy);
                    Txt(g, Math.Round(Jx.N(cur, "temperature_2m", 0)) + "°", F(34, FontStyle.Regular, "Segoe UI Light"), tx, ix + P(56), iy - P(4));
                    Txt(g, Fit(g, Jx.S(wc, "place", "") + " · " + Weather.Text(code), F(13), iw - P(56)), F(13), mu, ix + P(58), iy + P(38));
                    float cw = iw / 4f, dy = iy + P(66);
                    for (int k = 0; k < days.Count; k++) {
                        int i = days[k]; DateTime dd; DateTime.TryParse(Convert.ToString(tl[i]), CultureInfo.InvariantCulture, DateTimeStyles.None, out dd);
                        float cx = ix + cw * k; var cr = new RectangleF(cx, dy, cw, P(16));
                        Ctr(g, dd.ToString("ddd", UK), F(12), mu, cr);
                        Ctr(g, Weather.Glyph((int)Num(dl, "weather_code", i), true), Gl(20), tx, new RectangleF(cx, dy + P(18), cw, P(24)));
                        Ctr(g, Math.Round(Num(dl, "temperature_2m_max", i)) + "° " + Math.Round(Num(dl, "temperature_2m_min", i)) + "°", F(12), tx, new RectangleF(cx, dy + P(44), cw, P(16)));
                    }
                    if (!measure) Hit(x, y, w, h, () => ValoCc.Toggle("day"));
                    return h;
                }
                case "sys": {
                    float h = P(PAD * 2 + 22 + 84);
                    if (measure) return h;
                    Head(g, 0xF061A, "Система", ix, iy, mu);
                    float cw = iw / 4f;
                    Ring(g, ix + cw * 0, iy + P(26), cw, cpu, "Процесор", cpu > 85, tx, mu);
                    Ring(g, ix + cw * 1, iy + P(26), cw, ram, "Пам'ять", ram > 85, tx, mu);
                    Ring(g, ix + cw * 2, iy + P(26), cw, disk, "Диск " + diskName, disk > 90, tx, mu);
                    Ring(g, ix + cw * 3, iy + P(26), cw, swap, "Підкачка", swap > 90, tx, mu);
                    Hit(x, y, w, h, () => { try { Process.Start("taskmgr.exe"); } catch { } });
                    return h;
                }
                case "battery": {
                    var ps = SystemInformation.PowerStatus; if (ps.BatteryChargeStatus.HasFlag(BatteryChargeStatus.NoSystemBattery) || ps.BatteryLifePercent > 1.01f) return 0;
                    float h = P(PAD * 2 + 44); if (measure) return h;
                    int pct = (int)Math.Round(ps.BatteryLifePercent * 100); bool ch = ps.PowerLineStatus == PowerLineStatus.Online;
                    Txt(g, G(ch ? 0xF0084 : pct >= 95 ? 0xF0079 : 0xF007A + Math.Max(0, Math.Min(8, (int)Math.Round(pct / 10.0) - 1))), Gl(36), pct <= 15 && !ch ? Color.FromArgb(255, 240, 90, 90) : ac, ix, iy);
                    Txt(g, pct + "%", F(26, FontStyle.Regular, "Segoe UI Light"), tx, ix + P(50), iy - P(4));
                    int sec = ps.BatteryLifeRemaining;
                    Txt(g, ch ? "заряджається" : sec > 0 ? "залишилось ~" + (sec >= 3600 ? sec / 3600 + " год " : "") + (sec % 3600) / 60 + " хв" : "від батареї", F(13), mu, ix + P(52), iy + P(28));
                    return h;
                }
                case "net": {
                    float h = P(PAD * 2 + 22 + 44); if (measure) return h;
                    Head(g, 0xF05A9, "Мережа", ix, iy, mu);
                    string nm = Net.Kind == 1 ? Net.Ssid : Net.Kind == 2 ? "Ethernet" : "немає"; Txt(g, nm, F(12), mu, ix + iw - Msr(g, nm, F(12)).Width, iy);
                    Txt(g, G(0xF0045) + "  ", Gl(14), ac, ix, iy + P(28)); Txt(g, "Завантаження", F(13), tx, ix + P(22), iy + P(28)); var a = Rate(rxRate); Txt(g, a, F(13, FontStyle.Bold), tx, ix + iw - Msr(g, a, F(13, FontStyle.Bold)).Width, iy + P(28));
                    Txt(g, G(0xF005D) + "  ", Gl(14), ac, ix, iy + P(50)); Txt(g, "Відвантаження", F(13), tx, ix + P(22), iy + P(50)); var b2 = Rate(txRate); Txt(g, b2, F(13, FontStyle.Bold), tx, ix + iw - Msr(g, b2, F(13, FontStyle.Bold)).Width, iy + P(50));
                    return h;
                }
                case "cal": {
                    var first = new DateTime(n.Year, n.Month, 1); int lead = ((int)first.DayOfWeek + 6) % 7, dim = DateTime.DaysInMonth(n.Year, n.Month);
                    int weeks = (lead + dim + 6) / 7; float cell = iw / 7f, rowH = P(28);
                    float h = P(PAD * 2 + 24 + 22) + rowH * weeks;
                    if (measure) return h;
                    Txt(g, Cap(n.ToString("MMMM yyyy", UK)), F(14, FontStyle.Bold), tx, ix, iy);
                    var evDays = new HashSet<DateTime>(DeskEvents().Select(e => Jx.Local(e.Key).Date));
                    for (int i = 0; i < 7; i++) Ctr(g, new DateTime(2024, 1, 1 + i).ToString("ddd", UK).Substring(0, 2), F(11), mu, new RectangleF(ix + cell * i, iy + P(26), cell, P(16)));
                    var start = first.AddDays(-lead);
                    for (int i = 0; i < weeks * 7; i++) {
                        var d = start.AddDays(i); var cr = new RectangleF(ix + cell * (i % 7), iy + P(46) + rowH * (i / 7), cell, rowH);
                        bool today = d.Date == n.Date, out_ = d.Month != n.Month, we = d.DayOfWeek == DayOfWeek.Saturday || d.DayOfWeek == DayOfWeek.Sunday;
                        if (today) using (var b = new SolidBrush(ac)) g.FillEllipse(b, cr.X + cr.Width / 2 - P(12), cr.Y + P(1), P(24), P(24));
                        Color c = today ? th.Ink : out_ ? Color.FromArgb(90, tx) : we ? mu : tx;
                        Ctr(g, d.Day.ToString(), F(13, today ? FontStyle.Bold : FontStyle.Regular), c, new RectangleF(cr.X, cr.Y + P(1), cr.Width, P(24)));
                        if (evDays.Contains(d.Date) && !today) using (var b = new SolidBrush(ac)) g.FillEllipse(b, cr.X + cr.Width / 2 - P(2), cr.Y + P(23), P(4), P(4));
                    }
                    Hit(x, y, w, h, () => ValoCc.Toggle("day"));
                    return h;
                }
                case "events": {
                    double now = Jx.Now();
                    var items = DeskEvents().Where(e => e.Key >= now - 3600e3).OrderBy(e => e.Key).Take(4).ToList();
                    if (items.Count == 0) return 0;
                    float h = P(PAD * 2 + 22) + P(24) * items.Count; if (measure) return h;
                    Head(g, 0xF00F0, "Найближче", ix, iy, mu);
                    for (int i = 0; i < items.Count; i++) {
                        var d = Jx.Local(items[i].Key); string t = (d.Date == n.Date ? "" : d.ToString("d MMM", UK) + " ") + d.ToString("HH:mm");
                        float ry = iy + P(26) + P(24) * i; var tf = F(13, FontStyle.Bold);
                        Txt(g, t, tf, ac, ix, ry); float tw2 = Math.Max(P(48), Msr(g, t, tf).Width + P(10));
                        Txt(g, Fit(g, items[i].Value, F(13), iw - tw2), F(13), tx, ix + tw2, ry);
                    }
                    Hit(x, y, w, h, () => ValoCc.Toggle("day"));
                    return h;
                }
                case "prog": {
                    float h = P(PAD * 2 + 22) + P(24) * 4; if (measure) return h;
                    Head(g, 0xF051F, "Прогрес", ix, iy, mu);
                    var dayStart = n.Date; var wk = n.Date.AddDays(-(((int)n.DayOfWeek + 6) % 7)); var mo = new DateTime(n.Year, n.Month, 1); var yr = new DateTime(n.Year, 1, 1);
                    var parts = new[] {
                        new KeyValuePair<string, double>("День", (n - dayStart).TotalDays), new KeyValuePair<string, double>("Тиждень", (n - wk).TotalDays / 7),
                        new KeyValuePair<string, double>("Місяць", (n - mo).TotalDays / DateTime.DaysInMonth(n.Year, n.Month)), new KeyValuePair<string, double>("Рік", (n - yr).TotalDays / (yr.AddYears(1) - yr).TotalDays) };
                    for (int i = 0; i < 4; i++) {
                        float ry = iy + P(26) + P(24) * i; Txt(g, parts[i].Key, F(13), tx, ix, ry);
                        float bx = ix + P(72), bw = iw - P(72 + 44);
                        using (var b = new SolidBrush(Color.FromArgb(46, tx))) using (var p = BarForm.Round(new RectangleF(bx, ry + P(6), bw, P(6)), P(3))) g.FillPath(b, p);
                        float fw = (float)(bw * Math.Max(0, Math.Min(1, parts[i].Value)));
                        if (fw > 1) using (var b = new SolidBrush(ac)) using (var p = BarForm.Round(new RectangleF(bx, ry + P(6), fw, P(6)), P(3))) g.FillPath(b, p);
                        string pc = Math.Floor(parts[i].Value * 100) + "%"; Txt(g, pc, F(12), mu, ix + iw - Msr(g, pc, F(12)).Width, ry + P(1));
                    }
                    return h;
                }
                case "clocks": {
                    var cl = Tz.Clocks().Take(5).ToList(); if (cl.Count == 0) return 0;
                    float h = P(PAD * 2 + 22) + P(24) * cl.Count; if (measure) return h;
                    Head(g, 0xF01E7, "Світовий час", ix, iy, mu);
                    int here = (int)TimeZoneInfo.Local.GetUtcOffset(DateTime.UtcNow).TotalMinutes;
                    for (int i = 0; i < cl.Count; i++) {
                        int? off = Tz.Offset((string)cl[i][1]); float ry = iy + P(26) + P(24) * i;
                        Txt(g, (string)cl[i][0], F(13), tx, ix, ry);
                        if (off == null) continue;
                        string t = DateTime.UtcNow.AddMinutes(off.Value).ToString("HH:mm"); int dh = (int)Math.Round((off.Value - here) / 60.0);
                        string df = dh == 0 ? "тут" : (dh > 0 ? "+" : "") + dh + " год";
                        var dfF = F(11); float dw = Msr(g, df, dfF).Width; Txt(g, df, dfF, mu, ix + iw - dw, ry + P(2));
                        var tf = F(14, FontStyle.Bold); Txt(g, t, tf, tx, ix + iw - dw - P(8) - Msr(g, t, tf).Width, ry);
                    }
                    return h;
                }
                case "note": {
                    string note = (Store.Get("valo.notes") ?? "").Trim(); if (note.Length == 0) return 0;
                    var nf = F(13); var sz = g.MeasureString(note, nf, (int)iw); float th2 = Math.Min(sz.Height, P(18) * 8);
                    float h = P(PAD * 2 + 22) + th2; if (measure) return h;
                    Head(g, 0xF039B, "Нотатка", ix, iy, mu);
                    using (var b = new SolidBrush(tx)) g.DrawString(note, nf, b, new RectangleF(ix, iy + P(24), iw, th2), new StringFormat { Trimming = StringTrimming.EllipsisWord });
                    Hit(x, y, w, h, () => ValoCc.Toggle("day"));
                    return h;
                }
                case "quote": {
                    string q = PROVERBS[n.DayOfYear % PROVERBS.Length]; var qf = F(15, FontStyle.Italic);
                    var sz = g.MeasureString(q, qf, (int)iw); float h = P(PAD * 2 + 22) + sz.Height; if (measure) return h;
                    Head(g, 0xF0757, "Прислів'я дня", ix, iy, mu);
                    using (var b = new SolidBrush(tx)) g.DrawString(q, qf, b, new RectangleF(ix, iy + P(24), iw, sz.Height + 2));
                    return h;
                }
            }
            return 0;
        }
        // reminders + calendar: (ms, text)
        static List<KeyValuePair<double, string>> DeskEvents() {
            var l = new List<KeyValuePair<double, string>>();
            foreach (var r in Jx.L(Store.J("valo.reminders"))) { var d = r as Dictionary<string, object>; l.Add(new KeyValuePair<double, string>(Jx.N(d, "at", 0), Jx.S(d, "text", ""))); }
            foreach (var e in Jx.L(Jx.V(Store.Obj("valo.ics"), "events"))) { var d = e as Dictionary<string, object>; l.Add(new KeyValuePair<double, string>(Jx.N(d, "s", 0), Jx.S(d, "t", ""))); }
            return l;
        }
        static double Num(Dictionary<string, object> d, string k, int i) { var l = Jx.L(Jx.V(d, k)); try { return i < l.Count && l[i] != null ? Convert.ToDouble(l[i], CultureInfo.InvariantCulture) : 0; } catch { return 0; } }
        void Head(Graphics g, int glyph, string t, float x, float y, Color c) { Txt(g, G(glyph), Gl(13), th.Accent, x, y + P(1)); Txt(g, t.ToUpper(UK), F(11, FontStyle.Bold), c, x + P(22), y + P(1)); }
        void Ring(Graphics g, float x, float y, float w, float v, string label, bool hot, Color tx, Color mu) {
            float d = P(52), cx = x + w / 2, r = d / 2; var rr = new RectangleF(cx - r, y, d, d);
            using (var p = new Pen(Color.FromArgb(46, tx), P(5))) g.DrawEllipse(p, RectangleF.Inflate(rr, -P(3), -P(3)));
            float sweep = 360f * Math.Max(0, Math.Min(100, v)) / 100f;
            if (sweep > 0.5f) using (var p = new Pen(hot ? Color.FromArgb(255, 240, 100, 90) : th.Accent, P(5)) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawArc(p, RectangleF.Inflate(rr, -P(3), -P(3)), -90, sweep);
            Ctr(g, (int)Math.Round(v) + "%", F(12, FontStyle.Bold), tx, rr);
            Ctr(g, label, F(11), mu, new RectangleF(x - P(4), y + d + P(6), w + P(8), P(16)));
        }
        void Btn(Graphics g, string glyph, float x, float y, float sz, Color c, Action a) { var r = new RectangleF(x, y, sz, sz); Ctr(g, glyph, Gl(sz * 0.62f / s), c, r); hits.Add(new DeskHit { R = r, Do = a }); }
        void Hit(float x, float y, float w, float h, Action a) { hits.Add(new DeskHit { R = new RectangleF(x, y, w, h), Do = a }); }
        static readonly StringFormat SF = (StringFormat)StringFormat.GenericTypographic.Clone();
        static SizeF Msr(Graphics g, string t, Font f) { SF.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces; return g.MeasureString(t, f, 10000, SF); }
        void Txt(Graphics g, string t, Font f, Color c, float x, float y) {
            if (style == "clear") using (var sb = new SolidBrush(Color.FromArgb(110, 0, 0, 0))) g.DrawString(t, f, sb, x + P(1), y + P(1.5f), SF);
            using (var b = new SolidBrush(c)) g.DrawString(t, f, b, x, y, SF);
        }
        void Ctr(Graphics g, string t, Font f, Color c, RectangleF r) { var sz = Msr(g, t, f); Txt(g, t, f, c, r.X + (r.Width - sz.Width) / 2, r.Y + (r.Height - sz.Height) / 2); }
        static string Fit(Graphics g, string t, Font f, float w) {
            t = t ?? ""; if (Msr(g, t, f).Width <= w) return t;
            while (t.Length > 1 && Msr(g, t + "…", f).Width > w) t = t.Substring(0, t.Length - 1);
            return t.TrimEnd() + "…";
        }
        static string G(int cp) { return char.ConvertFromUtf32(cp); }
        static string Cap(string t) { return string.IsNullOrEmpty(t) ? t : char.ToUpper(t[0], UK) + t.Substring(1); }
        static string Mmss(double sec) { int v = (int)Math.Max(0, Math.Round(sec)); return v / 60 + ":" + (v % 60).ToString("00"); }
        static string Rate(double bytes) { double v = bytes * 8; return v >= 1e9 ? (v / 1e9).ToString("0.0") + " Гбіт/с" : v >= 1e6 ? (v / 1e6).ToString("0.0") + " Мбіт/с" : Math.Round(v / 1e3) + " кбіт/с"; }

        void Push(Bitmap bmp) {
            IntPtr sdc = GetDC(IntPtr.Zero), mdc = CreateCompatibleDC(sdc), hb = bmp.GetHbitmap(Color.FromArgb(0)), old = SelectObject(mdc, hb);
            var sz = new Size(Width, Height); var src = new Point(0, 0); var dst = new Point(Left, Top);
            var bl = new BLEND { Op = 0, Flags = 0, Alpha = 255, Format = 1 };
            UpdateLayeredWindow(Handle, sdc, ref dst, ref sz, mdc, ref src, 0, ref bl, 2);
            SelectObject(mdc, old); DeleteObject(hb); DeleteDC(mdc); ReleaseDC(IntPtr.Zero, sdc);
        }
        protected override void OnMouseClick(MouseEventArgs e) {
            if (e.Button != MouseButtons.Left) return;
            var h = hits.LastOrDefault(x => x.R.Contains(e.Location));
            if (h != null) { h.Do(); BeginInvoke((Action)Tick); }
        }
        protected override void OnMouseMove(MouseEventArgs e) { Cursor = hits.Any(x => x.R.Contains(e.Location)) ? Cursors.Hand : Cursors.Default; }
    }

    // ---------------------------------------------------------------- screensaver
    static class Saver {
        static List<SaverForm> forms = new List<SaverForm>();
        public static void Init() {
            if (!Hub.Active) return;
            Hub.Event += (ty, m) => { if (ty == "idle") { if (Jx.B(m, "on", false)) Show(); else Hide(); } };
        }
        public static void Show() {
            if (forms.Count > 0) return;
            foreach (var sc in Screen.AllScreens) { var f = new SaverForm(sc); forms.Add(f); f.Show(); }
            Cursor.Hide();
        }
        public static void Hide() {
            if (forms.Count == 0) return;
            foreach (var f in forms) { try { f.Close(); f.Dispose(); } catch { } }
            forms.Clear(); Cursor.Show();
        }
        // valo.exe saver [show|shot <file>]: try it now (own process; any key or mouse ends it)
        public static string Command(string sub) {
            if (sub == "show") {
                Store.Load(); BarState.Load(); W.SetProcessDPIAware(); Application.EnableVisualStyles();
                var f = new SaverForm(Screen.PrimaryScreen); f.FormClosed += (a, b) => Application.ExitThread(); Cursor.Hide();
                Application.Run(f); return "{\"ok\":true}";
            }
            return "{\"ok\":false}";
        }
        public static string Shot(string file) {
            BarState.Load();
            using (var f = new SaverForm(Screen.PrimaryScreen)) { var b = f.Frame(f.Width, f.Height, 6.0); b.Save(file, ImageFormat.Png); b.Dispose(); }
            return "{\"ok\":true}";
        }
    }

    // the frame is drawn with plain GDI (StretchBlt / AlphaBlend, fast on any GPU driver); GDI+ scaling a full-screen picture
    // 15 times a second took a whole CPU core (1.33.0). The text layer is drawn once a minute; the fade-in is the window's opacity.
    class SaverForm : Form {
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
        [DllImport("gdi32.dll")] static extern int SetStretchBltMode(IntPtr dc, int mode);
        [DllImport("gdi32.dll")] static extern bool SetBrushOrgEx(IntPtr dc, int x, int y, IntPtr old);
        [DllImport("gdi32.dll")] static extern bool StretchBlt(IntPtr d, int x, int y, int w, int h, IntPtr s, int sx, int sy, int sw, int sh, int rop);
        [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr d, int x, int y, int w, int h, IntPtr s, int sx, int sy, int rop);
        [DllImport("msimg32.dll")] static extern bool AlphaBlend(IntPtr d, int x, int y, int w, int h, IntPtr s, int sx, int sy, int sw, int sh, int blend);

        readonly Screen scr; Bitmap pic; Theme th; readonly bool primary;
        readonly System.Windows.Forms.Timer anim = new System.Windows.Forms.Timer();
        readonly Stopwatch clock = Stopwatch.StartNew(); Point start; bool moved;
        IntPtr picDC, picBmp, picOld, backDC, backBmp, backOld, ovDC, ovBmp, ovOld; string ovKey; int ovTop;
        public SaverForm(Screen sc) {
            scr = sc; primary = sc.Primary;
            Text = "valo saver"; FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; TopMost = true;
            BackColor = Color.Black; Bounds = sc.Bounds; KeyPreview = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.Opaque | ControlStyles.UserPaint, true); DoubleBuffered = false;
            th = Theme.FromState();
            string wall = Themes.WallOf(BarState.Str("theme", "id") ?? "sakura");
            string f = Path.Combine(Paths.Data, "wallpapers", "valo-" + wall, "lock.png");
            if (!File.Exists(f)) f = Path.Combine(Paths.Data, "wallpapers", "valo-sakura", "lock.png");
            try { if (File.Exists(f)) using (var src = Image.FromFile(f)) pic = Cover(src, (int)(Bounds.Width * 1.12), (int)(Bounds.Height * 1.12)); } catch { }
            if (pic == null) {   // no picture: the theme's gradient, still drifting
                pic = new Bitmap((int)(Bounds.Width * 1.12), (int)(Bounds.Height * 1.12), PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(pic)) using (var b = new LinearGradientBrush(new Rectangle(0, 0, pic.Width, pic.Height), Theme.Mix(th.Solid, Color.Black, 0.3f), Theme.Mix(th.Accent2, Color.Black, 0.55f), 60f)) g.FillRectangle(b, 0, 0, pic.Width, pic.Height);
            }
            // smooth on mains power, a still picture on battery
            // the drift is a few pixels a second: 10 frames a second are plenty (the fade-in is only the window opacity)
            int every = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Offline ? 1000 : 100; long last = 0;
            anim.Interval = 40;
            anim.Tick += (a, b) => {
                double t = clock.Elapsed.TotalSeconds; if (t < 1.3) Opacity = Math.Min(1, t / 1.2); else anim.Interval = every;
                long ms = clock.ElapsedMilliseconds; if (ms - last >= every) { last = ms; Invalidate(); }
            };
            start = Cursor.Position; Opacity = 0;
        }
        protected override void OnShown(EventArgs e) { base.OnShown(e); anim.Start(); }
        protected override void OnFormClosed(FormClosedEventArgs e) {
            anim.Stop();
            if (picDC != IntPtr.Zero) { SelectObject(picDC, picOld); DeleteObject(picBmp); DeleteDC(picDC); }
            if (backDC != IntPtr.Zero) { SelectObject(backDC, backOld); DeleteObject(backBmp); DeleteDC(backDC); }
            FreeOverlay();
            if (pic != null) pic.Dispose(); base.OnFormClosed(e);
        }
        void FreeOverlay() { if (ovDC != IntPtr.Zero) { SelectObject(ovDC, ovOld); DeleteObject(ovBmp); DeleteDC(ovDC); ovDC = IntPtr.Zero; } }
        static Bitmap Cover(Image src, int w, int h) {
            var b = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(b)) {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                float k = Math.Max((float)w / src.Width, (float)h / src.Height); float sw = src.Width * k, sh = src.Height * k;
                g.DrawImage(src, (w - sw) / 2, (h - sh) / 2, sw, sh);
            }
            return b;
        }
        // the part of the picture on screen at time t: a slow pan, 70 s back and forth (the picture is scaled once, so a frame is a plain copy)
        Point Pan(double t) {
            double k = (1 - Math.Cos(t / 70.0 * Math.PI)) / 2;
            return new Point((int)Math.Round((pic.Width - Width) * (0.15 + 0.7 * k)), (int)Math.Round((pic.Height - Height) * (0.7 - 0.4 * k)));
        }
        protected override void OnPaintBackground(PaintEventArgs e) { }
        protected override void OnPaint(PaintEventArgs e) {
            int W = Width, H = Height; IntPtr hdc = e.Graphics.GetHdc();
            try {
                if (picDC == IntPtr.Zero) {
                    picDC = CreateCompatibleDC(hdc); picBmp = pic.GetHbitmap(Color.Black); picOld = SelectObject(picDC, picBmp);
                    backDC = CreateCompatibleDC(hdc); backBmp = CreateCompatibleBitmap(hdc, W, H); backOld = SelectObject(backDC, backBmp);
                }
                var v = Pan(clock.Elapsed.TotalSeconds);
                BitBlt(backDC, 0, 0, W, H, picDC, v.X, v.Y, 0x00CC0020);
                Overlay(hdc, W, H);
                if (ovDC != IntPtr.Zero) AlphaBlend(backDC, 0, ovTop, W, H - ovTop, ovDC, 0, 0, W, H - ovTop, 255 << 16 | 1 << 24);
                BitBlt(hdc, 0, 0, W, H, backDC, 0, 0, 0x00CC0020);
            } finally { e.Graphics.ReleaseHdc(hdc); }
        }
        // shade + clock + date (primary) or a plain dim (other screens), premultiplied, redrawn when the minute changes
        void Overlay(IntPtr hdc, int W, int H) {
            string key = primary ? DateTime.Now.ToString("HH:mm") : "dim";
            if (key == ovKey && ovDC != IntPtr.Zero) return;
            ovKey = key; FreeOverlay();
            ovTop = primary ? H / 3 : 0;
            using (var b = new Bitmap(W, H - ovTop, PixelFormat.Format32bppPArgb)) {
                using (var g = Graphics.FromImage(b)) { g.TranslateTransform(0, -ovTop); DrawText(g, W, H); }
                ovDC = CreateCompatibleDC(hdc); ovBmp = b.GetHbitmap(Color.FromArgb(0)); ovOld = SelectObject(ovDC, ovBmp);
            }
        }
        void DrawText(Graphics g, int W, int H) {
            g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            if (!primary) { using (var dim = new SolidBrush(Color.FromArgb(120, 0, 0, 0))) g.FillRectangle(dim, 0, 0, W, H); return; }
            using (var shade = new LinearGradientBrush(new Rectangle(0, H / 3 - 2, W, H - H / 3 + 4), Color.FromArgb(0, 0, 0, 0), Color.FromArgb(150, 0, 0, 0), 90f)) { shade.WrapMode = WrapMode.TileFlipXY; g.FillRectangle(shade, 0, H / 3, W, H - H / 3); }
            var now = DateTime.Now; float x = W * 0.07f, bottom = H * 0.84f;
            using (var tf = new Font("Segoe UI Light", H * 0.15f, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var df = new Font("Segoe UI", H * 0.026f, FontStyle.Regular, GraphicsUnit.Pixel)) {
                string tt = now.ToString("HH:mm"), dd = now.ToString("dddd, d MMMM", new CultureInfo("uk-UA")).ToLower();
                var sf = StringFormat.GenericTypographic; var ts = g.MeasureString(tt, tf, 10000, sf); var ds = g.MeasureString(dd, df, 10000, sf);
                float ty = bottom - ds.Height - H * 0.014f - ts.Height;
                using (var sh = new SolidBrush(Color.FromArgb(70, 0, 0, 0))) g.DrawString(tt, tf, sh, x + 2, ty + 3, sf);
                using (var b = new SolidBrush(Color.White)) g.DrawString(tt, tf, b, x, ty, sf);
                using (var b = new SolidBrush(Color.FromArgb(200, 255, 255, 255))) g.DrawString(dd, df, b, x + H * 0.006f, bottom - ds.Height, sf);
            }
        }
        // dev picture (saver-shot): the same frame through GDI+
        public Bitmap Frame(int w, int h, double t) {
            var b = new Bitmap(w, h);
            using (var g = Graphics.FromImage(b)) { var v = Pan(t); g.InterpolationMode = InterpolationMode.Bilinear; g.DrawImage(pic, new RectangleF(0, 0, w, h), new RectangleF(v.X, v.Y, Width, Height), GraphicsUnit.Pixel); DrawText(g, w, h); }
            return b;
        }
        void End() { Saver.Hide(); if (!IsDisposed) Close(); }
        protected override void OnMouseMove(MouseEventArgs e) { var p = Cursor.Position; if (!moved && (Math.Abs(p.X - start.X) > 8 || Math.Abs(p.Y - start.Y) > 8)) { moved = true; End(); } }
        protected override void OnMouseDown(MouseEventArgs e) { End(); }
        protected override void OnKeyDown(KeyEventArgs e) { End(); }
    }
}