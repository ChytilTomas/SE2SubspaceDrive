using System.Diagnostics;
using System.Globalization;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// Phase 6.5-7: what one endurance leg measured on the server: frame timing, the rolling corridor, the route probe and
/// procedural streaming; and managed memory against the suite start. Read only: it never changes the transit.
/// </summary>
internal static class EnduranceMonitor
{
    private static readonly object Gate = new();
    private static readonly List<double> TickMs = new(1 << 15);
    private static bool _leg;
    private static (long SectorsInit, long SectorsDestroyed, long Clusters, long Migrations, long Encounters, long SlowTicks) _streaming0;
    private static long _loads0, _failures0, _blocks0, _exclusions0;
    private static double _latency0;
    private static double _baselineMB = double.NaN;

    public static bool Active => !double.IsNaN(_baselineMB);

    /// <summary>At the arm key: the managed-memory baseline after a full collection.</summary>
    public static void BeginSuite()
    {
        _baselineMB = ManagedMB();
        DiagLog.Event("endurance.memory", Inv($"phase=start managedMB={_baselineMB:F0} privateMB={PrivateMB():F0}"));
    }

    public static void EndSuite()
    {
        lock (Gate)
        {
            _leg = false;
            TickMs.Clear();
        }
        _baselineMB = double.NaN;
    }

    public static void BeginCase()
    {
        if (!Active)
            return;
        _streaming0 = TransitDiagnostics.Totals;
        (_loads0, _failures0, _blocks0, _exclusions0, _latency0) =
            (RouteProbe.Loads, RouteProbe.Failures, RouteProbe.Blocks, RouteProbe.Exclusions, RouteProbe.SumLatency);
        RouteProbe.ResetLeg();
        lock (Gate)
        {
            TickMs.Clear();
            _leg = true;
        }
    }

    /// <summary>Every server tick (diagnostics feature): counted only while a leg's transit is active.</summary>
    public static void Tick(double ms)
    {
        if (!_leg || !Hooks.RunStarted)
            return;
        lock (Gate)
            TickMs.Add(ms);
    }

    /// <summary>The finished leg: its measurements, and the counters the route classification needs.</summary>
    public static EnduranceStats EndCase()
    {
        double[] ms;
        lock (Gate)
        {
            _leg = false;
            ms = [.. TickMs];
        }
        var now = TransitDiagnostics.Totals;
        long loads = RouteProbe.Loads - _loads0;
        return new EnduranceStats(ms.Length, ms.Length > 0 ? ms.Average() : double.NaN, Endurance.P99(ms), ms.Length > 0 ? ms.Max() : double.NaN,
            now.SlowTicks - _streaming0.SlowTicks, RouteProbe.LegMaxSegments, RouteProbe.LegMinSlack, loads,
            loads > 0 ? (RouteProbe.SumLatency - _latency0) / loads * 1000 : double.NaN, RouteProbe.LegMaxLatency * 1000,
            RouteProbe.Failures - _failures0, RouteProbe.Blocks - _blocks0, RouteProbe.Exclusions - _exclusions0,
            now.SectorsInit - _streaming0.SectorsInit, now.SectorsDestroyed - _streaming0.SectorsDestroyed, now.Clusters - _streaming0.Clusters,
            now.Migrations - _streaming0.Migrations, now.Encounters - _streaming0.Encounters);
    }

    /// <summary>After a leg's cleanup check: managed memory after a full collection; a violation past the bound.</summary>
    public static string? AfterCase(string name)
    {
        if (!Active)
            return null;
        double now = ManagedMB();
        DiagLog.Event("endurance.memory", Inv($"phase=after case={name} managedMB={now:F0} growthMB={now - _baselineMB:F0} privateMB={PrivateMB():F0}"));
        return Endurance.Memory(_baselineMB, now);
    }

    private static double ManagedMB() => GC.GetTotalMemory(forceFullCollection: true) / 1048576.0;

    private static double PrivateMB()
    {
        using var p = Process.GetCurrentProcess();
        return p.PrivateMemorySize64 / 1048576.0;
    }

    private static string Inv(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
}
