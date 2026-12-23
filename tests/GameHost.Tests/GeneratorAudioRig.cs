// Generator sounds, end to end without a game: the plugin's own GeneratorVoice/FmodSounds code plays the shipped audio\generator_*.wav through the
// game's FMOD libraries, its master bank and bus:/SFX, rendered faster than real time and measured. Needs no audio device.
using System.Reflection;
using System.Runtime.InteropServices;
using FMOD;

static class GeneratorAudioRig
{
    const BindingFlags B = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    const int Rate = 48000, Block = 1024;
    const double Dt = Block / (double)Rate;

    static Assembly _asm;
    static FMOD.Studio.System _studio;
    static FMOD.System _core;
    static object _files;
    static readonly List<float> Out = [];

    static object Model(string field) => _asm.GetType("SE2SubspaceDrive.GeneratorAudioModel").GetField(field, B).GetValue(null);
    static readonly DSP_READ_CALLBACK Tap = (ref DSP_STATE state, IntPtr input, IntPtr output, uint length, int inChannels, ref int outChannels) =>
    {
        var data = new float[length * inChannels];
        Marshal.Copy(input, data, 0, data.Length);
        Marshal.Copy(data, 0, output, data.Length);
        for (int i = 0; i < length; i++)
        {
            float sum = 0;
            for (int c = 0; c < inChannels; c++) sum += data[i * inChannels + c];
            Out.Add(sum);
        }
        return RESULT.OK;
    };

    sealed class Voice
    {
        readonly object _voice, _sequence;
        readonly MethodInfo _step, _drive, _silence, _join;
        public readonly float Volume;
        public VECTOR Position = new() { z = 1 };
        public readonly List<string> Started = [];

        public Voice(string size, float pitch = 1)
        {
            var profile = Model(size);
            Volume = (float)profile.GetType().GetProperty("Volume").GetValue(profile);
            _voice = Activator.CreateInstance(_asm.GetType("SE2SubspaceDrive.Game.GeneratorVoice"), profile, pitch);
            var t = _voice.GetType();
            _sequence = t.GetField("Sequence", B).GetValue(_voice);
            (_drive, _silence) = (t.GetMethod("Drive", B), t.GetMethod("Silence", B));
            (_step, _join) = (_sequence.GetType().GetMethod("Step", B), _sequence.GetType().GetMethod("Join", B));
        }
        static object Activity(int a) => Enum.ToObject(_asm.GetType("SE2SubspaceDrive.GeneratorActivity"), a);
        public bool Playing => (bool)_voice.GetType().GetProperty("Playing", B).GetValue(_voice);
        public void Join(int activity) => _join.Invoke(_sequence, [Activity(activity)]);
        public void Silence(float fade) => _silence.Invoke(_voice, [fade]);
        public void Frame(bool working, int activity = 2, bool paused = false, float gain = .5f)
        {
            _step.Invoke(_sequence, [paused ? 0 : Dt, working, Activity(activity)]);
            string s = _drive.Invoke(_voice, [_files, gain * Volume, Position, paused]).ToString();
            if (s != "None") Started.Add(s);
        }
    }

    static void Mix() { _studio.update(); }
    static int Real() { _core.getChannelsPlaying(out int n, out _); return n; }
    static double Db(double x) => 20 * Math.Log10(Math.Max(x, 1e-9));

    static double Rms(double from, double to)
    {
        int a = Math.Clamp((int)(from * Rate), 0, Out.Count), b = Math.Clamp((int)(to * Rate), a, Out.Count);
        double sum = 0;
        for (int i = a; i < b; i++) sum += Out[i] * (double)Out[i];
        return Math.Sqrt(sum / Math.Max(1, b - a));
    }

    /// <summary>
    /// The worst tick: the third difference (zero for smooth sound, three times the height of a step) where it stands ten times above
    /// its surroundings, so the files' own fine noise does not count. In fractions of full scale.
    /// </summary>
    static (double Value, double At) Click()
    {
        var d = new double[Out.Count];
        for (int i = 3; i < Out.Count; i++)
            d[i] = Math.Abs(Out[i] - 3.0 * Out[i - 1] + 3.0 * Out[i - 2] - Out[i - 3]) / 3;
        const int W = 2400;
        var sums = new double[d.Length + 1];
        for (int i = 0; i < d.Length; i++) sums[i + 1] = sums[i] + d[i];
        double worst = 0; int at = 0;
        for (int i = 0; i < d.Length; i++)
        {
            int a = Math.Max(0, i - W), b = Math.Min(d.Length, i + W);
            if (d[i] > worst && d[i] > 10 * (sums[b] - sums[a]) / (b - a)) (worst, at) = (d[i], i);
        }
        return (worst, at / (double)Rate);
    }

    static void Render(double seconds, Action<double> frame)
    {
        int n = (int)(seconds / Dt);
        for (int i = 0; i < n; i++) { frame(i * Dt); Mix(); }
    }

    static void Save(string dir, string name)
    {
        if (dir == null) return;
        using var w = new BinaryWriter(File.Create(Path.Combine(dir, name + ".f32")));
        w.Write(MemoryMarshal.AsBytes<float>(CollectionsMarshal.AsSpan(Out)));
    }

    public static void Run(Assembly plugin, string game, string audio, string dump, Action<string, bool> check)
    {
        _asm = plugin;
        foreach (var dll in new[] { "fmod.dll", "fmodstudio.dll" }) NativeLibrary.Load(Path.Combine(game, dll));
        check("audio rig: FMOD Studio starts offline", FMOD.Studio.System.create(out _studio) == RESULT.OK && _studio.getCoreSystem(out _core) == RESULT.OK);
        _core.setOutput(OUTPUTTYPE.NOSOUND_NRT);
        _core.setSoftwareFormat(Rate, SPEAKERMODE.STEREO, 0);
        _core.setDSPBufferSize(Block, 4);
        _core.setSoftwareChannels(128);
        var adv = default(ADVANCEDSETTINGS);
        _core.getAdvancedSettings(ref adv);
        adv.vol0virtualvol = 0.001f;
        _core.setAdvancedSettings(ref adv);
        bool ok = _studio.initialize(512, FMOD.Studio.INITFLAGS.SYNCHRONOUS_UPDATE, FMOD.INITFLAGS.VOL0_BECOMES_VIRTUAL, IntPtr.Zero) == RESULT.OK;
        string banks = Path.Combine(game, @"..\GameData\Vanilla\Content\Audio");
        foreach (var b in new[] { "Master.bank", "Master.strings.bank" })
            ok &= _studio.loadBankFile(Path.Combine(banks, b), FMOD.Studio.LOAD_BANK_FLAGS.NORMAL, out _) == RESULT.OK;
        check("audio rig: the game's master bank loads", ok);

        var player = plugin.GetType("SE2SubspaceDrive.Game.FmodSounds");
        player.GetField("_core", B).SetValue(null, _core);
        player.GetField("_studio", B).SetValue(null, _studio);
        // As in the game: the warp sounds have locked the same bus before the first generator is found.
        var warp = Activator.CreateInstance(player, audio, "bus:/SFX", false);
        _files = Activator.CreateInstance(player, audio, "bus:/SFX", true);
        check("two players share one game bus", (bool)player.GetMethod("Prepare", B).Invoke(warp, null) & (bool)player.GetMethod("Prepare", B).Invoke(_files, null));
        _studio.flushCommands();
        Mix();
        var desc = new DSP_DESCRIPTION { pluginsdkversion = 110, numinputbuffers = 1, numoutputbuffers = 1, read = Tap, name = new byte[32] };
        _core.createDSP(ref desc, out var tap);
        _core.getMasterChannelGroup(out var master);
        check("audio rig: output tapped", master.addDSP(CHANNELCONTROL_DSP_INDEX.HEAD, tap) == RESULT.OK);

        foreach (var (size, handover, shutdown) in new[] { ("Compact", 5.6, 5.4), ("Standard", 6.2, 6.6), ("Capital", 7.4, 9.4) })
        {
            double Seconds(string part) => (new FileInfo(Path.Combine(audio, $"generator_{size.ToLowerInvariant()}_{part}.wav")).Length - 44) / 2.0 / Rate;
            double Rule(string name) => (double)Model(size).GetType().GetProperty(name).GetValue(Model(size));
            check($"{size}: the files are as long as the rules say", Math.Abs(Seconds("startup") - Rule("Handover") - 1.2) < .001 && Rule("Handover") == handover &&
                Math.Abs(Seconds("loop") - Rule("LoopSeconds")) < .001 && Math.Abs(Seconds("shutdown") - Rule("ShutdownSeconds")) < .001 && Rule("ShutdownSeconds") == shutdown);

            // 1. A full cycle.
            Out.Clear();
            var v = new Voice(size);
            double on = .5, off = on + handover + 34;      // operation runs across the loop's seam
            Render(off + shutdown + 2, t => v.Frame(t >= on && t < off));
            Save(dump, size + "-cycle");
            double run = Rms(on + handover + 3, on + handover + 7), low = 1, high = 0;
            for (double t = on + handover - .6; t < on + handover + 2; t += .2) { double r = Rms(t, t + .4) / run; low = Math.Min(low, r); high = Math.Max(high, r); }
            double cut = Rms(off, off + .6) / Rms(off - .6, off);
            var click = Click();
            check($"{size}: start-up then shut-down, once each ({string.Join(",", v.Started)})", v.Started.SequenceEqual(["Startup", "Shutdown"]));
            check($"{size}: audible in operation ({Db(run):F1} dB) and hand-over level {Db(low):F1}..{Db(high):F1} dB of the loop", run > .003 && low > .60 && high < 1.6);
            check($"{size}: no drop when the shut-down takes over ({Db(cut):F1} dB)", cut > .65);
            check($"{size}: no click (worst step {Db(click.Value):F0} dB at {click.At:F2} s)", click.Value < 5e-4);
            check($"{size}: silent and no channel left after the shut-down", !v.Playing && Real() == 0 && Rms(off + shutdown + 1, off + shutdown + 2) < 1e-5);

            // 2. Rapid switching, many irregular times; never more than this generator's own few channels, no click, nothing left over.
            Out.Clear();
            v = new Voice(size);
            var rnd = new Random(7);
            bool state = false; double next = .2; int most = 0;
            Render(75, t =>
            {
                bool was = state; if (t >= next) { state = t < 62 && !state; next = t < 62 ? t + rnd.NextDouble() * (rnd.Next(3) == 0 ? 7 : 1.6) + .03 : 1e9; }
                v.Frame(state);
                if (dump != null && was != state) Console.WriteLine($"  {size} {t:F2} {(state ? "on" : "off")}");
                most = Math.Max(most, Real());
            });
            Save(dump, size + "-switching");
            click = Click();
            check($"{size}: rapid switching ({v.Started.Count} sounds): no click (worst step {Db(click.Value):F0} dB at {click.At:F2} s), at most {most} channels", click.Value < 5e-4 && most <= 7);
            check($"{size}: silent and no channel left after rapid switching", !v.Playing && Real() == 0 && Rms(74, 75) < 1e-5);

            // 3. Walking up to a running generator: the loop alone, faded in. Then it is destroyed.
            Out.Clear();
            v = new Voice(size);
            v.Join(1);
            Render(3, _ => v.Frame(true, 1));
            v.Silence(.35f);
            Render(1, _ => { });
            click = Click();
            check($"{size}: joined while running: no start-up sound, faded in and out without a click ({Db(click.Value):F0} dB)", v.Started.Count == 0 && click.Value < 5e-4 && Rms(1, 2) > .001 && Real() == 0);

            // 4. Pause in the middle of the start-up: silence, then it goes on and still hands over.
            Out.Clear();
            v = new Voice(size);
            Render(3 + 2 + handover + 3, t => v.Frame(true, 2, t >= 3 && t < 5));
            check($"{size}: paused: silent, then the same start-up goes on", Rms(3.3, 4.9) < 1e-4 && v.Started.Count == 1 && Rms(5.3, 6) > .001 && Rms(2 + handover + 2, 2 + handover + 4) > .5 * run);
            v.Silence(0);
            Mix(); Mix();

            // 5. Distance: a third of the range is clearly quieter, the edge is silent.
            Out.Clear();
            v = new Voice(size);
            v.Join(2);
            float max = (float)Model(size).GetType().GetProperty("MaxDistance").GetValue(Model(size));
            Render(9, t => { v.Position = new VECTOR { z = t < 3 ? 1 : t < 6 ? max / 3 : max }; v.Frame(true); });
            double near = Rms(1.5, 2.9), third = Rms(4, 5.9), edge = Rms(7, 9);
            check($"{size}: attenuation: a third of the range {Db(third / near):F0} dB, the edge {Db(edge / near):F0} dB", third < .5 * near && edge < .01 * near);
            v.Silence(0);
            Mix(); Mix();
        }

        // 6. Four running generators against one, and what a frame costs.
        double One(int count)
        {
            Out.Clear();
            var detune = _asm.GetType("SE2SubspaceDrive.GeneratorAudioModel").GetMethod("Detune", B);
            var all = Enumerable.Range(0, count).Select(i => new Voice("Standard", (float)detune.Invoke(null, [i]))).ToList();
            float group = (float)(double)_asm.GetType("SE2SubspaceDrive.GeneratorAudioModel").GetMethod("GroupGain", B).Invoke(null, [(double)count]);
            all.ForEach(v => v.Join(2));
            Render(12, _ => all.ForEach(v => v.Frame(true, 2, false, .5f * group)));
            all.ForEach(v => v.Silence(0));
            Mix(); Mix();
            return Rms(2, 12);
        }
        double one = One(1), four = One(4);
        check($"four generators together: {Db(four / one):F1} dB against one", Math.Abs(Db(four / one)) < 2.5);

        // 7. The world unloads while everything plays.
        var last = new[] { "Compact", "Standard", "Capital" }.Select(s => new Voice(s)).ToList();
        Render(2, _ => last.ForEach(v => v.Frame(true)));
        last.ForEach(v => v.Silence(.25f));
        Render(1, _ => { });
        check("world left: every sound has ended by itself", Real() == 0 && Rms((Out.Count - 12000) / (double)Rate, Out.Count / (double)Rate) < 1e-5);
        int freed = (int)player.GetMethod("Unload", B).Invoke(_files, null);
        Mix();
        check($"unload: {freed} files freed, no channel left", freed == 9 && Real() == 0);
        Render(1, _ => last[0].Frame(true));
        check("after an unload the files load again", last[0].Playing);
        last[0].Silence(0);
        _studio.release();
    }
}
