"""Local-only document RAG with sentence-aligned chunking and lexical reranking.

Stores document chunks in a local SQLite FTS5 store under ``<data_dir>/rag.db``
(never uploads anything). Supports ingesting text or files via ``documents.py``
and querying with term-overlap + position-bonus reranking.
"""

from __future__ import annotations

import os
import re
import sqlite3
import time
from pathlib import Path
from typing import Any

DEFAULT_CHUNK_SIZE = 350
DEFAULT_OVERLAP = 60

_SENT_SPLIT_RE = re.compile(r"(?<=[.!?])\s+")
_WORD_RE = re.compile(r"[A-Za-z0-9_]+")


def chunk_text(
    text: str,
    *,
    chunk_size: int = DEFAULT_CHUNK_SIZE,
    overlap: int = DEFAULT_OVERLAP,
) -> list[str]:
    """Split ``text`` into overlapping sentence-aligned chunks (~350 chars, 60 overlap)."""
    cleaned = " ".join((text or "").split())
    if not cleaned:
        return []
    sentences = [s.strip() for s in _SENT_SPLIT_RE.split(cleaned) if s.strip()]
    if not sentences:
        return [cleaned[:chunk_size]]

    chunks: list[str] = []
    cur: list[str] = []
    cur_len = 0
    for sent in sentences:
        if cur and cur_len + len(sent) + 1 > chunk_size:
            joined = " ".join(cur)
            chunks.append(joined)
            # Keep tail sentences/characters up to ~overlap chars.
            tail: list[str] = []
            tail_len = 0
            for prev in reversed(cur):
                if tail_len + len(prev) > overlap and tail:
                    break
                tail.insert(0, prev)
                tail_len += len(prev) + 1
            cur = tail
            cur_len = sum(len(x) for x in cur) + max(0, len(cur) - 1)
        cur.append(sent)
        cur_len += len(sent) + 1
    if cur:
        chunks.append(" ".join(cur))
    return chunks or [cleaned[:chunk_size]]


def rerank(query: str, results: list[dict[str, Any]], *, top_k: int = 5) -> list[dict[str, Any]]:
    """Rerank candidate chunks using lexical term overlap and position bonus."""
    q_terms = {w.lower() for w in _WORD_RE.findall(query or "") if len(w) > 1}
    total = max(1, len(results))
    scored: list[dict[str, Any]] = []
    for idx, item in enumerate(results):
        text = str(item.get("text") or "")
        doc_terms = {w.lower() for w in _WORD_RE.findall(text)}
        overlap = (len(q_terms & doc_terms) / len(q_terms)) if q_terms else 0.0
        pos_bonus = 0.05 * (1.0 - (idx / total))
        base = float(item.get("score") or 0.0)
        row = dict(item)
        row["score"] = round(base + overlap * 0.8 + pos_bonus, 4)
        scored.append(row)
    scored.sort(key=lambda r: -float(r.get("score", 0.0)))
    return scored[:top_k]


class LocalRAGStore:
    """SQLite FTS5-backed local document chunk store."""

    def __init__(self, db_path: str | os.PathLike) -> None:
        self.path = Path(db_path)
        self.path.parent.mkdir(parents=True, exist_ok=True)
        self.fts_enabled = True
        self._init()

    def _connect(self) -> sqlite3.Connection:
        con = sqlite3.connect(self.path, timeout=10)
        con.row_factory = sqlite3.Row
        return con

    def _init(self) -> None:
        with self._connect() as con:
            con.executescript(
                """
                CREATE TABLE IF NOT EXISTS doc_chunks (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    source TEXT NOT NULL,
                    title TEXT NOT NULL,
                    chunk_index INTEGER NOT NULL,
                    text TEXT NOT NULL,
                    created_at REAL NOT NULL
                );
                CREATE INDEX IF NOT EXISTS idx_doc_chunks_source ON doc_chunks(source);
                """
            )
            try:
                con.execute(
                    "CREATE VIRTUAL TABLE IF NOT EXISTS doc_chunks_fts USING fts5(chunk_id UNINDEXED, text)"
                )
            except sqlite3.OperationalError:
                self.fts_enabled = False

    def ingest_text(
        self,
        title: str,
        text: str,
        *,
        source: str = "manual",
        chunk_size: int = DEFAULT_CHUNK_SIZE,
        overlap: int = DEFAULT_OVERLAP,
    ) -> dict[str, Any]:
        chunks = chunk_text(text, chunk_size=chunk_size, overlap=overlap)
        if not chunks:
            return {"title": title, "source": source, "chunks": 0}
        now = time.time()
        with self._connect() as con:
            # Replace previous chunks from the same source to avoid stale duplicates.
            old_ids = [
                r["id"]
                for r in con.execute("SELECT id FROM doc_chunks WHERE source = ?", (source,)).fetchall()
            ]
            if old_ids:
                con.execute("DELETE FROM doc_chunks WHERE source = ?", (source,))
                if self.fts_enabled:
                    con.executemany("DELETE FROM doc_chunks_fts WHERE chunk_id = ?", [(i,) for i in old_ids])
            for idx, chunk in enumerate(chunks):
                cur = con.execute(
                    "INSERT INTO doc_chunks (source, title, chunk_index, text, created_at) VALUES (?, ?, ?, ?, ?)",
                    (source, title, idx, chunk, now),
                )
                if self.fts_enabled:
                    con.execute("INSERT INTO doc_chunks_fts (chunk_id, text) VALUES (?, ?)", (cur.lastrowid, chunk))
        return {"title": title, "source": source, "chunks": len(chunks)}

    def ingest_file(self, path: str | os.PathLike) -> dict[str, Any]:
        p = Path(path).expanduser().resolve()
        if not p.is_file():
            raise FileNotFoundError(f"Document not found: {p}")
        text = ""
        try:
            from .documents import read_document

            doc = read_document(p)
            text = str(doc.get("text") or "") if isinstance(doc, dict) else str(doc or "")
        except Exception:
            text = p.read_text(encoding="utf-8", errors="replace")
        return self.ingest_text(p.name, text, source=str(p))

    def query(self, question: str, *, top_k: int = 5) -> list[dict[str, Any]]:
        q = (question or "").strip()
        if not q or not self.path.exists():
            return []
        terms = [w.lower() for w in _WORD_RE.findall(q) if len(w) > 1]
        candidates: list[dict[str, Any]] = []
        with self._connect() as con:
            if self.fts_enabled and terms:
                fts_q = " OR ".join(f'"{t}"' for t in terms[:8])
                try:
                    rows = con.execute(
                        "SELECT d.id, d.source, d.title, d.chunk_index, d.text "
                        "FROM doc_chunks_fts f JOIN doc_chunks d ON d.id = f.chunk_id "
                        "WHERE doc_chunks_fts MATCH ? LIMIT ?",
                        (fts_q, max(top_k * 4, 20)),
                    ).fetchall()
                    for idx, r in enumerate(rows):
                        candidates.append({
                            "id": r["id"],
                            "source": r["source"],
                            "title": r["title"],
                            "chunk_index": r["chunk_index"],
                            "text": r["text"],
                            "score": round(0.5 / (idx + 1), 4),
                        })
                except sqlite3.OperationalError:
                    candidates = []
            if not candidates:
                rows = con.execute(
                    "SELECT id, source, title, chunk_index, text FROM doc_chunks ORDER BY id DESC LIMIT 200"
                ).fetchall()
                for r in rows:
                    candidates.append({
                        "id": r["id"],
                        "source": r["source"],
                        "title": r["title"],
                        "chunk_index": r["chunk_index"],
                        "text": r["text"],
                        "score": 0.0,
                    })
        return rerank(q, candidates, top_k=top_k)

    def ask(self, question: str, *, top_k: int = 3) -> dict[str, Any]:
        hits = self.query(question, top_k=top_k)
        if not hits:
            return {"found": False, "answer": "No matching local document passages found.", "hits": []}
        lines = [f"[{h['title']}#{h['chunk_index']}] {h['text']}" for h in hits]
        return {"found": True, "answer": "\n\n".join(lines), "hits": hits}
