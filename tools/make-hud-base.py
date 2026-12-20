# Builds a clean "normal flight, warp inactive" base from the earlier mockup screenshot (a real SE2 HUD capture, 1587x991):
# removes the pasted countdown and warp panel, puts the native toggle row back directly above the native status box,
# redraws the native crosshair, and upscales to 1920x1200 (the resolution the HUD geometry in the research note is measured at).
import cv2, numpy as np
src = cv2.imread('planning/previews/hud-concepts/_source/earlier-mockup-real-hud-1587x991.png')
h, w = src.shape[:2]
img = src.copy()

def inpaint(img, mask, r=6):
    return cv2.inpaint(img, mask, r, cv2.INPAINT_TELEA)

# 1. countdown numeral + caption: bright / purple pixels inside the box, grown to catch the glow
mask = np.zeros((h, w), np.uint8)
x0, y0, x1, y1 = 640, 330, 950, 596
roi = img[y0:y1, x0:x1].astype(np.int16)
lum = roi.mean(axis=2)
b, g, r = roi[..., 0], roi[..., 1], roi[..., 2]
purple = (b - g > 9) & (r - g > -2)
m = ((lum > 118) | purple).astype(np.uint8) * 255
m = cv2.dilate(m, np.ones((5, 5), np.uint8), iterations=4)
mask[y0:y1, x0:x1] = m
img = inpaint(img, mask, 7)
# the inpainted patch is smooth: lay real star-field texture from the clear sky above over the hull of the removed numeral
hull = cv2.convexHull(cv2.findNonZero(mask))
cm = np.zeros((h, w), np.uint8)
cv2.fillConvexPoly(cm, hull, 255)
cm = cv2.erode(cm, np.ones((5, 5), np.uint8))
dy = -265
srcpatch = np.zeros_like(img); srcpatch[:h + dy] = img[-dy:]
srcpatch = np.roll(img, -dy, axis=0)
ys_, xs_ = np.where(cm > 0)
center = (int((xs_.min() + xs_.max()) / 2), int((ys_.min() + ys_.max()) / 2))
img = cv2.seamlessClone(srcpatch, img, cm, center, cv2.NORMAL_CLONE)

# 2. native toggle row (y 622..672, x 1370..1575) moves down onto the native frame; the pasted panel (y 676..795) goes
toggles = src[618:676, 1366:1580].copy()
pan = np.zeros((h, w), np.uint8)
pan[612:798, 1306:1587] = 255
img = inpaint(img, pan, 9)
# soften the patch seam: blend inpainted region with a blurred copy of itself to keep nebula grain
blur = cv2.GaussianBlur(img, (0, 0), 3)
grain = (src.astype(np.float32) - cv2.GaussianBlur(src, (0, 0), 3).astype(np.float32))
ys, xs = np.where(pan > 0)
rng = np.random.default_rng(3)
noise = rng.normal(0, 3.0, img.shape).astype(np.float32)
img = img.astype(np.float32)
img[ys, xs] = blur[ys, xs] + noise[ys, xs]
img = np.clip(img, 0, 255).astype(np.uint8)
# 2b. the SPD tile (native flight readout, left of the crosshair) is removed and redrawn per state by the compositor
tile = np.zeros((h, w), np.uint8)
tile[466:526, 410:508] = 255
img = inpaint(img, tile, 5)

# toggle sprite: four chamfered buttons cut out of the source (source px 1376..1570, 630..668), alpha from a chamfered polygon
cut = 5
sprites = []
for x0, x1 in ((1376, 1417), (1428, 1469), (1480, 1521), (1531, 1572)):
    sprites.append((x0, x1))
sheet_w = 1572 - 1376 + 4
spr = np.zeros((42, sheet_w, 4), np.uint8)
for x0, x1 in sprites:
    bw = x1 - x0
    m = np.zeros((42, sheet_w), np.uint8)
    off = x0 - 1376 + 2
    pts = np.array([[cut, 0], [bw - cut, 0], [bw, cut], [bw, 40 - cut], [bw - cut, 40], [cut, 40], [0, 40 - cut], [0, cut]], np.int32) + [off, 1]
    cv2.fillPoly(m, [pts], 255)
    full = np.zeros((42, sheet_w, 3), np.uint8)
    xs0 = max(0, x0 - 2)
    piece = src[629:671, xs0:min(w, x1 + 2)]
    full[:, off - (x0 - xs0): off - (x0 - xs0) + piece.shape[1]] = piece
    sel = m > 0
    spr[..., :3][sel] = full[sel]
    spr[..., 3][sel] = 255
spr = cv2.resize(spr, None, fx=1920 / w, fy=1200 / h, interpolation=cv2.INTER_LANCZOS4)
cv2.imwrite('planning/previews/hud-concepts/_source/toggles-sprite.png', spr)

# 3. upscale to 1920x1200, redraw the native crosshair (small ring and dot) over the cleaned centre
big = cv2.resize(img, (1920, 1200), interpolation=cv2.INTER_LANCZOS4)
cx, cy = int(793 * 1920 / w), int(498 * 1200 / h)
ov = big.copy()
cv2.circle(ov, (cx, cy), 12, (235, 235, 235), 2, cv2.LINE_AA)
cv2.circle(ov, (cx, cy), 2, (235, 235, 235), -1, cv2.LINE_AA)
big = cv2.addWeighted(ov, 0.85, big, 0.15, 0)
cv2.imwrite('planning/previews/hud-concepts/_source/base-notoggles-1920x1200.png', big)
print('ok', big.shape)
