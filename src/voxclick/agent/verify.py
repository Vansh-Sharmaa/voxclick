"""Deterministic artifact verification for autonomous jobs.

Checks that every declared deliverable exists, is non-empty and actually opens
with the format's reader (XLSX sheets/rows, CSV rows, PDF pages, DOCX/PPTX
archives, JSON parse, images, text). Used by the agent loop's verification
step before a job is finalized.
"""

from __future__ import annotations

import csv
import json
import zipfile
from pathlib import Path
from typing import Any

TEXT_SUFFIXES = {".txt", ".md", ".markdown", ".html", ".htm", ".log", ".yaml", ".yml", ".toml", ".ini"}
IMAGE_SUFFIXES = {".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp"}
CODE_SUFFIXES = {".py", ".js", ".ts", ".tsx", ".jsx", ".css", ".ps1", ".sh", ".bat", ".c", ".cpp", ".h", ".java", ".go", ".rs", ".sql"}


def _issue(path: Path, message: str) -> str:
    return f"{path.name}: {message}"


def check_artifact(path: str | Path) -> dict[str, Any]:
    """Inspect one artifact file and return a structured check record."""
    p = Path(path).expanduser()
    suffix = p.suffix.lower()
    record: dict[str, Any] = {
        "path": str(p),
        "name": p.name,
        "type": suffix.lstrip(".") or "file",
        "exists": p.is_file(),
        "bytes": 0,
        "opens": False,
        "detail": "",
    }
    if not p.is_file():
        record["detail"] = "file does not exist"
        return record
    try:
        size = p.stat().st_size
    except OSError as exc:
        record["detail"] = f"unreadable: {exc}"
        return record
    record["bytes"] = size
    if size <= 0:
        record["detail"] = "file is empty"
        return record

    try:
        if suffix in (".xlsx", ".xlsm"):
            import openpyxl

            wb = openpyxl.load_workbook(p, read_only=True, data_only=True)
            sheets: list[dict[str, Any]] = []
            try:
                for ws in wb.worksheets:
                    rows = 0
                    cols = 0
                    for row in ws.iter_rows(values_only=True):
                        if any(cell is not None and str(cell).strip() != "" for cell in row):
                            rows += 1
                            cols = max(cols, len(row))
                    sheets.append({"name": ws.title, "rows": rows, "cols": cols})
            finally:
                try:
                    wb.close()
                except Exception:
                    pass
            total_rows = sum(s["rows"] for s in sheets)
            record["sheets"] = sheets
            record["rows"] = total_rows
            record["opens"] = bool(sheets)
            record["detail"] = f"{len(sheets)} sheet(s), {total_rows} row(s)"
            if not sheets or total_rows == 0:
                record["opens"] = False
                record["detail"] = "workbook has no data rows"
        elif suffix == ".csv":
            rows = 0
            headers: list[str] = []
            with p.open("r", encoding="utf-8-sig", errors="replace", newline="") as fh:
                reader = csv.reader(fh)
                for row in reader:
                    if not row or all(not str(c).strip() for c in row):
                        continue
                    if rows == 0:
                        headers = [str(c) for c in row][:12]
                    rows += 1
            record["rows"] = rows
            record["columns"] = headers
            record["opens"] = rows > 0
            record["detail"] = f"{rows} row(s)" if rows else "csv has no rows"
        elif suffix == ".pdf":
            with p.open("rb") as fh:
                head = fh.read(5)
            if head != b"%PDF-":
                record["detail"] = "missing %PDF header"
            else:
                pages = 0
                try:
                    from pypdf import PdfReader

                    reader = PdfReader(str(p))
                    if getattr(reader, "is_encrypted", False):
                        try:
                            reader.decrypt("")
                        except Exception:
                            pass
                    pages = len(reader.pages)
                except Exception as exc:
                    record["detail"] = f"pdf unreadable: {exc}"
                record["pages"] = pages
                record["opens"] = pages > 0
                if pages:
                    record["detail"] = f"{pages} page(s)"
        elif suffix == ".docx":
            try:
                from docx import Document

                doc = Document(str(p))
                paragraphs = sum(1 for para in doc.paragraphs if para.text.strip())
                tables = len(doc.tables)
                record["paragraphs"] = paragraphs
                record["tables"] = tables
                record["opens"] = paragraphs > 0 or tables > 0
                record["detail"] = f"{paragraphs} paragraph(s), {tables} table(s)"
            except Exception:
                with zipfile.ZipFile(p) as zf:
                    names = zf.namelist()
                ok = "word/document.xml" in names
                record["opens"] = ok
                record["detail"] = "docx archive" if ok else "missing word/document.xml"
        elif suffix == ".pptx":
            with zipfile.ZipFile(p) as zf:
                slides = [n for n in zf.namelist() if n.startswith("ppt/slides/slide") and n.endswith(".xml")]
            record["slides"] = len(slides)
            record["opens"] = bool(slides)
            record["detail"] = f"{len(slides)} slide(s)"
        elif suffix == ".json":
            data = json.loads(p.read_text(encoding="utf-8", errors="replace"))
            if isinstance(data, (list, dict)):
                record["items"] = len(data)
            record["opens"] = True
            record["detail"] = "valid JSON"
        elif suffix in IMAGE_SUFFIXES:
            from PIL import Image

            with Image.open(p) as img:
                img.verify()
            with Image.open(p) as img:
                record["width"] = int(img.width)
                record["height"] = int(img.height)
            record["opens"] = True
            record["detail"] = f"{record['width']}x{record['height']}"
        elif suffix in TEXT_SUFFIXES or suffix in CODE_SUFFIXES or suffix in (".diff", ".patch"):
            text = p.read_text(encoding="utf-8", errors="replace")
            record["opens"] = bool(text.strip())
            record["chars"] = len(text)
            record["detail"] = f"{len(text)} chars"
        else:
            # Unknown binary/document format: ensure it is at least readable.
            with p.open("rb") as fh:
                fh.read(1)
            record["opens"] = True
            record["detail"] = "readable file"
    except Exception as exc:
        record["opens"] = False
        record["detail"] = f"{type(exc).__name__}: {exc}"[:240]
    return record


def verify_artifacts(
    workspace_root: str | Path,
    artifacts: list[str] | None,
    *,
    missing: list[str] | None = None,
) -> dict[str, Any]:
    """Verify all artifacts for a job and return a structured report."""
    root = Path(workspace_root).expanduser()
    checked: list[dict[str, Any]] = []
    issues: list[str] = []

    for raw in artifacts or []:
        raw_str = str(raw or "").strip()
        if not raw_str:
            continue
        p = Path(raw_str).expanduser()
        if not p.is_absolute():
            cand = (root / p).resolve()
            if not cand.exists():
                alt = (root / "output" / p).resolve()
                if alt.exists():
                    cand = alt
            p = cand
        record = check_artifact(p)
        checked.append(record)
        if not record["exists"]:
            issues.append(f"{record['name']}: file does not exist")
        elif not record["opens"]:
            issues.append(f"{record['name']}: {record['detail'] or 'could not be opened'}")

    seen_missing = set()
    for raw in missing or []:
        name = str(raw or "").strip()
        if not name or name in seen_missing:
            continue
        seen_missing.add(name)
        if not any(Path(c["path"]).name == Path(name).name or c["path"].endswith(name) for c in checked):
            issues.append(f"{Path(name).name}: declared artifact was not created")

    return {"ok": not issues, "checked": checked, "issues": issues}


def verification_summary(report: dict[str, Any], limit: int = 5) -> str:
    """Compact human-readable summary for events and retry prompts."""
    checked = report.get("checked") or []
    issues = report.get("issues") or []
    if report.get("ok"):
        if not checked:
            return "No artifacts to verify."
        parts = [f"{c['name']} ({c.get('detail') or 'ok'})" for c in checked]
        return "Verified " + ", ".join(parts)
    text = "; ".join(str(i) for i in issues[:limit])
    if len(issues) > limit:
        text += f"; +{len(issues) - limit} more"
    return "Verification failed: " + text
