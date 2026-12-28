"""Whole-file document reading (PDF, Word, Excel, PowerPoint, text).

Used as a named tool and CLI command so the assistant can answer questions
about a whole document instead of only what is visible on screen. All extracted
text is capped and scrubbed with :func:`voxclick.redact.sensitive_redact`
before it can reach a model, and the tool's output is fenced as untrusted data
by the tool pipeline.
"""

from __future__ import annotations

import csv
import json
import re
from pathlib import Path

from .redact import sensitive_redact

MAX_CHARS = 40_000
MAX_ITEMS = 40
SUPPORTED = frozenset({".pdf", ".docx", ".xlsx", ".xlsm", ".pptx", ".txt", ".md", ".csv", ".json"})
_MD_HEADING_RE = re.compile(r"^(#{1,6})\s+(.+?)\s*$")


class DocumentError(ValueError):
    """Unsupported or unreadable document."""


def _pdf(path: Path) -> tuple[str, int]:
    try:
        from pypdf import PdfReader
    except ImportError as exc:
        raise DocumentError("pypdf is not installed") from exc
    reader = PdfReader(str(path))
    parts: list[str] = []
    for page in reader.pages[:MAX_ITEMS]:
        parts.append(str(page.extract_text() or ""))
    return "\n\n".join(parts), min(len(reader.pages), MAX_ITEMS)


def _docx(path: Path) -> tuple[str, int]:
    try:
        from docx import Document
    except ImportError as exc:
        raise DocumentError("python-docx is not installed") from exc
    doc = Document(str(path))
    parts = [p.text for p in doc.paragraphs[:MAX_ITEMS * 4] if p.text.strip()]
    for table in doc.tables[:MAX_ITEMS]:
        for row in table.rows[:MAX_ITEMS]:
            parts.append(" | ".join(c.text.strip() for c in row.cells))
    return "\n".join(parts), len(doc.paragraphs)


def _xlsx(path: Path) -> tuple[str, int]:
    try:
        from openpyxl import load_workbook
    except ImportError as exc:
        raise DocumentError("openpyxl is not installed") from exc
    wb = load_workbook(str(path), read_only=True, data_only=True)
    parts: list[str] = []
    try:
        for sheet in wb.worksheets[:MAX_ITEMS]:
            parts.append(f"## {sheet.title}")
            for row in sheet.iter_rows(max_row=MAX_ITEMS, values_only=True):
                if any(v is not None for v in row):
                    parts.append(" | ".join("" if v is None else str(v) for v in row))
    finally:
        wb.close()
    return "\n".join(parts), len(wb.worksheets)


def _pptx(path: Path) -> tuple[str, int]:
    try:
        from pptx import Presentation
    except ImportError as exc:
        raise DocumentError("python-pptx is not installed") from exc
    prs = Presentation(str(path))
    parts: list[str] = []
    for i, slide in enumerate(prs.slides[:MAX_ITEMS], 1):
        lines = [shape.text.strip() for shape in slide.shapes if shape.has_text_frame and shape.text.strip()]
        parts.append(f"## Slide {i}\n" + "\n".join(lines))
    return "\n\n".join(parts), min(len(prs.slides), MAX_ITEMS)


def _plain(path: Path) -> tuple[str, int]:
    text = path.read_text(encoding="utf-8", errors="replace")
    if path.suffix.lower() == ".csv":
        rows = list(csv.reader(text.splitlines()[:MAX_ITEMS]))
        return "\n".join(" | ".join(r) for r in rows), len(rows)
    if path.suffix.lower() == ".json":
        data = json.loads(text)
        rendered = json.dumps(data, ensure_ascii=False, indent=2)
        return rendered[:MAX_CHARS], 1
    return text, len(text.splitlines())


def read(path: str | Path, *, max_chars: int = MAX_CHARS) -> dict:
    """Read a document and return redacted text plus small metadata."""
    p = Path(path).expanduser()
    if not p.is_file():
        raise DocumentError(f"no such file: {p.name}")
    ext = p.suffix.lower()
    if ext not in SUPPORTED:
        raise DocumentError(f"unsupported document type {ext or '(none)'}; supported: {', '.join(sorted(SUPPORTED))}")
    if p.stat().st_size > 25 * 1024 * 1024:
        raise DocumentError("document is larger than 25 MB")
    try:
        if ext == ".pdf":
            text, count = _pdf(p)
        elif ext == ".docx":
            text, count = _docx(p)
        elif ext in (".xlsx", ".xlsm"):
            text, count = _xlsx(p)
        elif ext == ".pptx":
            text, count = _pptx(p)
        else:
            text, count = _plain(p)
    except DocumentError:
        raise
    except Exception as exc:  # noqa: BLE001 - keep library errors out of the model's context
        raise DocumentError(f"could not read {p.name}: {type(exc).__name__}") from exc
    truncated = len(text) > max_chars
    text = sensitive_redact(text[:max_chars])
    return {
        "type": ext.lstrip("."),
        "title": p.name,
        "items": count,
        "chars": len(text),
        "truncated": truncated,
        "text": text,
    }


def _take_budget(text: str, remaining: int) -> tuple[str, int, bool]:
    if remaining <= 0:
        return "", 0, bool(text)
    if len(text) > remaining:
        return text[:remaining], 0, True
    return text, remaining - len(text), False


def _structured_xlsx(path: Path, max_chars: int) -> tuple[list[dict], bool]:
    try:
        from openpyxl import load_workbook
    except ImportError as exc:
        raise DocumentError("openpyxl is not installed") from exc
    wb = load_workbook(str(path), read_only=True, data_only=True)
    sheets: list[dict] = []
    remaining = max_chars
    truncated = False
    try:
        for sheet in wb.worksheets[:MAX_ITEMS]:
            rows: list[list[str]] = []
            for raw_row in sheet.iter_rows(max_row=MAX_ITEMS, values_only=True):
                if not any(v is not None for v in raw_row):
                    continue
                row_cells: list[str] = []
                for v in raw_row:
                    cell_raw = "" if v is None else str(v)
                    chunk, remaining, hit = _take_budget(cell_raw, remaining)
                    row_cells.append(sensitive_redact(chunk) if chunk else "")
                    if hit:
                        truncated = True
                rows.append(row_cells)
                if remaining <= 0:
                    truncated = True
                    break
            sheets.append({"name": sensitive_redact(sheet.title), "rows": rows})
            if remaining <= 0:
                break
    finally:
        wb.close()
    return sheets, truncated


def _structured_csv(path: Path, max_chars: int) -> tuple[list[dict], bool]:
    text = path.read_text(encoding="utf-8", errors="replace")
    rows: list[list[str]] = []
    remaining = max_chars
    truncated = False
    for raw_row in csv.reader(text.splitlines()[:MAX_ITEMS]):
        row_cells: list[str] = []
        for cell in raw_row:
            chunk, remaining, hit = _take_budget(cell, remaining)
            row_cells.append(sensitive_redact(chunk) if chunk else "")
            if hit:
                truncated = True
        rows.append(row_cells)
        if remaining <= 0:
            truncated = True
            break
    return [{"name": path.stem or "Sheet1", "rows": rows}], truncated


def _structured_pdf(path: Path, max_chars: int) -> tuple[list[dict], bool]:
    try:
        from pypdf import PdfReader
    except ImportError as exc:
        raise DocumentError("pypdf is not installed") from exc
    reader = PdfReader(str(path))
    pages: list[dict] = []
    remaining = max_chars
    truncated = len(reader.pages) > MAX_ITEMS
    for idx, page in enumerate(reader.pages[:MAX_ITEMS], 1):
        raw = str(page.extract_text() or "")
        chunk, remaining, hit = _take_budget(raw, remaining)
        if hit:
            truncated = True
        pages.append({"page": idx, "text": sensitive_redact(chunk)})
        if remaining <= 0:
            break
    return pages, truncated


def _structured_docx(path: Path, max_chars: int) -> tuple[list[dict], bool]:
    try:
        from docx import Document
    except ImportError as exc:
        raise DocumentError("python-docx is not installed") from exc
    doc = Document(str(path))
    sections: list[dict] = []
    current_heading = ""
    current_lines: list[str] = []

    def _flush() -> None:
        if current_heading or current_lines:
            sections.append({
                "heading": current_heading,
                "text": "\n".join(current_lines),
            })

    for para in doc.paragraphs[: MAX_ITEMS * 4]:
        txt = para.text.strip()
        if not txt:
            continue
        style_name = getattr(getattr(para, "style", None), "name", "") or ""
        if style_name.startswith("Heading"):
            _flush()
            current_heading = txt
            current_lines = []
        else:
            current_lines.append(txt)

    for table in doc.tables[:MAX_ITEMS]:
        for row in table.rows[:MAX_ITEMS]:
            line = " | ".join(c.text.strip() for c in row.cells)
            if line.strip():
                current_lines.append(line)

    _flush()
    return _redact_and_cap_sections(sections, max_chars)


def _structured_markdown(text: str, max_chars: int) -> tuple[list[dict], bool]:
    sections: list[dict] = []
    current_heading = ""
    current_lines: list[str] = []
    in_fence = False

    for line in text.splitlines():
        stripped = line.strip()
        if stripped.startswith("```"):
            in_fence = not in_fence
            current_lines.append(line)
            continue
        if not in_fence:
            m = _MD_HEADING_RE.match(line)
            if m:
                if current_heading or any(l.strip() for l in current_lines):
                    sections.append({
                        "heading": current_heading,
                        "text": "\n".join(current_lines).strip(),
                    })
                current_heading = m.group(2).strip()
                current_lines = []
                continue
        current_lines.append(line)

    if current_heading or any(l.strip() for l in current_lines):
        sections.append({
            "heading": current_heading,
            "text": "\n".join(current_lines).strip(),
        })
    return _redact_and_cap_sections(sections, max_chars)


def _structured_pptx(path: Path, max_chars: int) -> tuple[list[dict], bool]:
    try:
        from pptx import Presentation
    except ImportError as exc:
        raise DocumentError("python-pptx is not installed") from exc
    prs = Presentation(str(path))
    sections: list[dict] = []
    for idx, slide in enumerate(prs.slides[:MAX_ITEMS], 1):
        lines = [
            shape.text.strip()
            for shape in slide.shapes
            if shape.has_text_frame and shape.text.strip()
        ]
        sections.append({"heading": f"Slide {idx}", "text": "\n".join(lines)})
    return _redact_and_cap_sections(sections, max_chars)


def _redact_and_cap_sections(sections: list[dict], max_chars: int) -> tuple[list[dict], bool]:
    out: list[dict] = []
    remaining = max_chars
    truncated = False
    for sec in sections:
        heading = sensitive_redact(sec.get("heading", ""))
        chunk, remaining, hit = _take_budget(sec.get("text", ""), remaining)
        if hit:
            truncated = True
        out.append({"heading": heading, "text": sensitive_redact(chunk)})
        if remaining <= 0:
            break
    return out, truncated


def read_document_structured(path: str | Path, *, max_chars: int = MAX_CHARS) -> dict:
    """Read a document and return redacted structured data by document kind."""
    p = Path(path).expanduser()
    if not p.is_file():
        raise DocumentError(f"no such file: {p.name}")
    ext = p.suffix.lower()
    if ext not in SUPPORTED:
        raise DocumentError(
            f"unsupported document type {ext or '(none)'}; supported: {', '.join(sorted(SUPPORTED))}"
        )
    if p.stat().st_size > 25 * 1024 * 1024:
        raise DocumentError("document is larger than 25 MB")

    doc_type = ext.lstrip(".")
    try:
        if ext in (".xlsx", ".xlsm"):
            sheets, truncated = _structured_xlsx(p, max_chars)
            return {
                "kind": "spreadsheet",
                "type": doc_type,
                "title": p.name,
                "sheets": sheets,
                "truncated": truncated,
            }
        if ext == ".csv":
            sheets, truncated = _structured_csv(p, max_chars)
            return {
                "kind": "spreadsheet",
                "type": doc_type,
                "title": p.name,
                "sheets": sheets,
                "truncated": truncated,
            }
        if ext == ".pdf":
            pages, truncated = _structured_pdf(p, max_chars)
            return {
                "kind": "pdf",
                "type": doc_type,
                "title": p.name,
                "pages": pages,
                "truncated": truncated,
            }
        if ext == ".docx":
            sections, truncated = _structured_docx(p, max_chars)
        elif ext == ".pptx":
            sections, truncated = _structured_pptx(p, max_chars)
        elif ext == ".md":
            raw = p.read_text(encoding="utf-8", errors="replace")
            sections, truncated = _structured_markdown(raw, max_chars)
        elif ext == ".json":
            raw = p.read_text(encoding="utf-8", errors="replace")
            rendered = json.dumps(json.loads(raw), ensure_ascii=False, indent=2)
            sections, truncated = _redact_and_cap_sections(
                [{"heading": p.name, "text": rendered}],
                max_chars,
            )
        else:
            raw = p.read_text(encoding="utf-8", errors="replace")
            sections, truncated = _redact_and_cap_sections(
                [{"heading": "", "text": raw}] if raw else [],
                max_chars,
            )
        return {
            "kind": "document",
            "type": doc_type,
            "title": p.name,
            "sections": sections,
            "truncated": truncated,
        }
    except DocumentError:
        raise
    except Exception as exc:  # noqa: BLE001 - keep library errors out of the model's context
        raise DocumentError(f"could not read {p.name}: {type(exc).__name__}") from exc
