using System.Diagnostics;
using System.Reflection;
using FMOD;
using Keen.Game2.Simulation.Utils;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.VRage.Audio.EngineComponents;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.GameTimes;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using SE2Core;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// Sound of the Subspace Generator blocks (audio/generator_*.wav; levels in <see cref="GeneratorAudioModel"/>, timing in
/// <see cref="GeneratorSequence"/>, channels in <see cref="GeneratorVoice"/>).
///
/// Each size has its own start-up, operating loop and shut-down. They follow the block's replicated Working state on the same clock as
/// the singularity in it, so what is heard starts, reverses and stops with what is seen. Whether the generator charges, idles or
/// sustains a warp comes from the server (<see cref="Publish"/>) and only changes the loop's level; there is no sound per warp level.
/// The sounds play through the game's SFX bus as positioned 3D sounds, so the game's volume settings and distance attenuation apply;
/// the warp sounds are not touched.
///
/// Client game thread only (the client scene's tick). At most <see cref="GeneratorAudioModel.MaxVoices"/> generators sound at once; the
/// others go on silently and join when a voice frees up. The files are loaded when a generator of that size is found and freed with
/// the session.
/// </summary>
internal static class GeneratorAudio
{
    private sealed class Emitter(Entity entity, string id, FunctionalBlockComponent block, GeneratorAudioModel.Profile profile, string key, int index)
    {
        public readonly Entity Entity = entity;
        public readonly string Id = id;
        public readonly string Key = key;      // the same block in the server session (entity ids differ between sessions)
        public readonly FunctionalBlockComponent Block = block;
        public readonly GeneratorAudioModel.Profile Profile = profile;
        public readonly GeneratorVoice Voice = new(profile, GeneratorAudioModel.Detune(index));
        public GeneratorSequence Sequence => Voice.Sequence;
        // per frame
        public VECTOR Position;
        public double Distance;
    }

    private static Feature _feature = null!;
    private static readonly FmodSounds Files = new(PluginFiles.Get("audio"), "bus:/SFX", spatial: true);
    private static readonly object Gate = new();
    private static readonly Dictionary<string, Emitter> Emitters = [];
    private static Dictionary<string, GeneratorReport>? _published;
    private static Session? _client;
    private static long _last = Stopwatch.GetTimestamp(), _scanned, _freeAt, _entered;
    private static bool _unavailableLogged, _mismatchChecked, _scanWarned, _joined;
    private static int _found;
    private static double _group = 1;

    public static void Declare(Feature generator)
    {
        _feature = Feature.Define("Generator block audio", f =>
        {
            f.NeedProperty(typeof(FunctionalBlockComponent), "Working");
            f.Need("audio listener transform", () => ListenerProperty() != null);
        }, generator);
    }

    /// <summary>Server tick: what every generator is doing (keyed by entity id). Replaced as a whole, never edited.</summary>
    public static void Publish(Dictionary<string, GeneratorReport> activity)
    {
        Volatile.Write(ref _published, activity);
    }

    /// <summary>Client scene tick.</summary>
    public static void UpdateClient(Session client)
    {
        if (!_feature.On)
        {
            Stop("feature off");
            return;
        }
        _feature.Run(() =>
        {
            lock (Gate)
                Update(client);
        });
    }

    /// <summary>
    /// Engine pump, menu included: a world that is left stops ticking before anything here would notice, so its sounds are ended from
    /// outside, and the files are freed once they have faded.
    /// </summary>
    public static void CheckSession(Session? client)
    {
        lock (Gate)
        {
            if (_client != null && (!ReferenceEquals(client, _client) || _client.IsUnloading))
                Stop("world left", 0.25f);
            if (_client == null && _freeAt != 0 && Environment.TickCount64 >= _freeAt)
            {
                _freeAt = 0;
                Log.Write($"Generator audio: {Files.Unload()} sound files freed");
            }
        }
    }

    /// <summary>Silence and forget everything: world left, feature off, plugin stop.</summary>
    public static void Stop(string why, float fade = 0)
    {
        lock (Gate)
        {
            if (Emitters.Count == 0 && _client == null)
                return;
            foreach (var e in Emitters.Values)
                e.Voice.Silence(fade);
            if (Emitters.Count > 0)
            {
                Log.Write($"Generator audio stopped ({why}): {Emitters.Count} generators released");
                _freeAt = Environment.TickCount64 + 1000;
            }
            Emitters.Clear();
            _client = null;
            Volatile.Write(ref _published, null);
        }
    }

    // ---- per frame -----------------------------------------------------------------------------------------------------

    private static void Update(Session client)
    {
        if (client.IsUnloading || !ReferenceEquals(client, _client))
        {
            Stop("world left", 0.25f);
            if (client.IsUnloading)
                return;
            (_client, _scanned, _mismatchChecked, _joined, _group, _entered) = (client, 0, false, false, 1, Stopwatch.GetTimestamp());
        }

        long now = Stopwatch.GetTimestamp();
        float dt = (float)Math.Min(0.1, Stopwatch.GetElapsedTime(_last, now).TotalSeconds);
        _last = now;
        if (_scanned == 0 || Stopwatch.GetElapsedTime(_scanned, now).TotalSeconds >= 1)
        {
            _scanned = now;
            Scan(client);
        }
        if (Emitters.Count == 0)
            return;
        bool paused = client.Get<IGameTime>().DeltaTime <= TimeSpan.Zero;
        var published = Volatile.Read(ref _published);
        List<string>? dead = null;
        foreach (var e in Emitters.Values)
        {
            if (!SubspaceGenerator.Alive(e.Entity) || !client.IsEntityInScene(e.Entity))   // B8: a ground block's data goes first
                (dead ??= []).Add(e.Id);
            else
                e.Sequence.Step(paused ? 0 : dt, e.Block.Working, Report(published, e.Key).Activity);
        }
        dead?.ForEach(id => Remove(id, "left the scene"));

        float master = Hooks.CurrentWarpSettings.GeneratorVolume;
        if (master <= 0 || Singleton<VRageCore>.Instance.Engine.Get<AudioEngineComponent>() is not { IsLoaded: true } || !TryListener(out var listener))
        {
            foreach (var e in Emitters.Values)
                e.Voice.Silence(0.2f);
            return;
        }
        double weights = 0;
        foreach (var e in Emitters.Values)
        {
            var rel = WorldTransform.GetRelativeTransform(e.Entity.Data.GetWorldTransform(), listener);
            e.Position = new VECTOR { x = (float)rel.Position.X, y = (float)rel.Position.Y, z = (float)rel.Position.Z };
            e.Distance = rel.Position.Length();
            weights += e.Sequence.Audible ? GeneratorAudioModel.Weight(e.Distance, e.Profile.MaxDistance) : 0;
        }
        _group += (GeneratorAudioModel.GroupGain(weights) - _group) * (1 - Math.Exp(-dt / 0.4));    // a generator joining does not duck the others at once

        // The nearest few of those that have something to say.
        var live = Emitters.Values.Where(e => e.Sequence.Audible).ToList();
        var chosen = GeneratorAudioModel.ChooseVoices(live.Select(e => (e.Distance, (double)e.Profile.MaxDistance, e.Voice.Playing)).ToList()).Select(i => live[i]).ToHashSet();
        foreach (var e in Emitters.Values)
        {
            if (!chosen.Contains(e))
                e.Voice.Silence(0.3f);
            else if (e.Voice.Drive(Files, (float)(master * e.Profile.Volume * _group), e.Position, paused) is var started and not GeneratorShot.None)
                Log.Write($"Generator audio: {started} of block {e.Id} ({e.Profile.Name}, from {e.Sequence.ShotAt:F1} s, {e.Distance:F0} m, group gain {_group:F2})");
        }
        if (!_mismatchChecked && published != null && Emitters.Count > 0)
        {
            _mismatchChecked = true;
            int matched = Emitters.Values.Count(e => published.ContainsKey(e.Key));
            Log.Write($"Generator audio: {Emitters.Count} generators on the client, {matched} matched to the server state ({published.Count} published)" +
                (matched < Emitters.Count ? " — unmatched ones idle quietly instead of charging" : ""));
        }
    }

    private static GeneratorReport Report(Dictionary<string, GeneratorReport>? published, string key) =>
        published != null && published.TryGetValue(key, out var r) ? r : new(GeneratorActivity.Idle, false);

    private static void Remove(string id, string why)
    {
        Emitters[id].Voice.Silence(0.35f);
        Emitters.Remove(id);
        Log.Write($"Generator audio: block {id} {why}, its sound faded out");
    }

    // ---- generators on the client ----------------------------------------------------------------------------------

    private static void Scan(Session client)
    {
        var seen = new HashSet<string>();
        int found = ScanType<FunctionalBlockComponent>(client, seen);
        // Should the typed query not reach the generators, the broader block query is the fallback (only while the server knows some).
        if (found == 0 && Volatile.Read(ref _published) is { Count: > 0 })
        {
            found = ScanType<CubeBlockComponent>(client, seen);
            if (found == 0 && !_scanWarned)
            {
                _scanWarned = true;
                Log.Write("Generator audio: the server has generators but the client scene shows none; silent");
            }
        }
        foreach (string id in Emitters.Keys.Where(id => !seen.Contains(id)).ToList())
            Remove(id, "gone from the client scene");
        _joined |= Emitters.Count > 0 || Stopwatch.GetElapsedTime(_entered).TotalSeconds > 5;      // the world is up: what appears from here on was placed
    }

    private static int ScanType<T>(Session client, HashSet<string> seen) where T : Component
    {
        int found = 0;
        foreach (var entity in client.GetEntitiesOfType<T>())
        {
            if (entity.TryGet<CubeBlockComponent>() is not { } block || !SubspaceGenerator.IsGenerator(block.Definition.Guid) ||
                entity.TryGet<FunctionalBlockComponent>() is not { } functional)
                continue;
            found++;
            string id = entity.DEntity.ToString();
            seen.Add(id);
            if (Emitters.ContainsKey(id))
                continue;
            var profile = SubspaceGenerator.IsCapital(block.Definition.Guid) ? GeneratorAudioModel.Capital
                : block.Definition.Guid == SubspaceGenerator.CompactBlockGuid ? GeneratorAudioModel.Compact : GeneratorAudioModel.Standard;
            var e = Emitters[id] = new Emitter(entity, id, functional, profile, SubspaceGenerator.AudioKey(block), _found++);
            // Running when the world came up, or running for a while where the player only now arrives: joined. Placed or repaired now: it starts.
            var report = Report(Volatile.Read(ref _published), e.Key);
            bool join = functional.Working && (!_joined || report.Settled);
            if (join)
                e.Sequence.Join(report.Activity);
            Files.Preload(GeneratorVoice.Files(profile));
            Log.Write($"Generator audio: block {id} found on the client ({profile.Name}, working={functional.Working}{(join ? ", joined" : "")})");
            _mismatchChecked = false;
        }
        return found;
    }

    // ---- the game's listener ------------------------------------------------------------------------------------

    private static PropertyInfo? ListenerProperty() =>
        typeof(AudioEngineComponent).Assembly.GetType("Keen.VRage.Audio.AudioManager")
            ?.GetProperty("ListenerTransform", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

    private static PropertyInfo? _listenerProperty;
    private static object? _manager;

    /// <summary>The transform the game itself measures its 3D events against (the camera entity, or its audio origin).</summary>
    private static bool TryListener(out WorldTransform listener)
    {
        listener = default;
        try
        {
            _listenerProperty ??= ListenerProperty();
            if (_listenerProperty == null)
                return false;
            _manager ??= _listenerProperty.DeclaringType!.BaseType?.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
            if (_manager == null)
                return false;
            listener = (WorldTransform)_listenerProperty.GetValue(_manager)!;
            return true;
        }
        catch (Exception ex)
        {
            if (!_unavailableLogged)
            {
                _unavailableLogged = true;
                Log.Write($"Generator audio: listener unavailable ({ex.GetType().Name}: {ex.Message}); silent");
            }
            _manager = null;
            return false;
        }
    }
}
