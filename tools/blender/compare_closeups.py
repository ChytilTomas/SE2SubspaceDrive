# Close-up connection views next to the matching region of the reference sheets, one montage per generator.
#   python tools/blender/compare_closeups.py <render-dir> [out-dir] [set,set...]
# Reads <render-dir>/{cap,std}-game-cu-*.png (render_game.py close-up views); writes compare-{capital,standard}-connections.png.
import os, sys
from PIL import Image, ImageDraw
SRC = sys.argv[1]; OUT = sys.argv[2] if len(sys.argv) > 2 else 'planning/previews/iterations/work'
BG = (16, 16, 20)
# view -> reference crop (left, top, right, bottom) on the sheet, label
SETS = {
    'capital': ('planning/previews/ref-capital-sheet.png', 'cap-game-', [
        ('cu-brace', (330, 320, 495, 470), 'window brace on deck and tower foot'),
        ('cu-aframe', (600, 280, 940, 520), 'side A-frame, foot flange'),
        ('cu-bearing', (370, 220, 495, 360), 'bearing housing, inner column'),
        ('cu-shoulder', (340, 85, 495, 230), 'shoulder armour, beam end, knee brace'),
        ('cu-spindle', (190, 380, 365, 470), 'bottom spindle stack, pedestal'),
        ('cu-terminal', (680, 200, 860, 360), 'terminal, handle slot')]),
    'capital-detailing': ('planning/previews/ref-capital-sheet.png', 'cap-game-', [
        ('cu-fins', (600, 80, 940, 520), 'radiator banks, side armour, A-frame'),
        ('cu-head', (60, 90, 240, 260), 'layered head armour, piston channel'),
        ('cu-service', (40, 390, 230, 530), 'corner-block service bay, deck channel'),
        ('cu-drum', (100, 230, 250, 370), 'bearing drum ribs, profiled brace, clevis'),
        ('cu-spindle', (190, 380, 365, 470), 'spindle collar, race and gussets')]),
    'standard-detailing': ('planning/previews/ref-standard-sheet.png', 'std-game-', [
        ('cu-cover', (650, 180, 890, 380), 'layered side armour'),
        ('cu-rings', (150, 90, 450, 400), 'ring segmentation, drum ribs')]),
    'standard': ('planning/previews/ref-standard-sheet.png', 'std-game-', [
        ('cu-plinth', (150, 380, 450, 500), 'front lip on the slab'),
        ('cu-sidewall', (650, 180, 890, 380), 'side wall under the head chamfer'),
        ('cu-clamp-low', (300, 330, 480, 470), 'lower conduit clamp'),
        ('cu-clamp-up', (300, 90, 480, 230), 'upper conduit clamp')]),
}
T = 420
ONLY = sys.argv[3].split(',') if len(sys.argv) > 3 else None
for name, (ref, prefix, views) in SETS.items():
    if ONLY and name not in ONLY: continue
    R = Image.open(ref).convert('RGB')
    W = Image.new('RGB', (2 * T + 30, len(views) * (T + 34) + 10), BG); d = ImageDraw.Draw(W)
    for i, (v, crop, label) in enumerate(views):
        y = 10 + i * (T + 34)
        c = R.crop(crop); c.thumbnail((T, T)); W.paste(c, (10 + (T - c.width) // 2, y + 24 + (T - c.height) // 2))
        im = Image.open(os.path.join(SRC, prefix + v + '.png')).convert('RGBA')
        bg = Image.new('RGBA', im.size, BG + (255,)); im = Image.alpha_composite(bg, im).convert('RGB').resize((T, T))
        W.paste(im, (T + 20, y + 24))
        d.text((10, y + 4), f'REFERENCE (sheet region)  |  GAME MODEL LOD0: {label}', fill=(200, 200, 205))
    W.save(os.path.join(OUT, f'compare-{name}-connections.png')); print('wrote', name)
