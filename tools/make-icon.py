"""Generate the PdfDesk application icon.

Renders the icon parametrically at every size Windows asks for, then packs a
multi-resolution .ico. Shapes are drawn at 8x and downsampled so 16/20/24 px
variants stay crisp instead of being blurry thumbnails of the 256 px master.

Usage:
    python tools/make-icon.py                 # write Assets/AppIcon.ico
    python tools/make-icon.py --compare DIR   # render all variants for review
"""

from __future__ import annotations

import os
import sys

from PIL import Image, ImageDraw, ImageFilter

SIZES = (16, 20, 24, 32, 40, 48, 64, 96, 128, 256)
SUPERSAMPLE = 8

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
ASSETS = os.path.join(ROOT, "src", "PdfDesk.App", "Assets")
ICO_PATH = os.path.join(ASSETS, "AppIcon.ico")
PNG_PATH = os.path.join(ASSETS, "AppIcon.png")

# Graphite plate, paper white, PDF red.
BG_TOP = (48, 55, 69)
BG_BOTTOM = (17, 20, 26)
PAPER_TOP = (255, 255, 255)
PAPER_BOTTOM = (241, 244, 250)
FOLD = (220, 225, 234)
FOLD_EDGE = (196, 203, 215)
RULE = (168, 176, 191)
BACK_SHEET = (196, 204, 218)
RED_TOP = (240, 84, 92)
RED_BOTTOM = (200, 34, 48)

DEFAULT_VARIANT = "fold-bare"


def _lerp(a, b, t):
    return tuple(round(x + (y - x) * t) for x, y in zip(a, b))


def _gradient(size: int, top, bottom, horizontal: bool = False) -> Image.Image:
    if horizontal:
        img = Image.new("RGB", (size, 1))
        px = img.load()
        for x in range(size):
            px[x, 0] = _lerp(top, bottom, x / max(1, size - 1))
        return img.resize((size, size), Image.NEAREST)
    img = Image.new("RGB", (1, size))
    px = img.load()
    for y in range(size):
        px[0, y] = _lerp(top, bottom, y / max(1, size - 1))
    return img.resize((size, size), Image.NEAREST)


def _rounded_mask(size: int, box, radius: float) -> Image.Image:
    mask = Image.new("L", (size, size), 0)
    ImageDraw.Draw(mask).rounded_rectangle(box, radius=radius, fill=255)
    return mask


def _sheet_mask(size: int, box, fold: float, radius: float) -> Image.Image:
    """Mask for a page whose top-right corner is cut off at 45 degrees."""
    left, top, right, bottom = box
    mask = Image.new("L", (size, size), 0)
    draw = ImageDraw.Draw(mask)
    draw.rounded_rectangle(box, radius=radius, fill=255)
    # Punch the diagonal cut. Vertices are pushed a couple of pixels past the
    # sheet so the rasteriser cannot leave a 1 px sliver of paper along the edge.
    bleed = max(2, size // 200)
    draw.polygon(
        [(right - fold, top - bleed), (right + bleed, top + fold), (right + bleed, top - bleed)],
        fill=0,
    )
    draw.rectangle((right - fold, top - bleed, right + bleed, top), fill=0)
    return mask


def _drop_shadow(canvas: Image.Image, mask: Image.Image, offset: tuple[float, float], blur: float, alpha: int) -> None:
    shadow = Image.new("RGBA", canvas.size, (0, 0, 0, 0))
    black = Image.new("RGBA", canvas.size, (0, 0, 0, alpha))
    shadow.paste(black, (0, 0), mask)
    shadow = shadow.filter(ImageFilter.GaussianBlur(blur))
    shifted = Image.new("RGBA", canvas.size, (0, 0, 0, 0))
    shifted.paste(shadow, (round(offset[0]), round(offset[1])))
    canvas.alpha_composite(shifted)


def _plate(canvas: Image.Image, s: int, compact: bool) -> None:
    inset = 0.0 if compact else s * 0.018
    box = (inset, inset, s - inset, s - inset)
    radius = s * (0.205 if compact else 0.225)
    canvas.paste(_gradient(s, BG_TOP, BG_BOTTOM).convert("RGBA"), (0, 0), _rounded_mask(s, box, radius))

    # Hairline rim light keeps the plate from reading as flat ink.
    if not compact:
        rim = Image.new("RGBA", canvas.size, (0, 0, 0, 0))
        ImageDraw.Draw(rim).rounded_rectangle(
            box,
            radius=radius,
            outline=(255, 255, 255, 26),
            width=max(1, s // 300),
        )
        canvas.alpha_composite(rim)


def _rules(draw: ImageDraw.ImageDraw, s: int, left_ratio: float, top_ratio: float,
           widths, height: float, gap: float, right_limit: float) -> None:
    for index, width in enumerate(widths):
        y = s * (top_ratio + index * gap)
        x0 = s * left_ratio
        x1 = min(s * (left_ratio + width), s * right_limit)
        draw.rounded_rectangle((x0, y, x1, y + s * height), radius=s * height / 2, fill=RULE)


def _page_paper(canvas: Image.Image, s: int, compact: bool, size: int, plate: bool = True) -> None:
    left, top, right, bottom = s * 0.275, s * 0.135, s * 0.725, s * 0.865
    fold = s * (0.175 if compact else 0.15)
    radius = s * (0.035 if compact else 0.03)
    if compact:
        left, top, right, bottom = s * 0.235, s * 0.09, s * 0.765, s * 0.91
        fold = s * 0.20

    mask = _sheet_mask(s, (left, top, right, bottom), fold, radius)
    _drop_shadow(canvas, mask, (0, s * 0.028), s * 0.035, 110)

    paper = _gradient(s, PAPER_TOP, PAPER_BOTTOM).convert("RGBA")
    canvas.paste(paper, (0, 0), mask)

    draw = ImageDraw.Draw(canvas)
    # Folded corner flap, plus a soft crease so the notch reads as paper, not a bite.
    draw.polygon([(right - fold, top), (right, top + fold), (right - fold, top + fold)], fill=FOLD)
    draw.line(
        [(right - fold, top), (right, top + fold)],
        fill=(0, 0, 0, 28),
        width=max(1, s // 300),
    )

    if size >= 24:
        _rules(draw, s, 0.345, 0.44, (0.30, 0.30, 0.19), 0.030, 0.108, 0.655)

    ribbon_w = s * (0.145 if compact else 0.098)
    ribbon_left = s * (0.435 if compact else 0.475)
    ribbon_top = s * (0.175 if compact else 0.225)
    ribbon_bottom = s * (0.545 if compact else 0.475)
    notch = ribbon_w / 2
    ribbon_mask = Image.new("L", (s, s), 0)
    rd = ImageDraw.Draw(ribbon_mask)
    rd.rectangle((ribbon_left, ribbon_top, ribbon_left + ribbon_w, ribbon_bottom - notch), fill=255)
    rd.polygon(
        [
            (ribbon_left, ribbon_bottom - notch * 2),
            (ribbon_left + ribbon_w, ribbon_bottom - notch * 2),
            (ribbon_left + ribbon_w / 2, ribbon_bottom),
        ],
        fill=255,
    )
    ribbon_mask = Image.composite(ribbon_mask, Image.new("L", (s, s), 0), mask)
    canvas.paste(_gradient(s, RED_TOP, RED_BOTTOM).convert("RGBA"), (0, 0), ribbon_mask)


def _page_fold(canvas: Image.Image, s: int, compact: bool, size: int, plate: bool = True) -> None:
    """A big red fold instead of a bookmark: the corner itself is the accent."""
    if plate:
        if compact:
            left, top, right, bottom = s * 0.20, s * 0.09, s * 0.80, s * 0.91
            fold = s * 0.30
            radius = s * 0.035
        else:
            left, top, right, bottom = s * 0.255, s * 0.135, s * 0.745, s * 0.865
            fold = s * 0.27
            radius = s * 0.03
    else:
        # 背景全透明，纸张自己就得撑满图标：留 10% 只为了不被裁边
        if compact:
            left, top, right, bottom = s * 0.115, s * 0.075, s * 0.885, s * 0.925
        else:
            left, top, right, bottom = s * 0.125, s * 0.09, s * 0.875, s * 0.91
        fold = (right - left) * (0.36 if compact else 0.40)
        radius = (right - left) * 0.055

    mask = _sheet_mask(s, (left, top, right, bottom), fold, radius)
    if plate:
        _drop_shadow(canvas, mask, (0, s * 0.028), s * 0.035, 110)
    elif size >= 32:
        # 只留一层很淡的投影，让白纸在浅色任务栏上不至于糊成一片
        _drop_shadow(canvas, mask, (0, s * 0.025), s * 0.04, 90)
    elif size >= 24:
        _drop_shadow(canvas, mask, (0, s * 0.022), s * 0.028, 55)
    # 20 px 以下不要投影：缩放后它会变成一圈灰边，看起来像描边
    canvas.paste(_gradient(s, PAPER_TOP, PAPER_BOTTOM).convert("RGBA"), (0, 0), mask)

    fold_mask = Image.new("L", (s, s), 0)
    ImageDraw.Draw(fold_mask).polygon([(right - fold, top), (right, top + fold), (right - fold, top + fold)], fill=255)
    canvas.paste(_gradient(s, RED_TOP, RED_BOTTOM, horizontal=True).convert("RGBA"), (0, 0), fold_mask)

    # Soft crease along the diagonal: without it the red flap floats on the page.
    crease = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    ImageDraw.Draw(crease).line(
        [(right - fold, top), (right, top + fold)],
        fill=(0, 0, 0, 26),
        width=max(1, int(s * 0.012)),
    )
    canvas.alpha_composite(Image.composite(crease, Image.new("RGBA", (s, s), (0, 0, 0, 0)), mask))

    if size < 24:
        return

    draw = ImageDraw.Draw(canvas)
    if plate:
        _rules(draw, s, 0.325, 0.405, (0.275, 0.275, 0.155), 0.028, 0.105, 0.615)
        return

    # 透明版的正文线按纸张尺寸算，纸变大了线也要跟着长
    page_w, page_h = right - left, bottom - top
    rule_h = page_h * 0.036
    for index, factor in enumerate((0.55, 0.55, 0.32)):
        y = top + page_h * 0.43 + index * page_h * 0.135
        draw.rounded_rectangle(
            (left + page_w * 0.18, y, left + page_w * (0.18 + factor), y + rule_h),
            radius=rule_h / 2,
            fill=RULE,
        )


def _page_stack(canvas: Image.Image, s: int, compact: bool, size: int, plate: bool = True) -> None:
    """Two sheets: the one behind hints at a desk full of documents."""
    back_box = (s * 0.30, s * 0.075, s * 0.735, s * 0.815)
    back_mask = _sheet_mask(s, back_box, s * 0.13, s * 0.03)
    _drop_shadow(canvas, back_mask, (0, s * 0.02), s * 0.03, 90)
    canvas.paste(Image.new("RGBA", (s, s), BACK_SHEET + (255,)), (0, 0), back_mask)

    left, top, right, bottom = s * 0.235, s * 0.175, s * 0.685, s * 0.905
    fold = s * 0.145
    radius = s * 0.03
    if compact:
        left, top, right, bottom = s * 0.185, s * 0.155, s * 0.745, s * 0.925
        fold = s * 0.19

    mask = _sheet_mask(s, (left, top, right, bottom), fold, radius)
    _drop_shadow(canvas, mask, (0, s * 0.025), s * 0.032, 120)
    canvas.paste(_gradient(s, PAPER_TOP, PAPER_BOTTOM).convert("RGBA"), (0, 0), mask)

    draw = ImageDraw.Draw(canvas)
    draw.polygon([(right - fold, top), (right, top + fold), (right - fold, top + fold)], fill=FOLD)
    if size >= 24:
        _rules(draw, s, 0.30, 0.43, (0.28, 0.28, 0.17), 0.028, 0.11, 0.60)

    ribbon_w = s * 0.105
    ribbon_left = s * 0.585
    ribbon_top = s * 0.165
    ribbon_bottom = s * 0.43
    ribbon_mask = Image.new("L", (s, s), 0)
    ImageDraw.Draw(ribbon_mask).rectangle((ribbon_left, ribbon_top, ribbon_left + ribbon_w, ribbon_bottom), fill=255)
    ImageDraw.Draw(ribbon_mask).polygon(
        [(ribbon_left, ribbon_bottom - ribbon_w), (ribbon_left + ribbon_w, ribbon_bottom - ribbon_w), (ribbon_left + ribbon_w / 2, ribbon_bottom)],
        fill=0,
    )
    canvas.paste(_gradient(s, RED_TOP, RED_BOTTOM).convert("RGBA"), (0, 0), ribbon_mask)


# name -> (renderer, draw the dark plate behind the sheet)
RENDERERS = {
    "paper": (_page_paper, True),
    "fold": (_page_fold, True),
    "fold-bare": (_page_fold, False),
    "stack": (_page_stack, True),
}


def render(size: int, variant: str = DEFAULT_VARIANT) -> Image.Image:
    s = size * SUPERSAMPLE
    canvas = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    compact = size < 28
    renderer, plate = RENDERERS[variant]
    if plate:
        _plate(canvas, s, compact)
    renderer(canvas, s, compact, size, plate)
    return canvas.resize((size, size), Image.LANCZOS)


def build_ico(variant: str = DEFAULT_VARIANT) -> tuple[str, str]:
    os.makedirs(ASSETS, exist_ok=True)
    frames = [render(size, variant) for size in SIZES]
    frames[-1].save(PNG_PATH)
    frames[-1].save(
        ICO_PATH,
        format="ICO",
        sizes=[(size, size) for size in SIZES],
        append_images=frames[:-1],
    )
    return ICO_PATH, PNG_PATH


def compare(out_dir: str) -> None:
    os.makedirs(out_dir, exist_ok=True)
    cols = (256, 96, 64, 48, 32, 24, 16)
    for bg, name in (((32, 32, 32, 255), "dark"), ((243, 243, 243, 255), "light")):
        rows = list(RENDERERS)
        height = sum(max(cols) + 60 for _ in rows) + 20
        width = sum(c + 26 for c in cols) + 160
        sheet = Image.new("RGBA", (width, height), bg)
        draw = ImageDraw.Draw(sheet)
        y = 20
        for variant in rows:
            x = 150
            for size in cols:
                icon = render(size, variant)
                sheet.alpha_composite(icon, (x, y + max(cols) - size))
                x += size + 26
            draw.text((14, y + max(cols) // 2 - 6), variant, fill=(160, 160, 160, 255))
            y += max(cols) + 60
        path = os.path.join(out_dir, f"variants-{name}.png")
        sheet.save(path)
        print(f"wrote {path}")


def main() -> None:
    if len(sys.argv) >= 3 and sys.argv[1] == "--compare":
        compare(sys.argv[2])
        return
    variant = sys.argv[1] if len(sys.argv) > 1 else DEFAULT_VARIANT
    ico, png = build_ico(variant)
    print(f"wrote {ico} ({variant})")
    print(f"wrote {png}")


if __name__ == "__main__":
    main()
