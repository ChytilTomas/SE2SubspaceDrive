# Engineering room (scene 'room') and block neighbours (scene 'bay') for the previews: own geometry on SE2's 2.5 m grid, no game assets.
# exec'd by render.py; uses link(), area(), STUDIO, EM. The room's own lamps belong to the studio pass, so its brightness is one factor.
import bmesh, random
def rmat(n, col, metal, rough, bump=0):
    m = bpy.data.materials.new('R_' + n); m.use_nodes = True; nt = m.node_tree; b = nt.nodes['Principled BSDF']; b.inputs['Metallic'].default_value = metal
    tc, no, mr, hv = (nt.nodes.new('ShaderNode' + k) for k in ('TexCoord', 'TexNoise', 'MapRange', 'HueSaturation')); no.inputs['Scale'].default_value = 1.3; no.inputs['Detail'].default_value = 5
    nt.links.new(tc.outputs['Object'], no.inputs['Vector']); nt.links.new(no.outputs[0], mr.inputs[0])
    for i, v in enumerate((.3, .7, rough - .08, rough + .08)): mr.inputs[i + 1].default_value = v
    nt.links.new(mr.outputs[0], b.inputs['Roughness']); hv.inputs['Color'].default_value = (*col, 1); m2 = nt.nodes.new('ShaderNodeMapRange'); nt.links.new(no.outputs[0], m2.inputs[0])
    for i, v in enumerate((.3, .7, .90, 1.08)): m2.inputs[i + 1].default_value = v
    nt.links.new(m2.outputs[0], hv.inputs['Value']); nt.links.new(hv.outputs[0], b.inputs['Base Color']); return m
RM = dict(wall=rmat('wall', (.27, .277, .29), 0, .50), wall2=rmat('wall2', (.075, .080, .088), 0, .52), frame=rmat('frame', (.055, .058, .064), .8, .45), deck=rmat('deck', (.050, .052, .057), .6, .48),
          grate=rmat('grate', (.09, .092, .097), .9, .42), pipe=rmat('pipe', (.24, .24, .25), .9, .40), warm=rmat('warm', (.26, .115, .030), 0, .50))
RB_ = {}
def rbox(c, s, mat, bev=.012):
    bm = bmesh.new(); bmesh.ops.create_cube(bm, size=1)
    for v in bm.verts: v.co = Vector((v.co.x * s[0] + c[0], v.co.y * s[1] + c[1], v.co.z * s[2] + c[2]))
    if bev: bmesh.ops.bevel(bm, geom=bm.edges[:], offset=bev, segments=2, affect='EDGES', profile=.6)
    B = RB_.setdefault(mat, bmesh.new()); me = bpy.data.meshes.new('t'); bm.to_mesh(me); B.from_mesh(me); bpy.data.meshes.remove(me); bm.free()
def rcyl(a, b, r, mat, n=20):
    a, b = Vector(a), Vector(b); bm = bmesh.new(); bmesh.ops.create_cone(bm, cap_ends=True, segments=n, radius1=r, radius2=r, depth=(b - a).length)
    M = Matrix.Translation((a + b) / 2) @ (b - a).to_track_quat('Z', 'Y').to_matrix().to_4x4(); bm.transform(M); B = RB_.setdefault(mat, bmesh.new()); me = bpy.data.meshes.new('t'); bm.to_mesh(me); B.from_mesh(me); bpy.data.meshes.remove(me); bm.free()
RL = []
def lampbar(c, s, col=(1, .965, .92)):
    """Light fitting: visible diffuser with a matching area light just in front of it."""
    m = bpy.data.materials.new('R_lampbar'); m.use_nodes = True; b = m.node_tree.nodes['Principled BSDF']; b.inputs['Emission Color'].default_value = (*col, 1); b.inputs['Emission Strength'].default_value = 0; RL.append(b)
    me = bpy.data.meshes.new('l'); bm = bmesh.new(); bmesh.ops.create_cube(bm, size=1); [setattr(v, 'co', Vector((v.co.x * s[0] + c[0], v.co.y * s[1] + c[1], v.co.z * s[2] + c[2]))) for v in bm.verts]; bm.to_mesh(me); bm.free(); me.materials.append(m); link('l', me)
def panel_wall(o, U, n, w, h, z0, seed, vents=()):
    """Wall of n bays along U from o; each bay: frame posts, two stacked armour panels, kick plate."""
    rnd = random.Random(seed); U = Vector(U); N = Vector((-U.y, U.x, 0)); o = Vector(o)
    def b(u, z, d, su, sz, sd, mat, bev=.012):
        c = o + U * u + N * d; rbox((c.x, c.y, z), (abs(U.x) * su + abs(N.x) * sd, abs(U.y) * su + abs(N.y) * sd, sz), mat, bev)
    b(n * w / 2, z0 + h / 2, -.02, n * w, h, .08, 'frame', 0)
    for i in range(n + 1): b(i * w, z0 + h / 2, .06, .16, h, .26, 'frame', .02)
    for i in range(n):
        u = (i + .5) * w; b(u, z0 + .14, .06, w - .20, .24, .20, 'wall2'); b(u, z0 + h - .16, .08, w - .20, .28, .20, 'wall2')
        k = (i in vents); hs = [(.30, .98), (1.02, h - .34)]
        for j, (a, c) in enumerate(hs):
            if k and j == 0:
                for q in range(9): b(u, z0 + a + .04 + q * (c - a - .08) / 8, .10, w - .30, .028, .10, 'grate', .004)
            else:
                b(u - (w - .24) / 4 - .004, z0 + (a + c) / 2, .10, (w - .24) / 2 - .012, c - a - .02, .07, 'wall', .016); b(u + (w - .24) / 4 + .004, z0 + (a + c) / 2, .10, (w - .24) / 2 - .012, c - a - .02, .07, 'wall', .016)
def deckplates(x0, x1, y0, y1, z):
    x = x0
    while x < x1 - .01:
        y = y0
        while y < y1 - .01:
            rbox((x + .625, y + .625, z - .03), (1.238, 1.238, .06), 'deck', .008); y += 1.25
        x += 1.25
def armour(c, mat='wall'):       # neutral 2.5 m neighbour block: core cube with bevelled face plates
    c = Vector(c); rbox(c, (2.46, 2.46, 2.46), 'frame', .02)
    for ax in range(3):
        for sg in (-1, 1):
            for a in (-1, 1):
                for b in (-1, 1):
                    p, s = [0, 0, 0], [0, 0, 0]; p[ax] = sg * 1.215; s[ax] = .07; q = [i for i in range(3) if i != ax]; p[q[0]] = a * .6175; p[q[1]] = b * .6175; s[q[0]] = s[q[1]] = 1.205; rbox(c + Vector(p), s, mat, .03)
if SCENE == 'room':
    deckplates(-3.75, 5.0, -7.5, 3.75, -1.2515)
    for y in (-2.1,): rbox((.625, y, -1.249), (8.6, .5, .004), 'grate', 0)
    for i in range(86): rbox((-3.62 + i * .1, -2.1, -1.244), (.022, .5, .012), 'grate', 0)
    panel_wall((5.0, 3.55, 0), (-1, 0, 0), 4, 2.1875, 3.75, -1.25, 3, (0, 3)); panel_wall((-3.55, 3.75, 0), (0, -1, 0), 5, 2.25, 3.75, -1.25, 5, (1,)); panel_wall((4.8, -7.5, 0), (0, 1, 0), 5, 2.25, 3.75, -1.25, 6, (3,))
    panel_wall((-3.75, -7.4, 0), (1, 0, 0), 4, 2.1875, 3.75, -1.25, 9)
    rbox((.6, -1.9, 2.60), (8.8, 11.4, .10), 'frame', 0)
    for x in (-2.6, .6, 3.8): rbox((x, -1.9, 2.44), (.22, 11.2, .26), 'wall2', .02)
    for y in (2.9, -.4, -3.9): rbox((.6, y, 2.44), (8.6, .20, .22), 'frame', .02)
    for z, r, m in ((2.02, .10, 'pipe'), (1.74, .06, 'pipe'), (1.56, .045, 'warm')):
        rcyl((-3.4, 3.12, z), (4.7, 3.12, z), r, m, 24)
        for x in (-2.7, -.5, 1.7, 3.9): rcyl((x - .03, 3.12, z), (x + .03, 3.12, z), r * 1.35, 'frame', 24)
    for x in (-2.7, -.5, 1.7, 3.9): rbox((x, 3.22, 1.80), (.07, .26, .74), 'frame', .01)
    # power trunk from the machine to the wall, switchgear cabinet and a stowed crate give the room its scale
    rbox((2.9, 2.75, -.35), (1.25, .9, 1.8), 'wall', .03); rbox((2.9, 2.285, -.30), (1.10, .04, 1.50), 'wall2', .015); rbox((2.9, 2.75, -1.21), (1.32, .97, .08), 'frame', .01)
    for z in (.30, .22, .14, .06): rbox((2.9, 2.262, z), (.80, .02, .030), 'grate', .004)
    rbox((3.36, 2.25, -.38), (.03, .05, .26), 'pipe', .008)
    rbox((.0, 2.35, -1.17), (.36, 2.2, .13), 'frame', .015); rbox((1.25, 2.95, -1.17), (2.3, .28, .13), 'frame', .015)
    rbox((-2.75, 1.7, -.80), (1.15, 1.15, .90), 'wall2', .04); rbox((-2.75, 1.7, -.80), (1.18, .10, .93), 'frame', .02)
    for x, y, L in ((-1.0, -1.3, 3.0), (2.2, -1.3, 3.0), (-1.0, 1.9, 1.6), (2.2, 1.9, 1.6), (.6, -5.4, 3.0)):
        rbox((x, y, 2.50), (.36, L + .12, .10), 'wall2', .02); lampbar((x, y, 2.442), (.24, L, .02)); area((x, y, 2.42), .24, L, 95 * L, (1, .965, .92), (x, y + .001, -9))
    for x in (-2.9, .6, 4.1): lampbar((x, 3.36, 2.26), (1.5, .05, .05)); area((x, 3.28, 2.24), 1.5, .08, 26, (1, .965, .92), (x, 2.4, 0))      # wall washers behind the pipes
elif SCENE == 'bay':
    deckplates(-6.25, 6.25, -6.25, 3.75, -1.2515)
    for c in ((-2.5, 0, 0), (2.5, 0, 0), (-2.5, 0, 2.5), (0, 0, 2.5), (2.5, 0, 2.5), (-5, 0, 0), (5, 0, 0), (-5, 0, 2.5), (5, 0, 2.5)): armour(c, 'wall' if (c[0] + c[2]) % 5 else 'wall2')
    panel_wall((6.25, 3.55, 0), (-1, 0, 0), 5, 2.5, 5.0, -1.25, 3, (1, 3))
    area((-3.2, -5.2, 4.2), 1.2, 4.0, 420, (1, .97, .93)); area((4.4, -4.6, 2.8), .8, 3.6, 200, (.88, .94, 1)); area((0, 2.6, 3.2), 3.4, .4, 150, (1, .97, .93), (0, 1.2, -1.2)); area((0, -3.2, 5.0), 5.0, .6, 200)
for k, B in RB_.items():
    me = bpy.data.meshes.new(k); B.to_mesh(me); B.free(); me.materials.append(RM[k]); o = link('room_' + k, me)
    for p in me.polygons: p.use_smooth = True
    me.set_sharp_from_angle(angle=math.radians(35))
