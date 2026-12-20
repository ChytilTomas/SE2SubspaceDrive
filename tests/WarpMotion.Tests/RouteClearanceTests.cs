using Xunit;

namespace SE2SubspaceDrive.Tests;

// Phase 3 rolling route clearance, driven tick by tick the way Hooks drives it: poll preloads, expire,
// extend, re-query, then plan the step against the cleared corridor.
public class RouteClearanceTests
{
    private const double Dt = 1.0 / 60;
    private static readonly WarpSettings Settings = new(10, 5, 3);
    private const double Offset = 40, Margin = RouteClearance.BaseMargin + Offset;

    private sealed record Outcome(double Distance, bool Complete, int Brakes, int Stops, double MinSlack, int MaxHeld, int Requested);

    /// <summary>
    /// One warp run against a static obstacle at route distance <paramref name="obstacle"/> (infinity for none).
    /// Preloads complete after <paramref name="latencyTicks"/>; <paramref name="failSegment"/> fails that one;
    /// <paramref name="queriesStopAfter"/> stops re-queries (stale results) from that tick on.
    /// </summary>
    private static Outcome Fly(double speed, double obstacle, int latencyTicks = 6, int failSegment = 0,
        int queriesStopAfter = int.MaxValue, (int Tick, double Speed)? change = null, double initial = 0, double acceleration = 5)
    {
        var route = new RouteClearance(Offset, Margin);
        var motion = new WarpMotion(speed, new WarpSettings(10, acceleration, 3), initial);
        double level = speed;
        bool started = false;
        int brakes = 0, stops = 0, maxHeld = 0;
        double minSlack = double.PositiveInfinity;
        for (int tick = 0; tick < 60 * 30; tick++)
        {
            double now = tick * Dt;
            if (change is { } c && tick == c.Tick)
            {
                level = c.Speed;
                motion.ChangeSpeed(level);
            }
            foreach (var s in route.Segments.Where(s => s.State == SegmentState.Requested && now - s.IssuedAt >= latencyTicks * Dt - 1e-9))
            {
                if (s.Id == failSegment)
                    RouteClearance.Fail(s, "faulted");
                else
                    RouteClearance.Loaded(s, now);
            }
            route.Expire(now);
            double cap = Math.Max(motion.Speed, level);
            route.Extend(route.Want(motion.Distance, cap, Settings.DecelerationSeconds), RouteClearance.RouteEnd(motion) + route.Margin, now);
            if (tick < queriesStopAfter)
                foreach (var s in route.DueForQuery(motion.Distance, now).ToList())
                    route.Verify(s, motion.Distance, now, (a, b) => a <= obstacle && obstacle <= b);
            maxHeld = Math.Max(maxHeld, route.Segments.Count);
            double cleared = route.ClearedEnd(motion.Distance, now);
            var decision = RouteClearance.Plan(motion, Dt, cleared, route.Margin, out var next);
            if (!started)
            {
                if (decision != ClearanceDecision.Proceed)
                    continue;   // spool: hold until the first step is cleared
                started = true;
            }
            if (decision == ClearanceDecision.Stop)
            {
                stops++;
                break;
            }
            if (decision == ClearanceDecision.Brake)
                brakes++;
            // Invariant: every committed step can still stop inside the proven corridor.
            minSlack = Math.Min(minSlack, cleared - (next.Distance + RouteClearance.StopDistance(next) + route.Margin));
            Assert.True(next.Distance + route.Margin <= cleared + 1e-9, $"tick {tick}: step beyond cleared corridor");
            motion = next;
            route.TakeBehind(motion.Distance);
            if (motion.Complete)
                break;
        }
        return new Outcome(motion.Distance, motion.Complete, brakes, stops, minSlack, maxHeld, route.Segments.Count);
    }

    [Theory]
    [InlineData(3000)]
    [InlineData(10000)]
    [InlineData(30000)]
    public void Clear_route_flies_the_unchanged_profile(double speed)
    {
        var reference = new WarpMotion(speed, Settings);
        double expected = RouteClearance.RouteEnd(reference);
        var o = Fly(speed, double.PositiveInfinity);
        Assert.True(o.Complete);
        Assert.Equal(0, o.Brakes);
        Assert.Equal(0, o.Stops);
        Assert.Equal(expected, o.Distance, 6);
        Assert.True(o.MinSlack >= 0);
    }

    [Theory]
    [InlineData(3000, 9000)]
    [InlineData(3000, 400)]
    [InlineData(10000, 30000)]
    [InlineData(30000, 60000)]
    [InlineData(30000, 150000)]
    public void Obstacle_ahead_brakes_and_stops_short_with_margin(double speed, double obstacle)
    {
        var o = Fly(speed, obstacle);
        Assert.True(o.Distance + Margin <= obstacle + 1e-6, $"stopped at {o.Distance}");
        Assert.Equal(0, o.Stops);
        Assert.True(o.Complete);
        Assert.True(o.MinSlack >= -1e-6);
    }

    [Fact]
    public void Obstacle_inside_first_segment_never_starts()
    {
        var o = Fly(3000, Margin / 2);
        Assert.Equal(0, o.Distance);
    }

    [Theory]
    [InlineData(3000)]
    [InlineData(30000)]
    public void Failed_preload_brakes_before_the_failed_segment(double speed)
    {
        var o = Fly(speed, double.PositiveInfinity, failSegment: 3);
        Assert.True(o.Distance + Margin <= 2 * RouteClearance.SegmentLength + 1e-6);
        Assert.Equal(0, o.Stops);
    }

    [Fact]
    public void Stale_results_force_a_hard_stop_inside_the_old_corridor()
    {
        var o = Fly(10000, double.PositiveInfinity, queriesStopAfter: 120);
        Assert.Equal(1, o.Stops);
        Assert.False(o.Complete);
    }

    [Fact]
    public void Slow_preloads_brake_and_never_overrun()
    {
        // Latency beyond the lead time: the corridor cannot keep up with Warp III.
        var o = Fly(30000, double.PositiveInfinity, latencyTicks: 120);
        Assert.True(o.Brakes + o.Stops > 0);
        Assert.True(o.MinSlack >= -1e-6);
    }

    [Theory]
    [InlineData(3000, 30000)]
    [InlineData(30000, 3000)]
    [InlineData(10000, 30000)]
    public void Speed_change_mid_transit_keeps_the_invariant(double from, double to)
    {
        var o = Fly(from, double.PositiveInfinity, change: (120, to));
        Assert.True(o.MinSlack >= -1e-6);
        Assert.Equal(0, o.Stops);
        Assert.Equal(0, o.Brakes);
        Assert.True(o.Complete);
    }

    [Fact]
    public void Stop_distance_matches_the_braking_profile()
    {
        var m = new WarpMotion(30000, Settings);
        for (int i = 0; i < 360; i++)
            m.Advance(Dt);
        double predicted = RouteClearance.StopDistance(m);
        double from = m.Distance;
        m.Brake();
        while (!m.Complete)
            m.Advance(Dt);
        Assert.Equal(predicted, m.Distance - from, 6);
        Assert.Equal(0, RouteClearance.StopDistance(m), 9);
    }

    [Fact]
    public void Plan_prefers_proceed_then_brake_then_stop()
    {
        var m = new WarpMotion(3000, Settings);
        for (int i = 0; i < 300; i++)
            m.Advance(Dt);
        double stop = RouteClearance.StopDistance(m);
        Assert.Equal(ClearanceDecision.Proceed, RouteClearance.Plan(m, Dt, double.PositiveInfinity, 100, out _));
        Assert.Equal(ClearanceDecision.Brake, RouteClearance.Plan(m, Dt, m.Distance + stop + 100 + 1, 100, out var braking));
        Assert.True(braking.Braking);
        Assert.Equal(ClearanceDecision.Stop, RouteClearance.Plan(m, Dt, m.Distance + 10, 100, out var held));
        Assert.Equal(m.Distance, held.Distance);
        Assert.Equal(ClearanceDecision.Stop, RouteClearance.Plan(braking, Dt, braking.Distance, 100, out _));
    }

    [Fact]
    public void A_low_precision_block_waits_for_its_precise_answer_only_while_braking_stays_possible()
    {
        var route = new RouteClearance(Offset, Margin);
        var segments = route.Extend(2 * RouteClearance.SegmentLength, double.PositiveInfinity, 0);
        foreach (var s in segments)
            RouteClearance.Loaded(s, 0);
        foreach (var s in route.DueForQuery(0, 0).ToList())
            route.Verify(s, 0, 0, (a, b) => a < 3500 && b > 3000);     // a hit at about 3,000 m, in the first segment
        double blocked = segments[0].BlockedAt;
        Assert.InRange(blocked, 3000 - RouteClearance.Resolution, 3000);
        Assert.Equal(blocked, route.ClearedEnd(0, 0));                 // confirmed or not pending: counts as before
        foreach (var unproven in new[] { RefineState.Pending, RefineState.Unverified })
        {
            segments[0].Refine = unproven;
            Assert.Equal(blocked, route.ClearedEnd(0, 0, blocked));    // not far enough ahead: counts even while unproven
            Assert.Equal(unproven, route.LimitRefine);
            Assert.Equal(blocked, route.ClearedEnd(0, 0, blocked + 1));
            Assert.True(route.ClearedEnd(0, 0, blocked - 1) > blocked);// far enough ahead: skipped while unproven (the rest of the corridor is clear)
            Assert.Equal(RefineState.None, route.LimitRefine);
        }
        segments[0].Refine = RefineState.Confirmed;                    // the precise space hits too: it counts at once
        Assert.Equal(blocked, route.ClearedEnd(0, 0, 0));
        Assert.Equal(RefineState.Confirmed, route.LimitRefine);
    }

    // ------------------------------------------------------------------ refinement verdicts (19 Dec 2026 false-clear fix)

    [Theory]
    [InlineData(false, null, (int)RouteEvidence.Missing, false, (int)RefineState.None)]        // no Low-precision hit: nothing to refine
    [InlineData(true, null, (int)RouteEvidence.Missing, false, (int)RefineState.Pending)]      // precise answer still coming
    [InlineData(true, true, (int)RouteEvidence.Missing, false, (int)RefineState.Confirmed)]    // precise space hits too
    [InlineData(true, false, (int)RouteEvidence.Complete, false, (int)RefineState.None)]       // precise miss with evidence: positively cleared
    [InlineData(true, false, (int)RouteEvidence.Missing, false, (int)RefineState.Unverified)]  // the incident: precise miss without evidence never clears
    [InlineData(true, null, (int)RouteEvidence.Missing, true, (int)RefineState.Unverified)]    // refinement failed
    [InlineData(true, false, (int)RouteEvidence.Complete, true, (int)RefineState.Unverified)]
    [InlineData(true, false, (int)RouteEvidence.Rock, false, (int)RefineState.Confirmed)]      // physics blind, the asteroid's own voxels show rock: COLLISION THREAT
    [InlineData(true, false, (int)RouteEvidence.Pending, false, (int)RefineState.Pending)]     // voxel check running: deferred only until the latest safe point
    [InlineData(false, false, (int)RouteEvidence.Rock, false, (int)RefineState.None)]
    public void Precise_miss_clears_only_with_evidence(bool low, bool? precise, int evidence, bool failed, int expected) =>
        Assert.Equal((RefineState)expected, RouteClearance.Judge(low, precise, (RouteEvidence)evidence, failed));

    private sealed record Refined(double Distance, bool Complete, int Brakes, int Stops, RefineState BrakeLimit);

    /// <summary>
    /// A run against a Low-precision obstruction at <paramref name="obstacle"/> whose refinement verdict per tick comes from
    /// <paramref name="verdict"/> (None = positively cleared: the hit no longer counts). Mirrors RouteProbe.Update and Hooks: verify,
    /// judge, defer only beyond the braking distance plus margin plus RefineGrace of travel, then plan.
    /// </summary>
    private static Refined FlyRefined(double speed, double obstacle, Func<int, RefineState> verdict, (int Tick, double Speed)? change = null)
    {
        var route = new RouteClearance(Offset, Margin);
        var motion = new WarpMotion(speed, new WarpSettings(30, 1.5, 3));
        double level = speed;
        bool started = false;
        int brakes = 0, stops = 0;
        var limitAtBrake = RefineState.None;
        for (int tick = 0; tick < 60 * 60; tick++)
        {
            double now = tick * Dt;
            if (change is { } c && tick == c.Tick)
                motion.ChangeSpeed(level = c.Speed);
            foreach (var seg in route.Segments.Where(x => x.State == SegmentState.Requested && now - x.IssuedAt >= 6 * Dt - 1e-9))
                RouteClearance.Loaded(seg, now);
            double cap = Math.Max(motion.Speed, level);
            route.Extend(route.Want(motion.Distance, cap, 3), RouteClearance.RouteEnd(motion) + route.Margin, now);
            var state = verdict(tick);
            foreach (var seg in route.DueForQuery(motion.Distance, now).ToList())
            {
                route.Verify(seg, motion.Distance, now, (a, b) => state != RefineState.None && a <= obstacle && obstacle <= b);
                seg.Refine = double.IsNaN(seg.BlockedAt) ? RefineState.None : state;
            }
            double deferBefore = motion.Distance + RouteClearance.StopDistance(motion) + route.Margin + cap * RouteClearance.RefineGrace;
            double cleared = route.ClearedEnd(motion.Distance, now, deferBefore);
            var decision = RouteClearance.Plan(motion, Dt, cleared, route.Margin, out var next);
            if (!started)
            {
                if (decision != ClearanceDecision.Proceed)
                    continue;
                started = true;
            }
            if (decision == ClearanceDecision.Stop)
            {
                stops++;
                break;
            }
            if (decision == ClearanceDecision.Brake && brakes++ == 0)
                limitAtBrake = route.LimitRefine;
            Assert.True(next.Distance + route.Margin <= cleared + 1e-9, $"tick {tick}: step beyond cleared corridor");
            Assert.True(next.Distance < obstacle || state == RefineState.None, $"tick {tick}: entered an obstruction that was never cleared");
            motion = next;
            route.TakeBehind(motion.Distance);
            if (motion.Complete)
                break;
        }
        return new(motion.Distance, motion.Complete, brakes, stops, limitAtBrake);
    }

    [Theory]
    [InlineData(10000, 12138)]      // the 19 Dec incident: Warp II, obstruction 12.1 km along the route
    [InlineData(3000, 12138)]
    [InlineData(30000, 120000)]
    [InlineData(30000, 60000)]
    public void Regression_unverified_obstruction_stays_active_and_the_ship_brakes_before_it(double speed, double obstacle)
    {
        var o = FlyRefined(speed, obstacle, _ => RefineState.Unverified);
        Assert.True(o.Distance + Margin <= obstacle + 1e-6, $"stopped at {o.Distance}");
        Assert.True(o.Brakes > 0);
        Assert.Equal(0, o.Stops);                                       // braked in time, no kinematic hard stop
        Assert.Equal(RefineState.Unverified, o.BrakeLimit);             // braked for an unverified route, not a confirmed threat
    }

    [Theory]
    [InlineData(3000)]
    [InlineData(10000)]
    [InlineData(30000)]
    public void A_pending_refinement_that_never_answers_never_lets_the_ship_past(double speed)
    {
        var o = FlyRefined(speed, 4 * speed, _ => RefineState.Pending);
        Assert.True(o.Distance + Margin <= 4 * speed + 1e-6);
        Assert.Equal(0, o.Stops);
    }

    [Theory]
    [InlineData(3000)]
    [InlineData(10000)]
    [InlineData(30000)]
    public void Genuine_false_positive_positively_cleared_flies_without_braking(double speed)
    {
        // Low hit, then a precise miss with complete evidence a few ticks later: cleared, the profile is unchanged.
        var reference = RouteClearance.RouteEnd(new WarpMotion(speed, new WarpSettings(30, 1.5, 3)));
        var o = FlyRefined(speed, 5 * speed, tick => tick < 3 ? RefineState.Pending : RefineState.None);
        Assert.True(o.Complete);
        Assert.Equal(0, o.Brakes);
        Assert.Equal(reference, o.Distance, 6);
    }

    [Theory]
    [InlineData(3000, 9000)]
    [InlineData(30000, 120000)]
    public void Confirmed_obstacle_counts_at_once_and_stops_short(double speed, double obstacle)
    {
        var o = FlyRefined(speed, obstacle, _ => RefineState.Confirmed);
        Assert.True(o.Distance + Margin <= obstacle + 1e-6);
        Assert.Equal(0, o.Stops);
        Assert.Equal(RefineState.Confirmed, o.BrakeLimit);
    }

    [Theory]
    [InlineData(3000, 30000, 60, 90000)]     // Warp I to III upshift with an unverified block ahead
    [InlineData(3000, 10000, 30, 30000)]     // Warp I to II
    [InlineData(10000, 30000, 120, 200000)]
    [InlineData(30000, 3000, 120, 90000)]    // downshift
    public void Unverified_obstruction_during_a_level_change_still_stops_short(double from, double to, int tick, double obstacle)
    {
        var o = FlyRefined(from, obstacle, _ => RefineState.Unverified, (tick, to));
        Assert.True(o.Distance + Margin <= obstacle + 1e-6, $"stopped at {o.Distance}");
        Assert.Equal(0, o.Stops);
    }

    [Theory]
    [InlineData(10000, 40000, 30)]
    [InlineData(30000, 150000, 60)]
    public void Collision_data_arriving_after_an_unverified_result_clears_without_braking(double speed, double obstacle, int arrives)
    {
        // Unverified (no evidence) at first; a later refinement attempt finds the body represented and clears it while it is still deferred.
        var o = FlyRefined(speed, obstacle, tick => tick < arrives ? RefineState.Unverified : RefineState.None);
        Assert.True(o.Complete);
        Assert.Equal(0, o.Brakes);
        Assert.True(o.Distance > obstacle);
    }

    [Fact]
    public void Collision_data_arriving_too_late_still_brakes()
    {
        // The evidence never comes in time: braking starts before the safe point, whatever arrives afterwards.
        var o = FlyRefined(30000, 60000, tick => tick < 600 ? RefineState.Unverified : RefineState.None);
        Assert.True(o.Brakes > 0);
        Assert.Equal(0, o.Stops);
    }

    // ------------------------------------------------------------------ voxel data verification (Deploy-SurvivalB3)

    /// <summary>The verdict of a precise miss whose only evidence is a voxel check answering <paramref name="answer"/> after a delay.</summary>
    private static Func<int, RefineState> Voxel(int answersAt, RouteEvidence answer) =>
        tick => RouteClearance.Judge(true, false, tick < answersAt ? RouteEvidence.Pending : answer);

    [Theory]
    [InlineData(10000, 40000, 30)]
    [InlineData(30000, 150000, 60)]       // Warp III: 2 s of reading (the check's timeout) still before the latest safe point
    [InlineData(30000, 60000, 1)]
    public void Voxel_rock_confirms_and_the_ship_stops_short_as_a_collision_threat(double speed, double obstacle, int answersAt)
    {
        var o = FlyRefined(speed, obstacle, Voxel(answersAt, RouteEvidence.Rock));
        Assert.True(o.Distance + Margin <= obstacle + 1e-6, $"stopped at {o.Distance}");
        Assert.Equal(0, o.Stops);
        Assert.Equal(RefineState.Confirmed, o.BrakeLimit);
    }

    [Theory]
    [InlineData(10000, 40000, 30)]
    [InlineData(30000, 150000, 60)]
    public void Voxel_clear_in_time_flies_without_braking(double speed, double obstacle, int answersAt)
    {
        var o = FlyRefined(speed, obstacle, Voxel(answersAt, RouteEvidence.Complete));
        Assert.True(o.Complete);
        Assert.Equal(0, o.Brakes);
    }

    [Theory]
    [InlineData(30000, 60000, 120)]       // timeout or missing data: Unknown keeps ROUTE UNVERIFIED and brakes in time
    [InlineData(10000, 12138, 120)]
    public void Voxel_unknown_or_late_brakes_before_the_latest_safe_point(double speed, double obstacle, int answersAt)
    {
        var o = FlyRefined(speed, obstacle, Voxel(answersAt, RouteEvidence.Missing));
        Assert.True(o.Distance + Margin <= obstacle + 1e-6, $"stopped at {o.Distance}");
        Assert.Equal(0, o.Stops);
        Assert.True(o.Brakes > 0);
    }

    [Fact]
    public void A_voxel_check_that_never_finishes_never_lets_the_ship_past()
    {
        var o = FlyRefined(30000, 120000, Voxel(int.MaxValue, RouteEvidence.Complete));
        Assert.True(o.Distance + Margin <= 120000 + 1e-6);
        Assert.Equal(0, o.Stops);
    }

    // ------------------------------------------------------------------ chunk coverage evidence

    private static ChunkCoverage.V P(double x, double y, double z) => new(x, y, z);
    private static readonly double[] Identity = [1, 0, 0, 0, 1, 0, 0, 0, 1];

    /// <summary>Chunks of edge <paramref name="edge"/> (plus the engine's two-sample overlap) tiling [min, max], optionally without one.</summary>
    private static List<ChunkCoverage.Chunk> Tile(double min, double max, double edge, (int, int, int)? skip = null, double[]? axes = null)
    {
        var list = new List<ChunkCoverage.Chunk>();
        int n = (int)Math.Ceiling((max - min) / edge);
        double half = edge / 2 + 1;
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
                for (int k = 0; k < n; k++)
                    if (skip != (i, j, k))
                        list.Add(new(P(min + (i + 0.5) * edge, min + (j + 0.5) * edge, min + (k + 0.5) * edge), P(half, half, half), axes ?? Identity));
        return list;
    }

    // A 100 m asteroid at the origin; the ship box (40 m) sweeps 1 km along +X straight through it.
    private static readonly (ChunkCoverage.V, ChunkCoverage.V) Ship = (P(-520, -20, -20), P(-480, 20, 20));
    private static readonly (ChunkCoverage.V, ChunkCoverage.V) Asteroid = (P(-50, -50, -50), P(50, 50, 50));

    [Fact]
    public void Chunks_covering_the_corridor_are_evidence()
    {
        var r = ChunkCoverage.Check(Ship, P(1, 0, 0), 1000, Asteroid, Tile(-64, 64, 32));
        Assert.True(r.Covered, $"{r}");
        Assert.True(r.Samples > 0);
    }

    [Fact]
    public void No_chunks_is_no_evidence()
    {
        var r = ChunkCoverage.Check(Ship, P(1, 0, 0), 1000, Asteroid, []);
        Assert.False(r.Covered);
        Assert.Equal(r.Samples, r.Uncovered);
    }

    [Fact]
    public void A_missing_chunk_on_the_corridor_is_detected()
    {
        var r = ChunkCoverage.Check(Ship, P(1, 0, 0), 1000, Asteroid, Tile(-64, 64, 32, skip: (2, 2, 2)));
        Assert.False(r.Covered);
        Assert.True(r.Uncovered > 0);
    }

    [Fact]
    public void A_missing_chunk_off_the_corridor_is_not_required()
    {
        // Chunk (0,0,0) spans -64..-32 on every axis: outside the 40 m wide corridor along X.
        var r = ChunkCoverage.Check(Ship, P(1, 0, 0), 1000, Asteroid, Tile(-64, 64, 32, skip: (0, 0, 0)));
        Assert.True(r.Covered, $"{r}");
    }

    [Fact]
    public void Diagonal_corridor_requires_only_the_swept_volume_not_its_bounding_box()
    {
        var dir = P(1 / Math.Sqrt(2), 1 / Math.Sqrt(2), 0);
        var start = (P(-420, -420, -20), P(-380, -380, 20));
        // Chunks only along the diagonal band (|x - y| small): the corners of the swept AABB stay uncovered, which must not matter.
        var band = Tile(-64, 64, 32).Where(c => Math.Abs(c.Centre.X - c.Centre.Y) <= 48).ToList();
        Assert.True(ChunkCoverage.Check(start, dir, 1000, Asteroid, band).Covered);
        Assert.False(ChunkCoverage.InSwept(P(40, -40, 0), start, dir, 1000));
        Assert.True(ChunkCoverage.InSwept(P(0, 0, 0), start, dir, 1000));
    }

    [Fact]
    public void Rotated_chunks_are_tested_in_their_own_frame()
    {
        double c = Math.Cos(Math.PI / 4), s = Math.Sin(Math.PI / 4);
        double[] axes = [c, -s, 0, s, c, 0, 0, 0, 1];   // columns: local X = (c, s, 0), local Y = (-s, c, 0)
        var chunk = new ChunkCoverage.Chunk(P(0, 0, 0), P(10, 1, 10), axes);
        Assert.True(ChunkCoverage.Contains(chunk, P(7, 7, 0)));        // along local X
        Assert.False(ChunkCoverage.Contains(chunk, P(7, -7, 0)));      // along local Y, beyond its 1 m half extent
    }

    [Fact]
    public void A_grazing_corridor_is_still_sampled()
    {
        // The corridor clips the asteroid's bounds by 0.5 m: still sampled (finer), so a missing chunk there is no evidence.
        var start = (P(-520, 49.5, -20), P(-480, 89.5, 20));
        var r = ChunkCoverage.Check(start, P(1, 0, 0), 1000, Asteroid, []);
        Assert.True(r.Samples > 0);
        Assert.False(r.Covered);
        Assert.True(ChunkCoverage.Check(start, P(1, 0, 0), 1000, Asteroid, Tile(-64, 64, 32)).Covered);
    }

    [Fact]
    public void A_corridor_that_misses_the_bounds_needs_no_chunks()
    {
        var start = (P(-520, 200, -20), P(-480, 240, 20));
        var r = ChunkCoverage.Check(start, P(1, 0, 0), 1000, Asteroid, []);
        Assert.Equal(0, r.Samples);
    }

    [Fact]
    public void Deferral_keeps_the_room_to_brake_when_the_precise_answer_confirms_the_hit()
    {
        // Flight against a real obstacle 100 km ahead at Warp III whose precise answer arrives late: after the wait the ship can still brake.
        double speed = 30000, grace = RouteClearance.RefineGrace;
        var motion = new WarpMotion(speed, new WarpSettings(10, 1.5, 3), speed);
        double obstacle = 100_000;
        double defer = motion.Distance + RouteClearance.StopDistance(motion) + Margin + speed * grace;
        Assert.True(obstacle > defer);                                  // pending: not counted yet
        motion.Advance(grace);                                          // the wait runs out
        Assert.True(RouteClearance.Fits(motion, obstacle, Margin));     // and the ship still stops inside the corridor
    }

    [Fact]
    public void Unknown_failed_excluded_and_expired_segments_end_the_corridor()
    {
        var route = new RouteClearance(Offset, Margin);
        var segments = route.Extend(4 * RouteClearance.SegmentLength, double.PositiveInfinity, 0);
        Assert.Equal(4, segments.Count);
        Assert.Equal(0, route.ClearedEnd(0, 0));                 // nothing loaded: unknown
        foreach (var s in segments)
            RouteClearance.Loaded(s, 0);
        Assert.Equal(0, route.ClearedEnd(0, 0));                 // loaded but never swept
        foreach (var s in route.DueForQuery(0, 0).ToList())
            route.Verify(s, 0, 0, (_, _) => false);
        Assert.Equal(route.CoveredEnd, route.ClearedEnd(0, 0));
        Assert.Equal(route.CoveredEnd, route.ClearedEnd(0, RouteClearance.MaxAge));
        Assert.Equal(0, route.ClearedEnd(0, RouteClearance.MaxAge + 0.01));   // expired
        foreach (var s in route.DueForQuery(0, 1).ToList())
            route.Verify(s, 0, 1, (_, _) => false);
        RouteClearance.Fail(segments[2], "query threw");
        Assert.Equal(segments[2].Start, route.ClearedEnd(0, 1));
        RouteClearance.Exclude(segments[1], "planet");
        Assert.Equal(segments[1].Start, route.ClearedEnd(0, 1));
        RouteClearance.Loaded(segments[1], 1);                   // a failed or excluded segment never recovers
        Assert.Equal(SegmentState.Excluded, segments[1].State);
    }

    [Fact]
    public void Bisection_locates_the_first_hit_conservatively()
    {
        var route = new RouteClearance(Offset, Margin);
        var s = route.Extend(1, double.PositiveInfinity, 0).Single();
        RouteClearance.Loaded(s, 0);
        const double obstacle = 2500;
        int queries = 0;
        route.Verify(s, 0, 0, (a, b) => { queries++; return a <= obstacle && obstacle <= b; });
        Assert.InRange(s.BlockedAt, obstacle - RouteClearance.Resolution, obstacle);
        Assert.True(queries < 20);
        Assert.Equal(s.BlockedAt, route.ClearedEnd(0, 0));
        route.Verify(s, 0, 0.2, (_, _) => false);                // the obstacle moved away: clear again
        Assert.True(double.IsNaN(s.BlockedAt));
    }

    [Fact]
    public void Sweeps_never_start_inside_the_near_zone()
    {
        var route = new RouteClearance(Offset, Margin);
        var s = route.Extend(1, double.PositiveInfinity, 0).Single();
        RouteClearance.Loaded(s, 0);
        double progress = 1000;
        route.Verify(s, progress, 0, (a, _) => { Assert.True(a >= progress + Offset); return false; });
    }

    [Fact]
    public void Extend_respects_the_route_limit_and_never_rerequests()
    {
        var route = new RouteClearance(Offset, Margin);
        Assert.Equal(3, route.Extend(100000, 10000, 0).Count);
        Assert.Empty(route.Extend(100000, 10000, 1));
        Assert.Equal(2, route.Extend(100000, 20000, 1).Count);
        Assert.Equal(5 * RouteClearance.SegmentLength, route.CoveredEnd);
    }

    [Fact]
    public void Timeouts_fail_only_pending_segments()
    {
        var route = new RouteClearance(Offset, Margin);
        var segments = route.Extend(3 * RouteClearance.SegmentLength, double.PositiveInfinity, 0);
        RouteClearance.Loaded(segments[0], 1);
        var expired = route.Expire(RouteClearance.PreloadTimeout + 0.1);
        Assert.Equal([segments[1], segments[2]], expired);
        Assert.All(expired, s => Assert.Equal(SegmentState.Failed, s.State));
        Assert.Empty(route.Expire(100));
    }

    [Fact]
    public void Cleanup_hands_out_every_segment_exactly_once()
    {
        var route = new RouteClearance(Offset, Margin);
        var segments = route.Extend(5 * RouteClearance.SegmentLength, double.PositiveInfinity, 0);
        foreach (var s in segments.Take(3))
            RouteClearance.Loaded(s, 0);
        var behind = route.TakeBehind(2 * RouteClearance.SegmentLength + Offset + 1);
        Assert.Equal(segments.Take(2), behind);
        var rest = route.TakeAll();
        Assert.Equal(segments.Skip(2), rest);
        Assert.Empty(route.TakeAll());
        Assert.Empty(route.TakeBehind(1e9));
        Assert.Equal(0, route.ClearedEnd(0, 0) - route.CoveredEnd);   // nothing held: no proof beyond coverage
    }

    [Fact]
    public void Self_exclusion_offset_separates_every_later_sweep_position()
    {
        var random = new Random(7);
        for (int i = 0; i < 2000; i++)
        {
            var size = (X: random.NextDouble() * 200 + 0.5, Y: random.NextDouble() * 200 + 0.5, Z: random.NextDouble() * 200 + 0.5);
            var d = (X: random.NextDouble() * 2 - 1, Y: random.NextDouble() * 2 - 1, Z: random.NextDouble() * 2 - 1);
            if (i % 10 == 0)
                d = (1, 0, 0);
            double length = Math.Sqrt(d.X * d.X + d.Y * d.Y + d.Z * d.Z);
            if (length < 1e-3)
                continue;
            d = (d.X / length, d.Y / length, d.Z / length);
            double offset = RouteClearance.SelfExclusionOffset(size.X, size.Y, size.Z, d.X, d.Y, d.Z);
            Assert.True(double.IsFinite(offset));
            foreach (double t in new[] { offset, offset + 0.5, offset * 3, offset + 1e5 })
            {
                var min = (X: t * d.X, Y: t * d.Y, Z: t * d.Z);
                Assert.True(RouteClearance.Disjoint((0, 0, 0), size, min, (min.X + size.X, min.Y + size.Y, min.Z + size.Z)),
                    $"size {size} dir {d} t {t}");
            }
        }
        Assert.False(RouteClearance.Disjoint((0, 0, 0), (1, 1, 1), (1, 0, 0), (2, 1, 1)));   // touching overlaps
        Assert.True(double.IsPositiveInfinity(RouteClearance.SelfExclusionOffset(1, 1, 1, 0, 0, 0)));
    }

    [Theory]
    [InlineData(3000, double.PositiveInfinity)]
    [InlineData(3000, 600)]
    [InlineData(10000, 20000)]
    [InlineData(30000, 5000)]
    public void Engaged_at_the_native_limit_still_stops_short_of_an_obstacle(double speed, double obstacle)
    {
        var o = Fly(speed, obstacle, initial: 100);
        Assert.True(o.MinSlack >= -1e-6);
        if (double.IsPositiveInfinity(obstacle))
            Assert.True(o.Complete);
        else
            Assert.True(o.Distance + Margin <= obstacle + 1e-6, $"stopped at {o.Distance}");
    }

    // Phase 4C: the 1.5 s acceleration target. Clearance planning is unchanged; these runs are the validation.
    [Theory]
    [InlineData(3000, 1.5, 6)]
    [InlineData(10000, 1.5, 6)]
    [InlineData(30000, 1.5, 6)]
    [InlineData(30000, 1.5, 30)]   // 500 ms preload latency
    [InlineData(30000, 1.5, 33)]   // measured worst case, 550 ms
    [InlineData(30000, 5, 33)]
    public void Fast_acceleration_flies_clear_routes_without_false_braking(double speed, double acceleration, int latencyTicks)
    {
        var o = Fly(speed, double.PositiveInfinity, latencyTicks, acceleration: acceleration);
        Assert.True(o.Complete);
        Assert.Equal(0, o.Brakes);
        Assert.Equal(0, o.Stops);
        Assert.True(o.MinSlack >= 0, $"slack {o.MinSlack}");
        var reference = new WarpMotion(speed, new WarpSettings(10, acceleration, 3));
        Assert.Equal(RouteClearance.RouteEnd(reference), o.Distance, 6);
    }

    [Theory]
    [InlineData(3000, 400, 0)]
    [InlineData(3000, 9000, 0)]
    [InlineData(10000, 30000, 0)]
    [InlineData(30000, 5000, 0)]
    [InlineData(30000, 60000, 0)]
    [InlineData(30000, 150000, 0)]
    [InlineData(30000, 60000, 100)]   // engaged from native flight
    public void Fast_acceleration_stops_short_of_obstacles_with_margin(double speed, double obstacle, double initial)
    {
        var o = Fly(speed, obstacle, latencyTicks: 33, initial: initial, acceleration: 1.5);
        Assert.True(o.MinSlack >= -1e-6, $"slack {o.MinSlack}");
        Assert.True(o.Distance + Margin <= obstacle + 1e-6, $"stopped at {o.Distance}");
        Assert.Equal(0, o.Stops);
    }

    [Theory]
    [InlineData(3000)]
    [InlineData(30000)]
    public void Fast_acceleration_keeps_the_three_second_braking_ramp(double speed)
    {
        var motion = new WarpMotion(speed, new WarpSettings(10, 1.5, 3));
        motion.Advance(2);     // cruising
        Assert.Equal(speed, motion.Speed, 6);
        Assert.Equal(speed * 3 / 2, RouteClearance.StopDistance(motion), 6);
        motion.Brake();
        motion.Advance(1.5);
        Assert.Equal(speed / 2, motion.Speed, 6);   // smoothstep midpoint of the 3 s ramp
    }

    [Fact]
    public void Fast_acceleration_reaches_speed_in_the_configured_time_and_never_overshoots()
    {
        var motion = new WarpMotion(30000, new WarpSettings(10, 1.5, 3));
        double previous = 0;
        for (int i = 0; i < 90; i++)
        {
            motion.Advance(Dt);
            Assert.True(motion.Speed >= previous && motion.Speed <= 30000 + 1e-9);
            previous = motion.Speed;
        }
        Assert.Equal(30000, motion.Speed, 6);
    }

    [Theory]
    [InlineData(1.5, 1.5, false)]
    [InlineData(5, 5, false)]
    [InlineData(1.0, 1.5, true)]      // faster than validated: previous-profile floor
    [InlineData(0.1, 1.5, true)]
    [InlineData(double.NaN, 1.5, true)]
    [InlineData(500, 60, false)]
    public void Configured_acceleration_is_clamped_to_the_validated_range(double configured, double expected, bool clamped)
    {
        Assert.Equal(expected, WarpSettings.ValidatedAcceleration(configured, out bool wasClamped));
        Assert.Equal(clamped, wasClamped);
        Assert.Equal(WarpSettings.MinValidatedAcceleration, WarpSettings.Default.AccelerationSeconds);
    }

    [Fact]
    public void CommitWaitsUntilTheRampIsClear()
    {
        // 6.5-8 live: a re-aim at the end of the charge left one 4,096 m segment; Warp III engaged at 153 m/s and braked 0.2 s later
        var settings = WarpSettings.Default;
        var warpIII = new WarpMotion(30_000, settings, 153);
        Assert.Equal(ClearanceDecision.Proceed, RouteClearance.Plan(warpIII, 1.0 / 60, 4096, 375, out _));   // one step alone passed
        Assert.False(RouteClearance.ClearsAhead(warpIII, RouteClearance.CommitHorizon, 4096, 375));       // the ramp does not
        Assert.True(RouteClearance.ClearsAhead(warpIII, RouteClearance.CommitHorizon, 40_000, 375));
        // Warp I from rest still commits on the first segment, as before
        Assert.True(RouteClearance.ClearsAhead(new WarpMotion(3000, settings), RouteClearance.CommitHorizon, 4096, 375));
    }
}
