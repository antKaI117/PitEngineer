namespace RaceEngineer.Core;

/// <summary>
/// Observes clusters of opponent excursions at the same landmark in wet conditions.
/// </summary>
public sealed class WetCornerRiskTracker
{
    private static readonly TimeSpan ObservationWindow = TimeSpan.FromMinutes(2);
    private const double EarliestWarningSeconds = 2;
    private const double LatestWarningSeconds = 18;
    private readonly object _gate = new();
    private readonly TrackLandmarkCatalog _catalog = new();
    private readonly Dictionary<int, CarState> _cars = new();
    private readonly Dictionary<string, List<Excursion>> _events = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _episodeIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _activeRisks = new(StringComparer.Ordinal);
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
                return;
            }
            if (IsQualifying(snapshot))
            {
                _cars.Clear();
                _events.Clear();
                _activeRisks.Clear();
                return;
            }
            var wet = IsWet(snapshot.Weather);
            var yellow = RaceSessionFlagRules.IsYellowOrCaution(snapshot.SessionFlags);
            if (!wet)
            {
                _events.Clear();
                _activeRisks.Clear();
            }

            Expire(snapshot.Timestamp);
            var present = new HashSet<int>();
            foreach (var car in snapshot.Opponents)
            {
                if (car.CarIndex < 0 || car.Lap < 0 || car.LapDistance is < 0 or >= 1 || car.OnPitRoad ||
                    car.TrackSurface is not (0 or 3)) continue;
                present.Add(car.CarIndex);
                _cars.TryGetValue(car.CarIndex, out var prior);
                if (prior is not null && snapshot.Timestamp > prior.Timestamp &&
                    snapshot.Timestamp - prior.Timestamp <= TimeSpan.FromMilliseconds(500))
                {
                    if (wet && !yellow && _map is not null && prior.TrackSurface == 3 && car.TrackSurface == 0)
                        ObserveExcursion(car.CarIndex, car.LapDistance, snapshot.Timestamp);
                }
                _cars[car.CarIndex] = new(car.TrackSurface.Value, car.Lap, car.LapDistance, snapshot.Timestamp);
            }
            foreach (var missing in _cars.Keys.Where(index => !present.Contains(index)).ToArray()) _cars.Remove(missing);
        }
    }

    public IReadOnlyList<SituationReportItem> Candidates(RaceSnapshot snapshot, bool english, bool useTurnNumbers)
    {
        lock (_gate)
        {
            if (!snapshot.IsConnected || snapshot.DataAge > TimeSpan.FromMilliseconds(500) ||
                snapshot.OnPitRoad || snapshot.TrackSurface != 3 || IsQualifying(snapshot)) return [];
            Expire(snapshot.Timestamp);
            var result = new List<SituationReportItem>();
            if (_map is null || !IsWet(snapshot.Weather) || RaceSessionFlagRules.IsYellowOrCaution(snapshot.SessionFlags))
                return result;
            foreach (var (cornerId, events) in _events)
            {
                var uniqueCars = events.Select(item => item.CarIndex).Distinct().Count();
                if (uniqueCars < 3) continue;
                var corner = _map.Landmarks.SingleOrDefault(item => item.Id == cornerId);
                if (corner is null || !Approaching(snapshot, corner, _map.TrackLengthMeters)) continue;
                var name = useTurnNumbers && corner.TurnNumber is int turn ? $"Turn {turn}" : corner.DisplayName;
                result.Add(new("wet_corner_offtracks", "safety", 103, .9, uniqueCars,
                    english
                        ? $"Take care at {name}. Several cars have run off there in the wet."
                        : $"小心 {name}，近期已有多輛車在濕地出界。",
                    new Dictionary<string, object?>
                    {
                        ["corner_id"] = corner.Id, ["corner_name"] = name,
                        ["corner_turn_number"] = corner.TurnNumber, ["distinct_cars_offtrack"] = uniqueCars,
                        ["observation_window_seconds"] = ObservationWindow.TotalSeconds,
                        ["risk_episode_id"] = _episodeIds.GetValueOrDefault(corner.Id)
                    }));
            }
            return result;
        }
    }

    private void ObserveExcursion(int carIndex, double lapDistance, DateTimeOffset timestamp)
    {
        var matches = _map!.Landmarks.Where(corner => Contains(corner, lapDistance)).ToArray();
        if (matches.Length != 1) return;
        var id = matches[0].Id;
        if (!_events.TryGetValue(id, out var events)) _events[id] = events = [];
        if (events.Any(item => item.CarIndex == carIndex)) return;
        events.Add(new(carIndex, timestamp));
        if (events.Select(item => item.CarIndex).Distinct().Count() >= 3 && _activeRisks.Add(id))
            _episodeIds[id] = _episodeIds.GetValueOrDefault(id) + 1;
    }

    private void Expire(DateTimeOffset now)
    {
        var cutoff = now - ObservationWindow;
        foreach (var id in _events.Keys.ToArray())
        {
            _events[id].RemoveAll(item => item.At < cutoff);
            var uniqueCars = _events[id].Select(item => item.CarIndex).Distinct().Count();
            if (uniqueCars >= 3) continue;
            _activeRisks.Remove(id);
            if (uniqueCars == 0) _events.Remove(id);
        }
    }

    private static bool Approaching(RaceSnapshot snapshot, TrackLandmarkDefinition corner, double trackLength)
        => ApproachingLocation(snapshot, corner.StartPercent, trackLength);

    private static bool ApproachingLocation(RaceSnapshot snapshot, double targetPercent, double trackLength)
    {
        if (snapshot.SpeedMs is not > 5 || trackLength <= 100) return false;
        var forward = targetPercent - snapshot.LapDistance;
        if (forward < 0) forward += 1;
        var seconds = forward * trackLength / snapshot.SpeedMs.Value;
        return seconds is >= EarliestWarningSeconds and <= LatestWarningSeconds;
    }

    private static bool IsWet(WeatherSnapshot weather) =>
        weather.TrackWetness >= TrackWetnessState.VeryLightlyWet || weather.Precipitation is > .0005;

    private static bool IsQualifying(RaceSnapshot snapshot)
    {
        var session = $"{snapshot.SessionType} {snapshot.SessionName}";
        return session.Contains("qual", StringComparison.OrdinalIgnoreCase);
    }

    private static bool Contains(TrackLandmarkDefinition corner, double pct) => corner.StartPercent <= corner.EndPercent
        ? pct >= corner.StartPercent && pct < corner.EndPercent
        : pct >= corner.StartPercent || pct < corner.EndPercent;

    private void Reset()
    {
        _cars.Clear(); _events.Clear(); _episodeIds.Clear(); _activeRisks.Clear(); _map = null;
    }

    private sealed record CarState(int TrackSurface, int Lap, double LapDistance, DateTimeOffset Timestamp);
    private sealed record Excursion(int CarIndex, DateTimeOffset At);
}
