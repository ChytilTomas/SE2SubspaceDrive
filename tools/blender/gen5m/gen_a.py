# 5 m concept A, Heavy Stator: two complete salient-pole stator discs (32 pole coils) tied into a barrel round the open chamber, like a hydro-generator.
import os, sys, math
HERE = os.path.dirname(os.path.abspath(__file__)); PROP = 'A'
exec(open(os.path.join(HERE, 'kit5.py'), encoding='utf-8').read())
R1 = dict(R=1.44, w=.18, d=.26); R2 = dict(R=1.17, w=.10, d=.15); YC = 1.16
def ycseg(sy, y0, y1, r0, r1, a0, a1, n, mat, **k): y0, y1 = sorted((sy * y0, sy * y1)); return cseg(box_prof(y0, y1, r0, r1), a0, a1, n, mat, **k)

def disc(sy):
    Ny = Y * sy; O = P0 + Ny * YC
    part(bm_lathe(box_prof(-.30, .30, 1.965, 2.20), Y, O, 96, ref=X), 'gun', bl=.006, bh=.010)
    for k in range(-9, 10): extra(cyl(O, Y, 1.9635, k * .03 - .004, k * .03 + .004, 128, 1.95), 'dark', 0)
    for i in range(16):
        a = (i + .5) * 22.5; D, T = polar(a)
        part(bm_box(O + D * 1.765, (.45, .21, .50), D, T), 'gun', bl=0, bh=.008)
        def fn(r, D=D, T=T): k = (r - 1.575) / .36; return O + D * r, T, Y, .238 + .058 * k, .352, .115
        wound(fn, 1.590, 1.925, .0335); collar(fn, 1.578, .018, .014); collar(fn, 1.937, .018, .014)
        ycseg(1, sy * YC - .29, sy * YC + .29, 1.472, 1.566, a - 8.7, a + 8.7, 3, 'gun', bl=.006, bh=.012); [extra(bm_lathe(box_prof(sy * YC - .245 + k * .049 - .003, sy * YC - .245 + k * .049 + .003, 1.4705, 1.476), Y, P0, 3, D2R(-a - 7.6), D2R(-a + 7.6), X), 'mech', 0) for k in range(11)]      # laminated shoe: thin ground edges, no mirror
        for q in (-6.4, 6.4):
            for y in (-.255, .255): extra(cyl(O + polar(a + q)[0] * 1.474 + Y * y, -D, .012, -.004, .006, 6), 'steel', .001)
        for s in (-1, 1):                                                              # glass-tape bindings over the end turns, pressure fingers from the yoke
            for u in (-.11, .11): part(bm_box(O + D * 1.758 + Y * s * .368 + T * u, (.345, .038, .014), D, T), 'insul', bl=0, bh=.004)
        part(bm_box(O + D * 1.945 + Ny * .335, (.13, .15, .09), D, T), 'gun', bl=.004, bh=.008); cap(O + D * 1.965 + Ny * .380, Ny, .015, .014)
        k = i % 3; rb = 2.020 + .066 * k                                               # coil lead up to its phase bus
        part(bm_box(P0 + D * (1.90 + rb) / 2 + T * .105 + Ny * 1.5425, (rb - 1.90 + .05, .040, .019), D, T), 'busbar', bl=.002, bh=.004); cap(P0 + D * rb + T * .105 + Ny * 1.552, Ny, .010, .010)
        if i % 2 == 0: emit(bm_box(O + D * 1.758 + Ny * .3775, (.10, .012, .004), D, T), STATUS)
    for k in range(3): ycseg(1, sy * 1.522, sy * 1.538, 2.000 + .066 * k, 2.040 + .066 * k, -52, 232, 72, 'busbar', bl=.002, bh=.004)
    for i in range(13):                                                                # bus supports
        D, T = polar(-45 + i * 22.5); part(bm_box(P0 + D * 2.087 + Ny * 1.490, (.215, .060, .064), D, T), 'insul', bl=.004, bh=.006)
        part(bm_box(P0 + D * 2.087 + Ny * 1.544, (.215, .036, .020), D, T), 'steel', bl=.002, bh=.004)
        for r in (2.053, 2.119): cap(P0 + D * r + Ny * 1.554, Ny, .008, .008)
    for m in (-1, 1):                                                                  # rim armour: folded over the front edge, seams on the pole pitch
        for j in range(3):
            c = 90 + m * (33 + 37.5 * j); y0, y1, y2 = .835, 1.470, 1.515; pr = [(sy * y, r) for y, r in ((y0, 2.192), (1.455, 2.192), (1.462, 2.198), (y2, 2.198), (y2, 2.255), (y1, 2.310), (y0, 2.310))][::sy]
            p = cseg(pr, c - 17.6, c + 17.6, 10, 'paint', bl=.006, bh=.012)
            for q in (-14.6, 14.6):
                D = polar(c + q)[0]
                for y in (.93, 1.36): bolt(P0 + D * 2.310 + Ny * y, D, .015)
            D, T = polar(c); mid = P0 + D * 2.310 + Ny * 1.145
            for a_, b_ in ((-10.5, 10.5),):
                for y in (1.03, 1.26): p.cut(bm_lathe(box_prof(*sorted((sy * (y - .005), sy * (y + .005))), 2.302, 2.33), Y, P0, 12, D2R(-c - 10.5), D2R(-c + 10.5), X))
                for q in (-10.5, 10.5): p.cut(bm_box(P0 + polar(c + q)[0] * 2.31 + Ny * 1.145, (.016, .010, .24), *polar(c + q)))
    # cradle: the disc sits in a machined saddle, clamped by keeper blocks at both horns
    prof = [(polar(318 - i * 2)[0] * 2.206) for i in range(49)]; sad = [(-1.86, -2.20), (1.86, -2.20), (1.86, -1.16), (1.72, -1.16)] + [(p.x, ZC + p.z) for p in prof if abs(p.x) < 1.66] + [(-1.72, -1.16), (-1.86, -1.16)]
    part(xzp(sad, *ys(sy, .93, 1.39)), 'gun', bl=.008, bh=.014)
    for sx in (-1, 1):
        q = [(1.30, -2.10), (1.84, -2.10), (1.84, -1.30), (1.74, -1.22)]; ck = part(xzp(q if sx > 0 else mirror_x(q), *ys(sy, 1.38, 1.425)), 'paint', bl=.006, bh=.012)
        for x, z in ((1.77, -1.36), (1.77, -2.03), (1.42, -2.03)): bolt((sx * x, sy * 1.425, z), Ny, .015)

def barrel():
    for a in (38, 62, 118, 142, -38, -142):                                            # tie bolts between the discs: steel studs in spacer tubes
        D, T = polar(a); C = P0 + D * 2.085
        part(cyl(C, Y, .062, -.88, .88, 20), 'gun', bl=0, bh=.006); part(cyl(C, Y, .088, -.862, -.79, 20), 'steel', bl=.003, bh=.006); part(cyl(C, Y, .088, .79, .862, 20), 'steel', bl=.003, bh=.006)
        for y in (-.30, .30): extra(cyl(C, Y, .066, y - .02, y + .02, 24), 'steel', .003)
    for sx in (-1, 1):                                                                 # main feed: three bars from the bearing pillars over the ties into the crown
        a0, a1 = (17, 79) if sx > 0 else (101, 163)
        for y in (-.13, 0, .13): cseg(box_prof(y - .034, y + .034, 2.232, 2.262), a0, a1, 20, 'busbar', bl=.003, bh=.006)
        for a in ((38, 62) if sx > 0 else (142, 118)):
            D, T = polar(a); part(bm_box(P0 + D * 2.185, (.115, .11, .44), D, T), 'insul', bl=.005, bh=.010); part(bm_box(P0 + D * 2.272, (.022, .06, .42), D, T), 'steel', bl=.003, bh=.005)
            for y in (-.065, .065): cap(P0 + D * 2.283 + Y * y, D, .012, .010)

def pillar(sx):
    Nx = X * sx; C = P0
    web = carved(yzp([(-.76, -2.14), (.76, -2.14), (.52, -.40), (-.52, -.40)], *sorted((sx * 1.93, sx * 2.33))), bm_prism([(-.40, -1.86), (.40, -1.86), (.27, -.78), (-.27, -.78)], Y, Z, *sorted((sx * 1.8, sx * 2.5))))
    part(web, 'gun', bl=.008, bh=.016)
    for s in (-1, 1):                                                                  # armoured legs, cross brace and coolant risers in the open web
        q = [(.46, -2.08), (.735, -2.08), (.53, -.52), (.315, -.52)]; q = q if s > 0 else mirror_x(q); lg = part(yzp(q, *sorted((sx * 2.325, sx * 2.385))), 'paint', bl=.008, bh=.014)
        for y, z in ((.60, -1.98), (.545, -1.40), (.43, -.62)): bolt((sx * 2.385, s * y, z), Nx, .015)
        a, b = Vector((sx * 2.13, s * .42, -1.80)), Vector((sx * 2.13, -s * .27, -.82)); d = (b - a).normalized(); part(bm_box((a + b) / 2 + Nx * s * .06, ((b - a).length + .10, .10, .07), d, d.cross(Nx)), 'steel', bl=.004, bh=.008)
    part(cyl((sx * 2.13, 0, -1.31), Nx, .10, -.13, .13, 24), 'steel', bl=.004, bh=.008); part(cyl((sx * 2.13, 0, -1.31), Nx, .045, -.15, .15, 6), 'gun', bl=.003, bh=.004)
    # split bearing housing: octagonal casting, ground sleeve, armour jackets
    o = lambda h, c: [(-h, -h + c + ZC), (-h + c, -h + ZC), (h - c, -h + ZC), (h, -h + c + ZC), (h, h - c + ZC), (h - c, h + ZC), (-h + c, h + ZC), (-h, h - c + ZC)]
    b = part(yzp(o(.60, .20), *sorted((sx * 1.84, sx * 2.34))), 'gun', bl=.008, bh=.018); b.cut(bm_box((sx * 2.1, 0, ZC), (1, 2, .012)))
    for sy in (-1, 1):
        for sz in (-1, 1):
            j = [(.52, .018), (.665, .018), (.665, .40), (.44, .625), (.12, .625), (.12, .56), (.40, .56), (.52, .44)] if sz > 0 else [(.52, .018), (.665, .018), (.665, .26), (.60, .335), (.52, .335)]
            p = [(sy * u, ZC + sz * v) for u, v in j]; part(yzp(p[::sy * sz], *sorted((sx * 1.91, sx * 2.27))), 'paint', bl=.008, bh=.014)
            bolt((sx * 2.09, sy * .665, ZC + sz * .20), Y * sy, .015); cap((sx * 2.34, sy * .49, ZC + sz * .26), Nx, .024, .026)
    A = -Nx; f = lambda x: -x
    part(cyl(C, Nx, .47, 2.33, 2.375, 56), 'steel', bl=.004, bh=.008); c_ = part(cyl(C, Nx, .425, 2.37, 2.462, 56), 'paint', bl=.008, bh=.018); bolt_circle(C + Nx * 2.462, Nx, .345, 10, .017)
    if sx < 0: part(cyl(C, Nx, .15, 2.455, 2.488, 6), 'steel', bl=.005, bh=.010); c_.cut(cyl(C, Nx, .235, 2.452, 2.48, 48, .222))
    else: hatch((2.488, 0, ZC), .92)
    part(cyl(C, Nx, .52, 1.775, 1.86, 56, .17), 'steel', bl=.005, bh=.010); bolt_circle(C + Nx * 1.775, A, .455, 16, .015)
    part(cyl(C, Nx, .38, 1.700, 1.785, 48, .17), 'gun', bl=.005, bh=.010); emit(cyl(C, Nx, .395, 1.752, 1.768, 64, .375), STATUS)
    for k in range(4): extra(cyl(C, Nx, .384, 1.708 + k * .011, 1.713 + k * .011, 64, .36), 'dark', 0)
    part(cyl(C, Nx, .27, 1.655, 1.71, 40, .165), 'chrome', bl=.004, bh=.008)
    for s in (-1, 1): hose([(sx * 2.10, s * .30, -.40), (sx * 2.08, s * .30, -.75), (sx * 2.03, s * .20, -1.30), (sx * 2.03, s * .24, -1.85), (sx * 2.03, s * .24, -2.12)], .035)
    part(bm_box((sx * 2.10, 0, ZC + .665), (.32, .46, .16)), 'insul', bl=.006, bh=.012); part(bm_box((sx * 2.10, 0, ZC + .60), (.40, .56, .05)), 'steel', bl=.004, bh=.006)
    # contour radiators: finned banks shaped to the discs, one either side of the pillar
    for sy in (-1, 1):
        inner = [(p.x, ZC + p.z) for p in (polar(a)[0] * 2.350 for a in range(-41, -16, 3))]; poly = [(2.40, -1.60)] + [(2.40, inner[-1][1])] + inner[::-1] + [(inner[0][0], -1.60)]
        poly = poly if sx > 0 else mirror_x(poly); plates(poly, X, Z, [Vector((0, sy * (.865 + i * .0445), 0)) for i in range(15)], .015)
        for z in (-1.42, -1.08, -.78): rod([(sx * 2.34, sy * .84, z), (sx * 2.34, sy * 1.51, z)], .024, 'copper')
        part(bm_box((sx * 2.13, sy * 1.175, -1.63), (.60, .70, .12)), 'gun', bl=.006, bh=.010)
        for y in (.845, 1.505): g_ = part(bm_box((sx * 2.415, sy * y, -1.09), (.065, .045, 1.06)), 'paint', bl=.006, bh=.010)
        for z in (-1.54, -.60): part(bm_box((sx * 2.425, sy * 1.175, z), (.055, .70, .065)), 'paint', bl=.006, bh=.010); bolt((sx * 2.4525, sy * .90, z), Nx, .012); bolt((sx * 2.4525, sy * 1.45, z), Nx, .012)

def crown():
    for sy in (-1, 1):                                                                 # terminal heads: the phase buses end inside them
        Ny = Y * sy; pr = [(-.60, 2.03), (.60, 2.03), (.60, 2.27), (.44, 2.455), (-.44, 2.455), (-.60, 2.27)]; h = part(xzp(pr, *ys(sy, .80, 1.62)), 'paint', bl=.008, bh=.018)
        lamp((0, sy * 1.62, 2.305), Ny, X, .34, .022, STATUS); text('SFG-50', (0, sy * 1.62, 2.215), Ny, X * -sy, .062); groove_rect(h, (0, sy * 1.62, 2.13), Ny, X, .84, .09, .008, .006)
        for x in (-.52, .52): bolt((x, sy * 1.62, 2.10), Ny, .016); bolt((x * .90, sy * 1.62, 2.31), Ny, .016)
        lid = part(bm_box((0, sy * 1.21, 2.462), (.62, .60, .022)), 'paint2', bl=.004, bh=.006); louvre(lid, (0, sy * 1.21, 2.473), Z, X, .46, .44, 9, .020)
        for x in (-.37, .37):
            for y in (.90, 1.52): part(cyl((x, sy * y, 0), Z, .055, 2.44, 2.50, 20), 'steel', bl=.005, bh=.008)
        for sx in (-1, 1): part(bm_box((sx * .615, sy * 1.21, 2.15), (.05, .50, .16)), 'insul', bl=.005, bh=.008)
    part(xzp([(-.34, 2.10), (.34, 2.10), (.34, 2.30), (.27, 2.38), (-.27, 2.38), (-.34, 2.30)], -.82, .82), 'gun', bl=.008, bh=.014)       # spine: finned rectifier stack between the heads
    plates([(-.33, 2.36), (.33, 2.36), (.33, 2.45), (-.33, 2.45)], X, Z, [Vector((0, -.70 + i * .0583, 0)) for i in range(25)], .017)
    for sx in (-1, 1): part(bm_box((sx * .40, 0, 2.225), (.13, .48, .13)), 'insul', bl=.006, bh=.010); part(bm_box((sx * .345, 0, 2.425), (.035, 1.56, .05)), 'paint', bl=.005, bh=.008)

def platform():
    part(bm_box((0, 0, -2.27), (4.50, 4.50, .30)), 'gun', bl=.008, bh=.014)
    for sx in (-1, 1):
        for sy in (-1, 1): corner(sx, sy, .84, -1.72)
        Nx = X * sx
        for y0, y1 in ((-1.62, -.56), (.56, 1.62)):
            sk = part(bm_box((sx * 2.405, (y0 + y1) / 2, -2.22), (.11, y1 - y0, .36)), 'paint', bl=.008, bh=.014); bolts4((sx * 2.46, (y0 + y1) / 2, -2.22), Nx, Y, y1 - y0, .36, .055, .014); groove_rect(sk, (sx * 2.46, (y0 + y1) / 2, -2.22), Nx, Y, .72, .20, .008, .006)
        jb = part(bm_box((sx * 2.39, 0, -2.22), (.12, 1.04, .30)), 'gun', bl=.006, bh=.010); louvre(jb, (sx * 2.45, 0, -2.22), Nx, Y, .80, .18, 5, .03)
    for x in (-.62, .62): gp = part(bm_box((x, 0, -2.105), (1.14, 1.60, .040)), 'paint2', bl=.004, bh=.008); louvre(gp, (x, 0, -2.085), Z, X, .82, 1.20, 12, .03); bolts4((x, 0, -2.085), Z, X, 1.14, 1.60, .06, .013)
    for sy in (-1, 1):                                                                 # oil cooler between the corner castings, with a guard rail and header pipes
        Ny = Y * sy; part(bm_box((0, sy * 2.05, -2.40), (3.36, .82, .10)), 'gun', bl=.006, bh=.010); part(bm_box((0, sy * 1.70, -2.03), (3.36, .12, .42)), 'gun', bl=.006, bh=.012)
        fins((0, sy * 2.09, -2.36), X, Y, Z, 3.10, .62, .43, 58, .015, 'gun')
        for x in (-1.60, -.535, .535, 1.60): part(bm_box((x, sy * 2.10, -2.13), (.075, .66, .47)), 'gun', bl=.005, bh=.008)
        bar = part(yzp([(sy * y, z) for y, z in ((1.66, -1.91), (2.44, -1.91), (2.44, -1.99), (2.47, -2.02), (2.47, -1.88), (2.41, -1.82), (1.66, -1.82))][::sy], -1.64, 1.64), 'paint', bl=.008, bh=.014)
        for x in (-1.07, 0, 1.07): well(bar, (x, sy * 2.07, -1.82), Z, X, .90, .46, .06)
        for x0 in (-1.07, 0, 1.07):
            for i in range(9): extra(bm_box((x0 - .40 + i * .10, sy * 2.07, -1.86), (.016, .46, .040)), 'gun', .003)
        for x in (-1.58, -.535, .535, 1.58): bolt((x, sy * 1.78, -1.82), Z, .014); bolt((x, sy * 2.35, -1.82), Z, .014)
        for z, y in ((-2.12, 2.02), (-2.26, 2.20)): rod([(-1.64, sy * y, z), (1.64, sy * y, z)], .034, 'copper')
        for sx in (-1, 1): hose([(sx * 1.40, sy * 1.70, -1.90), (sx * 1.40, sy * 1.62, -1.72), (sx * 1.60, sy * 1.50, -1.60), (sx * 1.88, sy * 1.36, -1.62)], .042)

disc(-1); disc(1); barrel(); pillar(-1); pillar(1); crown(); platform()
g = 'ring1'; rotor(g, Y, X, R1, (0, 90, 180, 270), 14.5, 3, RING_GLOW[1])
for D in (X, -X): hub(g, Y, D, R1, .36, .035, out=.03); pin(g, D, .145, 1.54, 1.77); part(cyl(Vector((OFF[g], 0, ZC)), D, .20, 1.545, 1.60, 32), 'steel', g, bl=.004, bh=.008)
for D in (Z, -Z): hub(g, Y, D, R1, .30, .035, out=.02); part(cyl(Vector((OFF[g], 0, ZC)), D, .115, 1.285, 1.345, 32, .062), 'chrome', g, bl=.003, bh=.006)
g = 'ring2'; cage(g, X, Z, R2, (0, 90, 180, 270), 11, RING_GLOW[2]); cage(g, Y, Z, dict(R2, R=1.17), (0, 90, 180, 270), 11, RING_GLOW[2])
for D in (Z, -Z):
    hub(g, Y, D, dict(R2, d=.17), .24, .03, out=.02); pin(g, D, .045, 1.22, 1.318)
finish([('ring1', (1, 0, 0), None), ('ring2', (0, 0, 1), 'ring1')], dict(rb=1.05, kind=0), 'Heavy Stator')
