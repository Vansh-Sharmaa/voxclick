from __future__ import annotations

import asyncio
import importlib.util
import zipfile
from pathlib import Path

import pytest

from voxclick.agent.events import EventEmitter
from voxclick.autonomous_job import run_autonomous_job
from voxclick.config import Config
from voxclick.tools import ToolBelt, ToolSettings, ToolUnavailable
from voxclick.tools.artifacts import ArtifactTools
from voxclick.tools.pipeline import build_pipeline


def _run(coro):
    return asyncio.run(coro)


def test_artifacts_confinement(tmp_path):
    tools = ArtifactTools(tmp_path)
    with pytest.raises(PermissionError):
        tools.create_markdown(path="../evil.md", title="x", content="nope")


def test_create_csv_markdown_html_zip(tmp_path):
    tools = ArtifactTools(tmp_path)
    csv_res = tools.create_csv(
        path="table.csv",
        columns=["Company", "Role"],
        rows=[{"Company": "Acme", "Role": "AI Intern"}, ["Beta", "Engineer"]],
    )
    assert csv_res["path"] == "output/table.csv"
    assert "Company,Role" in (tmp_path / "output" / "table.csv").read_text(encoding="utf-8")

    md = tools.create_markdown(
        path="report.md",
        title="Summary",
        blocks=[
            {"type": "heading", "level": 2, "text": "Findings"},
            {"type": "bullets", "items": ["one", "two"]},
            {"type": "table", "columns": ["A", "B"], "rows": [["1", "2"]]},
        ],
    )
    assert md["kind"] == "md"
    md_text = (tmp_path / "output" / "report.md").read_text(encoding="utf-8")
    assert "# Summary" in md_text and "## Findings" in md_text and "- one" in md_text

    html = tools.create_html(
        path="page.html",
        title="Report",
        sections=[{"title": "Intro", "paragraphs": ["Hello <world>"]}],
    )
    assert html["kind"] == "html"
    html_text = (tmp_path / "output" / "page.html").read_text(encoding="utf-8")
    assert "<title>Report</title>" in html_text
    assert "Hello &lt;world&gt;" in html_text

    zipped = tools.create_zip(path="bundle.zip", files=["output/report.md", "output/page.html"])
    assert zipped["kind"] == "zip"
    with zipfile.ZipFile(tmp_path / "output" / "bundle.zip") as archive:
        assert set(archive.namelist()) == {"output/report.md", "output/page.html"}


def test_create_xlsx_with_formula_and_chart(tmp_path):
    import openpyxl

    tools = ArtifactTools(tmp_path)
    res = tools.create_xlsx(
        path="sales.xlsx",
        title="Sales",
        sheets=[
            {
                "name": "Sales",
                "rows": [
                    {"Item": "A", "Qty": 2, "Price": 3},
                    {"Item": "B", "Qty": 4, "Price": 5},
                ],
                "formulas": [{"cell": "D2", "formula": "=B2*C2"}],
                "chart": {"type": "bar", "title": "Qty by item", "series": ["Qty"], "categories": "Item"},
            },
            {"name": "Notes", "columns": ["Key", "Value"], "rows": [["note", "ok"]]},
        ],
    )
    assert res["path"] == "output/sales.xlsx"
    wb = openpyxl.load_workbook(tmp_path / "output" / "sales.xlsx", data_only=False)
    assert wb.sheetnames == ["Sales", "Notes"]
    ws = wb["Sales"]
    assert ws["A2"].value == "A"
    assert ws["D2"].value == "=B2*C2"
    assert wb["Notes"]["A2"].value == "note"


def test_create_docx_and_pdf(tmp_path):
    tools = ArtifactTools(tmp_path)
    docx_res = tools.create_docx(
        path="memo.docx",
        title="Memo",
        blocks=[
            {"type": "heading", "level": 1, "text": "Overview"},
            {"type": "paragraph", "text": "Body text"},
            {"type": "bullets", "items": ["first", "second"]},
            {"type": "table", "columns": ["Name", "Score"], "rows": [["Ana", "9"]]},
        ],
    )
    assert docx_res["path"] == "output/memo.docx"
    from docx import Document

    document = Document(str(tmp_path / "output" / "memo.docx"))
    text = "\n".join(p.text for p in document.paragraphs)
    assert "Memo" in text and "Body text" in text and "first" in text
    assert document.tables[0].cell(1, 1).text == "9"

    pdf_res = tools.create_pdf(
        path="memo.pdf",
        title="Memo",
        blocks=[
            {"type": "heading", "level": 1, "text": "Overview"},
            {"type": "paragraph", "text": "Body text"},
            {"type": "table", "columns": ["Name", "Score"], "rows": [["Ana", "9"]]},
        ],
    )
    assert pdf_res["path"] == "output/memo.pdf"
    data = (tmp_path / "output" / "memo.pdf").read_bytes()
    assert data.startswith(b"%PDF")
    assert len(data) > 1000


def test_create_chart_png(tmp_path):
    tools = ArtifactTools(tmp_path)
    res = tools.create_chart(
        path="chart.png", title="Sales", chart_type="bar", labels=["A", "B"], values=[2, 4]
    )
    assert res["path"] == "output/chart.png"
    data = (tmp_path / "output" / "chart.png").read_bytes()
    assert data.startswith(b"\x89PNG")


def test_create_pptx_or_clear_install_hint(tmp_path):
    tools = ArtifactTools(tmp_path)
    if importlib.util.find_spec("pptx") is None:
        with pytest.raises(ToolUnavailable) as exc:
            tools.create_pptx(path="deck.pptx", title="Deck", slides=[{"title": "One", "bullets": ["a"]}])
        assert "pip install python-pptx" in str(exc.value)
    else:
        res = tools.create_pptx(
            path="deck.pptx",
            title="Deck",
            slides=[{"title": "One", "bullets": ["a", "b"]}, {"title": "Two", "table": {"columns": ["X"], "rows": [["1"]]}}],
        )
        assert res["path"] == "output/deck.pptx"
        with zipfile.ZipFile(tmp_path / "output" / "deck.pptx") as archive:
            assert "ppt/slides/slide1.xml" in archive.namelist()


class _ArtifactProvider:
    def __init__(self) -> None:
        self.turn = 0

    async def complete(self, _system: str, prompt: str):
        self.turn += 1

        class _Reply:
            def __init__(self, text: str) -> None:
                self.text = text

        if self.turn == 1:
            return _Reply(
                'tool create_xlsx {"path": "sales.xlsx", "title": "Sales", '
                '"rows": [{"Item": "A", "Qty": 2}, {"Item": "B", "Qty": 4}]}'
            )
        assert "sales.xlsx" in prompt
        return _Reply(
            "<ANSWER>\nCreated the sales workbook.\n</ANSWER>\n"
            '<ARTIFACTS>\n["output/sales.xlsx"]\n</ARTIFACTS>\n'
        )


def test_agent_job_emits_artifact_event(tmp_path):
    cfg = Config(data_dir=str(tmp_path / "data"), runs_dir=str(tmp_path / "runs"))
    emitter = EventEmitter()
    res = _run(
        run_autonomous_job(
            "Create a sales workbook",
            cfg=cfg,
            provider=_ArtifactProvider(),
            belt=ToolBelt(ToolSettings()),
            emitter=emitter,
        )
    )
    assert res["status"] == "completed"
    assert res["artifacts"][0].endswith("sales.xlsx")
    assert Path(res["artifacts"][0]).is_file()
    artifacts = emitter.of_type("artifact")
    assert artifacts and artifacts[0]["path"].endswith("sales.xlsx")
    assert artifacts[0]["kind"] == "xlsx"


def test_pipeline_artifact_tool_returns_paths(tmp_path):
    pipe = build_pipeline(root=tmp_path, profile="power")
    res = _run(pipe.execute("create_csv", {"path": "out.csv", "rows": [{"a": 1, "b": 2}]}, approved=True))
    assert res.ok
    assert res.data["path"] == "output/out.csv"
    assert (tmp_path / "output" / "out.csv").is_file()


def test_create_zip_refuses_symlink_escape(tmp_path):
    ws = tmp_path / "ws"
    (ws / "dir").mkdir(parents=True)
    outside = tmp_path / "secret.txt"
    outside.write_text("secret", encoding="utf-8")
    link = ws / "dir" / "leak.txt"
    try:
        link.symlink_to(outside)
    except (OSError, NotImplementedError):
        pytest.skip("symlinks not available on this platform")
    tools = ArtifactTools(ws)
    with pytest.raises(PermissionError):
        tools.create_zip(source_dir="dir")
