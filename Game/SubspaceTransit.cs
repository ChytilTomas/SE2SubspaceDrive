using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using Keen.Game2.Simulation.GameSystems.FastTravel;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems;
using Keen.VRage.Core.Game.GameSystems.SpatialTrigger;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics.Data;
using SE2Core;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// Subspace Transit Phase 2: plugin-owned transit registry, procedural freeze filter and relocation in
/// a DCS phase of the server tick, driven by <see cref="TransitTransaction"/>.
/// <list type="bullet">
/// <item>Filter: a prefix on internal SectoredTrigger.UpdateEntity skips the native diff only when the
/// entity is a registered member, the trigger belongs to the registry's server trigger system and the
/// trigger's OnFirstEntityEntered owner is a procedural SectorsInfo (entity, volume and encounter layers
/// and their blocking twins). Members keep their origin sectors; nothing is written to any entity, no tag
/// is added, nothing is serialized. Any internal error runs the native method.</item>
/// <item>Scheduling: the Scene.Tick postfix arms at most one continuation for the next tick. Never armed from
/// inside a continuation, so the queue is never re-entered. A single grid uses the Teleport phase (before
/// Simulation). Phase 6B fix: an assembly of several grids uses the shared-motion slot inside PhysicsUpdate, after
/// the native group motion reconstruction and before any job that reads member poses into Havok
/// (<see cref="RelocationSlot"/>). Its continuation writes only if it runs on the DCS thread at exactly that slot.</item>
/// <item>Exit: unregister, then the final Teleport and zero velocity, so the native trigger diff runs once
/// (leaves the origin sectors, enters the destination). Releasing verifies that refresh.</item>
/// </list>
/// </summary>
internal static class SubspaceTransit
{
    private const string SectorsInfoName =
        "Keen.VRage.Core.Game.GameSystems.ProceduralGeneration.ProceduralGeneratorSessionComponent+SectorsInfo";

    public static Feature Transit = null!;
    public static readonly TransitTransaction Tx = new();

    // Counters (cumulative). Read by TransitDiagnostics.
    public static long Suppressed, Refreshes, Relocations, Commits, Exits, Aborts, Stale, Missed, Faults;
    public static readonly ConcurrentDictionary<DEntity, long> SuppressedBy = new();

    private sealed record Registry(object TriggerSystem, DEntity[] Members, bool Frozen);

    private static volatile Registry? _reg;
    private static Type? _sectorsInfo;
    private static object? _updated;
    private static Func<object, Delegate?>? _onFirst;
    private static Func<object, object?>? _triggerSystem;
    private static Func<object, Dictionary<DEntity, (BoundingBoxI Enter, BoundingBoxI Exit)>?>? _entityToSectors;
    private static FieldInfo? _argsField;

    // Frozen entries per (trigger, member), recorded at the first suppressed update; refresh hits after exit.
    private static readonly ConcurrentDictionary<(object Trigger, DEntity Entity), (BoundingBoxI Enter, BoundingBoxI Exit)> Frozen = new();
    private static readonly ConcurrentDictionary<(object Trigger, DEntity Entity), int> Refreshed = new();

    private static Session? _session;
    private static Session? _phaseCheckedFor;
    private static bool _phaseUsable;
    private static Session? _slotCheckedFor;
    private static int _slot = -1;              // shared-motion relocation slot (job-group index) of _slotCheckedFor; -1 unusable
    private static string? _slotWhy;
    private static FieldInfo? _currentGroup;    // Scene._currentJobGroupIndex: the runtime check of the slot continuation
    private static bool _shared;                // this transit relocates several grids: shared-motion slot, not Teleport
    private static Entity? _grid;               // anchor: the pilot's seat grid, fixed for the transit
    private static Entity[] _grids = [];        // Phase 6B: every relocated body, anchor first
    private static int _core;                   // Phase 6C: grids of the anchor's rigid group (a prefix of _grids); the rest are articulated
    private static RelativeTransform[] _offsets = [];   // each grid in the anchor frame, retained from the commit
    private static DEntity[] _members = [];
    private static WorldTransform _staged, _origin, _final;
    private static long _tick;
    private static string? _failure;
    private static bool _exitWrote;
    private static bool _faulted;
    private static readonly PhaseLatch Latch = new();   // 6D-1: a single grid moves to the shared-motion slot once the pilot is free
    private static string? _lateWhy;                    // 6D-1: why a single grid cannot use the slot (free carriage unavailable)

    public static bool Ready => Transit.On && !_faulted;
    public static bool RegistryHeld => _reg != null;
    /// <summary>Server tick counter (advanced at the start of each Scene.Tick postfix).</summary>
    public static long CurrentTick => _tick;
    /// <summary>Tick whose Teleport phase (or shared-motion slot) last wrote a staged relocation.</summary>
    public static long AppliedTick { get; private set; } = -1;
    public static TransitState State => Tx.State;
    /// <summary>6D-1 C8: tick whose relocation was held (not written) for a pending unseat; Hooks re-stages the same target.</summary>
    public static long HeldTick { get; private set; } = -1;
    /// <summary>6D-1: why free-pilot carriage is unavailable for this transit (a single grid without a usable slot); null when available.</summary>
    public static string? LateSlotWhy => _shared ? null : _lateWhy;

    /// <summary>Declared from TransitPrerequisites so it is defined after, and depends on, the Phase 0 probe.</summary>
    public static void Declare(Feature probe)
    {
        Transit = Feature.Define("Subspace transit (Phase 2)", f =>
        {
            var sectored = f.NeedType("Keen.VRage.Core.Game.GameSystems.SpatialTrigger.SectoredTrigger");
            _sectorsInfo = f.NeedType(SectorsInfoName);
            _argsField = f.NeedField(sectored, "_args");
            var onFirst = f.NeedField(typeof(SectorArgs), nameof(SectorArgs.OnFirstEntityEntered));
            var system = f.NeedField("Keen.VRage.Core.Game.GameSystems.SpatialTrigger.EntityTrigger", "_triggerSystem");
            var sectors = f.NeedField(sectored, "_entityToSectors");
            // Route refinement evidence (RouteProbe.Prove): the items a preloaded space holds, to tell which Low-precision hit came from
            // which body and whether the precise space represents it. Without it no Low-precision block could ever be cleared.
            RouteProbe.PreloadsField = f.NeedField("Keen.VRage.Core.Game.GameSystems.SpaceProbe.SpaceProbeSessionComponent+PreloadAggregator", "_preloads");
            var update = f.NeedMethod(sectored, "UpdateEntity", pick: m => m is MethodInfo mi &&
                mi.GetParameters() is [{ Name: "dEntity" }, _, { ParameterType.IsByRef: true, Name: "obb" }] &&
                mi.ReturnType.IsEnum && mi.ReturnType.GetEnumNames().Contains("Updated")) as MethodInfo;
            f.Need("transit field accessors compile", () =>
            {
                if (_argsField == null || onFirst == null || system == null || sectors == null || update == null)
                    return false;
                _onFirst = Getter<Delegate>(_argsField, onFirst);
                _triggerSystem = Getter<object>(system, null);
                _entityToSectors = Getter<Dictionary<DEntity, (BoundingBoxI, BoundingBoxI)>>(sectors, null);
                _updated = Enum.Parse(update.ReturnType, "Updated");
                return sectors.FieldType == typeof(Dictionary<DEntity, (BoundingBoxI, BoundingBoxI)>);
            });
            f.Prefix("Keen.VRage.Core.Game.GameSystems.SpatialTrigger.SectoredTrigger", "UpdateEntity",
                typeof(SubspaceTransit), nameof(FreezeFilter), pick: m => m == update);
        }, probe);
    }

    // ldarg.0; castclass Owner; [ldflda outer;] ldfld field; ret. No boxing of the SectorArgs struct.
    private static Func<object, T?> Getter<T>(FieldInfo first, FieldInfo? second) where T : class
    {
        var dm = new DynamicMethod("SubspaceTransit_" + first.Name, typeof(T), [typeof(object)], typeof(SubspaceTransit).Module, true);
        var il = dm.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Castclass, first.DeclaringType!);
        if (second != null)
        {
            il.Emit(OpCodes.Ldflda, first);
            il.Emit(OpCodes.Ldfld, second);
        }
        else
            il.Emit(OpCodes.Ldfld, first);
        il.Emit(OpCodes.Ret);
        return dm.CreateDelegate<Func<object, T?>>();
    }

    // ---------------------------------------------------------------- freeze filter (trigger job threads)

    /// <summary>True: run native. False: native skipped, membership frozen. Idle cost: one volatile read.</summary>
    private static bool FreezeFilter(object __instance, ref object __result, DEntity dEntity)
    {
        var reg = _reg;
        if (reg == null)
        {
            AssemblyCensus.Observe(__instance, dEntity);   // Phase 6A diagnostics: one volatile read when idle
            return true;
        }
        try
        {
            if (Array.IndexOf(reg.Members, dEntity) < 0 || !IsServerProcedural(__instance, reg))
                return true;
            var key = (__instance, dEntity);
            if (!reg.Frozen)
            {
                // Releasing: the native diff runs; count the refresh it performs.
                Refreshed.AddOrUpdate(key, 1, (_, n) => n + 1);
                Interlocked.Increment(ref Refreshes);
                return true;
            }
            if (!Frozen.ContainsKey(key))
                Frozen.TryAdd(key, Entry(__instance, dEntity));
            Interlocked.Increment(ref Suppressed);
            SuppressedBy.AddOrUpdate(dEntity, 1, (_, n) => n + 1);
            __result = _updated!;
            return false;
        }
        catch (Exception ex)
        {
            if (Interlocked.Increment(ref Faults) <= 5)
                Log.Write($"Transit filter error (native trigger update kept): {ex.GetType().Name}: {ex.Message}");
            return true;
        }
    }

    private static bool IsServerProcedural(object trigger, Registry reg) => IsProcedural(trigger, reg.TriggerSystem);

    /// <summary>True for a procedural-sector trigger of the given trigger system (also used by the Phase 6A census).</summary>
    internal static bool IsProcedural(object trigger, object triggerSystem) =>
        ReferenceEquals(_triggerSystem!(trigger), triggerSystem) &&
        _onFirst!(trigger)?.Target is { } owner && _sectorsInfo!.IsInstanceOfType(owner);

    private static (BoundingBoxI Enter, BoundingBoxI Exit) Entry(object trigger, DEntity entity) =>
        _entityToSectors!(trigger) is { } map && map.TryGetValue(entity, out var e) ? e : default;

    /// <summary>Offline tests only: install a registry for a trigger system without a scene.</summary>
    internal static void SetRegistryForTest(object? triggerSystem, DEntity[] members, bool frozen) =>
        _reg = triggerSystem == null ? null : new Registry(triggerSystem, members, frozen);

    // ---------------------------------------------------------------- transaction (server tick thread)

    /// <summary>
    /// Idle to Spooling for one assembly. <paramref name="grids"/>: the relocated bodies, anchor first;
    /// <paramref name="members"/>: every travelling entity for the freeze (grids, seats, pilot). Phase 6C: the first
    /// <paramref name="core"/> grids are the anchor's rigid group, the rest articulated. Returns a rejection, or null.
    /// </summary>
    public static string? Begin(Session server, Entity[] grids, DEntity[] members, int core)
    {
        if (!Transit.On)
            return "transit prerequisites unavailable";
        if (_faulted)
            return "transit disabled after an error";
        if (Tx.State != TransitState.Idle)
            return $"transit still {Tx.State.ToString().ToLowerInvariant()}";
        bool shared = grids.Length > 1;
        if (!shared && !PhaseUsable(server))
            return "DCS relocation phase unavailable";
        if (shared && SlotUsable(server) is { } why)
            return $"shared-motion relocation slot unavailable ({why})";
        if (!Tx.Begin())
            return "transit busy";
        _session = server;
        _shared = shared;
        _grid = grids[0];
        _grids = grids;
        _core = Math.Clamp(core, 1, grids.Length);
        _offsets = [];
        _members = members;
        _failure = null;
        Latch.Reset();
        HeldTick = -1;
        _lateWhy = shared ? null : SlotUsable(server) is { } late ? $"shared-motion slot unavailable ({late})" : null;
        AssemblyProbe.Begin();
        Frozen.Clear();
        Refreshed.Clear();
        SuppressedBy.Clear();
        DiagLog.Event("transit.begin", $"gen={Tx.Generation} grids={grids.Length} core={_core} phase={Phase} members={string.Join(",", _members)}", _grid.DEntity.ToString());
        return null;
    }

    /// <summary>Where this transit writes: the Teleport phase, or the shared-motion slot index.</summary>
    public static string Phase => _shared ? $"slot{_slot}" : Latch.Late ? $"teleport>slot{_slot}" : "teleport";

    // ---------------------------------------------------------------- Phase 6B shared-motion slot (option C)

    private const string Havok = "Keen.VRage.Physics.Havok.";
    private const string SharedChanges = "PhysicsUpdate+OnProcessSharedMotionChanges";
    // Reconstruction inputs that must be complete at the slot.
    private static readonly string[] SlotBefore = ["PhysicsUpdate+OnProcessMotionTypeChanges", "Constraints.HavokConstraintManager+OnUpdateSharedMotionConstraints"];
    // Everything that reads member poses or mass into Havok, migrates clusters, applies impulses or steps.
    private static readonly string[] SlotAfter =
    [
        "PhysicsUpdate+OnCollectMutatedBodies", "PhysicsUpdate+OnUpdateStaticBodyClusters", "PhysicsUpdate+OnUpdateBodyClusters",
        "PhysicsUpdate+OnCollectDataForBodies", "PhysicsUpdate+OnCollectMassProperties", "PhysicsUpdate+OnCollectChangesForDynamicBodies",
        "PhysicsUpdate+OnCollectDataForDynamicBodies", "PhysicsUpdate+OnApplyDataForSharedMotionDynamicBodies",
        "PhysicsUpdate+OnApplySharedMotionImpulses", "PhysicsUpdate+OnStep",
    ];
    // The native jobs the slot is placed around, and the job group each must be bound to.
    private static readonly (string Type, string Method, string Group)[] SlotJobs =
    [
        ("MotionSharing.MultiEntitySharedMotionSessionComponent", "ProcessSharedMotionTypeChanges", SharedChanges),
        ("WorldManager.HavokLargeWorldManager", "UpdateMovingBodyClusters", "PhysicsUpdate+OnUpdateBodyClusters"),
        ("MotionSharing.MultiEntitySharedMotionSessionComponent", "CollectMassPropertiesForSharedMotion", "PhysicsUpdate+OnCollectMassProperties"),
        ("MotionSharing.MultiEntitySharedMotionSessionComponent", "CollectWorldTransformChangeForSharedMotion", "PhysicsUpdate+OnCollectDataForDynamicBodies"),
        ("MotionSharing.MultiEntitySharedMotionSessionComponent", "ApplyDataForSharedMotionDynamicBodies", "PhysicsUpdate+OnApplyDataForSharedMotionDynamicBodies"),
    ];

    private static Type HavokType(string name) =>
        typeof(Keen.VRage.Physics.IPhysics).Assembly.GetType(Havok + name, throwOnError: true)!;

    /// <summary>Scene-independent prerequisites: job-group types, job bindings, the scheduler field. Null when met.</summary>
    internal static string? SlotBindings()
    {
        try
        {
            foreach (var (type, method, group) in SlotJobs)
            {
                var g = HavokType(group);
                var t = HavokType(type);
                if (!t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance)
                        .Any(m => m.Name == method && m.IsDefined(g, inherit: false)))
                    return $"{type}.{method} is not a {group} job";
            }
            foreach (var name in SlotBefore.Concat(SlotAfter))
                HavokType(name);
            _currentGroup = typeof(Scene).GetField("_currentJobGroupIndex", BindingFlags.NonPublic | BindingFlags.Instance);
            return _currentGroup?.FieldType == typeof(int) ? null : "Scene._currentJobGroupIndex not readable";
        }
        catch (Exception ex) { return $"{ex.GetType().Name}: {ex.Message}"; }
    }

    private static string? SlotUsable(Session server)
    {
        if (ReferenceEquals(_slotCheckedFor, server))
            return _slotWhy;
        _slotCheckedFor = server;
        _slot = -1;
        string name = "";
        try
        {
            _slotWhy = SlotBindings();
            if (_slotWhy == null)
            {
                var scene = server.Scene;
                var names = typeof(Scene).GetField("_jobGroupNames", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(scene) as string[];
                if (names == null)
                    _slotWhy = "Scene._jobGroupNames not readable";
                else
                {
                    (_slot, _slotWhy) = RelocationSlot.Choose(scene.GetSequenceIndicesOf(HavokType(SharedChanges)).End,
                        SlotBefore.Select(n => (n, scene.GetSequenceIndicesOf(HavokType(n)).End)),
                        SlotAfter.Select(n => (n, scene.GetSequenceIndicesOf(HavokType(n)).Begin)), names.Length);
                    if (_slot >= 0)
                        name = names[_slot];
                }
            }
        }
        catch (Exception ex) { _slotWhy = $"{ex.GetType().Name}: {ex.Message}"; }
        if (_slotWhy != null)
            _slot = -1;
        DiagLog.Event("transit.slot", $"usable={_slotWhy == null} slot={_slot} group={name} reason={_slotWhy ?? "none"}");
        Log.Write(_slotWhy == null
            ? $"Subspace transit: shared-motion relocation slot {_slot} (before {name}, after {SharedChanges})."
            : $"Subspace transit: shared-motion relocation slot unavailable ({_slotWhy}). Multi-grid warp refused.");
        return _slotWhy;
    }

    private static bool PhaseUsable(Session server)
    {
        if (ReferenceEquals(_phaseCheckedFor, server))
            return _phaseUsable;
        _phaseCheckedFor = server;
        try
        {
            var teleport = server.Scene.GetSequenceIndicesOf<FastTravelUpdate.Teleport>();
            var simulation = server.Scene.GetSequenceIndicesOf(typeof(Keen.VRage.Core.Systems.Simulation));
            _phaseUsable = teleport.Begin == teleport.End && teleport.End < simulation.Begin;
        }
        catch (Exception) { _phaseUsable = false; }
        if (!_phaseUsable)
            Log.Write("Subspace transit: FastTravelUpdate.Teleport is not before Simulation in this server scene. Warp refused.");
        return _phaseUsable;
    }

    /// <summary>Transit only. The next Teleport phase (or shared-motion slot) writes this transform once.</summary>
    public static bool Stage(in WorldTransform target)
    {
        if (!Tx.Stage())
            return false;
        _staged = target;
        return true;
    }

    /// <summary>Ends the transit. True if an exit write (final transform, zero velocity) is scheduled.</summary>
    public static bool Exit(string reason)
    {
        var before = Tx.State;
        bool scheduled = Tx.RequestExit(reason);
        if (before != Tx.State)
            DiagLog.Event("transit.exit-request", $"gen={Tx.Generation} from={before} reason={reason}");
        return scheduled;
    }

    /// <summary>A failure found outside Hooks (missed phase, lost entity, fault). Taken once.</summary>
    public static string? TakeFailure() => Interlocked.Exchange(ref _failure, null);

    /// <summary>Start of the Scene.Tick postfix of the server scene.</summary>
    public static void BeginTick(Session server)
    {
        _tick++;
        if (Tx.Missed(_tick))
        {
            Missed++;
            DiagLog.Violation("transit-invariant", $"armed {Tx.State} continuation did not run in tick {_tick}");
            Abort("DCS relocation phase did not run", writes: true);
        }
    }

    /// <summary>End of the Scene.Tick postfix: verify releases, watch for leaks, arm the next phase.</summary>
    public static void EndTick(Session server, bool runActive)
    {
        if (!ReferenceEquals(server, _session) && Tx.State != TransitState.Idle)
            Abort("server session changed", writes: false);

        if (Tx.State == TransitState.Releasing && Tx.ReleaseTick(AllRefreshed()))
            Verify();

        if (Tx.Registered && !runActive && Tx.State != TransitState.Exiting)
        {
            DiagLog.Violation("transit-invariant", $"registry held in {Tx.State} without a warp run");
            Abort("registry leak", writes: true);
        }
        if (Tx.State == TransitState.Idle && _reg != null)
        {
            DiagLog.Violation("transit-invariant", "registry not empty in Idle");
            _reg = null;
        }

        long token = Tx.Arm(_tick);
        if (token == 0)
            return;
        long generation = Tx.Generation;
        // Every step of a shared-motion transit (commit, relocations, exit) runs at the slot; a single grid keeps the Teleport phase
        // until its pilot is free (6D-1), then latches the slot for the rest of the transit (one run per tick: no duplicate, no skip).
        bool wasLate = Latch.Late;
        bool late = !_shared && _lateWhy == null && Latch.Choose(false, FreePilot.NeedsSlot);
        if (late && !wasLate)
            FreePilot.MarkLatched();
        int slot = _shared || late ? _slot : -1;
        try
        {
            if (slot < 0)
                server.Scene.MoveToDCS<FastTravelUpdate.Teleport>().OnCompleted(() => Continue(server, generation, token, -1));
            else if (ReferenceEquals(_slotCheckedFor, server))
                new Scene.DCSToken(server.Scene, slot).OnCompleted(() => Continue(server, generation, token, slot));
            else
                throw new InvalidOperationException("shared-motion slot not resolved for this scene");
        }
        catch (Exception ex)
        {
            Log.Write($"Subspace transit: could not arm the {Phase} phase: {ex.Message}");
            Abort($"could not arm the {Phase} phase", writes: true);
        }
    }

    /// <summary>
    /// Idempotent cleanup from any state. Clears the registry; with <paramref name="writes"/> and a live
    /// scene also zeroes the ship's velocity. Never moves the ship.
    /// </summary>
    public static void Abort(string reason, bool writes)
    {
        bool hadRegistry = _reg != null;
        var state = Tx.State;
        Tx.Abort(reason);
        _reg = null;
        if (state == TransitState.Idle && !hadRegistry)
            return;
        Aborts++;
        if (writes && _session is { IsUnloading: false } s)
        {
            // Phase 6C: the core stops; articulated grids keep their motion relative to it (all stop if any member is gone).
            RigidBodyData[] hold = new RigidBodyData[_grids.Length];
            try
            {
                if (_grids.All(s.IsEntityInScene))
                    hold = HoldMotion(_grids, _core, Quaternion.Identity);
            }
            catch (Exception ex) { Log.Write($"Subspace transit: emergency stop read failed: {ex.Message}"); }
            for (int i = 0; i < _grids.Length; i++)
            {
                try
                {
                    if (s.IsEntityInScene(_grids[i]) && _grids[i].Data.Has<RigidBodyData>())
                        _grids[i].Data.Set(hold[i]);
                }
                catch (Exception ex) { Log.Write($"Subspace transit: emergency stop write failed: {ex.Message}"); }
            }
        }
        if (state is not (TransitState.Idle or TransitState.Releasing))
            _failure ??= reason;
        FreePilot.End($"abort: {reason}");
        DiagLog.Event("transit.abort", $"gen={Tx.Generation} from={state} reason={reason} writes={writes}");
        Log.Write($"Subspace transit aborted in {state}: {reason}. Registry cleared.");
    }

    // ---------------------------------------------------------------- Teleport phase or shared-motion slot (inside Scene.Tick)

    /// <param name="slot">The shared-motion slot this continuation was armed for; -1 for the Teleport phase.</param>
    private static void Continue(Session server, long generation, long token, int slot)
    {
        try
        {
            long tick = _tick + 1;
            bool staged = Tx.StagedMove;
            if (generation != Tx.Generation || !ReferenceEquals(server, _session) || server.IsUnloading)
            {
                Stale++;
                return;
            }
            // Phase 6B: a slot continuation writes only on the DCS thread at exactly its job group (not from a flush).
            if (slot >= 0 && !(server.Scene.IsCurrentThreadDCS() && _currentGroup?.GetValue(server.Scene) is int current && current == slot))
            {
                _faulted = true;
                DiagLog.Violation("transit-invariant", $"shared-motion continuation for slot {slot} ran at job group " +
                    $"{_currentGroup?.GetValue(server.Scene) ?? "unknown"} (DCS thread {server.Scene.IsCurrentThreadDCS()}); nothing written, warp disabled for this launch");
                Abort("shared-motion relocation slot not verified", writes: false);
                return;
            }
            switch (Tx.Run(token, tick))
            {
                case TransitStep.Commit:
                    DoCommit(server);
                    break;
                case TransitStep.Relocate:
                    // 6D-1: C6, C7 and C8 before any write. A hold leaves the ship where a pending unseat's stored seat pose is
                    // valid (Hooks re-stages the same target); an exit request moves nothing more (the exit keeps the current pose).
                    var (step, why) = FreePilot.BeforeWrite(server, slot >= 0);
                    if (step == SeatStep.Hold)
                    {
                        HeldTick = tick;
                        break;
                    }
                    if (step == SeatStep.StopShort)
                    {
                        _failure ??= why;
                        break;
                    }
                    DoRelocate(server, slot >= 0);
                    AppliedTick = tick;
                    break;
                case TransitStep.Exit:
                    DoExit(server, staged && FreePilot.ExitMayMove(server), slot >= 0);
                    break;
                default:
                    Stale++;
                    break;
            }
        }
        catch (Exception ex)
        {
            // Never let an exception out of Scene.Tick: stop, clear, and refuse further warps this launch.
            _faulted = true;
            Log.Write($"Subspace transit continuation failed: {ex}");
            Abort("transit continuation error", writes: true);
        }
    }

    /// <summary>6.5-7: the grid belongs to the anchor's rigid group (carried by offset, never articulated).</summary>
    internal static bool InCore(DEntity grid)
    {
        for (int i = 0; i < _core && i < _grids.Length; i++)
            if (_grids[i].DEntity == grid)
                return true;
        return false;
    }

    // Phase 6B: every relocated member must be present; a partial assembly is never moved.
    private static bool GridInScene(Session server) => _grids.Length > 0 && _grids.All(server.IsEntityInScene);

    /// <summary>
    /// Phase 6B: one write for every member, in this continuation. Anchor exactly as staged, its rigid group by retained
    /// offset, at rest. Phase 6C: articulated grids at their live pose relative to the live anchor, with their motion
    /// relative to the anchor's rigid motion (turned with the anchor's correction): joints keep moving, never zeroed.
    /// </summary>
    private static void WriteAll(in WorldTransform anchor, bool slot)
    {
        if (_offsets.Length != _grids.Length)   // exit before the commit ran: keep the members where they are now
            Capture(_grid!.Data.GetWorldTransform());
        var live = _grid!.Data.GetWorldTransform();
        var hold = HoldMotion(_grids, _core, anchor.Orientation * Quaternion.Inverse(live.Orientation));   // read before any write
        for (int i = 0; i < _grids.Length; i++)
        {
            var data = _grids[i].Data;
            data.Teleport(i == 0 ? anchor : i < _core ? _offsets[i] * anchor : ShipAssembly.PoseAt(data.GetWorldTransform(), live, anchor));
            if (data.Has<RigidBodyData>())
                data.Set(hold[i]);
        }
        // 6D-1: the free pilot with the same map, in this continuation (the slot only); a failure ends the transit next postfix.
        if (_session != null && FreePilot.Carry(_session, live, anchor, _grid, _tick + 1, slot) is { } failure)
            _failure ??= failure;
    }

    /// <summary>
    /// Phase 6C: the velocity each grid keeps through a write: zero for the first <paramref name="core"/> grids, and for
    /// the others their linear and angular velocity relative to the anchor's rigid motion, turned by <paramref name="turn"/>.
    /// All zero when the anchor has no body.
    /// </summary>
    // shortcut: member centres of mass, not group centres (a shared-motion member reports its group's velocity); the
    // error is the anchor's own spin times the offset, under 1e-3 m/s at rest-level spin. Upgrade if I4 shows it.
    internal static RigidBodyData[] HoldMotion(Entity[] grids, int core, Quaternion turn)
    {
        var result = new RigidBodyData[grids.Length];
        if (core >= grids.Length || !grids[0].Data.TryGet<RigidBodyData>(out var a))
            return result;
        var origin = CenterOfMass(grids[0]);
        for (int i = core; i < grids.Length; i++)
        {
            if (!grids[i].Data.TryGet<RigidBodyData>(out var m))
                continue;
            var r = CenterOfMass(grids[i]) - origin;
            var v = (Vector3D)m.LinearVelocity - a.LinearVelocity - Vector3D.Cross((Vector3D)a.AngularVelocity, r);
            result[i] = new RigidBodyData(Vector3.Transform((Vector3)v, turn), Vector3.Transform(m.AngularVelocity - a.AngularVelocity, turn));
        }
        return result;
    }

    private static Vector3D CenterOfMass(Entity grid) =>
        WorldTransform.Transform(grid.Data.TryGet<RigidBodyMassProperties>(out var mp) ? (Vector3D)mp.CenterOfMass : Vector3D.Zero, grid.Data.GetWorldTransform());

    private static void Capture(WorldTransform anchor) =>
        _offsets = [.. _grids.Select(g => (RelativeTransform)WorldTransform.GetRelativeTransform(g.Data.GetWorldTransform(), anchor))];

    /// <summary>Retained member offsets (anchor frame) from the commit; empty before it.</summary>
    public static RelativeTransform[] Offsets => _offsets;

    private static void DoCommit(Session server)
    {
        if (!GridInScene(server) || server.SessionComponents.TryGet<SpatialTriggerSystemSessionComponent>() is not { } triggers)
        {
            Abort("ship or trigger system gone before commit", writes: false);
            return;
        }
        _origin = _final = _grid!.Data.GetWorldTransform();
        Capture(_origin);
        // 6.5-8: the rigid group's velocity is zeroed here, one tick before the first relocation. Motion sharing turns a
        // velocity write into one impulse on the group motion, and Havok's packed inverse mass leaves about 0.1-0.4 % of the
        // old speed (0.24 m/s at 125 m/s). This tick flies natively, nearly at rest; the handover write then cancels the
        // remainder to well under I4 (0.2 % of 0.24 m/s). Articulated members keep their motion relative to the anchor.
        var hold = HoldMotion(_grids, _core, Quaternion.Identity);
        for (int i = 0; i < _grids.Length; i++)
            if (_grids[i].Data.Has<RigidBodyData>())
                _grids[i].Data.Set(hold[i]);
        (_artMax, _artSum, _artCount) = (0, 0, 0);
        _reg = new Registry(triggers, _members, Frozen: true);
        Tx.Committed();
        Commits++;
        DiagLog.Event("transit.commit", $"gen={Tx.Generation} registered={string.Join(",", _members)}", _members[0].ToString());
        Log.Write($"Subspace transit committed: registered {string.Join(", ", _members)} (generation {Tx.Generation}).");
    }

    private static void DoRelocate(Session server, bool slot)
    {
        if (!GridInScene(server))
        {
            Abort("ship left the scene during transit", writes: false);
            return;
        }
        bool sample = AssemblyProbe.WantRelocation(_tick + 1);   // Phase 6B diagnostics: bounded, read-only
        if (sample)
            AssemblyProbe.Sample("pre", _grids[.._core], _offsets, _staged, server.IsEntityInScene, $"reloc={Tx.Relocations} tick={_tick + 1}");
        MeasureArticulated();
        WriteAll(_staged, slot);
        if (sample)
            AssemblyProbe.Sample("post", _grids[.._core], _offsets, _staged, server.IsEntityInScene, $"reloc={Tx.Relocations} tick={_tick + 1}");
        _final = _staged;
        Relocations++;
    }

    // 6D-2/3 measurement only: before each write, how far every articulated grid sits from its commit offset to the live
    // anchor. WriteAll keeps an articulated grid's live relative pose, so a physics lag after a teleport would be carried
    // forward; the joint check alone would not show it. Logged on transit.exit as articulatedLag.
    private static double _artMax, _artSum;
    private static int _artCount;

    private static void MeasureArticulated()
    {
        if (_offsets.Length != _grids.Length || _core >= _grids.Length)
            return;
        var live = _grid!.Data.GetWorldTransform();
        for (int i = _core; i < _grids.Length; i++)
        {
            double d = Vector3D.Distance((_offsets[i] * live).Position, _grids[i].Data.GetWorldTransform().Position);
            _artMax = Math.Max(_artMax, d);
            _artSum += d;
            _artCount++;
        }
    }

    private static void DoExit(Session server, bool staged, bool slot)
    {
        var reg = _reg;
        bool present = GridInScene(server);
        int changed = 0;
        // A removed entity loses its entries natively (RemoveEntityFromTriggers): only check a ship still present.
        if (present)
            foreach (var (key, origin) in Frozen)
                if (Entry(key.Trigger, key.Entity) != origin)
                    changed++;
        // Unregister first: the final write below is the one the native trigger diff sees.
        _reg = reg == null ? null : reg with { Frozen = false };
        bool wrote = false;
        if (present)
        {
            var final = staged ? _staged : _grid!.Data.GetWorldTransform();
            AssemblyProbe.Sample("exit-pre", _grids[.._core], _offsets, final, server.IsEntityInScene, $"tick={_tick + 1} staged={staged}");
            WriteAll(final, slot);
            AssemblyProbe.Sample("exit-post", _grids[.._core], _offsets, final, server.IsEntityInScene, $"tick={_tick + 1} staged={staged}");
            AssemblyProbe.Tail(_grids[.._core], _offsets, final);
            _final = final;
            wrote = true;
            if (staged)
                Relocations++;
        }
        _exitWrote = wrote;
        Tx.Exited();
        FreePilot.End(Tx.Reason ?? "exit");
        Exits++;
        if (changed > 0)
            DiagLog.Violation("transit-invariant", $"{changed} frozen trigger entries changed during transit");
        DiagLog.Event("transit.exit", string.Create(CultureInfo.InvariantCulture,
            $"gen={Tx.Generation} reason={Tx.Reason} finalWrite={wrote} stagedFinal={staged} displacement={(_final.Position - _origin.Position).Length():F1} " +
            $"frozenEntries={Frozen.Count} frozenChanged={changed} suppressed=[{SuppressedSummary()}] relocations={Tx.Relocations} " +
            $"articulatedLag={_artMax:F3}/{(_artCount == 0 ? 0 : _artSum / _artCount):F3}/{_artCount}"), _members[0].ToString());
        (_artMax, _artSum, _artCount) = (0, 0, 0);
    }

    // ---------------------------------------------------------------- release verification (postfix)

    private static bool AllRefreshed() => Frozen.Keys.All(Refreshed.ContainsKey);

    private static void Verify()
    {
        double moved = (_final.Position - _origin.Position).Length();
        int total = Frozen.Count, refreshed = 0, expectRelease = 0, released = 0;
        foreach (var (key, origin) in Frozen)
        {
            if (Refreshed.ContainsKey(key))
                refreshed++;
            var now = Entry(key.Trigger, key.Entity);
            double size = SectorSize(key.Trigger);
            if (size > 0 && FarApart(origin.Enter, _origin.Position, _final.Position, size))
            {
                expectRelease++;
                if (now.Enter.IsEmptyOrInvalid() || !now.Enter.Intersects(in origin.Enter))
                    released++;
            }
        }
        // An unchanged final transform needs no refresh: the frozen origin entries are already correct.
        // A ship that left the scene was cleaned natively; there is nothing to verify.
        bool ok = !_exitWrote || ((moved < 0.001 || refreshed == total) && released == expectRelease);
        string detail = string.Create(CultureInfo.InvariantCulture,
            $"gen={Tx.Generation} ok={ok} shipPresent={_exitWrote} moved={moved:F1} entries={total} refreshed={refreshed} expectOriginRelease={expectRelease} released={released} ticks={Tx.ReleasingFor}");
        DiagLog.Event("transit.verify", detail, _members.Length > 0 ? _members[0].ToString() : "");
        Log.Write($"Subspace transit released: {detail}.");
        if (!ok)
            DiagLog.Violation("transit-invariant", "release verification failed: " + detail);
        _reg = null;
        Tx.Released();
    }

    // The origin range spans (Max-Min+1) sectors per axis; a move longer than that plus one sector on any
    // axis cannot overlap it again.
    private static bool FarApart(in BoundingBoxI origin, Vector3D from, Vector3D to, double size)
    {
        if (origin.IsEmptyOrInvalid())
            return false;
        var d = to - from;
        return Math.Abs(d.X) > (origin.Max.X - origin.Min.X + 2) * size ||
            Math.Abs(d.Y) > (origin.Max.Y - origin.Min.Y + 2) * size ||
            Math.Abs(d.Z) > (origin.Max.Z - origin.Min.Z + 2) * size;
    }

    private static double SectorSize(object trigger)
    {
        try { return _argsField?.GetValue(trigger) is SectorArgs args ? args.SectorSize : 0; }
        catch (Exception) { return 0; }
    }

    public static string SuppressedSummary() => string.Join(",", SuppressedBy.Select(kv => $"{kv.Key}={kv.Value}"));

    /// <summary>One line for tick.stat.</summary>
    public static string Stat() =>
        $"state={Tx.State} gen={Tx.Generation} suppressed={Suppressed} refreshes={Refreshes} relocations={Relocations} " +
        $"commits={Commits} exits={Exits} aborts={Aborts} stale={Stale} missed={Missed} faults={Faults}";
}
