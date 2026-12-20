using Xunit;

namespace SE2SubspaceDrive.Tests;

// Phase 4C: hold-to-engage, concurrent route preparation, the release-then-press disengage latch and presentation events.
public class EngagementControlTests
{
    private const double Dt = 1.0 / 60;

    private static (PresentationTracker Tracker, List<PresentationEvent> Events) Tracked()
    {
        var events = new List<PresentationEvent>();
        return (new PresentationTracker(events.Add), events);
    }

    private sealed record Run(double? EngagedAt, bool Cancelled, double? WaitingAt, List<PresentationEvent> Events);

    /// <summary>
    /// One activation tick by tick, the way Hooks drives it. The key is held until <paramref name="releaseAt"/>;
    /// the route and ship become ready at <paramref name="readyAt"/>. Engages only when charged and ready.
    /// </summary>
    private static Run Press(double readyAt, double releaseAt = double.PositiveInfinity, double? seconds = null, int bouncesAt = -1)
    {
        var (tracker, events) = Tracked();
        long releases = 0;
        var hold = new ActivationHold(0, releases);
        tracker.Charge();
        double? waitingAt = null;
        for (int tick = 0; tick < 60 * (seconds ?? 20); tick++)
        {
            double now = tick * Dt;
            bool held = now < releaseAt;
            if (tick == bouncesAt)
                releases++;     // released and pressed again between two server ticks
            switch (hold.Update(now, held, releases))
            {
                case HoldState.Cancelled:
                    tracker.End("activation key released");
                    return new Run(null, true, waitingAt, events);
                case HoldState.Charging:
                    tracker.Count(hold.Countdown(now));
                    break;
                case HoldState.Charged:
                    if (now < readyAt)
                    {
                        waitingAt ??= now;
                        tracker.Waiting("route clearance");
                        break;
                    }
                    tracker.Breach();
                    return new Run(now, false, waitingAt, events);
            }
        }
        return new Run(null, false, waitingAt, events);
    }

    [Fact]
    public void Key_must_be_held_the_full_three_seconds()
    {
        var hold = new ActivationHold(10, 0);
        Assert.Equal(HoldState.Charging, hold.Update(10, true, 0));
        Assert.Equal(HoldState.Charging, hold.Update(12.99, true, 0));
        Assert.Equal(HoldState.Charged, hold.Update(13, true, 0));
        Assert.Equal(HoldState.Charged, hold.Update(20, true, 0));
        Assert.Equal(3, ActivationHold.Duration);
    }

    [Fact]
    public void Releasing_early_cancels()
    {
        Assert.Equal(HoldState.Cancelled, new ActivationHold(0, 0).Update(1, held: false, 0));
        var o = Press(readyAt: 0, releaseAt: 2.5);
        Assert.True(o.Cancelled);
        Assert.Null(o.EngagedAt);
        Assert.Equal([PresentationKind.Charging, PresentationKind.Countdown, PresentationKind.Countdown, PresentationKind.Countdown, PresentationKind.Cancelled],
            o.Events.Select(e => e.Kind));
    }

    [Fact]
    public void A_release_and_repress_between_ticks_still_cancels()
    {
        var o = Press(readyAt: 0, bouncesAt: 60);
        Assert.True(o.Cancelled);
        Assert.Null(o.EngagedAt);
    }

    [Fact]
    public void Countdown_shows_three_two_one_once_each_and_engages_at_three_seconds()
    {
        var o = Press(readyAt: 0);
        Assert.Equal(3, o.EngagedAt!.Value, 1);
        Assert.True(o.EngagedAt >= 3 - 1e-6 && o.EngagedAt < 3 + Dt);
        Assert.Equal([3, 2, 1], o.Events.Where(e => e.Kind == PresentationKind.Countdown).Select(e => e.Value));
        Assert.Null(o.WaitingAt);
    }

    [Theory]
    [InlineData(0.2)]
    [InlineData(2.9)]
    public void Fast_preparation_never_shortens_the_charge(double readyAt)
    {
        var o = Press(readyAt);
        Assert.True(o.EngagedAt >= 3 - 1e-6);
        Assert.Null(o.WaitingAt);
    }

    [Theory]
    [InlineData(3.5)]
    [InlineData(4.5)]
    public void Delayed_clearance_waits_after_the_charge_and_never_engages_early(double readyAt)
    {
        var o = Press(readyAt);
        Assert.True(o.EngagedAt >= readyAt - 1e-9 && o.EngagedAt < readyAt + Dt, $"engaged {o.EngagedAt}");
        Assert.True(o.WaitingAt >= 3 - 1e-6 && o.WaitingAt < 3 + Dt);
        Assert.Single(o.Events, e => e.Kind == PresentationKind.Waiting);
        Assert.True(o.Events.FindIndex(e => e.Kind == PresentationKind.Waiting) < o.Events.FindIndex(e => e.Kind == PresentationKind.Breach));
    }

    [Fact]
    public void Releasing_while_waiting_cancels_without_engaging()
    {
        var o = Press(readyAt: 6, releaseAt: 4);
        Assert.True(o.Cancelled);
        Assert.Null(o.EngagedAt);
        Assert.NotNull(o.WaitingAt);
        Assert.DoesNotContain(o.Events, e => e.Kind == PresentationKind.Breach);
    }

    [Fact]
    public void Clearance_that_never_arrives_does_not_engage()
    {
        var o = Press(readyAt: double.PositiveInfinity, seconds: 8);
        Assert.Null(o.EngagedAt);
        Assert.False(o.Cancelled);
    }

    [Fact]
    public void A_held_key_never_disengages_it_takes_a_release_and_a_new_press()
    {
        var hold = new ActivationHold(0, releaseSeq: 4);
        Assert.False(hold.CanDisengage(4));     // still the press that engaged, held
        Assert.False(hold.CanDisengage(4));
        Assert.True(hold.CanDisengage(5));      // released since: the next press disengages
    }

    [Fact]
    public void Repeated_activation_restarts_the_charge_each_time()
    {
        // Two consecutive activations: the second hold starts from its own press time and release counter.
        var first = new ActivationHold(0, 0);
        Assert.Equal(HoldState.Charged, first.Update(3, true, 0));
        var second = new ActivationHold(40, 1);
        Assert.Equal(HoldState.Charging, second.Update(41, true, 1));
        Assert.Equal(HoldState.Cancelled, second.Update(41, true, 2));
        Assert.Equal(HoldState.Charged, second.Update(43, true, 1));
    }

    [Theory]
    [InlineData(0.0, 3)]
    [InlineData(0.99, 3)]
    [InlineData(1.0, 2)]
    [InlineData(1.99, 2)]
    [InlineData(2.0, 1)]
    [InlineData(2.99, 1)]
    [InlineData(5.0, 1)]
    public void Countdown_numbers(double elapsed, int expected) =>
        Assert.Equal(expected, new ActivationHold(7, 0).Countdown(7 + elapsed));

    [Fact]
    public void Full_transit_emits_each_event_once_in_order()
    {
        var (t, events) = Tracked();
        t.Charge();
        foreach (int n in new[] { 3, 3, 2, 2, 1, 1 })
            t.Count(n);
        t.Waiting("route"); t.Waiting("route");
        t.Breach(); t.Breach();
        t.Motion(false, 1000, 3000);
        t.Motion(false, 3000, 3000);
        t.Motion(false, 3000, 3000);
        t.Motion(true, 3000, 3000);
        t.Count(1);       // too late: ignored after the breach
        t.End("maximum activation duration reached");
        t.End("again");
        Assert.Equal(
            [PresentationKind.Charging, PresentationKind.Countdown, PresentationKind.Countdown, PresentationKind.Countdown, PresentationKind.Waiting,
             PresentationKind.Breach, PresentationKind.Sustained, PresentationKind.Exit],
            events.Select(e => e.Kind));
        Assert.Equal("maximum activation duration reached", events[^1].Detail);
    }

    [Fact]
    public void Braking_before_full_speed_never_reports_sustained()
    {
        var (t, events) = Tracked();
        t.Charge();
        t.Breach();
        t.Motion(true, 3000, 3000);
        t.End("pilot disengaged");
        Assert.DoesNotContain(events, e => e.Kind == PresentationKind.Sustained);
        Assert.Equal(PresentationKind.Exit, events[^1].Kind);
    }

    [Fact]
    public void Cancel_before_the_breach_is_not_an_exit_and_the_tracker_restarts_cleanly()
    {
        var (t, events) = Tracked();
        t.Breach();                // nothing live: ignored
        t.Charge();
        t.Count(3);
        t.End("activation key released");
        t.End("twice");
        Assert.Equal([PresentationKind.Charging, PresentationKind.Countdown, PresentationKind.Cancelled], events.Select(e => e.Kind));

        events.Clear();
        t.Charge();
        t.Count(3);                // the count restarts with the new activation
        t.Breach();
        t.End("done");
        Assert.Equal([PresentationKind.Charging, PresentationKind.Countdown, PresentationKind.Breach, PresentationKind.Exit], events.Select(e => e.Kind));
    }

    [Fact]
    public void Presentation_events_reach_subscribers()
    {
        var seen = new List<PresentationKind>();
        void Handler(PresentationEvent e) => seen.Add(e.Kind);
        WarpPresentation.Raised += Handler;
        try
        {
            WarpPresentation.Publish(new PresentationEvent(PresentationKind.Breach));
        }
        finally
        {
            WarpPresentation.Raised -= Handler;
        }
        WarpPresentation.Publish(new PresentationEvent(PresentationKind.Exit));
        Assert.Equal([PresentationKind.Breach], seen);
    }
}
