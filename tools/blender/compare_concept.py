"""Side-by-side sheet (--crop=x0,y0,x1,y1 picks another reference panel): the original concept's Standard generator (left) and the game-model render (right), same height.
python tools/blender/compare_concept.py <concept.png> <render.png> <out.png> [label]
The concept image holds both generators; the Standard one is its left part (crop box below, in concept pixels)."""
import sys
from PIL import Image, ImageDraw, ImageFont

CROP = (20, 330, 580, 900)          # Standard generator in the 1536x1024 concept
args = [a for a in sys.argv[1:] if not a.startswith('--crop=')]
crop = [a for a in sys.argv[1:] if a.startswith('--crop=')]
if crop: CROP = tuple(int(v) for v in crop[0][7:].split(','))     # e.g. a six-view sheet panel
concept, render, out = args[:3]
label = args[3] if len(args) > 3 else ''

def content(im, bg_tol=26):
    """Crop to the object: pixels clearly different from the image's corner colour."""
    rgb = im.convert('RGB'); bg = rgb.getpixel((2, 2))
    mask = Image.eval(rgb.convert('L'), lambda v: 0)
    px, mp = rgb.load(), mask.load()
    for y in range(rgb.height):
        for x in range(rgb.width):
            p = px[x, y]
            if abs(p[0] - bg[0]) + abs(p[1] - bg[1]) + abs(p[2] - bg[2]) > bg_tol: mp[x, y] = 255
    cols = [sum(mp[x, y] > 0 for y in range(rgb.height)) for x in range(rgb.width)]
    rows = [sum(mp[x, y] > 0 for x in range(rgb.width)) for y in range(rgb.height)]
    span = lambda v, n: (next(i for i, c in enumerate(v) if c > n), len(v) - next(i for i, c in enumerate(reversed(v)) if c > n))
    (x0, x1), (y0, y1) = span(cols, rgb.height * .04), span(rows, rgb.width * .04)
    m = 12
    return rgb.crop((max(0, x0 - m), max(0, y0 - m), min(rgb.width, x1 + m), min(rgb.height, y1 + m)))

c = Image.open(concept).convert('RGB')
c = c.crop(CROP)
c = content(c)
ri = Image.open(render)
if ri.mode == 'RGBA':      # older transparent renders
    box = ri.getchannel('A').point(lambda a: 255 if a > 200 else 0).getbbox()
    bg = Image.new('RGBA', ri.size, (30, 30, 36, 255)); bg.alpha_composite(ri)
    m = 12; r = bg.convert('RGB').crop((box[0] - m, box[1] - m, box[2] + m, box[3] + m))
else:                      # opaque renders on the studio backdrop (render_game.py): crop to the object
    r = content(ri, 40)
H = 720
scale = lambda im: im.resize((round(im.width * H / im.height), H), Image.LANCZOS)
c, r = scale(c), scale(r)
pad = 30
sheet = Image.new('RGB', (c.width + r.width + 3 * pad, H + 2 * pad + 40), (22, 22, 27))
sheet.paste(c, (pad, pad + 40)); sheet.paste(r, (2 * pad + c.width, pad + 40))
d = ImageDraw.Draw(sheet)
try: f = ImageFont.truetype('arial.ttf', 24)
except OSError: f = ImageFont.load_default()
d.text((pad, 12), 'CONCEPT (reference)', fill=(200, 200, 205), font=f)
d.text((2 * pad + c.width, 12), 'GAME MODEL (LOD0 FBX + baked PNGs) ' + label, fill=(200, 200, 205), font=f)
sheet.save(out)
print('wrote', out, sheet.size)
