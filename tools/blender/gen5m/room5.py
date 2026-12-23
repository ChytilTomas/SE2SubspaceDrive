# Capital-ship engineering hall for the 5 m concepts: the 2.5 m generator's room kit (tools/blender/hybrid/room.py) with a 7.5 m high hall on the same 2.5 m grid.
# Door (2.1 m), gallery and hand rails are the scale references. exec'd by render.py; own geometry, no game assets.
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
def lamp5(c, L, w, power, aim):
    lampbar(c, (w, L, .03) if w < L else (w, L, .03)); area(tuple(v / SP for v in (c[0], c[1], c[2] - .03)), w / SP, L / SP, power / SP / SP, (1, .965, .92), tuple(v / SP for v in aim))
F0 = -2.503; deckplates(-7.5, 8.75, -12.5, 7.5, F0)
for z0 in (F0, F0 + 3.75):
    s = 0 if z0 == F0 else 20; panel_wall((8.75, 7.3, 0), (-1, 0, 0), 7, 2.3215, 3.75, z0, 3 + s, (0, 5) if not s else (2,)); panel_wall((-7.3, 7.5, 0), (0, -1, 0), 8, 2.5, 3.75, z0, 5 + s, (1, 4) if not s else ())
    panel_wall((8.55, -12.5, 0), (0, 1, 0), 8, 2.5, 3.75, z0, 6 + s, (5,) if not s else (3,)); panel_wall((-7.5, -12.4, 0), (1, 0, 0), 7, 2.3215, 3.75, z0, 9 + s)
rbox((.6, -2.5, 5.12), (16.6, 20.4, .14), 'frame', 0)
for x in (-5.4, -1.4, 2.6, 6.6): rbox((x, -2.5, 4.86), (.34, 20, .42), 'wall2', .03)
for y in (5.6, 1.4, -2.8, -7.0): rbox((.6, y, 4.90), (16.2, .28, .34), 'frame', .02)
for x, y, L in ((-3.4, -2.2, 6.0), (.6, -2.2, 6.0), (4.6, -2.2, 6.0), (-3.4, 4.2, 2.4), (4.6, 4.2, 2.4), (.6, -9.4, 4.0)): rbox((x, y, 5.0), (.62, L + .2, .16), 'wall2', .03); lamp5((x, y, 4.90), L, .42, 160 * L, (x, y + .001, -20))
# gallery along the back and left walls: grating on brackets, two-bar hand rail
zg = .55
rbox((.6, 6.35, zg - .06), (16.0, 1.5, .10), 'frame', .01); rbox((-6.35, -1.6, zg - .06), (1.5, 14.4, .10), 'frame', .01)
for i in range(118): rbox((-6.4 + i * .125, 6.35, zg), (.03, 1.46, .03), 'grate', 0)
for i in range(110): rbox((-6.35, -8.7 + i * .125, zg), (1.46, .03, .03), 'grate', 0)
for i in range(12): rbox((-5.55 + i * 1.25, 5.62, zg + .53), (.045, .045, 1.06), 'pipe', .004)
for i in range(12): rbox((-5.62, -8.7 + i * 1.25, zg + .53), (.045, .045, 1.06), 'pipe', .004)
for z in (1.08, .58): rcyl((-5.62, 5.62, zg + z), (8.4, 5.62, zg + z), .026, 'warm' if z > 1 else 'pipe', 12); rcyl((-5.62, -8.75, zg + z), (-5.62, 5.62, zg + z), .026, 'warm' if z > 1 else 'pipe', 12)
for x in (-3.4, -.9, 1.6, 4.1, 6.6): rbox((x, 6.4, zg - .24), (.12, 1.4, .30), 'wall2', .02)
for y in (-7.0, -4.5, -2.0, .5, 3.0): rbox((-6.4, y, zg - .24), (1.4, .12, .30), 'wall2', .02)
# door under the gallery, power trunks and coolant mains to the machine, switchgear, crates
rbox((4.75, 7.02, F0 + 1.10), (1.30, .16, 2.24), 'frame', .02); rbox((4.75, 6.92, F0 + 1.06), (1.02, .06, 2.10), 'wall', .02); rbox((4.75, 6.885, F0 + 1.06), (.05, .03, 2.0), 'frame', 0); rbox((5.12, 6.87, F0 + 1.05), (.05, .05, .26), 'warm', .008)
for z, r_, m in ((4.05, .20, 'pipe'), (3.52, .12, 'pipe'), (3.20, .08, 'warm'), (2.98, .08, 'warm')):
    rcyl((-7.0, 6.55, z), (8.4, 6.55, z), r_, m, 28)
    for x in (-5.4, -2.2, 1.0, 4.2, 7.4): rcyl((x - .05, 6.55, z), (x + .05, 6.55, z), r_ * 1.3, 'frame', 28)
for x in (-5.4, -2.2, 1.0, 4.2, 7.4): rbox((x, 6.80, 3.55), (.12, .36, 1.5), 'frame', .015)
rbox((0, 4.6, F0 + .13), (.80, 4.2, .26), 'frame', .02); rbox((3.6, 6.2, F0 + .13), (7.6, .50, .26), 'frame', .02)
for x in (6.0, 7.35): rbox((x, 5.9, F0 + 1.05), (1.25, 1.0, 2.1), 'wall', .03); rbox((x, 5.385, F0 + 1.10), (1.08, .04, 1.75), 'wall2', .015); [rbox((x, 5.36, F0 + 1.55 + k * .08), (.80, .02, .03), 'grate', .004) for k in range(5)]; rbox((x + .42, 5.35, F0 + .95), (.03, .05, .26), 'pipe', .008)
rbox((-5.6, 3.9, F0 + .50), (1.15, 1.15, 1.0), 'wall2', .04); rbox((-5.6, 3.9, F0 + .50), (1.18, .10, 1.03), 'frame', .02); rbox((-5.5, 2.5, F0 + .35), (.9, .9, .7), 'wall', .04)
for x in (-4.4, .6, 5.6): lampbar((x, 6.98, 4.42), (2.4, .06, .07)); area((x / SP, 6.85 / SP, 4.38 / SP), 2.4 / SP, .12 / SP, 90 / SP / SP, (1, .965, .92), (x / SP, 5.2 / SP, -1))
for k, B in RB_.items():
    me = bpy.data.meshes.new(k); B.to_mesh(me); B.free(); me.materials.append(RM[k]); o = link('room_' + k, me)
    for p in me.polygons: p.use_smooth = True
    me.set_sharp_from_angle(angle=math.radians(35))
