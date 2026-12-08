# valo.os kiosk mode — moved to C# (valo.exe, valo-core.cs) in 1.23.0. This wrapper keeps the menu's calls working.
#   -Status | -On | -Off | -Enter | -Desktop   -> valo.exe kiosk <same>   (JSON on stdout)
#   -Shell                                      -> valo.exe shell (older sign-in setting; -On rewrites it)
param([switch]$Status, [switch]$On, [switch]$Off, [switch]$Enter, [switch]$Desktop, [switch]$Shell, [switch]$NoStartup)
$ErrorActionPreference = 'SilentlyContinue'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$exe = Join-Path $PSScriptRoot 'bin\valo.exe'
if (-not (Test-Path $exe)) { & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'valo-core-build.ps1') -Quiet }
if (-not (Test-Path $exe)) {
    if ($Shell) { Start-Process "$env:SystemRoot\explorer.exe" }   # never a black screen
    [Console]::Out.Write('{"ok":false,"error":"valo.exe не зібрано"}'); return
}
if ($Shell) { Start-Process $exe -ArgumentList $(if ($NoStartup) { 'shell --nostartup' } else { 'shell' }); return }
$sub = if ($On) { 'on' } elseif ($Off) { 'off' } elseif ($Enter) { 'enter' } elseif ($Desktop) { 'desktop' } else { 'status' }
$o = & $exe kiosk $sub | Out-String   # piped: PowerShell waits for a GUI exe only when its output is read
[Console]::Out.Write($o.Trim())
