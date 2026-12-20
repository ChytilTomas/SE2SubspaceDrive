using Xunit;

namespace SE2SubspaceDrive.Tests;

// Phase 6.5-7: staged transit limits, the endurance suite, route classification and the measured budgets.
public class EnduranceTests
{
    [Theory]
    [InlineData(10, 10, false)]
    [InlineData(4, 4, false)]          // shorter than the first stage: as written
    [InlineData(60, 60, false)]
    [InlineData(90, 60, true)]         // between stages: down to the stage below
    [InlineData(359, 180, true)]
    [InlineData(360, 360, false)]
    [InlineData(100_000, 360, true)]   // nothing beyond the last validated stage
    public void CapSnapsDownToADevelopmentStage(int requested, int expected, bool noted)
    {
        Assert.Equal(expected, Endurance.Snap(requested, out string? note));
        Assert.Equal(noted, note != null);
    }

    [Fact]
    public void DefaultCapIsTheFirstStage() => Assert.Equal(Endurance.Stages[0], WarpSettings.Default.MaxActivationSeconds);

    [Fact]
    public void SuiteClimbsTheWarpIIILadder()
    {
        var cases = Endurance.Plan(faultInjection: true);
        Assert.All(cases, c => Assert.Equal(2, c.Level));
        Assert.Equal(cases.Count, cases.Select(c => c.Name).Distinct().Count());
        var ladder = cases.Where(c => c.Kind == AutotestKind.Live && c.Energy == null && !c.Passenger).Select(c => c.MaxActivationSeconds).ToList();
        Assert.Equal([60, 120, 180, 360], ladder);
        Assert.All(cases, c => Assert.Contains(c.MaxActivationSeconds!.Value, Endurance.Stages));
        // the longest leg is last, and nothing longer than the last stage is ever flown
        Assert.Equal(360, cases[^1].MaxActivationSeconds);
        // passengers, finite energy, depletion braking: each once
        Assert.Single(cases, c => c.Passenger && c.Reseats);
        Assert.Single(cases, c => c.Energy is { Accounting: true } && c.Expect == AutotestPlan.Max);
        Assert.Single(cases, c => c.Energy is { Accounting: true } && c.Expect == AutotestPlan.Reserve);
        Assert.Single(cases, c => c.Kind == AutotestKind.Injected);
        Assert.DoesNotContain(Endurance.Plan(false), c => c.Kind == AutotestKind.Injected);
    }

    [Fact]
    public void EstimateCoversEveryLegInOneDirection()
    {
        var cases = Endurance.Plan(faultInjection: true);
        double[] speeds = [3000, 10000, 30000];
        var (metres, seconds) = Endurance.Estimate(cases, speeds, 1.5, 3, c => Endurance.FlightSeconds(c, 1.5, 3));
        // 60 + 60 + 120 + 120 + (1.5 + 60 + 3) + ~40 + 180 + 360 s at Warp III, less the ramps
        Assert.InRange(metres / 1000, 28_000, 31_000);
        Assert.InRange(seconds / 60, 18, 25);
        Assert.Equal(30000 * (360 - 0.75 - 1.5), Endurance.LegDistance(30000, 360, 1.5, 3), 6);
    }

    [Theory]
    [InlineData(false, "route obstruction ahead", 1, 0, 0, "Obstruction")]
    [InlineData(false, "route clearance lost: emergency stop", 0, 1, 0, "Obstruction")]
    [InlineData(false, "stopped short (destination not free)", 1, 0, 0, "Obstruction")]
    [InlineData(false, "path enters planetary gravity range", 0, 0, 0, "Obstruction")]
    [InlineData(false, "ship is affected by gravity", 0, 0, 0, "Obstruction")]
    // the corridor ended with nothing found, or a preload failed: the plugin's own failure, never "obstructed"
    [InlineData(false, "route obstruction ahead", 0, 0, 0, "Implementation")]
    [InlineData(false, "route obstruction ahead", 3, 0, 1, "Implementation")]
    [InlineData(false, "route clearance not ready", 0, 0, 0, "Implementation")]
    [InlineData(false, "maximum activation duration reached", 0, 0, 0, "Completed")]
    [InlineData(false, "subspace charge reserve reached", 0, 0, 0, "Completed")]
    [InlineData(true, "route obstruction ahead", 1, 0, 0, "Completed")]
    public void RouteEndsAreClassified(bool injected, string reason, long blocks, long exclusions, long failures, string expected) =>
        Assert.Equal(expected, Endurance.Classify(injected ? AutotestKind.Injected : AutotestKind.Live, reason, blocks, exclusions, failures).ToString());

    private static EnduranceStats Good => new(21_600, 6, 20, 45, 0, 22, 5_000, 2_600, 90, 400, 0, 0, 0, 900, 880, 40, 12, 0);

    [Fact]
    public void GoodLegPasses() => Assert.Equal((null, null), Endurance.Judge(Good, started: true, corridor: true));

    [Fact]
    public void BudgetsFailTheLeg()
    {
        Assert.Contains("preload or sweep failures", Endurance.Judge(Good with { Failures = 2 }, true, true).Failure);
        Assert.Contains("not released", Endurance.Judge(Good with { MaxSegments = 65 }, true, true).Failure);
        Assert.Contains("shorter than braking", Endurance.Judge(Good with { MinSlackM = -50 }, true, true).Failure);
        Assert.Null(Endurance.Judge(Good with { MinSlackM = -0.5 }, true, true).Failure);       // rounding
        Assert.Null(Endurance.Judge(Good with { MinSlackM = -50 }, true, corridor: false).Failure);   // injected obstacle
        Assert.Contains("mean server tick", Endurance.Judge(Good with { MeanTickMs = 17 }, true, true).Failure);
        Assert.Contains("99th percentile", Endurance.Judge(Good with { P99TickMs = 51 }, true, true).Failure);
        Assert.Contains("not measured", Endurance.Judge(Good with { Ticks = 0 }, true, true).Unverified);
        Assert.Contains("not sampled", Endurance.Judge(Good with { MinSlackM = double.NaN }, true, true).Unverified);
        Assert.Equal((null, null), Endurance.Judge(Good with { Ticks = 0 }, started: false, corridor: true));
    }

    [Fact]
    public void MemoryBound()
    {
        Assert.Null(Endurance.Memory(4000, 4400));
        Assert.Contains("grew 600 MB", Endurance.Memory(4000, 4600));
    }

    [Fact]
    public void P99IsNearestRank()
    {
        Assert.True(double.IsNaN(Endurance.P99([])));
        Assert.Equal(99, Endurance.P99([.. Enumerable.Range(1, 100).Select(i => (double)i)]));
        Assert.Equal(7, Endurance.P99([7]));
    }

    /// <summary>
    /// The longest stage offline, tick by tick as Hooks drives it: a 360 s Warp III leg on the rolling corridor with
    /// preloads answering after 150 ms. The corridor never runs short, the segments behind are released (bounded),
    /// and the integrated distance matches the profile's closed form (double precision over 10,700 km).
    /// </summary>
    [Fact]
    public void LongestStageHoldsItsCorridorOffline()
    {
        const double dt = 1.0 / 60, speed = 30_000, offset = 40;
        var settings = new WarpSettings(360, 1.5, 3);
        var route = new RouteClearance(offset, RouteClearance.BaseMargin + offset);
        var motion = new WarpMotion(speed, settings);
        bool started = false;
        int maxHeld = 0, released = 0;
        double minSlack = double.PositiveInfinity, sum = 0;
        for (int tick = 0; tick < 60 * 400 && !motion.Complete; tick++)
        {
            double now = tick * dt;
            foreach (var s in route.Segments.Where(s => s.State == SegmentState.Requested && now - s.IssuedAt >= 0.15 - 1e-9))
                RouteClearance.Loaded(s, now);
            Assert.Empty(route.Expire(now));
            route.Extend(route.Want(motion.Distance, Math.Max(motion.Speed, speed), settings.DecelerationSeconds), RouteClearance.RouteEnd(motion) + route.Margin, now);
            foreach (var s in route.DueForQuery(motion.Distance, now).ToList())
                route.Verify(s, motion.Distance, now, (_, _) => false);
            released += route.TakeBehind(motion.Distance).Count;
            maxHeld = Math.Max(maxHeld, route.Segments.Count);
            double cleared = route.ClearedEnd(motion.Distance, now);
            if (started && !motion.Braking)
                minSlack = Math.Min(minSlack, cleared - motion.Distance - RouteClearance.StopDistance(motion) - route.Margin);
            var decision = RouteClearance.Plan(motion, dt, cleared, route.Margin, out var next);
            if (!started && decision != ClearanceDecision.Proceed)
                continue;   // spool: wait for the first cleared step
            started = true;
            Assert.Equal(ClearanceDecision.Proceed, decision);
            sum += next.Distance - motion.Distance;
            motion = next;
        }
        Assert.True(motion.Complete);
        Assert.True(minSlack >= -Endurance.SlackTolerance, $"slack {minSlack}");
        Assert.InRange(maxHeld, 1, Endurance.MaxRouteSegments);
        Assert.True(released > 2500, $"released {released}");
        Assert.Equal(Endurance.LegDistance(speed, 360, 1.5, 3), motion.Distance, 3);   // closed form, to the millimetre
        Assert.Equal(motion.Distance, sum, 3);                                         // per-tick steps add up, to the millimetre
    }
}
