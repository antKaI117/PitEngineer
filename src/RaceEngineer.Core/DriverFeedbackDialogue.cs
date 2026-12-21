using System.Text.RegularExpressions;

namespace RaceEngineer.Core;

public sealed record DriverFeedbackReport(DateTimeOffset ReportedAt, int Lap, string Area, string Symptom, string? Phase, string Change);
public sealed record DriverDialogueReply(ToolResult Result, string Fallback);

/// <summary>Subjective driver reports, never inferred tyre telemetry or control commands.</summary>
public sealed class DriverFeedbackDialogue
{
    private readonly Queue<DriverFeedbackReport> _history = new();
    private DriverFeedbackReport? _active;
    public IReadOnlyList<DriverFeedbackReport> Reports => _history.ToArray();
    public void ClearPending() => _active = null;
    public void Reset() { _history.Clear(); _active = null; }

    public DriverDialogueReply? Resolve(string text, RaceSnapshot snapshot, DateTimeOffset now, string language, string? priorTopic)
    {
        var q = text.Trim().TrimEnd('。', '.', '!', '！', '?', '？').ToLowerInvariant();
        var en = language.StartsWith("en", StringComparison.OrdinalIgnoreCase);
        bool Has(string pattern) => Regex.IsMatch(q, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (_active is { } old && (now < old.ReportedAt || now - old.ReportedAt > TimeSpan.FromSeconds(45) || snapshot.Lap < old.Lap || snapshot.Lap - old.Lap > 2))
            _active = null;
        var settings = Has(@"brake\s*(bias|balance)|刹车比|刹车平衡|煞車偏比|制动平衡|尾翼|rear\s*wing") || priorTopic is "brake_bias" or "rear_wing" || _active is not null;
        var tyreService = Has(@"[换換].*胎|\b(?:prepare|fit|change|switch|set|select).*(?:tyres?|tires?|slicks?|wets?)\b");
        if (settings && !tyreService && Has(@"帮我.*[调調改]|幫我.*[调調改]|^(?:请|請)?(?:调|調)(?:低|高|前|后|後|整)|\b(?:can|could|would|will)\s+you\b.*\b(?:adjust|change|set|move|lower|raise|increase|decrease)\b|^(?:please\s+)?(?:adjust|change|set|move|lower|raise|increase|decrease)\b"))
        {
            _active = null;
            return Reply("unsupported_vehicle_control", new Dictionary<string, object?> { ["capability"] = "driver_manual_only", ["requested_action"] = "vehicle_setting_change" },
                en ? "You need to adjust the car settings manually; I can't operate them for you." : "车辆设置需要你手动调整，我不能代操作。", snapshot);
        }
        var phase = Has(@"出[弯彎]|\b(exit|exits|exiting|power down|on power)\b") ? "exit" :
            Has(@"入[弯彎]|进弯|進彎|\b(entry|entering|turn.in)\b") ? "entry" :
            Has(@"[弯彎]中|\b(mid.corner|apex)\b") ? "mid_corner" : null;
        var rear = Has(@"后[轮輪轴軸]|後[轮輪轴軸]|车尾|車尾|\b(rear|back end|oversteer)\b");
        var front = Has(@"前[轮輪轴軸]|车头|車頭|推[头頭]|\b(front|understeer)\b");
        var symptom = Has(@"推[头頭]|\b(understeer|understeering|pushes wide)\b") ? "understeer" :
            Has(@"打滑|\b(wheelspin|wheel spin|spinning|slides|sliding|slip|slipping)\b") ? "sliding" :
            Has(@"挣扎|掙扎|不稳|不穩|抓地|很滑|一直滑|\b(struggl\w*|loose|unstable|no grip|poor grip)\b") ? "unstable" : null;
        var change = Has(@"好一点|好一點|好多了|改善了|\b(better|improved)\b") ? "better" :
            Has(@"更严重|更嚴重|更糟|\bworse\b") ? "worse" :
            Has(@"还是一样|還是一樣|没改善|沒改善|\b(still the same|no better|unchanged)\b") ? "unchanged" : null;
        if (_active is not null && Has(@"好[一点點些].*[吗嗎]|有没有改善|有沒有改善|\b(is it|has it|does it feel).*better"))
            return Reply("driver_feedback", new Dictionary<string, object?> { ["source"] = "driver_report", ["area"] = _active.Area,
                ["symptom"] = _active.Symptom, ["phase"] = _active.Phase, ["change"] = "not_confirmed",
                ["cause"] = null, ["response_purpose"] = "improvement_unconfirmed", ["is_telemetry_confirmation"] = false },
                en ? "I can't confirm how the car feels from telemetry." : "遥测不能确认体感是否改善。", snapshot);
        // A report is a statement about our car, not an opponent, a telemetry question or a service instruction.
        var otherRequest = Has(@"前车|前車|后车|後車|\b(car ahead|car behind|he|his|they|their)\b|多少|几度|幾度|\b(how much|what is|what's|current setting)\b|换胎|換胎|准备|準備|\b(prepare|fit tyres|change tyres)\b");
        var report = !otherRequest && symptom is not null && (rear || front || Has(@"车|車|轮胎|輪胎|\b(car|grip|wheelspin|understeer|oversteer)\b"));
        var shortFollowUp = !otherRequest && q.Length <= 45 && _active is not null &&
            (change is not null || phase is not null && Has(@"^(?:主要是|就是|是|在|mostly |mainly |on |at |it's |its |the |during )?(?:出[弯彎]|入[弯彎]|进弯|進彎|[弯彎]中|corner exit|corner entry|exit|entry|mid.corner|on power)(?:的时候|時候|时|時|的时候打滑|时打滑|打滑|不稳|不穩|\s+under power|\s+sliding)?$"));
        if (!report && !shortFollowUp)
        {
            _active = null; // A new topic must not consume the next fragment as an old symptom.
            return null;
        }
        var previous = _active;
        var area = rear ? "rear" : front ? "front" : previous?.Area ?? "car";
        var same = previous is not null && area == previous.Area;
        var repeated = same && symptom == previous!.Symptom && (phase is null || phase == previous.Phase);
        var value = new DriverFeedbackReport(now, snapshot.Lap, area, symptom ?? previous?.Symptom ?? "unstable",
            phase ?? (same ? previous!.Phase : null), change ?? "reported");
        _active = value;
        // Keep a bounded session history without storing the original utterance or invented causes.
        if (!repeated || change is not null)
        {
            _history.Enqueue(value);
            while (_history.Count > 20) _history.Dequeue();
        }
        var fields = new Dictionary<string, object?>
        {
            ["source"] = "driver_report", ["area"] = value.Area, ["symptom"] = value.Symptom,
            ["phase"] = value.Phase, ["change"] = value.Change, ["cause"] = null,
            ["response_purpose"] = "acknowledge", ["is_telemetry_confirmation"] = false
        };
        return Reply("driver_feedback", fields, en ? "Copy that." : "收到。", snapshot);
    }

    private static DriverDialogueReply Reply(string name, Dictionary<string, object?> fields, string fallback, RaceSnapshot snapshot) =>
        new(new(name, fields, [], snapshot.Timestamp, 1, []), fallback);

}
