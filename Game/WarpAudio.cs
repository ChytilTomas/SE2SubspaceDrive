using System.Diagnostics;
using FMOD;

namespace SE2SubspaceDrive.Game;

/// <summary>What the presentation wants to hear this frame; built by <see cref="WarpEffects"/>.</summary>
// Target: the selected level (the shift cue); From/FromSpeed/Mix: a level change blends the hums From -> Level by the actual
// speed's progress; Shift: -1..1, pitch glide halfway through it (down: winds down, up: lifts).
internal readonly record struct UndertowFrame(long Run, double Charge, float Speed, int Level, bool Braking, bool Emergency,
    bool Paused, float Volume, int Target, int From, float FromSpeed, float Mix, float Shift);

// Undertow sound design (audio/*.wav beside the DLL, made by tools/make-audio.py) on the game's SFX bus.
// Client presentation thread only. Gains match the approved preview mix.
internal sealed class WarpAudio
{
    private sealed class Loop(string name)
    {
        public readonly string Name = name;
        public Channel Channel;
        public float Volume;
    }

    private readonly FmodSounds _files = new(PluginFiles.Get("audio"), "bus:/SFX");
    private readonly Loop[] _hums = [new("hum_warp1_loop"), new("hum_warp2_loop"), new("hum_warp3_loop")];
    private readonly Loop _hold = new("charge_hold_loop");
    private readonly List<Channel> _shots = [];
    private readonly List<Channel> _spool = [];     // countdown pieces, faded out together on cancel
    private readonly float[] _humTarget = new float[3];
    private Channel _build;
    private long _run;
    private int _tick = -1;
    private int _level = -1;
    private bool _braking, _emergencyPlayed, _tail;
    private float _bend = 1, _fade = 0.3f;
    private long _last = Stopwatch.GetTimestamp();
    private long _exitStartedAt;

    /// <summary>Stopwatch stamp of the latest normal-exit sound start (0: none); the visual exit sequence takes its clock from it.</summary>
    public long ExitStartedAt => Volatile.Read(ref _exitStartedAt);

    private static double? _exitImpact;

    /// <summary>Seconds into the exit sound where its first bass impact lands, read from the audio file (design value if unreadable).</summary>
    public static double ExitImpact => _exitImpact ??= WavOnsets.FirstBassImpact(Path.Combine(PluginFiles.Get("audio"), "exit.wav"), 2.35);

    public bool Prepare() => _files.Prepare();

    public void Update(UndertowFrame f)
    {
        float dt = (float)Math.Min(0.1, Stopwatch.GetElapsedTime(_last).TotalSeconds);
        _last = Stopwatch.GetTimestamp();
        float v = f.Volume, hold = 0, glide = 1;
        Array.Clear(_humTarget);

        if (f.Charge >= 0)
        {
            if (_tick < 0)
            {
                Shot("startup", 0.75f * v, f.Paused);
                _build = _files.Play("charge_buildup", 0.45f * v, f.Paused);    // under the spool
                _tail = false;
            }
            int tick = Math.Min(2, (int)(f.Charge * 3));
            if (tick != _tick)
            {
                _tick = tick;
                // 3, 2, 1: pieces of one spool-up that crossfade over 0.15 s, so they join on the ticks
                var piece = _files.Play($"count_{3 - tick}", v, f.Paused);
                if (piece.hasHandle())
                {
                    _shots.Add(piece);
                    _spool.Add(piece);
                }
            }
            if (f.Charge >= 1 && !FmodSounds.Playing(_build))
                hold = 0.65f * v;                                  // countdown done, route still clearing
            _fade = 0.15f;
        }
        else if (f.Run != 0)
        {
            if (f.Run != _run)
            {
                _run = f.Run;
                FmodSounds.Stop(ref _build);
                Shot("engage", v, f.Paused);
                _level = f.Target;
                _braking = _emergencyPlayed = _tail = false;
                _bend = 1;
                Volatile.Write(ref _exitStartedAt, 0);
            }
            else if (f.Target != _level)
            {
                _level = f.Target;
                Shot("level_shift", 0.7f * v, f.Paused);
            }
            if (f.Braking && !_braking)
            {
                Shot(f.Emergency ? "emergency" : "exit", v, f.Paused);
                if (!f.Emergency)
                    Volatile.Write(ref _exitStartedAt, Stopwatch.GetTimestamp());
                _emergencyPlayed = f.Emergency;
            }
            _braking = f.Braking;
            if (f.Emergency && f.Braking)
                _bend = Math.Max(0.7f, _bend - dt * 0.15f);       // emergency: the drone winds down
            _humTarget[Math.Clamp(f.Level, 0, 2)] += v * (0.35f + 0.65f * f.Speed) * f.Mix;
            _humTarget[Math.Clamp(f.From, 0, 2)] += v * (0.35f + 0.65f * f.FromSpeed) * (1 - f.Mix);
            glide = 1 + (f.Shift < 0 ? 0.07f : 0.04f) * f.Shift;
            _fade = f.Braking ? 0.7f : 0.4f;
            _tick = -1;
        }
        else
            _tick = -1;     // tail: everything fades with the end's time constant

        Drive(_hold, hold, 1, dt, f.Paused);
        for (int i = 0; i < _hums.Length; i++)
            Drive(_hums[i], _humTarget[i], _bend * glide, dt, f.Paused);
        _shots.RemoveAll(c => !FmodSounds.Playing(c));
        _spool.RemoveAll(c => !FmodSounds.Playing(c));
        foreach (var shot in _shots)
            shot.setPaused(f.Paused);
        if (_build.hasHandle())
            _build.setPaused(f.Paused);
    }

    /// <summary>Starts the tail. Cancel: the dissolve takes over the build. Hard stop: the emergency sound, a fast cut.</summary>
    public void End(UndertowEnd end, float volume)
    {
        if (_tail)
            return;
        _tail = true;
        bool charging = _tick >= 0 || FmodSounds.Playing(_build) || _hold.Volume > 0.002f;
        FmodSounds.Stop(ref _build);
        if (end == UndertowEnd.Cancel)
            foreach (var piece in _spool)
                FmodSounds.FadeOut(piece, 0.08f);     // the spool must not keep rising under the dissolve
        _spool.Clear();
        _hold.Volume = 0;
        FmodSounds.Stop(ref _hold.Channel);
        if (end == UndertowEnd.Cancel && charging)
            Shot("cancel", 0.9f * volume, false);
        else if (end == UndertowEnd.HardStop && !_emergencyPlayed)
            Shot("emergency", volume, false);
        _fade = end == UndertowEnd.HardStop ? 0.08f : end == UndertowEnd.Cancel ? 0.15f : 0.7f;
        _run = 0;
        _tick = -1;
        _braking = _emergencyPlayed = false;
    }

    public void Clear()
    {
        foreach (var loop in _hums.Append(_hold))
        {
            FmodSounds.Stop(ref loop.Channel);
            loop.Volume = 0;
        }
        foreach (var shot in _shots)
        {
            var copy = shot;
            FmodSounds.Stop(ref copy);
        }
        _shots.Clear();
        _spool.Clear();
        FmodSounds.Stop(ref _build);
        _run = 0;
        _tick = _level = -1;
        _braking = _emergencyPlayed = _tail = false;
        _bend = 1;
    }

    private void Shot(string name, float volume, bool paused)
    {
        var channel = _files.Play(name, volume, paused);
        if (channel.hasHandle())
            _shots.Add(channel);
    }

    private void Drive(Loop loop, float target, float pitch, float dt, bool paused)
    {
        loop.Volume += (target - loop.Volume) * (1 - MathF.Exp(-dt / _fade));
        if (target <= 0 && loop.Volume < 0.002f)
        {
            FmodSounds.Stop(ref loop.Channel);
            loop.Volume = 0;
            return;
        }
        if (!FmodSounds.Playing(loop.Channel))
            loop.Channel = _files.Play(loop.Name, 0, paused, pitch);
        loop.Channel.setVolume(loop.Volume);
        loop.Channel.setPitch(pitch);
        loop.Channel.setPaused(paused);
    }
}

/// <summary>Finds bass impacts in a PCM wav: the low-passed (120 Hz) loudness jumps by a large factor within 10 ms.</summary>
internal static class WavOnsets
{
    public static double FirstBassImpact(string path, double fallback)
    {
        try
        {
            var b = File.ReadAllBytes(path);
            int channels = 2, rate = 48000, bits = 16, dataAt = -1, dataLength = 0;
            for (int p = 12; p + 8 <= b.Length;)
            {
                int length = BitConverter.ToInt32(b, p + 4);
                if (b[p] == 'f' && b[p + 1] == 'm' && b[p + 2] == 't')
                {
                    channels = BitConverter.ToInt16(b, p + 10);
                    rate = BitConverter.ToInt32(b, p + 12);
                    bits = BitConverter.ToInt16(b, p + 22);
                }
                else if (b[p] == 'd' && b[p + 1] == 'a' && b[p + 2] == 't' && b[p + 3] == 'a')
                {
                    dataAt = p + 8;
                    dataLength = Math.Min(length, b.Length - dataAt);
                    break;
                }
                p += 8 + length + (length & 1);
            }
            if (dataAt < 0 || bits != 16 || channels < 1)
                return fallback;
            int frames = dataLength / (2 * channels), window = Math.Max(1, rate / 100);
            float k = 1 - MathF.Exp(-2 * MathF.PI * 120 / rate), y = 0;
            var env = new float[frames / window];
            for (int w = 0; w < env.Length; w++)
            {
                double sum = 0;
                for (int i = w * window; i < (w + 1) * window; i++)
                {
                    float x = 0;
                    for (int c = 0; c < channels; c++)
                        x += BitConverter.ToInt16(b, dataAt + 2 * (i * channels + c)) / 32768f;
                    y += k * (x / channels - y);
                    sum += y * y;
                }
                env[w] = (float)Math.Sqrt(sum / window);
            }
            float max = env.Length > 0 ? env.Max() : 0;
            for (int w = 10; w < env.Length; w++)
            {
                if (env[w] < 0.25f * max)
                    continue;
                float before = 0;
                for (int i = w - 10; i < w; i++)
                    before += env[i] / 10;
                if (before < 0.3f * env[w])
                    return w * 0.01;
            }
        }
        catch (Exception)
        {
        }
        return fallback;
    }
}
