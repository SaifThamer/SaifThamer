@echo off
REM ============================================================
REM  One-click: build NetGuard.exe + a Windows installer.
REM  Produces dist\NetGuard-Setup.exe
REM  Requires: Python 3.10+  and  Inno Setup 6
REM            (free: https://jrsoftware.org/isdl.php)
REM ============================================================
cd /d "%~dp0"
powershell -ExecutionPolicy Bypass -File "scripts\build-installer.ps1"
echo.
pause
