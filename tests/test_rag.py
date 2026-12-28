from __future__ import annotations

from voxclick.rag import LocalRAGStore, chunk_text


def test_rag_chunking_ingest_and_ask(tmp_path):
    text = (
        "VoxClick runs locally on Windows and macOS. "
        "Blackout mode blocks all outbound network tools and forces local speech. "
        "The Safety Gate checks risky shortcuts before any keystroke is sent. "
        "Local RAG stores sentence-aligned chunks in SQLite FTS5 without uploading."
    )
    chunks = chunk_text(text, chunk_size=140, overlap=40)
    assert len(chunks) >= 2

    doc_path = tmp_path / "notes.txt"
    doc_path.write_text(text, encoding="utf-8")

    store = LocalRAGStore(tmp_path / "rag.db")
    info = store.ingest_file(doc_path)
    assert info["chunks"] >= 1

    res = store.ask("What does Blackout mode block?")
    assert res["found"] is True
    assert "Blackout mode" in res["answer"]
