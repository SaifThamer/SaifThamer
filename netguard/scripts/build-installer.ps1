# Build NetGuard.exe AND package it into a Windows installer (setup.exe).
#   powershell -ExecutionPolicy Bypass -File scripts\build-installer.ps1
# Requires: Python 3.10+ and Inno Setup 6 (https://jrsoftware.org/isdl.php).
# Output: dist\NetGuard-Setup.exe

$ErrorActionPreference = "Stop"
$RepoDir = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
Set-Location $RepoDir

# 1) Build the single-file exe.
if (-not (Test-Path ".buildenv\Scripts\python.exe")) {
  Write-Host "Creating build environment..."
  python -m venv .buildenv
}
& ".buildenv\Scripts\python.exe" -m pip install --upgrade pip
& ".buildenv\Scripts\python.exe" -m pip install -r requirements.txt -r build-requirements.txt
& ".buildenv\Scripts\python.exe" -m PyInstaller --clean --noconfirm netguard.spec

# 2) Locate the Inno Setup compiler.
$iscc = $null
foreach ($p in @(
  "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
  "C:\Program Files\Inno Setup 6\ISCC.exe")) {
  if (Test-Path $p) { $iscc = $p; break }
}
if (-not $iscc) { $iscc = (Get-Command iscc -ErrorAction SilentlyContinue).Source }
if (-not $iscc) {
  Write-Host ""
  Write-Host "[!] Inno Setup not found. Install it (free) from:"
  Write-Host "    https://jrsoftware.org/isdl.php"
  Write-Host "    then run this script again."
  exit 1
}

# 3) Compile the installer.
& $iscc "packaging\netguard.iss"

Write-Host ""
Write-Host "Done. Installer:  dist\NetGuard-Setup.exe"
Write-Host "Share that file; running it installs NetGuard with a Start Menu"
Write-Host "shortcut and an optional 'start with Windows' option."
