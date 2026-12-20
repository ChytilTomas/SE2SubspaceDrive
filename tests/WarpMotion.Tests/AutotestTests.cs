using Xunit;

namespace SE2SubspaceDrive.Tests;

// Phase 5: the autotest matrix, its synthetic activation key, fault injection and cleanup invariants. These are
// simulated checks of the harness logic against the pure warp classes; the live engine is not involved.
public class AutotestTests
{
    private const double Tick = 1.0 / 60;

    private static AutotestCase Case(string name) =>
        AutotestPlan.Standard(2, 60, true).Single(c => c.Name == name);

    [Fact]
    public void Matrix_has_unique_names_live_cases_first_and_the_faulting_case_last()
    {
        var cases = AutotestPlan.Standard(3, 60, true);
        Assert.Equal(cases.Count, cases.Select(c => c.Name).Distinct().Count());
        Assert.Equal(9, cases.Count(c => c.Name.StartsWith("cycle")));
        int firstInjected = cases.FindIndex(c => c.Kind == AutotestKind.Injected);
        Assert.All(cases.Take(firstInjected), c => Assert.Equal(AutotestKind.Live, c.Kind));
        Assert.All(cases.Skip(firstInjected), c => Assert.Equal(AutotestKind.Injected, c.Kind));
        Assert.True(cases[^1].FaultsLaunch);
        Assert.Single(cases, c => c.FaultsLaunch);
        Assert.Equal(60, Case("prolonged").MaxActivationSeconds);
    }

    [Fact]
    public void Without_fault_injection_only_live_cases_remain()
    {
        var cases = AutotestPlan.Standard(1, 30, false);
        Assert.All(cases, c => Assert.Equal(AutotestKind.Live, c.Kind));
        Assert.DoesNotContain(cases, c => c.FaultsLaunch);
    }

    // Replays a case's synthetic key against the real ActivationHold, as the driver and Hooks do.
    private static (HoldState Final, double At, bool? Disengage) Replay(AutotestCase c, double breach, double until)
    {
        long releases = 0;
        bool down = false;
        ActivationHold? hold = null;
        bool? disengage = null;
        for (double t = 0; t < until; t += Tick)
        {
            bool now = c.KeyDown(t, t >= breach ? breach : double.NaN);
            bool press = now && !down;
            if (down && !now)
                releases++;
            if (!double.IsNaN(c.RepeatAfterBreach) && Math.Abs(t - (breach + c.RepeatAfterBreach)) < Tick / 2)
                press = true;
            down = now;
            if (press && hold == null)
                hold = new ActivationHold(t, releases);
            else if (press && t >= breach)
                disengage = hold!.Value.CanDisengage(releases);
            if (hold is { } h && t < breach && h.Update(t, down, releases) == HoldState.Cancelled)
                return (HoldState.Cancelled, t, disengage);
        }
        return (HoldState.Charged, until, disengage);
    }

    [Fact]
    public void Charge_cancel_releases_at_one_and_a_half_seconds()
    {
        var (state, at, _) = Replay(Case("charge-cancel"), breach: 3.1, until: 5);
        Assert.Equal(HoldState.Cancelled, state);
        Assert.InRange(at, 1.49, 1.52);
    }

    [Fact]
    public void Full_cycles_hold_through_the_charge_and_never_press_again()
    {
        var (state, _, disengage) = Replay(Case("cycle1-warpIII"), breach: 3.05, until: 14);
        Assert.Equal(HoldState.Charged, state);
        Assert.Null(disengage);
    }

    [Fact]
    public void A_repeated_press_without_release_cannot_disengage()
    {
        var (_, _, disengage) = Replay(Case("held-key-repeat"), breach: 3.05, until: 6);
        Assert.False(disengage);
    }

    [Fact]
    public void Release_then_press_disengages()
    {
        var (_, _, disengage) = Replay(Case("held-then-repress"), breach: 3.05, until: 8);
        Assert.True(disengage);
    }

    [Fact]
    public void Judge_checks_reason_started_and_required_marks()
    {
        var c = Case("stop-short-retry");
        Assert.Null(c.Judge("stopped short (destination not free)", true, AutotestMark.StopShort | AutotestMark.Retried | AutotestMark.Held));
        Assert.Contains("missing Retried", c.Judge("stopped short (destination not free)", true, AutotestMark.StopShort));
        Assert.Contains("does not match", c.Judge("maximum activation duration reached", true, AutotestMark.StopShort | AutotestMark.Retried));
        Assert.Contains("started=False", Case("prolonged").Judge("maximum activation duration reached", false, 0));
        Assert.Null(Case("deviation-exit").Judge("grid position deviation 5.00 m", true, 0));
    }

    [Fact]
    public void Faults_are_inert_before_the_breach_and_outside_their_window()
    {
        var f = new FaultState(new FaultPlan { ProbeDelay = 4, FailSegmentFrom = 3, ObstacleAfter = 2.5, ObstacleAhead = 20000, DeviationAfter = 1, DiscontinuityAfter = 1, ThrowAfter = 1 }, chargeStart: 10);
        Assert.True(f.ProbeDelayed(13.9));
        Assert.False(f.ProbeDelayed(14));
        Assert.False(f.FailSegment(2));
        Assert.True(f.FailSegment(3));
        Assert.False(f.ObstacleHit(0, 1e9, 0, 100));     // no breach yet
        Assert.Equal(0, f.ExtraDeviation(100));
        Assert.False(f.Throw(100));
        f.BreachAt = 13;
        Assert.False(f.Discontinuity(13.9));
        Assert.True(f.Discontinuity(14));
        Assert.False(f.Discontinuity(14.1));             // once
        Assert.Equal(5, f.ExtraDeviation(14));
        Assert.True(f.Throw(14));
        Assert.False(new FaultState(new FaultPlan(), 0).FailSegment(1));
    }

    [Fact]
    public void Moving_obstacle_is_fixed_where_it_appeared_and_found_by_the_sweep_bisection()
    {
        var f = new FaultState(new FaultPlan { ObstacleAfter = 2.5, ObstacleAhead = 20000 }, 0) { BreachAt = 3 };
        Assert.False(f.ObstacleHit(0, 1e9, 1000, 5.4));
        Assert.False(f.ObstacleHit(20000, 30000, 17000, 5.5));   // appears now, fixed at 37000
        Assert.True(f.ObstacleHit(36000, 38000, 30000, 6));
        var route = new RouteClearance(20, 220);
        route.Extend(45056, 1e9, 0);
        foreach (var s in route.Segments)
            RouteClearance.Loaded(s, 0.2);
        foreach (var s in route.Segments)
            route.Verify(s, 17000, 6, (a, b) => f.ObstacleHit(a, b, 17000, 6));
        Assert.InRange(route.ClearedEnd(17000, 6), 37000 - RouteClearance.Resolution, 37000);
    }

    [Theory]
    [InlineData(20000, true)]    // moving-obstacle: braking fits, the ship proceeds and brakes later
    [InlineData(8000, false)]    // sudden-obstacle: inside the stopping distance, emergency stop
    public void Obstacle_distance_decides_brake_or_emergency_stop_at_warp_II(double ahead, bool proceeds)
    {
        var expected = proceeds ? ClearanceDecision.Proceed : ClearanceDecision.Stop;
        var motion = new WarpMotion(10000, WarpSettings.Default);
        motion.Advance(2.5);
        double s = motion.Distance;
        Assert.Equal(expected, RouteClearance.Plan(motion, Tick, s + ahead - RouteClearance.Resolution, 220, out _));
    }

    [Fact]
    public void Destination_hold_injection_holds_then_proceeds_before_the_timeout()
    {
        var f = new FaultState(new FaultPlan { DestinationOccupiedFor = 1.5 }, 0);
        var gate = new ArrivalGate(5000, 4980, 0) { LoadedAt = 0.1 };
        int index = f.Gate(gate);
        var decisions = new List<(double T, ArrivalDecision D)>();
        for (double t = 0.1; t < 4; t += 0.1)
        {
            gate.Record(true, f.Occupied(index, gate.RequestedAt, gate.HoldSince, t), t);
            decisions.Add((t, gate.Decide(4990, false, t)));
        }
        Assert.Equal(ArrivalDecision.Hold, decisions[0].D);
        var proceed = decisions.First(d => d.D == ArrivalDecision.Proceed);
        Assert.InRange(proceed.T, 1.55, 1.75);
        Assert.DoesNotContain(decisions, d => d.D == ArrivalDecision.Blocked);
    }

    [Fact]
    public void Blocked_destination_then_occupied_stop_short_pose_blocks_and_retries()
    {
        var f = new FaultState(new FaultPlan { DestinationNotFree = true, StopShortOccupiedFor = 6 }, 0);
        var first = new ArrivalGate(5000, 4980, 0) { LoadedAt = 0.1 };
        Assert.Equal(0, f.Gate(first));
        first.Record(f.FreeSpace(0, true), f.Occupied(0, 0, double.NaN, 0.2), 0.2);
        Assert.Equal(ArrivalDecision.Blocked, first.Decide(4990, false, 0.2));
        Assert.Equal("destination not free", first.Blocked(0.2));

        var stopShort = new ArrivalGate(4000, 3980, 1) { LoadedAt = 1.1 };
        Assert.Equal(1, f.Gate(stopShort));
        Assert.Null(f.FreeSpace(1, null));           // the ship overlaps its own pose: not evaluable
        ArrivalDecision d = ArrivalDecision.Hold;
        double t = 1.2;
        for (; t < 8 && d == ArrivalDecision.Hold; t += 0.1)
        {
            stopShort.Record(null, f.Occupied(1, stopShort.RequestedAt, stopShort.HoldSince, t), t);
            d = stopShort.Decide(4000, true, t);
        }
        Assert.Equal(ArrivalDecision.Blocked, d);
        Assert.Equal("destination occupied", stopShort.Blocked(t));
        var retry = new ArrivalGate(4000, 3980, t) { LoadedAt = t + 0.1 };
        Assert.Equal(2, f.Gate(retry));
        Assert.False(f.Occupied(2, retry.RequestedAt, double.NaN, t + 0.2));   // the retry gate is not injected
    }

    [Fact]
    public void Cleanup_snapshot_reports_every_leak_and_waits_for_orphans()
    {
        var clean = new CleanupSnapshot(TransitState.Idle, false, false, 0, false, 0, false, 0, false, false, false, false, false);
        Assert.Empty(clean.Violations(true));
        Assert.Empty((clean with { PendingOrphans = 2 }).Violations(false));
        Assert.Single((clean with { PendingOrphans = 2 }).Violations(true));
        var dirty = new CleanupSnapshot(TransitState.Releasing, true, true, 5, true, 3, true, 1, true, true, true, true, true);
        Assert.Equal(9, dirty.Violations(true).Count);
    }

    [Fact]
    public void Cleanup_snapshot_checks_every_assembly_member_after_exit()
    {
        var clean = new CleanupSnapshot(TransitState.Idle, false, false, 0, false, 0, false, 0, false, false, false, false, false);
        Assert.Empty((clean with { ExitMembers = 3, MemberDrift = 0.01, MemberExitSpeed = 0.05 }).Violations(true));
        Assert.Empty((clean with { ExitMembers = 0, MemberDrift = double.NaN, MemberExitSpeed = 9 }).Violations(true));  // no exit this case
        Assert.Contains("drift", Assert.Single((clean with { ExitMembers = 3, MemberDrift = 0.2 }).Violations(true)));
        Assert.Contains("drift", Assert.Single((clean with { ExitMembers = 3, MemberDrift = double.NaN }).Violations(true)));
        Assert.Contains("exit speed", Assert.Single((clean with { ExitMembers = 1, MemberExitSpeed = 2 }).Violations(true)));
        Assert.Contains("missing", Assert.Single((clean with { ExitMembers = 3, MissingMembers = 1, MemberDrift = double.NaN }).Violations(true)));
        Assert.Contains("exit speed", Assert.Single((clean with { ExitMembers = 1, MemberExitSpeed = 0.06 }).Violations(true)));   // I5
    }

    [Fact]
    public void Cleanup_snapshot_requires_a_passed_post_exit_idle_window()
    {
        var clean = new CleanupSnapshot(TransitState.Idle, false, false, 0, false, 0, false, 0, false, false, false, false, false);
        Assert.Empty((clean with { Idle = Verdict.Pass }).Violations(true));
        Assert.Contains("Fail", Assert.Single((clean with { Idle = Verdict.Fail, IdleWhy = "drift" }).Violations(true)));
        Assert.Contains("Incomplete", Assert.Single((clean with { Idle = Verdict.Incomplete, IdleWhy = "pilot flight input" }).Violations(true)));
    }

    [Fact]
    public void Matrix_repeats_the_ship_right_after_its_idle_check()
    {
        var cases = AutotestPlan.Standard(1, 30, false);
        int i = cases.FindIndex(c => c.Name == "repeat-warpI");
        Assert.True(i > 0);
        Assert.Equal("repeat-warpIII", cases[i + 1].Name);
        Assert.Equal(2, cases[i + 1].Level);
        Assert.All(cases.Skip(i).Take(2), c => Assert.True(c.ExpectStarted));
    }

    // Heading-lock fix: the mouse cases feed real mouse look while locked and always stop before the lock is released.
    [Fact]
    public void Mouse_cases_stop_before_every_release_path()
    {
        var cases = AutotestPlan.Standard(1, 30, true).Where(c => c.Mouse != null).ToList();
        Assert.Equal(5, cases.Count);
        foreach (var c in cases.Where(c => c.ExpectStarted))
        {
            double end = c.MouseFrom + c.MouseFor;
            double release = c.MaxActivationSeconds is { } max ? max - 1 : !double.IsNaN(c.RepressAfterBreach) ? c.RepressAfterBreach : c.Faults.ObstacleAfter;
            Assert.True(end < release, $"{c.Name}: mouse until {end} s, release at {release} s");
            Assert.Equal((0, 0), c.MouseAt(c.MouseFrom - 0.01 + 10, 10));
            Assert.NotEqual((0, 0), c.MouseAt(c.MouseFrom + 10, 10));
            Assert.Equal((0, 0), c.MouseAt(end + 10, 10));
            Assert.Equal((0, 0), c.MouseAt(5, double.NaN));   // nothing before the breach
            var (yaw, pitch) = c.Mouse!.Value;   // ControlData rotation = mouse x 0.0015 must exceed the 0.01 input threshold 3x
            Assert.True(Math.Sqrt(yaw * yaw + pitch * pitch) * 0.0015 > 0.03, $"{c.Name}: mouse too weak to register as rotation input");
        }
        var cancel = Case("mouse-charge-cancel");
        Assert.False(cancel.ExpectStarted);
        Assert.NotEqual((0, 0), cancel.MouseAt(0.5, double.NaN));   // steering while unlocked, during the charge
        Assert.Equal(AutotestKind.Injected, Case("mouse-emergency-stop").Kind);
    }

    [Fact]
    public void Mouse_judgement_needs_the_input_to_arrive_and_no_stored_target_drift()
    {
        var c = Case("mouse-yaw-warpI");
        Assert.Equal((null, null), c.JudgeMouse(180, 170, 0.02));
        Assert.Equal((null, null), c.JudgeMouse(180, 170, double.NaN));   // no reticle steering: I6 alone judges
        Assert.NotNull(c.JudgeMouse(180, 170, 40.1).Failure);
        Assert.NotNull(c.JudgeMouse(0, 0, 0).Unverified);
        Assert.NotNull(c.JudgeMouse(180, 0, 0).Unverified);
        Assert.Equal((null, null), Case("mouse-charge-cancel").JudgeMouse(48, 0, 30));
        Assert.Equal((null, null), Case("cycle1-warpI").JudgeMouse(0, 0, double.NaN));
    }

    [Fact]
    public void EngageSuiteCoversRestMidAndLimit()
    {
        // 6.5-8: rest, an intermediate speed and the native limit, thrust held through the engage or released
        var cases = AutotestPlan.Engage();
        Assert.Contains(cases, c => c.Approach is { Speed: 0, HoldThrust: true });
        Assert.Contains(cases, c => c.Approach is { Speed: 100, HoldThrust: true });
        Assert.Contains(cases, c => c.Approach is { Speed: 100, HoldThrust: false });
        Assert.Contains(cases, c => c.Approach is { HoldThrust: true } a && double.IsPositiveInfinity(a.Speed));
        Assert.Contains(cases, c => c.Approach is { HoldThrust: false } a && double.IsPositiveInfinity(a.Speed));
        Assert.All(cases, c => Assert.Equal(AutotestPlan.Max, c.Expect));
        Assert.Equal(cases.Count, cases.Select(c => c.Name).Distinct().Count());
        var limit = new ApproachPlan(double.PositiveInfinity, true);
        Assert.Equal(299, limit.Target(300));
        Assert.True(limit.EngagedAtSpeed(240, 300));
        Assert.False(limit.EngagedAtSpeed(200, 300));
        Assert.False(limit.EngagedAtSpeed(double.NaN, 300));   // no engage recorded
        Assert.True(new ApproachPlan(0, true).EngagedAtSpeed(1.2, 300));
        // clear ahead: 5 s of flight and a stop at the observed acceleration (never under 0.5 m/s^2), plus 500 m
        Assert.Equal(500 + 1500 + 300.0 * 300 / 20, ApproachPlan.ClearAhead(300, 10), 6);
        Assert.Equal(500 + 500 + 100.0 * 100 / 1, ApproachPlan.ClearAhead(100, 0), 6);
    }
}
