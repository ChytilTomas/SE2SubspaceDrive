# Icons: the approved real-time cores put into the passes of icons.py, on a transparent background.   blender ... --python icons_comp.py -- --in DIR --out DIR [--ss 1] [--state charge] stem:name[:glass] ...
# The picture is composed over black and over white: the difference is the exact coverage, also where a core or the glass lies over empty background.
import os, sys
HERE = os.path.dirname(os.path.abspath(__file__)); _s = open(os.path.join(HERE, 'comp.py'), encoding='utf-8').read(); exec(compile(_s[:_s.index('if BENCH:')], os.path.join(HERE, 'comp.py'), 'exec'))
STATE, EXPO, GLOW, LIT = opt('--state', 'charge'), float(opt('--expo', 1.0)), float(opt('--glow', .5)), float(opt('--lit', 1.0))
def alpha(p): b = oiio.ImageBuf(p); a = b.get_pixels(oiio.FLOAT); n = list(b.spec().channelnames); return a[..., [next(i for i, c in enumerate(n) if c == 'A' or c.endswith('Combined.A'))]]
for q in A:
    stem, name, gm = (q.split(':') + ['', ''])[:3]; st = STILL[STATE]; a0 = alpha(f'{IN}/{stem}_studio.exr'); _rd = rd; out = []
    for white in (0, 1):
        def rd(p, depth=False): c = _rd(p, depth); return c + white * (1 - a0) if not depth and p.endswith('_studio.exr') else c * LIT if not depth and p.endswith('_core.exr') else c
        out.append(compose(stem, st, gm=gm or None).copy())
    rd = _rd; c, w = out; a = np.clip(1 - (w - c).mean(2, keepdims=True), 0, 1); h, wd = c.shape[:2]; k = max(wd // 250, 1)
    s = box(np.minimum(c, 5), k); b = np.maximum(s - .9, 0) * np.clip((s[..., 2:] - s[..., :1]) / np.maximum(s[..., 2:], .01) * 2.2, 0, 1); c = c + up((blur(b, 1.3) * .22 + blur(b, 4) * .08) * GLOW, h, wd)      # the previews' energy-only glow, held back
    a = np.clip(np.maximum(a, 1 - np.exp(-1.2 * c.max(2, keepdims=True))), 0, 1); c = c / np.maximum(a, 1e-3) * EXPO; c = (c * (2.51 * c + .03)) / (c * (2.43 * c + .59) + .14); c = np.clip(c, 0, 1) ** (1 / 2.2)
    a[a < .004] = 0; o = np.dstack([np.where(a > 0, c, 0), a]).astype(np.float32); f = oiio.ImageBuf(oiio.ImageSpec(wd, h, 4, oiio.UINT8)); f.set_pixels(oiio.ROI.All, np.ascontiguousarray(o)); f.write(f'{OUT}/{name}.png'); print('VIEW', name)
