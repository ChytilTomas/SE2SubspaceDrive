using System.Globalization;

namespace SE2SubspaceDrive;

/// <summary>One routine message for the native toast stack (top right): a short title and an optional short line.</summary>
internal readonly record struct Notice(string Title, string? Content = null);

/// <summary>
/// Player wording for routine Subspace Drive messages (pure, unit-tested). The technical reason always goes to the log;
/// the player sees a short title and at most one short line. The central HUD keeps the countdown and the collision warning,
/// so obstacle braking itself has no toast.
/// </summary>
internal static class Notices
{
    public static string Kms(double metresPerSecond) =>
        (metresPerSecond / 1000).ToString(metresPerSecond % 1000 == 0 ? "0" : "0.#", CultureInfo.InvariantCulture) + " km/s";

    public static Notice Ready(string level, double speed) => new("Subspace Drive ready", $"Warp {level} selected · {Kms(speed)}");
    public static Notice Selected(string level, double speed) => new($"Warp {level} selected", Kms(speed));
    public static Notice Shifting(string level, double speed, bool down) => new($"Warp {level}", $"{(down ? "Slowing" : "Accelerating")} to {Kms(speed)}");
    public static Notice Engaged(string level, double speed) => new("Subspace engaged", $"Warp {level} · {Kms(speed)}");
    public static readonly Notice HoldKey = new("Hold to engage", "Keep the warp key held through the countdown");
    public static readonly Notice Holding = new("Holding in subspace", "Checking the exit point");
    public static readonly Notice SafetyCheck = new("Warp safety check", "Details in the log");
    public static readonly Notice Disabled = new("Warp disabled", "Safety fault this session · details in the log");

    public static Notice Cancelled(string? detail) =>
        new("Warp charge cancelled", detail == "activation key released" ? "Warp key released" : null);

    /// <summary>An activation that was refused.</summary>
    public static Notice Refused(string reason)
    {
        string r = reason.Trim();
        if (r.StartsWith("insufficient subspace charge", StringComparison.Ordinal))
            return new("Insufficient Subspace Charge", Between(r, '(', ')')?.Replace(" SC", "").Split(" of ") is [var have, var need]
                ? $"Needs {need} SC · {have} SC available" : null);
        if (r.Contains("Subspace Generator not working", StringComparison.Ordinal))
            return new("Generator unavailable", "Subspace Generator is off or unpowered");
        if (r.Contains("Subspace Generator required", StringComparison.Ordinal))
            return new("Generator required", "Install a Subspace Generator");
        if (r.Contains("Subspace Generator not authorized", StringComparison.Ordinal))
            return new("Generator unavailable", "No access to the Subspace Generator");
        if (r.Contains("Subspace Generator not shared", StringComparison.Ordinal))
            return new("Generator unavailable", "Share Subspace Charge is off");
        if (r.Contains("Subspace Generator lost", StringComparison.Ordinal))
            return new("Generator unavailable", "Subspace Generator lost");
        if (r.StartsWith("faster than the native limit", StringComparison.Ordinal))
            return new("Warp unavailable", "Slow down first");
        if (r.StartsWith("ship is drifting sideways", StringComparison.Ordinal))
            return new("Warp unavailable", "Fly straight ahead");
        if (r.StartsWith("ship is rotating", StringComparison.Ordinal))
            return new("Warp unavailable", "Steady the heading");
        if (r.StartsWith("ship is moving backward", StringComparison.Ordinal))
            return new("Warp unavailable", "Ship is moving backward");
        if (r.Contains("gravity", StringComparison.Ordinal))
            return new("Warp unavailable", "Leave the gravity well first");
        if (r.Contains("planetary terrain", StringComparison.Ordinal))
            return new("Warp unavailable", "A planet is in the way");
        if (r.StartsWith("pilot one unattached ship", StringComparison.Ordinal))
            return new("Warp unavailable", "Pilot one undocked ship");
        if (r.StartsWith("warp works only in single-player", StringComparison.Ordinal))
            return new("Warp unavailable", "Single-player worlds only");
        if (r.StartsWith("warp in Survival needs development", StringComparison.Ordinal))
            return new("Warp unavailable", "Not available in Survival yet");
        if (r.StartsWith("previous transit still", StringComparison.Ordinal))
            return new("Warp not ready", "Previous jump is still settling");
        if (r.StartsWith("experimental test is disabled", StringComparison.Ordinal))
            return new("Warp disabled", "Subspace Drive is switched off");
        return new("Warp unavailable", "Cannot enter subspace here");
    }

    /// <summary>The end of a transit (after the breach). Obstacle stops say so briefly; safety stops never read as obstacles.</summary>
    public static Notice Disengaged(string? reason)
    {
        string r = reason?.Trim() ?? "";
        if (r.StartsWith("assembly ", StringComparison.Ordinal) || r.StartsWith("grid position deviation", StringComparison.Ordinal) ||
            r.StartsWith("joint integrity", StringComparison.Ordinal) || r.StartsWith("staged relocation", StringComparison.Ordinal) ||
            r.StartsWith("invalid ship collider", StringComparison.Ordinal))
            return new("Warp stopped", "Physics safety stop · not an obstacle");
        if (r.Contains("obstruction", StringComparison.Ordinal) || r.Contains("obstacle", StringComparison.Ordinal) ||
            r.Contains("clearance lost", StringComparison.Ordinal))
            return new("Subspace disengaged", "Stopped before an obstacle");
        if (r.StartsWith("subspace charge reserve reached", StringComparison.Ordinal))
            return new("Subspace disengaged", "Subspace Charge reserve reached");
        if (r.Contains("Subspace Generator lost", StringComparison.Ordinal))
            return new("Subspace disengaged", "Subspace Generator lost");
        if (r.StartsWith("maximum activation duration", StringComparison.Ordinal))
            return new("Subspace disengaged", "Transit time limit");
        if (r.Length == 0 || r.StartsWith("pilot disengaged", StringComparison.Ordinal))
            return new("Subspace disengaged");
        return new("Warp stopped", "Safety stop · details in the log");
    }

    private static string? Between(string s, char open, char close)
    {
        int a = s.IndexOf(open), b = s.LastIndexOf(close);
        return a >= 0 && b > a + 1 ? s[(a + 1)..b] : null;
    }
}
