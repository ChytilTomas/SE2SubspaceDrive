namespace SE2SubspaceDrive;

internal enum TransitState { Idle, Spooling, Commit, Transit, Exiting, Releasing }

internal enum TransitStep { None, Commit, Relocate, Exit }

/// <summary>
/// Subspace Transit transaction and DCS scheduling guard, on plain data (unit-tested offline).
/// The game side arms at most one continuation per server tick, only from outside Scene.Tick (the
/// Scene.Tick postfix), for the next tick's relocation phase (FastTravelUpdate.Teleport, or the Phase 6B
/// shared-motion slot inside PhysicsUpdate for an assembly of several grids). A continuation runs only
/// with the current token, in the tick it was armed for, and at most once per tick; anything else is
/// stale and does nothing. Cleanup is idempotent: every path ends in Idle with nothing registered.
/// </summary>
internal sealed class TransitTransaction
{
    public const int ReleaseTicks = 3;   // ticks to wait for the native trigger refresh after the exit write

    private long _tokens;

    public TransitState State { get; private set; }
    public long Generation { get; private set; }
    public bool Registered { get; private set; }
    public bool StagedMove { get; private set; }
    public long Armed { get; private set; }
    public long ArmedForTick { get; private set; }
    public long LastRunTick { get; private set; } = -1;
    public int Relocations { get; private set; }
    public int ReleasingFor { get; private set; }
    public string? Reason { get; private set; }

    /// <summary>Idle to Spooling. Nothing is registered and no world state is touched.</summary>
    public bool Begin()
    {
        if (State != TransitState.Idle)
            return false;
        Generation++;
        State = TransitState.Spooling;
        Registered = StagedMove = false;
        Armed = 0;
        Relocations = ReleasingFor = 0;
        Reason = null;
        return true;
    }

    /// <summary>Transit only: the next Teleport phase writes the staged transform.</summary>
    public bool Stage()
    {
        if (State != TransitState.Transit)
            return false;
        StagedMove = true;
        return true;
    }

    /// <summary>An armed continuation that has not run by the end of its tick missed the phase.</summary>
    public bool Missed(long tick) => Armed != 0 && tick >= ArmedForTick;

    /// <summary>End of server tick <paramref name="tick"/>, outside Scene.Tick. Returns a token or 0.</summary>
    public long Arm(long tick)
    {
        if (Armed != 0)
            return 0;
        bool needed = State is TransitState.Spooling or TransitState.Exiting ||
            (State == TransitState.Transit && StagedMove);
        if (!needed)
            return 0;
        Armed = ++_tokens;
        ArmedForTick = tick + 1;
        return Armed;
    }

    /// <summary>Teleport phase of <paramref name="tick"/>. Returns the one step to perform, or None if stale.</summary>
    public TransitStep Run(long token, long tick)
    {
        if (token == 0 || token != Armed || tick != ArmedForTick || tick == LastRunTick)
            return TransitStep.None;
        Armed = 0;
        LastRunTick = tick;
        switch (State)
        {
            case TransitState.Spooling:
                State = TransitState.Commit;
                return TransitStep.Commit;
            case TransitState.Transit when StagedMove:
                StagedMove = false;
                Relocations++;
                return TransitStep.Relocate;
            case TransitState.Exiting:
                if (StagedMove)
                    Relocations++;
                StagedMove = false;
                return TransitStep.Exit;
            default:
                return TransitStep.None;
        }
    }

    /// <summary>After the commit step registered every member.</summary>
    public void Committed()
    {
        if (State != TransitState.Commit)
            return;
        Registered = true;
        State = TransitState.Transit;
    }

    /// <summary>
    /// Ends the transit. Spooling has nothing registered and goes straight to Idle (returns false).
    /// Commit and Transit go to Exiting and keep a staged move as the final write (returns true).
    /// Any later state: no-op.
    /// </summary>
    public bool RequestExit(string reason)
    {
        switch (State)
        {
            case TransitState.Spooling:
                Reason ??= reason;
                Armed = 0;
                State = TransitState.Idle;
                return false;
            case TransitState.Commit or TransitState.Transit:
                Reason ??= reason;
                State = TransitState.Exiting;
                return true;
            default:
                return false;
        }
    }

    /// <summary>After the exit step: unregistered, final write done.</summary>
    public void Exited()
    {
        if (State != TransitState.Exiting)
            return;
        Registered = false;
        ReleasingFor = 0;
        State = TransitState.Releasing;
    }

    /// <summary>One tick of Releasing. True when the release may be verified and closed.</summary>
    public bool ReleaseTick(bool refreshed)
    {
        if (State != TransitState.Releasing)
            return false;
        ReleasingFor++;
        return refreshed || ReleasingFor >= ReleaseTicks;
    }

    public void Released()
    {
        if (State == TransitState.Releasing)
            State = TransitState.Idle;
    }

    /// <summary>
    /// Idempotent emergency cleanup from any state: drops the registration, cancels any armed
    /// continuation (it becomes stale) and returns to Idle. True only if something was registered.
    /// </summary>
    public bool Abort(string reason)
    {
        bool had = Registered;
        Registered = StagedMove = false;
        Armed = 0;
        if (State != TransitState.Idle)
        {
            Reason ??= reason;
            State = TransitState.Idle;
        }
        return had;
    }
}
