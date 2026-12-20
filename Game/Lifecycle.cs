using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Localization;
using Keen.VRage.Library.Mathematics;
using SE2Core;

namespace SE2SubspaceDrive.Game;

/// <summary>Phase 6.5-6 lifecycle hooks.</summary>
[FeatureDeclarations]
internal static class Lifecycle
{
    private static FieldInfo? _cache;   // ResourceContainerComponent._chargeRatioSceneCache: the ratio the scene entity starts with

    public static void Declare()
    {
        // The 6F grid-split limitation: a member grid that splits mid-transit (grinding, destruction) is reported through the
        // native split signal (BlockOctreeComponent.BeforeSplitGridSignal → CubeGridSplitterComponent.BeforeSplitGrid) as a
        // topology change, so the transit ends through its existing safe stop at the next tick, before any further relocation.
        // The split piece keeps its native state (generator charge travels in its object builder; no plugin copy).
        Feature.Define("Grid split guard (Phase 6.5-6)", f =>
            f.Prefix(typeof(CubeGridSplitterComponent), "BeforeSplitGrid", typeof(Lifecycle), nameof(BeforeSplit)));
        // The world-save guard for development test charge, and E10 (save capture, loaded charge per block). Also the generator
        // charge save format (ChargePersistence, format 2): the world save and grid splitting write the engine's own charge
        // ratio plus a capacity marker on the block's display name; a save without the marker (earlier builds, blueprints,
        // the clipboard) is read in the legacy reference units (Standard 6,000 SC, Capital 24,000 SC).
        Feature.Define("Subspace energy lifecycle (Phase 6.5-6)", f =>
        {
            f.NeedField(typeof(ResourceContainerObjectBuilder), "CurrentChargeLevel");
            _cache = f.NeedField(typeof(ResourceContainerComponent), "_chargeRatioSceneCache");
            f.NeedField(typeof(ResourceContainerComponent), "_definition");
            f.NeedField(typeof(FunctionalBlockComponent), "_displayName");
            f.Postfix(typeof(ResourceContainerComponent), "Serialize", typeof(Lifecycle), nameof(AfterContainerSerialize),
                args: [typeof(ResourceContainerObjectBuilder)]);
            f.Prefix("Keen.Game2.Game.SessionComponents.WorldSessionComponent", "Serialize", typeof(Lifecycle), nameof(BeforeSave),
                pick: m => m.GetParameters().Length == 0);
            f.Postfix("Keen.Game2.Game.SessionComponents.WorldSessionComponent", "Serialize", typeof(Lifecycle), nameof(AfterSave),
                pick: m => m.GetParameters().Length == 0);
            f.Prefix(typeof(CubeGridSplitterComponent), "BeforeSplitGrid", typeof(Lifecycle), nameof(EnterKeep));
            f.Postfix(typeof(CubeGridSplitterComponent), "BeforeSplitGrid", typeof(Lifecycle), nameof(ExitKeep));
            f.Postfix(typeof(ResourceContainerComponent), "Init", typeof(Lifecycle), nameof(AfterContainerInit),
                args: [typeof(ResourceContainerObjectBuilder)]);
            f.Postfix(typeof(FunctionalBlockComponent), "Init", typeof(Lifecycle), nameof(AfterBlockInit), args: [typeof(FunctionalBlockObjectBuilder)]);
            f.Postfix(typeof(FunctionalBlockComponent), "Serialize", typeof(Lifecycle), nameof(AfterBlockSerialize), args: [typeof(FunctionalBlockObjectBuilder)]);
        });
    }

    private static void BeforeSplit(CubeGridSplitterComponent __instance)
    {
        try { ShipAssembly.OnSplit(__instance.Entity.DEntity); }
        catch (Exception) { }   // never disturb the native split
    }

    // The world snapshot and grid splitting write format 2 (field + marker); any other serialization writes the legacy format.
    // Set, not counted: a save that throws leaves at most a later copy in format 2, which is self-consistent.
    [ThreadStatic] private static bool _keep;
    private static void EnterKeep() => _keep = true;
    private static void ExitKeep() => _keep = false;

    private static void BeforeSave()
    {
        _keep = true;
        SubspaceEnergy.BeforeWorldSave();
    }

    private static void AfterSave()
    {
        _keep = false;
        SubspaceEnergy.AfterWorldSave();
    }

    // ---- load: the field and the marker may arrive in either order (two components of one block) ---------------------

    private sealed class Loading(ResourceContainerComponent container, double field, double legacy, double capacity)
    {
        public readonly ResourceContainerComponent Container = container;
        public readonly double Field = field, Legacy = legacy, Capacity = capacity;
    }

    private static readonly ConditionalWeakTable<object, Loading> Fields = new();
    private static readonly ConditionalWeakTable<object, StrongBox<double>> Capacities = new();

    private static void AfterContainerInit(ResourceContainerComponent __instance, ResourceContainerObjectBuilder ob,
        ResourceContainerDefinition ____definition)
    {
        try
        {
            if (____definition != null && SubspaceGenerator.SavedReferenceSC(____definition.Guid) is { } reference)
            {
                var loading = new Loading(__instance, (double)ob.CurrentChargeLevel, reference,
                    (double)____definition.MaxCapacity / SubspaceSettings.KilowattSecondsPerSC);
                Fields.AddOrUpdate(__instance.Entity, loading);
                Resolve(__instance.Entity, loading, "container");
            }
            else
                SubspaceEnergy.OnContainerInit(__instance, (double)ob.CurrentChargeLevel);
        }
        catch (Exception ex) { Log.Write($"charge.format load failed: {ex.Message}"); }
    }

    private static void AfterBlockInit(FunctionalBlockComponent __instance, FunctionalBlockObjectBuilder ob, ref LocalizableText ____displayName)
    {
        try
        {
            var markers = ChargePersistence.Parse(ob.DisplayName.RawText);
            if (!markers.Any)
                return;
            // The same clean name as SubspaceShare.AfterInit sets (both strip every marker): the player never sees one.
            ____displayName = string.IsNullOrWhiteSpace(markers.Name) ? __instance.Definition.LocalizableBlockTypeDisplayName : new LocalizableText(markers.Name);
            if (markers.Problem != null)
                DiagLog.Event("charge.format marker", $"block={__instance.Entity.DEntity} problem={markers.Problem}: legacy units used");
            if (markers.SavedCapacitySC is not { } capacity || !SubspaceGenerator.IsGenerator(__instance.Definition.Guid))
                return;
            Capacities.AddOrUpdate(__instance.Entity, new StrongBox<double>(capacity));
            if (Fields.TryGetValue(__instance.Entity, out var loading))
                Resolve(__instance.Entity, loading, "marker");
        }
        catch (Exception ex) { Log.Write($"charge.format marker failed: {ex.Message}"); }
    }

    /// <summary>
    /// The starting ratio from what is known so far: the field, and the marker capacity if it has been read. Both Init calls
    /// run while the entity is built (EntityAllocator.BuildOne), before it enters a scene, which reads the cache: setting the
    /// cache is enough. No session lookup here: during a reload the plugin's server is still the previous world's.
    /// </summary>
    private static void Resolve(object entity, Loading loading, string by)
    {
        double? saved = Capacities.TryGetValue(entity, out var box) ? box.Value : null;
        double ratio = ChargePersistence.LoadedRatio(loading.Field, saved, loading.Legacy, loading.Capacity);
        _cache?.SetValue(loading.Container, (FixedPoint)ratio);
        SubspaceEnergy.OnContainerInit(loading.Container, ratio);
        DiagLog.Event("charge.format load", string.Create(CultureInfo.InvariantCulture,
            $"block={loading.Container.Entity.DEntity} by={by} format={(saved != null ? ChargePersistence.Format : 1)} field={loading.Field:F6} savedCapacity={(saved ?? loading.Legacy):F0} capacity={loading.Capacity:F0} stored={ratio * loading.Capacity:F3} ratio={ratio:F6}"));
    }

    // ---- save ------------------------------------------------------------------------------------------------------------

    /// <summary>Any serialization: the field in format 2 (world save, split) or in legacy reference units (anything else).</summary>
    private static void AfterContainerSerialize(ResourceContainerObjectBuilder ob, ResourceContainerDefinition ____definition)
    {
        try
        {
            if (____definition != null && SubspaceGenerator.SavedReferenceSC(____definition.Guid) is { } reference)
                ob.CurrentChargeLevel = (FixedPoint)ChargePersistence.FieldForSave((double)ob.CurrentChargeLevel, _keep, reference,
                    (double)____definition.MaxCapacity / SubspaceSettings.KilowattSecondsPerSC);
        }
        catch (Exception ex) { Log.Write($"charge.format save failed: {ex.Message}"); }
    }

    /// <summary>World save and grid split: the generator's capacity marker, read back (and stripped) at load.</summary>
    private static void AfterBlockSerialize(FunctionalBlockComponent __instance, FunctionalBlockObjectBuilder objectBuilder)
    {
        try
        {
            if (!_keep || !SubspaceGenerator.IsGenerator(__instance.Definition.Guid) ||
                __instance.Entity.TryGet<ResourceContainerComponent>() is not { } container ||
                ContainerCapacity(container) is not { } capacity)
                return;
            objectBuilder.DisplayName = new LocalizableText((objectBuilder.DisplayName.RawText ?? "") + ChargePersistence.ChargeMarker(capacity));
        }
        catch (Exception ex) { Log.Write($"charge.format marker save failed: {ex.Message}"); }
    }

    private static FieldInfo? _definition;

    private static double? ContainerCapacity(ResourceContainerComponent container)
    {
        _definition ??= typeof(ResourceContainerComponent).GetField("_definition", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        return _definition?.GetValue(container) is ResourceContainerDefinition d ? (double)d.MaxCapacity / SubspaceSettings.KilowattSecondsPerSC : null;
    }
}
