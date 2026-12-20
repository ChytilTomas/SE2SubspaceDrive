using SE2SubspaceDrive;
using Xunit;

public class UndertowRulesTests
{
    [Fact]
    public void VoiceIsRateLimitedAndNeverOverlaps()
    {
        Assert.True(UndertowRules.Allowed(double.MaxValue, false));
        Assert.False(UndertowRules.Allowed(5, false));          // same line within 20 s
        Assert.False(UndertowRules.Allowed(99, true));          // never cuts the line playing
        Assert.True(UndertowRules.Allowed(21, false));
    }

    [Fact]
    public void EndsAndBrakesAreClassified()
    {
        Assert.Equal(UndertowEnd.Cancel, UndertowRules.EndKind(false, false, "insufficient subspace charge (1 of 2 SC)"));
        Assert.Equal(UndertowEnd.Exit, UndertowRules.EndKind(true, true, "activation complete"));
        Assert.Equal(UndertowEnd.HardStop, UndertowRules.EndKind(true, false, "simulation time discontinuity"));
        Assert.Equal(UndertowEnd.HardStop, UndertowRules.EndKind(true, true, "pilot disengaged; stopped short (obstacle detected)"));
        Assert.Equal(VoiceLine.Obstacle, UndertowRules.BrakeLine("route obstruction ahead"));
        Assert.Equal(VoiceLine.Obstacle, UndertowRules.BrakeLine("route clearance lost: emergency stop"));
        Assert.Equal(VoiceLine.Emergency, UndertowRules.BrakeLine("subspace charge reserve reached"));
        Assert.Equal(new[] { 0, 1, 2 }, new[] { 3000.0, 10000, 30000 }.Select(UndertowRules.LevelOf));
    }
}
