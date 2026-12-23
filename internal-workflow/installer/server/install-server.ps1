<#
  Installs or upgrades the server on this computer. Run by ServerSetup.exe with administrator rights.
  First run : private PostgreSQL cluster (local connections only) -> services -> setup -> firewall -> start.
  Later runs: safety backup -> stop -> database migrations -> start. Data is never replaced.
  The administrator password arrives in a temporary file that this script deletes; it is never written to the log.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $AppDir,
    [Parameter(Mandatory)] [string] $DataDir,
    [ValidateSet('PrepareUpgrade', 'Install')] [string] $Phase = 'Install',
    [string] $BackupDir = '',
    [string] $ServerName = 'Internal Workflow Server',
    [string] $AdminUser = 'admin',
    [string] $AdminPasswordFile = '',
    [ValidateRange(1024, 65535)] [int] $Port = 47443,
    [ValidateRange(1024, 65535)] [int] $DbPort = 47432
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2
$AppService = 'InternalWorkflowServer'
$DbService = 'InternalWorkflowDatabase'
$DiscoveryPort = 47800
$Exe = Join-Path $AppDir 'InternalWorkflow.Server.exe'
$PgBin = Join-Path $AppDir 'pgsql\bin'
$PgData = Join-Path $DataDir 'pgdata'
$StartedFresh = $false
$Existing = Test-Path (Join-Path $DataDir 'server.json')

# Well-known SIDs are used because account names are translated on localised editions of Windows.
$Administrators = '*S-1-5-32-544'
$System = '*S-1-5-18'
$NetworkService = '*S-1-5-20'
$Me = '*' + [Security.Principal.WindowsIdentity]::GetCurrent().User.Value

function Step([string] $text) { Write-Output ('{0:yyyy-MM-dd HH:mm:ss}  {1}' -f (Get-Date), $text) }

function Invoke-Tool([string] $file, [string[]] $arguments) {
    # Native tools write progress to stderr. Only the exit code decides about failure.
    $ErrorActionPreference = 'Continue'
    & $file @arguments 2>&1 | ForEach-Object { "    $_" }
    if ($LASTEXITCODE -ne 0) { throw "$(Split-Path $file -Leaf) failed with exit code $LASTEXITCODE." }
}

function Stop-IfRunning([string] $name) {
    $service = Get-Service $name -ErrorAction SilentlyContinue
    if ($service -and $service.Status -ne 'Stopped') {
        Stop-Service $name -Force
        $service.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(60))
    }
}

function New-Secret {
    $bytes = New-Object byte[] 24
    $random = [Security.Cryptography.RandomNumberGenerator]::Create()
    try { $random.GetBytes($bytes) } finally { $random.Dispose() }
    return -join ($bytes | ForEach-Object { $_.ToString('x2') })
}

function Set-Services {
    if (-not (Get-Service $AppService -ErrorAction SilentlyContinue)) {
        Step 'Registering the server service'
        # New-Service has no option for a virtual account, so the account is set with sc.exe afterwards.
        New-Service -Name $AppService -DisplayName 'Internal Workflow Server' -StartupType Automatic -DependsOn $DbService `
            -Description 'Transactions, tasks, files and chat for the internal network.' `
            -BinaryPathName ('"{0}" run --data "{1}"' -f $Exe, $DataDir) | Out-Null
        Invoke-Tool 'sc.exe' @('config', $AppService, 'obj=', "NT SERVICE\$AppService")
        Invoke-Tool 'sc.exe' @('failure', $AppService, 'reset=', '86400', 'actions=', 'restart/5000/restart/30000/restart/60000')
    }
}

function Grant-Service([string[]] $folders) {
    foreach ($folder in $folders | Select-Object -Unique) {
        Invoke-Tool 'icacls.exe' @($folder, '/grant', "NT SERVICE\${AppService}:(OI)(CI)M", '/Q')
    }
    # The service never needs the key that signs client updates. It may have been moved offline already.
    $key = Join-Path $DataDir 'update-private.pem'
    if (Test-Path $key) { Invoke-Tool 'icacls.exe' @($key, '/inheritance:r', '/grant:r', "${Administrators}:F", '/Q') }
}

function Set-Permissions([string] $backups) {
    Step 'Restricting folder permissions'
    foreach ($folder in @($DataDir, $backups) | Select-Object -Unique) {
        New-Item -ItemType Directory -Force $folder | Out-Null
        Invoke-Tool 'icacls.exe' @($folder, '/inheritance:r', '/grant:r', "${Administrators}:(OI)(CI)F", "${System}:(OI)(CI)F", '/Q')
    }
}

function Set-Firewall {
    Step 'Opening the firewall for the local network only'
    Get-NetFirewallRule -Group 'Internal Workflow' -ErrorAction SilentlyContinue | Remove-NetFirewallRule
    $common = @{ Group = 'Internal Workflow'; Direction = 'Inbound'; Action = 'Allow'; Program = $Exe; RemoteAddress = 'LocalSubnet'; Profile = 'Any' }
    New-NetFirewallRule @common -DisplayName 'Internal Workflow (HTTPS)' -Protocol TCP -LocalPort $Port | Out-Null
    New-NetFirewallRule @common -DisplayName 'Internal Workflow (discovery)' -Protocol UDP -LocalPort $DiscoveryPort | Out-Null
}

function Start-Everything([int] $httpsPort) {
    Step 'Starting the services'
    Start-Service $DbService
    Start-Service $AppService
    for ($i = 0; $i -lt 60; $i++) {
        $client = New-Object Net.Sockets.TcpClient
        try { $client.Connect('127.0.0.1', $httpsPort); Step "The server is listening on port $httpsPort"; return }
        catch { Start-Sleep -Seconds 1 }
        finally { $client.Dispose() }
        if ((Get-Service $AppService).Status -eq 'Stopped') { break }
    }
    throw "The server did not start. See $(Join-Path $DataDir 'logs') and the Windows event log."
}

try {
    if ($Phase -eq 'PrepareUpgrade') {
        # Runs before any program file is replaced, with the old version still installed.
        if (-not $Existing) { Step 'No earlier installation'; exit 0 }
        Stop-IfRunning $AppService
        Start-Service $DbService
        Step 'Taking a safety backup before the upgrade'
        Invoke-Tool $Exe @('backup', '--data', $DataDir)
        Stop-IfRunning $DbService
        exit 0
    }

    if ($Existing) {
        Step 'Upgrading the existing installation'
        Start-Service $DbService
        Invoke-Tool $Exe @('setup', '--data', $DataDir)
        Set-Services
        $saved = Get-Content (Join-Path $DataDir 'server.json') -Raw -Encoding UTF8 | ConvertFrom-Json
        $Port = $saved.HttpsPort
        Grant-Service @($DataDir, $saved.BackupDir)
        Set-Firewall
        Start-Everything $Port
        Step 'Finished'
        exit 0
    }

    if ((Test-Path $DataDir) -and (Get-ChildItem $DataDir -Force | Select-Object -First 1)) { throw "$DataDir is not empty and has no server.json. Its settings may have been deleted. See the restore guide; nothing was changed." }
    if (Get-Service $DbService -ErrorAction SilentlyContinue) { throw "The service $DbService already exists. Uninstall the earlier server first; its data is kept." }
    foreach ($p in @($Port, $DbPort)) {
        if (Get-NetTCPConnection -State Listen -LocalPort $p -ErrorAction SilentlyContinue) { throw "TCP port $p is already used by another program." }
    }
    if (-not $AdminPasswordFile) { throw 'The administrator password file is missing.' }
    $adminPassword = (Get-Content $AdminPasswordFile -Raw -Encoding UTF8).TrimEnd("`r", "`n")
    Remove-Item $AdminPasswordFile -Force
    if (-not $BackupDir) { $BackupDir = Join-Path $DataDir 'backups' }

    $StartedFresh = $true # from here on, everything in the data folder was made by this run
    Set-Permissions $BackupDir

    Step 'Creating the private database'
    New-Item -ItemType Directory $PgData | Out-Null
    # initdb gives up administrator rights by itself, so the current account needs its own permission.
    Invoke-Tool 'icacls.exe' @($PgData, '/grant', "${Me}:(OI)(CI)F", "${NetworkService}:(OI)(CI)F", '/Q')
    $superPassword = New-Secret
    $pwFile = Join-Path $DataDir 'pg-init.txt'
    try {
        [IO.File]::WriteAllText($pwFile, $superPassword)
        Invoke-Tool 'icacls.exe' @($pwFile, '/grant', "${Me}:R", '/Q')
        # Character types must not be "C": the Arabic search index would then find no letters to index.
        Invoke-Tool (Join-Path $PgBin 'initdb.exe') @('-D', $PgData, '-U', 'postgres', "--pwfile=$pwFile", '-A', 'scram-sha-256', '-E', 'UTF8', '--locale=C', '--lc-ctype=en-US')
    }
    finally { Remove-Item $pwFile -Force -ErrorAction SilentlyContinue }
    [IO.File]::AppendAllText((Join-Path $PgData 'postgresql.conf'), "`n# Internal Workflow: reachable from this computer only`nlisten_addresses = '127.0.0.1'`nport = $DbPort`nmax_connections = 100`nlogging_collector = on`nlog_rotation_age = 1d`nlog_filename = 'postgresql-%a.log'`nlog_truncate_on_rotation = on`n")
    Invoke-Tool (Join-Path $PgBin 'pg_ctl.exe') @('register', '-N', $DbService, '-U', 'NT AUTHORITY\NetworkService', '-D', $PgData, '-S', 'auto', '-w')
    Start-Service $DbService

    Step 'Creating the database, the certificate and the first administrator'
    $env:IW_PG_ADMIN = "Host=127.0.0.1;Port=$DbPort;Username=postgres;Password=$superPassword"
    $env:IW_ADMIN_USER = $AdminUser
    $env:IW_ADMIN_PASSWORD = $adminPassword
    try {
        Invoke-Tool $Exe @('setup', '--data', $DataDir, '--pg-bin', $PgBin, '--backups', $BackupDir, '--port', "$Port", '--host', [Net.Dns]::GetHostName(), '--name', $ServerName)
    }
    finally { Remove-Item Env:IW_PG_ADMIN, Env:IW_ADMIN_USER, Env:IW_ADMIN_PASSWORD -ErrorAction SilentlyContinue }

    Set-Services
    Grant-Service @($DataDir, $BackupDir)
    Set-Firewall
    Start-Everything $Port
    Step 'Finished'
    exit 0
}
catch {
    Step "ERROR: $($_.Exception.Message)"
    Write-Output $_.ScriptStackTrace
    $reason = Join-Path $DataDir 'logs\startup-error.txt'
    if (Test-Path $reason) { Get-Content $reason -Encoding UTF8 }
    Get-WinEvent -FilterHashtable @{ LogName = 'Application', 'System'; Level = 1, 2; StartTime = (Get-Date).AddMinutes(-5) } -MaxEvents 8 -ErrorAction SilentlyContinue |
        ForEach-Object { "    [$($_.ProviderName) $($_.Id)] $($_.Message)" }
    if ($StartedFresh -and -not (Test-Path (Join-Path $DataDir 'server.json'))) {
        # Setup did not finish, so there is no data yet. Undo this run to let the installer be started again.
        Stop-Service $DbService -Force -ErrorAction SilentlyContinue
        if (Get-Service $DbService -ErrorAction SilentlyContinue) { & sc.exe delete $DbService }
        Remove-Item (Join-Path $DataDir '*') -Recurse -Force -ErrorAction SilentlyContinue
        Step 'The unfinished installation was removed.'
    }
    exit 1
}
