using SE2SubspaceDrive;
using Xunit;

namespace WarpMotion.Tests;

/// <summary>B7: a generator whose data is unavailable is reported once, skipped per tick, retried only at the rescan.</summary>
public class GeneratorAccessTests
{
    private const int ScanTicks = 60;

    /// <summary>Runs ticks 1..n; <paramref name="readable"/> says whether an access at that tick reads. Returns (accesses, events).</summary>
    private static (int Accesses, List<(long Tick, AccessEvent Event)> Events) Run(GeneratorAccess a, long from, long to, Func<long, bool> readable)
    {
        int accesses = 0;
        var events = new List<(long, AccessEvent)>();
        for (long t = from; t <= to; t++)
        {
            if (a.Next(rescan: t % ScanTicks == 1) == AccessStep.Skip)
                continue;
            accesses++;
            var e = readable(t) ? a.Read() : a.Failed("resource data closed", t);
            if (e != AccessEvent.None)
                events.Add((t, e));
        }
        return (accesses, events);
    }

    [Fact]
    public void A_readable_generator_is_accessed_every_tick_without_events()
    {
        var a = new GeneratorAccess();
        var (accesses, events) = Run(a, 1, 600, _ => true);
        Assert.Equal(600, accesses);
        Assert.Empty(events);
        Assert.False(a.Unreadable);
    }

    [Fact]
    public void Removal_window_costs_one_access_per_rescan_and_one_event()
    {
        // The B5 grind: data closed at tick 100, block gone from the scene ~255 ticks later (4.25 s); the rescan unregisters it.
        var a = new GeneratorAccess();
        Run(a, 1, 99, _ => true);
        var (accesses, events) = Run(a, 100, 355, _ => false);
        Assert.Equal([(100L, AccessEvent.Unreadable)], events);
        Assert.Equal(1 + 4, accesses);                 // the first failure, then the rescans at 121, 181, 241, 301
        Assert.Equal(255 - 4, a.Skipped);
        Assert.Equal("resource data closed", a.Why);
    }

    [Fact]
    public void A_transient_failure_is_restored_at_the_next_rescan_and_never_unregisters()
    {
        var a = new GeneratorAccess();
        Run(a, 1, 129, _ => true);
        var (_, events) = Run(a, 130, 300, t => t != 130);    // one bad read
        Assert.Equal([(130L, AccessEvent.Unreadable), (181L, AccessEvent.Restored)], events);
        Assert.False(a.Unreadable);
        Assert.Equal(1, a.Episodes);
        var (accesses, _) = Run(a, 301, 400, _ => true);
        Assert.Equal(100, accesses);                   // back to every tick
    }

    [Fact]
    public void Each_episode_reports_once_and_counts_its_own_skips()
    {
        var a = new GeneratorAccess();
        var (_, events) = Run(a, 1, 400, t => t is < 10 or (>= 70 and < 150) or >= 200);
        Assert.Equal([(10L, AccessEvent.Unreadable), (121L, AccessEvent.Restored), (150L, AccessEvent.Unreadable), (241L, AccessEvent.Restored)], events);
        Assert.Equal(2, a.Episodes);
        Assert.Equal(241 - 150 - 2, a.Skipped);        // second episode only: rescans at 181 and 241 were accesses
    }

    [Fact]
    public void A_failure_on_a_rescan_tick_is_not_reported_twice()
    {
        var a = new GeneratorAccess();
        Assert.Equal(AccessEvent.Unreadable, a.Failed("read failed", 61));
        Assert.Equal(AccessEvent.None, a.Failed("resource data closed", 121));
        Assert.Equal("read failed", a.Why);
    }
}
