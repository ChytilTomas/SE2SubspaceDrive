"""Generate mod/SubspaceDrive definitions: the Standard and Capital Subspace Field Generator blocks (Phase 6.5-1, Phase 7A).

Copies of the vanilla large-grid Gyroscope250 prefab chain with the gyroscope component replaced by a plain, cell-less Electricity
ResourceContainerComponent in Charge mode, the Phase 7A models (mod/make-generator-models.cjs, read through mod/generator-models.json),
nested ring subparts with infinite-rotation animation, a working-state material swap and native construction stages.
Run: node mod/make-generator-models.cjs, then python tools/make-generator-mod.py   (rewrites the files; GUIDs are deterministic)."""
import base64, hashlib, json, math, os, re, uuid

NS = uuid.UUID('6f1a3c52-5d0b-4c2e-9a77-5b3e2d9c1a10')
def g(name): return str(uuid.uuid5(NS, name))

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'mod', 'SubspaceDrive')
ASSETS = os.path.join(ROOT, 'Assets', 'Generator')
VANILLA_PROJECT = '56dacb76-e25e-468a-9432-21964a9a0569'

# vanilla Gyroscope250 definitions (Content/Blocks/Gyroscopes/Gyroscopes/250)
V = dict(binding='949dfe65-fd5f-4cd8-97bd-97d7d8911f73', server='4465b025-4193-407f-9a2e-b04f0e51271c',
         server_comp='467d7f80-fa63-4dfe-8c20-eabd29d0778d', client='44b6257b-7d9f-41e4-bbfc-0257a52719ca',
         client_comp='4fe29788-1c11-4cf5-922e-ced377b7482d', model='feabc9b2-53d5-4eb9-a79e-c780661fb5db',
         breakable='949e9ef2-4927-4477-b49f-96b99f923c34', powerable='eb548712-a5ee-4816-88fc-363be4ca2a27')
GYRO_KEY = 'c232d09e-aa3a-490a-85e2-caa6094b4fa6'           # GyroscopeComponent slot, removed
CONTAINER_KEY = '591d2c4e-9c3e-4a46-8a6a-da2ab112e9df'      # ResourceContainerComponent slot (ZZBatteriesOld template)
CONTAINER_TYPE = 'Game2:Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources.ResourceContainerComponent'
ELECTRICITY = 'bcded093-f5c0-4997-af3a-a6fbd853ad66'
ANIM_KEY = '53b4b38e-fc40-4e82-930e-f0b5b1319812'

N = {k: g('SubspaceFieldGenerator.' + k) for k in
     ('binding', 'server', 'server_comp', 'client', 'client_comp', 'model', 'breakable', 'powerable', 'container',
      'kind', 'group', 'subcategory')}

SERVER_KEYS = ['b7bf405c-71aa-46a1-a5ec-4c690f2ab7e3', 'e58b8f69-45da-40d4-82b0-f1a82564a53a', 'd358358e-30b3-484a-b8b8-2e5568c7298b',
               'bc5652a0-1296-4040-adc3-a2b9c35d5afc', '4f2bc5f9-6a6d-4347-a1eb-5937cbce6727', ANIM_KEY, CONTAINER_KEY]
CLIENT_KEYS = ['b7bf405c-71aa-46a1-a5ec-4c690f2ab7e3', 'e58b8f69-45da-40d4-82b0-f1a82564a53a', 'a1687822-b4c2-4bcb-961e-3e44fae3221d',
               'd358358e-30b3-484a-b8b8-2e5568c7298b', 'bc5652a0-1296-4040-adc3-a2b9c35d5afc', '72e2ef60-d699-48a2-9959-4e246eecdacc',
               '24f8dfe2-6b3f-4764-a9db-6e4383dcae5d', '4f2bc5f9-6a6d-4347-a1eb-5937cbce6727', '15b03c91-198a-459a-9713-a04182db2663',
               'd2d6eded-8753-4fdb-809f-6daeefaa4dbf', ANIM_KEY]
BUNDLES = {"System.Runtime": "1.0.0.0", "VRage": "2.0.1.2878"}
BUNDLES_GAME = {"Game2": "2.0.1.2878", "System.Runtime": "1.0.0.0", "VRage": "2.0.1.2878"}

def meta(path, asset_id, definition_set=None):
    """The minimal metafile the SDK needs next to every asset; the exporter completes it in its staging copy. definition_set "Core"
    loads the definition at game start (culture texts are read then, LocalizationPackage.LoadBaseCultureAssets); the default loads
    with the world."""
    items = [{"$Type": "VRage:Keen.VRage.ContentPipeline.Definitions.DefinitionSetItem", "DefinitionSetName": definition_set}] if definition_set else []
    with open(path + '.meta', 'w', encoding='utf-8', newline='\n') as f:
        json.dump({"$Bundles": {"System.Runtime": "1.0.0.0", "VRage": "2.0.1.5907"}, "$Type": "VRage:Keen.VRage.ContentPipeline.Metafiles.MetaData",
                   "$Value": {"AssetID": asset_id, "InternalItems": items}}, f, indent=2)
        f.write('\n')

def put(name, type_, value, bundles=BUNDLES_GAME):
    os.makedirs(os.path.dirname(os.path.join(ASSETS, name)), exist_ok=True)
    with open(os.path.join(ASSETS, name), 'w', encoding='utf-8', newline='\n') as f:
        json.dump({"$Bundles": bundles, "$Type": type_, "$Value": value}, f, indent=2)
        f.write('\n')
    meta(os.path.join(ASSETS, name), (value.get('Manipulator') or value)['Guid'])

def partial(name, base, definition_type, manipulator):
    put(name, 'VRage:Keen.VRage.ContentPipeline.Definitions.PartialDefinitionDiff',
        {"BaseDefinition": base, "PartialDefinitionKind": "Copy", "Manipulator": manipulator,
         "DefinitionType": definition_type, "PriorityOverride": False}, BUNDLES_GAME)

def keys_delta(keys, changed, removed=()):
    return {"$DeltaEncoded": True, "Keys": keys, "Changed": changed, "Removed": list(removed)}

def update(i, definition): return {"Kind": "Update", "Index": i, "Value": {"Definition": definition}}

MANIFEST = json.load(open(os.path.join(ROOT, '..', 'generator-models.json'), encoding='utf-8'))
TEMPLATE_MODEL = 'f104e970-bdcc-4a09-892d-8cc96e039998'      # BlockModelComponentDefinition template (vanilla, LPT)
TEMPLATE_BREAKABLE = 'a74c6fd1-fa39-4f24-89cb-17a46e65cfd7'
TERMINAL_DUMMY = 'b15d441f-88d0-4722-a377-7adfd75579e7'
PARTICLES_DUMMY = 'e9f28118-a0cf-4c6c-b6ad-2e0719e6cf5a'
EMISSIVE_OFF = 'd2648963-ef2b-442d-af7b-ee3d79dad677'
ROTATING_DUMMY = g('SubspaceFieldGenerator.RotatingSubpartDummy')
CM = {1: '2a8225c1-df6c-41a7-ad6f-b58a77bdd88d', 2: 'd5d7f641-9756-4776-abb5-ffd52f2f80a8', 3: '9f97552e-a56c-4f5a-8c6c-3be96ab453f5',
      9: '857c023a-0cbb-43e0-9af4-5ce18d9ab587', 12: 'f49fee87-8abf-4faf-89d1-d49b9ef46a0b', 14: '851d4d6e-9ec8-467f-87a5-06ef06e97336'}

# Phase 7A emissive materials (native PBR emissive template, as LPT's LaserPowerAmber). PackedValue = A<<24 | B<<16 | G<<8 | R.
# Multipliers stay below the vanilla 40 so the glow reads as accent, not bloom. Only Core/CoreDormant/Ready are used by the
# working-state swapper now; the rest are for the plugin-driven state lights of a later Phase 7 stage.
MATERIALS = {'SubspaceCoreDormant': ((120, 80, 255), 1.5), 'SubspaceCore': ((110, 85, 255), 26), 'SubspaceReady': ((60, 200, 255), 22),
             'SubspaceCharging': ((255, 140, 20), 22), 'SubspaceWarp1': ((40, 110, 255), 26), 'SubspaceWarp2': ((95, 60, 255), 28),
             'SubspaceWarp3': ((175, 60, 255), 30), 'SubspaceLow': ((255, 90, 10), 22), 'SubspaceDepleted': ((130, 12, 10), 6),
             'SubspaceWarning': ((255, 25, 15), 30), 'SubspaceFilament': ((185, 205, 255), 34)}
MAT = {k: g('SubspaceMaterial.' + k) for k in MATERIALS}
for name, ((r, gg, b), mult) in MATERIALS.items():
    put(f'Materials/{name}.def', 'VRage:Keen.VRage.Core.Render.Materials.Templates.PBREmissiveMaterialDefinitionObjectBuilder',
        {"Guid": MAT[name], "DefaultState": "3f35202a-dc1a-4747-915a-0ac7af2e2286", "PinTextures": False,
         "ColorMetalTexture": "{G}76cf6d96-06d9-47ca-969d-04b74fe3e47f", "NormalRoughnessTexture": "{G}897d2860-3dec-4627-95c8-1c12c99a81cc",
         "ExtensionsTexture": "{G}57263e99-0d91-4465-a326-b9653d454cfd", "EmissivityMultiplier": mult,
         "EmissiveColor": {"PackedValue": (255 << 24) | (b << 16) | (gg << 8) | r}, "EmissiveColorStrength": 1, "ColorizationWhenOff": 0},
        {"System.Runtime": "1.0.0.0", "VRage": "2.0.1.2878"})

# Standard generator, Blender pipeline (tools/blender/gen_standard.py): baked PNG sources -> composite textures (.comptex, vanilla
# PBRMaterialTemplate presets) -> a PBR material for the metal and an emissive pair for the plasma core (dormant / lit).
TEXDIRS = ('Textures/Standard', 'Textures/Capital')
PRESET = {'cm': 'b8c12ad6-a10b-4fdb-bbc0-8f2d655380f0', 'nr': '91156de7-286c-4574-8b47-7ef12981f5a6', 'add': 'aa524acf-9017-43ff-a5d8-48fcbc48cade'}
def asset_meta(path, asset_id):
    """Metafile with the file hash, as the Editor writes it for textures and composite textures."""
    digest = base64.b64encode(hashlib.md5(open(path, 'rb').read()).digest()).decode()
    with open(path + '.meta', 'w', encoding='utf-8', newline='\n') as f:
        json.dump({"$Bundles": {"Game2": "4.0.0.3169", "System.Runtime": "1.0.0.0", "VRage": "4.0.0.3169"},
                   "$Type": "VRage:Keen.VRage.ContentPipeline.Metafiles.MetaData",
                   "$Value": {"AssetID": asset_id, "InternalItems": [
                       {"$Type": "VRage:Keen.VRage.ContentPipeline.Project.Structure.FileInfoMetaDataItem", "FileHash": digest},
                       {"$Type": "VRage:Keen.VRage.ContentPipeline.Project.Features.AssetProcessing.AssetProcessingMetaDataItem",
                        "ProcessorInfo": {"Version": 0, "Identifier": ""}, "ContentFiles": None, "Problems": [], "DependenciesHashes": [],
                        "AssetHash": "", "OverrideDetachedState": False, "IgnoredErrors": "None"}]}}, f, indent=2)
        f.write('\n')
SRC = "VRage:Keen.VRage.ContentPipeline.Textures.Composite.CompositeTextureSourceModel"
def t(png): return {"$Type": SRC, "Texture": '{G}' + g('SubspaceTexture.' + png), "ConstantValue": 0, "SourceSelection": "Texture"}
def c(v): return {"$Type": SRC, "Texture": None, "ConstantValue": v, "SourceSelection": "Constant"}
def comptex(texdir, stem, kind, sources):
    path = os.path.join(ASSETS, texdir, f'{stem}_{kind}.comptex')
    with open(path, 'w', encoding='utf-8', newline='\n') as f:
        json.dump({"$Bundles": {"System.Runtime": "1.0.0.0", "VRage": "0.11.0.140"},
                   "$Type": "VRage:Keen.VRage.ContentPipeline.Textures.Composite.CompositeTextureModel",
                   "$Value": {"PresetReference": '{G}' + PRESET[kind], "Rotation": "None", "Flip": "None",
                              "PresetModel": {"TextureSourceModels": sources}}}, f, indent=2)
        f.write('\n')
    asset_meta(path, g(f'SubspaceTexture.{stem}_{kind}.comptex'))
    return '{G}' + g(f'SubspaceTexture.{stem}_{kind}.comptex')
def textures(texdir, stem, cm, nr, add):
    return {"ColorMetalTexture": comptex(texdir, stem, 'cm', cm), "NormalRoughnessTexture": comptex(texdir, stem, 'nr', nr),
            "ExtensionsTexture": comptex(texdir, stem, 'add', add)}
# per Blender variant: texture folder, metal atlases (every <metal>[B, C, ...]_albedo.png baked), plasma core, core emissive colour
# core emissive colour (the colour bright texels blend to): lightened towards white-hot in the final polish, multiplier unchanged
for texdir, metal, core, (cr, cg, cb) in (('Textures/Standard', 'GenStdMetal', 'SubspaceStdCore', (105, 210, 255)),
                                         ('Textures/Capital', 'GenCapMetal', 'SubspaceCapCore', (140, 120, 255))):
    folder = os.path.join(ASSETS, texdir)
    for png in sorted(f for f in os.listdir(folder) if f.endswith('.png')):
        asset_meta(os.path.join(folder, png), g('SubspaceTexture.' + png))
    for mname in sorted(f[:-len('_albedo.png')] for f in os.listdir(folder) if re.fullmatch(metal + r'[A-Z]?_albedo\.png', f)):
        m = lambda k: t(f'{mname}_{k}.png')
        put(f'Materials/{mname}.def', 'VRage:Keen.VRage.Core.Render.Materials.Templates.PBRMaterialDefinitionObjectBuilder',
            {"Guid": g('SubspaceMaterial.' + mname), "DefaultState": "28b46a4e-18ee-459f-a3b1-f268e7a20801", "PinTextures": False,
             **textures(texdir, mname, [m('albedo')] * 3 + [m('metal'), c(1)], [m('normal')] * 3 + [m('roughness')], [m('ao'), c(0), m('colormask'), c(1)]),
             "EmissivityMultiplier": 0}, {"System.Runtime": "1.0.0.0", "VRage": "2.0.1.2878"})
    if not os.path.exists(os.path.join(folder, core + '_albedo.png')):
        continue                                    # Phase 7A-2: no static core sphere; the core is a particle effect (core_effect)
    core_tex = textures(texdir, core, [t(core + '_albedo.png')] * 3 + [c(0), c(1)], [c(.5), c(.5), c(1), c(.35)],
                        [c(1), t(core + '_emissive.png'), c(0), c(1)])
    for name, mult in ((core + 'Dormant', 1.2), (core, 6)):
        MAT[name] = g('SubspaceMaterial.' + name)
        put(f'Materials/{name}.def', 'VRage:Keen.VRage.Core.Render.Materials.Templates.PBREmissiveMaterialDefinitionObjectBuilder',
            {"Guid": MAT[name], "DefaultState": "3f35202a-dc1a-4747-915a-0ac7af2e2286", "PinTextures": False, **core_tex,
             "EmissivityMultiplier": mult, "EmissiveColor": {"PackedValue": (255 << 24) | (cb << 16) | (cg << 8) | cr}, "EmissiveColorStrength": 1,
             "ColorizationWhenOff": 0}, {"System.Runtime": "1.0.0.0", "VRage": "2.0.1.2878"})
put('SubspaceRotatingSubpart_DummyType.def', 'VRage:Keen.VRage.Core.Model.DummyTypeDefinitionObjectBuilder', {"Guid": ROTATING_DUMMY}, BUNDLES)

# ---- Phase 7A-2 energy core: a native looped particle effect in the block's OnUsedParticleEffects slot. The game starts it when the
# block starts working (built, on, powered), stops emitting when it stops (the field fades as its particles die out), restarts it from
# the block state on load and disposes it with the block: per generator, client-side only, no plugin code and no network traffic.
# Layers (all in grid-local space, so the field rides with the ship through transit): a dark plasma haze, the hot plasma body,
# flickering filament arcs, a pulsing white-hot heart and drifting motes. Every layer uses a vanilla flipbook or glow atlas.
SDK_PARTICLES = None
for _line in open(os.path.join(ROOT, '..', '..', 'Game2Dir.local.props'), encoding='utf-8'):
    if '<Game2Dir>' in _line:
        SDK_PARTICLES = os.path.join(os.path.dirname(os.path.dirname(_line.split('<Game2Dir>')[1].split('</Game2Dir>')[0])),
                                     'Space Engineers 2 - Mod SDK', 'GameData', 'Vanilla', 'Assets', 'System', 'Particles')
EMITTER_TEMPLATE = json.load(open(os.path.join(SDK_PARTICLES, 'Blocks', 'Reactor', '250', 'ParticleEmitter_Reactor250_Electricity_A.def'), encoding='utf-8'))
ATLAS = {   # vanilla atlases: texture, frames in atlas, first frame, frames, frame rate
    'arcs': ('{G}92ef9f01-e16c-4178-8f78-2c0b6a7df845', (16, 4), 0, 32, 30),     # Reactor250 electricity
    'flame': ('{G}63cd1bce-f5d8-419e-b338-154eb309c6ef', (8, 8), 32, 32, 16),    # Reactor250 fire, played slower: rolling plasma
    'glow': ('{G}63eaa9aa-e08f-4a87-a3d2-1cb28f681a2b', (1, 1), 0, 1, 0),        # Delfos glow
    'dot': ('{G}6e5854ae-5747-4634-80ae-c2529420cc23', (1, 1), 0, 1, 0)}         # Reactor250 white dot
VR = {"System.Runtime": "1.0.0.0", "VRage": "4.0.0.319"}

def timeline(n, points):
    return {"KeyFrames": {"_data": [{"Key": g(f'{n}.{i}'), "Value": {"Value": v, "Key": k}} for i, (k, v) in enumerate(points)]}}
def per_particle(n, points):      # emitter time 0 -> values over the particle's age 0..1 (1-4 keys, the first at 0)
    return timeline(n, [(0, timeline(n + '.age', points))])
def xyz(x, y=None, z=None): return {"X": x, "Y": x if y is None else y, "Z": x if z is None else z}
def rgba(c, a): return {"X": c[0], "Y": c[1], "Z": c[2], "W": a}

def emitter(n, atlas, *, pps, life, life_var, radius, shell, speed, size, size_var, emissivity, colour, alpha, spin, thickness=1.0, value_var=0.0):
    """One layer. radius: emitter size (m; sized as a radius, which also contains the field if the engine reads a diameter);
    size, emissivity, alpha: (age, value) keys; colour: (age, rgb) keys matched to alpha."""
    d = json.loads(json.dumps(EMITTER_TEMPLATE)); v = d["$Value"]; d["$Bundles"] = VR
    v["Guid"] = g(n)
    T = v["TimeLines"]
    T["AccelerationFactor"] = per_particle(n + '.acc', [(0, 0)])
    T["ParticlesPerSecond"] = timeline(n + '.pps', [(0, pps)])
    T["ParticleLifeSpan"] = timeline(n + '.life', [(0, life)])
    T["EmitterSize"] = timeline(n + '.size', [(0, xyz(radius))])
    T["EmitterShellThickness"] = timeline(n + '.shell', [(0, shell)])
    T["ConeAngle"] = timeline(n + '.cone', [(0, 360)]); T["ConeInnerAngle"] = timeline(n + '.cone0', [(0, 0)])
    T["LinearVelocity"] = timeline(n + '.vel', [(0, speed)]); T["LinearVelocityVariance"] = timeline(n + '.velv', [(0, speed * .5)])
    T["Color"] = per_particle(n + '.colour', [(k, rgba(c, a)) for (k, c), (_, a) in zip(colour, alpha)])
    T["ScatteringIntensity"] = per_particle(n + '.scatter', [(0, 0)])
    T["Emissivity"] = per_particle(n + '.emis', emissivity)
    T["ParticleSize"] = per_particle(n + '.psize', size)
    T["ParticleThickness"] = per_particle(n + '.thick', [(0, thickness)])
    T["Offset"] = timeline(n + '.offset', [(0, xyz(0))])
    v["EmitterFlags"] = {k: k in ("EnableRandomRotation", "EnableLocalSpaceSimulation") for k in v["EmitterFlags"]}
    v["EmissionParameters"].update({"ParticleBurst": 0, "ParticleLifeSpanVariance": life_var, "Direction": xyz(0, 0, 1), "AngularVelocity": 0,
                                    "AngularVelocityVariance": spin, "RotationAngle": xyz(0), "RotationAngleVariance": xyz(0)})
    v["SimulationParameters"].update({"Bounciness": 0, "AngularVelocityCollisionMultiplier": 0, "CollisionCountToKill": 0, "EmitterMotionInheritance": 1})
    v["RenderingParameters"].update({"HueColorVariance": .01, "SaturationColorVariance": .05, "ValueColorVariance": value_var,
                                     "ParticleSizeVariance": size_var, "SoftParticleDistanceScale": 0, "CameraSoftRadius": 0, "DistanceScalingFactor": 0})
    tex, frames, first, count, fps = ATLAS[atlas]
    v["AnimationParameters"].update({"NumFramesInAtlas": dict(zip('XY', frames)), "FirstFrameIndex": first, "NumFramesInAnimation": count,
                                     "AnimationFramerate": fps, "AnimationStartTimeVariance": 1 if count > 1 else 0, "AtlasTexture": tex,
                                     "TextureIsMonochromatic": True, "TextureIsAdditive": True, "FlowMapTexture": None, "FlowMapStrength": 0})
    put(f'Particles/{n}.def', 'VRage:Keen.VRage.Render.Data.ParticleEmitterDefinitionObjectBuilder', v, VR)
    reach = radius + speed * 1.5 * life * (1 + life_var) + max(s for _, s in size) * (1 + size_var) / 2
    return g(n), reach

def core_effect(name, r, deep, hot, white, intensity=1.0, duration=3.7):
    """The shared energy-core effect: r = the radius the field must stay inside (clear of the innermost ring), colours deep (outer
    plasma), hot (body) and white (filaments, heart), intensity scales every layer's emissivity. Returns the effect id."""
    e = lambda pts: [(k, round(x * intensity, 3)) for k, x in pts]
    layers = [
        emitter(name + '.Haze', 'flame', pps=14, life=2.6, life_var=.35, radius=.36 * r, shell=1, speed=.03 * r, spin=.8,
                size=[(0, .50 * r), (.5, .72 * r), (1, .58 * r)], size_var=.25, emissivity=e([(0, 1.0), (.5, 2.5), (1, 1.0)]),
                colour=[(0, deep), (.5, deep), (1, deep)], alpha=[(0, 0), (.5, .55), (1, 0)], value_var=.15),
        emitter(name + '.Body', 'flame', pps=22, life=1.7, life_var=.3, radius=.30 * r, shell=1, speed=.04 * r, spin=1.2,
                size=[(0, .32 * r), (.5, .52 * r), (1, .40 * r)], size_var=.3, emissivity=e([(0, 5.0), (.4, 11.0), (1, 4.0)]),
                colour=[(0, hot), (.4, hot), (1, deep)], alpha=[(0, 0), (.4, .75), (1, 0)], value_var=.2),
        emitter(name + '.Filaments', 'arcs', pps=9, life=.55, life_var=.4, radius=.25 * r, shell=1, speed=0, spin=2.5, thickness=2,
                size=[(0, .75 * r), (1, .60 * r)], size_var=.3, emissivity=e([(0, 18.0), (.4, 28.0), (1, 8.0)]),
                colour=[(0, white), (.6, white), (1, hot)], alpha=[(0, 1), (.6, .9), (1, 0)], value_var=.25),
        emitter(name + '.Heart', 'glow', pps=2.2, life=2.2, life_var=.45, radius=.05 * r, shell=1, speed=0, spin=.3,
                size=[(0, .50 * r), (.4, .82 * r), (.75, .68 * r), (1, .48 * r)], size_var=.25, emissivity=e([(0, 3.0), (.4, 8.0), (1, 2.5)]),
                colour=[(0, white), (.4, white), (1, hot)], alpha=[(0, 0), (.3, .7), (1, 0)], value_var=.2),
        emitter(name + '.Motes', 'dot', pps=30, life=1.2, life_var=.4, radius=.35 * r, shell=.5, speed=.06 * r, spin=0,
                size=[(0, .03 * r), (1, .02 * r)], size_var=.4, emissivity=e([(0, 20.0), (.5, 25.0), (1, 0.0)]),
                colour=[(0, white), (.5, white), (1, hot)], alpha=[(0, 0), (.3, 1), (1, 0)], value_var=.3)]
    for lid, reach in layers:
        assert reach <= r + 1e-6, f'{name}: a layer reaches {reach:.3f} m, outside the {r:.3f} m field'
    print(f'{name}: field {r:.3f} m, layer reach', ' '.join(f'{reach / r:.2f}' for _, reach in layers), '(x field radius)')
    put(f'Particles/{name}.def', 'VRage:Keen.VRage.Render.Data.ParticleEffectDefinitionObjectBuilder',
        {"Guid": g(name), "EffectDuration": duration, "EffectDurationVariation": 0, "EffectMaxDistance": 60 * r, "IsLooping": True,
         "ParticleEmitters": [{"Key": g(f'{name}.slot.{i}'), "Value": {"Definition": lid, "Parameters": {
             "GlobalScaleFactor": 1, "EmitterLifeTime": duration, "EmitterStartTime": 0, "GravityMultiplier": 0, "WindMultiplier": 0}}}
             for i, (lid, _) in enumerate(layers)],
         "ParticleAudio": None, "ParticleLight": []}, VR)
    return g(name)

CORE_DUMMY = g('SubspaceFieldGenerator.CoreDummy')
put('SubspaceCore_DummyType.def', 'VRage:Keen.VRage.Core.Model.DummyTypeDefinitionObjectBuilder', {"Guid": CORE_DUMMY}, BUNDLES)
GYRO_EFFECTS = '6e4d880c-5e8d-4829-a77e-9c631528f7b3'   # vanilla Gyroscope250 BlockEffects (damage effects, the GyroscopeMID hum)

def tr(pos=(0, 0, 0), q=(0, 0, 0, 1), euler=(0, 0, 0)):
    return {"Transform": {"Position": dict(zip('XYZ', pos)), "Orientation": dict(zip('XYZW', q))}, "EulerHint": dict(zip('XYZ', euler))}

SLOTS = [('ModelComponent', 'VRage:Keen.VRage.Game.Components.Models.ModelComponent'),
         ('ChildTransformComponent', 'VRage:Keen.VRage.Core.Game.Components.ChildTransformComponent'),
         ('IRenderParent', 'Game2:Keen.Game2.Client.GameSystems.Render.ParentRenderAdapterComponent'),
         ('HierarchyComponent', 'VRage:Keen.VRage.Core.Game.Components.HierarchyComponent'),
         ('ModelRenderBaseComponent', 'Game2:Keen.Game2.Client.GameSystems.Render.ModelRenderComponent'),
         ('RigidAnimationComponent', 'VRage:Keen.VRage.Core.Game.GameSystems.RigidAnimations.InfiniteRotationAnimationComponent')]

def subparts(prefix, man, speeds):
    """Nested ring subparts as vanilla Gyroscope250 (S1 > S2 > S3): per ring a ModelComponent definition, an infinite-rotation
    definition about the ring's own axis (in its parent's frame, rings are authored at rest pose about the block centre) and an
    entity composite; one prefab nests them. Returns the prefab id."""
    levels = []
    for k, (model, axis) in enumerate(zip(man['models']['rings'], man['ringAxes'])):
        n = f'{prefix}.Ring{k+1}'
        keys = [g(f'{n}.slot.{s}') for s, _ in SLOTS]
        put(f'Subparts/{prefix}_Ring{k+1}_Model.def', 'VRage:Keen.VRage.Game.Components.Models.ModelComponentDefinitionObjectBuilder',
            {"Guid": g(n + '.model'), "Model": '{G}' + model, "Dummies": []}, BUNDLES)
        put(f'Subparts/{prefix}_Ring{k+1}_Rotation.def', 'VRage:Keen.VRage.Core.Game.GameSystems.RigidAnimations.InfiniteRotationAnimationDefinitionObjectBuilder',
            {"Guid": g(n + '.rotation'), "RotationAxis": dict(zip('XYZ', axis)), "AngularSpeed": speeds[k], "AngularSpeedup": 120, "AngularSlowdown": 80}, BUNDLES)
        defs = [g(n + '.model'), None, None, None, None, g(n + '.rotation')]
        put(f'Subparts/{prefix}_Ring{k+1}.def', 'VRage:Keen.VRage.DCS.Definitions.EntityCompositeDefinitionObjectBuilder',
            {"Guid": g(n + '.composite'), "TagSlots": [{"$Key": s, "$Value": key} for (s, _), key in zip(SLOTS, keys)],
             "Components": [{"Key": key, "Value": {"Definition": d, "Type": ty}} for (_, ty), key, d in zip(SLOTS, keys, defs)]})
        levels.append((g(n + '.composite'), keys))
    def entity(i, oid):
        comp, keys = levels[i]
        children = [{"Key": g(f'{prefix}.Ring{i+2}.child'), "Value": entity(i + 1, oid + 1)}] if i + 1 < len(levels) else []
        obs = [{"Key": keys[0], "Value": None},
               {"Key": keys[1], "Value": {"$Type": "VRage:Keen.VRage.Core.Game.Components.ChildTransformComponentObjectBuilder", "TransformWithEulerHint": tr()}},
               {"Key": keys[2], "Value": None},
               {"Key": keys[3], "Value": {"$Type": "VRage:Keen.VRage.Core.Game.Components.HierarchyComponentObjectBuilder", "Children": children}},
               {"Key": keys[4], "Value": None}, {"Key": keys[5], "Value": None}]
        e = {"Definition": comp, "ObjectBuilders": obs, "DebugName": f'Ring{i+1}'}
        return e if i == 0 else {"$ObjectId": oid, **e}
    prefab = g(prefix + '.Subparts')
    put(f'Subparts/{prefix}_Subparts.def', 'VRage:Keen.VRage.Core.Game.Definitions.PrefabDefinitionObjectBuilder',
        {"Guid": prefab, "_entity": entity(0, -1)}, BUNDLES)
    return prefab

def block(prefix, N, man, ui_name, recipe, capacity_kj, charge_kw, speeds, core, density=None):
    """One generator block: prefab chain copied from vanilla Gyroscope250 with the gyroscope component swapped for the charge-only
    container, Phase 7A model, ring subparts, working-state material swap and native construction stages."""
    models = man['models']
    # prefab binding -> server and client prefabs
    partial(f'{prefix}.partialdef', V['binding'], 'VRage:Keen.VRage.Multiplayer.Data.PrefabBindingDefinition',
            {"Guid": N['binding'], "ServerComposite": N['server_comp'], "ClientPrefab": N['client']})
    # server: gyroscope slot out, cell-less charge-only container in (prefab starts empty, Charge mode)
    partial(f'{prefix}_Server.partialdef', V['server'], 'VRage:Keen.VRage.Core.Game.Definitions.PrefabDefinition',
            {"Guid": N['server'], "_entity": {"Definition": N['server_comp'],
             "ObjectBuilders": keys_delta(SERVER_KEYS, [{"Kind": "Insert", "Index": 6, "Value": {
                 "$Type": "Game2:Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources.ResourceContainerObjectBuilder",
                 "CurrentChargeLevel": 0, "Mode": "Charge"}}], [GYRO_KEY])}})
    partial(f'{prefix}_ServerComposition.partialdef', V['server_comp'], 'VRage:Keen.VRage.DCS.Definitions.EntityCompositeDefinition',
            {"Guid": N['server_comp'],
             "TagSlots": {"$DeltaEncoded": True, "RemovedKeys": [], "ModifiedKeys": [{"$Key": "ResourceContainerComponent", "$Value": CONTAINER_KEY}]},
             "Components": keys_delta(SERVER_KEYS, [update(2, N['model']), update(3, N['breakable']), update(4, N['powerable']),
                 {"Kind": "Insert", "Index": 6, "Value": {"Definition": N['container'], "Type": CONTAINER_TYPE}}], [GYRO_KEY])})
    # client: gyroscope composition with our model, swapper and ring subparts. The container is server-only: the game's world-set
    # validation rejects a ResourceContainerComponent on a client composition ("Server-only component ... should not be on client compositions").
    partial(f'{prefix}_Client.partialdef', V['client'], 'VRage:Keen.VRage.Core.Game.Definitions.PrefabDefinition',
            {"Guid": N['client'], "_entity": {"Definition": N['client_comp']}})
    partial(f'{prefix}_ClientComposition.partialdef', V['client_comp'], 'VRage:Keen.VRage.DCS.Definitions.EntityCompositeDefinition',
            {"Guid": N['client_comp'], "Components": keys_delta(CLIENT_KEYS, [update(3, N['model']), update(4, N['breakable']),
                update(5, N['effects']), update(7, N['powerable']), update(8, N['swapper']), update(9, N['subparts'])])})
    # energy core (Phase 7A-2): the gyroscope's block effects (damage particles, the hum whose stop also stops the looped effect's
    # emission) plus the core effect at the SubspaceCore dummy, the ring pivot
    partial(f'{prefix}_BlockEffects.partialdef', GYRO_EFFECTS, 'Game2:Keen.Game2.Client.WorldObjects.CubeBlocks.Effects.BlockEffectsComponentDefinition',
            {"Guid": N['effects'], "OnUsedParticleEffects": {"ParticleEffect": core_effect(f'{prefix}_Core', *core), "Dummy": CORE_DUMMY, "Scale": 1},
             "OnUseAudio": None})     # no inherited GyroscopeMID hum: the plugin's generator audio is the block's working sound
    # ring subparts, spawned at the RotatingSubpart dummy while the block is functional; their baked copies in the fractured model hide then
    prefab = subparts(prefix, man, speeds)
    put(f'{prefix}_SubParts.def', 'Game2:Keen.Game2.Client.WorldObjects.CubeBlocks.Effects.ConditionalSubPartsDefinitionObjectBuilder',
        {"Guid": N['subparts'], "SubParts": {ROTATING_DUMMY: prefab},
         "MeshPartsToHideWhenActive": [{"Key": g(f'{prefix}.hide.{p}'), "Value": p} for p in man['hideWhenActive']]})
    # working state: dormant core -> lit core, ring inlays and status strips -> Ready (charge gauge, warning lamps: plugin, later stage)
    # Capital accents are violet (sheet): status strips and rings 1 and 3 light Warp II violet, ring 2 the cyan Ready
    accent = (lambda k: MAT['SubspaceReady'] if k == 2 else MAT['SubspaceWarp2']) if prefix.endswith('Capital') else (lambda k: MAT['SubspaceReady'])
    lit = {'SubspaceCore': MAT['SubspaceCore'], 'SubspaceFilament': MAT['SubspaceFilament'], **{k: MAT[k] for k in ('SubspaceStdCore', 'SubspaceCapCore') if k in MAT},
           'SubspaceStatus': accent(0),
           **{f'SubspaceRing{k+1}': accent(k + 1) for k in range(len(models['rings']))}}
    present = {p.split('-', 1)[1].removesuffix('_Subpart') for p in man['fracturedParts']}
    lit = {k: v for k, v in lit.items() if k in present}     # only materials the model has
    frac = sorted({p.split('-', 1)[0] for p in man['fracturedParts']})
    swaps = list(lit.items()) + [(f'{f}-{k}', v) for f in frac for k, v in lit.items() if f'{f}-{k}' in man['fracturedParts']]
    put(f'{prefix}_BlockMaterialSwapper.def', 'Game2:Keen.Game2.Client.WorldObjects.CubeBlocks.Render.BlockMaterialSwapperDefinitionObjectBuilder',
        {"Guid": N['swapper'], "WorkingReplacementModels": ['{G}' + m for m in [models['base'], models['fractured'], models['damaged'], *models['rings']]],
         "WorkingReplacementsMeshParts": [{"$Key": k, "$Value": v} for k, v in swaps]})
    # model: Phase 7A geometry; terminal on the right column (+x), rings pivot above the block centre (manifest pivot, model offset 0.125)
    s = man['sizeMetres']/2.5
    dummies = [("TerminalRight", tr(man['terminal'], (0, -0.70710677, 0, 0.70710677), (0, -90, 0)), (0.3*s, 0.3*s, 0.1*s), TERMINAL_DUMMY,
                {"Id": "Fracture_02"}, {"HighlightSection": {"Id": "TerminalRight"}}),
               ("RotatingSubpart", tr(tuple(man['pivot'])), (1, 1, 1), ROTATING_DUMMY, None, {}),
               ("Particles", tr((0.125, 0.125, 0.125)), (1, 1, 1), PARTICLES_DUMMY, None, {}),
               ("SubspaceCore", tr(tuple(man['pivot'])), (1, 1, 1), CORE_DUMMY, None, {})]
    hidden = lambda p: p.split('-', 1)[1].startswith('Subspace') or p.split('-', 1)[1] == 'Terminal'
    change = lambda seed, part, show, mat=None, damaged=False: {"Key": g(seed), "Value": {"MeshPart": part, "ShowPart": show, "SetMaterial": mat,
                                                                       "ResetToSkinMaterial": False, "ApplyOnlyWhenDamaged": damaged}}
    stages = []
    for i, (bound, cm) in enumerate([(0, 1), (0.1, 2), (0.2, 3), (0.3, 9), (0.5333, 12), (0.7667, 14)]):
        parts = [change(f'{prefix}.stage{i}.{p}', p, False if hidden(p) else None, None if hidden(p) else CM[cm])
                 for p in man['fracturedParts'] if i == 0 or not hidden(p)]
        stages.append({"Key": g(f'{prefix}.stage{i}'), "Value": {"BuildRatioLowerBound": bound, "Model": '{G}' + models['fractured'] if i == 0 else None,
                                                                "PartChanges": {"_data": parts}}})
    screen = any(p.split('-', 1)[1] == 'Terminal' for p in man['fracturedParts'])     # Phase 7A-2: no screen, nothing to hide when damaged
    stages.append({"Key": g(f'{prefix}.stage.done'), "Value": {"BuildRatioLowerBound": 1, "Model": '{G}' + models['base'],
                   "PartChanges": {"_data": [change(f'{prefix}.dead.Terminal', 'Terminal', False, None, True)] if screen else []}}})
    partial(f'{prefix}_BlockModelDefinition.partialdef', TEMPLATE_MODEL, 'Game2:Keen.Game2.Simulation.WorldObjects.CubeBlocks.Models.BlockModelComponentDefinition',
            {"Guid": N['model'], "Model": '{G}' + models['base'],
             "Dummies": {"$DeltaEncoded": True, "Keys": [g(f'{prefix}.dummy.{d[0]}') for d in dummies],
                         "Changed": [{"Kind": "Insert", "Index": i, "Value": {"Name": n, "Transform": t, "Scale": dict(zip('XYZ', sc)), "Type": ty,
                                      "SupportingFracture": sf, **extra}} for i, (n, t, sc, ty, sf, extra) in enumerate(dummies)], "Removed": []},
             "FractureModel": '{G}' + models['fractured'], "DamagedModel": '{G}' + models['damaged'], "BuildProgressModels": stages})
    partial(f'{prefix}_BreakableBlockDefinition.partialdef', TEMPLATE_BREAKABLE, 'Game2:Keen.Game2.Simulation.WorldObjects.CubeBlocks.BreakableBlockDefinition',
            {"Guid": N['breakable'], "CriticalFractures": {"$DeltaEncoded": True, "Removed": [], "Added": [{"Id": "Fracture_01"}, {"Id": "Fracture_02"}]}})
    # the block: needs electricity present, no idle draw; same G-screen kind for both sizes
    # build-menu icon: rendered by tools/make-icons.py (like the Laser Power Transmission icons); stable asset id
    icon = os.path.join(ASSETS, f'{prefix}_Icon.png')
    assert os.path.exists(icon), f'{icon}: run tools/make-icons.py first'
    meta(icon, g(f'{prefix}.icon'))
    powerable = {"Guid": N['powerable'], "UIData": {"Name": ui_name, "Icon": "{G}" + g(f'{prefix}.icon')},
                 "BlockKind": N_KIND, "ConsumedResource": {"Amount": 0}}
    if recipe: powerable["Recipe"] = recipe
    if density: powerable["Density"] = density
    partial(f'{prefix}_PowerableBlockDefinition.partialdef', V['powerable'], 'Game2:Keen.Game2.Simulation.WorldObjects.CubeBlocks.PowerableBlockDefinition', powerable)
    # 1 SC = 1 MJ = 1000 kW*s. Discharge rate only satisfies the "charge below discharge" rule and is never used (Charge mode has no producer).
    put(f'{prefix}_ResourceContainerDefinition.def',
        'Game2:Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources.ResourceContainerDefinitionObjectBuilder',
        {"Guid": N['container'], "ResourceType": ELECTRICITY, "ProductionPriority": {"Priority": 0}, "MaxCapacity": capacity_kj,
         "MaxChargingRate": charge_kw, "MaxDischargeRate": charge_kw + 1, "InfiniteSourceInCreative": False, "ChargeLevelInCreative": None,
         "DisplaySemantics": "ChargeDischarge"})

N_KIND = N['kind']
N.update(swapper=g('SubspaceFieldGenerator.swapper'), subparts=g('SubspaceFieldGenerator.subparts'), effects=g('SubspaceFieldGenerator.effects'))
NC = {k: g('SubspaceFieldGeneratorCapital.' + k) for k in
      ('binding', 'server', 'server_comp', 'client', 'client_comp', 'model', 'breakable', 'powerable', 'container', 'swapper', 'subparts', 'effects')}
# ---- Survival balance B (approved 19 Dec 2026, planning/balance/): capacity, charge power and target mass come from subspace.json.
# Block mass is the native rule: MassCurveModifier x sqrt(cells) x log10(cells) + 5 kg (CubeBlockDefinition.ComputeMassAndHP), so
# each size gets its own density definition; the game then scales the recipe template by round(mass / template mass)
# (ComputeRecipeAmounts), so the build cost follows the mass. Vanilla components only.
BALANCE = json.load(open(os.path.join(ROOT, '..', '..', 'subspace.json'), encoding='utf-8'))
CELLS = {'Standard': (MANIFEST['Standard']['sizeMetres'] / 0.25) ** 3, 'Capital': (MANIFEST['Capital']['sizeMetres'] / 0.25) ** 3}   # full-cube colliders
COMPONENTS = {  # vanilla item definitions (Content/Components): GUID, MassPerUnit kg
    'HeavyDutyPlate': ('471510bf-8796-4252-b2c4-536782f91fd6', 120), 'Laser': ('6349a444-c59e-4478-9f0c-bac84690feb8', 200),
    'Superconductor': ('396fb13b-d437-41dc-92ad-2578656e1f6b', 100), 'PermanentMagnet': ('bbf8a94d-da71-407f-9910-335a3591cad5', 10),
    'Motherboard': ('828c2c1e-25e0-44c7-870a-a20810725726', 40), 'Wire': ('e1f56096-b043-4f8e-aca0-40423c54b603', 20),
    'UltraResistantPlate': ('62bca1f8-0804-4b60-bc36-86b7ee574162', 185), 'GravityCore': ('9acbe3d1-5f4f-498c-a9d2-b6dad770eae1', 700),
    'ReactorCore': ('34ccd0d7-e9be-4154-ac93-5c6a0fa63733', 360), 'Mainframe': ('bfe7e4fb-0d2e-4ab7-9eab-da62414828ca', 205)}
# templates (critical, optional), vanilla style: critical items make the block functional, optional plates finish it. Only
# stackable construction components: the Power Module is a battery cell (non-stackable, carries its own charge) and no vanilla
# block uses it in a recipe; the Standard takes two Lasers instead (as the vanilla Gyroscope750).
RECIPES = {'Standard': ({'HeavyDutyPlate': 8, 'Laser': 2, 'Superconductor': 4, 'PermanentMagnet': 10, 'Motherboard': 1, 'Wire': 4}, {'HeavyDutyPlate': 6}),
           'Capital': ({'UltraResistantPlate': 8, 'GravityCore': 1, 'ReactorCore': 2, 'Superconductor': 6, 'Mainframe': 2, 'Wire': 6}, {'UltraResistantPlate': 6})}

def balance_block(size):
    """Density and recipe definitions for one size; returns (density id, recipe id, mass kg, recipe kg, scaled items)."""
    mass = BALANCE[f'{size.lower()}MassTonnes'] * 1000
    cells = CELLS[size]
    mcm = round((mass - 5) / (cells ** .5 * math.log10(cells)), 3)
    real = mcm * cells ** .5 * math.log10(cells) + 5
    put(f'SubspaceFieldGenerator{size}_Density.def', 'Game2:Keen.Game2.Simulation.WorldObjects.CubeBlocks.CubeBlockDensityDefinitionObjectBuilder',
        {"Guid": g(f'SubspaceFieldGenerator.{size}.density'), "MassCurveModifier": mcm})
    crit, opt = RECIPES[size]
    amounts = lambda d, kind: [{"Key": g(f'SubspaceFieldGenerator.{size}.recipe.{kind}.{i}'), "Value": {"Item": COMPONENTS[c][0], "Amount": n}}
                               for i, (c, n) in enumerate(d.items())]
    put(f'SubspaceFieldGenerator{size}_Recipe.def', 'Game2:Keen.Game2.Simulation.WorldObjects.CubeBlocks.CubeBlockRecipeDefinitionObjectBuilder',
        {"Guid": g(f'SubspaceFieldGenerator.{size}.recipe'), "CriticalItems": amounts(crit, 'crit'), "OptionalItems": amounts(opt, 'opt'), "BuildTimePerItem": 2500000})
    template = sum(n * COMPONENTS[c][1] for d in (crit, opt) for c, n in d.items())
    scale = max(1, round(real / template))
    items = {c: sum(n * scale for d in (crit, opt) for cc, n in d.items() if cc == c) for c in dict.fromkeys(list(crit) + list(opt))}
    print(f'{size}: {cells:.0f} cells, MassCurveModifier {mcm}, block {real:.1f} kg, template {template} kg x{scale} = {template * scale} kg: {items}')
    return g(f'SubspaceFieldGenerator.{size}.density'), g(f'SubspaceFieldGenerator.{size}.recipe')

STD_DENSITY, STD_RECIPE = balance_block('Standard')
CAP_DENSITY, CAP_RECIPE = balance_block('Capital')
kj = lambda sc: int(round(sc * 1000))
CORE_STANDARD = (.31, (.02, .10, .30), (.20, .70, 1.0), (.75, .95, 1.0), 1.0)     # cyan
CORE_CAPITAL = (.55, (.12, .03, .32), (.55, .42, 1.0), (.90, .85, 1.0), 1.0)      # violet
block('SubspaceFieldGenerator', N, MANIFEST['Standard'], 'Subspace Field Generator', STD_RECIPE, kj(BALANCE['standardCapacitySC']),
      kj(BALANCE['standardRechargeSCps']), (200, 300), CORE_STANDARD, STD_DENSITY)
block('SubspaceFieldGeneratorCapital', NC, MANIFEST['Capital'], 'Capital Subspace Field Generator', CAP_RECIPE, kj(BALANCE['capitalCapacitySC']),
      kj(BALANCE['capitalRechargeSCps']), (150, 220, 300), CORE_CAPITAL, CAP_DENSITY)

# ---- G-screen (release polish, approved 20 Dec 2026): Movement > Subspace Drive (subcategory) > Subspace Generator, one block kind
# with both sizes, so the native size selector offers 2.5 m and 5 m (like Gyroscope 250/750). Block names get the native size suffix
# ("{Loc:<key>} {BLOCK_SIZE:<guid>}" -> "Subspace Generator 2.5 m"). A kind carries the only description the G-screen shows (block
# UIData has Name and Icon only), so one description lists both sizes. Subcategories with Order 0 sort by key after the vanilla ones:
# "SubspaceDriveSubcategoryName" lands after Space Propulsion. Unlocks are per block (IsBlockUnlocked), not per kind.
MOVEMENT = 'd32591d2-b476-48cb-95a2-2d2ce088f1bc'          # vanilla MovementCategoryName ("Movement")
# Player-facing texts: the block name keys stay as they were, so every saved default name and blueprint shows the new name; a custom
# name the player typed is plain text and stays as it is. Numbers come from subspace.json; the sizes are the models' (2.5 m, 5 m).
# Short lines: the G-screen and terminal description column fits about 28 characters.
def spec(label, size):
    cap, rate = BALANCE[f'{size}CapacitySC'], BALANCE[f'{size}RechargeSCps']        # 1 SC = 1 MJ, so SC/s = MW
    return f"{label}: {cap:,} SC \u00b7 {rate:g} MW"
def minutes(size):
    return f"{BALANCE[f'{size}CapacitySC'] / BALANCE[f'{size}RechargeSCps'] / 60:g}"
TEXTS = {
    "Subspace Field Generator": "Subspace Generator",
    "Capital Subspace Field Generator": "Subspace Generator",
    "SubspaceGeneratorDesc": "Stores Subspace Charge for warp travel. Generators pool their charge."
                             "\n\n" + spec('2.5 m', 'standard') + "\n" + spec('5 m', 'capital') +
                             f"\nFull recharge at max power: {minutes('standard')} / {minutes('capital')} min",
    "SubspaceDriveSubcategoryName": "Subspace Drive",
    "SubspaceDriveSubcategoryTooltip": "Warp travel through subspace: generators that store Subspace Charge.",
}
put('BlockKind.def', 'Game2:Keen.Game2.Simulation.StreamedUI.Categories.BlockKindDefinitionObjectBuilder',
    {"Guid": N['kind'], "Name": "Subspace Field Generator", "Description": "SubspaceGeneratorDesc",
     "OrderingPriority": 0, "BlockGroups": [{"Key": g('SubspaceFieldGenerator.kindgroup'), "Value": N['group']}]})
put('BlockGroup.def', 'Game2:Keen.Game2.Simulation.StreamedUI.Categories.BlockGroupDefinitionObjectBuilder',
    {"Guid": N['group'], "Name": "Subspace Field Generator", "Order": 0,
     "Subcategories": [{"Key": g('SubspaceFieldGenerator.groupsub'), "Value": N['subcategory']}], "BlockKinds": []})
put('Subcategory.def', 'Game2:Keen.Game2.Simulation.StreamedUI.Categories.SubcategoryDefinitionObjectBuilder',
    {"Guid": N['subcategory'], "Name": "SubspaceDriveSubcategoryName", "Tooltip": "SubspaceDriveSubcategoryTooltip", "Order": 0,
     "Categories": [{"Key": g('SubspaceFieldGenerator.subcat'), "Value": MOVEMENT}]})
# Texts, registered for every culture the game ships (like LaserPower.en-US.def), so no language shows a raw key.
LOC = 'SubspaceDrive.loc-texts'
with open(os.path.join(ASSETS, LOC), 'w', encoding='utf-8', newline='\n') as f:
    json.dump(TEXTS, f, indent=2, ensure_ascii=False)
    f.write('\n')
meta(os.path.join(ASSETS, LOC), g('SubspaceDrive.texts'))
CULTURES = json.load(open(os.path.join(ROOT, '..', 'cultures.json'), encoding='utf-8'))   # Content/MainMenuData/Texts/<culture>.def CultureId
for culture, culture_id in sorted(CULTURES.items()):
    put(f'SubspaceDrive.{culture}.def', 'VRage:Keen.VRage.Library.Localization.CultureInfoAssetDefinitionObjectBuilder',
        {"Guid": g(f'SubspaceDrive.culture.{culture}'), "CultureId": culture_id,
         "Resources": [{"Key": g(f'SubspaceDrive.culture.{culture}.texts'), "Value": {"ContentId": "SubspaceDrive", "Asset": "{G}" + g('SubspaceDrive.texts')}}]},
        {"System.Runtime": "1.0.0.0", "VRage": "4.0.0.505"})
    meta(os.path.join(ASSETS, f'SubspaceDrive.{culture}.def'), g(f'SubspaceDrive.culture.{culture}'), 'Core')   # like LaserPower.en-US.def

with open(os.path.join(ROOT, 'SubspaceDrive.vrgproj'), 'w', encoding='utf-8', newline='\n') as f:
    json.dump({"$Bundles": {"System.Runtime": "1.0.0.0", "VRage": "0.12.9.606"}, "$Type": "VRage:Keen.VRage.Core.Project.VRageProjectData",
               "$Value": {"Name": "Subspace Drive", "Version": None, "Type": "Mod",
                          "ProjectID": {"Guid": g('SubspaceDrive.project'), "ModId": None, "ServiceId": ""}, "ModSetup": None,
                          "ProjectDependencies": [{"Guid": VANILLA_PROJECT, "ModId": None, "ServiceId": ""}],
                          "ProjectDirectories": [], "UsedBuildStream": "", "DefinitionSetNames": ["Core", "World"],
                          "GameExecutable": "SpaceEngineers2.exe", "GameExecutableSearchPaths": [], "ReferencedAssemblies": [],
                          "ReferencedAssembliesSearchPaths": [], "EditorExtensionAssemblies": [], "EditorExtensionAssembliesSearchPaths": [],
                          "SkipContentMounting": False, "EnableIgnoreProcessingErrorFlags": False}}, f, indent=2)
    f.write('\n')
with open(os.path.join(ROOT, 'Assets.meta'), 'w', encoding='utf-8', newline='\n') as f:
    json.dump({"$Bundles": {"System.Runtime": "1.0.0.0", "VRage": "2.0.1.5907"}, "$Type": "VRage:Keen.VRage.ContentPipeline.Metafiles.MetaData",
               "$Value": {"AssetID": g('SubspaceDrive.assets'), "InternalItems": [
                   {"$Type": "VRage:Keen.VRage.ContentPipeline.Definitions.DefinitionSetItem", "DefinitionSetName": "World"},
                   {"$Type": "VRage:Keen.VRage.ContentPipeline.Publishing.AssetsStrippingMetaDataItem", "Strip": False}]}}, f, indent=2)
    f.write('\n')
meta(ASSETS, g('SubspaceDrive.folder.Generator'))
for sub in ('Materials', 'Subparts', 'Particles', 'Textures', *TEXDIRS): meta(os.path.join(ASSETS, sub), g('SubspaceDrive.folder.Generator.' + sub))
print('block definition (PowerableBlockDefinition):', N['powerable'], 'Capital:', NC['powerable'])
print('container definition:', N['container'], 'Capital:', NC['container'])
