using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Keen.Game2.Client.GameSystems.GPS;
using Keen.Game2.Simulation.GameSystems.Antennas;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Mathematics;
using SE2Core;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// Subspace Transit Phase 1: read-only diagnostics. Every hook only records; none changes an argument,
/// result, branch or timing of the game, and none swallows a game exception (the FirstChance handler
/// only observes). Hook bodies never throw: a throwing prefix would skip the game's method.
/// Idle cost: one static read per trigger evaluation, one timestamp pair per server tick.
/// Records go to <see cref="DiagLog"/>, keyed by server simulation tick and entity id.
/// </summary>
[FeatureDeclarations]
internal static class TransitDiagnostics
{
    private const string Proc = "Keen.VRage.Core.Game.GameSystems.ProceduralGeneration.ProceduralGeneratorSessionComponent+";
    private const string ProcServer = "Keen.VRage.Game.ProceduralGeneration.ProceduralGeneratorServerSessionComponent";
    private const string Enc = "Keen.Game2.Simulation.GameSystems.Encounters.SpaceEncounters.SpaceEncounterGeneratorSessionComponent";
    private const string Havok = "Keen.VRage.Physics.Havok.WorldManager.HavokLargeWorldManager";
    private const string Triggers = "Keen.VRage.Core.Game.GameSystems.SpatialTrigger.SpatialTriggerSystemSessionComponent";
    private const double SlowTickMs = 100;
    private const int DivergeTicks = 5;
    private const int WarpGraceTicks = 600;

    public static Feature Diag = null!;
    private static FieldInfo? _runField, _serverMarkers, _clientMarkers;
    private static volatile DEntity[]? _watch;
    private static object? _lastRun;
    private static long _graceUntil;
    private static bool _started;
    private static int _faults;
    private static int _divergedFor;
    private static int _lastServer = -1, _lastClient = -1;
    private static int _chanceBusy;
    private static string? _logPath;
    private static long _logPos;
    private static readonly ConditionalWeakTable<object, string> TriggerNames = new();
    private static readonly ConcurrentDictionary<string, int> Evals = new();

    [ThreadStatic] private static DEntity _cur;
    [ThreadStatic] private static string? _deleting;

    // Window counters, reset once a second by the server tick.
    private static long _tickStart, _winStart = Stopwatch.GetTimestamp();
    private static int _winTicks;
    private static double _winSum, _winMax;
    private static int _secInit, _secDestroy, _secBlocking, _clCreate, _clRemove, _clMigrate, _clReorder;
    private static long _totInit, _totDestroy, _totBlocking, _totCluster, _totEnc, _totAntenna, _totSlow, _totMigrate;

    /// <summary>Phase 6.5-7: cumulative streaming counters of this process (0 while the diagnostics feature is off).</summary>
    public static (long SectorsInit, long SectorsDestroyed, long Clusters, long Migrations, long Encounters, long SlowTicks) Totals =>
        (Interlocked.Read(ref _totInit), Interlocked.Read(ref _totDestroy), Interlocked.Read(ref _totCluster),
         Interlocked.Read(ref _totMigrate), Interlocked.Read(ref _totEnc), _totSlow);

    private static bool Warping => _watch != null || DiagLog.Tick < _graceUntil;
#if HAVOK_PROBE
    private const bool HavokProbeBuild = true;    // Phase 6B: I1-I3 are measured, and required, in this build
#else
    private const bool HavokProbeBuild = false;
#endif

    public static void Declare()
    {
        Diag = Feature.Define("Transit diagnostics (Phase 1)", f =>
        {
            _runField = f.NeedField(typeof(Hooks), "_run");
            _serverMarkers = f.NeedField(typeof(AntennaMarkersSessionComponent), "_markers");
            _clientMarkers = f.NeedField(typeof(GPSMarkerRenderSessionComponent), "_antennas");
            var me = typeof(TransitDiagnostics);

            // Procedural sector queues: entity and volume layers override both; the encounter layer is the base class.
            foreach (var type in new[] { Proc + "SectorsInfo", Proc + "RefCountingSectorsInfo" })
            {
                f.Prefix(type, "QueueInitSector", me, nameof(SectorInit));
                f.Prefix(type, "QueueDestroySector", me, nameof(SectorDestroy));
            }
            f.Prefix(Proc + "SectorsInfo", "QueueBlockingSector", me, nameof(SectorBlocking));

            // Encounter lifetime.
            f.Prefix(ProcServer, "SpawnEncounter", me, nameof(EncounterSpawn));
            f.Prefix(ProcServer, "DeleteEncounter", me, nameof(EncounterDeleteBegin));
            f.Postfix(ProcServer, "DeleteEncounter", me, nameof(EncounterDeleteEnd));
            f.Prefix(Enc, "TrySpawn", me, nameof(EncounterTrySpawn));
            f.Prefix(Enc, "Despawn", me, nameof(EncounterDespawn));

            // Antenna markers (server list changes) and trigger evaluation of the warping entities.
            f.Prefix(typeof(AntennaMarkersSessionComponent), "OnAntennaAdded", me, nameof(AntennaAdded));
            f.Prefix(typeof(AntennaMarkersSessionComponent), "OnAntennaRemoved", me, nameof(AntennaRemoved));
            f.Prefix(Triggers, "UpdateEntityInTrigger", me, nameof(TriggerBegin));
            f.Postfix(Triggers, "UpdateEntityInTrigger", me, nameof(TriggerEnd));

            // Havok cluster churn.
            f.Prefix(Havok, "CreateCluster", me, nameof(ClusterCreate));
            f.Prefix(Havok, "RemoveCluster", me, nameof(ClusterRemove));
            f.Prefix(Havok, "MigrateBodies", me, nameof(ClusterMigrate));
            f.Prefix(Havok, "ReorderClusters", me, nameof(ClusterReorder));

            // Simulation timing and the per-tick sample.
            f.Prefix(typeof(Scene), nameof(Scene.Tick), me, nameof(TickBegin), args: [typeof(bool)]);
            f.Postfix(typeof(Scene), nameof(Scene.Tick), me, nameof(TickEnd), args: [typeof(bool)]);
        });
    }

    // ---------------------------------------------------------------- lifecycle (plugin timer thread, 1 Hz)

    public static void Pump()
    {
        if (!Diag.On)
            return;
        try
        {
            if (!_started)
                Start();
            TailGameLog();
            DiagLog.Flush();
        }
        catch (Exception ex) { Log.Write($"Diagnostics pump failed: {ex.Message}"); }
    }

    private static void Start()
    {
        _started = true;
        try
        {
            string dll = typeof(TransitDiagnostics).Assembly.Location;
            string sha = File.Exists(dll) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(dll))) : "?";
            string version = typeof(TransitDiagnostics).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "?";
            DiagLog.Meta(System.Text.Json.JsonSerializer.Serialize(new
            {
                plugin = version, dllSha256 = sha, game = GameVersion.Describe(), pid = Environment.ProcessId,
                started = DateTime.Now.ToString("O"), gameLog = DiagLog.CurrentGameLog(), havokProbe = HavokProbeBuild,
            }));
            DiagLog.Event("diag.start", $"plugin={version} dll={sha[..Math.Min(12, sha.Length)]} havokProbe={HavokProbeBuild}");
            AppDomain.CurrentDomain.FirstChanceException += OnFirstChance;
            AppDomain.CurrentDomain.UnhandledException += OnUnhandled;
            Task.Run(() =>
            {
                DiagLog.Prune(keep: 20);
                if (SubspaceEnergy.DevArmed)   // developer evidence capture; players keep only the bounded session folders
                    DiagLog.PreservePrevious();
            });
        }
        catch (Exception ex) { Log.Write($"Diagnostics start failed: {ex.Message}"); }
    }

    public static void Stop()
    {
        if (!_started)
            return;
        AppDomain.CurrentDomain.FirstChanceException -= OnFirstChance;
        AppDomain.CurrentDomain.UnhandledException -= OnUnhandled;
        DiagLog.Event("diag.stop", $"ticks={DiagLog.Tick}");
        DiagLog.Flush();
        DiagLog.Summary(System.Text.Json.JsonSerializer.Serialize(new
        {
            ticks = DiagLog.Tick, sectorInit = _totInit, sectorDestroy = _totDestroy, sectorBlocking = _totBlocking,
            clusterOps = _totCluster, encounterEvents = _totEnc, antennaEvents = _totAntenna, slowTicks = _totSlow, hookFaults = _faults,
        }));
    }

    // Observes only: never marks the exception handled and never rethrows.
    private static void OnFirstChance(object? sender, System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs e)
    {
        if (e.Exception is not ArgumentOutOfRangeException || Interlocked.Exchange(ref _chanceBusy, 1) == 1)
            return;
        try
        {
            string stack = new StackTrace(1, false).ToString();
            if (stack.Contains("Replication", StringComparison.Ordinal))
                DiagLog.Violation("replication-exception", $"{e.Exception.Message}\n{stack}");
        }
        catch { }
        finally { Volatile.Write(ref _chanceBusy, 0); }
    }

    private static void OnUnhandled(object? sender, UnhandledExceptionEventArgs e) =>
        DiagLog.Violation("unhandled-exception", e.ExceptionObject?.ToString() ?? "?");

    // Game log lines that matter, with the tick the plugin had reached when it saw them (within 1 s).
    private static void TailGameLog()
    {
        try
        {
            _logPath ??= DiagLog.CurrentGameLog();
            if (_logPath == null)
                return;
            using var fs = new FileStream(_logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length <= _logPos)
                return;
            fs.Seek(_logPos, SeekOrigin.Begin);
            using var reader = new StreamReader(fs);
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                bool assertion = line.Contains("Assertion Failure", StringComparison.Ordinal);
                if (!assertion && !line.Contains("Antenna marker positions", StringComparison.Ordinal)
                    && !line.Contains("Exception raised during NetworkStory", StringComparison.Ordinal)
                    && !line.Contains("[Crash Handler]: A fatal", StringComparison.Ordinal))
                    continue;
                string text = line.Length > 300 ? line[..300] : line;
                DiagLog.Event("gamelog", text);
                DiagLog.Violation(assertion ? "assertion" : "gamelog-fault", text);
            }
            _logPos = fs.Position;
        }
        catch (IOException) { }
    }

    // ---------------------------------------------------------------- hooks (never throw)

    private static void Fault(string where, Exception ex)
    {
        if (Interlocked.Increment(ref _faults) <= 5)
            Log.Write($"Diagnostics hook {where} failed (ignored): {ex.GetType().Name}: {ex.Message}");
    }

    private static string Layer(object sectors) =>
        $"{sectors.GetType().Name}/{SectorSize(sectors)}";

    private static string SectorSize(object sectors) =>
        sectors.GetType().GetField("SectorSize", BindingFlags.Public | BindingFlags.Instance)?.GetValue(sectors)?.ToString() ?? "?";

    private static void Sector(string kind, ref int secCounter, ref long total, object sectors, Vector3I id)
    {
        try
        {
            Interlocked.Increment(ref secCounter);
            Interlocked.Increment(ref total);
            if (Warping)
                DiagLog.Event(kind, $"{Layer(sectors)} {id}", _cur.IsEmpty ? "" : _cur.ToString(), 1);
        }
        catch (Exception ex) { Fault(kind, ex); }
    }

    private static void SectorInit(object __instance, Vector3I id) => Sector("sector.init", ref _secInit, ref _totInit, __instance, id);
    private static void SectorDestroy(object __instance, Vector3I id) => Sector("sector.destroy", ref _secDestroy, ref _totDestroy, __instance, id);
    private static void SectorBlocking(object __instance, Vector3I id) => Sector("sector.blocking", ref _secBlocking, ref _totBlocking, __instance, id);

    private static void Encounter(string kind, string detail)
    {
        try
        {
            Interlocked.Increment(ref _totEnc);
            DiagLog.Event(kind, detail);
        }
        catch (Exception ex) { Fault(kind, ex); }
    }

    private static string ArgId(object[] args) => args.Length > 0 ? args[^1]?.ToString() ?? "?" : "?";
    private static void EncounterSpawn(object[] __args) => Encounter("enc.spawn", ArgId(__args));
    private static void EncounterDeleteBegin(object[] __args)
    {
        _deleting = ArgId(__args);
        Encounter("enc.delete", _deleting);
    }
    private static void EncounterDeleteEnd() => _deleting = null;
    private static void EncounterTrySpawn() => Encounter("enc.tryspawn", "");
    // A Despawn outside DeleteEncounter is the stale-spawn path: the entity finished spawning after its encounter was removed.
    // The spawned entity id is recorded so a later PendingEntitiesForClose assertion can be matched to it.
    private static void EncounterDespawn(Keen.VRage.Core.Game.GameSystems.ProceduralGeneration.ProceduralSpaceEncounter encounter)
    {
        try
        {
            Interlocked.Increment(ref _totEnc);
            var spawned = encounter?.SpawnedEntity.Entity;
            DiagLog.Event("enc.despawn", (_deleting != null ? $"via=delete {_deleting}" : "via=stale-spawn") +
                (spawned != null ? $" entity={spawned.DebugName}" : " entity=none"), spawned?.DEntity.ToString() ?? "");
        }
        catch (Exception ex) { Fault("enc.despawn", ex); }
    }

    private static void Antenna(string kind, Entity entity)
    {
        try
        {
            Interlocked.Increment(ref _totAntenna);
            DiagLog.Event(kind, $"{entity.DebugName} server={ServerMarkers()}",
                entity.DEntity.ToString());
        }
        catch (Exception ex) { Fault(kind, ex); }
    }

    private static void AntennaAdded(Entity entity) => Antenna("antenna.add", entity);
    private static void AntennaRemoved(Entity entity) => Antenna("antenna.remove", entity);

    // UpdateEntityInTrigger runs on job threads for every entity-trigger pair. Idle: one volatile read.
    private static void TriggerBegin(DEntity entity, object trigger)
    {
        var watch = _watch;
        if (watch == null)
            return;
        try
        {
            foreach (var w in watch)
            {
                if (w != entity)
                    continue;
                _cur = entity;
                string name = TriggerNames.GetValue(trigger, t =>
                    t.GetType().GetMethod("GetFinalDebugName", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)?.Invoke(t, null)?.ToString() ?? t.GetType().Name);
                Evals.AddOrUpdate($"{name}@{entity}", 1, (_, n) => n + 1);
                return;
            }
        }
        catch (Exception ex) { Fault("TriggerBegin", ex); }
    }

    private static void TriggerEnd() => _cur = default;

    private static void Cluster(string kind, ref int window)
    {
        try
        {
            Interlocked.Increment(ref window);
            Interlocked.Increment(ref _totCluster);
            if (Warping)
                DiagLog.Event(kind, "", "", 1);
        }
        catch (Exception ex) { Fault(kind, ex); }
    }

    /// <summary>Havok physics-region migrations seen so far (I4 diagnostics: a tolerated excursion logs the count around it).</summary>
    public static long MigrationCount => Interlocked.Read(ref _totMigrate);

    private static void ClusterCreate() => Cluster("havok.create", ref _clCreate);
    private static void ClusterRemove() => Cluster("havok.remove", ref _clRemove);
    // Phase 6B: only the bool argument is bound; the cluster records and the body span are internal (and a span cannot
    // be boxed), so the members' cluster indices are logged by the Havok probe instead (havok.motion clusters=[...]).
    private static void ClusterMigrate(bool triggeredByMovement)
    {
        try
        {
            if (Warping)
                DiagLog.Event("havok.migrate-args", $"triggeredByMovement={triggeredByMovement} transit={SubspaceTransit.State} phase={SubspaceTransit.Phase}");
        }
        catch (Exception ex) { Fault("havok.migrate-args", ex); }
        Cluster("havok.migrate", ref _clMigrate);
        Interlocked.Increment(ref _totMigrate);
        if (Warping)
            AssemblyProbe.Migrated();   // Phase 6B: deviation followed a migration by 12-14 ticks in both runs
    }
    private static void ClusterReorder() => Cluster("havok.reorder", ref _clReorder);

    private static bool IsServer(Scene scene) => Sessions.Server is { } s && ReferenceEquals(s.Scene, scene);

    private static void TickBegin(Scene __instance)
    {
        try { if (IsServer(__instance)) _tickStart = Stopwatch.GetTimestamp(); }
        catch (Exception ex) { Fault("TickBegin", ex); }
    }

    private static void TickEnd(Scene __instance)
    {
        try
        {
            if (!IsServer(__instance))
                return;
            double ms = Stopwatch.GetElapsedTime(_tickStart).TotalMilliseconds;
            long tick = ++DiagLog.Tick;
            _winTicks++;
            _winSum += ms;
            _winMax = Math.Max(_winMax, ms);
            EnduranceMonitor.Tick(ms);   // Phase 6.5-7: frame timing of an endurance leg
            if (ms > SlowTickMs)
            {
                _totSlow++;
                DiagLog.Event("tick.slow", string.Create(CultureInfo.InvariantCulture, $"{ms:F1} ms generator={SubspaceGenerator.LastTickMs:F2} ms"), "", (long)ms);   // B7: the generator hook runs inside this window
            }
            UpdateWatch();
            SampleMarkers();
            if (Stopwatch.GetElapsedTime(_winStart).TotalSeconds >= 1)
                EmitStat();
        }
        catch (Exception ex) { Fault("TickEnd", ex); }
    }

    private static void UpdateWatch()
    {
        object? run = _runField!.GetValue(null);
        if (ReferenceEquals(run, _lastRun))
            return;
        _lastRun = run;
        if (run == null)
        {
            _watch = null;
            _graceUntil = DiagLog.Tick + WarpGraceTicks;
            DiagLog.Event("warp.end", "");
            return;
        }
        var type = run.GetType();
        DEntity Get(string field) => ((Entity?)type.GetField(field)?.GetValue(run))?.DEntity ?? default;
        var ents = new[] { Get("Grid"), Get("Cockpit"), Get("Character") };
        _watch = ents;
        DiagLog.Event("warp.begin", $"level={type.GetField("Level")?.GetValue(run)} cockpit={ents[1]} character={ents[2]}", ents[0].ToString());
    }

    private static int ActiveCount(object? component, FieldInfo? holderField)
    {
        object? markers = component == null || holderField == null ? null : holderField.GetValue(component);
        object? list = markers?.GetType().GetProperty("ActiveMarkers")?.GetValue(markers);
        return list is System.Collections.ICollection c ? c.Count : -1;
    }

    // TryGet: components may not exist yet during world load (Get<T> asserts).
    private static int ServerMarkers() => ActiveCount(Sessions.Server?.TryGet<AntennaMarkersSessionComponent>(), _serverMarkers);
    private static int ClientMarkers() => ActiveCount(Sessions.Client?.TryGet<GPSMarkerRenderSessionComponent>(), _clientMarkers);

    // Server list versus the client's replicated list, compared every tick. Divergence for DivergeTicks in a row is a violation.
    private static void SampleMarkers()
    {
        int server = ServerMarkers();
        int client = ClientMarkers();
        if (server != _lastServer || client != _lastClient)
        {
            _lastServer = server;
            _lastClient = client;
            DiagLog.Event("marker.count", $"server={server} client={client}", "", server - client);
        }
        _divergedFor = server >= 0 && client >= 0 && server != client ? _divergedFor + 1 : 0;
        if (_divergedFor == DivergeTicks)
            DiagLog.Violation("marker-divergence", $"server={server} client={client} for {DivergeTicks} ticks");
    }

    private static void EmitStat()
    {
        double avg = _winTicks > 0 ? _winSum / _winTicks : 0;
        string evals = string.Join(",", Evals.Select(kv => $"{kv.Key}={kv.Value}"));
        Evals.Clear();
        bool active = Warping || SubspaceTransit.State != TransitState.Idle || RouteProbe.Route != null || HeadingLock.Active || _secInit + _secDestroy + _secBlocking + _clCreate + _clRemove + _clMigrate + _clReorder > 0;
        if (active || DiagLog.Tick % 600 < _winTicks)
            DiagLog.Event("tick.stat", string.Create(CultureInfo.InvariantCulture,
                $"ticks={_winTicks} avg={avg:F2} max={_winMax:F2} init={_secInit} destroy={_secDestroy} blocking={_secBlocking} " +
                $"cl+={_clCreate} cl-={_clRemove} migrate={_clMigrate} reorder={_clReorder} warp={_watch != null} " +
                $"transit=[{SubspaceTransit.Stat()}] route=[{RouteProbe.Stat()}] heading=[{HeadingLock.Stat()}] triggers=[{evals}]"), "", _winTicks);
        _winStart = Stopwatch.GetTimestamp();
        _winTicks = 0;
        _winSum = _winMax = 0;
        _secInit = _secDestroy = _secBlocking = _clCreate = _clRemove = _clMigrate = _clReorder = 0;
    }
}
