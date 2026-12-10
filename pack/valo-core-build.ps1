# valo.os: builds valo.exe (valo-core.cs) with the .NET Framework C# compiler that every Windows 10/11 has.
# Output: <pack>\bin\valo.exe. A running valo.exe (the kiosk keeper) is renamed aside, not overwritten.
#   -> {"ok":bool,"exe":path,"error":..}
param([switch]$Quiet)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$dir = $PSScriptRoot
$bin = Join-Path $dir 'bin'; New-Item -ItemType Directory -Force $bin | Out-Null
$exe = Join-Path $bin 'valo.exe'; $tmp = Join-Path $bin 'valo.build.exe'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
$ico = Join-Path $dir 'valo-pad.ico'
$argv = @('/nologo', '/target:winexe', '/optimize+', '/platform:anycpu', "/out:$tmp",
    '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll', '/r:System.Web.Extensions.dll', '/r:System.Core.dll')
# now playing: Windows media sessions (WinRT metadata that every Windows 10/11 has)
$fw = Split-Path $csc; $wm = Join-Path $env:WINDIR 'System32\WinMetadata'
$argv += "/r:$wm\Windows.Media.winmd", "/r:$wm\Windows.Foundation.winmd", "/r:$fw\System.Runtime.dll"
$argv += @(Get-ChildItem $dir -Filter 'valo-core*.cs' | Sort-Object Name | ForEach-Object { $_.FullName })
if (Test-Path $ico) { $argv += "/win32icon:$ico" }
try {
    Remove-Item $tmp -Force -EA SilentlyContinue
    $o = & $csc @argv 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $tmp)) { throw "csc: $o" }
    Get-ChildItem $bin -Filter 'valo.old*.exe' | Remove-Item -Force -EA SilentlyContinue   # left over from earlier builds (if no longer running)
    if (Test-Path $exe) {
        try { Remove-Item $exe -Force } catch { Rename-Item $exe ('valo.old' + (Get-Date -f HHmmss) + '.exe') }   # running: Windows lets us rename it
    }
    Rename-Item $tmp 'valo.exe'
    # 1.31.0: «Програми valo» are copies of valo.exe with their own icons: refresh them
    if (Test-Path (Join-Path $env:LOCALAPPDATA 'valo\apps-on')) { & $exe apps refresh | Out-Null }
    if (-not $Quiet) { [Console]::Out.Write((@{ ok = $true; exe = $exe } | ConvertTo-Json -Compress)) }
} catch {
    Add-Content -LiteralPath (Join-Path $env:TEMP 'valo-core-build.log') -Value ((Get-Date -f s) + " $_")
    if (-not $Quiet) { [Console]::Out.Write((@{ ok = $false; error = "$_" } | ConvertTo-Json -Compress)) }
}
