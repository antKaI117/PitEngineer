namespace RaceEngineer.Core;

/// <summary>
/// Detects a sustained stopped or very slow car ahead from any class. This is an
/// immediate observed hazard and is deliberately independent of wet-corner history.
/// </summary>
public sealed class ForwardHazardTracker
{
    private const double SlowSpeedThresholdMs = 5;
    private const double EarliestWarningSeconds = 2;
    private const double LatestWarningSeconds = 18;
    private readonly object _gate = new();
    private readonly TrackLandmarkCatalog _catalog = new();
    private readonly Dictionary<int, CarState> _cars = new();
    private readonly Dictionary<int, Hazard> _hazards = new();
    private TrackLandmarkMap? _map;
    private string? _session;

    public void Observe(RaceSnapshot snapshot)
    {
        lock (_gate)
        {
            var session = $"{snapshot.IsSimulated}|{snapshot.SessionId}|{snapshot.SubSessionId}|{snapshot.SessionName}|{snapshot.TrackCode}";
            if (!string.Equals(_session, session, StringComparison.Ordinal))
            {
                Reset();
                _session = session;
                _map = _catalog.Find(snapshot.TrackCode, snapshot.TrackLengthMeters);
            }
            if (!snapshot.IsConnected || snapshot.DataAge > TimeSpan.FromMilliseconds(500))
            {
                _cars.Clear();
                _hazards.Clear();
                return;
            }
            if (IsQualifying(snapshot))
            {
                _cars.Clear();
                _hazards.Clear();
                return;
            }

            var present = new HashSet<int>();
            foreach (var car in snapshot.Opponents)
            {
                if (car.CarIndex < 0 || car.Lap < 0 || car.LapDistance is < 0 or >= 1 || car.OnPitRoad ||
                    car.TrackSurface is not (0 or 3)) continue;
                present.Add(car.CarIndex);
                _cars.TryGetValue(car.CarIndex, out var prior);
                if (prior is not null && snapshot.Timestamp <= prior.Timestamp)
                    continue;
                var stopped = prior is not null && NearlyStopped(car, prior, snapshot.Timestamp, snapshot.TrackLengthMeters);
                DateTimeOffset? stoppedSince = stopped ? prior!.StoppedSince ?? prior.Timestamp : null;
                if (!stopped || stoppedSince is null || snapshot.Timestamp - stoppedSince < TimeSpan.FromSeconds(2))
                {
                    _hazards.Remove(car.CarIndex);
                }
                else
                {
                    var matches = _map?.Landmarks.Where(corner => Contains(corner, car.LapDistance)).ToArray() ?? [];
                    var cornerId = matches.Length == 1 ? matches[0].Id : null;
                    var old = _hazards.GetValueOrDefault(car.CarIndex);
                    var episode = old is not null && old.CornerId == cornerId
                        ? old.EpisodeId : (old?.EpisodeId ?? 0) + 1;
                    _hazards[car.CarIndex] = new(car.CarIndex, cornerId, car.LapDistance,
                        car.TrackSurface.Value, episode, snapshot.Timestamp);
                }
                _cars[car.CarIndex] = new(car.TrackSurface.Value, car.Lap, car.LapDistance,
                    snapshot.Timestamp, stoppedSince);
            }

            foreach (var missing in _cars.Keys.Where(index => !present.Contains(index)).ToArray())
            {
                _cars.Remove(missing);
                _hazards.Remove(missing);
            }
            foreach (var expired in _hazards.Where(pair => snapshot.Timestamp - pair.Value.LastSeen > TimeSpan.FromSeconds(5))
                         .Select(pair => pair.Key).ToArray())
                _hazards.Remove(expired);
        }
    }

    public IReadOnlyList<SituationReportItem> Candidates(RaceSnapshot snapshot, bool english, bool useTurnNumbers)
    {
        lock (_gate)
        {
            if (!snapshot.IsConnected || snapshot.DataAge > TimeSpan.FromMilliseconds(500) ||
                snapshot.OnPitRoad || snapshot.TrackSurface != 3 || IsQualifying(snapshot)) return [];
            var trackLength = _map?.TrackLengthMeters ?? snapshot.TrackLengthMeters;
            if (trackLength is not > 100) return [];

            var result = new List<SituationReportItem>();
            foreach (var hazard in _hazards.Values.Where(item => snapshot.Timestamp - item.LastSeen <= TimeSpan.FromSeconds(5)))
            {
                if (!Approaching(snapshot, hazard.LapDistance, trackLength.Value)) continue;
                var corner = hazard.CornerId is null
                    ? null : _map?.Landmarks.SingleOrDefault(item => item.Id == hazard.CornerId);
                var name = corner is null
                    ? null : useTurnNumbers && corner.TurnNumber is int turn ? $"Turn {turn}" : corner.DisplayName;
                var offTrack = hazard.TrackSurface == 0;
                var message = english
                    ? name is null
                        ? $"Incident ahead — a car is stopped {(offTrack ? "off track" : "on track")}. Take care."
                        : $"Incident ahead at {name} — a car is stopped {(offTrack ? "off track" : "on track")}. Take care."
                    : name is null
                        ? $"前方有事故車停在{(offTrack ? "賽道外" : "賽道上")}，小心通過。"
                        : $"前方 {name} 有事故車停在{(offTrack ? "賽道外" : "賽道上")}，小心通過。";
                result.Add(new("forward_incident", "safety", 110, .88, hazard.CarIndex, message,
                    new Dictionary<string, object?>
                    {
                        ["corner_id"] = corner?.Id,
                        ["corner_name"] = name,
                        ["corner_turn_number"] = corner?.TurnNumber,
                        ["opponent_car_index"] = hazard.CarIndex,
                        ["opponent_track_surface"] = offTrack ? "off_track" : "on_track",
                        ["observed_state"] = "stopped_or_very_slow_for_two_seconds",
                        ["risk_episode_id"] = hazard.EpisodeId
                    }));
            }
            return result;
        }
    }

    private static bool NearlyStopped(OpponentSnapshot car, CarState prior, DateTimeOffset timestamp,
        double? trackLengthMeters)
    {
        var elapsed = (timestamp - prior.Timestamp).TotalSeconds;
        if (trackLengthMeters is not > 100 || elapsed is <= 0 or > .5 ||
            car.Lap < prior.Lap || car.Lap > prior.Lap + 1) return false;
        var delta = car.Lap + car.LapDistance - prior.Lap - prior.LapDistance;
        return Math.Abs(delta * trackLengthMeters.Value / elapsed) <= SlowSpeedThresholdMs;
    }

    private static bool Approaching(RaceSnapshot snapshot, double targetPercent, double trackLength)
    {
        if (snapshot.SpeedMs is not > 5) return false;
        var forward = targetPercent - snapshot.LapDistance;
        if (forward < 0) forward += 1;
        var seconds = forward * trackLength / snapshot.SpeedMs.Value;
        return seconds is >= EarliestWarningSeconds and <= LatestWarningSeconds;
    }

    private static bool Contains(TrackLandmarkDefinition corner, double pct) => corner.StartPercent <= corner.EndPercent
        ? pct >= corner.StartPercent && pct < corner.EndPercent
        : pct >= corner.StartPercent || pct < corner.EndPercent;

    private static bool IsQualifying(RaceSnapshot snapshot)
    {
        var session = $"{snapshot.SessionType} {snapshot.SessionName}";
        return session.Contains("qual", StringComparison.OrdinalIgnoreCase);
    }

    private void Reset()
    {
        _cars.Clear();
        _hazards.Clear();
        _map = null;
    }

    private sealed record CarState(int TrackSurface, int Lap, double LapDistance,
        DateTimeOffset Timestamp, DateTimeOffset? StoppedSince);
    private sealed record Hazard(int CarIndex, string? CornerId, double LapDistance,
        int TrackSurface, int EpisodeId, DateTimeOffset LastSeen);
}
