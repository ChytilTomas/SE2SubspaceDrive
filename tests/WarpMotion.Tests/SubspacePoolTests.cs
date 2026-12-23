using SE2SubspaceDrive;
using Xunit;

namespace SE2SubspaceDrive.Tests;

public class SubspacePoolTests
{
    private static PoolCell C(string id, double stored, double capacity = 6000, double recharge = 10) => new(id, stored, capacity, recharge);

    [Fact]
    public void TotalsAreSumsOfTheBlocks()
    {
        var (stored, capacity, recharge) = SubspacePool.Totals([C("1:1", 3000), C("1:2", 1000, 24000, 40)]);
        Assert.Equal(4000, stored);
        Assert.Equal(30000, capacity);
        Assert.Equal(50, recharge);
    }

    [Fact]
    public void AllThreeSizesFormOnePool()
    {
        PoolCell[] cells = [C("1.5", 500, 500, .8), C("2.5", 400), C("5", 90, 30000, 40)];
        Assert.Equal((990, 36500, 50.8), SubspacePool.Totals(cells));
        var (paid, shortfall) = SubspacePool.Debit(cells, 950);
        Assert.Equal([500.0, 400.0, 50.0], paid);
        Assert.Equal(0, shortfall);
    }

    [Fact]
    public void HighestChargeFirstWithIdTieBreak()
    {
        Assert.Equal([1, 0, 2], SubspacePool.Order([C("b", 100), C("a", 500), C("c", 50)]));
        // Equal charge: ordinal id order, the same every time.
        Assert.Equal([1, 0], SubspacePool.Order([C("2:9", 300), C("10:1", 300)]));
        Assert.Equal([1, 0], SubspacePool.Order([C("b", 300), C("a", 300)]));
    }

    [Fact]
    public void DebitTakesTheHighestFirstThenTheNext()
    {
        var cells = new[] { C("a", 100), C("b", 400) };
        var (paid, shortfall) = SubspacePool.Debit(cells, 50);
        Assert.Equal([0.0, 50.0], paid);
        Assert.Equal(0, shortfall);
        (paid, shortfall) = SubspacePool.Debit(cells, 450);
        Assert.Equal([50.0, 400.0], paid);
        Assert.Equal(0, shortfall);
    }

    [Fact]
    public void DebitNeverGoesNegativeAndReportsTheShortfall()
    {
        var (paid, shortfall) = SubspacePool.Debit([C("a", 30), C("b", 20), C("c", -5)], 80);
        Assert.Equal([30.0, 20.0, 0.0], paid);
        Assert.Equal(30, shortfall);
        Assert.Equal(0, SubspacePool.Debit([C("a", 30)], double.NaN).Paid.Sum());
        Assert.Equal(0, SubspacePool.Debit([C("a", 30)], -10).Paid.Sum());
    }

    [Fact]
    public void RepeatedTickDebitsLevelThePoolFromTheTopAndConserveEnergy()
    {
        var stored = new[] { 1000.0, 1010.0, 400.0 };
        string[] ids = ["a", "b", "c"];
        double before = stored.Sum(), debited = 0;
        for (int tick = 0; tick < 600; tick++)
        {
            var (paid, shortfall) = SubspacePool.Debit([.. ids.Select((id, i) => C(id, stored[i]))], 1);
            Assert.Equal(0, shortfall);
            Assert.Equal(1, paid.Sum(), 9);
            for (int i = 0; i < stored.Length; i++)
                stored[i] -= paid[i];
            debited += 1;
        }
        Assert.Equal(before - debited, stored.Sum(), 9);
        Assert.Equal(400, stored[2]);                     // the low block is untouched while others hold more
        Assert.True(Math.Abs(stored[0] - stored[1]) <= 1);  // the two high blocks were levelled
        Assert.All(stored, s => Assert.True(s >= 0));
    }

    [Fact]
    public void EngagementCostIsOneDebitSplitAcrossThePool()
    {
        var (paid, shortfall) = SubspacePool.Debit([C("a", 10), C("b", 25)], 30);
        Assert.Equal(30, paid.Sum());
        Assert.Equal([5.0, 25.0], paid);
        Assert.Equal(0, shortfall);
    }

    [Theory]
    [InlineData(true, true, false, true, null)]                              // own grid: ownership only
    [InlineData(true, false, true, true, null)]                              // docked and shared
    [InlineData(true, false, false, true, SubspacePool.NotShared)]           // docked, sharing off
    [InlineData(false, true, true, true, SubspacePool.NotAuthorized)]        // ownership before anything else
    [InlineData(false, false, false, false, SubspacePool.NotAuthorized)]
    [InlineData(true, false, false, false, SubspacePool.NotShared)]          // sharing before working
    [InlineData(true, true, false, false, SubspacePool.NotWorking)]
    public void Eligibility(bool authorized, bool onAnchor, bool shared, bool working, string? expected) =>
        Assert.Equal(expected, SubspacePool.Ineligible(authorized, onAnchor, shared, working));

    [Fact]
    public void RefusalIsTheFirstBlockInIdOrder()
    {
        Assert.Equal(SubspacePool.Required, SubspacePool.Refusal([]));
        Assert.Equal(SubspacePool.NotShared, SubspacePool.Refusal([("b", SubspacePool.NotWorking, false), ("a", SubspacePool.NotShared, false)]));
        // The cockpit grid's own generators decide: an unshared docked one sorting first never hides "not working".
        Assert.Equal(SubspacePool.NotWorking, SubspacePool.Refusal([("13634:1", SubspacePool.NotShared, false), ("25483:1", SubspacePool.NotWorking, true)]));
        Assert.Equal(SubspacePool.NotShared, SubspacePool.Refusal([("9:1", SubspacePool.NotShared, false)]));
    }

    [Fact]
    public void FillSpreadsATotalInIdOrderUpToEachCapacity()
    {
        Assert.Equal([6000.0, 1000.0], SubspacePool.Fill([C("a", 0), C("b", 0)], 7000));
        Assert.Equal([0.0, 500.0], SubspacePool.Fill([C("b", 0), C("a", 0)], 500));
        Assert.Equal([6000.0, 6000.0], SubspacePool.Fill([C("a", 0), C("b", 0)], 99999));
    }

    [Fact]
    public void SuiteHasThePoolCases()
    {
        var all = AutotestPlan.Subspace(faultInjection: true);
        var names = all.Select(c => c.Name).ToList();
        foreach (var n in new[] { "pool-combined", "pool-unequal", "pool-mixed-capacity", "pool-docked-shared", "pool-partial-depletion", "pool-generator-lost",
                     "pool-unauthorized-one", "pool-share-off", "pool-share-on", "pool-share-only-docked", "pool-creative-unlimited" })
            Assert.Contains(n, names);
        Assert.All(all.Where(c => c.Name.StartsWith("pool-")), c => Assert.True(c.Energy!.MinGenerators >= 2 || c.Energy.RequireDocked));
        Assert.All(all.Where(c => c.Energy is { } e && (e.DockedMember >= 0 || e.ShareInjected != null || e.FaultMember >= 0 || e.LoseMember >= 0 || e.DepleteMember >= 0)),
            c => Assert.Equal(AutotestKind.Injected, c.Kind));
        // Creative stays last among the energy cases, after every accounting case.
        Assert.Equal("energy-creative-unlimited", names[^2]);
        Assert.False(all.Single(c => c.Name == "pool-creative-unlimited").Energy!.Accounting);
        Assert.DoesNotContain(AutotestPlan.Subspace(false), c => c.Kind == AutotestKind.Injected);
    }
}
