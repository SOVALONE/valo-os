// valo.exe — «Програми valo» (1.31.0): small GNOME-style apps (Fedora's core apps idea) that can be switched on / off in
// Налаштування → Програми. On: each app gets its own copy of valo.exe (bin\valo-<id>.exe, with its own icon written into
// the exe resources, so the dock shows it as a separate app) and a Start-menu shortcut in "valo.os\". Off: both removed.
//   valo.exe apps install | remove | status | refresh      valo.exe app <id> [file]
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace Valo {
    static class ValoApps {
        // id, name, glyph, colour 1, colour 2, description (Start-menu comment)
        public static readonly string[][] LIST = {
            new[] { "text", "Текстовий редактор", "\U000F09ED", "#3584e4", "#1c71d8", "Прості текстові файли, нотатки, код" },
            new[] { "calc", "Калькулятор", "\U000F00EC", "#77767b", "#5e5c64", "Обчислення, відсотки, степені" },
            new[] { "image", "Перегляд зображень", "\U000F02E9", "#e5a50a", "#c64600", "Фото й картинки: масштаб, поворот, гортання" },
            new[] { "monitor", "Системний монітор", "\U000F0128", "#2ec27e", "#1a7f4f", "Процеси, процесор, пам'ять, мережа, диски" },
            new[] { "clocks", "Годинники", "\U000F0954", "#9141ac", "#613583", "Світовий час, будильники, секундомір, таймер" },
        };
        public static readonly string Flag = Path.Combine(Paths.Data, "apps-on");
        public static bool Enabled { get { return File.Exists(Flag); } }
        static string Bin { get { return Path.GetDirectoryName(Paths.Exe); } }
        static string MenuDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "valo.os"); } }
        public static string ExeOf(string id) { return Path.Combine(Bin, "valo-" + id + ".exe"); }

        public static string Command(string sub) {
            try {
                if (sub == "install") { Directory.CreateDirectory(Paths.Data); File.WriteAllText(Flag, "1"); Refresh(); }
                else if (sub == "remove") { try { File.Delete(Flag); } catch { } Remove(); }
                else if (sub == "refresh") { if (Enabled) Refresh(); }
                return "{\"ok\":true,\"enabled\":" + (Enabled ? "true" : "false") + "}";
            } catch (Exception e) { return "{\"ok\":false,\"error\":" + new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(e.Message) + "}"; }
        }
        // copies of valo.exe with each app's icon + Start-menu shortcuts
        static void Refresh() {
            Directory.CreateDirectory(MenuDir);
            string icoDir = Path.Combine(Paths.Data, "app-icons"); Directory.CreateDirectory(icoDir);
            foreach (var a in LIST) {
                string ico = Path.Combine(icoDir, a[0] + ".ico");
                byte[][] pngs = new[] { 256, 64, 48, 32, 16 }.Select(sz => IconPng(a, sz)).ToArray();
                File.WriteAllBytes(ico, Ico(pngs, new[] { 256, 64, 48, 32, 16 }));
                string exe = ExeOf(a[0]);
                try {
                    foreach (var old in Directory.GetFiles(Bin, "valo-" + a[0] + ".old*.exe")) try { File.Delete(old); } catch { }
                    if (File.Exists(exe)) { try { File.Delete(exe); } catch { File.Move(exe, Path.Combine(Bin, "valo-" + a[0] + ".old" + DateTime.Now.ToString("HHmmss") + ".exe")); } }
                    File.Copy(Paths.Exe, exe);
                    SetExeIcon(exe, pngs, new[] { 256, 64, 48, 32, 16 });
                } catch (Exception e) { Log.Write("apps exe " + a[0] + ": " + e.Message); }
                Shortcut(Path.Combine(MenuDir, a[1] + ".lnk"), exe, "app " + a[0], ico, a[5]);
            }
        }
        static void Remove() {
            foreach (var a in LIST) {
                try { File.Delete(Path.Combine(MenuDir, a[1] + ".lnk")); } catch { }
                try { File.Delete(ExeOf(a[0])); } catch { }
            }
            try { if (Directory.Exists(MenuDir) && Directory.GetFileSystemEntries(MenuDir).Length == 0) Directory.Delete(MenuDir); } catch { }
        }
        static void Shortcut(string lnk, string target, string args, string icon, string desc) {
            Type t = Type.GetTypeFromProgID("WScript.Shell"); object sh = Activator.CreateInstance(t);
            try {
                object sc = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, sh, new object[] { lnk });
                Type st = sc.GetType();
                st.InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { target });
                st.InvokeMember("Arguments", BindingFlags.SetProperty, null, sc, new object[] { args });
                st.InvokeMember("IconLocation", BindingFlags.SetProperty, null, sc, new object[] { icon + ",0" });
                st.InvokeMember("Description", BindingFlags.SetProperty, null, sc, new object[] { desc });
                st.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, sc, new object[] { Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) });
                st.InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
                Marshal.ReleaseComObject(sc);
            } finally { Marshal.ReleaseComObject(sh); }
        }

        // ---------- icons: a rounded square in two colours with a white glyph (GNOME-ish), as PNG-in-ICO
        public static byte[] IconPng(string[] a, int size) {
            using (var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb)) {
                using (var g = Graphics.FromImage(bmp)) {
                    g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit; g.Clear(Color.Transparent);
                    float m = size * 0.06f; var r = new RectangleF(m, m, size - 2 * m, size - 2 * m);
                    using (var p = BarForm.Round(r, size * 0.22f)) {
                        using (var b = new LinearGradientBrush(r, Theme.Css(a[3]), Theme.Css(a[4]), 90f)) g.FillPath(b, p);
                        using (var hl = new LinearGradientBrush(r, Color.FromArgb(60, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f)) g.FillPath(hl, p);
                    }
                    FontFamily ff = null; foreach (string n in new[] { "JetBrainsMono Nerd Font", "JetBrainsMono NF", "Symbols Nerd Font" }) { try { ff = new FontFamily(n); break; } catch { } }
                    if (ff != null) using (var f = new Font(ff, size * 0.5f, GraphicsUnit.Pixel)) {
                        var sf = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                        using (var b = new SolidBrush(Color.White)) g.DrawString(a[2], f, b, new RectangleF(0, size * 0.02f, size, size), sf);
                    }
                }
                using (var ms = new MemoryStream()) { bmp.Save(ms, ImageFormat.Png); return ms.ToArray(); }
            }
        }
        static byte[] Ico(byte[][] pngs, int[] sizes) {
            using (var ms = new MemoryStream()) using (var w = new BinaryWriter(ms)) {
                w.Write((short)0); w.Write((short)1); w.Write((short)pngs.Length);
                int off = 6 + 16 * pngs.Length;
                for (int i = 0; i < pngs.Length; i++) {
                    w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); w.Write((byte)0); w.Write((byte)0);
                    w.Write((short)1); w.Write((short)32); w.Write(pngs[i].Length); w.Write(off); off += pngs[i].Length;
                }
                foreach (var p in pngs) w.Write(p);
                return ms.ToArray();
            }
        }
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr BeginUpdateResource(string file, bool deleteExisting);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool UpdateResource(IntPtr h, IntPtr type, IntPtr name, ushort lang, byte[] data, uint size);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool EndUpdateResource(IntPtr h, bool discard);
        // replaces the exe's icon group 32512? no — csc writes the main icon as group 32512 only for /win32icon; we add group 1 with ids 101+
        static void SetExeIcon(string exe, byte[][] pngs, int[] sizes) {
            IntPtr h = BeginUpdateResource(exe, false); if (h == IntPtr.Zero) throw new Exception("BeginUpdateResource " + Marshal.GetLastWin32Error());
            bool ok = true;
            for (int i = 0; i < pngs.Length; i++) ok &= UpdateResource(h, (IntPtr)3, (IntPtr)(1 + i), 0, pngs[i], (uint)pngs[i].Length);   // RT_ICON, ids 1..n (csc's own icon uses id 1 too: replaced)
            using (var ms = new MemoryStream()) using (var w = new BinaryWriter(ms)) {
                w.Write((short)0); w.Write((short)1); w.Write((short)pngs.Length);
                for (int i = 0; i < pngs.Length; i++) {
                    w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); w.Write((byte)0); w.Write((byte)0);
                    w.Write((short)1); w.Write((short)32); w.Write(pngs[i].Length); w.Write((short)(1 + i));
                }
                byte[] grp = ms.ToArray();
                ok &= UpdateResource(h, (IntPtr)14, (IntPtr)32512, 0, grp, (uint)grp.Length);   // RT_GROUP_ICON, the id csc uses
            }
            if (!EndUpdateResource(h, !ok)) throw new Exception("EndUpdateResource " + Marshal.GetLastWin32Error());
        }

        // ---------- run an app (its own process)
        public static int Run(string[] args) {
            string id = args.Length > 1 ? args[1].ToLowerInvariant() : "";
            string file = args.Length > 2 ? args[2] : null;
            W.SetProcessDPIAware(); Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            Form f;
            switch (id) {
                case "text": f = new TextApp(file); break;
                case "calc": f = new CalcApp(); break;
                case "image": f = new ImageApp(file); break;
                case "monitor": f = new MonitorApp(); break;
                case "clocks": f = new ClocksApp(); break;
                default: MessageBox.Show("Невідома програма: " + id, "valo.os"); return 1;
            }
            try { var a = LIST.First(x => x[0] == id); f.Icon = new Icon(new MemoryStream(Ico(new[] { IconPng(a, 32), IconPng(a, 16) }, new[] { 32, 16 }))); } catch { }
            Application.Run(f);
            return 0;
        }
    }

    // ---------------------------------------------------------------- base window: libadwaita-like header bar, theme, resize
    class HdrBtn { public int Glyph; public string Text, Tip; public Action Do; public bool Right, On; public RectangleF R; }

    class AppForm : Form {
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int s);
        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int m, IntPtr w, IntPtr l);
        protected Theme th; protected float s = 1f; protected FontFamily ff; int seen = -1;
        protected readonly List<HdrBtn> hdr = new List<HdrBtn>();
        readonly Dictionary<string, Font> fonts = new Dictionary<string, Font>();
        protected string Subtitle; HdrBtn hoverBtn; RectangleF minR, maxR, closeR; int hoverWin;
        string toast; long toastAt; readonly System.Windows.Forms.Timer themeT = new System.Windows.Forms.Timer { Interval = 1500 };
        protected float HdrH { get { return P(46); } }
        protected Rectangle Body { get { return new Rectangle(0, (int)HdrH, ClientSize.Width, ClientSize.Height - (int)HdrH); } }

        public AppForm(string title, int w, int h) {
            Text = title; FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.Manual; DoubleBuffered = true; KeyPreview = true; AutoScaleMode = AutoScaleMode.None;
            foreach (string n in new[] { "JetBrainsMono Nerd Font", "JetBrainsMono NF", "Symbols Nerd Font" }) { try { ff = new FontFamily(n); break; } catch { } }
            if (ff == null) ff = FontFamily.GenericSansSerif;
            using (Graphics g = CreateGraphics()) s = g.DpiX / 96f;
            BarState.Load(); th = Theme.FromState(); seen = BarState.Version; BackColor = th.Solid;
            Rectangle wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            int ww = (int)Math.Min(P(w), wa.Width - 40), hh = (int)Math.Min(P(h), wa.Height - 40);
            Bounds = new Rectangle(wa.Left + (wa.Width - ww) / 2, wa.Top + (wa.Height - hh) / 2, ww, hh);
            MinimumSize = new Size((int)P(320), (int)P(240));
            themeT.Tick += (a, b) => { if (BarState.Changed(ref seen)) { th = Theme.FromState(); BackColor = th.Solid; OnTheme(); Invalidate(true); } };
            themeT.Start();
        }
        protected virtual void OnTheme() { }
        protected override void OnHandleCreated(EventArgs e) {
            base.OnHandleCreated(e);
            int round = 2; try { DwmSetWindowAttribute(Handle, 33, ref round, 4); } catch { }
            int dark = 1; try { DwmSetWindowAttribute(Handle, 20, ref dark, 4); } catch { }
        }
        protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.Style |= 0x00020000 | 0x00040000 | 0x00010000; return cp; } }
        protected override void WndProc(ref Message m) {
            if (m.Msg == 0x0083 && m.WParam != IntPtr.Zero) { m.Result = IntPtr.Zero; return; }
            if (m.Msg == 0x0084) {
                base.WndProc(ref m);
                var p = PointToClient(new Point((short)(m.LParam.ToInt32() & 0xFFFF), (short)((m.LParam.ToInt32() >> 16) & 0xFFFF)));
                int e = (int)P(6); bool l = p.X < e, r = p.X > Width - e, t = p.Y < e, b = p.Y > Height - e;
                if (WindowState == FormWindowState.Maximized) { m.Result = (IntPtr)1; return; }
                if (t && l) m.Result = (IntPtr)13; else if (t && r) m.Result = (IntPtr)14; else if (b && l) m.Result = (IntPtr)16; else if (b && r) m.Result = (IntPtr)17;
                else if (l) m.Result = (IntPtr)10; else if (r) m.Result = (IntPtr)11; else if (t) m.Result = (IntPtr)12; else if (b) m.Result = (IntPtr)15;
                else m.Result = (IntPtr)1;
                return;
            }
            base.WndProc(ref m);
        }
        protected override void OnResize(EventArgs e) {
            base.OnResize(e);
            if (WindowState == FormWindowState.Maximized) { var wa = Screen.FromHandle(Handle).WorkingArea; if (Bounds != wa) Bounds = wa; }   // borderless: keep the bar / dock visible
            Invalidate();
        }
        protected float P(float v) { return v * s; }
        protected Font F(float px, FontStyle st = FontStyle.Regular, bool glyph = false) {
            string k = (glyph ? "g" : "u") + px + st; Font f;
            if (!fonts.TryGetValue(k, out f)) { f = glyph ? new Font(ff, P(px), st, GraphicsUnit.Pixel) : new Font("Segoe UI", P(px), st, GraphicsUnit.Pixel); fonts[k] = f; }
            return f;
        }
        protected Font Mono(float px) {
            string k = "m" + px; Font f;
            if (!fonts.TryGetValue(k, out f)) { try { f = new Font("JetBrainsMono Nerd Font", P(px), GraphicsUnit.Pixel); if (f.Name != "JetBrainsMono Nerd Font") f = new Font("Consolas", P(px), GraphicsUnit.Pixel); } catch { f = new Font("Consolas", P(px), GraphicsUnit.Pixel); } fonts[k] = f; }
            return f;
        }
        protected Color Card { get { return Theme.Mix(th.Solid, th.Text, 0.06f); } }
        protected Color Card2 { get { return Theme.Mix(th.Solid, th.Text, 0.12f); } }
        protected Color HdrBg { get { return Theme.Mix(th.Solid, th.Text, 0.035f); } }
        protected HdrBtn Btn(int glyph, string tip, Action a, bool right = false) { var b = new HdrBtn { Glyph = glyph, Tip = tip, Do = a, Right = right }; hdr.Add(b); return b; }
        protected HdrBtn TextBtn(string text, Action a, bool right = false) { var b = new HdrBtn { Text = text, Do = a, Right = right }; hdr.Add(b); return b; }
        protected void Toast(string t) { toast = t; toastAt = Environment.TickCount; Invalidate(); var tm = new System.Windows.Forms.Timer { Interval = 2600 }; tm.Tick += (a, b) => { tm.Stop(); tm.Dispose(); Invalidate(); }; tm.Start(); }
        protected static void Fill(Graphics g, RectangleF r, float rad, Color c) { using (var p = BarForm.Round(r, rad)) using (var b = new SolidBrush(c)) g.FillPath(b, p); }
        protected static string Fit(Graphics g, string t, Font f, float w) {
            if (string.IsNullOrEmpty(t)) return ""; if (BarForm.Measure(g, t, f).Width <= w) return t;
            int lo = 0, hi = t.Length; while (lo < hi) { int mid = (lo + hi + 1) / 2; if (BarForm.Measure(g, t.Substring(0, mid) + "…", f).Width <= w) lo = mid; else hi = mid - 1; }
            return t.Substring(0, lo) + "…";
        }
        protected void Center(Graphics g, string t, Font f, Color c, float cx, float cy) { SizeF z = BarForm.Measure(g, t, f); BarForm.DrawText(g, t, f, c, cx - z.Width / 2, cy); }
        protected void Glyph(Graphics g, int cp, float px, Color c, float cx, float cy) { Center(g, char.ConvertFromUtf32(cp), F(px, FontStyle.Regular, true), c, cx, cy); }

        protected virtual void PaintBody(Graphics g) { }
        protected override void OnPaint(PaintEventArgs e) {
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            PaintBody(g);
            // header bar
            using (var b = new SolidBrush(HdrBg)) g.FillRectangle(b, 0, 0, Width, HdrH);
            using (var b = new SolidBrush(Theme.Mix(th.Solid, th.Text, 0.1f))) g.FillRectangle(b, 0, HdrH - 1, Width, 1);
            float lx = P(8), rx = Width - P(8);
            // window buttons (GNOME: small round, right)
            closeR = new RectangleF(rx - P(26), HdrH / 2 - P(13), P(26), P(26)); maxR = new RectangleF(closeR.Left - P(32), closeR.Top, P(26), P(26)); minR = new RectangleF(maxR.Left - P(32), closeR.Top, P(26), P(26));
            int[] wg = { 0xF0374, WindowState == FormWindowState.Maximized ? 0xF05B2 : 0xF05AF, 0xF0156 }; RectangleF[] wr = { minR, maxR, closeR };
            for (int i = 0; i < 3; i++) { using (var b = new SolidBrush(hoverWin == i + 1 ? (i == 2 ? th.Accent2 : Card2) : Theme.Mix(th.Solid, th.Text, 0.09f))) g.FillEllipse(b, wr[i]); Glyph(g, wg[i], 13, th.Text, wr[i].Left + wr[i].Width / 2, wr[i].Top + wr[i].Height / 2); }
            rx = minR.Left - P(10);
            // text buttons on the left are a view switcher: centred, like GNOME (the title then hides)
            var tabs = hdr.Where(x => x.Text != null && !x.Right).ToList();
            float tabsW = tabs.Sum(x => BarForm.Measure(g, x.Text, F(13, FontStyle.Bold)).Width + P(24)) + P(4) * Math.Max(0, tabs.Count - 1), tx0 = Width / 2f - tabsW / 2;
            if (tabs.Count > 0) Fill(g, new RectangleF(tx0 - P(4), HdrH / 2 - P(19), tabsW + P(8), P(38)), P(10), Theme.Mix(th.Solid, th.Text, 0.07f));
            foreach (var b in hdr) {
                float w = b.Text != null ? BarForm.Measure(g, b.Text, F(13, FontStyle.Bold)).Width + P(24) : P(36);
                RectangleF r;
                if (tabs.Contains(b)) { r = new RectangleF(tx0, HdrH / 2 - P(15), w, P(30)); tx0 += w + P(4); }
                else { r = b.Right ? new RectangleF(rx - w, HdrH / 2 - P(17), w, P(34)) : new RectangleF(lx, HdrH / 2 - P(17), w, P(34)); if (b.Right) rx -= w + P(6); else lx += w + P(6); }
                b.R = r;
                if (b.On || b == hoverBtn) Fill(g, r, P(8), b.On ? Color.FromArgb(70, th.Accent) : Card2);
                if (b.Text != null) BarForm.DrawText(g, b.Text, F(13, FontStyle.Bold), th.Text, r.Left + P(12), r.Top + r.Height / 2);
                else Glyph(g, b.Glyph, 17, th.Text, r.Left + r.Width / 2, r.Top + r.Height / 2);
            }
            float tw = Math.Min(rx - lx, Width - 2 * Math.Max(lx, Width - rx)) - P(20);
            string title = Fit(g, Text, F(14, FontStyle.Bold), tw);
            if (tabs.Count > 0 || tw < P(90)) { }
            else if (Subtitle == null) Center(g, title, F(14, FontStyle.Bold), th.Text, Width / 2f, HdrH / 2);
            else { Center(g, title, F(13, FontStyle.Bold), th.Text, Width / 2f, HdrH / 2 - P(8)); Center(g, Fit(g, Subtitle, F(11), tw), F(11), th.Muted, Width / 2f, HdrH / 2 + P(9)); }
            if (toast != null && Environment.TickCount - toastAt < 2500) {
                SizeF z = BarForm.Measure(g, toast, F(13)); var r = new RectangleF((Width - z.Width) / 2 - P(18), Height - P(70), z.Width + P(36), P(40));
                Fill(g, r, P(20), Theme.Mix(th.Solid, th.Text, 0.85f)); BarForm.DrawText(g, toast, F(13), th.Solid, r.Left + P(18), r.Top + r.Height / 2);
            }
            using (var pen = new Pen(Theme.Mix(th.Solid, th.Text, 0.14f))) g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }
        readonly ToolTip tip = new ToolTip(); string tipShown;
        protected override void OnMouseMove(MouseEventArgs e) {
            base.OnMouseMove(e);
            if (e.Y > HdrH) { if (hoverBtn != null || hoverWin != 0) { hoverBtn = null; hoverWin = 0; Invalidate(new Rectangle(0, 0, Width, (int)HdrH)); } return; }
            var b = hdr.FirstOrDefault(x => x.R.Contains(e.Location)); int hw = minR.Contains(e.Location) ? 1 : maxR.Contains(e.Location) ? 2 : closeR.Contains(e.Location) ? 3 : 0;
            if (b != hoverBtn || hw != hoverWin) { hoverBtn = b; hoverWin = hw; Invalidate(new Rectangle(0, 0, Width, (int)HdrH)); }
            string t = b != null ? b.Tip : hw == 1 ? "Згорнути" : hw == 2 ? "Розгорнути" : hw == 3 ? "Закрити" : null;
            if (t != tipShown) { tipShown = t; if (t == null) tip.Hide(this); else tip.Show(t, this, e.X + 10, e.Y + 22, 2000); }
        }
        protected override void OnMouseDown(MouseEventArgs e) {
            base.OnMouseDown(e);
            if (e.Y > HdrH || e.Button != MouseButtons.Left) return;
            var b = hdr.FirstOrDefault(x => x.R.Contains(e.Location));
            if (b != null) { b.Do(); Invalidate(); return; }
            if (minR.Contains(e.Location)) { WindowState = FormWindowState.Minimized; return; }
            if (maxR.Contains(e.Location)) { ToggleMax(); return; }
            if (closeR.Contains(e.Location)) { Close(); return; }
            if (e.Clicks == 2) { ToggleMax(); return; }
            ReleaseCapture(); SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero);
        }
        protected void ToggleMax() { WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hoverBtn = null; hoverWin = 0; Invalidate(new Rectangle(0, 0, Width, (int)HdrH)); }
        // a themed question box (Так / Ні)
        protected bool Ask(string q, string yes) {
            using (var d = new Form { FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false, Size = new Size((int)P(380), (int)P(150)), BackColor = Theme.Mix(th.Solid, th.Text, 0.05f), KeyPreview = true }) {
                var tl = new Label { Text = q, ForeColor = th.Text, Font = F(14), Bounds = new Rectangle((int)P(20), (int)P(18), (int)P(340), (int)P(64)) };
                var by = new Button { Text = yes, DialogResult = DialogResult.Yes, FlatStyle = FlatStyle.Flat, BackColor = th.Accent, ForeColor = th.Ink, Font = F(13, FontStyle.Bold), Bounds = new Rectangle((int)P(200), (int)P(96), (int)P(160), (int)P(36)) };
                var bn = new Button { Text = "Скасувати", DialogResult = DialogResult.No, FlatStyle = FlatStyle.Flat, BackColor = Card2, ForeColor = th.Text, Font = F(13), Bounds = new Rectangle((int)P(20), (int)P(96), (int)P(160), (int)P(36)) };
                by.FlatAppearance.BorderSize = 0; bn.FlatAppearance.BorderSize = 0;
                d.Controls.AddRange(new Control[] { tl, by, bn }); d.AcceptButton = by; d.CancelButton = bn;
                d.Paint += (a, e) => { using (var pen = new Pen(th.Border)) e.Graphics.DrawRectangle(pen, 0, 0, d.Width - 1, d.Height - 1); };
                return d.ShowDialog(this) == DialogResult.Yes;
            }
        }
    }
}
