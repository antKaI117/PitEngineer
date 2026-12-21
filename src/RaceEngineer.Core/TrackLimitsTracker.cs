namespace RaceEngineer.Core;

/// <summary>Counts separate laps with an observed on-track to off-track transition inside a landmark.</summary>
public sealed class TrackLimitsTracker
{
    private readonly object _gate = new();
    private readonly TrackLandmarkCatalog _catalog = new();
    private readonly Dictionary<string, (int Lap, int Count, int StartLap)> _streaks = new();
    private readonly Dictionary<string, (TrackLandmarkDefinition Corner, int Lap, int StartLap)> _pending = new();
    private TrackLandmarkMap? _map;
    private RaceSnapshot? _previous;
    private string? _session;

    public void Observe(RaceSnapshot s)
    {
        lock (_gate)
        {
            var key = $"{s.IsSimulated}|{s.SessionId}|{s.SubSessionId}|{s.SessionName}|{s.TrackCode}|{s.ActiveDriverUserId}";
            if (_session != key)
            {
                Reset();
                _session = key;
                _map = _catalog.Find(s.TrackCode, s.TrackLengthMeters);
            }
            if (_previous is { } seen && s.Timestamp <= seen.Timestamp) return;
            if (!s.IsConnected || s.DataAge > TimeSpan.FromMilliseconds(500) || s.OnPitRoad || s.Lap <= 0 ||
                s.TrackSurface is not (0 or 3) || RaceSessionFlagRules.IsYellowOrCaution(s.SessionFlags))
            {
                Reset();
                return;
            }
            var prior = _previous;
            if (prior is not null && (s.Timestamp - prior.Timestamp > TimeSpan.FromMilliseconds(500) ||
                s.Lap < prior.Lap || s.Lap > prior.Lap + 1 ||
                s.Lap + s.LapDistance - prior.Lap - prior.LapDistance is < -.01 or > .1))
            {
                Reset();
                prior = null;
            }
            _previous = s;
            foreach (var id in _pending.Where(pair => s.Lap > pair.Value.Lap + 1).Select(pair => pair.Key).ToArray())
                _pending.Remove(id);
            if (prior?.TrackSurface != 3 || s.TrackSurface != 0 || _map is null) return;
            var matches = _map.Landmarks.Where(corner => Contains(corner, s.LapDistance)).ToArray();
            if (matches.Length != 1) return;
            var landmark = matches[0];
            var previous = _streaks.GetValueOrDefault(landmark.Id);
            if (previous.Lap == s.Lap) return;
            var consecutive = previous.Lap == s.Lap - 1;
            var count = consecutive ? previous.Count + 1 : 1;
            var startLap = consecutive ? previous.StartLap : s.Lap;
            _streaks[landmark.Id] = (s.Lap, count, startLap);
            if (count == 3) _pending[landmark.Id] = (landmark, s.Lap, startLap);
        }
    }

    public IReadOnlyList<SituationReportItem> Candidates(RaceSnapshot s, bool english, bool useTurnNumbers)
    {
        lock (_gate)
        {
            if (s.TrackSurface != 3 || s.OnPitRoad || !s.IsConnected || s.DataAge > TimeSpan.FromMilliseconds(500) ||
                RaceSessionFlagRules.IsYellowOrCaution(s.SessionFlags)) return [];
            return _pending.Values.Where(hit => s.Lap >= hit.Lap && s.Lap <= hit.Lap + 1).Select(hit =>
            {
                var name = useTurnNumbers && hit.Corner.TurnNumber is int turn ? $"Turn {turn}" : hit.Corner.DisplayName;
                return new SituationReportItem("repeated_corner_offtrack", "track_limits", 96, .95, 3,
                    english ? $"Track limits at {name} — you've run off there on three consecutive laps. Leave a little more margin."
                        : $"注意 {name} 的賽道邊界，已連續三圈在這裡出界，留多一點餘量。",
                    new Dictionary<string, object?>
                    {
                        ["corner_id"] = hit.Corner.Id, ["corner_name"] = name,
                        ["corner_turn_number"] = hit.Corner.TurnNumber, ["consecutive_offtrack_laps"] = 3,
                        ["episode_start_lap"] = hit.StartLap
                    });
            }).ToArray();
        }
    }

    private void Reset() { _streaks.Clear(); _pending.Clear(); _previous = null; }
    private static bool Contains(TrackLandmarkDefinition corner, double pct) => corner.StartPercent <= corner.EndPercent
        ? pct >= corner.StartPercent && pct < corner.EndPercent
        : pct >= corner.StartPercent || pct < corner.EndPercent;
}
