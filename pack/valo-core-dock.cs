// valo.exe — the dock (stage 3 of the move to C#), replaces Zebar's dock.html. Runs inside the bar process (valo.exe bar)
// once `valo.exe dock install` has switched it on.
// Windows, icons, recycle bin, virtual desktops and auto-hide come from the helper (valo-shell.ps1) through the pipe
// "valo-dock"; the helper also positions the window (app bar / overlap / fit width) exactly as it did for Zebar's dock.
// Theme, pins and settings come from bar-state.json (written for the hub widget); pin changes go back through bar-inbox.txt.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace Valo {
    // ---------------------------------------------------------------- pipe to the helper
    static class HelperPipe {
        static readonly object gate = new object();
        static StreamWriter w;
        public static event Action<Dictionary<string, object>> Message;
        public static event Action Connected;
        public static bool Up { get { return w != null; } }
        public static void Send(string line) {
            lock (gate) { try { if (w != null) { w.Write(line + "\n"); w.Flush(); } } catch { w = null; } }
        }
        static bool started;
        public static void Start() {
            if (started) return; started = true;   // shared by the dock and the menu
            new Thread(() => {
                var js = new JavaScriptSerializer { MaxJsonLength = 16 << 20 };
                while (true) {
                    try {
                        using (var p = new NamedPipeClientStream(".", "valo-dock", PipeDirection.InOut, PipeOptions.Asynchronous)) {
                            p.Connect(3000);
                            var r = new StreamReader(p, new UTF8Encoding(false));
                            lock (gate) w = new StreamWriter(p, new UTF8Encoding(false));
                            Send("dockhello");
                            if (Connected != null) Connected();
                            string line;
                            while ((line = r.ReadLine()) != null) {
                                if (!line.StartsWith("{")) continue;
                                Dictionary<string, object> m = null;
                                try { m = js.Deserialize<Dictionary<string, object>>(line); } catch { }
                                if (m != null && Message != null) Message(m);
                            }
                        }
                    } catch { }
                    lock (gate) w = null;
                    Thread.Sleep(1500);
                }
            }) { IsBackground = true }.Start();
        }
    }

    // ---------------------------------------------------------------- dock data
    class DockWin { public long H; public string T, Exe, A, D; public bool Min, Fg; }
    class DockApp { public string N, Id, T; public Image Ic; }
    class DockGroup { public string Key, Name, Exe; public DockApp App; public List<DockWin> Wins = new List<DockWin>(); public bool Pinned; }
    class DockHit { public string Kind; public RectangleF R; public DockGroup G; public int Desk; }

    class DockForm : Form {
        [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, ref Point pt, ref Size sz, IntPtr src, ref Point sp, int key, ref BLEND b, int f);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
        [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLEND { public byte Op, Flags, Alpha, Format; }

        Theme th = new Theme(); float s = 1f; FontFamily ff;
        // from the helper
        List<DockWin> wins = new List<DockWin>(); readonly Dictionary<string, Image> exeIcons = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
        long trashN = 0; int deskN = 1, deskCur = 0; bool shown = true;
        // from apps.json (the menu's app list)
        List<DockApp> apps = new List<DockApp>(); Dictionary<string, DockApp> byId = new Dictionary<string, DockApp>(StringComparer.OrdinalIgnoreCase),
            byExe = new Dictionary<string, DockApp>(StringComparer.OrdinalIgnoreCase), byBase = new Dictionary<string, DockApp>(StringComparer.OrdinalIgnoreCase);
        DateTime appsStamp;
        // from bar-state.json
        List<string> pins = new List<string>(); bool sticky, overlap, autoHide, showTrash = true, showDesks = true, game, filesDefault;
        string cSolid = "#1e1a1f", cText = "#f5e6ea", cAccent = "#f2a7bb", cMuted = "#9c8a93";
        DateTime pinsLocal; int stateSeen = -1;   // a pin change of ours wins over an older state file for a moment

        readonly List<string> runOrder = new List<string>();
        readonly List<DockHit> hits = new List<DockHit>();
        string hover; Point mouse; long trashArmed; float hideK = 0; RectangleF plate;
        readonly ToolTip tip = new ToolTip { InitialDelay = 400, ReshowDelay = 150, AutoPopDelay = 8000, ShowAlways = true };
        string tipShown = "", lastSig = "", lastMode = "";
        readonly System.Windows.Forms.Timer pvTimer = new System.Windows.Forms.Timer(), pvCool = new System.Windows.Forms.Timer(), anim = new System.Windows.Forms.Timer { Interval = 15 };
        bool pvWarm; DockGroup pvGroup;

        public DockForm() {
            Text = "valo dock"; FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; TopMost = true;
            foreach (string n in new[] { "JetBrainsMono Nerd Font", "JetBrainsMono NF", "JetBrainsMonoNL Nerd Font", "Consolas" }) { try { ff = new FontFamily(n); break; } catch { } }
            pvTimer.Tick += delegate { pvTimer.Stop(); PreviewNow(); };
            pvCool.Interval = 700; pvCool.Tick += delegate { pvCool.Stop(); pvWarm = false; };
            anim.Tick += delegate {
                float target = (shown && !game) ? 0f : 1f;
                hideK += (target - hideK) * 0.28f;
                if (Math.Abs(target - hideK) < 0.02f) { hideK = target; anim.Stop(); }
                Draw(true);
            };
        }
        protected override CreateParams CreateParams {
            get { var cp = base.CreateParams; cp.ExStyle |= 0x80000 | 0x80 | 0x08000000 | 0x8; return cp; }   // LAYERED | TOOLWINDOW | NOACTIVATE | TOPMOST
        }
        protected override bool ShowWithoutActivation { get { return true; } }

        protected override void OnLoad(EventArgs e) {
            base.OnLoad(e);
            using (Graphics g = CreateGraphics()) s = g.DpiX / 96f;
            Rectangle m = Screen.PrimaryScreen.Bounds;
            int h = (int)Math.Round(62 * s);
            W.SetWindowPos(Handle, new IntPtr(-1), m.Left, m.Bottom - h, m.Width, h, 0x10);
            LoadState(true); LoadApps();
            HelperPipe.Message += m2 => { if (IsHandleCreated) BeginInvoke((Action)(() => OnHelper(m2))); };
            HelperPipe.Connected += () => { if (IsHandleCreated) BeginInvoke((Action)(() => { lastMode = ""; SyncMode(); })); };
            HelperPipe.Start();
            var t = new System.Windows.Forms.Timer { Interval = 500 };
            t.Tick += delegate { if (LoadState(false)) { lastSig = ""; Draw(); } };
            t.Start();
            var t2 = new System.Windows.Forms.Timer { Interval = 2000 };
            t2.Tick += delegate {
                if (LoadApps()) { lastSig = ""; Draw(); }
                if (trashArmed != 0 && Environment.TickCount - trashArmed > 3000) { trashArmed = 0; lastSig = ""; Draw(); }
                if (W.IsIconic(Handle)) { W.ShowWindow(Handle, 4); lastSig = ""; Draw(); }   // "minimize all": the dock stays
            };
            t2.Start();
            Draw();
        }
        protected override void WndProc(ref Message msg) {
            if (msg.Msg == 0x112 && ((long)msg.WParam & 0xFFF0) == 0xF020) return;   // SC_MINIMIZE: never
            base.WndProc(ref msg);
            if (msg.Msg == 0x47) { lastSig = ""; if (IsHandleCreated) BeginInvoke((Action)(() => Draw())); }   // WM_WINDOWPOSCHANGED: the helper moved / resized us
            if (msg.Msg == 0x2E0) { using (Graphics g = CreateGraphics()) s = g.DpiX / 96f; lastSig = ""; }
        }

        // ---------- data
        bool LoadState(bool force) {
            if (!BarState.Changed(ref stateSeen) && !force) return false;
            th = Theme.FromState();
            sticky = BarState.Bool("theme", "dockSticky"); overlap = BarState.Bool("theme", "dockOverlap"); autoHide = BarState.Bool("theme", "dockHide");
            showTrash = !(BarState.Get("theme", "dockTrash") is bool) || BarState.Bool("theme", "dockTrash");
            showDesks = !(BarState.Get("prefs", "desks") is bool) || BarState.Bool("prefs", "desks");
            filesDefault = BarState.Bool("filesDefault");
            cSolid = BarState.Str("vars", "solid") ?? cSolid; cText = BarState.Str("vars", "text") ?? cText; cAccent = BarState.Str("vars", "accent") ?? cAccent; cMuted = BarState.Str("vars", "muted") ?? cMuted;
            if ((DateTime.Now - pinsLocal).TotalSeconds > 3) {
                var p = BarState.Get("pins") as ArrayList;
                pins = p == null ? new List<string>() : p.Cast<object>().Select(o => Convert.ToString(o)).ToList();
            }
            bool g = BarState.Bool("ev", "game", "on");
            if (g != game) { game = g; anim.Start(); }
            SyncMode();
            return true;
        }
        bool LoadApps() {
            string f = Path.Combine(Paths.Data, "apps.json");
            try {
                if (!File.Exists(f)) return false;
                DateTime t = File.GetLastWriteTimeUtc(f); if (t == appsStamp) return false; appsStamp = t;
                var list = new JavaScriptSerializer { MaxJsonLength = 64 << 20 }.Deserialize<ArrayList>(File.ReadAllText(f, Encoding.UTF8));
                var na = new List<DockApp>();
                foreach (object o in list) {
                    var d = o as Dictionary<string, object>; if (d == null) continue;
                    var a = new DockApp { N = S(d, "n"), Id = S(d, "id"), T = S(d, "t") };
                    string ic = S(d, "ic"); if (!string.IsNullOrEmpty(ic)) a.Ic = Png(ic);
                    if (a.Id != null) na.Add(a);
                }
                apps = na; byId.Clear(); byExe.Clear(); byBase.Clear();
                var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (var a in apps) {
                    byId[a.Id] = a;
                    if (!string.IsNullOrEmpty(a.T)) { byExe[a.T] = a; string b = Base(a.T); seen[b] = (seen.ContainsKey(b) ? seen[b] : 0) + 1; byBase[b] = a; }
                }
                foreach (var kv in seen) if (kv.Value > 1) byBase.Remove(kv.Key);
                return true;
            } catch (Exception e) { Log.Write("dock apps: " + e.Message); return false; }
        }
        static string S(Dictionary<string, object> d, string k) { object o; return d.TryGetValue(k, out o) && o != null ? Convert.ToString(o) : null; }
        static string Base(string p) { return (p ?? "").Split('\\').Last().ToLowerInvariant(); }
        static Image Png(string b64) { try { using (var ms = new MemoryStream(Convert.FromBase64String(b64))) return new Bitmap(Image.FromStream(ms)); } catch { return null; } }

        void OnHelper(Dictionary<string, object> m) {
            string type = S(m, "type");
            if (type == "windows") {
                var nw = new List<DockWin>();
                var l = m.ContainsKey("list") ? m["list"] as ArrayList : null;
                if (l != null) foreach (object o in l) {
                    var d = o as Dictionary<string, object>; if (d == null) continue;
                    long h; long.TryParse(S(d, "h"), out h);
                    nw.Add(new DockWin { H = h, T = S(d, "t") ?? "", Exe = S(d, "exe"), A = S(d, "a"), D = S(d, "d"), Min = d.ContainsKey("min") && d["min"] is bool && (bool)d["min"], Fg = d.ContainsKey("fg") && d["fg"] is bool && (bool)d["fg"] });
                }
                wins = nw; Draw();
            } else if (type == "icon") {
                string p = S(m, "path"), png = S(m, "png");
                if (p != null && png != null) { var im = Png(png); if (im != null) { exeIcons[p] = im; lastSig = ""; Draw(); } }
            } else if (type == "trash") { long n; long.TryParse(S(m, "n"), out n); trashN = n; Draw(); }
            else if (type == "desks") { int n, c; int.TryParse(S(m, "n"), out n); int.TryParse(S(m, "cur"), out c); deskN = Math.Max(1, n); deskCur = c; Draw(); }
            else if (type == "dockvis") { bool v = m.ContainsKey("show") && m["show"] is bool && (bool)m["show"]; if (v != shown) { shown = v; if (!v) HelperPipe.Send("preview hide"); anim.Start(); } }
        }

        DockApp AppFor(DockWin w) {
            DockApp a;
            if (!string.IsNullOrEmpty(w.A) && byId.TryGetValue(w.A, out a)) return a;
            string e = w.Exe ?? "";
            if (e.Length > 0 && byExe.TryGetValue(e, out a)) return a;
            if (e.Length > 0 && byBase.TryGetValue(Base(e), out a)) return a;
            return null;
        }
        void Groups(out List<DockGroup> pinned, out List<DockGroup> running) {
            var map = new Dictionary<string, DockGroup>(); var order = new List<string>();
            foreach (string id in pins) {
                DockApp a; if (!byId.TryGetValue(id, out a)) continue;
                string k = "app:" + a.Id; if (map.ContainsKey(k)) continue;
                map[k] = new DockGroup { Key = k, App = a, Name = a.N, Pinned = true }; order.Add(k);
            }
            foreach (var w in wins) {
                var a = AppFor(w);
                string k = a != null ? "app:" + a.Id : "exe:" + (w.Exe ?? "").ToLowerInvariant();
                if (!map.ContainsKey(k)) {
                    map[k] = new DockGroup { Key = k, App = a, Name = a != null ? a.N : (string.IsNullOrEmpty(w.D) ? w.T : w.D), Exe = w.Exe }; order.Add(k);
                    if (!runOrder.Contains(k)) runOrder.Add(k);
                }
                var g = map[k]; if (g.Exe == null) g.Exe = w.Exe; g.Wins.Add(w);
            }
            pinned = order.Select(k => map[k]).Where(g => g.Pinned).ToList();
            running = map.Values.Where(g => !g.Pinned).OrderBy(g => runOrder.IndexOf(g.Key)).ToList();
        }
        Image IconOf(DockGroup g) {
            if (g.App != null && g.App.Ic != null) return g.App.Ic;
            Image im; return g.Exe != null && exeIcons.TryGetValue(g.Exe, out im) ? im : null;
        }

        // ---------- the helper's dock mode: reserve space (app bar) or overlap windows (window shrunk to the dock itself)
        float contentW;
        void SyncMode() {
            int fit = overlap && !sticky && contentW > 0 ? (int)Math.Ceiling(contentW + P(24)) : 0;
            string m = "dock " + (overlap ? 1 : 0) + " " + fit + " " + (overlap && autoHide ? 1 : 0);
            if (!(overlap && autoHide) && !shown) { shown = true; anim.Start(); }
            if (m != lastMode && HelperPipe.Up) { lastMode = m; HelperPipe.Send(m); }
        }

        // ---------- drawing
        float P(float v) { return v * s; }
        const float ItemW = 42, Gap = 4;
        float DesksW() { return deskN * 8 + (deskN - 1) * 5 + 5 + 8 + 12 + 12; }   // dots (current one 18 wide) + "+" + side padding, in logical px

        void Draw(bool animOnly = false) {
            if (!IsHandleCreated) return;
            int W_ = Width, H_ = Height; if (W_ <= 0 || H_ <= 0) return;
            List<DockGroup> pinned, running; Groups(out pinned, out running);
            // the row: [desks | ] pinned [ | ] running [ | trash]
            var row = new List<object>();
            if (showDesks) { row.Add("desks"); row.Add("sep"); }
            row.AddRange(pinned.Cast<object>());
            if (pinned.Count > 0 && running.Count > 0) row.Add("sep");
            row.AddRange(running.Cast<object>());
            if (showTrash) { if (pinned.Count > 0 || running.Count > 0) row.Add("sep"); row.Add("trash"); }
            if (row.Count > 0 && row[row.Count - 1] as string == "sep") row.RemoveAt(row.Count - 1);
            float inner = 0;
            foreach (object o in row) inner += (o as string == "desks" ? P(DesksW() + 10) : o as string == "sep" ? P(9) : P(ItemW));
            inner += P(Gap) * Math.Max(0, row.Count - 1);
            float plateW = inner + P(14), plateH = P(52);
            if (Math.Abs(plateW - contentW) > 0.5f) { contentW = plateW; SyncMode(); }

            if (!animOnly) {
                string sig = string.Join("|", row.Select(o => { var g = o as DockGroup; return g == null ? (string)o : g.Key + (IconOf(g) != null ? "i" : "") + string.Join(",", g.Wins.Select(w => w.H + (w.Fg ? "f" : "") + w.T)); }))
                    + hover + trashN + trashArmed + deskN + "/" + deskCur + W_ + "x" + H_ + sticky + th.Accent + th.Bg + th.Radius + Left + Top;
                if (sig == lastSig) return; lastSig = sig;
            }

            using (var bmp = new Bitmap(W_, H_, System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
            using (var g = Graphics.FromImage(bmp)) {
                g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                hits.Clear();
                if (hideK < 0.98f) {
                    float dy = hideK * (plateH + P(14)); int alpha = (int)(255 * (1 - hideK));
                    plate = sticky ? new RectangleF(0, 0, W_, H_) : new RectangleF((W_ - plateW) / 2f, H_ - P(8) - plateH, plateW, plateH);
                    var st = g.Save(); g.TranslateTransform(0, dy);
                    if (sticky) {
                        using (var b = new SolidBrush(th.Bg)) g.FillRectangle(b, plate);
                        using (var pen = new Pen(th.Border, 1)) g.DrawLine(pen, 0, 0.5f, W_, 0.5f);
                    } else {
                        using (var path = BarForm.Round(plate, P(th.Radius + 4))) {
                            if (th.Shadow) for (int i = 4; i >= 1; i--) using (var sp = BarForm.Round(RectangleF.Inflate(plate, i * s, i * s), P(th.Radius + 4) + i * s)) using (var sb = new SolidBrush(Color.FromArgb(12, 0, 0, 0))) g.FillPath(sb, sp);
                            using (var b = new SolidBrush(th.Bg)) g.FillPath(b, path);
                            if (th.Glass) using (var lg = new LinearGradientBrush(plate, Color.FromArgb(40, 255, 255, 255), Color.FromArgb(10, 255, 255, 255), 60f)) g.FillPath(lg, path);
                            using (var pen = new Pen(th.Border, 1)) g.DrawPath(pen, path);
                        }
                    }
                    float x = sticky ? (W_ - inner) / 2f : plate.Left + P(7), cy = plate.Top + plate.Height / 2;
                    foreach (object o in row) {
                        string k = o as string;
                        if (k == "sep") { using (var b = new SolidBrush(th.Border)) g.FillRectangle(b, x + P(4), cy - P(13), Math.Max(1, s), P(26)); x += P(9) + P(Gap); continue; }
                        if (k == "desks") { DrawDesks(g, x, cy); x += P(DesksW() + 10) + P(Gap); continue; }
                        var r = new RectangleF(x, cy - P(ItemW) / 2, P(ItemW), P(ItemW));
                        if (k == "trash") DrawTrash(g, r); else DrawItem(g, (DockGroup)o, r);
                        x += P(ItemW) + P(Gap);
                    }
                    g.Restore(st);
                    if (alpha < 255) Fade(bmp, alpha);
                    if (dy > 0) foreach (var h in hits) h.R.Offset(0, dy);
                }
                Push(bmp);
            }
        }
        static void Fade(Bitmap bmp, int alpha) {
            var d = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), System.Drawing.Imaging.ImageLockMode.ReadWrite, bmp.PixelFormat);
            int n = d.Stride * d.Height; var buf = new byte[n]; Marshal.Copy(d.Scan0, buf, 0, n);
            for (int i = 0; i < n; i++) buf[i] = (byte)(buf[i] * alpha / 255);   // premultiplied: every channel scales
            Marshal.Copy(buf, 0, d.Scan0, n); bmp.UnlockBits(d);
        }
        void DrawItem(Graphics g, DockGroup grp, RectangleF r) {
            bool hv = hover == "app:" + grp.Key, run = grp.Wins.Count > 0, fg = grp.Wins.Any(w => w.Fg);
            if (hv || fg) using (var p = BarForm.Round(r, P(th.ChipRadius))) using (var b = new SolidBrush(hv ? th.Hi : Color.FromArgb((int)(th.Hi.A * 0.7f), th.Hi))) g.FillPath(b, p);
            float lift = hv ? P(2) : 0, isz = P(28);
            var ir = new RectangleF(r.Left + (r.Width - isz) / 2, r.Top + (r.Height - isz) / 2 - lift, isz, isz);
            Image im = IconOf(grp);
            if (im != null) g.DrawImage(im, ir);
            else {
                using (var p = BarForm.Round(ir, P(6))) using (var b = new SolidBrush(th.Hi)) g.FillPath(b, p);
                using (var f = new Font("Segoe UI", P(14), FontStyle.Bold, GraphicsUnit.Pixel)) {
                    string ch = string.IsNullOrEmpty(grp.Name) ? "?" : grp.Name.Substring(0, 1).ToUpperInvariant();
                    SizeF sz = BarForm.Measure(g, ch, f); BarForm.DrawText(g, ch, f, th.Accent, ir.Left + (ir.Width - sz.Width) / 2, ir.Top + ir.Height / 2);
                }
            }
            if (run) {
                float dw = P(fg ? 16 : 5);
                using (var p = BarForm.Round(new RectangleF(r.Left + (r.Width - dw) / 2, r.Bottom - P(4), dw, P(3)), P(1.5f))) using (var b = new SolidBrush(fg ? th.Accent : th.Muted)) g.FillPath(b, p);
            }
            if (grp.Wins.Count > 1) using (var f = new Font("Segoe UI", P(9), FontStyle.Bold, GraphicsUnit.Pixel)) {
                string n = grp.Wins.Count.ToString(); SizeF sz = BarForm.Measure(g, n, f);
                var br = new RectangleF(r.Right - P(2) - Math.Max(P(14), sz.Width + P(6)), r.Top + P(2), Math.Max(P(14), sz.Width + P(6)), P(14));
                using (var p = BarForm.Round(br, P(7))) using (var b = new SolidBrush(th.Accent)) g.FillPath(b, p);
                BarForm.DrawText(g, n, f, th.Ink, br.Left + (br.Width - sz.Width) / 2, br.Top + br.Height / 2);
            }
            hits.Add(new DockHit { Kind = "app", R = r, G = grp });
        }
        void DrawTrash(Graphics g, RectangleF r) {
            bool armed = trashArmed != 0 && Environment.TickCount - trashArmed < 3000, hv = hover == "trash";
            if (armed || hv) using (var p = BarForm.Round(r, P(th.ChipRadius))) using (var b = new SolidBrush(armed ? Color.FromArgb(90, th.Accent2) : th.Hi)) g.FillPath(b, p);
            using (var f = new Font(ff, P(24), FontStyle.Regular, GraphicsUnit.Pixel)) {
                string gl = char.ConvertFromUtf32(trashN > 0 ? 0xF0A79 : 0xF0A7A); SizeF sz = BarForm.Measure(g, gl, f);
                BarForm.DrawText(g, gl, f, armed ? th.Accent2 : th.Accent, r.Left + (r.Width - sz.Width) / 2, r.Top + r.Height / 2 - (hv ? P(2) : 0));
            }
            hits.Add(new DockHit { Kind = "trash", R = r });
        }
        void DrawDesks(Graphics g, float x, float cy) {
            x += P(6);
            for (int i = 0; i < deskN; i++) {
                float w = P(i == deskCur ? 18 : 8);
                var r = new RectangleF(x, cy - P(4), w, P(8));
                Color c = i == deskCur ? th.Accent : hover == "desk:" + i ? th.Muted : th.Hi;
                using (var p = BarForm.Round(r, P(4))) using (var b = new SolidBrush(c)) g.FillPath(b, p);
                hits.Add(new DockHit { Kind = "desk", R = RectangleF.Inflate(r, P(2), P(8)), Desk = i });
                x += w + P(5);
            }
            using (var f = new Font("Segoe UI", P(15), FontStyle.Bold, GraphicsUnit.Pixel)) {
                SizeF sz = BarForm.Measure(g, "+", f);
                var r = new RectangleF(x, cy - P(11), sz.Width + P(6), P(22));
                if (hover == "desknew") using (var p = BarForm.Round(r, P(4))) using (var b = new SolidBrush(th.Hi)) g.FillPath(b, p);
                BarForm.DrawText(g, "+", f, hover == "desknew" ? th.Accent : th.Muted, r.Left + P(3), cy);
                hits.Add(new DockHit { Kind = "desknew", R = r });
            }
        }
        void Push(Bitmap bmp) {
            IntPtr sdc = GetDC(IntPtr.Zero), mdc = CreateCompatibleDC(sdc), hb = bmp.GetHbitmap(Color.FromArgb(0)), old = SelectObject(mdc, hb);
            var sz = new Size(bmp.Width, bmp.Height); var src = new Point(0, 0); var dst = new Point(Left, Top);
            var bl = new BLEND { Op = 0, Flags = 0, Alpha = 255, Format = 1 };
            UpdateLayeredWindow(Handle, sdc, ref dst, ref sz, mdc, ref src, 0, ref bl, 2);
            SelectObject(mdc, old); DeleteObject(hb); DeleteDC(mdc); ReleaseDC(IntPtr.Zero, sdc);
        }

        // ---------- mouse
        DockHit HitAt(Point p) { return hits.FirstOrDefault(h => h.R.Contains(p)); }
        static string KeyOf(DockHit h) { return h == null ? null : h.Kind == "app" ? "app:" + h.G.Key : h.Kind == "desk" ? "desk:" + h.Desk : h.Kind; }
        protected override void OnMouseMove(MouseEventArgs e) {
            mouse = e.Location; var h = HitAt(e.Location); string k = KeyOf(h);
            if (k == hover) return;
            hover = k; Cursor = h != null ? Cursors.Hand : Cursors.Default; Draw();
            if (h != null && h.Kind == "app") PreviewShow(h.G); else PreviewLeave();
            ShowTip(h);
        }
        protected override void OnMouseLeave(EventArgs e) { hover = null; tip.Hide(this); tipShown = ""; PreviewLeave(); Draw(); }
        void ShowTip(DockHit h) {
            string t = null;
            if (h == null) { }
            else if (h.Kind == "app") {
                var g = h.G; string titles = string.Join("\n", g.Wins.Select(w => "• " + w.T));
                t = g.Name + (titles.Length > 0 ? "\n" + titles : "") + "\n\nПКМ — дії (закріпити, закрити…), коліщатко — нове вікно";
            } else if (h.Kind == "trash") t = trashArmed != 0 && Environment.TickCount - trashArmed < 3000 ? "ПКМ ще раз — очистити кошик назавжди" : (trashN > 0 ? "Кошик — об’єктів: " + trashN : "Кошик порожній") + "\n\nКлік — відкрити, ПКМ — дії";
            else if (h.Kind == "desk") t = "Робочий стіл " + (h.Desk + 1);
            else if (h.Kind == "desknew") t = "Новий робочий стіл";
            if (t == null || (h.Kind == "app" && h.G.Wins.Count > 0)) { tip.Hide(this); tipShown = ""; return; }   // running apps show the live preview instead
            if (t == tipShown) return; tipShown = t;
            int lines = t.Split('\n').Length;
            tip.Show(t, this, (int)h.R.Left, (int)(plate.Top - P(10) - lines * P(17)), 6000);
        }
        void PreviewShow(DockGroup g) {
            pvTimer.Stop(); pvCool.Stop();
            if (g.Wins.Count == 0) { HelperPipe.Send("preview off"); return; }
            pvGroup = g; pvTimer.Interval = pvWarm ? 60 : 450; pvTimer.Start();
        }
        void PreviewNow() {
            var h = hits.FirstOrDefault(x => x.Kind == "app" && hover == "app:" + x.G.Key); if (h == null || pvGroup == null) return;
            int cx = (int)(h.R.Left + h.R.Width / 2), top = (int)plate.Top;   // relative to the dock window (the helper adds its origin)
            HelperPipe.Send(string.Join(" ", new[] { "preview", cx.ToString(), top.ToString(), cSolid, cText, cAccent, cMuted, string.Join(",", h.G.Wins.Select(w => w.H.ToString())) }));
            pvWarm = true;
        }
        void PreviewLeave() { pvTimer.Stop(); HelperPipe.Send("preview off"); pvCool.Stop(); pvCool.Start(); }

        protected override void OnMouseClick(MouseEventArgs e) {
            var h = HitAt(e.Location); if (h == null) return;
            bool L = e.Button == MouseButtons.Left, R = e.Button == MouseButtons.Right, M = e.Button == MouseButtons.Middle;
            if (h.Kind == "desk" && L) HelperPipe.Send("desk " + h.Desk);
            else if (h.Kind == "desknew" && L) HelperPipe.Send("desknew");
            else if ((h.Kind == "desk" || h.Kind == "desknew") && R) Ctx(h, new List<CtxItem> { new CtxItem { Header = true, Text = "Робочі столи" }, new CtxItem { Glyph = 0xF0415, Text = "Новий робочий стіл", Do = () => HelperPipe.Send("desknew") } });
            else if (h.Kind == "trash") {
                if (L) Bridge.Open("shell:RecycleBinFolder");
                else if (R) Ctx(h, new List<CtxItem> {
                    new CtxItem { Header = true, Text = trashN > 0 ? "Кошик — об’єктів: " + trashN : "Кошик порожній" },
                    new CtxItem { Glyph = 0xF024B, Text = "Відкрити кошик", Do = () => Bridge.Open("shell:RecycleBinFolder") },
                    trashN > 0 ? new CtxItem { Glyph = 0xF01B4, Text = "Очистити кошик", Danger = true, Confirm = true, Sub = "назавжди, без відновлення", Do = () => HelperPipe.Send("emptytrash") } : null });
            } else if (h.Kind == "app") {
                var g = h.G;
                if (L) Open(g);
                else if (M) Launch(g);
                else if (R) Ctx(h, AppMenu(g));
            }
        }
        // ---------- right click: a small window with the app's windows and actions (pin / unpin, new window, close...)
        void Ctx(DockHit h, List<CtxItem> items) {
            pvTimer.Stop(); HelperPipe.Send("preview hide"); tip.Hide(this); tipShown = "";
            var pt = PointToScreen(new Point((int)h.R.Left, (int)(plate.Top - P(6))));
            CtxMenu.ShowAt(pt, items, true, () => { hover = null; lastSig = ""; if (IsHandleCreated) BeginInvoke((Action)(() => Draw())); });
        }
        List<CtxItem> AppMenu(DockGroup g) {
            var l = new List<CtxItem> { new CtxItem { Header = true, Text = g.Name } };
            if (g.Wins.Count > 1) foreach (var w in g.Wins) { long hw = w.H; l.Add(new CtxItem { Glyph = 0xF05AF, Text = string.IsNullOrEmpty(w.T) ? g.Name : w.T, Checked = w.Fg, Do = () => HelperPipe.Send("activate " + hw) }); }
            if (g.Wins.Count > 1) l.Add(CtxItem.Separator());
            l.Add(new CtxItem { Glyph = 0xF0415, Text = g.Wins.Count > 0 ? "Нове вікно" : "Запустити", Do = () => Launch(g) });
            if (g.App != null) l.Add(new CtxItem { Glyph = g.Pinned ? 0xF0404 : 0xF0403, Text = g.Pinned ? "Відкріпити від панелі" : "Закріпити на панелі", Do = () => TogglePin(g) });
            string path = !string.IsNullOrEmpty(g.Exe) ? g.Exe : g.App != null ? g.App.T : null;
            if (!string.IsNullOrEmpty(path) && File.Exists(path)) l.Add(new CtxItem { Glyph = 0xF024B, Text = "Розташування файлу", Do = () => { try { Process.Start("explorer.exe", "/select,\"" + path + "\""); } catch { } } });
            if (g.Wins.Count > 0) {
                l.Add(CtxItem.Separator());
                l.Add(new CtxItem { Glyph = 0xF0156, Danger = true, Text = g.Wins.Count > 1 ? "Закрити всі вікна (" + g.Wins.Count + ")" : "Закрити вікно", Do = () => { foreach (var w in g.Wins) HelperPipe.Send("close " + w.H); } });
            }
            return l;
        }
        void Open(DockGroup g) {
            pvTimer.Stop(); HelperPipe.Send("preview hide"); pvWarm = false;
            if (g.Wins.Count == 0) { Launch(g); return; }
            int fi = g.Wins.FindIndex(w => w.Fg);
            if (fi < 0) HelperPipe.Send("activate " + g.Wins[0].H);
            else if (g.Wins.Count == 1) HelperPipe.Send("min " + g.Wins[0].H);
            else HelperPipe.Send("activate " + g.Wins[(fi + 1) % g.Wins.Count].H);
        }
        void Launch(DockGroup g) {
            try {
                if (g.App != null) {
                    string files = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\files-stable.exe");
                    if (g.App.Id == "Microsoft.Windows.Explorer" && filesDefault && File.Exists(files)) Process.Start(files);
                    else Process.Start("explorer.exe", "shell:AppsFolder\\" + g.App.Id);
                } else if (!string.IsNullOrEmpty(g.Exe)) Process.Start("explorer.exe", "\"" + g.Exe + "\"");
            } catch (Exception e) { Log.Write("dock launch: " + e.Message); }
        }
        void TogglePin(DockGroup g) {
            if (g.App == null) return;
            var p = new List<string>(pins);
            if (p.Any(x => string.Equals(x, g.App.Id, StringComparison.OrdinalIgnoreCase))) p.RemoveAll(x => string.Equals(x, g.App.Id, StringComparison.OrdinalIgnoreCase)); else p.Add(g.App.Id);
            pins = p; pinsLocal = DateTime.Now;
            Bridge.Send("pins", new JavaScriptSerializer().Serialize(p));
            lastSig = ""; Draw();
        }
    }

    // ---------------------------------------------------------------- switch: Zebar's dock.html <-> this dock (+ the hub widget)
    static class Dock {
        public static readonly string Flag = Path.Combine(Paths.Data, "dock-cs");
        static readonly string PresetFile = Path.Combine(Paths.Data, "dock-zebar-preset.txt");
        public static bool Enabled { get { return File.Exists(Flag); } }
        public static string Command(string sub) {
            var js = new JavaScriptSerializer();
            Dictionary<string, object> s = null; ArrayList list = null;
            try { s = js.Deserialize<Dictionary<string, object>>(File.ReadAllText(Paths.ZebarSettings)); list = s["startupConfigs"] as ArrayList; } catch { }
            Func<string, List<Dictionary<string, object>>> find = name => list == null ? new List<Dictionary<string, object>>() :
                list.Cast<object>().OfType<Dictionary<string, object>>().Where(c => Convert.ToString(c["pack"]) == "quill" && Convert.ToString(c["widget"]) == name).ToList();
            bool changed = false;
            if (sub == "install") {
                Directory.CreateDirectory(Paths.Data);
                foreach (var c in find("dock")) { File.WriteAllText(PresetFile, Convert.ToString(c["preset"])); list.Remove(c); changed = true; }
                if (list != null && find("hub").Count == 0) { list.Add(new Dictionary<string, object> { { "pack", "quill" }, { "widget", "hub" }, { "preset", "default" } }); changed = true; }
                if (changed) File.WriteAllText(Paths.ZebarSettings, js.Serialize(s), new UTF8Encoding(false));
                bool was = Enabled; File.WriteAllText(Flag, "1");
                if (!was) Bar.Restart();
                return "{\"ok\":true,\"dock\":\"valo.exe\",\"zebarChanged\":" + (changed ? "true" : "false") + "}";
            }
            if (sub == "remove") {
                foreach (var c in find("hub")) { list.Remove(c); changed = true; }
                if (list != null && find("dock").Count == 0) {
                    string pre = "host"; try { pre = File.ReadAllText(PresetFile).Trim(); } catch { }
                    list.Add(new Dictionary<string, object> { { "pack", "quill" }, { "widget", "dock" }, { "preset", pre == "" ? "host" : pre } }); changed = true;
                }
                if (changed) File.WriteAllText(Paths.ZebarSettings, js.Serialize(s), new UTF8Encoding(false));
                bool was = Enabled; try { File.Delete(Flag); } catch { }
                if (was) Bar.Restart();
                return "{\"ok\":true,\"dock\":\"zebar\",\"zebarChanged\":" + (changed ? "true" : "false") + "}";
            }
            return "{\"ok\":true,\"enabled\":" + (Enabled ? "true" : "false") + ",\"hub\":" + (find("hub").Count > 0 ? "true" : "false") + "}";
        }
    }
}
