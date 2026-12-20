using SE2SubspaceDrive;
using Xunit;

namespace SE2SubspaceDrive.Tests;

// Regression tests for the warp motion profile (smoothstep ramps, level changes, braking).
// Levels are the three shipped ones: Warp I 3 km/s, II 10 km/s, III 30 km/s.
public class WarpMotionTests
{
    private const double Dt = 1.0 / 60;
    private static readonly double[] LevelSpeeds = [3000, 10000, 30000];

    public static TheoryData<double, int, int, int> Profiles()
    {
        var data = new TheoryData<double, int, int, int>();
        foreach (double v in LevelSpeeds)
            foreach (var (max, acc, dec) in new[] { (10, 5, 3), (10, 2, 2), (6, 5, 3), (3, 5, 3), (20, 5, 3) })
                data.Add(v, max, acc, dec);
        return data;
    }

    private static WarpMotion Start(double speed, int max = 10, int acc = 5, int dec = 3) => new(speed, new WarpSettings(max, acc, dec));

    private static void Run(ref WarpMotion m, double seconds)
    {
        for (double t = 0; t < seconds - 1e-9; t += Dt)
            m.Advance(Dt);
    }

    private static void RunToEnd(ref WarpMotion m)
    {
        for (int i = 0; i < 100000 && !m.Complete; i++)
            m.Advance(Dt);
        Assert.True(m.Complete, "profile did not complete");
    }

    [Theory, MemberData(nameof(Profiles))]
    public void Profile_is_monotonic_bounded_and_exits_at_rest(double v, int max, int acc, int dec)
    {
        var m = Start(v, max, acc, dec);
        double previous = 0, peak = 0;
        for (int i = 0; i < 100000 && !m.Complete; i++)
        {
            m.Advance(Dt);
            Assert.True(m.Distance >= previous - 1e-9, "distance went backwards");
            previous = m.Distance;
            peak = Math.Max(peak, m.Speed);
            Assert.InRange(m.Speed, -1e-6, v + 1e-6);   // smoothstep rounding can leave -1e-12 m/s
        }
        Assert.True(m.Complete);
        Assert.Equal(0, m.Speed, 9);
        Assert.True(m.Elapsed <= max + 1e-9);
        Assert.True(m.Braking);
    }

    [Theory, MemberData(nameof(Profiles))]
    public void Distance_equals_the_integral_of_speed(double v, int max, int acc, int dec)
    {
        var m = Start(v, max, acc, dec);
        double integral = 0, last = 0;
        const double fine = Dt / 20;
        while (!m.Complete)
        {
            double before = m.Speed;
            m.Advance(fine);
            integral += (before + m.Speed) / 2 * (m.Elapsed - last);
            last = m.Elapsed;
        }
        Assert.Equal(m.Distance, integral, Math.Max(1.0, m.Distance * 1e-4));
    }

    [Theory]
    [InlineData(3000)]
    [InlineData(10000)]
    [InlineData(30000)]
    public void Distance_does_not_depend_on_the_step_size(double v)
    {
        var fine = Start(v);
        var coarse = Start(v);
        while (!fine.Complete) fine.Advance(1.0 / 240);
        while (!coarse.Complete) coarse.Advance(0.25);
        Assert.Equal(fine.Distance, coarse.Distance, fine.Distance * 1e-9 + 1e-6);
        Assert.Equal(fine.Elapsed, coarse.Elapsed, 9);
    }

    [Theory]
    [InlineData(3000)]
    [InlineData(10000)]
    [InlineData(30000)]
    public void Default_profile_distance_matches_the_closed_form(double v)
    {
        // 5 s smoothstep ramp up, cruise, 3 s smoothstep ramp down starting at 7 s: ramps cover v*T/2 each.
        var m = Start(v);
        RunToEnd(ref m);
        double expected = v * 5 / 2 + v * (7 - 5) + v * 3 / 2;
        Assert.Equal(expected, m.Distance, expected * 1e-9);
        Assert.Equal(10, m.Elapsed, 9);
    }

    [Theory]
    [InlineData(10, 3, 7.0)]
    [InlineData(2, 3, 1.0)]    // limit not longer than the braking time: brake at half
    [InlineData(3, 3, 1.5)]
    public void Automatic_brake_starts_before_the_limit(int max, int dec, double brakeAt)
    {
        var m = Start(10000, max, 5, dec);
        Run(ref m, brakeAt - 0.02);
        Assert.False(m.Braking);
        Run(ref m, 0.05);
        Assert.True(m.Braking);
    }

    [Theory]
    [InlineData(30000, 0.0)]   // at the start, before any speed
    [InlineData(30000, 1.0)]   // during acceleration
    [InlineData(10000, 2.5)]
    [InlineData(30000, 5.0)]   // at the end of acceleration
    [InlineData(3000, 6.0)]    // cruise
    [InlineData(30000, 6.99)]  // just before the automatic brake
    public void Manual_brake_stops_in_the_braking_time_with_the_smoothstep_distance(double v, double at)
    {
        var m = Start(v);
        Run(ref m, at);
        double speed = m.Speed, start = m.Distance, elapsed = m.Elapsed;
        m.Brake();
        Assert.True(m.Braking);
        Assert.Equal(speed, m.Speed, 6);                      // no speed jump when braking begins
        RunToEnd(ref m);
        double remaining = Math.Min(3, 10 - elapsed);
        Assert.Equal(0, m.Speed, 9);
        if (speed > 0)
        {
            Assert.Equal(speed * remaining / 2, m.Distance - start, speed * 1e-6 + 1e-6);
            Assert.True(m.Elapsed <= 10 + 1e-9);
        }
    }

    [Fact]
    public void Brake_at_zero_speed_completes_immediately()
    {
        var m = Start(30000);
        m.Brake();
        Assert.True(m.Complete);
        Assert.Equal(0, m.Speed);
        Assert.Equal(0, m.Distance);
    }

    [Fact]
    public void Brake_is_idempotent_and_ignored_after_completion()
    {
        var m = Start(10000);
        Run(ref m, 3);
        m.Brake();
        double stopAt = m.Elapsed;
        m.Advance(0.5);
        m.Brake();                                             // second brake must not restart the ramp
        RunToEnd(ref m);
        double distance = m.Distance, elapsed = m.Elapsed;
        Assert.True(elapsed <= stopAt + 3 + 1e-9);
        m.Brake();
        m.Advance(1);
        Assert.Equal(distance, m.Distance, 9);
        Assert.Equal(elapsed, m.Elapsed, 9);
    }

    [Fact]
    public void Brake_during_the_automatic_brake_keeps_the_stop_time()
    {
        var m = Start(30000);
        Run(ref m, 8.5);
        Assert.True(m.Braking);
        double speed = m.Speed;
        m.Brake();
        Assert.Equal(speed, m.Speed, 6);
        RunToEnd(ref m);
        Assert.Equal(10, m.Elapsed, 9);
        Assert.Equal(0, m.Speed, 9);
    }

    [Theory]
    [InlineData(3000, 10000, 1.0)]    // up during acceleration
    [InlineData(10000, 30000, 6.0)]   // up during cruise
    [InlineData(30000, 3000, 2.0)]    // down during acceleration
    [InlineData(30000, 10000, 6.5)]   // down during cruise
    [InlineData(10000, 30000, 6.9)]   // just before the automatic brake
    [InlineData(3000, 30000, 0.0)]    // at the start
    public void Level_change_is_continuous_reaches_the_new_speed_and_still_exits_at_rest(double from, double to, double at)
    {
        var m = Start(from);
        Run(ref m, at);
        double speed = m.Speed;
        m.ChangeSpeed(to);
        Assert.Equal(speed, m.Speed, 6);
        double last = m.Speed, maxStep = Math.Max(from, to) * 1.6 * Dt / Math.Min(5, 3) + 1e-6;
        while (!m.Complete)
        {
            m.Advance(Dt);
            Assert.True(Math.Abs(m.Speed - last) <= maxStep, $"speed jumped from {last} to {m.Speed}");
            last = m.Speed;
            Assert.InRange(m.Speed, -1e-6, Math.Max(from, to) + 1e-6);
        }
        Assert.Equal(0, m.Speed, 9);
        Assert.True(m.Elapsed <= 10 + 1e-9);
    }

    [Fact]
    public void Level_change_reaches_the_new_cruise_speed_when_time_allows()
    {
        var m = Start(3000);
        Run(ref m, 1);
        m.ChangeSpeed(30000);
        Run(ref m, 5.5);                                       // ramp (5 s up) completes before the automatic brake at 7 s
        Assert.Equal(30000, m.Speed, 6);
    }

    [Fact]
    public void Level_change_is_ignored_while_braking()
    {
        var m = Start(10000);
        Run(ref m, 4);
        m.Brake();
        double speed = m.Speed;
        m.ChangeSpeed(30000);
        Assert.Equal(speed, m.Speed, 6);
        RunToEnd(ref m);
        Assert.Equal(0, m.Speed, 9);
        Assert.True(m.Distance < 4 * 10000 + 10000 * 3);       // never exceeded the original profile's speed
    }

    [Fact]
    public void Advancing_past_the_limit_clamps_and_zero_advance_is_a_no_op()
    {
        var m = Start(30000);
        m.Advance(0);
        Assert.Equal(0, m.Elapsed);
        Assert.Equal(0, m.Distance);
        m.Advance(1000);
        Assert.True(m.Complete);
        Assert.Equal(10, m.Elapsed, 9);
        Assert.Equal(0, m.Speed, 9);
    }

    [Fact]
    public void A_copy_does_not_change_the_original()
    {
        // Hooks copy the struct, propose a move, and commit only after clearance.
        var committed = Start(10000);
        Run(ref committed, 2);
        var proposal = committed;
        proposal.Advance(1);
        Assert.Equal(2, committed.Elapsed, 6);
        Assert.True(proposal.Elapsed > committed.Elapsed);
        Assert.True(proposal.Distance > committed.Distance);
    }

    [Fact]
    public void UnlimitedTransitCruisesUntilBraked()
    {
        // 6.5-8: no duration limit: an hour of Warp III cruise, then the normal 3 s brake
        var motion = new WarpMotion(30_000, WarpSettings.Gameplay);
        for (int tick = 0; tick < 3600 * 60; tick++)
            motion.Advance(1.0 / 60);
        Assert.False(motion.Braking);
        Assert.Equal(30_000, motion.Speed, 6);
        double before = motion.Elapsed;
        motion.Brake();
        while (!motion.Complete)
            motion.Advance(1.0 / 60);
        Assert.Equal(3, motion.Elapsed - before, 6);
        Assert.Equal(0, motion.Speed, 6);
        Assert.True(WarpSettings.Default.Limited);
        Assert.False(WarpSettings.Gameplay.Limited);
    }
}
