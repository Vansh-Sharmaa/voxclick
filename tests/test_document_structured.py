from __future__ import annotations

import json
from pathlib import Path
from unittest.mock import MagicMock, patch

import pytest

from voxclick.documents import DocumentError, read, read_document_structured


def test_csv_structured_and_redacted(tmp_path: Path):
    p = tmp_path / "budget.csv"
    p.write_text(
        "Item,Amount,Secret\n"
        "Hosting,120,password=hunter2\n"
        "Card,50,4111 1111 1111 1111\n",
        encoding="utf-8",
    )
    out = read_document_structured(p)
    assert out["kind"] == "spreadsheet"
    assert out["type"] == "csv"
    assert out["title"] == "budget.csv"
    assert out["truncated"] is False
    assert len(out["sheets"]) == 1
    sheet = out["sheets"][0]
    assert sheet["name"] == "budget"
    assert sheet["rows"][0] == ["Item", "Amount", "Secret"]
    assert sheet["rows"][1][0] == "Hosting"
    assert "hunter2" not in sheet["rows"][1][2]
    assert "4111" not in sheet["rows"][2][2]


def test_xlsx_structured_multiple_sheets(tmp_path: Path):
    from openpyxl import Workbook

    p = tmp_path / "metrics.xlsx"
    wb = Workbook()
    ws1 = wb.active
    ws1.title = "Revenue"
    ws1.append(["Month", "Total"])
    ws1.append(["Jan", 1000])
    ws1.append([None, None])
    ws1.append(["Feb", None])

    ws2 = wb.create_sheet("Keys")
    ws2.append(["Name", "Value"])
    ws2.append(["Token", "sk-1234567890abcdef1234567890"])
    wb.save(p)

    out = read_document_structured(p)
    assert out["kind"] == "spreadsheet"
    assert out["type"] == "xlsx"
    assert out["title"] == "metrics.xlsx"
    assert [s["name"] for s in out["sheets"]] == ["Revenue", "Keys"]
    assert out["sheets"][0]["rows"] == [["Month", "Total"], ["Jan", "1000"], ["Feb", ""]]
    assert "sk-1234567890" not in out["sheets"][1]["rows"][1][1]


def test_pdf_structured_pages_and_redaction(tmp_path: Path):
    from pypdf import PdfWriter

    p = tmp_path / "report.pdf"
    writer = PdfWriter()
    writer.add_blank_page(width=200, height=200)
    with p.open("wb") as fh:
        writer.write(fh)

    fake_page_1 = MagicMock()
    fake_page_1.extract_text.return_value = "Page one password=hunter2"
    fake_page_2 = MagicMock()
    fake_page_2.extract_text.return_value = "Page two summary"
    fake_reader = MagicMock()
    fake_reader.pages = [fake_page_1, fake_page_2]

    with patch("pypdf.PdfReader", return_value=fake_reader):
        out = read_document_structured(p)

    assert out["kind"] == "pdf"
    assert out["type"] == "pdf"
    assert out["title"] == "report.pdf"
    assert len(out["pages"]) == 2
    assert out["pages"][0]["page"] == 1
    assert "hunter2" not in out["pages"][0]["text"]
    assert out["pages"][1] == {"page": 2, "text": "Page two summary"}


def test_docx_structured_headings_and_tables(tmp_path: Path):
    from docx import Document

    p = tmp_path / "spec.docx"
    doc = Document()
    doc.add_paragraph("Intro line")
    doc.add_heading("Overview", level=1)
    doc.add_paragraph("Details password=secretpass")
    table = doc.add_table(rows=2, cols=2)
    table.cell(0, 0).text = "ColA"
    table.cell(0, 1).text = "ColB"
    table.cell(1, 0).text = "1"
    table.cell(1, 1).text = "2"
    doc.save(p)

    out = read_document_structured(p)
    assert out["kind"] == "document"
    assert out["type"] == "docx"
    assert out["title"] == "spec.docx"
    assert out["sections"][0] == {"heading": "", "text": "Intro line"}
    assert out["sections"][1]["heading"] == "Overview"
    assert "secretpass" not in out["sections"][1]["text"]
    assert "ColA | ColB" in out["sections"][1]["text"]
    assert "1 | 2" in out["sections"][1]["text"]


def test_markdown_structured_respects_code_fences(tmp_path: Path):
    p = tmp_path / "notes.md"
    p.write_text(
        "Preamble\n\n"
        "# First\n"
        "Body 1\n"
        "```bash\n"
        "# not a heading\n"
        "```\n"
        "## Second\n"
        "card 4111 1111 1111 1111\n",
        encoding="utf-8",
    )
    out = read_document_structured(p)
    assert out["kind"] == "document"
    assert out["type"] == "md"
    assert len(out["sections"]) == 3
    assert out["sections"][0] == {"heading": "", "text": "Preamble"}
    assert out["sections"][1]["heading"] == "First"
    assert "# not a heading" in out["sections"][1]["text"]
    assert out["sections"][2]["heading"] == "Second"
    assert "4111" not in out["sections"][2]["text"]


def test_txt_and_json_structured_and_truncation(tmp_path: Path):
    txt = tmp_path / "plain.txt"
    txt.write_text("hello " * 50, encoding="utf-8")
    out_txt = read_document_structured(txt, max_chars=25)
    assert out_txt["kind"] == "document"
    assert out_txt["truncated"] is True
    assert len(out_txt["sections"][0]["text"]) == 25

    js = tmp_path / "data.json"
    js.write_text(json.dumps({"a": 1, "b": "ok"}), encoding="utf-8")
    out_js = read_document_structured(js)
    assert out_js["kind"] == "document"
    assert out_js["type"] == "json"
    assert out_js["sections"][0]["heading"] == "data.json"
    assert '"a": 1' in out_js["sections"][0]["text"]


def test_structured_errors_and_legacy_read_unchanged(tmp_path: Path):
    with pytest.raises(DocumentError):
        read_document_structured(tmp_path / "missing.md")

    bad = tmp_path / "blob.bin"
    bad.write_bytes(b"\x00\x01")
    with pytest.raises(DocumentError):
        read_document_structured(bad)

    md = tmp_path / "ok.md"
    md.write_text("# Title\nHello\n", encoding="utf-8")
    legacy = read(md)
    assert legacy["type"] == "md"
    assert legacy["items"] == 2
    assert "Hello" in legacy["text"]
