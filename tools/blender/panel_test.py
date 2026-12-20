# Material and detailing test: one Standard side armour panel, high source -> game mesh -> baked maps -> render.
#   blender -b --factory-startup --python tools/blender/panel_test.py -- --out <dir> --density 600 --chamfer 2 [--current]
# --density: texels per metre of the baked maps; --chamfer: game-mesh chamfer segments (0 = none);
# --current reproduces the shipped settings (1-segment 5 mm chamfer, no grime/scratch layer, the shipped edge-wear mask).
import bpy, bmesh, math, os, sys
from mathutils import Vector
ARGV = sys.argv[sys.argv.index('--') + 1:] if '--' in sys.argv else []
def opt(k, d=None): return ARGV[ARGV.index(k) + 1] if k in ARGV else d
OUT = os.path.abspath(opt('--out', 'panel')); os.makedirs(OUT, exist_ok=True)
DENS = float(opt('--density', 600)); CHS = int(opt('--chamfer', 2)); CUR = '--current' in ARGV
bpy.ops.wm.read_factory_settings(use_empty=True); sc = bpy.context.scene
sc.render.engine = 'CYCLES'; sc.cycles.device = 'GPU'
try:
    pr = bpy.context.preferences.addons['cycles'].preferences; pr.compute_device_type = 'OPTIX'; pr.get_devices()
    for d in pr.devices: d.use = True
except Exception: sc.cycles.device = 'CPU'

def rrect(w, h, c): return [(-w/2 + c, -h/2), (w/2 - c, -h/2), (w/2, -h/2 + c), (w/2, h/2 - c), (w/2 - c, h/2), (-w/2 + c, h/2), (-w/2, h/2 - c), (-w/2, -h/2 + c)]
def prism(poly, y0, y1, ox=0, oz=0):
    """Front-view polygon (x, z) extruded along -y from y0 to y1 (the front face looks at -y, towards the camera)."""
    bm = bmesh.new(); f = [bm.verts.new((x + ox, y0, z + oz)) for x, z in poly]; b = [bm.verts.new((x + ox, y1, z + oz)) for x, z in poly]
    n = len(poly); bm.faces.new(list(reversed(f))); bm.faces.new(b)
    for i in range(n): bm.faces.new((f[i], f[(i + 1) % n], b[(i + 1) % n], b[i]))
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces); return bm
def box(c, s): return prism([(-s[0]/2, -s[2]/2), (s[0]/2, -s[2]/2), (s[0]/2, s[2]/2), (-s[0]/2, s[2]/2)], c[1] + s[1]/2, c[1] - s[1]/2, c[0], c[2])
def cylY(c, r, y0, y1, seg=24):
    return prism([(r * math.cos(i * 2 * math.pi / seg), r * math.sin(i * 2 * math.pi / seg)) for i in range(seg)], y0, y1, c[0], c[1])
def obj(bm, name, mat=None):
    me = bpy.data.meshes.new(name); bm.to_mesh(me); bm.free(); o = bpy.data.objects.new(name, me); sc.collection.objects.link(o)
    if mat: me.materials.append(mat)
    return o
def bevel(o, w, seg, harden=False):
    if seg <= 0 or w <= 0: return
    b = o.modifiers.new('bev', 'BEVEL'); b.width = w; b.segments = seg; b.limit_method = 'ANGLE'; b.angle_limit = math.radians(30)
    b.harden_normals = harden; b.use_clamp_overlap = True
def cut(o, cutter_bm):
    c = obj(cutter_bm, 'cut'); c.hide_render = True; c.display_type = 'WIRE'
    m = o.modifiers.new('cut', 'BOOLEAN'); m.operation = 'DIFFERENCE'; m.object = c; m.solver = 'MANIFOLD'; CUTTERS.append(c)
def apply(o):
    bpy.context.view_layer.objects.active = o
    for m in list(o.modifiers): bpy.ops.object.modifier_apply(modifier=m.name)
CUTTERS = []

# ---------------------------------------------------------------- bake-source materials (emission = the channel being baked)
SOCK = {}
def bake_mat(name, albedo, metal, rough, wear=True):
    m = bpy.data.materials.new(name); m.use_nodes = True; nt = m.node_tree; nt.nodes.clear(); N = nt.nodes.new; L = nt.links.new
    out = N('ShaderNodeOutputMaterial'); em = N('ShaderNodeEmission'); L(em.outputs[0], out.inputs[0]); tc = N('ShaderNodeTexCoord')
    def noise(scale, detail=4, vec=None):
        n = N('ShaderNodeTexNoise'); n.inputs['Scale'].default_value = scale; n.inputs['Detail'].default_value = detail
        L(vec or tc.outputs['Object'], n.inputs['Vector']); return n.outputs['Fac']
    def ramp(v, a, b, lo=0.0, hi=1.0):
        r = N('ShaderNodeMapRange'); r.inputs['From Min'].default_value = a; r.inputs['From Max'].default_value = b
        r.inputs['To Min'].default_value = lo; r.inputs['To Max'].default_value = hi; L(v, r.inputs['Value']); return r.outputs[0]
    def op(a, b, kind='MULTIPLY'):
        n = N('ShaderNodeMath'); n.operation = kind; n.use_clamp = True
        (L(a, n.inputs[0]) if not isinstance(a, float) else n.inputs[0].__setattr__('default_value', a))
        (L(b, n.inputs[1]) if not isinstance(b, float) else n.inputs[1].__setattr__('default_value', b)); return n.outputs[0]
    # edge mask: rounded (bevel-node) normal against the true normal
    bev = N('ShaderNodeBevel'); bev.inputs['Radius'].default_value = .009 if CUR else .004; bev.samples = 16
    geo = N('ShaderNodeNewGeometry'); d = N('ShaderNodeVectorMath'); d.operation = 'DOT_PRODUCT'
    L(bev.outputs[0], d.inputs[0]); L(geo.outputs['True Normal'], d.inputs[1])
    edge = ramp(d.outputs['Value'], .995, .93) if CUR else ramp(d.outputs['Value'], .999, .985)
    brk = ramp(noise(7, 8), .38, .62) if CUR else ramp(noise(22, 6), .30, .55)
    wm = op(edge, brk) if wear else 0.0
    if CUR:
        grime = 1.0; scr = 0.0
    else:
        ao = N('ShaderNodeAmbientOcclusion'); ao.inputs['Distance'].default_value = .025; ao.samples = 16
        grime = ramp(ao.outputs['AO'], .35, 1.0, .45, 1.0)                                # dark crevices, at bake resolution
        sv = N('ShaderNodeMapping'); sv.inputs['Scale'].default_value = (9, 9, 1.2); L(tc.outputs['Object'], sv.inputs['Vector'])
        vo = N('ShaderNodeTexVoronoi'); vo.feature = 'DISTANCE_TO_EDGE'; vo.inputs['Scale'].default_value = 6; L(sv.outputs[0], vo.inputs['Vector'])
        scr = op(ramp(vo.outputs['Distance'], .012, 0.0), ramp(noise(3, 2), .5, .62))  # sparse fine scratches
    base = N('ShaderNodeRGB'); base.outputs[0].default_value = (*albedo, 1)
    var = ramp(noise(1.8, 3), 0, 1, .92, 1.06); tone = N('ShaderNodeVectorMath'); tone.operation = 'SCALE'
    L(base.outputs[0], tone.inputs[0]); L(var, tone.inputs['Scale'])
    worn = N('ShaderNodeRGB'); worn.outputs[0].default_value = (.58, .58, .59, 1)
    mix = N('ShaderNodeMix'); mix.data_type = 'RGBA'; mask = op(wm, scr, 'MAXIMUM') if not isinstance(scr, float) else wm
    (L(mask, mix.inputs['Factor']) if not isinstance(mask, float) else mix.inputs['Factor'].__setattr__('default_value', mask))
    L(tone.outputs[0], mix.inputs[6]); L(worn.outputs[0], mix.inputs[7])
    alb = mix.outputs[2]
    if not isinstance(grime, float):
        g = N('ShaderNodeVectorMath'); g.operation = 'SCALE'; L(alb, g.inputs[0]); L(grime, g.inputs['Scale']); alb = g.outputs[0]
    def blend(a, b):
        n = N('ShaderNodeMix'); n.data_type = 'FLOAT'; n.inputs[2].default_value = a; n.inputs[3].default_value = b
        (L(mask, n.inputs['Factor']) if not isinstance(mask, float) else n.inputs['Factor'].__setattr__('default_value', mask)); return n.outputs[0]
    rv = ramp(noise(14, 5), 0, 1, rough - .06, rough + .06)
    rm = N('ShaderNodeMix'); rm.data_type = 'FLOAT'; rm.inputs[3].default_value = .30; L(rv, rm.inputs[2])
    (L(mask, rm.inputs['Factor']) if not isinstance(mask, float) else rm.inputs['Factor'].__setattr__('default_value', mask))
    SOCK[name] = {'albedo': alb, 'metal': blend(metal, max(metal, .9)), 'rough': rm.outputs[0], 'em': em, 'nt': nt}
    return m
PAINT = bake_mat('paint', (.30, .30, .31), 0.0, .55)
FRAME = bake_mat('frame', (.12, .122, .13), .35, .48)            # darker layer behind the cover plate, as on the concept
GUN = bake_mat('gun', (.06, .062, .068), .75, .38)
DARK = bake_mat('dark', (.02, .021, .023), .3, .65, wear=False)

# ---------------------------------------------------------------- high source: layered plate, recessed fasteners, louvres
HIGH = []
def hi(bm, mat, bw=.006, seg=3):
    o = obj(bm, 'H', mat); bevel(o, bw, seg, True); HIGH.append(o); return o
frame = hi(prism(rrect(.80, 1.00, .07), 0, -.04), FRAME, .008)
inset = hi(prism(rrect(.62, .58, .05), -.04, -.07), PAINT, .008)
for z in (-.41, .41):                                       # louvre recesses in the frame, slats inside
    cut(frame, box((0, -.04, z), (.56, .05, .085)))
    hi(box((0, -.022, z), (.56, .006, .085)), DARK, .001, 1)          # recess floor
    for k in range(5):
        s = box((0, -.03, z - .032 + k * .016), (.54, .02, .006)); bmesh.ops.rotate(s, verts=s.verts, cent=(0, -.03, z - .032 + k * .016),
                matrix=__import__('mathutils').Matrix.Rotation(math.radians(35), 3, 'X')); hi(s, GUN, .0015, 2)
for x0, z0, w, h in ((0, 0, .70, .66),):                    # seam groove around the inset, cut into the frame face
    for c, s in (((0, -.04, h/2), (w, .008, .006)), ((0, -.04, -h/2), (w, .008, .006)), ((w/2, -.04, 0), (.006, .008, h)), ((-w/2, -.04, 0), (.006, .008, h))):
        cut(frame, box(c, s))
for z in (-.335, .335): cut(frame, box((0, -.04, z), (.80, .008, .005)))   # panel lines between frame sections
for x in (-.25, .25):                                       # recessed socket-head fasteners in counterbores
    for z in (-.23, .23):
        cut(inset, cylY((x, z), .021, -.06, -.08, 32))
        head = hi(cylY((x, z), .015, -.06, -.066, 32), GUN, .0015, 2); cut(head, cylY((x, z), .0065, -.062, -.07, 6))
for x in (-.34, .34):                                       # proud hex bolts on the frame corners
    for z in (-.455, .455): hi(cylY((x, z), .013, -.04, -.048, 6), GUN, .0015, 2)
hi(box((0, -.0705, -.21), (.20, .002, .03)), DARK, .0005, 1)            # small inset label plate
for o in HIGH: apply(o)
for c in CUTTERS: bpy.data.objects.remove(c)

# ---------------------------------------------------------------- game mesh: the plates and real louvre recesses, chamfered
lo_f = obj(prism(rrect(.80, 1.00, .07), 0, -.04), 'Lf'); lo_i = obj(prism(rrect(.62, .58, .05), -.04, -.07), 'Li')
CUTTERS = []
for z in (-.41, .41): cut(lo_f, box((0, -.04, z), (.56, .036, .085)))
for o in (lo_f, lo_i): bevel(o, .005 if CUR else .008, 1 if CUR else CHS, True); apply(o)
for c in CUTTERS: bpy.data.objects.remove(c)
bpy.ops.object.select_all(action='DESELECT'); lo_f.select_set(True); lo_i.select_set(True); bpy.context.view_layer.objects.active = lo_f
bpy.ops.object.join(); LOW = bpy.context.active_object; LOW.name = 'LOW'
me = LOW.data; tris = sum(len(p.vertices) - 2 for p in me.polygons)
for p in me.polygons: p.use_smooth = True
bpy.ops.object.mode_set(mode='EDIT'); bpy.ops.mesh.select_all(action='SELECT')
bpy.ops.uv.smart_project(angle_limit=math.radians(60), island_margin=.004, area_weight=0, scale_to_bounds=False)
bpy.ops.uv.pack_islands(rotate=True, margin_method='FRACTION', margin=.004); bpy.ops.object.mode_set(mode='OBJECT')
uv = me.uv_layers.active.data
def a2(p): return abs(sum(uv[p.loop_indices[i]].uv.x * uv[p.loop_indices[(i + 1) % len(p.loop_indices)]].uv.y - uv[p.loop_indices[(i + 1) % len(p.loop_indices)]].uv.x * uv[p.loop_indices[i]].uv.y for i in range(len(p.loop_indices)))) / 2
uva = sum(a2(p) for p in me.polygons); wa = sum(p.area for p in me.polygons)
RES = max(64, int(round(DENS * math.sqrt(wa / uva))))                 # image size that gives DENS texels per metre
print('PANEL tris', tris, 'world m2 %.3f uv used %.3f res %d -> %.0f px/m (%.2f mm/texel)' % (wa, uva, RES, RES * math.sqrt(uva / wa), 1000 / (RES * math.sqrt(uva / wa))))

# ---------------------------------------------------------------- bake
sc.cycles.samples = 64; sc.render.bake.margin = 6
IM = {}
def img(k, color=True):
    i = bpy.data.images.new(k, RES, RES, alpha=False, float_buffer=not color); i.colorspace_settings.name = 'sRGB' if color else 'Non-Color'; IM[k] = i; return i
tm = bpy.data.materials.new('target'); tm.use_nodes = True; tn = tm.node_tree.nodes.new('ShaderNodeTexImage'); me.materials.clear(); me.materials.append(tm)
def bake(kind, im, **kw):
    tn.image = im; tm.node_tree.nodes.active = tn
    bpy.ops.object.select_all(action='DESELECT')
    for o in HIGH: o.select_set(True)
    LOW.select_set(True); bpy.context.view_layer.objects.active = LOW
    bpy.ops.object.bake(type=kind, use_selected_to_active=True, cage_extrusion=.015, max_ray_distance=.04, margin=6, use_clear=True, **kw)
    im.filepath_raw = os.path.join(OUT, im.name + '.png'); im.file_format = 'PNG'; im.save()
for ch in ('albedo', 'metal', 'rough'):
    for s in SOCK.values(): s['nt'].links.new(s[ch], s['em'].inputs['Color'])
    bake('EMIT', img(ch, ch == 'albedo'))
bake('NORMAL', img('normal', False)); sc.cycles.samples = 128; bake('AO', img('ao', False))

# ---------------------------------------------------------------- render the game mesh with the baked maps (SE2 channels)
rm = bpy.data.materials.new('game'); rm.use_nodes = True; nt = rm.node_tree; N = nt.nodes.new; L = nt.links.new; bs = nt.nodes['Principled BSDF']
def tex(k):
    t = N('ShaderNodeTexImage'); t.image = IM[k]; t.interpolation = 'Linear'; return t.outputs['Color']
alb = N('ShaderNodeMix'); alb.data_type = 'RGBA'; alb.blend_type = 'MULTIPLY'; alb.inputs['Factor'].default_value = 1
L(tex('albedo'), alb.inputs[6]); L(tex('ao'), alb.inputs[7]); L(alb.outputs[2], bs.inputs['Base Color'])
sep = lambda s: (lambda n: (L(s, n.inputs[0]), n.outputs[0])[1])(N('ShaderNodeSeparateColor'))
L(sep(tex('metal')), bs.inputs['Metallic']); L(sep(tex('rough')), bs.inputs['Roughness'])
nm = N('ShaderNodeNormalMap'); L(tex('normal'), nm.inputs['Color']); L(nm.outputs[0], bs.inputs['Normal'])
me.materials.clear(); me.materials.append(rm)
for o in HIGH: o.hide_render = True
sc.cycles.samples = 128; sc.render.resolution_x, sc.render.resolution_y = 720, 860; sc.view_settings.view_transform = 'AgX'
w = bpy.data.worlds.new('w'); sc.world = w; w.use_nodes = True; w.node_tree.nodes['Background'].inputs[0].default_value = (.035, .037, .045, 1)
def light(loc, e, size):
    l = bpy.data.lights.new('l', 'AREA'); l.energy = e; l.size = size; o = bpy.data.objects.new('l', l); sc.collection.objects.link(o)
    o.location = loc; d = Vector((0, -.04, 0)) - Vector(loc); o.rotation_euler = d.to_track_quat('-Z', 'Y').to_euler()
light((-1.6, -2.2, 1.9), 110, 1.4); light((1.9, -1.6, -.4), 30, 2.0); light((.4, 1.5, 2.0), 60, 1.0)
cam = bpy.data.objects.new('cam', bpy.data.cameras.new('cam')); sc.collection.objects.link(cam); sc.camera = cam; cam.data.lens = 85
az, el, dist = math.radians(18), math.radians(12), 3.6
cam.location = (dist * math.sin(az) * math.cos(el), -dist * math.cos(az) * math.cos(el), dist * math.sin(el))
cam.rotation_euler = (Vector((0, -.04, 0)) - cam.location).to_track_quat('-Z', 'Y').to_euler()
sc.render.filepath = os.path.join(OUT, 'render.png'); bpy.ops.render.render(write_still=True)
print('PANEL done', OUT)
