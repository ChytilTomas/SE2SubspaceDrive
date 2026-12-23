using System.Collections.Concurrent;
using System.Diagnostics;
using Application = Avalonia.Application;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Keen.Game2.Simulation.Utils;
using Keen.VRage.Audio.EngineComponents;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.GameSystems.GameTimes;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using SE2Core;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// Undertow: client-side presentation of charging, entry, travel, exit and emergency braking. Reads warp state only.
/// Server thread publishes; the game client thread drives the lens; the UI thread drives overlay, audio and voice.
/// </summary>
internal static class WarpEffects
{
    // Level: the level presented (the shift's target; while braking, the level that dominated when braking began); Fraction:
    // speed / its level speed. A level change in travel blends From -> Level by Mix (actual speed progress), with a Dip halfway.
    // Target: the selected level (the shift cue follows it at once).
    private sealed record Sample(long Run, Session Client, Vector3D Direction, double Speed, double Distance,
        double Elapsed, bool Braking, int Level, float Fraction, bool Emergency, WarpSettings Settings,
        int Target, int From, float FromFraction, float Mix, float Dip, bool Down)
    {
        public bool Shifting => From != Level && !Braking;
        public int Shown => Shifting && Mix < 0.5f ? From : Level;
    }
    private sealed record Charge(long Run, Session? Client, long Start, int Level, WarpSettings Settings, Vector3D Direction);
    private sealed record FieldTarget(long Run, Entity? Cockpit, BoundingBox Box);
    // ExitStamp: clock origin of a normal exit's visual sequence (the exit sound's start); ExitEnd: te of the physical stop.
    private sealed record Ending(UndertowEnd Kind, long At, int Level, bool Emergency, WarpSettings Settings,
        long ExitStamp = 0, double ExitEnd = 0);
    private sealed record View(bool Visible, bool Paused, AudioEngineComponent? Audio);

    private const double ChargeSeconds = 3, TailSeconds = 2.5;
    private static Feature _feature = null!;
    private static long _nextRun;
    private static LevelShift _shift;       // server thread: the current run's level presentation
    private static long _shiftRun;
    private static Sample? _sample;
    private static Charge? _charge;
    private static Ending? _ending;
    private static View? _view;
    private static FieldTarget? _target;
    private static long _exitRun, _exitStamp;
    private static long _engagedRun;
    private static long _engagedAt;
    private static int _queued;
    private static int _clearAll;
    private static readonly ConcurrentQueue<(VoiceLine Line, float Volume)> Voice = new();
    private static SubspaceFlow? _flow;
    private static OverlayLayer? _layer;
    private static readonly WarpAudio Audio = new();
    private static readonly WarpVoice Speaker = new();
    private static long _endedRun;
    private static bool _visualUnavailable;
    private static bool _audioUnavailable;
    private static volatile bool _audioReady;
    private static int _prepareTries;

    public static void Declare(Feature movement)
    {
        _feature = Feature.Define("Warp visual and audio effects", _ => { }, movement);
        WarpBubble.Declare(_feature);
    }

    public static long NextRun() => Interlocked.Increment(ref _nextRun);

    public static bool IsCurrentRun(long run) => Volatile.Read(ref _sample)?.Run == run || Volatile.Read(ref _charge)?.Run == run;

    private static int LevelOf(double levelSpeed) => UndertowRules.LevelOf(levelSpeed);

    private static bool Wanted(WarpSettings s) => s.VisualIntensity > 0 || s.AudioVolume > 0 || s.VoiceVolume > 0;

    // Server thread: the countdown started.
    // clientCockpit / bounds: the warp field's anchor on the client and the assembly bounds in the anchor grid's space.
    public static void Charging(long id, Session? client, WarpSettings settings, double levelSpeed, Vector3D direction,
        Entity? clientCockpit, BoundingBox bounds)
    {
        if (!_feature.On || client == null || !Wanted(settings))
            return;
        Volatile.Write(ref _ending, null);
        Volatile.Write(ref _target, new FieldTarget(id, clientCockpit, bounds));
        Volatile.Write(ref _charge, new Charge(id, client, Stopwatch.GetTimestamp(), LevelOf(levelSpeed), settings, direction));
    }

    // Server thread: every motion step from the commit on.
    public static void Publish(long id, Session? client, Vector3D direction, WarpMotion motion, WarpSettings settings,
        double levelSpeed, string? brakeReason)
    {
        if (!_feature.On || client == null || client.IsUnloading || !Wanted(settings))
            return;
        var previous = Volatile.Read(ref _sample);
        bool emergency = motion.Braking && brakeReason != null;
        int target = LevelOf(levelSpeed);
        double speed = motion.Speed;
        if (_shiftRun != id)
            (_shiftRun, _shift) = (id, LevelShift.Steady(target, levelSpeed));
        else if (motion.Braking)
            _shift = _shift.Active ? LevelShift.Steady(_shift.Shown(speed), _shift.Shown(speed) == _shift.To ? _shift.ToSpeed : _shift.FromSpeed) : _shift;
        else if (target != _shift.To)
        {
            var old = _shift;
            _shift = _shift.Retarget(target, levelSpeed, speed);
            DiagLog.Event("warp.shift", string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"from={_shift.From} to={_shift.To} speed={speed:F0} target={levelSpeed:F0} was={old.From}->{old.To}"));
        }
        _shift = _shift.Settle(speed);
        var shift = _shift;
        var sample = new Sample(id, client, direction, speed, motion.Distance, motion.Elapsed, motion.Braking,
            shift.To, (float)Math.Clamp(speed / shift.ToSpeed, 0, 1), emergency, settings,
            target, shift.From, (float)Math.Clamp(speed / shift.FromSpeed, 0, 1), shift.Progress(speed), shift.Dip(speed), shift.Down);
        Volatile.Write(ref _charge, null);
        Volatile.Write(ref _sample, sample);
        if (emergency && previous?.Run == id && !previous.Braking)
            Say(UndertowRules.BrakeLine(brakeReason!), settings);     // voice for warnings only
    }

    // Obstruction highlight (WarpBubble.ShowThreat): set by the server thread while a confirmed route obstruction causes the braking,
    // released when the run ends, dissipated over ThreatFade seconds, dropped with the session.
    private sealed record ThreatState(Session? Client, Vector3D Point, long Since, long Released);
    private static ThreatState? _threat;
    private const double ThreatFade = 2.5;

    public static void Threat(Session? client, Vector3D point)
    {
        var old = Volatile.Read(ref _threat);
        Volatile.Write(ref _threat, new ThreatState(client, point, old?.Since ?? Stopwatch.GetTimestamp(), 0));
        QueueFrame();
    }

    // Client thread, every frame: draws and expires the highlight; any failure only loses the highlight.
    private static void UpdateThreat(Session client)
    {
        var threat = Volatile.Read(ref _threat);
        if (threat == null)
        {
            if (WarpBubble.ThreatActive)
                WarpBubble.ReleaseThreat();
            return;
        }
        double released = threat.Released == 0 ? 0 : Stopwatch.GetElapsedTime(threat.Released).TotalSeconds;
        if (!ReferenceEquals(threat.Client, client) || client.IsUnloading || released > ThreatFade)
        {
            Interlocked.CompareExchange(ref _threat, null, threat);
            WarpBubble.ReleaseThreat();
            return;
        }
        float fade = released <= 0 ? 1 : 1 - (float)(released / ThreatFade);
        WarpBubble.ShowThreat(threat.Point, Stopwatch.GetElapsedTime(threat.Since).TotalSeconds, fade * fade * (3 - 2 * fade));
    }

    // Server thread: the run finished (cancelled before the breach, or exited after it).
    public static void End(string reason)
    {
        if (Volatile.Read(ref _threat) is { Released: 0 } threat)
            Volatile.Write(ref _threat, threat with { Released = Stopwatch.GetTimestamp() });
        var sample = Interlocked.Exchange(ref _sample, null);
        var charge = Interlocked.Exchange(ref _charge, null);
        if ((sample?.Settings ?? charge?.Settings) is not { } settings)
            return;
        bool obstacle = UndertowRules.IsObstacle(reason);
        var kind = UndertowRules.EndKind(sample != null, sample?.Braking == true, reason);
        if (sample == null && reason.Contains("insufficient subspace charge", StringComparison.Ordinal))
            Say(VoiceLine.Insufficient, settings);
        else if (kind == UndertowEnd.HardStop && obstacle)
            Say(VoiceLine.Obstacle, settings);
        long now = Stopwatch.GetTimestamp();
        bool exit = kind == UndertowEnd.Exit && sample?.Emergency != true && _exitRun == sample?.Run;
        long stamp = exit ? ExitStamp() : 0;
        Volatile.Write(ref _ending, new Ending(kind, now, sample?.Level ?? charge!.Level,
            sample?.Emergency == true || kind == UndertowEnd.HardStop, settings, stamp,
            exit ? Stopwatch.GetElapsedTime(stamp, now).TotalSeconds : 0));
        QueueFrame();
    }

    // Any thread: an important event outside a run (an activation refused for charge).
    public static void Say(VoiceLine line, WarpSettings settings)
    {
        if (_feature.On && settings.VoiceVolume > 0)
        {
            Voice.Enqueue((line, settings.VoiceVolume));
            QueueFrame();
        }
    }

    /// <summary>Immediate stop and restore: world unload, plugin stop, session change.</summary>
    public static void Clear()
    {
        Volatile.Write(ref _sample, null);
        Volatile.Write(ref _charge, null);
        Volatile.Write(ref _ending, null);
        Volatile.Write(ref _threat, null);
        Interlocked.Exchange(ref _clearAll, 1);
        QueueFrame();
    }

    // Game client thread, every frame.
    public static void UpdateClient(Session client, bool visible)
    {
        CheckSession(client);
        UpdateThreat(client);
        if (!_audioReady)
            QueueFrame();       // lock the game buses early, so the first charge already plays through them
        var sample = Volatile.Read(ref _sample);
        var charge = Volatile.Read(ref _charge);
        var ending = Volatile.Read(ref _ending);
        if (sample?.Client != client && charge?.Client != client && ending == null && !SubspaceLens.Active && !WarpBubble.Active)
            return;

        _feature.Run(() =>
        {
            bool paused = client.Get<IGameTime>().DeltaTime <= TimeSpan.Zero;
            var settings = sample?.Settings ?? charge?.Settings ?? ending?.Settings;
            float intensity = settings?.VisualIntensity ?? 0;
            bool field = UpdateField(sample, charge, ending, intensity);
            WarpCamera.Frame(client, field ? _lastLook : null, paused);
            if (sample != null)
                SubspaceLens.Update(!paused && !field, sample.Shown, sample.Emergency, 0, paused ? 0.4 : 0.85, intensity);
            else if (charge != null)
                SubspaceLens.Update(false, charge.Level, false, ChargeProgress(charge), 0.85, intensity);
            else
                SubspaceLens.Update(false, ending?.Level ?? 0, ending?.Emergency == true, 0,
                    ending?.Kind == UndertowEnd.HardStop ? 0.3 : 0.8, intensity);

            if (ending != null && Stopwatch.GetElapsedTime(ending.At).TotalSeconds >
                (ending.ExitStamp != 0 && !ending.Emergency
                    ? WarpBubble.ExitLength(WarpAudio.ExitImpact, ending.ExitEnd) - ending.ExitEnd + 0.3     // what is left of the sequence
                    : TailSeconds))
                Interlocked.CompareExchange(ref _ending, null, ending);
            var audio = settings?.AudioVolume > 0 || settings?.VoiceVolume > 0
                ? Singleton<VRageCore>.Instance.Engine.Get<AudioEngineComponent>()
                : null;
            Volatile.Write(ref _view, new View(visible, paused, audio));
            QueueFrame();
        });
    }

    // Client thread: the native warp field (WarpBubble). True while it carries the travel visuals: the colour-ramp lens and
    // the overlay streaks then stay off (the field must not read as a screen filter or camera-relative lines).
    private static bool UpdateField(Sample? sample, Charge? charge, Ending? ending, float intensity)
    {
        var target = Volatile.Read(ref _target);
        if (intensity <= 0 || !WarpBubble.Available)
        {
            WarpBubble.Release();
            return false;
        }
        if (sample != null && target?.Run == sample.Run)
        {
            _chargeEnergy = _chargeRelease = 0;
            if (_engagedRun != sample.Run)
            {
                _engagedRun = sample.Run;
                _engagedAt = Stopwatch.GetTimestamp();
            }
            WarpBubble.Look? look;
            if (sample.Braking && !sample.Emergency)
            {
                // Normal exit: its own timeline, on the exit sound's clock; it carries on after the run has ended.
                if (_exitRun != sample.Run)
                {
                    _exitRun = sample.Run;
                    _exitStamp = Stopwatch.GetTimestamp();
                }
                look = WarpBubble.Exit(sample.Level, Stopwatch.GetElapsedTime(ExitStamp()).TotalSeconds, WarpAudio.ExitImpact, null);
            }
            else if (sample.Shifting && !sample.Emergency)
                look = WarpBubble.Shift(sample.From, sample.Level, Stopwatch.GetElapsedTime(_engagedAt).TotalSeconds, sample.FromFraction,
                    sample.Fraction, sample.Mix, sample.Dip, sample.Down, WarpBubble.DepthOf(sample.Speed));
            else
                look = WarpBubble.Travel(sample.Level, Stopwatch.GetElapsedTime(_engagedAt).TotalSeconds, sample.Fraction,
                    sample.Braking, sample.Emergency, WarpBubble.DepthOf(sample.Speed));
            _lastLook = look == null ? null : Scaled(look.Value, intensity);
            WarpBubble.Show(sample.Run, target.Cockpit, target.Box, sample.Direction, _lastLook);
        }
        else if (charge != null && target?.Run == charge.Run)
        {
            // Activated again while a cancel was still dissipating: the new charge carries on from what is still shown (its
            // energy and outward drift fade over CarrySeconds under the new build), so nothing resets or pops.
            if (_chargeStart != charge.Start)
                (_chargeStart, _carry, _carryRelease) = (charge.Start, _chargeRelease > 0 ? _chargeEnergy : 0, _chargeRelease);
            float fade = 1 - (float)Math.Clamp(Stopwatch.GetElapsedTime(charge.Start).TotalSeconds / WarpBubble.CarrySeconds, 0, 1);
            fade *= fade * (3 - 2 * fade);
            double progress = ChargeProgress(charge);
            var look = WarpBubble.Charging(charge.Level, progress, _carry * fade, _carryRelease * fade);
            (_chargeEnergy, _chargeRelease) = (Math.Max(look.Charge, 0), 0);
            (_chargePulse, _chargePalette) = (WarpBubble.ChargePulse(progress), WarpBubble.ChargePalette(progress));
            WarpBubble.Show(charge.Run, target.Cockpit, target.Box, charge.Direction, _lastLook = Scaled(look, intensity));
        }
        else if (ending != null)
        {
            // A cancelled charge dissipates from the energy it had reached (cancellation itself is immediate; only this lingers).
            if (_cancelOf != ending)
                (_cancelOf, _cancelFrom, _cancelPulse, _cancelPalette) =
                    (ending, ending.Kind == UndertowEnd.Cancel ? _chargeEnergy : 0, _chargePulse, _chargePalette);
            double since = Stopwatch.GetElapsedTime(ending.At).TotalSeconds;
            var end = _cancelFrom > 0.001f
                ? WarpBubble.Dissipating(ending.Level, _cancelFrom, since, _cancelPulse, _cancelPalette)
                : ending.ExitStamp != 0 && !ending.Emergency
                ? WarpBubble.Exit(ending.Level, Stopwatch.GetElapsedTime(ending.ExitStamp).TotalSeconds, WarpAudio.ExitImpact, ending.ExitEnd)
                : WarpBubble.Ending(ending.Kind, ending.Level, ending.Emergency, since);
            float released = (float)Math.Clamp(since / WarpBubble.CancelSeconds, 0, 1);
            (_chargeEnergy, _chargeRelease) = end is { Charge: >= 0 } dissipating
                ? (dissipating.Charge, released * released * (3 - 2 * released)) : (0, 0);
            _lastLook = end is { } look ? Scaled(look, intensity) : null;
            WarpBubble.Hold(_lastLook);
        }
        else
        {
            _chargeEnergy = _chargeRelease = 0;
            WarpBubble.Release();
        }
        return WarpBubble.Active;
    }

    // The exit sound's start is the sequence's clock origin (what is heard is what the visuals follow); until it has started
    // (audio off or not yet loaded) the moment braking was seen stands in.
    private static long ExitStamp()
    {
        long audio = Audio.ExitStartedAt;
        return audio >= _exitStamp && audio - _exitStamp < Stopwatch.Frequency * 6 / 10 ? audio : _exitStamp;
    }

    private static WarpBubble.Look? _lastLook;    // this frame's field look (client thread): the camera effects follow it
    // Client thread: the charge energy (and dissipation) last shown, so a cancel starts from it and a restart carries it on.
    private static float _chargeEnergy, _chargeRelease, _carry, _carryRelease, _cancelFrom;
    private static float _chargePulse, _chargePalette, _cancelPulse, _cancelPalette;    // the swell and colour a cancel eases out from
    private static long _chargeStart;
    private static Ending? _cancelOf;

    private static WarpBubble.Look Scaled(WarpBubble.Look look, float intensity) =>
        look with { Glow = look.Glow * Math.Min(1, intensity), Light = look.Light * intensity, Lens = look.Lens * Math.Min(1, intensity) };

    // Engine pump and client frames: a vanished or unloading client session ends everything at once.
    public static void CheckSession(Session? client)
    {
        if (client == null || client.IsUnloading)
        {
            WarpCamera.Forget();
            WarpBubble.Release();
            WarpBubble.ReleaseThreat();
        }
        var sample = Volatile.Read(ref _sample);
        var charge = Volatile.Read(ref _charge);
        if (sample != null && (!ReferenceEquals(sample.Client, client) || sample.Client.IsUnloading) ||
            charge != null && (!ReferenceEquals(charge.Client, client) || charge.Client?.IsUnloading == true))
            Clear();
        if ((client == null || client.IsUnloading || Volatile.Read(ref _clearAll) == 1) && SubspaceLens.Active)
            SubspaceLens.Restore();
    }

    private static double ChargeProgress(Charge charge) =>
        Math.Clamp(Stopwatch.GetElapsedTime(charge.Start).TotalSeconds / ChargeSeconds, 0, 1);

    private static void QueueFrame()
    {
        if (Interlocked.Exchange(ref _queued, 1) == 0)
            Dispatcher.UIThread.Post(UpdatePresentation);
    }

    // UI thread.
    private static void UpdatePresentation()
    {
        Interlocked.Exchange(ref _queued, 0);
        if (Interlocked.Exchange(ref _clearAll, 0) == 1)
        {
            Audio.Clear();
            Speaker.Stop();
            RemoveFlow();
            while (Voice.TryDequeue(out _)) { }
            Volatile.Write(ref _view, null);
        }
        var sample = Volatile.Read(ref _sample);
        var charge = Volatile.Read(ref _charge);
        var ending = Volatile.Read(ref _ending);
        var view = Volatile.Read(ref _view);
        // Audio follows the game clock only, like the voice: a terminal or inventory (cursor shown) keeps the warp sound going.
        bool paused = view == null || view.Paused;

        if (!_audioReady)
        {
            try
            {
                // A bus that never appears falls back to the master group after ~10 s of client frames.
                _audioReady = Audio.Prepare() & Speaker.Prepare() || ++_prepareTries > 600;
            }
            catch (Exception ex)
            {
                _audioReady = true;
                Log.Write($"Warp audio buses unavailable: {ex.Message}");
            }
        }
        while (Voice.TryDequeue(out var line))
            Speaker.Say(line.Line, line.Volume, view?.Paused == true);
        Speaker.Pause(view?.Paused == true);

        if (!_visualUnavailable)
        {
            try
            {
                if (WarpBubble.Active)
                    _flow?.Hide();     // the native field carries the visuals; the overlay is the fallback without it
                else if (sample != null && sample.Client == Sessions.Client && view?.Visible == true)
                    ShowFlow(sample.Run, sample.Direction, sample.Distance * 0.00016 + sample.Elapsed * 0.45, sample.Speed,
                        Strength(sample), view.Paused, sample.Shown, sample.Emergency, -1);
                else if (charge != null && view?.Visible == true)
                    ShowFlow(charge.Run, default, 0, 0, charge.Settings.VisualIntensity, view.Paused, charge.Level, false,
                        ChargeProgress(charge));
                else
                    _flow?.Hide();
            }
            catch (Exception ex)
            {
                _visualUnavailable = true;
                RemoveFlow();
                Log.Write($"Subspace flow disabled: {ex.Message}");
            }
        }

        if (_audioUnavailable || view?.Audio is not { IsLoaded: true })
            return;
        try
        {
            if (ending != null && ending.At != _endedRun)
            {
                _endedRun = ending.At;
                Audio.End(ending.Kind, ending.Settings.AudioVolume);
            }
            var settings = sample?.Settings ?? charge?.Settings ?? ending?.Settings;
            if (settings == null || settings.Value.AudioVolume <= 0)
            {
                Audio.Clear();
                return;
            }
            Audio.Update(sample != null
                ? new UndertowFrame(sample.Run, -1, sample.Fraction, sample.Level, sample.Braking, sample.Emergency, paused,
                    settings.Value.AudioVolume, sample.Target, sample.Shifting ? sample.From : sample.Level, sample.FromFraction,
                    sample.Shifting ? sample.Mix : 1, sample.Shifting ? (sample.Down ? -sample.Dip : sample.Dip) : 0)
                : new UndertowFrame(0, charge != null ? ChargeProgress(charge) : -1, 0, 0, false, false, paused,
                    settings.Value.AudioVolume, 0, 0, 0, 1, 0));
        }
        catch (Exception ex)
        {
            _audioUnavailable = true;
            Audio.Clear();
            Log.Write($"Warp audio disabled: {ex.Message}");
        }
    }

    // Warp I reads subtle, III intense: square-root rise with speed, scaled by level.
    private static float Strength(Sample sample)
    {
        float k = sample.Shifting ? sample.Mix : 1;
        float fraction = sample.FromFraction + (sample.Fraction - sample.FromFraction) * k, level = sample.From + (sample.Level - sample.From) * k;
        return MathF.Sqrt(k >= 1 ? sample.Fraction : fraction) * (0.75f + 0.125f * (k >= 1 ? sample.Level : level)) *
            (1 - 0.3f * (sample.Shifting ? sample.Dip : 0)) * sample.Settings.VisualIntensity;
    }

    private static void ShowFlow(long run, Vector3D direction, double phase, double speed, float strength, bool paused,
        int level, bool emergency, double charge)
    {
        if (strength <= 0.005f)
        {
            _flow?.Hide();
            return;
        }
        var window = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        var layer = window != null ? OverlayLayer.GetOverlayLayer(window) : null;
        if (layer == null)
            return;
        if (!ReferenceEquals(layer, _layer))
        {
            RemoveFlow();
            _flow ??= new SubspaceFlow { IsHitTestVisible = false, ClipToBounds = true };
            Canvas.SetLeft(_flow, 0);
            Canvas.SetTop(_flow, 0);
            layer.Children.Add(_flow);
            _layer = layer;
        }
        _flow!.Width = window!.ClientSize.Width;
        _flow.Height = window.ClientSize.Height;
        _flow.Show(window, run, direction, phase, speed, strength, paused, level, emergency, charge);
    }

    private static void RemoveFlow()
    {
        if (_flow != null)
        {
            _flow.Hide();
            _layer?.Children.Remove(_flow);
        }
        _layer = null;
    }
}
