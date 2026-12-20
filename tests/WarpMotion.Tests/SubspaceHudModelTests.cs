using SE2SubspaceDrive;
using Xunit;

namespace SE2SubspaceDrive.Tests;

public class SubspaceHudModelTests
{
    // Mechanics tests: pinned to the previous linear balance (no baseline, rates 1 / 5 / 20) so the hand-checked figures stay
    // valid; the shipped balance values are covered in SubspaceBudgetTests.BalanceB*.
    private static readonly SubspaceSettings S = new() { BaselineTonnes = 0, Rate = [1, 5, 20] };
    private static readonly WarpSettings W = WarpSettings.Default with { MaxActivationSeconds = 10, AccelerationSeconds = 1.5, DecelerationSeconds = 3 };
    private const double Ref = 1_000_000;   // 1,000 t

    private static HudInput In(int level = 2, HudPhase phase = HudPhase.Idle, double stored = 4320, string? why = null,
        EnergyMode mode = EnergyMode.Accounting, double mass = Ref, double speed = 0, bool brake = false, bool shortfall = false) =>
        new(level, new[] { "I", "II", "III" }[level], new[] { 3000.0, 10000, 30000 }[level], phase, speed, brake, why, mode, stored, 6000, mass, shortfall);

    [Fact]
    public void IdleValuesComeFromTheBudget()
    {
        var v = SubspaceHudModel.View(In(), S, W);
        var est = SubspaceBudget.Estimate(4320, 20, 40, SubspaceBudget.Reserve(S, 2, Ref, 3), 30000, 1.5, 3);
        Assert.Equal(HudTone.Level, v.Tone);
        Assert.Equal("72%", v.Percent);
        Assert.Equal("4,320 / 6,000 SC", v.Charge);
        Assert.Equal(est.Seconds, v.EnduranceSeconds, 9);
        Assert.Equal(est.Metres, v.RangeMetres, 6);
        Assert.Equal(SubspaceHudModel.Duration(est.Seconds), v.Endurance);
        Assert.Equal("READY", v.Status);
        // Development cap (10 s at Warp III) is a separate figure: 30 km/s × (0.75 + 5.5 + 1.5) s.
        Assert.Equal(232_500, v.LimitMetres, 6);
        Assert.Equal("DEV LIMIT 10 s · 232 km", v.Limit);
        Assert.NotEqual(v.RangeMetres, v.LimitMetres);
    }

    [Fact]
    public void MassScalesCostsAndShortensRange()
    {
        var light = SubspaceHudModel.View(In(mass: Ref), S, W);
        var heavy = SubspaceHudModel.View(In(mass: 3 * Ref), S, W);
        Assert.True(heavy.RangeMetres < light.RangeMetres / 2.5);
        Assert.True(heavy.EnduranceSeconds < light.EnduranceSeconds);
    }

    [Fact]
    public void UnlimitedCreativeIsInfinite()
    {
        var v = SubspaceHudModel.View(In(mode: EnergyMode.Unlimited, stored: 0), S, W);
        Assert.True(v.Unlimited);
        Assert.Equal("∞", v.Percent);
        Assert.Equal("∞", v.Endurance);
        Assert.Equal("∞", v.Range);
        Assert.True(double.IsPositiveInfinity(v.RangeMetres));
        Assert.Equal(HudTone.Level, v.Tone);
        Assert.Equal("DEV LIMIT 10 s · 232 km", v.Limit);   // the transit cap still applies in Creative
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnavailableGeneratorIsGreyNeverInfinite(bool unlimited)
    {
        var mode = unlimited ? EnergyMode.Unlimited : EnergyMode.Accounting;
        var v = SubspaceHudModel.View(In(mode: mode, why: "Subspace Generator required"), S, W);
        Assert.Equal(HudTone.Unavailable, v.Tone);
        Assert.False(v.Unlimited);
        Assert.DoesNotContain("∞", v.Percent + v.Charge + v.Endurance + v.Range);
        Assert.Equal("SUBSPACE GENERATOR REQUIRED", v.Status);
        Assert.Equal(SubspaceHudModel.Grey, SubspaceHudModel.Colour(v.Tone, v.Level));
    }

    [Fact]
    public void TonesFollowTheColourRule()
    {
        Assert.Equal(HudTone.Low, SubspaceHudModel.View(In(stored: 900), S, W).Tone);   // 15 %
        var insufficient = SubspaceHudModel.View(In(stored: 100), S, W);              // Warp III needs 40 + 100 + 50 at 1,000 t
        Assert.Equal(HudTone.Depleted, insufficient.Tone);
        Assert.StartsWith("INSUFFICIENT CHARGE", insufficient.Status);
        Assert.Equal(0, insufficient.RangeMetres);
        Assert.Equal(HudTone.AutoBrake, SubspaceHudModel.View(In(phase: HudPhase.Braking, stored: 90, speed: 30000, brake: true), S, W).Tone);
        Assert.Equal(HudTone.Depleted, SubspaceHudModel.View(In(phase: HudPhase.Braking, stored: 0, speed: 30000, brake: true, shortfall: true), S, W).Tone);
        // A manual brake is not an auto-brake.
        Assert.Equal(HudTone.Level, SubspaceHudModel.View(In(phase: HudPhase.Braking, stored: 3000, speed: 30000), S, W).Tone);
        Assert.Equal([0xFF53D9E8u, 0xFF6495FFu, 0xFFB18CFFu], SubspaceHudModel.Accent);
    }

    [Fact]
    public void TransitShowsTimeToTheAutoBrakePlusBraking()
    {
        double reserve = SubspaceBudget.Reserve(S, 2, Ref, 3);
        var v = SubspaceHudModel.View(In(phase: HudPhase.Transit, stored: 3000, speed: 30000), S, W);
        Assert.Equal((3000 - reserve) / 20 + 3, v.EnduranceSeconds, 9);
        Assert.Equal(SubspaceBudget.Estimate(3000, 20, 0, reserve, 30000, 0, 3).Metres, v.RangeMetres, 6);
        Assert.Equal("IN SUBSPACE", v.Status);
    }

    [Fact]
    public void Formats()
    {
        Assert.Equal("03:24", SubspaceHudModel.Duration(204.9));
        Assert.Equal("1:00:05", SubspaceHudModel.Duration(3605));
        Assert.Equal("∞", SubspaceHudModel.Duration(double.PositiveInfinity));
        Assert.Equal("--:--", SubspaceHudModel.Duration(double.NaN));
        Assert.Equal("6,100 km", SubspaceHudModel.Distance(6_100_000));
        Assert.Equal("8.4 km", SubspaceHudModel.Distance(8_400));
        Assert.Equal("—", SubspaceHudModel.Distance(double.NaN));
    }

    [Fact]
    public void CountdownRisesInIntensityAndSettles()
    {
        Assert.True(SubspaceHudModel.Intensity(3) < SubspaceHudModel.Intensity(2));
        Assert.True(SubspaceHudModel.Intensity(2) < SubspaceHudModel.Intensity(1));
        var start = SubspaceHudModel.Pulse(1, 0);
        var settled = SubspaceHudModel.Pulse(1, 2);
        Assert.True(start.Scale > 1.5 && start.Opacity == 0);
        Assert.Equal(1, settled.Scale, 9);
        Assert.Equal(1, settled.Opacity, 9);
        Assert.True(settled.Glow < start.Glow);
    }

    [Theory]
    [InlineData(new[] { 3, 2, 1 }, true, true, false, null)]
    [InlineData(new[] { 3, 2, 1, 0 }, true, true, true, null)]
    [InlineData(new[] { 3, 2 }, true, false, false, null)]                 // released at 1.5 s
    [InlineData(new int[0], false, false, false, null)]                     // refused before any charge
    [InlineData(new[] { 3, 1 }, true, true, false, "not 3,2,1")]
    [InlineData(new[] { 3, 2, 2, 1 }, true, true, false, "not 3,2,1")]
    [InlineData(new[] { 3, 2 }, true, true, false, "breach after countdown")]
    [InlineData(new[] { 3, 2, 1 }, true, true, true, "wait not shown")]
    [InlineData(new[] { 3, 0, 2, 1 }, true, true, true, "before the countdown completed")]
    [InlineData(new[] { 3 }, false, false, false, "without a charge")]
    public void CountdownJudge(int[] shown, bool charged, bool breached, bool waited, string? failure)
    {
        var verdict = SubspaceHudModel.JudgeCountdown(shown, charged, breached, waited);
        if (failure == null)
            Assert.Null(verdict);
        else
            Assert.Contains(failure, verdict);
    }

    [Fact]
    public void NormalStatesHaveNoAlertLineAbnormalOnesDo()
    {
        Assert.Null(SubspaceHudModel.View(In(), S, W).Alert);                                                   // ready, 72 %
        Assert.Null(SubspaceHudModel.View(In(mode: EnergyMode.Unlimited, stored: 0), S, W).Alert);                // Creative: no footer
        Assert.Null(SubspaceHudModel.View(In(phase: HudPhase.Transit, stored: 3000, speed: 30000), S, W).Alert);  // in subspace
        Assert.Contains("LOW CHARGE", SubspaceHudModel.View(In(stored: 900), S, W).Alert);
        Assert.StartsWith("INSUFFICIENT CHARGE", SubspaceHudModel.View(In(stored: 100), S, W).Alert);
        Assert.StartsWith("AUTO-BRAKE", SubspaceHudModel.View(In(phase: HudPhase.Braking, stored: 90, speed: 30000, brake: true), S, W).Alert);
        Assert.Equal("SUBSPACE GENERATOR REQUIRED", SubspaceHudModel.View(In(why: "Subspace Generator required"), S, W).Alert);
    }

    [Fact]
    public void DevCapIsShownApartOnlyWhileItBinds()
    {
        Assert.True(SubspaceHudModel.View(In(mode: EnergyMode.Unlimited, stored: 0), S, W).CapBinding);   // Creative: ∞ range, the cap limits
        Assert.True(SubspaceHudModel.View(In(), S, W).CapBinding);                                         // 72 %: 6,000 km of charge, 232 km of cap
        Assert.False(SubspaceHudModel.View(In(stored: 100), S, W).CapBinding);                             // no usable charge: range 0
        Assert.False(SubspaceHudModel.View(In(why: "Subspace Generator required"), S, W).CapBinding);
        var longCap = W with { MaxActivationSeconds = 3600 };
        Assert.False(SubspaceHudModel.View(In(stored: 400), S, longCap).CapBinding);                       // energy, not the cap, is the limit
        Assert.Contains("DEV LIMIT 10 s", SubspaceHudModel.View(In(), S, W).Limit);
    }

    [Fact]
    public void SuiteHasTheHudCases()
    {
        var names = AutotestPlan.Subspace(faultInjection: true).Select(c => c.Name).ToList();
        foreach (var n in new[] { "hud-low-charge", "hud-waiting", "hud-unlimited-missing", "charge-cancel", "energy-cancel", "energy-insufficient" })
            Assert.Contains(n, names);
        Assert.DoesNotContain("hud-waiting", AutotestPlan.Subspace(false).Select(c => c.Name));
    }

    [Fact]
    public void NormalPlayHasNoDurationLimit()
    {
        // 6.5-8: without a development limit the cap is never the binding figure
        var v = SubspaceHudModel.View(In(), S, WarpSettings.Gameplay);
        Assert.Equal("NO LIMIT", v.Limit);
        Assert.True(double.IsPositiveInfinity(v.LimitMetres));
        Assert.False(v.CapBinding);
        Assert.False(SubspaceHudModel.View(In(mode: EnergyMode.Unlimited), S, WarpSettings.Gameplay).CapBinding);
    }
}
