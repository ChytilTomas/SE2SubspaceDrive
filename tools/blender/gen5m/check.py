# Game-mesh checks of a 5 m concept: one connected body per group, no contact and the smallest gap between moving groups over the whole motion.   run.sh check A
import bpy, sys, math, os, json
from mathutils import Matrix, Vector; from mathutils.bvhtree import BVHTree
A = sys.argv[sys.argv.index('--') + 1:]; P, ONLY, STEP, FROM, TO = A[0], (A + [''])[1], float((A + ['', '9'])[2] if len(A) > 2 else 9), float(A[3]) if len(A) > 3 else 0, float(A[4]) if len(A) > 4 else 0      # check.py C [ring1 step from to]
J = json.load(open(f'bin/generator-5m/{P}.json')); bpy.ops.wm.open_mainfile(filepath=os.path.join('bin', 'generator-5m', P + '.blend')); dg = bpy.context.evaluated_depsgraph_get(); G = {}
OFF = dict(base=0, ring1=10, ring2=20, ring3=30); P0 = Vector((0, 0, .15))
for ob in bpy.data.collections['LOW'].objects:
    ob.hide_render = False; me = ob.evaluated_get(dg).to_mesh(); g = ob['grp']; V = [v.co - Vector((OFF[g], 0, 0)) for v in me.vertices]; F = [tuple(p.vertices) for p in me.polygons]
    G.setdefault(g, []).append((ob.get('site', 0), V, F, [min(v[i] for v in V) for i in range(3)] + [max(v[i] for v in V) for i in range(3)])); ob.evaluated_get(dg).to_mesh_clear()
for g, L in ({} if ONLY else G).items():
    T = [BVHTree.FromPolygons(V, F, epsilon=.0015) for _, V, F, _ in L]; par = list(range(len(L)))
    def root(i):
        while par[i] != i: i = par[i]
        return i
    inside = lambda v, t: (lambda h: h[0] is not None and (v - h[0]).dot(h[1]) < 0)(t.find_nearest(v))
    for i in range(len(L)):
        for j in range(i):
            a, b = L[i][3], L[j][3]
            if all(a[k] <= b[k + 3] + .002 and b[k] <= a[k + 3] + .002 for k in range(3)) and root(i) != root(j) and (T[i].overlap(T[j]) or inside(L[i][1][0], T[j]) or inside(L[j][1][0], T[i])): par[root(i)] = root(j)
    comp = {}
    for i in range(len(L)): comp.setdefault(root(i), []).append(i)
    c = sorted(comp.values(), key=len, reverse=True); S = {}
    for x in c[1:]: S.setdefault(L[x[0]][0], []).append([round((L[x[0]][3][k] + L[x[0]][3][k + 3]) / 2, 2) for k in range(3)])
    print('CHECK', P, g, 'parts', len(L), 'bodies', len(c), 'loose by line:', {k: (len(v), v[:2]) for k, v in S.items()})
def tree(g, M=None):
    V, F, S = [], [], []
    for s, v, f, _ in G[g]: n = len(V); V += [M @ q for q in v] if M else v; F += [tuple(i + n for i in t) for t in f]; S += [s] * len(f)
    return BVHTree.FromPolygons(V, F), V, S
T = Matrix.Translation(P0)
for g, ax, par in J['rings']:
    if ONLY and g != ONLY: continue
    st, _, S0 = tree(par or 'base'); hit, mn, wh = {}, 9, None; span = 180 if len(J['rings']) else 360
    for a in ([FROM + STEP * i for i in range(round((TO - FROM) / STEP))] if TO else range(0, 360 if P == 'C' and g == 'ring1' else 180, 9)):
        t, V, S1 = tree(g, T @ Matrix.Rotation(math.radians(a), 4, Vector(ax)) @ T.inverted())
        for i, j in t.overlap(st): hit[(S1[i], S0[j])] = hit.get((S1[i], S0[j]), 0) + 1
        for v in V[::4]:
            q = st.find_nearest(v)
            if q[3] < mn: mn, wh = q[3], (a, S0[q[2]], [round(x, 2) for x in v])
    print(f'CHECK {P} {g} in {par or "base"}: touching line pairs {hit}, smallest gap {mn * 1000:.0f} mm at {wh}')
