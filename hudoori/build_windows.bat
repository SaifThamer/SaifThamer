@echo off
chcp 65001 >nul
echo === بناء برنامج حضوري لويندوز ===
python -m pip install --upgrade pip
python -m pip install -r requirements.txt pyinstaller pillow
python -m PyInstaller --noconfirm hudoori.spec
echo.
echo تم البناء: dist\Hudoori\Hudoori.exe
pause
