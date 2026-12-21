namespace RaceEngineer.Core;

public sealed record PersonalSectorTrend(string Status, int? SectorNumber, int? FirstLap, int? LastLap,
    double? FirstSeconds, double? LatestSeconds, double? LossSeconds, int ValidLapCount);

public sealed record SectorTimingComparison(
    string Status,
    OpponentSnapshot? Opponent,
    int? SectorNumber,
    double? PlayerSeconds,
    double? OpponentSeconds,
    double? OpponentGainSeconds,
    int? PlayerLap,
    int? OpponentLap,
    DateTimeOffset? CompletedAt,
    int RecentGainSectorCount,
    double? RecentCombinedGainSeconds,
    double? LatestGainThresholdSeconds,
    double? LatestGainRatio,
    int SameSectorGainLapCount,
    double? SameSectorMinimumGainSeconds,
    double Confidence,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Records official iRacing timing sectors from the 60 Hz position stream.
/// A sector is accepted only when both boundary crossings were observed without
/// a yellow/caution, pit-road sample, invalid surface, stale sample or position jump.
/// </summary>
public sealed class SectorTimingComparisonTracker
{
    private const int SamplesPerCarAndSector = 8;
    private readonly object _gate = new();
    private readonly Dictionary<int, CarTimingState> _cars = new();
    private readonly Dictionary<(int CarIndex, int SectorIndex), Queue<SectorSample>> _samples = new();
    private readonly HashSet<(int CarIndex, int Lap)> _invalidLaps = [];
    private string? _sessionKey;
    private double[] _sectorStarts = [];
    private readonly HashSet<int> _personalInvalidLaps = [];
    private readonly HashSet<(int Lap, int Sector)> _personalTrafficSegments = [];
    private int? _personalDriverId;
    private TrackWetnessState? _personalWetness;
    private int _personalContextStartLap;
    private int _personalPitExclusionLap = -1;

    public PersonalSectorTrend ComparePersonal(RaceSnapshot snapshot)
    {
        lock (_gate)
        {
            if (!snapshot.IsConnected || snapshot.DataAge > TimeSpan.FromMilliseconds(500))
                return new("unavailable", null, null, null, null, null, null, 0);
            if (_sectorStarts.Length < 2) return new("sector_metadata_unavailable", null, null, null, null, null, null, 0);
            var bySector = Enumerable.Range(0, _sectorStarts.Length).Select(sector =>
                _samples.TryGetValue((snapshot.PlayerCarIndex, sector), out var samples)
                    ? samples.Where(sample => sample.Lap < snapshot.Lap && sample.Lap >= _personalContextStartLap &&
                        !_personalInvalidLaps.Contains(sample.Lap) && !_personalTrafficSegments.Contains((sample.Lap, sample.SectorIndex)) &&
                        !_invalidLaps.Contains((snapshot.PlayerCarIndex, sample.Lap)))
                        .GroupBy(sample => sample.Lap).ToDictionary(group => group.Key, group => group.Last()) : new Dictionary<int, SectorSample>()).ToArray();
            var comparable = bySector.Select((sector, index) => new { Sector = sector, Index = index,
                    Laps = sector.Keys.OrderBy(lap => lap).TakeLast(3).ToArray() })
                .Where(item => item.Laps.Length == 3 && item.Laps[2] - item.Laps[0] == 2 && item.Laps[2] >= snapshot.Lap - 2).ToArray();
            if (comparable.Length == 0) return new("collecting", null, null, null, null, null, null, 0);
            var worsening = comparable.Select(item => new { item.Index, item.Laps,
                First = item.Sector[item.Laps[0]].Seconds, Middle = item.Sector[item.Laps[1]].Seconds, Last = item.Sector[item.Laps[2]].Seconds })
                .Where(item => item.Middle - item.First >= .15 && item.Last - item.Middle >= .15)
                .OrderByDescending(item => item.Last - item.First).FirstOrDefault();
            return worsening is null ? new("stable", null, null, null, null, null, null, 3)
                : new("worsening", worsening.Index + 1, worsening.Laps[0], worsening.Laps[2], worsening.First, worsening.Last,
                    worsening.Last - worsening.First, 3);
        }
    }

    public void Observe(RaceSnapshot snapshot)
    {
        lock (_gate) ObserveCore(snapshot);
    }

    public SectorTimingComparison CompareBehind(RaceSnapshot snapshot)
    {
        lock (_gate) return CompareBehindCore(snapshot);
    }

    public void Reset()
    {
        lock (_gate) ResetCore();
    }

    private void ObserveCore(RaceSnapshot snapshot)
    {
        if (snapshot.Lap < 0) return;
        var sessionKey = $"{snapshot.SessionId}\n{snapshot.SubSessionId}\n{snapshot.SessionName}\n{snapshot.TrackCode}";
        var starts = NormalizeStarts(snapshot.SectorStartPercentages);
        if (!string.Equals(_sessionKey, sessionKey, StringComparison.Ordinal) ||
            !starts.SequenceEqual(_sectorStarts))
        {
            ResetCore();
            _sessionKey = sessionKey;
            _sectorStarts = starts;
        }
        if (_sectorStarts.Length < 2 || !snapshot.IsConnected || snapshot.DataAge > TimeSpan.FromMilliseconds(500))
        {
            _personalInvalidLaps.Add(snapshot.Lap);
            return;
        }

        if (!_cars.ContainsKey(snapshot.PlayerCarIndex)) _personalInvalidLaps.Add(snapshot.Lap);
        if (_cars.TryGetValue(snapshot.PlayerCarIndex, out var personalPrevious) && snapshot.Timestamp > personalPrevious.Timestamp &&
            (snapshot.Timestamp - personalPrevious.Timestamp > TimeSpan.FromSeconds(1) ||
             snapshot.Lap + snapshot.LapDistance < personalPrevious.Progress ||
             snapshot.Lap + snapshot.LapDistance - personalPrevious.Progress > .25))
            _personalInvalidLaps.Add(snapshot.Lap);
        if (_personalDriverId is int driver && snapshot.ActiveDriverUserId is int nextDriver && driver != nextDriver ||
            _personalWetness is not null && snapshot.Weather.TrackWetness is not null && _personalWetness != snapshot.Weather.TrackWetness)
            _personalContextStartLap = snapshot.Lap + 1;
        _personalDriverId = snapshot.ActiveDriverUserId;
        _personalWetness = snapshot.Weather.TrackWetness;
        if (snapshot.OnPitRoad) _personalPitExclusionLap = snapshot.Lap + 1;
        if (snapshot.Lap <= _personalPitExclusionLap || snapshot.TrackSurface != 3)
            _personalInvalidLaps.Add(snapshot.Lap);
        if (snapshot.Opponents.Any(car => !car.OnPitRoad && car.GapSeconds is double gap && Math.Abs(gap) < 2))
            _personalTrafficSegments.Add((snapshot.Lap, Math.Max(0, Array.FindLastIndex(_sectorStarts, start => start <= snapshot.LapDistance))));

        var yellow = RaceSessionFlagRules.IsYellowOrCaution(snapshot.SessionFlags);
        ObserveCar(snapshot.PlayerCarIndex, snapshot.Lap, snapshot.LapDistance, snapshot.OnPitRoad,
            snapshot.TrackSurface, snapshot.Timestamp, yellow);
        foreach (var opponent in snapshot.Opponents)
            ObserveCar(opponent.CarIndex, opponent.Lap, opponent.LapDistance, opponent.OnPitRoad,
                opponent.TrackSurface, snapshot.Timestamp, yellow);
    }

    private SectorTimingComparison CompareBehindCore(RaceSnapshot snapshot)
    {
        if (_sectorStarts.Length < 2)
            return Unavailable("sector_metadata_unavailable", "Official iRacing sector boundaries are unavailable.");
        if (snapshot.DataAge > TimeSpan.FromMilliseconds(500))
            return Unavailable("telemetry_stale", "Sector comparison unavailable because telemetry is stale.");
        if (RaceSessionFlagRules.IsYellowOrCaution(snapshot.SessionFlags))
            return Unavailable("yellow_active", "Sector comparison is suppressed while a yellow or caution is active.");

        var opponent = snapshot.Opponents
            .Where(item => SameClass(snapshot, item) && !item.OnPitRoad && item.GapSeconds is not null &&
                           AdjacentOpponentDirection.Matches(item, ahead: false))
            .OrderBy(AdjacentOpponentDirection.Distance)
            .FirstOrDefault();
        if (opponent is null)
            return Unavailable("opponent_unavailable", "No reliable adjacent same-class car behind is available.");

        SectorSample? selectedPlayer = null;
        SectorSample? selectedOpponent = null;
        for (var sector = 0; sector < _sectorStarts.Length; sector++)
        {
            var player = Latest(snapshot.PlayerCarIndex, sector);
            var other = Latest(opponent.CarIndex, sector);
            if (player is null || other is null || Math.Abs(player.Lap - other.Lap) > 1) continue;
            var completed = player.CompletedAt > other.CompletedAt ? player.CompletedAt : other.CompletedAt;
            var selectedCompleted = selectedPlayer is null
                ? DateTimeOffset.MinValue
                : selectedPlayer.CompletedAt > selectedOpponent!.CompletedAt
                    ? selectedPlayer.CompletedAt
                    : selectedOpponent.CompletedAt;
            if (completed <= selectedCompleted) continue;
            selectedPlayer = player;
            selectedOpponent = other;
        }

        if (selectedPlayer is null || selectedOpponent is null)
            return new("collecting", opponent, null, null, null, null, null, null, null, 0, null, null, null, 0, null, .2,
                ["Collecting a valid completed official sector for both cars."]);

        var gain = selectedPlayer.Seconds - selectedOpponent.Seconds;
        var recent = RecentComparisons(snapshot.PlayerCarIndex, opponent.CarIndex, selectedPlayer.CompletedAt > selectedOpponent.CompletedAt
            ? selectedPlayer.CompletedAt : selectedOpponent.CompletedAt);
        var consecutiveGains = 0;
        var combinedGain = 0d;
        long? expectedSequence = null;
        foreach (var comparison in recent)
        {
            var sequence = (long)comparison.PlayerLap * _sectorStarts.Length + comparison.SectorIndex;
            if (expectedSequence is long expected && sequence != expected) break;
            if (comparison.GainSeconds < GainThreshold(comparison.PlayerSeconds)) break;
            consecutiveGains++;
            combinedGain += comparison.GainSeconds;
            expectedSequence = sequence - 1;
        }
        var commonSamples = Math.Min(Count(snapshot.PlayerCarIndex, selectedPlayer.SectorIndex),
            Count(opponent.CarIndex, selectedOpponent.SectorIndex));
        var latestThreshold = GainThreshold(selectedPlayer.Seconds);
        var sameSectorGains = ConsecutiveSameSectorGains(snapshot.PlayerCarIndex, opponent.CarIndex,
            selectedPlayer.SectorIndex, selectedPlayer.CompletedAt > selectedOpponent.CompletedAt
                ? selectedPlayer.CompletedAt : selectedOpponent.CompletedAt);
        return new("available", opponent, selectedPlayer.SectorIndex + 1,
            selectedPlayer.Seconds, selectedOpponent.Seconds, gain,
            selectedPlayer.Lap, selectedOpponent.Lap,
            selectedPlayer.CompletedAt > selectedOpponent.CompletedAt
                ? selectedPlayer.CompletedAt : selectedOpponent.CompletedAt,
            consecutiveGains, consecutiveGains > 0 ? combinedGain : null,
            latestThreshold, selectedPlayer.Seconds > 0 ? gain / selectedPlayer.Seconds : null,
            sameSectorGains.Count, sameSectorGains.Count > 0 ? sameSectorGains.MinimumGainSeconds : null,
            Math.Min(.94, .76 + .04 * commonSamples), []);
    }

    private void ObserveCar(int carIndex, int lap, double lapDistance, bool onPitRoad, int? trackSurface,
        DateTimeOffset timestamp, bool yellow)
    {
        if (carIndex < 0 || lap < 0 || lapDistance is < 0 or >= 1) return;
        var progress = lap + lapDistance;
        if (!_cars.TryGetValue(carIndex, out var state))
        {
            _cars[carIndex] = new(progress, timestamp);
            if (yellow) InvalidateLap(carIndex, lap);
            return;
        }
        if (timestamp <= state.Timestamp) return;

        if (yellow)
        {
            InvalidateLap(carIndex, lap);
            if (state.Active is not null) state.Active.Valid = false;
        }
        var delta = progress - state.Progress;
        if (onPitRoad || trackSurface is not null and not 3 || delta is <= 0 or > .25)
        {
            state.Active = null;
            state.Progress = progress;
            state.Timestamp = timestamp;
            return;
        }

        var crossings = new List<(double Progress, int SectorIndex, int Lap)>();
        var firstLap = (int)Math.Floor(state.Progress) - 1;
        var lastLap = (int)Math.Floor(progress);
        for (var crossingLap = firstLap; crossingLap <= lastLap; crossingLap++)
        for (var sector = 0; sector < _sectorStarts.Length; sector++)
        {
            var crossing = crossingLap + _sectorStarts[sector];
            if (crossing > state.Progress && crossing <= progress)
                crossings.Add((crossing, sector, crossingLap));
        }

        foreach (var crossing in crossings.OrderBy(item => item.Progress))
        {
            var at = InterpolateTime(state.Timestamp, timestamp, (crossing.Progress - state.Progress) / delta);
            if (state.Active is { } active)
            {
                var duration = (at - active.StartedAt).TotalSeconds;
                if (active.Valid && !_invalidLaps.Contains((carIndex, active.Lap)) && duration is >= .5 and <= 300)
                    AddSample(new(carIndex, active.SectorIndex, active.Lap, duration, at));
            }
            state.Active = new(crossing.SectorIndex, crossing.Lap, at,
                !yellow && !_invalidLaps.Contains((carIndex, crossing.Lap)));
        }

        if (yellow && state.Active is not null) state.Active.Valid = false;
        state.Progress = progress;
        state.Timestamp = timestamp;
    }

    private void InvalidateLap(int carIndex, int lap)
    {
        if (!_invalidLaps.Add((carIndex, lap))) return;
        foreach (var queue in _samples.Where(pair => pair.Key.CarIndex == carIndex).Select(pair => pair.Value))
        {
            if (queue.All(sample => sample.Lap != lap)) continue;
            var retained = queue.Where(sample => sample.Lap != lap).ToArray();
            queue.Clear();
            foreach (var sample in retained) queue.Enqueue(sample);
        }
    }

    public event Action<TimedPass>? PassRecorded;

    private void AddSample(SectorSample sample)
    {
        PassRecorded?.Invoke(new(sample.CarIndex, sample.Lap, (sample.SectorIndex + 1).ToString(),
            sample.Seconds, sample.CompletedAt, true));
        var key = (sample.CarIndex, sample.SectorIndex);
        if (!_samples.TryGetValue(key, out var queue)) _samples[key] = queue = new();
        queue.Enqueue(sample);
        while (queue.Count > SamplesPerCarAndSector) queue.Dequeue();
    }

    private SectorSample? Latest(int carIndex, int sectorIndex) =>
        _samples.TryGetValue((carIndex, sectorIndex), out var queue) && queue.Count > 0 ? queue.Last() : null;

    private int Count(int carIndex, int sectorIndex) =>
        _samples.TryGetValue((carIndex, sectorIndex), out var queue) ? queue.Count : 0;

    private IReadOnlyList<SectorGain> RecentComparisons(int playerCarIndex, int opponentCarIndex, DateTimeOffset latestAt)
    {
        var comparisons = new List<SectorGain>();
        for (var sector = 0; sector < _sectorStarts.Length; sector++)
        {
            var player = Latest(playerCarIndex, sector);
            var opponent = Latest(opponentCarIndex, sector);
            if (player is null || opponent is null || Math.Abs(player.Lap - opponent.Lap) > 1) continue;
            var completed = player.CompletedAt > opponent.CompletedAt ? player.CompletedAt : opponent.CompletedAt;
            if (completed > latestAt || latestAt - completed > TimeSpan.FromMinutes(3)) continue;
            comparisons.Add(new(completed, sector, player.Lap, player.Seconds,
                player.Seconds - opponent.Seconds));
        }
        return comparisons.OrderByDescending(item => item.CompletedAt).Take(3).ToArray();
    }

    private SameSectorGainSequence ConsecutiveSameSectorGains(
        int playerCarIndex,
        int opponentCarIndex,
        int sectorIndex,
        DateTimeOffset latestAt)
    {
        if (!_samples.TryGetValue((playerCarIndex, sectorIndex), out var playerQueue) ||
            !_samples.TryGetValue((opponentCarIndex, sectorIndex), out var opponentQueue))
            return new(0, 0);

        var player = playerQueue.Reverse().ToArray();
        var opponent = opponentQueue.Reverse().ToArray();
        var available = Math.Min(player.Length, opponent.Length);
        var count = 0;
        var minimumGain = double.PositiveInfinity;
        int? previousPlayerLap = null;
        int? previousOpponentLap = null;
        for (var index = 0; index < available; index++)
        {
            var playerSample = player[index];
            var opponentSample = opponent[index];
            var completed = playerSample.CompletedAt > opponentSample.CompletedAt
                ? playerSample.CompletedAt : opponentSample.CompletedAt;
            if (completed > latestAt || latestAt - completed > TimeSpan.FromMinutes(30)) break;
            if (Math.Abs(playerSample.Lap - opponentSample.Lap) > 1) break;
            if (previousPlayerLap is int playerLap && playerSample.Lap != playerLap - 1) break;
            if (previousOpponentLap is int opponentLap && opponentSample.Lap != opponentLap - 1) break;
            var gain = playerSample.Seconds - opponentSample.Seconds;
            if (gain < .3) break;
            count++;
            minimumGain = Math.Min(minimumGain, gain);
            previousPlayerLap = playerSample.Lap;
            previousOpponentLap = opponentSample.Lap;
        }
        return new(count, count > 0 ? minimumGain : 0);
    }

    private void ResetCore()
    {
        _cars.Clear();
        _samples.Clear();
        _invalidLaps.Clear();
        _sessionKey = null;
        _sectorStarts = [];
        _personalInvalidLaps.Clear();
        _personalTrafficSegments.Clear();
        _personalDriverId = null;
        _personalWetness = null;
        _personalContextStartLap = 0;
        _personalPitExclusionLap = -1;
    }

    private static double[] NormalizeStarts(IReadOnlyList<double> starts)
    {
        var normalized = starts.Where(value => double.IsFinite(value) && value >= 0 && value < 1)
            .Distinct().OrderBy(value => value).ToList();
        if (normalized.Count == 0 || normalized[0] > .000001) normalized.Insert(0, 0);
        // SplitTimeInfo is not limited to the familiar three broadcast sectors.
        // Long iRacing layouts can expose many smaller official timing sectors
        // (the recorded Nuerburgring layout currently exposes twelve).
        return normalized.Count is >= 2 and <= 64 ? normalized.ToArray() : [];
    }

    private static bool SameClass(RaceSnapshot snapshot, OpponentSnapshot opponent) =>
        snapshot.PlayerClassId is int playerClass && opponent.ClassId is int opponentClass
            ? playerClass == opponentClass
            : !string.Equals(snapshot.PlayerClassName, "Unknown", StringComparison.OrdinalIgnoreCase) &&
              string.Equals(snapshot.PlayerClassName, opponent.ClassName, StringComparison.OrdinalIgnoreCase);

    private static DateTimeOffset InterpolateTime(DateTimeOffset start, DateTimeOffset end, double fraction) =>
        start + TimeSpan.FromTicks((long)((end - start).Ticks * Math.Clamp(fraction, 0, 1)));

    private static double GainThreshold(double playerSeconds) =>
        Math.Max(.15, playerSeconds * .005);

    private static SectorTimingComparison Unavailable(string status, string warning) =>
        new(status, null, null, null, null, null, null, null, null, 0, null, null, null, 0, null, 0, [warning]);

    private sealed class CarTimingState(double progress, DateTimeOffset timestamp)
    {
        public double Progress { get; set; } = progress;
        public DateTimeOffset Timestamp { get; set; } = timestamp;
        public ActiveSector? Active { get; set; }
    }

    private sealed class ActiveSector(int sectorIndex, int lap, DateTimeOffset startedAt, bool valid)
    {
        public int SectorIndex { get; } = sectorIndex;
        public int Lap { get; } = lap;
        public DateTimeOffset StartedAt { get; } = startedAt;
        public bool Valid { get; set; } = valid;
    }

    private sealed record SectorSample(
        int CarIndex, int SectorIndex, int Lap, double Seconds, DateTimeOffset CompletedAt);
    private sealed record SectorGain(
        DateTimeOffset CompletedAt,
        int SectorIndex,
        int PlayerLap,
        double PlayerSeconds,
        double GainSeconds);
    private sealed record SameSectorGainSequence(int Count, double MinimumGainSeconds);
}
