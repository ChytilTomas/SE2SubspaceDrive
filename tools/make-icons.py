# Build-menu icons of both generators, like the Laser Power Transmission icons: the game-ready model rendered at a 3/4 view
# (tools/blender/render_game.py --icon: baked materials, transparent film), cropped to the block and fitted into a 200x200
# transparent PNG with a small margin, as native block icons are. Writes Assets/Generator/<prefix>_Icon.png; the metafile and the
# definition's UIData.Icon come from tools/make-generator-mod.py (stable id g('<prefix>.icon')).
#   python tools/make-icons.py [--keep]     (BLENDER env var overrides the Blender path; --keep leaves the 1000 px renders)
import os, subprocess, sys, tempfile, shutil
import numpy as np
from PIL import Image
ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), '..'))
BLENDER = os.environ.get('BLENDER', r'C:\Program Files\Blender Foundation\Blender 5.3\blender.exe')
OUT, SIZE, MARGIN = 200, 200, 0.04
tmp = tempfile.mkdtemp(prefix='sd-icons-')
for variant in ('Standard', 'Capital'):
    prefix = 'SubspaceFieldGenerator' + ('' if variant == 'Standard' else variant)   # the mod's file prefixes
    subprocess.run([BLENDER, '-b', '--factory-startup', '--python', os.path.join(ROOT, 'tools', 'blender', 'render_game.py'), '--',
                    '--variant', variant, '--icon', '--out', os.path.relpath(tmp, ROOT), '--prefix', f'{variant}-'],
                   cwd=ROOT, check=True, stdout=subprocess.DEVNULL)
    im = np.asarray(Image.open(os.path.join(tmp, f'{variant}-icon.png')).convert('RGBA')).astype(np.float64) / 255
    a = im[..., 3]
    ys, xs = np.nonzero(a > 0.02)
    y0, y1, x0, x1 = ys.min(), ys.max() + 1, xs.min(), xs.max() + 1
    side = int(max(y1 - y0, x1 - x0) / (1 - 2 * MARGIN))
    cy, cx = (y0 + y1) // 2, (x0 + x1) // 2
    canvas = np.zeros((side, side, 4))
    sy, sx = cy - side // 2, cx - side // 2
    src = im[max(sy, 0):sy + side, max(sx, 0):sx + side]
    canvas[max(-sy, 0):max(-sy, 0) + src.shape[0], max(-sx, 0):max(-sx, 0) + src.shape[1]] = src
    pm = np.dstack([canvas[..., :3] * canvas[..., 3:], canvas[..., 3:]])          # premultiplied: no dark fringe when resampling
    small = np.dstack([np.asarray(Image.fromarray((pm[..., c] * 65535).astype(np.uint16).astype(np.int32), 'I').resize((SIZE, SIZE), Image.LANCZOS)).astype(np.float64) / 65535
                       for c in range(4)]).clip(0, 1)
    al = small[..., 3:]
    rgb = np.where(al > 1e-4, small[..., :3] / np.maximum(al, 1e-4), 0).clip(0, 1)
    path = os.path.join(ROOT, 'mod', 'SubspaceDrive', 'Assets', 'Generator', f'{prefix}_Icon.png')
    Image.fromarray((np.dstack([rgb, al]) * 255 + .5).astype(np.uint8), 'RGBA').save(path, optimize=True)
    print(variant, path, f'crop {x1 - x0}x{y1 - y0} of {im.shape[1]}x{im.shape[0]}')
    if '--keep' in sys.argv: shutil.copy(os.path.join(tmp, f'{variant}-icon.png'), os.path.join(ROOT, 'planning', 'previews', f'icon-{variant.lower()}-render.png'))
shutil.rmtree(tmp, ignore_errors=True)
