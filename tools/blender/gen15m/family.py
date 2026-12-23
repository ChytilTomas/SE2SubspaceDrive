# The three generators together: the 1.5 m concept beside both approved ones (their unchanged model files). exec'd by render.py.
#   family = perspective picture on one floor with a 1.8 m measuring staff;  ortho = front, side and mounting-end views at one scale for the dimension sheet (sheets.py draws the lines)
G = os.path.join(ROOT, 'bin'); J5 = json.load(open(os.path.join(G, 'generator-5m', 'C.json'))); S25, S50 = (load(os.path.join(G, q, n)) for q, n in (('generator-hybrid', 'hybrid.blend'), ('generator-5m', 'C.blend')))
def m25(M, first): place(S25, [('ring1', (0, 0, 1), None), ('ring2', (1, 0, 0), 'ring1')], (24, 52), M, .04, dict(rb=.42, kind=3), (40, .20), first)
def m50(M, first): place(S50, J5['rings'], (14, 38), M, .15, J5['core'], (160, .50), first)
if SCENE == 'family':
    Z0 = -2.5; me15(MT(-4.72, -.45, Z0 + .75)); m25(MT(-2.35, 0, Z0 + 1.25), True); m50(MT(2.25, .9, 0), True)
    for i in range(9):
        me = bpy.data.meshes.new('staff'); w_ = .03; z0, z1 = Z0 + i * .2, Z0 + (i + 1) * .2; me.from_pydata([(-3.88 + a * w_, -.6 + b * w_, z) for z in (z0, z1) for a, b in ((-1, -1), (1, -1), (1, 1), (-1, 1))], [], [(0, 3, 2, 1), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])
        m = bpy.data.materials.new('staff'); m.use_nodes = True; m.node_tree.nodes['Principled BSDF'].inputs['Base Color'].default_value = ((.7, .7, .7, 1) if i % 2 else (.55, .10, .02, 1)); me.materials.append(m); link('staff', me)
    studio(); floor(Z0 - .0015, 5.0, 18.0); SCENE_VIEWS = {'family': S(-16, 8, 25, (-.40, 0, -.30), 82)}
else:
    ORTHO, SP = 18.0, 1.0      # square picture, width in m; rows of 5.9 m: machine centres (x) and rows (z) are used by sheets.py too
    for r, (z, R_) in enumerate(((5.9, Matrix.Identity(4)), (0, Matrix.Rotation(math.radians(-90), 4, 'Z')), (-5.9, RX(90)))): me15(MT(-6.6, 0, z) @ R_, r == 0); m25(MT(-2.9, 0, z) @ R_, r == 0); m50(MT(3.6, 0, z) @ R_, r == 0)
    area((-14, -22, 14), 8, 14, 5200, (1, .975, .94), (0, 0, 0)); area((15, -20, 2), 5, 16, 2600, (.88, .94, 1), (0, 0, 0)); area((0, -26, 0), 14, 20, 5200, (1, 1, 1), (0, 0, 0)); SCENE_VIEWS = {'ortho': S(0, 0, 30, lens=None)}
