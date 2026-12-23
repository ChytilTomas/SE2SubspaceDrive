# Generator states for the previews. Everything the core shader gets is one accumulated phase + four 0..1 channels (form, fall, act, fill): that
# is what a SetEntityCustomData packet carries in the game. Ring speeds and ramps are the released block's (200 / 300 deg/s, up 120, down 80 deg/s2).
import math, functools
CORE_COL, STRIP_COL, CORE_GAIN, STRIP_GAIN = (.17, .50, 1.0), (.10, .62, 1.0), .31, 2.4
START, STOP = 5.6, 4.8                       # seconds from switch-on to the stable form / from switch-off to an empty chamber
def sm(a, b, x): x = min(max((x - a) / (b - a), 0), 1); return x * x * x * (x * (6 * x - 15) + 10)
# clip: length, on, off, charge (from, to, first fill, last fill), warp (from, to), ambient light, first phase
CLIPS = {
    'startup':  dict(len=8, on=.8, off=99, charge=(6.0, 30, 0, .5), warp=(99, 100)),
    'charging': dict(len=11, on=-30, off=99, charge=(-6, 6.0, .1, 1), warp=(99, 100)),
    'warp':     dict(len=9, on=-30, off=99, charge=(-20, -10, 0, 1), warp=(2.0, 99)),
    'shutdown': dict(len=7, on=-30, off=1.0, charge=(-20, -10, 0, 1), warp=(99, 100)),
    'orbit':    dict(len=12, on=-30, off=99, charge=(-20, -10, 0, 1), warp=(99, 100)),
    'closeup':  dict(len=10, on=-30, off=99, charge=(-9, 40, .3, 1), warp=(5.0, 99)),
    'showcase': dict(len=24, on=1.6, off=18.4, charge=(6.6, 11.0, 0, 1), warp=(11.6, 16.6)),
}
def raw(c, t):
    form, fall = min(max((t - c['on']) / START, 0), 1), min(max((t - c['off']) / STOP, 0), 1); a, b, f0, f1 = c['charge']; w0, w1 = c['warp']
    fill = f0 + (f1 - f0) * min(max((t - a) / (b - a), 0), 1); chg = sm(a, a + 1.6, t) * (1 - sm(b - .8, b + 1.6, t)); warp = sm(w0, w0 + 2.6, t) * (1 - sm(w1, w1 + 2.4, t))
    return form, fall, min(.14 * sm(0, .7, form) + .26 * chg + .08 * fill + .60 * warp, 1), fill
def rate(act): return .36 + 1.0 * act       # phase per second; the plugin accumulates it, so speed changes never jump
def spin(t, w, t0, t1):
    k = w / 200.0; up, dn = 120 * k, 80 * k; tu, td = w / up, w / dn
    if t < t0: return 0.0
    x = min(t, t1) - t0; a = .5 * up * x * x if x < tu else .5 * up * tu * tu + w * (x - tu)
    if t > t1: y = min(t - t1, td); a += w * y - .5 * dn * y * y
    return a
@functools.lru_cache(None)
def table(name):
    c = CLIPS[name]; ph, o = 11.0, []
    for i in range(int(c['len'] * 60) + 2): o.append(ph); ph += rate(raw(c, (i + .5) / 60)[2]) / 60
    return o
def finish(form, fall, act, fill, ph, a, b):
    on = sm(.10, 1, form) * (1 - sm(0, .92, fall)); br = 1 + (.045 + .05 * act) * (math.sin(ph * 1.13) + .6 * math.sin(ph * 1.87 + 1.0) + .4 * math.sin(ph * 3.1 + 2.0))      # slow breathing, three incommensurate periods
    return dict(form=form, fall=fall, act=act, fill=fill, ph=ph, a=a, b=b, light=on * (.55 + .20 * fill + .95 * act) * br, strip=sm(0, .30, form) * (1 - sm(.45, 1, fall)) * (.72 + .30 * act))
def clip_state(name, t):
    c = CLIPS[name]; T = table(name); q = min(max(t * 60, 0), len(T) - 1.001); i = int(q); ph = T[i] + (T[i + 1] - T[i]) * (q - i); r0, r1 = c['on'], c['off']
    return finish(*raw(c, t), ph, spin(t, 200, r0, r1), spin(t, 300, r0, r1))
STILL = {k: finish(*v, ph, 24, 52) for k, (v, ph) in dict(off=((0, 0, 0, 0), 11), start1=((.30, 0, .05, 0), 12.2), start2=((.62, 0, .12, 0), 13.4), start=((.62, 0, .12, 0), 13.4), charge=((1, 0, .44, .55), 17.3), ready=((1, 0, .22, 1), 21.6),
        warp=((1, 0, .82, 1), 27.9), shut=((1, .55, .18, 1), 30.4), shut2=((1, .80, .16, 1), 31.0)).items()}
def clip_cam(name, t):
    """azimuth, elevation, distance, target, lens, ambient: slow moves only, no handheld effects"""
    L = CLIPS[name]['len']; k = t / L; e = sm(0, 1, k)
    if name == 'orbit': return -33 + 360 * k, 13 + 5 * math.sin(2 * math.pi * k), 7.7, (0, 0, -.03), 58, 1.0
    if name == 'closeup': return -34 + 44 * k, 9 + 5 * math.sin(math.pi * k), 3.9 - .35 * e, (0, 0, .04), 72, .8
    if name == 'startup': return -27 + 7 * k, 11, 6.9 - .8 * e, (0, 0, 0), 62, .8
    if name == 'charging': return -22 + 10 * k, 9, 5.1, (0, 0, .02), 62, .8
    if name == 'warp': return -30 + 12 * k, 11, 5.8 - .5 * e, (0, 0, 0), 62, .8
    if name == 'shutdown': return -20 - 6 * k, 10, 5.6 + .5 * e, (0, 0, 0), 62, .8
    keys = [(0, -58, 5, 6.6, .30, .10, 34), (4.2, -44, 6, 5.6, .16, .16, 36), (8.6, -18, 7, 4.5, .04, .24, 42), (13, 14, 8, 4.2, .02, .30, 44), (17.6, 36, 11, 5.0, .06, .34, 40), (24, 48, 9, 6.0, .20, .16, 34)]
    i = max(j for j, q in enumerate(keys[:-1]) if t >= q[0]); P = [keys[max(i - 1, 0)], keys[i], keys[i + 1], keys[min(i + 2, len(keys) - 1)]]; u = (t - P[1][0]) / (P[2][0] - P[1][0]); o = []
    for j in range(1, 7):      # Catmull-Rom with real key spacing: one unbroken move
        m0 = (P[2][j] - P[0][j]) / max(P[2][0] - P[0][0], 1e-6) * (P[2][0] - P[1][0]) * (i > 0); m1 = (P[3][j] - P[1][j]) / max(P[3][0] - P[1][0], 1e-6) * (P[2][0] - P[1][0]) * (i < len(keys) - 2)
        o.append((2 * u ** 3 - 3 * u * u + 1) * P[1][j] + (u ** 3 - 2 * u * u + u) * m0 + (3 * u * u - 2 * u ** 3) * P[2][j] + (u ** 3 - u * u) * m1)
    return o[0], o[1], o[2], (.08, 0, o[3]), o[5], o[4]
def label(name, t):
    c = CLIPS[name]; form, fall, act, fill = raw(c, t); a, b = c['charge'][:2]; w0, w1 = c['warp']
    return 'Powered off' if form <= 0 or fall >= 1 else 'Powering off' if fall > 0 else 'Powering on' if form < 1 else 'Active warp' if w0 <= t < w1 + 1.2 else 'Charging' if a <= t < b else 'Charged, standby'
