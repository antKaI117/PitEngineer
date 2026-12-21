using System.Globalization;
using System.Text.RegularExpressions;

namespace RaceEngineer.Core;

public sealed record AiRaceContext(
    string SessionType,
    string SessionPhase,
    string TrackName,
    string TrackConfigName,
    int CurrentLap,
    int? LapsRemaining,
    double? TimeRemainingSeconds,
    int? OverallPosition,
    int? ClassPosition,
    string PlayerClass,
    bool OnPitRoad,
    double DataAgeMs);

public sealed record AiToolResult(
    string ToolName,
    IReadOnlyDictionary<string, object?> Fields,
    double Confidence,
    IReadOnlyList<string> Warnings);

public sealed record AllowedNumber(
    string Id,
    double Value,
    string Unit,
    string Display,
    IReadOnlyList<string> AcceptedForms);

public sealed record AiConversationTurn(
    string Topic,
    string PreviousIntent,
    string PreviousToolName,
    string SuggestedToolKey,
    int? TargetCarIndex = null,
    string? TargetReference = null,
    IReadOnlyList<string>? RequestedMetrics = null);

public sealed record AiClassCar(
    int CarIndex,
    bool IsPlayer,
    string? CarNumber,
    string? DriverName,
    int? OverallPosition,
    int? ClassPosition,
    int Lap,
    int LapDifferenceToPlayer,
    double? GapToPlayerSeconds,
    double? LastLapSeconds,
    bool OnPitRoad,
    string ClassName,
    string? TyreCompoundType);

public sealed record AiQueryPlanRequest(
    string SchemaVersion,
    string Language,
    string DriverQuestion,
    DateTimeOffset SnapshotTimestampUtc,
    AiRaceContext RaceContext,
    IReadOnlyList<AiClassCar> SameClassCars,
    IReadOnlyDictionary<string, AiToolResult> AvailableTools,
    IReadOnlyDictionary<string, IReadOnlyList<AllowedNumber>> AllowedNumbers,
    IReadOnlyList<string> RequiredTools,
    IReadOnlyList<string> AllowedIntents,
    IReadOnlyList<string> AllowedMetrics,
    IReadOnlyList<AiConversationTurn>? ConversationContext = null,
    string? LocalIntentHint = null,
    IReadOnlyList<AiClarificationOption>? ClarificationCandidates = null);

public sealed record AiCarFactSelection(
    int CarIndex,
    IReadOnlyList<string> Metrics);

public sealed record AiClarificationOption(string Label, string ToolKey);
public sealed record AiClarification(string Question, IReadOnlyList<AiClarificationOption> Options);

public sealed record AiQueryPlan(
    EngineerIntent Intent,
    PaceMode? PaceMode,
    IReadOnlyList<AiCarFactSelection> UsedCars,
    string? Answer,
    double Confidence,
    string Source,
    string? RawResponse = null,
    string? ParseWarning = null,
    string? FinishReason = null,
    int? PromptTokens = null,
    int? CompletionTokens = null,
    double? FirstTokenMilliseconds = null,
    double? FirstSentenceMilliseconds = null,
    IReadOnlyList<string>? SelectedTools = null,
    AiClarification? Clarification = null);

public sealed record AiRequest(
    string SchemaVersion,
    string Language,
    string DriverQuestion,
    string Intent,
    DateTimeOffset SnapshotTimestampUtc,
    AiRaceContext RaceContext,
    AiToolResult ToolResult,
    IReadOnlyList<AllowedNumber> AllowedNumbers,
    IReadOnlyList<AiConversationTurn>? ConversationContext = null);

public sealed record VoiceToolBundle(
    string Intent,
    string? PaceMode,
    AiToolResult ToolResult,
    IReadOnlyList<AllowedNumber> AllowedNumbers);

public sealed record VoiceQueryTelemetry(
    string SchemaVersion,
    string RequestId,
    string Language,
    DateTimeOffset SnapshotTimestampUtc,
    AiRaceContext RaceContext,
    IReadOnlyDictionary<string, VoiceToolBundle> Tools,
    IReadOnlyList<AiConversationTurn>? ConversationContext = null);

public static class ContractVersions
{
    public const string ToolRequest = "1.0";
    public const string QueryPlan = "1.15";
    public const string VoiceTelemetry = "1.2";
    public const string VoiceRuntimeApi = "1.2";
}

public static class AiRequestFactory
{
    public const string SchemaVersion = ContractVersions.ToolRequest;

    private static readonly IReadOnlyDictionary<string, string> Units = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["fuel_liters"] = "liters", ["fuel_per_lap"] = "liters_per_lap",
        ["brake_bias_percent"] = "percent", ["rear_wing_degrees"] = "degrees", ["rear_wing_setting"] = "setting",
        ["current_top_speed_kph"] = "km/h", ["previous_top_speed_kph"] = "km/h",
        ["session_top_speed_kph"] = "km/h", ["comparison_difference_kph"] = "km/h",
        ["fuel_needed_to_finish_liters"] = "liters", ["fuel_margin_liters"] = "liters",
        ["fuel_deficit_liters"] = "liters",
        ["recommended_refuel_liters"] = "liters", ["target_fuel_after_stop_liters"] = "liters",
        ["predicted_fuel_at_stop_liters"] = "liters",
        ["fuel_shortfall_laps"] = "laps",
        ["decision_horizon_laps"] = "laps",
        ["estimated_tank_capacity_liters"] = "liters",
        ["laps_remaining_baseline"] = "laps", ["laps_remaining_conservative"] = "laps", ["laps_remaining_optimistic"] = "laps",
        ["laps_until_planned_stop"] = "laps", ["laps_after_planned_stop"] = "laps",
        ["estimated_laps_remaining"] = "laps", ["stint_laps_observed"] = "laps",
        ["current_race_lap"] = "lap_number", ["current_lap"] = "lap_number", ["time_remaining_seconds"] = "seconds",
        ["best_clean_lap_seconds"] = "seconds", ["median_clean_lap_seconds"] = "seconds",
        ["observed_first_lap"] = "lap_number", ["observed_last_lap"] = "lap_number",
        ["lap_window_first"] = "lap_number", ["lap_window_last"] = "lap_number",
        ["retained_lap_count"] = "count", ["clean_lap_count"] = "count", ["excluded_lap_count"] = "count",
        ["observed_pit_entries"] = "count", ["observed_tyre_changes"] = "count",
        ["largest_clean_lap_spread_seconds"] = "seconds",
        ["estimate_basis_lap_seconds"] = "seconds",
        ["session_laps_remaining"] = "laps", ["target_lap_seconds"] = "seconds", ["sustainable_baseline_seconds"] = "seconds",
        ["last_lap_seconds"] = "seconds", ["delta_to_target_seconds"] = "seconds", ["gap_seconds"] = "seconds",
        ["current_gap_seconds"] = "seconds", ["gap_behind_seconds"] = "seconds",
        ["last_gap_summary_lap"] = "lap_number",
        ["lap_start_gap_seconds"] = "seconds", ["lap_end_gap_seconds"] = "seconds",
        ["lap_minimum_gap_seconds"] = "seconds", ["lap_maximum_gap_seconds"] = "seconds",
        ["lap_net_closing_seconds"] = "seconds", ["lap_gap_valid_samples"] = "count",
        ["sector_number"] = "identifier", ["sector_gain_seconds"] = "seconds",
        ["recent_gain_sector_count"] = "count", ["recent_sector_gain_seconds"] = "seconds",
        ["same_sector_gain_lap_count"] = "count", ["same_sector_minimum_gain_seconds"] = "seconds",
        ["lap_gap_track_coverage_ratio"] = "ratio", ["lap_gap_confidence"] = "ratio",
        ["predicted_gap_next_lap_seconds"] = "seconds",
        ["opponent_lap_delta_seconds_per_lap"] = "seconds_per_lap",
        ["opponent_gain_seconds_per_lap"] = "seconds_per_lap",
        ["gap_trend_seconds_per_lap"] = "seconds_per_lap",
        ["closing_rate_seconds_per_lap"] = "seconds_per_lap",
        ["player_baseline_lap_seconds"] = "seconds", ["comparison_baseline_lap_seconds"] = "seconds",
        ["comparison_pace_delta_seconds_per_lap"] = "seconds_per_lap", ["comparison_faster_by_seconds_per_lap"] = "seconds_per_lap",
        ["fuel_effect_seconds_per_liter"] = "seconds_per_liter",
        ["track_temp_effect_seconds_per_c"] = "seconds_per_celsius", ["traffic_loss_seconds"] = "seconds",
        ["class_position"] = "position", ["previous_class_position"] = "position",
        ["positions_changed"] = "count", ["overall_position"] = "position", ["opponent_last_lap_seconds"] = "seconds",
        ["car_number"] = "identifier",
        ["current_class_position"] = "position", ["estimated_net_class_position"] = "position",
        ["cars_ahead_owing_cycle"] = "count", ["cars_behind_on_advanced_cycle"] = "count",
        ["position_loss_car_number"] = "identifier",
        ["position_loss_previous_class_position"] = "position", ["position_loss_current_class_position"] = "position",
        ["positions_lost"] = "count", ["faster_class_pack_size"] = "count",
        ["faster_class_nearest_gap_seconds"] = "seconds", ["faster_class_estimated_catch_laps"] = "laps",
        ["faster_class_arrival_within_laps"] = "laps",
        ["relative_pace_seconds_per_lap"] = "seconds_per_lap", ["estimated_catch_laps"] = "laps", ["lap_difference"] = "laps",
        ["earliest_lap"] = "lap_number", ["latest_lap"] = "lap_number", ["fuel_laps_conservative"] = "laps",
        ["pit_window_earliest_lap"] = "lap_number", ["pit_window_likely_lap"] = "lap_number",
        ["pit_window_latest_lap"] = "lap_number", ["pit_entry_lap"] = "lap_number",
        ["monitored_same_class_cars"] = "count", ["pit_pattern_candidate_count"] = "count",
        ["pit_pattern_history_count"] = "count",
        ["switch_lap"] = "lap_number", ["first_valid_lap_number"] = "lap_number",
        ["first_switch_class_position"] = "position",
        ["first_valid_lap_seconds"] = "seconds", ["player_reference_lap_seconds"] = "seconds",
        ["candidate_lap_delta_seconds_per_lap"] = "seconds_per_lap", ["candidate_faster_by_seconds_per_lap"] = "seconds_per_lap",
        ["air_temp_c"] = "celsius", ["track_temp_c"] = "celsius", ["track_temp_change_c"] = "celsius",
        ["weather_history_seconds"] = "seconds",
        ["wind_speed_ms"] = "meters_per_second", ["headwind_component_ms"] = "meters_per_second",
        ["tailwind_component_ms"] = "meters_per_second",
        ["crosswind_from_right_component_ms"] = "meters_per_second",
        ["crosswind_from_left_component_ms"] = "meters_per_second",
        ["faster_corner_1_delta_seconds"] = "seconds", ["faster_corner_2_delta_seconds"] = "seconds",
        ["faster_corner_3_delta_seconds"] = "seconds",
        ["faster_corner_1_turn_number"] = "identifier", ["faster_corner_2_turn_number"] = "identifier",
        ["faster_corner_3_turn_number"] = "identifier",
        ["requested_corner_turn_number"] = "identifier", ["requested_corner_difference_seconds"] = "seconds",
        ["requested_corner_player_best_seconds"] = "seconds", ["requested_corner_opponent_best_seconds"] = "seconds",
        ["player_corner_1_best_seconds"] = "seconds", ["player_corner_2_best_seconds"] = "seconds",
        ["player_corner_3_best_seconds"] = "seconds",
        ["opponent_corner_1_best_seconds"] = "seconds", ["opponent_corner_2_best_seconds"] = "seconds",
        ["opponent_corner_3_best_seconds"] = "seconds",
        ["required_seconds"] = "seconds", ["optional_seconds"] = "seconds", ["remaining_seconds"] = "seconds"
    };

    public static AiRequest Create(string question, IntentDecision decision, ToolResult result, RaceSnapshot snapshot,
        string language, IReadOnlyList<AiConversationTurn>? conversationContext = null)
    {
        var allowed = CreateAllowedNumbers(result);
        return new(
            SchemaVersion,
            NormalizeLanguage(language),
            question,
            decision.Intent.ToString(),
            snapshot.Timestamp,
            CreateRaceContext(snapshot),
            ToAiToolResult(result),
            allowed,
            conversationContext);
    }

    public static AiQueryPlanRequest CreateQueryPlan(
        string question,
        RaceSnapshot snapshot,
        string language,
        IReadOnlyDictionary<string, AiToolResult> availableTools,
        IReadOnlyList<AiConversationTurn>? conversationContext = null,
        EngineerIntent? localIntentHint = null,
        IReadOnlyList<string>? requiredTools = null,
        bool allowClassField = true)
    {
        var includeClassField = allowClassField && (localIntentHint is null or EngineerIntent.Unknown or EngineerIntent.ClassFieldQuery);
        var sameClassCars = includeClassField ? ClassFieldQueryService.BuildCompactField(snapshot) : [];
        return new(
            ContractVersions.QueryPlan,
            NormalizeLanguage(language),
            question,
            snapshot.Timestamp,
            CreateRaceContext(snapshot),
            sameClassCars,
            availableTools,
            availableTools.ToDictionary(
                item => item.Key,
                item => CreateAllowedNumbers(new ToolResult(item.Value.ToolName, item.Value.Fields, [], snapshot.Timestamp,
                    item.Value.Confidence, item.Value.Warnings)),
                StringComparer.OrdinalIgnoreCase),
            (requiredTools ?? []).Where(availableTools.ContainsKey).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            ResolveAllowedIntents(availableTools.Keys, sameClassCars.Count > 0),
            includeClassField
                ? ClassFieldQueryService.AllowedMetrics
                : [],
            conversationContext,
            localIntentHint is null or EngineerIntent.Unknown ? null : localIntentHint.ToString());
    }

    private static IReadOnlyList<string> ResolveAllowedIntents(IEnumerable<string> toolKeys, bool includeClassField)
    {
        var intents = new HashSet<EngineerIntent>();
        foreach (var key in toolKeys)
        {
            IReadOnlyList<EngineerIntent> mapped = key.ToLowerInvariant() switch
            {
                "fuel" => [EngineerIntent.FuelStatus],
                "refuel_amount" => [EngineerIntent.RefuelAmount],
                "session_remaining" => [EngineerIntent.SessionRemaining],
                "session_status" => [EngineerIntent.SessionStatus],
                "brake_bias" => [EngineerIntent.BrakeBias],
                "rear_wing" => [EngineerIntent.RearWing],
                "top_speed" => [EngineerIntent.TopSpeed],
                "incident_status" => [EngineerIntent.IncidentStatus],
                "personal_sector_trend" => [EngineerIntent.PersonalSectorTrend],
                "session_debrief" => [EngineerIntent.SessionDebrief],
                "situation_report" => [EngineerIntent.SituationReport],
                "stint_status" => [EngineerIntent.StintStatus],
                "pace_race" or "pace_push" or "pace_save" => [EngineerIntent.PaceTarget, EngineerIntent.LapDelta],
                "car_ahead" => [EngineerIntent.CarAhead],
                "car_behind" => [EngineerIntent.CarBehind],
                "relative_pace_ahead" => [EngineerIntent.RelativePaceAhead],
                "relative_pace_behind" => [EngineerIntent.RelativePaceBehind],
                "can_finish" => [EngineerIntent.CanFinish],
                "can_stay_out" => [EngineerIntent.CanStayOut],
                "should_pit" => [EngineerIntent.ShouldPit],
                "position" => [EngineerIntent.ClassPosition],
                "pit_window" => [EngineerIntent.PitWindow],
                "box_now" => [EngineerIntent.BoxNow],
                "weather" => [EngineerIntent.Weather, EngineerIntent.TrackState],
                "wind" => [EngineerIntent.Wind],
                "corners_ahead" => [EngineerIntent.CornersAhead],
                "corners_behind" => [EngineerIntent.CornersBehind],
                "tyres" => [EngineerIntent.TyreRecommendation],
                "tyre_pace" => [EngineerIntent.TyrePaceComparison],
                "tyre_switch" => [EngineerIntent.TyreSwitchPace],
                "repairs" => [EngineerIntent.Repairs, EngineerIntent.Damage],
                "identity" => [EngineerIntent.EngineerIdentity],
                _ => []
            };
            foreach (var intent in mapped)
                intents.Add(intent);
        }
        if (includeClassField) intents.Add(EngineerIntent.ClassFieldQuery);
        return intents.Select(intent => intent.ToString()).Order(StringComparer.Ordinal).ToArray();
    }

    public static AiRequest CreateSituationReport(
        SituationReport report,
        RaceSnapshot snapshot,
        string language,
        string interactionMode = "button_report")
    {
        var fields = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["interaction_mode"] = interactionMode,
            ["race_phase"] = report.RacePhase,
            ["allowed_pit_actions"] = SituationReportActionPolicy.AllowedActions(report),
            ["selected_event_types"] = report.SelectedItems.Select(item => item.EventType).ToArray(),
            ["selected_events"] = report.SelectedItems.Select(item => new Dictionary<string, object?>
            {
                ["event_type"] = item.EventType,
                ["category"] = item.Category,
                ["confidence"] = item.Confidence,
                ["facts"] = item.Facts
            }).ToArray()
        };
        foreach (var item in report.SelectedItems)
            foreach (var fact in item.Facts)
                fields.TryAdd(fact.Key, fact.Value);

        var confidence = report.SelectedItems.Count == 0 ? 1 : report.SelectedItems.Min(item => item.Confidence);
        var result = new ToolResult("get_situation_report", fields, [], snapshot.Timestamp, confidence, report.Warnings);
        return new(
            SchemaVersion,
            NormalizeLanguage(language),
            interactionMode.StartsWith("automatic_report", StringComparison.OrdinalIgnoreCase)
                ? "The local automatic reporter selected one authoritative event. Phrase only the supplied selected event and its facts without inventing, omitting, strengthening, weakening, or reversing information."
                : "Driver pressed the situation-report button. Phrase the selected local events.",
            "SituationReport",
            snapshot.Timestamp,
            CreateRaceContext(snapshot),
            ToAiToolResult(result),
            CreateAllowedNumbers(result));
    }

    public static AiRaceContext CreateRaceContext(RaceSnapshot snapshot) =>
        new(snapshot.SessionType, snapshot.SessionPhase, snapshot.TrackName, snapshot.TrackConfigName, snapshot.Lap,
            snapshot.LapsRemaining, snapshot.SessionTimeRemainingSeconds, snapshot.OverallPosition, snapshot.ClassPosition,
            snapshot.PlayerClassName, snapshot.OnPitRoad, Math.Max(0, snapshot.DataAge.TotalMilliseconds));

    public static AiToolResult ToAiToolResult(ToolResult result) =>
        new(result.ToolName, result.Fields.Where(field => !field.Key.EndsWith("tyre_compound_type_raw", StringComparison.OrdinalIgnoreCase) &&
                field.Key is not "declared_wet" and not "rain_tyres_permitted")
            .ToDictionary(field => field.Key, field => field.Value), result.Confidence, result.Warnings);

    public static IReadOnlyList<AllowedNumber> CreateAllowedNumbers(ToolResult result) => result.Fields
            .Select(field => (Field: field, Unit: ResolveUnit(field.Key)))
            .Where(item => item.Unit is not null && TryNumber(item.Field.Value, out _))
            .Select(item => CreateAllowed(item.Field.Key, Convert.ToDouble(item.Field.Value, CultureInfo.InvariantCulture),
                item.Unit!, item.Field.Value?.ToString()))
            .ToArray();

    // Callers must supply only the locally selected tool, never the complete field/catalogue.
    // Names stay separate from AllowedNumbers: "05" in a name cannot authorize a 05-second gap.
    public static IReadOnlyList<string> CreateAllowedDriverNames(AiToolResult result) => result.Fields
        .Where(field => field.Key.Equals("driver_name", StringComparison.OrdinalIgnoreCase) ||
                        field.Key.EndsWith("_driver_name", StringComparison.OrdinalIgnoreCase))
        .Select(field => field.Value as string)
        .Where(name => !string.IsNullOrWhiteSpace(name) && name.Any(char.IsLetter))
        .Select(name => name!.Trim())
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    private static string? ResolveUnit(string id)
    {
        if (Units.TryGetValue(id, out var unit)) return unit;
        if (id.Equals("class_car_count", StringComparison.OrdinalIgnoreCase)) return "count";
        if (id.EndsWith("_class_position", StringComparison.OrdinalIgnoreCase) ||
            id.EndsWith("_overall_position", StringComparison.OrdinalIgnoreCase)) return "position";
        if (id.EndsWith("_last_lap_seconds", StringComparison.OrdinalIgnoreCase)) return "seconds";
        if (id.EndsWith("_current_lap", StringComparison.OrdinalIgnoreCase)) return "lap_number";
        if (id.EndsWith("_gap_to_player_seconds", StringComparison.OrdinalIgnoreCase)) return "seconds";
        if (id.EndsWith("_gap_to_car_1_seconds", StringComparison.OrdinalIgnoreCase)) return "seconds";
        if (id.Equals("gap_between_selected_cars_seconds", StringComparison.OrdinalIgnoreCase)) return "seconds";
        if (id.EndsWith("_lap_difference", StringComparison.OrdinalIgnoreCase)) return "laps";
        if (id.EndsWith("_last_lap_delta_seconds", StringComparison.OrdinalIgnoreCase)) return "seconds_per_lap";
        if (id.EndsWith("_predicted_lap", StringComparison.OrdinalIgnoreCase)) return "lap_number";
        if (id.EndsWith("_car_number", StringComparison.OrdinalIgnoreCase)) return "identifier";
        return null;
    }

    private static AllowedNumber CreateAllowed(string id, double value, string unit, string? rawText = null)
    {
        var isLapTime = unit == "seconds" &&
            (id.Contains("lap_seconds", StringComparison.OrdinalIgnoreCase) ||
             id.Contains("baseline_seconds", StringComparison.OrdinalIgnoreCase));
        var isLapGapSummary = unit == "seconds" && id is
            "lap_start_gap_seconds" or
            "lap_end_gap_seconds" or
            "lap_minimum_gap_seconds" or
            "lap_maximum_gap_seconds" or
            "lap_net_closing_seconds";
        var display = unit == "identifier" && !string.IsNullOrWhiteSpace(rawText)
            ? rawText
            : isLapTime
            ? FormatLapTime(value)
            : isLapGapSummary
            ? value.ToString("0.00", CultureInfo.InvariantCulture)
            : unit switch
        {
            "position" or "lap_number" or "count" => Math.Round(value).ToString("0", CultureInfo.InvariantCulture),
            "laps" when value == Math.Truncate(value) => value.ToString("0", CultureInfo.InvariantCulture),
            "percent" => value.ToString("0.0", CultureInfo.InvariantCulture) + "%",
            "degrees" or "setting" => value.ToString("0.###", CultureInfo.InvariantCulture),
            "seconds_per_lap" or "seconds_per_liter" or "seconds_per_celsius" => value.ToString("0.000", CultureInfo.InvariantCulture),
            "seconds" => value.ToString("0.0", CultureInfo.InvariantCulture),
            "ratio" => value.ToString("0.###", CultureInfo.InvariantCulture),
            _ => value.ToString("0.0", CultureInfo.InvariantCulture)
        };
        var forms = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { display };
        if (id == "sector_gain_seconds")
            forms.Add(value.ToString("0.00", CultureInfo.InvariantCulture));
        if (unit == "identifier" && !string.IsNullOrWhiteSpace(rawText))
        {
            forms.Add(rawText);
            if (rawText.All(char.IsAsciiDigit))
            {
                if (int.TryParse(rawText, NumberStyles.None, CultureInfo.InvariantCulture, out var identifier) && identifier is >= 0 and <= 99)
                {
                    var cardinal = EnglishCardinal(identifier);
                    forms.Add(cardinal);
                    forms.Add(cardinal.Replace(' ', '-'));
                }
                if (rawText.Length > 1 && rawText[0] == '0')
                    forms.Add(string.Join(' ', rawText.Select(DigitWord)));
            }
        }
        if (unit == "seconds_per_lap")
        {
            forms.Add(value.ToString("0.00", CultureInfo.InvariantCulture));
            forms.Add(value.ToString("0.0", CultureInfo.InvariantCulture));
        }
        if (unit == "seconds" && !isLapTime && value == Math.Truncate(value))
            forms.Add(value.ToString("0", CultureInfo.InvariantCulture));
        if (unit == "position" && value == Math.Truncate(value) && value is >= 1 and <= 99)
        {
            forms.Add("P" + display);
            if (value <= 20) forms.Add(EnglishOrdinal((int)value));
            var digits = "零一二三四五六七八九";
            var position = (int)value;
            var chinese = position < 10 ? digits[position].ToString() :
                (position < 20 ? "十" : digits[position / 10] + "十") +
                (position % 10 == 0 ? "" : digits[position % 10].ToString());
            forms.Add("第" + chinese + "名");
            forms.Add("第" + chinese + "位");
        }
        if (id.Equals("decision_horizon_laps", StringComparison.OrdinalIgnoreCase) &&
            value == Math.Truncate(value) && value is >= 0 and <= 2)
            forms.Add(EnglishCardinal((int)value));
        if (value < 0 && (id is "delta_to_target_seconds" or "relative_pace_seconds_per_lap" or
                "closing_rate_seconds_per_lap" or "opponent_gain_seconds_per_lap" or "gap_trend_seconds_per_lap" or
                "lap_net_closing_seconds" ||
            id.EndsWith("_gap_to_player_seconds", StringComparison.OrdinalIgnoreCase) ||
            id.EndsWith("_gap_to_car_1_seconds", StringComparison.OrdinalIgnoreCase) ||
            id.EndsWith("_last_lap_delta_seconds", StringComparison.OrdinalIgnoreCase) ||
            id.Equals("candidate_lap_delta_seconds_per_lap", StringComparison.OrdinalIgnoreCase)))
        {
            var absolute = Math.Abs(value);
            forms.Add(unit == "seconds_per_lap"
                ? absolute.ToString("0.000", CultureInfo.InvariantCulture)
                : absolute.ToString("0.0", CultureInfo.InvariantCulture));
            if (unit == "seconds_per_lap")
            {
                forms.Add(absolute.ToString("0.00", CultureInfo.InvariantCulture));
                forms.Add(absolute.ToString("0.0", CultureInfo.InvariantCulture));
            }
            if (absolute == Math.Truncate(absolute) && absolute is >= 0 and <= 99)
                forms.Add(EnglishCardinal((int)absolute));
        }
        if (id is "time_remaining_seconds" or "remaining_s" or "remaining_seconds" && value is > 0 and < 604800)
        {
            foreach (var durationForm in DurationText.AllowedForms(value))
                forms.Add(durationForm);
        }
        if (isLapTime)
        {
            var minutes = (int)(Math.Abs(value) / 60);
            var seconds = Math.Abs(value) % 60;
            forms.Add($"{minutes} 分 {seconds:00.000} 秒");
            forms.Add($"{minutes} min {seconds:00.000} sec");
        }
        else if (unit != "identifier")
        {
            // Alternative spellings of an already allowed quantity, not permission
            // to invent a count. Lap-time minute/second grammar stays separate.
            foreach (var form in forms.ToArray())
            {
                var numeric = form.TrimEnd('%');
                if (!double.TryParse(numeric, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed) ||
                    parsed is < 0 or > 99) continue;
                var parts = numeric.Split('.');
                var chinese = ChineseCardinal((int)parsed);
                if (parts.Length == 2) chinese += "點" + string.Concat(parts[1].Select(d => "零一二三四五六七八九"[d - '0']));
                forms.Add(chinese + (form.EndsWith('%') ? "%" : ""));
                if (parsed == Math.Truncate(parsed)) forms.Add(EnglishCardinal((int)parsed));
            }
        }
        return new(id, value, unit, display, forms.OrderByDescending(x => x.Length).ToArray());
    }

    private static string ChineseCardinal(int value)
    {
        const string digits = "零一二三四五六七八九";
        return value < 10 ? digits[value].ToString() : (value < 20 ? "十" : digits[value / 10] + "十") +
            (value % 10 == 0 ? "" : digits[value % 10].ToString());
    }

    private static string EnglishOrdinal(int value) => value switch
    {
        1 => "first", 2 => "second", 3 => "third", 4 => "fourth", 5 => "fifth",
        6 => "sixth", 7 => "seventh", 8 => "eighth", 9 => "ninth", 10 => "tenth",
        11 => "eleventh", 12 => "twelfth", 13 => "thirteenth", 14 => "fourteenth",
        15 => "fifteenth", 16 => "sixteenth", 17 => "seventeenth", 18 => "eighteenth",
        19 => "nineteenth", 20 => "twentieth", _ => value.ToString(CultureInfo.InvariantCulture)
    };

    private static string EnglishCardinal(int value)
    {
        string[] underTwenty =
        [
            "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten",
            "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen"
        ];
        if (value < underTwenty.Length) return underTwenty[value];
        string[] tens = ["", "", "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety"];
        return value % 10 == 0 ? tens[value / 10] : $"{tens[value / 10]} {underTwenty[value % 10]}";
    }

    private static string DigitWord(char value) => value switch
    {
        '0' => "zero", '1' => "one", '2' => "two", '3' => "three", '4' => "four",
        '5' => "five", '6' => "six", '7' => "seven", '8' => "eight", '9' => "nine",
        _ => ""
    };

    private static string FormatLapTime(double value)
    {
        var sign = value < 0 ? "-" : "";
        var absolute = Math.Abs(value);
        var minutes = (int)(absolute / 60);
        var seconds = absolute % 60;
        return $"{sign}{minutes}:{seconds:00.000}";
    }

    private static bool TryNumber(object? value, out double number)
    {
        try
        {
            if (value is null || value is bool) { number = 0; return false; }
            number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
            return double.IsFinite(number);
        }
        catch { number = 0; return false; }
    }

    private static string NormalizeLanguage(string? language) =>
        language?.StartsWith("en", StringComparison.OrdinalIgnoreCase) == true ? "en" : "zh-CN";
}

public sealed record NumberValidationResult(bool IsValid, IReadOnlyList<string> RejectedNumbers);

public sealed class AiNumberValidator
{
    public static bool ContainsAllowedNumber(string text, AllowedNumber number) => number.AcceptedForms.Any(form =>
        Regex.IsMatch(text, AllowedFormPattern(form), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));

    private static string AllowedFormPattern(string form)
    {
        var pattern = Regex.Escape(form).Replace(@"\ ", @"\s*");
        var chineseBoundary = Regex.IsMatch(form, @"[零一二三四五六七八九十點]") ? "零〇一二兩三四五六七八九十百千萬億点點" : "";
        return $@"(?<![a-zA-Z\d_.+\-{chineseBoundary}]){pattern}(?![a-zA-Z\d_{chineseBoundary}]|\.\d)";
    }
    private static readonly Regex NumberToken = new(@"(?<![\d.])[-+]?\d+(?::\d{1,2}(?:\.\d+)?)?(?:\.\d+)?%?(?!\d|\.\d)", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex ChineseNumber = new(@"[零〇一二兩三四五六七八九十百千萬億]+(?:[点點][零〇一二兩三四五六七八九十百千萬億]+)?", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex EnglishNumber = new(@"\b(?:zero|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|thirteen|fourteen|fifteen|sixteen|seventeen|eighteen|nineteen|twenty|thirty|forty|fifty|sixty|seventy|eighty|ninety|hundred|thousand)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex EnglishOrdinal = new(@"\b(?:first|second|third|fourth|fifth|sixth|seventh|eighth|ninth|tenth|eleventh|twelfth|thirteenth|fourteenth|fifteenth|sixteenth|seventeenth|eighteenth|nineteenth|twentieth)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex PerSecondUnit = new(@"\bper\s+second\b", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex DurationSecondUnit = new(@"(?<=\d)\s+seconds?\b", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex PreviousLapReference = new(@"(?:上|前|這|这|本|剛完成的|刚完成的|最新完成的|最近完成的)一圈", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public NumberValidationResult Validate(string answer, IReadOnlyList<AllowedNumber> allowedNumbers,
        IReadOnlyList<string>? allowedDriverNames = null)
    {
        var withoutNames = answer;
        foreach (var name in (allowedDriverNames ?? []).Where(name => !string.IsNullOrWhiteSpace(name) && name.Any(char.IsLetter))
                     .Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(name => name.Length))
        {
            // Match the whole supplied name, including its digits. CJK text may directly
            // adjoin a name; Latin letters/digits cannot extend it into a different name.
            var pattern = $@"(?:(?<=[\u3400-\u9FFF])|(?<![\p{{L}}\p{{M}}\d_])){Regex.Escape(name)}(?:(?=[\u3400-\u9FFF])|(?![\p{{L}}\p{{M}}\d_]))";
            withoutNames = Regex.Replace(withoutNames, pattern, " ", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }
        // A duration unit after a digit is not the ordinal "second". Remove
        // only the unit; an unsupported numeric value remains and is rejected.
        var remaining = DurationSecondUnit.Replace(withoutNames, " unit").Replace('点', '點').Replace('两', '兩');
        foreach (var form in allowedNumbers.SelectMany(x => x.AcceptedForms).Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(x => x.Length))
        {
            // Mandarin does not separate quantities from surrounding words. ASCII
            // identifier/decimal boundaries still prevent partial matches (P3, 9.1).
            remaining = Regex.Replace(remaining, AllowedFormPattern(form), " ", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }
        // "second" is normally an ordinal that must be validated, but in a
        // rate unit such as "meters per second" it carries no numeric claim.
        remaining = PerSecondUnit.Replace(remaining, "per unit");
        // 「上一圈」/「前一圈」means the latest completed lap, not lap number 1.
        remaining = PreviousLapReference.Replace(remaining.Replace("最近一圈", "前圈"), "前圈");
        remaining = Regex.Replace(remaining, @"下一(?:次|站)|一起|一直|一般|一樣|一样", " 詞 ");
        remaining = Regex.Replace(remaining, @"\bthe\s+first\s+(?:car|tyre|tire)\b", "the referenced car", RegexOptions.IgnoreCase);
        var rejected = NumberToken.Matches(remaining).Select(x => x.Value)
            .Concat(ChineseNumber.Matches(remaining).Select(x => x.Value))
            .Concat(EnglishNumber.Matches(remaining).Select(x => x.Value))
            .Concat(EnglishOrdinal.Matches(remaining).Select(x => x.Value))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return new(rejected.Length == 0, rejected);
    }
}

public static class DurationText
{
    public static string Format(double seconds, bool english)
    {
        if (!double.IsFinite(seconds) || seconds <= 0) return english ? "0 seconds" : "0 秒";
        var totalSeconds = (int)Math.Round(seconds);
        if (totalSeconds >= 3600)
        {
            var totalMinutes = (int)Math.Round(seconds / 60.0);
            var hours = totalMinutes / 60;
            var minutes = totalMinutes % 60;
            if (english)
            {
                var h = hours == 1 ? "1 hour" : $"{hours} hours";
                return minutes == 0 ? h : $"{h} {(minutes == 1 ? "1 minute" : $"{minutes} minutes")}";
            }
            return minutes == 0 ? $"{hours} 小时" : $"{hours} 小时 {minutes} 分钟";
        }
        if (totalSeconds >= 60)
        {
            var minutes = totalSeconds / 60;
            var remSeconds = totalSeconds % 60;
            if (english)
            {
                var m = minutes == 1 ? "1 minute" : $"{minutes} minutes";
                return remSeconds == 0 ? m : $"{m} {(remSeconds == 1 ? "1 second" : $"{remSeconds} seconds")}";
            }
            return remSeconds == 0 ? $"{minutes} 分钟" : $"{minutes} 分钟 {remSeconds} 秒";
        }
        return english
            ? totalSeconds == 1 ? "1 second" : $"{totalSeconds} seconds"
            : $"{totalSeconds} 秒";
    }

    public static IReadOnlyList<string> AllowedForms(double seconds)
    {
        var forms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!double.IsFinite(seconds) || seconds < 0) return [];
        var totalSeconds = (int)Math.Round(seconds);
        var floorMinutes = totalSeconds / 60;
        var roundMinutes = (int)Math.Round(seconds / 60.0);
        var remSeconds = totalSeconds % 60;
        forms.Add(totalSeconds.ToString(CultureInfo.InvariantCulture));
        forms.Add(seconds.ToString("0.0", CultureInfo.InvariantCulture));
        forms.Add(floorMinutes.ToString(CultureInfo.InvariantCulture));
        forms.Add(roundMinutes.ToString(CultureInfo.InvariantCulture));
        if (totalSeconds >= 3600)
        {
            var hFloor = floorMinutes / 60;
            var mFloor = floorMinutes % 60;
            var hRound = roundMinutes / 60;
            var mRound = roundMinutes % 60;
            foreach (var v in new[] { hFloor, mFloor, hRound, mRound, remSeconds })
                AddSmallIntegerForms(forms, v);
            forms.Add($"{hFloor}:{mFloor:00}");
            forms.Add($"{hRound}:{mRound:00}");
            forms.Add($"{hFloor}:{mFloor:00}:{remSeconds:00}");
        }
        else if (totalSeconds >= 60)
        {
            foreach (var v in new[] { floorMinutes, roundMinutes, remSeconds })
                AddSmallIntegerForms(forms, v);
            forms.Add($"{floorMinutes}:{remSeconds:00}");
        }
        else
        {
            AddSmallIntegerForms(forms, totalSeconds);
        }
        return forms.OrderByDescending(x => x.Length).ToArray();
    }

    private static void AddSmallIntegerForms(HashSet<string> forms, int value)
    {
        if (value < 0) return;
        forms.Add(value.ToString(CultureInfo.InvariantCulture));
        if (value > 99) return;
        const string digits = "零一二三四五六七八九";
        var zh = value < 10 ? digits[value].ToString() : (value < 20 ? "十" : digits[value / 10] + "十") +
            (value % 10 == 0 ? "" : digits[value % 10].ToString());
        forms.Add(zh);
        if (value == 2) { forms.Add("兩"); forms.Add("两"); }
        string[] underTwenty =
        [
            "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten",
            "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen"
        ];
        if (value < underTwenty.Length) forms.Add(underTwenty[value]);
        else
        {
            string[] tens = ["", "", "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety"];
            forms.Add(value % 10 == 0 ? tens[value / 10] : $"{tens[value / 10]} {underTwenty[value % 10]}");
        }
    }
}
