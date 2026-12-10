// valo.exe — the small right-click window (pin / unpin, windows, new window, close...) used by the dock, the start menu
// and other C# parts. Themed like the bar; keyboard: arrows, Enter, Esc. Closes when it loses focus.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Valo {
    class CtxItem {
        public string Text, Sub; public int Glyph; public Action Do; public bool Sep, Danger, Header, Confirm, Checked;
        public static CtxItem Separator() { return new CtxItem { Sep = true }; }
    }

    class CtxMenu : Form {
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int s);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        public static CtxMenu Current;
        public static bool Open { get { return Current != null && Current.Visible; } }
        public static bool LastChosen;   // the last one closed because an item was chosen (not dismissed)
        bool chosen;

        readonly List<CtxItem> items; readonly List<RectangleF> rects = new List<RectangleF>();
        Theme th; float s = 1f; FontFamily ff; int hover = -1; CtxItem armed; Action closed; bool done;

        // pt: screen point; up: open above the point (dock); onClosed: runs after the window went away (chosen or dismissed)
        public static void ShowAt(Point pt, List<CtxItem> list, bool up, Action onClosed) {
            if (Current != null) { try { Current.Dismiss(); } catch { } }
            var m = new CtxMenu(list, onClosed); Current = m; m.Place(pt, up);
            m.Show();
            keybd_event(0x12, 0, 0, UIntPtr.Zero); keybd_event(0x12, 0, 2, UIntPtr.Zero);
            SetForegroundWindow(m.Handle); m.Activate();
        }
        CtxMenu(List<CtxItem> list, Action onClosed) {
            items = list.Where(i => i != null).ToList(); closed = onClosed;
            Text = "valo context"; FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; TopMost = true;
            DoubleBuffered = true; KeyPreview = true; AutoScaleMode = AutoScaleMode.None;
            BarState.Load(); th = Theme.FromState();
            foreach (string n in new[] { "JetBrainsMono Nerd Font", "JetBrainsMono NF", "Symbols Nerd Font", "Consolas" }) { try { ff = new FontFamily(n); break; } catch { } }
            BackColor = Color.FromArgb(255, Theme.Mix(th.Solid, Color.FromArgb(255, th.Chip), 0.35f));
        }
        protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ExStyle |= 0x80 | 0x8; return cp; } }
        float P(float v) { return v * s; }
        float RowH(CtxItem i) { return i.Sep ? P(9) : i.Header ? P(30) : i.Sub != null ? P(42) : P(34); }
        void Place(Point pt, bool up) {
            using (Graphics g = CreateGraphics()) s = g.DpiX / 96f;
            float w = P(200);
            using (Graphics g = CreateGraphics()) using (var f = new Font("Segoe UI", P(13), GraphicsUnit.Pixel)) using (var fs = new Font("Segoe UI", P(11), GraphicsUnit.Pixel))
                foreach (var i in items) if (!i.Sep) { w = Math.Max(w, g.MeasureString(i.Text ?? "", f).Width + P(64)); if (i.Sub != null) w = Math.Max(w, Math.Min(P(380), g.MeasureString(i.Sub, fs).Width + P(56))); }
            w = Math.Min(w, P(420));
            float h = P(12) + items.Sum(i => RowH(i));
            Rectangle wa = Screen.FromPoint(pt).WorkingArea, sb = Screen.FromPoint(pt).Bounds;
            int x = Math.Max(sb.Left + 4, Math.Min(pt.X, sb.Right - (int)w - 4));
            int y = up ? pt.Y - (int)h : pt.Y;
            if (y + h > sb.Bottom - 4) y = pt.Y - (int)h; if (y < sb.Top + 4) y = sb.Top + 4;
            Bounds = new Rectangle(x, y, (int)Math.Ceiling(w), (int)Math.Ceiling(h));
            int round = 2; try { DwmSetWindowAttribute(Handle, 33, ref round, 4); } catch { }
        }
        protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); Dismiss(); }
        public void Dismiss() {
            if (done) return; done = true;
            if (Current == this) Current = null;
            LastChosen = chosen; Hide(); var c = closed; closed = null;
            if (c != null) try { c(); } catch { }
            BeginInvoke((Action)Dispose);
        }
        void Choose(int i) {
            if (i < 0 || i >= items.Count) return; var it = items[i]; if (it.Sep || it.Header || it.Do == null) return;
            if (it.Confirm && armed != it) { armed = it; Invalidate(); return; }
            var a = it.Do; chosen = true; Dismiss();
            try { a(); } catch (Exception e) { Log.Write("ctx: " + e.Message); }
        }
        protected override void OnPaint(PaintEventArgs e) {
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            using (var pen = new Pen(th.Border)) g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            rects.Clear(); float y = P(6);
            using (var f = new Font("Segoe UI", P(13), GraphicsUnit.Pixel)) using (var fb = new Font("Segoe UI", P(12), FontStyle.Bold, GraphicsUnit.Pixel))
            using (var fs = new Font("Segoe UI", P(11), GraphicsUnit.Pixel)) using (var fg = new Font(ff, P(16), GraphicsUnit.Pixel)) {
                for (int i = 0; i < items.Count; i++) {
                    var it = items[i]; float h = RowH(it); var r = new RectangleF(P(6), y, Width - P(12), h); rects.Add(r); y += h;
                    if (it.Sep) { using (var b = new SolidBrush(th.Border)) g.FillRectangle(b, r.Left + P(6), r.Top + h / 2, r.Width - P(12), 1); continue; }
                    if (it.Header) { BarForm.DrawText(g, Fit(g, it.Text, fb, r.Width - P(16)), fb, th.Muted, r.Left + P(10), r.Top + h / 2 + P(1)); continue; }
                    bool arm = armed == it, hv = i == hover && it.Do != null;
                    if (hv || arm) using (var p = BarForm.Round(r, P(Math.Min(th.ChipRadius, 8)))) using (var b = new SolidBrush(arm ? Color.FromArgb(90, th.Accent2) : th.Hi)) g.FillPath(b, p);
                    Color tc = it.Do == null ? th.Muted : it.Danger ? th.Accent2 : th.Text;
                    if (it.Glyph != 0) { string gl = char.ConvertFromUtf32(it.Glyph); SizeF sz = BarForm.Measure(g, gl, fg); BarForm.DrawText(g, gl, fg, it.Danger ? th.Accent2 : th.Accent, r.Left + P(10) + (P(18) - sz.Width) / 2, r.Top + h / 2); }
                    string t = arm ? it.Text + " — ще раз" : it.Text;
                    if (it.Sub != null) {
                        BarForm.DrawText(g, Fit(g, t, f, r.Width - P(50)), f, tc, r.Left + P(38), r.Top + h / 2 - P(8));
                        BarForm.DrawText(g, Fit(g, it.Sub, fs, r.Width - P(50)), fs, th.Muted, r.Left + P(38), r.Top + h / 2 + P(9));
                    } else BarForm.DrawText(g, Fit(g, t, f, r.Width - P(50)), f, tc, r.Left + P(38), r.Top + h / 2);
                    if (it.Checked) BarForm.DrawText(g, "✓", f, th.Accent, r.Right - P(22), r.Top + h / 2);
                }
            }
        }
        static string Fit(Graphics g, string t, Font f, float w) {
            if (t == null) return ""; if (BarForm.Measure(g, t, f).Width <= w) return t;
            int lo = 0, hi = t.Length; while (lo < hi) { int mid = (lo + hi + 1) / 2; if (BarForm.Measure(g, t.Substring(0, mid) + "…", f).Width <= w) lo = mid; else hi = mid - 1; }
            return t.Substring(0, lo) + "…";
        }
        int At(Point p) { for (int i = 0; i < rects.Count; i++) if (rects[i].Contains(p)) return i; return -1; }
        protected override void OnMouseMove(MouseEventArgs e) {
            int i = At(e.Location); if (i == hover) return; hover = i;
            Cursor = i >= 0 && items[i].Do != null ? Cursors.Hand : Cursors.Default;
            if (armed != null && (i < 0 || items[i] != armed)) armed = null;
            Invalidate();
        }
        protected override void OnMouseLeave(EventArgs e) { hover = -1; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { Choose(At(e.Location)); }
        protected override bool ProcessCmdKey(ref Message msg, Keys k) {
            if (k == Keys.Escape) { Dismiss(); return true; }
            if (k == Keys.Down || k == Keys.Up) {
                int n = items.Count, i = hover;
                for (int step = 0; step < n; step++) { i = (i + (k == Keys.Down ? 1 : n - 1) + n) % n; if (items[i].Do != null) break; }
                hover = i; Invalidate(); return true;
            }
            if (k == Keys.Enter) { Choose(hover); return true; }
            return base.ProcessCmdKey(ref msg, k);
        }
    }
}
