// valo.os helper, part 4 (compiled with valo-shell.ps1 + valo-ui.cs + valo-ui2.cs + valo-ui3.cs)
//   MediaPad - the console's media apps (valo-media.ps1: YouTube for TVs, Spotify, the browser) driven by the gamepad.
//              PadWatch feeds it every pad's state; it acts only while one of those Edge windows is in front.
//
//   YouTube (TV):      d-pad / left stick = arrows, A = Enter, B = back (Esc), X = play / pause
//   Spotify, browser:  left stick = mouse (LT = slow), A or RT = click, right stick = scroll, d-pad = arrows, B = back,
//                      X = play / pause, Y = on-screen keyboard, LB / RB = previous / next tab, Menu = address bar
//   everywhere:        hold View = close the app (the console comes back), the Xbox button = the console
public static class MediaPad {
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte sc, uint f, UIntPtr e);
    [DllImport("user32.dll")] static extern void mouse_event(uint f, int dx, int dy, int data, UIntPtr e);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string c, string t);

    public static volatile string App = null;           // "yt" | "music" | "web" while its window is in front
    static Dictionary<int, string> pids = new Dictionary<int, string>();
    static DateTime stateTime = DateTime.MinValue;
    static long nextCheck = 0;
    static readonly string StateFile = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "valo\\media\\state.json");

    // this tick's input, all pads together
    static ushort cb; static byte clt, crt; static short clx, cly, crx, cry;
    static ushort prev; static long[] dirNext = new long[4]; static long viewSince = 0; static bool viewFired = false;
    static double mx, my, wy, wx; static bool leftDown = false, rtDown = false;

    public static void Begin() { cb = 0; clt = crt = 0; clx = cly = crx = cry = 0; }
    static short Big(short a, short b) { return Math.Abs((int)b) > Math.Abs((int)a) ? b : a; }
    public static void Add(ushort b, byte lt, byte rt, short lx, short ly, short rx, short ry) {
        cb |= b; clt = Math.Max(clt, lt); crt = Math.Max(crt, rt);
        clx = Big(clx, lx); cly = Big(cly, ly); crx = Big(crx, rx); cry = Big(cry, ry);
    }

    static void Key(byte vk, bool up) {
        bool ext = (vk >= 0x21 && vk <= 0x28) || vk >= 0xA6 && vk <= 0xB7;   // arrows, browser & media keys
        keybd_event(vk, 0, (ext ? 1u : 0u) | (up ? 2u : 0u), UIntPtr.Zero);
    }
    static void Tap(byte vk) { Key(vk, false); Key(vk, true); }
    static void Combo(byte mod1, byte mod2, byte vk) {
        Key(mod1, false); if (mod2 != 0) Key(mod2, false); Tap(vk); if (mod2 != 0) Key(mod2, true); Key(mod1, true);
    }
    static void Mouse(uint f, int data) { mouse_event(f, 0, 0, data, UIntPtr.Zero); }
    static void ReleaseAll() {
        if (leftDown) { Mouse(0x0004, 0); leftDown = false; }
        rtDown = false; prev = 0; viewSince = 0; viewFired = false; mx = my = wx = wy = 0;
    }

    // which app is in front (state.json: {"yt":1234,...} written by valo-media.ps1); an app whose process ended -> "media closed"
    static void Refresh() {
        try {
            DateTime t = System.IO.File.Exists(StateFile) ? System.IO.File.GetLastWriteTimeUtc(StateFile) : DateTime.MinValue;
            if (t != stateTime) {
                stateTime = t;
                Dictionary<int, string> n = new Dictionary<int, string>();
                if (t != DateTime.MinValue)
                    foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(System.IO.File.ReadAllText(StateFile), "\"(\\w+)\"\\s*:\\s*(\\d+)"))
                        n[int.Parse(m.Groups[2].Value)] = m.Groups[1].Value;
                pids = n;
            }
            List<int> gone = new List<int>();
            foreach (KeyValuePair<int, string> kv in pids) {
                bool alive; try { alive = !Process.GetProcessById(kv.Key).HasExited; } catch { alive = false; }
                if (!alive) gone.Add(kv.Key);
            }
            foreach (int p in gone) { Emit.Line("{\"type\":\"media\",\"closed\":\"" + pids[p] + "\",\"t\":" + Environment.TickCount + "}"); pids.Remove(p); }
            uint pid; GetWindowThreadProcessId(GetForegroundWindow(), out pid);
            string a; App = pids.TryGetValue((int)pid, out a) ? a : null;
        } catch { App = null; }
    }

    static readonly byte[] ARROW = { 0x26, 0x28, 0x25, 0x27 };   // up, down, left, right (d-pad bits 0x1, 0x2, 0x4, 0x8)
    static double Axis(short v, int dead) { int a = Math.Abs((int)v); if (a <= dead) return 0; double n = (a - dead) / (32767.0 - dead); return Math.Sign(v) * n * n; }

    public static void Step(long now) {
        if (now >= nextCheck) { nextCheck = now + 400; Refresh(); }
        if (App == null) { if (prev != 0 || leftDown) ReleaseAll(); return; }
        bool tv = App == "yt";
        ushort b = cb, down = (ushort)(b & ~prev), up = (ushort)(prev & ~b);

        // ---- directions (with key repeat)
        int dir = b & 0xF;
        if (tv) { if (cly > 16000) dir |= 1; if (cly < -16000) dir |= 2; if (clx < -16000) dir |= 4; if (clx > 16000) dir |= 8; }
        for (int i = 0; i < 4; i++) {
            if ((dir & (1 << i)) == 0) { dirNext[i] = 0; continue; }
            if (dirNext[i] == 0) { Tap(ARROW[i]); dirNext[i] = now + 380; }
            else if (now >= dirNext[i]) { Tap(ARROW[i]); dirNext[i] = now + 110; }
        }

        // ---- buttons
        if (tv) {
            if ((down & 0x1000) != 0) Tap(0x0D);                    // A -> Enter
            if ((down & 0x2000) != 0) Tap(0x1B);                    // B -> Esc (back)
        } else {
            if ((down & 0x1000) != 0 && !leftDown) { Mouse(0x0002, 0); leftDown = true; }   // A -> left button (hold = drag)
            if ((up & 0x1000) != 0 && leftDown && !rtDown) { Mouse(0x0004, 0); leftDown = false; }
            bool rt = crt > 120;
            if (rt && !rtDown && !leftDown) { Mouse(0x0002, 0); leftDown = true; rtDown = true; }
            if (!rt && rtDown) { Mouse(0x0004, 0); leftDown = false; rtDown = false; }
            if ((down & 0x2000) != 0) Tap(0xA6);                    // B -> browser back
            if ((down & 0x8000) != 0) Keyboard();                   // Y -> on-screen keyboard
            if ((down & 0x0100) != 0) Combo(0x11, 0x10, 0x09);      // LB -> Ctrl+Shift+Tab
            if ((down & 0x0200) != 0) Combo(0x11, 0, 0x09);         // RB -> Ctrl+Tab
            if ((down & 0x0010) != 0) Combo(0x11, 0, 0x4C);         // Menu -> Ctrl+L (address bar)

            // left stick = mouse, LT = slow; right stick = scroll
            double k = clt > 120 ? 0.35 : 1.0;
            mx += Axis(clx, 7000) * 26 * k; my -= Axis(cly, 7000) * 26 * k;
            int dx = (int)mx, dy = (int)my;
            if (dx != 0 || dy != 0) { mouse_event(0x0001, dx, dy, 0, UIntPtr.Zero); mx -= dx; my -= dy; }
            wy += Axis(cry, 8000) * 36; wx += Axis(crx, 8000) * 36;
            int sy = (int)wy, sx = (int)wx;
            if (sy != 0) { Mouse(0x0800, sy); wy -= sy; }
            if (sx != 0) { Mouse(0x1000, sx); wx -= sx; }
        }
        if ((down & 0x4000) != 0) Tap(0xB3);                        // X -> play / pause

        // ---- hold View (alone) -> close the app; the console comes back
        bool view = (b & 0x0030) == 0x0020;
        if (!view) { viewSince = 0; viewFired = false; }
        else if (viewSince == 0) viewSince = now;
        else if (!viewFired && now - viewSince > 900) {
            viewFired = true;
            IntPtr fg = GetForegroundWindow();
            PostMessage(fg, 0x0010, IntPtr.Zero, IntPtr.Zero);       // WM_CLOSE
        }
        prev = b;
    }

    // the Windows on-screen keyboard: open / close
    static void Keyboard() {
        try {
            IntPtr k = FindWindow("OSKMainClass", null);
            if (k != IntPtr.Zero) PostMessage(k, 0x0010, IntPtr.Zero, IntPtr.Zero);
            else Process.Start(new ProcessStartInfo(System.IO.Path.Combine(Environment.SystemDirectory, "osk.exe")) { UseShellExecute = true });
        } catch { }
    }
}

// ---- bridge for the C# top bar (valo.exe bar): the dock sends "state <json>" (theme, prefs, weather, events) -> bar-state.json;
// the bar appends commands to bar-inbox.txt -> {"type":"barcmd","m":{cmd,arg}} for the dock (menu, control centre, helper, focus timer)
public static class BarBridge {
    static string Dir { get { return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "valo"); } }
    public static void Write(string json) { Write(json, "bar-state.json"); }
    public static void Write(string json, string name) {
        try {
            System.IO.Directory.CreateDirectory(Dir);
            string f = System.IO.Path.Combine(Dir, name), tmp = f + ".tmp";
            System.IO.File.WriteAllText(tmp, json, new System.Text.UTF8Encoding(false));
            if (System.IO.File.Exists(f)) System.IO.File.Delete(f);
            System.IO.File.Move(tmp, f);
        } catch { }
    }
    public static void Start() {
        System.Threading.Thread t = new System.Threading.Thread(delegate () {
            string f = System.IO.Path.Combine(Dir, "bar-inbox.txt");
            while (true) {
                System.Threading.Thread.Sleep(120);
                try {
                    if (!System.IO.File.Exists(f)) continue;
                    string[] lines = System.IO.File.ReadAllLines(f, System.Text.Encoding.UTF8);
                    System.IO.File.Delete(f);
                    foreach (string l in lines) { string s = l.Trim(); if (s.StartsWith("{")) Emit.Line("{\"type\":\"barcmd\",\"m\":" + s + "}"); }
                } catch { }
            }
        });
        t.IsBackground = true; t.Start();
    }
}
// ---- pipe "valo-dock" for valo.exe's dock (1.25.0): it gets every event line the Zebar widgets get (windows, icons,
// trash, desktops, dock visibility) and sends the same commands (activate, min, close, preview, desk, dock mode...)
public static class DockPipe {
    static readonly object gate = new object();
    static System.IO.StreamWriter w;
    static volatile bool fresh;
    public static bool TakeFresh() { if (!fresh) return false; fresh = false; return true; }
    public static void Write(string line) {
        if (w == null) return;
        lock (gate) { try { if (w != null) { w.Write(line + "\n"); w.Flush(); } } catch { w = null; } }
    }
    public static void Start() {
        System.Threading.Thread t = new System.Threading.Thread(delegate () {
            while (true) {
                try {
                    using (var s = new System.IO.Pipes.NamedPipeServerStream("valo-dock", System.IO.Pipes.PipeDirection.InOut, 1, System.IO.Pipes.PipeTransmissionMode.Byte, System.IO.Pipes.PipeOptions.Asynchronous)) {   // async: a pending read must not block writes
                        s.WaitForConnection();
                        var r = new System.IO.StreamReader(s, new System.Text.UTF8Encoding(false));
                        lock (gate) w = new System.IO.StreamWriter(s, new System.Text.UTF8Encoding(false));
                        string line;
                        while ((line = r.ReadLine()) != null) {
                            if (line.Trim() == "dockhello") { fresh = true; continue; }
                            ValoShell.HandleLine(line);
                        }
                        lock (gate) w = null;
                    }
                } catch { lock (gate) w = null; System.Threading.Thread.Sleep(1000); }
            }
        });
        t.IsBackground = true; t.Start();
    }
}