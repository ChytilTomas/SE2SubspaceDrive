using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.GameSystems.Physicss;
using Keen.Game2.Simulation.Utils;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Shared;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.SpatialTrigger;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Character;
using Keen.VRage.Physics.Components;
using Keen.VRage.Physics.Constraints.Data;
using Keen.VRage.Physics.Data;
using SE2Core;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// Subspace Transit Phase 6A: read-only census of the assembly around the pilot, written to the diagnostic log.
/// It changes no behaviour and no eligibility. At every warp key press (before any rejection, so refused
/// multi-body ships are described too) it asks the native search for the connected set with the arguments FastTravel
/// uses, and logs members, constraint kinds, rigid (shared-motion) groups, static members, support and NPC
/// classification, the aggregate box in the anchor grid's frame, and which characters a box rule would
/// wrongly take. It then re-samples at 1 Hz for a short window to record geometry changes, constraint
/// topology changes and which members the procedural triggers update.
/// <list type="bullet">
/// <item>Server tick thread, except <see cref="Observe"/> (trigger job threads) and the topology handler (any thread).</item>
/// <item>The window ends at a committed transit, a new press, a session change or expiry; it always unsubscribes.</item>
/// <item>A fault is logged and disables the census for the launch after <see cref="FaultLimit"/> faults. It never reaches the transit.</item>
/// </list>
/// </summary>
internal static class AssemblyCensus
{
    private const double Window = 20, Interval = 1;     // s of game time
    private const double Margin = 1;                    // m around a box when testing a passenger
    private const int FaultLimit = 3, NearbyCap = 8, TopologyCap = 64;

    private sealed record Line(string Kind, string Detail, string Entity);
    private sealed record Snapshot(CensusSample Sample, List<Line> Lines, DEntity[] Entities);

    private static readonly ConcurrentDictionary<DEntity, int> TriggerUpdates = new();
    private static readonly ConcurrentQueue<(DEntity A, DEntity B)> TopologyQueue = new();
    private static readonly Action<DEntity, DEntity> TopologyHandler = OnTopology;

    private static Session? _session;
    private static IPhysics? _physics;
    private static object? _triggerSystem;
    private static Snapshot? _last;
    private static CensusSample? _baseline;
    private static volatile DEntity[] _watched = [];
    private static double _started, _nextSample, _maxDrift;
    private static int _samples, _changes, _faults, _topology, _topologyOther;

    /// <summary>True while a window is open and the topology event is subscribed. Cleanup invariant: false once idle.</summary>
    public static bool Active => _session != null;

    public static void Begin(Session server, IPhysics physics, double now)
    {
        if (_faults >= FaultLimit)
            return;
        try
        {
            End("new press");
            var characters = new List<Entity>();
            if (!server.TryFillAliveCharacters(characters) || characters.Count != 1)
            {
                DiagLog.Event("census.skip", $"alive characters={characters.Count}");
                return;
            }
            if (server.SessionComponents.Components.OfType<IFindConnectedEntities>().FirstOrDefault() is not { } find)
            {
                DiagLog.Event("census.skip", "native connected-entity search unavailable");
                return;
            }
            var snapshot = Collect(server, physics, find, characters[0], intersecting: true);
            _session = server;
            _physics = physics;
            _triggerSystem = server.SessionComponents.TryGet<SpatialTriggerSystemSessionComponent>();
            _baseline = snapshot.Sample;
            _last = snapshot;
            _watched = snapshot.Entities;
            _started = now;
            _nextSample = now + Interval;
            _samples = 1;
            _changes = 0;
            _topology = _topologyOther = 0;
            _maxDrift = 0;
            TriggerUpdates.Clear();
            while (TopologyQueue.TryDequeue(out _)) { }
            physics.Constraints.TopologyChanged += TopologyHandler;
            Emit(snapshot);
        }
        catch (Exception ex)
        {
            Fault("begin", ex);
        }
    }

    /// <summary>Per server tick. <paramref name="busy"/>: a transit is committed or running, so the census stands down.</summary>
    public static void Tick(Session server, double now, bool busy)
    {
        if (_session == null)
            return;
        try
        {
            if (!ReferenceEquals(server, _session) || server.IsUnloading)
            {
                End("session changed");
                return;
            }
            Drain();
            if (busy)
                End("transit committed");
            else if (now - _started >= Window)
                End("window elapsed");
            else if (now >= _nextSample)
                Resample(server, now);
        }
        catch (Exception ex)
        {
            Fault("tick", ex);
        }
    }

    public static void Drop(string reason)
    {
        try { End(reason); }
        catch (Exception ex) { Fault("drop", ex); }
    }

    /// <summary>
    /// Trigger job threads, from the freeze filter while no transit is registered: counts procedural trigger
    /// updates of watched entities. A member that never moves is never updated, so zero is not proof of absence.
    /// </summary>
    internal static void Observe(object trigger, DEntity entity)
    {
        var watched = _watched;
        if (watched.Length == 0 || Array.IndexOf(watched, entity) < 0)
            return;
        try
        {
            if (_triggerSystem is { } system && SubspaceTransit.IsProcedural(trigger, system))
                TriggerUpdates.AddOrUpdate(entity, 1, (_, n) => n + 1);
        }
        catch (Exception)
        {
            // Diagnostics only: a reflection failure must never reach the native trigger update.
        }
    }

    /// <summary>Offline tests only: watch entities for a trigger system without a scene (null clears).</summary>
    internal static void WatchForTest(object? triggerSystem, DEntity[] watched)
    {
        _triggerSystem = triggerSystem;
        _watched = watched;
        TriggerUpdates.Clear();
    }

    internal static int UpdatesForTest(DEntity entity) => TriggerUpdates.GetValueOrDefault(entity);

    private static void OnTopology(DEntity a, DEntity b)
    {
        var watched = _watched;
        if (Array.IndexOf(watched, a) < 0 && Array.IndexOf(watched, b) < 0)
        {
            Interlocked.Increment(ref _topologyOther);
            return;
        }
        Interlocked.Increment(ref _topology);
        if (TopologyQueue.Count < TopologyCap)
            TopologyQueue.Enqueue((a, b));
    }

    private static void Drain()
    {
        var watched = _watched;
        while (TopologyQueue.TryDequeue(out var pair))
            DiagLog.Event("census.topology", $"a={pair.A} b={pair.B} aMember={Array.IndexOf(watched, pair.A) >= 0} bMember={Array.IndexOf(watched, pair.B) >= 0}");
    }

    private static void Resample(Session server, double now)
    {
        _nextSample = now + Interval;
        if (server.SessionComponents.Components.OfType<IFindConnectedEntities>().FirstOrDefault() is not { } find)
            return;
        var characters = new List<Entity>();
        if (!server.TryFillAliveCharacters(characters) || characters.Count != 1)
        {
            End("pilot gone");
            return;
        }
        var snapshot = Collect(server, _physics!, find, characters[0], intersecting: false);
        _samples++;
        _maxDrift = Math.Max(_maxDrift, CensusSample.BoxDrift(_baseline!, snapshot.Sample));
        var changes = CensusSample.Diff(_last!.Sample, snapshot.Sample);
        _last = snapshot;
        if (changes.Count == 0)
            return;
        _changes++;
        _watched = snapshot.Entities;
        DiagLog.Event("census.change", $"sample={_samples} {string.Join("; ", changes)}");
        Emit(snapshot);
    }

    private static void End(string reason)
    {
        if (_session == null)
            return;
        try
        {
            if (_physics != null)
                _physics.Constraints.TopologyChanged -= TopologyHandler;
            Drain();
            foreach (var entity in _watched)
                if (TriggerUpdates.TryGetValue(entity, out int n))
                    DiagLog.Event("census.trigger", $"proceduralUpdates={n}", entity.ToString());
            DiagLog.Event("census.end", string.Create(CultureInfo.InvariantCulture,
                $"reason={reason} samples={_samples} changes={_changes} topologyMember={_topology} topologyOther={_topologyOther} maxBoxDrift={_maxDrift:F2}"));
        }
        finally
        {
            _session = null;
            _physics = null;
            _triggerSystem = null;
            _last = null;
            _baseline = null;
            _watched = [];
            TriggerUpdates.Clear();
        }
    }

    private static void Fault(string where, Exception ex)
    {
        _faults++;
        Log.Write($"Assembly census error in {where}: {ex.GetType().Name}: {ex.Message}");
        DiagLog.Event("census.error", $"{where} {ex.GetType().Name}: {ex.Message}");
        try { End("fault"); }
        catch (Exception) { _session = null; _watched = []; }
    }

    private static void Emit(Snapshot snapshot)
    {
        foreach (var line in snapshot.Lines)
            DiagLog.Event(line.Kind, line.Detail, line.Entity);
    }

    // ------------------------------------------------------------------------------------- collection

    private static Snapshot Collect(Session server, IPhysics physics, IFindConnectedEntities find, Entity character, bool intersecting)
    {
        var lines = new List<Line>();
        var identities = server.SessionComponents.TryGet<IdentitiesSessionComponent>();
        var found = Search(find, character, intersecting: false);

        // Anchor: the seat's grid when seated (as FastTravel), otherwise the first grid the search reached.
        var seat = character.Components.OfType<SeatableComponent>().FirstOrDefault()?.CurrentSeat as SeatComponent;
        var anchor = seat?.Parent ?? found.FirstOrDefault(e => e.TryGet<CubeGridComponent>() != null);
        if (anchor == null)
        {
            lines.Add(new("census.start", $"anchor=none members={found.Count} seated={seat != null}", character.DEntity.ToString()));
            return new Snapshot(new CensusSample([], [], null, null, false), lines, found.Select(e => e.DEntity).ToArray());
        }
        var anchorTransform = anchor.Data.GetWorldTransform();
        var anchorVelocity = anchor.Data.TryGet<RigidBodyData>(out var anchorBody) ? (Vector3D)anchorBody.LinearVelocity : Vector3D.Zero;

        var members = new List<CensusMember>();
        var memberLines = new List<Line>();
        var hulls = new List<(WorldTransform Pose, double[] Min, double[] Max)>();
        var box = BoundingBox.Invalid;
        foreach (var e in found)
        {
            var kind = KindOf(e);
            bool isStatic = e.AsInterface<IPhysicsMotionProvider>()?.Motion == BodyArgs.Motion.Static;
            members.Add(new CensusMember(e.DEntity.ToString(), kind, isStatic));
            if (!e.Data.TryGet<WorldTransform>(out var pose))
            {
                memberLines.Add(new("census.member", $"kind={kind} static={isStatic} no world transform", e.DEntity.ToString()));
                continue;
            }
            var rel = WorldTransform.GetRelativeTransform(pose, anchorTransform);
            if (e.Data.TryGet<BoundingBoxData>(out var bounds))
            {
                box.Include(bounds.BoundingBox.Transform((Matrix)(RelativeTransform)rel));
                if (kind == MemberKind.Grid)
                    hulls.Add((pose, [bounds.BoundingBox.Min.X, bounds.BoundingBox.Min.Y, bounds.BoundingBox.Min.Z],
                        [bounds.BoundingBox.Max.X, bounds.BoundingBox.Max.Y, bounds.BoundingBox.Max.Z]));
            }
            else
                box.Include(BoundingBox.CreateFromHalfExtent((Vector3)rel.Position, 0.05f));

            var sb = new StringBuilder();
            sb.Append(CultureInfo.InvariantCulture, $"kind={kind} static={isStatic} rel={V(rel.Position)} q={Q(rel.Orientation)}");
            if (e.Data.TryGet<RigidBodyData>(out var body))
                sb.Append(CultureInfo.InvariantCulture, $" vel={V((Vector3D)body.LinearVelocity)} relSpeed={((Vector3D)body.LinearVelocity - anchorVelocity).Length():F2}");
            if (kind == MemberKind.Grid)
                sb.Append(CultureInfo.InvariantCulture, $" connectedToStaticData={e.Data.Has<ConnectedToStaticEntity>()}");
            if (kind == MemberKind.Character)
                sb.Append(Person(e, identities));
            memberLines.Add(new("census.member", sb.ToString(), e.DEntity.ToString()));
        }

        var links = Links(physics, found, members);
        var min = box.IsValid ? new double[] { box.Min.X, box.Min.Y, box.Min.Z } : null;
        var max = box.IsValid ? new double[] { box.Max.X, box.Max.Y, box.Max.Z } : null;
        bool toStatic = find.IsConnectedToStaticEntity(anchor);
        var sample = new CensusSample(members, links, min, max, toStatic);

        var groups = sample.RigidGroups();
        int groupCount = groups.Values.Distinct().Count();
        lines.Add(new("census.start", string.Create(CultureInfo.InvariantCulture,
            $"anchor={anchor.DEntity} seated={seat != null} members={members.Count} grids={members.Count(m => m.Kind == MemberKind.Grid)} " +
            $"characters={members.Count(m => m.Kind == MemberKind.Character)} seats={members.Count(m => m.Kind == MemberKind.Seat)} " +
            $"other={members.Count(m => m.Kind == MemberKind.Other)} static={members.Count(m => m.Static)} connectedToStatic={toStatic} " +
            $"links={links.Count} rigidGroups={groupCount} attaching={sample.Attaching} " +
            $"box={(min == null ? "none" : $"{V(min)}..{V(max!)}")}"), character.DEntity.ToString()));
        foreach (var m in memberLines.Zip(found, (line, e) => (line, e)))
            lines.Add(groups.TryGetValue(m.e.DEntity.ToString(), out int g) ? m.line with { Detail = m.line.Detail + $" rigidGroup={g}" } : m.line);
        foreach (var l in links)
            lines.Add(new("census.link", $"a={l.A} b={l.B} kinds={l.Kinds}", anchor.DEntity.ToString()));

        Nearby(server, found, identities, anchorTransform, min, max, hulls, lines);
        if (intersecting)
            Intersecting(find, character, found, lines);
        return new Snapshot(sample, lines, found.Select(e => e.DEntity).ToArray());
    }

    internal static List<Entity> Search(IFindConnectedEntities find, Entity root, bool intersecting)
    {
        using Buffer<Entity, Inline8<Entity>> buffer = Keen.VRage.Library.Memory.Buffer.Inline8<Entity>("Census");
        find.FindConnectedEntities(root, buffer, new IFindConnectedEntities.SearchArguments
        {
            IncludeRoot = true,
            IncludeSeatable = true,
            IncludeSupported = new IFindConnectedEntities.IncludeSupportedArguments(enabled: true) { CharacterToStaticSupport = false },
            IncludeConstrained = true,
            IncludeIntersecting = intersecting,
        });
        var result = new List<Entity>();
        foreach (var e in buffer)
            result.Add(e);
        return result;
    }

    internal static MemberKind KindOf(Entity e) =>
        e.TryGet<CharacterComponent>() != null ? MemberKind.Character
        : e.TryGet<CubeGridComponent>() != null ? MemberKind.Grid
        : e.Components.OfType<SeatComponent>().Any() ? MemberKind.Seat
        : MemberKind.Other;

    internal static List<CensusLink> Links(IPhysics physics, List<Entity> found, List<CensusMember> members)
    {
        var kinds = new Dictionary<(string, string), LinkKind>();
        foreach (var e in found.Where(e => KindOf(e) == MemberKind.Grid && physics.HasBody(e.DEntity)))
        {
            Query<ISharedMotionConstraint>(LinkKind.SharedMotion);
            Query<IFixedConstraint>(LinkKind.Fixed);
            Query<IHingeConstraint>(LinkKind.Hinge);
            Query<IPrismaticConstraint>(LinkKind.Prismatic);
            Query<IWheelConstraint>(LinkKind.Wheel);
            Query<ISixDegreesOfFreedomConstraint>(LinkKind.SixDof);
            Query<IBallAndSocketConstraint>(LinkKind.BallSocket);

            void Query<T>(LinkKind kind) where T : IConstraintData
            {
                using Buffer<DEntity> others = default;
                physics.GetDirectlyConnectedBodies<T>(e.DEntity, others);
                foreach (var other in others)
                {
                    string a = e.DEntity.ToString(), b = other.ToString();
                    var key = string.CompareOrdinal(a, b) <= 0 ? (a, b) : (b, a);
                    kinds[key] = kinds.GetValueOrDefault(key) | kind;
                }
            }
        }
        return kinds.OrderBy(p => p.Key.Item1, StringComparer.Ordinal).ThenBy(p => p.Key.Item2, StringComparer.Ordinal)
            .Select(p => new CensusLink(p.Key.Item1, p.Key.Item2, p.Value)).ToList();
    }

    private static string Person(Entity e, IdentitiesSessionComponent? identities)
    {
        var sb = new StringBuilder();
        bool npc = identities?.IsNPC(e) == true;
        bool alive = e.Get<CharacterLifeComponent>().IsAlive;
        string parent = e.Data.TryGet<EntityParentData>(out var p) ? p.ParentEntity.ToString() : "none";
        string seat = e.Components.OfType<SeatableComponent>().FirstOrDefault()?.CurrentSeat is { } s ? s.Entity.DEntity.ToString() : "none";
        var support = new List<string>();
        if (e.Data.TryGet<CharacterSupportData>(out var data))
            foreach (var contact in data.CharacterContacts)
                if (contact.IsSupportContact && !support.Contains(contact.Entity.ToString()))
                    support.Add(contact.Entity.ToString());
        sb.Append(CultureInfo.InvariantCulture, $" npc={npc} alive={alive} parent={parent} seat={seat} support={(support.Count == 0 ? "none" : string.Join(",", support))}");
        return sb.ToString();
    }

    /// <summary>Characters the native search did not take, classed against the boxes a box rule would use.</summary>
    private static void Nearby(Session server, List<Entity> found, IdentitiesSessionComponent? identities, WorldTransform anchorTransform,
        double[]? min, double[]? max, List<(WorldTransform Pose, double[] Min, double[] Max)> hulls, List<Line> lines)
    {
        var native = found.Select(e => e.DEntity).ToHashSet();
        int shown = 0, others = 0;
        foreach (var e in server.GetEntitiesOfType<CharacterComponent>())
        {
            if (native.Contains(e.DEntity) || !e.Data.TryGet<WorldTransform>(out var pose))
                continue;
            var rel = WorldTransform.GetRelativeTransform(pose, anchorTransform);
            bool inAggregate = min != null && max != null && CensusSample.Contains(min, max, rel.Position.X, rel.Position.Y, rel.Position.Z, Margin);
            bool inHull = false;
            foreach (var hull in hulls)
            {
                var local = WorldTransform.TransformInv(pose.Position, hull.Pose);
                inHull |= CensusSample.Contains(hull.Min, hull.Max, local.X, local.Y, local.Z, Margin);
            }
            var cls = CensusSample.Classify(false, inHull, inAggregate);
            if (cls == NearbyClass.Outside && shown >= NearbyCap)
            {
                others++;
                continue;
            }
            shown++;
            lines.Add(new("census.nearby", string.Create(CultureInfo.InvariantCulture,
                $"class={cls} inHull={inHull} inAggregate={inAggregate} dist={rel.Position.Length():F1}{Person(e, identities)}"), e.DEntity.ToString()));
        }
        if (others > 0)
            lines.Add(new("census.nearby", $"outside characters not listed={others}", ""));
    }

    /// <summary>What an intersecting search would add: the native false-positive surface (one sample only).</summary>
    private static void Intersecting(IFindConnectedEntities find, Entity character, List<Entity> found, List<Line> lines)
    {
        var native = found.Select(e => e.DEntity).ToHashSet();
        var extra = Search(find, character, intersecting: true).Where(e => !native.Contains(e.DEntity)).ToList();
        lines.Add(new("census.intersect", $"extra={extra.Count}", ""));
        foreach (var e in extra.Take(NearbyCap))
            lines.Add(new("census.intersect", $"kind={KindOf(e)}", e.DEntity.ToString()));
    }

    private static string V(Vector3D v) => string.Create(CultureInfo.InvariantCulture, $"({v.X:F2},{v.Y:F2},{v.Z:F2})");
    private static string V(double[] v) => string.Create(CultureInfo.InvariantCulture, $"({v[0]:F2},{v[1]:F2},{v[2]:F2})");
    private static string Q(Quaternion q) => string.Create(CultureInfo.InvariantCulture, $"({q.X:F3},{q.Y:F3},{q.Z:F3},{q.W:F3})");
}
