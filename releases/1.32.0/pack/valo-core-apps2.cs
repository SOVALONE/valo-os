// valo.exe — «Програми valo» (1.31.0): Текстовий редактор, Калькулятор, Перегляд зображень, Системний монітор, Годинники.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Media;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace Valo {
    // ================================================================ Текстовий редактор
    class TextApp : AppForm {
        readonly TextBox ed = new TextBox { Multiline = true, BorderStyle = BorderStyle.None, ScrollBars = ScrollBars.None, AcceptsTab = true, AcceptsReturn = true, WordWrap = true, HideSelection = false, MaxLength = 0 };
        readonly TextBox find = new TextBox { BorderStyle = BorderStyle.None, Visible = false };
        string path; bool dirty, loading; Encoding enc = new UTF8Encoding(false); float size = 15;
        HdrBtn wrapBtn;
        public TextApp(string file) : base("Без назви", 900, 680) {
            Controls.Add(ed); Controls.Add(find);
            Btn(0xF0214, "Відкрити… (Ctrl+O)", Open);
            Btn(0xF0415, "Новий документ (Ctrl+N)", New);
            Btn(0xF0193, "Зберегти (Ctrl+S)", () => Save(false), true);
            Btn(0xF0349, "Знайти (Ctrl+F)", ShowFind, true);
            wrapBtn = Btn(0xF05B6, "Перенесення рядків", () => { ed.WordWrap = !ed.WordWrap; wrapBtn.On = ed.WordWrap;  }, true); wrapBtn.On = true;
            ed.TextChanged += (a, b) => { if (!loading && !dirty) { dirty = true; Retitle(); } Invalidate(StatusR()); };
            ed.KeyUp += (a, b) => Invalidate(StatusR()); ed.MouseUp += (a, b) => Invalidate(StatusR());
            find.KeyDown += (a, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; FindNext(e.Shift); } if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; find.Visible = false; Lay(); ed.Focus(); } };
            AllowDrop = true; DragEnter += (a, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
            DragDrop += (a, e) => { var f = (string[])e.Data.GetData(DataFormats.FileDrop); if (f != null && f.Length > 0 && Confirm()) Load2(f[0]); };
            OnTheme(); Lay();
            if (file != null && File.Exists(file)) Load2(file);
        }
        protected override void OnTheme() { ed.BackColor = th.Solid; ed.ForeColor = th.Text; ed.Font = Mono(size); find.BackColor = Card2; find.ForeColor = th.Text; find.Font = F(13); }
        Rectangle StatusR() { return new Rectangle(0, Height - (int)P(28), Width, (int)P(28)); }
        void Lay() {
            int top = (int)HdrH + (find.Visible ? (int)P(44) : 0);
            ed.Bounds = new Rectangle((int)P(14), top + (int)P(8), Width - (int)P(18), Height - top - (int)P(8) - (int)P(28));
            find.Bounds = new Rectangle((int)P(26), (int)(HdrH + P(13)), (int)P(300), (int)P(20));
        }
        protected override void OnResize(EventArgs e) { base.OnResize(e); if (ed != null) Lay(); }
        void Retitle() { Text = (dirty ? "• " : "") + (path == null ? "Без назви" : Path.GetFileName(path)); Subtitle = path == null ? null : Path.GetDirectoryName(path); Invalidate(new Rectangle(0, 0, Width, (int)HdrH)); }
        protected override void PaintBody(Graphics g) {
            if (find.Visible) { var r = new RectangleF(P(14), HdrH + P(6), P(324), P(34)); Fill(g, r, P(8), Card2); }
            var sr = StatusR(); using (var b = new SolidBrush(HdrBg)) g.FillRectangle(b, sr);
            int pos = ed.SelectionStart, line = ed.GetLineFromCharIndex(pos), col = pos - ed.GetFirstCharIndexFromLine(line);
            int words = ed.TextLength < 400000 ? ed.Text.Split(new[] { ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries).Length : -1;
            string st = "Рядок " + (line + 1) + ", стовпець " + (col + 1) + "   ·   " + ed.TextLength + " симв." + (words >= 0 ? " · " + words + " сл." : "") + "   ·   " + (enc is UTF8Encoding ? "UTF-8" : enc.WebName.ToUpperInvariant()) + "   ·   Ctrl+колесо — розмір";
            BarForm.DrawText(g, st, F(11), th.Muted, P(14), sr.Top + sr.Height / 2);
        }
        bool Confirm() {
            if (!dirty) return true;
            var r = MessageBox.Show(this, "Зберегти зміни в «" + (path == null ? "Без назви" : Path.GetFileName(path)) + "»?", "Текстовий редактор", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (r == DialogResult.Cancel) return false;
            if (r == DialogResult.Yes) return Save(false);
            return true;
        }
        void New() { if (!Confirm()) return; loading = true; ed.Text = ""; loading = false; path = null; dirty = false; enc = new UTF8Encoding(false); Retitle(); }
        void Open() {
            if (!Confirm()) return;
            using (var d = new OpenFileDialog { Filter = "Текстові файли|*.txt;*.md;*.log;*.ini;*.json;*.xml;*.csv;*.ps1;*.cs;*.js;*.html;*.css;*.py|Усі файли|*.*" }) if (d.ShowDialog(this) == DialogResult.OK) Load2(d.FileName);
        }
        void Load2(string f) {
            try {
                var bytes = File.ReadAllBytes(f);
                if (bytes.Length > 30 * 1024 * 1024) { Toast("Файл завеликий для редактора"); return; }
                enc = Detect(bytes);
                loading = true; ed.Text = enc.GetString(bytes, Pre(bytes, enc), bytes.Length - Pre(bytes, enc)).Replace("\r\n", "\n").Replace("\n", "\r\n"); loading = false;
                path = f; dirty = false; Retitle(); ed.SelectionStart = 0; ed.ScrollToCaret();
            } catch (Exception e) { Toast("Не вдалося відкрити: " + e.Message); }
        }
        static int Pre(byte[] b, Encoding e) { byte[] p = e.GetPreamble(); if (p.Length == 0 || b.Length < p.Length) return 0; for (int i = 0; i < p.Length; i++) if (b[i] != p[i]) return 0; return p.Length; }
        static Encoding Detect(byte[] b) {
            if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) return new UTF8Encoding(true);
            if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE) return Encoding.Unicode;
            if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF) return Encoding.BigEndianUnicode;
            try { new UTF8Encoding(false, true).GetString(b); return new UTF8Encoding(false); } catch { return Encoding.GetEncoding(1251); }
        }
        bool Save(bool asNew) {
            if (path == null || asNew) {
                using (var d = new SaveFileDialog { Filter = "Текстовий файл|*.txt|Усі файли|*.*", FileName = path == null ? "Без назви.txt" : Path.GetFileName(path) }) {
                    if (d.ShowDialog(this) != DialogResult.OK) return false; path = d.FileName;
                }
            }
            try { File.WriteAllText(path, ed.Text, enc); dirty = false; Retitle(); Toast("Збережено"); return true; } catch (Exception e) { Toast("Не вдалося зберегти: " + e.Message); return false; }
        }
        void ShowFind() { find.Visible = true; Lay(); find.Focus(); find.SelectAll(); Invalidate(); }
        void FindNext(bool back) {
            string q = find.Text; if (q.Length == 0) return; string t = ed.Text;
            int i = back ? t.LastIndexOf(q, Math.Max(0, ed.SelectionStart - 1), StringComparison.CurrentCultureIgnoreCase) : t.IndexOf(q, ed.SelectionStart + ed.SelectionLength, StringComparison.CurrentCultureIgnoreCase);
            if (i < 0) i = back ? t.LastIndexOf(q, StringComparison.CurrentCultureIgnoreCase) : t.IndexOf(q, StringComparison.CurrentCultureIgnoreCase);
            if (i < 0) { Toast("Не знайдено"); return; }
            ed.Select(i, q.Length); ed.ScrollToCaret();
        }
        protected override bool ProcessCmdKey(ref Message msg, Keys k) {
            if (k == (Keys.Control | Keys.S)) { Save(false); return true; }
            if (k == (Keys.Control | Keys.Shift | Keys.S)) { Save(true); return true; }
            if (k == (Keys.Control | Keys.O)) { Open(); return true; }
            if (k == (Keys.Control | Keys.N)) { New(); return true; }
            if (k == (Keys.Control | Keys.F)) { ShowFind(); return true; }
            if (k == Keys.F3 || k == (Keys.Shift | Keys.F3)) { FindNext(k != Keys.F3); return true; }
            if (k == (Keys.Control | Keys.W)) { Close(); return true; }
            if (k == (Keys.Control | Keys.A) && ed.Focused) { ed.SelectAll(); return true; }
            if (k == (Keys.Control | Keys.Oemplus) || k == (Keys.Control | Keys.Add)) { size = Math.Min(40, size + 1); OnTheme(); return true; }
            if (k == (Keys.Control | Keys.OemMinus) || k == (Keys.Control | Keys.Subtract)) { size = Math.Max(9, size - 1); OnTheme(); return true; }
            return base.ProcessCmdKey(ref msg, k);
        }
        protected override void OnFormClosing(FormClosingEventArgs e) { if (!Confirm()) e.Cancel = true; base.OnFormClosing(e); }
    }

    // ================================================================ Калькулятор
    class CalcApp : AppForm {
        string expr = "", result = ""; readonly List<string[]> hist = new List<string[]>(); bool showHist;
        readonly List<Tuple<RectangleF, string>> keys = new List<Tuple<RectangleF, string>>(); string hoverKey, pressKey;
        static readonly string[][] PAD = {
            new[] { "C", "(", ")", "÷" }, new[] { "7", "8", "9", "×" }, new[] { "4", "5", "6", "−" }, new[] { "1", "2", "3", "+" }, new[] { "%", "0", ",", "=" } };
        static readonly string[] EXTRA = { "√", "x²", "^", "⌫" };
        HdrBtn histBtn;
        public CalcApp() : base("Калькулятор", 380, 600) {
            histBtn = Btn(0xF02DA, "Історія", () => { showHist = !showHist; histBtn.On = showHist; Invalidate(); });
            Btn(0xF018F, "Копіювати результат (Ctrl+C)", Copy, true);
        }
        void Copy() { string r = result.Length > 0 ? result.TrimStart('=', ' ') : expr; if (r.Length > 0) { try { Clipboard.SetText(r); Toast("Скопійовано"); } catch { } } }
        void Eval(bool final) {
            double v;
            string e = expr.Replace("−", "-").Replace("×", "*").Replace("÷", "/");
            if (e.Trim().Length > 0 && Smart.Calc(e.Contains("+") || e.Contains("-") || e.Contains("*") || e.Contains("/") || e.Contains("^") || e.Contains("%") || e.Contains("sqrt") ? e : e + "+0", out v)) {
                string r = Smart.Fmt(v, 12);
                if (final) { hist.Insert(0, new[] { expr, r }); if (hist.Count > 30) hist.RemoveAt(30); expr = r.Replace(" ", "").Replace(" ", ""); result = ""; }
                else result = "= " + r;
            } else result = final ? "Помилка" : "";
        }
        void Key(string k) {
            switch (k) {
                case "C": expr = ""; result = ""; break;
                case "⌫": if (expr.Length > 0) expr = expr.Substring(0, expr.Length - (expr.EndsWith("sqrt(") ? 5 : 1)); Eval(false); break;
                case "=": Eval(true); break;
                case "√": expr += "sqrt("; break;
                case "x²": expr += "^2"; Eval(false); break;
                default: expr += k; Eval(false); break;
            }
            Invalidate();
        }
        protected override void PaintBody(Graphics g) {
            keys.Clear();
            float pad = P(14), w = Width - pad * 2, y = HdrH + pad;
            if (showHist) {
                Fill(g, new RectangleF(pad, y, w, Height - y - pad), P(14), Card);
                float hy = y + P(12);
                if (hist.Count == 0) BarForm.DrawText(g, "Тут з’являться обчислення", F(13), th.Muted, pad + P(14), hy + P(10));
                foreach (var h in hist) {
                    if (hy > Height - P(60)) break;
                    var r = new RectangleF(pad + P(6), hy, w - P(12), P(48));
                    if (hoverKey == "h" + h[1] + h[0]) Fill(g, r, P(10), Card2);
                    BarForm.DrawText(g, Fit(g, h[0], F(12), w - P(30)), F(12), th.Muted, r.Left + P(10), r.Top + P(14));
                    BarForm.DrawText(g, "= " + h[1], F(16, FontStyle.Bold), th.Text, r.Left + P(10), r.Top + P(34));
                    keys.Add(Tuple.Create(r, "h" + h[1] + h[0])); hy += P(52);
                }
                return;
            }
            // display
            var dr = new RectangleF(pad, y, w, P(130)); Fill(g, dr, P(16), Card);
            string ex = expr.Length == 0 ? "0" : expr.Replace("sqrt", "√").Replace("*", "×").Replace("/", "÷");
            float fs = 34; while (fs > 14 && BarForm.Measure(g, ex, F(fs)).Width > w - P(28)) fs -= 2;
            SizeF ez = BarForm.Measure(g, ex, F(fs)); BarForm.DrawText(g, Fit(g, ex, F(fs), w - P(28)), F(fs), th.Text, dr.Right - P(14) - Math.Min(ez.Width, w - P(28)), dr.Top + P(44));
            if (result.Length > 0) { SizeF rz = BarForm.Measure(g, result, F(20)); BarForm.DrawText(g, result, F(20), result == "Помилка" ? th.Accent2 : th.Accent, dr.Right - P(14) - rz.Width, dr.Top + P(98)); }
            y += P(130) + P(12);
            // keypad
            float gap = P(8), kh = (Height - y - pad - gap * 5) / 6, kw = (w - gap * 3) / 4;
            for (int i = 0; i < 4; i++) KeyBtn(g, new RectangleF(pad + i * (kw + gap), y, kw, kh), EXTRA[i], true);
            y += kh + gap;
            for (int r = 0; r < 5; r++) { for (int c = 0; c < 4; c++) KeyBtn(g, new RectangleF(pad + c * (kw + gap), y, kw, kh), PAD[r][c], false); y += kh + gap; }
        }
        void KeyBtn(Graphics g, RectangleF r, string k, bool small) {
            bool op = "÷×−+".Contains(k), eq = k == "=", hv = hoverKey == k, pr = pressKey == k;
            Color c = eq ? th.Accent : op ? Theme.Mix(th.Solid, th.Accent, 0.22f) : small || k == "C" ? Card2 : Card;
            if (hv) c = Theme.Mix(c, th.Text, 0.08f); if (pr) c = Theme.Mix(c, th.Text, 0.16f);
            Fill(g, r, P(14), c);
            Center(g, k, F(small ? 16 : 20, eq || op ? FontStyle.Bold : FontStyle.Regular), eq ? th.Ink : k == "C" ? th.Accent2 : th.Text, r.Left + r.Width / 2, r.Top + r.Height / 2);
            keys.Add(Tuple.Create(r, k));
        }
        protected override void OnMouseMove(MouseEventArgs e) {
            base.OnMouseMove(e); var k = keys.FirstOrDefault(x => x.Item1.Contains(e.Location)); string hk = k != null ? k.Item2 : null;
            if (hk != hoverKey) { hoverKey = hk; Cursor = hk != null ? Cursors.Hand : Cursors.Default; Invalidate(); }
        }
        protected override void OnMouseDown(MouseEventArgs e) {
            base.OnMouseDown(e);
            var k = keys.FirstOrDefault(x => x.Item1.Contains(e.Location)); if (k == null) return;
            if (k.Item2.StartsWith("h")) { var h = hist.FirstOrDefault(x => "h" + x[1] + x[0] == k.Item2); if (h != null) { expr = h[0]; Eval(false); showHist = false; histBtn.On = false; Invalidate(); } return; }
            pressKey = k.Item2; Key(k.Item2);
        }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); pressKey = null; Invalidate(); }
        protected override bool ProcessCmdKey(ref Message msg, Keys k) {
            if (k == (Keys.Control | Keys.C)) { Copy(); return true; }
            if (k == (Keys.Control | Keys.V)) { try { expr += Clipboard.GetText().Trim(); Eval(false); Invalidate(); } catch { } return true; }
            if (k == Keys.Enter || k == Keys.Return) { Key("="); return true; }
            if (k == Keys.Back) { Key("⌫"); return true; }
            if (k == Keys.Escape || k == Keys.Delete) { Key("C"); return true; }
            return base.ProcessCmdKey(ref msg, k);
        }
        protected override void OnKeyPress(KeyPressEventArgs e) {
            char c = e.KeyChar;
            if (char.IsDigit(c) || "()^%".IndexOf(c) >= 0) Key(c.ToString());
            else if (c == '.' || c == ',') Key(",");
            else if (c == '+') Key("+"); else if (c == '-') Key("−"); else if (c == '*') Key("×"); else if (c == '/') Key("÷"); else if (c == '=') Key("=");
            e.Handled = true;
        }
    }

    // ================================================================ Перегляд зображень
    class ImageApp : AppForm {
        Image img; string path; List<string> folder = new List<string>(); int idx = -1;
        float zoom = 0; PointF pan; Point dragFrom; PointF panFrom; bool dragging; int rot;
        static readonly string[] EXT = { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".tif", ".tiff", ".ico", ".jfif" };
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct SHFILEOPSTRUCT { public IntPtr hwnd; public uint wFunc; public string pFrom; public string pTo; public ushort fFlags; public bool fAnyOperationsAborted; public IntPtr hNameMappings; public string lpszProgressTitle; }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHFileOperation(ref SHFILEOPSTRUCT op);
        public ImageApp(string file) : base("Перегляд зображень", 1000, 720) {
            Btn(0xF0214, "Відкрити… (Ctrl+O)", Open);
            Btn(0xF0141, "Попереднє (←)", () => Step(-1)); Btn(0xF0142, "Наступне (→)", () => Step(1));
            Btn(0xF01B4, "У кошик (Delete)", Trash, true);
            Btn(0xF0467, "Повернути (R)", () => { rot = (rot + 90) % 360; if (img != null) img.RotateFlip(RotateFlipType.Rotate90FlipNone); zoom = 0; Invalidate(); }, true);
            Btn(0xF0293, "Розмір: вписати / 100% (F)", () => { zoom = zoom == 0 ? 1 : 0; pan = PointF.Empty; Invalidate(); }, true);
            AllowDrop = true; DragEnter += (a, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
            DragDrop += (a, e) => { var f = (string[])e.Data.GetData(DataFormats.FileDrop); if (f != null && f.Length > 0) Load2(f[0]); };
            if (file != null && File.Exists(file)) Load2(file);
        }
        void Open() { using (var d = new OpenFileDialog { Filter = "Зображення|*.jpg;*.jpeg;*.png;*.gif;*.bmp;*.tif;*.tiff;*.ico;*.jfif|Усі файли|*.*" }) if (d.ShowDialog(this) == DialogResult.OK) Load2(d.FileName); }
        void Load2(string f) {
            try {
                Image n; using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) { var ms = new MemoryStream(); fs.CopyTo(ms); ms.Position = 0; n = Image.FromStream(ms); }
                if (img != null) { ImageAnimator.StopAnimate(img, OnFrame); img.Dispose(); }
                img = n; path = f; zoom = 0; pan = PointF.Empty; rot = 0;
                if (ImageAnimator.CanAnimate(img)) ImageAnimator.Animate(img, OnFrame);
                string dir = Path.GetDirectoryName(f);
                folder = Directory.GetFiles(dir).Where(x => EXT.Contains(Path.GetExtension(x).ToLowerInvariant())).OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase).ToList();
                idx = folder.FindIndex(x => string.Equals(x, f, StringComparison.OrdinalIgnoreCase));
                Text = Path.GetFileName(f); Subtitle = img.Width + " × " + img.Height + " · " + Size2(new FileInfo(f).Length) + (folder.Count > 1 ? " · " + (idx + 1) + " з " + folder.Count : "");
                Invalidate();
            } catch (Exception e) { Toast("Не вдалося відкрити: " + e.Message); }
        }
        void OnFrame(object o, EventArgs e) { try { BeginInvoke((Action)Invalidate); } catch { } }
        static string Size2(long b) { return b > 1 << 20 ? (b / 1048576.0).ToString("0.0") + " МБ" : (b / 1024) + " КБ"; }
        void Step(int d) { if (folder.Count == 0) return; idx = (idx + d + folder.Count) % folder.Count; Load2(folder[idx]); }
        void Trash() {
            if (path == null || !Ask("Перемістити «" + Path.GetFileName(path) + "» у кошик?", "У кошик")) return;
            string p = path; var next = folder.Count > 1 ? folder[(idx + 1) % folder.Count] : null;
            if (img != null) { ImageAnimator.StopAnimate(img, OnFrame); img.Dispose(); img = null; }
            var op = new SHFILEOPSTRUCT { hwnd = Handle, wFunc = 3, pFrom = p + "\0\0", fFlags = 0x40 | 0x10 | 0x400 };   // delete, allow undo, no confirm, no error UI
            int r = SHFileOperation(ref op);
            if (r != 0) { Toast("Не вдалося видалити"); Load2(p); return; }
            Toast("Переміщено в кошик");
            if (next != null && next != p) Load2(next); else { path = null; Text = "Перегляд зображень"; Subtitle = null; Invalidate(); }
        }
        RectangleF ImgRect() {
            var b = Body; if (img == null) return RectangleF.Empty;
            float fit = Math.Min(1f, Math.Min((b.Width - P(40)) / (float)img.Width, (b.Height - P(40)) / (float)img.Height));
            float z = zoom == 0 ? fit : zoom, w = img.Width * z, h = img.Height * z;
            return new RectangleF(b.Left + (b.Width - w) / 2 + pan.X, b.Top + (b.Height - h) / 2 + pan.Y, w, h);
        }
        protected override void PaintBody(Graphics g) {
            var b = Body; using (var br = new SolidBrush(Theme.Mix(th.Solid, Color.Black, 0.25f))) g.FillRectangle(br, b);
            if (img == null) {
                Glyph(g, 0xF02E9, 64, th.Muted, b.Left + b.Width / 2, b.Top + b.Height / 2 - P(30));
                Center(g, "Відкрийте зображення або перетягніть його сюди", F(15), th.Muted, b.Left + b.Width / 2, b.Top + b.Height / 2 + P(30));
                return;
            }
            ImageAnimator.UpdateFrames(img);
            var r = ImgRect(); g.InterpolationMode = (zoom == 0 || zoom < 1) ? InterpolationMode.HighQualityBicubic : InterpolationMode.NearestNeighbor; g.PixelOffsetMode = PixelOffsetMode.Half;
            var st = g.Save(); g.SetClip(b); g.DrawImage(img, r); g.Restore(st);
            if (zoom != 0) { string z = Math.Round(zoom * 100) + "%"; SizeF zs = BarForm.Measure(g, z, F(12)); var zr = new RectangleF(b.Right - zs.Width - P(34), b.Bottom - P(44), zs.Width + P(20), P(28)); Fill(g, zr, P(14), Color.FromArgb(200, th.Solid)); BarForm.DrawText(g, z, F(12), th.Text, zr.Left + P(10), zr.Top + zr.Height / 2); }
        }
        protected override void OnMouseWheel(MouseEventArgs e) {
            if (img == null) return;
            var r = ImgRect(); float cur = r.Width / img.Width, nz = Math.Max(0.05f, Math.Min(16f, cur * (e.Delta > 0 ? 1.2f : 1 / 1.2f)));
            // keep the point under the cursor in place
            float fx = (e.X - r.Left) / r.Width, fy = (e.Y - r.Top) / r.Height; zoom = nz; var b = Body;
            float w = img.Width * nz, h = img.Height * nz;
            pan = new PointF(e.X - fx * w - (b.Left + (b.Width - w) / 2), e.Y - fy * h - (b.Top + (b.Height - h) / 2));
            Invalidate();
        }
        protected override void OnMouseDown(MouseEventArgs e) {
            base.OnMouseDown(e);
            if (e.Y > HdrH && e.Button == MouseButtons.Left) { if (e.Clicks == 2) { ToggleMax(); return; } dragging = true; dragFrom = e.Location; panFrom = pan; Cursor = Cursors.SizeAll; }
        }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (dragging) { pan = new PointF(panFrom.X + e.X - dragFrom.X, panFrom.Y + e.Y - dragFrom.Y); Invalidate(); } }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); dragging = false; Cursor = Cursors.Default; }
        protected override bool ProcessCmdKey(ref Message msg, Keys k) {
            if (k == Keys.Right || k == Keys.Space || k == Keys.PageDown) { Step(1); return true; }
            if (k == Keys.Left || k == Keys.Back || k == Keys.PageUp) { Step(-1); return true; }
            if (k == Keys.Delete) { Trash(); return true; }
            if (k == Keys.R) { rot = (rot + 90) % 360; if (img != null) img.RotateFlip(RotateFlipType.Rotate90FlipNone); zoom = 0; Invalidate(); return true; }
            if (k == Keys.F || k == Keys.D0 || k == Keys.NumPad0) { zoom = zoom == 0 ? 1 : 0; pan = PointF.Empty; Invalidate(); return true; }
            if (k == Keys.F11) { ToggleMax(); return true; }
            if (k == Keys.Escape) { if (WindowState == FormWindowState.Maximized) ToggleMax(); else Close(); return true; }
            if (k == (Keys.Control | Keys.O)) { Open(); return true; }
            if (k == (Keys.Control | Keys.C) && img != null) { try { Clipboard.SetImage(img); Toast("Скопійовано"); } catch { } return true; }
            return base.ProcessCmdKey(ref msg, k);
        }
    }

    // ================================================================ Системний монітор
    class MonitorApp : AppForm {
        [StructLayout(LayoutKind.Sequential)] struct FILETIME { public uint Lo, Hi; public ulong V { get { return ((ulong)Hi << 32) | Lo; } } }
        [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user);
        [StructLayout(LayoutKind.Sequential)] class MEMSTAT { public uint dwLength = 64; public uint dwMemoryLoad; public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual; }
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx([In, Out] MEMSTAT m);
        class PRow { public int Pid; public string Name, Title; public double Cpu; public long Mem; public TimeSpan LastT; }
        readonly System.Windows.Forms.Timer t = new System.Windows.Forms.Timer { Interval = 1500 };
        string tab = "proc"; HdrBtn bProc, bRes; readonly TextBox search = new TextBox { BorderStyle = BorderStyle.None };
        Dictionary<int, PRow> rows = new Dictionary<int, PRow>(); List<PRow> view = new List<PRow>(); string sort = "cpu"; int selPid = -1; float scroll;
        ulong lastIdle, lastTotal; DateTime lastAt = DateTime.UtcNow; long lastRx, lastTx;
        readonly List<float> cpuH = new List<float>(), memH = new List<float>(), rxH = new List<float>(), txH = new List<float>();
        float cpu, memPct; ulong memUsed, memTotal; double rxRate, txRate;
        readonly List<Tuple<RectangleF, Action>> clicks = new List<Tuple<RectangleF, Action>>();
        public MonitorApp() : base("Системний монітор", 980, 680) {
            bProc = TextBtn("Процеси", () => { tab = "proc"; Upd(); }); bRes = TextBtn("Ресурси", () => { tab = "res"; Upd(); });
            TextBtn("Завершити процес", Kill, true);
            Controls.Add(search); search.TextChanged += (a, b) => { scroll = 0; Rebuild(); Invalidate(); };
            t.Tick += (a, b) => Sample(); Sample(); t.Start(); Upd(); OnTheme();
        }
        protected override void OnTheme() { search.BackColor = Card2; search.ForeColor = th.Text; search.Font = F(13); }
        void Upd() { bProc.On = tab == "proc"; bRes.On = tab == "res"; search.Visible = tab == "proc"; Lay(); Invalidate(); }
        void Lay() { search.Bounds = new Rectangle((int)P(30), (int)(HdrH + P(15)), (int)P(260), (int)P(20)); }
        protected override void OnResize(EventArgs e) { base.OnResize(e); if (search != null) Lay(); }
        static void Push(List<float> l, float v) { l.Add(v); if (l.Count > 60) l.RemoveAt(0); }
        void Sample() {
            var now = DateTime.UtcNow; double dt = Math.Max(0.2, (now - lastAt).TotalSeconds); lastAt = now;
            FILETIME i, k, u; if (GetSystemTimes(out i, out k, out u)) {
                ulong tot = k.V + u.V; if (lastTotal > 0 && tot > lastTotal) cpu = 100f * (1 - (float)(i.V - lastIdle) / (tot - lastTotal)); lastIdle = i.V; lastTotal = tot;
            }
            var m = new MEMSTAT(); if (GlobalMemoryStatusEx(m)) { memTotal = m.ullTotalPhys; memUsed = m.ullTotalPhys - m.ullAvailPhys; memPct = m.dwMemoryLoad; }
            long rx = 0, tx = 0;
            try { foreach (var n in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()) { if (n.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up || n.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback) continue; var s2 = n.GetIPStatistics(); rx += s2.BytesReceived; tx += s2.BytesSent; } } catch { }
            if (lastRx > 0) { rxRate = Math.Max(0, (rx - lastRx) / dt); txRate = Math.Max(0, (tx - lastTx) / dt); } lastRx = rx; lastTx = tx;
            Push(cpuH, Math.Max(0, Math.Min(100, cpu))); Push(memH, memPct); Push(rxH, (float)rxRate); Push(txH, (float)txRate);
            int cores = Environment.ProcessorCount; var seen = new HashSet<int>();
            foreach (var p in Process.GetProcesses()) {
                try {
                    seen.Add(p.Id); PRow r;
                    if (!rows.TryGetValue(p.Id, out r)) { r = new PRow { Pid = p.Id, Name = p.ProcessName }; rows[p.Id] = r; try { r.LastT = p.TotalProcessorTime; } catch { } }
                    else { try { var tt = p.TotalProcessorTime; r.Cpu = Math.Max(0, (tt - r.LastT).TotalSeconds / dt / cores * 100); r.LastT = tt; } catch { r.Cpu = 0; } }
                    r.Mem = p.WorkingSet64; r.Title = p.MainWindowTitle;
                } catch { } finally { p.Dispose(); }
            }
            foreach (var id in rows.Keys.Where(x => !seen.Contains(x)).ToList()) rows.Remove(id);
            Rebuild(); Invalidate();
        }
        void Rebuild() {
            string q = search.Text.Trim().ToLowerInvariant();
            var l = rows.Values.Where(r => q.Length == 0 || r.Name.ToLowerInvariant().Contains(q) || (r.Title ?? "").ToLowerInvariant().Contains(q) || r.Pid.ToString() == q);
            view = (sort == "cpu" ? l.OrderByDescending(r => r.Cpu).ThenByDescending(r => r.Mem) : sort == "mem" ? l.OrderByDescending(r => r.Mem) : sort == "pid" ? l.OrderBy(r => r.Pid) : l.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)).ToList();
        }
        void Kill() {
            var r = view.FirstOrDefault(x => x.Pid == selPid); if (r == null) { Toast("Спершу виберіть процес"); return; }
            if (!Ask("Завершити «" + r.Name + "» (PID " + r.Pid + ")? Незбережені дані буде втрачено.", "Завершити")) return;
            try { using (var p = Process.GetProcessById(r.Pid)) p.Kill(); Toast("Завершено: " + r.Name); } catch (Exception e) { Toast("Не вдалося: " + e.Message); }
        }
        static string Mb(double b) { return b >= 1073741824 ? (b / 1073741824).ToString("0.0") + " ГБ" : (b / 1048576).ToString("0") + " МБ"; }
        static string Rate(double b) { return b >= 1048576 ? (b / 1048576).ToString("0.0") + " МБ/с" : (b / 1024).ToString("0") + " КБ/с"; }
        protected override void PaintBody(Graphics g) {
            clicks.Clear(); var b = Body; float pad = P(14);
            if (tab == "proc") {
                Fill(g, new RectangleF(pad, b.Top + P(8), P(300), P(34)), P(8), Card2);
                string sum = "Процесів: " + view.Count + " · ЦП " + cpu.ToString("0") + "% · пам'ять " + Mb(memUsed) + " з " + Mb(memTotal);
                SizeF sz = BarForm.Measure(g, sum, F(12)); BarForm.DrawText(g, sum, F(12), th.Muted, Width - pad - sz.Width, b.Top + P(25));
                float y = b.Top + P(52), x0 = pad, w = Width - pad * 2;
                string[][] cols = { new[] { "name", "Назва" }, new[] { "cpu", "ЦП" }, new[] { "mem", "Пам'ять" }, new[] { "pid", "PID" } };
                float[] cx = { x0 + P(12), x0 + w - P(300), x0 + w - P(190), x0 + w - P(70) };
                for (int i = 0; i < 4; i++) {
                    var hr = new RectangleF(cx[i] - P(6), y, i == 0 ? P(200) : P(90), P(26)); string key = cols[i][0];
                    BarForm.DrawText(g, cols[i][1] + (sort == key ? " ▾" : ""), F(12, FontStyle.Bold), sort == key ? th.Accent : th.Muted, cx[i], y + P(13));
                    clicks.Add(Tuple.Create(hr, (Action)(() => { sort = key; Rebuild(); Invalidate(); })));
                }
                y += P(30);
                var list = new RectangleF(x0, y, w, b.Bottom - y - pad); Fill(g, list, P(12), Card);
                var st = g.Save(); g.SetClip(list);
                float rh = P(32); int first = (int)(scroll / rh);
                for (int i = first; i < view.Count; i++) {
                    float ry = list.Top + i * rh - scroll; if (ry > list.Bottom) break;
                    var r = view[i]; var rr = new RectangleF(list.Left, ry, list.Width, rh);
                    if (r.Pid == selPid) Fill(g, RectangleF.Inflate(rr, -P(4), -P(2)), P(8), Color.FromArgb(70, th.Accent));
                    string nm = r.Name + (string.IsNullOrEmpty(r.Title) ? "" : "  —  " + r.Title);
                    BarForm.DrawText(g, Fit(g, nm, F(13), cx[1] - cx[0] - P(20)), F(13), th.Text, cx[0], ry + rh / 2);
                    BarForm.DrawText(g, r.Cpu.ToString("0.0") + "%", F(13), r.Cpu > 20 ? th.Accent : th.Text, cx[1], ry + rh / 2);
                    BarForm.DrawText(g, Mb(r.Mem), F(13), th.Text, cx[2], ry + rh / 2);
                    BarForm.DrawText(g, r.Pid.ToString(), F(13), th.Muted, cx[3], ry + rh / 2);
                    int pid = r.Pid; clicks.Add(Tuple.Create(rr, (Action)(() => { selPid = pid; Invalidate(); })));
                }
                g.Restore(st);
                maxScroll = Math.Max(0, view.Count * rh - list.Height);
            } else {
                float w = (Width - pad * 3) / 2, h = (b.Height - pad * 3) / 2;
                Graph(g, new RectangleF(pad, b.Top + pad, w, h), "Процесор", cpu.ToString("0") + "%", cpuH, 100, null, Environment.ProcessorCount + " логічних ядер");
                Graph(g, new RectangleF(pad * 2 + w, b.Top + pad, w, h), "Пам'ять", memPct.ToString("0") + "%", memH, 100, null, Mb(memUsed) + " з " + Mb(memTotal));
                float mx = Math.Max(65536, Math.Max(rxH.Count > 0 ? rxH.Max() : 0, txH.Count > 0 ? txH.Max() : 0) * 1.2f);
                Graph(g, new RectangleF(pad, b.Top + pad * 2 + h, w, h), "Мережа", "↓ " + Rate(rxRate), rxH, mx, txH, "↑ " + Rate(txRate));
                // disks
                var dr = new RectangleF(pad * 2 + w, b.Top + pad * 2 + h, w, h); Fill(g, dr, P(14), Card);
                BarForm.DrawText(g, "Диски", F(14, FontStyle.Bold), th.Text, dr.Left + P(16), dr.Top + P(22));
                float y = dr.Top + P(46);
                foreach (var d in DriveInfo.GetDrives()) {
                    try {
                        if (!d.IsReady || (d.DriveType != DriveType.Fixed && d.DriveType != DriveType.Removable)) continue; if (y > dr.Bottom - P(30)) break;
                        float used = 1f - (float)d.AvailableFreeSpace / d.TotalSize;
                        BarForm.DrawText(g, d.Name.TrimEnd('\\') + " " + (d.VolumeLabel ?? ""), F(12), th.Text, dr.Left + P(16), y + P(8));
                        string fr = "вільно " + Mb(d.AvailableFreeSpace) + " з " + Mb(d.TotalSize); SizeF fz = BarForm.Measure(g, fr, F(11));
                        BarForm.DrawText(g, fr, F(11), th.Muted, dr.Right - P(16) - fz.Width, y + P(8));
                        var bar = new RectangleF(dr.Left + P(16), y + P(20), dr.Width - P(32), P(8)); Fill(g, bar, P(4), Card2);
                        Fill(g, new RectangleF(bar.Left, bar.Top, Math.Max(P(8), bar.Width * used), bar.Height), P(4), used > 0.9f ? th.Accent2 : th.Accent);
                        y += P(44);
                    } catch { }
                }
            }
        }
        float maxScroll;
        void Graph(Graphics g, RectangleF r, string title, string big, List<float> h, float max, List<float> h2, string sub) {
            Fill(g, r, P(14), Card);
            BarForm.DrawText(g, title, F(14, FontStyle.Bold), th.Text, r.Left + P(16), r.Top + P(22));
            SizeF bz = BarForm.Measure(g, big, F(20, FontStyle.Bold)); BarForm.DrawText(g, big, F(20, FontStyle.Bold), th.Accent, r.Right - P(16) - bz.Width, r.Top + P(24));
            if (sub != null) { SizeF sz = BarForm.Measure(g, sub, F(11)); BarForm.DrawText(g, sub, F(11), h2 != null ? th.Accent2 : th.Muted, r.Right - P(16) - sz.Width, r.Top + P(46)); }
            var gr = new RectangleF(r.Left + P(16), r.Top + P(62), r.Width - P(32), r.Height - P(78));
            using (var pen = new Pen(Theme.Mix(th.Solid, th.Text, 0.08f))) for (int i = 1; i < 4; i++) g.DrawLine(pen, gr.Left, gr.Top + gr.Height * i / 4, gr.Right, gr.Top + gr.Height * i / 4);
            Line(g, gr, h, max, th.Accent); if (h2 != null) Line(g, gr, h2, max, th.Accent2);
        }
        void Line(Graphics g, RectangleF gr, List<float> h, float max, Color c) {
            if (h.Count < 2) return;
            var pts = h.Select((v, i) => new PointF(gr.Right - (h.Count - 1 - i) * gr.Width / 59f, gr.Bottom - Math.Min(1, v / max) * gr.Height)).ToList();
            using (var pen = new Pen(c, P(2))) g.DrawLines(pen, pts.ToArray());
            pts.Add(new PointF(pts[pts.Count - 1].X, gr.Bottom)); pts.Add(new PointF(pts[0].X, gr.Bottom));
            using (var b = new SolidBrush(Color.FromArgb(40, c))) g.FillPolygon(b, pts.ToArray());
        }
        protected override void OnMouseDown(MouseEventArgs e) {
            base.OnMouseDown(e); if (e.Y <= HdrH) return;
            var c = clicks.LastOrDefault(x => x.Item1.Contains(e.Location)); if (c != null) c.Item2();
            if (e.Clicks == 2 && tab == "proc" && selPid > 0) Kill();
        }
        protected override void OnMouseWheel(MouseEventArgs e) { scroll = Math.Max(0, Math.Min(maxScroll, scroll - e.Delta / 120f * P(96))); Invalidate(); }
        protected override bool ProcessCmdKey(ref Message msg, Keys k) {
            if (k == Keys.Delete && !search.Focused) { Kill(); return true; }
            if ((k == Keys.Down || k == Keys.Up) && tab == "proc" && view.Count > 0) {
                int i = view.FindIndex(x => x.Pid == selPid); i = Math.Max(0, Math.Min(view.Count - 1, i + (k == Keys.Down ? 1 : -1))); selPid = view[i].Pid;
                float rh = P(32); if (i * rh < scroll) scroll = i * rh; Invalidate(); return true;
            }
            if (k == (Keys.Control | Keys.F)) { tab = "proc"; Upd(); search.Focus(); return true; }
            return base.ProcessCmdKey(ref msg, k);
        }
    }

    // ================================================================ Годинники
    class ClocksApp : AppForm {
        string tab = "world"; HdrBtn bW, bA, bS, bT;
        readonly System.Windows.Forms.Timer t = new System.Windows.Forms.Timer { Interval = 50 };
        readonly Stopwatch sw = new Stopwatch(); readonly List<TimeSpan> laps = new List<TimeSpan>();
        TimeSpan timerSet = TimeSpan.FromMinutes(5); DateTime timerEnd; TimeSpan timerLeft; bool timerRun, timerRang;
        readonly List<Tuple<RectangleF, Action>> clicks = new List<Tuple<RectangleF, Action>>(); RectangleF hoverR;
        readonly TextBox alarmText = new TextBox { BorderStyle = BorderStyle.None }; int alH = 7, alM = 0;
        static readonly CultureInfo UK = new CultureInfo("uk-UA");
        public ClocksApp() : base("Годинники", 760, 600) {
            bW = TextBtn("Світ", () => Tab("world")); bA = TextBtn("Будильники", () => Tab("alarm")); bS = TextBtn("Секундомір", () => Tab("stop")); bT = TextBtn("Таймер", () => Tab("timer"));
            Controls.Add(alarmText); alarmText.KeyDown += (a, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; AddAlarm(); } };
            t.Tick += (a, b) => { if (tab == "stop" || tab == "timer" || timerRun) Invalidate(); if (timerRun && DateTime.Now >= timerEnd) { timerRun = false; timerLeft = TimeSpan.Zero; Ring(); } if (DateTime.Now.Millisecond < 60) Invalidate(); };
            t.Start(); Tab("world"); OnTheme();
        }
        protected override void OnTheme() { alarmText.BackColor = Card2; alarmText.ForeColor = th.Text; alarmText.Font = F(14); }
        void Tab(string x) { tab = x; bW.On = x == "world"; bA.On = x == "alarm"; bS.On = x == "stop"; bT.On = x == "timer"; alarmText.Visible = x == "alarm"; Invalidate(); }
        void Ring() {
            timerRang = true; Invalidate();
            try { using (var p = new SoundPlayer(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"Media\Alarm01.wav"))) p.Play(); } catch { SystemSounds.Exclamation.Play(); }
            WindowState = WindowState == FormWindowState.Minimized ? FormWindowState.Normal : WindowState; Activate();
        }
        static long Ms(DateTime local) { return (long)(local.ToUniversalTime() - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds; }
        static DateTime FromMs(double ms) { return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(ms).ToLocalTime(); }
        // alarms are valo reminders (they ring from the background even when this window is closed)
        void AddAlarm() {
            var at = DateTime.Today.AddHours(alH).AddMinutes(alM); if (at <= DateTime.Now) at = at.AddDays(1);
            string txt = alarmText.Text.Trim(); if (txt.Length == 0) txt = "Будильник";
            var r = new Dictionary<string, object> { { "id", Ms(DateTime.Now) }, { "text", "⏰ " + txt }, { "at", Ms(at) } };
            Bridge.Send("reminder", new JavaScriptSerializer().Serialize(r));
            var day = BarState.Get("day") as Dictionary<string, object>;
            if (day != null) { var l = (day["reminders"] as System.Collections.IList ?? new System.Collections.ArrayList()).Cast<object>().ToList(); l.Add(r); day["reminders"] = l.ToArray(); }
            alarmText.Text = ""; Toast("Будильник на " + at.ToString("HH:mm") + (at.Date > DateTime.Today ? " завтра" : "")); Invalidate();
        }
        void DelAlarm(object id) {
            var day = BarState.Get("day") as Dictionary<string, object>; if (day == null) return;
            var l = (day["reminders"] as System.Collections.IList ?? new System.Collections.ArrayList()).Cast<Dictionary<string, object>>().Where(x => Convert.ToString(x["id"]) != Convert.ToString(id)).ToArray();
            day["reminders"] = l;
            Bridge.Send("set", new JavaScriptSerializer().Serialize(new Dictionary<string, object> { { "ls", new Dictionary<string, object> { { "valo.reminders", new JavaScriptSerializer().Serialize(l) } } } }));
            Invalidate();
        }
        RectangleF Btn2(Graphics g, RectangleF r, string text, bool primary, Action a) {
            Fill(g, r, P(r.Height / 2), primary ? th.Accent : (hoverR == r ? Theme.Mix(Card2, th.Text, 0.06f) : Card2));
            Center(g, text, F(14, FontStyle.Bold), primary ? th.Ink : th.Text, r.Left + r.Width / 2, r.Top + r.Height / 2);
            clicks.Add(Tuple.Create(r, a)); return r;
        }
        static string Fmt(TimeSpan x, bool cs) { return (x.TotalHours >= 1 ? ((int)x.TotalHours).ToString("00") + ":" : "") + x.Minutes.ToString("00") + ":" + x.Seconds.ToString("00") + (cs ? "," + (x.Milliseconds / 10).ToString("00") : ""); }
        protected override void PaintBody(Graphics g) {
            clicks.Clear(); var b = Body; float pad = P(18), cx = Width / 2f;
            if (tab == "world") {
                var now = DateTime.Now;
                Center(g, now.ToString("HH:mm:ss"), F(54, FontStyle.Bold), th.Text, cx, b.Top + P(70));
                Center(g, now.ToString("dddd, d MMMM yyyy", UK), F(15), th.Muted, cx, b.Top + P(118));
                var day = BarState.Get("day") as Dictionary<string, object>;
                var cl = day != null ? (day["clocks"] as System.Collections.IList) : null;
                float y = b.Top + P(160), w = Math.Min(P(560), Width - pad * 2), x = cx - w / 2;
                if (cl != null) foreach (Dictionary<string, object> c in cl) {
                    var r = new RectangleF(x, y, w, P(60)); Fill(g, r, P(14), Card);
                    BarForm.DrawText(g, Convert.ToString(c["n"]), F(15, FontStyle.Bold), th.Text, r.Left + P(18), r.Top + P(22));
                    BarForm.DrawText(g, Convert.ToString(c["diff"]), F(12), th.Muted, r.Left + P(18), r.Top + P(42));
                    string tt = Convert.ToString(c["t"]); SizeF z = BarForm.Measure(g, tt, F(24, FontStyle.Bold)); BarForm.DrawText(g, tt, F(24, FontStyle.Bold), th.Accent, r.Right - P(18) - z.Width, r.Top + r.Height / 2);
                    y += P(68);
                }
                Center(g, "Міста світового часу ті самі, що в центрі керування (оновлюються щохвилини).", F(12), th.Muted, cx, Math.Min(Height - P(30), y + P(16)));
            } else if (tab == "alarm") {
                float w = Math.Min(P(560), Width - pad * 2), x = cx - w / 2, y = b.Top + P(26);
                // time picker
                var hr = new RectangleF(x, y, P(110), P(96)); var mr = new RectangleF(x + P(130), y, P(110), P(96));
                foreach (var pr in new[] { Tuple.Create(hr, alH.ToString("00"), 0), Tuple.Create(mr, alM.ToString("00"), 1) }) {
                    Fill(g, pr.Item1, P(14), Card); Center(g, pr.Item2, F(44, FontStyle.Bold), th.Text, pr.Item1.Left + pr.Item1.Width / 2, pr.Item1.Top + pr.Item1.Height / 2);
                    int which = pr.Item3;
                    var up = new RectangleF(pr.Item1.Left, pr.Item1.Top, pr.Item1.Width, pr.Item1.Height / 2); var dn = new RectangleF(pr.Item1.Left, pr.Item1.Top + pr.Item1.Height / 2, pr.Item1.Width, pr.Item1.Height / 2);
                    clicks.Add(Tuple.Create(up, (Action)(() => { if (which == 0) alH = (alH + 1) % 24; else alM = (alM + 5) % 60; Invalidate(); })));
                    clicks.Add(Tuple.Create(dn, (Action)(() => { if (which == 0) alH = (alH + 23) % 24; else alM = (alM + 55) % 60; Invalidate(); })));
                }
                Center(g, ":", F(40, FontStyle.Bold), th.Text, x + P(120), y + P(46));
                BarForm.DrawText(g, "клік угорі / внизу або коліщатко — змінити", F(11), th.Muted, x, y + P(110));
                var tr = new RectangleF(x + P(260), y + P(10), w - P(260), P(36)); Fill(g, tr, P(10), Card2);
                if (alarmText.Text.Length == 0 && !alarmText.Focused) BarForm.DrawText(g, "Назва (необов'язково)", F(13), th.Muted, tr.Left + P(12), tr.Top + tr.Height / 2);
                alarmText.Bounds = new Rectangle((int)(tr.Left + P(12)), (int)(tr.Top + P(8)), (int)(tr.Width - P(24)), (int)P(22));
                clicks.Add(Tuple.Create(tr, (Action)(() => alarmText.Focus())));
                Btn2(g, new RectangleF(x + P(260), y + P(56), w - P(260), P(40)), "Додати будильник", true, AddAlarm);
                y += P(140);
                BarForm.DrawText(g, "Будильники й нагадування", F(14, FontStyle.Bold), th.Text, x, y + P(10)); y += P(28);
                var day = BarState.Get("day") as Dictionary<string, object>;
                var rl = day != null ? (day["reminders"] as System.Collections.IList) : null; int n = 0;
                if (rl != null) foreach (Dictionary<string, object> r in rl) {
                    if (y > Height - P(60)) break;
                    var at = FromMs(Convert.ToDouble(r["at"], CultureInfo.InvariantCulture)); object id = r["id"];
                    var rr = new RectangleF(x, y, w, P(54)); Fill(g, rr, P(14), Card);
                    BarForm.DrawText(g, at.ToString("HH:mm"), F(22, FontStyle.Bold), th.Accent, rr.Left + P(16), rr.Top + rr.Height / 2);
                    BarForm.DrawText(g, Fit(g, Convert.ToString(r["text"]) + (at.Date > DateTime.Today ? " · " + at.ToString("d MMM", UK) : ""), F(14), w - P(160)), F(14), th.Text, rr.Left + P(100), rr.Top + rr.Height / 2);
                    var dr = new RectangleF(rr.Right - P(46), rr.Top + P(11), P(32), P(32)); Fill(g, dr, P(16), hoverR == dr ? th.Accent2 : Card2); Glyph(g, 0xF0156, 14, th.Text, dr.Left + P(16), dr.Top + P(16));
                    clicks.Add(Tuple.Create(dr, (Action)(() => DelAlarm(id)))); y += P(60); n++;
                }
                if (n == 0) BarForm.DrawText(g, "Поки нічого. Будильники дзвонять, навіть коли це вікно закрите.", F(13), th.Muted, x, y + P(12));
            } else if (tab == "stop") {
                Center(g, Fmt(sw.Elapsed, true), F(60, FontStyle.Bold), th.Text, cx, b.Top + P(100));
                float bw = P(150);
                Btn2(g, new RectangleF(cx - bw - P(8), b.Top + P(160), bw, P(48)), sw.IsRunning ? "Пауза" : sw.Elapsed > TimeSpan.Zero ? "Далі" : "Старт", true, () => { if (sw.IsRunning) sw.Stop(); else sw.Start(); Invalidate(); });
                Btn2(g, new RectangleF(cx + P(8), b.Top + P(160), bw, P(48)), sw.IsRunning ? "Коло" : "Скинути", false, () => { if (sw.IsRunning) laps.Insert(0, sw.Elapsed); else { sw.Reset(); laps.Clear(); } Invalidate(); });
                float y = b.Top + P(230), w = Math.Min(P(440), Width - pad * 2);
                for (int i = 0; i < laps.Count && y < Height - P(40); i++) {
                    var lap = laps[i] - (i + 1 < laps.Count ? laps[i + 1] : TimeSpan.Zero);
                    var r = new RectangleF(cx - w / 2, y, w, P(40)); Fill(g, r, P(10), Card);
                    BarForm.DrawText(g, "Коло " + (laps.Count - i), F(13), th.Muted, r.Left + P(14), r.Top + r.Height / 2);
                    Center(g, "+" + Fmt(lap, true), F(14, FontStyle.Bold), th.Accent, r.Left + r.Width / 2, r.Top + r.Height / 2);
                    string tt = Fmt(laps[i], true); SizeF z = BarForm.Measure(g, tt, F(14)); BarForm.DrawText(g, tt, F(14), th.Text, r.Right - P(14) - z.Width, r.Top + r.Height / 2);
                    y += P(46);
                }
            } else {
                var left = timerRun ? timerEnd - DateTime.Now : timerLeft > TimeSpan.Zero ? timerLeft : timerSet; if (left < TimeSpan.Zero) left = TimeSpan.Zero;
                float rad = P(110), cy = b.Top + P(150);
                using (var pen = new Pen(Card2, P(10))) g.DrawEllipse(pen, cx - rad, cy - rad, rad * 2, rad * 2);
                float k = (float)(left.TotalSeconds / Math.Max(1, timerSet.TotalSeconds));
                if (k > 0) using (var pen = new Pen(timerRang ? th.Accent2 : th.Accent, P(10)) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawArc(pen, cx - rad, cy - rad, rad * 2, rad * 2, -90, 360 * k);
                Center(g, Fmt(left, false), F(44, FontStyle.Bold), th.Text, cx, cy);
                if (timerRang && !timerRun) Center(g, "Час вийшов!", F(15, FontStyle.Bold), th.Accent2, cx, cy + P(44));
                float y = cy + rad + P(30);
                if (!timerRun && timerLeft == TimeSpan.Zero) {
                    int[] pre = { 1, 3, 5, 10, 15, 25, 30, 60 }; float pw = P(64), total = pre.Length * pw + (pre.Length - 1) * P(6), px = cx - total / 2;
                    foreach (int m in pre) { int mm = m; var r = new RectangleF(px, y, pw, P(34)); bool on = timerSet.TotalMinutes == m; Fill(g, r, P(17), on ? Color.FromArgb(80, th.Accent) : hoverR == r ? Theme.Mix(Card2, th.Text, 0.06f) : Card); Center(g, m + " хв", F(12, on ? FontStyle.Bold : FontStyle.Regular), th.Text, r.Left + pw / 2, r.Top + P(17)); clicks.Add(Tuple.Create(r, (Action)(() => { timerSet = TimeSpan.FromMinutes(mm); timerRang = false; Invalidate(); }))); px += pw + P(6); }
                    y += P(50);
                }
                float bw = P(150);
                Btn2(g, new RectangleF(cx - bw - P(8), y, bw, P(48)), timerRun ? "Пауза" : timerLeft > TimeSpan.Zero ? "Далі" : "Старт", true, () => {
                    if (timerRun) { timerLeft = timerEnd - DateTime.Now; timerRun = false; }
                    else { timerEnd = DateTime.Now + (timerLeft > TimeSpan.Zero ? timerLeft : timerSet); timerRun = true; timerRang = false; }
                    Invalidate();
                });
                Btn2(g, new RectangleF(cx + P(8), y, bw, P(48)), "Скинути", false, () => { timerRun = false; timerLeft = TimeSpan.Zero; timerRang = false; Invalidate(); });
            }
        }
        protected override void OnMouseMove(MouseEventArgs e) {
            base.OnMouseMove(e); var c = clicks.LastOrDefault(x => x.Item1.Contains(e.Location)); var r = c != null ? c.Item1 : RectangleF.Empty;
            if (r != hoverR) { hoverR = r; Cursor = c != null ? Cursors.Hand : Cursors.Default; Invalidate(); }
        }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Y <= HdrH) return; ActiveControl = null; var c = clicks.LastOrDefault(x => x.Item1.Contains(e.Location)); if (c != null) c.Item2(); }
        protected override void OnMouseWheel(MouseEventArgs e) {
            if (tab != "alarm") return; float cx = Width / 2f, w = Math.Min(P(560), Width - P(36)), x = cx - w / 2;
            if (e.X < x + P(120)) alH = (alH + (e.Delta > 0 ? 1 : 23)) % 24; else alM = (alM + (e.Delta > 0 ? 1 : 59)) % 60; Invalidate();
        }
        protected override bool ProcessCmdKey(ref Message msg, Keys k) {
            if (k == Keys.Space && !alarmText.Focused) {
                if (tab == "stop") { if (sw.IsRunning) sw.Stop(); else sw.Start(); Invalidate(); return true; }
                if (tab == "timer") { if (timerRun) { timerLeft = timerEnd - DateTime.Now; timerRun = false; } else { timerEnd = DateTime.Now + (timerLeft > TimeSpan.Zero ? timerLeft : timerSet); timerRun = true; timerRang = false; } Invalidate(); return true; }
            }
            return base.ProcessCmdKey(ref msg, k);
        }
    }
}
