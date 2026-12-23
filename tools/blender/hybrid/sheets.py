# Assembles planning/previews/generator-2.5m-final-hybrid from the graded stills and clip frames.   python sheets.py stills | clips
import os, sys, subprocess; from PIL import Image, ImageDraw, ImageFont
HERE = os.path.dirname(os.path.abspath(__file__)); ROOT = os.path.abspath(os.path.join(HERE, '..', '..', '..')); sys.path.insert(0, HERE); from timeline import CLIPS, label
S, OUT = os.path.join(ROOT, 'bin', 'generator-hybrid', 'graded'), os.path.join(ROOT, 'planning', 'previews', 'generator-2.5m-final-hybrid')
F = lambda n, b=False: ImageFont.truetype('segoeuib.ttf' if b else 'segoeui.ttf', n)
for d in ('renders', 'animations', 'comparisons', 'materials', 'technical'): os.makedirs(os.path.join(OUT, d), exist_ok=True)
im = lambda n: Image.open(f'{S}/{n}.png').convert('RGB')
def cap(i, t, n=26):
    i = i.copy(); d = ImageDraw.Draw(i); w = d.textlength(t, font=F(n)); y = i.height - n * 2; d.rectangle((0, y - 6, w + n * 1.6, i.height), fill=(14, 15, 18)); d.text((n * .8, y), t, font=F(n), fill=(226, 230, 236)); return i
def sheet(out, rows, w, gap=6):
    R = []
    for r in rows:
        c = [cap(im(n).resize((w, round(w * im(n).height / im(n).width)), Image.LANCZOS), t, max(18, w // 34)) for n, t in r]; h = max(i.height for i in c); L = Image.new('RGB', (len(c) * w + (len(c) - 1) * gap, h), (14, 15, 18))
        for k, i in enumerate(c): L.paste(i, (k * (w + gap), 0))
        R.append(L)
    W = max(r.width for r in R); O = Image.new('RGB', (W, sum(r.height for r in R) + gap * (len(R) - 1)), (14, 15, 18)); y = 0
    for r in R: O.paste(r, (0, y)); y += r.height + gap
    O.save(f'{OUT}/{out}')
if sys.argv[1] == 'stills':
    for n, o in (('beauty', '01-beauty'), ('off', '02-powered-off'), ('front', '03-front'), ('rear', '04-rear'), ('side', '05-side-terminal'), ('rear34', '06-rear-three-quarter'), ('close', '07-singularity-close-up'), ('coil', '08-coil-close-up'),
                 ('bearing', '09-bearing-close-up'), ('room_bright', '10-engineering-room-bright'), ('room_dark', '11-engineering-room-dark'), ('room2_dark', '12-engineering-room-dark-warp'), ('bay', '13-between-ship-blocks'), ('bay2', '14-between-ship-blocks-right')): im(n).save(f'{OUT}/renders/{o}.png')
    sheet('comparisons/operational-states.png', [[('st_off', 'Powered off'), ('st_start1', 'Powering on, 1.7 s'), ('st_start2', 'Powering on, 3.5 s'), ('st_charge', 'Charging')], [('st_ready', 'Charged, standby'), ('st_warp', 'Active warp'), ('st_shut', 'Powering off, 2.6 s'), ('st_shut2', 'Powering off, 3.8 s')]], 800)
    V = [('beauty', 'three-quarter'), ('front', 'front'), ('side', 'side')]
    sheet('comparisons/released-and-hybrid.png', [[(f'cur_{v}', f'Released, {l} (its particle core not shown)') for v, l in V], [(f'hy_{v}', f'Hybrid, {l}') for v, l in V], [('cur_off', 'Released, powered off'), ('off', 'Hybrid, powered off'), ('cur_rear', 'Released, rear')]], 900)
    sheet('comparisons/player-paint.png', [[(f'{c}_beauty', f'{c.capitalize()} paint') for c in ('white', 'red', 'blue', 'dark')], [(f'{c}_bearing', 'copper, steel and insulation keep their colour') for c in ('white', 'red', 'blue', 'dark')]], 800)
    for n in ('coil', 'bearing', 'base', 'hatch'): im(n).save(f'{OUT}/materials/{n}.png')
    sheet('materials/overview.png', [[('coil', 'Enamelled windings, glass tape, bobbins, bare copper bus bars'), ('bearing', 'Cast housing, ground sleeve, armour jackets')], [('base', 'Platform: castings, guard rail, heat exchanger'), ('hatch', 'Service hatch: the block terminal, no screen')]], 1100)
    sheet('technical/core-from-all-sides.png', [[('c1', 'front left'), ('c2', 'right'), ('c3', 'rear')], [('c4', 'above'), ('c5', 'below'), ('c6', 'active warp, front left')]], 700)
    sheet('technical/core-in-the-machine.png', [[('close', 'front'), ('corerear', 'rear'), ('coretop', 'above'), ('far', 'at 26 m')]], 800)
    sheet('overview.png', [[('beauty', 'Final hybrid: Stator structure, Singularity core'), ('off', 'Powered off')], [('close', 'Contained singularity'), ('rear34', 'Rear three-quarter')], [('room_bright', 'Bright engineering room'), ('room2_dark', 'Dark engineering room, active warp')], [('bay', 'Between ship blocks'), ('room_dark', 'Dark engineering room, standby')]], 1100)
else:
    fr = os.path.join(ROOT, 'bin', 'generator-hybrid', 'clip', 'f'); NM = dict(startup='1-startup', charging='2-charging-and-standby', warp='3-into-active-warp', shutdown='4-shutdown', orbit='5-orbit', closeup='6-singularity-close-up', showcase='7-showcase')
    for c in sys.argv[2:] or CLIPS:
        N = CLIPS[c]['len'] * 60; have = sum(os.path.exists(f'{fr}/{c}_{i:04d}.png') for i in range(N)); assert have == N, f'{c}: {have} of {N} frames'; vf = []
        if c != 'showcase':      # state caption, bottom left; the showcase stays clean
            t0, cur = 0, label(c, 0)
            for i in range(1, N + 1):
                l = label(c, i / 60) if i < N else None
                if l != cur: vf.append(f"drawtext=fontfile='C\\:/Windows/Fonts/segoeui.ttf':text='{cur}':fontsize=28:fontcolor=0xE2E6EC:x=34:y=h-62:enable='between(n,{t0},{i - 1})'"); t0, cur = i, l
        subprocess.run(['ffmpeg', '-y', '-loglevel', 'error', '-framerate', '60', '-i', f'{fr}/{c}_%04d.png', *(['-vf', ','.join(vf)] if vf else []), '-c:v', 'libx264', '-crf', '15', '-preset', 'slow', '-pix_fmt', 'yuv420p', '-movflags', '+faststart', f'{OUT}/animations/{NM[c]}.mp4'], check=True); print(c, N, 'frames')
