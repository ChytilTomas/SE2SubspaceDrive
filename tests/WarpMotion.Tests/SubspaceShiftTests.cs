using SE2SubspaceDrive;
using Xunit;

namespace SE2SubspaceDrive.Tests;

/// <summary>Phase 6.5-9: warp-level changes in the energy accounting (the ledger, the billing level, the HUD).</summary>
public class SubspaceShiftTests
{
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    public void Survival_always_accounts_and_the_test_override_needs_the_arm(bool creative, bool armed, bool testAccounting)
    {
        var mode = SubspaceBudget.Mode(creative, armed, testAccounting);
        Assert.Equal(!creative || (armed && testAccounting) ? EnergyMode.Accounting : EnergyMode.Unlimited, mode);
        if (!creative)
            Assert.Equal(EnergyMode.Accounting, mode);   // Survival: finite energy, armed or not
    }

    // Mechanics tests: pinned to the previous linear balance (no baseline, rates 1 / 5 / 20) so the hand-checked figures stay
    // valid; the shipped balance values are covered in SubspaceBudgetTests.BalanceB*.
    private static readonly SubspaceSettings S = new() { BaselineTonnes = 0, Rate = [1, 5, 20] };
    private const double Ref = 1_000_000;          // 1,000 t
    private const double Ta = 1.5, Td = 3;

    private static EnergyLedger Engaged(int level, double mass = Ref)
    {
        var l = new EnergyLedger(level);
        l.Engage(S, mass);
        return l;
    }

    private static (bool Ok, double Debit, double Need) Shift(EnergyLedger l, int to, double stored = 1e9, double speed = 0, double mass = Ref,
        bool breached = true, bool accounting = true) => l.TryShift(S, to, breached, accounting, speed, mass, stored, Ta, Td);

    // ---- billing level -------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(0, 3000, 0)]
    [InlineData(0, 3001, 1)]            // faster than Warp I: still billed as Warp II while that speed is travelled
    [InlineData(0, 9999, 1)]
    [InlineData(0, 10000, 1)]
    [InlineData(0, 10001, 2)]
    [InlineData(0, 30000, 2)]
    [InlineData(1, 5000, 1)]
    [InlineData(1, 12000, 2)]
    [InlineData(2, 0, 2)]               // the selected level is a floor, never lowered by a low speed
    [InlineData(2, 3000, 2)]
    [InlineData(1, 1e9, 2)]             // an impossible speed clamps to the highest level
    public void BillingIsTheHigherOfSelectedAndTravelled(int selected, double speed, int expected) =>
        Assert.Equal(expected, SubspaceBudget.BillingLevel(selected, speed));

    [Fact]
    public void LevelTableAndBillingBandsShareTheSpeeds() =>
        Assert.Equal([3000.0, 10000.0, 30000.0], SubspaceBudget.LevelSpeeds);

    [Fact]
    public void DownshiftIsBilledAtTheSpeedStillTravelled()
    {
        // III to I from cruise: the real 3 s smoothstep deceleration. The billed level never undercuts the speed band travelled.
        var motion = new WarpMotion(30000, WarpSettings.Default);
        motion.Advance(5);
        var ledger = Engaged(2);
        Assert.True(Shift(ledger, 0, speed: motion.Speed).Ok);
        motion.ChangeSpeed(3000);
        double billed = 0, flat = 0, step = 1 / 60.0;
        int previous = 2;
        for (double t = 0; t < 4; t += step)
        {
            int level = ledger.Billing(motion.Speed);
            Assert.True(level <= previous, "the billed level only falls as the speed falls");
            Assert.True(SubspaceBudget.LevelSpeeds[level] + 0.5 >= motion.Speed, "never billed below the band of the speed travelled");
            if (motion.Speed > SubspaceBudget.LevelSpeeds[0] + 0.5)
                Assert.True(level >= 1, "above Warp I speed the energy is not billed as Warp I");
            previous = level;
            billed += SubspaceBudget.Rate(S, level, Ref) * step;
            flat += SubspaceBudget.Rate(S, 0, Ref) * step;
            motion.Advance(step);
        }
        Assert.Equal(0, ledger.Billing(motion.Speed));
        Assert.True(billed > flat, "selecting Warp I while still fast must not be billed as Warp I");
        Assert.True(billed < SubspaceBudget.Rate(S, 2, Ref) * 4, "but it is cheaper than staying at Warp III");
    }

    // ---- engagement cost of a shift ------------------------------------------------------------------------------------

    [Theory]
    [InlineData(0, 1, 10)]      // I to II pays 20 - 10
    [InlineData(0, 2, 30)]      // I to III pays 40 - 10
    [InlineData(1, 2, 20)]
    public void UpshiftPaysOnlyTheExtraEngagementCost(int from, int to, double extra)
    {
        var l = Engaged(from);
        var (ok, debit, need) = Shift(l, to);
        Assert.True(ok);
        Assert.Equal(extra, debit, 9);
        Assert.Equal(S.EngageCost[to], l.EngagePaid, 9);
        Assert.Equal(to, l.Level);
        Assert.Equal(SubspaceBudget.Required(S, to, Ref, Ta, Td, extra), need, 9);
    }

    [Fact]
    public void DownshiftCostsAndRefundsNothingAndKeepsTheCredit()
    {
        var l = Engaged(2);
        var (ok, debit, need) = Shift(l, 0, stored: 0);        // even with no charge at all, slowing down is never refused
        Assert.True(ok);
        Assert.Equal(0, debit);
        Assert.Equal(0, need);
        Assert.Equal(0, l.Level);
        Assert.Equal(40, l.EngagePaid, 9);                     // no refund: the credit stays
    }

    [Fact]
    public void ReturningToAPaidLevelIsFree()
    {
        var l = Engaged(2);
        Shift(l, 0);
        var (ok, debit, _) = Shift(l, 2);
        Assert.True(ok);
        Assert.Equal(0, debit, 9);
        Assert.Equal(0, l.ShiftPaid, 9);
    }

    [Fact]
    public void RepeatedSwitchingNeverCostsLessThanEngagingOnceAtTheHighestLevel()
    {
        var rng = new Random(65);
        for (int run = 0; run < 200; run++)
        {
            int start = rng.Next(3);
            var l = Engaged(start);
            int highest = start;
            double paid = l.EngagePaid;
            for (int i = 0; i < 40; i++)
            {
                int to = rng.Next(3);
                var (ok, debit, _) = Shift(l, to, speed: rng.NextDouble() * 30000);
                Assert.True(ok);
                paid += debit;
                highest = Math.Max(highest, to);
            }
            // path independent: the engagement cost paid in total equals the direct cost of the highest level reached, no less and no more
            Assert.Equal(S.EngageCost[highest], paid, 6);
            Assert.Equal(paid, l.EngagePaid, 6);
        }
    }

    [Fact]
    public void OscillationIsNotAnEnergyLoophole()
    {
        var l = Engaged(0);
        double paid = l.EngagePaid;
        for (int i = 0; i < 100; i++)
            paid += Shift(l, i % 2 == 0 ? 2 : 0).Debit;
        Assert.Equal(40, paid, 9);                              // the same as engaging at Warp III directly
    }

    [Fact]
    public void EngagementCostScalesWithTheMassAtTheTimeOfTheShift()
    {
        var l = Engaged(0, Ref);                                // paid 10 at 1,000 t
        var (_, debit, _) = Shift(l, 2, mass: 3 * Ref);         // Warp III at 3,000 t costs 120 in total
        Assert.Equal(120 - 10, debit, 9);
        Assert.Equal(120, l.EngagePaid, 9);
    }

    // ---- gate and atomic refusal ---------------------------------------------------------------------------------------

    [Fact]
    public void UpshiftNeedsTheExtraCostTheReserveAndTheRamp()
    {
        double need = 30 + SubspaceBudget.Reserve(S, 2, Ref, Td) + SubspaceBudget.Rate(S, 2, Ref) * (Ta + 1);   // 30 + 100 + 50
        Assert.Equal(180, need, 9);
        Assert.False(Shift(Engaged(0), 2, stored: need - 0.001).Ok);
        Assert.True(Shift(Engaged(0), 2, stored: need).Ok);
    }

    [Fact]
    public void ARefusedUpshiftChangesNothing()
    {
        var l = Engaged(1);
        var (ok, debit, need) = Shift(l, 2, stored: 10);
        Assert.False(ok);
        Assert.Equal(0, debit);
        Assert.True(need > 10);
        Assert.Equal((1, 20.0, 0, 0.0, 1), (l.Level, l.EngagePaid, l.Shifts, l.ShiftPaid, l.Refused));
        Assert.Equal(1, l.Billing(0));
    }

    [Fact]
    public void UpshiftWhileStillFastNeedsTheReserveOfTheFasterLevel()
    {
        // selected II after III, still at 25 km/s: billed (and reserved) as III even though the selection is lower
        var l = Engaged(2);
        Shift(l, 0);
        Assert.Equal(2, l.Billing(25000));
        var (_, _, need) = Shift(l, 1, stored: 1e9, speed: 25000);
        double expected = SubspaceBudget.Required(S, 2, Ref, Ta, Td, 0);
        Assert.Equal(expected, need, 9);
    }

    [Fact]
    public void BeforeTheBreachNothingIsPaidAndAnUpshiftNeedsTheWholeGate()
    {
        var l = new EnergyLedger(0);
        var (ok, debit, need) = Shift(l, 2, stored: 1e9, breached: false);
        Assert.True(ok);
        Assert.Equal(0, debit);
        Assert.Equal(SubspaceBudget.Required(S, 2, Ref, Ta, Td), need, 9);
        Assert.False(Shift(new EnergyLedger(0), 2, stored: need - 0.01, breached: false).Ok);
        Assert.True(Shift(l, 0, stored: 0, breached: false).Ok);   // back down is always possible
    }

    [Fact]
    public void UnlimitedEnergyAlwaysChangesWithoutPaying()
    {
        var l = Engaged(0);
        var (ok, debit, need) = Shift(l, 2, stored: 0, accounting: false);
        Assert.True(ok);
        Assert.Equal((0.0, 0.0, 2), (debit, need, l.Level));
        Assert.Equal(0, l.ShiftPaid);
    }

    [Fact]
    public void SameLevelIsANoOp()
    {
        var l = Engaged(1);
        var (ok, debit, _) = Shift(l, 1, stored: 0);
        Assert.True(ok);
        Assert.Equal(0, debit);
        Assert.Equal(0, l.Shifts);
    }

    // ---- reserve and consumption follow the billed level -----------------------------------------------------------------

    [Fact]
    public void ReserveAndConsumptionFollowTheBilledLevel()
    {
        var l = Engaged(0);
        Assert.Equal(S.Rate[0], SubspaceBudget.Rate(S, l.Billing(3000), Ref));
        Shift(l, 2);
        int bill = l.Billing(3000);                             // upshifted: billed as III at once, before the ramp has finished
        Assert.Equal(2, bill);
        Assert.Equal(20, SubspaceBudget.Rate(S, bill, Ref));
        Assert.Equal(100, SubspaceBudget.Reserve(S, bill, Ref, Td), 9);
        Shift(l, 1);                                            // III to II at 30 km/s: still III until 10 km/s
        Assert.Equal(2, l.Billing(30000));
        Assert.Equal(2, l.Billing(10001));
        Assert.Equal(1, l.Billing(10000));
    }

    // ---- HUD synchronisation --------------------------------------------------------------------------------------------

    private static readonly WarpSettings W = WarpSettings.Default with { MaxActivationSeconds = 10, AccelerationSeconds = Ta, DecelerationSeconds = (int)Td };

    private static HudInput In(int level, int bill, HudPhase phase, double stored = 3000, double speed = 10000) =>
        new(level, new[] { "I", "II", "III" }[level], new[] { 3000.0, 10000, 30000 }[level], phase, speed, false, null,
            EnergyMode.Accounting, stored, 6000, Ref, false, bill);

    [Fact]
    public void HudInTransitUsesTheBilledLevelForRateAndReserve()
    {
        // selected I while billed as III (downshift in progress): the panel's endurance is the one the debit and the auto-brake use
        var v = SubspaceHudModel.View(In(0, 2, HudPhase.Transit), S, W);
        double rate = SubspaceBudget.Rate(S, 2, Ref), reserve = SubspaceBudget.Reserve(S, 2, Ref, Td);
        Assert.Equal(SubspaceHudModel.Duration(SubspaceBudget.SecondsToBrake(3000, rate, reserve) + Td), v.Endurance);
        Assert.Equal(LevelName(0), v.LevelName);                // the shown level is the selected one
        var plain = SubspaceHudModel.View(In(0, -1, HudPhase.Transit), S, W);
        Assert.NotEqual(plain.Endurance, v.Endurance);          // without the billed level it would use Warp I
    }

    [Fact]
    public void HudAtRestIgnoresTheBilledLevel()
    {
        var a = SubspaceHudModel.View(In(1, 2, HudPhase.Idle), S, W);
        var b = SubspaceHudModel.View(In(1, -1, HudPhase.Idle), S, W);
        Assert.Equal(b.Text, a.Text);
    }

    private static string LevelName(int i) => new[] { "I", "II", "III" }[i];
}
