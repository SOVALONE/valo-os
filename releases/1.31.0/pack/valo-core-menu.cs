// valo.exe — the start menu (stage 4 of the move to C#), replaces the launcher part of Zebar's menu.html. Runs inside the
// bar process (valo.exe bar) once `valo.exe menu install` has switched it on.
// Opened by the Win key / hot corner (the helper's {"type":"win"} through the pipe "valo-dock") and by the bar's logo.
// Main page: apps (apps.json), pins (bar-state.json; changes go back through bar-inbox.txt), smart search (calculator,
// units, currency, commands, Windows settings, files, web) and power. Store page: winget picks + the valo games catalog.
// Panel settings and PC health still open Zebar's menu.html (hub.html relays "menuSettings" / "menuHealth").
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
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace Valo {
    // ---------------------------------------------------------------- smart search (port of search.js)
    static class Smart {
        public static readonly CultureInfo UK = new CultureInfo("uk-UA");
        public static string Fmt(double v, int digits = 10) {
            double r = Math.Round(v, Math.Min(digits, 15));
            return r.ToString(Math.Abs(r) < 1 ? "#,0.######" : "#,0.####", UK);
        }

        // ---------- calculator: + - * / ^ ( ) %, "15% від 2400", "2400 + 15%", decimal comma
        public static bool Calc(string input, out double value) {
            value = 0;
            string s = input.ToLowerInvariant().Replace(',', '.');
            s = Regex.Replace(s, "×|х", "*"); s = Regex.Replace(s, "÷|:", "/"); s = Regex.Replace(s, @"\s+", " ").Trim();
            if (!Regex.IsMatch(s, @"[\d)]\s*[-+*/^%]|%|^\(|sqrt|√") || Regex.IsMatch(Regex.Replace(s, "від|of|з|sqrt", ""), "[a-zа-яіїєґ]{3,}")) return false;
            s = Regex.Replace(s, @"(\d+(?:\.\d+)?)\s*%\s*(?:від|of|з)\s*(.+)$", "($1/100)*($2)");
            s = Regex.Replace(s, @"(\d+(?:\.\d+)?)\s*([+-])\s*(\d+(?:\.\d+)?)\s*%", "($1$2$1*$3/100)");
            s = Regex.Replace(s, @"(\d+(?:\.\d+)?)\s*%", "($1/100)").Replace("√", "sqrt");
            var toks = Regex.Matches(s, @"\d+(?:\.\d+)?|sqrt|[-+*/^()]").Cast<Match>().Select(m => m.Value).ToList();
            if (toks.Count == 0 || string.Join("", toks) != s.Replace(" ", "")) return false;
            try {
                var p = new Parser { T = toks };
                double v = p.Expr();
                if (p.I != toks.Count || double.IsNaN(v) || double.IsInfinity(v)) return false;
                value = v; return true;
            } catch { return false; }
        }
        class Parser {
            public List<string> T; public int I;
            string Peek() { return I < T.Count ? T[I] : null; }
            string Next() { return I < T.Count ? T[I++] : null; }
            public double Expr() { double v = Term(); while (Peek() == "+" || Peek() == "-") { string o = Next(); double r = Term(); v = o == "+" ? v + r : v - r; } return v; }
            double Term() { double v = Pow(); while (Peek() == "*" || Peek() == "/") { string o = Next(); double r = Pow(); v = o == "*" ? v * r : v / r; } return v; }
            double Pow() { double b = Unary(); if (Peek() == "^") { Next(); return Math.Pow(b, Pow()); } return b; }
            double Unary() { if (Peek() == "-") { Next(); return -Unary(); } if (Peek() == "+") { Next(); return Unary(); } return Atom(); }
            double Atom() {
                string t = Next();
                if (t == "sqrt") { if (Next() != "(") throw new Exception(); double v = Expr(); if (Next() != ")") throw new Exception(); return Math.Sqrt(v); }
                if (t == "(") { double v = Expr(); if (Next() != ")") throw new Exception(); return v; }
                if (t != null && char.IsDigit(t[0])) return double.Parse(t, CultureInfo.InvariantCulture);
                throw new Exception();
            }
        }

        // ---------- units: "5 миль у км", "70 f в c", "2 gb в mb"
        static readonly object[][] UNITS = {
            new object[] { "len", 0.001, "мм mm міліметр міліметрів" }, new object[] { "len", 0.01, "см cm сантиметр сантиметрів" }, new object[] { "len", 1.0, "м m метр метрів метри" },
            new object[] { "len", 1000.0, "км km кілометр кілометрів кілометри" }, new object[] { "len", 0.0254, "дюйм дюймів дюйми in inch inches \"" }, new object[] { "len", 0.3048, "фут футів фути ft foot feet" },
            new object[] { "len", 0.9144, "ярд ярдів yd yard yards" }, new object[] { "len", 1609.344, "миля миль милі mi mile miles" },
            new object[] { "mass", 0.001, "г g грам грамів" }, new object[] { "mass", 1.0, "кг kg кілограм кілограмів" }, new object[] { "mass", 1000.0, "т t тонна тонн" },
            new object[] { "mass", 0.45359237, "фунт фунтів lb lbs pound pounds" }, new object[] { "mass", 0.028349523, "унція унцій oz ounce ounces" },
            new object[] { "vol", 0.001, "мл ml мілілітр" }, new object[] { "vol", 1.0, "л l літр літрів літри" }, new object[] { "vol", 3.785411784, "галон галонів gal gallon gallons" },
            new object[] { "speed", 1.0, "км/год kmh km/h кмгод" }, new object[] { "speed", 3.6, "м/с m/s мс" }, new object[] { "speed", 1.609344, "миль/год mph" }, new object[] { "speed", 1.852, "вузол вузлів kn knot knots" },
            new object[] { "data", 1.0, "б b байт байтів" }, new object[] { "data", 1024.0, "кб kb кілобайт" }, new object[] { "data", 1048576.0, "мб mb мегабайт мегабайтів" },
            new object[] { "data", 1073741824.0, "гб gb гігабайт гігабайтів" }, new object[] { "data", 1099511627776.0, "тб tb терабайт" },
            new object[] { "area", 1.0, "м2 m2 м² кв.м" }, new object[] { "area", 10000.0, "га ha гектар гектарів" }, new object[] { "area", 4046.8564224, "акр акрів acre acres" }, new object[] { "area", 1e6, "км2 km2 км²" },
            new object[] { "temp", "c", "°c c цельсій цельсія градусів °" }, new object[] { "temp", "f", "°f f фаренгейт фаренгейта" }, new object[] { "temp", "k", "k кельвін кельвіна" },
        };
        static object[] Unit(string w) { w = w.Trim().ToLowerInvariant(); return UNITS.FirstOrDefault(u => ((string)u[2]).Split(' ').Contains(w)); }
        public static bool Units(string q, out double value, out string text) {
            value = 0; text = null;
            var m = Regex.Match(q.Trim().ToLowerInvariant().Replace(',', '.'), @"^(-?\d+(?:\.\d+)?)\s*(.+?)\s+(?:в|у|to|in|->|=)\s+(.+)$");
            if (!m.Success) return false;
            double v = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture); var a = Unit(m.Groups[2].Value); var b = Unit(m.Groups[3].Value);
            if (a == null || b == null || (string)a[0] != (string)b[0]) return false;
            double r;
            if ((string)a[0] == "temp") {
                string fa = (string)a[1], fb = (string)b[1];
                double c = fa == "c" ? v : fa == "f" ? (v - 32) * 5 / 9 : v - 273.15;
                r = fb == "c" ? c : fb == "f" ? c * 9 / 5 + 32 : c + 273.15;
            } else r = v * (double)a[1] / (double)b[1];
            value = r; text = Fmt(v) + " " + ((string)a[2]).Split(' ')[0] + " = " + Fmt(r) + " " + ((string)b[2]).Split(' ')[0];
            return true;
        }

        // ---------- currency
        static readonly string[][] CUR = {
            new[] { "UAH", "^(uah|грн|гривн\\S*|гривень|₴)$" }, new[] { "EUR", "^(eur|євро|€|euro)$" }, new[] { "USD", "^(usd|\\$|долар\\S*|dollars?)$" },
            new[] { "PLN", "^(pln|zł|zl|злот\\S*)$" }, new[] { "RON", "^(ron|lei|леї|лей|леу)$" }, new[] { "CZK", "^(czk|kč|крон\\S*)$" }, new[] { "GBP", "^(gbp|£|фунт\\S*)$" },
            new[] { "HUF", "^(huf|форинт\\S*)$" }, new[] { "CHF", "^(chf|франк\\S*)$" }, new[] { "MDL", "^(mdl|лей молд\\S*)$" }, new[] { "TRY", "^(try|лір\\S*)$" },
        };
        static string Code(string w) {
            if (string.IsNullOrEmpty(w)) return null; w = w.ToLowerInvariant();
            if (Regex.IsMatch(w, "^[a-z]{3}$") && CUR.Any(c => c[0] == w.ToUpperInvariant())) return w.ToUpperInvariant();
            var hit = CUR.FirstOrDefault(c => Regex.IsMatch(w, c[1])); return hit == null ? null : hit[0];
        }
        public static bool Currency(string q, out double amount, out string from, out string to) {
            amount = 0; from = to = null;
            string s = q.Trim(); int ci = s.IndexOf(','); if (ci >= 0) s = s.Substring(0, ci) + "." + s.Substring(ci + 1);
            var m = Regex.Match(s, @"^(\d+(?:\.\d+)?)\s*([^\d\s]+)(?:\s*(?:в|у|to|in|->|=|на)\s*|\s+)?([^\d\s]+)?$", RegexOptions.IgnoreCase);
            if (!m.Success) return false;
            from = Code(m.Groups[2].Value); to = m.Groups[3].Success ? Code(m.Groups[3].Value) : null;
            if (from == null || (m.Groups[3].Success && to == null)) return false;
            amount = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture); return true;
        }
        static Dictionary<string, double> rates; static long ratesAt; static bool ratesBusy;
        static readonly string ratesFile = Path.Combine(Paths.Data, "rates.json");
        // null while loading; onReady runs (on a worker thread) once fresh rates are in
        public static Dictionary<string, double> Rates(Action onReady) {
            long now = Environment.TickCount;
            if (rates == null) {
                try {
                    var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(ratesFile));
                    if ((DateTime.UtcNow - new DateTime(Convert.ToInt64(d["at"]), DateTimeKind.Utc)).TotalHours < 12) { rates = ToRates(d["rates"]); ratesAt = now; }
                } catch { }
            }
            if (rates != null) return rates;
            if (!ratesBusy) {
                ratesBusy = true;
                ThreadPool.QueueUserWorkItem(_ => {
                    try {
                        ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;
                        string j; using (var wc = new WebClient { Encoding = Encoding.UTF8 }) j = wc.DownloadString("https://open.er-api.com/v6/latest/EUR");
                        var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(j);
                        var r = ToRates(d["rates"]);
                        if (r.Count > 0) {
                            rates = r;
                            File.WriteAllText(ratesFile, new JavaScriptSerializer().Serialize(new Dictionary<string, object> { { "at", DateTime.UtcNow.Ticks }, { "rates", r } }));
                        }
                    } catch (Exception e) { Log.Write("menu rates: " + e.Message); }
                    ratesBusy = false;
                    if (rates != null && onReady != null) onReady();
                });
            }
            return null;
        }
        static Dictionary<string, double> ToRates(object o) {
            var r = new Dictionary<string, double>(); var d = o as Dictionary<string, object>; if (d == null) return r;
            foreach (var kv in d) { try { r[kv.Key] = Convert.ToDouble(kv.Value, CultureInfo.InvariantCulture); } catch { } }
            return r;
        }
        public static List<KeyValuePair<double, string>> Convert2(double amount, string from, string to, Dictionary<string, double> rt) {
            var targets = to != null ? new[] { to } : new[] { "UAH", "EUR", "USD", "PLN", "RON" }.Where(c => c != from).Take(3).ToArray();
            var outp = new List<KeyValuePair<double, string>>();
            foreach (string t in targets) {
                if (!rt.ContainsKey(t) || !rt.ContainsKey(from)) continue;
                double v = amount / rt[from] * rt[t];
                outp.Add(new KeyValuePair<double, string>(v, Fmt(amount) + " " + from + " = " + Fmt(v, 2) + " " + t));
            }
            return outp;
        }

        // ---------- Windows settings pages
        public static readonly string[][] SETTINGS = {
            new[] { "Wi‑Fi", "ms-settings:network-wifi", "wifi wi-fi вайфай мережа інтернет бездротова" },
            new[] { "Мережа та інтернет", "ms-settings:network", "мережа інтернет ethernet network" },
            new[] { "VPN", "ms-settings:network-vpn", "vpn впн" },
            new[] { "Режим польоту", "ms-settings:network-airplanemode", "польоту літак airplane" },
            new[] { "Проксі", "ms-settings:network-proxy", "проксі proxy" },
            new[] { "Bluetooth і пристрої", "ms-settings:bluetooth", "bluetooth блютуз пристрої навушники миша devices" },
            new[] { "Принтери й сканери", "ms-settings:printers", "принтер сканер друк printer" },
            new[] { "Миша", "ms-settings:mousetouchpad", "миша курсор mouse" },
            new[] { "Сенсорна панель", "ms-settings:devices-touchpad", "тачпад сенсорна touchpad жести" },
            new[] { "Звук", "ms-settings:sound", "звук гучність мікрофон динаміки sound audio" },
            new[] { "Дисплей", "ms-settings:display", "дисплей екран яскравість роздільна масштаб монітор display" },
            new[] { "Нічне світло", "ms-settings:nightlight", "нічне світло синє night light" },
            new[] { "Тло робочого столу", "ms-settings:personalization-background", "шпалери тло фон wallpaper background" },
            new[] { "Кольори", "ms-settings:colors", "колір кольори темна тема акцент colors dark" },
            new[] { "Екран блокування", "ms-settings:lockscreen", "блокування lock screen заставка" },
            new[] { "Шрифти", "ms-settings:fonts", "шрифт fonts" },
            new[] { "Програми й компоненти", "ms-settings:appsfeatures", "програми видалити встановлені apps uninstall" },
            new[] { "Програми за замовчуванням", "ms-settings:defaultapps", "замовчуванням браузер default apps" },
            new[] { "Автозавантаження", "ms-settings:startupapps", "автозапуск автозавантаження startup" },
            new[] { "Обліковий запис", "ms-settings:yourinfo", "обліковий запис акаунт профіль account" },
            new[] { "Параметри входу", "ms-settings:signinoptions", "вхід пароль pin пін hello sign in" },
            new[] { "Дата й час", "ms-settings:dateandtime", "дата час годинник часовий пояс time" },
            new[] { "Мова й регіон", "ms-settings:regionlanguage", "мова розкладка регіон клавіатура language" },
            new[] { "Живлення й батарея", "ms-settings:powersleep", "живлення батарея сон заряд power battery sleep" },
            new[] { "Сховище", "ms-settings:storagesense", "сховище диск пам'ять місце storage" },
            new[] { "Сповіщення", "ms-settings:notifications", "сповіщення не турбувати notifications focus" },
            new[] { "Оновлення Windows", "ms-settings:windowsupdate", "оновлення windows update" },
            new[] { "Безпека Windows", "windowsdefender:", "безпека антивірус захисник defender security" },
            new[] { "Конфіденційність", "ms-settings:privacy", "конфіденційність камера мікрофон доступ privacy" },
            new[] { "Ігри", "ms-settings:gaming-gamemode", "ігри ігровий режим game" },
            new[] { "Спеціальні можливості", "ms-settings:easeofaccess", "спеціальні можливості екранний диктор accessibility" },
            new[] { "Про систему", "ms-settings:about", "про систему ім'я пк характеристики about" },
            new[] { "Відновлення", "ms-settings:recovery", "відновлення скинути recovery reset" },
            new[] { "Активація", "ms-settings:activation", "активація ключ activation" },
            new[] { "Панель керування", "control", "панель керування control panel" },
            new[] { "Диспетчер завдань", "taskmgr", "диспетчер завдань процеси task manager" },
            new[] { "Диспетчер пристроїв", "devmgmt.msc", "диспетчер пристроїв драйвери device manager" },
        };
        public static IEnumerable<string[]> MatchSettings(string q) {
            q = q.ToLowerInvariant();
            return SETTINGS.Where(x => x[0].ToLowerInvariant().Contains(q) || x[2].Split(' ').Any(w => w.StartsWith(q))).Take(5);
        }

        // ---------- commands: timer, scheduled shutdown, close an app, theme
        public class Cmd { public string Kind, Text, Name, N; public double Ms; public int Sec, Glyph; }
        public static Cmd Command(string q) {
            string s = q.Trim().ToLowerInvariant();
            var m = Regex.Match(s, @"^(?:таймер|timer|нагадай|нагадування)\s+(?:через\s+)?(\d+(?:[.,]\d+)?)\s*(с|сек|секунд|s|хв|хвилин|хвилини|min|m|год|годин|години|h)?\s*(.*)$");
            if (m.Success) {
                double n = double.Parse(m.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture); string u = m.Groups[2].Success && m.Groups[2].Value != "" ? m.Groups[2].Value : "хв";
                bool sec = Regex.IsMatch(u, "^(с|сек|секунд|s)$"), hr = Regex.IsMatch(u, "^(год|годин|години|h)$");
                string rest = m.Groups[3].Value; string t = q.Trim();
                return new Cmd { Kind = "timer", Ms = sec ? n * 1e3 : hr ? n * 3600e3 : n * 60e3, Text = rest.Length > 0 ? t.Substring(t.Length - rest.Length) : "Таймер", N = "Таймер на " + Fmt(n) + " " + (sec ? "с" : hr ? "год" : "хв"), Glyph = 0xF13AB };
            }
            m = Regex.Match(s, @"^(?:вимкни|вимкнути|вимкнення|shutdown)\s+(?:о|об|в|at)\s+(\d{1,2})(?:[:.](\d{2}))?$");
            if (m.Success) {
                int hh = int.Parse(m.Groups[1].Value), mm = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 0;
                if (hh > 23 || mm > 59) return null;
                DateTime d = DateTime.Today.AddHours(hh).AddMinutes(mm); if (d <= DateTime.Now) d = d.AddDays(1);
                return new Cmd { Kind = "shutdown", Sec = (int)Math.Round((d - DateTime.Now).TotalSeconds), N = "Вимкнути комп'ютер о " + d.ToString("HH:mm"), Glyph = 0xF0425 };
            }
            m = Regex.Match(s, @"^(?:вимкни|вимкнути|shutdown)\s+через\s+(\d+)\s*(хв|хвилин|min|год|годин|h)?$");
            if (m.Success) {
                bool hr = Regex.IsMatch(m.Groups[2].Value, "^(год|годин|h)$");
                return new Cmd { Kind = "shutdown", Sec = int.Parse(m.Groups[1].Value) * (hr ? 3600 : 60), N = "Вимкнути комп'ютер через " + m.Groups[1].Value + " " + (hr ? "год" : "хв"), Glyph = 0xF0425 };
            }
            if (Regex.IsMatch(s, @"^(скасуй|скасувати|відміни)\s+(вимкнення|shutdown)") || s == "shutdown -a") return new Cmd { Kind = "abort", N = "Скасувати заплановане вимкнення", Glyph = 0xF0156 };
            m = Regex.Match(s, @"^(?:закрий|закрити|close|kill)\s+(.{2,})$");
            if (m.Success) return new Cmd { Kind = "close", Name = m.Groups[1].Value.Trim(), N = "Закрити «" + m.Groups[1].Value.Trim() + "»", Glyph = 0xF0156 };
            m = Regex.Match(s, @"^(?:тема|theme)\s+(.+)$");
            if (m.Success) return new Cmd { Kind = "theme", Name = m.Groups[1].Value.Trim(), N = "Тема «" + m.Groups[1].Value.Trim() + "»", Glyph = 0xF03D8 };
            return null;
        }
        public static int FileGlyph(string n) {
            string e = (n.Contains('.') ? n.Split('.').Last() : "").ToLowerInvariant();
            if (Regex.IsMatch(e, "^(png|jpe?g|gif|webp|bmp|svg|heic)$")) return 0xF021F;
            if (Regex.IsMatch(e, "^(mp4|mkv|avi|mov|webm)$")) return 0xF022B;
            if (Regex.IsMatch(e, "^(mp3|flac|wav|ogg|m4a)$")) return 0xF0223;
            if (Regex.IsMatch(e, "^(zip|rar|7z|tar|gz)$")) return 0xF05C4;
            if (e == "pdf") return 0xF0226;
            if (Regex.IsMatch(e, "^(docx?|odt|rtf|txt|md)$")) return 0xF0219;
            if (Regex.IsMatch(e, "^(xlsx?|csv|ods)$")) return 0xF021B;
            if (Regex.IsMatch(e, "^(js|ts|py|cs|ps1|html|css|json|kt|java|c|cpp|rs|go)$")) return 0xF022E;
            return 0xF0214;
        }
    }

    // ---------------------------------------------------------------- the menu window
    class MBtn { public string Text; public bool Alt, Busy, Done; public Action<MBtn> Do; public RectangleF R; }
    class MItem {
        public string Kind, Text, Sub, FilePath; public int Glyph; public DockApp App; public bool Big, Wait, Star;
        public Action Run, Alt; public RectangleF R; public List<MBtn> Btns;
    }
    class MPop { public string Act, Text; public int Glyph; public bool Confirm; public RectangleF R; }

    class MenuForm : Form {
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int s);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

        Theme th = new Theme(); float s = 1f; FontFamily ff; int stateSeen = -1;
        string cText = "#f5e6ea";
        readonly TextBox q = new TextBox();
        List<DockApp> apps = new List<DockApp>(); Dictionary<string, DockApp> byId = new Dictionary<string, DockApp>(StringComparer.OrdinalIgnoreCase);
        DateTime appsStamp; bool appsRefreshing; List<string> pins = new List<string>(); DateTime pinsLocal; bool filesDefault;
        readonly List<MItem> items = new List<MItem>(); List<MItem> runnable = new List<MItem>();
        int sel = 0; float scroll = 0, contentH = 0; MItem hoverItem; MBtn hoverBtn; string hoverFoot; Point mouse;
        string page = "main"; public long ClosedAt; bool closing;
        readonly Dictionary<string, List<string[]>> fileCache = new Dictionary<string, List<string[]>>();
        readonly System.Windows.Forms.Timer fileTimer = new System.Windows.Forms.Timer { Interval = 250 };
        string copied; string popOpen; MPop popArm; readonly List<MPop> pops = new List<MPop>();
        readonly ToolTip tip = new ToolTip { InitialDelay = 300, ReshowDelay = 100, ShowAlways = true }; string tipShown = "";
        // store
        List<string> storeHave; Dictionary<string, object> games; bool gamesLoading;

        const float LW = 428, LH = 588, Pad = 14;
        float P(float v) { return v * s; }

        public MenuForm() {
            Text = "valo menu"; FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; TopMost = true;
            KeyPreview = true; DoubleBuffered = true; AutoScaleMode = AutoScaleMode.None;
            foreach (string n in new[] { "JetBrainsMono Nerd Font", "JetBrainsMono NF", "JetBrainsMonoNL Nerd Font", "Consolas" }) { try { ff = new FontFamily(n); break; } catch { } }
            q.BorderStyle = BorderStyle.None; q.Font = new Font("Segoe UI", 11f); Controls.Add(q);
            q.TextChanged += delegate { sel = 0; scroll = 0; copied = null; Build(); };
            q.KeyDown += OnSearchKey;
            fileTimer.Tick += delegate { fileTimer.Stop(); SearchFiles(q.Text.Trim().ToLowerInvariant()); };
            var t = new System.Windows.Forms.Timer { Interval = 1000 };
            t.Tick += delegate {
                if (LoadState(false) | LoadApps()) { ApplyTheme(); Build(); }
                else if (Visible) Invalidate(new Rectangle(0, 0, Width, (int)P(60)));   // the clock
            };
            t.Start();
        }
        protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ExStyle |= 0x80 | 0x8; return cp; } }   // TOOLWINDOW | TOPMOST
        protected override void OnLoad(EventArgs e) {
            base.OnLoad(e);
            using (Graphics g = CreateGraphics()) s = g.DpiX / 96f;
            LoadState(true); LoadApps(); ApplyTheme();
        }
        protected override void WndProc(ref Message m) {
            if (m.Msg == 0x112 && ((long)m.WParam & 0xFFF0) == 0xF020) return;   // SC_MINIMIZE: never
            base.WndProc(ref m);
        }
        protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); if (Visible && !closing && !CtxMenu.Open) Close2(); }
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        // ---------- right click: a small window with the actions for an app / a file
        void Ctx(MItem it, Point at) {
            var l = new List<CtxItem>();
            if (it.App != null) {
                var a = it.App; bool pinned = IsPinned(a);
                l.Add(new CtxItem { Header = true, Text = a.N });
                l.Add(new CtxItem { Glyph = 0xF040A, Text = "Відкрити", Do = () => Launch(a) });
                l.Add(new CtxItem { Glyph = pinned ? 0xF0404 : 0xF0403, Text = pinned ? "Відкріпити від панелі" : "Закріпити на панелі", Do = () => TogglePin(a) });
                string t = a.T;
                if (!string.IsNullOrEmpty(t) && File.Exists(t)) {
                    l.Add(new CtxItem { Glyph = 0xF024B, Text = "Розташування файлу", Do = () => Reveal(t) });
                    if (t.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) l.Add(new CtxItem { Glyph = 0xF0498, Text = "Запустити від імені адміністратора", Do = () => { try { Process.Start(new ProcessStartInfo(t) { UseShellExecute = true, Verb = "runas" }); } catch { } Close2(); } });
                }
                l.Add(CtxItem.Separator());
                l.Add(new CtxItem { Glyph = 0xF01B4, Text = "Видалити програму…", Sub = "Параметри Windows → Програми", Do = () => OpenTarget("ms-settings:appsfeatures") });
            } else if (it.FilePath != null) {
                string p = it.FilePath;
                l.Add(new CtxItem { Header = true, Text = Path.GetFileName(p) });
                l.Add(new CtxItem { Glyph = 0xF040A, Text = "Відкрити", Do = () => OpenTarget(p) });
                l.Add(new CtxItem { Glyph = 0xF024B, Text = "Показати в папці", Do = () => Reveal(p) });
                l.Add(new CtxItem { Glyph = 0xF018F, Text = "Копіювати шлях", Do = () => Copy(p) });
            } else { if (it.Alt != null) it.Alt(); return; }
            CtxMenu.ShowAt(PointToScreen(at), l, false, () => {
                if (!Visible) return;
                if (CtxMenu.LastChosen || GetForegroundWindow() == Handle) { Activate(); if (page == "main") q.Focus(); Invalidate(); }
                else Close2();
            });
        }
        protected override void OnFormClosing(FormClosingEventArgs e) { if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Close2(); } base.OnFormClosing(e); }

        // ---------- show / hide
        public void Toggle(string want) {
            if (Visible) { if (want != page) { ShowPage(want); return; } Close2(); return; }
            if (Environment.TickCount - ClosedAt < 350) return;   // the click that closed us (focus moved to the bar logo)
            Open(want);
        }
        void Open(string want) {
            LoadState(false); ApplyTheme();
            q.Text = ""; sel = 0; scroll = 0; popOpen = null; popArm = null; page = want;
            Place();
            Build(); Show();
            keybd_event(0x12, 0, 0, UIntPtr.Zero); keybd_event(0x12, 0, 2, UIntPtr.Zero);   // Alt: lets a background process take the foreground
            SetForegroundWindow(Handle); Activate();
            if (page == "main") q.Focus();
            if (page == "store") LoadStore();
            RefreshAppsIfStale();
        }
        // from the overview: typing there continues here
        public void Search(string t) {
            if (!Visible) Open("main"); else if (page != "main") ShowPage("main");
            q.Text = t; q.SelectionStart = t.Length; q.Focus();
        }
        public void Close2() {
            if (!Visible) return;
            closing = true; Hide(); closing = false; ClosedAt = Environment.TickCount; popOpen = null; tip.Hide(this); tipShown = "";
        }
        void Place() {
            using (Graphics g = CreateGraphics()) s = g.DpiX / 96f;
            int w = (int)Math.Round(P(LW)), h = (int)Math.Round(P(LH));
            IntPtr bar = W.FindWindowEx(IntPtr.Zero, IntPtr.Zero, null, "valo bar");
            W.RECT b; Rectangle scr = Screen.PrimaryScreen.Bounds;
            if (bar == IntPtr.Zero || !W.GetWindowRect(bar, out b)) { b = new W.RECT { L = scr.Left, T = scr.Top, R = scr.Right, B = scr.Top + (int)P(40) }; }
            int x = b.L + (th.Sticky ? 0 : (int)P(18)), y = b.B + (th.Sticky ? 0 : (int)P(8));
            Bounds = new Rectangle(x, y, w, h);
            int round = th.Sticky ? 1 : 2; try { DwmSetWindowAttribute(Handle, 33, ref round, 4); } catch { }
        }
        void ShowPage(string p) {
            page = p; popOpen = null; scroll = 0; sel = 0;
            if (p == "store") LoadStore();
            Build();
            if (p == "main") q.Focus(); else Focus();
        }

        // ---------- data
        bool LoadState(bool force) {
            if (!BarState.Changed(ref stateSeen) && !force) return false;
            th = Theme.FromState();
            cText = BarState.Str("vars", "text") ?? cText;
            filesDefault = BarState.Bool("filesDefault");
            if ((DateTime.Now - pinsLocal).TotalSeconds > 3) {
                var p = BarState.Get("pins") as ArrayList;
                pins = p == null ? new List<string>() : p.Cast<object>().Select(o => Convert.ToString(o)).ToList();
            }
            return true;
        }
        void ApplyTheme() {
            BackColor = Opaque(th.Solid);
            q.BackColor = Opaque(Theme.Mix(th.Solid, Color.FromArgb(255, th.Chip), th.Chip.A / 255f));
            q.ForeColor = Opaque(th.Text);
            Layout2();
        }
        static Color Opaque(Color c) { return Color.FromArgb(255, c.R, c.G, c.B); }
        void Layout2() {
            float sh = P(38), sy = P(62);
            q.Visible = page == "main";
            int th2 = q.PreferredHeight;
            q.SetBounds((int)(P(Pad) + P(38)), (int)(sy + (sh - th2) / 2), (int)(Width - P(Pad) * 2 - P(50)), th2);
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
                    if (a.Id != null && !string.IsNullOrEmpty(a.N)) na.Add(a);
                }
                var cmp = StringComparer.Create(Smart.UK, true);
                apps = na.OrderBy(a => a.N, cmp).ToList();
                byId = new Dictionary<string, DockApp>(StringComparer.OrdinalIgnoreCase); foreach (var a in apps) byId[a.Id] = a;
                return true;
            } catch (Exception e) { Log.Write("menu apps: " + e.Message); return false; }
        }
        void RefreshAppsIfStale() {
            string f = Path.Combine(Paths.Data, "apps.json");
            if (appsRefreshing || (File.Exists(f) && (DateTime.UtcNow - File.GetLastWriteTimeUtc(f)).TotalMinutes < 10)) return;
            appsRefreshing = true;
            RunPs("valo-apps.ps1", "", _ => { appsRefreshing = false; if (LoadApps()) Build(); });
        }
        static string S(Dictionary<string, object> d, string k) { object o; return d != null && d.TryGetValue(k, out o) && o != null ? Convert.ToString(o, CultureInfo.InvariantCulture) : null; }
        static Image Png(string b64) { try { using (var ms = new MemoryStream(Convert.FromBase64String(b64))) return new Bitmap(Image.FromStream(ms)); } catch { return null; } }

        // run a pack script hidden; done(stdout) on the UI thread
        void RunPs(string file, string args, Action<string> done) {
            ThreadPool.QueueUserWorkItem(_ => {
                string o = "";
                try {
                    var si = new ProcessStartInfo("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + Path.Combine(Paths.Pack, file) + "\" " + args) {
                        UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = new UTF8Encoding(false) };
                    using (var p = Process.Start(si)) { o = p.StandardOutput.ReadToEnd(); p.WaitForExit(); }
                } catch (Exception e) { Log.Write("menu ps " + file + ": " + e.Message); }
                try { if (IsHandleCreated) BeginInvoke((Action)(() => done(o.Trim()))); } catch { }
            });
        }
        static string Arg(string v) { return "\"" + (v ?? "").Replace("\"", "\\\"") + "\""; }
        static object Json(string s) { try { return new JavaScriptSerializer { MaxJsonLength = 16 << 20 }.DeserializeObject(s); } catch { return null; } }

        // ---------- actions
        void Launch(DockApp a) {
            try {
                string files = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\files-stable.exe");
                if (a.Id == "Microsoft.Windows.Explorer" && filesDefault && File.Exists(files)) Process.Start(files);
                else Process.Start("explorer.exe", "shell:AppsFolder\\" + a.Id);
            } catch (Exception e) { Log.Write("menu launch: " + e.Message); }
            Close2();
        }
        void TogglePin(DockApp a) {
            var p = new List<string>(pins);
            if (p.Any(x => string.Equals(x, a.Id, StringComparison.OrdinalIgnoreCase))) p.RemoveAll(x => string.Equals(x, a.Id, StringComparison.OrdinalIgnoreCase));
            else { p.Add(a.Id); if (p.Count > 15) p = p.Take(15).ToList(); }
            pins = p; pinsLocal = DateTime.Now;
            Bridge.Send("pins", new JavaScriptSerializer().Serialize(p));
            Build();
        }
        void OpenTarget(string t) {
            try {
                if (Regex.IsMatch(t, "^(ms-settings:|windowsdefender:|https?:)") || Regex.IsMatch(t, @"^[A-Za-z]:\\")) Process.Start("explorer.exe", "\"" + t + "\"");
                else Process.Start(new ProcessStartInfo(t) { UseShellExecute = true });
            } catch (Exception e) { Log.Write("menu open: " + e.Message); }
            Close2();
        }
        void Reveal(string p) {
            try {
                string files = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\files-stable.exe");
                if (filesDefault && File.Exists(files)) Process.Start(files, "-select \"" + p + "\"");
                else Process.Start("explorer.exe", "/select,\"" + p + "\"");
            } catch { }
            Close2();
        }
        void Copy(string text) {
            try { Clipboard.SetText(text); } catch { }
            copied = "Скопійовано: " + text; Invalidate();
            var t = new System.Windows.Forms.Timer { Interval = 500 }; t.Tick += delegate { t.Stop(); t.Dispose(); Close2(); }; t.Start();
        }
        void RunCommand(Smart.Cmd c) {
            try {
                if (c.Kind == "timer") {
                    long at = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
                    Bridge.Send("reminder", new JavaScriptSerializer().Serialize(new Dictionary<string, object> { { "id", at }, { "text", string.IsNullOrEmpty(c.Text) ? "Таймер" : c.Text }, { "at", at + (long)c.Ms } }));
                } else if (c.Kind == "shutdown") Process.Start(new ProcessStartInfo("shutdown.exe", "/s /t " + c.Sec) { CreateNoWindow = true, UseShellExecute = false });
                else if (c.Kind == "abort") Process.Start(new ProcessStartInfo("shutdown.exe", "/a") { CreateNoWindow = true, UseShellExecute = false });
                else if (c.Kind == "close") Bridge.Ps("valo-cmd.ps1", "-Close " + Arg(c.Name));
                else if (c.Kind == "theme") Bridge.Send("theme", c.Name);
            } catch (Exception e) { Log.Write("menu cmd: " + e.Message); }
            Close2();
        }
        void Power(string act) {
            try {
                Func<string, string, ProcessStartInfo> P2 = (f, a) => new ProcessStartInfo(f, a) { CreateNoWindow = true, UseShellExecute = false };
                switch (act) {
                    case "store": if (page == "store") ShowPage("main"); else ShowPage("store"); return;
                    case "panel": Close2(); ValoSettings.Show("look"); return;
                    case "health": Close2(); Bridge.Send("menuHealth", null); return;
                    case "update": Close2(); ValoSettings.Show("about"); return;
                    case "console": Close2(); if (!ValoConsole.Toggle()) Bridge.Send("console", null); return;
                    case "settings": Bridge.Open("ms-settings:"); break;
                    case "lock": Process.Start(P2("rundll32.exe", "user32.dll,LockWorkStation")); break;
                    case "logout": Process.Start(P2("shutdown.exe", "/l")); break;
                    case "sleep": Process.Start(P2("rundll32.exe", "powrprof.dll,SetSuspendState 0,1,0")); break;
                    case "restart": Process.Start(P2("shutdown.exe", "/r /t 0")); break;
                    case "shutdown": Process.Start(P2("shutdown.exe", "/s /t 0")); break;
                }
            } catch (Exception e) { Log.Write("menu power: " + e.Message); }
            Close2();
        }

        // ---------- the list (main page: pins + all apps, or search results; store page)
        void Build() {
            items.Clear(); runnable = new List<MItem>();
            if (page == "store") BuildStore();
            else {
                string raw = q.Text.Trim(), ql = raw.ToLowerInvariant();
                if (ql.Length == 0) BuildHome(); else BuildSearch(raw, ql);
            }
            sel = Math.Max(0, Math.Min(sel, runnable.Count - 1));
            Layout2(); Invalidate();
        }
        void Add(string kind, string text) { items.Add(new MItem { Kind = kind, Text = text }); }
        void BuildHome() {
            var pinned = pins.Select(id => { DockApp a; return byId.TryGetValue(id, out a) ? a : null; }).Where(a => a != null).ToList();
            if (pinned.Count > 0) {
                Add("head", "Закріплені");
                foreach (var a in pinned) { var a2 = a; items.Add(new MItem { Kind = "pin", App = a, Text = a.N, Run = () => Launch(a2), Alt = () => TogglePin(a2) }); }
            }
            Add("head", "Усі програми");
            if (apps.Count == 0) { Add("note", "Завантаження…"); return; }
            string last = "";
            foreach (var a in apps) {
                string L = a.N.Substring(0, 1).ToUpper(Smart.UK);
                if (L != last) { last = L; Add("letter", L); }
                var a2 = a; items.Add(new MItem { Kind = "row", App = a, Text = a.N, Star = IsPinned(a), Run = () => Launch(a2), Alt = () => TogglePin(a2) });
            }
        }
        bool IsPinned(DockApp a) { return pins.Any(x => string.Equals(x, a.Id, StringComparison.OrdinalIgnoreCase)); }
        void Sec(ref string cur, string sec) { if (cur != sec) { cur = sec; Add("letter", sec); } }
        void R(string sec, ref string cur, MItem it) { Sec(ref cur, sec); it.Kind = "row"; items.Add(it); if (it.Run != null) runnable.Add(it); }
        void BuildSearch(string raw, string ql) {
            string cur = "";
            double v; string txt;
            if (Smart.Calc(raw, out v)) { double v2 = v; R("Калькулятор", ref cur, new MItem { Big = true, Text = "= " + Smart.Fmt(v), Sub = "Enter — скопіювати", Glyph = 0xF00EC, Run = () => Copy(Math.Round(v2, 10).ToString(CultureInfo.InvariantCulture).Replace('.', ',')) }); }
            if (Smart.Units(raw, out v, out txt)) { double v2 = v; R("Одиниці", ref cur, new MItem { Big = true, Text = txt, Sub = "Enter — скопіювати", Glyph = 0xF0E25, Run = () => Copy(Smart.Fmt(v2)) }); }
            var cmd = Smart.Command(raw);
            if (cmd != null) {
                string sub = cmd.Kind == "timer" ? "«" + cmd.Text + "» · сповіщення в центрі керування" : cmd.Kind == "shutdown" ? "Enter — запланувати (скасувати: «скасуй вимкнення»)"
                    : cmd.Kind == "close" ? "закриє вікна цієї програми" : cmd.Kind == "theme" ? "Enter — змінити тему" : "Enter — виконати";
                R("Команда", ref cur, new MItem { Big = true, Text = cmd.N, Sub = sub, Glyph = cmd.Glyph, Run = () => RunCommand(cmd) });
            }
            double amt; string from, to;
            if (Smart.Currency(raw, out amt, out from, out to)) {
                var rt = Smart.Rates(() => { try { BeginInvoke((Action)Build); } catch { } });
                if (rt != null) foreach (var kv in Smart.Convert2(amt, from, to, rt)) { double v2 = kv.Key; R("Валюта", ref cur, new MItem { Big = true, Text = kv.Value, Sub = "курс open.er-api.com · Enter — скопіювати", Glyph = 0xF01C1, Run = () => Copy(Smart.Fmt(v2, 2)) }); }
                else R("Валюта", ref cur, new MItem { Text = "Завантажую курси…", Glyph = 0xF01C1, Wait = true });
            }
            foreach (var a in apps.Where(x => x.N.ToLowerInvariant().Contains(ql)).OrderBy(x => x.N.ToLowerInvariant().StartsWith(ql) ? 0 : 1).Take(8)) {
                var a2 = a; R("Програми", ref cur, new MItem { App = a, Text = a.N, Star = IsPinned(a), Run = () => Launch(a2), Alt = () => TogglePin(a2) });
            }
            foreach (var st in Smart.MatchSettings(ql)) { string target = st[1]; R("Налаштування", ref cur, new MItem { Text = st[0], Sub = "налаштування Windows", Glyph = 0xF0493, Run = () => OpenTarget(target) }); }
            if (ql.Length >= 2) {
                List<string[]> fr;
                if (fileCache.TryGetValue(ql, out fr)) {
                    foreach (var f in fr) { string p = f[1]; R("Файли", ref cur, new MItem { FilePath = f[1], Text = f[0], Sub = f[1], Glyph = f[2] == "1" ? 0xF024B : Smart.FileGlyph(f[0]), Run = () => OpenTarget(p), Alt = () => Reveal(p) }); }
                } else { R("Файли", ref cur, new MItem { Text = "Шукаю файли…", Glyph = 0xF0349, Wait = true }); fileTimer.Stop(); fileTimer.Start(); }
            }
            R("Інтернет", ref cur, new MItem { Text = "Шукати «" + raw + "» в інтернеті", Glyph = 0xF059F, Run = () => OpenTarget("https://www.google.com/search?q=" + Uri.EscapeDataString(raw)) });
        }
        void SearchFiles(string ql) {
            if (ql.Length < 2 || fileCache.ContainsKey(ql)) return;
            RunPs("valo-search.ps1", "-Q " + Arg(ql), o => {
                var res = new List<string[]>();
                object j = Json(string.IsNullOrEmpty(o) ? "[]" : o);
                IEnumerable list = j as object[] ?? (j is Dictionary<string, object> ? new object[] { j } : new object[0]);
                foreach (object x in list) { var d = x as Dictionary<string, object>; if (d == null) continue; res.Add(new[] { S(d, "n") ?? "", S(d, "p") ?? "", d.ContainsKey("d") && d["d"] is bool && (bool)d["d"] ? "1" : "0" }); }
                fileCache[ql] = res;
                if (fileCache.Count > 60) fileCache.Remove(fileCache.Keys.First());
                if (q.Text.Trim().ToLowerInvariant() == ql) Build();
            });
        }

        // ---------- store
        static readonly object[][] STORE = {
            new object[] { "Рекомендує valo.os", new[] { new[] { "valo Link", "valo.Link", "телефон разом з ПК: файли, буфер, сповіщення, пошук телефона" }, new[] { "Files", "FilesCommunity.Files", "провідник з вкладками й двома панелями" }, new[] { "QuickLook", "QL-Win.QuickLook", "перегляд файлу пробілом" }, new[] { "NanaZip", "M2Team.NanaZip", "архіви, сучасний 7-Zip" }, new[] { "Windhawk", "RamenSoftware.Windhawk", "доробки Windows: меню, анімації, панелі" } } },
            new object[] { "Браузери", new[] { new[] { "Firefox", "Mozilla.Firefox", "вільний браузер" }, new[] { "Google Chrome", "Google.Chrome", "браузер Google" }, new[] { "Brave", "Brave.Brave", "браузер без реклами" } } },
            new object[] { "Спілкування", new[] { new[] { "Telegram", "Telegram.TelegramDesktop", "месенджер" }, new[] { "Discord", "Discord.Discord", "голос і чати" }, new[] { "Signal", "OpenWhisperSystems.Signal", "приватний месенджер" }, new[] { "Zoom", "Zoom.Zoom", "відеозустрічі" } } },
            new object[] { "Медіа й творчість", new[] { new[] { "Spotify", "Spotify.Spotify", "музика" }, new[] { "VLC", "VideoLAN.VLC", "усі відео й аудіо" }, new[] { "OBS Studio", "OBSProject.OBSStudio", "запис і стріми" }, new[] { "GIMP", "GIMP.GIMP", "редактор фото" }, new[] { "Krita", "KDE.Krita", "малювання" } } },
            new object[] { "Робота", new[] { new[] { "Obsidian", "Obsidian.Obsidian", "нотатки й знання" }, new[] { "LibreOffice", "TheDocumentFoundation.LibreOffice", "офісний пакет" }, new[] { "Notion", "Notion.Notion", "нотатки й проєкти" } } },
            new object[] { "Розробка", new[] { new[] { "VS Code", "Microsoft.VisualStudioCode", "редактор коду" }, new[] { "Git", "Git.Git", "контроль версій" }, new[] { "GitHub CLI", "GitHub.cli", "потрібен для синхронізації" }, new[] { "Node.js LTS", "OpenJS.NodeJS.LTS", "JavaScript" }, new[] { "Python 3.12", "Python.Python.3.12", "Python" } } },
            new object[] { "Утиліти", new[] { new[] { "PowerToys", "Microsoft.PowerToys", "корисні інструменти Microsoft" }, new[] { "Everything", "voidtools.Everything", "миттєвий пошук файлів" }, new[] { "ShareX", "ShareX.ShareX", "знімки й запис екрана" }, new[] { "7-Zip", "7zip.7zip", "архіви" }, new[] { "FFmpeg", "Gyan.FFmpeg", "потрібен для запису екрана" }, new[] { "Lively Wallpaper", "rocksdanister.LivelyWallpaper", "живі шпалери valo" } } },
            new object[] { "Ігрові магазини", new[] { new[] { "Steam", "Valve.Steam", "ігри" }, new[] { "Epic Games", "EpicGames.EpicGamesLauncher", "ігри" }, new[] { "GOG Galaxy", "GOG.Galaxy", "ігри без DRM" }, new[] { "EA app", "ElectronicArts.EADesktop", "ігри EA" }, new[] { "Ubisoft Connect", "Ubisoft.Connect", "ігри Ubisoft" }, new[] { "Battle.net", "Blizzard.BattleNet", "ігри Blizzard" }, new[] { "Playnite", "Playnite.Playnite", "усі ігри з усіх магазинів в одному місці" } } },
            new object[] { "Гра з друзями", new[] { new[] { "Radmin VPN", "Famatech.RadminVPN", "спільна локальна мережа для гри з друзями" }, new[] { "ZeroTier", "ZeroTier.ZeroTierOne", "віртуальна мережа, як Radmin VPN" }, new[] { "Parsec", "Parsec.Parsec", "гра на чужому ПК через інтернет" } } },
            new object[] { "Для геймера", new[] { new[] { "MSI Afterburner", "Guru3D.Afterburner", "FPS, температура й розгін відеокарти" } } },
        };
        void LoadStore() {
            if (!gamesLoading) {
                gamesLoading = true;
                RunPs("valo-games.ps1", "-List", o => { gamesLoading = false; games = Json(o) as Dictionary<string, object> ?? new Dictionary<string, object>(); if (page == "store") Build(); });
            }
            if (storeHave != null) return;
            string ids = string.Join(",", STORE.SelectMany(c => ((string[][])c[1]).Select(x => x[1])));
            RunPs("valo-store.ps1", "-List " + ids, o => {
                var d = Json(o) as Dictionary<string, object>; var l = d == null ? null : d.ContainsKey("installed") ? d["installed"] as object[] : null;
                storeHave = l == null ? new List<string>() : l.Select(x => Convert.ToString(x)).ToList();
                if (page == "store") Build();
            });
        }
        static List<string> Strs(object o) { var a = o as object[]; return a == null ? new List<string>() : a.Select(x => Convert.ToString(x)).ToList(); }
        void BuildStore() {
            Add("hint", "Добірка перевірених програм. Встановлення через winget; деякі програми попросять дозвіл Windows.");
            Add("letter", "Ігри valo");
            if (games == null) Add("note", "…");
            else {
                var gl = games.ContainsKey("games") ? games["games"] as object[] : null; var inst = Strs(games.ContainsKey("installed") ? games["installed"] : null);
                if (gl == null || gl.Length == 0) Add("note", "Поки порожньо або немає інтернету");
                else foreach (object o in gl) {
                    var g = o as Dictionary<string, object>; if (g == null) continue;
                    string id = S(g, "id"), kind = S(g, "kind") ?? ""; bool have = inst.Contains(id);
                    double size = 0; try { size = Convert.ToDouble(g.ContainsKey("size") ? g["size"] : 0, CultureInfo.InvariantCulture); } catch { }
                    string meta = string.Join(" · ", new[] { S(g, "by"), S(g, "version") != null && kind != "link" ? "v" + S(g, "version") : null, size > 0 ? Mb(size) : null }.Where(x => !string.IsNullOrEmpty(x)));
                    var it = new MItem { Kind = "store", Text = S(g, "name") ?? id, Sub = meta + (string.IsNullOrEmpty(S(g, "desc")) ? "" : (meta.Length > 0 ? " — " : "") + S(g, "desc")), Btns = new List<MBtn>() };
                    Func<string, string, MBtn> gb = (text, arg) => new MBtn { Text = text, Do = b => GameDo(b, arg, id) };
                    if (kind == "link") it.Btns.Add(gb("Сайт гри", "-Site"));
                    else if (have && kind != "installer") it.Btns.Add(gb("Грати", "-Play"));
                    else if (!have) it.Btns.Add(gb("Завантажити", "-Install"));
                    if (g.ContainsKey("torrent") && g["torrent"] != null && !have) { var b = gb("Торент", "-Torrent"); b.Alt = true; it.Btns.Add(b); }
                    if (g.ContainsKey("site") && g["site"] != null && kind != "link") { var b = gb("Сайт", "-Site"); b.Alt = true; it.Btns.Add(b); }
                    if (have) { var b = gb(kind == "installer" ? "Видалити…" : "Видалити", "-Remove"); b.Alt = true; it.Btns.Add(b); }
                    items.Add(it);
                }
            }
            foreach (var c in STORE) {
                Add("letter", (string)c[0]);
                foreach (var x in (string[][])c[1]) {
                    string id = x[1]; bool have = storeHave != null && storeHave.Contains(id);
                    var it = new MItem { Kind = "store", Text = x[0], Sub = x[2], Btns = new List<MBtn>() };
                    var b = new MBtn { Text = have ? "Встановлено" : storeHave != null ? "Встановити" : "…", Done = have };
                    if (have && id == "valo.Link") { b.Text = "Видалити"; b.Done = false; b.Do = bb => StoreDo(bb, "-Remove", id); }   // valo's own component: removable here
                    else if (!have && storeHave != null) b.Do = bb => StoreDo(bb, "-Install", id);
                    it.Btns.Add(b); items.Add(it);
                }
            }
        }
        static string Mb(double n) { return n >= 1073741824 ? (n / 1073741824).ToString("0.0", Smart.UK) + " ГБ" : Math.Max(1, Math.Round(n / 1048576)) + " МБ"; }
        void StoreDo(MBtn b, string verb, string id) {
            b.Busy = true; b.Text = verb == "-Remove" ? "Видаляю…" : "Встановлюю…"; Invalidate();
            RunPs("valo-store.ps1", verb + " " + Arg(id), o => {
                var d = Json(o) as Dictionary<string, object>; bool ok = d != null && d.ContainsKey("ok") && d["ok"] is bool && (bool)d["ok"];
                b.Busy = false;
                if (ok) {
                    if (verb == "-Remove") storeHave.Remove(id); else { storeHave.Add(id); appsStamp = DateTime.MinValue; RefreshAppsSoon(); }
                    Build();
                } else { b.Text = "Помилка — ще раз"; Invalidate(); }
            });
        }
        void GameDo(MBtn b, string verb, string id) {
            string was = b.Text; b.Busy = true; if (verb == "-Install") b.Text = "Завантажую…"; Invalidate();
            RunPs("valo-games.ps1", verb + " " + Arg(id), o => {
                var d = Json(o) as Dictionary<string, object>; bool ok = d != null && d.ContainsKey("ok") && d["ok"] is bool && (bool)d["ok"];
                b.Busy = false;
                if (verb == "-Torrent" && d != null && S(d, "error") == "notorrent") { b.Text = "Немає торент-програми"; Invalidate(); return; }
                if (!ok) { b.Text = "Помилка — ще раз"; Invalidate(); return; }
                b.Text = was;
                if (verb == "-Install" || verb == "-Remove") {
                    var inst = Strs(games.ContainsKey("installed") ? games["installed"] : null);
                    if (verb == "-Install") { inst.Add(id); RefreshAppsSoon(); } else inst.Remove(id);
                    games["installed"] = inst.Cast<object>().ToArray(); Build();
                } else if (verb == "-Play") Close2();
                else Invalidate();
            });
        }
        void RefreshAppsSoon() { string f = Path.Combine(Paths.Data, "apps.json"); try { File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddHours(-1)); } catch { } appsStamp = DateTime.MinValue; RefreshAppsIfStale(); }

        // ---------- drawing
        float ContentTop { get { return page == "main" ? P(112) : P(104); } }
        float ContentBottom { get { return Height - P(58); } }
        float CW { get { return Width - P(Pad) * 2; } }
        void Measure() {
            // positions in content coordinates
            float y = 0, cw = CW; int col = 0; float pinW = cw / 5f;
            for (int i = 0; i < items.Count; i++) {
                var it = items[i];
                if (it.Kind == "pin") {
                    it.R = new RectangleF(col * pinW, y, pinW - P(4), P(70));
                    col++; if (col == 5 || i + 1 >= items.Count || items[i + 1].Kind != "pin") { col = 0; y += P(74); }
                    continue;
                }
                float h = it.Kind == "head" ? P(28) : it.Kind == "letter" ? P(26) : it.Kind == "note" ? P(34) : it.Kind == "hint" ? P(40) : it.Kind == "store" ? P(54) : it.Sub != null || it.Big ? P(46) : P(36);
                it.R = new RectangleF(0, y, cw, h); y += h;
            }
            contentH = y;
            scroll = Math.Max(0, Math.Min(scroll, Math.Max(0, contentH - (ContentBottom - ContentTop))));
        }
        Font F(float px, FontStyle st = FontStyle.Regular) { return new Font("Segoe UI", P(px), st, GraphicsUnit.Pixel); }
        Font G(float px) { return new Font(ff, P(px), FontStyle.Regular, GraphicsUnit.Pixel); }
        static string Glyph(int cp) { return char.ConvertFromUtf32(cp); }

        protected override void OnPaint(PaintEventArgs e) {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit; g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(BackColor);
            using (var pen = new Pen(th.Border, 1)) g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            DrawHeader(g);
            if (page == "main") DrawSearch(g);
            else DrawBack(g, "Магазин valo");
            Measure();
            var clip = new RectangleF(0, ContentTop, Width, ContentBottom - ContentTop);
            var st = g.Save(); g.SetClip(clip); g.TranslateTransform(P(Pad), ContentTop - scroll);
            foreach (var it in items) {
                if (it.R.Bottom < scroll || it.R.Top > scroll + clip.Height) continue;
                DrawItem(g, it);
            }
            g.Restore(st);
            if (contentH > clip.Height) {   // thin scrollbar
                float hh = Math.Max(P(30), clip.Height * clip.Height / contentH), yy = clip.Top + (clip.Height - hh) * scroll / (contentH - clip.Height);
                using (var p = BarForm.Round(new RectangleF(Width - P(6), yy, P(3), hh), P(1.5f))) using (var b = new SolidBrush(th.Hi)) g.FillPath(b, p);
            }
            DrawFooter(g);
        }
        void DrawHeader(Graphics g) {
            var mark = new RectangleF(P(Pad), P(14), P(34), P(34));
            using (var p = BarForm.Round(mark, Math.Min(P(th.ChipRadius), P(9)))) using (var b = new SolidBrush(th.Accent)) g.FillPath(b, p);
            DrawFlower(g, mark);
            using (var f = new Font(FontOk("Gabriola") ? "Gabriola" : "Segoe UI", P(FontOk("Gabriola") ? 32 : 22), FontStyle.Regular, GraphicsUnit.Pixel))
                BarForm.DrawText(g, "valo.os", f, th.Accent, mark.Right + P(10), mark.Top + mark.Height / 2 + P(FontOk("Gabriola") ? 3 : 0));
            DateTime now = DateTime.Now;
            using (var f = F(13, FontStyle.Bold)) { string t = now.ToString("HH:mm"); SizeF sz = BarForm.Measure(g, t, f); BarForm.DrawText(g, t, f, th.Text, Width - P(Pad) - sz.Width, P(23)); }
            using (var f = F(12)) { string d = now.ToString("dddd, d MMMM", Smart.UK); SizeF sz = BarForm.Measure(g, d, f); BarForm.DrawText(g, d, f, th.Muted, Width - P(Pad) - sz.Width, P(40)); }
        }
        static readonly Dictionary<string, bool> fontOk = new Dictionary<string, bool>();
        static bool FontOk(string n) { bool v; if (!fontOk.TryGetValue(n, out v)) { try { using (var f = new FontFamily(n)) v = true; } catch { v = false; } fontOk[n] = v; } return v; }
        void DrawFlower(Graphics g, RectangleF r) {
            // the valo mark: three petals and a stamen, dark on the accent tile
            float cx = r.Left + r.Width / 2, cy = r.Top + r.Height / 2 + P(1), k = r.Width / 236f * 0.95f;
            var st = g.Save(); g.TranslateTransform(cx, cy); g.ScaleTransform(k, k);
            using (var b = new SolidBrush(th.Ink)) {
                for (int i = 0; i < 3; i++) {
                    using (var p = new GraphicsPath()) {
                        p.AddBezier(0, -130, 1, -62, 3, -38, 23, -23); p.AddLine(23, -23, 0, -20); p.AddLine(0, -20, -23, -23); p.AddBezier(-23, -23, -3, -38, -1, -62, 0, -130);
                        g.FillPath(b, p);
                    }
                    g.RotateTransform(120);
                }
                foreach (var c in new[] { new PointF(0, 12), new PointF(10.4f, -6), new PointF(-10.4f, -6) }) g.FillEllipse(b, c.X - 12.5f, c.Y - 12.5f, 25, 25);
            }
            using (var pen = new Pen(th.Accent, 3) { StartCap = LineCap.Round, EndCap = LineCap.Round }) { g.DrawLine(pen, 0, 0, 0, -14); g.DrawLine(pen, 0, 0, 12.1f, 7); g.DrawLine(pen, 0, 0, -12.1f, 7); }
            g.Restore(st);
        }
        void DrawSearch(Graphics g) {
            var r = new RectangleF(P(Pad), P(62), CW, P(38));
            using (var p = BarForm.Round(r, P(th.ChipRadius))) {
                using (var b = new SolidBrush(q.BackColor)) g.FillPath(b, p);
                if (q.Focused) using (var pen = new Pen(Color.FromArgb(120, th.Accent), 1)) g.DrawPath(pen, p);
            }
            using (var f = G(17)) BarForm.DrawText(g, Glyph(0xF0349), f, th.Muted, r.Left + P(12), r.Top + r.Height / 2);
            if (q.Text.Length == 0) using (var f = F(14.5f)) BarForm.DrawText(g, "Пошук програм, файлів, налаштувань…", f, th.Muted, q.Left + P(1), r.Top + r.Height / 2);
        }
        RectangleF backR;
        void DrawBack(Graphics g, string title) {
            backR = new RectangleF(P(Pad), P(64), P(32), P(32));
            if (hoverFoot == "back") using (var p = BarForm.Round(backR, P(th.ChipRadius))) using (var b = new SolidBrush(th.Hi)) g.FillPath(b, p);
            using (var f = G(18)) { SizeF sz = BarForm.Measure(g, Glyph(0xF0141), f); BarForm.DrawText(g, Glyph(0xF0141), f, th.Text, backR.Left + (backR.Width - sz.Width) / 2, backR.Top + backR.Height / 2); }
            using (var f = F(15, FontStyle.Bold)) BarForm.DrawText(g, title, f, th.Text, backR.Right + P(8), backR.Top + backR.Height / 2);
        }
        void DrawItem(Graphics g, MItem it) {
            var r = it.R;
            if (it.Kind == "head") { using (var f = F(12, FontStyle.Bold)) BarForm.DrawText(g, it.Text.ToUpper(Smart.UK), f, th.Muted, r.Left + P(4), r.Top + r.Height / 2 + P(2)); return; }
            if (it.Kind == "letter") { using (var f = F(12, FontStyle.Bold)) BarForm.DrawText(g, it.Text, f, th.Accent, r.Left + P(8), r.Top + r.Height / 2 + P(2)); return; }
            if (it.Kind == "note") { using (var f = F(13)) BarForm.DrawText(g, it.Text, f, th.Muted, r.Left + P(8), r.Top + r.Height / 2); return; }
            if (it.Kind == "hint") { using (var f = F(12)) using (var b = new SolidBrush(th.Muted)) g.DrawString(it.Text, f, b, new RectangleF(r.Left + P(4), r.Top + P(2), r.Width - P(8), r.Height)); return; }
            bool hv = it == hoverItem, sl = q.Text.Trim().Length > 0 && runnable.IndexOf(it) == sel && it.Run != null;
            if (it.Kind == "pin") {
                if (hv) using (var p = BarForm.Round(r, P(10))) using (var b = new SolidBrush(th.Hi)) g.FillPath(b, p);
                DrawIcon(g, it.App, new RectangleF(r.Left + (r.Width - P(32)) / 2, r.Top + P(10), P(32), P(32)));
                using (var f = F(11)) {
                    string t = Fit(g, it.Text, f, r.Width - P(8)); SizeF sz = BarForm.Measure(g, t, f);
                    BarForm.DrawText(g, t, f, th.Text, r.Left + (r.Width - sz.Width) / 2, r.Top + P(55));
                }
                return;
            }
            if (it.Kind == "store") { DrawStore(g, it, hv); return; }
            if (hv || sl) using (var p = BarForm.Round(r, P(8))) using (var b = new SolidBrush(th.Hi)) g.FillPath(b, p);
            float x = r.Left + P(8), cy = r.Top + r.Height / 2;
            if (it.App != null) { DrawIcon(g, it.App, new RectangleF(x, cy - P(12), P(24), P(24))); x += P(34); }
            else { using (var f = G(it.Big ? 22 : 18)) { SizeF sz = BarForm.Measure(g, Glyph(it.Glyph == 0 ? 0xF0219 : it.Glyph), f); BarForm.DrawText(g, Glyph(it.Glyph == 0 ? 0xF0219 : it.Glyph), f, th.Accent, x + (P(24) - sz.Width) / 2, cy); } x += P(34); }
            float maxW = r.Right - x - P(it.Star ? 30 : 8);
            string sub = sl && copied != null ? copied : it.Sub;
            using (var f = F(it.Big ? 16 : 13.5f, it.Big ? FontStyle.Bold : FontStyle.Regular)) {
                Color c = it.Wait ? th.Muted : th.Text;
                if (sub != null) {
                    BarForm.DrawText(g, Fit(g, it.Text, f, maxW), f, c, x, cy - P(it.Big ? 9 : 8));
                    using (var f2 = F(11)) BarForm.DrawText(g, Fit(g, sub, f2, maxW), f2, th.Muted, x, cy + P(it.Big ? 11 : 9));
                } else BarForm.DrawText(g, Fit(g, it.Text, f, maxW), f, c, x, cy);
            }
            if (it.Star) using (var f = G(14)) BarForm.DrawText(g, Glyph(0xF0403), f, th.Accent, r.Right - P(24), cy);
        }
        void DrawStore(Graphics g, MItem it, bool hv) {
            var r = it.R;
            if (hv) using (var p = BarForm.Round(r, P(8))) using (var b = new SolidBrush(Color.FromArgb(th.Hi.A / 2, th.Hi))) g.FillPath(b, p);
            float bx = r.Right - P(6);
            using (var f = F(12, FontStyle.Bold)) {
                for (int i = it.Btns.Count - 1; i >= 0; i--) {
                    var b = it.Btns[i]; SizeF sz = BarForm.Measure(g, b.Text, f);
                    float w = sz.Width + P(20); b.R = new RectangleF(bx - w, r.Top + (r.Height - P(28)) / 2, w, P(28)); bx -= w + P(6);
                    bool bh = b == hoverBtn && b.Do != null && !b.Busy;
                    Color bg = b.Done ? Color.Transparent : b.Alt ? (bh ? th.Hi : th.Chip) : (bh ? th.Accent2 : th.Accent), fg = b.Done ? th.Muted : b.Alt ? th.Text : th.Ink;
                    if (b.Busy) { bg = th.Chip; fg = th.Muted; }
                    using (var p = BarForm.Round(b.R, P(th.ChipRadius))) using (var br = new SolidBrush(bg)) g.FillPath(br, p);
                    BarForm.DrawText(g, b.Text, f, fg, b.R.Left + P(10), b.R.Top + b.R.Height / 2);
                }
            }
            float maxW = bx - r.Left - P(14);
            using (var f = F(13.5f, FontStyle.Bold)) BarForm.DrawText(g, Fit(g, it.Text, f, maxW), f, th.Text, r.Left + P(8), r.Top + r.Height / 2 - P(9));
            using (var f = F(11)) BarForm.DrawText(g, Fit(g, it.Sub ?? "", f, maxW), f, th.Muted, r.Left + P(8), r.Top + r.Height / 2 + P(10));
        }
        void DrawIcon(Graphics g, DockApp a, RectangleF ir) {
            if (a != null && a.Ic != null) { g.DrawImage(a.Ic, ir); return; }
            using (var p = BarForm.Round(ir, P(6))) using (var b = new SolidBrush(th.Hi)) g.FillPath(b, p);
            using (var f = F(ir.Width * 0.45f / s, FontStyle.Bold)) {
                string ch = a == null || string.IsNullOrEmpty(a.N) ? "?" : a.N.Substring(0, 1).ToUpperInvariant();
                SizeF sz = BarForm.Measure(g, ch, f); BarForm.DrawText(g, ch, f, th.Accent, ir.Left + (ir.Width - sz.Width) / 2, ir.Top + ir.Height / 2);
            }
        }
        static string Fit(Graphics g, string t, Font f, float w) {
            if (t == null) return "";
            if (BarForm.Measure(g, t, f).Width <= w) return t;
            int lo = 0, hi = t.Length;
            while (lo < hi) { int mid = (lo + hi + 1) / 2; if (BarForm.Measure(g, t.Substring(0, mid) + "…", f).Width <= w) lo = mid; else hi = mid - 1; }
            return t.Substring(0, lo) + "…";
        }

        // ---------- footer: user, store, panel settings, more, power (+ their pop-ups)
        readonly Dictionary<string, RectangleF> foot = new Dictionary<string, RectangleF>();
        static readonly object[][] FOOT = { new object[] { "store", 0xF0110, "Магазин програм" }, new object[] { "panel", 0xF0493, "Налаштування" }, new object[] { "more", 0xF01D8, "Більше" }, new object[] { "power", 0xF0425, "Живлення" } };
        void DrawFooter(Graphics g) {
            float y = Height - P(50), h = P(36);
            using (var pen = new Pen(th.Border, 1)) g.DrawLine(pen, P(Pad), y - P(8), Width - P(Pad), y - P(8));
            string user = Environment.UserName;
            var av = new RectangleF(P(Pad), y + (h - P(28)) / 2, P(28), P(28));
            using (var b = new SolidBrush(th.Accent)) g.FillEllipse(b, av);
            using (var f = F(13, FontStyle.Bold)) { string ch = user.Length > 0 ? user.Substring(0, 1).ToUpperInvariant() : "?"; SizeF sz = BarForm.Measure(g, ch, f); BarForm.DrawText(g, ch, f, th.Ink, av.Left + (av.Width - sz.Width) / 2, av.Top + av.Height / 2); }
            using (var f = F(13)) BarForm.DrawText(g, user, f, th.Text, av.Right + P(10), av.Top + av.Height / 2);
            foot.Clear();
            float x = Width - P(Pad);
            for (int i = FOOT.Length - 1; i >= 0; i--) {
                string act = (string)FOOT[i][0]; var r = new RectangleF(x - h, y, h, h); x -= h + P(4); foot[act] = r;
                bool on = hoverFoot == act || popOpen == act || (act == "store" && page == "store");
                if (on) using (var p = BarForm.Round(r, P(th.ChipRadius))) using (var b = new SolidBrush(th.Hi)) g.FillPath(b, p);
                using (var f = G(18)) { string gl = Glyph((int)FOOT[i][1]); SizeF sz = BarForm.Measure(g, gl, f); BarForm.DrawText(g, gl, f, on ? th.Accent : th.Text, r.Left + (r.Width - sz.Width) / 2, r.Top + r.Height / 2); }
            }
            pops.Clear();
            if (popOpen != null) {
                var list = popOpen == "more"
                    ? new[] { new MPop { Act = "update", Glyph = 0xF0162, Text = "Перевірити оновлення" }, new MPop { Act = "health", Glyph = 0xF04C5, Text = "Здоров'я ПК" }, new MPop { Act = "console", Glyph = 0xF0297, Text = "Консоль (Win+Shift+G)" }, new MPop { Act = "settings", Glyph = 0xF0493, Text = "Налаштування Windows" } }
                    : new[] { new MPop { Act = "lock", Glyph = 0xF033E, Text = "Заблокувати" }, new MPop { Act = "sleep", Glyph = 0xF0904, Text = "Сон" }, new MPop { Act = "logout", Glyph = 0xF0343, Text = "Вийти", Confirm = true }, new MPop { Act = "restart", Glyph = 0xF0709, Text = "Перезавантажити", Confirm = true }, new MPop { Act = "shutdown", Glyph = 0xF0425, Text = "Вимкнути", Confirm = true } };
                float pw = P(230), ph = list.Length * P(36) + P(10); var anchor = foot[popOpen];
                var pr = new RectangleF(Math.Min(anchor.Right, Width - P(Pad)) - pw, y - P(12) - ph, pw, ph);
                using (var p = BarForm.Round(pr, P(th.ChipRadius + 2))) {
                    using (var b = new SolidBrush(Opaque(Theme.Mix(th.Solid, Color.FromArgb(255, th.Chip), 0.6f)))) g.FillPath(b, p);
                    using (var pen = new Pen(th.Border, 1)) g.DrawPath(pen, p);
                }
                float py = pr.Top + P(5);
                foreach (var it in list) {
                    it.R = new RectangleF(pr.Left + P(5), py, pw - P(10), P(36)); py += P(36);
                    bool armed = popArm != null && popArm.Act == it.Act, hv = hoverFoot == "pop:" + it.Act;
                    if (hv || armed) using (var p = BarForm.Round(it.R, P(th.ChipRadius))) using (var b = new SolidBrush(armed ? Color.FromArgb(90, th.Accent2) : th.Hi)) g.FillPath(b, p);
                    using (var f = G(17)) BarForm.DrawText(g, Glyph(it.Glyph), f, armed ? th.Accent2 : th.Accent, it.R.Left + P(10), it.R.Top + it.R.Height / 2);
                    using (var f = F(13)) BarForm.DrawText(g, armed ? it.Text + " — натисніть ще раз" : it.Text, f, th.Text, it.R.Left + P(40), it.R.Top + it.R.Height / 2);
                    pops.Add(it);
                }
            }
        }

        // ---------- mouse + keyboard
        MItem ItemAt(Point p) {
            if (p.Y < ContentTop || p.Y > ContentBottom) return null;
            var c = new PointF(p.X - P(Pad), p.Y - ContentTop + scroll);
            return items.FirstOrDefault(i => (i.Kind == "row" || i.Kind == "pin" || i.Kind == "store") && i.R.Contains(c));
        }
        MBtn BtnAt(MItem it, Point p) {
            if (it == null || it.Btns == null) return null;
            var c = new PointF(p.X - P(Pad), p.Y - ContentTop + scroll);
            return it.Btns.FirstOrDefault(b => b.R.Contains(c));
        }
        string FootAt(Point p) {
            foreach (var it in pops) if (it.R.Contains(p)) return "pop:" + it.Act;
            if (popOpen != null && pops.Count > 0) { var all = RectangleF.Union(pops[0].R, pops[pops.Count - 1].R); if (RectangleF.Inflate(all, P(6), P(6)).Contains(p)) return "popbg"; }
            foreach (var kv in foot) if (kv.Value.Contains(p)) return kv.Key;
            if (page != "main" && backR.Contains(p)) return "back";
            return null;
        }
        protected override void OnMouseMove(MouseEventArgs e) {
            mouse = e.Location;
            string f = FootAt(e.Location); MItem it = f == null ? ItemAt(e.Location) : null; MBtn b = BtnAt(it, e.Location);
            if (f == hoverFoot && it == hoverItem && b == hoverBtn) return;
            if (f != hoverFoot && popArm != null && f != "pop:" + popArm.Act) popArm = null;
            hoverFoot = f; hoverItem = it; hoverBtn = b;
            Cursor = (f != null && f != "popbg") || (it != null && (it.Run != null || (b != null && b.Do != null))) ? Cursors.Hand : Cursors.Default;
            string t = null;
            if (f != null) { var fo = FOOT.FirstOrDefault(x => (string)x[0] == f); if (fo != null && popOpen == null) t = (string)fo[2]; }
            else if (it != null && it.Kind == "pin") t = it.Text + "\nПКМ — дії";
            else if (it != null && (it.App != null || it.FilePath != null)) t = "Клік — відкрити, правий клік — дії";
            if ((t ?? "") != tipShown) { tipShown = t ?? ""; if (t == null) tip.Hide(this); else tip.Show(t, this, e.X + 12, e.Y + 18, 4000); }
            Invalidate();
        }
        protected override void OnMouseLeave(EventArgs e) { hoverFoot = null; hoverItem = null; hoverBtn = null; tip.Hide(this); tipShown = ""; Invalidate(); }
        protected override void OnMouseWheel(MouseEventArgs e) { scroll -= e.Delta / 120f * P(72); Measure(); Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) {
            string f = FootAt(e.Location);
            if (popOpen != null && f == null) { popOpen = null; popArm = null; Invalidate(); return; }
            if (f == "back" && e.Button == MouseButtons.Left) { ShowPage("main"); return; }
            if (f != null && f.StartsWith("pop:") && e.Button == MouseButtons.Left) {
                var it = pops.First(x => "pop:" + x.Act == f);
                if (it.Confirm && (popArm == null || popArm.Act != it.Act)) { popArm = it; Invalidate(); return; }
                popOpen = null; popArm = null; Power(it.Act); return;
            }
            if (f == "popbg") return;
            if (f != null && e.Button == MouseButtons.Left) {
                if (f == "more" || f == "power") { popOpen = popOpen == f ? null : f; popArm = null; tip.Hide(this); tipShown = ""; Invalidate(); return; }
                Power(f); return;
            }
            var hit = ItemAt(e.Location); if (hit == null) return;
            var b = BtnAt(hit, e.Location);
            if (b != null) { if (e.Button == MouseButtons.Left && b.Do != null && !b.Busy) b.Do(b); return; }
            if (e.Button == MouseButtons.Left && hit.Run != null) hit.Run();
            else if (e.Button == MouseButtons.Right) Ctx(hit, e.Location);
        }
        protected override bool ProcessCmdKey(ref Message msg, Keys k) {
            if (k == Keys.Escape) {
                if (popOpen != null) { popOpen = null; popArm = null; Invalidate(); return true; }
                if (page != "main") { ShowPage("main"); return true; }
                if (q.Text.Length > 0) { q.Text = ""; return true; }
                Close2(); return true;
            }
            if (page == "main" && !q.Focused && k != Keys.Tab && (k & (Keys.Control | Keys.Alt)) == 0 && k != Keys.Up && k != Keys.Down && k != Keys.Enter) q.Focus();
            return base.ProcessCmdKey(ref msg, k);
        }
        void OnSearchKey(object sender, KeyEventArgs e) {
            if (e.KeyCode == Keys.Enter) {
                e.SuppressKeyPress = true;
                if (q.Text.Trim().Length > 0 && sel < runnable.Count && runnable[sel].Run != null) runnable[sel].Run();
            } else if (e.KeyCode == Keys.Down || e.KeyCode == Keys.Up) {
                e.Handled = true;
                if (q.Text.Trim().Length == 0) { scroll += (e.KeyCode == Keys.Down ? 1 : -1) * P(36); Measure(); Invalidate(); return; }
                sel = Math.Max(0, Math.Min(runnable.Count - 1, sel + (e.KeyCode == Keys.Down ? 1 : -1)));
                if (sel < runnable.Count) { Measure(); var r = runnable[sel].R; float vh = ContentBottom - ContentTop; if (r.Top < scroll) scroll = r.Top - P(26); else if (r.Bottom > scroll + vh) scroll = r.Bottom - vh; }
                Invalidate();
            } else if (e.KeyCode == Keys.Back && e.Control) {   // Ctrl+Backspace: delete the last word (a TextBox types a box char)
                e.SuppressKeyPress = true;
                int c = q.SelectionStart; string t = q.Text.Substring(0, c).TrimEnd(); int sp = t.LastIndexOf(' ');
                string keep = sp < 0 ? "" : t.Substring(0, sp + 1);
                q.Text = keep + q.Text.Substring(c); q.SelectionStart = keep.Length;
            }
        }
    }

    // ---------------------------------------------------------------- switch: Zebar's menu.html launcher <-> this menu
    static class StartMenu {
        public static readonly string Flag = Path.Combine(Paths.Data, "menu-cs");
        public static bool Enabled { get { return File.Exists(Flag); } }
        static MenuForm form;
        // called in the bar process (UI thread) once the bar form exists
        public static void Init() {
            Bridge.Send("menucs", Enabled ? "1" : "0");   // hub.html: stop opening Zebar's menu for the Win key
            if (!Enabled) return;
            form = new MenuForm(); var h = form.Handle;   // created hidden: ready for BeginInvoke
            HelperPipe.Message += m => {
                object t; if (!m.TryGetValue("type", out t) || Convert.ToString(t) != "win") return;
                try {
                    form.BeginInvoke((Action)(() => {
                        // GNOME-like: the Win key may open the overview instead (Налаштування → Багатозадачність)
                        if (BarState.Str("prefs", "winKey") == "overview" && !form.Visible) ValoOverview.Toggle(); else form.Toggle("main");
                    }));
                } catch { }
            };
            HelperPipe.Start();
        }
        public static bool Toggle(string page) { if (form == null) return false; form.Toggle(page); return true; }
        public static void Search(string t) { if (form != null) form.Search(t); }
        public static string Command(string sub) {
            if (sub == "install" || sub == "remove") {
                bool was = Enabled;
                if (sub == "install") { Directory.CreateDirectory(Paths.Data); File.WriteAllText(Flag, "1"); } else { try { File.Delete(Flag); } catch { } }
                Bridge.Send("menucs", sub == "install" ? "1" : "0");
                if (was != Enabled && Bar.Running()) Bar.Restart();
                return "{\"ok\":true,\"menu\":\"" + (Enabled ? "valo.exe" : "zebar") + "\"}";
            }
            return "{\"ok\":true,\"enabled\":" + (Enabled ? "true" : "false") + "}";
        }
    }
}
