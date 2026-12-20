using SE2SubspaceDrive;
using Xunit;
using V = SE2SubspaceDrive.ChunkCoverage.V;

namespace WarpMotion.Tests;

/// <summary>Voxel-data route verification (VoxelCorridor): the body's own LOD 0 content along the swept corridor.</summary>
public class VoxelCorridorTests
{
    /// <summary>
    /// A storage whose samples are solid where <paramref name="solid"/> holds at the sample's world position. Intersect can be exact
    /// (true only if some sample in the box is solid) or always "maybe". Optional regions are unavailable.
    /// </summary>
    private sealed class Field(VoxelCorridor.Frame frame, (int X, int Y, int Z) size, Func<V, bool> solid, bool exactIntersect = true,
        Func<(int X, int Y, int Z), bool>? unavailable = null) : IVoxelSource
    {
        public int Reads;
        public (int X, int Y, int Z) Size => size;

        private bool Solid(int x, int y, int z) => solid(frame.ToWorld(new V(x, y, z)));

        public bool MayContainRock((int X, int Y, int Z) min, (int X, int Y, int Z) max)
        {
            if (!exactIntersect)
                return true;
            for (int z = min.Z; z <= max.Z; z++)
                for (int y = min.Y; y <= max.Y; y++)
                    for (int x = min.X; x <= max.X; x++)
                        if (Solid(x, y, z))
                            return true;
            return false;
        }

        public bool Read((int X, int Y, int Z) min, (int X, int Y, int Z) max, byte[] content, out byte? uniform)
        {
            Reads++;
            uniform = null;
            int ex = max.X - min.X + 1, ey = max.Y - min.Y + 1;
            for (int z = min.Z; z <= max.Z; z++)
                for (int y = min.Y; y <= max.Y; y++)
                    for (int x = min.X; x <= max.X; x++)
                    {
                        if (unavailable?.Invoke((x, y, z)) == true)
                            return false;
                        content[(x - min.X) + ex * ((y - min.Y) + ey * (z - min.Z))] = Solid(x, y, z) ? (byte)255 : (byte)0;
                    }
            return true;
        }
    }

    // A 512-sample storage of 1 m voxels centred on the world origin (axis-aligned), unless a frame is given.
    private static VoxelCorridor.Frame Axis(double voxel = 1, double half = 256) =>
        new([1 / voxel, 0, 0, 0, 1 / voxel, 0, 0, 0, 1 / voxel], new V(half, half, half), voxel);

    private static V P(double x, double y, double z) => new(x, y, z);
    private static readonly (V, V) Bounds = (P(-256, -256, -256), P(255, 255, 255));

    // Ship box 40 m (already inflated by the probe's lateral margin), starting 400 m before the origin, flying +X for 800 m.
    private static (V Min, V Max) Ship(double y = 0, double z = 0) => (P(-420, y - 20, z - 20), P(-380, y + 20, z + 20));
    private static readonly V East = P(1, 0, 0);

    private static Func<V, bool> Sphere(V c, double r) => p => Sq(p.X - c.X) + Sq(p.Y - c.Y) + Sq(p.Z - c.Z) <= r * r;
    private static double Sq(double v) => v * v;

    private static VoxelCorridor.Result Run((V, V) ship, Func<V, bool> solid, VoxelCorridor.Frame? frame = null, bool exact = true,
        Func<(int, int, int), bool>? unavailable = null, (V, V)? bounds = null)
    {
        frame ??= Axis();
        var field = new Field(frame, (512, 512, 512), solid, exact, unavailable);
        return VoxelCorridor.Check(ship, East, 800, bounds ?? Bounds, frame, field);
    }

    [Fact]
    public void Direct_course_into_an_asteroid_is_rock_at_its_surface()
    {
        var r = Run(Ship(), Sphere(P(0, 0, 0), 100));
        Assert.Equal(VoxelVerdict.Rock, r.Verdict);
        // The first rock on the route is the sphere's near surface, x = -100: 300 m from the corridor's start centre (x = -400).
        Assert.InRange(r.RockAt, 299, 316);                            // reported within a leaf (16 samples) of it
    }

    [Fact]
    public void Near_miss_inside_the_bounds_is_clear()
    {
        // The corridor (40 m box, centre 150 m off the axis) passes 30 m from a 100 m sphere, well inside the bounds.
        var r = Run(Ship(y: 150), Sphere(P(0, 0, 0), 100));
        Assert.Equal(VoxelVerdict.Clear, r.Verdict);                    // the engine's Intersect proves the whole region empty
        var read = Run(Ship(y: 150), Sphere(P(0, 0, 0), 100), exact: false);
        Assert.Equal(VoxelVerdict.Clear, read.Verdict);                 // without that proof, every corridor sample is read
        Assert.True(read.Samples > 0, "the clear verdict rests on samples read inside the corridor");
    }

    [Fact]
    public void Rock_touching_only_the_outer_edge_of_the_ship_corridor_is_rock()
    {
        // Centreline 118 m above the centre: clear by 18 m. The box's lower face (98 m) is 2 m inside the sphere.
        var r = Run(Ship(y: 118), Sphere(P(0, 0, 0), 100));
        Assert.Equal(VoxelVerdict.Rock, r.Verdict);
    }

    [Theory]
    [InlineData(0)]       // a one-sample plate across the corridor
    [InlineData(10)]      // ... crossing it 10 m off the axis
    [InlineData(19)]      // ... only at the very edge of the box
    public void Thin_rock_one_sample_thick_is_never_missed(double offset)
    {
        // A plate x = 0, 1 sample thick, only 3 m tall, at y = offset: present in no coarse sampling, present at LOD 0.
        Func<V, bool> plate = p => Math.Abs(p.X) < 0.5 && Math.Abs(p.Y - offset) <= 1.5 && Math.Abs(p.Z) <= 1.5;
        Assert.Equal(VoxelVerdict.Rock, Run(Ship(), plate).Verdict);
    }

    [Fact]
    public void Thin_rock_beyond_the_inflated_corridor_is_clear()
    {
        // 20 m box half height + sqrt(3) m inflation; a plate 25 m off the axis is outside.
        Func<V, bool> plate = p => Math.Abs(p.X) < 0.5 && Math.Abs(p.Y - 25) <= 1.5 && Math.Abs(p.Z) <= 1.5;
        Assert.Equal(VoxelVerdict.Clear, Run(Ship(), plate).Verdict);
    }

    [Fact]
    public void Rotated_translated_and_scaled_storage_gives_the_same_answers()
    {
        // Storage rotated 30 degrees about Z and 20 about X, 0.5 m voxels, origin moved: world geometry unchanged.
        double a = Math.PI / 6, b = Math.PI / 9;
        double[] rz = [Math.Cos(a), Math.Sin(a), 0, -Math.Sin(a), Math.Cos(a), 0, 0, 0, 1];
        double[] rx = [1, 0, 0, 0, Math.Cos(b), Math.Sin(b), 0, -Math.Sin(b), Math.Cos(b)];
        var m = Mul(rx, rz);
        for (int i = 0; i < 9; i++)
            m[i] /= 0.5;
        var frame = new VoxelCorridor.Frame(m, new V(256, 256, 256), 0.5);   // world origin maps to sample (256, 256, 256)
        var sphere = Sphere(P(0, 0, 0), 60);
        var bounds = (P(-128, -128, -128), P(128, 128, 128));
        Assert.Equal(VoxelVerdict.Rock, Run(Ship(), sphere, frame, bounds: bounds).Verdict);
        Assert.Equal(VoxelVerdict.Rock, Run(Ship(y: 78), sphere, frame, bounds: bounds).Verdict);   // edge: 2 m into the box
        Assert.Equal(VoxelVerdict.Clear, Run(Ship(y: 90), sphere, frame, bounds: bounds).Verdict);  // 10 m clearance
        // Round trip of the frame.
        var w = P(12.5, -7.25, 3);
        var back = frame.ToWorld(frame.ToStorage(w));
        Assert.Equal(w.X, back.X, 9);
        Assert.Equal(w.Y, back.Y, 9);
        Assert.Equal(w.Z, back.Z, 9);
    }

    private static double[] Mul(double[] a, double[] b)
    {
        var m = new double[9];
        for (int r = 0; r < 3; r++)
            for (int c = 0; c < 3; c++)
                m[r * 3 + c] = a[r * 3] * b[c] + a[r * 3 + 1] * b[3 + c] + a[r * 3 + 2] * b[6 + c];
        return m;
    }

    [Fact]
    public void Missing_voxel_data_is_unknown_never_clear()
    {
        // Near miss geometry, but part of the corridor's data cannot be read.
        var r = Run(Ship(y: 150), Sphere(P(0, 0, 0), 100), exact: false, unavailable: p => p.Item1 > 250);
        Assert.Equal(VoxelVerdict.Unknown, r.Verdict);
    }

    [Fact]
    public void A_loose_intersect_test_changes_cost_not_the_answer()
    {
        var exact = Run(Ship(y: 150), Sphere(P(0, 0, 0), 100));
        var loose = Run(Ship(y: 150), Sphere(P(0, 0, 0), 100), exact: false);
        Assert.Equal(VoxelVerdict.Clear, loose.Verdict);
        Assert.True(loose.Read >= exact.Read);
        Assert.Equal(VoxelVerdict.Rock, Run(Ship(y: 118), Sphere(P(0, 0, 0), 100), exact: false).Verdict);
    }

    [Fact]
    public void Only_the_corridor_is_read_not_the_whole_asteroid()
    {
        // A 100 m sphere is about 4.2 million samples; a near miss reads a small fraction of the storage.
        var r = Run(Ship(y: 150), Sphere(P(0, 0, 0), 100), exact: false);
        Assert.True(r.Read < 3_000_000, $"read {r.Read} samples");
    }

    [Fact]
    public void Time_limit_and_read_budget_end_in_unknown()
    {
        var frame = Axis();
        var field = new Field(frame, (512, 512, 512), Sphere(P(0, 0, 0), 100), exactIntersect: false);
        Assert.Equal(VoxelVerdict.Unknown, VoxelCorridor.Check(Ship(y: 150), East, 800, Bounds, frame, field, timeUp: () => true).Verdict);
        Assert.Equal(VoxelVerdict.Unknown, VoxelCorridor.Check(Ship(y: 150), East, 800, Bounds, frame, field, maxSamples: 10_000).Verdict);
        Assert.Equal(VoxelVerdict.Unknown, VoxelCorridor.Check(Ship(y: 150), East, 800, Bounds, frame, field, cancelled: () => true).Verdict);
    }

    [Fact]
    public void A_corridor_that_misses_the_bounds_reads_nothing()
    {
        var r = Run(Ship(y: 400), Sphere(P(0, 0, 0), 100));
        Assert.Equal(VoxelVerdict.Clear, r.Verdict);
        Assert.Equal(0, r.Read);
    }

    [Fact]
    public void Distance_to_the_swept_box()
    {
        var box = (P(-1, -1, -1), P(1, 1, 1));
        Assert.Equal(0, VoxelCorridor.DistanceToSwept(P(50, 0, 0), box, East, 100), 6);
        Assert.Equal(4, VoxelCorridor.DistanceToSwept(P(50, 5, 0), box, East, 100), 3);
        Assert.Equal(9, VoxelCorridor.DistanceToSwept(P(110, 0, 0), box, East, 100), 3);
        Assert.Equal(9, VoxelCorridor.DistanceToSwept(P(-10, 0, 0), box, East, 100), 3);
    }

    // ------------------------------------------------------------------ several bodies, cache

    [Theory]
    [InlineData((int)RouteEvidence.Complete, (int)RouteEvidence.Rock, (int)RouteEvidence.Rock)]          // one cleared asteroid does not hide another's rock
    [InlineData((int)RouteEvidence.Complete, (int)RouteEvidence.Pending, (int)RouteEvidence.Pending)]
    [InlineData((int)RouteEvidence.Complete, (int)RouteEvidence.Missing, (int)RouteEvidence.Missing)]    // ... nor another's missing data
    [InlineData((int)RouteEvidence.Pending, (int)RouteEvidence.Missing, (int)RouteEvidence.Missing)]
    [InlineData((int)RouteEvidence.Missing, (int)RouteEvidence.Rock, (int)RouteEvidence.Rock)]
    [InlineData((int)RouteEvidence.Complete, (int)RouteEvidence.Complete, (int)RouteEvidence.Complete)]
    public void Several_bodies_the_worst_evidence_wins(int a, int b, int expected)
    {
        Assert.Equal((RouteEvidence)expected, RouteClearance.Worse((RouteEvidence)a, (RouteEvidence)b));
        Assert.Equal((RouteEvidence)expected, RouteClearance.Worse((RouteEvidence)b, (RouteEvidence)a));
    }

    [Theory]
    [InlineData((int)VoxelVerdict.Clear, false, true)]
    [InlineData((int)VoxelVerdict.Rock, false, true)]
    [InlineData((int)VoxelVerdict.Unknown, false, false)]  // read again: data may have become available
    [InlineData((int)VoxelVerdict.Clear, true, false)]     // the asteroid changed (mined, edited): read again
    [InlineData((int)VoxelVerdict.Rock, true, false)]
    public void Cached_result_is_reused_only_while_valid(int verdict, bool changed, bool reusable) =>
        Assert.Equal(reusable, VoxelCorridor.Reusable((VoxelVerdict)verdict, changed));

    [Fact]
    public void A_running_check_is_kept_and_a_change_outside_its_region_does_not_invalidate_it()
    {
        Assert.True(VoxelCorridor.Reusable(null, false));
        Assert.True(VoxelCorridor.Overlaps((10, 10, 10), (12, 12, 12), (0, 0, 0), (10, 10, 10)));
        Assert.False(VoxelCorridor.Overlaps((11, 0, 0), (20, 5, 5), (0, 0, 0), (10, 10, 10)));
    }
}
