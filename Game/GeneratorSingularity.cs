using System.Collections.Immutable;
using System.Diagnostics;
using Keen.Game2.Client.WorldObjects.CubeBlocks.Render;
using Keen.Game2.Client.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.Utils;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.GameTimes;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Model;
using Keen.VRage.Core.Render.Materials;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Game.Client.Render;
using Keen.VRage.Game.Components.Models;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Render.Contracts;
using Keen.VRage.Render.Data;
using Keen.VRage.Render.EngineComponents;
using Keen.VRage.Render.Materials;
using SE2Core;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// The contained singularity in a generator (GeneratorAssets.Looks): per block one render-only sphere at the ring pivot (corepixel.hlsl, core5pixel.hlsl, core15pixel.hlsl), one
/// shadowless light and the brightness of the block's status strips, all from one <see cref="SingularityModel"/> that follows the
/// block's replicated Working state (the state that also turns the native rings). Nothing exists while the block is off, incomplete,
/// gone or out of sight. The 1.5 m generator's two emitter rotors have no native animation: their render models are turned here by
/// <see cref="SingularityModel.RotorAngle"/> in the same update as the core, so its filaments stay on the emitter tips. No physics, no simulation entity; the released 5 m generator keeps its particle core. Client game thread only.
/// </summary>
internal static class GeneratorSingularity
{
    private const float ShowDistance = 128, HideDistance = 140;      // times the look's Reach; the shader has faded it out before
    private static readonly ColorLinear LightColor = new(.17f, .50f, 1f, 1f);

    private sealed class Core(Entity entity, CubeBlockComponent block, FunctionalBlockComponent functional, string key, GeneratorLook look)
    {
        public readonly Entity Entity = entity;
        public readonly CubeBlockComponent Block = block;
        public readonly FunctionalBlockComponent Functional = functional;
        public readonly string Key = key;
        public readonly GeneratorLook Look = look;
        public readonly SingularityModel Model = new() { Rotors = look.Rotors.Length > 0 };
        public Entity? Grid;                    // the grid the render parts hang on
        public ModelEntity Sphere;
        public PointLightEntity Light;
        public int Step;                        // glow step shown on the block (0: the model's own unlit strips)
        public readonly int[] RingSteps = new int[2];
        public readonly RenderId[] RingIds = new RenderId[2];
        public readonly ModelEntity[] Rotors = new ModelEntity[look.Rotors.Length];     // this frame's render models of the rotors
        public float Angle = float.NaN;         // the angle they were last given
    }

    private static Feature _feature = null!;
    private static readonly object Gate = new();
    private static readonly Dictionary<string, Core> Cores = [];
    private static Dictionary<string, SingularityModel.Input>? _published;
    private static Session? _client;
    private static long _last = Stopwatch.GetTimestamp(), _scanned;
    private static bool _joined;
    private static MaterialDefinition[]? _glow;
    private static Dictionary<ResourceHandle<ModelAsset>, ImmutableArray<MeshPartMaterialPair>>[]? _swaps;
    private static readonly StringId[] RingParts = [StringId.Get("SubspaceRing1"), StringId.Get("SubspaceRing2")];

    public static void Declare(Feature generator) => _feature = Feature.Define("Generator singularity", f =>
    {
        f.NeedProperty(typeof(FunctionalBlockComponent), "Working");
        f.NeedMethod(typeof(BlockRenderComponent), nameof(BlockRenderComponent.SetMaterialReplacements));
        f.NeedProperty(typeof(ModelRenderBaseComponent), nameof(ModelRenderBaseComponent.RenderModelEntity));
        f.Prefix(typeof(GridRenderComponent), "OnBeforeRemovedFromScene", typeof(GeneratorSingularity), nameof(GridLeaving), args: []);
    }, generator);

    /// <summary>A grid is about to give up its render root (world unload, destruction, merge): the parts hung on it must go first.</summary>
    private static void GridLeaving(GridRenderComponent __instance) => _feature.Run(() =>
    {
        lock (Gate)
            foreach (var c in Cores.Values)
                if (ReferenceEquals(c.Grid, __instance.Entity))
                    Release(c);
    });

    /// <summary>Server tick: every generator's charge and warp state. Replaced as a whole, never edited.</summary>
    public static void Publish(Dictionary<string, SingularityModel.Input> state) => Volatile.Write(ref _published, state);

    public static void UpdateClient(Session client)
    {
        if (!_feature.On)
        {
            Stop();
            return;
        }
        _feature.Run(() =>
        {
            lock (Gate)
                Update(client);
        });
    }

    public static void Stop()
    {
        lock (Gate)
        {
            foreach (var c in Cores.Values)
                Release(c);
            Cores.Clear();
            _client = null;
        }
    }

    private static void Update(Session client)
    {
        if (client.IsUnloading || !ReferenceEquals(client, _client))
        {
            Stop();
            if (client.IsUnloading)
                return;
            (_client, _scanned, _joined) = (client, 0, false);
        }
        long now = Stopwatch.GetTimestamp();
        float dt = (float)Math.Min(0.1, Stopwatch.GetElapsedTime(_last, now).TotalSeconds);
        _last = now;
        if (_scanned == 0 || Stopwatch.GetElapsedTime(_scanned, now).TotalSeconds >= 1)
        {
            _scanned = now;
            Scan(client);
        }
        if (Cores.Count == 0)
            return;
        var settings = RenderEngineComponent.Instance?.RenderContracts.GetSettings();
        if (settings == null || !settings.CameraTransform.IsValidAndRotationIsNormalized())
            return;
        if (client.Get<IGameTime>().DeltaTime <= TimeSpan.Zero)
            dt = 0;                 // paused: the picture stands still with the game
        var published = Volatile.Read(ref _published);
        List<string>? dead = null;
        foreach (var (id, c) in Cores)
        {
            if (!SubspaceGenerator.Alive(c.Entity) || !client.IsEntityInScene(c.Entity))
            {
                Release(c);
                (dead ??= []).Add(id);
                continue;
            }
            SingularityModel.Input input = default;
            published?.TryGetValue(c.Key, out input);
            c.Model.Step(dt, c.Functional.Working, input);
            Turn(c);
            Show(c, (float)WorldTransform.GetRelativeTransform(c.Entity.Data.GetWorldTransform(), settings.CameraTransform).Position.Length());
        }
        dead?.ForEach(id => Cores.Remove(id));
    }

    private static void Scan(Session client)
    {
        foreach (var entity in client.GetEntitiesOfType<FunctionalBlockComponent>())
        {
            if (entity.TryGet<CubeBlockComponent>() is not { } block || Array.Find(GeneratorAssets.Looks, l => l.Block == block.Definition.Guid) is not { } look ||
                entity.TryGet<FunctionalBlockComponent>() is not { } functional || Cores.ContainsKey(entity.DEntity.ToString()))
                continue;
            var c = new Core(entity, block, functional, SubspaceGenerator.AudioKey(block), look);
            // Running already when the world came up: formed. Placed or repaired later: it forms in front of the player.
            if (!_joined && functional.Working)
            {
                SingularityModel.Input input = default;
                Volatile.Read(ref _published)?.TryGetValue(c.Key, out input);
                c.Model.Join(input);
            }
            Cores[entity.DEntity.ToString()] = c;
            Log.Write($"Generator singularity: block {entity.DEntity} found on the client, working={functional.Working}");
        }
        _joined |= Cores.Count > 0;
    }

    /// <summary>Both rotors about the block's long axis, one each way: the angle core15pixel.hlsl gives the filaments (author z up = model -z).</summary>
    private static void Turn(Core c)
    {
        if (c.Look.Rotors.Length == 0 || !FindRotors(c))
            return;
        float angle = c.Model.RotorAngle;
        if (angle == c.Angle)
            return;
        c.Angle = angle;
        var local = Pivot(c, c.Block.Grid.Entity);
        for (int k = 0; k < c.Rotors.Length; k++)
            c.Rotors[k].UpdateTransform(new RelativeTransform(local.Position,
                local.Orientation * Quaternion.CreateFromAxisAngle(new Vector3(0, 0, k == 0 ? -1 : 1), angle)));
    }

    /// <summary>The rotors' current render models (they are replaced when the block is rebuilt or comes back into the scene; a new one is turned at once).</summary>
    private static bool FindRotors(Core c)
    {
        int found = 0;
        foreach (var child in c.Entity.TryGetDirectChilds())
        {
            if (child.TryGet<ModelComponent>() is not { } model || child.TryGet<ModelRenderBaseComponent>() is not { RenderModelEntity.IsValid: true } render)
                continue;
            int k = Array.FindIndex(c.Look.Rotors, id => new ResourceHandle<ModelAsset>(id).Equals(model.Model));
            if (k < 0)
                continue;
            found++;
            if (!render.RenderModelEntity.Id.Equals(c.Rotors[k].Id))
                c.Angle = float.NaN;
            c.Rotors[k] = render.RenderModelEntity;
        }
        return found == c.Rotors.Length;
    }

    /// <summary>The ring pivot in the grid's frame.</summary>
    private static RelativeTransform Pivot(Core c, Entity grid)
    {
        var block = WorldTransform.GetRelativeTransform(c.Entity.Data.GetWorldTransform(), grid.Data.GetWorldTransform());
        var p = c.Look.Pivot;
        return new RelativeTransform((Vector3)block.Position + Vector3.Transform(new Vector3(p[0], p[1], p[2]), block.Orientation), block.Orientation);
    }

    private static void Show(Core c, float distance)
    {
        Glow(c, c.Model.Alive ? (int)MathF.Ceiling(MathF.Sqrt(c.Model.Strip) * GeneratorAssets.Glow.Length - 0.25f) : 0);    // at any distance
        var grid = c.Block.Grid.Entity;
        bool shown = c.Sphere.IsValid;
        if (!c.Model.Alive || distance > (shown ? HideDistance : ShowDistance) * c.Look.Reach || shown && !ReferenceEquals(grid, c.Grid))
        {
            Release(c);
            if (distance > ShowDistance * c.Look.Reach)
                c.Model.Unseen();
            return;
        }
        if (!shown && !Create(c, grid))
            return;
        var m = c.Model;
        c.Sphere.SetEntityCustomData(new SafeZoneMeshData(m.Phase, new ColorSRGB(m.Form, m.Fall, m.Act, m.Fill)));
        c.Light.SetParameters(LightColor * (c.Look.Light * m.Light));
    }

    private static bool Create(Core c, Entity grid)
    {
        var root = grid.AsInterface<IRenderParent>()?.RenderRootEntity ?? default;
        if (!root.IsValid)
            return false;
        var local = Pivot(c, grid);
        var contracts = RenderEngineComponent.Instance.RenderContracts;
        c.Sphere = contracts.CreateModelEntity("SubspaceSingularity", new ResourceHandle(c.Look.Core), local, root,
            RenderFlags.Visible | RenderFlags.ForceHighestLOD);
        c.Light = contracts.CreatePointLightEntity("SubspaceSingularityLight", default, local, root, castShadows: false);
        c.Grid = grid;
        return true;
    }

    // ---- status strips: the block's own parts through its material replacements, the ring subparts through their render models

    private static void Glow(Core c, int step)
    {
        if (step == 0 && c.Step == 0 && c.RingSteps[0] == 0 && c.RingSteps[1] == 0 || !LoadGlow())
            return;
        step = Math.Clamp(step, 0, _glow!.Length);
        if (step != c.Step && c.Entity.TryGet<BlockRenderComponent>() is { } render)
        {
            if (step == 0)
                render.SetMaterialReplacements(c, null);
            else
                render.SetMaterialReplacements(c, _swaps![step - 1]);
            c.Step = step;
        }
        if (c.Look.Rotors.Length > 0)
        {
            if (FindRotors(c))
                for (int k = 0; k < c.Rotors.Length; k++)
                    GlowRing(c, k, c.Rotors[k], step);
            return;
        }
        var ring = c.Entity;
        for (int k = 0; k < RingParts.Length; k++)       // ring 2 is a child of ring 1
        {
            Entity? next = null;
            foreach (var child in ring.TryGetDirectChilds())
                if (child.TryGet<ModelRenderBaseComponent>() is { RenderModelEntity.IsValid: true })
                    next = child;
            if (next == null)
                return;
            ring = next;
            GlowRing(c, k, ring.Get<ModelRenderBaseComponent>().RenderModelEntity, step);
        }
    }

    private static void GlowRing(Core c, int k, ModelEntity model, int step)
    {
        if (step == c.RingSteps[k] && model.Id.Equals(c.RingIds[k]))
            return;
        if (step == 0)
            model.ResetMaterial(RingParts[k]);
        else
            model.SetMaterial(RingParts[k], _glow![step - 1]);
        (c.RingSteps[k], c.RingIds[k]) = (step, model.Id);
    }

    private static bool _glowFailed;

    private static bool LoadGlow()
    {
        if (_glow != null || _glowFailed)
            return _glow != null;
        var glow = new MaterialDefinition[GeneratorAssets.Glow.Length];
        for (int i = 0; i < glow.Length; i++)
            if (!Singleton<DefinitionManager>.Instance.TryGetDefinition(GeneratorAssets.Glow[i], out glow[i]!))
            {
                _glowFailed = true;
                Log.Write($"Generator singularity: glow material {i + 1} is missing; the status strips stay unlit");
                return false;
            }
        _swaps = glow.Select(m =>
        {
            return GeneratorAssets.Looks.SelectMany(l =>
            {
                var parts = l.Parts.Select(p => new MeshPartMaterialPair(StringId.Get(p), m)).ToImmutableArray();
                return l.Models.Select(id => (Model: new ResourceHandle<ModelAsset>(id), Parts: parts));
            }).ToDictionary(x => x.Model, x => x.Parts);
        }).ToArray();
        _glow = glow;
        return true;
    }

    private static void Release(Core c)
    {
        if (c.Sphere.IsValid)
            c.Sphere.Dispose();
        if (c.Light.IsValid)
            c.Light.Dispose();
        (c.Sphere, c.Light, c.Grid) = (default, default, null);
    }
}
