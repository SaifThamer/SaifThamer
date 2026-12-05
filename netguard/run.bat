@echo off
REM One-click launcher for NetGuard on Windows.
REM Requires Python 3.10+ installed (https://www.python.org/downloads/).
setlocal
cd /d "%~dp0"

where py >nul 2>nul && (set "PY=py") || (set "PY=python")

if not exist ".venv\Scripts\python.exe" (
  echo Creating environment (first run only)...
  %PY% -m venv .venv
)

".venv\Scripts\python.exe" -m pip install --upgrade pip
".venv\Scripts\python.exe" -m pip install -r requirements.txt
".venv\Scripts\python.exe" main.py
