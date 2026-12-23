namespace SE2SubspaceDrive;

/// <summary>
/// When the two warp keys act. A press that fails either step is dropped without any reaction: no notice, sound, level change or charge.
/// Only the keys pass through here; automatic braking, cancellation and the other safety functions never do.
/// </summary>
internal static class WarpKeyGate
{
    /// <summary>Client: a new press only. A key held since before the pilot took control (or since a menu was open) needs a release first.</summary>
    public static bool Pressed(bool held, bool wasHeld, bool acceptsInput, bool piloting) => held && !wasHeld && acceptsInput && piloting;

    /// <summary>Server, toggle key: activation needs the pilot and a generator the charge pool accepts. While a warp runs the key is the way
    /// out and needs the pilot only: no state of the generators ever takes the manual exit away.</summary>
    public static bool Toggle(bool seated, bool warping, Func<bool> eligibleGenerator) => seated && (warping || eligibleGenerator());

    /// <summary>Server, level key: the pilot and an eligible generator, before and during a warp.</summary>
    public static bool Cycle(bool seated, Func<bool> eligibleGenerator) => seated && eligibleGenerator();
}
