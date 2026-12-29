<#
.SYNOPSIS
  يهيئ جهاز قسم: يثق بشهادة الخادم المحلي، ويضيف اختصاراً، ويسمح بالمايكروفون والصوت للمنظومة وحدها. لا يخزن أي بيانات على الجهاز.
.PARAMETER AddHostsEntry
  يضيف اسم الخادم إلى ملف hosts عند عدم وجود DNS داخلي يعرفه.
#>
[CmdletBinding()]
param([switch]$AddHostsEntry)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$me = New-Object Security.Principal.WindowsPrincipal ([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $me.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'شغّلوا الإعداد بصلاحية مدير.' }
$c = Get-Content "$PSScriptRoot\client.json" -Raw -Encoding UTF8 | ConvertFrom-Json
$ca = New-Object Security.Cryptography.X509Certificates.X509Certificate2 "$PSScriptRoot\dms-ca.cer"
if ($ca.Thumbprint -ne $c.CaThumbprint) { throw 'ملف الشهادة لا يطابق إعدادات الحزمة. انسخوا الحزمة من الخادم مجدداً.' }
Import-Certificate "$PSScriptRoot\dms-ca.cer" -CertStoreLocation Cert:\LocalMachine\Root | Out-Null

$resolved = try { [Net.Dns]::GetHostAddresses($c.HostName) } catch { $null }
if (-not $resolved -and -not $AddHostsEntry) { Write-Warning "الاسم $($c.HostName) غير معروف في الشبكة؛ سيُضاف إلى ملف hosts بالعنوان $($c.IPAddress)." }
if ($AddHostsEntry -or -not $resolved) {
  $hosts = "$env:SystemRoot\System32\drivers\etc\hosts"
  $lines = @(Get-Content $hosts | Where-Object { $_ -notmatch "\s$([regex]::Escape($c.HostName))\s*(#.*)?$" })
  Set-Content $hosts ($lines + "$($c.IPAddress) $($c.HostName) # DMS") -Encoding ASCII
}

# المايكروفون والتنبيه الصوتي مسموحان لعنوان المنظومة فقط
foreach ($browser in 'Microsoft\Edge', 'Google\Chrome') {
  foreach ($policy in 'AudioCaptureAllowedUrls', 'AutoplayAllowlist') {
    $key = "HKLM:\SOFTWARE\Policies\$browser\$policy"
    if (-not (Test-Path $key)) { New-Item $key -Force | Out-Null }
    $item = Get-Item $key
    if (@($item.Property | ForEach-Object { $item.GetValue($_) }) -notcontains $c.Url) {
      $n = 1; while ($item.Property -contains "$n") { $n++ }
      New-ItemProperty $key -Name "$n" -Value $c.Url -PropertyType String | Out-Null
    }
  }
}

$exe = @("${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe", "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe", "$env:ProgramFiles\Google\Chrome\Application\chrome.exe", "${env:ProgramFiles(x86)}\Google\Chrome\Application\chrome.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if ($exe) {
  $s = (New-Object -ComObject WScript.Shell).CreateShortcut("$env:PUBLIC\Desktop\DMS.lnk")
  $s.TargetPath = $exe; $s.Arguments = "--app=$($c.Url)"; $s.Description = 'منظومة المراسلات والإحالات'; $s.Save()
}
else { Write-Warning "لم يُعثر على Edge أو Chrome. ثبتوا أحدهما ثم افتحوا $($c.Url)" }

[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
try { Invoke-RestMethod "$($c.Url)/api/health/live" -TimeoutSec 10 | Out-Null; Write-Host "الجهاز جاهز. الخادم يستجيب على $($c.Url)" -ForegroundColor Green }
catch { Write-Warning "اكتمل الإعداد لكن الخادم لا يستجيب على $($c.Url): $($_.Exception.Message)"; exit 1 }
