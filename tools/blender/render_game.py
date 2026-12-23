# Static PNG renders of the game-ready Standard or Capital (--variant Advanced) generator, from the exact files the SDK exports (Blender 5.x, headless):
#   blender -b --factory-startup --python tools/blender/render_game.py -- [--variant Advanced | --pair] [--out planning/previews/iterations/work] [--views concept,front,...] [--prefix name-] [--quick]
# Views: front, rear, left, right, top, bottom (orthographic), front-34 (= concept), rear-34, pair, pair-rear, cu-* close-ups. Output is opaque
# on a (30, 30, 36) studio backdrop.
# --pair: both generators side by side on one deck (views pair, pair-rear).
# Reads the ASCII FBX LOD0 files written by mod/make-generator-models.cjs (base + ring subparts at the manifest pivot) and the PNG
# sources of the baked materials. Shading uses only what SE2 has: albedo, metalness, roughness, tangent normal (OpenGL +Y), AO and,
# for the emissive materials, SE2's own blend (colour -> EmissiveColor by 1 - 1/(E+1), E = emissive * multiplier).
# Emissive parts light nothing around them (no SE2 light component on the block), so they are hidden from other surfaces' rays.
# Bloom is a compositor glare, standing in for the game's bloom.
import bpy, math, os, re, sys, json
from mathutils import Vector

ARGV = sys.argv[sys.argv.index('--') + 1:] if '--' in sys.argv else []
opt = lambda k, d=None: ARGV[ARGV.index(k) + 1] if k in ARGV else d
ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), '..', '..'))
OUT = os.path.join(ROOT, opt('--out', 'planning/previews/iterations/work'))    # final previews: final_previews.sh
QUICK = '--quick' in ARGV
PAIR = '--pair' in ARGV
VARIANT = opt('--variant', 'Standard'); CAP = VARIANT != 'Standard' or PAIR
COMPACT = VARIANT == 'Compact'
S = .5 if COMPACT else 2.0 if CAP else 1.0                 # scene scale: lights, camera and floor follow the block size (2.5 / 5 m)
GEN = os.path.join(ROOT, opt('--gen', 'mod/SubspaceDrive/Assets/Generator'))      # --gen bin/texhd/before: the assets before the texture review
MANS = json.load(open(os.path.join(ROOT, 'mod', 'generator-models.json')))
# loaded generators: variant -> offset (author space); the pair stands on the Capital's deck level
PLACED = {'Standard': Vector((-2.6, 0, -1.25)), 'Advanced': Vector((1.4, 0, 0))} if PAIR else {VARIANT: Vector((0, 0, 0))}
PREFIX = opt('--prefix') or ('pair-game-' if PAIR else 'cap-game-' if CAP else 'std-game-')
zc_of = lambda v: -(MANS[v]['pivot'][2] - .125)          # pivot height, game -> author: z = -z_game
WORKING = '--dormant' not in ARGV
ICON = '--icon' in ARGV                 # build-menu icon (tools/make-icons.py): 3/4 view, transparent RGBA, no floor, backdrop or bloom

bpy.ops.wm.read_factory_settings(use_empty=True)
sc = bpy.context.scene
sc.render.engine = 'CYCLES'
try:
    prefs = bpy.context.preferences.addons['cycles'].preferences
    prefs.compute_device_type = 'OPTIX'; prefs.get_devices()
    for d in prefs.devices: d.use = d.type == 'OPTIX'
    sc.cycles.device = 'GPU'
except Exception as e: print('CPU render', e)
sc.cycles.samples = 48 if QUICK else 256
sc.cycles.use_denoising = True
sc.view_settings.view_transform = 'AgX'; sc.view_settings.look = 'AgX - Medium High Contrast'; sc.view_settings.exposure = -0.9 if ICON else -1.5

def parse_fbx(path):
    """Geometry of our ASCII FBX writer: triangles, direct per-corner normals and UVs, per-polygon material index."""
    text = open(path, encoding='utf-8').read()
    mats = re.findall(r'Material: \d+, "Material::(\w+)"', text)
    out = []
    for g in text.split('Geometry: ')[1:]:
        arr = lambda key: [float(v) for v in re.search(key + r': \*\d+ \{ a: ([^}]*) \}', g).group(1).split(',') if v]
        out.append(dict(v=arr('Vertices'), i=[int(x) for x in arr('PolygonVertexIndex')], n=arr('Normals'), uv=arr('UV'),
                        ui=[int(x) for x in arr('UVIndex')], m=[int(x) for x in arr('Materials')]))
    return mats, out

def material(name, var):
    key = f'{var}:{name}'; cap = var == 'Capital'; TEX = os.path.join(GEN, 'Textures', var)
    if key in bpy.data.materials: return bpy.data.materials[key]
    m = bpy.data.materials.new(key); nt = m.node_tree; nt.nodes.clear(); N = nt.nodes.new; L = nt.links.new
    out = N('ShaderNodeOutputMaterial'); bs = N('ShaderNodeBsdfPrincipled'); L(bs.outputs[0], out.inputs[0])
    def img(file, colour):
        n = N('ShaderNodeTexImage'); n.image = bpy.data.images.load(os.path.join(TEX, file), check_existing=True)
        n.image.colorspace_settings.name = 'sRGB' if colour else 'Non-Color'; return n
    metal = re.fullmatch(r'Gen(Std|Cap|Adv|Cmp)Metal[A-Z]?|Gen(Copper(Wound|Bar)|Paint|Gunmetal|Steel)', name); plate = name in ('GenPaint', 'GenGunmetal', 'GenSteel')
    if plate or name.startswith('GenCopper'): TEX = os.path.join(GEN, 'Textures', 'Shared')
    if metal and '--clay' in ARGV:     # neutral grey: no albedo/metal; --clay-detail keeps the baked normal and AO
        bs.inputs['Base Color'].default_value = (.32, .32, .33, 1); bs.inputs['Roughness'].default_value = .55
        if '--clay-detail' in ARGV:
            nm, ao = img(name + '_normal.png', False), img(name + '_ao.png', False)
            mul = N('ShaderNodeMix'); mul.data_type = 'RGBA'; mul.blend_type = 'MULTIPLY'; mul.inputs['Factor'].default_value = .75
            mul.inputs[6].default_value = (.32, .32, .33, 1); L(ao.outputs[0], mul.inputs[7]); L(mul.outputs[2], bs.inputs['Base Color'])
            nmap = N('ShaderNodeNormalMap'); L(nm.outputs[0], nmap.inputs['Color']); L(nmap.outputs[0], bs.inputs['Normal'])
    elif plate:      # tiling plate materials: colour and roughness only
        L(img(name + '_albedo.png', True).outputs[0], bs.inputs['Base Color']); L(img(name + '_roughness.png', False).outputs[0], bs.inputs['Roughness']); bs.inputs['Metallic'].default_value = 0 if name == 'GenPaint' else 1
    elif metal:
        a, mt, r, nm, ao = (img(f'{name}_{k}.png', k == 'albedo') if k != 'metal' or 'Copper' not in name else None for k in ('albedo', 'metal', 'roughness', 'normal', 'ao'))
        mul = N('ShaderNodeMix'); mul.data_type = 'RGBA'; mul.blend_type = 'MULTIPLY'; mul.inputs['Factor'].default_value = .75
        L(a.outputs[0], mul.inputs[6]); L(ao.outputs[0], mul.inputs[7]); L(mul.outputs[2], bs.inputs['Base Color'])
        L(mt.outputs[0], bs.inputs['Metallic']) if mt else setattr(bs.inputs['Metallic'], 'default_value', 1); L(r.outputs[0], bs.inputs['Roughness'])
        nmap = N('ShaderNodeNormalMap'); L(nm.outputs[0], nmap.inputs['Color']); L(nmap.outputs[0], bs.inputs['Normal'])
    elif name in ('SubspaceStdCore', 'SubspaceCapCore'):
        # SE2 PBREmissive: colour = lerp(albedo, EmissiveColor, 1 - 1/(E+1)), E = emissive * multiplier (lit 12, dormant 1.2)
        mult = 6 if WORKING else 1.2; ecol = (140 / 255, 120 / 255, 1.0) if cap else (105 / 255, 210 / 255, 1.0)   # make-generator-mod.py
        a = img(name + '_albedo.png', True); e = img(name + '_emissive.png', False)
        E = N('ShaderNodeMath'); E.operation = 'MULTIPLY'; E.inputs[1].default_value = mult; L(e.outputs[0], E.inputs[0])
        k = N('ShaderNodeMath'); k.operation = 'ADD'; k.inputs[1].default_value = 1; L(E.outputs[0], k.inputs[0])
        inv = N('ShaderNodeMath'); inv.operation = 'DIVIDE'; inv.inputs[0].default_value = 1; L(k.outputs[0], inv.inputs[1])
        f = N('ShaderNodeMath'); f.operation = 'SUBTRACT'; f.inputs[0].default_value = 1; L(inv.outputs[0], f.inputs[1])
        ec = N('ShaderNodeRGB'); ec.outputs[0].default_value = (*[c ** 2.2 for c in ecol], 1)
        mx = N('ShaderNodeMix'); mx.data_type = 'RGBA'; L(f.outputs[0], mx.inputs['Factor']); L(a.outputs[0], mx.inputs[6]); L(ec.outputs[0], mx.inputs[7])
        L(mx.outputs[2], bs.inputs['Base Color']); L(mx.outputs[2], bs.inputs['Emission Color'])
        s = N('ShaderNodeMath'); s.operation = 'MULTIPLY'; s.inputs[1].default_value = .9; L(E.outputs[0], s.inputs[0])
        L(s.outputs[0], bs.inputs['Emission Strength']); bs.inputs['Roughness'].default_value = .35
    elif name in ('SubspaceStatus', 'SubspaceRing1', 'SubspaceRing2', 'SubspaceRing3'):
        # working state: SubspaceReady (60, 200, 255), multiplier 22; Capital status and rings 1/3: SubspaceWarp2 (95, 60, 255); dormant: EmissiveOff
        bs.inputs['Base Color'].default_value = (.02, .03, .035, 1); bs.inputs['Roughness'].default_value = .3
        if WORKING:
            col = (95, 60, 255) if cap and name != 'SubspaceRing2' else (60, 200, 255)
            bs.inputs['Emission Color'].default_value = (*[(c / 255) ** 2.2 for c in col], 1); bs.inputs['Emission Strength'].default_value = 14
    elif name == 'SubspaceGlass':       # the 1.5 m generator's chamber: faint cyan coating and its reflections (stands in for PBRTransparent)
        nt.nodes.remove(bs); tr_ = N('ShaderNodeBsdfTransparent'); gl_ = N('ShaderNodeBsdfGlossy'); fr = N('ShaderNodeFresnel'); mx = N('ShaderNodeMixShader')
        tr_.inputs[0].default_value = (.90, .97, .98, 1); gl_.inputs[0].default_value = (.60, .92, 1, 1); gl_.inputs[1].default_value = .07; fr.inputs[0].default_value = 1.35
        L(fr.outputs[0], mx.inputs[0]); L(tr_.outputs[0], mx.inputs[1]); L(gl_.outputs[0], mx.inputs[2]); L(mx.outputs[0], out.inputs[0])
    elif name == 'Terminal':
        bs.inputs['Base Color'].default_value = (.01, .02, .03, 1); bs.inputs['Roughness'].default_value = .15
        bs.inputs['Emission Color'].default_value = (.05, .25, .45, 1); bs.inputs['Emission Strength'].default_value = 1.5
    else:
        bs.inputs['Base Color'].default_value = (.3, .3, .3, 1)
    return m

def load(path, name, var, off):
    mats, geos = parse_fbx(path)
    obs = []
    for gi, g in enumerate(geos):
        me = bpy.data.meshes.new(f'{name}{gi}')
        V = [(g['v'][k] + off.x, -g['v'][k + 1] + off.y, -g['v'][k + 2] + off.z) for k in range(0, len(g['v']), 3)]   # game -> author
        faces = []; idx = []
        for x in g['i']:
            if x < 0: idx.append(-x - 1); faces.append(idx); idx = []
            else: idx.append(x)
        me.from_pydata(V, [], faces)
        uvl = me.uv_layers.new(name='UVMap')
        for li in range(len(me.loops)):
            j = g['ui'][li]; uvl.data[li].uv = (g['uv'][2 * j], g['uv'][2 * j + 1])
        nrm = [(g['n'][3 * li], -g['n'][3 * li + 1], -g['n'][3 * li + 2]) for li in range(len(me.loops))]
        for mn in mats: me.materials.append(material(mn, var))
        for p, mi in zip(me.polygons, g['m']): p.material_index = mi; p.use_smooth = True
        me.normals_split_custom_set(nrm)
        ob = bpy.data.objects.new(me.name, me); sc.collection.objects.link(ob); obs.append(ob)
    return obs

objs = []
for var, off in PLACED.items():
    MD, NM = os.path.join(GEN, 'Models', var), MANS[var]['name']
    if '--rings-only' not in ARGV: objs += load(os.path.join(MD, NM + '.fbx'), f'{var}/base', var, off)
    for k in range(len(MANS[var]['ringAxes'])): objs += load(os.path.join(MD, f'{NM}_Ring{k + 1}.fbx'), f'{var}/ring{k + 1}', var, off + Vector((0, 0, zc_of(var))))
# emissive surfaces must not light or reflect into the rest (SE2 emissives are not light sources): split them into objects
# that other rays do not see
import bmesh
from mathutils import Matrix
def pose(a, b, c=0):
    if COMPACT: return      # counter-turning rotors, drawn at rest
    """Animation pose about the pivot: ring 1 a degrees about its axis (Z; Advanced: Y), ring 2 b degrees about ring 1's X,
    ring 3 (Capital) c degrees about ring 2's Z."""
    for var, off in PLACED.items():
        ax = [Vector((x, -y, -z)) for x, y, z in MANS[var]['ringAxes']] + [Vector((0, 0, 1))]      # game -> author
        r1 = Matrix.Rotation(math.radians(a), 4, ax[0]); r2 = r1 @ Matrix.Rotation(math.radians(b), 4, ax[1]); r3 = r2 @ Matrix.Rotation(math.radians(c), 4, ax[2])
        P = Matrix.Translation(off + Vector((0, 0, zc_of(var)))); Pi = P.inverted()
        for ob in sc.objects:
            for k, r in (('ring1', r1), ('ring2', r2), ('ring3', r3)):
                if ob.name.startswith(f'{var}/{k}'): ob.matrix_world = P @ r @ Pi
for ob in list(objs):
    me = ob.data
    em = [i for i, m in enumerate(me.materials) if m.name.split(':')[-1].startswith('Subspace') and not m.name.endswith(':SubspaceGlass') or m.name.endswith(':Terminal')]
    if not em: continue
    dup = ob.copy(); dup.data = me.copy(); sc.collection.objects.link(dup)
    for target, drop_em in ((ob, True), (dup, False)):
        bm = bmesh.new(); bm.from_mesh(target.data)
        bmesh.ops.delete(bm, geom=[f for f in bm.faces if (f.material_index in em) == drop_em], context='FACES')
        bm.to_mesh(target.data); bm.free()
    dup.visible_diffuse = dup.visible_glossy = dup.visible_transmission = dup.visible_volume_scatter = False
    dup.visible_shadow = False

# ---- studio like the concept: charcoal backdrop, soft key from upper front-left, cool fill, rim from behind
# world: the camera sees the dark backdrop, reflections see a soft studio gradient (stands in for SE2's skybox image lighting)
w = bpy.data.worlds.new('W'); sc.world = w
wn = w.node_tree.nodes; wl = w.node_tree.links
bg = wn['Background']; amb = wn.new('ShaderNodeBackground'); lp = wn.new('ShaderNodeLightPath'); mix = wn.new('ShaderNodeMixShader')
grad = wn.new('ShaderNodeTexGradient'); grad.gradient_type = 'LINEAR'; tc = wn.new('ShaderNodeTexCoord'); mp = wn.new('ShaderNodeMapping')
mp.inputs['Rotation'].default_value = (0, -math.pi / 2, 0); wl.new(tc.outputs['Generated'], mp.inputs[0]); wl.new(mp.outputs[0], grad.inputs[0])
ramp = wn.new('ShaderNodeValToRGB'); ramp.color_ramp.elements[0].color = (.02, .02, .025, 1); ramp.color_ramp.elements[1].color = (.30, .31, .34, 1)
wl.new(grad.outputs[0], ramp.inputs[0]); wl.new(ramp.outputs[0], amb.inputs[0])
bg.inputs[0].default_value = (.016, .016, .02, 1)
wl.new(lp.outputs['Is Camera Ray'], mix.inputs[0]); wl.new(amb.outputs[0], mix.inputs[1]); wl.new(bg.outputs[0], mix.inputs[2])
wl.new(mix.outputs[0], wn['World Output'].inputs[0])
def area(name, loc, size, power, colour=(1, 1, 1)):
    l = bpy.data.lights.new(name, 'AREA'); l.size = size * S; l.energy = power * S * S; l.color = colour
    o = bpy.data.objects.new(name, l); sc.collection.objects.link(o); o.location = Vector(loc) * S
    if 'RIG' in globals(): o.parent = RIG
    d = Vector((0, 0, 0)) - Vector(loc); o.rotation_euler = d.to_track_quat('-Z', 'Y').to_euler(); return o
RIG = bpy.data.objects.new('rig', None); sc.collection.objects.link(RIG)   # lights turn with the camera (same light per view)
area('key', (-4.0, -7.0, 2.8), 4.0, 1500)        # low front-left key: reaches into the window like the concept's
area('fill', (5.0, -6.0, .8), 6.0, 420, (.85, .9, 1.0))
area('rim', (2.5, 6.0, 6.0), 3.0, 500)
area('top', (-1.0, -2.0, 7), 4.0, 260)
floor = bpy.data.meshes.new('floor'); floor.from_pydata([(-400, -400, -1.25 * S), (400, -400, -1.25 * S), (400, 400, -1.25 * S), (-400, 400, -1.25 * S)], [], [(0, 1, 2, 3)])
fm = bpy.data.materials.new('floor'); fb = fm.node_tree.nodes['Principled BSDF']; fb.inputs['Base Color'].default_value = (.016, .016, .02, 1); fb.inputs['Roughness'].default_value = .9
floor.materials.append(fm); fo = bpy.data.objects.new('floor', floor); sc.collection.objects.link(fo)
fo.is_shadow_catcher = True; sc.render.film_transparent = True     # the shadow catcher needs a transparent film; the compositor lays the backdrop
BACKDROP = (.077, .077, .092)        # linear; displays as (30, 30, 36) through AgX at exposure -1.5 (the compare sheets. grey)
sc.render.image_settings.color_mode = 'RGBA' if ICON else 'RGB'
if ICON: fo.hide_render = True

# compositor bloom
if hasattr(sc, 'use_nodes'): sc.use_nodes = True
try:
    tree = sc.compositing_node_group if hasattr(sc, 'compositing_node_group') else sc.node_tree
    if tree is None:
        tree = bpy.data.node_groups.new('comp', 'CompositorNodeTree'); sc.compositing_node_group = tree
    nodes = tree.nodes; nodes.clear()
    rl = nodes.new('CompositorNodeRLayers'); gl = nodes.new('CompositorNodeGlare')
    # opaque studio backdrop BEFORE the bloom: with a transparent film the glare spread blue light into alpha-0 pixels and the
    # shadow catcher left noisy low alpha (blue/white speckle and a frame on light or checker backgrounds; renderer, not assets)
    ao = nodes.new('CompositorNodeAlphaOver')
    ao.inputs['Background'].default_value = (*BACKDROP, 1); tree.links.new(rl.outputs['Image'], ao.inputs['Foreground'])
    try:
        gl.glare_type = 'BLOOM'; gl.quality = 'HIGH'; gl.mix = -.55; gl.threshold = 1.2; gl.size = 7
    except Exception:
        gl.inputs['Type'].default_value = 'Bloom'; gl.inputs['Threshold'].default_value = 1.2; gl.inputs['Strength'].default_value = .45
    outn = nodes.new('NodeGroupOutput') if not hasattr(bpy.types, 'CompositorNodeComposite') else nodes.new('CompositorNodeComposite')
    if outn.bl_idname == 'NodeGroupOutput': tree.interface.new_socket('Image', in_out='OUTPUT', socket_type='NodeSocketColor')
    if ICON: tree.links.new(rl.outputs['Image'], outn.inputs[0])     # straight alpha, no backdrop or glare
    else: tree.links.new(ao.outputs[0], gl.inputs['Image']); tree.links.new(gl.outputs['Image'], outn.inputs[0])
except Exception as e:
    print('no bloom:', e); raise

cam = bpy.data.objects.new('cam', bpy.data.cameras.new('cam')); sc.collection.objects.link(cam); sc.camera = cam
POSES = {'concept': (28, 12, 30), 'front': (25, 15, 30), 'rear': (25, 15, 30), 'right': (80, 15, 30)} if not CAP else {'concept': (12, 0, 0), 'front': (0, 0, 0), 'rear': (0, 0, 0), 'right': (90, 0, 0), 'rear-34': (12, 0, 0)}   # legal animation poses, as drawn on the references (sheet side: ring 1 turned to face the side)    # the concept shows the rings turned: ring 1 ~28 deg about Z, ring 2 tilted
VIEWS = {  # name: azimuth (0 = front, -90 = from -x), elevation, focal length, film, distance
    'concept': (-11, 13, 85, (1000, 1000), 14.0),
    'front': (0, 0, 120, (1000, 1000), 17), 'rear': (180, 0, 120, (1000, 1000), 17),
    'left': (-90, 0, 120, (1000, 1000), 17), 'right': (90, 0, 120, (1000, 1000), 17),
    'top': (0, 90, 120, (1000, 1000), 17), 'bottom': (0, -90, 120, (1000, 1000), 17), 'rear-34': (150, 16, 85, (1000, 1000), 14.0),
    'pair': (-18, 12, 70, (1600, 900), 14.5), 'pair-rear': (155, 14, 70, (1600, 900), 14.5),
}
if PAIR: POSES = {'pair': (20, 12, 30), 'pair-rear': (20, 12, 30)}
if VARIANT == 'Advanced': POSES = {k: (18, 62, 0) for k in ('concept', 'front', 'rear', 'right', 'rear-34', 'near')}; VIEWS['near'] = (-33, 15, 85, (1400, 1400), 9.6)      # the approved still's camera
VIEWS['icon'] = (-35, 22, 85, (1000, 1000), 14.0); POSES['icon'] = POSES['concept']   # native icons: 3/4 from front-left, from above
# close-ups of structural connections (author space, metres): name -> (target, azimuth, elevation, lens, distance)
CLOSE = {'Capital': {
    'cu-brace': ((1.25, -.6, -1.15), -28, 14, 70, 6.0), 'cu-aframe': ((2.3, -1.45, -.85), 62, 10, 70, 6.0),
    'cu-bearing': ((1.7, -.5, .15), -32, 6, 70, 5.5), 'cu-shoulder': ((1.25, -.7, 1.75), -22, -8, 70, 5.5),
    'cu-spindle': ((0, -.3, -1.45), -18, 16, 70, 5.0), 'cu-terminal': ((2.45, -.55, .95), 72, 6, 70, 4.5),
    'cu-fins': ((2.42, -.2, .2), 58, 6, 70, 7.5), 'cu-head': ((1.95, -1.35, 1.45), -24, 4, 70, 4.0),
    'cu-service': ((2.15, -2.45, -1.95), -32, 8, 70, 4.5), 'cu-drum': ((1.8, -.4, .15), -48, 4, 70, 4.2),
    'cu-underside': ((0, 0, -2.3), -32, -38, 45, 11.0), 'cu-foot': ((1.9, -1.9, -2.5), -40, -32, 70, 5.0),
    'cu-column': ((2.45, 0, .05), 78, 4, 55, 7.5), 'cu-headside': ((2.42, -.35, 1.5), 62, 10, 70, 4.2),
    'cu-channel': ((2.44, -.3, -.35), 64, 8, 70, 3.2), 'cu-core': ((0, -.2, .15), -8, 4, 70, 5.0)},
  'Standard': {
    'cu-plinth': ((0, -1.1, -.95), -20, 10, 70, 3.0), 'cu-sidewall': ((1.1, -.15, .05), 68, 6, 70, 3.0),
    'cu-clamp-low': ((.72, -.45, -.62), -24, 16, 70, 2.6), 'cu-clamp-up': ((.72, -.45, .72), -24, -10, 70, 2.6),
    'cu-cover': ((1.15, -.1, .04), 72, 6, 70, 2.4), 'cu-rings': ((0, -.6, .04), -20, 6, 70, 3.4),
    'cu-underside': ((0, 0, -1.15), -32, -38, 45, 5.5), 'cu-foot': ((.95, -.95, -1.25), -40, -32, 70, 2.6),
    'cu-head': ((1.2, -.3, .62), 64, 10, 70, 2.6), 'cu-core': ((0, -.1, .04), -8, 4, 70, 2.6)}}
CLOSE['Compact'] = {'cu-front': ((0, -.45, .56), -16, 12, 70, 1.5), 'cu-corner': ((-.40, -.48, .62), -10, 8, 85, 1.0), 'cu-winding': ((0, -.40, .52), 8, 2, 85, 1.0), 'cu-top': ((.12, -.15, .74), -28, 40, 70, 1.5),
    'cu-stator': ((0, -.42, .48), -24, 4, 70, 1.6), 'cu-lower': ((0, -.42, -.40), -24, 14, 70, 1.6)}
CLOSE['Standard'].update({'cu-winding': ((.47, -.28, .92), -14, 8, 85, 1.7), 'cu-label': ((0, -.33, 1.075), -14, 8, 85, .9), 'cu-corner': ((-1.02, -1.02, -1.08), -30, 18, 85, 1.8), 'cu-rotor': ((.1, -.1, .60), -10, 4, 85, 1.9)})
CLOSE['Advanced'] = {'cu-winding': ((-.55, -1.55, 1.2), -20, 6, 85, 3.0), 'cu-label': ((0, -2.45, -1.80), -14, 8, 85, 2.8), 'cu-corner': ((-2.1, -2.3, -2.0), -28, 16, 85, 3.0), 'cu-rotor': ((.5, 1.0, .8), -8, 4, 85, 5.0)}
for _v, _t in (('Compact', ((0, -.40, .52), 8, 2)), ('Standard', ((.47, -.28, .92), -14, 8)), ('Advanced', ((-.55, -1.55, 1.2), -20, 6))): CLOSE[_v]['cu-same'] = (*_t, 60, 1.2)      # same lens and distance on all three
for k, v in CLOSE.get(VARIANT, {}).items(): VIEWS[k] = v
if '--close' in ARGV and not opt('--views'): ARGV += ['--views', ','.join(CLOSE.get(VARIANT, {}))]
names = (opt('--views') or ('icon' if ICON else 'pair,pair-rear' if PAIR else 'concept,front,rear,left,right,top,rear-34')).split(',')
ORTHO = {'front', 'rear', 'left', 'right', 'top', 'bottom'}
VIEWS['front-34'] = VIEWS['concept']; POSES.setdefault('front-34', POSES.get('concept', (0, 0)))
os.makedirs(OUT, exist_ok=True)
for n in names:
    if n.startswith('cu-'):
        t_, az, el, lens, dist = VIEWS[n]; rx, ry = 1000, 1000
    else:
        az, el, lens, (rx, ry), dist = VIEWS[n]; t_ = None
    pose(*POSES.get(n, (0, 0)))
    RIG.rotation_euler = (0, 0, math.radians(az + 11))      # the rig is set up for the concept view (az -11)
    a, e = math.radians(az), math.radians(el)
    tgt = Vector(t_) if t_ else Vector((0, 0, -.06)) * S; dist *= 1 if t_ else S
    d = Vector((math.sin(a) * math.cos(e), -math.cos(a) * math.cos(e), math.sin(e)))
    if el >= 89: d = Vector((0, -1e-4, 1))
    if el <= -89: d = Vector((0, -1e-4, -1))
    if el < -5: RIG.rotation_euler = (math.pi, 0, math.radians(az + 11))   # light the underside
    cam.location = tgt + d * dist; cam.rotation_euler = (tgt - cam.location).to_track_quat('-Z', 'Y').to_euler()
    cam.data.lens = lens; sc.render.resolution_x, sc.render.resolution_y = rx, ry
    cam.data.type = 'ORTHO' if n in ORTHO else 'PERSP'; cam.data.ortho_scale = 3.4 * S      # the six views are true orthographic
    fo.hide_render = ICON or abs(el) >= 89 or el < -5
    sc.render.filepath = os.path.join(OUT, f'{PREFIX}{n}.png')
    bpy.ops.render.render(write_still=True)
    print('wrote', sc.render.filepath, flush=True)
