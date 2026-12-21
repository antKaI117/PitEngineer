namespace RaceEngineer.Core;

public sealed record PitBenchmarkRecord(
    string Game,
    string CarClassId,
    string TrackName,
    double TimeLoss,
    int FuelLitres,
    string CarName,
    TrackWetnessState Conditions);

public enum PitBenchmarkRecorderState
{
    CollectingBaseline,
    Ready,
    Armed,
    Completed,
    Cancelled
}

public sealed record PitBenchmarkCommandResult(bool Accepted, PitBenchmarkRecorderState State, string Code);

public sealed record PitBenchmarkUpdate(
    PitBenchmarkRecorderState State,
    string Code,
    double? BaselineSeconds = null,
    PitBenchmarkRecord? Record = null);

/// <summary>
/// Records the same practice-only benchmark used by Crew Chief: elapsed time
/// from the final-sector start through the following sector one, less the best
/// clean elapsed time over the same gates.
/// </summary>
public sealed class PitBenchmarkRecorder
{
    private RaceSnapshot? _previous;
    private string? _sessionKey;
    private double? _windowStartTime;
    private bool _windowHadPit;
    private double? _fuelAtPitEntry;
    private double? _maximumFuelAfterEntry;
    private double? _bestBaselineSeconds;
    private bool _armed;

    public PitBenchmarkRecorderState State => _armed
        ? PitBenchmarkRecorderState.Armed
        : _bestBaselineSeconds is null
            ? PitBenchmarkRecorderState.CollectingBaseline
            : PitBenchmarkRecorderState.Ready;

    public double? BestBaselineSeconds => _bestBaselineSeconds;

    public PitBenchmarkCommandResult Start(RaceSnapshot? snapshot)
    {
        if (snapshot is null || !snapshot.IsConnected)
            return new(false, State, "no_telemetry");
        if (snapshot.IsSimulated)
            return new(false, State, "real_iracing_required");
        if (!IsPractice(snapshot))
            return new(false, State, "practice_only");
        if (snapshot.DataAge.TotalMilliseconds > 500)
            return new(false, State, "telemetry_stale");
        if (!TryGetGates(snapshot, out _, out _))
            return new(false, State, "sector_data_unavailable");
        if (snapshot.OnPitRoad)
            return new(false, State, "already_on_pit_road");
        if (_bestBaselineSeconds is null)
            return new(false, State, "clean_lap_required");

        _armed = true;
        return new(true, PitBenchmarkRecorderState.Armed, "armed");
    }

    public PitBenchmarkUpdate? Cancel()
    {
        if (!_armed) return null;
        _armed = false;
        return new(PitBenchmarkRecorderState.Cancelled, "cancelled", _bestBaselineSeconds);
    }

    public PitBenchmarkUpdate? Observe(RaceSnapshot snapshot)
    {
        var sessionKey = SessionKey(snapshot);
        if (!string.Equals(_sessionKey, sessionKey, StringComparison.Ordinal))
        {
            ResetSession(sessionKey);
        }

        if (!snapshot.IsConnected || snapshot.IsSimulated || !IsPractice(snapshot) ||
            snapshot.DataAge.TotalMilliseconds > 500 ||
            snapshot.SessionTimeSeconds is not double currentTime ||
            !TryGetGates(snapshot, out var firstSectorEnd, out var finalSectorStart))
        {
            var cancelled = _armed;
            _armed = false;
            _previous = snapshot;
            return cancelled
                ? new(PitBenchmarkRecorderState.Cancelled, "recording_conditions_lost", _bestBaselineSeconds)
                : null;
        }

        if (_previous is not { SessionTimeSeconds: double previousTime } previous)
        {
            _previous = snapshot;
            return null;
        }

        var previousProgress = Progress(previous);
        var currentProgress = Progress(snapshot);
        if (currentTime < previousTime || currentProgress + .0001 < previousProgress)
        {
            var cancelled = _armed;
            _armed = false;
            ResetWindow();
            _previous = snapshot;
            return cancelled
                ? new(PitBenchmarkRecorderState.Cancelled, "session_reset", _bestBaselineSeconds)
                : null;
        }

        if (_windowStartTime is not null && snapshot.OnPitRoad)
        {
            _windowHadPit = true;
            if (!previous.OnPitRoad)
                _fuelAtPitEntry = snapshot.FuelLiters;
            if (snapshot.FuelLiters is double fuel)
                _maximumFuelAfterEntry = Math.Max(_maximumFuelAfterEntry ?? fuel, fuel);
        }

        PitBenchmarkUpdate? update = null;
        if (TryCrossingTime(previousProgress, currentProgress, previousTime, currentTime, finalSectorStart, out var finalGateTime))
        {
            _windowStartTime = finalGateTime;
            _windowHadPit = snapshot.OnPitRoad;
            _fuelAtPitEntry = snapshot.OnPitRoad ? snapshot.FuelLiters : null;
            _maximumFuelAfterEntry = _fuelAtPitEntry;
            if (_armed)
                update = new(PitBenchmarkRecorderState.Armed, "enter_pits_this_lap", _bestBaselineSeconds);
        }

        if (_windowStartTime is double windowStart &&
            TryCrossingTime(previousProgress, currentProgress, previousTime, currentTime, firstSectorEnd, out var firstGateTime) &&
            firstGateTime > windowStart)
        {
            var observedSeconds = firstGateTime - windowStart;
            if (_windowHadPit && _armed)
            {
                var baseline = _bestBaselineSeconds;
                var loss = baseline is double validBaseline ? observedSeconds - validBaseline : double.NaN;
                if (baseline is null || !double.IsFinite(loss) || loss is < 10 or > 180)
                {
                    _armed = false;
                    update = new(PitBenchmarkRecorderState.Cancelled, "invalid_time_loss", baseline);
                }
                else
                {
                    var fuelAdded = _fuelAtPitEntry is double entry && _maximumFuelAfterEntry is double maximum
                        ? Math.Max(0, maximum - entry)
                        : 0;
                    var record = new PitBenchmarkRecord(
                        "IRACING",
                        snapshot.PlayerClassId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? snapshot.PlayerClassName,
                        TrackKey(snapshot),
                        Math.Round(loss, 3),
                        (int)Math.Ceiling(fuelAdded),
                        snapshot.PlayerCarName,
                        snapshot.Weather.TrackWetness ?? TrackWetnessState.Unknown);
                    _armed = false;
                    update = new(PitBenchmarkRecorderState.Completed, "completed", baseline, record);
                }
            }
            else if (!_windowHadPit && IsUsableBaseline(snapshot, observedSeconds))
            {
                var hadBaseline = _bestBaselineSeconds is not null;
                _bestBaselineSeconds = Math.Min(_bestBaselineSeconds ?? observedSeconds, observedSeconds);
                if (!hadBaseline)
                    update ??= new(PitBenchmarkRecorderState.Ready, "baseline_ready", _bestBaselineSeconds);
            }
            else if (_armed)
            {
                update = new(PitBenchmarkRecorderState.Armed, "no_pit_observed_waiting", _bestBaselineSeconds);
            }
            ResetWindow();
        }

        _previous = snapshot;
        return update;
    }

    private static bool IsPractice(RaceSnapshot snapshot) =>
        snapshot.SessionType.Contains("Practice", StringComparison.OrdinalIgnoreCase) ||
        snapshot.SessionName.Contains("Practice", StringComparison.OrdinalIgnoreCase) ||
        snapshot.SessionType.Contains("Lone", StringComparison.OrdinalIgnoreCase);

    private static bool IsUsableBaseline(RaceSnapshot snapshot, double seconds) =>
        snapshot.LastLapSeconds is > 30 and < 1200 && seconds is > 5 and < 600;

    private static bool TryGetGates(RaceSnapshot snapshot, out double firstSectorEnd, out double finalSectorStart)
    {
        var starts = snapshot.SectorStartPercentages
            .Where(value => double.IsFinite(value) && value is > .0001 and < .9999)
            .Distinct().OrderBy(value => value).ToArray();
        firstSectorEnd = starts.FirstOrDefault();
        finalSectorStart = starts.LastOrDefault();
        return starts.Length is 1 or 2 && firstSectorEnd > 0 && finalSectorStart > 0;
    }

    private static bool TryCrossingTime(
        double previousProgress,
        double currentProgress,
        double previousTime,
        double currentTime,
        double gatePercent,
        out double crossingTime)
    {
        var firstLap = (int)Math.Floor(previousProgress) - 1;
        var lastLap = (int)Math.Ceiling(currentProgress);
        for (var lap = firstLap; lap <= lastLap; lap++)
        {
            var gate = lap + gatePercent;
            if (gate <= previousProgress || gate > currentProgress) continue;
            var fraction = currentProgress > previousProgress
                ? (gate - previousProgress) / (currentProgress - previousProgress)
                : 1;
            crossingTime = previousTime + Math.Clamp(fraction, 0, 1) * (currentTime - previousTime);
            return true;
        }
        crossingTime = 0;
        return false;
    }

    private static double Progress(RaceSnapshot snapshot) => snapshot.Lap + Math.Clamp(snapshot.LapDistance, 0, .999999);

    private static string TrackKey(RaceSnapshot snapshot) => string.IsNullOrWhiteSpace(snapshot.TrackConfigName)
        ? snapshot.TrackName
        : $"{snapshot.TrackName} [{snapshot.TrackConfigName}]";

    private static string SessionKey(RaceSnapshot snapshot) =>
        $"{snapshot.SubSessionId?.ToString() ?? "none"}|{snapshot.SessionName}|{snapshot.TrackName}|{snapshot.TrackConfigName}";

    private void ResetSession(string key)
    {
        _sessionKey = key;
        _previous = null;
        _bestBaselineSeconds = null;
        _armed = false;
        ResetWindow();
    }

    private void ResetWindow()
    {
        _windowStartTime = null;
        _windowHadPit = false;
        _fuelAtPitEntry = null;
        _maximumFuelAfterEntry = null;
    }
}

public static class PitBenchmarkSelector
{
    public static PitBenchmarkRecord? FindBest(
        IEnumerable<PitBenchmarkRecord> records,
        RaceSnapshot snapshot,
        double? estimatedFuelLitres)
    {
        var track = string.IsNullOrWhiteSpace(snapshot.TrackConfigName)
            ? snapshot.TrackName
            : $"{snapshot.TrackName} [{snapshot.TrackConfigName}]";
        var candidates = records.Where(record =>
            record.Game.Equals("IRACING", StringComparison.OrdinalIgnoreCase) &&
            record.TrackName.Equals(track, StringComparison.OrdinalIgnoreCase)).ToArray();
        var exact = candidates.Where(record =>
            !string.IsNullOrWhiteSpace(snapshot.PlayerCarName) &&
            !snapshot.PlayerCarName.Equals("Unknown", StringComparison.OrdinalIgnoreCase) &&
            record.CarName.Equals(snapshot.PlayerCarName, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (exact.Length > 0) candidates = exact;
        else
        {
            var classId = snapshot.PlayerClassId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? snapshot.PlayerClassName;
            candidates = candidates.Where(record => record.CarClassId.Equals(classId, StringComparison.OrdinalIgnoreCase)).ToArray();
        }
        if (candidates.Length == 0) return null;
        return estimatedFuelLitres is double fuel
            ? candidates.MinBy(record => Math.Abs(record.FuelLitres - fuel))
            : candidates.MinBy(record => record.TimeLoss);
    }
}
