using Xunit;

namespace SE2SubspaceDrive.Tests;

// Phase 6B: shared-motion velocity writes are impulses relative to the previous velocity (native ApplyPendingVelocityChanges).
public class AssemblyMotionTests
{
    private static MemberMotion M(string id, double mass, double[] v, double[] previous, double error = 0) => new(id, mass, v, previous, error);

    [Fact]
    public void Zeroing_every_member_of_a_uniform_group_cancels_its_velocity()
    {
        double[] v = [100, 0, -50];
        var dv = AssemblyMotion.PredictedDelta([M("A", 3_000_000, [0, 0, 0], v), M("B", 50_000, [0, 0, 0], v), M("C", 30, [0, 0, 0], v)])!;
        Assert.Equal(-100, dv[0], 6);
        Assert.Equal(0, dv[1], 6);
        Assert.Equal(50, dv[2], 6);
    }

    [Fact]
    public void A_write_equal_to_the_previous_state_applies_nothing()
    {
        // The settle and transit zero writes of an already zero member: no change, no impulse.
        var dv = AssemblyMotion.PredictedDelta([M("A", 1000, [0, 0, 0], [0, 0, 0]), M("B", 10, [5, 0, 0], [5, 0, 0])])!;
        Assert.Equal(0, AssemblyMotion.Length(dv), 9);
    }

    [Fact]
    public void A_stale_previous_state_leaves_a_residual()
    {
        // Previous says 10 m/s but the group already moves at 100 m/s: zeroing removes only 10 m/s.
        var dv = AssemblyMotion.PredictedDelta([M("A", 1000, [0, 0, 0], [10, 0, 0])])!;
        Assert.Equal(-10, dv[0], 9);
    }

    [Fact]
    public void Massless_members_are_ignored_and_no_mass_gives_no_prediction()
    {
        Assert.Null(AssemblyMotion.PredictedDelta([M("A", 0, [0, 0, 0], [9, 9, 9])]));
        Assert.Null(AssemblyMotion.PredictedDelta([]));
        var dv = AssemblyMotion.PredictedDelta([M("A", 0, [0, 0, 0], [9, 9, 9]), M("B", 2, [0, 0, 0], [1, 0, 0])])!;
        Assert.Equal(-1, dv[0], 9);
    }

    [Fact]
    public void Worst_members_by_speed_and_by_pose_error()
    {
        var (fast, far) = AssemblyMotion.Worst([M("A", 1, [1, 0, 0], [0, 0, 0], 0.5), M("B", 1, [0, 3, 4], [0, 0, 0], 0.1), M("C", 1, [0, 0, 0], [0, 0, 0], 2)]);
        Assert.Equal("B", fast!.Value.Id);
        Assert.Equal("C", far!.Value.Id);
        Assert.Equal((null, null), AssemblyMotion.Worst([]));
    }
}

// Phase 6B fix: the shared-motion relocation slot and the invariants I2-I6.
public class AssemblyInvariantTests
{
    private static readonly (string, int)[] Before = [("OnProcessMotionTypeChanges", 40), ("OnUpdateSharedMotionConstraints", 39)];
    private static readonly (string, int)[] After = [("OnCollectMutatedBodies", 43), ("OnUpdateBodyClusters", 45), ("OnStep", 70)];

    [Fact]
    public void Slot_is_right_after_the_shared_motion_reconstruction()
    {
        Assert.Equal((42, (string?)null), RelocationSlot.Choose(41, Before, After, 100));
        // A later group may share the slot index: its jobs still run after the continuation.
        Assert.Equal(42, RelocationSlot.Choose(41, Before, [("OnAddGravity", 42), ("OnStep", 70)], 100).Slot);
    }

    [Fact]
    public void Slot_is_refused_when_the_native_order_does_not_hold()
    {
        Assert.Contains("OnCollectMutatedBodies", RelocationSlot.Choose(43, Before, After, 100).Why);   // a reader before the slot
        Assert.Contains("OnProcessMotionTypeChanges", RelocationSlot.Choose(41, [("OnProcessMotionTypeChanges", 42)], After, 100).Why);
        Assert.Equal(-1, RelocationSlot.Choose(99, [], [], 100).Slot);    // no group after the reconstruction
        Assert.Equal(-1, RelocationSlot.Choose(-1, [], [], 100).Slot);
    }

    [Fact]
    public void I4_limits_speed_and_growth_and_never_passes_a_missing_reading()
    {
        Assert.Null(AssemblyInvariants.Transit(0.0001, double.NaN));
        Assert.Null(AssemblyInvariants.Transit(0.04, 0.045));               // above the floor, not growing
        Assert.Null(AssemblyInvariants.Transit(0.009, 0.001));              // growing below the floor
        Assert.Contains("grows", AssemblyInvariants.Transit(0.03, 0.025));
        Assert.Null(AssemblyInvariants.Transit(0.0114, 0.0000009));         // the 04:23 / 02:50 residual: under the 0.02 floor
        Assert.Contains("above", AssemblyInvariants.Transit(0.051, double.NaN));
        Assert.NotNull(AssemblyInvariants.Transit(double.NaN, 0));
        Assert.NotNull(AssemblyInvariants.Transit(double.PositiveInfinity, 0));
    }

    private static (I4Monitor.Outcome Last, string? Failure, int Failures) Run(params double[] speeds)
    {
        var m = new I4Monitor();
        var last = I4Monitor.Outcome.Ok;
        string? failure = null;
        foreach (double s in speeds)
        {
            last = m.Step(s, out failure);
            if (last == I4Monitor.Outcome.Failed)
                return (last, failure, 1);
        }
        return (last, failure, 0);
    }

    [Fact]
    public void I4_tolerates_a_transient_residual_that_settles()
    {
        Assert.Equal(0, Run(1e-6, 2e-6, 0.0114, 1e-3).Failures);            // the logged 1 cm/s residual: never above the floor
        var m = new I4Monitor();
        Assert.Equal(I4Monitor.Outcome.Ok, m.Step(1e-6, out _));
        Assert.Equal(I4Monitor.Outcome.Tolerated, m.Step(0.03, out _));      // above the floor, grew: tolerated once
        Assert.Equal(I4Monitor.Outcome.Settling, m.Step(0.025, out _));      // strictly decaying
        Assert.Equal(I4Monitor.Outcome.Recovered, m.Step(0.015, out _));     // back under the floor
        Assert.Equal(I4Monitor.Outcome.Ok, m.Step(0.001, out _));
    }

    [Fact]
    public void I4_fails_on_sustained_acceleration_a_plateau_or_a_slow_settle()
    {
        Assert.Equal(1, Run(1e-6, 0.03, 0.035).Failures);                    // keeps growing
        Assert.Equal(1, Run(1e-6, 0.03, 0.03).Failures);                     // plateau: not decaying
        Assert.Equal(1, Run(1e-6, 0.04, 0.039, 0.038, 0.037).Failures);     // decays too slowly, still above the floor after the settle ticks
        Assert.Equal(0, Run(1e-6, 0.04, 0.039, 0.021, 0.019).Failures);     // two decaying ticks then under the floor
    }

    [Fact]
    public void I4_ceiling_and_unmeasurable_speed_fail_at_once_even_during_a_settle()
    {
        Assert.Equal(1, Run(1e-6, 0.051).Failures);                          // above 0.05 straight away
        Assert.Equal(1, Run(1e-6, 0.03, 0.06).Failures);                     // during the settle
        Assert.Equal(1, Run(1e-6, double.NaN).Failures);
        Assert.Equal(1, Run(1e-6, 0.03, double.PositiveInfinity).Failures);
    }

    [Fact]
    public void I4_repeated_excursions_neither_reset_the_settle_nor_go_on_forever()
    {
        // a second growth while the first settles is a failure, not a restart
        Assert.Equal(1, Run(1e-6, 0.03, 0.025, 0.03).Failures);
        // each excursion recovers, but the budget is three per transit
        double[] cycle = [0.03, 0.01];
        var m = new I4Monitor();
        m.Step(1e-6, out _);
        for (int i = 0; i < I4Monitor.MaxTolerated; i++)
            foreach (double s in cycle)
                Assert.NotEqual(I4Monitor.Outcome.Failed, m.Step(s, out _));
        Assert.Equal(I4Monitor.Outcome.Failed, m.Step(0.03, out string? failure));
        Assert.Contains("already tolerated", failure);
    }

    [Fact]
    public void I4_persistent_drift_under_the_floor_never_trips_and_slow_drift_above_it_does()
    {
        Assert.Equal(0, Run(0.010, 0.011, 0.012, 0.013, 0.0145, 0.0165, 0.018, 0.0195).Failures);   // below the floor, as before
        Assert.Equal(1, Run(0.0195, 0.0205, 0.0215, 0.0225).Failures);                                  // crosses the floor and keeps growing
    }

    [Fact]
    public void I5_limits_exit_speed()
    {
        Assert.Null(AssemblyInvariants.Exit(0.05));
        Assert.NotNull(AssemblyInvariants.Exit(0.0501));
        Assert.NotNull(AssemblyInvariants.Exit(double.NaN));
    }

    [Fact]
    public void I2_and_I3_compare_Havok_with_the_group_record_and_the_members()
    {
        // Live 6B reading: Havok values are the game values times the mass converter scale (1000).
        double[] hInertia = [3.29688E-07, 2.92435E-07, 1.17719E-06], gInertia = [3.29787E-10, 2.91509E-10, 1.17534E-09];
        Assert.Null(AssemblyInvariants.Com(0.0001));
        Assert.Contains("centre of mass", AssemblyInvariants.Com(0.0101));
        Assert.EndsWith("not measurable", AssemblyInvariants.Com(double.NaN));
        Assert.Null(AssemblyInvariants.Mass(0.000301361, 3.00608E-07, hInertia, gInertia, 1000, 3326593));
        Assert.Contains("inverse mass", AssemblyInvariants.Mass(0.000301361, 3.00608E-07, hInertia, gInertia, 900, 3326593));
        Assert.Contains("member sum", AssemblyInvariants.Mass(0.000301361, 3.00608E-07, hInertia, gInertia, 1000, 3000000));
        Assert.Contains("inertia", AssemblyInvariants.Mass(0.000301361, 3.00608E-07, [3.29688E-07, 2.92435E-07, 2E-06], gInertia, 1000, 3326593));
        Assert.EndsWith("not measurable", AssemblyInvariants.Mass(0.000301361, 3.00608E-07, hInertia, gInertia, double.NaN, 3326593));
        Assert.NotNull(AssemblyInvariants.Mass(double.NaN, 3.00608E-07, hInertia, gInertia, 1000, 3326593));
    }

    // 60 Hz window of 10 s from t=100; f gives (speed, spin, residual, spread) at the elapsed seconds.
    private static IdleWindow Run(RestBaseline? baseline, Func<double, (double Speed, double Spin, double Residual, double Spread)> f)
    {
        var w = new IdleWindow(100, baseline, baseline == null ? "no complete 10 s rest window before the charge" : null);
        for (int i = 0; i <= 600 && w.Verdict == Verdict.Pending; i++)
        {
            double t = i / 60.0;
            var (speed, spin, residual, spread) = f(t);
            w.Add(100 + t, speed, spin, residual, spread, false, true);
        }
        return w;
    }

    private static readonly RestBaseline LightShip = new(0, 0.0109, 0, 0);          // run 20261209_015837_93872, single grid
    private static readonly RestBaseline DockedShip = new(0.044, 0.00025, 0.00414, 0);   // the docked ship's rest baseline

    [Fact]
    public void I6_passes_within_the_baseline_margin_and_reports_both_measurements()
    {
        var w = Run(LightShip, t => (0, 0.0114, 0, 0));           // 4.6 % above the baseline: inside the 10 % margin
        Assert.Equal(Verdict.Pass, w.Verdict);
        Assert.Equal(0.0114, w.MaxSpin, 9);
        Assert.Equal(0.0109 * 1.10, w.Limits.Spin, 9);
        Assert.Equal(AssemblyInvariants.IdleSpeed, w.Limits.Speed, 9);   // the absolute speed limit is the larger one
        Assert.Equal(Verdict.Pass, Run(DockedShip, t => (0.0074, 0.00024, 0.00394, 0)).Verdict);
    }

    [Fact]
    public void I6_fails_above_the_baseline_margin_or_above_the_absolute_limit_when_that_is_larger()
    {
        Assert.Contains("member spin", Run(LightShip, t => (0, 0.0125, 0, 0)).Why);
        var quiet = new RestBaseline(0, 0, 0, 0);
        Assert.Equal(Verdict.Pass, Run(quiet, t => (0.009, 0.0004, 0, 0)).Verdict);      // under both absolute limits
        Assert.Contains("member speed", Run(quiet, t => (0.011, 0, 0, 0)).Why);
        Assert.Contains("member spin", Run(quiet, t => (0, 0.0006, 0, 0)).Why);
    }

    [Fact]
    public void I6_judges_the_non_rigid_residual_and_spread_only_against_the_baseline()
    {
        Assert.Contains("non-rigid residual", Run(DockedShip, t => (0, 0, 0.0050, 0)).Why);       // above 0.00414 * 1.1
        Assert.Contains("non-rigid residual", Run(LightShip, t => (0, 0.0109, 0.0001, 0)).Why);   // baseline 0: no absolute allowance
        Assert.Contains("spread", Run(LightShip, t => (0, 0.0109, 0, 0.001)).Why);
    }

    // Docked ship of run 20261209_022012_34324: the residual and the rotational member speed follow the spin (about 16.6 m and 38 m per rad/s).
    private static readonly RestBaseline Docked = new(0.0069, 0.00023, 0.00388, 0, 0.0088);

    [Fact]
    public void I6_scales_residual_and_rotational_speed_with_a_spin_above_the_baseline_but_inside_its_limit()
    {
        // engagement 3: a 0.2 s start-up of spin 0.00035 (baseline 0.00023, limit 0.0005), residual 0.00592, member speed 0.0108
        var w = Run(Docked, t => t < 0.2 ? (0.0108, 0.00035, 0.00592, 0) : (0.0035, 0.00022, 0.0035, 0));
        Assert.Equal(Verdict.Pass, w.Verdict);
        Assert.Equal(0.00035 / 0.00023, w.SpinScale, 6);
        Assert.Equal(0.00388 * 1.1 * w.SpinScale, w.Limits.Residual, 9);
        // engagement 5: spin 0.00027, residual 0.00448 against a 0.00350 baseline
        Assert.Equal(Verdict.Pass, Run(new(0.0067, 0.00022, 0.00350, 0, 0.0085), t => t < 0.2 ? (0.0085, 0.00027, 0.00448, 0) : (0.0030, 0.0002, 0.0017, 0)).Verdict);
    }

    [Fact]
    public void I6_spin_scaling_does_not_forgive_a_residual_the_spin_does_not_explain()
    {
        Assert.Contains("non-rigid residual", Run(Docked, t => (0.0069, 0.00023, 0.0050, 0)).Why);        // same spin, 29 % more residual
        Assert.Contains("non-rigid residual", Run(Docked, t => (0.0108, 0.00035, 0.0080, 0)).Why);        // spin 1.52x, residual 2.06x
        Assert.Contains("member spin", Run(Docked, t => (0.0069, 0.0006, 0.0035, 0)).Why);                // the spin limit itself still holds
        Assert.Equal(1, Run(LightShip, t => (0, 0.0109, 0, 0)).SpinScale);                                // a spin at the baseline's does not scale
        Assert.Equal(1, new IdleWindow(0, new RestBaseline(0, 0, 0, 0)).SpinScale);                       // a baseline without spin gives no ratio
    }

    [Fact]
    public void I6_is_unverified_without_a_valid_baseline_never_a_pass()
    {
        var w = Run(null, t => (0, 0.00001, 0, 0));              // quiet, but there is nothing to compare with
        Assert.Equal(Verdict.Unverified, w.Verdict);
        Assert.Contains("rest window", w.Why);
        Assert.Equal(0.00001, w.MaxSpin, 9);                      // the absolute measurement is still reported
        Assert.True(double.IsNaN(w.Limits.Residual));
    }

    [Fact]
    public void I6_rejects_runaway_growth_whatever_the_baseline_and_even_without_one()
    {
        var huge = new RestBaseline(5, 5, 5, 5);
        Func<double, (double, double, double, double)> growing = t => (0, 0.0006 + 0.0024 * (t / 10), 0, 0);   // 0.0006 -> 0.003 rad/s
        Assert.Contains("runaway", Run(huge, growing).Why);
        Assert.Contains("runaway", Run(null, growing).Why);        // a failure outranks "unverified"
        Assert.Contains("runaway: speed", Run(huge, t => (0.002 + 0.02 * (t / 10), 0, 0, 0)).Why);
        Assert.Equal(Verdict.Pass, Run(LightShip, t => (0, 0.0109, 0, 0)).Verdict);              // a steady oscillation is not growth
    }

    [Fact]
    public void I6_is_incomplete_on_input_a_lost_member_or_an_unmeasurable_reading()
    {
        Assert.Equal(Verdict.Incomplete, new IdleWindow(0, LightShip).Add(1, 0, 0, 0, 0, true, true));
        Assert.Equal(Verdict.Incomplete, new IdleWindow(0, LightShip).Add(1, 0, 0, 0, 0, false, false));
        Assert.Equal(Verdict.Incomplete, new IdleWindow(0, LightShip).Add(1, double.NaN, 0, 0, 0, false, true));
        Assert.Equal(Verdict.Incomplete, new IdleWindow(0, LightShip).Add(1, 0, 0, double.NaN, 0, false, true));   // residual not measurable
        var w = new IdleWindow(0, LightShip);
        w.Add(1, 0, 0, 0, 0, false, true);
        Assert.Equal(Verdict.Pending, w.Verdict);                 // a breach no longer ends the window early
        Assert.Equal(Verdict.Incomplete, w.Cancel("warp charge started"));
        Assert.Equal("warp charge started", w.Why);
        Assert.Equal(Verdict.Pending, new IdleWindow(0, LightShip).Add(1, 0.5, 0.5, 0, 0, false, true));
    }
}

public class ReleaseDiagnosticsTests
{
    private static BodyState Body(double mass, double[] center, double[] v, double[] w) => new(mass, center, v, w);

    [Fact]
    public void A_rigid_rotation_is_all_tangential_and_has_no_residual()
    {
        double[] w = [0, 0, 0.002], v0 = [0.001, 0, 0];
        // Two equal bodies at +-10 m on x: v = v0 + w x r = v0 +- (0, 0.02, 0).
        var split = RigidMotion.Split([
            Body(1000, [10, 0, 0], [0.001, 0.02, 0], w),
            Body(1000, [-10, 0, 0], [0.001, -0.02, 0], w)])!.Value;
        Assert.Equal(0.001, split.Speed, 9);
        Assert.Equal(0.002, split.Spin, 9);
        Assert.Equal(0.02, split.Tangential, 9);
        Assert.Equal(0, split.Residual, 9);
        Assert.Equal(0, split.Spread, 9);
        Assert.Equal(0.001, v0[0]);
    }

    [Fact]
    public void A_member_that_moves_on_its_own_shows_as_residual_and_spread()
    {
        var split = RigidMotion.Split([
            Body(1000, [10, 0, 0], [0, 0, 0], [0, 0, 0]),
            Body(1000, [-10, 0, 0], [0.01, 0, 0], [0, 0, 0.001])])!.Value;
        Assert.Equal(0.005, split.Speed, 9);
        Assert.Equal(0.005, split.Tangential, 9);      // the mean spin 0.0005 rad/s at 10 m
        Assert.Equal(0.005 * Math.Sqrt(2), split.Residual, 9);   // each body is 0.005 from the mean along x, and rotation explains 0.005 along y the other way
        Assert.Equal(0.0005, split.Spread, 9);
    }

    [Fact]
    public void A_split_without_mass_or_with_a_missing_reading_is_unmeasured()
    {
        Assert.Null(RigidMotion.Split([]));
        Assert.Null(RigidMotion.Split([Body(0, [0, 0, 0], [0, 0, 0], [0, 0, 0])]));
        Assert.Null(RigidMotion.Split([Body(1, [0, 0, 0], [double.NaN, 0, 0], [0, 0, 0])]));
    }

    [Fact]
    public void A_damped_oscillation_flips_every_sample_and_a_drift_never_does()
    {
        var wobble = new MotionTrace(10);
        double a = 0.004;
        for (int i = 0; i < 6; i++, a *= -0.5)
            wobble.Add(10 + i / 60.0, 0, Math.Abs(a), [a, 0, 0], null);
        Assert.Equal(5, wobble.Flips);
        Assert.Equal(0.004, wobble.MaxSpin, 9);
        Assert.Equal(0, wobble.PeakSpinAt, 9);
        Assert.Equal(2.0 / 60, wobble.LastExceedAt, 9);   // 0.004, 0.002, 0.001 exceed the 0.0005 limit; 0.0005 does not
        var drift = new MotionTrace(0);
        for (int i = 0; i < 6; i++)
            drift.Add(i, 0.001, 0.0002, [0.0002, 0, 0], null);
        Assert.Equal(0, drift.Flips);
        Assert.True(double.IsNaN(drift.LastExceedAt));
    }

    [Fact]
    public void A_trace_counts_unmeasurable_readings_instead_of_folding_them_in()
    {
        var t = new MotionTrace(0);
        t.Add(1, double.NaN, 0, [0, 0, 0], null);
        t.Add(2, 0, 0, [double.NaN, 0, 0], null);
        Assert.Equal(2, t.Missing);
        Assert.Equal(0, t.Samples);
        Assert.Contains("missing=2", t.Text);
    }
}
