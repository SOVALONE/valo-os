// valo Pad — phones as gamepads for valo.os. The phone opens a web page (scan the QR in the valo console),
// every connected phone becomes its own Xbox 360 controller through the ViGEmBus driver (Nefarius, user-installed).
//   - HTTP + WebSocket server on the local network, port 47810 (firewall rule «valo Pad», private networks only)
//   - every request needs the token from the QR (%LOCALAPPDATA%\valo\pad\token)
//   - up to 4 pads; a phone that disconnects is unplugged; the server quits after 15 min with nobody connected
//   - %LOCALAPPDATA%\valo\pad\status.json: {"pid":..,"vigem":bool,"pads":[{"slot":1,"name":".."}]} for the console
// Compiled by valo-pad.ps1 (Add-Type) together with the QR encoder taken from valo-link-qr.cs.
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace ValoPad {

// ------------------------------------------------------------------ ViGEmBus (Xbox 360 targets), protocol from ViGEmClient's BusShared.h (MIT)
public static class Vigem {
    static readonly Guid BusGuid = new Guid("96E42B22-F5E9-42F8-B043-ED0F932F014F");
    const uint PLUGIN = 0x2AA004, UNPLUG = 0x2AA008, CHECK_VERSION = 0x2AA00C, WAIT_READY = 0x2AA010, XUSB_SUBMIT = 0x2AA808;

    [StructLayout(LayoutKind.Sequential)] struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }
    [DllImport("setupapi.dll", SetLastError = true)] static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr e, IntPtr hwnd, int flags);
    [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr info, ref Guid g, int i, ref SP_DEVICE_INTERFACE_DATA d);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SP_DEVICE_INTERFACE_DATA d, IntPtr detail, int size, out int req, IntPtr info);
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sa, uint disp, uint flags, IntPtr tmpl);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] inb, int ins, byte[] outb, int outs, out int ret, IntPtr ov);

    static SafeFileHandle bus;
    static readonly object gate = new object();

    static string BusPath() {
        Guid g = BusGuid;
        IntPtr set = SetupDiGetClassDevs(ref g, IntPtr.Zero, IntPtr.Zero, 0x12);   // DIGCF_PRESENT | DIGCF_DEVICEINTERFACE
        if (set == new IntPtr(-1)) return null;
        try {
            SP_DEVICE_INTERFACE_DATA d = new SP_DEVICE_INTERFACE_DATA(); d.cbSize = Marshal.SizeOf(d);
            if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, 0, ref d)) return null;
            int req; SetupDiGetDeviceInterfaceDetail(set, ref d, IntPtr.Zero, 0, out req, IntPtr.Zero);
            IntPtr buf = Marshal.AllocHGlobal(req);
            try {
                Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);   // cbSize of SP_DEVICE_INTERFACE_DETAIL_DATA_W
                if (!SetupDiGetDeviceInterfaceDetail(set, ref d, buf, req, out req, IntPtr.Zero)) return null;
                return Marshal.PtrToStringUni(new IntPtr(buf.ToInt64() + 4));
            } finally { Marshal.FreeHGlobal(buf); }
        } finally { SetupDiDestroyDeviceInfoList(set); }
    }
    public static bool Installed { get { return BusPath() != null; } }
    static bool Io(uint code, byte[] data) { int r; return DeviceIoControl(bus, code, data, data.Length, null, 0, out r, IntPtr.Zero); }
    static byte[] U32s(params uint[] v) { byte[] b = new byte[v.Length * 4]; for (int i = 0; i < v.Length; i++) BitConverter.GetBytes(v[i]).CopyTo(b, i * 4); return b; }

    public static bool Open() {
        lock (gate) {
            if (bus != null && !bus.IsInvalid) return true;
            string p = BusPath(); if (p == null) return false;
            bus = CreateFile(p, 0xC0000000, 3, IntPtr.Zero, 3, 0x80, IntPtr.Zero);   // GENERIC_READ|WRITE, share RW, OPEN_EXISTING
            if (bus.IsInvalid) return false;
            Io(CHECK_VERSION, U32s(8, 1));
            return true;
        }
    }
    // an Xbox 360 controller with this serial (1..); the bus removes it when this process ends
    public static bool Plug(uint serial) {
        lock (gate) {
            if (!Open()) return false;
            byte[] b = new byte[16];
            BitConverter.GetBytes(16u).CopyTo(b, 0); BitConverter.GetBytes(serial).CopyTo(b, 4); BitConverter.GetBytes(0u).CopyTo(b, 8);   // Xbox360Wired
            BitConverter.GetBytes((ushort)0x045E).CopyTo(b, 12); BitConverter.GetBytes((ushort)0x028E).CopyTo(b, 14);
            if (!Io(PLUGIN, b)) return false;
            Io(WAIT_READY, U32s(8, serial));
            return true;
        }
    }
    public static void Unplug(uint serial) { lock (gate) { if (bus != null && !bus.IsInvalid) Io(UNPLUG, U32s(8, serial)); } }
    // XUSB report: buttons (XINPUT_GAMEPAD_* bits), triggers 0..255, sticks -32768..32767
    public static void Report(uint serial, ushort buttons, byte lt, byte rt, short lx, short ly, short rx, short ry) {
        byte[] b = new byte[20];
        BitConverter.GetBytes(20u).CopyTo(b, 0); BitConverter.GetBytes(serial).CopyTo(b, 4);
        BitConverter.GetBytes(buttons).CopyTo(b, 8); b[10] = lt; b[11] = rt;
        BitConverter.GetBytes(lx).CopyTo(b, 12); BitConverter.GetBytes(ly).CopyTo(b, 14); BitConverter.GetBytes(rx).CopyTo(b, 16); BitConverter.GetBytes(ry).CopyTo(b, 18);
        lock (gate) { if (bus != null && !bus.IsInvalid) Io(XUSB_SUBMIT, b); }
    }
}

// ------------------------------------------------------------------ server
public static class Server {
    public const int Port = 47810;
    public static string WebDir, DataDir, Token;
    static readonly Dictionary<int, string> pads = new Dictionary<int, string>();   // slot -> phone name
    static DateTime lastActive = DateTime.Now;

    public static string Addresses() {
        List<string> r = new List<string>();
        foreach (System.Net.NetworkInformation.NetworkInterface ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()) {
            if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
            if (ni.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback) continue;
            System.Net.NetworkInformation.IPInterfaceProperties p = ni.GetIPProperties();
            bool gw = false; foreach (System.Net.NetworkInformation.GatewayIPAddressInformation g in p.GatewayAddresses) if (g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)) gw = true;
            if (!gw) continue;
            string d = (ni.Description + " " + ni.Name).ToLowerInvariant();
            if (d.Contains("radmin") || d.Contains("tailscale") || d.Contains("vpn") || d.Contains("virtual") || d.Contains("hamachi") || d.Contains("zerotier")) continue;   // the phone is on the Wi-Fi / LAN, not a VPN
            foreach (System.Net.NetworkInformation.UnicastIPAddressInformation a in p.UnicastAddresses)
                if (a.Address.AddressFamily == AddressFamily.InterNetwork) r.Add(a.Address.ToString());
        }
        r.Sort(delegate (string a, string b) { return Rank(a).CompareTo(Rank(b)); });   // home networks first
        return string.Join(",", r.ToArray());
    }
    static int Rank(string ip) { return ip.StartsWith("192.168.") ? 0 : ip.StartsWith("10.") ? 1 : ip.StartsWith("172.") ? 2 : 3;
    }

    static void WriteStatus() {
        StringBuilder b = new StringBuilder("{\"pid\":" + System.Diagnostics.Process.GetCurrentProcess().Id + ",\"vigem\":" + (Vigem.Installed ? "true" : "false") + ",\"pads\":[");
        lock (pads) { bool first = true; foreach (KeyValuePair<int, string> kv in pads) { if (!first) b.Append(','); first = false; b.Append("{\"slot\":" + kv.Key + ",\"name\":" + Q(kv.Value) + "}"); } }
        b.Append("]}");
        try { File.WriteAllText(Path.Combine(DataDir, "status.json"), b.ToString(), new UTF8Encoding(false)); } catch { }
    }
    static string Q(string s) {
        StringBuilder b = new StringBuilder("\"");
        foreach (char c in s ?? "") { if (c == '"' || c == '\\') b.Append('\\').Append(c); else if (c < 32) b.Append(' '); else b.Append(c); }
        return b.Append('"').ToString();
    }

    public static void Run() {
        Vigem.Open();
        TcpListener l = new TcpListener(IPAddress.Any, Port);
        l.Start();
        WriteStatus();
        Thread idle = new Thread(delegate () {
            while (true) {
                Thread.Sleep(30000);
                int n; lock (pads) n = pads.Count;
                if (n > 0) lastActive = DateTime.Now;
                else if ((DateTime.Now - lastActive).TotalMinutes > 15) { try { File.Delete(Path.Combine(DataDir, "status.json")); } catch { } Environment.Exit(0); }
            }
        });
        idle.IsBackground = true; idle.Start();
        while (true) {
            TcpClient c = l.AcceptTcpClient();
            Thread t = new Thread(delegate () { try { Handle(c); } catch { } finally { try { c.Close(); } catch { } } });
            t.IsBackground = true; t.Start();
        }
    }

    static Dictionary<string, string> Query(string target) {
        Dictionary<string, string> q = new Dictionary<string, string>();
        int i = target.IndexOf('?'); if (i < 0) return q;
        foreach (string kv in target.Substring(i + 1).Split('&')) { int e = kv.IndexOf('='); if (e > 0) q[kv.Substring(0, e)] = Uri.UnescapeDataString(kv.Substring(e + 1).Replace('+', ' ')); }
        return q;
    }
    static void Send(Stream s, string status, string type, byte[] body) {
        byte[] h = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + "\r\nContent-Type: " + type + "\r\nContent-Length: " + body.Length + "\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");
        s.Write(h, 0, h.Length); s.Write(body, 0, body.Length); s.Flush();
    }

    static void Handle(TcpClient c) {
        c.NoDelay = true;
        NetworkStream s = c.GetStream();
        // request line + headers
        StringBuilder head = new StringBuilder(); int prev = 0, cur;
        while (head.Length < 8192 && (cur = s.ReadByte()) >= 0) { head.Append((char)cur); if (cur == '\n' && head.ToString().EndsWith("\r\n\r\n")) break; prev = cur; }
        string[] lines = head.ToString().Split(new[] { "\r\n" }, StringSplitOptions.None);
        string[] rl = lines[0].Split(' '); if (rl.Length < 2) return;
        string target = rl[1], path = target.Split('?')[0];
        Dictionary<string, string> h = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < lines.Length; i++) { int e = lines[i].IndexOf(':'); if (e > 0) h[lines[i].Substring(0, e).Trim()] = lines[i].Substring(e + 1).Trim(); }
        Dictionary<string, string> q = Query(target);
        string tok; q.TryGetValue("t", out tok);
        bool ok = tok != null && tok == Token;

        if (path == "/" || path == "/index.html") {
            if (!ok) { Send(s, "403 Forbidden", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Відскануйте QR-код у консолі valo ще раз.")); return; }
            Send(s, "200 OK", "text/html; charset=utf-8", File.ReadAllBytes(Path.Combine(WebDir, "valo-pad.html")));
            return;
        }
        if (path == "/ws" && ok && h.ContainsKey("Sec-WebSocket-Key")) { Pad(s, h["Sec-WebSocket-Key"], q.ContainsKey("n") ? q["n"] : "Телефон"); return; }
        Send(s, "404 Not Found", "text/plain", new byte[0]);
    }

    // ---------- one phone = one Xbox 360 pad
    static void Pad(NetworkStream s, string key, string name) {
        string accept = Convert.ToBase64String(SHA1.Create().ComputeHash(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
        byte[] r = Encoding.ASCII.GetBytes("HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n");
        s.Write(r, 0, r.Length);
        int slot = 0;
        lock (pads) { for (int i = 1; i <= 4; i++) if (!pads.ContainsKey(i)) { slot = i; break; } if (slot > 0) pads[slot] = name.Length > 24 ? name.Substring(0, 24) : name; }
        if (slot == 0) { WsSend(s, "full"); return; }
        bool plugged = Vigem.Plug((uint)slot);
        WriteStatus(); lastActive = DateTime.Now;
        WsSend(s, plugged ? "slot:" + slot : "novigem");
        try {
            string m;
            while ((m = WsRead(s)) != null) {
                if (m.Length == 0) continue;
                if (m == "ping") { WsSend(s, "pong"); continue; }
                // "buttons,lt,rt,lx,ly,rx,ry"
                string[] p = m.Split(',');
                if (p.Length != 7 || !plugged) continue;
                int[] v = new int[7]; bool good = true;
                for (int i = 0; i < 7; i++) if (!int.TryParse(p[i], out v[i])) good = false;
                if (!good) continue;
                Vigem.Report((uint)slot, (ushort)(v[0] & 0xF7FF), (byte)Clamp(v[1], 0, 255), (byte)Clamp(v[2], 0, 255),
                    (short)Clamp(v[3], -32768, 32767), (short)Clamp(v[4], -32768, 32767), (short)Clamp(v[5], -32768, 32767), (short)Clamp(v[6], -32768, 32767));
            }
        } catch { }
        finally {
            if (plugged) { Vigem.Report((uint)slot, 0, 0, 0, 0, 0, 0, 0); Vigem.Unplug((uint)slot); }
            lock (pads) pads.Remove(slot);
            WriteStatus(); lastActive = DateTime.Now;
        }
    }
    static int Clamp(int v, int a, int b) { return v < a ? a : v > b ? b : v; }

    static byte[] ReadN(Stream s, int n) { byte[] b = new byte[n]; int o = 0; while (o < n) { int k = s.Read(b, o, n - o); if (k <= 0) throw new IOException("closed"); o += k; } return b; }
    // a text frame (masked, from the browser); null = closed
    static string WsRead(NetworkStream s) {
        byte[] h = ReadN(s, 2);
        int op = h[0] & 0x0F; bool masked = (h[1] & 0x80) != 0; long len = h[1] & 0x7F;
        if (len == 126) { byte[] e = ReadN(s, 2); len = (e[0] << 8) | e[1]; }
        else if (len == 127) { byte[] e = ReadN(s, 8); len = 0; for (int i = 0; i < 8; i++) len = (len << 8) | e[i]; }
        if (len > 65536) return null;
        byte[] mask = masked ? ReadN(s, 4) : null;
        byte[] data = ReadN(s, (int)len);
        if (masked) for (int i = 0; i < data.Length; i++) data[i] ^= mask[i % 4];
        if (op == 8) { try { lock (s) { s.Write(new byte[] { 0x88, 0 }, 0, 2); s.Flush(); } } catch { } return null; }   // answer the close
        if (op == 9) { byte[] f = new byte[2 + data.Length]; f[0] = 0x8A; f[1] = (byte)data.Length; data.CopyTo(f, 2); lock (s) s.Write(f, 0, f.Length); return ""; }
        if (op != 1) return "";
        return Encoding.UTF8.GetString(data);
    }
    static void WsSend(NetworkStream s, string text) {
        byte[] d = Encoding.UTF8.GetBytes(text);
        byte[] f = new byte[2 + d.Length]; f[0] = 0x81; f[1] = (byte)d.Length; d.CopyTo(f, 2);
        lock (s) { s.Write(f, 0, f.Length); s.Flush(); }
    }
}
}
