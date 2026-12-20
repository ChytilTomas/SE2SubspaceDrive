using V = SE2SubspaceDrive.ChunkCoverage.V;

namespace SE2SubspaceDrive;

/// <summary>Outcome of reading a voxel body's own data along the route corridor.</summary>
internal enum VoxelVerdict
{
    Clear,      // every sample that could put rock into the corridor was read and none is solid
    Rock,       // a solid sample lies in the protected corridor
    Unknown,    // data unavailable, read failed, budget or time exceeded: never treated as clear
}

/// <summary>Read access to one voxel storage at full detail (LOD 0), in storage sample coordinates.</summary>
internal interface IVoxelSource
{
    /// <summary>Storage size in samples; valid sample indices are 0..Size-1 on each axis.</summary>
    (int X, int Y, int Z) Size { get; }

    /// <summary>False only if the inclusive box surely holds no solid content (the engine's Intersect: never a false negative).</summary>
    bool MayContainRock((int X, int Y, int Z) min, (int X, int Y, int Z) max);

    /// <summary>
    /// Reads content of the inclusive box into <paramref name="content"/> (x fastest, then y, then z). Returns false if the data is
    /// unavailable. <paramref name="uniform"/>: the engine reported the whole box empty (0) or full (255) without filling the buffer.
    /// </summary>
    bool Read((int X, int Y, int Z) min, (int X, int Y, int Z) max, byte[] content, out byte? uniform);
}

/// <summary>
/// Positive evidence about rock in the swept route corridor from the voxel body's own data, independent of physics bodies.
/// <list type="bullet">
/// <item>Full detail only (LOD 0, what the physics colliders are built from): a coarser level samples the shape more sparsely and can
/// hide thin rock, so no conclusion rests on it.</item>
/// <item>Rock surface lies where the trilinear content crosses the iso level (127): rock at a point needs a cell corner at or above it,
/// and every corner of that cell lies within one cell diagonal (sqrt 3 voxels). The corridor is therefore inflated by that diagonal and
/// every sample in it is read: none solid proves the corridor clear; a solid one there is rock in the protected corridor.</item>
/// <item>The read is pruned by an octree split in storage space: nodes farther from the swept corridor than their own radius, and nodes
/// the engine's Intersect reports disjoint, are skipped; leaves are read whole. Children are visited in route order, so a direct hit
/// stops early. Budget and time limits end in Unknown.</item>
/// </list>
/// </summary>
internal static class VoxelCorridor
{
    public const byte Iso = 127;
    public const int Leaf = 16;                     // leaf edge in samples: 4,096 samples, one small read
    public const long MaxSamples = 8_000_000;       // read budget per check (samples)

    /// <summary>World to storage samples: s = M·w + T (M row-major, includes 1/voxel size). ToWorld is its inverse.</summary>
    public sealed class Frame
    {
        public readonly double[] M, Inv;
        public readonly V T;
        public readonly double VoxelSize;

        public Frame(double[] m, V t, double voxelSize)
        {
            M = m;
            T = t;
            VoxelSize = voxelSize;
            Inv = Invert(m);
        }

        public V ToStorage(V w) => Mul(M, w) + T;
        public V ToWorld(V s) => Mul(Inv, s - T);
    }

    public readonly record struct Result(VoxelVerdict Verdict, double RockAt, long Samples, long Read, int Nodes, int Leaves, string Why);

    /// <summary>
    /// Checks the corridor swept by <paramref name="start"/> along <paramref name="dir"/> for <paramref name="length"/> within the body's
    /// world bounds <paramref name="target"/>. <c>RockAt</c> of a Rock result is the route distance (from the start box
    /// centre) of the nearest solid sample in the first leaf that holds one (leaves are visited in route order: within about a leaf of the first rock).
    /// </summary>
    public static Result Check((V Min, V Max) start, V dir, double length, (V Min, V Max) target, Frame frame, IVoxelSource source,
        Func<bool>? timeUp = null, long maxSamples = MaxSamples, Func<bool>? cancelled = null)
    {
        if (Region(start, dir, length, target, frame, source.Size) is not { } region)
            return new(VoxelVerdict.Clear, double.NaN, 0, 0, 0, 0, "corridor misses the body's bounds or storage");
        var walk = new Walk(Inflate(start, frame), dir, length, frame, source, timeUp, maxSamples, cancelled);
        walk.Visit(region.Min, region.Max);
        var verdict = walk.Rock ? VoxelVerdict.Rock : walk.Why != null ? VoxelVerdict.Unknown : VoxelVerdict.Clear;
        return new(verdict, walk.RockAt, walk.Samples, walk.ReadSamples, walk.Nodes, walk.Leaves, walk.Why ?? (walk.Rock ? "solid sample in corridor" : "all samples empty"));
    }

    /// <summary>A cached result may be reused for the same segment unless its data changed since, or it was Unknown (read again).</summary>
    public static bool Reusable(VoxelVerdict? verdict, bool changed) => !changed && verdict != VoxelVerdict.Unknown;

    /// <summary>Whether a storage change (inclusive sample range) touches the checked region.</summary>
    public static bool Overlaps((int X, int Y, int Z) changeMin, (int X, int Y, int Z) changeMax, (int X, int Y, int Z) min, (int X, int Y, int Z) max) =>
        changeMin.X <= max.X && changeMax.X >= min.X && changeMin.Y <= max.Y && changeMax.Y >= min.Y && changeMin.Z <= max.Z && changeMax.Z >= min.Z;

    /// <summary>The corridor box inflated by one cell diagonal, so every sample that could put rock into the corridor is inside.</summary>
    public static (V Min, V Max) Inflate((V Min, V Max) start, Frame frame)
    {
        double pad = Math.Sqrt(3) * frame.VoxelSize + 1e-3;
        return (Add(start.Min, -pad), Add(start.Max, pad));
    }

    /// <summary>
    /// Inclusive storage sample range covering the inflated corridor within the body's bounds, clamped to the storage; null if the
    /// corridor misses the bounds or the storage. Also the range to pin before reading.
    /// </summary>
    public static ((int X, int Y, int Z) Min, (int X, int Y, int Z) Max)? Region((V Min, V Max) start, V dir, double length, (V Min, V Max) target,
        Frame frame, (int X, int Y, int Z) size)
    {
        var box = Inflate(start, frame);
        double pad = Math.Sqrt(3) * frame.VoxelSize + 1e-3;
        var swept = (Min: Min(box.Min, box.Min + Scale(dir, length)), Max: Max(box.Max, box.Max + Scale(dir, length)));
        var lo = Max(swept.Min, Add(target.Min, -pad));
        var hi = Min(swept.Max, Add(target.Max, pad));
        if (lo.X > hi.X || lo.Y > hi.Y || lo.Z > hi.Z)
            return null;
        var smin = new V(double.MaxValue, double.MaxValue, double.MaxValue);
        var smax = new V(double.MinValue, double.MinValue, double.MinValue);
        for (int c = 0; c < 8; c++)
        {
            var s = frame.ToStorage(new V((c & 1) == 0 ? lo.X : hi.X, (c & 2) == 0 ? lo.Y : hi.Y, (c & 4) == 0 ? lo.Z : hi.Z));
            smin = Min(smin, s);
            smax = Max(smax, s);
        }
        if (smax.X < 0 || smax.Y < 0 || smax.Z < 0 || smin.X > size.X - 1 || smin.Y > size.Y - 1 || smin.Z > size.Z - 1)
            return null;
        return ((Clamp(Math.Floor(smin.X), size.X), Clamp(Math.Floor(smin.Y), size.Y), Clamp(Math.Floor(smin.Z), size.Z)),
            (Clamp(Math.Ceiling(smax.X), size.X), Clamp(Math.Ceiling(smax.Y), size.Y), Clamp(Math.Ceiling(smax.Z), size.Z)));
    }

    private sealed class Walk((V Min, V Max) box, V dir, double length, Frame frame, IVoxelSource source, Func<bool>? timeUp, long maxSamples,
        Func<bool>? cancelled)
    {
        private readonly V _centre = Scale(box.Min + box.Max, 0.5);
        private byte[] _buffer = [];
        public bool Rock;
        public double RockAt = double.NaN;
        public string? Why;
        public long Samples, ReadSamples;
        public int Nodes, Leaves;

        public void Visit((int X, int Y, int Z) min, (int X, int Y, int Z) max)
        {
            if (Rock || Why != null)
                return;
            Nodes++;
            if ((Nodes & 63) == 0 && (timeUp?.Invoke() == true || cancelled?.Invoke() == true))
            {
                Why = cancelled?.Invoke() == true ? "cancelled" : "time limit";
                return;
            }
            // World sphere around the node (its sample cube) against the swept corridor.
            var cs = new V((min.X + max.X) / 2.0, (min.Y + max.Y) / 2.0, (min.Z + max.Z) / 2.0);
            double radius = 0.5 * Math.Sqrt(Sq(max.X - min.X) + Sq(max.Y - min.Y) + Sq(max.Z - min.Z)) * frame.VoxelSize + 1e-6;
            if (DistanceToSwept(frame.ToWorld(cs), box, dir, length) > radius)
                return;
            if (!source.MayContainRock(min, max))
                return;
            int ex = max.X - min.X + 1, ey = max.Y - min.Y + 1, ez = max.Z - min.Z + 1;
            if (ex <= Leaf && ey <= Leaf && ez <= Leaf)
            {
                ReadLeaf(min, max, ex, ey, ez);
                return;
            }
            // Split the longest axis; visit the half nearer the route start first.
            (int X, int Y, int Z) aMax = max, bMin = min;
            if (ex >= ey && ex >= ez) { int m = (min.X + max.X) / 2; aMax.X = m; bMin.X = m + 1; }
            else if (ey >= ez) { int m = (min.Y + max.Y) / 2; aMax.Y = m; bMin.Y = m + 1; }
            else { int m = (min.Z + max.Z) / 2; aMax.Z = m; bMin.Z = m + 1; }
            double ta = Along(min, aMax), tb = Along(bMin, max);
            if (ta <= tb) { Visit(min, aMax); Visit(bMin, max); }
            else { Visit(bMin, max); Visit(min, aMax); }
        }

        private double Along((int X, int Y, int Z) min, (int X, int Y, int Z) max) =>
            Dot(frame.ToWorld(new V((min.X + max.X) / 2.0, (min.Y + max.Y) / 2.0, (min.Z + max.Z) / 2.0)) - _centre, dir);

        private void ReadLeaf((int X, int Y, int Z) min, (int X, int Y, int Z) max, int ex, int ey, int ez)
        {
            int count = ex * ey * ez;
            if (ReadSamples + count > maxSamples)
            {
                Why = "read budget exceeded";
                return;
            }
            if (_buffer.Length < count)
                _buffer = new byte[count];
            Leaves++;
            ReadSamples += count;
            if (!source.Read(min, max, _buffer, out byte? uniform))
            {
                Why = "voxel data unavailable";
                return;
            }
            if (uniform is 0)
                return;
            for (int z = 0; z < ez; z++)
                for (int y = 0; y < ey; y++)
                    for (int x = 0; x < ex; x++)
                    {
                        var w = frame.ToWorld(new V(min.X + x, min.Y + y, min.Z + z));
                        if (!ChunkCoverage.InSwept(w, box, dir, length))
                            continue;
                        Samples++;
                        byte content = uniform ?? _buffer[x + ex * (y + ey * z)];
                        if (content < Iso)
                            continue;
                        Rock = true;                        // finish the leaf: report its nearest solid sample
                        RockAt = Math.Min(double.IsNaN(RockAt) ? double.MaxValue : RockAt, Dot(w - _centre, dir));
                    }
        }
    }

    /// <summary>Distance from p to the volume the box sweeps along dir for length (convex in the sweep parameter: golden search).</summary>
    public static double DistanceToSwept(V p, (V Min, V Max) box, V dir, double length)
    {
        double a = 0, b = length;
        double F(double t) => DistanceToBox(p - Scale(dir, t), box);
        const double g = 0.6180339887498949;
        double c = b - g * (b - a), d = a + g * (b - a), fc = F(c), fd = F(d);
        for (int i = 0; i < 60 && b - a > 1e-3; i++)
        {
            if (fc <= fd) { b = d; d = c; fd = fc; c = b - g * (b - a); fc = F(c); }
            else { a = c; c = d; fc = fd; d = a + g * (b - a); fd = F(d); }
        }
        return Math.Min(Math.Min(F(0), F(length)), Math.Min(fc, fd));
    }

    private static double DistanceToBox(V p, (V Min, V Max) box)
    {
        double dx = Math.Max(0, Math.Max(box.Min.X - p.X, p.X - box.Max.X));
        double dy = Math.Max(0, Math.Max(box.Min.Y - p.Y, p.Y - box.Max.Y));
        double dz = Math.Max(0, Math.Max(box.Min.Z - p.Z, p.Z - box.Max.Z));
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    private static int Clamp(double v, int size) => (int)Math.Clamp(v, 0, size - 1);
    private static double Sq(double v) => v * v;
    private static double Dot(V a, V b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    private static V Scale(V a, double s) => new(a.X * s, a.Y * s, a.Z * s);
    private static V Add(V a, double s) => new(a.X + s, a.Y + s, a.Z + s);
    private static V Min(V a, V b) => new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Min(a.Z, b.Z));
    private static V Max(V a, V b) => new(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), Math.Max(a.Z, b.Z));
    private static V Mul(double[] m, V v) => new(m[0] * v.X + m[1] * v.Y + m[2] * v.Z, m[3] * v.X + m[4] * v.Y + m[5] * v.Z, m[6] * v.X + m[7] * v.Y + m[8] * v.Z);

    private static double[] Invert(double[] m)
    {
        double a = m[0], b = m[1], c = m[2], d = m[3], e = m[4], f = m[5], g = m[6], h = m[7], i = m[8];
        double A = e * i - f * h, B = -(d * i - f * g), C = d * h - e * g;
        double det = a * A + b * B + c * C;
        if (Math.Abs(det) < 1e-18)
            throw new ArgumentException("singular storage frame");
        return
        [
            A / det, -(b * i - c * h) / det, (b * f - c * e) / det,
            B / det, (a * i - c * g) / det, -(a * f - c * d) / det,
            C / det, -(a * h - b * g) / det, (a * e - b * d) / det,
        ];
    }
}
