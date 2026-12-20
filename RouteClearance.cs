namespace SE2SubspaceDrive;

internal enum SegmentState { Requested, Loaded, Failed, Excluded }

internal enum ClearanceDecision { Proceed, Brake, Stop }

/// <summary>
/// What the precise (High) refinement says about a Low-precision (bounding box) hit. Only <see cref="None"/> after a refinement
/// means the stretch was positively cleared; <see cref="Pending"/> and <see cref="Unverified"/> keep the block until the ship
/// must brake for it; <see cref="Confirmed"/> counts at once.
/// </summary>
internal enum RefineState
{
    None,           // no block, or a block that needed no refinement
    Pending,        // the precise answer is still coming
    Unverified,     // the precise space answered "no hit" without evidence that it represented the obstruction (or the refinement failed)
    Confirmed,      // the precise space hits too, the body's own voxel data shows rock in the corridor, or a source refinement cannot clear
}

/// <summary>What is known about the Low-precision items behind a stretch after a precise miss (worst item wins).</summary>
internal enum RouteEvidence
{
    Complete,       // every item is represented in the precise space or positively cleared by its voxel data
    Pending,        // an item's voxel check is still running
    Missing,        // an item has no evidence (no counterpart, voxel data unavailable, or the items could not be read)
    Rock,           // an item's own voxel data shows rock in the corridor
}

/// <summary>One rolling probe segment: ship route distances [Start, End], preloaded and swept natively.</summary>
internal sealed class RouteSegment(int id, double start, double end, double issuedAt)
{
    public readonly int Id = id;
    public readonly double Start = start, End = end, IssuedAt = issuedAt;
    public SegmentState State = SegmentState.Requested;
    public double LoadedAt = double.NaN;
    public double VerifiedAt = double.NegativeInfinity;
    public double BlockedAt = double.NaN;   // first route distance not proven clear; NaN when clear
    public RefineState Refine;              // how far the precise refinement got with the block at BlockedAt
    public string? Failure;
    public object? Native;                  // game side: preload task and retained handle
}

/// <summary>
/// Phase 3 route clearance on plain data (unit-tested offline). Distances are along the route, measured
/// from the transit origin to the ship's reference position. The game side owns the native preloads and
/// answers sweep queries; this class decides what to request, what is proven clear and for how long.
/// Fail closed: a segment counts only while Loaded and freshly verified; anything requested, failed,
/// expired, excluded or blocked ends the cleared corridor at its first unproven distance.
/// </summary>
internal sealed class RouteClearance(double offset, double margin)
{
    public const double SegmentLength = 4096;   // about one procedural entity sector
    public const double MaxAge = 0.25;          // s: older sweep results do not count (moving ships)
    public const double RecheckInterval = 0.1;  // s: live re-query of retained segments
    public const double PreloadTimeout = 5;     // s: a preload still pending after this fails the segment
    public const double Lead = 1;               // s of travel at the capped speed requested beyond stopping
    public const double Resolution = 64;        // m: bisection step locating the first blocked distance
    public const double BaseMargin = 200;       // m beyond the stopping point, plus the self-exclusion offset
    public const double RefineGrace = 0.5;      // s of travel at the capped speed kept as spare room while an unproven Low-precision hit is not yet counted
    public const double RefineRetry = 0.5;      // s between refinement attempts for an unverified block

    /// <summary>Probe sweeps start this far ahead of the ship, so they never overlap its own bounds.</summary>
    public readonly double Offset = offset;
    /// <summary>Required clear distance beyond the stopping point.</summary>
    public readonly double Margin = margin;

    private readonly List<RouteSegment> _segments = [];
    private double _covered;
    private int _ids;

    public IReadOnlyList<RouteSegment> Segments => _segments;
    public double CoveredEnd => _covered;
    /// <summary>What ended the corridor at the last <see cref="ClearedEnd"/>: the block's refinement state, or None (coverage, load, age).</summary>
    public RefineState LimitRefine { get; private set; }

    /// <summary>Requests segments until coverage reaches min(want, limit). Returns the new ones.</summary>
    public List<RouteSegment> Extend(double want, double limit, double now)
    {
        var added = new List<RouteSegment>();
        double target = Math.Min(want, limit);
        while (_covered < target)
        {
            var segment = new RouteSegment(++_ids, _covered, _covered + SegmentLength, now);
            _segments.Add(segment);
            added.Add(segment);
            _covered = segment.End;
        }
        return added;
    }

    public static void Loaded(RouteSegment segment, double now)
    {
        if (segment.State != SegmentState.Requested)
            return;
        segment.State = SegmentState.Loaded;
        segment.LoadedAt = now;
    }

    public static void Fail(RouteSegment segment, string reason)
    {
        if (segment.State is SegmentState.Failed or SegmentState.Excluded)
            return;
        segment.State = SegmentState.Failed;
        segment.Failure = reason;
        segment.BlockedAt = segment.Start;
    }

    public static void Exclude(RouteSegment segment, string reason)
    {
        segment.State = SegmentState.Excluded;
        segment.Failure = reason;
        segment.BlockedAt = segment.Start;
    }

    /// <summary>Requested segments older than the timeout fail. Returns them; their tasks become orphans.</summary>
    public List<RouteSegment> Expire(double now)
    {
        var expired = _segments.Where(s => s.State == SegmentState.Requested && now - s.IssuedAt > PreloadTimeout).ToList();
        foreach (var segment in expired)
            Fail(segment, "preload timed out");
        return expired;
    }

    /// <summary>Loaded segments ahead of the near zone whose last sweep is older than the recheck interval.</summary>
    public IEnumerable<RouteSegment> DueForQuery(double progress, double now) =>
        _segments.Where(s => s.State == SegmentState.Loaded && s.End > progress + Offset && now - s.VerifiedAt >= RecheckInterval);

    /// <summary>
    /// Sweeps the part of the segment beyond the near zone. <paramref name="hit"/> answers whether a native
    /// sweep of the ship bounds from route distance a to b hits anything; it may throw (caller fails the
    /// segment). A hit is located by bisection on a grid fixed to the segment (so the result does not
    /// jitter as the near zone moves); BlockedAt is the end of the last sweep proven clear.
    /// </summary>
    public void Verify(RouteSegment segment, double progress, double now, Func<double, double, bool> hit)
    {
        double from = Math.Max(segment.Start, progress + Offset);
        segment.BlockedAt = double.NaN;
        if (from < segment.End && hit(from, segment.End))
        {
            double lo = segment.Start, hi = segment.End;
            while (hi - lo > Resolution)
            {
                double mid = (lo + hi) / 2;
                // A half inside the near zone is not swept (self-exclusion); the corridor end is then
                // inside the near zone anyway, which stops or brakes the ship.
                if (mid > from && hit(Math.Max(lo, from), mid))
                    hi = mid;
                else
                    lo = mid;
            }
            segment.BlockedAt = lo;
        }
        segment.VerifiedAt = now;
    }

    /// <summary>
    /// End of the contiguous corridor proven clear and fresh, from the near zone onward. The near zone
    /// (progress to progress + Offset) is the tick-local physics sweep's job; it is never counted beyond.
    /// </summary>
    public double ClearedEnd(double progress, double now, double deferBefore = double.NegativeInfinity)
    {
        double near = progress + Offset;
        LimitRefine = RefineState.None;
        foreach (var s in _segments)
        {
            if (s.End <= near)
                continue;
            if (s.State != SegmentState.Loaded)
                return s.Start;
            if (now - s.VerifiedAt > MaxAge)
                return s.Start;
            if (!double.IsNaN(s.BlockedAt))
            {
                // A Low-precision hit is a voxel body's whole bounding box (an asteroid beside the route). While its refinement is
                // pending or unverified and the hit is still far enough ahead that braking stays possible with spare room (deferBefore),
                // it is not counted and refinement continues; once the room is used up it counts, whatever the refinement says.
                // Only a positive clearance (BlockedAt NaN) ever lets the ship past it.
                if (s.Refine is RefineState.Pending or RefineState.Unverified && s.BlockedAt > deferBefore)
                    continue;
                LimitRefine = s.Refine;
                return s.BlockedAt;
            }
        }
        return _covered;
    }

    /// <summary>
    /// The verdict for a stretch whose Low-precision sweep hit: <paramref name="preciseHit"/> null while no precise space is held;
    /// <paramref name="evidence"/> whether every Low-precision hit on the stretch is represented in the precise space (the same
    /// query, or a voxel body whose materialised physics chunks cover its part of the corridor). A precise "no hit" alone never clears.
    /// </summary>
    public static RefineState Judge(bool lowHit, bool? preciseHit, RouteEvidence evidence, bool refineFailed = false) =>
        !lowHit ? RefineState.None :
        refineFailed ? RefineState.Unverified :
        preciseHit is null ? RefineState.Pending :
        preciseHit == true || evidence == RouteEvidence.Rock ? RefineState.Confirmed :
        evidence switch { RouteEvidence.Complete => RefineState.None, RouteEvidence.Pending => RefineState.Pending, _ => RefineState.Unverified };

    /// <summary>The worse of two evidence states: rock outranks missing data, which outranks a running check.</summary>
    public static RouteEvidence Worse(RouteEvidence a, RouteEvidence b) => (RouteEvidence)Math.Max((int)a, (int)b);

    /// <summary>Segments the ship has fully passed. Removed from the route; the caller disposes them.</summary>
    public List<RouteSegment> TakeBehind(double progress)
    {
        var behind = _segments.Where(s => s.End < progress - Offset && s.State != SegmentState.Requested).ToList();
        _segments.RemoveAll(behind.Contains);
        return behind;
    }

    /// <summary>Every remaining segment, for release at the end of the transit.</summary>
    public List<RouteSegment> TakeAll()
    {
        var all = _segments.ToList();
        _segments.Clear();
        return all;
    }

    /// <summary>How far ahead to request: stopping distance and lead time at the capped speed, plus margin.</summary>
    public double Want(double progress, double cappedSpeed, double decelerationSeconds) =>
        progress + Offset + cappedSpeed * (decelerationSeconds / 2 + Lead) + Margin;

    // ------------------------------------------------------------------ motion against the corridor

    /// <summary>Distance the profile still travels if braking now (exact for the smoothstep ramp).</summary>
    public static double StopDistance(WarpMotion motion)
    {
        double from = motion.Distance;
        motion.Brake();
        motion.Advance(1e9);
        return motion.Distance - from;
    }

    /// <summary>Distance at which the current profile ends if nothing changes.</summary>
    public static double RouteEnd(WarpMotion motion)
    {
        motion.Advance(1e9);
        return motion.Distance;
    }

    public static bool Fits(in WarpMotion motion, double clearedEnd, double margin) =>
        motion.Distance + StopDistance(motion) + margin <= clearedEnd;

    /// <summary>6.5-8: seconds of the profile that must stay clear before a commit (one route segment load, with room).</summary>
    public const double CommitHorizon = 0.5;

    /// <summary>
    /// 6.5-8 commit gate: the profile <paramref name="horizon"/> seconds ahead can still stop inside the corridor. Distance
    /// plus stopping distance only grows while accelerating, so the end of the horizon is the binding point.
    /// </summary>
    public static bool ClearsAhead(in WarpMotion current, double horizon, double clearedEnd, double margin)
    {
        var ahead = current;
        ahead.Advance(horizon);
        return Fits(ahead, clearedEnd, margin);
    }

    /// <summary>
    /// The step to take this tick. Proceed with the normal profile if it can still stop inside the corridor;
    /// otherwise brake now if that fits; otherwise stop where the ship is (kinematic, no further move).
    /// </summary>
    public static ClearanceDecision Plan(in WarpMotion current, double seconds, double clearedEnd, double margin, out WarpMotion next)
    {
        next = current;
        next.Advance(seconds);
        if (Fits(next, clearedEnd, margin))
            return ClearanceDecision.Proceed;
        if (!current.Braking)
        {
            next = current;
            next.Brake();
            next.Advance(seconds);
            if (Fits(next, clearedEnd, margin))
                return ClearanceDecision.Brake;
        }
        next = current;
        return ClearanceDecision.Stop;
    }

    // ------------------------------------------------------------------ self-exclusion geometry

    /// <summary>
    /// Smallest translation t along the unit direction after which an axis-aligned box of this size is
    /// separated from its own starting position by at least 1 m on some axis. The gap only grows for any
    /// t' ≥ t, so every later sweep position is disjoint too. Infinite for a degenerate direction.
    /// </summary>
    public static double SelfExclusionOffset(double sizeX, double sizeY, double sizeZ, double dirX, double dirY, double dirZ)
    {
        double best = double.PositiveInfinity;
        if (Math.Abs(dirX) > 1e-9) best = Math.Min(best, (sizeX + 1) / Math.Abs(dirX));
        if (Math.Abs(dirY) > 1e-9) best = Math.Min(best, (sizeY + 1) / Math.Abs(dirY));
        if (Math.Abs(dirZ) > 1e-9) best = Math.Min(best, (sizeZ + 1) / Math.Abs(dirZ));
        return best;
    }

    /// <summary>Strict separation of two boxes given as min and max corners (touching counts as overlap).</summary>
    public static bool Disjoint((double X, double Y, double Z) aMin, (double X, double Y, double Z) aMax,
        (double X, double Y, double Z) bMin, (double X, double Y, double Z) bMax) =>
        aMax.X < bMin.X || bMax.X < aMin.X || aMax.Y < bMin.Y || bMax.Y < aMin.Y || aMax.Z < bMin.Z || bMax.Z < aMin.Z;
}

/// <summary>
/// Evidence that a precise (High) space represented a voxel body along the route: the body's materialised physics chunks must cover
/// every point of the swept corridor inside the body's bounds. Plain geometry, unit-tested offline. Boxes are (min, max) corners,
/// chunks are oriented boxes sharing the body's orientation (columns of <c>Axes</c> are the box axes in world space).
/// </summary>
internal static class ChunkCoverage
{
    public readonly record struct V(double X, double Y, double Z)
    {
        public static V operator -(V a, V b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static V operator +(V a, V b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public double this[int i] => i == 0 ? X : i == 1 ? Y : Z;
    }

    /// <summary>A chunk: centre, half extents and the 3x3 rotation (row-major; column j is local axis j in world space).</summary>
    public readonly record struct Chunk(V Centre, V Half, double[] Axes);

    public readonly record struct Result(int Samples, int Uncovered, bool Truncated, double Spacing)
    {
        public bool Covered => !Truncated && Samples > 0 && Uncovered == 0;
    }

    public const int MaxSamples = 200_000;

    /// <summary>
    /// Samples the part of the corridor (box <paramref name="start"/> swept by <paramref name="dir"/> x <paramref name="length"/>)
    /// inside <paramref name="target"/> on a grid no coarser than half the smallest chunk edge, so a missing chunk cannot hide between
    /// samples; a sliver thinner than the grid is sampled again finer. Every sample must lie in some chunk.
    /// </summary>
    public static Result Check((V Min, V Max) start, V dir, double length, (V Min, V Max) target, IReadOnlyList<Chunk> chunks)
    {
        var swept = (Min: Min(start.Min, Add(start.Min, dir, length)), Max: Max(start.Max, Add(start.Max, dir, length)));
        var lo = Max(swept.Min, target.Min);
        var hi = Min(swept.Max, target.Max);
        if (lo.X > hi.X || lo.Y > hi.Y || lo.Z > hi.Z)
            return new(0, 0, false, 0);                     // the corridor does not reach the body: nothing to cover
        double edge = double.PositiveInfinity;
        foreach (var c in chunks)
            edge = Math.Min(edge, 2 * Math.Min(c.Half.X, Math.Min(c.Half.Y, c.Half.Z)));
        double spacing = double.IsFinite(edge) ? Math.Clamp(edge / 2, 0.25, 32) : 8;
        var index = new Index(chunks);
        var result = Sample(start, dir, length, lo, hi, index, spacing);
        for (int refine = 0; result.Samples == 0 && !result.Truncated && refine < 3; refine++)
            result = Sample(start, dir, length, lo, hi, index, spacing /= 4);
        return result;
    }

    /// <summary>Chunks bucketed by their world bounds on a grid of the largest chunk diameter: a sample tests only its own cell.</summary>
    private sealed class Index
    {
        private readonly IReadOnlyList<Chunk> _chunks;
        private readonly Dictionary<(long, long, long), List<int>> _cells = [];
        private readonly double _cell = 1;

        public Index(IReadOnlyList<Chunk> chunks)
        {
            _chunks = chunks;
            foreach (var c in chunks)
                _cell = Math.Max(_cell, 2 * Math.Sqrt(c.Half.X * c.Half.X + c.Half.Y * c.Half.Y + c.Half.Z * c.Half.Z));
            for (int n = 0; n < chunks.Count; n++)
            {
                var c = chunks[n];
                double r = _cell / 2;
                var a = Cell(new V(c.Centre.X - r, c.Centre.Y - r, c.Centre.Z - r));
                var b = Cell(new V(c.Centre.X + r, c.Centre.Y + r, c.Centre.Z + r));
                for (long x = a.Item1; x <= b.Item1; x++)
                    for (long y = a.Item2; y <= b.Item2; y++)
                        for (long z = a.Item3; z <= b.Item3; z++)
                        {
                            if (!_cells.TryGetValue((x, y, z), out var list))
                                _cells[(x, y, z)] = list = [];
                            list.Add(n);
                        }
            }
        }

        private (long, long, long) Cell(V p) => ((long)Math.Floor(p.X / _cell), (long)Math.Floor(p.Y / _cell), (long)Math.Floor(p.Z / _cell));

        public bool Covers(V p)
        {
            if (!_cells.TryGetValue(Cell(p), out var list))
                return false;
            foreach (int n in list)
                if (Contains(_chunks[n], p))
                    return true;
            return false;
        }
    }

    private static Result Sample((V Min, V Max) start, V dir, double length, V lo, V hi, Index index, double spacing)
    {
        int nx = Steps(lo.X, hi.X, spacing), ny = Steps(lo.Y, hi.Y, spacing), nz = Steps(lo.Z, hi.Z, spacing);
        if ((long)nx * ny * nz > MaxSamples)
            return new(0, 0, true, spacing);
        int samples = 0, uncovered = 0;
        for (int i = 0; i < nx; i++)
            for (int j = 0; j < ny; j++)
                for (int k = 0; k < nz; k++)
                {
                    var p = new V(At(lo.X, hi.X, i, nx), At(lo.Y, hi.Y, j, ny), At(lo.Z, hi.Z, k, nz));
                    if (!InSwept(p, start, dir, length))
                        continue;
                    samples++;
                    if (!index.Covers(p))
                        uncovered++;
                }
        return new(samples, uncovered, false, spacing);
    }

    /// <summary>Whether p lies in the volume the box sweeps: some t in [0, length] puts p - t·dir inside the start box.</summary>
    public static bool InSwept(V p, (V Min, V Max) box, V dir, double length)
    {
        double t0 = 0, t1 = length;
        for (int a = 0; a < 3; a++)
        {
            double d = dir[a], lo = box.Min[a], hi = box.Max[a], x = p[a];
            if (Math.Abs(d) < 1e-12)
            {
                if (x < lo || x > hi)
                    return false;
                continue;
            }
            double ta = (x - hi) / d, tb = (x - lo) / d;
            if (ta > tb)
                (ta, tb) = (tb, ta);
            t0 = Math.Max(t0, ta);
            t1 = Math.Min(t1, tb);
            if (t0 > t1)
                return false;
        }
        return true;
    }

    public static bool Contains(in Chunk c, V p)
    {
        var d = p - c.Centre;
        for (int j = 0; j < 3; j++)
        {
            double local = d.X * c.Axes[j] + d.Y * c.Axes[3 + j] + d.Z * c.Axes[6 + j];
            if (Math.Abs(local) > c.Half[j] + 1e-6)
                return false;
        }
        return true;
    }

    private static int Steps(double lo, double hi, double spacing) => Math.Max(1, (int)Math.Ceiling((hi - lo) / spacing)) + 1;
    private static double At(double lo, double hi, int i, int n) => n == 1 ? (lo + hi) / 2 : lo + (hi - lo) * i / (n - 1);
    private static V Add(V a, V d, double t) => new(a.X + d.X * t, a.Y + d.Y * t, a.Z + d.Z * t);
    private static V Min(V a, V b) => new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Min(a.Z, b.Z));
    private static V Max(V a, V b) => new(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), Math.Max(a.Z, b.Z));
}
