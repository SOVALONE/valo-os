// valo Pad: a window of its own for phone gamepads (any game, Steam Big Picture, emulators), no valo console needed.
// Compiled by valo-pad-app.ps1. The server is the same as the console's (valo-pad.ps1 / valo-pad.cs, a separate hidden process):
//   valo-pad.ps1 -Start -> {"ok","vigem","url","qr"(png base64)}   then %LOCALAPPDATA%\valo\pad\status.json is read every second.
// The server quits after 15 min with nobody connected; while this window is open it is started again by itself.
// Closing the window: with phones connected valo Pad stays in the tray, otherwise it stops the server and quits.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace ValoPadApp {
    public static class Program {
        public static string Dir;
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string c, string t);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int c);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
        static Mutex one;
        public static void Main(string[] args) {
            bool created; one = new Mutex(true, "valo-pad-app", out created);
            if (!created) {
                // already running (maybe hidden in the tray): bring that window back
                IntPtr h = FindWindow(null, "valo Pad");
                if (h != IntPtr.Zero) { ShowWindow(h, 5); ShowWindow(h, 9); SetForegroundWindow(h); }
                return;
            }
            try { SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.Run(new MainForm(Array.IndexOf(args, "--hidden") >= 0));
        }
    }

    class Pad { public int Slot; public string Name; }

    class MainForm : Form {
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int s);
        static readonly Color Bg = Color.FromArgb(18, 18, 24), Card = Color.FromArgb(28, 28, 36), Line = Color.FromArgb(48, 48, 60),
            Fg = Color.FromArgb(244, 244, 248), Muted = Color.FromArgb(150, 150, 165), Accent = Color.FromArgb(90, 169, 255), Warn = Color.FromArgb(243, 211, 106);
        static readonly Color[] PCOL = { Color.FromArgb(90, 169, 255), Color.FromArgb(243, 123, 123), Color.FromArgb(116, 214, 138), Color.FromArgb(243, 211, 106) };

        readonly string dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "valo\\pad");
        Image qr; string url = "", warn = "", state = "Запускаю…", publicNet = "";
        bool vigem = true, serverUp = false, startHidden, quitting;
        List<Pad> pads = new List<Pad>();
        int prevCount = 0; long lastStart = 0; volatile bool starting;
        float s = 1f, scan = 0f;
        RectangleF btnCopy, btnTray, btnStop, btnNet;
        string hover = null;
        NotifyIcon tray = new NotifyIcon();
        System.Windows.Forms.Timer poll = new System.Windows.Forms.Timer(), anim = new System.Windows.Forms.Timer();
        Font fTitle, fSub, fText, fSmall, fBold, fNum;

        public MainForm(bool hidden) {
            startHidden = hidden;
            Text = "valo Pad";
            s = DeviceDpi / 96f;
            ClientSize = new Size(P(840), P(500));
            FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Bg; ForeColor = Fg;
            DoubleBuffered = true;
            string ff = HasFont("Segoe UI Variable Display") ? "Segoe UI Variable Display" : "Segoe UI";
            fTitle = new Font(ff, 22f, FontStyle.Bold); fSub = new Font(ff, 10.5f); fText = new Font(ff, 10f);
            fSmall = new Font(ff, 8.5f); fBold = new Font(ff, 10f, FontStyle.Bold); fNum = new Font(ff, 9f, FontStyle.Bold);
            Icon = MakeIcon();
            tray.Icon = Icon; tray.Text = "valo Pad"; tray.Visible = true;
            ContextMenuStrip m = new ContextMenuStrip();
            m.Items.Add("Показати QR-код", null, delegate { ShowMe(); });
            m.Items.Add("Вимкнути геймпади", null, delegate { Quit(); });
            tray.ContextMenuStrip = m;
            tray.MouseClick += delegate (object o, MouseEventArgs e) { if (e.Button == MouseButtons.Left) ShowMe(); };

            poll.Interval = 1000; poll.Tick += delegate { ReadStatus(); }; poll.Start();
            anim.Interval = 33; anim.Tick += delegate { scan += 0.012f; if (scan > 1f) scan -= 1f; Invalidate(QrRect()); };
            StartServer();
        }
        int P(float v) { return (int)Math.Round(v * s); }
        static bool HasFont(string n) { using (InstalledFontCollection c = new InstalledFontCollection()) foreach (FontFamily f in c.Families) if (f.Name == n) return true; return false; }

        protected override void OnHandleCreated(EventArgs e) {
            base.OnHandleCreated(e);
            int dark = 1; DwmSetWindowAttribute(Handle, 20, ref dark, 4);           // dark title bar
            int round = 2; DwmSetWindowAttribute(Handle, 33, ref round, 4);         // rounded corners (Windows 11)
            int cap = ColorTranslator.ToWin32(Bg); DwmSetWindowAttribute(Handle, 35, ref cap, 4);   // caption colour = window
        }
        protected override void SetVisibleCore(bool value) {
            if (startHidden && !IsHandleCreated) { CreateHandle(); value = false; startHidden = false; }
            base.SetVisibleCore(value);
        }
        protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (Visible) anim.Start(); else anim.Stop(); }
        void ShowMe() { Show(); WindowState = FormWindowState.Normal; Activate(); if (!starting) StartServer(); }

        protected override void OnFormClosing(FormClosingEventArgs e) {
            if (!quitting && e.CloseReason == CloseReason.UserClosing && pads.Count > 0) {
                // phones are playing: keep going in the tray
                e.Cancel = true; Hide();
                tray.ShowBalloonTip(3000, "valo Pad працює", "Геймпади з телефонів лишаються підключеними. Значок — у треї.", ToolTipIcon.Info);
                return;
            }
            if (!quitting) { quitting = true; StopServer(); }
            tray.Visible = false;
            base.OnFormClosing(e);
        }
        void Quit() { quitting = true; StopServer(); tray.Visible = false; Application.Exit(); }

        // ---------- the server (valo-pad.ps1)
        static string RunPs(string args, int waitMs) {
            ProcessStartInfo i = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell\\v1.0\\powershell.exe"),
                "-NoProfile -ExecutionPolicy Bypass -File \"" + Path.Combine(Program.Dir, "valo-pad.ps1") + "\" " + args);
            i.UseShellExecute = false; i.CreateNoWindow = true; i.RedirectStandardOutput = true;
            i.StandardOutputEncoding = System.Text.Encoding.UTF8;
            using (Process p = Process.Start(i)) { string o = p.StandardOutput.ReadToEnd(); p.WaitForExit(waitMs); return o; }
        }
        void StartServer() {
            if (starting) return;
            starting = true; lastStart = Environment.TickCount;
            Thread t = new Thread(delegate () {
                string o = ""; try { o = RunPs("-Start", 30000); } catch { }
                BeginInvoke((Action)delegate {
                    starting = false;
                    try {
                        Dictionary<string, object> j = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(o);
                        vigem = j.ContainsKey("vigem") && j["vigem"] is bool && (bool)j["vigem"];
                        url = j.ContainsKey("url") && j["url"] != null ? (string)j["url"] : "";
                        if (j.ContainsKey("qr") && j["qr"] != null) {
                            byte[] png = Convert.FromBase64String((string)j["qr"]);
                            if (qr != null) qr.Dispose();
                            qr = Image.FromStream(new MemoryStream(png));
                        }
                        publicNet = j.ContainsKey("publicNet") && j["publicNet"] != null ? (string)j["publicNet"] : "";
                        state = url.Length > 0 ? "" : "ПК не в мережі Wi‑Fi або дротовій мережі — телефону нікуди під’єднатися.";
                    } catch { state = "Не вдалося запустити сервер геймпадів."; }
                    warn = !vigem ? "Немає драйвера ViGEmBus: телефон під’єднається, але ігри його не побачать." : "";
                    Invalidate();
                });
            });
            t.IsBackground = true; t.Start();
        }
        void StopServer() { try { RunPs("-Stop", 8000); } catch { } }

        void ReadStatus() {
            List<Pad> n = new List<Pad>(); bool up = false;
            try {
                string f = Path.Combine(dataDir, "status.json");
                if (File.Exists(f)) {
                    Dictionary<string, object> j = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(f));
                    int pid = Convert.ToInt32(j["pid"]);
                    try { up = !Process.GetProcessById(pid).HasExited; } catch { up = false; }
                    if (up && j.ContainsKey("pads") && j["pads"] is System.Collections.ArrayList)
                        foreach (object x in (System.Collections.ArrayList)j["pads"]) {
                            Dictionary<string, object> d = (Dictionary<string, object>)x;
                            n.Add(new Pad { Slot = Convert.ToInt32(d["slot"]), Name = Convert.ToString(d["name"]) });
                        }
                }
            } catch { }
            serverUp = up;
            // the server quits on its own after 15 idle minutes: while valo Pad is open, start it again
            if (!up && !starting && !quitting && Environment.TickCount - lastStart > 10000) StartServer();
            bool changed = n.Count != pads.Count;
            if (!changed) for (int i = 0; i < n.Count; i++) if (n[i].Slot != pads[i].Slot || n[i].Name != pads[i].Name) changed = true;
            pads = n;
            if (n.Count > prevCount) {
                Pad last = n[n.Count - 1];
                if (!Visible) tray.ShowBalloonTip(2500, "Гравець " + last.Slot, (last.Name ?? "Телефон") + " під’єднано", ToolTipIcon.Info);
                System.Media.SystemSounds.Asterisk.Play();
            }
            prevCount = n.Count;
            tray.Text = n.Count == 0 ? "valo Pad — чекаю на телефон" : "valo Pad — гравців: " + n.Count;
            if (changed) Invalidate();
        }

        // ---------- drawing
        Rectangle QrRect() { return new Rectangle(P(36), P(36), P(300), P(300)); }
        static GraphicsPath Round(RectangleF r, float rad) {
            GraphicsPath p = new GraphicsPath(); float d = rad * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90); p.CloseFigure(); return p;
        }
        static Color Mix(Color a, Color b, float t) { return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t)); }

        protected override void OnPaint(PaintEventArgs e) {
            Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            // soft glow behind the QR
            Rectangle q = QrRect();
            using (GraphicsPath glow = new GraphicsPath()) {
                glow.AddEllipse(q.X - P(60), q.Y - P(60), q.Width + P(120), q.Height + P(120));
                using (PathGradientBrush pg = new PathGradientBrush(glow)) { pg.CenterColor = Color.FromArgb(70, Accent); pg.SurroundColors = new[] { Color.FromArgb(0, Bg) }; g.FillPath(pg, glow); }
            }
            // QR card
            using (GraphicsPath p = Round(q, P(18))) {
                g.FillPath(Brushes.White, p);
                if (qr != null) {
                    g.InterpolationMode = InterpolationMode.NearestNeighbor;
                    int m = P(16); g.DrawImage(qr, new Rectangle(q.X + m, q.Y + m, q.Width - 2 * m, q.Height - 2 * m));
                    // scanning light
                    Region old = g.Clip; g.SetClip(p);
                    float y = q.Y - P(60) + (q.Height + P(60)) * scan;
                    RectangleF band = new RectangleF(q.X, y, q.Width, P(60));
                    using (LinearGradientBrush lb = new LinearGradientBrush(band, Color.FromArgb(0, Accent), Color.FromArgb(0, Accent), 90f)) {
                        ColorBlend cb = new ColorBlend(); cb.Colors = new[] { Color.FromArgb(0, Accent), Color.FromArgb(70, Accent), Color.FromArgb(0, Accent) }; cb.Positions = new[] { 0f, .5f, 1f };
                        lb.InterpolationColors = cb; g.FillRectangle(lb, band);
                    }
                    g.Clip = old;
                } else {
                    TextRenderer.DrawText(g, state.Length > 0 ? state : "Запускаю…", fText, Rectangle.Inflate(q, -P(24), 0), Color.FromArgb(90, 90, 100),
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                }
            }
            // link under the QR + copy button
            string shown = url.Length > 0 ? url.Replace("http://", "") : "";
            if (shown.Length > 40) shown = shown.Substring(0, 37) + "…";
            TextRenderer.DrawText(g, shown, fSmall, new Rectangle(q.X, q.Bottom + P(14), q.Width, P(18)), Muted, TextFormatFlags.HorizontalCenter);
            btnCopy = new RectangleF(q.X + q.Width / 2f - P(85), q.Bottom + P(40), P(170), P(34));
            Button(g, btnCopy, "Копіювати посилання", "copy", false);

            // right column
            int x = P(380), w = ClientSize.Width - x - P(36);
            TextRenderer.DrawText(g, "valo Pad", fTitle, new Point(x - P(3), P(28)), Fg);
            TextRenderer.DrawText(g, "Телефон стане геймпадом Xbox — для будь-якої гри", fSub, new Point(x, P(74)), Muted);
            string[] steps = { "Телефон у тій самій Wi‑Fi, що й ПК", "Відскануй QR-код камерою телефона", "Натисни «Почати грати» і поверни телефон" };
            for (int i = 0; i < 3; i++) {
                int y = P(116) + i * P(34);
                RectangleF c = new RectangleF(x, y, P(24), P(24));
                using (SolidBrush b = new SolidBrush(Mix(Bg, Accent, .22f))) g.FillEllipse(b, c);
                TextRenderer.DrawText(g, (i + 1).ToString(), fNum, Rectangle.Round(c), Accent, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                TextRenderer.DrawText(g, steps[i], fText, new Point(x + P(36), y + P(2)), Fg);
            }
            // players
            int sy = P(232), sw = (w - P(12)) / 2, sh = P(62);
            for (int i = 0; i < 4; i++) {
                Pad pd = pads.Find(z => z.Slot == i + 1);
                RectangleF r = new RectangleF(x + (i % 2) * (sw + P(12)), sy + (i / 2) * (sh + P(12)), sw, sh);
                Color col = PCOL[i];
                using (GraphicsPath p = Round(r, P(12))) {
                    using (SolidBrush b = new SolidBrush(pd != null ? Mix(Card, col, .16f) : Card)) g.FillPath(b, p);
                    using (Pen pen = new Pen(pd != null ? col : Line, pd != null ? 1.6f * s : 1f * s)) { if (pd == null) pen.DashStyle = DashStyle.Dash; g.DrawPath(pen, p); }
                }
                RectangleF dot = new RectangleF(r.X + P(16), r.Y + r.Height / 2 - P(7), P(14), P(14));
                if (pd != null) using (SolidBrush gl = new SolidBrush(Color.FromArgb(60, col))) g.FillEllipse(gl, RectangleF.Inflate(dot, P(5), P(5)));
                using (SolidBrush b = new SolidBrush(pd != null ? col : Line)) g.FillEllipse(b, dot);
                TextRenderer.DrawText(g, "Гравець " + (i + 1), fBold, new Point((int)r.X + P(42), (int)r.Y + P(12)), pd != null ? Fg : Muted);
                string nm = pd != null ? (pd.Name ?? "Телефон") : "вільно";
                if (nm.Length > 24) nm = nm.Substring(0, 22) + "…";
                TextRenderer.DrawText(g, nm, fSmall, new Point((int)r.X + P(42), (int)r.Y + P(34)), pd != null ? Mix(Fg, col, .3f) : Mix(Muted, Bg, .3f));
            }
            // warnings / server state
            string note = warn.Length > 0 ? warn
                : publicNet.Length > 0 ? "Мережа «" + publicNet + "» публічна: брандмауер Windows не пустить телефон. Якщо це твоя мережа (дім, свій роутер) — зроби її приватною."
                : (!serverUp && qr != null && !starting ? "Сервер зупинився — запускаю знову…" : "");
            if (note.Length > 0) TextRenderer.DrawText(g, note, fSmall, new Rectangle(x, P(384), w, P(40)), Warn, TextFormatFlags.WordBreak);
            // bottom buttons
            float by = ClientSize.Height - P(66);
            btnTray = new RectangleF(ClientSize.Width - P(36) - P(330), by, P(160), P(36));
            btnNet = publicNet.Length > 0 && warn.Length == 0 ? new RectangleF(x, by, P(86), P(36)) : RectangleF.Empty;
            if (!btnNet.IsEmpty) Button(g, btnNet, "Мережа…", "net", false);
            btnStop = new RectangleF(ClientSize.Width - P(36) - P(160), by, P(160), P(36));
            Button(g, btnTray, "Сховати в трей", "tray", false);
            Button(g, btnStop, "Вимкнути", "stop", true);
        }
        void Button(Graphics g, RectangleF r, string text, string id, bool primary) {
            bool h = hover == id;
            Color fill = primary ? (h ? Mix(Accent, Color.White, .15f) : Accent) : (h ? Mix(Card, Fg, .1f) : Card);
            using (GraphicsPath p = Round(r, r.Height / 2)) {
                using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, p);
                if (!primary) using (Pen pen = new Pen(Line, s)) g.DrawPath(pen, p);
            }
            TextRenderer.DrawText(g, text, fBold, Rectangle.Round(r), primary ? Color.FromArgb(10, 14, 24) : Fg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
        string Hit(Point p) {
            if (btnCopy.Contains(p) && url.Length > 0) return "copy";
            if (btnTray.Contains(p)) return "tray";
            if (!btnNet.IsEmpty && btnNet.Contains(p)) return "net";
            if (btnStop.Contains(p)) return "stop";
            return null;
        }
        protected override void OnMouseMove(MouseEventArgs e) {
            string h = Hit(e.Location);
            if (h != hover) { hover = h; Cursor = h != null ? Cursors.Hand : Cursors.Default; Invalidate(); }
        }
        protected override void OnMouseLeave(EventArgs e) { if (hover != null) { hover = null; Invalidate(); } }
        protected override void OnMouseClick(MouseEventArgs e) {
            string h = Hit(e.Location);
            if (h == "copy") { try { Clipboard.SetText(url); tray.ShowBalloonTip(1500, "valo Pad", "Посилання скопійовано", ToolTipIcon.None); } catch { } }
            else if (h == "tray") { Hide(); tray.ShowBalloonTip(2500, "valo Pad працює", "Значок — у треї: клік відкриє QR-код знову.", ToolTipIcon.Info); }
            else if (h == "stop") Quit();
            else if (h == "net") { try { Process.Start(new ProcessStartInfo("ms-settings:network-wifi") { UseShellExecute = true }); } catch { } }
        }

        // window / tray icon: a gamepad on the accent colour
        static Icon MakeIcon() {
            Bitmap b = new Bitmap(64, 64);
            using (Graphics g = Graphics.FromImage(b)) {
                g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                using (GraphicsPath p = Round(new RectangleF(0, 0, 63, 63), 16)) using (LinearGradientBrush lb = new LinearGradientBrush(new Rectangle(0, 0, 64, 64), Color.FromArgb(90, 169, 255), Color.FromArgb(150, 110, 255), 45f)) g.FillPath(lb, p);
                using (Font f = new Font(HasFont("Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets", 30f, GraphicsUnit.Pixel))
                using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString("", f, Brushes.White, new RectangleF(0, 2, 64, 64), sf);
            }
            return Icon.FromHandle(b.GetHicon());
        }
    }
}
