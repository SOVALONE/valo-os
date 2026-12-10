// valo.exe — tray host: the notification-area icons (Steam, Discord, ...) for the valo bar.
// Apps find the tray with FindWindow("Shell_TrayWnd") and send it WM_COPYDATA. valo keeps a topmost, hidden
// Shell_TrayWnd of its own so it is found first; every message is passed on to Explorer's real tray when Explorer runs
// (app bars, flyouts keep working), and without Explorer (kiosk) valo is the tray.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Valo {
    class TrayIcon {
        public IntPtr Owner; public uint Id, CallbackMsg, Version; public Guid Guid; public bool HasGuid;
        public Bitmap Image; public string Tip = ""; public bool Hidden;
        public string Key { get { return HasGuid ? Guid.ToString() : Owner.ToInt64() + ":" + Id; } }
    }

    static class TrayHost {
        delegate IntPtr WndProcD(IntPtr h, uint m, IntPtr w, IntPtr l);
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct WNDCLASSEX { public int cbSize; public uint style; public WndProcD proc; public int clsExtra, wndExtra; public IntPtr inst, icon, cursor, bg; public string menu, cls; public IntPtr iconSm; }
        [StructLayout(LayoutKind.Sequential)] struct COPYDATASTRUCT { public IntPtr dwData; public int cbData; public IntPtr lpData; }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern ushort RegisterClassEx(ref WNDCLASSEX c);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateWindowEx(uint ex, string cls, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr p);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr DefWindowProc(IntPtr h, uint m, IntPtr w, IntPtr l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageTimeout(IntPtr h, uint m, IntPtr w, IntPtr l, uint f, uint t, out IntPtr r);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessage(string s);
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern bool SendNotifyMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int pid);
        [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr SetTimer(IntPtr h, IntPtr id, uint ms, IntPtr f);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string n);

        static WndProcD proc; static IntPtr wnd; static uint msgTaskbarCreated;
        public static readonly List<TrayIcon> Icons = new List<TrayIcon>();
        public static event Action Changed;
        public static IntPtr Window { get { return wnd; } }

        public static void Start() {
            IntPtr inst = GetModuleHandle(null);
            proc = Proc;
            var wc = new WNDCLASSEX { cbSize = Marshal.SizeOf(typeof(WNDCLASSEX)), proc = proc, inst = inst, cls = "Shell_TrayWnd" };
            RegisterClassEx(ref wc);
            // WS_POPUP, not visible; WS_EX_TOOLWINDOW | WS_EX_TOPMOST (found before Explorer's tray)
            wnd = CreateWindowEx(0x80 | 0x8, "Shell_TrayWnd", "", 0x80000000, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, inst, IntPtr.Zero);
            msgTaskbarCreated = RegisterWindowMessage("TaskbarCreated");
            SetTimer(wnd, new IntPtr(1), 2000, IntPtr.Zero);
            Topmost();
            // every app adds its icons again (to us first)
            PostMessage(new IntPtr(0xFFFF), msgTaskbarCreated, IntPtr.Zero, IntPtr.Zero);
        }
        static void Topmost() { W.SetWindowPos(wnd, new IntPtr(-1), 0, 0, 0, 0, 0x13); }   // HWND_TOPMOST, NOSIZE|NOMOVE|NOACTIVATE

        static IntPtr RealTray() {
            IntPtr h = IntPtr.Zero;
            while ((h = W.FindWindowEx(IntPtr.Zero, h, "Shell_TrayWnd", null)) != IntPtr.Zero) if (h != wnd && W.ProcName(h) == "explorer") return h;
            return IntPtr.Zero;
        }

        static IntPtr Proc(IntPtr h, uint m, IntPtr w, IntPtr l) {
            if (m == 0x4A) {   // WM_COPYDATA
                IntPtr res = IntPtr.Zero;
                IntPtr real = RealTray();
                if (real != IntPtr.Zero) SendMessageTimeout(real, m, w, l, 2, 3000, out res);   // Explorer keeps working as before
                try {
                    var cds = (COPYDATASTRUCT)Marshal.PtrToStructure(l, typeof(COPYDATASTRUCT));
                    if (cds.dwData.ToInt64() == 1 && cds.cbData >= 8) { bool ok = Notify(cds.lpData, cds.cbData); if (real == IntPtr.Zero) res = new IntPtr(ok ? 1 : 0); }
                    else if (real == IntPtr.Zero) res = IntPtr.Zero;   // app bars, icon rects: no Explorer, nothing to do
                } catch { }
                return res;
            }
            if (m == 0x113) { Topmost(); Prune(); return IntPtr.Zero; }
            return DefWindowProc(h, m, w, l);
        }

        // SHELLTRAYDATA: DWORD signature, DWORD message, NOTIFYICONDATAW with 32-bit handles
        static bool Notify(IntPtr p, int len) {
            int msg = Marshal.ReadInt32(p, 4);
            IntPtr d = p + 8;
            IntPtr owner = new IntPtr(Marshal.ReadInt32(d, 4));
            uint id = (uint)Marshal.ReadInt32(d, 8), flags = (uint)Marshal.ReadInt32(d, 12);
            // offsets inside NOTIFYICONDATAW (32-bit handle layout)
            const int oCb = 16, oIcon = 20, oTip = 24, oState = 280, oMask = 284, oVer = 800, oGuid = 936;
            Guid guid = Guid.Empty; bool hasGuid = (flags & 0x20) != 0 && len - 8 >= oGuid + 16;
            if (hasGuid) { byte[] g = new byte[16]; Marshal.Copy(d + oGuid, g, 0, 16); guid = new Guid(g); }
            lock (Icons) {
                TrayIcon t = Icons.Find(x => hasGuid ? (x.HasGuid && x.Guid == guid) : (x.Owner == owner && x.Id == id));
                if (msg == 2) { if (t != null) { Icons.Remove(t); Fire(); } return t != null; }   // NIM_DELETE
                if (msg == 4) { if (t != null && len - 8 > oVer + 4) t.Version = (uint)Marshal.ReadInt32(d, oVer); return t != null; }   // NIM_SETVERSION
                if (msg == 3) return t != null;   // NIM_SETFOCUS
                if (msg == 0) { if (t == null) { t = new TrayIcon { Owner = owner, Id = id, Guid = guid, HasGuid = hasGuid }; Icons.Add(t); } }   // NIM_ADD
                else if (t == null) return false;   // NIM_MODIFY of an icon we do not know
                t.Owner = owner; t.Id = id;
                if ((flags & 1) != 0) t.CallbackMsg = (uint)Marshal.ReadInt32(d, oCb);
                if ((flags & 2) != 0) {
                    IntPtr hi = new IntPtr(Marshal.ReadInt32(d, oIcon));
                    try { using (Icon ic = Icon.FromHandle(hi)) { var b = ic.ToBitmap(); if (t.Image != null) t.Image.Dispose(); t.Image = b; } } catch { }
                }
                if ((flags & 4) != 0) t.Tip = Marshal.PtrToStringUni(d + oTip, 128).Split('\0')[0];
                if ((flags & 8) != 0) {   // NIF_STATE: NIS_HIDDEN
                    uint mask = (uint)Marshal.ReadInt32(d, oMask), st = (uint)Marshal.ReadInt32(d, oState);
                    if ((mask & 1) != 0) t.Hidden = (st & 1) != 0;
                }
            }
            Fire();
            return true;
        }
        static void Fire() { var c = Changed; if (c != null) c(); }
        static void Prune() {   // icons of apps that ended without NIM_DELETE
            bool any = false;
            lock (Icons) any = Icons.RemoveAll(t => !IsWindow(t.Owner)) > 0;
            if (any) Fire();
        }

        // clicks: the messages Explorer sends to the icon's owner
        public static void Click(TrayIcon t, MouseButtons b, Point screen, bool dbl) {
            uint pid; GetWindowThreadProcessId(t.Owner, out pid); AllowSetForegroundWindow((int)pid);
            uint down = b == MouseButtons.Right ? 0x204u : b == MouseButtons.Middle ? 0x207u : 0x201u;
            uint up = b == MouseButtons.Right ? 0x205u : b == MouseButtons.Middle ? 0x208u : 0x202u;
            if (dbl) { Send(t, 0x203, screen); return; }   // WM_LBUTTONDBLCLK
            Send(t, down, screen); Send(t, up, screen);
            if (t.Version >= 4) {
                if (b == MouseButtons.Right) Send(t, 0x7B, screen);           // WM_CONTEXTMENU
                else if (b == MouseButtons.Left) Send(t, 0x400, screen);      // NIN_SELECT
            }
        }
        static void Send(TrayIcon t, uint msg, Point p) {
            if (t.CallbackMsg == 0) return;
            IntPtr w, l;
            if (t.Version >= 4) { w = new IntPtr((p.X & 0xFFFF) | ((p.Y & 0xFFFF) << 16)); l = new IntPtr((int)((msg & 0xFFFF) | ((t.Id & 0xFFFF) << 16))); }
            else { w = new IntPtr((int)t.Id); l = new IntPtr((int)msg); }
            PostMessage(t.Owner, t.CallbackMsg, w, l);
        }
    }
}
