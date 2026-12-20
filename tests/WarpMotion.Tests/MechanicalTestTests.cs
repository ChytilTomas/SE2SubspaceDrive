using Xunit;

namespace SE2SubspaceDrive.Tests;

// Phase 6C: the articulated autotest's scripts, safe-travel fitting, movement verification, plan and verdict.
public class MechanicalTestTests
{
    private static JointState Joint(JointKind kind, double pos, double min, double max, double vMax = 1) =>
        new("b", kind, "g1", "g2", false, pos, min, max, 0, vMax, [0, 0, 0], [0, 0, 0]);

    [Fact]
    public void Sweep_moves_stops_reverses_and_returns()
    {
        var s = MechanicalTest.Sweep;
        Assert.Equal(7.5, MechanicalTest.Duration(s));
        Assert.Equal((1.5, -1.5), MechanicalTest.Excursion(s));
        Assert.Equal(0, MechanicalTest.Sign(s, -0.1));
        Assert.Equal(1, MechanicalTest.Sign(s, 0.5));
        Assert.Equal(0, MechanicalTest.Sign(s, 2));
        Assert.Equal(-1, MechanicalTest.Sign(s, 3));
        Assert.Equal(0, MechanicalTest.Sign(s, 8));
        Assert.Equal(2.4, MechanicalTest.MeasureAt(s), 9);
        Assert.Equal(1.5, MechanicalTest.CommandedAt(s, 2.4), 9);
        Assert.Equal(0, MechanicalTest.CommandedAt(s, 7.5), 9);   // zero net travel
    }

    [Fact]
    public void Scripts_stay_inside_the_travel_less_the_margin()
    {
        var sweep = MechanicalTest.Sweep;
        var free = Joint(JointKind.Hinge, 0, -1.5, 1.5);
        Assert.Equal(MechanicalTest.HingeSpeed, MechanicalTest.Fit(free, sweep, MechanicalTest.HingeSpeed), 9);
        // Near the top end: the sweep reverses through its start, so it is slowed to the room on the short side.
        var high = Joint(JointKind.Hinge, 1.3, -1.5, 1.5);
        Assert.Equal(0.1 / 1.5, MechanicalTest.Fit(high, sweep, MechanicalTest.HingeSpeed), 9);
        // An asymmetric script runs mirrored when that side has the room.
        MechStep[] outward = [new(0, 1), new(2, 0)];
        Assert.Equal(-MechanicalTest.HingeSpeed, MechanicalTest.Fit(high, outward, MechanicalTest.HingeSpeed), 9);
        // Room for only part of the stroke: slowed so 1.5 s covers it.
        var tight = Joint(JointKind.Hinge, 0, -0.25, 0.25);
        Assert.Equal(0.1, MechanicalTest.Fit(tight, sweep, MechanicalTest.HingeSpeed), 9);
        Assert.Equal(0, MechanicalTest.Fit(Joint(JointKind.Hinge, 0, -0.12, 0.12), sweep, MechanicalTest.HingeSpeed));
        Assert.Equal(0, MechanicalTest.Fit(Joint(JointKind.Hinge, 2, -1.5, 1.5), sweep, MechanicalTest.HingeSpeed));   // outside its travel
        var rotor = Joint(JointKind.Rotor, 0, double.NegativeInfinity, double.PositiveInfinity);
        Assert.Equal(MechanicalTest.HingeSpeed, MechanicalTest.Fit(rotor, sweep, MechanicalTest.HingeSpeed));
        Assert.Equal(0, MechanicalTest.Fit(Joint(JointKind.Rotor, 0, -0.1, 0.1), sweep, MechanicalTest.HingeSpeed));   // a rotor with local limits
        Assert.Equal(0.05, MechanicalTest.Speed(Joint(JointKind.Hinge, 0, -1, 1, vMax: 0.1)), 9);
        Assert.Equal(0, MechanicalTest.Speed(Joint(JointKind.Hinge, 0, -1, 1, vMax: double.NaN)));
    }

    [Fact]
    public void Piston_extension_goes_out_near_full_travel_and_back()
    {
        var p = Joint(JointKind.Piston, 0, 0, 2);
        var e = MechanicalTest.Extension(p, 0.25)!;
        Assert.Equal(6, e[1].At, 9);   // 1.8 m of room at 0.25 m/s, capped at 6 s
        Assert.Equal(1.2, MechanicalTest.Extension(Joint(JointKind.Piston, 0, 0, 0.5), 0.25)![1].At, 9);
        Assert.Equal(0, MechanicalTest.CommandedAt(e, MechanicalTest.Duration(e)), 9);
        Assert.Equal(0.25, MechanicalTest.Fit(p, e, 0.25), 9);
        // A retracted piston cannot sweep through its start: it gets the one-sided script, which fits.
        Assert.Same(MechanicalTest.OneSided, MechanicalTest.Script("sweep", p, 0.25));
        Assert.Equal(0.25, MechanicalTest.Fit(p, MechanicalTest.OneSided, 0.25), 9);
        Assert.Same(MechanicalTest.Sweep, MechanicalTest.Script("sweep", Joint(JointKind.Piston, 1, 0, 2), 0.25));
        Assert.Same(MechanicalTest.Sweep, MechanicalTest.Script("extend", Joint(JointKind.Hinge, 0, -1.5, 1.5), 0.15));
        Assert.Null(MechanicalTest.Extension(Joint(JointKind.Piston, 1.6, 0, 2), 0.25));
        Assert.Null(MechanicalTest.Extension(Joint(JointKind.Hinge, 0, 0, 2), 0.25));
        Assert.True(MechanicalTest.Duration(MechanicalTest.Extension(Joint(JointKind.Piston, 0, 0, 10), 0.25)!) <= MechanicalTest.MaxExtendScript);
    }

    [Fact]
    public void Movement_must_match_the_command_and_the_native_baseline()
    {
        Assert.Null(MechanicalTest.Movement("b", 0.2, 0.225, double.NaN));
        Assert.NotNull(MechanicalTest.Movement("b", 0.05, 0.225, double.NaN));
        Assert.NotNull(MechanicalTest.Movement("b", -0.2, 0.225, double.NaN));
        Assert.NotNull(MechanicalTest.Movement("b", double.NaN, 0.225, double.NaN));
        Assert.NotNull(MechanicalTest.Movement("b", 0.12, 0.225, 0.3));   // half of what it did natively is required
        Assert.Null(MechanicalTest.Movement("b", 0.16, 0.225, 0.3));
        Assert.Equal(0.1, MechanicalTest.Moved(JointKind.Rotor, 2 * Math.PI - 0.05, 0.05), 9);
        Assert.Equal(-6.18, MechanicalTest.Moved(JointKind.Hinge, 6.23, 0.05), 9);
    }

    [Fact]
    public void Verdict_never_turns_missing_into_pass()
    {
        Assert.Equal("PASS", MechanicalTest.Consolidate([CaseResult.Pass, CaseResult.Pass]));
        Assert.Equal("PARTIAL", MechanicalTest.Consolidate([CaseResult.Pass, CaseResult.Skipped]));
        Assert.Equal("UNVERIFIED", MechanicalTest.Consolidate([CaseResult.Pass, CaseResult.Unverified, CaseResult.Skipped]));
        Assert.Equal("UNVERIFIED", MechanicalTest.Consolidate([CaseResult.Skipped]));
        Assert.Equal("UNVERIFIED", MechanicalTest.Consolidate([]));
        Assert.Equal("FAIL", MechanicalTest.Consolidate([CaseResult.Pass, CaseResult.Unverified, CaseResult.Fail]));
    }

    [Fact]
    public void Plan_runs_baselines_first_then_rising_warp_levels()
    {
        JointState[] joints = [Joint(JointKind.Hinge, 0, -1.5, 1.5), Joint(JointKind.Hinge, 0, -1.5, 1.5), Joint(JointKind.Piston, 0, 0, 2)];
        var cases = MechanicalTest.Plan(joints, 30);
        Assert.Equal(cases.Count, cases.Select(c => c.Name).Distinct().Count());
        int lastNative = cases.FindLastIndex(c => c.Mech?.Native == true);
        Assert.All(cases.Take(lastNative + 1), c => Assert.True(c.Mech?.Native == true));
        var levels = cases.Skip(lastNative + 1).Select(c => c.Level).ToList();
        Assert.Equal(levels.Order(), levels);   // lower speeds first
        Assert.Equal("native-idle", cases[0].Name);
        // The ship has no rotor: its case is planned SKIPPED, never dropped.
        Assert.Contains(cases, c => c.Name == "warpI-sweep-rotor" && c.Skip != null);
        Assert.DoesNotContain(cases, c => c.Name == "warpI-sweep-hinge");
        Assert.Contains(cases, c => c.Name == "warpI-extend-piston3" && c.Skip == null);
        Assert.Contains(cases, c => c.Name == "warpII-expand" && c.Skip == null);
        Assert.Contains(cases, c => c.Name == "repeat-warpII-simultaneous");
        // Every operated warp case stops its joints StopBefore seconds before the planned exit.
        foreach (var c in cases.Where(c => c.Mech is { Native: false, Op: not "idle" }))
        {
            double script = c.Mech!.Op == "extend" ? MechanicalTest.MaxExtendScript : MechanicalTest.Duration(MechanicalTest.Sweep) * c.Mech.Repeat;
            Assert.True(c.MaxActivationSeconds >= MechPlan.Delay + script + MechPlan.StopBefore, c.Name);
        }
        var sustained = cases.Single(c => c.Name == "sustained-warpIII");
        Assert.Equal(2, sustained.Level);
        Assert.True(sustained.Mech!.Repeat >= 3);
    }

    [Fact]
    public void Plan_without_mechanisms_skips_everything()
    {
        var cases = MechanicalTest.Plan([], 30);
        Assert.All(cases, c => Assert.NotNull(c.Skip));
    }
}
