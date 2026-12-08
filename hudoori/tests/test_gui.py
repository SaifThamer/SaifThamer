"""اختبار دخاني للواجهة: فتح كل الصفحات وتشغيل التدفق الكامل مع الجهاز التجريبي."""
import os

import pytest

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")
pytest.importorskip("PySide6")

from hudoori import services  # noqa: E402
from hudoori.db import Database  # noqa: E402
from hudoori.simulator import Simulator  # noqa: E402


@pytest.fixture(scope="module")
def app():
    from hudoori.app import make_app
    return make_app(["test"])


def test_all_pages_and_reports(app, tmp_path, monkeypatch):
    from PySide6.QtWidgets import QMessageBox

    from hudoori.ui import widgets
    from hudoori.ui.main_window import MainWindow
    from hudoori.ui.page_reports import REPORTS

    monkeypatch.setattr(QMessageBox, "information", lambda *a, **k: None)
    monkeypatch.setattr(widgets, "confirm", lambda *a, **k: True)
    db = Database(tmp_path / "g.db")
    sim = Simulator().start()
    try:
        db.x("INSERT INTO devices(name, ip, port) VALUES ('تجريبي', '127.0.0.1', ?)", (sim.port,))
        dev = db.one("SELECT * FROM devices")
        services.download_users(db, dev)
        services.download_attendance(db, dev)
        win = MainWindow(db)
        win.resize(1400, 860)
        win.show()
        for key in win.pages:
            win.open_page(key)
            app.processEvents()
        assert win.pages["home"].table.rowCount() == 10
        assert win.pages["employees"].table.rowCount() == 10
        rep = win.pages["reports"]
        win.open_page("reports")
        for i, (key, _t) in enumerate(REPORTS):
            rep.kind.setCurrentIndex(i)
            rep.refresh()
            app.processEvents()
            if key in ("daily", "summary", "sheet"):
                assert rep.table.rowCount() > 0, key
        rep.kind.setCurrentIndex(1)
        rep.refresh()
        from hudoori import export
        cols, rows = rep.table.data_matrix()
        export.to_excel(str(tmp_path / "r.xlsx"), rep._title(), cols, rows, "x")
        export.to_pdf(str(tmp_path / "r.pdf"), rep._html())
        assert (tmp_path / "r.pdf").stat().st_size > 1000
        shots = os.environ.get("HUDOORI_SHOTS")
        if shots:
            for key in ("home", "devices", "employees", "shifts", "reports", "logs", "settings"):
                win.open_page(key)
                if key == "reports":
                    rep.kind.setCurrentIndex(2)
                    rep.refresh()
                app.processEvents()
                win.grab().save(os.path.join(shots, f"{key}.png"))
        win._quit_hooks.clear()
        win.hide()
    finally:
        sim.stop()
