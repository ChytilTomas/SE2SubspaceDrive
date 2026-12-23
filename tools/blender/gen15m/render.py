# Look-dev passes of the 1.5 m concepts for comp.py: materials, lights and pass structure of the approved generators' renderer (gen5m/render.py), at this block's size.
#   render.py -- --prop A|B|C --out DIR [--scene studio|bay|vertical|horizontal|inverted|stacked|family|ortho] [--views a,b] [--res WxH] [--spp 64] [--paint r,g,b] [--tag _x]
import bpy, math, os, sys, json, re
from mathutils import Vector, Matrix
ARGV = sys.argv[sys.argv.index('--') + 1:]
opt = lambda k, d=None: ARGV[ARGV.index(k) + 1] if k in ARGV else d
HERE = os.path.dirname(os.path.abspath(__file__)); ROOT = os.path.abspath(os.path.join(HERE, '..', '..', '..')); BIN = os.path.join(ROOT, 'bin', 'generator-1.5m')
PROP, OUT = opt('--prop'), os.path.abspath(opt('--out')); os.makedirs(OUT, exist_ok=True)
RESX, RESY = (int(v) for v in opt('--res', '1000x1000').split('x')); SPP = int(opt('--spp', 64)); SCENE = opt('--scene', 'studio'); FAMILY = SCENE == 'family'; SP, ZC = (2.0 if FAMILY else 1.1), 0.0; P0 = Vector((0, 0, 0))
bpy.ops.wm.open_mainfile(filepath=os.path.join(BIN, PROP + '.blend')); sc = bpy.context.scene
_r = open(os.path.join(HERE, '..', 'gen5m', 'render.py'), encoding='utf-8').read(); cut = lambda a, b: _r[_r.index(a):_r.index(b)]
sc.render.engine = 'CYCLES'; exec(cut('pr = bpy.context', '# ---------------------------------------------------------------- materials'))
exec(cut('W = (.56', 'EM, GRP = [], {}').replace("'Radius'].default_value = .005", "'Radius'].default_value = .0025").replace("'Distance'].default_value = .03", "'Distance'].default_value = .018")); EM = []
def link(n, d): o = bpy.data.objects.new(n, d); sc.collection.objects.link(o); return o

# ---------------------------------------------------------------- machines: every placed generator is a copy of the loaded objects under one matrix, with its own core
OFFX = dict(base=0.0, ring1=10.0, ring2=20.0, ring3=30.0); have = {}; CORES, LIGHTS = [], []
def convert(ob):
    for s in ob.material_slots:
        n = s.material.name.split('.')[0]
        if n not in have:
            have[n] = s.material; k = n[2:]
            if n.startswith('H_') and (k in SETS['hybrid'] or k in COMMON): principled(s.material, *(SETS['hybrid'].get(k) or COMMON[k]), k == 'paint')
            elif n.startswith('Subspace') or n == 'Terminal': emissive(s.material)
        s.material = have[n]
def load(path):
    if path is None: obs = [o for o in sc.objects if o.type == 'MESH']
    else:
        with bpy.data.libraries.load(path) as (src, dst): dst.objects = src.objects
        obs = [o for o in dst.objects if o and o.type == 'MESH']
    keep = [o for o in obs if not o.hide_render and 'grp' in o]
    for o in obs:
        if o not in keep: bpy.data.objects.remove(o)
        else: convert(o)
    return keep
def place(objs, rings, pose, M, zc, core, light, first):
    """One machine at M; ring poses about its own pivot; core data in the machine's own frame (the shader works there)."""
    T, W = Matrix.Translation((0, 0, zc)), {}
    for (g, ax, par), q in zip(rings, pose): W[g] = (W[par] if par else Matrix.Identity(4)) @ Matrix.Rotation(math.radians(q), 4, Vector(ax).normalized())
    for o in objs:
        if not first: o = o.copy(); sc.collection.objects.link(o)
        elif o.name not in sc.collection.all_objects: sc.collection.objects.link(o)
        g = o['grp']; o.matrix_world = M if g == 'base' else M @ T @ W[g] @ T.inverted() @ Matrix.Translation((-OFFX[g], 0, 0))
    p = M @ Vector((0, 0, zc)); CORES.append(dict(core, ctr=list(p), rot=[list(r) for r in M.to_3x3()])); l = bpy.data.lights.new('core', 'POINT'); l.energy = 0; l.shadow_soft_size = light[1]; o = link('core', l); o.location = p; o.visible_camera = False; LIGHTS.append((l, light[0]))
D15 = json.load(open(os.path.join(BIN, PROP + '.json'))); POSE = dict(A=(24,), B=(16,), C=(12, 20), G=(12, 20))[PROP]; OBJ = load(None); L15 = (15, .13)
RY, RX = (lambda d: Matrix.Rotation(math.radians(d), 4, 'Y')), (lambda d: Matrix.Rotation(math.radians(d), 4, 'X')); MT = lambda *v: Matrix.Translation(v)
TURN = float(opt('--turn', 0))
def me15(M=Matrix.Identity(4), first=True, turn=0):
    q_ = [q + turn + TURN for q in POSE]; place(OBJ, D15['rings'], q_, M, 0, D15['core'], L15, first)
    if 'glass' in D15['core']: t = D15['core']['tip']['az']; CORES[-1]['tips'] = [math.radians(t + q_[0]), math.radians(t + q_[1])]; glass(M, D15['core']['glass'])
GLASS_OBS = {}
def glass(M, g):
    """The two faces a back-face-culled closed tube shows: the near outer one and the far inner one. Seen only in their own passes: white diffuse + mirror, so comp.py can weigh both as the game does."""
    m = bpy.data.materials.new('glass'); m.use_nodes = True; nt = m.node_tree; nt.nodes.clear(); N = lambda t: nt.nodes.new('ShaderNode' + t); L = nt.links.new; ge, tr, df, gl, mx, m2, o = N('NewGeometry'), N('BsdfTransparent'), N('BsdfDiffuse'), N('BsdfGlossy'), N('MixShader'), N('MixShader'), N('OutputMaterial')
    df.inputs['Color'].default_value = gl.inputs['Color'].default_value = (1, 1, 1, 1); gl.inputs['Roughness'].default_value = .07; mx.name = 'surface'; L(df.outputs[0], mx.inputs[1]); L(gl.outputs[0], mx.inputs[2]); L(ge.outputs['Backfacing'], m2.inputs[0]); L(mx.outputs[0], m2.inputs[1]); L(tr.outputs[0], m2.inputs[2]); L(m2.outputs[0], o.inputs['Surface'])
    for k, r, s in (('near', g['ro'], 1), ('far', g['ri'], -1)):
        n = 512; r *= 1.004; c = [(math.cos(math.tau * i / n), math.sin(math.tau * i / n)) for i in range(n)]; me = bpy.data.meshes.new(k); h = g['h']; me.from_pydata([(r * x, r * y, z) for z in (-h, h) for x, y in c], [], [((i, (i + 1) % n, n + (i + 1) % n, n + i)[::s]) for i in range(n)]); me.shade_smooth(); me.materials.append(m)
        ob = link('glass_' + k, me); ob.matrix_world = M; ob.hide_render = True; ob.visible_shadow = ob.visible_diffuse = ob.visible_glossy = ob.visible_transmission = False; GLASS_OBS.setdefault(k, []).append(ob)

# ---------------------------------------------------------------- light and stage
RIG = link('rig', None); STUDIO, RL = [], []
def area(loc, sx, sy, power, col=(1, 1, 1), aim=(0, 0, 0), sp=None):
    k = SP if sp is None else sp; l = bpy.data.lights.new('a', 'AREA'); l.shape = 'RECTANGLE'; sx, sy, power, loc, aim = sx * k, sy * k, power * k * k, tuple(v * k for v in loc), tuple(v * k for v in aim); l.size, l.size_y, l.energy, l.color = sx, sy, power, col
    o = link('a', l); o.location = loc; o.rotation_euler = (Vector(aim) - Vector(loc)).to_track_quat('-Z', 'Y').to_euler(); o.parent = RIG; o.visible_camera = False; STUDIO.append((l, power * .82))
def studio():
    area((-4.6, -4.6, 3.4), 1.8, 4.2, 430, (1, .975, .94)); area((4.8, -4.4, 1.2), .8, 4.5, 120, (.86, .93, 1)); area((0, -.6, 5.6), 5.0, .9, 260); area((3.6, 4.8, 3.6), .9, 4.2, 420, (.86, .93, 1)); area((-4.6, 4.2, 2.4), .7, 4.0, 240, (1, .97, .93))
w = bpy.data.worlds.new('W'); sc.world = w; w.use_nodes = True; bg = w.node_tree.nodes['Background']; bg.inputs[0].default_value = (.018, .020, .024, 1) if SCENE in ('studio', 'family', 'ortho') else (.010, .011, .013, 1); FLOOR = None
def floor(z, r0, r1):
    global FLOOR
    fl = bpy.data.meshes.new('floor'); fl.from_pydata([(-60, -60, z), (60, -60, z), (60, 60, z), (-60, 60, z)], [], [(0, 1, 2, 3)]); m = bpy.data.materials.new('floor'); m.use_nodes = True; fl.materials.append(m); FLOOR = link('floor', fl); nt = m.node_tree; N, L = nt.nodes.new, nt.links.new; fb = nt.nodes['Principled BSDF']; fb.inputs['Roughness'].default_value = .42
    ge, ln, mr, s, s2, tr, mx = (N('ShaderNode' + k) for k in ('NewGeometry', 'VectorMath', 'MapRange', 'VectorMath', 'Math', 'BsdfTransparent', 'MixShader')); ln.operation = 'LENGTH'; mr.interpolation_type = 'SMOOTHERSTEP'; L(ge.outputs['Position'], ln.inputs[0]); L(ln.outputs['Value'], mr.inputs[0])
    for i, x in enumerate((r0, r1, 1.0, 0.0)): mr.inputs[i + 1].default_value = x
    s.operation = 'SCALE'; s.inputs[0].default_value = (.034, .0355, .039); L(mr.outputs[0], s.inputs['Scale']); L(s.outputs[0], fb.inputs['Base Color']); s2.operation = 'MULTIPLY'; s2.inputs[1].default_value = .5; L(mr.outputs[0], s2.inputs[0]); L(s2.outputs[0], fb.inputs['Specular IOR Level'])
    L(mr.outputs[0], mx.inputs[0]); L(tr.outputs[0], mx.inputs[1]); L(fb.outputs[0], mx.inputs[2]); L(mx.outputs[0], nt.nodes['Material Output'].inputs[0])
S = lambda az, el, d=5.76, t=(0, 0, 0), lens=85: (az, el, lens, d, t)
FIX = SCENE not in ('studio', 'family', 'ortho', 'icon')
if FIX: SP = 1.0
if SCENE == 'studio': me15(); studio(); floor(-.7515, 1.1, 4.6)
elif SCENE == 'icon': exec(open(os.path.join(HERE, 'icons.py'), encoding='utf-8').read())
elif SCENE in ('family', 'ortho'): exec(open(os.path.join(HERE, 'family.py'), encoding='utf-8').read())
else: exec(open(os.path.join(HERE, 'installs.py'), encoding='utf-8').read())

cam = link('cam', bpy.data.cameras.new('cam')); sc.camera = cam; cam.data.clip_end = 200; O15 = 1.8
VIEWS = {'beauty': S(-19, 12, 5.2), 'rear34': S(161, 22, 5.2), 'front': S(0, 0, 7.2, lens=None), 'rear': S(180, 0, 7.2, lens=None), 'side': S(90, 0, 7.2, lens=None), 'top': S(0, 90, 7.2, lens=None), 'bottom': S(0, -90, 7.2, lens=None), 'close': S(-13, 7, 2.7),
         'detail': dict(A=S(-34, 14, 1.9, (-.10, -.28, -.50), 100), B=S(-34, 14, 1.9, (-.18, -.28, -.46), 100), C=S(-34, 16, 1.9, (-.08, -.28, -.46), 100))[PROP.replace('G', 'C')], 'detail2': dict(A=S(38, -12, 1.9, (.22, -.28, .48), 100), B=S(38, -12, 1.9, (.20, -.28, .46), 100), C=S(38, -14, 1.9, (.18, -.28, .46), 100))[PROP.replace('G', 'C')]}
VIEWS.update(angle1=S(62, 24, 3.0), angle2=S(152, -14, 3.0), angle3=S(-28, 40, 3.0))      # the chamber from other sides, above and below
VIEWS.update(globals().get('SCENE_VIEWS', {}))
def set_view(n):
    az, el, lens, dist, tgt = VIEWS[n]; a, e = math.radians(az), math.radians(el); d = Vector((math.sin(a) * math.cos(e), -math.cos(a) * math.cos(e), math.sin(e))); cam.location = Vector(tgt) + d * dist
    q = (-d).to_track_quat('-Z', 'Y') if abs(el) < 89 else Matrix(((1, 0, 0), (0, 1, 0), (0, 0, 1)) if el > 0 else ((1, 0, 0), (0, -1, 0), (0, 0, -1))).to_quaternion(); cam.rotation_euler = q.to_euler(); cam.data.type = 'PERSP' if lens else 'ORTHO'; cam.data.ortho_scale = globals().get('ORTHO', O15); cam.data.lens = lens or 50
    RIG.rotation_euler = (math.pi if el < -60 and not FIX else 0, 0, 0 if FIX else math.radians(az + 33))      # seen from below: the lights turn over with the view, as if the machine were turned
    if FLOOR: FLOOR.hide_render = abs(el) > 60 or el < -3
def camera_info():
    bpy.context.view_layer.update(); M = cam.matrix_world; ax = lambda i: list(M.col[i].xyz); return dict(pos=list(M.translation), right=ax(0), up=ax(1), fwd=[-v for v in ax(2)], ortho=globals().get('ORTHO', O15) if cam.data.type == 'ORTHO' else 0, tan=18.0 / cam.data.lens, aspect=RESY / RESX, cores=CORES)
sc.render.resolution_x, sc.render.resolution_y = RESX, RESY; sc.view_layers[0].use_pass_z = True; im = sc.render.image_settings; LAMP = 7.0; only = opt('--only')
for v in opt('--views', 'beauty').split(','):
    set_view(v); stem = f"{PROP}{opt('--tag', '')}_{v}"; info = camera_info(); info['cores'].sort(key=lambda c: -(Vector(c['ctr']) - Vector(info['pos'])).length); json.dump(info, open(os.path.join(OUT, stem + '.json'), 'w'))
    for k, spp in (('studio', SPP), ('core', SPP), ('strip', 12)):
        if only and k not in only.split(','): continue
        for l, p in STUDIO: l.energy = p if k == 'studio' else 0
        bg.inputs[1].default_value = 1 if k == 'studio' else 0
        for l, p in LIGHTS: l.energy = p if k == 'core' else 0
        for b in EM: b.inputs['Emission Strength'].default_value = 1 if k == 'strip' else 0
        for b in RL: b.inputs['Emission Strength'].default_value = LAMP if k == 'studio' else 0
        sc.cycles.samples = spp
        try: im.media_type = 'MULTI_LAYER_IMAGE' if k == 'studio' else 'IMAGE'
        except AttributeError: pass
        im.file_format = 'OPEN_EXR_MULTILAYER' if k == 'studio' else 'OPEN_EXR'; im.color_depth = '32' if k == 'studio' else '16'; sc.render.filepath = os.path.join(OUT, f'{stem}_{k}.exr'); bpy.ops.render.render(write_still=True)
    if GLASS_OBS and not only:      # light arriving at the glass, per face and lighting: a pure mirror pass and a pure diffuse pass, each denoised like the rest
        hid = [o for o in sc.objects if o.type in ('MESH', 'CURVE') and o.visible_camera and not o.name.startswith("glass_")]; mixes = [n for m in bpy.data.materials if m.name.startswith('glass') and m.use_nodes for n in m.node_tree.nodes if n.name == 'surface']
        for o in hid: o.visible_camera = False
        for b in EM: b.inputs['Emission Strength'].default_value = 0
        try: im.media_type = 'IMAGE'
        except AttributeError: pass
        im.file_format = 'OPEN_EXR'; im.color_depth = '16'
        for g in ('near', 'far'):
            for h_, obs in GLASS_OBS.items():
                for ob in obs: ob.hide_render = h_ != g
            for k in ('studio', 'core'):
                for l, p in STUDIO: l.energy = p if k == 'studio' else 0
                bg.inputs[1].default_value = 1 if k == 'studio' else 0
                for l, p in LIGHTS: l.energy = p if k == 'core' else 0
                for b in RL: b.inputs['Emission Strength'].default_value = LAMP if k == 'studio' else 0
                for part_, f in (('spec', 1), ('dif', 0)):
                    for n in mixes: n.inputs[0].default_value = f
                    sc.cycles.samples = max(SPP, 32) if f else 12; sc.render.filepath = os.path.join(OUT, f'{stem}_g{g}_{k}_{part_}.exr'); bpy.ops.render.render(write_still=True)
        for obs in GLASS_OBS.values():
            for ob in obs: ob.hide_render = True
        for o in hid: o.visible_camera = True
    print('VIEW', v, flush=True)
