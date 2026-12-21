using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using RaceEngineer.Core;

namespace RaceEngineer.Application;

/// <summary>Bounded, sequential 1x playback of sanitized strategy recordings.</summary>
public sealed class DemoTelemetrySource : ITelemetrySource
{
    private readonly object _gate = new();
    private readonly Func<TimeSpan> _clock;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly string? _recordingDirectory;
    private readonly ITelemetrySource _generated = new SimulatedTelemetrySource();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private StreamReader? _reader;
    private string[] _files = [];
    private int _fileIndex;
    private int _generation;
    private bool _replay;
    private RaceSnapshot? _next;
    private RaceSnapshot? _current;
    private DateTimeOffset _recordingStart;
    private DateTimeOffset _playbackStart;
    private TimeSpan _clockStart;
    private TimeSpan _offset;
    private TimeSpan _duration;
    private bool _paused;
    private readonly List<(DateTimeOffset Start, int FileIndex)> _segments = [];

    public DemoTelemetrySource(string? recordingDirectory = null, Func<TimeSpan>? clock = null,
        Func<DateTimeOffset>? utcNow = null)
    {
        _recordingDirectory = recordingDirectory ?? FindBundledRecording();
        _clock = clock ?? (() => Stopwatch.GetElapsedTime(0));
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public bool ReplayEnabled { get { lock (_gate) return _replay; } }
    public string Name => ReplayEnabled ? "Recorded iRacing replay (1x)" : "Generated demo";
    public bool IsConnected => true;
    public (TimeSpan Position, TimeSpan Duration, bool Paused) Playback
    {
        get { lock (_gate) return (TimeSpan.FromTicks(Math.Clamp(Elapsed.Ticks, 0, _duration.Ticks)), _duration, _paused); }
    }
    private TimeSpan Elapsed => _offset + (_paused ? TimeSpan.Zero : _clock() - _clockStart);

    public void SetPaused(bool paused)
    {
        lock (_gate)
        {
            if (!_replay || paused == _paused) return;
            _offset = Elapsed;
            _clockStart = _clock();
            _paused = paused;
            if (!paused) _playbackStart = _utcNow() - _offset;
        }
    }

    public void Seek(TimeSpan position)
    {
        lock (_gate)
        {
            if (!_replay) return;
            position = TimeSpan.FromTicks(Math.Clamp(position.Ticks, 0, _duration.Ticks));
            var target = _recordingStart + position;
            var segment = _segments.LastOrDefault(item => item.Start <= target);
            CloseRecording();
            _fileIndex = segment.FileIndex;
            _next = ReadNext();
            while (_next is not null && _next.Timestamp <= target)
            {
                _current = _next;
                _next = ReadNext();
            }
            _offset = position;
            _clockStart = _clock();
            _playbackStart = _utcNow() - position;
            _generation++; // Every seek is a separate analytics session, even within the same lap.
        }
    }

    public void SelectReplay(bool enabled)
    {
        lock (_gate)
        {
            if (enabled == _replay) return;
            if (enabled) OpenRecording(); // A missing/corrupt recording leaves the previous choice intact.
            else CloseRecording();
            _generation++;
            _replay = enabled;
        }
    }

    public ValueTask<RaceSnapshot?> ReadAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (!_replay)
            {
                var generated = _generated.ReadAsync(cancellationToken).GetAwaiter().GetResult();
                return ValueTask.FromResult(generated is null ? null : generated with
                {
                    SessionName = $"{generated.SessionName} / demo-{_generation}"
                });
            }
            var elapsed = Elapsed;
            while (_next is not null && _next.Timestamp - _recordingStart <= elapsed)
            {
                _current = _next;
                _next = ReadNext();
            }
            if (_current is null) return ValueTask.FromResult<RaceSnapshot?>(null);
            var timestamp = _playbackStart + (_current.Timestamp - _recordingStart);
            return ValueTask.FromResult<RaceSnapshot?>(_current with
            {
                // Replays cannot record themselves or execute live pit commands.
                IsSimulated = true,
                IsReplay = true,
                Timestamp = timestamp,
                DataAge = _current.DataAge > _utcNow() - timestamp ? _current.DataAge : _utcNow() - timestamp,
                SessionName = $"{_current.SessionName} / recorded-replay-{_generation}"
            });
        }
    }

    private void OpenRecording()
    {
        if (_recordingDirectory is null || !Directory.Exists(_recordingDirectory))
            throw new DirectoryNotFoundException("The bundled real iRacing recording directory was not found.");
        _files = Directory.GetFiles(_recordingDirectory, "*-strategy.jsonl.gz").Order(StringComparer.Ordinal).ToArray();
        if (_files.Length == 0) throw new InvalidDataException("No strategy recording segments were found.");
        CloseRecording();
        _fileIndex = 0;
        try
        {
            _next = ReadNext() ?? throw new InvalidDataException("The recording has no complete strategy frames.");
            _recordingStart = _next.Timestamp;
            BuildSegmentIndex();
            _offset = TimeSpan.Zero;
            _paused = false;
            _playbackStart = _utcNow();
            _clockStart = _clock();
        }
        catch { CloseRecording(); throw; }
    }

    private void BuildSegmentIndex()
    {
        _segments.Clear();
        var end = _recordingStart;
        for (var index = 0; index < _files.Length; index++)
        {
            using var reader = new StreamReader(new GZipStream(File.OpenRead(_files[index]), CompressionMode.Decompress));
            var first = true;
            while (reader.ReadLine() is string line)
            {
                try
                {
                    using var document = JsonDocument.Parse(line);
                    var timestamp = document.RootElement.GetProperty("timestamp").GetDateTimeOffset();
                    if (first) _segments.Add((timestamp, index));
                    first = false;
                    if (timestamp > end) end = timestamp;
                    if (index != _files.Length - 1) break;
                }
                catch (JsonException) when (reader.EndOfStream) { }
            }
        }
        _duration = end - _recordingStart;
    }

    private RaceSnapshot? ReadNext()
    {
        while (true)
        {
            if (_reader is null)
            {
                if (_fileIndex >= _files.Length) return null;
                _reader = new StreamReader(new GZipStream(File.OpenRead(_files[_fileIndex++]), CompressionMode.Decompress));
            }
            var line = _reader.ReadLine();
            if (line is null) { _reader.Dispose(); _reader = null; continue; }
            try
            {
                var snapshot = JsonSerializer.Deserialize<RaceSnapshot>(line, Json);
                if (snapshot is not null) return snapshot;
            }
            catch (JsonException)
            {
                // Abrupt capture stops can leave a single incomplete final JSON frame.
                if (!_reader.EndOfStream) throw;
            }
        }
    }

    private void CloseRecording()
    {
        _reader?.Dispose();
        _reader = null;
        _current = null;
        _next = null;
    }

    private static string? FindBundledRecording()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
            for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
            {
                var candidate = Path.Combine(directory.FullName, "test-data", "real-iracing", "20260830_nurburgring_vln",
                    "20260830-231440_nurburgring_combinedshortb");
                if (Directory.Exists(candidate)) return candidate;
            }
        return null;
    }

    public async ValueTask DisposeAsync()
    {
        lock (_gate) CloseRecording();
        await _generated.DisposeAsync();
    }
}
