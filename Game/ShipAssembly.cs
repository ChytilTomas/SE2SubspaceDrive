using System.Globalization;
using Keen.Game2.Simulation.GameSystems.Physicss;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.Game2.Simulation.WorldObjects.Movement;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Colliders;
using Keen.VRage.Physics.Components;
using Keen.VRage.Physics.Data;
using Keen.VRage.Physics.Queries;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// Subspace Transit Phase 6B: a fully rigid assembly that travels as one body. Phase 6C: or an articulated one, whose
/// rigid groups are joined by unlocked rotors, hinges and pistons (<see cref="Articulation.Rejection"/>). The anchor's
/// rigid group (<see cref="Core"/>) travels as in 6B; the other groups keep their live pose and motion relative to it. Membership comes from the native
/// connected-entity search with FastTravel's arguments; eligibility is <see cref="CensusSample.RigidRejection"/>.
/// The anchor is the pilot's seat grid, fixed for the run. Clearance uses each grid's own collider box at its
/// current pose (anchor-frame relative), never a sphere around the anchor origin. Server tick thread only,
/// except the topology handler (any thread).
/// </summary>
internal sealed class ShipAssembly
{
    public const double HullMargin = 0.5;       // m added to each hull box half extent (the old sphere radius margin)
    private const double StrayMargin = 1;       // m around a hull box when looking for unseated characters

    /// <summary>Anchor first, then the rest of its rigid group, then the articulated grids, each in id order: the bodies that are relocated.</summary>
    public required Entity[] Grids { get; init; }
    /// <summary>Phase 6C: grids of the anchor's rigid group (a prefix of <see cref="Grids"/>); all of them for a rigid assembly.</summary>
    public required int CoreCount { get; init; }
    public Entity[] Core => Grids[..CoreCount];
    /// <summary>Per grid: true when it moves relative to the anchor through a joint.</summary>
    public bool[] Moving => [.. Grids.Select((_, i) => i >= CoreCount)];
    public bool Articulated => CoreCount < Grids.Length;
    /// <summary>Rigid groups with more than one grid (shared-motion groups), anchor's first: the units the Havok probe reads.</summary>
    public required Entity[][] SharedGroups { get; init; }
    public required List<Mechanisms.Block> Blocks { get; init; }
    public required JointTree? Tree { get; init; }
    public required Dictionary<string, int> Groups { get; init; }
    /// <summary>Joint error of each unlocked block at the charge (rest reference of the joint invariant).</summary>
    public required Dictionary<string, double> RestErrors { get; init; }
    public required Session Server { get; init; }
    /// <summary>Grids, then the pilot. Seats are added by <see cref="Registry"/>.</summary>
    public required DEntity[] Bodies { get; init; }
    public required CensusSample Sample { get; init; }
    public Entity Anchor => Grids[0];
    /// <summary>Membership identity: a different key on a later tick ends the run.</summary>
    public string Key => string.Join(",", Bodies);

    /// <summary>Native discovery around the seated pilot. Null with a rejection when the assembly cannot travel.</summary>
    public static ShipAssembly? Find(Session server, IPhysics physics, Entity character, Entity anchor, out string? rejection)
    {
        if (server.SessionComponents.Components.OfType<IFindConnectedEntities>().FirstOrDefault() is not { } find)
        {
            rejection = "native assembly search unavailable";
            return null;
        }
        var found = AssemblyCensus.Search(find, character, intersecting: false);
        var members = found.Select(e => new CensusMember(e.DEntity.ToString(), AssemblyCensus.KindOf(e),
            e.AsInterface<IPhysicsMotionProvider>()?.Motion == BodyArgs.Motion.Static)).ToList();
        var grids = found.Where(e => AssemblyCensus.KindOf(e) == MemberKind.Grid)
            .OrderBy(e => e == anchor ? 0 : 1).ThenBy(e => e.DEntity.ToString(), StringComparer.Ordinal).ToArray();
        if (grids.Length == 0 || grids[0] != anchor)
        {
            rejection = "pilot's grid not found by the native search";
            return null;
        }
        rejection = GridRejection(physics, grids);
        if (rejection != null)
            return null;
        var sample = new CensusSample(members, AssemblyCensus.Links(physics, found, members), null, null, find.IsConnectedToStaticEntity(anchor));
        var blocks = Mechanisms.Discover(server, grids);
        var joints = blocks.Select(b => Mechanisms.Read(server, b)).OfType<JointState>().ToList();
        string anchorId = anchor.DEntity.ToString();
        rejection = Articulation.Rejection(sample, joints, character.DEntity.ToString(), anchorId, Strays(server, character, grids));
        if (rejection != null)
            return null;
        var groups = sample.RigidGroups();
        int core = groups[anchorId];
        var tree = Articulation.Tree(groups, joints, anchorId, out _);
        // Anchor, its rigid group, then the articulated grids: the core is a prefix (retained offsets and probes index it).
        grids = [.. grids.OrderBy(g => g == anchor ? 0 : groups[g.DEntity.ToString()] == core ? 1 : 2).ThenBy(g => g.DEntity.ToString(), StringComparer.Ordinal)];
        return new ShipAssembly
        {
            Grids = grids,
            CoreCount = grids.Count(g => groups[g.DEntity.ToString()] == core),
            SharedGroups = [.. grids.GroupBy(g => groups[g.DEntity.ToString()]).OrderBy(x => x.Key == core ? 0 : 1).Where(x => x.Count() > 1).Select(x => x.ToArray())],
            Bodies = [.. grids.Select(g => g.DEntity), character.DEntity],
            Sample = sample,
            Blocks = blocks,
            Tree = tree,
            Groups = groups,
            RestErrors = joints.Where(j => !j.Locked).ToDictionary(j => j.Block, Articulation.Error),
            Server = server,
        };
    }

    /// <summary>Phase 6C: the census of the pilot's assembly now (for telling a topology change apart). Null when unavailable.</summary>
    public static CensusSample? Census(Session server, IPhysics physics, Entity character, Entity anchor)
    {
        if (server.SessionComponents.Components.OfType<IFindConnectedEntities>().FirstOrDefault() is not { } find)
            return null;
        var found = AssemblyCensus.Search(find, character, intersecting: false);
        var members = found.Select(e => new CensusMember(e.DEntity.ToString(), AssemblyCensus.KindOf(e),
            e.AsInterface<IPhysicsMotionProvider>()?.Motion == BodyArgs.Motion.Static)).ToList();
        return new CensusSample(members, AssemblyCensus.Links(physics, found, members), null, null, find.IsConnectedToStaticEntity(anchor));
    }

    /// <summary>Phase 6C: a member grid that left the scene or is being closed (destroyed or removed).</summary>
    public static bool Gone(Session server, Entity grid) =>
        !server.IsEntityInScene(grid) || grid.TryGet<CubeGridComponent>() is not { GridClosing: false };

    private static string? GridRejection(IPhysics physics, Entity[] grids)
    {
        var set = grids.ToHashSet();
        foreach (var grid in grids)
        {
            if (grid.TryGet<CubeGridComponent>() is not { GridClosing: false } cube)
                return $"grid {grid.DEntity} is closing";
            if (ParkingRejection(cube, set) is { } parking)
                return parking;
            if (!grid.Components.OfType<GridPhysicsComponent>().Any(p => p.GridMotionType == BodyArgs.Motion.Dynamic) ||
                !grid.Data.Has<RigidBodyData>() || !physics.HasBody(grid.DEntity))
                return $"grid {grid.DEntity} is not dynamic or has no physics body";
            if (grid.Data.Has<ConnectedToStaticEntity>())
                return $"grid {grid.DEntity} is attached to a static object";
            // Mechanical ship group must be fully inside the native set (fail closed on anything the search missed).
            if (cube.GetAllGridsInShip().Any(e => !set.Contains(e)))
                return $"grid {grid.DEntity}: mechanical ship group not fully discovered";
        }
        return null;
    }

    // Phase 6B: a docking block parked on another member (an internal attachment) is allowed; see ParkingRules.
    private static string? ParkingRejection(CubeGridComponent cube, HashSet<Entity> members)
    {
        var ids = members.Select(m => m.DEntity.ToString()).ToHashSet();
        var brakes = new List<BrakeState>();
        foreach (var brake in cube.ParkingBrakes)
        {
            string block = (brake as Component)?.Entity.DEntity.ToString() ?? brake.GetType().Name;
            string? target = null;
            if (brake.IsParked && brake.EntityParkedOn is { } parkedOn)
                target = ids.Contains(parkedOn.DEntity.ToString()) ? parkedOn.DEntity.ToString()
                    : parkedOn.GetRoot() is { } root && ids.Contains(root.DEntity.ToString()) ? root.DEntity.ToString()
                    : parkedOn.DEntity.ToString();
            brakes.Add(new BrakeState(block, brake.IsParkingControlEnabled, brake.IsParked, target));
        }
        return ParkingRules.Rejection(brakes, ids);
    }

    /// <summary>Characters (NPCs included) other than the pilot that ride on a member or stand inside a member hull box.</summary>
    private static int Strays(Session server, Entity pilot, Entity[] grids)
    {
        var ids = grids.Select(g => g.DEntity).ToHashSet();
        int strays = 0;
        foreach (var other in server.GetEntitiesOfType<CharacterComponent>())
        {
            if (other == pilot || !other.Data.TryGet<WorldTransform>(out var pose))
                continue;
            bool riding = other.Data.TryGet<EntityParentData>(out var parent) &&
                (ids.Contains(parent.ParentEntity) || grids.Any(g => SeatParent(server, parent.ParentEntity) == g));
            bool inside = false;
            foreach (var grid in grids)
                if (grid.Data.TryGet<BoundingBoxData>(out var bounds))
                {
                    var local = WorldTransform.TransformInv(pose.Position, grid.Data.GetWorldTransform());
                    var b = bounds.BoundingBox;
                    inside |= CensusSample.Contains([b.Min.X, b.Min.Y, b.Min.Z], [b.Max.X, b.Max.Y, b.Max.Z], local.X, local.Y, local.Z, StrayMargin);
                }
            if (riding || inside)
                strays++;
        }
        return strays;
    }

    private static Entity? SeatParent(Session server, DEntity seat) =>
        Entity.TryGetFromDataEntity(new DEntityContext(server.Scene, seat))?.Components.OfType<SeatComponent>().FirstOrDefault()?.Parent;

    /// <summary>Every travelling entity for the streaming freeze: grids, every seat on them (cockpit included) and the pilot.</summary>
    public DEntity[] Registry(Session server, Entity cockpit)
    {
        var grids = Grids.ToHashSet();
        var seats = server.GetEntitiesOfType<SeatComponent>()
            .Where(e => e.Components.OfType<SeatComponent>().FirstOrDefault()?.Parent is { } p && grids.Contains(p))
            .Select(e => e.DEntity).Append(cockpit.DEntity);
        return [.. Grids.Select(g => g.DEntity), .. seats.Distinct().OrderBy(e => e.ToString(), StringComparer.Ordinal), Bodies[^1]];
    }

    // ------------------------------------------------------------------------------------- geometry

    /// <summary>Planetary sphere around the anchor origin that encloses every member collider (conservative).</summary>
    public bool TryGetSweepRadius(IPhysics physics, out float radius)
    {
        radius = 0;
        var anchor = Anchor.Data.GetWorldTransform().Position;
        foreach (var grid in Grids)
        {
            var b = physics.GetBodyCollider(grid.DEntity).GetBoundingBox(Quaternion.Identity);
            float corner = new Vector3(Math.Max(Math.Abs(b.Min.X), Math.Abs(b.Max.X)), Math.Max(Math.Abs(b.Min.Y), Math.Abs(b.Max.Y)),
                Math.Max(Math.Abs(b.Min.Z), Math.Abs(b.Max.Z))).Length();
            radius = Math.Max(radius, (float)(grid.Data.GetWorldTransform().Position - anchor).Length() + corner);
        }
        if (Articulated)
        {
            if (Envelope(physics) is not { } reach)
                return false;
            foreach (var r in reach)
                radius = Math.Max(radius, (float)(Articulation.Distance(r.Center, [anchor.X, anchor.Y, anchor.Z]) + r.Radius));
        }
        if (!float.IsFinite(radius) || radius <= 0)
            return false;
        radius += (float)HullMargin;
        return true;
    }

    /// <summary>
    /// Phase 6C: reach spheres of the articulated parts (<see cref="Articulation.Envelope"/>): every pose their joints can
    /// take, piston travel included, each hull inflated by <see cref="HullMargin"/>. Empty for a rigid assembly; null
    /// when a joint or hull cannot be read (fail closed).
    /// </summary>
    public List<Reach>? Envelope(IPhysics physics)
    {
        if (!Articulated || Tree == null)
            return [];
        var joints = new List<JointState>();
        foreach (var b in Blocks)
            if (Mechanisms.Read(Server, b) is { } j)
                joints.Add(j);
            else
                return null;
        var hulls = new List<Hull>();
        foreach (var grid in Grids)
        {
            var b = physics.GetBodyCollider(grid.DEntity).GetBoundingBox(Quaternion.Identity);
            var c = WorldTransform.Transform((Vector3D)b.Center, grid.Data.GetWorldTransform());
            hulls.Add(new Hull(grid.DEntity.ToString(), [c.X, c.Y, c.Z], b.HalfExtents.Length() + HullMargin));
        }
        // Tree indices refer to the census-time joint list: rebuild it from the same blocks (same order).
        var tree = Articulation.Tree(Groups, joints, Anchor.DEntity.ToString(), out _);
        if (tree == null)
            return null;
        var reach = Articulation.Envelope(tree, joints, Groups, hulls);
        return reach.All(r => double.IsFinite(r.Radius) && r.Center.All(double.IsFinite)) ? reach : null;
    }

    /// <summary>Member pose when the anchor is at <paramref name="anchorTarget"/> (heading kept, relative transforms kept).</summary>
    public static WorldTransform PoseAt(in WorldTransform member, in WorldTransform anchor, in WorldTransform anchorTarget) =>
        (RelativeTransform)WorldTransform.GetRelativeTransform(member, anchor) * anchorTarget;

    /// <summary>
    /// Near field: each grid's inflated collider box, at its own pose, swept by the anchor displacement. All members are
    /// ignored. On a hit, <paramref name="hit"/> names the member, the hit body and the box geometry.
    /// </summary>
    public bool IsPathClear(IPhysics physics, Vector3D start, Vector3D target, double maxSweep, out string? hit, double extraMargin = 0)
    {
        hit = null;
        var displacement = target - start;
        int segments = Math.Max(1, (int)Math.Ceiling(displacement.Length() / maxSweep));
        using Buffer<SweepQueryHit> hits = default;
        foreach (var grid in Grids)
        {
            var b = physics.GetBodyCollider(grid.DEntity).GetBoundingBox(Quaternion.Identity);
            var half = b.HalfExtents + new Vector3((float)(HullMargin + extraMargin));   // 6D-1: + the C5 boundary while the pilot is free
            using var box = physics.Colliders.AllocateCollider(new BoxColliderArgs(half));
            var pose = grid.Data.GetWorldTransform();
            pose.Position = WorldTransform.Transform((Vector3D)b.Center, in pose);   // centred box, as native detectors use it
            var args = new ColliderCastArgs { Transform = pose, Direction = default, Collider = box };
            try
            {
                foreach (var body in Bodies)
                    args.IgnoredEntities.Add(body);
                var from = pose.Position;
                for (int segment = 1; segment <= segments; segment++)
                {
                    var to = pose.Position + displacement * ((double)segment / segments);
                    args.Transform.Position = from;
                    args.Direction = (Vector3)(to - from);
                    physics.CastCollider(hits, in args, CollisionPreset.Any);
                    if (hits.Count > 0)
                    {
                        var h = hits[0];
                        hit = string.Create(CultureInfo.InvariantCulture,
                            $"member={grid.DEntity} hitBody={h.Body} hitAt=({h.Position.X:F1},{h.Position.Y:F1},{h.Position.Z:F1}) fraction={h.Fraction:F3} " +
                            $"segment={segment}/{segments} box={half.X * 2:F1}x{half.Y * 2:F1}x{half.Z * 2:F1} center=({b.Center.X:F1},{b.Center.Y:F1},{b.Center.Z:F1}) sweep={displacement.Length():F1}");
                        return false;
                    }
                    from = to;
                }
            }
            finally
            {
                args.Dispose();
            }
        }
        // Phase 6C: each articulated part's whole reach sphere, swept the same way (anything a joint could swing into).
        if (Envelope(physics) is not { } reach)
        {
            hit = "articulated reach unavailable";
            return false;
        }
        foreach (var r in reach)
        {
            using var sphere = physics.Colliders.AllocateCollider(new SphereColliderArgs((float)r.Radius));
            var center = new Vector3D(r.Center[0], r.Center[1], r.Center[2]);
            var args = new ColliderCastArgs { Transform = new WorldTransform(center, Quaternion.Identity), Direction = default, Collider = sphere };
            try
            {
                foreach (var body in Bodies)
                    args.IgnoredEntities.Add(body);
                var from = center;
                for (int segment = 1; segment <= segments; segment++)
                {
                    var to = center + displacement * ((double)segment / segments);
                    args.Transform.Position = from;
                    args.Direction = (Vector3)(to - from);
                    physics.CastCollider(hits, in args, CollisionPreset.Any);
                    if (hits.Count > 0)
                    {
                        var h = hits[0];
                        hit = string.Create(CultureInfo.InvariantCulture,
                            $"reach={r.Joint} hitBody={h.Body} hitAt=({h.Position.X:F1},{h.Position.Y:F1},{h.Position.Z:F1}) fraction={h.Fraction:F3} " +
                            $"segment={segment}/{segments} radius={r.Radius:F1} sweep={displacement.Length():F1}");
                        return false;
                    }
                    from = to;
                }
            }
            finally
            {
                args.Dispose();
            }
        }
        return true;
    }

    /// <summary>
    /// Phase 6C joint invariant, once per tick in transit: every unlocked joint is present, its error has not grown past
    /// <see cref="Articulation.JointTolerance"/> over its rest value, and its rate is within the block's capability.
    /// Null when all hold. <paramref name="worst"/> is the largest error growth seen this call.
    /// </summary>
    public string? CheckJoints(double now, out double worst)
    {
        worst = 0;
        foreach (var b in Blocks)
        {
            if (!RestErrors.TryGetValue(b.Id, out double rest))
                continue;   // locked at the charge: part of a rigid group
            if (Mechanisms.Read(Server, b) is not { } j)
                return $"{b.Kind} {b.Id} lost its head or left the scene";
            if (j.Locked)
                return $"{b.Kind} {b.Id} was locked in transit";
            double extension = j.Local[2];   // pivot-frame extension, as the native CurrentPosition, computed now
            double rate = b.Kind == JointKind.Piston
                ? _lastPosition.TryGetValue(b.Id, out var last) && now > last.At ? Math.Abs(extension - last.Position) / (now - last.At) : 0
                : Mechanisms.AngularRate(b);
            _lastPosition[b.Id] = (now, extension);
            worst = Math.Max(worst, Articulation.Error(j) - rest);
            if (Articulation.Check(j, rest, rate) is { } why)
                return why;
        }
        return null;
    }

    private readonly Dictionary<string, (double At, double Position)> _lastPosition = new();

    /// <summary>Largest change of any core member's position relative to the anchor since <paramref name="reference"/>, m.</summary>
    public double Drift(RelativeTransform[] reference)
    {
        var anchor = Anchor.Data.GetWorldTransform();
        double drift = 0;
        for (int i = 0; i < CoreCount && i < reference.Length; i++)   // Phase 6C: articulated grids move by design
            drift = Math.Max(drift, (WorldTransform.GetRelativeTransform(Grids[i].Data.GetWorldTransform(), anchor).Position - reference[i].Position).Length());
        return drift;
    }

    public RelativeTransform[] Offsets()
    {
        var anchor = Anchor.Data.GetWorldTransform();
        return [.. Grids.Select(g => (RelativeTransform)WorldTransform.GetRelativeTransform(g.Data.GetWorldTransform(), anchor))];
    }

    /// <summary>Phase 6.5 balancing reference: each body's own native mass, summed once per body (shared-motion groups are not added again).</summary>
    public (string Members, double Total) Mass()
    {
        double total = 0;
        var parts = new List<string>();
        foreach (var grid in Grids)
        {
            double mass = grid.Data.TryGet<RigidBodyMassProperties>(out var m) && m.InvMass > 0 ? 1.0 / m.InvMass : 0;
            total += mass;
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{grid.DEntity}={mass:F0}"));
        }
        return (string.Join(",", parts), total);
    }

    // ------------------------------------------------------------------------------------- topology

    private static readonly Action<DEntity, DEntity> Handler = OnTopology;
    private static IPhysics? _watching;
    private static volatile DEntity[] _watched = [];
    private static volatile string? _topology;

    /// <summary>Set (any thread) when a constraint involving a member is added or removed while watched.</summary>
    public static string? TopologyChange => _topology;

    public void Watch(IPhysics physics)
    {
        Unwatch();
        _watched = Bodies;
        _topology = null;
        physics.Constraints.TopologyChanged += Handler;
        _watching = physics;
    }

    public static void Unwatch()
    {
        if (_watching is { } physics)
            physics.Constraints.TopologyChanged -= Handler;
        _watching = null;
        _watched = [];
    }

    /// <summary>Phase 6.5-6: a watched member grid is about to split (native split signal, any thread).</summary>
    public static void OnSplit(DEntity grid)
    {
        if (Array.IndexOf(_watched, grid) >= 0)
        {
            _topology ??= $"member grid {grid} split";
            DiagLog.Event("assembly.split", $"grid={grid} watched=True");
        }
    }

    private static void OnTopology(DEntity a, DEntity b)
    {
        var watched = _watched;
        if (Array.IndexOf(watched, a) >= 0 || Array.IndexOf(watched, b) >= 0)
            _topology ??= $"{a}-{b}";
    }
}
