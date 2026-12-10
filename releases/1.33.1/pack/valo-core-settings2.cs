// valo.exe — the "Розширені" settings page in C# (1.33.0): what only the old Zebar settings page had.
// Own theme colours, theme by time of day, modes, the live wallpaper, Files, kiosk, file backups, settings backup,
// GitHub sync, update rollback. Values live in the hub's store (valo.exe is the hub; without it the old page opens).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace Valo {
    partial class SettingsForm {
        string advMsgSet, advMsgSync, advMsgBk, advMsgRb; DateTime rbArm; object filesSt; bool filesBusy, filesAsked;

        static string HexOf(Color c) { return "#" + c.R.ToString("x2") + c.G.ToString("x2") + c.B.ToString("x2"); }
        static string[][] ThemeOpts(bool withCustom) {
            var l = new List<string>(); foreach (var t in Valo.Themes.All) { l.Add(t.Id); l.Add(t.Name); }
            if (withCustom) { l.Add("custom"); l.Add("Своя"); }
            return O(l.ToArray());
        }
        static string[][] HalfHours() { var l = new List<string>(); for (int h = 0; h < 24; h++) foreach (int m in new[] { 0, 30 }) { string t = h.ToString("00") + ":" + m.ToString("00"); l.Add(t); l.Add(t); } return O(l.ToArray()); }

        void AdvRows(List<SRow> L) {
            if (!Hub.Active) { L.Add(Note("Ці налаштування на сторінці Zebar.")); L.Add(Link("Відкрити розширені налаштування", null, () => Bridge.Send("menuSettings", null))); return; }

            // ---- own theme
            var cur = Valo.Themes.Cur(); var cu = Jx.Merge(Valo.Themes.CUSTOM_DEFAULT, Jx.D(cur, "custom"));
            Action<string, object> setC = (k, v) => { cu[k] = v; SetTheme("custom", new Dictionary<string, object>(cu)); };
            L.Add(Head("Своя тема"));
            bool isCustom = Jx.S(cur, "id", "") == "custom";
            L.Add(Button(isCustom ? "Своя тема увімкнена" : "Використати свою тему", "кольори нижче; інші теми — на сторінці «Вигляд»", isCustom ? "Готово" : "Увімкнути", () => { if (!isCustom) SetTheme("id", "custom"); }));
            foreach (var c in new[] { new[] { "solid", "Тло", "панелі, меню, вікна" }, new[] { "accent", "Акцент", "кнопки, перемикачі, виділення" }, new[] { "accent2", "Другий акцент", "наведення, попередження" }, new[] { "text", "Текст", null } }) {
                string k = c[0], hex = Jx.S(cu, k, "#888888");
                L.Add(Button(c[1], c[2], hex.ToUpperInvariant(), () => {
                    using (var d = new ColorDialog { FullOpen = true, AnyColor = true, Color = Theme.Css(hex, Color.Gray) })
                        if (d.ShowDialog(this) == DialogResult.OK) setC(k, HexOf(d.Color));
                }));
            }
            L.Add(Choice("Заокруглення", null, O("0", "Без заокруглень", "6", "Ледь", "12", "Звичайне", "18", "Кругле", "24", "Дуже кругле"), () => ((int)(Math.Round(Jx.N(cu, "radius", 12) / 6) * 6)).ToString(), v => setC("radius", int.Parse(v))));
            L.Add(Choice("Непрозорість панелі", null, O("70", "70%", "80", "80%", "92", "92%", "100", "100%"), () => new[] { 70, 80, 92, 100 }.OrderBy(a => Math.Abs(a - Jx.N(cu, "alpha", 92))).First().ToString(), v => setC("alpha", int.Parse(v))));
            L.Add(Button("Скинути кольори", null, "Скинути", () => SetTheme("custom", new Dictionary<string, object>(Valo.Themes.CUSTOM_DEFAULT))));

            // ---- theme by time of day
            var au = Hub.AutoCfg(); Action<string, object> setA = (k, v) => { au[k] = v; SetTheme("auto", new Dictionary<string, object>(au)); };
            L.Add(Head("Тема за часом доби"));
            L.Add(Sw("Змінювати тему вдень і ввечері", "ручний вибір теми діє до наступної зміни дня й вечора", () => Jx.B(au, "on", false), v => setA("on", v)));
            if (Jx.B(au, "on", false)) {
                L.Add(Seg("Коли", Jx.S(au, "by", "time") == "sun" ? "схід і захід сонця там, де ви зараз (з погоди)" : null, O("sun", "За сонцем", "time", "За часом"), () => Jx.S(au, "by", "time"), v => setA("by", v)));
                L.Add(Choice("Денна тема", null, ThemeOpts(true), () => Jx.S(au, "day", "aluminium"), v => setA("day", v)));
                L.Add(Choice("Вечірня тема", null, ThemeOpts(true), () => Jx.S(au, "night", "space"), v => setA("night", v)));
                if (Jx.S(au, "by", "time") == "time") {
                    L.Add(Choice("День з", null, HalfHours(), () => Jx.S(au, "dayAt", "07:00"), v => setA("dayAt", v)));
                    L.Add(Choice("Вечір з", null, HalfHours(), () => Jx.S(au, "nightAt", "20:00"), v => setA("nightAt", v)));
                }
            }

            // ---- live wallpaper
            L.Add(Head("Живі шпалери"));
            bool sync = Jx.B(cur, "wallSync", true); string pick = Jx.S(cur, "wallPick", "");
            var wl = new List<string> { "sync", "Під тему (змінюються з темою)" };
            foreach (var t in Valo.Themes.All.GroupBy(t => t.Wall).Select(g => g.First())) { wl.Add(t.Wall); wl.Add("«" + (Valo.Themes.Find(t.Wall) ?? t).Name + "»"); }
            foreach (var d in new[] { new[] { "pulse", "Пульс (точки під музику)" }, new[] { "orbit", "Орбіта (точки під музику)" }, new[] { "field", "Поле (точки під музику)" } }) { wl.Add(d[0]); wl.Add(d[1]); }
            L.Add(Choice("Шпалери", "потрібен Lively Wallpaper", O(wl.ToArray()), () => sync || pick == "" ? "sync" : pick, v => {
                if (v == "sync") { SetTheme("wallSync", true); return; }
                Send("theme", new Dictionary<string, object> { { "wallSync", false }, { "wallPick", v } });
                Hub.Ps("valo-wallpaper.ps1", "-Theme " + v);
            }));

            // ---- modes
            L.Add(Head("Режими"));
            L.Add(Note("Тема, «не турбувати», живлення й док для кожного режиму. Режим із мережею Wi‑Fi вмикається сам."));
            string ssid = Net.Kind == 1 ? Net.Ssid ?? "" : "";
            foreach (var kv in Modes.List()) {
                string id = kv.Key; var m = kv.Value; Action<string, object> setM = (k, v) => { Modes.SetMode(id, new Dictionary<string, object> { { k, v } }); Hub.Changed(); Build(); };
                bool active = Modes.Active() == id;
                L.Add(Button(Jx.S(m, "name", id) + (active ? " · увімкнено" : ""), null, active ? "Вимкнути" : "Увімкнути", () => { Modes.Apply(active ? null : id); Hub.Changed(); Build(); }));
                L.Add(Choice("Тема", null, O(new[] { "", "Не змінювати" }.Concat(ThemeOpts(true).SelectMany(x => x)).ToArray()), () => Jx.S(m, "theme", ""), v => setM("theme", v)));
                L.Add(Seg("Живлення", null, O("eff", "Економне", "balanced", "Збалансоване", "perf", "Максимум"), () => Jx.S(m, "power", "balanced"), v => setM("power", v)));
                L.Add(Sw("Не турбувати", "сповіщення Windows вимкнені", () => Jx.B(m, "dnd", false), v => setM("dnd", v)));
                L.Add(Sw("Ховати док", null, () => Jx.B(m, "dockHide", false), v => setM("dockHide", v)));
                string wifi = Jx.S(m, "wifi", "");
                L.Add(Button("Мережа Wi‑Fi", wifi == "" ? "не прив'язано" : "вмикається в мережі «" + wifi + "»", wifi != "" ? "Відв'язати" : ssid != "" ? "Ця мережа: " + ssid : "Немає Wi‑Fi",
                    () => { if (wifi != "") setM("wifi", ""); else if (ssid != "") setM("wifi", ssid); }));
            }

            // ---- Files + kiosk
            L.Add(Head("Провідник і оболонка"));
            if (!filesAsked) { filesAsked = true; filesBusy = true; PackPs.Run(this, "valo-files.ps1", "-Status", j => { filesSt = j; filesBusy = false; if (page == "adv") Build(); }); }
            bool fInst = PackPs.B(filesSt, "installed"), fDef = PackPs.B(filesSt, "default");
            L.Add(Sw("Files — провідник за замовчуванням", filesBusy ? "зачекайте…" : !fInst ? "Files не встановлено — Магазин → Рекомендує valo.os → Files" : "папки, Win+E і «показати в папці» відкриваються у Files",
                () => fDef, v => {
                    if (!fInst) { StartMenu.Toggle("store"); return; }
                    filesBusy = true; Build();
                    PackPs.Run(this, "valo-files.ps1", v ? "-Set" : "-Unset", _ => PackPs.Run(this, "valo-files.ps1", "-Status", j => { filesSt = j; filesBusy = false; Store.Set("valo.filesDefault", PackPs.B(j, "default") ? "1" : "0"); Build(); }));
                }));
            bool kOn = Kiosk.IsOn();
            L.Add(Sw("Режим кіоска — тільки valo, без провідника Windows", kOn ? "з наступного входу: без робочого столу, панелі задач і «Пуск» Windows" : "valo замість провідника Windows; лише для вашого облікового запису",
                () => kOn, v => { if (v) Kiosk.Command("on"); else Kiosk.Unset(); Build(); }));
            if (kOn) L.Add(Note("Аварійний вихід: Ctrl+Alt+Del → Диспетчер завдань → Запустити нове завдання → valo-off"));

            // ---- file backups
            var pr = Store.Obj("valo.prefs");
            var bk = Jx.Merge(new Dictionary<string, object> { { "on", false }, { "target", "" }, { "hour", 20 }, { "folders", new object[] { "Documents", "Desktop", "Pictures" } } }, Jx.D(pr, "backup"));
            Action<string, object> setB = (k, v) => { bk[k] = v; SetPref("backup", new Dictionary<string, object>(bk)); };
            var folders = Jx.L(Jx.V(bk, "folders")).Cast<object>().Select(x => Convert.ToString(x)).ToList();
            L.Add(Head("Резервні копії файлів"));
            L.Add(Sw("Щодня копіювати файли на диск", "на флешку, зовнішній чи інший диск; на копії нічого не видаляється", () => Jx.B(bk, "on", false), v => setB("on", v)));
            string target = Jx.S(bk, "target", "");
            L.Add(Button("Куди", target == "" ? "не вибрано" : target, "Обрати…", () => {
                using (var d = new FolderBrowserDialog { Description = "Куди зберігати копії valo.os", SelectedPath = target })
                    if (d.ShowDialog(this) == DialogResult.OK) setB("target", d.SelectedPath);
            }));
            foreach (var f in new[] { new[] { "Documents", "Документи" }, new[] { "Desktop", "Робочий стіл" }, new[] { "Pictures", "Зображення" }, new[] { "Videos", "Відео" }, new[] { "Music", "Музика" } }) {
                string k = f[0];
                L.Add(Sw(f[1], null, () => folders.Contains(k), v => { var l = folders.Where(x => x != k).ToList(); if (v) l.Add(k); setB("folders", l.Cast<object>().ToArray()); }));
            }
            var hrs = new List<string>(); for (int h = 0; h < 24; h++) { hrs.Add(h.ToString()); hrs.Add(h.ToString("00") + ":00"); }
            L.Add(Choice("Час копіювання", null, O(hrs.ToArray()), () => ((int)Jx.N(bk, "hour", 20)).ToString(), v => setB("hour", int.Parse(v))));
            var last = Hub.Ev("backup");
            string lastTxt = last == null ? null : Jx.B(last, "ok", false) ? "остання копія: " + Jx.Local(Jx.N(last, "at", 0)).ToString("d MMMM, HH:mm", new CultureInfo("uk-UA")) : Jx.S(last, "msg", "остання копія з помилками");
            L.Add(Button("Зробити копію зараз", advMsgBk ?? lastTxt, "Копіювати", () => {
                if (target == "") { advMsgBk = "спершу вкажіть, куди копіювати"; Build(); return; }
                Hub.Send("backupnow"); advMsgBk = "копіюю… (може зайняти час)"; Build();
            }));

            // ---- settings backup + GitHub sync
            L.Add(Head("Налаштування valo.os"));
            L.Add(Button("Зберегти у файл", advMsgSet ?? "тема, панель, док, закріплені програми… у «Документи»", "Зберегти", () => {
                advMsgSet = "Зберігаю…"; Build();
                PackPs.Run(this, "valo-backup.ps1", "-Save " + SettingsB64(false), j => { advMsgSet = PackPs.B(j, "ok") ? "Збережено: " + PackPs.S(j, "path") : "Не вдалося зберегти"; Build(); });
            }));
            L.Add(Button("Відновити з файлу", null, "Відновити", () => {
                advMsgSet = "Оберіть файл…"; Build();
                PackPs.Run(this, "valo-backup.ps1", "-Load", j => { string e = PackPs.S(j, "error"); advMsgSet = e == "cancel" ? null : e != null ? "Це не файл налаштувань valo.os" : "Відновлено (" + ApplySettings(j) + " параметрів)"; Build(); });
            }));
            L.Add(Button("Синхронізація через GitHub", advMsgSync ?? "секретний Gist; потрібен GitHub CLI (gh auth login)", "Надіслати", () => {
                advMsgSync = "Надсилаю…"; Build();
                PackPs.Run(this, "valo-sync.ps1", "-Push " + SettingsB64(true), j => { advMsgSync = PackPs.B(j, "ok") ? "Збережено в GitHub (секретний Gist)" : PackPs.S(j, "error") ?? "Не вдалося надіслати"; Build(); });
            }));
            L.Add(Button("Отримати з GitHub", null, "Отримати", () => {
                advMsgSync = "Отримую…"; Build();
                PackPs.Run(this, "valo-sync.ps1", "-Pull", j => { string e = PackPs.S(j, "error"); advMsgSync = e ?? "Отримано (" + ApplySettings(j) + " параметрів)"; Build(); });
            }));

            // ---- update rollback
            L.Add(Head("Оновлення"));
            bool armed = (DateTime.Now - rbArm).TotalSeconds < 4;
            L.Add(Button("Повернути попередню версію", advMsgRb ?? "якщо після оновлення щось зламалось", armed ? "Точно відкотити?" : "Відкотити", () => {
                if (!armed) { rbArm = DateTime.Now; Build(); return; }
                rbArm = DateTime.MinValue; advMsgRb = "Відкочую… панель перезапуститься"; Build();
                PackPs.Run(this, "valo-update.ps1", "-Rollback", j => { advMsgRb = PackPs.S(j, "error") ?? (PackPs.B(j, "ok") ? "Повернуто версію " + PackPs.S(j, "version") : "Не вдалося"); Build(); });
            }));
        }

        // the store as {app, savedAt, keys} (like the Zebar page did), base64 for the command line
        static readonly Regex SKIP = new Regex("Toggle|Ack|Closed|focus|rates|upd|appsAt|autoPeriod|^valo\\.ev\\.|helperCmd|weather|ics$|valo\\.ics|Open$|Cs$");
        static string SettingsB64(bool forSync) {
            var keys = new Dictionary<string, object>();
            foreach (var kv in Store.All()) if (kv.Key.StartsWith("valo.") && !SKIP.IsMatch(kv.Key) && kv.Value != null) keys[kv.Key] = kv.Value;
            var o = new Dictionary<string, object> { { "app", "valo.os" }, { "savedAt", DateTime.UtcNow.ToString("o") }, { "keys", keys } };
            return Convert.ToBase64String(new UTF8Encoding(false).GetBytes(Store.Js.Serialize(o)));
        }
        int ApplySettings(object j) {
            var keys = (j as Dictionary<string, object>).GetValueOrNull("keys") as Dictionary<string, object>; if (keys == null) return 0;
            int n = 0;
            foreach (var kv in keys) if (kv.Key.StartsWith("valo.") && kv.Value is string) { Store.Set(kv.Key, (string)kv.Value); n++; }
            Store.Set("valo.autoPeriod", null); Hub.Changed(); Hub.WallSync();
            return n;
        }
    }
}
