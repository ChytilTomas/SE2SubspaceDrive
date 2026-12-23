# Assembles planning/previews/generator-1.5m-axial-concepts from bin/generator-1.5m/graded.   python sheets.py
import json, os; from PIL import Image, ImageDraw, ImageFont
ROOT = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', '..', '..')); S, OUT = os.path.join(ROOT, 'bin', 'generator-1.5m', 'graded'), os.path.join(ROOT, 'planning', 'previews', 'generator-1.5m-axial-concepts')
F = lambda n: ImageFont.truetype('segoeui.ttf', n); im = lambda n: Image.open(f'{S}/{n}.png').convert('RGB'); BG = (14, 15, 18)
D = dict(A=('A-axial-stator', 'A Axial Stator'), B=('B-magnetic-cage', 'B Compact Magnetic Cage'), C=('C-axial-cartridge', 'C Integrated Axial Cartridge'))
def dim(d, a, b, t, n, up=False, col=(120, 205, 235)):      # dimension line a-b with end ticks and its text at the middle
    v = a[0] == b[0]; d.line((*a, *b), fill=col, width=max(2, n // 12)); k = n // 3
    for q in (a, b): d.line((q[0] - k, q[1], q[0] + k, q[1]) if v else (q[0], q[1] - k, q[0], q[1] + k), fill=col, width=max(2, n // 12))
    w = d.textlength(t, font=F(n)); m = ((a[0] + b[0]) / 2, (a[1] + b[1]) / 2); d.text((m[0] + n * .5, m[1] - n * .7) if v else (m[0] - w / 2, m[1] - n * 1.55 if up else m[1] + n * .25), t, font=F(n), fill=(226, 230, 236))
def envelope(i, w, h, px):      # occupied box of an orthographic view, with the .25 m cell grid ticked on its edges
    i = i.copy(); d = ImageDraw.Draw(i); cx, cy = i.width / 2, i.height / 2; x0, x1, y0, y1 = cx - w / 2 * px, cx + w / 2 * px, cy - h / 2 * px, cy + h / 2 * px; ticks(d, x0, y0, x1, y1, px); n = i.width // 34
    dim(d, (x0, y0 - n * .8), (x1, y0 - n * .8), f'{w:.2f} m', n, up=True); dim(d, (x1 + n * 1.2, y0), (x1 + n * 1.2, y1), f'{h:.2f} m', n); return i
def ticks(d, x0, y0, x1, y1, px, col=(120, 205, 235)):
    d.rectangle((x0, y0, x1, y1), outline=col, width=2); k = max(5, px * .035)
    for j in range(1, round((x1 - x0) / px / .25)): x = x0 + j * .25 * px; d.line((x, y0, x, y0 + k), fill=col, width=2); d.line((x, y1 - k, x, y1), fill=col, width=2)
    for j in range(1, round((y1 - y0) / px / .25)): y = y0 + j * .25 * px; d.line((x0, y, x0 + k, y), fill=col, width=2); d.line((x1 - k, y, x1, y), fill=col, width=2)
ORTHO = dict(front=(1, 1.5), rear=(1, 1.5), side=(1, 1.5), top=(1, 1), bottom=(1, 1)); _im = im
def im(n):      # orthographic views carry their envelope
    i = _im(n); v = n[2:]; return envelope(i, *ORTHO[v], i.width / 1.8) if v in ORTHO else i
def cap(i, t, n):
    i = i.copy(); d = ImageDraw.Draw(i); w = d.textlength(t, font=F(n)); y = i.height - n * 2; d.rectangle((0, y - 6, w + n * 1.6, i.height), fill=BG); d.text((n * .8, y), t, font=F(n), fill=(226, 230, 236)); return i
def sheet(out, rows, w, gap=6):
    R = []
    for r in rows:
        c = [cap(im(n).resize((w, round(w * im(n).height / im(n).width)), Image.LANCZOS), t, max(18, w // 34) if im(n).height >= im(n).width else max(13, w // 75)) for n, t in r]; L = Image.new('RGB', (len(c) * w + (len(c) - 1) * gap, max(i.height for i in c)), BG)
        for k, i in enumerate(c): L.paste(i, (k * (w + gap), 0))
        R.append(L)
    O = Image.new('RGB', (max(r.width for r in R), sum(r.height for r in R) + gap * (len(R) - 1)), BG); y = 0
    for r in R: O.paste(r, (0, y)); y += r.height + gap
    os.makedirs(os.path.dirname(f'{OUT}/{out}'), exist_ok=True); O.save(f'{OUT}/{out}')
ST = [('off', 'Powered off'), ('start1', 'Powering on, 1.7 s'), ('start2', 'Powering on, 3.5 s'), ('charge', 'Charging'), ('ready', 'Charged, standby'), ('warp', 'Active warp'), ('shut', 'Powering off, 2.6 s'), ('shut2', 'Powering off, 3.8 s')]
for p, (d, t) in D.items():
    os.makedirs(f'{OUT}/{d}', exist_ok=True)
    for n, o in (('beauty', '01-beauty'), ('off', '02-powered-off'), ('front', '03-front'), ('rear', '04-rear'), ('side', '05-side'), ('top', '06-mounting-end-1'), ('bottom', '07-mounting-end-2'), ('close', '08-singularity-close-up'), ('detail', '09-mechanical-detail'), ('detail2', '10-mechanical-detail-2'),
                 ('bright', '13-engineering-room-bright'), ('dark', '14-engineering-room-dark'), ('vertical', '15-installed-vertical'), ('horizontal', '16-installed-horizontal'), ('inverted', '17-installed-upside-down'), ('stacked', '18-installed-stacked'), ('bright2', '19-inside-a-scout')): im(f'{p}_{n}').save(f'{OUT}/{d}/{o}.png')
    sheet(f'{d}/11-player-paint.png', [[(f'{p}_{c}_beauty', f'{c} paint') for c in ('white', 'red', 'blue', 'dark')]], 800)
    s = [(f'{p}_st_{k}', l) for k, l in ST]; sheet(f'{d}/12-operational-states.png', [s[:4], s[4:]], 700)
    sheet(f'{d}/overview.png', [[(f'{p}_beauty', t), (f'{p}_off', 'Powered off'), (f'{p}_rear34', 'Rear three-quarter')], [(f'{p}_close', 'Singularity'), (f'{p}_detail', 'Mechanical detail'), (f'{p}_detail2', 'Mechanical detail')]], 900)
row = lambda n, l=lambda p, t: t: [(f'{p}_{n}', l(p, D[p][1])) for p in D]
sheet('comparison/1-side-by-side.png', [row('beauty'), row('off', lambda p, t: 'Powered off'), row('close', lambda p, t: 'Singularity')], 1000)
sheet('comparison/2-all-directions.png', [[(f'{p}_{v}', f'{D[p][1]}, {l}') for v, l in (('front', 'front'), ('rear', 'rear'), ('side', 'side'), ('top', 'end 1'), ('bottom', 'end 2'))] for p in D], 640)
sheet('comparison/3-installations.png', [row('vertical', lambda p, t: t + ', vertical between floor and ceiling'), row('horizontal', lambda p, t: 'Horizontal between armour blocks'), row('inverted', lambda p, t: 'Upside down'), row('stacked', lambda p, t: 'Three units end to end')], 1000)
sheet('comparison/4-inside-a-scout.png', [row('bright', lambda p, t: t + ', bright'), row('dark', lambda p, t: 'Dark, standby'), row('darkwarp', lambda p, t: 'Dark, active warp')], 1100)
sheet('comparison/5-player-paint.png', [[(f'{p}_{c}_beauty', f'{D[p][1]}, {c} paint') for c in ('white', 'red', 'blue', 'dark')] for p in D], 700)
sheet('comparison/6-generator-family-scale.png', [[x] for x in row('family', lambda p, t: t + ', approved 2.5 m Stator, approved 5 m Advanced Containment; staff 1.8 m')], 1700)
sheet('comparison/7-singularity-from-all-sides.png', [[(f'{p}_c{k}', f'{t}, {l}') for k, l in ((1, 'front left'), (2, 'right'), (3, 'rear'), (4, 'above'))] for p, t in [('q', 'Approved 2.5 m core')] + [(p, D[p][1]) for p in D]], 640)

# dimension sheet: the three envelopes at one scale. 2.5 m and 5 m come from the shipped colliders, cells are the .25 m cells the collider overlaps, as BlockOccupancyGenerator counts them
import math
def shipped(f):
    g = json.load(open(os.path.join(ROOT, 'mod', 'SubspaceDrive', 'Assets', 'Generator', 'Models', *f), encoding='utf-8')); return tuple(g['extensions']['MSFT_collision_primitives']['colliders'][0]['box']['size'])
cells = lambda b: [round(e / .25) for e in b]
for p in D: assert [round(b - a, 3) for a, b in json.load(open(f'{ROOT}/bin/generator-1.5m/{p}.json'))['extents']] == [1.0, 1.0, 1.5], p
B = [(-6.6, (1.0, 1.0, 1.5), '1.5 m Subspace Generator', 'proposed, concept A shown'), (-2.9, shipped(('Standard', 'SubspaceFieldGenerator_collision.gltf')), '2.5 m Stator', 'approved'), (3.6, shipped(('Advanced', 'SubspaceFieldGeneratorAdvanced_collision.gltf')), '5 m Advanced Containment', 'approved')]
O = _im('A_ortho'); px = O.width / 18; W = Image.new('RGB', (O.width, O.height + 420), BG); W.paste(O, (0, 150)); d = ImageDraw.Draw(W); c0 = (O.width / 2, 150 + O.height / 2); print('envelopes', [(b[1], cells(b[1])) for b in B])
d.text((60, 40), 'Occupied envelopes of the three generator sizes, one scale', font=F(48), fill=(226, 230, 236)); d.text((60, 104), 'Blue frame: occupied box; ticks: 0.25 m grid cells', font=F(30), fill=(150, 158, 170))
for r_, (z, t, (a, b)) in enumerate(((5.9, 'Front', (0, 2)), (0, 'Side', (1, 2)), (-5.9, 'Top / end', (0, 1)))):
    d.text((60, c0[1] - z * px - 20), t, font=F(36), fill=(226, 230, 236))
    for x, bx, n, st in B:
        w, h = bx[a], bx[b]; x0, x1, y0, y1 = c0[0] + (x - w / 2) * px, c0[0] + (x + w / 2) * px, c0[1] - (z + h / 2) * px, c0[1] - (z - h / 2) * px; ticks(d, x0, y0, x1, y1, px); dim(d, (x0, y1 + 24), (x1, y1 + 24), f'{w:.2f} m', 28); dim(d, (x1 + 28, y0), (x1 + 28, y1), f'{h:.2f} m', 28)
for x, bx, n, st in B:
    k = cells(bx); X_ = c0[0] + x * px; y = O.height + 210
    for q, (t, f, col) in enumerate(((n, 32, (226, 230, 236)), (f'{k[0]} × {k[1]} × {k[2]} = {math.prod(k):,} cells', 28, (190, 196, 206)), (f'{math.prod(bx):,.2f} m³, {st}', 28, (150, 158, 170)))): d.text((X_ - d.textlength(t, font=F(f)) / 2, y + q * 44), t, font=F(f), fill=col)
W.save(f'{OUT}/comparison/8-dimensions-orthographic.png')
