# valo.os console: media apps in Microsoft Edge windows, each with its own valo profile (sign-ins stay between launches)
#   -Open yt|music|netflix|web [-Url u]  -> {"ok":true,"app":..}   opens the app, or brings its window back when it is already open
#   -Close yt|music|netflix|web          -> {"ok":true}
#   -Status                      -> {"yt":bool,"music":bool,"netflix":bool,"web":bool}
# yt    = YouTube for TVs (youtube.com/tv): made for a remote / gamepad, fullscreen
# music = Spotify web player, fullscreen app window
# netflix = Netflix, fullscreen app window (Edge plays its protected video)
# web   = a browser window with tabs and the address bar
# The valo helper reads %LOCALAPPDATA%\valo\media\state.json (app -> Edge process id) and turns the gamepad into keys / a mouse
# while one of these windows is in front.
param([string]$Open, [string]$Close, [switch]$Status, [string]$Url)
$ErrorActionPreference = 'SilentlyContinue'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
function Out-Json($o) { [Console]::Out.Write((ConvertTo-Json -InputObject $o -Compress -Depth 4)) }

$root = Join-Path $env:LOCALAPPDATA 'valo\media'
New-Item -ItemType Directory -Force $root | Out-Null
$stateFile = Join-Path $root 'state.json'
$APPS = @{
    yt    = @{ url = 'https://www.youtube.com/tv'; full = $true; ua = 'Mozilla/5.0 (SMART-TV; LINUX; Tizen 6.0) AppleWebKit/537.36 (KHTML, like Gecko) 76.0.3809.146/6.0 TV Safari/537.36' }
    music = @{ url = 'https://open.spotify.com'; full = $true }
    netflix = @{ url = 'https://www.netflix.com/browse'; full = $true }
    web   = @{ url = 'https://www.google.com'; full = $false }
}

Add-Type @'
using System; using System.Runtime.InteropServices;
public static class ValoMediaWin {
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int c);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte sc, uint f, UIntPtr e);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    public static void Front(IntPtr h) {
        if (IsIconic(h)) ShowWindow(h, 9);
        keybd_event(0x12, 0, 0, UIntPtr.Zero); keybd_event(0x12, 0, 2, UIntPtr.Zero);   // a tap of Alt lets us take the foreground
        SetForegroundWindow(h);
    }
    public static void Close(IntPtr h) { PostMessage(h, 0x10, IntPtr.Zero, IntPtr.Zero); }
}
'@

function Get-State {
    $s = @{}
    if (Test-Path $stateFile) { $j = Get-Content $stateFile -Raw | ConvertFrom-Json; foreach ($p in $j.PSObject.Properties) { $s[$p.Name] = [int]$p.Value } }
    $s
}
function Save-State($s) { [IO.File]::WriteAllText($stateFile, (ConvertTo-Json -InputObject $s -Compress)) }
# the Edge browser process of an app (its profile folder is in the command line), $null when it is not running
$script:edges = $null
function Find-App($app, [switch]$Fresh) {
    $dir = Join-Path $root $app
    if ($Fresh -or $null -eq $script:edges) { $script:edges = @(Get-CimInstance Win32_Process -Filter "Name='msedge.exe'" -Property ProcessId, CommandLine) }
    $p = $script:edges | Where-Object { $_.CommandLine -like "*$dir*" -and $_.CommandLine -notlike '*--type=*' } | Select-Object -First 1
    if ($p) { Get-Process -Id $p.ProcessId } else { $null }
}
function Edge {
    foreach ($p in "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe", "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe") { if (Test-Path $p) { return $p } }
    $null
}

if ($Status) {
    $o = @{}; foreach ($a in $APPS.Keys) { $o[$a] = [bool](Find-App $a) }
    Out-Json $o; return
}

if ($Close) {
    $p = Find-App $Close
    if ($p) {
        if ($p.MainWindowHandle -ne 0) { [ValoMediaWin]::Close($p.MainWindowHandle); Start-Sleep -Milliseconds 1500 }
        if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force }
    }
    $s = Get-State; $s.Remove($Close); Save-State $s
    Out-Json @{ ok = $true }; return
}

if ($Open) {
    $cfg = $APPS[$Open]
    if (-not $cfg) { Out-Json @{ ok = $false; error = 'unknown app' }; return }
    $s = Get-State
    $p = Find-App $Open
    if ($p -and -not $Url) {
        # already open: bring its window back
        $p.Refresh()
        if ($p.MainWindowHandle -ne 0) { [ValoMediaWin]::Front($p.MainWindowHandle) }
        $s[$Open] = $p.Id; Save-State $s
        Out-Json @{ ok = $true; app = $Open; again = $true }; return
    }
    $edge = Edge
    if (-not $edge) { Out-Json @{ ok = $false; error = 'Microsoft Edge не знайдено' }; return }
    $dir = Join-Path $root $Open
    $ea = @("--user-data-dir=`"$dir`"", '--no-first-run', '--no-default-browser-check', '--disable-features=msEdgeSidebarV2,msUndersideButton', '--hide-crash-restore-bubble')
    if ($cfg.ua) { $ea += "--user-agent=`"$($cfg.ua)`"" }
    $u = if ($Url) { $Url } else { $cfg.url }
    if ($cfg.full) { $ea += "--app=$u"; $ea += '--start-fullscreen' } else { $ea += '--start-maximized'; $ea += '--new-window'; $ea += $u }
    $started = Start-Process $edge -ArgumentList $ea -PassThru
    # a running instance of the same profile takes the window over and the new process exits: find the one that stays
    $pid2 = $started.Id
    for ($i = 0; $i -lt 20; $i++) { Start-Sleep -Milliseconds 300; $q = Find-App $Open -Fresh; if ($q) { $pid2 = $q.Id; if ($q.MainWindowHandle -ne 0) { break } } }
    $s[$Open] = $pid2; Save-State $s
    $q = Get-Process -Id $pid2; if ($q -and $q.MainWindowHandle -ne 0) { [ValoMediaWin]::Front($q.MainWindowHandle) }
    Add-Content -LiteralPath "$env:TEMP\valo-media.log" -Value ((Get-Date -f s) + " open $Open pid $pid2")
    Out-Json @{ ok = $true; app = $Open }; return
}
Out-Json @{ ok = $false; error = 'usage: -Open|-Close|-Status' }
