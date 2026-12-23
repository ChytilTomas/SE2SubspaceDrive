# before_after_sheet.py VIEW [VIEW...] --out FILE: before | after close-ups of the texture review (bin/texhd/shots), one row per view.
import sys, os
from PIL import Image, ImageDraw, ImageFont
a = sys.argv[1:]; out = a[a.index('--out') + 1]; a = a[:a.index('--out')]; S = 900; D = 'bin/texhd/shots/'; F = ImageFont.truetype('C:/Windows/Fonts/segoeui.ttf', 26)
im = Image.new('RGB', (2 * S + 12, len(a) * (S + 12) - 12), (12, 12, 14)); d = ImageDraw.Draw(im)
for r, v in enumerate(a):
    for c, w in enumerate(('before', 'after')):
        im.paste(Image.open(f'{D}{w}-{v}.png').convert('RGB').resize((S, S), Image.LANCZOS), (c * (S + 12), r * (S + 12))); d.text((c * (S + 12) + 20, r * (S + 12) + 14), w.capitalize(), font=F, fill=(235, 235, 240))
im.save(out, quality=92)
