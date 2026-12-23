# 1.5 m concept A, Axial Stator: two identical axial-flux stators (eight wedge-shaped pole coils each) face the chamber from both mounting plates, four corner
# pillars carry them, one slim wound ring turns between the two axial bearings.
import os, sys, math
HERE = os.path.dirname(os.path.abspath(__file__)); PROP = 'A'
exec(open(os.path.join(HERE, 'kit15.py'), encoding='utf-8').read())
WEDGE = [(.160, -.054), (.440, -.170), (.440, .170), (.160, .054)]

def plate():
    pl = part(xyp(sq(.456, .04), .656, .738), 'gun')
    for k in quad():                                                                  # edge armour between the corner castings: cooling intake, on +x the terminal cover
        b = part(bm_box((0, -.4755, .690), (.58, .045, .104)), 'paint', bl=.003, bh=.005); f = Vector((0, -.498, .690)); N = -Y
        if k == 1: service(b, f, N, X); [groove(b, f + X * x, N, X, .085, .062) for x in (-.195, .195)]; text('SFG-15', f - X * .195, N, X, .019); strip(f + X * .195, N, X, .050, .008)
        else: louvre(b, f, N, X, .17, .052, 4, .014); [groove(b, f + X * x, N, X, .120, .062) for x in (-.180, .180)]; text('SFG-15', f - X * .180, N, X, .025); strip(f + X * .180, N, X, .070, .008)
        for x in (-.267, .267): bolt(f + X * x, N, .0065, b)
    for k in quad():                                                                  # corner castings with steel mounting pads: the contact faces of both ends
        A = [(.5, .300), (.5, .474), (.474, .5), (.300, .5), (.300, .425), (.425, .300)]; B = [(.5, .350), (.5, .474), (.474, .5), (.350, .5), (.350, .440), (.440, .350)]
        c = part(loft([[(x, y, z) for x, y in P] for z, P in ((.742, A), (.622, A), (.560, B))]), 'paint', bl=.004, bh=.006)
        pd = part(xyp([(.489, .322), (.489, .467), (.467, .489), (.322, .489), (.322, .418), (.418, .322)], .738, .75), 'steel', bl=.001, bh=.002)
        for x, y in ((.464, .352), (.352, .464)): bolt((x, y, .75), Z, .008, pd)
        pd.cut(cyl((.436, .436, .75), Z, .018, -.012, .01, 24)); extra(cyl((.436, .436, .75), Z, .011, -.012, -.002, 6), 'gun', .001)
        for N, U in ((X, Y), (Y, X)): f = N * .5 + U * .400 + Z * .672; bolt(f + U * -.076, N, .006, c); bolt(f + U * .058, N, .006, c); groove(c, f + U * -.008, N, U, .082, .080)
    # mounting face: bearing cover, vents, power and coolant couplings
    cv = lath([(.732, .055), (.732, .262), (.741, .262), (.744, .258), (.744, .055)], 'paint2', 72, bl=0, bh=.001); bolt_ring(.744, .240, 12, cv, .006, a0=15)
    lath([(.728, .02), (.728, .135), (.746, .135), (.748, .130), (.748, .02)], 'steel', 48, bl=0, bh=.001); extra(cyl((0, 0, 0), Z, .052, .744, .7495, 6), 'gun', .002); [extra(cyl(polar2(a) * .096 + Z * .748, Z, .008, -.002, .0015, 6), 'gun', .0006) for a in range(0, 360, 45)]
    for k in quad():
        louvre(pl, (0, -.362, .738), Z, X, .30, .11, 6, .018); port(.268, .268, .7485, .028); groove(pl, (0, -.362, .738), Z, X, .34, .145)
        for s in (-1, 1): bolt((s * .20, -.440, .738), Z, .005, pl)

polar2 = lambda a: Vector((math.cos(D2R(a)), math.sin(D2R(a)), 0))
def bolt_ring(z, r, n, host, br=.006, N=Z, a0=0):
    for i in range(n): bolt(polar2(a0 + 360 * i / n) * r + Z * z, N, br, host)

def stator():
    lath(box_prof(.598, .658, .120, .455), 'gun', 72, bl=.002, bh=.003); [lath(box_prof(z, z + .003, .4540, .4562), 'dark', 96, fn=extra, bh=0) for z in (.608, .618, .628, .638, .648)]
    for i in range(64): D = polar2(5.625 * i + 2.8125); part(bm_box(D * .473 + Z * .627, (.046, .005, .046), D, Z.cross(D)), 'gun', bl=0, bh=.001)      # radial cooling fins behind the edge armour
    for i in range(8):
        a = 22.5 + 45 * i; D = polar2(a); T = Z.cross(D); O = Vector((0, 0, 0))
        wind(WEDGE, .020, O, D, T, .470, .588, .0118)
        for z0, z1 in ((.458, .470), (.588, .600)): slab(WEDGE, .020, .006, O, D, T, z0, z1, 'insul')
        slab(WEDGE, .030, -.018, O, D, T, .4425, .460, 'gun', bh=.003); slab(WEDGE, .034, -.026, O, D, T, .4405, .444, 'mech', fn=extra, bh=.001)
        for q in range(9): r = .206 + q * .0250; w = (r - .160) * .4142 + .054 - .032; extra(bm_box(D * r + Z * .4404, (.0020, 2 * w, .0012), D, T), 'dark', 0)
        for v in (-.098, .098): part(bm_box(D * .445 + T * v + Z * .529, (.012, .018, .150), D, T), 'insul', bl=0, bh=.002)
        part(bm_box(D * .449 + Z * .529, (.016, .046, .156), D, T), 'gun', bl=.002, bh=.003); [cap(D * .457 + Z * z, D, .006, .005) for z in (.470, .588)]; strip(D * .457 + Z * .529, D, Z, .040, .007)
    for z in (.489, .569): lath(box_prof(z - .006, z + .006, .468, .477), 'busbar', 96, bl=0, bh=.0015)      # two phase rings feed the coils
    for i in range(8):
        D = polar2(45 * i); T = Z.cross(D); part(bm_box(D * .467 + Z * .539, (.034, .036, .128), D, T), 'insul', bl=.002, bh=.004); [cap(D * .484 + Z * z, D, .0055, .005) for z in (.489, .569)]
        part(bm_box(D * .430 + Z * .592, (.09, .026, .016), D, T), 'steel', bl=0, bh=.002)
    # axial bearing: cast cone, ground sleeve, race for the ring's pin
    lath([(.600, .02), (.600, .142), (.560, .142), (.505, .112), (.492, .102), (.492, .02)], 'gun', 48, bl=.002, bh=.003); lath([(.468, .032), (.468, .082), (.474, .088), (.494, .088), (.494, .032)], 'steel', 48, bl=.001, bh=.002); lath(box_prof(.436, .470, .031, .056), 'chrome', 40, bl=.001, bh=.002)
    emit(bm_lathe(box_prof(.4905, .4925, .0905, .0975), Z, (0, 0, 0), 48), STATUS); [cap(polar2(45 * i) * .127 + Z * .5325, (-Z * .5 + polar2(45 * i)).normalized(), .006, .005) for i in range(8)]

def pillar():
    """Quarter at +x +y, both halves in one piece."""
    d = Vector((1, 1, 0)).normalized(); t = Vector((-1, 1, 0)).normalized()
    part(xyp([(.472, .400), (.472, .460), (.460, .472), (.400, .472), (.384, .456), (.384, .422), (.422, .384), (.456, .384)], -.60, .60), 'gun', bl=.003, bh=.005)
    cv = part(xyp([(.5, .385), (.5, .482), (.482, .5), (.385, .5), (.385, .468), (.468, .468), (.468, .385)], -.420, .420), 'paint', bl=.004, bh=.006)
    for N, U in ((X, Y), (Y, X)):
        f = N * .5 + U * .434
        for z in (-.392, -.128, .128, .392): bolt(f + Z * z, N, .0055, cv)
        for z in (-.26, .26): groove(cv, f + Z * z, N, U, .054, .20)
        louvre(cv, f, N, Z, .19, .040, 4, .012)
    for z in (-.488, .488): part(xyp(rpoly([(.488, .368), (.488, .488), (.368, .488), (.368, .416), (.416, .368)], .006, 0, 2), z - .017, z + .017), 'steel', bl=.002, bh=.003)
    for s in (-1, 1): part(bm_box(d * .5645 + t * s * .0135, (.007, .020, 1.13), d, t), 'busbar', bl=0, bh=.0015)      # power up the inner face, coolant either side
    for z in (-.36, -.12, .12, .36): part(bm_box(d * .561 + Z * z, (.022, .062, .026), d, t), 'insul', bl=.001, bh=.003); [cap(d * .550 + Z * z + t * s, -d, .0045, .005) for s in (-.0135, .0135)]
    for s in (-1, 1):
        q = d * .578 + t * s * .052; rod([q - Z * .57, q + Z * .57], .0095, 'copper', 10)
        for z in (-.44, -.24, 0, .24, .44): part(cyl(q + Z * z, Z, .0132, -.010, .010, 12), 'steel', bl=0, bh=.001)

for k in ends(): plate(); stator()
for k in quad(): pillar()
g = 'ring1'; slim(g, Y, Z, .386, .028, .070, (0, 90, 180, 270), 11, 2, RING_GLOW[1])
for D in (Z, -Z): rhub(g, Y, D, .362, .424, .082, .094); part(cyl(Vector((OFF[g], 0, 0)), D, .0265, .420, .456, 24), 'chrome', g, bl=.001, bh=.002)
for D in (X, -X): rhub(g, Y, D, .364, .418, .070, .092)
finish([('ring1', (0, 0, 1), None)], dict(rb=.358, kind=4), 'Axial Stator')
