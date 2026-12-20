namespace SE2SubspaceDrive;

/// <summary>
/// Phase 6.5-6: pure lifecycle rules. E10 (a save and reload keeps each generator's charge within one saved-ratio quantum
/// and never raises it), matching generators across a reload by position (entity ids change on reload), and the test
/// refund (give back exactly what a test debited, never more than the block holds).
/// </summary>
internal static class SubspaceLifecycle
{
    /// <summary>The saved charge is a ratio of capacity with 6 decimals (FixedPoint): one unit of it.</summary>
    public const double RatioQuantum = 1e-6;
    /// <summary>kW·s: one FixedPoint unit and double rounding; a reload may never add more than this.</summary>
    public const double Epsilon = 1e-3;

    /// <summary>E10 for one block. Null when the reloaded charge equals the saved one within one ratio quantum and did not rise.</summary>
    public static string? E10(double savedKWs, double loadedKWs, double capacityKWs)
    {
        if (!double.IsFinite(savedKWs) || !double.IsFinite(loadedKWs) || !(capacityKWs > 0))
            return "charge unreadable";
        double delta = loadedKWs - savedKWs;
        if (delta > Epsilon)
            return FormattableString.Invariant($"charge rose by {delta:F3} kW·s across the reload (duplication)");
        double quantum = capacityKWs * RatioQuantum + Epsilon;
        if (-delta > quantum)
            return FormattableString.Invariant($"charge fell by {-delta:F3} kW·s, more than one saved-ratio quantum ({quantum:F3})");
        return null;
    }

    /// <summary>
    /// Pairs every saved position with a distinct current one within <paramref name="tolerance"/> (closest pairs first).
    /// Null when the counts differ or any saved position has no partner.
    /// </summary>
    public static int[]? Match(IReadOnlyList<(double X, double Y, double Z)> saved, IReadOnlyList<(double X, double Y, double Z)> now, double tolerance)
    {
        if (saved.Count != now.Count)
            return null;
        var pairs = new List<(double D, int S, int N)>();
        for (int s = 0; s < saved.Count; s++)
            for (int n = 0; n < now.Count; n++)
            {
                double dx = saved[s].X - now[n].X, dy = saved[s].Y - now[n].Y, dz = saved[s].Z - now[n].Z;
                double d = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                if (d <= tolerance)
                    pairs.Add((d, s, n));
            }
        var match = Enumerable.Repeat(-1, saved.Count).ToArray();
        var used = new bool[now.Count];
        foreach (var (_, s, n) in pairs.OrderBy(p => p.D).ThenBy(p => p.S).ThenBy(p => p.N))
            if (match[s] < 0 && !used[n])
                (match[s], used[n]) = (n, true);
        return match.All(m => m >= 0) ? match : null;
    }

    /// <summary>
    /// The charge after giving back what the test warp debited from this block (its recorded share of the engagement and
    /// consumption): never above capacity, never below what the block holds now. Native charging since then is the block's own.
    /// </summary>
    public static double Refund(double nowKWs, double debitKWs, double capacityKWs) =>
        Math.Max(nowKWs, Math.Min(capacityKWs, nowKWs + Math.Max(0, debitKWs)));
}
