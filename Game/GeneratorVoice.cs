using FMOD;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// The FMOD side of one generator: a loop channel and a start-up or shut-down channel that follow its <see cref="GeneratorSequence"/>.
/// A loop is started once and then only driven by volume and pitch. Everything that starts part-way fades in, everything replaced fades out.
/// </summary>
internal sealed class GeneratorVoice(GeneratorAudioModel.Profile profile, float pitch)
{
    public readonly GeneratorSequence Sequence = new(profile);
    private readonly string _name = "generator_" + profile.Name;
    private Channel _loop, _shot;
    private GeneratorShot _kind;

    public bool Playing => FmodSounds.Playing(_loop) || FmodSounds.Playing(_shot);

    public static IEnumerable<string> Files(GeneratorAudioModel.Profile profile) =>
        new[] { "_startup", "_loop", "_shutdown" }.Select(part => "generator_" + profile.Name + part);

    /// <summary>One frame. <paramref name="position"/> is relative to the listener. Returns the transition whose sound was started now.</summary>
    public GeneratorShot Drive(FmodSounds files, float gain, VECTOR position, bool paused)
    {
        var s = Sequence;
        var started = GeneratorShot.None;
        if (_kind != s.Shot)
        {
            FmodSounds.FadeOut(_shot, (float)s.FadeSeconds);
            (_shot, _kind) = (default, s.Shot);
        }
        if (s.Shot != GeneratorShot.None && !FmodSounds.Playing(_shot) && s.ShotSeconds - s.ShotAt > 0.5)
        {
            bool startup = s.Shot == GeneratorShot.Startup;
            double at = s.ShotAt < 0.1 ? 0 : s.ShotAt;      // a frame late is still the beginning: the file's own first ramp
            _shot = files.PlaySpatial(_name + (startup ? "_startup" : "_shutdown"), gain * (float)s.ShotGain, pitch, position,
                profile.MinDistance, profile.MaxDistance, at);
            var with = default(Channel);
            if (startup)
            {
                // The loop runs along silently from the start, in phase with the file it takes over from.
                FmodSounds.FadeOut(_loop, 0.3f);
                with = _loop = files.PlaySpatial(_name + "_loop", gain * (float)s.LoopGain, pitch, position, profile.MinDistance, profile.MaxDistance,
                    profile.LoopAt(at));
            }
            FmodSounds.Start(_shot, with, at > 0 ? 0.5f : 0);
            started = _shot.hasHandle() ? s.Shot : GeneratorShot.None;
        }
        else if (s.Shot == GeneratorShot.Startup && !paused)
            s.Heard(FmodSounds.Seconds(_shot));
        _shot.setVolume(gain * (float)s.ShotGain);

        if (s.LoopGain <= 0 && s.Shot != GeneratorShot.Startup)
        {
            FmodSounds.FadeOut(_loop, 0.05f);      // down with the machine; the last step to nothing without a tick
            _loop = default;
        }
        else if (!FmodSounds.Playing(_loop))
        {
            // Joined while running (or brought back): somewhere in the loop, faded in.
            _loop = files.PlaySpatial(_name + "_loop", gain * (float)s.LoopGain, pitch, position, profile.MinDistance, profile.MaxDistance,
                Random.Shared.NextDouble() * profile.LoopSeconds);
            FmodSounds.Start(_loop, default, 0.5f);
        }
        _loop.setVolume(gain * (float)s.LoopGain);
        _loop.setPitch(pitch * (float)s.LoopPitch);

        foreach (var channel in (ReadOnlySpan<Channel>)[_loop, _shot])
        {
            if (!channel.hasHandle())
                continue;
            FmodSounds.Move(channel, position);
            channel.setPaused(paused);
        }
        return started;
    }

    /// <summary>Silent within <paramref name="fade"/> seconds (0: now). The sequence goes on; driven again, the sounds come back where it is.</summary>
    public void Silence(float fade)
    {
        if (fade > 0)
        {
            FmodSounds.FadeOut(_loop, fade);
            FmodSounds.FadeOut(_shot, fade);
        }
        else
        {
            FmodSounds.Stop(ref _loop);
            FmodSounds.Stop(ref _shot);
        }
        _loop = _shot = default;
    }
}
