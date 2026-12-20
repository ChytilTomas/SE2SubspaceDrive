using System.Globalization;
using System.Text.RegularExpressions;

namespace SE2SubspaceDrive;

/// <summary>How a transit that did not run its full duration ended: an obstacle or place outside the plugin, or the plugin.</summary>
internal enum EnduranceOutcome { Completed, Obstruction, Implementation }

/// <summary>What one endurance transit measured (server side; NaN or 0 when not measured).</summary>
internal sealed record EnduranceStats(
    int Ticks, double MeanTickMs, double P99TickMs, double MaxTickMs, long SlowTicks,
    int MaxSegments, double MinSlackM, long Loads, double MeanLatencyMs, double MaxLatencyMs, long Failures, long Blocks, long Exclusions,
    long SectorsInit, long SectorsDestroyed, long Clusters, long Migrations, long Encounters)
{
    public string Text => string.Create(CultureInfo.InvariantCulture,
        $"ticks={Ticks} tickMean={MeanTickMs:F2} tickP99={P99TickMs:F2} tickMax={MaxTickMs:F2} slow={SlowTicks} " +
        $"segmentsMax={MaxSegments} slackMin={MinSlackM:F0} loads={Loads} latencyMean={MeanLatencyMs:F0} latencyMax={MaxLatencyMs:F0} " +
        $"routeFailures={Failures} blocks={Blocks} exclusions={Exclusions} sectors+={SectorsInit} sectors-={SectorsDestroyed} " +
        $"clusters={Clusters} migrations={Migrations} encounters={Encounters}");
}

/// <summary>
/// Phase 6.5-7: staged development limits of the transit duration and the Warp III endurance suite (pure; unit-tested).
/// </summary>
internal static class Endurance
{
    /// <summary>Development stages of the transit cap, s. warp.json maxActivationSeconds snaps down to one of them.</summary>
    public static readonly int[] Stages = [10, 60, 120, 180, 360];

    /// <summary>The configured cap: up to the first stage as written, above it the highest stage not above it.</summary>
    public static int Snap(int requested, out string? note)
    {
        int used = requested <= Stages[0] ? requested : Stages.Last(s => s <= requested);
        note = used == requested ? null : string.Create(CultureInfo.InvariantCulture,
            $"maxActivationSeconds {requested} s is not a development stage ({string.Join(", ", Stages)} s). Using {used} s.");
        return used;
    }

    // Budgets. Frame timing: one 60 Hz frame on average, three at the 99th percentile (the diagnostics log any tick over 100 ms).
    public const double MaxMeanTickMs = 1000.0 / 60;
    public const double MaxP99TickMs = 50;
    public const int MaxRouteSegments = 64;             // the rolling corridor holds ~20 at Warp III: more means segments are kept
    public const double MaxManagedGrowthMB = 512;
    public const double SlackTolerance = 1;             // m: rounding between the probe's and the planner's corridor arithmetic       // managed heap after a full collection, against the suite start (provisional)

    /// <summary>The suite (<c>"suite": "endurance"</c>): progressive Warp III legs, passengers, finite energy, depletion.</summary>
    public static List<AutotestCase> Plan(bool faultInjection)
    {
        var live = AutotestKind.Live;
        const string max = AutotestPlan.Max;
        const int iii = 2;
        var cases = new List<AutotestCase>
        {
            new("endurance-warpIII-60", live, iii, max, true) { MaxActivationSeconds = 60 },
            // the pilot stands up 5 s in, rides 45 s standing at Warp III, and sits back down (needs autosave off)
            new("endurance-pax-warpIII-60", live, iii, max, true) { MaxActivationSeconds = 60, Seat = [(5, true), (50, false)] },
            new("endurance-warpIII-120", live, iii, max, true) { MaxActivationSeconds = 120 },
            // Survival accounting: charge for 125 s of cruise, so the 120 s leg ends at the cap with charge left
            new("endurance-finite-warpIII-120", live, iii, max, true) { MaxActivationSeconds = 120, Energy = new() { Accounting = true, CruiseSeconds = 125 } },
            // Survival accounting: charge for 60 s of cruise, so the auto-brake at the reserve ends a 180 s leg
            new("endurance-depletion-warpIII", live, iii, AutotestPlan.Reserve, true) { MaxActivationSeconds = 180, Energy = new() { Accounting = true, CruiseSeconds = 60 } },
        };
        if (faultInjection)
            // an injected obstacle 200 km ahead, 30 s in: the corridor ends there and the ship brakes before it
            cases.Add(new("endurance-obstacle-warpIII", AutotestKind.Injected, iii, "^route obstruction ahead$", true)
                { MaxActivationSeconds = 120, Faults = new() { ObstacleAfter = 30, ObstacleAhead = 200_000 } });
        cases.Add(new("endurance-warpIII-180", live, iii, max, true) { MaxActivationSeconds = 180 });
        cases.Add(new("endurance-warpIII-360", live, iii, max, true) { MaxActivationSeconds = 360 });
        return cases;
    }

    /// <summary>Distance a leg covers at <paramref name="speed"/>: the smoothstep ramps cover half their time at speed.</summary>
    public static double LegDistance(double speed, double seconds, double accelSeconds, double decelSeconds) =>
        speed * Math.Max(0, seconds - accelSeconds / 2 - decelSeconds / 2);

    /// <summary>Clear space needed straight ahead (every leg flies on from where the last one stopped), and the suite time.</summary>
    public static (double Metres, double Seconds) Estimate(IEnumerable<AutotestCase> cases, IReadOnlyList<double> speeds,
        double accelSeconds, double decelSeconds, Func<AutotestCase, double> cruise)
    {
        const double overhead = 30;   // charge, countdown, exit settle, post-exit idle window and the gap
        double metres = 0, seconds = 0;
        foreach (var c in cases)
        {
            double t = cruise(c);
            metres += LegDistance(speeds[c.Level], t, accelSeconds, decelSeconds);
            seconds += t + overhead;
        }
        return (metres, seconds);
    }

    /// <summary>The time a case flies: its cap, or the cruise its charge allows plus the ramps when it brakes on the reserve.</summary>
    public static double FlightSeconds(AutotestCase c, double accelSeconds, double decelSeconds)
    {
        double cap = c.MaxActivationSeconds ?? Stages[0];
        if (c.Expect == AutotestPlan.Reserve && c.Energy is { CruiseSeconds: var cruise } && !double.IsNaN(cruise))
            return Math.Min(cap, accelSeconds + cruise + decelSeconds);
        if (!double.IsNaN(c.Faults.ObstacleAfter))
            return Math.Min(cap, c.Faults.ObstacleAfter + 10);
        return cap;
    }

    private static readonly Regex Planetary = new(@"^(ship is affected by gravity|path enters planetary .*)$", RegexOptions.CultureInvariant);
    private static readonly Regex RouteEnd = new(@"^(route obstruction ahead|route not verified ahead|route clearance lost: emergency stop|route clearance not ready)$|stopped short \(destination not free\)$",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// A live leg that ended on the route: an obstruction when the probe actually found something (a swept hit or a planetary
    /// zone) and no preload or sweep failed; otherwise the plugin's own failure. Planetary refusals are always the place.
    /// </summary>
    public static EnduranceOutcome Classify(AutotestKind kind, string reason, long blocks, long exclusions, long failures)
    {
        if (kind == AutotestKind.Injected)
            return EnduranceOutcome.Completed;   // an injected obstacle is the case itself, judged by its expectation
        if (Planetary.IsMatch(reason))
            return EnduranceOutcome.Obstruction;
        if (!RouteEnd.IsMatch(reason))
            return EnduranceOutcome.Completed;
        return failures == 0 && blocks + exclusions > 0 ? EnduranceOutcome.Obstruction : EnduranceOutcome.Implementation;
    }

    /// <summary>The measured budgets of one leg: a failure, or why it is unverified, or neither.</summary>
    /// <param name="corridor">Judge the corridor (live legs; an injected obstacle shortens it on purpose).</param>
    public static (string? Failure, string? Unverified) Judge(EnduranceStats s, bool started, bool corridor)
    {
        if (!started)
            return (null, null);
        if (s.Failures > 0)
            return ($"{s.Failures} route preload or sweep failures (implementation, not an obstruction)", null);
        if (s.MaxSegments > MaxRouteSegments)
            return ($"route segments not released ({s.MaxSegments} held, bound {MaxRouteSegments})", null);
        if (corridor && s.MinSlackM < -SlackTolerance)
            return (string.Create(CultureInfo.InvariantCulture, $"corridor ahead {-s.MinSlackM:F0} m shorter than braking distance plus margin while cruising"), null);
        if (s.Ticks == 0)
            return (null, "frame timing not measured (diagnostics feature off)");
        if (s.MeanTickMs > MaxMeanTickMs)
            return (string.Create(CultureInfo.InvariantCulture, $"mean server tick {s.MeanTickMs:F2} ms over {MaxMeanTickMs:F1} ms"), null);
        if (s.P99TickMs > MaxP99TickMs)
            return (string.Create(CultureInfo.InvariantCulture, $"99th percentile server tick {s.P99TickMs:F2} ms over {MaxP99TickMs:F0} ms"), null);
        return (null, corridor && double.IsNaN(s.MinSlackM) ? "route corridor not sampled" : null);
    }

    /// <summary>Managed memory after a full collection against the suite start: a violation over the bound.</summary>
    public static string? Memory(double baselineMB, double nowMB) =>
        nowMB - baselineMB > MaxManagedGrowthMB
            ? string.Create(CultureInfo.InvariantCulture, $"managed memory grew {nowMB - baselineMB:F0} MB since the suite started (bound {MaxManagedGrowthMB:F0} MB)")
            : null;

    /// <summary>The 99th percentile of the samples (nearest rank); NaN when there are none.</summary>
    public static double P99(IReadOnlyList<double> samples)
    {
        if (samples.Count == 0)
            return double.NaN;
        var sorted = samples.Order().ToArray();
        return sorted[Math.Clamp((int)Math.Ceiling(0.99 * sorted.Length) - 1, 0, sorted.Length - 1)];
    }
}
