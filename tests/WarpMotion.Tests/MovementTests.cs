using SE2SubspaceDrive;
using Xunit;

namespace WarpMotion.Tests;

/// <summary>6D-2/3: movement trace, its judgement against the native rest run, and the combined suite plan.</summary>
public class MovementTests
{
    private static MoveSample At(double x, bool ground = true, bool jumping = false, bool falling = false, bool jetpack = false, bool supported = true, double g = 0) =>
        new(x, 0, 0, ground, jumping, falling, false, jetpack, supported, g);

    // walk 2 m, one jump with 30 air ticks, jetpack on 40 ticks; gravity g
    private static MoveTrace Script(double walk = 2, int air = 30, int jet = 40, double g = 0, int flicker = 0)
    {
        var t = new MoveTrace();
        for (int i = 0; i <= 20; i++) t.Add(At(walk * i / 20, g: g));
        if (air > 0) t.Add(At(walk, ground: false, jumping: true, g: g));
        for (int i = 1; i < air; i++) t.Add(At(walk, ground: false, falling: true, g: g));
        for (int i = 0; i < jet; i++) t.Add(At(walk, ground: false, jetpack: true, g: g + (i < flicker ? 9.81 : 0) * (i % 2)));
        return t;
    }

    [Fact]
    public void Trace_counts_path_jumps_air_jetpack_and_gravity_steps()
    {
        var t = Script(g: 9.81);
        Assert.Equal(2, t.Path, 6);
        Assert.Equal(2, t.GroundPath, 6);
        Assert.Equal(1, t.Jumps);
        Assert.Equal(30, t.AirTicks);
        Assert.Equal(40, t.JetpackTicks);
        Assert.Equal(0, t.GravityChanges);
        Assert.Equal(9.81, t.MeanG, 6);
        Assert.Equal(MoveKinds.Walk | MoveKinds.Jump | MoveKinds.Jetpack, t.Seen);
        Assert.True(Script(flicker: 6).GravityChanges > 0);
        var lost = new MoveTrace();
        lost.Add(At(0, supported: false));
        Assert.Equal(1, lost.UnsupportedGroundTicks);
    }

    [Fact]
    public void Evidence_is_unverified_without_input_or_any_observed_movement()
    {
        var asked = MoveKinds.Walk | MoveKinds.Jump | MoveKinds.Jetpack;
        Assert.Null(MoveJudge.Evidence(asked, Script(), 100));
        Assert.NotNull(MoveJudge.Evidence(asked, Script(), 0));                       // the input path never delivered
        Assert.NotNull(MoveJudge.Evidence(asked, new MoveTrace(), 100));              // never stood up
        Assert.NotNull(MoveJudge.Evidence(MoveKinds.Walk, Script(walk: 0.1, air: 0, jet: 0), 100));
        Assert.NotNull(MoveJudge.Evidence(asked, Script(air: 0), 100));               // every asked kind: no jump seen is UNVERIFIED, never PASS
        Assert.Null(MoveJudge.Evidence(MoveKinds.Jetpack, Script(walk: 0.1, air: 0), 100));
        var flying = new MoveTrace();                                                  // thrust flight is not a walk
        for (int i = 0; i < 40; i++) flying.Add(At(i * 0.1, jetpack: true));
        Assert.NotNull(MoveJudge.Evidence(MoveKinds.Walk, flying, 100));
    }

    [Fact]
    public void Transit_matches_rest_only_when_native_movement_support_and_gravity_are_kept()
    {
        var rest = Script(g: 9.81);
        Assert.Null(MoveJudge.Compare(Script(walk: 2.4, air: 33, g: 9.81), rest));
        Assert.NotNull(MoveJudge.Compare(Script(walk: 0.5, g: 9.81), rest));          // walking blocked or reverted
        Assert.NotNull(MoveJudge.Compare(Script(walk: 4, g: 9.81), rest));            // extra displacement: a lost carry would be far worse
        Assert.NotNull(MoveJudge.Compare(Script(air: 70, g: 9.81), rest));            // airborne much longer: support or gravity lost
        Assert.NotNull(MoveJudge.Compare(Script(jet: 0, g: 9.81), rest));             // jetpack never came on
        Assert.NotNull(MoveJudge.Compare(Script(g: 9.81, flicker: 6), rest));         // H4 flicker
        Assert.NotNull(MoveJudge.Compare(Script(g: 0), rest));                        // gravity gone in transit
        var noJump = Script(air: 0, g: 9.81);
        Assert.NotNull(MoveJudge.Compare(noJump, rest));
        var unsupported = Script(g: 9.81);
        for (int i = 0; i < 20; i++) unsupported.Add(At(2, supported: false, g: 9.81));
        Assert.NotNull(MoveJudge.Compare(unsupported, rest));
        Assert.Null(MoveJudge.Compare(Script(), Script()));                           // zero g both: fine
    }

    [Fact]
    public void Held_input_sums_keys_and_ignores_presses()
    {
        MoveStep[] s = [new(1, 1, MoveAction.Forward), new(1.5, 1, MoveAction.Backward, 0.5), new(1.2, 0, MoveAction.Jump), new(1, 1, MoveAction.Yaw, 20), new(0, 3, MoveAction.Left)];
        Assert.Equal((1f, -1f, 0f, 20f), MoveStep.Held(s, 1.2));
        Assert.Equal((0.5f, -1f, 0f, 20f), MoveStep.Held(s, 1.7));
        Assert.Equal((-0.5f, -1f, 0f, 0f), MoveStep.Held(s, 2.2));
        Assert.Equal((0f, 0f, 0f, 0f), MoveStep.Held(s, 5));
    }

    [Fact]
    public void Movement_suite_keeps_regression_runs_rest_first_and_never_passes_what_it_cannot_run()
    {
        var cases = AutotestPlan.Movement(30, true);
        Assert.Equal(cases.Count, cases.Select(c => c.Name).Distinct().Count());
        // regression first: seated inert path, heading lock with real mouse, free pilot re-seat
        Assert.Equal(["pax-seated-warpI", "mouse-yaw-warpI", "pax-stand-reseat-warpI", "move-rest"], cases.Take(4).Select(c => c.Name));
        var rest = cases.Single(c => c.Rest);
        Assert.False(rest.ExpectStarted);
        Assert.Equal(MoveKinds.Walk | MoveKinds.Jump | MoveKinds.Jetpack, rest.MoveKinds);
        int restAt = cases.IndexOf(rest);
        foreach (var c in cases.Where(c => c.CompareRest))
        {
            Assert.True(cases.IndexOf(c) > restAt);
            Assert.Equal(rest.Moves.Select(m => m.At - rest.Seat[0].At), c.Moves.Select(m => m.At - c.Seat[0].At));   // same script, same delay after the stand-up
            Assert.True(c.MoveEnd < (c.MaxActivationSeconds ?? 10));                 // the trace ends inside the transit
        }
        Assert.Equal([0, 1, 2], cases.Where(c => c.CompareRest).Select(c => c.Level).Order());
        var live = cases.Where(c => c.Kind == AutotestKind.Live && c.Skip == null).ToList();
        Assert.Equal(live.OrderBy(c => c.Level).Select(c => c.Name), live.Select(c => c.Name));   // Warp II/III after Warp I
        Assert.All(cases.Where(c => c.Kind == AutotestKind.Injected), c => { Assert.True(c.Faults.Passenger); Assert.NotEmpty(c.Moves); });
        // every lifecycle case it cannot drive is SKIPPED with its reason, never run, never a passenger case
        var skipped = cases.Where(c => c.Skip != null).ToList();
        Assert.Equal(AutotestPlan.ManualLifecycle.Length, skipped.Count);
        Assert.All(skipped, c => Assert.False(c.Passenger));
        // the sustained case repeats the script inside its activation time
        var sustained = cases.Single(c => c.Name == "move-sustained-warpI");
        Assert.True(sustained.Moves.Count(m => m.Action == MoveAction.Jump) >= 2);
        Assert.True(sustained.MoveEnd < sustained.MaxActivationSeconds);
        // every script that turns the jetpack on turns it off again (the harness restores it if a run ends first)
        Assert.All(cases.Where(c => c.Moves.Length > 0), c => Assert.NotEqual(MoveAction.JetpackOn, c.Moves.Last(m => m.Action is MoveAction.JetpackOn or MoveAction.JetpackOff).Action));
        Assert.DoesNotContain(AutotestPlan.Standard(2, 60, true), c => c.Moves.Length > 0 || c.Rest);
        Assert.DoesNotContain(AutotestPlan.Passengers(30, true), c => c.Moves.Length > 0 || c.Rest);
    }
}
