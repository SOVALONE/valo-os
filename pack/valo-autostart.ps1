# valo.os: make sure the shell is running after sign-in.
# Windows sometimes skips entries of HKCU\...\Run at logon (seen on 26300: valo-bar, valo-taskbar, Discord, OneDrive were not started).
# A per-user scheduled task («valo.os — запуск», at logon + 20 s) runs this; it only starts what is not running yet.
#   -Register   -> create / refresh the scheduled task (no administrator rights needed)
param([switch]$Register)
$ErrorActionPreference = 'SilentlyContinue'
$quill = $PSScriptRoot
if ($Register) {
    # through a headless conhost: where Windows Terminal is the default terminal, -WindowStyle Hidden still leaves a terminal window open
    $a = New-ScheduledTaskAction -Execute 'conhost.exe' -Argument "--headless powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$quill\valo-autostart.ps1`""
    $t = New-ScheduledTaskTrigger -AtLogOn -User "$env:USERDOMAIN\$env:USERNAME"; $t.Delay = 'PT20S'
    $s = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Minutes 4) -MultipleInstances IgnoreNew
    $p = New-ScheduledTaskPrincipal -UserId "$env:USERDOMAIN\$env:USERNAME" -LogonType Interactive -RunLevel Limited
    Register-ScheduledTask -TaskName 'valo.os — запуск' -Action $a -Trigger $t -Settings $s -Principal $p -Force -ErrorAction Stop | Out-Null
    [Console]::Out.Write('{"ok":true}'); return
}
$log = "$env:TEMP\valo-autostart.log"
function L($m) { Add-Content -LiteralPath $log -Value ((Get-Date -f s) + ' ' + $m) }
$zebar = 'C:\Program Files\glzr.io\Zebar\zebar.exe'
$vexe = Join-Path $quill 'bin\valo.exe'
if (Test-Path (Join-Path $env:LOCALAPPDATA 'valo\hub-cs')) {
    # 1.33.0: valo.exe is the whole panel (bar, dock, hub); no Zebar
    if ((Test-Path $vexe) -and -not (Get-CimInstance Win32_Process -Filter "Name='valo.exe'" | Where-Object { $_.CommandLine -match '\sbar\s*$' })) { Start-Process $vexe -ArgumentList 'bar'; L 'started valo.exe bar (Windows had skipped it)' }
} elseif (-not (Get-Process zebar -ErrorAction SilentlyContinue) -and (Test-Path $zebar)) {
    # the one-shot taskbar hider first (the dock starts the full helper once Zebar is up)
    Start-Process conhost.exe -ArgumentList '--headless', 'powershell.exe', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-WindowStyle', 'Hidden', '-File', "$quill\valo-shell.ps1", '-HideTaskbar'
    Start-Process $zebar; L 'started zebar (Windows had skipped it)'
}
# valo Link only when it is installed (its Run entry exists) and not running
$run = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
if ($run.'valo-link' -and -not (Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" | Where-Object { $_.CommandLine -like '*valo-link.ps1*' })) {
    Start-Process conhost.exe -ArgumentList '--headless', 'powershell.exe', '-NoProfile', '-STA', '-ExecutionPolicy', 'Bypass', '-WindowStyle', 'Hidden', '-File', "$quill\valo-link.ps1", '--hidden'
    L 'started valo Link'
}
# live wallpaper: Lively sometimes comes up with an empty layout (no wallpaper at all) -> put back the last valo wallpaper
$layout = "$env:LOCALAPPDATA\Lively Wallpaper\WallpaperLayout.json"
$wlog = "$env:TEMP\valo-wallpaper.log"
if ((Test-Path $layout) -and (Test-Path $wlog)) {
    for ($i = 0; $i -lt 12 -and -not (Get-Process Lively -ErrorAction SilentlyContinue); $i++) { Start-Sleep -Seconds 5 }
    Start-Sleep -Seconds 10   # Lively restores its layout a few seconds after it starts
    $last = Get-Content $wlog | Select-String 'setwp (\S+)' | Select-Object -Last 1
    if ($last -and (Get-Process Lively -ErrorAction SilentlyContinue) -and ((Get-Content $layout -Raw).Trim() -in '', '[]')) {
        $w = $last.Matches[0].Groups[1].Value
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$quill\valo-wallpaper.ps1" -Theme $w | Out-Null
        L "wallpaper $w restored (Lively had none)"
    }
}
L 'check done'
