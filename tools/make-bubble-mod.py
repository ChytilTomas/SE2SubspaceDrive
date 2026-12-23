"""Generate the warp bubble content in mod/SubspaceDrive/Assets/Bubble and Game/BubbleAssets.cs.

The bubble uses the native SafeZoneField material template (vanilla safe-zone shader: real scene-colour refraction through a
scrolling normal map, emissive pattern coloured by entity data, rim and soft depth-intersection highlight, double-sided,
depth tested). Per style: tileable opacity (emissive filaments) and normal (refractive wavefront) textures, a material, and one
model per ellipsoid aspect. Models are unit ellipsoids along +Z (major semi-axis 1, cross radius 1/aspect), UV u = around,
v = bow (+Z) to stern; the plugin scales them through SafeZoneMeshData.Scale (= major semi-axis in metres).
Run: python tools/make-bubble-mod.py   (deterministic: fixed seeds, uuid5 ids in the project namespace)."""
import base64, hashlib, json, math, os, uuid
import numpy as np
from PIL import Image

NS = uuid.UUID('6f1a3c52-5d0b-4c2e-9a77-5b3e2d9c1a10')
def g(name): return str(uuid.uuid5(NS, name))

REPO = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..')
ROOT = os.path.join(REPO, 'mod', 'SubspaceDrive', 'Assets', 'Bubble')
N = 1024
ASPECTS = (1.0, 1.6, 2.5, 4.0)
OPACITY_PRESET = 'aec7f8f1-5e57-44e8-8e16-b372e8109cca'   # CommonPreset_BC4_UNORM (vanilla safe-zone opacity)
NR_PRESET = '91156de7-286c-4574-8b47-7ef12981f5a6'        # PBRMaterialTemplate_NormalRoughnessTexture
ENGINE_FIELD_STATE = '6566e25c-7571-4f2b-b74b-3298226a80e6'   # Engine material state "SafeZoneField" (template for ours)
MOD_PROJECT = '5d483f83-906e-5885-a86d-5d54d3bbf8e7'          # mod/SubspaceDrive/SubspaceDrive.vrgproj
# Mod material states: the engine safe-zone vertex shader with our pixel shaders (mod/SubspaceDrive/Shaders/subspace).
STATES = {'Field': (f'{MOD_PROJECT}:subspace\\warpfieldvertex.hlsl', 'warpfieldpixel.hlsl'),
          'Lens': (f'{MOD_PROJECT}:subspace\\warplensvertex.hlsl', 'warplenspixel.hlsl'),
          'Core': (f'{MOD_PROJECT}:subspace\\corevertex.hlsl', 'corepixel.hlsl'),      # the 2.5 m generator's singularity
          'Core5': (f'{MOD_PROJECT}:subspace\\corevertex.hlsl', 'core5pixel.hlsl'),    # the redesigned 5 m generator's
          'Core15': (f'{MOD_PROJECT}:subspace\\corevertex.hlsl', 'core15pixel.hlsl')}  # the 1.5 m generator's
CORE_SCALE = 0.4242       # radius (m) of the singularity's drawn sphere: 1 % over the marched one (corepixel.hlsl CORE_R .42), inside the inner ring's .435
CORE5_SCALE = 1.1716      # 5 m: 1 % over core5pixel.hlsl's 1.16 m, inside the inner ring's 1.229 m
CORE15_SCALE = 0.40287    # 1.5 m: 1 % over core15pixel.hlsl's .3987 m (CORE_RX x CORE_K), inside the glass (.458 m); the emitter tips (.384 m) reach into it
CORE_EXPOSURE = 1.5       # brightness of the core's own light in the scene buffer (tune by eye in game)

# style: emissive pattern, wave field, material numbers. Speeds are texcoord units per second (negative V: flow bow -> stern).
# Template ranges (validated at load): RefractiveIndex 0.9..1.1, EmissivityStrength and HighlightStrength 0..10,
# HighlightFalloffPower 0..20, CollisionHighlightDistance 0..0.5, EdgeSmoothness 0..0.3.
# Field (warpfieldpixel.hlsl; one visual family, Warp III as the foundation). Tune here, then regenerate:
#   emis     emission of the soft energy (kept low and similar: levels differ by motion, turbulence and refraction)
#   hl, hlp  faint grazing / contact glow, scaled by the local energy
#   ior      1.0 -> 1.1: share of the electric-blue second layer and of the rare white peaks
#   wave     broad translucent wave strength;  period: seconds between waves (negative: stern -> bow)
#   speed / uv: main energy layer;  speed2 / uv2: second, broader layer
#   warp, freq, thresh, blur: texture turbulence (domain warp px), noise frequency (around, along), sparseness, softness px
#   tilt / rough: the wave normal map (used by the lens ripple; unchanged)
STYLES = {
    'Form':      dict(emis=1.2, hl=0.6, hlp=6.0, ior=1.00, wave=0.35, period=3.0, speed=(0.0, -0.12), uv=(2, 2), speed2=(0.02, -0.07), uv2=(1, 1),
                      warp=8,  freq=(6, 3),  thresh=0.45, blur=(20, 64), tilt=0.18, rough=0.55),
    'Warp1':     dict(emis=1.1, hl=0.5, hlp=6.0, ior=1.03, wave=0.55, period=4.5, speed=(0.0, -0.45), uv=(2, 2), speed2=(0.03, -0.25), uv2=(1, 1),
                      warp=12, freq=(8, 4),  thresh=0.47, blur=(20, 120), tilt=0.40, rough=0.45, nblur=2.5),
    'Warp2':     dict(emis=1.5, hl=0.7, hlp=5.0, ior=1.06, wave=0.75, period=3.5, speed=(0.03, -0.95), uv=(2, 2), speed2=(-0.04, -0.55), uv2=(1, 1),
                      warp=20, freq=(9, 4),  thresh=0.48, blur=(20, 80), tilt=0.70, rough=0.40, nblur=4.0),
    'Warp3':     dict(emis=1.8, hl=0.9, hlp=5.0, ior=1.10, wave=0.95, period=2.6, speed=(0.08, -1.90), uv=(2, 2), speed2=(-0.10, -1.10), uv2=(1, 1),
                      warp=30, freq=(11, 5), thresh=0.50, blur=(15, 52), tilt=1.00, rough=0.35, nblur=3.0),
    'Emergency': dict(emis=2.0, hl=1.0, hlp=5.0, ior=1.00, wave=0.8, period=1.6, speed=(-0.05, -1.20), uv=(2, 2), speed2=(0.07, -0.70), uv2=(1, 1),
                      warp=24, freq=(10, 5), thresh=0.47, blur=(10, 50), tilt=0.80, rough=0.50),
}
# The shader's Scale multiplies the model and also sets the soft-intersection distance (CollisionHighlightDistance x
# EdgeSmoothness x Scale, at most 0.15 Scale). Models are authored at a quarter size, so Scale = 4 x the semi-axis and
# geometry up to 0.6 semi-axes behind the field fades it out: the ship seen through the field stays sharp. The FBX stays at
# unit size (the SDK's LOD budgets follow its surface area); the .model transform applies the quarter scale.
MODEL_UNIT = 0.25

# Warp lens (camera-centred sphere, warplenspixel.hlsl; see its header for how each number is read). Per style:
# ripple = RefractiveIndex, smear = EmissivityStrength, wave = HighlightStrength, keep = HighlightFalloffPower,
# periphery = CollisionHighlightDistance; the wave texture is the style's own, tiled uv and scrolled by speed.
# Lens (warplenspixel.hlsl; see its header). Levels grow in refraction, flow speed and turbulence, not brightness:
#   ior     ripple (|n - 1| x 0.45 of the screen);  smear: radial stretch;  wave: texture wavefront push
#   keep    streak peaks kept (lower = less sparkle);  periphery: stretch exponent / 4 (higher = calmer centre)
#   flow    cycles per second / 10;  flow_len: % of screen height per cycle
#   converge: bulge and twist round the vanishing point, % of screen height
#   bwave / bperiod: broad refractive wavefront push (% of screen height) and seconds between fronts
#   uv / speed: wave texture tiling and scroll
LENS = {
    'Form':      dict(ior=1.02, smear=2.5,  wave=1.0, keep=6.0, periphery=0.30, flow=0.08, flow_len=2.0,  converge=0.3, bwave=0.4, bperiod=6.0,
                      uv=(6, 3),  speed=(0.0, -0.15)),
    'Warp1':     dict(ior=1.05, smear=3.0,  wave=3.0, keep=6.0, periphery=0.30, flow=0.12, flow_len=5.0,  converge=0.6, bwave=1.0, bperiod=4.5,
                      uv=(5, 3),  speed=(0.0, -0.50)),
    'Warp2':     dict(ior=1.04,  smear=6.0, wave=3.0, keep=8.0, periphery=0.30, flow=0.13, flow_len=9.5,  converge=1.0, bwave=2.0, bperiod=3.5,
                      uv=(4, 3),  speed=(0.02, -0.80)),
    'Warp3':     dict(ior=1.065, smear=6.5, wave=4.0, keep=9.0, periphery=0.30, flow=0.27, flow_len=10.0, converge=1.5, bwave=2.4, bperiod=2.6,
                      uv=(6, 4),  speed=(0.05, -1.80)),
    'Emergency': dict(ior=1.08, smear=6.0,  wave=7.0, keep=7.0, periphery=0.30, flow=0.20, flow_len=6.0,  converge=1.0, bwave=2.0, bperiod=1.6,
                      uv=(10, 6), speed=(-0.05, -1.20)),
}
# Environment and streaks per warp level (warplenspixel.hlsl; interpolated by the subspace depth: 0 normal space, 1..3 the levels).
#   tint/dark/influence: sky grade (sRGB hex; darkening and colour influence of the mid-tones, bright stars protected)
#   streak_tint: colour of the luminous streaks;  gain: their brightness (x STREAK_EXPOSURE);  rate: intermediate layer cycles/s (lens material);
#   length: streak length (fraction of the bow -> stern arc);  near_density: share of lanes with an occasional very fast streak.
LEVELS = {
    1: dict(tint='#087E91', dark=0.15, influence=0.15, streak_tint=(0.75, 0.95, 1.00), gain=1.00, rate=0.30, length=0.10, near_density=0.153),
    2: dict(tint='#1745B8', dark=0.30, influence=0.22, streak_tint=(0.70, 0.85, 1.00), gain=1.15, rate=0.50, length=0.14, near_density=0.221),
    3: dict(tint='#5D388C', dark=0.52, influence=0.30, streak_tint=(0.85, 0.75, 1.00), gain=1.30, rate=0.80, length=0.18, near_density=0.289),
}
STREAK_RATE = {'Form': 0.18, 'Warp1': LEVELS[1]['rate'], 'Warp2': LEVELS[2]['rate'], 'Warp3': LEVELS[3]['rate'], 'Emergency': 0.9}
EMERGENCY = dict(tint='#B03A10', dark=0.28, influence=0.12, streak_tint=(1.00, 0.55, 0.25))
GRADE_STAR = (0.45, 1.6)        # luminance range over which bright stars and emissives leave the grade
GRADE_OBSTACLE_SHARE = 0.35     # grade kept next to real obstacles
STREAK_EXPOSURE = 1.5           # streak brightness against the lit scene buffer (HDR): tune by eye
NEAR_BRIGHTNESS = 0.62          # near streaks: brightness against the fine ones (was 1.6, then 0.74) ...
NEAR_WIDTH = 0.024              # ... and thickness in lane widths (was 0.09, then 0.032)

# Subspace aurora (warplenspixel.hlsl). Per level, interpolated by the subspace depth:
#   intensity: brightness;  coverage 0..1: share of the sky with curtains (sparse -> broad);  turbulence: domain warp and swirl;
#   layers: weights of the four layers (broad and slow -> fine and fast; the faster ones join with the level);
#   palette: dark -> light colours by local density;  accent: rare highlights on the filaments.
# Layers (all levels): freq_u curtains round the axis (integer), freq_v length along the travel axis, speed (travel-axis units/s
# of the pattern, bow -> stern; constant per layer: a speed that varied with time would scramble the pattern), amp.
AURORA_ENABLED = True           # False: intensity 0 for every level (comparison); the runtime switch is no-aurora.txt beside the DLL
AURORA_EXPOSURE = 0.6           # against the lit scene buffer (HDR): tune by eye
AURORA_FILAMENTS = 1.0          # brightness of the delicate internal filaments
AURORA_ACCENT_SHARE = 0.5
AURORA_FOLD = 1.1               # irregular folds: shift of the curtains along the axis (cells)
AURORA_SOFT = 0.34              # edge softness of a curtain (smaller = more local contrast)
AURORA_BASE, AURORA_PEAK = 0.30, 0.60   # curtain body vs bright core: contrast without more overall colour
AURORA_LAYERS = [dict(fu=4, fv=1.2, speed=0.030, amp=0.55), dict(fu=6, fv=1.8, speed=0.070, amp=0.85),
                 dict(fu=9, fv=2.6, speed=0.150, amp=0.7), dict(fu=14, fv=3.6, speed=0.280, amp=0.5)]
AURORA = {
    1: dict(intensity=1.20, coverage=0.40, turbulence=0.35, layers=(1.45, 0.65, 0.2, 0.0),
            palette=('#087E91', '#16B8BD', '#75E5E8', '#75E5E8'), accent='#A8F4F0'),
    2: dict(intensity=1.30, coverage=0.45, turbulence=0.65, layers=(0.7, 1.0, 0.6, 0.35),
            palette=('#102D87', '#245DE0', '#21BCE8', '#21BCE8'), accent='#5CE0E8'),
    # Warp III: a little less saturated than the first cut (#50208C .. #D060D0), sparser curtains with darker space between.
    3: dict(intensity=1.65, coverage=0.42, turbulence=1.00, layers=(0.7, 1.0, 1.0, 0.85),
            palette=('#22163D', '#5D388C', '#996FDB', '#CA9CF5'), accent='#C079D0'),
}
AURORA_EMERGENCY = ('#3A0606', '#D01E14', '#FF7A18', '#FFC060')   # dark amber / crimson

def srgb_hex_to_linear(h):
    c = [int(h[i:i + 2], 16) / 255 for i in (1, 3, 5)]
    return [x / 12.92 if x <= 0.04045 else ((x + 0.055) / 1.055) ** 2.4 for x in c]

def write_lens_tuning():
    f3 = lambda v: 'float3(' + ', '.join(f'{x:.5f}' for x in v) + ')'
    f4 = lambda key: 'float4(0, ' + ', '.join(f'{LEVELS[i][key]:.4f}' for i in (1, 2, 3)) + ')'
    a4 = lambda key, on=True: 'float4(0, ' + ', '.join(f'{AURORA[i][key] if on else 0:.4f}' for i in (1, 2, 3)) + ')'
    tint = [srgb_hex_to_linear(LEVELS[i]['tint']) for i in (1, 2, 3)]
    streak = [LEVELS[i]['streak_tint'] for i in (1, 2, 3)]
    lines = [
        f"static const float3 GRADE_TINT[4] = {{ {f3(tint[0])}, {f3(tint[0])}, {f3(tint[1])}, {f3(tint[2])} }};",
        f"static const float3 STREAK_TINT[4] = {{ {f3(streak[0])}, {f3(streak[0])}, {f3(streak[1])}, {f3(streak[2])} }};",
        f"static const float4 GRADE_DARK = {f4('dark')};", f"static const float4 GRADE_INFLUENCE = {f4('influence')};",
        f"static const float4 STREAK_GAIN = {f4('gain')};",
        f"static const float4 STREAK_LENGTH = {f4('length')};",
        f"static const float4 NEAR_DENSITY = {f4('near_density')};",
        f"static const float3 GRADE_EMERGENCY_TINT = {f3(srgb_hex_to_linear(EMERGENCY['tint']))};",
        f"static const float3 GRADE_EMERGENCY_STREAK = {f3(EMERGENCY['streak_tint'])};",
        f"static const float GRADE_EMERGENCY_DARK = {EMERGENCY['dark']};", f"static const float GRADE_EMERGENCY_INFLUENCE = {EMERGENCY['influence']};",
        f"static const float GRADE_STAR_LOW = {GRADE_STAR[0]}, GRADE_STAR_HIGH = {GRADE_STAR[1]};",
        f"static const float AURORA_FOLD = {AURORA_FOLD}, AURORA_SOFT = {AURORA_SOFT}, AURORA_BASE = {AURORA_BASE}, AURORA_PEAK = {AURORA_PEAK};",
        f"static const float NEAR_BRIGHTNESS = {NEAR_BRIGHTNESS}, NEAR_WIDTH = {NEAR_WIDTH};",
        f"static const float AURORA_EXPOSURE = {AURORA_EXPOSURE}, AURORA_FILAMENTS = {AURORA_FILAMENTS}, AURORA_ACCENT_SHARE = {AURORA_ACCENT_SHARE};",
        f"static const float4 AURORA_INTENSITY = {a4('intensity', AURORA_ENABLED)};", f"static const float4 AURORA_COVERAGE = {a4('coverage')};",
        f"static const float4 AURORA_TURBULENCE = {a4('turbulence')};",
        *[f"static const float4 AURORA_W{k} = float4(0, {', '.join(str(AURORA[i]['layers'][k]) for i in (1, 2, 3))});" for k in range(4)],
        "static const float AURORA_FU[4] = { " + ', '.join(str(l['fu']) for l in AURORA_LAYERS) + " };",
        "static const float AURORA_FV[4] = { " + ', '.join(str(l['fv']) for l in AURORA_LAYERS) + " };",
        "static const float AURORA_SPEED[4] = { " + ', '.join(str(l['speed']) for l in AURORA_LAYERS) + " };",
        "static const float AURORA_AMP[4] = { " + ', '.join(str(l['amp']) for l in AURORA_LAYERS) + " };",
        "static const float3 AURORA_PAL[12] = { " + ', '.join(f3(srgb_hex_to_linear(c)) for i in (1, 2, 3) for c in AURORA[i]['palette']) + " };",
        "static const float3 AURORA_ACCENT[4] = { " + ', '.join(f3(srgb_hex_to_linear(AURORA[max(i, 1)]['accent'])) for i in (1, 1, 2, 3)) + " };",
        "static const float3 AURORA_EMERGENCY_PAL[4] = { " + ', '.join(f3(srgb_hex_to_linear(c)) for c in AURORA_EMERGENCY) + " };",
        f"static const float GRADE_OBSTACLE_SHARE = {GRADE_OBSTACLE_SHARE};", f"static const float STREAK_EXPOSURE = {STREAK_EXPOSURE};",
    ]
    path = os.path.join(REPO, 'mod', 'SubspaceDrive', 'Shaders', 'subspace', 'warplenspixel.hlsl')
    text = open(path, encoding='utf-8').read()
    a = text.index('// BEGIN GENERATED TUNING'); a = text.index('\n', a) + 1
    b = text.index('// END GENERATED TUNING')
    open(path, 'w', encoding='utf-8', newline='\n').write(text[:a] + '\n'.join(lines) + '\n' + text[b:])

# Texture v grows bow -> stern after import (the FBX writes 1 - v; the importer flips it), so +1 streams the scene sternward.
FLOW_SIGN = 1.0

# ------------------------------------------------------------------ files and metas
def write_json(path, value):
    with open(path, 'w', encoding='utf-8', newline='\n') as f:
        json.dump(value, f, indent=2)
        f.write('\n')

def asset_meta(path, asset_id):
    digest = base64.b64encode(hashlib.md5(open(path, 'rb').read()).digest()).decode()
    write_json(path + '.meta', {"$Bundles": {"Game2": "4.0.0.3169", "System.Runtime": "1.0.0.0", "VRage": "4.0.0.3169"},
        "$Type": "VRage:Keen.VRage.ContentPipeline.Metafiles.MetaData",
        "$Value": {"AssetID": asset_id, "InternalItems": [
            {"$Type": "VRage:Keen.VRage.ContentPipeline.Project.Structure.FileInfoMetaDataItem", "FileHash": digest},
            {"$Type": "VRage:Keen.VRage.ContentPipeline.Project.Features.AssetProcessing.AssetProcessingMetaDataItem",
             "ProcessorInfo": {"Version": 0, "Identifier": ""}, "ContentFiles": None, "Problems": [], "DependenciesHashes": [],
             "AssetHash": "", "OverrideDetachedState": False, "IgnoredErrors": "None"}]}})

def folder(path, key):
    os.makedirs(path, exist_ok=True)
    write_json(path + '.meta', {"$Bundles": {"System.Runtime": "1.0.0.0", "VRage": "2.0.1.5907"},
        "$Type": "VRage:Keen.VRage.ContentPipeline.Metafiles.MetaData", "$Value": {"AssetID": g('Bubble.folder.' + key), "InternalItems": []}})

def definition(path, type_, value, bundles):
    write_json(path, {"$Bundles": bundles, "$Type": type_, "$Value": value})
    write_json(path + '.meta', {"$Bundles": {"System.Runtime": "1.0.0.0", "VRage": "2.0.1.5907"},
        "$Type": "VRage:Keen.VRage.ContentPipeline.Metafiles.MetaData", "$Value": {"AssetID": value['Guid'], "InternalItems": []}})

# ------------------------------------------------------------------ periodic fields (tile seamlessly in u and v)
u = (np.arange(N) + 0.5) / N
U, V = np.meshgrid(u, u)          # [row = v (bow -> stern), column = u (around)]
TAU = 2 * math.pi
kx = np.fft.fftfreq(N) * N
KX, KY = np.meshgrid(kx, kx)

def noise(rng, fu, fv):
    """Band-limited periodic noise, unit std; fu / fv: cut-off frequency (cycles per tile) around / along."""
    spectrum = np.fft.fft2(rng.standard_normal((N, N))) * np.exp(-((KX / fu) ** 2 + (KY / fv) ** 2))
    spectrum[0, 0] = 0
    n = np.real(np.fft.ifft2(spectrum))
    return n / n.std()

def sample(img, x, y):
    """Bilinear periodic lookup of img at fractional pixel coordinates."""
    x0, y0 = np.floor(x).astype(int), np.floor(y).astype(int)
    fx, fy = x - x0, y - y0
    a = img[y0 % N, x0 % N]; b = img[y0 % N, (x0 + 1) % N]; c = img[(y0 + 1) % N, x0 % N]; d = img[(y0 + 1) % N, (x0 + 1) % N]
    return (a * (1 - fx) + b * fx) * (1 - fy) + (c * (1 - fx) + d * fx) * fy

def wrap(d): return (d + 0.5) % 1 - 0.5

def filaments(rng, count, wiggle, width, dash_power, twist=0.0):
    out = np.zeros((N, N))
    for i in range(count):
        centre = (i + rng.uniform(-0.3, 0.3)) / count + twist * V
        for k in (int(rng.integers(1, 4)), int(rng.integers(2, 6))):
            centre = centre + wiggle * rng.uniform(0.4, 1) * np.sin(TAU * k * V + rng.uniform(0, TAU))
        line = np.exp(-(wrap(U - centre) / (width * rng.uniform(0.6, 1.4))) ** 2)
        dash = (0.5 + 0.5 * np.sin(TAU * (int(rng.integers(1, 4)) * V) + rng.uniform(0, TAU))) ** dash_power
        out += line * dash * rng.uniform(0.45, 1.0)
    return out

def rings(rng, count, width, wobble):
    out = np.zeros((N, N))
    for j in range(count):
        centre = (j + rng.uniform(-0.25, 0.25)) / count + wobble * np.sin(TAU * int(rng.integers(1, 3)) * U + rng.uniform(0, TAU))
        out += np.exp(-(wrap(V - centre) / width) ** 2) * (0.55 + 0.45 * np.sin(TAU * int(rng.integers(1, 4)) * U + rng.uniform(0, TAU)))
    return out

def ridged(n, power): return np.clip(1 - np.abs(n) / 2.5, 0, 1) ** power

def waves(rng, terms):
    """Sum of travelling wavefronts: sin(2pi(fv v + fu u) + phase), integer frequencies so the tile is seamless."""
    return sum(a * np.sin(TAU * (fv * V + fu * U) + rng.uniform(0, TAU)) for a, fv, fu in terms)

def style_fields(name):
    """Wave height (normal map, used by the lens ripple): unchanged from the first version (same seeds, same draws)."""
    rng = np.random.default_rng(sum(map(ord, name)) * 7919)
    if name == 'Form':
        return waves(rng, [(1, 3, 0), (0.5, 5, 1)]) + 0.3 * noise(rng, 6, 6)
    if name == 'Warp1':
        return waves(rng, [(1, 2, 0), (0.6, 3, 1), (0.35, 5, -1)]) + 0.25 * noise(rng, 4, 3)
    if name == 'Warp2':
        return waves(rng, [(1, 3, 0), (0.8, 4, 1), (0.6, 6, -2), (0.4, 9, 2)]) + 0.6 * noise(rng, 10, 3)
    if name == 'Warp3':
        wx, wy = noise(rng, 6, 6) * 40, noise(rng, 6, 6) * 40
        X, Y = np.meshgrid(np.arange(N, dtype=float), np.arange(N, dtype=float))
        base = noise(rng, 14, 5)
        return sample(base, X + wx, Y + wy) + waves(rng, [(0.8, 4, 1), (0.6, 7, -3)]) + 0.5 * noise(rng, 24, 8)
    return 0.9 * np.tanh(2.5 * np.sin(TAU * 7 * V + 2 * noise(rng, 6, 4))) * (0.4 + 0.6 * np.abs(noise(rng, 18, 18))) + 0.8 * noise(rng, 12, 12)

def blur(img, su, sv):
    """Periodic Gaussian blur, sigma in pixels around (u) and along the flow (v)."""
    kernel = np.exp(-2 * math.pi ** 2 * ((su * KX / N) ** 2 + (sv * KY / N) ** 2))
    return np.real(np.fft.ifft2(np.fft.fft2(img) * kernel))

def feather(img, level, power):
    """Normalise to the 99.5th percentile, then a soft shoulder: broad translucent gradients, no hard lines."""
    img = np.clip(img / np.percentile(img, 99.5), 0, 1)
    return level * img ** power

def glow_field(name):
    """Emissive energy (opacity texture), one family for all levels (the Warp III look): sparse, domain-warped, feathered
    wisps smeared along the flow; turbulence and sparseness grow with the level (STYLES warp / freq / thresh / blur)."""
    st = STYLES[name]
    rng = np.random.default_rng(sum(map(ord, name)) * 104729)
    wx, wy = noise(rng, 8, 8) * st['warp'], noise(rng, 8, 8) * st['warp']
    X, Y = np.meshgrid(np.arange(N, dtype=float), np.arange(N, dtype=float))
    n = sample(noise(rng, *st['freq']), X + wx, Y + wy)
    wisps = np.clip((ridged(n, 3) - st['thresh']) / (1 - st['thresh']), 0, 1) ** 1.5
    g = wisps * (0.6 + 0.4 * np.tanh(noise(rng, 4, 2)))     # gentle large-scale surge, evenly spread
    return feather(blur(g, *st['blur']), 0.8, 1.7)

def normal_map(height, tilt):
    dx = (np.roll(height, -1, 1) - np.roll(height, 1, 1)) / 2
    dy = (np.roll(height, -1, 0) - np.roll(height, 1, 0)) / 2
    s = math.tan(tilt) / np.percentile(np.hypot(dx, dy), 99)
    n = np.dstack([-dx * s, -dy * s, np.ones_like(dx)])
    n /= np.linalg.norm(n, axis=2, keepdims=True)
    return np.clip(np.round((n * 0.5 + 0.5) * 255), 0, 255).astype(np.uint8)

# ------------------------------------------------------------------ ASCII FBX (same format as mod/make-generator-models.cjs)
FBX_HEADER = """; FBX 7.4.0 project file
FBXHeaderExtension: { FBXHeaderVersion: 1003 FBXVersion: 7400 }
GlobalSettings: { Version: 1000 Properties70: {
 P: "UpAxis", "int", "Integer", "",1
 P: "UpAxisSign", "int", "Integer", "",1
 P: "FrontAxis", "int", "Integer", "",2
 P: "FrontAxisSign", "int", "Integer", "",-1
 P: "CoordAxis", "int", "Integer", "",0
 P: "CoordAxisSign", "int", "Integer", "",1
 P: "UnitScaleFactor", "double", "Number", "",1
} }
"""

def ellipsoid_fbx(aspect, around=64, along=40):
    """Unit ellipsoid in model space: semi-axes (1/aspect, 1/aspect, 1), bow at +Z. Triangle soup, analytic normals."""
    c = 1 / aspect
    def point(i, j):
        th, ph = math.pi * j / along, TAU * i / around
        p = (c * math.sin(th) * math.cos(ph), c * math.sin(th) * math.sin(ph), math.cos(th))
        if j in (0, along):     # pole: one vertex per triangle, u centred on its segment (bow uses index i, stern i + 1)
            return p, (0.0, 0.0, 1.0 if j == 0 else -1.0), ((i + (0.5 if j == 0 else -0.5)) / around, 1 - j / along)
        n = (p[0] / c ** 2, p[1] / c ** 2, p[2])   # direction only; the uniform scale does not change it
        ln = math.sqrt(sum(x * x for x in n))
        return p, tuple(x / ln for x in n), (i / around, 1 - j / along)
    verts, norms, uvs, polys, tris = [], [], [], [], 0
    def tri(a, b, cc):
        nonlocal tris
        (pa, _, _), (pb, _, _), (pc, _, _) = a, b, cc
        e1 = [pb[k] - pa[k] for k in range(3)]; e2 = [pc[k] - pa[k] for k in range(3)]
        cr = (e1[1] * e2[2] - e1[2] * e2[1], e1[2] * e2[0] - e1[0] * e2[2], e1[0] * e2[1] - e1[1] * e2[0])
        if sum(cr[k] * pa[k] for k in range(3)) < 0:      # outward winding
            b, cc = cc, b
        start = len(verts) // 3
        for p, n, t in (a, b, cc):
            verts.extend(p); norms.extend(n); uvs.extend(t)
        polys.extend((start, start + 1, -start - 3))
        tris += 1
    for j in range(along):
        for i in range(around):
            p00, p10, p01, p11 = point(i, j), point(i + 1, j), point(i, j + 1), point(i + 1, j + 1)
            if j > 0:
                tri(p00, p10, p11)
            if j < along - 1:
                tri(p00, p11, p01)
    fmt = lambda key, vals: f"{key}: *{len(vals)} {{ a: {','.join(f'{v:.7g}' for v in vals)} }}"
    geometry = f"""Geometry: 10, "Geometry::SubspaceBubble", "Mesh" {{
      {fmt('Vertices', verts)}
      {fmt('PolygonVertexIndex', polys)}
      LayerElementNormal: 0 {{ Version: 101 Name: "" MappingInformationType: "ByPolygonVertex" ReferenceInformationType: "Direct" {fmt('Normals', norms)} }}
      LayerElementUV: 0 {{ Version: 101 Name: "UVMap" MappingInformationType: "ByPolygonVertex" ReferenceInformationType: "IndexToDirect" {fmt('UV', uvs)} {fmt('UVIndex', list(range(len(uvs) // 2)))} }}
      LayerElementMaterial: 0 {{ Version: 101 Name: "" MappingInformationType: "ByPolygon" ReferenceInformationType: "IndexToDirect" {fmt('Materials', [0] * tris)} }}
      Layer: 0 {{ Version: 100 LayerElement: {{ Type: "LayerElementNormal" TypedIndex: 0 }} LayerElement: {{ Type: "LayerElementUV" TypedIndex: 0 }} LayerElement: {{ Type: "LayerElementMaterial" TypedIndex: 0 }} }}
    }}"""
    model = 'Model: 20, "Model::SubspaceBubble", "Mesh" { Version: 232 Shading: T Culling: "CullingOff" }'
    material = 'Material: 100, "Material::SubspaceBubble", "" { Version: 102 ShadingModel: "phong" MultiLayer: 0 }'
    links = 'C: "OO",10,20\nC: "OO",100,20\nC: "OO",20,0'
    return f"{FBX_HEADER}Objects: {{\n{geometry}\n{model}\n{material}\n}}\nConnections: {{\n{links}\n}}\n", tris

# ------------------------------------------------------------------ write
def main():
    folder(ROOT, 'root')
    for sub in ('Textures', 'Materials', 'Models', 'States'):
        folder(os.path.join(ROOT, sub), sub)
    tex, mat, mdl, sts = (os.path.join(ROOT, s) for s in ('Textures', 'Materials', 'Models', 'States'))
    BUNDLES = {"System.Runtime": "1.0.0.0", "VRage": "2.0.1.6101"}

    state_ids = {}
    for key, (vertex, pixel) in STATES.items():
        state_ids[key] = g(f'Bubble.state.{key}')
        definition(os.path.join(sts, f'SubspaceWarp{key}State.def'), "VRage:Keen.VRage.Core.Render.Materials.MaterialStateDefinitionObjectBuilder",
                   {"Guid": state_ids[key], "Category": "Default", "Name": f"SubspaceWarp{key}",
                    "Description": f"Subspace Drive warp {key.lower()}: vertex {vertex}, mod pixel shader {pixel}",
                    "VertexShader": {"FullPath": vertex},
                    "PixelShader": {"FullPath": f"{MOD_PROJECT}:subspace\\{pixel}"},
                    "HullShader": None, "DomainShader": None, "RaytracingShader": None,
                    "Macros": [{"Key": "da846a9c-82c6-424f-816f-ec8500e43447", "Value": "FLAT_SHADING"},
                               {"Key": "d24d43d4-bd7b-4069-b914-6ce552eeee67", "Value": "FSR_MASKS"}],
                    "EntityDataType": "VRage:Keen.VRage.Render.Data.SafeZoneMeshData",
                    "InstanceDataType": "VRage:Keen.VRage.Core.Render.Materials.InstanceCustomData",
                    "GlobalDataType": "VRage:Keen.VRage.Core.Render.Materials.GlobalCustomData",
                    "MaterialDataType": "VRage:Keen.VRage.Core.Render.Materials.Templates.SafeZoneFieldMaterialDefinition",
                    "TopologyType": "Triangles",
                    "VertexStream0Type": "VRage:Keen.VRage.Render.Data.VertexFormat.VertexFormatPositionUV0Packed",
                    "VertexStream1Type": "VRage:Keen.VRage.Render.Data.VertexFormat.VertexFormatNormalTangentPacked",
                    "VertexStream2Type": "VRage:Keen.VRage.Core.Render.Data.VertexFormatNull",
                    "OrderLayer": "None", "OrderLayerOffset": 0, "Blend": "Disable",
                    # Field: no hardware depth test. warpfieldpixel.hlsl does its own against the depth buffer (the currents as
                    # before); a fragment behind the hull only lights the hull's own surface (the phase front, also with the
                    # camera inside the field, where the only fragment is the far side).
                    "Flags": "PassTransparent" if key == 'Field' else "StateZReadEnabled, PassTransparent", "Options": [], "DebugViews": []},
                   {"System.Runtime": "1.0.0.0", "VRage": "2.0.1.1811"})
    TEXB = {"System.Runtime": "1.0.0.0", "VRage": "2.0.1.5612"}

    fbx_ids = {}
    for a in ASPECTS:   # the SDK asks for exactly 4 LODs; the plugin forces the highest one
        key = f'{a:.1f}'.replace('.', 'p')
        fbx_ids[a] = []
        # SDK LOD budgets follow the (quarter-scale) surface area: the slimmer aspects want 3 LODs, the round ones 4.
        lods = ((56, 36), (20, 12), (4, 3)) if a >= 2.5 else ((56, 36), (20, 12), (8, 5), (4, 3))
        for lod, (around, along) in enumerate(lods):
            path = os.path.join(mdl, f'SubspaceBubble_A{key}' + (f'_LOD{lod}' if lod else '') + '.fbx')
            contents, tris = ellipsoid_fbx(a, around, along)
            with open(path, 'w', encoding='ascii', newline='\n') as f:
                f.write(contents)
            fbx_ids[a].append(g(f'Bubble.fbx.{key}' + (f'.LOD{lod}' if lod else '')))
            asset_meta(path, fbx_ids[a][-1])
        print(f'mesh aspect {a}: {tris} triangles at the last LOD')

    models = {}
    for name, s in STYLES.items():
        height, glow = style_fields(name), glow_field(name)
        print(f'{name}: glow mean {glow.mean():.3f}, area > 0.3: {(glow > 0.3).mean():.1%}')
        png_o, png_n = os.path.join(tex, f'Bubble{name}_Opacity.png'), os.path.join(tex, f'Bubble{name}_Normal.png')
        Image.fromarray(np.round(glow * 255).astype(np.uint8), 'L').save(png_o, optimize=True)
        nrm = normal_map(blur(height, s['nblur'], s['nblur']) if s.get('nblur') else height, s['tilt'])
        Image.fromarray(np.dstack([nrm, np.full((N, N), 255, np.uint8)]), 'RGBA').save(png_n, optimize=True)
        asset_meta(png_o, g(f'Bubble.png.{name}.Opacity'))
        asset_meta(png_n, g(f'Bubble.png.{name}.Normal'))
        SRC = "VRage:Keen.VRage.ContentPipeline.Textures.Composite.CompositeTexturePresetModel+"
        comp = {}
        for kind, preset, sources in (
                ('Opacity', OPACITY_PRESET, [{"$Type": SRC + "SourceTexture", "Texture": '{G}' + g(f'Bubble.png.{name}.Opacity')}]),
                ('NR', NR_PRESET, [{"$Type": SRC + "SourceTexture", "Texture": '{G}' + g(f'Bubble.png.{name}.Normal')}] * 3 +
                                  [{"$Type": SRC + "SourceConstantValue", "ConstantValue": s['rough']}])):
            path = os.path.join(tex, f'Bubble{name}_{kind}.comptex')
            write_json(path, {"$Bundles": TEXB, "$Type": "VRage:Keen.VRage.ContentPipeline.Textures.Composite.CompositeTextureModel",
                              "$Value": {"PresetReference": '{G}' + preset, "Rotation": "None", "Flip": "None",
                                         "PresetModel": {"TextureSourceModels": sources}}})
            comp[kind] = g(f'Bubble.comptex.{name}.{kind}')
            asset_meta(path, comp[kind])
        material = g(f'Bubble.material.{name}')
        speed = {"X": s['speed'][0], "Y": s['speed'][1]}
        definition(os.path.join(mat, f'SubspaceBubble{name}.def'),
                   "VRage:Keen.VRage.Core.Render.Materials.Templates.SafeZoneFieldMaterialDefinitionObjectBuilder",
                   {"Guid": material, "DefaultState": state_ids['Field'], "PinTextures": False, "CustomTexelDensity": None,
                    "OpacityTexture": '{G}' + comp['Opacity'], "NormalRoughnessTexture": '{G}' + comp['NR'],
                    "OpacityTextureFar": None, "NormalRoughnessTextureFar": None,
                    "RefractiveIndex": s['ior'], "EmissivityStrength": s['emis'],
                    # soft intersection: geometry closer than ~0.6 x major semi-axis behind the field fades it (the ship stays sharp)
                    "CollisionHighlightDistance": 0.5, "HighlightStrength": s['hl'], "HighlightFalloffPower": s['hlp'],
                    "AnimationSpeed": speed, "AnimationSpeedFar": {"X": s['speed2'][0], "Y": s['speed2'][1]},
                    "UVScale": {"X": s['uv'][0], "Y": s['uv'][1]}, "UVScaleFar": {"X": s['uv2'][0], "Y": s['uv2'][1]},
                    "EdgeSmoothness": 0.3, "TransitionCloseDistance": s['wave'], "TransitionFarDistance": s['period']}, BUNDLES)
        for a in ASPECTS:
            key = f'{a:.1f}'.replace('.', 'p')
            path = os.path.join(mdl, f'SubspaceBubble{name}_A{key}.model')
            write_json(path, {"$Bundles": {"System.Runtime": "1.0.0.0", "VRage": "2.0.1.4511"},
                              "$Type": "VRage:Keen.VRage.ContentPipeline.Models.ModelAssetData",
                              "$Value": {"MaterialAssignments": [{"MaterialName": "SubspaceBubble", "MaterialReference": material}],
                                         "MaterialStateOverrides": [],
                                         "GeometryAssets": [{"AssetReference": '{G}' + fid, "UsedMaterials": ["SubspaceBubble"],
                                                             "Transformations": {"Translation": {"X": 0, "Y": 0, "Z": 0},
                                                                                 "Rotation": {"X": 0, "Y": 0, "Z": 0}, "Scale": MODEL_UNIT}}
                                                            for fid in fbx_ids[a]],
                                         "SnapToGrid": False, "SuggestedModelSize": None,
                                         "CollisionShapesAsset": {"AssetReference": None, "GroupsByFracture": []}}})
            models[(name, a)] = g(f'Bubble.model.{name}.{key}')
            asset_meta(path, models[(name, a)])

        L = LENS[name]
        lens_material = g(f'Bubble.lens.material.{name}')
        definition(os.path.join(mat, f'SubspaceLens{name}.def'),
                   "VRage:Keen.VRage.Core.Render.Materials.Templates.SafeZoneFieldMaterialDefinitionObjectBuilder",
                   {"Guid": lens_material, "DefaultState": state_ids['Lens'], "PinTextures": False, "CustomTexelDensity": None,
                    "OpacityTexture": '{G}' + comp['Opacity'], "NormalRoughnessTexture": '{G}' + comp['NR'],
                    "OpacityTextureFar": None, "NormalRoughnessTextureFar": None,
                    "RefractiveIndex": L['ior'], "EmissivityStrength": L['smear'],
                    "CollisionHighlightDistance": L['periphery'], "HighlightStrength": L['wave'], "HighlightFalloffPower": L['keep'],
                    "AnimationSpeed": {"X": L['bwave'], "Y": STREAK_RATE[name]}, "AnimationSpeedFar": {"X": L['speed'][0], "Y": L['speed'][1]},
                    "UVScale": {"X": L['bperiod'], "Y": 2.0 if name == 'Emergency' else 1.0},   # Y = 2: emergency lens "UVScaleFar": {"X": L['uv'][0], "Y": L['uv'][1]},
                    "EdgeSmoothness": L['flow'], "TransitionCloseDistance": L['flow_len'] * FLOW_SIGN,
                    "TransitionFarDistance": L['converge']}, BUNDLES)
        path = os.path.join(mdl, f'SubspaceLens{name}.model')
        write_json(path, {"$Bundles": {"System.Runtime": "1.0.0.0", "VRage": "2.0.1.4511"},
                          "$Type": "VRage:Keen.VRage.ContentPipeline.Models.ModelAssetData",
                          "$Value": {"MaterialAssignments": [{"MaterialName": "SubspaceBubble", "MaterialReference": lens_material}],
                                     "MaterialStateOverrides": [],
                                     "GeometryAssets": [{"AssetReference": '{G}' + fid, "UsedMaterials": ["SubspaceBubble"],
                                                         "Transformations": {"Translation": {"X": 0, "Y": 0, "Z": 0},
                                                                             "Rotation": {"X": 0, "Y": 0, "Z": 0}, "Scale": MODEL_UNIT}}
                                                        for fid in fbx_ids[1.0]],
                                     "SnapToGrid": False, "SuggestedModelSize": None,
                                     "CollisionShapesAsset": {"AssetReference": None, "GroupsByFracture": []}}})
        models[(name, 'lens')] = g(f'Bubble.lens.model.{name}')
        asset_meta(path, models[(name, 'lens')])

    # the generators' singularities (Game/GeneratorSingularity.cs): the unit sphere at its real size, corepixel.hlsl, core5pixel.hlsl and core15pixel.hlsl; the textures are unused
    for core, stem, scale in (('Core', 'SubspaceSingularity', CORE_SCALE), ('Core5', 'SubspaceSingularity5', CORE5_SCALE), ('Core15', 'SubspaceSingularity15', CORE15_SCALE)):
        core_material = g(f'{core}.material')
        definition(os.path.join(mat, f'{stem}.def'),
                   "VRage:Keen.VRage.Core.Render.Materials.Templates.SafeZoneFieldMaterialDefinitionObjectBuilder",
                   {"Guid": core_material, "DefaultState": state_ids[core], "PinTextures": False, "CustomTexelDensity": None,
                    "OpacityTexture": '{G}' + g('Bubble.comptex.Form.Opacity'), "NormalRoughnessTexture": '{G}' + g('Bubble.comptex.Form.NR'),
                    "OpacityTextureFar": None, "NormalRoughnessTextureFar": None,
                    "RefractiveIndex": 1.0, "EmissivityStrength": CORE_EXPOSURE, "CollisionHighlightDistance": 0.1, "HighlightStrength": 0.0,
                    "HighlightFalloffPower": 1.0, "AnimationSpeed": {"X": 0.0, "Y": 0.0}, "AnimationSpeedFar": {"X": 0.0, "Y": 0.0},
                    "UVScale": {"X": 1.0, "Y": 1.0}, "UVScaleFar": {"X": 1.0, "Y": 1.0},
                    "EdgeSmoothness": 0.1, "TransitionCloseDistance": 0.0, "TransitionFarDistance": 0.0}, BUNDLES)
        path = os.path.join(mdl, f'{stem}.model')
        write_json(path, {"$Bundles": {"System.Runtime": "1.0.0.0", "VRage": "2.0.1.4511"},
                          "$Type": "VRage:Keen.VRage.ContentPipeline.Models.ModelAssetData",
                          "$Value": {"MaterialAssignments": [{"MaterialName": "SubspaceBubble", "MaterialReference": core_material}],
                                     "MaterialStateOverrides": [],
                                     "GeometryAssets": [{"AssetReference": '{G}' + fid, "UsedMaterials": ["SubspaceBubble"],
                                                         "Transformations": {"Translation": {"X": 0, "Y": 0, "Z": 0},
                                                                             "Rotation": {"X": 0, "Y": 0, "Z": 0}, "Scale": scale}}
                                                        for fid in fbx_ids[1.0]],
                                     "SnapToGrid": False, "SuggestedModelSize": None,
                                     "CollisionShapesAsset": {"AssetReference": None, "GroupsByFracture": []}}})
        asset_meta(path, g(f'{core}.model'))

    lens_rows = '\n'.join(f'        new("{models[(n, "lens")]}"),   // {n}' for n in STYLES)
    rows = '\n'.join('        [' + ', '.join(f'new("{models[(n, a)]}")' for a in ASPECTS) + f'],   // {n}' for n in STYLES)
    with open(os.path.join(REPO, 'Game', 'BubbleAssets.cs'), 'w', encoding='utf-8', newline='\n') as f:
        f.write(f"""// Generated by tools/make-bubble-mod.py. Do not edit.
namespace SE2SubspaceDrive.Game;

internal static class BubbleAssets
{{
    public static readonly float[] Aspects = [{', '.join(f'{a}f' for a in ASPECTS)}];

    /// <summary>Model major semi-axis: the shader scale is the fitted semi-axis divided by this.</summary>
    public const float ModelUnit = {MODEL_UNIT}f;

    /// <summary>Model asset ids [style][aspect]; styles: {', '.join(STYLES)}.</summary>
    public static readonly Guid[][] Models =
    [
{rows}
    ];

    /// <summary>Warp lens model asset ids [style] (unit sphere, mod shader warplenspixel.hlsl).</summary>
    public static readonly Guid[] Lens =
    [
{lens_rows}
    ];

    /// <summary>Singularity of the 2.5 m generator (sphere at its real size, mod shader corepixel.hlsl).</summary>
    public static readonly Guid Singularity = new("{g('Core.model')}");
    /// <summary>Singularity of the redesigned 5 m generator (core5pixel.hlsl).</summary>
    public static readonly Guid Singularity5 = new("{g('Core5.model')}");
    /// <summary>Singularity of the 1.5 m generator (core15pixel.hlsl).</summary>
    public static readonly Guid Singularity15 = new("{g('Core15.model')}");
}}
""")
    # contact sheet for review (not part of the mod)
    sheet = os.path.join(REPO, 'planning', 'previews', 'bubble')
    os.makedirs(sheet, exist_ok=True)
    tiles = [np.array(Image.open(os.path.join(tex, f'Bubble{n}_{k}.png')).convert('RGB').resize((256, 256))) for n in STYLES for k in ('Opacity', 'Normal')]
    Image.fromarray(np.vstack([np.hstack(tiles[i:i + 2]) for i in range(0, len(tiles), 2)])).save(os.path.join(sheet, 'textures.png'))
    write_lens_tuning()
    print('written', ROOT)

if __name__ == '__main__':
    main()
