<#
.SYNOPSIS
  يزيل خدمة المنظومة وبرنامجها. تبقى البيانات والمرفقات والنسخ الاحتياطية وPostgreSQL في مكانها دائماً.
#>
[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]
param([string]$InstallDir = "$env:ProgramFiles\DMS")
$ErrorActionPreference = 'Stop'
$me = New-Object Security.Principal.WindowsPrincipal ([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $me.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'شغّلوا PowerShell بخيار «تشغيل كمسؤول».' }
$config = "$InstallDir\app\appsettings.Local.json"
if (-not (Test-Path $config)) { throw "لا يوجد تثبيت في $InstallDir" }
$data = (Get-Content $config -Raw -Encoding UTF8 | ConvertFrom-Json).Dms.DataDir
if (-not $PSCmdlet.ShouldProcess('DmsServer', 'إزالة الخدمة والبرنامج')) { return }
if (Get-Service DmsServer -ErrorAction SilentlyContinue) { Stop-Service DmsServer -Force; & sc.exe delete DmsServer | Out-Null }
Get-NetFirewallRule -Name 'DMS-Https' -ErrorAction SilentlyContinue | Remove-NetFirewallRule
# الإعدادات تحوي كلمة مرور القاعدة وعبارة النسخ؛ بدونها لا يمكن الوصول إلى البيانات الباقية
Copy-Item $config "$data\appsettings.Local.saved.json" -Force
& icacls.exe "$data\appsettings.Local.saved.json" /inheritance:r /grant:r '*S-1-5-18:F' '*S-1-5-32-544:F' /Q | Out-Null
Remove-Item "$InstallDir\app", "$InstallDir\client-setup" -Recurse -Force
Write-Host "أُزيل البرنامج. البيانات باقية في: $data"
Write-Host "الإعدادات محفوظة في: $data\appsettings.Local.saved.json"
