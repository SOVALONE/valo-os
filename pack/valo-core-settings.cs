// valo.exe — valo.os settings in C# (1.28.0), laid out like GNOME Settings: a sidebar of pages, rounded groups of rows
// with switches, segmented buttons and drop-downs. Values live where they always did (hub.html localStorage:
// valo.theme / valo.prefs / valo.features / ...): reads come from bar-state.json, writes go to hub as barcmd "set".
// Rare things (custom theme editor, backups, GitHub sync, kiosk, Files) open the old settings page ("Розширені").
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace Valo {
    class SRow {
        public string Kind, Title, Sub;
        public Func<bool> Get; public Action<bool> Set;                         // sw
        public string[][] Opts; public Func<string> Cur; public Action<string> Pick;   // seg / choice: {value, label}
        public Action Do; public string Btn;                                    // btn / link
        public RectangleF R; public List<RectangleF> Parts = new List<RectangleF>(); public TextBox Box;
        public float Val = -1;   // meter: 0..1
        public bool Wide;   // seg under the title (too many / long options)
    }

    partial class SettingsForm : Form {
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int s);
        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int m, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

        static readonly string[][] PAGES = {
            new[] { "look", "Вигляд", "\U000F03D8" }, new[] { "dock", "Панель і док", "\U000F10A9" }, new[] { "multi", "Багатозадачність", "\U000F056E" },
            new[] { "tools", "Інструменти", "\U000F05B7" }, new[] { "screen", "Екран", "\U000F0379" }, new[] { "sound", "Звук", "\U000F057E" },
            new[] { "wx", "Погода й календар", "\U000F0595" }, new[] { "apps", "Програми", "\U000F003B" }, new[] { "system", "Система", "\U000F0493" }, new[] { "health", "Здоров'я ПК", "\U000F02D1" }, new[] { "adv", "Розширені", "\U000F08BB" },
            new[] { "about", "Про valo.os", "\U000F02FC" } };
        string page = "look"; List<SRow> rows = new List<SRow>();
        Theme th; float s = 1f; FontFamily ff; int seen = -1;
        float scroll, maxScroll; int hoverPage = -1; SRow hoverRow; int hoverPart = -1; RectangleF closeR; List<RectangleF> pageR = new List<RectangleF>();
        readonly Dictionary<string, Font> fonts = new Dictionary<string, Font>();
        readonly System.Windows.Forms.Timer poll = new System.Windows.Forms.Timer { Interval = 700 };
        string updMsg; bool updBusy, updAvail; string updLatest; bool appsBusy;
        object health; bool healthBusy; DateTime tempArm; string tempMsg, updWinMsg; List<string> updWin;

        public SettingsForm() {
            Text = "Налаштування valo.os"; FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.Manual; ShowInTaskbar = true;
            DoubleBuffered = true; KeyPreview = true; AutoScaleMode = AutoScaleMode.None;
            try { Icon = Icon.ExtractAssociatedIcon(Paths.Exe); } catch { }
            foreach (string n in new[] { "JetBrainsMono Nerd Font", "JetBrainsMono NF", "Symbols Nerd Font" }) { try { ff = new FontFamily(n); break; } catch { } }
            if (ff == null) ff = FontFamily.GenericSansSerif;
            poll.Tick += (a, b) => { if (BarState.Changed(ref seen)) { th = Theme.FromState(); BackColor = th.Solid; Build(); } };
        }
        protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.Style |= 0x00020000 | 0x00040000; return cp; } }   // minimize box + sizing frame (snap, Win+arrows)
        protected override void WndProc(ref Message m) {
            if (m.Msg == 0x0083 && m.WParam != IntPtr.Zero) { m.Result = IntPtr.Zero; return; }   // WM_NCCALCSIZE: no frame drawn, all client
            if (m.Msg == 0x0084) {   // WM_NCHITTEST: resize edges + drag by the header
                base.WndProc(ref m);
                var p = PointToClient(new Point((short)(m.LParam.ToInt32() & 0xFFFF), (short)((m.LParam.ToInt32() >> 16) & 0xFFFF)));
                int e = (int)P(6); bool l = p.X < e, r = p.X > Width - e, t = p.Y < e, b = p.Y > Height - e;
                if (t && l) m.Result = (IntPtr)13; else if (t && r) m.Result = (IntPtr)14; else if (b && l) m.Result = (IntPtr)16; else if (b && r) m.Result = (IntPtr)17;
                else if (l) m.Result = (IntPtr)10; else if (r) m.Result = (IntPtr)11; else if (t) m.Result = (IntPtr)12; else if (b) m.Result = (IntPtr)15;
                else m.Result = (IntPtr)1;
                return;
            }
            base.WndProc(ref m);
        }
        float P(float v) { return v * s; }
        Font F(float px, FontStyle st = FontStyle.Regular, bool glyph = false) {
            string k = (glyph ? "g" : "u") + px + st; Font f;
            if (!fonts.TryGetValue(k, out f)) { f = glyph ? new Font(ff, P(px), st, GraphicsUnit.Pixel) : new Font("Segoe UI", P(px), st, GraphicsUnit.Pixel); fonts[k] = f; }
            return f;
        }

        public void Open(string pg) {
            if (!string.IsNullOrEmpty(pg) && PAGES.Any(x => x[0] == pg)) { page = pg; scroll = 0; }
            if (page == "health" && !healthBusy) health = null;   // fresh numbers every time the page is opened
            BarState.Load(); th = Theme.FromState(); BackColor = th.Solid; seen = BarState.Version;
            if (!Visible) {
                using (Graphics g = CreateGraphics()) s = g.DpiX / 96f;
                Rectangle wa = Screen.FromPoint(Cursor.Position).WorkingArea;
                int w = (int)Math.Min(P(1000), wa.Width - 40), h = (int)Math.Min(P(700), wa.Height - 40);
                Bounds = new Rectangle(wa.Left + (wa.Width - w) / 2, wa.Top + (wa.Height - h) / 2, w, h);
                MinimumSize = new Size((int)P(720), (int)P(480));
                int round = 2; try { DwmSetWindowAttribute(Handle, 33, ref round, 4); } catch { }
                int dark = 1; try { DwmSetWindowAttribute(Handle, 20, ref dark, 4); } catch { }
                Show();
            }
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            keybd_event(0x12, 0, 0, UIntPtr.Zero); keybd_event(0x12, 0, 2, UIntPtr.Zero); SetForegroundWindow(Handle); Activate();
            poll.Start(); Build();
        }
        // dev: render a page to a PNG without showing the window (works while the PC is locked)
        public void Snap(string pg, string file) {
            page = pg; scroll = 0; BarState.Load(); th = Theme.FromState(); BackColor = th.Solid; s = 1f;
            if (pg == "health") {
                var si = new ProcessStartInfo("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -File \"" + Path.Combine(Paths.Pack, "valo-health.ps1") + "\" -Summary") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = new UTF8Encoding(false) };
                using (var pr = Process.Start(si)) { string o = pr.StandardOutput.ReadToEnd(); pr.WaitForExit(); try { health = new JavaScriptSerializer().DeserializeObject(o.Trim()); } catch { } }
            }
            Size = new Size(1000, 700); CreateControl(); var h = Handle; Build();
            using (var bmp = new Bitmap(Width, Height)) { DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height)); bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png); }
        }
        protected override void OnFormClosing(FormClosingEventArgs e) {
            if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); poll.Stop(); }
            base.OnFormClosing(e);
        }
        protected override void OnResize(EventArgs e) { base.OnResize(e); if (Visible) Layout2(); Invalidate(); }

        // ---------------------------------------------------------------- state
        static Dictionary<string, object> D(string k) {
            var d = BarState.Get(k) as Dictionary<string, object>;
            if (d == null) { d = new Dictionary<string, object>(); BarState.S[k] = d; }
            return d;
        }
        static object V(string sect, string k) { object o; return D(sect).TryGetValue(k, out o) ? o : null; }
        static bool Bv(string sect, string k, bool def) { object o = V(sect, k); return o is bool ? (bool)o : def; }
        static string Sv(string sect, string k, string def) { object o = V(sect, k); return o == null ? def : Convert.ToString(o, CultureInfo.InvariantCulture); }
        static double Nv(string sect, string k, double def) { object o = V(sect, k); try { return o == null ? def : Convert.ToDouble(o, CultureInfo.InvariantCulture); } catch { return def; } }
        static Dictionary<string, object> Sub(string sect, string k) { var d = V(sect, k) as Dictionary<string, object>; return d == null ? new Dictionary<string, object>() : new Dictionary<string, object>(d); }
        void Send(string sect, Dictionary<string, object> patch) {
            var d = D(sect); foreach (var kv in patch) d[kv.Key] = kv.Value;
            Bridge.Send("set", new JavaScriptSerializer().Serialize(new Dictionary<string, object> { { sect, patch } }));
            Build();
        }
        void SetTheme(string k, object v) { Send("theme", new Dictionary<string, object> { { k, v } }); }
        void SetPref(string k, object v) { Send("prefs", new Dictionary<string, object> { { k, v } }); }
        void SetTop(string k, object v) {   // top-level keys: taskbarHide, sounds, lang
            BarState.S[k] = v;
            Bridge.Send("set", new JavaScriptSerializer().Serialize(new Dictionary<string, object> { { k, v } })); Build();
        }
        void SetLs(string key, string v, string stateKey) {
            if (stateKey != null) BarState.S[stateKey] = v;
            Bridge.Send("set", new JavaScriptSerializer().Serialize(new Dictionary<string, object> { { "ls", new Dictionary<string, object> { { key, v } } } })); Build();
        }
        static bool TopB(string k, bool def) { object o; return BarState.S.TryGetValue(k, out o) && o is bool ? (bool)o : def; }
        static string TopS(string k, string def) { object o; return BarState.S.TryGetValue(k, out o) && o != null ? Convert.ToString(o) : def; }

        // ---------------------------------------------------------------- rows
        static SRow Head(string t) { return new SRow { Kind = "head", Title = t }; }
        static SRow Note(string t) { return new SRow { Kind = "note", Title = t }; }
        static SRow Sw(string t, string sub, Func<bool> get, Action<bool> set) { return new SRow { Kind = "sw", Title = t, Sub = sub, Get = get, Set = set }; }
        static SRow Seg(string t, string sub, string[][] o, Func<string> cur, Action<string> pick) { return new SRow { Kind = "seg", Title = t, Sub = sub, Opts = o, Cur = cur, Pick = pick }; }
        static SRow Choice(string t, string sub, string[][] o, Func<string> cur, Action<string> pick) { return new SRow { Kind = "choice", Title = t, Sub = sub, Opts = o, Cur = cur, Pick = pick }; }
        static SRow Link(string t, string sub, Action a) { return new SRow { Kind = "link", Title = t, Sub = sub, Do = a }; }
        static SRow Button(string t, string sub, string btn, Action a) { return new SRow { Kind = "btn", Title = t, Sub = sub, Btn = btn, Do = a }; }
        static string[][] O(params string[] vl) { var l = new List<string[]>(); for (int i = 0; i + 1 < vl.Length; i += 2) l.Add(new[] { vl[i], vl[i + 1] }); return l.ToArray(); }

        void Build() {
            foreach (var r in rows) if (r.Box != null) { Controls.Remove(r.Box); r.Box.Dispose(); }
            rows = new List<SRow>();
            var L = rows;
            switch (page) {
                case "look": {
                    L.Add(Head("Тема")); L.Add(new SRow { Kind = "themes" });
                    L.Add(Link("Своя тема: кольори, з шпалер чи картинки", "редактор у розширених налаштуваннях", () => Advanced()));
                    L.Add(Head("Тема за часом доби"));
                    var au = Sub("theme", "auto");
                    L.Add(Sw("Змінювати тему вдень і ввечері", "за сонцем або за часом; налаштовується в розширених", () => au.ContainsKey("on") && au["on"] is bool && (bool)au["on"], v => { au["on"] = v; SetTheme("auto", au); }));
                    L.Add(Head("Живі шпалери"));
                    L.Add(Sw("Змінювати шпалери разом з темою", "потрібен Lively Wallpaper; шпалери реагують на музику", () => Bv("theme", "wallSync", true), v => SetTheme("wallSync", v)));
                    L.Add(Sw("Екран блокування під тему", null, () => Bv("theme", "lockSync", false), v => SetTheme("lockSync", v)));
                    L.Add(Head("Мова інтерфейсу"));
                    L.Add(Seg("Мова", "меню, панель, налаштування", O("uk", "Українська", "en", "English", "ro", "Română"), () => TopS("lang", "uk"), v => SetTop("lang", v)));
                    break;
                }
                case "dock": {
                    L.Add(Head("Верхня панель"));
                    L.Add(Seg("Стиль", Bv("theme", "sticky", false) ? "пристає до країв екрана, кути без заокруглення" : "з відступами від країв і заокругленими кутами", O("0", "Плаваюча", "1", "Липка"), () => Bv("theme", "sticky", false) ? "1" : "0", v => SetTheme("sticky", v == "1")));
                    if (Bv("theme", "sticky", false)) L.Add(Seg("Розмір", null, O("100", "100%", "75", "75%", "50", "50%"), () => ((int)Nv("theme", "size", 100)).ToString(), v => SetTheme("size", int.Parse(v))));
                    L.Add(Head("Док"));
                    L.Add(Seg("Стиль доку", null, O("0", "Плаваючий", "1", "Липкий"), () => Bv("theme", "dockSticky", false) ? "1" : "0", v => SetTheme("dockSticky", v == "1")));
                    string ov = !Bv("theme", "dockOverlap", false) ? "0" : Bv("theme", "dockHide", false) ? "2" : "1";
                    L.Add(new SRow { Kind = "seg", Wide = true, Title = "Вікна й док", Sub = ov == "2" ? "док ховається, поки курсор не біля нижнього краю" : ov == "1" ? "док поверх вікон, розгорнуті програми займають увесь екран" : "розгорнуті вікна зупиняються над доком",
                        Opts = O("0", "Не перекривати", "1", "Перекривати", "2", "Перекривати й ховати"), Cur = () => ov,
                        Pick = v => Send("theme", new Dictionary<string, object> { { "dockOverlap", v != "0" }, { "dockHide", v == "2" } }) });
                    L.Add(Sw("Кошик у доці", "ПКМ на кошику — очистити", () => Bv("theme", "dockTrash", true), v => SetTheme("dockTrash", v)));
                    L.Add(Sw("Робочі столи в доці", "перемикач столів і «новий стіл»", () => Bv("prefs", "desks", true), v => SetPref("desks", v)));
                    L.Add(Head("Панель задач Windows"));
                    L.Add(Sw("Сховати панель задач Windows", "замість неї — док valo.os", () => TopB("taskbarHide", true), v => SetTop("taskbarHide", v)));
                    break;
                }
                case "multi": {
                    L.Add(Head("Огляд"));
                    L.Add(Seg("Клавіша Win відкриває", "Win+Tab — завжди огляд: усі вікна живими мініатюрами, пошук, робочі столи", O("menu", "Меню", "overview", "Огляд"), () => Sv("prefs", "winKey", "menu"), v => SetPref("winKey", v)));
                    L.Add(Head("Гарячі кути"));
                    var co = O("none", "Нічого", "menu", "Меню valo.os", "overview", "Огляд вікон", "cc", "Центр керування", "desktop", "Робочий стіл");
                    string[] names = { "Лівий верхній", "Правий верхній", "Лівий нижній", "Правий нижній" };
                    for (int i = 0; i < 4; i++) {
                        int idx = i;
                        L.Add(Choice(names[i] + " кут", null, co, () => Corners()[idx] == "taskview" ? "overview" : Corners()[idx], v => { var c = Corners(); c[idx] = v; SetPref("corners", c.Cast<object>().ToArray()); }));
                    }
                    L.Add(Head("Зони вікон"));
                    L.Add(Seg("Розкладка зон", "тримайте Shift, коли тягнете вікно, і відпустіть над зоною", O("off", "Вимк.", "halves", "½", "thirds", "⅓", "grid", "2×2", "main", "Головне"), () => Sv("prefs", "zones", "halves"), v => SetPref("zones", v)));
                    L.Add(Head("Ігровий режим"));
                    L.Add(Sw("Автоматичний ігровий режим", "гра чи відео на весь екран: панель і док ховаються, сповіщення вимкнені, живлення на максимум", () => Bv("prefs", "gameAuto", true), v => SetPref("gameAuto", v)));
                    L.Add(Sw("Консоль — Win+Shift+G або кнопка Xbox", "повноекранна бібліотека ігор для геймпада й телевізора", () => Bv("prefs", "console", true), v => SetPref("console", v)));
                    L.Add(Head("Режими"));
                    L.Add(Sw("Режими (Робота, Ігри, Відпочинок, В дорозі)", "рядок у центрі керування, авто за Wi‑Fi", () => Bv("prefs", "modesOn", true), v => SetPref("modesOn", v)));
                    L.Add(Link("Налаштувати режими", "тема, живлення, програми для кожного режиму", () => Advanced()));
                    break;
                }
                case "tools": {
                    L.Add(Head("Швидкі інструменти"));
                    foreach (var f in new[] { new[] { "alttab", "Свій перемикач вікон Alt+Tab", "з мініатюрами вікон" }, new[] { "clip", "Історія буфера обміну — Win+V", "текст і картинки, закріплення" },
                                              new[] { "shot", "Знімки екрана — PrtSc", "виділіть область, малюйте, копіюйте" }, new[] { "emoji", "Емодзі — Win+.", Hub.Active ? "кольорова панель емодзі Windows" : "пошук українською" } }) {
                        string k = f[0];
                        L.Add(Sw(f[1], f[2], () => Bv("features", k, true), v => Send("features", new Dictionary<string, object> { { k, v } })));
                    }
                    L.Add(Head("Функції"));
                    foreach (var f in new[] {
                        new[] { "langChip", "1", "Мова вводу на панелі", "UA / EN / RO біля годинника; Win+Пробіл — наступна мова" },
                        new[] { "privacy", "1", "Мікрофон і камера на панелі", "помаранчевий значок, поки програма слухає чи дивиться" },
                        new[] { "netChip", "0", "Швидкість мережі на панелі", "↓ / ↑ зараз" },
                        new[] { "ocr", "1", "Текст з екрана — Win+Shift+T", "виділіть область: текст одразу в буфері (без інтернету)" },
                        new[] { "translate", "1", "Переклад виділеного — Win+Shift+Y", "текст надсилається в Google Перекладач" },
                        new[] { "rec", "1", "Запис екрана — Win+Shift+R", "MP4 або GIF (потрібен FFmpeg)" },
                        new[] { "dlSort", "0", "Розкладати «Завантаження» по папках", "Фото, Документи, Архіви, Інсталятори…" },
                        new[] { "dlClean", "0", "Старі інсталятори в кошик", "старші за 30 днів" },
                        new[] { "deskIcons", "0", "Значки на робочому столі", "ярлики й файли поверх шпалер" },
                        new[] { "deskWidgets", "0", "Віджети на робочому столі", "годинник, музика, погода, календар…" } }) {
                        string k = f[0]; bool def = f[1] == "1";
                        L.Add(Sw(f[2], f[3], () => Bv("prefs", k, def), v => SetPref(k, v)));
                        if (k == "translate" && Bv("prefs", k, def))
                            L.Add(Choice("Перекладати на", null, O("uk", "українську", "en", "англійську", "ro", "румунську", "de", "німецьку", "pl", "польську", "cs", "чеську", "fr", "французьку", "es", "іспанську", "it", "італійську"),
                                () => Sv("prefs", "trTarget", "uk"), v => SetPref("trTarget", v)));
                        if (k == "rec" && Bv("prefs", k, def))
                            L.Add(Choice("Формат запису", null, O("mp4", "MP4 (відео)", "gif", "GIF (анімація)"), () => Sv("prefs", "recFormat", "mp4"), v => SetPref("recFormat", v)));
                    }
                    L.Add(Link("Files, режим кіоска, резервні копії файлів", "сторінка «Розширені»", () => Advanced()));
                    break;
                }
                case "screen": {
                    var w = Sub("prefs", "warm");
                    Func<string, string, string> W = (k, d) => w.ContainsKey(k) && w[k] != null ? Convert.ToString(w[k], CultureInfo.InvariantCulture) : d;
                    Action<string, object> setW = (k, v) => { w[k] = v; foreach (var kv in new[] { new[] { "mode", "off" }, new[] { "from", "21:00" }, new[] { "to", "07:00" } }) if (!w.ContainsKey(kv[0])) w[kv[0]] = kv[1]; if (!w.ContainsKey("value")) w["value"] = 40; SetPref("warm", w); };
                    L.Add(Head("Теплий екран"));
                    L.Add(Seg("Теплий екран", "менше синього світла ввечері", O("off", "Вимкнено", "on", "Увімкнено", "schedule", "За розкладом"), () => W("mode", "off"), v => setW("mode", v)));
                    var hours = new List<string>(); for (int h = 0; h < 24; h++) { string t = h.ToString("00") + ":00"; hours.Add(t); hours.Add(t); }
                    if (W("mode", "off") == "schedule") {
                        L.Add(Choice("З", null, O(hours.ToArray()), () => W("from", "21:00"), v => setW("from", v)));
                        L.Add(Choice("До", null, O(hours.ToArray()), () => W("to", "07:00"), v => setW("to", v)));
                    }
                    if (W("mode", "off") != "off") L.Add(Choice("Теплота", null, O("20", "20 — ледь помітно", "40", "40 — м’яко", "60", "60 — тепло", "80", "80 — дуже тепло", "100", "100 — максимум"),
                        () => { int v; int.TryParse(W("value", "40"), out v); return (Math.Max(20, Math.Min(100, (int)Math.Round(v / 20.0) * 20))).ToString(); }, v => setW("value", int.Parse(v))));
                    L.Add(Head("Заставка"));
                    L.Add(Choice("Заставка після бездіяльності", "анімація під тему", O("0", "Вимкнено", "3", "3 хв", "5", "5 хв", "10", "10 хв", "15", "15 хв", "30", "30 хв"), () => ((int)Nv("prefs", "saverMin", 0)).ToString(), v => SetPref("saverMin", int.Parse(v))));
                    L.Add(Head("Windows"));
                    L.Add(Link("Дисплей", "роздільна здатність, масштаб, яскравість", () => Bridge.Open("ms-settings:display")));
                    L.Add(Link("Живлення й батарея", null, () => Bridge.Open("ms-settings:powersleep")));
                    break;
                }
                case "sound": {
                    L.Add(Head("Звуки системи"));
                    L.Add(Sw("Звуки valo.os", "м’які звуки сповіщень, входу й помилок замість звуків Windows", () => TopB("sounds", false), v => SetTop("sounds", v)));
                    L.Add(Head("Windows"));
                    L.Add(Link("Пристрої виводу й мікрофони", null, () => Bridge.Open("ms-settings:sound")));
                    L.Add(Link("Мікшер гучності", null, () => Bridge.Open("ms-settings:apps-volume")));
                    break;
                }
                case "wx": {
                    var wx = Sub("prefs", "weather");
                    string mode = wx.ContainsKey("mode") ? Convert.ToString(wx["mode"]) : "auto";
                    L.Add(Head("Погода"));
                    L.Add(Seg("Де показувати погоду", mode == "city" && wx.ContainsKey("name") ? "зараз: " + wx["name"] : "місце визначається за IP — стежить за поїздками",
                        O("auto", "Де я зараз", "city", "Обране місто"), () => mode, v => { wx["mode"] = v; SetPref("weather", wx); }));
                    if (mode == "city") L.Add(new SRow { Kind = "edit", Title = "Місто", Sub = "введіть назву й натисніть Enter", Btn = wx.ContainsKey("name") ? Convert.ToString(wx["name"]) : "", Pick = q => FindCity(q, wx) });
                    L.Add(Head("Календар"));
                    L.Add(new SRow { Kind = "edit", Title = "Посилання .ics", Sub = "Google Calendar → Налаштування → Секретна адреса iCal", Btn = Sv("prefs", "ics", ""), Pick = v => SetPref("ics", v.Trim()) });
                    L.Add(Head("Windows"));
                    L.Add(Link("Дата й час", "часовий пояс, синхронізація", () => Bridge.Open("ms-settings:dateandtime")));
                    break;
                }
                case "apps": {
                    L.Add(Head("Програми valo"));
                    L.Add(Sw("Програми valo (як у Fedora)", appsBusy ? "зачекайте…" : "редактор, калькулятор, перегляд зображень, системний монітор, годинники — у меню й доці",
                        () => ValoApps.Enabled, v => {
                            appsBusy = true; Build();
                            System.Threading.ThreadPool.QueueUserWorkItem(_ => { ValoApps.Command(v ? "install" : "remove"); BeginInvoke((Action)(() => { appsBusy = false; Build(); })); });
                        }));
                    if (ValoApps.Enabled) foreach (var a in ValoApps.LIST) { string id = a[0]; L.Add(Link(a[1], a[5], () => { try { Process.Start(ValoApps.ExeOf(id), "app " + id); } catch { } })); }
                    L.Add(Head("Інше"));
                    L.Add(Link("Магазин valo.os", "програми й ігри", () => StartMenu.Toggle("store")));
                    L.Add(Link("Встановлені програми Windows", "видалити, змінити", () => Bridge.Open("ms-settings:appsfeatures")));
                    L.Add(Link("Програми за замовчуванням", null, () => Bridge.Open("ms-settings:defaultapps")));
                    L.Add(Link("Автозавантаження", null, () => Bridge.Open("ms-settings:startupapps")));
                    break;
                }
                case "system": {
                    L.Add(Head("Клавіатура"));
                    L.Add(Note("Win+Пробіл — наступна мова вводу, Win+Shift+Пробіл — попередня."));
                    L.Add(Link("Мови й розкладки клавіатури", null, () => Bridge.Open("ms-settings:regionlanguage")));
                    L.Add(Head("Стан"));
                    L.Add(Link("Здоров'я ПК", "диски, що займає місце, батарея, автозапуск", () => { page = "health"; scroll = 0; Build(); }));
                    L.Add(Link("Розширені налаштування", "своя тема, режими, резервні копії, синхронізація GitHub, кіоск", () => Advanced()));
                    L.Add(Link("Усі параметри Windows", null, () => Bridge.Open("ms-settings:")));
                    break;
                }
                case "health": HealthRows(L); break;
                case "adv": AdvRows(L); break;
                case "about": {
                    L.Add(new SRow { Kind = "hero" });
                    L.Add(Head("Оновлення"));
                    string ch = TopS("channel", "stable");
                    L.Add(Button(updAvail ? "Доступна версія " + updLatest : "Оновлення valo.os", updMsg ?? "оновлення підписані ключем valo.os — підроблені не встановляться",
                        updBusy ? "Зачекайте…" : updAvail ? "Оновити" : "Перевірити", () => { if (!updBusy) Update(updAvail); }));
                    L.Add(Seg("Канал", null, O("stable", "Стабільний", "beta", "Бета"), () => ch, v => { SetLs("valo.channel", v, "channel"); updAvail = false; updMsg = null; }));
                    L.Add(Head("Пристрій"));
                    L.Add(Link("Про цей ПК", Environment.MachineName + " · " + WinVer(), () => Bridge.Open("ms-settings:about")));
                    break;
                }
            }
            Layout2(); Invalidate();
        }
        string[] Corners() {
            var a = V("prefs", "corners") as System.Collections.IList; var r = new[] { "menu", "none", "none", "desktop" };
            if (a != null) for (int i = 0; i < 4 && i < a.Count; i++) r[i] = Convert.ToString(a[i]);
            return r;
        }
        static string WinVer() {
            try {
                using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion")) {
                    string b = Convert.ToString(k.GetValue("CurrentBuild")), dv = Convert.ToString(k.GetValue("DisplayVersion"));
                    int n; int.TryParse(b, out n);
                    return (n >= 22000 ? "Windows 11 " : "Windows 10 ") + dv + " (збірка " + b + ")";
                }
            } catch { return "Windows"; }
        }
        static string Gb(double b) { return b >= 1073741824 ? (b / 1073741824).ToString("0.0") + " ГБ" : b >= 1048576 ? (b / 1048576).ToString("0") + " МБ" : (b / 1024).ToString("0") + " КБ"; }
        static double Num(object d, string k) { var m = d as Dictionary<string, object>; object o; try { return m != null && m.TryGetValue(k, out o) && o != null ? Convert.ToDouble(o, CultureInfo.InvariantCulture) : 0; } catch { return 0; } }
        static IEnumerable<Dictionary<string, object>> Arr(object d, string k) {
            var m = d as Dictionary<string, object>; object o; if (m == null || !m.TryGetValue(k, out o)) yield break;
            var l = o as System.Collections.IList; if (l != null) { foreach (var x in l) { var dd = x as Dictionary<string, object>; if (dd != null) yield return dd; } }
            else { var dd = o as Dictionary<string, object>; if (dd != null) yield return dd; }   // PowerShell turns one-item arrays into objects
        }
        static SRow Info(string t, string sub, string val) { return new SRow { Kind = "info", Title = t, Sub = sub, Btn = val }; }
        static SRow Meter(string t, string sub, float v) { return new SRow { Kind = "meter", Title = t, Sub = sub, Val = v }; }
        void LoadHealth() {
            if (healthBusy) return; healthBusy = true;
            PackPs.Run(this, "valo-health.ps1", "-Summary", j => { health = j; healthBusy = false; if (page == "health") Build(); });
        }
        void HealthRows(List<SRow> L) {
            if (health == null) { L.Add(Note(healthBusy ? "Збираю дані про диски, папки й батарею… (кілька секунд)" : "Не вдалося отримати дані.")); if (!healthBusy) LoadHealth(); return; }
            var h = health;
            L.Add(Head("Диски"));
            foreach (var d in Arr(h, "disks")) {
                double size = Num(d, "size"), free = Num(d, "free"); if (size <= 0) continue;
                bool low = free < 10.0 * 1073741824;
                L.Add(Meter(PackPs.S(d, "name") + " " + (PackPs.S(d, "label") ?? ""), "вільно " + Gb(free) + " з " + Gb(size) + (low ? " — мало місця, Windows може гальмувати" : ""), (float)(1 - free / size)));
            }
            L.Add(Head("Що займає місце"));
            foreach (var f in Arr(h, "folders").OrderByDescending(x => Num(x, "size"))) {
                string path = PackPs.S(f, "path");
                L.Add(new SRow { Kind = "link", Title = PackPs.S(f, "name"), Sub = Gb(Num(f, "size")) + " · " + path, Do = () => { try { Process.Start("explorer.exe", "\"" + path + "\""); } catch { } } });
            }
            L.Add(Button("Тимчасові файли", tempMsg ?? "файли, старші за добу; програми, що працюють, не постраждають", (DateTime.Now - tempArm).TotalSeconds < 4 ? "Точно очистити " + Gb(Num(h, "temp")) + "?" : "Очистити", () => {
                if ((DateTime.Now - tempArm).TotalSeconds > 4) { tempArm = DateTime.Now; Build(); return; }
                tempArm = DateTime.MinValue; tempMsg = "Чищу…"; Build();
                PackPs.Run(this, "valo-health.ps1", "-CleanTemp", j => { tempMsg = PackPs.B(j, "ok") ? "Звільнено " + Gb(Num(j, "bytes")) + " (" + PackPs.S(j, "files") + " файлів)" : "Не вдалося"; health = null; LoadHealth(); Build(); });
            }));
            L.Add(Link("Контроль пам'яті Windows", "автоматичне очищення", () => Bridge.Open("ms-settings:storagesense")));
            var bat = (h as Dictionary<string, object>).ContainsKey("battery") ? (h as Dictionary<string, object>)["battery"] : null;
            if (bat is Dictionary<string, object>) {
                L.Add(Head("Батарея"));
                double hp = Num(bat, "health");
                L.Add(Meter("Стан батареї", hp + "% від нової" + (hp < 70 ? " — варто подумати про заміну" : ""), (float)Math.Min(1, hp / 100)));
                L.Add(Info("Ємність зараз / нова", null, Math.Round(Num(bat, "full") / 1000) + " / " + Math.Round(Num(bat, "design") / 1000) + " Вт·год"));
                if (Num(bat, "cycles") > 0) L.Add(Info("Цикли заряду", null, Num(bat, "cycles").ToString()));
            }
            L.Add(Head("Автозавантаження"));
            foreach (var x in Arr(h, "startup")) {
                var it = x; string name = PackPs.S(it, "name"); bool machine = PackPs.S(it, "scope") == "machine";
                L.Add(Sw(name + (PackPs.B(it, "valo") ? " (valo.os)" : ""), machine ? "для всіх користувачів — змінюється з правами адміністратора" : Fit2(PackPs.S(it, "cmd")),
                    () => PackPs.B(it, "enabled"), v => {
                        if (machine) { Bridge.Open("ms-settings:startupapps"); return; }
                        it["enabled"] = v; Build();
                        PackPs.Run(this, "valo-health.ps1", "-Startup " + PackPs.Arg(name) + " -On " + (v ? "1" : "0"), j => { if (!PackPs.B(j, "ok")) { it["enabled"] = !v; Build(); } });
                    }));
            }
            L.Add(Head("Оновлення Windows"));
            L.Add(Button("Доступні оновлення", updWinMsg ?? "пошук займає до хвилини", updWinMsg == "Перевіряю…" ? "Зачекайте…" : "Перевірити", () => {
                if (updWinMsg == "Перевіряю…") return; updWinMsg = "Перевіряю…"; updWin = null; Build();
                PackPs.Run(this, "valo-health.ps1", "-Updates", j => {
                    if (!PackPs.B(j, "ok")) { updWinMsg = "Не вдалося перевірити: " + (PackPs.S(j, "error") ?? "?"); Build(); return; }
                    var l = (j as Dictionary<string, object>)["list"]; updWin = new List<string>();
                    if (l is System.Collections.IList) foreach (var t in (System.Collections.IList)l) updWin.Add(Convert.ToString(t)); else if (l != null) updWin.Add(Convert.ToString(l));
                    updWinMsg = updWin.Count == 0 ? "Усі оновлення встановлено ✓" : "Знайдено: " + updWin.Count; Build();
                });
            }));
            if (updWin != null) foreach (var t in updWin) L.Add(Info(t, null, null));
            L.Add(Link("Windows Update", null, () => Bridge.Open("ms-settings:windowsupdate")));
            string boot = PackPs.S(h, "bootAt"); DateTime bt;
            if (boot != null && DateTime.TryParse(boot, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out bt)) {
                L.Add(Head("Система"));
                double hrs = (DateTime.Now - bt).TotalHours;
                L.Add(Info("Працює без перезавантаження", hrs > 24 * 7 ? "перезавантаження раз на тиждень допомагає Windows працювати швидше" : null, hrs >= 48 ? Math.Round(hrs / 24) + " дн." : Math.Round(hrs) + " год"));
            }
            L.Add(Button("Дані", null, "Оновити", () => { health = null; LoadHealth(); Build(); }));
        }
        static string Fit2(string t) { t = t ?? ""; return t.Length > 90 ? t.Substring(0, 87) + "…" : t; }
        void Advanced() { if (Hub.Active) { page = "adv"; scroll = 0; filesAsked = false; Build(); } else Bridge.Send("menuSettings", null); }
        string Version() {
            try { var j = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(Path.Combine(Paths.Pack, "version.json"), Encoding.UTF8)); return Convert.ToString(j["version"]); } catch { return "?"; }
        }
        void Update(bool apply) {
            updBusy = true; updMsg = apply ? "Завантажую й встановлюю " + updLatest + "… панель перезапуститься" : "Перевіряю…"; Build();
            PackPs.Run(this, "valo-update.ps1", (apply ? "-Apply" : "-Check") + " -Channel " + TopS("channel", "stable"), j => {
                updBusy = false;
                string err = PackPs.S(j, "error");
                if (err != null) updMsg = err;
                else if (apply) { updAvail = false; updMsg = PackPs.B(j, "ok") ? "Встановлено " + (PackPs.S(j, "version") ?? updLatest) : "Не вдалося оновити"; }
                else { updAvail = PackPs.B(j, "available"); updLatest = PackPs.S(j, "latest"); updMsg = updAvail ? "встановлено " + PackPs.S(j, "current") : "Уже остання версія (" + PackPs.S(j, "current") + ")"; }
                Build();
            });
        }
        void FindCity(string q, Dictionary<string, object> wx) {
            q = (q ?? "").Trim(); if (q.Length < 2) return;
            ThreadPool.QueueUserWorkItem(_ => {
                var res = new List<CtxItem>();
                try {
                    ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                    using (var wc = new WebClient { Encoding = Encoding.UTF8 }) {
                        var j = new JavaScriptSerializer().DeserializeObject(wc.DownloadString("https://geocoding-api.open-meteo.com/v1/search?count=6&language=uk&name=" + Uri.EscapeDataString(q))) as Dictionary<string, object>;
                        object rs; if (j != null && j.TryGetValue("results", out rs) && rs is object[])
                            foreach (Dictionary<string, object> r in (object[])rs) {
                                var c = r; string name = Convert.ToString(c["name"]);
                                string sub = string.Join(", ", new[] { "admin1", "country" }.Where(c.ContainsKey).Select(k => Convert.ToString(c[k])).ToArray());
                                res.Add(new CtxItem { Glyph = 0xF034E, Text = name, Sub = sub, Do = () => { wx["mode"] = "city"; wx["name"] = name; wx["lat"] = c["latitude"]; wx["lon"] = c["longitude"]; SetPref("weather", wx); } });
                            }
                    }
                } catch (Exception e) { Log.Write("city: " + e.Message); }
                BeginInvoke((Action)(() => {
                    var row = rows.FirstOrDefault(r => r.Kind == "edit" && r.Title == "Місто"); if (row == null) return;
                    if (res.Count == 0) res.Add(new CtxItem { Text = "Нічого не знайдено" });
                    CtxMenu.ShowAt(PointToScreen(new Point((int)row.Box.Left, (int)row.Box.Bottom + 4)), res, false, null);
                }));
            });
        }

        // ---------------------------------------------------------------- layout
        float SideW { get { return P(250); } }
        RectangleF Content { get { return new RectangleF(SideW, P(64), Width - SideW, Height - P(64)); } }
        float ColW { get { return Math.Min(P(720), Content.Width - P(64)); } }
        float ColX { get { return Content.Left + (Content.Width - ColW) / 2; } }
        void Layout2() {
            if (!IsHandleCreated) return;
            float y = Content.Top + P(8), x = ColX, w = ColW;
            using (Graphics g = CreateGraphics()) {
                foreach (var r in rows) {
                    float h;
                    switch (r.Kind) {
                        case "head": h = P(r == rows[0] ? 30 : 46); break;
                        case "note": h = P(44); break;
                        case "themes": {
                            int n = Themes().Count, cols = Math.Max(2, (int)((w + P(12)) / P(172))); h = (float)Math.Ceiling(n / (double)cols) * P(112) + P(4); break;
                        }
                        case "hero": h = P(190); break;
                        case "meter": h = P(76); break;
                        default: h = P(r.Sub != null ? 62 : 52); if (r.Wide) h += P(46); break;
                    }
                    r.R = new RectangleF(x, y, w, h); y += h;
                    if (r.Kind == "edit") {
                        if (r.Box == null) {
                            var tb = new TextBox { BorderStyle = BorderStyle.None, Font = new Font("Segoe UI", P(13), GraphicsUnit.Pixel), Text = r.Btn ?? "" };
                            var row = r;
                            tb.KeyDown += (a, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; row.Pick(tb.Text); } };
                            tb.Leave += (a, e) => { if (row.Title != "Місто" && tb.Text != (row.Btn ?? "")) row.Pick(tb.Text); };
                            r.Box = tb; Controls.Add(tb);
                        }
                        r.Box.BackColor = Theme.Mix(th.Solid, th.Text, 0.08f); r.Box.ForeColor = th.Text;
                        float bw = Math.Min(P(320), w * 0.48f);
                        r.Box.Bounds = new Rectangle((int)(r.R.Right - P(16) - bw + P(10)), (int)(r.R.Top + h / 2 - P(9) - scroll), (int)(bw - P(20)), (int)P(20));
                        r.Box.Visible = r.Box.Top > Content.Top && r.Box.Bottom < Height;
                    }
                }
            }
            maxScroll = Math.Max(0, y + P(40) - Height);
            if (scroll > maxScroll) scroll = maxScroll;
        }
        List<Dictionary<string, object>> Themes() {
            var a = BarState.Get("themes") as System.Collections.IList; var l = new List<Dictionary<string, object>>();
            if (a != null) foreach (var o in a) { var d = o as Dictionary<string, object>; if (d != null) l.Add(d); }
            return l;
        }

        // ---------------------------------------------------------------- paint
        protected override void OnPaint(PaintEventArgs e) {
            if (th == null) return;
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            Color card = Theme.Mix(th.Solid, th.Text, 0.055f), line = Theme.Mix(th.Solid, th.Text, 0.1f);
            // sidebar
            using (var b = new SolidBrush(Theme.Mix(th.Solid, Color.Black, 0.18f))) g.FillRectangle(b, 0, 0, SideW, Height);
            BarForm.DrawText(g, "Налаштування", F(17, FontStyle.Bold), th.Text, P(24), P(34));
            pageR.Clear(); float py = P(68);
            for (int i = 0; i < PAGES.Length; i++) {
                var r = new RectangleF(P(10), py, SideW - P(20), P(40)); pageR.Add(r); py += P(42);
                bool on = PAGES[i][0] == page;
                if (on || hoverPage == i) using (var p = BarForm.Round(r, P(9))) using (var b = new SolidBrush(on ? Color.FromArgb(60, th.Accent) : Color.FromArgb(40, th.Text))) g.FillPath(b, p);
                BarForm.DrawText(g, PAGES[i][2], F(17, FontStyle.Regular, true), on ? th.Accent : th.Muted, r.Left + P(12), r.Top + r.Height / 2);
                BarForm.DrawText(g, PAGES[i][1], F(14, on ? FontStyle.Bold : FontStyle.Regular), th.Text, r.Left + P(44), r.Top + r.Height / 2);
            }
            // header
            string title = PAGES.First(x => x[0] == page)[1];
            BarForm.DrawText(g, title, F(16, FontStyle.Bold), th.Text, ColX, P(34));
            closeR = new RectangleF(Width - P(48), P(16), P(34), P(34));
            using (var p = BarForm.Round(closeR, P(17))) using (var b = new SolidBrush(hoverPart == -99 ? th.Accent2 : Theme.Mix(th.Solid, th.Text, 0.12f))) g.FillPath(b, p);
            SizeF xs = BarForm.Measure(g, "✕", F(13)); BarForm.DrawText(g, "✕", F(13), th.Text, closeR.Left + (closeR.Width - xs.Width) / 2, closeR.Top + closeR.Height / 2);
            // content
            g.SetClip(Content); g.TranslateTransform(0, -scroll);
            // group cards behind runs of rows
            for (int i = 0; i < rows.Count; ) {
                if (rows[i].Kind == "head" || rows[i].Kind == "note" || rows[i].Kind == "themes" || rows[i].Kind == "hero") { i++; continue; }
                int j = i; while (j < rows.Count && !(rows[j].Kind == "head" || rows[j].Kind == "note" || rows[j].Kind == "themes" || rows[j].Kind == "hero")) j++;
                var gr = RectangleF.FromLTRB(rows[i].R.Left, rows[i].R.Top, rows[j - 1].R.Right, rows[j - 1].R.Bottom);
                using (var p = BarForm.Round(gr, P(12))) { using (var b = new SolidBrush(card)) g.FillPath(b, p); using (var pen = new Pen(line)) g.DrawPath(pen, p); }
                for (int k = i + 1; k < j; k++) using (var b = new SolidBrush(line)) g.FillRectangle(b, rows[k].R.Left + P(14), rows[k].R.Top, rows[k].R.Width - P(28), Math.Max(1, P(1)));
                i = j;
            }
            foreach (var r in rows) DrawRow(g, r);
            g.ResetTransform(); g.ResetClip();
            if (maxScroll > 0) {
                float vh = Content.Height, th2 = Math.Max(P(30), vh * vh / (vh + maxScroll)), ty = Content.Top + (vh - th2) * (scroll / maxScroll);
                using (var p = BarForm.Round(new RectangleF(Width - P(8), ty, P(4), th2), P(2))) using (var b = new SolidBrush(Color.FromArgb(90, th.Text))) g.FillPath(b, p);
            }
            using (var pen = new Pen(Theme.Mix(th.Solid, th.Text, 0.14f))) g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }
        void DrawRow(Graphics g, SRow r) {
            var R = r.R; r.Parts.Clear();
            bool hv = r == hoverRow;
            if (r.Kind == "head") { BarForm.DrawText(g, r.Title, F(14, FontStyle.Bold), th.Text, R.Left + P(4), R.Bottom - P(14)); return; }
            if (r.Kind == "note") { BarForm.DrawText(g, r.Title, F(13), th.Muted, R.Left + P(4), R.Top + R.Height / 2); return; }
            if (r.Kind == "hero") {
                using (var b = new LinearGradientBrush(new RectangleF(R.Left, R.Top + P(10), R.Width, R.Height - P(20)), th.Accent, th.Accent2, 30f))
                using (var p = BarForm.Round(new RectangleF(R.Left + R.Width / 2 - P(44), R.Top + P(14), P(88), P(88)), P(26))) g.FillPath(b, p);
                SizeF vs = BarForm.Measure(g, "v", F(54, FontStyle.Bold)); BarForm.DrawText(g, "v", F(54, FontStyle.Bold), th.Ink, R.Left + R.Width / 2 - vs.Width / 2, R.Top + P(56));
                string t = "valo.os " + Version(); SizeF ts = BarForm.Measure(g, t, F(22, FontStyle.Bold));
                BarForm.DrawText(g, t, F(22, FontStyle.Bold), th.Text, R.Left + R.Width / 2 - ts.Width / 2, R.Top + P(132));
                string st = "оболонка для Windows 11 · Obsidian Quill"; SizeF ss = BarForm.Measure(g, st, F(13));
                BarForm.DrawText(g, st, F(13), th.Muted, R.Left + R.Width / 2 - ss.Width / 2, R.Top + P(162));
                return;
            }
            if (r.Kind == "themes") { DrawThemes(g, r); return; }
            if (r.Kind == "meter") {
                BarForm.DrawText(g, Fit(g, r.Title, F(14), R.Width - P(32)), F(14), th.Text, R.Left + P(16), R.Top + P(20));
                if (r.Sub != null) BarForm.DrawText(g, Fit(g, r.Sub, F(12), R.Width - P(32)), F(12), r.Val > 0.9f ? th.Accent2 : th.Muted, R.Left + P(16), R.Top + P(40));
                var bar = new RectangleF(R.Left + P(16), R.Bottom - P(20), R.Width - P(32), P(8));
                using (var p = BarForm.Round(bar, P(4))) using (var b = new SolidBrush(Theme.Mix(th.Solid, th.Text, 0.14f))) g.FillPath(b, p);
                var fr = new RectangleF(bar.Left, bar.Top, Math.Max(P(8), bar.Width * Math.Max(0, Math.Min(1, r.Val))), bar.Height);
                using (var p = BarForm.Round(fr, P(4))) using (var b = new SolidBrush(r.Val > 0.9f ? th.Accent2 : th.Accent)) g.FillPath(b, p);
                return;
            }
            if (hv && (r.Kind == "link" || r.Kind == "choice" || r.Kind == "sw")) using (var b = new SolidBrush(Color.FromArgb(18, th.Text))) g.FillRectangle(b, R.Left + P(1), R.Top + P(1), R.Width - P(2), R.Height - P(2));
            float ty = r.Wide ? R.Top + P(31) : R.Top + R.Height / 2;
            float textW = R.Width * (r.Kind == "seg" && !r.Wide ? 0.42f : r.Kind == "edit" ? 0.46f : r.Kind == "info" && r.Btn == null ? 0.94f : 0.66f);
            if (r.Sub != null) {
                BarForm.DrawText(g, Fit(g, r.Title, F(14), textW), F(14), th.Text, R.Left + P(16), ty - P(9));
                BarForm.DrawText(g, Fit(g, r.Sub, F(12), textW), F(12), th.Muted, R.Left + P(16), ty + P(11));
            } else BarForm.DrawText(g, Fit(g, r.Title, F(14), textW), F(14), th.Text, R.Left + P(16), ty);
            switch (r.Kind) {
                case "sw": {
                    bool on = r.Get(); var sr = new RectangleF(R.Right - P(16) - P(44), R.Top + R.Height / 2 - P(12), P(44), P(24));
                    using (var p = BarForm.Round(sr, P(12))) using (var b = new SolidBrush(on ? th.Accent : Theme.Mix(th.Solid, th.Text, 0.22f))) g.FillPath(b, p);
                    var kr = new RectangleF(on ? sr.Right - P(21) : sr.Left + P(3), sr.Top + P(3), P(18), P(18));
                    using (var b = new SolidBrush(on ? th.Ink : th.Text)) g.FillEllipse(b, kr);
                    r.Parts.Add(sr); break;
                }
                case "seg": {
                    string cur = r.Cur(); float h = P(32);
                    var ws = r.Opts.Select(o => BarForm.Measure(g, o[1], F(13)).Width + P(26)).ToArray();
                    float total = ws.Sum() + P(4);
                    float x0 = r.Wide ? R.Left + P(16) : R.Right - P(16) - total, y0 = r.Wide ? R.Bottom - P(16) - h : R.Top + R.Height / 2 - h / 2;
                    if (r.Wide) { float sc = (R.Width - P(32) - P(4)) / ws.Sum(); for (int i = 0; i < ws.Length; i++) ws[i] *= sc; total = R.Width - P(32); }
                    var box = new RectangleF(x0, y0, total, h);
                    using (var p = BarForm.Round(box, P(9))) using (var b = new SolidBrush(Theme.Mix(th.Solid, th.Text, 0.1f))) g.FillPath(b, p);
                    float x = x0 + P(2);
                    for (int i = 0; i < r.Opts.Length; i++) {
                        var pr = new RectangleF(x, y0 + P(2), ws[i], h - P(4)); r.Parts.Add(pr); x += ws[i];
                        bool on = r.Opts[i][0] == cur, ph = hv && hoverPart == i;
                        if (on || ph) using (var p = BarForm.Round(pr, P(7))) using (var b = new SolidBrush(on ? th.Accent : Color.FromArgb(30, th.Text))) g.FillPath(b, p);
                        SizeF ls = BarForm.Measure(g, r.Opts[i][1], F(13));
                        BarForm.DrawText(g, r.Opts[i][1], F(13, on ? FontStyle.Bold : FontStyle.Regular), on ? th.Ink : th.Text, pr.Left + (pr.Width - ls.Width) / 2, pr.Top + pr.Height / 2);
                    }
                    break;
                }
                case "choice": {
                    string cur = r.Cur(); var o = r.Opts.FirstOrDefault(x => x[0] == cur); string lab = o != null ? o[1] : cur;
                    SizeF ls = BarForm.Measure(g, lab, F(13));
                    BarForm.DrawText(g, lab, F(13), th.Accent, R.Right - P(42) - ls.Width, R.Top + R.Height / 2);
                    BarForm.DrawText(g, "\U000F0140", F(16, FontStyle.Regular, true), th.Muted, R.Right - P(36), R.Top + R.Height / 2);
                    r.Parts.Add(R); break;
                }
                case "info": if (r.Btn != null) { SizeF vz = BarForm.Measure(g, r.Btn, F(13, FontStyle.Bold)); BarForm.DrawText(g, r.Btn, F(13, FontStyle.Bold), th.Accent, R.Right - P(16) - vz.Width, R.Top + R.Height / 2); } break;
                case "link": BarForm.DrawText(g, "\U000F0142", F(16, FontStyle.Regular, true), th.Muted, R.Right - P(34), R.Top + R.Height / 2); r.Parts.Add(R); break;
                case "btn": {
                    SizeF ls = BarForm.Measure(g, r.Btn, F(13, FontStyle.Bold)); var br = new RectangleF(R.Right - P(16) - ls.Width - P(32), R.Top + R.Height / 2 - P(17), ls.Width + P(32), P(34));
                    bool ph = hv && hoverPart == 0;
                    using (var p = BarForm.Round(br, P(9))) using (var b = new SolidBrush(ph ? th.Accent2 : th.Accent)) g.FillPath(b, p);
                    BarForm.DrawText(g, r.Btn, F(13, FontStyle.Bold), th.Ink, br.Left + P(16), br.Top + br.Height / 2);
                    r.Parts.Add(br); break;
                }
                case "edit": {
                    if (r.Box == null) break;
                    var er = new RectangleF(r.Box.Left - P(10), r.Box.Top - P(7) + scroll, r.Box.Width + P(20), P(34));
                    using (var p = BarForm.Round(er, P(8))) { using (var b = new SolidBrush(r.Box.BackColor)) g.FillPath(b, p); using (var pen = new Pen(r.Box.Focused ? th.Accent : line2)) g.DrawPath(pen, p); }
                    break;
                }
            }
        }
        Color line2 { get { return Theme.Mix(th.Solid, th.Text, 0.16f); } }
        void DrawThemes(Graphics g, SRow r) {
            var list = Themes(); float w = r.R.Width; int cols = Math.Max(2, (int)((w + P(12)) / P(172)));
            float cw = (w - P(12) * (cols - 1)) / cols, ch = P(100); string cur = Sv("theme", "id", "sakura");
            for (int i = 0; i < list.Count; i++) {
                var t = list[i]; var cr = new RectangleF(r.R.Left + (i % cols) * (cw + P(12)), r.R.Top + (i / cols) * P(112), cw, ch); r.Parts.Add(cr);
                Color solid = Theme.Css(Convert.ToString(t["solid"]), th.Solid), chip = Theme.Css(Convert.ToString(t["chip"]), th.Chip), ac = Theme.Css(Convert.ToString(t["accent"]), th.Accent), ac2 = Theme.Css(Convert.ToString(t["accent2"]), th.Accent2), tx = Theme.Css(Convert.ToString(t["text"]), th.Text);
                bool on = Convert.ToString(t["id"]) == cur, hv = r == hoverRow && hoverPart == i;
                using (var p = BarForm.Round(cr, P(12))) {
                    using (var b = new SolidBrush(Theme.Mix(th.Solid, th.Text, 0.055f))) g.FillPath(b, p);
                    using (var pen = new Pen(on ? th.Accent : hv ? line2 : Theme.Mix(th.Solid, th.Text, 0.1f), on ? P(2) : 1)) g.DrawPath(pen, p);
                }
                var pv = new RectangleF(cr.Left + P(10), cr.Top + P(10), cr.Width - P(20), P(44));
                using (var p = BarForm.Round(pv, P(8))) using (var b = new SolidBrush(solid)) g.FillPath(b, p);
                using (var p = BarForm.Round(new RectangleF(pv.Left + P(8), pv.Top + P(12), P(20), P(20)), P(6))) using (var b = new SolidBrush(ac)) g.FillPath(b, p);
                for (int k = 0; k < 2; k++) using (var p = BarForm.Round(new RectangleF(pv.Right - P(70) + k * P(26), pv.Top + P(14), P(22), P(16)), P(5))) using (var b = new SolidBrush(chip)) g.FillPath(b, p);
                using (var p = BarForm.Round(new RectangleF(pv.Right - P(18), pv.Top + P(14), P(10), P(16)), P(4))) using (var b = new SolidBrush(ac2)) g.FillPath(b, p);
                using (var b = new SolidBrush(Color.FromArgb(160, tx))) g.FillRectangle(b, pv.Left + P(36), pv.Top + P(20), P(34), P(4));
                BarForm.DrawText(g, Fit(g, Convert.ToString(t["name"]), F(13, FontStyle.Bold), cw - P(20)), F(13, FontStyle.Bold), th.Text, cr.Left + P(12), cr.Top + P(70));
                string desc = t.ContainsKey("desc") ? Convert.ToString(t["desc"]) : "";
                BarForm.DrawText(g, Fit(g, desc, F(11), cw - P(20)), F(11), th.Muted, cr.Left + P(12), cr.Top + P(88));
                if (on) BarForm.DrawText(g, "\U000F012C", F(15, FontStyle.Regular, true), th.Accent, cr.Right - P(26), cr.Top + P(70));
            }
        }
        static string Fit(Graphics g, string t, Font f, float w) {
            if (string.IsNullOrEmpty(t)) return ""; if (BarForm.Measure(g, t, f).Width <= w) return t;
            int lo = 0, hi = t.Length; while (lo < hi) { int mid = (lo + hi + 1) / 2; if (BarForm.Measure(g, t.Substring(0, mid) + "…", f).Width <= w) lo = mid; else hi = mid - 1; }
            return t.Substring(0, lo) + "…";
        }

        // ---------------------------------------------------------------- input
        void Hit(Point p, out SRow row, out int part, out int pg) {
            row = null; part = -1; pg = -1;
            for (int i = 0; i < pageR.Count; i++) if (pageR[i].Contains(p)) { pg = i; return; }
            if (closeR.Contains(p)) { part = -99; return; }
            if (!Content.Contains(p)) return;
            var q = new PointF(p.X, p.Y + scroll);
            foreach (var r in rows) {
                if (!r.R.Contains(q)) continue;
                row = r;
                for (int i = 0; i < r.Parts.Count; i++) if (r.Parts[i].Contains(q)) { part = i; break; }
                return;
            }
        }
        protected override void OnMouseMove(MouseEventArgs e) {
            SRow r; int part, pg; Hit(e.Location, out r, out part, out pg);
            if (r != hoverRow || part != hoverPart || pg != hoverPage) {
                hoverRow = r; hoverPart = part; hoverPage = pg;
                bool hand = pg >= 0 || part == -99 || (r != null && (r.Kind == "link" || r.Kind == "choice" || r.Kind == "sw" || (part >= 0 && (r.Kind == "seg" || r.Kind == "themes" || r.Kind == "btn"))));
                Cursor = hand ? Cursors.Hand : Cursors.Default; Invalidate();
            }
        }
        protected override void OnMouseLeave(EventArgs e) { hoverRow = null; hoverPart = -1; hoverPage = -1; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) {
            if (e.Button != MouseButtons.Left) return;
            SRow r; int part, pg; Hit(e.Location, out r, out part, out pg);
            if (pg >= 0) { page = PAGES[pg][0]; scroll = 0; Build(); return; }
            if (part == -99) { Close(); return; }
            if (r == null) {
                if (e.Y < P(64) && e.Clicks == 2) { WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized; return; }
                if (e.Y < P(64)) { ReleaseCapture(); SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero); }
                return;
            }
            ActiveControl = null;
            switch (r.Kind) {
                case "sw": r.Set(!r.Get()); break;
                case "seg": if (part >= 0 && r.Opts[part][0] != r.Cur()) r.Pick(r.Opts[part][0]); break;
                case "link": if (r.Do != null) r.Do(); break;
                case "btn": if (part == 0 && r.Do != null) r.Do(); break;
                case "themes": if (part >= 0) { var t = Themes()[part]; SetTheme("id", Convert.ToString(t["id"])); } break;
                case "choice": {
                    string cur = r.Cur(); var items = new List<CtxItem>(); var row = r;
                    foreach (var o in r.Opts) { string v = o[0]; items.Add(new CtxItem { Text = o[1], Checked = v == cur, Do = () => row.Pick(v) }); }
                    var at = PointToScreen(new Point((int)(r.R.Right - P(220)), (int)(r.R.Bottom - scroll)));
                    CtxMenu.ShowAt(at, items, false, null); break;
                }
            }
        }
        protected override void OnMouseWheel(MouseEventArgs e) {
            scroll = Math.Max(0, Math.Min(maxScroll, scroll - e.Delta / 120f * P(60))); Layout2(); Invalidate();
        }
        protected override bool ProcessCmdKey(ref Message msg, Keys k) {
            if (k == Keys.Escape) { if (ActiveControl != null) { ActiveControl = null; Invalidate(); } else Close(); return true; }
            if (ActiveControl == null && (k == Keys.Down || k == Keys.Up || k == Keys.Tab || k == (Keys.Tab | Keys.Shift))) {
                int i = Array.FindIndex(PAGES, x => x[0] == page); i = (i + (k == Keys.Up || k == (Keys.Tab | Keys.Shift) ? PAGES.Length - 1 : 1)) % PAGES.Length;
                page = PAGES[i][0]; scroll = 0; Build(); return true;
            }
            if (k == Keys.PageDown || k == Keys.PageUp) { scroll = Math.Max(0, Math.Min(maxScroll, scroll + (k == Keys.PageDown ? 1 : -1) * Content.Height * 0.8f)); Layout2(); Invalidate(); return true; }
            return base.ProcessCmdKey(ref msg, k);
        }
    }

    static class ValoSettings {
        static SettingsForm form;
        static readonly string req = Path.Combine(Paths.Data, "open-settings");
        static System.Windows.Forms.Timer t;
        // bar process: "valo.exe settings [page]" (and hub / scripts) drop a request file; picked up here
        public static void Init() {
            t = new System.Windows.Forms.Timer { Interval = 400 };
            t.Tick += (a, b) => {
                if (!File.Exists(req)) return;
                string pg = null; try { pg = File.ReadAllText(req).Trim(); File.Delete(req); } catch { }
                Show(string.IsNullOrEmpty(pg) ? null : pg);
            };
            t.Start();
        }
        public static string Command(string page) {
            try { Directory.CreateDirectory(Paths.Data); File.WriteAllText(req, page ?? ""); } catch (Exception e) { return "{\"ok\":false,\"error\":\"" + e.Message.Replace("\"", "'") + "\"}"; }
            return "{\"ok\":true}";
        }
        // UI thread of the bar process
        public static void Show(string page) {
            try {
                if (form == null || form.IsDisposed) form = new SettingsForm();
                form.Open(page);
            } catch (Exception e) { Log.Write("settings: " + e); Bridge.Send("menuSettings", null); }
        }
    }
}
