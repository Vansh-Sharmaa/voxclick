from __future__ import annotations

import asyncio
import urllib.request

from voxclick import explain3d
from voxclick.config import Config
from voxclick.explain3d_hybrid import (
    MODE_MANIM,
    MODE_STAGE,
    MODE_THREEJS,
    choose_stage_mode,
    parse_manim_response,
    parse_threejs_response,
    validate_manim_code,
    validate_threejs_code,
)
from voxclick.lesson_runner import LessonRunner


def test_choose_stage_mode_automatic(tmp_path, monkeypatch):
    monkeypatch.delenv("VOXCLICK_BLACKOUT", raising=False)
    cfg = Config(data_dir=str(tmp_path), provider="openai:gpt-4o")

    assert choose_stage_mode("explain binary search tree", cfg=cfg).mode == MODE_THREEJS
    assert choose_stage_mode("visualize quicksort algorithm", cfg=cfg).mode == MODE_THREEJS
    assert choose_stage_mode("how does gravity work?", cfg=cfg).mode == MODE_STAGE
    assert choose_stage_mode("explain binary search tree", cfg=cfg, has_worked_lesson=True).mode == MODE_STAGE

    # Blackout / local forces fast offline stage
    monkeypatch.setenv("VOXCLICK_BLACKOUT", "1")
    assert choose_stage_mode("explain binary search tree", cfg=cfg).mode == MODE_STAGE


def test_validate_and_parse_threejs_code():
    good_json = (
        '{"title": "Binary Tree", "say": "Here is a binary tree.", '
        '"code": "const g = new THREE.SphereGeometry(0.4); scene.add(new THREE.Mesh(g));"}'
    )
    parsed = parse_threejs_response(good_json)
    assert parsed is not None
    assert parsed["title"] == "Binary Tree"
    assert "THREE.SphereGeometry" in parsed["code"]

    # Rejects unsafe or broken code
    assert validate_threejs_code("fetch('http://evil.com'); new THREE.BoxGeometry()") is False
    assert validate_threejs_code("eval('alert(1)'); new THREE.BoxGeometry()") is False
    assert validate_threejs_code("const g = new THREE.BoxGeometry(((") is False
    assert validate_threejs_code("console.log('no threejs')") is False


def test_threejs_server_endpoint_and_fallback(tmp_path):
    token = explain3d.new_lesson("Test 3D")
    try:
        explain3d.set_threejs_code("const g = new THREE.BoxGeometry();", title="Box", say="A box.", token=token)
        st = explain3d.state_dict(explain3d.get_state(token))
        assert st["threejs_code"] == "const g = new THREE.BoxGeometry();"
        assert st["threejs_say"] == "A box."

        url = explain3d.threejs_url(token)
        with urllib.request.urlopen(url, timeout=2) as resp:
            assert resp.status == 200
            html = resp.read().decode("utf-8")
            assert "fallbackToFastStage" in html
    finally:
        explain3d.close_lesson(token)


def test_lesson_runner_threejs_falls_back_to_fast_stage(tmp_path, monkeypatch):
    monkeypatch.delenv("VOXCLICK_BLACKOUT", raising=False)
    events: list[tuple[str, dict]] = []

    async def emit(kind: str, **fields):
        events.append((kind, fields))

    class FakeProvider:
        async def stream(self, messages, max_tokens=1000):
            sys_msg = messages[0].content
            if "THREE.js" in sys_msg or "Three.js" in sys_msg:
                # Return invalid Three.js to trigger automatic fallback
                yield "not valid json"
            else:
                yield "TITLE Binary Tree\n"
                yield "ADD sphere root at=0,1\n"
                yield "A binary tree starts with a root node.\n"

    cfg = Config(data_dir=str(tmp_path), provider="openai:gpt-4o")
    runner = LessonRunner(emit, cfg, provider_factory=lambda *_: FakeProvider())

    async def run():
        await runner.teach("explain binary search tree")
        await asyncio.sleep(0.25)
        await runner.stop(close=True)

    asyncio.run(run())
    urls = [f.get("url", "") for k, f in events if k == "explain3d.open"]
    assert any("threejs.html" in u for u in urls)
    assert any("lesson.html" in u for u in urls)


def test_manim_mode_validation_and_fallback(tmp_path, monkeypatch):
    monkeypatch.delenv("VOXCLICK_BLACKOUT", raising=False)
    cfg = Config(data_dir=str(tmp_path), provider="openai:gpt-4o", animation_mode="manim")
    assert choose_stage_mode("explain quicksort", cfg=cfg).mode == MODE_MANIM

    cfg_fast = Config(data_dir=str(tmp_path), provider="openai:gpt-4o", animation_mode="fast")
    assert choose_stage_mode("explain quicksort", cfg=cfg_fast).mode == MODE_STAGE

    good_manim = (
        '{"title": "QuickSort", "say": "QuickSort partitions the array.", '
        '"code": "from manim import *\\nclass VoxClickLesson(Scene):\\n    def construct(self):\\n        self.play(Create(Square()))"}'
    )
    parsed = parse_manim_response(good_manim)
    assert parsed is not None
    assert parsed["title"] == "QuickSort"

    assert validate_manim_code("import os\nos.system('calc')\nclass VoxClickLesson(Scene):\n def construct(self): pass") is False
    assert validate_manim_code("print('no scene')") is False

    token = explain3d.new_lesson("Manim Test")
    try:
        url = explain3d.manim_url(token)
        with urllib.request.urlopen(url, timeout=2) as resp:
            assert resp.status == 200
            assert "Rendering Manim Video" in resp.read().decode("utf-8")
    finally:
        explain3d.close_lesson(token)


def test_manim_topic_cache_hit(tmp_path):
    from voxclick.explain3d_hybrid import get_cached_manim_video, store_cached_manim_video

    cache_dir = tmp_path / "manim_cache"
    src_mp4 = tmp_path / "sample.mp4"
    src_mp4.write_bytes(b"fake-mp4-bytes")

    stored = store_cached_manim_video(
        "Explain QuickSort",
        src_mp4,
        cache_dir,
        title="QuickSort",
        say="QuickSort partitions around a pivot.",
    )
    assert stored.is_file()

    hit = get_cached_manim_video("  explain   quicksort ", cache_dir)
    assert hit is not None
    assert hit["title"] == "QuickSort"
    assert "pivot" in hit["say"]
    assert get_cached_manim_video("unknown topic", cache_dir) is None


def test_manim_3b1b_style_and_3d_scene():
    from voxclick.explain3d_hybrid import MANIM_SYSTEM_PROMPT

    assert "3Blue1Brown" in MANIM_SYSTEM_PROMPT
    assert "ReplacementTransform" in MANIM_SYSTEM_PROMPT
    assert "Circumscribe" in MANIM_SYSTEM_PROMPT
    assert validate_manim_code(
        "from manim import *\nclass VoxClickLesson(ThreeDScene):\n    def construct(self):\n        self.play(Create(Sphere()))"
    ) is True
