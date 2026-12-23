using System.Reflection;
using FMOD;
using Keen.VRage.Audio.EngineComponents;
using SE2Core;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// Replaceable sound files beside the DLL, played through FMOD core into one of the game's Studio buses, so the stock
/// volume sliders apply. Missing files are skipped (logged once). Not thread-bound; callers keep to one thread each.
/// <paramref name="spatial"/>: the files are mono 3D samples for <see cref="PlaySpatial"/> (inverse rolloff tapering to silence at the max distance).
/// </summary>
internal sealed class FmodSounds(string folder, string bus, bool spatial = false)
{
    private static FMOD.System _core;
    private static FMOD.Studio.System _studio;
    private readonly Dictionary<string, Sound?> _sounds = [];
    private FMOD.Studio.Bus _bus;
    private bool _locked;

    /// <summary>Lock the bus early: its channel group exists only after the game's next audio update.</summary>
    public bool Prepare()
    {
        // The lock belongs to the bus, not to its caller: when another player here holds it already, the group exists just as well.
        if (!_locked && Open() && _studio.getBus(bus, out _bus) == RESULT.OK && _bus.lockChannelGroup() is RESULT.OK or RESULT.ERR_ALREADY_LOCKED)
            _locked = true;
        return _locked;
    }

    public Channel Play(string name, float volume, bool paused, float pitch = 1)
    {
        Prepare();
        if (Load(name) is not { } sound)
            return default;
        var group = _locked && _bus.getChannelGroup(out var bus) == RESULT.OK ? bus
            : _core.getMasterChannelGroup(out var master) == RESULT.OK ? master : default;
        if (_core.playSound(sound, group, true, out var channel) != RESULT.OK)
            return default;
        channel.setVolume(volume);
        channel.setPitch(pitch);
        channel.setPaused(paused);
        return channel;
    }

    /// <summary>
    /// A positioned sound, held until <see cref="Start"/>. <paramref name="position"/> is relative to the listener, in the game's own
    /// convention (what the game gives its native events). Plays only through the locked game bus: without it there is no sound, so the
    /// volume sliders always apply. <paramref name="at"/>: seconds into the file.
    /// </summary>
    public Channel PlaySpatial(string name, float volume, float pitch, VECTOR position, float min, float max, double at = 0)
    {
        if (!Prepare() || Load(name) is not { } sound || _bus.getChannelGroup(out var group) != RESULT.OK)
            return default;
        if (_core.playSound(sound, group, true, out var channel) != RESULT.OK)
            return default;
        Move(channel, position);
        channel.set3DMinMaxDistance(min, max);
        channel.setVolume(volume);
        channel.setPitch(pitch);
        if (at > 0 && sound.getDefaults(out float rate, out _) == RESULT.OK)
            channel.setPosition((uint)(at * rate), TIMEUNIT.PCM);
        return channel;
    }

    /// <summary>Starts a held channel, and a second one on exactly the same sample; <paramref name="fade"/>: seconds to fade in.</summary>
    public static void Start(Channel channel, Channel with, float fade)
    {
        if (channel.getDSPClock(out _, out ulong now) == RESULT.OK && _core.getSoftwareFormat(out int rate, out _, out _) == RESULT.OK)
        {
            now += 2048;            // a mixer block or two ahead, so both are seen in time
            foreach (var c in (ReadOnlySpan<Channel>)[channel, with])
            {
                c.setDelay(now, 0, false);
                if (fade > 0)
                {
                    c.addFadePoint(now, 0f);
                    c.addFadePoint(now + (ulong)(rate * fade), 1f);
                }
            }
        }
        channel.setPaused(false);
        with.setPaused(false);
    }

    /// <summary>Where a channel is in its file.</summary>
    public static double Seconds(Channel channel) =>
        channel.getCurrentSound(out var sound) == RESULT.OK && sound.getDefaults(out float rate, out _) == RESULT.OK &&
        channel.getPosition(out uint at, TIMEUNIT.PCM) == RESULT.OK ? at / rate : 0;

    /// <summary>Loads files before they are needed, so starting them does not touch the disk.</summary>
    public void Preload(IEnumerable<string> names)
    {
        if (!Prepare())
            return;
        foreach (string name in names)
            Load(name);
    }

    /// <summary>Frees every loaded file (channels still playing one stop); they load again on the next use. Only while the game's audio runs.</summary>
    public int Unload()
    {
        int freed = 0;
        if (_studio.isValid())
            foreach (var sound in _sounds.Values)
                if (sound?.release() == RESULT.OK)
                    freed++;
        _sounds.Clear();
        return freed;
    }

    public static void Move(Channel channel, VECTOR position)
    {
        var velocity = default(VECTOR);
        channel.set3DAttributes(ref position, ref velocity);
    }

    public static bool Playing(Channel channel) =>
        channel.hasHandle() && channel.isPlaying(out bool playing) == RESULT.OK && playing;

    /// <summary>Click-free stop: an FMOD fade point ramps the channel to silence, then the mixer stops it.</summary>
    public static void FadeOut(Channel channel, float seconds)
    {
        if (!Playing(channel))
            return;
        if (channel.getDSPClock(out _, out ulong now) != RESULT.OK || _core.getSoftwareFormat(out int rate, out _, out _) != RESULT.OK)
        {
            channel.stop();
            return;
        }
        ulong end = now + (ulong)(rate * seconds);
        float level = FadeLevel(channel, now);
        channel.removeFadePoints(now, ulong.MaxValue);
        channel.addFadePoint(now, level);
        channel.addFadePoint(end, 0f);
        channel.setDelay(0, end, true);
    }

    /// <summary>The fade points' own gain at a clock (1 without any): a sound faded out while it still fades in must not jump.</summary>
    private static float FadeLevel(Channel channel, ulong clock)
    {
        uint count = 0;
        if (channel.getFadePoints(ref count, null!, null!) != RESULT.OK || count == 0)
            return 1;
        var clocks = new ulong[count];
        var levels = new float[count];
        if (channel.getFadePoints(ref count, clocks, levels) != RESULT.OK)
            return 1;
        int next = Array.FindIndex(clocks, c => c > clock);
        return next < 0 ? levels[^1] : next == 0 ? levels[0]
            : levels[next - 1] + (levels[next] - levels[next - 1]) * ((clock - clocks[next - 1]) / (float)(clocks[next] - clocks[next - 1]));
    }

    public static void Stop(ref Channel channel)
    {
        if (channel.hasHandle())
            channel.stop();
        channel = default;
    }

    private static bool Open()
    {
        if (_core.hasHandle())
            return true;
        // The game keeps its FMOD Studio system on an internal singleton; reflection only reads it.
        var type = typeof(AudioEngineComponent).Assembly.GetType("Keen.VRage.Audio.AudioManager", true)!;
        var manager = type.BaseType!.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static)!.GetValue(null);
        var studio = (FMOD.Studio.System)type.GetField("_system", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(manager)!;
        if (!studio.isValid() || studio.getCoreSystem(out var core) != RESULT.OK)
            return false;
        _studio = studio;
        _core = core;
        return true;
    }

    private Sound? Load(string name)
    {
        if (_sounds.TryGetValue(name, out var cached))
            return cached;
        string file = Path.Combine(folder, name + ".wav");
        var mode = MODE.CREATESAMPLE | (spatial ? MODE._3D | MODE._3D_INVERSETAPEREDROLLOFF : MODE._2D) | (name.EndsWith("_loop", StringComparison.Ordinal) ? MODE.LOOP_NORMAL : MODE.LOOP_OFF);
        if (!_core.hasHandle() || !File.Exists(file) || _core.createSound(file, mode, out var sound) != RESULT.OK)
        {
            Log.Write($"Sound file missing or unreadable, skipped: {file}");
            return _sounds[name] = null;
        }
        return _sounds[name] = sound;
    }
}
