namespace RaceEngineer.Core;

/// <summary>Time-weighted ABS observations. Only fully observed clean laps establish a streak.</summary>
public sealed class CornerAbsTracker
{
    private readonly object _gate = new();
    private readonly TrackLandmarkCatalog _catalog = new();
    private readonly Dictionary<string, Sample> _samples = new();
    private readonly Dictionary<string, (int Lap, int Count, int Start)> _streaks = new();
    private readonly Dictionary<string, (TrackLandmarkDefinition Corner, int Lap, int Start)> _pending = new();
    private TrackLandmarkMap? _map;
    private RaceSnapshot? _previous;
    private string? _session;
    private bool _validLap;
    private int _pitLap = -1;

    public void Observe(RaceSnapshot s)
    {
        lock (_gate)
        {
            var key = $"{s.IsSimulated}|{s.SessionId}|{s.SubSessionId}|{s.SessionName}|{s.SessionType}|{s.TrackCode}|{s.TrackConfigName}|{s.PlayerCarIndex}|{s.ActiveDriverUserId}";
            if (key != _session)
            {
                _session = key; _previous = null; _validLap = false; _pitLap = -1;
                _samples.Clear(); _streaks.Clear(); _pending.Clear();
                _map = _catalog.Find(s.TrackCode, s.TrackLengthMeters);
            }
            if (_previous is { } seen && s.Timestamp <= seen.Timestamp) return;
            var prior = _previous;
            _previous = s;
            if (s.OnPitRoad) _pitLap = s.Lap;
            var dt = prior is null ? 0 : (s.Timestamp - prior.Timestamp).TotalSeconds;
            var continuous = prior is not null && dt is > 0 and <= .1 &&
                s.Lap >= prior.Lap && s.Lap <= prior.Lap + 1 &&
                s.Lap + s.LapDistance - prior.Lap - prior.LapDistance is >= 0 and < .05;
            if (!continuous || !Valid(s) || _map is null)
            {
                _validLap = false; _samples.Clear(); _streaks.Clear(); _pending.Clear();
                return;
            }
            if (s.Lap != prior!.Lap)
            {
                if (_validLap) CompleteLap(prior.Lap);
                else { _streaks.Clear(); _pending.Clear(); }
                _samples.Clear();
                // Exclude both the pit lap and the following out-lap.
                _validLap = s.Lap > _pitLap + 1;
            }
            foreach (var id in _pending.Where(p => s.Lap > p.Value.Lap + 1).Select(p => p.Key).ToArray())
                _pending.Remove(id);
            if (!_validLap || s.Lap != prior.Lap) return;
            var corners = _map.Landmarks.Where(c => Contains(c, prior.LapDistance) && Contains(c, s.LapDistance)).ToArray();
            if (corners.Length != 1 || prior.Brake is not > .05) return;
            var corner = corners[0];
            var sample = _samples.GetValueOrDefault(corner.Id) ?? new Sample();
            sample.Braking += dt;
            if (prior.BrakeAbsActive == true) sample.Abs += dt;
            _samples[corner.Id] = sample;
        }
    }

    private void CompleteLap(int lap)
    {
        foreach (var corner in _map!.Landmarks)
        {
            var sample = _samples.GetValueOrDefault(corner.Id);
            if (sample is null || sample.Braking < .5 || sample.Abs / sample.Braking <= .5 + 1e-9)
            {
                _streaks.Remove(corner.Id); _pending.Remove(corner.Id); continue;
            }
            var prior = _streaks.GetValueOrDefault(corner.Id);
            var consecutive = prior.Lap == lap - 1;
            var count = consecutive ? prior.Count + 1 : 1;
            var start = consecutive ? prior.Start : lap;
            _streaks[corner.Id] = (lap, count, start);
            if (count == 2) _pending[corner.Id] = (corner, lap, start);
        }
    }

    public IReadOnlyList<SituationReportItem> Candidates(RaceSnapshot s, bool english, bool useTurnNumbers)
    {
        lock (_gate)
        {
            if (!Valid(s) || s.Brake is > .05 || _map is null ||
                _map.Landmarks.Any(c => Contains(c, s.LapDistance))) return [];
            return _pending.Values.Where(p => s.Lap == p.Lap + 1).Select(p =>
            {
                var name = useTurnNumbers && p.Corner.TurnNumber is int turn ? $"Turn {turn}" : p.Corner.DisplayName;
                return new SituationReportItem("repeated_corner_abs", "braking", 86, .95, 2,
                    english ? $"ABS has been triggering too often at {name} for two laps. Watch your brake pressure."
                        : $"這兩圈 {name} 的 ABS 觸發過多，留意煞車力度。",
                    new Dictionary<string, object?> { ["corner_id"] = p.Corner.Id, ["corner_name"] = name,
                        ["corner_turn_number"] = p.Corner.TurnNumber, ["consecutive_laps"] = 2,
                        ["episode_start_lap"] = p.Start, ["abs_ratio_threshold"] = .5 });
            }).ToArray();
        }
    }

    private static bool Valid(RaceSnapshot s) => s.IsConnected && s.DataAge <= TimeSpan.FromMilliseconds(500) &&
        s.Lap > 0 && s.TrackSurface == 3 && !s.OnPitRoad && s.Brake is >= 0 and <= 1 &&
        s.BrakeAbsActive.HasValue && double.IsFinite(s.LapDistance) && s.LapDistance is >= 0 and < 1 &&
        !RaceSessionFlagRules.IsYellowOrCaution(s.SessionFlags);
    private static bool Contains(TrackLandmarkDefinition c, double pct) => c.StartPercent <= c.EndPercent
        ? pct >= c.StartPercent && pct < c.EndPercent : pct >= c.StartPercent || pct < c.EndPercent;
    private sealed class Sample
    {
        public double Braking { get; set; }
        public double Abs { get; set; }
    }
}
