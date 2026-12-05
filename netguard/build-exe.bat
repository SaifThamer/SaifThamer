@echo off
REM ============================================================
REM  One-click builder: produces dist\NetGuard.exe on Windows.
REM  Requires Python 3.10+ (https://www.python.org/downloads/,
REM  tick "Add Python to PATH" during install).
REM  Double-click this file, wait a few minutes, done.
REM ============================================================
setlocal
cd /d "%~dp0"

where py >nul 2>nul && (set "PY=py") || (set "PY=python")

%PY% --version >nul 2>nul
if errorlevel 1 (
  echo.
  echo [!] Python was not found. Install it from:
  echo     https://www.python.org/downloads/
  echo     and tick "Add Python to PATH" during setup, then run this again.
  echo.
  pause
  exit /b 1
)

echo Creating build environment (first run only)...
if not exist ".buildenv\Scripts\python.exe" %PY% -m venv .buildenv

echo Installing build tools...
".buildenv\Scripts\python.exe" -m pip install --upgrade pip
".buildenv\Scripts\python.exe" -m pip install -r requirements.txt -r build-requirements.txt

echo Building NetGuard.exe ...
".buildenv\Scripts\python.exe" -m PyInstaller --clean --noconfirm netguard.spec

echo.
if exist "dist\NetGuard.exe" (
  echo [OK] Done!  Your file is:   %cd%\dist\NetGuard.exe
  echo Copy that single file to any Windows PC and double-click to run.
  echo (Run as Administrator if you use DNS port 53.)
) else (
  echo [!] Build finished but dist\NetGuard.exe was not found. See messages above.
)
echo.
pause
