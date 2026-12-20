using SE2SubspaceDrive;
using Xunit;

namespace SE2SubspaceDrive.Tests;

/// <summary>Phase 6.5-6 offline checks: E10 round trip, layout matching across a reload, and the test refund.</summary>
public class SubspaceLifecycleTests
{
    private const double Cap = 6_000_000;   // kW·s, the standard generator

    [Fact]
    public void ReloadWithinOneQuantumPasses()
    {
        Assert.Null(SubspaceLifecycle.E10(584_511.7, 584_511.7, Cap));
        Assert.Null(SubspaceLifecycle.E10(584_511.7, 584_505.8, Cap));   // 6 kW·s = one ratio unit of 6 000 000
    }

    [Fact]
    public void ReloadThatRaisesChargeFails() =>
        Assert.Contains("rose", SubspaceLifecycle.E10(1000, 1000.01, Cap));

    [Fact]
    public void ReloadThatLosesMoreThanOneQuantumFails() =>
        Assert.Contains("fell", SubspaceLifecycle.E10(1000, 990, Cap));

    [Fact]
    public void NativeRatioRoundTripNeverGains()
    {
        var rng = new Random(65_6);
        for (int i = 0; i < 100_000; i++)
        {
            double saved = Math.Round(rng.NextDouble() * Cap, 6);
            double ratio = Math.Floor(saved / Cap * 1e6) / 1e6;    // the saved ratio, 6 decimals
            Assert.Null(SubspaceLifecycle.E10(saved, ratio * Cap, Cap));
        }
    }

    [Fact]
    public void UnreadableChargeFails() => Assert.NotNull(SubspaceLifecycle.E10(double.NaN, 0, Cap));

    [Fact]
    public void MatchPairsByNearestPosition()
    {
        var saved = new[] { (0.0, 0.0, 0.0), (2.5, 0.0, 0.0), (0.0, 5.0, 0.0) };
        var now = new[] { (0.0, 5.01, 0.0), (0.02, 0.0, 0.0), (2.5, 0.0, 0.01) };
        Assert.Equal([1, 2, 0], SubspaceLifecycle.Match(saved, now, 1));
    }

    [Fact]
    public void MatchFailsWhenAGeneratorMovedOrIsMissing()
    {
        var saved = new[] { (0.0, 0.0, 0.0), (2.5, 0.0, 0.0) };
        Assert.Null(SubspaceLifecycle.Match(saved, [(0.0, 0.0, 0.0), (40.0, 0.0, 0.0)], 1));
        Assert.Null(SubspaceLifecycle.Match(saved, [(0.0, 0.0, 0.0)], 1));
    }

    [Fact]
    public void MatchNeverUsesOneBlockTwice()
    {
        var saved = new[] { (0.0, 0.0, 0.0), (0.4, 0.0, 0.0) };
        Assert.Null(SubspaceLifecycle.Match(saved, [(0.2, 0.0, 0.0), (9.0, 0.0, 0.0)], 1));
    }

    [Theory]
    [InlineData(5_000_000, 100_000, 5_100_000)]    // gives back exactly the 100 000 the test took
    [InlineData(5_950_000, 100_000, 6_000_000)]    // recharged since: capped at capacity
    [InlineData(4_000_000, 0, 4_000_000)]          // this block paid nothing: nothing added
    [InlineData(4_000_000, -5, 4_000_000)]         // never takes anything away
    [InlineData(6_000_166.67, 46_657, 6_000_166.67)]   // never lowers a block (an over-capacity one is the monitor's job)
    public void RefundGivesBackOnlyTheTestDebit(double now, double debit, double expected) =>
        Assert.Equal(expected, SubspaceLifecycle.Refund(now, debit, Cap));

    [Fact]
    public void SuiteEndsWithCreativeIsolationThenE10()
    {
        var all = AutotestPlan.Subspace(faultInjection: true);
        var names = all.Select(c => c.Name).ToList();
        Assert.Equal("energy-save-reload", names[^1]);
        Assert.True(all[^1].Energy!.RealCharge);
        Assert.Null(all[^1].Skip);
        foreach (var n in new[] { "life-restore-in-transit", "life-save-guard", "life-split-in-transit" })
            Assert.True(names.IndexOf(n) is > 0 and var i && i < names.IndexOf("energy-creative-unlimited"), n);
        Assert.All(all.Where(c => c.Name.StartsWith("life-")), c => Assert.Equal(AutotestKind.Injected, c.Kind));
        Assert.DoesNotContain(AutotestPlan.Subspace(false), c => c.Name.StartsWith("life-"));
    }
}
