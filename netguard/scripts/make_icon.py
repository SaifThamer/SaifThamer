#!/usr/bin/env python3
"""Generate the NetGuard app icon (assets/icon.ico + assets/icon.png).

Renders a shield-with-check at high resolution via Qt, then packs the common
icon sizes into a Windows .ico with Pillow. Run from the project root:

    QT_QPA_PLATFORM=offscreen python scripts/make_icon.py
"""

from __future__ import annotations

import os
from pathlib import Path

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

from PySide6.QtCore import QPointF, QRectF, Qt  # noqa: E402
from PySide6.QtGui import (  # noqa: E402
    QBrush, QColor, QLinearGradient, QPainter, QPen, QPixmap, QPolygonF,
)
from PySide6.QtWidgets import QApplication  # noqa: E402
from PIL import Image  # noqa: E402

ASSETS = Path(__file__).resolve().parent.parent / "assets"
SIZES = [16, 24, 32, 48, 64, 128, 256]


def render_png(size: int) -> QPixmap:
    s = size
    pix = QPixmap(s, s)
    pix.fill(Qt.transparent)
    p = QPainter(pix)
    p.setRenderHint(QPainter.Antialiasing)

    def P(x, y):
        return QPointF(x / 64 * s, y / 64 * s)

    # Shield body with a green vertical gradient.
    grad = QLinearGradient(P(0, 4), P(0, 60))
    grad.setColorAt(0, QColor("#34d17a"))
    grad.setColorAt(1, QColor("#1f9d57"))
    p.setBrush(QBrush(grad))
    p.setPen(Qt.NoPen)
    pts = [(32, 4), (57, 14), (57, 34), (32, 60), (7, 34), (7, 14)]
    p.drawPolygon(QPolygonF([P(x, y) for x, y in pts]))

    # Subtle inner border.
    p.setBrush(Qt.NoBrush)
    p.setPen(QPen(QColor(255, 255, 255, 60), max(1.0, s / 64 * 1.5)))
    p.drawPolygon(QPolygonF([P(x, y) for x, y in pts]))

    # White check mark.
    pen = QPen(QColor("white"))
    pen.setWidthF(max(2.0, s / 64 * 6.5))
    pen.setCapStyle(Qt.RoundCap)
    pen.setJoinStyle(Qt.RoundJoin)
    p.setPen(pen)
    p.drawPolyline(QPolygonF([P(20, 33), P(29, 42), P(45, 23)]))
    p.end()
    return pix


def main() -> int:
    app = QApplication([])  # noqa: F841
    ASSETS.mkdir(exist_ok=True)

    # Save the master PNG (256px) for the window/taskbar icon.
    master = ASSETS / "icon.png"
    render_png(256).save(str(master))

    # Build the .ico from PNG renders at each size via Pillow.
    images = []
    for sz in SIZES:
        tmp = ASSETS / f"_tmp_{sz}.png"
        render_png(sz).save(str(tmp))
        images.append(Image.open(tmp).convert("RGBA"))
    images[-1].save(
        ASSETS / "icon.ico",
        format="ICO",
        sizes=[(s, s) for s in SIZES],
    )
    for sz in SIZES:
        (ASSETS / f"_tmp_{sz}.png").unlink(missing_ok=True)

    print("Wrote", ASSETS / "icon.ico", "and", master)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
