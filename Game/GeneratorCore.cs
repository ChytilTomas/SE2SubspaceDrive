using System.Reflection;
using Keen.Game2.Client.WorldObjects.CubeBlocks.Effects;
using Keen.VRage.Game.Client.Effects.Components;
using SE2Core;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// The generators' energy core (a looped plasma particle effect in the block's native <c>OnUsedParticleEffects</c>) must be invisible
/// when the block is not working. The native <c>BlockEffectsComponent.OnWorkingChanged</c> stops the loop only in its
/// <c>OnUseAudioEvent</c> branch; the generators have no audio event (their sound is the plugin's own, a copied gyroscope hum would
/// play over it), so the loop was never stopped and the plasma stayed lit after shut-down. This postfix ends the emission when the
/// block stops working, for the two generator core effects only; the engine's own start (and resume) on Working is unchanged and the
/// last particles fade out in under 3 s, as designed.
/// </summary>
internal static class GeneratorCore
{
    /// <summary>The two core effects (<c>SubspaceFieldGenerator_Core</c>, <c>SubspaceFieldGeneratorCapital_Core</c>), ids from tools/make-generator-mod.py.</summary>
    internal static readonly Guid[] CoreEffects = [new("cc286fe2-692c-5f55-8599-d70bc802d107"), new("0ad92dc8-70a4-597a-8f3c-098ecc75c1b4")];

    private static Feature _feature = null!;
    private static FieldInfo? _handle;
    public static long Stopped;

    public static void Declare(Feature generator)
    {
        _feature = Feature.Define("Generator core shut-down", f =>
        {
            _handle = f.NeedField(typeof(BlockEffectsComponent), "_workingParticleEffect");
            f.Postfix(typeof(BlockEffectsComponent), "OnWorkingChanged", typeof(GeneratorCore), nameof(WorkingChanged), args: [typeof(bool)]);
        }, generator);
    }

    internal static bool IsCore(Guid effect) => Array.IndexOf(CoreEffects, effect) >= 0;

    private static void WorkingChanged(object __instance, bool working)
    {
        if (working || !_feature.On)
            return;
        _feature.Run(() =>
        {
            if (_handle?.GetValue(__instance) is not ParticleEffectHandle { IsDisposed: false } handle || !IsCore(handle.ResolvedDefinition.Guid))
                return;
            handle.StopEmitting();
            if (Interlocked.Increment(ref Stopped) == 1)
                Log.Write("Generator core: plasma emission stopped on shut-down (first block).");
        });
    }
}
