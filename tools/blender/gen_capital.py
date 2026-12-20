# Capital Subspace Field Generator (5 m cube): high-detail source -> game mesh with baked PBR textures (Blender 5.x, headless).
#   blender -b --factory-startup --python tools/blender/gen_capital.py -- [--res 2048] [--quick] [--uvonly] [--tally]
# Same pipeline as gen_standard.py (kit_parts.py, kit_bake.py; rules in planning/ART_STANDARDS.md). Writes mod/blender/capital-game.json
# and the PNG sources in mod/SubspaceDrive/Assets/Generator/Textures/Capital.
# Reference: the Capital six-view sheet (heavy-duty portal: stepped towers with diagonal supports, cooling fin banks, chamfered
# top corners, a capped top beam) and the Standard concept for materials. Three rings: Ring1 in the front plane turning about z on
# the static spindles, Ring2 concentric turning about x on Ring1's 3/9 bearings, Ring3 a gimbal cage turning about z on Ring2.
# Authoring space: z up, front = -y, block centre at the origin, cell +-2.5 m.
import os, math
from mathutils import Vector
VARIANT, H, ZC = 'Capital', 2.5, 0.15
METAL, CORE, STATUS, TERM = 'GenCapMetal', 'SubspaceCapCore', 'SubspaceStatus', 'Terminal'
# metal atlases (texel budget, ART_STANDARDS.md): 10 x 2048 meet it, but the SDK allows a 5 m model under 12 materials at
# LOD2 and 7 at LOD3, so 3 x 4096 (same memory)
ATLASES, ATLAS_RES = int(os.environ.get('CAP_ATLASES', 3)), 4096
RING_GLOW = {1: 'SubspaceRing1', 2: 'SubspaceRing2', 3: 'SubspaceRing3'}
OFF = {'base': 0.0, 'ring1': 10.0, 'ring2': 20.0, 'ring3': 30.0}
# rings (mirrored in make-generator-models.cjs VARIANTS.Capital): radius, radial width, axial depth, face armour, rim armour
R1 = dict(R=1.38, w=.22, d=.24, ta=.04, tw=.04)
R2 = dict(R=1.02, w=.14, d=.17, ta=.03, tw=.03)
R3 = dict(R=.74, w=.11, d=.17, ta=.022, tw=.018)
CORE_RB, CORE_KZ = .54, 1.0
PLASMA_DEEP, PLASMA_HOT = (.025, .0, .12), (.30, .22, 1.0)      # violet-blue
KIT = os.path.dirname(os.path.abspath(__file__))
exec(open(os.path.join(KIT, 'kit_parts.py'), encoding='utf-8').read())

top_of = lambda r: r['R'] + r['w'] / 2 + r['tw']        # outer radius of a band (rim armour included)
SWEEP = top_of(R1) + .02                                  # ring 1 turns about z: its sweep stays inside this sphere about the pivot
FLOOR = -1.62        # deck top: ring 1's bottom pin reaches z = -1.46, the pedestal sits below it
TX = 1.66            # tower inner face; ring 1's 3/9 hubs sweep r 1.54
TD = .95             # tower column half-depth (sheet side view: column ~2 m, head ~2.6 m, foot ~2.4 m)
LB, HD = 1.20, 1.30  # foot block and head half-depths

def fins(c, N, U, w, h, n, depth=.07, host=None, wd=.035):
    """Radiator bank (sheet side view): a dark well (wd, cut into the host's bake copy) with n thick light fins standing from its
    floor to depth proud of the face, chamfered tips, no frame: the fins read as exposed cooling plates, not a grille (U: across).
    wd stays within a bake ray's reach (cage 12 mm + ray 50 mm = 38 mm below the face): a deeper well baked stray texels."""
    N, U = Vector(N), Vector(U); V = N.cross(U); c = Vector(c)
    if host: well(host, c, N, U, w, h, wd)
    extra(bm_box(c - N * wd, (w, h, .006), U, V), 'vent', 0)
    for i in range(n):
        t = -w / 2 + (i + .5) * w / n
        part(bm_box(c + U * t + N * (depth - wd) / 2, (.46 * w / n, h + .04, depth + wd), U, V), 'paint', bl=.008, bh=.01)

# ================================================================ FRAME (group base)
def frame():
    # ---- plinth: heavy slab, painted deck, corner blocks with sockets, front bay with lamp, louvres
    slab = part(bm_box((0, 0, -2.265), (4.84, 4.84, .45)), 'paint', bl=.008, bh=.012)     # bottom 10 mm above the feet (no coplanar z-fight)
    deck = part(carved(bm_box((0, 0, (FLOOR - 2.04) / 2), (4.70, 4.70, FLOOR + 2.04)),
                       *[bm_box((0, sy * 2.08, FLOOR), (2.80, .16, .14)) for sy in (-1, 1)],
                       *[bm_box((0, sy * 1.49, FLOOR), (.14, 1.06, .14)) for sy in (-1, 1)],
                       *[bm_box((x, sy * 1.30, FLOOR), (.84, 1.0, .06)) for sy in (-1, 1) for x in (-1.0, 1.0)]), 'paint', bl=.008, bh=.01)
    for sy in (-1, 1):          # recessed service channels: front/rear (rail and cable) and a feed channel to the pedestal
        Ny = Vector((0, sy, 0))
        part(bm_box((0, sy * 2.04, FLOOR - .045), (2.80, .06, .05)), 'gun', bl=.003, bh=.004)
        part(cyl((0, sy * 2.12, FLOOR - .045), X, .022, -1.40, 1.40, 10), 'rubber', bl=0, bh=0)
        part(cyl((0, sy * 1.49, FLOOR - .045), Y, .03, -.53, .53, 12), 'rubber', bl=0, bh=0)
        for y in (1.20, 1.75): part(bm_box((0, sy * y, FLOOR - .055), (.13, .05, .03)), 'mech', bl=.003, bh=.004)   # cable saddles
        for x in (-1.0, 1.0):   # service hatches sunk 10 mm in 30 mm pockets
            ht = part(bm_box((x, sy * 1.30, FLOOR - .02), (.76, .92, .02)), 'paint', bl=.006, bh=.008)
            groove_rect(ht, (x, sy * 1.30, FLOOR - .01), Z, X, .58, .74)
            well(ht, (x, sy * 1.30 + sy * .30, FLOOR - .01), Z, X, .20, .05, .012)        # lift slot
            bolts4((x, sy * 1.30, FLOOR - .01), Z, X, .76, .92, .04, .011)
        for x in (-.40, .40):   # structural rails either side of the feed channel, bolted to the deck
            part(bm_box((x, sy * 1.49, FLOOR + .025), (.10, .94, .05)), 'gun', bl=.006, bh=.008)
            part(bm_box((x, sy * 1.49, FLOOR + .008), (.16, .96, .016)), 'gun', bl=.003, bh=.004)   # foot flange
            for y in (1.10, 1.49, 1.88): bolt((x, sy * y, FLOOR + .05), Z, .011)
    for sy in (-1, 1):
        N = Vector((0, sy, 0))
        for x in (-1.35, 1.35):
            louvre(slab, (x, sy * 2.42, -2.27), N, X, .80, .30, 7, .05)
            bolts4((x, sy * 2.42, -2.27), N, X, .98, .40, .04, .012)
        bay = part(xzp([(-.80, -2.04), (.80, -2.04), (.80, -1.62), (.70, -1.52), (-.70, -1.52), (-.80, -1.62)], *ys(sy, 2.35, 2.45)), 'paint', bl=.008, bh=.01)
        lamp((0, sy * 2.45, -1.66), N, X, .80, .05, STATUS)
        groove_rect(bay, (0, sy * 2.45, -1.66), N, X, 1.30, .14)
        groove_rect(bay, (0, sy * 2.45, -1.86), N, X, .90, .18)
        bolts4((0, sy * 2.45, -1.78), N, X, 1.50, .40, .04, .012)
        for x in (-1.35, 1.35): groove_rect(deck, (x, sy * 2.35, -1.75), N, X, .90, .40)
    for sx in (-1, 1):
        N = Vector((sx, 0, 0))
        louvre(slab, (sx * 2.42, 0, -2.27), N, Y, 1.6, .26, 8, .05)
        for sy in (-1, 1):       # corner blocks: chamfered, flat tops with a socket, panel lines on both faces
            c = (sx * 1.98, sy * 1.98)
            faces = ((X, Y, (sx * 2.48, c[1])), (Y, X, (c[0], sy * 2.48)))
            bays = [(Vector(Nf) * (sx if Nf == X else sy), Vector(U), Vector((*cen, -1.95))) for Nf, U, cen in faces]
            cb = part(carved(bm_prism(rrect(1.0, 1.0, .20), X, Y, -2.5, -1.30, (*c, 0)),
                             *[bm_box(p, (.50, .42, .20), U, Nf.cross(U)) for Nf, U, p in bays]), 'paint', bl=.008, bh=.01)
            for Nf, U, p in bays:    # service compartment: 100 mm deep bay with a pump on saddles and a valve block
                V = Nf.cross(U); bk = p - Nf * .10
                extra(bm_box(bk + Nf * .003, (.50, .42, .006), U, V), 'vent', 0)
                part(cyl(bk + Nf * .05 + V * .06, U, .045, -.17, .17, 16), 'brushed', bl=0, bh=.003)
                for u in (-.12, .12): part(bm_box(bk + Nf * .035 + U * u + V * .06, (.05, .10, .07), U, V), 'mech', bl=.003, bh=.004)
                part(bm_box(bk + Nf * .03 + V * -.12 + U * .10, (.14, .09, .06), U, V), 'mech', bl=.003, bh=.004)
                part(cyl(bk + Nf * .04 + V * -.12 - U * .10, Nf, .035, -.04, .04, 12), 'mech', bl=0, bh=.003)
            socket(cb, (sx * 2.13, sy * 2.13, -1.30), Z, .09, .06)
            groove_rect(cb, (*c, -1.30), Z, X, .72, .72)
            bolts4((*c, -1.30), Z, X, .80, .80, .05, .012)
            socket(cb, (sx * 2.13, sy * 2.13, -2.5), -Z, .09, .035)                   # mounting pad underneath (bake detail)
            groove_rect(cb, (*c, -2.5), -Z, X, .72, .72)
            bolts4((*c, -2.5), -Z, X, .80, .80, .05, .012)
            for Nf, U, cen in ((X, Y, (sx * 2.48, c[1])), (Y, X, (c[0], sy * 2.48))):
                Nf = Vector(Nf) * (sx if Nf == X else sy)
                groove_rect(cb, (*cen, -1.95), Nf, U, .66, .60)
                bolts4((*cen, -1.95), Nf, U, .70, .64, .05, .012)
                cb.cut(bm_box(Vector((*cen, -1.50)), (.92, .02, .014), U, Nf.cross(Vector(U))))
    # underside (bake detail only, no game triangles; the four feet are the mounting pads at the cell bottom), after the sheet's
    # bottom view: bolted frame members between recessed service panels, louvred cooling bays and edge slots, panel lines
    ZB, Nd = -2.49, -Z
    for sy in (-1, 1):
        service_panel(slab, (0, sy * .95, ZB), Nd, X, 1.0, 1.2, .025, .008, .014)
        groove_rect(slab, (0, sy * .95, ZB), Nd, X, 1.12, 1.32)
        louvre(slab, (0, sy * 2.15, ZB), Nd, X, 2.40, .26, 3, .03)                    # edge slots between the feet
        for x in (-.8, .8): bolt((x, sy * 1.82, ZB), Nd, .014)
    louvre(slab, (0, 0, ZB), Nd, X, .90, .22, 2, .03)                                  # centre slot on the cross member
    for sx in (-1, 1):
        service_panel(slab, (sx * 1.12, 0, ZB), Nd, X, .70, .70, .025, .008, .012)
        groove_rect(slab, (sx * 1.12, 0, ZB), Nd, X, .80, .80)
        louvre(slab, (sx * 2.15, 0, ZB), Nd, Y, 2.40, .26, 3, .03)
        for sy in (-1, 1):
            louvre(slab, (sx * 1.12, sy * .95, ZB), Nd, Y, .55, .60, 5, .03)
            groove_rect(slab, (sx * 1.12, sy * .95, ZB), Nd, Y, .65, .70)
        for y in (-1.9, -1.3, -.65, 0, .65, 1.3, 1.9): bolt((sx * .66, y, ZB), Nd, .014)   # longitudinal members
    # pedestal and the bottom spindle stack (its bore takes ring 1's lower pin)
    sp = ZC - top_of(R1) - .032
    ped = part(cyl((0, 0, 0), Z, 1.0, FLOOR, -1.58, 8, .30), 'paint', bl=.008, bh=.01)
    part(cyl((0, 0, 0), Z, .80, -1.58, -1.55, 8, .30), 'gun', bl=.006, bh=.008)          # seat disc under the stack
    for i in range(8):
        a = (i + .5) * TAU / 8; bolt((.91 * math.cos(a), .91 * math.sin(a), -1.58), Z, .014)
    part(cyl((0, 0, 0), Z, .40, -1.55, sp - .02, 40, .092), 'gun')                    # stack, bored for ring 1's pin
    part(cyl((0, 0, 0), Z, .48, -1.55, -1.50, 40, .38), 'paint')                         # base collar
    for i in range(8):
        a = (i + .5) * TAU / 8; bolt((.44 * math.cos(a), .44 * math.sin(a), -1.50), Z, .011)
    part(cyl((0, 0, 0), Z, .26, sp - .02, sp, 36, .092), 'chrome', bl=.003, bh=.004)
    part(cyl((0, 0, 0), Z, .445, -1.50, -1.478, 48, .395), 'brushed', bl=0, bh=.002)     # bearing race on the collar
    for i in range(8):        # radial gussets: collar to seat disc
        D = Vector((math.cos(i * TAU / 8), math.sin(i * TAU / 8), 0))
        part(bm_prism([(.46, -1.555), (.78, -1.555), (.78, -1.53), (.46, -1.49)], D, Z, -.016, .016), 'gun', bl=.003, bh=.004)
    emit(cyl((0, 0, 0), Z, .405, -1.47, -1.455, 48, .36), STATUS)
    # ---- towers
    for sx in (-1, 1):
        Nx = Vector((sx, 0, 0)); m = (lambda poly: poly) if sx > 0 else mirror_x
        core = part(carved(xzp(m([(TX, FLOOR), (1.98, FLOOR), (1.98, 1.90), (TX, 1.90)]), -TD + .06, TD - .06),
                           bm_box(Vector((sx * 1.82, 0, ZC)), (.36, 2 * TD, 1.24))), 'gun', bl=.008, bh=.012)      # bearing notch
        # lower block: wide foot with a chamfered top, carries the front plate / fin bank and the side fins
        lb = part(xzp(m([(1.62, FLOOR), (2.42, FLOOR), (2.42, -.86), (2.26, -.70), (1.62, -.70)]), -LB, LB), 'paint', bl=.008, bh=.01)
        part(xzp(m([(1.54, FLOOR), (2.46, FLOOR), (2.46, FLOOR + .05), (1.54, FLOOR + .05)]), -LB - .08, LB + .08), 'gun', bl=.006, bh=.008)   # foot flange
        for sy in (-1, 1):
            for x in (1.70, 2.02, 2.34): bolt((sx * x, sy * (LB + .04), FLOOR + .05), Z, .012)
        for y in (-.9, -.3, .3, .9): bolt((sx * 1.58, y, FLOOR + .05), Z, .012)
        # outer armour column and the head with the big 45-degree corner
        oc = part(carved(xzp(m([(1.98, -.70), (2.38, -.70), (2.44, -.64), (2.44, 1.00), (1.98, 1.00)]), -TD - .06, TD + .06),
                         bm_box(Vector((sx * 2.44, 0, -.37)), (.12, .44, .50))), 'paint', bl=.008, bh=.01)   # rib channel below the side cover
        cham = [bm_box(Vector((sx * 1.95, sy * HD, 2.42)), (1.2, .42, .42), X, Vector((0, 1, 1))) for sy in (-1, 1)]   # side-view top chamfers
        hd = part(carved(xzp(m([(1.44, 1.00), (2.42, 1.00), (2.42, 1.92), (1.92, 2.42), (1.44, 2.42)]), -HD, HD), *cham), 'paint', bl=.008, bh=.01)
        for sy in (-1, 1):
            Ny = Vector((0, sy, 0)); yf = HD
            if sx < 0:      # front-left foot: bolted armour plate (sheet); front-right: a cooling fin bank
                pl = part(xzp(m([(1.74, -1.36), (2.34, -1.36), (2.34, -.84), (1.74, -.84)]), *ys(sy, LB, LB + .04)), 'paint', bl=.008, bh=.01)
                groove_rect(pl, (sx * 2.04, sy * (LB + .04), -1.10), Ny, X, .46, .38); bolts4((sx * 2.04, sy * (LB + .04), -1.10), Ny, X, .60, .52, .05, .013)
            else:
                fins((sx * 2.04, sy * LB, -1.10), Ny, X, .52, .48, 4, .10, lb)
            # head front: raised chamfered plate, bolts, panel lines
            ha = part(xzp(m([(1.56, 1.10), (2.34, 1.10), (2.34, 1.80), (2.08, 2.06), (1.56, 2.06)]), *ys(sy, yf, yf + .04)), 'paint', bl=.008, bh=.01)
            well(ha, (sx * 1.86, sy * (yf + .04), 1.86), Ny, X, .44, .06, .02)          # dark slot under the chamfer
            ap = part(xzp(m([(x + 1.86, z + 1.44) for x, z in rrect(.44, .48, .07)]), *ys(sy, yf + .04, yf + .08)), 'paint', bl=.008, bh=.01)   # second armour layer
            groove_rect(ap, (sx * 1.86, sy * (yf + .08), 1.44), Ny, X, .30, .34)
            bolts4((sx * 1.86, sy * (yf + .08), 1.44), Ny, X, .44, .48, .05, .012)
            well(ha, (sx * 2.22, sy * (yf + .04), 1.45), Ny, Z, .56, .11, .035)        # piston channel beside it
            part(cyl((sx * 2.22, sy * (yf + .02), 1.45), Z, .028, -.25, .25, 14), 'brushed', bl=0, bh=.002)
            for z in (1.19, 1.71):
                part(bm_box((sx * 2.22, sy * (yf + .03), z), (.10, .06, .05), X, Ny.cross(X)), 'mech', bl=.003, bh=.004)
            # outer column front: two stacked plates with a lamp between
            for z0, z1 in ((-.62, -.02), (.30, .92)):
                op = part(xzp(m([(2.04, z0), (2.38, z0), (2.38, z1), (2.04, z1)]), *ys(sy, TD + .06, TD + .09)), 'paint', bl=.006, bh=.01)
                bolts4((sx * 2.21, sy * (TD + .09), (z0 + z1) / 2), Ny, X, .34, z1 - z0, .04, .012)
            lamp((sx * 2.21, sy * (TD + .06), .14), Ny, Z, .26, .045, STATUS)
            # inner column front above the bearing (the drum shows through the notch below)
            ic = part(xzp(m([(TX, ZC + .64), (1.98, ZC + .64), (1.98, 1.00), (TX, 1.00)]), *ys(sy, TD - .06, TD)), 'gun', bl=.006, bh=.01)
            lamp((sx * 1.81, sy * TD, ZC + .82), Ny, X, .18, .04, STATUS)
            # diagonal supports inside the window (front view): tower foot to the deck, tower head to the beam
            brace((sx * 1.00, sy * .60, FLOOR), Z, (sx * TX, sy * .60, -.62), -Nx, .15, .14, Ny)
            brace((sx * 1.44, sy * .60, 1.30), -Nx, (sx * 1.08, sy * .60, 1.86), -Z, .14, .14, Ny)
            # diagonal supports on the side (side view A-frame): deck corner to the tower column
            brace((sx * 2.30, sy * 1.72, -1.30), Z, (sx * 2.30, sy * (TD + .09), -.30), Ny, .20, .15, Nx)    # t .15: clear of the plate's side face
        # side face: lower fin bank, cover plate with a handle slot, upper fin bank (sheet side view), terminal on +x
        fins((sx * 2.42, 0, -1.20), Nx, Y, 1.44, .56, 8, .07, lb)      # on the flat side face below the chamfer
        cover = part(yzp([(y, z + .40) for y, z in rrect(.74, .92, .10)], *sorted((sx * 2.44, sx * 2.50))), 'paint', bl=.008, bh=.01)
        groove_rect(cover, (sx * 2.50, 0, .40), Nx, Y, .60, .78)
        bolts4((sx * 2.50, 0, .40), Nx, Y, .74, .92, .06, .016)
        # side column structure (sheet side view): a recessed channel of mechanical ribs on guide rods below the cover, layered
        # pilasters along both column edges, armour plates flanking the upper fin bank
        extra(bm_box((sx * 2.383, 0, -.37), (.006, .44, .50)), 'gun', 0)                 # dark channel back
        for k in range(6): part(bm_box((sx * 2.405, 0, -.58 + k * .088), (.05, .40, .03)), 'mech', bl=.003, bh=.004)
        for y in (-.17, .17): part(cyl((sx * 2.415, y, -.37), Z, .014, -.25, .25, 10), 'brushed', bl=0, bh=.002)
        for sy in (-1, 1):
            pil = part(yzp([(sy * .775 + y, z + .16) for y, z in rrect(.35, 1.38, .05)], *sorted((sx * 2.44, sx * 2.475))), 'paint', bl=.008, bh=.01)
            groove_rect(pil, (sx * 2.475, sy * .775, .16), Nx, Y, .25, 1.26)
            for z in (-.38, .70): bolt((sx * 2.475, sy * .775, z), Nx, .013)
            hp = part(yzp([(sy * .98 + y, z + 1.55) for y, z in rrect(.44, .60, .06)], *sorted((sx * 2.42, sx * 2.455))), 'paint', bl=.008, bh=.01)
            groove_rect(hp, (sx * 2.455, sy * .98, 1.55), Nx, Y, .32, .48)
            bolts4((sx * 2.455, sy * .98, 1.55), Nx, Y, .44, .60, .045, .012)
        sl = part(yzp([(y, z + 1.04) for y, z in rrect(.50, .16, .05)], *sorted((sx * 2.42, sx * 2.49))), 'paint', bl=.006, bh=.008)
        well(sl, (sx * 2.49, 0, 1.04), Nx, Y, .36, .05, .03)
        fins((sx * 2.42, 0, 1.58), Nx, Y, 1.30, .60, 7, .07, hd)
        # bearing housing (ring 1's 3/9 hubs sweep r 1.54): flange on the tower, drum, lit ring, collar, shaft face at x 1.58
        A = -Nx; C = (sx * 1.98, 0, ZC)
        part(cyl(C, A, .62, -.06, .02, 48), 'gun')                                   # mounting flange
        part(cyl(C, A, .55, .02, .24, 48), 'paint')                                   # drum
        for k0, k1 in ((.022, .06), (.20, .238)): part(cyl(C, A, .575, k0, k1, 48), 'gun', bl=0)
        for k in (.09, .12, .15): extra(cyl(C, A, .552, k, k + .01, 72), 'dark', .001)
        for i in range(16):       # cooling ribs round the drum
            a = (i + .25) * TAU / 16; D = Vector((0, math.cos(a), math.sin(a)))
            part(bm_box(Vector(C) + A * .13 + D * .565, (.12, .045, .024), A, D), 'mech', bl=.003, bh=.004)
        for i in range(12):
            a = (i + .5) * TAU / 12; bolt((sx * (1.98 - .02), .58 * math.cos(a), ZC + .58 * math.sin(a)), A, .014)
        part(cyl(C, A, .44, .24, .30, 40), 'gun')
        emit(cyl(C, A, .445, .26, .275, 64, .42), STATUS)
        part(cyl(C, A, .34, .30, .35, 36), 'paint')
        for i in range(8):
            a = (i + .5) * TAU / 8; bolt((sx * (1.98 - .35), .29 * math.cos(a), ZC + .29 * math.sin(a)), A, .012)
        part(cyl(C, A, .20, .35, .38, 32), 'gun')
        part(cyl(C, A, .15, .38, .40, 28), 'chrome', bl=.003, bh=.004)              # shaft end at x 1.58
        # conduits: floor to the tower foot, beam to the tower head (thick lines like the sheet's)
        for sy in (-1, 1):
            pipe([(sx * 1.10, sy * .30, FLOOR - .10), (sx * 1.10, sy * .30, FLOOR + .04), (sx * 1.22, sy * .30, FLOOR + .14), (sx * 1.42, sy * .30, FLOOR + .18), (sx * 1.56, sy * .30, FLOOR + .30), (sx * 1.72, sy * .30, FLOOR + .34)], .07,
                 [((sx * 1.10, sy * .30, FLOOR), Z), ((sx * 1.62, sy * .30, FLOOR + .34), Vector((-sx, 0, 0)))], (2, 3))
            pipe_clamp((sx * 1.42, sy * .30, FLOOR + .18), (1, 0, .2 * sx), .07, (sx * 1.42, sy * .30, FLOOR), Z)
            pipe([(sx * 1.00, sy * .30, 1.92), (sx * 1.00, sy * .30, 1.80), (sx * 1.12, sy * .30, 1.70), (sx * 1.30, sy * .30, 1.66), (sx * 1.50, sy * .30, 1.66), (sx * 1.72, sy * .30, 1.66)], .06,
                 [((sx * 1.00, sy * .30, 1.86), -Z), ((sx * 1.44, sy * .30, 1.66), Vector((-sx, 0, 0)))], (2, 3))
    # ---- top beam: rails, a capped central block with a lamp, louvred top plates; static top spindle
    beam = part(bm_box((0, 0, 2.10), (2.96, 2 * TD - .04, .48)), 'gun', bl=.008, bh=.012)
    for sx in (-1, 1):
        part(bm_box((sx * 1.415, 0, 2.10), (.05, 2 * TD + .10, .64)), 'paint', bl=.006, bh=.01)     # beam end flange
        for y in (-.80, -.30, .30, .80):
            for z in (1.82, 2.38): bolt((sx * 1.39, y, z), (-sx, 0, 0), .012)
    for sy in (-1, 1):
        Ny = Vector((0, sy, 0))
        for z0, z1 in ((1.88, 2.02), (2.18, 2.32)):
            rl = part(xzp([(-1.44, z0), (1.44, z0), (1.44, z1), (-1.44, z1)], *ys(sy, TD - .04, TD + .02)), 'paint', bl=.006, bh=.01)
        for x in (-1.0, 1.0): bolt((x, sy * (TD + .02), 2.25), Ny, .013)
        for sx in (-1, 1):      # rib segments in the recessed channel between the rails
            for x in (.74, .90, 1.06, 1.22, 1.38):
                part(bm_box((sx * x, sy * (TD - .015), 2.10), (.035, .16, .05), X, Ny.cross(X)), 'gun', bl=.003, bh=.004)
        for x in (-.95, .95): lamp((x, sy * (TD + .02), 1.95), Ny, X, .30, .04, STATUS)
    cap = part(bm_prism(rrect(1.20, 2 * TD + .16, .12), X, Y, 1.87, 2.46), 'paint', bl=.008, bh=.01)
    for sy in (-1, 1):
        Ny = Vector((0, sy, 0))
        lamp((0, sy * (TD + .08), 2.22), Ny, X, .70, .05, STATUS)
        groove_rect(cap, (0, sy * (TD + .08), 2.22), Ny, X, .96, .14)
        bolts4((0, sy * (TD + .08), 2.10), Ny, X, 1.06, .44, .04, .012)
    louvre(cap, (0, 0, 2.46), Z, Y, .64, .44, 6, .05)
    for sx in (-1, 1):
        tp_ = part(bm_box((sx * 1.0, 0, 2.35), (.70, 2 * TD - .24, .04)), 'paint', bl=.006, bh=.01)
        louvre(tp_, (sx * 1.0, 0, 2.37), Z, X, .44, .60, 5, .04)
        bolts4((sx * 1.0, 0, 2.37), Z, X, .66, .86, .04, .012)
    tp = ZC + top_of(R1) + .032
    part(cyl((0, 0, 0), Z, .46, 1.80, 1.86, 8, .092), 'paint')
    for i in range(8):
        a = (i + .5) * TAU / 8; bolt((.40 * math.cos(a), .40 * math.sin(a), 1.80), -Z, .011)
    part(cyl((0, 0, 0), Z, .34, 1.76, 1.80, 40, .092), 'gun')
    emit(cyl((0, 0, 0), Z, .345, 1.772, 1.788, 48, .30), STATUS)
    part(cyl((0, 0, 0), Z, .26, tp + .04, 1.76, 36, .092), 'gun')
    part(cyl((0, 0, 0), Z, .20, tp, tp + .04, 32, .092), 'chrome', bl=.003, bh=.004)
    # terminal access on the +x side, in the handle-slot band above the cover: a clean bolted armour cover seated on the column
    # and the head step (Phase 7A-2: the cyan screen and its housing are gone); its faces form the TerminalRight highlight section
    part(bm_box((2.4425, -.62, 1.04), (.045, .40, .26)), 'paint', bl=.006, bh=.008)
    bolts4((2.465, -.62, 1.04), X, Y, .40, .26, .045, .012)
    TERMINAL_BOX.extend([(2.418, -.823, .907), (2.468, -.417, 1.173)])
    return {'bottom_stack_top': sp, 'top_stack_bottom': tp}

# ================================================================ RINGS (about the pivot, shifted by OFF while baking)
def pin(g, C, D, r, t0, t1): part(cyl(C, D, r, t0, t1, 24), 'brushed', g, bl=.003, bh=.004)
def boss(g, C, D, pin_r, t0, t1):
    """Bearing boss inside a band for the child's pin (bore = pin + 32 mm: clearance >= 20 mm)."""
    part(cyl(C, D, pin_r + .032 + .06, t0, t1, 36, pin_r + .032), 'chrome', g, bl=.003, bh=.004)

def ring1():
    g = 'ring1'; C = Vector((OFF[g], 0, ZC)); s = R1
    ri, _, _ = ring_band(g, C, Y, Z, s, RING_GLOW[1], 3, 112)
    for D in (Z, -Z, X, -X): hub_block(g, C, Y, D, s)
    for D in (Z, -Z): pin(g, C, D, .06, top_of(s) - .02, top_of(s) + .07)           # into the static stacks
    for D in (X, -X): boss(g, C, D, .045, top_of(R2) + .04, ri + .012)               # ring 2's pivots
    return ri
def ring2(parent_ri):
    g = 'ring2'; C = Vector((OFF[g], 0, ZC)); s = R2
    ri, _, _ = ring_band(g, C, Y, X, s, RING_GLOW[2], 2, 96)
    for D in (X, -X, Z, -Z): hub_block(g, C, Y, D, s)
    for D in (X, -X): pin(g, C, D, .045, top_of(s) - .02, parent_ri - .054)
    for D in (Z, -Z): boss(g, C, D, .032, top_of(R3) + .04, ri + .012)               # ring 3's pivots
    return ri
def ring3(parent_ri):
    g = 'ring3'; C = Vector((OFF[g], 0, ZC)); s = R3
    ring_band(g, C, X, Z, s, RING_GLOW[3], 1, 72)       # vertical band (yz plane), pivots at +-z
    ring_band(g, C, Z, Y, s, RING_GLOW[3], 1, 72)       # horizontal band, crossing at +-y
    for D in (Z, -Z): hub_block(g, C, X, D, s)
    for D in (Y, -Y):   # crossing hubs: square armour cap with a lit cross
        part(bm_box(C + D * s['R'], (s['w'] + .04, s['d'] + 2 * s['ta'] + .04, s['d'] + 2 * s['ta'] + .04), D, Z), 'gun', g, bl=.006, bh=.01)
        cap = C + D * (top_of(s) - .004)
        extra(bm_box(cap + D * .004, (.13, .13, .008), D.cross(Z), Z), 'paint', .003)
        emit(bm_box(cap + D * .0125, (.08, .016, .004), D.cross(Z), Z), RING_GLOW[3], g)
        emit(bm_box(cap + D * .0125, (.016, .08, .004), D.cross(Z), Z), RING_GLOW[3], g)
    for D in (Z, -Z): pin(g, C, D, .032, top_of(s) - .015, parent_ri - .04)

# ================================================================ build
stacks = frame()
for p in PARTS: p.finish()
PARTS.clear()
ri1 = ring1(); ri2 = ring2(ri1); ring3(ri2)
for p in PARTS: p.finish()
core_ob = None    # Phase 7A-2: the energy core is a native particle effect (make-generator-mod.py core_effect)
log('parts: low', len(LOWS), 'high', len(HIGHS), 'emit', len(EMITS))

def far_base():
    """LOD3 frame: closed solids (slab and deck, towers, heads, beam, bearings, pedestal, spindles)."""
    sp, tp = stacks['bottom_stack_top'], stacks['top_stack_bottom']
    parts = [bm_box((0, 0, (-2.5 + FLOOR) / 2), (4.84, 4.84, FLOOR + 2.5))]
    prof = [(TX, FLOOR), (2.42, FLOOR), (2.42, 1.92), (1.92, 2.42), (1.44, 2.42), (1.44, 1.90), (TX, 1.90)]
    parts += [xzp(prof, -TD - .06, TD + .06), xzp(mirror_x(prof), -TD - .06, TD + .06), bm_box((0, 0, 2.14), (2.90, 2 * TD + .16, .56))]
    parts += [cyl((sx * 1.98, 0, ZC), (-sx, 0, 0), .58, -.06, .40, 8) for sx in (-1, 1)]
    return parts + [cyl((0, 0, 0), Z, 1.0, FLOOR, -1.55, 8), cyl((0, 0, 0), Z, .40, -1.55, sp, 6), cyl((0, 0, 0), Z, .34, tp, 1.86, 6)]
RINGS = [R1, R2, R3]
FAR_BANDS = [('ring1', R1, Y, Z, 16), ('ring2', R2, Y, X, 12), ('ring3', R3, X, Z, 10), ('ring3', R3, Z, Y, 10)]
exec(open(os.path.join(KIT, 'kit_bake.py'), encoding='utf-8').read())
