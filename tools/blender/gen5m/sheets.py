# Assembles planning/previews/generator-5m-concepts from bin/generator-5m/graded.   python sheets.py
import os; from PIL import Image, ImageDraw, ImageFont
ROOT = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', '..', '..')); S, OUT = os.path.join(ROOT, 'bin', 'generator-5m', 'graded'), os.path.join(ROOT, 'planning', 'previews', 'generator-5m-concepts')
F = lambda n: ImageFont.truetype('segoeui.ttf', n); im = lambda n: Image.open(f'{S}/{n}.png').convert('RGB'); BG = (14, 15, 18)
D = dict(A=('A-heavy-stator', 'A Heavy Stator'), B=('B-gravitational-nexus', 'B Gravitational Nexus'), C=('C-advanced-containment', 'C Advanced Containment'))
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
    os.makedirs(os.path.dirname(f'{OUT}/{out}'), exist_ok=True); O.save(f'{OUT}/{out}', optimize=True)
ST = [('off', 'Powered off'), ('start1', 'Powering on, 1.7 s'), ('start2', 'Powering on, 3.5 s'), ('charge', 'Charging'), ('ready', 'Charged, standby'), ('warp', 'Active warp'), ('shut', 'Powering off, 2.6 s'), ('shut2', 'Powering off, 3.8 s')]
for p, (d, t) in D.items():
    os.makedirs(f'{OUT}/{d}', exist_ok=True)
    for n, o in (('beauty', '01-beauty'), ('off', '02-powered-off'), ('front', '03-front'), ('rear', '04-rear'), ('side', '05-side-terminal'), ('rear34', '06-rear-three-quarter'), ('close', '07-singularity-close-up'), ('detail', '08-mechanical-detail'), ('detail2', '09-mechanical-detail-2'),
                 ('bright', '11-engineering-room-bright'), ('darkwarp', '12-engineering-room-dark-warp')): im(f'{p}_{n}').save(f'{OUT}/{d}/{o}.png', optimize=True)
    s = [(f'{p}_st_{k}', l) for k, l in ST]; sheet(f'{d}/10-operational-states.png', [s[:4], s[4:]], 800)
    sheet(f'{d}/13-core-from-all-sides.png', [[(f'{p}_c1', 'front left'), (f'{p}_c2', 'right'), (f'{p}_c3', 'rear'), (f'{p}_c4', 'above')]], 700)
    sheet(f'{d}/overview.png', [[(f'{p}_beauty', t), (f'{p}_off', 'Powered off'), (f'{p}_rear34', 'Rear three-quarter')], [(f'{p}_close', 'Singularity'), (f'{p}_detail', 'Mechanical detail'), (f'{p}_detail2', 'Mechanical detail')]], 900)
row = lambda n, l=lambda p, t: t: [(f'{p}_{n}', l(p, D[p][1])) for p in D]
sheet('comparison/1-side-by-side.png', [row('beauty'), row('off', lambda p, t: 'Powered off'), row('close', lambda p, t: 'Singularity')], 1000)
sheet('comparison/2-all-directions.png', [row('front', lambda p, t: t + ', front'), row('side', lambda p, t: 'Side'), row('rear', lambda p, t: 'Rear'), row('rear34', lambda p, t: 'Rear three-quarter')], 800)
sheet('comparison/3-scale-with-2.5m-generator.png', [[x] for x in row('pair', lambda p, t: t + ' beside the approved 2.5 m generator; staff 1.8 m')], 1600)
sheet('comparison/4-engineering-room-bright-and-dark.png', [row('bright', lambda p, t: t + ', bright room'), row('dark', lambda p, t: 'Dark room, standby'), row('darkwarp', lambda p, t: 'Dark room, active warp'), row('brightoff', lambda p, t: 'Bright room, powered off')], 1100)
sheet('comparison/5-player-paint.png', [[(f'{p}_{c}_beauty', f'{D[p][1]}, {c} paint') for c in ('white', 'red', 'blue', 'dark')] for p in D], 800)
cur = lambda v, l: [(f'current_{v}', f'Released 5 m, {l}')]; sheet('comparison/6-released-5m-generator.png', [cur('beauty', 'three-quarter (its particle core not shown)') + row('beauty'), cur('off', 'powered off') + row('off', lambda p, t: 'Powered off'), cur('front', 'front') + row('front', lambda p, t: 'Front'), cur('side', 'side') + row('side', lambda p, t: 'Side')], 800)
sheet('comparison/7-singularity-from-all-sides.png', [[(f'{p}_c{k}', f'{t}, {l}') for k, l in ((1, 'front left'), (2, 'right'), (3, 'rear'), (4, 'above'))] for p, t in [('q', 'Approved 2.5 m core')] + [(p, D[p][1]) for p in D]], 640)
