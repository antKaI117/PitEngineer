namespace RaceEngineer.Core;

public sealed record CarStateSample(
    int CarIndex,
    int Lap,
    double LapDistance,
    double? GapSeconds,
    int LapDifference,
    bool OnPitRoad,
    int? TrackSurface,
    DateTimeOffset ObservedAt)
{
    public LapValidityIssue InvalidatingIssues { get; init; }
}

[Flags]
public enum LapValidityIssue
{
    None = 0,
    PartialObservation = 1 << 0,
    YellowOrCaution = 1 << 1,
    PitEntry = 1 << 2,
    PitExit = 1 << 3,
    TrackEntry = 1 << 4,
    PitRoad = 1 << 5,
    InvalidTrackSurface = 1 << 6,
    DriverChange = 1 << 7,
    LapCounterReset = 1 << 8
}

public enum RelativeCarPosition
{
    Unknown,
    Ahead,
    Behind,
    Alongside
}

/// <summary>
/// A bounded, per-opponent compression of the signed live gap samples collected
/// during one of that opponent's laps. Positive NetClosingSeconds means the
/// absolute gap became smaller; a negative value means it expanded.
/// </summary>
public sealed record LapGapSummary(
    int CarIndex,
    int Lap,
    double StartGapSeconds,
    double EndGapSeconds,
    double MinimumAbsoluteGapSeconds,
    double MaximumAbsoluteGapSeconds,
    double NetClosingSeconds,
    int ValidSamples,
    double TrackCoverage,
    RelativeCarPosition StartRelation,
    RelativeCarPosition EndRelation,
    int StartLapDifference,
    int EndLapDifference,
    bool PassedDuringLap,
    bool Contaminated,
    bool Reliable,
    double Confidence,
    DateTimeOffset CompletedAt)
{
    public LapValidityIssue InvalidatingIssues { get; init; }
}

public sealed record CarLapSummary(
    int CarIndex,
    int Lap,
    int StintId,
    int StintLap,
    double LapTimeSeconds,
    bool Valid,
    string? TyreCompound,
    int? DriverUserId,
    string DriverName,
    double? FuelUsedLiters,
    double? AverageFuelLiters,
    double? AverageTrackTemperatureC,
    double TrafficExposure,
    bool DriverTransition,
    DateTimeOffset CompletedAt)
{
    public LapValidityIssue InvalidatingIssues { get; init; }
}

public sealed record ObservedSessionSpan(DateTimeOffset FirstSeen, DateTimeOffset LastSeen,
    int FirstLap, int LastLap, int? FirstClassPosition, int? LastClassPosition);

public sealed record StintSummary(
    int CarIndex,
    int StintId,
    int StartLap,
    int EndLap,
    int TotalLaps,
    int CleanLaps,
    double? MedianCleanPaceSeconds,
    string? TyreCompound,
    IReadOnlyList<int> DriverUserIds,
    DateTimeOffset CompletedAt);

public sealed record DriverStintSummary(
    int CarIndex,
    int? DriverUserId,
    string DriverName,
    int StartLap,
    int EndLap,
    int TotalLaps,
    int CleanLaps,
    double? MedianCleanPaceSeconds,
    DateTimeOffset CompletedAt);

public sealed record DriverChangeEvent(
    int CarIndex,
    int? TeamId,
    int PreviousDriverUserId,
    string PreviousDriverName,
    int NewDriverUserId,
    string NewDriverName,
    int Lap,
    bool OnPitRoad,
    DateTimeOffset ObservedAt);

public enum RaceEventKind
{
    PitEntry,
    PitExit,
    TyreChange,
    WeatherChange
}

public sealed record RaceIntelligenceEvent(
    RaceEventKind Kind,
    int? CarIndex,
    int Lap,
    string? PreviousValue,
    string? CurrentValue,
    DateTimeOffset ObservedAt);

public sealed record WeatherHistorySample(
    int Lap,
    TrackWetnessState? TrackWetness,
    double? Precipitation,
    double? TrackTemperatureC,
    DateTimeOffset ObservedAt);

public sealed record RaceIntelligenceDiagnostics(
    int Cars,
    int HighFrequencySamples,
    int RecentLapSummaries,
    int CurrentStintLapSummaries,
    int CompletedStints,
    int CompletedDriverStints,
    int DriverChanges,
    int Events,
    int PlayerPaceSamples,
    int RecentGapLapSummaries,
    long ApproximateRetainedBytes);

/// <summary>
/// Session-local, multi-resolution race state. High-frequency samples and lap
/// histories are strictly bounded; sparse stint and event summaries retain the
/// strategic history needed for endurance prediction without retaining the
/// complete 4 Hz stream.
/// </summary>
public sealed class RaceIntelligenceStore
{
    public TopSpeedTracker TopSpeeds { get; } = new();
    public const int MaxCars = 64;
    public const int MaxHighFrequencySamplesPerCar = 512;
    public const int MaxRecentLapsPerCar = 50;
    public const int MaxCurrentStintLapsPerCar = 80;
    public const int MaxCompletedStintsPerCar = 30;
    public const int MaxDriverStintsPerCar = 60;
    public const int MaxDriverChangeEvents = 500;
    public const int MaxRaceEvents = 5_000;
    public const int MaxWeatherSamples = 80;
    public event Action<CarLapSummary>? LapRecorded;
    public event Action<RaceIntelligenceEvent>? EventRecorded;
    private static readonly TimeSpan HighFrequencyWindow = TimeSpan.FromMinutes(2);

    private readonly Dictionary<int, CarMemory> _cars = new();
    private readonly Queue<PaceLapSample> _playerPaceSamples = new();
    private readonly Queue<DriverChangeEvent> _driverChanges = new();
    private readonly Queue<RaceIntelligenceEvent> _events = new();
    private readonly Queue<WeatherHistorySample> _weather = new();
    private readonly HashSet<int> _observedOpponentCars = [];
    private readonly RelativePacePredictor _relativePacePredictor = new();
    private string? _sessionKey;
    private DateTimeOffset? _lastObservedTimestamp;
    private TrackWetnessState? _lastWetness;
    private bool? _lastRaining;
    private bool? _lastDeclaredWet;

    public IReadOnlyList<PaceLapSample> PlayerPaceSamples => _playerPaceSamples.ToArray();
    public IReadOnlyList<DriverChangeEvent> DriverChanges => _driverChanges.ToArray();
    public IReadOnlyList<RaceIntelligenceEvent> Events => _events.ToArray();
    public DriverFeedbackDialogue DriverFeedback { get; } = new();
    public IReadOnlyList<WeatherHistorySample> WeatherHistory => _weather.ToArray();
    public ObservedSessionSpan? ObservedSpan { get; private set; }

    public void Observe(RaceSnapshot snapshot)
    {
        if (snapshot.Lap < 0) return;
        var key = SessionKey(snapshot);
        if (!string.Equals(_sessionKey, key, StringComparison.Ordinal) ||
            PlayerMemory() is { LastLap: var previousLap } && snapshot.Lap < previousLap)
        {
            Reset(preserveHighFrequency: true);
            _sessionKey = key;
        }
        if (_lastObservedTimestamp == snapshot.Timestamp) return;
        if (snapshot.Lap > 0 && snapshot.IsConnected && snapshot.DataAge <= TimeSpan.FromMilliseconds(500))
        {
            var position = snapshot.ClassPosition is > 0 ? snapshot.ClassPosition : null;
            ObservedSpan = ObservedSpan is null
                ? new(snapshot.Timestamp, snapshot.Timestamp, snapshot.Lap, snapshot.Lap, position, position)
                : ObservedSpan with { LastSeen = snapshot.Timestamp, LastLap = snapshot.Lap,
                    FirstClassPosition = ObservedSpan.FirstClassPosition ?? position,
                    LastClassPosition = position ?? ObservedSpan.LastClassPosition };
        }
        _lastObservedTimestamp = snapshot.Timestamp;
        TopSpeeds.Observe(snapshot);
        AddWeatherSample(snapshot);
        ObserveWeather(snapshot);

        ObserveCar(snapshot, snapshot.PlayerCarIndex, snapshot.Lap, snapshot.LapDistance, 0,
            0, snapshot.LastLapSeconds, snapshot.OnPitRoad, snapshot.TrackSurface,
            snapshot.CurrentTireCompoundType, snapshot.ActiveDriverUserId,
            snapshot.ActiveDriverName, snapshot.PlayerTeamId, snapshot.PlayerTeamName, true);

        foreach (var opponent in snapshot.Opponents)
        {
            ObserveCar(snapshot, opponent.CarIndex, opponent.Lap, opponent.LapDistance,
                opponent.GapSeconds, opponent.LapDifference, opponent.LastLapSeconds, opponent.OnPitRoad,
                opponent.TrackSurface, opponent.TireCompoundType, opponent.DriverUserId,
                opponent.DriverName ?? "Unknown", opponent.TeamId, opponent.TeamName ?? "", false);
        }
        _observedOpponentCars.Clear();
        foreach (var opponent in snapshot.Opponents) _observedOpponentCars.Add(opponent.CarIndex);
    }

    public RelativePaceEstimate PredictAdjacent(RaceSnapshot snapshot, bool ahead) =>
        _relativePacePredictor.Predict(snapshot, ahead,
            RecentLaps(snapshot.PlayerCarIndex), RecentLaps, RecentGapLaps,
            CurrentLapIsPredictionEligible);

    public bool CurrentLapIsPredictionEligible(int carIndex) =>
        _cars.TryGetValue(carIndex, out var state) &&
        state.LapValidityIssues == LapValidityIssue.None && !state.OnPitRoad &&
        !InvalidSurface(state.TrackSurface);

    public bool CurrentLapCanUseLastLap(int carIndex)
    {
        if (!_cars.TryGetValue(carIndex, out var state)) return false;
        if (state.RecentLaps.Count > 0 && !state.RecentLaps.Last().Valid) return false;
        const LapValidityIssue blockers = LapValidityIssue.YellowOrCaution |
            LapValidityIssue.PitEntry | LapValidityIssue.PitExit | LapValidityIssue.TrackEntry |
            LapValidityIssue.PitRoad | LapValidityIssue.InvalidTrackSurface |
            LapValidityIssue.DriverChange | LapValidityIssue.LapCounterReset;
        return (state.LapValidityIssues & blockers) == LapValidityIssue.None;
    }

    public int CurrentPlayerStintLap(int currentLap)
    {
        var state = PlayerMemory();
        return state is null ? 1 : Math.Max(1, state.CurrentStint.Count + 1);
    }

    public bool PlayerStintStartConfirmedFromPitExit => PlayerMemory()?.StintStartConfirmedFromPitExit ?? false;

    public IReadOnlyList<CarLapSummary> RecentLaps(int carIndex) =>
        _cars.TryGetValue(carIndex, out var state) ? state.RecentLaps.ToArray() : [];

    public IReadOnlyList<CarLapSummary> CurrentStint(int carIndex) =>
        _cars.TryGetValue(carIndex, out var state) ? state.CurrentStint.ToArray() : [];

    public IReadOnlyList<StintSummary> CompletedStints(int carIndex) =>
        _cars.TryGetValue(carIndex, out var state) ? state.CompletedStints.ToArray() : [];

    public IReadOnlyList<LapGapSummary> RecentGapLaps(int carIndex) =>
        _cars.TryGetValue(carIndex, out var state) ? state.RecentGapLaps.ToArray() : [];

    public RaceIntelligenceDiagnostics Diagnostics()
    {
        var highFrequency = _cars.Values.Sum(state => state.HighFrequency.Count);
        var laps = _cars.Values.Sum(state => state.RecentLaps.Count);
        var currentStints = _cars.Values.Sum(state => state.CurrentStint.Count);
        var completed = _cars.Values.Sum(state => state.CompletedStints.Count);
        var driverStints = _cars.Values.Sum(state => state.CompletedDriverStints.Count);
        var gapLaps = _cars.Values.Sum(state => state.RecentGapLaps.Count);
        // Conservative diagnostic estimate including managed collection/object overhead.
        var approximateBytes = highFrequency * 112L + laps * 240L + currentStints * 8L +
                               completed * 320L + driverStints * 280L +
                               gapLaps * 192L + _weather.Count * 96L +
                               (_events.Count + _driverChanges.Count) * 240L;
        return new(_cars.Count, highFrequency, laps, currentStints, completed, driverStints,
            _driverChanges.Count, _events.Count, _playerPaceSamples.Count, gapLaps, approximateBytes);
    }

    public void Reset(bool preserveHighFrequency = false)
    {
        DriverFeedback.Reset();
        if (!preserveHighFrequency) TopSpeeds.Reset();
        ObservedSpan = null;
        _cars.Clear();
        _playerPaceSamples.Clear();
        _driverChanges.Clear();
        _events.Clear();
        _weather.Clear();
        _observedOpponentCars.Clear();
        _sessionKey = null;
        _lastObservedTimestamp = null;
        _lastWetness = null;
        _lastRaining = null;
        _lastDeclaredWet = null;
    }

    private void ObserveCar(
        RaceSnapshot snapshot,
        int carIndex,
        int lap,
        double lapDistance,
        double? gapSeconds,
        int lapDifference,
        double? lastLapSeconds,
        bool onPitRoad,
        int? trackSurface,
        string? tyreCompound,
        int? driverUserId,
        string driverName,
        int? teamId,
        string teamName,
        bool isPlayer)
    {
        if (carIndex is < 0 or >= MaxCars) return;
        var firstObservation = false;
        if (!_cars.TryGetValue(carIndex, out var state))
        {
            state = new CarMemory(carIndex, lap, lapDistance, onPitRoad, trackSurface, tyreCompound,
                driverUserId, driverName, teamId, teamName, snapshot.FuelLiters);
            _cars[carIndex] = state;
            firstObservation = true;
        }
        state.IsPlayer = isPlayer;
        var reappeared = !isPlayer && !firstObservation && !_observedOpponentCars.Contains(carIndex);

        var pitEntry = !state.OnPitRoad && onPitRoad;
        var pitExit = state.OnPitRoad && !onPitRoad;
        var trackEntry = InvalidSurface(state.TrackSurface) && !InvalidSurface(trackSurface) && !pitExit;
        var driverChanged = DetectDriverChange(state, driverUserId, driverName, teamId, teamName,
            lap, onPitRoad, snapshot.Timestamp);
        if (driverChanged) state.DriverChangedDuringLap = true;

        var observationIssues = ObservationIssues(snapshot.SessionFlags, onPitRoad, trackSurface,
            pitEntry, pitExit, trackEntry, driverChanged);
        if (firstObservation && state.LapValidityIssues.HasFlag(LapValidityIssue.PartialObservation))
            observationIssues |= LapValidityIssue.PartialObservation;
        if (reappeared) observationIssues |= LapValidityIssue.PartialObservation;
        state.LapValidityIssues |= observationIssues;
        if (lap > state.LastLap + 1) state.LapValidityIssues |= LapValidityIssue.PartialObservation;
        if (lap < state.LastLap) state.LapValidityIssues |= LapValidityIssue.LapCounterReset;

        if (lap > state.LastLap && observationIssues != LapValidityIssue.None)
            state.GapAccumulator?.Contaminate(observationIssues);
        var carSample = new CarStateSample(carIndex, lap, lapDistance, gapSeconds, lapDifference,
            onPitRoad, trackSurface, snapshot.Timestamp)
        {
            InvalidatingIssues = observationIssues
        };
        AddHighFrequency(state, carSample);
        if (!isPlayer) ObserveLapGap(state, carSample);

        if (pitEntry)
        {
            AddEvent(new(RaceEventKind.PitEntry, carIndex, lap, null, null, snapshot.Timestamp));
            CloseCarStint(state, snapshot.Timestamp);
            CloseDriverStint(state, snapshot.Timestamp);
        }
        if (pitExit)
        {
            AddEvent(new(RaceEventKind.PitExit, carIndex, lap, null, null, snapshot.Timestamp));
            state.StintId++;
            state.StintStartConfirmedFromPitExit = true;
            state.LapStartFuel = isPlayer ? snapshot.FuelLiters : null;
        }

        if (!string.IsNullOrWhiteSpace(state.TyreCompound) && !string.IsNullOrWhiteSpace(tyreCompound) &&
            !string.Equals(state.TyreCompound, tyreCompound, StringComparison.OrdinalIgnoreCase))
        {
            AddEvent(new(RaceEventKind.TyreChange, carIndex, lap, state.TyreCompound, tyreCompound, snapshot.Timestamp));
        }

        if (lap > state.LastLap)
            CompleteLap(snapshot, state, lap, lastLapSeconds, onPitRoad, trackSurface, tyreCompound,
                isPlayer, observationIssues);

        state.LastLap = lap;
        state.OnPitRoad = onPitRoad;
        state.TrackSurface = trackSurface;
        state.TyreCompound = tyreCompound;
        state.LapValidityIssues |= SurfaceIssues(onPitRoad, trackSurface);

        if (isPlayer)
        {
            state.ObservationSamples++;
            if (HasNearbyTraffic(snapshot)) state.TrafficSamples++;
            if (snapshot.Weather.TrackTemperatureC is double temperature)
            {
                state.TrackTemperatureTotal += temperature;
                state.TrackTemperatureSamples++;
            }
        }
    }

    private void CompleteLap(
        RaceSnapshot snapshot,
        CarMemory state,
        int newLap,
        double? lastLapSeconds,
        bool onPitRoad,
        int? trackSurface,
        string? tyreCompound,
        bool isPlayer,
        LapValidityIssue nextLapIssues)
    {
        if (lastLapSeconds is not double lapTime || lapTime is <= 30 or >= 1200)
        {
            BeginNextLap(state, snapshot, isPlayer, nextLapIssues);
            return;
        }

        var fuelUsed = isPlayer && state.LapStartFuel is double startFuel && snapshot.FuelLiters is double endFuel
            ? startFuel - endFuel : (double?)null;
        var averageFuel = isPlayer
            ? state.LapStartFuel is double start && snapshot.FuelLiters is double end ? (start + end) / 2 : state.LapStartFuel ?? snapshot.FuelLiters
            : null;
        var averageTemperature = state.TrackTemperatureSamples > 0
            ? state.TrackTemperatureTotal / state.TrackTemperatureSamples : (double?)null;
        var trafficExposure = state.ObservationSamples > 0
            ? (double)state.TrafficSamples / state.ObservationSamples : 0;
        var invalidatingIssues = state.LapValidityIssues | SurfaceIssues(onPitRoad, trackSurface);
        var valid = invalidatingIssues == LapValidityIssue.None &&
                    fuelUsed is null or > -.1;
        var stintLap = Math.Max(1, state.CurrentStint.Count + 1);
        var summary = new CarLapSummary(state.CarIndex, state.LastLap, state.StintId, stintLap,
            lapTime, valid, tyreCompound, state.DriverUserId, state.DriverName,
            fuelUsed, averageFuel, averageTemperature, trafficExposure,
            state.DriverChangedDuringLap, snapshot.Timestamp)
        {
            InvalidatingIssues = invalidatingIssues
        };

        state.RecentLaps.Enqueue(summary);
        LapRecorded?.Invoke(summary);
        while (state.RecentLaps.Count > MaxRecentLapsPerCar) state.RecentLaps.Dequeue();
        state.CurrentStint.Enqueue(summary);
        while (state.CurrentStint.Count > MaxCurrentStintLapsPerCar) state.CurrentStint.Dequeue();
        state.CurrentDriverStint.Enqueue(summary);
        while (state.CurrentDriverStint.Count > MaxCurrentStintLapsPerCar) state.CurrentDriverStint.Dequeue();

        if (isPlayer)
        {
            _playerPaceSamples.Enqueue(new(state.LastLap, state.StintId, stintLap, lapTime,
                averageFuel, fuelUsed, averageTemperature, trafficExposure, valid,
                tyreCompound, snapshot.ActiveDriverUserId, snapshot.Weather.TrackWetness));
            while (_playerPaceSamples.Count > MaxRecentLapsPerCar) _playerPaceSamples.Dequeue();
        }

        BeginNextLap(state, snapshot, isPlayer, nextLapIssues);
    }

    private static void BeginNextLap(CarMemory state, RaceSnapshot snapshot, bool isPlayer,
        LapValidityIssue initialIssues)
    {
        state.LapStartFuel = isPlayer ? snapshot.FuelLiters : null;
        state.TrackTemperatureTotal = 0;
        state.TrackTemperatureSamples = 0;
        state.TrafficSamples = 0;
        state.ObservationSamples = 0;
        state.LapValidityIssues = initialIssues;
        state.DriverChangedDuringLap = false;
    }

    private static LapValidityIssue ObservationIssues(int sessionFlags, bool onPitRoad, int? trackSurface,
        bool pitEntry, bool pitExit, bool trackEntry, bool driverChanged)
    {
        var issues = SurfaceIssues(onPitRoad, trackSurface);
        if (RaceSessionFlagRules.IsYellowOrCaution(sessionFlags)) issues |= LapValidityIssue.YellowOrCaution;
        if (pitEntry) issues |= LapValidityIssue.PitEntry;
        if (pitExit) issues |= LapValidityIssue.PitExit;
        if (trackEntry) issues |= LapValidityIssue.TrackEntry;
        if (driverChanged) issues |= LapValidityIssue.DriverChange;
        return issues;
    }

    private static LapValidityIssue SurfaceIssues(bool onPitRoad, int? trackSurface)
    {
        var issues = LapValidityIssue.None;
        if (onPitRoad) issues |= LapValidityIssue.PitRoad;
        if (InvalidSurface(trackSurface)) issues |= LapValidityIssue.InvalidTrackSurface;
        return issues;
    }

    private bool DetectDriverChange(CarMemory state, int? userId, string name, int? teamId,
        string teamName, int lap, bool onPitRoad, DateTimeOffset observedAt)
    {
        var changed = state.DriverUserId is > 0 && userId is > 0 && state.DriverUserId != userId;
        if (changed)
        {
            CloseDriverStint(state, observedAt);
            AddDriverChange(new(state.CarIndex, teamId ?? state.TeamId,
                state.DriverUserId!.Value, state.DriverName, userId!.Value, name,
                lap, onPitRoad, observedAt));
        }
        state.DriverUserId = userId;
        state.DriverName = string.IsNullOrWhiteSpace(name) ? "Unknown" : name;
        state.TeamId = teamId;
        state.TeamName = teamName;
        return changed;
    }

    private static void AddHighFrequency(CarMemory state, CarStateSample sample)
    {
        state.HighFrequency.Enqueue(sample);
        var cutoff = sample.ObservedAt - HighFrequencyWindow;
        while (state.HighFrequency.Count > MaxHighFrequencySamplesPerCar ||
               state.HighFrequency.TryPeek(out var oldest) && oldest.ObservedAt < cutoff)
            state.HighFrequency.Dequeue();
    }

    private static void ObserveLapGap(CarMemory state, CarStateSample sample)
    {
        if (state.GapAccumulator is null || state.GapAccumulator.Lap != sample.Lap)
        {
            if (state.GapAccumulator is not null && sample.Lap > state.GapAccumulator.Lap)
                CompleteGapLap(state, sample.ObservedAt);
            state.GapAccumulator = new LapGapAccumulator(sample.Lap);
        }
        state.GapAccumulator.Observe(sample);
    }

    private static void CompleteGapLap(CarMemory state, DateTimeOffset completedAt)
    {
        var accumulator = state.GapAccumulator;
        if (accumulator is null || accumulator.ValidSamples < 2 ||
            accumulator.StartGapSeconds is not double startGap ||
            accumulator.EndGapSeconds is not double endGap)
            return;

        var coverage = Math.Clamp(accumulator.MaximumLapDistance - accumulator.MinimumLapDistance, 0, 1);
        var coverageFactor = Math.Clamp(coverage / .8, 0, 1);
        var sampleFactor = Math.Clamp(accumulator.ValidSamples / 20d, 0, 1);
        var confidence = (.7 * coverageFactor + .3 * sampleFactor) * (accumulator.Contaminated ? .4 : 1);
        var startRelation = Relation(startGap);
        var endRelation = Relation(endGap);
        var passed = startRelation is RelativeCarPosition.Ahead or RelativeCarPosition.Behind &&
                     endRelation is RelativeCarPosition.Ahead or RelativeCarPosition.Behind &&
                     startRelation != endRelation;
        var implausibleChange = Math.Abs(startGap - endGap) > 30 ||
                                accumulator.MaximumAbsoluteGapSeconds - accumulator.MinimumAbsoluteGapSeconds > 30;
        var contaminated = accumulator.Contaminated || implausibleChange ||
                           accumulator.StartLapDifference != accumulator.EndLapDifference;
        var reliable = !contaminated && !passed && coverage >= .75 && accumulator.ValidSamples >= 20;
        state.RecentGapLaps.Enqueue(new(state.CarIndex, accumulator.Lap, startGap, endGap,
            accumulator.MinimumAbsoluteGapSeconds, accumulator.MaximumAbsoluteGapSeconds,
            Math.Abs(startGap) - Math.Abs(endGap), accumulator.ValidSamples, coverage,
            startRelation, endRelation, accumulator.StartLapDifference, accumulator.EndLapDifference,
            passed, contaminated, reliable,
            Math.Round(Math.Clamp(confidence, 0, 1), 3), completedAt)
        {
            InvalidatingIssues = accumulator.InvalidatingIssues
        });
        while (state.RecentGapLaps.Count > MaxRecentLapsPerCar) state.RecentGapLaps.Dequeue();
    }

    private static RelativeCarPosition Relation(double gapSeconds) => gapSeconds switch
    {
        > .1 => RelativeCarPosition.Ahead,
        < -.1 => RelativeCarPosition.Behind,
        _ => RelativeCarPosition.Alongside
    };

    private void CloseCarStint(CarMemory state, DateTimeOffset completedAt)
    {
        if (state.CurrentStint.Count == 0) return;
        var laps = state.CurrentStint.ToArray();
        var clean = laps.Where(sample => sample.Valid).ToArray();
        state.CompletedStints.Enqueue(new(state.CarIndex, state.StintId, laps[0].Lap, laps[^1].Lap,
            laps.Length, clean.Length, clean.Length == 0 ? null : Median(clean.Select(x => x.LapTimeSeconds)),
            DominantTyre(laps), laps.Where(x => x.DriverUserId is > 0).Select(x => x.DriverUserId!.Value).Distinct().ToArray(),
            completedAt));
        while (state.CompletedStints.Count > MaxCompletedStintsPerCar) state.CompletedStints.Dequeue();
        state.CurrentStint.Clear();
    }

    private static void CloseDriverStint(CarMemory state, DateTimeOffset completedAt)
    {
        if (state.CurrentDriverStint.Count == 0) return;
        var laps = state.CurrentDriverStint.ToArray();
        var clean = laps.Where(sample => sample.Valid && !sample.DriverTransition).ToArray();
        state.CompletedDriverStints.Enqueue(new(state.CarIndex, state.DriverUserId, state.DriverName,
            laps[0].Lap, laps[^1].Lap, laps.Length, clean.Length,
            clean.Length == 0 ? null : Median(clean.Select(x => x.LapTimeSeconds)), completedAt));
        while (state.CompletedDriverStints.Count > MaxDriverStintsPerCar) state.CompletedDriverStints.Dequeue();
        state.CurrentDriverStint.Clear();
    }

    private void ObserveWeather(RaceSnapshot snapshot)
    {
        var raining = snapshot.Weather.Precipitation is double precipitation ? precipitation > 0 : (bool?)null;
        var changed = _lastWetness is not null && snapshot.Weather.TrackWetness != _lastWetness ||
                      _lastRaining is not null && raining != _lastRaining ||
                      _lastDeclaredWet is not null && snapshot.Weather.DeclaredWet != _lastDeclaredWet;
        if (changed)
        {
            var previous = $"{_lastWetness}/{_lastRaining}/{_lastDeclaredWet}";
            var current = $"{snapshot.Weather.TrackWetness}/{raining}/{snapshot.Weather.DeclaredWet}";
            AddEvent(new(RaceEventKind.WeatherChange, null, snapshot.Lap, previous, current, snapshot.Timestamp));
        }
        _lastWetness = snapshot.Weather.TrackWetness;
        _lastRaining = raining;
        _lastDeclaredWet = snapshot.Weather.DeclaredWet;
    }

    private void AddWeatherSample(RaceSnapshot snapshot)
    {
        _weather.Enqueue(new(snapshot.Lap, snapshot.Weather.TrackWetness, snapshot.Weather.Precipitation,
            snapshot.Weather.TrackTemperatureC, snapshot.Timestamp));
        while (_weather.Count > MaxWeatherSamples) _weather.Dequeue();
    }

    private void AddDriverChange(DriverChangeEvent value)
    {
        _driverChanges.Enqueue(value);
        while (_driverChanges.Count > MaxDriverChangeEvents) _driverChanges.Dequeue();
    }

    private void AddEvent(RaceIntelligenceEvent value)
    {
        EventRecorded?.Invoke(value);
        _events.Enqueue(value);
        while (_events.Count > MaxRaceEvents) _events.Dequeue();
    }

    private CarMemory? PlayerMemory() => _cars.Values.FirstOrDefault(state => state.IsPlayer);

    private static bool HasNearbyTraffic(RaceSnapshot snapshot) => snapshot.Opponents.Any(opponent =>
        !opponent.OnPitRoad && opponent.LapDifference == 0 && opponent.GapSeconds is double gap && Math.Abs(gap) is > .1 and < 1.5);

    private static bool InvalidSurface(int? surface) => surface is not null and not 3;
    private static string? DominantTyre(IEnumerable<CarLapSummary> laps) => laps
        .Where(lap => !string.IsNullOrWhiteSpace(lap.TyreCompound))
        .GroupBy(lap => lap.TyreCompound, StringComparer.OrdinalIgnoreCase)
        .OrderByDescending(group => group.Count()).Select(group => group.Key).FirstOrDefault();
    private static double Median(IEnumerable<double> source)
    {
        var values = source.Order().ToArray();
        return values.Length % 2 == 1 ? values[values.Length / 2] :
            (values[values.Length / 2 - 1] + values[values.Length / 2]) / 2;
    }
    private static string SessionKey(RaceSnapshot snapshot) =>
        $"{(snapshot.IsSimulated ? "simulation" : "iracing")}\n{snapshot.SessionId}\n{snapshot.SubSessionId}\n{snapshot.TrackCode}\n{snapshot.SessionName}\n{snapshot.SessionType}";

    private sealed class CarMemory
    {
        public CarMemory(int carIndex, int lap, double lapDistance, bool onPitRoad, int? trackSurface, string? tyreCompound,
            int? driverUserId, string driverName, int? teamId, string teamName, double? lapStartFuel)
        {
            CarIndex = carIndex;
            LastLap = lap;
            OnPitRoad = onPitRoad;
            TrackSurface = trackSurface;
            TyreCompound = tyreCompound;
            DriverUserId = driverUserId;
            DriverName = driverName;
            TeamId = teamId;
            TeamName = teamName;
            LapStartFuel = lapStartFuel;
            LapValidityIssues = SurfaceIssues(onPitRoad, trackSurface);
            if (!double.IsFinite(lapDistance) || lapDistance > .05)
                LapValidityIssues |= LapValidityIssue.PartialObservation;
        }

        public int CarIndex { get; }
        public bool IsPlayer { get; set; }
        public int LastLap { get; set; }
        public bool OnPitRoad { get; set; }
        public int? TrackSurface { get; set; }
        public string? TyreCompound { get; set; }
        public int? DriverUserId { get; set; }
        public string DriverName { get; set; }
        public int? TeamId { get; set; }
        public string TeamName { get; set; }
        public int StintId { get; set; } = 1;
        public bool StintStartConfirmedFromPitExit { get; set; }
        public LapValidityIssue LapValidityIssues { get; set; }
        public bool DriverChangedDuringLap { get; set; }
        public double? LapStartFuel { get; set; }
        public double TrackTemperatureTotal { get; set; }
        public int TrackTemperatureSamples { get; set; }
        public int TrafficSamples { get; set; }
        public int ObservationSamples { get; set; }
        public Queue<CarStateSample> HighFrequency { get; } = new();
        public LapGapAccumulator? GapAccumulator { get; set; }
        public Queue<LapGapSummary> RecentGapLaps { get; } = new();
        public Queue<CarLapSummary> RecentLaps { get; } = new();
        public Queue<CarLapSummary> CurrentStint { get; } = new();
        public Queue<CarLapSummary> CurrentDriverStint { get; } = new();
        public Queue<StintSummary> CompletedStints { get; } = new();
        public Queue<DriverStintSummary> CompletedDriverStints { get; } = new();
    }

    private sealed class LapGapAccumulator(int lap)
    {
        public int Lap { get; } = lap;
        public double? StartGapSeconds { get; private set; }
        public double? EndGapSeconds { get; private set; }
        public double MinimumAbsoluteGapSeconds { get; private set; } = double.PositiveInfinity;
        public double MaximumAbsoluteGapSeconds { get; private set; }
        public double MinimumLapDistance { get; private set; } = double.PositiveInfinity;
        public double MaximumLapDistance { get; private set; }
        public int ValidSamples { get; private set; }
        public bool Contaminated { get; private set; }
        public LapValidityIssue InvalidatingIssues { get; private set; }
        public int StartLapDifference { get; private set; }
        public int EndLapDifference { get; private set; }
        private double? LastGapSeconds { get; set; }
        private DateTimeOffset? LastObservedAt { get; set; }

        public void Observe(CarStateSample sample)
        {
            var invalidSurface = InvalidSurface(sample.TrackSurface);
            if (sample.OnPitRoad || invalidSurface || sample.InvalidatingIssues != LapValidityIssue.None)
            {
                Contaminated = true;
                InvalidatingIssues |= sample.InvalidatingIssues | SurfaceIssues(sample.OnPitRoad, sample.TrackSurface);
            }
            if (sample.GapSeconds is not double gap || !double.IsFinite(gap) || sample.OnPitRoad || invalidSurface ||
                sample.InvalidatingIssues != LapValidityIssue.None)
                return;

            var lapDistance = double.IsFinite(sample.LapDistance)
                ? Math.Clamp(sample.LapDistance, 0, .999999)
                : 0;
            StartGapSeconds ??= gap;
            EndGapSeconds = gap;
            if (ValidSamples == 0) StartLapDifference = sample.LapDifference;
            else if (sample.LapDifference != EndLapDifference) Contaminated = true;
            EndLapDifference = sample.LapDifference;
            if (LastGapSeconds is double previousGap && LastObservedAt is DateTimeOffset previousTime &&
                sample.ObservedAt - previousTime <= TimeSpan.FromSeconds(2) && Math.Abs(gap - previousGap) > 5)
                Contaminated = true;
            LastGapSeconds = gap;
            LastObservedAt = sample.ObservedAt;
            var absoluteGap = Math.Abs(gap);
            MinimumAbsoluteGapSeconds = Math.Min(MinimumAbsoluteGapSeconds, absoluteGap);
            MaximumAbsoluteGapSeconds = Math.Max(MaximumAbsoluteGapSeconds, absoluteGap);
            MinimumLapDistance = Math.Min(MinimumLapDistance, lapDistance);
            MaximumLapDistance = Math.Max(MaximumLapDistance, lapDistance);
            ValidSamples++;
        }

        public void Contaminate(LapValidityIssue issues)
        {
            Contaminated = true;
            InvalidatingIssues |= issues;
        }
    }
}
