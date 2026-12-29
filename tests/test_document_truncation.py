"""Structured readers must report truncation when rows are capped."""

from __future__ import annotations

from pathlib import Path

from voxclick.documents import MAX_ITEMS, read_document_structured


def test_csv_reports_truncation_when_more_than_max_rows(tmp_path: Path):
    p = tmp_path / "many.csv"
    p.write_text("col\n" + "\n".join(str(i) for i in range(MAX_ITEMS + 5)), encoding="utf-8")
    out = read_document_structured(p)
    assert out["kind"] == "spreadsheet"
    assert out["truncated"] is True
    assert len(out["sheets"][0]["rows"]) <= MAX_ITEMS

    small = tmp_path / "small.csv"
    small.write_text("a,b\n1,2\n3,4\n", encoding="utf-8")
    assert read_document_structured(small)["truncated"] is False


def test_xlsx_reports_truncation_when_sheet_has_more_than_max_rows(tmp_path: Path):
    from openpyxl import Workbook

    p = tmp_path / "many.xlsx"
    wb = Workbook()
    ws = wb.active
    ws.append(["n"])
    for i in range(MAX_ITEMS + 5):
        ws.append([i])
    wb.save(p)

    out = read_document_structured(p)
    assert out["kind"] == "spreadsheet"
    assert out["truncated"] is True
    assert len(out["sheets"][0]["rows"]) <= MAX_ITEMS
