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
        if (!_locked && Open() && _studio.getBus(bus, out _bus) == RESULT.OK && _bus.lockChannelGroup() == RESULT.OK)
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
    /// A positioned sound. <paramref name="position"/> is relative to the listener, in the game's own convention (what the game gives its
    /// native events). Plays only through the locked game bus: without it there is no sound, so the volume sliders always apply.
    /// <paramref name="startFraction"/> starts a loop part-way in, so loops of several blocks do not phase against each other.
    /// </summary>
    public Channel PlaySpatial(string name, float volume, float pitch, VECTOR position, float min, float max, float startFraction = 0)
    {
        if (!Prepare() || Load(name) is not { } sound || _bus.getChannelGroup(out var group) != RESULT.OK)
            return default;
        if (_core.playSound(sound, group, true, out var channel) != RESULT.OK)
            return default;
        Move(channel, position);
        channel.set3DMinMaxDistance(min, max);
        channel.setVolume(volume);
        channel.setPitch(pitch);
        if (startFraction > 0 && sound.getLength(out uint length, TIMEUNIT.PCM) == RESULT.OK)
            channel.setPosition((uint)(length * Math.Clamp(startFraction, 0, 0.99f)), TIMEUNIT.PCM);
        channel.setPaused(false);
        return channel;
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
        channel.addFadePoint(now, 1f);
        channel.addFadePoint(end, 0f);
        channel.setDelay(0, end, true);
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
