# HUD concept mockups (design only, nothing here is implemented in the plugin).
#   python tools/make-hud-concepts.py
# Reads planning/previews/hud-concepts/_source (a real SE2 HUD capture with the pasted countdown and panel removed by
# tools/make-hud-base.py, two real warp frames) and writes planning/previews/hud-concepts/{A,B,C}-*/ plus the overview sheets.
# Native look values come from the plugin's own measurements (research note 15.x/18.x: BottomRight 502x236 at (1398,944) at
# 1920x1200, Primary #94AFB6, 16 px small text, 8 px spacing, black translucent bodies with a Primary edge and chamfered corners).
# The game's font is Noto Sans, which is not installed here: Segoe UI stands in for it, Bahnschrift for the warning title.
import math
from pathlib import Path
import numpy as np
from PIL import Image, ImageDraw, ImageFilter, ImageFont, ImageChops

ROOT = Path(__file__).resolve().parent.parent
OUT = ROOT / "planning" / "previews" / "hud-concepts"
SRC = OUT / "_source"
W, H, S = 1920, 1200, 2          # canvas size, supersampling

PRIMARY = (148, 175, 182)
WHITE = (240, 244, 246)
ACCENT = {0: (83, 217, 232), 1: (100, 149, 255), 2: (177, 140, 255)}     # Warp I cyan, II electric blue, III violet (SubspaceHudModel.Accent)
AMBER, ORANGE, RED = (255, 176, 32), (255, 122, 26), (255, 59, 48)
WARN = (240, 118, 56)                                                   # the user's collision reference: orange-red title

FONT = "C:/Windows/Fonts/"


def font(name, size):
    f = ImageFont.truetype(FONT + name, int(size * S))
    return f


def head(size, weight="SemiBold"):
    f = ImageFont.truetype(FONT + "bahnschrift.ttf", int(size * S))
    f.set_variation_by_name(weight)
    return f


REG, SEMI, BOLD, LIGHT = "segoeui.ttf", "seguisb.ttf", "segoeuib.ttf", "segoeuisl.ttf"
if not Path(FONT + SEMI).exists():
    SEMI = BOLD


class Canvas:
    """Supersampled overlay: crisp layer plus a glow layer, composited over the background."""

    def __init__(self):
        self.top = Image.new("RGBA", (W * S, H * S), (0, 0, 0, 0))
        self.d = ImageDraw.Draw(self.top)
        self.glow = Image.new("RGBA", (W * S, H * S), (0, 0, 0, 0))
        self.g = ImageDraw.Draw(self.glow)

    # -- primitives (coordinates in 1920x1200 space)
    @staticmethod
    def sc(p):
        return [(x * S, y * S) for x, y in p]

    def chamfer(self, x, y, w, h, cut=9, cuts=(1, 1, 1, 1)):
        a, b, c, d = (cut * k for k in cuts)
        return [(x + a, y), (x + w - b, y), (x + w, y + b), (x + w, y + h - c), (x + w - c, y + h), (x + d, y + h), (x, y + h - d), (x, y + a)]

    def panel(self, x, y, w, h, cut=9, fill=(4, 9, 14, 176), edge=PRIMARY + (205,), width=1.6, cuts=(1, 1, 1, 1), accent=None):
        pts = self.sc(self.chamfer(x, y, w, h, cut, cuts))
        self.d.polygon(pts, fill=fill)
        self.d.line(pts + [pts[0]], fill=edge, width=int(width * S), joint="curve")
        if accent:
            self.glowline(pts + [pts[0]], accent, 1.0, 0.45)

    def glowline(self, pts, colour, width, alpha, blur=7):
        self.g.line(pts, fill=colour + (int(255 * alpha),), width=int(width * S * 3), joint="curve")

    def line(self, p0, p1, colour, width=1.5, alpha=255):
        self.d.line(self.sc([p0, p1]), fill=colour + (alpha,), width=max(1, int(width * S)))

    def text(self, x, y, s, f, fill=WHITE, anchor="ls", tracking=0.0, alpha=255, glow=None):
        fill4 = fill + (alpha,)
        if tracking == 0:
            self.d.text((x * S, y * S), s, font=f, fill=fill4, anchor=anchor)
            if glow:
                self.g.text((x * S, y * S), s, font=f, fill=glow + (150,), anchor=anchor)
            return
        total = sum(f.getlength(ch) for ch in s) + tracking * S * (len(s) - 1)
        cx = x * S - (total / 2 if anchor[0] == "m" else total if anchor[0] == "r" else 0)
        for ch in s:
            self.d.text((cx, y * S), ch, font=f, fill=fill4, anchor="l" + anchor[1])
            if glow:
                self.g.text((cx, y * S), ch, font=f, fill=glow + (150,), anchor="l" + anchor[1])
            cx += f.getlength(ch) + tracking * S

    def width(self, s, f, tracking=0.0):
        return (sum(f.getlength(ch) for ch in s) + tracking * S * (len(s) - 1)) / S if tracking else f.getlength(s) / S

    def bar(self, x, y, w, h, frac, colour, edge=PRIMARY, glow=False):
        pts = self.sc([(x, y), (x + w, y), (x + w, y + h), (x, y + h)])
        self.d.polygon(pts, fill=(0, 0, 0, 120))
        fw = max(0, (w - 4) * frac)
        if fw > 0:
            self.d.rectangle([(x + 2) * S, (y + 2) * S, (x + 2 + fw) * S, (y + h - 2) * S], fill=colour + (255,))
            if glow:
                self.g.rectangle([(x + 2) * S, (y + 2) * S, (x + 2 + fw) * S, (y + h - 2) * S], fill=colour + (200,))
        self.d.line(pts + [pts[0]], fill=edge + (210,), width=int(1.4 * S))

    def composite(self, bg):
        glow = self.glow.filter(ImageFilter.GaussianBlur(9 * S))
        glow2 = self.glow.filter(ImageFilter.GaussianBlur(3 * S))
        layer = Image.alpha_composite(Image.alpha_composite(Image.new("RGBA", glow.size, (0, 0, 0, 0)), glow), glow2)
        full = Image.alpha_composite(layer, self.top).resize((W, H), Image.LANCZOS)
        return Image.alpha_composite(bg.convert("RGBA"), full).convert("RGB")


# ---------------------------------------------------------------- icons

def icon_vortex(c, cx, cy, r, colour, alpha=255):
    """Subspace charge icon: two tilted orbital rings round a core (the plugin's orbital/vortex icon)."""
    for tilt, wdt in ((0.38, 1.7), (0.38, 1.7)):
        pass
    pts = []
    for i in range(0, 361, 6):
        t = math.radians(i)
        pts.append((cx + r * math.cos(t), cy + r * 0.42 * math.sin(t)))
    for rot in (-28, 28):
        ca, sa = math.cos(math.radians(rot)), math.sin(math.radians(rot))
        rp = [(cx + (px - cx) * ca - (py - cy) * sa, cy + (px - cx) * sa + (py - cy) * ca) for px, py in pts]
        c.d.line(c.sc(rp), fill=colour + (alpha,), width=int(1.7 * S), joint="curve")
    c.d.ellipse([(cx - 2.6) * S, (cy - 2.6) * S, (cx + 2.6) * S, (cy + 2.6) * S], fill=colour + (alpha,))


def icon_clock(c, cx, cy, r, colour):
    c.d.ellipse([(cx - r) * S, (cy - r) * S, (cx + r) * S, (cy + r) * S], outline=colour + (255,), width=int(1.6 * S))
    c.d.line(c.sc([(cx, cy), (cx, cy - r * 0.62)]), fill=colour + (255,), width=int(1.6 * S))
    c.d.line(c.sc([(cx, cy), (cx + r * 0.5, cy + r * 0.2)]), fill=colour + (255,), width=int(1.6 * S))


def icon_speed(c, cx, cy, r, colour):
    for k in range(3):
        o = (k - 1) * r * 0.62
        c.d.line(c.sc([(cx + o - r * 0.35, cy - r * 0.7), (cx + o + r * 0.35, cy), (cx + o - r * 0.35, cy + r * 0.7)]),
                 fill=colour + (255 - k * 55,), width=int(1.9 * S), joint="curve")


def icon_warning(c, cx, cy, r, colour, glow=False):
    pts = [(cx, cy - r), (cx + r * 0.95, cy + r * 0.78), (cx - r * 0.95, cy + r * 0.78)]
    p = c.sc(pts)
    c.d.line(p + [p[0]], fill=colour + (255,), width=int(max(2.0, r * 0.14) * S), joint="curve")
    c.d.line(c.sc([(cx, cy - r * 0.3), (cx, cy + r * 0.28)]), fill=colour + (255,), width=int(max(2.0, r * 0.14) * S))
    c.d.ellipse([(cx - r * 0.08) * S, (cy + r * 0.5) * S, (cx + r * 0.08) * S, (cy + r * 0.66) * S], fill=colour + (255,))
    if glow:
        c.g.line(p + [p[0]], fill=colour + (190,), width=int(r * 0.4 * S), joint="curve")


def icon_info(c, cx, cy, r, colour):
    c.d.ellipse([(cx - r) * S, (cy - r) * S, (cx + r) * S, (cy + r) * S], outline=colour + (255,), width=int(1.6 * S))
    c.d.line(c.sc([(cx, cy - r * 0.05), (cx, cy + r * 0.5)]), fill=colour + (255,), width=int(1.8 * S))
    c.d.ellipse([(cx - 1.4) * S, (cy - r * 0.55) * S, (cx + 1.4) * S, (cy - r * 0.55 + 2.8) * S], fill=colour + (255,))


def icon_check(c, cx, cy, r, colour):
    c.d.ellipse([(cx - r) * S, (cy - r) * S, (cx + r) * S, (cy + r) * S], outline=colour + (255,), width=int(1.6 * S))
    c.d.line(c.sc([(cx - r * 0.45, cy), (cx - r * 0.1, cy + r * 0.4), (cx + r * 0.5, cy - r * 0.35)]), fill=colour + (255,), width=int(2 * S), joint="curve")


# ---------------------------------------------------------------- the shared central elements

DIGITS = {
    # angular thin numerals on a 0..1 x 0..1 box (the plugin's countdown style)
    "3": [[(0.0, 0.0), (0.82, 0.0), (1.0, 0.14), (1.0, 0.36), (0.84, 0.5), (0.3, 0.5)], [(0.84, 0.5), (1.0, 0.64), (1.0, 0.86), (0.82, 1.0), (0.0, 1.0)]],
    "2": [[(0.0, 0.0), (0.82, 0.0), (1.0, 0.14), (1.0, 0.36), (0.84, 0.5), (0.0, 0.5), (0.0, 1.0), (1.0, 1.0)]],
    "1": [[(0.2, 0.0), (0.7, 0.0), (0.7, 1.0)]],
}


def countdown(c, digit, level):
    colour = ACCENT[level]
    h = 200
    w = 0.62 * h
    ox, oy = 960 - w / 2, 545 - h / 2
    for stroke in DIGITS[digit]:
        pts = c.sc([(ox + px * w, oy + py * h) for px, py in stroke])
        c.g.line(pts, fill=colour + (255,), width=int(22 * S), joint="curve")
        c.d.line(pts, fill=colour + (255,), width=int(15 * S), joint="curve")
        c.d.line(pts, fill=(250, 252, 255, 255), width=int(8 * S), joint="curve")
    c.text(960, 712, "INITIATING SUBSPACE DRIVE", SEMI_F(22), (232, 238, 255), "ms", tracking=3.4, glow=colour)


_f_cache = {}


def SEMI_F(size):
    key = ("semi", size)
    if key not in _f_cache:
        _f_cache[key] = font(SEMI, size)
    return _f_cache[key]


def F(name, size):
    key = (name, size)
    if key not in _f_cache:
        _f_cache[key] = font(name, size)
    return _f_cache[key]


def collision_warning(c):
    """The user's reference: warning triangle, COLLISION THREAT between hairlines, Emergency braking beneath, orange-red."""
    cx, y0 = 960, 430
    icon_warning(c, cx, y0 + 18, 27, WARN, glow=True)
    title = head(37, "SemiBold")
    tw = c.width("COLLISION THREAT", title, 5.2)
    c.text(cx, y0 + 96, "COLLISION THREAT", title, WARN, "ms", tracking=5.2, glow=WARN)
    gap = 26
    for sgn in (-1, 1):
        x0 = cx + sgn * (tw / 2 + gap)
        x1 = x0 + sgn * 120
        c.line((x0, y0 + 82), (x1, y0 + 82), WARN, 1.6, 215)
    c.text(cx, y0 + 140, "Emergency braking", F(REG, 26), (244, 142, 92), "ms", tracking=0.8)


# ---------------------------------------------------------------- the obstacle (existing red threat highlight, shown for context)

def rock_layer(cx, cy, rx, ry, seed=7):
    rng = np.random.default_rng(seed)
    size = (W, H)
    ang = np.linspace(0, 2 * np.pi, 720, endpoint=False)
    r = np.ones_like(ang)
    for k in range(2, 11):
        r += rng.uniform(0.02, 0.11) / (k ** 0.8) * np.sin(k * ang + rng.uniform(0, 6.3))
    pts = [(cx + rx * rr * math.cos(a), cy + ry * rr * math.sin(a)) for a, rr in zip(ang, r)]
    mask = Image.new("L", size, 0)
    ImageDraw.Draw(mask).polygon(pts, fill=255)
    # surface: layered value noise sized to the rock itself (fine detail), light from the upper left
    yy, xx = np.mgrid[0:H, 0:W].astype(np.float32)
    tex = np.zeros((H, W), np.float32)
    bw, bh = int(rx * 2.6), int(ry * 2.6)
    x0, y0 = int(cx - bw / 2), int(cy - bh / 2)
    for cells, amp in ((5, 1.0), (11, 0.6), (26, 0.38), (60, 0.24), (130, 0.14)):
        small = rng.random((cells + 2, cells + 2)).astype(np.float32)
        up = np.asarray(Image.fromarray((small * 255).astype(np.uint8)).resize((bw, bh), Image.BICUBIC), np.float32) / 255
        tex[y0:y0 + bh, x0:x0 + bw] += amp * up
    tex /= 2.4
    shade = np.clip(0.85 - ((xx - cx) / rx) * 0.38 - ((yy - cy) / ry) * 0.30, 0.2, 1.1)
    col = np.stack([58 + 80 * tex, 44 + 66 * tex, 40 + 58 * tex], -1) * shade[..., None]
    rock = Image.fromarray(np.clip(col, 0, 255).astype(np.uint8)).convert("RGBA")
    rock.putalpha(mask)
    # the threat highlight: red contact rim that follows the silhouette, soft outer glow
    m = np.asarray(mask, np.float32) / 255
    inner = np.asarray(mask.filter(ImageFilter.MinFilter(9)), np.float32) / 255
    rim = np.clip(m - inner, 0, 1)
    rimimg = Image.fromarray((rim * 255).astype(np.uint8))
    glow = rimimg.filter(ImageFilter.GaussianBlur(10))
    lay = Image.new("RGBA", size, (0, 0, 0, 0))
    gl = Image.new("RGBA", size, (255, 52, 36, 0))
    gl.putalpha(glow.point(lambda v: min(255, int(v * 2.2))))
    lay = Image.alpha_composite(lay, gl)
    lay = Image.alpha_composite(lay, rock)
    edge = Image.new("RGBA", size, (255, 90, 70, 0))
    edge.putalpha(rimimg.filter(ImageFilter.GaussianBlur(1.2)).point(lambda v: min(255, int(v * 1.3))))
    return Image.alpha_composite(lay, edge)


# ---------------------------------------------------------------- backgrounds and the native HUD

def load(name):
    return Image.open(SRC / name).convert("RGB")


BASE = None


def base():
    global BASE
    if BASE is None:
        BASE = load("base-notoggles-1920x1200.png")
    return BASE


SPRITE = None


def toggles():
    global SPRITE
    if SPRITE is None:
        SPRITE = Image.open(SRC / "toggles-sprite.png").convert("RGBA")
    return SPRITE


def feather_paste(dst, src, box, feather=7):
    x0, y0, x1, y1 = box
    m = Image.new("L", (x1 - x0, y1 - y0), 0)
    ImageDraw.Draw(m).rectangle([feather, feather, x1 - x0 - feather, y1 - y0 - feather], fill=255)
    m = m.filter(ImageFilter.GaussianBlur(feather / 2))
    dst.paste(src.crop(box), (x0, y0), m)


def key_paste(dst, src, boxes, lo=185):
    """White hairlines and text of the native HUD (brackets, scale, hints), keyed by brightness and lifted onto a new background."""
    a = np.asarray(src, np.float32)
    lum = a.mean(axis=2)
    sat = a.max(axis=2) - a.min(axis=2)
    alpha = np.clip((lum - lo) / 40, 0, 1) * (sat < 80)
    m = np.zeros((H, W), np.float32)
    for x0, y0, x1, y1 in boxes:
        m[y0:y1, x0:x1] = alpha[y0:y1, x0:x1]
    mm = Image.fromarray((m * 255).astype(np.uint8)).filter(ImageFilter.MaxFilter(3))
    dst.paste(src, (0, 0), mm)


def background(kind):
    if kind == "base":
        return base().copy()
    frame = {"warp": "frame-warp-ii-blue-1280x800.jpg", "emergency": "frame-emergency-amber-1280x800.jpg"}[kind]
    bg = load(frame).resize((W, H), Image.LANCZOS)
    if kind == "emergency":
        a = np.asarray(bg, np.float32)
        a = a * np.array([1.0, 0.82, 0.78]) * 0.92            # darker, amber-crimson grade
        bg = Image.fromarray(np.clip(a, 0, 255).astype(np.uint8))
    hud = base()
    feather_paste(bg, hud, (15, 1012, 325, 1198))                    # bottom-left status box
    feather_paste(bg, hud, (522, 1100, 1398, 1196), 5)               # hotbar strip
    feather_paste(bg, hud, (1500, 1004, 1908, 1200))                 # bottom-right status body, G/A/mass text
    feather_paste(bg, hud, (18, 62, 448, 120), 5)                    # mission progress
    key_paste(bg, hud, [(655, 395, 770, 805), (1150, 395, 1270, 805), (1285, 490, 1312, 706), (604, 494, 634, 706),
                        (535, 1034, 1380, 1068), (526, 1076, 690, 1100)])
    return bg


# ---------------------------------------------------------------- shared HUD pieces

def draw_toggles(bg, y):
    bg.paste(toggles(), (1662, int(y)), toggles())


def spd_tile(c, value, level=None, tone="ok", tag=None):
    """The native SPD readout (left of the crosshair), redrawn; a warp tag below is option A's addition."""
    edge = PRIMARY
    if tag and level is not None:
        edge = ACCENT[level] if tone == "ok" else ORANGE
    wd = max(106, c.width(value, F(REG, 19)) + 24)
    c.panel(608 - wd, 572, wd, 58, cut=4, fill=(0, 0, 0, 118), edge=(240, 244, 246, 235) if not tag else edge + (235,), width=1.5)
    c.text(600, 595, "SPD", F(REG, 19), WHITE, "rs")
    c.text(600, 621, value, F(REG, 19), WHITE, "rs")


def toast(c, x, y, title, body, kind="info", w=450):
    colour = {"info": PRIMARY, "ok": (110, 200, 150), "warn": AMBER, "bad": ORANGE, "warp": ACCENT[1]}[kind]
    h = 70
    c.panel(x, y, w, h, cut=8, fill=(4, 9, 14, 190), edge=PRIMARY + (170,), width=1.4)
    c.d.rectangle([x * S, (y + 9) * S, (x + 4) * S, (y + h - 9) * S], fill=colour + (255,))
    cx, cy = x + 38, y + h / 2
    if kind == "warn" or kind == "bad":
        icon_warning(c, cx, cy, 14, colour)
    elif kind == "ok":
        icon_check(c, cx, cy, 13, colour)
    elif kind == "warp":
        icon_vortex(c, cx, cy, 15, colour)
    else:
        icon_info(c, cx, cy, 13, colour)
    c.text(x + 72, y + 30, title, F(BOLD if False else SEMI, 20), WHITE)
    c.text(x + 72, y + 53, body, F(REG, 16), PRIMARY)
    return h


def toast_stack(c, items):
    y = 22
    for title, body, kind in items:
        y += toast(c, 1450, y, title, body, kind) + 10


# ---------------------------------------------------------------- status panels, by option

STATES = {
    "normal": None,
    "charging": dict(level=1, phase="CHARGING", chip="CHARGING", speed_kms=None, kmh="0 km/h", pct=72, sc=4320, endurance="13:43", rng="8,230 km", tone="ok", extra="ENGAGE −21 SC"),
    "warp": dict(level=1, phase="ACTIVE", chip="IN SUBSPACE", speed_kms=10.0, kmh="36,000 km/h", pct=65, sc=3900, endurance="12:23", rng="7,430 km", tone="ok", extra=""),
    "brake": dict(level=1, phase="BRAKING", chip="BRAKING", speed_kms=4.8, kmh="17,280 km/h", pct=64, sc=3840, endurance="STOPPING", rng="—", tone="warn", extra=""),
}
LEVEL_NAME = ["WARP I", "WARP II", "WARP III"]


def tone_colour(st):
    return ORANGE if st["tone"] == "warn" else ACCENT[st["level"]]


def kms(st):
    return "—" if st["speed_kms"] is None else f"{st['speed_kms']:.1f} km/s"


def panel_B(c, st, creative):
    """Option B: dedicated compact panel, top right under the native toast stack (toasts end near y 245 with three shown)."""
    x, y, w, h = 1606, 262, 294, 188
    col = tone_colour(st)
    c.panel(x, y, w, h, cut=10, accent=col if st["tone"] == "warn" else None)
    # header: level and state
    icon_vortex(c, x + 26, y + 28, 12, col)
    c.text(x + 48, y + 35, LEVEL_NAME[st["level"]], F(BOLD, 20), col)
    c.text(x + w - 14, y + 34, st["chip"], F(SEMI, 14), col if st["tone"] == "warn" else PRIMARY, "rs", tracking=1.2)
    c.line((x + 12, y + 50), (x + w - 12, y + 50), PRIMARY, 1.0, 120)
    # speed
    c.text(x + 16, y + 92, kms(st), F(BOLD, 34), WHITE if st["speed_kms"] is not None else (150, 160, 165))
    c.text(x + w - 14, y + 90, "EFFECTIVE SPEED", F(REG, 12), PRIMARY, "rs", tracking=0.8)
    # charge bar
    by = y + 108
    c.text(x + 16, by + 14, "SC", F(REG, 17), WHITE)
    barw = 150
    pct = 100 if creative else st["pct"]
    c.bar(x + 46, by + 2, barw, 14, pct / 100, col, glow=True)
    c.text(x + w - 14, by + 15, "∞" if creative else f"{st['pct']}%", F(SEMI, 18), WHITE, "rs")
    if st["extra"] and not creative:
        c.text(x + 46, by + 33, st["extra"], F(REG, 12), PRIMARY, tracking=0.8)
    else:
        c.text(x + 46, by + 33, "UNLIMITED (CREATIVE)" if creative else f"{st['sc']:,} SC REMAINING", F(REG, 12), PRIMARY, tracking=0.8)
    # duration and range
    c.line((x + 12, y + 150), (x + w - 12, y + 150), PRIMARY, 1.0, 120)
    icon_clock(c, x + 24, y + 168, 8, PRIMARY)
    c.text(x + 42, y + 174, "∞" if creative else st["endurance"], F(SEMI, 19), WHITE)
    c.text(x + w - 14, y + 174, "∞" if creative else st["rng"], F(REG, 17), WHITE if st["rng"] != "—" or creative else PRIMARY, "rs")


def panel_C(c, st, creative):
    """Option C: the native bottom-right status frame grows three rows upward in its own row style; toggles ride on top."""
    x, right = 1607, 1900
    h3 = 54 * 3
    top = 1013 - h3
    col = tone_colour(st)
    # glass block continuing the native body upward, frame edge, accent spine marking the warp section
    pts = c.sc(c.chamfer(x, top, right - x, h3 + 3, 16, (1, 0, 0, 0)))
    c.d.polygon(pts, fill=(4, 9, 14, 236))
    c.d.line(pts[:3] + [(pts[3][0], pts[3][1])], fill=PRIMARY + (205,), width=int(1.6 * S))
    c.d.line([pts[0], pts[7], (x * S, (1013) * S)], fill=PRIMARY + (205,), width=int(1.6 * S))
    c.d.rectangle([(x + 1) * S, (top + 22) * S, (x + 4) * S, 1008 * S], fill=col + (255,))
    c.g.rectangle([(x + 1) * S, (top + 22) * S, (x + 4) * S, 1008 * S], fill=col + (150,))
    c.line((x + 6, 1013), (right, 1013), PRIMARY, 1.0, 140)
    c.line((1687, top + 12), (1687, 1008), PRIMARY, 1.0, 120)        # the native icon/value column divider continues
    rows = [top + 36, top + 36 + 54, top + 36 + 108]
    # row 1: level + effective speed
    icon_speed(c, 1664, rows[0] - 6, 11, col)
    c.text(1700, rows[0] - 1, LEVEL_NAME[st["level"]], F(BOLD, 19), col)
    c.text(1885, rows[0] - 1, kms(st), F(SEMI, 22), WHITE if st["speed_kms"] is not None else (150, 160, 165), "rs")
    # row 2: charge bar like the native resource bars
    icon_vortex(c, 1664, rows[1] - 6, 12, col)
    pct = 100 if creative else st["pct"]
    c.bar(1725, rows[1] - 15, 108, 17, pct / 100, col, glow=True)
    c.text(1885, rows[1] - 1, "∞" if creative else f"{st['pct']}%", F(SEMI, 17), WHITE, "rs")
    # row 3: remaining duration and range
    icon_clock(c, 1664, rows[2] - 6, 10, PRIMARY)
    c.text(1700, rows[2] - 1, "∞" if creative else st["endurance"], F(SEMI, 20), WHITE)
    c.text(1885, rows[2] - 1, "∞ km" if creative else st["rng"], F(REG, 17), WHITE if (st["rng"] != "—" or creative) else PRIMARY, "rs")
    if st["extra"] and not creative:
        c.text(1750, rows[1] + 15, st["extra"], F(REG, 11.5), PRIMARY, tracking=0.8)
    if st["tone"] == "warn":
        c.text(1725, rows[1] + 15, "BRAKING", F(SEMI, 11.5), ORANGE, tracking=1.2)
    return h3


def panel_A(c, st, creative):
    """Option A: no new panel. The native SPD readout gets a level tag; one SC row joins the native bottom-right box."""
    x, right = 1607, 1900
    h1 = 54
    top = 1013 - h1
    col = tone_colour(st)
    pts = c.sc(c.chamfer(x, top, right - x, h1 + 3, 16, (1, 0, 0, 0)))
    c.d.polygon(pts, fill=(4, 9, 14, 236))
    c.d.line(pts[:3] + [(pts[3][0], pts[3][1])], fill=PRIMARY + (205,), width=int(1.6 * S))
    c.d.line([pts[0], pts[7], (x * S, 1013 * S)], fill=PRIMARY + (205,), width=int(1.6 * S))
    c.line((x + 6, 1013), (right, 1013), PRIMARY, 1.0, 140)
    c.line((1687, top + 12), (1687, 1008), PRIMARY, 1.0, 120)
    y = top + 38
    icon_vortex(c, 1664, y - 6, 12, col)
    pct = 100 if creative else st["pct"]
    c.bar(1725, y - 15, 76, 17, pct / 100, col, glow=True)
    c.text(1813, y - 1, "∞" if creative else f"{st['pct']}%", F(SEMI, 16), WHITE, "ls")
    c.text(1887, y - 1, "∞" if creative else (st["endurance"] if st["endurance"] != "STOPPING" else "STOP"), F(SEMI, 16), col if st["tone"] == "warn" else PRIMARY, "rs")
    return h1


def spd_tag(c, st, level):
    col = tone_colour(st)
    label = LEVEL_NAME[st["level"]] + (" · BRAKING" if st["tone"] == "warn" else (" · CHARGING" if st["phase"] == "CHARGING" else ""))
    wd = c.width(label, F(SEMI, 15), 1.0) + 18
    x1 = 607
    c.panel(x1 - wd, 636, wd, 24, cut=4, fill=(0, 0, 0, 130), edge=col + (230,), width=1.3)
    c.text(x1 - 9, 653, label, F(SEMI, 15), col, "rs", tracking=1.0)


# ---------------------------------------------------------------- one mockup

def render(option, state, creative=False):
    st = STATES[state]
    kind = {"normal": "base", "charging": "base", "warp": "warp", "brake": "emergency"}[state]
    bg = background(kind)
    c = Canvas()
    ext = 0
    # right column first (it moves the toggles)
    if st is not None:
        if option == "A":
            ext = panel_A(c, st, creative)
        elif option == "C":
            ext = panel_C(c, st, creative)
    if state == "brake":
        bg = Image.alpha_composite(bg.convert("RGBA"), rock_layer(975, 668, 92, 70)).convert("RGB")
    draw_toggles(bg, 905 - ext)
    # SPD tile
    if st is None:
        spd_tile(c, "0 km/h")
    else:
        spd_tile(c, st["kmh"] if option != "C" or True else st["kmh"], st["level"], st["tone"], tag=(option == "A"))
        if option == "A":
            spd_tag(c, st, st["level"])
    if option == "B" and st is not None:
        panel_B(c, st, creative)
    # notifications (native toast stack) and the central elements
    if state == "charging":
        toast_stack(c, [("Warp II selected", "Cruise 10.0 km/s · est. 13:43", "warp")])
        countdown(c, "2", st["level"])
    elif state == "warp":
        toast_stack(c, [("Subspace engaged", "Warp II · 10.0 km/s", "warp")])
    elif state == "brake":
        collision_warning(c)
    return c.composite(bg)


NAMES = {"A": "A-minimal-native-integration", "B": "B-compact-status-panel", "C": "C-integrated-engineering-hud"}
FILES = {"normal": "1-normal-flight-warp-inactive", "charging": "2-charging-countdown", "warp": "3-active-warp-II", "brake": "4-emergency-braking-collision-threat"}


def main():
    OUT.mkdir(parents=True, exist_ok=True)
    shots = {}
    for opt in "ABC":
        (OUT / NAMES[opt]).mkdir(exist_ok=True)
        for state in FILES:
            im = render(opt, state)
            im.save(OUT / NAMES[opt] / f"{FILES[state]}.png", optimize=True)
            shots[(opt, state)] = im
            print(opt, state)
    # Creative: unlimited duration, Warp II active
    for opt in "ABC":
        render(opt, "warp", creative=True).save(OUT / NAMES[opt] / "3b-active-warp-II-creative-unlimited.png", optimize=True)
        shots[(opt, "creative")] = render(opt, "warp", creative=True)
    overview(shots)
    notification_sheet()
    details()


def overview(shots):
    tw, th = 640, 400
    pad, label_h, head_h = 14, 28, 60
    cols = ["normal", "charging", "warp", "brake"]
    titles = {"normal": "1  Normal flight", "charging": "2  Charging countdown", "warp": "3  Active Warp II", "brake": "4  Emergency braking"}
    rows = [("A", "A · Minimal native integration"), ("B", "B · Dedicated compact status panel"), ("C", "C · Integrated engineering HUD")]
    sheet = Image.new("RGB", (pad + 4 * (tw + pad), head_h + 3 * (th + label_h + pad + 22)), (14, 18, 24))
    d = ImageDraw.Draw(sheet)
    f = ImageFont.truetype(FONT + SEMI, 20)
    g = ImageFont.truetype(FONT + REG, 16)
    d.text((pad, 18), "Warp HUD concepts · real SE2 HUD capture · design only, nothing implemented", font=ImageFont.truetype(FONT + BOLD, 24), fill=(235, 240, 244))
    for i, key in enumerate(cols):
        pass
    for r, (opt, label) in enumerate(rows):
        y = head_h + r * (th + label_h + pad + 22)
        d.text((pad, y + 2), label, font=f, fill=(148, 175, 182))
        for i, key in enumerate(cols):
            x = pad + i * (tw + pad)
            sheet.paste(shots[(opt, key)].resize((tw, th), Image.LANCZOS), (x, y + label_h))
            d.text((x + 4, y + label_h + th + 3), titles[key], font=g, fill=(200, 210, 216))
    sheet.save(OUT / "overview-comparison.png", optimize=True)
    print("overview")


def notification_sheet():
    """Routine notifications in the native right-hand toast stack (all eight proposed messages, three tones)."""
    bg = background("base")
    c = Canvas()
    items = [
        ("Warp II selected", "Cruise 10.0 km/s · est. 13:43", "warp"),
        ("Subspace engaged", "Warp II · 10.0 km/s", "warp"),
        ("Warp level changed", "Warp II → Warp III · 30.0 km/s", "warp"),
        ("Subspace disengaged", "Normal deceleration · stopped", "ok"),
        ("Charge cancelled", "Key released before the countdown ended", "info"),
        ("Insufficient Subspace Charge", "Needs 21 SC · 12 SC available", "warn"),
        ("Generator unavailable", "Subspace Field Generator is switched off", "warn"),
        ("Warp stopped · physics safety", "Unexpected ship motion, not an obstacle", "bad"),
    ]
    # two columns of four, each a stack as the game would show it (the native stack holds a few at a time)
    for col, chunk in enumerate((items[:4], items[4:])):
        y = 22
        for title, body, kind in chunk:
            y += toast(c, 1010 + col * 460, y, title, body, kind) + 10
    c.text(24, 1170, "Native toast stack (top right, 450 px wide): proposed routine notifications. Each replaces its predecessor of the same kind; none repeats the central countdown or collision warning.",
           F(REG, 17), WHITE)
    c.composite(bg).save(OUT / "notifications-native-toast-catalogue.png", optimize=True)


def details():
    """Detail crops at 2x for inspection: the three panel designs in the states that matter, and the central warning."""
    states = ["charging", "warp", "brake"]
    boxes = {"A": [(1560, 880, 1920, 1200), (440, 540, 660, 680)], "B": [(1560, 230, 1920, 470)], "C": [(1560, 700, 1920, 1200)]}
    tiles = []
    for opt in "ABC":
        for state in states:
            im = Image.open(OUT / NAMES[opt] / f"{FILES[state]}.png")
            for box in boxes[opt]:
                tiles.append((opt, state, im.crop(box)))
    # one sheet per option
    for opt in "ABC":
        mine = [t for t in tiles if t[0] == opt]
        cw = max(t[2].width for t in mine)
        chh = max(t[2].height for t in mine)
        per = len(boxes[opt])
        sheet = Image.new("RGB", (len(states) * (cw * 2 + 16) + 16, per * (chh * 2 + 16) + 16), (14, 18, 24))
        for i, (o, state, tile) in enumerate(mine):
            col, row = i // per, i % per
            sheet.paste(tile.resize((tile.width * 2, tile.height * 2), Image.LANCZOS), (16 + col * (cw * 2 + 16), 16 + row * (chh * 2 + 16)))
        sheet.save(OUT / NAMES[opt] / "detail-charging-warp-braking-2x.png", optimize=True)
    # the shared central warning
    im = Image.open(OUT / NAMES["B"] / f"{FILES['brake']}.png").crop((560, 380, 1360, 800))
    ref = Image.open(SRC / "user-reference-collision-threat.png").convert("RGB")
    ref = ref.resize((int(ref.width * 420 / ref.height), 420), Image.LANCZOS)
    sheet = Image.new("RGB", (im.width + ref.width + 48, 460), (14, 18, 24))
    sheet.paste(ref, (16, 20))
    sheet.paste(im, (ref.width + 32, 20))
    d = ImageDraw.Draw(sheet)
    d.text((16, 440), "Left: your reference. Right: adapted to the real HUD (same hierarchy, Bahnschrift title, restrained glow).", font=ImageFont.truetype(FONT + REG, 15), fill=(148, 175, 182))
    sheet.save(OUT / "central-collision-warning-vs-reference.png", optimize=True)


if __name__ == "__main__":
    main()
