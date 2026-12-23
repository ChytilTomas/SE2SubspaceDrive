using SE2SubspaceDrive;
using Xunit;

public class SingularityModelTests
{
    private const float Dt = 1 / 60f;
    private static readonly SingularityModel.Input Idle = new(1, false, false), Charging = new(.5f, true, false), Warp = new(.8f, false, true);

    private static void Run(SingularityModel m, float seconds, bool working, SingularityModel.Input input)
    {
        for (float t = 0; t < seconds; t += Dt)
        {
            float light = m.Light, strip = m.Strip, act = m.Act, form = m.Form, fall = m.Fall, phase = m.Phase;
            m.Step(Dt, working, input);
            Assert.InRange(MathF.Abs(m.Light - light), 0, .03f);         // no step a player could see as a flash
            Assert.InRange(MathF.Abs(m.Strip - strip), 0, .03f);
            Assert.True(m.Fall < fall || m.Form == 0 || m.Form >= form); // never re-forms backwards
            Assert.InRange(m.Phase - phase, .3f * Dt, 1.4f * Dt);        // always moving, never jumping
            if (m.Form > 0) Assert.InRange(MathF.Abs(m.Act - act), 0, .03f);
        }
    }

    [Fact]
    public void Off_is_an_empty_chamber()
    {
        var m = new SingularityModel();
        Run(m, 5, false, Idle);
        Assert.False(m.Alive);
        Run(m, 10, true, Idle);
        Assert.True(m.Alive);
        Assert.Equal(1, m.Form);
        Run(m, 6, false, Idle);
        Assert.False(m.Alive);
        Assert.Equal(0, m.Light);
        Assert.Equal(0, m.Strip);
    }

    [Fact]
    public void Warp_is_the_most_active_state_and_standby_the_calmest()
    {
        float Settled(SingularityModel.Input input) { var m = new SingularityModel(); Run(m, 15, true, input); return m.Act; }
        Assert.True(Settled(Warp) > Settled(Charging));
        Assert.True(Settled(Charging) > Settled(Idle));
        Assert.True(Settled(Idle) > .1f);
    }

    [Fact]
    public void Every_change_is_continuous_also_when_interrupted()
    {
        var m = new SingularityModel();
        Run(m, 2.5f, true, Charging);      // cut short
        Run(m, 1.5f, false, Charging);
        Run(m, 9, true, Warp);             // comes back
        Assert.Equal((1f, 0f), (m.Form, m.Fall));
        Run(m, 2, false, Warp);            // power loss in warp
        Run(m, 8, true, Idle);
        Run(m, 6, false, Idle);
        Assert.False(m.Alive);
    }

    [Fact]
    public void A_generator_already_running_joins_formed()
    {
        var m = new SingularityModel();
        m.Join(Warp);
        Assert.Equal((1f, 0f, .8f), (m.Form, m.Fall, m.Fill));
        Run(m, 1, true, Warp);
    }

    // ---- the 1.5 m generator's emitter rotors

    private static float RotorSpeed(SingularityModel m, bool working, SingularityModel.Input input)
    {
        float before = m.Phase;
        m.Step(Dt, working, input);
        return (m.Phase - before) * SingularityModel.RotorRate / Dt;      // rad/s
    }

    [Fact]
    public void Rotors_start_from_rest_turn_slowly_and_stop_before_the_chamber_is_empty()
    {
        var m = new SingularityModel { Rotors = true };
        float speed = 0;
        void Smoothly(float seconds, bool working, SingularityModel.Input input)
        {
            for (float t = 0; t < seconds; t += Dt)
            {
                float next = RotorSpeed(m, working, input);
                Assert.InRange(next, -1e-3f, .65f);                        // one way only, at most 6 turns a minute
                Assert.InRange(MathF.Abs(next - speed), 0, .02f);         // no jerk
                speed = next;
            }
        }
        Smoothly(1, false, Idle);
        Assert.Equal(0, speed);
        Smoothly(12, true, Idle);
        Assert.InRange(speed, .15f, .35f);
        Smoothly(8, true, Warp);
        Assert.InRange(speed, .5f, .65f);
        Smoothly(4.6f, false, Idle);
        Assert.True(m.Alive);
        Assert.Equal(0, speed);
        Smoothly(3, false, Idle);
        Assert.False(m.Alive);
        Smoothly(2, true, Charging);        // and again, cut short
        Smoothly(1, false, Charging);
        Smoothly(9, true, Charging);
        Assert.Equal((1f, 0f), (m.Form, m.Fall));
    }

    [Fact]
    public void Rotors_keep_their_angle_out_of_sight_and_match_the_shader()
    {
        var m = new SingularityModel { Rotors = true };
        m.Join(Warp);
        for (int i = 0; i < 60 * 600; i++) m.Step(Dt, true, Warp);
        float angle = m.RotorAngle;
        m.Unseen();
        Assert.InRange(m.Phase, 11, 25);
        Assert.InRange(MathF.Abs(MathF.IEEERemainder(m.RotorAngle - angle, 2 * MathF.PI)), 0, .002f);

        string dir = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(dir, "SE2SubspaceDrive.csproj"))) dir = Path.GetDirectoryName(dir)!;
        string shader = File.ReadAllText(Path.Combine(dir, "mod/SubspaceDrive/Shaders/subspace/core15pixel.hlsl"));
        Assert.Contains(FormattableString.Invariant($"ROTOR_RATE = {SingularityModel.RotorRate:0.00};"), shader);
    }
}
