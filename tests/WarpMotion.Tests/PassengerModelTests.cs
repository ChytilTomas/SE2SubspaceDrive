using Xunit;

namespace SE2SubspaceDrive.Tests;

// Phase 6D-0: passenger membership evidence, the carry and movement accounting (C2, C4), the boundary (C5), the seat
// pause (C8) and the single-grid phase latch, on plain data. Nothing in the game acts on these yet.
public class PassengerModelTests
{
    private static PassengerEvidence E(bool seated = false, bool elsewhere = false, bool pending = false, bool member = false,
        bool other = false, bool dampener = false, bool recent = false, bool atCharge = false, bool inside = false, bool alive = true) =>
        new(alive, seated, elsewhere, pending, member, other, dampener, recent, atCharge, inside);

    [Fact]
    public void Native_signals_make_passengers_and_geometry_alone_never_does()
    {
        Assert.Equal(PassengerClass.Seated, Passengers.Classify(E(seated: true, inside: true)));
        Assert.Equal(PassengerClass.Supported, Passengers.Classify(E(member: true, inside: true)));
        Assert.Equal(PassengerClass.Supported, Passengers.Classify(E(member: true)));   // standing on an articulated part outside the box
        Assert.Equal(PassengerClass.Corroborated, Passengers.Classify(E(recent: true, atCharge: true, inside: true)));
        Assert.Equal(PassengerClass.Corroborated, Passengers.Classify(E(dampener: true, atCharge: true, inside: true)));
        Assert.Equal(PassengerClass.Ambiguous, Passengers.Classify(E(atCharge: true, inside: true)));             // hull box only
        Assert.Equal(PassengerClass.Ambiguous, Passengers.Classify(E(dampener: true, inside: true)));             // came in after the charge
        Assert.Equal(PassengerClass.Unrelated, Passengers.Classify(E(dampener: true, recent: true)));             // outside the boxes
        Assert.Equal(PassengerClass.Unrelated, Passengers.Classify(default(PassengerEvidence) with { Alive = true }));
    }

    [Fact]
    public void Mixed_support_transitions_and_foreign_seats()
    {
        Assert.Equal(PassengerClass.Ambiguous, Passengers.Classify(E(member: true, other: true, inside: true)));  // straddling two ships
        Assert.Equal(PassengerClass.Ambiguous, Passengers.Classify(E(other: true, inside: true)));                // on a loose object aboard
        Assert.Equal(PassengerClass.Unrelated, Passengers.Classify(E(other: true)));                              // on another ship nearby
        Assert.Equal(PassengerClass.Unrelated, Passengers.Classify(E(elsewhere: true, inside: true)));            // seated in a foreign ship
        Assert.Equal(PassengerClass.Ambiguous, Passengers.Classify(E(pending: true, inside: true)));              // unseat in progress
        Assert.Equal(PassengerClass.Ambiguous, Passengers.Classify(E(seated: true, pending: true, inside: true)));
        Assert.Equal(PassengerClass.Dead, Passengers.Classify(E(seated: true, member: true, inside: true, alive: false)));
        Assert.True(Passengers.IsMember(PassengerClass.Corroborated));
        Assert.False(Passengers.IsMember(PassengerClass.Dead));
        Assert.False(Passengers.IsMember(PassengerClass.Ambiguous));
        Assert.True(Passengers.Refuses(PassengerClass.Ambiguous));
        Assert.False(Passengers.Refuses(PassengerClass.Unrelated));
    }

    private static RigidPose Yaw(double x, double y, double z, double angle) =>
        new(x, y, z, 0, Math.Sin(angle / 2), 0, Math.Cos(angle / 2));

    [Fact]
    public void Pose_algebra_round_trips()
    {
        var a = Yaw(10, -3, 7, 0.9);
        var p = Yaw(1, 2, 3, -0.4);
        var back = a.Compose(p.In(a));
        Assert.True(RigidPose.Distance(back, p) < 1e-12);
        Assert.True(RigidPose.Angle(back, p) < 1e-7);
        Assert.True(RigidPose.Distance(a.Compose(a.Inverse()), RigidPose.Identity) < 1e-12);
    }

    [Fact]
    public void Exact_carry_keeps_the_anchor_frame_pose_whatever_the_ship_does()
    {
        var anchor = Yaw(0, 0, 0, 0.3);
        var walker = Yaw(4, 1, -2, 1.1);
        // a 500 m Warp III step plus a heading correction
        var target = Yaw(500, 0, 3, 0.3001);
        var carried = Passengers.Carry(anchor, target, walker);
        var (pos, ang) = Passengers.CarryError(anchor, walker, target, carried);
        Assert.True(pos < 1e-9 && ang < 1e-7);
        // not carried: the error is the ship's whole step
        Assert.True(Passengers.CarryError(anchor, walker, target, walker).Position > 490);
    }

    [Fact]
    public void Movement_is_measured_in_the_anchor_frame_apart_from_the_carry()
    {
        var a0 = Yaw(0, 0, 0, 0);
        var a1 = Yaw(50, 0, 0, 0.01);                         // Warp I step and a small turn
        var p0 = Yaw(2, 0, 0, 0);
        var walked = a1.Compose(new RigidPose(2.05, 0, 0, 0, 0, 0, 1));   // 5 cm walk relative to the deck
        Assert.Equal(0.05, Passengers.Movement(a0, p0, a1, walked), 9);
        Assert.False(Passengers.Stranded(Passengers.Movement(a0, p0, a1, walked)));
        Assert.True(Passengers.Stranded(Passengers.Movement(a0, p0, a1, p0)));   // left behind: the 50 m step
        Assert.True(Passengers.Stranded(double.NaN));
    }

    [Fact]
    public void Still_pilot_keeps_its_position_and_drift_is_judged()
    {
        // 6.5-7: rounding-sized native change of a still pilot is pinned; real movement or input re-bases the pin
        Assert.True(Passengers.Pins(true, 0.0156));
        Assert.False(Passengers.Pins(true, 0.2));
        Assert.False(Passengers.Pins(false, 0.001));
        Assert.False(Passengers.Pins(true, double.PositiveInfinity));   // no pin yet
        // without the pin a 1.3 mm/tick rounding feedback (live, Warp I) slides 4.7 m in 60 s: C10 fails it
        double slide = 0;
        for (int tick = 0; tick < 3600; tick++) slide += 0.0013;
        Assert.True(Passengers.Drifted(slide));
        Assert.False(Passengers.Drifted(0.0156));
        Assert.True(Passengers.Drifted(double.NaN));
    }

    [Fact]
    public void Boundary_is_outside_every_box_by_more_than_the_margin()
    {
        (double[], double[])[] boxes = [([-5, -5, -5], [5, 5, 5]), ([20, -1, -1], [22, 1, 1])];
        Assert.Equal(0, Passengers.OutsideBy(boxes, 1, 1, 1));
        Assert.Equal(0, Passengers.OutsideBy(boxes, 21, 0, 0));
        Assert.Equal(3, Passengers.OutsideBy(boxes, 8, 0, 0), 9);
        Assert.False(Passengers.Left(Passengers.OutsideBy(boxes, 10, 0, 0)));   // exactly the provisional 5 m
        Assert.True(Passengers.Left(Passengers.OutsideBy(boxes, 10.01, 0, 0)));
        Assert.True(Passengers.Left(Passengers.OutsideBy([], 0, 0, 0)));
    }

    [Fact]
    public void Seat_pause_holds_three_ticks_then_stops_short()
    {
        Assert.Equal(SeatStep.Relocate, SeatPause.Decide(0));
        Assert.Equal(SeatStep.Hold, SeatPause.Decide(1));
        Assert.Equal(SeatStep.Hold, SeatPause.Decide(3));
        Assert.Equal(SeatStep.StopShort, SeatPause.Decide(4));
    }

    [Fact]
    public void Phase_latch_switches_once_and_never_duplicates_or_skips_a_relocation()
    {
        var latch = new PhaseLatch();
        var tx = new TransitTransaction();
        Assert.True(tx.Begin());
        long tick = 0;
        tx.Run(tx.Arm(tick), ++tick);   // commit
        tx.Committed();
        bool[] free = [false, false, true, false, true, false, false];
        int lateTicks = 0;
        foreach (bool f in free)
        {
            Assert.True(tx.Stage());
            long token = tx.Arm(tick);
            bool late = latch.Choose(shared: false, f);
            lateTicks += late ? 1 : 0;
            // one continuation per tick in the chosen phase; a stray second run of the same token does nothing
            Assert.Equal(TransitStep.Relocate, tx.Run(token, ++tick));
            Assert.Equal(TransitStep.None, tx.Run(token, tick));
        }
        Assert.Equal(free.Length, tx.Relocations);
        Assert.Equal(5, lateTicks);   // latched from the first free passenger to the end
        Assert.True(latch.Choose(shared: true, false));
        latch.Reset();
        Assert.False(latch.Choose(shared: false, false));
    }
}
