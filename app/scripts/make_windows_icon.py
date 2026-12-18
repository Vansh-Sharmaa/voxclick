#!/usr/bin/env python3
"""Generate VoxClick's monochrome Windows app icon (VoxClick.ico).

Usage: python app/scripts/make_windows_icon.py [output.ico]

The geometry matches AppIconKind.Mark in clients/windows-gui/src/AppIcons.cs
and the palette comes from ThemePalette.Dark. Requires Pillow.
"""
from __future__ import annotations

import io
import struct
import sys
from pathlib import Path

from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parents[2]
DEFAULT_OUTPUT = ROOT / "clients" / "windows-gui" / "Assets" / "VoxClick.ico"

ICON_SIZES = (16, 20, 24, 32, 40, 48, 64, 128, 256)

# Monochrome palette values mirrored from ThemePalette.Dark.
TILE_TOP = (26, 26, 29, 255)      # SurfaceRaised #1A1A1D
TILE_BOTTOM = (12, 12, 14, 255)   # SurfaceSunken #0C0C0E
TILE_BORDER = (58, 58, 64, 255)   # BorderStrong #3A3A40
MARK_INK = (250, 250, 250, 255)   # TextPrimary #FAFAFA


def _draw_mark(
    draw: ImageDraw.ImageDraw,
    origin_x: float,
    origin_y: float,
    scale: float,
    ink: tuple[int, int, int, int],
    stroke_units: float,
    dot_radius_units: float,
) -> None:
    lift = 1.9

    def point(x: float, y: float) -> tuple[float, float]:
        return (origin_x + x * scale, origin_y + (y - lift) * scale)

    points = [point(5.5, 5.5), point(12, 18.2), point(18.5, 5.5)]
    width = max(1, int(round(stroke_units * scale)))
    draw.line(points, fill=ink, width=width, joint="curve")
    radius = width / 2
    for x, y in (points[0], points[-1]):
        draw.ellipse([x - radius, y - radius, x + radius, y + radius], fill=ink)

    center = point(12, 21.1)
    dot_radius = dot_radius_units * scale
    draw.ellipse(
        [
            center[0] - dot_radius,
            center[1] - dot_radius,
            center[0] + dot_radius,
            center[1] + dot_radius,
        ],
        fill=ink,
    )


def _render_icon(size: int) -> Image.Image:
    supersample = 8
    canvas_size = size * supersample
    s = canvas_size

    tile = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    tile_draw = ImageDraw.Draw(tile)
    for y in range(s):
        t = y / max(1, s - 1)
        tile_draw.line(
            [(0, y), (s, y)],
            fill=(
                int(TILE_TOP[0] * (1 - t) + TILE_BOTTOM[0] * t),
                int(TILE_TOP[1] * (1 - t) + TILE_BOTTOM[1] * t),
                int(TILE_TOP[2] * (1 - t) + TILE_BOTTOM[2] * t),
                255,
            ),
        )

    inset = s * 0.055
    box = [inset, inset, s - inset, s - inset]
    radius = (s - 2 * inset) * 0.225

    mask = Image.new("L", (s, s), 0)
    ImageDraw.Draw(mask).rounded_rectangle(box, radius=radius, fill=255)

    icon = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    icon.paste(tile, (0, 0), mask)

    draw = ImageDraw.Draw(icon)
    border_width = max(1, int(round(s * 0.008)))
    draw.rounded_rectangle(box, radius=radius, outline=TILE_BORDER, width=border_width)

    if size >= 64:
        view_scale, stroke, dot = 0.66, 2.2, 1.35
    elif size >= 32:
        view_scale, stroke, dot = 0.67, 2.45, 1.4
    elif size >= 24:
        view_scale, stroke, dot = 0.69, 2.7, 1.55
    else:
        view_scale, stroke, dot = 0.72, 2.9, 1.7

    view = s * view_scale
    unit = view / 24.0
    origin = (s - 24.0 * unit) / 2.0
    _draw_mark(draw, origin, origin, unit, MARK_INK, stroke, dot)

    return icon.resize((size, size), Image.Resampling.LANCZOS)


def _dib_frame(image: Image.Image) -> bytes:
    width, height = image.size
    rgba = image.convert("RGBA")
    bgra = rgba.tobytes("raw", "BGRA")
    alpha = rgba.getchannel("A").tobytes()

    xor_rows = b"".join(
        bgra[y * width * 4 : (y + 1) * width * 4]
        for y in range(height - 1, -1, -1)
    )

    mask_stride = ((width + 31) // 32) * 4
    mask = bytearray()
    for y in range(height - 1, -1, -1):
        row = bytearray(mask_stride)
        for x in range(width):
            if alpha[y * width + x] < 128:
                row[x // 8] |= 0x80 >> (x % 8)
        mask.extend(row)

    header = struct.pack(
        "<IiiHHIIiiII",
        40,
        width,
        height * 2,
        1,
        32,
        0,
        len(xor_rows) + len(mask),
        0,
        0,
        0,
        0,
    )
    return header + xor_rows + bytes(mask)


def _png_frame(image: Image.Image) -> bytes:
    buffer = io.BytesIO()
    image.save(buffer, format="PNG", optimize=True)
    return buffer.getvalue()


def build_ico() -> bytes:
    frames: list[tuple[int, bytes]] = []
    for size in ICON_SIZES:
        image = _render_icon(size)
        data = _png_frame(image) if size >= 256 else _dib_frame(image)
        frames.append((size, data))

    output = io.BytesIO()
    output.write(struct.pack("<HHH", 0, 1, len(frames)))
    offset = 6 + 16 * len(frames)
    for size, data in frames:
        output.write(
            struct.pack(
                "<BBBBHHII",
                0 if size >= 256 else size,
                0 if size >= 256 else size,
                0,
                0,
                1,
                32,
                len(data),
                offset,
            )
        )
        offset += len(data)
    for _, data in frames:
        output.write(data)
    return output.getvalue()


def main() -> int:
    output = Path(sys.argv[1]) if len(sys.argv) > 1 else DEFAULT_OUTPUT
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_bytes(build_ico())
    print(f"wrote {output}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
