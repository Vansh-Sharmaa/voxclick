"""Region crop + reference image: session.create validation and one-shot
attachment to the next planned task's first turn."""

import asyncio
import base64
import json
from io import BytesIO
from types import SimpleNamespace

import pytest
from PIL import Image

from freefall.config import Config
from freefall.server.session import Session, decode_reference_image, region_crop
from freefall.types import Frame


def jpeg_bytes(w=128, h=96, color="white") -> bytes:
    buf = BytesIO()
    Image.new("RGB", (w, h), color).save(buf, "JPEG")
    return buf.getvalue()


def frame(w=128, h=96) -> Frame:
    return Frame(jpeg=jpeg_bytes(w, h), width=w, height=h, t=0.5)


class FakeWS:
    async def send(self, msg):
        pass


def new_session() -> Session:
    return Session(Config(provider="fake:demo", decider="fake", stt="fake:search"), FakeWS())


def create_data(**extra):
    data = {
        "client": "test",
        "displays": [{"id": 1, "width_pt": 128, "height_pt": 96, "scale": 1, "origin": [0, 0]}],
        "modes": ["dry-run"],
        "mode": "dry-run",
    }
    data.update(extra)
    return data


# ------------------------------------------------------------------ crops
def test_region_crop_zooms_and_clips_to_the_frame():
    crop = region_crop(frame(), [10, 20, 40, 30])
    assert crop is not None
    assert (crop.width, crop.height) == (160, 120)  # 40x30 at 4x
    assert "selected region (10, 20, 50, 50)" in crop.label
    assert "4.0x zoom" in crop.label


def test_region_crop_clips_partly_outside_the_frame():
    crop = region_crop(frame(), [100, 80, 50, 50])
    assert crop is not None
    assert "selected region (100, 80, 128, 96)" in crop.label


def test_region_crop_outside_the_frame_is_none():
    assert region_crop(frame(), [500, 500, 10, 10]) is None


def test_region_maps_from_display_points_to_downscaled_frame_pixels():
    from freefall.server.session import region_in_frame

    displays = {1: {"id": 1, "width_pt": 2560, "height_pt": 1440, "scale": 1, "origin": [0, 0]}}
    f = Frame(jpeg=jpeg_bytes(1920, 1080), width=1920, height=1080, t=0.5, meta={"display": 1})
    mapped = region_in_frame(f, [256, 144, 512, 288], displays)
    assert mapped == pytest.approx([192, 108, 384, 216])


def test_region_maps_into_a_private_mode_crop():
    from freefall.server.session import region_in_frame

    displays = {1: {"id": 1, "width_pt": 1920, "height_pt": 1080, "scale": 1, "origin": [0, 0]}}
    # Private-mode frame: crop [100, 50, 800, 600] global points shown at 1600x1200.
    f = Frame(
        jpeg=jpeg_bytes(1600, 1200),
        width=1600,
        height=1200,
        t=0.5,
        meta={"display": 1, "region": [100, 50, 800, 600]},
    )
    mapped = region_in_frame(f, [200, 150, 400, 300], displays)
    assert mapped == pytest.approx([200, 200, 800, 600])


# ------------------------------------------------------------------ decode
def test_decode_reference_image_accepts_plain_and_data_url():
    raw = jpeg_bytes(64, 48)
    plain = decode_reference_image(base64.b64encode(raw).decode("ascii"), 0.1)
    assert (plain.width, plain.height) == (64, 48)
    assert plain.label == "the user's reference image"
    url = decode_reference_image("data:image/jpeg;base64," + base64.b64encode(raw).decode("ascii"), 0.1)
    assert (url.width, url.height) == (64, 48)


def test_decode_reference_image_converts_png_to_jpeg():
    buf = BytesIO()
    Image.new("RGB", (32, 24), "red").save(buf, "PNG")
    out = decode_reference_image(base64.b64encode(buf.getvalue()).decode("ascii"), 0.1)
    assert (out.width, out.height) == (32, 24)
    assert out.mime == "image/jpeg"


@pytest.mark.parametrize("value", [123, "", "not base64!!", base64.b64encode(b"not an image").decode("ascii")])
def test_decode_reference_image_rejects_garbage(value):
    with pytest.raises(ValueError, match="reference_image"):
        decode_reference_image(value, 0.1)


# ------------------------------------------------------------------ session.create
def test_session_create_accepts_region_and_reference_image():
    async def run():
        s = new_session()
        raw = base64.b64encode(jpeg_bytes(64, 48)).decode("ascii")
        await s.create(create_data(region=[4, 6, 80, 60], reference_image="data:image/jpeg;base64," + raw))
        assert s.region == [4.0, 6.0, 80.0, 60.0]
        assert s.reference_image is not None and (s.reference_image.width, s.reference_image.height) == (64, 48)

    asyncio.run(run())


@pytest.mark.parametrize(
    "region",
    [[1, 2, 3], [1, 2, 3, 4, 5], [-1, 0, 10, 10], [0, 0, 0, 10], [0, 0, 10, -2], "1,2,3,4", [1, 2, 3, True]],
)
def test_session_create_rejects_bad_region(region):
    async def run():
        with pytest.raises(ValueError, match="region"):
            await new_session().create(create_data(region=region))

    asyncio.run(run())


def test_session_create_rejects_non_finite_region():
    async def run():
        with pytest.raises(ValueError, match="region"):
            await new_session().create(create_data(region=[0, 0, float("nan"), 10]))

    asyncio.run(run())


def test_session_create_rejects_bad_reference_image():
    async def run():
        with pytest.raises(ValueError, match="reference_image"):
            await new_session().create(create_data(reference_image="not an image"))

    asyncio.run(run())


# ------------------------------------------------------------------ one-shot attach
def test_context_images_attach_once_and_clear():
    s = new_session()
    s.ring.push(frame(), seq=1)
    s.region = [10, 20, 40, 30]
    s.reference_image = decode_reference_image(base64.b64encode(jpeg_bytes(32, 24)).decode("ascii"), 0.1)
    b = SimpleNamespace(extra_images=[])
    s.attach_context_images(b)
    assert [f.label for f in b.extra_images] == [
        "the user's reference image",
        "the selected region (10, 20, 50, 50) at 4.0x zoom",
    ]
    assert s.region is None and s.reference_image is None
    b2 = SimpleNamespace(extra_images=[])
    s.attach_context_images(b2)
    assert b2.extra_images == []


def test_context_images_without_region_or_reference_add_nothing():
    s = new_session()
    b = SimpleNamespace(extra_images=[])
    s.attach_context_images(b)
    assert b.extra_images == []


# ------------------------------------------------------------------ input.text.append
def test_input_text_append_sets_one_shot_context_before_start():
    s = new_session()
    seen = []

    async def fake_start(text, **kwargs):
        seen.append((text, s.region, s.reference_image))

    s.start = fake_start
    raw = base64.b64encode(jpeg_bytes(32, 24)).decode("ascii")
    message = {
        "type": "input.text.append",
        "data": {"text": "do the thing", "region": [1, 2, 30, 40], "reference_image": "data:image/jpeg;base64," + raw},
    }
    asyncio.run(s.receive(json.dumps(message)))
    assert len(seen) == 1
    text, region, reference = seen[0]
    assert text == "do the thing"
    assert region == [1.0, 2.0, 30.0, 40.0]
    assert reference is not None and (reference.width, reference.height) == (32, 24)


def test_input_text_append_rejects_bad_region_without_changing_context():
    s = new_session()
    s.region = [1.0, 2.0, 3.0, 4.0]
    message = {"type": "input.text.append", "data": {"text": "hi", "region": [0, 0, 0, 10]}}
    with pytest.raises(ValueError, match="region"):
        asyncio.run(s.receive(json.dumps(message)))
    assert s.region == [1.0, 2.0, 3.0, 4.0]


def test_input_text_append_null_clears_context():
    s = new_session()
    s.region = [1.0, 2.0, 3.0, 4.0]
    seen = []

    async def fake_start(text, **kwargs):
        seen.append((s.region, s.reference_image))

    s.start = fake_start
    message = {"type": "input.text.append", "data": {"text": "hi", "region": None, "reference_image": None}}
    asyncio.run(s.receive(json.dumps(message)))
    assert seen == [(None, None)]
