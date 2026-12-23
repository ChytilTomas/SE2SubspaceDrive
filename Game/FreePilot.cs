using System.Globalization;
using System.Reflection;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable;
using Keen.Game2.Simulation.WorldObjects.Movement;
using Keen.Game2.Simulation.WorldObjects.Shared;
using Keen.Game2.Simulation.Utils;
using Keen.VRage.AI.BehaviorTree.Components;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.GameTimes;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics.Character;
using Keen.VRage.Physics.Data;
using SE2Core;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// Phase 6D-1: the free pilot. The pilot commits seated in a member cockpit (membership fixed then); if it stands up during
/// the transit it is carried as a free passenger with the assembly's own map M = anchorTarget * anchorLive^-1:
/// <list type="bullet">
/// <item>Written only at the shared-motion slot (a single grid holds that tick and latches the slot for the rest of the
/// transit), from its <c>SoftTransform</c> so the tick's own turn and jetpack rotation are kept; <c>WorldTransform</c>
/// through the native <c>Teleport</c> and the same <c>SoftTransform</c>; its velocity only turned by the heading
/// correction. Nothing else is written: no input, controller, movement state, boots, jetpack or dampener data.</item>
/// <item>A seated pilot is never written (its seat's hierarchy carries it), nor one with any native parent.</item>
/// <item>Server scene entities only (the client replicas are never read or written).</item>
/// <item>C2 and C3 around each write; C6, C7 and C8 before any write; C1, C4 and C5 after each tick (<see cref="FreePilotCheck"/>).</item>
/// </list>
/// Server tick thread and the relocation continuation (same thread, never concurrent).
/// </summary>
internal static class FreePilot
{
    private const double ActiveSpeed = 0.05;   // m/s: an unseated character moving this fast disturbs a rest window

    private sealed class Run(Session server, Entity pilot, Entity cockpit, Entity[] grids, string? unsupported)
    {
        public readonly Session Server = server;
        public readonly Entity Pilot = pilot;
        public readonly Entity Cockpit = cockpit;
        public readonly Entity[] Grids = grids;
        public readonly HashSet<DEntity> Members = [.. grids.Select(g => g.DEntity)];
        public readonly string? Unsupported = unsupported;   // why free carriage is unavailable (single grid, no usable slot)
        public readonly FreePilotStats Stats = new() { Unsupported = unsupported != null };
        public RigidPose? LastLocal;
        public Vector3D? Pin;        // 6.5-7: the still pilot's anchor-frame position, kept in double precision between carries
        public Vector3D? RestFrom;   // C10: anchor-frame position where the current standing stretch began
        public int RestTicks, RestPinned;
        public bool RestOnCore;   // C10: the current standing stretch's ticks and the pinned count at its start
        public long LastCarryTick = -1;
        public int HeldRun;
        public bool WasFree;
        // The first relocation after any stand-up is held (C8): the native seat exit restores the pilot's pose after the
        // slot in its placement tick, so a carry then is lost. Set whenever the pilot is seen seated; a hold clears it.
        public bool HoldNextFree = true;
    }

    private static Run? _run;
    private static MethodInfo? _hasUnseating;

    /// <summary>The last transit's record, kept after it ends (autotest judgement).</summary>
    public static FreePilotStats? Last { get; private set; }
    public static bool Active => _run != null;

    /// <summary>The current (or last) transit's record, with the pilot's seat state now (autotest judgement at the finish).</summary>
    public static FreePilotStats? Record()
    {
        if (_run is { } r)
            r.Stats.SeatedAtEnd = !Unseated(r.Pilot);
        return Last;
    }

    /// <summary>The pilot is in the transit and not in a seat (also while its native unseat is still pending).</summary>
    public static bool Free => _run is { } r && Unseated(r.Pilot);

    /// <summary>Offline game host: the private unseat data and the members read here exist. Null when met.</summary>
    internal static string? Bindings()
    {
        try
        {
            if (UnseatingHas() == null)
                return "SeatableComponent+UnseatingComputationData not readable";
            if (typeof(SeatComponent).GetMethod(nameof(SeatComponent.TryClearPilotAsync)) == null ||
                typeof(SeatComponent).GetMethod(nameof(SeatComponent.TrySetPilotAsync)) == null)
                return "SeatComponent seat requests not found";
            return null;
        }
        catch (Exception ex) { return $"{ex.GetType().Name}: {ex.Message}"; }
    }

    private static MethodInfo? UnseatingHas()
    {
        if (_hasUnseating != null)
            return _hasUnseating;
        var type = typeof(SeatableComponent).GetNestedType("UnseatingComputationData", BindingFlags.NonPublic);
        var has = typeof(DEntityContext).GetMethods().FirstOrDefault(m => m.Name == "Has" && m.IsGenericMethodDefinition && m.GetParameters().Length == 0);
        return _hasUnseating = type == null || has == null ? null : has.MakeGenericMethod(type);
    }

    // ------------------------------------------------------------------ lifetime

    /// <summary>At the commit: the seated pilot, its cockpit and the assembly (anchor first). Membership is fixed from here.</summary>
    public static void Begin(Session server, Entity pilot, Entity cockpit, Entity[] grids, string? unsupported)
    {
        _run = new Run(server, pilot, cockpit, grids, unsupported);
        Last = _run.Stats;
        DiagLog.Event("pax.free", $"step=begin pilot={pilot.DEntity} cockpit={cockpit.DEntity} grids={grids.Length} carriage={(unsupported == null ? "available" : "unavailable: " + unsupported)}",
            grids[0].DEntity.ToString());
    }

    /// <summary>After the exit write, or on abort and unload: nothing of the run is kept but its record (C9).</summary>
    public static void End(string reason)
    {
        if (Interlocked.Exchange(ref _run, null) is not { } r)
            return;
        try { r.Stats.SeatedAtEnd = !Unseated(r.Pilot); }
        catch (Exception) { }
        DiagLog.Event("pax.transit", $"reason={reason} {r.Stats.Text}", r.Grids[0].DEntity.ToString());
    }

    // ------------------------------------------------------------------ native reads (server entities)

    private static SeatableComponent? Seatable(Entity e) => e.Components.OfType<SeatableComponent>().FirstOrDefault();

    private static bool Unseated(Entity pilot) => Seatable(pilot)?.CurrentSeat == null;

    private static bool Alive(Entity e) => e.Components.OfType<CharacterLifeComponent>().FirstOrDefault()?.IsAlive ?? false;

    private static bool Pending(Entity pilot) => UnseatingHas()?.Invoke(pilot.Data, null) is true;

    private static RigidPose Pose(in WorldTransform t) =>
        new(t.Position.X, t.Position.Y, t.Position.Z, t.Orientation.X, t.Orientation.Y, t.Orientation.Z, t.Orientation.W);

    private static double Now(Session s) => s.Get<IGameTime>().FrameTime.TotalSeconds;

    /// <summary>No movement or jump input on the character (read only).</summary>
    private static bool Idle(Entity pilot) => pilot.Data.TryGet<CharacterPhysicsData>(out var p) && p.InputFB == 0 && p.InputLR == 0
        && p.DesiredActivity != CharacterPhysicsData.Activity.Jumping;

    /// <summary>
    /// 6.5-7: what the pilot stands on: true on the rigid core or on nothing (floating), false on an articulated member or
    /// anything else. A piston or rotor platform slides a character natively (as in the plain game): never pinned or judged.
    /// </summary>
    private static bool OnCore(Entity pilot)
    {
        if (!pilot.Data.TryGet<CharacterSupportData>(out var sd))
            return true;
        for (int i = 0; i < sd.CharacterContacts.Count; i++)
            if (sd.CharacterContacts[i].IsSupportContact && !SubspaceTransit.InCore(sd.CharacterContacts[i].Entity))
                return false;
        return true;
    }

    /// <summary>The character's speed relative to a grid's physics velocity.</summary>
    private static double RelativeSpeed(Entity pilot, Entity grid) =>
        ((pilot.Data.TryGet<RigidBodyData>(out var c) ? c.LinearVelocity : default) - (grid.Data.TryGet<RigidBodyData>(out var g) ? g.LinearVelocity : default)).Length();

    private static int OtherCharacters(Session server, Entity pilot)
    {
        var identities = server.SessionComponents.TryGet<IdentitiesSessionComponent>();
        int count = 0;
        foreach (Entity c in server.GetEntitiesOfType<CharacterComponent>())
        {
            if (c == pilot || !Alive(c)) continue;
            // IsNPC(Entity) follows the top-level parent. A seat's owner need not
            // be the character's owner. Use the character's own identity here.
            bool npc = c.TryGet<OwnershipComponent>()?.Owner is { } owner && identities?.IsNPC(owner) == true;
            // The game's mission triggers also identify scripted NPCs this way. It counts whoever owns the character: one
            // spawned without an owner is given to the default player (OwnershipComponent.Init).
            if (FreePilotCheck.BlocksC7(npc, c.TryGet<BehaviorTreeComponent>() != null))
                count++;
        }
        return count;
    }

    private static double OutsideBy(Run r, Vector3D position)
    {
        double best = double.PositiveInfinity;
        foreach (var g in r.Grids)
            if (g.Data.TryGet<BoundingBoxData>(out var bounds))
            {
                var l = WorldTransform.TransformInv(position, g.Data.GetWorldTransform());
                var b = bounds.BoundingBox;
                best = Math.Min(best, Passengers.OutsideBy([([b.Min.X, b.Min.Y, b.Min.Z], [b.Max.X, b.Max.Y, b.Max.Z])], l.X, l.Y, l.Z));
            }
        return best;
    }

    // ------------------------------------------------------------------ relocation continuation

    /// <summary>
    /// C6, C7 and C8 in the relocation continuation, before any write. <paramref name="slot"/>: this continuation runs at
    /// the shared-motion slot (false: the Teleport phase, where a free pilot is never written).
    /// </summary>
    public static (SeatStep Step, string? Reason) BeforeWrite(Session server, bool slot)
    {
        if (_run is not { } r || !ReferenceEquals(server, r.Server))
            return (SeatStep.Relocate, null);
        var faults = AutotestDriver.Faults;
        double now = Now(server);
        bool present = server.IsEntityInScene(r.Pilot);
        bool alive = present && Alive(r.Pilot) && faults?.PaxDead(now) != true;
        int others = OtherCharacters(server, r.Pilot) + (faults?.PaxForeign(now) == true ? 1 : 0);
        bool free = present && Unseated(r.Pilot);
        bool pending = present && (Pending(r.Pilot) || (free && faults?.PaxPending(now) == true));
        // not "unseated since the last postfix": a native request outside the seat job (the autotest's) unseats in the
        // postfix and places the pilot in the next tick, which must be held too (live: 38 m strand without it)
        var (step, reason) = FreePilotCheck.Before(alive, present, others, pending, free, slot && r.Unsupported == null, r.HeldRun,
            justUnseated: free && r.HoldNextFree);
        if (!free)
            r.HoldNextFree = true;
        else if (step == SeatStep.Hold)
            r.HoldNextFree = false;
        if (step == SeatStep.Hold)
        {
            r.HeldRun++;
            r.Stats.Holds++;
            r.Stats.MaxHeldRun = Math.Max(r.Stats.MaxHeldRun, r.HeldRun);
            DiagLog.Event("pax.free", $"step=hold run={r.HeldRun} pending={pending} free={free} slot={slot}", r.Pilot.DEntity.ToString());
        }
        else
            r.HeldRun = 0;
        if (reason != null)
        {
            r.Stats.Failure ??= reason;
            DiagLog.Event("pax.free", $"step=exit-before-write reason={reason} alive={alive} present={present} others={others} pending={pending}", r.Pilot.DEntity.ToString());
        }
        return (step, reason);
    }

    /// <summary>Whether a staged final move may still be written at the exit (false: a pending unseat would be left behind).</summary>
    public static bool ExitMayMove(Session server) =>
        _run is not { } r || !server.IsEntityInScene(r.Pilot) || !Pending(r.Pilot);

    /// <summary>
    /// The carry, inside the relocation write after the grids (the same continuation): M applied to the free pilot's
    /// <c>SoftTransform</c>; velocity turned only. Returns a failure (C2, C3, duplicate) or null.
    /// </summary>
    public static string? Carry(Session server, in WorldTransform live, in WorldTransform target, Entity anchor, long tick, bool slot)
    {
        if (_run is not { } r || !ReferenceEquals(server, r.Server) || !server.IsEntityInScene(r.Pilot) || !Unseated(r.Pilot) || !Alive(r.Pilot))
            return null;
        if (!slot || r.Unsupported != null)
            return null;   // never written outside the slot; BeforeWrite held this tick
        var data = r.Pilot.Data;
        if (data.Has<EntityParentData>())
            return null;   // a native parent carries it (never twice); the postfix check ends the transit
        if (tick == r.LastCarryTick)
        {
            r.Stats.DoubleWrites++;
            DiagLog.Violation("passenger-carry", $"pilot {r.Pilot.DEntity} carried twice in tick {tick}");
            return "passenger carried twice in one tick";
        }
        var before = data.TryGet<SoftTransform>(out var soft) ? soft.Value : data.GetWorldTransform();
        // 6.5-7: a still pilot (no input, at rest on board) keeps its anchor-frame position in double precision. Read back
        // from physics each tick, it carries a small rounding error the next carry would keep: at transit speed it summed
        // into a steady slide (live: 0.08 m/s at Warp I, worse at Warp III). Orientation stays native (turning in place).
        var native = WorldTransform.TransformInv(before.Position, live);
        bool grounded = data.TryGet<CharacterPhysicsState>(out var state) && state.Supported;
        bool still = Idle(r.Pilot) && OnCore(r.Pilot) && RelativeSpeed(r.Pilot, anchor) < (grounded ? Passengers.PinSpeed : ActiveSpeed);
        double change = r.Pin is { } pin ? (native - pin).Length() : double.PositiveInfinity;
        if (Passengers.Pins(still, change))
        {
            before.Position = WorldTransform.Transform(r.Pin!.Value, live);
            r.Stats.Pinned++;
            r.Stats.MaxPinCorrection = Math.Max(r.Stats.MaxPinCorrection, change);
        }
        else
            r.Pin = still ? native : null;
        var moved = ShipAssembly.PoseAt(before, live, target);
        var turn = target.Orientation * Quaternion.Inverse(live.Orientation);
        var rb = data.TryGet<RigidBodyData>(out var v) ? v : default;
        var turned = new RigidBodyData(Vector3.Transform(rb.LinearVelocity, turn), Vector3.Transform(rb.AngularVelocity, turn));
        data.Teleport(moved);
        if (data.Has<SoftTransform>())
            data.Set(new SoftTransform { Value = moved });
        if (data.Has<RigidBodyData>())
            data.Set(turned);
        r.LastCarryTick = tick;
        r.Stats.Carried++;

        // C2: the anchor-frame pose across the write; C3: the velocity is the turned one
        var after = data.GetWorldTransform();
        var (position, angle) = Passengers.CarryError(Pose(live), Pose(before), Pose(anchor.Data.GetWorldTransform()), Pose(after));
        double injected = AutotestDriver.Faults?.PaxCarryError(Now(server)) ?? 0;   // fault injection: logged as an event, never a violation
        position += injected;
        var rbAfter = data.TryGet<RigidBodyData>(out var a) ? a : default;
        double velocity = Math.Max((rbAfter.LinearVelocity - turned.LinearVelocity).Length(), (rbAfter.AngularVelocity - turned.AngularVelocity).Length());
        r.Stats.MaxCarryError = Math.Max(r.Stats.MaxCarryError, position);
        r.Stats.MaxCarryAngle = Math.Max(r.Stats.MaxCarryAngle, angle);
        r.Stats.MaxVelocityError = Math.Max(r.Stats.MaxVelocityError, velocity);
        if (position > Passengers.CarryTolerance || angle > Passengers.CarryAngleTolerance)
        {
            string why = string.Create(CultureInfo.InvariantCulture, $"passenger carry inexact ({position:F4} m, {angle:F6} rad, C2)");
            if (injected == 0) DiagLog.Violation("passenger-C2", $"tick {tick}: {why}");
            return r.Stats.Failure ??= why;
        }
        if (velocity > AutotestCase.MaxVelocityError)
        {
            string why = string.Create(CultureInfo.InvariantCulture, $"passenger velocity changed by the carry ({velocity:F6} m/s, C3)");
            DiagLog.Violation("passenger-C3", $"tick {tick}: {why}");
            return r.Stats.Failure ??= why;
        }
        return null;
    }

    // ------------------------------------------------------------------ after each tick (postfix)

    /// <summary>
    /// The free pilot after this tick (C1, C4, C5, C6), and seat transitions. Continue while seated (the run's own seat
    /// checks apply then) or while free and on board.
    /// </summary>
    public static (FreeAction Action, string? Reason) AfterTick(Session server)
    {
        if (_run is not { } r || !ReferenceEquals(server, r.Server))
            return (FreeAction.Continue, null);
        bool present = server.IsEntityInScene(r.Pilot);
        bool free = present && Unseated(r.Pilot);
        if (free != r.WasFree)
        {
            if (free) r.Stats.Unseats++; else r.Stats.Reseats++;
            r.WasFree = free;
            DiagLog.Event("pax.free", $"step={(free ? "unseated" : "seated")} tick={SubspaceTransit.CurrentTick} phase={SubspaceTransit.Phase}", r.Pilot.DEntity.ToString());
        }
        if (free && r.Unsupported != null)
            return (FreeAction.Exit, $"pilot left the seat (free-pilot carriage unavailable: {r.Unsupported})");
        if (!present)
            return (FreeAction.Exit, "passenger not alive or gone (C6)");
        // C4 sample every tick, seated too: the stand-up tick is measured from the last seated pose (the native seat exit
        // places the pilot under 4 m from the seat; a lost carry shows as the ship's whole step, as it did live)
        var data = r.Pilot.Data;
        var world = data.GetWorldTransform();
        var anchor = Pose(r.Grids[0].Data.GetWorldTransform());
        var local = Pose(world).In(anchor);
        double movement = r.LastLocal is { } last ? RigidPose.Distance(local, last) : 0;
        r.LastLocal = local;
        if (!free)
        {
            (r.Pin, r.RestFrom) = (null, null);
            r.HoldNextFree = true;
            return (FreeAction.Continue, null);
        }
        var faults = AutotestDriver.Faults;
        double now = Now(server);
        double strand = faults?.PaxStrand(now) ?? 0;   // fault injection: never a violation
        movement += strand;
        double outside = OutsideBy(r, world.Position) + (faults?.PaxOutside(now) ?? 0);
        r.Stats.MaxMove = Math.Max(r.Stats.MaxMove, movement);
        // C10: standing still on the rigid core (no input, supported, slower than walking), the pilot must not slide relative
        // to the ship. On an articulated platform it is logged (pax.rest) but not judged: the native slide is the game's own.
        // Measured on the native read-back, so it sees whatever the carry left; judged by the autotest, not a stop.
        var at = new Vector3D(local.X, local.Y, local.Z);
        bool hasState = data.TryGet<CharacterPhysicsState>(out var ps);
        bool standing = Idle(r.Pilot) && hasState && ps.Supported
            && RelativeSpeed(r.Pilot, r.Grids[0]) < Passengers.RestSpeed;
        bool core = OnCore(r.Pilot);
        if (standing && r.RestFrom is { } from && core == r.RestOnCore)
        {
            r.RestTicks++;
            if (core)
                r.Stats.MaxRestDrift = Math.Max(r.Stats.MaxRestDrift, (at - from).Length());
            if (r.RestTicks % 60 == 0)
                LogRest(r, data, ps, (at - from).Length(), "standing");
        }
        else if (standing)
            (r.RestFrom, r.RestTicks, r.RestPinned, r.RestOnCore) = (at, 0, r.Stats.Pinned, core);
        else if (r.RestFrom is { } end)
        {
            if (r.RestTicks >= 10)
                LogRest(r, data, ps, (at - end).Length(), "ended");
            r.RestFrom = null;
        }
        if (double.IsFinite(outside))
            r.Stats.MaxOutside = Math.Max(r.Stats.MaxOutside, outside);
        var seat = Seatable(r.Pilot)?.CurrentSeat;
        bool seatedElsewhere = seat != null && (seat.Parent == null || !r.Members.Contains(seat.Parent.DEntity));
        bool other = false;
        if (data.TryGet<CharacterSupportData>(out var support))
            for (int i = 0; i < support.CharacterContacts.Count; i++)
            {
                ref var c = ref support.CharacterContacts[i];
                if (c.IsSupportContact && !r.Members.Contains(c.Entity))
                    other = true;
            }
        bool alive = Alive(r.Pilot) && faults?.PaxDead(now) != true;
        var result = FreePilotCheck.After(alive, seatedElsewhere, data.Has<EntityParentData>(), other, movement, outside);
        if (result.Action == FreeAction.Violation && strand == 0)
            DiagLog.Violation("passenger-C4", $"tick {SubspaceTransit.CurrentTick}: {result.Reason}");
        if (result.Reason != null)
        {
            r.Stats.Failure ??= result.Reason;
            DiagLog.Event("pax.free", string.Create(CultureInfo.InvariantCulture,
                $"step=check action={result.Action} reason={result.Reason} movement={movement:F3} outsideBy={outside:F2} otherSupport={other}"), r.Pilot.DEntity.ToString());
        }
        return result;
    }

    // C10 diagnosis: one standing stretch (what the pilot stood on, and every velocity that could move it)
    private static void LogRest(Run r, DEntityContext data, in CharacterPhysicsState ps, double drift, string step)
    {
        var v = data.TryGet<RigidBodyData>(out var rb) ? rb.LinearVelocity : default;
        bool supported = data.TryGet<CharacterSupportData>(out var sd);
        var surface = sd.SupportingSurface;
        string on = "none";
        if (supported)
            for (int i = 0; i < sd.CharacterContacts.Count; i++)
                if (sd.CharacterContacts[i].IsSupportContact) { on = sd.CharacterContacts[i].Entity.ToString(); break; }
        DiagLog.Event("pax.rest", string.Create(CultureInfo.InvariantCulture,
            $"step={step} core={r.RestOnCore} ticks={r.RestTicks} drift={drift:F4} rate={drift * 60 / Math.Max(1, r.RestTicks):F4} on={on} state={ps.State} " +
            $"relSpeed={RelativeSpeed(r.Pilot, r.Grids[0]):F4} v=({v.X:F4},{v.Y:F4},{v.Z:F4}) ground={ps.GroundVelocity.Length():F4} " +
            $"surface={surface.SurfaceLinearVelocity.Length():F4} dynamic={surface.IsSurfaceDynamic} pinned={r.Stats.Pinned - r.RestPinned} " +
            $"phase={SubspaceTransit.Phase}"), r.Pilot.DEntity.ToString());
    }

    /// <summary>The single-grid transit must arm the shared-motion slot from now on (latched by the caller).</summary>
    public static bool NeedsSlot => _run is { Unsupported: null } r && Unseated(r.Pilot);

    /// <summary>Clearance margin while the pilot is free (route sweep, planetary bounds): the C5 boundary.</summary>
    public static double Margin => Free ? Passengers.BoundaryMargin : 0;

    public static void MarkLatched()
    {
        if (_run is { } r && !r.Stats.Latched)
        {
            r.Stats.Latched = true;
            DiagLog.Event("pax.free", $"step=latch tick={SubspaceTransit.CurrentTick} slot=shared-motion", r.Pilot.DEntity.ToString());
        }
    }

    /// <summary>
    /// An unseated player character moving (or on jetpack) now: an I6 window ends Incomplete ("passenger activity") and
    /// a rest-reference window is disturbed (rejected, never used to recalibrate). Physics checks are never disabled.
    /// </summary>
    public static bool Activity(Session server)
    {
        try
        {
            var characters = new List<Entity>();
            if (!server.TryFillAliveCharacters(characters))
                return false;
            foreach (var c in characters)
                if (Unseated(c) && (c.Data.Has<CharacterMovementComponent.JetpackModeData>() ||
                    (c.Data.TryGet<RigidBodyData>(out var rb) && rb.LinearVelocity.Length() > ActiveSpeed)))
                    return true;
            return false;
        }
        catch (Exception) { return false; }
    }
}
