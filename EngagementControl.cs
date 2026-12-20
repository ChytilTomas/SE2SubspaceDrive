namespace SE2SubspaceDrive;

internal enum HoldState { Charging, Charged, Cancelled }

/// <summary>
/// Subspace Transit Phase 4C: hold-to-engage. The key must stay down for <see cref="Duration"/> seconds of
/// simulation time. Any release before the engage ends it, including a release and re-press between two ticks
/// (the release counter changed). After the engage the same counter is the disengage latch: a held key never
/// disengages; it takes a release and a new press.
/// </summary>
internal readonly struct ActivationHold(double start, long releaseSeq)
{
    public const double Duration = 3;
    private const double Epsilon = 1e-6;

    public double Start => start;

    public HoldState Update(double now, bool held, long releases) =>
        !held || releases != releaseSeq ? HoldState.Cancelled
        : now - start >= Duration - Epsilon ? HoldState.Charged
        : HoldState.Charging;

    /// <summary>3, 2, 1 while charging.</summary>
    public int Countdown(double now) => Math.Clamp((int)Math.Ceiling(Duration - (now - start) - Epsilon), 1, (int)Duration);

    /// <summary>After the engage: only a release since the key went down arms a new press.</summary>
    public bool CanDisengage(long releases) => releases != releaseSeq;
}

internal enum PresentationKind { Charging, Countdown, Waiting, Cancelled, Breach, Sustained, Exit }

internal readonly record struct PresentationEvent(PresentationKind Kind, int Value = 0, string? Detail = null);

/// <summary>Phase 4C presentation surface. Phase 7 subscribes here; nothing in the plugin renders from it yet.</summary>
internal static class WarpPresentation
{
    public static event Action<PresentationEvent>? Raised;

    internal static void Publish(PresentationEvent e) => Raised?.Invoke(e);
}

/// <summary>
/// Turns warp state changes into presentation events, each once and in order for one activation:
/// Charging, Countdown 3, 2, 1, (Waiting), Breach, Sustained, then Exit; or Cancelled instead of Breach..Exit.
/// </summary>
internal sealed class PresentationTracker(Action<PresentationEvent> sink)
{
    private bool _live, _waiting, _breached, _sustained;
    private int _count;

    /// <summary>An activation has started and its Cancelled or Exit event is still due.</summary>
    public bool Live => _live;

    public void Charge()
    {
        _live = true;
        _waiting = _breached = _sustained = false;
        _count = 0;
        sink(new PresentationEvent(PresentationKind.Charging));
    }

    public void Count(int n)
    {
        if (!_live || _breached || n == _count)
            return;
        _count = n;
        sink(new PresentationEvent(PresentationKind.Countdown, n));
    }

    /// <summary>Charged, but the route or the ship is not ready yet.</summary>
    public void Waiting(string why)
    {
        if (!_live || _breached || _waiting)
            return;
        _waiting = true;
        sink(new PresentationEvent(PresentationKind.Waiting, 0, why));
    }

    public void Breach()
    {
        if (!_live || _breached)
            return;
        _breached = true;
        sink(new PresentationEvent(PresentationKind.Breach));
    }

    public void Motion(bool braking, double speed, double levelSpeed)
    {
        if (!_breached || _sustained || braking || speed < levelSpeed * 0.999)
            return;
        _sustained = true;
        sink(new PresentationEvent(PresentationKind.Sustained, (int)levelSpeed));
    }

    public void End(string reason)
    {
        if (!_live)
            return;
        _live = false;
        sink(new PresentationEvent(_breached ? PresentationKind.Exit : PresentationKind.Cancelled, 0, reason));
    }
}
