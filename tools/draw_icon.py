"""Draws the icon of the Windows app: python tools/draw_icon.py (needs Pillow).

The A follows Mulish Black (SIL Open Font License 1.1); the two gaps are like those in the ELLE logo.
"""

from __future__ import annotations

import io
import struct
from pathlib import Path

from PIL import Image, ImageDraw

TARGET = Path(__file__).parent.parent / "apps/windows/App/Icon"
INSTALLER = Path(__file__).parent.parent / "apps/windows/Installer/Images"
BACKGROUND, LETTER = "#FFD0FD", "#2B2748"
SIZE = 256  # Units of the drawing.
SIZES = [16, 20, 24, 28, 32, 40, 48, 64, 96, 128, 256]


def letter(height: float, gap: float) -> list[list[tuple[float, float]]]:
    """The two parts of the A: the right leg, and the left leg with the bar."""
    scale = height / 705
    gap /= scale

    def left_of_gap(y: float) -> float:
        return 604.8 - 0.4229 * y - gap

    # Where the gap meets the outer edge of the left leg and the edge of the opening.
    outer = (604.8 - gap + 22) / (0.4681 + 0.4229)
    inner = (604.8 - gap - 166) / (0.4194 + 0.4229)
    right_leg = [(308, 705), (458, 705), (790, 0), (605, 0), (543, 143)]
    left_leg = [
        (-22, 0),
        (left_of_gap(outer), outer),
        (left_of_gap(inner), inner),
        (284.7, 283),
        (left_of_gap(283), 283),
        (left_of_gap(143), 143),
        (224.9, 143),
        (163, 0),
    ]
    middle = SIZE / 2
    return [
        [(middle + (x - 384) * scale, middle + height / 2 - y * scale) for x, y in part]
        for part in (right_leg, left_leg)
    ]


def shape(size: int) -> tuple[float, float]:
    """Small icons get a larger letter and a wider gap, which would otherwise disappear."""
    return (178, 20) if size <= 20 else (172, 17) if size <= 28 else (158, 15)


def draw(size: int) -> Image.Image:
    scale = max(8, 1024 // size)
    unit = size * scale / SIZE
    image = Image.new("RGBA", (size * scale,) * 2, BACKGROUND + "00")
    canvas = ImageDraw.Draw(image)
    margin = 0 if size <= 28 else 4 * unit
    end = size * scale - margin - 1
    canvas.rounded_rectangle((margin, margin, end, end), 44 * unit, BACKGROUND)
    for part in letter(*shape(size)):
        canvas.polygon([(x * unit, y * unit) for x, y in part], LETTER)
    return image.resize((size, size), Image.Resampling.BOX)


def frame(image: Image.Image) -> bytes:
    """Windows reads small images as bitmaps everywhere; the largest is a PNG to save space."""
    data = io.BytesIO()
    if image.width == 256:
        image.save(data, "PNG", optimize=True)
        return data.getvalue()
    image.save(data, "ICO", sizes=[image.size], bitmap_format="bmp")
    return data.getvalue()[22:]


def write_icon(path: Path) -> None:
    frames = [frame(draw(size)) for size in SIZES]
    offset = 6 + 16 * len(frames)
    header = struct.pack("<HHH", 0, 1, len(frames))
    for size, data in zip(SIZES, frames):
        header += struct.pack("<BBBBHHII", size % 256, size % 256, 0, 0, 1, 32, len(data), offset)
        offset += len(data)
    path.write_bytes(header + b"".join(frames))


def write_svg(path: Path) -> None:
    parts = "".join(
        "M" + "L".join(f"{x:.1f} {y:.1f}" for x, y in part) + "Z" for part in letter(*shape(SIZE))
    )
    text = (
        f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {SIZE} {SIZE}">\n'
        f'  <rect x="4" y="4" width="248" height="248" rx="44" fill="{BACKGROUND}"/>\n'
        f'  <path fill="{LETTER}" d="{parts}"/>\n</svg>\n'
    )
    path.write_bytes(text.encode())


def write_installer_images(folder: Path) -> None:
    """The icon for the corner of each page, and the picture beside the text of the last page."""
    folder.mkdir(exist_ok=True)
    corner = Image.new("RGBA", (SIZE, SIZE), BACKGROUND + "00")
    corner.paste(draw(176), ((SIZE - 176) // 2, (SIZE - 176) // 2))
    corner.save(folder / "small.png", optimize=True)
    picture = Image.new("RGB", (656, 1256), "#FBEEF5")
    icon = draw(360)
    picture.paste(icon, ((656 - 360) // 2, (1256 - 360) // 2), icon)
    picture.save(folder / "finished.png", optimize=True)


if __name__ == "__main__":
    TARGET.mkdir(exist_ok=True)
    write_icon(TARGET / "automaatkorrektor.ico")
    write_svg(TARGET / "automaatkorrektor.svg")
    write_installer_images(INSTALLER)
