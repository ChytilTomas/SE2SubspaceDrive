# Scene of the build-menu icons (exec'd by render.py, --scene icon --block 15|25|50): one approved machine alone on a transparent film. Camera as the native block icons:
# from the front right and above, so the front stands on the left and the right side is seen beside it; the same camera angle, lens and light rig for all three.
BLOCK = opt('--block'); TURNS = [float(v) for v in opt('--pose').split(',')] if opt('--pose') else None; G = os.path.join(ROOT, 'bin'); SIZE = {'15': 1.32, '25': 2.5, '50': 5.0}[BLOCK]; SP = SIZE / 2.5 * 1.25
# ring poses are ordinary moments of the rotation; on the 2.5 m block one where neither ring crosses the core
if BLOCK == '15': me15()
else:
    for o in OBJ: bpy.data.objects.remove(o)
    if BLOCK == '25': place(load(os.path.join(G, 'generator-hybrid', 'hybrid.blend')), [('ring1', (0, 0, 1), None), ('ring2', (1, 0, 0), 'ring1')], TURNS or (-8, 80), Matrix.Identity(4), .04, dict(rb=.42, kind=3), (40, .20), True)
    else: J5 = json.load(open(os.path.join(G, 'generator-5m', 'C.json'))); place(load(os.path.join(G, 'generator-5m', 'C.blend')), J5['rings'], TURNS or (14, 38), Matrix.Identity(4), .15, J5['core'], (160, .50), True)
# native icons: bright soft key on the front, a paler top, cool light on the right side, thin rims from behind, no black shadow side
area((-3.4, -5.6, 2.6), 3.2, 4.2, 620, (1, .985, .96)); area((5.4, -3.0, 1.4), 1.6, 4.5, 250, (.86, .92, 1)); area((0, -.6, 5.6), 5.0, 2.4, 330); area((3.4, 4.8, 3.8), .9, 4.2, 480, (.86, .93, 1)); area((-4.6, 4.2, 2.6), .7, 4.0, 300, (1, .97, .93))
bg.inputs[0].default_value = (.17, .175, .19, 1); sc.render.film_transparent = True
SCENE_VIEWS = {'icon': S(float(opt('--az', 27)), float(opt('--el', 24)), SIZE * 4.1, lens=70)}
