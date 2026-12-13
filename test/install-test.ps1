# Installs, runs, upgrades and uninstalls ThermalLog. Needs administrator rights; meant for a throwaway machine.
$ErrorActionPreference = 'Stop'
$setup = "$PSScriptRoot\..\dist\ThermalLog-Setup.exe"
$dir = "$env:ProgramFiles\ThermalLog"
$data = "$env:LOCALAPPDATA\ThermalLog\data"
$key = 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\ThermalLog'
$link = "$env:ProgramData\Microsoft\Windows\Start Menu\Programs\ThermalLog.lnk"
function Check($what, $ok) { if ($ok) { "ok    $what" } else { throw "FAILED: $what" } }
function Setup($file, $arguments) { (Start-Process $file $arguments -Wait -PassThru).ExitCode }
function HasTask { [bool](Get-ScheduledTask ThermalLog -ErrorAction SilentlyContinue) }
function Rows { (Get-ChildItem "$data\*.csv" -ErrorAction SilentlyContinue | Get-Content | Measure-Object -Line).Lines }

Check 'install exits 0' ((Setup $setup '/S /autostart') -eq 0)
Check 'app installed' (Test-Path "$dir\ThermalLog.exe")
Check 'sensor library installed' (Test-Path "$dir\lib\LibreHardwareMonitorLib.dll")
Check 'start menu shortcut' (Test-Path $link)
Check 'listed in installed apps' (Test-Path $key)
Check 'autostart task runs as administrator' ((Get-ScheduledTask ThermalLog).Principal.RunLevel -eq 'Highest')

$p = Start-Process "$dir\ThermalLog.exe" -PassThru
Start-Sleep 25
Check 'app stays running' (-not $p.HasExited)
Check 'window opened' ((Get-Process -Id $p.Id).MainWindowHandle -ne 0)
Check 'logs to the user profile' ((Rows) -gt 5)
Get-ChildItem "$data\*.csv" | Get-Content -Tail 2

Check 'upgrade over a running copy exits 0' ((Setup $setup '/S') -eq 0)
Check 'running copy was closed' $p.HasExited
Check 'upgrade keeps autostart' (HasTask)

$null = Start-Process "$dir\ThermalLog.exe" '--tray' -PassThru
Start-Sleep 8
Check 'uninstall exits 0' ((Setup "$dir\uninstall.exe" '/uninstall /S') -eq 0)
Start-Sleep 10
Check 'folder removed' (-not (Test-Path $dir))
Check 'shortcut removed' (-not (Test-Path $link))
Check 'uninstall entry removed' (-not (Test-Path $key))
Check 'autostart task removed' (-not (HasTask))
Check 'logs kept' ((Rows) -gt 5)
