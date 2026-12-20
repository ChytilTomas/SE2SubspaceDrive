using System.Reflection;
using Keen.Game2.Simulation.GameSystems.FastTravel;
using Keen.VRage.Core.Game.GameSystems.SpaceProbe;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Scenes;
using SE2Core;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// Subspace Transit Phase 0: read-only capability probe. It patches nothing and changes no behaviour.
/// The feature stays ON only if every game member the planned transit needs resolves on this build, so
/// later phases declare it as a dependency and fail closed. Same checks run offline in compat-check.
/// Runtime checks that need a server scene are logged once per scene by <see cref="Tick"/>.
/// </summary>
[FeatureDeclarations]
internal static class TransitPrerequisites
{
    private const string SectorsInfoName =
        "Keen.VRage.Core.Game.GameSystems.ProceduralGeneration.ProceduralGeneratorSessionComponent+SectorsInfo";

    public static Feature Probe = null!;
    private static Session? _probedServer;

    public static void Declare()
    {
        Probe = Feature.Define("Transit prerequisites (Phase 0)", f =>
        {
            // 1. Trigger identity: the freeze filter recognises procedural triggers by the delegate owner.
            var sectors = f.NeedType(SectorsInfoName);
            f.Need("SectorsInfo.CreateTriggers lambdas are SectorsInfo instance methods", () => CreateTriggersTargetsSectorsInfo(sectors!));
            var sectored = f.NeedType("Keen.VRage.Core.Game.GameSystems.SpatialTrigger.SectoredTrigger");
            f.NeedField(sectored, "_args");
            f.NeedField("Keen.VRage.Core.Game.GameSystems.SectorArgs", "OnFirstEntityEntered");

            // 3. Harmony target: internal override with an `in` parameter and an internal enum result.
            // The prefix must declare `ref object __result` (Harmony rejects int); verified offline.
            f.NeedMethod(sectored, "UpdateEntity", pick: m => m is MethodInfo mi && mi.GetParameters() is [_, _, { ParameterType.IsByRef: true, Name: "obb" }]
                && mi.ReturnType.IsEnum && mi.ReturnType.GetEnumNames().Contains("Updated"));

            // 2. DCS phase: static half. The runtime half needs a server scene (see Tick).
            f.NeedMethod(typeof(Scene), "GetSequenceIndicesOf", [typeof(Type)]);
            f.NeedMethod(typeof(Scene), "MoveToDCS", pick: m => m.IsGenericMethodDefinition);
            f.NeedMethod(typeof(Scene.DCSToken), "OnCompleted", [typeof(Action)]);
            f.Need("FastTravelUpdate.Teleport is a JobGroup", () => typeof(FastTravelUpdate.Teleport).BaseType?.Name == "JobGroup");

            // 4. Native task polling: no blocking wait, no await.
            var task = typeof(Keen.VRage.Library.Threading.Task<>);
            f.NeedProperty(task, "IsCompleted");
            f.NeedMethod(task, "TryGetResult");
            f.NeedMethod(typeof(ISpaceProbeSystem), "PreloadAsync", [typeof(Keen.VRage.Library.Mathematics.BoundingBoxD), typeof(Precision)]);
            f.Need("PreloadAsync returns Task<IPreloadedSpace>", () =>
                typeof(ISpaceProbeSystem).GetMethod("PreloadAsync", [typeof(Keen.VRage.Library.Mathematics.BoundingBoxD), typeof(Precision)])?.ReturnType
                    == typeof(Keen.VRage.Library.Threading.Task<IPreloadedSpace>));

            // 5. Phase 3 route clearance: swept preload, retained-space sweeps and box queries, DCS thread check.
            var box = typeof(Keen.VRage.Library.Mathematics.BoundingBoxD);
            var vector = typeof(Keen.VRage.Library.Mathematics.Vector3D);
            var filter = typeof(Keen.VRage.Core.Game.GameSystems.Queries.EntityLayerFilter);
            f.NeedMethod(typeof(ISpaceProbeSystem), "PreloadAsync", [box, vector, typeof(Precision)]);
            f.NeedMethod(typeof(IPreloadedSpace), "Query", [box, vector, filter, typeof(QueryMode), typeof(IQueryDebugListener)]);
            f.NeedMethod(typeof(IPreloadedSpace), "Query", [box, filter, typeof(QueryMode), typeof(IQueryDebugListener)]);
            f.NeedMethod(typeof(Scene), "IsCurrentThreadDCS", Type.EmptyTypes);
        });
        // Phase 2 is defined after the probe and depends on it, so it fails closed with it.
        SubspaceTransit.Declare(Probe);
    }

    // The compiler emits `ldarg.0; ldftn instance SectorsInfo::<CreateTriggers>b__N; newobj Action`
    // when a lambda captures only `this`. A closure or static lambda would move the method to another
    // type, and Delegate.Target would no longer be the SectorsInfo.
    private static bool CreateTriggersTargetsSectorsInfo(Type sectors)
    {
        var body = sectors.GetMethod("CreateTriggers", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)?.GetMethodBody();
        byte[]? il = body?.GetILAsByteArray();
        if (il == null)
            return false;
        int found = 0;
        for (int i = 1; i + 6 < il.Length; i++)
        {
            if (il[i] != 0xFE || il[i + 1] != 0x06 || il[i - 1] != 0x02 || il[i + 6] != 0x73)
                continue;
            MethodBase? target;
            try { target = sectors.Module.ResolveMethod(BitConverter.ToInt32(il, i + 2)); }
            catch (ArgumentException) { continue; }
            if (target == null || !target.Name.StartsWith("<CreateTriggers>"))
                continue;
            if (target.IsStatic || target.DeclaringType != sectors)
                return false;
            found++;
        }
        return found >= 3;
    }

    /// <summary>Phase 0 runtime check, engine thread, read-only. Logs once per server session.</summary>
    public static void Tick()
    {
        var server = Sessions.Server;
        if (server == null || ReferenceEquals(server, _probedServer))
            return;
        _probedServer = server;
        try
        {
            var scene = server.Scene;
            var teleport = scene.GetSequenceIndicesOf<FastTravelUpdate.Teleport>();
            var simulation = scene.GetSequenceIndicesOf(typeof(Keen.VRage.Core.Systems.Simulation));
            bool ok = teleport.Begin == teleport.End && teleport.End < simulation.Begin;
            Log.Write($"Phase 0 runtime check (server scene): FastTravelUpdate.Teleport index {teleport.Begin}, " +
                $"Simulation {simulation.Begin}-{simulation.End}: {(ok ? "PASS, Teleport runs before Simulation" : "FAIL, DCS relocation phase unusable")}.");
            DiagLog.Event("dcs.phase", $"teleport={teleport.Begin} simulation={simulation.Begin}-{simulation.End} ok={ok}");
        }
        catch (Exception ex)
        {
            Log.Write($"Phase 0 runtime check (server scene): FAIL, DCS relocation phase unusable: {ex.GetType().Name}: {ex.Message}");
            DiagLog.Event("dcs.phase", $"error {ex.GetType().Name}: {ex.Message}");
        }
    }
}
