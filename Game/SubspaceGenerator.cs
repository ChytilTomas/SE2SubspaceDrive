using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Keen.Game2.Simulation.StreamedUI.Terminal.ControlPanel.BlockDetails;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Serialization;
using Keen.VRage.Library.Utils;
using Keen.VRage.UI.Shared.ObjectInspector.Core;
using SE2Core;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// Phase 6.5-1: the Subspace Generator block (mod <c>mod/SubspaceDrive</c>, a temporary copy of the vanilla gyroscope
/// model) holds subspace charge in a native, cell-less Electricity <see cref="ResourceContainerComponent"/>. This feature adds
/// only what the block needs from the plugin and nothing of the transit logic:
/// (1) the mode lock: a generator is Charge-only, so its terminal page offers Charge alone and a server check puts any other mode back on the next tick;
/// (2) the HUD exclusion: the native battery bar sums every container of the resource, a generator must not count as a battery;
/// (3) read-only <c>subspace.generator</c> log lines (state, charge, violations, HUD) for the manual block test.
/// Phase 6.5-2: debits and gating live in <see cref="SubspaceEnergy"/>; its writes are reported through <see cref="Wrote"/>.
/// </summary>
[FeatureDeclarations]
internal static class SubspaceGenerator
{
    /// <summary>The block definition (PowerableBlockDefinition of <c>SubspaceFieldGenerator</c>); ids are deterministic, see tools/make-generator-mod.py.</summary>
    internal static readonly Guid BlockGuid = new("da44930a-afea-5d09-b703-f3304686574c");

    /// <summary>Phase 7A: the 5 m Capital variant (PowerableBlockDefinition of <c>SubspaceFieldGeneratorCapital</c>).</summary>
    internal static readonly Guid CapitalBlockGuid = new("63eb4ca3-1992-51f9-8168-91e92cdb28dd");

    /// <summary>The 1.5 m Integrated Axial Cartridge (PowerableBlockDefinition of <c>SubspaceFieldGeneratorCompact</c>).</summary>
    internal static readonly Guid CompactBlockGuid = new("e0c2ea5c-c4b2-577b-8292-b9385b2e5208");

    /// <summary>True for every generator size; capacity and charge rate come from each block's container definition.</summary>
    internal static bool IsGenerator(Guid definition) => definition == BlockGuid || definition == CompactBlockGuid || IsCapital(definition);

    internal static bool IsCapital(Guid definition) => definition == CapitalBlockGuid;

    /// <summary>
    /// The same generator block in the server and the client session (entity ids differ between them): its definition and its
    /// position in its grid, in quarter metres.
    /// </summary>
    internal static string AudioKey(CubeBlockComponent block)
    {
        var p = WorldTransform.GetRelativeTransform(block.Entity.Data.GetWorldTransform(), block.Grid.Entity.Data.GetWorldTransform()).Position;
        return string.Create(CultureInfo.InvariantCulture, $"{block.Definition.Guid:N}@{Math.Round(p.X * 4)},{Math.Round(p.Y * 4)},{Math.Round(p.Z * 4)}");
    }

    /// <summary>The generator's <c>ResourceContainerDefinition</c>; the terminal detail model carries it, which tells a generator's page from a battery's.</summary>
    private static readonly Guid ContainerGuid = new("87dcf34a-c842-574c-ac75-99f73e22fb81");
    private static readonly Guid CapitalContainerGuid = new("fc998238-b4a9-5ed8-97e1-aa74258e3cb8");
    private static readonly Guid CompactContainerGuid = new("292c0228-c36c-55e0-8b24-4d47e81e8ca6");
    /// <summary>The saved-charge reference capacity (SC) of a generator container definition, or null for any other container.</summary>
    internal static double? SavedReferenceSC(Guid containerDefinition) =>
        containerDefinition == ContainerGuid ? SubspaceSettings.StandardSavedReferenceSC
        : containerDefinition == CapitalContainerGuid ? SubspaceSettings.CapitalSavedReferenceSC
        : containerDefinition == CompactContainerGuid ? SubspaceSettings.CompactSavedReferenceSC : null;

    private const string DetailModel = "Keen.Game2.Simulation.StreamedUI.Terminal.ControlPanel.BlockDetails.ResourceContainerBlockDetailModel";
    private static FieldInfo? _detailDefinition;
    private static int _offers;

    public static Feature Generator = null!;
    private static readonly ConditionalWeakTable<Session, ServerState> States = new();
    private const int ScanTicks = 60, LogTicks = 600, AudioTicks = 6, SettledTicks = 180;

    private sealed class Tracked(ResourceContainerComponent container, string id)
    {
        public readonly ResourceContainerComponent Container = container;
        public readonly string Id = id;
        public double Last = (double)container.CurrentChargeValue;
        public int Coerced, Discharges, Drops;
        public long WorkingSince;                           // tick, 0 while not working (block sounds)
        public readonly GeneratorAccess Access = new();   // B7: unreadable while its resource data is closed (block being removed)
        public bool Unreadable => Access.Unreadable;
        public double EpisodeMaxMs;                         // this hook's worst tick while the generator was unreadable
    }

    private sealed class ServerState
    {
        public long Ticks;
        public readonly Dictionary<string, Tracked> Generators = [];
    }

    private static string? _hudLine;
    private static long _hudLogged;

    public static void Declare()
    {
        Generator = Feature.Define("Subspace generator (Phase 6.5-1)", f =>
        {
            f.NeedProperty(typeof(ResourceContainerComponent), "Mode");
            f.NeedProperty(typeof(ResourceContainerComponent), "CurrentChargeValue");
            f.NeedProperty(typeof(ResourceContainerComponent), "MaxChargeValue");
            f.NeedProperty(typeof(ResourceContainerComponent), "CurrentChargeFlowRate");
            f.NeedProperty(typeof(ResourceContainerComponent), "ResourceType");
            // B7: the resource data entity's validity (closed by the native removal path before the block leaves the scene)
            f.NeedField(typeof(ResourceContainerComponent), "_resourceEntity");
            f.NeedMethod(typeof(Scene), nameof(Scene.IsEntityAlive));
            // Phase 6.5-5: the demand refresh after a plugin write (SubspaceEnergy.Write)
            f.NeedField(typeof(Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Resources.ResourceNode), "MaxResourcesIn");
            f.NeedMethod(typeof(Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Resources.ResourceUnit), "FrameValueToFlowValue");
            // Phase 6.5-9: charging suspension in transit (the native switched-off pattern on the resource entity)
            f.NeedMethod(typeof(Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Resources.ResourceNode), "CreateConsumer");
            f.NeedProperty(typeof(CubeBlockComponent), "Definition");
            f.NeedMethod("Keen.Game2.Simulation.StreamedUI.GridStatusModelServer", "ResourceChargeLevel");
            _detailDefinition = f.NeedField(DetailModel, "_definition");
            // The terminal builds one control per model member through InjectMember; the generator's Mode member is skipped.
            f.Prefix(typeof(ObjectInspectorViewModel), nameof(ObjectInspectorViewModel.InjectMember), typeof(SubspaceGenerator), nameof(HideModeControl),
                args: [typeof(MemberReference)]);
            f.Postfix("Keen.Game2.Simulation.StreamedUI.GridStatusModelServer", "ResourceChargeLevel", typeof(SubspaceGenerator), nameof(ExcludeGenerators),
                args: [typeof(CubeGridComponent), typeof(ResourceTypeDefinition)]);
            f.Postfix(typeof(Scene), nameof(Scene.Tick), typeof(SubspaceGenerator), nameof(AfterSceneTick), args: [typeof(bool)]);
        });
        GeneratorAudio.Declare(Generator);
        GeneratorSingularity.Declare(Generator);
        GeneratorDamage.Declare(Generator);
    }

    // ---- terminal: a generator has no mode control -------------------------------------------------------------------

    // The terminal makes one control per member of the block's detail model. A generator is Charge-only, so its Mode control is not made
    // at all (batteries keep theirs). The server check below stays as the backstop for any other way the mode could change.
    private static bool HideModeControl(MemberReference member)
    {
        try
        {
            if (member.MemberInfo?.Name != "Mode" || member.Manipulator.Instance is not ResourceContainerBlockDetailModel model
                || _detailDefinition?.GetValue(model) is not ResourceContainerDefinition { } definition || SavedReferenceSC(definition.Guid) == null)
                return true;
            if (Interlocked.Increment(ref _offers) <= 3)
                Log.Write("subspace.generator terminal: mode control hidden");
            return false;
        }
        catch (Exception ex)
        {
            Log.Write($"subspace.generator terminal error {ex.GetType().Name}: {ex.Message}");
            return true;
        }
    }

    // ---- HUD: the native battery bar must not count a generator --------------------------------------------------

    // Original: private static (float Filled, float Capacity) ResourceChargeLevel(CubeGridComponent grid, ResourceTypeDefinition resourceType).
    private static void ExcludeGenerators(CubeGridComponent grid, ResourceTypeDefinition resourceType, ref (float Filled, float Capacity) __result)
    {
        try
        {
            var blocks = grid.CubeBlockStorage.GetAllCubeBlocks();
            double filled = 0, capacity = 0;
            int found = 0;
            for (int i = 0; i < blocks.Length; i++)
            {
                if (blocks[i] is not { } block || !IsGenerator(block.Definition.Guid))
                    continue;
                if (block.Entity.TryGet<ResourceContainerComponent>() is not { } container || container.ResourceType != resourceType)
                    continue;
                filled += (double)container.CurrentChargeValue;
                capacity += (double)container.MaxChargeValue;
                found++;
            }
            if (found == 0)
                return;
            var raw = __result;
            __result = (Math.Max(0f, raw.Filled - (float)filled), Math.Max(0f, raw.Capacity - (float)capacity));
            _hudLine = string.Create(CultureInfo.InvariantCulture,
                $"subspace.generator hud type={resourceType.Name} generators={found} raw={raw.Filled:F0}/{raw.Capacity:F0} excluded={filled:F0}/{capacity:F0} shown={__result.Filled:F0}/{__result.Capacity:F0}");
        }
        catch (Exception ex)
        {
            Log.Write($"subspace.generator hud error {ex.GetType().Name}: {ex.Message}");
        }
    }

    // ---- server: mode lock and read-only state --------------------------------------------------------------------

    private static void AfterSceneTick(Scene __instance)
    {
        long start = 0;
        try
        {
            if (Sessions.Client is { } client && client.Scene == __instance)
            {
                GeneratorAudio.UpdateClient(client);     // the block sounds: client scene tick
                GeneratorSingularity.UpdateClient(client);
                GeneratorDamage.ClientTick(client);
                return;
            }
            var server = Sessions.Server;
            if (server?.Scene != __instance || server.IsUnloading)
                return;
            SubspaceEnergy.ServerTick(server);     // Phase 6.5-2: energy record cleanup (run or session gone)
            SubspaceShare.ServerTick(server);      // Phase 6.5-5: terminal Share Subspace Charge requests
            start = Stopwatch.GetTimestamp();
            var state = States.GetOrCreateValue(server);
            state.Ticks++;
            bool rescan = state.Ticks % ScanTicks == 1;
            if (rescan)
                Scan(server, state);
            foreach (var g in state.Generators.Values)
            {
                // B7: a block being removed loses its resource data a few seconds before it leaves the scene (7A-2). Every read
                // threw then, one exception per tick, and the server stalled for those seconds. Now the validity check finds it
                // without a read; it is skipped on every tick and retried only at the rescan, which also unregisters it once gone.
                if (g.Access.Next(rescan) == AccessStep.Skip)
                    continue;
                try
                {
                    // B8: the validity check is inside the guard too: whatever throws here marks only this generator, once,
                    // and it is skipped until the rescan (B7 had it outside: one exception and one log line every tick).
                    string? why = Unavailable(server, g.Container);
                    if (why == "out of scene")
                        continue;    // staged or leaving: the rescan drops it when it is gone
                    if (why != null)
                    {
                        Unreadable(state, g, why, null);
                        continue;
                    }
                    Check(server, g);
                    if (g.Access.Read() == AccessEvent.Restored)
                        Event("restored", g, state, "");
                }
                catch (Exception ex)
                {
                    Unreadable(state, g, "read failed", ex);     // fallback: anything that still throws for this generator
                }
            }
            if (state.Ticks % AudioTicks == 0)
                PublishAudio(server, state);
            if (state.Ticks % LogTicks == 1)
                Report(server, state);
            foreach (var g in state.Generators.Values.Where(g => g.Unreadable))
                g.EpisodeMaxMs = Math.Max(g.EpisodeMaxMs, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
        catch (Exception ex)
        {
            // B8: never one line per tick; the member that threw, at most once a second
            if (Environment.TickCount64 - _errorLogged > 1000)
            {
                _errorLogged = Environment.TickCount64;
                Log.Write($"subspace.generator error {ex.GetType().Name} at {ex.TargetSite?.DeclaringType?.Name}.{ex.TargetSite?.Name}: {ex.Message}");
                DiagLog.Event("generator.error", $"ex={ex.GetType().Name} at={ex.TargetSite?.DeclaringType?.Name}.{ex.TargetSite?.Name}");
            }
        }
        finally
        {
            if (start != 0)
                LastTickMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;   // every server tick, also one that threw
        }
    }

    private static long _errorLogged;

    /// <summary>One event per unreadable episode; the exception (fallback only) with the member that threw, never per tick.</summary>
    private static void Unreadable(ServerState state, Tracked g, string why, Exception? ex)
    {
        if (ex != null && !g.Unreadable)
            DiagLog.Event("generator.access-failed", $"block={g.Id} ex={ex.GetType().Name} at={ex.TargetSite?.DeclaringType?.Name}.{ex.TargetSite?.Name}");
        if (g.Access.Failed(why, state.Ticks) != AccessEvent.Unreadable)
            return;
        g.EpisodeMaxMs = 0;
        Event("unreadable", g, state, $" why={why} episode={g.Access.Episodes}: skipped until the rescan");
    }

    private static void Event(string what, Tracked g, ServerState state, string detail)
    {
        string text = string.Create(CultureInfo.InvariantCulture,
            $"block={g.Id}{detail}{(what == "unreadable" ? "" : $" skipped={g.Access.Skipped} ticks={state.Ticks - g.Access.SinceTick} hookMaxMs={g.EpisodeMaxMs:F2}")}");
        DiagLog.Event($"generator.{what}", text);
        Log.Write($"subspace.generator {what} {text}");
    }

    private static void Scan(Session server, ServerState state)
    {
        var seen = new HashSet<string>();
        foreach (var entity in server.GetEntitiesOfType<ResourceContainerComponent>())
        {
            // B8: a ground block is still listed for a few seconds after its data entity is deleted: not seen, so removed now
            if (!Alive(entity))
                continue;
            if (entity.TryGet<CubeBlockComponent>() is not { } block || !IsGenerator(block.Definition.Guid))
                continue;
            string id = entity.DEntity.ToString();
            seen.Add(id);
            if (state.Generators.ContainsKey(id))
                continue;
            var container = entity.Get<ResourceContainerComponent>();
            state.Generators[id] = new Tracked(container, id);
            LogDefinition(block.Definition, container);
            Log.Write(string.Create(CultureInfo.InvariantCulture,
                $"subspace.generator found block={id} type={container.ResourceType.Name} mode={container.Mode} charge={(double)container.CurrentChargeValue:F3} max={(double)container.MaxChargeValue:F3} ratio={Ratio(container):F6} functional={entity.TryGet<FunctionalBlockComponent>()?.Functional} working={entity.TryGet<FunctionalBlockComponent>()?.Working}"));
        }
        foreach (var id in state.Generators.Keys.Where(id => !seen.Contains(id)).ToList())
        {
            var g = state.Generators[id];
            Event("removed", g, state, g.Access.Episodes > 0 ? $" was={(g.Unreadable ? g.Access.Why : "readable")}" : " was=readable");
            state.Generators.Remove(id);
        }
    }

    private static readonly HashSet<Guid> DefinitionsLogged = [];

    /// <summary>Survival balance B: the block's real mass and generated recipe, once per definition (checked against the targets).</summary>
    private static void LogDefinition(CubeBlockDefinition d, ResourceContainerComponent container)
    {
        try
        {
            if (!DefinitionsLogged.Add(d.Guid))
                return;
            double items = d.Items.Sum(i => (double)i.Amount * (double)i.Item.MassPerUnit);
            Log.Write(string.Create(CultureInfo.InvariantCulture,
                $"subspace.generator definition {(d.Guid == CapitalBlockGuid ? "Capital" : d.Guid == BlockGuid ? "Standard" : "Compact")} mass={d.Mass:F1}kg density={d.Density?.MassCurveModifier.ToString(CultureInfo.InvariantCulture) ?? "none"} " +
                $"capacity={(double)container.MaxChargeValue / SubspaceSettings.KilowattSecondsPerSC:F0}SC charge={(double)container.ResourceEntity.GetReadPtr<ResourceContainerComponent.ResourceContainerData>().Definition.Value.MaxChargingRate / 1000:F1}MW " +
                $"recipe=[{string.Join(" ", d.Items.Select(i => $"{i.Item.Guid}x{(double)i.Amount:F0}"))}] recipeMass={items:F0}kg"));
        }
        catch (Exception ex) { Log.Write($"subspace.generator definition log failed: {ex.Message}"); }
    }

    /// <summary>Phase 6.5-2: the energy budget wrote this generator's charge (a debit or a suspended gain is not a violation).</summary>
    internal static void Wrote(Session server, ResourceContainerComponent c)
    {
        if (States.TryGetValue(server, out var state) && state.Generators.TryGetValue(c.Entity.DEntity.ToString(), out var g))
            g.Last = (double)c.CurrentChargeValue;
    }

    private static double Ratio(ResourceContainerComponent c)
        => (double)c.MaxChargeValue > 0 ? (double)c.CurrentChargeValue / (double)c.MaxChargeValue : 0;

    private static readonly AccessTools.FieldRef<ResourceContainerComponent, DEntityContext> ResourceData =
        AccessTools.FieldRefAccess<ResourceContainerComponent, DEntityContext>("_resourceEntity");

    /// <summary>
    /// B7/B8: why the generator's charge cannot be read now (null: readable), without touching any data that may be gone.
    /// "out of scene" is the existing gone/staged case. A ground block's own data entity is deleted a few seconds before the scene
    /// stops listing it (B7 in game: <c>IsEntityInScene</c> on it threw a NullReferenceException every tick); its resource data
    /// entity is closed by <c>OnBeforeRemovedFromScene</c>. Both are tested with the scene's own version-checked liveness test
    /// (<c>Scene.IsEntityAlive</c>), on the simulation thread, before anything reads them.
    /// </summary>
    internal static string? Unavailable(Session server, ResourceContainerComponent c)
    {
        if (c.Entity is not { } entity)
            return "detached";
        if (!Alive(entity))
            return "block data closed";
        if (!server.IsEntityInScene(entity))
            return "out of scene";
        var data = ResourceData(c);
        if (data.Scene is not { } scene || data.Entity.IsEmpty)
            return "no resource data";
        if (!scene.IsEntityAlive(data.Entity))
            return "resource data closed";
        return data.Has<ResourceContainerComponent.ResourceContainerData>() ? null : "resource data missing";
    }

    /// <summary>B7: in the scene and its charge readable (every energy read and write goes through this).</summary>
    internal static bool Readable(Session server, ResourceContainerComponent c) => Unavailable(server, c) == null;

    /// <summary>B8: the entity's data entity still exists; test it before <c>IsEntityInScene</c> or any read of a block that may be ground.</summary>
    internal static bool Alive(Entity entity) =>
        entity.Data is { Scene: { } scene } data && !data.Entity.IsEmpty && scene.IsEntityAlive(data.Entity);

    /// <summary>B7: this hook's time on the last server tick (ms), for tick.slow (the whole scene update) to separate the plugin.</summary>
    public static double LastTickMs;

    // E4: Charge only. The setter is the same path the terminal uses; a mode that was changed is put back at once.
    private static void Check(Session server, Tracked g)
    {
        var c = g.Container;
        if (!server.IsEntityInScene(c.Entity))
            return;
        // 6.5-6 D3 repair: charge above capacity is never valid (the native code clamps it the same way); it would also make
        // the energy check fail closed and refuse every warp. Clamping removes energy that should not exist.
        if (c.CurrentChargeValue > c.MaxChargeValue)
        {
            var over = c.CurrentChargeValue - c.MaxChargeValue;
            c.ResourceEntity.GetWritePtr<ResourceContainerComponent.ResourceContainerData>().CurrentChargeValue = c.MaxChargeValue;
            Log.Write(string.Create(CultureInfo.InvariantCulture, $"subspace.generator clamp block={g.Id} over={(double)over:F3} kW·s -> capacity {(double)c.MaxChargeValue:F3}"));
            DiagLog.Event("subspace.generator clamp", string.Create(CultureInfo.InvariantCulture, $"block={g.Id} over={(double)over:F3}"));
        }
        if (c.Mode != ContainerMode.Charge)
        {
            var from = c.Mode;
            c.Mode = ContainerMode.Charge;
            if (++g.Coerced <= 5)
                Log.Write($"subspace.generator mode block={g.Id} {from} -> Charge (coerced {g.Coerced})");
        }
        double now = (double)c.CurrentChargeValue;
        if ((double)c.CurrentChargeFlowRate < 0 && ++g.Discharges <= 5)
            Log.Write(string.Create(CultureInfo.InvariantCulture, $"subspace.generator VIOLATION discharge flow block={g.Id} flow={(double)c.CurrentChargeFlowRate:F3} mode={c.Mode}"));
        if (now < g.Last - 1e-9 && ++g.Drops <= 5)
            Log.Write(string.Create(CultureInfo.InvariantCulture, $"subspace.generator VIOLATION charge fell block={g.Id} {g.Last:F6} -> {now:F6}"));
        g.Last = now;
    }

    /// <summary>What each generator is doing, for the block sounds on the client (a few times a second: the sounds smooth it).</summary>
    private static void PublishAudio(Session server, ServerState state)
    {
        var activity = new Dictionary<string, GeneratorReport>(state.Generators.Count);
        var core = new Dictionary<string, SingularityModel.Input>(state.Generators.Count);
        foreach (var g in state.Generators.Values)
        {
            try
            {
                var c = g.Container;
                if (g.Unreadable || !Readable(server, c))
                    continue;
                if (c.Entity.TryGet<CubeBlockComponent>() is not { } block)
                    continue;
                string key = AudioKey(block);
                bool working = c.Entity.TryGet<FunctionalBlockComponent>()?.Working == true;
                g.WorkingSince = !working ? 0 : g.WorkingSince == 0 ? state.Ticks : g.WorkingSince;
                activity[key] = new(GeneratorAudioModel.Classify(working,
                    SubspaceEnergy.Suspended(g.Id), (double)c.CurrentChargeValue, (double)c.MaxChargeValue, (double)c.CurrentChargeFlowRate),
                    working && state.Ticks - g.WorkingSince >= SettledTicks);
                core[key] = new((float)Math.Clamp((double)c.CurrentChargeValue / Math.Max((double)c.MaxChargeValue, 1e-6), 0, 1),
                    activity[key].Activity == GeneratorActivity.Charging, SubspaceEnergy.Suspended(g.Id));
            }
            catch (Exception ex) when (ex is NullReferenceException or ObjectDisposedException or InvalidOperationException)
            {
                // a block being ground: left out, so its sound idles until the client scene drops it
            }
        }
        GeneratorAudio.Publish(activity);
        GeneratorSingularity.Publish(core);
    }

    private static void Report(Session server, ServerState state)
    {
        foreach (var g in state.Generators.Values)
        {
            var c = g.Container;
            if (g.Unreadable || !Readable(server, c))
                continue;
            var f = c.Entity.TryGet<FunctionalBlockComponent>();
            Log.Write(string.Create(CultureInfo.InvariantCulture,
                $"subspace.generator state block={g.Id} mode={c.Mode} charge={(double)c.CurrentChargeValue:F3} max={(double)c.MaxChargeValue:F3} ratio={Ratio(c):F6} SC={(double)c.CurrentChargeValue / 1000:F3} flow={(double)c.CurrentChargeFlowRate:F3} kW functional={f?.Functional} working={f?.Working} coerced={g.Coerced} dischargeTicks={g.Discharges} drops={g.Drops}"));
        }
        if (_hudLine is { } line && state.Generators.Count > 0 && state.Ticks - _hudLogged >= LogTicks)
        {
            _hudLogged = state.Ticks;
            Log.Write(line);
        }
    }
}
