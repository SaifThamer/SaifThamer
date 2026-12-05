# Build NetGuard.exe on Windows.
#   powershell -ExecutionPolicy Bypass -File scripts\build-exe.ps1
# Output: dist\NetGuard.exe  (a single, self-contained file)

$ErrorActionPreference = "Stop"
$RepoDir = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
Set-Location $RepoDir

Write-Host "Creating build virtualenv..."
python -m venv .buildenv
$Py = Join-Path $RepoDir ".buildenv\Scripts\python.exe"

& $Py -m pip install --upgrade pip
& $Py -m pip install -r requirements.txt -r build-requirements.txt

Write-Host "Building NetGuard.exe..."
& $Py -m PyInstaller --clean --noconfirm netguard.spec

Write-Host ""
Write-Host "Done. The installer-ready file is:  dist\NetGuard.exe"
Write-Host "Copy it to any Windows PC and double-click to run (no Python needed)."
Write-Host "Run as Administrator if you use DNS port 53."
