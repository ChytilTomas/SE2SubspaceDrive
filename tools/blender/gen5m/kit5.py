# Shared by the three 5 m generator concepts (gen_a.py, gen_b.py, gen_c.py exec this): the approved 2.5 m generator's kit, helpers and material values, plus
# windings, rings and sweeps for the bigger machine. Authoring space as gen_capital.py: z up, front = -y, cell +-2.5 m, ring pivot (0, 0, .15).
#   blender -b --factory-startup --python tools/blender/gen5m/gen_a.py     -> bin/generator-5m/A.blend, A.json
BAKE = '--bake' in sys.argv        # production bake (gen_c.py only): the experimental block 'Advanced', three 4096 atlases like the released 5 m
VARIANT, H, ZC = 'Advanced' if BAKE else 'Concept5m', 2.5, .15
ATLASES, ATLAS_RES, SMOOTH, PLAIN, LIT_TOL, DISC, HIGH_FLAT, AA, CURVED, RAY = 3, 4096, 30, True, .45, 8, 12, 4, True, .065
METAL, CORE, STATUS, TERM = 'GenAdvMetal' if BAKE else 'GenConcept', 'SubspaceCapCore', 'SubspaceStatus', 'Terminal'
RING_GLOW = {1: 'SubspaceRing1', 2: 'SubspaceRing2', 3: 'SubspaceRing3'}
OFF = {'base': 0.0, 'ring1': 10.0, 'ring2': 20.0, 'ring3': 30.0}
CORE_RB, CORE_KZ, PLASMA_DEEP, PLASMA_HOT = 1, 1, (0, 0, 0), (0, 0, 0)
KIT = os.path.abspath(os.path.join(HERE, '..'))
_h = open(os.path.join(KIT, 'hybrid', 'gen_hybrid.py'), encoding='utf-8').read(); _cut = lambda a, b: _h[_h.index(a):_h.index(b)]
exec(_cut('EXTRA_MATS = {', 'KIT = ')); exec(open(os.path.join(KIT, 'kit_parts.py'), encoding='utf-8').read())
OUT = os.path.join(ROOT, 'bin', 'generator-5m'); os.makedirs(OUT, exist_ok=True); P0 = Vector((0, 0, ZC))
exec(_cut('def rp(', 'def spindles(')); exec(_cut('polar = lambda', 'def stator():'))      # rp, arc, loft, rsq, aseg, text, bolt_circle, fins; polar, cseg, cap
D2R = math.radians
def fr(N, U=None):
    N = Vector(N).normalized(); U = Vector(U).normalized() if U else perp(N); return N, U, N.cross(U)

# ---------------------------------------------------------------- windings: one closed skin with a crest per turn (bake copy) over a plain block (game mesh)
def outline_loft(frames, closed=False):
    """frames: (origin, U, V, outline [(u, v)]) with equal point counts."""
    bm = bmesh.new(); R = [[bm.verts.new(O + U * u + V * v) for u, v in o] for O, U, V, o in frames]; n = len(R[0])
    if not closed: bm.faces.new(R[0]); bm.faces.new(R[-1])
    for a, b in list(zip(R, R[1:])) + ([(R[-1], R[0])] if closed else []):
        for i in range(n): bm.faces.new([a[i], a[(i + 1) % n], b[(i + 1) % n], b[i]])
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces); return bm
def wound(fn, s0, s1, pitch, bulge=.34, mat='copper', grp='base', low=3, core='insul'):
    """Winding along s: fn(s) -> origin, U, V, half u, half v, corner radius. pitch = one turn."""
    n = max(2, round((s1 - s0) / pitch)); p = (s1 - s0) / n; F = []
    def f(s, e, seg):
        O, U, V, hu, hv, r = fn(s); return O, U, V, rsq(hu + e, hv + e, r + e, seg)
    for k in range(n):
        for t, e in ((.02, 0), (.16, .72), (.34, .97), (.5, 1), (.66, .97), (.84, .72), (.98, 0)): F.append(f(s0 + (k + t) * p, e * bulge * p, 5))
    extra(outline_loft(F), mat, 0); unlow(part(outline_loft([f(s0 + (s1 - s0) * i / low, -.004, 2) for i in range(low + 1)]), core, grp, bl=0, bh=0))
    tiled([f(s0 + (s1 - s0) * i / low, .6 * bulge * p, 2) for i in range(low + 1)], [n * i / low for i in range(low + 1)], bulge * p / .34)
def collar(fn, s, t, e, mat='insul', grp='base', bh=.004):
    """Flat washer or binding round the winding at s, t thick, e proud of it."""
    F = []
    for q in (s - t / 2, s + t / 2): O, U, V, hu, hv, r = fn(q); F.append((O, U, V, rsq(hu + e, hv + e, r + e, 2)))
    return part(outline_loft(F), mat, grp, bl=0, bh=bh)
def solenoid(O, A, r0, r1, L, pitch=.030, grp='base', mat='copper'):
    """Round coil from O along A, radius r0 at the start to r1 at the end."""
    A = Vector(A).normalized(); n = round(L / pitch); p = L / n; prof = [(0, .02)]
    for k in range(n):
        for t, e in ((.02, 0), (.16, .72), (.34, .97), (.5, 1), (.66, .97), (.84, .72), (.98, 0)): s = (k + t) * p; prof.append((s, r0 + (r1 - r0) * s / L + e * .34 * p))
    extra(bm_lathe(prof + [(L, .02)], A, O, 48), mat, 0); part(bm_lathe([(0, .02), (0, r0 - .003), (L, r1 - .003), (L, .02)], A, O, 20), 'insul', grp, bl=0, bh=0)
def straight(P, tol=.0012):
    """The same path without points that add nothing: straight stretches need no rings in between."""
    if len(P) < 3: return P
    d = (P[-1] - P[0]).normalized(); k = max(range(1, len(P) - 1), key=lambda i: ((P[i] - P[0]) - d * (P[i] - P[0]).dot(d)).length)
    return [P[0], P[-1]] if ((P[k] - P[0]) - d * (P[k] - P[0]).dot(d)).length < tol else straight(P[:k + 1], tol)[:-1] + straight(P[k:], tol)
def rod(pts, r, mat='steel', seg=10, grp='base', closed=False, low=True):
    """Round bar or tube through points (parallel frames), as one swept part."""
    P = [Vector(p) for p in pts] if closed else straight([Vector(p) for p in pts]); n = len(P); F = []; U = None
    for i, p in enumerate(P):
        a, b = P[(i - 1) % n] if closed or i else p, P[(i + 1) % n] if closed or i < n - 1 else p; T = (b - a).normalized(); U = perp(T) if U is None else (U - T * U.dot(T)).normalized()
        F.append((p, U, T.cross(U), [(r * math.cos(TAU * k / seg), r * math.sin(TAU * k / seg)) for k in range(seg)]))
    bm = outline_loft(F, closed); return part(bm, mat, grp, bl=0, bh=0) if low else extra(bm, mat, 0)
def bez(P, n=20):
    """Catmull-Rom through points."""
    P = [Vector(p) for p in P]; P = [P[0] * 2 - P[1]] + P + [P[-1] * 2 - P[-2]]; o = []
    for i in range(1, len(P) - 2):
        for k in range(n): t = k / n; a, b, c, d = P[i - 1:i + 3]; o.append(.5 * ((2 * b) + (c - a) * t + (2 * a - 5 * b + 4 * c - d) * t * t + (3 * b - a - 3 * c + d) * t ** 3))
    return o + [P[-2]]
def hose(pts, r, mat='rubber', n=10, ends=True, seg=10):
    Q = bez(pts, n); rod(Q, r, mat, seg)
    if ends:
        for a, b in ((Q[0], Q[1]), (Q[-1], Q[-2])): d = (b - a).normalized(); part(cyl(a, d, r * 1.55, -.01, .045, 12), 'steel', bl=0, bh=.004); extra(cyl(a, d, r * 1.8, .010, .028, 6), 'gun', .002)
def plates(poly, U, V, spots, t, mat='gun', bh=.002):
    """A stack of equal plates (radiator fins): polygon in U, V, one plate centred on each spot along the normal."""
    U, V = Vector(U), Vector(V)
    for o in spots: part(bm_prism(poly, U, V, -t / 2, t / 2, o), mat, bl=0, bh=bh)

# ---------------------------------------------------------------- rings: same construction as the approved generator (wound rotor, ground field cage), real-size detail
def ra(g, n, a, s): n, a = Vector(n).normalized(), Vector(a).normalized(); return Vector((OFF[g], 0, ZC)), n, a, n.cross(a), s['R'] - s['w'] / 2, s['R'] + s['w'] / 2, s['d'] / 2
def rarc(g, C, n, a, prof, a0, a1, mat, bh=.003, seg=None, em=False, bl=0):
    bm = bm_lathe(prof, n, C, seg or max(2, round((a1 - a0) / 4)), D2R(a0), D2R(a1), a); return emit(bm, mat, g) if em else part(bm, mat, g, bl=bl, bh=bh)
def rotor(g, n, a, s, hubs, hubdeg, packs, glow, pitch=.026, full=96):
    """Wound rotor: black hoop between ground rims, copper field windings between steel bridges. hubs: angles kept free."""
    C, n, a, b, ri, ro, da = ra(g, n, a, s)
    part(bm_lathe(box_prof(-da, da, ri, ro), n, C, full, ref=a), 'gun', g, bl=.003, bh=.005)
    for sd in (-1, 1):
        e = sorted((sd * (da - .004), sd * (da + .026))); part(bm_lathe(box_prof(*e, ro - .012, ro + .020), n, C, full, ref=a), 'steel', g, bl=0, bh=.004); part(bm_lathe(box_prof(*e, ri - .008, ri + .016), n, C, full, ref=a), 'steel', g, bl=0, bh=.004)
    H_ = sorted(hubs)
    for h0, h1 in zip(H_, H_[1:] + [H_[0] + 360]):
        s0, s1 = h0 + hubdeg / 2 + 1.0, h1 - hubdeg / 2 - 1.0; w = (s1 - s0) / packs
        for j in range(packs):
            a0, a1 = s0 + j * w + 1.5, s0 + (j + 1) * w - 1.5; rm = (ri + ro) / 2
            def fn(x, rm=rm): t = D2R(x); d = a * math.cos(t) + b * math.sin(t); return C + d * rm, d, n, s['w'] / 2 + .013, da + .016, .016
            wound(fn, a0 + .5, a1 - .5, math.degrees(pitch / rm), .34 * D2R(rm), grp=g, low=max(2, round((a1 - a0) / 6)))
            for q in (a0, a1): collar(fn, q, .9, .012, 'insul', g)
            m = (a0 + a1) / 2; collar(fn, m, 2.6 * .7 / rm, .020, 'steel', g, .005)
            for sd in (-1, 1): e = sorted((sd * (da + .034), sd * (da + .040))); rarc(g, C, n, a, box_prof(*e, rm - .034, rm + .034), m - .42 * .7 / rm, m + .42 * .7 / rm, glow, 0, 1, True)
def cage(g, n, a, s, hubs, hubdeg, glow, clamps=2, full=96, copper=True):
    """Ground steel hoop with a black field band in both faces, bolted clamps and a blackened inner liner."""
    C, n, a, b, ri, ro, da = ra(g, n, a, s); k = .010
    part(bm_lathe([(-da + k, ri), (da - k, ri), (da, ri + k), (da, ro - k), (da - k, ro), (-da + k, ro), (-da, ro - k), (-da, ri + k)], n, C, full, ref=a), 'steel', g, bl=0, bh=.003)
    part(bm_lathe(box_prof(-da * .80, da * .80, ri - .003, ri + .005), n, C, 64, ref=a), 'liner', g, bl=0, bh=.001); rm = (ri + ro) / 2; H_ = sorted(hubs)
    for h0, h1 in zip(H_, H_[1:] + [H_[0] + 360]):
        s0, s1 = h0 + hubdeg / 2 + 2, h1 - hubdeg / 2 - 2; m = (s0 + s1) / 2; w = s['w'] * .20
        for sd in (-1, 1):
            e = sorted((sd * (da - .002), sd * (da + .0015))); extra(bm_lathe(box_prof(*e, rm - w, rm + w), n, C, 40, D2R(s0), D2R(s1), a), 'insul', 0)
            e = sorted((sd * da, sd * (da + .004))); rarc(g, C, n, a, box_prof(*e, rm - w * .34, rm + w * .34), m - 7, m + 7, glow, 0, 4, True)
        if copper: extra(bm_lathe(box_prof(-da * .62, da * .62, ro - .002, ro + .004), n, C, 40, D2R(s0 + 1), D2R(s1 - 1), a), 'copper', 0)
        for j in range(clamps):
            c = s0 + (s1 - s0) * (j + .5) / clamps + (0 if clamps > 1 else 14); h = 1.5 * .7 / s['R']; rarc(g, C, n, a, box_prof(-da - .012, da + .012, ri - .008, ro + .014), c - h, c + h, 'gun', .005, 2)
            for sd in (-1, 1): d = a * math.cos(D2R(c)) + b * math.sin(D2R(c)); extra(cyl(C + d * rm + n * sd * (da + .012), n * sd, .009, 0, .007, 6), 'steel', .001)
def hub(g, n, D, s, L, grow=.03, mat='steel', cover='paint', out=.03):
    """Bearing block in a ring: eight-sided steel body, bolted cover plates on both faces."""
    C = Vector((OFF[g], 0, ZC)); n, D = Vector(n).normalized(), Vector(D).normalized(); T = n.cross(D); r0, r1 = s['R'] - s['w'] / 2 - .022, s['R'] + s['w'] / 2 + out; dd = s['d'] / 2 + grow; c = .035
    part(bm_prism([(r0, -L / 2 + c), (r0 + c, -L / 2), (r1 - c, -L / 2), (r1, -L / 2 + c), (r1, L / 2 - c), (r1 - c, L / 2), (r0 + c, L / 2), (r0, L / 2 - c)], D, T, -dd, dd, C), mat, g, bl=.006, bh=.010)
    for sd in (-1, 1):
        q = C + D * (r0 + r1) / 2 + n * sd * dd; w, l = (r1 - r0) * .70, L * .72; extra(bm_prism(rrect(w, l, .02), D, T, *sorted((sd * -.002, sd * .010)), q), cover, .003)
        for i in (-1, 1):
            for j in (-1, 1): extra(cyl(q + D * i * (w / 2 - .024) + T * j * (l / 2 - .024) + n * sd * .010, n * sd, .010, 0, .006, 6), 'steel', .001)
def pin(g, D, r, t0, t1, mat='chrome'): part(cyl(Vector((OFF[g], 0, ZC)), Vector(D), r, t0, t1, 28), mat, g, bl=.004, bh=.006)

# ---------------------------------------------------------------- shared structure
def lowonly(bm, grp='base'):
    """Plain stand-in in the game mesh for detail that only the bake copy shows."""
    p = part(bm, 'dark', grp, bl=0, bh=0); HIGHS.remove(p.hi); PARTS.remove(p); bpy.data.objects.remove(p.hi)
def hexgrid(c, N, U, w, h, nx, ny, r=.012, mat='steel'):
    N, U, V = fr(N, U)
    for i in range(nx):
        for j in range(ny): cap(Vector(c) + U * w * (i / max(nx - 1, 1) - .5) + V * h * (j / max(ny - 1, 1) - .5), N, r, r, mat)
def rail(pts, r=.018, mat='steel'):      # grab rail: gives the machine its human scale
    rod(bez(pts, 6), r, mat, 8)
def hatch(c, s=1.0):
    """Service hatch = the block's terminal access on the right-hand (+x) side, as on the 2.5 m generator: latch and data socket, no screen."""
    f = Vector(c); h = part(bm_prism([(u, v) for u, v in rrect(.46 * s, .46 * s, .06)], Y, Z, -.05, 0, f), 'paint', bl=.006, bh=.010); groove_rect(h, f, X, Y, .38 * s, .38 * s, .006, .005); well(h, f + Z * .065, X, Y, .23, .085, .030)
    extra(cyl(f + Z * .065 - X * .012, Y, .010, -.11, .11, 16), 'steel', .001)
    for v in (-1, 1):
        for w in (-1, 1): bolt(f + Y * v * .195 * s + Z * w * .195 * s, X, .009)
    h.cut(cyl(f + Vector((0, -.06, -.085)), X, .034, -.022, .02, 28)); extra(cyl(f + Vector((-.022, -.06, -.085)), X, .023, 0, .014, 24, .013), 'steel', .001)
    h.cut(cyl(f + Vector((0, .05, -.085)), X, .021, -.014, .02, 24)); extra(cyl(f + Vector((-.014, .05, -.085)), X, .013, 0, .008, 6), 'steel', .001)
    text('SERVICE', f + Vector((0, 0, -.155 * s)), X, Y, .032); TERMINAL_BOX.extend([tuple(f - Vector((.05, .24 * s, .24 * s))), tuple(f + Vector((.01, .24 * s, .24 * s)))])
def corner(sx, sy, w=.86, top=-1.62, slope=.26, drop=.42):
    """Corner casting on a steel mounting pad: contact face at the cell boundary, sloped shoulder, lifting socket."""
    Nx, Ny = X * sx, Y * sy; c = 2.5 - w / 2; part(bm_box((sx * c, sy * c, -2.475), (w - .06, w - .06, .05)), 'steel', bl=.004, bh=.008)
    pr = [(2.5 - w, -2.455), (2.5, -2.455), (2.5, top - drop), (2.5 - slope, top), (2.5 - w, top)]
    sh = part(carved(yzp([(sy * y, z) for y, z in pr][::sy], *sorted((sx * (2.5 - w), sx * 2.5))), bm_box((sx * 2.56, sy * c, top + .06), (.22, w + .5, .34), (X * .8 + Z * -.6 * sx).normalized(), Y)), 'paint', bl=.008, bh=.018)
    socket(sh, (sx * (2.5 - w + .17), sy * (2.5 - w + .17), top), Z, .055, .05); louvre(sh, (sx * 2.5, sy * c, -2.22), Nx, Y, .46, .20, 5, .03); groove_rect(sh, (sx * c, sy * 2.5, -2.25), Ny, X, .52, .14, .008, .006)
    for u in (-.33, .33): bolt((sx * (c + u * .9), sy * 2.5, -2.25), Ny, .014)
    for u in (-.315, .315): bolt((sx * 2.5, sy * (c + u), -2.22), Nx, .013)      # level with the vent: higher up the outer one hung over the sloped shoulder
    bolts4((sx * c, sy * c, -2.5), -Z, X, w - .06, w - .06, .08, .016); return sh

def finish(rings, core, about):
    """rings: [(group, axis, parent)]; core: radius of the singularity's proxy sphere and its variant."""
    for p in PARTS: p.finish()
    log('parts', len(LOWS), 'high', len(HIGHS), 'emit', len(EMITS)); dg = bpy.context.evaluated_depsgraph_get(); tris, ext, rad = {}, [[9, -9] for _ in range(3)], {}
    for ob in LOWS + EMITS:
        me = bpy.data.meshes.new_from_object(ob.evaluated_get(dg), depsgraph=dg); g = ob['grp']; tris[g] = tris.get(g, 0) + sum(len(p.vertices) - 2 for p in me.polygons)
        for v in me.vertices:
            c = v.co - Vector((OFF[g], 0, 0)); r = (c - P0).length; lo, hi = rad.get(g, (9, 0)); rad[g] = (min(lo, r), max(hi, r))
            if g == 'base':
                for k in range(3): ext[k][0] = min(ext[k][0], c[k]); ext[k][1] = max(ext[k][1], c[k])
                if abs(c[k]) > 2.5005: print('OUTSIDE line', ob['site'], [round(q, 3) for q in c])
        bpy.data.meshes.remove(me)
    rep = dict(prop=PROP, about=about, rings=[(g, list(a), p) for g, a, p in rings], core=core, triangles=tris, extents=[[round(v, 4) for v in e] for e in ext], radii={k: [round(x, 3) for x in v] for k, v in rad.items()}, terminal=TERMINAL_BOX)
    print('REPORT', json.dumps(rep)); json.dump(rep, open(os.path.join(OUT, PROP + '.json'), 'w'), indent=1)
    for ob in HIGHS + EMITS:
        for p in ob.data.polygons: p.use_smooth = True
        # flat plates keep flat faces: no shading gradient, no false edge wear
        ob.data.set_sharp_from_angle(angle=D2R(12 if len(ob.data.polygons) < 40 else 35)); ob['grp'] = ob.get('grp') or group_of(ob.data.vertices[0].co)
    for ob in LOWS: ob.hide_render = True
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(OUT, PROP + '.blend'), compress=False); log('saved')
