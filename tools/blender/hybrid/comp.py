# Puts the real-time singularity (singularity.glsl, GPU) into the passes of render.py and grades the picture.
#   blender -b --factory-startup --python comp.py -- --in DIR --out DIR [--ss 2] stem[:state[:name[:env]]] ...     states: timeline.STILL; env: studio|dark|bright
#   ... --clip NAME,start,end   |   --bench stem ...
import sys, os, json, time, numpy as np, gpu, OpenImageIO as oiio
from gpu_extras.batch import batch_for_shader
gpu.init(); A = sys.argv[sys.argv.index('--') + 1:]; HERE = os.path.dirname(os.path.abspath(__file__)); sys.path.insert(0, HERE); from timeline import *
def opt(k, d=None):
    if k not in A: return d
    i = A.index(k); v = A[i + 1]; del A[i:i + 2]; return v
IN, OUT, SS = opt('--in'), opt('--out'), int(opt('--ss', 1)); CLIP = opt('--clip'); BENCH = '--bench' in A; os.makedirs(OUT, exist_ok=True)
inf = gpu.types.GPUShaderCreateInfo(); io = gpu.types.GPUStageInterfaceInfo('ci'); io.smooth('VEC2', 'vuv'); inf.vertex_in(0, 'VEC2', 'pos'); inf.vertex_out(io)
for i, n in enumerate(('sceneTex', 'depthTex', 'params')): inf.sampler(i, 'FLOAT_2D', n)
inf.fragment_out(0, 'VEC4', 'outc'); inf.vertex_source('void main() { vuv = pos; gl_Position = vec4(pos, 0.0, 1.0); }'); inf.fragment_source(open(os.path.join(HERE, 'singularity.glsl'), encoding='utf-8').read())
SH = gpu.shader.create_from_info(inf); BAT = batch_for_shader(SH, 'TRIS', {'pos': [(-1, -1), (3, -1), (-1, 3)]})
def rd(p, depth=False):
    b = oiio.ImageBuf(p)
    if depth:
        for i in range(b.nsubimages):
            q = oiio.ImageBuf(p, i, 0); n = list(q.spec().channelnames); k = [j for j, c in enumerate(n) if 'Depth' in c or c.split('.')[-1] == 'Z']
            if k: return q.get_pixels(oiio.FLOAT)[..., k[:1]]
        raise SystemExit('no depth in ' + p)
    a = b.get_pixels(oiio.FLOAT); n = list(b.spec().channelnames)
    return a[..., [next(i for i, c in enumerate(n) if c == s or c.endswith('Combined.' + s)) for s in 'RGB']]
def tex(a, f):
    h, w = a.shape[:2]; a = np.ascontiguousarray(a[::-1].astype(np.float32)); return gpu.types.GPUTexture((w, h), format=f, data=gpu.types.Buffer('FLOAT', a.size, a.ravel()))
def run(lin, z, info, st, off, read=True):
    h, w = lin.shape[:2] if lin is not None else run.sz; P = np.zeros((1, 8, 4), np.float32)
    P[0, 0] = (w, h, 0, h / w); P[0, 1] = (*info['pos'], info['ortho']); P[0, 2] = (*info['fwd'], info['tan']); P[0, 3] = (*info['right'], st['ph']); P[0, 4, :3] = info['up']; P[0, 5] = (st['form'], st['fall'], st['act'], st['fill']); P[0, 6, :3] = (0, 0, .04)
    if lin is not None: run.t = (tex(np.dstack([lin, np.ones((h, w, 1), np.float32)]), 'RGBA16F'), tex(z, 'R32F')); run.sz = (h, w)
    pt = tex(P, 'RGBA32F')
    with off.bind():
        SH.bind(); SH.uniform_sampler('sceneTex', run.t[0]); SH.uniform_sampler('depthTex', run.t[1]); SH.uniform_sampler('params', pt); BAT.draw(SH)
        if read: b = gpu.state.active_framebuffer_get().read_color(0, 0, w, h, 4, 0, 'FLOAT'); b.dimensions = w * h * 4; return np.array(b, np.float32).reshape(h, w, 4)[::-1, :, :3]
def box(a, k): h, w = a.shape[0] // k * k, a.shape[1] // k * k; return a[:h, :w].reshape(h // k, k, w // k, k, 3).mean((1, 3))
def blur(a, s):
    r = int(s * 3); k = np.exp(-np.arange(-r, r + 1) ** 2 / (2 * s * s)); k /= k.sum()
    for ax in (0, 1): a = np.apply_along_axis(lambda m: np.convolve(m, k, 'same'), ax, a)
    return a
def up(a, h, w):
    y = np.clip((np.arange(h) + .5) * a.shape[0] / h - .5, 0, a.shape[0] - 1); x = np.clip((np.arange(w) + .5) * a.shape[1] / w - .5, 0, a.shape[1] - 1); y0, x0 = y.astype(int), x.astype(int); y1, x1 = np.minimum(y0 + 1, a.shape[0] - 1), np.minimum(x0 + 1, a.shape[1] - 1); fy, fx = (y - y0)[:, None, None], (x - x0)[None, :, None]
    return (a[y0][:, x0] * (1 - fx) + a[y0][:, x1] * fx) * (1 - fy) + (a[y1][:, x0] * (1 - fx) + a[y1][:, x1] * fx) * fy
def grade(c):
    h, w = c.shape[:2]; k = max(w // 200, 1); s = box(np.minimum(c, 6), k); b = np.maximum(s - .9, 0) * np.clip((s[..., 2:] - s[..., :1]) / np.maximum(s[..., 2:], .01) * 2.2, 0, 1); g = blur(b, 1.6) * .20 + blur(b, 5) * .10      # tight, restrained glow, energy only (studio highlights on paint do not bloom)
    c = c + up(g, h, w); c = c * 1.05; c = (c * (2.51 * c + .03)) / (c * (2.43 * c + .59) + .14); c = np.clip(c, 0, 1) ** (1 / 2.2); return box(c, SS) if SS > 1 else c
def save(p, c):
    b = oiio.ImageBuf(oiio.ImageSpec(c.shape[1], c.shape[0], 3, oiio.UINT8)); b.set_pixels(oiio.ROI.All, np.ascontiguousarray(c.astype(np.float32))); b.write(p)
ENV = {'studio': (1, 1), 'dark': (.07, 1), 'bright': (1.35, 1)}; OFFS = {}
def off(w, h):
    if (w, h) not in OFFS: OFFS[(w, h)] = gpu.types.GPUOffScreen(w, h, format='RGBA16F')
    return OFFS[(w, h)]
def big(a): return a if SS == 1 else a.repeat(SS, 0).repeat(SS, 1)
def compose(stem, st, env='studio', core=True):
    e = ENV[env]; f = lambda s: rd(f'{IN}/{stem}_{s}.exr'); core = core and not stem.startswith('current')      # the released core is an in-game particle effect: not drawn
    lin = f('studio') * e[0] + f('strip') * np.array(STRIP_COL, np.float32) * STRIP_GAIN * st['strip'] * e[1]
    if core: lin = lin + f('core') * CORE_GAIN * st['light'] * np.array(CORE_COL, np.float32)
    z = rd(f'{IN}/{stem}_studio.exr', True); lin, z = big(lin), big(z); h, w = lin.shape[:2]
    return run(lin, np.minimum(z, 1e4), json.load(open(f'{IN}/{stem}.json')), st if core else STILL['off'], off(w, h))
if CLIP:
    p, s, e = CLIP.split(','); from concurrent.futures import ThreadPoolExecutor; ex = ThreadPoolExecutor(6); J = []
    for f in range(int(s), int(e)):
        stem = f'{IN}/{p}_{f:04d}'; a = rd(stem + '_lit.exr'); z = rd(stem + '_lit.exr', True); a, z = big(a), big(z); h, w = a.shape[:2]
        c = run(a, np.minimum(z, 1e4), json.load(open(stem + '.json')), clip_state(p, f / 60), off(w, h)); J.append(ex.submit(lambda c=c, f=f: save(f'{OUT}/{p}_{f:04d}.png', grade(c))))
        while sum(not j.done() for j in J) > 8: time.sleep(.01)
    [j.result() for j in J]
elif BENCH:      # cost of one core pass, GPU finished by a 1 px read
    for a in [x for x in A if x != '--bench']:
        c = compose(a, STILL['warp']); h, w = run.sz; info = json.load(open(f'{IN}/{a}.json'))
        def loop(st, n=80):
            t = time.perf_counter()
            for i in range(n): run(None, None, info, st, off(w, h), False)
            with off(w, h).bind(): gpu.state.active_framebuffer_get().read_color(0, 0, 1, 1, 4, 0, 'FLOAT')
            return (time.perf_counter() - t) / n * 1000
        loop(STILL['off']); print(f"BENCH {a} {w}x{h}: core {loop(STILL['warp']) - loop(STILL['off']):.3f} ms")
else:
    import math
    def alone(az, el, st, n=700, dist=4.7, tan=.13, read=True):      # the core by itself before a dim grid (technical sheet, stability test)
        a, e = math.radians(az), math.radians(el); d = np.array((math.sin(a) * math.cos(e), -math.cos(a) * math.cos(e), math.sin(e))); rt = np.array((math.cos(a), math.sin(a), 0)); n *= SS
        if alone.k != n: g = np.mgrid[0:n, 0:n] / n * 24; m = (np.minimum(np.abs(g - np.round(g)).min(0), 1) < .02)[..., None]; alone.s = np.where(m, .05, .012).astype(np.float32).repeat(3, 2); alone.z = np.full((n, n, 1), 1e4, np.float32); alone.k = n
        return run(alone.s, alone.z, dict(pos=list(d * dist + (0, 0, .04)), fwd=list(-d), right=list(rt), up=list(np.cross(d, rt)), ortho=0, tan=tan), st, off(n, n))
    alone.k = 0
    if A and A[0] == '--sequence':      # the whole of each clip, core alone, evenly spaced: --sequence NAME ...
        for nm in A[1:]:
            L = CLIPS[nm]['len']; save(f'{OUT}/seq_{nm}.png', np.concatenate([np.concatenate([grade(alone(-25, 10, clip_state(nm, L * (r * 6 + c + .5) / 12), n=320)) for c in range(6)], 1) for r in range(2)], 0))
        A.clear()
    if '--steps' in A:      # largest brightness change between 60 fps frames over every clip: no pop, no flash
        Q = (lambda st: dict(st, **{k: round(st[k] * 255) / 255 for k in ('form', 'fall', 'act', 'fill')})) if '--8bit' in A else (lambda st: st)      # the game packet's channels are 8 bit
        base = alone(-25, 10, STILL['off'], n=64).mean()
        for nm in (opt('--only') or ','.join(CLIPS)).split(','):
            m = np.array([alone(-25, 10, Q(clip_state(nm, i / 60)), n=64).mean() for i in range(CLIPS[nm]['len'] * 60)]) - base; d = np.abs(np.diff(m)); print(f'BENCH steps {nm}: brightest {m.max():.4f}, largest step {d.max() / m.max() * 100:.2f} % of it at {d.argmax() / 60:.2f} s; empty at start {m[0] / m.max() * 100:.2f} %, end {m[-1] / m.max() * 100:.2f} %')
        A.clear()
    if '--flicker' in A:      # 60 fps, 4 s per state: frame-to-frame change of each pixel against its own neighbours in time (a smooth motion gives ~0)
        FPS = float(opt('--fps', 60))
        for nm, kw in (('ready', {}), ('warp', {}), ('warp 1.7 mm/px', dict(n=720)), ('ready 26 m', dict(n=96, dist=26)), ('warp 26 m', dict(n=96, dist=26))):
            b = STILL[nm.split()[0]]; F = []
            for i in range(60): c = grade(alone(-25, 12, dict(b, ph=b['ph'] + rate(b['act']) * i / FPS), **{**dict(n=256), **kw})); F.append(c.mean(2))
            F = np.array(F); d2 = np.abs(F[2:] - 2 * F[1:-1] + F[:-2]); m = F.mean((1, 2)); print(f'BENCH flicker {nm}: mean step {np.abs(np.diff(F, axis=0)).mean() * 255:.3f}, jitter mean {d2.mean() * 255:.3f}, 99.9% {np.percentile(d2, 99.9) * 255:.2f}, brightness step max {np.abs(np.diff(m)).max() / m.mean() * 100:.2f} %')
        A.clear()
    for a in A:
        if a[0] == '@': q = a[1:].split(':'); az, el = (float(v) for v in q[0].split('_')); save(f'{OUT}/{q[2]}.png', grade(alone(az, el, STILL[q[1]]))); continue
        q = a.split(':') + [''] * 4; save(f'{OUT}/{q[2] or q[0]}.png', grade(compose(q[0], STILL[q[1] or 'ready'], q[3] or 'studio')))
