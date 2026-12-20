using Xunit;

namespace SE2SubspaceDrive.Tests;

// Phase 4B: the exit pose is verified (High preload, native free space while clear, fresh self-excluded occupancy)
// before the final approach; otherwise hold, and give up to a stop-short only when known blocked or timed out.
public class ArrivalGateTests
{
    private const double Target = 5000, Approach = 4960;

    private static ArrivalGate Loaded(double at = 0.3)
    {
        var gate = new ArrivalGate(Target, Approach, 0);
        gate.LoadedAt = at;
        return gate;
    }

    [Fact]
    public void Steps_short_of_the_approach_always_proceed()
    {
        var gate = new ArrivalGate(Target, Approach, 0);
        Assert.Equal(ArrivalDecision.Proceed, gate.Decide(4000, completes: false, now: 0.1));
        Assert.True(double.IsNaN(gate.HoldSince));
    }

    [Fact]
    public void Final_approach_holds_until_the_preload_and_checks_verify()
    {
        var gate = new ArrivalGate(Target, Approach, 0);
        Assert.Equal(ArrivalDecision.Hold, gate.Decide(4970, false, 0.1));     // nothing loaded
        gate.LoadedAt = 0.2;
        Assert.Equal(ArrivalDecision.Hold, gate.Decide(4970, false, 0.2));     // loaded, never checked
        gate.Record(freeSpace: true, occupied: false, now: 0.2);
        Assert.Equal(ArrivalDecision.Proceed, gate.Decide(4970, false, 0.3));
        Assert.Equal(ArrivalDecision.Proceed, gate.Decide(Target, true, 0.45));
        Assert.True(double.IsNaN(gate.HoldSince));
    }

    [Fact]
    public void Completing_step_needs_verification_even_before_the_approach()
    {
        var gate = new ArrivalGate(Target, Approach, 0);
        Assert.Equal(ArrivalDecision.Hold, gate.Decide(100, completes: true, now: 0.1));
    }

    [Fact]
    public void Stale_occupancy_check_does_not_count()
    {
        var gate = Loaded();
        gate.Record(true, false, 0.3);
        Assert.True(gate.Verified(0.3 + ArrivalGate.MaxAge - 1e-9));
        Assert.False(gate.Verified(0.3 + ArrivalGate.MaxAge + 0.01));
        Assert.Equal(ArrivalDecision.Hold, gate.Decide(4990, false, 0.6));
        Assert.True(gate.DueForCheck(0.6));
    }

    [Fact]
    public void Native_free_space_failure_blocks()
    {
        var gate = Loaded();
        gate.Record(freeSpace: false, occupied: false, now: 0.3);
        Assert.Equal(ArrivalDecision.Blocked, gate.Decide(4970, false, 0.35));
        Assert.Equal("destination not free", gate.Blocked(0.35));
    }

    [Fact]
    public void Free_space_verdict_is_kept_once_the_ship_overlaps_the_target()
    {
        var gate = Loaded();
        gate.Record(true, false, 0.3);
        gate.Record(null, false, 0.4);      // ship now in the approach: native test skipped, occupancy only
        Assert.True(gate.FreeSpaceChecked && gate.FreeSpaceOk);
        Assert.Equal(ArrivalDecision.Proceed, gate.Decide(Target, true, 0.5));
    }

    [Fact]
    public void Stop_short_pose_is_verified_by_occupancy_alone()
    {
        var gate = new ArrivalGate(3000, 3000, 1) { LoadedAt = 1.2 };
        gate.Record(null, false, 1.2);
        Assert.False(gate.FreeSpaceChecked);
        Assert.Equal(ArrivalDecision.Proceed, gate.Decide(3000, true, 1.3));
    }

    [Fact]
    public void Occupancy_holds_then_blocks_after_the_timeout()
    {
        var gate = Loaded();
        gate.Record(true, occupied: true, now: 0.3);
        Assert.Equal(ArrivalDecision.Hold, gate.Decide(4970, false, 0.3));
        Assert.Equal(ArrivalDecision.Hold, gate.Decide(4970, false, 0.3 + ArrivalGate.Timeout));
        Assert.Equal(ArrivalDecision.Blocked, gate.Decide(4970, false, 0.31 + ArrivalGate.Timeout));
        Assert.Equal("destination occupied", gate.Blocked(0.31 + ArrivalGate.Timeout));
    }

    [Fact]
    public void Occupancy_that_clears_resumes()
    {
        var gate = Loaded();
        gate.Record(true, true, 0.3);
        Assert.Equal(ArrivalDecision.Hold, gate.Decide(4970, false, 0.3));
        gate.Record(null, false, 1.0);
        Assert.Equal(ArrivalDecision.Proceed, gate.Decide(4970, false, 1.05));
        Assert.True(double.IsNaN(gate.HoldSince));
    }

    [Fact]
    public void Preload_timeout_and_failure_block()
    {
        var slow = new ArrivalGate(Target, Approach, 0);
        Assert.Equal(ArrivalDecision.Hold, slow.Decide(4970, false, 1));
        Assert.Equal("destination preload timed out", slow.Blocked(ArrivalGate.Timeout + 0.01));

        var failed = Loaded();
        failed.Record(true, false, 0.3);
        failed.Fail("destination preload failed: X");
        failed.Fail("second failure is ignored");
        Assert.False(failed.Loaded);
        Assert.False(failed.Verified(0.35));
        Assert.Equal(ArrivalDecision.Blocked, failed.Decide(4970, false, 0.35));
        Assert.Equal("destination preload failed: X", failed.Blocked(0.35));
    }

    [Fact]
    public void Checks_are_rate_limited_and_need_a_loaded_preload()
    {
        var gate = new ArrivalGate(Target, Approach, 0);
        Assert.False(gate.DueForCheck(1));
        gate.LoadedAt = 0.5;
        Assert.True(gate.DueForCheck(0.5));
        gate.Record(true, false, 0.5);
        Assert.False(gate.DueForCheck(0.5 + ArrivalGate.RecheckInterval / 2));
        Assert.True(gate.DueForCheck(0.5 + ArrivalGate.RecheckInterval + 1e-9));
    }

    // Drive a braking profile through the gate the way Hooks does: preload latency, checks every 0.1 s, hold when
    // unverified. The ship never takes a final-approach step without a fresh verification, and it ends at the target.
    [Theory]
    [InlineData(100, 6)]
    [InlineData(3000, 30)]
    [InlineData(30000, 60)]
    public void Braking_profile_arrives_only_through_a_verified_gate(double speed, int latencyTicks)
    {
        const double dt = 1.0 / 60, offset = 40;
        var motion = new WarpMotion(speed, new WarpSettings(10, 5, 3), speed);
        motion.Brake();
        double end = RouteClearance.RouteEnd(motion);
        var gate = new ArrivalGate(end, end - offset, 0);
        int holds = 0;
        for (int tick = 1; tick < 60 * 20 && !motion.Complete; tick++)
        {
            double now = tick * dt;
            if (tick == latencyTicks)
                gate.LoadedAt = now;
            if (gate.DueForCheck(now))
                gate.Record(end - motion.Distance >= offset ? true : null, false, now);
            var next = motion;
            next.Advance(dt);
            var decision = gate.Decide(next.Distance, next.Complete, now);
            Assert.NotEqual(ArrivalDecision.Blocked, decision);
            if (decision == ArrivalDecision.Hold)
            {
                holds++;
                continue;
            }
            if (next.Complete || next.Distance >= gate.Approach)
                Assert.True(gate.Verified(now), $"tick {tick}: unverified final-approach step");
            motion = next;
        }
        Assert.True(motion.Complete);
        Assert.Equal(end, motion.Distance, 6);
        Assert.True(gate.FreeSpaceChecked, "native free space evaluated while clear");
        Assert.True(holds < 60, $"held {holds} ticks");
    }
}
