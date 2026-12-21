using System.Reflection;
using System.Text.Json;

namespace RaceEngineer.Core;

public sealed record TrackLandmarkDefinition(
    string Id,
    string DisplayName,
    int? TurnNumber,
    double StartPercent,
    double EndPercent,
    bool CommonOvertakingSpot);

public sealed record TrackLandmarkMap(
    string TrackCode,
    double TrackLengthMeters,
    IReadOnlyList<TrackLandmarkDefinition> Landmarks);

public sealed class TrackLandmarkCatalog
{
    private readonly IReadOnlyDictionary<string, SourceTrack> _tracks;

    public TrackLandmarkCatalog()
    {
        var assembly = typeof(TrackLandmarkCatalog).Assembly;
        var resource = assembly.GetManifestResourceNames().Single(name =>
            name.EndsWith("iracing-track-landmarks.json", StringComparison.OrdinalIgnoreCase));
        using var stream = assembly.GetManifestResourceStream(resource) ??
                           throw new InvalidOperationException("Embedded iRacing landmark data is unavailable.");
        var data = JsonSerializer.Deserialize<SourceRoot>(stream, new JsonSerializerOptions(JsonSerializerDefaults.Web)) ??
                   throw new InvalidDataException("Embedded iRacing landmark data is invalid.");
        _tracks = data.Tracks
            .Where(track => !string.IsNullOrWhiteSpace(track.TrackCode) && track.Landmarks.Count > 0)
            .GroupBy(track => Normalize(track.TrackCode))
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
    }

    public TrackLandmarkMap? Find(string? trackCode, double? sdkTrackLengthMeters)
    {
        if (string.IsNullOrWhiteSpace(trackCode) || !_tracks.TryGetValue(Normalize(trackCode), out var track)) return null;
        var length = sdkTrackLengthMeters is > 100 ? sdkTrackLengthMeters.Value : track.ApproximateTrackLengthMeters;
        if (length is not > 100) return null;
        var actualLength = length.Value;
        var landmarks = track.Landmarks
            .Where(landmark => landmark.StartMeters >= 0 && landmark.EndMeters >= 0 &&
                               landmark.StartMeters <= actualLength * 1.08 && landmark.EndMeters <= actualLength * 1.08)
            .Select(landmark => new TrackLandmarkDefinition(
                landmark.Name,
                Display(landmark.Name),
                FindTurnNumber(landmark),
                NormalizePercent(landmark.StartMeters / actualLength),
                NormalizePercent(landmark.EndMeters / actualLength),
                landmark.CommonOvertakingSpot))
            .ToArray();
        return landmarks.Length == 0 ? null : new(track.TrackCode, actualLength, landmarks);
    }

    private static string Normalize(string value) => new(value.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
    private static double NormalizePercent(double value) => value >= 1 ? value % 1 : Math.Max(0, value);
    private static int? FindTurnNumber(SourceLandmark landmark) =>
        landmark.Aliases.Select(ParseTurnNumber).FirstOrDefault(number => number is not null) ??
        ParseTurnNumber(landmark.Name);

    private static int? ParseTurnNumber(string value)
    {
        var normalized = value.Replace("_", "", StringComparison.Ordinal).Trim();
        return normalized.StartsWith("turn", StringComparison.OrdinalIgnoreCase) &&
               int.TryParse(normalized[4..], out var number) && number > 0
            ? number
            : null;
    }

    private static string Display(string value)
    {
        var words = value.Replace('_', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(word => word.StartsWith("turn", StringComparison.OrdinalIgnoreCase) && word.Length > 4
                ? $"Turn {word[4..]}"
                : char.ToUpperInvariant(word[0]) + word[1..]);
        return string.Join(' ', words);
    }

    private sealed record SourceRoot(IReadOnlyList<SourceTrack> Tracks);
    private sealed record SourceTrack(string TrackCode, double? ApproximateTrackLengthMeters, IReadOnlyList<SourceLandmark> Landmarks);
    private sealed record SourceLandmark(string Name, IReadOnlyList<string> Aliases, double StartMeters, double EndMeters, bool CommonOvertakingSpot);
}

public sealed record CornerSegmentAdvantage(
    TrackLandmarkDefinition Landmark,
    double PlayerBestSeconds,
    double OpponentBestSeconds,
    double OpponentFasterBySeconds,
    int PlayerSamples,
    int OpponentSamples);

public sealed record CornerComparisonEstimate(
    string Status,
    TrackLandmarkMap? Track,
    OpponentSnapshot? Opponent,
    IReadOnlyList<CornerSegmentAdvantage> Advantages,
    int PlayerLandmarksWithSamples,
    int OpponentLandmarksWithSamples,
    double Confidence,
    IReadOnlyList<string> Warnings)
{
    public TrackLandmarkDefinition? RequestedLandmark { get; init; }
    public double? RequestedDeltaSeconds { get; init; }
    public double? RequestedPlayerBestSeconds { get; init; }
    public double? RequestedOpponentBestSeconds { get; init; }
    public int? RequestedPlayerSamples { get; init; }
    public int? RequestedOpponentSamples { get; init; }
}

public sealed class CornerSegmentComparisonTracker
{
    private const double MinimumSpeakableDeltaSeconds = .15;
    private readonly TrackLandmarkCatalog _catalog;
    private readonly object _gate = new();
    private readonly Dictionary<int, CarTimingState> _cars = new();
    private readonly Dictionary<(int CarIndex, string Landmark), SegmentStats> _stats = new();
    private string? _sessionKey;
    private TrackLandmarkMap? _track;

    public CornerSegmentComparisonTracker(TrackLandmarkCatalog? catalog = null) =>
        _catalog = catalog ?? new TrackLandmarkCatalog();

    public void Observe(RaceSnapshot snapshot)
    {
        lock (_gate) ObserveCore(snapshot);
    }

    private void ObserveCore(RaceSnapshot snapshot)
    {
        var sessionKey = $"{snapshot.SessionId}\n{snapshot.SubSessionId}\n{snapshot.SessionName}\n{snapshot.TrackCode}";
        if (!string.Equals(_sessionKey, sessionKey, StringComparison.Ordinal))
        {
            Reset();
            _sessionKey = sessionKey;
            _track = _catalog.Find(snapshot.TrackCode, snapshot.TrackLengthMeters);
        }
        if (_track is null || !snapshot.IsConnected || snapshot.DataAge > TimeSpan.FromMilliseconds(500)) return;

        ObserveCar(snapshot.PlayerCarIndex, snapshot.Lap, snapshot.LapDistance, snapshot.OnPitRoad,
            snapshot.TrackSurface, snapshot.Timestamp);
        foreach (var opponent in snapshot.Opponents)
            ObserveCar(opponent.CarIndex, opponent.Lap, opponent.LapDistance, opponent.OnPitRoad,
                opponent.TrackSurface, snapshot.Timestamp);
    }

    public CornerComparisonEstimate Compare(RaceSnapshot snapshot, bool ahead, int? requestedCornerNumber = null)
    {
        lock (_gate) return CompareCore(snapshot, ahead, requestedCornerNumber);
    }

    private CornerComparisonEstimate CompareCore(RaceSnapshot snapshot, bool ahead, int? requestedCornerNumber)
    {
        if (_track is null)
            return new("track_landmarks_unavailable", null, null, [], 0, 0, 0,
                ["No Crew Chief iRacing landmark mapping matches the current track layout."]);
        if (snapshot.DataAge > TimeSpan.FromMilliseconds(500))
            return new("telemetry_stale", _track, null, [], 0, 0, 0,
                ["Corner comparison unavailable because telemetry is stale."]);

        var opponent = SelectAdjacent(snapshot, ahead);
        if (opponent is null)
            return new("opponent_unavailable", _track, null, [], CountLandmarks(snapshot.PlayerCarIndex), 0, 0,
                [$"No reliable same-class car {(ahead ? "ahead" : "behind")} is available."]);

        var playerCount = CountLandmarks(snapshot.PlayerCarIndex);
        var opponentCount = CountLandmarks(opponent.CarIndex);
        if (requestedCornerNumber is int requested)
        {
            var landmark = _track.Landmarks.FirstOrDefault(item => item.TurnNumber == requested);
            if (landmark is null)
                return new("requested_corner_unavailable", _track, opponent, [], playerCount, opponentCount, 0,
                    [$"Turn {requested} is not available in the current landmark mapping."]);
            if (!_stats.TryGetValue((snapshot.PlayerCarIndex, landmark.Id), out var player) ||
                !_stats.TryGetValue((opponent.CarIndex, landmark.Id), out var other))
                return new("collecting", _track, opponent, [], playerCount, opponentCount, .25,
                    [$"Collecting completed Turn {requested} segments for both cars."])
                { RequestedLandmark = landmark };

            var delta = player.BestSeconds - other.BestSeconds;
            var requestedStatus = delta >= MinimumSpeakableDeltaSeconds
                ? "available"
                : delta <= -MinimumSpeakableDeltaSeconds ? "requested_corner_slower" : "requested_corner_similar";
            var requestedAdvantages = delta >= MinimumSpeakableDeltaSeconds
                ? new[] { new CornerSegmentAdvantage(landmark, player.BestSeconds, other.BestSeconds, delta, player.Count, other.Count) }
                : [];
            var requestedConfidence = Math.Min(.92, .58 + .08 * Math.Min(player.Count, other.Count));
            return new(requestedStatus, _track, opponent, requestedAdvantages, playerCount, opponentCount, requestedConfidence, [])
            {
                RequestedLandmark = landmark,
                RequestedDeltaSeconds = delta,
                RequestedPlayerBestSeconds = player.BestSeconds,
                RequestedOpponentBestSeconds = other.BestSeconds,
                RequestedPlayerSamples = player.Count,
                RequestedOpponentSamples = other.Count
            };
        }
        var advantages = new List<CornerSegmentAdvantage>();
        foreach (var landmark in _track.Landmarks)
        {
            if (!_stats.TryGetValue((snapshot.PlayerCarIndex, landmark.Id), out var player) ||
                !_stats.TryGetValue((opponent.CarIndex, landmark.Id), out var other)) continue;
            var delta = player.BestSeconds - other.BestSeconds;
            if (delta < MinimumSpeakableDeltaSeconds) continue;
            advantages.Add(new(landmark, player.BestSeconds, other.BestSeconds, delta, player.Count, other.Count));
        }
        advantages.Sort((left, right) => right.OpponentFasterBySeconds.CompareTo(left.OpponentFasterBySeconds));
        var selected = advantages.Take(3).ToArray();
        var commonSamples = selected.Length == 0 ? 0 : selected.Min(item => Math.Min(item.PlayerSamples, item.OpponentSamples));
        var confidence = selected.Length == 0 ? playerCount > 0 && opponentCount > 0 ? .6 : .25 : Math.Min(.92, .58 + .08 * commonSamples);
        var status = selected.Length > 0 ? "available" : playerCount == 0 || opponentCount == 0 ? "collecting" : "no_faster_landmark";
        var warnings = status switch
        {
            "collecting" => new[] { "Collecting completed landmark segments for both cars." },
            "no_faster_landmark" => new[] { "No landmark is at least 0.15 seconds faster in the observed session samples." },
            _ => Array.Empty<string>()
        };
        return new(status, _track, opponent, selected, playerCount, opponentCount, confidence, warnings);
    }

    public void Reset()
    {
        lock (_gate) ResetCore();
    }

    private void ResetCore()
    {
        _cars.Clear();
        _stats.Clear();
        _track = null;
        _sessionKey = null;
    }

    public event Action<TimedPass>? PassRecorded;

    private void ObserveCar(int carIndex, int lap, double lapDistance, bool onPitRoad, int? trackSurface, DateTimeOffset timestamp)
    {
        if (lap < 0 || lapDistance is < 0 or >= 1 || _track is null) return;
        var progress = lap + lapDistance;
        if (!_cars.TryGetValue(carIndex, out var state))
        {
            _cars[carIndex] = new(progress, timestamp);
            return;
        }
        if (timestamp <= state.Timestamp) return;
        var delta = progress - state.Progress;
        // iRacing TrackLocation 3 is OnTrack. A missing value remains compatible with older fixtures,
        // but an explicit off-track/pit state invalidates the active segment.
        if (onPitRoad || trackSurface is not null and not 3 || delta is <= 0 or > .25)
        {
            state.Active.Clear();
            state.Progress = progress;
            state.Timestamp = timestamp;
            return;
        }

        var events = new List<CrossingEvent>();
        var firstLap = (int)Math.Floor(state.Progress) - 1;
        var lastLap = (int)Math.Floor(progress);
        foreach (var landmark in _track.Landmarks)
        {
            for (var crossingLap = firstLap; crossingLap <= lastLap; crossingLap++)
            {
                var start = crossingLap + landmark.StartPercent;
                var end = crossingLap + landmark.EndPercent + (landmark.EndPercent < landmark.StartPercent ? 1 : 0);
                if (start > state.Progress && start <= progress) events.Add(new(start, true, crossingLap, end, landmark));
                if (end > state.Progress && end <= progress) events.Add(new(end, false, crossingLap, end, landmark));
            }
        }
        foreach (var crossing in events.OrderBy(item => item.Progress).ThenByDescending(item => item.IsStart))
        {
            var at = InterpolateTime(state.Timestamp, timestamp, (crossing.Progress - state.Progress) / delta);
            if (crossing.IsStart)
            {
                state.Active[crossing.Landmark.Id] = new(crossing.Lap, crossing.TargetEndProgress, at);
                continue;
            }
            if (!state.Active.TryGetValue(crossing.Landmark.Id, out var active) || active.Lap != crossing.Lap) continue;
            state.Active.Remove(crossing.Landmark.Id);
            var duration = (at - active.StartedAt).TotalSeconds;
            if (duration is < .25 or > 90) continue;
            var key = (carIndex, crossing.Landmark.Id);
            if (!_stats.TryGetValue(key, out var stats)) _stats[key] = stats = new();
            stats.Add(duration);
            PassRecorded?.Invoke(new(carIndex, crossing.Lap, crossing.Landmark.Id, duration, at, false));
        }
        state.Progress = progress;
        state.Timestamp = timestamp;
    }

    private static DateTimeOffset InterpolateTime(DateTimeOffset start, DateTimeOffset end, double fraction) =>
        start + TimeSpan.FromTicks((long)((end - start).Ticks * Math.Clamp(fraction, 0, 1)));

    private int CountLandmarks(int carIndex) => _stats.Keys.Count(key => key.CarIndex == carIndex);

    private static OpponentSnapshot? SelectAdjacent(RaceSnapshot snapshot, bool ahead)
    {
        var candidates = snapshot.Opponents.Where(opponent => SameClass(snapshot, opponent) && !opponent.OnPitRoad &&
            opponent.GapSeconds is not null && AdjacentOpponentDirection.Matches(opponent, ahead));
        return candidates.OrderBy(AdjacentOpponentDirection.Distance).FirstOrDefault();
    }

    private static bool SameClass(RaceSnapshot snapshot, OpponentSnapshot opponent) =>
        snapshot.PlayerClassId is int playerClass && opponent.ClassId is int opponentClass
            ? playerClass == opponentClass
            : !string.Equals(snapshot.PlayerClassName, "Unknown", StringComparison.OrdinalIgnoreCase) &&
              string.Equals(snapshot.PlayerClassName, opponent.ClassName, StringComparison.OrdinalIgnoreCase);

    private sealed class CarTimingState(double progress, DateTimeOffset timestamp)
    {
        public double Progress { get; set; } = progress;
        public DateTimeOffset Timestamp { get; set; } = timestamp;
        public Dictionary<string, ActiveSegment> Active { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed record ActiveSegment(int Lap, double TargetEndProgress, DateTimeOffset StartedAt);
    private sealed record CrossingEvent(double Progress, bool IsStart, int Lap, double TargetEndProgress, TrackLandmarkDefinition Landmark);

    private sealed class SegmentStats
    {
        private readonly Queue<double> _samples = new();
        public int Count => _samples.Count;
        public double BestSeconds => _samples.Min();
        public void Add(double seconds)
        {
            _samples.Enqueue(seconds);
            while (_samples.Count > 12) _samples.Dequeue();
        }
    }
}
