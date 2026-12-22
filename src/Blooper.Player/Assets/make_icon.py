"""Draws Blooper's icon (a loop arrow around a waveform) into blooper.ico and blooper.png.

Run with Blooper's Python (Pillow): python make_icon.py  (writes next to this script)
Small sizes (16-32 px) get a simpler drawing: the ring and its arrow, thicker, no waveform.
"""
import math
import os

from PIL import Image, ImageDraw

HERE = os.path.dirname(os.path.abspath(__file__))
TOP, BOTTOM = (0x4C, 0x8D, 0xF0), (0x5B, 0x3F, 0xD1)  # the player's accent blue into violet
WHITE = (255, 255, 255, 255)


def background(size):
    """A rounded square with a vertical gradient."""
    grad = Image.new("RGBA", (size, size))
    px = grad.load()
    for y in range(size):
        t = y / (size - 1)
        c = tuple(round(a + (b - a) * t) for a, b in zip(TOP, BOTTOM))
        for x in range(size):
            px[x, y] = c + (255,)
    mask = Image.new("L", (size, size), 0)
    ImageDraw.Draw(mask).rounded_rectangle((0, 0, size - 1, size - 1), radius=size * 0.22, fill=255)
    out = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    out.paste(grad, (0, 0), mask)
    return out


def loop(draw, size, width, gap_deg=50):
    """A ring open at the top right, with an arrowhead where it ends: playing round and round."""
    c = size / 2
    r = size * 0.33
    start, end = -90 + gap_deg / 2, 270 - gap_deg / 2  # PIL: 0 deg = 3 o'clock, clockwise
    box = (c - r, c - r, c + r, c + r)
    draw.arc(box, start=start + 8, end=end, fill=WHITE, width=round(width))
    # round cap at the tail
    a = math.radians(start + 8)
    tx, ty = c + (r - width / 2) * math.cos(a), c + (r - width / 2) * math.sin(a)
    draw.ellipse((tx - width / 2, ty - width / 2, tx + width / 2, ty + width / 2), fill=WHITE)
    # the arrowhead at the end, pointing on round the ring (clockwise)
    a = math.radians(end)
    mid = r - width / 2
    px, py = c + mid * math.cos(a), c + mid * math.sin(a)
    tangent = (-math.sin(a), math.cos(a))  # clockwise direction
    normal = (math.cos(a), math.sin(a))
    head = width * 1.9
    tip = (px + tangent[0] * head * 1.1, py + tangent[1] * head * 1.1)
    left = (px + normal[0] * head, py + normal[1] * head)
    right = (px - normal[0] * head, py - normal[1] * head)
    draw.polygon([tip, left, right], fill=WHITE)


def waveform(draw, size):
    """Five rounded bars in the ring's middle, a sound's envelope."""
    c = size / 2
    heights = [0.22, 0.42, 0.62, 0.42, 0.22]
    bar = size * 0.045
    step = size * 0.075
    for i, h in enumerate(heights):
        x = c + (i - 2) * step
        half = size * 0.36 * h / 2
        draw.rounded_rectangle((x - bar / 2, c - half, x + bar / 2, c + half), radius=bar / 2, fill=WHITE)


def icon(size):
    big = 1024
    img = background(big)
    draw = ImageDraw.Draw(img)
    if size <= 32:
        loop(draw, big, width=big * 0.11, gap_deg=60)
    else:
        loop(draw, big, width=big * 0.065)
        waveform(draw, big)
    return img.resize((size, size), Image.LANCZOS)


if __name__ == "__main__":
    sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
    frames = [icon(s) for s in sizes]
    frames[-1].save(os.path.join(HERE, "blooper.ico"), sizes=[(s, s) for s in sizes],
                    append_images=frames[:-1])
    icon(512).save(os.path.join(HERE, "blooper.png"))
    # a preview of every size side by side
    sheet = Image.new("RGBA", (sum(sizes) + 10 * len(sizes) + 10, 276), (40, 43, 50, 255))
    x = 10
    for s, f in zip(sizes, frames):
        sheet.paste(f, (x, 266 - s), f)
        x += s + 10
    sheet.save(os.path.join(os.environ.get("PREVIEW_DIR", HERE), "icon-preview.png"))
