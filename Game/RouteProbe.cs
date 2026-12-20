using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.Queries;
using Keen.VRage.Core.Game.GameSystems.SpaceProbe;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Physics;
using Keen.VRage.Voxels.Components;
using SE2Core;
using PreloadTask = Keen.VRage.Library.Threading.Task<Keen.VRage.Core.Game.GameSystems.SpaceProbe.IPreloadedSpace>;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// Subspace Transit Phase 3: native rolling route clearance (decisions in <see cref="RouteClearance"/>).
/// <list type="bullet">
/// <item>Each segment is one <c>ISpaceProbeSystem.PreloadAsync(box, vector, Low)</c> along the route. The
/// returned <c>IPreloadedSpace</c> is retained, re-swept live every 0.1 s and disposed once the ship has
/// passed it, or when the transit has fully released.</item>
/// <item>The swept box is the conservative assembly AABB (grid collider at the locked orientation plus the
/// pilot, inflated) translated along the heading. Native sweeps cannot exclude entities, so every sweep
/// starts at least the self-exclusion offset ahead of the ship, checked against the ship's current bounds;
/// once per transit a positive control (the probe must see the ship itself) proves the probe is not blind.</item>
/// <item>Planet exclusion is applied per segment before any preload.</item>
/// <item>Ownership: tasks are polled, never awaited, and consumed exactly once. A task still pending when its
/// segment fails or the transit ends becomes an orphan: polled until it completes, then its space is disposed
/// without being queried. Nothing from an earlier transit is ever consulted again.</item>
/// <item>Everything runs in the server Scene.Tick postfix: on the thread that ticks the scene, after Tick returned,
/// when no scene job runs (the same context as the existing physics sweep). Whether the scene also registers
/// this thread as a DCS thread is logged at start (route.start dcsThread=), not required.</item>
/// </list>
/// </summary>
internal static class RouteProbe
{
    private const double LateralMargin = 5;      // m added on every side of the assembly bounds
    private const double PilotHalfExtent = 1.5;  // m around the pilot's reference position

    private sealed class Native(PreloadTask task)
    {
        public readonly PreloadTask Task = task;
        public IPreloadedSpace? Space;
        public bool Consumed;   // TryGetResult was called or the task was handed to the orphan list
        public Native? Precise; // High-precision preload of the same segment, requested after a Low hit
        public double PreciseAt;
        public bool PreciseFailed;
        public double RetryAt;  // earliest time of the next refinement attempt
        public int Attempts;
        // Low-precision items that hit this segment's corridor and have no evidence in the precise space; null: no evidence at all.
        // A voxel body among them carries the check of its own voxel data (Rock confirms, Clear clears that body only).
        public List<(IPreloaded Item, string What, VoxelCheck? Voxel)>? Unproven;
        // Voxel data checks of this segment, per body; kept across refinement retries, released with the segment.
        public readonly Dictionary<VoxelStorageComponentBase, VoxelCheck> Voxels = new(ReferenceEqualityComparer.Instance);
    }

    private static readonly List<VoxelCheck> VoxelOrphans = [];   // released while their worker still reads
    public static long VoxelChecks, VoxelRock, VoxelClear, VoxelUnknown;

    /// <summary>The space probe's preloaded-items list (<c>PreloadAggregator._preloads</c>), declared by the transit feature.</summary>
    internal static FieldInfo? PreloadsField;

    private static RouteClearance? _route;
    private static Session? _session;
    private static ISpaceProbeSystem? _probe;
    private static Vector3D _origin, _dir;
    private static BoundingBoxD _box0;          // inflated assembly AABB at route distance 0
    private static Vector3D _offsetFromGrid;    // box0 centre relative to the grid position at the origin
    private static bool _selfChecked;
    private static int _transit;
    private static readonly List<(Session Session, PreloadTask Task, double Since)> Orphans = [];
    private static RouteSegment? _arrival;      // Phase 4B destination preload, owned like a route segment
    private static double _near;                // route distance where sweeps may start this tick (progress + self-exclusion offset)

    // Counters (cumulative). Read by TransitDiagnostics.
    public static long Transits, Requests, Loads, Failures, Exclusions, Disposed, Orphaned, OrphansDisposed, Abandoned,
        Sweeps, Blocks, Brakes, Stops, SelfChecks;
    public static double MaxLatency, SumLatency, MaxQueryMs, SumQueryMs;
    public static long QueryTicks, Arrivals, ArrivalLoads, ArrivalFailures, Refines, RefineLoads, RefineFailures;
    // Phase 6.5-7, per leg (reset by the endurance monitor): the most segments held, the least corridor beyond the
    // braking distance plus margin while cruising (m; NaN before the first cruise tick), and the slowest preload.
    public static int LegMaxSegments;
    public static double LegMinSlack = double.NaN, LegMaxLatency;
    public static void ResetLeg() => (LegMaxSegments, LegMinSlack, LegMaxLatency) = (0, double.NaN, 0);

    public static RouteClearance? Route => _route;
    public static ArrivalGate? Arrival { get; private set; }
    public static int PendingOrphans => Orphans.Count;
    public static int Held => (_route?.Segments.Sum(s => s.Native is Native n ? Spaces(n) : 0) ?? 0) +
        (_arrival?.Native is Native { Space: not null } ? 1 : 0);

    private static int Spaces(Native n) => (n.Space != null ? 1 : 0) + (n.Precise?.Space != null ? 1 : 0);

    /// <summary>
    /// Phase 4B: preload the exit region at High precision, as FastTravel does for its destination. The box is the
    /// assembly box at <paramref name="target"/>, inflated over the final approach. Replaces any earlier one.
    /// </summary>
    public static ArrivalGate? StartArrival(double target, double now)
    {
        if (_route is not { } route || _probe == null)
            return null;
        DropArrival(now);
        var gate = new ArrivalGate(target, target - route.Offset, now);
        var segment = new RouteSegment(-1, target, target, now);
        var box = Shift(_box0, _dir * target);
        box.Inflate(route.Offset + ArrivalGate.Inflation);
        try
        {
            segment.Native = new Native(_probe.PreloadAsync(box, Precision.High));
            Arrivals++;
        }
        catch (Exception ex)
        {
            gate.Fail($"destination preload request failed: {ex.GetType().Name}");
            ArrivalFailures++;
        }
        _arrival = segment;
        Arrival = gate;
        DiagLog.Event("arrival.start", Inv($"transit={_transit} target={target:F1} approach={gate.Approach:F1} failure={gate.Failure ?? "none"}"));
        return gate;
    }

    private static void PollArrival(double now)
    {
        if (_arrival is not { Native: Native { Consumed: false } n } || Arrival is not { } gate || !n.Task.IsCompleted)
            return;
        n.Consumed = true;
        try
        {
            if (!n.Task.TryGetResult(out var space) || space == null)
                throw new InvalidOperationException("completed preload returned no space");
            n.Space = space;
            gate.LoadedAt = now;
            ArrivalLoads++;
            DiagLog.Event("arrival.load", Inv($"transit={_transit} latency={(now - gate.RequestedAt) * 1000:F0}ms"));
            if (AutotestDriver.Faults is { } faults && faults.DestinationPreloadFails(faults.Gate(gate)))
            {
                gate.Fail("injected destination preload failure");   // the space stays held and is disposed as usual
                DiagLog.Event("arrival.fail", Inv($"transit={_transit} reason=injected"));
            }
        }
        catch (Exception ex)
        {
            gate.Fail($"destination preload failed: {ex.GetType().Name}");
            ArrivalFailures++;
            DiagLog.Event("arrival.fail", Inv($"transit={_transit} reason={ex.GetType().Name}: {ex.Message}"));
        }
    }

    private static void DropArrival(double now)
    {
        if (_arrival is { } old)
            DisposeAll([old], now);
        _arrival = null;
        Arrival = null;
    }

    /// <summary>
    /// Spool: set up the corridor for one transit. Returns a rejection, or null. Phase 6C: <paramref name="reach"/>, the
    /// articulated parts' reach spheres, widens the corridor to every pose their joints can take.
    /// </summary>
    public static string? Start(Session server, IPhysics physics, Entity[] grids, Entity character, in WorldTransform origin, Vector3D direction,
        IReadOnlyList<Reach> reach)
    {
        Release("new transit");
        if (server.TryGet<ISpaceProbeSystem>() is not { } probe)
            return "space probe unavailable";
        if (AssemblyBox(physics, grids, character, origin, reach) is not { } box)
            return "assembly bounds unavailable";

        var size = box.Max - box.Min;
        double offset = RouteClearance.SelfExclusionOffset(size.X, size.Y, size.Z, direction.X, direction.Y, direction.Z);
        if (!double.IsFinite(offset) || offset <= 0 || !Disjoint(box, Shift(box, direction * offset)))
            return "route probe self-exclusion check failed";

        _probe = probe;
        _session = server;
        _origin = origin.Position;
        _dir = direction;
        _box0 = box;
        _offsetFromGrid = box.Center - origin.Position;
        _selfChecked = false;
        _transit++;
        _route = new RouteClearance(offset, RouteClearance.BaseMargin + offset);
        Transits++;
        DiagLog.Event("route.start", string.Create(CultureInfo.InvariantCulture,
            $"transit={_transit} offset={offset:F1} margin={_route.Margin:F1} box={size.X:F1}x{size.Y:F1}x{size.Z:F1} dcsThread={server.Scene.IsCurrentThreadDCS()} grids={grids.Length}"), grids[0].DEntity.ToString());
        return null;
    }

    // Phase 6B: every member grid's collider box at its own pose (anchor first, at the route origin).
    private static BoundingBoxD? AssemblyBox(IPhysics physics, Entity[] grids, Entity character, in WorldTransform origin, IReadOnlyList<Reach> reach)
    {
        var anchorNow = grids[0].Data.GetWorldTransform();
        var box = BoundingBoxD.CreateInvalid();
        foreach (var grid in grids)
        {
            var pose = ShipAssembly.PoseAt(grid.Data.GetWorldTransform(), anchorNow, origin);
            BoundingBoxD hull = physics.GetBodyCollider(grid.DEntity).GetBoundingBox(pose.Orientation);
            hull.Translate(pose.Position);
            box.Include(hull);
            // Union with the native world AABB, in case the collider frame is not the grid origin.
            if (BoundingBoxData.TryGetWorldAABB(grid.Data) is { } world)
                box.Include(world);
        }
        foreach (var r in reach)
        {
            var c = WorldTransform.Transform(WorldTransform.TransformInv(new Vector3D(r.Center[0], r.Center[1], r.Center[2]), anchorNow), in origin);
            box.Include(new BoundingBoxD(c - new Vector3D(r.Radius), c + new Vector3D(r.Radius)));
        }
        var pilot = character.Data.GetWorldTransform().Position;
        box.Include(new BoundingBoxD(pilot - PilotHalfExtent, pilot + PilotHalfExtent));
        box.Inflate(LateralMargin);
        var size = box.Max - box.Min;
        return double.IsFinite(size.X + size.Y + size.Z) && size.X > 0 && size.Y > 0 && size.Z > 0 ? box : null;
    }

    private static BoundingBoxD Shift(BoundingBoxD box, Vector3D by)
    {
        box.Translate(by);
        return box;
    }

    private static bool Disjoint(in BoundingBoxD a, in BoundingBoxD b) =>
        RouteClearance.Disjoint((a.Min.X, a.Min.Y, a.Min.Z), (a.Max.X, a.Max.Y, a.Max.Z), (b.Min.X, b.Min.Y, b.Min.Z), (b.Max.X, b.Max.Y, b.Max.Z));

    /// <summary>
    /// Once per server tick while a warp run is active, before planning the step. <paramref name="rejection"/> is
    /// the planetary check. Polls, extends and re-sweeps the corridor. <paramref name="offset"/> is the route distance at which the
    /// profile <paramref name="motion"/> starts (Phase 4A handover); the result is in route distances.
    /// </summary>
    public static double Update(Session server, Vector3D gridPosition, double offset, in WarpMotion motion, double levelSpeed,
        double decelerationSeconds, double now, Func<Vector3D, Vector3D, string?> rejection)
    {
        if (_route is not { } route || !ReferenceEquals(server, _session))
            return 0;
        double s = offset + motion.Distance;
        _near = s + route.Offset;
        PollArrival(now);

        var faults = AutotestDriver.Faults;     // Phase 5 fault injection; null outside an autotest case
        foreach (var segment in route.Segments)
            if (segment is { State: SegmentState.Requested, Native: Native { Consumed: false } n } && n.Task.IsCompleted &&
                faults?.ProbeDelayed(now) != true)
                Take(segment, n, now, faults?.FailSegment(segment.Id) == true);

        foreach (var segment in route.Expire(now))
            Orphan(segment, now, "preload timed out");

        double cap = Math.Max(motion.Speed, levelSpeed);
        foreach (var segment in route.Extend(route.Want(s, cap, decelerationSeconds), offset + RouteClearance.RouteEnd(motion) + route.Margin, now))
        {
            var why = rejection(_origin + _dir * segment.Start, _origin + _dir * segment.End);
            if (why != null)
            {
                RouteClearance.Exclude(segment, why);
                Exclusions++;
                DiagLog.Event("route.exclude", Inv($"transit={_transit} seg={segment.Id} start={segment.Start:F0} reason={why}"));
                continue;
            }
            Request(segment);
        }

        // The ship's own bounds now; the box0 shift is the commanded position, this is the observed one.
        var current = Shift(_box0, gridPosition + _offsetFromGrid - _box0.Center);
        if (!_selfChecked && route.Segments.FirstOrDefault(x => x.State == SegmentState.Loaded) is { Native: Native { Space: { } first } } loaded)
            SelfCheck(loaded, first, current);

        foreach (var segment in route.Segments)
            if (segment.Native is Native { Precise: { Consumed: false } p } n)
            {
                if (p.Task.IsCompleted)
                    TakePrecise(segment, n, p, current, now);
                else if (now - n.PreciseAt > RouteClearance.PreloadTimeout)
                {
                    n.PreciseFailed = true;     // the Low hit stands, unverified; retried below while there is room
                    n.RetryAt = now;
                    RefineFailures++;
                    Orphan(segment, p, now, "refinement timed out");
                }
            }

        foreach (var segment in route.Segments)
            if (segment.Native is Native { Voxels.Count: > 0 } vn)
                foreach (var check in vn.Voxels.Values)
                    if (check.Poll(now))
                        Reported(segment, check, s);

        // An unproven block is not counted while it lies beyond this distance: braking stays possible with RefineGrace of travel at the
        // capped speed as spare room. Meanwhile refinement is retried; once the block comes nearer it counts and the planner brakes.
        double stop = RouteClearance.StopDistance(motion);
        double deferBefore = s + stop + route.Margin + cap * RouteClearance.RefineGrace;
        foreach (var segment in route.Segments)
            if (segment is { Refine: RefineState.Unverified, Native: Native n } && segment.BlockedAt > deferBefore && now >= n.RetryAt &&
                (n.PreciseFailed || n.Precise is { Space: not null }))
            {
                if (n.Precise is { } old)
                    Free(segment, old, now);
                n.Precise = null;
                n.PreciseFailed = false;
                n.Unproven = null;
                Refine(segment, n, now);
            }

        var due = route.DueForQuery(s, now).ToList();
        if (due.Count > 0)
        {
            long t0 = Stopwatch.GetTimestamp();
            foreach (var segment in due)
            {
                if (segment.Native is not Native { Space: not null } n)
                    continue;
                try
                {
                    bool wasBlocked = !double.IsNaN(segment.BlockedAt);
                    var was = segment.Refine;
                    route.Verify(segment, s, now, (a, b) => Hit(segment, n, current, a, b, now) || faults?.ObstacleHit(a, b, s, now) == true);
                    segment.Refine = double.IsNaN(segment.BlockedAt) ? RefineState.None : Classify(segment, n, current);
                    if (!double.IsNaN(segment.BlockedAt) && !wasBlocked)
                    {
                        Blocks++;
                        DiagLog.Event("route.block", Inv($"transit={_transit} seg={segment.Id} at={segment.BlockedAt:F0} progress={s:F0}"));
                        DiagLog.Event("route.block.detail", Describe(segment, n, current, s));
                    }
                    if (segment.Refine != was)
                        DiagLog.Event("route.refine.state", Inv($"transit={_transit} seg={segment.Id} {was}->{segment.Refine} blockedAt={(double.IsNaN(segment.BlockedAt) ? "cleared" : segment.BlockedAt.ToString("F0", CultureInfo.InvariantCulture))} progress={s:F0} remaining={segment.BlockedAt - s:F0} required={stop + route.Margin:F0} deferred={segment.BlockedAt > deferBefore} attempt={n.Attempts}"));
                }
                catch (Exception ex)
                {
                    RouteClearance.Fail(segment, $"sweep failed: {ex.GetType().Name}");
                    Failures++;
                    DiagLog.Event("route.fail", Inv($"transit={_transit} seg={segment.Id} reason=sweep {ex.GetType().Name}: {ex.Message}"));
                }
            }
            double ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            QueryTicks++;
            SumQueryMs += ms;
            MaxQueryMs = Math.Max(MaxQueryMs, ms);
        }

        DisposeAll(route.TakeBehind(s), now);
        double clearedEnd = route.ClearedEnd(s, now, deferBefore);
        LegMaxSegments = Math.Max(LegMaxSegments, route.Segments.Count);
        if (motion.Elapsed > 0 && !motion.Braking)
        {
            double slack = clearedEnd - s - stop - route.Margin;
            LegMinSlack = double.IsNaN(LegMinSlack) ? slack : Math.Min(LegMinSlack, slack);
        }
        return clearedEnd;
    }

    /// <summary>
    /// The nearest obstruction the corridor sweeps actually found, as a world point just ahead of the ship's bounds at the first
    /// blocked distance (the sweeps report distances, not entities: the point is all the obstruction identity there is).
    /// Only a loaded segment whose block is confirmed (the precise space hits too) counts: an unverified block brakes the ship but is
    /// not shown as a collision threat; an excluded or failed segment is not an obstacle.
    /// </summary>
    public static bool TryThreat(out Vector3D point)
    {
        point = default;
        if (_route is not { } route)
            return false;
        double at = double.NaN;
        foreach (var segment in route.Segments)
            if (segment is { State: SegmentState.Loaded, Refine: RefineState.Confirmed } && !double.IsNaN(segment.BlockedAt) &&
                (double.IsNaN(at) || segment.BlockedAt < at))
                at = segment.BlockedAt;
        if (double.IsNaN(at))
            return false;
        var half = _box0.Max - _box0.Min;
        double ahead = 0.5 * (Math.Abs(_dir.X) * half.X + Math.Abs(_dir.Y) * half.Y + Math.Abs(_dir.Z) * half.Z) + RouteClearance.Resolution * 0.5;
        point = _box0.Center + _dir * (at + ahead);
        return true;
    }

    private static void Request(RouteSegment segment)
    {
        var start = Shift(_box0, _dir * segment.Start);
        try
        {
            segment.Native = new Native(_probe!.PreloadAsync(start, _dir * (segment.End - segment.Start), Precision.Low));
            Requests++;
        }
        catch (Exception ex)
        {
            RouteClearance.Fail(segment, $"preload request failed: {ex.GetType().Name}");
            Failures++;
            DiagLog.Event("route.fail", Inv($"transit={_transit} seg={segment.Id} reason=request {ex.GetType().Name}: {ex.Message}"));
        }
    }

    private static void Take(RouteSegment segment, Native n, double now, bool injectFailure)
    {
        n.Consumed = true;
        try
        {
            if (!n.Task.TryGetResult(out var space) || space == null)
                throw new InvalidOperationException("completed preload returned no space");
            n.Space = space;
            if (injectFailure)
                throw new InvalidOperationException("autotest: injected preload failure");   // held space is disposed as usual
            RouteClearance.Loaded(segment, now);
            double latency = now - segment.IssuedAt;
            Loads++;
            SumLatency += latency;
            MaxLatency = Math.Max(MaxLatency, latency);
            LegMaxLatency = Math.Max(LegMaxLatency, latency);
            DiagLog.Event("route.load", Inv($"transit={_transit} seg={segment.Id} start={segment.Start:F0} latency={latency * 1000:F0}ms"));
        }
        catch (Exception ex)
        {
            RouteClearance.Fail(segment, $"preload failed: {ex.GetType().Name}");
            Failures++;
            DiagLog.Event("route.fail", Inv($"transit={_transit} seg={segment.Id} reason=preload {ex.GetType().Name}: {ex.Message}"));
        }
    }

    // Engine semantics (4.1.1.97, SpaceProbeSessionComponent and its preloadables): every precision includes the live Havok
    // query (grids, materialised bodies), so grids answer alike at Low and High. A voxel body answers at Low with its whole world
    // AABB (VoxelStorageComponentBase), at High only through the physics chunks VoxelPhysicsComponent materialises for the sweep
    // (its own preloaded chunks answer nothing; the hits come from Havok). A High "no hit" therefore proves nothing about a voxel
    // body whose chunks were not materialised. A Low hit is asked again at High precision and counts as cleared only if the
    // precise sweep misses AND every Low item that hit is represented in the precise space (Prove); otherwise it stands.
    private static bool Hit(RouteSegment segment, Native n, in BoundingBoxD ship, double from, double to, double now)
    {
        if (!Sweep(n.Space!, ship, from, to))
            return false;
        if (n.Precise is { Space: { } precise })
            return Sweep(precise, ship, from, to) || Evidence(n, from, to) != RouteEvidence.Complete;
        if (n.Precise == null && !n.PreciseFailed)
            Refine(segment, n, now);
        return true;
    }

    /// <summary>The verdict for the stretch at the segment's first block (one bisection step past it).</summary>
    private static RefineState Classify(RouteSegment segment, Native n, in BoundingBoxD ship)
    {
        double from = Math.Max(segment.BlockedAt, _near), to = Math.Min(segment.End, segment.BlockedAt + RouteClearance.Resolution);
        if (!(to > from) || !Sweep(n.Space!, ship, from, to))
            return RefineState.Confirmed;       // inside the near zone, or not a Low-precision hit (injected): nothing to refine
        bool? precise = n.Precise?.Space is { } p ? Sweep(p, ship, from, to) : null;
        return RouteClearance.Judge(true, precise, precise == false ? Evidence(n, from, to) : RouteEvidence.Complete, n.PreciseFailed);
    }

    /// <summary>
    /// What is known about the Low-precision items without a precise counterpart that hit the stretch: a voxel body whose own data
    /// cleared the corridor drops out (that body only); rock in its data confirms; a running check is pending; anything else is missing.
    /// </summary>
    private static RouteEvidence Evidence(Native n, double from, double to)
    {
        if (n.Unproven is not { } items)
            return RouteEvidence.Missing;
        var evidence = RouteEvidence.Complete;
        var box = Shift(_box0, _dir * from);
        foreach (var (item, _, voxel) in items)
        {
            if (voxel is { Verdict: VoxelVerdict.Clear, Stale: false })
                continue;
            if (!ItemHits(item, box, _dir * (to - from), null))
                continue;
            evidence = RouteClearance.Worse(evidence, voxel switch
            {
                { Verdict: VoxelVerdict.Rock } => RouteEvidence.Rock,
                { Done: false } => RouteEvidence.Pending,
                _ => RouteEvidence.Missing,
            });
        }
        return evidence;
    }

    /// <summary>A voxel check's result, once (route.voxel): verdict, where the rock is, how much was read, how long it took.</summary>
    private static void Reported(RouteSegment segment, VoxelCheck check, double progress)
    {
        VoxelChecks++;
        switch (check.Verdict)
        {
            case VoxelVerdict.Rock: VoxelRock++; break;
            case VoxelVerdict.Clear: VoxelClear++; break;
            default: VoxelUnknown++; break;
        }
        DiagLog.Event("route.voxel", Inv($"transit={_transit} seg={segment.Id} body={check.Body} corridor={check.From:F0}-{check.To:F0} progress={progress:F0} blockedAt={segment.BlockedAt:F0} {check.Describe()}"));
    }

    /// <summary>The voxel check of this body for this segment: reused unless stale (data changed, or Unknown: read again).</summary>
    private static VoxelCheck VoxelFor(RouteSegment segment, Native n, VoxelStorageComponentBase storage, in BoundingBoxD target, double from, double to, double now)
    {
        if (n.Voxels.TryGetValue(storage, out var check) && !check.Stale)
            return check;
        if (check != null && !check.Release())
            VoxelOrphans.Add(check);
        check = new VoxelCheck(storage, target, Shift(_box0, _dir * from), _dir, from, to, now);
        n.Voxels[storage] = check;
        if (check.Done)
            Reported(segment, check, double.NaN);
        return check;
    }

    private static void ReleaseVoxels(Native n)
    {
        foreach (var check in n.Voxels.Values)
            if (!check.Release())
                VoxelOrphans.Add(check);
        n.Voxels.Clear();
    }

    private static bool ItemHits(IPreloaded item, in BoundingBoxD box, Vector3D vector, IQueryDebugListener? listener)
    {
        Sweeps++;
        using var hits = new Buffer<QueryAABBSweepResult>(1, Allocator.Heap, "RouteProbe.ItemHits");
        item.QueryAABBSweep(box, vector, new EntityLayerFilter(), QueryMode.AllHits, hits, listener);
        return hits.Count > 0;
    }

    private static List<IPreloaded>? Items(IPreloadedSpace space)
    {
        try { return (PreloadsField?.GetValue(space) as IEnumerable<IPreloaded>)?.ToList(); }
        catch (Exception) { return null; }
    }

    /// <summary>Collects the target bounds a query hit.</summary>
    private sealed class TargetListener : IQueryDebugListener
    {
        public readonly List<BoundingBoxD> Boxes = [];
        public void ReportHit(Vector3D position) { }
        public void ReportHitTarget(OrientedBoundingBoxD obb) => Boxes.Add(obb.GetAABB());
        public void ReportPotentialTarget(OrientedBoundingBoxD obb) { }
        public void ReportHitTargetCustom(IQueryDebugListener.MeshBuilderDelegate @delegate) { }
    }

    /// <summary>Collects the world bounds preloaded items report of themselves (a voxel physics chunk reports its chunk box).</summary>
    private sealed class ChunkListener : IPreloadDebugListener
    {
        public readonly List<ChunkCoverage.Chunk> Chunks = [];

        public void Report(string name, OrientedBoundingBoxD obb)
        {
            var q = (QuaternionD)obb.Orientation;
            var ax = Vector3D.Transform(new Vector3D(1, 0, 0), q);
            var ay = Vector3D.Transform(new Vector3D(0, 1, 0), q);
            var az = Vector3D.Transform(new Vector3D(0, 0, 1), q);
            Chunks.Add(new(V(obb.Center), V(obb.HalfExtent), [ax.X, ay.X, az.X, ax.Y, ay.Y, az.Y, ax.Z, ay.Z, az.Z]));
        }

        public void Report(DEntity entity, string name, OrientedBoundingBoxD obb) { }
        public void ReportCustom(string name, Vector3D center, IPreloadDebugListener.MeshBuilderDelegate @delegate) { }
        public void ReportCustom(DEntity entity, string name, Vector3D center, IPreloadDebugListener.MeshBuilderDelegate @delegate) { }
    }

    private static ChunkCoverage.V V(in Vector3D v) => new(v.X, v.Y, v.Z);

    /// <summary>
    /// Evidence, once per precise load: every Low-precision item that hits the segment's remaining corridor must be represented in the
    /// precise space, either as the very same queryable (the live Havok query) or, for a voxel body, by physics chunks of that body
    /// covering the corridor inside its bounds (ChunkCoverage). Items without evidence keep their hits as blocks (Unproven).
    /// </summary>
    private static void Prove(RouteSegment segment, Native n, IPreloadedSpace precise, double now)
    {
        var lowItems = Items(n.Space!);
        var preciseItems = Items(precise);
        if (lowItems == null || preciseItems == null)
        {
            n.Unproven = null;
            DiagLog.Event("route.refine.evidence", Inv($"transit={_transit} seg={segment.Id} attempt={n.Attempts} unavailable (preloaded items unreadable)"));
            return;
        }
        double from = Math.Max(segment.Start, _near), to = segment.End;
        var unproven = new List<(IPreloaded, string, VoxelCheck?)>();
        var notes = new List<string>();
        int same = 0;
        if (to > from)
        {
            var box = Shift(_box0, _dir * from);
            var vector = _dir * (to - from);
            var instances = new HashSet<IPreloaded.Instance>(preciseItems.Select(x => x.PreloadedInstance));
            foreach (var item in lowItems)
            {
                if (instances.Contains(item.PreloadedInstance))
                {
                    same++;         // the identical query runs in the precise space
                    continue;
                }
                var targets = new TargetListener();
                if (!ItemHits(item, box, vector, targets))
                    continue;
                string owner = item.Owner?.GetType().Name ?? "none";
                if (item.Owner is VoxelStorageComponentBase storage && targets.Boxes.Count > 0)
                {
                    var chunks = new ChunkListener();
                    foreach (var p in preciseItems)
                        if (p.Owner is VoxelPhysicsComponent physics && ReferenceEquals(physics.Entity, storage.Entity))
                            p.AcceptDebugListener(chunks);
                    var t = targets.Boxes[0];
                    var r = ChunkCoverage.Check((V(box.Min), V(box.Max)), V(_dir), to - from, (V(t.Min), V(t.Max)), chunks.Chunks);
                    string what = Inv($"voxel {storage.Entity?.DEntity} bounds=({t.Center.X:F0},{t.Center.Y:F0},{t.Center.Z:F0}) size=({t.Size.X:F0},{t.Size.Y:F0},{t.Size.Z:F0}) chunks={chunks.Chunks.Count} samples={r.Samples} uncovered={r.Uncovered}{(r.Truncated ? " truncated" : "")} spacing={r.Spacing:F1}");
                    if (r.Covered)
                        notes.Add(what + " covered");
                    else
                        unproven.Add((item, what + " NOT covered: voxel data check", VoxelFor(segment, n, storage, t, from, to, now)));
                    continue;
                }
                unproven.Add((item, $"{owner}: no precise counterpart", null));
            }
        }
        n.Unproven = unproven;
        DiagLog.Event("route.refine.evidence", Inv($"transit={_transit} seg={segment.Id} attempt={n.Attempts} corridor={from:F0}-{to:F0} lowItems={lowItems.Count} preciseItems={preciseItems.Count} same={same} proven=[{string.Join("; ", notes)}] unproven=[{string.Join("; ", unproven.Select(u => u.Item2))}]"));
    }

    private static void Refine(RouteSegment segment, Native n, double now)
    {
        n.PreciseAt = now;
        n.Attempts++;
        try
        {
            n.Precise = new Native(_probe!.PreloadAsync(Shift(_box0, _dir * segment.Start), _dir * (segment.End - segment.Start), Precision.High));
            Refines++;
            DiagLog.Event("route.refine", Inv($"transit={_transit} seg={segment.Id} start={segment.Start:F0} attempt={n.Attempts}"));
        }
        catch (Exception ex)
        {
            n.PreciseFailed = true;
            n.RetryAt = now + RouteClearance.RefineRetry;
            RefineFailures++;
            DiagLog.Event("route.refine.fail", Inv($"transit={_transit} seg={segment.Id} reason=request {ex.GetType().Name}: {ex.Message}"));
        }
    }

    private static void TakePrecise(RouteSegment segment, Native n, Native p, in BoundingBoxD ship, double now)
    {
        p.Consumed = true;
        try
        {
            if (!p.Task.TryGetResult(out var space) || space == null)
                throw new InvalidOperationException("completed preload returned no space");
            p.Space = space;
            // Positive control, as SelfCheck: a precise space that cannot see the ship must not clear anything.
            using (var hits = space.Query(ship, new EntityLayerFilter(), QueryMode.AnyHit))
                if (hits.Count == 0)
                    throw new InvalidOperationException("precise space does not see the ship");
            RefineLoads++;
            n.RetryAt = now + RouteClearance.RefineRetry;
            DiagLog.Event("route.refine.load", Inv($"transit={_transit} seg={segment.Id} latency={(now - n.PreciseAt) * 1000:F0}ms attempt={n.Attempts}"));
            Prove(segment, n, space, now);
            if (!double.IsNaN(segment.BlockedAt))
                DiagLog.Event("route.refine.verdict", Describe(segment, n, ship, double.NaN));   // the High-precision answer for the blocked stretch
        }
        catch (Exception ex)
        {
            n.PreciseFailed = true;
            n.RetryAt = now + RouteClearance.RefineRetry;
            RefineFailures++;
            DiagLog.Event("route.refine.fail", Inv($"transit={_transit} seg={segment.Id} reason=preload {ex.GetType().Name}: {ex.Message}"));
        }
    }

    /// <summary>Diagnostic only (never decides anything): receives the native query's hit position and the bounds of the targets it hit.</summary>
    private sealed class HitListener : IQueryDebugListener
    {
        public readonly List<string> Targets = [];

        public void ReportHit(Vector3D position) { }

        public void ReportHitTarget(OrientedBoundingBoxD obb)
        {
            if (Targets.Count < 4)
                Targets.Add(Inv($"centre=({obb.Center.X:F0},{obb.Center.Y:F0},{obb.Center.Z:F0}) size=({obb.Size.X:F0},{obb.Size.Y:F0},{obb.Size.Z:F0})"));
        }

        public void ReportPotentialTarget(OrientedBoundingBoxD obb) { }

        public void ReportHitTargetCustom(IQueryDebugListener.MeshBuilderDelegate @delegate) { }
    }

    /// <summary>
    /// Route-block diagnostics: re-runs the sweep over the stretch where the corridor first reported a hit and describes what the
    /// native query says it hit (hit position, distance along the route, bounds of the targets) with the precision of the space used
    /// (a Low answer is a voxel body's whole bounding box, a High answer is materialised physics). Log only; any failure is logged, not thrown.
    /// </summary>
    private static string Describe(RouteSegment segment, Native n, in BoundingBoxD ship, double progress)
    {
        string precision = n.Precise?.Space != null ? "high" : n.PreciseFailed ? "low(refine failed)" : n.Precise != null ? "low(refine pending)" : "low";
        try
        {
            var space = n.Precise?.Space ?? n.Space;
            if (space == null)
                return Inv($"transit={_transit} seg={segment.Id} precision={precision} no space held");
            double from = Math.Max(segment.Start, segment.BlockedAt - RouteClearance.Resolution);
            double to = Math.Min(segment.End, segment.BlockedAt + 2 * RouteClearance.Resolution);
            var box = Shift(_box0, _dir * from);
            string head = Inv($"transit={_transit} seg={segment.Id} blockedAt={segment.BlockedAt:F0} progress={progress:F0} precision={precision} dir=({_dir.X:F3},{_dir.Y:F3},{_dir.Z:F3})");
            if (!(to > from) || !Disjoint(box, ship))
                return $"{head} no re-sweep (stretch overlaps the ship's own bounds)";
            var listener = new HitListener();
            // AllHits, not NearestHit: the native shape query asserts on the ClosestHit collision preset NearestHit maps to
            // ("ClosestHit CollisionPreset is not supported", a recorded violation); the nearest is picked here.
            using var hits = space.Query(box, _dir * (to - from), new EntityLayerFilter(), QueryMode.AllHits, listener);
            if (hits.Count == 0)
                return $"{head} re-sweep {from:F0}-{to:F0} hit nothing; evidence={(n.Unproven is { } u ? (u.Count == 0 ? "complete: cleared" : $"{u.Count} unproven: block kept") : "none: block kept")}";
            // Box-sweep hits carry no distance (the engine reports 0): the hit lies somewhere on the stretch; the targets say what it was.
            var at = box.Center;
            return Inv($"{head} hits={hits.Count} stretch={from:F0}-{to:F0} sweepStart=({at.X:F0},{at.Y:F0},{at.Z:F0}) targets=[{string.Join("; ", listener.Targets)}] evidence={(n.Unproven is { } list ? (list.Count == 0 ? "complete" : $"{list.Count} unproven") : "none")}");
        }
        catch (Exception ex)
        {
            return Inv($"transit={_transit} seg={segment.Id} precision={precision} describe failed {ex.GetType().Name}: {ex.Message}");
        }
    }

    // Native sweeps report hits without distance and cannot ignore entities: start ahead of the ship.
    private static bool Sweep(IPreloadedSpace space, in BoundingBoxD ship, double from, double to)
    {
        var box = Shift(_box0, _dir * from);
        if (!Disjoint(box, ship))
            throw new InvalidOperationException("sweep start overlaps the ship's own bounds");
        Sweeps++;
        using var hits = space.Query(box, _dir * (to - from), new EntityLayerFilter(), QueryMode.AnyHit);
        return hits.Count > 0;
    }

    // Positive control: the same probe must report the ship itself, or a clear sweep proves nothing.
    private static void SelfCheck(RouteSegment segment, IPreloadedSpace space, in BoundingBoxD ship)
    {
        _selfChecked = true;
        SelfChecks++;
        bool seen;
        try
        {
            using var hits = space.Query(ship, new EntityLayerFilter(), QueryMode.AnyHit);
            seen = hits.Count > 0;
        }
        catch (Exception) { seen = false; }
        DiagLog.Event("route.selfcheck", $"transit={_transit} seen={seen}");
        if (!seen)
            foreach (var s in _route!.Segments)
                RouteClearance.Fail(s, "probe self-check: ship not visible to the probe");
    }

    private static void Orphan(RouteSegment segment, double now, string why) => Orphan(segment, segment.Native as Native, now, why);

    private static void Orphan(RouteSegment segment, Native? native, double now, string why)
    {
        if (native is { Consumed: false } n && _session is { } session)
        {
            n.Consumed = true;
            Orphans.Add((session, n.Task, now));
            Orphaned++;
        }
        DiagLog.Event(ReferenceEquals(native, segment.Native) ? "route.fail" : "route.refine.fail", Inv($"transit={_transit} seg={segment.Id} reason={why}"));
    }

    private static void DisposeAll(List<RouteSegment> segments, double now)
    {
        foreach (var segment in segments)
            if (segment.Native is Native n)
            {
                ReleaseVoxels(n);
                Free(segment, n, now);
                if (n.Precise is { } p)
                    Free(segment, p, now);
            }
    }

    private static void Free(RouteSegment segment, Native n, double now)
    {
        if (n.Space is { } space)
        {
            n.Space = null;
            try { space.Dispose(); Disposed++; }
            catch (Exception ex) { Log.Write($"Route probe: dispose failed: {ex.Message}"); }
        }
        else if (!n.Consumed)
            Orphan(segment, n, now, "released while pending");
    }

    private static int Live(Native? n) => n == null ? 0 : (n.Consumed && n.Space == null ? 0 : 1) + Live(n.Precise);

    /// <summary>
    /// Every server tick: complete and dispose orphaned preloads; release the corridor once the transit is
    /// back to Idle (after the exit re-entry, so destination sectors stay referenced until then).
    /// </summary>
    public static void Tick(Session server, bool runActive, double now)
    {
        if (_route != null && !runActive && SubspaceTransit.State == TransitState.Idle)
            Release("transit released");

        for (int i = Orphans.Count - 1; i >= 0; i--)
        {
            var (session, task, since) = Orphans[i];
            if (!ReferenceEquals(session, server) || server.IsUnloading)
            {
                Orphans.RemoveAt(i);
                Abandoned++;
                continue;
            }
            if (!task.IsCompleted)
                continue;
            Orphans.RemoveAt(i);
            try
            {
                if (task.TryGetResult(out var space))
                    space?.Dispose();
                OrphansDisposed++;
            }
            catch (Exception) { OrphansDisposed++; }
        }

        for (int i = VoxelOrphans.Count - 1; i >= 0; i--)
            if (server.IsUnloading || VoxelOrphans[i].Release())
                VoxelOrphans.RemoveAt(i);
    }

    /// <summary>Idempotent: disposes every held space, orphans pending preloads, forgets the corridor.</summary>
    public static void Release(string reason, bool sessionAlive = true)
    {
        if (_route is not { } route)
            return;
        _route = null;
        var all = route.TakeAll();
        if (_arrival is { } arrival)
            all.Add(arrival);
        _arrival = null;
        Arrival = null;
        if (sessionAlive && _session is { IsUnloading: false })
            DisposeAll(all, double.NaN);
        else
        {
            Abandoned += all.Sum(s => Live(s.Native as Native));
            foreach (var s in all)
                (s.Native as Native)?.Voxels.Clear();    // the world is going: native pins are not touched (workers see cancel via Release later)
        }
        DiagLog.Event("route.release", Inv($"transit={_transit} reason={reason} segments={all.Count} orphans={Orphans.Count}"));
        _session = null;
        _probe = null;
    }

    /// <summary>World unload or session change: nothing native may be touched afterwards.</summary>
    public static void Drop(string reason)
    {
        Release(reason, sessionAlive: false);
        Abandoned += Orphans.Count;
        Orphans.Clear();
        VoxelOrphans.Clear();
    }

    private static string Inv(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);

    /// <summary>One line for tick.stat.</summary>
    public static string Stat() => string.Create(CultureInfo.InvariantCulture,
        $"held={Held} requests={Requests} loads={Loads} failures={Failures} excluded={Exclusions} disposed={Disposed} orphaned={Orphaned} " +
        $"orphansDisposed={OrphansDisposed} abandoned={Abandoned} pendingOrphans={Orphans.Count} sweeps={Sweeps} blocks={Blocks} brakes={Brakes} stops={Stops} " +
        $"arrivals={Arrivals} arrivalLoads={ArrivalLoads} arrivalFailures={ArrivalFailures} refines={Refines} refineLoads={RefineLoads} refineFailures={RefineFailures} voxelChecks={VoxelChecks} voxelRock={VoxelRock} voxelClear={VoxelClear} voxelUnknown={VoxelUnknown} latencyMax={MaxLatency * 1000:F0}ms latencyMean={(Loads > 0 ? SumLatency / Loads * 1000 : 0):F0}ms queryMax={MaxQueryMs:F2}ms queryMean={(QueryTicks > 0 ? SumQueryMs / QueryTicks : 0):F2}ms");
}
