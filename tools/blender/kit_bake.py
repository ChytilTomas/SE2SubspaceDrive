# Shared bake pipeline (exec'd after the variant geometry): game mesh, UV sharing and atlases, bakes, LODs, JSON.
# ---------------------------------------------------------------- game mesh: apply, triangulate, smooth by angle
def apply_all(ob):
    bpy.context.view_layer.objects.active = ob
    for m in list(ob.modifiers): bpy.ops.object.modifier_apply(modifier=m.name)

def apply_many(objs):
    """apply_all for a list, through one scene evaluation: an operator call per object re-evaluates the whole scene each time (minutes)."""
    bpy.context.view_layer.update(); dg = bpy.context.evaluated_depsgraph_get()
    done = [(o, bpy.data.meshes.new_from_object(o.evaluated_get(dg), preserve_all_data_layers=True, depsgraph=dg)) for o in objs if o.modifiers]
    for o, me in done: o.modifiers.clear(); o.data = me

def join(objs, name):
    bpy.ops.object.select_all(action='DESELECT')
    for o in objs: o.select_set(True)
    bpy.context.view_layer.objects.active = objs[0]; bpy.ops.object.join()
    ob = bpy.context.active_object; ob.name = name; return ob

CAGE, RAY = globals().get('CAGE', .012), globals().get('RAY', .05)      # m: bake rays start this far outside the game mesh and reach this deep
SMOOTH = globals().get('SMOOTH', 35)       # degrees: sharper edges split the normals (a variant may lower it)
def finish_game(ob, angle=SMOOTH):
    me = ob.data
    bm = bmesh.new(); bm.from_mesh(me)
    bmesh.ops.triangulate(bm, faces=bm.faces, quad_method='BEAUTY', ngon_method='BEAUTY')
    bm.to_mesh(me); bm.free()
    for p in me.polygons: p.use_smooth = True
    me.set_sharp_from_angle(angle=math.radians(angle))

apply_many(LOWS + EMITS)
if '--nocheck' in ARGV: log('kit_check skipped: run --conn beside this')
else: exec(open(os.path.join(KIT, 'kit_check.py'), encoding='utf-8').read())
if '--tally' in ARGV:     # triangle cost per source line (game mesh), to steer LOD0 budget work
    from collections import Counter
    T = Counter(); G = Counter()
    for o in LOWS + EMITS:
        n = sum(len(p.vertices) - 2 for p in o.data.polygons); T[(o.get('src', 'emit'), o['grp'])] += n; G[o['grp']] += n
    for (src, g), n in T.most_common(45): print('TALLY', src, g, n)
    print('TALLY groups', dict(G), 'core', sum(len(p.vertices) - 2 for p in core_ob.data.polygons) if core_ob else 0); sys.exit(0)
SHARING = globals().get('SHARING', True)
# ---- exact copies: every part that is a rigid (or mirrored) copy of an earlier one becomes precisely that, corner for corner, and later takes its texels.
# TWIN[pid] = (master pid, R, t): x_copy = R @ x_master + t. Parts are built by the same calls, so copies list their vertices in the same order.
def fit(A, B):
    """Rotation or mirror and shift that take the points A to B, or None."""
    a, b = A.mean(0), B.mean(0); U_, S_, Vt = np.linalg.svd((A - a).T @ (B - b)); best = None
    for d in (1, -1):
        D = np.diag((1, 1, d * np.sign(np.linalg.det(Vt.T @ U_.T)) or 1)); R = Vt.T @ D @ U_.T; e = np.abs((A - a) @ R.T + b - B).max()
        if best is None or e < best[0] - 1e-5: best = (e, R, b - R @ a)
    return best if best[0] < 2e-4 else None
def split_part(ob):
    """Cut a large part at the symmetry planes it spans, so its halves can share texels (a face across the plane is its own mirror image)."""
    me = ob.data; V = np.empty(len(me.vertices) * 3); me.vertices.foreach_get('co', V); V = V.reshape(-1, 3); g = ob['grp']; C = (OFF[g], 0, ZC)
    if sum(p.area for p in me.polygons) < SPLIT_AREA: return
    planes = [k for k in range(2 if g == 'base' else 3) if V[:, k].min() < C[k] - .004 and V[:, k].max() > C[k] + .004]
    if not planes: return
    bm = bmesh.new(); bm.from_mesh(me)
    for k in planes:
        no = Vector((0, 0, 0)); no[k] = 1; bmesh.ops.bisect_plane(bm, geom=list(bm.verts) + list(bm.edges) + list(bm.faces), plane_co=C, plane_no=no, dist=1e-5)
    bm.to_mesh(me); bm.free()
TWIN, PART_BOOST, SPLIT_AREA = {}, {}, globals().get('SPLIT_AREA', .02 * (H / .75) ** 2)
def twins():
    kinds = {}; n_tri = lambda me: sum(len(p.vertices) - 2 for p in me.polygons)
    for i, o in enumerate(LOWS):
        me = o.data; tile = me.materials[0].name != METAL; PART_BOOST[i] = o.get('boost', 1)
        V = np.empty(len(me.vertices) * 3); me.vertices.foreach_get('co', V); V = V.reshape(-1, 3); src = o.get('src', 0); hit = None
        if SHARING and not tile:
            for j, W in kinds.get((len(V), len(me.polygons), o.get('boost', 1)), ()):
                hit = fit(W, V)
                if hit: break
        if hit:
            _, R, t_v = hit; new = LOWS[j].data.copy(); new.transform(Matrix([[*map(float, R[k]), float(t_v[k])] for k in range(3)] + [[0, 0, 0, 1]]))
            if np.linalg.det(R) < 0: new.flip_normals()
            o.data = new; TWIN[i] = (j, Matrix(R.tolist()), Vector(t_v.tolist()))
        else:
            kinds.setdefault((len(V), len(me.polygons), o.get('boost', 1)), []).append((i, V))
            if SHARING and not tile: split_part(o)
            bm = bmesh.new(); bm.from_mesh(o.data); bmesh.ops.triangulate(bm, faces=bm.faces, quad_method='BEAUTY', ngon_method='BEAUTY'); bm.to_mesh(o.data); bm.free()
        for nm, v in (('src', src), ('pid', i), ('tile', int(tile))):
            at_ = o.data.attributes.get(nm) or o.data.attributes.new(nm, 'INT', 'FACE'); at_.data.foreach_set('value', [v] * len(o.data.polygons))
    log('parts %d, of them exact copies %d' % (len(LOWS), len(TWIN)))
twins()
LOW = join(LOWS, 'LOW_METAL'); finish_game(LOW)
def round_tiles(ob):
    """Tiled copper has no baked normals to round it: smooth its coarse edges."""
    me = ob.data; tl = me.attributes['tile'].data; ef = {}
    for p in me.polygons:
        if tl[p.index].value:
            for li in p.loop_indices: ef.setdefault(me.loops[li].edge_index, []).append(p.normal)
    for e, n in ef.items():
        if len(n) == 2 and n[0].dot(n[1]) > .3: me.edges[e].use_edge_sharp = False
EMIT = join(EMITS, 'LOW_EMIT'); finish_game(EMIT)
if core_ob: finish_game(core_ob, 80)

exec(open(os.path.join(ROOT, 'tools', 'blender', 'uv_pack.py'), encoding='utf-8').read())
def unwrap(ob, margin, after_project=None, pack=True):
    bpy.ops.object.select_all(action='DESELECT'); ob.select_set(True); bpy.context.view_layer.objects.active = ob
    bpy.ops.object.mode_set(mode='EDIT'); bpy.ops.mesh.select_all(action='SELECT')
    bpy.ops.uv.smart_project(angle_limit=math.radians(60), island_margin=margin, area_weight=0.0, scale_to_bounds=False)
    if after_project:
        bpy.ops.object.mode_set(mode='OBJECT'); after_project(ob); bpy.ops.object.mode_set(mode='EDIT'); bpy.ops.uv.select_all(action='SELECT')
    if pack: bpy.ops.uv.pack_islands(rotate=True, rotate_method='ANY', shape_method='CONCAVE', margin_method='FRACTION', margin=margin)   # fixed gap, not per island
    bpy.ops.object.mode_set(mode='OBJECT')

# ---- texel budget (quality standard: <= 3.5 mm/texel on prominent surfaces, details >= 3 texels)
from mathutils.bvhtree import BVHTree
from mathutils import kdtree
SYMDBG = {int(x): 6 for x in opt('--symdbg').split(',')} if opt('--symdbg') else {}
FAN = [Vector(v).normalized() for v in ((0, 0, 1), (.7, 0, .7), (-.7, 0, .7), (0, .7, .7), (0, -.7, .7), (.75, .55, .3), (-.75, .55, .3), (-.55, -.75, .3), (.55, -.75, .3))]
def out_of_sight(me, tree, gone):
    """Faces no straight line from outside the block reaches (nobody can see them and no sun lights them), and attribute 'dim' = 1 on those seen only through slits."""
    def sphere(m, o): return [Vector((math.cos(k * 2.399963 + o) * math.sqrt(1 - z * z), math.sin(k * 2.399963 + o) * math.sqrt(1 - z * z), z)) for k in range(m) for z in [(k + .5) / m]]
    few, many = [sphere(24, o) for o in (0, .8, 1.6, 2.4)], [sphere(128, o) for o in (0, .7, 1.4, 2.1, 2.8, 3.5, 4.2)]; found, dim, a_dim = [], [0] * len(me.polygons), 0; step = .16 * H / 2.5
    for p in me.polygons:
        if p.index in gone: continue
        n = p.normal; a = perp(n); b = n.cross(a); V = [me.vertices[v].co for v in p.vertices]; c = p.center
        def free(pts, sets, first):
            hit = tot = 0
            for i, q in enumerate(pts):
                q = q + n * .0008
                for d in sets[i % len(sets)]:
                    tot += 1
                    if tree.ray_cast(q, a * d.x + b * d.y + n * d.z, 9.0)[0] is None:
                        if first: return 1
                        hit += 1
            return hit / tot
        k = min(8, int(max((V[i] - V[i - 1]).length for i in range(len(V))) / step))
        grid = [c] + [c.lerp(v, .6) for v in V] + ([V[0].lerp(V[j], (x + .5) / k).lerp(V[0].lerp(V[j + 1], (x + .5) / k), (y + .5) / k) for j in range(1, len(V) - 1) for x in range(k) for y in range(k)] if k > 1 else [])
        f = free(grid, few, False)
        if f == 0 and not free(grid + [c.lerp(v, .95) for v in V] + [V[i].lerp(V[i - 1], .5).lerp(c, .04) for i in range(len(V))], many, True): found.append(p.index)
        elif f < .045: dim[p.index] = 1; a_dim += p.area
    me.attributes.new('dim', 'INT', 'FACE').data.foreach_set('value', dim)
    log('faces out of sight from every side', len(found), 'area %.2f m2; seen only through slits %d, %.2f m2' % (sum(me.polygons[i].area for i in found), sum(dim), a_dim)); return found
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
    # faces in a gap of a few millimetres (fin ends under a plate): something close in front of every point, whichever way one looks
    shut, gone, reach = [], set(hide), .022 * H / .75
    for p in me.polygons:
        if p.index in gone: continue
        n = p.normal; a = perp(n); b = n.cross(a); V = [me.vertices[v].co for v in p.vertices]
        if all(tree.ray_cast(q + n * .0004, a * d.x + b * d.y + n * d.z, reach)[0] is not None for q in [p.center] + [p.center.lerp(v, k) for v in V for k in (.5, .93)] for d in FAN): shut.append(p.index)
    log('faces shut in narrow gaps', len(shut), 'area %.2f m2' % sum(me.polygons[i].area for i in shut)); hide += shut
    if globals().get('PLAIN'): hide += out_of_sight(me, tree, set(hide))
    area = sum(me.polygons[i].area for i in hide)
    bm = bmesh.new(); bm.from_mesh(me); bm.faces.ensure_lookup_table()
    bmesh.ops.delete(bm, geom=[bm.faces[i] for i in hide], context='FACES'); bm.to_mesh(me); bm.free()
    log('hidden faces removed', len(hide), 'area %.2f m2' % area)
def best_rect(ok):
    """Largest all-true rectangle of a boolean grid: (cells, i0, j0, i1, j1), ends exclusive."""
    h, best = [0] * ok.shape[1], (0,)
    for i, row in enumerate(ok.tolist()):
        st = []
        for j in range(len(h) + 1):
            if j < len(h): h[j] = h[j] + 1 if row[j] else 0
            c, s = h[j] if j < len(h) else 0, j
            while st and st[-1][1] >= c:
                s, k = st.pop(); a = k * (j - s)
                if a > best[0]: best = (a, i + 1 - k, s, i + 1, j)
            st.append((s, c))
    return best
TILE_MATS = {'H_paint': 'GenPaint', 'H_gun': 'GenGunmetal', 'H_steel': 'GenSteel'}
def tile_plain(ob, hm):
    """The plain middle of large plates takes a tiling material of the family (1 m per tile) and leaves the atlas: only where the bake source shows nothing but the
    bare plate, unshadowed. Edges, seams, fasteners and labels stay baked, and their texels get the space. Copies and mirror images are cut alike, so they still share."""
    from mathutils.geometry import delaunay_2d_cdt
    me = ob.data; q_ = H / 2.5; g, amin = .03 * q_, .10 * q_ * q_; reach = .14 * H
    n_ = lambda a, k, c, t=np.float32: (lambda v: (a.foreach_get(k, v), v.reshape(-1, c) if c > 1 else v)[1])(np.empty(len(a) * c, t))
    hv, he, hn, le, lt = n_(hm.vertices, 'co', 3), n_(hm.edges, 'vertices', 2, np.int32), n_(hm.polygons, 'normal', 3), n_(hm.loops, 'edge_index', 1, np.int32), n_(hm.polygons, 'loop_total', 1, np.int32)
    ln = np.repeat(hn, lt, 0); cnt = np.bincount(le, minlength=len(he)); s = np.stack([np.bincount(le, ln[:, k], len(he)) for k in range(3)], 1)
    hard = (cnt != 2) | (np.linalg.norm(s, axis=1) < cnt * .99999); a, b = hv[he[hard, 0]], hv[he[hard, 1]]      # every edge that is not just a seam within one flat face
    k = np.maximum(1, np.ceil(np.linalg.norm(b - a, axis=1) / (g / 2)).astype(int)); i = np.repeat(np.arange(len(k)), k); t = (np.arange(k.sum()) - np.repeat(np.cumsum(k) - k, k) + .5) / k[i]
    marks = np.concatenate([a + 0, b, a[i] + (b - a)[i] * t[:, None]])
    htree = BVHTree.FromPolygons([v.co for v in hm.vertices], [tuple(p.vertices) for p in hm.polygons]); hid = [d.value for d in hm.attributes['hid'].data]; names = [m.name if m else '' for m in hm.materials]
    cn = np.empty(len(hm.loops) * 3, np.float32); hm.corner_normals.foreach_get('vector', cn); bent = np.bincount(np.repeat(np.arange(len(lt)), lt), ((cn.reshape(-1, 3) * ln).sum(1) < .9998), len(lt)) > 0      # shaded round a bend
    rf = planar_regions(me)[0]; pid = [d.value for d in me.attributes['pid'].data]; tl = me.attributes['tile'].data; reg = {}
    for p in me.polygons:
        if not tl[p.index].value and PART_BOOST[pid[p.index]] == 1 and group_of(p.center) == 'base': reg.setdefault((rf[p.index], pid[p.index], p.center.x > 0, p.center.y > 0), []).append(p.index)
    bm = bmesh.new(); bm.from_mesh(me); bm.faces.ensure_lookup_table(); F = list(bm.faces); uvl = bm.loops.layers.uv.active or bm.loops.layers.uv.new('UVMap'); at = {k: bm.faces.layers.int[k] for k in ('src', 'pid', 'tile', 'dim')}
    slot = {}; calm, done, area, total = set(), [], {}, 0; why, gone_ = {}, [0]; note = lambda k, a_: why.__setitem__(k, why.get(k, 0) + a_)
    from collections import Counter; why2 = Counter()
    def plain(q, n, a, b):      # material and part under a sample, None where anything else shows
        loc, hn_, j, d = htree.ray_cast(q + n * .008, -n, .012)
        if loc is None or abs(d - .008) > .0012 or hn_.dot(n) < .9995: why2['no hit' if loc is None else 'depth %s' % names[hm.polygons[j].material_index] if abs(d - .008) > .0012 else 'normal'] += 1; return None
        o_ = sum(htree.ray_cast(q + n * .004, a * d_.x + b * d_.y + n * d_.z, reach)[0] is not None for d_ in FAN); why2['blocked %d' % o_] += 1; why2['bent'] += int(bent[j])
        if bent[j]: return None
        why2[names[hm.polygons[j].material_index]] += 1
        if sum(htree.ray_cast(q + n * .004, a * d_.x + b * d_.y + n * d_.z, reach)[0] is not None for d_ in FAN) > 3: return None      # moderately shaded is fine: calm_ao fades the baked occlusion of these parts, the game adds its own
        return names[hm.polygons[j].material_index], hid[j]
    ltree = BVHTree.FromPolygons([v.co for v in me.vertices], [tuple(p.vertices) for p in me.polygons]); DIRS = [Vector((math.cos(k * 2.4) * math.sqrt(1 - z * z), math.sin(k * 2.4) * math.sqrt(1 - z * z), z)) for k in range(28) for z in [(k + .5) / 28]]
    def covered(q, n, a, b, e):      # other parts stand on this cell: no line from any of its points gets out
        D = [a * d.x + b * d.y + n * d.z for d in DIRS]
        for x, y in ((0, 0), (.7, .7), (-.7, .7), (.7, -.7), (-.7, -.7), (1, 0), (-1, 0), (0, 1), (0, -1)):
            o = q + a * x * e + b * y * e + n * .0008; h = ltree.ray_cast(o, n, 9.0)
            if h[0] is None: return False
            if h[1].dot(n) > .2: continue       # inside another closed solid: one ray tells
            if any(ltree.ray_cast(o, d, 9.0)[0] is None for d in D): return False
        return True
    def put(tris, idx, n, mat):
        f0 = F[idx[0]]; keep = f0[at['src']], f0[at['pid']], f0.material_index, min(F[i][at['dim']] for i in idx); vs = {}; own = [v for i in idx for v in F[i].verts]; [bm.faces.remove(F[i]) for i in idx]
        def vert(c):
            k = tuple(round(x, 4) for x in c)
            if k not in vs: v = min(own, key=lambda v: (v.co - c).length_squared); vs[k] = v if (v.co - c).length < 6e-4 else bm.verts.new(c)
            return vs[k]
        ax = Y if abs(n.z) > .75 else Z; ax = (ax - n * ax.dot(n)).normalized(); bx = n.cross(ax)
        for co, tile in tris:
            if tile == 2: gone_[0] += (co[1] - co[0]).cross(co[2] - co[0]).length / 2; continue
            V = [vert(c) for c in co]
            if len(set(V)) < 3: continue
            if (V[1].co - V[0].co).cross(V[2].co - V[0].co).dot(n) < 0: V.reverse()
            f = bm.faces.new(V); f.smooth = True; f[at['src']], f[at['pid']], f[at['tile']], f.material_index = keep[0], keep[1], int(tile == 1), keep[2]; f[at['dim']] = keep[3]
            if tile:
                if mat not in slot: me.materials.append(low_material(TILE_MATS[mat])); slot[mat] = len(me.materials) - 1
                f.material_index = slot[mat]; f.normal_update(); area[TILE_MATS[mat]] = area.get(TILE_MATS[mat], 0) + f.calc_area()
                for l in f.loops: l[uvl].uv = (l.vert.co.dot(ax), l.vert.co.dot(bx))
    for key in sorted(reg, key=lambda k: (k[1] in TWIN, -k[2], -k[3], k[1], k[0])):
        idx = reg[key]; ar = sum(me.polygons[i].area for i in idx)
        if ar < amin: continue
        total += ar; n = me.polygons[idx[0]].normal.copy(); cen = sum((me.polygons[i].center * me.polygons[i].area for i in idx), Vector()) / ar
        pts = [me.vertices[v].co for i in idx for v in me.polygons[i].vertices]; tree = BVHTree.FromPolygons(pts, [(3 * i, 3 * i + 1, 3 * i + 2) for i in range(len(pts) // 3)]) if len(pts) == 3 * len(idx) else BVHTree.FromPolygons([v.co for v in me.vertices], [tuple(me.polygons[i].vertices) for i in idx])
        inside = lambda q: tree.ray_cast(q + n * .002, -n, .004)[0] is not None
        a = perp(n); b = n.cross(a); hit = None
        for m in done:      # an image of a plate already cut: the same cut, if it is as plain here
            if abs(m['area'] - ar) > 2e-4 * max(1, ar) or m['n_idx'] != len(idx): continue
            tw, tm = TWIN.get(key[1]), m['pid']; C, Rs = SYM['base']
            for R, t_ in ([(tw[1], tw[2])] if tw and tw[0] == tm else []) + [(R, C - R @ C) for R in Rs]:
                if (R @ m['cen'] + t_ - cen).length < 5e-4 and (R @ m['n']).dot(n) > .9999: hit = (m, R, t_); break
            if hit: break
        if hit:
            m, R, t_ = hit; S = [plain(R @ q + t_, n, a, b) for q in m['probe']]
            if all(x and x[0] == m['mat'] for x in S) and all(covered(R @ q + t_, n, a, b, m['e']) for q in m['under']): put([([R @ c + t_ for c in co], tile) for co, tile in m['tris']], idx, n, m['mat']); calm |= {x[1] for x in S}; continue
        edges = {}; [edges.setdefault(tuple(sorted((v, w))), []).append((v, w)) for i in idx for v, w in zip(me.polygons[i].vertices, [*me.polygons[i].vertices[1:], me.polygons[i].vertices[0]])]
        rim = [e[0] for e in edges.values() if len(e) == 1]; co = lambda v: me.vertices[v].co
        e1 = max((co(w) - co(v) for v, w in rim), key=lambda d: round(d.length, 4)).normalized(); e2 = n.cross(e1); O = cen
        P2 = np.array([((c - O).dot(e1), (c - O).dot(e2)) for c in pts]); lo, hi = P2.min(0), P2.max(0); N = np.maximum(1, np.floor((hi - lo) / g).astype(int)); st = (hi - lo) / N
        if (hi - lo).min() < 4 * g: continue
        at3 = lambda u, v: O + e1 * float(u) + e2 * float(v); En, E1, E2, O_ = (np.array(v) for v in (n, e1, e2, O))
        d = marks - O_; w = d @ En; near = (w > -.003) & (w < .02); d = d[near]; uv = np.stack([d @ E1, d @ E2], 1); c = np.floor((uv - lo) / st).astype(int); c = c[((c >= 0) & (c < N)).all(1)]; ok = np.ones(N, bool); ok[c[:, 0], c[:, 1]] = False
        note('cells without an edge', float(ok.sum()) * st[0] * st[1]); corner = [[inside(at3(*(lo + st * (i, j) + (st * .02) * (1 if i == 0 else -1 if i == N[0] else 0, 1 if j == 0 else -1 if j == N[1] else 0)))) for j in range(N[1] + 1)] for i in range(N[0] + 1)]; mats = {}
        for i in range(N[0]):
            for j in range(N[1]):
                if not ok[i, j]: continue
                x = corner[i][j] and corner[i + 1][j] and corner[i][j + 1] and corner[i + 1][j + 1] and plain(at3(*(lo + st * (i + .5, j + .5))), n, a, b); ok[i, j] = bool(x) and x[0] in TILE_MATS
                if ok[i, j]: mats[i, j] = x
        note('cells free of detail', float(ok.mean()) * 0 + len(mats) * st[0] * st[1])
        und = np.zeros(N, bool); e_ = float(st.max()) * .7
        for i in range(N[0]):
            for j in range(N[1]):
                if (i, j) not in mats and corner[i][j] and corner[i + 1][j] and corner[i][j + 1] and corner[i + 1][j + 1]: und[i, j] = covered(at3(*(lo + st * (i + .5, j + .5))), n, a, b, e_)
        note('covered cells', float(und.sum()) * st[0] * st[1])
        if not mats and not und.any(): continue
        mat = Counter(x[0] for x in mats.values()).most_common(1)[0][0] if mats else None
        for (i, j), x in mats.items():
            if x[0] != mat: ok[i, j] = False
        rects, probe, under, kinds = [], [], [], []; free_ = float(ok.sum()) * st[0] * st[1]
        while len(rects) < 7:
            r, r2 = best_rect(ok), best_rect(und); k_ = 2 if r2[0] > r[0] else 1; r = max(r, r2); G_ = und if k_ == 2 else ok
            if r[0] * st[0] * st[1] < amin * .6 or min((r[3] - r[1]) * st[0], (r[4] - r[2]) * st[1]) < .09 * q_: break
            rects.append((lo + st * r[1:3], lo + st * r[3:5])); kinds.append(k_); Q = [at3(*(lo + st * (i + .5, j + .5))) for i in range(r[1], r[3]) for j in range(r[2], r[4])]
            if k_ == 2: under += Q
            else: probe += Q; calm |= {mats[i, j][1] for i in range(r[1], r[3]) for j in range(r[2], r[4])}
            for G_ in (ok, und): G_[max(0, r[1] - 1):r[3] + 1, max(0, r[2] - 1):r[4] + 1] = False
        if ar > .6 * q_ * q_: log('REGION line %d part %d n %s at %s: %.2f m2, no edge+open %.2f, one material %.2f, tiled %.2f' % (me.attributes['src'].data[idx[0]].value, key[1], tuple(round(x, 1) for x in n), tuple(round(x, 1) for x in cen), ar, len(mats) * st[0] * st[1], free_, sum(float(np.prod(r1 - r0)) for r0, r1 in rects)) + ' covered %.2f' % (und.sum() * st[0] * st[1]))
        if not rects: continue
        ids = sorted({v for e in rim for v in e}); no = {v: k for k, v in enumerate(ids)}; V2 = [Vector(((co(v) - O).dot(e1), (co(v) - O).dot(e2))) for v in ids]; E_ = [(no[v], no[w]) for v, w in rim]
        for (u0, v0), (u1, v1) in rects: k = len(V2); V2 += [Vector((float(x), float(y))) for x, y in ((u0, v0), (u1, v0), (u1, v1), (u0, v1))]; E_ += [(k, k + 1), (k + 1, k + 2), (k + 2, k + 3), (k + 3, k)]
        W, _, T, *_ = delaunay_2d_cdt(V2, E_, [], 0, 1e-6); tris = []
        for f in T:
            c = sum((W[i] for i in f), Vector((0, 0))) / 3
            if abs((W[f[1]] - W[f[0]]).cross(W[f[2]] - W[f[0]])) < 2e-9 or not inside(at3(c.x, c.y)): continue
            tris.append(([at3(*W[i]) for i in f], next((k_ for k_, (r0, r1) in zip(kinds, rects) if r0[0] < c.x < r1[0] and r0[1] < c.y < r1[1]), 0)))
        got = sum((x[1] - x[0]).cross(x[2] - x[0]).length / 2 for x, _ in tris); assert abs(got - ar) < 1e-3 * ar + 1e-4, ('region lost area', ar, got, key)
        done.append(dict(area=ar, n_idx=len(idx), cen=cen, n=n, pid=key[1], tris=tris, probe=probe, under=under, e=e_, mat=mat)); put(tris, idx, n, mat)
    before = len(F); bmesh.ops.delete(bm, geom=[e for e in bm.edges if not e.link_faces], context='EDGES'); bmesh.ops.delete(bm, geom=[v for v in bm.verts if not v.link_faces], context='VERTS')
    after = len(bm.faces); bm.to_mesh(me); bm.free()
    at_ = hm.attributes.new('calm', 'FLOAT', 'FACE'); at_.data.foreach_set('value', [float(h_ in calm) for h_ in hid]); td = hm.attributes.get('tdev')
    if td: v = np.empty(len(hid), np.float32); td.data.foreach_get('value', v); v[np.isin(hid, list(calm))] = 0; td.data.foreach_set('value', v)
    log('WHY2', why2.most_common(30))
    note('covered area removed', gone_[0])
    log('TILED plain plate middles', {k: round(v, 1) for k, v in area.items()}, 'm2 of %.1f m2 in large faces; %d parts, faces %d -> %d; %s' % (total, len(calm), before, after, {k: round(float(v), 1) for k, v in why.items()}))
# axis sign flips (mirrors and 180-degree turns) that may map a group onto itself; share_map keeps only exact geometric matches.
# Mirrored islands are safe: the SDK stores the tangent handedness (ModelAssetProcessorUtils.CreateAlteredTangents, W sign).
_F = [(a, b, c) for a in (1, -1) for b in (1, -1) for c in (1, -1)][1:]
_dg = lambda f: Matrix(((f[0], 0, 0), (0, f[1], 0), (0, 0, f[2])))
_Q = [_dg(f) @ Matrix(((0, -1, 0), (1, 0, 0), (0, 0, 1))) for f in [(1, 1, 1)] + _F] if globals().get('QUARTER') else []      # QUARTER: four equal sides round z
SYM = {g: (Vector((0, 0, 0)), [_dg(f) for f in _F if f[2] == 1 or _Q] + _Q) if g == 'base' else (Vector((OFF[g], 0, ZC)), [_dg(f) for f in _F] + _Q) for g in OFF}
def share_map(ob):
    """Faces that are 180-degree copies of another face take that face's UVs (texture shared). Returns {slave loop: master loop}."""
    me = ob.data; key = lambda v: (round(v.x, 4), round(v.y, 4), round(v.z, 4))
    pid = [d.value for d in me.attributes['pid'].data]; tile = [d.value for d in me.attributes['tile'].data]
    # a face's way to its master: x -> R @ x + t. First the part's own master copy, for the rest the group's symmetry
    twin, best = {}, {}
    for p in me.polygons:
        i = p.index
        if tile[i]: best[i] = twin[i] = None; continue
        tw = TWIN.get(pid[i]); twin[i] = (tw[1].transposed(), tw[1].transposed() @ -tw[2]) if tw else None
        C, Rs = SYM[group_of(p.center)]; kb, Tb = key(p.center), None
        for R in Rs:
            t = C - R @ C; k = key(R @ p.center + t)
            if k > kb: kb, Tb = k, (R, t)
        best[i] = Tb
    hm = HIGHS[0].data
    htree = BVHTree.FromPolygons([v.co for v in hm.vertices], [tuple(q.vertices) for q in hm.polygons])
    hmat = [q.material_index for q in hm.polygons]
    def probe(o, n):
        loc, hn, i, d = htree.ray_cast(o + n * CAGE, -n, CAGE + RAY)      # what the bake sees
        return None if loc is None else (d, hn, hmat[i])
    def openness(q, n, a, b): return sum(htree.ray_cast(q + n * .004, a * d.x + b * d.y + n * d.z, AO_REACH)[0] is None for d in FAN) / len(FAN)
    AO_REACH = .14 * H; LIT = globals().get('LIT_TOL', .3)
    def high_symmetric(p, R, t):
        """The bake source under face p must look the same under R (sampled every 1.5 cm like a bake ray: depth, normal,
        material), or the shared copy would show detail that is not there."""
        P = [me.vertices[v].co for v in p.vertices]; n = p.normal; Rn = R @ n
        a_ = perp(n); b_ = n.cross(a_); lit = p.area > 4e-5 * H * H and PART_BOOST[pid[p.index]] == 1      # and be as open or as shadowed there
        k = max(1, min(40, int(max((P[a] - P[b]).length for a, b in ((0, 1), (1, 2), (2, 0))) / .015)))
        st = max(1, (k + 1) // 6)
        for i in range(k + 1):
            for j in range(k + 1 - i):
                q = P[0] + (P[1] - P[0]) * ((i + .33) / (k + 1)) + (P[2] - P[0]) * ((j + .33) / (k + 1))
                if lit and i % st == st // 2 and j % st == st // 2 and abs(openness(q, n, a_, b_) - openness(R @ q + t, Rn, R @ a_, R @ b_)) > LIT: return False
                a, b = probe(q, n), probe(R @ q + t, Rn)
                bad = (a is None) != (b is None) or (a and (abs(a[0] - b[0]) > .0008 or a[2] != b[2] or (R @ a[1]).dot(b[1]) < .98))
                if bad:
                    if SYMDBG and me.attributes['src'].data[p.index].value in SYMDBG and SYMDBG[me.attributes['src'].data[p.index].value] > 0:
                        SYMDBG[me.attributes['src'].data[p.index].value] -= 1; log('SYMDBG', me.attributes['src'].data[p.index].value, tuple(round(x, 3) for x in q), a and (round(a[0], 4), tuple(round(x, 2) for x in a[1]), a[2]), b and (round(b[0], 4), tuple(round(x, 2) for x in b[1]), b[2]))
                    return False
        return True
    kd = kdtree.KDTree(len(me.loops))
    for l in me.loops: kd.insert(me.vertices[l.vertex_index].co, l.index)
    kd.balance()
    lface = [0] * len(me.loops)
    for p in me.polygons:
        for li in p.loop_indices: lface[li] = p.index
    m, odd, slave, unlike = {}, [0, 0, 0], {}, set()
    for stage in (twin, best):
      for p in me.polygons:
        if stage[p.index] is None or p.index in slave: continue
        R, t_ = stage[p.index]; nt = R @ p.normal; got = {}
        if not high_symmetric(p, R, t_): unlike.add(p.index); continue
        # masters: faces of the master copy in the first round; in the second, faces that lead nowhere themselves
        ok = (lambda f, mp=TWIN[pid[p.index]][0]: pid[f] == mp) if stage is twin else (lambda f: f not in slave and best[f] is None and not tile[f])
        for li in p.loop_indices:      # candidate master loops per corner, grouped by master face
            got[li] = {lface[j]: j for _, j, _ in kd.find_range(R @ me.vertices[me.loops[li].vertex_index].co + t_, 5e-4) if ok(lface[j]) and me.polygons[lface[j]].normal.dot(nt) > .995}
        faces = set.intersection(*(set(g) for g in got.values()))
        if faces:    # one master face for every corner: corners on a UV seam must not borrow a neighbouring island's UV
            f = min(faces); N = me.corner_normals
            # the shared normal map is read against the copy's own corner normals: they must mirror the master's
            if min((R @ N[li].vector).dot(N[g[f]].vector) for li, g in got.items()) < .9997: odd[0] += 1; odd[1] += p.area; odd[2] = max(odd[2], p.area); continue
            m.update({li: g[f] for li, g in got.items()}); slave[p.index] = f
    for li in m:      # a copy of a copy reads the first one
        while m[li] in m: m[li] = m[m[li]]
    if 'dim' in me.attributes:      # a texel shared with a well visible copy keeps its density
        dm = me.attributes['dim'].data
        for s_, f in slave.items():
            if not dm[s_].value: dm[f].value = 0
    U = {}
    for p in me.polygons:      # what stays unique, and why: no partner, or the partner's bake source looks different
        if tile[p.index] or p.normal.z < -.7: continue
        e = U.setdefault(me.attributes['src'].data[p.index].value, [0, 0, 0, 0]); e[0] += p.area
        if p.index not in slave: e[1] += p.area; e[2 if p.index in unlike else 3] += p.area * (twin[p.index] is not None or best[p.index] is not None)
    log('UNIQUE line: all / unique / unlike its partner / no partner face, m2; ' + ', '.join('%d: %.1f/%.1f/%.1f/%.1f' % (k, *v) for k, v in sorted(U.items(), key=lambda x: -x[1][1])[:22]))
    log('mirrored faces not shared, corner normals differ: %d, %.3f m2, largest %.3f m2' % tuple(odd))
    return m
def plain_normals(ob):
    bm = bmesh.new(); bm.from_mesh(ob.data)
    bmesh.ops.triangulate(bm, faces=[f for f in bm.faces if len(f.verts) > 3])
    bm.to_mesh(ob.data); bm.free()
    # plain normals, sharp by angle: flat faces stay exactly flat, so the baked normal map is flat there and shared copies
    # (other triangulation, mirrored) shade identically. The 8 mm chamfers carry the edge shading.
    bpy.context.view_layer.objects.active = ob; ob.select_set(True)
    if ob.data.has_custom_normals: bpy.ops.mesh.customdata_custom_splitnormals_clear()
    ob.data.set_sharp_from_angle(angle=math.radians(SMOOTH)); round_tiles(ob)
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
def harden(ob, lod=False):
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
            if lod and v.dot(fn[lface[li]]) < .7071: v = fn[lface[li]]     # a decimated fan folded over 45 degrees: shade the face flat
        out.append(v)
    me.normals_split_custom_set(out)
def flat_report(ob, label, min_area=.03, tol=1.0):
    """Every planar region of at least min_area m2 and 2 cm wide must shade flat: all its corner normals within tol degrees of the
    face normal."""
    me = ob.data; cn = me.corner_normals; rf, rarea, _, _, fn, efaces = planar_regions(me); worst = {}
    near = {}       # facets of a drum are meant to shade round: a region with a like-sized neighbour under 12 degrees away is one
    for fs in efaces.values():
        if len(fs) != 2: continue
        a, b = rf[fs[0]], rf[fs[1]]
        if a != b and fn[fs[0]].dot(fn[fs[1]]) > math.cos(math.radians(12)) and .25 < rarea[a] / max(rarea[b], 1e-9) < 4: near.setdefault(a, set()).add(b); near.setdefault(b, set()).add(a)
    src = me.attributes['src'].data if 'src' in me.attributes else None
    lo, hi = {}, {}         # region bounding boxes: chamfer strips (narrower than 2 cm) blend on purpose and are skipped
    for p in me.polygons:
        r = rf[p.index]
        for v in p.vertices:
            c = me.vertices[v].co
            lo[r] = Vector(map(min, lo.get(r, c), c)); hi[r] = Vector(map(max, hi.get(r, c), c))
    for p in me.polygons:
        r = rf[p.index]
        if near.get(r) or rarea[r] < min_area or rarea[r] / max((hi[r] - lo[r]).length, 1e-6) < .02: continue
        d = max(math.degrees(p.normal.angle(cn[li].vector, 0.0)) for li in p.loop_indices)
        if d > tol and d > worst.get(r, (0,))[0]: worst[r] = (d, rarea[r], tuple(round(x, 2) for x in p.center), src[p.index].value if src else -1)
    log('FLAT %s: %d planar regions of >= %.2f m2 shade more than %.1f deg off flat' % (label, len(worst), min_area, tol))
    for d, a, c, s_ in sorted(worst.values(), reverse=True)[:12 if label == 'game LOD0' else 3]: log('FLAT   %.1f deg  region %.3f m2 at %s line %d' % (d, a, c, s_))
    return len(worst)
def shrink_downward(ob, k=.5, k_under=.5):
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
def shrink_dim(ob, k=.5):
    """Islands seen only through slits get half density."""
    me = ob.data; bm = bmesh.new(); bm.from_mesh(me); bm.faces.ensure_lookup_table(); uvl = bm.loops.layers.uv.active; at = bm.faces.layers.int['dim']; seen, n, a_ = set(), 0, 0
    for f0 in bm.faces:
        if f0.index in seen: continue
        isl, st = [], [f0]; seen.add(f0.index)
        while st:
            f = st.pop(); isl.append(f)
            for l in f.loops:
                m = l.link_loop_radial_next
                if m is not l and m.face.index not in seen and (m.vert is l.link_loop_next.vert) and (l[uvl].uv - m.link_loop_next[uvl].uv).length < 1e-6 and (l.link_loop_next[uvl].uv - m[uvl].uv).length < 1e-6: seen.add(m.face.index); st.append(m.face)
        ar = sum(f.calc_area() for f in isl)
        if sum(f.calc_area() for f in isl if f[at]) < .7 * ar: continue
        L_ = [l for f in isl for l in f.loops]; c = sum((l[uvl].uv for l in L_), Vector((0, 0))) / len(L_); n += 1; a_ += ar
        for l in L_: l[uvl].uv = c + (l[uvl].uv - c) * k
    bm.to_mesh(me); bm.free(); log('islands at half density, seen only through slits', n, '%.1f m2' % a_)
def densities(ob):
    """UV scale per island before packing: fasteners and labels up, faces nobody looks at closely (undersides, SHRINK) down."""
    if globals().get('SHRINK', True): shrink_downward(ob)
    if 'dim' in ob.data.attributes: shrink_dim(ob)
    me = ob.data; uv = me.uv_layers.active.data; pid = me.attributes['pid'].data
    for p in me.polygons:
        k = PART_BOOST[pid[p.index].value]
        if k != 1:
            for i in p.loop_indices: uv[i].uv = uv[i].uv * k       # about the origin: whole islands scale alike, the packer moves them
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
    log('TEXEL mean %.0f px/m; largest lines' % (sum(e[1] for e in per.values()) / max(tot, 1e-9)), ', '.join('%d: %.2f m2 %.0f' % (k, e[0], e[1] / e[0]) for k, e in sorted(per.items(), key=lambda kv: -kv[1][0])[:14]))
    for s_, (a, ad, mn, lo) in sorted(per.items(), key=lambda kv: -kv[1][3]):
        if lo > .02: log('TEXEL below target: line %d  %.3f of %.3f m2 below, mean %.0f px/m, min %.0f' % (s_, lo, a, ad / a, mn))
    return 100 * ok / max(tot, 1e-9)

def tall_report(ob, high, cage=.012, reach=.03):
    """Detail that stands further off the game mesh than the bake cage: the rays start inside it and miss it. Area by line and detail material."""
    from mathutils.bvhtree import BVHTree
    hm = high.data; bvh = BVHTree.FromPolygons([v.co for v in hm.vertices], [p.vertices for p in hm.polygons]); me = ob.data; T = {}
    low = BVHTree.FromPolygons([v.co for v in me.vertices], [p.vertices for p in me.polygons]); src = me.attributes['src'].data
    inside = lambda tree, o, d: (lambda h: h[2] is not None and h[1].dot(d) > .3)(tree.ray_cast(o, d, reach))
    for p in me.polygons:
        vs = [me.vertices[i].co for i in p.vertices]; c = p.center
        for q in [c] + [c.lerp(v, k) for v in vs for k in (.35, .7)]:
            hit, n, i, d = bvh.ray_cast(q + p.normal * cage, p.normal, reach)
            if i is not None and n.dot(p.normal) > .3 and not inside(low, q + p.normal * cage, p.normal):       # leaves a volume that no game part fills: the ray started inside detail
                k = (src[p.index].value, hm.materials[hm.polygons[i].material_index].name); T[k] = T.get(k, 0) + p.area / (1 + 2 * len(vs))
    for k, a in sorted(T.items(), key=lambda x: -x[1])[:12]:
        if a > .005: log('TALL detail over the %.0f mm cage: line %s %s %.3f m2' % (cage * 1000, *k, a))

log('apply high modifiers', len(HIGHS))
for o in HIGHS:     # smooth by angle before the hardened bevel: flat-shaded bake sources baked every facet of a curved surface into
    for p in o.data.polygons: p.use_smooth = True        # the normal map (stripes on ring bands and drums)
    o.data.set_sharp_from_angle(angle=math.radians(globals().get('HIGH_FLAT', 35) if len(o.data.polygons) < 40 else 35))      # HIGH_FLAT: simple plates keep bends under 35 degrees sharp (else the wear spreads over the faces)
apply_many(HIGHS)
log('high applied', sum(len(o.data.polygons) for o in HIGHS), 'faces')
for i_, o in enumerate(HIGHS): o.data.attributes.new('hid', 'INT', 'FACE').data.foreach_set('value', [i_] * len(o.data.polygons))
HIGHS[:] = [join(HIGHS, 'HIGH')]        # one BVH: selected-to-active casts against every source object per pixel
for c in list(bpy.data.collections):
    if c.name.startswith('cut_') or c.name == 'CUT':
        for o in list(c.objects): bpy.data.objects.remove(o)
log('unwrap')
def seat_patches(ob):
    """Screws stand on cover plates that exist only in the bake, up to 11 mm above the game surface. Their washers come down as far as the bake cage still covers the head, and real hexagon heads reach down to the plate: no daylight under a screw."""
    me = ob.data; pid = [d.value for d in me.attributes['pid'].data]; own = {}; [own.setdefault(pid[p.index], []).append(p) for p in me.polygons if PART_BOOST[pid[p.index]] != 1]; n_ = [0, 0]
    tree = BVHTree.FromPolygons([v.co for v in me.vertices], [tuple(p.vertices) for p in me.polygons if PART_BOOST[pid[p.index]] == 1]); move = {}
    for F in own.values():
        dirs = {}; [dirs.setdefault(tuple(round(c, 2) for c in f.normal), []).append(f) for f in F]; top = max(dirs.values(), key=lambda g: (len(g), sum(f.area for f in g))); n = top[0].normal.copy()      # the cap: most triangles facing one way
        cap = {v for f in top for v in f.vertices}; P_ = [me.vertices[v].co for v in cap]; z1 = max(q.dot(n) for q in P_); rim = {v for f in F for v in f.vertices if me.vertices[v].co.dot(n) < z1 - .001}; flat = not rim; rim = rim or cap
        gap = {v: (tree.ray_cast(me.vertices[v].co + n * .004, -n, .10)[3] or .104) - .004 for v in rim}
        if max(gap.values()) > .016 or max(gap.values()) < .002: continue
        d = max(0, min(min(gap.values()) - LIFT, CAGE - .0055))
        for v in rim: move[v] = -n * (d if flat else gap[v] + .0005)
        n_[not flat] += 1
    for v, d in move.items(): me.vertices[v].co += d
    me.update(); log('SEATED washers', n_[0], 'hexagon heads', n_[1])
def drop_hanging(ob):
    """A flat fastener or label patch needs solid surface under its whole rim; one that hangs over an edge goes (the host shows the baked detail)."""
    me = ob.data; pid = [d.value for d in me.attributes['pid'].data]; own = {}; [own.setdefault(pid[p.index], []).append(p) for p in me.polygons if PART_BOOST[pid[p.index]] != 1]
    host = [p for p in me.polygons if PART_BOOST[pid[p.index]] == 1]; tree = BVHTree.FromPolygons([v.co for v in me.vertices], [tuple(p.vertices) for p in host]); bad, high = [], {}
    for i, F in own.items():
        n = F[0].normal
        if any(f.normal.dot(n) < .999 for f in F): continue
        rim = {v for f in F for v in f.vertices}; gap = [(tree.ray_cast(me.vertices[v].co + n * .004, -n, .10)[3] or .104) - .004 for v in rim]; off = sum(g > .016 for g in gap)      # baked cover plates stand up to 12 mm proud
        if not off and max(gap) > .002: k = (me.attributes['src'].data[F[0].index].value, round(max(gap) * 1e3)); high[k] = high.get(k, 0) + 1
        if off: bad += [f.index for f in F]; log('HANGING patch dropped, line', me.attributes['src'].data[F[0].index].value, 'at', tuple(round(x, 2) for x in F[0].center), '%d of %d corners, gap %.0f-%.0f mm' % (off, len(rim), min(gap) * 1e3, max(gap) * 1e3))
    log('PROUD patches (line, gap mm): count', sorted(high.items()))
    bm = bmesh.new(); bm.from_mesh(me); bm.faces.ensure_lookup_table(); bmesh.ops.delete(bm, geom=[bm.faces[i] for i in bad], context='FACES'); bm.to_mesh(me); bm.free()
seat_patches(LOW); drop_hanging(LOW); drop_hidden(LOW)
if globals().get('PLAIN'): tile_plain(LOW, HIGHS[0].data)
if '--tallyvis' in ARGV:     # visible game triangles per source line
    from collections import Counter
    T = Counter((LOW.data.attributes['src'].data[p.index].value, group_of(p.center)) for p in LOW.data.polygons)
    for (src, g), n in T.most_common(45): print('TALLY', src, g, n)
    K = Counter((LOW.data.attributes['src'].data[p.index].value, 'detail' if PART_BOOST[LOW.data.attributes['pid'].data[p.index].value] != 1 else 'tiled' if LOW.data.attributes['tile'].data[p.index].value else 'body') for p in LOW.data.polygons)
    print('KIND', K.most_common(30)); G = Counter(group_of(p.center) for o in (LOW, EMIT) for p in o.data.polygons); print('TALLY groups', dict(G), 'fasteners and labels', sum(PART_BOOST[d.value] != 1 for d in LOW.data.attributes['pid'].data), 'tiled', sum(d.value for d in LOW.data.attributes['tile'].data)); sys.exit(0)
plain_normals(LOW)
tall_report(LOW, HIGHS[0], CAGE)
log('game faces by group', {g: sum(1 for p in LOW.data.polygons if group_of(p.center) == g) for g in OFF}, 'emit', len(EMIT.data.polygons))
assert flat_report(LOW, 'game LOD0') == 0, 'large flat faces with smoothed normals (see FLAT lines)'
SHARE = share_map(LOW) if SHARING else {}; log('shared loops', len(SHARE))
if '--shareonly' in ARGV: sys.exit(0)
_slave_faces = {i for i, p in enumerate(LOW.data.polygons) if p.loop_indices[0] in SHARE}
# ATLASES 2048 metal atlases: one holds ~255 px/m on Standard, short of 286 (3.5 mm). The rings go into the first; the frame is
# cut by height (top down) so every atlas holds the same unique prominent area. Frame symmetries keep z, and a shared copy always
# takes its master's atlas.
METALS = [METAL + ('' if k == 0 else chr(ord('A') + k)) for k in range(ATLASES)]
_mi = [[i for i, m in enumerate(LOW.data.materials) if m.name == METAL][0]]
for name in METALS[1:]:
    LOW.data.materials.append(low_material(name)); _mi.append(len(LOW.data.materials) - 1)
_tile = [d.value for d in LOW.data.attributes['tile'].data]
_prom = lambda i, p: i not in _slave_faces and p.normal.z > -.7 and not _tile[i]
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
    unwrap(ob, 5 / RES if not QUICK else .0012, densities, QUICK); return ob
BKS = {name: bake_target('BAKE_' + name, mi) for name, mi in zip(METALS, _mi)}
def keep_normals(BK):
    """Custom normals are stored relative to the neighbouring faces, and a bake target lost those of the other atlases: where an atlas cut crosses a
    curved surface its normals moved, and the normal map was baked against the wrong ones (shaded triangles). Give it the game mesh's normals back."""
    fids = BK.data.attributes['fid'].data; LN = LOW.data.corner_normals; want = [None] * len(BK.data.loops)
    for p in BK.data.polygons:
        for a_, b_ in zip(p.loop_indices, LOW.data.polygons[fids[p.index].value].loop_indices): want[a_] = LN[b_].vector.copy()
    off = lambda: (lambda d: (sum(x > 1 for x in d), max(d)))([math.degrees(n.vector.angle(w, 0)) for n, w in zip(BK.data.corner_normals, want)])
    was = off(); BK.data.normals_split_custom_set(want); BK.data.update(); now = off()
    log('normals of', BK.name, 'corners over 1 deg off: %d (max %.1f) -> %d (max %.2f)' % (*was, *now))
for BK in BKS.values(): keep_normals(BK)
if not QUICK: pack_bitmaps([BK.data for BK in BKS.values()], RES, log)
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
if '--uvonly' in sys.argv:
    if opt('--savepack'): bpy.data.libraries.write(os.path.abspath(opt('--savepack')), set(BKS.values()))
    sys.exit(0)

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
    samples = min(samples, 8) if QUICK else samples
    log('bake', BK.name, kind, im.name)
    target(BK, im); select_bake(BK, HIGHS); aa = 1 if QUICK else globals().get('AA', 1)
    # Selected-to-active looks up ONE source point per texel, whatever the sample count: every edge gets hard stairs. So bake AA times
    # with the UVs moved by part of a texel and take the mean (same total samples).
    scene.cycles.samples = math.ceil(samples / aa); uv = BK.data.uv_layers.active.data; base = np.empty(len(uv) * 2, np.float32); uv.foreach_get('uv', base); acc = 0
    for dx, dy in ((-.125, -.375), (.375, -.125), (.125, .375), (-.375, .125))[:aa] if aa > 1 else ((0, 0),):
        if aa > 1: uv.foreach_set('uv', (base.reshape(-1, 2) + np.array((dx, dy), np.float32) / RES).ravel()); BK.data.update()
        bpy.ops.object.bake(type=kind, use_selected_to_active=True, cage_extrusion=CAGE, max_ray_distance=RAY, margin=8,
                            margin_type='EXTEND', use_clear=True, **kw)
        if aa > 1: a = np.empty(RES * RES * 4, np.float32); im.pixels.foreach_get(a); acc = acc + a
    if aa > 1:
        acc = (acc / aa).reshape(-1, 4)
        if kind == 'NORMAL': v = acc[:, :3] * 2 - 1; acc[:, :3] = v / np.maximum(np.linalg.norm(v, axis=1, keepdims=True), 1e-6) * .5 + .5
        im.pixels.foreach_set(acc.ravel()); im.update(); uv.foreach_set('uv', base); BK.data.update()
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
def mark_curved(o):
    """Wide facets (over 12 mm) of smooth curved faces: their facet normal leans off the shading normal all over, which the wear mask takes for an edge (cloudy patches)."""
    me = o.data; n = len(me.polygons); L_ = len(me.loops); area, cn, fn, lt, le = np.empty(n, np.float32), np.empty(L_ * 3, np.float32), np.empty(n * 3, np.float32), np.empty(n, np.int32), np.empty(L_, np.int32)
    me.polygons.foreach_get('area', area); me.corner_normals.foreach_get('vector', cn); me.polygons.foreach_get('normal', fn); me.polygons.foreach_get('loop_total', lt); me.loops.foreach_get('edge_index', le)
    co = np.empty(len(me.vertices) * 3, np.float32); me.vertices.foreach_get('co', co); ev = np.empty(len(me.edges) * 2, np.int32); me.edges.foreach_get('vertices', ev); q = co.reshape(-1, 3)[ev.reshape(-1, 2)]; ln = np.linalg.norm(q[:, 0] - q[:, 1], axis=1)[le]
    f = np.repeat(np.arange(n), lt); lean = np.bincount(f, (cn.reshape(-1, 3) * fn.reshape(-1, 3)[f]).sum(1) < .9998, n) > 0; longest = np.zeros(n, np.float32); np.maximum.at(longest, f, ln)
    c = lean & (area / np.maximum(longest, 1e-6) > .012); me.attributes.new('curved', 'FLOAT', 'FACE').data.foreach_set('value', c.astype(np.float32)); log('CURVED facets without edge wear', int(c.sum()), 'area %.1f m2' % area[c].sum())
if globals().get('CURVED'):
    for o in HIGHS: mark_curved(o)
for o in HIGHS: o.hide_render = False
LOW.hide_render = True
for BK in BKS.values():
    BK.hide_render = False
    for k in ('visible_diffuse', 'visible_glossy', 'visible_shadow', 'visible_transmission', 'visible_volume_scatter'):
        setattr(BK, k, False)           # the game mesh must not occlude the high model's AO rays
for name, BK in BKS.items():
    pfx = name + '_'
    emit_pass('albedo'); im = image('albedo', True); bake(BK, 'EMIT', im, 24); save(im, pfx + 'albedo')
    emit_pass('metal'); im = image('metal', False); bake(BK, 'EMIT', im, 24); save(im, pfx + 'metal', True)
    emit_pass('rough'); im = image('rough', False); bake(BK, 'EMIT', im, 24); save(im, pfx + 'roughness', True)
    emit_pass('mask'); im = image('mask', False); bake(BK, 'EMIT', im, 24); save(im, pfx + 'colormask', True)
    im = image('normal', False); bake(BK, 'NORMAL', im, 32, normal_space='TANGENT'); save(im, pfx + 'normal')
    im = image('ao', False); bake(BK, 'AO', im, 16 if QUICK else 256)
    if globals().get('PLAIN'):      # calm parts: no broad occlusion (their tiled middles have none), only dark corners keep theirs, without a step
        cm = image('calm', False); emit_pass('calm'); bake(BK, 'EMIT', cm, 4); a = np.empty(RES * RES * 4, np.float32); c = a.copy(); im.pixels.foreach_get(a); cm.pixels.foreach_get(c); a = a.reshape(-1, 4); c = c.reshape(-1, 4)[:, :1]
        a[:, :3] += c * (np.minimum(1, a[:, :3] / .6) - a[:, :3]); im.pixels.foreach_set(a.ravel()); im.update()
    save(im, pfx + 'ao', True)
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
for o_, n_ in ((LOW, 1), (EMIT, 0)):      # pid + 1 on the metal, 0 on lamps, so the LODs can tell them apart
    at_ = o_.data.attributes.get('pid') or o_.data.attributes.new('pid', 'INT', 'FACE'); v_ = [d.value + n_ if n_ else 0 for d in at_.data]; at_.data.foreach_set('value', v_)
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
for q, ratio in (*enumerate(globals().get('LOD_RATIO', (.26, .11)), 1), (globals().get('FAR_LOD', 3), None)):    # SDK area budgets (37 m²): base LOD1 6930, LOD2 2963
    bpy.ops.object.select_all(action='DESELECT'); GAME.select_set(True); bpy.context.view_layer.objects.active = GAME
    bpy.ops.object.duplicate(); L_ = bpy.context.active_object
    if ratio is None:   # far LOD: closed proxies only (decimation tears thin plates and ring bands into gapped cards) + low core
        lo = [core(8, 5)] if core_ob else []
        for o in lo: o.data.materials.clear(); o.data.materials.append(L_.data.materials[CORE])
        bpy.data.objects.remove(L_); L_ = join(lo + [far_proxy()], 'LOD3') if lo else far_proxy()
    else:
        bm = bmesh.new(); bm.from_mesh(L_.data); pl = bm.faces.layers.int['pid']; n_ = len(bm.faces)
        bmesh.ops.delete(bm, geom=[f for f in bm.faces if PART_BOOST.get(f[pl] - 1, 1) != 1], context='FACES'); left = len(bm.faces); bm.to_mesh(L_.data); bm.free()
        dm = L_.modifiers.new('dec', 'DECIMATE'); dm.ratio = min(1, ratio * n_ / left); dm.use_collapse_triangulate = True
    apply_all(L_); finish_game(L_)
    if ratio is not None: round_tiles(L_)
    harden(L_, True); flat_report(L_, 'LOD%d' % q)
    lods.append(dump(L_)); counts.append(len(L_.data.loop_triangles)); bpy.data.objects.remove(L_)
os.makedirs(os.path.dirname(OUT_JSON), exist_ok=True)
with open(OUT_JSON, 'w') as f:
    json.dump({'format': 'p3 n3 uv2 per corner, triangles; rings about the pivot', 'zc': ZC, 'rings': {str(k + 1): r for k, r in enumerate(RINGS)},
               'stacks': stacks, 'terminal': TERMINAL_BOX or None, 'lods': lods}, f, separators=(',', ':'))
print('game triangles per LOD', counts)
print('textures', sorted(SAVE))
if opt('--blend'):
    bpy.ops.wm.save_as_mainfile(filepath=os.path.abspath(opt('--blend')))

