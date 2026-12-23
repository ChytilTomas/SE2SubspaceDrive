# 5 m concept B, Gravitational Nexus: seven opposing pairs of solenoids aimed at an open chamber, three gimbal rings on three axes, everything carried by two
# crescent arms on one cell diagonal, so front, rear, sides and the usual three-quarter views keep a clear line to the core.
import os, sys, math
HERE = os.path.dirname(os.path.abspath(__file__)); PROP = 'B'
exec(open(os.path.join(HERE, 'kit5.py'), encoding='utf-8').read())
R1 = dict(R=1.43, w=.16, d=.24); R2 = dict(R=1.21, w=.10, d=.15); R3 = dict(R=1.035, w=.075, d=.12)
def caz(a, e=0): a, e = D2R(a), D2R(e); return Vector((math.sin(a) * math.cos(e), -math.cos(a) * math.cos(e), math.sin(e)))      # direction by camera azimuth (0 = front, 90 = right)
ARMS = (45, 225); COILS = [15 + 60 * k for k in range(6)]; EL = 52

def solen(d, s0, L, r0, r1, back, feed=None):
    """Field coil aimed at the core: ground pole nose, tapered winding between flanges, finned cooling jacket, bolted end bell."""
    d = Vector(d).normalized(); at = lambda s: P0 + d * s
    part(bm_lathe([(0, .02), (0, r0 * .46), (.035, r0 * .54), (.13, r0 * .74), (.17, r0 * .74), (.17, .02)], d, at(s0 - .15), 32), 'gun', bl=.004, bh=.008); extra(cyl(at(s0 - .15), d, r0 * .40, -.004, .01, 40, r0 * .20), 'steel', .003); extra(cyl(at(s0 - .15), d, r0 * .17, -.002, .012, 32), 'dark', .002)
    part(cyl(at(s0), d, r0 + .045, 0, .034, 40), 'insul', bl=.004, bh=.008); extra(cyl(at(s0), d, r0 + .012, -.012, .004, 48, r0 * .78), 'steel', .003); bolt_circle(at(s0), -d, r0 * 1.02, 8, .009)
    solenoid(at(s0 + .034), d, r0, r1, L, .0315); k = s0 + .034 + L
    part(cyl(at(k), d, r1 + .050, 0, .036, 40), 'insul', bl=.004, bh=.008)
    for j in range(6): extra(cyl(at(k + .055 + j * .034), d, r1 + .035, 0, .014, 48), 'gun', .003)
    extra(cyl(at(k), d, r1 - .055, .03, .27, 32), 'gun', 0); lowonly(cyl(at(k), d, r1 + .030, .03, .27, 20)); e = k + .27
    part(bm_lathe([(0, .02), (0, r1 + .02), (.06, r1 + .02), (.13, r1 - .05), (back, r1 - .05), (back, .02)], d, at(e), 40), 'paint', bl=.006, bh=.014); bolt_circle(at(e + back), d, r1 - .11, 8, .013)
    u = perp(d); v = d.cross(u)
    for q in range(4):                                                                 # clamping studs from flange to flange
        w = u * math.cos(TAU * (q + .5) / 4) + v * math.sin(TAU * (q + .5) / 4); a, b = at(s0 + .02) + w * (r0 + .028), at(k + .02) + w * (r1 + .028); dd = (b - a).normalized()
        part(cyl(a, dd, .013, 0, (b - a).length, 10), 'steel', bl=0, bh=0); extra(cyl(a, -dd, .021, 0, .014, 6), 'steel', .002)
    [emit(bm_lathe(box_prof(.008, .024, r0 + .03, r0 + .0475), d, at(s0), 4, D2R(120 * q + 8), D2R(120 * q + 38), u), STATUS) for q in range(3)]; return at(e + back)

def wheel(top):
    """Ring beam that carries six coils: the crown above, its mirror in the base. Hub and spokes hold ring 1's thrust bearing."""
    z = 1 if top else -1; Zs = Z * z; zc = ZC + z * 2.03 if top else -1.91
    b0, b1 = sorted((zc - .13, zc + .13)); part(cyl((0, 0, 0), Z, 1.80, b0, b1, 96, 1.36), 'gun', bl=.008, bh=.014)
    for y in (-1, 1): extra(cyl((0, 0, 0), Z, 1.808, zc + y * .062 - .006, zc + y * .062 + .006, 128, 1.7), 'dark', 0)
    for i in range(12): d = caz(i * 30); cap(d * 1.44 + Z * (zc - z * .13), -Zs, .018, .018); cap(d * 1.72 + Z * (zc - z * .13), -Zs, .018, .018)
    tip = R1['R'] + R1['w'] / 2 + .03; hb = [(.40, zc + z * .10), (.40, zc - z * .02), (.31, zc - z * .16), (.31, ZC + z * (tip + .16)), (.24, ZC + z * (tip + .12)), (.24, ZC + z * (tip + .05)), (.075, ZC + z * (tip + .05)), (.075, zc + z * .10)]
    part(bm_lathe([(q, r) for r, q in hb], Z, (0, 0, 0), 80), 'gun', bl=.006, bh=.010); part(cyl((0, 0, 0), Z, .185, *sorted((ZC + z * (tip + .018), ZC + z * (tip + .06))), 40, .072), 'chrome', bl=.003, bh=.006)
    part(cyl((0, 0, 0), Z, .345, *sorted((ZC + z * (tip + .20), ZC + z * (tip + .26))), 48, .2), 'steel', bl=.004, bh=.008); emit(cyl((0, 0, 0), Z, .318, *sorted((ZC + z * (tip + .170), ZC + z * (tip + .184))), 56, .29), STATUS)
    for a in COILS:                                                                    # spokes between the coils
        D = caz(a + 30); T = Z.cross(D); part(bm_box(D * .88 + Z * zc, (1.04, .13, .17), D, T), 'gun', bl=.006, bh=.012); 
        for s in (-1, 1): extra(bm_box(D * .88 + Z * zc + T * s * .066, (.80, .012, .07), D, T), 'steel', .003)
    for a in COILS:
        d = caz(a, z * EL); e = solen(d, 1.80, .34, .235, .275, .06); D = caz(a); T = Z.cross(D)
        for s in (-1, 1):                                                              # trunnion bracket from the ring beam to the end bell
            q0 = P0 + d * 2.415; c0 = D * 1.58 + Z * (zc - z * .10); pl = [(0, -.10), (0, .10)]
            u = (c0 - q0); L = u.length; u.normalize(); w = T.cross(u); part(bm_prism([(-.11, -.085), (L, -.15), (L, .15), (-.11, .085)], u, w, *sorted((s * .245, s * .29)), q0), 'gun', bl=.004, bh=.008); part(cyl(q0 + T * s * .22, T * s, .055, 0, .085, 20), 'steel', bl=.003, bh=.006)
        hose([P0 + d * 2.44 + T * .12, P0 + d * 2.53 + T * .20 + D * .05, D * 1.70 + T * .33 + Z * (zc - z * .10)], .028, 'rubber', 8)
    for k, r in enumerate((1.40, 1.45, 1.50)):                                         # three-phase ring bus under the crown / over the base wheel
        y0, y1 = sorted((zc - z * .165, zc - z * .195)); part(cyl((0, 0, 0), Z, r + .018, y0, y1, 96, r - .018), 'busbar', bl=0, bh=.004)
    for a in COILS:
        for s in (-14, 14): D = caz(a + s); T = Z.cross(D); part(bm_box(D * 1.45 + Z * (zc - z * .172), (.19, .055, .088), D, T), 'insul', bl=.003, bh=.006)
    return zc

def crown():
    zc = wheel(True)
    ref = caz(0); f = lambda pr, x0, x1, n: bm_lathe(pr, Z, (0, 0, 0), n, D2R(x0), D2R(x1), ref)
    for i in range(6):                                                                 # armour crown: painted segments over the spokes, finned coolers and coil heads open between them
        c = COILS[i] + 30; a0, a1 = c - 17.5, c + 17.5
        p = part(f([(zc - .155, 1.815), (zc - .155, 1.875), (zc - .05, 1.955), (zc + .12, 1.955), (zc + .235, 1.84), (zc + .235, 1.42), (zc + .145, 1.42), (zc + .145, 1.815)], a0, a1, 10), 'paint', bl=.008, bh=.018)
        for q in (-14.5, 14.5): D = caz(c + q); bolt(D * 1.76 + Z * (zc + .235), Z, .016); bolt(D * 1.50 + Z * (zc + .235), Z, .016); bolt(D * 1.955 + Z * (zc + .035), D, .015)
        for r in (1.54, 1.73): p.cut(f([(zc + .228, r - .005), (zc + .26, r - .005), (zc + .26, r + .005), (zc + .228, r + .005)], c - 10, c + 10, 8))
        for q in (-10, 10): D = caz(c + q); p.cut(bm_box(D * 1.635 + Z * (zc + .235), (.20, .010, .014), D, Z.cross(D)))
        for z in (-.01, .085): p.cut(f([(zc + z - .005, 1.948), (zc + z + .005, 1.948), (zc + z + .005, 1.98), (zc + z - .005, 1.98)], c - 11, c + 11, 8))
        D = caz(c); part(cyl(D * 1.635, Z, .07, zc + .228, 2.5, 24), 'steel', bl=.005, bh=.010); c = COILS[i]
        for j in range(13): D = caz(c - 10.8 + j * 1.8); part(bm_box(D * 1.79 + Z * (zc + .035), (.26, .015, .27), D, Z.cross(D)), 'gun', bl=0, bh=.003)
        for z in (-.045, .115): part(f([(zc + z - .016, 1.885), (zc + z + .016, 1.885), (zc + z + .016, 1.917), (zc + z - .016, 1.917)], c - 13, c + 13, 8), 'copper', bl=0, bh=.006)
        part(f([(zc + .12, 1.42), (zc + .175, 1.42), (zc + .175, 1.56), (zc + .12, 1.56)], c - 12, c + 12, 7), 'gun', bl=.004, bh=.008)
    part(cyl((0, 0, 0), Z, .43, zc + .09, zc + .16, 48), 'paint', bl=.008, bh=.014); bolt_circle((0, 0, zc + .16), Z, .36, 10, .016); part(cyl((0, 0, 0), Z, .20, zc + .155, zc + .20, 6), 'steel', bl=.006, bh=.012)

def arm(az):
    """Crescent arm: twin armoured cheeks on a cast web, radiator spine outside, bus bars inside, one horizontal field coil at the equator."""
    D = caz(az); T = Z.cross(D); pol = lambda e, r: (r * math.cos(D2R(e)), r * math.sin(D2R(e)))
    ri = lambda e: 2.10 + .0 * e; ro = lambda e: 2.10 + .30 + .33 * math.cos(D2R(min(abs(e) * 1.45, 90))) ** 1.5
    def band(e0, e1, f0, f1, n): E = [e0 + (e1 - e0) * i / n for i in range(n + 1)]; return [pol(e, f0(e)) for e in E] + [pol(e, f1(e)) for e in E[::-1]]
    web = part(bm_prism(band(-60, 57, lambda e: ri(e) + .06, lambda e: ro(e) - .07, 40), D, Z, -.19, .19, P0), 'gun', bl=.008, bh=.014)
    for e0, e1, n in ((-56, -36, 8), (-34.6, -13, 9), (-11.6, 11.6, 10), (13, 34.6, 9), (36, 53, 8)):
        for s in (-1, 1):
            a, b = sorted((s * .185, s * .255)); ck = part(bm_prism(band(e0, e1, lambda e: ri(e) + .015, lambda e: ro(e) - .02, n), D, Z, a, b, P0), 'paint', bl=.008, bh=.016); N = D.cross(Z) * s; m = (e0 + e1) / 2
            for e in (e0 + 1.6, e1 - 1.6):
                for r in (ri(e) + .075, ro(e) - .085): q = pol(e, r); bolt(P0 + D * q[0] + Z * q[1] + N * .255, N, .015)
            rm = (ri(m) + ro(m)) / 2; q = pol(m, rm); U = (Z * math.cos(D2R(m)) - D * math.sin(D2R(m))); h = (ro(m) - ri(m)) - .20
            if abs(m) > 5: groove_rect(ck, P0 + D * q[0] + Z * q[1] + N * .255, N, U, (e1 - e0) * D2R(rm) - .30, h, .009, .007)
            else: louvre(ck, P0 + D * q[0] + Z * q[1] + N * .255, N, U, .50, h - .04, 7, .035)
    for i in range(40):                                                                # spine fins
        e = -47 + i * 2.42; q = pol(e, ro(e) - .02); R_ = D * math.cos(D2R(e)) + Z * math.sin(D2R(e)); part(bm_box(P0 + D * q[0] + Z * q[1], (.17, .335, .018), R_, T), 'gun', bl=0, bh=.003)
    for s in (-.11, .11): rod([P0 + D * pol(e, ro(e) + .025)[0] + Z * pol(e, ro(e) + .025)[1] + T * s for e in range(-50, 51, 4)], .021, 'copper')
    for k in (-1, 0, 1): part(bm_prism(band(-50, 48, lambda e: 2.055, lambda e: 2.085, 36), D, Z, k * .085 - .030, k * .085 + .030, P0), 'busbar', bl=.003, bh=.005)
    for e in (-44, -30, -16, 16, 30, 44): q = pol(e, 2.085); R_ = D * math.cos(D2R(e)) + Z * math.sin(D2R(e)); part(bm_box(P0 + D * q[0] + Z * q[1], (.13, .32, .07), R_, T), 'insul', bl=.004, bh=.008); [cap(P0 + R_ * 2.02 + T * w, -R_, .012, .010) for w in (-.128, .128)]
    solen(D, 1.74, .16, .190, .200, .05); part(cyl(P0, D, .248, 2.06, 2.13, 40), 'steel', bl=.006, bh=.012); bolt_circle(P0 + D * 2.06, -D, .228, 10, .009)
    # head clamp on the crown wheel, foot in the base casting
    q = D * 1.66 + Z * 2.02; part(bm_box(q, (.44, .60, .34), D, T), 'gun', bl=.008, bh=.016)
    for s in (-1, 1): [cap(q + T * s * .30 + D * u + Z * w, T * s, .020, .020, 'gun') for u in (-.15, .15) for w in (-.11, .11)]
    q = D * 1.62 + Z * -1.82; part(bm_box(q, (.72, .66, .34), D, T), 'gun', bl=.008, bh=.018); [cap(q + D * u + T * s * .27 + Z * .17, Z, .024, .026, 'gun') for u in (-.28, .28) for s in (-1, 1)]

def base():
    wheel(False); part(cyl((0, 0, 0), Z, 2.10, -2.42, -2.13, 96), 'gun', bl=.008, bh=.014); part(cyl((0, 0, 0), Z, 1.30, -2.14, -2.09, 72, .40), 'paint2', bl=.004, bh=.008); part(cyl((0, 0, 0), Z, .46, -2.13, -1.86, 48), 'gun', bl=.006, bh=.012)
    for i in range(12): D = caz(i * 30 + 15); part(bm_box(D * 1.58 + Z * -2.08, (.34, .10, .12), D, Z.cross(D)), 'steel', bl=.005, bh=.010)      # wheel feet
    ref = caz(0)
    for i in range(24):                                                                # radial cooler all round under the wheel
        for j in range(5): D = caz(i * 15 + 2.2 + j * 2.65); part(bm_box(D * 2.03 + Z * -2.13, (.26, .016, .46), D, Z.cross(D)), 'gun', bl=0, bh=.003)
    for z_ in (-1.99, -2.13, -2.27): part(cyl((0, 0, 0), Z, 2.075, z_ - .017, z_ + .017, 96, 2.035), 'copper', bl=0, bh=.006)
    for a, h in ((0, 21), (90, 21), (180, 21), (270, 21)):                             # painted skirts on the four sides, corners on castings
        for z0, z1 in ((-2.44, -2.34), (-1.925, -1.83)):
            p = part(bm_lathe([(z0, 2.02), (z1, 2.02), (z1, 2.20), (z0, 2.20)], Z, (0, 0, 0), 14, D2R(a - 27), D2R(a + 27), ref), 'paint', bl=.006, bh=.012); [bolt(caz(a + q) * 2.20 + Z * (z0 + z1) / 2, caz(a + q), .013) for q in (-24, -8, 8, 24)]
        for q in (-26, 0, 26): D = caz(a + q); part(bm_box(D * 2.155 + Z * -2.13, (.07, .07, .50), D, Z.cross(D)), 'paint', bl=.006, bh=.012)
        D = caz(a); T = Z.cross(D); lamp(D * 2.20 + Z * -1.876, D, T, .26, .020, STATUS)
        if a in (0, 180): part(bm_box(D * 2.19 + Z * -2.13, (.09, .74, .36), D, T), 'gun', bl=.006, bh=.012); text('SFG-50', D * 2.235 + Z * -2.13, D, T, .13, 'marklt')
        if a != 90: f = part(bm_box(D * 2.35 + Z * -2.455, (.30, .90, .09), D, T), 'steel', bl=.005, bh=.010); part(bm_box(D * 2.28 + Z * -2.40, (.24, .74, .07), D, T), 'gun', bl=.005, bh=.010)
    for sx in (-1, 1):
        for sy in (-1, 1):
            D = Vector((sx, sy, 0)).normalized(); T = Z.cross(D); arm_ = (sx > 0) != (sy > 0)      # outrigger: tapered box beam, armour saddle, levelling foot on a corner pad
            part(bm_box((sx * 2.19, sy * 2.19, -2.475), (.60, .60, .05)), 'steel', bl=.005, bh=.010); pr = [(1.70, -2.42), (3.255, -2.42), (3.255, -2.28), (3.02, -2.10), (2.42, -1.93 if not arm_ else -1.88), (1.70, -1.90)]
            part(carved(bm_prism(pr, D, Z, -.27, .27), bm_prism([(2.30, -2.33), (2.92, -2.33), (2.92, -2.17), (2.44, -2.04), (2.30, -2.04)], D, Z, -.5, .5)), 'gun', bl=.008, bh=.016)
            ft = part(carved(xyp([(sx * x, sy * y) for x, y in ((1.90, 1.90), (2.5, 1.90), (2.5, 2.36), (2.36, 2.5), (1.90, 2.5))][::sx * sy], -2.455, -2.12), bm_box((sx * 2.52, sy * 2.52, -2.10), (.30, 1.2, .22), (D * .75 - Z * .66).normalized(), T)), 'paint', bl=.008, bh=.018)
            for s in (-1, 1):
                rod([D * 2.34 + T * s * .20 + Z * -2.30, D * 2.90 + T * s * .20 + Z * -2.22], .030, 'copper', 10)
            cv = part(bm_prism([(2.36, -1.915), (2.44, -1.875), (3.02, -2.045), (3.24, -2.19), (3.24, -2.25), (3.02, -2.115), (2.44, -1.945)][::-1], D, Z, -.22, .22), 'paint', bl=.006, bh=.012); nv = (Z * .96 + D * .28).normalized()
            for u in (2.52, 2.94): [bolt(D * u + T * s * .17 + Z * (-1.875 - (u - 2.44) * .293), nv, .014) for s in (-1, 1)]
            part(cyl((sx * 2.19, sy * 2.19, 0), Z, .10, -2.14, -2.03, 6), 'steel', bl=.005, bh=.010); part(cyl((sx * 2.19, sy * 2.19, 0), Z, .055, -2.05, -1.98, 20), 'gun', bl=.004, bh=.008)
            hd = part(bm_box(D * 2.02 + Z * -1.865, (.56, .50, .07), D, T), 'paint', bl=.006, bh=.012) if not arm_ else None
            if (sx > 0) == (sy > 0):                                                   # the two free corners carry the coolant pumps
                q = D * 2.12 + Z * -1.70; part(cyl(q, T, .125, -.26, .16, 32), 'paint', bl=.008, bh=.016); part(cyl(q, T, .14, .15, .20, 32), 'steel', bl=.004, bh=.008); part(cyl(q, T, .11, .19, .32, 28), 'gun', bl=.005, bh=.010); part(bm_box(q - Z * .11, (.26, .40, .10), D, T), 'gun', bl=.005, bh=.008)
                for j in range(9): extra(cyl(q, T, .134, -.22 + j * .035, -.208 + j * .035, 32, .12), 'gun', .002)
                for s in (-1, 1): hose([q + T * s * .20 + Z * .08, q + T * s * .34 + Z * .06 - D * .06, D * 1.92 + T * s * .50 + Z * -1.80, D * 1.76 + T * s * .60 + Z * -1.98], .034)
    part(bm_box((2.30, 0, -2.10), (.30, .72, .66)), 'gun', bl=.008, bh=.014); hatch((2.488, 0, -2.06), 1.0)
    part(bm_box((2.38, 0, -2.44), (.22, .80, .12)), 'steel', bl=.005, bh=.010)
    for s in (-1, 1): lamp((2.4505, s * .315, -2.06), X, Z, .30, .018, STATUS)

base(); crown(); arm(45); arm(225)
g = 'ring1'; rotor(g, Y, X, R1, (0, 90, 180, 270), 13.5, 2, RING_GLOW[1])
for D in (Z, -Z): hub(g, Y, D, R1, .34, .03, out=.02); pin(g, D, .055, 1.51, 1.66)
for D in (X, -X): hub(g, Y, D, R1, .30, .03, out=.02); part(cyl(Vector((OFF[g], 0, ZC)), D, .105, 1.283, 1.335, 32, .057), 'chrome', g, bl=.003, bh=.006)
g = 'ring2'; cage(g, Y, X, R2, (0, 90, 180, 270), 12.5, RING_GLOW[2])
for D in (X, -X): hub(g, Y, D, R2, .26, .03, out=.012); pin(g, D, .040, 1.26, 1.325)
A3 = Vector((math.cos(D2R(90)), 0, 1)).normalized()
for D in (Z, -Z): hub(g, Y, D, R2, .24, .03, out=.012); part(cyl(Vector((OFF[g], 0, ZC)), D, .085, 1.098, 1.145, 28, .045), 'chrome', g, bl=.003, bh=.005)
g = 'ring3'; cage(g, X, Z, R3, (0, 90, 180, 270), 10, RING_GLOW[3], 1); cage(g, Z, X, dict(R3, d=.10), (0, 90, 180, 270), 10, RING_GLOW[3], 1)
for D in (Z, -Z): hub(g, X, D, dict(R3, d=.13), .20, .022, out=.010); pin(g, D, .030, 1.075, 1.135)
for D in (Y, -Y): hub(g, X, D, dict(R3, d=.13), .17, .022, out=.010)
finish([('ring1', (0, 0, 1), None), ('ring2', (1, 0, 0), 'ring1'), ('ring3', (0, 0, 1), 'ring2')], dict(rb=.965, kind=1), 'Gravitational Nexus')
