using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keen.Game2.Client.UI.HUD.Cockpit;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.RangedAffectGenerators.Atmosphere;
using Keen.Game2.Simulation.GameSystems.RangedAffectGenerators.Gravity;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Movement;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Audio.EngineComponents;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Voxels.Components;
using SE2Core;
using Vector3D = Keen.VRage.Library.Mathematics.Vector3D;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// Phase 6.5-0: read-only probe for the Subspace Generator. It writes nothing to the world, patches no
/// behaviour and builds no generator. It (1) resolves every game member the later stages need, (2) logs the
/// pilot assembly's electrical containers and gyroscopes, a native charge-accounting window and the planets
/// and routes, and (3) inserts one invisible control into the native cockpit HUD and logs the layout.
/// Every line starts with <c>subspace.probe</c> in the plugin log. It stays ON only if everything resolves.
/// </summary>
[FeatureDeclarations]
internal static class SubspaceProbe
{
    public static Feature Probe = null!;
    private static readonly ConditionalWeakTable<Session, ServerState> States = new();
    private const int SampleTicks = 120;

    private sealed class ServerState
    {
        public bool Planets;
        public string? AssemblyKey;
        public int Ticks;
        public Sampler? Window;
        public readonly HashSet<string> Sampled = [];
    }

    private sealed class Sampler(ResourceContainerComponent block, string name)
    {
        public readonly ResourceContainerComponent Block = block;
        public readonly string Name = name;
        public int Ticks;
        public double Start = (double)block.CurrentChargeValue, Last = (double)block.CurrentChargeValue, Expected, Delta, MinFlow = double.MaxValue, MaxFlow = double.MinValue;
        public int Increases;
    }

    public static void Declare()
    {
        Probe = Feature.Define("Subspace probe (Phase 6.5-0)", f =>
        {
            // E1-E4, E7: the native container, its resource entity, the disable path and the charge arithmetic.
            var container = typeof(ResourceContainerComponent);
            f.NeedProperty(container, "CurrentChargeValue");
            f.NeedProperty(container, "MaxChargeValue");
            f.NeedProperty(container, "CurrentChargeFlowRate");
            f.NeedProperty(container, "Mode");
            f.NeedProperty(container, "ResourceEntity");
            f.NeedMethod(container, "ContainerModeChangedSignal", [typeof(ContainerMode)]);
            f.NeedMethod(container, "Container_OnDisabled");
            f.NeedMethod(container, "Container_OnEnabled");
            f.NeedMethod(container, "GetMaxChargeRate");
            f.NeedMethod(container, "ResourceEntity_AdjustCharge");
            f.NeedType("Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources.ResourceContainerComponent+CreativeTag");
            f.NeedType("Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources.ResourceContainerComponent+ResourceContainerData");
            f.NeedMethod("Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Resources.ResourceUnit", "FlowValueToFrameValue");
            f.NeedMethod("Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Resources.ResourceUnit", "FrameValueToFlowValue");
            // The HUD battery statistic that would otherwise count a generator as a battery.
            f.NeedMethod("Keen.Game2.Simulation.StreamedUI.GridStatusModelServer", "ResourceChargeLevel");
            // Block state, owner and the temporary gyroscope model.
            f.NeedProperty(typeof(FunctionalBlockComponent), "Functional");
            f.NeedProperty(typeof(FunctionalBlockComponent), "Working");
            f.NeedProperty(typeof(OwnershipComponent), "Owner");
            f.NeedType(typeof(GyroscopeComponent).FullName!);
            f.NeedMethod("Keen.VRage.Core.Game.GameSystems.RigidAnimations.RigidAnimationEntityExtensions", "OverrideAnimations");
            f.NeedMethod("Keen.VRage.Core.Game.GameSystems.RigidAnimations.InfiniteRotationAnimationComponent", "SetInterpolationValue");
            f.NeedType("Keen.Game2.Simulation.GameSystems.RigidAnimations.FunctionalBlockAnimationControllerComponent");
            // Planets.
            f.NeedProperty(typeof(VoxelPlanetComponent), "RadiusWithMaxHills");
            f.NeedProperty(typeof(VoxelPlanetComponent), "Name");
            f.NeedProperty(typeof(GravityGeneratorComponent), "AffectDistance");
            f.NeedProperty(typeof(AtmosphereGeneratorComponent), "AffectDistance");
            // Presentation: HUD, camera and audio.
            f.NeedMethod(typeof(CockpitHUDScreen), "InitializeComponent", [typeof(bool)]);
            f.NeedType("Keen.Game2.Client.UI.HUD.Controls.HUDResourceBar");
            f.NeedType("Keen.Game2.Client.UI.Library.Controls.ShadowedTextBlock");
            f.NeedMethod("Keen.Game2.Client.GameSystems.CameraSystems.CameraComponent", "SetCustomFOV");
            f.NeedMethod("Keen.Game2.Client.GameSystems.CameraSystems.CameraComponent", "ResetCustomFOV");
            f.NeedMethod("Keen.Game2.Client.GameSystems.CameraSystems.CameraKickComponent", "Kick");
            f.NeedMethod("Keen.Game2.Client.GameSystems.CameraSystems.CameraShakeComponent", "Shake");
            f.NeedMethod(typeof(AudioEngineComponent), "GetVolume");
            f.NeedProperty(typeof(AudioEngineComponent), "AudioBuses");

            f.Postfix(typeof(CockpitHUDScreen), "InitializeComponent", typeof(SubspaceProbe), nameof(AfterCockpitHud), args: [typeof(bool)]);
            f.Postfix(typeof(Scene), nameof(Scene.Tick), typeof(SubspaceProbe), nameof(AfterSceneTick), args: [typeof(bool)]);
        });
    }

    // ---- server: one read-only pass per second, a sample window per tick ---------------------------------------

    private static void AfterSceneTick(Scene __instance)
    {
        try
        {
            var server = Sessions.Server;
            if (server?.Scene != __instance || server.IsUnloading)
                return;
            var state = States.GetOrCreateValue(server);
            if (state.Window is { } window)
                Sample(server, state, window);
            if (++state.Ticks % 120 != 1)
                return;
            if (!state.Planets && server.GetEntitiesOfType<VoxelPlanetComponent>().Any())
            {
                state.Planets = true;
                Planets(server);
            }
            var assembly = Hooks.ControlledAssembly(server, out _);
            if (assembly == null)
            {
                state.AssemblyKey = null;
                return;
            }
            if (assembly.Key == state.AssemblyKey)
                return;
            state.AssemblyKey = assembly.Key;
            Assembly(server, assembly, state);
        }
        catch (Exception ex)
        {
            Log.Write($"subspace.probe error {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static string Id(Entity e) => e.DEntity.ToString();

    private static void Assembly(Session server, ShipAssembly assembly, ServerState state)
    {
        var (members, mass) = assembly.Mass();
        Log.Write(string.Create(CultureInfo.InvariantCulture,
            $"subspace.probe assembly anchor={Id(assembly.Anchor)} grids={assembly.Grids.Length} core={assembly.CoreCount} mass={mass:F0} kg members=[{members}]"));
        int index = 0, gyros = 0;
        var sums = new Dictionary<string, (double Cur, double Max)>();
        foreach (var grid in assembly.Grids)
        {
            var component = grid.TryGet<CubeGridComponent>();
            if (component == null)
                continue;
            foreach (var block in component.CubeBlockStorage.GetAllCubeBlocks())
            {
                if (block == null)
                    continue;
                var entity = block.Entity;
                var functional = entity.TryGet<FunctionalBlockComponent>();
                var owner = entity.TryGet<OwnershipComponent>()?.Owner.ToString() ?? "none";
                if (entity.TryGet<GyroscopeComponent>() != null && ++gyros <= 4)
                    Log.Write($"subspace.probe gyroscope grid={index} block={Id(entity)} def={block.Definition.Guid} name={block.Definition.UIData.Name} functional={functional?.Functional} working={functional?.Working} owner={owner}");
                var container = entity.TryGet<ResourceContainerComponent>();
                if (container == null)
                    continue;
                string type = container.ResourceType.Name.ToString();
                double cur = (double)container.CurrentChargeValue, max = (double)container.MaxChargeValue;
                sums[type] = sums.TryGetValue(type, out var s) ? (s.Cur + cur, s.Max + max) : (cur, max);
                Log.Write(string.Create(CultureInfo.InvariantCulture,
                    $"subspace.probe container grid={index} block={Id(entity)} def={block.Definition.Guid} name={block.Definition.UIData.Name} kind={container.GetType().Name} type={type} mode={container.Mode} charge={cur:F3} max={max:F3} ratio={(max > 0 ? cur / max : 0):F6} flow={(double)container.CurrentChargeFlowRate:F3} functional={functional?.Functional} working={functional?.Working} owner={owner}"));
                if (Math.Abs((double)container.CurrentChargeFlowRate) > 0 && state.Window == null && state.Sampled.Add(Id(entity)))
                    state.Window = new Sampler(container, $"{block.Definition.UIData.Name}:{Id(entity)}");
            }
            index++;
        }
        foreach (var (type, sum) in sums)
            Log.Write(string.Create(CultureInfo.InvariantCulture,
                $"subspace.probe hudsum type={type} charge={sum.Cur:F3} max={sum.Max:F3} (what the native battery bar counts for this resource)"));
        Log.Write($"subspace.probe assembly end containers={sums.Count} gyroscopes={gyros} sampling={(state.Window?.Name ?? "none (no container is charging)")}");
    }

    // Native accounting: the change of CurrentChargeValue per tick against FlowValueToFrameValue(flow) = flow * 0.016667.
    private static void Sample(Session server, ServerState state, Sampler s)
    {
        if (!SubspaceGenerator.Alive(s.Block.Entity) || !server.IsEntityInScene(s.Block.Entity))
        {
            state.Window = null;
            return;
        }
        double now = (double)s.Block.CurrentChargeValue, flow = (double)s.Block.CurrentChargeFlowRate;
        if (s.Ticks > 0)
        {
            s.Delta += now - s.Last;
            s.Expected += flow * (double)(FixedPoint)(1f / 60f);
            if (now > s.Last)
                s.Increases++;
        }
        s.Last = now;
        s.MinFlow = Math.Min(s.MinFlow, flow);
        s.MaxFlow = Math.Max(s.MaxFlow, flow);
        if (++s.Ticks < SampleTicks)
            return;
        state.Window = null;
        Log.Write(string.Create(CultureInfo.InvariantCulture,
            $"subspace.probe accounting block={s.Name} ticks={s.Ticks} charge0={s.Start:F3} charge1={s.Last:F3} delta={s.Delta:F4} expected={s.Expected:F4} ratio={(s.Expected != 0 ? s.Delta / s.Expected : double.NaN):F5} flow={s.MinFlow:F3}..{s.MaxFlow:F3} kW increases={s.Increases}"));
    }

    // ---- planets and routes -------------------------------------------------------------------------------------

    private readonly record struct Planet(string Name, Vector3D Centre, double Zone, double Terrain, double Gravity, double Atmosphere);

    // Provisional design values (research 14.4); the real model is stage 6.5-2.
    private static readonly (string Name, double Speed, double PerKilotonne, double Engage)[] Levels = [("I", 3000, 1, 10), ("II", 10000, 5, 20), ("III", 30000, 20, 40)];

    private static (double Sc, double Seconds) Cost((string Name, double Speed, double PerKilotonne, double Engage) level, double tonnes, double gap)
    {
        const double Accel = 1.5, Brake = 3;
        double cruise = Math.Max(0, (gap - level.Speed * (Accel + Brake) / 2) / level.Speed);
        double scale = tonnes / 1000, seconds = Accel + cruise + Brake;
        return (level.Engage * scale + level.PerKilotonne * scale * seconds, seconds);
    }

    private static void Planets(Session server)
    {
        var planets = new List<Planet>();
        foreach (var entity in server.GetEntitiesOfType<VoxelPlanetComponent>())
        {
            var component = entity.Get<VoxelPlanetComponent>();
            double terrain = component.RadiusWithMaxHills;
            double gravity = entity.Components.OfType<GravityGeneratorComponent>().FirstOrDefault()?.AffectDistance ?? 0;
            double atmosphere = entity.Components.OfType<AtmosphereGeneratorComponent>().FirstOrDefault()?.AffectDistance ?? 0;
            var centre = entity.Data.GetWorldTransform().Position;
            planets.Add(new(component.Name, centre, Math.Max(terrain, Math.Max(gravity, atmosphere)), terrain, gravity, atmosphere));
        }
        Log.Write(string.Create(CultureInfo.InvariantCulture, $"subspace.probe planets count={planets.Count}"));
        for (int i = 0; i < planets.Count; i++)
        {
            var p = planets[i];
            Log.Write(string.Create(CultureInfo.InvariantCulture,
                $"subspace.probe planet i={i} name={p.Name} centre=({p.Centre.X:F0},{p.Centre.Y:F0},{p.Centre.Z:F0}) terrain={p.Terrain / 1000:F1} km gravity={p.Gravity / 1000:F1} km atmosphere={p.Atmosphere / 1000:F1} km zone={p.Zone / 1000:F1} km"));
        }
        double tonnes = 1000;
        for (int a = 0; a < planets.Count; a++)
            for (int b = a + 1; b < planets.Count; b++)
            {
                var pa = planets[a];
                var pb = planets[b];
                var axis = pb.Centre - pa.Centre;
                double centres = axis.Length();
                double gap = centres - pa.Zone - pb.Zone;
                string blocked = "none";
                for (int c = 0; c < planets.Count && blocked == "none"; c++)
                {
                    if (c == a || c == b)
                        continue;
                    double along = Math.Clamp(Vector3D.Dot(planets[c].Centre - pa.Centre, axis) / (centres * centres), 0, 1);
                    if ((planets[c].Centre - pa.Centre - axis * along).Length() <= planets[c].Zone)
                        blocked = planets[c].Name;
                }
                string costs = string.Join(" ", Levels.Select(l => string.Create(CultureInfo.InvariantCulture, $"{l.Name}={Cost(l, tonnes, Math.Max(gap, 0)).Sc:F0}SC/{Cost(l, tonnes, Math.Max(gap, 0)).Seconds:F0}s")));
                Log.Write(string.Create(CultureInfo.InvariantCulture,
                    $"subspace.probe route {pa.Name}->{pb.Name} centres={centres / 1000:F1} km freeGap={gap / 1000:F1} km blockedBy={blocked} @{tonnes:F0}t[{costs}]"));
            }
    }

    // ---- client: native cockpit HUD dry run ---------------------------------------------------------------------

    private static void AfterCockpitHud(CockpitHUDScreen __instance, bool loadXaml)
    {
        try
        {
            if (!loadXaml)
                return;
            var right = __instance.FindControl<StackPanel>("BottomRight");
            if (right == null)
            {
                Log.Write("subspace.probe hud BottomRight not found");
                return;
            }
            var marker = new Border { Name = "SubspaceProbe", IsVisible = false, IsHitTestVisible = false };
            right.Children.Add(marker);
            Log.Write($"subspace.probe hud injected invisible marker into BottomRight (children now {right.Children.Count})");
            DispatcherTimer.RunOnce(() => DumpHud(__instance, right, marker), TimeSpan.FromSeconds(2));
        }
        catch (Exception ex)
        {
            Log.Write($"subspace.probe hud error {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static void DumpHud(CockpitHUDScreen screen, StackPanel right, Border marker)
    {
        try
        {
            string[] keys = ["HUDBorderMargin", "HUDStatusBoxWidth", "HUDStatusBoxHeight", "Spacing-Small", "Text-Size-Small", "Primary", "HighContrast", "Black"];
            var values = string.Join(" ", keys.Select(k => screen.TryFindResource(k, out var v) ? $"{k}={v}" : $"{k}=missing"));
            Log.Write($"subspace.probe hud resources {values}");
            Log.Write(string.Create(CultureInfo.InvariantCulture,
                $"subspace.probe hud screen={screen.Bounds.Width:F0}x{screen.Bounds.Height:F0} scaling={(screen.GetVisualRoot() as TopLevel)?.RenderScaling:F2} markerAttached={marker.GetVisualParent() == right}"));
            AudioBuses();
            Tree(right, 0, "BottomRight");
            foreach (var name in new[] { "StallWarning", "BottomCenter", "BottomLeft" })
                if (screen.FindControl<Control>(name) is { } control)
                    Log.Write(string.Create(CultureInfo.InvariantCulture,
                        $"subspace.probe hud {name} bounds=({control.Bounds.X:F0},{control.Bounds.Y:F0},{control.Bounds.Width:F0},{control.Bounds.Height:F0}) row={Grid.GetRow(control)} column={Grid.GetColumn(control)}"));
            // The panel the countdown would sit in: the centre cell next to the stall warning.
            Log.Write($"subspace.probe hud centre cell holds {screen.GetVisualDescendants().OfType<Grid>().FirstOrDefault()?.Children.Count(c => Grid.GetRow(c) == 1 && Grid.GetColumn(c) == 1)} control(s)");
        }
        catch (Exception ex)
        {
            Log.Write($"subspace.probe hud dump error {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static void Tree(Visual visual, int depth, string label)
    {
        var bounds = (visual as Layoutable)?.Bounds ?? default;
        Log.Write(string.Create(CultureInfo.InvariantCulture,
            $"subspace.probe hud {new string(' ', depth * 2)}{label}:{visual.GetType().Name} ({bounds.X:F0},{bounds.Y:F0},{bounds.Width:F0},{bounds.Height:F0}) visible={visual.IsVisible}"));
        if (depth >= 4)
            return;
        foreach (var child in visual.GetVisualChildren())
            Tree(child, depth + 1, (child as Control)?.Name ?? "-");
    }

    // ---- client: native audio bus volumes -----------------------------------------------------------------------

    internal static void AudioBuses()
    {
        try
        {
            var audio = Singleton<VRageCore>.Instance.Engine.Get<AudioEngineComponent>();
            var buses = string.Join(" ", audio.AudioBuses.Select(b => string.Create(CultureInfo.InvariantCulture, $"{b.Path}={audio.GetVolume(b):F2}")));
            Log.Write(string.Create(CultureInfo.InvariantCulture, $"subspace.probe audio master={audio.GetMasterVolume():F2} buses {buses}"));
        }
        catch (Exception ex)
        {
            Log.Write($"subspace.probe audio error {ex.GetType().Name}: {ex.Message}");
        }
    }
}
