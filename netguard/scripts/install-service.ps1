# Install NetGuard as a Windows scheduled task that starts at boot.
# Run from an elevated (Administrator) PowerShell:
#   powershell -ExecutionPolicy Bypass -File scripts\install-service.ps1
#
# Binding DNS port 53 needs Administrator rights; the task runs as SYSTEM.

$ErrorActionPreference = "Stop"
$RepoDir = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path

# Prefer the project venv's windowless python, else system pythonw.
$VenvPy = Join-Path $RepoDir "venv\Scripts\pythonw.exe"
if (Test-Path $VenvPy) { $Python = $VenvPy } else { $Python = "pythonw.exe" }

$Action  = New-ScheduledTaskAction -Execute $Python `
             -Argument "-m netguard.daemon" -WorkingDirectory $RepoDir
$Trigger = New-ScheduledTaskTrigger -AtStartup
$Principal = New-ScheduledTaskPrincipal -UserId "SYSTEM" `
             -LogonType ServiceAccount -RunLevel Highest
$Settings = New-ScheduledTaskSettingsSet -RestartCount 3 `
             -RestartInterval (New-TimeSpan -Minutes 1) -StartWhenAvailable

Register-ScheduledTask -TaskName "NetGuard" -Action $Action -Trigger $Trigger `
    -Principal $Principal -Settings $Settings -Force

Start-ScheduledTask -TaskName "NetGuard"
Write-Host "NetGuard task installed and started. It will run at every boot."
Write-Host "Remove with:  Unregister-ScheduledTask -TaskName NetGuard -Confirm:`$false"
