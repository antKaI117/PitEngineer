namespace RaceEngineer.Core;

public sealed record AdjacentTrafficChange(bool Ahead, int PreviousCarIndex, int CurrentCarIndex,
    string Reason, DateTimeOffset ConfirmedAt);

/// <summary>Debounces adjacent-car identity independently of gap and driver-name changes.</summary>
public sealed class AdjacentTrafficTracker
{
    private readonly Side _ahead = new();
    private readonly Side _behind = new();
    private string? _session;

    public void Reset()
    {
        _ahead.Clear(); _behind.Clear(); _session = null;
    }

    public void Observe(RaceSnapshot snapshot, ToolResult ahead, ToolResult behind)
    {
        var session = $"{snapshot.SessionId}/{snapshot.SubSessionId}/{snapshot.SessionName}/{snapshot.TrackCode}/{snapshot.IsSimulated}";
        if (_session != session) { Reset(); _session = session; }
        if (!snapshot.IsConnected || snapshot.DataAge > TimeSpan.FromMilliseconds(500) || snapshot.OnPitRoad ||
            RaceSessionFlagRules.IsYellowOrCaution(snapshot.SessionFlags))
        {
            _ahead.CancelPending(); _behind.CancelPending();
            return;
        }
        ObserveSide(_ahead, true, ahead, snapshot);
        ObserveSide(_behind, false, behind, snapshot);
    }

    public AdjacentTrafficChange? Pending(bool ahead, DateTimeOffset now)
    {
        var side = ahead ? _ahead : _behind;
        return side.Change is { } change && now - change.ConfirmedAt <= TimeSpan.FromSeconds(90)
            ? change : null;
    }

    public void Acknowledge(bool ahead) => (ahead ? _ahead : _behind).Change = null;
    public void Pause() { _ahead.CancelPending(); _behind.CancelPending(); }
    public bool RearIdentityReady => _behind.Stable is not null && _behind.Candidate is null;

    public bool RearComparisonReady(int carIndex, DateTimeOffset? completedAt, double? duration)
    {
        if (_behind.Stable != carIndex || _behind.Candidate is not null) return false;
        // After a target change, require a complete newly observed sector for this car.
        return _behind.LastSwitch is not DateTimeOffset switched ||
            completedAt is DateTimeOffset end && duration is > 0 && end.AddSeconds(-duration.Value) >= switched;
    }

    private static void ObserveSide(Side side, bool ahead, ToolResult tool, RaceSnapshot snapshot)
    {
        var index = tool.Fields.TryGetValue("car_index", out var raw) && raw is not null ? Convert.ToInt32(raw) : (int?)null;
        if (index is null) { side.CancelPending(); return; }
        if (side.Stable is null) { side.Stable = index; return; }
        if (side.Stable == index) { side.CancelPending(); return; }
        if (side.Candidate != index)
        {
            side.Candidate = index; side.Since = snapshot.Timestamp;
            side.Change = null;
            return;
        }
        if (snapshot.Timestamp - side.Since < TimeSpan.FromSeconds(3)) return;
        var previous = snapshot.Opponents.FirstOrDefault(car => car.CarIndex == side.Stable);
        var reason = previous?.OnPitRoad == true ? "pit_entry" : previous?.TrackSurface == 0 ? "off_track" : "adjacent_changed";
        side.Change = new(ahead, side.Stable.Value, index.Value, reason, snapshot.Timestamp);
        side.Stable = index; side.LastSwitch = snapshot.Timestamp; side.CancelPending();
    }

    private sealed class Side
    {
        public int? Stable, Candidate;
        public DateTimeOffset Since;
        public DateTimeOffset? LastSwitch;
        public AdjacentTrafficChange? Change;
        public void CancelPending() { Candidate = null; Since = default; }
        public void Clear() { Stable = null; LastSwitch = null; Change = null; CancelPending(); }
    }
}
