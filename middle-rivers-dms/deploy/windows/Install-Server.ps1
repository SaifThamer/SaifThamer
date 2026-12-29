<#
.SYNOPSIS
  يثبت خادم المنظومة أو يحدّثه: PostgreSQL، قاعدة البيانات، شهادة HTTPS محلية، خدمة ويندوز، وجدار الحماية.
.DESCRIPTION
  لا يحتاج إلى إنترنت. شغّلوه من PowerShell بصلاحية مدير على جهاز الخادم. إعادة تشغيله على خادم مثبت تعني التحديث مع بقاء البيانات.
.EXAMPLE
  .\Install-Server.ps1 -DataDir D:\DmsData -SecondaryBackupDir E:\DmsBackups -Networks 192.168.10.0/24
#>
[CmdletBinding()]
param(
  # الاسم الذي تفتحه أجهزة الأقسام في المتصفح
  [string]$HostName = $env:COMPUTERNAME.ToLower(),
  # عناوين IP الثابتة للخادم؛ تُكتشف تلقائياً إن تُركت فارغة
  [string[]]$IPAddress = @(),
  [int]$Port = 443,
  [string]$InstallDir = "$env:ProgramFiles\DMS",
  [string]$DataDir = "$env:ProgramData\DMS",
  # قرص آخر تُنسخ إليه كل نسخة احتياطية
  [string]$SecondaryBackupDir = '',
  # الشبكات المسموح لها بالاتصال؛ فارغة = كل الشبكات الداخلية الخاصة
  [string[]]$Networks = @(),
  [int]$PostgresPort = 5433
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$Service = 'DmsServer'; $PgService = 'DmsPostgres'; $Account = "NT SERVICE\$Service"
$Package = Split-Path $PSScriptRoot -Parent
if (-not (Test-Path "$Package\app\Dms.Api.exe")) { $Package = $PSScriptRoot }
$App = "$InstallDir\app"; $PgDir = "$InstallDir\pgsql"; $PgData = "$DataDir\pgdata"; $Certs = "$DataDir\certs"; $Config = "$App\appsettings.Local.json"
$Utf8 = New-Object Text.UTF8Encoding $false

function Step($t) { Write-Host "`n== $t" -ForegroundColor Cyan }
function New-Secret([int]$bytes = 24) {
  $b = New-Object byte[] $bytes; $r = [Security.Cryptography.RandomNumberGenerator]::Create(); $r.GetBytes($b); $r.Dispose()
  -join ($b | ForEach-Object { 'abcdefghjkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789'[$_ % 55] })
}
function Run($exe, [string[]]$arguments) { & $exe @arguments; if ($LASTEXITCODE -ne 0) { throw "فشل الأمر $exe (رمز $LASTEXITCODE)" } }
# يحصر الوصول إلى المجلد بالنظام والمدير وحسابات محددة. SID بدل الأسماء لأنها تختلف بحسب لغة ويندوز
function Protect($path, [string[]]$grants) { Run 'icacls.exe' (@($path, '/inheritance:r', '/grant:r', '*S-1-5-18:(OI)(CI)F', '*S-1-5-32-544:(OI)(CI)F') + ($grants | ForEach-Object { '/grant'; $_ }) + '/Q') | Out-Null }

$me = New-Object Security.Principal.WindowsPrincipal ([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $me.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'شغّلوا PowerShell بخيار «تشغيل كمسؤول».' }
if (-not (Test-Path "$Package\app\Dms.Api.exe")) { throw "ملفات البرنامج غير موجودة في $Package\app" }
$upgrade = Test-Path $Config
$old = if ($upgrade) { Get-Content $Config -Raw -Encoding UTF8 | ConvertFrom-Json } else { $null }
if ($upgrade) {
  Step 'خادم مثبت مسبقاً: تحديث مع بقاء البيانات والإعدادات'
  # المسارات المعتمدة عند التثبيت الأول تغلب على القيم الافتراضية
  $DataDir = $old.Dms.DataDir; $PgData = "$DataDir\pgdata"; $Certs = "$DataDir\certs"
  if ($old.ConnectionStrings.Dms -match 'Port=(\d+)') { $PostgresPort = [int]$Matches[1] }
  if (-not $PSBoundParameters.ContainsKey('Port') -and $old.Kestrel.Endpoints.Https.Url -match ':(\d+)$') { $Port = [int]$Matches[1] }
  if (-not $PSBoundParameters.ContainsKey('HostName')) { $HostName = $old.Install.HostName }
  if (-not $PSBoundParameters.ContainsKey('Networks')) { $Networks = @($old.Install.Networks) }
}
else {
  $busy = Get-NetTCPConnection -State Listen -LocalPort $Port -ErrorAction SilentlyContinue
  if ($busy) { throw "المنفذ $Port مستخدم من برنامج آخر. أوقفوه أو اختاروا منفذاً آخر بالخيار -Port." }
}
if (-not $IPAddress) { $IPAddress = @(Get-NetIPAddress -AddressFamily IPv4 | Where-Object { $_.IPAddress -notmatch '^(127\.|169\.254\.)' } | ForEach-Object IPAddress) }
New-Item -ItemType Directory -Force $InstallDir, $DataDir, $Certs | Out-Null

# ───── PostgreSQL ─────
if (-not (Get-Service $PgService -ErrorAction SilentlyContinue)) {
  Step 'تثبيت PostgreSQL (بضع دقائق)'
  $setup = Get-ChildItem "$Package\prereq" -Filter 'postgresql-*-windows-x64.exe' -ErrorAction SilentlyContinue | Select-Object -First 1
  if (-not $setup) { throw 'مثبت PostgreSQL غير موجود في مجلد prereq من الحزمة.' }
  if ((Test-Path $PgData) -and (Get-ChildItem $PgData -Force)) { throw "المجلد $PgData غير فارغ ولا توجد خدمة تستخدمه. انقلوه إلى مكان آخر ثم أعيدوا المحاولة." }
  $super = New-Secret; $opt = "$env:TEMP\dms-pg-$([guid]::NewGuid().ToString('N')).opt"
  # ملف خيارات بدل سطر الأوامر كي لا تظهر كلمة المرور في قائمة العمليات
  [IO.File]::WriteAllText($opt, (@('mode=unattended', 'unattendedmodeui=none', "superpassword=$super", "serverport=$PostgresPort", "prefix=$PgDir", "datadir=$PgData", "servicename=$PgService", 'enable-components=server,commandlinetools', 'disable-components=pgAdmin,stackbuilder', 'create_shortcuts=0') -join "`r`n"), $Utf8)
  try { $p = Start-Process $setup.FullName -ArgumentList '--optionfile', "`"$opt`"" -Wait -PassThru } finally { Remove-Item $opt -Force }
  if ($p.ExitCode -ne 0 -or -not (Get-Service $PgService -ErrorAction SilentlyContinue)) { throw "فشل تثبيت PostgreSQL (رمز $($p.ExitCode)). السجل في $env:TEMP\install-postgresql.log" }
  $env:PGPASSWORD = $super
  $psql = @('-h', 'localhost', '-p', "$PostgresPort", '-U', 'postgres', '-d', 'postgres', '-v', 'ON_ERROR_STOP=1', '-q', '-c')
  # القاعدة تخدم الجهاز نفسه فقط؛ لا تصل إليها أجهزة الأقسام
  Run "$PgDir\bin\psql.exe" ($psql + "ALTER SYSTEM SET listen_addresses = 'localhost'")
  Restart-Service $PgService
  [IO.File]::WriteAllText("$DataDir\postgres-superuser.txt", $super, $Utf8)
  Remove-Item Env:PGPASSWORD
}
$PgBin = "$PgDir\bin"
if ((Get-Service $PgService).Status -ne 'Running') { Start-Service $PgService }

# ───── إيقاف الإصدار السابق ونسخة أمان ─────
if (Get-Service $Service -ErrorAction SilentlyContinue) { Stop-Service $Service -Force; (Get-Service $Service).WaitForStatus('Stopped', '00:01:00') }
if ($upgrade) {
  Step 'نسخة أمان من قاعدة البيانات قبل التحديث'
  $safe = "$DataDir\pre-upgrade"; New-Item -ItemType Directory -Force $safe | Out-Null
  $env:PGPASSWORD = [regex]::Match($old.ConnectionStrings.Dms, 'Password=([^;]+)').Groups[1].Value
  Run "$PgBin\pg_dump.exe" @('-h', 'localhost', '-p', "$PostgresPort", '-U', 'dms', '-Fc', '-f', "$safe\$(Get-Date -Format 'yyyy-MM-dd_HHmmss').dump", 'dms')
  Remove-Item Env:PGPASSWORD
}

# ───── دور قاعدة البيانات ─────
if (-not $upgrade) {
  Step 'إنشاء قاعدة البيانات وحسابها'
  $dbPass = New-Secret
  $env:PGPASSWORD = (Get-Content "$DataDir\postgres-superuser.txt" -Raw).Trim()
  $sql = "$env:TEMP\dms-role-$([guid]::NewGuid().ToString('N')).sql"
  [IO.File]::WriteAllText($sql, @"
DO `$`$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'dms') THEN CREATE ROLE dms; END IF; END `$`$;
ALTER ROLE dms LOGIN CREATEDB NOSUPERUSER PASSWORD '$dbPass';
SELECT 'CREATE DATABASE dms OWNER dms' WHERE NOT EXISTS (SELECT 1 FROM pg_database WHERE datname = 'dms') \gexec
"@, $Utf8)
  try { Run "$PgBin\psql.exe" @('-h', 'localhost', '-p', "$PostgresPort", '-U', 'postgres', '-d', 'postgres', '-v', 'ON_ERROR_STOP=1', '-q', '-f', $sql) } finally { Remove-Item $sql -Force; Remove-Item Env:PGPASSWORD }
}

# ───── شهادة HTTPS ─────
$pfx = "$Certs\server.pfx"; $caFile = "$Certs\dms-ca.cer"
$names = @($HostName, 'localhost') + $(if ($env:USERDNSDOMAIN) { "$HostName.$($env:USERDNSDOMAIN.ToLower())" }) | Select-Object -Unique
$san = (@($names | ForEach-Object { "DNS=$_" }) + @(@('127.0.0.1') + $IPAddress | ForEach-Object { "IPAddress=$_" })) -join '&'
$sanFile = "$Certs\san.txt"
$renew = -not (Test-Path $pfx) -or (Get-Content $sanFile -Raw -ErrorAction SilentlyContinue) -ne $san -or (Get-PfxData $pfx -Password (ConvertTo-SecureString $old.Kestrel.Endpoints.Https.Certificate.Password -AsPlainText -Force)).EndEntityCertificates[0].NotAfter -lt (Get-Date).AddDays(60)
if ($renew) {
  Step "إصدار شهادة للخادم: $san"
  $caPfx = "$Certs\ca.pfx"; $caPassFile = "$Certs\ca-password.txt"; $store = 'Cert:\LocalMachine\My'
  if (Test-Path $caPfx) { $ca = Import-PfxCertificate $caPfx -CertStoreLocation $store -Password (ConvertTo-SecureString (Get-Content $caPassFile -Raw) -AsPlainText -Force) -Exportable }
  else {
    $ca = New-SelfSignedCertificate -Subject "CN=DMS Local CA ($HostName)" -KeyAlgorithm RSA -KeyLength 3072 -HashAlgorithm SHA256 -KeyExportPolicy Exportable -KeyUsage CertSign, CRLSign -CertStoreLocation $store -NotAfter (Get-Date).AddYears(15) -TextExtension '2.5.29.19={critical}{text}ca=1&pathlength=0'
    $caPass = New-Secret; [IO.File]::WriteAllText($caPassFile, $caPass, $Utf8)
    Export-PfxCertificate -Cert $ca -FilePath $caPfx -Password (ConvertTo-SecureString $caPass -AsPlainText -Force) | Out-Null
    Export-Certificate -Cert $ca -FilePath $caFile | Out-Null
  }
  # المتصفحات ترفض شهادات الخوادم التي تتجاوز 825 يوماً؛ تُجدد بإعادة تشغيل هذا السكربت
  $cert = New-SelfSignedCertificate -Subject "CN=$HostName" -Signer $ca -KeyAlgorithm RSA -KeyLength 2048 -HashAlgorithm SHA256 -KeyExportPolicy Exportable -CertStoreLocation $store -NotAfter (Get-Date).AddDays(820) -TextExtension "2.5.29.17={text}$san", '2.5.29.37={text}1.3.6.1.5.5.7.3.1'
  $pfxPass = New-Secret
  Export-PfxCertificate -Cert $cert -FilePath $pfx -Password (ConvertTo-SecureString $pfxPass -AsPlainText -Force) -ChainOption EndEntityCertOnly | Out-Null
  Remove-Item "$store\$($cert.Thumbprint)", "$store\$($ca.Thumbprint)" -DeleteKey
  Get-ChildItem Cert:\LocalMachine\CA | Where-Object Thumbprint -eq $ca.Thumbprint | Remove-Item
  [IO.File]::WriteAllText($sanFile, $san, $Utf8)
}
else { $pfxPass = $old.Kestrel.Endpoints.Https.Certificate.Password }
Import-Certificate $caFile -CertStoreLocation Cert:\LocalMachine\Root | Out-Null

# ───── البرنامج وإعداداته ─────
Step 'نسخ البرنامج'
$dbConn = if ($upgrade) { $old.ConnectionStrings.Dms } else { "Host=localhost;Port=$PostgresPort;Database=dms;Username=dms;Password=$dbPass" }
$passphrase = if ($upgrade) { $old.Dms.BackupPassphrase } else { New-Secret 32 }
if (Test-Path $App) { Remove-Item $App -Recurse -Force }
Copy-Item "$Package\app" $App -Recurse
$dms = [ordered]@{ DataDir = $DataDir; BackupPassphrase = $passphrase; PostgresBin = $PgBin }
if ($SecondaryBackupDir) { $dms.SecondaryBackupDir = $SecondaryBackupDir }
if ($Networks) { $dms.AllowedNetworks = @('127.0.0.0/8', '::1/128') + $Networks }
$json = [ordered]@{
  ConnectionStrings = @{ Dms = $dbConn }
  Kestrel = @{ Endpoints = @{ Https = @{ Url = "https://*:$Port"; Certificate = @{ Path = $pfx; Password = $pfxPass } } } }
  Dms = $dms
  Install = @{ HostName = $HostName; Networks = @($Networks); At = (Get-Date -Format 's') }
} | ConvertTo-Json -Depth 8
[IO.File]::WriteAllText($Config, $json, $Utf8)

# ───── الخدمة ─────
Step 'تسجيل الخدمة'
if (-not (Get-Service $Service -ErrorAction SilentlyContinue)) {
  New-Service -Name $Service -BinaryPathName "`"$App\Dms.Api.exe`"" -DisplayName 'DMS Server' -Description 'منظومة المراسلات والإحالات الإلكترونية' -StartupType Automatic -DependsOn $PgService | Out-Null
  Run 'sc.exe' @('config', $Service, 'obj=', $Account) | Out-Null
}
# إعادة تشغيل تلقائية عند أي توقف غير متوقع
Run 'sc.exe' @('failure', $Service, 'reset=', '86400', 'actions=', 'restart/5000/restart/15000/restart/60000') | Out-Null
Run 'sc.exe' @('failureflag', $Service, '1') | Out-Null
Run 'sc.exe' @('failure', $PgService, 'reset=', '86400', 'actions=', 'restart/5000/restart/15000/restart/60000') | Out-Null

Protect $App @("${Account}:(OI)(CI)RX")
# مجلد البيانات: الخدمة تكتب فيه، وحساب PostgreSQL (NetworkService) يصل إلى pgdata فقط
Run 'icacls.exe' @($DataDir, '/inheritance:r', '/grant:r', '*S-1-5-18:(OI)(CI)F', '*S-1-5-32-544:(OI)(CI)F', '/grant', "${Account}:(OI)(CI)M", '/grant', '*S-1-5-20:(RX)', '/Q') | Out-Null
Protect $PgData @('*S-1-5-20:(OI)(CI)F')
Protect $Certs @("${Account}:(RX)")
Run 'icacls.exe' @($pfx, '/inheritance:r', '/grant:r', '*S-1-5-18:F', '*S-1-5-32-544:F', "${Account}:R", '/Q') | Out-Null
foreach ($f in @("$DataDir\postgres-superuser.txt")) { if (Test-Path $f) { Run 'icacls.exe' @($f, '/inheritance:r', '/grant:r', '*S-1-5-18:F', '*S-1-5-32-544:F', '/Q') | Out-Null } }
if ($SecondaryBackupDir) { New-Item -ItemType Directory -Force $SecondaryBackupDir | Out-Null; Protect $SecondaryBackupDir @("${Account}:(OI)(CI)M") }

Step 'جدار الحماية'
Get-NetFirewallRule -Name 'DMS-Https' -ErrorAction SilentlyContinue | Remove-NetFirewallRule
$remote = if ($Networks) { $Networks } else { @('LocalSubnet', '10.0.0.0/8', '172.16.0.0/12', '192.168.0.0/16') }
New-NetFirewallRule -Name 'DMS-Https' -DisplayName 'DMS Server (HTTPS)' -Direction Inbound -Protocol TCP -LocalPort $Port -RemoteAddress $remote -Action Allow | Out-Null

Step 'بدء الخدمة والتحقق منها'
Start-Service $Service
$base = "https://localhost$(if ($Port -ne 443) { ":$Port" })"; $ok = $false
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
foreach ($i in 1..60) { try { $ok = (Invoke-RestMethod "$base/api/health/live" -TimeoutSec 5).ok; if ($ok) { break } } catch { Start-Sleep 1 } }
if (-not $ok) { throw 'لم تستجب الخدمة خلال دقيقة. راجعوا «عارض الأحداث» ← سجلات ويندوز ← التطبيق.' }

# ───── حزمة أجهزة الأقسام ─────
$url = "https://$HostName$(if ($Port -ne 443) { ":$Port" })"
$client = "$InstallDir\client-setup"; New-Item -ItemType Directory -Force $client | Out-Null
Copy-Item $caFile, "$PSScriptRoot\Setup-Client.ps1", "$PSScriptRoot\Setup-Client.cmd" $client -Force
[IO.File]::WriteAllText("$client\client.json", (@{ Url = $url; HostName = $HostName; IPAddress = @($IPAddress)[0]; CaThumbprint = (New-Object Security.Cryptography.X509Certificates.X509Certificate2 $caFile).Thumbprint } | ConvertTo-Json), $Utf8)

# الأدلة وسكربت الإزالة تبقى على الخادم بعد حذف حزمة التثبيت
New-Item -ItemType Directory -Force "$InstallDir\setup" | Out-Null
Copy-Item "$PSScriptRoot\Uninstall-Server.ps1" "$InstallDir\setup" -Force
if (Test-Path "$Package\docs") { Copy-Item "$Package\docs" $InstallDir -Recurse -Force }

Write-Host "`nاكتمل التثبيت." -ForegroundColor Green
Write-Host "عنوان المنظومة: $url"
Write-Host "حزمة إعداد أجهزة الأقسام: $client"
if (-not $upgrade) {
  Write-Host "`nكلمة مرور المدير المؤقتة في: $DataDir\initial-admin.txt"
  Write-Host 'افتحوا المنظومة من هذا الجهاز أولاً وغيّروا كلمة المرور.'
  Write-Host "`nعبارة مرور النسخ الاحتياطية (اكتبوها على ورقة واحفظوها في خزنة خارج الخادم؛ بدونها لا تُستعاد أي نسخة):" -ForegroundColor Yellow
  Write-Host $passphrase -ForegroundColor Yellow
}
