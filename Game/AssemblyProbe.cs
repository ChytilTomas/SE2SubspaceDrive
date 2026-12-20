using System.Globalization;
using System.Reflection;
using System.Text;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Data;
using SE2Core;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// Phase 6B velocity investigation, diagnostics only: bounded <c>assembly.sample</c> events with each grid's linear and
/// angular velocity, the native previous-velocity state the shared-motion impulse is computed from, the error from its
/// commanded pose, the predicted group velocity change and the worst members. Phases:
/// <list type="bullet">
/// <item><c>pre</c>/<c>post</c>: inside the Teleport continuation, before and after the relocation write (before physics).</item>
/// <item><c>tick</c>: the Scene.Tick postfix of the same tick (after the physics step); <c>deviation</c>: each 0.5 m step of the anchor deviation.</item>
/// <item><c>exit-pre</c>/<c>exit-post</c>: around the exit write; <c>after</c>: the next postfixes, before the settle zeroing.</item>
/// <item><c>migrate</c>: the postfixes of ticks N..N+2, N being the tick of a Havok cluster migration during the warp.</item>
/// <item><c>charge</c>: once at each charge start; <c>idle</c>: every 30th tick of the post-exit idle window and its end (I6).</item>
/// </list>
/// Postfix samples of probe builds add <c>havok.motion</c> (I1-I3 verdicts) and <c>havok.queue</c> (shared-motion work
/// queues). At most <see cref="Cap"/> samples per transit and <see cref="IdleCap"/> per idle window.
/// Reads only. Any error disables it for the launch; it never reaches the transit.
/// </summary>
internal static class AssemblyProbe
{
    private const int Cap = 160, IdleCap = 20, After = 12, Every = 30, MigrateBurst = 3;
    private const string PreviousName = "Keen.VRage.Physics.Havok.MotionSharing.PreviousRigidBodyData";

    private static int _left = Cap, _idleLeft, _after, _burst;
    private static long _relocations, _sampledTick = -1;
    private static double _mark;
    private static bool _faulted;
    private static Entity[] _tail = [];
    private static RelativeTransform[] _tailOffsets = [];
    private static WorldTransform _tailTarget;
    private static MethodInfo? _tryPrevious;
    private static FieldInfo? _prevLinear, _prevAngular;
    private static bool _resolved;

    /// <summary>Tick whose relocation was sampled: the postfix of that tick takes the matching <c>tick</c> sample.</summary>
    public static long SampledTick => _sampledTick;

    public static void Begin()
    {
        _left = Cap;
        _relocations = 0;
        _sampledTick = -1;
        _mark = 0.5;
        _after = 0;
        _burst = 0;
        _tail = [];
    }

    /// <summary>Havok MigrateBodies prefix (any thread) during a warp: sample this tick's postfix and the next two.</summary>
    public static void Migrated() => Volatile.Write(ref _burst, MigrateBurst);

    /// <summary>Postfix: true while a migration burst runs.</summary>
    public static bool TakeBurst()
    {
        int left = Volatile.Read(ref _burst);
        return left > 0 && Interlocked.CompareExchange(ref _burst, left - 1, left) == left;
    }

    /// <summary>Teleport continuation: true when this relocation is sampled (first three, then every 30th).</summary>
    public static bool WantRelocation(long tick)
    {
        bool want = ++_relocations <= 3 || _relocations % Every == 0;
        if (want)
            _sampledTick = tick;
        return want;
    }

    /// <summary>Postfix: true once per 0.5 m step of the anchor deviation.</summary>
    public static bool DeviationStep(double deviation)
    {
        if (!(deviation >= _mark))
            return false;
        while (deviation >= _mark)
            _mark += 0.5;
        return true;
    }

    /// <summary>After the exit write: sample the next postfixes (settle and after it) for these members.</summary>
    public static void Tail(Entity[] grids, RelativeTransform[] offsets, in WorldTransform final)
    {
        _tail = grids;
        _tailOffsets = offsets;
        _tailTarget = final;
        _after = After;
    }

    /// <summary>Start of every server postfix, before the settle zeroing.</summary>
    public static void TickTail(Func<Entity, bool> inScene, bool settling, Func<IPhysics> physics)
    {
        if (_after <= 0 || _tail.Length == 0)
            return;
        int k = After - _after-- + 1;
        Sample("after", _tail, _tailOffsets, _tailTarget, inScene, $"k={k} settling={settling}", physics());
        if (_after == 0)
            _tail = [];
    }

    /// <summary>Charge start (postfix): the assembly at rest or in normal flight before the warp. Once per charge.</summary>
    public static void ChargeSample(Entity[] grids, Func<Entity, bool> inScene, IPhysics physics, string extra)
    {
        if (grids.Length > 0 && inScene(grids[0]))
            Take("charge", grids, [], grids[0].Data.GetWorldTransform(), inScene, extra, physics);
    }

    /// <summary>Released settle: a new idle window (I6) begins.</summary>
    public static void BeginIdle() => _idleLeft = IdleCap;

    /// <summary>Idle window postfix: every 30th sample of the window and its last one, within the idle cap.</summary>
    public static void IdleSample(Entity[] grids, Func<Entity, bool> inScene, IPhysics physics, int samples, bool last, string extra)
    {
        if (_idleLeft <= 0 || grids.Length == 0 || !(last || samples % Every == 0))
            return;
        _idleLeft--;
        Take("idle", grids, [], grids[0].Data.GetWorldTransform(), inScene, extra, physics);
    }

    /// <param name="physics">Postfix samples only (after the tick's physics update): enables the gated Havok motion read.</param>
    public static void Sample(string phase, Entity[] grids, RelativeTransform[] offsets, in WorldTransform anchorCommand,
        Func<Entity, bool> inScene, string extra, IPhysics? physics = null)
    {
        if (_left <= 0)
            return;
        _left--;
        Take(phase, grids, offsets, anchorCommand, inScene, extra, physics);
    }

    // Without offsets (charge, idle) the commanded pose of every member is the anchor's: err is then its distance from the anchor.
    private static void Take(string phase, Entity[] grids, RelativeTransform[] offsets, in WorldTransform anchorCommand,
        Func<Entity, bool> inScene, string extra, IPhysics? physics)
    {
        if (_faulted || grids.Length == 0)
            return;
        try
        {
            var members = new List<MemberMotion>();
            var sb = new StringBuilder();
            Vector3D massCom = default, massVelocity = default;   // mass-weighted DCS member sums, for the Havok comparison
            double massSum = 0;
            for (int i = 0; i < grids.Length; i++)
            {
                var grid = grids[i];
                if (!inScene(grid))
                {
                    sb.Append(CultureInfo.InvariantCulture, $"{grid.DEntity} gone;");
                    continue;
                }
                var data = grid.Data;
                var pose = data.GetWorldTransform();
                var commanded = i == 0 || i >= offsets.Length ? anchorCommand : offsets[i] * anchorCommand;
                double error = (pose.Position - commanded.Position).Length();
                var body = data.TryGet<RigidBodyData>(out var rb) ? rb : default;
                var (pl, pa, hasPrevious) = Previous(data);
                bool hasMass = data.TryGet<RigidBodyMassProperties>(out var mp);
                double mass = hasMass && mp.InvMass > 0 ? 1.0 / mp.InvMass : 0;
                // Member centre of mass, relative to the commanded anchor position: offline rigid-body fits.
                var comWorld = WorldTransform.Transform((Vector3D)(hasMass ? mp.CenterOfMass : Vector3.Zero), in pose);
                var com = comWorld - anchorCommand.Position;
                massCom += comWorld * mass;
                massVelocity += (Vector3D)body.LinearVelocity * mass;
                massSum += mass;
                members.Add(new MemberMotion(grid.DEntity.ToString(), mass, D(body.LinearVelocity), hasPrevious ? D(pl) : D(body.LinearVelocity), error));
                sb.Append(CultureInfo.InvariantCulture,
                    $"{grid.DEntity} err={error:F3} v={V(body.LinearVelocity)} w={V(body.AngularVelocity)} " +
                    $"pv={(hasPrevious ? V(pl) : "n/a")} pw={(hasPrevious ? V(pa) : "n/a")} cm=({com.X:F2},{com.Y:F2},{com.Z:F2});");
            }
            var dv = AssemblyMotion.PredictedDelta(members);
            var (fastest, farthest) = AssemblyMotion.Worst(members);
            DiagLog.Event("assembly.sample", string.Create(CultureInfo.InvariantCulture,
                $"phase={phase} {extra} worstSpeed={fastest?.Id ?? "none"}:{(fastest is { } f ? AssemblyMotion.Length(f.Velocity) : 0):F3} " +
                $"worstErr={farthest?.Id ?? "none"}:{farthest?.Error ?? 0:F3} dvPred={(dv == null ? "n/a" : $"({dv[0]:F3},{dv[1]:F3},{dv[2]:F3})")} members=[{sb}]"),
                grids[0].DEntity.ToString());
#if HAVOK_PROBE
            if (physics != null)
            {
                // I1-I3 in every postfix sample; a sample that cannot be read is logged unmeasured, never skipped silently.
                var reading = massSum > 0 && inScene(grids[0]) && grids[0].Data.TryGet<RigidBodyData>(out var anchorBody)
                    ? HavokMotionProbe.Read(physics, grids, inScene, massCom / massSum, massVelocity / massSum, anchorBody.AngularVelocity, massSum)
                    : new HavokMotionProbe.Reading("probe=skip reason=no member mass or anchor body", "unmeasured", "unmeasured", "unmeasured");
                DiagLog.Event("havok.motion", $"phase={phase} {extra} grids={grids.Length} i1={reading.I1} i2={reading.I2} i3={reading.I3} {reading.Text}", grids[0].DEntity.ToString());
                DiagLog.Event("havok.queue", $"phase={phase} {extra} {HavokMotionProbe.Queues(physics)}", grids[0].DEntity.ToString());
                if (reading.I1 == "fail" || reading.I2 == "fail" || reading.I3 == "fail")
                    DiagLog.Violation("invariant-I1-I3", $"phase={phase} {extra} i1={reading.I1} i2={reading.I2} i3={reading.I3}");
            }
#endif
        }
        catch (Exception ex)
        {
            _faulted = true;
            Log.Write($"Assembly probe disabled after an error: {ex.GetType().Name}: {ex.Message}");
        }
    }

    // PreviousRigidBodyData is internal to VRage.Physics; read by reflection (diagnostics only, sampled, bounded).
    private static (Vector3 Linear, Vector3 Angular, bool Ok) Previous(DEntityContext data)
    {
        if (!_resolved)
        {
            _resolved = true;
            var type = typeof(RigidBodyData).Assembly.GetType(PreviousName);
            _tryPrevious = type == null ? null : typeof(DEntityContext).GetMethods()
                .FirstOrDefault(m => m.Name == "TryGet" && m.IsGenericMethodDefinition && m.GetParameters() is [{ ParameterType.IsByRef: true }])
                ?.MakeGenericMethod(type);
            _prevLinear = type?.GetField("LinearVelocity");
            _prevAngular = type?.GetField("AngularVelocity");
            if (_tryPrevious == null || _prevLinear == null || _prevAngular == null)
                Log.Write("Assembly probe: previous-velocity state not readable in this build; sampled as n/a.");
        }
        if (_tryPrevious == null)
            return (default, default, false);
        object?[] args = [null];
        if (_tryPrevious.Invoke(data, args) is not true || args[0] is not { } boxed)
            return (default, default, false);
        return ((Vector3)_prevLinear!.GetValue(boxed)!, (Vector3)_prevAngular!.GetValue(boxed)!, true);
    }

    private static double[] D(Vector3 v) => [v.X, v.Y, v.Z];
    // G4 keeps the micro-velocities before the growth readable (2.6E-05), and large ones to 4 digits.
    private static string V(Vector3 v) => string.Create(CultureInfo.InvariantCulture, $"({v.X:G4},{v.Y:G4},{v.Z:G4})");
}
