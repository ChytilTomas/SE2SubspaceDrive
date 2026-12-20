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
    [InlineData(true, true, 50, 100, 5, "Idle")]         // warp: charging suspended even if the container still reports flow
    [InlineData(true, false, 50, 100, 0, "Idle")]        // no power to charge with
    [InlineData(true, false, 50, 100, -3, "Idle")]       // never a discharge sound
    [InlineData(true, false, 0, 0, 5, "Idle")]           // no capacity read
    public void Classify_follows_the_real_operating_state(bool working, bool suspended, double charge, double capacity, double flow, string expected) =>
        Assert.Equal(expected, GeneratorAudioModel.Classify(working, suspended, charge, capacity, flow).ToString());

    [Fact]
    public void Spin_takes_the_ring_ramp_times_and_stays_in_range()
    {
        double spin = 0;
        for (int i = 0; i < 250; i++)
            spin = GeneratorAudioModel.Spin(spin, true, 0.01);
        Assert.Equal(1, spin, 6);                                 // 2.5 s up
        for (int i = 0; i < 187; i++)
            spin = GeneratorAudioModel.Spin(spin, false, 0.02);   // 3.74 s down: not quite stopped
        Assert.InRange(spin, 0.001, 0.01);
        spin = GeneratorAudioModel.Spin(spin, false, 0.02);
        Assert.Equal(0, spin);
        Assert.Equal(1, GeneratorAudioModel.Spin(1, true, 5));
    }

    [Fact]
    public void Disabled_generator_is_completely_silent_once_the_rings_stop()
    {
        double spin = 1, level = 1;
        for (int i = 0; i < 400; i++)                              // off for 4 s
        {
            spin = GeneratorAudioModel.Spin(spin, false, 0.01);
            level += (GeneratorAudioModel.Target(GeneratorActivity.Off) - level) * (1 - Math.Exp(-0.01 / 0.7));
        }
        Assert.Equal(0, spin);
        Assert.Equal(0, GeneratorAudioModel.LoopGain(level, spin));
        Assert.Equal(0, GeneratorAudioModel.Target(GeneratorActivity.Off));
    }

    [Fact]
    public void Edge_announces_only_real_transitions_from_rest()
    {
        Assert.Equal(GeneratorShot.Startup, GeneratorAudioModel.Edge(false, true, 0));
        Assert.Equal(GeneratorShot.Shutdown, GeneratorAudioModel.Edge(true, false, 1));
        Assert.Equal(GeneratorShot.None, GeneratorAudioModel.Edge(true, true, 1));       // no restart on every update
        Assert.Equal(GeneratorShot.None, GeneratorAudioModel.Edge(false, false, 0));
        Assert.Equal(GeneratorShot.None, GeneratorAudioModel.Edge(false, true, 0.6));    // switched back on while still spinning
        Assert.Equal(GeneratorShot.None, GeneratorAudioModel.Edge(true, false, 0.1));    // switched off just after starting
    }

    [Fact]
    public void Loop_gain_follows_the_ring_speed_and_idle_is_quieter_than_charging()
    {
        Assert.Equal(0, GeneratorAudioModel.LoopGain(1, 0));
        Assert.True(GeneratorAudioModel.LoopGain(1, 0.5) < GeneratorAudioModel.LoopGain(1, 1));
        Assert.True(GeneratorAudioModel.Target(GeneratorActivity.Idle) < GeneratorAudioModel.Target(GeneratorActivity.Charging));
        Assert.True(GeneratorAudioModel.Target(GeneratorActivity.Idle) > 0);
        Assert.True(GeneratorAudioModel.LoopPitch(1, 0) < GeneratorAudioModel.LoopPitch(1, 1));
        Assert.Equal(1, GeneratorAudioModel.LoopPitch(1, 1), 9);
    }

    [Fact]
    public void Capital_is_deeper_and_heavier_than_standard()
    {
        var s = GeneratorAudioModel.Standard;
        var c = GeneratorAudioModel.Capital;
        Assert.True(c.Pitch < 1 && s.Pitch > 1);
        Assert.True(c.LoopVolume > s.LoopVolume && c.ShotVolume > s.ShotVolume);
        Assert.True(c.MaxDistance > s.MaxDistance && c.MinDistance > s.MinDistance);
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

    [Fact]
    public void Warp_never_turns_a_working_generator_into_a_charging_one()
    {
        // across all levels of the warp the only input is the suspension: there is no per-level sound
        foreach (bool suspended in new[] { true })
            foreach (double flow in new[] { 0.0, 1.0, 100.0 })
                Assert.Equal(GeneratorActivity.Idle, GeneratorAudioModel.Classify(true, suspended, 10, 100, flow));
    }
}
