# Shared Blender kit for the generator models (exec'd by gen_standard.py / gen_capital.py into their globals):
# scene, primitives, bake-source materials, Part (game copy + bake copy), fine detail (bolts, grooves, louvres), pipes, ring
# bands and hubs, the plasma core. Before exec the variant defines: VARIANT, H, ZC, METAL, CORE, STATUS, TERM, RING_GLOW, OFF,
# CORE_RB, CORE_KZ, PLASMA_DEEP, PLASMA_HOT. Quality rules: planning/ART_STANDARDS.md.
import bpy, bmesh, math, json, os, sys, time, struct, zlib, random
import numpy as np
from mathutils import Vector, Matrix

ARGV = sys.argv[sys.argv.index('--') + 1:] if '--' in sys.argv else []
opt = lambda k, d=None: ARGV[ARGV.index(k) + 1] if k in ARGV else d
QUICK = '--quick' in ARGV
ATLAS_RES = globals().get('ATLAS_RES', 2048)          # metal atlas size set by the variant script
RES = int(opt('--res', ATLAS_RES // 4 if QUICK else ATLAS_RES))
ROOT = os.path.abspath(os.path.join(KIT, '..', '..'))
TEX = os.path.join(ROOT, 'mod', 'SubspaceDrive', 'Assets', 'Generator', 'Textures', VARIANT)
OUT_JSON = os.path.join(ROOT, 'mod', 'blender', VARIANT.lower() + '-game.json')

TAU = math.tau
T0 = time.time()
def log(*a): print(f'[{time.time() - T0:7.1f}s]', *a, flush=True)
def group_of(c):     # bake groups sit OFF metres apart along x
    return max((g for g in OFF if c.x > OFF[g] - 5), key=OFF.get)
X, Y, Z = Vector((1, 0, 0)), Vector((0, 1, 0)), Vector((0, 0, 1))

# ---------------------------------------------------------------- scene
bpy.ops.wm.read_factory_settings(use_empty=True)
scene = bpy.context.scene
scene.render.engine = 'CYCLES'
try:
    prefs = bpy.context.preferences.addons['cycles'].preferences
    prefs.compute_device_type = 'OPTIX'; prefs.get_devices()
    for d in prefs.devices: d.use = d.type == 'OPTIX'
    scene.cycles.device = 'GPU'
except Exception as e:
    print('GPU unavailable, CPU bake:', e)
world = bpy.data.worlds.new('W'); scene.world = world
world.light_settings.distance = 0.35          # AO reach: groups are 10 m apart, so rings never occlude the frame
COLL = {}
def coll(name):
    if name not in COLL:
        COLL[name] = bpy.data.collections.new(name); scene.collection.children.link(COLL[name])
    return COLL[name]

def perp(a):
    a = Vector(a).normalized()
    return a.cross(X if abs(a.z) > .9 else Z).normalized()

# ---------------------------------------------------------------- bmesh primitives (world coordinates)
def bm_box(c, size, U=X, V=Y):
    U, V = Vector(U).normalized(), Vector(V).normalized(); N = U.cross(V)
    bm = bmesh.new(); bmesh.ops.create_cube(bm, size=1)
    M = Matrix((U * size[0], V * size[1], N * size[2])).transposed()
    for v in bm.verts: v.co = Vector(c) + M @ v.co
    return bm

def bm_prism(poly, U, V, d0, d1, o=(0, 0, 0)):
    U, V, o = Vector(U), Vector(V), Vector(o); N = U.cross(V)
    bm = bmesh.new()
    a = [bm.verts.new(o + U * x + V * y + N * d0) for x, y in poly]
    b = [bm.verts.new(o + U * x + V * y + N * d1) for x, y in poly]
    bm.faces.new(a[::-1]); bm.faces.new(b)
    for i in range(len(poly)):
        j = (i + 1) % len(poly); bm.faces.new([a[i], a[j], b[j], b[i]])
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    return bm

def bm_lathe(prof, A, C, seg, a0=0.0, a1=TAU, ref=None):
    """Revolve a closed (axial t, radius r) profile about axis A through C."""
    A = Vector(A).normalized(); ref = perp(A) if ref is None else Vector(ref).normalized(); B = A.cross(ref)
    full = abs(a1 - a0 - TAU) < 1e-6; n = seg if full else seg + 1
    bm = bmesh.new(); rings = []
    for i in range(n):
        a = a0 + (a1 - a0) * i / seg; d = ref * math.cos(a) + B * math.sin(a)
        rings.append([bm.verts.new(Vector(C) + A * t + d * r) for t, r in prof])
    m = len(prof)
    for i in range(seg):
        r0, r1 = rings[i], rings[(i + 1) % n]
        for j in range(m):
            k = (j + 1) % m
            try: bm.faces.new([r0[j], r0[k], r1[k], r1[j]])
            except ValueError: pass
    if not full:
        bm.faces.new(rings[0]); bm.faces.new(rings[-1])
    bmesh.ops.remove_doubles(bm, verts=bm.verts, dist=1e-6)
    bmesh.ops.dissolve_degenerate(bm, dist=1e-7, edges=bm.edges)
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    return bm

def cyl(C, A, r, t0, t1, seg=32, rin=0.0):
    prof = [(t0, rin), (t0, r), (t1, r), (t1, rin)]
    bm = bm_lathe(prof, A, C, seg)
    if seg == 6 and not rin: HEX[id(bm)] = (bm, C, A, r, t0, t1)
    return bm
HEX = {}      # hexagonal cylinders under construction: as detail (extra) they are screw heads

def oct_poly(r, cx=0, cy=0, n=8):
    return [(cx + r * math.cos((i + .5) * TAU / n), cy + r * math.sin((i + .5) * TAU / n)) for i in range(n)]

def rrect(w, h, c):  # chamfered rectangle (corner cut c)
    x, y = w / 2, h / 2
    return [(-x + c, -y), (x - c, -y), (x, -y + c), (x, y - c), (x - c, y), (-x + c, y), (-x, y - c), (-x, -y + c)]

def mirror_x(poly): return [(-x, y) for x, y in reversed(poly)]
def xzp(poly, y0, y1): return bm_prism(poly, X, Z, -y1, -y0)          # front-view polygon (x, z), y from y0 to y1
def yzp(poly, x0, x1): return bm_prism(poly, Y, Z, x0, x1)            # side-view polygon (y, z), x from x0 to x1
def xyp(poly, z0, z1): return bm_prism(poly, X, Y, z0, z1)            # top-view polygon (x, y), z from z0 to z1
def ys(sy, a, b): return (min(sy * a, sy * b), max(sy * a, sy * b))  # y range on side sy between |y| a and b

# ---------------------------------------------------------------- materials of the high model (bake sources)
# albedo linear RGB, metalness, roughness, colour mask (1 = takes the player's paint), edge wear. Five classes that must read apart:
# painted armour (paint), structural gunmetal (gun: dark, satin), mechanical components (mech: oiled dark steel, smoother and
# brighter in the highlights), exposed metal (brushed, chrome) and recesses (vent, dark: black, rough, plus AO grime).
MATS = {
    'paint':   ((.31, .31, .32), 0.0, .48, 1.0, True),      # light armour (detailing pass: more contrast to gunmetal)
    'paintdk': ((.11, .11, .12), 0.0, .55, 1.0, True),
    'gun':     ((.045, .047, .052), .80, .42, 0.0, True),
    'mech':    ((.12, .12, .125), .95, .27, 0.0, True),
    'dark':    ((.018, .019, .021), .35, .62, 0.0, False),
    'chrome':  ((.75, .75, .76), 1.0, .14, 0.0, False),
    'brushed': ((.45, .45, .46), 1.0, .30, 0.0, False),
    'rubber':  ((.022, .022, .024), 0.0, .58, 0.0, False),
    'vent':    ((.012, .012, .014), .3, .70, 0.0, False),
    'lamp':    ((.10, .14, .16), .2, .20, 0.0, False),   # bake look under the emissive strips
}
MATS.update(globals().get('EXTRA_MATS', {}))      # a variant may retune classes or add its own
WOUND = globals().get('WOUND', set())                 # wound wire: tone varies from turn to turn and coil to coil
BAKE_SOCKETS = {}
def make_bake_material(name, albedo, metal, rough, mask, wear):
    m = bpy.data.materials.new('H_' + name); m.use_nodes = True
    nt = m.node_tree; nt.nodes.clear(); N = nt.nodes.new; L = nt.links.new
    out = N('ShaderNodeOutputMaterial'); em = N('ShaderNodeEmission'); L(em.outputs[0], out.inputs[0])
    tc = N('ShaderNodeTexCoord')
    noise = N('ShaderNodeTexNoise'); noise.inputs['Scale'].default_value = 22; noise.inputs['Detail'].default_value = 6
    L(tc.outputs['Object'], noise.inputs['Vector'])
    big = N('ShaderNodeTexNoise'); big.inputs['Scale'].default_value = 1.6; big.inputs['Detail'].default_value = 3
    L(tc.outputs['Object'], big.inputs['Vector'])
    ca = N('ShaderNodeAttribute'); ca.attribute_type = 'GEOMETRY'; ca.attribute_name = 'calm'      # 1 on parts whose plain faces take a tiling material (kit_bake.py tile_plain)
    broad = N('ShaderNodeMix'); broad.data_type = 'FLOAT'; L(ca.outputs['Fac'], broad.inputs['Factor']); L(big.outputs['Fac'], broad.inputs[2]); broad.inputs[3].default_value = .5; broad = broad.outputs[0]
    # edge mask: bevel-rounded normal against the true face normal (convex and concave edges), broken up by noise
    bev = N('ShaderNodeBevel'); bev.inputs['Radius'].default_value = globals().get('WEAR', .003); bev.samples = 16
    geo = N('ShaderNodeNewGeometry')
    dot = N('ShaderNodeVectorMath'); dot.operation = 'DOT_PRODUCT'
    L(bev.outputs[0], dot.inputs[0]); L(geo.outputs['True Normal'], dot.inputs[1])
    edge = N('ShaderNodeMapRange'); edge.inputs['From Min'].default_value = .999; edge.inputs['From Max'].default_value = .985
    L(dot.outputs['Value'], edge.inputs['Value'])
    brk = N('ShaderNodeMapRange'); brk.inputs['From Min'].default_value = .30; brk.inputs['From Max'].default_value = .55
    L(noise.outputs['Fac'], brk.inputs['Value'])
    cv = N('ShaderNodeAttribute'); cv.attribute_type = 'GEOMETRY'; cv.attribute_name = 'curved'; flat_ = N('ShaderNodeMath'); flat_.operation = 'MULTIPLY_ADD'; flat_.inputs[1].default_value = -1; flat_.inputs[2].default_value = 1; L(cv.outputs['Fac'], flat_.inputs[0])      # 1 on wide facets of curved faces (kit_bake.py mark_curved): no edge there
    ed = N('ShaderNodeMath'); ed.operation = 'MULTIPLY'; L(edge.outputs[0], ed.inputs[0]); L(flat_.outputs[0], ed.inputs[1])
    wm = N('ShaderNodeMath'); wm.operation = 'MULTIPLY'; wm.use_clamp = True
    L(ed.outputs[0], wm.inputs[0]); L(brk.outputs[0], wm.inputs[1])
    # sparse fine scratches (stretched Voronoi edges, masked by low-frequency noise), counted as wear
    sv = N('ShaderNodeMapping'); sv.inputs['Scale'].default_value = (9, 9, 1.2); L(tc.outputs['Object'], sv.inputs['Vector'])
    vo = N('ShaderNodeTexVoronoi'); vo.feature = 'DISTANCE_TO_EDGE'; vo.inputs['Scale'].default_value = 3.5; L(sv.outputs[0], vo.inputs['Vector'])
    sl = N('ShaderNodeMapRange'); sl.inputs['From Min'].default_value = .008; sl.inputs['From Max'].default_value = 0; L(vo.outputs['Distance'], sl.inputs['Value'])
    sm = N('ShaderNodeMapRange'); sm.inputs['From Min'].default_value = .55; sm.inputs['From Max'].default_value = .65; L(broad, sm.inputs['Value'])
    sm.inputs['To Max'].default_value = 1.0 if mask > 0 else .2      # scratches mostly on the paint
    sc_ = N('ShaderNodeMath'); sc_.operation = 'MULTIPLY'; sc_.use_clamp = True; L(sl.outputs[0], sc_.inputs[0]); L(sm.outputs[0], sc_.inputs[1])
    wx = N('ShaderNodeMath'); wx.operation = 'MAXIMUM'; L(wm.outputs[0], wx.inputs[0]); L(sc_.outputs[0], wx.inputs[1])
    if not wear:
        k = N('ShaderNodeValue'); k.outputs[0].default_value = 0; wmask = k.outputs[0]
    else:
        wmask = wx.outputs[0]
    # albedo: base with broad tone variation, worn edges lighter bare metal
    var = N('ShaderNodeMapRange'); var.inputs['To Min'].default_value = .95; var.inputs['To Max'].default_value = 1.05
    L(broad, var.inputs['Value'])
    base = N('ShaderNodeRGB'); base.outputs[0].default_value = (*albedo, 1)
    # per-plate tone: face attribute tdev (0 where absent) set per part, so neighbouring armour plates read as separate pieces
    td = N('ShaderNodeAttribute'); td.attribute_type = 'GEOMETRY'; td.attribute_name = 'tdev'
    t1 = N('ShaderNodeMath'); t1.operation = 'ADD'; t1.inputs[1].default_value = 1; L(td.outputs['Fac'], t1.inputs[0])
    t2 = N('ShaderNodeMath'); t2.operation = 'MULTIPLY'; L(var.outputs[0], t2.inputs[0]); L(t1.outputs[0], t2.inputs[1])
    tone = N('ShaderNodeVectorMath'); tone.operation = 'SCALE'; L(base.outputs[0], tone.inputs[0]); L(t2.outputs[0], tone.inputs['Scale'])
    worn = N('ShaderNodeRGB'); worn.outputs[0].default_value = (.60, .60, .61, 1)
    mix = N('ShaderNodeMix'); mix.data_type = 'RGBA'
    L(wmask, mix.inputs['Factor']); L(tone.outputs[0], mix.inputs[6]); L(worn.outputs[0], mix.inputs[7])
    # cavity grime: dark seams, counterbores and corners at bake resolution (the game's AO map adds the broad shading)
    ao = N('ShaderNodeAmbientOcclusion'); ao.inputs['Distance'].default_value = .035; ao.samples = 16
    gr = N('ShaderNodeMapRange'); gr.inputs['From Min'].default_value = .35; gr.inputs['To Min'].default_value = .36; L(ao.outputs['AO'], gr.inputs['Value'])
    gm = N('ShaderNodeVectorMath'); gm.operation = 'SCALE'; L(mix.outputs[2], gm.inputs[0]); L(gr.outputs[0], gm.inputs['Scale'])
    # metalness: worn paint shows metal
    mv = N('ShaderNodeValue'); mv.outputs[0].default_value = metal
    mm = N('ShaderNodeMix'); mm.data_type = 'FLOAT'; L(wmask, mm.inputs['Factor']); L(mv.outputs[0], mm.inputs[2])
    mm.inputs[3].default_value = max(metal, .9)
    # roughness: noise variation, worn edges smoother
    rv = N('ShaderNodeMapRange'); k_ = .05 if metal > .5 else .07; rv.inputs['To Min'].default_value = rough - k_; rv.inputs['To Max'].default_value = rough + k_
    L(broad if metal > .5 else noise.outputs['Fac'], rv.inputs['Value'])     # metals: broad satin patches
    # micro surface: fine orange peel on paint, drawn lines on bare metal (roughness only; the metals' tone follows by a few per cent)
    fm = N('ShaderNodeMapping'); g_ = globals().get('GRAIN', 260); fm.inputs['Scale'].default_value = (g_, g_, g_) if metal < .5 else (g_ * 1.6, g_ * 1.6, g_ * .035); L(tc.outputs['Object'], fm.inputs['Vector'])
    fn = N('ShaderNodeTexNoise'); fn.inputs['Scale'].default_value = 1; fn.inputs['Detail'].default_value = 2; L(fm.outputs[0], fn.inputs['Vector'])
    if metal > .5:      # level faces: the lines run along y (along z they would only show their ends)
        f2 = N('ShaderNodeMapping'); f2.inputs['Scale'].default_value = (g_ * 1.6, g_ * .035, g_ * 1.6); L(tc.outputs['Object'], f2.inputs['Vector']); sp = N('ShaderNodeSeparateXYZ'); L(geo.outputs['True Normal'], sp.inputs[0])
        ab = N('ShaderNodeMath'); ab.operation = 'ABSOLUTE'; L(sp.outputs[2], ab.inputs[0]); gt = N('ShaderNodeMath'); gt.operation = 'GREATER_THAN'; gt.inputs[1].default_value = .75; L(ab.outputs[0], gt.inputs[0])
        mx = N('ShaderNodeMix'); mx.data_type = 'VECTOR'; L(gt.outputs[0], mx.inputs['Factor']); L(fm.outputs[0], mx.inputs[4]); L(f2.outputs[0], mx.inputs[5]); L(mx.outputs[1], fn.inputs['Vector'])
    fr = N('ShaderNodeMapRange'); fr.inputs['From Min'].default_value = .3; fr.inputs['From Max'].default_value = .7; k_ = .035 if metal < .5 else .045; fr.inputs['To Min'].default_value = -k_; fr.inputs['To Max'].default_value = k_; L(fn.outputs['Fac'], fr.inputs['Value'])
    ra = N('ShaderNodeMath'); ra.operation = 'ADD'; L(rv.outputs[0], ra.inputs[0]); L(fr.outputs[0], ra.inputs[1])
    rm = N('ShaderNodeMix'); rm.data_type = 'FLOAT'; L(wmask, rm.inputs['Factor']); L(ra.outputs[0], rm.inputs[2])
    rm.inputs[3].default_value = .32
    if name in WOUND:
        wn = N('ShaderNodeTexNoise'); wn.inputs['Scale'].default_value = 5; wn.inputs['Detail'].default_value = 1; L(tc.outputs['Object'], wn.inputs['Vector'])
        wv = N('ShaderNodeMapRange'); wv.inputs['From Min'].default_value = .3; wv.inputs['From Max'].default_value = .7; wv.inputs['To Min'].default_value = .80; wv.inputs['To Max'].default_value = 1.12; L(wn.outputs['Fac'], wv.inputs['Value'])
        w2 = N('ShaderNodeMath'); w2.operation = 'MULTIPLY'; L(t2.outputs[0], w2.inputs[0]); L(wv.outputs[0], w2.inputs[1]); L(w2.outputs[0], tone.inputs['Scale'])
    kv = N('ShaderNodeValue'); kv.outputs[0].default_value = mask
    km = N('ShaderNodeMix'); km.data_type = 'FLOAT'; L(wmask, km.inputs['Factor']); L(kv.outputs[0], km.inputs[2]); km.inputs[3].default_value = 0
    BAKE_SOCKETS[m.name] = {'albedo': gm.outputs[0], 'metal': mm.outputs[0], 'rough': rm.outputs[0], 'mask': km.outputs[0], 'calm': ca.outputs['Fac'], 'em': em}
    return m
HMAT = {k: make_bake_material(k, *v) for k, v in MATS.items()}

def low_material(name):
    m = bpy.data.materials.get(name) or bpy.data.materials.new(name)
    return m

# ---------------------------------------------------------------- parts
LOWS, HIGHS, EMITS = [], [], []
def new_obj(bm, name, coll_name):
    me = bpy.data.meshes.new(name); bm.to_mesh(me); bm.free()
    ob = bpy.data.objects.new(name, me); coll(coll_name).objects.link(ob)
    return ob

def add_mod_bevel(ob, width, seg, harden=False):
    if width <= 0: return
    b = ob.modifiers.new('bevel', 'BEVEL'); b.width = width; b.segments = seg
    b.limit_method = 'ANGLE'; b.angle_limit = math.radians(35); b.harden_normals = harden
    b.use_clamp_overlap = True

class Part:
    """One solid: a game-mesh copy (chamfer bl, 1 segment) and a high copy (bevel bh, 3 segments) for the bake.
    cut() adds boolean cutters to the high copy (panel lines, wells, sockets); extra() adds high-only solids."""
    def __init__(self, bm, mat='paint', grp='base', bl=.006, bh=.012, low=True, lowmat=METAL, tone=None):
        self.grp, self.cutters = grp, []
        bl, bh = min(bl, .008), min(bh, .010)      # crisp machined plates: 8 mm game chamfer, 10 mm 3-segment bake bevel
        vs = [v.co for v in bm.verts]; self.bb = (Vector([min(v[k] for v in vs) for k in range(3)]), Vector([max(v[k] for v in vs) for k in range(3)]))
        self.mat = mat
        if low:
            src = sys._getframe(2).f_lineno
            lo = new_obj(bm.copy(), 'L', 'LOW'); lo.data.materials.append(low_material(lowmat)); add_mod_bevel(lo, bl, 1, True)
            at = lo.data.attributes.new('src', 'INT', 'FACE'); at.data.foreach_set('value', [src] * len(lo.data.polygons))
            lo['grp'] = grp; lo['src'] = src; lo['site'] = call_site(); LOWS.append(lo)
        hi = new_obj(bm, 'H_' + mat, 'HIGH'); hi.data.materials.append(HMAT[mat]); add_mod_bevel(hi, bh, 3, True)
        amp = TONE.get(mat, 0) if tone is None else tone       # per-plate tone variation (painted armour +-4 %, rings more)
        if amp:
            td = hi.data.attributes.new('tdev', 'FLOAT', 'FACE'); td.data.foreach_set('value', [_RNG.uniform(-amp, amp)] * len(hi.data.polygons))
        self.hi = hi; HIGHS.append(hi)
    def cut(self, bm):
        self.cutters.append(new_obj(bm, 'cut', 'CUT')); return self
    def finish(self):
        if not self.cutters: return
        c = bpy.data.collections.new('cut_' + self.hi.name)
        for o in self.cutters:
            for uc in list(o.users_collection): uc.objects.unlink(o)
            c.objects.link(o)
        b = self.hi.modifiers.new('cut', 'BOOLEAN'); b.operation = 'DIFFERENCE'; b.operand_type = 'COLLECTION'
        b.collection = c; b.solver = 'MANIFOLD'
def carved(bm, *cutters):
    """Structural cut applied before the part is built, so the game mesh and the bake copy both have it
    (Part.cut only grooves the bake copy)."""
    ob = new_obj(bm, 'carve', 'CUT')
    for c in cutters:
        co = new_obj(c, 'cutter', 'CUT')
        b = ob.modifiers.new('c', 'BOOLEAN'); b.operation = 'DIFFERENCE'; b.object = co; b.solver = 'MANIFOLD'
    dg = bpy.context.evaluated_depsgraph_get(); me = bpy.data.meshes.new_from_object(ob.evaluated_get(dg))
    out = bmesh.new(); out.from_mesh(me); bpy.data.meshes.remove(me)
    for o in [ob] + [m.object for m in ob.modifiers]: bpy.data.objects.remove(o)
    return out
TONE = {'paint': .04, 'gun': .03}
_RNG = random.Random(7)
PARTS = []
TERMINAL_BOX = []     # min, max corner of the terminal access cover: the exporter's TerminalRight highlight section
def part(*a, **k):
    p = Part(*a, **k); PARTS.append(p); return p

# ---- game bake: small prominent detail gets game faces of its own, baked at BOOST times the density (every copy shares one island, so it costs next to nothing)
BOOST, LIFT = globals().get('BOOST', 3.0), globals().get('LIFT', .0006)
def low_patch(bm, boost=BOOST, mat=None):
    if not globals().get('BAKE'): bm.free(); return None
    lo = new_obj(bm, 'L', 'LOW'); lo.data.materials.append(low_material(mat or METAL)); lo['boost'] = boost; lo['src'] = lo['site'] = call_site()
    vs = [v.co for v in lo.data.vertices]; lo['grp'] = group_of(sum(vs, Vector()) / len(vs)); LOWS.append(lo); return lo
def low_disc(c, N, r, n=None):
    """A recessed fastener's own face, just above the plate and inside its counterbore."""
    c, N = Vector(c), Vector(N).normalized(); U = perp(N); V = N.cross(U); bm = bmesh.new(); n = n or DISC; r *= math.cos(math.pi / 10) / math.cos(math.pi / n)      # the washer always fits
    bm.faces.new([bm.verts.new(c + N * LIFT + (U * math.cos(TAU * k / n) + V * math.sin(TAU * k / n)) * r) for k in range(n)]); return low_patch(bm)
def low_quad(c, N, U, w, h, boost=BOOST):
    c, N, U = Vector(c), Vector(N).normalized(), Vector(U).normalized(); V = N.cross(U); bm = bmesh.new()
    bm.faces.new([bm.verts.new(c + N * LIFT * .25 + U * w / 2 * a + V * h / 2 * b) for a, b in ((-1, -1), (1, -1), (1, 1), (-1, 1))]); return low_patch(bm, boost)
TILE_TURNS = 8        # turns across the winding texture (tools/make-generator-tiles.py)
def tiled(frames, along, pitch, mat='GenCopperWound', strands=None, closed=False, wrap=True):
    """Game surface of a winding, textured by the tiling copper material instead of the atlas. frames: (origin, U, V, outline); along: position of every frame, in turns
    (or in metres with strands: the strand coordinate at both ends of every outline edge, for wire that runs lengthwise). pitch: metres per turn or strand."""
    if not globals().get('BAKE'): return None
    bm = bmesh.new(); uvl = bm.loops.layers.uv.new('UVMap'); R = [[bm.verts.new(O + U * u + V * v) for u, v in o] for O, U, V, o in frames]; n = len(R[0]); W = TILE_TURNS * pitch
    m = len(R) - (0 if closed else 1)
    for i in range(m):
        a, b = R[i], R[(i + 1) % len(R)]; o = frames[i][3]; s0, s1 = along[i], along[i + 1]; per = 0.0
        for k in range(n if wrap else n - 1):
            j = (k + 1) % n; L = math.dist(o[k], o[j]); f = bm.faces.new([a[k], a[j], b[j], b[k]])
            if strands:
                if strands[k] is None: bm.faces.remove(f); continue
                w0, w1 = strands[k]; q = [(s0 / W, w0 / TILE_TURNS), (s0 / W, w1 / TILE_TURNS), (s1 / W, w1 / TILE_TURNS), (s1 / W, w0 / TILE_TURNS)]
            else: q = [(per / W, s0 / TILE_TURNS), ((per + L) / W, s0 / TILE_TURNS), ((per + L) / W, s1 / TILE_TURNS), (per / W, s1 / TILE_TURNS)]
            for l, uv in zip(f.loops, q): l[uvl].uv = uv
            per += L
    c = sum((v.co for v in R[0]), Vector()) / n; f = R[0][0].link_faces[0]; f.normal_update()       # outward: seen from the outline's middle
    if f.normal.dot(f.calc_center_median() - (c + sum((v.co for v in R[1]), Vector()) / n) / 2) < 0: bmesh.ops.reverse_faces(bm, faces=bm.faces)
    return low_patch(bm, 1, mat)
def unlow(p):
    """Keep only the bake copy of the part just built (its game surface is a tiled one)."""
    if globals().get('BAKE'): bpy.data.objects.remove(LOWS.pop())
    return p
def screw_head(bm):
    """Game surface of a proud hexagon head: a real one from HEX_REAL radius up, and a disc for its washer (small heads: for both)."""
    h = HEX.pop(id(bm), None)
    if not h or h[0] is not bm or not globals().get('BAKE') or h[5] - h[4] < .3 * h[3]: return      # (a flat hexagon is a marking, not a screw)
    _, C, A, r, t0, t1 = h; C, A = Vector(C), Vector(A).normalized(); None if r < globals().get('HEX_MIN', 0) else low_disc(C + A * max(t0, 0), A, r * 1.42)
    tip = C + A * t1; tip.x -= round(tip.x / 10) * 10      # ring groups stand 10 m apart
    if r >= HEX_REAL and max(map(abs, tip)) < H + 5e-4:      # on a contact face the head stays flat, inside the block's cell
        U = perp(A); V = A.cross(U); b = bmesh.new(); R = [[b.verts.new(C + A * t + (U * math.cos(TAU * k / 6) + V * math.sin(TAU * k / 6)) * r) for k in range(6)] for t in (t0, t1)]
        b.faces.new(R[1]); [b.faces.new([R[0][k], R[0][(k + 1) % 6], R[1][(k + 1) % 6], R[1][k]]) for k in range(6)]; low_patch(b)
HEX_REAL, DISC = globals().get('HEX_REAL', .0105), globals().get('DISC', 10)
def extra(bm, mat, bh=.004):
    screw_head(bm)
    hi = new_obj(bm, 'X_' + mat, 'HIGH'); hi.data.materials.append(HMAT[mat]); add_mod_bevel(hi, bh, 2); HIGHS.append(hi); return hi

def call_site():
    """Line in the variant script (gen_*.py) that built the part, for the connectivity report."""
    f = sys._getframe(1)
    while f and not os.path.basename(f.f_code.co_filename).startswith('gen_') and not (f.f_code.co_filename == '<string>' and f.f_globals.get('SITE_FNS') and f.f_code.co_name in SITE_FNS): f = f.f_back
    return f.f_lineno if f else 0
def emit(bm, mat, grp='base'):
    ob = new_obj(bm, 'E', 'EMIT'); ob.data.materials.append(low_material(mat)); ob['grp'] = grp; ob['site'] = call_site(); EMITS.append(ob); return ob

def lamp(c, N, U, length, width, mat, grp='base', depth=.006):
    """Emissive strip: a light bar standing .003 proud in a dark frame (frame baked from the high model)."""
    N, U = Vector(N), Vector(U); V = N.cross(U)
    emit(bm_box(Vector(c) + N * (.003 - depth / 2), (length, width, depth), U, V), mat, grp)
    extra(bm_box(Vector(c) + N * .0005, (length + .014, width + .014, .003), U, V), 'lamp', .001)

# high-only fine detail
def bolt(c, N, r=.011):
    """Recessed fastener: a counterbore cut into every plate under c (bake copy), a socket head 3 mm below the surface with a
    hex socket. Sized for >= 3 texels at 3.5 mm/texel (counterbore 2r*1.9). No plate under c: a proud hex bolt."""
    N, c = Vector(N), Vector(c); hosts = [p for p in PARTS if p.mat in ('paint', 'paintdk', 'gun') and all(p.bb[0][k] - .003 <= c[k] <= p.bb[1][k] + .003 for k in range(3))]
    if not hosts:
        extra(cyl(c, N, r * 1.2, -.004, .007, 6), 'gun', .0015); return
    for p in hosts: p.cut(cyl(c, N, r * 1.9, -.011, .02, 24))
    low_disc(c, N, r * 1.9)
    extra(carved(cyl(c, N, r * 1.35, -.011, -.003, 20), cyl(c, N, r * .55, -.006, .002, 6)), 'gun', .001)
def bolts4(c, N, U, w, h, inset=.035, r=.011):
    N, U = Vector(N), Vector(U); V = N.cross(U)
    for a in (-1, 1):
        for b in (-1, 1): bolt(Vector(c) + U * a * (w / 2 - inset) + V * b * (h / 2 - inset), N, r)
def groove_rect(p, c, N, U, w, h, width=.010, depth=.006):
    """Panel line: a rectangular groove cut into the high copy of part p, centred at c on a face with normal N."""
    N, U = Vector(N), Vector(U); V = N.cross(U); c = Vector(c)
    for a in (-1, 1):
        p.cut(bm_box(c + V * a * h / 2, (w + width, width, depth * 2), U, V))
        p.cut(bm_box(c + U * a * w / 2, (width, h + width, depth * 2), U, V))
def well(p, c, N, U, w, h, depth=.025):
    N, U = Vector(N), Vector(U); V = N.cross(U)
    p.cut(bm_box(Vector(c), (w, h, depth * 2), U, V))
def louvre(p, c, N, U, w, h, n, depth=.03, mat='gun'):
    """Recessed vent: well cut into p, n angled slats inside (U along the slats)."""
    N, U = Vector(N), Vector(U); V = N.cross(U); c = Vector(c)
    well(p, c, N, U, w, h, depth)
    extra(bm_box(c - N * depth, (w, h, .006), U, V), 'vent', 0)
    for i in range(n):
        t = -h / 2 + (i + .5) * h / n
        s = bm_box(c + V * t - N * depth * .5, (w - .004, h / n * .5, depth * .9), U, V)
        rot = Matrix.Rotation(math.radians(-35), 3, U)
        for v in s.verts: v.co = c + V * t - N * depth * .5 + rot @ (v.co - (c + V * t - N * depth * .5))
        extra(s, mat, .002)
def service_panel(host, c, N, U, w, h, depth=.025, t=.008, br=.012, mat='paint'):
    """Recessed service panel (bake detail, no game triangles): a well cut into host's bake copy holding a plate t thick on its floor,
    with a perimeter groove and four counterbored socket-head bolts carved into the plate. The plate face sits depth - t below the
    host face (keep depth <= 35 mm: bake ray reach)."""
    N, U = Vector(N).normalized(), Vector(U).normalized(); V = N.cross(U); c = Vector(c)
    well(host, c, N, U, w, h, depth)
    face = c - N * (depth - t); pw, ph = w - .016, h - .016
    cut = []
    for a in (-1, 1):
        cut.append(bm_box(face + V * a * (ph - .08) / 2, (pw - .08 + .010, .010, .012), U, V))
        cut.append(bm_box(face + U * a * (pw - .08) / 2, (.010, ph - .08 + .010, .012), U, V))
    pts = [face + U * a * (pw / 2 - .04) + V * b * (ph / 2 - .04) for a in (-1, 1) for b in (-1, 1)]
    cut += [cyl(q, N, br * 1.9, -.006, .02, 24) for q in pts]
    extra(carved(bm_prism(rrect(pw, ph, .03), U, V, -t, 0, face), *cut), mat, .003)
    for q in pts: extra(carved(cyl(q, N, br * 1.35, -.006, -.002, 20), cyl(q, N, br * .55, -.004, .001, 6)), 'gun', .001)
def socket(p, c, N, r=.06, depth=.04):
    N = Vector(N); p.cut(cyl(Vector(c), N, r, -depth, .02, 24))
    extra(cyl(Vector(c) - N * depth, N, r * .55, 0, .012, 16), 'chrome', .002)


def pipe(pts, r, mounts=(), cpl=None):
    cu = bpy.data.curves.new('pipe', 'CURVE'); cu.dimensions = '3D'; cu.bevel_depth = r; cu.bevel_resolution = 1
    cu.resolution_u = 4; cu.use_fill_caps = True
    sp = cu.splines.new('BEZIER'); sp.bezier_points.add(len(pts) - 1)
    for b, p in zip(sp.bezier_points, pts):
        b.co = p; b.handle_left_type = b.handle_right_type = 'AUTO'
    ob = bpy.data.objects.new('pipe', cu); scene.collection.objects.link(ob)
    dg = bpy.context.evaluated_depsgraph_get(); me = bpy.data.meshes.new_from_object(ob.evaluated_get(dg))
    bpy.data.objects.remove(ob)
    bm = bmesh.new(); bm.from_mesh(me); bpy.data.meshes.remove(me)
    part(bm, 'rubber', bl=0, bh=0)
    for i in (cpl if cpl is not None else range(1, len(pts) - 1)):
        a = (Vector(pts[i + 1]) - Vector(pts[i - 1])).normalized()
        part(cyl(Vector(pts[i]), a, r * 1.3, -.025, .025, 12), 'mech', bl=0)
    for c, n in mounts:      # flange + gland where the conduit enters the structure (n points out of the surface)
        part(cyl(Vector(c), Vector(n), r * 1.75, 0, .018, 16), 'mech', bl=0, bh=.004)
        part(cyl(Vector(c), Vector(n), r * 1.35, .018, .05, 12), 'mech', bl=0, bh=.004)

def brace(a, na, b, nb, w, t, N, mat='paint', plate=.03, grp='base'):
    """Structural strut between anchor points a and b on host surfaces (outward normals na, nb), in the plane with normal N
    (w in-plane width, t thickness along N). The beam runs into both hosts; each end sits on a bolted mounting plate."""
    a, b, na, nb, N = Vector(a), Vector(b), Vector(na).normalized(), Vector(nb).normalized(), Vector(N).normalized()
    A = (b - a).normalized(); P = N.cross(A)
    e0, e1 = w + .03, w + .03                      # sink the ends into the hosts (hidden faces are dropped)
    p0, p1 = a - A * e0, b + A * e1
    beam = part(bm_box((p0 + p1) / 2, ((p1 - p0).length, w, t), A, P), mat, grp, bl=.008, bh=.01)
    for c, n, d in ((a, na, A), (b, nb, -A)):
        U = d - n * d.dot(n)
        U = U.normalized() if U.length > 1e-6 else N.cross(n).normalized()
        V = n.cross(U); L = w / max(abs(d.dot(n)), .35) + .14
        pl = part(bm_box(c + n * plate / 2, (L, t + .12, plate), U, V), 'gun', grp, bl=.006, bh=.008)
        bolts4(c + n * plate, n, U, L, t + .12, .035, .011)
        # clevis joint: twin cheeks on the plate either side of the beam, a through pin with chrome caps
        k = c + d * (w * .5 / max(abs(d.dot(n)), .35) + plate + .02)
        for s_ in (-1, 1):
            part(bm_box(k + N * s_ * (t / 2 + .015) - d * .05, (w * .9 + .10, w * .9, .03), d, P), 'mech', grp, bl=.004, bh=.006)
        part(cyl(k, N, w * .24, -t / 2 - .045, t / 2 + .045, 20), 'brushed', grp, bl=0, bh=.003)
        for s_ in (-1, 1): extra(cyl(k + N * s_ * (t / 2 + .045), N * s_, w * .14, 0, .008, 6), 'chrome', .002)
    # profiled section: gunmetal flanges along both edges, the light web recessed between them (channel-beam look)
    m0, m1 = a + A * (w * .9), b - A * (w * .9)
    if (m1 - m0).dot(A) > .1:
        for s_ in (-1, 1):
            part(bm_box((m0 + m1) / 2 + P * s_ * (w / 2 - .012), ((m1 - m0).length, .026, t + .03), A, P), 'gun', grp, bl=.004, bh=.006)
        groove_rect(beam, (m0 + m1) / 2 + N * t / 2, N, A, (m1 - m0).length - .06, w - .08)
        groove_rect(beam, (m0 + m1) / 2 - N * t / 2, -N, A, (m1 - m0).length - .06, w - .08)
    return beam
def pipe_clamp(c, d, r, host_pt, n):
    """Conduit clamp: a collar round the pipe at c (direction d) and a strap down to host_pt on a surface with normal n."""
    c, d, host_pt, n = Vector(c), Vector(d).normalized(), Vector(host_pt), Vector(n).normalized()
    part(cyl(c, d, r * 1.35, -.022, .022, 12), 'mech', bl=0, bh=.003)
    S = c - host_pt; L = S.length; S.normalize(); W = d.cross(S).normalized()
    part(bm_box(host_pt + S * (L - r) / 2 - n * .005, (L - r + .01, .035, .03), S, W), 'mech', bl=.003, bh=.004)
    part(bm_box(host_pt + n * .006, (.07, .08, .012), W, n.cross(W)), 'mech', bl=.003, bh=.004)

# ================================================================ RINGS (built about the pivot, shifted by OFF while baking)
def ring_band(grp, C, n, a, spec, glow, segs, seg=72):
    """Band in the plane with normal n, hubs at 0/90/180/270 deg from a. Game mesh: one chamfered box-section band (armour
    thickness included). High: structural band + armour segments with seams + rim armour; lit segments get inlay strips."""
    R, w, d, ta, tw = spec['R'], spec['w'], spec['d'], spec['ta'], spec['tw']
    ri, ro, da = R - w / 2, R + w / 2, d / 2
    n, a = Vector(n).normalized(), Vector(a).normalized(); c = n.cross(a)
    part(bm_lathe([(-da, ri), (da, ri), (da, ro), (-da, ro)], n, C, seg, ref=a), 'gun', grp, bl=.003, bh=.004)
    hub = (.14 + w * .5) / R
    gap = .030 / R       # wide seams: the dark structural band shows between armour segments
    for q in range(4):
        start = q * TAU / 4 + hub / 2 + gap
        span = (TAU / 4 - hub - 2 * gap) / segs
        for j in range(segs):
            a0 = start + j * span + gap / 2; sw = span - gap
            th = a0 + sw / 2; D = a * math.cos(th) + c * math.sin(th); T = -a * math.sin(th) + c * math.cos(th)
            lit = segs == 1 or (j % 2 == (0 if segs % 2 else 1))
            st = max(6, int(sw * R / .05))
            r0, r1 = ri + .006, ro + tw
            for side in (-1, 1):   # face armour, front and back (real plates with seams between segments)
                t0, t1 = (da, da + ta) if side > 0 else (-da - ta, -da)
                if lit:            # two armour rails, the emissive arc recessed between them
                    k = (r1 - r0) * .30
                    for q0, q1 in ((r0, r0 + k), (r1 - k, r1)):
                        part(bm_lathe([(t0, q0), (t1, q0), (t1, q1), (t0, q1)], n, C, st, a0, a0 + sw, a), 'paint', grp, bl=0, bh=min(.008, ta * .4), tone=.07)
                    f0, f1 = (da, da + ta - .008) if side > 0 else (-da - ta + .008, -da)
                    part(bm_lathe([(f0, r0 + k), (f1, r0 + k), (f1, r1 - k), (f0, r1 - k)], n, C, st, a0, a0 + sw, a), 'gun', grp, bl=0, bh=.002)
                    e0, e1 = (f1, f1 + .003) if side > 0 else (f0 - .003, f0)
                    emit(bm_lathe([(e0, r0 + k + .004), (e1, r0 + k + .004), (e1, r1 - k - .004), (e0, r1 - k - .004)], n, C, max(4, st // 2), a0 + sw * .2, a0 + sw * .8, a), glow, grp)
                else:
                    part(bm_lathe([(t0, r0), (t1, r0), (t1, r1), (t0, r1)], n, C, st, a0, a0 + sw, a), 'paint', grp, bl=.002, bh=min(.008, ta * .4), tone=.07)
                    fc = Vector(C) + D * (r0 + r1) / 2 + n * side * (da + ta)
                    for sd in (-1, 1): bolt(fc + T * sd * R * sw * .32, n * side, .008)
            part(bm_lathe([(-da, ro), (da, ro), (da, ro + tw), (-da, ro + tw)], n, C, st, a0, a0 + sw, a), 'paint', grp, bl=.002, bh=min(.008, tw * .4), tone=.07)
    return ri, ro, da

def hub_block(grp, C, n, D, spec, extra_in=0.0):
    R, w, d, ta, tw = spec['R'], spec['w'], spec['d'], spec['ta'], spec['tw']
    T = Vector(n).cross(Vector(D)); L_ = .14 + w * .5
    r0, r1 = R - w / 2 - .012 - extra_in, R + w / 2 + tw
    p = part(bm_box(Vector(C) + Vector(D) * (r0 + r1) / 2, (r1 - r0, L_, d + 2 * ta + .02), D, T), 'gun', grp, bl=.006, bh=.01)
    for side in (-1, 1):
        pc = Vector(C) + Vector(D) * (r0 + r1) / 2 + Vector(n) * side * ((d + 2 * ta + .02) / 2)
        cheek = bm_box(pc + Vector(n) * side * .004, ((r1 - r0) * .8, L_ * .78, .008), D, T)   # < cage (12 mm): see ART_STANDARDS
        extra(cheek, 'paint', .003)
        for sd in (-1, 1): bolt(pc + Vector(n) * side * .004 + Vector(D) * sd * (r1 - r0) * .28, Vector(n) * side, .009)
    return r0, r1

# ================================================================ CORE (static, part of the base)
def core(segments=40, rings=22):
    rb, kz = CORE_RB, CORE_KZ
    bpy.ops.mesh.primitive_uv_sphere_add(segments=segments, ring_count=rings, radius=1, location=(0, 0, ZC))
    ob = bpy.context.active_object; ob.name = 'CORE'
    ob.scale = (rb, rb, rb * kz); bpy.ops.object.transform_apply(scale=True)
    for uc in list(ob.users_collection): uc.objects.unlink(ob)
    coll('EMIT').objects.link(ob)
    for p in ob.data.polygons: p.use_smooth = True
    ob.data.materials.append(low_material(CORE)); ob['grp'] = 'base'
    # bake source: procedural plasma, sampled in object space so the UV seam does not show
    m = bpy.data.materials.new('PLASMA_SRC'); m.use_nodes = True; nt = m.node_tree; nt.nodes.clear(); N = nt.nodes.new; Lk = nt.links.new
    out = N('ShaderNodeOutputMaterial'); em = N('ShaderNodeEmission'); Lk(em.outputs[0], out.inputs[0])
    tc = N('ShaderNodeTexCoord')
    def ridge(scale, detail, distort, w):
        nz = N('ShaderNodeTexNoise'); nz.noise_dimensions = '4D'
        nz.inputs['Scale'].default_value = scale; nz.inputs['Detail'].default_value = detail; nz.inputs['Distortion'].default_value = distort
        nz.inputs['W'].default_value = scale * 3.7
        Lk(tc.outputs['Object'], nz.inputs['Vector'])
        s = N('ShaderNodeMath'); s.operation = 'SUBTRACT'; Lk(nz.outputs['Fac'], s.inputs[0]); s.inputs[1].default_value = .5
        a = N('ShaderNodeMath'); a.operation = 'ABSOLUTE'; Lk(s.outputs[0], a.inputs[0])
        r = N('ShaderNodeMapRange'); r.inputs['From Min'].default_value = w; r.inputs['From Max'].default_value = 0
        Lk(a.outputs[0], r.inputs['Value']); return r.outputs[0]
    f1 = ridge(2.2, 4, .6, .018); f2 = ridge(4.5, 6, 1.2, .011); f3 = ridge(9, 3, .3, .007)     # thin bright filaments
    cl = N('ShaderNodeTexNoise'); cl.inputs['Scale'].default_value = 1.4; cl.inputs['Detail'].default_value = 4; Lk(tc.outputs['Object'], cl.inputs['Vector'])
    cr = N('ShaderNodeMapRange'); cr.inputs['From Min'].default_value = .35; cr.inputs['From Max'].default_value = .75; Lk(cl.outputs['Fac'], cr.inputs['Value']); cr = cr.outputs[0]
    def mx(a, b, op='MAXIMUM', k=None):
        n_ = N('ShaderNodeMath'); n_.operation = op; n_.use_clamp = True
        Lk(a, n_.inputs[0]);
        if k is None: Lk(b, n_.inputs[1])
        else: n_.inputs[1].default_value = k
        return n_.outputs[0]
    fil = mx(mx(f1, f2), mx(f3, None, 'MULTIPLY', .6))
    # energy: broad soft current arcs over a body with darker pockets (more contrast, about the same mean emission, so no more bloom)
    b0, bk, sk, fk = PLASMA_MIX
    sw = ridge(1.1, 2, 2.5, .07)
    glow = mx(mx(mx(cr, None, 'MULTIPLY', bk), None, 'ADD', b0), mx(sw, None, 'MULTIPLY', sk), 'ADD')
    emis = mx(glow, mx(fil, None, 'MULTIPLY', fk), 'ADD')      # thin filaments carry the peak
    PLASMA['em'] = emis; PLASMA['node'] = em
    deep = N('ShaderNodeRGB'); deep.outputs[0].default_value = (*PLASMA_DEEP, 1)
    hot = N('ShaderNodeRGB'); hot.outputs[0].default_value = (*PLASMA_HOT, 1)
    ab = N('ShaderNodeMix'); ab.data_type = 'RGBA'; Lk(emis, ab.inputs['Factor']); Lk(deep.outputs[0], ab.inputs[6]); Lk(hot.outputs[0], ab.inputs[7])
    wh = N('ShaderNodeMapRange'); wh.inputs['From Min'].default_value = .55; wh.inputs['From Max'].default_value = 1.0; Lk(emis, wh.inputs['Value'])
    white = N('ShaderNodeRGB'); white.outputs[0].default_value = (*[min(1.0, c * .45 + .55) for c in PLASMA_HOT], 1)   # white-hot filament cores
    ab2 = N('ShaderNodeMix'); ab2.data_type = 'RGBA'; Lk(wh.outputs[0], ab2.inputs['Factor']); Lk(ab.outputs[2], ab2.inputs[6]); Lk(white.outputs[0], ab2.inputs[7])
    PLASMA['albedo'] = ab2.outputs[2]; PLASMA['mat'] = m
    return ob
PLASMA = {}
PLASMA_MIX = globals().get('PLASMA_MIX', (.02, .13, .10, .95))   # probe: bloom area 29.6 -> 26.9 %, p99 .86 -> .98    # body base, cloud, current arcs, filaments (emission 0..1)
