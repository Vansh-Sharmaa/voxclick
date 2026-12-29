"""One-frame webcam vision (OpenUltron-style).

Captures exactly one camera frame when the user asks about themselves or the
room, encodes it as JPEG in memory, and never writes it to disk. Frames go to
the already-running session as a normal ``media.frame`` binary message followed
by ``input.text``, so the same safety gate, privacy rules and redaction apply.
"""

from __future__ import annotations

import asyncio
import base64
import json
import re
import time

from .types import Frame


class WebcamError(RuntimeError):
    """No camera, or no readable frame."""


def grab(index: int = 0, *, width: int = 960, mirror: bool = True) -> Frame:
    """Read one frame and return a :class:`Frame`; never saved to disk."""
    try:
        import cv2
    except ImportError as exc:
        raise WebcamError("OpenCV is not installed (pip install opencv-python-headless)") from exc

    cap = cv2.VideoCapture(index)
    if not cap.isOpened():
        raise WebcamError("no camera available")
    try:
        if width > 0:
            cap.set(cv2.CAP_PROP_FRAME_WIDTH, float(width))
        ok, bgr = cap.read()
    finally:
        cap.release()
    if not ok or bgr is None or bgr.size == 0:
        raise WebcamError("camera returned no frame")
    if mirror:
        bgr = cv2.flip(bgr, 1)
    ok, encoded = cv2.imencode(".jpg", bgr, [int(cv2.IMWRITE_JPEG_QUALITY), 82])
    if not ok:
        raise WebcamError("could not encode camera frame")
    height, w = bgr.shape[:2]
    return Frame(
        jpeg=encoded.tobytes(),
        width=int(w),
        height=int(height),
        t=time.time(),
        seq=0,
        changed=True,
    )


def snapshot_data_url(index: int = 0, *, width: int = 960) -> str:
    """In-memory JPEG data URL for diagnostics (never written to disk)."""
    frame = grab(index, width=width)
    return "data:image/jpeg;base64," + base64.b64encode(frame.jpeg).decode("ascii")


def health(index: int = 0) -> dict:
    try:
        frame = grab(index, width=640)
        return {"ok": True, "width": frame.width, "height": frame.height, "bytes": len(frame.jpeg)}
    except WebcamError as exc:
        return {"ok": False, "error": str(exc)}


_WEBCAM_QUESTION = re.compile(
    r"\b(?:look at me|what do i look|can you see me|see my face|show (?:me )?my face|"
    r"webcam|camera|in the camera|on camera|how do i look|my webcam)\b",
    re.I,
)


def is_webcam_question(text: str) -> bool:
    return bool(_WEBCAM_QUESTION.search(text or ""))


async def ask(url: str, text: str, *, index: int = 0, timeout_s: float = 20.0) -> dict:
    """Send one webcam frame then `text` to the brain at `url` over WebSocket."""
    import websockets

    frame = grab(index)
    async with websockets.connect(url, open_timeout=min(5.0, timeout_s)) as ws:
        async with asyncio.timeout(timeout_s):
            hello = json.loads(await ws.recv())
        # One in-memory frame, attached to the next plan turn and never saved.
        await ws.send(json.dumps({"type": "webcam.frame", "jpeg": base64.b64encode(frame.jpeg).decode("ascii")}))
        await ws.send(json.dumps({"type": "input.text.append", "data": {"text": text}}))
        events: list[dict] = []
        try:
            async with asyncio.timeout(timeout_s):
                while True:
                    raw = await ws.recv()
                    if isinstance(raw, bytes):
                        continue
                    try:
                        event = json.loads(raw)
                    except ValueError:
                        continue
                    events.append({"type": event.get("type"), "data": event.get("data")})
                    if event.get("type") in ("task", "say", "error", "stopped") and len(events) >= 2:
                        break
        except TimeoutError:
            pass
        return {"hello": hello.get("type"), "frame": [frame.width, frame.height], "events": events}
