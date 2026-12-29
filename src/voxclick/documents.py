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
SUPPORTED = frozenset({".pdf", ".docx", ".xlsx", ".xlsm", ".pptx", ".txt", ".md", ".csv", ".tsv", ".json"})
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
    if path.suffix.lower() in (".csv", ".tsv"):
        rows = list(csv.reader(text.splitlines()[:MAX_ITEMS], delimiter="\t" if path.suffix.lower() == ".tsv" else ","))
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


_RICH_XLSX_MAX_BYTES = 8 * 1024 * 1024
_MAX_COLS = 60


def _argb_hex(color: Any) -> str | None:
    """Convert an openpyxl ARGB/RGB color to `#RRGGBB`, or None when automatic."""
    if color is None:
        return None
    rgb = getattr(color, "rgb", None)
    if not isinstance(rgb, str) or len(rgb) < 6:
        return None
    value = rgb[-6:].upper()
    if value in ("000000",) and getattr(color, "type", "rgb") != "rgb":
        return None
    if value in ("FFFFFF", "000000") and getattr(color, "type", "rgb") != "rgb":
        return None
    return "#" + value


def _excel_cell_style(cell) -> dict:
    """Compact style descriptor for a cell (only keys that differ from default)."""
    style: dict = {}
    try:
        font = cell.font
        if font is not None:
            if font.bold:
                style["b"] = True
            if font.italic:
                style["i"] = True
            underline = getattr(font, "underline", None)
            if underline and underline != "none":
                style["u"] = True
            fg = _argb_hex(font.color)
            if fg:
                style["fg"] = fg
    except Exception:
        pass
    try:
        fill = cell.fill
        if fill is not None and getattr(fill, "patternType", None) == "solid":
            bg = _argb_hex(fill.fgColor)
            if bg:
                style["bg"] = bg
    except Exception:
        pass
    try:
        nf = getattr(cell, "number_format", None)
        if nf and nf != "General":
            style["nf"] = str(nf)[:40]
    except Exception:
        pass
    try:
        al = cell.alignment
        if al is not None:
            if al.horizontal in ("left", "center", "right"):
                style["al"] = al.horizontal
            if al.vertical in ("top", "center", "bottom"):
                style["va"] = al.vertical
            if al.wrap_text:
                style["wrap"] = True
    except Exception:
        pass
    return style


def _format_excel_value(value: Any, number_format: str) -> str:
    """Render common Excel number formats to display text."""
    if value is None:
        return ""
    if not isinstance(value, (int, float)) or isinstance(value, bool):
        return str(value)
    fmt = (number_format or "General").split(";")[0]
    try:
        if "%" in fmt:
            decimals = 2 if "0.00" in fmt else 0
            return f"{value * 100:.{decimals}f}%"
        if "$" in fmt or "€" in fmt or "£" in fmt:
            symbol = next(s for s in ("$", "€", "£") if s in fmt)
            decimals = 2 if "0.00" in fmt else 0
            if "#,##0" in fmt:
                return f"{symbol}{value:,.{decimals}f}"
            return f"{symbol}{value:.{decimals}f}"
        if "#,##0" in fmt:
            decimals = 2 if "0.00" in fmt else 0
            return f"{value:,.{decimals}f}"
        if fmt in ("0.00", "0.0", "0"):
            decimals = 2 if fmt == "0.00" else (1 if fmt == "0.0" else 0)
            return f"{value:.{decimals}f}"
    except (ValueError, OverflowError):
        pass
    if isinstance(value, float) and value.is_integer():
        return str(int(value))
    return str(value)


def _freeze_counts(freeze: Any) -> tuple[int, int]:
    """Convert openpyxl's freeze_panes cell reference to (frozen_rows, frozen_cols)."""
    if not isinstance(freeze, str) or not freeze:
        return 0, 0
    try:
        from openpyxl.utils.cell import coordinate_from_string, column_index_from_string

        col, row = coordinate_from_string(freeze)
        return max(0, int(row) - 1), max(0, column_index_from_string(col) - 1)
    except Exception:
        return 0, 0


def _structured_xlsx(path: Path, max_chars: int) -> tuple[list[dict], bool]:
    try:
        from openpyxl import load_workbook
    except ImportError as exc:
        raise DocumentError("openpyxl is not installed") from exc

    rich = path.stat().st_size <= _RICH_XLSX_MAX_BYTES
    wb = load_workbook(str(path), read_only=not rich, data_only=True)
    sheets: list[dict] = []
    remaining = max_chars
    truncated = False
    try:
        if len(wb.worksheets) > MAX_ITEMS:
            truncated = True
        for sheet in wb.worksheets[:MAX_ITEMS]:
            if (sheet.max_row or 0) > MAX_ITEMS:
                truncated = True
            rows: list[list[str]] = []
            cells: list[list[dict]] = []
            try:
                max_col = min(int(sheet.max_column or 0), _MAX_COLS)
            except Exception:
                max_col = 0

            if rich:
                for r_idx, row in enumerate(
                    sheet.iter_rows(min_row=1, max_row=min(MAX_ITEMS, sheet.max_row or 0), max_col=max_col)
                ):
                    if not any(c.value is not None for c in row):
                        continue
                    row_cells: list[str] = []
                    rich_cells: list[dict] = []
                    for cell in row:
                        raw = cell.value
                        fmt = getattr(cell, "number_format", "General") or "General"
                        text = _format_excel_value(raw, fmt)
                        chunk, remaining, hit = _take_budget(text, remaining)
                        if hit:
                            truncated = True
                        safe = sensitive_redact(chunk) if chunk else ""
                        row_cells.append(safe)
                        entry: dict = {"v": safe}
                        style = _excel_cell_style(cell)
                        if style:
                            entry["s"] = style
                        rich_cells.append(entry)
                    rows.append(row_cells)
                    cells.append(rich_cells)
                    if remaining <= 0:
                        truncated = True
                        break
            else:
                for raw_row in sheet.iter_rows(max_row=MAX_ITEMS, values_only=True):
                    if not any(v is not None for v in raw_row):
                        continue
                    row_cells = []
                    rich_cells = []
                    for v in raw_row[:max_col or len(raw_row)]:
                        cell_raw = "" if v is None else str(v)
                        chunk, remaining, hit = _take_budget(cell_raw, remaining)
                        if hit:
                            truncated = True
                        safe = sensitive_redact(chunk) if chunk else ""
                        row_cells.append(safe)
                        rich_cells.append({"v": safe})
                    rows.append(row_cells)
                    cells.append(rich_cells)
                    if remaining <= 0:
                        truncated = True
                        break

            sheet_data: dict = {
                "name": sensitive_redact(sheet.title),
                "rows": rows,
                "cells": cells,
            }
            if rich:
                try:
                    widths = []
                    for col_idx in range(1, max_col + 1):
                        letter = None
                        from openpyxl.utils import get_column_letter

                        letter = get_column_letter(col_idx)
                        dim = sheet.column_dimensions.get(letter)
                        widths.append(round(float(dim.width), 1) if dim is not None and dim.width else None)
                    if any(w is not None for w in widths):
                        sheet_data["column_widths"] = widths
                except Exception:
                    pass
                try:
                    heights = []
                    for row_idx in range(1, min(MAX_ITEMS, sheet.max_row or 0) + 1):
                        dim = sheet.row_dimensions.get(row_idx)
                        heights.append(round(float(dim.height), 1) if dim is not None and dim.height else None)
                    if any(h is not None for h in heights):
                        sheet_data["row_heights"] = heights
                except Exception:
                    pass
                frozen_rows, frozen_cols = _freeze_counts(sheet.freeze_panes)
                if frozen_rows or frozen_cols:
                    sheet_data["frozen"] = {"rows": frozen_rows, "cols": frozen_cols}
                try:
                    merges = [str(rng) for rng in sheet.merged_cells.ranges]
                    if merges:
                        sheet_data["merges"] = merges[:200]
                except Exception:
                    pass
            sheets.append(sheet_data)
            if remaining <= 0:
                break
    finally:
        wb.close()
    return sheets, truncated


def _structured_csv(path: Path, max_chars: int) -> tuple[list[dict], bool]:
    text = path.read_text(encoding="utf-8", errors="replace")
    lines = text.splitlines()
    rows: list[list[str]] = []
    remaining = max_chars
    truncated = len(lines) > MAX_ITEMS
    delimiter = ","
    try:
        delimiter = csv.Sniffer().sniff("\n".join(lines[:20]), delimiters=",\t;|").delimiter
    except Exception:
        pass
    for raw_row in csv.reader(lines[:MAX_ITEMS], delimiter=delimiter):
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
    col_count = max((len(r) for r in rows), default=0)
    widths = []
    for c in range(col_count):
        longest = max((len(r[c]) for r in rows if c < len(r)), default=0)
        widths.append(float(min(40, max(8, longest + 2))))
    return [{
        "name": path.stem or "Sheet1",
        "rows": rows,
        "cells": [[{"v": cell} for cell in row] for row in rows],
        "column_widths": widths,
        "frozen": {"rows": 1, "cols": 0} if rows else {"rows": 0, "cols": 0},
        "delimiter": delimiter,
    }], truncated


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


def _split_md_row(line: str) -> list[str]:
    body = line.strip()
    if body.startswith("|"):
        body = body[1:]
    if body.endswith("|"):
        body = body[:-1]
    return [cell.strip() for cell in re.split(r"(?<!\\)\|", body)]


def _is_md_separator(line: str) -> bool:
    cells = _split_md_row(line)
    return bool(cells) and all(re.fullmatch(r":?-{2,}:?", cell.replace(" ", "")) for cell in cells if cell)


def _parse_markdown_blocks(text: str, max_chars: int) -> tuple[list[dict], bool]:
    """Parse GFM markdown into renderable blocks: headings, paragraphs, lists,
    quotes, fenced code and pipe tables."""
    blocks: list[dict] = []
    lines = text.splitlines()
    remaining = max_chars
    truncated = False
    i = 0

    def take(value: str) -> str:
        nonlocal remaining, truncated
        chunk, remaining, hit = _take_budget(value, remaining)
        if hit:
            truncated = True
        return sensitive_redact(chunk) if chunk else ""

    while i < len(lines):
        line = lines[i]
        stripped = line.strip()
        if not stripped:
            i += 1
            continue
        if remaining <= 0:
            truncated = True
            break
        if stripped.startswith("```"):
            lang = stripped[3:].strip()
            i += 1
            code_lines: list[str] = []
            while i < len(lines) and not lines[i].strip().startswith("```"):
                code_lines.append(lines[i])
                i += 1
            i += 1
            blocks.append({"t": "code", "lang": lang, "text": take("\n".join(code_lines))})
            continue
        heading = _MD_HEADING_RE.match(line)
        if heading:
            blocks.append({"t": "h", "level": len(heading.group(1)), "text": take(heading.group(2).strip())})
            i += 1
            continue
        # Pipe table: header line followed by a separator line.
        if "|" in line and i + 1 < len(lines) and _is_md_separator(lines[i + 1]):
            header = [take(c) for c in _split_md_row(line)]
            sep_cells = _split_md_row(lines[i + 1])
            align = []
            for cell in sep_cells:
                cell = cell.replace(" ", "")
                align.append("center" if cell.startswith(":") and cell.endswith(":") else ("right" if cell.endswith(":") else "left"))
            i += 2
            rows: list[list[str]] = []
            while i < len(lines) and lines[i].strip() and "|" in lines[i]:
                rows.append([take(c) for c in _split_md_row(lines[i])])
                i += 1
            ncols = max([len(header), *(len(r) for r in rows)]) if rows else len(header)
            header += [""] * (ncols - len(header))
            rows = [r + [""] * (ncols - len(r)) for r in rows]
            blocks.append({"t": "table", "header": header, "rows": rows, "align": align[:ncols]})
            continue
        if stripped.startswith(">"):
            quote_lines: list[str] = []
            while i < len(lines) and lines[i].strip().startswith(">"):
                quote_lines.append(lines[i].strip()[1:].lstrip())
                i += 1
            blocks.append({"t": "q", "text": take("\n".join(quote_lines))})
            continue
        if re.match(r"^\s*([-*+]|\d+[.)])\s+", line):
            ordered = bool(re.match(r"^\s*\d+[.)]\s+", line))
            items: list[str] = []
            while i < len(lines) and re.match(r"^\s*([-*+]|\d+[.)])\s+", lines[i]):
                items.append(take(re.sub(r"^\s*([-*+]|\d+[.)])\s+", "", lines[i]).strip()))
                i += 1
            blocks.append({"t": "ol" if ordered else "ul", "items": items})
            continue
        # Paragraph: consume until blank line or the start of another block.
        para: list[str] = []
        while i < len(lines):
            cur = lines[i]
            if not cur.strip():
                break
            if para and (
                cur.strip().startswith("```")
                or _MD_HEADING_RE.match(cur)
                or cur.strip().startswith(">")
                or re.match(r"^\s*([-*+]|\d+[.)])\s+", cur)
                or ("|" in cur and i + 1 < len(lines) and _is_md_separator(lines[i + 1]))
            ):
                break
            para.append(cur)
            i += 1
        blocks.append({"t": "p", "text": take("\n".join(para).strip())})

    return blocks, truncated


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
        if ext in (".csv", ".tsv"):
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
        blocks = None
        if ext == ".docx":
            sections, truncated = _structured_docx(p, max_chars)
        elif ext == ".pptx":
            sections, truncated = _structured_pptx(p, max_chars)
        elif ext == ".md":
            raw = p.read_text(encoding="utf-8", errors="replace")
            sections, truncated = _structured_markdown(raw, max_chars)
            blocks, blocks_truncated = _parse_markdown_blocks(raw, max_chars)
            truncated = truncated or blocks_truncated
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
        result = {
            "kind": "document",
            "type": doc_type,
            "title": p.name,
            "sections": sections,
            "truncated": truncated,
        }
        if blocks is not None:
            result["blocks"] = blocks
        return result
    except DocumentError:
        raise
    except Exception as exc:  # noqa: BLE001 - keep library errors out of the model's context
        raise DocumentError(f"could not read {p.name}: {type(exc).__name__}") from exc
