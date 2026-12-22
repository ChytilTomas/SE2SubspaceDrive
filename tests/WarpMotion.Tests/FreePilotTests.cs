using SE2SubspaceDrive;
using Xunit;

namespace WarpMotion.Tests;

/// <summary>Phase 6D-1: free-pilot checks, judgement and the passenger suite plan.</summary>
public class FreePilotTests
{
    [Theory]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, true, false)]
    [InlineData(false, true, true, false)]
    [InlineData(true, false, false, true)]
    [InlineData(true, false, true, true)]
    [InlineData(false, false, false, true)]
    public void C7_skips_only_NPCs(bool player, bool npc, bool scripted, bool stop)
    {
        int others = FreePilotCheck.BlocksC7(player, npc, scripted) ? 1 : 0;
        var result = FreePilotCheck.Before(true, true, others, false, false, false, 0);
        Assert.Equal(stop ? SeatStep.StopShort : SeatStep.Relocate, result.Step);
    }

    [Fact]
    public void Before_write_exits_on_C6_and_C7_and_holds_a_pending_unseat_at_most_three_ticks()
    {
        Assert.Equal(SeatStep.Relocate, FreePilotCheck.Before(true, true, 0, false, false, false, 0).Step);   // seated: teleport phase fine
        Assert.Equal(SeatStep.Relocate, FreePilotCheck.Before(true, true, 0, false, true, true, 0).Step);    // free at the slot
        Assert.Equal(SeatStep.Hold, FreePilotCheck.Before(true, true, 0, false, true, false, 0).Step);       // free in the teleport phase
        Assert.Equal(SeatStep.Hold, FreePilotCheck.Before(true, true, 0, true, false, true, 2).Step);        // pending, third tick
        // live: the native seat exit undoes a carry in the stand-up tick (pilot left one ship step behind), so hold it
        Assert.Equal(SeatStep.Hold, FreePilotCheck.Before(true, true, 0, false, true, true, 0, justUnseated: true).Step);
        var stop = FreePilotCheck.Before(true, true, 0, true, false, true, 3);
        Assert.Equal((SeatStep.StopShort, "seat transition exceeded 3 ticks (C8)"), stop);
        Assert.Equal("passenger not alive or gone (C6)", FreePilotCheck.Before(false, true, 0, false, true, true, 0).Reason);
        Assert.Equal("passenger not alive or gone (C6)", FreePilotCheck.Before(true, false, 0, false, true, true, 0).Reason);
        Assert.Equal("foreign character in the world (C7)", FreePilotCheck.Before(true, true, 1, false, true, true, 0).Reason);
    }

    [Fact]
    public void After_tick_checks_C6_C1_C4_C5_in_order()
    {
        Assert.Equal(FreeAction.Continue, FreePilotCheck.After(true, false, false, false, 0.2, 0).Action);
        Assert.Equal(FreeAction.Exit, FreePilotCheck.After(false, false, false, false, 99, 99).Action);
        Assert.Equal(FreeAction.Exit, FreePilotCheck.After(true, true, false, false, 0, 0).Action);
        Assert.Equal(FreeAction.Exit, FreePilotCheck.After(true, false, true, false, 0, 0).Action);    // native parent: never carried twice
        Assert.Equal(FreeAction.Exit, FreePilotCheck.After(true, false, false, true, 0, 0).Action);    // mixed support: ambiguous
        Assert.Equal(FreeAction.Violation, FreePilotCheck.After(true, false, false, false, 20, 0).Action);
        Assert.Equal(FreeAction.StopShort, FreePilotCheck.After(true, false, false, false, 0, 10).Action);
        Assert.Equal(FreeAction.Continue, FreePilotCheck.After(true, false, false, false, 0, 4.9).Action);
    }

    private static AutotestCase Case(string name) => AutotestPlan.Passengers(30, true).Single(c => c.Name == name);

    private static FreePilotStats Good(int unseats = 1, int reseats = 1) =>
        new() { Unseats = unseats, Reseats = reseats, Carried = 120, Holds = unseats, MaxHeldRun = 1, Latched = true, SeatedAtEnd = true };

    [Fact]
    public void Passenger_suite_is_separate_and_ordered_low_speed_first()
    {
        var cases = AutotestPlan.Passengers(30, true);
        Assert.All(cases, c => Assert.True(c.Passenger || c.Name == "pax-seated-warpI"));
        Assert.Equal(cases.Count, cases.Select(c => c.Name).Distinct().Count());
        var live = cases.Where(c => c.Kind == AutotestKind.Live).ToList();
        Assert.Equal(live.OrderBy(c => c.Level).Select(c => c.Name), live.Select(c => c.Name));   // Warp II/III after Warp I
        Assert.All(cases.Where(c => c.Kind == AutotestKind.Injected), c => Assert.True(c.Faults.Passenger));
        Assert.All(cases, c => Assert.All(c.Seat, s => Assert.True(s.At < (c.MaxActivationSeconds ?? 10) - 1)));
        Assert.False(Case("pax-disengage-unseated-warpI").EndsSeated);
        Assert.False(Case("pax-disengage-unseated-warpI").Reseats);
        Assert.True(Case("pax-sustained-warpI").Reseats);
        Assert.DoesNotContain(AutotestPlan.Standard(3, 60, true), c => c.Passenger);
    }

    [Fact]
    public void Passenger_judgement_fails_on_inexact_carry_and_is_unverified_when_a_request_had_no_effect()
    {
        var c = Case("pax-stand-reseat-warpI");
        Assert.Equal((null, null), c.JudgePax(Good(), shared: false));
        Assert.Equal((null, null), c.JudgePax(Set(Good(), s => s.Latched = false), shared: true));   // one hold per unseat at the slot too
        Assert.NotNull(c.JudgePax(Set(Good(), s => s.MaxCarryError = 0.002), false).Failure);
        Assert.NotNull(c.JudgePax(Set(Good(), s => s.MaxCarryAngle = 1e-3), false).Failure);
        Assert.NotNull(c.JudgePax(Set(Good(), s => s.MaxVelocityError = 0.01), false).Failure);
        Assert.NotNull(c.JudgePax(Set(Good(), s => s.DoubleWrites = 1), false).Failure);
        Assert.NotNull(c.JudgePax(Set(Good(), s => s.MaxMove = 15), false).Failure);
        Assert.NotNull(c.JudgePax(Set(Good(), s => s.MaxOutside = 8), false).Failure);
        Assert.NotNull(c.JudgePax(Set(Good(), s => s.Latched = false), false).Failure);       // single grid must latch
        Assert.NotNull(c.JudgePax(Set(Good(), s => s.MaxHeldRun = 2), false).Failure);
        Assert.NotNull(c.JudgePax(Set(Good(), s => s.Holds = 2), shared: true).Failure);       // more holds than unseats
        Assert.NotNull(c.JudgePax(Set(Good(), s => { s.Unseats = 0; s.Holds = 0; }), false).Unverified);
        Assert.NotNull(c.JudgePax(Set(Good(), s => s.Reseats = 0), false).Unverified);
        Assert.NotNull(c.JudgePax(Set(Good(), s => s.SeatedAtEnd = false), false).Unverified);
        Assert.NotNull(c.JudgePax(null, false).Unverified);
        Assert.Equal((null, null), Case("pax-seated-warpI").JudgePax(null, false));            // not a passenger case
        var inj = Case("pax-c4-strand");
        Assert.Equal((null, null), inj.JudgePax(Set(Good(), s => s.MaxMove = 20), false));     // the reason is the verdict
        // live: the C2 injection's own 10 mm must not fail the case; a real C2 error in another injected case still does
        Assert.Equal((null, null), Case("pax-c2-carry-error").JudgePax(Set(Good(), s => s.MaxCarryError = 0.01001), false));
        Assert.NotNull(Case("pax-c6-not-alive").JudgePax(Set(Good(), s => s.MaxCarryError = 0.01), false).Failure);
    }

    [Fact]
    public void Angle_is_robust_to_float32_quaternion_rounding()
    {
        // live false C2: acos of the dot product read float rounding of an exact carry as 0.0009 rad
        var q = System.Numerics.Quaternion.Normalize(new System.Numerics.Quaternion(0.123f, -0.456f, 0.789f, 0.321f));
        var r = System.Numerics.Quaternion.Normalize(q * System.Numerics.Quaternion.Identity * new System.Numerics.Quaternion(1e-8f, 0, 0, 1));
        var a = new RigidPose(0, 0, 0, q.X, q.Y, q.Z, q.W);
        var b = new RigidPose(0, 0, 0, r.X, r.Y, r.Z, r.W);
        Assert.True(RigidPose.Angle(a, b) < 1e-5, $"{RigidPose.Angle(a, b)}");
        var turn = System.Numerics.Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.UnitY, 0.01f);
        var t = System.Numerics.Quaternion.Normalize(q * turn);
        Assert.Equal(0.01, RigidPose.Angle(a, new RigidPose(0, 0, 0, t.X, t.Y, t.Z, t.W)), 5);
    }

    private static FreePilotStats Set(FreePilotStats s, Action<FreePilotStats> a) { a(s); return s; }

    [Fact]
    public void Passenger_activity_idle_is_not_a_cleanup_violation_but_leftover_state_is()
    {
        var ok = new CleanupSnapshot(TransitState.Idle, false, false, 0, false, 0, false, 0, false, false, false, false, false,
            Idle: Verdict.Incomplete, IdleWhy: CleanupSnapshot.PassengerActivity);
        Assert.Empty(ok.Violations(true));
        Assert.Single((ok with { IdleWhy = "pilot flight input" }).Violations(true));
        Assert.Contains("passenger state not cleared (C9)", (ok with { PassengerState = true }).Violations(true));
    }
}
