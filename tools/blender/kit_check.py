# Structural connectivity check of the stationary frame (exec'd by kit_bake.py after the game parts are built, before joining).
# Every base game part and lamp is a node; two touch when they interpenetrate (BVH overlap) or a vertex of one lies within TOL of
# the other's surface. Everything must reach the plinth (the first, largest part). Also lists near misses: parts that do not touch
# but come within NEAR of each other (an unintended visible gap between stationary parts). Moving rings are checked by the exporter's
# swept clearance (make-generator-models.cjs), not here.
#   --conn: report and stop (no bake). A floating part fails the build unless its variant-script line is in CONNECT_FREE.
from mathutils.bvhtree import BVHTree
TOL, NEAR = .002, .05
_nodes = []
for o in LOWS + EMITS:
    if o['grp'] != 'base': continue
    me = o.data; M = o.matrix_world; V = [M @ v.co for v in me.vertices]
    if not V: continue
    lo = Vector([min(v[k] for v in V) for k in range(3)]); hi = Vector([max(v[k] for v in V) for k in range(3)])
    _nodes.append(dict(ob=o, V=V, lo=lo, hi=hi, site=o.get('site', 0), tree=BVHTree.FromPolygons(V, [tuple(p.vertices) for p in me.polygons]),
                       vol=(hi - lo).x * (hi - lo).y * (hi - lo).z))
_par = list(range(len(_nodes)))
def _root(i):
    while _par[i] != i: _par[i] = _par[_par[i]]; i = _par[i]
    return i
def _gap(a, b, limit):
    """Smallest vertex-to-surface distance between a and b (both ways), up to limit; None beyond."""
    best = None
    for P, Q in ((a, b), (b, a)):
        for v in P['V']:
            if not all(Q['lo'][k] - limit <= v[k] <= Q['hi'][k] + limit for k in range(3)): continue
            r = Q['tree'].find_nearest(v, limit)
            if r[0] is not None and (best is None or r[3] < best[0]): best = (r[3], r[0])
            if best and best[0] <= TOL: return best
    return best
_near = []
for i, a in enumerate(_nodes):
    for j in range(i + 1, len(_nodes)):
        b = _nodes[j]
        if any(a['lo'][k] > b['hi'][k] + NEAR or b['lo'][k] > a['hi'][k] + NEAR for k in range(3)): continue
        if _root(i) == _root(j) and not any(a['lo'][k] > b['hi'][k] + TOL or b['lo'][k] > a['hi'][k] + TOL for k in range(3)):
            continue          # already joined and touching boxes: no gap report needed
        if a['tree'].overlap(b['tree']): _par[_root(i)] = _root(j); continue
        g = _gap(a, b, NEAR)
        if g and g[0] <= TOL: _par[_root(i)] = _root(j)
        elif g: _near.append((g[0], a['site'], b['site'], g[1]))
_main = _root(max(range(len(_nodes)), key=lambda i: _nodes[i]['vol']))
_comps = {}
for i in range(len(_nodes)): _comps.setdefault(_root(i), []).append(i)
FLOATING = []
for r, idx in _comps.items():
    if r == _main: continue
    lo = Vector([min(_nodes[i]['lo'][k] for i in idx) for k in range(3)]); hi = Vector([max(_nodes[i]['hi'][k] for i in idx) for k in range(3)])
    sites = sorted({_nodes[i]['site'] for i in idx})
    FLOATING.append(sites)
    log('CONNECT floating: lines %s  %d parts  centre (%.2f, %.2f, %.2f)  size (%.2f, %.2f, %.2f)' % (sites, len(idx), *((lo + hi) / 2), *(hi - lo)))
_pairs = {}      # one line per pair of variant-script lines (mirror copies merged): smallest gap
for d, s1, s2, at in _near:
    k = (min(s1, s2), max(s1, s2))
    if k[0] != k[1] and (k not in _pairs or d < _pairs[k][0]): _pairs[k] = (d, at)
_seen = _pairs
for (s1, s2), (d, at) in sorted(_pairs.items(), key=lambda kv: kv[1][0]):
    log('CONNECT gap %.0f mm: lines %d ~ %d at (%.2f, %.2f, %.2f)' % (1000 * d, s1, s2, abs(at.x), abs(at.y), at.z))
_free = set(globals().get('CONNECT_FREE', ()))
_bad = [s for s in FLOATING if not set(s) <= _free]
log('CONNECT %d stationary parts, %d groups apart from the plinth (%d not allowed), %d near-miss gaps' % (len(_nodes), len(FLOATING), len(_bad), len(_seen)))

# Z-fighting: two game parts with coplanar, overlapping faces that face the same way. The renderer and the bake pick either surface
# per pixel (the Standard feet bottoms showed the dark slab under them as black dots). Every part of every group is checked.
_cp_nodes = []
for o in LOWS:
    me = o.data; M = o.matrix_world; V = [M @ v.co for v in me.vertices]
    if not V: continue
    _cp_nodes.append(dict(ob=o, V=V, lo=Vector([min(v[k] for v in V) for k in range(3)]), hi=Vector([max(v[k] for v in V) for k in range(3)]),
                          site=o.get('site', 0), grp=o['grp'], tree=BVHTree.FromPolygons(V, [tuple(p.vertices) for p in me.polygons])))
def _inside(nd, p):
    """p inside part nd (closed solid): odd number of crossings along a skew ray."""
    if not all(nd['lo'][k] <= p[k] <= nd['hi'][k] for k in range(3)): return False
    d = Vector((.5773, .5771, .5776)).normalized(); o = p.copy(); n_ = 0
    for _ in range(64):
        loc, _n, _i, _d = nd['tree'].ray_cast(o, d, 100.0)
        if loc is None: break
        n_ += 1; o = loc + d * 1e-6
    return n_ % 2 == 1
def _covered(a, q, n):
    """Sample q of a face of part a is hidden (and dropped later) when just off the face lies inside another part."""
    p = q + n * .0015
    return any(nd is not a and nd['grp'] == a['grp'] and _inside(nd, p) for nd in _cp_nodes)
COPLANAR = {}
COPLANAR_AT = {}
for i, a in enumerate(_cp_nodes):
    R3 = a['ob'].matrix_world.to_3x3()
    for j, b in enumerate(_cp_nodes):
        if i == j or a['grp'] != b['grp'] or any(a['lo'][k] > b['hi'][k] + 1e-4 or b['lo'][k] > a['hi'][k] + 1e-4 for k in range(3)): continue
        for p in a['ob'].data.polygons:
            if p.area < 4e-4: continue
            n = (R3 @ p.normal).normalized(); c = sum((a['V'][v] for v in p.vertices), Vector()) / len(p.vertices)
            hits = 0
            for q in [c] + [c + (a['V'][v] - c) * .7 for v in p.vertices]:
                if not all(b['lo'][k] - 1e-4 <= q[k] <= b['hi'][k] + 1e-4 for k in range(3)): continue
                loc, hn, _, d = b['tree'].find_nearest(q, 2e-4)
                if loc is not None and hn.dot(n) > .999 and not _covered(a, q, n): hits += 1; at = q
            if hits >= 2:
                k_ = (min(a['site'], b['site']), max(a['site'], b['site'])); COPLANAR[k_] = COPLANAR.get(k_, 0) + p.area; COPLANAR_AT[k_] = at
for (s1, s2), ar in sorted(COPLANAR.items()): log('COPLANAR z-fight: lines %d ~ %d  %.3f m2 of overlapping faces, e.g. at (%.3f, %.3f, %.3f)' % (s1, s2, ar, *COPLANAR_AT[(s1, s2)]))
log('COPLANAR %d pairs of game parts with overlapping coplanar faces' % len(COPLANAR))
if '--conn' in ARGV: sys.exit(0)
assert not _bad, 'floating stationary parts at variant lines %s' % _bad
assert not COPLANAR, 'coplanar overlapping game faces (z-fighting) at variant lines %s' % sorted(COPLANAR)
