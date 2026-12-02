# valo Pad: phones as gamepads (see valo-pad.cs). Called by the valo console.
#   -Start   -> starts the server (hidden, detached) if it is not running -> {"ok":..,"vigem":bool,"url":..,"qr":png base64,"ips":[..]}
#   -Status  -> {"running":bool,"vigem":bool,"pads":[{"slot","name"}]}
#   -Stop    -> stops the server (all phone pads are unplugged)
#   -Serve   -> the server itself (long-running)
param([switch]$Start, [switch]$Status, [switch]$Stop, [switch]$Serve, [string]$Data, [string]$Tok)
$ErrorActionPreference = 'SilentlyContinue'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
function Out-Json($o) { [Console]::Out.Write(($o | ConvertTo-Json -Compress -Depth 4)) }
$dir = $PSScriptRoot
# a process started through WMI may get no user environment (no LOCALAPPDATA): ask the profile itself
$data = if ($Data) { $Data } else { Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'valo\pad' }; New-Item -ItemType Directory -Force $data | Out-Null
$tokFile = Join-Path $data 'token'; $stFile = Join-Path $data 'status.json'

function Compile {
    # the QR encoder lives in valo Link (valo-link-qr.cs): take just its Qr class
    $qr = [IO.File]::ReadAllText((Join-Path $dir 'valo-link-qr.cs'))
    $a = $qr.IndexOf('public static class Qr {'); $b = $qr.IndexOf('class QuickShare')
    $qrSrc = "namespace ValoPad { using System; using System.Collections.Generic; using System.Drawing; using System.Text;`n" + $qr.Substring($a, $b - $a) + "`n}"
    Add-Type -ReferencedAssemblies System.Drawing, System.Core -TypeDefinition ([IO.File]::ReadAllText((Join-Path $dir 'valo-pad.cs')) + "`n" + $qrSrc)
}
function Token {
    $t = (Get-Content $tokFile -Raw -EA SilentlyContinue)
    if (-not $t -or $t.Trim().Length -lt 16) { $t = -join ((1..20) | ForEach-Object { '0123456789abcdefghjkmnpqrstuvwxyz'[(Get-Random -Maximum 33)] }); Set-Content $tokFile $t -NoNewline }
    $t.Trim()
}
function Running {
    $st = Get-Content $stFile -Raw -EA SilentlyContinue | ConvertFrom-Json
    if ($st -and $st.pid -and (Get-Process -Id $st.pid -EA SilentlyContinue)) { return $st }
    $null
}
function VigemInstalled { (Get-Service ViGEmBus -EA SilentlyContinue).Status -eq 'Running' }   # Get-PnpDevice takes many seconds

if ($Serve) {
    try { Compile } catch { Add-Content ([IO.Path]::GetTempPath() + "valo-pad.log") ((Get-Date -f s) + " compile failed: $_"); exit 1 }
    [ValoPad.Server]::WebDir = $dir; [ValoPad.Server]::DataDir = $data; [ValoPad.Server]::Token = $(if ($Tok) { $Tok } else { Token })
    Add-Content ([IO.Path]::GetTempPath() + "valo-pad.log") ((Get-Date -f s) + " serving, token " + ([ValoPad.Server]::Token).Length + " chars, web " + [ValoPad.Server]::WebDir)
    try { [ValoPad.Server]::Run() } catch { Add-Content ([IO.Path]::GetTempPath() + "valo-pad.log") ((Get-Date -f s) + " stopped: $_") }
    exit
}
if ($Stop) {
    $st = Running; if ($st) { Stop-Process -Id $st.pid -Force }; Remove-Item $stFile -EA SilentlyContinue
    Out-Json @{ ok = $true }; return
}
if ($Status) {
    $st = Running
    Out-Json @{ running = [bool]$st; vigem = (VigemInstalled); pads = @(if ($st) { $st.pads }) }; return
}
if ($Start) {
    if (-not (Running)) {
        Remove-Item $stFile -EA SilentlyContinue
        # fully detached (WMI): a child started with Start-Process would keep this call's output pipe open, and the console would wait forever
        $cmd = 'powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "' + (Join-Path $dir 'valo-pad.ps1') + '" -Serve -Data "' + $data + '" -Tok ' + (Token)
        Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{ CommandLine = $cmd } | Out-Null
        for ($i = 0; $i -lt 40 -and -not (Test-Path $stFile); $i++) { Start-Sleep -Milliseconds 150 }
    }
    try { Compile } catch { Out-Json @{ ok = $false; error = "$_" }; return }
    $ips = @([ValoPad.Server]::Addresses().Split(',') | Where-Object { $_ })
    $url = if ($ips.Count) { "http://$($ips[0]):47810/?t=$(Token)" } else { $null }
    $png = $null
    if ($url) {
        $bmp = [ValoPad.Qr]::Draw($url, 420, [Drawing.Color]::FromArgb(255, 12, 12, 16), [Drawing.Color]::White)
        $ms = New-Object IO.MemoryStream; $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png); $png = [Convert]::ToBase64String($ms.ToArray()); $bmp.Dispose()
    }
    # a public network: the firewall rule (private networks only) keeps phones out -> the window says so
    $pub = $null
    if ($ips.Count) {
        $ifx = (Get-NetIPAddress -IPAddress $ips[0] -EA SilentlyContinue).InterfaceIndex
        $prof = if ($ifx) { Get-NetConnectionProfile -InterfaceIndex $ifx -EA SilentlyContinue }
        if ($prof -and "$($prof.NetworkCategory)" -eq 'Public') { $pub = "$($prof.Name)" }
    }
    Out-Json @{ ok = [bool](Running); vigem = (VigemInstalled); url = $url; qr = $png; ips = $ips; publicNet = $pub }
}
