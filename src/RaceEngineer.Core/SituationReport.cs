using System.Globalization;

namespace RaceEngineer.Core;

public sealed record SituationReportItem(
    string EventType,
    string Category,
    double Score,
    double Confidence,
    double Metric,
    string Message,
    IReadOnlyDictionary<string, object?> Facts,
    double ChangeThreshold = 0);

public sealed record SituationReport(
    string Answer,
    string RacePhase,
    IReadOnlyList<SituationReportItem> SelectedItems,
    IReadOnlyList<SituationReportItem> RankedCandidates,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Builds a driver-requested situation report without STT or a language model.
/// Every candidate is derived from a local ToolResult or an iRacing session flag.
/// </summary>
public sealed class SituationReportEngine
{
    private static readonly TimeSpan AutomaticReportCooldown = TimeSpan.FromSeconds(60);
    private readonly StrategyEngine _strategy;
    private readonly Func<DateTimeOffset> _clock;
    private readonly AdjacentTrafficTracker _adjacentTraffic = new();
    private readonly Dictionary<int, DateTimeOffset> _rearDistantSince = new();
    private readonly Dictionary<string, ReportHistory> _reported = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ReportHistory> _automaticReported = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, ReportHistory> _activeReported;
    private int? _lastWeatherState;
    private DateTimeOffset? _lastAutomaticReportAt;
    private int? _lastAutomaticObservedLap;
    private int? _pendingAutomaticCornerLap;
    private int? _stablePlayerClassPosition;
    private int? _pendingPlayerClassPosition;
    private DateTimeOffset? _pendingPlayerClassPositionSince;
    private double? _rearThreshold;
    private DateTimeOffset _reminderUntil;
    private bool _armed;

    public void RemindOnRearGap(double seconds)
    {
        if (seconds is < .1 or > 15 || !double.IsFinite(seconds)) throw new ArgumentOutOfRangeException(nameof(seconds));
        _rearThreshold = seconds;
        _reminderUntil = _clock().AddMinutes(30);
        _armed = true;
    }

    public SituationReportEngine(StrategyEngine strategy, Func<DateTimeOffset>? clock = null)
    {
        _strategy = strategy;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _activeReported = _reported;
    }

    public SituationReport Build(RaceSnapshot snapshot, string language = "en") => BuildCore(snapshot, language, automatic: false);

    /// <summary>
    /// Builds a conservative automatic report candidate. Race sessions include critical fuel,
    /// pit, traffic, weather, tyre and position events; qualifying is limited to weather/tyres,
    /// while non-competitive sessions remain silent. Selection is calculated locally before wording.
    /// </summary>
    public SituationReport BuildAutomatic(RaceSnapshot snapshot, string language = "en") => BuildCore(snapshot, language, automatic: true);

    public void ResetSession()
    {
        _rearThreshold = null;
        _reported.Clear();
        _adjacentTraffic.Reset();
        _rearDistantSince.Clear();
        _automaticReported.Clear();
        _activeReported = _reported;
        _lastWeatherState = null;
        _lastAutomaticReportAt = null;
        _lastAutomaticObservedLap = null;
        _pendingAutomaticCornerLap = null;
        _stablePlayerClassPosition = null;
        _pendingPlayerClassPosition = null;
        _pendingPlayerClassPositionSince = null;
    }

    private SituationReport BuildCore(RaceSnapshot snapshot, string language, bool automatic)
    {
        var previousHistory = _activeReported;
        _activeReported = automatic ? _automaticReported : _reported;
        try { return BuildCoreWithHistory(snapshot, language, automatic); }
        finally { _activeReported = previousHistory; }
    }

    private SituationReport BuildCoreWithHistory(RaceSnapshot snapshot, string language, bool automatic)
    {
        var english = language.StartsWith("en", StringComparison.OrdinalIgnoreCase);
        if (automatic && (!snapshot.IsConnected || snapshot.DataAge.TotalMilliseconds > 500)) _adjacentTraffic.Pause();
        if (!snapshot.IsConnected)
            return Empty(english ? "Telemetry is not connected." : "遙測尚未連接。", "unavailable", "Telemetry is disconnected.");
        if (snapshot.DataAge.TotalMilliseconds > 500)
            return Empty(english ? "Telemetry is stale. No live situation report available." : "遙測資料已過期，暫時無法提供即時戰況報告。",
                "stale", "Telemetry is older than 500 ms; precise live advice was suppressed.");

        var intents = new[]
        {
            Decision(EngineerIntent.FuelStatus), Decision(EngineerIntent.PaceTarget, PaceMode.Race),
            Decision(EngineerIntent.CarAhead), Decision(EngineerIntent.CarBehind),
            Decision(EngineerIntent.CornersAhead), Decision(EngineerIntent.CornersBehind),
            Decision(EngineerIntent.PitWindow), Decision(EngineerIntent.Weather),
            Decision(EngineerIntent.TyrePaceComparison), Decision(EngineerIntent.TyreSwitchPace), Decision(EngineerIntent.Repairs)
        };
        var tools = _strategy.ExecuteMany(intents, snapshot);
        var positionIntelligence = _strategy.AnalyzeRacePosition(snapshot);
        var phase = DeterminePhase(snapshot, tools[EngineerIntent.PitWindow], tools[EngineerIntent.Weather]);
        var currentWeatherState = WeatherState(tools[EngineerIntent.Weather]);
        if (automatic && snapshot.Lap > 0)
        {
            if (_lastAutomaticObservedLap is null || snapshot.Lap < _lastAutomaticObservedLap)
                _lastAutomaticObservedLap = snapshot.Lap;
            else if (snapshot.Lap > _lastAutomaticObservedLap)
            {
                _lastAutomaticObservedLap = snapshot.Lap;
                if (!snapshot.OnPitRoad) _pendingAutomaticCornerLap = snapshot.Lap;
            }
        }
        var includeAutomaticCorner = automatic && _pendingAutomaticCornerLap == snapshot.Lap && !snapshot.OnPitRoad;
        var playerPositionChange = PrepareAutomaticPlayerPositionChange(snapshot, automatic);
        var sectorBehind = automatic ? _strategy.CompareLatestSectorBehind(snapshot) : null;
        if (automatic)
        {
            _adjacentTraffic.Observe(snapshot, tools[EngineerIntent.CarAhead], tools[EngineerIntent.CarBehind]);
            ResetSectorPressureEpisodeIfDissipated(tools[EngineerIntent.CarBehind], snapshot.Timestamp);
            if (sectorBehind?.Opponent is { } rear &&
                (!_adjacentTraffic.RearComparisonReady(rear.CarIndex, sectorBehind.CompletedAt, sectorBehind.OpponentSeconds) ||
                 Number(tools[EngineerIntent.CarBehind], "car_index") != rear.CarIndex))
                sectorBehind = null;
        }
        var pool = BuildCandidates(snapshot, tools, positionIntelligence, phase, english, _lastWeatherState,
                includeAutomaticCorner, playerPositionChange, sectorBehind).ToList();
        if (automatic && _rearThreshold is double limit && _clock() < _reminderUntil && !snapshot.OnPitRoad &&
            RaceScope.Adjacent(snapshot, false) is { GapSeconds: double signed, LapDifference: 0 } rearCar)
        {
            var gap = Math.Abs(signed);
            if (gap >= limit + .5) _armed = true;
            if (_armed && gap <= limit)
                pool.Add(new("scheduled_rear_gap","traffic",81,1,gap,
                    english ? $"Car behind, {gap:0.0} seconds." : $"後車相距 {gap:0.0} 秒。",
                    new Dictionary<string,object?> { ["gap_seconds"]=gap, ["opponent"]=rearCar.CarIndex }));
        }
        var candidates = pool
            .OrderByDescending(item => item.Score)
            .ToArray();
        if (currentWeatherState is not null) _lastWeatherState = currentWeatherState;

        var selected = automatic ? SelectAutomatic(candidates, phase, snapshot) : Select(candidates);
        if (selected.Count == 0)
        {
            if (automatic)
                return new(english ? "Situation stable." : "目前戰況穩定。", phase, [], candidates, []);
            var paceTool = tools[EngineerIntent.PaceTarget];
            var pace = !snapshot.OnPitRoad && paceTool.Confidence >= .55
                ? Number(paceTool, "target_lap_seconds")
                : null;
            var answer = pace is double seconds
                ? english ? $"Situation stable. Maintain target pace {Lap(seconds)}." : $"目前戰況穩定，維持目標圈速 {Lap(seconds)}。"
                : candidates.Length > 0
                    ? english ? "No high-confidence change to report. Continue the current plan."
                        : "目前沒有高可信度的戰況變化，繼續執行現有計劃。"
                : english ? "Situation stable. Continue the current plan." : "目前戰況穩定，繼續執行現有計劃。";
            return new(answer, phase, [], candidates, []);
        }

        var now = _clock();
        foreach (var item in selected)
        {
            var historyKey = automatic ? AutomaticHistoryKey(item) : item.EventType;
            _activeReported[historyKey] = new(now, item.Metric, AutomaticStateKey(item));
        }
        if (automatic)
        {
            _lastAutomaticReportAt = now;
            if (selected.Any(item => item.EventType == "scheduled_rear_gap")) _armed = false;
            if (selected.Any(item => item.EventType == "adjacent_ahead_changed")) _adjacentTraffic.Acknowledge(true);
            if (selected.Any(item => item.EventType is "adjacent_behind_changed" or "sector_loss_behind" or "rear_pressure"))
                _adjacentTraffic.Acknowledge(false);
            if (selected.Any(item => item.EventType is "corner_loss_ahead" or "corner_loss_behind"))
                _pendingAutomaticCornerLap = null;
            if (selected.Any(item => item.EventType == "player_position_change") &&
                _pendingPlayerClassPosition is int confirmedPosition)
            {
                _stablePlayerClassPosition = confirmedPosition;
                _pendingPlayerClassPosition = null;
                _pendingPlayerClassPositionSince = null;
            }
        }
        return new(string.Join(" ", selected.Select(item => item.Message)), phase, selected, candidates, []);
    }

    private IEnumerable<SituationReportItem> BuildCandidates(
        RaceSnapshot snapshot,
        IReadOnlyDictionary<EngineerIntent, ToolResult> tools,
        RacePositionIntelligence positionIntelligence,
        string phase,
        bool english,
        int? previousWeatherState,
        bool includeAutomaticCorner,
        (int Previous, int Current)? playerPositionChange,
        SectorTimingComparison? sectorBehind)
    {
        var candidates = new List<SituationReportItem>();
        candidates.AddRange(_strategy.TrackLimitCandidates(snapshot, english));
        candidates.AddRange(_strategy.CornerAbsCandidates(snapshot, english));
        candidates.AddRange(_strategy.ForwardHazardCandidates(snapshot, english));
        candidates.AddRange(_strategy.WetCornerRiskCandidates(snapshot, english));
        if (IncidentWarnings.Build(snapshot, english) is { } incidentWarning) candidates.Add(incidentWarning);

        if (playerPositionChange is { } positionChange)
        {
            var places = Math.Abs(positionChange.Current - positionChange.Previous);
            var gained = positionChange.Current < positionChange.Previous;
            Add(candidates, "player_position_change", "traffic", 60, .92,
                Math.Clamp(places / 4d, .5, 1), .65, positionChange.Current, 1, phase,
                english
                    ? gained
                        ? $"Good progress — we're up {places} place{(places == 1 ? "" : "s")} to P{positionChange.Current} in class."
                        : $"We've dropped {places} place{(places == 1 ? "" : "s")} and are now P{positionChange.Current} in class."
                    : gained
                        ? $"進展不錯，我們上升 {places} 位，目前組別 P{positionChange.Current}。"
                        : $"我們下降 {places} 位，目前組別 P{positionChange.Current}。",
                Facts(("previous_class_position", positionChange.Previous),
                    ("class_position", positionChange.Current), ("positions_changed", places),
                    ("position_change_direction", gained ? "gained" : "lost")));
        }
        var repairs = tools[EngineerIntent.Repairs];
        if (Boolean(repairs, "required_needed") == true)
            Add(candidates, "required_repairs", "repairs", 88, repairs.Confidence, 1, 1, 1, 0, phase,
                LocalTemplateAiProvider.Format(repairs, english ? "en" : "zh-HK"),
                Facts(("required_needed", true), ("required_seconds", Number(repairs, "required_seconds"))));

        var fullCourseYellow = RaceSessionFlagRules.IsFullCourseCaution(snapshot.SessionFlags);
        var localYellow = !fullCourseYellow && RaceSessionFlagRules.IsYellowOrCaution(snapshot.SessionFlags);
        if (fullCourseYellow)
            Add(candidates, "full_course_yellow", "flags", 86, 1, 1, 1, 1, 0, phase,
                english ? "Full-course caution. Hold position and review the pit window." : "全場黃旗，保持位置並重新檢查進站窗口。",
                Facts(("flag_state", "full_course_caution"), ("action", "hold_position_and_review_pit_window")));
        else if (localYellow)
            Add(candidates, "local_yellow", "flags", 72, 1, .8, .9, 1, 0, phase,
                english ? "Local yellow. Reduce risk through the affected sector." : "局部黃旗，通過事故區域時降低風險。",
                Facts(("flag_state", "local_yellow"), ("action", "reduce_risk")));

        var fuel = tools[EngineerIntent.FuelStatus];
        var fuelLaps = Number(fuel, "laps_remaining_conservative");
        if (fuelLaps is double range && double.IsFinite(range) && range >= 0)
        {
            if (range <= 1.5)
                Add(candidates, "fuel_critical", "fuel", 88, fuel.Confidence, 1, 1, range, .3, phase,
                    english ? "Fuel is critical. Box this lap."
                        : "燃油已到临界，建议本圈进站。",
                    Facts(("fuel_status", "critical"), ("action", "box_this_lap")));
            else if (snapshot.LapsRemaining is > 0 and <= 5 && range + .15 < snapshot.LapsRemaining)
            {
                var shortfall = snapshot.LapsRemaining.Value - range;
                Add(candidates, "fuel_shortfall", "fuel", 90, fuel.Confidence, 1, 1, shortfall, .25, phase,
                    english ? $"Fuel is short by about {shortfall:0.0} laps. Save fuel or box."
                        : $"燃油預計不足約 {shortfall:0.0} 圈，需要節油或進站。",
                    Facts(("fuel_shortfall_laps", shortfall), ("action", "save_fuel_or_box")));
            }
        }

        var pit = tools[EngineerIntent.PitWindow];
        var latestLap = Number(pit, "latest_lap");
        // Both notices derive from the player's fuel range. Do not say "prepare"
        // after an immediate stop instruction, or repeat a fuel-shortfall report.
        var fuelActionSelected = candidates.Any(item => item.EventType is "fuel_critical" or "fuel_shortfall");
        if (!fuelActionSelected && fuelLaps is >= 0 && double.IsFinite(fuelLaps.Value) &&
            latestLap is double latest && latest - snapshot.Lap <= 3 && latest >= snapshot.Lap)
        {
            var lapsUntil = latest - snapshot.Lap;
            Add(candidates, "pit_window_closing", "pit", 68, pit.Confidence, Math.Clamp((3 - lapsUntil) / 3, 0, 1), 1,
                latest, 1, phase, english ? $"Based on fuel range, plan to pit by lap {latest:0}. Prepare for the stop."
                    : $"按剩餘燃油估算，預計最遲第 {latest:0} 圈進站，準備停站。",
                Facts(("latest_lap", latest), ("timing_basis", "estimated_fuel_range"),
                    ("action", "prepare_to_box")));
        }

        var peerPitStatus = Text(pit, "same_class_pit_window_status");
        var peerPitConfidence = Number(pit, "same_class_pit_window_confidence") ?? 0;
        var peerPitEarliest = Number(pit, "pit_window_earliest_lap");
        var peerPitLikely = Number(pit, "pit_window_likely_lap");
        var peerPitLatest = Number(pit, "pit_window_latest_lap");
        var peerPitEntryNumber = Text(pit, "pit_entry_car_number");
        var peerPitEntryDriver = Text(pit, "pit_entry_driver_name");
        var peerPitEntryCar = peerPitEntryNumber ?? peerPitEntryDriver;
        var peerPitEntryPosition = Number(pit, "pit_entry_class_position");
        var peerPitEntryLap = Number(pit, "pit_entry_lap");
        var peerPitDirection = Text(pit, "pit_entry_direction");
        if (peerPitStatus == "pit_entry_observed" && peerPitEntryCar is not null && peerPitEntryLap is double entryLap)
        {
            var entryIdentity = peerPitEntryNumber is not null
                ? english ? $"Car #{peerPitEntryNumber}" : $"{peerPitEntryNumber} 號車"
                : peerPitEntryDriver;
            if (peerPitEntryPosition is double entryPosition)
                entryIdentity += english
                    ? $" (P{entryPosition:0} {peerPitDirection ?? "nearby"})"
                    : $"（同組別第 {entryPosition:0} 位，位於{(peerPitDirection == "ahead" ? "前方" : "後方")}）";
            Add(candidates, "same_class_pit_window", "pit", 88, peerPitConfidence, 1, 1, entryLap, .5, phase,
                english
                    ? $"{entryIdentity} has just entered pit road. Watch the undercut and track position."
                    : $"{entryIdentity}剛剛進入 pit road，留意 undercut 和賽道位置。",
                Facts(("pit_entry_car_number", peerPitEntryNumber),
                    ("pit_entry_driver_name", Text(pit, "pit_entry_driver_name")),
                    ("pit_entry_class_position", peerPitEntryPosition),
                    ("pit_entry_direction", peerPitDirection),
                    ("same_class_pit_window_status", peerPitStatus), ("action", "watch_undercut_and_track_position")));
        }
        else if (peerPitStatus == "window_approaching" && peerPitLikely is double likelyLap &&
            peerPitEarliest is double earliestLap && peerPitLatest is double latestPeerLap && peerPitConfidence >= .75)
        {
            var nearestPitCandidates = NearestPitCandidateIndices(pit);
            var peerPitDetails = nearestPitCandidates
                .Select(index => PitCandidateSentence(pit, index, snapshot.Lap, english))
                .Where(label => label is not null)
                .Cast<string>()
                .ToArray();
            var pitFacts = new Dictionary<string, object?>(Facts(
                ("pit_window_timing", PitWindowTiming(earliestLap, latestPeerLap, snapshot.Lap, english)),
                ("same_class_pit_window_status", peerPitStatus),
                ("action", "prepare_for_traffic_and_undercut")), StringComparer.OrdinalIgnoreCase);
            foreach (var index in nearestPitCandidates)
            {
                foreach (var field in new[] { "car_number", "driver_name", "class_position", "direction" })
                {
                    var fieldName = $"pit_candidate_{index}_{field}";
                    if (pit.Fields.TryGetValue(fieldName, out var value) && value is not null)
                        pitFacts[fieldName] = value;
                }
                if (Number(pit, $"pit_candidate_{index}_predicted_lap") is double candidateLap)
                    pitFacts[$"pit_candidate_{index}_pit_timing"] =
                        PitWindowTiming(candidateLap, candidateLap, snapshot.Lap, english);
            }
            Add(candidates, "same_class_pit_window", "pit", 70, peerPitConfidence, .85, .95, likelyLap, 1,
                phase, english
                    ? peerPitDetails.Length > 0
                        ? string.Join(" ", peerPitDetails)
                        : "A nearby car is expected to pit within the next 2 laps."
                    : peerPitDetails.Length > 0
                        ? string.Join("", peerPitDetails)
                        : "附近車輛預計未來 2 圈內進站。",
                pitFacts);
        }

        var netPosition = positionIntelligence.NetPosition;
        if (netPosition.Status == "estimated" &&
            netPosition.CurrentClassPosition is int currentPosition &&
            netPosition.EstimatedNetClassPosition is int estimatedPosition)
        {
            var improving = estimatedPosition < currentPosition;
            var affectedCars = improving
                ? netPosition.CarsAheadOwingCycle
                : netPosition.CarsBehindOnAdvancedCycle;
            var message = english
                ? improving
                    ? $"Currently P{currentPosition}; {affectedCars} car{(affectedCars == 1 ? "" : "s")} ahead still owe the pit cycle. Estimated net position P{estimatedPosition}."
                    : $"Currently P{currentPosition}; we still owe the pit cycle relative to {affectedCars} car{(affectedCars == 1 ? "" : "s")} behind. Estimated net position P{estimatedPosition}."
                : improving
                    ? $"目前組別 P{currentPosition}，前方 {affectedCars} 台車尚未完成同一進站週期，預估淨排名 P{estimatedPosition}。"
                    : $"目前組別 P{currentPosition}，我們相對後方 {affectedCars} 台車仍欠一次進站，預估淨排名 P{estimatedPosition}。";
            Add(candidates, "net_class_position", "pit", 70, netPosition.Confidence,
                Math.Clamp(affectedCars / 3d, .4, 1), .9, estimatedPosition, .5, phase, message,
                Facts(("current_class_position", currentPosition),
                    ("estimated_net_class_position", estimatedPosition),
                    ("cars_ahead_owing_cycle", netPosition.CarsAheadOwingCycle),
                    ("cars_behind_on_advanced_cycle", netPosition.CarsBehindOnAdvancedCycle),
                    ("position_estimate_status", netPosition.Status)));
        }

        var positionLoss = positionIntelligence.PositionLoss;
        if (positionLoss.Status == "possible_issue" && positionLoss.PositionsLost >= 2)
        {
            var identity = !string.IsNullOrWhiteSpace(positionLoss.CarNumber)
                ? english ? $"Car #{positionLoss.CarNumber}" : $"{positionLoss.CarNumber} 號車"
                : positionLoss.PreviousClassPosition == 1
                    ? english ? "The class leader" : "組別領先車"
                    : english ? "A car ahead" : "前方車輛";
            Add(candidates, "opponent_position_loss", "traffic", 66, positionLoss.Confidence,
                Math.Clamp(positionLoss.PositionsLost / 4d, .5, 1), .75,
                positionLoss.PositionsLost, 1,
                phase, english
                    ? $"{identity} may have an issue; it lost {positionLoss.PositionsLost} positions."
                    : $"{identity}可能遇到狀況，剛剛掉了 {positionLoss.PositionsLost} 個位置。",
                Facts(("position_loss_car_index", positionLoss.CarIndex),
                    ("position_loss_car_number", positionLoss.CarNumber),
                    ("position_loss_previous_class_position", positionLoss.PreviousClassPosition),
                    ("position_loss_current_class_position", positionLoss.CurrentClassPosition),
                    ("positions_lost", positionLoss.PositionsLost),
                    ("off_track_evidence", positionLoss.OffTrackEvidence),
                    ("slow_lap_evidence", positionLoss.SlowLapEvidence),
                    ("assessment", "possible_issue")));
        }

        var fasterTraffic = positionIntelligence.FasterClassTraffic;
        if (fasterTraffic.Status == "approaching" &&
            fasterTraffic.EstimatedCatchLaps is double fasterTrafficCatchLaps &&
            fasterTraffic.ArrivalWindow is not null)
        {
            var withinLaps = fasterTraffic.ArrivalWindow == "within_one_lap" ? 1 : 2;
            Add(candidates, "faster_class_traffic", "traffic", 64, fasterTraffic.Confidence,
                Math.Clamp(1 - fasterTrafficCatchLaps / 2, .35, 1), .9, fasterTrafficCatchLaps, .5, phase,
                english
                    ? $"A pack of {fasterTraffic.PackSize} faster-class car{(fasterTraffic.PackSize == 1 ? " is" : "s are")} approaching, expected within {withinLaps} lap{(withinLaps == 1 ? "" : "s")}."
                    : $"更快組別的 {fasterTraffic.PackSize} 台車正在接近，預計 {withinLaps} 圈內形成交通。",
                Facts(("faster_class_name", fasterTraffic.ClassName),
                    ("faster_class_pack_size", fasterTraffic.PackSize),
                    ("faster_class_nearest_gap_seconds", fasterTraffic.NearestGapSeconds),
                    ("faster_class_estimated_catch_laps", fasterTrafficCatchLaps),
                    ("faster_class_arrival_within_laps", withinLaps)));
        }

        var tyrePace = tools[EngineerIntent.TyrePaceComparison];
        var fasterBy = Number(tyrePace, "comparison_faster_by_seconds_per_lap");
        var comparisonTyre = Text(tyrePace, "comparison_tyre_type");
        if (fasterBy is >= .2 && comparisonTyre is not null && tyrePace.Confidence >= .5)
            Add(candidates, "tyre_crossover", "weather", 73, tyrePace.Confidence, Math.Clamp(fasterBy.Value / 1.5, 0, 1), 1,
                fasterBy.Value, .2, phase, english
                    ? $"Same-class cars on {comparisonTyre} tyres are about {fasterBy:0.00} seconds faster per lap."
                    : $"同組別使用{TyrePresentation.Chinese(comparisonTyre)}的車，每圈比你快 {fasterBy:0.00} 秒。",
                Facts(("comparison_tyre_type", comparisonTyre), ("comparison_faster_by_seconds_per_lap", fasterBy.Value)));

        var tyreSwitch = tools[EngineerIntent.TyreSwitchPace];
        var switchStatus = Text(tyreSwitch, "event_status");
        var switchCar = Text(tyreSwitch, "first_switch_car_number") ?? Text(tyreSwitch, "first_switch_driver_name");
        var switchTo = Text(tyreSwitch, "to_tyre_type");
        var switchFrom = Text(tyreSwitch, "from_tyre_type");
        var switchLap = Number(tyreSwitch, "switch_lap");
        var firstValidLap = Number(tyreSwitch, "first_valid_lap_seconds");
        var switchDelta = Number(tyreSwitch, "candidate_lap_delta_seconds_per_lap");
        var switchEventMetric = (switchLap ?? 0) + (switchStatus == "comparison_ready" ? .5 : 0);
        if (switchStatus == "comparison_ready" && switchCar is not null && switchTo is not null && firstValidLap is double validLap)
        {
            var metric = Math.Abs(switchDelta ?? 0);
            var paceText = switchDelta is < 0
                ? english ? $", {Math.Abs(switchDelta.Value):0.00} seconds faster than our reference lap"
                    : $"，比我們參考圈速快 {Math.Abs(switchDelta.Value):0.00} 秒"
                : switchDelta is > 0
                    ? english ? $", {switchDelta.Value:0.00} seconds slower than our reference lap"
                    : $"，比我們參考圈速慢 {switchDelta.Value:0.00} 秒"
                : "";
            Add(candidates, "tyre_switch_pace", "weather", 80, tyreSwitch.Confidence,
                Math.Clamp(.65 + metric / 1.5, 0, 1), 1, switchEventMetric, .15, phase,
                english
                    ? $"{switchCar} was first in class to switch from {switchFrom ?? "unknown"} to {switchTo} tyres; first valid lap {Lap(validLap)}{paceText}."
                    : $"同組別最先由{TyrePresentation.Chinese(switchFrom)}換上{TyrePresentation.Chinese(switchTo)}的是 {switchCar}，首個有效圈速 {Lap(validLap)}{paceText}。",
                Facts(("first_switch_car_number", Text(tyreSwitch, "first_switch_car_number")),
                    ("first_switch_driver_name", Text(tyreSwitch, "first_switch_driver_name")),
                    ("switch_direction", Text(tyreSwitch, "switch_direction")), ("switch_lap", switchLap),
                    ("first_valid_lap_seconds", validLap), ("candidate_lap_delta_seconds_per_lap", switchDelta),
                    ("from_tyre_type", switchFrom), ("to_tyre_type", switchTo), ("comparison_available", true)));
        }
        else if (switchStatus == "switch_observed_waiting_for_valid_lap" && switchCar is not null && switchTo is not null)
        {
            Add(candidates, "tyre_switch_pace", "weather", 76, tyreSwitch.Confidence, .8, .95,
                switchEventMetric, .5, phase,
                english
                    ? $"{switchCar} was first in class to switch from {switchFrom ?? "unknown"} to {switchTo} tyres on lap {switchLap:0}; waiting for a valid lap."
                    : $"同組別最先由{TyrePresentation.Chinese(switchFrom)}換上{TyrePresentation.Chinese(switchTo)}的是 {switchCar}，發生在第 {switchLap:0} 圈，等待有效圈速。",
                Facts(("first_switch_car_number", Text(tyreSwitch, "first_switch_car_number")),
                    ("first_switch_driver_name", Text(tyreSwitch, "first_switch_driver_name")),
                    ("switch_direction", Text(tyreSwitch, "switch_direction")), ("switch_lap", switchLap),
                    ("from_tyre_type", switchFrom), ("to_tyre_type", switchTo), ("comparison_available", false)));
        }

        var weather = tools[EngineerIntent.Weather];
        var raining = Boolean(weather, "is_raining_on_track");
        var wet = Boolean(weather, "is_wet");
        var weatherState = WeatherState(weather);
        if (raining == true)
        {
            var metric = weatherState ?? 1;
            Add(candidates, "rain_state", "weather", wet == true ? 72 : 60, weather.Confidence, wet == true ? .9 : .55, .8,
                metric, 1, phase, english
                    ? wet == true ? "Rain is falling and the track is wet. Review tyre choice now." : "Rain is falling, but the track remains mostly dry. Monitor grip."
                    : wet == true ? "賽道正在下雨而且路面已濕，現在重新評估輪胎選擇。" : "賽道正在下雨，但路面仍大致乾燥，留意抓地力。"
                , Facts(("is_raining_on_track", true), ("is_wet", wet),
                    ("track_wetness", Text(weather, "track_wetness")), ("action", wet == true ? "review_tyre_choice" : "monitor_grip")));
        }
        else if (raining == false && previousWeatherState is 1 or 3 && weatherState is int stoppedState)
            Add(candidates, "rain_state", "weather", 68, weather.Confidence, .85, .9, stoppedState, 1, phase,
                english
                    ? wet == true ? "Rain has stopped, but the track remains wet." : "Rain has stopped and the track is mostly dry."
                    : wet == true ? "降雨已停止，但賽道仍然濕滑。" : "降雨已停止，賽道目前大致乾燥。",
                Facts(("is_raining_on_track", false), ("is_wet", wet),
                    ("track_wetness", Text(weather, "track_wetness"))));

        var behind = tools[EngineerIntent.CarBehind];
        var rearGap = Number(behind, "gap_seconds");
        var rearRelative = Number(behind, "relative_pace_seconds_per_lap");
        var rearPredictionAvailable = Text(behind, "prediction_status") == "available";
        var rearRelativeReliable = rearPredictionAvailable && Boolean(behind, "relative_pace_reliable") == true;
        var rearLapClosing = Number(behind, "lap_net_closing_seconds");
        var rearLapReliable = rearPredictionAvailable && Boolean(behind, "lap_gap_reliable") == true;
        var rearGapConfidence = Number(behind, "lap_gap_confidence") ?? 0;
        // Below half a second the cars are effectively alongside/at the pass,
        // so a timing-sector message is no longer useful radio information.
        var consecutiveSectorPressure = sectorBehind is
            { RecentGainSectorCount: >= 2, RecentCombinedGainSeconds: >= .6 };
        var repeatedSameSectorPressure = sectorBehind is
            { SameSectorGainLapCount: >= 2, SameSectorMinimumGainSeconds: >= .3 };
        var rearFastApproaching = rearGap is >= .5 and <= 6 &&
            (consecutiveSectorPressure || repeatedSameSectorPressure);
        if (sectorBehind is
            {
                Status: "available",
                SectorNumber: int sectorNumber,
                OpponentGainSeconds: double sectorGain,
                LatestGainThresholdSeconds: double sectorThreshold,
                CompletedAt: DateTimeOffset sectorCompleted,
                Opponent: { } sectorOpponent
            } &&
            (consecutiveSectorPressure && sectorGain >= sectorThreshold || repeatedSameSectorPressure) &&
            rearFastApproaching && sectorBehind.Confidence >= .78 &&
            snapshot.Timestamp - sectorCompleted is { TotalSeconds: >= 0 and <= 8 })
        {
            var changedRear = _adjacentTraffic.Pending(false, snapshot.Timestamp) is not null;
            var identity = english ? changedRear ? "The new car behind" : "The car behind" : changedRear ? "新的後車" : "後車";
            var currentRearGap = rearGap.GetValueOrDefault();
            var pressureLevel = currentRearGap <= 1.5 ? 3 : currentRearGap <= 3 ? 2 : 1;
            var gapUrgency = Math.Clamp((6 - currentRearGap) / 5.5, 0, 1);
            var combinedGain = sectorBehind.RecentCombinedGainSeconds.GetValueOrDefault();
            var trendUrgency = Math.Clamp(combinedGain / 1.5, 0, 1);
            var sameSectorLaps = sectorBehind.SameSectorGainLapCount;
            var sameSectorMinimumGain = sectorBehind.SameSectorMinimumGainSeconds.GetValueOrDefault();
            var repeatedSectorOnly = repeatedSameSectorPressure && !consecutiveSectorPressure;
            Add(candidates, "sector_loss_behind", "traffic", 72, sectorBehind.Confidence,
                Math.Max(gapUrgency, trendUrgency), .9, currentRearGap, 1.5, phase,
                english
                    ? repeatedSectorOnly
                        ? $"{identity} has gained at least {sameSectorMinimumGain:0.00} seconds in Sector {sectorNumber} for {sameSectorLaps} consecutive laps; gap {rearGap:0.0} seconds."
                        : $"After Sector {sectorNumber}, {identity.ToLowerInvariant()} has gained {combinedGain:0.00} seconds across {sectorBehind.RecentGainSectorCount} consecutive sectors; gap {rearGap:0.0} seconds."
                    : repeatedSectorOnly
                        ? $"{identity}在第 {sectorNumber} 計時段已連續 {sameSectorLaps} 圈追近，每圈至少 {sameSectorMinimumGain:0.00} 秒；目前差距 {rearGap:0.0} 秒。"
                        : $"第 {sectorNumber} 計時段結束，{identity}已連續 {sectorBehind.RecentGainSectorCount} 段共追近 {combinedGain:0.00} 秒；目前差距 {rearGap:0.0} 秒。",
                Facts(("opponent_car_index", sectorOpponent.CarIndex),
                    ("opponent_car_number", sectorOpponent.CarNumber),
                    ("sector_number", sectorNumber),
                    ("sector_gain_seconds", sectorGain),
                    ("recent_gain_sector_count", sectorBehind.RecentGainSectorCount),
                    ("recent_sector_gain_seconds", sectorBehind.RecentCombinedGainSeconds),
                    ("same_sector_gain_lap_count", sameSectorLaps),
                    ("same_sector_minimum_gain_seconds", sectorBehind.SameSectorMinimumGainSeconds),
                    ("gap_seconds", rearGap.GetValueOrDefault()),
                    ("pressure_level", pressureLevel),
                    ("comparison_scope", repeatedSectorOnly
                        ? "same_official_sector_consecutive_laps"
                        : "consecutive_valid_official_sectors"),
                    ("approach_status", "rapid")));
        }
        if ((!ReferenceEquals(_activeReported, _automaticReported) || _adjacentTraffic.RearIdentityReady) &&
            rearGap is > 0 && (rearRelativeReliable && rearRelative is < -.05 ||
                              rearLapReliable && rearLapClosing is >= .4))
        {
            var catchLaps = rearRelativeReliable && rearRelative is < -.05
                ? rearGap.Value / -rearRelative.Value : double.PositiveInfinity;
            var paceUrgency = double.IsFinite(catchLaps) ? Math.Clamp((5 - catchLaps) / 5, 0, 1) : 0;
            var lapUrgency = rearLapReliable && rearLapClosing is > 0
                ? Math.Clamp(rearLapClosing.Value / rearGap.Value, 0, 1) : 0;
            var urgency = Math.Max(paceUrgency, lapUrgency);
            var rearLabel = _adjacentTraffic.Pending(false, snapshot.Timestamp) is not null
                ? english ? "The new car behind" : "新的後車" : english ? "Car behind" : "後車";
            Add(candidates, "rear_pressure", "traffic", 56, Math.Max(behind.Confidence, rearGapConfidence), urgency, .85,
                rearGap.Value, .5, phase, english
                    ? rearLapReliable && rearLapClosing is >= .4
                        ? $"{rearLabel} closed {rearLapClosing:0.00} seconds over its last lap and is now {rearGap:0.0} seconds back."
                        : $"{rearLabel} is {rearGap:0.0} seconds back and {Math.Abs(rearRelative!.Value):0.00} seconds faster per lap."
                    : rearLapReliable && rearLapClosing is >= .4
                        ? $"{rearLabel}上一圈追近 {rearLapClosing:0.00} 秒，目前距離 {rearGap:0.0} 秒。"
                        : $"{rearLabel}距離 {rearGap:0.0} 秒，每圈快 {Math.Abs(rearRelative!.Value):0.00} 秒。",
                Facts(("opponent_car_index", Number(behind, "car_index")),
                    ("pressure_level", rearGap <= 1.5 ? 3 : rearGap <= 3 ? 2 : 1),
                    ("gap_seconds", rearGap.Value), ("relative_pace_seconds_per_lap", rearRelative),
                    ("relative_pace_reliable", rearRelativeReliable),
                    ("lap_net_closing_seconds", rearLapClosing), ("lap_gap_reliable", rearLapReliable),
                    ("last_gap_summary_lap", Number(behind, "last_gap_summary_lap")),
                    ("opponent_relation", "behind_and_closing")));
        }

        var ahead = tools[EngineerIntent.CarAhead];
        var aheadGap = Number(ahead, "gap_seconds");
        var aheadRelative = Number(ahead, "relative_pace_seconds_per_lap");
        var aheadPredictionAvailable = Text(ahead, "prediction_status") == "available";
        var aheadRelativeReliable = aheadPredictionAvailable && Boolean(ahead, "relative_pace_reliable") == true;
        var aheadLapClosing = Number(ahead, "lap_net_closing_seconds");
        var aheadLapReliable = aheadPredictionAvailable && Boolean(ahead, "lap_gap_reliable") == true;
        var aheadGapConfidence = Number(ahead, "lap_gap_confidence") ?? 0;
        if (aheadGap is > 0 && (aheadRelativeReliable && aheadRelative is > .05 ||
                               aheadLapReliable && aheadLapClosing is >= .4))
        {
            var catchLaps = aheadRelativeReliable && aheadRelative is > .05
                ? aheadGap.Value / aheadRelative.Value : double.PositiveInfinity;
            var paceUrgency = double.IsFinite(catchLaps) ? Math.Clamp((5 - catchLaps) / 5, 0, 1) : 0;
            var lapUrgency = aheadLapReliable && aheadLapClosing is > 0
                ? Math.Clamp(aheadLapClosing.Value / aheadGap.Value, 0, 1) : 0;
            var urgency = Math.Max(paceUrgency, lapUrgency);
            Add(candidates, "catching_ahead", "traffic", 50, Math.Max(ahead.Confidence, aheadGapConfidence), urgency, .65,
                aheadGap.Value, .7, phase, english
                    ? aheadLapReliable && aheadLapClosing is >= .4
                        ? $"We closed {aheadLapClosing:0.00} seconds on the car ahead over its last lap; the gap is now {aheadGap:0.0} seconds."
                        : $"Car ahead is {aheadGap:0.0} seconds away and {aheadRelative!.Value:0.00} seconds slower per lap."
                    : aheadLapReliable && aheadLapClosing is >= .4
                        ? $"上一圈追近前車 {aheadLapClosing:0.00} 秒，目前距離 {aheadGap:0.0} 秒。"
                        : $"前車距離 {aheadGap:0.0} 秒，每圈慢 {aheadRelative!.Value:0.00} 秒。",
                Facts(("gap_seconds", aheadGap.Value), ("relative_pace_seconds_per_lap", aheadRelative),
                    ("relative_pace_reliable", aheadRelativeReliable),
                    ("lap_net_closing_seconds", aheadLapClosing), ("lap_gap_reliable", aheadLapReliable),
                    ("last_gap_summary_lap", Number(ahead, "last_gap_summary_lap")),
                    ("opponent_relation", "ahead_and_slower")));
        }

        if (includeAutomaticCorner)
        {
            AddAutomaticCornerCandidate(candidates, tools[EngineerIntent.CornersAhead], "corner_loss_ahead",
                "ahead", phase, english);
            AddAutomaticCornerCandidate(candidates, tools[EngineerIntent.CornersBehind], "corner_loss_behind",
                "behind", phase, english);
        }

        var pace = tools[EngineerIntent.PaceTarget];
        var delta = Number(pace, "delta_to_target_seconds");
        var target = Number(pace, "target_lap_seconds");
        if (delta is double paceDelta && target is double targetLap && Math.Abs(paceDelta) >= .35)
            Add(candidates, "pace_deviation", "pace", 45, pace.Confidence, Math.Clamp(Math.Abs(paceDelta) / 1.5, 0, 1), .6,
                paceDelta, .35, phase, english
                    ? paceDelta > 0 ? $"You are {paceDelta:0.00} seconds off target. Aim for {Lap(targetLap)}."
                        : $"You are {Math.Abs(paceDelta):0.00} seconds ahead of target. Target remains {Lap(targetLap)}."
                    : paceDelta > 0 ? $"目前比目標慢 {paceDelta:0.00} 秒，目標圈速 {Lap(targetLap)}。"
                        : $"目前比目標快 {Math.Abs(paceDelta):0.00} 秒，目標仍是 {Lap(targetLap)}。",
                Facts(("delta_to_target_seconds", paceDelta), ("target_lap_seconds", targetLap)));

        if (ReferenceEquals(_activeReported, _automaticReported) && snapshot.Lap > 2 && !snapshot.OnPitRoad)
        {
            foreach (var aheadSide in new[] { true, false })
            {
                var change = _adjacentTraffic.Pending(aheadSide, snapshot.Timestamp);
                var tool = tools[aheadSide ? EngineerIntent.CarAhead : EngineerIntent.CarBehind];
                if (change is null || Number(tool, "car_index") != change.CurrentCarIndex ||
                    Number(tool, "gap_seconds") is not double gap || gap <= 0 || gap > 15) continue;
                var relation = aheadSide ? english ? "car ahead" : "前車" : english ? "car behind" : "後車";
                var reason = change.Reason switch
                {
                    "pit_entry" => english ? $"The previous {relation} entered the pits. " : $"原來的{relation}已進站，",
                    "off_track" => english ? $"The previous {relation} went off track. " : $"原來的{relation}已駛離賽道，",
                    _ => english ? "The adjacent car has changed. " : $"{relation}已更換，"
                };
                var message = reason + (english ? $"The new {relation} is {gap:0.0} seconds away."
                    : $"新{relation}距離 {gap:0.0} 秒。");
                Add(candidates, aheadSide ? "adjacent_ahead_changed" : "adjacent_behind_changed", "traffic",
                    66, .9, .55, .7, change.CurrentCarIndex, 0, phase, message,
                    Facts(("previous_car_index", change.PreviousCarIndex), ("opponent_car_index", change.CurrentCarIndex),
                        ("change_reason", change.Reason), ("change_timestamp", change.ConfirmedAt.ToString("O")), ("gap_seconds", gap)));
            }
        }
        return candidates;
    }

    private void Add(List<SituationReportItem> candidates, string eventType, string category, double basePriority,
        double confidence, double urgency, double actionability, double metric, double changeThreshold,
        string phase, string message, IReadOnlyDictionary<string, object?>? facts = null)
    {
        // Automatic reports have one shared radio cooldown and remain suppressed
        // until the underlying event changes. Their repeat policy is applied after
        // all candidates are ranked, rather than independently per event here.
        var automatic = ReferenceEquals(_activeReported, _automaticReported);
        var unchangedRepeat = !automatic &&
            IsUnchangedRepeatWithin(eventType, metric, changeThreshold, TimeSpan.FromSeconds(60));
        if (eventType == "rain_state" && unchangedRepeat) return;
        var critical = IsCritical(eventType);
        var multiplier = PhaseMultiplier(phase, category);
        var confidenceFactor = .55 + .45 * Math.Clamp(confidence, 0, 1);
        var changeBonus = ChangeBonus(eventType, metric, changeThreshold);
        var repetitionPenalty = critical ? 0 : RepetitionPenalty(eventType, metric, changeThreshold);
        var speechPenalty = Math.Max(0, message.Length - 100) * .03;
        var score = Math.Clamp(basePriority * multiplier * confidenceFactor + 20 * urgency + 10 * actionability +
            changeBonus - repetitionPenalty - speechPenalty, 0, 100);
        if (confidence < .45) score = Math.Min(score, 54);
        if (unchangedRepeat && !critical) score = Math.Min(score, 54);
        candidates.Add(new(eventType, category, Math.Round(score, 1), confidence, metric, message,
            facts ?? new Dictionary<string, object?>(), changeThreshold));
    }

    private static IReadOnlyList<SituationReportItem> Select(IReadOnlyList<SituationReportItem> candidates)
    {
        var selected = new List<SituationReportItem>();
        var first = candidates.FirstOrDefault(item => item.Score >= 55);
        if (first is null) return selected;
        selected.Add(first);
        var second = candidates.FirstOrDefault(item => item.Score >= 65 && item.Category != first.Category);
        if (second is not null) selected.Add(second);
        return selected;
    }

    private IReadOnlyList<SituationReportItem> SelectAutomatic(
        IReadOnlyList<SituationReportItem> candidates,
        string phase,
        RaceSnapshot snapshot)
    {
        var sessionMode = AutomaticSessionMode(snapshot);
        if (sessionMode == AutomaticReportSessionMode.Disabled) return [];
        if (_lastAutomaticReportAt is DateTimeOffset last && _clock() - last < AutomaticReportCooldown)
            return [];

        var yellowActive = candidates.Any(item => item.EventType is "full_course_yellow" or "local_yellow");
        var startPhase = phase.Split('+').Contains("start", StringComparer.OrdinalIgnoreCase);
        return candidates
            .Where(item => item.EventType is "repeated_corner_offtrack" or "incident_limit_warning" or "wet_corner_offtracks" or "forward_incident" || (sessionMode == AutomaticReportSessionMode.Qualifying
                ? (item.EventType is "rain_state" or "tyre_crossover") && item.Score >= 85
                : (item.EventType is "fuel_critical" or "fuel_shortfall") && item.Score >= 85 ||
                  item.EventType == "same_class_pit_window" && snapshot.Lap > 2 && item.Score >= 75 ||
                  !yellowActive && item.EventType == "repeated_corner_abs" ||
                  !yellowActive && item.EventType == "scheduled_rear_gap" ||
                  !yellowActive && (item.EventType is "rear_pressure" or "catching_ahead") &&
                      item.Score >= (startPhase ? 75 : 85) ||
                  !yellowActive && (item.EventType is "corner_loss_ahead" or "corner_loss_behind") &&
                      item.Confidence >= .65 && item.Score >= 85 ||
                  !yellowActive && item.EventType == "sector_loss_behind" &&
                      item.Confidence >= .78 && item.Score >= 85 ||
                  !yellowActive && item.EventType == "player_position_change" &&
                      item.Confidence >= .8 && item.Score >= 80 ||
                  !yellowActive && (item.EventType is "adjacent_ahead_changed" or "adjacent_behind_changed") && item.Score >= 80 ||
                  item.EventType == "rain_state" && item.Score >= 85 ||
                  item.EventType == "tyre_crossover" && item.Score >= 85 ||
                  item.EventType == "tyre_switch_pace" && item.Score >= 85 ||
                  item.EventType == "net_class_position" && item.Confidence >= .7 && item.Score >= 85 ||
                  item.EventType == "opponent_position_loss" && item.Confidence >= .65 && item.Score >= 85 ||
                  item.EventType == "faster_class_traffic" && item.Confidence >= .75 && item.Score >= 85))
            .Where(AutomaticEventChanged)
            .OrderByDescending(item => item.Score)
            .Take(1)
            .ToArray();
    }

    private static AutomaticReportSessionMode AutomaticSessionMode(RaceSnapshot snapshot)
    {
        var session = $"{snapshot.SessionType} {snapshot.SessionName}";
        if (session.Contains("qual", StringComparison.OrdinalIgnoreCase))
            return AutomaticReportSessionMode.Qualifying;
        if (snapshot.SessionType.Equals("Race", StringComparison.OrdinalIgnoreCase))
            return AutomaticReportSessionMode.Race;
        return AutomaticReportSessionMode.Disabled;
    }

    private bool AutomaticEventChanged(SituationReportItem item)
    {
        if (item.EventType == "scheduled_rear_gap") return true; // hysteresis above handles re-arming
        if (!_automaticReported.TryGetValue(AutomaticHistoryKey(item), out var prior)) return true;
        if (item.EventType == "incident_limit_warning") return item.Metric > prior.Metric;
        if (item.EventType is "wet_corner_offtracks" or "forward_incident")
            return StateFact(item, "risk_episode_id") != StateValue(prior.StateKey, "risk_episode_id");
        if (item.EventType == "opponent_position_loss")
            return item.Metric > prior.Metric;
        if (item.EventType is "sector_loss_behind" or "rear_pressure")
        {
            var currentState = AutomaticStateKey(item);
            var priorOpponent = StateValue(prior.StateKey, "opponent");
            var currentOpponent = StateValue(currentState, "opponent");
            if (!string.Equals(priorOpponent, currentOpponent, StringComparison.Ordinal)) return true;
            var priorPressure = StateInt(prior.StateKey, "pressure");
            var currentPressure = StateInt(currentState, "pressure");
            if (currentPressure > priorPressure) return true;
            return prior.Metric - item.Metric >= 1.5;
        }
        if (item.ChangeThreshold > 0 && Math.Abs(item.Metric - prior.Metric) >= item.ChangeThreshold) return true;
        return !string.Equals(AutomaticStateKey(item), prior.StateKey, StringComparison.Ordinal);
    }

    private static string AutomaticHistoryKey(SituationReportItem item)
    {
        if (item.EventType is "repeated_corner_offtrack" or "repeated_corner_abs")
            return $"{item.EventType}:{StateFact(item, "corner_id")}:{StateFact(item, "episode_start_lap")}";
        if (item.EventType == "incident_limit_warning")
            return $"{item.EventType}:{StateFact(item, "incident_limit")}";
        if (item.EventType == "wet_corner_offtracks")
            return $"{item.EventType}:{StateFact(item, "corner_id")}";
        if (item.EventType == "forward_incident")
            return $"{item.EventType}:{StateFact(item, "opponent_car_index")}:{StateFact(item, "corner_id")}";
        if (item.EventType == "opponent_position_loss")
            return $"{item.EventType}:{StateFact(item, "position_loss_car_index")}:{StateFact(item, "position_loss_car_number")}";
        if (item.EventType == "same_class_pit_window")
            return $"{item.EventType}:{StateFact(item, "pit_entry_car_number")}:{StateFact(item, "pit_entry_driver_name")}";
        if (item.EventType is "corner_loss_ahead" or "corner_loss_behind")
            return $"{item.EventType}:{StateFact(item, "opponent_car_index")}";
        if (item.EventType is "sector_loss_behind" or "rear_pressure")
            return $"rear_threat:{StateFact(item, "opponent_car_index")}";
        return item.EventType;
    }

    private void ResetSectorPressureEpisodeIfDissipated(ToolResult behind, DateTimeOffset now)
    {
        if (Number(behind, "car_index") is not double rawIndex) return;
        var index = (int)rawIndex;
        var gap = Number(behind, "gap_seconds");
        if (gap is not > 8) { _rearDistantSince.Remove(index); return; }
        if (!_rearDistantSince.TryGetValue(index, out var since)) _rearDistantSince[index] = now;
        else if (now - since >= TimeSpan.FromSeconds(60)) _automaticReported.Remove($"rear_threat:{index}");
    }

    private (int Previous, int Current)? PrepareAutomaticPlayerPositionChange(
        RaceSnapshot snapshot,
        bool automatic)
    {
        if (!automatic || !snapshot.SessionType.Contains("race", StringComparison.OrdinalIgnoreCase) ||
            snapshot.ClassPosition is not int current || current <= 0 || snapshot.OnPitRoad)
        {
            _pendingPlayerClassPosition = null;
            _pendingPlayerClassPositionSince = null;
            return null;
        }

        if (_stablePlayerClassPosition is null)
        {
            _stablePlayerClassPosition = current;
            return null;
        }
        if (current == _stablePlayerClassPosition)
        {
            _pendingPlayerClassPosition = null;
            _pendingPlayerClassPositionSince = null;
            return null;
        }

        var now = _clock();
        if (_pendingPlayerClassPosition != current)
        {
            _pendingPlayerClassPosition = current;
            _pendingPlayerClassPositionSince = now;
            return null;
        }
        if (_pendingPlayerClassPositionSince is not DateTimeOffset since || now - since < TimeSpan.FromSeconds(1.5))
            return null;
        return (_stablePlayerClassPosition.Value, current);
    }

    private void AddAutomaticCornerCandidate(
        List<SituationReportItem> candidates,
        ToolResult corner,
        string eventType,
        string direction,
        string phase,
        bool english)
    {
        if (!string.Equals(Text(corner, "status"), "available", StringComparison.OrdinalIgnoreCase) ||
            corner.Confidence < .74 ||
            Number(corner, "faster_corner_1_delta_seconds") is not double delta || delta < .25 ||
            string.IsNullOrWhiteSpace(Text(corner, "faster_corner_1_name")))
            return;

        var name = Text(corner, "faster_corner_1_name")!;
        var identity = Text(corner, "opponent_car_number") is string carNumber && !string.IsNullOrWhiteSpace(carNumber)
            ? english ? $"Car #{carNumber}" : $"{carNumber} 號車"
            : english ? direction == "ahead" ? "The car ahead" : "The car behind"
                : direction == "ahead" ? "前車" : "後車";
        var urgency = Math.Clamp(delta / 1.0, .25, 1);
        Add(candidates, eventType, "traffic", 65, corner.Confidence, urgency, .7, delta, .15, phase,
            english
                ? $"{identity} is {delta:0.00} seconds faster through {name} in this session."
                : $"{identity}在本次 Session 通過 {name} 快 {delta:0.00} 秒。",
            Facts(("comparison_direction", direction),
                ("opponent_car_index", Number(corner, "opponent_car_index")),
                ("opponent_car_number", Text(corner, "opponent_car_number")),
                ("faster_corner_1_name", name),
                ("faster_corner_1_turn_number", Number(corner, "faster_corner_1_turn_number")),
                ("faster_corner_1_delta_seconds", delta),
                ("comparison_scope", "session_best_segments")));
    }

    private static string StateFact(SituationReportItem item, string name) =>
        item.Facts.TryGetValue(name, out var value)
            ? Convert.ToString(value, CultureInfo.InvariantCulture) ?? ""
            : "";

    private static string AutomaticStateKey(SituationReportItem item)
    {
        if (item.EventType is "sector_loss_behind" or "rear_pressure")
            return $"opponent={StateFact(item, "opponent_car_index")}|pressure={StateFact(item, "pressure_level")}";
        return string.Join("|", item.Facts
            .Where(pair => pair.Value is string or bool or byte or sbyte or short or ushort or int or uint or long or ulong)
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => $"{pair.Key}={Convert.ToString(pair.Value, CultureInfo.InvariantCulture)}"));
    }

    private static string StateValue(string stateKey, string name) => stateKey
        .Split('|', StringSplitOptions.RemoveEmptyEntries)
        .Select(part => part.Split('=', 2))
        .Where(parts => parts.Length == 2 && string.Equals(parts[0], name, StringComparison.Ordinal))
        .Select(parts => parts[1])
        .FirstOrDefault() ?? "";

    private static int StateInt(string stateKey, string name) =>
        int.TryParse(StateValue(stateKey, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : 0;

    private double ChangeBonus(string eventType, double metric, double threshold)
    {
        if (!_activeReported.TryGetValue(eventType, out var prior)) return 8;
        return Math.Abs(metric - prior.Metric) >= threshold ? 15 : 0;
    }

    private double RepetitionPenalty(string eventType, double metric, double threshold)
    {
        if (!_activeReported.TryGetValue(eventType, out var prior)) return 0;
        if (Math.Abs(metric - prior.Metric) >= threshold) return 0;
        var elapsed = (_clock() - prior.Timestamp).TotalSeconds;
        return elapsed switch { < 10 => 60, < 30 => 35, < 60 => 15, _ => 0 };
    }

    private bool IsUnchangedRepeatWithin(string eventType, double metric, double threshold, TimeSpan cooldown)
    {
        if (!_activeReported.TryGetValue(eventType, out var prior)) return false;
        if (Math.Abs(metric - prior.Metric) >= threshold) return false;
        return _clock() - prior.Timestamp < cooldown;
    }

    private static bool IsCritical(string eventType) => eventType is
        "fuel_critical" or "fuel_shortfall" or "required_repairs" or "full_course_yellow";

    private static string DeterminePhase(RaceSnapshot snapshot, ToolResult pit, ToolResult weather)
    {
        var phases = new List<string>();
        if (RaceSessionFlagRules.IsFullCourseCaution(snapshot.SessionFlags)) phases.Add("caution");
        if (Boolean(weather, "is_raining_on_track") == true || Boolean(weather, "is_wet") == true) phases.Add("rain_transition");
        if (snapshot.LapsRemaining is > 0 and <= 5) phases.Add("final_five");
        if (snapshot.Lap is > 0 and <= 2 && snapshot.SessionPhase.Equals("Racing", StringComparison.OrdinalIgnoreCase)) phases.Add("start");
        if (Number(pit, "latest_lap") is double latest && latest - snapshot.Lap <= 3) phases.Add("pit_window");
        if (phases.Count == 0) phases.Add("mid_race");
        return string.Join('+', phases);
    }

    private static double PhaseMultiplier(string phase, string category)
    {
        bool Has(string value) => phase.Split('+').Contains(value, StringComparer.OrdinalIgnoreCase);
        if (Has("caution"))
            return category is "flags" or "fuel" or "pit" ? 1.55 : category is "traffic" or "pace" ? .65 : 1;
        var multiplier = 1d;
        if (Has("start")) multiplier = Math.Max(multiplier, category == "traffic" ? 1.35 : category == "fuel" ? .85 : 1);
        if (Has("mid_race") && category is "fuel" or "pace" or "traffic") multiplier = Math.Max(multiplier, 1.15);
        if (Has("pit_window") && category is "fuel" or "pit") multiplier = Math.Max(multiplier, 1.45);
        if (Has("rain_transition") && category == "weather") multiplier = Math.Max(multiplier, 1.55);
        if (Has("final_five") && category is "fuel" or "traffic" or "pace") multiplier = Math.Max(multiplier, 1.5);
        return multiplier;
    }

    private static SituationReport Empty(string answer, string phase, string warning) =>
        new(answer, phase, [], [], [warning]);
    private static IntentDecision Decision(EngineerIntent intent, PaceMode? mode = null) =>
        new(intent, mode, 1, "situation-report");
    private static double? Number(ToolResult result, string name) =>
        result.Fields.TryGetValue(name, out var value) && value is not null
            ? Convert.ToDouble(value, CultureInfo.InvariantCulture)
            : null;
    private static bool? Boolean(ToolResult result, string name) =>
        result.Fields.TryGetValue(name, out var value) && value is bool boolean ? boolean : null;
    private static int? WeatherState(ToolResult result)
    {
        var raining = Boolean(result, "is_raining_on_track");
        var wet = Boolean(result, "is_wet");
        if (raining is null || wet is null) return null;
        return (raining.Value, wet.Value) switch
        {
            (false, false) => 0,
            (true, false) => 1,
            (false, true) => 2,
            (true, true) => 3
        };
    }
    private static string? Text(ToolResult result, string name) =>
        result.Fields.TryGetValue(name, out var value) ? value?.ToString() : null;
    private static string? PitCandidateLabel(ToolResult result, int index, bool english)
    {
        var carNumber = Text(result, $"pit_candidate_{index}_car_number");
        var driverName = Text(result, $"pit_candidate_{index}_driver_name");
        var classPosition = Number(result, $"pit_candidate_{index}_class_position");
        var direction = Text(result, $"pit_candidate_{index}_direction");
        if (carNumber is null && driverName is null && classPosition is null) return null;

        var identity = carNumber is not null
            ? english ? $"#{carNumber}" : $"{carNumber}號車"
            : driverName ?? (classPosition is double position ? $"P{position:0}" : "nearby car");
        var directionText = english
            ? direction ?? "nearby"
            : direction == "ahead" ? "前方" : direction == "behind" ? "後方" : "附近";
        return english ? $"{identity} {directionText}" : $"{identity}{directionText}";
    }
    private static string? PitCandidateSentence(ToolResult result, int index, int currentLap, bool english)
    {
        var label = PitCandidateLabel(result, index, english);
        if (label is null) return null;
        var predictedLap = Number(result, $"pit_candidate_{index}_predicted_lap");
        var timing = predictedLap is double lap
            ? PitWindowTiming(lap, lap, currentLap, english)
            : english ? "within the next 2 laps" : "未來 2 圈內";
        if (english) return $"Car {label} is expected to pit {timing}.";

        var direction = Text(result, $"pit_candidate_{index}_direction");
        var carNumber = Text(result, $"pit_candidate_{index}_car_number");
        var identity = carNumber is not null
            ? $"{carNumber}號車"
            : Text(result, $"pit_candidate_{index}_driver_name") ?? "附近車輛";
        var relative = direction == "ahead" ? "前方的" : direction == "behind" ? "後方的" : "";
        return $"{relative}{identity}預計{timing}進站。";
    }
    private static string PitWindowTiming(double earliestLap, double latestLap, int currentLap, bool english)
    {
        var lapsUntil = Math.Max(1, (int)Math.Ceiling(latestLap - currentLap));
        return lapsUntil <= 1
            ? english ? "on the next lap" : "下一圈"
            : english ? "within the next 2 laps" : "未來 2 圈內";
    }
    private static IReadOnlyList<int> NearestPitCandidateIndices(ToolResult result)
    {
        var candidates = Enumerable.Range(1, 6)
            .Select(index => new
            {
                Index = index,
                Direction = Text(result, $"pit_candidate_{index}_direction"),
                Position = Number(result, $"pit_candidate_{index}_class_position"),
                HasIdentity = Text(result, $"pit_candidate_{index}_car_number") is not null ||
                    Text(result, $"pit_candidate_{index}_driver_name") is not null
            })
            .Where(candidate => candidate.HasIdentity)
            .ToArray();
        var nearestAhead = candidates
            .Where(candidate => candidate.Direction == "ahead")
            .OrderByDescending(candidate => candidate.Position ?? double.MinValue)
            .Select(candidate => candidate.Index)
            .Take(1);
        var nearestBehind = candidates
            .Where(candidate => candidate.Direction == "behind")
            .OrderBy(candidate => candidate.Position ?? double.MaxValue)
            .Select(candidate => candidate.Index)
            .Take(1);
        var selected = nearestAhead.Concat(nearestBehind).ToArray();
        return selected.Length > 0 ? selected : candidates.Take(1).Select(candidate => candidate.Index).ToArray();
    }
    private static IReadOnlyDictionary<string, object?> Facts(params (string Key, object? Value)[] values) =>
        values.ToDictionary(value => value.Key, value => value.Value, StringComparer.OrdinalIgnoreCase);
    private static string Lap(double seconds) => $"{(int)(seconds / 60)}:{seconds % 60:00.000}";
    private sealed record ReportHistory(DateTimeOffset Timestamp, double Metric, string StateKey);
    private enum AutomaticReportSessionMode { Disabled, Qualifying, Race }
}
