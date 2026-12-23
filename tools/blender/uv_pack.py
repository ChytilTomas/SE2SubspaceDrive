# UV packer of the generator bakes (exec'd by kit_bake.py): places island shapes on a bitmap, largest first, so small ones fill the hollows and gaps of big ones.
# Blender's packer left half of an atlas empty on these meshes (1500 to 4000 islands, many of them thin or hollow). Relative island sizes are kept.
def uv_islands(me):
    """Loop indices per island: faces joined where both corners of a shared edge have the same UV."""
    uv = me.uv_layers.active.data; at = {}; par = list(range(len(me.polygons)))
    def root(i):
        while par[i] != i: par[i] = par[par[i]]; i = par[i]
        return i
    for p in me.polygons:
        L_ = list(p.loop_indices); V = list(p.vertices)
        for k in range(len(L_)):
            j = (k + 1) % len(L_); a, b = (V[k], uv[L_[k]].uv), (V[j], uv[L_[j]].uv)
            if a[0] > b[0]: a, b = b, a
            key = (a[0], b[0], *(round(x, 5) for x in (*a[1], *b[1])))
            if key in at: par[root(p.index)] = root(at[key])
            else: at[key] = p.index
    G = {}; [G.setdefault(root(p.index), []).append(p.index) for p in me.polygons]; return list(G.values())
def raster(T, w, h):
    """Cells a set of triangles touches (T: n x 3 x 2, cell units): sampled at every half cell inside and along the edges."""
    M = np.zeros((h, w), bool)
    for t in T:
        e = max(np.linalg.norm(t[1] - t[0]), np.linalg.norm(t[2] - t[0]), np.linalg.norm(t[2] - t[1])); k = int(e / .45) + 2
        lo = np.floor(t.min(0)).astype(int); hi = np.minimum(np.floor(t.max(0)).astype(int) + 1, (w, h))
        x, y = np.meshgrid(np.arange(lo[0], hi[0]) + .5, np.arange(lo[1], hi[1]) + .5); d = (t[1, 0] - t[0, 0]) * (t[2, 1] - t[0, 1]) - (t[1, 1] - t[0, 1]) * (t[2, 0] - t[0, 0])
        if abs(d) > 1e-9 and x.size:
            a = ((x - t[0, 0]) * (t[2, 1] - t[0, 1]) - (y - t[0, 1]) * (t[2, 0] - t[0, 0])) / d; b = ((t[1, 0] - t[0, 0]) * (y - t[0, 1]) - (t[1, 1] - t[0, 1]) * (x - t[0, 0])) / d
            M[lo[1]:hi[1], lo[0]:hi[0]] |= (a >= 0) & (b >= 0) & (a + b <= 1)
        for i in range(3): q = t[i] + (t[(i + 1) % 3] - t[i]) * np.linspace(0, 1, k)[:, None]; M[np.clip(q[:, 1].astype(int), 0, h - 1), np.clip(q[:, 0].astype(int), 0, w - 1)] = True
    return M
def pack_read(me):
    """Islands of the active UV layer, each turned to its smallest box, largest first."""
    uv = me.uv_layers.active.data; U = np.empty(len(me.loops) * 2); uv.foreach_get('uv', U); U = U.reshape(-1, 2); I = []
    me.calc_loop_triangles(); tri = {}
    for t in me.loop_triangles: tri.setdefault(t.polygon_index, []).append(tuple(t.loops))
    for faces in uv_islands(me):
        L_ = np.array([li for f in faces for li in me.polygons[f].loop_indices]); P = U[L_]; H_ = P[np.lexsort(P.T)]; best = None      # turn to the smallest box
        for a in np.arange(0, 90, 3) * math.pi / 180:
            Q = P @ np.array([[math.cos(a), -math.sin(a)], [math.sin(a), math.cos(a)]]); s = Q.max(0) - Q.min(0); s = s[0] * s[1]
            if best is None or s < best[0] * .985: best = (s, Q)
        Q = best[1] - best[1].min(0)
        if Q[:, 0].max() < Q[:, 1].max(): Q = np.stack([Q[:, 1].max() - Q[:, 1], Q[:, 0]], 1)
        no = {li: k for k, li in enumerate(L_)}; I.append((L_, Q, np.array([[no[l] for l in t] for f in faces for t in tri[f]])))
    I.sort(key=lambda i: -(i[1].max(0) + .001).prod()); area = sum(np.abs((d := Q[T[:, 1]] - Q[T[:, 0]])[:, 0] * (e := Q[T[:, 2]] - Q[T[:, 0]])[:, 1] - d[:, 1] * e[:, 0]).sum() / 2 for _, Q, T in I); return I, area
def pack_solve(I, area, res, margin=5, cell=8):
    """Places for all islands at the largest scale that fits (numpy only, may run in a thread). margin: texels kept free between islands."""
    fr, N = np.fft, res // cell
    def attempt(k):      # k: cells per UV unit
        occ = np.zeros((N, N), bool); out = []; F = None; pad = margin / cell / 2; full = {}
        for L_, Q, T in I:
            q = Q * k + pad; w, h = (np.ceil(q.max(0) + pad)).astype(int)
            if w > N: return None
            big = w * h > 260; opts = []
            if big:
                M = raster(q[T], w, h); g = int(math.ceil(pad)); D = np.pad(M, g)[:, :]; D = D | np.roll(D, 1, 0) | np.roll(D, -1, 0); D = D | np.roll(D, 1, 1) | np.roll(D, -1, 1); M = D[g:g + h, g:g + w]
            else: M = np.ones((h, w), bool)
            for turn in ((0, 1, 2, 3) if big and M.mean() < .8 else (0, 1)):
                m = np.rot90(M, turn); mh, mw = m.shape
                if mh > N or mw > N: continue
                if m.all() or not big:      # box: free positions from a summed-area table
                    if full.get((mh, mw)): continue
                    S = np.pad(occ.astype(np.int32).cumsum(0).cumsum(1), ((1, 0), (1, 0))) if F is None or F[0] is not occ or F[2] else F[1]; F = [occ, S, False]
                    free = (S[mh:, mw:] - S[:-mh, mw:] - S[mh:, :-mw] + S[:-mh, :-mw]) == 0
                else:
                    if F is None or F[2] or len(F) < 4: S = None if F is None or F[2] else F[1]; F = [occ, S if S is not None else np.pad(occ.astype(np.int32).cumsum(0).cumsum(1), ((1, 0), (1, 0))), False, fr.rfft2(occ.astype(np.float32), (2 * N, 2 * N))]
                    c = fr.irfft2(F[3] * fr.rfft2(m[::-1, ::-1].astype(np.float32), (2 * N, 2 * N)), (2 * N, 2 * N)); free = c[mh - 1:N, mw - 1:N] < .5
                i = int(free.argmax()); y, x = divmod(i, free.shape[1])
                if free[y, x]: opts.append((y + mh, x + mw, y, x, turn, m, w, h))
                elif m.all(): full[(mh, mw)] = True
            if not opts: return None
            _, _, y, x, turn, m, w, h = min(opts, key=lambda o: o[:2]); occ[y:y + m.shape[0], x:x + m.shape[1]] |= m; F[2] = True; q = q.copy(); fw, fh = w, h
            for _ in range(turn): q = np.stack([q[:, 1], fw - q[:, 0]], 1); fw, fh = fh, fw      # np.rot90, rows running up in v
            out.append((L_, (q + (x, y)) / N))
        return out
    lo, hi, best = 0, None, None; k = N * math.sqrt(.66 / area)
    for step in range(9):
        r = attempt(k)
        if r: best, lo = r, k
        else: hi = k
        k = (lo + hi) / 2 if hi and lo else k * (1.04 if r else .96)
        if hi and lo and hi / lo < 1.02: break
    assert best, 'islands do not fit'
    return best, area * (lo / N) ** 2
def pack_bitmaps(meshes, res, log=print):
    from concurrent.futures import ThreadPoolExecutor
    data = [pack_read(me) for me in meshes]
    with ThreadPoolExecutor(3) as ex: done = list(ex.map(lambda d: pack_solve(*d, res), data))
    for me, (I, _), (best, used) in zip(meshes, data, done):
        U = np.empty(len(me.loops) * 2)
        for L_, q in best: U[2 * L_], U[2 * L_ + 1] = q[:, 0], q[:, 1]
        me.uv_layers.active.data.foreach_set('uv', U); me.update(); log('packed %d islands, %.1f%% of the atlas used' % (len(I), 100 * used))
