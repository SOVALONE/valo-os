// valo.exe — the hub in C# (1.33.0): what Zebar's invisible hub.html, control.html and menu.html did in the background.
//   settings store (store.json, the old localStorage), themes, weather, world clocks, calendar (.ics), modes + Wi‑Fi auto,
//   reminders, auto theme, warm screen schedule, update news, the helper process (valo-shell.ps1) and bar-state.json.
// On when %LOCALAPPDATA%\valo\hub-cs exists (valo.exe hub install|remove|status); then Zebar is not started at all.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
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
    // ---------------------------------------------------------------- settings store (same keys and string values as the widgets' localStorage)
    static class Store {
        static readonly string file = Path.Combine(Paths.Data, "store.json"), export = Path.Combine(Paths.Data, "store-export.json");
        static Dictionary<string, string> d = new Dictionary<string, string>();
        static readonly object gate = new object();
        static bool dirty, loaded;
        public static readonly JavaScriptSerializer Js = new JavaScriptSerializer { MaxJsonLength = 64 << 20 };
        public static void Load() {
            if (loaded) return; loaded = true;
            foreach (string f in new[] { file, export }) {
                try {
                    if (!File.Exists(f)) continue;
                    var o = Js.Deserialize<Dictionary<string, object>>(File.ReadAllText(f, Encoding.UTF8));
                    if (o == null) continue;
                    lock (gate) { d = new Dictionary<string, string>(); foreach (var kv in o) if (kv.Value != null) d[kv.Key] = Convert.ToString(kv.Value, CultureInfo.InvariantCulture); }
                    if (f == export) { dirty = true; Flush(); Log.Write("hub: settings taken over from Zebar (" + d.Count + " keys)"); }
                    return;
                } catch (Exception e) { Log.Write("store " + f + ": " + e.Message); }
            }
        }
        public static bool Has(string k) { lock (gate) return d.ContainsKey(k); }
        public static string Get(string k) { string v; lock (gate) return d.TryGetValue(k, out v) ? v : null; }
        public static void Set(string k, string v) {
            lock (gate) {
                string old; bool had = d.TryGetValue(k, out old);
                if (v == null) { if (!had) return; d.Remove(k); } else { if (had && old == v) return; d[k] = v; }
                dirty = true;
            }
        }
        public static object J(string k) { string v = Get(k); if (v == null) return null; try { return Js.DeserializeObject(v); } catch { return null; } }
        public static Dictionary<string, object> Obj(string k) { var o = J(k) as Dictionary<string, object>; return o ?? new Dictionary<string, object>(); }
        public static void SetJ(string k, object o) { Set(k, o == null ? null : Js.Serialize(o)); }
        public static Dictionary<string, string> All() { lock (gate) return new Dictionary<string, string>(d); }
        public static void Flush() {
            string txt;
            lock (gate) { if (!dirty) return; dirty = false; txt = Js.Serialize(d); }
            try {
                Directory.CreateDirectory(Paths.Data);
                string tmp = file + ".tmp"; File.WriteAllText(tmp, txt, new UTF8Encoding(false));
                if (File.Exists(file)) File.Replace(tmp, file, null); else File.Move(tmp, file);
            } catch (Exception e) { Log.Write("store save: " + e.Message); lock (gate) dirty = true; }
        }
    }

    // small JSON helpers for the hub's Dictionary<string, object> values
    static class Jx {
        public static object V(Dictionary<string, object> d, string k) { object o; return d != null && d.TryGetValue(k, out o) ? o : null; }
        public static string S(Dictionary<string, object> d, string k, string def) { object o = V(d, k); return o == null ? def : Convert.ToString(o, CultureInfo.InvariantCulture); }
        public static bool B(Dictionary<string, object> d, string k, bool def) { object o = V(d, k); return o is bool ? (bool)o : def; }
        public static double N(Dictionary<string, object> d, string k, double def) { object o = V(d, k); if (o == null || o is bool) return def; try { return Convert.ToDouble(o, CultureInfo.InvariantCulture); } catch { return def; } }
        public static Dictionary<string, object> D(Dictionary<string, object> d, string k) { return V(d, k) as Dictionary<string, object> ?? new Dictionary<string, object>(); }
        public static IList L(object o) { return o as IList ?? new object[0]; }
        public static Dictionary<string, object> Merge(Dictionary<string, object> a, Dictionary<string, object> b) { var r = new Dictionary<string, object>(a); if (b != null) foreach (var kv in b) r[kv.Key] = kv.Value; return r; }
        public static long Now() { return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalMilliseconds; }
        public static DateTime Local(double ms) { return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(ms).ToLocalTime(); }
        public static double Ms(DateTime t) { return (t.ToUniversalTime() - new DateTime(1970, 1, 1)).TotalMilliseconds; }
    }

    // ---------------------------------------------------------------- themes (themes.js)
    static class Themes {
        public class T { public string Id, Name, Desc, Wall; public bool Glass; public Dictionary<string, object> V; }
        static T Mk(string id, string name, string desc, string wall, bool glass, string vars) {
            var v = new Dictionary<string, object>();
            foreach (string p in vars.Split('|')) { int i = p.IndexOf('='); v[p.Substring(0, i)] = p.Substring(i + 1); }
            return new T { Id = id, Name = name, Desc = desc, Wall = wall ?? id, Glass = glass, V = v };
        }
        public static readonly List<T> All = new List<T> {
            Mk("sakura", "Сакура", "рожевий на темному, м’які кути", null, false, "bg=rgba(30,26,31,.92)|solid=#1e1a1f|chip=#2a2329|hi=#3a2f37|accent=#f2a7bb|accent2=#e07a96|text=#f5e6ea|muted=#9c8a93|ink=#1e1a1f|border=rgba(242,167,187,.25)|radius=12px|chipRadius=8px|shadow=0 6px 18px rgba(0,0,0,.25)"),
            Mk("night", "Нічне місто", "синьо-фіолетовий неон", null, false, "bg=rgba(26,27,38,.92)|solid=#1a1b26|chip=#24283b|hi=#2f3549|accent=#7aa2f7|accent2=#bb9af7|text=#c0caf5|muted=#737aa2|ink=#1a1b26|border=rgba(122,162,247,.28)|radius=12px|chipRadius=8px|shadow=0 6px 22px rgba(122,162,247,.12)"),
            Mk("matcha", "Матча", "зелений чай, строгі кути", null, false, "bg=rgba(30,35,30,.93)|solid=#1e231e|chip=#283028|hi=#34402f|accent=#a7c080|accent2=#dbbc7f|text=#e6e2cc|muted=#859289|ink=#1e231e|border=rgba(167,192,128,.25)|radius=6px|chipRadius=4px|shadow=0 4px 14px rgba(0,0,0,.3)"),
            Mk("latte", "Латте", "світла, кавова, дуже округла", null, false, "bg=rgba(239,234,228,.94)|solid=#efeae4|chip=#e2d9cf|hi=#d6cabd|accent=#b4637a|accent2=#d7827e|text=#3b2f2f|muted=#8a7a72|ink=#fffaf3|border=rgba(180,99,122,.3)|radius=16px|chipRadius=12px|shadow=0 6px 18px rgba(80,50,40,.18)"),
            Mk("graphite", "Графіт", "монохром, мінімалізм", null, false, "bg=rgba(18,18,18,.94)|solid=#121212|chip=#222222|hi=#2e2e2e|accent=#e6e6e6|accent2=#9a9a9a|text=#f0f0f0|muted=#8a8a8a|ink=#121212|border=rgba(255,255,255,.12)|radius=4px|chipRadius=3px|shadow=none"),
            Mk("sunset", "Захід", "помаранчевий, «таблетки»", null, false, "bg=rgba(36,22,28,.92)|solid=#24161c|chip=#3a2229|hi=#4a2c34|accent=#ff9e64|accent2=#f7768e|text=#ffe8d6|muted=#b08a80|ink=#24161c|border=rgba(255,158,100,.3)|radius=20px|chipRadius=13px|shadow=0 6px 20px rgba(255,120,80,.15)"),
            Mk("aluminium", "Алюміній", "світла, чиста, як у Mac", "latte", false, "bg=rgba(246,246,248,.86)|solid=#f5f5f7|chip=#e8e8ed|hi=#dcdce2|accent=#0a84ff|accent2=#5e5ce6|text=#1d1d1f|muted=#86868b|ink=#ffffff|border=rgba(0,0,0,.08)|radius=14px|chipRadius=9px|shadow=0 8px 30px rgba(0,0,0,.12)"),
            Mk("space", "Космос", "темний алюміній, синій акцент", "graphite", false, "bg=rgba(28,28,30,.88)|solid=#1c1c1e|chip=#2c2c2e|hi=#3a3a3c|accent=#0a84ff|accent2=#bf5af2|text=#f5f5f7|muted=#98989d|ink=#ffffff|border=rgba(255,255,255,.1)|radius=14px|chipRadius=9px|shadow=0 10px 32px rgba(0,0,0,.4)"),
            Mk("glass", "Скло", "матове скло, світлі краї", "night", true, "bg=rgba(30,34,52,.42)|solid=#1f2336|chip=rgba(255,255,255,.10)|hi=rgba(255,255,255,.2)|accent=#a5b4fc|accent2=#f0abfc|text=#ffffff|muted=rgba(255,255,255,.66)|ink=#1b1d33|border=rgba(255,255,255,.32)|radius=18px|chipRadius=12px|shadow=0 8px 32px rgba(10,14,40,.35)"),
        };
        public static T Find(string id) { return All.FirstOrDefault(t => t.Id == id); }
        public static string WallOf(string id) { var t = Find(id); return t == null ? id : t.Wall; }
        static readonly Dictionary<string, object> DEFAULT = new Dictionary<string, object> {
            { "id", "sakura" }, { "sticky", false }, { "size", 100 }, { "dockSticky", false }, { "dockOverlap", false }, { "dockHide", false }, { "dockTrash", true }, { "wallSync", true } };
        public static readonly Dictionary<string, object> CUSTOM_DEFAULT = new Dictionary<string, object> {
            { "solid", "#1e1a1f" }, { "accent", "#f2a7bb" }, { "accent2", "#e07a96" }, { "text", "#f5e6ea" }, { "radius", 12 }, { "alpha", 92 } };
        public static Dictionary<string, object> Cur() { return Jx.Merge(DEFAULT, Store.Obj("valo.theme")); }
        public static Dictionary<string, object> Save(Dictionary<string, object> patch) { var t = Jx.Merge(Cur(), patch); Store.SetJ("valo.theme", t); return t; }
        public static Dictionary<string, object> Vars(Dictionary<string, object> t) {
            string id = Jx.S(t, "id", "sakura");
            if (id == "custom") return Custom(Jx.V(t, "custom") as Dictionary<string, object>);
            return (Find(id) ?? All[0]).V;
        }
        // ---- "Своя": 4 colours + rounding + opacity
        static int[] Rgb(string h) { int n = 0; try { n = Convert.ToInt32((h ?? "").Replace("#", "").PadRight(6, '0').Substring(0, 6), 16); } catch { } return new[] { (n >> 16) & 255, (n >> 8) & 255, n & 255 }; }
        static string Hex(double[] a) { return "#" + string.Concat(a.Select(v => ((int)Math.Round(Math.Max(0, Math.Min(255, v)))).ToString("x2"))); }
        public static string MixHex(string a, string b, double t) { int[] x = Rgb(a), y = Rgb(b); return Hex(new double[] { x[0] + (y[0] - x[0]) * t, x[1] + (y[1] - x[1]) * t, x[2] + (y[2] - x[2]) * t }); }
        public static double Lum(string h) { int[] c = Rgb(h); return 0.2126 * c[0] / 255 + 0.7152 * c[1] / 255 + 0.0722 * c[2] / 255; }
        public static Dictionary<string, object> Custom(Dictionary<string, object> c) {
            c = Jx.Merge(CUSTOM_DEFAULT, c);
            string solid = Jx.S(c, "solid", "#1e1a1f"), accent = Jx.S(c, "accent", "#f2a7bb"), text = Jx.S(c, "text", "#f5e6ea");
            int[] s = Rgb(solid), a = Rgb(accent); double rad = Math.Max(0, Math.Min(24, Jx.N(c, "radius", 12))), alpha = Jx.N(c, "alpha", 92);
            bool light = Lum(solid) > 0.5; var ci = CultureInfo.InvariantCulture;
            return new Dictionary<string, object> {
                { "bg", "rgba(" + s[0] + "," + s[1] + "," + s[2] + "," + ((alpha <= 0 ? 92 : alpha) / 100).ToString(ci) + ")" }, { "solid", solid },
                { "chip", MixHex(solid, text, light ? 0.1 : 0.07) }, { "hi", MixHex(solid, text, light ? 0.17 : 0.14) },
                { "accent", accent }, { "accent2", Jx.S(c, "accent2", "#e07a96") }, { "text", text }, { "muted", MixHex(text, solid, 0.42) },
                { "ink", Lum(accent) > 0.5 ? MixHex(solid, "#000000", light ? 0.7 : 0) : "#ffffff" },
                { "border", "rgba(" + a[0] + "," + a[1] + "," + a[2] + ",.28)" }, { "radius", rad.ToString(ci) + "px" }, { "chipRadius", Math.Max(2, Math.Round(rad * 0.66)).ToString(ci) + "px" },
                { "shadow", rad > 0 ? "0 6px 18px rgba(0,0,0,.25)" : "none" } };
        }
        public static List<object> List(Dictionary<string, object> cur) {
            var l = new List<object>();
            foreach (var t in All) l.Add(Row(t.Id, t.Name, t.Desc, t.V));
            l.Add(Row("custom", "Своя", "власні кольори", Custom(Jx.V(cur, "custom") as Dictionary<string, object>)));
            return l;
        }
        static Dictionary<string, object> Row(string id, string name, string desc, Dictionary<string, object> v) {
            return new Dictionary<string, object> { { "id", id }, { "name", name }, { "desc", desc }, { "solid", v["solid"] }, { "chip", v["chip"] }, { "accent", v["accent"] }, { "accent2", v["accent2"] }, { "text", v["text"] }, { "radius", v["radius"] } };
        }
        // a theme by (the start of) its name or id: "тема сакура" in the menu
        public static string Match(string want) {
            want = (want ?? "").ToLowerInvariant().Trim(); if (want.Length == 0) return null;
            var t = All.FirstOrDefault(x => x.Name.ToLowerInvariant().StartsWith(want) || x.Id.StartsWith(want));
            if (t != null) return t.Id;
            return want.StartsWith("сво") ? "custom" : null;
        }
    }

    // ---------------------------------------------------------------- weather (weather.js: Open-Meteo, place by IP or a chosen city)
    static class Weather {
        static readonly Dictionary<int, object[]> W = new Dictionary<int, object[]> {
            { 0, new object[] { "ясно", 0xF0599, 0xF0594 } }, { 1, new object[] { "переважно ясно", 0xF0595, 0xF0F31 } }, { 2, new object[] { "мінлива хмарність", 0xF0595, 0xF0F31 } }, { 3, new object[] { "хмарно", 0xF0590, 0xF0590 } },
            { 45, new object[] { "туман", 0xF0591, 0xF0591 } }, { 48, new object[] { "паморозь, туман", 0xF0591, 0xF0591 } },
            { 51, new object[] { "мряка", 0xF0597, 0xF0597 } }, { 53, new object[] { "мряка", 0xF0597, 0xF0597 } }, { 55, new object[] { "сильна мряка", 0xF0597, 0xF0597 } }, { 56, new object[] { "крижана мряка", 0xF067F, 0xF067F } }, { 57, new object[] { "крижана мряка", 0xF067F, 0xF067F } },
            { 61, new object[] { "невеликий дощ", 0xF0597, 0xF0597 } }, { 63, new object[] { "дощ", 0xF0597, 0xF0597 } }, { 65, new object[] { "злива", 0xF0596, 0xF0596 } }, { 66, new object[] { "крижаний дощ", 0xF067F, 0xF067F } }, { 67, new object[] { "крижаний дощ", 0xF067F, 0xF067F } },
            { 71, new object[] { "невеликий сніг", 0xF0598, 0xF0598 } }, { 73, new object[] { "сніг", 0xF0598, 0xF0598 } }, { 75, new object[] { "снігопад", 0xF0F36, 0xF0F36 } }, { 77, new object[] { "снігова крупа", 0xF0598, 0xF0598 } },
            { 80, new object[] { "короткочасний дощ", 0xF0597, 0xF0597 } }, { 81, new object[] { "зливи", 0xF0596, 0xF0596 } }, { 82, new object[] { "сильні зливи", 0xF0596, 0xF0596 } }, { 85, new object[] { "снігові заряди", 0xF0598, 0xF0598 } }, { 86, new object[] { "сильний сніг", 0xF0F36, 0xF0F36 } },
            { 95, new object[] { "гроза", 0xF0593, 0xF0593 } }, { 96, new object[] { "гроза з градом", 0xF0593, 0xF0593 } }, { 99, new object[] { "гроза з градом", 0xF0593, 0xF0593 } },
        };
        public static string Text(int code) { object[] w; return W.TryGetValue(code, out w) ? (string)w[0] : "—"; }
        public static string Glyph(int code, bool day) { object[] w; int cp = W.TryGetValue(code, out w) ? (int)w[day ? 1 : 2] : 0xF0590; return char.ConvertFromUtf32(cp); }
        public static Dictionary<string, object> Cached() { return Store.J("valo.weather") as Dictionary<string, object>; }
        static volatile bool busy;
        // fetch on a pool thread, store on the UI thread
        public static void Refresh(bool force, Control ui, Action done) {
            var c = Cached();
            if (busy || (!force && c != null && Jx.Now() - Jx.N(c, "at", 0) < 20 * 60e3)) return;
            busy = true;
            var wp = Jx.D(Store.Obj("valo.prefs"), "weather");
            ThreadPool.QueueUserWorkItem(_ => {
                Dictionary<string, object> res = null;
                try {
                    string name; double lat, lon;
                    if (Jx.S(wp, "mode", "auto") == "city" && Jx.V(wp, "lat") != null) { name = Jx.S(wp, "name", ""); lat = Jx.N(wp, "lat", 0); lon = Jx.N(wp, "lon", 0); }
                    else {
                        var ip = Store.Js.DeserializeObject(Http("https://ipwho.is/?fields=city,latitude,longitude,success")) as Dictionary<string, object>;
                        if (!Jx.B(ip, "success", false)) throw new Exception("location");
                        name = Jx.S(ip, "city", ""); lat = Jx.N(ip, "latitude", 0); lon = Jx.N(ip, "longitude", 0);
                    }
                    var ci = CultureInfo.InvariantCulture;
                    string url = "https://api.open-meteo.com/v1/forecast?latitude=" + lat.ToString(ci) + "&longitude=" + lon.ToString(ci) +
                        "&current=temperature_2m,apparent_temperature,weather_code,is_day,wind_speed_10m,relative_humidity_2m" +
                        "&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max,sunrise,sunset&timezone=auto&forecast_days=5";
                    var j = Store.Js.DeserializeObject(Http(url)) as Dictionary<string, object>;
                    if (j == null || !j.ContainsKey("current")) throw new Exception("no data");
                    res = new Dictionary<string, object> { { "at", Jx.Now() }, { "place", name }, { "cur", j["current"] }, { "daily", j["daily"] } };
                } catch (Exception e) { Log.Write("weather: " + e.Message); }
                try { ui.BeginInvoke((Action)(() => { busy = false; if (res != null) Store.SetJ("valo.weather", res); if (done != null) done(); })); } catch { busy = false; }
            });
        }
        public static string Http(string url) {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var rq = (HttpWebRequest)WebRequest.Create(url); rq.UserAgent = "valo-os"; rq.Timeout = 20000; rq.ReadWriteTimeout = 20000;
            using (var rs = rq.GetResponse()) using (var sr = new StreamReader(rs.GetResponseStream(), Encoding.UTF8)) return sr.ReadToEnd();
        }
        // sunrise / sunset today at the weather place, "HH:mm"
        public static bool Sun(out string rise, out string set) {
            rise = set = null;
            var d = Jx.D(Cached(), "daily"); var times = Jx.L(Jx.V(d, "time")); var r = Jx.L(Jx.V(d, "sunrise")); var s = Jx.L(Jx.V(d, "sunset"));
            if (r.Count == 0 || s.Count == 0) return false;
            string today = DateTime.Today.ToString("yyyy-MM-dd"); int i = 0;
            for (int k = 0; k < times.Count; k++) if (Convert.ToString(times[k]) == today) { i = k; break; }
            if (i >= r.Count || i >= s.Count) return false;
            string a = Convert.ToString(r[i]), b = Convert.ToString(s[i]);
            if (a.Length < 16 || b.Length < 16) return false;
            rise = a.Substring(11, 5); set = b.Substring(11, 5); return true;
        }
    }

    // ---------------------------------------------------------------- world clocks: IANA zones through Windows' ICU (Windows 10 1903+)
    static class Tz {
        [DllImport("icu.dll", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr ucal_open(string zone, int len, [MarshalAs(UnmanagedType.LPStr)] string locale, int type, ref int status);
        [DllImport("icu.dll", CallingConvention = CallingConvention.Cdecl)] static extern void ucal_close(IntPtr c);
        [DllImport("icu.dll", CallingConvention = CallingConvention.Cdecl)] static extern int ucal_get(IntPtr c, int field, ref int status);
        static readonly Dictionary<string, string> Win = new Dictionary<string, string> {
            { "Europe/Kyiv", "FLE Standard Time" }, { "Europe/Kiev", "FLE Standard Time" }, { "Europe/Bucharest", "GTB Standard Time" }, { "Europe/Prague", "Central Europe Standard Time" },
            { "Europe/Warsaw", "Central European Standard Time" }, { "Europe/Berlin", "W. Europe Standard Time" }, { "Europe/London", "GMT Standard Time" }, { "Europe/Paris", "Romance Standard Time" },
            { "Europe/Chisinau", "E. Europe Standard Time" }, { "America/New_York", "Eastern Standard Time" }, { "America/Los_Angeles", "Pacific Standard Time" }, { "Asia/Tokyo", "Tokyo Standard Time" } };
        static bool icuOk = true;
        // minutes ahead of UTC right now; null when the zone is unknown
        public static int? Offset(string iana) {
            if (icuOk) {
                try {
                    int st = 0; IntPtr c = ucal_open(iana, iana.Length, null, 1, ref st);
                    if (c != IntPtr.Zero && st <= 0) { int z = ucal_get(c, 15, ref st), dst = ucal_get(c, 16, ref st); ucal_close(c); if (st <= 0) return (z + dst) / 60000; }
                    else if (c != IntPtr.Zero) ucal_close(c);
                } catch { icuOk = false; }
            }
            string id; if (Win.TryGetValue(iana, out id)) try { return (int)TimeZoneInfo.FindSystemTimeZoneById(id).GetUtcOffset(DateTime.UtcNow).TotalMinutes; } catch { }
            return null;
        }
        public static List<object[]> Clocks() {
            var l = new List<object[]>();
            foreach (var x in Jx.L(Store.J("valo.clocks"))) { var a = x as IList; if (a != null && a.Count >= 2) l.Add(new object[] { Convert.ToString(a[0]), Convert.ToString(a[1]) }); }
            if (Store.J("valo.clocks") == null) l = new List<object[]> { new object[] { "Київ", "Europe/Kyiv" }, new object[] { "Бухарест", "Europe/Bucharest" }, new object[] { "Прага", "Europe/Prague" }, new object[] { "Варшава", "Europe/Warsaw" } };
            return l;
        }
    }

    // ---------------------------------------------------------------- calendar: .ics link (prefs.ics) -> valo.ics {at, url, events:[{s, t, allDay}]}
    static class Ics {
        static volatile bool busy;
        public static void Load(bool force, Control ui) {
            string url = Jx.S(Store.Obj("valo.prefs"), "ics", "");
            if (busy || string.IsNullOrEmpty(url)) return;
            var c = Store.Obj("valo.ics");
            if (!force && Jx.S(c, "url", "") == url && Jx.Now() - Jx.N(c, "at", 0) < 30 * 60e3) return;
            busy = true;
            ThreadPool.QueueUserWorkItem(_ => {
                List<object> ev = null;
                try {
                    string u = url.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase) ? "https://" + url.Substring(9) : url;
                    ev = Parse(Weather.Http(u));
                } catch (Exception e) { Log.Write("ics: " + e.Message); }
                try { ui.BeginInvoke((Action)(() => { busy = false; if (ev != null) Store.SetJ("valo.ics", new Dictionary<string, object> { { "at", Jx.Now() }, { "url", url }, { "events", ev } }); })); } catch { busy = false; }
            });
        }
        static bool Date(string v, out double t, out bool allDay) {
            t = 0; allDay = false;
            var m = Regex.Match(v, @"(\d{4})(\d{2})(\d{2})(?:T(\d{2})(\d{2})(\d{2})(Z)?)?");
            if (!m.Success) return false;
            int y = int.Parse(m.Groups[1].Value), mo = int.Parse(m.Groups[2].Value), d = int.Parse(m.Groups[3].Value);
            if (!m.Groups[4].Success) { allDay = true; t = Jx.Ms(new DateTime(y, mo, d, 0, 0, 0, DateTimeKind.Local)); return true; }
            var dt = new DateTime(y, mo, d, int.Parse(m.Groups[4].Value), int.Parse(m.Groups[5].Value), int.Parse(m.Groups[6].Value), m.Groups[7].Success ? DateTimeKind.Utc : DateTimeKind.Local);
            t = Jx.Ms(dt); return true;
        }
        public static List<object> Parse(string text) {
            var lines = Regex.Replace(text, @"\r?\n[ \t]", "").Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
            var raw = new List<Dictionary<string, object>>(); Dictionary<string, object> ev = null;
            foreach (string l in lines) {
                if (l == "BEGIN:VEVENT") ev = new Dictionary<string, object>();
                else if (l == "END:VEVENT") { if (ev != null && ev.ContainsKey("s")) raw.Add(ev); ev = null; }
                else if (ev != null) {
                    int i = l.IndexOf(':'); if (i < 0) continue;
                    string key = l.Substring(0, i).Split(';')[0], val = l.Substring(i + 1);
                    if (key == "DTSTART") { double t; bool ad; if (Date(val, out t, out ad)) { ev["s"] = t; ev["allDay"] = ad; } }
                    else if (key == "SUMMARY") ev["t"] = val.Replace("\\,", ",").Replace("\\n", " ").Replace("\\;", ";");
                    else if (key == "RRULE") ev["r"] = val;
                }
            }
            // weekly / daily / yearly repeats: the next occurrences in the coming 60 days
            double now = Jx.Now(), until = now + 60 * 864e5, from = now - 40 * 864e5; var res = new List<Dictionary<string, object>>();
            foreach (var e in raw) {
                double s = (double)e["s"]; string r = e.ContainsKey("r") ? (string)e["r"] : null;
                if (r == null) { if (s > from && s < until) res.Add(e); continue; }
                double step = r.Contains("FREQ=WEEKLY") ? 7 * 864e5 : r.Contains("FREQ=DAILY") ? 864e5 : r.Contains("FREQ=YEARLY") ? 0 : -1;
                if (step > 0) { for (double t = s; t < until; t += step) if (t > from) res.Add(Jx.Merge(e, new Dictionary<string, object> { { "s", t } })); }
                else if (step == 0) {
                    DateTime d0 = Jx.Local(s);
                    for (int y = DateTime.Today.Year; y <= DateTime.Today.Year + 1; y++) {
                        try { double t = Jx.Ms(new DateTime(y, d0.Month, d0.Day, d0.Hour, d0.Minute, 0, DateTimeKind.Local)); if (t < until) res.Add(Jx.Merge(e, new Dictionary<string, object> { { "s", t } })); } catch { }
                    }
                }
            }
            return res.OrderBy(e => (double)e["s"]).Take(400).Select(e => { e.Remove("r"); return (object)e; }).ToList();
        }
    }

    // ---------------------------------------------------------------- modes (profiles.js)
    static class Modes {
        public static readonly Dictionary<string, string> POWER = new Dictionary<string, string> {
            { "eff", "961cc777-2547-4f9d-8174-7d86181b8a7a" }, { "balanced", "00000000-0000-0000-0000-000000000000" }, { "perf", "ded574b5-45a0-4f42-8737-46345c09c238" } };
        static readonly string[][] DEF = {
            new[] { "work", "Робота", "983254", "latte", "1", "balanced", "0" }, new[] { "games", "Ігри", "983703", "night", "1", "perf", "1" },
            new[] { "rest", "Відпочинок", "986926", "sakura", "0", "balanced", "0" }, new[] { "travel", "В дорозі", "983069", "graphite", "0", "eff", "1" } };
        public static string Active() { var p = Jx.D(Store.Obj("valo.prefs"), "profiles"); return Jx.V(p, "active") == null ? null : Jx.S(p, "active", null); }
        // id -> merged settings (defaults + the user's)
        public static List<KeyValuePair<string, Dictionary<string, object>>> List() {
            var user = Jx.D(Jx.D(Store.Obj("valo.prefs"), "profiles"), "list");
            var l = new List<KeyValuePair<string, Dictionary<string, object>>>();
            foreach (var d in DEF) {
                var m = new Dictionary<string, object> { { "name", d[1] }, { "glyph", int.Parse(d[2]) }, { "theme", d[3] }, { "dnd", d[4] == "1" }, { "power", d[5] }, { "dockHide", d[6] == "1" }, { "apps", new object[0] }, { "wifi", "" } };
                l.Add(new KeyValuePair<string, Dictionary<string, object>>(d[0], Jx.Merge(m, Jx.D(user, d[0]))));
            }
            return l;
        }
        public static void SaveProfiles(Dictionary<string, object> patch) {
            var pr = Store.Obj("valo.prefs"); pr["profiles"] = Jx.Merge(Jx.D(pr, "profiles"), patch); Store.SetJ("valo.prefs", pr);
        }
        public static void SetMode(string id, Dictionary<string, object> patch) {
            var p = Jx.D(Store.Obj("valo.prefs"), "profiles"); var list = Jx.D(p, "list");
            list[id] = Jx.Merge(Jx.D(list, id), patch); SaveProfiles(new Dictionary<string, object> { { "list", list } });
        }
        public static void Apply(string id) {
            if (string.IsNullOrEmpty(id)) { SaveProfiles(new Dictionary<string, object> { { "active", null } }); return; }
            var hit = List().FirstOrDefault(x => x.Key == id); if (hit.Value == null) return; var m = hit.Value;
            var patch = new Dictionary<string, object>();
            string th = Jx.S(m, "theme", ""); if (th != "") patch["id"] = th;
            if (Jx.V(m, "dockHide") != null) { bool h = Jx.B(m, "dockHide", false); patch["dockOverlap"] = h; patch["dockHide"] = h; }
            var t = Themes.Save(patch);
            if (th != "" && th != "custom" && Jx.B(t, "wallSync", true)) Hub.Ps("valo-wallpaper.ps1", "-Theme " + Themes.WallOf(th));
            Hub.Ps("valo-game.ps1", "-Dnd " + (Jx.B(m, "dnd", false) ? "1" : "0"));
            string pw; if (POWER.TryGetValue(Jx.S(m, "power", ""), out pw)) Hub.Ps("valo-power.ps1", "-Set " + pw);
            foreach (var a in Jx.L(Jx.V(m, "apps"))) try { Process.Start("explorer.exe", "shell:AppsFolder\\" + Convert.ToString(a)); } catch { }
            SaveProfiles(new Dictionary<string, object> { { "active", id } });
        }
    }

    // ---------------------------------------------------------------- the hub
    static class Hub {
        static readonly string flag = Path.Combine(Paths.Data, "hub-cs");
        public static bool Enabled { get { return File.Exists(flag); } }
        public static bool Active;
        static Control ui;
        static Process helper; static StreamWriter stdin; static readonly object gate = new object();
        static readonly Dictionary<string, Dictionary<string, object>> ev = new Dictionary<string, Dictionary<string, object>>();
        static System.Windows.Forms.Timer timer; static int tick;
        public static event Action<string, Dictionary<string, object>> Event;   // helper events for the C# parts (idle, desktop, sys...)

        // ---- start (bar process, UI thread)
        public static void Init() {
            if (!Enabled) return;
            Store.Load();
            if (!Store.Has("valo.theme") && !Store.Has("valo.prefs")) Log.Write("hub: fresh settings");
            ui = new Control(); ui.CreateControl(); var h = ui.Handle;
            Active = true;
            StopZebar();
            StartHelper();
            timer = new System.Windows.Forms.Timer { Interval = 1000 };
            timer.Tick += (a, b) => { try { Tick(); } catch (Exception e) { Log.Write("hub tick: " + e); } };
            timer.Start();
            Ps("valo-wallpaper.ps1", "-Library", j => { if (Jx.N(j as Dictionary<string, object>, "added", 0) > 0) { var t = Themes.Cur(); if (!Jx.B(t, "wallSync", true) && Jx.S(t, "wallPick", "") != "") Ps("valo-wallpaper.ps1", "-Theme " + Jx.S(t, "wallPick", "")); else WallSync(); } });
            UpdateNews();
            Application.ApplicationExit += (a, b) => { Store.Flush(); };
            Prof.Start(Thread.CurrentThread);
            Log.Write("hub on");
        }
        static void StopZebar() {
            foreach (var p in Process.GetProcessesByName("zebar")) { try { p.Kill(); } catch { } p.Dispose(); }
        }

        // ---- the helper (valo-shell.ps1): hotkeys, Alt+Tab, clipboard, windows for the dock, game / idle / desktops...
        static void StartHelper() {
            try {
                var si = new ProcessStartInfo("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + Path.Combine(Paths.Pack, "valo-shell.ps1") + "\"") {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, StandardOutputEncoding = new UTF8Encoding(false) };
                si.EnvironmentVariables["VALO_HUB"] = "exe";
                var p = Process.Start(si);
                lock (gate) { helper = p; stdin = new StreamWriter(p.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" }; }
                Log.Write("hub: helper " + p.Id);
                new Thread(() => Read(p)) { IsBackground = true }.Start();
                lastCol = lastFeat = lastBar = lastPrefs = lastState = ""; lastWarm = -1;
                Send("taskbar " + (Store.Get("valo.taskbarHide") == "0" ? "show" : "hide"));
                SyncTheme(); SyncPrefs();
            } catch (Exception e) { Log.Write("hub: helper failed " + e.Message); }
        }
        static void Read(Process p) {
            try {
                string line;
                while ((line = p.StandardOutput.ReadLine()) != null) {
                    if (!line.StartsWith("{")) continue;
                    Dictionary<string, object> m = null; try { m = Store.Js.Deserialize<Dictionary<string, object>>(line); } catch { }
                    if (m == null) continue;
                    try { ui.BeginInvoke((Action)(() => OnEvent(m))); } catch { }
                }
            } catch { }
            try { ui.BeginInvoke((Action)(() => { Log.Write("hub: helper exited"); lock (gate) { helper = null; stdin = null; } var t = new System.Windows.Forms.Timer { Interval = 2000 }; t.Tick += (a, b) => { t.Stop(); t.Dispose(); StartHelper(); }; t.Start(); })); } catch { }
        }
        public static void Send(string cmd) { lock (gate) { try { if (stdin != null) stdin.WriteLine(cmd); } catch (Exception e) { Log.Write("hub send: " + e.Message); } } }

        static readonly string[] EvKeep = { "audio", "mic", "desktop", "sys", "warm", "idle", "game", "desks", "bt", "lang", "privacy", "net", "rec", "backup", "dlsort", "ffmpeg", "media" };
        static void OnEvent(Dictionary<string, object> m) {
            string ty = Jx.S(m, "type", "");
            if (ty == "barcmd") { Cmd(Jx.D(m, "m")); return; }
            if (ty == "game") OnGame(Jx.B(m, "on", false));
            if (Array.IndexOf(EvKeep, ty) >= 0) { m["ts"] = Jx.Now(); ev[ty] = m; }
            if (Event != null) try { Event(ty, m); } catch (Exception e) { Log.Write("hub event " + ty + ": " + e.Message); }
        }
        public static Dictionary<string, object> Ev(string k) { Dictionary<string, object> d; return ev.TryGetValue(k, out d) ? d : null; }

        static bool gameOn;
        static void OnGame(bool on) { if (on == gameOn) return; gameOn = on; Ps("valo-game.ps1", on ? "-On" : "-Off"); }

        // ---- theme + features + preferences for the helper's own windows and hooks
        static string lastCol = "", lastFeat = "", lastBar = "", lastPrefs = "", lastState = ""; static int lastWarm = -1;
        static void SyncTheme() {
            var t = Themes.Cur(); var v = Themes.Vars(t);
            string col = "colors " + v["solid"] + " " + v["text"] + " " + v["accent"] + " " + v["muted"];
            if (col != lastCol) { lastCol = col; Send(col); }
            var f = Store.Obj("valo.features");
            // the Win+. emoji picker was a web widget: in valo.exe mode Windows' own (colour) emoji panel takes Win+.
            string fs = "features alttab=" + (Jx.B(f, "alttab", true) ? 1 : 0) + " clip=" + (Jx.B(f, "clip", true) ? 1 : 0) + " shot=" + (Jx.B(f, "shot", true) ? 1 : 0) + " emoji=0";
            if (fs != lastFeat) { lastFeat = fs; Send(fs); }
            string bs = "barstyle " + (Jx.B(t, "sticky", false) ? 1 : 0);
            if (bs != lastBar) { lastBar = bs; Send(bs); }
        }
        static void SyncPrefs() {
            var p = Store.Obj("valo.prefs");
            var c = Jx.L(Jx.V(p, "corners")).Cast<object>().Select(x => Convert.ToString(x)).ToList(); if (c.Count < 4) c = new List<string> { "menu", "none", "none", "desktop" };
            Func<string, bool, int> on = (k, def) => Jx.B(p, k, def) ? 1 : 0;
            var lines = new List<string> { "corners " + string.Join(" ", c.Take(4)), "gameauto " + on("gameAuto", true), "saver " + (int)Jx.N(p, "saverMin", 0), "zones " + Jx.S(p, "zones", "halves"), "deskicons " + on("deskIcons", false) };
            lines.Add("feat2 lang=" + on("langChip", true) + " privacy=" + on("privacy", true) + " net=" + on("netChip", false) + " ocr=" + on("ocr", true) + " tr=" + on("translate", true) + " rec=" + on("rec", true) + " dlsort=" + on("dlSort", false) + " dlclean=" + on("dlClean", false) + " console=" + on("console", true));
            lines.Add("trtarget " + Jx.S(p, "trTarget", "uk")); lines.Add("recfmt " + Jx.S(p, "recFormat", "mp4"));
            var b = Jx.D(p, "backup"); var folders = Jx.L(Jx.V(b, "folders")).Cast<object>().Select(x => Convert.ToString(x)).ToList(); if (folders.Count == 0) folders = new List<string> { "Documents", "Desktop", "Pictures" };
            lines.Add("backup " + (Jx.B(b, "on", false) ? 1 : 0) + " " + (int)Jx.N(b, "hour", 20) + " " + string.Join("|", folders) + " " + Jx.S(b, "target", ""));
            string sig = string.Join("|", lines);
            if (sig != lastPrefs && stdin != null) { lastPrefs = sig; foreach (var l in lines) Send(l); }
            SyncWarm();
        }
        static int WarmNow() {
            var w = Jx.D(Store.Obj("valo.prefs"), "warm"); string mode = Jx.S(w, "mode", "off"); int val = (int)Jx.N(w, "value", 40); if (val <= 0) val = 40;
            if (mode == "on") return val;
            if (mode != "schedule") return 0;
            int a = ToM(Jx.S(w, "from", "21:00")), b = ToM(Jx.S(w, "to", "07:00")), m = DateTime.Now.Hour * 60 + DateTime.Now.Minute;
            bool inside = a < b ? (m >= a && m < b) : (m >= a || m < b);
            return inside ? val : 0;
        }
        static void SyncWarm() { int v = WarmNow(); if (v != lastWarm && stdin != null) { lastWarm = v; Send("warm " + v); } }
        static int ToM(string s) { var p = (s ?? "").Split(':'); int h = 0, mm = 0; if (p.Length > 0) int.TryParse(p[0], out h); if (p.Length > 1) int.TryParse(p[1], out mm); return h * 60 + mm; }

        // ---- every second
        static void Tick() {
            tick++;
            SyncBar();
            if (tick % 2 == 0) Store.Flush();
            // Zebar started by something else (an old Run entry, a script) would start a second helper: they fight over hooks
            if (tick % 10 == 9 && Process.GetProcessesByName("zebar").Length > 0) { Log.Write("hub: Zebar was started, stopping it"); StopZebar(); }
            if (tick % 15 == 3) Reminders();
            if (tick % 20 == 5) WifiAuto();
            if (tick % 60 == 7) { SyncWarm(); AutoTheme(); }
            if (tick % 300 == 11 || tick == 4) Weather.Refresh(false, ui, null);
            if (tick % 600 == 13 || tick == 6) Ics.Load(false, ui);
            if (tick % 3600 == 30) CheckUpdate(false);
        }
        public static void Changed() { SyncTheme(); SyncPrefs(); SyncBar(); }

        // ---- bar-state.json: everything the C# bar, dock, menu, settings, control centre and apps show
        static void SyncBar() {
            string s; try { s = Store.Js.Serialize(BarState()); } catch (Exception e) { Log.Write("hub state: " + e.Message); return; }
            if (s == lastState) return; lastState = s;
            try {
                string f = Path.Combine(Paths.Data, "bar-state.json"), tmp = f + ".tmp";
                File.WriteAllText(tmp, s, new UTF8Encoding(false));
                if (File.Exists(f)) File.Replace(tmp, f, null); else File.Move(tmp, f);
            } catch (Exception e) { Log.Write("hub state write: " + e.Message); lastState = ""; }
        }
        static readonly CultureInfo UK = new CultureInfo("uk-UA");
        static Dictionary<string, object> BarState() {
            var t = Themes.Cur(); var th = Themes.Find(Jx.S(t, "id", ""));
            var clocks = Tz.Clocks(); DateTime utc = DateTime.UtcNow;
            int here = (int)TimeZoneInfo.Local.GetUtcOffset(utc).TotalMinutes;
            var tip = new List<string>(); var cl = new List<object>();
            foreach (var c in clocks) {
                string n = (string)c[0], tz = (string)c[1]; int? off = Tz.Offset(tz);
                string tm = off == null ? "--:--" : utc.AddMinutes(off.Value).ToString("HH:mm"); string diff = "";
                if (off != null) { int dh = (int)Math.Round((off.Value - here) / 60.0); diff = dh == 0 ? "як тут" : (dh > 0 ? "+" : "") + dh + " год"; }
                tip.Add(off == null ? n : n + "  " + tm); cl.Add(new Dictionary<string, object> { { "n", n }, { "t", tm }, { "diff", diff } });
            }
            var w = Weather.Cached(); Dictionary<string, object> weather = null, wx = null;
            var cur = Jx.D(w, "cur");
            if (cur.Count > 0) {
                int code = (int)Jx.N(cur, "weather_code", 0); bool day = Jx.N(cur, "is_day", 1) != 0;
                string temp = Math.Round(Jx.N(cur, "temperature_2m", 0)) + "°", place = Jx.S(w, "place", "");
                weather = new Dictionary<string, object> { { "glyph", Weather.Glyph(code, day) }, { "text", Weather.Text(code) }, { "temp", temp },
                    { "tip", place + ": " + Weather.Text(code) + ", " + temp + " (відчувається " + Math.Round(Jx.N(cur, "apparent_temperature", 0)) + "°)\nклік — прогноз" } };
                var dl = Jx.D(w, "daily"); var days = new List<object>(); var tl = Jx.L(Jx.V(dl, "time"));
                string[] wd = { "нд", "пн", "вт", "ср", "чт", "пт", "сб" };
                for (int i = 0; i < tl.Count; i++) {
                    Func<string, double> at = k => { var l = Jx.L(Jx.V(dl, k)); try { return i < l.Count && l[i] != null ? Convert.ToDouble(l[i], CultureInfo.InvariantCulture) : 0; } catch { return 0; } };
                    DateTime dd; DateTime.TryParse(Convert.ToString(tl[i]), CultureInfo.InvariantCulture, DateTimeStyles.None, out dd);
                    int dc = (int)at("weather_code");
                    days.Add(new Dictionary<string, object> { { "d", i == 0 ? "сьогодні" : wd[(int)dd.DayOfWeek] }, { "glyph", Weather.Glyph(dc, true) }, { "text", Weather.Text(dc) }, { "max", Math.Round(at("temperature_2m_max")) }, { "min", Math.Round(at("temperature_2m_min")) }, { "pop", at("precipitation_probability_max") } });
                }
                wx = new Dictionary<string, object> { { "place", place }, { "glyph", Weather.Glyph(code, day) }, { "text", Weather.Text(code) }, { "temp", Math.Round(Jx.N(cur, "temperature_2m", 0)) }, { "feels", Math.Round(Jx.N(cur, "apparent_temperature", 0)) },
                    { "wind", Math.Round(Jx.N(cur, "wind_speed_10m", 0)) }, { "hum", Jx.V(cur, "relative_humidity_2m") }, { "days", days } };
            }
            var evs = new Dictionary<string, object>(); foreach (var k in new[] { "lang", "privacy", "net", "rec", "mic", "game" }) evs[k] = Ev(k);
            var ics = Jx.L(Jx.V(Store.Obj("valo.ics"), "events")).Cast<object>().Where(e => Jx.N(e as Dictionary<string, object>, "s", 0) > Jx.Now() - 40 * 864e5).Take(80).ToList();
            var prefs = Store.Obj("valo.prefs");
            var modes = Modes.List().Select(x => (object)new Dictionary<string, object> { { "id", x.Key }, { "name", x.Value["name"] }, { "glyph", x.Value["glyph"] } }).ToList();
            return new Dictionary<string, object> {
                { "theme", t }, { "vars", Themes.Vars(t) }, { "glass", th != null && th.Glass }, { "prefs", prefs }, { "pomo", Store.J("valo.pomo") },
                { "clocksTip", string.Join("\n", tip) }, { "weather", weather }, { "ev", evs }, { "themes", Themes.List(t) },
                { "features", Store.Obj("valo.features") }, { "taskbarHide", Store.Get("valo.taskbarHide") != "0" }, { "sounds", Store.Get("valo.sounds") == "1" }, { "lang", Store.Get("valo.lang") ?? "uk" },
                { "day", new Dictionary<string, object> { { "notes", Store.Get("valo.notes") ?? "" }, { "reminders", Store.J("valo.reminders") ?? new object[0] }, { "ics", ics }, { "hasIcs", Jx.S(prefs, "ics", "") != "" }, { "wx", wx }, { "clocks", cl } } },
                { "modes", new Dictionary<string, object> { { "active", Modes.Active() }, { "list", modes } } },
                { "travel", Store.Get("valo.travel") == "1" }, { "ssid", Store.Get("valo.ssid") ?? "" }, { "upd", Store.J("valo.upd") }, { "channel", Store.Get("valo.channel") ?? "stable" },
                { "pins", Store.J("valo.pins") ?? new object[0] }, { "filesDefault", Store.Get("valo.filesDefault") == "1" }, { "hub", "exe" },
                { "console", new Dictionary<string, object> { { "hidden", Store.J("valo.console.hidden") ?? new object[0] }, { "recent", Store.J("valo.console.recent") ?? new Dictionary<string, object>() },
                    { "showHidden", Store.Get("valo.console.showHidden") == "1" }, { "sounds", Store.Get("valo.console.sounds") != "0" } } } };
        }

        // ---- commands from the C# bar, dock, menu, settings, control centre, apps (Bridge.Send -> here directly, or via the helper's inbox)
        public static void Cmd(string cmd, string arg) { Cmd(new Dictionary<string, object> { { "cmd", cmd }, { "arg", arg } }); }
        public static void Post(string cmd, string arg) { try { ui.BeginInvoke((Action)(() => { try { Cmd(cmd, arg); } catch (Exception e) { Log.Write("hub cmd " + cmd + ": " + e); } })); } catch { } }
        static void Cmd(Dictionary<string, object> m) {
            string cmd = Jx.S(m, "cmd", ""), arg = Jx.S(m, "arg", null);
            switch (cmd) {
                case "menu": StartMenu.Toggle("main"); break;
                case "menuSettings": ValoSettings.Show("adv"); break;
                case "menuHealth": ValoSettings.Show("health"); break;
                case "cc": ValoCc.Toggle("quick"); break;
                case "console": ValoConsole.Toggle(); break;
                case "helper": if (!string.IsNullOrEmpty(arg)) Send(arg); break;
                case "pomo": Store.Set("valo.pomo", string.IsNullOrEmpty(arg) ? null : arg); break;
                case "pins": if (!string.IsNullOrEmpty(arg)) Store.Set("valo.pins", arg); break;
                case "reminder": {
                    var r = Jx.L(Store.J("valo.reminders")).Cast<object>().ToList();
                    try { r.Add(Store.Js.DeserializeObject(arg)); } catch { }
                    Store.SetJ("valo.reminders", r.OrderBy(x => Jx.N(x as Dictionary<string, object>, "at", 0)).ToList()); break;
                }
                case "theme": { string id = Themes.Match(arg); if (id != null) { Themes.Save(new Dictionary<string, object> { { "id", id } }); WallSync(); } break; }
                case "mode": Modes.Apply(arg); break;
                case "travel": Travel(); break;
                case "set": Set(arg); break;
                case "notes": Store.Set("valo.notes", arg ?? ""); break;
                case "clocks": if (!string.IsNullOrEmpty(arg)) Store.Set("valo.clocks", arg); break;
                case "welcome": break;
                // the old Zebar switches (menucs, cccs, consolecs, ccclosed) mean nothing here
            }
            Changed();
        }
        static void Travel() {
            bool on = Store.Get("valo.travel") != "1";
            if (on) { var t = Themes.Cur(); Store.SetJ("valo.travelPrev", new Dictionary<string, object> { { "dockOverlap", Jx.B(t, "dockOverlap", false) }, { "dockHide", Jx.B(t, "dockHide", false) } }); Themes.Save(new Dictionary<string, object> { { "dockOverlap", true }, { "dockHide", true } }); }
            else Themes.Save(Store.Obj("valo.travelPrev"));
            Store.Set("valo.travel", on ? "1" : "0");
            Ps("valo-travel.ps1", on ? "-On" : "-Off");
        }
        // from the C# settings: {theme: patch, prefs: patch, features: patch, taskbarHide, sounds, lang, ls: {key: value|null}}
        static void Set(string arg) {
            Dictionary<string, object> o; try { o = Store.Js.Deserialize<Dictionary<string, object>>(arg); } catch { return; }
            if (o == null) return;
            var tp = Jx.V(o, "theme") as Dictionary<string, object>;
            if (tp != null) {
                if (Jx.S(tp, "id", "") == "custom" && Jx.V(Themes.Cur(), "custom") == null) tp["custom"] = new Dictionary<string, object>(Themes.CUSTOM_DEFAULT);
                Themes.Save(tp); if (tp.ContainsKey("id") || tp.ContainsKey("wallSync") || tp.ContainsKey("lockSync")) WallSync();
                if (tp.ContainsKey("auto")) Store.Set("valo.autoPeriod", null);
            }
            var pp = Jx.V(o, "prefs") as Dictionary<string, object>;
            if (pp != null) {
                var old = Store.Obj("valo.prefs"); string wOld = Store.Js.Serialize(Jx.V(old, "weather")), icsOld = Jx.S(old, "ics", "");
                var nw = Jx.Merge(old, pp); Store.SetJ("valo.prefs", nw);
                if (Store.Js.Serialize(Jx.V(nw, "weather")) != wOld) Weather.Refresh(true, ui, null);
                if (Jx.S(nw, "ics", "") != icsOld) Ics.Load(true, ui);
            }
            var fp = Jx.V(o, "features") as Dictionary<string, object>;
            if (fp != null) Store.SetJ("valo.features", Jx.Merge(Store.Obj("valo.features"), fp));
            if (o.ContainsKey("taskbarHide")) { bool hide = Jx.B(o, "taskbarHide", true); Store.Set("valo.taskbarHide", hide ? "1" : "0"); Send("taskbar " + (hide ? "hide" : "show")); }
            if (o.ContainsKey("sounds")) { bool on = Jx.B(o, "sounds", false); Store.Set("valo.sounds", on ? "1" : "0"); Ps("valo-sounds.ps1", on ? "-Enable" : "-Disable"); }
            if (o.ContainsKey("lang")) Store.Set("valo.lang", Jx.S(o, "lang", "uk"));
            var ls = Jx.V(o, "ls") as Dictionary<string, object>;
            if (ls != null) foreach (var kv in ls) if (kv.Key.StartsWith("valo.")) Store.Set(kv.Key, kv.Value == null ? null : (kv.Value is string ? (string)kv.Value : Store.Js.Serialize(kv.Value)));
        }
        // live wallpaper (and lock screen) follow the theme
        public static void WallSync() {
            var t = Themes.Cur(); string id = Jx.S(t, "id", "sakura"); if (id == "custom") return;
            if (Jx.B(t, "lockSync", false)) Ps("valo-wallpaper.ps1", "-Theme " + Themes.WallOf(id) + " -Lock");
            if (Jx.B(t, "wallSync", true)) Ps("valo-wallpaper.ps1", "-Theme " + Themes.WallOf(id));
        }

        // ---- reminders (valo.reminders: [{id, text, at}]) ring as Windows notifications
        static void Reminders() {
            double now = Jx.Now(); var all = Jx.L(Store.J("valo.reminders")).Cast<object>().ToList();
            var due = all.Where(r => Jx.N(r as Dictionary<string, object>, "at", 0) <= now).ToList();
            if (due.Count == 0) return;
            Store.SetJ("valo.reminders", all.Where(r => !due.Contains(r)).ToList());
            foreach (var r in due) Ps("valo-toast.ps1", "-Title " + PackPs.Arg("valo.os · нагадування") + " -Text " + PackPs.Arg(Jx.S(r as Dictionary<string, object>, "text", "Нагадування")));
        }
        // ---- Wi‑Fi: remember the network; a mode with this network turns on by itself
        static string lastSsid;
        static void WifiAuto() {
            string ssid = Net.Kind == 1 ? Net.Ssid ?? "" : "";
            if (ssid == lastSsid) return; lastSsid = ssid; Store.Set("valo.ssid", ssid);
            if (ssid == "" || !Jx.B(Store.Obj("valo.prefs"), "modesOn", true)) return;
            var hit = Modes.List().FirstOrDefault(x => Jx.S(x.Value, "wifi", "").Trim().Equals(ssid, StringComparison.OrdinalIgnoreCase));
            if (hit.Value != null && Modes.Active() != hit.Key) { Modes.Apply(hit.Key); Changed(); }
        }
        // ---- theme by time of day (theme.auto = {on, by: sun|time, day, night, dayAt, nightAt}); a manual pick stays until the next period
        public static Dictionary<string, object> AutoCfg() {
            return Jx.Merge(new Dictionary<string, object> { { "on", false }, { "by", "time" }, { "day", "aluminium" }, { "night", "space" }, { "dayAt", "07:00" }, { "nightAt", "20:00" } }, Jx.D(Themes.Cur(), "auto"));
        }
        static void AutoTheme() {
            var a = AutoCfg(); if (!Jx.B(a, "on", false)) return;
            string rise, set; bool sun = Jx.S(a, "by", "time") == "sun" && Weather.Sun(out rise, out set);
            if (!sun) { rise = Jx.S(a, "dayAt", "07:00"); set = Jx.S(a, "nightAt", "20:00"); } else Weather.Sun(out rise, out set);
            int d = ToM(rise), n = ToM(set), m = DateTime.Now.Hour * 60 + DateTime.Now.Minute;
            bool isDay = d < n ? (m >= d && m < n) : !(m >= n && m < d);
            DateTime start = DateTime.Today; if (!isDay && d < n && m < d) start = start.AddDays(-1);
            string period = (isDay ? "day" : "night") + ":" + start.ToString("yyyy-MM-dd");
            if (Store.Get("valo.autoPeriod") == period) return;
            Store.Set("valo.autoPeriod", period);
            string want = Jx.S(a, isDay ? "day" : "night", "");
            if (want != "" && Jx.S(Themes.Cur(), "id", "") != want) { Themes.Save(new Dictionary<string, object> { { "id", want } }); WallSync(); Changed(); }
        }

        // ---- updates: tell once what's new after an update; look for a new version every few hours
        static void UpdateNews() {
            Ps("valo-update.ps1", "-Current", j => {
                var r = j as Dictionary<string, object>; string cur = Jx.S(r, "current", null); if (cur == null) return;
                string seen = Store.Get("valo.seenVersion"); Store.Set("valo.seenVersion", cur);
                var upd = Store.Obj("valo.upd"); upd["current"] = cur;
                if (seen != null && seen != cur) {
                    var notes = Jx.L(Jx.V(r, "notes")).Cast<object>().Select(x => Convert.ToString(x)).ToList();
                    upd = new Dictionary<string, object> { { "current", cur }, { "available", false }, { "news", notes } };
                    Ps("valo-toast.ps1", "-Title " + PackPs.Arg("valo.os оновлено до " + cur) + " -Text " + PackPs.Arg(string.Join(" · ", notes.Take(3))));
                }
                Store.SetJ("valo.upd", upd);
                CheckUpdate(false);
            });
        }
        public static void CheckUpdate(bool force) {
            double last; double.TryParse(Store.Get("valo.updCheckedAt") ?? "0", NumberStyles.Float, CultureInfo.InvariantCulture, out last);
            if (!force && Jx.Now() - last < 6 * 3600e3) return;
            Store.Set("valo.updCheckedAt", Jx.Now().ToString(CultureInfo.InvariantCulture));
            Ps("valo-update.ps1", "-Check -Channel " + (Store.Get("valo.channel") ?? "stable"), j => {
                var r = j as Dictionary<string, object>; if (r == null) return;
                var upd = Store.Obj("valo.upd"); upd["current"] = Jx.V(r, "current") ?? upd.GetValueOrNull("current");
                upd["latest"] = Jx.V(r, "latest"); upd["available"] = Jx.B(r, "available", false); upd["notes"] = Jx.V(r, "notes"); upd["error"] = Jx.V(r, "error");
                Store.SetJ("valo.upd", upd);
            });
        }

        // ---- pack scripts, hidden
        public static void Ps(string file, string args) { Ps(file, args, null); }
        public static void Ps(string file, string args, Action<object> done) {
            if (ui == null) { Bridge.Ps(file, args); return; }
            PackPs.Run(ui, file, args, done);
        }

        // ---- valo.exe hub install|remove|status
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        static readonly string zebarRun = Path.Combine(Paths.Data, "hub-zebar-run.txt");
        public static string Command(string sub) {
            if (sub == "install") {
                Directory.CreateDirectory(Paths.Data);
                if (!File.Exists(Path.Combine(Paths.Data, "store.json")) && !File.Exists(Path.Combine(Paths.Data, "store-export.json")) && W.Running("zebar"))
                    return "{\"ok\":false,\"error\":\"settings not exported yet (Zebar hub.html exports them within 15 s)\"}";
                File.WriteAllText(flag, DateTime.Now.ToString("s"));
                using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey)) {
                    object z = k.GetValue("valo-bar"); if (z != null) { File.WriteAllText(zebarRun, Convert.ToString(z)); k.DeleteValue("valo-bar", false); }
                    k.SetValue("valo-core", "\"" + Paths.Exe + "\" bar");
                }
                if (Bar.Running()) Bar.Restart(); else Process.Start(new ProcessStartInfo(Paths.Exe, "bar") { UseShellExecute = true });
                return "{\"ok\":true,\"hub\":\"valo.exe\"}";
            }
            if (sub == "remove") {
                try { File.Delete(flag); } catch { }
                using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey)) {
                    string z = File.Exists(zebarRun) ? File.ReadAllText(zebarRun).Trim() : "\"" + Paths.Zebar + "\"";
                    if (File.Exists(Paths.Zebar)) k.SetValue("valo-bar", z);
                }
                if (Bar.Running()) Bar.Restart();
                if (File.Exists(Paths.Zebar) && !W.Running("zebar")) Process.Start(new ProcessStartInfo(Paths.Zebar) { UseShellExecute = true });
                return "{\"ok\":true,\"hub\":\"zebar\"}";
            }
            return "{\"ok\":true,\"enabled\":" + Json.Bool(Enabled) + ",\"store\":" + Json.Bool(File.Exists(Path.Combine(Paths.Data, "store.json"))) + "}";
        }
    }

    static class DictExt {
        public static object GetValueOrNull(this Dictionary<string, object> d, string k) { object o; return d != null && d.TryGetValue(k, out o) ? o : null; }
    }
}
