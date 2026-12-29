"""Artifact generators: turn structured data into deliverable files.

All writers create files inside the job workspace (relative paths go to
``output/`` unless they start with ``output/`` or ``tmp/``) and return the
artifact paths so both the UI and the agent loop can surface them. Optional
libraries are imported lazily with an actionable ``pip install`` message.
"""

from __future__ import annotations

import csv
import html as html_lib
import importlib
import re
import zipfile
from pathlib import Path
from typing import Any

from . import ToolUnavailable
from .registry import ToolContext, ToolSpec


def _require(module_name: str, package: str, pip_hint: str) -> Any:
    try:
        return importlib.import_module(module_name)
    except ImportError as exc:
        raise ToolUnavailable(
            f"{package} is not installed. Install it with: pip install {pip_hint}"
        ) from exc


def _safe_stem(value: Any, default: str) -> str:
    text = re.sub(r"[^A-Za-z0-9 _.-]+", "", str(value or "")).strip().strip(".")
    text = re.sub(r"\s+", "_", text)
    return text[:60] or default


def _normalize_table(rows: Any, columns: Any = None) -> tuple[list[str], list[list[Any]]]:
    if rows is None:
        rows = []
    if not isinstance(rows, list):
        raise ToolUnavailable("`rows` must be a list of objects or lists.")
    cols: list[str] = []
    data: list[list[Any]] = []
    if columns is not None:
        if not isinstance(columns, list):
            raise ToolUnavailable("`columns` must be a list of column names.")
        cols = [str(c) for c in columns]
        for row in rows:
            if isinstance(row, dict):
                data.append([row.get(c) for c in cols] + [row.get(c) for c in cols if c not in cols])
            elif isinstance(row, (list, tuple)):
                data.append(list(row))
            else:
                data.append([row])
        return cols, data
    if rows and all(isinstance(r, dict) for r in rows):
        for row in rows:
            for key in row.keys():
                name = str(key)
                if name not in cols:
                    cols.append(name)
        data = [[row.get(c) for c in cols] for row in rows]
        return cols, data
    if rows and all(isinstance(r, (list, tuple)) for r in rows):
        data = [list(r) for r in rows]
        width = max((len(r) for r in data), default=0)
        cols = [f"Column {i + 1}" for i in range(width)] if width else []
        return [], data
    data = [[r] for r in rows]
    return [], data


def _table_list(rows: Any, columns: Any = None) -> list[list[Any]]:
    cols, data = _normalize_table(rows, columns)
    return ([cols] if cols else []) + data


def _blocks(raw: Any) -> list[dict[str, Any]]:
    if raw is None:
        return []
    if isinstance(raw, str):
        return [{"type": "paragraph", "text": raw}]
    if isinstance(raw, dict):
        raw = [raw]
    if not isinstance(raw, list):
        raise ToolUnavailable("Document content must be a list of blocks or a string.")
    out: list[dict[str, Any]] = []
    for item in raw:
        if isinstance(item, str):
            out.append({"type": "paragraph", "text": item})
            continue
        if not isinstance(item, dict):
            continue
        kind = str(item.get("type") or "").strip().lower()
        if kind:
            out.append(item)
            continue
        heading = item.get("heading") if item.get("heading") is not None else item.get("title")
        if heading:
            out.append({"type": "heading", "level": item.get("level", 1), "text": str(heading)})
        for key in ("paragraphs", "paragraph"):
            value = item.get(key)
            if isinstance(value, str):
                out.append({"type": "paragraph", "text": value})
            elif isinstance(value, list):
                for entry in value:
                    if isinstance(entry, dict):
                        out.extend(_blocks([entry]))
                    else:
                        out.append({"type": "paragraph", "text": str(entry)})
        if isinstance(item.get("text"), str):
            out.append({"type": "paragraph", "text": item["text"]})
        for key, kind_name in (("bullets", "bullets"), ("items", "bullets")):
            if isinstance(item.get(key), list):
                out.append({"type": kind_name, "items": [str(x) for x in item[key]]})
        if isinstance(item.get("table"), dict):
            out.append({"type": "table", **item["table"]})
        elif isinstance(item.get("rows"), list):
            out.append({"type": "table", "columns": item.get("columns"), "rows": item["rows"]})
        if isinstance(item.get("image"), str):
            out.append({"type": "image", "path": item["image"]})
        if isinstance(item.get("content"), str):
            out.append({"type": "paragraph", "text": item["content"]})
        elif isinstance(item.get("content"), list):
            out.extend(_blocks(item["content"]))
    return out


def _blocks_from_spec(spec: dict[str, Any]) -> list[dict[str, Any]]:
    for key in ("blocks", "sections"):
        if isinstance(spec.get(key), list):
            result = _blocks(spec[key])
            if isinstance(spec.get("content"), str):
                result.insert(0, {"type": "paragraph", "text": spec["content"]})
            return result
    if isinstance(spec.get("content"), (str, list)):
        return _blocks(spec["content"])
    return []


def _slug_list(value: Any) -> list[str]:
    if value is None:
        return []
    if isinstance(value, str):
        return [value]
    if isinstance(value, list):
        return [str(v) for v in value]
    raise ToolUnavailable("Expected a list of strings.")


class ArtifactTools:
    def __init__(self, root: Any, *, output_dir: Any = None) -> None:
        self.root = Path(root).expanduser().resolve()
        self.root.mkdir(parents=True, exist_ok=True)
        self.output_dir = Path(output_dir).expanduser().resolve() if output_dir else self.root / "output"
        self.output_dir.mkdir(parents=True, exist_ok=True)

    def _resolve(self, path: Any, default_name: str, ext: str) -> Path:
        raw = str(path or "").strip() or f"{default_name}{ext}"
        candidate = Path(raw).expanduser()
        if candidate.is_absolute():
            target = candidate.resolve()
        else:
            normalized = raw.replace("\\", "/")
            rel_path = Path(normalized)
            if ".." in rel_path.parts:
                raise PermissionError("Refused: artifact path escapes the workspace output folder.")
            if normalized.startswith(("output/", "tmp/")) or normalized in ("output", "tmp"):
                target = (self.root / normalized).resolve()
            else:
                target = (self.output_dir / normalized).resolve()
        if not target.is_relative_to(self.root):
            raise PermissionError("Refused: artifact path is outside the workspace.")
        if target.exists() and target.is_dir():
            raise ToolUnavailable(f"Artifact path is a directory: {raw}")
        if not target.suffix:
            target = target.with_suffix(ext)
        target.parent.mkdir(parents=True, exist_ok=True)
        return target

    def _source(self, raw: Any) -> Path:
        value = str(raw or "").strip()
        if not value:
            raise ToolUnavailable("Image path is required.")
        candidate = Path(value).expanduser()
        target = (candidate if candidate.is_absolute() else self.root / candidate).resolve()
        if not target.is_relative_to(self.root):
            raise PermissionError("Refused: source path is outside the workspace.")
        if not target.is_file():
            raise ToolUnavailable(f"Source file not found: {value}")
        return target

    def _result(self, target: Path, kind: str, message: str) -> dict[str, Any]:
        rel = target.resolve().relative_to(self.root).as_posix()
        try:
            size = target.stat().st_size
        except OSError:
            size = 0
        if size <= 0:
            raise ToolUnavailable("The generated artifact is empty.")
        return {
            "ok": True,
            "path": rel,
            "artifacts": [rel],
            "kind": kind,
            "bytes": size,
            "message": message,
        }

    @staticmethod
    def _cell_value(value: Any) -> Any:
        if isinstance(value, dict):
            if "formula" in value and str(value["formula"]).strip():
                formula = str(value["formula"]).strip()
                return formula if formula.startswith("=") else "=" + formula
            return value.get("value")
        return value

    # ---------------------------------------------------------------- xlsx
    @staticmethod
    def _sheet_title(name: str, fallback: str) -> str:
        clean = re.sub(r"[\[\]:*?/\\]", " ", name).strip() or fallback
        return clean[:31]

    def _add_xlsx_chart(self, ws: Any, cols: list[str], data: list[list[Any]], spec: dict[str, Any]) -> None:
        from openpyxl.chart import AreaChart, BarChart, LineChart, PieChart, Reference
        from openpyxl.chart.label import DataLabelList

        chart_map = {
            "bar": BarChart,
            "column": BarChart,
            "line": LineChart,
            "pie": PieChart,
            "area": AreaChart,
        }
        ctype = str(spec.get("type") or "bar").lower()
        chart_cls = chart_map.get(ctype)
        if chart_cls is None:
            raise ToolUnavailable(f"Unsupported xlsx chart type: {ctype}")
        chart = chart_cls()
        chart.title = str(spec.get("title") or "Chart")
        if hasattr(chart, "x_axis") and chart.x_axis is not None:
            chart.x_axis.title = str(spec.get("x_axis") or spec.get("x_label") or "")
        if hasattr(chart, "y_axis") and chart.y_axis is not None:
            chart.y_axis.title = str(spec.get("y_axis") or spec.get("y_label") or "")
        if ctype == "bar":
            chart.type = "col" if str(spec.get("orientation") or "").lower() != "bar" else "bar"
        if not data:
            return
        header_row = 1 if cols else 0
        data_rows = len(data)
        max_cols = max((len(r) for r in [cols] + data), default=0)
        series_names = spec.get("series") or spec.get("data_columns")
        series_cols: list[int] = []
        if isinstance(series_names, list) and series_names:
            for name in series_names:
                if isinstance(name, str) and name in cols:
                    series_cols.append(cols.index(name) + 2)
                elif isinstance(name, int) and 1 <= name <= max_cols:
                    series_cols.append(name + (1 if cols else 0))
        if not series_cols:
            for ci in range(2 if cols else 1, max_cols + 1):
                sample = next((r[ci - 1] for r in data if len(r) >= ci and r[ci - 1] is not None), None)
                if isinstance(sample, (int, float)) and not isinstance(sample, bool):
                    series_cols.append(ci)
        if not series_cols:
            series_cols = [2 if max_cols >= 2 else 1]
        for ci in series_cols:
            if ci > max_cols:
                continue
            values = Reference(ws, min_col=ci, min_row=1 if cols else 1, max_row=header_row + data_rows)
            chart.add_data(values, titles_from_data=bool(cols))
        cat_name = spec.get("category_column") or spec.get("categories")
        cat_col = None
        if isinstance(cat_name, str) and cat_name in cols:
            cat_col = cols.index(cat_name) + 1
        elif isinstance(cat_name, int) and 1 <= cat_name <= max_cols:
            cat_col = cat_name + (1 if cols else 0)
        if cat_col is None and cols:
            cat_col = 1
        if cat_col and cat_col <= max_cols:
            cats = Reference(ws, min_col=cat_col, min_row=header_row + 1, max_row=header_row + data_rows)
            chart.set_categories(cats)
        if ctype == "pie":
            chart.dataLabels = DataLabelList()
            chart.dataLabels.showPercent = True
        ws.add_chart(chart, str(spec.get("anchor") or "H2"))

    def create_xlsx(
        self,
        *,
        path: Any = "",
        title: Any = "",
        sheets: Any = None,
        rows: Any = None,
        columns: Any = None,
    ) -> dict[str, Any]:
        openpyxl = _require("openpyxl", "openpyxl", "openpyxl")
        from openpyxl.styles import Alignment, Font, PatternFill
        from openpyxl.utils import get_column_letter

        if sheets is None:
            sheets = [{"name": "Data", "rows": rows or [], "columns": columns}]
        if not isinstance(sheets, list) or not sheets:
            raise ToolUnavailable("`sheets` must be a non-empty list.")
        wb = openpyxl.Workbook()
        default_ws = wb.active
        for index, raw_sheet in enumerate(sheets):
            if not isinstance(raw_sheet, dict):
                raise ToolUnavailable("Each sheet must be an object with name/rows/columns.")
            name = self._sheet_title(str(raw_sheet.get("name") or f"Sheet{index + 1}"), f"Sheet{index + 1}")
            if index == 0:
                ws = default_ws
                ws.title = name
            else:
                ws = wb.create_sheet(title=name)
            cols, data = _normalize_table(raw_sheet.get("rows", []), raw_sheet.get("columns"))
            if cols:
                ws.append(cols)
                for cell in ws[1]:
                    cell.font = Font(bold=True, color="FFFFFF")
                    cell.fill = PatternFill("solid", fgColor="1E3A8A")
                    cell.alignment = Alignment(horizontal="left", vertical="center")
            for row in data:
                ws.append([self._cell_value(v) for v in row])
            for formula in raw_sheet.get("formulas") or []:
                if not isinstance(formula, dict):
                    continue
                cell_ref = formula.get("cell")
                if not cell_ref:
                    continue
                value = formula.get("formula", formula.get("value"))
                if value is None:
                    continue
                if isinstance(value, str) and not value.startswith("="):
                    value = "=" + value
                ws[str(cell_ref)] = value
            all_rows = ([cols] if cols else []) + data
            width_spec = raw_sheet.get("widths") or raw_sheet.get("column_widths") or {}
            max_cols = max((len(r) for r in all_rows), default=0)
            if max_cols:
                for ci in range(1, max_cols + 1):
                    header = cols[ci - 1] if cols and ci - 1 < len(cols) else None
                    width = None
                    if isinstance(width_spec, dict) and header in width_spec:
                        width = width_spec[header]
                    elif isinstance(width_spec, list) and ci - 1 < len(width_spec):
                        width = width_spec[ci - 1]
                    if width is None:
                        lengths = [len(str(r[ci - 1])) for r in all_rows if ci - 1 < len(r) and r[ci - 1] is not None]
                        width = min(48.0, max(12.0, float(max(lengths, default=10)) + 2.0))
                    ws.column_dimensions[get_column_letter(ci)].width = float(width)
                ws.freeze_panes = "A2" if cols else "A1"
            chart_spec = raw_sheet.get("chart")
            if isinstance(chart_spec, dict):
                self._add_xlsx_chart(ws, cols, data, chart_spec)
        target = self._resolve(path, _safe_stem(title, "workbook"), ".xlsx")
        wb.save(str(target))
        return self._result(target, "xlsx", f"Created Excel workbook {self._result_path(target)} with {len(sheets)} sheet(s).")

    def _result_path(self, target: Path) -> str:
        return target.resolve().relative_to(self.root).as_posix()

    # ----------------------------------------------------------------- csv
    def create_csv(
        self, *, path: Any = "", rows: Any = None, columns: Any = None, delimiter: Any = ","
    ) -> dict[str, Any]:
        cols, data = _normalize_table(rows, columns)
        target = self._resolve(path, "table", ".csv")
        sep = str(delimiter or ",")[0]
        with target.open("w", encoding="utf-8", newline="") as handle:
            writer = csv.writer(handle, delimiter=sep)
            if cols:
                writer.writerow(cols)
            writer.writerows(data)
        return self._result(target, "csv", f"Created CSV {self._result_path(target)} with {len(data)} row(s).")

    # ---------------------------------------------------------------- docx
    def create_docx(
        self, *, path: Any = "", title: Any = "", content: Any = None, blocks: Any = None, sections: Any = None
    ) -> dict[str, Any]:
        docx = _require("docx", "python-docx", "python-docx")
        from docx.shared import Inches

        doc = docx.Document()
        if str(title or "").strip():
            doc.add_heading(str(title).strip(), 0)
        spec = {"blocks": blocks, "sections": sections, "content": content}
        for block in _blocks_from_spec(spec):
            kind = str(block.get("type") or "paragraph").lower()
            if kind == "heading":
                level = max(1, min(int(block.get("level") or 1), 9))
                doc.add_heading(str(block.get("text") or block.get("title") or ""), level)
            elif kind == "paragraph":
                doc.add_paragraph(str(block.get("text") or ""))
            elif kind in ("bullets", "numbered"):
                style = "List Bullet" if kind == "bullets" else "List Number"
                for item in _slug_list(block.get("items")):
                    doc.add_paragraph(item, style=style)
            elif kind == "quote":
                p = doc.add_paragraph(str(block.get("text") or ""))
                if p.runs:
                    p.runs[0].italic = True
            elif kind == "code":
                p = doc.add_paragraph(str(block.get("text") or block.get("code") or ""))
                for run in p.runs:
                    run.font.name = "Consolas"
            elif kind == "table":
                rows = block.get("rows")
                columns = block.get("columns")
                grid = _table_list(rows, columns)
                if not grid:
                    continue
                width = max(len(r) for r in grid)
                table = doc.add_table(rows=len(grid), cols=width)
                table.style = "Table Grid"
                for ri, row in enumerate(grid):
                    for ci in range(width):
                        value = row[ci] if ci < len(row) else ""
                        cell = table.cell(ri, ci)
                        cell.text = "" if value is None else str(value)
                        if ri == 0 and _normalize_table(rows, columns)[0]:
                            for paragraph in cell.paragraphs:
                                for run in paragraph.runs:
                                    run.bold = True
            elif kind == "image":
                image_path = self._source(block.get("path"))
                width = block.get("width")
                kwargs = {"width": Inches(float(width))} if width else {}
                doc.add_picture(str(image_path), **kwargs)
            elif kind == "page_break":
                doc.add_page_break()
        target = self._resolve(path, _safe_stem(title, "document"), ".docx")
        doc.save(str(target))
        return self._result(target, "docx", f"Created Word document {self._result_path(target)}.")

    # ----------------------------------------------------------------- pdf
    def create_pdf(
        self, *, path: Any = "", title: Any = "", content: Any = None, blocks: Any = None, sections: Any = None
    ) -> dict[str, Any]:
        _require("reportlab", "reportlab", "reportlab")
        from reportlab.lib import colors
        from reportlab.lib.pagesizes import A4
        from reportlab.lib.styles import ParagraphStyle, getSampleStyleSheet
        from reportlab.lib.units import inch
        from reportlab.platypus import (
            Image,
            PageBreak,
            Paragraph,
            Preformatted,
            SimpleDocTemplate,
            Spacer,
            Table,
            TableStyle,
        )

        styles = getSampleStyleSheet()
        styles.add(ParagraphStyle(name="VoxQuote", parent=styles["Italic"], leftIndent=18, textColor=colors.HexColor("#444444")))
        styles.add(ParagraphStyle(name="VoxCode", parent=styles["Code"], fontSize=8.5, leading=11))
        styles.add(ParagraphStyle(name="VoxCell", parent=styles["BodyText"], fontSize=8.5, leading=11))
        story: list[Any] = []
        if str(title or "").strip():
            story.append(Paragraph(html_lib.escape(str(title).strip()), styles["Title"]))
            story.append(Spacer(1, 0.2 * inch))
        spec = {"blocks": blocks, "sections": sections, "content": content}
        for block in _blocks_from_spec(spec):
            kind = str(block.get("type") or "paragraph").lower()
            if kind == "heading":
                level = max(1, min(int(block.get("level") or 1), 4))
                style = styles.get(f"Heading{level}") or styles["Heading1"]
                text = html_lib.escape(str(block.get("text") or block.get("title") or ""))
                if level == 1:
                    story.append(Paragraph(text, style))
                else:
                    story.append(Spacer(1, 0.08 * inch))
                    story.append(Paragraph(text, style))
            elif kind == "paragraph":
                story.append(Paragraph(html_lib.escape(str(block.get("text") or "")), styles["BodyText"]))
                story.append(Spacer(1, 0.06 * inch))
            elif kind in ("bullets", "numbered"):
                for idx, item in enumerate(_slug_list(block.get("items")), 1):
                    prefix = "• " if kind == "bullets" else f"{idx}. "
                    story.append(
                        Paragraph(
                            prefix + html_lib.escape(item),
                            ParagraphStyle(name="VoxList", parent=styles["BodyText"], leftIndent=14),
                        )
                    )
                story.append(Spacer(1, 0.05 * inch))
            elif kind == "quote":
                story.append(Paragraph(html_lib.escape(str(block.get("text") or "")), styles["VoxQuote"]))
            elif kind == "code":
                story.append(Preformatted(str(block.get("text") or block.get("code") or ""), styles["VoxCode"]))
                story.append(Spacer(1, 0.06 * inch))
            elif kind == "table":
                rows = block.get("rows")
                grid = _table_list(rows, block.get("columns"))
                if not grid:
                    continue
                width = max(len(r) for r in grid)
                cell_data = []
                for ri, row in enumerate(grid):
                    cells = []
                    for ci in range(width):
                        value = row[ci] if ci < len(row) else ""
                        text = html_lib.escape("" if value is None else str(value))
                        if ri == 0 and _normalize_table(rows, block.get("columns"))[0]:
                            text = f"<b>{text}</b>"
                        cells.append(Paragraph(text, styles["VoxCell"]))
                    cell_data.append(cells)
                table = Table(cell_data, repeatRows=1 if _normalize_table(rows, block.get("columns"))[0] else 0)
                table.setStyle(
                    TableStyle(
                        [
                            ("GRID", (0, 0), (-1, -1), 0.4, colors.HexColor("#cbd5e1")),
                            ("BACKGROUND", (0, 0), (-1, 0), colors.HexColor("#e2e8f0")),
                            ("VALIGN", (0, 0), (-1, -1), "TOP"),
                            ("LEFTPADDING", (0, 0), (-1, -1), 4),
                            ("RIGHTPADDING", (0, 0), (-1, -1), 4),
                            ("TOPPADDING", (0, 0), (-1, -1), 3),
                            ("BOTTOMPADDING", (0, 0), (-1, -1), 3),
                        ]
                    )
                )
                story.append(table)
                story.append(Spacer(1, 0.1 * inch))
            elif kind == "image":
                image_path = self._source(block.get("path"))
                from reportlab.lib.utils import ImageReader

                reader = ImageReader(str(image_path))
                iw, ih = reader.getSize()
                max_w = 6.5 * inch
                max_h = 5.5 * inch
                scale = min(max_w / iw, max_h / ih, 1.0)
                width = float(block.get("width") or 0)
                if width:
                    draw_w = width * inch
                    draw_h = draw_w * ih / iw
                else:
                    draw_w, draw_h = iw * scale, ih * scale
                story.append(Image(str(image_path), width=draw_w, height=draw_h))
                story.append(Spacer(1, 0.1 * inch))
            elif kind == "page_break":
                story.append(PageBreak())

        target = self._resolve(path, _safe_stem(title, "document"), ".pdf")
        doc_title = str(title or "").strip()

        def draw_footer(canvas: Any, doc: Any) -> None:
            canvas.saveState()
            canvas.setFont("Helvetica", 8)
            canvas.setFillColor(colors.HexColor("#64748b"))
            canvas.drawRightString(A4[0] - 0.6 * inch, 0.4 * inch, f"{doc.page}")
            if doc_title:
                canvas.drawString(0.6 * inch, 0.4 * inch, doc_title[:60])
            canvas.restoreState()

        if not story:
            raise ToolUnavailable("create_pdf: document has no content.")
        pdf = SimpleDocTemplate(str(target), pagesize=A4, title=doc_title, author="VoxClick")
        pdf.build(story, onFirstPage=draw_footer, onLaterPages=draw_footer)
        return self._result(target, "pdf", f"Created PDF {self._result_path(target)}.")

    # ---------------------------------------------------------------- pptx
    def create_pptx(
        self, *, path: Any = "", title: Any = "", slides: Any = None, content: Any = None
    ) -> dict[str, Any]:
        pptx = _require("python-pptx", "python-pptx", "python-pptx")
        from pptx.dml.color import RGBColor
        from pptx.util import Inches, Pt

        if slides is None:
            slides = []
        if not isinstance(slides, list):
            raise ToolUnavailable("`slides` must be a list of slide objects.")
        if not slides:
            slides = [{"title": str(title or "Presentation"), "bullets": _slug_list(content)}]
        prs = pptx.Presentation()
        blank_layout = prs.slide_layouts[6]
        for index, raw_slide in enumerate(slides):
            if not isinstance(raw_slide, dict):
                raise ToolUnavailable("Each slide must be an object.")
            slide = prs.slides.add_slide(blank_layout)
            slide_title = str(raw_slide.get("title") or (title if index == 0 else f"Slide {index + 1}") or "")
            title_box = slide.shapes.add_textbox(Inches(0.6), Inches(0.35), Inches(8.8), Inches(0.85))
            tf = title_box.text_frame
            tf.word_wrap = True
            paragraph = tf.paragraphs[0]
            run = paragraph.add_run()
            run.text = slide_title
            run.font.size = Pt(28)
            run.font.bold = True
            run.font.color.rgb = RGBColor(0x1E, 0x29, 0x3B)
            top = 1.35
            bullets = _slug_list(raw_slide.get("bullets") if raw_slide.get("bullets") is not None else raw_slide.get("content"))
            table_spec = raw_slide.get("table")
            image_raw = raw_slide.get("image")
            if bullets:
                height = 2.2 if (table_spec or image_raw) else 5.2
                body = slide.shapes.add_textbox(Inches(0.7), Inches(top), Inches(4.0 if image_raw else 8.6), Inches(height))
                body_tf = body.text_frame
                body_tf.word_wrap = True
                for bi, item in enumerate(bullets):
                    p = body_tf.paragraphs[0] if bi == 0 else body_tf.add_paragraph()
                    p.level = 0
                    bullet_run = p.add_run()
                    bullet_run.text = "• " + item
                    bullet_run.font.size = Pt(16 if len(bullets) <= 8 else 13)
                    bullet_run.font.color.rgb = RGBColor(0x33, 0x41, 0x55)
            if isinstance(image_raw, dict):
                image_path = self._source(image_raw.get("path"))
                img_w = float(image_raw.get("width") or 4.0)
                left = Inches(4.9) if bullets else Inches(0.7)
                embed_top = Inches(top) if bullets else Inches(top)
                slide.shapes.add_picture(str(image_path), left, embed_top, width=Inches(img_w))
            elif isinstance(image_raw, str) and image_raw.strip():
                image_path = self._source(image_raw)
                left = Inches(4.9) if bullets else Inches(0.7)
                slide.shapes.add_picture(str(image_path), left, Inches(top), width=Inches(4.0))
            if isinstance(table_spec, dict):
                grid = _table_list(table_spec.get("rows"), table_spec.get("columns"))
                if grid:
                    max_rows = 8
                    grid = grid[:max_rows]
                    width = max(len(r) for r in grid)
                    tbl_top = top + (1.6 if bullets else 0.2)
                    shape = slide.shapes.add_table(
                        len(grid), width, Inches(0.7), Inches(tbl_top), Inches(8.6), Inches(0.35 * len(grid))
                    )
                    table = shape.table
                    for ri, row in enumerate(grid):
                        for ci in range(width):
                            cell = table.cell(ri, ci)
                            cell.text = "" if ci >= len(row) or row[ci] is None else str(row[ci])
                            for p in cell.text_frame.paragraphs:
                                for r in p.runs:
                                    r.font.size = Pt(11)
                                    if ri == 0:
                                        r.font.bold = True
            notes = raw_slide.get("notes")
            if notes:
                slide.notes_slide.notes_text_frame.text = str(notes)
        target = self._resolve(path, _safe_stem(title, "presentation"), ".pptx")
        prs.save(str(target))
        return self._result(target, "pptx", f"Created PowerPoint {self._result_path(target)} with {len(slides)} slide(s).")

    # --------------------------------------------------------------- chart
    def create_chart(
        self,
        *,
        path: Any = "",
        title: Any = "",
        chart_type: Any = None,
        labels: Any = None,
        series: Any = None,
        values: Any = None,
        x_label: Any = "",
        y_label: Any = "",
        fmt: Any = "",
    ) -> dict[str, Any]:
        _require("matplotlib", "matplotlib", "matplotlib")
        from matplotlib.backends.backend_agg import FigureCanvasAgg
        from matplotlib.figure import Figure

        kind = str(chart_type or "bar").strip().lower()
        base_labels = list(labels) if isinstance(labels, (list, tuple)) else None
        raw_series: list[dict[str, Any]] = []
        if isinstance(series, list) and series:
            if all(isinstance(s, dict) for s in series):
                raw_series = series
            elif all(isinstance(s, (list, tuple)) for s in series):
                raw_series = [{"name": f"Series {i + 1}", "values": list(s)} for i, s in enumerate(series)]
            else:
                raw_series = [{"name": str(title or "Value"), "values": list(series)}]
        elif isinstance(series, dict):
            raw_series = [series]
        if not raw_series and values is not None:
            raw_series = [{"name": str(title or "Value"), "values": list(values) if isinstance(values, (list, tuple)) else [values]}]
        if not raw_series:
            raise ToolUnavailable("create_chart: provide `values` or `series`.")
        max_len = max((len(s.get("values") or []) for s in raw_series), default=0)
        if base_labels is None or len(base_labels) < max_len:
            base_labels = list(base_labels or []) + [str(i + 1) for i in range(len(base_labels or []), max_len)]

        fig = Figure(figsize=(7.5, 4.2), dpi=150)
        FigureCanvasAgg(fig)
        ax = fig.add_subplot(111)
        colors = ["#2563eb", "#dc2626", "#16a34a", "#d97706", "#7c3aed", "#0891b2", "#db2777"]
        if kind == "pie":
            vals = [float(v) for v in (raw_series[0].get("values") or [])]
            if len(base_labels) < len(vals):
                base_labels = list(base_labels) + [str(i + 1) for i in range(len(base_labels), len(vals))]
            colors_pie = [colors[i % len(colors)] for i in range(len(vals))]
            ax.pie(vals, labels=base_labels[: len(vals)], autopct="%1.1f%%", colors=colors_pie)
            ax.axis("equal")
        elif kind in ("bar", "line", "area", "scatter"):
            for si, item in enumerate(raw_series):
                vals = [float(v) if v is not None else 0.0 for v in (item.get("values") or [])]
                xs = list(range(len(vals)))
                label = str(item.get("name") or f"Series {si + 1}")
                color = colors[si % len(colors)]
                if kind == "bar":
                    width = 0.8 / max(1, len(raw_series))
                    offset = (si - (len(raw_series) - 1) / 2) * width
                    ax.bar([x + offset for x in xs], vals, width=width, label=label, color=color)
                elif kind == "line":
                    ax.plot(xs, vals, marker="o", linewidth=2, label=label, color=color)
                elif kind == "area":
                    ax.fill_between(xs, vals, alpha=0.25, color=color)
                    ax.plot(xs, vals, linewidth=2, label=label, color=color)
                else:
                    ax.scatter(xs, vals, label=label, color=color)
            if base_labels and kind != "scatter":
                ax.set_xticks(list(range(len(base_labels))))
                ax.set_xticklabels([str(x) for x in base_labels], rotation=25 if len(base_labels) > 6 else 0, ha="right" if len(base_labels) > 6 else "center")
            if len(raw_series) > 1:
                ax.legend()
        else:
            raise ToolUnavailable("create_chart: type must be bar, line, pie, area or scatter.")
        if title:
            ax.set_title(str(title))
        if x_label and kind != "pie":
            ax.set_xlabel(str(x_label))
        if y_label and kind != "pie":
            ax.set_ylabel(str(y_label))
        if kind != "pie":
            ax.grid(True, axis="y", alpha=0.25)
            fig.tight_layout()

        ext = f".{str(fmt).lower().lstrip('.')}" if fmt else ".png"
        if ext not in (".png", ".svg", ".jpg", ".jpeg", ".pdf"):
            raise ToolUnavailable("create_chart: format must be png, svg, jpg or pdf.")
        target = self._resolve(path, _safe_stem(title, "chart"), ext)
        if target.suffix.lower() not in (".png", ".svg", ".jpg", ".jpeg", ".pdf"):
            target = target.with_suffix(ext)
        fig.savefig(str(target), bbox_inches="tight")
        return self._result(target, "chart", f"Created chart {self._result_path(target)}.")

    # ------------------------------------------------------ markdown / html
    @staticmethod
    def _blocks_to_markdown(blocks: list[dict[str, Any]]) -> str:
        lines: list[str] = []
        for block in blocks:
            kind = str(block.get("type") or "paragraph").lower()
            if kind == "heading":
                level = max(1, min(int(block.get("level") or 1), 6))
                lines.append("#" * level + " " + str(block.get("text") or block.get("title") or ""))
            elif kind == "paragraph":
                lines.append(str(block.get("text") or ""))
            elif kind in ("bullets", "numbered"):
                for idx, item in enumerate(_slug_list(block.get("items")), 1):
                    prefix = "- " if kind == "bullets" else f"{idx}. "
                    lines.append(prefix + item)
            elif kind == "quote":
                lines.append("> " + str(block.get("text") or ""))
            elif kind == "code":
                lines.append("```" + str(block.get("language") or ""))
                lines.append(str(block.get("text") or block.get("code") or ""))
                lines.append("```")
            elif kind == "table":
                grid = _table_list(block.get("rows"), block.get("columns"))
                if grid:
                    width = max(len(r) for r in grid)
                    normalized = [[("" if ci >= len(r) or r[ci] is None else str(r[ci])).replace("|", "\\|") for ci in range(width)] for r in grid]
                    lines.append("| " + " | ".join(normalized[0]) + " |")
                    has_header = bool(_normalize_table(block.get("rows"), block.get("columns"))[0])
                    if has_header or len(normalized) > 1:
                        lines.append("| " + " | ".join(["---"] * width) + " |")
                        start = 1 if has_header else 1
                        for row in normalized[start:]:
                            lines.append("| " + " | ".join(row) + " |")
            elif kind == "image":
                lines.append(f"![{block.get('alt') or ''}]({block.get('path') or ''})")
            elif kind == "page_break":
                lines.append("---")
            lines.append("")
        return "\n".join(lines).strip() + "\n"

    @staticmethod
    def _blocks_to_html(blocks: list[dict[str, Any]]) -> str:
        parts: list[str] = []
        for block in blocks:
            kind = str(block.get("type") or "paragraph").lower()
            if kind == "heading":
                level = max(1, min(int(block.get("level") or 1), 6))
                parts.append(f"<h{level}>{html_lib.escape(str(block.get('text') or block.get('title') or ''))}</h{level}>")
            elif kind == "paragraph":
                parts.append(f"<p>{html_lib.escape(str(block.get('text') or ''))}</p>")
            elif kind in ("bullets", "numbered"):
                tag = "ul" if kind == "bullets" else "ol"
                items = "".join(f"<li>{html_lib.escape(x)}</li>" for x in _slug_list(block.get("items")))
                parts.append(f"<{tag}>{items}</{tag}>")
            elif kind == "quote":
                parts.append(f"<blockquote>{html_lib.escape(str(block.get('text') or ''))}</blockquote>")
            elif kind == "code":
                parts.append(f"<pre><code>{html_lib.escape(str(block.get('text') or block.get('code') or ''))}</code></pre>")
            elif kind == "table":
                grid = _table_list(block.get("rows"), block.get("columns"))
                if grid:
                    has_header = bool(_normalize_table(block.get("rows"), block.get("columns"))[0])
                    rows_html = []
                    for ri, row in enumerate(grid):
                        tag = "th" if has_header and ri == 0 else "td"
                        rows_html.append("<tr>" + "".join(f"<{tag}>{html_lib.escape('' if c is None else str(c))}</{tag}>" for c in row) + "</tr>")
                    parts.append("<table>" + "".join(rows_html) + "</table>")
            elif kind == "image":
                parts.append(f"<img src=\"{html_lib.escape(str(block.get('path') or ''), quote=True)}\" alt=\"{html_lib.escape(str(block.get('alt') or ''), quote=True)}\">")
            elif kind == "page_break":
                parts.append("<hr>")
        return "\n".join(parts)

    def create_markdown(
        self, *, path: Any = "", title: Any = "", content: Any = None, blocks: Any = None, sections: Any = None
    ) -> dict[str, Any]:
        spec = {"blocks": blocks, "sections": sections}
        chunks: list[str] = []
        if str(title or "").strip():
            chunks.append(f"# {str(title).strip()}\n")
        if isinstance(content, str) and content.strip():
            chunks.append(content.strip() + "\n")
        elif isinstance(content, list):
            chunks.append(self._blocks_to_markdown(_blocks(content)))
        elif blocks is not None or sections is not None:
            chunks.append(self._blocks_to_markdown(_blocks_from_spec(spec)))
        text = "\n".join(c for c in chunks if c).strip() + "\n"
        target = self._resolve(path, _safe_stem(title, "document"), ".md")
        target.write_text(text, encoding="utf-8")
        return self._result(target, "md", f"Created Markdown {self._result_path(target)}.")

    def create_html(
        self,
        *,
        path: Any = "",
        title: Any = "",
        content: Any = None,
        html: Any = None,
        blocks: Any = None,
        sections: Any = None,
    ) -> dict[str, Any]:
        page_title = str(title or "Document")
        if isinstance(html, str) and html.strip():
            body = html
        else:
            parts: list[str] = []
            if isinstance(content, str) and content.strip():
                for paragraph in re.split(r"\n\s*\n", content.strip()):
                    parts.append(f"<p>{html_lib.escape(paragraph).replace(chr(10), '<br>')}</p>")
            elif isinstance(content, list):
                parts.append(self._blocks_to_html(_blocks(content)))
            elif blocks is not None or sections is not None:
                parts.append(self._blocks_to_html(_blocks_from_spec({"blocks": blocks, "sections": sections})))
            body = "\n".join(parts)
        document = (
            "<!doctype html>\n<html lang=\"en\">\n<head>\n<meta charset=\"utf-8\">\n"
            f"<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n"
            f"<title>{html_lib.escape(page_title)}</title>\n"
            "<style>body{font-family:system-ui,-apple-system,Segoe UI,sans-serif;line-height:1.55;"
            "color:#1e293b;max-width:860px;margin:40px auto;padding:0 20px}h1,h2,h3{color:#0f172a}"
            "table{border-collapse:collapse;width:100%}th,td{border:1px solid #cbd5e1;padding:6px 10px;text-align:left}"
            "th{background:#e2e8f0}pre{background:#0f172a;color:#e2e8f0;padding:12px;border-radius:8px;overflow:auto}"
            "blockquote{border-left:4px solid #cbd5e1;margin-left:0;padding-left:14px;color:#475569}"
            "img{max-width:100%}</style>\n</head>\n<body>\n"
            f"{body}\n</body>\n</html>\n"
        )
        target = self._resolve(path, _safe_stem(page_title, "page"), ".html")
        target.write_text(document, encoding="utf-8")
        return self._result(target, "html", f"Created HTML page {self._result_path(target)}.")

    # ----------------------------------------------------------------- zip
    def create_zip(self, *, path: Any = "", files: Any = None, source_dir: Any = "") -> dict[str, Any]:
        entries: list[Path] = []
        raw_files = _slug_list(files)
        for item in raw_files:
            target = self.scope_path(item, must_exist=True)
            if target.is_dir():
                entries.extend(sorted(p for p in target.rglob("*") if p.is_file()))
            else:
                entries.append(target)
        if str(source_dir or "").strip():
            base = self.scope_path(source_dir, must_exist=True)
            if not base.is_dir():
                raise ToolUnavailable("`source_dir` must be a directory.")
            entries.extend(sorted(p for p in base.rglob("*") if p.is_file()))
        if not entries:
            raise ToolUnavailable("create_zip: provide `files` or `source_dir`.")
        if len(entries) > 2000:
            raise ToolUnavailable("create_zip: too many files (limit 2000).")
        target = self._resolve(path, "archive", ".zip")
        added: list[str] = []
        with zipfile.ZipFile(target, "w", compression=zipfile.ZIP_DEFLATED) as archive:
            for item in entries:
                if item.resolve() == target.resolve():
                    continue
                if not item.resolve().is_relative_to(self.root):
                    raise PermissionError("Refused: file is outside the workspace.")
                arcname = self._result_path(item)
                if arcname in added:
                    continue
                archive.write(item, arcname)
                added.append(arcname)
        if not added:
            raise ToolUnavailable("create_zip: no files were added.")
        return self._result(target, "zip", f"Created ZIP {self._result_path(target)} with {len(added)} file(s).")

    def scope_path(self, raw: Any, *, must_exist: bool = False) -> Path:
        value = str(raw or "").strip()
        if not value:
            raise ToolUnavailable("Path is required.")
        candidate = Path(value).expanduser()
        target = (candidate if candidate.is_absolute() else self.root / candidate).resolve()
        if not target.is_relative_to(self.root):
            raise PermissionError("Refused: path is outside the workspace.")
        if must_exist and not target.exists():
            raise ToolUnavailable(f"No such path: {value}")
        return target


def artifact_specs(tools: ArtifactTools) -> list[ToolSpec]:
    def spec(name: str, description: str, parameters: dict[str, Any], handler: Any) -> ToolSpec:
        async def run(args: dict[str, Any], _ctx: ToolContext) -> Any:
            return handler(args)

        return ToolSpec(
            name=name,
            description=description,
            parameters=parameters,
            handler=run,
            mutating=True,
            source="plugin:artifacts",
            risk="low",
            parallel_safe=True,
        )

    common_doc = {
        "type": "object",
        "properties": {
            "path": {"type": "string", "description": "Output path (relative paths save under output/)."},
            "title": {"type": "string"},
            "content": {"description": "String or list of blocks."},
            "blocks": {"type": "array", "items": {"type": "object"}},
            "sections": {"type": "array", "items": {"type": "object"}},
        },
        "additionalProperties": True,
    }
    return [
        spec(
            "create_xlsx",
            "Create an Excel .xlsx workbook with one or more sheets, headers, rows, formulas and optional charts.",
            {
                "type": "object",
                "properties": {
                    "path": {"type": "string"},
                    "title": {"type": "string"},
                    "rows": {"type": "array"},
                    "columns": {"type": "array", "items": {"type": "string"}},
                    "sheets": {
                        "type": "array",
                        "description": "List of {name, rows|columns, formulas:[{cell, formula}], widths, chart:{type,title,series,categories,anchor}}.",
                        "items": {"type": "object"},
                    },
                },
                "additionalProperties": True,
            },
            lambda a: tools.create_xlsx(
                path=a.get("path", ""), title=a.get("title", ""), sheets=a.get("sheets"),
                rows=a.get("rows"), columns=a.get("columns"),
            ),
        ),
        spec(
            "create_csv",
            "Create a CSV file from rows (objects or lists) with optional columns and delimiter.",
            {
                "type": "object",
                "properties": {
                    "path": {"type": "string"},
                    "rows": {"type": "array"},
                    "columns": {"type": "array", "items": {"type": "string"}},
                    "delimiter": {"type": "string"},
                },
                "additionalProperties": True,
            },
            lambda a: tools.create_csv(
                path=a.get("path", ""), rows=a.get("rows"), columns=a.get("columns"),
                delimiter=a.get("delimiter", ","),
            ),
        ),
        spec(
            "create_docx",
            "Create a Word .docx document with headings, paragraphs, lists, tables and images.",
            common_doc,
            lambda a: tools.create_docx(
                path=a.get("path", ""), title=a.get("title", ""), content=a.get("content"),
                blocks=a.get("blocks"), sections=a.get("sections"),
            ),
        ),
        spec(
            "create_pdf",
            "Create a PDF document with headings, paragraphs, lists, tables, code blocks and images.",
            common_doc,
            lambda a: tools.create_pdf(
                path=a.get("path", ""), title=a.get("title", ""), content=a.get("content"),
                blocks=a.get("blocks"), sections=a.get("sections"),
            ),
        ),
        spec(
            "create_pptx",
            "Create a PowerPoint .pptx deck from slides containing titles, bullets, tables and images.",
            {
                "type": "object",
                "properties": {
                    "path": {"type": "string"},
                    "title": {"type": "string"},
                    "slides": {
                        "type": "array",
                        "description": "List of {title, bullets|content, table:{rows,columns}, image, notes}.",
                        "items": {"type": "object"},
                    },
                    "content": {"type": "array", "items": {"type": "string"}},
                },
                "additionalProperties": True,
            },
            lambda a: tools.create_pptx(
                path=a.get("path", ""), title=a.get("title", ""), slides=a.get("slides"),
                content=a.get("content"),
            ),
        ),
        spec(
            "create_chart",
            "Create a PNG/SVG chart (bar, line, pie, area, scatter) from labels and series values.",
            {
                "type": "object",
                "properties": {
                    "path": {"type": "string"},
                    "title": {"type": "string"},
                    "type": {"type": "string", "enum": ["bar", "line", "pie", "area", "scatter"]},
                    "labels": {"type": "array", "items": {"type": "string"}},
                    "values": {"type": "array"},
                    "series": {"type": "array", "description": "List of {name, values} or list of value lists."},
                    "x_label": {"type": "string"},
                    "y_label": {"type": "string"},
                    "format": {"type": "string"},
                },
                "additionalProperties": True,
            },
            lambda a: tools.create_chart(
                path=a.get("path", ""), title=a.get("title", ""),
                chart_type=a.get("type") or a.get("chart_type"),
                labels=a.get("labels"), series=a.get("series"), values=a.get("values"),
                x_label=a.get("x_label", ""), y_label=a.get("y_label", ""), fmt=a.get("format", ""),
            ),
        ),
        spec(
            "create_markdown",
            "Create a Markdown document from a title and markdown content or structured blocks.",
            common_doc,
            lambda a: tools.create_markdown(
                path=a.get("path", ""), title=a.get("title", ""), content=a.get("content"),
                blocks=a.get("blocks"), sections=a.get("sections"),
            ),
        ),
        spec(
            "create_html",
            "Create a styled standalone HTML page from raw HTML, text, or structured blocks.",
            {
                "type": "object",
                "properties": {
                    "path": {"type": "string"},
                    "title": {"type": "string"},
                    "content": {"description": "Text, list of blocks, or HTML content."},
                    "html": {"type": "string", "description": "Raw HTML body."},
                    "blocks": {"type": "array", "items": {"type": "object"}},
                    "sections": {"type": "array", "items": {"type": "object"}},
                },
                "additionalProperties": True,
            },
            lambda a: tools.create_html(
                path=a.get("path", ""), title=a.get("title", ""), content=a.get("content"),
                html=a.get("html"), blocks=a.get("blocks"), sections=a.get("sections"),
            ),
        ),
        spec(
            "create_zip",
            "Create a ZIP archive from workspace files or a directory.",
            {
                "type": "object",
                "properties": {
                    "path": {"type": "string"},
                    "files": {"type": "array", "items": {"type": "string"}},
                    "source_dir": {"type": "string"},
                },
                "additionalProperties": True,
            },
            lambda a: tools.create_zip(
                path=a.get("path", ""), files=a.get("files"), source_dir=a.get("source_dir", ""),
            ),
        ),
    ]
