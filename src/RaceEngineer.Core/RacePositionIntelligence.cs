namespace RaceEngineer.Core;

public sealed record NetClassPositionEstimate(
    string Status,
    int? CurrentClassPosition,
    int? EstimatedNetClassPosition,
    int CarsAheadOwingCycle,
    int CarsBehindOnAdvancedCycle,
    double Confidence);

public sealed record OpponentPositionLossEstimate(
    string Status,
    int? CarIndex,
    string? CarNumber,
    string? DriverName,
    int? PreviousClassPosition,
    int? CurrentClassPosition,
    int PositionsLost,
    bool OffTrackEvidence,
    bool SlowLapEvidence,
    double Confidence,
    DateTimeOffset? ObservedAt);

public sealed record FasterClassTrafficEstimate(
    string Status,
    string? ClassName,
    int PackSize,
    double? NearestGapSeconds,
    double? EstimatedCatchLaps,
    string? ArrivalWindow,
    double Confidence);

public sealed record RacePositionIntelligence(
    NetClassPositionEstimate NetPosition,
    OpponentPositionLossEstimate PositionLoss,
    FasterClassTrafficEstimate FasterClassTraffic);

/// <summary>
/// Bounded, session-local position intelligence. It derives pit-cycle position,
/// suspicious opponent position loss, and faster-class traffic from snapshots;
/// it never claims an incident or exact net position without supporting state.
/// </summary>
public sealed class RacePositionIntelligenceAnalyzer
{
    private const int MaxPositionEvents = 128;
    private const int MaxRecentLapsPerCar = 8;
    private static readonly TimeSpan PositionEventLifetime = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan PositionLossConfirmation = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan PositionLossEvidenceWindow = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan ContinuousOffTrackEvidence = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ObservationContinuityLimit = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan PitTransitionSuppression = TimeSpan.FromSeconds(10);
    private readonly Dictionary<int, CarState> _cars = new();
    private readonly Queue<PositionLossEvent> _positionLosses = new();
    private string? _sessionKey;
    private DateTimeOffset? _lastTimestamp;
    private int? _firstObservedLap;

    public void Observe(RaceSnapshot snapshot)
    {
        var key = SessionKey(snapshot);
        if (!string.Equals(_sessionKey, key, StringComparison.Ordinal) ||
            _firstObservedLap is int firstLap && snapshot.Lap < firstLap)
        {
            Reset();
            _sessionKey = key;
        }
        if (_lastTimestamp == snapshot.Timestamp) return;
        _lastTimestamp = snapshot.Timestamp;
        _firstObservedLap ??= snapshot.Lap;

        ObserveCar(snapshot.PlayerCarIndex, snapshot.Lap, snapshot.LapDistance, snapshot.LastLapSeconds,
            snapshot.OnPitRoad, snapshot.TrackSurface, snapshot.OverallPosition,
            snapshot.ClassPosition, snapshot.PlayerClassId, snapshot.PlayerClassName,
            null, snapshot.ActiveDriverName, snapshot.FastRepairsUsed, true, snapshot.Timestamp);

        foreach (var opponent in snapshot.Opponents)
            ObserveCar(opponent.CarIndex, opponent.Lap, opponent.LapDistance, opponent.LastLapSeconds,
                opponent.OnPitRoad, opponent.TrackSurface, Positive(opponent.Position),
                Positive(opponent.ClassPosition), opponent.ClassId, opponent.ClassName,
                opponent.CarNumber, opponent.DriverName, opponent.FastRepairsUsed, false, snapshot.Timestamp);

        var cutoff = snapshot.Timestamp - PositionEventLifetime;
        while (_positionLosses.TryPeek(out var oldest) && oldest.ObservedAt < cutoff)
            _positionLosses.Dequeue();
    }

    public RacePositionIntelligence Analyze(RaceSnapshot snapshot) => new(
        AnalyzeNetPosition(snapshot),
        AnalyzePositionLoss(snapshot),
        AnalyzeFasterClassTraffic(snapshot));

    public void Reset()
    {
        _cars.Clear();
        _positionLosses.Clear();
        _sessionKey = null;
        _lastTimestamp = null;
        _firstObservedLap = null;
    }

    private void ObserveCar(int carIndex, int lap, double lapDistance, double? lastLapSeconds, bool onPitRoad,
        int? trackSurface, int? overallPosition, int? classPosition, int? classId,
        string className, string? carNumber, string? driverName, int? fastRepairsUsed, bool isPlayer,
        DateTimeOffset observedAt)
    {
        if (carIndex is < 0 or >= RaceIntelligenceStore.MaxCars) return;
        if (!_cars.TryGetValue(carIndex, out var state))
        {
            _cars[carIndex] = new(carIndex, lap, lapDistance, onPitRoad, overallPosition, classPosition,
                classId, className, carNumber, driverName, fastRepairsUsed, isPlayer, observedAt);
            return;
        }

        var observationContinuous = observedAt >= state.LastObservedAt &&
                                    observedAt - state.LastObservedAt <= ObservationContinuityLimit;
        if (!observationContinuous)
            state.PendingPositionLoss = null;

        var enteredPit = !state.OnPitRoad && onPitRoad;
        var exitedPit = state.OnPitRoad && !onPitRoad;
        if (enteredPit || exitedPit)
        {
            state.LastPitTransitionAt = observedAt;
            state.PendingPositionLoss = null;
        }
        if (enteredPit)
        {
            state.PitEntryLap = lap;
            state.PitEntryAt = observedAt;
            state.PitEntryFastRepairsUsed = fastRepairsUsed;
        }
        if (exitedPit)
        {
            var duration = state.PitEntryAt is DateTimeOffset entryAt ? observedAt - entryAt : TimeSpan.Zero;
            var isEarlyAbnormalStop = state.PitEntryLap is null or <= 2;
            var fastRepairKnownAndUnchanged = state.PitEntryFastRepairsUsed is int before &&
                                               fastRepairsUsed is int after && before == after;
            if (!isEarlyAbnormalStop && duration >= TimeSpan.FromSeconds(5) && fastRepairKnownAndUnchanged)
                state.PendingPitCycleExitLap = lap;
            else
                state.UncertainPitVisits++;
            state.PitEntryLap = null;
            state.PitEntryAt = null;
            state.PitEntryFastRepairsUsed = null;
        }

        var positionsLost = state.ClassPosition is > 0 && classPosition is > 0
            ? classPosition.Value - state.ClassPosition.Value : 0;
        var baseline = state.RecentLapTimes.Count >= 2 ? Median(state.RecentLapTimes) : (double?)null;
        var slowLap = lastLapSeconds is > 30 && baseline is double normal && lastLapSeconds > normal + 2.5;
        var offTrack = trackSurface is not null and not 3;
        var pitTransitionRecent = state.LastPitTransitionAt is DateTimeOffset pitTransition &&
                                  observedAt - pitTransition < PitTransitionSuppression;
        var startupSuppressed = lap <= 2;

        if (!isPlayer && state.PendingPositionLoss is PositionLossCandidate pending)
        {
            if (!observationContinuous || enteredPit || exitedPit || state.OnPitRoad || onPitRoad ||
                pitTransitionRecent || classPosition is not > 0 ||
                classPosition <= pending.PreviousClassPosition + 1)
            {
                state.PendingPositionLoss = null;
            }
            else
            {
                pending.CurrentClassPosition = Math.Max(pending.CurrentClassPosition, classPosition.Value);
                pending.PositionsLost = Math.Max(pending.PositionsLost,
                    pending.CurrentClassPosition - pending.PreviousClassPosition);
                pending.SlowLapEvidence |= slowLap;
                if (offTrack)
                {
                    pending.FirstOffTrackAt ??= observedAt;
                    pending.LastOffTrackAt = observedAt;
                }

                var continuouslyOffTrack = pending.FirstOffTrackAt is DateTimeOffset offTrackAt &&
                                           pending.LastOffTrackAt is DateTimeOffset lastOffTrackAt &&
                                           lastOffTrackAt - offTrackAt >= ContinuousOffTrackEvidence;
                var elapsed = observedAt - pending.ObservedAt;
                if (elapsed >= PositionLossConfirmation &&
                    (pending.SlowLapEvidence || continuouslyOffTrack))
                {
                    _positionLosses.Enqueue(new(carIndex, carNumber ?? state.CarNumber,
                        driverName ?? state.DriverName, pending.PreviousClassPosition,
                        pending.CurrentClassPosition, pending.PositionsLost,
                        continuouslyOffTrack, pending.SlowLapEvidence, observedAt));
                    while (_positionLosses.Count > MaxPositionEvents) _positionLosses.Dequeue();
                    state.PendingPositionLoss = null;
                }
                else if (elapsed > PositionLossEvidenceWindow)
                {
                    state.PendingPositionLoss = null;
                }
            }
        }

        if (!isPlayer && state.PendingPositionLoss is null && positionsLost >= 2 &&
            observationContinuous && !startupSuppressed && !state.OnPitRoad && !onPitRoad &&
            !pitTransitionRecent)
        {
            state.PendingPositionLoss = new(state.ClassPosition!.Value, classPosition!.Value,
                positionsLost, observedAt, slowLap,
                offTrack ? observedAt : null,
                offTrack ? observedAt : null);
        }

        if (lap > state.Lap && lastLapSeconds is > 30 and < 1200 && !onPitRoad)
        {
            state.RecentLapTimes.Enqueue(lastLapSeconds.Value);
            while (state.RecentLapTimes.Count > MaxRecentLapsPerCar) state.RecentLapTimes.Dequeue();
            if (state.PendingPitCycleExitLap is int exitLap && lap > exitLap)
            {
                state.PitEntries++;
                state.PendingPitCycleExitLap = null;
            }
        }

        state.Lap = lap;
        state.LapDistance = lapDistance;
        state.OnPitRoad = onPitRoad;
        state.OverallPosition = overallPosition;
        state.ClassPosition = classPosition;
        state.ClassId = classId;
        state.ClassName = className;
        state.CarNumber = carNumber;
        state.DriverName = driverName;
        state.FastRepairsUsed = fastRepairsUsed;
        state.LastObservedAt = observedAt;
    }

    private NetClassPositionEstimate AnalyzeNetPosition(RaceSnapshot snapshot)
    {
        if (snapshot.ClassPosition is not > 0 || !_cars.TryGetValue(snapshot.PlayerCarIndex, out var player))
            return new("unavailable", snapshot.ClassPosition, null, 0, 0, 0);

        var sameClass = snapshot.Opponents.Where(opponent => SameClass(snapshot, opponent)).ToArray();
        if (sameClass.Length == 0 || player.PitEntries == 0 && sameClass.All(opponent =>
                !_cars.TryGetValue(opponent.CarIndex, out var state) || state.PitEntries == 0))
            return new("insufficient_pit_cycle_data", snapshot.ClassPosition, null, 0, 0, 0);

        if (player.UncertainPitVisits > 0)
            return new("uncertain_pit_service", snapshot.ClassPosition, null, 0, 0, 0);

        var uncertainOpponents = sameClass.Count(opponent =>
            _cars.TryGetValue(opponent.CarIndex, out var state) && state.UncertainPitVisits > 0);

        var aheadOwingCycle = sameClass.Count(opponent => opponent.ClassPosition > 0 &&
            opponent.ClassPosition < snapshot.ClassPosition &&
            _cars.TryGetValue(opponent.CarIndex, out var state) && state.UncertainPitVisits == 0 &&
            state.PitEntries < player.PitEntries);
        var behindOnAdvancedCycle = sameClass.Count(opponent => opponent.ClassPosition > snapshot.ClassPosition &&
            _cars.TryGetValue(opponent.CarIndex, out var state) && state.UncertainPitVisits == 0 &&
            state.PitEntries > player.PitEntries);
        var estimated = Math.Clamp(snapshot.ClassPosition.Value - aheadOwingCycle + behindOnAdvancedCycle,
            1, sameClass.Length + 1);
        if (estimated == snapshot.ClassPosition)
            return new("cycle_balanced", snapshot.ClassPosition, estimated, 0, 0, .75);

        var observedFromStart = _firstObservedLap is <= 3;
        var confidence = (observedFromStart ? .82 : .58) - Math.Min(.2, uncertainOpponents * .03);
        return new("estimated", snapshot.ClassPosition, estimated, aheadOwingCycle,
            behindOnAdvancedCycle, confidence);
    }

    private OpponentPositionLossEstimate AnalyzePositionLoss(RaceSnapshot snapshot)
    {
        var candidate = _positionLosses
            .Where(item => snapshot.Timestamp - item.ObservedAt <= PositionEventLifetime)
            .Where(item => snapshot.Opponents.Any(opponent => opponent.CarIndex == item.CarIndex &&
                SameClass(snapshot, opponent)))
            .OrderByDescending(item => item.PreviousClassPosition == 1)
            .ThenByDescending(item => item.PositionsLost)
            .ThenByDescending(item => item.ObservedAt)
            .FirstOrDefault();
        if (candidate is null)
            return new("none", null, null, null, null, null, 0, false, false, 0, null);

        var confidence = .64 + (candidate.PositionsLost >= 3 ? .06 : 0) +
                         (candidate.OffTrackEvidence ? .14 : 0) +
                         (candidate.SlowLapEvidence ? .12 : 0);
        return new("possible_issue", candidate.CarIndex, candidate.CarNumber,
            candidate.DriverName, candidate.PreviousClassPosition, candidate.CurrentClassPosition,
            candidate.PositionsLost, candidate.OffTrackEvidence, candidate.SlowLapEvidence,
            Math.Min(confidence, .9), candidate.ObservedAt);
    }

    private static FasterClassTrafficEstimate AnalyzeFasterClassTraffic(RaceSnapshot snapshot)
    {
        var playerReference = snapshot.LastLapSeconds is > 30 and < 1200
            ? snapshot.LastLapSeconds : snapshot.BestLapSeconds;
        if (playerReference is not > 30)
            return new("unavailable", null, 0, null, null, null, 0);

        var fasterClasses = snapshot.Opponents
            .Where(opponent => !SameClass(snapshot, opponent) && !opponent.OnPitRoad &&
                opponent.LastLapSeconds is > 30 and < 1200)
            .GroupBy(opponent => ClassKey(opponent.ClassId, opponent.ClassName))
            .Select(group => new
            {
                Cars = group.ToArray(),
                MedianLap = Median(group.Select(car => car.LastLapSeconds!.Value))
            })
            .Where(group => playerReference.Value - group.MedianLap >= 2)
            .ToArray();

        var arrivals = fasterClasses.SelectMany(group => group.Cars
                .Where(car => car.GapSeconds is not null && AdjacentOpponentDirection.Matches(car, ahead: false) &&
                              AdjacentOpponentDirection.Distance(car) > .1)
                .Select(car => new
                {
                    Car = car,
                    Group = group,
                    Gap = Math.Abs(car.GapSeconds!.Value),
                    CatchLaps = Math.Abs(car.GapSeconds.Value) / (playerReference.Value - group.MedianLap)
                }))
            .Where(item => item.CatchLaps <= 2)
            .OrderBy(item => item.CatchLaps)
            .ToArray();
        if (arrivals.Length == 0)
            return new("none", null, 0, null, null, null, .7);

        var nearest = arrivals[0];
        var pack = arrivals.Count(item =>
            ClassKey(item.Car.ClassId, item.Car.ClassName) == ClassKey(nearest.Car.ClassId, nearest.Car.ClassName) &&
            item.CatchLaps <= nearest.CatchLaps + .5 && item.Gap <= nearest.Gap + 15);
        var arrivalWindow = nearest.CatchLaps <= 1 ? "within_one_lap" : "within_two_laps";
        var confidence = Math.Min(.9, .76 + (pack >= 2 ? .08 : 0) +
            (nearest.Group.Cars.Length >= 2 ? .04 : 0));
        return new("approaching", nearest.Car.ClassName, pack, nearest.Gap,
            nearest.CatchLaps, arrivalWindow, confidence);
    }

    private static bool SameClass(RaceSnapshot snapshot, OpponentSnapshot opponent) =>
        snapshot.PlayerClassId is int classId && opponent.ClassId is int opponentClassId
            ? classId == opponentClassId
            : !string.IsNullOrWhiteSpace(snapshot.PlayerClassName) &&
              snapshot.PlayerClassName != "Unknown" &&
              string.Equals(snapshot.PlayerClassName, opponent.ClassName, StringComparison.OrdinalIgnoreCase);

    private static string ClassKey(int? classId, string className) => classId is int id
        ? $"id:{id}" : $"name:{className.Trim().ToLowerInvariant()}";
    private static int? Positive(int value) => value > 0 ? value : null;
    private static double Median(IEnumerable<double> source)
    {
        var values = source.Order().ToArray();
        return values.Length % 2 == 1 ? values[values.Length / 2] :
            (values[values.Length / 2 - 1] + values[values.Length / 2]) / 2;
    }
    private static string SessionKey(RaceSnapshot snapshot) =>
        $"{snapshot.IsSimulated}\n{snapshot.SessionId}\n{snapshot.SubSessionId}\n{snapshot.TrackCode}\n{snapshot.SessionName}\n{snapshot.SessionType}";

    private sealed class CarState(int carIndex, int lap, double lapDistance, bool onPitRoad, int? overallPosition,
        int? classPosition, int? classId, string className, string? carNumber,
        string? driverName, int? fastRepairsUsed, bool isPlayer, DateTimeOffset observedAt)
    {
        public int CarIndex { get; } = carIndex;
        public int Lap { get; set; } = lap;
        public double LapDistance { get; set; } = lapDistance;
        public bool OnPitRoad { get; set; } = onPitRoad;
        public int? OverallPosition { get; set; } = overallPosition;
        public int? ClassPosition { get; set; } = classPosition;
        public int? ClassId { get; set; } = classId;
        public string ClassName { get; set; } = className;
        public string? CarNumber { get; set; } = carNumber;
        public string? DriverName { get; set; } = driverName;
        public bool IsPlayer { get; } = isPlayer;
        public int PitEntries { get; set; }
        public int UncertainPitVisits { get; set; }
        public int? FastRepairsUsed { get; set; } = fastRepairsUsed;
        public int? PitEntryLap { get; set; }
        public DateTimeOffset? PitEntryAt { get; set; }
        public int? PitEntryFastRepairsUsed { get; set; }
        public int? PendingPitCycleExitLap { get; set; }
        public DateTimeOffset? LastPitTransitionAt { get; set; }
        public PositionLossCandidate? PendingPositionLoss { get; set; }
        public DateTimeOffset LastObservedAt { get; set; } = observedAt;
        public Queue<double> RecentLapTimes { get; } = new();
    }

    private sealed record PositionLossEvent(int CarIndex, string? CarNumber, string? DriverName,
        int? PreviousClassPosition, int? CurrentClassPosition, int PositionsLost,
        bool OffTrackEvidence, bool SlowLapEvidence, DateTimeOffset ObservedAt);

    private sealed class PositionLossCandidate(
        int previousClassPosition,
        int currentClassPosition,
        int positionsLost,
        DateTimeOffset observedAt,
        bool slowLapEvidence,
        DateTimeOffset? firstOffTrackAt,
        DateTimeOffset? lastOffTrackAt)
    {
        public int PreviousClassPosition { get; } = previousClassPosition;
        public int CurrentClassPosition { get; set; } = currentClassPosition;
        public int PositionsLost { get; set; } = positionsLost;
        public DateTimeOffset ObservedAt { get; } = observedAt;
        public bool SlowLapEvidence { get; set; } = slowLapEvidence;
        public DateTimeOffset? FirstOffTrackAt { get; set; } = firstOffTrackAt;
        public DateTimeOffset? LastOffTrackAt { get; set; } = lastOffTrackAt;
    }
}
