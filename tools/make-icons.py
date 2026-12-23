# Build-menu icons of the three generators with their cores lit: the approved Blender models and real-time cores (tools/blender/gen15m: render.py --scene icon, icons_comp.py),
# fitted into 200 x 200 transparent PNGs as native block icons are. Writes planning/previews/generator-icons/; --install copies the icons to Assets/Generator/<prefix>_Icon.png.
# The metafile and UIData.Icon come from tools/make-generator-mod.py (stable id g('<prefix>.icon')), so run that afterwards.
#   python tools/make-icons.py [--render] [--res 1400] [--spp 96] [--install]      --render: new Blender passes (needs bin/generator-*/ .blend files); without it only composes and fits; --fit: no Blender, only fits
import glob, os, shutil, subprocess, sys
import numpy as np
from PIL import Image, ImageDraw, ImageFont
ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), '..')); BLENDER = os.environ.get('BLENDER', r'C:\Program Files\Blender Foundation\Blender 5.3\blender.exe')
opt = lambda k, d: sys.argv[sys.argv.index(k) + 1] if k in sys.argv else d
WORK = os.path.join(ROOT, opt('--work', 'bin/icons/final')); OUT = os.path.join(ROOT, 'planning', 'previews', 'generator-icons'); GEN = os.path.join(ROOT, 'mod', 'SubspaceDrive', 'Assets', 'Generator')
BLOCKS = {'15': ('SubspaceFieldGeneratorCompact', '1.5 m'), '25': ('SubspaceFieldGenerator', '2.5 m'), '50': ('SubspaceFieldGeneratorCapital', '5 m')}
SIZE, FIT = 200, 156      # native icons: 200 x 200, the block's longer side 125 to 165 px, centred
os.makedirs(WORK, exist_ok=True); os.makedirs(OUT, exist_ok=True)
def game(): return b'SpaceEngineers2' in subprocess.run(['tasklist', '/FI', 'IMAGENAME eq SpaceEngineers2.exe'], capture_output=True).stdout
def blender(script, *args):
    """One Blender job; gives way to the game."""
    if game(): raise SystemExit('game running: not started')
    log = os.path.join(WORK, script + '.log'); f = open(log, 'w'); p = subprocess.Popen([BLENDER, '-b', '--factory-startup', '--python-exit-code', '1', '--python', os.path.join(ROOT, 'tools', 'blender', 'gen15m', script), '--', *args], cwd=ROOT, stdout=f, stderr=f)
    while True:
        try: code = p.wait(3); break
        except subprocess.TimeoutExpired:
            if game(): p.kill(); raise SystemExit('game started: stopped')
    if code: raise SystemExit(open(log, errors='replace').read()[-3000:])
def scaled(im, w, h):
    """Premultiplied resampling: no dark fringe."""
    a = np.asarray(im.convert('RGBA')).astype(np.float32) / 255; p = np.dstack([a[..., :3] * a[..., 3:], a[..., 3]])
    q = np.dstack([np.asarray(Image.fromarray(p[..., c], 'F').resize((w, h), Image.LANCZOS)) for c in range(4)]).clip(0, 1); al = q[..., 3:]
    return Image.fromarray((np.dstack([np.where(al > 1e-3, q[..., :3] / np.maximum(al, 1e-3), 0).clip(0, 1), al]) * 255 + .5).astype(np.uint8), 'RGBA')
def fitted(im, size):
    a = np.asarray(im)[..., 3]; ys, xs = np.nonzero(a > 127); x0, x1, y0, y1 = xs.min(), xs.max() + 1, ys.min(), ys.max() + 1; side = max(x1 - x0, y1 - y0) * SIZE / FIT
    cx, cy = (x0 + x1) / 2, (y0 + y1) / 2; box = [round(v) for v in (cx - side / 2, cy - side / 2, cx + side / 2, cy + side / 2)]; return scaled(im.crop(box), size, size)      # crop pads with transparent pixels
if '--render' in sys.argv:
    for b in BLOCKS: blender('render.py', '--prop', 'G', '--scene', 'icon', '--block', b, '--views', 'icon', '--res', '{0}x{0}'.format(opt('--res', 1400)), '--spp', str(opt('--spp', 96)), '--out', WORK, '--tag', '_' + b, '--az', str(opt('--az', 27)), '--el', str(opt('--el', 24)))
if '--fit' not in sys.argv: blender('icons_comp.py', '--in', WORK, '--out', WORK, '--state', opt('--state', 'warp'), '--expo', str(opt('--expo', .9)), '--glow', str(opt('--glow', .5)), '--lit', str(opt('--lit', 1)), 'G_15_icon:15:C2', 'G_25_icon:25', 'G_50_icon:50')
full, small = {}, {}
for b, (prefix, _) in BLOCKS.items():
    im = Image.open(os.path.join(WORK, b + '.png')); full[b], small[b] = fitted(im, 1000), fitted(im, SIZE)
    full[b].save(os.path.join(OUT, prefix + '_Icon_1000.png')); small[b].save(os.path.join(OUT, prefix + '_Icon.png'), optimize=True)
    if '--install' in sys.argv: shutil.copy(os.path.join(OUT, prefix + '_Icon.png'), GEN)
    a = np.asarray(small[b]).astype(float) / 255; m = a[..., 3] > .5; y, x = np.nonzero(m); l = a[m][:, :3] @ (.2126, .7152, .0722)
    print(prefix, 'box', x.min(), y.min(), x.max(), y.max(), 'luminance mean %.2f p5 %.2f p95 %.2f (native .33-.53, .05-.13, .63-.92)' % (l.mean(), *np.percentile(l, [5, 95])))
# side by side: full resolution on a dark slate; then the 200 px files and the sizes the game draws them at (TilesPanel, ToolbarTilesControl, BlockTileDetail), next to native icons
SDK = r'C:\Program Files (x86)\Steam\steamapps\common\Space Engineers 2 - Mod SDK\GameData\Vanilla\Assets\Blocks'
native = [p for n in ('Gyroscope250', 'Reactor250', 'Battery250', 'IonThruster500') for p in glob.glob(os.path.join(SDK, '*', '**', n + '_Icon.png'), recursive=True)[:1]]
font = lambda n: ImageFont.truetype('segoeui.ttf', n); BG, TILE, INK = (24, 28, 34), (38, 45, 54), (205, 212, 220)
S = Image.new('RGB', (3 * 1020 + 20, 1100), BG); d = ImageDraw.Draw(S)
for i, b in enumerate(BLOCKS): x = 20 + i * 1020; d.rectangle((x, 20, x + 999, 1019), fill=TILE); S.paste(full[b], (x, 20), full[b]); d.text((x + 500, 1055), BLOCKS[b][1], font=font(44), fill=INK, anchor='mm')
S.save(os.path.join(OUT, 'side-by-side-full.png'))
row = [(small[b], BLOCKS[b][1]) for b in BLOCKS] + [(Image.open(p).convert('RGBA'), os.path.basename(p)[:-9]) for p in native]
SIZES = ((200, 'icon file'), (96, 'build menu'), (68, 'toolbar'), (60, 'block details'))
S = Image.new('RGB', (150 + len(row) * 220, 60 + sum(px + 26 for px, _ in SIZES)), BG); d = ImageDraw.Draw(S); y = 20
for px, use in SIZES:
    d.text((16, y + px // 2), f'{use}\n{px} px', font=font(17), fill=INK, anchor='lm')
    for i, (im, n) in enumerate(row):
        x = 150 + i * 220 + (200 - px) // 2; d.rectangle((x, y, x + px - 1, y + px - 1), fill=TILE); q = im if px == SIZE else scaled(im, px, px); S.paste(q, (x, y), q)
    y += px + 26
for i, (im, n) in enumerate(row): d.text((250 + i * 220, y), n + ('' if i < 3 else ' (native)'), font=font(17), fill=INK, anchor='mm')
S.save(os.path.join(OUT, 'side-by-side-menu-size.png'))
