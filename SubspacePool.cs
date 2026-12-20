namespace SE2SubspaceDrive;

/// <summary>One generator as the pool sees it. Charge, capacity and recharge in SC and SC/s; <see cref="Id"/> is the block's entity id.</summary>
internal readonly record struct PoolCell(string Id, double Stored, double Capacity, double RechargeSCps);

/// <summary>
/// Phase 6.5-5: the eligible generators of one travelling assembly as one charge pool. Pure, no game types, unit-tested.
/// The pool is a view over the blocks' own native storage, never a separate ledger: every figure is a sum of block values
/// and every debit is split into per-block debits that the runtime writes back to each block.
/// </summary>
internal static class SubspacePool
{
    public const string Required = "Subspace Generator required", NotAuthorized = "Subspace Generator not authorized",
        NotWorking = "Subspace Generator not working", NotShared = "Subspace Generator not shared";

    /// <summary>
    /// Eligibility of one generator block. A generator on the pilot's anchor grid needs ownership only; one on any other
    /// grid of the assembly (docked or attached) also needs its explicit Share Subspace Charge permission (default off).
    /// Null: eligible. Otherwise the reason, in this precedence: authorization, sharing, working.
    /// </summary>
    public static string? Ineligible(bool authorized, bool onAnchor, bool shared, bool working) =>
        !authorized ? NotAuthorized : !onAnchor && !shared ? NotShared : !working ? NotWorking : null;

    /// <summary>The refusal when no generator is eligible: the reason of the first block in id order, the cockpit grid's own blocks first (an unshared docked
    /// generator never hides why the ship's own generators cannot engage), or none found.</summary>
    public static string Refusal(IEnumerable<(string Id, string Reason, bool OnAnchor)> rejected) =>
        rejected.OrderBy(r => r.OnAnchor ? 0 : 1).ThenBy(r => r.Id, StringComparer.Ordinal).Select(r => r.Reason).FirstOrDefault() ?? Required;

    /// <summary>The debit order: highest charge first; equal charges by id (ordinal), so the order is deterministic.</summary>
    public static int[] Order(IReadOnlyList<PoolCell> cells) =>
        [.. Enumerable.Range(0, cells.Count).OrderByDescending(i => cells[i].Stored).ThenBy(i => cells[i].Id, StringComparer.Ordinal)];

    public static (double Stored, double Capacity, double RechargeSCps) Totals(IReadOnlyList<PoolCell> cells) =>
        (cells.Sum(c => Math.Max(0, c.Stored)), cells.Sum(c => c.Capacity), cells.Sum(c => c.RechargeSCps));

    /// <summary>
    /// One debit across the pool, taken from the highest-charged generator first and then the next. Never takes more than a
    /// block holds, so no block goes negative; the unpaid rest is a shortfall. Applied once per tick with the order taken
    /// afresh each time, so over a transit the charge levels even out from the top.
    /// </summary>
    public static (double[] Paid, double Shortfall) Debit(IReadOnlyList<PoolCell> cells, double amount)
    {
        var paid = new double[cells.Count];
        double left = double.IsFinite(amount) ? Math.Max(0, amount) : 0;
        foreach (int i in Order(cells))
        {
            if (left <= 0)
                break;
            double take = Math.Min(left, Math.Max(0, cells[i].Stored));
            paid[i] = take;
            left -= take;
        }
        return (paid, left);
    }

    /// <summary>Spreads a target total over the cells in id order, each filled to its capacity (development tests only).</summary>
    public static double[] Fill(IReadOnlyList<PoolCell> cells, double total)
    {
        var to = new double[cells.Count];
        double left = Math.Max(0, total);
        foreach (int i in Enumerable.Range(0, cells.Count).OrderBy(i => cells[i].Id, StringComparer.Ordinal))
        {
            to[i] = Math.Min(left, cells[i].Capacity);
            left -= to[i];
        }
        return to;
    }
}
