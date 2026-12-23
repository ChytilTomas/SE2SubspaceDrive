# Final 2.5 m generator (approved direction 2026-12-22): Stator structure round the Singularity core. Visual redesign only: cell, mounts, ring envelopes,
# pivots and the terminal side are those of the released block. Built with the production kit, so it can go straight into the bake.
#   blender -b --factory-startup --python tools/blender/hybrid/gen_hybrid.py     -> bin/generator-hybrid/hybrid.blend, hybrid.json
# Authoring space as gen_standard.py: z up, front = -y, cell +-1.25 m, ring pivot (0, 0, .04).
import os, sys, math
from mathutils import Vector
PROP = 'hybrid'
VARIANT, H, ZC = 'Standard', 1.25, 0.04
METAL, CORE, STATUS, TERM = 'GenStdMetal', 'SubspaceStdCore', 'SubspaceStatus', 'Terminal'
RING_GLOW = {1: 'SubspaceRing1', 2: 'SubspaceRing2'}
OFF = {'base': 0.0, 'ring1': 10.0, 'ring2': 20.0}
R1 = dict(R=.67, w=.10, d=.10, ta=.02, tw=.018); R2 = dict(R=.48, w=.06, d=.08, ta=.015, tw=.012)
CORE_RB, CORE_KZ, PLASMA_DEEP, PLASMA_HOT = .3, 1, (0, 0, 0), (0, 0, 0)
BAKE = '--bake' in sys.argv       # continue into the production bake: mod/blender/standard-game.json and the Standard textures
ATLASES, ATLAS_RES = 1, 4096      # one 4096 set holds the same texels as the four 2048 ones it replaces, with a quarter of the materials
PLAIN, LIT_TOL, HIGH_FLAT = True, .45, 12                      # large plain plate areas take the family's tiling paint and metals
SMOOTH = 30                      # the corner castings' 33 degree edges stay crisp
# bake classes with the approved look-dev values (render.py SETS): albedo, metalness, roughness, colour mask, edge wear
EXTRA_MATS = {
    'paint': ((.30, .306, .315), 0, .46, 1, True), 'paint2': ((.050, .053, .058), 0, .52, 0, True), 'gun': ((.075, .078, .086), 1, .47, 0, True),
    'steel': ((.46, .465, .47), 1, .36, 0, False), 'copper': ((.46, .165, .066), 1, .40, 0, False), 'busbar': ((.60, .27, .145), 1, .37, 0, False),
    'insul': ((.022, .020, .019), 0, .56, 0, False), 'liner': ((.040, .041, .046), .6, .50, 0, False), 'mark': ((.05, .052, .056), 0, .55, 0, False),
    'marklt': ((.42, .43, .44), 0, .5, 0, False), 'dark': ((.012, .012, .014), 0, .62, 0, False), 'chrome': ((.50, .505, .51), 1, .27, 0, False),
    'brushed': ((.46, .46, .47), 1, .34, 0, False), 'mech': ((.16, .16, .17), 1, .38, 0, True)}
WOUND = {'copper'}
KIT = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), '..'))
exec(open(os.path.join(KIT, 'kit_parts.py'), encoding='utf-8').read())
OUT = os.path.join(os.path.abspath(os.path.join(KIT, '..', '..')), 'bin', 'generator-hybrid'); os.makedirs(OUT, exist_ok=True)
P0 = Vector((0, 0, ZC))
SP = ZC - R1['R'] - R1['w'] / 2 - R1['tw'] - .016       # ring 1's static stacks end here (functional interface, unchanged)
TP = ZC + R1['R'] + R1['w'] / 2 + R1['tw'] + .016

def rp(bm, mat='paint', bl=.008, bh=.012, seg=3, grp='base', tone=None):
    """part() with a free bevel radius (cast and formed parts; part() caps at the machined 8/10 mm)."""
    p = part(bm, mat, grp, bl=.001, bh=.001, tone=tone)
    for ob, w, s in ((LOWS[-1], bl, 1), (p.hi, bh, seg)):
        for m_ in list(ob.modifiers): ob.modifiers.remove(m_)
        add_mod_bevel(ob, w, s, True)
    return p
def arc(r, a0, a1, n, cx=0.0, cz=ZC):
    return [(cx + r * math.cos(math.radians(a0 + (a1 - a0) * i / n)), cz + r * math.sin(math.radians(a0 + (a1 - a0) * i / n))) for i in range(n + 1)]
def loft(sections):
    bm = bmesh.new(); R = [[bm.verts.new(Vector(p)) for p in s] for s in sections]; n = len(R[0])
    bm.faces.new(R[0]); bm.faces.new(R[-1])
    for a, b in zip(R, R[1:]):
        for i in range(n): bm.faces.new([a[i], a[(i + 1) % n], b[(i + 1) % n], b[i]])
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces); return bm
def rsq(wx, wy, r, n=5):
    """Rounded rectangle outline, half sizes wx, wy."""
    o = []
    for cx, cy, a in ((wx - r, wy - r, 0), (-wx + r, wy - r, 90), (-wx + r, -wy + r, 180), (wx - r, -wy + r, 270)):
        o += [(cx + r * math.cos(math.radians(a + 90 * i / n)), cy + r * math.sin(math.radians(a + 90 * i / n))) for i in range(n + 1)]
    return o
def aseg(A, prof, a0, a1, n, mat, grp='base', C=P0, ref=X, **k):
    """Arc segment (degrees) of a closed (axial, radius) profile."""
    return part(bm_lathe(prof, A, C, n, math.radians(a0), math.radians(a1), ref), mat, grp, **k)
def box_prof(t0, t1, r0, r1): return [(t0, r0), (t1, r0), (t1, r1), (t0, r1)]
def text(s, c, N, U, h, mat='mark', align='CENTER'):
    """Stencilled marking: a 0.6 mm letter film on a surface (goes to the bake as albedo only)."""
    N, U = Vector(N).normalized(), Vector(U).normalized(); V = N.cross(U)
    cu = bpy.data.curves.new('t', 'FONT'); cu.body = s; cu.size = h; cu.align_x = align; cu.align_y = 'CENTER'; cu.resolution_u = 3
    ob = bpy.data.objects.new('t', cu); scene.collection.objects.link(ob)
    me = bpy.data.meshes.new_from_object(ob.evaluated_get(bpy.context.evaluated_depsgraph_get())); bpy.data.objects.remove(ob)
    bm = bmesh.new(); bm.from_mesh(me); bpy.data.meshes.remove(me); x0, x1 = (f(v.co.x for v in bm.verts) for f in (min, max))
    low_quad(Vector(c) + U * (x0 + x1) / 2, N, U, x1 - x0 + h * .3, h * 1.15)
    for v in bm.verts: v.co = Vector(c) + N * .0008 + U * v.co.x + V * v.co.y
    hi = new_obj(bm, 'X_' + mat, 'HIGH'); hi.data.materials.append(HMAT[mat]); HIGHS.append(hi)
def mark_box(c, N, U, w, h, mat='mark'):
    N, U = Vector(N).normalized(), Vector(U).normalized(); extra(bm_box(Vector(c) + N * .0004, (w, h, .0008), U, N.cross(U)), mat, 0)
def bolt_circle(C, A, r, n, br=.010, a0=.5, skip=()):
    A = Vector(A); u = perp(A); v = A.cross(u)
    for i in range(n):
        if i in skip: continue
        a = (i + a0) * TAU / n; bolt(Vector(C) + (u * math.cos(a) + v * math.sin(a)) * r, A, br)
def fins(c, U, V, N, w, length, h, n, t, mat='gun'):
    """Radiator: n plate fins of thickness t, spread over w along U, running along V, standing h along N from c."""
    for i in range(n):
        part(bm_box(Vector(c) + Vector(U) * (-w / 2 + (i + .5) * w / n) + Vector(N) * h / 2, (t, length, h), U, V), mat, bl=0, bh=.002)

def spindles(style, floor, roof, r=.15):
    """Static thrust-bearing stacks above and below ring 1 (the bores take its pins)."""
    body, race = ('steel', 'chrome') if style != 'C' else ('ti', 'chrome')
    part(cyl((0, 0, 0), Z, r, floor, SP - .03, 32, .05), body, bl=.004, bh=.006)
    part(cyl((0, 0, 0), Z, .11, SP - .03, SP, 32, .05), race, bl=.003, bh=.004)
    part(cyl((0, 0, 0), Z, r, TP + .03, roof, 32, .05), body, bl=.004, bh=.006)
    part(cyl((0, 0, 0), Z, .11, TP, TP + .03, 32, .05), race, bl=.003, bh=.004)

def shaft(sx, x0, mat='steel'):
    """Side bearing nose: stepped journal from x0 inwards to the race at x .76 facing ring 1's hub (unchanged interface)."""
    A = Vector((-sx, 0, 0)); C = Vector((0, 0, ZC)); f = lambda x: -x      # axial t = -x
    part(cyl(C, A, .20, -x0, -.835, 36), mat, bl=.004, bh=.006)
    part(cyl(C, A, .135, -.835, -.785, 28), 'gun', bl=.003, bh=.004)
    part(cyl(C, A, .09, -.785, -.76, 24), 'chrome', bl=.003, bh=.004)
    for k in (-.86, -.875): extra(cyl(C, A, .2015, k, k + .005, 64), 'dark', 0)


# ================================================================ frame: wound stator on a mounting platform
COILS, HW = (33, 62, 118, 147, 213, 242, 298, 327), 9.5
polar = lambda a: (Vector((math.cos(math.radians(a)), 0, math.sin(math.radians(a)))), Vector((-math.sin(math.radians(a)), 0, math.cos(math.radians(a)))))
def cseg(prof, a0, a1, n, mat, **k): return aseg(Y, prof, -a1, -a0, n, mat, **k)      # front-view angles (bm_lathe about +Y turns the other way)
def cap(c, N, r, h, mat='steel'):       # proud hex cap screw with washer: only on parts a player would unbolt
    extra(cyl(c, N, r * 1.45, -.002, h * .3, 20), 'steel', .001); extra(cyl(c, N, r, h * .3, h, 6), mat, .0015)

def stator():
    part(bm_lathe(box_prof(-.20, .20, .905, 1.085), Y, P0, 64, ref=X), 'gun', bl=.006, bh=.008)
    for k in range(-7, 8): extra(cyl(P0, Y, 1.0865, k * .025 - .003, k * .025 + .003, 128, 1.05), 'dark', 0)          # lamination stack
    for n_, a in enumerate(COILS):
        D, T = polar(a)
        unlow(cseg(box_prof(-.275, .275, .865, 1.135), a - HW, a + HW, 5, 'copper', bl=.010, bh=.018))
        tiled([(P0 + polar(a - HW + 2 * HW * i / 5)[0], Y, polar(a - HW + 2 * HW * i / 5)[0], rsq(.2852, .1452, .020, 2)) for i in range(6)], [(2 * i / 5 - 1) * 6.6 + 6.5 for i in range(6)], .0230)
        for i in range(13):                                                                         # one layer of round enamelled wire, 23 mm pitch
            Dw, Tw = polar(a + (i - 6) * HW / 6.6); q = P0 + Dw
            for c_, l_, U_ in ((q + Dw * .137, .53, Y), (q - Dw * .137, .53, Y), (q + Y * .277, .25, Dw), (q - Y * .277, .25, Dw)): extra(cyl(c_, U_, .0113, -l_ / 2, l_ / 2, 10), 'copper', 0)
        for s in (-1, 1): cseg(box_prof(-.2925, .2925, .8475, 1.1525), a + s * 4.75 - .75, a + s * 4.75 + .75, 1, 'insul', bl=0, bh=.004)      # glass-tape bindings hold the turns
        for s in (-1, 1):                                                                           # moulded bobbin cheeks
            c = a + s * (HW + .5); cseg([(-.29, .84), (.29, .84), (.31, .86), (.31, 1.145), (.29, 1.165), (-.29, 1.165), (-.31, 1.145), (-.31, .86)], c - .95, c + .95, 1, 'insul', bl=.003, bh=.005)
        part(bm_box(P0 + D * .850, (.045, .165, .36), D, T), 'gun', bl=.006, bh=.010); extra(bm_box(P0 + D * .8265, (.004, .125, .31), D, T), 'steel', .002)      # laminated pole shoe, ground face
        for sy in (-1, 1):                                                                          # retaining bars, screwed into both cheeks
            part(bm_box(P0 + D * 1.156 + Y * sy * .215, (.028, .425, .062), D, T), 'gun', bl=.004, bh=.006)
            for s in (-1, 1): cap(P0 + D * 1.170 + Y * sy * .215 + T * s * .185, D, .011, .010)
            emit(bm_box(P0 + polar(a - HW - .5)[0] * 1.0 + Y * sy * .3105, (.046, .009, .003), D, T), STATUS)      # winding live
    for g in (47.5, 132.5, 227.5, 312.5):                                                           # series links between neighbouring coils
        D, T = polar(g)
        for sy in (-1, 1):
            y0, y1 = sorted((sy * .262, sy * .280)); cseg(box_prof(y0, y1, .955, 1.015), g - 5.3, g + 5.3, 3, 'busbar', bl=.002, bh=.004)
            part(bm_box(P0 + D * .985 + Y * sy * .230, (.05, .070, .06), D, T), 'insul', bl=.003, bh=.005); cap(P0 + D * .985 + Y * sy * .280, Y * sy, .012, .012)
    for g in (90, 270, 0, 180):                                                                     # stack bolts through the laminations
        for o in ((-13, 13) if g % 180 else (-16, 16)):
            for sy in (-1, 1): cap(P0 + polar(g + o)[0] * .995 + Y * sy * .20, Y * sy, .015, .014)

def platform():
    part(bm_box((0, 0, -1.158), (1.80, 1.66, .126)), 'gun', bl=.006, bh=.010)                       # bedplate
    for sy in (-1, 1):                                                                              # deck covers over the converter bays
        for x in (-.43, .43):
            gp = part(bm_box((x, sy * .53, -1.086), (.64, .48, .022)), 'paint2', bl=.004, bh=.005); louvre(gp, (x, sy * .53, -1.075), Z, X, .46, .32, 6, .018); bolts4((x, sy * .53, -1.075), Z, X, .64, .48, .032, .009)
    # cradle: carries the yoke on pads in the gaps between the windings, relieved round every coil
    prof = []
    for i in range(49):
        a = 318 - i * 2; r = 1.192 if min(abs(a - 242), abs(a - 298)) < 12.6 else 1.084; D = polar(a)[0]; prof.append((D.x * r, ZC + D.z * r))
    for sy in (-1, 1):
        N = Y * sy; sad = [(-.90, -1.16), (.90, -1.16), (.90, -.80)] + [p for p in prof if p[1] > -1.155] + [(-.90, -.80)]
        p = part(xzp(sad, *ys(sy, .085, .185)), 'gun', bl=.006, bh=.010)
        for sx in (-1, 1):                                                                          # painted cheek plates stand off the casting
            q = [(.60, -1.085), (.885, -1.085), (.885, -.815), (.835, -.775)]; q = q if sx > 0 else mirror_x(q)
            ck = part(xzp(q, *ys(sy, .180, .212)), 'paint', bl=.005, bh=.008)
            for x, z in ((.845, -.84), (.845, -1.05), (.665, -1.05)): bolt((sx * x, sy * .212, z), N, .011)
        lamp((0, sy * .185, -1.074), N, X, .18, .012, STATUS)
    for sy in (-1, 1):                                                                              # finned heat exchanger between the corner castings
        part(bm_box((0, sy * 1.02, -1.212), (1.60, .42, .044)), 'gun', bl=.004, bh=.006)
        hd = part(bm_box((0, sy * .845, -1.065), (1.60, .075, .26)), 'gun', bl=.006, bh=.010)
        fins((0, sy * 1.038, -1.192), X, Y, Z, 1.48, .30, .212, 25, .014, 'gun')
        for x in (-.755, 0, .755): part(bm_box((x, sy * 1.040, -1.083), (.045, .315, .226)), 'gun', bl=.004, bh=.006)
        bar = part(yzp([(sy * y, z) for y, z in ((.80, -.972), (1.212, -.972), (1.212, -1.010), (1.228, -1.026), (1.228, -.955), (1.20, -.925), (.80, -.925))][::sy], -.77, .77), 'paint', bl=.005, bh=.009)       # guard rail over the fins
        well(bar, (0, sy * 1.03, -.925), Z, X, 1.30, .20, .05)
        for i in range(12): extra(bm_box((-.605 + i * .11, sy * 1.03, -.945), (.012, .20, .030)), 'gun', .002)
        for x in (-.71, .71): bolt((x, sy * .95, -.925), Z, .011); bolt((x, sy * 1.12, -.925), Z, .011)
        for z, y in ((-1.06, 1.00), (-1.13, 1.10)): pipe([(-.79, sy * y, z), (0, sy * y, z), (.79, sy * y, z)], .017, (), ())
    for sx in (-1, 1):
        Nx = X * sx
        part(bm_box((sx * 1.02, 0, -1.115), (.30, 1.72, .236)), 'gun', bl=.006, bh=.010)            # side girder
        for y0, y1 in ((-.755, -.13), (.13, .755)):                                                 # bolted armour skirts
            sk = part(xyp([(sx * 1.165, y0), (sx * 1.215, y0), (sx * 1.215, y1), (sx * 1.165, y1)][::sx], -1.205, -1.010), 'paint', bl=.006, bh=.010)
            bolts4((sx * 1.215, (y0 + y1) / 2, -1.1075), Nx, Y, y1 - y0, .195, .032, .009)
        jb = part(bm_box((sx * 1.18, 0, -1.10), (.05, .21, .16)), 'gun', bl=.004, bh=.006); louvre(jb, (sx * 1.205, 0, -1.10), Nx, Y, .15, .10, 4, .02)
        for sy in (-1, 1):                                                                          # corner casting on a steel mounting pad: contact faces at the cell boundary
            part(bm_box((sx * 1.025, sy * 1.025, -1.236), (.40, .40, .028)), 'steel', bl=.004, bh=.006)
            pr = [(.79, -1.224), (1.25, -1.224), (1.25, -1.075), (1.135, -.90), (.79, -.90)]
            sh = part(carved(yzp([(sy * y, z) for y, z in pr][::sy], *sorted((sx * .785, sx * 1.25))), bm_box((sx * 1.29, sy * 1.0, -.86), (.12, .7, .16), (X * .8 + Z * -.6 * sx).normalized(), Y)), 'paint', bl=.008, bh=.014)
            socket(sh, (sx * .875, sy * 1.045, -.90), Z, .036, .04)
            louvre(sh, (sx * 1.25, sy * 1.015, -1.12), Nx, Y, .20, .10, 3, .022)
            Ns = Vector((0, sy * .175, .115)).normalized(); mid = Vector((sx * 1.0, sy * 1.1925, -.9875)); groove_rect(sh, mid, Ns, X, .30, .10, .006, .004)
            bolts4((sx * 1.025, sy * 1.025, -1.25), -Z, X, .40, .40, .05, .011)

def bearings():
    for sx in (-1, 1):
        Nx = X * sx; C = P0
        # leg: gunmetal box beam in clevises, armour covers on both faces with an open seam
        for sy in (-1, 1):
            a, b = Vector((sx * 1.015, sy * .905, -.835)), Vector((sx * 1.015, sy * .235, -.135)); d = (b - a).normalized(); L = (b - a).length; P = d.cross(Nx)
            part(bm_box((a + b) / 2, (L + .06, .125, .105), d, P), 'gun', bl=.006, bh=.010)
            for s in (-1, 1):
                cv = part(bm_box((a + b) / 2 + Nx * s * .064, (L - .30, .165, .034), d, P), 'paint', bl=.007, bh=.012)
                for t_ in (-1, 1): bolt((a + b) / 2 + Nx * s * .081 + d * t_ * (L / 2 - .195), Nx * s, .011)
                groove_rect(cv, (a + b) / 2 + Nx * s * .081, Nx * s, d, L - .56, .07, .006, .004)
            for q, base_n in ((a, 0), (b, 1)):
                for s in (-1, 1):                                                                    # clevis cheeks grow out of the casting / the housing
                    k = [(.085 * math.cos(math.radians(t)), .085 * math.sin(math.radians(t))) for t in range(-90, 91, 45)]
                    E = Vector((0, 0, -1)) if not base_n else Vector((0, -sy * .62, .78)).normalized(); V = E.cross(Nx); ln = .085 if not base_n else .14
                    part(bm_prism([(ln, -.115), (ln, .115)] + [(-u, v) for u, v in k[::-1]], E, V, *sorted((s * .066, s * .098)), o=q), 'gun', bl=0, bh=.008)
                part(cyl(q, Nx, .046, -.112, .112, 16), 'steel', bl=.004, bh=.006)
                for s in (-1, 1): extra(cyl(q, Nx, .020, *sorted((s * .111, s * .116)), 6), 'dark', 0)
        # split pillow block: cast body, ground bearing sleeve, tie studs
        bl_ = [(-.30, -.19 + ZC), (-.21, -.29 + ZC), (.21, -.29 + ZC), (.30, -.19 + ZC), (.30, .19 + ZC), (.21, .29 + ZC), (-.21, .29 + ZC), (-.30, .19 + ZC)]
        blk = part(yzp(bl_, *sorted((sx * .885, sx * 1.145))), 'gun', bl=.008, bh=.014); blk.cut(bm_box((sx * 1.0, 0, ZC), (.5, .8, .008)))
        for sy in (-1, 1):                                                                          # painted armour jackets, upper and lower half
            for sz in (-1, 1):
                j = [(.245, .012), (.318, .012), (.318, .198), (.222, .306), (.05, .306), (.05, .275), (.200, .275), (.245, .225)]
                pts = [(sy * u, ZC + sz * v) for u, v in j]; pts = pts if sy * sz > 0 else pts[::-1]
                if sz < 0: pts = [(sy * u, ZC - v) for u, v in ((.245, .012), (.318, .012), (.318, .120), (.245, .120))][::-sy]
                part(yzp(pts, *sorted((sx * .925, sx * 1.105))), 'paint', bl=.005, bh=.009)
        for y_ in (-.245, .245):
            for z_ in (-.165, .165): cap((sx * 1.145, y_, ZC + z_), Nx, .015, .016)
        part(cyl(C, Nx, .235, 1.14, 1.158, 36), 'steel', bl=.003, bh=.005)
        if sx < 0:                                                                                  # bearing end cap
            part(cyl(C, Nx, .205, 1.156, 1.205, 40), 'paint', bl=.008, bh=.014); part(cyl(C, Nx, .070, 1.203, 1.222, 6), 'steel', bl=.004, bh=.006); bolt_circle(C + Nx * 1.205, Nx, .150, 6, .010)
        else:                                                                                       # service hatch = the block's terminal access (highlight section): latch and data socket, no screen
            hx = [(u, v) for u, v in rrect(.40, .40, .06)]
            h = part(bm_prism(hx, Y, Z, 1.156, 1.212, C), 'paint', bl=.006, bh=.010); f = C + X * 1.212
            groove_rect(h, f, X, Y, .33, .33, .006, .005); well(h, f + Z * .055, X, Y, .20, .075, .030)
            extra(cyl(f + Z * .055 - X * .012, Y, .010, -.095, .095, 16), 'steel', .001)            # recessed pull bar
            for v in (-1, 1): bolt(f + Y * v * .165 + Z * -.165, X, .009); bolt(f + Y * v * .165 + Z * .165, X, .009)
            h.cut(cyl(f + Vector((0, -.055, -.075)), X, .032, -.022, .02, 28)); extra(cyl(f + Vector((-.022, -.055, -.075)), X, .022, 0, .014, 24, .013), 'steel', .001)
            h.cut(cyl(f + Vector((0, .045, -.075)), X, .020, -.014, .02, 24)); extra(cyl(f + Vector((-.014, .045, -.075)), X, .013, 0, .008, 6), 'steel', .001)
            text('SERVICE', f + Vector((0, 0, -.135)), X, Y, .030)
        emit(cyl(C, -Nx, .217, -.887, -.880, 36, .207), STATUS); shaft(sx, .89)
        # stator feed: armoured conduit from the girder, bushing on the housing, two bus bars over the windings to the crown
        pipe([(sx * 1.015, 0, -1.01), (sx * 1.015, 0, -.62), (sx * 1.015, 0, -.24)], .034, (((sx * 1.015, 0, -.998), Z), ((sx * 1.015, 0, -.251), -Z)), ())
        a0, a1 = (17, 78) if sx > 0 else (102, 163)
        for y_ in (-.05, .05): cseg(box_prof(y_ - .018, y_ + .018, 1.176, 1.194), a0, a1, 12, 'busbar', bl=.002, bh=.004)
        D, T = polar(18 if sx > 0 else 162)
        part(bm_box((sx * 1.085, 0, ZC + .325), (.13, .22, .095)), 'insul', bl=.006, bh=.010)        # bushing block: the bars end in it
        for a in ((47.5, 75) if sx > 0 else (132.5, 105)):
            D, T = polar(a); part(bm_box(P0 + D * 1.128, (.10, .05, .165), D, T), 'insul', bl=.004, bh=.006)
            for y_ in (-.05, .05): cap(P0 + D * 1.194 + Y * y_, D, .010, .008)

def crown():
    pr = [(-.30, 1.02), (.30, 1.02), (.30, 1.13), (.225, 1.212), (-.225, 1.212), (-.30, 1.13)]
    tb = part(xzp(pr, -.33, .33), 'paint', bl=.008, bh=.014); part(bm_box((0, 0, .988), (.46, .52, .08)), 'gun', bl=.006, bh=.010)
    for sy in (-1, 1):
        N = Y * sy; lamp((0, sy * .33, 1.115), N, X, .16, .014, STATUS); text('SFG-25', (0, sy * .33, 1.065), N, X * -sy, .030)
        for x in (-.245, .245): bolt((x, sy * .33, 1.06), N, .010); bolt((x * .9, sy * .33, 1.155), N, .010)
        for sx in (-1, 1): part(cyl((sx * .165, sy * .265, 0), Z, .042, 1.208, 1.25, 16), 'steel', bl=.004, bh=.006)         # top mounting pads, flush with the cell
    for sx in (-1, 1):
        D, T = polar(78.5 if sx > 0 else 101.5); part(bm_box(P0 + D * 1.178, (.075, .05, .19), D, T), 'insul', bl=.005, bh=.008)      # bus bar glands
    lid = part(bm_box((0, 0, 1.217), (.24, .40, .016)), 'paint2', bl=.003, bh=.005); louvre(lid, (0, 0, 1.225), Z, X, .17, .26, 7, .014)
    part(cyl((0, 0, 0), Z, .235, .88, .955, 40, .10), 'gun', bl=.006, bh=.010); part(cyl((0, 0, 0), Z, .29, -1.10, -.83, 40, .10), 'gun', bl=.008, bh=.014)
    part(cyl((0, 0, 0), Z, .215, -.835, -.80, 40, .10), 'steel', bl=.005, bh=.008); bolt_circle((0, 0, -.83), Z, .252, 8, .010)
    spindles('B', -.88, .95)
def frame():
    stator(); platform(); bearings(); crown(); TERMINAL_BOX.extend([(1.150, -.21, ZC - .21), (1.235, .21, ZC + .21)])

# ================================================================ rings (envelopes and bearing interfaces unchanged)
def ring_frame(g, n, a, s, mat, seg=72):
    C = Vector((OFF[g], 0, ZC)); ri, ro, da = s['R'] - s['w'] / 2, s['R'] + s['w'] / 2, s['d'] / 2
    return C, ri, ro, da
def hub(g, n, D, s, mat, capmat):
    C = Vector((OFF[g], 0, ZC)); R, w, d, ta, tw = s['R'], s['w'], s['d'], s['ta'], s['tw']
    n, D = Vector(n), Vector(D); T = n.cross(D); L_ = .14 + w * .5; r0, r1 = R - w / 2 - .012, R + w / 2 + tw; dd = d / 2 + ta + .01
    x0, x1 = -L_ / 2, L_ / 2; c_ = .02
    poly = [(r0, x0 + c_), (r0 + c_, x0), (r1 - c_, x0), (r1, x0 + c_), (r1, x1 - c_), (r1 - c_, x1), (r0 + c_, x1), (r0, x1 - c_)]
    part(bm_prism(poly, D, T, -dd, dd, C), mat, g, bl=.004, bh=.007)
    for side in (-1, 1):
        pc = C + D * (r0 + r1) / 2 + n * side * dd
        extra(bm_box(pc + n * side * .003, ((r1 - r0) * .62, L_ * .62, .006), D, T), capmat, .002)
        for sd in (-1, 1): extra(cyl(pc + n * side * .006 + T * sd * L_ * .22, n * side, .009, 0, .003, 6), 'steel', .001)

def bands(g, n, a, s, glow, big):
    C, ri, ro, da = ring_frame(g, n, a, s, None); n, a = Vector(n).normalized(), Vector(a).normalized(); ta, tw = s['ta'], s['tw']
    hubdeg = math.degrees((.14 + s['w'] * .5) / s['R']) / 2
    seg = 72
    def seg_arc(prof, a0, a1, mat, bh, n_=None, em=False, tone=None):
        N_ = n_ or max(3, int((a1 - a0) / 5)); bm = bm_lathe(prof, n, C, N_, math.radians(a0), math.radians(a1), a)
        return emit(bm, mat, g) if em else part(bm, mat, g, bl=.002 if big else 0, bh=bh, tone=tone)
    if big:    # rotor: black hoop, copper field windings under machined bridges
        part(bm_lathe([(-da, ri), (da, ri), (da, ro), (-da, ro)], n, C, seg, ref=a), 'gun', g, bl=.003, bh=.004)
        for sd in (-1, 1):
            t = [(sd * (da + ta * .2), ro - .004), (sd * (da + ta * .2), ro + tw - .002), (sd * (da - .012), ro + tw - .002), (sd * (da - .012), ro - .004)]
            part(bm_lathe(t if sd < 0 else t[::-1], n, C, seg, ref=a), 'steel', g, bl=0, bh=.003)
        for q in range(4):
            s0, s1 = q * 90 + hubdeg + 1.5, q * 90 + 90 - hubdeg - 1.5; k = 2 if big else 1; w = (s1 - s0) / k
            for j in range(k):
                a0, a1 = s0 + j * w + 3.2, s0 + (j + 1) * w - 3.2
                e = .012; seg_arc([(-da - ta * .7, ri - .002), (da + ta * .7, ri - .002), (da + ta * .7, ro + tw * .6), (-da - ta * .7, ro + tw * .6)], a0, a1, 'copper', .006); unlow(None)
                nw = int((a1 - a0) / (1.45 if big else 2.0)); rm_ = (ri + ro + tw * .6) / 2; dw = lambda x: a * math.cos(math.radians(x)) + n.cross(a) * math.sin(math.radians(x)); nl = max(3, int((a1 - a0) / 5))
                tiled([(C + dw(a0 + (a1 - a0) * i / nl) * rm_, dw(a0 + (a1 - a0) * i / nl), n, rsq((ro - ri + tw * .6) / 2 + .0035, da + ta * .7 + .0035, .006, 2)) for i in range(nl + 1)], [nw * i / nl for i in range(nl + 1)], math.radians((a1 - a0) / nw) * rm_)
                for i in range(nw):
                    t = math.radians(a0 + (i + .5) * (a1 - a0) / nw); Dw = a * math.cos(t) + n.cross(a) * math.sin(t); r_ = .0066
                    for sd in (-1, 1): extra(cyl(C + Dw * (ri + ro + tw * .6) / 2 + n * sd * (da + ta * .7 - .0015), Dw, r_, -(ro - ri + tw * .6) / 2, (ro - ri + tw * .6) / 2, 8), 'copper', 0)
                    extra(cyl(C + Dw * (ro + tw * .6 - .0015), n, r_, -da - ta * .7, da + ta * .7, 8), 'copper', 0)
                for c_ in (a0 - 1.7, a1 + 1.7):
                    seg_arc([(-da - ta, ri + .004), (da + ta, ri + .004), (da + ta, ro + tw), (-da - ta, ro + tw)], c_ - 1.2, c_ + 1.2, 'steel', .003, 1)
                m0 = (a0 + a1) / 2
                if big or q % 2 == 0:
                    seg_arc([(-da - ta, ri + .004), (da + ta, ri + .004), (da + ta, ro + tw), (-da - ta, ro + tw)], m0 - 2.4, m0 + 2.4, 'steel', .003, 1)
                    for sd in (-1, 1): e0, e1 = sorted((sd * (da + ta - .002), sd * (da + ta + .002))); seg_arc([(e0, s['R'] - .018), (e1, s['R'] - .018), (e1, s['R'] + .024), (e0, s['R'] + .024)], m0 - .7, m0 + .7, glow, 0, 1, em=True)
    else:    # inner rotor: ground steel hoop, black field band let into both faces, two clamps per quarter
        k = .008; part(bm_lathe([(-da - ta + k, ri), (da + ta - k, ri), (da + ta, ri + k), (da + ta, ro + tw - k), (da + ta - k, ro + tw), (-da - ta + k, ro + tw), (-da - ta, ro + tw - k), (-da - ta, ri + k)], n, C, seg, ref=a), 'steel', g, bl=0, bh=.002)
        part(bm_lathe(box_prof(-da * .86, da * .86, ri - .002, ri + .004), n, C, 48, ref=a), 'liner', g, bl=0, bh=.001)      # blackened field liner: the core stays brighter than what it lights
        rm = (ri + ro + tw) / 2
        for q in range(4):
            s0, s1 = q * 90 + hubdeg + 5, q * 90 + 90 - hubdeg - 5; m0 = (s0 + s1) / 2
            for sd in (-1, 1):
                b = sorted((sd * (da + ta - .002), sd * (da + ta + .001))); seg_arc(box_prof(*b, rm - .018, rm + .018), s0, s1, 'insul', 0)
                e = sorted((sd * (da + ta), sd * (da + ta + .0025))); seg_arc(box_prof(*e, rm - .006, rm + .006), m0 - 6, m0 + 6, glow, 0, 3, em=True)
            seg_arc([(-da * .8, ro + tw - .001), (da * .8, ro + tw - .001), (da * .8, ro + tw + .001), (-da * .8, ro + tw + .001)], s0, s1, 'copper', 0)
    return ri

def rings():
    hm = ('steel', 'paint')
    g, C, s = 'ring1', Vector((OFF['ring1'], 0, ZC)), R1; ri1 = bands(g, Y, Z, s, RING_GLOW[1], True)
    for D in (Z, -Z, X, -X): hub(g, Y, D, s, *hm)
    top = s['R'] + s['w'] / 2 + s['tw']
    for sz in (1, -1): part(cyl(C, Z * sz, .034, top - .01, top + .04, 24), 'brushed', g, bl=.002, bh=.003)
    for sx in (1, -1): part(cyl(C, X * sx, .062, ri1 - .045, ri1 - .011, 32, .035), 'chrome', g, bl=.003, bh=.004)
    g, C, s = 'ring2', Vector((OFF['ring2'], 0, ZC)), R2
    bands(g, Z, X, s, RING_GLOW[2], False); bands(g, X, Y, s, RING_GLOW[2], False)
    for D in (X, -X): hub(g, Z, D, s, *hm)
    for D in (Y, -Y):
        q = C + D * (s['R'] + .004); part(loft([[q + D * t + (X * u + Z * v) * k for u, v in ((-1, -.55), (-.55, -1), (.55, -1), (1, -.55), (1, .55), (.55, 1), (-.55, 1), (-1, .55))] for t, k in ((-.042, .058), (.030, .066), (.046, .050))]), hm[0], g, bl=.003, bh=.005)
        emit(cyl(q + D * .0465, D, .020, -.002, .0015, 24, .013), RING_GLOW[2], g)
    top = s['R'] + s['w'] / 2 + s['tw']
    for sx in (1, -1): part(cyl(C, X * sx, .022, top - .01, ri1 - .025, 20), 'brushed', g, bl=.002, bh=.003)

frame()
for p in PARTS: p.finish()
PARTS.clear(); rings()
for p in PARTS: p.finish()
log('parts', len(LOWS), 'high', len(HIGHS), 'emit', len(EMITS))

core_ob = None                  # the singularity is a runtime model of its own (SubspaceCoreModel, corepixel.hlsl)
stacks = {'bottom_stack_top': SP, 'top_stack_bottom': TP}
def far_base():
    """LOD3 frame: closed solids (platform, girders, ring of coils, legs, housings, crown, spindles)."""
    parts = [bm_box((0, 0, -1.155), (2.40, 2.40, .17)), *[bm_box((sx * 1.02, sy * 1.02, -1.075), (.46, .46, .35)) for sx in (-1, 1) for sy in (-1, 1)]]
    parts += [bm_lathe(box_prof(-.29, .29, .86, 1.15), Y, P0, 16, ref=X), bm_box((0, 0, 1.11), (.60, .66, .20))]
    for sx in (-1, 1):
        parts.append(bm_box((sx * 1.015, 0, ZC), (.27, .60, .58)))
        for sy in (-1, 1):
            a, b = Vector((sx * 1.015, sy * .905, -.835)), Vector((sx * 1.015, sy * .235, -.135)); d = (b - a).normalized(); parts.append(bm_box((a + b) / 2, ((b - a).length, .165, .16), d, d.cross(X)))
    return parts + [cyl((0, 0, 0), Z, .29, -1.10, SP, 8), cyl((0, 0, 0), Z, .18, TP, .97, 6)]
RINGS = [R1, R2]
FAR_BANDS = [('ring1', R1, Y, Z, 12), ('ring2', R2, Z, X, 8), ('ring2', R2, X, Y, 8)]
if BAKE:
    CONNECT_FREE = set(); exec(open(os.path.join(KIT, 'kit_bake.py'), encoding='utf-8').read()); sys.exit(0)

# ---------------------------------------------------------------- measurements: envelope, ring clearances, triangle cost of the game mesh
def ev_mesh(ob):
    return bpy.data.meshes.new_from_object(ob.evaluated_get(DG), depsgraph=DG)
DG = bpy.context.evaluated_depsgraph_get(); tris, ext, rad = {}, [[9, -9] for _ in range(3)], {}
for ob in LOWS + EMITS:
    me = ev_mesh(ob); g = ob['grp']; tris[g] = tris.get(g, 0) + sum(len(p.vertices) - 2 for p in me.polygons)
    for v in me.vertices:
        c = v.co - Vector((OFF[g], 0, 0)); r = (c - P0).length; lo, hi = rad.get(g, (9, 0)); rad[g] = (min(lo, r), max(hi, r))
        if g == 'base':
            for k in range(3): ext[k][0] = min(ext[k][0], c[k]); ext[k][1] = max(ext[k][1], c[k])
    if g == 'base':      # closest approach of every face (not only vertices) to the rings' swept sphere, away from the bearing axes
        for p in me.polygons:
            V = [me.vertices[i].co for i in p.vertices]
            for a in range(len(V)):
                for t in (0, .25, .5, .75):
                    q = V[a].lerp(V[(a + 1) % len(V)], t); off = min(math.hypot(q.x, q.y), math.hypot(q.y, q.z - ZC)); r = (q - P0).length
                    if off > .16 and r < rad.get('free', (9, ''))[0]: rad['free'] = (r, f"line {ob['site']}")
    bpy.data.meshes.remove(me)
rep = dict(triangles=tris, base_total=tris['base'], extents=ext, radii=rad)
print('REPORT', json.dumps(rep)); json.dump(rep, open(os.path.join(OUT, PROP + '.json'), 'w'), indent=1)
assert max(abs(v) for e in ext for v in e) <= 1.2501, 'outside the 2.5 m cell'
# smooth by angle, keep the hardened bevels, save (high copy + lamps) for render.py
for ob in HIGHS + EMITS:
    for p in ob.data.polygons: p.use_smooth = True
    ob.data.set_sharp_from_angle(angle=math.radians(35)); ob['grp'] = ob.get('grp') or group_of(ob.data.vertices[0].co)
for ob in LOWS: ob.hide_render = True
bpy.ops.wm.save_as_mainfile(filepath=os.path.join(OUT, PROP + '.blend'), compress=False); log('saved')