namespace SE2SubspaceDrive;

internal readonly record struct WarpSettings(int MaxActivationSeconds, double AccelerationSeconds, int DecelerationSeconds)
{
    // Phase 4C: the shortest acceleration validated against route clearance (RouteClearanceTests). Faster is clamped to it.
    public const double MinValidatedAcceleration = 1.5;
    public const double PreviousAcceleration = 5;
    public static WarpSettings Default => new(10, MinValidatedAcceleration, 3);   // development tests: the 10 s stage

    /// <summary>6.5-8: no transit-duration limit (normal play). Route clearance, energy and the pilot end every transit.</summary>
    public const int Unlimited = int.MaxValue;
    public static WarpSettings Gameplay => Default with { MaxActivationSeconds = Unlimited };
    public bool Limited => MaxActivationSeconds != Unlimited;

    /// <summary>A configured acceleration time: anything faster than the validated minimum (or not a number) is clamped to it.</summary>
    public static double ValidatedAcceleration(double configured, out bool clamped)
    {
        clamped = !(configured >= MinValidatedAcceleration);
        return clamped ? MinValidatedAcceleration : Math.Min(configured, 60);
    }
    public float VisualIntensity { get; init; } = 1f;
    public float AudioVolume { get; init; } = 0.45f;
    public bool EnableWarpIII { get; init; } = true;
    public float VoiceVolume { get; init; } = 0.8f;
    /// <summary>Loudness of the generator block sounds (the game's SFX volume still applies on top).</summary>
    public float GeneratorVolume { get; init; } = 0.6f;
}

// Copy the profile before proposing a move. Commit its time and distance only after clearance.
// initialSpeed: the ship's forward speed at handover from native flight (Phase 4A); the first ramp starts there.
internal struct WarpMotion(double initialTarget, WarpSettings settings, double initialSpeed = 0)
{
    private double _rampStart;
    private double _startSpeed = initialSpeed;
    private double _targetSpeed = initialTarget;
    private double _rampSeconds = settings.AccelerationSeconds;
    private double _stopAt = settings.MaxActivationSeconds;
    private readonly double _brakeAt = settings.MaxActivationSeconds > settings.DecelerationSeconds
        ? settings.MaxActivationSeconds - settings.DecelerationSeconds
        : settings.MaxActivationSeconds / 2.0;

    public double Elapsed { get; private set; }
    public double Distance { get; private set; }
    public double Speed => SpeedAt(Elapsed);
    public bool Braking { get; private set; }
    public bool Complete => Braking && Elapsed >= _stopAt;

    public void ChangeSpeed(double target)
    {
        if (!Braking)
            SetRamp(target, target >= Speed ? settings.AccelerationSeconds : settings.DecelerationSeconds);
    }

    public void Brake()
    {
        if (Braking)
            return;

        double remaining = Math.Min(settings.DecelerationSeconds, settings.MaxActivationSeconds - Elapsed);
        _stopAt = Speed > 0 ? Elapsed + remaining : Elapsed;
        Braking = true;
        SetRamp(0, _stopAt - Elapsed);
    }

    public void Advance(double seconds)
    {
        double end = Math.Min(Elapsed + seconds, settings.MaxActivationSeconds);
        if (!Braking && end >= _brakeAt)
        {
            IntegrateTo(_brakeAt);
            Brake();
        }
        IntegrateTo(Math.Min(end, _stopAt));
    }

    private void SetRamp(double target, double duration)
    {
        _startSpeed = Speed;
        _rampStart = Elapsed;
        _targetSpeed = target;
        _rampSeconds = duration;
    }

    private double SpeedAt(double time)
    {
        if (_rampSeconds <= 0)
            return _targetSpeed;
        double t = Math.Clamp((time - _rampStart) / _rampSeconds, 0, 1);
        return _startSpeed + (_targetSpeed - _startSpeed) * t * t * (3 - 2 * t);
    }

    private double IntegratedDistance(double time)
    {
        double age = time - _rampStart;
        if (_rampSeconds <= 0)
            return _targetSpeed * age;
        double t = Math.Min(age / _rampSeconds, 1);
        // Integral of smoothstep (3t² - 2t³) plus travel after the ramp.
        return _rampSeconds * (_startSpeed * t + (_targetSpeed - _startSpeed) * t * t * t * (1 - 0.5 * t)) +
            _targetSpeed * Math.Max(0, age - _rampSeconds);
    }

    private void IntegrateTo(double end)
    {
        Distance += IntegratedDistance(end) - IntegratedDistance(Elapsed);
        Elapsed = end;
    }
}
