"""Generate mod/SubspaceDrive definitions: the 1.5 m (Compact), 2.5 m (Standard) and 5 m (Capital) Subspace Field Generator blocks.

Copies of the vanilla large-grid Gyroscope250 prefab chain with the gyroscope component replaced by a plain, cell-less Electricity
ResourceContainerComponent in Charge mode, the Phase 7A models (mod/make-generator-models.cjs, read through mod/generator-models.json),
nested ring subparts with infinite-rotation animation and native construction stages.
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
# native destruction explosion (the slots and keys of the vanilla reactors): the generator explodes only when its block is destroyed, never when it is ground down
EXPLOSION_KEY = '0c3f0524-f8c4-42ee-b468-e721f179d7ab'
EXPLOSION_EFFECT_KEY = 'b8d72b8c-a76a-4beb-8208-0ace5192750f'
SERVER_KEYS.append(EXPLOSION_KEY)
CLIENT_KEYS.append(EXPLOSION_EFFECT_KEY)
CLIENT_PREFAB_KEYS = CLIENT_KEYS[:5] + [CLIENT_KEYS[7]] + CLIENT_KEYS[5:7] + CLIENT_KEYS[8:]     # the gyroscope's prefab lists the powerable part earlier
BUNDLES = {"System.Runtime": "1.0.0.0", "VRage": "2.0.1.2878"}
BUNDLES_GAME = {"Game2": "2.0.1.2878", "System.Runtime": "1.0.0.0", "VRage": "2.0.1.2878"}
BUNDLES_EXPLOSION = {"Game2": "4.0.0.943", "System.Runtime": "1.0.0.0", "VRage": "4.0.0.943"}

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
# The 2.5 m generator's strips fade with its singularity: Game/GeneratorSingularity.cs steps through these (0 = the model's own EmissiveOff).
GLOW_STEPS = 24
MATERIALS.update({f'SubspaceGlow{i:02d}': ((60, 200, 255), round(22.4 * (i / GLOW_STEPS) ** 2, 3)) for i in range(1, GLOW_STEPS + 1)})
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
TEXDIRS = ('Textures/Standard', 'Textures/Advanced', 'Textures/Compact', 'Textures/Shared')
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
# Measured px/m of the baked atlases (se2_asset.py uv): the engine picks mips as if every texture had 1024 and would hold these too blurred from a few metres on.
# The 1.5 m atlas (1050) and the 1 m tiles (1024) already are what it assumes. Measure again after a rebake.
DENSITY = {'GenStdMetal': 667, 'GenAdvMetal': 479, 'GenAdvMetalB': 510, 'GenAdvMetalC': 523}
for texdir, metal, core, (cr, cg, cb) in (('Textures/Standard', 'GenStdMetal', 'SubspaceStdCore', (105, 210, 255)),
                                         ('Textures/Advanced', 'GenAdvMetal', '-', (0, 0, 0)),
                                         ('Textures/Compact', 'GenCmpMetal', '-', (0, 0, 0))):
    folder = os.path.join(ASSETS, texdir)
    for png in sorted(f for f in os.listdir(folder) if f.endswith('.png')):
        asset_meta(os.path.join(folder, png), g('SubspaceTexture.' + png))
    for mname in sorted(f[:-len('_albedo.png')] for f in os.listdir(folder) if re.fullmatch(metal + r'[A-Z]?_albedo\.png', f)):
        m = lambda k: t(f'{mname}_{k}.png')
        put(f'Materials/{mname}.def', 'VRage:Keen.VRage.Core.Render.Materials.Templates.PBRMaterialDefinitionObjectBuilder',
            {"Guid": g('SubspaceMaterial.' + mname), "DefaultState": "28b46a4e-18ee-459f-a3b1-f268e7a20801", "PinTextures": False,
             **({"CustomTexelDensity": DENSITY[mname]} if mname in DENSITY else {}),
             **textures(texdir, mname, [m('albedo')] * 3 + [m('metal'), c(1)], [m('normal')] * 3 + [m('roughness')], [m('ao'), c(0), m('colormask'), c(1)]),
             "EmissivityMultiplier": 0}, {"System.Runtime": "1.0.0.0", "VRage": "2.0.1.2878"})
    if not os.path.exists(os.path.join(folder, core + '_albedo.png')):
        continue                                    # Phase 7A-2: no static core sphere; the plugin draws the core
    core_tex = textures(texdir, core, [t(core + '_albedo.png')] * 3 + [c(0), c(1)], [c(.5), c(.5), c(1), c(.35)],
                        [c(1), t(core + '_emissive.png'), c(0), c(1)])
    for name, mult in ((core + 'Dormant', 1.2), (core, 6)):
        MAT[name] = g('SubspaceMaterial.' + name)
        put(f'Materials/{name}.def', 'VRage:Keen.VRage.Core.Render.Materials.Templates.PBREmissiveMaterialDefinitionObjectBuilder',
            {"Guid": MAT[name], "DefaultState": "3f35202a-dc1a-4747-915a-0ac7af2e2286", "PinTextures": False, **core_tex,
             "EmissivityMultiplier": mult, "EmissiveColor": {"PackedValue": (255 << 24) | (cb << 16) | (cg << 8) | cr}, "EmissiveColorStrength": 1,
             "ColorizationWhenOff": 0}, {"System.Runtime": "1.0.0.0", "VRage": "2.0.1.2878"})
# The family's tiling copper (tools/make-generator-tiles.py): one small texture set for the windings of all three sizes.
folder = os.path.join(ASSETS, 'Textures/Shared')
for png in sorted(f for f in os.listdir(folder) if f.endswith('.png')): asset_meta(os.path.join(folder, png), g('SubspaceTexture.' + png))
for mname in ('GenCopperWound', 'GenCopperBar'):
    m = lambda k: t(f'{mname}_{k}.png')
    put(f'Materials/{mname}.def', 'VRage:Keen.VRage.Core.Render.Materials.Templates.PBRMaterialDefinitionObjectBuilder',
        {"Guid": g('SubspaceMaterial.' + mname), "DefaultState": "28b46a4e-18ee-459f-a3b1-f268e7a20801", "PinTextures": False,
         **textures('Textures/Shared', mname, [m('albedo')] * 3 + [c(1), c(1)], [m('normal')] * 3 + [m('roughness')], [m('ao'), c(0), c(0), c(1)]),
         "EmissivityMultiplier": 0}, {"System.Runtime": "1.0.0.0", "VRage": "2.0.1.2878"})
# Its tiling plate materials: the plain middles of large plates (kit_bake.py tile_plain). Paint takes the block colour like the baked paint does.
for mname, metal, mask in (('GenPaint', 0, 1), ('GenGunmetal', 1, 0), ('GenSteel', 1, 0)):
    m = lambda k: t(f'{mname}_{k}.png')
    put(f'Materials/{mname}.def', 'VRage:Keen.VRage.Core.Render.Materials.Templates.PBRMaterialDefinitionObjectBuilder',
        {"Guid": g('SubspaceMaterial.' + mname), "DefaultState": "28b46a4e-18ee-459f-a3b1-f268e7a20801", "PinTextures": False,
         **textures('Textures/Shared', mname, [m('albedo')] * 3 + [c(metal), c(1)], [c(.5), c(.5), c(1), m('roughness')], [c(1), c(0), c(mask), c(1)]),
         "EmissivityMultiplier": 0}, {"System.Runtime": "1.0.0.0", "VRage": "2.0.1.2878"})
# The 1.5 m generator's chamber: the native transparent PBR material (weighted order-independent blending, back faces culled, no shadow pass), values as approved
# (variant C2): opacity .045 at normal incidence, a faint cyan coating, clear reflections. Colour mask 0: painting the block never tints the glass.
from PIL import Image
srgb = lambda v: round(255 * (v * 12.92 if v <= .0031308 else 1.055 * v ** (1 / 2.4) - .055))
GLASS_PNG = 'SubspaceGlass_albedo.png'
Image.new('RGB', (64, 64), tuple(srgb(v) for v in (.06, .36, .46))).save(os.path.join(ASSETS, 'Textures/Compact', GLASS_PNG))
asset_meta(os.path.join(ASSETS, 'Textures/Compact', GLASS_PNG), g('SubspaceTexture.' + GLASS_PNG))
put('Materials/SubspaceGlass.def', 'VRage:Keen.VRage.Core.Render.Materials.Templates.PBRTransparentMaterialDefinitionObjectBuilder',
    {"Guid": g('SubspaceMaterial.SubspaceGlass'), "DefaultState": "84886702-d56d-4404-a343-7fc98c238db8", "PinTextures": False,
     **textures('Textures/Compact', 'SubspaceGlass', [t(GLASS_PNG)] * 3 + [c(.20), c(1)], [c(.5), c(.5), c(1), c(.07)], [c(1), c(0), c(0), c(.045)]),
     "EmissivityMultiplier": 0, "SpecularBaseColor": {"PackedValue": (255 << 24) | (srgb(1) << 16) | (srgb(.92) << 8) | srgb(.60)}, "FresnelTightness": .5},
    {"System.Runtime": "1.0.0.0", "VRage": "2.0.1.2878"})
put('SubspaceRotatingSubpart_DummyType.def', 'VRage:Keen.VRage.Core.Model.DummyTypeDefinitionObjectBuilder', {"Guid": ROTATING_DUMMY}, BUNDLES)

ROTOR2_DUMMY = g('SubspaceFieldGenerator.RotatingSubpart2Dummy')      # the 1.5 m generator's lower rotor: independent of the upper one, so not its child
put('SubspaceRotatingSubpart2_DummyType.def', 'VRage:Keen.VRage.Core.Model.DummyTypeDefinitionObjectBuilder', {"Guid": ROTOR2_DUMMY}, BUNDLES)
CORE_DUMMY = g('SubspaceFieldGenerator.CoreDummy')
put('SubspaceCore_DummyType.def', 'VRage:Keen.VRage.Core.Model.DummyTypeDefinitionObjectBuilder', {"Guid": CORE_DUMMY}, BUNDLES)
GYRO_EFFECTS = '6e4d880c-5e8d-4829-a77e-9c631528f7b3'   # vanilla Gyroscope250 BlockEffects (damage effects, the GyroscopeMID hum)

# Destruction (22 Dec 2026; approved for in-game validation). Every value is bracketed by a vanilla explosion: 1.5 m = Oxygen Tank 150's block
# damage in a smaller radius, 2.5 m just under Reactor 250, 5 m between Reactor 250 and Reactor 750. Not derived from the capacity in SC: the charge only moves
# the result between the Empty and Full scalars, by the fill level. GeneratorBlastModel.cs applies the operating state (off, or on with an empty store).
# damage: block, flora, player, floating object, NPC
BLAST = {'Compact': dict(radius=3, wave=2.5, damage=(500, 400, 60, 30, 60), voxel=5, sound='ExplosionOxyTank150', fx=None),
         'Standard': dict(radius=6, wave=2, damage=(2500, 3000, 150, 80, 150), voxel=6, sound='ExplosionReactor250', fx=('Medium', 2.0, 1.0)),
         'Capital': dict(radius=10, wave=2, damage=(6000, 9000, 250, 150, 250), voxel=6, sound='ExplosionReactor750', fx=('Large', 3.0, 1.5))}
BLAST_SCALARS = {"EmptyRadiusScalar": .7, "FullRadiusScalar": 1, "EmptyDamageScalar": .35, "FullDamageScalar": 1}
DAMAGE_TYPES = ['235c92de-c788-46f2-aab0-972b2e305115', '9fc2643b-1e26-4aa6-957d-e72b7292d505', 'a28e367b-9919-4601-99f6-d333fcbdb0ba',
                '1a83ac16-b2e3-4fa5-869f-fa1cd63b290e', '798fe06a-94c8-4b50-9732-c7e957941646']
# damage particles by health, as inherited from the gyroscope (electric sparks below 95 %, smoke 65-90 %, fire below 65 %); the 1.5 m block keeps them as they are
SPARKS = {'Medium': '2113ece5-6d63-4753-b12a-83664c3b22e9', 'Large': '427ec84c-0405-4011-8cc7-232c00ab5b3b'}
SMOKE = {'Medium': '153c14c0-07c3-4bc2-b73e-0d848202dde7', 'Large': 'c1842a82-8c15-41fa-a468-e77257470d7e'}
FIRE = {'Medium': 'e9aad6d7-5923-4a7f-bd13-77c7918bd43c', 'Large': '3ccf2891-968b-47c2-998d-fb60ea82b514'}

def blast(size):
    """The explosion, its trigger parameters and its sound and flash for one size. Returns (server, client) definition ids."""
    b, n = BLAST[size], f'SubspaceFieldGenerator{size}'
    ids = {k: g(f'SubspaceFieldGenerator.{size}.blast.{k}') for k in ('explosion', 'trigger', 'effect', 'sound')}
    game = 'Game2:Keen.Game2.Simulation.GameSystems.Explosions.'
    put(f'{n}_Explosion.def', game + 'ExplosionDefinitionObjectBuilder',
        {"Guid": ids['explosion'], "ExplosionRadius": b['radius'], "BlastWaveCoefficient": b['wave'], "DamageTypeToDamage": dict(zip(DAMAGE_TYPES, b['damage'])),
         "MaximumVoxelHardnessAffected": b['voxel'], "CollisionMaterial": '2cd1ac9d-c356-44ab-bd8c-156fc04df396', "ExplosionDecal": '9929a8be-ff5f-4342-90b9-aaafa912ae3e'}, BUNDLES_EXPLOSION)
    put(f'{n}_DestructionExplosion.def', game + 'ResourceContainerBlockDestructionExplosionDefinitionObjectBuilder',
        {"Guid": ids['trigger'], "Explosion": ids['explosion'], **BLAST_SCALARS, "ExplosionTriggerThreshold": None}, BUNDLES_EXPLOSION)
    put(f'{n}_ExplosionSound.def', 'VRage:Keen.VRage.Game.Client.Effects.Definitions.AudioVisualEffectDefinitionObjectBuilder',
        {"Guid": ids['sound'], "AudioEffect": 'event:/SFX/Explosions/' + b['sound'], "ParticleEffectDefinition": 'b41e3b65-0919-4ff9-95b0-72c0ddad7409'},
        {k: BUNDLES_EXPLOSION[k] for k in ('System.Runtime', 'VRage')})
    put(f'{n}_ExplosionEffect.def', 'Game2:Keen.Game2.Client.WorldObjects.CubeBlocks.Effects.BlockExplosionEffectDefinitionObjectBuilder',
        {"Guid": ids['effect'], "ExplosionEffects": ids['sound']}, BUNDLES_EXPLOSION)
    return ids['trigger'], ids['effect']

def damage_effects(size):
    """BlockEffects members for one size: nothing for the 1.5 m block, larger particles inside the larger bodies."""
    if not BLAST[size]['fx']: return {}
    kind, scale, death = BLAST[size]['fx']
    band = lambda i, effect, k: {"Kind": "Update", "Index": i, "Value": {"ParticleEffects": keys_delta([k], [{"Kind": "Update", "Index": 0, "Value": {"ParticleEffect": effect, "Scale": scale}}])}}
    keys = ['f25d4ebf-a23d-48ba-8a6d-b158e89f3dbe', '3ce2745e-0989-4256-86e6-76d5fa6100b7', '3d39ba93-7995-45ae-b15b-aabc8b7dd504']
    return {"OnDamagedBlockParticleEffect": keys_delta(keys, [band(0, SPARKS[kind], '80f946e0-8968-4032-b911-f0e8bb2820bd'), band(1, SMOKE[kind], '92d61473-88b0-416b-a1f0-272b0e1c4c8f'),
                                                              band(2, FIRE[kind], 'bcc9898d-7fa6-4625-ab82-9be661c7a94a')]),
            "OnBlockDeathParticleEffect": {"Scale": death}}

def tr(pos=(0, 0, 0), q=(0, 0, 0, 1), euler=(0, 0, 0)):
    return {"Transform": {"Position": dict(zip('XYZ', pos)), "Orientation": dict(zip('XYZW', q))}, "EulerHint": dict(zip('XYZ', euler))}

SLOTS = [('ModelComponent', 'VRage:Keen.VRage.Game.Components.Models.ModelComponent'),
         ('ChildTransformComponent', 'VRage:Keen.VRage.Core.Game.Components.ChildTransformComponent'),
         ('IRenderParent', 'Game2:Keen.Game2.Client.GameSystems.Render.ParentRenderAdapterComponent'),
         ('HierarchyComponent', 'VRage:Keen.VRage.Core.Game.Components.HierarchyComponent'),
         ('ModelRenderBaseComponent', 'Game2:Keen.Game2.Client.GameSystems.Render.ModelRenderComponent'),
         ('RigidAnimationComponent', 'VRage:Keen.VRage.Core.Game.GameSystems.RigidAnimations.InfiniteRotationAnimationComponent')]

def subparts(prefix, man, speeds, ramp=(120, 80)):
    """Nested ring subparts as vanilla Gyroscope250 (S1 > S2 > S3): per ring a ModelComponent definition, an infinite-rotation
    definition about the ring's own axis (in its parent's frame, rings are authored at rest pose about the block centre) and an
    entity composite; one prefab nests them. Returns {dummy type: prefab id}. Without speeds the rings are independent rotors, one prefab
    each, without the animation: Game/GeneratorSingularity.cs turns them with the filaments of the singularity."""
    slots = SLOTS if speeds else SLOTS[:-1]
    levels = []
    for k, (model, axis) in enumerate(zip(man['models']['rings'], man['ringAxes'])):
        n = f'{prefix}.Ring{k+1}'
        keys = [g(f'{n}.slot.{s}') for s, _ in slots]
        put(f'Subparts/{prefix}_Ring{k+1}_Model.def', 'VRage:Keen.VRage.Game.Components.Models.ModelComponentDefinitionObjectBuilder',
            {"Guid": g(n + '.model'), "Model": '{G}' + model, "Dummies": []}, BUNDLES)
        if speeds: put(f'Subparts/{prefix}_Ring{k+1}_Rotation.def', 'VRage:Keen.VRage.Core.Game.GameSystems.RigidAnimations.InfiniteRotationAnimationDefinitionObjectBuilder',
            {"Guid": g(n + '.rotation'), "RotationAxis": dict(zip('XYZ', axis)), "AngularSpeed": speeds[k], "AngularSpeedup": ramp[0], "AngularSlowdown": ramp[1]}, BUNDLES)
        defs = [g(n + '.model'), None, None, None, None, g(n + '.rotation')]
        put(f'Subparts/{prefix}_Ring{k+1}.def', 'VRage:Keen.VRage.DCS.Definitions.EntityCompositeDefinitionObjectBuilder',
            {"Guid": g(n + '.composite'), "TagSlots": [{"$Key": s, "$Value": key} for (s, _), key in zip(slots, keys)],
             "Components": [{"Key": key, "Value": {"Definition": d, "Type": ty}} for (_, ty), key, d in zip(slots, keys, defs)]})
        levels.append((g(n + '.composite'), keys))
    def entity(i, oid):
        comp, keys = levels[i]
        children = [{"Key": g(f'{prefix}.Ring{i+2}.child'), "Value": entity(i + 1, oid + 1)}] if speeds and i + 1 < len(levels) else []
        obs = [{"Key": keys[0], "Value": None},
               {"Key": keys[1], "Value": {"$Type": "VRage:Keen.VRage.Core.Game.Components.ChildTransformComponentObjectBuilder", "TransformWithEulerHint": tr()}},
               {"Key": keys[2], "Value": None},
               {"Key": keys[3], "Value": {"$Type": "VRage:Keen.VRage.Core.Game.Components.HierarchyComponentObjectBuilder", "Children": children}},
               *({"Key": k, "Value": None} for k in keys[4:])]
        e = {"Definition": comp, "ObjectBuilders": obs, "DebugName": f'Ring{i+1}'}
        return e if i == 0 or not speeds else {"$ObjectId": oid, **e}
    if not speeds:
        for i in range(len(levels)):
            put(f'Subparts/{prefix}_Rotor{i+1}.def', 'VRage:Keen.VRage.Core.Game.Definitions.PrefabDefinitionObjectBuilder', {"Guid": g(f'{prefix}.Rotor{i+1}'), "_entity": entity(i, -1)}, BUNDLES)
        return {ROTATING_DUMMY: g(prefix + '.Rotor1'), ROTOR2_DUMMY: g(prefix + '.Rotor2')}
    prefab = g(prefix + '.Subparts')
    put(f'Subparts/{prefix}_Subparts.def', 'VRage:Keen.VRage.Core.Game.Definitions.PrefabDefinitionObjectBuilder',
        {"Guid": prefab, "_entity": entity(0, -1)}, BUNDLES)
    return {ROTATING_DUMMY: prefab}

def block(prefix, N, man, ui_name, recipe, capacity_kj, charge_kw, speeds, density=None, ramp=(120, 80), *, size):
    """One generator block: prefab chain copied from vanilla Gyroscope250 with the gyroscope component swapped for the charge-only
    container, Phase 7A model, ring subparts and native construction stages."""
    models = man['models']
    trigger, flash = blast(size)
    # prefab binding -> server and client prefabs
    partial(f'{prefix}.partialdef', V['binding'], 'VRage:Keen.VRage.Multiplayer.Data.PrefabBindingDefinition',
            {"Guid": N['binding'], "ServerComposite": N['server_comp'], "ClientPrefab": N['client']})
    # server: gyroscope slot out, cell-less charge-only container in (prefab starts empty, Charge mode)
    partial(f'{prefix}_Server.partialdef', V['server'], 'VRage:Keen.VRage.Core.Game.Definitions.PrefabDefinition',
            {"Guid": N['server'], "_entity": {"Definition": N['server_comp'],
             "ObjectBuilders": keys_delta(SERVER_KEYS, [{"Kind": "Insert", "Index": 6, "Value": {
                 "$Type": "Game2:Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources.ResourceContainerObjectBuilder",
                 "CurrentChargeLevel": 0, "Mode": "Charge"}}, {"Kind": "Insert", "Index": 7, "Value": {
                 "$Type": "Game2:Keen.Game2.Simulation.GameSystems.Explosions.BlockDestructionExplosionComponentObjectBuilder", "ConditionFlags": "ExplodeOnDestruction"}}], [GYRO_KEY])}})
    partial(f'{prefix}_ServerComposition.partialdef', V['server_comp'], 'VRage:Keen.VRage.DCS.Definitions.EntityCompositeDefinition',
            {"Guid": N['server_comp'],
             "TagSlots": {"$DeltaEncoded": True, "RemovedKeys": [], "ModifiedKeys": [{"$Key": "ResourceContainerComponent", "$Value": CONTAINER_KEY},
                                                                             {"$Key": "BlockDestructionExplosionComponent", "$Value": EXPLOSION_KEY}]},
             "Components": keys_delta(SERVER_KEYS, [update(2, N['model']), update(3, N['breakable']), update(4, N['powerable']),
                 {"Kind": "Insert", "Index": 6, "Value": {"Definition": N['container'], "Type": CONTAINER_TYPE}},
                 {"Kind": "Insert", "Index": 7, "Value": {"Definition": trigger, "Type": "Game2:Keen.Game2.Simulation.GameSystems.Explosions.ResourceContainerBlockDestructionExplosionComponent"}}], [GYRO_KEY])})
    # client: gyroscope composition with our model, swapper and ring subparts. The container is server-only: the game's world-set
    # validation rejects a ResourceContainerComponent on a client composition ("Server-only component ... should not be on client compositions").
    partial(f'{prefix}_Client.partialdef', V['client'], 'VRage:Keen.VRage.Core.Game.Definitions.PrefabDefinition',
            {"Guid": N['client'], "_entity": {"Definition": N['client_comp'],     # one entry per component, or the game's own validation rejects the prefab (the SDK check does not)
             "ObjectBuilders": keys_delta(CLIENT_PREFAB_KEYS, [{"Kind": "Insert", "Index": 11, "Value": None}])}})
    partial(f'{prefix}_ClientComposition.partialdef', V['client_comp'], 'VRage:Keen.VRage.DCS.Definitions.EntityCompositeDefinition',
            {"Guid": N['client_comp'],
             "TagSlots": {"$DeltaEncoded": True, "RemovedKeys": [], "ModifiedKeys": [{"$Key": "BlockExplosionEffectComponent", "$Value": EXPLOSION_EFFECT_KEY}]},
             "Components": keys_delta(CLIENT_KEYS, [update(3, N['model']), update(4, N['breakable']),
                update(5, N['effects']), update(7, N['powerable']), update(8, N['swapper']), update(9, N['subparts']),
                {"Kind": "Insert", "Index": 11, "Value": {"Definition": flash, "Type": "Game2:Keen.Game2.Client.WorldObjects.CubeBlocks.Effects.BlockExplosionEffectComponent"}}])})
    # the gyroscope's block effects (damage particles) without its working effect and hum: the plugin draws the core (Game/GeneratorSingularity.cs)
    # and plays the sound
    partial(f'{prefix}_BlockEffects.partialdef', GYRO_EFFECTS, 'Game2:Keen.Game2.Client.WorldObjects.CubeBlocks.Effects.BlockEffectsComponentDefinition',
            {"Guid": N['effects'], "OnUsedParticleEffects": {"ParticleEffect": None, "Dummy": CORE_DUMMY, "Scale": 1}, **damage_effects(size), "OnUseAudio": None})
    # ring subparts, spawned at the RotatingSubpart dummy while the block is functional; their baked copies in the fractured model hide then
    prefabs = subparts(prefix, man, speeds, ramp)
    put(f'{prefix}_SubParts.def', 'Game2:Keen.Game2.Client.WorldObjects.CubeBlocks.Effects.ConditionalSubPartsDefinitionObjectBuilder',
        {"Guid": N['subparts'], "SubParts": prefabs,
         "MeshPartsToHideWhenActive": [{"Key": g(f'{prefix}.hide.{p}'), "Value": p} for p in man['hideWhenActive']]})
    # no native material swap: the plugin drives the strips together with the core (the native swap is a hard on / off)
    put(f'{prefix}_BlockMaterialSwapper.def', 'Game2:Keen.Game2.Client.WorldObjects.CubeBlocks.Render.BlockMaterialSwapperDefinitionObjectBuilder',
        {"Guid": N['swapper'], "WorkingReplacementModels": [], "WorkingReplacementsMeshParts": []})
    # model: Phase 7A geometry; terminal on the right column (+x), rings pivot above the block centre (manifest pivot, model offset 0.125)
    s = man['sizeMetres']/2.5
    terminals = man.get('terminals') or [man['terminal']]
    dummies = [("TerminalRight" + ('' if i == 0 else str(i + 1)), tr(at, (0, -0.70710677, 0, 0.70710677), (0, -90, 0)), (0.3*s, 0.3*s, 0.1*s), TERMINAL_DUMMY,
                {"Id": "Fracture_02"}, {"HighlightSection": {"Id": "TerminalRight"}}) for i, at in enumerate(terminals)] + [
               ("RotatingSubpart", tr(tuple(man['pivot'])), (1, 1, 1), ROTATING_DUMMY, None, {}),
               *([("RotatingSubpart2", tr(tuple(man['pivot'])), (1, 1, 1), ROTOR2_DUMMY, None, {})] if ROTOR2_DUMMY in prefabs else []),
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
CELLS = {'Standard': (MANIFEST['Standard']['sizeMetres'] / 0.25) ** 3, 'Capital': (MANIFEST['Advanced']['sizeMetres'] / 0.25) ** 3,
         'Compact': MANIFEST['Compact']['cells']}   # full-cube colliders
COMPONENTS = {  # vanilla item definitions (Content/Components): GUID, MassPerUnit kg
    'HeavyDutyPlate': ('471510bf-8796-4252-b2c4-536782f91fd6', 120), 'Laser': ('6349a444-c59e-4478-9f0c-bac84690feb8', 200),
    'Superconductor': ('396fb13b-d437-41dc-92ad-2578656e1f6b', 100), 'PermanentMagnet': ('bbf8a94d-da71-407f-9910-335a3591cad5', 10),
    'Motherboard': ('828c2c1e-25e0-44c7-870a-a20810725726', 40), 'Wire': ('e1f56096-b043-4f8e-aca0-40423c54b603', 20),
    'UltraResistantPlate': ('62bca1f8-0804-4b60-bc36-86b7ee574162', 185), 'GravityCore': ('9acbe3d1-5f4f-498c-a9d2-b6dad770eae1', 700),
    'StainlessSteel': ('aeeaef61-786a-43ed-9fbb-f44d5def6627', 35), 'RadiationShielding': ('f40fb282-ca03-49ae-a0e6-cb8e4b3b26b5', 150),
    'Motor': ('13fe6b89-4d27-4291-88c0-d0ba06065fa0', 25), 'Glass': ('f882a509-434f-4d05-ad2d-41491f6591b5', 20),
    'ReactorCore': ('34ccd0d7-e9be-4154-ac93-5c6a0fa63733', 360), 'Mainframe': ('bfe7e4fb-0d2e-4ab7-9eab-da62414828ca', 205)}
# templates (critical, optional), vanilla style: critical items make the block functional, optional plates finish it. Only
# stackable construction components: the Power Module is a battery cell (non-stackable, carries its own charge) and no vanilla
# block uses it in a recipe; the Standard takes two Lasers instead (as the vanilla Gyroscope750).
RECIPES = {'Standard': ({'HeavyDutyPlate': 8, 'Laser': 2, 'Superconductor': 4, 'PermanentMagnet': 10, 'Motherboard': 1, 'Motor': 2, 'Glass': 2, 'Wire': 18}, {'HeavyDutyPlate': 3}),
           'Capital': ({'UltraResistantPlate': 8, 'GravityCore': 1, 'ReactorCore': 2, 'Superconductor': 6, 'Mainframe': 2, 'Motor': 2, 'Glass': 2, 'Wire': 20}, {'UltraResistantPlate': 4}),
           # approved 22 Dec 2026: plate exchanged for Wire (the exposed copper windings), Motors and Glass; planning/balance/recipe_materials.py
           'Compact': ({'StainlessSteel': 4, 'RadiationShielding': 1, 'Superconductor': 5, 'PermanentMagnet': 15, 'Motor': 2, 'Glass': 1, 'Wire': 15}, {'StainlessSteel': 4})}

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
CMP_DENSITY, CMP_RECIPE = balance_block('Compact')
kj = lambda sc: int(round(sc * 1000))
block('SubspaceFieldGenerator', N, MANIFEST['Standard'], 'Subspace Field Generator', STD_RECIPE, kj(BALANCE['standardCapacitySC']),
      kj(BALANCE['standardRechargeSCps']), (200, 300), STD_DENSITY, size='Standard')
# 5 m: "Advanced Containment" (gen5m/gen_c.py); its model and texture files are named Advanced. Rings about 8 and 15 turns a minute, seconds to spin up.
block('SubspaceFieldGeneratorCapital', NC, MANIFEST['Advanced'], 'Capital Subspace Field Generator', CAP_RECIPE, kj(BALANCE['capitalCapacitySC']),
      kj(BALANCE['capitalRechargeSCps']), (48, 90), CAP_DENSITY, (14, 10), size='Capital')
# The 1.5 m generator (Integrated Axial Cartridge): the third size of the same block kind, own container
CMP = 'SubspaceFieldGeneratorCompact'
NK = {k: g(CMP + '.' + k) for k in ('binding', 'server', 'server_comp', 'client', 'client_comp', 'model', 'breakable', 'powerable', 'container', 'swapper', 'subparts', 'effects')}
block(CMP, NK, MANIFEST['Compact'], 'Compact Subspace Field Generator', CMP_RECIPE, kj(BALANCE['compactCapacitySC']), kj(BALANCE['compactRechargeSCps']), None, CMP_DENSITY, size='Compact')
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
    return f"{BALANCE[f'{size}CapacitySC'] / BALANCE[f'{size}RechargeSCps'] / 60:.3g}"
TEXTS = {
    "Subspace Field Generator": "Subspace Generator",
    "Capital Subspace Field Generator": "Subspace Generator",
    "Compact Subspace Field Generator": "Subspace Generator",
    "SubspaceGeneratorDesc": "Stores Subspace Charge for warp travel. Generators pool their charge."
                             "\n\n" + spec('1.5 m', 'compact') + "\n" + spec('2.5 m', 'standard') + "\n" + spec('5 m', 'capital') +
                             f"\nFull recharge at max power: {minutes('compact')} / {minutes('standard')} / {minutes('capital')} min",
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
for sub in ('Materials', 'Subparts', 'Textures', *TEXDIRS): meta(os.path.join(ASSETS, sub), g('SubspaceDrive.folder.Generator.' + sub))
def look(size, block_id, core, light, reach):
    m = MANIFEST['Advanced' if size == 'Capital' else size]; parts = ['SubspaceStatus', *[p for p in m['fracturedParts'] if p.endswith('-SubspaceStatus')]]
    return (f"""        new(new("{block_id}"), [{', '.join(f'new("{m["models"][k]}")' for k in ('base', 'fractured', 'damaged'))}],
            [{', '.join(f'"{p}"' for p in parts)}], [{', '.join(f'{v}f' for v in m['pivot'])}], BubbleAssets.{core}, {light}f, {reach}f,
            [{', '.join(f'new("{r}")' for r in m['models']['rings']) if m.get('siblings') else ''}]),   // {size}""")
# light: point light intensity at Light = 1. 5 m: the coils are 2.4 x as far away (x 5.9 for the same light on them) and get a quarter more, as approved
# 1.5 m: approved with 15 W where the 2.5 m core has 40 W; seen from up to 92 m
LOOKS = [look('Standard', N['powerable'], 'Singularity', 5, 1), look('Compact', NK['powerable'], 'Singularity15', 1.9, .72),
         look('Capital', NC['powerable'], 'Singularity5', 37, 1.75)]
with open(os.path.join(ROOT, '..', '..', 'Game', 'GeneratorAssets.cs'), 'w', encoding='utf-8', newline='\n') as f:
    f.write(f"""// Generated by tools/make-generator-mod.py. Do not edit.
namespace SE2SubspaceDrive.Game;

/// <summary>A generator with a singularity: its block and model ids, glowing parts, ring pivot, core model, light, view range (1: 128 m) and
/// the models of the rotors the plugin turns (none: the rings have the native animation).</summary>
internal sealed record GeneratorLook(Guid Block, Guid[] Models, string[] Parts, float[] Pivot, Guid Core, float Light, float Reach, Guid[] Rotors);

internal static class GeneratorAssets
{{
    public static readonly GeneratorLook[] Looks =
    [
{chr(10).join(LOOKS)}
    ];
    /// <summary>Glow materials of the status strips, dim to bright.</summary>
    public static readonly Guid[] Glow =
    [
{chr(10).join(f'        new("{MAT[f"SubspaceGlow{i:02d}"]}"),' for i in range(1, GLOW_STEPS + 1))}
    ];
}}
""")
print('block definition (PowerableBlockDefinition):', N['powerable'], 'Capital:', NC['powerable'], 'Compact:', NK['powerable'])
print('container definition:', N['container'], 'Capital:', NC['container'])
