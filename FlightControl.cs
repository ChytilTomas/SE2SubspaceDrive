namespace SE2SubspaceDrive;

/// <summary>
/// Subspace Transit Phase 4A: pure gates for engaging from forward flight and for the handover from native
/// physics to transit. The ship keeps flying natively (heading locked) until the route is cleared, then the
/// transit takes over at the observed position with the observed forward speed.
/// </summary>
internal static class FlightControl
{
    public const double SpeedTolerance = 0.5;    // m/s above the native limit (solver overshoot)
    public const double MaxLateralSpeed = 2;     // m/s across the heading at engage
    public const double MaxAngularSpeed = 0.05;  // rad/s at engage; the heading lock damps the rest natively
    public const double MaxLateralOffset = 2;    // m off the probed route line at handover (corridor is inflated 5 m)
    public const double MaxHeadingError = 1;     // degrees off the locked heading at handover

    public static string? EngageRejection(double forwardSpeed, double lateralSpeed, double angularSpeed, double nativeLimit)
    {
        if (!double.IsFinite(nativeLimit) || nativeLimit <= 0)
            return "native speed limit unavailable";
        if (!double.IsFinite(forwardSpeed) || !double.IsFinite(lateralSpeed) || !double.IsFinite(angularSpeed))
            return "invalid ship velocity";
        if (forwardSpeed > nativeLimit + SpeedTolerance)
            return FormattableString.Invariant($"faster than the native limit of {nativeLimit:F0} m/s");
        if (forwardSpeed < -MaxLateralSpeed)
            return "ship is moving backward";
        if (lateralSpeed > MaxLateralSpeed)
            return "ship is drifting sideways · fly straight ahead";
        if (angularSpeed > MaxAngularSpeed)
            return "ship is rotating · steady the heading";
        return null;
    }

    public static string? HandoverRejection(double lateralOffset, double headingErrorDegrees)
    {
        if (!double.IsFinite(lateralOffset) || !double.IsFinite(headingErrorDegrees))
            return "invalid handover pose";
        if (lateralOffset > MaxLateralOffset)
            return FormattableString.Invariant($"ship left the route during spool ({lateralOffset:F1} m)");
        if (headingErrorDegrees > MaxHeadingError)
            return FormattableString.Invariant($"heading drifted during spool ({headingErrorDegrees:F1}°)");
        return null;
    }

    /// <summary>Warp profile start speed: the forward speed, never negative, never above the native limit.</summary>
    public static double InitialSpeed(double forwardSpeed, double nativeLimit) => Math.Clamp(forwardSpeed, 0, nativeLimit);

    /// <summary>Angle between two unit quaternions (x, y, z, w), in degrees.</summary>
    public static double AngleDegrees(double ax, double ay, double az, double aw, double bx, double by, double bz, double bw)
    {
        double dot = Math.Min(1, Math.Abs(ax * bx + ay * by + az * bz + aw * bw));
        return 2 * Math.Acos(dot) * 180 / Math.PI;
    }
}
