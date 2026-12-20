# Shared bake pipeline (exec'd after the variant geometry): game mesh, UV sharing and atlases, bakes, LODs, JSON.
# ---------------------------------------------------------------- game mesh: apply, triangulate, smooth by angle
def apply_all(ob):
    bpy.context.view_layer.objects.active = ob
    for m in list(ob.modifiers): bpy.ops.object.modifier_apply(modifier=m.name)

def join(objs, name):
    bpy.ops.object.select_all(action='DESELECT')
    for o in objs: o.select_set(True)
    bpy.context.view_layer.objects.active = objs[0]; bpy.ops.object.join()
    ob = bpy.context.active_object; ob.name = name; return ob

def finish_game(ob, angle=35):
    me = ob.data
    bm = bmesh.new(); bm.from_mesh(me)
    bmesh.ops.triangulate(bm, faces=bm.faces, quad_method='BEAUTY', ngon_method='BEAUTY')
    bm.to_mesh(me); bm.free()
    for p in me.polygons: p.use_smooth = True
    me.set_sharp_from_angle(angle=math.radians(angle))

for o in LOWS + EMITS: apply_all(o)
exec(open(os.path.join(KIT, 'kit_check.py'), encoding='utf-8').read())
if '--tally' in ARGV:     # triangle cost per source line (game mesh), to steer LOD0 budget work
    from collections import Counter
    T = Counter(); G = Counter()
    for o in LOWS + EMITS:
        n = sum(len(p.vertices) - 2 for p in o.data.polygons); T[(o.get('src', 'emit'), o['grp'])] += n; G[o['grp']] += n
    for (src, g), n in T.most_common(45): print('TALLY', src, g, n)
    print('TALLY groups', dict(G), 'core', sum(len(p.vertices) - 2 for p in core_ob.data.polygons) if core_ob else 0); sys.exit(0)
LOW = join(LOWS, 'LOW_METAL'); finish_game(LOW)
EMIT = join(EMITS, 'LOW_EMIT'); finish_game(EMIT)
if core_ob: finish_game(core_ob, 80)

def unwrap(ob, margin, after_project=None):
    bpy.ops.object.select_all(action='DESELECT'); ob.select_set(True); bpy.context.view_layer.objects.active = ob
    bpy.ops.object.mode_set(mode='EDIT'); bpy.ops.mesh.select_all(action='SELECT')
    bpy.ops.uv.smart_project(angle_limit=math.radians(50), island_margin=margin, area_weight=0.0, scale_to_bounds=False)
    if after_project:
        bpy.ops.object.mode_set(mode='OBJECT'); after_project(ob); bpy.ops.object.mode_set(mode='EDIT'); bpy.ops.uv.select_all(action='SELECT')
    bpy.ops.uv.pack_islands(rotate=True, rotate_method='ANY', shape_method='CONCAVE', margin_method='FRACTION', margin=margin)   # fixed gap, not per island
    bpy.ops.object.mode_set(mode='OBJECT')

# ---- texel budget (quality standard: <= 3.5 mm/texel on prominent surfaces, details >= 3 texels)
from mathutils.bvhtree import BVHTree
from mathutils import kdtree
SYMDBG = {int(x): 6 for x in opt('--symdbg').split(',')} if opt('--symdbg') else {}
def drop_hidden(ob):
    """Delete game faces nobody can see: faces inside another solid or flush against one (every sample point covered).
    Saves texture space and triangles; partly covered faces stay."""
    me = ob.data; tree = BVHTree.FromPolygons([v.co for v in me.vertices], [tuple(p.vertices) for p in me.polygons])
    hide = []
    for p in me.polygons:
        n = p.normal; c = p.center; pts = [c] + [c + (me.vertices[v].co - c) * .8 for v in p.vertices]
        def covered(q):
            loc, hn, i, d = tree.ray_cast(q + n * .0015, n, 50.0)
            return loc is not None and (d < .003 or hn.dot(n) > 0)
        if not all(covered(q) for q in pts): continue
        # dense re-check (a long face can be covered at its centre and corners yet visible between them)
        V = [me.vertices[v].co for v in p.vertices]
        dense = [c * (1 - u - w) + V[k] * u + V[(k + 1) % len(V)] * w for k in range(len(V))
                 for u in (.05, .3, .55, .8) for w in (.05, .3, .55, .8) if u + w <= .95]
        if all(covered(q) for q in dense): hide.append(p.index)
    area = sum(me.polygons[i].area for i in hide)
    bm = bmesh.new(); bm.from_mesh(me); bm.faces.ensure_lookup_table()
    bmesh.ops.delete(bm, geom=[bm.faces[i] for i in hide], context='FACES'); bm.to_mesh(me); bm.free()
    log('hidden faces removed', len(hide), 'area %.2f m2' % area)
# axis sign flips (mirrors and 180-degree turns) that may map a group onto itself; share_map keeps only exact geometric matches.
# Mirrored islands are safe: the SDK stores the tangent handedness (ModelAssetProcessorUtils.CreateAlteredTangents, W sign).
_F = [(a, b, c) for a in (1, -1) for b in (1, -1) for c in (1, -1)][1:]
SYM = {g: (Vector((0, 0, 0)), [f for f in _F if f[2] == 1]) if g == 'base' else (Vector((OFF[g], 0, ZC)), _F) for g in OFF}
def share_map(ob):
    """Faces that are 180-degree copies of another face take that face's UVs (texture shared). Returns {slave loop: master loop}."""
    me = ob.data; key = lambda v: (round(v.x, 4), round(v.y, 4), round(v.z, 4))
    rot = lambda C, R, v: C + Vector((R[0] * (v.x - C.x), R[1] * (v.y - C.y), R[2] * (v.z - C.z)))
    best = {}
    for p in me.polygons:
        C, Rs = SYM[group_of(p.center)]
        k0 = key(p.center); kb, Rb = k0, None
        for R in Rs:
            k = key(rot(C, R, p.center))
            if k > kb: kb, Rb = k, R
        best[p.index] = Rb
    hm = HIGHS[0].data
    htree = BVHTree.FromPolygons([v.co for v in hm.vertices], [tuple(q.vertices) for q in hm.polygons])
    hmat = [q.material_index for q in hm.polygons]
    def probe(o, n):
        loc, hn, i, d = htree.ray_cast(o + n * .012, -n, .062)      # what the bake sees (cage .012, ray .05)
        return None if loc is None else (d, hn, hmat[i])
    def high_symmetric(p, C, R):
        """The bake source under face p must look the same under R (sampled every 1.5 cm like a bake ray: depth, normal,
        material), or the shared copy would show detail that is not there."""
        P = [me.vertices[v].co for v in p.vertices]; n = p.normal; Rn = Vector((R[0] * n.x, R[1] * n.y, R[2] * n.z))
        k = max(1, min(40, int(max((P[a] - P[b]).length for a, b in ((0, 1), (1, 2), (2, 0))) / .015)))
        for i in range(k + 1):
            for j in range(k + 1 - i):
                q = P[0] + (P[1] - P[0]) * ((i + .33) / (k + 1)) + (P[2] - P[0]) * ((j + .33) / (k + 1))
                a, b = probe(q, n), probe(rot(C, R, q), Rn)
                bad = (a is None) != (b is None) or (a and (abs(a[0] - b[0]) > .0008 or a[2] != b[2] or Vector((R[0] * a[1].x, R[1] * a[1].y, R[2] * a[1].z)).dot(b[1]) < .98))
                if bad:
                    if SYMDBG and me.attributes['src'].data[p.index].value in SYMDBG and SYMDBG[me.attributes['src'].data[p.index].value] > 0:
                        SYMDBG[me.attributes['src'].data[p.index].value] -= 1; log('SYMDBG', me.attributes['src'].data[p.index].value, R, tuple(round(x, 3) for x in q), a and (round(a[0], 4), tuple(round(x, 2) for x in a[1]), a[2]), b and (round(b[0], 4), tuple(round(x, 2) for x in b[1]), b[2]))
                    return False
        return True
    kd = kdtree.KDTree(len(me.loops))
    for l in me.loops: kd.insert(me.vertices[l.vertex_index].co, l.index)
    kd.balance()
    lface = [0] * len(me.loops)
    for p in me.polygons:
        for li in p.loop_indices: lface[li] = p.index
    m = {}
    for p in me.polygons:
        R = best[p.index]
        if R is None: continue
        C = SYM[group_of(p.center)][0]; nt = Vector((R[0] * p.normal.x, R[1] * p.normal.y, R[2] * p.normal.z)); got = {}
        if not high_symmetric(p, C, R): continue
        for li in p.loop_indices:      # candidate master loops per corner, grouped by master face
            t = rot(C, R, me.vertices[me.loops[li].vertex_index].co)
            got[li] = {lface[j]: j for _, j, _ in kd.find_range(t, 5e-4) if best[lface[j]] is None and me.polygons[lface[j]].normal.dot(nt) > .995}
        faces = set.intersection(*(set(g) for g in got.values()))
        if faces:    # one master face for every corner: corners on a UV seam must not borrow a neighbouring island's UV
            f = min(faces); m.update({li: g[f] for li, g in got.items()})
    return m
def split_sym(ob):
    """Cut faces that cross a symmetry plane, so each half can share its mirror's texels (a face spanning the plane is its
    own mirror image). Frame: x = 0 and y = 0; rings: the three planes through the pivot."""
    bm = bmesh.new(); bm.from_mesh(ob.data); n0 = len(bm.faces)
    for g, (C, _) in SYM.items():
        for k in (range(2) if g == 'base' else range(3)):
            fs = [f for f in bm.faces if group_of(f.calc_center_median()) == g]
            geom = list({v for f in fs for v in f.verts}) + list({e for f in fs for e in f.edges}) + fs
            no = Vector((0, 0, 0)); no[k] = 1
            bmesh.ops.bisect_plane(bm, geom=geom, plane_co=C, plane_no=no, dist=1e-5)
    bmesh.ops.triangulate(bm, faces=[f for f in bm.faces if len(f.verts) > 3])
    log('symmetry split: faces', n0, '->', len(bm.faces)); bm.to_mesh(ob.data); bm.free()
    # plain normals, sharp by angle: flat faces stay exactly flat, so the baked normal map is flat there and shared copies
    # (other triangulation, mirrored) shade identically. The 8 mm chamfers carry the edge shading.
    bpy.context.view_layer.objects.active = ob; ob.select_set(True)
    if ob.data.has_custom_normals: bpy.ops.mesh.customdata_custom_splitnormals_clear()
    ob.data.set_sharp_from_angle(angle=math.radians(35))
    harden(ob)
def planar_regions(me):
    """Faces joined across any manifold edge with the same normal: (region root per face, area per root, loop data)."""
    P = me.polygons; nL = len(me.loops)
    lv = [0] * nL; me.loops.foreach_get('vertex_index', lv)
    le = [0] * nL; me.loops.foreach_get('edge_index', le)
    lface = [0] * nL; fn = [p.normal.copy() for p in P]; efaces = {}
    for p in P:
        for li in p.loop_indices: lface[li] = p.index; efaces.setdefault(le[li], []).append(p.index)
    par = list(range(len(P)))
    def root(i):
        while par[i] != i: par[i] = par[par[i]]; i = par[i]
        return i
    for e, fs in efaces.items():
        if len(fs) == 2 and fn[fs[0]].dot(fn[fs[1]]) > .99999: par[root(fs[0])] = root(fs[1])
    rf = [root(i) for i in range(len(P))]; rarea = {}
    for p in P: rarea[rf[p.index]] = rarea.get(rf[p.index], 0) + p.area
    return rf, rarea, lv, lface, fn, efaces
def harden(ob):
    """Corner normals weighted by the area of each face's planar region (4th power), within the smooth fans between sharp edges.
    A big flat face keeps its own normal at every corner; a narrow chamfer blends between its neighbours (a soft edge); equal
    facets (cylinders, ring bands) average as before. Plain smoothing let the 8 mm chamfers on 45-degree edges (22.5-degree
    facets, under the 35-degree sharp angle) tilt the corners of whole faces: diagonal shading along the triangles (Capital head)."""
    me = ob.data; P = me.polygons; nL = len(me.loops)
    rf, rarea, lv, lface, fn, efaces = planar_regions(me)
    sharp = me.attributes.get('sharp_edge'); sh = [False] * len(me.edges)
    if sharp: sharp.data.foreach_get('value', sh)
    w = [(rarea[rf[p.index]] / .01) ** 4 for p in P]     # 4th power: a big face wins its corners even against a mid-size neighbour
    lpar = list(range(nL))              # smooth fans: corners of one vertex joined across smooth manifold edges
    def lroot(i):
        while lpar[i] != i: lpar[i] = lpar[lpar[i]]; i = lpar[i]
        return i
    at = {}
    for li in range(nL): at[(lface[li], lv[li])] = li
    ev = [tuple(e.vertices) for e in me.edges]
    for e, fs in efaces.items():
        if len(fs) != 2 or sh[e]: continue
        for v in ev[e]:
            a, b = at.get((fs[0], v)), at.get((fs[1], v))
            if a is not None and b is not None: lpar[lroot(a)] = lroot(b)
    co = [v.co for v in me.vertices]; acc = {}; plain = {}
    for p in P:
        vs = list(p.vertices); n = len(vs)
        for k, li in enumerate(p.loop_indices):
            d1 = co[vs[(k + 1) % n]] - co[vs[k]]; d0 = co[vs[k - 1]] - co[vs[k]]
            ang = d0.angle(d1, 0.0) if d0.length > 1e-9 and d1.length > 1e-9 else 0.0
            r = lroot(li); acc[r] = acc.get(r, Vector()) + fn[p.index] * (w[p.index] * ang)
            plain[r] = plain.get(r, Vector()) + fn[p.index] * ang
    out = []; cos25 = math.cos(math.radians(25))
    for li in range(nL):
        r = lroot(li); v = acc.get(r, Vector())
        v = v.normalized() if v.length > 1e-12 else fn[lface[li]]
        if v.dot(fn[lface[li]]) < cos25:     # a chain of shallow edges (decimated LODs, far proxy): plain smoothing for this corner
            v = plain[r].normalized() if plain[r].length > 1e-12 else fn[lface[li]]
        out.append(v)
    me.normals_split_custom_set(out)
def flat_report(ob, label, min_area=.03, tol=1.0):
    """Every planar region of at least min_area m2 and 2 cm wide must shade flat: all its corner normals within tol degrees of the
    face normal."""
    me = ob.data; cn = me.corner_normals; rf, rarea = planar_regions(me)[:2]; worst = {}
    src = me.attributes['src'].data if 'src' in me.attributes else None
    lo, hi = {}, {}         # region bounding boxes: chamfer strips (narrower than 2 cm) blend on purpose and are skipped
    for p in me.polygons:
        r = rf[p.index]
        for v in p.vertices:
            c = me.vertices[v].co
            lo[r] = Vector(map(min, lo.get(r, c), c)); hi[r] = Vector(map(max, hi.get(r, c), c))
    for p in me.polygons:
        r = rf[p.index]
        if rarea[r] < min_area or rarea[r] / max((hi[r] - lo[r]).length, 1e-6) < .02: continue
        d = max(math.degrees(p.normal.angle(cn[li].vector, 0.0)) for li in p.loop_indices)
        if d > tol and d > worst.get(r, (0,))[0]: worst[r] = (d, rarea[r], tuple(round(x, 2) for x in p.center), src[p.index].value if src else -1)
    log('FLAT %s: %d planar regions of >= %.2f m2 shade more than %.1f deg off flat' % (label, len(worst), min_area, tol))
    for d, a, c, s_ in sorted(worst.values(), reverse=True)[:12 if label == 'game LOD0' else 3]: log('FLAT   %.1f deg  region %.3f m2 at %s line %d' % (d, a, c, s_))
    return len(worst)
def shrink_downward(ob, k=.25, k_under=.5):
    """Down-facing islands (soffits) get less texture: scale their UVs before packing. The underside mounting plane (within 30 mm of
    the cell bottom, facing straight down) keeps half density, so its baked framing and service panels stay readable."""
    me = ob.data; uv = me.uv_layers.active.data
    down = {p.index for p in me.polygons if p.normal.z < -.7}
    under = {p.index for p in me.polygons if p.normal.z < -.99 and p.center.z < -H + .03 and group_of(p.center) == 'base'}
    bm = bmesh.new(); bm.from_mesh(me); bm.faces.ensure_lookup_table(); seen = set()
    for f0 in down:
        if f0 in seen: continue
        isl, st = [], [f0]; seen.add(f0)
        while st:
            f = st.pop(); isl.append(f)
            for e in bm.faces[f].edges:
                for g in e.link_faces:
                    if g.index in down and g.index not in seen: seen.add(g.index); st.append(g.index)
        ls = [li for f in isl for li in me.polygons[f].loop_indices]
        cx = sum(uv[i].uv.x for i in ls) / len(ls); cy = sum(uv[i].uv.y for i in ls) / len(ls)
        ua = sum(me.polygons[f].area for f in isl if f in under)
        s = k_under if ua > .8 * sum(me.polygons[f].area for f in isl) else k      # the plane and its own chamfer facets
        for i in ls: uv[i].uv = (cx + (uv[i].uv.x - cx) * s, cy + (uv[i].uv.y - cy) * s)
    bm.free()
def density_report(ob, res, target=1000 / 3.5):
    """Texels per metre per source line on prominent (not down-facing) unique faces; lines under target are listed."""
    me = ob.data; uv = me.uv_layers.active.data; src = me.attributes['src'].data
    def uva(p):
        L_ = [uv[i].uv for i in p.loop_indices]
        return abs(sum(L_[i].x * L_[(i + 1) % len(L_)].y - L_[(i + 1) % len(L_)].x * L_[i].y for i in range(len(L_)))) / 2
    per, tot, ok = {}, 0, 0
    for p in me.polygons:
        if p.normal.z < -.7 or p.area < 1e-7: continue
        d = res * math.sqrt(uva(p) / p.area); a = p.area; tot += a; ok += a if d >= target else 0
        e = per.setdefault(src[p.index].value, [0, 0, 1e9, 0]); e[0] += a; e[1] += a * d; e[2] = min(e[2], d); e[3] += a if d < target else 0
    ga = {}
    for p in me.polygons: ga[group_of(p.center)] = ga.get(group_of(p.center), 0) + uva(p)
    log('TEXEL atlas share by group', {k: round(v, 3) for k, v in ga.items()})
    ua_, ud_ = 0, 0
    for p in me.polygons:
        if p.normal.z < -.99 and p.center.z < -H + .03 and group_of(p.center) == 'base' and p.area > 1e-6:
            ua_ += p.area; ud_ += p.area * res * math.sqrt(uva(p) / p.area)
    if ua_: log('TEXEL underside mounting plane %.2f m2 at %.1f mm/texel' % (ua_, 1000 / (ud_ / ua_)))
    log('TEXEL atlas used %.0f%%; prominent %.1f m2, %.0f%% at <= 3.5 mm/texel' % (100 * sum(uva(p) for p in me.polygons), tot, 100 * ok / max(tot, 1e-9)))
    for s_, (a, ad, mn, lo) in sorted(per.items(), key=lambda kv: -kv[1][3]):
        if lo > .02: log('TEXEL below target: line %d  %.3f of %.3f m2 below, mean %.0f px/m, min %.0f' % (s_, lo, a, ad / a, mn))
    return 100 * ok / max(tot, 1e-9)

log('apply high modifiers', len(HIGHS))
for o in HIGHS:     # smooth by angle before the hardened bevel: flat-shaded bake sources baked every facet of a curved surface into
    for p in o.data.polygons: p.use_smooth = True        # the normal map (stripes on ring bands and drums)
    o.data.set_sharp_from_angle(angle=math.radians(35)); apply_all(o)
log('high applied', sum(len(o.data.polygons) for o in HIGHS), 'faces')
HIGHS[:] = [join(HIGHS, 'HIGH')]        # one BVH: selected-to-active casts against every source object per pixel
for c in list(bpy.data.collections):
    if c.name.startswith('cut_') or c.name == 'CUT':
        for o in list(c.objects): bpy.data.objects.remove(o)
log('unwrap')
drop_hidden(LOW); split_sym(LOW)
assert flat_report(LOW, 'game LOD0') == 0, 'large flat faces with smoothed normals (see FLAT lines)'
SHARE = share_map(LOW); log('shared loops', len(SHARE))
_slave_faces = {i for i, p in enumerate(LOW.data.polygons) if p.loop_indices[0] in SHARE}
# ATLASES 2048 metal atlases: one holds ~255 px/m on Standard, short of 286 (3.5 mm). The rings go into the first; the frame is
# cut by height (top down) so every atlas holds the same unique prominent area. Frame symmetries keep z, and a shared copy always
# takes its master's atlas.
METALS = [METAL + ('' if k == 0 else chr(ord('A') + k)) for k in range(ATLASES)]
_mi = [[i for i, m in enumerate(LOW.data.materials) if m.name == METAL][0]]
for name in METALS[1:]:
    LOW.data.materials.append(low_material(name)); _mi.append(len(LOW.data.materials) - 1)
_prom = lambda i, p: i not in _slave_faces and p.normal.z > -.7
_ring_a = sum(p.area for i, p in enumerate(LOW.data.polygons) if _prom(i, p) and group_of(p.center) != 'base')
# frame faces top down (ties, such as one deck plane, broken by x then y), each atlas filled to the same prominent area
_fa = sorted((p for p in LOW.data.polygons if p.material_index == _mi[0] and group_of(p.center) == 'base'),
             key=lambda p: (-round(p.center.z, 3), p.center.x, p.center.y))
_share = (_ring_a + sum(p.area for p in _fa if _prom(p.index, p))) / ATLASES
ZSPLITS, _acc = [], _ring_a          # z where each new atlas starts (log only)
for p in _fa:
    k = min(ATLASES - 1, int(_acc / _share))
    if k > len(ZSPLITS): ZSPLITS.append(p.center.z)
    p.material_index = _mi[k]
    if _prom(p.index, p): _acc += p.area
_lf = [0] * len(LOW.data.loops)
for p in LOW.data.polygons:
    for li in p.loop_indices: _lf[li] = p.index
for p in LOW.data.polygons:      # a shared copy samples its master's atlas (faces right at a cut could fall either way)
    if p.index in _slave_faces: p.material_index = LOW.data.polygons[_lf[SHARE[p.loop_indices[0]]]].material_index
log('atlases', METALS, 'cut at z', [round(z, 3) for z in ZSPLITS])
fid = LOW.data.attributes.new('fid', 'INT', 'FACE'); fid.data.foreach_set('value', range(len(LOW.data.polygons)))
def bake_target(name, mi):
    ob = LOW.copy(); ob.data = LOW.data.copy(); ob.name = name; coll('LOW').objects.link(ob)
    bm = bmesh.new(); bm.from_mesh(ob.data); bm.faces.ensure_lookup_table()
    bmesh.ops.delete(bm, geom=[f for f in bm.faces if f.index in _slave_faces or f.material_index != mi], context='FACES'); bm.to_mesh(ob.data); bm.free()
    unwrap(ob, .0012, shrink_downward); return ob
BKS = {name: bake_target('BAKE_' + name, mi) for name, mi in zip(METALS, _mi)}
unwrap(EMIT, .01)
if not LOW.data.uv_layers: LOW.data.uv_layers.new(name=BKS[METAL].data.uv_layers.active.name)
_uvl = LOW.data.uv_layers.active
for BK in BKS.values():
    _uvb = BK.data.uv_layers.active
    for p in BK.data.polygons:
        q = LOW.data.polygons[BK.data.attributes['fid'].data[p.index].value]
        for a_, b_ in zip(p.loop_indices, q.loop_indices): _uvl.data[b_].uv = _uvb.data[a_].uv
for s_, m_ in SHARE.items(): _uvl.data[s_].uv = _uvl.data[m_].uv
TEXEL_OK = {k: density_report(b, RES) for k, b in BKS.items()}
log('unwrapped: unique faces', sum(len(b.data.polygons) for b in BKS.values()), 'shared faces', len(_slave_faces))
if '--uvonly' in sys.argv: sys.exit(0)

# ---------------------------------------------------------------- bake
def image(name, colour):
    im = bpy.data.images.new(name, RES, RES, alpha=False, float_buffer=False)
    im.colorspace_settings.name = 'sRGB' if colour else 'Non-Color'; return im
def target(ob, im):
    for m in ob.data.materials:
        m.use_nodes = True; nt = m.node_tree
        n = nt.nodes.get('BAKE') or nt.nodes.new('ShaderNodeTexImage'); n.name = 'BAKE'; n.image = im
        nt.nodes.active = n
def select_bake(active, sources):
    bpy.ops.object.select_all(action='DESELECT')
    for o in sources: o.select_set(True)
    active.select_set(True); bpy.context.view_layer.objects.active = active
os.makedirs(TEX, exist_ok=True)
SAVE = {}
def bake(BK, kind, im, samples, **kw):
    log('bake', BK.name, kind, im.name)
    scene.cycles.samples = samples
    target(BK, im); select_bake(BK, HIGHS)
    bpy.ops.object.bake(type=kind, use_selected_to_active=True, cage_extrusion=.012, max_ray_distance=.05, margin=8,
                        margin_type='EXTEND', use_clear=True, **kw)
def emit_pass(channel):
    for name, s in BAKE_SOCKETS.items():
        nt = bpy.data.materials[name].node_tree
        nt.links.new(s[channel], s['em'].inputs['Color'])
def save(im, name, grey=False):
    """PNG source for the SDK. Single-channel maps are written as 8-bit greyscale (the comptex GRAYSCALE inputs)."""
    p = os.path.join(TEX, name + '.png'); SAVE[name] = p
    if not grey:
        im.filepath_raw = p; im.file_format = 'PNG'; im.save(); return
    w, h = im.size; a = np.empty(w * h * 4, np.float32); im.pixels.foreach_get(a)
    g = (np.clip(a[0::4], 0, 1) * 255 + .5).astype(np.uint8).reshape(h, w)[::-1]     # Blender stores rows bottom-up
    chunk = lambda t, d: struct.pack('>I', len(d)) + t + d + struct.pack('>I', zlib.crc32(t + d))
    data = (b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', w, h, 8, 0, 0, 0, 0))
            + chunk(b'IDAT', zlib.compress(b''.join(b'\x00' + r.tobytes() for r in g), 9)) + chunk(b'IEND', b''))
    for k in range(5):      # Windows sometimes holds a just-replaced file for a moment (Errno 22/13): retry
        try:
            with open(p, 'wb') as f: f.write(data)
            return
        except OSError:
            if k == 4: raise
            time.sleep(1.5)
for o in HIGHS: o.hide_render = False
LOW.hide_render = True
for BK in BKS.values():
    BK.hide_render = False
    for k in ('visible_diffuse', 'visible_glossy', 'visible_shadow', 'visible_transmission', 'visible_volume_scatter'):
        setattr(BK, k, False)           # the game mesh must not occlude the high model's AO rays
for name, BK in BKS.items():
    pfx = name + '_'
    emit_pass('albedo'); im = image('albedo', True); bake(BK, 'EMIT', im, 4); save(im, pfx + 'albedo')
    emit_pass('metal'); im = image('metal', False); bake(BK, 'EMIT', im, 4); save(im, pfx + 'metal', True)
    emit_pass('rough'); im = image('rough', False); bake(BK, 'EMIT', im, 4); save(im, pfx + 'roughness', True)
    emit_pass('mask'); im = image('mask', False); bake(BK, 'EMIT', im, 4); save(im, pfx + 'colormask', True)
    im = image('normal', False); bake(BK, 'NORMAL', im, 8, normal_space='TANGENT'); save(im, pfx + 'normal')
    im = image('ao', False); bake(BK, 'AO', im, 16 if QUICK else 128); save(im, pfx + 'ao', True)
# plasma core: its own 1024 texture from the procedural source (not selected-to-active)
def core_textures():
    cres = max(256, min(RES, 2048) // 2)
    pm = PLASMA['mat']; core_ob.data.materials.append(pm); core_ob.active_material_index = 1
    for p in core_ob.data.polygons: p.material_index = 1
    def core_bake(sock, name, colour):
        pm.node_tree.links.new(sock, PLASMA['node'].inputs['Color'])
        im = bpy.data.images.new(name, cres, cres, alpha=False, float_buffer=False); im.colorspace_settings.name = 'sRGB' if colour else 'Non-Color'
        n = pm.node_tree.nodes.new('ShaderNodeTexImage'); n.image = im; pm.node_tree.nodes.active = n
        bpy.ops.object.select_all(action='DESELECT'); core_ob.select_set(True); bpy.context.view_layer.objects.active = core_ob
        scene.cycles.samples = 4
        bpy.ops.object.bake(type='EMIT', margin=8, use_clear=True)
        save(im, name, not colour)
    core_bake(PLASMA['albedo'], CORE + '_albedo', True)
    core_bake(PLASMA['em'], CORE + '_emissive', False)
    for p in core_ob.data.polygons: p.material_index = 0
    core_ob.data.materials.pop(index=1)
if core_ob: core_textures()

# ---------------------------------------------------------------- LODs and export
GAME = join([LOW, EMIT] + ([core_ob] if core_ob else []), 'GAME')
def dump(ob):
    me = ob.data; me.calc_loop_triangles()
    uv = me.uv_layers.active.data; nrm = me.corner_normals
    out = {g: {} for g in OFF}
    for t in me.loop_triangles:
        P = [me.vertices[v].co for v in t.vertices]
        cen = (P[0] + P[1] + P[2]) / 3; g = group_of(cen); sx = OFF[g]; sz = ZC if g != 'base' else 0
        mat = me.materials[t.material_index].name
        d = out[g].setdefault(mat, [])
        for li, p in zip(t.loops, P):
            n = nrm[li].vector
            d.extend([round(p.x - sx, 5), round(p.y, 5), round(p.z - sz, 5), round(n.x, 4), round(n.y, 4), round(n.z, 4),
                      round(uv[li].uv.x, 5), round(uv[li].uv.y, 5)])
    return out
lods = [dump(GAME)]
counts = [len(GAME.data.loop_triangles)]
def far_proxy():
    """LOD3 of the frame: a few closed solids (plinth, tower profiles, beam, bearings, pedestal, spindles).
    Decimating the detailed mesh collapses its separate plates into flat cards; this stays solid from every side.
    Each face takes one UV from the nearest baked metal surface, i.e. the local paint/gun colour."""
    from mathutils.bvhtree import BVHTree
    parts = far_base()
    def band(g, spec, n, a, seg):   # closed box-section ring band (armour and rim included)
        da, ri, ro = spec['d'] / 2 + spec['ta'], spec['R'] - spec['w'] / 2, spec['R'] + spec['w'] / 2 + spec['tw']
        return bm_lathe([(-da, ri), (da, ri), (da, ro), (-da, ro)], n, Vector((OFF[g], 0, ZC)), seg, ref=a)
    parts += [band(*b) for b in FAR_BANDS]
    bm = bmesh.new()
    for b in parts:
        me = bpy.data.meshes.new('t'); b.to_mesh(me); bm.from_mesh(me); bpy.data.meshes.remove(me); b.free()
    bmesh.ops.triangulate(bm, faces=bm.faces)
    me_g = GAME.data; me_g.calc_loop_triangles(); uvg = me_g.uv_layers.active
    mi = [i for i, m in enumerate(me_g.materials) if m.name in METALS]
    tris = [t for t in me_g.loop_triangles if t.material_index in mi]     # rings sit 10 m apart, so the nearest hit stays in the same piece
    tree = BVHTree.FromPolygons([v.co for v in me_g.vertices], [tuple(t.vertices) for t in tris])
    uvl = bm.loops.layers.uv.new(uvg.name)
    for f in bm.faces:
        loc, _, k, _ = tree.find_nearest(f.calc_center_median()); t = tris[k]
        P = [me_g.vertices[v].co for v in t.vertices]
        a, b, c = P; v0, v1, v2 = b - a, c - a, loc - a
        d00, d01, d11, d20, d21 = v0.dot(v0), v0.dot(v1), v1.dot(v1), v2.dot(v0), v2.dot(v1); den = d00 * d11 - d01 * d01 or 1e-12
        wb = (d11 * d20 - d01 * d21) / den; wc = (d00 * d21 - d01 * d20) / den; wa = 1 - wb - wc
        U = [uvg.data[li].uv for li in t.loops]; uv = U[0] * wa + U[1] * wb + U[2] * wc
        for l in f.loops: l[uvl].uv = uv
        f.material_index = METALS.index(me_g.materials[t.material_index].name)
    ob = new_obj(bm, 'FAR', 'LOW')
    for name in METALS: ob.data.materials.append(low_material(name))
    return ob
for q, ratio in ((1, .26), (2, .11), (3, None)):    # SDK area budgets (37 m²): base LOD1 6930, LOD2 2963
    bpy.ops.object.select_all(action='DESELECT'); GAME.select_set(True); bpy.context.view_layer.objects.active = GAME
    bpy.ops.object.duplicate(); L_ = bpy.context.active_object
    if ratio is None:   # far LOD: closed proxies only (decimation tears thin plates and ring bands into gapped cards) + low core
        lo = [core(8, 5)] if core_ob else []
        for o in lo: o.data.materials.clear(); o.data.materials.append(L_.data.materials[CORE])
        bpy.data.objects.remove(L_); L_ = join(lo + [far_proxy()], 'LOD3') if lo else far_proxy()
    else:
        dm = L_.modifiers.new('dec', 'DECIMATE'); dm.ratio = ratio; dm.use_collapse_triangulate = True
    apply_all(L_); finish_game(L_); harden(L_); flat_report(L_, 'LOD%d' % q)
    lods.append(dump(L_)); counts.append(len(L_.data.loop_triangles)); bpy.data.objects.remove(L_)
os.makedirs(os.path.dirname(OUT_JSON), exist_ok=True)
with open(OUT_JSON, 'w') as f:
    json.dump({'format': 'p3 n3 uv2 per corner, triangles; rings about the pivot', 'zc': ZC, 'rings': {str(k + 1): r for k, r in enumerate(RINGS)},
               'stacks': stacks, 'terminal': TERMINAL_BOX or None, 'lods': lods}, f, separators=(',', ':'))
print('game triangles per LOD', counts)
print('textures', sorted(SAVE))
if opt('--blend'):
    bpy.ops.wm.save_as_mainfile(filepath=os.path.abspath(opt('--blend')))

