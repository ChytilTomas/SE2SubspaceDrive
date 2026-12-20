using Xunit;

namespace SE2SubspaceDrive.Tests;

// Scheduling and state machine of the Phase 2 transit, driven as the game drives it:
// postfix of tick T arms for T+1; the Teleport phase of T+1 runs the continuation; postfix of T+1 checks Missed.
public class TransitTransactionTests
{
    private static TransitTransaction Committed(out long tick)
    {
        var tx = new TransitTransaction();
        Assert.True(tx.Begin());
        tick = 10;
        long token = tx.Arm(tick);
        Assert.Equal(TransitStep.Commit, tx.Run(token, tick + 1));
        tx.Committed();
        tick++;
        Assert.False(tx.Missed(tick));
        return tx;
    }

    [Fact]
    public void Full_transit_walks_all_six_states_in_order()
    {
        var tx = new TransitTransaction();
        var seen = new List<TransitState> { tx.State };
        Assert.True(tx.Begin());
        seen.Add(tx.State);
        long t = 1, token = tx.Arm(t);
        Assert.Equal(TransitStep.Commit, tx.Run(token, ++t));
        seen.Add(tx.State);
        tx.Committed();
        seen.Add(tx.State);
        Assert.True(tx.Registered);
        for (int i = 0; i < 5; i++)
        {
            Assert.True(tx.Stage());
            token = tx.Arm(t);
            Assert.Equal(TransitStep.Relocate, tx.Run(token, ++t));
        }
        Assert.True(tx.Stage());
        Assert.True(tx.RequestExit("complete"));
        seen.Add(tx.State);
        token = tx.Arm(t);
        Assert.Equal(TransitStep.Exit, tx.Run(token, ++t));
        tx.Exited();
        seen.Add(tx.State);
        Assert.False(tx.Registered);
        Assert.True(tx.ReleaseTick(refreshed: true));
        tx.Released();
        seen.Add(tx.State);
        Assert.Equal([TransitState.Idle, TransitState.Spooling, TransitState.Commit, TransitState.Transit,
            TransitState.Exiting, TransitState.Releasing, TransitState.Idle], seen);
        Assert.Equal(6, tx.Relocations);   // five moves plus the staged final write at exit
        Assert.Equal("complete", tx.Reason);
    }

    [Fact]
    public void At_most_one_continuation_is_armed_and_it_runs_at_most_once_per_tick()
    {
        var tx = Committed(out long t);
        tx.Stage();
        long token = tx.Arm(t);
        Assert.NotEqual(0, token);
        Assert.Equal(0, tx.Arm(t));                   // second arm in the same tick refused
        Assert.Equal(0, tx.Arm(t + 1));               // and while one is outstanding
        Assert.Equal(TransitStep.Relocate, tx.Run(token, t + 1));
        Assert.Equal(TransitStep.None, tx.Run(token, t + 1));    // the same continuation again: stale
        tx.Stage();
        long next = tx.Arm(t + 1);
        Assert.Equal(TransitStep.None, tx.Run(next, t + 1));     // a new token cannot run in an already used tick
    }

    [Fact]
    public void Nothing_is_armed_without_work()
    {
        var tx = new TransitTransaction();
        Assert.Equal(0, tx.Arm(1));                   // Idle
        tx = Committed(out long t);
        Assert.Equal(0, tx.Arm(t));                   // Transit with nothing staged
        Assert.False(new TransitTransaction().Stage()); // staging outside Transit is refused
    }

    [Theory]
    [InlineData(0)]   // token never armed
    [InlineData(1)]   // wrong token
    [InlineData(2)]   // right token, wrong tick (early)
    [InlineData(3)]   // right token, wrong tick (late)
    public void Stale_continuations_do_nothing(int kind)
    {
        var tx = Committed(out long t);
        tx.Stage();
        long token = tx.Arm(t);
        var step = kind switch
        {
            0 => tx.Run(0, t + 1),
            1 => tx.Run(token + 1, t + 1),
            2 => tx.Run(token, t),
            _ => tx.Run(token, t + 2),
        };
        Assert.Equal(TransitStep.None, step);
        Assert.True(tx.StagedMove);
        Assert.Equal(0, tx.Relocations);
    }

    [Fact]
    public void A_continuation_that_did_not_run_is_reported_missed_in_its_tick()
    {
        var tx = Committed(out long t);
        tx.Stage();
        tx.Arm(t);
        Assert.False(tx.Missed(t));
        Assert.True(tx.Missed(t + 1));
        Assert.True(tx.Abort("missed"));
        Assert.False(tx.Missed(t + 1));
        Assert.Equal(TransitState.Idle, tx.State);
    }

    [Fact]
    public void Cancel_during_spooling_needs_no_world_write_and_makes_the_commit_stale()
    {
        var tx = new TransitTransaction();
        tx.Begin();
        long token = tx.Arm(1);
        Assert.False(tx.RequestExit("pilot disengaged"));
        Assert.Equal(TransitState.Idle, tx.State);
        Assert.Equal(TransitStep.None, tx.Run(token, 2));
        Assert.False(tx.Registered);
    }

    [Fact]
    public void Exit_without_a_staged_move_still_writes_once_and_counts_no_relocation()
    {
        var tx = Committed(out long t);
        Assert.True(tx.RequestExit("pilot disengaged"));
        long token = tx.Arm(t);
        Assert.Equal(TransitStep.Exit, tx.Run(token, t + 1));
        Assert.Equal(0, tx.Relocations);
        tx.Exited();
        Assert.Equal(TransitState.Releasing, tx.State);
    }

    [Fact]
    public void Repeated_exit_requests_and_aborts_are_idempotent()
    {
        var tx = Committed(out long t);
        Assert.True(tx.RequestExit("first"));
        Assert.False(tx.RequestExit("second"));
        Assert.Equal("first", tx.Reason);
        Assert.True(tx.Abort("destroyed"));           // registered: cleanup reports it once
        Assert.False(tx.Abort("destroyed"));
        Assert.False(tx.Abort("unload"));
        Assert.Equal(TransitState.Idle, tx.State);
        Assert.Equal("first", tx.Reason);
        Assert.Equal(0, tx.Arm(t));
        Assert.True(tx.Begin());                      // a new transit can start after cleanup
    }

    [Theory]
    [InlineData(TransitState.Spooling)]
    [InlineData(TransitState.Transit)]
    [InlineData(TransitState.Exiting)]
    [InlineData(TransitState.Releasing)]
    internal void Abort_from_any_state_ends_idle_with_nothing_registered_or_armed(TransitState at)
    {
        var tx = new TransitTransaction();
        tx.Begin();
        long t = 1, token = tx.Arm(t);
        if (at != TransitState.Spooling)
        {
            tx.Run(token, ++t);
            tx.Committed();
            if (at is TransitState.Exiting or TransitState.Releasing)
            {
                tx.RequestExit("x");
                token = tx.Arm(t);
                if (at == TransitState.Releasing)
                {
                    tx.Run(token, ++t);
                    tx.Exited();
                }
            }
        }
        Assert.Equal(at, tx.State);
        long pending = tx.Armed;
        tx.Abort("unload");
        tx.Abort("unload");
        Assert.Equal(TransitState.Idle, tx.State);
        Assert.False(tx.Registered);
        Assert.Equal(0, tx.Armed);
        if (pending != 0)
            Assert.Equal(TransitStep.None, tx.Run(pending, t + 1));
    }

    [Fact]
    public void Begin_is_refused_until_the_previous_transit_is_released()
    {
        var tx = Committed(out long t);
        Assert.False(tx.Begin());
        tx.RequestExit("x");
        tx.Run(tx.Arm(t), t + 1);
        tx.Exited();
        Assert.False(tx.Begin());
        Assert.False(tx.ReleaseTick(refreshed: false));
        Assert.False(tx.ReleaseTick(refreshed: false));
        Assert.True(tx.ReleaseTick(refreshed: false));   // gives up waiting after ReleaseTicks
        tx.Released();
        long generation = tx.Generation;
        Assert.True(tx.Begin());
        Assert.Equal(generation + 1, tx.Generation);
    }
}
