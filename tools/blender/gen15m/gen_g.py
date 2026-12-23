# 1.5 m concept C refined with a sealed glass chamber (both variants, C1 and C2, share this model; the glass itself is added by render.py from GLASS). Everything comes from gen_c.py except:
# the fixed race becomes the chamber's mounting collar, the winding bowl gets a seal and a liner, and the six blades of each rotor become precision emitters aimed at the core.
import os, math
HERE = os.path.dirname(os.path.abspath(__file__)); _c = open(os.path.join(HERE, 'gen_c.py'), encoding='utf-8').read()
def swap(a, b):
    global _c; assert _c.count(a) == 1, (_c.count(a), a[:60]); _c = _c.replace(a, b)
swap("PROP = 'C'", "PROP = 'G'"); swap("HERE = os.path.dirname(os.path.abspath(__file__)); ", ''); swap("dict(rb=.368, kind=6)", "dict(rb=.368, kind=7, glass=GLASS, tip=TIP)"); swap("'Integrated Axial Cartridge')", "'Integrated Axial Cartridge, glass chamber')")
GLASS = dict(ro=.472, ri=.458, h=.352)      # reinforced transparent ceramic, 14 mm wall, seated 16 mm deep in both collars
TIP = dict(az=18, polar=56.1, dist=.384)      # emitter tips: azimuth from the rotor's zero (mirrored on the lower rotor), angle from the main axis, distance from the core
swap("lath([(.338, .454), (.338, .484), (.392, .484), (.392, .460), (.376, .454)], 'gun', 84, bl=.0015, bh=.003); lath(box_prof(.344, .386, .4515, .4555), 'chrome', 84, bl=0, bh=.001)", "chamber_mount()")
i, j = _c.index("    for i in range(6):                                                                # field vanes"), _c.index("for k in ends(): cassette(); bowl()")
_c = _c[:i] + "    emitters(g, sg, C, z)\n\n" + _c[j:]; k = _c.index("TURNS, SEG = 6, 44")
_c = _c[:k] + '''
def chamber_mount():
    """Stationary: the glass stands in a machined collar on a soft seal and is held by a bolted clamp ring; the collar still carries the rotor."""
    lath([(.352, .4470), (.352, .4745), (.3365, .4745), (.3365, .4870), (.392, .4870), (.394, .4850), (.394, .4600), (.384, .4470)], 'gun', 96, bl=.001, bh=.002); lath(box_prof(.3525, .383, .4455, .4490), 'chrome', 84, bl=0, bh=.001)
    lath([(.3185, .4745), (.3170, .4765), (.3170, .4815), (.3205, .4875), (.3370, .4875), (.3370, .4745)], 'steel', 96, bl=.001, bh=.0015)      # clamp ring
    lath([(.3115, .4722), (.3100, .4735), (.3115, .4765), (.3180, .4775), (.3180, .4722)], 'insul', 96, bl=0, bh=.001); lath(box_prof(.3440, .3535, .4545, .4582), 'insul', 96, bl=0, bh=.001)      # outer and inner seal
    for i in range(24):
        if i % 6 == 3: continue                                                       # the four carrier brackets sit here
        D = polar2(15 * i); extra(cyl(D * .4818 + Z * .3175, -Z, .0036, -.002, .0030, 6), 'gun', .0005)
    for i in range(12): D = polar2(30 * i + 15 + 7.5); part(bm_box(D * .4865 + Z * .366, (.006, .030, .022), D, Z.cross(D)), 'gun', bl=.001, bh=.002); cap(D * .4895 + Z * .366, D, .0045, .003)
    lath([(.394, .3960), (.394, .4640), (.402, .4640), (.402, .4060), (.421, .4050), (.421, .3960)], 'gun', 84, bl=.001, bh=.002)      # closing plate from the collar to the last turn of the winding
    q = [(.565 - .135 * k ** 1.25 + .008, .150 + .236 * k) for k in [x / 10 for x in range(11)]]; lath([(.578, .124)] + q + [(t + .004, r + .001) for t, r in q[::-1]] + [(.583, .124)], 'insul', 72, bl=0, bh=.0005)      # ceramic liner behind the turns closes the vessel

def emitters(g, sg, C, z):
    """Six per rotor: a short cast arm with its conductor, then housing, coil, ceramic insulator and a rounded electrode on an axis through the core."""
    for i in range(6):
        a0 = 60 * i; dr = lambda a: X * math.cos(D2R(a)) + Y * math.sin(D2R(a)); D = dr(a0); T = Z.cross(D)
        part(bm_box(C + D * .417 + Z * z(.340), (.044, .086, .022), D, T), 'gun', g, bl=.0015, bh=.003); emit(bm_box(C + D * .3945 + Z * z(.340), (.002, .040, .005), D, T), RING_GLOW[1] if sg > 0 else RING_GLOW[2], g)
        for s in (-1, 1): extra(cyl(C + D * .424 + T * s * .034 + Z * z(.330), Z * -sg, .005, 0, .004, 6), 'steel', .0006)
        A = dr(a0 + sg * TIP['az']); th = D2R(TIP['polar']); u = (A * math.sin(th) + Z * sg * math.cos(th)).normalized(); P = lambda k: dr(a0 + sg * TIP['az'] * k) * (.418 - .026 * k * k) + Z * z(.336 - .072 * k ** .8); F, B = [], []
        for j in range(9):
            k = j / 8; p = P(k); t = (P(min(k + .02, 1.02)) - P(max(k - .02, 0))).normalized(); r = dr(a0 + sg * TIP['az'] * k); V = t.cross(r).normalized(); U = V.cross(t); w = .0170 - .0050 * k; h = .0085 + .0010 * k
            F.append((C + p, U, V, rpoly([(-h, -w), (h, -w), (h, w), (-h, w)], .005, 0, 3))); B.append((C + p, U, V, rpoly([(-h - .0022, -w * .42), (h + .0022, -w * .42), (h + .0022, w * .42), (-h - .0022, w * .42)], .002, 0, 1)))
        part(outline_loft(F), 'gun', g, bl=0, bh=.0008); part(outline_loft(B[1:8]), 'copper', g, bl=0, bh=0)
        L = lambda prof, mat, seg=28, bh=.0008, fn=part: part(bm_lathe(prof, u, C, seg), mat, g, bl=0, bh=bh)
        E_ = lambda prof, mat: extra(bm_lathe(prof, u, C, 28), mat, 0)      # fine turning: bake copy over a plain core
        L([(.450, 0), (.450, .0165), (.453, .0190), (.484, .0190), (.489, .0140), (.489, 0)], 'gun', 18); [E_(box_prof(t, t + .0028, .012, .0215), 'steel') for t in (.4585, .4660, .4735)]
        w = []; n = 7
        for q in range(n): t0 = .4185 + q * .0044; w += [(t0 + .0044 * e, .0148 + .0021 * math.sin(math.pi * e)) for e in (0, .2, .4, .6, .8)]
        L([(.4150, 0), (.4150, .0150), (.4530, .0150), (.4530, 0)], 'insul', 14, bh=0); E_([(.4185, .010)] + w + [(.4500, .0148), (.4500, .010)], 'copper')
        tiled([(C + u * t, U_, u.cross(U_), [(.0163 * math.cos(TAU * k / 14), .0163 * math.sin(TAU * k / 14)) for k in range(14)]) for U_ in (perp(u),) for t in (.4185, .4493)], [0, n], .0044)
        L([(.4120, 0), (.4120, .0165), (.4135, .0180), (.4180, .0180), (.4190, .0170), (.4190, 0)], 'steel', 18, bh=.0005)
        L([(.3950, 0), (.3950, .0085), (.4160, .0120), (.4160, 0)], 'insul', 14, bh=0); E_([(.3950, .004), (.3950, .0088), (.3985, .0098), (.3995, .0122), (.4020, .0122), (.4030, .0104), (.4055, .0112), (.4065, .0138), (.4090, .0138), (.4100, .0122), (.4125, .0128), (.4125, .004)], 'insul')
        R = .0062; L([(.3840 + R * (1 - math.cos(e)), R * math.sin(e)) for e in [D2R(x) for x in (0, 20, 40, 60, 80, 90)]] + [(.3955, R), (.3955, 0)], 'chrome', 14, bh=0)
        emit(bm_lathe(box_prof(.4142, .4160, .0170, .0184), u, C, 28), RING_GLOW[1] if sg > 0 else RING_GLOW[2], g)

''' + _c[k:]
FAR = '''
def far_base():
    """LOD2: closed solids only. Two bored end cassettes with feet, four columns, two rotor rings with their emitters."""
    o = []
    for k in ends():
        q = [bm_lathe([(.735, 0), (.735, .455), (.590, .468), (.446, .468), (.446, .390), (.575, .130), (.575, 0)], Z, (0, 0, 0), 20, ref=X), xyp(sq(.480, .08), .700, .744)]
        for x, y in ((1, 1), (-1, 1), (1, -1), (-1, -1)): q.append(bm_box((x * .425, y * .425, .665), (.15, .15, .17)))
        for b in q: b.transform(XF[-1])
        o += q
    o += [bm_box((x * .427, y * .427, 0), (.074, .074, .95)) for x in (-1, 1) for y in (-1, 1)]
    for g, s in (('ring1', 1), ('ring2', -1)):
        C = Vector((OFF[g], 0, 0)); o.append(bm_lathe(box_prof(*sorted((s * .346, s * .384)), .393, .441), Z, C, 24, ref=X))
        for i in range(6): a = D2R(60 * i + s * TIP['az']); A = X * math.cos(a) + Y * math.sin(a); th = D2R(TIP['polar']); u = A * math.sin(th) + Z * s * math.cos(th); o.append(bm_box(C + u * .438, (.10, .030, .030), u, Z.cross(A)))
    return o
if BAKE:
    for p in PARTS: p.finish()
    OFF.pop('ring3'); core_ob, stacks, CONNECT_FREE, RINGS, FAR_BANDS = None, None, set(), [], []; LOD_RATIO = LODS_; HIGH_FLAT = 12; CAGE, RAY, FAR_LOD, SHRINK, QUARTER = .007, .03, 2, False, True
    log('parts', len(LOWS), 'high', len(HIGHS), 'emit', len(EMITS)); exec(open(os.path.join(KIT, 'kit_bake.py'), encoding='utf-8').read()); sys.exit(0)
'''; LODS_ = (.163,)
if '--bake' in __import__('sys').argv:      # game mesh: 36-sided collars, so the bearing race steps back 3.5 mm to keep the rotor clear of their flats
    # the winding: per turn as many chords as keep the error under 3 mm to either side, five sides under smooth normals; the combs behind it follow the bowl in fewer steps
    swap('Q = P[::4]; ', "Q, a = [], 0.0\n    while a < TAU * TURNS + .2: k = min(a / (TAU * TURNS), 1); r = .150 + .236 * k; w = math.acos(1 - .0060 / r); Q.append(Vector(((r + .0030) * math.cos(a), (r + .0030) * math.sin(a), .565 - .135 * k ** 1.25))); a += 2 * w\n    Q[-1] = P[-1].copy()\n    ")
    swap('(.0168 * math.cos(TAU * k / 6), .0168 * math.sin(TAU * k / 6)) for k in range(6)', '(.0186 * math.cos(TAU * k / 5), .0186 * math.sin(TAU * k / 5)) for k in range(5)')
    swap("pp = part(outline_loft(F), 'copper', bl=0, bh=0); HIGHS.remove(pp.hi); PARTS.remove(pp); bpy.data.objects.remove(pp.hi)", "_s = [0.0]; [_s.append(_s[-1] + (F[i + 1][0] - F[i][0]).length / .0125) for i in range(len(F) - 1)]; tiled(F, _s, .0125, 'GenCopperBar')")      # its surface is the tiling copper: no bake, no texels lost
    swap('+ .008, .150 + .236 * k) for k in [x / 10', '+ .002, .150 + .236 * k) for k in [x / 10')      # the liner's coarse game mesh meets the round turns at their middle, where its facets do not cut into them
    swap('for k in (.0, .25, .5, .75, 1)]', 'for k in (.0, .5, 1)]'); swap("bm_box((0, -.465, .668), (.34, .066, .140))", "bm_box((0, -.465, .669), (.34, .066, .142))")      # and the pad's top no longer lies in the plate's
    swap("lath([(.352, .4470),", "lath([(.352, .4505),"); swap("(.384, .4470)], 'gun', 96", "(.384, .4505)], 'gun', 96"); swap("lath(box_prof(.3525, .383, .4455, .4490), 'chrome', 84, bl=0, bh=.001)", "lath(box_prof(.3525, .383, .4490, .4525), 'chrome', 84, bh=.001, fn=extra)")
    swap("lath(box_prof(.3440, .3535, .4545, .4582), 'insul', 96, bl=0, bh=.001)", "lath(box_prof(.3440, .3535, .4545, .4582), 'insul', 96, bh=.001, fn=extra)")      # race and inner seal stand 1.5 mm proud: baked
k = _c.index("finish([('ring1'"); _c = _c[:k] + FAR + _c[k:]
if '--bake' in __import__('sys').argv: open(os.path.join(HERE, '..', '..', '..', 'bin', 'generator-1.5m', 'G-source.py'), 'w', encoding='utf-8').write(_c)
exec(_c)
