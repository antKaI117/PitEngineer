using System.Globalization;

namespace RaceEngineer.Core;

public static class PersonalReviewFormatter
{
    public static string Format(AiToolResult result, string language)
    {
        var en = language.StartsWith("en", StringComparison.OrdinalIgnoreCase);
        double? N(string key) => result.Fields.TryGetValue(key, out var value) && value is not null
            ? Convert.ToDouble(value, CultureInfo.InvariantCulture) : null;
        string? T(string key) => result.Fields.GetValueOrDefault(key)?.ToString();
        static string Lap(double seconds) => $"{(int)(seconds / 60)}:{seconds % 60:00.000}";
        if (result.ToolName == "get_personal_sector_trend")
            return T("status") switch
            {
                "worsening" => en
                    ? $"Over laps {N("first_lap"):0} to {N("last_lap"):0}, Sector {N("sector_number"):0} slowed on each clean lap, {N("loss_seconds"):0.00} seconds slower overall."
                    : $"第 {N("first_lap"):0} 至 {N("last_lap"):0} 圈，第 {N("sector_number"):0} 計時段每圈都變慢，合計慢了 {N("loss_seconds"):0.00} 秒。",
                "stable" => en ? "No sustained slowdown in the sectors with three consecutive valid lap samples."
                    : "有三圈連續有效樣本的計時段中，未發現持續變慢的趨勢。",
                "unavailable" => en ? "Current telemetry is unavailable; I can't confirm your latest sector trend."
                    : "目前遙測不可用，暫時不能確認最新計時段趨勢。",
                "sector_metadata_unavailable" => en ? "Official sector boundaries are unavailable for this session."
                    : "本次時段缺少官方計時段邊界資料。",
                _ => en ? "I need three consecutive valid laps through the same sector without nearby traffic to compare your trend."
                    : "同一計時段需要連續三圈有效、沒有近距離交通干擾的樣本，才能比較個人趨勢。"
            };
        if (N("observed_first_lap") is not double firstLap || N("observed_last_lap") is not double lastLap)
            return en ? "No recorded session is available to summarize." : "目前沒有可供總結的時段記錄。";
        var coverage = en ? $"Recorded laps {firstLap:0} to {lastLap:0}. " : $"記錄覆蓋第 {firstLap:0} 至 {lastLap:0} 圈。";
        var position = N("observed_first_class_position") is double start && N("observed_last_class_position") is double end
            ? en ? $"Observed class position: P{start:0} to P{end:0}. " : $"觀察到的組別名次由 P{start:0} 到 P{end:0}。" : "";
        var pace = N("best_clean_lap_seconds") is double best && N("median_clean_lap_seconds") is double median
            ? en ? $"Of {N("retained_lap_count"):0} retained laps, {N("clean_lap_count"):0} were clean; best {Lap(best)}, median {Lap(median)}. "
                : $"保留的 {N("retained_lap_count"):0} 圈中有 {N("clean_lap_count"):0} 個有效圈，最快 {Lap(best)}，中位圈速 {Lap(median)}。"
            : en ? "No clean completed laps are available for pace analysis. " : "尚無有效完整圈可分析配速。";
        var pit = N("observed_pit_entries") is > 0
            ? en ? $"Recorded {N("observed_pit_entries"):0} pit entries." : $"記錄到 {N("observed_pit_entries"):0} 次進站。" : "";
        return (coverage + position + pace + pit).Trim();
    }
}
