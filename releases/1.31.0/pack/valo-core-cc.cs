// valo.exe — the control centre in C# (1.29.0), split like GNOME:
//   "quick": quick settings under the status chips — sound / mic / brightness / warm sliders, Wi‑Fi (networks), Bluetooth,
//            travel, focus, warm screen, microphone tiles, modes, media, battery, settings / lock / power;
//   "day":   under the clock — date, month calendar with .ics events, weather forecast, world clocks, reminders, notes.
// Lives in the bar process when valo\cc-cs exists (valo.exe cc install|remove). Data: valo-cc.ps1 (radios, Wi‑Fi,
// brightness, cover art), the helper pipe (mixer, microphone, CPU/RAM, Bluetooth batteries), bar-state.json (prefs, day).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace Valo {
    class CcHit { public RectangleF R; public Action Click; public Action<float> Drag; public string Tip; }

    class CcForm : Form {
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int s);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        [DllImport("user32.dll")] static extern bool LockWorkStation();
        [DllImport("powrprof.dll")] static extern bool SetSuspendState(bool hibernate, bool force, bool wakeup);

        public string Mode = "quick";
        Theme th; float s = 1f; FontFamily ff; int seen = -1;
        readonly Dictionary<string, Font> fonts = new Dictionary<string, Font>();
        List<CcHit> hits = new List<CcHit>(); CcHit hover, dragging;
        readonly System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer { Interval = 500 };
        // quick
        object cc; bool ccBusy; string expand; Dictionary<string, object> mic, audio, sysm, btb; int bright = -1, briPending = -1; System.Windows.Forms.Timer briT;
        Image art; string artKey = ""; long ccAt;
        readonly List<float> cpuH = new List<float>(), ramH = new List<float>();
        // day
        DateTime month = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        TextBox notes, remText; bool notesDirty; long notesAt;
        static readonly CultureInfo UK = new CultureInfo("uk-UA");

        public CcForm() {
            Text = "valo cc"; FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; TopMost = true;
            DoubleBuffered = true; KeyPreview = true; AutoScaleMode = AutoScaleMode.None;
            foreach (string n in new[] { "JetBrainsMono Nerd Font", "JetBrainsMono NF", "Symbols Nerd Font" }) { try { ff = new FontFamily(n); break; } catch { } }
            if (ff == null) ff = FontFamily.GenericSansSerif;
            tick.Tick += (a, b) => {
                if (BarState.Changed(ref seen)) { th = Theme.FromState(); BackColor = Bg(); if (notes != null && !notes.Focused && !notesDirty) notes.Text = DayS("notes"); Relayout(); }
                if (notesDirty && Environment.TickCount - notesAt > 500) SaveNotes();
                if (Mode == "quick" && Environment.TickCount - ccAt > 8000) LoadCc();
                Invalidate();
            };
            HelperPipe.Message += m => {
                object t; if (!m.TryGetValue("type", out t)) return; string ty = Convert.ToString(t);
                if (ty != "mic" && ty != "audio" && ty != "sys" && ty != "bt") return;
                try {
                    BeginInvoke((Action)(() => {
                        if (ty == "mic") mic = m; else if (ty == "audio") audio = m; else if (ty == "bt") btb = m;
                        else { sysm = m; Push(cpuH, (float)N(m, "cpu", 0)); Push(ramH, (float)N(m, "ram", 0)); }
                        if (Visible) Relayout();
                    }));
                } catch { }
            };
            briT = new System.Windows.Forms.Timer { Interval = 140 };
            briT.Tick += (a, b) => { briT.Stop(); if (briPending >= 0) { int v = briPending; briPending = -1; PackPs.Run(this, "valo-cc.ps1", "-Action bright -Value " + v, null); } };
        }
        static void Push(List<float> l, float v) { l.Add(v); if (l.Count > 40) l.RemoveAt(0); }
        protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ExStyle |= 0x80; return cp; } }   // tool window
        float P(float v) { return v * s; }
        Font F(float px, FontStyle st = FontStyle.Regular, bool glyph = false) {
            string k = (glyph ? "g" : "u") + px + st; Font f;
            if (!fonts.TryGetValue(k, out f)) { f = glyph ? new Font(ff, P(px), st, GraphicsUnit.Pixel) : new Font("Segoe UI", P(px), st, GraphicsUnit.Pixel); fonts[k] = f; }
            return f;
        }
        Color Bg() { return Theme.Mix(th.Solid, Color.Black, 0.05f); }
        Color Card() { return Theme.Mix(th.Solid, th.Text, 0.07f); }
        Color Card2() { return Theme.Mix(th.Solid, th.Text, 0.13f); }
        static double N(Dictionary<string, object> d, string k, double def) { object o; if (d == null || !d.TryGetValue(k, out o) || o == null) return def; try { return Convert.ToDouble(o, CultureInfo.InvariantCulture); } catch { return def; } }
        static string S(Dictionary<string, object> d, string k) { object o; return d != null && d.TryGetValue(k, out o) && o != null ? Convert.ToString(o, CultureInfo.InvariantCulture) : null; }
        static bool B(Dictionary<string, object> d, string k) { object o; return d != null && d.TryGetValue(k, out o) && o is bool && (bool)o; }
        static IEnumerable<Dictionary<string, object>> L(object o) { var l = o as IList; if (l == null) yield break; foreach (var x in l) { var d = x as Dictionary<string, object>; if (d != null) yield return d; } }
        static Dictionary<string, object> Day() { return BarState.Get("day") as Dictionary<string, object>; }
        static string DayS(string k) { return S(Day(), k) ?? ""; }

        // ---------------------------------------------------------------- open / close
        public void Toggle(string mode) {
            if (Visible && Mode == mode) { Close2(); return; }
            Mode = mode; expand = null; BarState.Load(); th = Theme.FromState(); BackColor = Bg(); seen = BarState.Version;
            using (Graphics g = CreateGraphics()) s = g.DpiX / 96f;
            if (Mode == "quick") { LoadCc(); HelperPipe.Send("sysmon on"); HelperPipe.Send("bt"); HelperPipe.Send("mic list"); }
            else month = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
            EnsureBoxes(); Relayout();
            Opacity = 0; Show();
            int round = 2; try { DwmSetWindowAttribute(Handle, 33, ref round, 4); } catch { }
            keybd_event(0x12, 0, 0, UIntPtr.Zero); keybd_event(0x12, 0, 2, UIntPtr.Zero); SetForegroundWindow(Handle); Activate();
            ActiveControl = null; tick.Start();
            var fade = new System.Windows.Forms.Timer { Interval = 15 }; long t0 = Environment.TickCount;
            fade.Tick += (a, b) => { double k = Math.Min(1, (Environment.TickCount - t0) / 110.0); Opacity = k; if (k >= 1) { fade.Stop(); fade.Dispose(); } };
            fade.Start();
        }
        // dev: render to a PNG without showing (works while the PC is locked)
        public void Snap(string mode, string file) {
            Mode = mode; BarState.Load(); th = Theme.FromState(); BackColor = Bg(); s = 1f; CreateControl(); var hh = Handle; EnsureBoxes();
            sysm = new Dictionary<string, object> { { "cpu", 12 }, { "ramUsed", "9.1" }, { "ramTotal", "16" }, { "temp", 54 } };
            mic = new Dictionary<string, object> { { "vol", 70 }, { "mute", false } };
            float h; using (var bmp0 = new Bitmap(1, 1)) using (var g0 = Graphics.FromImage(bmp0)) h = Lay(g0, false);
            Size = new Size((int)P(Mode == "quick" ? 400 : 760), (int)h);
            using (var bmp = new Bitmap(Width, Height)) { DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height)); bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png); }
        }
        public void Close2() {
            if (!Visible) return;
            if (notesDirty) SaveNotes();
            tick.Stop(); Hide(); HelperPipe.Send("sysmon off"); Bridge.Send("ccclosed", null);
        }
        protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); BeginInvoke((Action)(() => { if (Visible && !CtxMenu.Open && !ContainsFocus) Close2(); })); }
        protected override bool ProcessCmdKey(ref Message msg, Keys k) {
            if (k == Keys.Escape) { Close2(); return true; }
            return base.ProcessCmdKey(ref msg, k);
        }
        void LoadCc() {
            if (ccBusy) return; ccBusy = true; ccAt = Environment.TickCount;
            PackPs.Run(this, "valo-cc.ps1", "-Action state", j => {
                ccBusy = false; if (j != null) { cc = j; var d = j as Dictionary<string, object>; bright = d != null && d.ContainsKey("bright") && d["bright"] != null ? (int)N(d, "bright", -1) : -1; }
                Relayout();
            });
            string key = Media.Has ? Media.Title + "|" + Media.Artist : "";
            if (key != artKey) {
                artKey = key; if (art != null) { art.Dispose(); art = null; }
                if (key != "") PackPs.Run(this, "valo-cc.ps1", "-Action art", j => { var d = j as Dictionary<string, object>; string a = S(d, "art"); if (a != null && key == artKey) art = PackPs.DataImage(a); Invalidate(); });
            }
        }
        Dictionary<string, object> Radio(string kind) {
            var d = cc as Dictionary<string, object>; if (d == null) return null;
            object o; return d.TryGetValue("radios", out o) ? L(o).FirstOrDefault(r => S(r, "kind") == kind) : null;
        }

        // ---------------------------------------------------------------- layout
        void EnsureBoxes() {
            if (notes == null) {
                notes = new TextBox { Multiline = true, BorderStyle = BorderStyle.None, ScrollBars = ScrollBars.None, AcceptsReturn = true, WordWrap = true };
                notes.TextChanged += (a, b) => { if (notes.Focused) { notesDirty = true; notesAt = Environment.TickCount; } };
                remText = new TextBox { BorderStyle = BorderStyle.None };
                remText.KeyDown += (a, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; AddRem(0); } };
                Controls.Add(notes); Controls.Add(remText);
                notes.Text = DayS("notes");
            }
            foreach (var tb in new[] { notes, remText }) { tb.BackColor = Card(); tb.ForeColor = th.Text; tb.Font = new Font("Segoe UI", P(13), GraphicsUnit.Pixel); tb.Visible = Mode == "day"; }
        }
        void SaveNotes() {
            notesDirty = false; var day = Day(); if (day != null) day["notes"] = notes.Text;
            Bridge.Send("set", new JavaScriptSerializer().Serialize(new Dictionary<string, object> { { "ls", new Dictionary<string, object> { { "valo.notes", notes.Text } } } }));
        }
        void AddRem(int minutes) {
            string t = remText.Text.Trim(); DateTime at = DateTime.Now.AddMinutes(minutes);
            var m = System.Text.RegularExpressions.Regex.Match(t, @"^(\d{1,2})[:.](\d{2})\s*(.*)$");
            if (minutes == 0) {
                if (!m.Success) { if (t.Length == 0) return; at = DateTime.Now.AddMinutes(15); }
                else {
                    int h = int.Parse(m.Groups[1].Value), mi = int.Parse(m.Groups[2].Value); if (h > 23 || mi > 59) return;
                    at = DateTime.Today.AddHours(h).AddMinutes(mi); if (at <= DateTime.Now) at = at.AddDays(1); t = m.Groups[3].Value.Trim();
                }
            }
            if (t.Length == 0) t = "Нагадування";
            long ms = (long)(at.ToUniversalTime() - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
            long id = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalMilliseconds;
            var r = new Dictionary<string, object> { { "id", id }, { "text", t }, { "at", ms } };
            Bridge.Send("reminder", new JavaScriptSerializer().Serialize(r));
            var day = Day(); if (day != null) { var l = (day["reminders"] as IList ?? new ArrayList()).Cast<object>().ToList(); l.Add(r); day["reminders"] = l.OrderBy(x => N(x as Dictionary<string, object>, "at", 0)).ToArray(); }
            remText.Text = ""; Relayout();
        }
        void DelRem(object id) {
            var day = Day(); if (day == null) return;
            var l = L(day["reminders"]).Where(x => Convert.ToString(x["id"]) != Convert.ToString(id)).ToArray(); day["reminders"] = l;
            Bridge.Send("set", new JavaScriptSerializer().Serialize(new Dictionary<string, object> { { "ls", new Dictionary<string, object> { { "valo.reminders", new JavaScriptSerializer().Serialize(l) } } } }));
            Relayout();
        }

        void Relayout() {
            if (th == null) return;
            float h;
            using (var bmp = new Bitmap(1, 1)) using (var g = Graphics.FromImage(bmp)) h = Lay(g, false);
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            int w = (int)P(Mode == "quick" ? 400 : 760), hh = (int)Math.Min(h, wa.Height - P(16));
            int x = Mode == "quick" ? wa.Right - w - (int)P(8) : wa.Left + (wa.Width - w) / 2;
            Bounds = new Rectangle(x, wa.Top + (int)P(8), w, hh);
            Invalidate();
        }
        protected override void OnPaint(PaintEventArgs e) {
            if (th == null) return;
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            Lay(g, true);
            using (var pen = new Pen(th.Border)) g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }
        CcHit Add(RectangleF r, Action click) { var h = new CcHit { R = r, Click = click }; hits.Add(h); return h; }
        bool Hv(RectangleF r) { return hover != null && hover.R == r; }
        void Fill(Graphics g, RectangleF r, float rad, Color c) { using (var p = BarForm.Round(r, rad)) using (var b = new SolidBrush(c)) g.FillPath(b, p); }
        void Txt(Graphics g, bool paint, string t, Font f, Color c, float x, float cy) { if (paint) BarForm.DrawText(g, t, f, c, x, cy); }
        void Gl(Graphics g, bool paint, int cp, float px, Color c, float cx, float cy) {
            if (!paint) return; string t = char.ConvertFromUtf32(cp); SizeF sz = BarForm.Measure(g, t, F(px, FontStyle.Regular, true));
            BarForm.DrawText(g, t, F(px, FontStyle.Regular, true), c, cx - sz.Width / 2, cy);
        }
        static string Fit(Graphics g, string t, Font f, float w) {
            if (string.IsNullOrEmpty(t)) return ""; if (BarForm.Measure(g, t, f).Width <= w) return t;
            int lo = 0, hi = t.Length; while (lo < hi) { int mid = (lo + hi + 1) / 2; if (BarForm.Measure(g, t.Substring(0, mid) + "…", f).Width <= w) lo = mid; else hi = mid - 1; }
            return t.Substring(0, lo) + "…";
        }
        // a slider row: [icon] ====o==== [chevron]
        float Slider(Graphics g, bool paint, float x, float y, float w, int glyph, bool off, float v, Action iconClick, Action<float> set, Action more, bool moreOpen) {
            float h = P(40);
            var ic = new RectangleF(x, y, P(40), h);
            if (paint) { if (Hv(ic)) Fill(g, ic, P(20), Card2()); Gl(g, true, glyph, 18, off ? th.Muted : th.Text, ic.Left + ic.Width / 2, ic.Top + h / 2); }
            if (iconClick != null) Add(ic, iconClick);
            float tx = x + P(48), tw = w - P(48) - (more != null ? P(44) : P(6));
            var tr = new RectangleF(tx, y + h / 2 - P(3), tw, P(6));
            if (paint) {
                Fill(g, tr, P(3), Card2());
                float k = Math.Max(0, Math.Min(1, v));
                if (k > 0) Fill(g, new RectangleF(tr.Left, tr.Top, Math.Max(P(6), tr.Width * k), tr.Height), P(3), off ? th.Muted : th.Accent);
                using (var b = new SolidBrush(th.Text)) g.FillEllipse(b, tr.Left + tr.Width * k - P(9), tr.Top + P(3) - P(9), P(18), P(18));
            }
            var hit = new CcHit { R = new RectangleF(tx - P(10), y, tw + P(20), h), Drag = f => set(Math.Max(0, Math.Min(1, (f - tx) / tw))) }; hits.Add(hit);
            if (more != null) {
                var mr = new RectangleF(x + w - P(38), y + P(2), P(36), P(36));
                if (paint) { Fill(g, mr, P(18), Hv(mr) || moreOpen ? Card2() : Color.Transparent); Gl(g, true, moreOpen ? 0xF0143 : 0xF0140, 18, th.Text, mr.Left + mr.Width / 2, mr.Top + mr.Height / 2); }
                Add(mr, more);
            }
            return h;
        }
        // a GNOME-style pill toggle; chevron part opens a sub list
        void Tile(Graphics g, bool paint, RectangleF r, int glyph, string title, string sub, bool on, Action click, Action more, bool moreOpen) {
            bool hv = Hv(r);
            if (paint) {
                Fill(g, r, P(r.Height / 2), on ? th.Accent : (hv ? Card2() : Card()));
                Color fg = on ? th.Ink : th.Text;
                Gl(g, true, glyph, 18, fg, r.Left + P(24), r.Top + r.Height / 2);
                float tw = r.Width - P(48) - (more != null ? P(36) : P(10));
                BarForm.DrawText(g, Fit(g, title, F(13, FontStyle.Bold), tw), F(13, FontStyle.Bold), fg, r.Left + P(44), r.Top + r.Height / 2 - (sub != null ? P(8) : 0));
                if (sub != null) BarForm.DrawText(g, Fit(g, sub, F(11), tw), F(11), on ? Color.FromArgb(200, fg) : th.Muted, r.Left + P(44), r.Top + r.Height / 2 + P(9));
                if (more != null) {
                    using (var pen = new Pen(Color.FromArgb(60, fg))) g.DrawLine(pen, r.Right - P(38), r.Top + P(12), r.Right - P(38), r.Bottom - P(12));
                    Gl(g, true, moreOpen ? 0xF0143 : 0xF0142, 18, fg, r.Right - P(20), r.Top + r.Height / 2);
                }
            }
            if (more != null) { Add(new RectangleF(r.Right - P(38), r.Top, P(38), r.Height), more); Add(new RectangleF(r.Left, r.Top, r.Width - P(38), r.Height), click); }
            else Add(r, click);
        }
        float ListRow(Graphics g, bool paint, float x, float y, float w, int glyph, string text, string right, bool on, Action click) {
            var r = new RectangleF(x, y, w, P(36));
            if (paint) {
                if (Hv(r)) Fill(g, r, P(8), Card2());
                Gl(g, true, glyph, 16, on ? th.Accent : th.Muted, r.Left + P(18), r.Top + r.Height / 2);
                float rw = right != null ? BarForm.Measure(g, right, F(11)).Width + P(12) : 0;
                BarForm.DrawText(g, Fit(g, text, F(13, on ? FontStyle.Bold : FontStyle.Regular), w - P(44) - rw), F(13, on ? FontStyle.Bold : FontStyle.Regular), th.Text, r.Left + P(36), r.Top + r.Height / 2);
                if (right != null) BarForm.DrawText(g, right, F(11), th.Muted, r.Right - rw, r.Top + r.Height / 2);
            }
            if (click != null) Add(r, click);
            return P(36);
        }

        float Lay(Graphics g, bool paint) {
            hits = new List<CcHit>();
            return Mode == "quick" ? LayQuick(g, paint) : LayDay(g, paint);
        }

        // ---------------------------------------------------------------- quick settings
        float LayQuick(Graphics g, bool paint) {
            float pad = P(14), x = pad, w = P(400) - pad * 2, y = pad;
            // top row: battery / power | settings, lock, power
            var ps = SystemInformation.PowerStatus; bool hasBat = ps.BatteryChargeStatus != BatteryChargeStatus.NoSystemBattery && ps.BatteryLifePercent <= 1.0f;
            string batT; int batG;
            if (hasBat) {
                int p = (int)Math.Round(ps.BatteryLifePercent * 100); bool chg = ps.PowerLineStatus == PowerLineStatus.Online;
                batG = chg ? 0xF0084 : p >= 95 ? 0xF0079 : 0xF007A + Math.Max(0, Math.Min(8, (int)Math.Round(p / 10.0) - 1));
                batT = p + " %" + (chg ? " · заряджається" : ps.BatteryLifeRemaining > 0 ? " · ~" + Hm(ps.BatteryLifeRemaining) : "");
            } else { batG = 0xF06A5; batT = "Живлення від мережі"; }
            var br = new RectangleF(x, y, w - P(140), P(36));
            if (paint) { if (Hv(br)) Fill(g, br, P(18), Card()); Gl(g, true, batG, 18, th.Text, br.Left + P(18), br.Top + br.Height / 2); BarForm.DrawText(g, Fit(g, batT, F(13), br.Width - P(44)), F(13), th.Text, br.Left + P(36), br.Top + br.Height / 2); }
            Add(br, () => { Close2(); Bridge.Open("ms-settings:powersleep"); });
            var btns = new[] { new object[] { 0xF0493, "Налаштування valo.os", (Action)(() => { Close2(); ValoSettings.Show(null); }) },
                               new object[] { 0xF033E, "Заблокувати", (Action)(() => { Close2(); LockWorkStation(); }) },
                               new object[] { 0xF0425, "Вимкнення…", (Action)(() => PowerMenu()) } };
            for (int i = 0; i < 3; i++) {
                var r = new RectangleF(x + w - P(40) * (3 - i) - P(4) * (2 - i), y - P(2), P(40), P(40));
                if (paint) { Fill(g, r, P(20), Hv(r) ? Card2() : Card()); Gl(g, true, (int)btns[i][0], 17, th.Text, r.Left + r.Width / 2, r.Top + r.Height / 2); }
                var hh = Add(r, (Action)btns[i][2]); hh.Tip = (string)btns[i][1];
            }
            y += P(50);
            // media
            if (Media.Has) {
                var mr = new RectangleF(x, y, w, P(76));
                if (paint) {
                    Fill(g, mr, P(16), Card());
                    var ar = new RectangleF(mr.Left + P(10), mr.Top + P(10), P(56), P(56));
                    if (art != null) { using (var p = BarForm.Round(ar, P(10))) { var st = g.Save(); g.SetClip(p); g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.DrawImage(art, ar); g.Restore(st); } }
                    else { Fill(g, ar, P(10), Card2()); Gl(g, true, 0xF075A, 24, th.Accent, ar.Left + ar.Width / 2, ar.Top + ar.Height / 2); }
                    float tw = mr.Width - P(80) - P(130);
                    BarForm.DrawText(g, Fit(g, Media.Title == "" ? "Без назви" : Media.Title, F(14, FontStyle.Bold), tw), F(14, FontStyle.Bold), th.Text, mr.Left + P(76), mr.Top + P(28));
                    BarForm.DrawText(g, Fit(g, Media.Artist, F(12), tw), F(12), th.Muted, mr.Left + P(76), mr.Top + P(49));
                }
                int[] mg = { 0xF04AE, Media.Playing ? 0xF03E4 : 0xF040A, 0xF04AD }; string[] ma = { "prev", "toggle", "next" };
                for (int i = 0; i < 3; i++) {
                    var r = new RectangleF(mr.Right - P(130) + i * P(42), mr.Top + mr.Height / 2 - P(19), P(38), P(38)); string a = ma[i];
                    if (paint) { if (i == 1) Fill(g, r, P(19), th.Accent); else if (Hv(r)) Fill(g, r, P(19), Card2()); Gl(g, true, mg[i], 18, i == 1 ? th.Ink : th.Text, r.Left + r.Width / 2, r.Top + r.Height / 2); }
                    Add(r, () => { Media.Do(a); var t = new System.Windows.Forms.Timer { Interval = 600 }; t.Tick += (q, z) => { t.Stop(); t.Dispose(); Invalidate(); }; t.Start(); });
                }
                y += P(86);
            }
            // sliders
            bool muted; int vol = Sound.Get(out muted);
            if (vol >= 0) {
                y += Slider(g, paint, x, y, w, muted || vol == 0 ? 0xF0581 : vol < 34 ? 0xF057F : vol < 67 ? 0xF0580 : 0xF057E, muted, vol / 100f,
                    () => { Sound.Mute(!muted); Invalidate(); }, f => { Sound.Set((int)Math.Round(f * 100)); if (muted) Sound.Mute(false); Invalidate(); },
                    () => { expand = expand == "mix" ? null : "mix"; if (expand == "mix") HelperPipe.Send("audio list"); Relayout(); }, expand == "mix");
                if (expand == "mix") y += MixList(g, paint, x, y, w);
            }
            if (mic != null && mic.ContainsKey("vol") && mic["vol"] != null) {
                bool mm = B(mic, "mute");
                y += Slider(g, paint, x, y, w, mm ? 0xF036D : 0xF036C, mm, (float)N(mic, "vol", 0) / 100f, () => { HelperPipe.Send("mic toggle"); mic["mute"] = !mm; Invalidate(); },
                    f => { int v = (int)Math.Round(f * 100); mic["vol"] = v; HelperPipe.Send("mic vol " + v); Invalidate(); },
                    () => { expand = expand == "mic" ? null : "mic"; HelperPipe.Send("mic list"); Relayout(); }, expand == "mic");
                if (expand == "mic") {
                    y += P(4);
                    foreach (var d in L(mic.ContainsKey("devices") ? mic["devices"] : null)) { string id = S(d, "id"); bool def = B(d, "def"); y += ListRow(g, paint, x, y, w, def ? 0xF0134 : 0xF0130, S(d, "name"), null, def, () => { if (!def) HelperPipe.Send("mic default " + id); }); }
                    y += ListRow(g, paint, x, y, w, 0xF0493, "Налаштування мікрофона Windows", null, false, () => { Close2(); Bridge.Open("ms-settings:sound"); }) + P(6);
                }
            }
            if (bright >= 0) {
                y += Slider(g, paint, x, y, w, 0xF00DF, false, bright / 100f, null, f => { bright = (int)Math.Round(f * 100); briPending = bright; briT.Stop(); briT.Start(); Invalidate(); }, null, false);
            }
            var warm = BarState.Get("prefs", "warm") as Dictionary<string, object>;
            string wmode = S(warm, "mode") ?? "off";
            if (wmode != "off") {
                float wv = (float)N(warm, "value", 40);
                y += Slider(g, paint, x, y, w, 0xF06E8, false, (wv - 10) / 90f, null, f => {
                    var nw = warm == null ? new Dictionary<string, object>() : new Dictionary<string, object>(warm); nw["value"] = (int)Math.Round(10 + f * 90); if (!nw.ContainsKey("mode")) nw["mode"] = "on";
                    D("prefs")["warm"] = nw; warmPending = nw; Invalidate();
                }, null, false);
            }
            y += P(10);
            // tiles
            float tw2 = (w - P(10)) / 2, th2 = P(56); int col = 0; float ty = y;
            Action<int, string, string, bool, Action, Action, bool> T = (gl, ti, su, on, click, more, open) => {
                var r = new RectangleF(x + col * (tw2 + P(10)), ty, tw2, th2);
                Tile(g, paint, r, gl, ti, su, on, click, more, open);
                if (++col == 2) { col = 0; ty += th2 + P(10); }
            };
            var wifi = Radio("WiFi"); var bt = Radio("Bluetooth");
            string ssid = S(cc as Dictionary<string, object>, "connected");
            T(0xF05A9, "Wi‑Fi", wifi == null ? (cc == null ? "…" : "немає") : !B(wifi, "on") ? "вимкнено" : string.IsNullOrEmpty(ssid) ? "не підключено" : ssid, wifi != null && B(wifi, "on"),
                () => ToggleRadio("WiFi"), () => { expand = expand == "nets" ? null : "nets"; if (expand == "nets") LoadCc(); Relayout(); }, expand == "nets");
            if (expand == "nets") {
                if (col == 1) { col = 0; ty += th2 + P(10); }
                float ny = ty;
                foreach (var n in L(cc is Dictionary<string, object> ? ((Dictionary<string, object>)cc)["wifi"] : null)) {
                    double sg = N(n, "signal", 0); bool con = B(n, "connected"), known = B(n, "known"); string nm = S(n, "ssid");
                    ny += ListRow(g, paint, x, ny, w, sg < 25 ? 0xF091F : sg < 50 ? 0xF0922 : sg < 75 ? 0xF0925 : 0xF0928, nm, con ? "підключено" : known ? "збережена" : null, con, () => {
                        if (con) return; if (!known) { Close2(); Bridge.Open("ms-availablenetworks:"); return; }
                        PackPs.Run(this, "valo-cc.ps1", "-Action connect -Ssid " + PackPs.Arg(nm), j => { ccAt = 0; });
                    });
                }
                ny += ListRow(g, paint, x, ny, w, 0xF0493, "Інші мережі Windows…", null, false, () => { Close2(); Bridge.Open("ms-availablenetworks:"); });
                ty = ny + P(10);
            }
            string btSub = bt == null ? (cc == null ? "…" : "немає") : B(bt, "on") ? "увімкнено" : "вимкнено";
            var btl = L(btb != null && btb.ContainsKey("list") ? btb["list"] : null).Select(d => S(d, "name") + " " + S(d, "pct") + "%").ToArray();
            if (bt != null && B(bt, "on") && btl.Length > 0) btSub = string.Join(" · ", btl);
            T(0xF00AF, "Bluetooth", btSub, bt != null && B(bt, "on"), () => ToggleRadio("Bluetooth"), () => { Close2(); Bridge.Open("ms-settings:bluetooth"); }, false);
            bool travel = BarState.Bool("travel");
            T(0xF001D, "В дорозі", travel ? "економія живлення" : "вимкнено", travel, () => { BarState.S["travel"] = !travel; Bridge.Send("travel", null); Invalidate(); }, null, false);
            var pomo = BarState.Get("pomo") as Dictionary<string, object>;
            string pomoSub = pomo == null ? "25 / 5 хв" : S(pomo, "phase") == "work" ? "до " + FromMs(N(pomo, "endAt", 0)).ToString("HH:mm") : "перерва";
            T(0xF0517, "Фокус", pomoSub, pomo != null, () => {
                if (pomo != null) { BarState.S["pomo"] = null; Bridge.Send("pomo", null); }
                else {
                    var np = new Dictionary<string, object> { { "phase", "work" }, { "endAt", Ms(DateTime.UtcNow.AddMinutes(25)) }, { "work", 25 }, { "brk", 5 } };
                    BarState.S["pomo"] = np; Bridge.Send("pomo", new JavaScriptSerializer().Serialize(np));
                }
                Invalidate();
            }, null, false);
            T(0xF06E8, "Теплий екран", wmode == "on" ? "увімкнено" : wmode == "schedule" ? "за розкладом" : "вимкнено", wmode != "off", () => {
                var nw = warm == null ? new Dictionary<string, object> { { "value", 40 } } : new Dictionary<string, object>(warm); nw["mode"] = wmode == "off" ? "on" : "off";
                SetPrefs("warm", nw); Relayout();
            }, null, false);
            bool gameAuto = !(BarState.Get("prefs", "gameAuto") is bool) || (bool)BarState.Get("prefs", "gameAuto");
            T(0xF0297, "Ігровий режим", gameAuto ? "авто" : "вимкнено", gameAuto, () => { SetPrefs("gameAuto", !gameAuto); Invalidate(); }, null, false);
            if (col == 1) ty += th2 + P(10);
            y = ty;
            // modes
            var modes = BarState.Get("modes") as Dictionary<string, object>;
            bool modesOn = !(BarState.Get("prefs", "modesOn") is bool) || (bool)BarState.Get("prefs", "modesOn");
            if (modes != null && modesOn) {
                string act = S(modes, "active");
                var list = new List<object[]> { new object[] { null, "Звичайний", 0xF0AE4 } };
                foreach (var m in L(modes["list"])) list.Add(new object[] { S(m, "id"), S(m, "name"), (int)N(m, "glyph", 0xF0AE4) });
                float mx = x, mw = (w - P(6) * (list.Count - 1)) / list.Count;
                foreach (var m in list) {
                    var r = new RectangleF(mx, y, mw, P(52)); string id = (string)m[0]; bool on = id == act || (id == null && string.IsNullOrEmpty(act));
                    if (paint) {
                        Fill(g, r, P(12), on ? Color.FromArgb(70, th.Accent) : Hv(r) ? Card2() : Card());
                        Gl(g, true, (int)m[2], 17, on ? th.Accent : th.Text, r.Left + r.Width / 2, r.Top + P(18));
                        string nm = Fit(g, (string)m[1], F(11), r.Width - P(6)); SizeF sz = BarForm.Measure(g, nm, F(11));
                        BarForm.DrawText(g, nm, F(11), on ? th.Text : th.Muted, r.Left + (r.Width - sz.Width) / 2, r.Top + P(38));
                    }
                    Add(r, () => { ((Dictionary<string, object>)BarState.Get("modes"))["active"] = id; Bridge.Send("mode", id); Invalidate(); });
                    mx += mw + P(6);
                }
                y += P(62);
            }
            // system monitor
            if (sysm != null) {
                var r = new RectangleF(x, y, w, P(44));
                if (paint) {
                    Fill(g, r, P(12), Hv(r) ? Card2() : Card());
                    string t = "Процесор " + N(sysm, "cpu", 0) + "% · пам'ять " + S(sysm, "ramUsed") + " / " + S(sysm, "ramTotal") + " ГБ" + (sysm.ContainsKey("temp") && sysm["temp"] != null ? " · " + S(sysm, "temp") + "°" : "");
                    BarForm.DrawText(g, Fit(g, t, F(12), w - P(120)), F(12), th.Text, r.Left + P(12), r.Top + r.Height / 2);
                    Spark(g, cpuH, new RectangleF(r.Right - P(104), r.Top + P(8), P(92), r.Height - P(16)));
                }
                Add(r, () => { Close2(); Bridge.Send("menuHealth", null); }).Tip = "Здоров'я ПК";
                y += P(52);
            }
            return y + P(4);
        }
        Dictionary<string, object> warmPending;
        static Dictionary<string, object> D(string k) { var d = BarState.Get(k) as Dictionary<string, object>; if (d == null) { d = new Dictionary<string, object>(); BarState.S[k] = d; } return d; }
        void SetPrefs(string k, object v) {
            D("prefs")[k] = v;
            Bridge.Send("set", new JavaScriptSerializer().Serialize(new Dictionary<string, object> { { "prefs", new Dictionary<string, object> { { k, v } } } }));
        }
        void Spark(Graphics g, List<float> h, RectangleF r) {
            if (h.Count < 2) return;
            var pts = h.Select((v, i) => new PointF(r.Left + i / 39f * r.Width, r.Bottom - v / 100f * r.Height)).ToList();
            using (var pen = new Pen(th.Accent, P(1.5f))) g.DrawLines(pen, pts.ToArray());
            pts.Add(new PointF(pts[pts.Count - 1].X, r.Bottom)); pts.Add(new PointF(r.Left, r.Bottom));
            using (var b = new SolidBrush(Color.FromArgb(40, th.Accent))) g.FillPolygon(b, pts.ToArray());
        }
        float MixList(Graphics g, bool paint, float x, float y, float w) {
            float y0 = y; y += P(4);
            if (audio == null) { Txt(g, paint, "Завантажую…", F(12), th.Muted, x + P(12), y + P(14)); return P(36); }
            Txt(g, paint, "ПРОГРАМИ", F(10, FontStyle.Bold), th.Muted, x + P(12), y + P(10)); y += P(22);
            var apps = L(audio["apps"]).ToList();
            if (apps.Count == 0) { Txt(g, paint, "Зараз нічого не відтворює звук", F(12), th.Muted, x + P(12), y + P(12)); y += P(26); }
            foreach (var a in apps) {
                string pid = S(a, "pid"); bool am = B(a, "mute"); var aa = a;
                if (paint) BarForm.DrawText(g, Fit(g, S(a, "name"), F(12), P(110)), F(12), th.Text, x + P(44), y + P(20));
                float sx = x + P(110);
                y += Slider(g, paint, sx, y, w - P(110), am ? 0xF0581 : 0xF057E, am, (float)N(a, "vol", 0) / 100f,
                    () => { HelperPipe.Send("audio mute " + pid + " " + (am ? 0 : 1)); aa["mute"] = !am; Invalidate(); },
                    f => { int v = (int)Math.Round(f * 100); aa["vol"] = v; HelperPipe.Send("audio vol " + pid + " " + v); Invalidate(); }, null, false);
            }
            Txt(g, paint, "ВИХІД ЗВУКУ", F(10, FontStyle.Bold), th.Muted, x + P(12), y + P(12)); y += P(24);
            foreach (var d in L(audio["devices"])) { string id = S(d, "id"); bool def = B(d, "def"); y += ListRow(g, paint, x, y, w, def ? 0xF0134 : 0xF0130, S(d, "name"), null, def, () => { if (!def) { HelperPipe.Send("audio default " + id); HelperPipe.Send("audio list"); } }); }
            y += ListRow(g, paint, x, y, w, 0xF0493, "Параметри звуку Windows", null, false, () => { Close2(); Bridge.Open("ms-settings:sound"); });
            return y - y0 + P(6);
        }
        void ToggleRadio(string kind) {
            var r = Radio(kind); if (r == null) return; bool on = B(r, "on"); r["on"] = !on; Invalidate();
            PackPs.Run(this, "valo-cc.ps1", "-Action radio -Kind " + kind + " -On " + (on ? 0 : 1), j => { ccAt = 0; });
        }
        void PowerMenu() {
            var l = new List<CtxItem> {
                new CtxItem { Header = true, Text = "Живлення" },
                new CtxItem { Glyph = 0xF04B2, Text = "Сон", Do = () => { Close2(); SetSuspendState(false, false, false); } },
                new CtxItem { Glyph = 0xF0709, Text = "Перезавантажити", Confirm = true, Do = () => Run("shutdown", "/r /t 0") },
                new CtxItem { Glyph = 0xF0425, Text = "Вимкнути", Danger = true, Confirm = true, Do = () => Run("shutdown", "/s /t 0") },
                CtxItem.Separator(),
                new CtxItem { Glyph = 0xF0343, Text = "Вийти з облікового запису", Confirm = true, Do = () => Run("shutdown", "/l") } };
            var at = PointToScreen(new Point(Width - (int)P(200), (int)P(52)));
            CtxMenu.ShowAt(at, l, false, () => { if (!CtxMenu.LastChosen && Visible) Activate(); });
        }
        static void Run(string exe, string args) { try { Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true }); } catch { } }
        static string Hm(int sec) { int h = sec / 3600, m = (sec % 3600) / 60; return h > 0 ? h + " год " + m + " хв" : m + " хв"; }
        static DateTime FromMs(double ms) { return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(ms).ToLocalTime(); }
        static long Ms(DateTime utc) { return (long)(utc - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds; }

        // ---------------------------------------------------------------- day
        float LayDay(Graphics g, bool paint) {
            float pad = P(16), lw = P(330), rx = pad + lw + P(16), rw = P(760) - rx - pad;
            var day = Day();
            // left: reminders + notes
            float y = pad;
            DateTime now = DateTime.Now;
            Txt(g, paint, now.ToString("dddd", UK), F(14), th.Accent, pad + P(2), y + P(10));
            Txt(g, paint, now.ToString("d MMMM yyyy", UK), F(22, FontStyle.Bold), th.Text, pad, y + P(38));
            y += P(66);
            Txt(g, paint, "Нагадування", F(13, FontStyle.Bold), th.Text, pad + P(2), y + P(10)); y += P(24);
            var rems = L(day != null && day.ContainsKey("reminders") ? day["reminders"] : null).ToList();
            if (rems.Count == 0) { Txt(g, paint, "Немає нагадувань", F(12), th.Muted, pad + P(2), y + P(12)); y += P(26); }
            foreach (var r in rems.Take(6)) {
                var at = FromMs(N(r, "at", 0)); object id = r["id"];
                var rr = new RectangleF(pad, y, lw, P(34));
                if (paint) {
                    Fill(g, rr, P(10), Card());
                    string when = (at.Date == DateTime.Today ? "" : at.ToString("d MMM ", UK)) + at.ToString("HH:mm");
                    BarForm.DrawText(g, when, F(12, FontStyle.Bold), th.Accent, rr.Left + P(10), rr.Top + rr.Height / 2);
                    float ww = BarForm.Measure(g, when, F(12, FontStyle.Bold)).Width;
                    BarForm.DrawText(g, Fit(g, S(r, "text"), F(12), lw - ww - P(56)), F(12), th.Text, rr.Left + P(18) + ww, rr.Top + rr.Height / 2);
                }
                var dr = new RectangleF(rr.Right - P(32), rr.Top + P(3), P(28), P(28));
                if (paint) { if (Hv(dr)) Fill(g, dr, P(14), Card2()); Gl(g, true, 0xF0156, 14, th.Muted, dr.Left + dr.Width / 2, dr.Top + dr.Height / 2); }
                Add(dr, () => DelRem(id)).Tip = "Видалити";
                y += P(38);
            }
            // add: text box + quick buttons
            var tr = new RectangleF(pad, y, lw, P(34));
            if (paint) { Fill(g, tr, P(10), Card()); if (remText.Text.Length == 0 && !remText.Focused) BarForm.DrawText(g, "Про що нагадати? (можна «18:30 текст»)", F(12), th.Muted, tr.Left + P(10), tr.Top + tr.Height / 2); }
            remText.Bounds = new Rectangle((int)(tr.Left + P(10)), (int)(tr.Top + P(8)), (int)(tr.Width - P(20)), (int)P(18));
            Add(tr, () => remText.Focus());
            y += P(40);
            float qx = pad;
            foreach (var q in new[] { new object[] { 5, "+5 хв" }, new object[] { 15, "+15 хв" }, new object[] { 30, "+30 хв" }, new object[] { 60, "+1 год" }, new object[] { 0, "Додати" } }) {
                SizeF sz = BarForm.Measure(g, (string)q[1], F(12)); var r = new RectangleF(qx, y, sz.Width + P(20), P(30)); int mn = (int)q[0];
                if (paint) { Fill(g, r, P(15), mn == 0 ? th.Accent : Hv(r) ? Card2() : Card()); BarForm.DrawText(g, (string)q[1], F(12), mn == 0 ? th.Ink : th.Text, r.Left + P(10), r.Top + r.Height / 2); }
                Add(r, () => AddRem(mn));
                qx += r.Width + P(6);
            }
            y += P(44);
            Txt(g, paint, "Нотатки", F(13, FontStyle.Bold), th.Text, pad + P(2), y + P(10)); y += P(24);
            var nr = new RectangleF(pad, y, lw, P(170));
            if (paint) { Fill(g, nr, P(12), Card()); if (notes.Text.Length == 0 && !notes.Focused) BarForm.DrawText(g, "Швидкі нотатки — зберігаються самі", F(12), th.Muted, nr.Left + P(12), nr.Top + P(18)); }
            notes.Bounds = new Rectangle((int)(nr.Left + P(10)), (int)(nr.Top + P(8)), (int)(nr.Width - P(20)), (int)(nr.Height - P(16)));
            Add(nr, () => notes.Focus());
            float leftBottom = y + nr.Height;

            // right: calendar
            float ry = pad;
            DateTime start = month.AddDays(-(((int)month.DayOfWeek + 6) % 7));
            int rowsN; if (start.AddDays(35) <= month.AddMonths(1).AddDays(-1)) rowsN = 6; else rowsN = 5;
            float chh = P(34);
            var cr = new RectangleF(rx, ry, rw, P(66) + rowsN * chh + P(8));
            if (paint) Fill(g, cr, P(14), Card());
            string mt = UK.DateTimeFormat.MonthNames[month.Month - 1] + " " + month.Year; mt = char.ToUpper(mt[0]) + mt.Substring(1);
            Txt(g, paint, mt, F(14, FontStyle.Bold), th.Text, cr.Left + P(14), cr.Top + P(22));
            var pv = new RectangleF(cr.Right - P(76), cr.Top + P(6), P(32), P(32)); var nx = new RectangleF(cr.Right - P(40), cr.Top + P(6), P(32), P(32));
            if (paint) { if (Hv(pv)) Fill(g, pv, P(16), Card2()); if (Hv(nx)) Fill(g, nx, P(16), Card2()); Gl(g, true, 0xF0141, 18, th.Text, pv.Left + P(16), pv.Top + P(16)); Gl(g, true, 0xF0142, 18, th.Text, nx.Left + P(16), nx.Top + P(16)); }
            Add(pv, () => { month = month.AddMonths(-1); Invalidate(); }); Add(nx, () => { month = month.AddMonths(1); Invalidate(); });
            var hd = new RectangleF(cr.Left + P(14), cr.Top + P(40), P(90), P(20));
            if (month.Year != DateTime.Today.Year || month.Month != DateTime.Today.Month) {
                var tdy = new RectangleF(cr.Right - P(150), cr.Top + P(9), P(68), P(26));
                if (paint) { Fill(g, tdy, P(13), Hv(tdy) ? Card2() : Theme.Mix(th.Solid, th.Text, 0.1f)); BarForm.DrawText(g, "Сьогодні", F(11), th.Text, tdy.Left + P(10), tdy.Top + tdy.Height / 2); }
                Add(tdy, () => { month = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1); Invalidate(); });
            }
            var evs = L(day != null && day.ContainsKey("ics") ? day["ics"] : null).ToList();
            var evDays = new HashSet<DateTime>(evs.Select(e => FromMs(N(e, "s", 0)).Date));
            float gx = cr.Left + P(10), gy = cr.Top + P(46), cw = (cr.Width - P(20)) / 7;
            string[] wd = { "пн", "вт", "ср", "чт", "пт", "сб", "нд" };
            for (int i = 0; i < 7; i++) if (paint) { SizeF sz = BarForm.Measure(g, wd[i], F(11)); BarForm.DrawText(g, wd[i], F(11), th.Muted, gx + i * cw + (cw - sz.Width) / 2, gy + P(8)); }
            gy += P(20);
            for (int i = 0; i < rowsN * 7; i++) {
                DateTime d = start.AddDays(i);
                var r = new RectangleF(gx + (i % 7) * cw, gy + (i / 7) * chh, cw, chh);
                if (!paint) continue;
                bool today = d == DateTime.Today, outm = d.Month != month.Month;
                string t = d.Day.ToString(); SizeF sz = BarForm.Measure(g, t, F(12, today ? FontStyle.Bold : FontStyle.Regular));
                if (today) using (var b = new SolidBrush(th.Accent)) g.FillEllipse(b, r.Left + r.Width / 2 - P(14), r.Top + r.Height / 2 - P(14), P(28), P(28));
                BarForm.DrawText(g, t, F(12, today ? FontStyle.Bold : FontStyle.Regular), today ? th.Ink : outm ? Color.FromArgb(110, th.Muted) : (i % 7 >= 5 ? th.Muted : th.Text), r.Left + (r.Width - sz.Width) / 2, r.Top + r.Height / 2);
                if (evDays.Contains(d)) using (var b = new SolidBrush(today ? th.Ink : th.Accent)) g.FillEllipse(b, r.Left + r.Width / 2 - P(2), r.Bottom - P(7), P(4), P(4));
            }
            ry += cr.Height + P(10);
            // events
            var up = evs.Where(e => N(e, "s", 0) >= Ms(DateTime.UtcNow.AddHours(-1))).Take(4).ToList();
            bool hasIcs = day != null && B(day, "hasIcs");
            if (up.Count > 0 || !hasIcs) {
                Txt(g, paint, "Найближче", F(13, FontStyle.Bold), th.Text, rx + P(2), ry + P(10)); ry += P(24);
                if (!hasIcs) {
                    var lr = new RectangleF(rx, ry, rw, P(34));
                    if (paint) { Fill(g, lr, P(10), Hv(lr) ? Card2() : Card()); BarForm.DrawText(g, "Додайте календар .ics у налаштуваннях →", F(12), th.Muted, lr.Left + P(12), lr.Top + lr.Height / 2); }
                    Add(lr, () => { Close2(); ValoSettings.Show("wx"); }); ry += P(40);
                }
                foreach (var e in up) {
                    var at = FromMs(N(e, "s", 0)); bool allDay = B(e, "allDay");
                    string when = (at.Date == DateTime.Today ? "сьогодні" : at.Date == DateTime.Today.AddDays(1) ? "завтра" : at.ToString("d MMM", UK)) + (allDay ? "" : " " + at.ToString("HH:mm"));
                    var er = new RectangleF(rx, ry, rw, P(32));
                    if (paint) {
                        Fill(g, er, P(10), Card());
                        Fill(g, new RectangleF(er.Left + P(8), er.Top + P(9), P(4), P(14)), P(2), th.Accent);
                        BarForm.DrawText(g, when, F(11, FontStyle.Bold), th.Accent, er.Left + P(20), er.Top + er.Height / 2);
                        float ww = BarForm.Measure(g, when, F(11, FontStyle.Bold)).Width;
                        BarForm.DrawText(g, Fit(g, S(e, "t") ?? "Подія", F(12), rw - ww - P(40)), F(12), th.Text, er.Left + P(28) + ww, er.Top + er.Height / 2);
                    }
                    ry += P(36);
                }
                ry += P(4);
            }
            // weather
            var wx = day != null ? day["wx"] as Dictionary<string, object> : null;
            if (wx != null) {
                var wr = new RectangleF(rx, ry, rw, P(132));
                if (paint) {
                    Fill(g, wr, P(14), Card());
                    string gl = S(wx, "glyph") ?? "";
                    BarForm.DrawText(g, gl, F(34, FontStyle.Regular, true), th.Accent, wr.Left + P(14), wr.Top + P(36));
                    BarForm.DrawText(g, S(wx, "temp") + "°", F(28, FontStyle.Bold), th.Text, wr.Left + P(64), wr.Top + P(34));
                    float tx = wr.Left + P(64) + BarForm.Measure(g, S(wx, "temp") + "°", F(28, FontStyle.Bold)).Width + P(10);
                    BarForm.DrawText(g, Fit(g, S(wx, "place") + " · " + S(wx, "text"), F(12, FontStyle.Bold), wr.Right - tx - P(10)), F(12, FontStyle.Bold), th.Text, tx, wr.Top + P(26));
                    BarForm.DrawText(g, Fit(g, "відчувається " + S(wx, "feels") + "° · вітер " + S(wx, "wind") + " км/год · " + S(wx, "hum") + "%", F(11), wr.Right - tx - P(10)), F(11), th.Muted, tx, wr.Top + P(44));
                    var days = L(wx["days"]).ToList(); float dw = (wr.Width - P(20)) / Math.Max(1, days.Count);
                    for (int i = 0; i < days.Count; i++) {
                        var d = days[i]; float cx = wr.Left + P(10) + i * dw + dw / 2;
                        Action<string, Font, Color, float> C = (t, f, c, yy) => { SizeF sz = BarForm.Measure(g, t, f); BarForm.DrawText(g, t, f, c, cx - sz.Width / 2, yy); };
                        C(S(d, "d"), F(11), th.Muted, wr.Top + P(74));
                        C(S(d, "glyph") ?? "", F(17, FontStyle.Regular, true), th.Text, wr.Top + P(96));
                        C(S(d, "max") + "° " + S(d, "min") + "°", F(11), th.Text, wr.Top + P(118));
                    }
                }
                ry += wr.Height + P(10);
            }
            // world clocks
            var clocks = L(day != null && day.ContainsKey("clocks") ? day["clocks"] : null).ToList();
            if (clocks.Count > 0) {
                float cw2 = (rw - P(8) * (clocks.Count - 1)) / clocks.Count;
                for (int i = 0; i < clocks.Count; i++) {
                    var c = clocks[i]; var r = new RectangleF(rx + i * (cw2 + P(8)), ry, cw2, P(62));
                    if (paint) {
                        Fill(g, r, P(12), Card());
                        BarForm.DrawText(g, S(c, "t"), F(16, FontStyle.Bold), th.Text, r.Left + P(10), r.Top + P(18));
                        BarForm.DrawText(g, Fit(g, S(c, "n"), F(11), r.Width - P(14)), F(11), th.Text, r.Left + P(10), r.Top + P(38));
                        BarForm.DrawText(g, S(c, "diff"), F(10), th.Muted, r.Left + P(10), r.Top + P(52));
                    }
                }
                ry += P(70);
            }
            return Math.Max(leftBottom + pad, ry + P(6));
        }

        // ---------------------------------------------------------------- input
        CcHit At(Point p) { for (int i = hits.Count - 1; i >= 0; i--) if (hits[i].R.Contains(p)) return hits[i]; return null; }
        readonly ToolTip tip = new ToolTip(); string tipShown;
        protected override void OnMouseMove(MouseEventArgs e) {
            if (dragging != null) { dragging.Drag(e.X); return; }
            var h = At(e.Location);
            if (h != hover) { hover = h; Cursor = h != null ? Cursors.Hand : Cursors.Default; Invalidate(); }
            string t = h != null ? h.Tip : null;
            if (t != tipShown) { tipShown = t; if (t == null) tip.Hide(this); else tip.Show(t, this, e.X + 12, e.Y + 18, 2500); }
        }
        protected override void OnMouseLeave(EventArgs e) { if (dragging == null) { hover = null; Invalidate(); } }
        protected override void OnMouseDown(MouseEventArgs e) {
            ActiveControl = null;
            var h = At(e.Location); if (h == null) return;
            if (e.Button != MouseButtons.Left) return;
            if (h.Drag != null) { dragging = h; Capture = true; h.Drag(e.X); return; }
            if (h.Click != null) h.Click();
            Invalidate();
        }
        protected override void OnMouseUp(MouseEventArgs e) {
            if (dragging == null) return;
            dragging = null; Capture = false;
            if (warmPending != null) { SetPrefs("warm", warmPending); warmPending = null; }
            if (Mode == "quick" && mic != null) HelperPipe.Send("mic list");
            Invalidate();
        }
        protected override void OnMouseWheel(MouseEventArgs e) {
            if (Mode == "day") { month = month.AddMonths(e.Delta > 0 ? -1 : 1); Invalidate(); return; }
            bool m; int v = Sound.Get(out m); if (v < 0) return;
            Sound.Set(v + (e.Delta > 0 ? 2 : -2)); Invalidate();
        }
    }

    static class ValoCc {
        public static readonly string Flag = Path.Combine(Paths.Data, "cc-cs");
        public static bool Enabled { get { return File.Exists(Flag); } }
        static CcForm form;
        public static void Init() {
            Bridge.Send("cccs", Enabled ? "1" : "0");
            if (!Enabled) return;
            form = new CcForm(); var h = form.Handle;
            HelperPipe.Message += m => {   // hot corner / shortcut from the helper
                object t; if (!m.TryGetValue("type", out t) || Convert.ToString(t) != "cc") return;
                try { form.BeginInvoke((Action)(() => form.Toggle("quick"))); } catch { }
            };
            HelperPipe.Start();
        }
        // "quick" (status chips) or "day" (clock); false = not enabled (caller falls back to Zebar's control.html)
        public static bool Toggle(string mode) { if (form == null) return false; form.Toggle(mode); return true; }
        public static string Command(string sub) {
            if (sub == "install" || sub == "remove") {
                bool was = Enabled;
                if (sub == "install") { Directory.CreateDirectory(Paths.Data); File.WriteAllText(Flag, "1"); } else { try { File.Delete(Flag); } catch { } }
                Bridge.Send("cccs", sub == "install" ? "1" : "0");
                if (was != Enabled && Bar.Running()) Bar.Restart();
                return "{\"ok\":true,\"cc\":\"" + (Enabled ? "valo.exe" : "zebar") + "\"}";
            }
            return "{\"ok\":true,\"enabled\":" + (Enabled ? "true" : "false") + "}";
        }
    }
}
