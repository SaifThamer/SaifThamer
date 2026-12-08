"""توليد أيقونة البرنامج assets/hudoori.png (يحوّلها PyInstaller إلى ico عند البناء)."""
import os
import sys
from pathlib import Path

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")
sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from PySide6.QtWidgets import QApplication  # noqa: E402

from hudoori.ui.icons import app_icon  # noqa: E402

app = QApplication([])
out = Path(__file__).resolve().parents[1] / "assets"
out.mkdir(exist_ok=True)
ic = app_icon()
ic.pixmap(256, 256).save(str(out / "hudoori.png"))
print("saved", out / "hudoori.png")
