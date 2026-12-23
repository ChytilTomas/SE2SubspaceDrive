# Tiles lab previews into a labelled comparison sheet.
# usage: sheet.py out.jpg cols thumbWidth "label=file" ...   (files relative to planning/vfx-lab/previews)
import os, sys
from PIL import Image, ImageDraw

repo = os.path.abspath(os.path.join(os.path.dirname(__file__), '..', '..'))
src = os.path.join(repo, 'planning', 'vfx-lab', 'previews')
out, cols, tw = sys.argv[1], int(sys.argv[2]), int(sys.argv[3])
items = [a.split('=', 1) for a in sys.argv[4:]]
th = tw * 600 // 960
rows = (len(items) + cols - 1) // cols
sheet = Image.new('RGB', (cols * tw, rows * (th + 18)), (11, 13, 16))
d = ImageDraw.Draw(sheet)
for i, (label, f) in enumerate(items):
    x, y = (i % cols) * tw, (i // cols) * (th + 18)
    if f:
        sheet.paste(Image.open(os.path.join(src, f)).convert('RGB').resize((tw, th), Image.LANCZOS), (x, y + 18))
    d.text((x + 4, y + 3), label, fill=(210, 220, 230))
sheet.save(out if os.path.isabs(out) else os.path.join(src, out), quality=92)
