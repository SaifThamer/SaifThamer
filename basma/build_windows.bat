@echo off
rem Build BasmaPro.exe and the installer on Windows.
rem Needs: Python 3.10+ (python.org) and Inno Setup 6 (jrsoftware.org).
cd /d "%~dp0"
python -m pip install -r requirements.txt pyinstaller pillow || goto :err
python packaging\make_icon.py || goto :err
python -m PyInstaller --noconfirm --clean --windowed --name BasmaPro --icon packaging\basma.ico --add-data "web;web" app.py || goto :err
set ISCC="%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe"
if not exist %ISCC% set ISCC="%ProgramFiles%\Inno Setup 6\ISCC.exe"
%ISCC% packaging\basma.iss || goto :err
echo.
echo Done: dist\installer\BasmaPro-Setup-*.exe
exit /b 0
:err
echo Build failed.
exit /b 1
