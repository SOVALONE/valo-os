# valo Pad launcher: phone gamepads in a window of their own (valo-pad-app.cs), for any game.
#   powershell -STA -WindowStyle Hidden -File valo-pad-app.ps1 [--hidden]
#   -Install   -> Start menu shortcut «valo Pad» (+ icon); valo-postupdate.ps1 refreshes it
param([switch]$Install)
$ErrorActionPreference = 'Stop'
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
if ($Install) {
    $ErrorActionPreference = 'SilentlyContinue'
    $ico = Join-Path $dir 'valo-pad.ico'
    $lnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'valo Pad.lnk'
    $sh = New-Object -ComObject WScript.Shell
    $s = $sh.CreateShortcut($lnk)
    # through a headless conhost: with Windows Terminal as the default terminal, -WindowStyle Hidden still opens a terminal window
    $s.TargetPath = "$env:SystemRoot\System32\conhost.exe"
    $s.Arguments = "--headless `"$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe`" -NoProfile -STA -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$dir\valo-pad-app.ps1`""
    $s.WorkingDirectory = $dir; $s.Description = 'valo Pad — телефон як геймпад Xbox'
    if (Test-Path $ico) { $s.IconLocation = "$ico,0" }
    $s.Save()
    [Console]::Out.Write('{"ok":true}'); return
}
try {
    Add-Type -ReferencedAssemblies System.Web.Extensions, System.Windows.Forms, System.Drawing -Path (Join-Path $dir 'valo-pad-app.cs')
} catch {
    Add-Content -LiteralPath "$env:TEMP\valo-pad.log" -Value ((Get-Date -f s) + " app compile failed: $_")
    exit 1
}
[ValoPadApp.Program]::Dir = $dir
[ValoPadApp.Program]::Main([string[]]$args)
