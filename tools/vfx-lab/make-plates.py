# Builds the VFX lab's background plates from gameplay recordings: for each view, one clean normal-space frame (the
# background the effects bend) and a ship mask (white = ship, cockpit or HUD: never drawn over nor sampled).
# External views: the ship outline is drawn by hand (polygon, plate pixels): flat dark sky is as still as the hull during warp,
# so no automatic measure separates them reliably. Cockpit: pixels that stay still during warp and are lit in the plate (the
# frame and console; the dark sky through the glass is not), plus the console below. Output: planning/vfx-lab/plates/<view>.png, <view>-mask.png (960 x 600).
import os, subprocess, sys
import numpy as np
from PIL import Image

repo = os.path.abspath(os.path.join(os.path.dirname(__file__), '..', '..'))
videos = os.path.join(os.path.expanduser('~'), 'Videos', 'NVIDIA', 'SpaceEngineers2')
out = os.path.join(repo, 'planning', 'vfx-lab', 'plates')
W, H = 960, 600

# view: (recording, clean frame time, warp stretch start, end)
VIEWS = {
    'rear':    ('SpaceEngineers2 2026.12.21 - 14.54.41.31.mp4', 1.0, 6.0, 11.5),
    'side':    ('SpaceEngineers2 2026.12.21 - 14.54.41.31.mp4', 14.9, 19.5, 28.0),
    'cockpit': ('SpaceEngineers2 2026.12.19 - 19.35.44.26.mp4', 4.0, 9.0, 13.5),
}


def frames(video, start, length, fps):
    cmd = ['ffmpeg', '-v', 'error', '-ss', str(start), '-t', str(length), '-i', video,
           '-vf', f'fps={fps},scale={W}:{H}', '-f', 'rawvideo', '-pix_fmt', 'rgb24', '-']
    raw = subprocess.run(cmd, capture_output=True, check=True).stdout
    return np.frombuffer(raw, np.uint8).reshape(-1, H, W, 3)


def box(a, r):
    # box blur of radius r (separable, edge-clamped)
    for axis in (0, 1):
        pad = [(0, 0), (0, 0)]
        pad[axis] = (r, r)
        p = np.pad(a, pad, mode='edge')
        c = np.cumsum(p, axis=axis, dtype=np.float64)
        c = np.insert(c, 0, 0, axis=axis)
        n = a.shape[axis]
        a = (np.take(c, range(2 * r + 1, 2 * r + 1 + n), axis=axis) - np.take(c, range(0, n), axis=axis)) / (2 * r + 1)
    return a


SHIPS = {
    'rear': [(447, 322), (496, 322), (497, 378), (505, 383), (540, 388), (545, 410), (543, 455), (520, 458), (500, 452), (498, 470),
             (485, 483), (465, 483), (456, 470), (455, 452), (440, 458), (415, 455), (410, 420), (412, 392), (440, 383), (447, 378)],
    'side': [(314, 410), (320, 398), (338, 390), (360, 383), (380, 377), (405, 372), (425, 345), (432, 322), (485, 320), (490, 345),
             (500, 368), (501, 382), (495, 400), (470, 418), (440, 433), (420, 445), (395, 452), (370, 456), (345, 452), (330, 440), (318, 430)],
}

# cockpit frame struts (polyline, width) and solid parts (console, side interior, HUD boxes), plate pixels
COCKPIT_STRUTS = [
    ([(130, 0), (258, 222)], 14), ([(382, 0), (424, 214), (432, 335)], 14), ([(610, 0), (568, 214), (560, 335)], 14),
    ([(823, 0), (722, 222)], 14), ([(0, 172), (253, 218)], 24), ([(253, 222), (727, 222)], 28), ([(727, 220), (960, 192)], 24),
    ([(253, 222), (322, 347)], 14), ([(242, 222), (105, 362)], 14), ([(727, 222), (862, 347)], 14), ([(735, 226), (628, 340)], 14),
    ([(0, 278), (104, 366)], 14), ([(862, 347), (960, 340)], 12),
]
COCKPIT_SOLID = [
    [(0, 362), (105, 362), (300, 330), (700, 330), (960, 395), (960, 600), (0, 600)],
    [(0, 28), (228, 28), (228, 58), (0, 58)], [(250, 272), (312, 272), (312, 304), (250, 304)],
]

os.makedirs(out, exist_ok=True)
for view, (name, clean, a, b) in VIEWS.items():
    video = os.path.join(videos, name)
    plate = frames(video, clean, 0.05, 30)[0]
    seq = frames(video, a, b - a, 12).astype(np.float32) / 255
    lum = seq @ np.array([0.2126, 0.7152, 0.0722], np.float32)
    # Space streams past: over a few seconds of warp a streak or a fold of aurora crosses almost every sky pixel, so the sky's
    # brightness range is wide; the ship's stays narrow relative to its own brightness (its light only pulses).
    lo, hi, med = np.percentile(lum, 8, axis=0), np.percentile(lum, 92, axis=0), np.median(lum, axis=0)
    rel = (hi - lo) / (med + 0.06)
    still = box((rel < 0.55).astype(np.float64), 2)                    # stable pixels, a little smoothed
    if view in SHIPS:
        from PIL import ImageDraw
        m = Image.new('L', (W, H), 0)
        ImageDraw.Draw(m).polygon(SHIPS[view], fill=255)
        mask = box(np.asarray(m, np.float64) / 255, 1)
    else:
        from PIL import ImageDraw
        m = Image.new('L', (W, H), 0)
        d = ImageDraw.Draw(m)
        for line, width in COCKPIT_STRUTS:
            d.line(line, fill=255, width=width)
        for poly in COCKPIT_SOLID:
            d.polygon(poly, fill=255)
        mask = box(np.asarray(m, np.float64) / 255, 1)
    Image.fromarray(plate).save(os.path.join(out, f'{view}.png'))
    sky, known = plate.astype(np.float64), box(mask, 4) < 0.01   # inpaint from a margin clear of the hull
    for _ in range(400):
        if known.all(): break
        k = known.astype(np.float64)
        num = np.stack([box(sky[..., c] * k, 2) for c in range(3)], -1)
        den = box(k, 2)[..., None]
        grow = (den[..., 0] > 1e-3) & ~known
        sky[grow] = (num / np.maximum(den, 1e-6))[grow]
        known = known | grow
    Image.fromarray(np.clip(sky, 0, 255).astype(np.uint8)).save(os.path.join(out, f'{view}-sky.png'))
    Image.fromarray((mask * 255).astype(np.uint8)).save(os.path.join(out, f'{view}-mask.png'))
    print(view, 'ship share %.3f' % mask.mean())
