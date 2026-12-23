# Scale picture: the approved 2.5 m generator (bin/generator-hybrid/hybrid.blend, unchanged) beside the 5 m concept on one floor, and a 1.8 m measuring staff.
QX = 4.55; Q = Vector((QX, 0, -1.253)); QP = Vector((0, 0, .04)); have = {m.name: m for m in bpy.data.materials}
with bpy.data.libraries.load(os.path.join(ROOT, 'bin', 'generator-hybrid', 'hybrid.blend')) as (src, dst): dst.objects = src.objects
r1 = Matrix.Rotation(math.radians(24), 4, 'Z'); r2 = r1 @ Matrix.Rotation(math.radians(52), 4, 'X'); TQ = Matrix.Translation(QP)
for ob in dst.objects:
    if ob is None or ob.type != 'MESH' or ob.hide_render or 'grp' not in ob: continue      # no group: leftover boolean cutters
    sc.collection.objects.link(ob); g = ob['grp']; ob.matrix_world = Matrix.Translation(Q) @ (Matrix.Identity(4) if g == 'base' else TQ @ (r1 if g == 'ring1' else r2) @ TQ.inverted() @ Matrix.Translation((-10 if g == 'ring1' else -20, 0, 0)))
    for s in ob.material_slots:
        n = s.material.name.split('.')[0]
        if n in have: s.material = have[n]
        else: m = s.material; k = n[2:]; principled(m, *(SETS['hybrid'].get(k) or COMMON[k]), k == 'paint'); have[n] = m
l2 = bpy.data.lights.new('core2', 'POINT'); l2.energy = 0; l2.shadow_soft_size = .20; CL2 = l2; o2 = link('core2', l2); o2.location = Q + QP; o2.visible_camera = False
CORES.append(dict(ctr=list(Q + QP), rb=.42, kind=3))
for i in range(9):
    me = bpy.data.meshes.new('staff'); w_ = .03; x0, z0, z1 = 2.92, -2.503 + i * .2, -2.503 + (i + 1) * .2; me.from_pydata([(x0 + a * w_, -1.9 + b * w_, z) for z in (z0, z1) for a, b in ((-1, -1), (1, -1), (1, 1), (-1, 1))], [], [(0, 3, 2, 1), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])
    m = bpy.data.materials.new('staff'); m.use_nodes = True; m.node_tree.nodes['Principled BSDF'].inputs['Base Color'].default_value = ((.7, .7, .7, 1) if i % 2 else (.55, .10, .02, 1)); me.materials.append(m); link('staff', me)
