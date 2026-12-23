# Installation scenes of the 1.5 m generator on SE2's grid: 2.5 m and .5 m neighbour blocks and a small ship's compartment. Own geometry, no game assets. exec'd by render.py.
_q = open(os.path.join(HERE, '..', 'hybrid', 'room.py'), encoding='utf-8').read(); exec(_q[_q.index('import bmesh'):_q.index("if SCENE == 'room':")])
def small(c, mat='wall'):      # .5 m armour cube
    c = Vector(c); rbox(c, (.488, .488, .488), 'frame', .008)
    for ax in range(3):
        for sg in (-1, 1): p, s = [0, 0, 0], [.462] * 3; p[ax] = sg * .241; s[ax] = .018; rbox(c + Vector(p), s, mat, .012)
def prism(P, y0, y1, mat):     # convex outline in x, z along y
    n = len(P); me = bpy.data.meshes.new('t'); me.from_pydata([(x, y, z) for y in (y0, y1) for x, z in P], [], [tuple(range(n)), tuple(reversed(range(n, 2 * n)))] + [(a, a + n, (a + 1) % n + n, (a + 1) % n) for a in range(n)])
    bm = bmesh.new(); bm.from_mesh(me); bmesh.ops.recalc_face_normals(bm, faces=bm.faces); bmesh.ops.bevel(bm, geom=bm.edges[:], offset=.006, segments=1, affect='EDGES'); bm.to_mesh(me); bm.free(); RB_.setdefault(mat, bmesh.new()).from_mesh(me); bpy.data.meshes.remove(me)
def lamp1(c, s, power, aim): lampbar(c, s); d = Vector(aim) - Vector(c); area(tuple(Vector(c) + d.normalized() * .05), max(s), sorted(s)[1], power, (1, .965, .92), aim)
SCENE_VIEWS = {}; key = lambda k=1: (area((-2.8, -4.2, 1.3), .9, 2.2, 230 * k, (1, .97, .93)), area((3.2, -3.8, .3), .5, 1.8, 80 * k, (.88, .94, 1)))
def wall_of_cubes(x0, x1, y, z0, z1, mat='wall2'):
    for i in range(round((x1 - x0) / .5)):
        for j in range(round((z1 - z0) / .5)): small((x0 + .25 + i * .5, y, z0 + .25 + j * .5), mat)
if SCENE == 'vertical':        # between a floor and a ceiling of 2.5 m armour blocks
    me15()
    for x in (-5, -2.5, 0, 2.5, 5):
        for z in (-2, 2): armour((x, 0, z), 'wall' if x % 5 == 0 else 'wall2'); armour((x, 2.5, z), 'wall')
    wall_of_cubes(-4.5, 4.5, 1.75, -.75, .75)
    for x in (-1.45, 1.35): rcyl((x, 1.30, -.75), (x, 1.30, .75), .07, 'pipe'); rcyl((x + .2, 1.32, -.75), (x + .2, 1.32, .75), .035, 'warm'); rbox((x + .1, 1.36, .35), (.42, .22, .05), 'frame', .008); rbox((x + .1, 1.36, -.35), (.42, .22, .05), 'frame', .008)
    for x in (-1.3, 1.3): lamp1((x, .75, .735), (1.0, .08, .02), 26, (x * .8, .3, -1))
    key(.85); SCENE_VIEWS = {'vertical': S(-19, 3, 4.5, (.05, 0, 0), 46)}
elif SCENE in ('horizontal', 'stacked'):      # main axis level between two armour blocks; stacked = three units end to end in the same run
    n = 3 if SCENE == 'stacked' else 1; w_ = .75 * n
    for i in range(n): me15(MT((i - (n - 1) / 2) * 1.5, 0, 0) @ RY(90), i == 0, (0, -33, 14)[i])
    for sg in (-1, 1): armour((sg * (w_ + 1.25), .5, 0), 'wall'); armour((sg * (w_ + 3.75), .5, 0), 'wall2')
    wall_of_cubes(-w_, w_, 1.5, -1.25, 1.25); deckplates(-6.25, 6.25, -5, 1.25, -1.2515); rbox((0, -1.2, 1.30), (14, 8, .1), 'frame', 0)
    for z, r, m in ((-.95, .06, 'pipe'), (-.80, .03, 'warm')): rcyl((-w_, 1.08, z), (w_, 1.08, z), r, m); [rbox((-w_ + .2 + q * (2 * w_ - .4) / n, 1.16, z), (.05, .20, r * 2.6), 'frame', .006) for q in range(n + 1)]
    for x in ((0,) if n == 1 else (-1.5, 0, 1.5)): lamp1((x, .55, 1.235), (1.0, .10, .02), 40, (x, .2, -2))
    for x in (-3, 3): lamp1((x, -1.6, 1.235), (1.4, .16, .02), 60, (x * .8, -.8, -2))
    key(.8 if n == 1 else 1.3); SCENE_VIEWS = {SCENE: S(-15, 6, 4.4, (.04, 0, 0), 46) if n == 1 else S(-17, 6, 6.0, (.05, 0, 0), 39)}
elif SCENE == 'inverted':      # hung upside down from a 2.5 m ceiling block
    me15(RX(180)); deckplates(-5, 5, -5, 2.5, -1.7515); panel_wall((6.25, 2.6, 0), (-1, 0, 0), 5, 2.5, 3.75, -1.75, 3, (1, 3))
    for x in (-2.5, 0, 2.5):
        for y in (0, -2.5): (armour((x, y, 2.0), 'wall' if x == 0 else 'wall2') if y == 0 or x else None)
    rbox((1.95, 1.75, -1.0), (1.2, .8, 1.5), 'wall', .03); rbox((1.95, 1.34, -.95), (1.06, .03, 1.25), 'wall2', .012); [rbox((1.95, 1.32, -.55 + k * .07), (.75, .02, .03), 'grate', .004) for k in range(4)]; rbox((-1.9, 1.5, -1.35), (.9, .9, .8), 'wall2', .035); rbox((-1.9, 1.5, -1.35), (.93, .09, .83), 'frame', .015)
    for x in (-1.6, 1.6): lamp1((x, -.1, .735), (.10, 1.6, .02), 48, (x * .7, 0, -2))
    for x in (-2.5, 0, 2.5): lampbar((x, 2.36, .62), (1.4, .05, .05)); area((x, 2.28, .60), 1.4, .08, 24, (1, .965, .92), (x, 1.6, -2))
    key(.95); SCENE_VIEWS = {'inverted': S(-19, 1, 4.6, (.05, 0, -.08), 44)}
else:                          # 'bay': inside a scout, hull 2.5 m high: .5 m blocks above and below the module, sloped hull sides, open door to the cockpit
    me15(); L_, R_ = -1.0, 1.55
    for i in (-.25, .25):
        for j in (-.25, .25): small((i, j, -1), 'wall'); small((i, j, 1), 'wall')
    deckplates(-1.25, 2.5, -3.75, 1.25, -1.2515); rbox((.3, -1.0, 1.30), (4, 8, .08), 'frame', 0)
    for sg, x0 in ((-1, L_), (1, R_)):
        x = lambda d: x0 - sg * d
        prism([(x(0), -1.25), (x(-.1), -1.25), (x(-.1), .35), (x(.40), 1.27), (x(.50), 1.27), (x(0), .35)], -3.9, 1.1, 'frame')
        for i in range(6): y = -3.6 + i * .92; prism([(x(0), -1.25), (x(.11), -1.25), (x(.11), .38), (x(.56), 1.27), (x(.46), 1.27), (x(0), .38)], y - .05, y + .05, 'wall2')
        for i in range(5):
            y0, y1 = -3.6 + i * .92 + .07, -3.6 + (i + 1) * .92 - .07
            for z0, z1 in ((-1.18, -.44), (-.42, .32)): prism([(x(0), z0), (x(.04), z0), (x(.04), z1), (x(0), z1)], y0, y1, 'wall')
            prism([(x(.02), .36), (x(.055), .345), (x(.485), 1.20), (x(.45), 1.22)], y0, y1, 'wall')
    B0 = 1.10                  # forward bulkhead with an open pressure door on the right
    rbox((-.24, B0 + .05, 0), (1.60, .10, 2.5), 'wall2', .01); rbox((1.50, B0 + .05, 0), (.20, .10, 2.5), 'wall2', .01); rbox((.98, B0 + .05, 1.03), (.90, .10, .50), 'wall2', .01)
    for x in (.585, 1.375): rbox((x, B0 - .01, -.20), (.07, .16, 2.06), 'wall', .02)
    rbox((.98, B0 - .01, .80), (.86, .16, .08), 'wall', .02); rbox((.98, B0 - .01, -1.225), (.86, .16, .05), 'grate', .01); lampbar((.98, B0 - .10, .80), (.40, .012, .025), (.35, .80, 1))
    deckplates(-.25, 2.25, 1.25, 3.75, -1.2515); rbox((.98, 1.95, -.92), (.50, .50, .16), 'frame', .03); rbox((.98, 1.95, -.78), (.52, .52, .14), 'wall2', .05); rbox((.98, 1.74, -.32), (.50, .14, .86), 'wall2', .05); rbox((.98, 1.70, .20), (.30, .12, .20), 'wall2', .04); [rbox((.98 + q * .31, 1.93, -.58), (.07, .40, .06), 'frame', .02) for q in (-1, 1)]; rcyl((.98, 1.95, -1.25), (.98, 1.95, -.95), .07, 'pipe')
    rbox((.98, 2.75, -.72), (1.9, .42, .95), 'wall2', .05); rbox((.98, 2.56, -.20), (1.7, .10, .16), 'frame', .02)
    for q, col in ((-.42, (.30, .75, 1)), (0, (.35, .80, 1)), (.42, (1, .62, .25))): lampbar((.98 + q, 2.50, -.20), (.30, .012, .09), col)
    for q in (-.55, .98 - .55 + .12, 1.1): rcyl((.98 + q * .8, 3.0, -.25), (.98 + q * .5, 2.2, 1.25), .035, 'frame', 12)
    area((.98, 2.2, 1.15), .5, .5, 16, (.75, .88, 1), (.98, 2.0, -1)); area((.98, 2.40, -.10), 1.2, .1, 4, (.35, .75, 1), (.98, 1.7, -.3))
    for y, z, r, m in ((0, .22, .060, 'pipe'), (0, .08, .028, 'warm'), (0, .01, .028, 'warm')): rcyl((L_ + .17, -3.7, z), (L_ + .17, 1.05, z), r, m, 24); [rbox((L_ + .11, -2.95 + k * .92, z), (.18, .05, r * 2.6), 'frame', .006) for k in range(5)]
    rcyl((L_ + .17, .22, -.98), (-.51, .22, -.98), .045, 'pipe'); rcyl((L_ + .17, .22, -.98), (L_ + .17, .22, .22), .045, 'pipe'); rcyl((L_ + .17, -.22, -1.05), (-.51, -.22, -1.05), .026, 'warm'); rcyl((L_ + .17, -.22, -1.05), (L_ + .17, -.22, .08), .026, 'warm')
    rbox((R_ - .17, -.55, -.62), (.26, .80, .70), 'wall2', .025); rbox((R_ - .31, -.55, -.58), (.02, .68, .52), 'wall', .012); [rbox((R_ - .325, -.55, -.42 + k * .05), (.02, .46, .022), 'grate', .003) for k in range(4)]; rcyl((R_ - .20, -2.4, .18), (R_ - .20, .3, .18), .018, 'warm', 14); [rcyl((R_ - .20, y, .18), (R_ - .05, y, .18), .013, 'pipe', 10) for y in (-2.3, -1.0, .2)]
    for i in range(16): rbox((.98, -3.0 + i * .25, -1.245), (.50, .03, .012), 'grate', 0)
    for y in (-2.3, -.2): rbox((.86, y, 1.235), (.24, 1.3, .06), 'wall2', .012); lamp1((.86, y, 1.20), (.14, 1.1, .02), 40, (.75, y, -2))
    lampbar((-.62, -1.6, 1.05), (.04, 1.4, .04)); area((-.58, -1.6, 1.02), .06, 1.4, 20, (1, .965, .92), (0, -1.0, -1)); area((.35, -3.2, .5), 1.0, .8, 42, (1, .97, .94), (0, 0, 0))
    SCENE_VIEWS = {'bay': S(-2, 2, 2.95, (.27, 0, .0), 20), 'bay2': S(16, 1, 2.45, (.12, 0, .0), 22)}
for k, B in RB_.items():
    me = bpy.data.meshes.new(k); B.to_mesh(me); B.free(); me.materials.append(RM[k]); o = link('room_' + k, me)
    for p in me.polygons: p.use_smooth = True
    me.set_sharp_from_angle(angle=math.radians(35))
