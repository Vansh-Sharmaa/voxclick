"""Language phase 1: localized instant commands, reply language config, and
session language selection. Localized phrases canonicalize to English before
the existing grammar and safety gate run; no model is involved."""

import asyncio
from contextlib import asynccontextmanager

import pytest

from brain_host import as_brain_host
from test_instant import NoNetwork, ack, frame, send, until
from ws_test_server import socket_dir, ws_connection

from voxclick import instant
from voxclick.brain.prompt import _language_hint
from voxclick.config import Config, ConfigError, load_config
from voxclick.server import Hub


# ------------------------------------------------------------------ phrases
@pytest.mark.parametrize(
    "text, kind, expected",
    [
        # Spanish
        ("desplázate hacia abajo", "scroll", dict(dy=360)),
        ("desliza hacia arriba", "scroll", dict(dy=-360)),
        ("haz clic", "click", dict(button="left", count=1)),
        ("haz doble clic", "click", dict(button="left", count=2)),
        ("clic derecho", "click", dict(button="right", count=1)),
        ("siguiente pestaña", "press", dict(keys=("control", "tab"))),
        ("acercar", "press", dict(keys=("cmd", "="))),
        # French
        ("défile vers le bas", "scroll", dict(dy=360)),
        ("zoomer", "press", dict(keys=("cmd", "="))),
        ("clique", "click", dict(button="left", count=1)),
        ("onglet suivant", "press", dict(keys=("control", "tab"))),
        # German
        ("nach unten scrollen", "scroll", dict(dy=360)),
        ("doppelklick", "click", dict(count=2)),
        ("rechtsklick", "click", dict(button="right")),
        ("vergrößern", "press", dict(keys=("cmd", "="))),
        # Portuguese
        ("rola para baixo", "scroll", dict(dy=360)),
        ("clique direito", "click", dict(button="right")),
        ("próxima aba", "press", dict(keys=("control", "tab"))),
        # Hindi
        ("नीचे स्क्रॉल करो", "scroll", dict(dy=360)),
        ("क्लिक करो", "click", dict(button="left", count=1)),
        ("डबल क्लिक करें", "click", dict(count=2)),
        # Chinese
        ("向下滚动", "scroll", dict(dy=360)),
        ("向上滚动", "scroll", dict(dy=-360)),
        ("双击", "click", dict(count=2)),
        ("右键点击", "click", dict(button="right")),
        ("放大", "press", dict(keys=("cmd", "="))),
        # Japanese
        ("下にスクロール", "scroll", dict(dy=360)),
        ("ダブルクリック", "click", dict(count=2)),
        ("次のタブ", "press", dict(keys=("control", "tab"))),
        # Korean
        ("아래로 스크롤", "scroll", dict(dy=360)),
        ("더블클릭", "click", dict(count=2)),
        ("이전 탭", "press", dict(keys=("control", "shift", "tab"))),
        # Russian
        ("прокрути вниз", "scroll", dict(dy=360)),
        ("двойной клик", "click", dict(count=2)),
        ("предыдущая вкладка", "press", dict(keys=("control", "shift", "tab"))),
        # Arabic
        ("مرر للأسفل", "scroll", dict(dy=360)),
        ("نقر مزدوج", "click", dict(count=2)),
        ("التبويب التالي", "press", dict(keys=("control", "tab"))),
    ],
)
def test_localized_instant_phrases_map_to_the_same_intents(text, kind, expected):
    intent = instant.match(text, platform="macos", app="Safari")
    assert intent is not None and intent.kind == kind, text
    for field, value in expected.items():
        assert getattr(intent, field) == value, (text, field)


@pytest.mark.parametrize(
    "text, kind, field, value",
    [
        ("escribe hola mundo", "type", "text", "hola mundo"),
        ("abre notas", "open", "text", "notas"),
        ("écris bonjour", "type", "text", "bonjour"),
        ("ouvre Safari", "open", "text", "Safari"),
        ("schreibe hallo", "type", "text", "hallo"),
        ("öffne Kalender", "open", "text", "Kalender"),
        ("digite olá", "type", "text", "olá"),
        ("abra calculadora", "open", "text", "calculadora"),
        ("लिखो नमस्ते", "type", "text", "नमस्ते"),
        ("打开 Safari", "open", "text", "Safari"),
        ("输入 hello", "type", "text", "hello"),
        ("напиши привет", "type", "text", "привет"),
        ("открой Safari", "open", "text", "Safari"),
        ("اكتب مرحبا", "type", "text", "مرحبا"),
        ("افتح Safari", "open", "text", "Safari"),
    ],
)
def test_localized_verb_prefixes_canonicalize_to_type_and_open(text, kind, field, value):
    intent = instant.match(text, platform="macos", app="Safari")
    assert intent is not None and intent.kind == kind, text
    assert getattr(intent, field) == value, text


def test_localized_shortcuts_are_not_shadowed_by_generic_prefixes():
    # "abre una nueva pestana" is a shortcut phrase, not "open una nueva pestana".
    intent = instant.match("abre una nueva pestana", platform="macos", app="Safari")
    assert intent is not None and intent.kind == "press" and intent.keys == ("cmd", "t")
    intent = instant.match("Abre la barra de búsqueda", platform="windows", app="chrome.exe")
    assert intent is not None and intent.kind == "press" and intent.keys == ("control", "f")


def test_localized_commands_plan_to_the_same_lines_as_english():
    assert instant.plan(instant.match("向下滚动", platform="macos"), 640, 400) == instant.plan(
        instant.match("scroll down", platform="macos"), 640, 400
    )
    assert instant.plan(instant.match("escribe hola", platform="macos"), 640, 400) == ['type "hola"']


def test_unknown_localized_text_still_goes_to_the_model():
    assert instant.match("abre el correo y responde a Ana", platform="macos", app="Safari") is None
    assert instant.match("haz una búsqueda en internet", platform="macos", app="Safari") is None


# ------------------------------------------------------------------ config
def test_config_language_is_normalized(tmp_path):
    path = tmp_path / "voxclick.toml"
    path.write_text('language = "pt-BR"\n', encoding="utf-8")
    assert load_config(path).language == "pt"


def test_config_language_auto_is_empty(tmp_path):
    path = tmp_path / "voxclick.toml"
    path.write_text('language = "auto"\n', encoding="utf-8")
    assert load_config(path).language == ""


def test_config_language_invalid_is_rejected(tmp_path):
    path = tmp_path / "voxclick.toml"
    path.write_text('language = "english please"\n', encoding="utf-8")
    with pytest.raises(ConfigError, match="language"):
        load_config(path)


def test_language_hint_names_the_language():
    assert _language_hint("") == ""
    assert "Spanish" in _language_hint("es")
    assert "Portuguese" in _language_hint("pt-BR")


# ------------------------------------------------------------------ session
@asynccontextmanager
async def language_client(language, mode="background"):
    config = Config(provider="openai:gpt-6-luna", decider="openai:gpt-6-luna", stt="fake:search")
    hub = Hub(config)
    with socket_dir() as tmp:
        async with ws_connection(hub.websocket, tmp + "/ws") as ws:
            await send(
                ws,
                "session.create",
                mode=mode,
                modes=["dry-run", "background", "drive"],
                drive_consent=True,
                language=language,
                displays=[dict(id=7, width_pt=64, height_pt=48, scale=2, origin=[100, 50])],
            )
            await until(ws, "computer.label.updated", label="Listening")
            await ws.send(frame())
            await send(ws, "media.frame.meta", seq=17, display=7)
            s = next(iter(hub.sessions))
            await s.ring.wait_first()
            yield ws, s


def test_session_language_and_localized_command_without_a_model(monkeypatch):
    as_brain_host(monkeypatch, "macos")
    NoNetwork(monkeypatch)

    async def run():
        async with language_client("es") as (ws, s):
            assert s.language == "es"
            await send(ws, "client.state", held=[], frontmost_app="Safari")
            await send(ws, "input.text.append", text="desplázate hacia abajo")
            started = await until(ws, "computer.safety.started")
            finished = await until(ws, "computer.safety.finished", cmd_id=started["cmd_id"])
            assert finished["outcome"] == "allow"
            c = (await until(ws, "computer.commands"))["cmds"][0]
            assert c["line"].startswith("scroll "), c["line"]
            await ack(ws, c)
            assert (await until(ws, "task.updated", state="done"))["title"] == "desplázate hacia abajo"
            await asyncio.wait_for(s.job, 1)

    asyncio.run(run())


def test_session_rejects_unknown_language():
    from voxclick.audio.stt import normalize_language

    with pytest.raises(ValueError):
        normalize_language("not a language")
