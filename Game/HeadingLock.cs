using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Movement;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Movement;
using Keen.Game2.Simulation.WorldObjects.Movement;
using Keen.Game2.Simulation.WorldObjects.Shared.Movement;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.Library.Mathematics;
using SE2Core;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// Subspace Transit Phase 4A/4C: flight input lock through the native gyro and thrust jobs, for the warping grid only.
/// <list type="bullet">
/// <item>Pilot rotation reaches the grid as <c>AngularControlData</c> (or <c>TargetControlData</c> in reticle
/// mode), synced from the client. The gyro job reads a copy each frame. For the locked grid that copy targets
/// zero angular velocity (or the locked orientation), so the gyros damp rotation instead of following input.</item>
/// <item>The stored control data is never written: camera, free-look, zoom and UI input are untouched, and
/// releasing the lock restores the pilot's live input on the next gyro frame.</item>
/// <item>Phase 4C: the thrust job is skipped for the locked grid and its active thrust is cleared, so WASD, dampeners and
/// pilot thrust do nothing. Both jobs are native, so the lock holds from the commit tick on.</item>
/// <item>During transit the staged transform also carries the locked orientation every tick.</item>
/// <item>Moving-engagement fix (6.5-8): the thrust hold covers every grid of the committed assembly, not only the cockpit's.
/// A docked or merged member's own thrusters (pilot thrust and dampeners) otherwise kept pushing the shared body after the
/// transit zeroed it: the first relocation tick then broke I4 (live: 0.07-0.37 m/s after engaging from flight).</item>
/// <item>Fix after 6D-0: in reticle steering the client's <c>CockpitInputHandlerComponent.ComputeReticlePositioning</c>
/// integrates mouse yaw and pitch into the grid's stored world-space <c>TargetControlData.TargetOrientation</c> every
/// frame (synced to the server). The gyro override above changes only the job's copy, so the stored target drifted
/// and the gyros turned the ship toward it after release. While locked, the client now stores the grid's own
/// orientation after every reticle update (the native neutral value, as <c>AddTargettingData</c>): nothing accumulates
/// and nothing is replayed. Input, camera and free-look handling are untouched; outside the lock it does nothing.</item>
/// </list>
/// </summary>
internal static class HeadingLock
{
    private sealed record Lock(DEntity Grid, Quaternion Orientation, DEntity[] Members);

    private static Feature _feature = null!;
    private static Lock? _lock;
    public static long Overrides, ThrustOverrides, MemberThrustOverrides, Engaged, Released;
    private static readonly HashSet<DEntity> _memberLogged = [];   // members whose held thrust was logged this lock
    private static DEntity _lastGrid;   // server grid of the last lock, for the release reading
    private static readonly object Gate = new();
    private static double _prevented, _maxStep;   // client: target drift removed while locked, deg (sum, largest frame)
    private static long _resets;

    public static bool On => _feature.On;
    public static bool Active => Volatile.Read(ref _lock) != null;

    public static void Declare(Feature warp)
    {
        _feature = Feature.Define("Warp heading lock", feature =>
        {
            feature.Prefix(typeof(GridGyroscopesComponent), "ComputeTorqueAngular", typeof(HeadingLock), nameof(HoldAngular));
            feature.Prefix(typeof(GridGyroscopesComponent), "ComputeTorqueTarget", typeof(HeadingLock), nameof(HoldTarget),
                pick: m => m.GetParameters().Any(p => p.ParameterType == typeof(TargetControlData)));
            feature.Prefix(typeof(ThrustComponent), "ComputeThrust", typeof(HeadingLock), nameof(HoldThrust));
            feature.Postfix("Keen.Game2.Client.GameSystems.PlayerControl.PlayerInput.InputHandlers.CockpitInputHandlerComponent",
                "ComputeReticlePositioning", typeof(HeadingLock), nameof(HoldReticle));
        }, warp);
    }

    /// <param name="members">Every grid of the committed assembly (the cockpit's grid included): thrust held on all.</param>
    public static void Engage(DEntity grid, Quaternion orientation, DEntity[] members)
    {
        lock (Gate)
        {
            (_prevented, _maxStep, _resets) = (0, 0, 0);
            _memberLogged.Clear();
        }
        _lastGrid = grid;
        Volatile.Write(ref _lock, new Lock(grid, orientation, members));
        Engaged++;
        DiagLog.Event("heading.lock", "", grid.ToString());
    }

    public static void Release(string reason)
    {
        if (Interlocked.Exchange(ref _lock, null) is not { } released)
            return;
        Released++;
        var r = Reticle();
        DiagLog.Event("heading.release", string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"reason={reason} overrides={Interlocked.Read(ref Overrides)} thrustOverrides={Interlocked.Read(ref ThrustOverrides)} memberThrustOverrides={Interlocked.Read(ref MemberThrustOverrides)} " +
            $"targetOffset={r.OffsetDeg:F3} reticlePrevented={r.PreventedDeg:F2} reticleMaxStep={r.MaxStepDeg:F3} reticleResets={r.Resets}"), released.Grid.ToString());
    }

    /// <summary>
    /// The server's stored reticle target of the last locked grid against its orientation now (deg; NaN without reticle
    /// steering): what the gyros would turn toward once released. With the client reset it stays near 0.
    /// </summary>
    public static (double OffsetDeg, double PreventedDeg, double MaxStepDeg, long Resets) Reticle()
    {
        double offset = double.NaN;
        try
        {
            if (Sessions.Server?.Scene is { } scene && _lastGrid != default)
            {
                var d = new DEntityContext(scene, _lastGrid);
                if (d.TryGet<TargetControlData>(out var t))
                    offset = Degrees(t.TargetOrientation, d.GetWorldTransform().Orientation);
            }
        }
        catch (Exception) { }   // grid gone: not readable
        lock (Gate)
            return (offset, _prevented, _maxStep, _resets);
    }

    private static double Degrees(Quaternion a, Quaternion b) =>
        2 * Math.Acos(Math.Min(1, Math.Abs((double)a.X * b.X + (double)a.Y * b.Y + (double)a.Z * b.Z + (double)a.W * b.W))) * 180 / Math.PI;

    // Client reticle job (runs only for the local player's observed cockpit). shortcut: any locked warp counts as this
    // cockpit's grid, true in single-player Creative where the lock is always the local pilot's; key it by grid for multiplayer.
    private static void HoldReticle(CubeBlockComponent ____observedBlock)
    {
        if (Volatile.Read(ref _lock) == null || ____observedBlock?.Grid is not { } grid || !grid.Data.TryGet<TargetControlData>(out var target))
            return;
        var orientation = grid.Data.GetWorldTransform().Orientation;
        double step = Degrees(target.TargetOrientation, orientation);
        target.TargetOrientation = orientation;
        grid.Data.Set(target);
        lock (Gate)
        {
            _prevented += step;
            _maxStep = Math.Max(_maxStep, step);
            _resets++;
        }
    }

    public static string Stat() => $"active={Active} engaged={Engaged} released={Released} overrides={Interlocked.Read(ref Overrides)} thrust={Interlocked.Read(ref ThrustOverrides)}";

    // Gyro jobs run on worker threads: read the lock once; change only this call's argument copy.
    private static void HoldAngular(DEntity grid, ref AngularControlData angularData)
    {
        if (ReleaseProbe.Watching(grid))   // diagnostics: the stored target the job received, before any override
            ReleaseProbe.Gyro(grid, "angular", Volatile.Read(ref _lock)?.Grid == grid, $"angTarget=({angularData.TargetAngularVelocity.X:G4},{angularData.TargetAngularVelocity.Y:G4},{angularData.TargetAngularVelocity.Z:G4})");
        if (Volatile.Read(ref _lock) is { } held && held.Grid == grid)
        {
            angularData.TargetAngularVelocity = Vector3.Zero;
            Interlocked.Increment(ref Overrides);
        }
    }

    // Skips the original: no pilot or dampener thrust is computed, and last frame's active thrust is cleared.
    private static bool HoldThrust(DEntity entity, EntityData<ActiveThrustData> activeThrustData, Writable<VoluntaryThrustData> voluntaryThrustData)
    {
        var held = Volatile.Read(ref _lock);
        bool member = held != null && held.Grid != entity && Array.IndexOf(held.Members, entity) >= 0;
        if (ReleaseProbe.Watching(entity))
            ReleaseProbe.Gyro(entity, "thrust", held != null && (held.Grid == entity || member), "");
        if (held == null || (held.Grid != entity && !member))
            return true;
        if (member)
        {
            // evidence: the member thrust the hold removed (last native frame), once per member and lock (worker thread)
            if (activeThrustData.TryReadFrom(entity, out var active) && active.ComputedThrustPerFrame != Vector3.Zero)
            {
                bool first;
                lock (Gate)
                    first = _memberLogged.Add(entity);
                if (first)
                    DiagLog.Event("heading.member-thrust", string.Create(System.Globalization.CultureInfo.InvariantCulture,
                        $"newtons={active.ComputedThrustPerFrame.Length() * 60:F0}"), entity.ToString());
            }
            Interlocked.Increment(ref MemberThrustOverrides);
        }
        else
            Interlocked.Increment(ref ThrustOverrides);
        activeThrustData.TryRemoveFrom(entity);
        voluntaryThrustData.WritableValue = default;
        return false;
    }

    private static void HoldTarget(DEntity grid, ref TargetControlData targetData)
    {
        if (ReleaseProbe.Watching(grid))
            ReleaseProbe.Gyro(grid, "target", Volatile.Read(ref _lock)?.Grid == grid,
                $"orientation=({targetData.TargetOrientation.X:G4},{targetData.TargetOrientation.Y:G4},{targetData.TargetOrientation.Z:G4},{targetData.TargetOrientation.W:G4}) input=({targetData.ControlInputVector.X:G4},{targetData.ControlInputVector.Y:G4},{targetData.ControlInputVector.Z:G4}) operable={targetData.Operable}");
        if (Volatile.Read(ref _lock) is { } held && held.Grid == grid)
        {
            targetData.TargetOrientation = held.Orientation;
            Interlocked.Increment(ref Overrides);
        }
    }
}
