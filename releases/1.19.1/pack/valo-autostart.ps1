# valo.os: make sure the shell is running after sign-in.
# Windows sometimes skips entries of HKCU\...\Run at logon (seen on 26300: valo-bar, valo-taskbar, Discord, OneDrive were not started).
# A per-user scheduled task («valo.os — запуск», at logon + 20 s) runs this; it only starts what is not running yet.
#   -Register   -> create / refresh the scheduled task (no administrator rights needed)
param([switch]$Register)
$ErrorActionPreference = 'SilentlyContinue'
$quill = $PSScriptRoot
if ($Register) {
    $a = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$quill\valo-autostart.ps1`""
    $t = New-ScheduledTaskTrigger -AtLogOn -User "$env:USERDOMAIN\$env:USERNAME"; $t.Delay = 'PT20S'
    $s = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Minutes 2) -MultipleInstances IgnoreNew
    $p = New-ScheduledTaskPrincipal -UserId "$env:USERDOMAIN\$env:USERNAME" -LogonType Interactive -RunLevel Limited
    Register-ScheduledTask -TaskName 'valo.os — запуск' -Action $a -Trigger $t -Settings $s -Principal $p -Force -ErrorAction Stop | Out-Null
    [Console]::Out.Write('{"ok":true}'); return
}
$log = "$env:TEMP\valo-autostart.log"
function L($m) { Add-Content -LiteralPath $log -Value ((Get-Date -f s) + ' ' + $m) }
$zebar = 'C:\Program Files\glzr.io\Zebar\zebar.exe'
if (-not (Get-Process zebar -ErrorAction SilentlyContinue) -and (Test-Path $zebar)) {
    # the one-shot taskbar hider first (the dock starts the full helper once Zebar is up)
    Start-Process conhost.exe -ArgumentList '--headless', 'powershell.exe', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-WindowStyle', 'Hidden', '-File', "$quill\valo-shell.ps1", '-HideTaskbar'
    Start-Process $zebar; L 'started zebar (Windows had skipped it)'
}
# valo Link only when it is installed (its Run entry exists) and not running
$run = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
if ($run.'valo-link' -and -not (Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" | Where-Object { $_.CommandLine -like '*valo-link.ps1*' })) {
    Start-Process powershell.exe -ArgumentList '-NoProfile', '-STA', '-ExecutionPolicy', 'Bypass', '-WindowStyle', 'Hidden', '-File', "$quill\valo-link.ps1", '--hidden'
    L 'started valo Link'
}
L 'check done'
