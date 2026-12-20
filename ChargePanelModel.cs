using System.Globalization;

namespace SE2SubspaceDrive;

internal enum ChargeTone { Normal, Good, Warn, Bad, Muted }

/// <summary>One generator as the terminal's Subspace Charge section shows it (server values, SC units).</summary>
internal sealed record ChargeReading(double StoredSC, double CapacitySC, double RateSCps, double MaxRateSCps,
    bool Functional, bool Working, bool Paused, bool Shared);

internal sealed record ChargeRow(string Label, string Value, ChargeTone Tone);

/// <summary>
/// Release polish (20 Dec 2026): the generator's own figures in SC, under the native battery readout (MWh) of the terminal's right
/// panel. Pure, so the wording and the edge cases are unit-tested.
/// </summary>
internal static class ChargePanelModel
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static bool Full(ChargeReading r) => r.CapacitySC > 0 && r.StoredSC >= r.CapacitySC - 0.5;

    public static double Fraction(ChargeReading r) => r.CapacitySC > 0 ? Math.Clamp(r.StoredSC / r.CapacitySC, 0, 1) : 0;

    public static bool Charging(ChargeReading r) => r is { Functional: true, Working: true, Paused: false } && !Full(r) && r.RateSCps > 1e-6;

    public static (string Text, ChargeTone Tone) Status(ChargeReading r) =>
        !r.Functional ? ("Not functional", ChargeTone.Bad)
        : r.Paused ? ("Paused during warp", ChargeTone.Warn)
        : !r.Working ? ("Off or unpowered", ChargeTone.Bad)
        : Full(r) ? ("Full", ChargeTone.Good)
        : r.RateSCps > 1e-6 ? ("Charging", ChargeTone.Good)
        : ("Waiting for grid power", ChargeTone.Warn);

    public static IReadOnlyList<ChargeRow> Rows(ChargeReading r)
    {
        var (status, tone) = Status(r);
        var rows = new List<ChargeRow>
        {
            new("Stored", string.Create(Inv, $"{Math.Floor(r.StoredSC):N0} / {r.CapacitySC:N0} SC ({Math.Floor(Fraction(r) * 100):0} %)"), ChargeTone.Normal),
            new("Status", status, tone),
            new("Charge rate", string.Create(Inv, $"{Rate(Charging(r) ? r.RateSCps : 0)} of {Rate(r.MaxRateSCps)} SC/s"),
                Charging(r) ? ChargeTone.Good : ChargeTone.Muted),
        };
        if (Charging(r))
            rows.Add(new("Time to full", Duration((r.CapacitySC - r.StoredSC) / r.RateSCps), ChargeTone.Normal));
        rows.Add(new("Shared with docked ships", r.Shared ? "On" : "Off", r.Shared ? ChargeTone.Good : ChargeTone.Muted));
        return rows;
    }

    private static string Rate(double scps) => scps >= 10 || scps == Math.Floor(scps) ? scps.ToString("0.#", Inv) : scps.ToString("0.##", Inv);

    public static string Duration(double seconds)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0)
            return "—";
        long s = (long)Math.Ceiling(seconds);
        return s >= 3600 ? $"{s / 3600} h {s % 3600 / 60} min" : s >= 60 ? $"{s / 60} min {s % 60} s" : $"{s} s";
    }
}
