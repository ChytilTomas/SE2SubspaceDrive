namespace SE2SubspaceDrive;

/// <summary>
/// The approved Survival balance: Candidate B "Balanced" (planning/balance/BALANCE_RECOMMENDATION.md, approved 19 Dec 2026).
/// 1 SC = 1,000 kW·s, the native container unit. Costs and rates are per reference mass of BILLED mass: the actual assembly
/// mass (generators included, counted once through the grids) plus an additive field-maintenance baseline. The baseline only
/// prices warp; physics, movement and collision keep the actual mass. Every value can be overridden in subspace.json.
/// </summary>
internal sealed record SubspaceSettings
{
    public const double KilowattSecondsPerSC = 1000;
    public double CompactCapacity { get; init; } = 500;       // SC; informational, as below
    public double CompactRecharge { get; init; } = 0.8;       // SC/s (0.8 MW); informational, as below
    public double StandardCapacity { get; init; } = 6000;     // SC; informational: the block definition holds the real value
    public double StandardRecharge { get; init; } = 10;       // SC/s (10 MW); informational, as above
    public double CapitalCapacity { get; init; } = 30000;     // SC; informational, as above
    public double CapitalRecharge { get; init; } = 40;        // SC/s (40 MW); informational, as above
    public double ReferenceMassTonnes { get; init; } = 1000;
    public double BaselineTonnes { get; init; } = 500;        // added to the actual mass for billing only; no floor
    public double ReserveMarginSeconds { get; init; } = 2;
    public double[] Rate { get; init; } = [2.5, 18, 150];     // SC/s per reference billed mass, Warp I-III
    public double[] EngageCost { get; init; } = [10, 20, 40]; // SC per reference billed mass, Warp I-III

    /// <summary>
    /// The saved-charge reference capacity (SC): a generator's charge is written to the world save as a fraction of this fixed
    /// value, never of the block's current capacity, so a capacity change (Capital 24,000 to 30,000 SC) neither creates nor
    /// destroys charge. Standard: 6,000 SC (the native format, unchanged). Capital: 24,000 SC (its capacity until 19 Dec 2026).
    /// Compact (1.5 m): 500 SC, its first capacity; keep it when the capacity changes.
    /// </summary>
    public const double StandardSavedReferenceSC = 6000, CapitalSavedReferenceSC = 24000, CompactSavedReferenceSC = 500;
}

/// <summary>Unlimited: normal Creative (a generator is still required). Accounting: Survival, or an armed development test.</summary>
internal enum EnergyMode { Unlimited, Accounting }

/// <summary>What the future HUD reads (research §14.8). Infinite seconds and range: unlimited Creative energy.</summary>
internal sealed record SubspaceSnapshot(string Level, EnergyMode Mode, double StoredSC, double CapacitySC, double ConsumptionSCps,
    double RechargeSCps, double SecondsToBrake, double RangeMetres, string State)
{
    public double Percent => CapacitySC > 0 ? 100 * StoredSC / CapacitySC : 0;
}

/// <summary>Pure budget model: no game types, unit-tested. All energies in SC, masses in kg, times in s.</summary>
internal static class SubspaceBudget
{
    /// <summary>The Survival-accounting test override applies only with the development arm file present.</summary>
    public static EnergyMode Mode(bool creative, bool devArmed, bool testAccounting) =>
        !creative || (devArmed && testAccounting) ? EnergyMode.Accounting : EnergyMode.Unlimited;

    /// <summary>The mass warp is billed for (kg): the actual assembly mass plus the additive baseline. Billing only.</summary>
    public static double BilledMass(SubspaceSettings s, double massKg) => Math.Max(0, s.BaselineTonnes) * 1000 + Math.Max(0, massKg);

    public static double MassFactor(SubspaceSettings s, double massKg) => BilledMass(s, massKg) / (s.ReferenceMassTonnes * 1000);
    public static double Rate(SubspaceSettings s, int level, double massKg) => s.Rate[level] * MassFactor(s, massKg);
    public static double EngageCost(SubspaceSettings s, int level, double massKg) => s.EngageCost[level] * MassFactor(s, massKg);

    /// <summary>An upshift in transit pays only the engagement cost beyond what was already paid.</summary>
    public static double ShiftCost(SubspaceSettings s, int level, double massKg, double paidSC) => Math.Max(0, EngageCost(s, level, massKg) - paidSC);

    /// <summary>Braking reserve = consumption rate × (braking time + margin).</summary>
    public static double Reserve(SubspaceSettings s, int level, double massKg, double brakeSeconds) =>
        Rate(s, level, massKg) * (brakeSeconds + s.ReserveMarginSeconds);

    /// <summary>E8: the charge an engagement needs: its cost, the reserve, and acceleration plus one second of cruise.</summary>
    public static double Required(SubspaceSettings s, int level, double massKg, double accelSeconds, double brakeSeconds) =>
        Required(s, level, massKg, accelSeconds, brakeSeconds, EngageCost(s, level, massKg));

    /// <summary>E8 with an explicit engagement part: the whole cost at activation, only the extra cost of an upshift in transit.</summary>
    public static double Required(SubspaceSettings s, int level, double massKg, double accelSeconds, double brakeSeconds, double engageSC) =>
        engageSC + Reserve(s, level, massKg, brakeSeconds) + Rate(s, level, massKg) * (accelSeconds + 1);

    /// <summary>Warp I-III target speeds (m/s). The plugin's level table is built from these, so the two cannot drift apart.</summary>
    public static readonly double[] LevelSpeeds = [3000, 10000, 30000];

    /// <summary>
    /// The level the energy is billed at: the selected level, or the lowest faster level whose speed band holds the speed the
    /// ship actually travels at. Selecting a lower level while still moving fast keeps paying for that speed until it is shed.
    /// </summary>
    public static int BillingLevel(int selected, double speed)
    {
        int last = LevelSpeeds.Length - 1;
        for (int l = Math.Clamp(selected, 0, last); l < last; l++)
            if (LevelSpeeds[l] + 0.5 >= speed)
                return l;
        return last;
    }

    /// <summary>Brake now when the next step would leave no more than the reserve.</summary>
    public static bool ShouldBrake(double storedSC, double rateSCps, double reserveSC, double stepSeconds) =>
        storedSC - rateSCps * stepSeconds <= reserveSC;

    /// <summary>Endurance and unobstructed range from rest (engagement not yet paid) or in cruise (engageSC 0, accelSeconds 0).</summary>
    public static (double Seconds, double Metres) Estimate(double storedSC, double rateSCps, double engageSC, double reserveSC,
        double speed, double accelSeconds, double brakeSeconds)
    {
        if (!(rateSCps > 0))
            return (double.PositiveInfinity, double.PositiveInfinity);
        double cruise = Math.Max(0, (storedSC - engageSC - reserveSC - rateSCps * accelSeconds) / rateSCps);
        return (accelSeconds + cruise + brakeSeconds, speed * accelSeconds / 2 + speed * cruise + speed * brakeSeconds / 2);
    }

    /// <summary>Seconds of cruise left before the reserve forces braking.</summary>
    public static double SecondsToBrake(double storedSC, double rateSCps, double reserveSC) =>
        rateSCps > 0 ? Math.Max(0, (storedSC - reserveSC) / rateSCps) : double.PositiveInfinity;

    /// <summary>A stored value the accounting must never trust.</summary>
    public static string? InvalidState(double storedSC, double capacitySC) =>
        !double.IsFinite(storedSC) || !double.IsFinite(capacitySC) ? "not a number"
        : capacitySC <= 0 ? "no capacity"
        : storedSC < 0 ? "negative charge"
        : storedSC > capacitySC * (1 + 1e-9) + 1e-6 ? "charge above capacity"
        : null;

    /// <summary>
    /// Load: the native ratio for a saved generator charge. The save holds charge ÷ <paramref name="referenceSC"/> (see
    /// <see cref="SubspaceSettings.CapitalSavedReferenceSC"/>); the absolute charge is kept and clamped into [0, capacity].
    /// An invalid saved value (NaN, infinite) loads as empty, never as charge.
    /// </summary>
    public static double LoadedRatio(double savedRatio, double referenceSC, double capacitySC) =>
        !double.IsFinite(savedRatio) || !(capacitySC > 0) || !(referenceSC > 0) ? 0 : Math.Clamp(savedRatio * referenceSC, 0, capacitySC) / capacitySC;

    /// <summary>Save: the value written for a native charge ratio (charge ÷ capacity): charge ÷ the reference capacity.</summary>
    public static double SavedRatio(double nativeRatio, double referenceSC, double capacitySC) =>
        !double.IsFinite(nativeRatio) || !(capacitySC > 0) || !(referenceSC > 0) ? 0 : Math.Clamp(nativeRatio, 0, 1) * capacitySC / referenceSC;

    /// <summary>One debit: never more than what is stored; the unpaid rest is a shortfall, never negative charge.</summary>
    public static (double Paid, double Shortfall) Debit(double storedSC, double amountSC)
    {
        double paid = Math.Clamp(amountSC, 0, Math.Max(0, storedSC));
        return (paid, Math.Max(0, amountSC - paid));
    }
}

/// <summary>
/// The accounting of warp-level changes (Phase 6.5-9, pure and unit-tested). One engagement credit: the engagement cost already
/// paid. A level needs an engagement cost of EngageCost(level, mass); an upshift pays only what exceeds the credit, a downshift
/// refunds nothing and costs nothing, and going back up to a level already paid for is free. The total engagement cost of any
/// path is therefore the cost of the highest level reached, exactly what engaging directly at that level would have cost, so
/// repeated switching can never be cheaper than engaging once. Consumption follows <see cref="SubspaceBudget.BillingLevel"/>.
/// </summary>
internal sealed class EnergyLedger(int level)
{
    public int Level { get; private set; } = level;
    /// <summary>The activation level, or the one the pre-commit gate is asked about (never after the breach).</summary>
    public void SetInitial(int to) => Level = to;
    public double EngagePaid { get; private set; }
    public double ShiftPaid { get; private set; }
    public int Shifts { get; private set; }
    public int Refused { get; private set; }

    /// <summary>The breach: the engagement cost of the level selected then becomes the credit.</summary>
    public void Engage(SubspaceSettings s, double massKg) => EngagePaid = SubspaceBudget.EngageCost(s, Level, massKg);

    public int Billing(double speed) => SubspaceBudget.BillingLevel(Level, speed);

    /// <summary>
    /// One atomic level change. Unlimited energy always succeeds. Before the breach nothing is paid and an upshift needs the whole
    /// E8 charge of the new level; in transit an upshift needs its extra engagement cost, the reserve of the billed level and one
    /// second after the ramp, and a downshift always succeeds. Nothing changes on a refusal.
    /// </summary>
    public (bool Ok, double Debit, double Need) TryShift(SubspaceSettings s, int to, bool breached, bool accounting, double speed,
        double massKg, double storedSC, double accelSeconds, double brakeSeconds)
    {
        if (to == Level)
            return (true, 0, 0);
        if (!accounting)
        {
            (Level, Shifts) = (to, Shifts + 1);
            return (true, 0, 0);
        }
        bool up = to > Level;
        double need = 0, extra = 0;
        if (!breached)
        {
            if (up)
                need = SubspaceBudget.Required(s, to, massKg, accelSeconds, brakeSeconds);
        }
        else if (up)
        {
            extra = SubspaceBudget.ShiftCost(s, to, massKg, EngagePaid);
            need = SubspaceBudget.Required(s, SubspaceBudget.BillingLevel(to, speed), massKg, accelSeconds, brakeSeconds, extra);
        }
        if (storedSC < need)
        {
            Refused++;
            return (false, 0, need);
        }
        Level = to;
        Shifts++;
        EngagePaid += extra;
        ShiftPaid += extra;
        return (true, extra, need);
    }
}

/// <summary>
/// Generator charge persistence, format 2 (20 Dec 2026). The native save field <c>ResourceContainerObjectBuilder.CurrentChargeLevel</c>
/// is validated to [0, 1] (<c>[FixedPointRange(0.0, 1.0)]</c>; out-of-range values are clamped by the engine), so it cannot hold
/// charge in units of a reference smaller than the capacity (format 1 wrote 30,000 / 24,000 = 1.25 for a full Capital; the engine
/// kept 1.0 = 24,000 SC). Format 2:
/// <list type="bullet">
/// <item>The field holds the engine's own value: charge ÷ the block's capacity at save time, always in [0, 1].</item>
/// <item>A marker on the block's saved display name records that capacity (<c>[SubspaceCharge:2:30000]</c>), so the absolute
/// charge is field × marker capacity, whatever the capacity is when it is loaded (a later capacity change neither creates nor
/// destroys charge; it is clamped into the new capacity).</item>
/// <item>No marker: a save from before format 2 (or a blueprint or clipboard copy, which carries no marker): the field is charge
/// ÷ the legacy reference (Standard 6,000 SC, Capital 24,000 SC), as every earlier build wrote it.</item>
/// </list>
/// The marker is written only by the world save and grid splitting and stripped again at load (the Share Subspace Charge
/// mechanism), so a loaded save never applies a migration factor twice.
/// </summary>
internal static class ChargePersistence
{
    public const int Format = 2;
    public const string ShareMarker = "\n[SubspaceShare:1]";
    private const string ChargeTag = "\n[SubspaceCharge:";

    /// <summary>The marker for a generator saved in format 2 with capacity <paramref name="capacitySC"/>.</summary>
    public static string ChargeMarker(double capacitySC) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{ChargeTag}{Format}:{capacitySC:R}]");

    /// <summary>A saved display name split into the player's name and the plugin's markers (any order, each removed).</summary>
    public readonly record struct Markers(string Name, bool Shared, double? SavedCapacitySC, string? Problem)
    {
        public bool Any => Shared || SavedCapacitySC != null || Problem != null;
    }

    public static Markers Parse(string? raw)
    {
        string name = raw ?? "";
        bool shared = false;
        double? capacity = null;
        string? problem = null;
        for (int guard = 0; guard < 8; guard++)
        {
            int s = name.IndexOf(ShareMarker, StringComparison.Ordinal);
            if (s >= 0)
            {
                shared = true;
                name = name.Remove(s, ShareMarker.Length);
                continue;
            }
            int c = name.IndexOf(ChargeTag, StringComparison.Ordinal);
            if (c < 0)
                break;
            int end = name.IndexOf(']', c);
            if (end < 0)
            {
                problem = "unterminated charge marker";
                name = name[..c];
                break;
            }
            string body = name[(c + ChargeTag.Length)..end];
            name = name.Remove(c, end - c + 1);
            int colon = body.IndexOf(':');
            if (colon < 0 || body[..colon] != Format.ToString(System.Globalization.CultureInfo.InvariantCulture))
                problem = $"unknown charge format '{body}'";
            else if (double.TryParse(body[(colon + 1)..], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double cap) &&
                double.IsFinite(cap) && cap > 0)
                capacity = cap;
            else
                problem = $"invalid saved capacity '{body}'";
        }
        return new(name, shared, capacity, problem);
    }

    /// <summary>
    /// Load: the native ratio (charge ÷ current capacity) for a saved field value. Format 2 (a valid marker capacity): field ×
    /// that capacity; otherwise field × the legacy reference. The absolute charge is clamped into [0, capacity]; invalid → empty.
    /// </summary>
    public static double LoadedRatio(double field, double? savedCapacitySC, double legacyReferenceSC, double capacitySC) =>
        SubspaceBudget.LoadedRatio(field, savedCapacitySC is { } c && double.IsFinite(c) && c > 0 ? c : legacyReferenceSC, capacitySC);

    /// <summary>
    /// Save: the field value for a native ratio. Format 2 (world save, grid split; the marker is written alongside): the native
    /// ratio itself. Otherwise (blueprint, clipboard; no marker) the legacy reference units, bounded to the engine's [0, 1]: a
    /// copy of a Capital holding more than 24,000 SC keeps 24,000 SC.
    /// </summary>
    public static double FieldForSave(double nativeRatio, bool format2, double legacyReferenceSC, double capacitySC) =>
        !double.IsFinite(nativeRatio) ? 0
        : format2 ? Math.Clamp(nativeRatio, 0, 1)
        : Math.Clamp(SubspaceBudget.SavedRatio(nativeRatio, legacyReferenceSC, capacitySC), 0, 1);
}
