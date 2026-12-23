# Assembles planning/previews/generator-1.5m-glass-refinement from bin/generator-1.5m/graded.   python sheets_glass.py
import os, shutil
q = open(os.path.join(os.path.dirname(os.path.abspath(__file__)), 'sheets.py'), encoding='utf-8').read(); exec(q[:q.index("ST = [('off'")].replace("'generator-1.5m-axial-concepts'", "'generator-1.5m-glass-refinement'"))
V = dict(C=('original-C', 'Original C, no glass'), C1=('C1-clear', 'C1 Clear'), C2=('C2-tinted', 'C2 Lightly tinted'))
N = [('beauty', '01-powered-on'), ('off', '02-powered-off'), ('close', '03-singularity-close-up'), ('bright2', '04-engineering-room-bright'), ('darkwarp', '05-engineering-room-dark'), ('horizontal', '06-installed-horizontal'), ('family', '07-with-2.5m-and-5m'),
     ('detail', '08-emitters-and-collar'), ('rear34', '09-rear'), ('stacked', '10-installed-stacked')]
for p, (d, t) in V.items():
    os.makedirs(f'{OUT}/{d}', exist_ok=True)
    for n, o in N: shutil.copyfile(f'{S}/{p}_{n}.png', f'{OUT}/{d}/{o}.png')
row = lambda n, l=None: [(f'{p}_{n}', f'{t}, {l}' if l else t) for p, (_, t) in V.items()]; G = [(p, V[p][1]) for p in ('C1', 'C2')]
sheet('comparison/1-side-by-side.png', [row('beauty'), row('off', 'powered off'), row('close', 'charged')], 1000)
sheet('comparison/2-singularity-through-the-glass.png', [row('close')], 1400)
sheet('comparison/3-engineering-rooms.png', [row('bright', 'bright'), row('dark', 'dark'), row('bright2', 'bright, near'), row('darkwarp', 'dark, active warp')], 1100)
sheet('comparison/4-installations.png', [row('horizontal', 'horizontal between armour blocks'), row('stacked', 'three units end to end')], 1100)
sheet('comparison/5-generator-family-scale.png', [[x] for x in row('family', 'with the approved 2.5 m Stator and 5 m Advanced Containment')], 1700)
sheet('comparison/6-other-angles.png', [[(f'{p}_{a}', f'{t}, {l}') for a, l in (('angle1', 'right side'), ('angle2', 'rear, from below'), ('angle3', 'from above'), ('rear34', 'rear'))] for p, t in G], 900)
sheet('comparison/7-operational-states.png', [[(f'{p}_{a}', f'{t}, {l}') for a, l in (('st_off', 'off'), ('st_start2', 'powering on'), ('st_charge', 'charging'), ('close', 'charged'), ('st_warp', 'active warp'), ('st_shut2', 'powering off'))] for p, t in G], 700)
sheet('comparison/8-emitters-old-and-new.png', [row('detail'), row('detail2')], 1000)
sheet('comparison/9-counter-rotation.png', [[('C1_close', 'Rotors at 0°'), ('C1_t1', 'Both turned 20°, opposite ways'), ('C1_t2', 'Both turned 40°')]], 900)
sheet('comparison/10-player-paint.png', [row('red_beauty')[:1] + [('C1_red', 'C1 Clear, red paint'), ('C2_red', 'C2 Lightly tinted, red paint')]], 900)
