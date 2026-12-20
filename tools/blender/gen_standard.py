# Standard Subspace Field Generator: high-detail source -> game mesh with baked PBR textures (Blender 5.x, headless).
#   blender -b --factory-startup --python tools/blender/gen_standard.py -- [--res 2048] [--quick] [--blend out.blend]
# Writes mod/blender/standard-game.json (game mesh LOD0-3, read by mod/make-generator-models.cjs) and the PNG sources in
# mod/SubspaceDrive/Assets/Generator/Textures/Standard (packed into .comptex by tools/make-generator-mod.py).
# Authoring space = the generator's: z up, front = -y, block centre at the origin, cell +-1.25 m. Rings are built about the pivot
# (0, 0, ZC) but shifted along x while baking (OFF) so neither selected-to-active rays nor AO see the other groups.
# Geometry carries the silhouette; bevels, seams, panel lines, bolts, vents, sockets and wear are baked from the high model.
import os, math
from mathutils import Vector
VARIANT, H, ZC = 'Standard', 1.25, 0.04
METAL, CORE, STATUS, TERM = 'GenStdMetal', 'SubspaceStdCore', 'SubspaceStatus', 'Terminal'
ATLASES = 3         # 2048 metal atlases (texel budget, ART_STANDARDS.md; 2 dropped under target once the mounting hardware was added)
RING_GLOW = {1: 'SubspaceRing1', 2: 'SubspaceRing2'}
OFF = {'base': 0.0, 'ring1': 10.0, 'ring2': 20.0}
# rings (mirrored in make-generator-models.cjs VARIANTS.Standard): radius, radial width, axial depth, face armour, rim armour
R1 = dict(R=.67, w=.10, d=.10, ta=.02, tw=.018)
R2 = dict(R=.48, w=.06, d=.08, ta=.015, tw=.012)
CORE_RB, CORE_KZ = .34 * .9, 1.15
PLASMA_DEEP, PLASMA_HOT = (.0, .015, .10), (.03, .38, 1.0)     # cyan
KIT = os.path.dirname(os.path.abspath(__file__))
exec(open(os.path.join(KIT, 'kit_parts.py'), encoding='utf-8').read())

# ================================================================ FRAME (group base)
# Open portal on a layered plinth. The plinth fills the 2.5 m cell; the upper housing (towers and beam) is shallow (half-depth D),
# so the rings read as standing in an open frame. Ring 1 sweeps a cylinder of radius ~.77 about Z: the towers stay at x >= .92.
D = .48
FLOOR = -.76     # plinth top; ring 1 sweeps a sphere of r ~.77 about the pivot (z .04), so .015 clear at the stack, more elsewhere
def frame():
    # ---- plinth (~23 % of the height): base slab with recessed cooling channels, raised painted tier around the stack well,
    # sculpted corner blocks, front status panel
    base = part(bm_box((0, 0, -1.13), (2.40, 2.40, .22)), 'gun', bl=.01, bh=.016)     # bottom 10 mm above the feet (no coplanar z-fight)
    h = (FLOOR + 1.02) / 2; zc_ = (FLOOR - 1.02) / 2
    tiers = [part(carved(bm_box((0, sy * .64, zc_), (2.36, .96, 2 * h)),                                          # y .16-1.12: full-depth tier
                         *[bm_box((x, sy * .66, FLOOR), (.40, .60, .04)) for x in (-.32, .32)]), 'paint', bl=.012, bh=.02) for sy in (-1, 1)]   # hatch pockets
    tiers += [part(bm_box((sx * .67, 0, zc_), (1.02, .32, 2 * h)), 'paint', bl=.004, bh=.008) for sx in (-1, 1)]     # x .16-1.18
    for sy, t in zip((-1, 1), tiers):
        N = Vector((0, sy, 0))
        part(xzp([(-.15, -1.22), (.15, -1.22), (.15, -1.05), (-.15, -1.05)], *ys(sy, 1.20, 1.23)), 'paint')
        bolts4((0, sy * 1.23, -1.135), N, X, .30, .17, .03, .009)
        for x in (-.35, .35):
            louvre(base, (x, sy * 1.20, -1.135), N, Z, .13, .28, 8, .05)      # vertical slats
            for fx, fz, fw, fh in ((x, -1.06, .36, .03), (x, -1.21, .36, .03), (x - .165, -1.135, .03, .18), (x + .165, -1.135, .03, .18)):
                part(bm_box((fx, sy * 1.215, fz), (fw, .03, fh)), 'gun')
        lip = part(xzp([(-.50, -1.02), (.50, -1.02), (.50, -.83), (.44, -.77), (-.44, -.77), (-.50, -.83)], *ys(sy, 1.11, 1.19)), 'paint', bl=.008, bh=.014)
        lamp((0, sy * 1.19, -.86), N, X, .44, .045, STATUS)
        groove_rect(lip, (0, sy * 1.19, -.86), N, X, .88, .11)
        groove_rect(lip, (0, sy * 1.19, -.95), N, X, .40, .05)
        bolts4((0, sy * 1.19, -.905), N, X, .92, .17, .03, .009)
        for x in (-.32, .32):   # service hatches sunk 8 mm in 20 mm pockets (clear of the conduit flanges at x .60)
            ht = part(bm_box((x, sy * .66, FLOOR - .014), (.36, .56, .012)), 'paint', bl=.004, bh=.006)
            groove_rect(ht, (x, sy * .66, FLOOR - .008), Z, X, .26, .44)
            well(ht, (x, sy * (.66 + .20), FLOOR - .008), Z, X, .12, .03, .008)        # lift slot
            bolts4((x, sy * .66, FLOOR - .008), Z, X, .36, .56, .03, .008)
        part(bm_box((0, sy * .82, FLOOR + .015), (.06, .50, .03)), 'gun', bl=.004, bh=.006)          # structural rail between them
        part(bm_box((0, sy * .82, FLOOR + .005), (.11, .52, .01)), 'gun', bl=.002, bh=.003)
        for y in (.64, 1.0): bolt((0, sy * y, FLOOR + .03), Z, .008)
    for sx in (-1, 1):
        N = Vector((sx, 0, 0))
        louvre(base, (sx * 1.20, 0, -1.135), N, Y, .80, .12, 5, .035)
        louvre(tiers[0], (sx * 1.18, -.32, -.89), N, Y, .36, .10, 3, .03)
        louvre(tiers[1], (sx * 1.18, .32, -.89), N, Y, .36, .10, 3, .03)
        for sy in (-1, 1):
            c = (sx * .90, sy * .90)
            cb = part(bm_prism(rrect(.70, .70, .13), X, Y, -1.25, -.70, (*c, 0)), 'paint', bl=.014, bh=.024)
            socket(cb, (sx * 1.0, sy * 1.0, -.70), Z, .06, .05)                       # flat top, round socket, bolts
            groove_rect(cb, (*c, -.70), Z, X, .52, .52)
            bolts4((*c, -.70), Z, X, .58, .58, .04, .010)
            socket(cb, (sx * 1.0, sy * 1.0, -1.25), -Z, .05, .03)                     # mounting pad underneath (bake detail)
            groove_rect(cb, (*c, -1.25), -Z, X, .52, .52)
            bolts4((*c, -1.25), -Z, X, .58, .58, .04, .010)
            for Nf, U, cen in ((X, Y, (sx * 1.25, c[1])), (Y, X, (c[0], sy * 1.25))):
                Nf = Vector(Nf) * (sx if Nf == X else sy)
                groove_rect(cb, (*cen, -1.02), Nf, U, .46, .30)
                cb.cut(bm_box(Vector((*cen, -.80)), (.64, .018, .012), U, Nf.cross(Vector(U))))      # horizontal panel line
                well(cb, (*cen, -1.02), Nf, U, .28, .18, .012)
    # underside (bake detail only, no game triangles; the four feet are the mounting pads at the cell bottom): bolted frame members
    # left between two recessed service panels and four louvred cooling bays, panel lines along the members
    ZB, Nd = -1.24, -Z
    for sy in (-1, 1):
        service_panel(base, (0, sy * .60, ZB), Nd, X, .56, .80, .025, .008, .010)
        groove_rect(base, (0, sy * .60, ZB), Nd, X, .66, .90)
        for x in (-.30, .30): bolt((x, sy * 1.12, ZB), Nd, .010)                       # edge rail between the feet
    for sx in (-1, 1):
        louvre(base, (sx * .83, 0, ZB), Nd, Y, .84, .50, 6, .03)
        groove_rect(base, (sx * .83, 0, ZB), Nd, Y, .94, .60)
        for y in (-.90, -.45, .45, .90): bolt((sx * .43, y, ZB), Nd, .010)              # longitudinal members
        bolt((sx * .18, 0, ZB), Nd, .010)                                                # cross member
    # bottom spindle stack (static), rising from the slab through the tier well; the bore takes ring 1's pin
    sp = ZC - R1['R'] - R1['w'] / 2 - R1['tw'] - .016      # top of the static stack, below ring 1
    part(cyl((0, 0, 0), Z, .15, -1.02, sp - .03, 32, .05), 'gun', bl=.004, bh=.008)
    part(cyl((0, 0, 0), Z, .11, sp - .03, sp, 32, .05), 'chrome', bl=.003, bh=.004)
    # two-tier octagonal pedestal; kept > .76 from the pivot (ring 1 sweeps a shell out to .743)
    ped = part(cyl((0, 0, 0), Z, .52, FLOOR, -.725, 8, .15), 'paint', bl=.004, bh=.007)
    part(cyl((0, 0, 0), Z, .42, -.725, -.695, 8, .24), 'gun', bl=.004, bh=.007)
    emit(cyl((0, 0, 0), Z, .424, -.715, -.705, 8, .40), STATUS)
    for i in range(8):
        a = (i + .5) * TAU / 8; bolt((.47 * math.cos(a), .47 * math.sin(a), -.725), Z, .010)
    part(cyl((0, 0, 0), Z, .22, FLOOR + .016, sp - .022, 32, .15), 'gun')                  # stepped bearing seat
    # ---- towers: core, deep foot shoulder, layered front plates with a recessed channel, side armour, big head shoulder
    for sx in (-1, 1):
        Nx = Vector((sx, 0, 0)); m = (lambda poly: poly) if sx > 0 else mirror_x
        core = part(carved(xzp(m([(.92, FLOOR), (1.06, FLOOR), (1.06, .90), (.92, .90)]), -D + .04, D - .04),
                            bm_box(Vector((sx * .99, 0, .05)), (.17, 2 * D, .86))), 'gun', bl=.01, bh=.016)   # bearing notch
        sh = part(xzp(m([(.925, FLOOR), (1.20, FLOOR), (1.20, -.58), (1.06, -.385), (.925, -.385)]), -D - .10, D + .10), 'paint', bl=.014, bh=.024)
        louvre(sh, (sx * 1.20, 0, -.66), Nx, Y, 1.0, .14, 4, .03)
        hd = part(carved(xzp(m([(.925, .485), (1.06, .485), (1.22, .62), (1.22, .70), (.925, .70)]), -D - .10, D + .10),
                          *[bm_box(Vector((sx * 1.07, sy * (D + .10), .50)), (.40, .13, .13), X, Vector((0, sy, 1)).normalized()) for sy in (-1, 1)]), 'paint', bl=.014, bh=.024)   # side-view chamfers
        for sy in (-1, 1):
            Ny = Vector((0, sy, 0)); yf = D + .10
            # foot and head corner armour: raised chamfered plates on the shoulder faces
            fa = part(xzp(m([(.96, FLOOR + .03), (1.17, FLOOR + .03), (1.17, -.60), (1.06, -.43), (.96, -.43)]), *ys(sy, yf, yf + .03)), 'paint', bl=.008, bh=.012)
            groove_rect(fa, (sx * 1.065, sy * (yf + .03), -.60), Ny, X, .14, .20)
            for z in (-.70, -.48): bolt((sx * 1.0, sy * (yf + .03), z), Ny)
            ha = part(xzp(m([(.96, .55), (1.06, .55), (1.19, .655), (1.19, .68), (.96, .68)]), *ys(sy, yf, yf + .03)), 'paint', bl=.006, bh=.01)
            bolt((sx * 1.0, sy * (yf + .03), .615), Ny)
            # tower front: outer armour column with a lamp; the bearing notch opens the inner tower
            oc = part(xzp(m([(1.08, -.50), (1.17, -.50), (1.20, -.46), (1.20, .56), (1.17, .60), (1.08, .60)]), *ys(sy, D - .04, D + .05)), 'paint')
            groove_rect(oc, (sx * 1.14, sy * (D + .05), .05), Ny, X, .08, .92)
            lamp((sx * 1.14, sy * (D + .05), .05), Ny, Z, .18, .028, STATUS)
            for z in (-.42, .52): bolt((sx * 1.14, sy * (D + .05), z), Ny)
            ig = part(xzp(m([(.92, .74), (.92, .93), (.73, .93)]), *ys(sy, D - .04, D + .02)), 'paint')     # inner top window chamfer
            bolt((sx * .87, sy * (D + .02), .89), Ny)
        # outer side armour: two layers, recessed channel louvre below
        sw_ = part(yzp([(-.42, -.42), (.42, -.42), (.42, .52), (-.42, .52)], *sorted((sx * 1.06, sx * 1.09))), 'gun')   # side wall behind the cover (closes the chamfer wedges)
        for z in (-.335, .43): louvre(sw_, (sx * 1.09, 0, z), Nx, Y, .56, .075, 3, .02)
        Co = Vector((sx * 1.06, 0, ZC))
        for sy in (-1, 1):
            part(bm_box((sx * 1.10, sy * .40, ZC), (.06, .10, .20)), 'gun')                 # lugs
        cover = part(yzp([(y, z + ZC) for y, z in rrect(.64, .62, .08)], *sorted((sx * 1.09, sx * 1.14))), 'paint')
        groove_rect(cover, (sx * 1.14, 0, ZC), Nx, Y, .52, .50)
        bolts4((sx * 1.14, 0, ZC), Nx, Y, .64, .62, .05, .015)
        c2 = part(yzp([(y, z + ZC) for y, z in rrect(.40, .38, .06)], *sorted((sx * 1.14, sx * 1.165))), 'paint', bl=.006, bh=.008)   # second armour layer
        groove_rect(c2, (sx * 1.165, 0, ZC), Nx, Y, .28, .26)
        bolts4((sx * 1.165, 0, ZC), Nx, Y, .40, .38, .04, .010)
        louvre(core, (sx * 1.06, 0, .43), Nx, Y, .60, .07, 2, .02)
        # window gussets (octagonal opening)
        for g in ([(.92, .52), (.92, .92), (.60, .92)], [(.92, FLOOR), (.92, -.48), (.64, FLOOR)]):
            part(xzp(m(g), -.30, .30), 'paint', bl=.008, bh=.014)
        # bearing housing: chamfered block standing out of the tower (cheeks reach past the tower front), drum, lit ring,
        # chrome face at x .79 facing ring 1's 3/9 hub (functional interface unchanged)
        A = -Nx; C = (sx * .92, 0, ZC)
        part(cyl(C, A, .33, -.14, -.10, 40), 'gun')                                        # mounting flange on the outer wall
        part(cyl(C, A, .28, -.10, .07, 40), 'paint')                                         # long bearing drum in the notch
        for k0, k1 in ((-.098, -.075), (.045, .068)): part(cyl(C, A, .295, k0, k1, 40), 'gun', bl=0)  # drum end bands
        for k in (-.04, -.01, .02): extra(cyl(C, A, .282, k, k + .006, 64), 'dark', .001)     # drum grooves (bake)
        for i in range(12):       # cooling ribs round the drum
            a = (i + .25) * TAU / 12; Dr = Vector((0, math.cos(a), math.sin(a)))
            part(bm_box(Vector(C) + A * -.015 + Dr * .287, (.10, .024, .014), A, Dr), 'mech', bl=.002, bh=.003)
        for i in range(12):
            a = (i + .5) * TAU / 12; bolt((sx * (.92 - .07), .25 * math.cos(a), ZC + .25 * math.sin(a)), A, .010)
        part(cyl(C, A, .235, .07, .10, 36), 'gun')                                           # step
        emit(cyl(C, A, .24, .08, .088, 56, .222), STATUS)
        part(cyl(C, A, .19, .10, .125, 32), 'paint')                                          # collar
        for i in range(8):
            a = (i + .5) * TAU / 8; bolt((sx * .795, .165 * math.cos(a), ZC + .165 * math.sin(a)), A, .008)
        part(cyl(C, A, .125, .125, .15, 28), 'gun')                                         # stepped shaft
        part(cyl(C, A, .09, .15, .16, 24), 'chrome', bl=.003, bh=.004)                       # shaft end at x .76 (hub sweep .743)
        # conduits: thick lines from the floor up the inner tower, following the octagonal opening into the beam
        for sy in (-1, 1):
            pipe([(sx * .60, sy * .40, FLOOR - .06), (sx * .60, sy * .40, FLOOR + .02), (sx * .66, sy * .40, FLOOR + .07), (sx * .76, sy * .40, FLOOR + .10), (sx * .83, sy * .40, -.60), (sx * .855, sy * .40, -.51), (sx * .90, sy * .40, -.455), (sx * .96, sy * .40, -.45), (sx * 1.04, sy * .40, -.45)], .06,
                 [((sx * .60, sy * .40, FLOOR), Z), ((sx * .92, sy * .40, -.45), Vector((-sx, 0, 0)))], (3, 5))   # ends sunk into the floor and tower
            pipe([(sx * .62, sy * .40, 1.00), (sx * .62, sy * .40, .89), (sx * .66, sy * .40, .82), (sx * .76, sy * .40, .75), (sx * .82, sy * .40, .70), (sx * .855, sy * .40, .61), (sx * .90, sy * .40, .555), (sx * .96, sy * .40, .55), (sx * 1.04, sy * .40, .55)], .06,
                 [((sx * .62, sy * .40, .92), -Z), ((sx * .92, sy * .40, .55), Vector((-sx, 0, 0)))], (3, 5))           # ends sunk into the beam and tower
            pipe([(sx * 1.04, sy * .36, -.40), (sx * 1.04, sy * .36, .50)], .022)          # thin line behind the drum
            pipe_clamp((sx * .76, sy * .40, FLOOR + .10), (.17, 0, .09 * sx), .06, (sx * .76, sy * .30, FLOOR + .10), Vector((0, sy, 0)))   # clamps onto the gussets
            pipe_clamp((sx * .76, sy * .40, .75), (.10, 0, -.05 * sx), .06, (sx * .76, sy * .30, .75), Vector((0, sy, 0)))
    # ---- top frame: chamfered corner caps over the towers, a recessed central beam with a cooling vent, front/back rails
    for sx in (-1, 1):
        m = (lambda poly: poly) if sx > 0 else mirror_x; Nx = Vector((sx, 0, 0))
        cap = part(carved(xzp(m([(.62, .93), (.925, .93), (.925, .70), (1.22, .70), (1.22, .82), (.80, 1.20), (.62, 1.20)]), -D - .10, D + .10),
                           *[bm_box(Vector((sx * .95, sy * (D + .10), 1.20)), (.70, .13, .13), X, Vector((0, sy, 1)).normalized()) for sy in (-1, 1)]), 'paint')
        Nc = Vector((sx * .671, 0, .742)); A_ = Vector((sx * 1.22, 0, .82)); u = Vector((-sx * .742, 0, .671))
        P = [A_ + u * .07, A_ + u * .49]
        sp_ = part(xzp(m([(abs(q.x), q.z) for q in (P[0], P[1], P[1] + Nc * .035, P[0] + Nc * .035)]), -D + .02, D - .02), 'paint', bl=.006, bh=.01)  # shoulder plate
        louvre(sp_, (P[0] + P[1]) / 2 + Nc * .035, Nc, Y, 2 * D - .30, .24, 4, .02)        # louvred shoulder, as on the sheet's side view
        for sy in (-1, 1):
            Ny = Vector((0, sy, 0))
            groove_rect(cap, (sx * .80, sy * (D + .10), 1.02), Ny, X, .20, .14)
            bolt((sx * .68, sy * (D + .10), 1.15), Ny); bolt((sx * 1.14, sy * (D + .10), .76), Ny)
            socket(cap, (sx * .71, sy * .28, 1.20), Z, .04, .03)
        louvre(cap, (sx * .71, 0, 1.20), Z, X, .10, .20, 3, .02)
        louvre(cap, (sx * 1.22, -.12 * sx, .76), Nx, Y, .26, .07, 2, .02)
    beam = part(bm_box((0, 0, 1.05), (1.70, 2 * D - .08, .26)), 'gun')
    louvre(beam, (0, 0, 1.18), Z, Y, .60, .26, 7, .05)                     # recessed central cooling vent
    for sx in (-1, 1):
        tp_ = part(bm_box((sx * .44, 0, 1.19), (.30, 2 * D - .20, .02)), 'paint')
        groove_rect(tp_, (sx * .44, 0, 1.20), Z, X, .22, .58)
    for sy in (-1, 1):
        Ny = Vector((0, sy, 0))
        for z0, z1 in ((.93, 1.02), (1.10, 1.17)):     # two rail bands; the gap between them is a real recessed slot
            part(xzp([(-.64, z0), (.64, z0), (.64, z1), (-.64, z1)], *ys(sy, D - .04, D + .02)), 'paint')
        for x in (-.50, .50): lamp((x, sy * (D + .02), .975), Ny, X, .14, .03, STATUS)
        for x in (-.30, .30): bolt((x, sy * (D + .02), 1.135), Ny)
    # top spindle (static), hanging from the beam; its bore takes ring 1's upper pin
    tp = ZC + R1['R'] + R1['w'] / 2 + R1['tw'] + .016
    part(cyl((0, 0, 0), Z, .24, .89, .92, 8, .05), 'paint')                                 # octagonal mount under the beam
    part(cyl((0, 0, 0), Z, .17, .855, .89, 32, .05), 'gun')
    part(cyl((0, 0, 0), Z, .19, .835, .855, 32, .05), 'paint')                               # collar
    part(cyl((0, 0, 0), Z, .13, tp + .03, .835, 32, .05), 'gun')
    part(cyl((0, 0, 0), Z, .10, tp, tp + .03, 32, .05), 'chrome', bl=.003, bh=.004)
    emit(cyl((0, 0, 0), Z, .174, .866, .876, 40, .16), STATUS)
    # terminal access on the +x tower head: a clean bolted armour cover (Phase 7A-2: the cyan screen and its bezel are gone);
    # its faces form the TerminalRight highlight section (TERMINAL_BOX, make-generator-models.cjs)
    part(bm_box((1.227, .30, .74), (.014, .24, .12)), 'paint', bl=.004, bh=.006)
    bolts4((1.234, .30, .74), X, Y, .24, .12, .028, .009)
    TERMINAL_BOX.extend([(1.218, .178, .678), (1.236, .422, .802)])
    return {'bottom_stack_top': sp, 'top_stack_bottom': tp}


def ring1():
    g = 'ring1'; C = Vector((OFF[g], 0, ZC)); s = R1
    ring_band(g, C, Y, Z, s, RING_GLOW[1], 2)
    ri = s['R'] - s['w'] / 2
    for D in (Z, -Z, X, -X): hub_block(g, C, Y, D, s)
    top = s['R'] + s['w'] / 2 + s['tw']
    for sz in (1, -1):   # spindle pins into the static stacks (bore .05)
        D = Z * sz
        part(cyl(C, D, .034, top - .01, top + .04, 24), 'brushed', g, bl=.002, bh=.003)   # tip .015 short of the bore floor
    for sx in (1, -1):   # 3/9 bearing bosses for ring 2 (bore .035), drive caps outward
        D = X * sx
        part(cyl(C, D, .062, ri - .045, ri - .011, 32, .035), 'chrome', g, bl=.003, bh=.004)
    return ri

def ring2(parent_ri):
    g = 'ring2'; C = Vector((OFF[g], 0, ZC)); s = R2
    ri, ro, da = ring_band(g, C, Z, X, s, RING_GLOW[2], 1)        # horizontal band, pivots at +-x
    ring_band(g, C, X, Y, s, RING_GLOW[2], 1)                     # vertical band (yz plane), crossing at +-y
    for D in (X, -X): hub_block(g, C, Z, D, s)
    for D in (Y, -Y):   # crossing hubs: square armour cap
        p = part(bm_box(C + D * (s['R'] + .0), (s['w'] + .03, s['d'] + 2 * s['ta'] + .03, s['d'] + 2 * s['ta'] + .03), D, X), 'gun', g, bl=.006, bh=.01)
        cap = C + D * (s['R'] + s['w'] / 2 + s['tw'] - .004)
        extra(bm_box(cap + D * .004, (.09, .09, .008), D.cross(X), X), 'paint', .003)
        emit(bm_box(cap + D * .0105, (.05, .012, .003), D.cross(X), X), RING_GLOW[2], g)
        emit(bm_box(cap + D * .0105, (.012, .05, .003), D.cross(X), X), RING_GLOW[2], g)
    top = s['R'] + s['w'] / 2 + s['tw']
    for sx in (1, -1):   # pivot pins into ring 1's bosses
        part(cyl(C, X * sx, .022, top - .01, parent_ri - .025, 20), 'brushed', g, bl=.002, bh=.003)


# ================================================================ build
stacks = frame()
for p in PARTS: p.finish()
PARTS.clear()
r1_ri = ring1(); ring2(r1_ri)
for p in PARTS: p.finish()
core_ob = None    # Phase 7A-2: the energy core is a native particle effect (make-generator-mod.py core_effect)
log('parts: low', len(LOWS), 'high', len(HIGHS), 'emit', len(EMITS))

def far_base():
    """LOD3 frame: closed solids (plinth, tower profiles, beam, bearings, pedestal, spindles)."""
    sp, tp = stacks['bottom_stack_top'], stacks['top_stack_bottom']
    parts = [bm_box((0, 0, (-1.25 + FLOOR) / 2), (2.40, 2.40, FLOOR + 1.25))]
    prof = [(.92, FLOOR), (1.20, FLOOR), (1.20, -.58), (1.12, -.46), (1.12, .58), (1.22, .70), (1.22, .82), (.80, 1.20), (.62, 1.20), (.62, .93), (.92, .93)]
    parts += [xzp(prof, -.52, .52), xzp(mirror_x(prof), -.52, .52), bm_box((0, 0, 1.05), (1.30, .88, .26))]
    parts += [cyl((sx * .92, 0, ZC), (-sx, 0, 0), .30, -.14, .16, 8) for sx in (-1, 1)]
    return parts + [cyl((0, 0, 0), Z, .50, FLOOR, -.70, 8), cyl((0, 0, 0), Z, .15, -.70, sp, 6), cyl((0, 0, 0), Z, .17, tp, .93, 6)]
RINGS = [R1, R2]
FAR_BANDS = [('ring1', R1, Y, Z, 12), ('ring2', R2, Z, X, 8), ('ring2', R2, X, Y, 8)]     # LOD3 ring proxies: (group, spec, normal, ref, segments)
exec(open(os.path.join(KIT, 'kit_bake.py'), encoding='utf-8').read())
