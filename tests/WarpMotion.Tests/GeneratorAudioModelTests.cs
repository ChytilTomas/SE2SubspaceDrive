using SE2SubspaceDrive;
using Xunit;

public class GeneratorAudioModelTests
{
    private const double Max = 100;

    [Theory]
    [InlineData(false, false, 50, 100, 5, "Off")]        // off or unpowered
    [InlineData(false, true, 50, 100, 5, "Off")]
    [InlineData(true, false, 50, 100, 5, "Charging")]    // working, gaining charge
    [InlineData(true, false, 100, 100, 0, "Idle")]       // full: stays visibly active, quiet
    [InlineData(true, true, 50, 100, 5, "Sustaining")]   // warp: charging suspended, but it carries the field
    [InlineData(true, true, 100, 100, 0, "Sustaining")]
    [InlineData(true, false, 50, 100, 0, "Idle")]        // no power to charge with
    [InlineData(true, false, 50, 100, -3, "Idle")]       // never a discharge sound
    [InlineData(true, false, 0, 0, 5, "Idle")]           // no capacity read
    public void Classify_follows_the_real_operating_state(bool working, bool suspended, double charge, double capacity, double flow, string expected) =>
        Assert.Equal(expected, GeneratorAudioModel.Classify(working, suspended, charge, capacity, flow).ToString());

    private const double Dt = 1 / 60.0;
    private static readonly GeneratorAudioModel.Profile[] Sizes = [GeneratorAudioModel.Compact, GeneratorAudioModel.Standard, GeneratorAudioModel.Capital];

    /// <summary>Runs sound and picture side by side on the same switch.</summary>
    private static void Run(GeneratorSequence sound, SingularityModel picture, double seconds, bool working, Action? each = null, GeneratorActivity activity = GeneratorActivity.Charging)
    {
        for (int i = 0; i < (int)Math.Round(seconds / Dt); i++)
        {
            sound.Step(Dt, working, activity);
            picture.Step((float)Dt, working, default);
            each?.Invoke();
        }
    }

    [Fact]
    public void A_full_cycle_follows_the_picture_and_ends_in_silence()
    {
        foreach (var p in Sizes)
        {
            var (s, m) = (new GeneratorSequence(p), new SingularityModel());
            Assert.False(s.Audible);
            Run(s, m, 5.7, true, () => Assert.Equal(GeneratorShot.Startup, s.Shot));
            Assert.Equal(1, m.Form);                                                      // formed: the start-up is at or near its hand-over
            Assert.InRange(p.Handover - s.Up, -0.2, 1.8);
            Run(s, m, 4, true);
            Assert.Equal((GeneratorShot.None, 1), (s.Shot, s.LoopGain), new Near());
            Run(s, m, 60, true, () => Assert.Equal(GeneratorShot.None, s.Shot));          // nothing restarts while it runs
            Run(s, m, 1, false, () => Assert.Equal(GeneratorShot.Shutdown, s.Shot));
            Assert.Equal(0, s.LoopGain, 3);
            Run(s, m, 3.9, false);
            Assert.False(m.Alive);
            Run(s, m, p.ShutdownSeconds - 4.8, false);
            Assert.False(s.Audible);
        }
    }

    private sealed class Near : IEqualityComparer<(GeneratorShot, double)>
    {
        public bool Equals((GeneratorShot, double) a, (GeneratorShot, double) b) => a.Item1 == b.Item1 && Math.Abs(a.Item2 - b.Item2) < 1e-6;
        public int GetHashCode((GeneratorShot, double) x) => 0;
    }

    [Fact]
    public void A_running_generator_is_joined_without_a_start_up()
    {
        var s = new GeneratorSequence(GeneratorAudioModel.Capital);
        s.Join(GeneratorActivity.Idle);
        for (int i = 0; i < 600; i++)
        {
            s.Step(Dt, true, GeneratorActivity.Idle);
            Assert.Equal(GeneratorShot.None, s.Shot);
            Assert.Equal(GeneratorAudioModel.IdleLevel, s.LoopGain, 6);
        }
    }

    [Fact]
    public void An_interrupted_start_up_reverses_and_goes_on_where_the_picture_is()
    {
        foreach (var p in Sizes)
        {
            var (s, m) = (new GeneratorSequence(p), new SingularityModel());
            Run(s, m, 0.8, true);
            Run(s, m, 0.2, false, () => Assert.Equal(GeneratorShot.None, s.Shot));        // hardly begun: it only fades
            (s, m) = (new GeneratorSequence(p), new SingularityModel());
            Run(s, m, 3, true);
            Run(s, m, 1, false, () => Assert.Equal(GeneratorShot.Shutdown, s.Shot));
            Assert.InRange(s.ShotGain, 0.8, 1);
            Run(s, m, 1, true);
            Assert.Equal(GeneratorShot.Startup, s.Shot);
            Assert.Equal(m.Form * SingularityModel.StartSeconds, s.Up, 1);                // not from the beginning: in step again
            Run(s, m, 8, true);
            Assert.Equal((GeneratorShot.None, 1), (s.Shot, s.LoopGain), new Near());
        }
    }

    [Fact]
    public void Switched_back_on_while_it_dissolves_the_loop_returns_without_a_second_start_up()
    {
        var (s, m) = (new GeneratorSequence(GeneratorAudioModel.Standard), new SingularityModel());
        s.Join(GeneratorActivity.Charging);
        m.Join(default);
        Run(s, m, 2, false);
        Run(s, m, 3, true, () => Assert.Equal(GeneratorShot.None, s.Shot));
        Assert.Equal(0, m.Fall);
        Assert.Equal(1, s.LoopGain, 6);
        Assert.Equal(1, s.LoopPitch, 6);
        Run(s, m, 5, false);                                                              // the chamber is empty: now it is a start again
        Run(s, m, 0.1, true, () => Assert.Equal(GeneratorShot.Startup, s.Shot));
        Assert.InRange(s.Up, 0.05, 0.15);
    }

    [Fact]
    public void Whatever_the_switching_the_loop_never_jumps_and_silence_follows()
    {
        var random = new Random(3);
        foreach (var p in Sizes)
        {
            var s = new GeneratorSequence(p);
            bool on = false;
            double last = 0, pitch = 1;
            for (int i = 0; i < 60000; i++)
            {
                if (random.Next(on ? 200 : 90) == 0)
                    on = !on;
                s.Step(Dt, on, (GeneratorActivity)random.Next(1, 4));
                Assert.InRange(Math.Abs(s.LoopGain - last), 0, 0.08);
                Assert.InRange(s.LoopGain, 0, 1);
                Assert.InRange(s.ShotGain, 0, 1);
                if (last > 0 && s.LoopGain > 0)
                    Assert.InRange(Math.Abs(s.LoopPitch - pitch), 0, 0.01);
                (last, pitch) = (s.LoopGain, s.LoopPitch);
            }
            for (int i = 0; i < 15 * 60; i++)
                s.Step(Dt, false, GeneratorActivity.Off);
            Assert.False(s.Audible);
        }
    }

    [Fact]
    public void Warp_keeps_a_generator_sounding_at_full_level()
    {
        var s = new GeneratorSequence(GeneratorAudioModel.Standard);
        s.Join(GeneratorActivity.Charging);
        for (int i = 0; i < 3600; i++)                                                    // charging, a warp, charging again: one loop, no step
        {
            s.Step(Dt, true, i is > 1200 and < 2400 ? GeneratorActivity.Sustaining : GeneratorActivity.Charging);
            Assert.Equal((GeneratorShot.None, 1), (s.Shot, s.LoopGain), new Near());
        }
        Assert.InRange(GeneratorAudioModel.IdleLevel, 0.3, 0.99);
        Assert.Equal(0, GeneratorAudioModel.Target(GeneratorActivity.Off));
    }

    [Fact]
    public void The_bigger_the_generator_the_further_and_heavier_its_sound()
    {
        foreach (var (small, big) in new[] { (Sizes[0], Sizes[1]), (Sizes[1], Sizes[2]) })
            Assert.True(small.Volume < big.Volume && small.MinDistance < big.MinDistance && small.MaxDistance < big.MaxDistance &&
                small.Handover < big.Handover && small.ShutdownSeconds < big.ShutdownSeconds);
        for (int i = 0; i < 50; i++)
            Assert.InRange(GeneratorAudioModel.Detune(i), 0.996f, 1.004f);
        Assert.Equal(4, Enumerable.Range(0, 4).Select(GeneratorAudioModel.Detune).Distinct().Count());
    }

    [Fact]
    public void Group_gain_keeps_the_combined_volume_bounded()
    {
        Assert.Equal(1, GeneratorAudioModel.GroupGain(0));
        Assert.Equal(1, GeneratorAudioModel.GroupGain(1));
        for (int n = 1; n <= 12; n++)
        {
            double weight = GeneratorAudioModel.Weight(10, Max);     // all near
            double gain = GeneratorAudioModel.GroupGain(n * weight);
            // n incoherent loops of equal level: power = n * gain^2 never exceeds one loop's (up to the voice cap)
            int voices = Math.Min(n, GeneratorAudioModel.MaxVoices);
            Assert.True(voices * gain * gain <= 1.0000001, $"n={n}");
        }
        Assert.Equal(1, GeneratorAudioModel.Weight(Max / 4, Max));
        Assert.Equal(0, GeneratorAudioModel.Weight(Max, Max));
        Assert.Equal(0, GeneratorAudioModel.Weight(Max * 3, Max));
    }

    [Fact]
    public void Voices_go_to_the_nearest_generators_inside_range_without_flapping()
    {
        var all = new List<(double, double, bool)> { (50, Max, false), (10, Max, false), (200, Max, false), (30, Max, false),
            (20, Max, false), (40, Max, false), (5, Max, false) };
        var voices = GeneratorAudioModel.ChooseVoices(all);
        Assert.Equal(new[] { 6, 1, 4, 3 }, voices);                          // 5 m, 10 m, 20 m, 30 m; the 200 m one is out of range
        Assert.Equal(GeneratorAudioModel.MaxVoices, voices.Count);

        // a playing voice is kept against a slightly nearer challenger, and just past the edge once playing
        var held = new List<(double, double, bool)> { (31, Max, true), (30, Max, false), (20, Max, false), (10, Max, false), (5, Max, false) };
        Assert.Contains(0, GeneratorAudioModel.ChooseVoices(held));
        Assert.DoesNotContain(1, GeneratorAudioModel.ChooseVoices(held));
        Assert.Empty(GeneratorAudioModel.ChooseVoices([(105, Max, false)]));
        Assert.Single(GeneratorAudioModel.ChooseVoices([(105, Max, true)]));
        Assert.Empty(GeneratorAudioModel.ChooseVoices([(111, Max, true)]));
    }
}
