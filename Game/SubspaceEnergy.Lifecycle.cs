using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.Library.Mathematics;
using SE2Core;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// Phase 6.5-6 energy lifecycle. The world-save guard: a save taken while a development suite holds test charge stores
/// the original charge instead (put in for the save and taken out again; the save collects every object builder inside
/// <c>WorldSessionComponent.Serialize</c>, so no tick runs between). E10: the suite's last case debits the charge actually
/// stored and pauses; the next world save records every generator (position, charge, sharing); after the user loads that
/// save, NumPad * compares each block's loaded charge (read from its object builder at load) with the saved one, checks
/// sharing, and gives the test debit back. The harness never saves or loads a world.
/// </summary>
internal static partial class SubspaceEnergy
{
    private static readonly string E10Path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "SpaceEngineers2", "SubspaceDrive", "e10-pending.json");
    private static readonly ConditionalWeakTable<ResourceContainerComponent, StrongBox<double>> Loaded = new();
    private static List<(Session Server, ResourceContainerComponent Container, FixedPoint Test)>? _guarded;
    private static WeakReference<Session>? _savedIn;
    private const double MatchTolerance = 1.0;   // m: a generator's position across the save and the reload

    // Charge, Capacity and Debit in kW·s; Debit is what the E10 warp took from the block (0 in the save record).
    private sealed record E10Block(double X, double Y, double Z, double Charge, double Capacity, double Debit, bool Shared);
    private sealed record E10State(string PausedAt, List<E10Block> Paused, string? SavedAt = null, List<E10Block>? Saved = null);

    public static bool E10Pending => File.Exists(E10Path);

    /// <summary>Container init (any load, paste or split): the loaded native charge ratio, before native charging can move it.</summary>
    internal static void OnContainerInit(ResourceContainerComponent container, double ratio) =>
        Loaded.AddOrUpdate(container, new StrongBox<double>(ratio));

    // ---- world-save guard -------------------------------------------------------------------------------------------

    /// <summary>World save prefix (DCS thread, between ticks): suite generators hold their original charge for the save; E10 capture.</summary>
    internal static void BeforeWorldSave()
    {
        try
        {
            if (_suite is { } s && !s.Server.IsUnloading)
            {
                _guarded = [.. Live(s).Select(g => (s.Server, g.Container, g.Container.CurrentChargeValue))];
                foreach (var g in Live(s))
                    Write(s.Server, g.Container, g.Original);
                DiagLog.Event("charge.dev save-guard", string.Create(CultureInfo.InvariantCulture,
                    $"generators={_guarded.Count} saved=[{string.Join(" ", Live(s).Select(g => $"{g.Id}:{g.Original:F3}"))}]"));
            }
            E10Capture();
        }
        catch (Exception ex) { Log.Write($"charge.dev save-guard failed: {ex.Message}"); }
    }

    /// <summary>World save postfix: the test charge goes back exactly as it was.</summary>
    internal static void AfterWorldSave()
    {
        if (_guarded is not { } list)
            return;
        _guarded = null;
        try
        {
            foreach (var (server, c, test) in list)
                if (SubspaceGenerator.Readable(server, c))
                    WriteRaw(server, c, test);
        }
        catch (Exception ex) { Log.Write($"charge.dev save-guard restore failed: {ex.Message}"); }
    }

    /// <summary>Injected: the guard around a save that writes nothing, mid-transit; records what the save would have held.</summary>
    private static void InjectSaveGuard(Record run)
    {
        if (_suite is not { } s)
            return;
        var before = Live(s).Select(g => (g.Container, Raw: g.Container.CurrentChargeValue)).ToList();
        BeforeWorldSave();
        run.GuardSaw = Live(s).Sum(g => Stored(g.Container));
        run.GuardOriginal = Live(s).Sum(g => g.Original);
        AfterWorldSave();
        run.GuardRestored = before.All(b => b.Container.CurrentChargeValue == b.Raw);
        DiagLog.Event("charge.dev save-guard", string.Create(CultureInfo.InvariantCulture,
            $"injected=True t={run.Seconds:F3} saw={run.GuardSaw:F3} original={run.GuardOriginal:F3} restored={run.GuardRestored}"));
    }

    // ---- E10 --------------------------------------------------------------------------------------------------------

    private static (double X, double Y, double Z) Position(ResourceContainerComponent c)
    {
        var p = c.Entity.Data.GetWorldTransform().Position;
        return (p.X, p.Y, p.Z);
    }

    private static List<ResourceContainerComponent> AllGenerators(Session server) =>
        [.. server.GetEntitiesOfType<ResourceContainerComponent>()
            .Where(e => e.TryGet<CubeBlockComponent>() is { } b && SubspaceGenerator.IsGenerator(b.Definition.Guid))
            .Select(e => e.Get<ResourceContainerComponent>()).Where(c => SubspaceGenerator.Readable(server, c))];   // in scene, readable

    private static void E10Write(E10State state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(E10Path)!);
        File.WriteAllText(E10Path, JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true, NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals }));
    }

    private static E10State? E10Read()
    {
        try { return File.Exists(E10Path) ? JsonSerializer.Deserialize<E10State>(File.ReadAllText(E10Path), new JsonSerializerOptions { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals }) : null; }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The E10 case passed: keep its real debit, record every suite generator and wait for the user's save.</summary>
    private static void E10Pause(Suite s)
    {
        var blocks = Live(s).Select(g =>
        {
            var (x, y, z) = Position(g.Container);
            double debit = (Last?.Pool.FirstOrDefault(m => m.Container == g.Container)?.Paid ?? 0) * K;
            return new E10Block(x, y, z, (double)g.Container.CurrentChargeValue, (double)g.Container.MaxChargeValue, debit, SubspaceShare.IsShared(g.Container.Entity));
        }).ToList();
        E10Write(new E10State(DateTime.Now.ToString("s", CultureInfo.InvariantCulture), blocks));
        _savedIn = null;
        DiagLog.Event("e10.pause", string.Create(CultureInfo.InvariantCulture,
            $"generators={blocks.Count} [{string.Join(" ", blocks.Select(b => $"{b.Charge / K:F3}/{b.Capacity / K:F0}(debit {b.Debit / K:F3}, shared={b.Shared})"))}] file={E10Path}"));
    }

    /// <summary>World save while E10 waits: record every generator in the session exactly as it is saved.</summary>
    private static void E10Capture()
    {
        if (!E10Pending || Sessions.Server is not { } server || E10Read() is not { } state)
            return;
        var saved = AllGenerators(server).Select(c =>
        {
            var (x, y, z) = Position(c);
            return new E10Block(x, y, z, (double)c.CurrentChargeValue, (double)c.MaxChargeValue, 0, SubspaceShare.IsShared(c.Entity));
        }).ToList();
        E10Write(state with { SavedAt = DateTime.Now.ToString("s", CultureInfo.InvariantCulture), Saved = saved });
        _savedIn = new WeakReference<Session>(server);
        DiagLog.Event("e10.saved", string.Create(CultureInfo.InvariantCulture,
            $"generators={saved.Count} [{string.Join(" ", saved.Select(b => $"{b.Charge / K:F3}/{b.Capacity / K:F0}(shared={b.Shared})"))}]"));
    }

    /// <summary>
    /// NumPad * while E10 waits. Returns the feedback line. Before a save, or in the session that saved, it only explains the
    /// next step. After the reload it checks every generator, gives the test debit back and clears the pending state.
    /// </summary>
    public static string E10Check(Session server)
    {
        if (E10Read() is not { } state)
        {
            File.Delete(E10Path);
            return "E10 · the pending file was unreadable and has been removed";
        }
        if (state.Saved is not { } saved)
            return "E10 WAITING · save the world now (Esc → Save), load that save, sit down, press NumPad *";
        if (_savedIn != null && _savedIn.TryGetTarget(out var savedIn) && ReferenceEquals(savedIn, server))
            return "E10 WAITING · saved; now load that save (Esc → Load), sit down, press NumPad *";

        DiagLog.Event("autotest.start", "cases=1 cycles=0 prolonged=0 faultInjection=False suite=e10");
        var now = AllGenerators(server);
        var positions = now.Select(Position).ToList();
        var failures = new List<string>();
        var match = SubspaceLifecycle.Match([.. saved.Select(b => (b.X, b.Y, b.Z))], positions, MatchTolerance);
        if (match == null)
            failures.Add($"generators do not match the save by position ({saved.Count} saved, {now.Count} now)");
        else
            for (int i = 0; i < saved.Count; i++)
            {
                var c = now[match[i]];
                var b = saved[i];
                double? loaded = Loaded.TryGetValue(c, out var ratio) ? ratio.Value * (double)c.MaxChargeValue : null;
                string? why = loaded is { } l ? SubspaceLifecycle.E10(b.Charge, l, b.Capacity) : "no loaded charge recorded (block not loaded from the save)";
                if (why == null && SubspaceShare.IsShared(c.Entity) != b.Shared)
                    why = $"Share Subspace Charge {b.Shared} at the save, {SubspaceShare.IsShared(c.Entity)} after the reload";
                DiagLog.Event("e10.verify", string.Create(CultureInfo.InvariantCulture,
                    $"gen={c.Entity.DEntity} saved={b.Charge / K:F6} loaded={(loaded ?? double.NaN) / K:F6} delta={((loaded ?? double.NaN) - b.Charge):F3}kWs shared={b.Shared} ok={why == null}{(why == null ? "" : $" why={why}")}"));
                if (why != null)
                    failures.Add($"{c.Entity.DEntity}: {why}");
            }

        // Give the test debit back (never more than it took), matched to the blocks recorded at the pause.
        var paused = SubspaceLifecycle.Match([.. state.Paused.Select(b => (b.X, b.Y, b.Z))], positions, MatchTolerance);
        if (paused == null)
            DiagLog.Event("e10.refund", $"skipped=True why=generators moved since the pause; debits=[{string.Join(" ", state.Paused.Select(b => (b.Debit / K).ToString("F3", CultureInfo.InvariantCulture)))}] SC");
        else
            for (int i = 0; i < state.Paused.Count; i++)
            {
                var c = now[paused[i]];
                var b = state.Paused[i];
                double to = SubspaceLifecycle.Refund((double)c.CurrentChargeValue, b.Debit, (double)c.MaxChargeValue);
                DiagLog.Event("e10.refund", string.Create(CultureInfo.InvariantCulture,
                    $"gen={c.Entity.DEntity} from={(double)c.CurrentChargeValue / K:F3} to={to / K:F3} debit={b.Debit / K:F3}"));
                Write(server, c, to / K);
            }
        File.Delete(E10Path);
        bool pass = failures.Count == 0;
        string reason = pass ? $"{saved.Count} generators kept their charge across save and reload" : string.Join("; ", failures);
        DiagLog.Event("autotest.case", $"n=1 case=energy-save-reload kind=Live pass={pass} result={(pass ? "PASS" : "FAIL")} reason={reason}");
        DiagLog.Event("autotest.end", $"aborted=False done=1/1 passed={(pass ? 1 : 0)} failed={(pass ? 0 : 1)} verdict={(pass ? "PASS" : "FAIL")} pass={(pass ? 1 : 0)} fail={(pass ? 0 : 1)} skipped=0 unverified=0");
        return pass ? $"E10 PASS · {reason} · test debit given back" : $"E10 FAIL · {reason}";
    }
}
