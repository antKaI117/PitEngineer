namespace RaceEngineer.Core;

public sealed record PaceLapSample(
    int Lap,
    int StintId,
    int StintLap,
    double LapTimeSeconds,
    double? AverageFuelLiters,
    double? FuelUsedLiters,
    double? AverageTrackTemperatureC,
    double TrafficExposure,
    bool Valid,
    string? TireCompoundType = null,
    int? DriverUserId = null,
    TrackWetnessState? TrackWetness = null);

public sealed record PaceEstimate(
    double? SustainableBaselineSeconds,
    double? TargetLapSeconds,
    double? FuelEffectSecondsPerLiter,
    double? TrackTemperatureEffectSecondsPerC,
    double? TrafficLossSeconds,
    bool TrafficDetected,
    int CleanSampleCount,
    int StintCount,
    int CurrentStintLap,
    string WindowProfile,
    int ShortWindowSamples,
    int MediumWindowSamples,
    int CurrentDriverSamples,
    bool RecentContextReset,
    double Confidence,
    IReadOnlyList<string> Warnings);

/// <summary>
/// A small, explainable online model. It intentionally refuses to expose factor
/// coefficients until the session contains enough independent variation.
/// </summary>
public sealed class LocalPaceStatistics
{
    private const double TrafficThreshold = .25;

    public PaceEstimate Estimate(
        IReadOnlyList<PaceLapSample> history,
        RaceSnapshot snapshot,
        int currentStintLap,
        PaceMode mode,
        bool trafficDetected)
    {
        var profile = SelectWindowProfile(snapshot, mode);
        var activeDriver = snapshot.ActiveDriverUserId;
        var currentTyre = TyreCategory(snapshot.CurrentTireCompoundType);
        var currentWetness = WetnessCategory(snapshot.Weather.TrackWetness);
        var usable = history.Where(x => x.Valid && x.LapTimeSeconds is > 30 and < 1200)
            .Where(x => activeDriver is null || x.DriverUserId == activeDriver)
            .Where(x => currentTyre is null || TyreCategory(x.TireCompoundType) == currentTyre)
            .Where(x => currentWetness is null || WetnessCategory(x.TrackWetness) == currentWetness)
            .ToArray();
        var clean = RejectLapTimeOutliers(usable.Where(x => x.TrafficExposure < TrafficThreshold).ToArray());
        var warnings = new List<string>();
        var stintCount = clean.Select(x => x.StintId).Distinct().Count();
        var currentStintId = clean.Length == 0 ? (int?)null : clean.Max(x => x.StintId);
        var currentStintClean = currentStintId is int stint
            ? clean.Where(x => x.StintId == stint).ToArray()
            : [];
        var shortWindow = currentStintClean.TakeLast(5).ToArray();
        var mediumWindow = clean.TakeLast(15).ToArray();
        var recentContextReset = currentStintLap <= 3 || shortWindow.Length < 3;

        if (usable.Length > clean.Length)
            warnings.Add("Traffic, pit or statistical outlier laps were excluded from the pace baseline.");
        if (clean.Length < 3)
            warnings.Add("Pace model is provisional while clean laps are collected.");
        if (activeDriver is not null && history.Any(x => x.DriverUserId is not null && x.DriverUserId != activeDriver))
            warnings.Add("Previous-driver laps were excluded from the active driver's short-term pace.");
        if (recentContextReset)
            warnings.Add("Pace confidence is reduced until three clean laps are collected after the current stint or driver change.");

        var shortBaseline = shortWindow.Length > 0
            ? Median(shortWindow.Select(x => x.LapTimeSeconds).Order().ToArray())
            : (double?)null;
        var mediumBaseline = mediumWindow.Length > 0
            ? Median(mediumWindow.Select(x => x.LapTimeSeconds).Order().ToArray())
            : (double?)null;
        var recentBaseline = profile switch
        {
            PaceWindowProfile.EnduranceNormal when mediumBaseline is double medium && shortBaseline is double shortPace
                => medium * .70 + shortPace * .30,
            PaceWindowProfile.EnduranceFinal when mediumBaseline is double medium && shortBaseline is double shortPace
                => medium * .20 + shortPace * .80,
            _ => shortBaseline ?? mediumBaseline ?? snapshot.LastLapSeconds
        };

        var regression = FitFactorModel(clean);
        if (regression.NeedsMultipleStints)
            warnings.Add("Fuel-load effect needs multiple clean stints before it can be separated from normal lap-to-lap variation.");
        if (regression.NoTemperatureVariation)
            warnings.Add("Track-temperature effect needs more temperature variation.");

        var factorPrediction = regression.Predict(snapshot.FuelLiters, snapshot.Weather.TrackTemperatureC);
        var sustainable = recentBaseline is double windowPace && factorPrediction is double predicted &&
                          regression.Intercept is double intercept
            ? windowPace + (predicted - intercept)
            : recentBaseline ?? factorPrediction;

        var modeAdjustment = mode switch
        {
            PaceMode.Push => -.25,
            PaceMode.Save => .65,
            _ => .10
        };
        var target = sustainable + modeAdjustment;

        var trafficLaps = usable.Where(x => x.TrafficExposure >= TrafficThreshold).ToArray();
        double? trafficLoss = null;
        if (clean.Length >= 3 && trafficLaps.Length >= 2 && recentBaseline is double cleanPace)
        {
            var residuals = trafficLaps.Select(x => x.LapTimeSeconds - cleanPace).Where(x => x > 0).Order().ToArray();
            if (residuals.Length > 0) trafficLoss = Math.Clamp(Median(residuals), 0, 5);
        }

        var targetSamples = profile switch
        {
            PaceWindowProfile.QualifyingPush => 3d,
            PaceWindowProfile.EnduranceNormal => 15d,
            _ => 5d
        };
        var effectiveSamples = profile == PaceWindowProfile.EnduranceNormal
            ? mediumWindow.Length
            : shortWindow.Length;
        var sampleConfidence = Math.Min(.9, effectiveSamples / targetSamples * .9);
        var factorConfidence = regression.ActiveFactorCount == 0 ? .72 : Math.Min(1, .72 + regression.ActiveFactorCount * .09);
        var confidence = sampleConfidence * factorConfidence;
        if (recentContextReset) confidence = Math.Min(confidence, .35);

        return new(
            sustainable,
            target,
            regression.FuelEffectSecondsPerLiter,
            regression.TrackTemperatureEffectSecondsPerC,
            trafficLoss,
            trafficDetected,
            clean.Length,
            stintCount,
            currentStintLap,
            ProfileName(profile),
            shortWindow.Length,
            mediumWindow.Length,
            clean.Length,
            recentContextReset,
            confidence,
            warnings);
    }

    private static PaceWindowProfile SelectWindowProfile(RaceSnapshot snapshot, PaceMode mode)
    {
        if (mode == PaceMode.Push || Contains(snapshot.SessionType, "qual") || Contains(snapshot.SessionName, "qual"))
            return PaceWindowProfile.QualifyingPush;
        if (!IsEndurance(snapshot)) return PaceWindowProfile.SprintRace;
        var finalFiveByTime = snapshot.LapsRemaining is null && snapshot.SessionTimeRemainingSeconds is double remaining &&
                              snapshot.LastLapSeconds is double referenceLap && referenceLap > 30 &&
                              remaining <= referenceLap * 5.5;
        return snapshot.LapsRemaining is <= 5 || finalFiveByTime
            ? PaceWindowProfile.EnduranceFinal
            : PaceWindowProfile.EnduranceNormal;
    }

    private static bool IsEndurance(RaceSnapshot snapshot)
    {
        if (Contains(snapshot.SessionName, "endurance", "24h", "24 hour", "12h", "12 hour", "8h", "8 hour", "6h", "6 hour"))
            return true;
        var scheduledSeconds = snapshot.SessionTotalTimeSeconds ??
                               (snapshot.SessionTimeSeconds is double elapsed && snapshot.SessionTimeRemainingSeconds is double remaining
                                   ? elapsed + remaining
                                   : null);
        if (scheduledSeconds is >= 5400) return true;
        if (snapshot.SessionTotalLaps is >= 100) return true;
        return false;
    }

    private static bool Contains(string value, params string[] terms) =>
        terms.Any(term => value.Contains(term, StringComparison.OrdinalIgnoreCase));

    private static string? TyreCategory(string? compound)
    {
        if (string.IsNullOrWhiteSpace(compound)) return null;
        var value = compound.ToLowerInvariant();
        if (value.Contains("wet") || value.Contains("rain")) return "wet";
        if (value.Contains("dry") || value.Contains("slick") || value.Contains("soft") ||
            value.Contains("medium") || value.Contains("hard") || value.Contains("qualifying")) return "dry";
        return value;
    }

    private static string? WetnessCategory(TrackWetnessState? wetness) => wetness switch
    {
        TrackWetnessState.Dry or TrackWetnessState.MostlyDry => "dry",
        TrackWetnessState.VeryLightlyWet or TrackWetnessState.LightlyWet or TrackWetnessState.ModeratelyWet or
            TrackWetnessState.VeryWet or TrackWetnessState.ExtremelyWet => "wet",
        _ => null
    };

    private static string ProfileName(PaceWindowProfile profile) => profile switch
    {
        PaceWindowProfile.QualifyingPush => "qualifying_push_3_to_5",
        PaceWindowProfile.SprintRace => "sprint_recent_5",
        PaceWindowProfile.EnduranceNormal => "endurance_15_with_recent_5_trend",
        PaceWindowProfile.EnduranceFinal => "endurance_final_5_recent_weighted",
        _ => "unknown"
    };

    private enum PaceWindowProfile { QualifyingPush, SprintRace, EnduranceNormal, EnduranceFinal }

    private static PaceLapSample[] RejectLapTimeOutliers(PaceLapSample[] samples)
    {
        if (samples.Length < 4) return samples;
        var times = samples.Select(x => x.LapTimeSeconds).Order().ToArray();
        var median = Median(times);
        var deviations = times.Select(x => Math.Abs(x - median)).Order().ToArray();
        var mad = Median(deviations);
        var threshold = Math.Max(.75, 3 * 1.4826 * mad);
        return samples.Where(x => Math.Abs(x.LapTimeSeconds - median) <= threshold).ToArray();
    }

    private static FactorRegression FitFactorModel(IReadOnlyList<PaceLapSample> samples)
    {
        var stintCount = samples.Select(x => x.StintId).Distinct().Count();
        var enough = samples.Count >= 8;
        var fuelValues = samples.Where(x => x.AverageFuelLiters is not null).Select(x => x.AverageFuelLiters!.Value).ToArray();
        var tempValues = samples.Where(x => x.AverageTrackTemperatureC is not null).Select(x => x.AverageTrackTemperatureC!.Value).ToArray();

        // Fuel load is only exposed after multiple clean stints so normal lap-to-lap
        // evolution is not mislabeled as a tyre-wear measurement. iRacing does not
        // provide a dependable live tyre-consumption input for this model.
        var fuelActive = enough && stintCount >= 2 && fuelValues.Length >= 8 && Range(fuelValues) >= 4;
        var tempActive = enough && stintCount >= 2 && tempValues.Length >= 8 && Range(tempValues) >= 2;
        var features = new List<Func<PaceLapSample, double?>>();
        if (fuelActive) features.Add(x => x.AverageFuelLiters);
        if (tempActive) features.Add(x => x.AverageTrackTemperatureC);

        if (features.Count == 0)
            return FactorRegression.Empty(stintCount < 2, !tempActive);

        var rows = samples.Where(sample => features.All(feature => feature(sample) is not null)).ToArray();
        if (rows.Length < Math.Max(8, features.Count + 3))
            return FactorRegression.Empty(stintCount < 2, !tempActive);

        var means = features.Select(feature => rows.Average(x => feature(x)!.Value)).ToArray();
        var scales = features.Select((feature, i) =>
        {
            var variance = rows.Average(x => Math.Pow(feature(x)!.Value - means[i], 2));
            return Math.Max(Math.Sqrt(variance), 1e-6);
        }).ToArray();

        var dimension = features.Count + 1;
        var normal = new double[dimension, dimension];
        var rhs = new double[dimension];
        foreach (var row in rows)
        {
            var vector = new double[dimension];
            vector[0] = 1;
            for (var i = 0; i < features.Count; i++)
                vector[i + 1] = (features[i](row)!.Value - means[i]) / scales[i];
            for (var i = 0; i < dimension; i++)
            {
                rhs[i] += vector[i] * row.LapTimeSeconds;
                for (var j = 0; j < dimension; j++) normal[i, j] += vector[i] * vector[j];
            }
        }
        for (var i = 1; i < dimension; i++) normal[i, i] += .35;
        var coefficients = Solve(normal, rhs);
        if (coefficients is null) return FactorRegression.Empty(stintCount < 2, !tempActive);

        var raw = coefficients.Skip(1).Select((value, i) => value / scales[i]).ToArray();
        var cursor = 0;
        double? fuel = fuelActive ? Math.Clamp(raw[cursor++], 0, .12) : null;
        double? temp = tempActive ? Math.Clamp(raw[cursor], -.12, .12) : null;

        return new(coefficients[0], means, fuel, temp, fuelActive, tempActive,
            stintCount < 2, !tempActive);
    }

    private static double[]? Solve(double[,] matrix, double[] vector)
    {
        var size = vector.Length;
        var augmented = new double[size, size + 1];
        for (var row = 0; row < size; row++)
        {
            for (var column = 0; column < size; column++) augmented[row, column] = matrix[row, column];
            augmented[row, size] = vector[row];
        }

        for (var pivot = 0; pivot < size; pivot++)
        {
            var best = pivot;
            for (var row = pivot + 1; row < size; row++)
                if (Math.Abs(augmented[row, pivot]) > Math.Abs(augmented[best, pivot])) best = row;
            if (Math.Abs(augmented[best, pivot]) < 1e-9) return null;
            if (best != pivot)
                for (var column = pivot; column <= size; column++)
                    (augmented[pivot, column], augmented[best, column]) = (augmented[best, column], augmented[pivot, column]);

            var divisor = augmented[pivot, pivot];
            for (var column = pivot; column <= size; column++) augmented[pivot, column] /= divisor;
            for (var row = 0; row < size; row++)
            {
                if (row == pivot) continue;
                var factor = augmented[row, pivot];
                for (var column = pivot; column <= size; column++) augmented[row, column] -= factor * augmented[pivot, column];
            }
        }
        return Enumerable.Range(0, size).Select(row => augmented[row, size]).ToArray();
    }

    private static double Ewma(IReadOnlyList<double> values, double alpha)
    {
        var value = values[0];
        for (var i = 1; i < values.Count; i++) value = alpha * values[i] + (1 - alpha) * value;
        return value;
    }

    private static double Range(IReadOnlyList<double> values) => values.Count == 0 ? 0 : values.Max() - values.Min();
    private static double Median(IReadOnlyList<double> values) => values.Count % 2 == 1
        ? values[values.Count / 2]
        : (values[values.Count / 2 - 1] + values[values.Count / 2]) / 2;

    private sealed record FactorRegression(
        double? Intercept,
        IReadOnlyList<double> Means,
        double? FuelEffectSecondsPerLiter,
        double? TrackTemperatureEffectSecondsPerC,
        bool FuelActive,
        bool TemperatureActive,
        bool NeedsMultipleStints,
        bool NoTemperatureVariation)
    {
        public int ActiveFactorCount => (FuelActive ? 1 : 0) + (TemperatureActive ? 1 : 0);

        public double? Predict(double? fuel, double? trackTemperature)
        {
            if (Intercept is not double intercept) return null;
            var cursor = 0;
            var value = intercept;
            if (FuelActive)
            {
                value += FuelEffectSecondsPerLiter!.Value * ((fuel ?? Means[cursor]) - Means[cursor]);
                cursor++;
            }
            if (TemperatureActive)
                value += TrackTemperatureEffectSecondsPerC!.Value * ((trackTemperature ?? Means[cursor]) - Means[cursor]);
            return value;
        }

        public static FactorRegression Empty(bool needsMultipleStints, bool noTemperatureVariation) =>
            new(null, [], null, null, false, false, needsMultipleStints, noTemperatureVariation);
    }
}
