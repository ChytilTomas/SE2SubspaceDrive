using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Movement;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Movement;
using Keen.Game2.Simulation.WorldObjects.Movement;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.GameSystems.GameTimes;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics.Data;
using SE2Core;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// Phase 6B release diagnostics, reads only: where does the small motion that follows the heading-lock release come from.
/// <list type="bullet">
/// <item><c>rest.baseline</c> (at each charge press): the last full 10 s of the controlled assembly at rest, before any warp.
/// <c>native.stop</c>: 10 s after the assembly came to rest from ordinary flight (above 1 m/s, down to 0.05 m/s, no input).
/// Both are what the game does by itself, to compare with the release.</item>
/// <item><c>rel.sample</c>: from the settle until 10 s after the release, per tick for the first 12 ticks after the release,
/// then every 30th. Each carries the split of the assembly motion (linear at the centre of mass, angular, member tangential
/// from rotation, residual the rigid model does not explain) and, per grid, the control state: stored angular target,
/// target orientation error, flight input, dampener state, thrust and the computed gyroscope impulse.
/// <c>gyro.args</c>: the arguments the native gyro and thrust jobs received (worker threads, queued, bounded), with
/// whether the heading lock was holding them. <c>rel.summary</c>: the whole window (peak, reversals, last time above the I6 limits).</item>
/// </list>
/// Nothing here writes game data or changes a job argument. Any error disables it for the launch.
/// </summary>
internal static class ReleaseProbe
{
    private const double Window = 10, MovingAbove = 1, RestBelow = 0.05;
    private const int Before = 8, Detail = 12, Every = 30, GyroCap = 160;

    private sealed class Watch(Session session, Entity[] grids, int engagement)
    {
        public readonly Session Session = session;
        public readonly Entity[] Grids = grids;
        public readonly DEntity[] Ids = [.. grids.Select(g => g.DEntity)];
        public readonly int Engagement = engagement;
        public int Ticks;              // server postfixes since the settle began
        public int ReleaseAt = -1;     // value of Ticks at the release, -1 before it
        public string Outcome = "pending";
        public MotionTrace? Trace;
        public int Logged;
    }

    private sealed class RestState
    {
        public Entity[]? Grids;
        public long Ticks;
        public bool Moving;
        public MotionTrace Window = new(0);
        public MotionTrace? Last;
        public MotionTrace? Stop;
        public bool Disturbed;          // speed or pilot input broke a window since this state began
        public BaselineKey? StartKey;   // the assembly when the current rest window began
        public JointKey[]? Joints;      // mechanical blocks at the last once-a-second reading
        public bool SkipWindow;         // the current window began with the native stop: it is the stop, not a rest window
    }

    /// <summary>A complete native stop and the assembly it was recorded on, kept across warps and cancelled charges while the assembly is unchanged.</summary>
    private sealed record KeptStop(BaselineKey Key, RestBaseline Baseline);

    private static Watch? _watch;
    private static RestState? _rest;
    private static readonly ConcurrentQueue<string> _gyro = new();
    private static int _gyroTaken;
    private static (Entity[]? Grids, (RestBaseline? Baseline, string? Why) Result, RestBaseline? Stop) _baseline;
    private static KeptStop? _stopKept;
    private static int _warps;                 // warps engaged this session (provenance of every reference window)
    private static Entity[]? _lastGrids;          // the assembly the rest observer last found
    private static ReferenceEnvelope? _env;   // the native rest reference (largest of the complete rest windows), frozen at the first warp
    private static Session? _server;   // the last server ticked: Charge and the autotest gate read the assembly through it
    private static bool _faulted;
    private static MethodInfo? _tryGyro;
    private static FieldInfo? _gyroImpulse;
    private static bool _resolved;

    /// <summary>The settle began (exit requested): observe this assembly until 10 s after the release.</summary>
    public static void Begin(Session session, Entity[] grids, int engagement)
    {
        _rest = null;
        _warps++;
        if (_env is { Frozen: false } env)
        {
            env.Freeze();
            DiagLog.Event("reference.frozen", $"windows={env.Count} {Maxima(env)} why=first warp engaged: no later observation can enlarge it");
        }
        _gyroTaken = 0;
        while (_gyro.TryDequeue(out _)) { }
        Volatile.Write(ref _watch, new Watch(session, grids, engagement));
    }

    /// <summary>The heading lock was released (after the settle's last zero write of this tick).</summary>
    public static void Released(string outcome)
    {
        if (Volatile.Read(ref _watch) is { } w)
        {
            w.ReleaseAt = w.Ticks;
            w.Outcome = outcome;
            w.Trace = null;
        }
    }

    public static void Stop() => Volatile.Write(ref _watch, null);

    /// <summary>Phase 6C autotest: the native rest reference holds enough complete windows for I6 (the suite waits for it before a warp).</summary>
    public static bool ReferenceReady => _env is { Ready: true };

    public static int ReferenceWindows => _env?.Count ?? 0;

    /// <summary>A charge was pressed: close the watch and take the native references (rest envelope, kept stop) of the controlled assembly.</summary>
    public static void Charge(double now)
    {
        _baseline = default;
        if (Volatile.Read(ref _watch) is { } w)
            End(w, "charge");
        if (_rest is { } r)
        {
            if (r.Stop is { Samples: > 0 } stop)
                DiagLog.Event("native.stop", $"end=charge {stop.Text}");
            r.Stop = null;
            var trace = r.Last ?? r.Window;
            DiagLog.Event("rest.baseline", $"complete={(r.Last != null).ToString().ToLowerInvariant()} grids={r.Grids?.Length ?? 0} {trace.Text}", r.Grids?[0].DEntity.ToString() ?? "");
        }
        else
            DiagLog.Event("rest.baseline", "complete=false why=no observed rest window (the observer restarts after a warp; the frozen reference does not need it)");
        // The rest observer is reset by every warp, so a charge right after one has no grids of its own: the last assembly seen
        // stands in, and the reference and the kept stop still check it against its key.
        var grids = _rest?.Grids ?? _lastGrids;
        _baseline = grids == null ? default : (grids, Reference(grids), StopFor(grids));
    }

    private static string Maxima(ReferenceEnvelope env) =>
        env.Maximum is { } m ? string.Create(CultureInfo.InvariantCulture, $"maxSpeed={m.Speed:F4} maxSpin={m.Spin:F5} maxResidual={m.Residual:F5} maxSpread={m.Spread:F6} maxTangential={m.Tangential:F4}") : "maxima=none";

    private static string Provenance(BaselineKey k) =>
        string.Create(CultureInfo.InvariantCulture, $"grids={k.Grids.Split(',').Length} mass={k.Mass:F0} joints={k.Joints.Length} warpsSoFar={_warps}");

    // I6 baseline: the largest readings of the native rest reference (the complete rest windows, up to 5, from before the first
    // warp). Used again for every warp while the assembly matches it; the native stop is kept apart (StopFor): it only widens the
    // start-up, never the sustained limits. No reference, or one that does not match, gives no baseline.
    private static (RestBaseline? Baseline, string? Why) Reference(Entity[] grids)
    {
        if (_env is not { Maximum: { } max } env)
            return (null, "no complete rest window before the charge");
        if (_server == null || Key(_server, grids) is not { } now)
            return (null, "assembly not readable");
        if (env.Key.Mismatch(now) is { } why)
        {
            DiagLog.Event("reference.select", $"used=false windows={env.Count} frozen={env.Frozen} why={why}");
            return (null, $"rest reference does not match this assembly ({why})");
        }
        DiagLog.Event("reference.select", $"used=true windows={env.Count} ready={env.Ready} frozen={env.Frozen} {Maxima(env)} {Provenance(env.Key)}");
        return (max, null);
    }

    /// <summary>One complete 10 s rest window ended: it joins the native rest reference only if it is demonstrably native (see below).</summary>
    private static void Offer(Session server, RestState r, MotionTrace w)
    {
        void Log(string verdict, string why) =>
            DiagLog.Event("reference.window", $"{verdict} why={why} windows={_env?.Count ?? 0} frozen={_env?.Frozen ?? false} start={w.Start:F1} {w.Text}", r.Grids?[0].DEntity.ToString() ?? "");
        if (r.SkipWindow)
            Log("rejected", "the window is the native stop's own");
        else if (w.Missing > 0 || w.Samples == 0)
            Log("rejected", "unreadable samples");
        else if (r.StartKey is not { } start || r.Grids == null || Key(server, r.Grids) is not { } end)
            Log("rejected", "assembly not readable");
        else if (start.Mismatch(end) is { } changed)
            Log("rejected", $"configuration changed during the window ({changed})");
        else
        {
            var window = new RestBaseline(w.MaxSpeed, w.MaxSpin, w.MaxResidual, w.MaxSpread, w.MaxTangential);
            _env ??= new ReferenceEnvelope(end);
            switch (_env.Offer(end, window, locked: AutotestDriver.Running, out string why))
            {
                case ReferenceOutcome.Added:
                    Log("accepted", $"complete, still and uninterrupted; {Provenance(end)} {Maxima(_env)}");
                    break;
                case ReferenceOutcome.FrozenIgnored:
                    Log("ignored", why);
                    break;
                case ReferenceOutcome.Refused:
                    Log("refused", $"autotest running: no recalibration ({why})");
                    break;
                default:
                    DiagLog.Event("reference.invalidated", $"windows={_env.Count} frozen={_env.Frozen} why={why}");
                    _env = new ReferenceEnvelope(end);
                    _env.Offer(end, window, locked: false, out _);
                    Log("recalibrated", $"another configuration, a new reference starts from this native window; {Provenance(end)} {Maxima(_env)}");
                    break;
            }
        }
    }

    /// <summary>
    /// The kept native stop, if it was recorded on this assembly as it is now (<see cref="BaselineKey.Mismatch"/>). A stop
    /// that does not match is not used and says why; it stays kept, because a matching state later makes it valid again.
    /// </summary>
    private static RestBaseline? StopFor(Entity[] grids)
    {
        if (_stopKept is not { } kept)
            return null;
        if (_server == null || Key(_server, grids) is not { } now)
        {
            DiagLog.Event("native.stop", "kept=false why=assembly not readable");
            return null;
        }
        if (kept.Key.Mismatch(now) is { } why)
        {
            DiagLog.Event("native.stop", $"kept=false why={why}");
            return null;
        }
        DiagLog.Event("native.stop", string.Create(CultureInfo.InvariantCulture, $"kept=true spin={kept.Baseline.Spin:F5} speed={kept.Baseline.Speed:F4} residual={kept.Baseline.Residual:F5}"));
        return kept.Baseline;
    }

    /// <summary>Autotest gate: null when a kept native stop matches this assembly now, otherwise why not.</summary>
    public static string? NativeStopGap(Session server, Entity[] grids)
    {
        if (_stopKept is not { } kept)
            return "no native stop baseline: fly above 1 m/s, release all controls and wait 12 s";
        return Key(server, grids) is not { } now ? "assembly not readable" : kept.Key.Mismatch(now) is { } why ? $"native stop baseline no longer matches ({why})" : null;
    }

    // The assembly as a kept baseline sees it. Shortcut: the mechanical blocks are those on the core grids, which is where this
    // ship's joints are; a joint on an articulated grid is covered by mass and inertia only. Upgrade with the assembly's own list.
    private static BaselineKey? Key(Session server, Entity[] grids)
    {
        if (Read(grids, server.IsEntityInScene) is not { } reading)
            return null;
        if (Joints(server, grids) is not { } joints)
            return null;
        string control = string.Join(";", grids.Select(g => $"{g.DEntity}={g.Data.GetDampenerState()}"));
        return new BaselineKey(string.Join(",", grids.Select(g => g.DEntity.ToString())), reading.Mass, reading.Inertia, control, joints);
    }

    private static JointKey[]? Joints(Session server, Entity[] grids)
    {
        var joints = new List<JointKey>();
        foreach (var block in Mechanisms.Discover(server, grids))
        {
            if (Mechanisms.Read(server, block) is not { } j)
                return null;
            joints.Add(new JointKey(block.Id, j.Locked, j.Position, j.Kind switch
            {
                JointKind.Piston => AssemblyInvariants.PistonKeyTolerance,
                JointKind.Hinge => AssemblyInvariants.HingeKeyTolerance,
                _ => double.PositiveInfinity,
            }));
        }
        return [.. joints];
    }

    /// <summary>The baseline recorded at the last charge press, if it belongs to this assembly; consumed once per transit.</summary>
    public static (RestBaseline? Baseline, string? Why, RestBaseline? Stop) TakeBaseline(Entity[] grids)
    {
        var taken = _baseline;
        _baseline = default;
        if (taken.Grids == null)
            return (null, "no rest baseline was recorded at the charge", null);
        if (!taken.Grids.SequenceEqual(grids))
            return (null, "rest baseline belongs to a different assembly", null);
        return (taken.Result.Baseline, taken.Result.Why, taken.Stop);
    }

    /// <summary>Largest member speed, spin, non-rigid residual and spin spread right now; null when a member has no body or the split is unmeasurable.</summary>
    public static (double Speed, double Spin, double Residual, double Spread)? Measure(Entity[] grids, Func<Entity, bool> inScene) =>
        Read(grids, inScene) is { Split: { } split } r ? (r.Speed, r.Spin, split.Residual, split.Spread) : null;

    /// <summary>Gyro and thrust jobs (worker threads): true while the arguments of this grid are being recorded.</summary>
    public static bool Watching(DEntity grid) => Volatile.Read(ref _watch) is { } w && Array.IndexOf(w.Ids, grid) >= 0;

    public static void Gyro(DEntity grid, string kind, bool locked, string text)
    {
        if (Volatile.Read(ref _watch) is not { } w || Interlocked.Increment(ref _gyroTaken) > GyroCap)
            return;
        int ticks = Volatile.Read(ref w.Ticks), at = Volatile.Read(ref w.ReleaseAt);
        _gyro.Enqueue($"grid={grid} job={kind} locked={locked} tick={ticks} rel={(at < 0 ? "pre" : (ticks - at).ToString(CultureInfo.InvariantCulture))} {text}");
    }

    /// <summary>Every server postfix, after the idle check and before the settle's zero write.</summary>
    /// <param name="busy">A warp, settle or transit is running: the rest observer pauses.</param>
    /// <param name="find">The controlled assembly's grids, or null.</param>
    public static void Tick(Session server, bool busy, Func<Entity[]?> find, Func<DEntityContext, bool> input)
    {
        if (_faulted)
            return;
        try
        {
            var clock = server.Get<IGameTime>();
            if (clock.DeltaTime <= TimeSpan.Zero)
                return;
            double now = clock.FrameTime.TotalSeconds;
            if (_server != server)
            {
                (_server, _stopKept, _env, _lastGrids) = (server, null, null, null);   // a kept stop and a rest reference belong to one session
                (_rest, _baseline) = (null, default);   // so do the observed grids: asking a new session about an old entity asserts
            }
            if (Volatile.Read(ref _watch) is { } w)
            {
                if (w.Session != server || server.IsUnloading)
                    End(w, "session-changed");
                else
                    Observe(w, server, now, input);
                return;
            }
            if (busy)
            {
                _rest = null;
                return;
            }
            Rest(server, now, find, input);
        }
        catch (Exception ex)
        {
            _faulted = true;
            Log.Write($"Release probe disabled after an error: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static void Observe(Watch w, Session server, double now, Func<DEntityContext, bool> input)
    {
        w.Ticks++;
        while (_gyro.TryDequeue(out var line))
            DiagLog.Event("gyro.args", $"engagement={w.Engagement} {line}");
        if (!w.Grids.All(server.IsEntityInScene))
        {
            End(w, "member-gone");
            return;
        }
        bool released = w.ReleaseAt >= 0;
        int rel = released ? w.Ticks - w.ReleaseAt : 0;
        if (released && w.Grids.Any(g => input(g.Data)))
        {
            End(w, "pilot-input");
            return;
        }
        var reading = Read(w.Grids, server.IsEntityInScene);
        if (released)
        {
            w.Trace ??= new MotionTrace(now);
            if (reading != null)
                w.Trace.Add(now, reading.Speed, reading.Spin, reading.W, reading.Split);
            else
                w.Trace.Add(now, double.NaN, double.NaN, [0, 0, 0], null);
            if (now - w.Trace.Start >= Window)
            {
                End(w, "window-complete");
                return;
            }
        }
        bool log = released ? rel <= Detail || rel % Every == 0 : w.Logged < Before;
        if (!log)
            return;
        w.Logged++;
        var sb = new System.Text.StringBuilder();
        foreach (var g in w.Grids)
            sb.Append(State(g)).Append(';');
        DiagLog.Event("rel.sample", string.Create(CultureInfo.InvariantCulture,
            $"engagement={w.Engagement} {(released ? $"rel={rel}" : $"k={w.Ticks}")} locked={HeadingLock.Active} {Text(reading)} grids=[{sb}]"),
            w.Grids[0].DEntity.ToString());
    }

    private static void End(Watch w, string why)
    {
        if (Interlocked.CompareExchange(ref _watch, null, w) != w)
            return;
        while (_gyro.TryDequeue(out var line))
            DiagLog.Event("gyro.args", $"engagement={w.Engagement} {line}");
        DiagLog.Event("rel.summary", $"engagement={w.Engagement} end={why} outcome={w.Outcome} grids={w.Grids.Length} gyroCalls={Math.Min(_gyroTaken, GyroCap)} " +
            (w.Trace?.Text ?? "samples=0"), w.Grids[0].DEntity.ToString());
    }

    // Rest baseline and native stop: the controlled assembly while no warp is running.
    private static void Rest(Session server, double now, Func<Entity[]?> find, Func<DEntityContext, bool> input)
    {
        var r = _rest ??= new RestState { Window = new MotionTrace(now) };
        bool gone = r.Grids != null && !r.Grids.All(server.IsEntityInScene);
        if (gone || r.Ticks++ % 300 == 0)      // the assembly search runs every 5 s, not every tick
        {
            var found = find();
            _lastGrids = found ?? _lastGrids;
            if (found == null ? r.Grids != null : r.Grids == null || !found.SequenceEqual(r.Grids))
                _rest = r = new RestState { Window = new MotionTrace(now), Grids = found, Ticks = 1 };
        }
        if (r.Grids == null || Read(r.Grids, server.IsEntityInScene) is not { } reading)
            return;
        if (r.Grids.Any(g => input(g.Data)) || reading.Speed > RestBelow)
        {
            r.Disturbed = true;
            (r.StartKey, r.SkipWindow) = (null, false);
            if (r.Stop is { Samples: > 0 } cut)
                DiagLog.Event("native.stop", $"end=disturbed {cut.Text}");
            r.Stop = null;
            r.Window = new MotionTrace(now);
            r.Last = null;
            r.Moving = r.Moving || reading.Speed > MovingAbove;
            return;
        }
        if (r.Moving)
        {
            r.Moving = false;
            r.Stop = new MotionTrace(now);
            r.SkipWindow = true;   // the rest window that starts with the stop is the stop: it is not a native rest window
        }
        if (r.Ticks % 60 == 0)
        {
            // once a second: a mechanical block that moved (or an unreadable one) ends the window, however it ends up
            var joints = Joints(server, r.Grids);
            if (joints == null || (r.Joints != null && !BaselineKey.Still(r.Joints, joints)))
            {
                r.Window = new MotionTrace(now);
                (r.StartKey, r.SkipWindow) = (null, false);
            }
            r.Joints = joints;
        }
        r.StartKey ??= Key(server, r.Grids);
        r.Window.Add(now, reading.Speed, reading.Spin, reading.W, reading.Split);
        if (now - r.Window.Start >= Window)
        {
            var done = r.Window;
            (r.Last, r.Window) = (done, new MotionTrace(now));
            Offer(server, r, done);
            (r.StartKey, r.SkipWindow) = (null, false);
        }
        if (r.Stop is { } stop)
        {
            stop.Add(now, reading.Speed, reading.Spin, reading.W, reading.Split);
            if (now - stop.Start >= Window)
            {
                DiagLog.Event("native.stop", $"end=complete grids={r.Grids.Length} {stop.Text}", r.Grids[0].DEntity.ToString());
                r.Stop = null;
                if (stop is { Missing: 0, Samples: > 0 } && Key(server, r.Grids) is { } key)
                    _stopKept = new KeptStop(key, new RestBaseline(stop.MaxSpeed, stop.MaxSpin, stop.MaxResidual, stop.MaxSpread, stop.MaxTangential));
            }
        }
    }

    private sealed record Reading(double Speed, double Spin, double[] W, RigidSplit? Split, string Fastest, double Mass, double[] Inertia);

    private static Reading? Read(Entity[] grids, Func<Entity, bool> inScene)
    {
        var bodies = new List<BodyState>(grids.Length);
        var inertia = new List<double>();
        double speed = 0, spin = 0;
        double[] w = [0, 0, 0];
        string fastest = "none";
        for (int i = 0; i < grids.Length; i++)
        {
            var data = grids[i].Data;
            if (!inScene(grids[i]) || !data.TryGet<RigidBodyData>(out var rb))
                return null;
            var pose = data.GetWorldTransform();
            bool hasMass = data.TryGet<RigidBodyMassProperties>(out var mp);
            var com = WorldTransform.Transform((Vector3D)(hasMass ? mp.CenterOfMass : Vector3.Zero), in pose);
            inertia.AddRange(hasMass ? [mp.InvInertiaTensor.X, mp.InvInertiaTensor.Y, mp.InvInertiaTensor.Z] : [0.0, 0.0, 0.0]);
            bodies.Add(new BodyState(hasMass && mp.InvMass > 0 ? 1.0 / mp.InvMass : 0, [com.X, com.Y, com.Z], D(rb.LinearVelocity), D(rb.AngularVelocity)));
            if (rb.LinearVelocity.Length() is var v && v >= speed)
                (speed, fastest) = (v, grids[i].DEntity.ToString());
            spin = Math.Max(spin, rb.AngularVelocity.Length());
            if (i == 0)
                w = D(rb.AngularVelocity);
        }
        return new Reading(speed, spin, w, RigidMotion.Split(bodies), fastest, bodies.Sum(b => b.Mass), [.. inertia]);
    }

    private static string Text(Reading? r)
    {
        if (r == null)
            return "reading=unmeasured";
        string split = r.Split is { } s
            ? string.Create(CultureInfo.InvariantCulture, $"comSpeed={s.Speed:F5} comSpin={s.Spin:F6} tangential={s.Tangential:F5} residual={s.Residual:F6} spread={s.Spread:F7}")
            : "split=unmeasured";
        return string.Create(CultureInfo.InvariantCulture, $"memberSpeed={r.Speed:F5}({r.Fastest}) memberSpin={r.Spin:F6} w=({r.W[0]:G4},{r.W[1]:G4},{r.W[2]:G4}) {split}");
    }

    // Control state of one grid, from its own data (read-only).
    private static string State(Entity grid)
    {
        var d = grid.Data;
        var pose = d.GetWorldTransform();
        string ang = d.TryGet<AngularControlData>(out var a) ? a.TargetAngularVelocity.Length().ToString("G4", CultureInfo.InvariantCulture) : "none";
        string target = "none";
        if (d.TryGet<TargetControlData>(out var t))
        {
            var q = t.TargetOrientation;
            var p = pose.Orientation;
            double dot = Math.Min(1, Math.Abs(q.X * p.X + q.Y * p.Y + q.Z * p.Z + q.W * p.W));
            target = string.Create(CultureInfo.InvariantCulture, $"{2 * Math.Acos(dot) * 180 / Math.PI:F3}deg/dampMul=({t.PerAxisDampeningMultiplier.X:G3},{t.PerAxisDampeningMultiplier.Y:G3},{t.PerAxisDampeningMultiplier.Z:G3})/operable={t.Operable}");
        }
        string ctl = d.TryGet<ControlData>(out var c) ? string.Create(CultureInfo.InvariantCulture, $"{c.Movement.Length():G3}/{c.Rotation.Length():G3}") : "none";
        string thrust = d.TryGet<ActiveThrustData>(out var at) ? at.ComputedThrustPerFrame.Length().ToString("G4", CultureInfo.InvariantCulture) : "none";
        string voluntary = d.TryGet<VoluntaryThrustData>(out var vt) ? vt.VoluntaryThrust.Length().ToString("G4", CultureInfo.InvariantCulture) : "none";
        return $"{grid.DEntity} angTarget={ang} target={target} input(move/rot)={ctl} dampener={d.GetDampenerState()} thrust={thrust} voluntary={voluntary} gyroImpulse={GyroImpulse(d)}";
    }

    // ActiveGridGyroscopeData is private to GridGyroscopesComponent: the impulse the gyro job computed last, read by reflection.
    private static string GyroImpulse(DEntityContext data)
    {
        if (!_resolved)
        {
            _resolved = true;
            var type = typeof(GridGyroscopesComponent).GetNestedType("ActiveGridGyroscopeData", BindingFlags.NonPublic | BindingFlags.Public);
            _tryGyro = type == null ? null : typeof(DEntityContext).GetMethods()
                .FirstOrDefault(m => m.Name == "TryGet" && m.IsGenericMethodDefinition && m.GetParameters() is [{ ParameterType.IsByRef: true }])
                ?.MakeGenericMethod(type);
            _gyroImpulse = type?.GetField("ComputedGyroscopePerFrame");
            if (_tryGyro == null || _gyroImpulse == null)
                Log.Write("Release probe: the gyro impulse state is not readable in this build; sampled as n/a.");
        }
        if (_tryGyro == null || _gyroImpulse == null)
            return "n/a";
        object?[] args = [null];
        if (_tryGyro.Invoke(data, args) is not true || args[0] is not { } boxed)
            return "none";
        return ((Vector3)_gyroImpulse.GetValue(boxed)!).Length().ToString("G4", CultureInfo.InvariantCulture);
    }

    private static double[] D(Vector3 v) => [v.X, v.Y, v.Z];
}
