using System.Globalization;
using System.Text.RegularExpressions;

namespace SE2SubspaceDrive;

/// <summary>Live: the real engine decides every check. Injected: one check's result is replaced (fault injection).</summary>
internal enum AutotestKind { Live, Injected }

[Flags]
internal enum AutotestMark { None = 0, Waited = 1, Held = 2, StopShort = 4, Retried = 8 }

/// <summary>Faults for one case. Times are simulation seconds; NaN or 0 is off. Every fault is inert outside its case.</summary>
internal sealed class FaultPlan
{
    public double ProbeDelay;                            // completed route preloads are not taken until this long after the charge starts
    public int FailSegmentFrom;                          // route segments with this id or above fail when they load
    public double ObstacleAfter = double.NaN;            // after the breach: an obstacle appears ObstacleAhead m ahead
    public double ObstacleAhead;
    public bool DestinationNotFree;                      // first exit gate: the native free-space test fails
    public double DestinationOccupiedFor = double.NaN;   // first exit gate: occupied until this long after its first hold
    public bool DestinationPreloadFails;                 // first exit gate: the High-precision preload fails
    public double StopShortOccupiedFor = double.NaN;     // second gate (the stop-short pose): occupied this long
    public double DeviationAfter = double.NaN;           // after the breach: a 5 m position deviation is reported
    public double DiscontinuityAfter = double.NaN;       // after the breach: one simulation time discontinuity
    public double ThrowAfter = double.NaN;               // after the breach: an exception in the warp step (faults the launch)
    // 6D-1 passenger checks, after the breach: the check's input is replaced (the real pilot is never harmed or moved by it)
    public double PaxPendingAfter = double.NaN;          // C8: a native unseat reads as pending from then on
    public double PaxDeadAfter = double.NaN;             // C6: the pilot reads as dead
    public double PaxForeignAfter = double.NaN;          // C7: another alive character reads as present
    public double PaxCarryErrorAfter = double.NaN;       // C2: 10 mm added to the measured carry error
    public double PaxStrandAfter = double.NaN;           // C4: 20 m added to the measured one-tick movement
    public double PaxLeftAfter = double.NaN;             // C5: 10 m added to the measured distance outside the hull
    public bool Passenger => !double.IsNaN(PaxPendingAfter) || !double.IsNaN(PaxDeadAfter) || !double.IsNaN(PaxForeignAfter) ||
        !double.IsNaN(PaxCarryErrorAfter) || !double.IsNaN(PaxStrandAfter) || !double.IsNaN(PaxLeftAfter);
}

/// <summary>6D-2/3 character input: analog keys (held at <see cref="MoveStep.Value"/>), mouse yaw (per frame), or a press.</summary>
internal enum MoveAction { Forward, Backward, Left, Right, Up, Down, Yaw,
    /// <summary>Jump once, as soon as the pilot is on the ground with the jetpack off, within the step's window.</summary>
    Jump,
    /// <summary>Make the jetpack state this (toggle only if it differs), at the step's time.</summary>
    JetpackOn, JetpackOff }

/// <summary>From <paramref name="At"/> s for <paramref name="For"/> s (0: a single press, Jump and Jetpack toggle).</summary>
internal readonly record struct MoveStep(double At, double For, MoveAction Action, double Value = 1)
{
    public bool Press => Action is MoveAction.Jump or MoveAction.JetpackOn or MoveAction.JetpackOff;

    /// <summary>The held input at <paramref name="t"/>: forward, right, up (key axes, -1..1) and mouse yaw.</summary>
    public static (float Forward, float Right, float Up, float Yaw) Held(IEnumerable<MoveStep> script, double t)
    {
        float f = 0, r = 0, u = 0, y = 0;
        foreach (var m in script)
            if (!m.Press && t >= m.At && t < m.At + m.For)
                switch (m.Action)
                {
                    case MoveAction.Forward: f += (float)m.Value; break;
                    case MoveAction.Backward: f -= (float)m.Value; break;
                    case MoveAction.Right: r += (float)m.Value; break;
                    case MoveAction.Left: r -= (float)m.Value; break;
                    case MoveAction.Up: u += (float)m.Value; break;
                    case MoveAction.Down: u -= (float)m.Value; break;
                    case MoveAction.Yaw: y += (float)m.Value; break;
                }
        return (f, r, u, y);
    }
}

/// <summary>
/// 6.5-8 moving engagement: before the warp key the ship flies natively on the cockpit's own forward thrust key to
/// <paramref name="Speed"/> m/s along its heading (+∞: just under the native speed limit). <paramref name="HoldThrust"/>: the key
/// stays down through the engage (released <see cref="ThrustRelease"/> s after the breach); false: released
/// <see cref="CoastRelease"/> s into the warp charge, so the ship coasts on its dampeners into the engage.
/// </summary>
internal sealed record ApproachPlan(double Speed, bool HoldThrust)
{
    public const double CoastRelease = 2.5, ThrustRelease = 1, MinThrust = 0.5, Timeout = 120, Reached = 0.8, SweepEvery = 0.5;

    public double Target(double limit) => double.IsPositiveInfinity(Speed) ? limit - 1 : Speed;

    /// <summary>Clear distance the approach needs ahead now: 5 s of flight plus a stop at the observed acceleration, and 500 m.</summary>
    public static double ClearAhead(double speed, double acceleration) =>
        500 + 5 * speed + speed * speed / (2 * Math.Max(acceleration, 0.5));

    /// <summary>The engage (the speed recorded at commit) ran near the speed asked for (rest: any; otherwise at least 80 % of the target).</summary>
    public bool EngagedAtSpeed(double forward, double limit) => Speed <= 0 || forward >= Reached * Target(limit);
}

/// <param name="Expect">Regex the warp.finish reason must match.</param>
internal sealed record AutotestCase(string Name, AutotestKind Kind, int Level, string Expect, bool ExpectStarted)
{
    public double HoldFor { get; init; } = double.PositiveInfinity;   // key down from the start; infinite: until HoldPastBreach after the breach
    public double HoldPastBreach { get; init; } = 0.5;
    public double RepressAfterBreach { get; init; } = double.NaN;     // release, then a new 0.2 s press this long after the breach
    public double RepeatAfterBreach { get; init; } = double.NaN;      // a press edge without any release (key auto-repeat) this long after the breach
    public int? MaxActivationSeconds { get; init; }
    /// <summary>6.5-8: native flight to a speed before the warp key (null: engage from where the ship is).</summary>
    public ApproachPlan? Approach { get; init; }
    public AutotestMark Require { get; init; }
    public FaultPlan Faults { get; init; } = new();
    public bool FaultsLaunch => !double.IsNaN(Faults.ThrowAfter);
    /// <summary>Phase 6C: mechanical operation of this case (null: none); <see cref="MechPlan.Native"/> cases never press the warp key.</summary>
    public MechPlan? Mech { get; init; }
    /// <summary>Phase 6.5-2: the subspace charge set-up, injection and checks of this case (null: none; energy follows the game mode).</summary>
    public EnergyPlan? Energy { get; init; }
    /// <summary>Phase 6C: why the case cannot run here (a component is missing); recorded SKIPPED, never PASS.</summary>
    public string? Skip { get; init; }
    /// <summary>
    /// Heading-lock fix: mouse look (yaw, pitch) fed every client frame to the cockpit's own native YawPitchAnalog handler,
    /// from <see cref="MouseFrom"/> s after the breach (after the case start with <see cref="MouseFromStart"/>) for
    /// <see cref="MouseFor"/> s; zero before and after. Null: no mouse.
    /// </summary>
    public (double Yaw, double Pitch)? Mouse { get; init; }
    public double MouseFrom { get; init; }
    public double MouseFor { get; init; }
    public bool MouseFromStart { get; init; }
    public const double MaxTargetOffset = 1;   // deg: stored gyro target against the ship's orientation at the finish
    /// <summary>
    /// 6D-1: native seat requests, s after the breach, in order: true stands the pilot up (<c>ISeat.TryClearPilotAsync</c>),
    /// false seats it back in its cockpit (<c>TrySetPilotAsync</c>; only while autosave is off, as a re-seat can save).
    /// </summary>
    public (double At, bool Stand)[] Seat { get; init; } = [];
    public bool Passenger => Seat.Length > 0 || Faults.Passenger;
    /// <summary>
    /// 6D-2/3: native character input (the local character input handler's own delegates), s after the breach (after the
    /// case start for <see cref="Rest"/>). Empty: none.
    /// </summary>
    public MoveStep[] Moves { get; init; } = [];
    /// <summary>6D-2/3 native baseline: no warp; the pilot stands up and runs <see cref="Moves"/> with the ship at rest.</summary>
    public bool Rest { get; init; }
    /// <summary>6D-2/3: this transit case is judged against the last passing <see cref="Rest"/> run of the same script.</summary>
    public bool CompareRest { get; init; }
    public MoveKinds MoveKinds => Moves.Aggregate(MoveKinds.None, (k, m) => k | m.Action switch
    {
        MoveAction.Jump => MoveKinds.Jump,
        MoveAction.JetpackOn => MoveKinds.Jetpack,
        MoveAction.JetpackOff or MoveAction.Yaw or MoveAction.Up or MoveAction.Down => MoveKinds.None,
        _ => MoveKinds.Walk,
    });
    /// <summary>Script time after which the trace stops (the last input ends, plus time to land and settle).</summary>
    public double MoveEnd => Moves.Length == 0 ? 0 : Moves.Max(m => m.At + m.For) + MoveSettle;
    public const double MoveSettle = 1.5;
    public bool Reseats => Seat.Any(s => !s.Stand);
    public bool EndsSeated => Seat.Length == 0 || !Seat[^1].Stand;
    public const double MaxVelocityError = 1e-4;   // m/s, C3: passenger velocity after a carry against its turned value before

    /// <summary>
    /// 6D-1 passenger cases: (null, null) pass; (failure, null) fail; (null, why) unverified because a native request had no
    /// effect. <paramref name="shared"/>: a multi-grid transit (always at the shared-motion slot).
    /// </summary>
    public (string? Failure, string? Unverified) JudgePax(FreePilotStats? s, bool shared)
    {
        if (!Passenger)
            return (null, null);
        if (s == null)
            return (null, "no free-pilot record");
        string F(FormattableString f) => f.ToString(CultureInfo.InvariantCulture);
        if (s.DoubleWrites > 0)
            return (F($"passenger carried twice in one tick ({s.DoubleWrites})"), null);
        // the C2 injection adds 10 mm to the measured error: its expected reason (already matched) is the verdict
        if (double.IsNaN(Faults.PaxCarryErrorAfter) && (s.MaxCarryError > Passengers.CarryTolerance || s.MaxCarryAngle > Passengers.CarryAngleTolerance))
            return (F($"carry error {s.MaxCarryError:F5} m / {s.MaxCarryAngle:F6} rad (C2)"), null);
        if (s.MaxVelocityError > MaxVelocityError)
            return (F($"passenger velocity changed by the carry: {s.MaxVelocityError:F6} m/s (C3)"), null);
        if (Kind == AutotestKind.Injected)
            return (null, null);   // the expected reason (already matched) is the verdict
        if (Passengers.Stranded(s.MaxMove))
            return (F($"passenger moved {s.MaxMove:F1} m in one tick (C4)"), null);
        if (Passengers.Left(s.MaxOutside))
            return (F($"passenger {s.MaxOutside:F1} m outside the hull (C5)"), null);
        if (Passengers.Drifted(s.MaxRestDrift))
            return (F($"standing passenger slid {s.MaxRestDrift:F2} m relative to the ship (C10)"), null);
        if (!shared && s.Unseats > 0 && !s.Latched)
            return ("single grid did not latch the shared-motion slot after the unseat", null);
        if (s.MaxHeldRun > 1 || s.Holds > s.Unseats)
            return (F($"{s.Holds} relocation holds, longest {s.MaxHeldRun} ticks (one tick per unseat expected)"), null);
        int stands = Seat.Count(x => x.Stand);
        if (s.Unseats < stands)
            return (null, $"stand-up request took effect {s.Unseats} of {stands} times");
        if (stands > 0 && s.Carried == 0)
            return (null, "pilot never carried while unseated");
        if (s.Reseats < Seat.Length - stands)
            return (null, $"re-seat request took effect {s.Reseats} of {Seat.Length - stands} times");
        if (EndsSeated != s.SeatedAtEnd)
            return (null, $"pilot {(s.SeatedAtEnd ? "seated" : "unseated")} at the finish, expected {(EndsSeated ? "seated" : "unseated")}");
        return (null, null);
    }

    public (double Yaw, double Pitch) MouseAt(double t, double breach)
    {
        double from = (MouseFromStart ? 0 : breach) + MouseFrom;
        return Mouse is { } m && !double.IsNaN(from) && t >= from && t < from + MouseFor ? m : (0, 0);
    }

    /// <summary>
    /// Mouse cases: (null, null) pass; (failure, null) fail; (null, why) unverified because the input never reached the
    /// ship. <paramref name="offsetDeg"/> is NaN without reticle steering (then I6 alone judges the release).
    /// </summary>
    public (string? Failure, string? Unverified) JudgeMouse(long frames, int rotationTicks, double offsetDeg)
    {
        if (Mouse == null)
            return (null, null);
        if (frames == 0)
            return (null, "mouse input path unavailable (no cockpit input handler)");
        if (!ExpectStarted)
            return (null, null);   // unlocked (charge): the input steers normally; nothing to hold
        if (rotationTicks == 0)
            return (null, "mouse input never reached the ship's flight input");
        return offsetDeg > MaxTargetOffset
            ? (string.Create(CultureInfo.InvariantCulture, $"stored gyro target {offsetDeg:F2} deg from the ship at the finish (limit {MaxTargetOffset})"), null)
            : (null, null);
    }

    /// <summary>Synthetic activation key at <paramref name="t"/> s after the case start. <paramref name="breach"/> is NaN before the handover.</summary>
    public bool KeyDown(double t, double breach)
    {
        if (t < 0)
            return false;
        bool first = double.IsPositiveInfinity(HoldFor) ? double.IsNaN(breach) || t < breach + HoldPastBreach : t < HoldFor;
        double press = breach + RepressAfterBreach;
        return first || (!double.IsNaN(press) && t >= press && t < press + 0.2);
    }

    /// <summary>Null when the outcome matches; otherwise why not.</summary>
    public string? Judge(string reason, bool started, AutotestMark marks)
    {
        if (!Regex.IsMatch(reason, Expect))
            return $"reason '{reason}' does not match '{Expect}'";
        if (started != ExpectStarted)
            return $"started={started}, expected {ExpectStarted}";
        var missing = Require & ~marks;
        return missing != AutotestMark.None ? $"missing {missing}" : null;
    }
}

/// <summary>Per-case fault state: answers the injection points in the game code.</summary>
internal sealed class FaultState(FaultPlan plan, double chargeStart)
{
    private const double Deviation = 5;
    private double _obstacle = double.NaN;
    private double _firstHold = double.NaN;
    private readonly List<object> _gates = [];
    private bool _discontinuity;

    public double BreachAt = double.NaN;
    public FaultPlan Plan => plan;

    private bool After(double seconds, double now) => !double.IsNaN(seconds) && !double.IsNaN(BreachAt) && now - BreachAt >= seconds;

    public bool ProbeDelayed(double now) => now - chargeStart < plan.ProbeDelay;
    public bool FailSegment(int id) => plan.FailSegmentFrom > 0 && id >= plan.FailSegmentFrom;

    /// <summary>A sweep of route distances [a, b] hits the injected obstacle. Its distance is fixed at the first query after it appears.</summary>
    public bool ObstacleHit(double a, double b, double progress, double now)
    {
        if (!After(plan.ObstacleAfter, now))
            return false;
        if (double.IsNaN(_obstacle))
            _obstacle = progress + plan.ObstacleAhead;
        return a <= _obstacle && _obstacle <= b;
    }

    /// <summary>0 for the first exit gate of the case, 1 for the next (the stop-short pose), and so on.</summary>
    public int Gate(object gate)
    {
        int i = _gates.IndexOf(gate);
        if (i >= 0)
            return i;
        _gates.Add(gate);
        return _gates.Count - 1;
    }

    public bool? FreeSpace(int gate, bool? native) => gate == 0 && plan.DestinationNotFree && native != null ? false : native;

    public bool Occupied(int gate, double requestedAt, double holdSince, double now)
    {
        if (gate == 0 && !double.IsNaN(plan.DestinationOccupiedFor))
        {
            if (double.IsNaN(_firstHold) && !double.IsNaN(holdSince))
                _firstHold = holdSince;
            return double.IsNaN(_firstHold) || now < _firstHold + plan.DestinationOccupiedFor;
        }
        return gate == 1 && !double.IsNaN(plan.StopShortOccupiedFor) && now < requestedAt + plan.StopShortOccupiedFor;
    }

    public bool DestinationPreloadFails(int gate) => gate == 0 && plan.DestinationPreloadFails;
    public double ExtraDeviation(double now) => After(plan.DeviationAfter, now) ? Deviation : 0;
    public bool Throw(double now) => After(plan.ThrowAfter, now);
    public bool PaxPending(double now) => After(plan.PaxPendingAfter, now);
    public bool PaxDead(double now) => After(plan.PaxDeadAfter, now);
    public bool PaxForeign(double now) => After(plan.PaxForeignAfter, now);
    public double PaxCarryError(double now) => After(plan.PaxCarryErrorAfter, now) ? 0.01 : 0;
    public double PaxStrand(double now) => After(plan.PaxStrandAfter, now) ? 20 : 0;
    public double PaxOutside(double now) => After(plan.PaxLeftAfter, now) ? 10 : 0;

    public bool Discontinuity(double now)
    {
        if (_discontinuity || !After(plan.DiscontinuityAfter, now))
            return false;
        return _discontinuity = true;
    }
}

/// <summary>
/// What must be released once a warp run has ended and settled. Phase 6B adds the last verified exit of every
/// assembly member: <paramref name="ExitMembers"/> grids checked (0: no exit this case), how many were gone, the
/// largest offset change from the commit (NaN: not measurable) and the largest member speed (I5); and the post-exit
/// idle window (I6): <paramref name="Idle"/> null when none was measured since the last charge.
/// </summary>
internal readonly record struct CleanupSnapshot(
    TransitState State, bool Registered, bool RegistryHeld, long ArmedContinuation,
    bool RouteHeld, int HeldPreloads, bool ArrivalHeld, int PendingOrphans,
    bool InputLocked, bool RunActive, bool Settling, bool ExitVerifyPending, bool PresentationLive,
    int ExitMembers = 0, int MissingMembers = 0, double MemberDrift = 0, double MemberExitSpeed = 0,
    Verdict? Idle = null, string? IdleWhy = null, bool PassengerState = false)
{
    /// <summary>6D-1: an I6 window ended by a moving passenger is unmeasured, not a fault (it never feeds a baseline).</summary>
    public const string PassengerActivity = "passenger activity";

    public const double MaxMemberDrift = 0.1;       // m
    public const double MaxMemberExitSpeed = AssemblyInvariants.ExitSpeed;   // I5: m/s, one tick after the zero-velocity exit write

    /// <summary>Pending orphans complete natively; they count only once <paramref name="orphanGraceOver"/>.</summary>
    public List<string> Violations(bool orphanGraceOver)
    {
        var v = new List<string>();
        if (State != TransitState.Idle) v.Add($"transit {State}");
        if (Registered || RegistryHeld) v.Add("registry not empty");
        if (ArmedContinuation != 0) v.Add("continuation armed");
        if (RouteHeld || ArrivalHeld) v.Add("route or exit gate held");
        if (HeldPreloads != 0) v.Add($"{HeldPreloads} preloads held");
        if (orphanGraceOver && PendingOrphans != 0) v.Add($"{PendingOrphans} orphaned preloads pending");
        if (InputLocked) v.Add("flight input still locked");
        if (RunActive || Settling || ExitVerifyPending) v.Add("warp run not finished");
        if (PresentationLive) v.Add("presentation not ended");
        if (ExitMembers > 0)
        {
            if (MissingMembers > 0) v.Add($"{MissingMembers} of {ExitMembers} assembly members missing after exit");
            if (!(MemberDrift <= MaxMemberDrift) && MissingMembers == 0) v.Add(string.Create(CultureInfo.InvariantCulture, $"assembly member drift {MemberDrift:F3} m"));
            if (!(MemberExitSpeed <= MaxMemberExitSpeed)) v.Add(string.Create(CultureInfo.InvariantCulture, $"member exit speed {MemberExitSpeed:F3} m/s"));
        }
        if (Idle is { } idle && idle != Verdict.Pass && !(idle == Verdict.Incomplete && IdleWhy == PassengerActivity))
            v.Add($"post-exit idle {idle}: {IdleWhy}");
        if (PassengerState) v.Add("passenger state not cleared (C9)");
        return v;
    }
}

/// <summary>Phase 6.5-2: an injected generator state at activation (the native path is not changed by it).</summary>
internal enum GeneratorFault { None, Missing, Disabled, Unauthorized, InvalidState }

/// <summary>
/// Phase 6.5-2 subspace charge for one case. Charge preparation writes the native stored charge and happens only with the
/// development arm file (dev-subspace.txt); the suite restores the original charge when it ends.
/// </summary>
internal sealed record EnergyPlan
{
    public bool Accounting { get; init; }                        // Survival accounting in this Creative case (armed only)
    public double ChargeFraction { get; init; } = double.NaN;    // stored charge = this fraction of capacity
    public double CruiseSeconds { get; init; } = double.NaN;     // stored charge = the E8 minimum plus this much cruise
    public double RequiredFraction { get; init; } = double.NaN;  // stored charge = this fraction of the E8 minimum
    public GeneratorFault Fault { get; init; }
    public double GeneratorLostAfter { get; init; } = double.NaN;   // s after the breach: the generator reads as lost
    public double DepleteAfter { get; init; } = double.NaN;         // s after the breach: the stored charge is set to 0
    public double MassScale { get; init; } = 1;                     // the accounted mass, × this
    public double RechargeFor { get; init; } = double.NaN;          // no warp: watch native charging this long
    public bool Recharge => !double.IsNaN(RechargeFor);

    // Phase 6.5-5 pool. Member indices count the assembly's generators in entity-id order; -1 = every generator.
    public int MinGenerators { get; init; } = 1;                    // fewer on the ship: the case is SKIPPED
    public bool RequireDocked { get; init; }                        // needs a generator off the anchor grid (a docked ship)
    public bool MixedCapacity { get; init; }                        // needs generators of different capacities
    public double[]? Split { get; init; }                           // per-member charge fraction; members past the list get 0
    public int FaultMember { get; init; } = -1;                     // Disabled / Unauthorized hit only this member
    public int DockedMember { get; init; } = -1;                    // injected: this member counts as off the anchor grid
    public bool? ShareInjected { get; init; }                       // injected Share Subspace Charge value (null: the block's own)
    public int LoseMember { get; init; } = -1;                      // GeneratorLostAfter drops only this member
    public int DepleteMember { get; init; } = -1;                   // DepleteAfter empties only this member
    public bool PoolAll { get; init; }                              // expected: every generator in the pool
    public int Excluded { get; init; } = -1;                        // expected: this member outside the pool, its charge untouched
    public int Unpaid { get; init; } = -1;                          // expected: this pooled member pays nothing (others hold more)

    // Phase 6.5-6 lifecycle.
    public bool RealCharge { get; init; }                           // E10: warp on the charge actually stored (no test charge)
    public double RestoreAfter { get; init; } = double.NaN;         // injected: s after the breach the suite's restore runs mid-transit
    public double SaveGuardAfter { get; init; } = double.NaN;       // injected: s after the breach the world-save guard runs (no world written)
    public int OnlyMember { get; init; } = -1;                      // injected: every other generator reads as missing
    public double SplitAfter { get; init; } = double.NaN;           // injected: s after the breach the native split signal fires for the anchor grid

    // Phase 6.5-9 level changes in transit: the cycle key's own path, at these seconds after the breach.
    public (double After, int To)[]? Shifts { get; init; }
    public int ExpectRefused { get; init; }                         // how many of the changes must be refused for lack of charge
    public int ExpectEngageLevel { get; init; } = -1;               // the engagement cost paid in total is this level's (the highest one accepted)
}

/// <summary>Phase 5 autotest matrix. Live cases first, then fault-injected ones; a case that faults the launch is always last.</summary>
internal static class AutotestPlan
{
    public const string Max = "^maximum activation duration reached$";

    public static List<AutotestCase> Standard(int cycles, int prolongedSeconds, bool faultInjection)
    {
        var live = AutotestKind.Live;
        var inj = AutotestKind.Injected;
        var cases = new List<AutotestCase>
        {
            new("charge-cancel", live, 0, "^activation key released$", false) { HoldFor = 1.5 },
        };
        for (int c = 1; c <= cycles; c++)
            for (int level = 0; level < 3; level++)
                cases.Add(new($"cycle{c}-warp{new[] { "I", "II", "III" }[level]}", live, level, Max, true));
        cases.Add(new("held-key-repeat", live, 0, Max, true) { HoldPastBreach = 1, RepeatAfterBreach = 0.5 });
        cases.Add(new("held-then-repress", live, 1, "^pilot disengaged$", true) { RepressAfterBreach = 2 });
        cases.Add(new("prolonged", live, 0, Max, true) { MaxActivationSeconds = prolongedSeconds });
        // Phase 6B I7: two more engagements of the same ship in a row, each started right after the previous one's
        // post-exit idle check (within the 30 s window); on a docked assembly these are repeated rigid-assembly flights.
        cases.Add(new("repeat-warpI", live, 0, Max, true) { MaxActivationSeconds = 4 });
        cases.Add(new("repeat-warpIII", live, 2, Max, true) { MaxActivationSeconds = 4 });
        // Heading-lock fix: real mouse look through the native cockpit handler while locked, stopped before the release;
        // the I6 window after each must still pass (no turn toward an accumulated target). The last one steers while unlocked.
        // Amplitudes: a real hard sweep, well above the transit's rotation-input threshold (|ControlData.Rotation| > 0.01, i.e.
        // more than 6.7 per frame at TargetInput.AnalogCoefficient 0.0015); 5 stayed below it live (rotationTicks=0).
        cases.Add(new("mouse-yaw-warpI", live, 0, Max, true) { MaxActivationSeconds = 6, Mouse = (30, 0), MouseFrom = 0.5, MouseFor = 3 });
        cases.Add(new("mouse-diagonal-warpIII", live, 2, Max, true) { MaxActivationSeconds = 6, Mouse = (-24, 18), MouseFrom = 0.5, MouseFor = 3 });
        cases.Add(new("mouse-then-pilot-exit", live, 0, "^pilot disengaged$", true) { RepressAfterBreach = 3, Mouse = (30, -12), MouseFrom = 0.5, MouseFor = 2 });
        cases.Add(new("mouse-charge-cancel", live, 0, "^activation key released$", false) { HoldFor = 1.5, Mouse = (2, 0), MouseFromStart = true, MouseFrom = 0.2, MouseFor = 0.8 });
        if (!faultInjection)
            return cases;

        cases.AddRange(
        [
            new("probe-delay-wait", inj, 0, Max, true) { MaxActivationSeconds = 4, Require = AutotestMark.Waited, Faults = new() { ProbeDelay = 4 } },
            new("probe-delay-timeout", inj, 0, "^route clearance not ready$", false) { Require = AutotestMark.Waited, Faults = new() { ProbeDelay = 6 } },
            new("segment-failure", inj, 1, "^route obstruction ahead$", true) { Faults = new() { FailSegmentFrom = 3 } },
            new("moving-obstacle", inj, 1, "^route obstruction ahead$", true) { Faults = new() { ObstacleAfter = 2.5, ObstacleAhead = 20000 } },
            new("sudden-obstacle", inj, 1, "^route clearance lost: emergency stop$", true) { Require = AutotestMark.StopShort, Faults = new() { ObstacleAfter = 2.5, ObstacleAhead = 8000 } },
            new("mouse-emergency-stop", inj, 1, "^route clearance lost: emergency stop$", true) { Require = AutotestMark.StopShort, Faults = new() { ObstacleAfter = 2.5, ObstacleAhead = 8000 }, Mouse = (30, 0), MouseFrom = 0.5, MouseFor = 1.8 },
            new("destination-hold", inj, 0, Max, true) { MaxActivationSeconds = 4, Require = AutotestMark.Held, Faults = new() { DestinationOccupiedFor = 1.5 } },
            new("destination-not-free", inj, 0, @"stopped short \(destination not free\)$", true) { MaxActivationSeconds = 4, Require = AutotestMark.StopShort, Faults = new() { DestinationNotFree = true } },
            new("stop-short-retry", inj, 0, @"stopped short \(destination not free\)$", true) { MaxActivationSeconds = 4, Require = AutotestMark.StopShort | AutotestMark.Retried, Faults = new() { DestinationNotFree = true, StopShortOccupiedFor = 6 } },
            new("destination-preload-failure", inj, 0, @"stopped short \(injected destination preload failure\)$", true) { MaxActivationSeconds = 4, Require = AutotestMark.StopShort, Faults = new() { DestinationPreloadFails = true } },
            new("deviation-exit", inj, 0, @"^grid position deviation 5\.\d\d m$", true) { Faults = new() { DeviationAfter = 1 } },
            new("discontinuity-exit", inj, 0, "^simulation time discontinuity$", true) { Faults = new() { DiscontinuityAfter = 1 } },
            new("simulation-error", inj, 0, "^simulation error$", true) { Faults = new() { ThrowAfter = 1 } },
        ]);
        return cases;
    }

    public const string Reserve = "^subspace charge reserve reached$";

    /// <summary>
    /// Phase 6.5-2 subspace charge suite (<c>"suite": "subspace"</c>, needs dev-subspace.txt): regression with a generator
    /// and unlimited Creative energy, then Survival accounting forced in this Creative world: refusals, cancel, Warp I-III
    /// cost and consumption, charging suspension and resumption, mass, manual exit, auto-brake at the reserve, injected
    /// depletion and generator loss, and last unlimited Creative again (the override no longer applies).
    /// </summary>
    /// <summary>
    /// 6.5-8 moving-engagement suite (<c>"suite": "engage"</c>): engages from rest, an intermediate speed and the native
    /// speed limit, with the thrust key held through the engage or released (dampeners braking). Each must hand over and
    /// fly its 10 s with every member at rest (I4 from the first relocation tick), on whatever ship the pilot sits in:
    /// rigid, docked or articulated.
    /// </summary>
    public static List<AutotestCase> Engage()
    {
        var live = AutotestKind.Live;
        return
        [
            new("engage-rest-thrust-warpI", live, 0, Max, true) { Approach = new(0, true) },
            new("engage-mid-thrust-warpI", live, 0, Max, true) { Approach = new(100, true) },
            new("engage-mid-coast-warpII", live, 1, Max, true) { Approach = new(100, false) },
            new("engage-limit-thrust-warpI", live, 0, Max, true) { Approach = new(double.PositiveInfinity, true) },
            new("engage-limit-coast-warpIII", live, 2, Max, true) { Approach = new(double.PositiveInfinity, false) },
        ];
    }

    public static List<AutotestCase> Subspace(bool faultInjection)
    {
        var live = AutotestKind.Live;
        var inj = AutotestKind.Injected;
        var pax = Passengers(30, false);
        var std = Standard(1, 60, false);
        EnergyPlan Acc(double fraction = 0.5) => new() { Accounting = true, ChargeFraction = fraction };
        var cases = new List<AutotestCase>
        {
            std.Single(c => c.Name == "charge-cancel"),
            std.Single(c => c.Name == "cycle1-warpI") with { MaxActivationSeconds = 5 },
            std.Single(c => c.Name == "cycle1-warpIII") with { MaxActivationSeconds = 5 },
            pax.Single(c => c.Name == "pax-seated-warpI"),
            pax.Single(c => c.Name == "pax-stand-reseat-warpI"),
            new("energy-recharge-baseline", live, 0, "^recharge observed$", false) { Energy = Acc() with { RechargeFor = 3 } },
            new("energy-insufficient", live, 0, "^insufficient subspace charge", false) { Energy = new() { Accounting = true, RequiredFraction = 0.5 } },
            new("energy-cancel", live, 0, "^activation key released$", false) { HoldFor = 1.5, Energy = Acc() },
            new("energy-warpI", live, 0, Max, true) { MaxActivationSeconds = 6, Energy = Acc() },
            new("energy-warpII", live, 1, Max, true) { MaxActivationSeconds = 6, Energy = Acc() },
            new("energy-warpIII", live, 2, Max, true) { MaxActivationSeconds = 6, Energy = Acc() },
            new("energy-recharge-resume", live, 0, "^recharge observed$", false) { Energy = new() { Accounting = true, RechargeFor = 3 } },
            new("energy-manual-exit", live, 1, "^pilot disengaged$", true) { RepressAfterBreach = 2, Energy = Acc() },
            new("energy-auto-brake", live, 2, Reserve, true) { MaxActivationSeconds = 30, Energy = new() { Accounting = true, CruiseSeconds = 2 } },
            // Phase 6.5-9 level changes in transit (the cycle key's own path): extra engagement cost, billing, reserve and refusal
            new("energy-shift-up", live, 0, Max, true) { MaxActivationSeconds = 8, Energy = Acc() with { Shifts = [(2, 1), (3.5, 2)], ExpectEngageLevel = 2 } },
            new("energy-shift-down", live, 2, Max, true) { MaxActivationSeconds = 8, Energy = Acc() with { Shifts = [(2, 0)], ExpectEngageLevel = 2 } },
            new("energy-shift-repeat", live, 0, Max, true) { MaxActivationSeconds = 10, Energy = Acc() with { Shifts = [(1.5, 2), (3, 0), (4.5, 2), (6, 1)], ExpectEngageLevel = 2 } },
            new("energy-shift-refused", live, 0, Max, true) { MaxActivationSeconds = 8, Energy = new() { Accounting = true, CruiseSeconds = 10, Shifts = [(2, 2), (3.5, 2)], ExpectRefused = 2, ExpectEngageLevel = 0 } },
            new("energy-shift-brake", live, 1, Reserve, true) { MaxActivationSeconds = 30, Energy = new() { Accounting = true, CruiseSeconds = 35, Shifts = [(2, 2)], ExpectEngageLevel = 2 } },
            // Phase 6.5-4 HUD: amber below 20 % while the level can still engage
            new("hud-low-charge", live, 0, Max, true) { MaxActivationSeconds = 4, Energy = Acc(0.1) },
        };
        if (faultInjection)
            cases.AddRange(
            [
                new("energy-missing-generator", inj, 0, "^Subspace Generator required$", false) { Energy = Acc() with { Fault = GeneratorFault.Missing } },
                new("energy-disabled-generator", inj, 0, "^Subspace Generator not working$", false) { Energy = Acc() with { Fault = GeneratorFault.Disabled } },
                new("energy-unauthorized-generator", inj, 0, "^Subspace Generator not authorized$", false) { Energy = Acc() with { Fault = GeneratorFault.Unauthorized } },
                new("energy-invalid-state", inj, 0, "^invalid subspace charge state", false) { Energy = Acc() with { Fault = GeneratorFault.InvalidState } },
                new("energy-mass-x3", inj, 0, Max, true) { MaxActivationSeconds = 6, Energy = Acc() with { MassScale = 3 } },
                new("energy-depletion", inj, 1, Reserve, true) { MaxActivationSeconds = 30, Energy = Acc() with { DepleteAfter = 2 } },
                new("energy-generator-lost", inj, 1, "^Subspace Generator lost$", true) { MaxActivationSeconds = 30, Energy = Acc() with { GeneratorLostAfter = 2 } },
                // Phase 6.5-4 HUD: the route-clearance wait on the countdown; a missing generator in unlimited Creative is grey, never infinity
                new("hud-waiting", inj, 0, Max, true) { MaxActivationSeconds = 4, Require = AutotestMark.Waited, Faults = new() { ProbeDelay = 4 } },
                new("hud-unlimited-missing", inj, 1, "^Subspace Generator required$", false) { Energy = new() { Fault = GeneratorFault.Missing } },
            ]);
        // Phase 6.5-5 pool (two or more generators on the ship; otherwise SKIPPED, see STATUS.md for the setup).
        EnergyPlan Pool(params double[] split) => new() { Accounting = true, MinGenerators = Math.Max(2, split.Length), Split = split };
        cases.AddRange(
        [
            new("pool-combined", live, 0, Max, true) { MaxActivationSeconds = 6, Energy = Acc() with { MinGenerators = 2, PoolAll = true } },
            new("pool-unequal", live, 1, Max, true) { MaxActivationSeconds = 6, Energy = Pool(0.9, 0.2) with { PoolAll = true, Unpaid = 1 } },
            new("pool-mixed-capacity", live, 0, Max, true) { MaxActivationSeconds = 6, Energy = Acc() with { MinGenerators = 2, MixedCapacity = true, PoolAll = true } },
            new("pool-docked-shared", live, 0, Max, true) { MaxActivationSeconds = 6, Energy = Acc() with { RequireDocked = true } },
        ]);
        if (faultInjection)
            cases.AddRange(
            [
                new("pool-partial-depletion", inj, 1, Max, true) { MaxActivationSeconds = 6, Energy = Pool(0.6, 0.5) with { DepleteAfter = 2, DepleteMember = 0 } },
                new("pool-generator-lost", inj, 1, Max, true) { MaxActivationSeconds = 6, Energy = Pool(0.5, 0.5) with { GeneratorLostAfter = 2, LoseMember = 0 } },
                new("pool-unauthorized-one", inj, 0, Max, true) { MaxActivationSeconds = 5, Energy = Pool(0.5, 0.5) with { Fault = GeneratorFault.Unauthorized, FaultMember = 1, Excluded = 1 } },
                new("pool-share-off", inj, 0, Max, true) { MaxActivationSeconds = 5, Energy = Pool(0.5, 0.5) with { DockedMember = 1, ShareInjected = false, Excluded = 1 } },
                new("pool-share-on", inj, 0, Max, true) { MaxActivationSeconds = 5, Energy = Pool(0.2, 0.9) with { DockedMember = 1, ShareInjected = true, PoolAll = true, Unpaid = 0 } },
                new("pool-share-only-docked", inj, 0, "^Subspace Generator not shared$", false) { Energy = Pool(0.5, 0.5) with { DockedMember = 0, ShareInjected = false, OnlyMember = 0 } },
            ]);
        // Phase 6.5-6 lifecycle: the suite's charge restore and the world-save guard while a transit holds test charge.
        if (faultInjection)
            cases.AddRange(
            [
                new("life-restore-in-transit", inj, 0, Max, true) { MaxActivationSeconds = 5, Energy = Acc(0.3) with { RestoreAfter = 2 } },
                new("life-save-guard", inj, 1, Max, true) { MaxActivationSeconds = 5, Energy = Acc(0.4) with { SaveGuardAfter = 2 } },
                new("life-split-in-transit", inj, 0, "^assembly topology changed .*split", true) { MaxActivationSeconds = 6, Energy = Acc() with { SplitAfter = 2 } },
            ]);
        cases.Add(new("pool-creative-unlimited", live, 1, Max, true) { MaxActivationSeconds = 5, Energy = new() { MinGenerators = 2, Split = [0.4, 0.7], PoolAll = true } });
        cases.Add(new("energy-creative-unlimited", live, 2, Max, true) { MaxActivationSeconds = 6, Energy = new() { ChargeFraction = 0 } });
        // E10 last: a real Warp I on the charge actually stored; on PASS the suite keeps the debit and pauses for the user's save and
        // reload (the harness never saves). The next NumPad * after the reload checks every generator and gives the debit back.
        cases.Add(new("energy-save-reload", live, 0, Max, true) { MaxActivationSeconds = 4, Energy = new() { Accounting = true, RealCharge = true } });
        return cases;
    }

    /// <summary>
    /// 6D-1 passenger suite (<c>"suite": "passengers"</c>): the pilot stands up and sits down through the native seat
    /// requests while the ship is in transit. Each case starts seated (the commit needs it); a case that needs a re-seat
    /// runs only while autosave is off (a re-seat can save the world), otherwise it is SKIPPED. Warp II and III run only
    /// after every lower-speed passenger case passed. Injected cases replace one check's input; the real pilot is never
    /// harmed or moved by an injection.
    /// </summary>
    public static List<AutotestCase> Passengers(int sustainedSeconds, bool faultInjection)
    {
        var live = AutotestKind.Live;
        var inj = AutotestKind.Injected;
        (double, bool) Stand(double at) => (at, true);
        (double, bool) Sit(double at) => (at, false);
        var cases = new List<AutotestCase>
        {
            new("pax-seated-warpI", live, 0, Max, true) { MaxActivationSeconds = 5 },   // the seated path is inert: as 6C
            new("pax-stand-reseat-warpI", live, 0, Max, true) { MaxActivationSeconds = 8, Seat = [Stand(1), Sit(4)] },
            new("pax-repeat-seat-warpI", live, 0, Max, true) { MaxActivationSeconds = 10, Seat = [Stand(1), Sit(2.5), Stand(4), Sit(5.5)] },
            new("pax-sustained-warpI", live, 0, Max, true) { MaxActivationSeconds = sustainedSeconds, Seat = [Stand(1), Sit(sustainedSeconds - 4)] },
            // the pilot's own warp key while standing: brakes and exits; the pilot stays standing
            new("pax-disengage-unseated-warpI", live, 0, "^pilot disengaged$", true) { Seat = [Stand(1)], RepressAfterBreach = 3 },
            new("pax-stand-reseat-warpII", live, 1, Max, true) { MaxActivationSeconds = 8, Seat = [Stand(1), Sit(4)] },
            new("pax-stand-reseat-warpIII", live, 2, Max, true) { MaxActivationSeconds = 8, Seat = [Stand(1), Sit(4)] },
            new("pax-repeat-engagement-warpIII", live, 2, Max, true) { MaxActivationSeconds = 6, Seat = [Stand(1), Sit(3)] },
        };
        if (!faultInjection)
            return cases;
        cases.AddRange(
        [
            new("pax-c8-stuck-unseat", inj, 0, @"seat transition exceeded 3 ticks \(C8\)$", true) { Seat = [Stand(1)], Faults = new() { PaxPendingAfter = 2.5 } },
            new("pax-c6-not-alive", inj, 0, @"passenger not alive or gone \(C6\)$", true) { Seat = [Stand(1)], Faults = new() { PaxDeadAfter = 2.5 } },
            new("pax-c7-foreign", inj, 0, @"foreign character in the world \(C7\)$", true) { Seat = [Stand(1)], Faults = new() { PaxForeignAfter = 2.5 } },
            new("pax-c2-carry-error", inj, 0, @"^passenger carry inexact", true) { Seat = [Stand(1)], Faults = new() { PaxCarryErrorAfter = 2.5 } },
            new("pax-c4-strand", inj, 0, @"^passenger stranded", true) { Seat = [Stand(1)], Faults = new() { PaxStrandAfter = 2.5 } },
            new("pax-c5-left", inj, 0, @"passenger left the ship \(C5\)\)$", true) { Require = AutotestMark.StopShort, Seat = [Stand(1)], Faults = new() { PaxLeftAfter = 2.5 } },
        ]);
        return cases;
    }

    public const string RestDone = "^native baseline complete$";

    /// <summary>
    /// 6D-2/3 movement script from <paramref name="o"/> s: jetpack off, walk back, forward, left and right, turn both ways,
    /// jump once (when on the ground), then the jetpack on, up, down and off. Symmetric, so the pilot ends near where it
    /// stood up. 7.4 s long; walking and the jump count only on the ground.
    /// </summary>
    public static MoveStep[] Script(double o) =>
    [
        new(o, 0, MoveAction.JetpackOff),
        new(o + 1.0, 0.5, MoveAction.Backward), new(o + 1.6, 0.5, MoveAction.Forward),
        new(o + 2.2, 0.4, MoveAction.Left), new(o + 2.7, 0.4, MoveAction.Right),
        new(o + 3.2, 0.3, MoveAction.Yaw, 20), new(o + 3.6, 0.3, MoveAction.Yaw, -20),
        new(o + 4.2, 1.5, MoveAction.Jump),
        new(o + 6.0, 0, MoveAction.JetpackOn), new(o + 6.4, 0.3, MoveAction.Up), new(o + 6.9, 0.3, MoveAction.Down),
        new(o + 7.4, 0, MoveAction.JetpackOff),
    ];

    /// <summary>Not automatable here (needs the user, multiplayer or a world operation): always SKIPPED with the manual test.</summary>
    public static readonly (string Name, string Why)[] ManualLifecycle =
    [
        ("life-death-native", "requires user action: a real death and respawn (manual test M6); C6 logic is covered by injection"),
        ("life-unload-standing", "requires user action: exit to the main menu while standing in transit (manual test M7)"),
        ("life-save-reload", "requires user action: save and reload a world (manual test M8); the harness never saves or loads"),
        ("life-autosave-transit", "requires user action: a timed autosave during a standing transit (manual test M8)"),
        ("life-articulated-walk", "requires user action: walking onto and riding an articulated platform (manual test M5)"),
        ("life-multiple-passengers", "not supported: a warp needs exactly one alive character in the world (Phase 2 eligibility); other characters refuse the charge"),
        ("life-disconnect", "out of scope: disconnection is multiplayer only; the transit is single-player Creative"),
    ];

    /// <summary>
    /// 6D-2/3 combined suite (<c>"suite": "movement"</c>). Regression first (seated, heading lock, free pilot), then the
    /// native baseline: the movement script with the ship at rest. Then the same script in transit at Warp I-III and
    /// sustained, each judged against the rest run; disengagement while walking and on jetpack; injected C6/C7 while
    /// moving. Every movement is the character's own native input; nothing positions the pilot. Cases needing a re-seat
    /// run only with autosave off; cases the harness cannot run are SKIPPED with the manual test that covers them.
    /// </summary>
    public static List<AutotestCase> Movement(int sustainedSeconds, bool faultInjection)
    {
        var live = AutotestKind.Live;
        var inj = AutotestKind.Injected;
        (double, bool) Stand(double at) => (at, true);
        var regression = Passengers(sustainedSeconds, false);
        var cases = new List<AutotestCase>
        {
            regression.Single(c => c.Name == "pax-seated-warpI"),
            Standard(1, 60, false).Single(c => c.Name == "mouse-yaw-warpI"),
            regression.Single(c => c.Name == "pax-stand-reseat-warpI"),
            new("move-rest", live, 0, RestDone, false) { Rest = true, Seat = [Stand(0.5)], Moves = Script(1.5) },
            new("move-warpI", live, 0, Max, true) { MaxActivationSeconds = 13, CompareRest = true, Seat = [Stand(1)], Moves = Script(2) },
            new("move-disengage-walking-warpI", live, 0, "^pilot disengaged$", true)
            {
                Seat = [Stand(1)], RepressAfterBreach = 3,
                Moves = [new(2, 0, MoveAction.JetpackOff), new(2.8, 0.6, MoveAction.Backward), new(3.5, 0.6, MoveAction.Forward), new(4.2, 0.6, MoveAction.Backward)],
            },
            new("move-disengage-jetpack-warpI", live, 0, "^pilot disengaged$", true)
            {
                Seat = [Stand(1)], RepressAfterBreach = 2.6,
                Moves = [new(2, 0, MoveAction.JetpackOn), new(2.4, 0.4, MoveAction.Up), new(2.9, 0.4, MoveAction.Down), new(4, 0, MoveAction.JetpackOff)],
            },
            new("move-sustained-warpI", live, 0, Max, true)
            {
                MaxActivationSeconds = sustainedSeconds, Seat = [Stand(1)],
                Moves = [.. Enumerable.Range(0, (sustainedSeconds - 4) / 10).SelectMany(i => Script(2 + 10 * i))],
            },
            new("move-warpII", live, 1, Max, true) { MaxActivationSeconds = 13, CompareRest = true, Seat = [Stand(1)], Moves = Script(2) },
            new("move-warpIII", live, 2, Max, true) { MaxActivationSeconds = 13, CompareRest = true, Seat = [Stand(1)], Moves = Script(2) },
        };
        if (faultInjection)
            cases.AddRange(
            [
                new("move-c6-dead-walking", inj, 0, @"passenger not alive or gone \(C6\)$", true)
                    { Seat = [Stand(1)], Moves = [new(2, 0, MoveAction.JetpackOff), new(2.8, 0.6, MoveAction.Backward), new(3.5, 0.6, MoveAction.Forward)], Faults = new() { PaxDeadAfter = 3.2 } },
                new("move-c7-foreign-jetpack", inj, 0, @"foreign character in the world \(C7\)$", true)
                    { Seat = [Stand(1)], Moves = [new(2, 0, MoveAction.JetpackOn), new(2.4, 0.4, MoveAction.Up), new(3.4, 0, MoveAction.JetpackOff)], Faults = new() { PaxForeignAfter = 2.6 } },
            ]);
        cases.AddRange(ManualLifecycle.Select(m => new AutotestCase(m.Name, live, 0, "^$", false) { Skip = m.Why }));
        return cases;
    }
}
