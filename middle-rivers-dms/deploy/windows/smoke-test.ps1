# اختبار تثبيت كامل على ويندوز نظيف (يُستخدم في CI): تثبيت، دخول، مرفق، نسخ واستعادة تجريبية، إعادة تشغيل، تحديث، إزالة.
param([Parameter(Mandatory)][string]$Package, [Parameter(Mandatory)][string]$Exe)
$ErrorActionPreference = 'Stop'; [Console]::OutputEncoding = [Text.Encoding]::UTF8
function Check($c, $m) { if (-not $c) { throw "فشل: $m" }; Write-Host "✓ $m" }
$data = 'C:\DmsData'; $base = "https://$($env:COMPUTERNAME.ToLower()):8443" # العنوان الذي يفتحه المثبت، لا localhost
# التثبيت الأول بالملف الذي ينزّله المستخدم نفسه وبنافذته
$preview = "$env:TEMP\dms-preview"; New-Item -ItemType Directory -Force $preview | Out-Null
$e = Start-Process $Exe -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', "/LOG=$preview\inno.log", "`"/Options=-Auto -Port 8443 -DataDir $data -BackupDir C:\DmsBackup2 -PreviewDir $preview`"" -PassThru
if (-not $e.WaitForExit(600000)) { Get-Content "$preview\inno.log" -Tail 20; throw 'لم ينته المثبت خلال 10 دقائق' }
if (Test-Path "$preview\error.txt") { Get-Content "$preview\error.txt" -Encoding UTF8 }
Get-ChildItem "$preview\*.png" | ForEach-Object { "PNG:$($_.BaseName):$([Convert]::ToBase64String([IO.File]::ReadAllBytes($_.FullName)))" }
Check (Test-Path "$data\initial-admin.txt") 'التثبيت من ملف exe'
Check (-not (Test-Path "$env:ProgramFiles\DMS-Setup")) 'حُذفت ملفات التثبيت المؤقتة'
$pw = ((Get-Content "$data\initial-admin.txt" -Encoding UTF8) -match '^كلمة المرور: ')[0].Substring(13)
$script:csrf = ''
function Api($method, $url, $body) {
  $p = @{ Method = $method; Uri = "$base/api$url"; WebSession = $script:s; Headers = @{ 'X-CSRF' = $script:csrf }; ContentType = 'application/json; charset=utf-8' }
  if ($null -ne $body) { $p.Body = [Text.Encoding]::UTF8.GetBytes(($body | ConvertTo-Json -Depth 6)) }
  Invoke-RestMethod @p
}
function Login($password) { Api POST '/auth/login' @{ username = 'مدير النظام'; password = $password; deviceName = 'server' } | Out-Null; $m = Api GET '/auth/me'; $script:csrf = $m.csrf; $m }
$script:s = New-Object Microsoft.PowerShell.Commands.WebRequestSession
$null = Login $pw
Api POST '/auth/password' @{ current = $pw; next = 'Smoke-Test-Pass-1' } | Out-Null
Check (-not (Test-Path "$data\initial-admin.txt")) 'حُذف ملف كلمة المرور المؤقتة بعد تغييرها'
$null = Login 'Smoke-Test-Pass-1'
Check ((Api POST '/admin/demo' @{}).count -eq 40) 'البيانات التجريبية'
$pdf = "$env:TEMP\report.pdf"
$to = Get-Date -Format 'yyyy-MM-dd'; $from = (Get-Date).AddDays(-30).ToString('yyyy-MM-dd')
Invoke-WebRequest "$base/api/reports/performance?from=$from&to=$to&format=pdf" -WebSession $script:s -OutFile $pdf -UseBasicParsing
Check ((Get-Item $pdf).Length -gt 5000) 'تقرير PDF عربي (SkiaSharp/HarfBuzz على ويندوز)'
Api POST '/admin/backups' @{} | Out-Null
$b = (Api GET '/admin/backups').items[0]
Check ($b.status -eq 'Succeeded' -and $b.hasSecondary) 'نسخة احتياطية مع نسخة منفصلة'
$d = Api POST '/admin/backups/drill' @{ fileName = $b.fileName }
Check ($d.ok -and $d.transactions -eq 40) 'اختبار الاستعادة'
$r = Api POST '/admin/backups/restore' @{ fileName = $b.fileName; password = 'Smoke-Test-Pass-1' }
Check $r.ok 'الاستعادة الفعلية'
$cfg = Get-Content "$env:ProgramFiles\DMS\app\appsettings.Local.json" -Raw -Encoding UTF8 | ConvertFrom-Json
$env:PGPASSWORD = [regex]::Match($cfg.ConnectionStrings.Dms, 'Password=([^;]+)').Groups[1].Value
$trgm = & "$env:ProgramFiles\DMS\pgsql\bin\psql.exe" -h localhost -p 5433 -U dms -d dms -Atc "SELECT cardinality(show_trgm(U&'\0643\062A\0627\0628'))"
Check ([int]$trgm -gt 0) 'فهرس البحث يعمل مع الحروف العربية'
# الخدمة تعود وحدها بعد إنهائها قسراً
Stop-Process -Name Dms.Api -Force; Start-Sleep 12
Check ((Invoke-RestMethod "$base/api/health/live").ok) 'عادت الخدمة تلقائياً بعد توقف مفاجئ'
Check (-not (Get-Acl "$data\certs\ca.pfx").Access.Where({ $_.IdentityReference.Value -match 'Users|Everyone' })) 'مفاتيح الشهادة محصورة بالمدير'
& "$env:ProgramFiles\DMS\client-setup\Setup-Client.ps1"
Check (Test-Path "$env:PUBLIC\Desktop\DMS.lnk") 'إعداد جهاز القسم'
& "$Package\setup\Install-Server.ps1"
Check (Test-Path "$data\pre-upgrade\*.dump") 'التحديث أخذ نسخة أمان'
$script:s = New-Object Microsoft.PowerShell.Commands.WebRequestSession; $script:csrf = ''
Stop-Service DmsServer
& "$env:ProgramFiles\DMS\app\Dms.Api.exe" --reset-admin
Check ($LASTEXITCODE -eq 0 -and (Test-Path "$data\initial-admin.txt")) 'استرجاع حساب المدير'
Start-Service DmsServer; Start-Sleep 8
$pw = ((Get-Content "$data\initial-admin.txt" -Encoding UTF8) -match '^كلمة المرور: ')[0].Substring(13)
Check ((Login $pw).mustChangePassword) 'الدخول بعد التحديث والاسترجاع'
& "$Package\setup\Uninstall-Server.ps1" -Confirm:$false
Check (-not (Get-Service DmsServer -ErrorAction SilentlyContinue) -and (Test-Path "$data\storage")) 'الإزالة أبقت البيانات'
Write-Host 'اجتاز اختبار التثبيت كل الخطوات' -ForegroundColor Green
