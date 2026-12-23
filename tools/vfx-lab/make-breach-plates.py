# Subspace Breach lab plates:
#   - cockpit2: the current test ship's cockpit (recording 2026-12-22 02.12.45, a clean frame before the charge), a mask of its
#     structure, console and HUD (white: never drawn over nor sampled), and the sky behind it inpainted from the windows;
#   - three backgrounds shared by every view (?bg=dark|nebula|planet): a very dark starfield (the hardest case), a bright
#     nebula, and a lit planet. Output: planning/vfx-lab/plates/ (960 x 600).
import os, subprocess
import numpy as np
from PIL import Image, ImageDraw

repo = os.path.abspath(os.path.join(os.path.dirname(__file__), '..', '..'))
out = os.path.join(repo, 'planning', 'vfx-lab', 'plates')
video = os.path.join(os.path.expanduser('~'), 'Videos', 'NVIDIA', 'SpaceEngineers2', 'SpaceEngineers2 2026.12.22 - 02.12.45.41.mp4')
W, H = 960, 600
rng = np.random.default_rng(7)


def frame(t):
    cmd = ['ffmpeg', '-v', 'error', '-ss', str(t), '-i', video, '-frames:v', '1', '-vf', f'scale={W}:{H}', '-f', 'rawvideo',
           '-pix_fmt', 'rgb24', '-']
    return np.frombuffer(subprocess.run(cmd, capture_output=True, check=True).stdout, np.uint8).reshape(H, W, 3)


def box(a, r):
    for axis in (0, 1):
        pad = [(0, 0)] * a.ndim
        pad[axis] = (r, r)
        c = np.cumsum(np.pad(a, pad, mode='edge'), axis=axis, dtype=np.float64)
        c = np.insert(c, 0, 0, axis=axis)
        n = a.shape[axis]
        a = (np.take(c, range(2 * r + 1, 2 * r + 1 + n), axis=axis) - np.take(c, range(0, n), axis=axis)) / (2 * r + 1)
    return a


def inpaint(img, known):
    sky = img.astype(np.float64).copy()
    for _ in range(600):
        if known.all():
            break
        k = known.astype(np.float64)
        num = np.stack([box(sky[..., c] * k, 2) for c in range(3)], -1)
        den = box(k, 2)[..., None]
        grow = (den[..., 0] > 1e-3) & ~known
        sky[grow] = (num / np.maximum(den, 1e-6))[grow]
        known = known | grow
    return np.clip(sky, 0, 255).astype(np.uint8)


# ---- cockpit2: the windows (sky) drawn by hand on the clean frame; everything else is structure, console or HUD
plate = frame(0.3)
WINDOWS = [
    [(290, 165), (670, 165), (670, 343), (290, 343)],                       # front
    [(140, 0), (448, 0), (448, 92), (240, 92)], [(516, 0), (822, 0), (722, 92), (516, 92)],   # roof
    [(0, 48), (206, 150), (206, 372), (0, 368)],                    # left side
    [(960, 48), (754, 150), (754, 372), (960, 368)],                # right side
    [(252, 374), (344, 374), (344, 468), (300, 478), (256, 420)],           # low left
    [(616, 374), (708, 374), (704, 420), (660, 478), (616, 468)],           # low right
]
m = Image.new('L', (W, H), 255)
for poly in WINDOWS:
    ImageDraw.Draw(m).polygon(poly, fill=0)
mask = box(np.asarray(m, np.float64) / 255, 1)
Image.fromarray(plate).save(os.path.join(out, 'cockpit2.png'))
Image.fromarray((mask * 255).astype(np.uint8)).save(os.path.join(out, 'cockpit2-mask.png'))
Image.fromarray(inpaint(plate, box(mask, 3) < 0.01)).save(os.path.join(out, 'cockpit2-sky.png'))
print('cockpit2 structure share %.3f' % mask.mean())


# ---- backgrounds
def stars(density=0.0011, gain=1.0):
    img = np.zeros((H, W, 3))
    n = int(W * H * density)
    ys, xs = rng.uniform(0, H, n), rng.uniform(0, W, n)
    b = np.minimum(rng.pareto(2.2, n) * 0.18 + 0.05, 1.6) * gain
    tint = np.array([[0.8, 0.88, 1.0], [1.0, 0.95, 0.85], [0.9, 0.95, 1.0]])[rng.integers(0, 3, n)]
    yy, xx = np.mgrid[-2:3, -2:3]
    for y, x, v, t in zip(ys, xs, b, tint):
        iy, ix = int(y), int(x)
        g = np.exp(-((yy - (y - iy - 0.5)) ** 2 + (xx - (x - ix - 0.5)) ** 2) / (0.5 + 0.5 * v))
        y0, y1, x0, x1 = max(iy - 2, 0), min(iy + 3, H), max(ix - 2, 0), min(ix + 3, W)
        img[y0:y1, x0:x1] += (g[y0 - iy + 2:y1 - iy + 2, x0 - ix + 2:x1 - ix + 2, None] * v) * t
    return img


def fbm(scale, octaves=5, seed=0):
    r = np.random.default_rng(seed)
    acc = np.zeros((H, W))
    amp = 1.0
    for o in range(octaves):
        s = max(int(scale / 2 ** o), 2)
        g = r.normal(size=(H // s + 3, W // s + 3))
        up = np.asarray(Image.fromarray(g.astype(np.float32)).resize((W + 3 * s, H + 3 * s), Image.BILINEAR))[:H, :W]
        acc += box(box(up, max(s // 2, 1)), max(s // 2, 1)) * amp * 1.6
        amp *= 0.55
    return acc


def save(name, lin):
    srgb = np.clip(lin, 0, 1) ** (1 / 2.2)
    Image.fromarray((srgb * 255).astype(np.uint8)).save(os.path.join(out, f'sky-{name}.png'))
    print(name, 'mean %.1f' % (srgb.mean() * 255))


base = stars()
save('dark', base * 0.55 + 0.0004)

neb = fbm(220, 5, 3)
neb2 = fbm(120, 4, 5)
cloud = np.clip(neb * 0.55 + 0.25, 0, None) ** 2.2
lin = base * 0.8 + cloud[..., None] * np.array([0.10, 0.12, 0.16]) * 0.9
lin += (np.clip(neb2, 0, None) ** 3)[..., None] * cloud[..., None] * np.array([0.35, 0.16, 0.22]) * 0.9
save('nebula', lin)

yy, xx = np.mgrid[0:H, 0:W].astype(np.float64)
cx, cy, R = 690, 170, 210
d = np.sqrt((xx - cx) ** 2 + (yy - cy) ** 2) / R
inside = d < 1
nz = np.sqrt(np.clip(1 - d ** 2, 0, 1))
nx, ny = (xx - cx) / R, (yy - cy) / R
light = np.clip(-0.55 * nx - 0.35 * ny + 0.76 * nz, 0, 1)
bands = 0.5 + 0.5 * np.sin(ny * 9 + 1.5 * fbm(60, 3, 11) * 0.6)
surface = np.array([0.42, 0.30, 0.22])[None, None, :] * (0.7 + 0.5 * bands[..., None])
planet = surface * (light[..., None] ** 0.9) * 0.9
rim = np.exp(-((d - 1.0) / 0.035) ** 2) * np.clip(-0.55 * nx - 0.35 * ny + 0.4, 0, 1)
lin = base * 0.6 * (~inside)[..., None] + planet * inside[..., None] + rim[..., None] * np.array([0.35, 0.55, 0.9]) * 0.6
save('planet', lin)
