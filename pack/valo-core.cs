// valo.os core — valo.exe (C#; built on the PC by valo-core-build.ps1 with the .NET Framework compiler from valo-core*.cs).
// Stage 1 of moving valo.os to C#: kiosk mode (valo is the Windows shell instead of Explorer).
//   valo.exe shell [--nostartup]       what Windows runs at sign-in in kiosk mode (start-up apps + keeper)
//   valo.exe kiosk status|on|off|enter|desktop    -> one line of JSON on stdout
// Rescue: Ctrl+Alt+Del -> Диспетчер завдань -> Запустити нове завдання -> valo-off
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Valo {
    static class Program {
        [STAThread]
        static int Main(string[] args) {
            string cmd = args.Length > 0 ? args[0].ToLowerInvariant() : "";
            try {
                if (cmd == "shell") { Keeper.Run(Array.IndexOf(args, "--nostartup") < 0); return 0; }
                if (cmd == "bar") { if (args.Length > 1) Out(Bar.Command(args[1].ToLowerInvariant())); else Bar.Run(); return 0; }
                if (cmd == "console") { Out(ValoConsole.Command(args.Length > 1 ? args[1].ToLowerInvariant() : "status")); return 0; }
                if (cmd == "settings-shot") { if (Hub.Enabled) { Store.Load(); Hub.Active = true; } foreach (string pg in args[1].Split(',')) using (var sf = new SettingsForm()) sf.Snap(pg, Path.Combine(args[2], "set-" + pg + ".png")); Out("{\"ok\":true}"); return 0; }
                if (cmd == "cc-shot") { foreach (string md in new[] { "quick", "day" }) using (var f = new CcForm()) f.Snap(md, Path.Combine(args[1], "cc-" + md + ".png")); Out("{\"ok\":true}"); return 0; }
                if (cmd == "overview-shot") { using (var f = new OverviewForm()) f.Snap(args[1]); Out("{\"ok\":true}"); return 0; }
                if (cmd == "app") return ValoApps.Run(args);
                if (cmd == "app-shot") { foreach (string id in args[1].Split(',')) { Form f = id == "text" ? (Form)new TextApp(null) : id == "calc" ? (Form)new CalcApp() : id == "image" ? (Form)new ImageApp(null) : id == "monitor" ? (Form)new MonitorApp() : new ClocksApp(); f.CreateControl(); var hh = f.Handle; using (var bmp = new System.Drawing.Bitmap(f.Width, f.Height)) { f.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, f.Width, f.Height)); bmp.Save(Path.Combine(args[2], "app-" + id + ".png")); } f.Dispose(); } Out("{}"); return 0; }
                if (cmd == "apps") { Out(ValoApps.Command(args.Length > 1 ? args[1].ToLowerInvariant() : "status")); return 0; }
                if (cmd == "overview") { Out(ValoOverview.Command()); return 0; }
                if (cmd == "hub") { Out(Hub.Command(args.Length > 1 ? args[1].ToLowerInvariant() : "status")); return 0; }
                if (cmd == "desk-shot") { Out(DeskWidgets.Shot(args[1], args.Length > 2 && args[2] == "all")); return 0; }
                if (cmd == "saver") { Out(Saver.Command(args.Length > 1 ? args[1].ToLowerInvariant() : "show")); return 0; }
                if (cmd == "saver-shot") { Out(Saver.Shot(args[1])); return 0; }
                if (cmd == "cc") { Out(ValoCc.Command(args.Length > 1 ? args[1].ToLowerInvariant() : "status")); return 0; }
                if (cmd == "settings") { Out(ValoSettings.Command(args.Length > 1 ? args[1].ToLowerInvariant() : "")); return 0; }
                if (cmd == "menu") { Out(StartMenu.Command(args.Length > 1 ? args[1].ToLowerInvariant() : "status")); return 0; }
                if (cmd == "dock") { Out(Dock.Command(args.Length > 1 ? args[1].ToLowerInvariant() : "status")); return 0; }
                if (cmd == "kiosk") { Out(Kiosk.Command(args.Length > 1 ? args[1].ToLowerInvariant() : "status")); return 0; }
            } catch (Exception e) {
                Log.Write("fatal " + cmd + ": " + e);
                if (cmd == "shell") Kiosk.StartDesktop();   // never leave a black screen
                Out("{\"ok\":false,\"error\":" + Json.Str(e.Message) + "}");
                return 1;
            }
            Out("{\"ok\":false,\"error\":\"usage: valo.exe shell | bar [install|remove|status] | dock install|remove|status | kiosk status|on|off|enter|desktop\"}");
            return 2;
        }
        static void Out(string s) {
            try { var o = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)); o.Write(s); o.Flush(); } catch { }
        }
    }

    static class Paths {
        public static readonly string Exe = Process.GetCurrentProcess().MainModule.FileName;
        public static readonly string Pack = Path.GetDirectoryName(Path.GetDirectoryName(Exe));   // ...\quill\bin\valo.exe
        public static readonly string Data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "valo");
        public static readonly string DeskMark = Path.Combine(Data, "kiosk-desktop");
        public static readonly string Rescue = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\valo-off.cmd");
        public static readonly string Zebar = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"glzr.io\Zebar\zebar.exe");
        public static readonly string Lively = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Lively Wallpaper\Lively.exe");
        public static readonly string ZebarSettings = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @".glzr\zebar\settings.json");
    }

    static class Log {
        public static void Write(string m) {
            try { Directory.CreateDirectory(Paths.Data); File.AppendAllText(Path.Combine(Paths.Data, "kiosk.log"), DateTime.Now.ToString("s") + " " + m + "\r\n"); } catch { }
        }
    }

    static class Json {
        public static string Str(string s) { return new JavaScriptSerializer().Serialize(s ?? ""); }
        public static string Bool(bool b) { return b ? "true" : "false"; }
    }

    static class W {
        public delegate bool EnumProc(IntPtr h, IntPtr l);
        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
        [StructLayout(LayoutKind.Sequential)] public struct MI { public int cb; public RECT mon, work; public uint flags; }
        public delegate bool MonProc(IntPtr m, IntPtr dc, ref RECT r, IntPtr d);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr p, IntPtr a, string c, string t);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc f, IntPtr l);
        [DllImport("user32.dll")] public static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonProc f, IntPtr d);
        [DllImport("user32.dll")] public static extern bool GetMonitorInfo(IntPtr m, ref MI i);
        [DllImport("user32.dll")] public static extern IntPtr MonitorFromWindow(IntPtr h, uint f);
        [DllImport("shcore.dll")] public static extern int GetDpiForMonitor(IntPtr m, int t, out uint x, out uint y);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint f);
        [DllImport("user32.dll")] public static extern bool SystemParametersInfo(uint a, uint p, ref RECT r, uint f);
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr c);

        public static string ProcName(IntPtr h) {
            uint pid; GetWindowThreadProcessId(h, out pid);
            try { return Process.GetProcessById((int)pid).ProcessName.ToLowerInvariant(); } catch { return ""; }
        }
        public static string Title(IntPtr h) { var sb = new StringBuilder(160); GetWindowText(h, sb, 160); return sb.ToString(); }
        // Explorer's taskbar (Zebar makes a fake Shell_TrayWnd of its own: skip it)
        public static IntPtr ExplorerTray() {
            IntPtr h = IntPtr.Zero;
            while ((h = FindWindowEx(IntPtr.Zero, h, "Shell_TrayWnd", null)) != IntPtr.Zero) if (ProcName(h) == "explorer") return h;
            return IntPtr.Zero;
        }
        public static bool Running(string name) { var p = Process.GetProcessesByName(name); bool r = p.Length > 0; foreach (var x in p) x.Dispose(); return r; }
    }

    // ---------------------------------------------------------------- kiosk switch
    static class Kiosk {
        const string WL = @"Software\Microsoft\Windows NT\CurrentVersion\Winlogon";
        public static string ShellValue() { return "\"" + Paths.Exe + "\" shell"; }
        static string Current() { using (var k = Registry.CurrentUser.OpenSubKey(WL)) return k == null ? "" : Convert.ToString(k.GetValue("Shell", "")); }
        static void SetShell(string v) { using (var k = Registry.CurrentUser.CreateSubKey(WL)) { if (v == null) k.DeleteValue("Shell", false); else k.SetValue("Shell", v, RegistryValueKind.String); } }
        public static bool IsOn() { string c = Current(); return c.IndexOf("valo.exe", StringComparison.OrdinalIgnoreCase) >= 0 || c.IndexOf("valo-kiosk", StringComparison.OrdinalIgnoreCase) >= 0; }
        public static bool Active() { return W.ExplorerTray() == IntPtr.Zero; }
        // settings switch (1.33.0): from the next sign-in Windows starts Explorer again; this session stays as it is
        public static void Unset() { SetShell(null); Log.Write("kiosk off (from the next sign-in)"); }

        public static string Command(string sub) {
            switch (sub) {
                case "on":
                    Directory.CreateDirectory(Paths.Data);
                    // «valo-off» from Task Manager's «Run new task» (WindowsApps is on PATH)
                    File.WriteAllText(Paths.Rescue, "@echo off\r\n\"" + Paths.Exe + "\" kiosk off\r\n", Encoding.ASCII);
                    SetShell(ShellValue()); Log.Write("kiosk on");
                    return "{\"ok\":" + Json.Bool(IsOn()) + "}";
                case "off": {
                    SetShell(null); Log.Write("kiosk off");
                    bool d = StartDesktop();
                    return "{\"ok\":" + Json.Bool(!IsOn()) + ",\"desktop\":" + Json.Bool(d) + "}";
                }
                case "desktop": return "{\"ok\":" + Json.Bool(StartDesktop()) + "}";
                case "enter": return "{\"ok\":" + Json.Bool(Enter()) + "}";
                default: return "{\"on\":" + Json.Bool(IsOn()) + ",\"active\":" + Json.Bool(Active()) + "}";
            }
        }

        // Explorer becomes the desktop only while the Shell setting names Explorer: lift ours for its start, then put it back
        public static bool StartDesktop() {
            if (W.ExplorerTray() != IntPtr.Zero) return true;
            try { Directory.CreateDirectory(Paths.Data); File.WriteAllText(Paths.DeskMark, DateTime.Now.ToString("s")); } catch { }
            DesktopHost.CloseAll(); Thread.Sleep(600);
            string keep = Current();
            SetShell(null);
            try { Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")) { UseShellExecute = true }); } catch { }
            bool ok = false;
            for (int i = 0; i < 60 && !ok; i++) { Thread.Sleep(250); ok = W.ExplorerTray() != IntPtr.Zero; }
            Thread.Sleep(2000);
            if (keep.Length > 0) SetShell(keep);
            Log.Write("explorer desktop: " + ok);
            return ok;
        }

        static bool Enter() {
            try { File.Delete(Paths.DeskMark); } catch { }
            Keeper.ValoUp();
            IntPtr t = W.ExplorerTray();
            if (t != IntPtr.Zero) W.PostMessage(t, 0x5B4, IntPtr.Zero, IntPtr.Zero);   // = Ctrl+Shift+right click on the taskbar -> «Exit Explorer»
            for (int i = 0; i < 40 && W.ExplorerTray() != IntPtr.Zero; i++) Thread.Sleep(250);
            // the keeper lives on after this call (no inherited handles: the caller's pipes close)
            Process.Start(new ProcessStartInfo(Paths.Exe, "shell --nostartup") { UseShellExecute = true });
            Log.Write("kiosk entered in this session");
            return W.ExplorerTray() == IntPtr.Zero;
        }
    }

    // ---------------------------------------------------------------- the session keeper (kiosk shell)
    static class Keeper {
        static Mutex mx;
        static List<DateTime> fails = new List<DateTime>();
        static string barPreset; static int barPx = 44;

        public static void Run(bool startup) {
            bool created; mx = new Mutex(true, "valo-kiosk-shell", out created);
            if (!created) return;   // one keeper per session
            W.SetProcessDPIAware();
            Log.Write("kiosk session (valo.exe)");
            try { File.Delete(Paths.DeskMark); } catch { }
            if (W.ExplorerTray() == IntPtr.Zero) {   // (started while Explorer is the desktop: the stand-in waits until Explorer is gone)
                bool livelyUp = W.Running("Lively");
                DesktopHost.Start(); Log.Write("valo desktop: " + DesktopHost.Alive);
                if (livelyUp) RestartLively();
            }
            ValoUp();
            if (startup) new Thread(StartupApps) { IsBackground = true }.Start();
            var t = new System.Windows.Forms.Timer { Interval = 2000 };
            t.Tick += delegate { try { Tick(); } catch (Exception e) { Log.Write("tick: " + e.Message); } };
            t.Start();
            Application.Run();   // pumps the stand-in desktop's messages too
        }

        static void Tick() {
            if (W.ExplorerTray() != IntPtr.Zero) return;   // the user asked for the Explorer desktop: leave it
            try { if (File.Exists(Paths.DeskMark) && File.GetLastWriteTime(Paths.DeskMark) > DateTime.Now.AddSeconds(-30)) return; } catch { }   // Explorer is on its way
            if (!DesktopHost.Alive) { DesktopHost.Start(); Log.Write("valo desktop again"); RestartLively(); }
            string panel = Hub.Enabled ? "bar" : "zebar";   // 1.33.0: with the C# hub there is no Zebar, the bar process is the shell
            if (Hub.Enabled ? !Bar.Running() : !W.Running("zebar")) {
                fails.RemoveAll(d => d < DateTime.Now.AddMinutes(-3)); fails.Add(DateTime.Now);
                if (fails.Count >= 4) { Log.Write(panel + " keeps failing -> explorer"); fails.Clear(); Kiosk.StartDesktop(); return; }
                Log.Write(panel + " down -> restart"); ValoUp();
            }
            string b = Desk.FixBar(BarPx()); if (b.Length > 0) Log.Write("bar " + b);
            string wa = Desk.FixWorkArea(); if (wa.Length > 0) Log.Write("work area " + wa);
        }

        public static void ValoUp() {
            // what the Run entries start at a normal sign-in: the panel (Zebar starts the rest) + the wallpaper
            if (!Hub.Enabled && !W.Running("zebar") && File.Exists(Paths.Zebar)) Start(Paths.Zebar, null);
            if (!Bar.Running()) Start(Paths.Exe, "bar");   // the C# top bar (1.24.0)
            if (!W.Running("Lively") && File.Exists(Paths.Lively)) Start(Paths.Lively, null);
        }
        static void Start(string exe, string args) {
            try { var si = new ProcessStartInfo(exe) { UseShellExecute = true }; if (!string.IsNullOrEmpty(args)) si.Arguments = args; Process.Start(si); }
            catch (Exception e) { Log.Write("start " + exe + " failed: " + e.Message); }
        }

        // Lively finds the desktop only when it starts (or when Explorer restarts): start it again on the stand-in desktop
        static void RestartLively() {
            if (!File.Exists(Paths.Lively)) return;
            string dir = Path.GetDirectoryName(Paths.Lively);
            foreach (var p in Process.GetProcesses()) {
                try { if (p.MainModule.FileName.StartsWith(dir, StringComparison.OrdinalIgnoreCase)) p.Kill(); } catch { }
                p.Dispose();
            }
            Thread.Sleep(800); Start(Paths.Lively, null); Log.Write("lively restarted on the valo desktop");
        }

        // bar height of the chosen Zebar preset (zpack.json), e.g. host75 -> 33
        static int BarPx() {
            string pre = "host";
            try {
                var js = new JavaScriptSerializer();
                var s = js.Deserialize<Dictionary<string, object>>(File.ReadAllText(Paths.ZebarSettings));
                foreach (object o in (System.Collections.ArrayList)s["startupConfigs"]) {
                    var c = o as Dictionary<string, object>;
                    if (c != null && Convert.ToString(c["pack"]) == "quill" && Convert.ToString(c["widget"]) == "bar") { pre = Convert.ToString(c["preset"]); break; }
                }
                if (pre == barPreset) return barPx;
                barPreset = pre; barPx = 44;
                var z = js.Deserialize<Dictionary<string, object>>(File.ReadAllText(Path.Combine(Paths.Pack, "zpack.json")).TrimStart('﻿'));
                foreach (object wo in (System.Collections.ArrayList)z["widgets"]) {
                    var w = (Dictionary<string, object>)wo; if (Convert.ToString(w["name"]) != "bar") continue;
                    foreach (object po in (System.Collections.ArrayList)w["presets"]) {
                        var p = (Dictionary<string, object>)po;
                        if (Convert.ToString(p["name"]) == pre) { int v; if (int.TryParse(System.Text.RegularExpressions.Regex.Replace(Convert.ToString(p["height"]), "[^0-9]", ""), out v)) barPx = v; }
                    }
                }
            } catch { }
            return barPx;
        }

        // Explorer starts these at sign-in; in kiosk mode nobody else would
        static void StartupApps() {
            var runs = new[] {
                new[] { "HKLM", @"Software\Microsoft\Windows\CurrentVersion\Run", "Run" },
                new[] { "HKLM", @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "Run32" },
                new[] { "HKCU", @"Software\Microsoft\Windows\CurrentVersion\Run", "Run" } };
            foreach (var r in runs) {
                RegistryKey root = r[0] == "HKLM" ? Registry.LocalMachine : Registry.CurrentUser;
                using (var k = root.OpenSubKey(r[1])) {
                    if (k == null) continue;
                    foreach (string name in k.GetValueNames()) {
                        string v = Convert.ToString(k.GetValue(name, "")).Trim();
                        if (v.Length == 0 || name == "valo-taskbar" || Disabled(r[2], name)) continue;   // valo-taskbar hides Explorer's taskbar: there is none
                        string exe, arg; Split(Environment.ExpandEnvironmentVariables(v), out exe, out arg);
                        string pn = Path.GetFileNameWithoutExtension(exe).ToLowerInvariant();
                        if (pn != "conhost" && pn != "powershell" && pn != "cmd" && pn != "rundll32" && W.Running(pn)) continue;   // already up (Zebar, Lively)
                        Start(exe, arg); Log.Write("start " + name);
                    }
                }
            }
            foreach (var f in new[] { Environment.GetFolderPath(Environment.SpecialFolder.Startup), Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup) }) {
                if (!Directory.Exists(f)) continue;
                foreach (string file in Directory.GetFiles(f)) {
                    string n = Path.GetFileName(file);
                    if (n.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) || Disabled("StartupFolder", n)) continue;
                    Start(file, null); Log.Write("start " + n);
                }
            }
        }
        static void Split(string cmd, out string exe, out string arg) {
            if (cmd.StartsWith("\"")) { int e = cmd.IndexOf('"', 1); exe = cmd.Substring(1, e - 1); arg = cmd.Substring(e + 1).Trim(); return; }
            var m = System.Text.RegularExpressions.Regex.Match(cmd, @"^(.+?\.(exe|cmd|bat|com))(\s+(.*))?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (m.Success) { exe = m.Groups[1].Value; arg = m.Groups[4].Value; } else { exe = cmd; arg = ""; }
        }
        // Task Manager's start-up switch: odd first byte = turned off
        static bool Disabled(string key, string name) {
            string p = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\" + key;
            foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
                using (var k = root.OpenSubKey(p)) {
                    var b = k == null ? null : k.GetValue(name) as byte[];
                    if (b != null && b.Length > 0) return (b[0] & 1) == 1;
                }
            return false;
        }
    }

    // ---------------------------------------------------------------- bar + work area without Explorer
    static class Desk {
        // Zebar docks its bar through Explorer's app bars: without Explorer the bar is left as a loose 800x600 window.
        public static string FixBar(int px) {
            var hs = new List<IntPtr>();
            W.EnumWindows((h, l) => { if (W.IsWindowVisible(h) && W.Title(h) == "Zebar - quill / bar") hs.Add(h); return true; }, IntPtr.Zero);
            string done = "";
            foreach (IntPtr h in hs) {
                IntPtr m = W.MonitorFromWindow(h, 2);
                var i = new W.MI(); i.cb = Marshal.SizeOf(typeof(W.MI)); W.GetMonitorInfo(m, ref i);
                uint dx, dy; if (W.GetDpiForMonitor(m, 0, out dx, out dy) != 0) dx = 96;
                int hh = (int)Math.Round(px * dx / 96.0);
                W.RECT r; W.GetWindowRect(h, out r);
                if (r.L != i.mon.L || r.T != i.mon.T || r.R != i.mon.R || r.B != i.mon.T + hh) {
                    W.SetWindowPos(h, IntPtr.Zero, i.mon.L, i.mon.T, i.mon.R - i.mon.L, hh, 0x14);
                    done += i.mon.L + "," + i.mon.T + " " + (i.mon.R - i.mon.L) + "x" + hh + " ";
                }
            }
            return done;
        }
        // nobody keeps room for the docked bar either: maximized windows went under it
        public static string FixWorkArea() {
            var bars = new List<W.RECT>();
            var docks = new List<W.RECT>();
            W.EnumWindows((h, l) => { if (W.IsWindowVisible(h) && W.Title(h) == "valo dock") { W.RECT r; W.GetWindowRect(h, out r); docks.Add(r); } return true; }, IntPtr.Zero);
            BarState.Load(); if (BarState.Bool("theme", "dockOverlap")) docks.Clear();
            W.EnumWindows((h, l) => {
                if (W.IsWindowVisible(h) && (W.ProcName(h) == "zebar" || W.Title(h) == "valo bar")) { W.RECT r; W.GetWindowRect(h, out r); bars.Add(r); }
                return true;
            }, IntPtr.Zero);
            string done = "";
            W.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr m, IntPtr dc, ref W.RECT rc, IntPtr d) => {
                var i = new W.MI(); i.cb = Marshal.SizeOf(typeof(W.MI)); W.GetMonitorInfo(m, ref i);
                int top = i.mon.T, w = i.mon.R - i.mon.L;
                foreach (W.RECT b in bars) {   // a thin full-width zebar window on the top edge = the bar
                    int bw = b.R - b.L, bh = b.B - b.T;
                    if (Math.Abs(b.T - i.mon.T) <= 2 && bw >= w * 0.9 && bh > 10 && bh < 140 && b.L < i.mon.R && b.R > i.mon.L) top = Math.Max(top, b.B);
                }
                int bottom = i.mon.B;
                foreach (W.RECT dk in docks) {   // valo.exe dock, full width on the bottom edge = it keeps its strip (overlap mode is narrower)
                    int dw = dk.R - dk.L, dh = dk.B - dk.T;
                    if (Math.Abs(dk.B - i.mon.B) <= 2 && dw >= w * 0.9 && dh > 10 && dh < 160 && dk.L < i.mon.R && dk.R > i.mon.L) bottom = Math.Min(bottom, dk.T);
                }
                var want = new W.RECT { L = i.mon.L, T = top, R = i.mon.R, B = bottom };
                if (i.work.L != want.L || i.work.T != want.T || i.work.R != want.R || i.work.B != want.B) {
                    W.SystemParametersInfo(0x2F, 0, ref want, 2);   // SPI_SETWORKAREA, SPIF_SENDCHANGE
                    done += want.L + "," + want.T + "," + want.R + "," + want.B + " ";
                }
                return true;
            }, IntPtr.Zero);
            return done;
        }
    }

    // ---------------------------------------------------------------- stand-in desktop for Lively (live wallpapers)
    // Without Explorer there is no "Progman" to attach a wallpaper to. Same layout as Explorer's raised desktop on
    // Windows 11: Progman (no GDI content, bottom-most) with a layered SHELLDLL_DefView child and a WorkerW child
    // at the bottom; Lively puts its player between them.
    static class DesktopHost {
        delegate IntPtr WndProcD(IntPtr h, uint m, IntPtr w, IntPtr l);
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct WNDCLASSEX { public int cbSize; public uint style; public WndProcD proc; public int clsExtra, wndExtra; public IntPtr inst, icon, cursor, bg; public string menu, cls; public IntPtr iconSm; }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern ushort RegisterClassEx(ref WNDCLASSEX c);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateWindowEx(uint ex, string cls, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr p);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr DefWindowProc(IntPtr h, uint m, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr h);
        [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte a, uint f);
        [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
        [DllImport("user32.dll")] static extern IntPtr SetTimer(IntPtr h, IntPtr id, uint ms, IntPtr f);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string n);
        static WndProcD proc; static bool registered; static IntPtr progman, worker;
        public static bool Alive { get { return progman != IntPtr.Zero && W.IsWindow(progman); } }

        static void Fit() {
            int x = GetSystemMetrics(76), y = GetSystemMetrics(77), w = GetSystemMetrics(78), h = GetSystemMetrics(79);
            W.SetWindowPos(progman, new IntPtr(1), x, y, w, h, 0x10);   // HWND_BOTTOM, no activate
            W.SetWindowPos(worker, new IntPtr(1), 0, 0, w, h, 0x10);
        }
        static IntPtr Proc(IntPtr h, uint m, IntPtr w, IntPtr l) {
            if (h == progman) {
                if (m == 0x46) {   // WM_WINDOWPOSCHANGING: the desktop never rises above other windows
                    uint flags = (uint)Marshal.ReadInt32(l, IntPtr.Size * 2 + 16);
                    if ((flags & 4) == 0) Marshal.WriteIntPtr(l, IntPtr.Size, new IntPtr(1));
                }
                else if (m == 0x21) return new IntPtr(3);          // WM_MOUSEACTIVATE -> MA_NOACTIVATE
                else if (m == 0x052C) return IntPtr.Zero;          // "spawn WorkerW": it is already there
                else if (m == 0x7E) Fit();                         // WM_DISPLAYCHANGE
                else if (m == 0x112 && ((long)w & 0xFFF0) == 0xF020) return IntPtr.Zero;   // SC_MINIMIZE: the desktop is never minimized
                else if (m == 0x113) {   // WM_TIMER: back to the bottom (and back up if something minimized it anyway, e.g. "minimize all")
                    if (W.IsIconic(progman)) { W.ShowWindow(progman, 4); Fit(); }
                    W.SetWindowPos(progman, new IntPtr(1), 0, 0, 0, 0, 0x13); return IntPtr.Zero;
                }
                else if (m == 0x10) { DestroyWindow(h); return IntPtr.Zero; }
                else if (m == 0x2) { progman = IntPtr.Zero; return IntPtr.Zero; }
            }
            if (m == 0x14) return new IntPtr(1);                   // WM_ERASEBKGND: nothing to draw
            return DefWindowProc(h, m, w, l);
        }
        // runs on the keeper's UI thread (Application.Run pumps it)
        public static void Start() {
            if (Alive) return;
            IntPtr old = W.SetThreadDpiAwarenessContext(new IntPtr(-4));
            IntPtr inst = GetModuleHandle(null);
            if (!registered) {
                proc = Proc;
                foreach (string c in new[] { "Progman", "SHELLDLL_DefView", "WorkerW" }) {
                    var wc = new WNDCLASSEX { cbSize = Marshal.SizeOf(typeof(WNDCLASSEX)), proc = proc, inst = inst, cls = c };
                    RegisterClassEx(ref wc);
                }
                registered = true;
            }
            // WS_POPUP|WS_VISIBLE|WS_CLIPCHILDREN ; WS_EX_TOOLWINDOW|WS_EX_NOACTIVATE|WS_EX_NOREDIRECTIONBITMAP
            progman = CreateWindowEx(0x80 | 0x08000000 | 0x00200000, "Progman", "Program Manager", 0x80000000 | 0x10000000 | 0x02000000, 0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, inst, IntPtr.Zero);
            IntPtr dv = CreateWindowEx(0x80000, "SHELLDLL_DefView", "", 0x40000000 | 0x10000000, 0, 0, 0, 0, progman, IntPtr.Zero, inst, IntPtr.Zero);
            SetLayeredWindowAttributes(dv, 0, 0, 2);
            worker = CreateWindowEx(0, "WorkerW", "", 0x40000000 | 0x10000000, 0, 0, 1, 1, progman, IntPtr.Zero, inst, IntPtr.Zero);
            Fit();
            SetTimer(progman, new IntPtr(1), 3000, IntPtr.Zero);
            W.SetThreadDpiAwarenessContext(old);
        }
        // close every stand-in (from any process): Explorer must not find a second Progman
        public static void CloseAll() {
            IntPtr h = IntPtr.Zero;
            while ((h = W.FindWindowEx(IntPtr.Zero, h, "Progman", null)) != IntPtr.Zero)
                if (W.ProcName(h) != "explorer") W.PostMessage(h, 0x10, IntPtr.Zero, IntPtr.Zero);
        }
    }
}
