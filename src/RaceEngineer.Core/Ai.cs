using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RaceEngineer.Core;

public interface IAiProvider
{
    string Name { get; }
    bool IsCloud { get; }
    Task<IntentDecision> DetectIntentAsync(string question, CancellationToken cancellationToken = default);
    Task<AiQueryPlan> PlanQueryAsync(AiQueryPlanRequest request, CancellationToken cancellationToken = default);
    Task<string> FormatAnswerAsync(AiRequest request, CancellationToken cancellationToken = default);
}

public sealed record AiStreamSentence(
    string Text,
    bool HasMore,
    double FirstTokenMilliseconds,
    double SentenceReadyMilliseconds);

public interface IStreamingAiProvider
{
    Task<AiQueryPlan> PlanQueryStreamingAsync(
        AiQueryPlanRequest request,
        Func<AiStreamSentence, ValueTask> sentenceReady,
        CancellationToken cancellationToken = default);

    Task<string> FormatAnswerStreamingAsync(
        AiRequest request,
        Func<AiStreamSentence, ValueTask> sentenceReady,
        CancellationToken cancellationToken = default);
}

public sealed class LocalTemplateAiProvider : IAiProvider
{
    private readonly LocalIntentRouter _router;
    public LocalTemplateAiProvider(LocalIntentRouter router) => _router = router;
    public string Name => "Local templates";
    public bool IsCloud => false;
    public Task<IntentDecision> DetectIntentAsync(string question, CancellationToken cancellationToken = default) => Task.FromResult(_router.Detect(question));
    public Task<AiQueryPlan> PlanQueryAsync(AiQueryPlanRequest request, CancellationToken cancellationToken = default)
    {
        var decision = _router.Detect(request.DriverQuestion);
        return Task.FromResult(new AiQueryPlan(decision.Intent, decision.PaceMode, [], null, decision.Confidence, Name,
            SelectedTools: request.AvailableTools.Keys.Take(4).ToArray()));
    }
    public Task<string> FormatAnswerAsync(AiRequest request, CancellationToken cancellationToken = default) => Task.FromResult(Format(request.ToolResult, request.Language));

    public static string Format(ToolResult result, string language = "zh-HK") =>
        Format(new AiToolResult(result.ToolName, result.Fields, result.Confidence, result.Warnings), language);

    public static string Format(AiToolResult r, string language = "zh-HK")
    {
        static double? D(AiToolResult x, string n) => x.Fields.TryGetValue(n, out var v) && v is not null ? Convert.ToDouble(v) : null;
        static int? I(AiToolResult x, string n) => D(x, n) is double v ? (int)v : null;
        if (language.StartsWith("en", StringComparison.OrdinalIgnoreCase)) return FormatEnglish(r, D, I);
        var warning = r.Confidence < .45 ? "，目前資料還不夠可靠" : "";
        return r.ToolName switch
        {
            "get_fuel_status" when D(r, "laps_remaining_baseline") is double laps => $"現有 {D(r, "fuel_liters"):0.0} 公升油，估計還可跑 {laps:0.0} 圈{warning}。",
            "get_fuel_status" => "正在收集完整油耗圈，暫時未能可靠估算剩餘圈數。",
            "get_refuel_amount" when D(r, "recommended_refuel_liters") is double amount && Text(r, "strategy") == "fill_to_capacity" => $"下次進站建議加 {amount:0.0} 公升，目標加至滿箱{warning}。",
            "get_refuel_amount" when D(r, "recommended_refuel_liters") is double amount => $"下次進站建議加 {amount:0.0} 公升，足夠完成剩餘賽程{warning}。",
            "get_refuel_amount" => "目前缺少油箱容量、可靠油耗或剩餘賽程資料，無法計算下次加油量。",
            "decide_can_finish" when Text(r, "decision") == "can_finish" => $"可以完成賽程，預計剩餘燃油 {D(r, "fuel_margin_liters"):0.0} 公升{warning}。",
            "decide_can_finish" when Text(r, "decision") == "cannot_finish" => $"現有燃油不足以完成賽程，預計短缺 {D(r, "fuel_deficit_liters"):0.0} 公升{warning}。",
            "decide_can_finish" => "目前缺少可靠油耗或剩餘圈數，無法確認能否完成賽程。",
            "decide_can_stay_out" when Text(r, "decision") == "stay_out" => $"可以多留一圈。後車距離 {D(r, "gap_behind_seconds"):0.0} 秒，預計下一圈仍有 {D(r, "predicted_gap_next_lap_seconds"):0.0} 秒{warning}。",
            "decide_can_stay_out" when Text(r, "decision") == "pit_for_fuel" => "不要多留一圈，燃油不足以安全完成下一圈。",
            "decide_can_stay_out" when Text(r, "decision") == "position_at_risk" => $"多留一圈有位置風險，後車每圈追近約 {D(r, "closing_rate_seconds_per_lap"):0.00} 秒{warning}。",
            "decide_can_stay_out" => "目前缺少可靠的後車趨勢或油耗資料，無法確認是否適合多留一圈。",
            "decide_should_pit" when Text(r, "decision") == "pit_now" => "這圈進站，燃油已到臨界範圍。",
            "decide_should_pit" when Text(r, "decision") == "already_pitting" => "你已在維修區，繼續完成目前停站。",
            "decide_should_pit" => "目前沒有可靠的維修區損失和出站交通預測，不能確認現在進站是否更好。",
            "get_session_remaining" when I(r, "session_laps_remaining") is int official => $"比賽還剩 {official} 圈。",
            "get_session_remaining" when I(r, "estimated_laps_remaining") is int estimated && D(r, "time_remaining_seconds") is > 0 and < 604800 and double remainingTime =>
                $"比賽還剩 {DurationText.Format(remainingTime, false)}，按目前圈速估算約還有 {estimated} 圈。",
            "get_session_remaining" when I(r, "estimated_laps_remaining") is int estimated => $"按剩餘時間和目前圈速估算，約還有 {estimated} 圈。",
            "get_session_remaining" when D(r, "time_remaining_seconds") is > 0 and < 604800 and double remainingTimeOnly =>
                $"比賽還剩 {DurationText.Format(remainingTimeOnly, false)}，目前尚未有可靠圈速估算剩餘圈數。",
            "get_session_remaining" => "目前沒有足夠資料估算剩餘比賽時間或圈數。",
            "get_stint_status" when I(r, "stint_laps_observed") is int stint && Is(r, "stint_start_confirmed_from_pit_exit", true) => $"這段已跑到第 {stint} 圈。",
            "get_stint_status" when I(r, "stint_laps_observed") is int observed => $"啟動後記錄了這段的 {observed} 圈；完整圈數要等下次出站後才能確認。",
            "get_stint_status" => "暫時無法確認這段已跑多少圈。",
            "get_pace_target" when r.Confidence < .45 && D(r, "target_lap_seconds") is double provisional => $"有效圈還不夠，{Lap(provisional)} 只能暫作目標參考。",
            "get_pace_target" when D(r, "target_lap_seconds") is double pace && D(r, "delta_to_target_seconds") is null => $"目標圈速 {Lap(pace)}；目前沒有可靠的上一圈比較資料。",
            "get_pace_target" when D(r, "target_lap_seconds") is double pace => $"目標圈速 {Lap(pace)}。上一圈相對目標差 {Signed(D(r, "delta_to_target_seconds"))}{warning}。",
            "get_pace_target" => "目前沒有可靠的圈速資料，暫時不能提供配速比較。",
            "get_car_ahead" when D(r, "gap_seconds") is double gap && D(r, "relative_pace_seconds_per_lap") is null => $"前車領先 {gap:0.0} 秒；暫時還不能判斷誰更快。",
            "get_car_ahead" when D(r, "gap_seconds") is double gap && Text(r, "tyre_compound_type") is string tyre => $"前車領先 {gap:0.0} 秒，使用{TyrePresentation.Chinese(tyre)}；每圈比你{Relative(D(r, "relative_pace_seconds_per_lap"))}{warning}。",
            "get_car_ahead" when D(r, "gap_seconds") is double gap => $"前車領先 {gap:0.0} 秒，每圈比你{Relative(D(r, "relative_pace_seconds_per_lap"))}{warning}。",
            "get_car_ahead" when D(r, "opponent_last_lap_seconds") is double lap && Text(r, "selection_basis") == "class_position" => $"維修區內即時差距不可靠；組別 P{I(r, "class_position")} 上一圈 {Lap(lap)}。",
            "get_car_ahead" when D(r, "opponent_last_lap_seconds") is double lap => $"維修區內即時差距不可靠；總排名 P{I(r, "overall_position")} 上一圈 {Lap(lap)}。",
            "get_car_ahead" when Is(r, "player_on_pit_road", true) => "維修區內即時差距不可靠，出站後再更新。",
            "get_car_behind" when D(r, "gap_seconds") is double gap && D(r, "relative_pace_seconds_per_lap") is null => $"後車落後 {gap:0.0} 秒；暫時還不能判斷誰更快。",
            "get_car_behind" when D(r, "gap_seconds") is double gap && Text(r, "tyre_compound_type") is string tyre => $"後車落後 {gap:0.0} 秒，使用{TyrePresentation.Chinese(tyre)}；每圈比你{Relative(D(r, "relative_pace_seconds_per_lap"))}{warning}。",
            "get_car_behind" when D(r, "gap_seconds") is double gap => $"後車落後 {gap:0.0} 秒，每圈比你{Relative(D(r, "relative_pace_seconds_per_lap"))}{warning}。",
            "get_car_behind" when D(r, "opponent_last_lap_seconds") is double lap && Text(r, "selection_basis") == "class_position" => $"維修區內即時差距不可靠；組別 P{I(r, "class_position")} 上一圈 {Lap(lap)}。",
            "get_car_behind" when D(r, "opponent_last_lap_seconds") is double lap => $"維修區內即時差距不可靠；總排名 P{I(r, "overall_position")} 上一圈 {Lap(lap)}。",
            "get_car_behind" when Is(r, "player_on_pit_road", true) => "維修區內即時差距不可靠，出站後再更新。",
            "get_relative_pace_ahead" when D(r, "opponent_gain_seconds_per_lap") is > 0 => $"前車近期每圈約快 {D(r, "opponent_gain_seconds_per_lap"):0.00} 秒{warning}。",
            "get_relative_pace_ahead" when D(r, "opponent_gain_seconds_per_lap") is double gain => $"你近期每圈約比前車快 {Math.Abs(gain):0.00} 秒{warning}。",
            "get_relative_pace_ahead" => "前車近期有效圈樣本不足，暫時無法判斷相對速度。",
            "get_relative_pace_behind" when D(r, "opponent_gain_seconds_per_lap") is > 0 => $"後車近期每圈約快 {D(r, "opponent_gain_seconds_per_lap"):0.00} 秒{warning}。",
            "get_relative_pace_behind" when D(r, "opponent_gain_seconds_per_lap") is double gain => $"你近期每圈約比後車快 {Math.Abs(gain):0.00} 秒{warning}。",
            "get_relative_pace_behind" => "後車近期有效圈樣本不足，暫時無法判斷相對速度。",
            "get_class_position" => $"目前總排名第 {I(r, "overall_position")}，組別第 {I(r, "class_position")}。",
            "get_pit_window" when I(r, "latest_lap") is int latest => (r.Fields.TryGetValue("box_now", out var b) && b is true) ? "燃油已進入臨界範圍，建議今圈入站。" : $"按剩餘燃油估算，預計最遲第 {latest} 圈進站。",
            "get_weather" when Is(r, "is_raining_on_track", true) && Is(r, "is_wet", false) && Text(r, "rain_intensity") == "light" => "賽道正在下小雨，但路面目前仍偏乾，留意抓地力快速變化。",
            "get_weather" when Is(r, "is_raining_on_track", true) && Is(r, "is_wet", false) => "賽道正在下雨，但路面目前仍偏乾，留意抓地力快速變化。",
            "get_weather" when Is(r, "is_raining_on_track", false) && Is(r, "is_wet", true) => "賽道目前沒有降雨，但路面仍然濕滑。",
            "get_weather" when Is(r, "is_raining_on_track", true) && Is(r, "is_wet", true) => "賽道正在下雨，路面已經濕滑。",
            "get_weather" when r.Fields.TryGetValue("is_wet", out var wet) && wet is true => "賽道已有濕滑訊號，降低風險並留意抓地力變化。",
            "get_weather" when r.Fields.TryGetValue("is_wet", out var dry) && dry is false => D(r, "track_temp_c") is double temperature ? $"目前賽道偏乾，賽道溫度 {temperature:0.0} 度。" : "目前賽道偏乾。",
            "get_weather" => "目前無法確認賽道乾濕狀態。",
            "get_relative_wind" => WindChinese(r),
            "compare_corners_ahead" => CornerComparisonChinese(r, true),
            "compare_corners_behind" => CornerComparisonChinese(r, false),
            "get_tyre_recommendation" when r.Fields.TryGetValue("recommended_tyre_type", out var tyre) && Equals(tyre, "wet") => "目前路面適合雨胎，進站前再確認可用胎種。",
            "get_tyre_recommendation" when r.Fields.TryGetValue("recommended_tyre_type", out var tyre) && Equals(tyre, "dry") => "目前路面適合乾胎，進站前再確認可用胎種。",
            "get_tyre_recommendation" => "目前無法可靠判斷應使用乾胎還是雨胎。",
            "compare_tyre_pace" when D(r, "comparison_faster_by_seconds_per_lap") is double faster => $"同組別使用{TyrePresentation.Chinese(Text(r, "comparison_tyre_type"))}的車，每圈比你快 {faster:0.000} 秒{warning}。",
            "compare_tyre_pace" when D(r, "comparison_pace_delta_seconds_per_lap") is double slower && slower > 0 => $"同組別使用{TyrePresentation.Chinese(Text(r, "comparison_tyre_type"))}的車，每圈比你慢 {slower:0.000} 秒{warning}。",
            "compare_tyre_pace" => "目前沒有足夠的有效圈速樣本比較不同輪胎。",
            "observe_tyre_switch_pace" when Text(r, "event_status") == "switch_observed_waiting_for_valid_lap" =>
                $"同組別 {Text(r, "first_switch_car_number") ?? Text(r, "first_switch_driver_name") ?? "車輛"} 已在第 {I(r, "switch_lap")} 圈由{TyrePresentation.Chinese(Text(r, "from_tyre_type"))}換上{TyrePresentation.Chinese(Text(r, "to_tyre_type"))}，等待首個有效圈速。",
            "observe_tyre_switch_pace" when D(r, "candidate_faster_by_seconds_per_lap") is double faster =>
                $"同組別最先換胎的是 {Text(r, "first_switch_car_number") ?? Text(r, "first_switch_driver_name") ?? "未知車輛"}，首個有效{TyrePresentation.Chinese(Text(r, "to_tyre_type"))}圈速 {Lap(D(r, "first_valid_lap_seconds")!.Value)}，目前每圈快 {faster:0.00} 秒。",
            "observe_tyre_switch_pace" when D(r, "candidate_lap_delta_seconds_per_lap") is double slower && slower > 0 =>
                $"同組別最先換胎的是 {Text(r, "first_switch_car_number") ?? Text(r, "first_switch_driver_name") ?? "未知車輛"}，首個有效{TyrePresentation.Chinese(Text(r, "to_tyre_type"))}圈速 {Lap(D(r, "first_valid_lap_seconds")!.Value)}，目前每圈慢 {slower:0.00} 秒。",
            "observe_tyre_switch_pace" when D(r, "first_valid_lap_seconds") is double lap =>
                $"同組別最先換胎的是 {Text(r, "first_switch_car_number") ?? Text(r, "first_switch_driver_name") ?? "未知車輛"}，首個有效圈速 {Lap(lap)}。",
            "observe_tyre_switch_pace" => "目前沒有觀察到符合條件的同組別換胎事件，或仍在等待有效圈速。",
            "get_repairs" => FormatRepairs(r, false),
            "get_incident_status" => IncidentQuery.Format(r, language),
            "get_top_speed" => TopSpeedQuery.Format(r, language),
            "get_brake_bias" or "get_rear_wing" or "get_vehicle_settings" => VehicleSettingsReader.Format(r, language),
            "get_session_status" => $"目前時段：{SessionTypeChinese(Text(r, "session_type"))}。" + (I(r, "current_lap") is int lap ? $"我們正在第 {lap} 圈。" : "目前圈數尚未取得。"),
            "query_class_cars" => ClassFieldQueryService.Format(r, language),
            "get_personal_sector_trend" or "get_session_debrief" => PersonalReviewFormatter.Format(r, language),
            "get_engineer_identity" => "我是你的 AI 賽道工程師，可以協助燃油策略、目標圈速、交通、位置、入站窗口、天氣、相對風向、彎道分段比較、輪胎換胎圈速和維修資訊。",
            _ => "我未能確定你的問題，請問油量、前後車、目標圈速、入站、天氣或維修。"
        };
    }
    private static string FormatEnglish(AiToolResult r, Func<AiToolResult, string, double?> d, Func<AiToolResult, string, int?> i)
    {
        var warning = r.Confidence < .45 ? " Confidence is currently low." : "";
        return r.ToolName switch
        {
            "get_fuel_status" when d(r, "laps_remaining_baseline") is double laps => $"Fuel is {d(r, "fuel_liters"):0.0} liters, estimated range {laps:0.0} laps.{warning}",
            "get_fuel_status" => "Collecting clean fuel laps; range is not reliable yet.",
            "get_refuel_amount" when d(r, "recommended_refuel_liters") is double amount && Text(r, "strategy") == "fill_to_capacity" => $"Add {amount:0.0} liters at the next stop, filling to capacity.{warning}",
            "get_refuel_amount" when d(r, "recommended_refuel_liters") is double amount => $"Add {amount:0.0} liters at the next stop to reach the finish.{warning}",
            "get_refuel_amount" => "Cannot calculate the next refuel amount until tank capacity, consumption, and remaining distance are reliable.",
            "decide_can_finish" when Text(r, "decision") == "can_finish" => $"Yes, fuel is sufficient. Expected margin {d(r, "fuel_margin_liters"):0.0} liters.{warning}",
            "decide_can_finish" when Text(r, "decision") == "cannot_finish" => $"No, fuel is short by {d(r, "fuel_deficit_liters"):0.0} liters.{warning}",
            "decide_can_finish" => "Cannot confirm the finish yet; reliable consumption or remaining laps are unavailable.",
            "decide_can_stay_out" when Text(r, "decision") == "stay_out" => $"Yes, stay out one more lap. Gap behind {d(r, "gap_behind_seconds"):0.0} seconds, predicted {d(r, "predicted_gap_next_lap_seconds"):0.0} next lap.{warning}",
            "decide_can_stay_out" when Text(r, "decision") == "pit_for_fuel" => "Do not stay out; fuel is insufficient for another safe lap.",
            "decide_can_stay_out" when Text(r, "decision") == "position_at_risk" => $"Staying out puts the position at risk. The car behind is gaining {d(r, "closing_rate_seconds_per_lap"):0.00} seconds per lap.{warning}",
            "decide_can_stay_out" => "Cannot confirm another lap; reliable rear-car trend or fuel history is unavailable.",
            "decide_should_pit" when Text(r, "decision") == "pit_now" => "Pit this lap. Fuel is at the critical limit.",
            "decide_should_pit" when Text(r, "decision") == "already_pitting" => "You are already on pit road. Complete the current stop.",
            "decide_should_pit" => "Cannot recommend pitting yet; reliable pit loss and rejoin traffic are unavailable.",
            "get_session_remaining" when i(r, "session_laps_remaining") is int official => $"{official} laps remain.",
            "get_session_remaining" when i(r, "estimated_laps_remaining") is int estimated && d(r, "time_remaining_seconds") is > 0 and < 604800 and double remainingTime =>
                $"About {estimated} laps remain ({DurationText.Format(remainingTime, true)} left), estimated from session time and current pace.",
            "get_session_remaining" when i(r, "estimated_laps_remaining") is int estimated => $"About {estimated} laps remain, estimated from session time and current pace.",
            "get_session_remaining" when d(r, "time_remaining_seconds") is > 0 and < 604800 and double remainingTimeOnly =>
                $"{DurationText.Format(remainingTimeOnly, true)} remain; lap-count estimate is unavailable.",
            "get_session_remaining" => "Remaining race time and distance are currently unavailable.",
            "get_stint_status" when i(r, "stint_laps_observed") is int stint && Is(r, "stint_start_confirmed_from_pit_exit", true) => $"This is lap {stint} of the current stint.",
            "get_stint_status" when i(r, "stint_laps_observed") is int observed => $"I have observed {observed} laps of this stint since startup; full counting starts after the next pit exit.",
            "get_stint_status" => "Current stint length is unavailable.",
            "get_pace_target" when d(r, "target_lap_seconds") is double pace && d(r, "delta_to_target_seconds") is null => $"Target lap {LapEnglish(pace)}. Last-lap comparison unavailable.",
            "get_pace_target" when d(r, "target_lap_seconds") is double pace => $"Target lap {LapEnglish(pace)}. Delta to target {SignedEnglish(d(r, "delta_to_target_seconds"))}.{warning}",
            "get_pace_target" => "Reliable lap-time data is unavailable; I can't compare pace yet.",
            "get_car_ahead" when d(r, "gap_seconds") is double gap && Text(r, "tyre_compound_type") is string tyre => $"Car ahead is {gap:0.0} seconds away on {tyre} tyres, {RelativeEnglish(d(r, "relative_pace_seconds_per_lap"))} per lap.{warning}",
            "get_car_ahead" when d(r, "gap_seconds") is double gap => $"Car ahead is {gap:0.0} seconds away, {RelativeEnglish(d(r, "relative_pace_seconds_per_lap"))} per lap.{warning}",
            "get_car_ahead" when d(r, "opponent_last_lap_seconds") is double lap && Text(r, "selection_basis") == "class_position" => $"Live gap is unreliable in the pit lane. Class P{i(r, "class_position")}'s last lap was {LapEnglish(lap)}.",
            "get_car_ahead" when d(r, "opponent_last_lap_seconds") is double lap => $"Live gap is unreliable in the pit lane. Overall P{i(r, "overall_position")}'s last lap was {LapEnglish(lap)}.",
            "get_car_ahead" when Is(r, "player_on_pit_road", true) => "Live gap is unreliable in the pit lane. I'll update you after pit exit.",
            "get_car_behind" when d(r, "gap_seconds") is double gap && Text(r, "tyre_compound_type") is string tyre => $"Car behind is {gap:0.0} seconds back on {tyre} tyres, {RelativeEnglish(d(r, "relative_pace_seconds_per_lap"))} per lap.{warning}",
            "get_car_behind" when d(r, "gap_seconds") is double gap => $"Car behind is {gap:0.0} seconds back, {RelativeEnglish(d(r, "relative_pace_seconds_per_lap"))} per lap.{warning}",
            "get_car_behind" when d(r, "opponent_last_lap_seconds") is double lap && Text(r, "selection_basis") == "class_position" => $"Live gap is unreliable in the pit lane. Class P{i(r, "class_position")}'s last lap was {LapEnglish(lap)}.",
            "get_car_behind" when d(r, "opponent_last_lap_seconds") is double lap => $"Live gap is unreliable in the pit lane. Overall P{i(r, "overall_position")}'s last lap was {LapEnglish(lap)}.",
            "get_car_behind" when Is(r, "player_on_pit_road", true) => "Live gap is unreliable in the pit lane. I'll update you after pit exit.",
            "get_relative_pace_ahead" when d(r, "opponent_gain_seconds_per_lap") is > 0 => $"The car ahead has been about {d(r, "opponent_gain_seconds_per_lap"):0.00} seconds per lap faster.{warning}",
            "get_relative_pace_ahead" when d(r, "opponent_gain_seconds_per_lap") is double gain => $"You have been about {Math.Abs(gain):0.00} seconds per lap faster than the car ahead.{warning}",
            "get_relative_pace_ahead" => "Not enough recent clean laps to judge the car ahead's pace.",
            "get_relative_pace_behind" when d(r, "opponent_gain_seconds_per_lap") is > 0 => $"The car behind has been about {d(r, "opponent_gain_seconds_per_lap"):0.00} seconds per lap faster.{warning}",
            "get_relative_pace_behind" when d(r, "opponent_gain_seconds_per_lap") is double gain => $"You have been about {Math.Abs(gain):0.00} seconds per lap faster than the car behind.{warning}",
            "get_relative_pace_behind" => "Not enough recent clean laps to judge the car behind's pace.",
            "get_class_position" => $"Overall position {i(r, "overall_position")}, class position {i(r, "class_position")}.",
            "get_pit_window" when i(r, "latest_lap") is int latest => r.Fields.TryGetValue("box_now", out var box) && box is true ? "Fuel is critical. Box this lap." : $"Based on fuel range, plan to pit by lap {latest}.",
            "get_weather" when Is(r, "is_raining_on_track", true) && Is(r, "is_wet", false) && Text(r, "rain_intensity") == "light" => "Light rain on track, but the surface is still mostly dry. Expect grip to change quickly.",
            "get_weather" when Is(r, "is_raining_on_track", true) && Is(r, "is_wet", false) => "It is raining on track, but the surface is still mostly dry. Expect grip to change quickly.",
            "get_weather" when Is(r, "is_raining_on_track", false) && Is(r, "is_wet", true) => "It is not raining on track, but the surface remains wet.",
            "get_weather" when Is(r, "is_raining_on_track", true) && Is(r, "is_wet", true) => "It is raining on track and the surface is wet.",
            "get_weather" when r.Fields.TryGetValue("is_wet", out var wet) && wet is true => "The track is showing wet conditions. Reduce risk and monitor grip.",
            "get_weather" when r.Fields.TryGetValue("is_wet", out var dry) && dry is false => d(r, "track_temp_c") is double temperature ? $"The track is dry, track temperature {temperature:0.0} degrees." : "The track is currently dry.",
            "get_weather" => "Track wetness is currently unknown.",
            "get_relative_wind" => WindEnglish(r),
            "compare_corners_ahead" => CornerComparisonEnglish(r, true),
            "compare_corners_behind" => CornerComparisonEnglish(r, false),
            "get_tyre_recommendation" when r.Fields.TryGetValue("recommended_tyre_type", out var tyre) && Equals(tyre, "wet") => "Wet tyres are recommended for the current track state. Confirm the available compound before the stop.",
            "get_tyre_recommendation" when r.Fields.TryGetValue("recommended_tyre_type", out var tyre) && Equals(tyre, "dry") => "Dry tyres are recommended for the current track state. Confirm the available compound before the stop.",
            "get_tyre_recommendation" => "There is not enough track-state data to recommend dry or wet tyres.",
            "compare_tyre_pace" when d(r, "comparison_faster_by_seconds_per_lap") is double faster => $"Same-class cars on {Text(r, "comparison_tyre_type")} tyres are about {faster:0.000} seconds faster per lap.{warning}",
            "compare_tyre_pace" when d(r, "comparison_pace_delta_seconds_per_lap") is double slower && slower > 0 => $"Same-class cars on {Text(r, "comparison_tyre_type")} tyres are about {slower:0.000} seconds slower per lap.{warning}",
            "compare_tyre_pace" => "There are not enough valid laps to compare tyre pace.",
            "observe_tyre_switch_pace" when Text(r, "event_status") == "switch_observed_waiting_for_valid_lap" =>
                $"The first same-class car switched from {Text(r, "from_tyre_type") ?? "unknown"} to {Text(r, "to_tyre_type") ?? "unknown"} tyres on lap {i(r, "switch_lap")}; waiting for a valid lap.",
            "observe_tyre_switch_pace" when d(r, "candidate_faster_by_seconds_per_lap") is double faster && d(r, "first_valid_lap_seconds") is double lap =>
                $"{Text(r, "first_switch_car_number") ?? Text(r, "first_switch_driver_name") ?? "The first same-class car"} switched to {Text(r, "to_tyre_type") ?? "the new tyres"}; first valid lap {LapEnglish(lap)}, {faster:0.00} seconds faster per lap.{warning}",
            "observe_tyre_switch_pace" when d(r, "candidate_lap_delta_seconds_per_lap") is double slower && slower > 0 && d(r, "first_valid_lap_seconds") is double lap =>
                $"{Text(r, "first_switch_car_number") ?? Text(r, "first_switch_driver_name") ?? "The first same-class car"} switched to {Text(r, "to_tyre_type") ?? "the new tyres"}; first valid lap {LapEnglish(lap)}, {slower:0.00} seconds slower per lap.{warning}",
            "observe_tyre_switch_pace" when d(r, "first_valid_lap_seconds") is double lap =>
                $"The first same-class car switched to {Text(r, "to_tyre_type") ?? "the new tyres"}; first valid lap {LapEnglish(lap)}.",
            "observe_tyre_switch_pace" => "No matching same-class tyre switch has been observed, or a valid post-stop lap is not available yet.",
            "get_repairs" => FormatRepairs(r, true),
            "get_incident_status" => IncidentQuery.Format(r, "en"),
            "get_top_speed" => TopSpeedQuery.Format(r, "en"),
            "get_brake_bias" or "get_rear_wing" or "get_vehicle_settings" => VehicleSettingsReader.Format(r, "en"),
            "get_session_status" => $"Current session: {Text(r, "session_type")}. " + (i(r, "current_lap") is int lap ? $"We are on lap {lap}." : "Current lap unavailable."),
            "query_class_cars" => ClassFieldQueryService.Format(r, "en"),
            "get_personal_sector_trend" or "get_session_debrief" => PersonalReviewFormatter.Format(r, "en"),
            "get_engineer_identity" => "I'm your AI race engineer. I can help with fuel strategy, pace targets, traffic, positions, pit windows, weather, relative wind, session corner comparisons, tyre-switch pace, and repairs.",
            _ => "I did not understand. Ask about fuel, traffic, target pace, pit window, weather, or repairs."
        };
    }
    private static string FormatRepairs(AiToolResult r, bool english)
    {
        if (Is(r, "required_needed", true))
            return Number(r, "required_seconds") is double seconds
                ? english ? $"Required repairs have {seconds:0} seconds remaining." : $"必要維修剩餘 {seconds:0} 秒。"
                : english ? "Required repairs are needed. Repair time is not available yet." : "車輛需要必要維修，目前尚未取得維修時間。";
        if (Is(r, "optional_needed", true))
            return Number(r, "optional_seconds") is double optionalSeconds
                ? english ? $"Optional repairs have {optionalSeconds:0} seconds remaining." : $"可選維修剩餘 {optionalSeconds:0} 秒。"
                : english ? "Optional repairs are needed. Repair time is not available yet." : "車輛需要可選維修，目前尚未取得維修時間。";
        if (Is(r, "required_needed", false) && Is(r, "optional_needed", false))
            return english ? "No required or optional repairs reported." : "目前未報告必要或可選維修需求。";
        return english ? "Damage and repair-time telemetry is currently unavailable." : "目前沒有完整的車損或維修資料。";
    }

    private static string Lap(double seconds) => $"{(int)(seconds / 60)} 分 {seconds % 60:00.0} 秒";
    private static string LapEnglish(double seconds) => $"{(int)(seconds / 60)}:{seconds % 60:00.0}";
    private static string Signed(double? seconds) => seconds is null ? "未知" : seconds >= 0 ? $"慢 {seconds:0.00} 秒" : $"快 {-seconds:0.00} 秒";
    private static string Relative(double? delta) => delta is null ? "資料不足" : delta < 0 ? $"快 {-delta:0.00} 秒" : $"慢 {delta:0.00} 秒";
    private static string SignedEnglish(double? seconds) => seconds is null ? "unknown" : seconds >= 0 ? $"{seconds:0.00} seconds slow" : $"{-seconds:0.00} seconds fast";
    private static string RelativeEnglish(double? delta) => delta is null ? "relative pace unavailable" : delta < 0 ? $"{-delta:0.00} seconds faster" : $"{delta:0.00} seconds slower";
    private static string WindChinese(AiToolResult result) => (Text(result, "relative_wind"), Text(result, "wind_strength")) switch
    {
        ("calm", _) => "目前風勢很弱，暫時沒有明顯影響。",
        ("headwind", "strong") => "目前是強逆風，直路尾速會受影響，尾流價值更高。",
        ("headwind", _) => "目前是逆風，直路尾速可能略受影響。",
        ("tailwind", "strong") => "目前是強順風，制動區要預留更多餘量。",
        ("tailwind", _) => "目前是順風，留意制動點可能比平常更早。",
        ("crosswind_from_left", "strong") => "目前有強烈左側來風，車輛可能向右偏移，保持輸入平順。",
        ("crosswind_from_left", _) => "目前有左側來風，留意車輛向右偏移。",
        ("crosswind_from_right", "strong") => "目前有強烈右側來風，車輛可能向左偏移，保持輸入平順。",
        ("crosswind_from_right", _) => "目前有右側來風，留意車輛向左偏移。",
        _ => "目前無法可靠判斷車輛相對風向。"
    };
    private static string WindEnglish(AiToolResult result) => (Text(result, "relative_wind"), Text(result, "wind_strength")) switch
    {
        ("calm", _) => "Wind is weak with no significant effect right now.",
        ("headwind", "strong") => "Strong headwind. Expect lower top speed and greater slipstream value.",
        ("headwind", _) => "Headwind currently. Expect a small reduction in straight-line speed.",
        ("tailwind", "strong") => "Strong tailwind. Leave extra margin in the braking zone.",
        ("tailwind", _) => "Tailwind currently. The braking point may need to be slightly earlier.",
        ("crosswind_from_left", "strong") => "Strong crosswind from the left. Expect the car to drift right and keep inputs smooth.",
        ("crosswind_from_left", _) => "Crosswind from the left. Watch for the car drifting right.",
        ("crosswind_from_right", "strong") => "Strong crosswind from the right. Expect the car to drift left and keep inputs smooth.",
        ("crosswind_from_right", _) => "Crosswind from the right. Watch for the car drifting left.",
        _ => "Relative wind is unavailable right now."
    };
    private static string CornerComparisonChinese(AiToolResult result, bool ahead)
    {
        if (Text(result, "status") == "official_sector_fallback")
            return $"後車在最近有效的第 {Number(result, "sector_number"):0} 計時段快了 {Number(result, "sector_gain_seconds"):0.00} 秒，還不能細分到哪個彎。";
        var requested = Text(result, "requested_corner_name");
        var difference = Number(result, "requested_corner_difference_seconds");
        if (Text(result, "status") == "telemetry_stale") return "遙測資料已過期，暫時不能比較彎道。";
        if (Text(result, "status") == "track_landmarks_unavailable") return "目前沒有這條賽道的彎道資料，暫時無法比較。";
        if (Text(result, "status") == "requested_corner_unavailable") return "目前沒有這個彎的資料，暫時無法比較。";
        if (Text(result, "status") == "collecting") return requested is null
            ? "正在收集你和對手的完整彎道分段，完成有效樣本後再比較。"
            : $"正在收集你和對手的 {requested} 分段，完成有效樣本後再比較。";
        if (Text(result, "status") == "opponent_unavailable") return ahead ? "目前沒有可靠的同組別前車可比較。" : "目前沒有可靠的同組別後車可比較。";
        if (Text(result, "status") == "requested_corner_slower" && requested is not null && difference is not null)
            return $"{(ahead ? "前車" : "後車")}在 {requested} 比你慢 {difference:0.00} 秒。";
        if (Text(result, "status") == "requested_corner_similar" && requested is not null)
            return $"{requested} 的差距不到 0.15 秒，目前速度相近。";
        if (Text(result, "status") == "no_faster_landmark") return ahead ? "目前樣本中，前車沒有任何彎道明顯比你快。" : "目前樣本中，後車沒有任何彎道明顯比你快。";
        var parts = Enumerable.Range(1, 3).Select(index =>
        {
            var name = Text(result, $"faster_corner_{index}_name");
            var delta = Number(result, $"faster_corner_{index}_delta_seconds");
            return name is null || delta is null ? null : $"{name} 快 {delta:0.00} 秒";
        }).Where(value => value is not null).ToArray();
        return parts.Length == 0 ? "目前還沒有足夠的彎道比較資料。" : $"{(ahead ? "前車" : "後車")}在 {string.Join("，", parts)}。";
    }
    private static string SessionTypeChinese(string? type) => type?.ToLowerInvariant() switch
    {
        "lone qualify" => "單車排位賽", "open qualify" or "qualify" => "排位賽",
        "race" => "正賽", "practice" => "練習賽", "warmup" => "熱身",
        null or "unknown" or "" => "尚未確認", _ => type
    };

    private static string CornerComparisonEnglish(AiToolResult result, bool ahead)
    {
        if (Text(result, "status") == "official_sector_fallback")
            return $"The car behind gained {Number(result, "sector_gain_seconds"):0.00} seconds through the latest valid Sector {Number(result, "sector_number"):0}. I can't pinpoint the corner yet.";
        if (Text(result, "status") == "telemetry_stale") return "Telemetry is stale; corner comparison is unavailable right now.";
        var requested = Text(result, "requested_corner_name");
        var difference = Number(result, "requested_corner_difference_seconds");
        if (Text(result, "status") == "track_landmarks_unavailable") return "No corner landmark data is available for this layout.";
        if (Text(result, "status") == "requested_corner_unavailable") return "That turn is not available in the current track mapping.";
        if (Text(result, "status") == "collecting") return requested is null
            ? "Collecting complete corner segments for both cars. I'll compare them once the samples are valid."
            : $"Collecting complete {requested} segments for both cars.";
        if (Text(result, "status") == "opponent_unavailable") return ahead ? "No reliable same-class car ahead is available to compare." : "No reliable same-class car behind is available to compare.";
        if (Text(result, "status") == "requested_corner_slower" && requested is not null && difference is not null)
            return $"The car {(ahead ? "ahead" : "behind")} is {difference:0.00} seconds slower through {requested}.";
        if (Text(result, "status") == "requested_corner_similar" && requested is not null)
            return $"The gap through {requested} is under 0.15 seconds; the pace is similar.";
        if (Text(result, "status") == "no_faster_landmark") return ahead ? "The car ahead is not clearly faster through any sampled corner." : "The car behind is not clearly faster through any sampled corner.";
        var parts = Enumerable.Range(1, 3).Select(index =>
        {
            var name = Text(result, $"faster_corner_{index}_name");
            var delta = Number(result, $"faster_corner_{index}_delta_seconds");
            return name is null || delta is null ? null : $"{name}, {delta:0.00} seconds faster";
        }).Where(value => value is not null).ToArray();
        return parts.Length == 0 ? "Corner comparison data is not ready yet." : $"The car {(ahead ? "ahead" : "behind")} is faster at {string.Join("; ", parts)}.";
    }
    private static double? Number(AiToolResult result, string field) =>
        result.Fields.TryGetValue(field, out var value) && value is not null ? Convert.ToDouble(value) : null;
    private static bool Is(AiToolResult result, string field, bool value) =>
        result.Fields.TryGetValue(field, out var actual) && actual is bool boolean && boolean == value;
    private static string? Text(AiToolResult result, string field) =>
        result.Fields.TryGetValue(field, out var value) ? value?.ToString() : null;
}

public sealed class OpenAiCompatibleProvider : IAiProvider, IStreamingAiProvider, IRaceQueryProvider
{
    public async Task<string> QueryRaceAsync(string instructions, string request, CancellationToken cancellationToken)
    {
        var response=await CompleteAsync(instructions, request, QueryPlanTokenBudget, cancellationToken);
        if (response.FinishReason is "length" or "content_filter") throw new InvalidDataException("Incomplete query response.");
        return response.Content;
    }

    private const int IntentTokenBudget = 256;
    private const int QueryPlanTokenBudget = 1024;
    private const int WordingTokenBudget = 1024;
    private sealed record CompletionResult(
        string Content,
        string FinishReason,
        int? PromptTokens,
        int? CompletionTokens,
        double? FirstTokenMilliseconds = null,
        double? FirstSentenceMilliseconds = null);
    private readonly HttpClient _http;
    private readonly EngineerSettings _settings;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    public OpenAiCompatibleProvider(HttpClient http, EngineerSettings settings)
    {
        _http = http; _settings = settings;
    }
    public string Name => _settings.Provider + ": " + _settings.Model;
    public bool IsCloud => !_settings.BaseUrl.Contains("localhost", StringComparison.OrdinalIgnoreCase) && !_settings.BaseUrl.Contains("127.0.0.1");

    public async Task<IntentDecision> DetectIntentAsync(string question, CancellationToken cancellationToken = default)
    {
        var system = "Classify a race driver's question. Reply ONLY JSON with intent and paceMode. Allowed intents: " +
            string.Join(',', Enum.GetNames<EngineerIntent>()) + ". paceMode: Push, Race, Save or null. Never calculate telemetry.";
        var content = (await CompleteAsync(system, question, IntentTokenBudget, cancellationToken)).Content;
        try
        {
            using var doc = JsonDocument.Parse(ExtractJson(content));
            var root = doc.RootElement;
            var intent = TryReadEnum(root, "intent", out EngineerIntent parsedIntent)
                ? parsedIntent
                : EngineerIntent.Unknown;
            var mode = TryReadEnum(root, "paceMode", out PaceMode parsedMode)
                ? parsedMode
                : (PaceMode?)null;
            return new(intent, mode, intent == EngineerIntent.Unknown ? .2 : .75, Name);
        }
        catch { return new(EngineerIntent.Unknown, null, 0, Name); }
    }

    public Task<AiQueryPlan> PlanQueryAsync(AiQueryPlanRequest request, CancellationToken cancellationToken = default) =>
        PlanQueryCoreAsync(request, null, cancellationToken);

    public Task<AiQueryPlan> PlanQueryStreamingAsync(
        AiQueryPlanRequest request,
        Func<AiStreamSentence, ValueTask> sentenceReady,
        CancellationToken cancellationToken = default) =>
        PlanQueryCoreAsync(request, sentenceReady, cancellationToken);

    private async Task<AiQueryPlan> PlanQueryCoreAsync(
        AiQueryPlanRequest request,
        Func<AiStreamSentence, ValueTask>? sentenceReady,
        CancellationToken cancellationToken)
    {
        if (TryMapIntentAlias(request.LocalIntentHint, out var locallyResolvedIntent) &&
            request.AvailableTools.Count == 1 &&
            locallyResolvedIntent is not EngineerIntent.Unknown and not EngineerIntent.ClassFieldQuery)
        {
            var directSystem = RadioReplyStyle.ForLanguage(request.Language) + DriverActionFollowUpPolicy.Prompt +
                $"The app has already classified this driver question as {locallyResolvedIntent}; do not classify it again. " +
                "Return only the final spoken answer, with no JSON, Markdown, labels, or explanation. Use one or two short race-radio sentences. " +
                "Use only availableTools for race facts. raceContext is background only and its numbers must not be spoken. " +
                "For brake_bias and rear_wing, report the supplied read-only value. A value_source of setup must be described as the loaded setup. rear_wing_setting is a slot/adjustment, never an angle; only rear_wing_degrees permits degrees. Do not recommend changing settings. " +
                "If availableTools contains recommended_action, decision, recommended_refuel_liters, or strategy, preserve that local conclusion exactly. A refuel-amount query does not authorize an immediate pit call. " +
                "Answer the requested conclusion, not merely a related available fact. If the requested trend, comparison, damage state, or decision is missing or a warning says it is still being collected or unavailable, say that it cannot be confirmed; do not turn missing repair data into a pit call. " +
                "allowedNumbers contains the only permitted spoken representations of telemetry numbers. Every number must copy one complete acceptedForms value exactly. " +
                "For lap times, use only the M:SS.mmm accepted form; never state a lap time as total seconds. " +
                "For relative pace, never speak a signed value. State the absolute difference followed by faster or slower per lap. " +
                "Use Arabic digits only; never spell a number as a word, estimate it, round it, calculate it, or say phrases such as 'two tenths'. If allowedNumbers is empty, use no numbers.";
            var directCompletion = await CompleteAsync(directSystem, JsonSerializer.Serialize(request, Json),
                QueryPlanTokenBudget, cancellationToken, sentenceReady: sentenceReady);
            return new(locallyResolvedIntent, null, [], ExtractDirectAnswer(directCompletion.Content), .8, Name,
                directCompletion.Content, null, directCompletion.FinishReason,
                directCompletion.PromptTokens, directCompletion.CompletionTokens,
                directCompletion.FirstTokenMilliseconds, directCompletion.FirstSentenceMilliseconds,
                request.AvailableTools.Keys.Take(4).ToArray());
        }

        var system = RadioReplyStyle.ForLanguage(request.Language) + DriverActionFollowUpPolicy.Prompt +
            "Interpret a race driver's possibly mistranscribed question and return ONLY JSON. " +
            "If clarificationCandidates is present, the car reference is unresolved: do not guess a car or answer facts. Return a clarification using exactly those candidate label/toolKey pairs. " +
            "If the intended read-only tool is genuinely ambiguous and conversationContext cannot resolve it, return intent Unknown, answer null, selectedTools [], usedCars [], and clarification {question, options:[{label,toolKey},{label,toolKey}]}. " +
            "Ask exactly one short question in the requested language, speaking the alternatives explicitly (not merely Which car?). Offer two or three distinct existing availableTools keys with short spoken labels. Do not include race facts, numbers, commands, or confirmation/yes/no options. " +
            "For example an unresolved he/that car comparison can ask car ahead or car behind, with relative_pace_ahead and relative_pace_behind. Preserve the requested metric when offering alternatives. " +
            "Do not clarify merely because data is missing, confidence is low, or multiple tools are needed: state missing data or select all requested tools instead. Do not clarify an already resolved topic. Unsupported best-lap data must not be replaced with last-lap data. " +
            "Answer every driver question directly. availableTools contains locally derived fuel, pace, recent relative pace, traffic, position, pit, weather, relative-wind, session corner-segment comparison, tyre recommendation, tyre-switch pace, decision and repair facts; sameClassCars contains the complete compact same-class field. " +
            "brake_bias and rear_wing are read-only settings for our own car. Use BrakeBias or RearWing respectively. Report value_source setup as the loaded setup, not live telemetry. rear_wing_setting is a slot or adjustment, never degrees; only rear_wing_degrees is an angle. Missing values are unavailable, not zero. Never recommend or execute setup changes. " +
            "allowedIntents contains the only valid intent strings for this request. Copy exactly one complete value from allowedIntents into intent; never add Query, Get, Tool, or another prefix or suffix. For example, return Weather rather than WeatherQuery, and ClassPosition rather than GetClassPosition. " +
            "Distinguish direct queries from decisions. Questions using can, should, will, worth, stay out, or pit strategy must select CanFinish, CanStayOut, or ShouldPit when appropriate, rather than a single fact query. Defensive choices belong entirely to the driver: for any defend, cover, protect-position, or defensive-line question, select RelativePaceBehind and report only rear-car facts; never recommend whether, where, or how to defend. The selected decision tool's decision, reasons and missing_inputs are authoritative. " +
            "conversationContext contains only recent topic and target references, never reusable race numbers. Use it to resolve pronouns, omitted subjects and follow-up comparisons such as he, him, that car, what about P12, or what should I do now. For a ClassFieldQuery follow-up that asks how a newly named car compares with he, him, that car, or the previous car, usedCars must include both the newly named car and conversationContext's most recent targetCarIndex, with the same requested comparison metrics for both. Ignore context when the current question clearly changes topic. Always take current facts from availableTools or sameClassCars. " +
            "For ordinary fuel, pace, relative-pace, traffic, position, pit, weather, relative-wind, corner-segment, tyre recommendation, tyre-switch pace, decision, repair or identity questions, choose the best primary EngineerIntent and return an empty usedCars array. " +
            "Distinguish the requested horizon: delaying the next stop by one lap is CanStayOut, not CanFinish (reaching the race finish). Asking whether the car behind is closing, gaining, or coming back at us requires RelativePaceBehind, not merely its current gap. A mirror/rear-view reference means the car behind, not an unidentified car. " +
            "requiredTools lists locally determined dimensions that the driver explicitly requested. For every non-ClassFieldQuery response, selectedTools must contain every exact requiredTools key, and answer must directly cover each one. Do not replace relative pace with only the opponent's last lap. " +
            "selectedTools may contain one to four exact keys from availableTools. Include every local tool whose facts are materially needed to answer a compound question, but do not select merely related tools that the driver did not ask about. Never invent a tool key. For a simple question, select only one tool. " +
            "For a current situation report choose SituationReport with situation_report, not SessionDebrief. Its selected_events were scored locally: phrase only those selected events; never choose events, calculate facts or add pit actions outside allowed_pit_actions. SessionDebrief is a retrospective, not a current situation update. " +
            "When localIntentHint is supplied, classification is already resolved: copy that exact EngineerIntent name. You may select additional tools needed for a compound question, but do not reclassify its primary intent. Do not return a tool name such as get_car_ahead as intent. " +
            "Use ClassFieldQuery only when the driver explicitly identifies a class leader, P-position, car number, driver name, fastest car, all cars, or two or more specifically identified cars. A generic car ahead or car behind question must use CarAhead, CarBehind, RelativePaceAhead, RelativePaceBehind, CornersAhead, or CornersBehind with the corresponding availableTools; it is not a ClassFieldQuery. " +
            "For ClassFieldQuery, put each selected car and the facts used for that car in usedCars. Select at most three carIndex values, only from sameClassCars, and use only supplied allowedMetrics. " +
            "Use classPosition, not overallPosition, for class questions. A null lastLapSeconds is unavailable. " +
            "For a gap between two explicitly identified cars, select exactly those two cars with class_position and gap_between_selected_cars, and set answer to null. The app calculates and words that pairwise gap locally; never subtract gapToPlayer values or put a calculated pairwise gap in answer. " +
            "For other ClassFieldQuery requests, answer the driver's actual question directly from sameClassCars without calculating new race numbers. " +
            "Match the driver's way of identifying each car: use P plus classPosition when they asked by P-position, use # plus carNumber when they asked by car number, and use driverName when they asked by name or who is driving. Include class_position, car_number, or driver_name in that car's metrics when the answer uses that identifier. Do not volunteer a driver name when a position or car number is the requested reference. " +
            "Use one concise spoken identifier per car and preserve the driver's reference style. Treat class leader and P1, P-position and class position, car number and #number, and car ahead or behind and its direction as equivalent identifiers. An answer containing two equivalent identifiers for the same car is invalid. Before returning, inspect every car reference and delete all equivalent identifiers after the first one; do not speak a raw identity field label merely because that metric was supplied for validation. Add a second identifier only when it is necessary to distinguish otherwise ambiguous cars. This is a general redundancy rule, not a fixed sentence template. " +
            "Write lap times as M:SS.mmm, not as total seconds. " +
            "Corner comparison deltas measure only the named corner segment. Never describe a corner delta as per lap. " +
            "Except for the locally worded gap_between_selected_cars case, write a natural short radio answer in the app's requested language in answer for every intent, under two short sentences. Do not use placeholders or templates. Use only availableTools, raceContext and sameClassCars; do not invent missing data. " +
            "allowedNumbers contains the only permitted spoken representations of telemetry numbers. Every number in answer must copy one complete acceptedForms value exactly. For lap times, use only M:SS.mmm; never total seconds. Use Arabic digits for every number; never spell numbers as words, estimate, round, or say phrases such as 'two tenths'. If allowedNumbers is empty, use no numbers. " +
            "For relative pace, never output a plus or minus sign. Speak the absolute accepted value and explicitly say faster or slower per lap. " +
            "For ClassFieldQuery, selectedTools must be empty because usedCars and metrics select the local facts. " +
            "personal_sector_trend compares valid samples through the same sector on three consecutive completed player laps, not an opponent comparison or a cause of the loss. session_debrief summarizes only the recorded window; observed positions are not official grid or finishing positions, and clean-lap statistics cover at most the latest 50 completed laps. " +
            "For every non-ClassFieldQuery response, selectedTools must include the availableTools key that directly corresponds to the primary intent. Additional selectedTools are permitted only when their facts are needed to answer the same compound question. " +
            "Return one JSON object with these fields: intent (one exact allowedIntents value, or Unknown only for clarification), paceMode (Push, Race, Save, or null), selectedTools (zero to four exact availableTools keys), usedCars (zero to three objects, each with carIndex and metrics), answer (the final spoken reply, or null for clarification and gap_between_selected_cars), confidence (a number from 0 to 1), and optional clarification (otherwise omit it).";
        var completion = await CompleteAsync(system, JsonSerializer.Serialize(request, Json), QueryPlanTokenBudget, cancellationToken);
        var content = completion.Content;
        try
        {
            using var doc = JsonDocument.Parse(ExtractJson(content));
            var root = doc.RootElement;
            var intent = TryReadEnum(root, "intent", out EngineerIntent parsedIntent) ||
                         TryReadEnum(root, "primaryIntent", out parsedIntent)
                ? parsedIntent : EngineerIntent.Unknown;
            var pace = TryReadEnum(root, "paceMode", out PaceMode parsedPace)
                ? parsedPace
                : (PaceMode?)null;
            var usedCars = ParseUsedCars(root);
            var selectedTools = ParseSelectedTools(root);
            AiClarification? clarification = null;
            if (TryGetPropertyIgnoreCase(root, "clarification", out var clarify) && clarify.ValueKind == JsonValueKind.Object)
            {
                var clarifyQuestion = GetPropertyIgnoreCase(clarify, "question").GetString();
                var options = GetPropertyIgnoreCase(clarify, "options").EnumerateArray()
                    .Select(option => new AiClarificationOption(GetPropertyIgnoreCase(option, "label").GetString()!,
                        GetPropertyIgnoreCase(option, "toolKey").GetString()!)).ToArray();
                clarification = new(clarifyQuestion!, options);
            }
            var answer = TryGetPropertyIgnoreCase(root, "answer", out var answerValue) && answerValue.ValueKind == JsonValueKind.String
                ? answerValue.GetString() : null;
            var confidence = TryGetPropertyIgnoreCase(root, "confidence", out var confidenceValue) && confidenceValue.TryGetDouble(out var parsedConfidence)
                ? Math.Clamp(parsedConfidence, 0, 1) : intent == EngineerIntent.Unknown ? .2 : .75;
            return new(intent, pace, usedCars, answer, confidence, Name, content,
                intent == EngineerIntent.Unknown && clarification is null ? "The provider intent was not recognised by the app schema." : null,
                completion.FinishReason, completion.PromptTokens, completion.CompletionTokens,
                completion.FirstTokenMilliseconds, completion.FirstSentenceMilliseconds, selectedTools, clarification);
        }
        catch (Exception ex)
        {
            return new(EngineerIntent.Unknown, null, [], null, 0, Name, content,
                $"Provider response was not valid query-plan JSON: {ex.Message}",
                completion.FinishReason, completion.PromptTokens, completion.CompletionTokens,
                completion.FirstTokenMilliseconds, completion.FirstSentenceMilliseconds);
        }
    }

    private static IReadOnlyList<AiCarFactSelection> ParseUsedCars(JsonElement root)
    {
        if (TryGetPropertyIgnoreCase(root, "usedCars", out var carsValue) && carsValue.ValueKind == JsonValueKind.Array)
            return carsValue.EnumerateArray()
                .Where(car => car.ValueKind == JsonValueKind.Object && TryGetPropertyIgnoreCase(car, "carIndex", out var index) && index.TryGetInt32(out _))
                .Select(car => new AiCarFactSelection(
                    GetPropertyIgnoreCase(car, "carIndex").GetInt32(),
                    ParseMetricNames(car)))
                .GroupBy(car => car.CarIndex)
                .Select(group => new AiCarFactSelection(group.Key, group.SelectMany(car => car.Metrics).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()))
                .Take(3)
                .ToArray();

        // Schema 1.1 compatibility while an existing Poe bot prompt is being updated.
        var legacyMetrics = TryGetPropertyIgnoreCase(root, "metrics", out var metricsValue) && metricsValue.ValueKind == JsonValueKind.Array
            ? metricsValue.EnumerateArray().Where(value => value.ValueKind == JsonValueKind.String).Select(value => value.GetString()!).ToArray()
            : [];
        return TryGetPropertyIgnoreCase(root, "selectedCarIndexes", out var indexesValue) && indexesValue.ValueKind == JsonValueKind.Array
            ? indexesValue.EnumerateArray().Where(value => value.TryGetInt32(out _)).Select(value => value.GetInt32())
                .Distinct().Take(3).Select(index => new AiCarFactSelection(index, legacyMetrics)).ToArray()
            : [];
    }

    private static IReadOnlyList<string> ParseSelectedTools(JsonElement root)
    {
        if (!TryGetPropertyIgnoreCase(root, "selectedTools", out var tools) || tools.ValueKind != JsonValueKind.Array)
            return [];
        return tools.EnumerateArray()
            .Where(value => value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()))
            .Select(value => value.GetString()!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(4)
            .ToArray();
    }

    private static IReadOnlyList<string> ParseMetricNames(JsonElement car)
    {
        if (!TryGetPropertyIgnoreCase(car, "metrics", out var metrics)) return [];
        if (metrics.ValueKind == JsonValueKind.Array)
            return metrics.EnumerateArray().Where(value => value.ValueKind == JsonValueKind.String)
                .Select(value => value.GetString()!).ToArray();
        // Compatibility with Poe bot prompts that return a metric:value object.
        // Only the keys select local fields; provider values remain untrusted.
        return metrics.ValueKind == JsonValueKind.Object
            ? metrics.EnumerateObject().Select(property => property.Name).ToArray()
            : [];
    }

    private static bool TryReadEnum<TEnum>(JsonElement root, string propertyName, out TEnum result)
        where TEnum : struct, Enum
    {
        result = default;
        if (!TryGetPropertyIgnoreCase(root, propertyName, out var value)) return false;
        if (value.ValueKind == JsonValueKind.String)
        {
            var text = value.GetString();
            if (Enum.TryParse(text, true, out result) && Enum.IsDefined(typeof(TEnum), result)) return true;
            if (typeof(TEnum) == typeof(EngineerIntent) && TryMapIntentAlias(text, out var intent))
            {
                result = (TEnum)(object)intent;
                return true;
            }
            return false;
        }
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) &&
            Enum.IsDefined(typeof(TEnum), number))
        {
            result = (TEnum)Enum.ToObject(typeof(TEnum), number);
            return true;
        }
        return false;
    }

    private static bool TryMapIntentAlias(string? value, out EngineerIntent intent)
    {
        intent = EngineerIntent.Unknown;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var normalized = new string(value.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        foreach (var candidate in Enum.GetValues<EngineerIntent>())
        {
            var enumName = new string(candidate.ToString().Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
            if (normalized == enumName) { intent = candidate; return true; }
        }
        intent = normalized switch
        {
            "fuel" or "getfuelstatus" => EngineerIntent.FuelStatus,
            "refuelamount" or "getrefuelamount" => EngineerIntent.RefuelAmount,
            "sessionremaining" or "sessionremainingquery" or "getsessionremaining" => EngineerIntent.SessionRemaining,
            "sessionstatus" or "getsessionstatus" => EngineerIntent.SessionStatus,
            "brakebias" or "getbrakebias" => EngineerIntent.BrakeBias,
            "topspeed" or "gettopspeed" => EngineerIntent.TopSpeed,
            "incidentstatus" or "getincidentstatus" => EngineerIntent.IncidentStatus,
            "rearwing" or "getrearwing" => EngineerIntent.RearWing,
            "personalsectortrend" or "getpersonalsectortrend" => EngineerIntent.PersonalSectorTrend,
            "sessiondebrief" or "getsessiondebrief" => EngineerIntent.SessionDebrief,
            "stintstatus" or "stintstatusquery" or "getstintstatus" => EngineerIntent.StintStatus,
            "pace" or "getpacetarget" or "pacepush" or "pacerace" or "pacesave" => EngineerIntent.PaceTarget,
            "getlapdelta" => EngineerIntent.LapDelta,
            "getcarahead" => EngineerIntent.CarAhead,
            "getcarbehind" => EngineerIntent.CarBehind,
            "position" or "positionquery" or "getclassposition" => EngineerIntent.ClassPosition,
            "pitwindowquery" or "getpitwindow" => EngineerIntent.PitWindow,
            "getboxnow" => EngineerIntent.BoxNow,
            "weatherquery" or "getweather" => EngineerIntent.Weather,
            "wind" or "getrelativewind" => EngineerIntent.Wind,
            "cornersahead" or "comparecornersahead" => EngineerIntent.CornersAhead,
            "cornersbehind" or "comparecornersbehind" => EngineerIntent.CornersBehind,
            "gettrackstate" => EngineerIntent.TrackState,
            "getdamage" => EngineerIntent.Damage,
            "getrepairs" => EngineerIntent.Repairs,
            "tyres" or "tires" or "gettyrerecommendation" or "gettirerecommendation" => EngineerIntent.TyreRecommendation,
            "gettyrepacecomparison" => EngineerIntent.TyrePaceComparison,
            "gettyreswitchpace" => EngineerIntent.TyreSwitchPace,
            "classfield" or "getclassfield" => EngineerIntent.ClassFieldQuery,
            "getdrivingimprovement" => EngineerIntent.DrivingImprovement,
            "identity" or "engineeridentityquery" or "getengineeridentity" => EngineerIntent.EngineerIdentity,
            _ => EngineerIntent.Unknown
        };
        return intent != EngineerIntent.Unknown;
    }

    private static string ExtractDirectAnswer(string content)
    {
        var trimmed = content.Trim();
        try
        {
            using var doc = JsonDocument.Parse(ExtractJson(trimmed));
            if (TryGetPropertyIgnoreCase(doc.RootElement, "answer", out var answer) &&
                answer.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(answer.GetString()))
                return answer.GetString()!.Trim();
        }
        catch { }
        if (trimmed.StartsWith("```", StringComparison.Ordinal) && trimmed.EndsWith("```", StringComparison.Ordinal))
        {
            trimmed = trimmed[3..^3].Trim();
            if (trimmed.StartsWith("text", StringComparison.OrdinalIgnoreCase)) trimmed = trimmed[4..].TrimStart();
        }
        return trimmed.Trim('"');
    }

    private static JsonElement GetPropertyIgnoreCase(JsonElement element, string name) =>
        TryGetPropertyIgnoreCase(element, name, out var value)
            ? value
            : throw new KeyNotFoundException($"JSON property '{name}' was not found.");

    private static bool TryGetPropertyIgnoreCase(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            if (element.TryGetProperty(name, out value)) return true;
            foreach (var property in element.EnumerateObject())
            {
                if (!property.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
                value = property.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    public async Task<string> FormatAnswerAsync(AiRequest request, CancellationToken cancellationToken = default)
        => await FormatAnswerCoreAsync(request, null, cancellationToken);

    public async Task<string> FormatAnswerStreamingAsync(
        AiRequest request,
        Func<AiStreamSentence, ValueTask> sentenceReady,
        CancellationToken cancellationToken = default)
        => await FormatAnswerCoreAsync(request, sentenceReady, cancellationToken);

    private async Task<string> FormatAnswerCoreAsync(
        AiRequest request,
        Func<AiStreamSentence, ValueTask>? sentenceReady,
        CancellationToken cancellationToken)
    {
        var system = RadioReplyStyle.ForLanguage(request.Language) +
            "Follow the bot's configured race-engineer name, persona and speaking style within the app's language and fact rules. Use 1-2 short radio sentences, under 8 seconds spoken when possible. " +
            (request.Intent == "SituationReport" ? "The local engine has already selected the report events. The structured selected_events facts are authoritative. Preserve every supplied identity, direction, relative timing and action; do not add, remove, strengthen, weaken, or reverse facts. Rephrase them as natural race-engineer radio rather than copying a fixed template. allowed_pit_actions is an explicit permission list: an empty list forbids pit, stay-out and tyre-change recommendations. box_this_lap permits an immediate pit call; consider_pit permits only considering a stop; prepare_to_box permits only preparation. A tyre crossover reports observed pace only and never authorizes a pit call or tyre change by itself. " : "") +
            "For identity questions, persona details may come from the bot configuration, but capabilities must match the supplied tool result. " +
            "ConversationContext identifies only the topic of a short PTT follow-up; never reuse facts or numbers from a previous turn. " +
            "For race questions, use only the supplied tool result. Race context is background only. Never calculate, infer, round, or invent race numbers. " +
            "Every numeric value in your answer must use an exact acceptedForms entry from allowedNumbers; if allowedNumbers is empty, use no numbers. " +
            "Write race numbers with Arabic digits. Never verbalize fields ending in _raw. Say 'track', never 'start-finish', when describing rain. " +
            "Use natural driver-radio wording: do not say 'same class', 'same-class', or internal field names. Say 'cars around you', 'cars ahead', or 'cars behind' instead. " +
            "For sector_loss_behind, refer to the opponent naturally as 'the car behind', never by car number. Make the direction unambiguous: the rear car gained time on us, or we lost time to it; never grammatically describe the closing rear car itself as losing time. Vary the radio phrasing naturally and feel free to lead with the pressure, sector, or gap instead of following one sentence pattern. " +
            "For an automatic pit-window report, mention each selected nearest car by car number, state whether it is ahead or behind, and preserve its supplied relative pit timing. Use one natural, concise radio message without following a fixed sentence formula. Do not enumerate farther cars or replace identities with generic phrases such as 'cars around you'. Never say an absolute pit lap or invent another car. " +
            "Treat null as unknown and mention uncertainty when confidence is below 0.5. Output only the spoken answer.";
        var user = JsonSerializer.Serialize(request, Json);
        return (await CompleteAsync(system, user, WordingTokenBudget, cancellationToken,
            temperature: 0.25, sentenceReady: sentenceReady)).Content.Trim();
    }

    private async Task<CompletionResult> CompleteAsync(string system, string user, int maxTokens, CancellationToken ct,
        double temperature = 0.1,
        Func<AiStreamSentence, ValueTask>? sentenceReady = null)
    {
        var endpoint = _settings.BaseUrl.TrimEnd('/') + "/chat/completions";
        var parameters = new Dictionary<string, object?>
        {
            ["model"] = _settings.Model,
            ["temperature"] = temperature,
            ["max_tokens"] = maxTokens,
            ["stream"] = sentenceReady is not null,
            ["messages"] = new[] { new { role = "system", content = EngineerPersonaPrompt.ForTask(system) }, new { role = "user", content = user } }
        };
        AiProviderPresets.AddCompatibilityOptions(parameters, _settings.Provider, _settings.Model);
        var body = JsonSerializer.Serialize(parameters, Json);
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        // Credentials belong to this request, never the shared HTTP client's next provider.
        request.Headers.Authorization = string.IsNullOrWhiteSpace(_settings.ApiKey)
            ? null : new AuthenticationHeaderValue("Bearer", _settings.ApiKey);
        using var response = await _http.SendAsync(request,
            sentenceReady is null ? HttpCompletionOption.ResponseContentRead : HttpCompletionOption.ResponseHeadersRead,
            ct);
        var mediaType = response.Content.Headers.ContentType?.MediaType;
        if (sentenceReady is not null && response.IsSuccessStatusCode &&
            string.Equals(mediaType, "text/event-stream", StringComparison.OrdinalIgnoreCase))
            return await ReadStreamingCompletionAsync(response, sentenceReady, ct);
        var responseBody = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            var detail = responseBody.Length <= 400 ? responseBody : responseBody[..400];
            throw new HttpRequestException($"Provider returned {(int)response.StatusCode} {response.ReasonPhrase}: {detail}");
        }
        return ParseCompletionResponse(responseBody);
    }

    private static CompletionResult ParseCompletionResponse(string responseBody)
    {
        using var doc = JsonDocument.Parse(responseBody);
        var root = doc.RootElement;
        var choice = root.GetProperty("choices")[0];
        var message = choice.GetProperty("message");
        var content = message.GetProperty("content");
        var finishReason = choice.TryGetProperty("finish_reason", out var finish) ? finish.ToString() : "missing";
        int? promptTokens = null;
        int? completionTokens = null;
        if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
        {
            if (usage.TryGetProperty("prompt_tokens", out var prompt) && prompt.TryGetInt32(out var promptCount)) promptTokens = promptCount;
            if (usage.TryGetProperty("completion_tokens", out var generated) && generated.TryGetInt32(out var completionCount)) completionTokens = completionCount;
        }
        if (content.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(content.GetString()))
            return new(content.GetString()!, finishReason, promptTokens, completionTokens);
        if (content.ValueKind == JsonValueKind.Array)
        {
            var text = string.Join("", content.EnumerateArray()
                .Select(item => item.TryGetProperty("text", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null)
                .Where(value => !string.IsNullOrWhiteSpace(value)));
            if (!string.IsNullOrWhiteSpace(text)) return new(text, finishReason, promptTokens, completionTokens);
        }
        var messageFields = string.Join(',', message.EnumerateObject().Select(property => property.Name));
        var rootFields = string.Join(',', root.EnumerateObject().Select(property => property.Name));
        throw new InvalidDataException($"Provider returned empty content (finish_reason={finishReason}; message_fields={messageFields}; root_fields={rootFields}).");
    }

    private static async Task<CompletionResult> ReadStreamingCompletionAsync(
        HttpResponseMessage response,
        Func<AiStreamSentence, ValueTask> sentenceReady,
        CancellationToken cancellationToken)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var content = new StringBuilder();
        string finishReason = "missing";
        double? firstTokenMilliseconds = null;
        double? firstSentenceMilliseconds = null;
        string? pendingFirstSentence = null;
        var sentencePublished = false;

        await using var responseStream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(responseStream, Encoding.UTF8);
        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            if (!line.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) continue;
            var data = line[5..].Trim();
            if (data.Length == 0) continue;
            if (data.Equals("[DONE]", StringComparison.OrdinalIgnoreCase)) break;

            using var document = JsonDocument.Parse(data);
            var root = document.RootElement;
            if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array ||
                choices.GetArrayLength() == 0)
                continue;
            var choice = choices[0];
            if (choice.TryGetProperty("finish_reason", out var finish) && finish.ValueKind is not JsonValueKind.Null)
                finishReason = finish.ToString();
            if (!choice.TryGetProperty("delta", out var delta) || delta.ValueKind != JsonValueKind.Object ||
                !delta.TryGetProperty("content", out var deltaContent))
                continue;
            var text = ReadTextContent(deltaContent);
            if (string.IsNullOrEmpty(text)) continue;
            firstTokenMilliseconds ??= timer.Elapsed.TotalMilliseconds;
            content.Append(text);

            if (pendingFirstSentence is null)
            {
                pendingFirstSentence = SpeechTextSegments.FirstCompleteSentence(content.ToString(), final: false);
                if (pendingFirstSentence is not null)
                    firstSentenceMilliseconds = timer.Elapsed.TotalMilliseconds;
            }
            if (!sentencePublished && pendingFirstSentence is not null &&
                content.Length > pendingFirstSentence.Length &&
                content.ToString(pendingFirstSentence.Length, content.Length - pendingFirstSentence.Length).Any(ch => !char.IsWhiteSpace(ch)))
            {
                await sentenceReady(new(pendingFirstSentence, true,
                    firstTokenMilliseconds ?? 0, firstSentenceMilliseconds ?? timer.Elapsed.TotalMilliseconds));
                sentencePublished = true;
            }
        }

        var completed = content.ToString().Trim();
        if (completed.Length == 0)
            throw new InvalidDataException($"Provider returned an empty streaming response (finish_reason={finishReason}).");
        if (!sentencePublished)
        {
            pendingFirstSentence ??= SpeechTextSegments.FirstCompleteSentence(completed, final: true);
            if (pendingFirstSentence is not null)
            {
                firstSentenceMilliseconds ??= timer.Elapsed.TotalMilliseconds;
                await sentenceReady(new(pendingFirstSentence, false,
                    firstTokenMilliseconds ?? 0, firstSentenceMilliseconds.Value));
            }
        }
        return new(completed, finishReason, null, null, firstTokenMilliseconds, firstSentenceMilliseconds);
    }

    private static string ReadTextContent(JsonElement content)
    {
        if (content.ValueKind == JsonValueKind.String) return content.GetString() ?? "";
        if (content.ValueKind != JsonValueKind.Array) return "";
        return string.Concat(content.EnumerateArray().Select(item =>
            item.ValueKind == JsonValueKind.Object && item.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String
                ? text.GetString()
                : null));
    }

    private static string ExtractJson(string value) { var s = value.IndexOf('{'); var e = value.LastIndexOf('}'); return s >= 0 && e > s ? value[s..(e + 1)] : value; }
}

public interface ISpeechToTextProvider
{
    string Name { get; }
    Task<string> TranscribeAsync(string wavPath, CancellationToken cancellationToken = default);
}

public sealed class OpenAiCompatibleSpeechToTextProvider : ISpeechToTextProvider
{
    private readonly HttpClient _http;
    private readonly EngineerSettings _settings;
    public OpenAiCompatibleSpeechToTextProvider(HttpClient http, EngineerSettings settings)
    {
        _http = http;
        _settings = settings;
    }
    public string Name => _settings.TranscriptionModel;
    public async Task<string> TranscribeAsync(string wavPath, CancellationToken cancellationToken = default)
    {
        using var form = new MultipartFormDataContent();
        await using var stream = File.OpenRead(wavPath);
        form.Add(new StreamContent(stream), "file", Path.GetFileName(wavPath));
        form.Add(new StringContent(_settings.TranscriptionModel), "model");
        form.Add(new StringContent(_settings.Language), "language");
        using var request = new HttpRequestMessage(HttpMethod.Post,
            _settings.TranscriptionBaseUrl.TrimEnd('/') + "/audio/transcriptions") { Content = form };
        if (!string.IsNullOrWhiteSpace(_settings.TranscriptionApiKey))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _settings.TranscriptionApiKey);
        using var response = await _http.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return doc.RootElement.GetProperty("text").GetString() ?? "";
    }
}
