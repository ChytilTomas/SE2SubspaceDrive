# 5 m concept C, Advanced Containment ("Seam"): one continuous copper coil that follows a tennis-ball seam round the chamber (the baseball coil of magnetic mirror
# machines: a real minimum-field trap). A hollow slewing bearing at the back turns six claws that hold the singularity like an open flower.
import os, sys, math
HERE = os.path.dirname(os.path.abspath(__file__)); PROP = 'C'
exec(open(os.path.join(HERE, 'kit5.py'), encoding='utf-8').read())
RS, BQ, NS = 2.28, .80, 1440; R2 = dict(R=1.315, w=.11, d=.17)
def seam(t):
    """Closed curve on a sphere: near points above and below the opening in front, left and right of it at the back."""
    c = 1 - BQ; x, y, z = BQ * math.cos(t) + c * math.cos(3 * t), BQ * math.sin(t) - c * math.sin(3 * t), 2 * math.sqrt(BQ * c) * math.sin(2 * t); return Vector(((y - x) / math.sqrt(2), -z, (x + y) / math.sqrt(2)))
_P = [seam(TAU * i / NS) for i in range(NS + 1)]; _L = [0.0]
for a, b in zip(_P, _P[1:]): _L.append(_L[-1] + (b - a).length * RS)
LEN = _L[-1]
def frame_at(s):
    s %= LEN; import bisect; i = min(max(bisect.bisect(_L, s) - 1, 0), NS - 1); k = (s - _L[i]) / (_L[i + 1] - _L[i]); N = _P[i].lerp(_P[i + 1], k).normalized(); T = (_P[(i + 2) % NS] - _P[i - 1]).normalized(); T = (T - N * T.dot(N)).normalized(); return P0 + N * RS, T.cross(N), N, T
def near(p):      # arc length of the curve point closest to a direction
    p = Vector(p).normalized(); return _L[max(range(NS), key=lambda i: _P[i].dot(p))]
def sweep(prof, s0, s1, n, mat, closed=False, high=1, **k):      # high: finer bake copy, for swept parts that carry grooves
    f = lambda m: outline_loft([(O, B, N, prof) for O, B, N, _ in (frame_at(s0 + (s1 - s0) * i / m) for i in range(m if closed else m + 1))], closed)
    p = part(f(n), mat, **k)
    if high > 1:
        tone = p.hi.data.attributes['tdev'].data[0].value if 'tdev' in p.hi.data.attributes else None; bm = f(n * high); bm.normal_update(); bm.to_mesh(p.hi.data); bm.free()
        if tone is not None: td = p.hi.data.attributes.get('tdev') or p.hi.data.attributes.new('tdev', 'FLOAT', 'FACE'); td.data.foreach_set('value', [tone] * len(p.hi.data.polygons))
    return p
KEEP = {'front_top': near((0, -.8, .6)), 'front_bot': near((0, -.8, -.6)), 'back_r': near((.6, .8, 0)), 'back_l': near((-.6, .8, 0)), 'tr': near((1, 0, 1)), 'tl': near((-1, 0, 1)), 'br': near((1, 0, -1)), 'bl': near((-1, 0, -1))}

def coil():
    sweep([(-.197, -.177), (.197, -.177), (.197, .085), (-.197, .085)], 0, LEN, 160, 'insul', True, bl=0, bh=0); unlow(None)
    q_ = lambda s, v: (s * .2030, v); fr_ = [frame_at(LEN * i / 160) for i in range(160)]; j_ = lambda v: (v + .142) / .0425 + .5      # game surface: three sides of the bundle, one crest of the tiling texture per strand
    tiled([(O, B, N, [q_(1, .080), q_(-1, .080), q_(-1, -.1825), q_(1, -.1825)]) for O, B, N, _ in fr_], [LEN * i / 160 for i in range(161)], .0425, strands=[None, (j_(.080), j_(-.1825)), ((-.2030 + .1525) / .0436 + .5, (.2030 + .1525) / .0436 + .5), (j_(-.1825), j_(.080))], closed=True)
    spots = [(s * .186, -.142 + j * .0425) for s in (-1, 1) for j in range(6)] + [(-.1525 + j * .0436, -.166) for j in range(8)]
    F = [frame_at(LEN * i / 480) for i in range(480)]
    for u, v in spots: extra(outline_loft([(O + B * u + N * v, B, N, [(.0205 * math.cos(TAU * k / 8), .0205 * math.sin(TAU * k / 8)) for k in range(8)]) for O, B, N, _ in F], True), 'copper', 0)      # strands run the whole seam
    sweep([(-.245, .072), (.245, .072), (.245, .150), (.205, .190), (-.205, .190), (-.245, .150)], 0, LEN, 160, 'gun', True, bl=0, bh=0); unlow(None)      # strongback
    sb = [(-.245, .072), (.245, .072), (.245, .150), (.205, .190), (-.205, .190), (-.245, .150)]; per = [0]; [per.append(per[-1] + math.dist(p, q)) for p, q in zip(sb, sb[1:] + sb[:1])]
    tiled([(O, B, N, sb) for O, B, N, _ in fr_], [LEN * i / 160 for i in range(161)], 1 / TILE_TURNS, 'GenGunmetal', [(a * TILE_TURNS, b * TILE_TURNS) for a, b in zip(per, per[1:])], True)
    n = 40
    for i in range(n):                                                                 # clamps: forged frames, bolted through the strongback; bindings between them
        s = LEN * (i + .5) / n; O, B, N, T = frame_at(s); w = .034; pr = [(-.236, -.180), (-.206, -.210), (.206, -.210), (.236, -.180), (.262, .06), (.262, .165), (-.262, .165), (-.262, .06)]
        sweep(pr, s - w, s + w, 1, 'gun', bl=.005, bh=.010)
        for q in (-1, 1): cap(O + B * q * .262 + N * .115, B * q, .015, .016); cap(O + B * q * .245 + N * -.13, (B * q - N * .12).normalized(), .010, .010)
        extra(bm_box(O - N * .211, (.30, .040, .006), B, T), 'steel', .002)
        if i % 4 == 1: [emit(bm_box(O + B * q * .2505 + N * -.03, (.09, .012, .008), N, T), STATUS) for q in (-1, 1)]
        sweep([(-.214, -.192), (.214, -.192), (.214, .08), (-.214, .08)], s + LEN / n / 2 - .014, s + LEN / n / 2 + .014, 1, 'insul', bl=0, bh=.004)
    m = 20; hold = [KEEP[k] for k in KEEP]
    for i in range(m):                                                                 # painted armour rides on the strongback, split at every second clamp and at the mountings
        s0, s1 = LEN * i / m + .045, LEN * (i + 1) / m - .045; mid = (s0 + s1) / 2
        if min(abs((mid - h + LEN / 2) % LEN - LEN / 2) for h in hold) < .30: continue
        p = sweep([(-.225, .170), (.225, .170), (.225, .215), (.170, .262), (-.170, .262), (-.225, .215)], s0, s1, 7, 'paint', high=6, bl=.006, bh=.014)
        for q in (s0 + .06, s1 - .06):
            O, B, N, T = frame_at(q); [bolt(O + N * .262 + B * u, N, .014) for u in (-.115, .115)]
        O, B, N, T = frame_at(mid)
        for u in (-.075, .075): p.cut(outline_loft([(O_, B_, N_, [(u - .005, .254), (u + .005, .254), (u + .005, .30), (u - .005, .30)]) for O_, B_, N_, _ in (frame_at(mid - .22 + .44 * k / 6) for k in range(7))]))
        for q in (-.22, .22): O, B, N, T = frame_at(mid + q); p.cut(bm_box(O + N * .262, (.16, .010, .016), B, T))

def saddle(key, poly, U, V, half, mat='gun', cheek=True):
    """Mounting block grown from the frame to the coil: casting, armoured cheeks, keeper straps over the winding."""
    s = KEEP[key]; O, B, N, T = frame_at(s); W = Vector(U).cross(Vector(V)); part(bm_prism(poly, U, V, -half, half), mat, bl=.008, bh=.018)
    part(outline_loft([(O_, B_, N_, [(-.294, .10), (.294, .10), (.294, .294), (-.294, .294)]) for O_, B_, N_, _ in (frame_at(s + q) for q in (-.26, -.13, 0, .13, .26))]), 'steel', bl=.006, bh=.012)
    for q in (-.19, .19):
        sweep([(-.275, -.205), (-.240, -.240), (.240, -.240), (.275, -.205), (.300, .06), (.300, .30), (-.300, .30), (-.300, .06)], s + q - .045, s + q + .045, 1, 'steel', bl=.006, bh=.012); O_, B_, N_, _ = frame_at(s + q)
        for e in (-1, 1): [cap(O_ + B_ * e * .300 + N_ * v, B_ * e, .020, .022, 'gun') for v in (.12, .22)]

def supports():
    # front pedestal under the lower near point
    pl = [(-2.42, -2.20), (-1.36, -2.20), (-2.00, -1.24), (-2.22, -1.16), (-2.42, -1.36)]; saddle('front_bot', pl, Y, Z, .27)
    for s in (-1, 1):
        ck = part(yzp([(-2.40, -2.12), (-1.56, -2.12), (-1.78, -1.74), (-2.10, -1.33), (-2.24, -1.28), (-2.40, -1.42)], *sorted((s * .265, s * .335))), 'paint', bl=.008, bh=.016); groove_rect(ck, (s * .335, -2.10, -1.80), X * s, Y, .36, .34, .009, .007)
        for y, z in ((-2.32, -2.04), (-1.70, -2.04), (-2.32, -1.46), (-2.16, -1.36)): bolt((s * .335, y, z), X * s, .015)
    fp = part(bm_box((0, -2.425, -1.80), (.46, .05, .66)), 'paint', bl=.006, bh=.014); lamp((0, -2.45, -1.60), -Y, X, .26, .020, STATUS); text('SFG-50', (0, -2.45, -1.74), -Y, X, .10); bolts4((0, -2.45, -1.80), -Y, X, .46, .66, .05, .014)
    for sx in (-1, 1):                                                                 # side mountings under the lower crossings; the right one carries the terminal
        m = (lambda p: p) if sx > 0 else mirror_x; k = 'br' if sx > 0 else 'bl'
        saddle(k, m([(1.16, -2.20), (2.38, -2.20), (2.38, -1.52), (2.10, -1.24), (1.92, -1.42), (1.58, -1.76)]), X, Z, .30)
        for s in (-1, 1):
            ck = part(xzp(m([(1.36, -2.12), (2.36, -2.12), (2.36, -1.56), (2.12, -1.33), (1.60, -1.86)]), *ys(s, .295, .365)), 'paint', bl=.008, bh=.016); groove_rect(ck, (sx * 2.02, s * .365, -1.88), Y * s, X, .44, .24, .009, .007)
            for x, z in ((1.50, -2.04), (2.28, -2.04), (2.28, -1.62), (2.12, -1.44)): bolt((sx * x, s * .365, z), Y * s, .015)
        part(bm_box((sx * 2.405, 0, -1.88), (.09, .62, .60)), 'gun', bl=.006, bh=.012)
        if sx > 0: hatch((2.488, 0, -1.88), 1.0)
        else: q = part(bm_box((-2.465, 0, -1.88), (.05, .46, .46)), 'paint', bl=.006, bh=.012); louvre(q, (-2.49, 0, -1.88), -X, Y, .32, .30, 7, .03); bolts4((-2.49, 0, -1.88), -X, Y, .46, .46, .04, .012)
        # rear pylon: box column, armour in three lengths, full-height radiator on its back, brackets to the seam
        part(bm_box((sx * 1.64, 2.17, -.06), (.52, .30, 4.36)), 'gun', bl=.008, bh=.016)
        for z0, z1 in ((-2.02, -.98), (-.92, .30), (.36, 1.60)):
            zc, h = (z0 + z1) / 2, z1 - z0; a = part(bm_prism([(sx * x, y) for x, y in ((1.90, 1.99), (1.98, 2.07), (1.98, 2.30), (1.90, 2.30))][::sx], X, Y, z0, z1), 'paint', bl=.008, bh=.016); groove_rect(a, (sx * 1.98, 2.185, zc), X * sx, Z, h - .30, .11, .008, .006); [bolt((sx * 1.98, 2.185, z), X * sx, .015) for z in (z0 + .08, z1 - .08)]
            b = part(bm_box((sx * 1.72, 2.005, zc), (.33, .06, h)), 'paint', bl=.008, bh=.016); [bolt((sx * (1.72 + u), 1.975, z), -Y, .014) for u in (-.11, .11) for z in (z0 + .08, z1 - .08)]; well(b, (sx * 1.72, 1.975, zc), -Y, X, .14, h - .34, .035); extra(bm_box((sx * 1.72, 2.004, zc), (.14, .006, h - .34)), 'dark', 0)
        plates([(1.36, 2.30), (1.93, 2.30), (1.93, 2.46), (1.36, 2.46)] if sx > 0 else [(-1.93, 2.30), (-1.36, 2.30), (-1.36, 2.46), (-1.93, 2.46)], X, Y, [Vector((0, 0, -1.92 + i * .052)) for i in range(69)], .016)
        for x in (1.46, 1.83): rod([(sx * x, 2.40, -1.98), (sx * x, 2.40, 1.68)], .026, 'copper')
        for z in (-2.00, -.12, 1.70): part(bm_box((sx * 1.645, 2.385, z), (.62, .19, .075)), 'paint', bl=.006, bh=.012)
        for z in (-.82, 0, .82):                                                       # seam brackets
            s = near((sx * .62, .80, z / RS * 1.0)); O, B, N, T = frame_at(s); q = O + N * .24; tgt = Vector((sx * 1.60, 2.10, ZC + z)); d = tgt - q; L = d.length; d.normalize(); w = d.cross(Z).normalized()
            part(bm_box(q + d * L / 2, (L + .12, .24, .20), d, w), 'gun', bl=.006, bh=.012); sweep([(-.290, .05), (.290, .05), (.290, .285), (-.290, .285)], s - .09, s + .09, 1, 'steel', bl=.006, bh=.012); [cap(O + B * e * .29 + N * .20 + T * v, B * e, .017, .018, 'gun') for e in (-1, 1) for v in (-.05, .05)]
        for j in range(3): rod(bez([(sx * (1.315 - j * .055), 2.255, -2.10), (sx * (1.315 - j * .055), 2.255, -.95), (sx * (1.315 - j * .055), 2.255, .70), (sx * (1.330 - j * .055), 2.24, 1.70), (sx * (1.34 - j * .055), 2.24, 2.14)], 6), .021, 'busbar', 10)      # main feed up the pylon
        for z in (-1.60, -.60, .40, 1.40): part(bm_box((sx * 1.27, 2.255, z), (.24, .10, .085)), 'insul', bl=.004, bh=.008)

def top():
    o = [(1.90, 2.44), (1.90, -.06), (.52, -2.20), (-.52, -2.20), (-1.90, -.06), (-1.90, 2.44)]; i_ = [(-1.48, 2.10), (-1.48, .06), (-.30, -1.78), (.30, -1.78), (1.48, .06), (1.48, 2.10)]      # yoke: two booms from the pylons meeting over the front
    half = [(1.90, 2.44), (0, 2.44), (0, 2.10), (1.48, 2.10), (1.48, .06), (.30, -1.78), (0, -1.78), (0, -2.20), (.52, -2.20), (1.90, -.06)]
    for sx in (-1, 1): part(xyp(half[::-1] if sx > 0 else mirror_x(half[::-1]), 2.115, 2.33), 'gun', bl=.008, bh=.016)
    for sx in (-1, 1):
        def strip(a, b, w, z0, z1, mat, **k): a, b = Vector((sx * a[0], a[1], 0)), Vector((sx * b[0], b[1], 0)); d = (b - a).normalized(); return part(bm_box((a + b) / 2 + Z * (z0 + z1) / 2, ((b - a).length, w, z1 - z0), d, Z.cross(d)), mat, **k), (a + b) / 2, d, (b - a).length
        for a, b in (((1.69, 2.04), (1.69, 1.10)), ((1.69, 1.04), (1.69, .16)), ((1.60, -.18), (1.10, -.96)), ((1.065, -1.015), (.565, -1.795))):
            p, c, d, L = strip(a, b, .36, 2.32, 2.41, 'paint', bl=.008, bh=.018); lv = c + Z * 2.41; louvre(p, lv, Z, d, L - .42, .18, 6, .04); bolts4(lv, Z, d, L, .36, .055, .015)
            for s in (-1, 1): v = Z.cross(d); e = .0205 if s * sx < 0 and a[0] < 1.65 else 0; sd = part(bm_box(c + v * s * (.200 + e) + Z * 2.24, (L - .04, .035, .16), d, v), 'paint', bl=.005, bh=.010); [bolt(c + v * s * (.2175 + e) + d * q * (L / 2 - .09) + Z * 2.24, v * s, .012) for q in (-1, 1)]
        for x, y in ((1.69, 2.22), (1.69, .0)): part(cyl((sx * x, y, 0), Z, .10, 2.32, 2.5, 28), 'steel', bl=.005, bh=.012); part(cyl((sx * x, y, 0), Z, .15, 2.32, 2.36, 28), 'gun', bl=.005, bh=.010)
        # hangers to the upper crossings
        saddle('tr' if sx > 0 else 'tl', [(1.50, 2.16), (2.06, 2.16), (2.10, 1.96), (2.02, 1.74), (1.55, 2.02)] if sx > 0 else mirror_x([(1.50, 2.16), (2.06, 2.16), (2.10, 1.96), (2.02, 1.74), (1.55, 2.02)]), X, Z, .26)
    saddle('front_top', [(-2.20, 2.16), (-1.74, 2.16), (-1.72, 1.90), (-2.12, 1.50), (-2.26, 1.66)], Y, Z, .26)
    n_ = part(bm_box((0, -2.02, 2.375), (.84, .42, .11)), 'paint', bl=.008, bh=.018); bolts4((0, -2.02, 2.43), Z, X, .84, .42, .06, .015); part(cyl((0, -2.02, 0), Z, .10, 2.42, 2.5, 28), 'steel', bl=.005, bh=.012)
    f = part(bm_box((0, -2.215, 2.225), (.92, .05, .20)), 'paint', bl=.006, bh=.012); lamp((0, -2.24, 2.225), -Y, X, .30, .020, STATUS); [bolt((x, -2.24, 2.225), -Y, .014) for x in (-.40, .40)]
    for sx in (-1, 1):                                                                 # yoke-to-pylon joints: cast knee under each boom, bolted foot plate, collar round the pylon head, shear plate across the joint
        kn = part(bm_prism([(2.05, 1.63), (2.05, 2.105), (1.30, 2.105), (1.30, 2.045), (1.91, 1.63)], Y, Z, *sorted((sx * 1.565, sx * 1.815))), 'gun', bl=.008, bh=.016)
        well(kn, (sx * 1.69, 1.605, 1.8375), Vector((0, -.5625, -.8268)), X, .13, .26, .025)
        part(bm_box((sx * 1.69, 1.66, 2.104), (.38, .80, .034)), 'steel', bl=.005, bh=.010); [cap(Vector((sx * 1.69 + u, y, 2.087)), -Z, .017, .018, 'gun') for u in (-.155, .155) for y in (1.32, 1.52, 1.72, 1.92)]
        part(bm_box((sx * 1.64, 2.17, 1.855), (.590, .370, .110)), 'steel', bl=.006, bh=.012); [cap(Vector((sx * 1.935, y, 1.855)), X * sx, .018, .020, 'gun') for y in (2.05, 2.17, 2.29)]; [cap(Vector((sx * x, 2.355, 1.855)), Y, .015, .016, 'gun') for x in (1.46, 1.64, 1.82)]
        sh = part(bm_box((sx * 1.916, 2.185, 2.112), (.036, .250, .390)), 'paint', bl=.006, bh=.012); [bolt((sx * 1.934, y, z), X * sx, .015) for y in (2.095, 2.275) for z in (1.955, 2.075, 2.165, 2.270)]
    rb = part(bm_box((0, 2.27, 2.37), (2.90, .30, .10)), 'paint', bl=.008, bh=.016); [louvre(rb, (x, 2.27, 2.42), Z, X, .70, .16, 4, .04) for x in (-.95, 0, .95)]
    for x in (-1.20, 1.20): part(bm_box((x, 2.20, 2.10), (.36, .22, .14)), 'insul', bl=.006, bh=.012)      # bus glands

def drive():
    """Hollow slewing bearing: fixed outer race on four arms between the pylons, two finned motors; you look through it from behind."""
    L = lambda pr, mat, **k: part(bm_lathe(pr, Y, P0, 72, ref=X), mat, **k)
    L([(1.60, .885), (1.60, 1.02), (1.66, 1.05), (1.80, 1.05), (1.80, .885)], 'gun', bl=.006, bh=.012); L(box_prof(1.565, 1.605, .885, .985), 'steel', bl=.004, bh=.008); L([(1.80, .80), (1.80, 1.035), (1.905, 1.035), (1.935, 1.005), (1.935, .80)], 'paint', bl=.006, bh=.014)
    bolt_circle(P0 + Y * 1.935, Y, .95, 24, .013); bolt_circle(P0 + Y * 1.565, -Y, .935, 24, .009); emit(bm_lathe(box_prof(1.932, 1.938, .845, .860), Y, P0, 72, ref=X), STATUS)
    for sx in (-1, 1):
        for sz in (-1, 1):
            a, b = Vector((sx * .84, 1.86, ZC + sz * .55)), Vector((sx * 1.50, 2.16, ZC + sz * .86)); d = (b - a).normalized(); w = d.cross(Z).normalized(); part(bm_box((a + b) / 2, ((b - a).length + .10, .13, .20), d, w), 'gun', bl=.006, bh=.014)
            part(cyl(b - d * .04, Z, .075, -.13, .13, 20), 'steel', bl=.004, bh=.008)
    for sz in (-1, 1):                                                                 # slewing drives
        c = Vector((0, 0, ZC + sz * 1.115)); part(cyl(c, Y, .205, 1.68, 1.90, 36), 'gun', bl=.006, bh=.012); part(cyl(c, Y, .165, 1.89, 2.26, 32), 'paint', bl=.006, bh=.012)
        for j in range(8): extra(cyl(c, Y, .176, 1.93 + j * .036, 1.944 + j * .036, 40, .15), 'gun', .002)
        part(cyl(c, Y, .185, 2.25, 2.31, 32), 'steel', bl=.005, bh=.010); part(cyl(c, Y, .13, 2.30, 2.38, 28), 'gun', bl=.006, bh=.012); part(bm_box(c + Vector((0, 2.05, sz * .185)), (.16, .20, .09)), 'insul', bl=.005, bh=.010)
        s = 1 if sz > 0 else -1; hose([c + Vector((.05, 2.05, sz * .22)), c + Vector((.35, 2.10, sz * .32)), c + Vector((.85, 2.16, sz * .26)), Vector((1.40, 2.17, ZC + sz * 1.30))], .030)

def platform():
    part(bm_box((0, 0, -2.29), (4.77, 4.77, .26)), 'gun', bl=.008, bh=.014)
    for sx in (-1, 1):
        for sy in (-1, 1): corner(sx, sy, .74, -1.94, .28, .20)
        for sy in (-1, 1):                                                             # side coolers between the castings and the mountings
            y0, y1 = .46, 1.70; ym = sy * (y0 + y1) / 2; plates([(1.96, -2.17), (2.40, -2.17), (2.40, -1.88), (2.32, -1.80), (1.96, -1.80)] if sx > 0 else mirror_x([(1.96, -2.17), (2.40, -2.17), (2.40, -1.88), (2.32, -1.80), (1.96, -1.80)]), X, Z, [Vector((0, sy * (y0 + .05 + i * .0455), 0)) for i in range(26)], .015)
            r_ = part(xzp([(2.30, -1.80), (2.40, -1.88), (2.46, -1.88), (2.46, -1.80), (2.36, -1.74), (1.94, -1.74), (1.94, -1.80)] if sx > 0 else mirror_x([(2.30, -1.80), (2.40, -1.88), (2.46, -1.88), (2.46, -1.80), (2.36, -1.74), (1.94, -1.74), (1.94, -1.80)]), *ys(sy, y0, y1)), 'paint', bl=.006, bh=.012); well(r_, (sx * 2.15, ym, -1.74), Z, Y, .96, .26, .05)
            for i in range(9): extra(bm_box((sx * 2.15, ym - .44 + i * .11, -1.77), (.26, .016, .036)), 'gun', .003)
            sk = part(bm_box((sx * 2.40, ym, -2.30), (.12, 1.24, .22)), 'paint', bl=.008, bh=.014); bolts4((sx * 2.46, ym, -2.30), X * sx, Y, 1.24, .22, .045, .012)
            for z in (-1.92, -2.06): rod([(sx * 2.10, sy * .42, z), (sx * 2.10, sy * 1.76, z)], .026, 'copper')
        dk = part(bm_box((sx * .98, -1.40, -2.150), (1.02, 1.30, .035)), 'paint2', bl=.004, bh=.008); louvre(dk, (sx * .98, -1.40, -2.1325), Z, X, .74, .94, 10, .028); bolts4((sx * .98, -1.40, -2.1325), Z, X, 1.02, 1.30, .06, .013)
        part(bm_box((sx * .98, -2.40, -2.29), (1.04, .14, .28)), 'paint', bl=.008, bh=.014); bolts4((sx * .98, -2.47, -2.29), -Y, X, 1.04, .28, .05, .013)
        hose([(sx * .30, -1.70, -2.02), (sx * .50, -1.55, -2.00), (sx * .72, -1.10, -2.05), (sx * 1.20, -.62, -2.06), (sx * 1.88, -.62, -2.02)], .040)
    part(cyl((0, 0, 0), Z, .98, -2.17, -2.10, 56, .62), 'gun', bl=.006, bh=.012); part(cyl((0, 0, 0), Z, .62, -2.17, -2.125, 48), 'paint2', bl=.004, bh=.008); bolt_circle((0, 0, -2.10), Z, .80, 16, .015)      # sump cover
    db = part(bm_box((0, 2.24, -2.06), (2.20, .36, .24)), 'gun', bl=.008, bh=.014); [louvre(db, (x, 2.42, -2.06), Y, X, .60, .14, 4, .035) for x in (-.72, 0, .72)]; part(bm_box((0, 2.42, -2.30), (3.20, .10, .22)), 'paint', bl=.008, bh=.014)
    dk = part(bm_box((0, 1.44, -2.150), (2.30, .96, .035)), 'paint2', bl=.004, bh=.008); bolts4((0, 1.44, -2.1325), Z, X, 2.30, .96, .06, .014)      # rear deck: three-phase transformer that feeds the seam
    for z in (-2.055, -1.555): part(bm_box((0, 1.44, z), (1.86, .24, .15)), 'gun', bl=.006, bh=.010); [extra(bm_box((0, 1.44 + y, z), (1.862, .005, .152)), 'dark', 0) for y in (-.08, -.04, 0, .04, .08)]
    for i, x in enumerate((-.66, 0, .66)):
        O = Vector((x, 1.44, 0)); fn = lambda s, O=O: (O + Z * s, X, Y, .215, .205, .10); wound(fn, -1.955, -1.655, .030); collar(fn, -1.965, .022, .022); collar(fn, -1.645, .022, .022); part(bm_box(O + Z * -1.805, (.22, .22, .46)), 'gun', bl=0, bh=.004)
        for s in (-1, 1): part(bm_box(O + Y * s * .213 + Z * -1.805, (.05, .016, .315)), 'insul', bl=0, bh=.004)
        part(cyl(O + Vector((.12, 0, 0)), Z, .040, -1.50, -1.34, 20), 'insul', bl=0, bh=.006); [extra(cyl(O + Vector((.12, 0, 0)), Z, .056, -1.47 + k * .035, -1.458 + k * .035, 24), 'insul', .003) for k in range(4)]; part(cyl(O + Vector((.12, 0, 0)), Z, .016, -1.35, -1.305, 12), 'busbar', bl=0, bh=.003)
        hose([O + Vector((.12, .02, -1.32)), O + Vector((.12, .30, -1.40)), O + Vector((.10, .60, -1.70)), O + Vector((.08, .72, -1.96))], .024, 'copper', 8)
    for x in (-.88, .88): part(bm_box((x, 1.44, -1.805), (.09, .20, .64)), 'paint', bl=.006, bh=.012); [bolt((x, 1.34, z), -Y, .013) for z in (-2.03, -1.58)]
    for sx in (-1, 1): part(bm_box((sx * 1.24, 2.24, -2.00), (.30, .24, .24)), 'insul', bl=.006, bh=.012)

platform(); supports(); coil(); top(); drive()

# ---------------------------------------------------------------- rotor: hollow hub with six claws and a stiffening hoop; inner gimbal hoop between two claws
g = 'ring1'; C = Vector((OFF[g], 0, ZC)); LR = lambda pr, mat, **k: part(bm_lathe(pr, Y, C, 72, ref=X), mat, g, **k)
LR([(1.44, .665), (1.44, .845), (1.55, .865), (1.785, .865), (1.785, .72), (1.55, .665)], 'liner', bl=.005, bh=.012); LR([(1.62, .690), (1.62, .705), (1.955, .765), (1.955, .735)], 'gun', bl=0, bh=.004); LR(box_prof(1.425, 1.445, .69, .82), 'gun', bl=.004, bh=.006)
path = bez([(.79, 1.44, 0), (1.00, 1.30, 0), (1.32, .95, 0), (1.53, .38, 0), (1.555, -.22, 0), (1.43, -.80, 0)], 14); cl = [0]
for a, b in zip(path, path[1:]): cl.append(cl[-1] + (b - a).length)
def cp(u):
    s = u * cl[-1]; i = min(next((k for k in range(len(cl) - 1) if cl[k + 1] >= s), len(cl) - 2), len(cl) - 2); k = (s - cl[i]) / (cl[i + 1] - cl[i]); a, b = path[max(i - 1, 0)], path[min(i + 2, len(path) - 1)]; return path[i].lerp(path[i + 1], k), (b - a).normalized()
for q in range(6):
    D, S = polar(q * 60)
    def sec(u, D=D, S=S): (p, t) = cp(u); O = C + D * p[0] + Y * p[1]; T = (D * t[0] + Y * t[1]).normalized(); N = S.cross(T).normalized(); N = N if N.dot(O - C) > 0 else -N; return O, S, N, .175 - .115 * u ** 1.2, .078 - .036 * u, .02
    fl = lambda u0, u1, n, k, du, dv, dn: outline_loft([(O + N * dn, U, N, rsq(hu * k + du, hv + dv, r, 3)) for O, U, N, hu, hv, r in (sec(u0 + (u1 - u0) * i / n) for i in range(n + 1))])
    part(fl(0, 1, 22, 1, 0, 0, 0), 'gun', g, bl=0, bh=0)
    wound(sec, .13, .40, .026 / cl[-1], .34 * cl[-1], grp=g, low=5)
    for u in (.12, .41): collar(sec, u, .014, .016, 'insul', g)
    collar(sec, .265, .030, .024, 'steel', g, .006); collar(sec, .955, .070, .012, 'steel', g, .006)
    pt = part(fl(.45, .60, 5, .80, 0, -.055, .070), 'paint', g, bl=.004, bh=.012); part(fl(.67, .885, 6, .78, 0, -.045, .056), 'paint', g, bl=.004, bh=.012)
    for u in (.47, .58, .69, .865): O, U, N, hu, hv, r = sec(u); extra(cyl(O + N * (hv + .015), N, .013, 0, .009, 6), 'steel', .002)
    for sd in (-1, 1): extra(outline_loft([(O + U * sd * (hu + .001), N, U, [(-.014, -.002), (.014, -.002), (.014, .004), (-.014, .004)]) for O, U, N, hu, hv, r in (sec(.46 + .44 * i / 12) for i in range(13))]), 'copper', 0)
    O, U, N, hu, hv, r = sec(.955); T = U.cross(N); emit(bm_box(O + N * (hv + .013), (.070, .012, .005), U, T), RING_GLOW[1], g); emit(bm_box(O - N * (hv + .013), (.070, .012, .005), U, T), RING_GLOW[1], g)
    part(bm_box(C + D * .80 + Y * 1.47, (.18, .40, .14), D, S), 'steel', g, bl=.006, bh=.014); [extra(cyl(C + D * .80 + Y * 1.40 + S * w, -Y, .016, 0, .012, 6), 'gun', .002) for w in (-.17, .17)]
u0 = min(range(100), key=lambda k: abs(cp(k / 100)[0][1] - .20)) / 100; rh = cp(u0)[0][0]
part(bm_lathe([(.155, rh - .045), (.245, rh - .045), (.255, rh - .035), (.255, rh + .035), (.245, rh + .045), (.155, rh + .045), (.145, rh + .035), (.145, rh - .035)], Y, C, 96, ref=X), 'steel', g, bl=0, bh=.003)
for q in range(6): O, U, N, hu, hv, r = sec(u0); D, S = polar(q * 60); part(bm_box(C + D * rh + Y * .20, (.24, .26, .16), D, S), 'gun', g, bl=.006, bh=.012); part(bm_lathe(box_prof(.196, .204, rh + .044, rh + .050), Y, C, 6, D2R(-q * 60 - 38), D2R(-q * 60 - 22), X), 'copper', g, bl=0, bh=0)
for D in (X, -X): part(cyl(C, D, .095, 1.445, 1.56, 32, .048), 'chrome', g, bl=.003, bh=.006)
g = 'ring2'; rotor(g, Y, X, R2, (0, 90, 180, 270), 13, 2, RING_GLOW[2], .024); cage(g, Z, X, dict(R=1.285, w=.075, d=.12), (0, 90, 180, 270), 12, RING_GLOW[2], 1)
for D in (X, -X): hub(g, Y, D, R2, .28, .03, out=.02); pin(g, D, .042, 1.38, 1.50)
for D in (Y, -Y): hub(g, X, D, dict(R=1.285, w=.075, d=.13), .20, .02, out=.012)
for D in (Z, -Z): hub(g, Y, D, R2, .24, .03, out=.012)
# ---------------------------------------------------------------- production bake (--bake): mod/blender/advanced-game.json and Textures/Advanced
def far_base():
    """LOD3: closed solids; ring 1 (hub, hoop, claws) is no ring band, so it is here too, at its own offset."""
    m = lambda sx, p: p if sx > 0 else mirror_x(p)
    parts = [bm_box((0, 0, -2.29), (4.77, 4.77, .26)), bm_prism([(-2.42, -2.20), (-1.36, -2.20), (-1.70, -1.62), (-2.22, -1.16), (-2.42, -1.36)], Y, Z, -.33, .33), bm_box((0, 1.44, -1.82), (1.86, .42, .62))]
    parts += [outline_loft([(O, B, N, [(-.25, -.18), (.25, -.18), (.24, .25), (-.24, .25)]) for O, B, N, _ in (frame_at(LEN * i / 24) for i in range(24))], True), bm_lathe([(1.58, .885), (1.93, .80), (1.93, 1.035), (1.62, 1.03)], Y, P0, 12, ref=X)]
    for sx in (-1, 1):
        parts += [bm_box((sx * 1.67, 2.21, -.02), (.60, .46, 4.32)), xzp(m(sx, [(1.30, -2.20), (2.45, -2.20), (2.45, -1.52), (2.10, -1.24), (1.58, -1.76)]), -.36, .36)]
        parts.append(xyp(m(sx, [(1.90, 2.44), (0, 2.44), (0, 2.10), (1.48, 2.10), (1.48, .06), (.30, -1.78), (0, -1.78), (0, -2.24), (.52, -2.24), (1.90, -.06)][::-1]), 2.115, 2.42))
        parts += [bm_box((sx * 2.13, sy * 2.13, -2.05), (.74, .74, .60)) for sy in (-1, 1)]
    C1 = Vector((OFF['ring1'], 0, ZC)); parts += [bm_lathe([(1.44, .665), (1.44, .86), (1.785, .86), (1.785, .72)], Y, C1, 10, ref=X), bm_lathe(box_prof(.15, .25, rh - .05, rh + .05), Y, C1, 12, ref=X)]
    for q in range(6): D, S = polar(q * 60); parts.append(outline_loft([(C1 + D * p[0] + Y * p[1], S, (D * -t[1] + Y * t[0]).normalized(), [(-w, -h), (w, -h), (w, h), (-w, h)]) for (p, t), w, h in ((cp(u), .19 - .11 * u, .09 - .04 * u) for u in (0, .35, .7, 1))]))
    return parts
if BAKE:
    for p in PARTS: p.finish()
    OFF.pop('ring3'); core_ob, stacks, CONNECT_FREE = None, None, set(); R2G = dict(R2, ta=.02, tw=.012); RINGS = [dict(R=1.55, w=.16, d=.35), R2G]
    FAR_BANDS = [('ring2', R2G, Y, X, 12), ('ring2', dict(R=1.285, w=.075, d=.12, ta=.01, tw=.014), Z, X, 10)]; LOD_RATIO = (.32, .127); HIGH_FLAT = 12
    log('parts', len(LOWS), 'high', len(HIGHS), 'emit', len(EMITS)); exec(open(os.path.join(KIT, 'kit_bake.py'), encoding='utf-8').read()); sys.exit(0)
finish([('ring1', (0, 1, 0), None), ('ring2', (1, 0, 0), 'ring1')], dict(rb=1.16, kind=2), 'Advanced Containment')
