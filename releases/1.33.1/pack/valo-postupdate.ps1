# valo.os: run by valo-update.ps1 after a new version is installed (before Zebar restarts).
# Makes sure every valo widget starts with Zebar (new widgets come with updates).
$ErrorActionPreference = 'SilentlyContinue'
$settings = "$env:USERPROFILE\.glzr\zebar\settings.json"
if (-not (Test-Path $settings)) { return }
$cfg = Get-Content $settings -Raw | ConvertFrom-Json
$list = [Collections.Generic.List[object]]::new(); foreach ($c in @($cfg.startupConfigs)) { if ($c) { $list.Add($c) } }
$bar = $list | Where-Object { $_.pack -eq 'quill' -and $_.widget -eq 'bar' } | Select-Object -First 1
$host_ = $bar -and $bar.preset -like 'host*'
$want = [ordered]@{ menu = 'default'; dock = $(if ($host_) { 'host' } else { 'default' }); control = 'default'; welcome = 'default'; emoji = 'default'; saver = 'default'; desk = 'default' }
$changed = $false
foreach ($w in $want.Keys) {
    if (-not ($list | Where-Object { $_.pack -eq 'quill' -and $_.widget -eq $w })) {
        $list.Add([pscustomobject]@{ pack = 'quill'; widget = $w; preset = $want[$w] }); $changed = $true
    }
}
if ($changed) {
    $cfg.startupConfigs = $list.ToArray()
    [IO.File]::WriteAllText($settings, ($cfg | ConvertTo-Json -Depth 6), [Text.UTF8Encoding]::new($false))
}

# valo Link (phone companion, optional — the valo Store installs it): refresh it only where it is installed
$lb = Join-Path $PSScriptRoot 'valo-link-build.ps1'
if (Test-Path $lb) { & $lb -Refresh }

# Files as the default file manager (1.14.0): once per PC where Files is installed; the menu switch can turn it off later
$fd = Join-Path $env:LOCALAPPDATA 'valo\files-default-done'
$vf = Join-Path $PSScriptRoot 'valo-files.ps1'
if (-not (Test-Path $fd) -and (Test-Path $vf)) {
    $st = & powershell -NoProfile -ExecutionPolicy Bypass -File $vf -Status
    if ("$st" -match '"installed":true') { & powershell -NoProfile -ExecutionPolicy Bypass -File $vf -Set | Out-Null }
    if ("$st" -match '"installed":true') { New-Item -ItemType File -Force $fd | Out-Null }
}

# start-up safety net (1.19.1): a logon task starts Zebar if Windows skipped the Run entry (it does on some builds)
$vt = Get-ScheduledTask -TaskName 'valo.os — запуск' -ErrorAction SilentlyContinue
if (-not $vt -or $vt.Actions[0].Execute -ne 'conhost.exe') {   # 1.19.2: the task runs through a headless conhost (no terminal window)
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'valo-autostart.ps1') -Register | Out-Null
}

# valo Pad (1.21.0): phone gamepads as an app of their own, in the Start menu
& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'valo-pad-app.ps1') -Install | Out-Null

# valo.exe (1.23.0): the C# core is built on this PC; kiosk mode runs on it
& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'valo-core-build.ps1') -Quiet
$vexe = Join-Path $PSScriptRoot 'bin\valo.exe'
if (Test-Path $vexe) {
    & $vexe bar install | Out-Null   # 1.24.0: the top bar is valo.exe (Run entry valo-core); Zebar keeps dock, menu, control centre...
    & $vexe dock install | Out-Null  # 1.25.0: the dock is valo.exe too (inside the bar process); Zebar runs the invisible hub widget instead
    & $vexe console install | Out-Null  # 1.27.0: the console (game mode) is valo.exe too
    & $vexe cc install | Out-Null  # 1.29.0: the control centre (quick settings + day) is valo.exe too
    & $vexe menu install | Out-Null  # 1.26.0: the start menu is valo.exe too (Zebar menu.html stays for settings)
    $wlShell = "$((Get-ItemProperty 'HKCU:\Software\Microsoft\Windows NT\CurrentVersion\Winlogon' -Name Shell -EA SilentlyContinue).Shell)"
    if ($wlShell -like '*valo-kiosk*' -or $wlShell -like '*valo.exe*') { & $vexe kiosk on | Out-Null }   # sign-in setting + valo-off now point at valo.exe
    # a running keeper (older PowerShell one or older valo.exe) hands over to the new valo.exe
    $old = @(Get-CimInstance Win32_Process | Where-Object { ($_.Name -eq 'powershell.exe' -and $_.CommandLine -like '*valo-kiosk.ps1*-Shell*') -or ($_.Name -eq 'valo.exe' -and $_.CommandLine -like '* shell*') })
    if ($old.Count) {
        foreach ($p in $old) { Stop-Process -Id $p.ProcessId -Force }
        Start-Sleep -Milliseconds 500
        Start-Process $vexe -ArgumentList 'shell --nostartup'
    }
    # 1.33.0: the running bar (dock, menu, settings, control centre) still runs the old valo.exe: restart it on the new one
    # (in the hub mode the updater restarts the bar itself)
    $hubFlag = Join-Path $env:LOCALAPPDATA 'valo\hub-cs'
    if (-not (Test-Path $hubFlag) -and @(Get-CimInstance Win32_Process -Filter "Name='valo.exe'" | Where-Object { $_.CommandLine -match '\sbar\s*$' }).Count) { & $vexe bar restart | Out-Null }
    # 1.33.0: valo.exe takes Zebar's place (hub, desktop widgets, screensaver, settings) once Zebar has handed over the settings
    # (store-export.json, written by hub.html 1.33.0+); without them it refuses and the next update tries again
    if (-not (Test-Path $hubFlag) -and (Test-Path (Join-Path $env:LOCALAPPDATA 'valo\store-export.json'))) { & $vexe hub install | Out-Null }
}
