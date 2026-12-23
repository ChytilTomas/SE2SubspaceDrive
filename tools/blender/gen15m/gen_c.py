# 1.5 m concept C, Integrated Axial Cartridge: two round end cassettes on slim tie columns. In each a hollow, internally cooled copper conductor spirals into a bowl that
# focuses on the chamber; a recessed slewing ring at each bowl's mouth carries six field vanes, and the two rings turn against each other. No ring crosses the core.
import os, sys, math
HERE = os.path.dirname(os.path.abspath(__file__)); PROP = 'C'
exec(open(os.path.join(HERE, 'kit15.py'), encoding='utf-8').read())
polar2 = lambda a: Vector((math.cos(D2R(a)), math.sin(D2R(a)), 0)); d_ = Vector((1, 1, 0)).normalized(); t_ = Vector((-1, 1, 0)).normalized()

def cassette():
    cp = part(xyp(sq(.478, .08), .700, .738), 'gun'); lath(box_prof(.590, .702, .17, .440), 'gun', 84)
    for k in quad():                                                                  # armour arcs on the four sides, finned coolers in the corners between them
        pr = [(.594, .432), (.594, .462), (.604, .472), (.698, .472), (.698, .432)]; a0, a1 = -90 - 27, -90 + 27; ar = part(bm_lathe(pr, Z, (0, 0, 0), 14, D2R(a0), D2R(a1), X), 'paint', bl=.003, bh=.005); N = -Y
        for a in (-24, 24): D = polar2(-90 + a); bolt(D * .472 + Z * .672, D, .006, ar); bolt(D * .472 + Z * .622, D, .006, ar)
        # flat centre block: contact face on this side, with label and status or the terminal cover
        b = part(bm_box((0, -.465, .668), (.34, .066, .140)), 'paint', bl=.004, bh=.006); f = Vector((0, -.498, .668))
        if k == 1: service(b, f, N, X, .22, .080)
        else: text('SFG-15', f + Z * .036 - X * .072, N, X, .025); strip(f + Z * .036 + X * .072, N, X, .065, .008); louvre(b, f - Z * .018, N, X, .22, .046, 3, .014)
        for x in (-.147, .147): bolt(f + X * x + Z * .045, N, .006, b); bolt(f + X * x - Z * .045, N, .006, b)
        part(bm_box((0, -.4935, .7415), (.30, .012, .016)), 'steel', bl=.001, bh=.002)
        with at(rz(45)):
            for i in range(9): D = polar2(-90 + (i - 4) * 3.6); part(bm_box(D * .458 + Z * .646, (.052, .005, .096), D, Z.cross(D)), 'gun', bl=0, bh=.001)
            rod([polar2(-90 + a) * .464 + Z * .646 for a in range(-20, 21, 5)], .0085, 'copper', 8)
    for k in quad():                                                                  # corner feet: contact pads for both ends and the sides
        A = [(.5, .320), (.5, .456), (.456, .5), (.320, .5), (.290, .468), (.468, .290)]; ft = part(loft([[(x, y, z) for x, y in P] for z, P in ((.742, A), (.640, A), (.585, [(.490, .365), (.490, .452), (.452, .490), (.365, .490), (.350, .462), (.462, .350)]))]), 'paint', bl=.004, bh=.007)
        pd = part(xyp([(.489, .345), (.489, .450), (.450, .489), (.345, .489), (.322, .464), (.464, .322)], .738, .75), 'steel', bl=.001, bh=.002); [bolt((x, y, .75), Z, .008, pd) for x, y in ((.470, .362), (.362, .470))]
        pd.cut(cyl((.426, .426, .75), Z, .026, -.012, .01, 28)); extra(cyl((.426, .426, .75), Z, .018, -.012, -.002, 6), 'steel', .001)
        for N, U in ((X, Y), (Y, X)): bolt(N * .5 + U * .442 + Z * .712, N, .0055, ft); bolt(N * .5 + U * .345 + Z * .712, N, .0055, ft); groove(ft, N * .5 + U * .394 + Z * .675, N, U, .082, .038)
    # top face: stacking coupling that mates with itself, coolant and power couplings
    lath([(.734, .212), (.734, .334), (.741, .334), (.744, .330), (.744, .212)], 'paint2', 84, bl=0, bh=.001); [bolt(polar2(30 * i + 15) * .316 + Z * .744, Z, .0055, PARTS[-1]) for i in range(12)]
    lath([(.700, .138), (.700, .205), (.744, .205), (.748, .201), (.748, .142), (.744, .138)], 'steel', 64, bl=0, bh=.001); lath(box_prof(.690, .722, 0, .140), 'gun', 48, bl=0, bh=.002)
    for i in range(3): D = polar2(120 * i + 30); T = Z.cross(D); part(bm_box(D * .106 + Z * .733, (.054, .092, .028), D, T), 'steel', bl=.002, bh=.004); bolt(D * .106 + Z * .747, Z, .008, PARTS[-1])
    extra(cyl((0, 0, 0), Z, .036, .720, .735, 32, .020), 'busbar', .002)
    for i in range(8): D = polar2(45 * i + 22.5); port(D.x * .268, D.y * .268, .7485, .026)
    for k in quad(): louvre(cp, (0, -.402, .738), Z, X, .24, .070, 4, .014)

TURNS, SEG = 6, 44
def bowl():
    n = TURNS * SEG; P = []
    for i in range(n + 1): k = i / n; a = TAU * TURNS * k; r = .150 + .236 * k; z = .565 - .135 * k ** 1.25; P.append(Vector((r * math.cos(a), r * math.sin(a), z)))
    rod(P, .0172, 'copper', 14, low=False)
    lowbm = None; Q = P[::4]; F = []; U = None
    for i, p in enumerate(Q): T = (Q[min(i + 1, len(Q) - 1)] - Q[max(i - 1, 0)]).normalized(); U = perp(T) if U is None else (U - T * U.dot(T)).normalized(); F.append((p, U, T.cross(U), [(.0168 * math.cos(TAU * k / 6), .0168 * math.sin(TAU * k / 6)) for k in range(6)]))
    pp = part(outline_loft(F), 'copper', bl=0, bh=0); HIGHS.remove(pp.hi); PARTS.remove(pp); bpy.data.objects.remove(pp.hi)
    lath([(.592, .124), (.592, .418), (.588, .422), (.580, .422), (.570, .132), (.570, .124)][::1], 'insul', 72, bl=0, bh=.002)
    for i in range(12):                                                               # combs hold every turn; each is clamped to the cassette
        D = polar2(30 * i + 15); T = Z.cross(D); p = [(.134, .596), (.134, .578)] + [(.150 + .236 * k, .565 - .135 * k ** 1.25 + .004) for k in (.0, .25, .5, .75, 1)] + [(.414, .432), (.414, .596)]
        part(bm_prism(p, D, Z, -.008, .008), 'insul', bl=0, bh=.002); part(bm_box(D * .416 + Z * .512, (.012, .026, .170), D, T), 'steel', bl=.001, bh=.003); [cap(D * .422 + Z * z, D, .0055, .005) for z in (.448, .575)]
    for a in (0, 180):                                                                # the conductor's terminals leave through the cassette
        D = polar2(a); T = Z.cross(D); part(bm_box(D * .400 + T * .010 + Z * .452, (.060, .046, .064), D, T), 'busbar', bl=.002, bh=.004); part(bm_box(D * .424 + T * .010 + Z * .530, (.022, .040, .130), D, T), 'busbar', bl=.002, bh=.003); [cap(D * .435 + T * .010 + Z * z, D, .007, .006) for z in (.500, .560)]
    # pole nose: steel tip on a cooled cone
    lath([(.600, .02), (.600, .128), (.584, .128), (.560, .102), (.520, .084), (.500, .074), (.500, .02)], 'gun', 56, bl=.002, bh=.004); lath([(.502, .0), (.502, .062), (.480, .056), (.448, .034), (.440, .024), (.440, 0)], 'steel', 48, bl=.001, bh=.003); emit(bm_lathe(box_prof(.4985, .5005, .0640, .0715), Z, (0, 0, 0), 48), STATUS); [cap(polar2(45 * i) * .114 + Z * .5715, (-Z + polar2(45 * i)).normalized(), .0055, .005) for i in range(8)]
    # fixed race of the slewing ring, carried by the columns
    lath([(.338, .454), (.338, .484), (.392, .484), (.392, .460), (.376, .454)], 'gun', 84, bl=.0015, bh=.003); lath(box_prof(.344, .386, .4515, .4555), 'chrome', 84, bl=0, bh=.001)
    for k in quad():
        part(bm_box(d_ * .535 + Z * .365, (.13, .042, .036), d_, t_), 'gun', bl=.003, bh=.005); [cap(d_ * .520 + t_ * s * .011 + Z * .347, -Z, .006, .005) for s in (-1, 1)]
        for a in (-24, 24): D = polar2(45 + a); part(bm_box(D * .487 + Z * .365, (.024, .062, .040), D, Z.cross(D)), 'steel', bl=.002, bh=.003); strip(D * .499 + Z * .365, D, Z.cross(D), .036, .007)

def column():
    C = d_ * .604; x, y = C.x, C.y
    zcyl(x, y, .025, -.60, .60, 'steel', 28)
    for s in (-1, 1):
        for z0, z1, r, m, n in ((.470, .592, .037, 'gun', 28), (.440, .472, .041, 'steel', 6), (.340, .390, .041, 'gun', 28), (.262, .286, .038, 'steel', 28)): zcyl(x, y, r, *sorted((s * z0, s * z1)), m, n, bl=.002, bh=.003)
    gd = part(bm_lathe([(-.262, .034), (-.262, .055), (.262, .055), (.262, .034)], Z, C, 14, D2R(-55), D2R(145), X), 'paint', bl=.002, bh=.004)                # painted guard on the outer side
    for a in (0, 90):
        D = polar2(a)
        for z in (-.235, -.08, .08, .235): bolt(C + D * .055 + Z * z, D, .0055, gd)
        for z in (-.155, .155): groove(gd, C + D * .055 + Z * z, D, Z, .11, .026)
    q = C - d_ * .038; rod([q - Z * .57, q + Z * .57], .0085, 'copper', 10); [part(bm_box(q + Z * z, (.028, .028, .014), d_, t_), 'steel', bl=0, bh=.002) for z in (-.205, 0, .205)]

def vane_ring(g, sg):
    C = Vector((OFF[g], 0, 0)); z = lambda v: v * sg
    def L(prof, mat, seg=84, **k): p = [(z(t), r) for t, r in prof]; return part(bm_lathe(p, Z, C, seg, ref=X), mat, g, **{**dict(bl=.0015, bh=.003), **k})
    L(box_prof(.346, .384, .392, .442), 'gun'); L(box_prof(.340, .349, .3905, .401), 'steel', bl=0, bh=.0015); L(box_prof(.340, .349, .433, .4435), 'steel', bl=0, bh=.0015); L(box_prof(.381, .389, .428, .4435), 'steel', bl=0, bh=.0015)
    for i in range(12):                                                               # field magnets let into the ring
        a = 30 * i + 15
        def fn(x): t = D2R(x); d = X * math.cos(t) + Y * math.sin(t); return C + d * .417 + Z * z(.362), d, Z, .0145, .0235, .006
        wound(fn, a - 6.4, a + 6.4, 1.28, .34 * D2R(.42), grp=g, low=2); [collar(fn, a + q, .7, .003, 'insul', g, .001) for q in (-7.1, 7.1)]
    for i in range(6):                                                                # field vanes: broad swept blades like an iris, a copper conductor on both faces
        F, B, a0 = [], [], 60 * i
        for j in range(11):
            k = j / 10; h = .352 - .205 * k; r = .417 - .052 * k ** 1.4; a = D2R(a0 + sg * 30 * k ** 1.15); D = X * math.cos(a) + Y * math.sin(a); T = Z.cross(D); wt, th = .046 - .029 * k ** .85, .0062 - .0022 * k; O = C + D * r + Z * z(h)
            F.append((O, D, T, rpoly([(-th, -wt), (th, -wt), (th, wt), (-th, wt)], .0035, 0, 2))); B.append((O, D, T, rpoly([(-th - .003, -wt * .40), (th + .003, -wt * .40), (th + .003, wt * .40), (-th - .003, wt * .40)], .0025, 0, 1)))
        part(outline_loft(F), 'steel', g, bl=0, bh=.0008); part(outline_loft(B[1:10]), 'copper', g, bl=0, bh=0)
        D = X * math.cos(D2R(a0)) + Y * math.sin(D2R(a0)); T = Z.cross(D); part(bm_box(C + D * .417 + Z * z(.340), (.048, .106, .022), D, T), 'gun', g, bl=.0015, bh=.003); emit(bm_box(C + D * .3925 + Z * z(.340), (.002, .050, .006), D, T), RING_GLOW[1] if sg > 0 else RING_GLOW[2], g)
        for s in (-1, 1): extra(cyl(C + D * .426 + T * s * .042 + Z * z(.330), Z * -sg, .006, 0, .005, 6), 'steel', .0006)

for k in ends(): cassette(); bowl()
for k in quad(): column()
vane_ring('ring1', 1); vane_ring('ring2', -1)
finish([('ring1', (0, 0, 1), None), ('ring2', (0, 0, -1), None)], dict(rb=.368, kind=6), 'Integrated Axial Cartridge')
