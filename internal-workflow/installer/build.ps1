<#
  Builds ServerSetup.exe and ClientSetup.exe into artifacts\setup.
  Needs the .NET 10 SDK, Inno Setup 6.4 or later, and the two files described in installer\prereq\README.md.
    powershell -ExecutionPolicy Bypass -File installer\build.ps1
  -ClientOnly builds only the client, for publishing an update.
#>
param([switch] $ClientOnly, [string] $InnoSetup = '')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$out = Join-Path $root 'artifacts'
$setup = Join-Path $out 'setup'
$prereq = Join-Path $PSScriptRoot 'prereq'
[xml] $props = Get-Content (Join-Path $root 'Directory.Build.props')
$version = ($props.SelectSingleNode('//Version')).InnerText

function Run([string] $file, [string[]] $arguments) {
    & $file @arguments
    if ($LASTEXITCODE -ne 0) { throw "$file failed with exit code $LASTEXITCODE." }
}

if (-not $InnoSetup) {
    $InnoSetup = @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $InnoSetup) { throw 'Inno Setup 6 was not found. Install it, or pass -InnoSetup <path to ISCC.exe>.' }
}
if (-not $ClientOnly) {
    $pgZip = Get-ChildItem $prereq -Filter 'postgresql-*-windows-x64-binaries.zip' | Sort-Object Name | Select-Object -Last 1
    $vc = Join-Path $prereq 'vc_redist.x64.exe'
    if (-not $pgZip -or -not (Test-Path $vc)) { throw "Files are missing. See $(Join-Path $prereq 'README.md')." }
}

foreach ($folder in 'client', 'server', 'pgsql') { if (Test-Path (Join-Path $out $folder)) { Remove-Item (Join-Path $out $folder) -Recurse -Force } }
New-Item -ItemType Directory -Force $setup | Out-Null

$publish = @('-c', 'Release', '-r', 'win-x64', '--self-contained', '-p:DebugType=none', '-p:DebugSymbols=false', '-o')
Run 'dotnet' (@('publish', (Join-Path $root 'src/InternalWorkflow.Client')) + $publish + (Join-Path $out 'client'))
Run $InnoSetup @('/Qp', "/DAppVersion=$version", "/DOutDir=$setup", "/DClientDir=$(Join-Path $out 'client')", (Join-Path $PSScriptRoot 'client\client.iss'))

if (-not $ClientOnly) {
    Run 'dotnet' (@('publish', (Join-Path $root 'src/InternalWorkflow.Server')) + $publish + (Join-Path $out 'server'))
    Write-Host "Unpacking $($pgZip.Name)"
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $pg = Join-Path $out 'pgsql'
    $zip = [IO.Compression.ZipFile]::OpenRead($pgZip.FullName)
    try {
        # Only the server and its tools. pgAdmin, the documentation and the headers are not needed.
        foreach ($entry in $zip.Entries | Where-Object { $_.Name -and $_.FullName -match '^pgsql/(bin|lib|share)/' }) {
            $target = [IO.Path]::GetFullPath((Join-Path $out $entry.FullName))
            if (-not $target.StartsWith($pg + [IO.Path]::DirectorySeparatorChar)) { throw "Unexpected path in the archive: $($entry.FullName)" }
            New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $target, $true)
        }
    }
    finally { $zip.Dispose() }
    foreach ($tool in 'initdb', 'pg_ctl', 'postgres', 'pg_dump', 'pg_restore') { if (-not (Test-Path (Join-Path $pg "bin\$tool.exe"))) { throw "$tool.exe is missing from $($pgZip.Name)." } }
    Run $InnoSetup @('/Qp', "/DAppVersion=$version", "/DOutDir=$setup", "/DServerDir=$(Join-Path $out 'server')", "/DPgDir=$pg", "/DVcRedist=$vc", (Join-Path $PSScriptRoot 'server\server.iss'))
}
Get-ChildItem $setup -Filter *.exe | ForEach-Object { '{0}  {1:N0} MB  SHA256 {2}' -f $_.Name, ($_.Length / 1MB), (Get-FileHash $_.FullName).Hash }
