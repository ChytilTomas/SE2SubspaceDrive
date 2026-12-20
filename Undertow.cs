namespace SE2SubspaceDrive;

/// <summary>Voice is reserved for warnings (user decision): engagement and exit are carried by sound alone.</summary>
internal enum VoiceLine { Insufficient, Emergency, Obstacle }

internal enum UndertowEnd { Cancel, Exit, HardStop }

/// <summary>Undertow presentation decisions, kept pure for tests. Reads warp state only.</summary>
internal static class UndertowRules
{
    public const double Cooldown = 20;

    /// <summary>Each line at most once per 20 s, and a warning never cuts another one.</summary>
    public static bool Allowed(double sinceSame, bool busy) => sinceSame >= Cooldown && !busy;

    public static int LevelOf(double levelSpeed) => levelSpeed >= 30000 ? 2 : levelSpeed >= 10000 ? 1 : 0;

    public static bool IsObstacle(string? reason) => reason != null &&
        (reason.Contains("obstacle", StringComparison.Ordinal) || reason.Contains("obstruction", StringComparison.Ordinal) ||
         reason.Contains("clearance lost", StringComparison.Ordinal));

    /// <summary>Never travelled: cancel. Ended without its braking ramp, or stopped short: hard stop. Otherwise a normal exit.</summary>
    public static UndertowEnd EndKind(bool travelled, bool braking, string reason) =>
        !travelled ? UndertowEnd.Cancel
        : !braking || reason.Contains("stopped short", StringComparison.Ordinal) ? UndertowEnd.HardStop : UndertowEnd.Exit;

    /// <summary>The warning for a forced brake.</summary>
    public static VoiceLine BrakeLine(string brakeReason) => IsObstacle(brakeReason) ? VoiceLine.Obstacle : VoiceLine.Emergency;
}

/// <summary>
/// A warp-level change in travel, as presented: look and sound blend from <see cref="From"/> to <see cref="To"/> by the actual
/// speed's progress from <see cref="StartSpeed"/> to the new level speed (the motion profile's own ease), never by a clock.
/// From == To: steady.
/// </summary>
internal readonly record struct LevelShift(int From, int To, double FromSpeed, double ToSpeed, double StartSpeed)
{
    public static LevelShift Steady(int level, double levelSpeed) => new(level, level, levelSpeed, levelSpeed, levelSpeed);

    public bool Active => From != To;
    public bool Down => ToSpeed < StartSpeed;

    /// <summary>0..1 by actual speed; 1 when steady.</summary>
    public float Progress(double speed) => !Active || ToSpeed == StartSpeed ? 1
        : (float)Math.Clamp((speed - StartSpeed) / (ToSpeed - StartSpeed), 0, 1);

    /// <summary>The level that dominates the blend now (the presented style and the exit level if braking starts).</summary>
    public int Shown(double speed) => Progress(speed) < 0.5f ? From : To;

    /// <summary>0 at the ends, 1 halfway: the exit-like contraction that hides the style change.</summary>
    public float Dip(double speed) => Active ? Math.Max(0, MathF.Sin(MathF.PI * Progress(speed))) : 0;

    /// <summary>A new target level from the current speed; it starts from whatever dominates now.</summary>
    public LevelShift Retarget(int to, double toSpeed, double speed)
    {
        bool fromTo = Progress(speed) >= 0.5f;
        int from = fromTo ? To : From;
        double fromSpeed = fromTo ? ToSpeed : FromSpeed;
        return from == to ? Steady(to, toSpeed) : new(from, to, fromSpeed, toSpeed, speed);
    }

    /// <summary>Steady once the speed has arrived.</summary>
    public LevelShift Settle(double speed) => Active && Progress(speed) >= 1 ? Steady(To, ToSpeed) : this;
}
