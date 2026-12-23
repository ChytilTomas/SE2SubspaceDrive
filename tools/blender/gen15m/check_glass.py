# Clearance of the glass chamber (GLASS in gen_g.py) against the game mesh of every group. The wall is round and the rotors turn on its axis, so distances in (radius, height) hold for every rotor angle.
#   blender -b --factory-startup --python tools/blender/gen15m/check_glass.py
import bpy, json, numpy as np
g = json.load(open('bin/generator-1.5m/G.json'))['core']['glass']; bpy.ops.wm.open_mainfile(filepath='bin/generator-1.5m/G.blend'); dg = bpy.context.evaluated_depsgraph_get(); rng = np.random.default_rng(1); G = {}; ro, ri, h = g['ro'], g['ri'], g['h']
for o in bpy.data.collections['LOW'].objects:
    o.hide_render = False; e = o.evaluated_get(dg); me = e.to_mesh(); me.calc_loop_triangles(); V = np.empty(len(me.vertices) * 3, np.float32); me.vertices.foreach_get('co', V); V = V.reshape(-1, 3) - np.array((dict(base=0, ring1=10, ring2=20)[o['grp']], 0, 0)); I = np.empty(len(me.loop_triangles) * 3, np.int32); me.loop_triangles.foreach_get('vertices', I); e.to_mesh_clear()
    t = V[I.reshape(-1, 3)]; a = np.linalg.norm(np.cross(t[:, 1] - t[:, 0], t[:, 2] - t[:, 0]), axis=1) / 2; k = np.repeat(np.arange(len(t)), np.minimum(np.ceil(a / 1e-6), 20000).astype(int)); u, v = rng.random(len(k)), rng.random(len(k)); f = u + v > 1; u[f], v[f] = 1 - u[f], 1 - v[f]
    G.setdefault(o['grp'], []).append(np.vstack([V, t[k, 0] + (t[k, 1] - t[k, 0]) * u[:, None] + (t[k, 2] - t[k, 0]) * v[:, None]]))
for n, L in G.items():
    P = np.vstack(L); r, z = np.hypot(P[:, 0], P[:, 1]), np.abs(P[:, 2]); q = np.hypot(np.maximum(np.maximum(ri - r, r - ro), 0), np.maximum(z - h, 0)); i = q.argmin(); s = np.minimum(np.minimum(r - ri, ro - r), h - z).max(); print('CHECK', n, len(L), f'parts: nearest {q[i] * 1e3:.1f} mm at r {r[i]:.3f} z {z[i]:.3f}; deepest inside the wall {max(s, 0) * 1e3:.1f} mm; clear glass zone |z| < .306: nearest {q[z < .306].min() * 1e3:.1f} mm')
