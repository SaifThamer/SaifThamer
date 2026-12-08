"""تصدير الجداول والتقارير إلى Excel و PDF والطباعة، مع دعم كامل للعربية."""
from __future__ import annotations

import html
from datetime import datetime


def to_excel(path: str, title: str, columns: list[str], rows: list[list], subtitle: str = "",
             accent: str = "0d9488") -> None:
    from openpyxl import Workbook
    from openpyxl.styles import Alignment, Border, Font, PatternFill, Side
    from openpyxl.utils import get_column_letter

    wb = Workbook()
    ws = wb.active
    ws.title = title[:30].replace("/", "-")
    ws.sheet_view.rightToLeft = True
    accent = accent.lstrip("#")
    thin = Side(style="thin", color="E2E8F0")
    ws.append([title])
    ws.merge_cells(start_row=1, start_column=1, end_row=1, end_column=max(1, len(columns)))
    ws["A1"].font = Font(size=15, bold=True, color=accent)
    ws["A1"].alignment = Alignment(horizontal="center")
    ws.append([subtitle])
    ws.merge_cells(start_row=2, start_column=1, end_row=2, end_column=max(1, len(columns)))
    ws["A2"].alignment = Alignment(horizontal="center")
    ws["A2"].font = Font(color="64748B")
    ws.append(columns)
    for c in range(1, len(columns) + 1):
        cell = ws.cell(row=3, column=c)
        cell.font = Font(bold=True, color="FFFFFF")
        cell.fill = PatternFill("solid", fgColor=accent)
        cell.alignment = Alignment(horizontal="center", vertical="center", wrap_text=True)
        cell.border = Border(top=thin, bottom=thin, left=thin, right=thin)
    for i, row in enumerate(rows):
        ws.append([_num(v) for v in row])
        for c in range(1, len(columns) + 1):
            cell = ws.cell(row=4 + i, column=c)
            cell.alignment = Alignment(horizontal="center", vertical="center")
            cell.border = Border(top=thin, bottom=thin, left=thin, right=thin)
            if i % 2:
                cell.fill = PatternFill("solid", fgColor="F8FAFC")
    for c, name in enumerate(columns, start=1):
        width = max([len(str(name))] + [len(str(r[c - 1])) for r in rows[:500] if c - 1 < len(r)])
        ws.column_dimensions[get_column_letter(c)].width = min(max(width + 4, 10), 45)
    ws.freeze_panes = "A4"
    wb.save(path)


def _num(v):
    if isinstance(v, str):
        s = v.strip()
        if s.isdigit() and len(s) < 10 and not s.startswith("0"):
            return int(s)
    return v


def to_html(title: str, columns: list[str], rows: list[list], subtitle: str = "", company: str = "",
            accent: str = "#0d9488", colors: list | None = None) -> str:
    head = "".join(f"<th>{html.escape(str(c))}</th>" for c in columns)
    body = []
    for i, r in enumerate(rows):
        cells = []
        for j, v in enumerate(r):
            style = ""
            if colors and i < len(colors) and colors[i] and j in colors[i]:
                style = f' style="color:{colors[i][j]}; font-weight:bold"'
            cells.append(f"<td{style}>{html.escape(str(v if v is not None else ''))}</td>")
        bg = ' bgcolor="#f8fafc"' if i % 2 else ""
        body.append(f"<tr{bg}>{''.join(cells)}</tr>")
    now = datetime.now().strftime("%Y-%m-%d %H:%M")
    return f"""<html dir="rtl"><head><meta charset="utf-8"><style>
body {{ font-family: 'Segoe UI', Tahoma, 'Noto Sans Arabic', Arial; font-size: 9pt; color: #0f172a; }}
h1 {{ color: {accent}; font-size: 16pt; margin: 0; }}
.sub {{ color: #64748b; }}
table {{ border-collapse: collapse; width: 100%; }}
th {{ background: {accent}; color: white; padding: 5px; border: 1px solid {accent}; }}
td {{ padding: 4px; border: 1px solid #e2e8f0; text-align: center; }}
</style></head><body dir="rtl">
<table width="100%" style="border:none"><tr>
<td style="border:none; text-align:right"><h1>{html.escape(title)}</h1><div class="sub">{html.escape(subtitle)}</div></td>
<td style="border:none; text-align:left" class="sub"><b>{html.escape(company)}</b><br>تاريخ الطباعة: {now}</td>
</tr></table><br>
<table width="100%" cellspacing="0" cellpadding="4" dir="rtl"><thead><tr>{head}</tr></thead><tbody>{''.join(body)}</tbody></table>
<p class="sub">عدد السجلات: {len(rows)}</p>
</body></html>"""


def _document(html_text: str):
    from PySide6.QtCore import Qt
    from PySide6.QtGui import QTextDocument, QTextOption

    doc = QTextDocument()
    opt = QTextOption()
    opt.setTextDirection(Qt.RightToLeft)
    doc.setDefaultTextOption(opt)
    doc.setHtml(html_text)
    return doc


def _page_layout(landscape: bool):
    from PySide6.QtCore import QMarginsF
    from PySide6.QtGui import QPageLayout, QPageSize

    return QPageLayout(QPageSize(QPageSize.A4),
                       QPageLayout.Landscape if landscape else QPageLayout.Portrait,
                       QMarginsF(10, 10, 10, 10), QPageLayout.Millimeter)


def to_pdf(path: str, html_text: str, landscape: bool = True) -> None:
    from PySide6.QtGui import QPdfWriter

    writer = QPdfWriter(path)
    writer.setPageLayout(_page_layout(landscape))
    writer.setResolution(110)
    writer.setTitle("Hudoori report")
    doc = _document(html_text)
    doc.setPageSize(writer.pageLayout().paintRectPixels(writer.resolution()).size().toSizeF())
    doc.print_(writer)


def print_html(parent, html_text: str, landscape: bool = True) -> bool:
    from PySide6.QtPrintSupport import QPrinter, QPrintPreviewDialog

    printer = QPrinter(QPrinter.HighResolution)
    printer.setPageLayout(_page_layout(landscape))
    doc = _document(html_text)
    preview = QPrintPreviewDialog(printer, parent)
    preview.setWindowTitle("معاينة الطباعة")
    preview.paintRequested.connect(lambda p: doc.print_(p))
    preview.resize(1100, 800)
    preview.exec()
    return True
