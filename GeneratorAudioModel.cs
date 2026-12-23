namespace SE2SubspaceDrive;

/// <summary>What a generator is doing, for the ear.</summary>
internal enum GeneratorActivity : byte
{
    /// <summary>Not working: switched off, unpowered, not built or not functional. Silent once the rings have stopped.</summary>
    Off,
    /// <summary>Working but not gaining charge: full, or no power to charge with. The same loop, quieter.</summary>
    Idle,
    /// <summary>Working and actually gaining charge.</summary>
    Charging,
    /// <summary>Working in an engaged warp: charging is suspended, but the generator carries the field, so it sounds at full level.</summary>
    Sustaining,
}

/// <summary>What the server tells the client about one generator. Settled: it has been working for a while, so a client that first sees it now joins it.</summary>
internal readonly record struct GeneratorReport(GeneratorActivity Activity, bool Settled);

/// <summary>The sound of a transition, played when the block starts or stops working.</summary>
internal enum GeneratorShot : byte { None, Startup, Shutdown }

/// <summary>Pure rules of the generator block sounds (no game types). When what is heard: <see cref="GeneratorSequence"/>.</summary>
internal static class GeneratorAudioModel
{
    /// <summary>Loop level while working but not charging, relative to the charging loop (-4 dB).</summary>
    public const double IdleLevel = 0.63;

    /// <summary>Most generators sounding at once; further ones are silent until a voice frees up.</summary>
    public const int MaxVoices = 4;

    /// <summary>
    /// One size's sounds (audio/generator_[Name]_startup, _shutdown, _loop; tools/make-generator-audio-concepts.py, where the lengths come from):
    /// loudness, 3D distances (metres), the moment the start-up hands over to the loop, and the lengths of loop and shut-down (seconds).
    /// </summary>
    internal sealed record Profile(string Name, float Volume, float MinDistance, float MaxDistance, double Handover, double LoopSeconds, double ShutdownSeconds)
    {
        /// <summary>The loop's place when the start-up began: from here both run in phase, so the crossfade is one continuous sound.</summary>
        public double LoopAt(double startup) => (LoopSeconds - 7.5 - Handover + startup + LoopSeconds) % LoopSeconds;
    }

    /// <summary>The user's final trim after the in-game test: -2 dB on every size alike.</summary>
    public const float Trim = 0.794f;

    /// <summary>1.5 m Contained Singularity: intimate. 2.5 m Electromagnetic Stator: a solid local presence. 5 m Spacetime Resonance: carries furthest.</summary>
    public static readonly Profile Compact = new("compact", 0.75f * Trim, 2f, 40f, 5.6, 24, 5.4);
    public static readonly Profile Standard = new("standard", 0.95f * Trim, 3f, 60f, 6.2, 30, 6.6);
    public static readonly Profile Capital = new("capital", 1.20f * Trim, 6f, 120f, 7.4, 36, 9.4);

    /// <summary>A pitch of its own for each generator, at most 0.4 % off: several never lock into one phase (which would boom or thin out).</summary>
    public static float Detune(int index) => (float)(1 + 0.008 * (index * 0.6180339887498949 % 1 - 0.5));

    /// <summary>
    /// Server: the generator's state. Charging means the block is working, not suspended (warp), not full and its container has a
    /// positive charge flow right now; in warp it sustains the field; anything else that is working is idle.
    /// </summary>
    public static GeneratorActivity Classify(bool working, bool suspended, double charge, double capacity, double flowRate)
    {
        if (!working)
            return GeneratorActivity.Off;
        if (suspended)
            return GeneratorActivity.Sustaining;
        bool full = !(capacity > 0) || charge >= capacity - 1e-6;
        return !full && flowRate > 0 ? GeneratorActivity.Charging : GeneratorActivity.Idle;
    }

    /// <summary>The level the smoothed loop gain aims for.</summary>
    public static double Target(GeneratorActivity activity) => activity switch
    {
        GeneratorActivity.Charging or GeneratorActivity.Sustaining => 1,
        GeneratorActivity.Idle => IdleLevel,
        _ => 0,
    };

    /// <summary>
    /// How much one working generator adds to the mix: 1 within a quarter of its audible range, falling to 0 at the edge.
    /// Several generators share one generator's worth of loudness (their loops run at their own places and pitches, so they add as power).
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

/// <summary>
/// One generator's sounds over time, on the same clock as its picture (<see cref="SingularityModel"/>: 5.6 s to form, 4.8 s to dissolve, 2.4 s to
/// recover a dissolution cut short). A start-up hands over to the loop in phase; a shut-down takes over from the loop; a reversal continues
/// from where the picture is instead of playing the sequence again. Every gain is a ramp, so nothing cuts or jumps.
/// </summary>
internal sealed class GeneratorSequence(GeneratorAudioModel.Profile profile)
{
    /// <summary>Length of the crossfades baked into the files: start-up to loop, loop to shut-down.</summary>
    public const double Overlap = 1.2, Blend = 0.5;

    private bool _on;
    private double _fall, _since, _from, _strength;
    private double End => profile.Handover + Overlap;

    /// <summary>Seconds into the start-up; at the end of it the generator simply runs. Below zero: waiting for the picture to recover first.</summary>
    public double Up { get; private set; }
    /// <summary>Seconds into the shut-down.</summary>
    public double Down { get; private set; }
    /// <summary>The transition to hear now, and where in its file.</summary>
    public GeneratorShot Shot { get; private set; }
    public double ShotAt => Shot == GeneratorShot.Startup ? Up : Down;
    public double ShotSeconds => Shot == GeneratorShot.Startup ? End : profile.ShutdownSeconds;
    private double _loop, _level;

    public double LoopGain => _loop * _level;
    public double ShotGain => Shot switch { GeneratorShot.Startup => _level, GeneratorShot.Shutdown => _strength * _level, _ => 0 };
    /// <summary>A generator brought back while it dissolves runs up from a slightly lower pitch.</summary>
    public double LoopPitch => Shot == GeneratorShot.Startup ? 1 : 1 - 0.08 * Smooth(_fall);
    /// <summary>How long a sound that no longer applies takes to fade.</summary>
    public double FadeSeconds => _on ? Math.Max(0.6, _fall * SingularityModel.RecoverSeconds) : Blend;
    public bool Audible => _on || _loop > 0 || Shot != GeneratorShot.None;

    /// <summary>Running already when first seen: joined in the loop, never announced.</summary>
    public void Join(GeneratorActivity activity) =>
        (_on, Up, _fall, _loop, _from, _level) = (true, End, 0, 1, 1, GeneratorAudioModel.Target(activity));

    /// <summary>The start-up file is really at this place (the game may have hitched; the sound did not).</summary>
    public void Heard(double startup)
    {
        if (_on && Shot == GeneratorShot.Startup && startup > Up)
            Up = Math.Min(startup, End);
    }

    public void Step(double dt, bool working, GeneratorActivity activity)
    {
        if (working != _on)
            Turn(working);
        _since += dt;
        if (_on)
        {
            bool starting = Up < End;
            _fall = Math.Max(0, _fall - dt / SingularityModel.RecoverSeconds);
            if (starting)
                Up = Math.Min(End, Up + dt);
            Shot = Up >= 0 && Up < End ? GeneratorShot.Startup : GeneratorShot.None;
            _loop = starting ? Math.Clamp((Up - profile.Handover) / Overlap, 0, 1)     // in phase: linear against the file's linear fade-out
                : _from + (1 - _from) * Smooth(_since / _recover);
            if (Up >= profile.Handover)
                _level += (GeneratorAudioModel.Target(activity) - _level) * (1 - Math.Exp(-dt / 1.5));
            return;
        }
        if (Up > 0 && (_fall += dt / SingularityModel.StopSeconds) >= 1)
            (Up, _fall) = (0, 0);
        double fade = Math.Min(1, _since / Blend);
        _loop = _from * (1 - fade * fade);        // out of phase with the file: about equal power against its linear fade-in
        if (Shot == GeneratorShot.Shutdown && (Down += dt) >= profile.ShutdownSeconds)
            Shot = GeneratorShot.None;
    }

    private double _recover = 1;

    private void Turn(bool working)
    {
        double lag = _fall * SingularityModel.RecoverSeconds;
        (_on, _since, _from) = (working, 0, _loop);
        if (working)
        {
            if (Up <= 0)
                (Up, _level) = (0, 1);                         // from rest
            else if (Up >= profile.Handover)
                (Up, _recover) = (End, Math.Max(0.6, lag));    // it was running: the loop comes back with the picture
            else
                Up -= lag;                                     // the start-up goes on where it was, once the picture is back there
            return;
        }
        if (Up < End)
            Up = Math.Max(0, Up + lag);
        // Hardly anything had formed yet: the start-up just fades. Otherwise the shut-down, as strong as what there was.
        _strength = Up >= profile.Handover ? 1 : Smooth((Up - 0.9) / 2.1);
        Shot = _strength > 0.08 ? GeneratorShot.Shutdown : GeneratorShot.None;
        Down = _fall * SingularityModel.StopSeconds;
    }

    private static double Smooth(double x)
    {
        x = Math.Clamp(x, 0, 1);
        return x * x * (3 - 2 * x);
    }
}
