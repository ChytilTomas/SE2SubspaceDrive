using System.Diagnostics;
using FMOD;
using SE2Core;

namespace SE2SubspaceDrive.Game;

// Warning lines only (voice/<name>.wav beside the DLL) on the game's VoiceLines bus. Client presentation thread only.
internal sealed class WarpVoice
{
    private readonly FmodSounds _files = new(PluginFiles.Get("voice"), "bus:/VoiceLines");
    private readonly Dictionary<VoiceLine, long> _last = [];
    private Channel _channel;
    private bool _failed;

    public bool Prepare() => _files.Prepare();

    public void Say(VoiceLine line, float volume, bool paused) => Guard(() =>
    {
        double since = _last.TryGetValue(line, out long at) ? Stopwatch.GetElapsedTime(at).TotalSeconds : double.MaxValue;
        if (volume <= 0 || !UndertowRules.Allowed(since, FmodSounds.Playing(_channel)))
            return;
        _channel = _files.Play(line.ToString().ToLowerInvariant(), volume, paused);
        _last[line] = Stopwatch.GetTimestamp();
    });

    public void Pause(bool paused)
    {
        if (_channel.hasHandle())
            _channel.setPaused(paused);
    }

    public void Stop() => FmodSounds.Stop(ref _channel);

    private void Guard(Action action)
    {
        if (_failed)
            return;
        try
        {
            action();
        }
        catch (Exception ex)
        {
            _failed = true;
            Log.Write($"Warp voice disabled: {ex.Message}");
        }
    }
}
