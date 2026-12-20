namespace SE2SubspaceDrive;

internal enum ArrivalDecision { Proceed, Hold, Blocked }

/// <summary>
/// Subspace Transit Phase 4B: the exit pose must be verified before the ship enters its final approach.
/// <list type="bullet">
/// <item>Target: the route distance where the ship will be released. Approach: from here on the ship's own
/// bounds overlap the target, so the native free-space test (which cannot exclude the ship) is no longer valid.</item>
/// <item>Verified: the destination preload (High precision) is loaded and has not failed; the native free-space test
/// passed whenever it could be evaluated; and a self-excluded occupancy query of the target is fresh and clear.</item>
/// <item>Not verified yet: hold the ship where it is (kinematic, still in transit). Known blocked, failed or timed
/// out: the caller stops short and verifies the ship's current pose instead.</item>
/// </list>
/// </summary>
internal sealed class ArrivalGate(double target, double approach, double requestedAt)
{
    public const double MaxAge = 0.25;          // s a passing occupancy check counts
    public const double RecheckInterval = 0.1;  // s between checks
    public const double Timeout = 5;            // s for the preload, and for a hold before the gate gives up
    public const double Inflation = 25;         // m around the target box, beyond the approach region

    public readonly double Target = target;
    public readonly double Approach = approach;
    public readonly double RequestedAt = requestedAt;
    public double LoadedAt = double.NaN;
    public string? Failure;
    public bool FreeSpaceChecked;               // IFindFreeSpace evaluated the target while the ship was clear of it
    public bool FreeSpaceOk;
    public double CheckedAt = double.NegativeInfinity;
    public bool Occupied;
    public double HoldSince = double.NaN;

    public bool Loaded => !double.IsNaN(LoadedAt) && Failure == null;
    public bool DueForCheck(double now) => Loaded && now - CheckedAt >= RecheckInterval;

    /// <param name="freeSpace">Native free-space result, or null when the ship's bounds overlap the target.</param>
    public void Record(bool? freeSpace, bool occupied, double now)
    {
        if (freeSpace is { } free)
        {
            FreeSpaceChecked = true;
            FreeSpaceOk = free;
        }
        Occupied = occupied;
        CheckedAt = now;
    }

    public void Fail(string why) => Failure ??= why;

    public bool Verified(double now) =>
        Loaded && (!FreeSpaceChecked || FreeSpaceOk) && !Occupied && now - CheckedAt <= MaxAge;

    public string? Blocked(double now)
    {
        if (Failure != null)
            return Failure;
        if (FreeSpaceChecked && !FreeSpaceOk)
            return "destination not free";
        // Occupancy alone holds: a moving body may clear. It blocks through the hold timeout.
        if (!Loaded && now - RequestedAt > Timeout)
            return "destination preload timed out";
        if (!double.IsNaN(HoldSince) && now - HoldSince > Timeout)
            return Occupied ? "destination occupied" : "destination not verified in time";
        return null;
    }

    /// <summary>
    /// The step ends at route distance <paramref name="stepEnd"/>; <paramref name="completes"/> releases the ship
    /// after it. Steps short of the approach always proceed. Every later step needs a verified target.
    /// </summary>
    public ArrivalDecision Decide(double stepEnd, bool completes, double now)
    {
        if (!completes && stepEnd < Approach)
            return ArrivalDecision.Proceed;
        if (Verified(now))
        {
            HoldSince = double.NaN;
            return ArrivalDecision.Proceed;
        }
        if (double.IsNaN(HoldSince))
            HoldSince = now;
        return Blocked(now) != null ? ArrivalDecision.Blocked : ArrivalDecision.Hold;
    }
}
