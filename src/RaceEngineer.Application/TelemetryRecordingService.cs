using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using System.Threading.Channels;
using RaceEngineer.Core;

namespace RaceEngineer.Application;

/// <summary>
/// Records real iRacing telemetry without blocking the SDK capture loop. A compact
/// position stream is retained at capture rate and a sanitized strategy snapshot
/// is retained at 4 Hz for later deterministic demo/replay tests.
/// </summary>
public sealed class TelemetryRecordingService : IAsyncDisposable
{
    public const string SchemaVersion = "race-engineer-telemetry-v2";
    public const int StrategyRateHz = 4;
    public static readonly TimeSpan SegmentDuration = TimeSpan.FromMinutes(5);

    private readonly string _recordingsDirectory;
    private readonly object _gate = new();
    private readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);
    private Channel<RecordItem>? _channel;
    private Task? _writerTask;
    private bool _isArmed;
    private long _lastStrategyTimestamp;
    private long _lastSnapshotUtcTicks;
    private long _positionFrames;
    private long _strategyFrames;
    private long _droppedFrames;
    private string? _sessionDirectory;
    private string? _lastError;

    public TelemetryRecordingService(string recordingsDirectory)
    {
        _recordingsDirectory = recordingsDirectory;
    }

    public bool IsArmed { get { lock (_gate) return _isArmed; } }
    public bool HasStartedWriting => Volatile.Read(ref _positionFrames) > 0;
    public long PositionFrames => Volatile.Read(ref _positionFrames);
    public long StrategyFrames => Volatile.Read(ref _strategyFrames);
    public long DroppedFrames => Volatile.Read(ref _droppedFrames);
    public string? SessionDirectory { get { lock (_gate) return _sessionDirectory; } }
    public string? LastError { get { lock (_gate) return _lastError; } }

    public void Start()
    {
        lock (_gate)
        {
            if (_isArmed) return;
            _channel = Channel.CreateBounded<RecordItem>(new BoundedChannelOptions(2048)
            {
                SingleReader = true,
                SingleWriter = true,
                FullMode = BoundedChannelFullMode.Wait
            });
            _sessionDirectory = null;
            _lastError = null;
            _lastStrategyTimestamp = 0;
            _lastSnapshotUtcTicks = 0;
            Interlocked.Exchange(ref _positionFrames, 0);
            Interlocked.Exchange(ref _strategyFrames, 0);
            Interlocked.Exchange(ref _droppedFrames, 0);
            _isArmed = true;
            _writerTask = WriteLoopAsync(_channel.Reader);
        }
    }

    public void Observe(RaceSnapshot snapshot)
    {
        Channel<RecordItem>? channel;
        lock (_gate)
        {
            if (!_isArmed || snapshot.IsSimulated || !snapshot.IsConnected) return;
            channel = _channel;
        }

        var snapshotTicks = snapshot.Timestamp.UtcTicks;
        if (Interlocked.Exchange(ref _lastSnapshotUtcTicks, snapshotTicks) == snapshotTicks)
            return;

        var now = Stopwatch.GetTimestamp();
        var previous = Volatile.Read(ref _lastStrategyTimestamp);
        var strategyInterval = Stopwatch.Frequency / StrategyRateHz;
        var includeStrategy = previous == 0 || now - previous >= strategyInterval;
        if (includeStrategy)
            Interlocked.Exchange(ref _lastStrategyTimestamp, now);

        if (channel is null || !channel.Writer.TryWrite(new(snapshot, includeStrategy)))
            Interlocked.Increment(ref _droppedFrames);
    }

    public async Task StopAsync()
    {
        Task? writerTask;
        lock (_gate)
        {
            if (!_isArmed) return;
            _isArmed = false;
            _channel?.Writer.TryComplete();
            writerTask = _writerTask;
            _channel = null;
            _writerTask = null;
        }

        if (writerTask is not null)
            await writerTask.ConfigureAwait(false);
    }

    private async Task WriteLoopAsync(ChannelReader<RecordItem> reader)
    {
        RecordingWriters? writers = null;
        RecordingManifest? manifest = null;
        try
        {
            await foreach (var item in reader.ReadAllAsync().ConfigureAwait(false))
            {
                if (writers is null)
                {
                    var directory = CreateSessionDirectory(item.Snapshot);
                    lock (_gate) _sessionDirectory = directory;
                    manifest = RecordingManifest.Started(item.Snapshot);
                    await WriteManifestAsync(directory, manifest).ConfigureAwait(false);
                    writers = OpenSegment(directory, 1, item.Snapshot.Timestamp);
                }
                else if (item.Snapshot.Timestamp - writers.StartedAt >= SegmentDuration)
                {
                    await writers.DisposeAsync().ConfigureAwait(false);
                    writers = OpenSegment(SessionDirectory!, writers.Index + 1, item.Snapshot.Timestamp);
                }

                await JsonSerializer.SerializeAsync(writers.PositionStream,
                    PositionFrame.From(item.Snapshot), _json).ConfigureAwait(false);
                await writers.PositionStream.WriteAsync("\n"u8.ToArray()).ConfigureAwait(false);
                Interlocked.Increment(ref _positionFrames);

                if (item.IncludeStrategy)
                {
                    await JsonSerializer.SerializeAsync(writers.StrategyStream,
                        Sanitize(item.Snapshot), _json).ConfigureAwait(false);
                    await writers.StrategyStream.WriteAsync("\n"u8.ToArray()).ConfigureAwait(false);
                    Interlocked.Increment(ref _strategyFrames);
                }
            }
        }
        catch (Exception ex)
        {
            lock (_gate) _lastError = ex.Message;
        }
        finally
        {
            try
            {
                if (writers is not null) await writers.DisposeAsync().ConfigureAwait(false);
                if (manifest is not null && SessionDirectory is string directory)
                {
                    await WriteManifestAsync(directory, manifest with
                    {
                        FinishedAtUtc = DateTimeOffset.UtcNow,
                        PositionFrames = PositionFrames,
                        StrategyFrames = StrategyFrames,
                        DroppedFrames = DroppedFrames
                    }).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                lock (_gate) _lastError ??= ex.Message;
            }
        }
    }

    private string CreateSessionDirectory(RaceSnapshot snapshot)
    {
        Directory.CreateDirectory(_recordingsDirectory);
        var track = string.Concat(snapshot.TrackCode.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_')).Trim('_');
        if (string.IsNullOrWhiteSpace(track)) track = "unknown-track";
        var baseName = $"{DateTimeOffset.Now:yyyyMMdd-HHmmss}_{track}";
        var directory = Path.Combine(_recordingsDirectory, baseName);
        for (var suffix = 2; Directory.Exists(directory); suffix++)
            directory = Path.Combine(_recordingsDirectory, $"{baseName}-{suffix}");
        Directory.CreateDirectory(directory);
        return directory;
    }

    private RecordingWriters OpenSegment(string directory, int index, DateTimeOffset startedAt)
    {
        FileStream Open(string kind) => new(Path.Combine(directory, $"segment-{index:000}-{kind}.jsonl.gz"),
            FileMode.CreateNew, FileAccess.Write, FileShare.Read, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var positions = new GZipStream(Open("positions"), CompressionLevel.Fastest);
        var strategy = new GZipStream(Open("strategy"), CompressionLevel.Fastest);
        return new(index, startedAt, positions, strategy);
    }

    private async Task WriteManifestAsync(string directory, RecordingManifest manifest)
    {
        var path = Path.Combine(directory, "manifest.json");
        await using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read,
            16 * 1024, FileOptions.Asynchronous);
        await JsonSerializer.SerializeAsync(stream, manifest, new JsonSerializerOptions(_json) { WriteIndented = true }).ConfigureAwait(false);
    }

    private static RaceSnapshot Sanitize(RaceSnapshot snapshot) => snapshot with
    {
        RawSessionInfo = "",
        ActiveDriverUserId = null,
        ActiveDriverName = "Driver",
        PlayerTeamId = null,
        PlayerTeamName = "",
        Opponents = snapshot.Opponents.Select(opponent => opponent with
        {
            DriverUserId = null,
            DriverName = null,
            TeamId = null,
            TeamName = null
        }).ToArray()
    };

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    private sealed record RecordItem(RaceSnapshot Snapshot, bool IncludeStrategy);

    private sealed record PositionFrame(
        DateTimeOffset Timestamp, double? SessionTimeSeconds, int PlayerCarIndex, int Lap,
        double LapDistance, double? SpeedMs, int? TrackSurface, bool OnPitRoad,
        IReadOnlyList<CarPositionFrame> Cars, double? Brake, bool? BrakeAbsActive, int SessionFlags)
    {
        public static PositionFrame From(RaceSnapshot snapshot) => new(
            snapshot.Timestamp, snapshot.SessionTimeSeconds, snapshot.PlayerCarIndex, snapshot.Lap,
            snapshot.LapDistance, snapshot.SpeedMs, snapshot.TrackSurface, snapshot.OnPitRoad,
            snapshot.Opponents.Select(car => new CarPositionFrame(
                car.CarIndex, car.Lap, car.LapDistance, car.TrackSurface, car.OnPitRoad,
                car.Position, car.ClassPosition, car.ClassId)).ToArray(),
            snapshot.Brake, snapshot.BrakeAbsActive, snapshot.SessionFlags);
    }

    private sealed record CarPositionFrame(
        int CarIndex, int Lap, double LapDistance, int? TrackSurface, bool OnPitRoad,
        int Position, int ClassPosition, int? ClassId);

    private sealed record RecordingManifest(
        string SchemaVersion, DateTimeOffset StartedAtUtc, DateTimeOffset? FinishedAtUtc,
        string TrackName, string TrackCode, string TrackConfigName, string SessionType,
        int? SessionId, int? SubSessionId, int PositionRateHz, int StrategyRateHz,
        long PositionFrames, long StrategyFrames, long DroppedFrames,
        string Privacy)
    {
        public static RecordingManifest Started(RaceSnapshot snapshot) => new(
            TelemetryRecordingService.SchemaVersion, DateTimeOffset.UtcNow, null,
            snapshot.TrackName, snapshot.TrackCode, snapshot.TrackConfigName, snapshot.SessionType,
            snapshot.SessionId, snapshot.SubSessionId, TelemetryCaptureService.CaptureRateHz,
            TelemetryRecordingService.StrategyRateHz, 0, 0, 0,
            "Local only. API keys, audio, raw SessionInfo, driver names and account/team identifiers are excluded.");
    }

    private sealed class RecordingWriters(
        int index, DateTimeOffset startedAt, GZipStream positionStream, GZipStream strategyStream) : IAsyncDisposable
    {
        public int Index { get; } = index;
        public DateTimeOffset StartedAt { get; } = startedAt;
        public GZipStream PositionStream { get; } = positionStream;
        public GZipStream StrategyStream { get; } = strategyStream;

        public async ValueTask DisposeAsync()
        {
            await PositionStream.DisposeAsync().ConfigureAwait(false);
            await StrategyStream.DisposeAsync().ConfigureAwait(false);
        }
    }
}
