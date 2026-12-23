using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using Keen.Game2.Client.WorldObjects.CubeBlocks.Effects;
using Keen.Game2.Simulation.GameSystems.Explosions;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Game.Client.Effects.Components;
using SE2Core;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// Damage and destruction of the generators. The game does the work: its <c>BlockDestructionExplosionComponent</c> explodes a destroyed block
/// once (grinding goes through <c>Demolish</c>, which raises no destruction), and its <c>BlockEffectsComponent</c> shows sparks, smoke and
/// fire by health. The plugin adds only what depends on the operating state: how strong the explosion is, and that the sparks and the
/// fire of a damaged generator end when it is switched off.
/// </summary>
internal static class GeneratorDamage
{
    private const long PollMs = 250;
    // damage particles fed by the generator's power: sparks and fire (medium and large); the smoke stays as the mark of the damage
    private static readonly HashSet<Guid> Powered =
        [new("2113ece5-6d63-4753-b12a-83664c3b22e9"), new("427ec84c-0405-4011-8cc7-232c00ab5b3b"), new("e9aad6d7-5923-4a7f-bd13-77c7918bd43c"), new("3ccf2891-968b-47c2-998d-fb60ea82b514")];

    private static Feature _blast = null!, _effects = null!;
    private static FieldInfo? _loops, _definition, _handle;
    private static readonly ConditionalWeakTable<CubeBlockComponent, StrongBox<bool>> Supplied = new();
    private sealed class Damaged(BlockEffectsComponent effects) { public readonly BlockEffectsComponent Effects = effects; public bool Operating = true; }
    private static readonly List<Damaged> Watched = [];     // under its own lock: the health signal may come from a job
    private static Session? _session;
    private static long _next;

    public static void Declare(Feature generator)
    {
        _blast = Feature.Define("Generator destruction explosion", f =>
        {
            f.Prefix(typeof(BlockDestructionExplosionComponent), "OnBeforeTakingDamage", typeof(GeneratorDamage), nameof(BeforeDamage), args: [typeof(BlockDamageInfo)]);
            f.Postfix(typeof(ResourceContainerBlockDestructionExplosionComponent), "TryGetExplosionParameters", typeof(GeneratorDamage), nameof(Parameters), args: []);
        }, generator);
        _effects = Feature.Define("Generator damage effects", f =>
        {
            _loops = f.NeedField(typeof(BlockEffectsComponent), "_loopedDamageParticleEffects");
            _definition = f.NeedField(typeof(BlockEffectsComponent), "_definition");
            _handle = f.NeedField(typeof(BlockEffectsComponent).GetNestedType("ParticleEffectWithSupportingDummy", BindingFlags.NonPublic), "ParticleEffect");
            f.Postfix(typeof(BlockEffectsComponent), "UpdateHealthIntegrityEffects", typeof(GeneratorDamage), nameof(HealthChanged), args: [typeof(float), typeof(bool)]);
        }, generator);
    }

    private static CubeBlockComponent? Generator(Entity? entity) =>
        entity?.TryGet<CubeBlockComponent>() is { } block && SubspaceGenerator.IsGenerator(block.Definition.Guid) ? block : null;

    private static bool Operating(CubeBlockComponent block, bool suppliedBefore) =>
        block is PowerableBlockComponent p && GeneratorBlastModel.Operating(p.Enabled, block.Grid.GridIsTurnedOn, p.Functional, p.Supplied, suppliedBefore);

    // ---- server: the explosion --------------------------------------------------------------------------------------

    // The hit that breaks the block may take its power connection first: keep the supply it had while it worked.
    private static void BeforeDamage(BlockDestructionExplosionComponent __instance)
    {
        if (_blast.On)
            _blast.Run(() =>
            {
                if (Generator(__instance.Entity) is PowerableBlockComponent { Functional: true } p)
                    Supplied.GetValue(p, _ => new StrongBox<bool>()).Value = p.Supplied;
            });
    }

    private static void Parameters(ResourceContainerBlockDestructionExplosionComponent __instance, ResourceContainerBlockDestructionExplosionDefinition ____definition,
        ref DestructionExplosionParameters? __result)
    {
        if (!_blast.On)
            return;
        var result = __result;
        _blast.Run(() =>
        {
            if (Generator(__instance.Entity) is not { } block || ____definition.Explosion is not { } explosion ||
                __instance.Entity.TryGet<Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources.ResourceContainerComponent>() is not { } container)
                return;
            double level = (double)container.CurrentChargeLevel;
            bool operating = Operating(block, Supplied.TryGetValue(block, out var before) && before.Value);
            var d = ____definition;
            var scale = GeneratorBlastModel.Scale(new BlastScalars(d.EmptyRadiusScalar, d.FullRadiusScalar, d.EmptyDamageScalar, d.FullDamageScalar), level, operating);
            result = scale is { } s ? new DestructionExplosionParameters(explosion, d.ExplosionCenter, s.Radius, s.Damage) : null;
            string text = scale is { } x ? FormattableString.Invariant($"radius {explosion.ExplosionRadius * x.Radius:F1} m, damage x{x.Damage:F2}") : "no explosion";
            Log.Write(FormattableString.Invariant($"Generator destroyed: {block.Entity.DEntity} {explosion.DebugName}, charge {level:P0}, {(operating ? "operating" : "off")}: {text}"));
        });
        __result = result;
    }

    // ---- client: sparks and fire end with the power -----------------------------------------------------------------

    private static void HealthChanged(BlockEffectsComponent __instance)
    {
        if (!_effects.On)
            return;
        _effects.Run(() =>
        {
            if (Generator(__instance.Entity) is not { } block)
                return;
            lock (Watched)
            {
                var entry = Watched.Find(w => w.Effects == __instance);
                if (entry == null)
                {
                    if (block.HealthIntegrity >= 1)
                        return;
                    Watched.Add(entry = new Damaged(__instance));
                }
                // the engine has just started or resumed what belongs to this health: take the powered ones back while the block is off
                entry.Operating = Operating(block, suppliedBefore: true);
                if (!entry.Operating)
                    Apply(entry, block);
            }
        });
    }

    /// <summary>Client tick: a damaged generator that was switched on or off since the last look.</summary>
    public static void ClientTick(Session client)
    {
        if (!_effects.On || _session == client && (Watched.Count == 0 || Environment.TickCount64 < _next))
            return;
        _effects.Run(() =>
        {
            lock (Watched)
            {
                if (_session != client)
                {
                    _session = client;
                    Watched.Clear();
                }
                _next = Environment.TickCount64 + PollMs;
                for (int i = Watched.Count - 1; i >= 0; i--)
                {
                    var w = Watched[i];
                    if (_loops!.GetValue(w.Effects) == null || Generator(w.Effects.Entity) is not { } block)     // left the scene
                    {
                        Watched.RemoveAt(i);
                        continue;
                    }
                    bool operating = Operating(block, suppliedBefore: true);
                    if (operating == w.Operating)
                        continue;
                    w.Operating = operating;
                    Apply(w, block);
                }
            }
        });
    }

    private static void Apply(Damaged w, CubeBlockComponent block)
    {
        if (_loops!.GetValue(w.Effects) is not IEnumerable loops || _definition!.GetValue(w.Effects) is not BlockEffectsComponentDefinition { OnDamagedBlockParticleEffect: { } bands })
            return;
        var due = new HashSet<Guid>();      // effects of the present health, by the engine's own thresholds
        foreach (var band in bands)
            if (block.HealthIntegrity < band.HealthIntegrityUpperThreshold && block.HealthIntegrity > band.HealthIntegrityLowerThreshold)
                foreach (var effect in band.ParticleEffects)
                    if (effect.ParticleEffect != null)
                        due.Add(effect.ParticleEffect.Guid);
        foreach (object pair in loops)
        {
            if (pair.GetType().GetProperty("Value")!.GetValue(pair) is not IEnumerable handles)
                continue;
            var key = pair.GetType().GetProperty("Key")!.GetValue(pair)!;
            foreach (object item in handles)
            {
                if (_handle!.GetValue(item) is not ParticleEffectHandle { IsDisposed: false } handle || Source(key) is not { } id || !Powered.Contains(id))
                    continue;
                if (!w.Operating)
                    handle.StopEmitting();
                else if (due.Contains(id))
                    handle.ResumeEmitting();
            }
        }
    }

    // the map key wraps the effect definition (a set resolves to one of its variants, so the handle's own definition is not the one listed)
    private static Guid? Source(object key)
    {
        foreach (var f in key.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            if (f.GetValue(key) is Keen.VRage.Library.Definitions.Definition d)
                return d.Guid;
        return null;
    }
}
