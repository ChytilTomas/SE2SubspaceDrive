namespace SE2SubspaceDrive;

/// <summary>What a generator is doing, for the ear.</summary>
internal enum GeneratorActivity : byte
{
    /// <summary>Not working: switched off, unpowered, not built or not functional. Silent once the rings have stopped.</summary>
    Off,
    /// <summary>Working but not gaining charge: full, charging suspended (warp), or no power to charge with. A quiet hum.</summary>
    Idle,
    /// <summary>Working and actually gaining charge.</summary>
    Charging,
}

/// <summary>One of the three primary sounds, played when the block starts or stops working.</summary>
internal enum GeneratorShot : byte { None, Startup, Shutdown }

/// <summary>
/// Pure rules of the generator block sounds (no game types). The sounds follow the block's Working state exactly like its native
/// core particles and ring rotation do, so a <see cref="Spin"/> model with the rings' own ramp times stands in for the ring speed.
/// </summary>
internal static class GeneratorAudioModel
{
    /// <summary>Ring animation of the block (mod: AngularSpeed 300 at most, speedup 120 and slowdown 80 per second).</summary>
    public const double SpinUpSeconds = 2.5, SpinDownSeconds = 3.75;

    /// <summary>Loop level while working but not charging, relative to the charging loop.</summary>
    public const double IdleLevel = 0.28;

    /// <summary>Most loops sounding at once; further generators are silent until a voice frees up.</summary>
    public const int MaxVoices = 4;

    /// <summary>Spin fractions that decide whether a one-shot is worth playing (a quick off/on does not replay the sounds).</summary>
    private const double StartupBelow = 0.2, ShutdownAbove = 0.2;

    /// <summary>Per block size: pitch of every sound, loudness of the loop and the one-shots, 3D distances (metres).</summary>
    internal readonly record struct Profile(float Pitch, float LoopVolume, float ShotVolume, float MinDistance, float MaxDistance);

    /// <summary>Standard (2.5 m): higher and lighter. Capital (5 m): lower, heavier, carries further.</summary>
    public static readonly Profile Standard = new(1.08f, 0.80f, 0.75f, 3f, 60f);
    public static readonly Profile Capital = new(0.90f, 1.00f, 1.00f, 6f, 120f);

    /// <summary>
    /// Server: the generator's state. Charging means the block is working, not suspended (warp), not full and its container has a
    /// positive charge flow right now; anything else that is working is idle.
    /// </summary>
    public static GeneratorActivity Classify(bool working, bool suspended, double charge, double capacity, double flowRate)
    {
        if (!working)
            return GeneratorActivity.Off;
        bool full = !(capacity > 0) || charge >= capacity - 1e-6;
        return !suspended && !full && flowRate > 0 ? GeneratorActivity.Charging : GeneratorActivity.Idle;
    }

    /// <summary>Ring-speed stand-in: rises over the spin-up time while working, falls over the spin-down time otherwise.</summary>
    public static double Spin(double spin, bool working, double dt) =>
        Math.Clamp(spin + (working ? dt / SpinUpSeconds : -dt / SpinDownSeconds), 0, 1);

    /// <summary>The one-shot to start on this frame, if any. Only a real edge of the working state counts, and only from near rest.</summary>
    public static GeneratorShot Edge(bool wasWorking, bool working, double spin)
    {
        if (!wasWorking && working && spin < StartupBelow)
            return GeneratorShot.Startup;
        if (wasWorking && !working && spin > ShutdownAbove)
            return GeneratorShot.Shutdown;
        return GeneratorShot.None;
    }

    /// <summary>The level the smoothed loop gain aims for.</summary>
    public static double Target(GeneratorActivity activity) => activity switch
    {
        GeneratorActivity.Charging => 1,
        GeneratorActivity.Idle => IdleLevel,
        _ => 0,
    };

    /// <summary>Loop loudness: the activity level, faded in and out with the ring speed (the hum dies as the rings stop).</summary>
    public static double LoopGain(double level, double spin) => level * Math.Pow(spin, 1.5);

    /// <summary>Loop pitch: the size's pitch, a little lower while the rings are slow.</summary>
    public static double LoopPitch(double sizePitch, double spin) => sizePitch * (0.82 + 0.18 * spin);

    /// <summary>
    /// How much one working generator adds to the mix: 1 within a quarter of its audible range, falling to 0 at the edge.
    /// Several generators share one generator's worth of loudness (their loops are started at random offsets, so they add as power).
    /// </summary>
    public static double Weight(double distance, double maxDistance) =>
        Math.Clamp((maxDistance - distance) / (0.75 * maxDistance), 0, 1);

    /// <summary>Gain every voice gets when the weights of all working generators add up to <paramref name="weightSum"/>.</summary>
    public static double GroupGain(double weightSum) => weightSum <= 1 ? 1 : 1 / Math.Sqrt(weightSum);

    /// <summary>
    /// The generators that get a loop voice: inside their audible range (a little more once playing, so a voice does not flap at
    /// the edge), nearest first, a playing one favoured over a challenger at equal distance. Returns indexes into the input.
    /// </summary>
    public static List<int> ChooseVoices(IReadOnlyList<(double Distance, double MaxDistance, bool Playing)> candidates, int maxVoices = MaxVoices)
    {
        var order = new List<(double Rank, int Index)>();
        for (int i = 0; i < candidates.Count; i++)
        {
            var (d, max, playing) = candidates[i];
            if (d < (playing ? max * 1.1 : max))
                order.Add((playing ? d * 0.8 : d, i));
        }
        order.Sort((a, b) => a.Rank != b.Rank ? a.Rank.CompareTo(b.Rank) : a.Index.CompareTo(b.Index));
        return order.Take(maxVoices).Select(o => o.Index).ToList();
    }
}
