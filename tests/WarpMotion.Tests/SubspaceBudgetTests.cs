using SE2SubspaceDrive;
using Xunit;

namespace SE2SubspaceDrive.Tests;

public class SubspaceBudgetTests
{
    private static readonly SubspaceSettings S = new();

    // Survival balance B (approved 19 Dec 2026): billed mass = actual mass + 500 t; per 1,000 t billed: 2.5 / 18 / 150 SC/s,
    // engagement 10 / 20 / 40 SC (unchanged). Figures match planning/balance/balance_simulator.py.
    private const double Std = 12_000;   // kg, the Standard generator's mass (part of the actual mass, counted once)

    [Fact]
    public void BalanceBDefaults()
    {
        Assert.Equal(500, S.BaselineTonnes);
        Assert.Equal([2.5, 18.0, 150.0], S.Rate);
        Assert.Equal([10.0, 20.0, 40.0], S.EngageCost);
        Assert.Equal((6000.0, 10.0, 30000.0, 40.0), (S.StandardCapacity, S.StandardRecharge, S.CapitalCapacity, S.CapitalRecharge));
        Assert.Equal(1000, S.ReferenceMassTonnes);
        Assert.Equal(2, S.ReserveMarginSeconds);
    }

    [Fact]
    public void BalanceBBillsActualMassPlusTheBaselineOnce()
    {
        Assert.Equal(564_000, SubspaceBudget.BilledMass(S, 64_000), 9);
        Assert.Equal(1.5, SubspaceBudget.MassFactor(S, 1_000_000), 9);       // 1,000 t bills 1,500 t
        Assert.Equal([3.75, 27.0, 225.0], [SubspaceBudget.Rate(S, 0, 1_000_000), SubspaceBudget.Rate(S, 1, 1_000_000), SubspaceBudget.Rate(S, 2, 1_000_000)]);
        Assert.Equal([15.0, 30.0, 60.0], [SubspaceBudget.EngageCost(S, 0, 1_000_000), SubspaceBudget.EngageCost(S, 1, 1_000_000), SubspaceBudget.EngageCost(S, 2, 1_000_000)]);
        Assert.Equal(225.0 * (3 + 2), SubspaceBudget.Reserve(S, 2, 1_000_000, 3), 9);
        Assert.Equal(0.5, SubspaceBudget.MassFactor(S, 0), 9);                // the baseline alone; negative mass bills nothing extra
        Assert.Equal(0.5, SubspaceBudget.MassFactor(S, -5), 9);
    }

    [Fact]
    public void BalanceBHasNoFloorLighterIsAlwaysCheaper()
    {
        double last = -1;
        foreach (double t in new[] { 0.0, 1, 25, 50, 100, 250, 500, 1000, 3327, 10_000, 50_000 })
        {
            double rate = SubspaceBudget.Rate(S, 1, t * 1000);
            Assert.True(rate > last, $"{t} t");
            Assert.Equal(18 * (500 + t) / 1000, rate, 9);
            last = rate;
        }
    }

    [Fact]
    public void BalanceBMediumShipCrossingMatchesTheSimulator()
    {
        double m = 250_000 + Std;     // 262 t, billed 762 t
        double rate = SubspaceBudget.Rate(S, 1, m), engage = SubspaceBudget.EngageCost(S, 1, m), reserve = SubspaceBudget.Reserve(S, 1, m, 3);
        Assert.Equal(13.716, rate, 9);
        Assert.Equal(15.24, engage, 9);
        var (_, metres) = SubspaceBudget.Estimate(6000, rate, engage, reserve, 10000, 1.5, 3);
        Assert.Equal(4320.842, metres / 1000, 2);     // Warp II range on one full Standard (simulator: 4,320.84 km)
        double seconds = 1.5 + 3 + (3_800_000 - 10000 * 4.5 / 2) / 10000;
        double need = engage + rate * seconds + rate * S.ReserveMarginSeconds;
        Assert.Equal(0.8809, need / 6000, 4);         // the 3,800 km crossing takes 88 % of one Standard
        Assert.Equal(887.73, SubspaceBudget.Required(S, 2, m, 1.5, 3), 6);   // Warp III gate for the same ship
    }

    [Fact]
    public void BalanceBUpshiftAffordabilityAndReserveBrake()
    {
        double m = 250_000 + Std;
        var l = new EnergyLedger(0);
        l.Engage(S, m);
        Assert.Equal(7.62, l.EngagePaid, 9);
        double need = SubspaceBudget.EngageCost(S, 2, m) - 7.62 + SubspaceBudget.Reserve(S, 2, m, 3) + SubspaceBudget.Rate(S, 2, m) * 2.5;
        Assert.False(l.TryShift(S, 2, breached: true, accounting: true, speed: 3000, m, need - 0.01, 1.5, 3).Ok);
        Assert.Equal(0, l.Level);
        var (ok, debit, _) = l.TryShift(S, 2, breached: true, accounting: true, speed: 3000, m, need, 1.5, 3);
        Assert.True(ok);
        Assert.Equal(30.48 - 7.62, debit, 9);         // only the extra engagement cost is paid
        // Reserve-triggered brake at Warp III: 5 s of the billed level (114.3 SC/s) must remain.
        double rate = SubspaceBudget.Rate(S, 2, m), reserve = SubspaceBudget.Reserve(S, 2, m, 3);
        Assert.Equal(571.5, reserve, 9);
        Assert.False(SubspaceBudget.ShouldBrake(reserve + rate / 60 + 0.01, rate, reserve, 1.0 / 60));
        Assert.True(SubspaceBudget.ShouldBrake(reserve + rate / 60, rate, reserve, 1.0 / 60));
    }

    [Theory]   // saved ratio (reference units), reference, capacity -> stored SC after load
    [InlineData(1.0, 24000, 30000, 24000)]     // a full pre-change Capital keeps its 24,000 SC: nothing is duplicated
    [InlineData(0.5, 24000, 30000, 12000)]
    [InlineData(1.25, 24000, 30000, 30000)]    // a full post-change Capital
    [InlineData(2.0, 24000, 30000, 30000)]     // anything above capacity is clamped, never invalid
    [InlineData(-0.3, 24000, 30000, 0)]
    [InlineData(double.NaN, 24000, 30000, 0)]
    [InlineData(double.PositiveInfinity, 24000, 30000, 0)]
    [InlineData(0.75, 6000, 6000, 4500)]       // Standard: the native format, unchanged
    [InlineData(1.0, 24000, 20000, 20000)]     // a later capacity cut clamps instead of overfilling
    public void SavedChargeKeepsItsAbsoluteValue(double saved, double reference, double capacity, double storedSC)
    {
        double ratio = SubspaceBudget.LoadedRatio(saved, reference, capacity);
        Assert.InRange(ratio, 0, 1);
        Assert.Equal(storedSC, ratio * capacity, 6);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.3)]
    [InlineData(0.8)]
    [InlineData(1.0)]
    public void SavedChargeRoundTripsExactly(double nativeRatio)
    {
        foreach (var (reference, capacity) in new[] { (24000.0, 30000.0), (6000.0, 6000.0) })
        {
            double saved = SubspaceBudget.SavedRatio(nativeRatio, reference, capacity);
            Assert.Equal(nativeRatio * capacity / reference, saved, 12);
            Assert.Equal(nativeRatio, SubspaceBudget.LoadedRatio(saved, reference, capacity), 12);
        }
        Assert.Equal(SubspaceSettings.StandardSavedReferenceSC, S.StandardCapacity);   // Standard saves stay native
        Assert.Equal(24000, SubspaceSettings.CapitalSavedReferenceSC);
    }

    [Theory]
    [InlineData(500_000, 1.0)]
    [InlineData(3_326_600, 3.8266)]
    public void CostsScaleWithBilledMass(double massKg, double factor)
    {
        Assert.Equal(18 * factor, SubspaceBudget.Rate(S, 1, massKg), 9);
        Assert.Equal(40 * factor, SubspaceBudget.EngageCost(S, 2, massKg), 9);
    }

    [Fact]
    public void ResearchTableReferenceRow()
    {
        // §14.7: 1,000 t, full standard generator, Warp III, Ta 1.5 s, Td 3 s: 296 s and 8,812 km at 30 km/s.
        var (seconds, metres) = SubspaceBudget.Estimate(6000, 20, 40, 100, 30000, 1.5, 3);
        Assert.Equal(296, seconds, 0);
        Assert.Equal(8812, metres / 1000, 0);
    }

    [Fact]
    public void RequiredIsCostReserveAccelerationAndOneSecond()
    {
        double m = 1_000_000;   // billed 1,500 t
        Assert.Equal(60 + 225 * 5 + 225 * 2.5, SubspaceBudget.Required(S, 2, m, 1.5, 3), 9);
    }

    [Fact]
    public void BrakesBeforeTheReserveIsSpent()
    {
        Assert.False(SubspaceBudget.ShouldBrake(101, 20, 100, 1.0 / 60));
        Assert.True(SubspaceBudget.ShouldBrake(100.3, 20, 100, 1.0 / 60));
        Assert.Equal(0.5, SubspaceBudget.SecondsToBrake(110, 20, 100), 9);
    }

    [Fact]
    public void DebitNeverGoesNegative()
    {
        Assert.Equal((5.0, 0.0), SubspaceBudget.Debit(10, 5));
        Assert.Equal((3.0, 2.0), SubspaceBudget.Debit(3, 5));
        Assert.Equal((0.0, 5.0), SubspaceBudget.Debit(-1, 5));
        Assert.Equal((0.0, 0.0), SubspaceBudget.Debit(10, -4));   // a negative amount never credits
    }

    [Fact]
    public void TestOverrideIsIsolated()
    {
        Assert.Equal(EnergyMode.Unlimited, SubspaceBudget.Mode(creative: true, devArmed: false, testAccounting: true));
        Assert.Equal(EnergyMode.Accounting, SubspaceBudget.Mode(true, true, true));
        Assert.Equal(EnergyMode.Unlimited, SubspaceBudget.Mode(true, true, false));
        Assert.Equal(EnergyMode.Accounting, SubspaceBudget.Mode(false, false, false));   // Survival always accounts
    }

    [Fact]
    public void UnlimitedEstimateIsInfinite()
    {
        Assert.True(double.IsPositiveInfinity(SubspaceBudget.Estimate(0, 0, 0, 0, 30000, 1.5, 3).Seconds));
        Assert.True(double.IsPositiveInfinity(SubspaceBudget.SecondsToBrake(0, 0, 0)));
    }

    [Theory]
    [InlineData(double.NaN, 6000, "not a number")]
    [InlineData(10, 0, "no capacity")]
    [InlineData(-1, 6000, "negative charge")]
    [InlineData(6001, 6000, "charge above capacity")]
    [InlineData(6000, 6000, null)]
    public void InvalidStates(double stored, double capacity, string? why) =>
        Assert.Equal(why, SubspaceBudget.InvalidState(stored, capacity));
}

public class SubspaceSuiteTests
{
    [Fact]
    public void SuiteCoversTheRequiredCases()
    {
        var cases = AutotestPlan.Subspace(faultInjection: true);
        var names = cases.Select(c => c.Name).ToList();
        Assert.Equal(names.Count, names.Distinct().Count());
        foreach (var n in new[] { "energy-insufficient", "energy-cancel", "energy-warpI", "energy-warpII", "energy-warpIII", "energy-recharge-resume",
                     "energy-manual-exit", "energy-auto-brake", "energy-missing-generator", "energy-disabled-generator", "energy-unauthorized-generator",
                     "energy-invalid-state", "energy-mass-x3", "energy-depletion", "energy-generator-lost", "energy-creative-unlimited", "pax-seated-warpI", "cycle1-warpIII" })
            Assert.Contains(n, names);
        // Injected cases are labelled injected; live energy cases are not.
        Assert.All(cases.Where(c => c.Energy is { } e && (e.Fault != GeneratorFault.None || !double.IsNaN(e.DepleteAfter) || !double.IsNaN(e.GeneratorLostAfter) || e.MassScale != 1)),
            c => Assert.Equal(AutotestKind.Injected, c.Kind));
        // The unlimited Creative case runs after every accounting case: the override must no longer apply.
        int last = names.IndexOf("energy-creative-unlimited");
        Assert.True(cases.Take(last).Where(c => c.Energy?.Accounting == true).Count() >= 10);
        Assert.False(cases[last].Energy!.Accounting);
        Assert.DoesNotContain(cases, c => c.Name.StartsWith("energy-") && c.Kind == AutotestKind.Injected && !c.Name.Contains("generator") && !c.Name.Contains("invalid") && !c.Name.Contains("mass") && !c.Name.Contains("depletion"));
        Assert.DoesNotContain(AutotestPlan.Subspace(false), c => c.Kind == AutotestKind.Injected);
    }
}
