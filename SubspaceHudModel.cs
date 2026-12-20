using System.Globalization;

namespace SE2SubspaceDrive;

/// <summary>Where the drive is in one activation, as the HUD shows it.</summary>
internal enum HudPhase { Idle, Charging, Transit, Braking }

/// <summary>The colour rule (research §14.8): level accent, amber low, orange auto-brake, red depleted, grey unavailable.</summary>
internal enum HudTone { Level, Low, AutoBrake, Depleted, Unavailable }

/// <summary>What the server knows for one HUD sample. <see cref="Unavailable"/>: why no generator can be used (null: one can).</summary>
internal readonly record struct HudInput(int Level, string LevelName, double LevelSpeed, HudPhase Phase, double Speed, bool EnergyBrake,
    string? Unavailable, EnergyMode Mode, double StoredSC, double CapacitySC, double MassKg, bool Shortfall, int BillLevel = -1);

/// <summary>One immutable HUD state: the panel only copies these strings and numbers.</summary>
internal sealed record HudView(int Level, string LevelName, HudPhase Phase, HudTone Tone, bool Unlimited, double BarPercent,
    string Percent, string Charge, string Endurance, string Range, string Limit, string Status,
    double EnduranceSeconds, double RangeMetres, double LimitMetres)
{
    /// <summary>The compact panel's fourth line: only an abnormal state (low, auto-brake, depleted, unavailable) shows it.</summary>
    public string? Alert => Tone == HudTone.Level ? null : Status;

    /// <summary>The development transit cap is the limit that binds (shown apart from the resource panel); never for an unusable drive.</summary>
    public bool CapBinding => Tone != HudTone.Unavailable && LimitMetres < RangeMetres;

    public string Text => string.Create(CultureInfo.InvariantCulture,
        $"level={LevelName} phase={Phase} tone={Tone} unlimited={Unlimited} bar={BarPercent:F1} pct={Percent} charge={Charge} endurance={Endurance} range={Range} limit={Limit} cap={CapBinding} alert={Alert} status={Status}");
}

/// <summary>
/// Phase 6.5-4: the pure HUD model (no game types, unit-tested). Energy figures come from <see cref="SubspaceBudget"/>, so
/// the panel shows exactly what the gate and the auto-brake use: mass, engagement cost, acceleration, braking and reserve.
/// Range is the energy-based estimate; the development transit-duration cap is a separate figure, never mixed in.
/// </summary>
internal static class SubspaceHudModel
{
    public const double LowFraction = 0.2;
    public const string Initiating = "INITIATING SUBSPACE DRIVE";
    public const string WaitingText = "WAITING FOR ROUTE CLEARANCE";
    public const string Infinity = "∞";
    public const string None = "—";

    /// <summary>ARGB: Warp I-III accents, then amber, orange, red, grey.</summary>
    public static readonly uint[] Accent = [0xFF53D9E8, 0xFF6495FF, 0xFFB18CFF];
    public const uint Amber = 0xFFFFB020, Orange = 0xFFFF7A1A, Red = 0xFFFF3B30, Grey = 0xFF7D878C;

    public static uint Colour(HudTone tone, int level) => tone switch
    {
        HudTone.Low => Amber,
        HudTone.AutoBrake => Orange,
        HudTone.Depleted => Red,
        HudTone.Unavailable => Grey,
        _ => Accent[Math.Clamp(level, 0, Accent.Length - 1)],
    };

    /// <summary>The development transit-duration cap as a distance: ramp up and down at mean v/2, cruise between.</summary>
    public static double LimitMetres(double speed, WarpSettings w)
    {
        if (!w.Limited)
            return double.PositiveInfinity;   // 6.5-8: no duration limit, never the binding one
        double cruise = Math.Max(0, w.MaxActivationSeconds - w.AccelerationSeconds - w.DecelerationSeconds);
        return speed * (w.AccelerationSeconds / 2 + cruise + w.DecelerationSeconds / 2.0);
    }

    public static HudView View(HudInput i, SubspaceSettings s, WarpSettings w)
    {
        double limit = LimitMetres(i.LevelSpeed, w);
        string limitText = w.Limited ? string.Create(CultureInfo.InvariantCulture, $"DEV LIMIT {w.MaxActivationSeconds} s · {Distance(limit)}") : "NO LIMIT";
        string phase = i.Phase switch
        {
            HudPhase.Charging => "CHARGING",
            HudPhase.Transit => "IN SUBSPACE",
            HudPhase.Braking => "DECELERATING",
            _ => "READY",
        };
        if (i.Unavailable != null)
            return new(i.Level, i.LevelName, i.Phase, HudTone.Unavailable, false, 0, None, None, "--:--", None, limitText,
                i.Unavailable.ToUpperInvariant(), double.NaN, double.NaN, limit);
        if (i.Mode == EnergyMode.Unlimited)
            return new(i.Level, i.LevelName, i.Phase, HudTone.Level, true, 100, Infinity, $"{Infinity} SC", Infinity, Infinity, limitText,
                $"{phase} · UNLIMITED (CREATIVE)", double.PositiveInfinity, double.PositiveInfinity, limit);

        double stored = Math.Max(0, i.StoredSC);
        double pct = i.CapacitySC > 0 ? Math.Clamp(100 * stored / i.CapacitySC, 0, 100) : 0;
        // Phase 6.5-9: in transit the rate and reserve are those of the level the energy is billed at (a downshift keeps the faster
        // level's cost until the speed is shed), the same numbers the debit and the auto-brake use.
        int billed = i.Phase == HudPhase.Transit && i.BillLevel >= 0 ? i.BillLevel : i.Level;
        double rate = SubspaceBudget.Rate(s, billed, i.MassKg);
        double reserve = SubspaceBudget.Reserve(s, billed, i.MassKg, w.DecelerationSeconds);
        double required = SubspaceBudget.Required(s, i.Level, i.MassKg, w.AccelerationSeconds, w.DecelerationSeconds);
        bool atRest = i.Phase is HudPhase.Idle or HudPhase.Charging;
        bool depleted = i.Shortfall || stored <= 0 || atRest && stored < required;
        (double Seconds, double Metres) est = i.Phase switch
        {
            _ when atRest && depleted => (0, 0),
            HudPhase.Idle or HudPhase.Charging => SubspaceBudget.Estimate(stored, rate, SubspaceBudget.EngageCost(s, i.Level, i.MassKg), reserve,
                i.LevelSpeed, w.AccelerationSeconds, w.DecelerationSeconds),
            HudPhase.Transit => (SubspaceBudget.SecondsToBrake(stored, rate, reserve) + w.DecelerationSeconds,
                SubspaceBudget.Estimate(stored, rate, 0, reserve, i.Speed, 0, w.DecelerationSeconds).Metres),
            _ => (w.DecelerationSeconds, i.Speed * w.DecelerationSeconds / 2.0),
        };
        var tone = depleted ? HudTone.Depleted
            : i.EnergyBrake && i.Phase == HudPhase.Braking ? HudTone.AutoBrake
            : pct < LowFraction * 100 ? HudTone.Low
            : HudTone.Level;
        string status = tone switch
        {
            HudTone.Depleted when atRest && !i.Shortfall && stored > 0 => string.Create(CultureInfo.InvariantCulture, $"INSUFFICIENT CHARGE · NEED {required:N0} SC"),
            HudTone.Depleted => "SUBSPACE CHARGE DEPLETED",
            HudTone.AutoBrake => "AUTO-BRAKE · RESERVE REACHED",
            HudTone.Low => $"{phase} · LOW CHARGE",
            _ => phase,
        };
        return new(i.Level, i.LevelName, i.Phase, tone, false, pct,
            string.Create(CultureInfo.InvariantCulture, $"{Math.Floor(pct):0}%"),
            string.Create(CultureInfo.InvariantCulture, $"{stored:N0} / {i.CapacitySC:N0} SC"),
            Duration(est.Seconds), Distance(est.Metres), limitText, status, est.Seconds, est.Metres, limit);
    }

    /// <summary>mm:ss, h:mm:ss from an hour; ∞ when unlimited.</summary>
    public static string Duration(double seconds)
    {
        if (double.IsPositiveInfinity(seconds))
            return Infinity;
        if (!double.IsFinite(seconds) || seconds < 0)
            return "--:--";
        long t = (long)Math.Floor(seconds);
        return t >= 3600
            ? string.Create(CultureInfo.InvariantCulture, $"{t / 3600}:{t % 3600 / 60:00}:{t % 60:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{t / 60:00}:{t % 60:00}");
    }

    public static string Distance(double metres) =>
        double.IsPositiveInfinity(metres) ? Infinity
        : !double.IsFinite(metres) || metres < 0 ? None
        : metres >= 10_000 ? string.Create(CultureInfo.InvariantCulture, $"{metres / 1000:N0} km")
        : string.Create(CultureInfo.InvariantCulture, $"{metres / 1000:F1} km");

    // ---- countdown -------------------------------------------------------------------------------------------------

    /// <summary>Glow intensity of a countdown step: it rises 3 → 2 → 1.</summary>
    public static double Intensity(int step) => step switch { 3 => 0.45, 2 => 0.7, 1 => 1.0, _ => 0.35 };

    /// <summary>
    /// One countdown step's look <paramref name="age"/> seconds after the engine raised it: the numeral drops in from a
    /// larger size, fades in, and its glow flares, then settles. The step itself only ever changes on an engine event.
    /// </summary>
    public static (double Scale, double Opacity, double Glow) Pulse(int step, double age)
    {
        double k = Intensity(step);
        double drop = Ease(age / 0.35), fade = Ease(age / 0.18), settle = Ease(age / 0.9);
        return (1 + (0.5 + 0.3 * k) * (1 - drop), fade, k * (1 - 0.45 * settle));
    }

    private static double Ease(double t)
    {
        t = Math.Clamp(double.IsFinite(t) ? t : 1, 0, 1);
        return 1 - (1 - t) * (1 - t) * (1 - t);
    }

    /// <summary>
    /// The autotest check of what the countdown displayed in one activation: steps 3, 2, 1 in order, each once
    /// (0 marks the waiting text, shown only after 1). <paramref name="charged"/>: a charge began; <paramref name="breached"/>:
    /// it reached the breach. Null when correct.
    /// </summary>
    public static string? JudgeCountdown(IReadOnlyList<int> shown, bool charged, bool breached, bool waited)
    {
        if (!charged)
            return shown.Count == 0 ? null : "countdown shown without a charge";
        var steps = shown.Where(n => n > 0).ToList();
        for (int k = 0; k < steps.Count; k++)
            if (k >= 3 || steps[k] != 3 - k)
                return $"countdown steps {string.Join(",", shown)} are not 3,2,1 each once";
        if (steps.Count == 0)
            return "countdown never shown";
        int wait = shown.ToList().IndexOf(0);
        if (wait >= 0 && (steps.Count < 3 || wait < shown.ToList().IndexOf(1)))
            return $"waiting shown before the countdown completed ({string.Join(",", shown)})";
        if (shown.Count(n => n == 0) > 1)
            return "waiting shown more than once";
        if (breached && steps.Count != 3)
            return $"breach after countdown {string.Join(",", shown)}";
        if (breached && waited && wait < 0)
            return "route clearance wait not shown";
        return null;
    }
}
