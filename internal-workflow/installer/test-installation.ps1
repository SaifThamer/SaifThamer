<#
  Installs the built server on THIS computer, checks it, upgrades it, restores a backup and removes it again.
  For a disposable test computer only. Needs PowerShell 7 with administrator rights.
#>
param([Parameter(Mandatory)] [string] $SetupDir, [switch] $IUnderstandThisIsATestComputer,
    [string] $UpdateSetup = "", [string] $UpdateVersion = "", [string] $Screenshots = "$env:TEMP\iw-screenshots")
$ErrorActionPreference = 'Stop'
if (-not $IUnderstandThisIsATestComputer) { throw 'This installs, changes and removes the server. Run it on a test computer only.' }
if (Get-Service InternalWorkflow* -ErrorAction SilentlyContinue) { throw 'The server is already installed here.' }

$app = "$env:ProgramFiles\InternalWorkflow\Server"
$exe = "$app\InternalWorkflow.Server.exe"
$data = 'C:\IwTest\Data'
$backups = 'C:\IwTest\Backups'
$log = "$env:ProgramData\InternalWorkflow-setup.log"
$url = 'https://localhost:47443/api'
$password = 'Test' + [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(8)) + '1a'

function Check([string] $what, [bool] $ok) { if ($ok) { Write-Host "PASS  $what" } else { throw "FAIL  $what" } }
function Setup([string] $file, [string] $arguments) {
    $p = Start-Process $file "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART $arguments" -Wait -PassThru
    if ($p.ExitCode -ne 0) { if (Test-Path $log) { Get-Content $log | Write-Host }; Get-ChildItem $data\logs, $data\pgdata\log -File -ErrorAction SilentlyContinue | Get-Content -Tail 40 | Write-Host; throw "$file ended with $($p.ExitCode)" }
}
# The certificate is self-signed; its fingerprint is compared with server-trust.json below, as the client does.
function Api([string] $method, [string] $path, $body = $null) {
    $a = @{ Method = $method; Uri = "$url/$path"; SkipCertificateCheck = $true; Headers = @{ Authorization = "Bearer $script:token" } }
    if ($null -ne $body) { $a.Body = [Text.Encoding]::UTF8.GetBytes((ConvertTo-Json $body)); $a.ContentType = 'application/json' }
    try { $r = Invoke-RestMethod @a; $r <# lists are passed on item by item #> } catch { throw "$method $path : $($_.Exception.Message) $($_.ErrorDetails.Message)" }
}
function SignIn([string] $user = 'admin', [string] $secret = $password) { $script:token = ''; $script:token = (Api POST 'auth/login' @{ userName = $user; password = $secret; machine = 'TEST'; clientVersion = '1.0.0' }).token }
# Transactions belong to a department, so they are made by a department manager and not by the administrator.
function SignInManager { SignIn 'manager' "New$password" }

Write-Host '--- First installation'
$env:IW_ADMIN_PASSWORD = $password
Setup "$SetupDir\ServerSetup.exe" "/DataDir=`"$data`" /BackupDir=`"$backups`" /ServerName=`"خادم الاختبار`""
Remove-Item Env:IW_ADMIN_PASSWORD
Get-Content $log | Write-Host
foreach ($name in 'InternalWorkflowDatabase', 'InternalWorkflowServer') { $s = Get-CimInstance Win32_Service -Filter "Name='$name'"; Check "$name runs automatically as $($s.StartName)" ($s.State -eq 'Running' -and $s.StartMode -eq 'Auto') }
Check 'server account is not privileged' ((Get-CimInstance Win32_Service -Filter "Name='InternalWorkflowServer'").StartName -eq 'NT SERVICE\InternalWorkflowServer')
Check 'database listens on this computer only' (-not (Get-NetTCPConnection -State Listen -LocalPort 47432 | Where-Object LocalAddress -ne '127.0.0.1'))
Check 'two firewall rules' (@(Get-NetFirewallRule -Group 'Internal Workflow').Count -eq 2)
Check 'password is not in the log' (-not (Select-String -Path $log -SimpleMatch $password -Quiet))
$acl = (Get-Acl "$data\server.json").Access.IdentityReference.Value
Check "ordinary users cannot read server.json ($($acl -join ', '))" (-not ($acl | Where-Object { $_ -match 'Users|Everyone|Authenticated' }))
Check 'the service cannot read the update key' (-not ((Get-Acl "$data\update-private.pem").Access.IdentityReference.Value | Where-Object { $_ -match 'NT SERVICE|Users' }))
Check 'client package is complete' ((Test-Path "$app\ClientPackage\ClientSetup.exe") -and (Test-Path "$app\ClientPackage\server-trust.json"))
Check 'client is installed and trusts this server' ((Test-Path "$env:ProgramFiles\InternalWorkflow\Client\InternalWorkflow.Client.exe") -and (Test-Path "$env:ProgramData\InternalWorkflow\server-trust.json"))

$trust = Get-Content "$data\server-trust.json" -Raw | ConvertFrom-Json
$tcp = [Net.Sockets.TcpClient]::new('localhost', 47443)
$tls = [Net.Security.SslStream]::new($tcp.GetStream(), $false, { $true })
$tls.AuthenticateAsClient('localhost')
Check 'certificate matches server-trust.json' ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($tls.RemoteCertificate.GetRawCertData())) -eq $trust.Fingerprint)
$tls.Dispose()

SignIn
$status = Api GET 'admin/status'
Check 'database and storage work' ($status.databaseOk -and $status.storageOk)
Write-Host "INFO  malware scanner available: $($status.scannerAvailable)"
$null = Api POST 'org/departments' @{ code = 'OPS'; name = 'العمليات'; isActive = $true }
$department = (Api GET 'org' | Where-Object code -eq 'OPS').id
$role = (Api GET 'roles' | Where-Object name -eq 'Department Manager').id
$null = Api POST 'users' @{ userName = 'manager'; fullName = 'مدير العمليات'; departmentId = $department; isActive = $true; roleIds = @($role); password = $password }
SignIn 'manager'
$null = Api POST 'auth/password' @{ currentPassword = $password; newPassword = "New$password" }
SignInManager
$transaction = [guid]::NewGuid(); $file = [guid]::NewGuid()
$null = Api POST 'transactions' @{ id = $transaction; title = 'خارطة القطاع السابع'; priority = 'Normal'; asDraft = $false }
$bytes = [Text.Encoding]::UTF8.GetBytes('محتوى الاختبار')
$null = Invoke-RestMethod -Method Post -SkipCertificateCheck -Uri "$url/transactions/$transaction/files?fileId=$file&name=test.txt" -Headers @{ Authorization = "Bearer $token" } -ContentType 'application/octet-stream' -Body $bytes
Check 'file is stored' (@(Api GET "transactions/$transaction/files").Count -ge 1)
# The harmless EICAR sample, built in pieces so that this script is not itself reported.
$eicar = [Text.Encoding]::ASCII.GetBytes('X5O!P%@AP[4\PZX54(P^)7CC)7}$EICAR-' + 'STANDARD-ANTIVIRUS-TEST-FILE!$H+H*')
try { $null = Invoke-RestMethod -Method Post -SkipCertificateCheck -Uri "$url/transactions/$transaction/files?fileId=$([guid]::NewGuid())&name=eicar.txt" -Headers @{ Authorization = "Bearer $token" } -ContentType 'application/octet-stream' -Body $eicar; Write-Host 'INFO  EICAR sample was accepted: Defender did not scan it' }
catch { Write-Host "INFO  EICAR sample was refused: $($_.ErrorDetails.Message)" }
$pdf = Invoke-WebRequest -SkipCertificateCheck -Uri "$url/reports/ByDepartment?format=pdf&arabic=true&offset=180" -Headers @{ Authorization = "Bearer $token" }
Check 'PDF report' ([Text.Encoding]::ASCII.GetString($pdf.Content[0..3]) -eq '%PDF')
$config = Get-Content "$data\server.json" -Raw | ConvertFrom-Json
$env:PGPASSWORD = [regex]::Match($config.ConnectionString, 'Password=([^;]+)').Groups[1].Value
$trigrams = & "$app\pgsql\bin\psql.exe" -h 127.0.0.1 -p 47432 -U internal_workflow -d internal_workflow -Atc 'SELECT count(*) FROM (SELECT unnest(show_trgm("SearchText")) FROM "Transactions") x'
Remove-Item Env:PGPASSWORD
Check "Arabic text is indexed ($trigrams trigrams)" ([int]$trigrams -gt 10)

Write-Host '--- Restart and backup'
Restart-Service InternalWorkflowServer
Start-Sleep 8
SignIn
# As after a power cut and a restart of Windows: nothing runs, and starting the server must bring up its database first.
Stop-Service InternalWorkflowDatabase -Force
Check 'both services are stopped' (-not (Get-Service InternalWorkflow* | Where-Object Status -ne 'Stopped'))
Start-Service InternalWorkflowServer
Start-Sleep 8
Check 'the server starts its database by itself' (-not (Get-Service InternalWorkflow* | Where-Object Status -ne 'Running'))
SignIn
$backup = Api POST 'admin/backups'
Check "backup by the service account $($backup.error)" $backup.success
$null = Api POST "admin/backups/$($backup.id)/verify"
Write-Host 'PASS  backup verified by a trial restore'

Write-Host '--- Upgrade over the existing installation'
$sets = @(Get-ChildItem "$backups\sets").Count
Setup "$SetupDir\ServerSetup.exe" ''
Get-Content $log | Write-Host
Check 'safety backup was taken' (@(Get-ChildItem "$backups\sets").Count -gt $sets)
SignInManager
Check 'data survived the upgrade' ((Api GET "transactions/$transaction").title -eq 'خارطة القطاع السابع')

Write-Host '--- Restore'
SignIn
$null = Api POST 'org/departments' @{ code = 'LATE'; name = 'بعد النسخة'; isActive = $true }
Stop-Service InternalWorkflowServer
& $exe restore --data $data --set $backup.path --yes --with-identity
Check 'restore command' ($LASTEXITCODE -eq 0)
Start-Service InternalWorkflowServer
Start-Sleep 8
SignIn
Check 'restored to the time of the backup' (@(Api GET 'org').Count -eq 1)
SignInManager
Check 'service can store files after a restore' ((Invoke-WebRequest -Method Post -SkipCertificateCheck -Uri "$url/transactions/$transaction/files?fileId=$([guid]::NewGuid())&name=again.txt" -Headers @{ Authorization = "Bearer $token" } -ContentType 'application/octet-stream' -Body $bytes).StatusCode -lt 300)

Write-Host '--- The client on the desktop, and a signed update'
if (-not $UpdateSetup) { throw 'Give -UpdateSetup and -UpdateVersion: a client installer newer than the installed one.' }
# A second department with an employee, who answers over the network while the first person watches the screen.
SignIn
$null = Api POST 'org/departments' @{ code = 'GIS'; name = 'نظم المعلومات'; isActive = $true }
$null = Api POST 'users' @{ userName = 'colleague'; fullName = 'سارة كريم'; departmentId = (Api GET 'org' | Where-Object code -eq 'GIS').id; isActive = $true; roleIds = @((Api GET 'roles' | Where-Object name -eq 'Employee').id); password = $password }
SignIn 'colleague'
$null = Api POST 'auth/password' @{ currentPassword = $password; newPassword = "New$password" }
$publish = {
    & $exe publish-update --data $data --file $UpdateSetup --version $UpdateVersion --key "$data\update-private.pem"
    Check 'publish-update' ($LASTEXITCODE -eq 0)
}
& "$PSScriptRoot\test-client.ps1" -User 'manager' -Password "New$password" -AdminPassword $password -Screenshots $Screenshots -PublishUpdate $publish -UpdatedVersion $UpdateVersion -TransactionTitle 'خارطة القطاع السابع'

Write-Host '--- Uninstall'
Start-Process "$app\unins000.exe" '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART' -Wait
Start-Sleep 5
Check 'services and firewall rules are gone' (-not (Get-Service InternalWorkflow* -ErrorAction SilentlyContinue) -and -not (Get-NetFirewallRule -Group 'Internal Workflow' -ErrorAction SilentlyContinue))
Check 'data and backups are kept' ((Test-Path "$data\pgdata\PG_VERSION") -and (Test-Path $backup.path))
Write-Host 'ALL PASSED'
