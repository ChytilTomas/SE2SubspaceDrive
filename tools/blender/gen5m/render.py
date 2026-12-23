# Look-dev passes of the 5 m concepts (or the released 5 m generator) for comp.py: the approved 2.5 m generator's renderer at twice the size, same lights,
# same materials. Studio/room light, status strips and core light are separate passes, so one set of images gives every state and room brightness.
#   blender -b --factory-startup --python render.py -- --prop A|B|C --out DIR [--scene studio|room|pair] [--views a,b] [--res WxH] [--spp 64] [--paint r,g,b] [--tag _x]
import bpy, math, os, sys, json, re
from mathutils import Vector, Matrix
ARGV = sys.argv[sys.argv.index('--') + 1:]
opt = lambda k, d=None: ARGV[ARGV.index(k) + 1] if k in ARGV else d
HERE = os.path.dirname(os.path.abspath(__file__)); ROOT = os.path.abspath(os.path.join(HERE, '..', '..', '..'))
PROP, OUT = opt('--prop'), os.path.abspath(opt('--out')); os.makedirs(OUT, exist_ok=True)
RESX, RESY = (int(v) for v in opt('--res', '1000x1000').split('x')); SPP = int(opt('--spp', 64)); SCENE = opt('--scene', 'studio'); ZC = .15; P0 = Vector((0, 0, ZC)); SP = 2.0
DATA = json.load(open(os.path.join(ROOT, 'bin', 'generator-5m', PROP + '.json')))
bpy.ops.wm.open_mainfile(filepath=os.path.join(ROOT, 'bin', 'generator-5m', PROP + '.blend'))
sc = bpy.context.scene; sc.render.engine = 'CYCLES'
pr = bpy.context.preferences.addons['cycles'].preferences; pr.compute_device_type = 'OPTIX'; pr.get_devices()
for d in pr.devices: d.use = d.type == 'OPTIX'
sc.cycles.device = 'GPU'; sc.cycles.use_denoising = True; sc.cycles.denoiser = 'OPTIX'; sc.cycles.max_bounces = 5; sc.cycles.use_adaptive_sampling = True
sc.cycles.sample_clamp_indirect = 4; sc.render.use_persistent_data = True; sc.view_settings.view_transform = 'Raw'

# ---------------------------------------------------------------- materials: metal = bare metal (base colour is reflectance), else a coating
# name: base, metallic, roughness, edge wear 0..1, worn colour, grain (0 none, 1 brushed, 2 cast), clear coat
W = (.56, .57, .58)
SETS = {'hybrid': dict(
    # satin two-pack enamel; the colourable coat stays clear of gloss so every player colour keeps its own value
    paint=((.30, .306, .315), 0, .46, .30, W, 0, 0), paint2=((.050, .053, .058), 0, .52, .25, W, 0, 0),
    gun=((.075, .078, .086), 1, .47, .45, W, 2, 0), steel=((.46, .465, .47), 1, .36, .1, W, 1, 0),
    copper=((.46, .165, .066), 1, .43, 0, W, 4, .18), busbar=((.60, .27, .145), 1, .37, 0, W, 1, 0),      # enamelled wire; bare drawn copper
    insul=((.022, .020, .019), 0, .56, 0, W, 0, 0), liner=((.040, .041, .046), .6, .50, 0, W, 1, 0), mark=((.05, .052, .056), 0, .55, 0, W, 0, 0))}
COMMON = dict(marklt=((.42, .43, .44), 0, .5, 0, W, 0, 0), dark=((.012, .012, .014), 0, .62, 0, W, 0, 0), chrome=((.50, .505, .51), 1, .27, 0, W, 1, 0), brushed=((.46, .46, .47), 1, .34, 0, W, 1, 0),
              rubber=((.018, .018, .020), 0, .62, 0, W, 0, 0), vent=((.010, .010, .012), 0, .65, 0, W, 0, 0), lamp=((.02, .025, .03), 0, .3, 0, W, 0, 0),
              mech=((.16, .16, .17), 1, .38, .3, W, 1, 0), paintdk=((.055, .058, .064), 0, .5, .3, W, 0, 0))
PAINT = tuple(float(v) for v in opt('--paint').split(',')) if opt('--paint') else None
def principled(m, base, metal, rough, wear, worn, grain, coat, colourable):
    m.use_nodes = True; nt = m.node_tree; nt.nodes.clear(); N, L = nt.nodes.new, nt.links.new
    def mathn(op, a, b, clamp=False):
        n = N('ShaderNodeMath'); n.operation = op; n.use_clamp = clamp
        for i, v in enumerate((a, b)):
            if hasattr(v, 'links'): L(v, n.inputs[i])
            else: n.inputs[i].default_value = v
        return n.outputs[0]
    def rng(v, a, b, c, d):
        n = N('ShaderNodeMapRange'); L(v, n.inputs[0])
        for i, x in enumerate((a, b, c, d)): n.inputs[i + 1].default_value = x
        return n.outputs[0]
    out, bs, tc = N('ShaderNodeOutputMaterial'), N('ShaderNodeBsdfPrincipled'), N('ShaderNodeTexCoord'); L(bs.outputs[0], out.inputs[0])
    def noise(s, det, sq=(1, 1, 1)):
        mp = N('ShaderNodeMapping'); mp.inputs['Scale'].default_value = sq; L(tc.outputs['Object'], mp.inputs[0])
        n = N('ShaderNodeTexNoise'); n.inputs['Scale'].default_value = s; n.inputs['Detail'].default_value = det; L(mp.outputs[0], n.inputs['Vector']); return n.outputs[0]
    big, fine = noise(1.7, 3), noise(26, 5)
    if colourable and PAINT: base = PAINT
    td = N('ShaderNodeAttribute'); td.attribute_type = 'GEOMETRY'; td.attribute_name = 'tdev'
    tone = mathn('MULTIPLY', rng(big, .3, .7, .95, 1.05), mathn('ADD', td.outputs['Fac'], 1))
    col = N('ShaderNodeVectorMath'); col.operation = 'SCALE'; col.inputs[0].default_value = base; L(tone, col.inputs['Scale']); c = col.outputs[0]
    r = rng(big if metal else fine, .3, .7, rough - .06, rough + .06); mt = None
    if grain == 1: r = mathn('ADD', r, rng(noise(16, 2, (1, 1, 40)), .3, .7, -.035, .035))
    if grain == 4:      # wound wire: every turn and coil a little different, faint drawing marks along it
        r = mathn('ADD', r, rng(noise(7, 1), .3, .7, -.07, .07)); r = mathn('ADD', r, rng(noise(60, 2, (1, .15, 1)), .3, .7, -.03, .03))
        hs = N('ShaderNodeHueSaturation'); L(c, hs.inputs['Color']); L(rng(noise(5, 1), .3, .7, .80, 1.12), hs.inputs['Value']); L(rng(noise(3, 1), .3, .7, .92, 1.05), hs.inputs['Saturation']); c = hs.outputs[0]
    if grain == 3:      # turned about the opening's axis: fine concentric marks
        sx = N('ShaderNodeSeparateXYZ'); L(tc.outputs['Object'], sx.inputs[0]); dz = mathn('SUBTRACT', sx.outputs[2], ZC)
        rr = mathn('SQRT', mathn('ADD', mathn('MULTIPLY', sx.outputs[0], sx.outputs[0]), mathn('MULTIPLY', dz, dz)), 0)
        cb = N('ShaderNodeCombineXYZ'); L(rr, cb.inputs[0]); L(sx.outputs[1], cb.inputs[1]); tn = N('ShaderNodeTexNoise'); tn.inputs['Scale'].default_value = 170; L(cb.outputs[0], tn.inputs['Vector'])
        r = mathn('ADD', r, rng(tn.outputs[0], .3, .7, -.05, .05))
    if wear:
        bev, geo, dot = N('ShaderNodeBevel'), N('ShaderNodeNewGeometry'), N('ShaderNodeVectorMath'); bev.inputs['Radius'].default_value = .005; bev.samples = 6
        dot.operation = 'DOT_PRODUCT'; L(bev.outputs[0], dot.inputs[0]); L(geo.outputs['True Normal'], dot.inputs[1])
        k = mathn('MULTIPLY', mathn('MULTIPLY', rng(dot.outputs['Value'], .999, .97, 0, 1), rng(fine, .44, .62, 0, 1)), mathn('MULTIPLY', rng(big, .42, .60, 0, 1), wear), True)
        mx = N('ShaderNodeMix'); mx.data_type = 'RGBA'; L(k, mx.inputs[0]); L(c, mx.inputs[6]); mx.inputs[7].default_value = (*worn, 1); c = mx.outputs[2]
        r = mathn('SUBTRACT', r, mathn('MULTIPLY', k, .1)); mt = mathn('MAXIMUM', k, metal)
    ao = N('ShaderNodeAmbientOcclusion'); ao.inputs['Distance'].default_value = .03; ao.samples = 6
    g = N('ShaderNodeVectorMath'); g.operation = 'SCALE'; L(c, g.inputs[0]); L(rng(ao.outputs['AO'], .3, 1, .45, 1), g.inputs['Scale']); L(g.outputs[0], bs.inputs['Base Color'])
    L(r, bs.inputs['Roughness'])
    if mt: L(mt, bs.inputs['Metallic'])
    else: bs.inputs['Metallic'].default_value = metal
    bs.inputs['Coat Weight'].default_value = coat; bs.inputs['Coat Roughness'].default_value = .12
    if grain == 2 or not metal:
        bp = N('ShaderNodeBump'); bp.inputs['Strength'].default_value = .16 if grain == 2 else .035; bp.inputs['Distance'].default_value = .002
        L(noise(150 if grain == 2 else 320, 2), bp.inputs['Height']); L(bp.outputs[0], bs.inputs['Normal'])
def emissive(m):
    m.use_nodes = True; nt = m.node_tree; nt.nodes.clear(); o, b = nt.nodes.new('ShaderNodeOutputMaterial'), nt.nodes.new('ShaderNodeBsdfPrincipled'); nt.links.new(b.outputs[0], o.inputs[0])
    b.inputs['Base Color'].default_value = (.03, .045, .055, 1); b.inputs['Roughness'].default_value = .22; b.inputs['Emission Color'].default_value = (1, 1, 1, 1); b.inputs['Emission Strength'].default_value = 0
    EM.append(b)
EM, GRP = [], {}
OFF = dict(base=0.0, ring1=10.0, ring2=20.0, ring3=30.0)
for ob in list(sc.objects):
    if ob.hide_render or ob.type != 'MESH': bpy.data.objects.remove(ob) if ob.type == 'MESH' else None; continue
    GRP.setdefault(ob['grp'], []).append(ob)
for m in bpy.data.materials:
    k = m.name[2:]
    if m.name.startswith('H_') and (k in SETS['hybrid'] or k in COMMON): principled(m, *(SETS['hybrid'].get(k) or COMMON[k]), k == 'paint')
    elif m.name.startswith('Subspace') or m.name == 'Terminal': emissive(m)
EMISSIVE = {m.name for m in bpy.data.materials if m.node_tree and any(b.id_data == m.node_tree for b in EM)}
def pose(*ang):
    T, W = Matrix.Translation(P0), {}
    for (g, ax, par), q in zip(DATA['rings'], ang):
        W[g] = (W[par] if par else Matrix.Identity(4)) @ Matrix.Rotation(math.radians(q), 4, Vector(ax).normalized()); M = T @ W[g] @ T.inverted() @ Matrix.Translation((-OFF[g], 0, 0))
        for ob in GRP[g]: ob.matrix_world = M

# ---------------------------------------------------------------- one rig for all: strip boxes for the metal, dark surround for the paint
def link(n, d): o = bpy.data.objects.new(n, d); sc.collection.objects.link(o); return o
RIG = link('rig', None); STUDIO = []
def area(loc, sx, sy, power, col=(1, 1, 1), aim=(0, 0, 0)):
    l = bpy.data.lights.new('a', 'AREA'); l.shape = 'RECTANGLE'; sx, sy, power, loc, aim = sx * SP, sy * SP, power * SP * SP, tuple(v * SP for v in loc), tuple(v * SP for v in aim); l.size, l.size_y, l.energy, l.color = sx, sy, power, col; power *= .82
    o = link('a', l); o.location = loc; o.rotation_euler = (Vector(aim) - Vector(loc)).to_track_quat('-Z', 'Y').to_euler(); o.parent = RIG; o.visible_camera = False; STUDIO.append((l, power))
if SCENE in ('studio', 'pair'):
    area((-4.6, -4.6, 3.4), 1.8, 4.2, 430, (1, .975, .94))            # key
    area((4.8, -4.4, 1.2), .8, 4.5, 120, (.86, .93, 1))               # edge strip, right
    area((0, -.6, 5.6), 5.0, .9, 260)                                  # overhead bar
    area((3.6, 4.8, 3.6), .9, 4.2, 420, (.86, .93, 1)); area((-4.6, 4.2, 2.4), .7, 4.0, 240, (1, .97, .93))     # rims
else: exec(open(os.path.join(HERE, 'room5.py'), encoding='utf-8').read())
cl = bpy.data.lights.new('core', 'POINT'); cl.energy = 0; cl.shadow_soft_size = .50; co = link('core', cl); co.location = P0; co.visible_camera = False
w = bpy.data.worlds.new('W'); sc.world = w; w.use_nodes = True; wn, wl = w.node_tree.nodes, w.node_tree.links; bg = wn['Background']
bg.inputs[0].default_value = (.018, .020, .024, 1) if SCENE != 'room' else (.010, .011, .013, 1)
def stage(name, me, col, rough):
    m = bpy.data.materials.new(name); m.use_nodes = True; b = m.node_tree.nodes['Principled BSDF']; b.inputs['Base Color'].default_value = (*col, 1); b.inputs['Roughness'].default_value = rough
    me.materials.append(m); o = link(name, me); o.parent = RIG; return o
fl = bpy.data.meshes.new('floor'); prof = [(-60, -2.503), (60, -2.503)]
V = [(x, y, z) for y, z in prof for x in (-60, 60)]; fl.from_pydata(V, [], [(2 * i, 2 * i + 1, 2 * i + 3, 2 * i + 2) for i in range(len(prof) - 1)])
for p in fl.polygons: p.use_smooth = True
FLOOR = stage('floor', fl, (.050, .052, .057), .42)     # a pool of floor round the machine, falling to black: nothing competes with the core
fn = fl.materials[0].node_tree; ge, ln, mr = (fn.nodes.new('ShaderNode' + k) for k in ('NewGeometry', 'VectorMath', 'MapRange')); ln.operation = 'LENGTH'; mr.interpolation_type = 'SMOOTHERSTEP'
fn.links.new(ge.outputs['Position'], ln.inputs[0]); fn.links.new(ln.outputs['Value'], mr.inputs[0])
for i, x in enumerate((3.2, 15.0, 1.0, 0.0)): mr.inputs[i + 1].default_value = x
sc_ = fn.nodes.new('ShaderNodeVectorMath'); sc_.operation = 'SCALE'; sc_.inputs[0].default_value = (.055, .057, .062); fn.links.new(mr.outputs[0], sc_.inputs['Scale']); fb = fn.nodes['Principled BSDF']; tr, mxs = fn.nodes.new('ShaderNodeBsdfTransparent'), fn.nodes.new('ShaderNodeMixShader')
fn.links.new(mr.outputs[0], mxs.inputs[0]); fn.links.new(tr.outputs[0], mxs.inputs[1]); fn.links.new(fb.outputs[0], mxs.inputs[2]); fn.links.new(mxs.outputs[0], fn.nodes['Material Output'].inputs[0])
fn.links.new(sc_.outputs[0], fb.inputs['Base Color']); s2 = fn.nodes.new('ShaderNodeMath'); s2.operation = 'MULTIPLY'; s2.inputs[1].default_value = .5; fn.links.new(mr.outputs[0], s2.inputs[0]); fn.links.new(s2.outputs[0], fb.inputs['Specular IOR Level'])

if SCENE == 'room': bpy.data.objects.remove(FLOOR); FLOOR = None
cam = link('cam', bpy.data.cameras.new('cam')); sc.camera = cam; cam.data.clip_end = 200
POSE = dict(A=(34, 38, 0), B=(28, 48, 40), C=(14, 38, 0))[PROP]; O5 = 6.0
VIEWS = {   # azimuth, elevation, lens (None = orthographic, 6 m wide), distance, target: the 2.5 m generator's cameras at twice the distance
    'beauty': (-33, 15, 85, 19.2, (0, 0, -.10)), 'rear34': (148, 20, 85, 19.2, (0, 0, -.10)), 'front': (0, 0, None, 24, (0, 0, 0)), 'rear': (180, 0, None, 24, (0, 0, 0)), 'side': (90, 0, None, 24, (0, 0, 0)),
    'close': (-20, 7, 85, 9.4, (0, 0, .10)), 'coreside': (78, 6, 85, 9.4, (0, 0, .10)), 'corerear': (155, 10, 85, 9.4, (0, 0, .10)), 'coretop': (-30, 52, 85, 9.8, (0, 0, .10)), 'top': (0, 89.9, None, 24, (0, 0, 0)), 'far': (-28, 9, 50, 52, (0, 0, 0)),
    'low': (-26, -4, 40, 9.5, (0, 0, .2)),
    'room': (-30, 3, 25, 11.0, (.2, 0, .25)), 'room2': (16, 8, 25, 11.0, (0, .3, .15)), 'pair': (-24, 9, 60, 21, (1.75, 0, -.25)),
    **dict(A={'detail': (-50, 16, 100, 7.6, (-1.25, -1.45, .95)), 'detail2': (47, 6, 100, 8.2, (2.0, -.5, -.45))},
           B={'detail': (-20, 24, 100, 7.6, (-.75, -1.0, -1.25)), 'detail2': (78, 10, 100, 8.2, (1.7, -1.6, .2))},
           C={'detail': (-52, 14, 100, 7.6, (-1.35, -.9, .95)), 'detail2': (152, 12, 100, 8.4, (.45, 1.9, .2))})[PROP],
}
CORES = [dict(ctr=[0, 0, ZC], **DATA['core'])] if DATA['core'] else []
def set_view(n):
    az, el, lens, dist, tgt = VIEWS[n]; ps = POSE; a, e = math.radians(az), math.radians(el)
    d = Vector((math.sin(a) * math.cos(e), -math.cos(a) * math.cos(e), math.sin(e))); cam.location = Vector(tgt) + d * dist
    cam.rotation_euler = (-d).to_track_quat('-Z', 'Y').to_euler(); cam.data.type = 'PERSP' if lens else 'ORTHO'; cam.data.ortho_scale = O5; cam.data.lens = lens or 50
    RIG.rotation_euler = (0, 0, math.radians(az + 33) if SCENE != 'room' else 0)
    if FLOOR: FLOOR.hide_render = abs(el) > 60 or el < -5
    pose(*ps); return ps
def look(az, el, dist, tgt, lens):
    a, e = math.radians(az), math.radians(el); d = Vector((math.sin(a) * math.cos(e), -math.cos(a) * math.cos(e), math.sin(e)))
    cam.location = Vector(tgt) + d * dist; cam.rotation_euler = (-d).to_track_quat('-Z', 'Y').to_euler(); cam.data.lens = lens; cam.data.type = 'PERSP'
def camera_info(ps):
    bpy.context.view_layer.update(); M = cam.matrix_world; ax = lambda i: list(M.col[i].xyz)
    return dict(pos=list(M.translation), right=ax(0), up=ax(1), fwd=[-v for v in ax(2)], ortho=O5 if cam.data.type == 'ORTHO' else 0, tan=18.0 / cam.data.lens, aspect=RESY / RESX, cores=CORES)
sc.render.resolution_x, sc.render.resolution_y = RESX, RESY; sc.view_layers[0].use_pass_z = True
im = sc.render.image_settings
RL, LAMP = globals().get('RL', []), 7.0      # room light fittings
LG = 4      # same light on the machine as in the 2.5 m generator: more power is shown by structure, not by brightness
def shot(stem, info, only=None):
    json.dump(info, open(os.path.join(OUT, stem + '.json'), 'w'))
    for k, spp in (('studio', SPP), ('core', SPP), ('strip', 12)):
        if only and k not in only: continue
        for l, p in STUDIO: l.energy = p if k == 'studio' else 0
        bg.inputs[1].default_value = 1 if k == 'studio' else 0; cl.energy = 40 * LG if k == 'core' else 0
        if CL2: CL2.energy = 40 if k == 'core' else 0
        for b in EM: b.inputs['Emission Strength'].default_value = 1 if k == 'strip' else 0
        for b in RL: b.inputs['Emission Strength'].default_value = LAMP if k == 'studio' else 0
        sc.cycles.samples = spp
        try: im.media_type = 'MULTI_LAYER_IMAGE' if k == 'studio' else 'IMAGE'
        except AttributeError: pass
        im.file_format = 'OPEN_EXR_MULTILAYER' if k == 'studio' else 'OPEN_EXR'; im.color_depth = '32' if k == 'studio' else '16'
        sc.render.filepath = os.path.join(OUT, f'{stem}_{k}.exr'); bpy.ops.render.render(write_still=True)
CL2 = None
if SCENE == 'pair': exec(open(os.path.join(HERE, 'pair.py'), encoding='utf-8').read())
only = opt('--only')
for v in opt('--views', 'beauty').split(','): shot(f"{PROP}{opt('--tag', '')}_{v}", camera_info(set_view(v)), only.split(',') if only else None); print('VIEW', v, flush=True)
