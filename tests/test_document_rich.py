"""Rich structured extraction: spreadsheet styling/layout and Markdown blocks."""

from __future__ import annotations

from pathlib import Path

from voxclick.documents import read_document_structured


def test_xlsx_rich_styles_layout_and_number_format(tmp_path: Path):
    from openpyxl import Workbook
    from openpyxl.styles import Alignment, Font, PatternFill

    p = tmp_path / "styled.xlsx"
    wb = Workbook()
    ws = wb.active
    ws.title = "Budget"
    ws["A1"] = "Item"
    ws["A1"].font = Font(bold=True, color="FFFFFF")
    ws["A1"].fill = PatternFill("solid", fgColor="2F5597")
    ws["A1"].alignment = Alignment(horizontal="center")
    ws["B1"] = "Cost"
    ws["B1"].font = Font(bold=True)
    ws["A2"] = "Hosting"
    ws["B2"] = 120
    ws["B2"].number_format = '"$"#,##0'
    ws["A3"] = "Share"
    ws["B3"] = 0.25
    ws["B3"].number_format = "0%"
    ws.column_dimensions["A"].width = 32
    ws.column_dimensions["B"].width = 12
    ws.freeze_panes = "A2"
    ws.merge_cells("A5:B5")
    ws["A5"] = "Total"
    wb.save(p)

    out = read_document_structured(p)
    sheet = out["sheets"][0]
    assert sheet["name"] == "Budget"
    assert sheet["rows"][0] == ["Item", "Cost"]
    assert sheet["rows"][1] == ["Hosting", "$120"]
    assert sheet["rows"][2] == ["Share", "25%"]

    header = sheet["cells"][0][0]
    assert header["v"] == "Item"
    assert header["s"]["b"] is True
    assert header["s"]["bg"] == "#2F5597"
    assert header["s"]["fg"] == "#FFFFFF"
    assert header["s"]["al"] == "center"
    money = sheet["cells"][1][1]
    assert money["v"] == "$120"
    assert money["s"]["nf"] == '"$"#,##0'

    assert sheet["column_widths"][:2] == [32.0, 12.0]
    assert sheet["frozen"] == {"rows": 1, "cols": 0}
    assert "A5:B5" in sheet["merges"]


def test_csv_reports_header_widths_and_delimiter(tmp_path: Path):
    p = tmp_path / "data.tsv"
    p.write_text("Name\tAmount\nHosting\t120\nDomain\t15\n", encoding="utf-8")
    out = read_document_structured(p)
    sheet = out["sheets"][0]
    assert sheet["delimiter"] == "\t"
    assert sheet["frozen"] == {"rows": 1, "cols": 0}
    assert sheet["rows"][0] == ["Name", "Amount"]
    assert len(sheet["column_widths"]) == 2
    assert sheet["column_widths"][0] >= 8


def test_markdown_blocks_include_tables_lists_and_code(tmp_path: Path):
    p = tmp_path / "doc.md"
    p.write_text(
        "# Pricing\n\n"
        "Intro paragraph.\n\n"
        "| Store | Price | Stock |\n"
        "|:------|------:|:-----:|\n"
        "| A | $10 | yes |\n"
        "| B | $20 | no |\n\n"
        "- one\n"
        "- two\n\n"
        "```python\nprint('hi')\n```\n\n"
        "> quoted line\n",
        encoding="utf-8",
    )
    out = read_document_structured(p)
    blocks = out["blocks"]
    assert blocks[0] == {"t": "h", "level": 1, "text": "Pricing"}
    assert blocks[1] == {"t": "p", "text": "Intro paragraph."}

    table = next(b for b in blocks if b["t"] == "table")
    assert table["header"] == ["Store", "Price", "Stock"]
    assert table["rows"] == [["A", "$10", "yes"], ["B", "$20", "no"]]
    assert table["align"] == ["left", "right", "center"]

    assert {"t": "ul", "items": ["one", "two"]} in blocks
    code = next(b for b in blocks if b["t"] == "code")
    assert code["lang"] == "python" and "print('hi')" in code["text"]
    quote = next(b for b in blocks if b["t"] == "q")
    assert quote["text"] == "quoted line"


def test_markdown_blocks_are_redacted(tmp_path: Path):
    p = tmp_path / "secret.md"
    p.write_text("| Key | Value |\n|---|---|\n| token | sk-1234567890abcdef |\n", encoding="utf-8")
    out = read_document_structured(p)
    table = next(b for b in out["blocks"] if b["t"] == "table")
    assert "sk-1234567890abcdef" not in table["rows"][0][1]
