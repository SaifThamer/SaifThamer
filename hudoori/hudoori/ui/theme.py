"""ألوان البرنامج وأنماط الواجهة (QSS)."""

THEMES = {
    "teal":    {"name": "فيروزي",  "accent": "#0d9488", "accent2": "#14b8a6", "soft": "#ccfbf1", "dark": "#134e4a"},
    "indigo":  {"name": "نيلي",    "accent": "#4f46e5", "accent2": "#6366f1", "soft": "#e0e7ff", "dark": "#312e81"},
    "emerald": {"name": "زمردي",   "accent": "#059669", "accent2": "#10b981", "soft": "#d1fae5", "dark": "#064e3b"},
    "rose":    {"name": "وردي",    "accent": "#e11d48", "accent2": "#f43f5e", "soft": "#ffe4e6", "dark": "#881337"},
    "amber":   {"name": "كهرماني", "accent": "#d97706", "accent2": "#f59e0b", "soft": "#fef3c7", "dark": "#78350f"},
    "sky":     {"name": "سماوي",   "accent": "#0284c7", "accent2": "#0ea5e9", "soft": "#e0f2fe", "dark": "#0c4a6e"},
}

FONT_FAMILIES = ["Segoe UI", "Tahoma", "Noto Sans Arabic", "Noto Naskh Arabic", "DejaVu Sans", "Arial"]


def palette(name: str) -> dict:
    return THEMES.get(name, THEMES["teal"])


def _arrow_file() -> str:
    """كتابة سهم القوائم المنسدلة كصورة (QSS لا يقبل الصور المضمنة)."""
    import tempfile
    from pathlib import Path
    path = Path(tempfile.gettempdir()) / "hudoori-arrow.svg"
    if not path.exists():
        path.write_text('<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" width="12" height="12" '
                        'fill="none" stroke="#475569" stroke-width="3" stroke-linecap="round" '
                        'stroke-linejoin="round"><path d="m6 9 6 6 6-6"/></svg>')
    return path.as_posix()


def stylesheet(name: str) -> str:
    t = palette(name)
    arrow = _arrow_file()
    return f"""
* {{ font-size: 10pt; }}
QMainWindow, QDialog {{ background: #f1f5f9; }}
QWidget#Page {{ background: #f1f5f9; }}

/* الشريط العلوي */
QFrame#Header {{
    background: qlineargradient(x1:0, y1:0, x2:1, y2:0, stop:0 {t['dark']}, stop:1 #0f172a);
}}
QLabel#AppTitle {{ color: white; font-size: 16pt; font-weight: 700; }}
QLabel#AppSub {{ color: #cbd5e1; font-size: 9pt; }}
QLabel#Clock {{ color: white; font-size: 12pt; font-weight: 600; }}

/* شريط الأدوات بالأيقونات الكبيرة */
QFrame#Ribbon {{ background: white; border-bottom: 1px solid #e2e8f0; }}
QToolButton#RibbonBtn {{
    border: none; border-radius: 10px; padding: 6px 4px; color: #334155;
    font-size: 9pt; min-width: 88px;
}}
QToolButton#RibbonBtn:hover {{ background: {t['soft']}; color: {t['dark']}; }}
QToolButton#RibbonBtn:checked {{ background: {t['accent']}; color: white; font-weight: 600; }}
QFrame#RibbonSep {{ background: #e2e8f0; max-width: 1px; min-width: 1px; margin: 8px 4px; }}

/* لوحة الأجهزة الجانبية */
QFrame#SidePanel {{ background: white; border-left: 1px solid #e2e8f0; }}
QLabel#SideTitle {{ color: #0f172a; font-weight: 700; font-size: 11pt; }}

/* البطاقات */
QFrame#Card {{ background: white; border: 1px solid #e2e8f0; border-radius: 12px; }}
QLabel#PageTitle {{ color: #0f172a; font-size: 15pt; font-weight: 700; }}
QLabel#PageSub {{ color: #64748b; }}
QLabel#StatValue {{ font-size: 22pt; font-weight: 800; }}
QLabel#StatLabel {{ color: #64748b; font-size: 9pt; }}
QLabel#Muted {{ color: #64748b; }}

/* الأزرار */
QPushButton {{
    background: white; color: #1e293b; border: 1px solid #cbd5e1; border-radius: 8px;
    padding: 6px 14px; min-height: 22px;
}}
QPushButton:hover {{ border-color: {t['accent']}; color: {t['dark']}; background: {t['soft']}; }}
QPushButton:pressed {{ background: {t['soft']}; }}
QPushButton:disabled {{ color: #94a3b8; background: #f8fafc; border-color: #e2e8f0; }}
QPushButton#Primary {{ background: {t['accent']}; color: white; border: 1px solid {t['accent']}; font-weight: 600; }}
QPushButton#Primary:hover {{ background: {t['accent2']}; }}
QPushButton#Danger {{ color: #b91c1c; border-color: #fecaca; }}
QPushButton#Danger:hover {{ background: #fee2e2; border-color: #dc2626; }}

/* الحقول */
QLineEdit, QComboBox, QSpinBox, QDateEdit, QTimeEdit, QDateTimeEdit, QTextEdit, QPlainTextEdit {{
    background: white; border: 1px solid #cbd5e1; border-radius: 8px; padding: 5px 8px;
    selection-background-color: {t['accent']}; min-height: 22px;
}}
QLineEdit:focus, QComboBox:focus, QSpinBox:focus, QDateEdit:focus, QTimeEdit:focus,
QDateTimeEdit:focus, QTextEdit:focus, QPlainTextEdit:focus {{ border: 2px solid {t['accent']}; }}
QComboBox::drop-down, QDateEdit::drop-down, QDateTimeEdit::drop-down {{ border: none; width: 24px; }}
QComboBox::down-arrow, QDateEdit::down-arrow, QDateTimeEdit::down-arrow {{ image: url({arrow}); width: 12px; height: 12px; }}
QComboBox QAbstractItemView {{ selection-background-color: {t['soft']}; selection-color: #0f172a; }}
QCheckBox::indicator:checked, QRadioButton::indicator:checked {{ background: {t['accent']}; border: 1px solid {t['accent']}; border-radius: 3px; }}

/* الجداول */
QTableWidget, QTreeWidget, QListWidget {{
    background: white; border: 1px solid #e2e8f0; border-radius: 10px;
    gridline-color: #f1f5f9; alternate-background-color: #f8fafc;
    selection-background-color: {t['soft']}; selection-color: #0f172a;
}}
QHeaderView::section {{
    background: #f8fafc; color: #475569; font-weight: 700; padding: 7px 6px;
    border: none; border-bottom: 2px solid {t['accent']};
}}
QTableWidget::item, QTreeWidget::item {{ padding: 4px; }}
QTreeWidget::item:selected, QListWidget::item:selected {{ background: {t['soft']}; color: #0f172a; }}

QTabWidget::pane {{ border: 1px solid #e2e8f0; border-radius: 10px; background: white; top: -1px; }}
QTabBar::tab {{
    background: transparent; color: #475569; padding: 8px 18px; margin: 0 2px;
    border-bottom: 3px solid transparent; font-weight: 600;
}}
QTabBar::tab:selected {{ color: {t['dark']}; border-bottom: 3px solid {t['accent']}; }}
QTabBar::tab:hover {{ color: {t['accent']}; }}

QGroupBox {{
    background: white; border: 1px solid #e2e8f0; border-radius: 10px; margin-top: 14px;
    padding: 12px 10px 10px 10px; font-weight: 700; color: #0f172a;
}}
QGroupBox::title {{ subcontrol-origin: margin; subcontrol-position: top right; padding: 0 8px; right: 12px; }}

QStatusBar {{ background: white; color: #475569; border-top: 1px solid #e2e8f0; }}
QProgressBar {{ border: 1px solid #cbd5e1; border-radius: 6px; text-align: center; background: #f1f5f9; }}
QProgressBar::chunk {{ background: {t['accent']}; border-radius: 6px; }}
QScrollBar:vertical {{ width: 10px; background: transparent; }}
QScrollBar::handle:vertical {{ background: #cbd5e1; border-radius: 5px; min-height: 30px; }}
QScrollBar:horizontal {{ height: 10px; background: transparent; }}
QScrollBar::handle:horizontal {{ background: #cbd5e1; border-radius: 5px; min-width: 30px; }}
QScrollBar::add-line, QScrollBar::sub-line {{ width: 0; height: 0; }}
QToolTip {{ background: #0f172a; color: white; border: none; padding: 6px; border-radius: 6px; }}
QMenu {{ background: white; border: 1px solid #e2e8f0; padding: 4px; }}
QMenu::item {{ padding: 6px 24px; border-radius: 6px; }}
QMenu::item:selected {{ background: {t['soft']}; color: #0f172a; }}
QSplitter::handle {{ background: #e2e8f0; }}
"""
