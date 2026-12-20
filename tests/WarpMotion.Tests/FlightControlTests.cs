using Xunit;

namespace SE2SubspaceDrive.Tests;

// Phase 4A: engaging from forward flight, the handover from native physics and translational-input braking.
public class FlightControlTests
{
    private static readonly WarpSettings Settings = new(10, 5, 3);
    private const double Limit = 100;

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(100, 0, 0)]       // at the native limit
    [InlineData(100.4, 1.9, 0.04)] // solver overshoot and small drift
    [InlineData(-1.5, 0, 0)]      // settling backward
    public void Forward_flight_up_to_the_native_limit_engages(double forward, double lateral, double angular) =>
        Assert.Null(FlightControl.EngageRejection(forward, lateral, angular, Limit));

    [Theory]
    [InlineData(101, 0, 0, "native limit")]
    [InlineData(-5, 0, 0, "backward")]
    [InlineData(50, 2.5, 0, "sideways")]
    [InlineData(50, 0, 0.2, "rotating")]
    [InlineData(double.NaN, 0, 0, "invalid")]
    public void Unsafe_flight_is_rejected(double forward, double lateral, double angular, string why) =>
        Assert.Contains(why, FlightControl.EngageRejection(forward, lateral, angular, Limit));

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(0)]
    public void Missing_native_limit_fails_closed(double limit) =>
        Assert.Equal("native speed limit unavailable", FlightControl.EngageRejection(0, 0, 0, limit));

    [Fact]
    public void Handover_checks_route_line_and_heading()
    {
        Assert.Null(FlightControl.HandoverRejection(1.9, 0.9));
        Assert.Contains("left the route", FlightControl.HandoverRejection(2.1, 0));
        Assert.Contains("heading drifted", FlightControl.HandoverRejection(0, 1.1));
        Assert.Equal("invalid handover pose", FlightControl.HandoverRejection(double.NaN, 0));
    }

    [Fact]
    public void Initial_speed_is_clamped_to_zero_and_the_native_limit()
    {
        Assert.Equal(0, FlightControl.InitialSpeed(-1.5, Limit));
        Assert.Equal(42, FlightControl.InitialSpeed(42, Limit));
        Assert.Equal(Limit, FlightControl.InitialSpeed(100.4, Limit));
    }

    [Fact]
    public void Quaternion_angle_in_degrees()
    {
        double h = Math.Sqrt(0.5);
        Assert.Equal(0, FlightControl.AngleDegrees(0, 0, 0, 1, 0, 0, 0, 1), 6);
        Assert.Equal(0, FlightControl.AngleDegrees(0, 0, 0, 1, 0, 0, 0, -1), 6);   // same rotation, other sign
        Assert.Equal(90, FlightControl.AngleDegrees(0, 0, 0, 1, 0, h, 0, h), 6);
    }

    [Fact]
    public void Profile_starts_at_the_handover_speed_without_a_step()
    {
        var motion = new WarpMotion(3000, Settings, 100);
        Assert.Equal(100, motion.Speed, 9);
        var previous = motion.Speed;
        for (int i = 0; i < 60; i++)
        {
            motion.Advance(1.0 / 60);
            Assert.True(motion.Speed >= previous - 1e-9, "speed must not drop while accelerating");
            Assert.True(motion.Speed - previous < 30, "no speed jump at handover");
            previous = motion.Speed;
        }
    }

    [Fact]
    public void Moving_profile_ends_stopped_and_flies_further_than_from_rest()
    {
        var rest = new WarpMotion(3000, Settings);
        var moving = new WarpMotion(3000, Settings, 100);
        double restEnd = RouteClearance.RouteEnd(rest), movingEnd = RouteClearance.RouteEnd(moving);
        Assert.True(movingEnd > restEnd);
        moving.Advance(1e9);
        Assert.True(moving.Complete);
        Assert.Equal(0, moving.Speed, 9);
    }

    [Fact]
    public void Immediate_brake_from_forward_flight_stops_within_the_deceleration_ramp()
    {
        var motion = new WarpMotion(3000, Settings, 100);
        motion.Brake();
        // Smoothstep from 100 m/s to 0 over 3 s covers half of 100 * 3.
        Assert.Equal(150, RouteClearance.StopDistance(motion), 6);
    }
}
