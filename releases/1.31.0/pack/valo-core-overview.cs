// valo.exe — «Огляд» (1.30.0), like GNOME Activities: every open window as a live DWM thumbnail on a dimmed copy of the
// screen, search on top (typing hands over to the start menu search), desks row, keyboard + mouse.
// Opened by Win+Tab, the "overview" hot corner, the Win key when prefs.winKey = "overview", or `valo.exe overview`.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace Valo {
    class OvWin { public IntPtr H; public string Title; public Rectangle Src; public bool Min; public IntPtr Thumb; public RectangleF R; public Icon Ico; public uint Pid; }

    class OverviewForm : Form {
        [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
        [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }
        [StructLayout(LayoutKind.Sequential)] struct THUMBPROPS { public uint dwFlags; public RECT rcDestination; public RECT rcSource; public byte opacity; [MarshalAs(UnmanagedType.Bool)] public bool fVisible; [MarshalAs(UnmanagedType.Bool)] public bool fSourceClientAreaOnly; }
        delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr h, uint m, IntPtr w, IntPtr l, uint f, uint t, out IntPtr r);
        [DllImport("user32.dll")] static extern IntPtr GetClassLongPtr(IntPtr h, int i);
        [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int a, out int v, int s);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int a, out RECT v, int s);
        [DllImport("dwmapi.dll")] static extern int DwmRegisterThumbnail(IntPtr dest, IntPtr src, out IntPtr thumb);
        [DllImport("dwmapi.dll")] static extern int DwmUnregisterThumbnail(IntPtr thumb);
        [DllImport("dwmapi.dll")] static extern int DwmUpdateThumbnailProperties(IntPtr thumb, ref THUMBPROPS p);
        [DllImport("dwmapi.dll")] static extern int DwmQueryThumbnailSourceSize(IntPtr thumb, out SIZE s);

        List<OvWin> wins = new List<OvWin>(); Bitmap backdrop; Theme th; float s = 1f; FontFamily ff;
        int sel = -1, hover = -1, hoverClose = -1; RectangleF searchR; List<RectangleF> deskR = new List<RectangleF>(); RectangleF newDeskR;
        readonly TextBox q = new TextBox { BorderStyle = BorderStyle.None };
        long shownAt; float anim = 1f; readonly System.Windows.Forms.Timer animT = new System.Windows.Forms.Timer { Interval = 15 };
        readonly Dictionary<string, Font> fonts = new Dictionary<string, Font>();
        public static int DeskN = 1, DeskCur = 0;

        public OverviewForm() {
            Text = "valo overview"; FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; TopMost = true;
            DoubleBuffered = true; KeyPreview = true; AutoScaleMode = AutoScaleMode.None; BackColor = Color.Black;
            foreach (string n in new[] { "JetBrainsMono Nerd Font", "JetBrainsMono NF", "Symbols Nerd Font" }) { try { ff = new FontFamily(n); break; } catch { } }
            if (ff == null) ff = FontFamily.GenericSansSerif;
            Controls.Add(q);
            q.TextChanged += (a, b) => { if (q.Text.Length > 0) { string t = q.Text; Close2(false); StartMenu.Search(t); } };
            animT.Tick += (a, b) => {
                anim = Math.Min(1f, (Environment.TickCount - shownAt) / 170f); float e = 1 - (1 - anim) * (1 - anim) * (1 - anim);
                UpdateThumbs(e); Invalidate(); if (anim >= 1) animT.Stop();
            };
        }
        protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ExStyle |= 0x80; return cp; } }
        float P(float v) { return v * s; }
        Font F(float px, FontStyle st = FontStyle.Regular, bool glyph = false) {
            string k = (glyph ? "g" : "u") + px + st; Font f;
            if (!fonts.TryGetValue(k, out f)) { f = glyph ? new Font(ff, P(px), st, GraphicsUnit.Pixel) : new Font("Segoe UI", P(px), st, GraphicsUnit.Pixel); fonts[k] = f; }
            return f;
        }

        // ---------------------------------------------------------------- windows
        static bool Cloaked(IntPtr h) { int c; return DwmGetWindowAttribute(h, 14, out c, 4) == 0 && c != 0; }
        List<OvWin> Collect() {
            var l = new List<OvWin>(); uint me = (uint)Process.GetCurrentProcess().Id;
            EnumWindows((h, x) => {
                if (!IsWindowVisible(h) || Cloaked(h)) return true;
                if (GetWindow(h, 4) != IntPtr.Zero) return true;   // owned
                int ex = GetWindowLong(h, -20); if ((ex & 0x80) != 0 && (ex & 0x40000) == 0) return true;   // tool window (not app window)
                if ((ex & 0x08000000) != 0) return true;   // no-activate
                var sb = new StringBuilder(256); GetWindowText(h, sb, 256); string t = sb.ToString(); if (t.Length == 0) return true;
                var cb = new StringBuilder(128); GetClassName(h, cb, 128); string cn = cb.ToString();
                if (cn == "Progman" || cn == "WorkerW" || cn == "Shell_TrayWnd" || cn == "Tauri Window" || cn.StartsWith("valo")) return true;
                uint pid; GetWindowThreadProcessId(h, out pid); if (pid == me) return true;
                string pn = ""; try { pn = Process.GetProcessById((int)pid).ProcessName.ToLowerInvariant(); } catch { }
                if (pn == "zebar" || pn == "lively" || pn == "livelywpf" || pn == "textinputhost" || pn == "shellexperiencehost" || pn == "startmenuexperiencehost" || pn == "searchhost") return true;
                RECT r; if (DwmGetWindowAttribute(h, 9, out r, Marshal.SizeOf(typeof(RECT))) != 0) GetWindowRect(h, out r);
                var w = new OvWin { H = h, Title = t, Min = IsIconic(h), Src = Rectangle.FromLTRB(r.L, r.T, r.R, r.B), Pid = pid };
                if (!w.Min && (w.Src.Width < 60 || w.Src.Height < 40)) return true;
                w.Ico = IconOf(h);
                l.Add(w); return true;
            }, IntPtr.Zero);
            return l;
        }
        static Icon IconOf(IntPtr h) {
            try {
                IntPtr r; SendMessageTimeout(h, 0x7F, (IntPtr)1, IntPtr.Zero, 2, 80, out r);   // WM_GETICON big
                if (r == IntPtr.Zero) SendMessageTimeout(h, 0x7F, (IntPtr)2, IntPtr.Zero, 2, 80, out r);
                if (r == IntPtr.Zero) r = GetClassLongPtr(h, -14);
                if (r != IntPtr.Zero) return Icon.FromHandle(r);
            } catch { }
            return null;
        }
        // GNOME-like spread: rows of thumbnails keeping each window's aspect, scaled to fit the area
        void Arrange(RectangleF area) {
            int n = wins.Count; if (n == 0) return;
            float gap = P(36);
            float best = 0; int bestRows = 1;
            for (int rows = 1; rows <= n; rows++) {
                int cols = (int)Math.Ceiling(n / (double)rows);
                float cw = (area.Width - gap * (cols - 1)) / cols, ch = (area.Height - gap * (rows - 1) - rows * P(34)) / rows;
                if (cw <= 0 || ch <= 0) continue;
                float sc = 0; foreach (var w in wins) { var sz = Sz(w); sc += Math.Min(1f, Math.Min(cw / sz.Width, ch / sz.Height)); }
                if (sc > best) { best = sc; bestRows = rows; }
            }
            int R = bestRows, C = (int)Math.Ceiling(n / (double)R);
            float cellW = (area.Width - gap * (C - 1)) / C, cellH = (area.Height - gap * (R - 1) - R * P(34)) / R;
            for (int i = 0; i < n; i++) {
                int row = i / C, col = i % C, inRow = Math.Min(C, n - row * C);
                float rowW = inRow * cellW + (inRow - 1) * gap, x0 = area.Left + (area.Width - rowW) / 2;
                var sz = Sz(wins[i]); float k = Math.Min(1f, Math.Min(cellW / sz.Width, cellH / sz.Height));
                float w = sz.Width * k, h = sz.Height * k;
                float cx = x0 + col * (cellW + gap) + cellW / 2, cy = area.Top + row * (cellH + gap + P(34)) + cellH / 2;
                wins[i].R = new RectangleF(cx - w / 2, cy - h / 2, w, h);
            }
        }
        SizeF Sz(OvWin w) { if (w.Min || w.Src.Width <= 0) return new SizeF(P(320), P(200)); return new SizeF(w.Src.Width, w.Src.Height); }
        void UpdateThumbs(float e) {
            foreach (var w in wins) {
                if (w.Thumb == IntPtr.Zero) continue;
                // grow from the window's real place on screen into its overview slot
                var from = new RectangleF(w.Src.Left - Left, w.Src.Top - Top, w.Src.Width, w.Src.Height);
                var r = w.Min ? w.R : new RectangleF(from.Left + (w.R.Left - from.Left) * e, from.Top + (w.R.Top - from.Top) * e, from.Width + (w.R.Width - from.Width) * e, from.Height + (w.R.Height - from.Height) * e);
                var p = new THUMBPROPS { dwFlags = 0x1 | 0x4 | 0x8 | 0x10, rcDestination = new RECT { L = (int)r.Left, T = (int)r.Top, R = (int)r.Right, B = (int)r.Bottom }, opacity = 255, fVisible = true, fSourceClientAreaOnly = false };
                DwmUpdateThumbnailProperties(w.Thumb, ref p);
            }
        }
        void Release() { foreach (var w in wins) if (w.Thumb != IntPtr.Zero) { DwmUnregisterThumbnail(w.Thumb); w.Thumb = IntPtr.Zero; } wins.Clear(); }

        // ---------------------------------------------------------------- open / close
        public void Toggle() { if (Visible) Close2(true); else Open(); }
        void Open() {
            BarState.Load(); th = Theme.FromState();
            var scr = Screen.PrimaryScreen; Rectangle b = scr.Bounds;
            using (Graphics g0 = CreateGraphics()) s = g0.DpiX / 96f;
            // dimmed, blurred copy of the screen (cheap blur: down- and up-scaling)
            try {
                using (var full = new Bitmap(b.Width, b.Height, PixelFormat.Format32bppRgb)) {
                    using (var g = Graphics.FromImage(full)) g.CopyFromScreen(b.Location, Point.Empty, b.Size);
                    using (var small = new Bitmap(Math.Max(1, b.Width / 24), Math.Max(1, b.Height / 24))) {
                        using (var g = Graphics.FromImage(small)) { g.InterpolationMode = InterpolationMode.HighQualityBilinear; g.DrawImage(full, 0, 0, small.Width, small.Height); }
                        if (backdrop != null) backdrop.Dispose();
                        backdrop = new Bitmap(b.Width, b.Height, PixelFormat.Format32bppPArgb);
                        using (var g = Graphics.FromImage(backdrop)) {
                            g.InterpolationMode = InterpolationMode.HighQualityBilinear; g.PixelOffsetMode = PixelOffsetMode.Half;
                            g.DrawImage(small, new Rectangle(0, 0, b.Width, b.Height));
                            using (var br = new SolidBrush(Color.FromArgb(150, Theme.Mix(th.Solid, Color.Black, 0.4f)))) g.FillRectangle(br, 0, 0, b.Width, b.Height);
                        }
                    }
                }
            } catch (Exception e) { Log.Write("overview shot: " + e.Message); }
            Bounds = b;
            Release(); wins = Collect();
            float top = P(150), bottom = P(40);
            Arrange(new RectangleF(P(80), top, Width - P(160), Height - top - bottom - P(20)));
            q.Text = ""; q.Font = new Font("Segoe UI", P(15), GraphicsUnit.Pixel); q.BackColor = Theme.Mix(th.Solid, th.Text, 0.12f); q.ForeColor = th.Text;
            sel = wins.Count > 1 ? 1 : wins.Count - 1; hover = -1; hoverClose = -1;
            Show();
            foreach (var w in wins) { IntPtr t; if (!w.Min && DwmRegisterThumbnail(Handle, w.H, out t) == 0) w.Thumb = t; }
            shownAt = Environment.TickCount; anim = 0; UpdateThumbs(0); animT.Start();
            keybd_event(0x12, 0, 0, UIntPtr.Zero); keybd_event(0x12, 0, 2, UIntPtr.Zero); SetForegroundWindow(Handle); Activate();
            q.Focus();
        }
        public void Snap(string file) {
            BarState.Load(); th = Theme.FromState(); s = 1f; Bounds = new Rectangle(0, 0, 1920, 1200); CreateControl(); var hh = Handle;
            wins = Collect(); Arrange(new RectangleF(P(80), P(150), Width - P(160), Height - P(210))); anim = 1; sel = 0; hover = 1;
            using (var bmp = new Bitmap(Width, Height)) { DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height)); bmp.Save(file, ImageFormat.Png); }
            File.WriteAllText(file + ".txt", string.Join(Environment.NewLine, wins.Select(w => w.Title + " | " + w.Src + " min=" + w.Min).ToArray()));
        }
        public void Close2(bool restoreFocus) {
            if (!Visible) return;
            animT.Stop(); Release(); Hide();
            if (backdrop != null) { backdrop.Dispose(); backdrop = null; }
        }
        protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); BeginInvoke((Action)(() => { if (Visible && !ContainsFocus) Close2(false); })); }
        void Activate(OvWin w) {
            Close2(false);
            if (IsIconic(w.H)) ShowWindow(w.H, 9);
            keybd_event(0x12, 0, 0, UIntPtr.Zero); keybd_event(0x12, 0, 2, UIntPtr.Zero); SetForegroundWindow(w.H);
        }
        void CloseWin(int i) {
            if (i < 0 || i >= wins.Count) return; var w = wins[i];
            PostMessage(w.H, 0x10, IntPtr.Zero, IntPtr.Zero);
            if (w.Thumb != IntPtr.Zero) { DwmUnregisterThumbnail(w.Thumb); w.Thumb = IntPtr.Zero; }
            wins.RemoveAt(i);
            float top = P(150), bottom = P(40);
            Arrange(new RectangleF(P(80), top, Width - P(160), Height - top - bottom - P(20))); UpdateThumbs(1);
            if (sel >= wins.Count) sel = wins.Count - 1; hover = -1; hoverClose = -1;
            if (wins.Count == 0) Close2(false); else Invalidate();
        }

        // ---------------------------------------------------------------- paint
        protected override void OnPaintBackground(PaintEventArgs e) { }
        protected override void OnPaint(PaintEventArgs e) {
            if (th == null) return;
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            if (backdrop != null) { g.CompositingMode = CompositingMode.SourceCopy; g.DrawImageUnscaled(backdrop, 0, 0); g.CompositingMode = CompositingMode.SourceOver; }
            else g.Clear(th.Solid);
            float e1 = 1 - (1 - anim) * (1 - anim) * (1 - anim);
            // search
            searchR = new RectangleF(Width / 2f - P(260), P(46), P(520), P(46));
            using (var p = BarForm.Round(searchR, P(23))) { using (var b = new SolidBrush(q.BackColor)) g.FillPath(b, p); using (var pen = new Pen(Color.FromArgb(70, th.Text))) g.DrawPath(pen, p); }
            BarForm.DrawText(g, "\U000F0349", F(18, FontStyle.Regular, true), th.Muted, searchR.Left + P(18), searchR.Top + searchR.Height / 2);
            if (q.Text.Length == 0) BarForm.DrawText(g, "Почніть друкувати, щоб шукати програми, файли й налаштування", F(14), th.Muted, searchR.Left + P(48), searchR.Top + searchR.Height / 2);
            q.Bounds = new Rectangle((int)(searchR.Left + P(48)), (int)(searchR.Top + P(13)), (int)(searchR.Width - P(70)), (int)P(22));
            // desks
            deskR.Clear(); float dx = Width / 2f - (DeskN * P(64) + P(40)) / 2, dy = P(108);
            for (int i = 0; i < DeskN; i++) {
                var r = new RectangleF(dx + i * P(64), dy, P(56), P(24)); deskR.Add(r);
                using (var p = BarForm.Round(r, P(12))) using (var b = new SolidBrush(i == DeskCur ? th.Accent : Color.FromArgb(60, th.Text))) g.FillPath(b, p);
                string t = (i + 1).ToString(); SizeF sz = BarForm.Measure(g, t, F(12, FontStyle.Bold));
                BarForm.DrawText(g, t, F(12, FontStyle.Bold), i == DeskCur ? th.Ink : th.Text, r.Left + (r.Width - sz.Width) / 2, r.Top + r.Height / 2);
            }
            newDeskR = new RectangleF(dx + DeskN * P(64), dy, P(32), P(24));
            using (var p = BarForm.Round(newDeskR, P(12))) using (var b = new SolidBrush(Color.FromArgb(40, th.Text))) g.FillPath(b, p);
            BarForm.DrawText(g, "+", F(14, FontStyle.Bold), th.Text, newDeskR.Left + P(11), newDeskR.Top + newDeskR.Height / 2);
            // windows
            if (wins.Count == 0) {
                string t = "Немає відкритих вікон"; SizeF sz = BarForm.Measure(g, t, F(18));
                BarForm.DrawText(g, t, F(18), th.Muted, (Width - sz.Width) / 2, Height / 2f);
            }
            for (int i = 0; i < wins.Count; i++) {
                var w = wins[i]; var r = w.R; bool on = i == sel || i == hover;
                if (on && e1 > 0.9f) using (var p = BarForm.Round(RectangleF.Inflate(r, P(5), P(5)), P(12))) using (var pen = new Pen(th.Accent, P(3))) g.DrawPath(pen, p);
                if (w.Thumb == IntPtr.Zero) {   // minimized: icon card
                    using (var p = BarForm.Round(r, P(10))) using (var b = new SolidBrush(Color.FromArgb(200, Theme.Mix(th.Solid, th.Text, 0.08f)))) g.FillPath(b, p);
                    if (w.Ico != null) try { g.DrawIcon(w.Ico, new Rectangle((int)(r.Left + r.Width / 2 - P(24)), (int)(r.Top + r.Height / 2 - P(34)), (int)P(48), (int)P(48))); } catch { }
                    string m = "згорнуто"; SizeF ms = BarForm.Measure(g, m, F(12));
                    BarForm.DrawText(g, m, F(12), th.Muted, r.Left + (r.Width - ms.Width) / 2, r.Top + r.Height / 2 + P(28));
                }
                // title pill under the window
                string title = Fit(g, w.Title, F(13), Math.Max(P(80), r.Width - P(30)));
                SizeF ts = BarForm.Measure(g, title, F(13)); float tw = ts.Width + P(24) + (w.Ico != null ? P(22) : 0);
                var tr = new RectangleF(r.Left + (r.Width - tw) / 2, r.Bottom + P(10), tw, P(26));
                if (e1 > 0.6f) {
                    using (var p = BarForm.Round(tr, P(13))) using (var b = new SolidBrush(Color.FromArgb(on ? 230 : 170, Theme.Mix(th.Solid, Color.Black, 0.2f)))) g.FillPath(b, p);
                    float tx = tr.Left + P(12);
                    if (w.Ico != null) { try { g.DrawIcon(w.Ico, new Rectangle((int)tx, (int)(tr.Top + P(5)), (int)P(16), (int)P(16))); } catch { } tx += P(22); }
                    BarForm.DrawText(g, title, F(13), th.Text, tx, tr.Top + tr.Height / 2);
                }
                // close button on hover
                if (i == hover && e1 >= 1) {
                    var cr = CloseR(w);
                    using (var b = new SolidBrush(hoverClose == i ? th.Accent2 : Color.FromArgb(230, Theme.Mix(th.Solid, Color.Black, 0.2f)))) g.FillEllipse(b, cr);
                    SizeF xs = BarForm.Measure(g, "✕", F(13)); BarForm.DrawText(g, "✕", F(13), th.Text, cr.Left + (cr.Width - xs.Width) / 2, cr.Top + cr.Height / 2);
                }
            }
            // footer hint
            string hint = "Enter — перейти · стрілки — вибрати · Delete — закрити вікно · Esc — назад";
            SizeF hs = BarForm.Measure(g, hint, F(12));
            BarForm.DrawText(g, hint, F(12), Color.FromArgb(170, th.Text), (Width - hs.Width) / 2, Height - P(24));
        }
        RectangleF CloseR(OvWin w) { return new RectangleF(w.R.Right - P(16), w.R.Top - P(16), P(32), P(32)); }
        static string Fit(Graphics g, string t, Font f, float w) {
            if (string.IsNullOrEmpty(t)) return ""; if (BarForm.Measure(g, t, f).Width <= w) return t;
            int lo = 0, hi = t.Length; while (lo < hi) { int mid = (lo + hi + 1) / 2; if (BarForm.Measure(g, t.Substring(0, mid) + "…", f).Width <= w) lo = mid; else hi = mid - 1; }
            return t.Substring(0, lo) + "…";
        }

        // ---------------------------------------------------------------- input
        int At(Point p, out bool close) {
            close = false;
            if (hover >= 0 && hover < wins.Count && CloseR(wins[hover]).Contains(p)) { close = true; return hover; }
            for (int i = 0; i < wins.Count; i++) { var r = wins[i].R; r.Height += P(40); if (r.Contains(p)) return i; }
            return -1;
        }
        protected override void OnMouseMove(MouseEventArgs e) {
            bool c; int i = At(e.Location, out c); int hc = c ? i : -1;
            if (i != hover || hc != hoverClose) { hover = i; hoverClose = hc; Cursor = i >= 0 || deskR.Any(r => r.Contains(e.Location)) || newDeskR.Contains(e.Location) ? Cursors.Hand : Cursors.Default; Invalidate(); }
        }
        protected override void OnMouseUp(MouseEventArgs e) {
            for (int d = 0; d < deskR.Count; d++) if (deskR[d].Contains(e.Location)) { HelperPipe.Send("desk " + d); DeskCur = d; Close2(false); return; }
            if (newDeskR.Contains(e.Location)) { HelperPipe.Send("desknew"); Close2(false); return; }
            if (searchR.Contains(e.Location)) { q.Focus(); return; }
            bool c; int i = At(e.Location, out c);
            if (i < 0) { if (e.Button == MouseButtons.Left) Close2(true); return; }
            if (e.Button == MouseButtons.Middle || c) { CloseWin(i); return; }
            if (e.Button == MouseButtons.Left) Activate(wins[i]);
        }
        protected override bool ProcessCmdKey(ref Message msg, Keys k) {
            if (k == Keys.Escape) { Close2(true); return true; }
            if (wins.Count > 0) {
                if (k == Keys.Right || k == Keys.Tab) { sel = (sel + 1) % wins.Count; Invalidate(); return true; }
                if (k == Keys.Left || k == (Keys.Tab | Keys.Shift)) { sel = (sel - 1 + wins.Count) % wins.Count; Invalidate(); return true; }
                if (k == Keys.Down || k == Keys.Up) {
                    var c = wins[Math.Max(0, sel)].R; int best = -1; float bd = float.MaxValue;
                    for (int i = 0; i < wins.Count; i++) { var r = wins[i].R; if (k == Keys.Down ? r.Top <= c.Bottom : r.Bottom >= c.Top) continue; float d = Math.Abs(r.Left + r.Width / 2 - c.Left - c.Width / 2) + Math.Abs(r.Top - c.Top); if (d < bd) { bd = d; best = i; } }
                    if (best >= 0) { sel = best; Invalidate(); } return true;
                }
                if (k == Keys.Enter && sel >= 0) { Activate(wins[sel]); return true; }
                if (k == Keys.Delete || k == (Keys.Control | Keys.W)) { CloseWin(sel); return true; }
            }
            return base.ProcessCmdKey(ref msg, k);
        }
    }

    static class ValoOverview {
        static OverviewForm form;
        static readonly string req = Path.Combine(Paths.Data, "open-overview");
        public static void Init() {
            form = new OverviewForm(); var h = form.Handle;
            HelperPipe.Message += m => {
                object t; if (!m.TryGetValue("type", out t)) return; string ty = Convert.ToString(t);
                if (ty == "desks") { int n, c; int.TryParse(Convert.ToString(m["n"]), out n); int.TryParse(Convert.ToString(m["cur"]), out c); OverviewForm.DeskN = Math.Max(1, n); OverviewForm.DeskCur = c; }
                else if (ty == "overview") { try { form.BeginInvoke((Action)Toggle); } catch { } }
            };
            HelperPipe.Start();
            var tm = new System.Windows.Forms.Timer { Interval = 400 };
            tm.Tick += (a, b) => { if (File.Exists(req)) { try { File.Delete(req); } catch { } Toggle(); } };
            tm.Start();
        }
        public static void Toggle() { if (form != null) try { form.Toggle(); } catch (Exception e) { Log.Write("overview: " + e); } }
        public static string Command() { try { Directory.CreateDirectory(Paths.Data); File.WriteAllText(req, "1"); return "{\"ok\":true}"; } catch (Exception e) { return "{\"ok\":false,\"error\":\"" + e.Message.Replace("\"", "'") + "\"}"; } }
    }
}
