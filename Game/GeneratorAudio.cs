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
/// Sound of the Subspace Generator blocks (audio/generator_*.wav; rules in <see cref="GeneratorAudioModel"/>).
///
/// Three primary sounds: a start-up (electrical activation, mechanical spin-up), a charging hum with a subtle mechanical resonance
/// (a loop, quiet while the block only idles) and a shut-down (spin-down). Everything follows the block's replicated Working state,
/// the same state that lights the native core particles and turns the native ring subparts, so the sounds start and stop with what
/// is seen; whether the hum is the charging one comes from the server (<see cref="Publish"/>). Charging is suspended during warp,
/// so the hum drops to the idle level there. The sounds play through the game's SFX bus as positioned 3D sounds, so the game's
/// volume settings and distance attenuation apply; the warp sounds are not touched.
///
/// Client game thread only (the client scene's tick). One loop channel per generator that has a voice, at most
/// <see cref="GeneratorAudioModel.MaxVoices"/>; further ones are silent. A loop is started once and then only driven by volume and
/// pitch (never restarted by an update); it stops when the rings have stopped, the block leaves the scene, the session ends or
/// the plugin stops.
/// </summary>
internal static class GeneratorAudio
{
    private sealed class Emitter(Entity entity, string id, FunctionalBlockComponent block, bool capital, string key)
    {
        public readonly Entity Entity = entity;
        public readonly string Id = id;
        public readonly string Key = key;      // the same block in the server session (entity ids differ between sessions)
        public readonly FunctionalBlockComponent Block = block;
        public readonly GeneratorAudioModel.Profile Profile = capital ? GeneratorAudioModel.Capital : GeneratorAudioModel.Standard;
        public readonly bool Capital = capital;
        public bool Seen, WasWorking;
        public double Spin, Level;
        public Channel Loop, Shot;
        public GeneratorShot ShotKind;
        // per frame
        public VECTOR Position;
        public double Distance, Weight;
        public bool Working;
    }

    private static Feature _feature = null!;
    private static readonly FmodSounds Files = new(PluginFiles.Get("audio"), "bus:/SFX", spatial: true);
    private static readonly object Gate = new();
    private static readonly Dictionary<string, Emitter> Emitters = [];
    private static Dictionary<string, GeneratorActivity>? _published;
    private static Session? _client;
    private static long _last = Stopwatch.GetTimestamp(), _scanned;
    private static bool _unavailableLogged, _mismatchChecked, _scanWarned;

    public static void Declare(Feature generator)
    {
        _feature = Feature.Define("Generator block audio", f =>
        {
            f.NeedProperty(typeof(FunctionalBlockComponent), "Working");
            f.Need("audio listener transform", () => ListenerProperty() != null);
        }, generator);
    }

    /// <summary>Server tick: what every generator is doing (keyed by entity id). Replaced as a whole, never edited.</summary>
    public static void Publish(Dictionary<string, GeneratorActivity> activity)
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

    /// <summary>Immediate silence and forget everything: world unload, session change, plugin stop.</summary>
    public static void Stop(string why)
    {
        lock (Gate)
        {
            if (Emitters.Count == 0 && _client == null)
                return;
            foreach (var e in Emitters.Values)
                Silence(e, 0);
            if (Emitters.Count > 0)
                Log.Write($"Generator audio stopped ({why}): {Emitters.Count} generators released");
            Emitters.Clear();
            _client = null;
            Volatile.Write(ref _published, null);
        }
    }

    // ---- per frame -----------------------------------------------------------------------------------------------------

    private static void Update(Session client)
    {
        if (client.IsUnloading)
        {
            Stop("session unloading");
            return;
        }
        if (!ReferenceEquals(client, _client))
        {
            foreach (var e in Emitters.Values)
                Silence(e, 0);
            Emitters.Clear();
            _client = client;
            _scanned = 0;
            _mismatchChecked = false;
        }

        long now = Stopwatch.GetTimestamp();
        float dt = (float)Math.Min(0.1, Stopwatch.GetElapsedTime(_last, now).TotalSeconds);
        _last = now;
        if (_scanned == 0 || Stopwatch.GetElapsedTime(_scanned, now).TotalSeconds >= 1)
        {
            _scanned = now;
            Scan(client);
        }
        float master = Hooks.CurrentWarpSettings.GeneratorVolume;
        if (Emitters.Count == 0)
            return;
        if (master <= 0 || Singleton<VRageCore>.Instance.Engine.Get<AudioEngineComponent>() is not { IsLoaded: true } || !TryListener(out var listener))
        {
            ReleaseAll();
            return;
        }

        bool paused = client.Get<IGameTime>().DeltaTime <= TimeSpan.Zero;
        var published = Volatile.Read(ref _published);
        var dead = new List<string>();
        double weights = 0;
        foreach (var e in Emitters.Values)
        {
            if (!SubspaceGenerator.Alive(e.Entity) || !client.IsEntityInScene(e.Entity))   // B8: a ground block's data goes first
            {
                dead.Add(e.Id);
                continue;
            }
            bool working = e.Block.Working;
            if (!e.Seen)
            {
                // First sight (world load, block placed, coming into the scene): the state is joined, never announced.
                e.Seen = true;
                e.WasWorking = working;
                e.Spin = working ? 1 : 0;
                e.Level = working ? GeneratorAudioModel.IdleLevel : 0;
            }
            e.Working = working;
            var rel = WorldTransform.GetRelativeTransform(e.Entity.Data.GetWorldTransform(), listener);
            e.Position = new VECTOR { x = (float)rel.Position.X, y = (float)rel.Position.Y, z = (float)rel.Position.Z };
            e.Distance = rel.Position.Length();
            e.Weight = working || e.Spin > 0 ? GeneratorAudioModel.Weight(e.Distance, e.Profile.MaxDistance) : 0;
            weights += e.Weight;
        }
        foreach (string id in dead)
        {
            Silence(Emitters[id], 0.15f);
            Emitters.Remove(id);
            Log.Write($"Generator audio: block {id} left the scene, its sound faded out");
        }
        double group = GeneratorAudioModel.GroupGain(weights);

        // Loop voices: the nearest few of the generators that are working or still spinning down.
        var live = Emitters.Values.Where(e => e.Working || e.Spin > 0).ToList();
        var chosen = new HashSet<Emitter>(GeneratorAudioModel.ChooseVoices(
            live.Select(e => (e.Distance, (double)e.Profile.MaxDistance, FmodSounds.Playing(e.Loop))).ToList()).Select(i => live[i]));

        foreach (var e in Emitters.Values)
        {
            var activity = !e.Working ? GeneratorActivity.Off
                : published != null && published.TryGetValue(e.Key, out var a) && a == GeneratorActivity.Charging ? GeneratorActivity.Charging
                : GeneratorActivity.Idle;
            var shot = GeneratorAudioModel.Edge(e.WasWorking, e.Working, e.Spin);
            e.WasWorking = e.Working;
            if (!paused)
            {
                e.Spin = GeneratorAudioModel.Spin(e.Spin, e.Working, dt);
                e.Level += (GeneratorAudioModel.Target(activity) - e.Level) * (1 - Math.Exp(-dt / 0.7));
            }
            if (shot != GeneratorShot.None)
                StartShot(e, shot, master, group);
            Drive(e, chosen.Contains(e), master, group, paused);
            if (e.Shot.hasHandle())
            {
                if (FmodSounds.Playing(e.Shot))
                {
                    FmodSounds.Move(e.Shot, e.Position);
                    e.Shot.setPaused(paused);
                }
                else
                    e.Shot = default;
            }
        }
        if (!_mismatchChecked && published != null && Emitters.Count > 0)
        {
            _mismatchChecked = true;
            int matched = Emitters.Values.Count(e => published.ContainsKey(e.Key));
            Log.Write($"Generator audio: {Emitters.Count} generators on the client, {matched} matched to the server state ({published.Count} published)" +
                (matched < Emitters.Count ? " — unmatched ones idle quietly instead of charging" : ""));
        }
    }

    private static void StartShot(Emitter e, GeneratorShot kind, float master, double group)
    {
        // A reversal cuts the other sound short; a sound is only started when it can be heard.
        if (FmodSounds.Playing(e.Shot))
            FmodSounds.FadeOut(e.Shot, 0.2f);
        e.Shot = default;
        if (e.Distance >= e.Profile.MaxDistance)
            return;
        int sounding = Emitters.Values.Count(o => o != e && FmodSounds.Playing(o.Shot));
        if (sounding >= GeneratorAudioModel.MaxVoices)
            return;
        string name = kind == GeneratorShot.Startup ? "generator_startup" : "generator_shutdown";
        e.Shot = Files.PlaySpatial(name, (float)(master * e.Profile.ShotVolume * group), e.Profile.Pitch, e.Position,
            e.Profile.MinDistance, e.Profile.MaxDistance);
        e.ShotKind = kind;
        Log.Write($"Generator audio: {kind} of block {e.Id} ({(e.Capital ? "Capital" : "Standard")}, {e.Distance:F0} m, group gain {group:F2})");
    }

    private static void Drive(Emitter e, bool voice, float master, double group, bool paused)
    {
        double gain = GeneratorAudioModel.LoopGain(e.Level, e.Spin);
        bool playing = FmodSounds.Playing(e.Loop);
        if (!voice)
        {
            // Out of range, or beaten to a voice by nearer generators: a short fade; a hum that has already died just stops.
            if (playing)
            {
                if (gain < 0.0005)
                    FmodSounds.Stop(ref e.Loop);
                else
                    FmodSounds.FadeOut(e.Loop, 0.3f);
            }
            e.Loop = default;
            return;
        }
        if (gain < 0.0005 && !e.Working)
        {
            FmodSounds.Stop(ref e.Loop);     // the rings have stopped and the hum has died with them: completely silent
            return;
        }
        float volume = (float)(master * e.Profile.LoopVolume * group * gain);
        float pitch = (float)GeneratorAudioModel.LoopPitch(e.Profile.Pitch, e.Spin);
        if (!playing)
        {
            if (volume < 0.0005f)
                return;
            // Started part-way through, so the generators of one ship do not hum in phase.
            e.Loop = Files.PlaySpatial("generator_charge_loop", volume, pitch, e.Position, e.Profile.MinDistance, e.Profile.MaxDistance,
                Random.Shared.NextSingle());
        }
        else
        {
            e.Loop.setVolume(volume);
            e.Loop.setPitch(pitch);
            FmodSounds.Move(e.Loop, e.Position);
        }
        if (e.Loop.hasHandle())
            e.Loop.setPaused(paused);
    }

    private static void ReleaseAll()
    {
        foreach (var e in Emitters.Values)
            Silence(e, 0.2f);
    }

    private static void Silence(Emitter e, float fade)
    {
        if (fade > 0)
        {
            FmodSounds.FadeOut(e.Loop, fade);
            FmodSounds.FadeOut(e.Shot, fade);
        }
        else
        {
            FmodSounds.Stop(ref e.Loop);
            FmodSounds.Stop(ref e.Shot);
        }
        e.Loop = e.Shot = default;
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
        {
            Silence(Emitters[id], 0.15f);
            Emitters.Remove(id);
            Log.Write($"Generator audio: block {id} gone from the client scene");
        }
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
            bool capital = block.Definition.Guid == SubspaceGenerator.CapitalBlockGuid;
            Emitters[id] = new Emitter(entity, id, functional, capital, SubspaceGenerator.AudioKey(block));
            Log.Write($"Generator audio: block {id} found on the client ({(capital ? "Capital" : "Standard")})");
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
