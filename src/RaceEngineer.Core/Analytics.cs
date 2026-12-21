using System.Globalization;

namespace RaceEngineer.Core;

public sealed class StrategyEngine
{
    private const int OpponentTyreHistoryPerCar = 50;
    private const int OpponentPitPatternHistoryPerCar = 5;
    public bool UseCornerTurnNumbers { get; set; }
    private sealed record OpponentTyreLapSample(
        int CarIndex, int Lap, double LapTimeSeconds, string? TireCompoundType, bool ClassMatches, bool Valid);

    private sealed class OpponentTyreState
    {
        public string? CompoundType { get; set; }
        public string? Category { get; set; }
        public int Lap { get; set; }
        public bool OnPitRoad { get; set; }
    }

    private sealed class OpponentPitState
    {
        public bool OnPitRoad { get; set; }
        public int Lap { get; set; }
        public int? LastPitEntryLap { get; set; }
        public Queue<int> PitIntervals { get; } = new();
    }

    private sealed record PitEntryObservation(
        int CarIndex, string? CarNumber, string? DriverName, bool Ahead, int? ClassPosition, int Lap, DateTimeOffset ObservedAt);

    private sealed record PitPatternCandidate(
        OpponentSnapshot Opponent, bool Ahead, int PredictedLap, int TypicalInterval, int HistoryCount);

    private sealed record SameClassPitPattern(
        string Status, double Confidence, IReadOnlyDictionary<string, object?> Fields, IReadOnlyList<string> Warnings);

    private sealed record TyreSwitchObservation(
        string Direction,
        int CarIndex,
        string? CarNumber,
        string? DriverName,
        string ClassName,
        int? ClassPosition,
        string? FromTyreType,
        string? ToTyreType,
        string FromCategory,
        string ToCategory,
        int SwitchLap,
        DateTimeOffset ObservedAt,
        int? FirstValidLap,
        double? FirstValidLapSeconds);

    private readonly Dictionary<int, Queue<OpponentTyreLapSample>> _opponentTyreHistory = new();
    private readonly Dictionary<int, int> _opponentLapCursor = new();
    private readonly Dictionary<int, OpponentTyreState> _opponentTyreStates = new();
    private readonly Dictionary<int, OpponentPitState> _opponentPitStates = new();
    private readonly LocalPaceStatistics _paceStatistics = new();
    private readonly RelativeWindAnalyzer _relativeWind = new();
    private readonly CornerSegmentComparisonTracker _cornerSegments = new();
    private readonly SectorTimingComparisonTracker _sectorTimings = new();
    private readonly TrackLimitsTracker _trackLimits = new();
    private readonly CornerAbsTracker _cornerAbs = new();
    private readonly ForwardHazardTracker _forwardHazards = new();
    private readonly WetCornerRiskTracker _wetCornerRisks = new();
    private readonly RaceIntelligenceStore _intelligence = new();
    private readonly RacePositionIntelligenceAnalyzer _positionIntelligence = new();
    private readonly RequestPlanner _requestPlanner = new();
    private RelativeWindEstimate? _latestRelativeWind;
    private int? _lastObservedLap;
    private string? _sessionKey;
    private string? _tyreTrackRegime;
    private TyreSwitchObservation? _firstTyreSwitch;
    private PitEntryObservation? _lastClassPitEntry;
    private bool _observedPositiveFuel;

    public void AttachHistory(IRaceDatabase database)
    {
        _intelligence.LapRecorded += database.RecordLap;
        _intelligence.EventRecorded += database.RecordEvent;
        _cornerSegments.PassRecorded += database.RecordPass;
        _sectorTimings.PassRecorded += database.RecordPass;
    }

    public DriverFeedbackDialogue DriverFeedback => _intelligence.DriverFeedback;

    public void Observe(RaceSnapshot s)
    {
        if (s.Lap < 0) return; // SDK's out-of-car sentinel must not erase the completed session.
        var sessionKey = $"{(s.IsSimulated ? "simulation" : "iracing")}\n{s.SessionId}\n{s.SubSessionId}\n{s.TrackName}\n{s.TrackConfigName}\n{s.SessionName}\n{s.SessionType}";
        if (_sessionKey is not null && (!string.Equals(_sessionKey, sessionKey, StringComparison.Ordinal) || s.Lap < _lastObservedLap))
            ResetSession();
        _sessionKey = sessionKey;
        if (s.FuelLiters is > 0.05) _observedPositiveFuel = true;
        _intelligence.Observe(s);
        _positionIntelligence.Observe(s);
        _latestRelativeWind = _relativeWind.Observe(s);
        ObserveCornerSegments(s);
        _lastObservedLap = s.Lap;
        if (s.Lap <= 0) return;
        ObserveTyreTrackRegime(s);
        ObserveOpponentTyreLaps(s);
        ObserveOpponentPitPatterns(s);

    }

    public ToolResult Execute(IntentDecision decision, RaceSnapshot s)
    {
        Observe(s);
        return ExecuteObserved(_requestPlanner.Plan(decision), s);
    }

    public IReadOnlyDictionary<EngineerIntent, ToolResult> ExecuteMany(
        IEnumerable<IntentDecision> decisions,
        RaceSnapshot s)
    {
        Observe(s);
        return decisions
            .GroupBy(decision => decision.Intent)
            .ToDictionary(group => group.Key, group => ExecuteObserved(_requestPlanner.Plan(group.First()), s));
    }

    public IReadOnlyDictionary<(EngineerIntent Intent, PaceMode? PaceMode), ToolResult> ExecuteManyPreservingModes(
        IEnumerable<IntentDecision> decisions,
        RaceSnapshot s)
    {
        Observe(s);
        return decisions
            .GroupBy(decision => (decision.Intent, decision.PaceMode))
            .ToDictionary(group => group.Key, group => ExecuteObserved(_requestPlanner.Plan(group.First()), s));
    }

    public RacePositionIntelligence AnalyzeRacePosition(RaceSnapshot snapshot)
    {
        Observe(snapshot);
        return _positionIntelligence.Analyze(snapshot);
    }

    // Read the already-observed window. Asking a question must not record another lap.
    public ToolResult Project(EngineerIntent intent, RaceSnapshot snapshot, PaceMode? mode = null) =>
        ExecuteObserved(_requestPlanner.Plan(new(intent, mode, 1, "live-projection")), snapshot);

    private ToolResult ExecuteObserved(RequestPlan plan, RaceSnapshot s)
    {
        return plan.Intent switch
        {
            EngineerIntent.FuelStatus => Fuel(s),
            EngineerIntent.RefuelAmount => RefuelAmount(s),
            EngineerIntent.IncidentStatus => IncidentQuery.Build(s, "事故积分"),
            EngineerIntent.TopSpeed => _intelligence.TopSpeeds.Build(s),
            EngineerIntent.BrakeBias or EngineerIntent.RearWing => VehicleSettingsReader.Analyze(s, plan.Intent),
            EngineerIntent.SessionRemaining => SessionRemaining(s),
            EngineerIntent.SessionDebrief => SessionDebriefService.Build(_intelligence, s),
            EngineerIntent.PersonalSectorTrend => PersonalTrend(s),
            EngineerIntent.SessionStatus => Result("get_session_status", new Dictionary<string, object?>
            {
                ["session_type"] = s.SessionType,
                ["current_lap"] = s.DataAge <= TimeSpan.FromMilliseconds(500) && s.IsConnected && s.Lap > 0 ? s.Lap : (int?)null
            }, [], s, Confidence(s, .95), []),
            EngineerIntent.StintStatus => StintStatus(s),
            EngineerIntent.PaceTarget or EngineerIntent.LapDelta => Pace(s, plan.PaceMode ?? PaceMode.Race),
            EngineerIntent.CarAhead => Opponent(s, true),
            EngineerIntent.CarBehind => Opponent(s, false),
            EngineerIntent.RelativePaceAhead => RelativePace(s, true),
            EngineerIntent.RelativePaceBehind => RelativePace(s, false),
            EngineerIntent.CanFinish => CanFinish(plan, s),
            EngineerIntent.CanStayOut => CanStayOut(plan, s),
            // Legacy intent 30 is fact-only: the driver owns every defensive decision.
            EngineerIntent.ShouldDefend => RelativePace(s, false),
            EngineerIntent.ShouldPit => ShouldPit(plan, s),
            EngineerIntent.ClassPosition => Position(s),
            EngineerIntent.PitWindow or EngineerIntent.BoxNow => Pit(s),
            EngineerIntent.Weather or EngineerIntent.TrackState => Weather(s),
            EngineerIntent.Wind => Wind(s),
            EngineerIntent.CornersAhead => CornerComparison(s, true, plan.RequestedCornerNumber),
            EngineerIntent.CornersBehind => CornerComparison(s, false, plan.RequestedCornerNumber),
            EngineerIntent.TyreRecommendation => Tyres(s),
            EngineerIntent.TyrePaceComparison => TyrePaceComparison(s),
            EngineerIntent.TyreSwitchPace => TyreSwitchPace(s),
            EngineerIntent.Damage or EngineerIntent.Repairs => Repairs(s),
            EngineerIntent.EngineerIdentity => Identity(s),
            _ => Unknown(s)
        };
    }

    private ToolResult Fuel(RaceSnapshot s)
    {
        var effectiveFuel = FuelTelemetry.EffectiveFuelLiters(s, _observedPositiveFuel);
        var samples = FuelSamples();
        var perLap = samples.Count > 0 ? Ewma(samples, .45) :
            s.FuelUsePerHour is > 0 and double hourly && (s.LastLapSeconds ?? s.BestLapSeconds) is double lapTime && lapTime > 0
                ? hourly * lapTime / 3600.0 : (double?)null;
        var laps = perLap > .05 && effectiveFuel is double fuel ? fuel / perLap : null;
        var confidence = Confidence(s, samples.Count > 0 ? Math.Min(1, samples.Count / 4.0) : perLap is null ? 0 : .48);
        var conservativeLaps = laps is null ? null : laps * .95;
        return Result("get_fuel_status", new Dictionary<string, object?>
        {
            ["fuel_liters"] = effectiveFuel,
            ["fuel_per_lap"] = perLap,
            ["laps_remaining_baseline"] = laps,
            ["laps_remaining_conservative"] = conservativeLaps,
            ["laps_remaining_optimistic"] = laps is null ? null : laps * 1.04,
            ["session_laps_remaining"] = s.LapsRemaining
        }, [E("Fuel", effectiveFuel, "L"), E("Valid consumption samples", samples.Count), E("Fuel use per hour", s.FuelUsePerHour, "L/h")], s, confidence,
        perLap is null ? ["Not enough clean fuel samples; collecting laps."] : []);
    }

    private ToolResult RefuelAmount(RaceSnapshot s)
    {
        var fuel = Fuel(s);
        var currentFuel = FuelTelemetry.EffectiveFuelLiters(s, _observedPositiveFuel);
        var perLap = AsDouble(fuel.Fields, "fuel_per_lap");
        var tankCapacity = EstimateTankCapacity(s);
        var conservativeRange = AsDouble(fuel.Fields, "laps_remaining_conservative");
        var lapsUntilStop = conservativeRange is double range
            ? Math.Max(0, (int)Math.Floor(range - 1))
            : (int?)null;
        var fuelAtStop = currentFuel is double current && perLap is double consumption && lapsUntilStop is int until
            ? Math.Max(0, current - consumption * until)
            : (double?)null;
        var lapsAfterStop = s.LapsRemaining is int remaining && lapsUntilStop is int untilStop
            ? Math.Max(0, remaining - untilStop)
            : (int?)null;
        var fuelNeededAfterStop = perLap is double use && lapsAfterStop is int after
            ? use * after
            : (double?)null;
        var targetFuel = tankCapacity is double capacity && fuelNeededAfterStop is double needed
            ? Math.Min(capacity, needed)
            : (double?)null;
        var amountToAdd = targetFuel is double target && fuelAtStop is double predictedRemaining
            ? Math.Max(0, target - predictedRemaining)
            : (double?)null;
        var strategy = amountToAdd is null ? "unknown"
            : fuelNeededAfterStop > tankCapacity ? "fill_to_capacity"
            : "fuel_to_finish";
        var warnings = new List<string>(fuel.Warnings);
        if (tankCapacity is null)
            warnings.Add("Tank capacity is unavailable; refuel amount cannot be calculated.");
        if (s.LapsRemaining is null)
            warnings.Add("Remaining race distance is unavailable; refuel amount cannot be calculated.");
        if (amountToAdd is null && warnings.Count == 0)
            warnings.Add("Reliable consumption or next-stop fuel prediction is unavailable.");
        return Result("get_refuel_amount", new Dictionary<string, object?>
        {
            ["recommended_refuel_liters"] = amountToAdd,
            ["target_fuel_after_stop_liters"] = targetFuel,
            ["predicted_fuel_at_stop_liters"] = fuelAtStop,
            ["estimated_tank_capacity_liters"] = tankCapacity,
            ["fuel_per_lap"] = perLap,
            ["laps_until_planned_stop"] = lapsUntilStop,
            ["laps_after_planned_stop"] = lapsAfterStop,
            ["strategy"] = strategy
        }, [E("Recommended refuel", amountToAdd, "L"), E("Tank capacity", tankCapacity, "L"),
            E("Predicted fuel at stop", fuelAtStop, "L")], s,
            amountToAdd is null ? Math.Min(.3, fuel.Confidence) : fuel.Confidence,
            warnings.Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private ToolResult PersonalTrend(RaceSnapshot s)
    {
        var trend = _sectorTimings.ComparePersonal(s);
        return Result("get_personal_sector_trend", new Dictionary<string, object?>
        {
            ["status"] = trend.Status, ["sector_number"] = trend.SectorNumber,
            ["first_lap"] = trend.FirstLap, ["last_lap"] = trend.LastLap,
            ["first_sector_seconds"] = trend.FirstSeconds, ["latest_sector_seconds"] = trend.LatestSeconds,
            ["loss_seconds"] = trend.LossSeconds, ["valid_lap_count"] = trend.ValidLapCount,
            ["comparison_scope"] = "same_sector_valid_samples_on_three_consecutive_completed_player_laps"
        }, [], s, trend.Status is "stable" or "worsening" ? .85 : .2, []);
    }

    private ToolResult SessionRemaining(RaceSnapshot s)
    {
        var referenceLap = s.LastLapSeconds is > 30 and < 1200 ? s.LastLapSeconds
            : s.BestLapSeconds is > 30 and < 1200 ? s.BestLapSeconds
            : (double?)null;
        var remaining = s.LapsRemaining is int official ? official
            : s.SessionTimeRemainingSeconds is > 0 && referenceLap is > 0
                ? (int)Math.Ceiling(s.SessionTimeRemainingSeconds.Value / referenceLap.Value)
                : (int?)null;
        var estimated = s.LapsRemaining is null && remaining is not null;
        var warnings = new List<string>();
        if (estimated)
            warnings.Add("This is a time-based session; remaining laps are estimated from remaining time and the latest valid lap.");
        if (remaining is null)
            warnings.Add("Remaining race distance is unavailable.");
        return Result("get_session_remaining", new Dictionary<string, object?>
        {
            ["session_laps_remaining"] = s.LapsRemaining,
            ["estimated_laps_remaining"] = estimated ? remaining : null,
            ["time_remaining_seconds"] = s.SessionTimeRemainingSeconds,
            ["estimate_basis_lap_seconds"] = estimated ? referenceLap : null,
            ["is_time_based_estimate"] = estimated
        }, [E("Official remaining laps", s.LapsRemaining), E("Estimated remaining laps", remaining)], s,
        Confidence(s, s.LapsRemaining is not null ? .95 : remaining is not null ? .58 : 0), warnings);
    }

    private ToolResult StintStatus(RaceSnapshot s)
    {
        var observed = s.Lap > 0 ? _intelligence.CurrentPlayerStintLap(s.Lap) : (int?)null;
        var confirmed = _intelligence.PlayerStintStartConfirmedFromPitExit;
        var warnings = new List<string>();
        if (!confirmed && observed is not null)
            warnings.Add("The app started during this stint; only laps observed since startup are available until the next pit exit.");
        if (observed is null)
            warnings.Add("Current stint lap is unavailable.");
        return Result("get_stint_status", new Dictionary<string, object?>
        {
            ["stint_laps_observed"] = observed,
            ["stint_start_confirmed_from_pit_exit"] = confirmed,
            ["current_race_lap"] = s.Lap > 0 ? s.Lap : null
        }, [E("Observed stint laps", observed)], s,
        Confidence(s, observed is null ? 0 : confirmed ? .9 : .45), warnings);
    }

    private ToolResult Pace(RaceSnapshot s, PaceMode mode)
    {
        var estimate = _paceStatistics.Estimate(_intelligence.PlayerPaceSamples, s,
            _intelligence.CurrentPlayerStintLap(s.Lap), mode, HasNearbyTraffic(s));
        var target = estimate.TargetLapSeconds;
        return Result("get_pace_target", new Dictionary<string, object?>
        {
            ["mode"] = mode.ToString().ToLowerInvariant(), ["target_lap_seconds"] = target,
            ["sustainable_baseline_seconds"] = estimate.SustainableBaselineSeconds,
            ["last_lap_seconds"] = s.LastLapSeconds,
            ["delta_to_target_seconds"] = s.LastLapSeconds is null || target is null ? null : s.LastLapSeconds - target,
            ["fuel_effect_seconds_per_liter"] = estimate.FuelEffectSecondsPerLiter,
            ["track_temp_effect_seconds_per_c"] = estimate.TrackTemperatureEffectSecondsPerC,
            ["traffic_loss_seconds"] = estimate.TrafficLossSeconds,
            ["traffic_detected"] = estimate.TrafficDetected,
            ["clean_sample_count"] = estimate.CleanSampleCount,
            ["stint_count"] = estimate.StintCount,
            ["current_stint_lap"] = estimate.CurrentStintLap,
            ["pace_window_profile"] = estimate.WindowProfile,
            ["short_window_samples"] = estimate.ShortWindowSamples,
            ["medium_window_samples"] = estimate.MediumWindowSamples,
            ["current_driver_samples"] = estimate.CurrentDriverSamples,
            ["recent_context_reset"] = estimate.RecentContextReset
        },
        [E("Clean lap samples", estimate.CleanSampleCount), E("Stints", estimate.StintCount),
            E("Current stint lap", estimate.CurrentStintLap), E("Last lap", s.LastLapSeconds, "s")],
        s, Confidence(s, estimate.Confidence),
        estimate.SustainableBaselineSeconds is null
            ? estimate.Warnings.Concat(["No valid lap time available."]).ToArray()
            : estimate.Warnings);
    }

    private ToolResult Opponent(RaceSnapshot s, bool ahead)
    {
        var sameClass = s.Opponents.Where(x => SameClass(s, x)).ToArray();
        var liveCandidates = sameClass.Where(x => (!x.OnPitRoad || s.OnPitRoad) &&
            x.GapSeconds is not null && AdjacentOpponentDirection.Matches(x, ahead));
        var car = liveCandidates.OrderBy(AdjacentOpponentDirection.Distance).FirstOrDefault();
        var selectionBasis = car is null ? null : "live_gap";

        if (car is null && s.OnPitRoad)
        {
            if (PlayerClassKnown(s) && s.ClassPosition is > 0)
            {
                var ranked = sameClass.Where(x => x.ClassPosition > 0 &&
                    (ahead ? x.ClassPosition < s.ClassPosition : x.ClassPosition > s.ClassPosition));
                car = ahead
                    ? ranked.OrderByDescending(x => x.ClassPosition).FirstOrDefault()
                    : ranked.OrderBy(x => x.ClassPosition).FirstOrDefault();
                if (car is not null) selectionBasis = "class_position";
            }
            else if (s.OverallPosition is > 0)
            {
                var ranked = s.Opponents.Where(x => x.Position > 0 &&
                    (ahead ? x.Position < s.OverallPosition : x.Position > s.OverallPosition));
                car = ahead
                    ? ranked.OrderByDescending(x => x.Position).FirstOrDefault()
                    : ranked.OrderBy(x => x.Position).FirstOrDefault();
                if (car is not null) selectionBasis = "overall_position";
            }
        }

        var gap = car?.GapSeconds is double g ? Math.Abs(g) : (double?)null;
        var gapLap = car is null ? null : _intelligence.RecentGapLaps(car.CarIndex).LastOrDefault();
        var reliableGapLap = gapLap?.Reliable == true ? gapLap : null;
        var paceEstimate = _intelligence.PredictAdjacent(s, ahead);
        var lastLapsEligible = car is not null &&
                               _intelligence.CurrentLapCanUseLastLap(s.PlayerCarIndex) &&
                               _intelligence.CurrentLapCanUseLastLap(car.CarIndex);
        var relativePaceReliable = car is not null && paceEstimate.Opponent?.CarIndex == car.CarIndex &&
                                   paceEstimate.MediumWindowSamples >= 3 &&
                                   paceEstimate.OpponentLapDeltaSecondsPerLap is not null;
        double? relativePace = lastLapsEligible && !s.OnPitRoad &&
                               car?.LastLapSeconds is double ol && s.LastLapSeconds is double pl &&
                               ol > 30 && pl > 30 && Math.Abs(ol - pl) <= Math.Min(30, Math.Min(ol, pl) * .15)
            ? ol - pl : null;
        if (relativePaceReliable)
            relativePace = paceEstimate.OpponentLapDeltaSecondsPerLap;
        double? catchLaps = relativePace is < -.05 && gap is double seconds ? seconds / -relativePace : null;
        var warnings = car is null
            ? ["No reliable opponent match."]
            : !lastLapsEligible
                ? paceEstimate.Warnings
            : gap is null && s.OnPitRoad
                ? [$"Live gap unavailable while player is on pit road; opponent selected by {selectionBasis?.Replace('_', ' ')}."]
                : Array.Empty<string>();
        var confidence = car is null ? 0 : gap is not null ? relativePace is null ? .55 : .78 : car.LastLapSeconds is null ? .35 : .58;
        return Result(ahead ? "get_car_ahead" : "get_car_behind", new Dictionary<string, object?>
        {
            ["car_index"] = car?.CarIndex, ["gap_seconds"] = gap, ["overall_position"] = car?.Position,
            ["class_position"] = car?.ClassPosition,
            ["opponent_last_lap_seconds"] = car?.LastLapSeconds, ["relative_pace_seconds_per_lap"] = relativePace,
            ["relative_pace_reliable"] = relativePaceReliable,
            ["estimated_catch_laps"] = catchLaps, ["on_pit_road"] = car?.OnPitRoad,
            ["player_on_pit_road"] = s.OnPitRoad, ["live_gap_available"] = gap is not null,
            ["prediction_status"] = paceEstimate.Status,
            ["selection_basis"] = selectionBasis, ["gap_source"] = car?.GapSource,
            ["same_class"] = car is not null && SameClassKnown(s, car), ["class_name"] = car?.ClassName,
            ["lap_difference"] = car?.LapDifference,
            ["car_number"] = car?.CarNumber, ["driver_name"] = car?.DriverName,
            ["tyre_compound_id_raw"] = car?.TireCompoundId,
            ["tyre_compound_type"] = TyrePresentation.Category(car?.TireCompoundType),
            ["tyre_compound_type_raw"] = car?.TireCompoundType,
            ["last_gap_summary_lap"] = reliableGapLap?.Lap,
            ["lap_start_gap_seconds"] = reliableGapLap is null ? null : Math.Abs(reliableGapLap.StartGapSeconds),
            ["lap_end_gap_seconds"] = reliableGapLap is null ? null : Math.Abs(reliableGapLap.EndGapSeconds),
            ["lap_minimum_gap_seconds"] = reliableGapLap?.MinimumAbsoluteGapSeconds,
            ["lap_maximum_gap_seconds"] = reliableGapLap?.MaximumAbsoluteGapSeconds,
            ["lap_net_closing_seconds"] = reliableGapLap?.NetClosingSeconds,
            ["lap_gap_valid_samples"] = gapLap?.ValidSamples,
            ["lap_gap_track_coverage_ratio"] = gapLap?.TrackCoverage,
            ["lap_gap_start_relation"] = gapLap?.StartRelation.ToString().ToLowerInvariant(),
            ["lap_gap_end_relation"] = gapLap?.EndRelation.ToString().ToLowerInvariant(),
            ["lap_passed_during_lap"] = gapLap?.PassedDuringLap,
            ["lap_gap_contaminated"] = gapLap?.Contaminated,
            ["lap_gap_reliable"] = gapLap?.Reliable ?? false,
            ["lap_gap_confidence"] = gapLap?.Confidence
        }, [E("Opponent gap", gap, "s"), E("Opponent last lap", car?.LastLapSeconds, "s")], s,
            Confidence(s, confidence), warnings);
    }

    private ToolResult RelativePace(RaceSnapshot s, bool ahead)
    {
        var estimate = _intelligence.PredictAdjacent(s, ahead);
        var gapLap = estimate.Opponent is null
            ? null
            : _intelligence.RecentGapLaps(estimate.Opponent.CarIndex).LastOrDefault();
        return Result(ahead ? "get_relative_pace_ahead" : "get_relative_pace_behind",
            new Dictionary<string, object?>
            {
                ["status"] = estimate.Status,
                ["target_reference"] = ahead ? "car_ahead" : "car_behind",
                ["opponent_car_index"] = estimate.Opponent?.CarIndex,
                ["opponent_car_number"] = estimate.Opponent?.CarNumber,
                ["opponent_driver_name"] = estimate.Opponent?.DriverName,
                ["opponent_class_position"] = estimate.Opponent?.ClassPosition,
                ["current_gap_seconds"] = estimate.CurrentGapSeconds,
                ["opponent_lap_delta_seconds_per_lap"] = estimate.OpponentLapDeltaSecondsPerLap,
                ["opponent_gain_seconds_per_lap"] = estimate.OpponentGainSecondsPerLap,
                ["gap_trend_seconds_per_lap"] = estimate.GapTrendSecondsPerLap,
                ["predicted_gap_next_lap_seconds"] = estimate.PredictedGapNextLapSeconds,
                ["estimated_catch_laps"] = estimate.EstimatedCatchLaps,
                ["player_clean_lap_samples"] = estimate.PlayerLapSamples,
                ["opponent_clean_lap_samples"] = estimate.OpponentLapSamples,
                ["gap_history_samples"] = estimate.GapSamples,
                ["short_window_samples"] = estimate.ShortWindowSamples,
                ["medium_window_samples"] = estimate.MediumWindowSamples,
                ["trend_persistence_laps"] = estimate.TrendPersistenceLaps,
                ["prediction_uncertainty_seconds"] = estimate.PredictionUncertaintySeconds,
                ["uses_race_history"] = true,
                ["last_gap_summary_lap"] = gapLap?.Lap,
                ["lap_start_gap_seconds"] = gapLap is null ? null : Math.Abs(gapLap.StartGapSeconds),
                ["lap_end_gap_seconds"] = gapLap is null ? null : Math.Abs(gapLap.EndGapSeconds),
                ["lap_minimum_gap_seconds"] = gapLap?.MinimumAbsoluteGapSeconds,
                ["lap_maximum_gap_seconds"] = gapLap?.MaximumAbsoluteGapSeconds,
                ["lap_net_closing_seconds"] = gapLap?.NetClosingSeconds,
                ["lap_gap_valid_samples"] = gapLap?.ValidSamples,
                ["lap_gap_track_coverage_ratio"] = gapLap?.TrackCoverage,
                ["lap_gap_start_relation"] = gapLap?.StartRelation.ToString().ToLowerInvariant(),
                ["lap_gap_end_relation"] = gapLap?.EndRelation.ToString().ToLowerInvariant(),
                ["lap_passed_during_lap"] = gapLap?.PassedDuringLap,
                ["lap_gap_contaminated"] = gapLap?.Contaminated,
                ["lap_gap_reliable"] = gapLap?.Reliable,
                ["lap_gap_confidence"] = gapLap?.Confidence
            },
            [E("Current gap", estimate.CurrentGapSeconds, "s"),
             E("Opponent pace delta", estimate.OpponentLapDeltaSecondsPerLap, "s/lap"),
             E("Gap trend", estimate.GapTrendSecondsPerLap, "s/lap")],
            s, Confidence(s, estimate.Confidence), estimate.Warnings);
    }

    private ToolResult CanFinish(RequestPlan plan, RaceSnapshot s)
    {
        var fuel = Fuel(s);
        var perLap = AsDouble(fuel.Fields, "fuel_per_lap");
        var current = FuelTelemetry.EffectiveFuelLiters(s, _observedPositiveFuel);
        var needed = perLap is double use && s.LapsRemaining is int laps ? use * Math.Max(0, laps) : (double?)null;
        var margin = current is double available && needed is double required ? available - required : (double?)null;
        var decision = margin switch { >= 0 => "can_finish", < 0 => "cannot_finish", _ => "unknown" };
        var missing = Missing(("FuelLevel", current), ("FuelPerLap", perLap), ("RemainingLaps", s.LapsRemaining));
        var reasons = decision switch
        {
            "can_finish" => new[] { "FUEL_SUFFICIENT" },
            "cannot_finish" => new[] { "FUEL_DEFICIT" },
            _ => new[] { "INSUFFICIENT_FUEL_HISTORY" }
        };
        return DecisionResult("decide_can_finish", plan, decision, decision == "can_finish", reasons, missing,
            new Dictionary<string, object?>
            {
                ["fuel_liters"] = current,
                ["fuel_per_lap"] = perLap,
                ["session_laps_remaining"] = s.LapsRemaining,
                ["fuel_needed_to_finish_liters"] = needed,
                ["fuel_margin_liters"] = margin is >= 0 ? margin : null,
                ["fuel_deficit_liters"] = margin is < 0 ? -margin : null
            }, s, missing.Count == 0 ? fuel.Confidence : Math.Min(.38, fuel.Confidence),
            missing.Count == 0 ? [] : ["Fuel level, clean-lap consumption, or remaining laps are unavailable."]);
    }

    private ToolResult CanStayOut(RequestPlan plan, RaceSnapshot s)
    {
        var fuel = Fuel(s);
        var perLap = AsDouble(fuel.Fields, "fuel_per_lap");
        var fuelEnough = FuelTelemetry.EffectiveFuelLiters(s, _observedPositiveFuel) is double available && perLap is double use ? available >= use * 1.05 : (bool?)null;
        var pace = _intelligence.PredictAdjacent(s, false);
        var gain = pace.GapTrendSecondsPerLap ?? pace.OpponentGainSecondsPerLap;
        var positionRisk = pace.PredictedGapNextLapSeconds is double predicted
            ? predicted <= .5
            : pace.EstimatedCatchLaps is double catchLaps ? catchLaps <= 1 : (bool?)null;
        var missing = Missing(("FuelOneMoreLap", fuelEnough), ("GapBehind", pace.CurrentGapSeconds),
            ("RelativePaceBehind", gain));
        var decision = fuelEnough switch
        {
            false => "pit_for_fuel",
            true when positionRisk == false => "stay_out",
            true when positionRisk == true => "position_at_risk",
            _ => "unknown"
        };
        var reasons = decision switch
        {
            "stay_out" => new[] { "FUEL_SUFFICIENT", "POSITION_NOT_AT_IMMEDIATE_RISK" },
            "pit_for_fuel" => new[] { "FUEL_INSUFFICIENT_FOR_ONE_MORE_LAP" },
            "position_at_risk" => new[] { "POSITION_AT_RISK_NEXT_LAP" },
            _ => new[] { "INSUFFICIENT_RECENT_HISTORY" }
        };
        var confidence = missing.Count == 0 ? Math.Min(fuel.Confidence, pace.Confidence) : .3;
        return DecisionResult("decide_can_stay_out", plan, decision, decision == "stay_out", reasons, missing,
            new Dictionary<string, object?>
            {
                ["fuel_enough_one_more_lap"] = fuelEnough,
                ["decision_horizon_laps"] = 1,
                ["gap_behind_seconds"] = pace.CurrentGapSeconds,
                ["closing_rate_seconds_per_lap"] = gain,
                ["predicted_gap_next_lap_seconds"] = pace.PredictedGapNextLapSeconds,
                ["estimated_catch_laps"] = pace.EstimatedCatchLaps,
                ["position_risk_next_lap"] = positionRisk,
                ["opponent_car_index"] = pace.Opponent?.CarIndex,
                ["opponent_car_number"] = pace.Opponent?.CarNumber,
                ["opponent_driver_name"] = pace.Opponent?.DriverName
            }, s, confidence, fuel.Warnings.Concat(pace.Warnings).Distinct().ToArray());
    }

    private ToolResult ShouldPit(RequestPlan plan, RaceSnapshot s)
    {
        var fuel = Fuel(s);
        var pit = Pit(s);
        var fuelLaps = AsDouble(fuel.Fields, "laps_remaining_conservative");
        var fuelCritical = fuelLaps is <= 1.25;
        // Pit transit/service loss and rejoin traffic require a representative benchmark.
        // The current benchmark recorder persists data in the application layer, so no value
        // is silently invented here until that store is formally connected to this analyzer.
        double? pitLoss = null;
        var rejoinTrafficAvailable = false;
        var decision = s.OnPitRoad ? "already_pitting" : fuelCritical ? "pit_now" : "unknown";
        var missing = new List<string>();
        if (pitLoss is null) missing.Add("PitLoss");
        if (!rejoinTrafficAvailable) missing.Add("RejoinTraffic");
        if (fuelLaps is null) missing.Add("FuelStatus");
        var reasons = decision switch
        {
            "pit_now" => new[] { "FUEL_CRITICAL" },
            "already_pitting" => new[] { "PLAYER_ON_PIT_ROAD" },
            _ => new[] { "PIT_LOSS_UNAVAILABLE", "REJOIN_TRAFFIC_UNAVAILABLE" }
        };
        return DecisionResult("decide_should_pit", plan, decision,
            decision == "already_pitting" || decision == "pit_now", reasons, missing,
            new Dictionary<string, object?>
            {
                ["fuel_liters"] = s.FuelLiters,
                ["fuel_per_lap"] = AsDouble(fuel.Fields, "fuel_per_lap"),
                ["fuel_laps_conservative"] = fuelLaps,
                ["session_laps_remaining"] = s.LapsRemaining,
                ["pit_window_earliest_lap"] = pit.Fields.GetValueOrDefault("earliest_lap"),
                ["pit_window_latest_lap"] = pit.Fields.GetValueOrDefault("latest_lap"),
                ["pit_loss_seconds"] = pitLoss,
                ["rejoin_traffic_available"] = rejoinTrafficAvailable,
                ["player_on_pit_road"] = s.OnPitRoad
            }, s, decision == "pit_now" ? Math.Max(.65, fuel.Confidence) : decision == "already_pitting" ? .95 : .2,
            decision == "unknown" ? ["A reliable pit-loss benchmark and rejoin-traffic estimate are unavailable."] : []);
    }

    private static ToolResult DecisionResult(
        string toolName,
        RequestPlan plan,
        string decision,
        bool safe,
        IReadOnlyList<string> reasons,
        IReadOnlyList<string> missing,
        IReadOnlyDictionary<string, object?> facts,
        RaceSnapshot snapshot,
        double confidence,
        IReadOnlyList<string> warnings)
    {
        var fields = new Dictionary<string, object?>(facts, StringComparer.OrdinalIgnoreCase)
        {
            ["result_type"] = plan.Intent + "Result",
            ["request_kind"] = plan.Kind.ToString(),
            ["decision"] = decision,
            ["safe"] = safe,
            ["reasons"] = reasons,
            ["required_inputs"] = plan.RequiredInputs,
            ["optional_inputs"] = plan.OptionalInputs,
            ["missing_inputs"] = missing,
            ["data_age_ms"] = Math.Max(0, snapshot.DataAge.TotalMilliseconds)
        };
        return Result(toolName, fields, [], snapshot, Confidence(snapshot, confidence), warnings);
    }

    private static List<string> Missing(params (string Name, object? Value)[] values) =>
        values.Where(value => value.Value is null).Select(value => value.Name).ToList();

    private static double? AsDouble(IReadOnlyDictionary<string, object?> fields, string key) =>
        fields.TryGetValue(key, out var value) && value is not null
            ? Convert.ToDouble(value, CultureInfo.InvariantCulture)
            : null;

    private ToolResult Position(RaceSnapshot s) => Result("get_class_position",
        new Dictionary<string, object?> { ["overall_position"] = s.OverallPosition, ["class_position"] = s.ClassPosition },
        [E("Overall position", s.OverallPosition), E("Class position", s.ClassPosition)], s, Confidence(s, s.ClassPosition is null ? 0 : .9), []);

    private ToolResult Pit(RaceSnapshot s)
    {
        var fuel = Fuel(s);
        var peerPattern = EstimateSameClassPitPattern(s);
        var fuelLaps = fuel.Fields["laps_remaining_conservative"] as double?;
        int? latest = fuelLaps is null ? null : s.Lap + Math.Max(0, (int)Math.Floor(fuelLaps.Value - 1));
        var fields = new Dictionary<string, object?>
        {
            ["earliest_lap"] = latest is null ? null : Math.Max(s.Lap + 1, latest.Value - 2),
            ["latest_lap"] = latest, ["box_now"] = fuelLaps is <= 1.5, ["fuel_laps_conservative"] = fuelLaps
        };
        foreach (var field in peerPattern.Fields) fields[field.Key] = field.Value;
        var evidence = fuel.Evidence.Concat([E("Monitored same-class cars", peerPattern.Fields["monitored_same_class_cars"]),
            E("Pit-pattern candidates", peerPattern.Fields["pit_pattern_candidate_count"]) ]).ToArray();
        return Result("get_pit_window", fields, evidence, s,
            Math.Max(Math.Max(0, fuel.Confidence - .08), peerPattern.Confidence),
            fuel.Warnings.Concat(peerPattern.Warnings).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private ToolResult Weather(RaceSnapshot s)
    {
        var wet = DetermineTrackWetState(s.Weather);
        var raining = IsRainingAtStartFinish(s.Weather);
        var rainIntensity = RainIntensity(s.Weather.Precipitation);
        var history = _intelligence.WeatherHistory;
        var baseline = history.FirstOrDefault(sample => sample.ObservedAt <= s.Timestamp - TimeSpan.FromSeconds(10))
            ?? history.FirstOrDefault(sample => sample.ObservedAt < s.Timestamp);
        var trackTemperatureChange = baseline?.TrackTemperatureC is double previousTrackTemperature &&
                                     s.Weather.TrackTemperatureC is double currentTrackTemperature
            ? currentTrackTemperature - previousTrackTemperature
            : (double?)null;
        var wetnessChanged = baseline?.TrackWetness is TrackWetnessState previousWetness &&
                             s.Weather.TrackWetness is TrackWetnessState currentWetness
            ? previousWetness != currentWetness
            : (bool?)null;
        var historySeconds = baseline is null ? (double?)null : Math.Max(0, (s.Timestamp - baseline.ObservedAt).TotalSeconds);
        var wetnessName = s.Weather.TrackWetness is TrackWetnessState state && state != TrackWetnessState.Unknown
            ? ToSnakeCase(state.ToString())
            : null;
        return Result("get_weather", new Dictionary<string, object?>
        {
            ["air_temp_c"] = s.Weather.AirTemperatureC, ["track_temp_c"] = s.Weather.TrackTemperatureC,
            ["precipitation_raw"] = s.Weather.Precipitation, ["track_wetness"] = wetnessName,
            ["declared_wet"] = s.Weather.DeclaredWet, ["is_wet"] = wet,
            ["is_raining_on_track"] = raining,
            ["rain_intensity"] = rainIntensity,
            ["rain_tyres_permitted"] = s.Weather.DeclaredWet,
            ["weather_scenario"] = WeatherScenario(raining, wet),
            ["wind_speed_ms"] = s.Weather.WindSpeedMs,
            ["track_temp_change_c"] = trackTemperatureChange,
            ["wetness_changed"] = wetnessChanged,
            ["weather_history_seconds"] = historySeconds
        }, [E("Track wetness", wetnessName), E("Precipitation", s.Weather.Precipitation)], s,
        Confidence(s, wetnessName is not null ? .9 : raining is not null || s.Weather.DeclaredWet is not null ? .45 : 0),
        wet is null ? ["Track condition is unknown because a valid wetness state is unavailable."] : []);
    }

    public void ObserveCornerSegments(RaceSnapshot snapshot)
    {
        _intelligence.TopSpeeds.Observe(snapshot);
        _trackLimits.Observe(snapshot);
        _cornerAbs.Observe(snapshot);
        _forwardHazards.Observe(snapshot);
        _wetCornerRisks.Observe(snapshot);
        _cornerSegments.Observe(snapshot);
        _sectorTimings.Observe(snapshot);
    }

    public SectorTimingComparison CompareLatestSectorBehind(RaceSnapshot snapshot) =>
        _sectorTimings.CompareBehind(snapshot);

    public IReadOnlyList<SituationReportItem> TrackLimitCandidates(RaceSnapshot snapshot, bool english) =>
        _trackLimits.Candidates(snapshot, english, UseCornerTurnNumbers);

    public IReadOnlyList<SituationReportItem> CornerAbsCandidates(RaceSnapshot snapshot, bool english) =>
        _cornerAbs.Candidates(snapshot, english, UseCornerTurnNumbers);

    public IReadOnlyList<SituationReportItem> ForwardHazardCandidates(RaceSnapshot snapshot, bool english) =>
        _forwardHazards.Candidates(snapshot, english, UseCornerTurnNumbers);

    public IReadOnlyList<SituationReportItem> WetCornerRiskCandidates(RaceSnapshot snapshot, bool english) =>
        _wetCornerRisks.Candidates(snapshot, english, UseCornerTurnNumbers);

    private ToolResult Wind(RaceSnapshot s)
    {
        var estimate = _latestRelativeWind;
        var warnings = new List<string>();
        if (s.DataAge > TimeSpan.FromMilliseconds(500))
            warnings.Add("Relative wind unavailable because telemetry is stale.");
        else if (s.SpeedMs is not >= 5)
            warnings.Add("Relative wind unavailable until the car is moving at racing speed.");
        else if (s.Weather.WindSpeedMs is null || s.Weather.WindDirectionRad is null || s.YawNorthRad is null)
            warnings.Add("Relative wind unavailable because wind direction, speed, or vehicle heading is missing.");
        else if (estimate is null)
            warnings.Add("Relative wind is currently unavailable.");

        return Result("get_relative_wind", new Dictionary<string, object?>
        {
            ["relative_wind"] = estimate?.Direction,
            ["wind_strength"] = estimate?.Strength,
            ["wind_speed_ms"] = estimate?.WindSpeedMs,
            ["headwind_component_ms"] = estimate is null ? null : Math.Max(0, estimate.HeadwindComponentMs),
            ["tailwind_component_ms"] = estimate is null ? null : Math.Max(0, -estimate.HeadwindComponentMs),
            ["crosswind_from_right_component_ms"] = estimate is null ? null : Math.Max(0, estimate.CrosswindFromRightComponentMs),
            ["crosswind_from_left_component_ms"] = estimate is null ? null : Math.Max(0, -estimate.CrosswindFromRightComponentMs),
            ["sample_count"] = estimate?.SampleCount
        }, [E("Wind speed", estimate?.WindSpeedMs, "m/s"), E("Relative wind", estimate?.Direction),
            E("Wind strength", estimate?.Strength)], s, estimate?.Confidence ?? 0, warnings);
    }

    private ToolResult CornerComparison(RaceSnapshot s, bool ahead, int? requestedCornerNumber)
    {
        var estimate = _cornerSegments.Compare(s, ahead, requestedCornerNumber);
        var fields = new Dictionary<string, object?>
        {
            ["status"] = estimate.Status,
            ["comparison_direction"] = ahead ? "ahead" : "behind",
            ["corner_reference_style"] = UseCornerTurnNumbers ? "turn_number" : "name",
            ["track_code"] = estimate.Track?.TrackCode,
            ["track_landmark_count"] = estimate.Track?.Landmarks.Count,
            ["opponent_car_index"] = estimate.Opponent?.CarIndex,
            ["opponent_car_number"] = estimate.Opponent?.CarNumber,
            ["opponent_driver_name"] = estimate.Opponent?.DriverName,
            ["opponent_class_position"] = estimate.Opponent?.ClassPosition,
            ["player_landmarks_with_samples"] = estimate.PlayerLandmarksWithSamples,
            ["opponent_landmarks_with_samples"] = estimate.OpponentLandmarksWithSamples,
            ["requested_corner_turn_number"] = requestedCornerNumber,
            ["requested_corner_name"] = estimate.RequestedLandmark is null ? null : CornerReference(estimate.RequestedLandmark).Label,
            ["requested_corner_comparison"] = estimate.RequestedDeltaSeconds is double requestedDelta
                ? requestedDelta >= .15 ? "opponent_faster" : requestedDelta <= -.15 ? "opponent_slower" : "similar"
                : null,
            ["requested_corner_difference_seconds"] = estimate.RequestedDeltaSeconds is double difference
                ? Math.Abs(difference) : null,
            ["requested_corner_player_best_seconds"] = estimate.RequestedPlayerBestSeconds,
            ["requested_corner_opponent_best_seconds"] = estimate.RequestedOpponentBestSeconds,
            ["requested_corner_player_samples"] = estimate.RequestedPlayerSamples,
            ["requested_corner_opponent_samples"] = estimate.RequestedOpponentSamples
        };
        for (var index = 0; index < 3; index++)
        {
            var suffix = index + 1;
            var advantage = index < estimate.Advantages.Count ? estimate.Advantages[index] : null;
            var reportReference = CornerReference(advantage?.Landmark);
            fields[$"faster_corner_{suffix}_name"] = reportReference.Label;
            fields[$"faster_corner_{suffix}_turn_number"] = reportReference.ExposedTurnNumber;
            fields[$"faster_corner_{suffix}_delta_seconds"] = advantage?.OpponentFasterBySeconds;
            fields[$"player_corner_{suffix}_best_seconds"] = advantage?.PlayerBestSeconds;
            fields[$"opponent_corner_{suffix}_best_seconds"] = advantage?.OpponentBestSeconds;
            fields[$"faster_corner_{suffix}_common_overtaking_spot"] = advantage?.Landmark.CommonOvertakingSpot;
            fields[$"faster_corner_{suffix}_player_samples"] = advantage?.PlayerSamples;
            fields[$"faster_corner_{suffix}_opponent_samples"] = advantage?.OpponentSamples;
        }
        // Completed official sectors can explain rear pressure before landmark
        // samples are ready. They are observed timings, not a corner diagnosis.
        var sector = !ahead && requestedCornerNumber is null ? CompareLatestSectorBehind(s) : null;
        var sectorFallback = sector is { Status: "available", OpponentGainSeconds: > 0, SectorNumber: not null } &&
            estimate.Status is "collecting" or "track_landmarks_unavailable" or "no_faster_landmark";
        if (sectorFallback)
        {
            fields["status"] = "official_sector_fallback";
            fields["opponent_car_index"] = sector!.Opponent?.CarIndex;
            fields["sector_number"] = sector.SectorNumber;
            fields["sector_gain_seconds"] = sector.OpponentGainSeconds;
            fields["comparison_scope"] = "latest_valid_completed_official_sector";
        }
        return Result(ahead ? "compare_corners_ahead" : "compare_corners_behind", fields,
            [E("Track landmarks", estimate.Track?.Landmarks.Count),
                E("Player sampled landmarks", estimate.PlayerLandmarksWithSamples),
                E("Opponent sampled landmarks", estimate.OpponentLandmarksWithSamples)],
            s, Confidence(s, sectorFallback ? sector!.Confidence : estimate.Confidence), estimate.Warnings);
    }

    private (string? Label, int? ExposedTurnNumber) CornerReference(TrackLandmarkDefinition? landmark)
    {
        if (landmark is null) return (null, null);
        if (UseCornerTurnNumbers && landmark.TurnNumber is int preferredNumber)
            return ($"Turn {preferredNumber}", preferredNumber);

        var displayUsesTurnNumber = landmark.DisplayName.StartsWith("Turn ", StringComparison.OrdinalIgnoreCase);
        return (landmark.DisplayName, displayUsesTurnNumber ? landmark.TurnNumber : null);
    }

    private static ToolResult Tyres(RaceSnapshot s)
    {
        var wet = DetermineTrackWetState(s.Weather);
        var raining = IsRainingAtStartFinish(s.Weather);
        var rainIntensity = RainIntensity(s.Weather.Precipitation);
        var wetnessName = s.Weather.TrackWetness is TrackWetnessState state && state != TrackWetnessState.Unknown
            ? ToSnakeCase(state.ToString())
            : null;
        var recommendation = wet switch { true => "wet", false => "dry", _ => null };
        var currentCategory = TyreCategory(s.CurrentTireCompoundType);
        bool? shouldChange = recommendation is null || currentCategory is null || currentCategory == "all_purpose"
            ? null
            : !string.Equals(recommendation, currentCategory, StringComparison.OrdinalIgnoreCase);
        var warnings = new List<string>();
        if (recommendation is null)
            warnings.Add("Tyre recommendation unavailable because track wetness is unknown.");
        if (s.CurrentTireCompoundId is not null && s.CurrentTireCompoundType is null)
            warnings.Add("Current compound index is present but its type mapping is unavailable in SessionInfo.");
        else if (s.CurrentTireCompoundId is null)
            warnings.Add("Current and selected pit tyre compounds are unavailable for this car or session.");
        return Result("get_tyre_recommendation", new Dictionary<string, object?>
        {
            ["track_wetness"] = wetnessName,
            ["precipitation_raw"] = s.Weather.Precipitation,
            ["declared_wet"] = s.Weather.DeclaredWet,
            ["is_raining_on_track"] = raining,
            ["rain_intensity"] = rainIntensity,
            ["rain_tyres_permitted"] = s.Weather.DeclaredWet,
            ["weather_scenario"] = WeatherScenario(raining, wet),
            ["recommended_tyre_type"] = recommendation,
            ["recommendation_basis"] = wetnessName is not null ? "track_wetness_state" : wet is true ? "rain_signal" : null,
            ["current_tyre_compound_id_raw"] = s.CurrentTireCompoundId,
            ["current_tyre_compound_type"] = TyrePresentation.Category(s.CurrentTireCompoundType),
            ["current_tyre_compound_type_raw"] = s.CurrentTireCompoundType,
            ["selected_pit_tyre_compound_id_raw"] = s.PitTireCompoundId,
            ["selected_pit_tyre_compound_type"] = TyrePresentation.Category(s.PitTireCompoundType),
            ["selected_pit_tyre_compound_type_raw"] = s.PitTireCompoundType,
            ["should_change"] = shouldChange,
            ["available_tyre_types"] = s.AvailableTireCompounds.Values.Select(TyrePresentation.Category)
                .Where(type => type is not null).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
        }, [E("Track wetness", wetnessName), E("Current tyre compound ID", s.CurrentTireCompoundId)], s,
        Confidence(s, recommendation is null ? 0 : wetnessName is null ? .45 : .9), warnings);
    }

    private ToolResult TyrePaceComparison(RaceSnapshot s)
    {
        var playerCategory = TyreCategory(s.CurrentTireCompoundType);
        var comparisonCategory = playerCategory switch { "dry" => "wet", "wet" => "dry", _ => null };
        if (comparisonCategory is null)
            return Result("compare_tyre_pace", new Dictionary<string, object?>
            {
                ["player_tyre_type"] = TyrePresentation.Category(s.CurrentTireCompoundType),
                ["comparison_tyre_type"] = null,
                ["player_baseline_lap_seconds"] = null,
                ["comparison_baseline_lap_seconds"] = null,
                ["comparison_pace_delta_seconds_per_lap"] = null,
                ["comparison_faster_by_seconds_per_lap"] = null,
                ["comparison_car_count"] = 0
            }, [], s, 0, ["Player tyre type is unknown or not comparable as dry versus wet."]);

        var playerHistory = _intelligence.PlayerPaceSamples.Where(lap => lap.Valid && TyreCategory(lap.TireCompoundType) == playerCategory)
            .TakeLast(5).Select(lap => lap.LapTimeSeconds).ToArray();
        var playerTimes = playerHistory.Length > 0 ? playerHistory
            : s.LastLapSeconds is > 30 and < 1200 ? [s.LastLapSeconds.Value] : [];

        var opponentHistory = _opponentTyreHistory.Values.SelectMany(history => history).ToArray();
        var opponentHistoryCount = opponentHistory.Length;
        var historicalCars = opponentHistory
            .Where(lap => lap.Valid && lap.ClassMatches && TyreCategory(lap.TireCompoundType) == comparisonCategory)
            .GroupBy(lap => lap.CarIndex)
            .Select(group => Median(group.TakeLast(3).Select(lap => lap.LapTimeSeconds).Order().ToArray()))
            .ToList();
        var represented = opponentHistory.Where(lap => TyreCategory(lap.TireCompoundType) == comparisonCategory)
            .Select(lap => lap.CarIndex).ToHashSet();
        historicalCars.AddRange(s.Opponents.Where(opponent => SameClass(s, opponent) && !opponent.OnPitRoad &&
                !represented.Contains(opponent.CarIndex) && TyreCategory(opponent.TireCompoundType) == comparisonCategory &&
                opponent.LastLapSeconds is > 30 and < 1200)
            .Select(opponent => opponent.LastLapSeconds!.Value));

        var playerBaseline = playerTimes.Length > 0 ? Median(playerTimes.Order().ToArray()) : (double?)null;
        var comparisonBaseline = historicalCars.Count > 0 ? Median(historicalCars.Order().ToArray()) : (double?)null;
        var delta = playerBaseline is double player && comparisonBaseline is double comparison ? comparison - player : (double?)null;
        var fasterBy = delta is < 0 ? -delta : (double?)null;
        var warnings = new List<string>();
        if (playerHistory.Length == 0) warnings.Add("Player comparison uses only the latest lap while tyre-specific history is collected.");
        if (opponentHistoryCount == 0) warnings.Add("Opponent comparison uses latest laps while multi-lap history is collected.");
        if (comparisonBaseline is null) warnings.Add($"No valid same-class {comparisonCategory} tyre laps are available.");
        var modelConfidence = delta is null ? 0 : playerHistory.Length >= 3 && historicalCars.Count >= 2 ? .82 : .48;
        return Result("compare_tyre_pace", new Dictionary<string, object?>
        {
            ["player_tyre_type"] = TyrePresentation.Category(s.CurrentTireCompoundType),
            ["comparison_tyre_type"] = comparisonCategory,
            ["player_baseline_lap_seconds"] = playerBaseline,
            ["comparison_baseline_lap_seconds"] = comparisonBaseline,
            ["comparison_pace_delta_seconds_per_lap"] = delta,
            ["comparison_faster_by_seconds_per_lap"] = fasterBy,
            ["comparison_is_faster"] = delta is < 0,
            ["comparison_car_count"] = historicalCars.Count,
            ["uses_multi_lap_history"] = playerHistory.Length >= 3 && opponentHistoryCount > 0
        }, [E("Player tyre pace", playerBaseline, "s"), E("Comparison tyre pace", comparisonBaseline, "s")], s,
        Confidence(s, modelConfidence), warnings);
    }

    private ToolResult TyreSwitchPace(RaceSnapshot s)
    {
        var trackRegime = _tyreTrackRegime;
        var observation = _firstTyreSwitch;
        var playerCategory = TyreCategory(s.CurrentTireCompoundType);
        var playerReferenceLap = !s.OnPitRoad && s.LastLapSeconds is > 30 and < 1200
            ? s.LastLapSeconds
            : (double?)null;
        var delta = observation?.FirstValidLapSeconds is double candidateLap && playerReferenceLap is double playerLap
            ? candidateLap - playerLap
            : (double?)null;
        var comparisonAvailable = observation is not null && playerCategory is not null &&
            observation.ToCategory != playerCategory && delta is not null;
        var warnings = new List<string>();
        if (trackRegime is null)
            warnings.Add("Track wet/dry regime is unknown; tyre-switch monitoring is paused.");
        if (observation is null)
            warnings.Add("No same-class tyre switch matching the current track regime has been observed.");
        else if (observation.FirstValidLapSeconds is null)
            warnings.Add("The first same-class tyre switch was observed; waiting for a valid post-stop lap.");
        if (playerCategory is null)
            warnings.Add("The player's current tyre category is unavailable.");
        else if (observation is not null && observation.ToCategory == playerCategory)
            warnings.Add("The observed tyre matches the player's current tyre; comparison is suppressed.");
        if (playerReferenceLap is null && observation?.FirstValidLapSeconds is not null)
            warnings.Add("The player's current valid reference lap is unavailable.");

        var wetnessName = s.Weather.TrackWetness is TrackWetnessState state && state != TrackWetnessState.Unknown
            ? ToSnakeCase(state.ToString())
            : null;
        var confidence = observation is null ? 0 : observation.FirstValidLapSeconds is null ? .52 : .64;
        if (comparisonAvailable) confidence = .76;
        var status = observation is null
            ? "not_observed"
            : observation.FirstValidLapSeconds is null
                ? "switch_observed_waiting_for_valid_lap"
                : comparisonAvailable ? "comparison_ready" : "valid_lap_observed";
        return Result("observe_tyre_switch_pace", new Dictionary<string, object?>
        {
            ["event_status"] = status,
            ["track_regime"] = trackRegime,
            ["track_wetness"] = wetnessName,
            ["switch_direction"] = observation?.Direction,
            ["first_switch_car_index"] = observation?.CarIndex,
            ["first_switch_car_number"] = observation?.CarNumber,
            ["first_switch_driver_name"] = observation?.DriverName,
            ["first_switch_class_name"] = observation?.ClassName,
            ["first_switch_class_position"] = observation?.ClassPosition,
            ["from_tyre_type"] = TyrePresentation.Category(observation?.FromTyreType),
            ["to_tyre_type"] = TyrePresentation.Category(observation?.ToTyreType),
            ["switch_lap"] = observation?.SwitchLap,
            ["first_valid_lap_number"] = observation?.FirstValidLap,
            ["first_valid_lap_seconds"] = observation?.FirstValidLapSeconds,
            ["player_tyre_type"] = TyrePresentation.Category(s.CurrentTireCompoundType),
            ["player_reference_lap_seconds"] = playerReferenceLap,
            ["same_class"] = observation is not null,
            ["comparison_available"] = comparisonAvailable,
            ["candidate_lap_delta_seconds_per_lap"] = delta,
            ["candidate_faster_by_seconds_per_lap"] = delta is < 0 ? -delta : null
        }, [
            E("First switch lap", observation?.SwitchLap),
            E("First valid switched-tyre lap", observation?.FirstValidLapSeconds, "s"),
            E("Player reference lap", playerReferenceLap, "s"),
            E("Candidate lap delta", delta, "s/lap")
        ], s, Confidence(s, confidence), warnings);
    }

    private static string? TyreCategory(string? compoundType)
    {
        if (string.IsNullOrWhiteSpace(compoundType)) return null;
        var value = compoundType.ToLowerInvariant();
        if (value.Contains("wet") || value.Contains("rain")) return "wet";
        if (value.Contains("all-purpose") || value.Contains("all purpose") || value.Contains("all_weather") || value.Contains("all weather")) return "all_purpose";
        if (value.Contains("dry") || value.Contains("slick") || value.Contains("soft") || value.Contains("medium") || value.Contains("hard") || value.Contains("qualifying")) return "dry";
        return null;
    }

    private void ObserveTyreTrackRegime(RaceSnapshot snapshot)
    {
        var regime = DetermineTrackWetState(snapshot.Weather) switch
        {
            true => "wet",
            false => "dry",
            _ => null
        };
        if (regime is null)
        {
            // Do not carry a previous dry/wet decision through an unknown SDK weather sample.
            _tyreTrackRegime = null;
            _firstTyreSwitch = null;
            return;
        }
        if (_tyreTrackRegime is null)
        {
            _tyreTrackRegime = regime;
            _firstTyreSwitch = null;
            return;
        }
        if (string.Equals(_tyreTrackRegime, regime, StringComparison.Ordinal)) return;
        _tyreTrackRegime = regime;
        _firstTyreSwitch = null;
    }

    private void ObserveOpponentTyreLaps(RaceSnapshot snapshot)
    {
        var playerCategory = TyreCategory(snapshot.CurrentTireCompoundType);
        foreach (var opponent in snapshot.Opponents)
        {
            if (!_opponentTyreStates.TryGetValue(opponent.CarIndex, out var state))
            {
                state = new() { CompoundType = opponent.TireCompoundType, Category = TyreCategory(opponent.TireCompoundType), Lap = opponent.Lap, OnPitRoad = opponent.OnPitRoad };
                _opponentTyreStates[opponent.CarIndex] = state;
                _opponentLapCursor[opponent.CarIndex] = opponent.Lap;
                continue;
            }

            var previousCategory = state.Category;
            var currentCategory = TyreCategory(opponent.TireCompoundType);
            var categoryChanged = (previousCategory is "dry" or "wet") && (currentCategory is "dry" or "wet") &&
                !string.Equals(previousCategory, currentCategory, StringComparison.OrdinalIgnoreCase);
            var observedAtPit = opponent.OnPitRoad || state.OnPitRoad;
            if (categoryChanged && observedAtPit && SameClassKnown(snapshot, opponent) &&
                _tyreTrackRegime == currentCategory && playerCategory != currentCategory && _firstTyreSwitch is null)
            {
                _firstTyreSwitch = new(
                    $"{previousCategory}_to_{currentCategory}", opponent.CarIndex, opponent.CarNumber, opponent.DriverName,
                    opponent.ClassName, opponent.ClassPosition, state.CompoundType, opponent.TireCompoundType,
                    previousCategory!, currentCategory!, opponent.Lap, snapshot.Timestamp, null, null);
            }

            var previousLap = state.Lap;
            var lapAdvanced = opponent.Lap > previousLap;
            if (opponent.Lap < previousLap)
            {
                _opponentLapCursor[opponent.CarIndex] = opponent.Lap;
                state.Lap = opponent.Lap;
            }
            else if (lapAdvanced)
            {
                _opponentLapCursor[opponent.CarIndex] = opponent.Lap;
                state.Lap = opponent.Lap;
            }

            if (lapAdvanced && opponent.LastLapSeconds is double lapTime)
            {
                var completedLap = opponent.Lap - 1;
                var validTime = lapTime is > 30 and < 1200;
                var isObservedOutLap = _firstTyreSwitch is { CarIndex: var carIndex, SwitchLap: var switchLap }
                    && carIndex == opponent.CarIndex && completedLap <= switchLap;
                var valid = !opponent.OnPitRoad && validTime && !isObservedOutLap;
                if (_firstTyreSwitch is { CarIndex: var switchCar, FirstValidLapSeconds: null } first &&
                    switchCar == opponent.CarIndex && completedLap > first.SwitchLap &&
                    TyreCategory(opponent.TireCompoundType) == first.ToCategory && valid)
                {
                    _firstTyreSwitch = first with { FirstValidLap = completedLap, FirstValidLapSeconds = lapTime };
                }
                if (!_opponentTyreHistory.TryGetValue(opponent.CarIndex, out var history))
                {
                    history = new();
                    _opponentTyreHistory[opponent.CarIndex] = history;
                }
                history.Enqueue(new(opponent.CarIndex, completedLap, lapTime,
                    opponent.TireCompoundType, SameClass(snapshot, opponent), valid));
                while (history.Count > OpponentTyreHistoryPerCar) history.Dequeue();
            }

            state.CompoundType = opponent.TireCompoundType;
            state.Category = currentCategory;
            state.OnPitRoad = opponent.OnPitRoad;
        }
    }

    private void ObserveOpponentPitPatterns(RaceSnapshot snapshot)
    {
        var playerClassPosition = snapshot.ClassPosition;
        foreach (var opponent in snapshot.Opponents)
        {
            if (!_opponentPitStates.TryGetValue(opponent.CarIndex, out var state))
            {
                state = new()
                {
                    OnPitRoad = opponent.OnPitRoad,
                    Lap = opponent.Lap,
                    LastPitEntryLap = opponent.OnPitRoad ? opponent.Lap : null
                };
                _opponentPitStates[opponent.CarIndex] = state;
                continue;
            }

            if (!state.OnPitRoad && opponent.OnPitRoad)
            {
                if (state.LastPitEntryLap is int previousEntry && opponent.Lap > previousEntry)
                {
                    state.PitIntervals.Enqueue(opponent.Lap - previousEntry);
                    while (state.PitIntervals.Count > OpponentPitPatternHistoryPerCar) state.PitIntervals.Dequeue();
                }
                state.LastPitEntryLap = opponent.Lap;
                if (SameClassKnown(snapshot, opponent) && IsMonitoredNeighbor(snapshot, opponent, playerClassPosition))
                {
                    var ahead = playerClassPosition is int playerPosition && opponent.ClassPosition > 0 &&
                        opponent.ClassPosition < playerPosition;
                    _lastClassPitEntry = new(opponent.CarIndex, opponent.CarNumber, opponent.DriverName, ahead,
                        opponent.ClassPosition > 0 ? opponent.ClassPosition : null, opponent.Lap, snapshot.Timestamp);
                }
            }

            state.OnPitRoad = opponent.OnPitRoad;
            state.Lap = opponent.Lap;
        }
    }

    private SameClassPitPattern EstimateSameClassPitPattern(RaceSnapshot snapshot)
    {
        var monitored = MonitoredNeighbors(snapshot);
        var fields = new Dictionary<string, object?>
        {
            ["same_class_pit_window_status"] = "not_ready",
            ["same_class_pit_window_confidence"] = 0d,
            ["monitored_same_class_cars"] = monitored.Count,
            ["pit_pattern_candidate_count"] = 0,
            ["pit_pattern_history_count"] = 0,
            ["pit_window_earliest_lap"] = null,
            ["pit_window_likely_lap"] = null,
            ["pit_window_latest_lap"] = null,
            ["pit_entry_observed"] = false,
            ["pit_entry_car_number"] = null,
            ["pit_entry_driver_name"] = null,
            ["pit_entry_class_position"] = null,
            ["pit_entry_lap"] = null,
            ["pit_entry_direction"] = null,
            ["pit_pattern_candidates"] = Array.Empty<string>()
        };
        var warnings = new List<string>();

        if (_lastClassPitEntry is { } entry && entry.Lap == snapshot.Lap &&
            snapshot.Timestamp - entry.ObservedAt <= TimeSpan.FromSeconds(3))
        {
            fields["same_class_pit_window_status"] = "pit_entry_observed";
            fields["same_class_pit_window_confidence"] = .92d;
            fields["pit_entry_observed"] = true;
            fields["pit_entry_car_number"] = entry.CarNumber;
            fields["pit_entry_driver_name"] = entry.DriverName;
            fields["pit_entry_class_position"] = entry.ClassPosition;
            fields["pit_entry_lap"] = entry.Lap;
            fields["pit_entry_direction"] = entry.Ahead ? "ahead" : "behind";
            fields["pit_pattern_candidate_count"] = 1;
            fields["pit_pattern_candidates"] = new[] { entry.CarNumber ?? entry.DriverName ?? $"car {entry.CarIndex}" };
            return new("pit_entry_observed", .92, fields, []);
        }

        var candidates = new List<PitPatternCandidate>();
        foreach (var opponent in monitored)
        {
            if (!_opponentPitStates.TryGetValue(opponent.CarIndex, out var state) ||
                state.LastPitEntryLap is not int lastEntry || state.PitIntervals.Count == 0) continue;
            var interval = (int)Math.Round(Median(state.PitIntervals.Order().Select(value => (double)value).ToArray()));
            if (interval <= 0) continue;
            var predictedLap = lastEntry + interval;
            if (predictedLap - snapshot.Lap is < -1 or > 2) continue;
            candidates.Add(new(opponent, opponent.ClassPosition < (snapshot.ClassPosition ?? int.MaxValue),
                predictedLap, interval, state.PitIntervals.Count));
        }

        fields["pit_pattern_candidate_count"] = candidates.Count;
        fields["pit_pattern_history_count"] = candidates.Sum(candidate => candidate.HistoryCount);
        fields["pit_pattern_candidates"] = candidates
            .Select(candidate => $"{candidate.Opponent.CarNumber ?? candidate.Opponent.DriverName ?? $"car {candidate.Opponent.CarIndex}"} {(candidate.Ahead ? "ahead" : "behind")} lap {candidate.PredictedLap}")
            .ToArray();
        for (var index = 0; index < candidates.Count; index++)
        {
            var candidate = candidates[index];
            var prefix = $"pit_candidate_{index + 1}_";
            fields[$"{prefix}car_number"] = candidate.Opponent.CarNumber;
            fields[$"{prefix}driver_name"] = candidate.Opponent.DriverName;
            fields[$"{prefix}class_position"] = candidate.Opponent.ClassPosition > 0 ? candidate.Opponent.ClassPosition : null;
            fields[$"{prefix}direction"] = candidate.Ahead ? "ahead" : "behind";
            fields[$"{prefix}predicted_lap"] = candidate.PredictedLap;
        }

        if (candidates.Count >= 2)
        {
            var ordered = candidates.Select(candidate => candidate.PredictedLap).Order().ToArray();
            var earliest = ordered[0];
            var latest = ordered[^1];
            var likely = (int)Math.Round(Median(ordered.Select(value => (double)value).ToArray()));
            fields["pit_window_earliest_lap"] = earliest;
            fields["pit_window_likely_lap"] = likely;
            fields["pit_window_latest_lap"] = latest;
            var reliableCount = candidates.Count(candidate => candidate.HistoryCount >= 2);
            if (reliableCount >= 2 && latest - earliest <= 1)
            {
                fields["same_class_pit_window_status"] = "window_approaching";
                fields["same_class_pit_window_confidence"] = .80d;
                return new("window_approaching", .80, fields, ["Pit window is a pattern estimate; iRacing does not expose opponent fuel or service plans."]);
            }
        }

        if (monitored.Count == 0) warnings.Add("No reliable same-class neighboring pit pattern is available.");
        else warnings.Add("Opponent pit timing is not yet predictable; collecting observed pit entries.");
        return new("not_ready", 0, fields, warnings);
    }

    private static IReadOnlyList<OpponentSnapshot> MonitoredNeighbors(RaceSnapshot snapshot)
    {
        if (snapshot.ClassPosition is not int playerPosition || playerPosition <= 0) return [];
        var sameClass = snapshot.Opponents.Where(opponent => SameClassKnown(snapshot, opponent) && opponent.ClassPosition > 0);
        var ahead = sameClass.Where(opponent => opponent.ClassPosition < playerPosition)
            .OrderByDescending(opponent => opponent.ClassPosition).Take(3);
        var behind = sameClass.Where(opponent => opponent.ClassPosition > playerPosition)
            .OrderBy(opponent => opponent.ClassPosition).Take(3);
        return ahead.Concat(behind).ToArray();
    }

    private static bool IsMonitoredNeighbor(RaceSnapshot snapshot, OpponentSnapshot opponent, int? playerClassPosition) =>
        playerClassPosition is int playerPosition && playerPosition > 0 && opponent.ClassPosition > 0 &&
        SameClassKnown(snapshot, opponent) && Math.Abs(opponent.ClassPosition - playerPosition) <= 3;

    private static double Median(IReadOnlyList<double> values) => values.Count % 2 == 1
        ? values[values.Count / 2]
        : (values[values.Count / 2 - 1] + values[values.Count / 2]) / 2;

    private static bool? DetermineTrackWetState(WeatherSnapshot weather) => weather.TrackWetness switch
    {
        TrackWetnessState.Dry or TrackWetnessState.MostlyDry => false,
        >= TrackWetnessState.VeryLightlyWet => true,
        _ => null
    };

    private static bool? IsRainingAtStartFinish(WeatherSnapshot weather) => weather.Precipitation switch
    {
        > 0 => true,
        <= 0 => false,
        _ => null
    };

    // iRacing exposes a normalized current-precipitation signal rather than a
    // forecast probability. These bands are local radio-friendly heuristics.
    private static string? RainIntensity(double? precipitation) => precipitation switch
    {
        null => null,
        <= 0 => "none",
        <= .10 => "light",
        <= .50 => "moderate",
        _ => "heavy"
    };

    private static string? WeatherScenario(bool? raining, bool? wet) => (raining, wet) switch
    {
        (true, true) => "raining_and_track_wet",
        (true, false) => "raining_but_track_still_dry",
        (false, true) => "rain_stopped_but_track_still_wet",
        (false, false) => "not_raining_and_track_dry",
        _ => null
    };

    private static string ToSnakeCase(string value) => string.Concat(value.Select((c, i) =>
        i > 0 && char.IsUpper(c) ? $"_{char.ToLowerInvariant(c)}" : char.ToLowerInvariant(c).ToString()));

    private static ToolResult Repairs(RaceSnapshot s)
    {
        var fresh = s.IsConnected && s.DataAge <= TimeSpan.FromMilliseconds(500);
        var required = fresh ? s.Repairs.RequiredNeeded : null;
        var optional = fresh ? s.Repairs.OptionalNeeded : null;
        // Timers are remaining service time, never a conversion of the Needed flags.
        double? Timer(double? value, bool? needed) => fresh && s.OnPitRoad && needed == true &&
            value is > 0 && double.IsFinite(value.Value) ? value : null;
        var requiredSeconds = Timer(s.Repairs.RemainingSeconds, required);
        var optionalSeconds = Timer(s.Repairs.OptionalRemainingSeconds, optional);
        return Result("get_repairs", new Dictionary<string, object?>
        {
            ["required_needed"] = required, ["optional_needed"] = optional,
            ["required_seconds"] = requiredSeconds, ["optional_seconds"] = optionalSeconds,
            ["remaining_seconds"] = requiredSeconds, ["repair_recommended"] = required
        }, [], s, Confidence(s, required is null && optional is null ? .2 : .9),
            required is null && optional is null ? ["Repair telemetry unavailable."] : []);
    }

    private static ToolResult Identity(RaceSnapshot s) => Result("get_engineer_identity", new Dictionary<string, object?>
    {
        ["role"] = "AI race engineer",
        ["purpose"] = "Provide concise, telemetry-grounded radio guidance without controlling the car or pit settings.",
        ["capabilities"] = new[] { "fuel strategy", "pace targets", "traffic analysis", "positions", "pit windows", "weather", "relative wind", "session corner comparison", "tyre recommendations", "repairs" }
    }, [], s, 1, []);

    private static ToolResult Unknown(RaceSnapshot s) => Result("unknown", new Dictionary<string, object?>(), [], s, 0, ["Question not recognised."]);
    private static bool SameClass(RaceSnapshot snapshot, OpponentSnapshot opponent)
    {
        if (snapshot.PlayerClassId is int playerClass && opponent.ClassId is int opponentClass) return playerClass == opponentClass;
        var playerNameKnown = !string.IsNullOrWhiteSpace(snapshot.PlayerClassName) && !snapshot.PlayerClassName.Equals("Unknown", StringComparison.OrdinalIgnoreCase);
        var opponentNameKnown = !string.IsNullOrWhiteSpace(opponent.ClassName) && !opponent.ClassName.Equals("Unknown", StringComparison.OrdinalIgnoreCase);
        if (playerNameKnown && opponentNameKnown) return snapshot.PlayerClassName.Equals(opponent.ClassName, StringComparison.OrdinalIgnoreCase);
        return !playerNameKnown;
    }
    private static bool SameClassKnown(RaceSnapshot snapshot, OpponentSnapshot opponent)
    {
        if (snapshot.PlayerClassId is int playerClass && opponent.ClassId is int opponentClass)
            return playerClass == opponentClass;
        var playerName = snapshot.PlayerClassName;
        var opponentName = opponent.ClassName;
        return !string.IsNullOrWhiteSpace(playerName) && !string.IsNullOrWhiteSpace(opponentName) &&
            !playerName.Equals("Unknown", StringComparison.OrdinalIgnoreCase) &&
            !opponentName.Equals("Unknown", StringComparison.OrdinalIgnoreCase) &&
            playerName.Equals(opponentName, StringComparison.OrdinalIgnoreCase);
    }
    private static bool PlayerClassKnown(RaceSnapshot snapshot) =>
        snapshot.PlayerClassId is not null ||
        (!string.IsNullOrWhiteSpace(snapshot.PlayerClassName) &&
         !snapshot.PlayerClassName.Equals("Unknown", StringComparison.OrdinalIgnoreCase));
    private List<double> FuelSamples()
    {
        return _intelligence.PlayerPaceSamples.Where(x => x.Valid && x.FuelUsedLiters is > .05 and < 20)
            .Select(x => x.FuelUsedLiters!.Value).ToList();
    }
    private static double? EstimateTankCapacity(RaceSnapshot snapshot)
    {
        var ratio = snapshot.FuelPercent is > 1 and <= 100 ? snapshot.FuelPercent / 100.0 : snapshot.FuelPercent;
        return snapshot.FuelLiters is double currentFuel && ratio is > .02 and <= 1.05
            ? currentFuel / ratio.Value
            : null;
    }
    private static double Ewma(IReadOnlyList<double> values, double alpha) { var x = values[0]; for (var i = 1; i < values.Count; i++) x = alpha * values[i] + (1 - alpha) * x; return x; }
    private static double Confidence(RaceSnapshot s, double model) => Math.Clamp(model * (s.DataAge.TotalMilliseconds > 500 ? .35 : 1) * (s.IsConnected ? 1 : .2), 0, 1);
    private static Evidence E(string n, object? v, string? u = null) => new(n, v switch { null => "unknown", double d => d.ToString("0.###", CultureInfo.InvariantCulture), _ => v.ToString() ?? "unknown" }, u);
    private static ToolResult Result(string name, IReadOnlyDictionary<string, object?> f, IReadOnlyList<Evidence> e, RaceSnapshot s, double c, IReadOnlyList<string> w)
        => new(name, f, e, s.Timestamp, c, w.Concat(s.DataAge.TotalMilliseconds > 500 ? ["Telemetry is stale."] : []).ToArray());

    private static bool HasNearbyTraffic(RaceSnapshot snapshot) => snapshot.Opponents.Any(opponent =>
        !opponent.OnPitRoad && opponent.LapDifference == 0 && opponent.GapSeconds is double gap && Math.Abs(gap) is > .1 and < 1.5);

    public void ResetSession()
    {
        _opponentTyreHistory.Clear();
        _opponentLapCursor.Clear();
        _opponentTyreStates.Clear();
        _opponentPitStates.Clear();
        _lastClassPitEntry = null;
        _observedPositiveFuel = false;
        _lastObservedLap = null;
        _tyreTrackRegime = null;
        _firstTyreSwitch = null;
        _intelligence.Reset(preserveHighFrequency: true);
        _positionIntelligence.Reset();
        _relativeWind.Reset();
        _latestRelativeWind = null;
        _cornerSegments.Reset();
        _sectorTimings.Reset();
    }
}

public sealed class LocalIntentRouter
{
    // A finishing-position forecast is not a fuel-to-finish decision. Keep this
    // distinction even when an upstream semantic hint selected CanFinish.
    public static bool IsFinishingPositionQuestion(string text)
    {
        var q = text.Trim().ToLowerInvariant();
        return System.Text.RegularExpressions.Regex.IsMatch(q,
            @"(?:完[賽赛]|跑完|終點|终点).{0,24}(?:第[幾几]|名次|排名)|(?:第[幾几]名|什[麼么]名次|什[麼么]排名).{0,16}(?:完[賽赛]|跑完|衝線|冲线)|(?:預[計计]|预计|最[終终]).{0,8}(?:完[賽赛])?.{0,4}(?:名次|排名)|\bfinishing\s+position\b|\b(?:where|what\s+(?:position|place))\s+(?:will|can|could|would|do)\s+(?:i|we)\b.{0,40}\bfinish\b|\bfinish\s+(?:in\s+)?(?:what|which)\s+(?:position|place)\b",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    }

    public bool ShouldConsultSemantic(string text, IntentDecision ruleDecision)
    {
        // Only local control commands and context-only driver-action requests bypass E5.
        // An ordinary rule match is a hint, not proof that the intended tool is correct.
        return ruleDecision.Intent is not EngineerIntent.Cancel and not EngineerIntent.Repeat &&
               !IsDriverActionFollowUp(text);
    }

    public static bool IsContextualFollowUp(string text)
    {
        if (QueryToolScope.CurrentTopicQuestion(text) != text.Trim()) return false;
        if (IsDriverActionFollowUp(text)) return true;
        var q = text.Trim().ToLowerInvariant();
        var refersToPriorTarget = Contains(q, " he ", "he ", " him", "him ", "it ", " it", "他", "它", "那台", "那輛", "那辆");
        var asksTargetTrend = Contains(q, "catch", "close", "closing", "gain", "hunt", "reel", "faster", "slower",
            "逼近", "追上", "追到", "摸到", "追近", "趕上", "赶上", "變快", "变快", "變慢", "变慢");
        var namesExplicitTarget = MentionsCarAhead(q) || Contains(q,
            "car behind", "rear car", "behind", "後車", "后车", "後面", "后面");
        // "At this pace, can we catch the car ahead?" is self-contained even though the
        // opening phrase resembles a follow-up. Do not let prior conversation context or
        // the model replace its explicit relative-pace target.
        if (namesExplicitTarget && asksTargetTrend) return false;
        return refersToPriorTarget && (asksTargetTrend || Contains(q, "corner", "turn", "彎", "弯", "賺", "赚", "輸", "输")) || Contains(q, "what should i do", "what do i do", "what now", "and now", "how about now",
            "what about that", "is he faster", "is he quicker", "is he catching", "is he closing",
            "what about him", "then what", "is that okay", "現在怎麼辦", "现在怎么办",
            "我現在該怎麼辦", "我现在该怎么办", "那怎麼辦", "那怎么办", "而家點", "咁點",
            "點算", "怎麼辦", "怎么办", "然後呢", "然后呢", "現在呢", "现在呢",
            "照這樣", "照这样", "照這個", "照这个", "按這樣", "按这样", "按這個", "按这个",
            "要是繼續", "要是继续", "如果繼續", "如果继续",
            "那我要不要", "那我應不應該", "那我应不应该", "那大概", "那十二名", "那第十二名");
    }

    public static bool IsDriverActionFollowUp(string text) =>
        System.Text.RegularExpressions.Regex.IsMatch(text.Trim(),
            @"^(?:(?:那|那么|那麼|现在|現在)\s*)?(?:我|我们|我們)\s*(?:现在|現在)?\s*(?:能|可以|该|該|应该|應該)\s*(?:做什么|做什麼|怎么做|怎麼做)[?？。.!！\s]*$|^(?:so\s+|then\s+)?what\s+(?:can|should|could)\s+(?:i|we)\s+do(?:\s+now)?[?？.!\s]*$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    public IntentDecision ResolveSemantic(string text, IntentDecision ruleDecision, IntentDecision? semanticDecision)
    {
        if (IsDriverActionFollowUp(text)) return new(EngineerIntent.Unknown, null, .1, "context-required");
        if (!ShouldConsultSemantic(text, ruleDecision)) return ruleDecision;
        if (semanticDecision is null)
            return IsSoftRuleMatch(text, ruleDecision.Intent)
                ? new(EngineerIntent.Unknown, null, ruleDecision.Confidence, "local-rule-soft")
                : ruleDecision;
        return semanticDecision.Source.StartsWith("local-semantic", StringComparison.OrdinalIgnoreCase)
            ? semanticDecision
            : ruleDecision;
    }

    public IntentDecision ResolveSemanticCandidates(
        string text,
        IntentDecision ruleDecision,
        IReadOnlyList<SemanticIntentCandidate> candidates,
        bool accepted)
    {
        if (IsDriverActionFollowUp(text)) return new(EngineerIntent.Unknown, null, .1, "context-required");
        if (!ShouldConsultSemantic(text, ruleDecision))
            return ruleDecision;
        var ranked = candidates
            .Where(candidate => candidate.Intent != EngineerIntent.Unknown &&
                                double.IsFinite(candidate.Score) && candidate.Score is >= -1 and <= 1)
            .OrderByDescending(candidate => candidate.Score)
            .Take(3)
            .ToArray();
        if (ranked.Length < 2)
            return new(EngineerIntent.Unknown, null, 0, "local-semantic-unavailable") { SemanticCandidates = ranked };
        var margin = ranked.Length > 1 ? ranked[0].Score - ranked[1].Score : 1;
        var requiredMargin = ranked[0].Intent is EngineerIntent.BoxNow or
            EngineerIntent.CanFinish or EngineerIntent.CanStayOut or EngineerIntent.ShouldPit
            ? .04
            : .03;
        if (!accepted || ranked[0].Score < .80 || margin < requiredMargin)
            return new(EngineerIntent.Unknown, null, ranked[0].Score, "local-semantic-ambiguous") { SemanticCandidates = ranked };
        return new(ranked[0].Intent, ranked[0].Intent is EngineerIntent.PaceTarget or EngineerIntent.LapDelta
            ? ruleDecision.PaceMode : null, ranked[0].Score, "local-semantic")
        { SemanticCandidates = ranked, RequestedCornerNumber = ruleDecision.RequestedCornerNumber };
    }

    private static bool IsSoftRuleMatch(string text, EngineerIntent intent)
    {
        var q = text.Trim().ToLowerInvariant();
        return intent switch
        {
            EngineerIntent.FuelStatus => Contains(q, "一圈", "外面", "留在外面", "賴在", "赖在", "stay out", "remain out", "extend"),
            EngineerIntent.Weather => Contains(q, "合適", "合适", "該換", "该换", "要換", "要换", "繼續用", "继续用", "套胎"),
            EngineerIntent.CarAhead => Contains(q, "越跑越遠", "越跑越远", "摸到", "追到", "追得上", "機會", "机会"),
            EngineerIntent.CarBehind => Contains(q, "貼上", "贴上", "追上來", "追上来", "逼上來", "逼上来"),
            _ => false
        };
    }

    public IntentDecision Detect(string text)
    {
        var q = text.Trim().ToLowerInvariant();
        PaceMode? mode = Contains(q, "push", "推", "攻") ? PaceMode.Push : Contains(q, "save", "慳", "省油") ? PaceMode.Save : PaceMode.Race;
        if (IsFinishingPositionQuestion(q)) return new(EngineerIntent.Unknown, null, 0, "unsupported-finishing-position");
        if (VehicleSettingsReader.IsBrakeBiasQuestion(q)) return D(EngineerIntent.BrakeBias, mode);
        if (VehicleSettingsReader.IsRearWingQuestion(q)) return D(EngineerIntent.RearWing, mode);
        if (TopSpeedQuery.IsQuestion(q)) return D(EngineerIntent.TopSpeed, mode);
        if (IncidentQuery.IsQuestion(q)) return D(EngineerIntent.IncidentStatus, mode);
        if (Contains(q, "賽後", "赛后", "總結這場", "总结这场", "总结比赛", "總結比賽", "race debrief", "session debrief", "post race", "post-race"))
            return D(EngineerIntent.SessionDebrief, mode);
        if (Contains(q, "個人趨勢", "个人趋势", "計時段趨勢", "计时段趋势", "我在哪段變慢", "我在哪段变慢", "我哪段變慢", "我哪段变慢", "我最近哪段", "personal trend", "my sector trend", "where am i losing time"))
            return D(EngineerIntent.PersonalSectorTrend, mode);
        var asksDecision = Contains(q, "should i", "should we", "can i", "can we", "will i", "will we",
            "is it worth", "would it be better", "what happens if", "應唔應該", "应不应该", "應該", "应该",
            "可唔可以", "可不可以", "能不能", "可以嗎", "可以吗");
        var asksFuelQuantity = Contains(q, "how much", "what fuel number", "多少", "幾多", "几多");
        var mentionsFuel = Contains(q, "fuel", "tank", "油", "油箱");
        var mentionsRefuelActionOrStop = Contains(q,
            "add", "put in", "putting in", "refuel", "next stop", "at the next stop", "when i box", "when we box",
            "加", "補", "补", "灌", "入油", "停站", "進去那趟", "进去那趟", "油槍", "油枪");
        var asksRefuelAmount = Contains(q, "how much fuel to add", "how much fuel should i add", "how much fuel should we add",
            "how much should i refuel", "how much should we refuel", "refuel amount", "fuel to add",
            "加多少油", "加多少升油", "加多少公升油", "加幾多油", "加几多油", "補多少油", "补多少油",
            "補幾多油", "补几多油", "入幾多公升", "入几多公升", "要入幾多", "要入几多") ||
            asksFuelQuantity && mentionsFuel && mentionsRefuelActionOrStop;
        if (asksRefuelAmount)
            return D(EngineerIntent.RefuelAmount, mode);
        if (Contains(q, "排位賽嗎", "排位赛吗", "練習賽嗎", "练习赛吗", "正賽嗎", "正赛吗", "are we qualifying", "session type",
            "我們車隊目前的圈數", "我们车队目前的圈数", "我們現在第幾圈", "我们现在第几圈", "what lap are we on"))
            return D(EngineerIntent.SessionStatus, mode);
        if (Contains(q, "離比賽結束還有多少圈", "离比赛结束还有多少圈", "比賽還剩多少圈", "比赛还剩多少圈",
            "還剩多少圈", "还剩多少圈", "剩餘圈", "剩余圈", "laps remaining", "remaining laps",
            "how many laps remain", "how many laps left"))
            return D(EngineerIntent.SessionRemaining, mode);
        if (Contains(q, "stint 跑了多少圈", "stint跑了多少圈", "steam 跑了多少圈", "steam跑了多少圈",
            "這個 stint", "这个 stint", "current stint", "stint lap", "laps in this stint"))
            return D(EngineerIntent.StintStatus, mode);
        if (Contains(q, "stay out", "one more lap", "多跑一圈", "多留一圈", "再跑一圈", "再留一圈"))
            return D(EngineerIntent.CanStayOut, mode);
        if (Contains(q, "defend", "protect", "cover", "防守", "守住", "守位", "守一下"))
            return D(EngineerIntent.RelativePaceBehind, mode);
        if ((asksDecision || Contains(q, "pit now", "box now", "現在進站", "现在进站", "今圈進站", "今圈进站")) &&
            Contains(q, "pit", "box", "進站", "进站", "入站"))
            return D(EngineerIntent.ShouldPit, mode);
        if ((mentionsFuel || Contains(q, "without refueling", "without refuelling", "without another fuel stop", "不加油", "不補油", "不补油")) &&
            Contains(q, "finish", "to the end", "完賽", "完赛", "跑完"))
            return D(EngineerIntent.CanFinish, mode);
        var asksRelativePace = Contains(q, "catch", "catching", "closing", "gaining", "faster", "quicker", "slower", "reel", "hunt",
            "追上", "追得上", "追到", "摸到", "趕上", "赶上", "追近", "逼近", "比較快", "比我快",
            "越跑越遠", "越跑越远", "貼上", "贴上", "追上來", "追上来");
        var asksWhere = Contains(q, "corner", "turn", "where", "彎", "弯", "哪");
        if (asksRelativePace && !asksWhere && Contains(q, "後車", "后车", "後面", "后面", "behind", "rear car"))
            return D(EngineerIntent.RelativePaceBehind, mode);
        if (asksRelativePace && !asksWhere && MentionsCarAhead(q))
            return D(EngineerIntent.RelativePaceAhead, mode);
        if (Contains(q, "流量检测", "流量檢測"))
            return D(EngineerIntent.FuelStatus, mode);
        var asksEngineOil = Contains(q, "oil pressure", "oil temperature", "oil temp");
        if (Contains(q, "油", "fuel") || ContainsWord(q, "oil") && !asksEngineOil)
            return D(EngineerIntent.FuelStatus, mode);
        if (Contains(q, "風向", "风向", "逆風", "逆风", "順風", "顺风", "側風", "侧风", "橫風", "横风",
                "headwind", "tailwind", "crosswind") || ContainsWord(q, "wind"))
            return D(EngineerIntent.Wind, mode);
        var mentionsCorner = Contains(q, "corner", "turn", "彎", "弯");
        var asksCornerComparison = mentionsCorner && Contains(q,
            "快", "慢", "優勢", "优势", "損失", "损失", "時間差", "时间差",
            "faster", "slower", "advantage", "gain", "gaining", "lose", "losing", "loss");
        if (asksCornerComparison)
            return D(Contains(q, "後車", "后车", "後面", "后面", "behind", "rear car")
                ? EngineerIntent.CornersBehind
                : EngineerIntent.CornersAhead, mode) with { RequestedCornerNumber = RequestedCornerNumber(q) };
        if (ClassFieldQueryService.TryGetPairGapClassPositions(q, out _) ||
            Contains(q, "第一名", "第1名", "第一的", "p 一", "p一", "頭車", "头车", "領先車", "领先车", "leader", "fastest", "最快", "所有車", "所有车", "全部車", "全部车", "all cars") ||
            System.Text.RegularExpressions.Regex.IsMatch(q, @"第\s*\d+\s*名", System.Text.RegularExpressions.RegexOptions.CultureInvariant) ||
            System.Text.RegularExpressions.Regex.IsMatch(q, @"第?\s*[一二兩两三四五六七八九十百]+\s*名", System.Text.RegularExpressions.RegexOptions.CultureInvariant) ||
            System.Text.RegularExpressions.Regex.IsMatch(q, @"(?<![a-z0-9])p\s*\d{1,3}(?!\d)", System.Text.RegularExpressions.RegexOptions.CultureInvariant))
            return D(EngineerIntent.ClassFieldQuery, mode);
        var explicitlyWeather = Contains(q, "天氣", "天气", "下雨", "雨勢", "雨势", "weather", "rain", "raining", "wetness");
        var explicitlyTyres = Contains(q, "輪胎", "轮胎", "雨胎", "乾胎", "干胎", "套胎", "tyre", "tire", "slick", "wets", "drys");
        if (explicitlyWeather && !explicitlyTyres)
            return D(EngineerIntent.Weather, mode);
        if (Contains(q, "現在什麼情況", "现在什么情况", "目前什麼情況", "目前什么情况", "現在情況", "现在情况",
            "目前狀況", "目前状况", "戰況", "战况", "current situation", "status report", "race report",
            "what's happening", "whats happening", "how are we looking", "how are things"))
            return D(EngineerIntent.SituationReport, mode);
        if (MentionsCarAhead(q))
            return D(EngineerIntent.CarAhead, mode);
        if (Contains(q, "後車", "后车", "後面", "后面", "behind", "威脅", "威胁")) return D(EngineerIntent.CarBehind, mode);
        if (Contains(q, "位置", "名次", "position")) return D(EngineerIntent.ClassPosition, mode);
        if (Contains(q, "入站", "進站", "pit window", "pitting", "box") || ContainsWord(q, "pit") ||
            Contains(q, "什麼時候進去", "什么时候进去", "啥時候進去", "啥时候进去", "何時進去", "何时进去", "幾時進去", "几时进去"))
            return D(Contains(q, "現在", "今圈", "this lap", "now") ? EngineerIntent.BoxNow : EngineerIntent.PitWindow, mode);
        var asksTyre = Contains(q, "輪胎", "轮胎", "雨胎", "乾胎", "干胎", "套胎", "tyre", "tire", "compound", "slick", "wets", "drys");
        var asksTyreSwitch = asksTyre && Contains(q, "第一台", "第一個", "最先", "誰先", "谁先", "first", "earliest", "switch", "switched", "換上", "换上", "換胎", "换胎", "換乾", "换干", "換濕", "换湿");
        if (System.Text.RegularExpressions.Regex.IsMatch(q, "第一[個台].{0,4}換.{0,2}(乾|濕|干|湿)?胎", System.Text.RegularExpressions.RegexOptions.CultureInvariant) &&
            Contains(q, "圈速", "pace", "lap", "快多少", "faster", "fast", "slow"))
            return D(EngineerIntent.TyreSwitchPace, mode);
        if (asksTyreSwitch && Contains(q, "圈速", "pace", "lap", "快多少", "faster", "fast", "slow")) return D(EngineerIntent.TyreSwitchPace, mode);
        if (asksTyre && Contains(q, "圈速", "pace", "lap time", "快多少", "慢多少", "faster", "slower", "compare")) return D(EngineerIntent.TyrePaceComparison, mode);
        if (asksTyre) return D(EngineerIntent.TyreRecommendation, mode);
        if (Contains(q, "天氣", "天气", "濕", "湿", "雨", "weather", "wet", "rain", "氣溫", "气温",
                "track temperature", "track temp", "trap temperature", "trap temp", "下一道情況", "下一道情况",
                "賽道狀態", "赛道状态", "賽道狀況", "赛道状况", "賽道情況", "赛道情况",
                "track condition", "track status"))
            return D(EngineerIntent.Weather, mode);
        if (Contains(q, "維修", "维修", "損壞", "损坏", "損傷", "损伤", "damage", "repair")) return D(EngineerIntent.Damage, mode);
        if (Contains(q, "圈速", "pace", "target", "delta", "快多少", "慢多少")) return D(EngineerIntent.PaceTarget, mode);
        if (Contains(q, "who are you", "what are you", "what can you do", "your capabilities", "你是誰", "你是谁", "你能做", "可以做甚麼", "可以做什么")) return D(EngineerIntent.EngineerIdentity, null);
        if (Contains(q, "重複", "再說", "repeat")) return D(EngineerIntent.Repeat, mode);
        if (Contains(q, "取消", "cancel")) return D(EngineerIntent.Cancel, mode);
        return new(EngineerIntent.Unknown, null, .1, "local-rules");
    }
    private static bool Contains(string q, params string[] words) => words.Any(q.Contains);
    private static bool MentionsCarAhead(string q) =>
        Contains(q, "前面", "ahead", "front car", "car in front", "front gap") ||
        System.Text.RegularExpressions.Regex.IsMatch(
            q,
            @"(?<!目)(?<!當)(?<!当)前[車车]",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    private static bool ContainsWord(string q, string word) =>
        System.Text.RegularExpressions.Regex.IsMatch(
            q,
            $@"\b{System.Text.RegularExpressions.Regex.Escape(word)}\b",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static int? RequestedCornerNumber(string text)
    {
        var match = System.Text.RegularExpressions.Regex.Match(text,
            @"(?:\b(?:turn|t)\s*(?<arabic>\d{1,3})\b)|(?:第?\s*(?<corner>\d{1,3}|[零〇一二兩两三四五六七八九十百]{1,4})\s*(?:号|號|個|个)?\s*[彎弯])",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        if (!match.Success) return null;
        var value = match.Groups["arabic"].Success ? match.Groups["arabic"].Value : match.Groups["corner"].Value;
        if (int.TryParse(value, out var arabic)) return arabic is > 0 and <= 200 ? arabic : null;
        var chinese = ParseChineseNumber(value);
        return chinese is > 0 and <= 200 ? chinese : null;
    }

    private static int? ParseChineseNumber(string value)
    {
        static int Digit(char c) => c switch
        {
            '零' or '〇' => 0, '一' => 1, '二' or '兩' or '两' => 2, '三' => 3, '四' => 4,
            '五' => 5, '六' => 6, '七' => 7, '八' => 8, '九' => 9, _ => -1
        };
        if (value == "百") return 100;
        var total = 0;
        var hundred = value.IndexOf('百');
        if (hundred >= 0)
        {
            var multiplier = hundred == 0 ? 1 : Digit(value[hundred - 1]);
            if (multiplier < 1) return null;
            total = multiplier * 100;
            value = value[(hundred + 1)..];
        }
        var ten = value.IndexOf('十');
        if (ten >= 0)
        {
            var multiplier = ten == 0 ? 1 : Digit(value[ten - 1]);
            if (multiplier < 1) return null;
            total += multiplier * 10;
            value = value[(ten + 1)..];
        }
        if (value.Length > 0)
        {
            var digit = Digit(value[^1]);
            if (digit < 0) return null;
            total += digit;
        }
        return total;
    }

    private static IntentDecision D(EngineerIntent i, PaceMode? m) => new(i, m, .92, "local-rules");
}
