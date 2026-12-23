# 1.5 m concept B, Compact Magnetic Cage: eight solenoids on the block's space diagonals aim at the chamber; the four posts are wound limbs of the same magnetic circuit,
# so structure and electromagnets are one thing. Open spider frames at both ends, armour only where a neighbour touches. Two crossed hoops turn between axial coils.
import os, sys, math
HERE = os.path.dirname(os.path.abspath(__file__)); PROP = 'B'
exec(open(os.path.join(HERE, 'kit15.py'), encoding='utf-8').read())
polar2 = lambda a: Vector((math.cos(D2R(a)), math.sin(D2R(a)), 0)); DG_ = Vector((.41, .41, .60)).normalized(); TG = Vector((-1, 1, 0)).normalized(); BG = DG_.cross(TG); dd = Vector((1, 1, 0)).normalized()

def node():
    """Corner node at +x +y +z: casting cut square to the solenoid's axis; it carries post, frame, solenoid and all contact faces."""
    bm = bm_box((.413, .413, .628), (.154, .154, .220)); bmesh.ops.bisect_plane(bm, geom=bm.verts[:] + bm.edges[:] + bm.faces[:], plane_co=DG_ * .800, plane_no=DG_, clear_inner=True)
    bmesh.ops.holes_fill(bm, edges=[e for e in bm.edges if e.is_boundary]); bmesh.ops.recalc_face_normals(bm, faces=bm.faces); nd = part(bm, 'gun', bl=.003, bh=.005)
    pd = part(xyp([(.489, .362), (.489, .467), (.467, .489), (.362, .489), (.362, .420), (.420, .362)], .732, .75), 'steel', bl=.001, bh=.002); [bolt((x, y, .75), Z, .008, pd) for x, y in ((.466, .388), (.388, .466))]
    pd.cut(cyl((.440, .440, .75), Z, .016, -.012, .01, 24)); extra(cyl((.440, .440, .75), Z, .010, -.012, -.002, 6), 'gun', .001)
    for N, U in ((X, Y), (Y, X)):                                                    # painted contact plates on both outer sides
        o = N * .484; pl = part(bm_prism([(.350, .728), (.350, .640), (.430, .525), (.484, .525), (.484, .728)][::(-1 if N is Y else 1)], U, Z, *((0, .016) if N is X else (-.016, 0)), o), 'paint', bl=.002, bh=.004); f = N * .5
        for u, z in ((.368, .708), (.466, .708), (.466, .545), (.434, .552)): bolt(f + U * u + Z * z, N, .0055, pl)
        louvre(pl, f + U * .427 + Z * .636, N, U, .058, .070, 4, .010)

def solenoid_unit():
    """Along the diagonal towards the centre: flange, winding with tie rods, cheek, cooled steel nose."""
    A = -DG_; O = DG_ * .806; c = lambda r, a, b, m, s=40, **k: part(cyl(O, A, r, a, b, s), m, **{**dict(bl=.0015, bh=.003), **k})
    c(.094, -.004, .018, 'gun'); c(.087, .016, .026, 'insul'); solenoid(O + A * .026, A, .076, .068, .184, .0112); c(.080, .210, .220, 'insul'); c(.082, .218, .230, 'gun'); c(.0790, .112, .122, 'insul', bl=0)
    for i in range(6):
        q = (TG * math.cos(TAU * i / 6) + BG * math.sin(TAU * i / 6)); rod([O + q * .083 + A * .014, O + q * .0772 + A * .232], .004, 'steel', 8); extra(cyl(O + q * .0772 + A * .230, A, .0068, 0, .006, 6), 'steel', .0006); extra(cyl(O + q * .083 + A * .014, A, .0068, 0, .007, 6), 'steel', .0006)
    part(bm_lathe([(.226, .02), (.226, .060), (.244, .056), (.312, .034), (.312, .02)], A, O, 32), 'gun', bl=.0015, bh=.003); [extra(cyl(O, A, .0572 - (t - .244) * .324, t, t + .0035, 40, .02), 'dark', 0) for t in (.252, .265, .278, .291)]
    part(bm_lathe([(.310, 0), (.310, .032), (.340, .027), (.352, .017), (.352, 0)], A, O, 28), 'steel', bl=.001, bh=.002); emit(bm_lathe(box_prof(.3095, .3125, .0325, .0380), A, O, 32), STATUS)
    hose([DG_ * .780 + TG * .070 + BG * .02, DG_ * .752 + TG * .112 + BG * .03, Vector((.262, .440, .668))], .0075, 'rubber', 6, False, 8)

def frame():
    for k in quad():
        b = part(bm_box((0, -.452, .698), (.70, .062, .070)), 'gun', bl=.003, bh=.005); f = Vector((0, -.498, .698)); N = -Y
        p = part(bm_box((0, -.485, .698), (.46 if k != 1 else .36, .026, .074)), 'paint', bl=.002, bh=.004)
        if k == 1: service(p, f, N, X, .22, .056); [bolt(f + X * x, N, .0055, p) for x in (-.148, .148)]
        else: text('SFG-15', f - X * .150, N, X, .024); strip(f + X * .150, N, X, .065, .008); louvre(p, f, N, X, .15, .040, 3, .010); [bolt(f + X * x, N, .0055, p) for x in (-.213, -.092, .092, .213)]
        for x in (-.285, .285): part(bm_box((x, -.4855, .698), (.040, .012, .088)), 'steel', bl=.001, bh=.002); bolt((x, -.4915, .717), N, .0055); bolt((x, -.4915, .679), N, .0055)
        fins((0, -.352, .664), X, Y, Z, .30, .130, .058, 20, .005, 'gun')                                                                              # plate radiator with two coolant tubes
        for y in (-.325, -.380): rod([(-.172, y, .690), (.172, y, .690)], .0085, 'copper', 8)
        for x in (-.162, .162): part(bm_box((x, -.365, .692), (.012, .15, .070)), 'steel', bl=.001, bh=.002)
        part(bm_box(dd * .330 + Z * .700, (.40, .044, .056), dd, TG), 'gun', bl=.003, bh=.005); [extra(cyl(dd * q + Z * .700, TG, .014, -.023, .023, 24), 'dark', 0) for q in (.305, .365, .425)]                 # spider arm
        for r_ in (.200, .224, .248): part(bm_box(dd * r_ + Z * .654, (.019, .030, .040), dd, TG), 'insul', bl=0, bh=.002)
    for r_ in (.200, .224, .248): lath(box_prof(.640, .651, r_ - .0045, r_ + .0045), 'busbar', 96, bl=0, bh=.0015)                                       # three phase rings under the arms
    # axial coil and bearing
    h = lath([(.640, .02), (.640, .146), (.662, .166), (.730, .166), (.738, .158), (.738, .02)], 'gun', 56); lath([(.734, .02), (.734, .116), (.746, .116), (.748, .111), (.748, .02)], 'steel', 48, bl=0, bh=.001); extra(cyl((0, 0, 0), Z, .046, .744, .7495, 6), 'gun', .002)
    for i in range(12): bolt(polar2(30 * i + 15) * .140 + Z * .738, Z, .0055, h)
    lath(box_prof(.628, .642, .03, .134), 'insul', 48, bl=0, bh=.002); solenoid(Vector((0, 0, .628)), -Z, .118, .106, .110, .0118); lath(box_prof(.506, .518, .03, .120), 'insul', 48, bl=0, bh=.002)
    lath([(.506, .02), (.506, .097), (.470, .070), (.452, .058), (.452, .02)], 'gun', 40, bl=.0015, bh=.003); lath(box_prof(.420, .454, .029, .052), 'chrome', 40, bl=.001, bh=.002); emit(bm_lathe(box_prof(.5035, .5060, .100, .107), Z, (0, 0, 0), 48), STATUS)
    for i in range(6): D = polar2(60 * i); rod([D * .126 + Z * .640, D * .114 + Z * .508], .0045, 'steel', 8)

def post():
    """Wound limb at +x +y, from node to node."""
    O = Vector((.424, .424, 0)); s4 = lambda h: [(-h, -h), (h, -h), (h, h), (-h, h)]
    part(xyp([(x + .424, y + .424) for x, y in sq(.034, .007)], -.56, .56), 'gun', bl=.002, bh=.003); wind(s4(.050), .016, O, X, Y, -.225, .225, .0112)
    for z in (-1, 1):
        for e0, e1, h, m in ((.225, .236, .058, 'insul'), (.236, .262, .056, 'gun')): slab(s4(h), .012, 0, O, X, Y, *sorted((z * e0, z * e1)), m, bl=.002, bh=.003)
        slab(s4(.043), .007, 0, O, X, Y, *sorted((z * .345, z * .369)), 'steel', bl=.0015, bh=.003); [cap(O + N * .043 + Z * z * .357, N, .005, .004) for N in (-X, -Y)]
    for N, U in ((X, Y), (Y, X)):                                                    # clamping bars: they take the load past the winding
        b = part(bm_box(O + N * .0645, (.019, .038, .520), N, U), 'paint', bl=.002, bh=.004); f = O + N * .074; [bolt(f + Z * z, N, .0055, b) for z in (-.243, .243)]; strip(f, N, Z, .060, .008)
        for z in (-.115, .115): groove(b, f + Z * z, N, U, .020, .15)

for k in ends():
    frame()
    for q in quad(): node(); solenoid_unit()
for k in quad(): post()
g = 'ring1'; hoop(g, Y, Z, .374, .020, .044, RING_GLOW[1]); hoop(g, X, Z, .374, .020, .044, RING_GLOW[1])
for D in (Z, -Z): C = Vector((OFF[g], 0, 0)); part(cyl(C, D, .048, .360, .398, 24), 'steel', g, bl=.002, bh=.004); part(cyl(C, D, .0245, .396, .440, 24), 'chrome', g, bl=.001, bh=.002)
for n, D in ((Y, X), (Y, -X), (X, Y), (X, -Y)): rhub(g, n, D, .358, .396, .050, .056)
finish([('ring1', (0, 0, 1), None)], dict(rb=.356, kind=5), 'Compact Magnetic Cage')
