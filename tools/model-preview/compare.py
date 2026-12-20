# Comparison sheets for the Phase 7A generator models: reference panel LEFT, model render RIGHT, per view.
# Usage: python tools/model-preview/compare.py <standard-sheet.png> <capital-sheet.png>
# Reads planning/previews/<variant>-<view>.png (written by index.html shoot()), writes planning/previews/compare-<variant>.png.
# Each panel is cropped to its content and scaled to the same height (normalised scale); the 3/4 renders have no
# reference angle in the sheets, so they are paired with the front and rear panels.
import os, sys
from PIL import Image, ImageDraw, ImageFont

repo = os.path.abspath(os.path.join(os.path.dirname(__file__), '..', '..'))
prev = os.path.join(repo, 'planning', 'previews')
# Panel boxes (x0, y0, x1, y1) in the 1536x1024 sheets, inside the grid lines and clear of the labels.
PANELS = {
    'standard': {'front': (22, 42, 550, 490), 'right': (562, 42, 980, 490), 'rear': (992, 42, 1520, 490),
                 'left': (22, 545, 515, 968), 'top': (527, 545, 980, 968), 'bottom': (992, 545, 1520, 968)},
    'capital': {'front': (18, 88, 530, 528), 'right': (542, 88, 995, 528), 'rear': (1007, 88, 1520, 528),
                'left': (18, 572, 530, 1010), 'top': (542, 572, 995, 1010), 'bottom': (1007, 572, 1520, 1010)},
}
ORDER = [('front', 'front'), ('rear', 'rear'), ('left', 'left'), ('right', 'right'), ('top', 'top'), ('bottom', 'bottom'),
         ('front-34', 'front'), ('rear-34', 'rear')]


def content(im, light_bg):
    g = im.convert('L')
    mask = g.point(lambda v: 255 if (v < 232 if light_bg else v > 40) else 0)
    box = mask.getbbox()
    return im.crop(box) if box else im


def bg_mask(im):
    # renders: the background is a dark blue-grey gradient; keep everything brighter or more saturated than it
    px = im.convert('RGB')
    w, h = px.size
    m = Image.new('L', (w, h))
    src, dst = px.load(), m.load()
    for y in range(0, h):
        for x in range(0, w):
            r, g, b = src[x, y]
            bgv = 12 + 60*(1 - y/h)
            dst[x, y] = 255 if max(r, g, b) > bgv + 22 or abs(r - b) > 30 else 0
    return m.getbbox()


def fit(im, hgt):
    return im.resize((max(1, round(im.width*hgt/im.height)), hgt), Image.LANCZOS)


def main(std_sheet, cap_sheet):
    font = ImageFont.truetype('arial.ttf', 26)
    for variant, sheet in (('standard', std_sheet), ('capital', cap_sheet)):
        ref = Image.open(sheet).convert('RGB')
        rows = []
        for view, refview in ORDER:
            r = content(ref.crop(PANELS[variant][refview]), True)
            m = Image.open(os.path.join(prev, f'{variant}-{view}.png')).convert('RGB')
            box = bg_mask(m.resize((m.width//4, m.height//4)))
            m = m.crop(tuple(v*4 for v in box)) if box else m
            H = 460
            r, m = fit(r, H), fit(m, H)
            row = Image.new('RGB', (1500, H + 60), (24, 30, 38))
            row.paste(Image.new('RGB', (740, H + 20), (255, 255, 255)), (0, 40))
            row.paste(r, ((740 - r.width)//2, 50))
            row.paste(m, (760 + (740 - m.width)//2, 50))
            d = ImageDraw.Draw(row)
            label = view.upper() + ('' if view == refview else f'  (reference: {refview.upper()} panel, the sheets have no 3/4 view)')
            d.text((10, 6), f'{variant.upper()}  {label}', fill=(230, 235, 240), font=font)
            d.text((1000, 6), 'LEFT reference / RIGHT model', fill=(150, 165, 180), font=font)
            rows.append(row)
        for part in range(2):
            chunk = rows[part*4:(part + 1)*4]
            out = Image.new('RGB', (1500, sum(x.height for x in chunk)), (24, 30, 38))
            y = 0
            for x in chunk:
                out.paste(x, (0, y)); y += x.height
            out.save(os.path.join(prev, f'compare-{variant}-{part + 1}.png'))
        print(variant, 'ok')


if __name__ == '__main__':
    main(*sys.argv[1:3])
