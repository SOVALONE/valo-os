# valo.os kiosk mode: valo is the Windows shell for this user, instead of Windows Explorer
# (no Explorer desktop, taskbar, Start menu or Explorer pop-ups; valo's bar, dock, menu and widgets are the whole desktop).
# Per-user only (HKCU ...\Winlogon\Shell), no administrator rights; other accounts keep Windows as it is.
#   -Status   -> {"on":bool,"active":bool}   on = kiosk at the next sign-in, active = Explorer is not the shell right now
#   -On       -> kiosk from the next sign-in (+ the rescue command «valo-off»)
#   -Off      -> back to Windows Explorer (and brings the Explorer desktop back right now if it is gone)
#   -Enter    -> kiosk in this session too, without signing out (Explorer is asked to exit)
#   -Desktop  -> Explorer desktop for this session only (kiosk stays on for the next sign-in)
#   -Shell    -> what Windows runs at sign-in in kiosk mode: start-up apps, then keeps valo running
# Rescue: Ctrl+Alt+Del -> Диспетчер завдань -> Запустити нове завдання -> valo-off
param([switch]$Status, [switch]$On, [switch]$Off, [switch]$Enter, [switch]$Desktop, [switch]$Shell, [switch]$NoStartup)
$ErrorActionPreference = 'SilentlyContinue'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
function Out-Json($o) { [Console]::Out.Write((ConvertTo-Json -InputObject $o -Compress)) }
$dir = $PSScriptRoot
$wl = 'HKCU:\Software\Microsoft\Windows NT\CurrentVersion\Winlogon'
$data = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'valo'
$log = Join-Path $data 'kiosk.log'
function Log($m) { Add-Content -LiteralPath $log -Value ((Get-Date -f s) + ' ' + $m) }

Add-Type @'
using System; using System.Runtime.InteropServices; using System.Diagnostics;
public static class ValoKiosk {
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr p, IntPtr a, string c, string t);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    // the taskbar of Windows Explorer (Zebar makes a fake Shell_TrayWnd of its own: skip it)
    public static IntPtr ExplorerTray() {
        IntPtr h = IntPtr.Zero;
        while ((h = FindWindowEx(IntPtr.Zero, h, "Shell_TrayWnd", null)) != IntPtr.Zero) {
            uint pid; GetWindowThreadProcessId(h, out pid);
            try { if (Process.GetProcessById((int)pid).ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase)) return h; } catch { }
        }
        return IntPtr.Zero;
    }
    // the same as Ctrl+Shift+right click on the taskbar -> «Exit Explorer»: a clean exit, Windows does not restart it
    // without Explorer nobody keeps room for the docked valo bar (app bars are Explorer's job): maximized windows went under it.
    // Set the work area of each monitor to below the bar ourselves.
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] struct MI { public int cb; public RECT mon, work; public uint flags; }
    delegate bool MonProc(IntPtr m, IntPtr dc, ref RECT r, IntPtr d);
    delegate bool WinProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonProc f, IntPtr d);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr m, ref MI i);
    [DllImport("user32.dll")] static extern bool EnumWindows(WinProc f, IntPtr l);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool SystemParametersInfo(uint a, uint p, ref RECT r, uint f);
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    // Zebar docks its bar through Explorer's app bars: without Explorer the bar is left as a loose 800x600 window.
    // Put every valo bar back on the top edge of its monitor (height = preset px at that monitor's DPI).
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint f);
    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr m, int t, out uint x, out uint y);
    public static string FixBar(int px) {
        SetProcessDPIAware();
        var hs = new System.Collections.Generic.List<IntPtr>();
        EnumWindows((h, l) => {
            if (!IsWindowVisible(h)) return true;
            var sb = new System.Text.StringBuilder(128); GetWindowText(h, sb, 128);
            if (sb.ToString() == "Zebar - quill / bar") hs.Add(h);
            return true;
        }, IntPtr.Zero);
        string done = "";
        foreach (IntPtr h in hs) {
            IntPtr m = MonitorFromWindow(h, 2);
            MI i = new MI(); i.cb = Marshal.SizeOf(typeof(MI)); GetMonitorInfo(m, ref i);
            uint dx, dy; if (GetDpiForMonitor(m, 0, out dx, out dy) != 0) dx = 96;
            int hh = (int)Math.Round(px * dx / 96.0);
            RECT r; GetWindowRect(h, out r);
            if (r.L != i.mon.L || r.T != i.mon.T || r.R != i.mon.R || r.B != i.mon.T + hh) {
                SetWindowPos(h, IntPtr.Zero, i.mon.L, i.mon.T, i.mon.R - i.mon.L, hh, 0x14);   // no z-order change, no activate
                done += i.mon.L + "," + i.mon.T + " " + (i.mon.R - i.mon.L) + "x" + hh + " ";
            }
        }
        return done;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, System.Text.StringBuilder s, int n);
    public static string FixWorkArea() {
        SetProcessDPIAware();
        var bars = new System.Collections.Generic.List<RECT>();
        EnumWindows((h, l) => {
            if (!IsWindowVisible(h)) return true;
            uint pid; GetWindowThreadProcessId(h, out pid);
            try { if (!Process.GetProcessById((int)pid).ProcessName.Equals("zebar", StringComparison.OrdinalIgnoreCase)) return true; } catch { return true; }
            RECT r; GetWindowRect(h, out r); bars.Add(r); return true;
        }, IntPtr.Zero);
        string done = "";
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr m, IntPtr dc, ref RECT rc, IntPtr d) => {
            MI i = new MI(); i.cb = Marshal.SizeOf(typeof(MI)); GetMonitorInfo(m, ref i);
            int top = i.mon.T;
            foreach (RECT b in bars) {   // a thin full-width zebar window at the top edge = the bar
                int w = i.mon.R - i.mon.L, bw = b.R - b.L, bh = b.B - b.T;
                if (b.T <= i.mon.T + 2 && b.T >= i.mon.T - 2 && bw >= w * 0.9 && bh > 10 && bh < 140 && b.L < i.mon.R && b.R > i.mon.L) top = Math.Max(top, b.B);
            }
            RECT want = new RECT { L = i.mon.L, T = top, R = i.mon.R, B = i.mon.B };
            if (i.work.L != want.L || i.work.T != want.T || i.work.R != want.R || i.work.B != want.B) {
                SystemParametersInfo(0x2F, 0, ref want, 2);   // SPI_SETWORKAREA, SPIF_SENDCHANGE
                done += want.L + "," + want.T + "," + want.R + "," + want.B + " ";
            }
            return true;
        }, IntPtr.Zero);
        return done;
    }
    // ---- stand-in desktop for Lively (live wallpapers): without Explorer there is no "Progman" to attach a wallpaper to.
    // Same layout as Explorer's raised desktop on Windows 11: Progman (no GDI content, bottom-most) with a layered
    // SHELLDLL_DefView child and a WorkerW child at the bottom; Lively puts its player between them.
    delegate IntPtr WndProcD(IntPtr h, uint m, IntPtr w, IntPtr l);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct WNDCLASSEX { public int cbSize; public uint style; public WndProcD proc; public int clsExtra, wndExtra; public IntPtr inst, icon, cursor, bg; public string menu, cls; public IntPtr iconSm; }
    [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr h; public uint m; public IntPtr w, l; public uint time; public int x, y; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern ushort RegisterClassEx(ref WNDCLASSEX c);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateWindowEx(uint ex, string cls, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr p);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr DefWindowProc(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern int GetMessage(out MSG m, IntPtr h, uint a, uint b);
    [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG m);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessage(ref MSG m);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32.dll")] static extern void PostQuitMessage(int c);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint f);
    [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte a, uint f);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
    [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr c);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern uint SetTimer(IntPtr h, IntPtr id, uint ms, IntPtr f);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string n);
    static WndProcD procKeep; static IntPtr hostProgman, hostWorker; static System.Threading.Thread hostThread;
    public static bool HostAlive { get { return hostProgman != IntPtr.Zero && IsWindow(hostProgman); } }
    static void Fit() {
        int x = GetSystemMetrics(76), y = GetSystemMetrics(77), w = GetSystemMetrics(78), h = GetSystemMetrics(79);
        SetWindowPos(hostProgman, new IntPtr(1), x, y, w, h, 0x10);   // HWND_BOTTOM, no activate
        SetWindowPos(hostWorker, new IntPtr(1), 0, 0, w, h, 0x10);
    }
    static IntPtr Proc(IntPtr h, uint m, IntPtr w, IntPtr l) {
        if (h == hostProgman) {
            if (m == 0x46) {   // WM_WINDOWPOSCHANGING: the desktop never rises above other windows
                uint flags = (uint)Marshal.ReadInt32(l, IntPtr.Size * 2 + 16);
                if ((flags & 4) == 0) Marshal.WriteIntPtr(l, IntPtr.Size, new IntPtr(1));
            }
            else if (m == 0x21) return new IntPtr(3);          // WM_MOUSEACTIVATE -> MA_NOACTIVATE
            else if (m == 0x052C) return IntPtr.Zero;          // "spawn WorkerW": it is already there
            else if (m == 0x7E) Fit();                         // WM_DISPLAYCHANGE
            else if (m == 0x113) { SetWindowPos(hostProgman, new IntPtr(1), 0, 0, 0, 0, 0x13); return IntPtr.Zero; }   // WM_TIMER: back to the bottom
            else if (m == 0x10) { DestroyWindow(h); return IntPtr.Zero; }
            else if (m == 0x2) { hostProgman = IntPtr.Zero; PostQuitMessage(0); return IntPtr.Zero; }
        }
        if (m == 0x14) return new IntPtr(1);                   // WM_ERASEBKGND: nothing to draw
        return DefWindowProc(h, m, w, l);
    }
    public static void HostStart() {
        if (HostAlive) return;
        var ready = new System.Threading.ManualResetEvent(false);
        hostThread = new System.Threading.Thread(() => {
            try {
                SetThreadDpiAwarenessContext(new IntPtr(-4));
                IntPtr inst = GetModuleHandle(null);
                procKeep = new WndProc_(Proc).D;
                foreach (string c in new[] { "Progman", "SHELLDLL_DefView", "WorkerW" }) {
                    WNDCLASSEX wc = new WNDCLASSEX { cbSize = Marshal.SizeOf(typeof(WNDCLASSEX)), proc = procKeep, inst = inst, cls = c };
                    RegisterClassEx(ref wc);
                }
                // WS_POPUP|WS_VISIBLE|WS_CLIPCHILDREN ; WS_EX_TOOLWINDOW|WS_EX_NOACTIVATE|WS_EX_NOREDIRECTIONBITMAP
                hostProgman = CreateWindowEx(0x80 | 0x08000000 | 0x00200000, "Progman", "Program Manager", 0x80000000 | 0x10000000 | 0x02000000, 0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, inst, IntPtr.Zero);
                IntPtr dv = CreateWindowEx(0x80000, "SHELLDLL_DefView", "", 0x40000000 | 0x10000000, 0, 0, 0, 0, hostProgman, IntPtr.Zero, inst, IntPtr.Zero);
                SetLayeredWindowAttributes(dv, 0, 0, 2);
                hostWorker = CreateWindowEx(0, "WorkerW", "", 0x40000000 | 0x10000000, 0, 0, 1, 1, hostProgman, IntPtr.Zero, inst, IntPtr.Zero);
                Fit();
                SetTimer(hostProgman, new IntPtr(1), 3000, IntPtr.Zero);
            } finally { ready.Set(); }
            MSG msg; while (GetMessage(out msg, IntPtr.Zero, 0, 0) > 0) { TranslateMessage(ref msg); DispatchMessage(ref msg); }
        });
        hostThread.IsBackground = true; hostThread.SetApartmentState(System.Threading.ApartmentState.STA); hostThread.Start();
        ready.WaitOne(5000);
    }
    class WndProc_ { public WndProcD D; public WndProc_(WndProcD d) { D = d; } }
    // close the stand-in (from any process): Explorer must not find a second Progman
    public static void HostCloseAll() {
        IntPtr h = IntPtr.Zero;
        while ((h = FindWindowEx(IntPtr.Zero, h, "Progman", null)) != IntPtr.Zero) {
            uint pid; GetWindowThreadProcessId(h, out pid);
            try { if (!Process.GetProcessById((int)pid).ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase)) PostMessage(h, 0x10, IntPtr.Zero, IntPtr.Zero); } catch { }
        }
    }
    public static bool ExitExplorer() { IntPtr t = ExplorerTray(); return t != IntPtr.Zero && PostMessage(t, 0x5B4, IntPtr.Zero, IntPtr.Zero); }
}
'@

function ShellCmd {
    # a missing valo (removed by hand) must never leave a black screen: then Explorer comes back by itself
    $k = (Join-Path $dir 'valo-kiosk.ps1').Replace("'", "''")
    $ps = "if (Test-Path -LiteralPath '$k') { & '$k' -Shell } else { Remove-ItemProperty 'HKCU:\Software\Microsoft\Windows NT\CurrentVersion\Winlogon' -Name Shell; Start-Process explorer.exe }"
    "`"$env:SystemRoot\System32\conhost.exe`" --headless `"$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe`" -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -Command `"$ps`""
}
function IsOn { "$((Get-ItemProperty $wl -Name Shell -EA SilentlyContinue).Shell)" -like '*valo-kiosk.ps1*' }
function RescueCmd {
    # %LOCALAPPDATA%\Microsoft\WindowsApps is on PATH: «valo-off» works from Task Manager's «Run new task»
    $f = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Microsoft\WindowsApps\valo-off.cmd'
    $body = "@echo off`r`npowershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$dir\valo-kiosk.ps1`" -Off`r`n"
    [IO.File]::WriteAllText($f, $body, [Text.Encoding]::ASCII)
}
function StartDesktop {
    # Explorer becomes the desktop only while the Shell setting names Explorer: lift ours for its start, then put it back
    if ([ValoKiosk]::ExplorerTray() -ne [IntPtr]::Zero) { return $true }
    Set-Content -LiteralPath $deskMark -Value (Get-Date -f s)   # the keeper leaves the desktop to Explorer now
    [ValoKiosk]::HostCloseAll(); Start-Sleep -Milliseconds 600
    $keep = (Get-ItemProperty $wl -Name Shell -EA SilentlyContinue).Shell
    Remove-ItemProperty $wl -Name Shell
    Start-Process "$env:SystemRoot\explorer.exe"
    $ok = $false; for ($i = 0; $i -lt 60 -and -not $ok; $i++) { Start-Sleep -Milliseconds 250; $ok = [ValoKiosk]::ExplorerTray() -ne [IntPtr]::Zero }
    Start-Sleep -Seconds 2
    if ($keep) { Set-ItemProperty $wl -Name Shell -Value $keep }
    Log "explorer desktop: $ok"
    return $ok
}
function RestartLively {
    # Lively finds the desktop only when it starts (or when Explorer restarts): start it again on the stand-in desktop
    $lv = "$env:ProgramFiles\Lively Wallpaper\Lively.exe"; if (-not (Test-Path $lv)) { return }
    Get-Process | Where-Object { $_.Path -like "$env:ProgramFiles\Lively Wallpaper\*" } | Stop-Process -Force
    Start-Sleep -Milliseconds 800; Start-Process $lv; Log 'lively restarted on the valo desktop'
}
$deskMark = Join-Path $data 'kiosk-desktop'
function BarPx {
    # bar height of the chosen preset (zpack.json), e.g. host75 -> 33
    $pre = 'host'
    try { $pre = ((Get-Content "$env:USERPROFILE\.glzr\zebar\settings.json" -Raw | ConvertFrom-Json).startupConfigs | Where-Object { $_.pack -eq 'quill' -and $_.widget -eq 'bar' } | Select-Object -First 1).preset } catch { }
    if ($script:barPre -ne $pre) {
        $script:barPre = $pre; $script:barH = 44
        try { $z = Get-Content (Join-Path $dir 'zpack.json') -Raw | ConvertFrom-Json; $pr = (($z.widgets | Where-Object name -eq 'bar').presets | Where-Object name -eq $pre | Select-Object -First 1); if ($pr) { $script:barH = [int]("$($pr.height)" -replace '[^0-9]', '') } } catch { }
    }
    $script:barH
}
function ValoUp {
    # what the Run entries start at a normal sign-in: the panel (Zebar runs valo-shell itself) + the wallpaper
    if (-not (Get-Process zebar -EA SilentlyContinue)) { Start-Process "$env:ProgramFiles\glzr.io\Zebar\zebar.exe" }
    $lv = "$env:ProgramFiles\Lively Wallpaper\Lively.exe"
    if ((Test-Path $lv) -and -not (Get-Process Lively -EA SilentlyContinue)) { Start-Process $lv }
}
function Disabled($key, $name) {
    # Task Manager's start-up switch: odd first byte = turned off
    $b = (Get-ItemProperty "HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\$key" -Name $name -EA SilentlyContinue).$name
    if (-not $b) { $b = (Get-ItemProperty "HKLM:\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\$key" -Name $name -EA SilentlyContinue).$name }
    return ($b -and ($b[0] -band 1))
}
function StartupApps {
    # Explorer starts these at sign-in; in kiosk mode nobody else would
    $runs = @(
        @{ p = 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Run'; k = 'Run' },
        @{ p = 'HKLM:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run'; k = 'Run32' },
        @{ p = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'; k = 'Run' })
    foreach ($r in $runs) {
        $item = Get-ItemProperty $r.p -EA SilentlyContinue; if (-not $item) { continue }
        foreach ($v in $item.PSObject.Properties) {
            if ($v.Name -like 'PS*' -or -not "$($v.Value)".Trim()) { continue }
            if (Disabled $r.k $v.Name) { continue }
            $cmd = [Environment]::ExpandEnvironmentVariables("$($v.Value)".Trim())
            # "C:\path with spaces\app.exe" args  |  C:\path\app.exe args
            if ($cmd.StartsWith('"')) { $e = $cmd.IndexOf('"', 1); $exe = $cmd.Substring(1, $e - 1); $arg = $cmd.Substring($e + 1).Trim() }
            else { $m = [regex]::Match($cmd, '^(.+?\.(exe|cmd|bat|com))(\s+(.*))?$', 'IgnoreCase'); if ($m.Success) { $exe = $m.Groups[1].Value; $arg = $m.Groups[4].Value } else { $exe = $cmd; $arg = '' } }
            $pn = [IO.Path]::GetFileNameWithoutExtension($exe)
            if ($pn -notin 'conhost', 'powershell', 'cmd', 'rundll32' -and (Get-Process -Name $pn -EA SilentlyContinue)) { continue }   # already up (Zebar, Lively)
            if ("$($v.Name)" -eq 'valo-taskbar') { continue }   # hides Explorer's taskbar: there is none
            try { if ($arg) { Start-Process -FilePath $exe -ArgumentList $arg -WindowStyle Normal } else { Start-Process -FilePath $exe } ; Log "start $($v.Name)" } catch { Log "start $($v.Name) failed: $_" }
        }
    }
    foreach ($f in @([Environment]::GetFolderPath('Startup'), [Environment]::GetFolderPath('CommonStartup'))) {
        foreach ($i in (Get-ChildItem -LiteralPath $f -File -EA SilentlyContinue | Where-Object { $_.Name -ne 'desktop.ini' })) {
            if (Disabled 'StartupFolder' $i.Name) { continue }
            try { Start-Process -FilePath $i.FullName; Log "start $($i.Name)" } catch { }
        }
    }
}

if ($Status) { Out-Json ([ordered]@{ on = [bool](IsOn); active = ([ValoKiosk]::ExplorerTray() -eq [IntPtr]::Zero) }); return }
if ($On) {
    New-Item -ItemType Directory -Force $data | Out-Null
    RescueCmd
    Set-ItemProperty $wl -Name Shell -Value (ShellCmd)
    Log 'kiosk on'
    Out-Json @{ ok = [bool](IsOn) }; return
}
if ($Off) {
    Remove-ItemProperty $wl -Name Shell
    Log 'kiosk off'
    $ok = StartDesktop
    Out-Json @{ ok = -not (IsOn); desktop = [bool]$ok }; return
}
if ($Desktop) { Out-Json @{ ok = [bool](StartDesktop) }; return }
if ($Enter) {
    New-Item -ItemType Directory -Force $data | Out-Null
    Remove-Item -LiteralPath $deskMark -EA SilentlyContinue   # a running keeper puts the valo desktop back right away

    ValoUp
    [ValoKiosk]::ExitExplorer() | Out-Null
    for ($i = 0; $i -lt 40 -and [ValoKiosk]::ExplorerTray() -ne [IntPtr]::Zero; $i++) { Start-Sleep -Milliseconds 250 }
    # the keeper (keeps the panel alive) lives on after this call: detached through WMI
    $cmd = "`"$env:SystemRoot\System32\conhost.exe`" --headless powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$dir\valo-kiosk.ps1`" -Shell -NoStartup"
    Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{ CommandLine = $cmd } | Out-Null
    Log 'kiosk entered in this session'
    Out-Json @{ ok = ([ValoKiosk]::ExplorerTray() -eq [IntPtr]::Zero) }; return
}
if ($Shell) {
    New-Item -ItemType Directory -Force $data | Out-Null
    $mx = New-Object Threading.Mutex($false, 'valo-kiosk-shell')
    if (-not $mx.WaitOne(0)) { return }   # one keeper per session
    try {
        Log 'kiosk session'
        Remove-Item -LiteralPath $deskMark -EA SilentlyContinue
        $livelyUp = [bool](Get-Process Lively -EA SilentlyContinue)
        [ValoKiosk]::HostStart(); Log "valo desktop: $([ValoKiosk]::HostAlive)"
        if ($livelyUp) { RestartLively }
        ValoUp
        if (-not $NoStartup) { StartupApps }
        # keeper: valo is the only desktop, so it must not stay down; if it can't come up, Explorer takes over
        $fails = @()
        while ($true) {
            Start-Sleep -Seconds 2
            if ([ValoKiosk]::ExplorerTray() -ne [IntPtr]::Zero) { continue }   # the user asked for the Explorer desktop: leave it
            $mk = Get-Item -LiteralPath $deskMark -EA SilentlyContinue
            if ($mk -and $mk.LastWriteTime -gt (Get-Date).AddSeconds(-30)) { continue }   # Explorer is on its way
            if (-not [ValoKiosk]::HostAlive) { [ValoKiosk]::HostStart(); Log 'valo desktop again'; RestartLively }
            $fb = [ValoKiosk]::FixBar((BarPx)); if ($fb) { Log "bar $fb" }
            $wa = [ValoKiosk]::FixWorkArea(); if ($wa) { Log "work area $wa" }
            if (-not (Get-Process zebar -EA SilentlyContinue)) {
                $fails = @($fails | Where-Object { $_ -gt (Get-Date).AddMinutes(-3) }) + (Get-Date)
                if ($fails.Count -ge 4) { Log 'zebar keeps failing -> explorer'; StartDesktop | Out-Null; $fails = @() }
                else { Log 'zebar down -> restart'; ValoUp }
            }
        }
    } catch {
        Log "keeper failed: $_"; StartDesktop | Out-Null
    }
}
