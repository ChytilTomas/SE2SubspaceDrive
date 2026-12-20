using Xunit;

namespace SE2SubspaceDrive.Tests;

// Phase 6C: I6 baseline ownership. The native stop is a start-up allowance kept apart from the rest baseline, and a kept
// stop is used again only while the assembly it was recorded on is unchanged.
public class BaselineOwnershipTests
{
    // Values from the second live 6C run (20261209_114439_43800): the rest window and the native stop recorded before the suite.
    private static readonly RestBaseline Rest = new(0.0066, 0.00022, 0.00368, 0, 0.0086);
    private static readonly RestBaseline Stop = new(0.0480, 0.00157, 0.02041, 0, 0.0606);

    /// <summary>A 60 Hz window: <paramref name="spin"/> gives the spin at each time, the other readings stay at the rest level.</summary>
    private static IdleWindow Run(RestBaseline? stop, Func<double, double> spin, Func<double, double>? speed = null)
    {
        var w = new IdleWindow(0, Rest, null, stop);
        for (int i = 0; w.Verdict == Verdict.Pending; i++)
        {
            double t = i / 60.0;
            w.Add(t, speed?.Invoke(t) ?? 0.004, spin(t), 0.002, 0, false, true);
        }
        return w;
    }

    private static double StartUp(double t) => t < 0.2 ? 0.00053 : 0.00008;

    [Fact]
    public void Without_a_stop_baseline_the_start_up_spin_above_the_floor_fails_as_before()
    {
        var w = Run(null, StartUp);
        Assert.Equal(Verdict.Fail, w.Verdict);
        Assert.Contains("member spin 0.00053", w.Why);
        Assert.DoesNotContain("start-up", w.Why);
    }

    [Fact]
    public void A_kept_stop_allows_the_same_start_up_and_nothing_after_it()
    {
        var w = Run(Stop, StartUp);
        Assert.Equal(Verdict.Pass, w.Verdict);
        Assert.Equal(0.00157 * 1.1, w.TransientLimits!.Value.Spin, 9);
        Assert.Equal(0.0005, w.Limits.Spin, 9);   // the sustained limit is still the absolute floor
    }

    [Fact]
    public void A_high_stop_peak_never_conceals_sustained_motion()
    {
        // 0.0012 rad/s from 3 s on is under the stop's limit (0.00173) and over the rest one (0.0005).
        var w = Run(Stop, t => t < 3 ? 0.00008 : 0.0012);
        Assert.Equal(Verdict.Fail, w.Verdict);
        Assert.StartsWith("sustained member spin", w.Why);
        // The merged baseline of the old rule would have let it pass.
        Assert.True(Feed(new IdleWindow(0, RestBaseline.Largest(Rest, Stop)), t => t < 3 ? 0.00008 : 0.0012));
    }

    private static bool Feed(IdleWindow w, Func<double, double> spin)
    {
        for (int i = 0; w.Verdict == Verdict.Pending; i++)
            w.Add(i / 60.0, 0.004, spin(i / 60.0), 0.002, 0, false, true);
        return w.Verdict == Verdict.Pass;
    }

    [Fact]
    public void The_start_up_allowance_ends_at_the_transient_boundary()
    {
        Assert.Equal(Verdict.Pass, Run(Stop, t => t < 0.9 ? 0.0012 : 0.00008).Verdict);
        var late = Run(Stop, t => t is >= 1.0 and < 1.1 ? 0.0012 : 0.00008);
        Assert.Equal(Verdict.Fail, late.Verdict);
        Assert.StartsWith("sustained", late.Why);
    }

    [Fact]
    public void A_start_up_above_the_stop_limit_still_fails()
    {
        var w = Run(Stop, t => t < 0.2 ? 0.0025 : 0.00008);
        Assert.Equal(Verdict.Fail, w.Verdict);
        Assert.StartsWith("start-up member spin", w.Why);
    }

    [Fact]
    public void Sustained_speed_is_judged_against_the_rest_baseline_only()
    {
        // 0.03 m/s sits under the stop limit (0.0667) and over the rest one (0.01).
        var w = Run(Stop, t => 0.00008, t => t < 0.2 ? 0.03 : t > 5 ? 0.03 : 0.004);
        Assert.Equal(Verdict.Fail, w.Verdict);
        Assert.StartsWith("sustained member speed", w.Why);
    }

    [Fact]
    public void Runaway_growth_is_still_detected_with_a_stop_baseline()
    {
        var w = Run(Stop, t => t < 3.3 ? 0.0006 : 0.0011);
        Assert.Equal(Verdict.Fail, w.Verdict);
    }

    [Fact]
    public void A_missing_rest_baseline_stays_unverified_whatever_the_stop()
    {
        var w = new IdleWindow(0, null, "no rest baseline", Stop);
        Assert.Null(w.Stop);
        for (int i = 0; w.Verdict == Verdict.Pending; i++)
            w.Add(i / 60.0, 0.004, 0.00008, 0.002, 0, false, true);
        Assert.Equal(Verdict.Unverified, w.Verdict);
    }

    // ----- reuse of a kept stop -----

    private static BaselineKey Key(string grids = "a,b,c", double mass = 3_326_593, double[]? inertia = null, string control = "Absolute", params JointKey[] joints) =>
        new(grids, mass, inertia ?? [1e-6, 2e-6, 3e-6], control, joints);

    private static readonly JointKey Piston = new("p", false, 0, AssemblyInvariants.PistonKeyTolerance);
    private static readonly JointKey Hinge = new("h", false, 0, AssemblyInvariants.HingeKeyTolerance);
    private static readonly JointKey Rotor = new("r", false, 0.007, double.PositiveInfinity);

    [Fact]
    public void An_unchanged_assembly_matches_again_and_again()
    {
        var kept = Key(joints: [Piston, Hinge, Rotor]);
        for (int engagement = 0; engagement < 5; engagement++)
            Assert.Null(kept.Mismatch(Key(joints: [Piston, Hinge, Rotor with { Position = engagement * 1.3 }])));   // a free rotor's angle never matters
    }

    [Fact]
    public void Any_change_of_identity_topology_mass_inertia_or_control_invalidates_the_stop()
    {
        var kept = Key();
        Assert.Equal("assembly or topology changed", kept.Mismatch(Key(grids: "a,b")));
        Assert.Equal("mass changed", kept.Mismatch(Key(mass: 3_326_593 * 1.02)));
        Assert.Null(kept.Mismatch(Key(mass: 3_326_593 * 1.005)));
        Assert.Equal("inertia changed", kept.Mismatch(Key(inertia: [1e-6, 2.1e-6, 3e-6])));
        Assert.Equal("inertia changed", kept.Mismatch(Key(inertia: [1e-6, 2e-6])));
        Assert.Equal("flight-control settings changed", kept.Mismatch(Key(control: "Off")));
        Assert.Equal("mass changed", kept.Mismatch(Key(mass: double.NaN)));
    }

    [Fact]
    public void Mechanical_configuration_must_match()
    {
        var kept = Key(joints: [Piston, Hinge]);
        Assert.Equal("mechanical blocks changed", kept.Mismatch(Key(joints: [Piston])));
        Assert.Equal("mechanical configuration changed", kept.Mismatch(Key(joints: [Piston, Hinge with { Locked = true }])));
        Assert.Equal("mechanical configuration changed", kept.Mismatch(Key(joints: [Piston, Hinge with { Id = "h2" }])));
        Assert.Null(kept.Mismatch(Key(joints: [Piston with { Position = 0.2 }, Hinge with { Position = 0.09 }])));
        Assert.Equal("mechanical block moved", kept.Mismatch(Key(joints: [Piston with { Position = 0.3 }, Hinge])));
        Assert.Equal("mechanical block moved", kept.Mismatch(Key(joints: [Piston, Hinge with { Position = 0.2 }])));
    }

    [Fact]
    public void A_rigid_stop_is_not_reused_for_an_articulated_assembly_nor_the_reverse()
    {
        var rigid = Key();
        var articulated = Key(joints: [Piston, Hinge, Rotor]);
        Assert.Equal("mechanical blocks changed", rigid.Mismatch(articulated));
        Assert.Equal("mechanical blocks changed", articulated.Mismatch(rigid));
        Assert.Null(rigid.Mismatch(Key()));
        Assert.Null(articulated.Mismatch(Key(joints: [Piston, Hinge, Rotor])));
    }

    // ----- the native rest reference: several windows, frozen at the first warp -----

    // The four complete rest windows of the third live 6C run (20261209_121533_53984), residual maxima 0.00345, 0.00370, 0.00364, 0.00292.
    private static RestBaseline Window(double residual, double spin = 0.00021) => new(0.0066, spin, residual, 0, 0.0085);

    private static ReferenceEnvelope Envelope(BaselineKey? key = null, params double[] residuals)
    {
        var env = new ReferenceEnvelope(key ?? Key());
        foreach (double r in residuals)
            Assert.Equal(ReferenceOutcome.Added, env.Offer(key ?? Key(), Window(r), false, out _));
        return env;
    }

    private static Verdict Judge(RestBaseline? baseline, double sustainedResidual, RestBaseline? stop = null)
    {
        var w = new IdleWindow(0, baseline, baseline == null ? "no reference" : null, stop);
        for (int i = 0; w.Verdict == Verdict.Pending; i++)
            w.Add(i / 60.0, 0.004, 0.00024, i / 60.0 < 1.0 ? 0.002 : sustainedResidual, 0, false, true);
        return w.Verdict;
    }

    [Fact]
    public void The_reference_is_the_largest_of_at_least_three_windows()
    {
        var env = Envelope(null, 0.00345, 0.00370);
        Assert.False(env.Ready);
        env.Offer(Key(), Window(0.00364), false, out _);
        Assert.True(env.Ready);
        Assert.Equal(0.00370, env.Maximum!.Value.Residual);
        Assert.Null(new ReferenceEnvelope(Key()).Maximum);   // no window, no reference: never a pass
    }

    [Fact]
    public void Window_to_window_variability_no_longer_fails_a_native_window()
    {
        // 0.00402 m/s of ordinary rest residual: over one low window's limit (0.00292), under the three-window one.
        Assert.Equal(Verdict.Fail, Judge(Window(0.00292), 0.00402));
        Assert.Equal(Verdict.Pass, Judge(Envelope(null, 0.00345, 0.00370, 0.00364).Maximum, 0.00402));
        Assert.Equal(Verdict.Unverified, Judge(null, 0.00402));
    }

    [Fact]
    public void A_frozen_reference_never_grows_from_later_windows()
    {
        var env = Envelope(null, 0.00345, 0.00370, 0.00364);
        double before = env.Maximum!.Value.Residual;
        env.Freeze();
        // physics corruption that builds up warp after warp: every later "rest" window is a little worse
        for (double r = 0.0040; r < 0.02; r *= 1.1)
            Assert.Equal(ReferenceOutcome.FrozenIgnored, env.Offer(Key(), Window(r, spin: 0.0004), false, out _));
        Assert.Equal(before, env.Maximum!.Value.Residual);
        Assert.Equal(3, env.Count);
        // and the same progressive growth in the judged window fails at a fixed threshold instead of moving it
        var limits = new[] { 0.0040, 0.0044, 0.0048, 0.0053, 0.0058 }.Select(r => Judge(env.Maximum, r)).ToArray();
        Assert.Equal(Verdict.Pass, limits[0]);
        Assert.Equal(Verdict.Fail, limits[^1]);
        Assert.Equal(Verdict.Fail, Judge(env.Maximum, 0.0058));   // the same answer again: the threshold did not rise
    }

    [Fact]
    public void An_unfrozen_reference_keeps_the_most_recent_windows_only()
    {
        var env = Envelope(null, 0.010, 0.001, 0.001, 0.001, 0.001);
        Assert.Equal(0.010, env.Maximum!.Value.Residual);
        env.Offer(Key(), Window(0.001), false, out _);
        Assert.Equal(ReferenceEnvelope.MaxWindows, env.Count);
        Assert.Equal(0.001, env.Maximum!.Value.Residual);   // the oldest one left
    }

    [Fact]
    public void An_incompatible_window_is_not_added_and_a_locked_suite_refuses_it()
    {
        var env = Envelope(null, 0.00345, 0.00370, 0.00364);
        var other = Key(joints: [Piston]);   // a rigid reference met an articulated window
        Assert.Equal(ReferenceOutcome.Recalibrate, env.Offer(other, Window(0.001), false, out string why));
        Assert.Equal("mechanical blocks changed", why);
        Assert.Equal(ReferenceOutcome.Refused, env.Offer(other, Window(0.001), true, out _));
        Assert.Equal(0.00370, env.Maximum!.Value.Residual);
        Assert.Equal(3, env.Count);
    }

    [Fact]
    public void Every_window_is_compared_to_the_first_one_not_to_its_neighbour()
    {
        var env = new ReferenceEnvelope(Key(mass: 1000));
        Assert.Equal(ReferenceOutcome.Added, env.Offer(Key(mass: 1000), Window(0.003), false, out _));
        Assert.Equal(ReferenceOutcome.Added, env.Offer(Key(mass: 1007), Window(0.003), false, out _));
        // 1.2 % from the first window is outside the tolerance even though 0.5 % from the previous one is inside
        Assert.Equal(ReferenceOutcome.Recalibrate, env.Offer(Key(mass: 1012), Window(0.003), false, out string why));
        Assert.Equal("mass changed", why);
    }

    [Fact]
    public void Rigid_and_articulated_references_use_the_same_rules()
    {
        foreach (var key in new[] { Key(), Key(joints: [Piston, Hinge, Rotor]) })
        {
            var env = Envelope(key, 0.00345, 0.00370, 0.00364);
            Assert.True(env.Ready);
            env.Freeze();
            Assert.Equal(ReferenceOutcome.FrozenIgnored, env.Offer(key, Window(0.05), false, out _));
            Assert.Equal(0.00370, env.Maximum!.Value.Residual);
        }
    }

    [Fact]
    public void A_window_that_saw_a_joint_move_is_not_still()
    {
        JointKey[] at(double piston, double rotor, bool locked = false) => [Piston with { Position = piston, Locked = locked }, Rotor with { Position = rotor }];
        Assert.True(BaselineKey.Still(at(0, 0.1), at(0.0005, 0.1005)));
        Assert.False(BaselineKey.Still(at(0, 0.1), at(0.002, 0.1)));       // a piston moved 2 mm
        Assert.False(BaselineKey.Still(at(0, 0.1), at(0, 0.103)));         // a free rotor turned
        Assert.True(BaselineKey.Still(at(0, Math.PI - 0.0002), at(0, -Math.PI + 0.0002)));   // the angle wraps
        Assert.False(BaselineKey.Still(at(0, 0), at(0, 0, locked: true)));
        Assert.False(BaselineKey.Still(at(0, 0), [Piston]));
    }

    [Fact]
    public void Largest_takes_each_quantity_from_either_baseline()
    {
        var m = RestBaseline.Largest(new RestBaseline(1, 5, 3, 7, 2), new RestBaseline(4, 2, 6, 1, 9));
        Assert.Equal(new RestBaseline(4, 5, 6, 7, 9), m);
    }
}
