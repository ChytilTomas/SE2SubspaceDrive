# Shared by the three 1.5 m concepts (gen_a.py, gen_b.py, gen_c.py exec this): the 5 m kit on a 1.0 x 1.0 x 1.5 m envelope (4 x 4 x 6 cells of .25 m, main axis z) with the pivot in the
# block's exact centre, small real-size detail, and nested placement: with at(M) places everything built inside, ends() builds one end and its twin
# turned half round the x axis (one assembly used twice, so the block has no top or bottom), quad() repeats a quarter round the main axis z.
#   blender -b --factory-startup --python tools/blender/gen15m/gen_a.py     -> bin/generator-1.5m/A.blend, A.json
#   gen_g.py -- --bake [--tally]: the game bake of the approved C2 cartridge (block 'Compact'): one 4096 atlas, a light game mesh with the detail in the normal map
_k = open(os.path.join(HERE, '..', 'gen5m', 'kit5.py'), encoding='utf-8').read()
for a_, b_ in (("VARIANT, H, ZC = 'Advanced' if BAKE else 'Concept5m', 2.5, .15", "VARIANT, H, ZC = 'Compact' if BAKE else 'Concept15', .75, 0.0"), ('ATLASES, ATLAS_RES, SMOOTH, PLAIN, LIT_TOL, DISC, HIGH_FLAT, AA, CURVED, RAY = 3, 4096, 30, True, .45, 8, 12, 4, True, .065', 'ATLASES, ATLAS_RES, SMOOTH = 1, 4096, 32\nWEAR, GRAIN, LIFT, DISC, SPLIT_AREA, HEX_MIN = .0014, 520, .0004, 6, .15, .004\nSITE_FNS = ("cassette", "bowl", "chamber_mount", "emitters", "column", "vane_ring")'), ("'GenAdvMetal' if BAKE", "'GenCmpMetal' if BAKE"), ("'generator-5m'", "'generator-1.5m'"), ('> 2.5005', '> (.5002, .5002, .7502)[k]')): assert a_ in _k; _k = _k.replace(a_, b_)
exec(_k)
XF = [Matrix.Identity(4)]; _new, _part, _carved = new_obj, part, carved
# game bake: a lathe or bar remembers how it was made, and its game copy gets only the segments its radius needs and no profile step under 2.7 mm; edges, steps and turns are in the normal map
_lathe, _rod, LIGHT = bm_lathe, rod, {}
def plain(P, tol=.0021):
    """Closed profile without the points that matter less than tol."""
    P = [Vector(p) for p in P]; go = True
    while go and len(P) > 3:
        d = [((P[i] - P[i - 1]) - (P[(i + 1) % len(P)] - P[i - 1]) * max(0, min(1, (P[i] - P[i - 1]).dot(P[(i + 1) % len(P)] - P[i - 1]) / max((P[(i + 1) % len(P)] - P[i - 1]).length_squared, 1e-12)))).length for i in range(len(P))]
        i = min(range(len(P)), key=d.__getitem__); go = d[i] < tol
        if go: P.pop(i)
    return [tuple(p) for p in P]
def bm_lathe(prof, A, C, seg, a0=0.0, a1=TAU, ref=None):
    bm = _lathe(prof, A, C, seg, a0, a1, ref); r = max(q for _, q in prof)
    if BAKE:
        f = sys._getframe(1)
        while f.f_code.co_name in ('lath', 'zcyl', 'cyl', 'L', '<lambda>', '<listcomp>'): f = f.f_back
        tol = .0022 if r < .2 else .0026 if f.f_code.co_name not in ('bowl', 'chamber_mount') else .0018 if seg == 96 else .0055      # the glass and its collar share 36 sides, so their gap stays even
        # large rings: sides in fours, or the cuts along the symmetry planes (split_sym) leave slivers
        n = math.pi / math.acos(max(1 - tol / r, -.5)); full = abs(a1 - a0 - TAU) < 1e-6; m = 4 if r >= .2 else 2; n = max(6, m * round(n / m)) if full else max(1, math.ceil(n * (a1 - a0) / TAU)); w = min(.0028 if seg == 96 else .0027, (.4 if seg == 96 else .3) * min(max(q[k] for q in prof) - min(q[k] for q in prof) for k in (0, 1)))
        LIGHT[id(bm)] = (bm, plain(prof, w), A, C, min(seg, n), a0, a1, ref)
    return bm
def rod(pts, r, mat='steel', seg=10, grp='base', closed=False, low=True):
    if not (BAKE and low): return _rod(pts, r, mat, seg, grp, closed, low)
    _rod(pts, r, mat, seg, grp, closed, False); n = len(LOWS); h = len(HIGHS); _rod(pts[::2] + ([pts[-1]] if (len(pts) - 1) % 2 else []) if len(pts) > 4 else pts, r * 1.04, mat, 6, grp, closed); bpy.data.objects.remove(HIGHS.pop()); return PARTS.pop()
def new_obj(bm, name, coll_name): bm.transform(XF[-1]); return _new(bm, name, coll_name)
class at:
    def __init__(s, M): s.M = M
    def __enter__(s): XF.append(XF[-1] @ s.M)
    def __exit__(s, *a): XF.pop()
rz = lambda d: Matrix.Rotation(D2R(d), 4, 'Z')
def quad(n=4, a0=0):
    for k in range(n):
        with at(rz(a0 + 360 * k / n)): yield k
def ends():
    for k in (0, 1):
        with at(Matrix.Rotation(math.pi * k, 4, 'X')): yield k
def carved(*a):
    XF.append(Matrix.Identity(4))
    try: return _carved(*a)
    finally: XF.pop()
def part(bm, mat='paint', grp='base', bl=.003, bh=.005, **k):
    lt = LIGHT.pop(id(bm), None) if BAKE else None
    if BAKE: bl = 0
    p = _part(bm, mat, grp, bl=bl, bh=bh, **k)
    if BAKE and k.get('low', True):
        f = sys._getframe(1)
        while f.f_code.co_name in ('lath', 'zcyl', 'rod', 'wound', 'collar', 'L', '<lambda>', '<listcomp>'): f = f.f_back
        lo = LOWS[-1]; lo['src'] = f.f_lineno      # for the reports: the line that built the part (gen_g.py's joined source, bin/generator-1.5m/G-source.py)
        if lt: b = _lathe(*lt[1:]); b.transform(XF[-1]); b.to_mesh(lo.data); b.free()
        at_ = lo.data.attributes.get('src') or lo.data.attributes.new('src', 'INT', 'FACE'); at_.data.foreach_set('value', [lo['src']] * len(lo.data.polygons))
    v = [q.co for q in p.hi.data.vertices]
    p.bb = (Vector([min(q[i] for q in v) for i in range(3)]), Vector([max(q[i] for q in v) for i in range(3)])); return p
_emit = emit
def emit(bm, mat, grp='base'):
    lt = LIGHT.pop(id(bm), None) if BAKE else None
    return _emit(_lathe(*lt[1:]) if lt else bm, mat, grp)
def bolt(c, N, r=.0065, host=None):
    """Recessed socket screw in every plate under c."""
    N, c = Vector(N), Vector(c); w = XF[-1] @ c
    for p in [host] if host else [p for p in PARTS if p.mat in ('paint', 'paint2', 'gun', 'steel') and all(p.bb[0][k] - .002 <= w[k] <= p.bb[1][k] + .002 for k in range(3))]: p.cut(cyl(c, N, r * 1.75, -.008, .01, 20))
    extra(carved(cyl(c, N, r * 1.35, -.008, -.002, 18), cyl(c, N, r * .6, -.005, .002, 6)), 'steel', .0006); low_disc(c, N, r * 1.75)
def groove(p, c, N, U, w, h, width=.005, depth=.003): groove_rect(p, c, N, U, w, h, width, depth)
def rpoly(poly, r, e=0, n=3):
    """Convex outline (counter-clockwise) with corner radius r, grown by e."""
    o, m = [], len(poly); P = [Vector(p) for p in poly]
    for i in range(m):
        d0, d1 = (P[i] - P[i - 1]).normalized(), (P[(i + 1) % m] - P[i]).normalized(); n0, n1 = Vector((d0.y, -d0.x)), Vector((d1.y, -d1.x)); c = P[i] - (n0 + n1) * r / (1 + n0.dot(n1)); a0 = math.atan2(n0.y, n0.x); da = math.atan2(n0.cross(n1) if hasattr(n0, 'cross') else 0, n0.dot(n1))
        o += [(c.x + (r + e) * math.cos(a0 + da * k / n), c.y + (r + e) * math.sin(a0 + da * k / n)) for k in range(n + 1)]
    return o
def wind(poly, r, O, U, V, s0, s1, pitch, mat='copper', grp='base', bulge=.36, low=True):
    """Coil of any convex cross-section stacked along U x V: one crest per turn (bake copy) over a plain block (game mesh)."""
    O, U, V = Vector(O), Vector(U), Vector(V); A = U.cross(V); n = max(2, round((s1 - s0) / pitch)); p = (s1 - s0) / n; F = []
    for k in range(n):
        for t, e in ((.02, 0), (.16, .72), (.34, .97), (.5, 1), (.66, .97), (.84, .72), (.98, 0)): F.append((O + A * (s0 + (k + t) * p), U, V, rpoly(poly, r, e * bulge * p, 4)))
    extra(outline_loft(F), mat, 0)
    if low: part(outline_loft([(O + A * s, U, V, rpoly(poly, r, -.002, 2)) for s in (s0, s1)]), 'insul', grp, bl=0, bh=0)
def slab(poly, r, e, O, U, V, s0, s1, mat, grp='base', bl=.0015, bh=.002, fn=part, n=3):
    b = bm_prism(rpoly(poly, r, e, n), Vector(U), Vector(V), s0, s1, O); return fn(b, mat, grp, bl=bl, bh=bh) if fn is part else fn(b, mat, bh)
sq = lambda h, c: rrect(2 * h, 2 * h, c)
def lath(prof, mat='gun', seg=64, grp='base', C=(0, 0, 0), bl=.002, bh=.004, fn=part, **k):
    b = bm_lathe(prof, Z, C, seg, ref=X); return fn(b, mat, grp, bl=bl, bh=bh, **k) if fn is part else fn(b, mat, bh)
def zcyl(x, y, r, z0, z1, mat='steel', seg=20, rin=0.0, bl=.0015, bh=.003, grp='base'): return part(cyl((x, y, 0), Z, r, z0, z1, seg, rin), mat, grp, bl=bl, bh=bh)
def cap(c, N, r=.007, h=.006, mat='steel'): extra(cyl(c, N, r * 1.4, -.001, h * .3, 18), 'steel', .0006); extra(cyl(c, N, r, h * .3, h, 6), mat, .0008)
def strip(c, N, U, l, w, mat=STATUS, grp='base'): emit(bm_box(Vector(c) + Vector(N) * .0005, (l, w, .003), Vector(U), Vector(N).cross(Vector(U))), mat, grp); extra(bm_box(Vector(c), (l + .008, w + .008, .0016), Vector(U), Vector(N).cross(Vector(U))), 'lamp', .0004)
def service(p, c, N, U, w=.21, h=.074):
    """The block's terminal access: a small latched cover, the same on both ends."""
    N, U, c = Vector(N), Vector(U), Vector(c); V = N.cross(U); groove(p, c, N, U, w, h); well(p, c + U * w * .20, N, U, .085, .032, .012); extra(cyl(c + U * w * .20 - N * .005, U, .0045, -.040, .040, 14), 'steel', .0006)
    p.cut(cyl(c - U * w * .30, N, .019, -.012, .01, 28)); extra(cyl(c - U * w * .30 - N * .012, N, .0125, 0, .008, 24, .0075), 'steel', .0006); p.cut(cyl(c - U * w * .10, N, .012, -.008, .01, 24)); extra(cyl(c - U * w * .10 - N * .008, N, .0075, 0, .005, 6), 'steel', .0004)
    for a in (-1, 1):
        for b in (-1, 1): bolt(c + U * a * (w / 2 - .010) + V * b * (h / 2 - .010), N, .0036, p)
    q = [XF[-1] @ (c + U * a * w / 2 + V * b * h / 2 + N * k) for a in (-1, 1) for b in (-1, 1) for k in (-.03, .004)]; TERMINAL_BOX.append([[min(v[i] for v in q) for i in range(3)], [max(v[i] for v in q) for i in range(3)]])
def port(x, y, z, r=.032):
    """Quick coupling in a mounting face: works against the same coupling of a neighbour."""
    if BAKE: extra(cyl((x, y, 0), Z, r, z - .02, z, 24, r * .62), 'steel', .003); lowonly(cyl((x, y, 0), Z, r, z - .02, z, 24))
    else: zcyl(x, y, r, z - .02, z, 'steel', 24, r * .62)
    extra(cyl((x, y, 0), Z, r * .62, z - .016, z - .012, 24), 'dark', 0); extra(cyl((x, y, 0), Z, r * .30, z - .016, z - .003, 16), 'busbar', .001)
# rings
def slim(g, n, a, R, w, d, hubs, hubdeg, packs, glow, pitch=.0098):
    """Slim wound rotor: black hoop, ground rims, field winding between steel bridges."""
    C = Vector((OFF[g], 0, 0)); n, a = Vector(n), Vector(a); b = n.cross(a); ri, ro, da = R - w / 2, R + w / 2, d / 2; part(bm_lathe(box_prof(-da, da, ri, ro), n, C, 84, ref=a), 'gun', g, bl=.0015, bh=.002); part(bm_lathe(box_prof(-da * .7, da * .7, ri - .0015, ri + .002), n, C, 64, ref=a), 'liner', g, bl=0, bh=0)
    for sd in (-1, 1): part(bm_lathe(box_prof(*sorted((sd * (da - .002), sd * (da + .0055))), ri - .001, ri + .0075), n, C, 84, ref=a), 'steel', g, bl=0, bh=.0015)
    H_ = sorted(hubs)
    for h0, h1 in zip(H_, H_[1:] + [H_[0] + 360]):
        s0, s1 = h0 + hubdeg / 2, h1 - hubdeg / 2; wd = (s1 - s0) / packs
        for j in range(packs):
            a0, a1 = s0 + j * wd + 1.6, s0 + (j + 1) * wd - 1.6; rm = R + .0035
            def fn(x): t = D2R(x); dr = a * math.cos(t) + b * math.sin(t); return C + dr * rm, dr, n, w / 2 + .004, da + .0065, .007
            wound(fn, a0 + .4, a1 - .4, math.degrees(pitch / rm), .34 * D2R(rm), grp=g, low=max(2, round((a1 - a0) / 7)))
            for q in (a0, a1): collar(fn, q, .9, .004, 'insul', g, .001)
            m = (a0 + a1) / 2; collar(fn, m, 3.0, .006, 'steel', g, .002)
            for sd in (-1, 1): e = sorted((sd * (da + .0120), sd * (da + .0140))); rarc(g, C, n, a, box_prof(*e, R - .009, R + .010), m - .45, m + .45, glow, 0, 1, True)
def hoop(g, n, a, R, w, d, glow, hubs=(0, 180), gap=12, copper=True):
    """Ground steel field hoop: copper band let into the rim, black band with short lit arcs in both faces."""
    C = Vector((OFF[g], 0, 0)); n, a = Vector(n), Vector(a); ri, ro, da = R - w / 2, R + w / 2, d / 2; k = .003
    part(bm_lathe([(-da + k, ri), (da - k, ri), (da, ri + k), (da, ro - k), (da - k, ro), (-da + k, ro), (-da, ro - k), (-da, ri + k)], n, C, 84, ref=a), 'steel', g, bl=0, bh=.001); part(bm_lathe(box_prof(-da * .75, da * .75, ri - .0015, ri + .002), n, C, 64, ref=a), 'liner', g, bl=0, bh=0)
    for h0 in hubs:
        s0, s1 = h0 + gap, h0 + 360 / len(hubs) - gap
        if copper:
            for q in range(4): u0 = s0 + (s1 - s0) * q / 4 + 1.5; u1 = s0 + (s1 - s0) * (q + 1) / 4 - 1.5; rarc(g, C, n, a, box_prof(-da * .66, da * .66, ro - .001, ro + .0045), u0, u1, 'copper', .001, 8); [extra(bm_lathe(box_prof(da * x - .0008, da * x + .0008, ro + .003, ro + .0051), n, C, 16, D2R(u0), D2R(u1), a), 'dark', 0) for x in (-.33, 0, .33)]
        for sd in (-1, 1):
            e = sorted((sd * (da - .002), sd * (da + .0006))); extra(bm_lathe(box_prof(*e, R - w * .22, R + w * .22), n, C, 60, D2R(s0), D2R(s1), a), 'insul', 0)
            for m in (s0 + (s1 - s0) * .25, s0 + (s1 - s0) * .75): e = sorted((sd * da, sd * (da + .0015))); rarc(g, C, n, a, box_prof(*e, R - w * .10, R + w * .10), m - 5, m + 5, glow, 0, 3, True)
def rhub(g, n, D, r0, r1, L, d, cover='paint'):
    """Bearing block on a ring."""
    C = Vector((OFF[g], 0, 0)); n, D = Vector(n), Vector(D); T = n.cross(D); part(bm_prism([(r0 + u, v) for u, v in ((.006, -L / 2), (r1 - r0 - .008, -L / 2), (r1 - r0, -L / 2 + .008), (r1 - r0, L / 2 - .008), (r1 - r0 - .008, L / 2), (.006, L / 2), (0, L / 2 - .006), (0, -L / 2 + .006))], D, T, -d / 2, d / 2, C), 'steel', g, bl=.0015, bh=.003)
    for sd in (-1, 1):
        q = C + D * (r0 + r1) / 2 + n * sd * d / 2; extra(bm_box(q + n * sd * .001, ((r1 - r0) * .66, L * .74, .004), D, T), cover, .001)
        for i in (-1, 1): extra(cyl(q + T * i * L * .25 + n * sd * .003, n * sd, .0045, 0, .0025, 6), 'steel', .0004)
