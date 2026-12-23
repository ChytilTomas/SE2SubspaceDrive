# Puts the real-time singularity (singularity15.glsl: the 1.5 m cores and both approved ones) into the passes of render.py and grades the picture.
#   blender -b --factory-startup --python comp.py -- --in DIR --out DIR [--ss 2] stem[:state[:name[:env[:glass]]]] ...     glass: C1|C2|none; states: timeline.STILL; env: studio|dark|bright
#   ... @az_el:state:name:kind = the core alone   |   --bench stem ...
import sys, os, json, time, numpy as np, gpu, OpenImageIO as oiio
from gpu_extras.batch import batch_for_shader
gpu.init(); A = sys.argv[sys.argv.index('--') + 1:]; HERE = os.path.dirname(os.path.abspath(__file__)); sys.path.insert(0, os.path.join(HERE, '..', 'hybrid')); from timeline import *
def opt(k, d=None):
    if k not in A: return d
    i = A.index(k); v = A[i + 1]; del A[i:i + 2]; return v
IN, OUT, SS = opt('--in'), opt('--out'), int(opt('--ss', 1)); BENCH = '--bench' in A; os.makedirs(OUT, exist_ok=True)
inf = gpu.types.GPUShaderCreateInfo(); io = gpu.types.GPUStageInterfaceInfo('ci'); io.smooth('VEC2', 'vuv'); inf.vertex_in(0, 'VEC2', 'pos'); inf.vertex_out(io)
for i, n in enumerate(('sceneTex', 'depthTex', 'params')): inf.sampler(i, 'FLOAT_2D', n)
inf.fragment_out(0, 'VEC4', 'outc'); inf.vertex_source('void main() { vuv = pos; gl_Position = vec4(pos, 0.0, 1.0); }'); inf.fragment_source(open(os.path.join(HERE, os.environ.get('SING', 'singularity15.glsl')), encoding='utf-8').read())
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
# The chamber's two materials, in the terms of the game's own PBRTransparent template (all plain material parameters or constant textures): base opacity, FresnelTightness, opacity
# multiplier (SpecularBaseColor.a), metalness, specular colour, base colour.
GLASS = dict(C1=dict(a0=.012, tight=.80, mult=.80, m=.15, s=(.90, .95, 1.0), base=(.80, .90, 1.0)), C2=dict(a0=.045, tight=.50, mult=1.0, m=.20, s=(.60, .92, 1.0), base=(.06, .36, .46)))      # low metalness: a metallic pane would mirror the core's own light over the dark well
def oit(bg, z, core, info, k, layers, gm):
    """The game's transparent resolve (TBuffer.hlsli, WeightedOITCendos + ResolveOIT.hlsl) for the core and the two visible faces of the glass: no sorting, so no order to get wrong."""
    h, w = bg.shape[:2]; W = lambda d: np.clip((1 + d / 200) ** -8., .01, 1); R = np.array(k['rot'], np.float32); q = lambda v: (R.T @ np.array(v, np.float32)).astype(np.float32); ctr = np.array(k['ctr']); pos, fw, rt, u = q(np.array(info['pos']) - ctr), q(info['fwd']), q(info['right']), q(info['up'])
    a = core[..., 3:]; wc = W(np.linalg.norm(pos)); acc, A, rev = core[..., :3] * wc, a * wc, 1 - a
    if gm:
        x = ((np.arange(w, dtype=np.float32) + .5) / w * 2 - 1)[None, :, None]; y = -((np.arange(h, dtype=np.float32) + .5) / h * 2 - 1)[:, None, None] * h / w; off_ = rt * x + u * y
        o, d = (pos + off_ * info['ortho'] / 2, np.broadcast_to(fw, off_.shape)) if info['ortho'] else (np.broadcast_to(pos, off_.shape), fw + off_ * info['tan'])
        n_ = np.linalg.norm(d, axis=2, keepdims=True); d = d / n_; cz = 1 / n_ if not info['ortho'] else np.ones_like(n_); aa = np.maximum((d[..., :2] ** 2).sum(2, keepdims=True), 1e-9); bb = (o[..., :2] * d[..., :2]).sum(2, keepdims=True); g = k['glass']; gm = GLASS[gm]
        for face, R_, sg in (('near', g['ro'], -1), ('far', g['ri'], 1)):
            D = bb * bb - aa * ((o[..., :2] ** 2).sum(2, keepdims=True) - R_ * R_); t = (-bb + sg * np.sqrt(np.maximum(D, 0))) / aa; p = o + d * t; zc = t * cz; hit = (D > 0) & (t > 0) & (np.abs(p[..., 2:]) < g['h']) & (zc < z)
            vn = np.clip(np.abs((p[..., :2] * d[..., :2]).sum(2, keepdims=True)) / R_, 0, 1); fr = np.exp2((-5.55473 * vn / gm['tight'] - 6.98316) * vn * gm['tight']) * gm['mult']; f = np.clip(gm['a0'] + (1 - gm['a0']) * fr, 0, 1) * hit
            F0 = .04 * .5 * gm['mult']; fs = F0 + (1 - F0) * np.exp2((-5.55473 * vn - 6.98316) * vn); spec, dif = layers[face]; add = (spec * (fs * (1 - gm['m']) + np.array(gm['s'], np.float32) * gm['m']) * f + dif * np.array(gm['base'], np.float32) * (1 - gm['m']) * gm['a0'] * hit).astype(np.float32)
            al = np.maximum(f, np.minimum(np.linalg.norm(add, axis=2, keepdims=True), .1)); al = np.where(al < 1e-4, 0, al); wt = W(np.maximum(zc, 0)); acc = acc + add * wt * (al > 0); A = A + al * wt; rev = rev * (1 - al)
    return (bg * rev + acc / np.maximum(A, 1e-2) * np.where(A > 0, np.maximum(1 - rev, 1e-2), 0)).astype(np.float32)
def run(lin, z, info, st, off, read=True, layers=None, gm=None):
    """One pass per core, nearest last."""
    h, w = lin.shape[:2] if lin is not None else run.sz
    if lin is not None: run.lin, run.z = lin, z; run.t = [tex(np.dstack([lin, np.ones((h, w, 1), np.float32)]), 'RGBA16F'), tex(z, 'R32F')]; run.sz = (h, w)
    cs = info['cores'] or [dict(ctr=[0, 0, .15], rb=1, kind=0)]
    for i, k in enumerate(cs):
        s = st if info['cores'] else STILL['off']; P = np.zeros((1, 8, 4), np.float32); P[0, 0] = (w, h, 0, h / w); R = np.array(k.get('rot', np.eye(3))); q = lambda v: R.T @ np.array(v); P[0, 1] = (*q(np.array(info['pos']) - k['ctr']), info['ortho']); P[0, 2] = (*q(info['fwd']), info['tan']); P[0, 3] = (*q(info['right']), s['ph'] + 7.3 * i); P[0, 4, :3] = q(info['up'])      # camera in the machine's own frame
        P[0, 5] = (s['form'], s['fall'], s['act'], s['fill']); P[0, 6] = (0, 0, 0, k['rb'] / .42); P[0, 7] = (k['kind'], bool(gm) and k['kind'] == 7, *k.get('tips', (0, 0))); pt = tex(P, 'RGBA32F')
        with off.bind():
            SH.bind(); SH.uniform_sampler('sceneTex', run.t[0]); SH.uniform_sampler('depthTex', run.t[1]); SH.uniform_sampler('params', pt); BAT.draw(SH)
            if not read: continue
            b = gpu.state.active_framebuffer_get().read_color(0, 0, w, h, 4, 0, 'FLOAT'); b.dimensions = w * h * 4; o = np.array(b, np.float32).reshape(h, w, 4)[::-1]
            if k['kind'] == 7: o = oit(run.lin, run.z, o, info, k, layers, gm)
            o = o[..., :3]; run.lin = o
        if i < len(cs) - 1: run.t[0] = tex(np.dstack([o, np.ones((h, w, 1), np.float32)]), 'RGBA16F')
    return o if read else None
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
def compose(stem, st, env='studio', core=True, gm=None):
    e = ENV[env]; f = lambda s: rd(f'{IN}/{stem}_{s}.exr'); 
    lin = f('studio') * e[0] + f('strip') * np.array(STRIP_COL, np.float32) * STRIP_GAIN * st['strip'] * e[1]
    if core: lin = lin + f('core') * CORE_GAIN * st['light'] * np.array(CORE_COL, np.float32)
    z = rd(f'{IN}/{stem}_studio.exr', True); lin, z = big(lin), big(z); h, w = lin.shape[:2]
    layers = {}
    for face in ('near', 'far') if gm else (): layers[face] = [big(f(f'g{face}_studio_{q}') * e[0] + f(f'g{face}_core_{q}') * CORE_GAIN * st['light'] * np.array(CORE_COL, np.float32)) for q in ('spec', 'dif')]
    return run(lin, np.minimum(z, 1e4), json.load(open(f'{IN}/{stem}.json')), st if core else STILL['off'], off(w, h), layers=layers, gm=gm)
if BENCH:      # cost of one core pass, GPU finished by a 1 px read
    for a in [x for x in A if x != '--bench']:
        a, gm = (a.split('+') + [None])[:2]; c = compose(a, STILL['warp'], gm=gm); h, w = run.sz; info = json.load(open(f'{IN}/{a}.json'))
        def loop(st, n=80):
            t = time.perf_counter()
            for i in range(n): run(None, None, info, st, off(w, h), False, gm=gm)
            with off(w, h).bind(): gpu.state.active_framebuffer_get().read_color(0, 0, 1, 1, 4, 0, 'FLOAT')
            return (time.perf_counter() - t) / n * 1000
        loop(STILL['off']); print(f"BENCH {a} {w}x{h}: core {loop(STILL['warp']) - loop(STILL['off']):.3f} ms")
else:
    import math
    def alone(az, el, st, kind=0, n=700, dist=4.7, tan=.13, read=True):      # the core by itself before a dim grid (technical sheet, stability test)
        a, e = math.radians(az), math.radians(el); d = np.array((math.sin(a) * math.cos(e), -math.cos(a) * math.cos(e), math.sin(e))); rt = np.array((math.cos(a), math.sin(a), 0)); n *= SS
        if alone.k != n: g = np.mgrid[0:n, 0:n] / n * 24; m = (np.minimum(np.abs(g - np.round(g)).min(0), 1) < .02)[..., None]; alone.s = np.where(m, .05, .012).astype(np.float32).repeat(3, 2); alone.z = np.full((n, n, 1), 1e4, np.float32); alone.k = n
        return run(alone.s, alone.z, dict(pos=list(d * dist), fwd=list(-d), right=list(rt), up=list(np.cross(d, rt)), ortho=0, tan=tan, cores=[dict(ctr=[0, 0, 0], rb=.42, kind=kind)]), st, off(n, n))
    alone.k = 0
    for a in A:
        if a[0] == '@': q = a[1:].split(':'); az, el = (float(v) for v in q[0].split('_')); save(f'{OUT}/{q[2]}.png', grade(alone(az, el, STILL[q[1]], int(q[3])))); continue
        q = a.split(':') + [''] * 5; save(f'{OUT}/{q[2] or q[0]}.png', grade(compose(q[0], STILL[q[1] or 'ready'], q[3] or 'studio', gm=q[4] if q[4] in GLASS else None)))
