# Original tiling materials of the generator family (calculated here, nothing sampled from the game). Copper: GenCopperWound, eight turns of round enamelled wire across v,
# and GenCopperBar, smooth drawn conductor. The windings of all three sizes use them, so a turn is as sharp on the 5 m coil as on the 1.5 m one.
#   python tools/make-generator-tiles.py   -> mod/SubspaceDrive/Assets/Generator/Textures/Shared/*.png, read by tools/make-generator-mod.py and tools/blender/render_game.py
import os
import numpy as np
from PIL import Image
OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'mod', 'SubspaceDrive', 'Assets', 'Generator', 'Textures', 'Shared'); os.makedirs(OUT, exist_ok=True)
N, TURNS = 1024, 8
rng = np.random.default_rng(50)
def noise(fu, fv, seed):
    """Tiling value noise, 0..1: fu x fv cells over the texture, smooth steps between them."""
    g = np.random.default_rng(seed).random((fv, fu)); a = (np.arange(N) + .5) / N
    def ax(f): x = a * f; i = np.floor(x).astype(int); t = x - i; return i % f, (i + 1) % f, t * t * (3 - 2 * t)
    v0, v1, tv = ax(fv); u0, u1, tu = ax(fu); r0 = g[v0][:, u0] * (1 - tu) + g[v0][:, u1] * tu; r1 = g[v1][:, u0] * (1 - tu) + g[v1][:, u1] * tu
    return r0 * (1 - tv[:, None]) + r1 * tv[:, None]
def save(name, a, colour=False):
    a = np.clip(a, 0, 1)
    if colour: a = np.where(a <= .0031308, a * 12.92, 1.055 * a ** (1 / 2.4) - .055)
    Image.fromarray((np.clip(a, 0, 1) * 255 + .5).astype(np.uint8)[::-1]).save(os.path.join(OUT, name + '.png'), optimize=True)      # v runs up
def write(stem, h, tone, rough, ao):
    """h: height in texture widths. Tangent-space normal, OpenGL (+Y up), like the baked maps."""
    du, dv = ((np.roll(h, -1, k) - np.roll(h, 1, k)) * N / 2 for k in (1, 0)); n = np.stack([-du, -dv, np.ones_like(h)], -1); n /= np.linalg.norm(n, axis=-1, keepdims=True)
    save(stem + '_normal', n * .5 + .5); save(stem + '_albedo', np.array((.46, .165, .066)) * tone[..., None], True); save(stem + '_roughness', rough); save(stem + '_ao', ao)
v = np.broadcast_to(((np.arange(N) + .5) / N)[:, None], (N, N)); drawn = noise(3, 512, 1) * .5 + noise(5, 256, 2) * .3 + noise(9, 128, 3) * .2 - .5      # fine lines along the wire
soft = noise(6, 8, 4) - .5
t = v * TURNS; k = np.floor(t).astype(int) % TURNS; x = (t - np.floor(t)) * 2 - 1
wobble = (noise(4, 8, 5) - .5) * .03; x = np.clip(x + wobble, -1, 1); c = np.sqrt(np.maximum(1 - (x * .985) ** 2, 0))      # round wire, laid not quite perfectly
turn = np.array([.98, 1.06, .93, 1.02, .90, 1.05, .96, 1.08])[k]; rt = np.array([.0, .03, -.02, .02, .04, -.03, .01, -.01])[k]; gap = np.clip((1 - np.abs(x)) / .30, 0, 1); gap = gap * gap * (3 - 2 * gap)
write('GenCopperWound', c * .80 * .5 / TURNS, turn * (1 + drawn * .16 + soft * .10) * (.42 + .58 * gap), .36 + rt + drawn * .14 + soft * .08 + (1 - gap) * .16, .30 + .70 * gap)
write('GenCopperBar', drawn * .00025, 1 + drawn * .12 + soft * .14, .36 + drawn * .12 + soft * .10, np.ones((N, N)))
# Plates: 1 m per tile (1024 texels per metre), values of the bake classes paint, gun and steel (gen_hybrid.py EXTRA_MATS), so a tiled middle meets its baked edge unseen.
# Constant colour and micro surface in roughness, as in kit_parts.py make_bake_material; drawn lines of the metals along u.
def grain(fu, fv, seed): g = noise(fu, fv, seed) * .65 + noise(fu * 2, fv * 2, seed + 1) * .35; return np.clip((g - .5) / .36, -1, 1)
fbm = lambda f, seed: (noise(f, f, seed) * .55 + noise(f * 2, f * 2, seed + 1) * .28 + noise(f * 4, f * 4, seed + 2) * .17 - .5) * 2
for name, col, rough, k, a in (('GenPaint', (.30, .306, .315), .46, .035, grain(260, 260, 20)), ('GenGunmetal', (.075, .078, .086), .47, .045, grain(9, 416, 30)), ('GenSteel', (.46, .465, .47), .36, .045, grain(9, 416, 40))):
    paint = name == 'GenPaint'; soft = fbm(22 if paint else 4, 60 + len(name)); tone = 1 + fbm(3, 70 + len(name)) * .02
    save(name + '_albedo', np.array(col) * tone[..., None], True); save(name + '_roughness', rough + a * k + soft * (.05 if paint else .02))
print('wrote', sorted(os.listdir(OUT)))
