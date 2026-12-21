namespace RaceEngineer.Core;

public sealed record RelativePaceEstimate(
    string Status,
    OpponentSnapshot? Opponent,
    double? OpponentLapDeltaSecondsPerLap,
    double? OpponentGainSecondsPerLap,
    double? GapTrendSecondsPerLap,
    double? CurrentGapSeconds,
    double? PredictedGapNextLapSeconds,
    double? EstimatedCatchLaps,
    int PlayerLapSamples,
    int OpponentLapSamples,
    int GapSamples,
    double Confidence,
    IReadOnlyList<string> Warnings)
{
    public int ShortWindowSamples { get; init; }
    public int MediumWindowSamples { get; init; }
    public int TrendPersistenceLaps { get; init; }
    public double? PredictionUncertaintySeconds { get; init; }
}

/// <summary>
/// Stateless relative-pace prediction over the bounded facts retained by
/// RaceIntelligenceStore. Storage and session lifecycle remain owned by the store.
/// </summary>
public sealed class RelativePacePredictor
{
    public RelativePaceEstimate Predict(
        RaceSnapshot snapshot,
        bool ahead,
        IReadOnlyList<CarLapSummary> playerLaps,
        Func<int, IReadOnlyList<CarLapSummary>> opponentLaps,
        Func<int, IReadOnlyList<LapGapSummary>> gapLaps,
        Func<int, bool> currentLapEligible)
    {
        if (snapshot.DataAge > TimeSpan.FromMilliseconds(500))
            return new("telemetry_stale", null, null, null, null, null, null, null, 0, 0, 0, 0,
                ["Telemetry is stale."]);

        if (RaceSessionFlagRules.IsYellowOrCaution(snapshot.SessionFlags))
            return new("race_neutralized", null, null, null, null, null, null, null,
                0, 0, 0, 0, ["Yellow or caution is active; live pace prediction is suspended."]);

        if (!currentLapEligible(snapshot.PlayerCarIndex))
            return new("player_lap_excluded", null, null, null, null, null, null, null,
                RecentCleanLaps(playerLaps, 15).Count, 0, 0, 0,
                ["The player's current lap is an out-lap, in-lap, first observed lap, or otherwise contaminated."]);

        var opponent = SelectAdjacent(snapshot, ahead);
        if (opponent is null)
            return new("opponent_unavailable", null, null, null, null, null, null, null,
                RecentCleanLaps(playerLaps, 5).Count, 0, 0, 0,
                ["No reliable adjacent car in the player's class is available."]);

        if (!currentLapEligible(opponent.CarIndex))
            return new("opponent_lap_excluded", opponent, null, null, null,
                opponent.GapSeconds is double excludedGap ? Math.Abs(excludedGap) : null,
                null, null, RecentCleanLaps(playerLaps, 15).Count,
                RecentCleanLaps(opponentLaps(opponent.CarIndex), 15).Count, 0, 0,
                ["The adjacent car's current lap is an out-lap, in-lap, first observed lap, or otherwise contaminated."]);

        var playerMedium = RecentCleanLaps(playerLaps, 15);
        var otherMedium = RecentCleanLaps(opponentLaps(opponent.CarIndex), 15);
        var playerShort = playerMedium.TakeLast(5).ToArray();
        var otherShort = otherMedium.TakeLast(5).ToArray();
        var shortDelta = PaceDelta(playerShort, otherShort);
        var mediumDelta = PaceDelta(playerMedium, otherMedium);
        var lapDelta = shortDelta is double shortValue && mediumDelta is double mediumValue &&
                       Math.Min(playerMedium.Count, otherMedium.Count) >= 8
            ? shortValue * .7 + mediumValue * .3
            : shortDelta ?? mediumDelta;
        var opponentGain = lapDelta is double delta ? -delta : (double?)null;

        var expectedRelation = ahead ? RelativeCarPosition.Ahead : RelativeCarPosition.Behind;
        var gapHistory = gapLaps(opponent.CarIndex)
            .Where(sample => sample.Reliable && !sample.PassedDuringLap &&
                             sample.StartLapDifference == 0 && sample.EndLapDifference == 0 &&
                             sample.StartRelation == expectedRelation && sample.EndRelation == expectedRelation)
            .TakeLast(10)
            .ToArray();
        var gapValues = gapHistory.Select(sample => Math.Abs(sample.EndGapSeconds)).ToArray();
        double? gapTrend = null;
        double[] gapChanges = [];
        if (gapValues.Length >= 2)
        {
            gapChanges = gapValues.Zip(gapValues.Skip(1), (left, right) =>
                ahead ? right - left : left - right).ToArray();
            gapTrend = gapValues.Length >= 3
                ? TheilSenSlope(gapValues) * (ahead ? 1 : -1)
                : Median(gapChanges);
        }

        var currentGap = opponent.GapSeconds is double current ? Math.Abs(current) : (double?)null;
        var effectiveGain = gapTrend is double observedTrend && opponentGain is double paceGain
            ? observedTrend * .65 + paceGain * .35
            : gapTrend ?? opponentGain;
        var predicted = currentGap is double gap && effectiveGain is double gain
            ? Math.Max(0, ahead ? gap + gain : gap - gain)
            : (double?)null;
        var catchLaps = currentGap is double catchGap && effectiveGain is double catchGain &&
                        (ahead ? catchGain < -.05 : catchGain > .05)
            ? catchGap / Math.Abs(catchGain)
            : (double?)null;
        var pairedSamples = Math.Min(playerMedium.Count, otherMedium.Count);
        var persistence = TrendPersistence(gapChanges, gapTrend);
        var uncertainty = gapChanges.Length >= 3 ? RobustSpread(gapChanges) : (double?)null;
        var confidence = pairedSamples == 0
            ? gapHistory.Length >= 3 ? .48 : .2
            : Math.Min(.94, .40 + Math.Min(10, pairedSamples) * .035 +
                              Math.Min(6, gapHistory.Length) * .025 + Math.Min(4, persistence) * .02);
        if (opponent.OnPitRoad || snapshot.OnPitRoad) confidence *= .35;

        var warnings = new List<string>();
        if (pairedSamples < 3) warnings.Add("Fewer than three clean recent laps are available for both cars.");
        if (pairedSamples < 8) warnings.Add("Medium-window pace is still being collected.");
        if (gapHistory.Length < 2) warnings.Add("Reliable same-lap gap trend is still being collected.");
        if (opponent.OnPitRoad) warnings.Add("The selected opponent is on pit road.");
        var status = lapDelta is not null || gapTrend is not null ? "available" : "collecting";
        return new(status, opponent, lapDelta, opponentGain, gapTrend, currentGap, predicted, catchLaps,
            playerMedium.Count, otherMedium.Count, gapHistory.Length, confidence, warnings)
        {
            ShortWindowSamples = Math.Min(playerShort.Length, otherShort.Length),
            MediumWindowSamples = pairedSamples,
            TrendPersistenceLaps = persistence,
            PredictionUncertaintySeconds = uncertainty
        };
    }

    private static IReadOnlyList<CarLapSummary> RecentCleanLaps(IEnumerable<CarLapSummary> source, int count) =>
        source.Where(sample => sample.Valid && !sample.DriverTransition).TakeLast(count).ToArray();

    private static OpponentSnapshot? SelectAdjacent(RaceSnapshot snapshot, bool ahead)
    {
        var candidates = snapshot.Opponents.Where(opponent => SameClass(snapshot, opponent) &&
            !opponent.OnPitRoad && opponent.GapSeconds is not null && AdjacentOpponentDirection.Matches(opponent, ahead));
        return candidates.OrderBy(AdjacentOpponentDirection.Distance).FirstOrDefault();
    }

    private static bool SameClass(RaceSnapshot snapshot, OpponentSnapshot opponent) =>
        snapshot.PlayerClassId is int playerClass && opponent.ClassId is int opponentClass
            ? playerClass == opponentClass
            : !string.Equals(snapshot.PlayerClassName, "Unknown", StringComparison.OrdinalIgnoreCase) &&
              string.Equals(snapshot.PlayerClassName, opponent.ClassName, StringComparison.OrdinalIgnoreCase);

    private static double? PaceDelta(IReadOnlyList<CarLapSummary> player, IReadOnlyList<CarLapSummary> opponent)
    {
        if (player.Count == 0 || opponent.Count == 0) return null;
        return Median(opponent.Select(sample => sample.LapTimeSeconds)) -
               Median(player.Select(sample => sample.LapTimeSeconds));
    }

    private static double TheilSenSlope(IReadOnlyList<double> values)
    {
        var slopes = new List<double>();
        for (var left = 0; left < values.Count - 1; left++)
            for (var right = left + 1; right < values.Count; right++)
                slopes.Add((values[right] - values[left]) / (right - left));
        return Median(slopes);
    }

    private static int TrendPersistence(IReadOnlyList<double> changes, double? trend)
    {
        if (changes.Count == 0 || trend is null || Math.Abs(trend.Value) < .02) return 0;
        var sign = Math.Sign(trend.Value);
        var count = 0;
        for (var index = changes.Count - 1; index >= 0; index--)
        {
            if (Math.Sign(changes[index]) != sign || Math.Abs(changes[index]) < .02) break;
            count++;
        }
        return count;
    }

    private static double RobustSpread(IReadOnlyList<double> values)
    {
        var median = Median(values);
        var mad = Median(values.Select(value => Math.Abs(value - median)));
        return Math.Max(.05, 1.4826 * mad);
    }

    private static double Median(IEnumerable<double> source)
    {
        var values = source.Order().ToArray();
        return values.Length % 2 == 1
            ? values[values.Length / 2]
            : (values[values.Length / 2 - 1] + values[values.Length / 2]) / 2;
    }
}
