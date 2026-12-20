namespace SE2SubspaceDrive;

/// <summary>What one tick of a generator's access state asks for, and what to report.</summary>
internal enum AccessStep { Access, Skip }

/// <summary>A transition worth one diagnostic event (never one per tick).</summary>
internal enum AccessEvent { None, Unreadable, Restored }

/// <summary>
/// One tracked generator's read access (B7). The block's resource data is closed by the native removal path
/// (<c>ResourceContainerComponent.OnBeforeRemovedFromScene</c>) while the block can still be in the scene for a few seconds;
/// reading it then throws. The game-side validity check finds that first; a read that still fails is the fallback. Either way the
/// generator is marked unreadable once, skipped on every tick after, retried only at the periodic rescan, restored when a retry
/// reads again, and unregistered only when the rescan no longer finds the block (confirmed removal). A single failure never
/// unregisters it.
/// </summary>
internal sealed class GeneratorAccess
{
    public bool Unreadable { get; private set; }
    public string? Why { get; private set; }
    public long Skipped { get; private set; }       // ticks skipped in the current or last episode
    public long Episodes { get; private set; }
    public long SinceTick { get; private set; }     // tick the current or last episode began

    /// <summary>This tick: access the generator, or skip it (unreadable and not a rescan tick).</summary>
    public AccessStep Next(bool rescan)
    {
        if (!Unreadable || rescan)
            return AccessStep.Access;
        Skipped++;
        return AccessStep.Skip;
    }

    /// <summary>The access found the data unavailable (validity check) or the read failed: reported once per episode.</summary>
    public AccessEvent Failed(string why, long tick)
    {
        if (Unreadable)
            return AccessEvent.None;
        Unreadable = true;
        Why = why;
        Skipped = 0;
        SinceTick = tick;
        Episodes++;
        return AccessEvent.Unreadable;
    }

    /// <summary>The access read the generator: restored if it was unreadable.</summary>
    public AccessEvent Read()
    {
        if (!Unreadable)
            return AccessEvent.None;
        Unreadable = false;
        return AccessEvent.Restored;
    }
}
