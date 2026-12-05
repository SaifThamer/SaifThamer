"""A dependency-free timeline chart painted with QPainter.

Draws stacked per-minute bars of allowed (bottom) and blocked (top) DNS
queries. Colours are the blue/orange colour-blind-safe pair.
"""

from __future__ import annotations

import time

from PySide6.QtCore import QRectF, Qt
from PySide6.QtGui import QColor, QFont, QPainter, QPen
from PySide6.QtWidgets import QWidget

ALLOWED_COLOR = QColor("#3182bd")   # blue
BLOCKED_COLOR = QColor("#e6550d")   # orange
AXIS_COLOR = QColor("#9aa0a6")
GRID_COLOR = QColor("#e4e6e9")
TEXT_COLOR = QColor("#3c4043")


class TimelineChart(QWidget):
    def __init__(self, parent=None):
        super().__init__(parent)
        self._data: list[tuple[int, int, int]] = []
        self.setMinimumHeight(220)

    def set_data(self, series: list[tuple[int, int, int]]) -> None:
        self._data = series
        self.update()

    def paintEvent(self, _event) -> None:  # noqa: N802
        p = QPainter(self)
        p.setRenderHint(QPainter.Antialiasing, False)
        w, h = self.width(), self.height()
        p.fillRect(0, 0, w, h, QColor("#ffffff"))

        left, right, top, bottom = 44, 12, 28, 34
        plot = QRectF(left, top, max(1, w - left - right),
                      max(1, h - top - bottom))

        if not self._data:
            p.setPen(TEXT_COLOR)
            p.drawText(self.rect(), Qt.AlignCenter,
                       "No activity yet — start the DNS server.")
            p.end()
            return

        peak = max((a + b) for _t, a, b in self._data) or 1
        # Round the y-axis max up to a "nice" number.
        y_max = _nice_ceil(peak)

        # Grid + y labels.
        p.setFont(_font(8))
        for i in range(5):
            frac = i / 4
            y = plot.bottom() - frac * plot.height()
            p.setPen(QPen(GRID_COLOR, 1))
            p.drawLine(int(plot.left()), int(y), int(plot.right()), int(y))
            p.setPen(TEXT_COLOR)
            p.drawText(QRectF(0, y - 8, left - 6, 16),
                       Qt.AlignRight | Qt.AlignVCenter, str(int(y_max * frac)))

        # Bars.
        n = len(self._data)
        slot = plot.width() / n
        bar_w = max(1.0, slot * 0.8)
        for i, (_ts, allowed, blocked) in enumerate(self._data):
            x = plot.left() + i * slot + (slot - bar_w) / 2
            a_h = (allowed / y_max) * plot.height()
            b_h = (blocked / y_max) * plot.height()
            p.setPen(Qt.NoPen)
            if a_h > 0:
                p.fillRect(QRectF(x, plot.bottom() - a_h, bar_w, a_h),
                           ALLOWED_COLOR)
            if b_h > 0:
                p.fillRect(QRectF(x, plot.bottom() - a_h - b_h, bar_w, b_h),
                           BLOCKED_COLOR)

        # Axes.
        p.setPen(QPen(AXIS_COLOR, 1))
        p.drawLine(int(plot.left()), int(plot.bottom()),
                   int(plot.right()), int(plot.bottom()))

        # X time labels (every ~1/6 of the window).
        p.setPen(TEXT_COLOR)
        p.setFont(_font(8))
        step = max(1, n // 6)
        for i in range(0, n, step):
            ts = self._data[i][0]
            x = plot.left() + i * slot
            label = time.strftime("%H:%M", time.localtime(ts))
            p.drawText(QRectF(x - 20, plot.bottom() + 4, 40, 16),
                       Qt.AlignCenter, label)

        # Legend.
        self._legend(p, plot)
        p.end()

    def _legend(self, p: QPainter, plot: QRectF) -> None:
        p.setFont(_font(8))
        x = plot.left() + 4
        y = plot.top() + 2
        for color, text in ((ALLOWED_COLOR, "allowed"),
                            (BLOCKED_COLOR, "blocked")):
            p.setPen(Qt.NoPen)
            p.fillRect(QRectF(x, y, 10, 10), color)
            p.setPen(TEXT_COLOR)
            p.drawText(QRectF(x + 14, y - 3, 60, 16),
                       Qt.AlignVCenter | Qt.AlignLeft, text)
            x += 80


def _nice_ceil(value: int) -> int:
    if value <= 5:
        return 5
    import math
    mag = 10 ** int(math.floor(math.log10(value)))
    for m in (1, 2, 2.5, 5, 10):
        step = m * mag
        if step >= value:
            return int(step)
    return int(10 * mag)


def _font(size: int) -> QFont:
    f = QFont()
    f.setPointSize(size)
    return f
