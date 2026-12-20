using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using SE2Core;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// Phase 1 diagnostic store. Bounded in every direction: per-kind event cap, one pending queue, one
/// ring of the last lines for violation snapshots, one violation file per reason, a capped copy of
/// game logs and dumps. Never writes game state. All file I/O runs from the plugin timer (<see cref="Flush"/>),
/// except the first violation of a reason, which is written synchronously so a crash cannot lose it.
/// Output: %APPDATA%\SpaceEngineers2\SubspaceDrive\diag\&lt;start&gt;_&lt;pid&gt;\{meta.json, events.jsonl, violation_*.json}.
/// </summary>
internal static class DiagLog
{
    public const int RingSize = 512;
    private const int PendingCap = 20000;
    private const int PerKindCap = 4000;
    private const long MaxPreservedBytes = 600L * 1024 * 1024;

    private static readonly object Gate = new();
    private static readonly string[] Ring = new string[RingSize];
    private static readonly List<string> Pending = new();
    private static readonly Dictionary<string, int> KindCounts = new();
    private static readonly HashSet<string> Violated = new();
    private static int _violations;

    /// <summary>Phase 6C: every violation reported this launch, repeats of a reason included (the autotest's safety stop).</summary>
    public static int ViolationCount => Volatile.Read(ref _violations);
    private static readonly long T0 = Stopwatch.GetTimestamp();
    private static int _ringN;
    private static int _dropped;
    private static string? _dir;

    /// <summary>Server simulation tick, counted by the Scene.Tick hook of the server scene. 0 before a world is loaded.</summary>
    public static long Tick;

    public static string Root { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SpaceEngineers2", "SubspaceDrive", "diag");
    public static string GameLogDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SpaceEngineers2", "Temp", "Logs");
    public static string DumpDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SpaceEngineers2", "Temp", "MiniDumps");

    public static string Dir => _dir ??= Create();

    private static string Create()
    {
        var dir = Path.Combine(Root, $"{DateTime.Now:yyyyMMdd_HHmmss}_{Environment.ProcessId}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static void Meta(string json) => File.WriteAllText(Path.Combine(Dir, "meta.json"), json);

    public static void Event(string kind, string detail = "", string entity = "", long n = 0)
    {
        double ms = Stopwatch.GetElapsedTime(T0).TotalMilliseconds;
        string line = string.Create(CultureInfo.InvariantCulture, $"{{\"t\":{Tick},\"ms\":{ms:F1},\"k\":{Q(kind)},\"e\":{Q(entity)},\"d\":{Q(detail)},\"n\":{n}}}");
        lock (Gate)
        {
            KindCounts.TryGetValue(kind, out int count);
            KindCounts[kind] = count + 1;
            if (count >= PerKindCap || Pending.Count >= PendingCap)
            {
                _dropped++;
                return;
            }
            Ring[_ringN++ % RingSize] = line;
            Pending.Add(line);
        }
    }

    private static string Q(string s) => JsonSerializer.Serialize(s);

    /// <summary>Append queued events to events.jsonl. Plugin timer thread, once a second.</summary>
    public static void Flush()
    {
        string[] lines;
        lock (Gate)
        {
            if (Pending.Count == 0)
                return;
            lines = Pending.ToArray();
            Pending.Clear();
        }
        try { File.AppendAllLines(Path.Combine(Dir, "events.jsonl"), lines); }
        catch (Exception ex) { Log.Write($"Diagnostics flush failed: {ex.Message}"); }
    }

    /// <summary>Records the first occurrence of each reason: last RingSize events, counters, game log copy. Never throws.</summary>
    public static void Violation(string reason, string detail)
    {
        try
        {
            string[] ring;
            Interlocked.Increment(ref _violations);
            lock (Gate)
            {
                if (!Violated.Add(reason))
                    return;
                int n = Math.Min(_ringN, RingSize);
                ring = new string[n];
                for (int i = 0; i < n; i++)
                    ring[i] = Ring[(_ringN - n + i) % RingSize];
            }
            Event("violation", reason + ": " + detail);
            string name = $"violation_{reason}";
            var sb = new StringBuilder();
            sb.Append($"{{\"reason\":{Q(reason)},\"tick\":{Tick},\"detail\":{Q(detail)},\"dropped\":{_dropped},\"ring\":[");
            sb.Append(string.Join(",", ring));
            sb.Append("]}");
            File.WriteAllText(Path.Combine(Dir, name + ".json"), sb.ToString());
            Flush();
            CopyCurrentGameLog(name);
            Log.Write($"Diagnostics: first '{reason}' captured in {Dir}");
        }
        catch (Exception ex) { Log.Write($"Diagnostics violation capture failed: {ex.Message}"); }
    }

    public static void Summary(string json)
    {
        try { File.WriteAllText(Path.Combine(Dir, "summary.json"), json); }
        catch (Exception ex) { Log.Write($"Diagnostics summary failed: {ex.Message}"); }
    }

    /// <summary>The running game's own log is the file ending in _&lt;pid&gt;.log.</summary>
    public static string? CurrentGameLog()
    {
        try
        {
            return Directory.GetFiles(GameLogDir, $"SpaceEngineers2_*_{Environment.ProcessId}.log").FirstOrDefault();
        }
        catch (IOException) { return null; }
    }

    private static void CopyCurrentGameLog(string tag)
    {
        var log = CurrentGameLog();
        if (log != null)
            CopyShared(log, Path.Combine(Dir, $"{tag}.gamelog.txt"));
    }

    /// <summary>Copy a file the game may still hold open.</summary>
    private static void CopyShared(string from, string to)
    {
        using var src = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var dst = new FileStream(to, FileMode.Create, FileAccess.Write);
        src.CopyTo(dst);
    }

    /// <summary>Deletes the oldest session folders beyond <paramref name="keep"/> (the current one is the newest).</summary>
    public static void Prune(int keep)
    {
        try
        {
            if (!Directory.Exists(Root))
                return;
            foreach (var old in Directory.GetDirectories(Root).Where(d => !Path.GetFileName(d).StartsWith('_'))
                         .OrderByDescending(d => Path.GetFileName(d), StringComparer.Ordinal).Skip(keep))
                Directory.Delete(old, recursive: true);
        }
        catch (Exception ex) { Log.Write($"Diagnostics prune failed: {ex.Message}"); }
    }

    /// <summary>
    /// Developer opt-in (dev-subspace.txt). Keeps evidence that the game or the crash reporter would otherwise rotate or delete: every earlier
    /// game log and minidump not yet preserved, copied to diag\_preserved (capped at 600 MB). Idempotent.
    /// </summary>
    public static void PreservePrevious()
    {
        try
        {
            string keep = Path.Combine(Root, "_preserved");
            Directory.CreateDirectory(keep);
            string index = Path.Combine(keep, "index.txt");
            var done = File.Exists(index) ? File.ReadAllLines(index).ToHashSet() : new HashSet<string>();
            long used = Directory.GetFiles(keep).Sum(f => new FileInfo(f).Length);
            string current = $"_{Environment.ProcessId}";
            var sources = new List<string>();
            if (Directory.Exists(GameLogDir))
                sources.AddRange(Directory.GetFiles(GameLogDir, "SpaceEngineers2_*.log"));
            if (Directory.Exists(DumpDir))
                sources.AddRange(Directory.GetFiles(DumpDir, "*.dmp"));
            int copied = 0;
            foreach (var file in sources.OrderByDescending(File.GetLastWriteTimeUtc))
            {
                string name = Path.GetFileName(file);
                if (done.Contains(name) || Path.GetFileNameWithoutExtension(name).EndsWith(current))
                    continue;
                long size = new FileInfo(file).Length;
                if (used + size > MaxPreservedBytes)
                    continue;
                CopyShared(file, Path.Combine(keep, name));
                File.AppendAllLines(index, [name]);
                used += size;
                copied++;
            }
            if (copied > 0)
                Log.Write($"Diagnostics: preserved {copied} earlier game log/minidump file(s) in {keep}");
        }
        catch (Exception ex) { Log.Write($"Diagnostics preservation failed: {ex.Message}"); }
    }
}
