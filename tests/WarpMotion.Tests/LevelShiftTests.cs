using SE2SubspaceDrive;
using Xunit;

public class LevelShiftTests
{
    private const double I = 3000, II = 10000, III = 30000;

    // The real motion profile: III -> I eases over the deceleration time; the blend follows the speed it actually has.
    [Fact]
    public void Direct_III_to_I_blends_by_actual_speed_and_settles_at_I()
    {
        var m = new SE2SubspaceDrive.WarpMotion(III, WarpSettings.Gameplay with { AccelerationSeconds = 1.5 });
        m.Advance(5);
        Assert.Equal(III, m.Speed, 6);
        var shift = LevelShift.Steady(2, III).Retarget(0, I, m.Speed);
        m.ChangeSpeed(I);
        Assert.True(shift.Active && shift.Down);
        float last = 0;
        double lastSpeed = m.Speed;
        for (int i = 0; i < 40; i++)
        {
            m.Advance(0.1);
            Assert.True(m.Speed <= lastSpeed + 1e-9);            // physical speed never jumps or rises
            lastSpeed = m.Speed;
            float p = shift.Progress(m.Speed);
            Assert.InRange(p, last, 1);                          // progress only moves forward
            Assert.True(p - last < 0.2f, $"step {p - last}");    // no jump in the blend at 10 Hz
            Assert.InRange(shift.Dip(m.Speed), 0, 1);
            last = p;
            shift = shift.Settle(m.Speed);
        }
        Assert.False(shift.Active);
        Assert.Equal(0, shift.To);
        Assert.Equal(I, m.Speed, 6);
    }

    [Theory]
    [InlineData(0, I, 1, II)]
    [InlineData(1, II, 2, III)]
    [InlineData(0, I, 2, III)]
    [InlineData(2, III, 1, II)]
    [InlineData(1, II, 0, I)]
    public void Every_change_starts_at_the_old_look_and_ends_at_the_new_one(int from, double fromSpeed, int to, double toSpeed)
    {
        var shift = LevelShift.Steady(from, fromSpeed).Retarget(to, toSpeed, fromSpeed);
        Assert.Equal(0, shift.Progress(fromSpeed));
        Assert.Equal(from, shift.Shown(fromSpeed));
        Assert.Equal(0, shift.Dip(fromSpeed), 5);
        Assert.Equal(1, shift.Progress(toSpeed));
        Assert.Equal(to, shift.Shown(toSpeed));
        Assert.Equal(1, shift.Dip((fromSpeed + toSpeed) / 2), 3);
        Assert.False(shift.Settle(toSpeed).Active);
    }

    [Fact]
    public void A_new_target_mid_shift_starts_from_what_dominates_now()
    {
        var shift = LevelShift.Steady(2, III).Retarget(0, I, III);
        var early = shift.Retarget(1, II, 25000);        // III still dominates
        Assert.Equal(2, early.From);
        Assert.Equal(25000, early.StartSpeed);
        var late = shift.Retarget(1, II, 8000);          // I dominates already: I -> II from here, upward
        Assert.Equal(0, late.From);
        Assert.False(late.Down);
        Assert.Equal(1, LevelShift.Steady(1, II).Retarget(1, II, II).To);
        Assert.False(LevelShift.Steady(1, II).Retarget(1, II, II).Active);
    }

    [Fact]
    public void Steady_is_not_a_shift() => Assert.Equal(1, LevelShift.Steady(1, II).Progress(5000));
}

public class NoticesTests
{
    [Theory]
    [InlineData("insufficient subspace charge (12.0 of 21.0 SC)", "Insufficient Subspace Charge", "Needs 21.0 SC · 12.0 SC available")]
    [InlineData("Subspace Generator not working", "Generator unavailable", "Subspace Generator is off or unpowered")]
    [InlineData("ship is drifting sideways · fly straight ahead", "Warp unavailable", "Fly straight ahead")]
    [InlineData("faster than the native limit of 100 m/s", "Warp unavailable", "Slow down first")]
    [InlineData("route probe self-exclusion check failed", "Warp unavailable", "Cannot enter subspace here")]
    public void Refusals_read_short(string reason, string title, string content)
    {
        var n = Notices.Refused(reason);
        Assert.Equal(title, n.Title);
        Assert.Equal(content, n.Content);
    }

    [Theory]
    [InlineData("pilot disengaged", "Subspace disengaged", null)]
    [InlineData("route obstruction ahead", "Subspace disengaged", "Stopped before an obstacle")]
    [InlineData("route obstruction ahead; stopped short (exit blocked)", "Subspace disengaged", "Stopped before an obstacle")]
    [InlineData("subspace charge reserve reached", "Subspace disengaged", "Subspace Charge reserve reached")]
    [InlineData("assembly velocity invariant I4 failed", "Warp stopped", "Physics safety stop · not an obstacle")]
    [InlineData("simulation time discontinuity", "Warp stopped", "Safety stop · details in the log")]
    public void Ends_are_explained_without_technical_detail(string reason, string title, string? content)
    {
        var n = Notices.Disengaged(reason);
        Assert.Equal(title, n.Title);
        Assert.Equal(content, n.Content);
    }

    [Fact]
    public void Every_line_fits_a_toast()
    {
        string[] reasons = ["insufficient subspace charge (12345.6 of 24000.0 SC)", "Subspace Generator not shared", "ship is rotating · steady the heading",
            "pilot one unattached ship", "warp works only in single-player", "warp in Survival needs development arming (dev-subspace.txt)", "previous transit still settling", "path enters planetary terrain bounds", "x"];
        foreach (var r in reasons)
            Assert.True((Notices.Refused(r).Content?.Length ?? 0) <= 48, r);
        Assert.Equal("10 km/s", Notices.Kms(10000));
        Assert.Equal("Warp charge cancelled", Notices.Cancelled("activation key released").Title);
        Assert.Equal("Warp key released", Notices.Cancelled("activation key released").Content);
    }
}
