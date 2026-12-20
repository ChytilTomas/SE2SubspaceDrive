using System.Diagnostics;
using System.Globalization;
using Keen.VRage.Core;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Voxels.Components;
using Keen.VRage.Voxels.Storage;
using Keen.VRage.Voxels.Storage.Streamables;
using SE2Core;
using V = SE2SubspaceDrive.ChunkCoverage.V;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// One voxel body's own data read along a route segment's corridor (<see cref="VoxelCorridor"/>), for a Low-precision hit the
/// precise physics query could neither confirm nor clear. Engine semantics (4.1.1.97):
/// <list type="bullet">
/// <item>Data: <c>IStorage.ReadRange</c> at LOD 0 with the physics flags (VoxelPhysicsComponent.ReadStorageSlice: ForPhysics,
/// TrimSmallRemovals, ContentChecked; Empty/FullContent flags mean a uniform box left unfilled). Content 0..255, solid from the iso
/// level 127 (VoxelConstants). <c>IStorage.Intersect</c> never returns a false negative, so Disjoint skips a node.</item>
/// <item>Streaming: the storage range is pinned with a loading tracker (<c>PerformPinRequest</c>, as the engine's own Medium preload)
/// and read only after its loading task completed; a faulted load or a timeout is Unknown, never clear.</item>
/// <item>Threads: pin and transform on the tick thread; the read runs on a worker thread (storage reads take the storage's reader lock;
/// the engine reads storage from worker tasks for physics). Pins are released only after the worker finished.</item>
/// <item>Cache: the result belongs to its segment (one transit, one corridor). A storage change overlapping the pinned range marks it
/// stale, and it is read again.</item>
/// </list>
/// </summary>
internal sealed class VoxelCheck
{
    public const double Timeout = 2.0;              // s from start to result (load + read); then Unknown
    private static readonly TimeSpan ReadLimit = TimeSpan.FromSeconds(1.5);

    public readonly VoxelStorageComponentBase Storage;
    public readonly double From, To;                // route distances of the checked corridor
    private readonly (V Min, V Max) _start, _target;
    private readonly V _dir;
    private readonly double _startedAt;
    private VoxelCorridor.Frame? _frame;
    private ((int X, int Y, int Z) Min, (int X, int Y, int Z) Max)? _region;
    private IStorage? _storage;
    private Disposable.PooledToken? _pins;
    private VoxelResourceLoading? _loading;
    private Keen.VRage.Library.Threading.Task _wait;
    private bool _waiting;                          // a loading task was collected and must complete before the read
    private System.Threading.Tasks.Task<VoxelCorridor.Result>? _job;
    private long _t0, _tLoaded;
    private volatile bool _dirty, _cancel;
    private bool _released;

    public VoxelCorridor.Result? Result { get; private set; }
    public VoxelVerdict? Verdict => Result?.Verdict;
    public bool Done => Result != null;
    public bool Stale => !VoxelCorridor.Reusable(Verdict, _dirty);
    public double LoadMs { get; private set; }
    public double ReadMs { get; private set; }
    public string Body => Storage.Entity?.DEntity.ToString() ?? "?";

    public VoxelCheck(VoxelStorageComponentBase storage, BoundingBoxD target, BoundingBoxD start, Vector3D dir, double from, double to, double now)
    {
        Storage = storage;
        From = from;
        To = to;
        _start = (P(start.Min), P(start.Max));
        _target = (P(target.Min), P(target.Max));
        _dir = P(dir);
        _startedAt = now;
        _t0 = Stopwatch.GetTimestamp();
        try
        {
            _storage = storage.Storage;
            _frame = FrameOf(storage);
            var size = _storage.Size;
            _region = VoxelCorridor.Region(_start, _dir, to - from, _target, _frame, (size.X, size.Y, size.Z));
            if (_region is not { } r)
            {
                Finish(new(VoxelVerdict.Clear, double.NaN, 0, 0, 0, 0, "corridor misses the body's bounds or storage"));
                return;
            }
            _storage.RangeChanged += OnRangeChanged;
            if (_storage is IStreamableVoxelResource streamable)
            {
                _loading = VoxelResourceLoading.Borrow("SubspaceRouteVoxel");
                _pins = streamable.PerformPinRequest(0, new BoundingBoxI(I(r.Min), I(r.Max)), _loading,
                    StreamableRequestFlags.Content | StreamableRequestFlags.ReadOnlyHint);
                _wait = _loading.Wait();
                _waiting = true;
            }
        }
        catch (Exception ex)
        {
            Finish(Unknown($"start failed {ex.GetType().Name}: {ex.Message}"));
        }
    }

    /// <summary>World to storage samples, measured through the engine's own transform (WorldToStoragePosition without the floor).</summary>
    private static VoxelCorridor.Frame FrameOf(VoxelStorageComponentBase storage)
    {
        var t = storage.ComputeCenteredTransform();
        double size = storage.VoxelSize;
        var o = WorldTransform.TransformInv(Vector3D.Zero, t) / size;
        var x = WorldTransform.TransformInv(new Vector3D(1, 0, 0), t) / size - o;
        var y = WorldTransform.TransformInv(new Vector3D(0, 1, 0), t) / size - o;
        var z = WorldTransform.TransformInv(new Vector3D(0, 0, 1), t) / size - o;
        return new([x.X, y.X, z.X, x.Y, y.Y, z.Y, x.Z, y.Z, z.Z], P(o), size);
    }

    /// <summary>Tick thread: advance load → read → result. Returns true once, when the result arrives.</summary>
    public bool Poll(double now)
    {
        if (Done)
            return false;
        if (now - _startedAt > Timeout)
        {
            _cancel = true;
            Finish(Unknown(_job == null ? "voxel data not loaded in time" : "voxel read not finished in time"));
            return true;
        }
        if (_job == null)
        {
            if (_waiting && !_wait.IsCompleted)
                return false;
            try { if (_waiting) _wait.GetAwaiter().GetResult(); }
            catch (Exception ex)
            {
                Finish(Unknown($"voxel loading failed {ex.GetType().Name}"));
                return true;
            }
            _tLoaded = Stopwatch.GetTimestamp();
            LoadMs = Stopwatch.GetElapsedTime(_t0, _tLoaded).TotalMilliseconds;
            var source = new StorageSource(_storage!);
            var frame = _frame!;
            var (start, target, dir, length) = (_start, _target, _dir, To - From);
            var watch = Stopwatch.StartNew();
            _job = System.Threading.Tasks.Task.Run(() => VoxelCorridor.Check(start, dir, length, target, frame, source,
                () => watch.Elapsed > ReadLimit, cancelled: () => _cancel));
            return false;
        }
        if (!_job.IsCompleted)
            return false;
        ReadMs = Stopwatch.GetElapsedTime(_tLoaded).TotalMilliseconds;
        Finish(_job.IsFaulted ? Unknown($"voxel read failed {_job.Exception?.InnerException?.GetType().Name}: {_job.Exception?.InnerException?.Message}") :
            _dirty ? Unknown("voxel data changed during the read") : _job.Result);
        return true;
    }

    private void Finish(VoxelCorridor.Result result) => Result = result;

    private static VoxelCorridor.Result Unknown(string why) => new(VoxelVerdict.Unknown, double.NaN, 0, 0, 0, 0, why);

    private void OnRangeChanged(Vector3I min, Vector3I max, StorageDataTypeFlags flags, StorageChangeSignalSource source)
    {
        if (_region is { } r && flags.HasFlag(StorageDataTypeFlags.Content) && VoxelCorridor.Overlaps((min.X, min.Y, min.Z), (max.X, max.Y, max.Z), r.Min, r.Max))
            _dirty = true;
    }

    /// <summary>Release pins and the change subscription; false while the worker still reads (call again later).</summary>
    public bool Release()
    {
        _cancel = true;
        if (_released)
            return true;
        if (_job is { IsCompleted: false })
            return false;
        _released = true;
        try
        {
            if (_storage != null && _region != null)
                _storage.RangeChanged -= OnRangeChanged;
            _pins?.Dispose();
            _loading?.Dispose();
        }
        catch (Exception ex) { Log.Write($"Route probe: voxel check release failed: {ex.Message}"); }
        return true;
    }

    public string Describe() => Result is not { } r ? "checking" : string.Create(CultureInfo.InvariantCulture,
        $"{r.Verdict} ({r.Why}) rockAt={(double.IsNaN(r.RockAt) ? "-" : (From + r.RockAt).ToString("F0", CultureInfo.InvariantCulture))} corridorSamples={r.Samples} read={r.Read} nodes={r.Nodes} leaves={r.Leaves} loadMs={LoadMs:F1} readMs={ReadMs:F1} storage={_storage?.GetType().Name} voxel={Storage.VoxelSize:F2}m region={(_region is { } g ? $"{g.Min}-{g.Max}" : "none")}");

    private static V P(in Vector3D v) => new(v.X, v.Y, v.Z);
    private static Vector3I I((int X, int Y, int Z) v) => new(v.X, v.Y, v.Z);

    /// <summary>LOD 0 reads of one storage (worker thread).</summary>
    private sealed class StorageSource(IStorage storage) : IVoxelSource
    {
        private readonly Vector3I _size = storage.Size;

        public (int X, int Y, int Z) Size => (_size.X, _size.Y, _size.Z);

        public bool MayContainRock((int X, int Y, int Z) min, (int X, int Y, int Z) max) =>
            storage.Intersect(new BoundingBoxI(I(min), new Vector3I(max.X + 1, max.Y + 1, max.Z + 1)), 0) != ContainmentType.Disjoint;

        public bool Read((int X, int Y, int Z) min, (int X, int Y, int Z) max, byte[] content, out byte? uniform)
        {
            var size = new Vector3I(max.X - min.X + 1, max.Y - min.Y + 1, max.Z - min.Z + 1);
            var data = new StorageData(size, StorageDataTypeFlags.Content, sanitizeData: true, "SubspaceRouteVoxel");
            try
            {
                var flags = VoxelRequestFlags.ForPhysics | VoxelRequestFlags.ContentChecked | VoxelRequestFlags.TrimSmallRemovals;
                storage.ReadRange(ref data, StorageDataTypeFlags.Content, 0, I(min), I(max), ref flags);
                uniform = flags.HasFlag(VoxelRequestFlags.EmptyContent) ? (byte)0 : flags.HasFlag(VoxelRequestFlags.FullContent) ? (byte)255 : null;
                if (uniform == null)
                    data.AllContent.CopyTo(content);
                return true;
            }
            finally
            {
                data.Dispose();
            }
        }
    }
}
