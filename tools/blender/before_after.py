# Before/after montage of the same render view from two preview builds (same camera, same size).
#   python tools/blender/before_after.py <before.png> <after.png> <out.png> "<label>" [--crop=x0,y0,x1,y1]
import sys
from PIL import Image, ImageDraw
a, b, out, label = sys.argv[1:5]
crop = next((tuple(int(v) for v in x[7:].split(',')) for x in sys.argv[5:] if x.startswith('--crop=')), None)
A, B = Image.open(a).convert('RGB'), Image.open(b).convert('RGB')
if crop: A, B = A.crop(crop), B.crop(crop)
T = 760; s = T / max(A.size); A, B = (im.resize((round(im.width * s), round(im.height * s)), Image.LANCZOS) for im in (A, B))
W = Image.new('RGB', (2 * A.width + 30, A.height + 44), (16, 16, 20)); d = ImageDraw.Draw(W)
W.paste(A, (10, 34)); W.paste(B, (20 + A.width, 34))
d.text((10, 10), f'BEFORE (checkpoint b956757)  |  {label}', fill=(200, 200, 205)); d.text((20 + A.width, 10), 'AFTER (final polish)', fill=(200, 200, 205))
W.save(out); print('wrote', out)
