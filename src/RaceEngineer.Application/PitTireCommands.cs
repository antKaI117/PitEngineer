using RaceEngineer.Core;
using System.Text.RegularExpressions;

namespace RaceEngineer.Application;

public enum RequestedTireCategory { Dry, Wet }

public sealed record PitTireCommandResult(
    bool Handled,
    bool Execute,
    int? CompoundId,
    RequestedTireCategory? Category,
    string Answer,
    string Outcome);

public interface IIracingPitCommandSender
{
    bool PrepareTires(int compoundId);
}

public sealed class PitTireCommandCoordinator
{
    private static readonly TimeSpan ConfirmationLifetime = TimeSpan.FromSeconds(15);
    private PendingCommand? _pending;

    public PitTireCommandResult Handle(
        string text,
        RaceSnapshot snapshot,
        bool enabled,
        string language,
        DateTimeOffset now)
    {
        var english = language.StartsWith("en", StringComparison.OrdinalIgnoreCase);
        var normalized = text.Trim().TrimEnd('.', '。', '!', '！', '?', '？').Trim().ToLowerInvariant();
        if (IsCancel(normalized) && _pending is not null)
        {
            _pending = null;
            return Result(english ? "Tyre command cancelled." : "輪胎指令已取消。", "cancelled");
        }

        if (IsConfirm(normalized) || (_pending is not null && IsAffirmative(normalized)))
        {
            if (_pending is null || now - _pending.CreatedAt > ConfirmationLifetime)
            {
                _pending = null;
                return Result(english ? "No tyre command is waiting for confirmation." : "目前沒有等待確認的輪胎指令。", "confirmation_missing");
            }
            var pending = _pending;
            _pending = null;
            if (pending.SessionId != snapshot.SessionId ||
                pending.SubSessionId != snapshot.SubSessionId ||
                pending.PlayerCarIndex != snapshot.PlayerCarIndex)
                return Result(english ? "The iRacing session changed. Say the preparation command again." : "iRacing session 已改變，請重新說一次準備指令。", "session_changed");
            var validation = Validate(snapshot, pending.Category, enabled, english, now);
            if (!validation.Execute) return validation;
            if (validation.CompoundId != pending.CompoundId)
                return Result(english ? "The available tyre compound changed. Say the preparation command again." : "可用輪胎資料已改變，請重新說一次準備指令。", "compound_changed");
            return validation with
            {
                Answer = english
                    ? $"Confirming {Name(pending.Category, true)} tyres for the next stop."
                    : $"確認為下次進站準備{Name(pending.Category, false)}。",
                Outcome = "confirmed"
            };
        }

        var dry = IsPrepare(normalized, RequestedTireCategory.Dry);
        var wet = IsPrepare(normalized, RequestedTireCategory.Wet);
        if (!dry && !wet) return new(false, false, null, null, "", "not_a_command");
        if (dry && wet)
        {
            _pending = null;
            return Result(english ? "Choose one compound: dry or wet tyres." : "請只選一種輪胎：乾胎或雨胎。", "ambiguous_compound");
        }
        var category = wet ? RequestedTireCategory.Wet : RequestedTireCategory.Dry;
        var prepared = Validate(snapshot, category, enabled, english, now);
        if (!prepared.Execute) return prepared;
        _pending = new(category, prepared.CompoundId!.Value, now, snapshot.SessionId, snapshot.SubSessionId, snapshot.PlayerCarIndex);
        return prepared with
        {
            Execute = false,
            Answer = english
                ? $"Would you like me to prepare {Name(category, true)} tyres for the next stop? Say yes or confirm."
                : $"要我幫你為下次進站準備{Name(category, false)}嗎？請說好的或確認。",
            Outcome = "awaiting_confirmation"
        };
    }

    private static PitTireCommandResult Validate(
        RaceSnapshot snapshot,
        RequestedTireCategory category,
        bool enabled,
        bool english,
        DateTimeOffset now)
    {
        if (!enabled)
            return Result(english ? "Pit commands are disabled. Enable them in settings first." : "維修站指令目前已停用，請先在設定中啟用。", "disabled");
        if (!snapshot.IsConnected || snapshot.IsSimulated)
            return Result(english ? "A live iRacing session is required for pit commands." : "必須連接真實 iRacing session 才能使用維修站指令。", "not_live");
        if (snapshot.TrackSurface == -1)
            return Result(english ? "Get in the car before preparing pit tyres." : "請先進入車內，再準備維修站輪胎。", "driver_not_in_car");
        var effectiveAge = snapshot.DataAge > now - snapshot.Timestamp ? snapshot.DataAge : now - snapshot.Timestamp;
        if (effectiveAge > TimeSpan.FromMilliseconds(500))
            return Result(english ? "Telemetry is stale. Tyre selection was not changed." : "遙測資料已過期，沒有修改輪胎選擇。", "stale_telemetry");
        var candidates = snapshot.AvailableTireCompounds
            .Where(item => Category(item.Value) == category)
            .ToArray();
        if (candidates.Length == 0)
            return Result(english ? $"No {Name(category, true)} compound is available for this car." : $"這輛車沒有可用的{Name(category, false)}。", "compound_unavailable");
        var preferred = candidates
            .Where(item => item.Key == snapshot.PitTireCompoundId || item.Key == snapshot.CurrentTireCompoundId)
            .ToArray();
        if (candidates.Length > 1 && preferred.Length == 0)
            return Result(english ? $"Multiple {Name(category, true)} compounds are available. Select the exact compound manually." : $"有多種{Name(category, false)}可用，請手動選擇具體 compound。", "compound_ambiguous");
        var selected = candidates.Length == 1 ? candidates[0] : preferred[0];
        return new(true, true, selected.Key, category, "", "ready");
    }

    private static PitTireCommandResult Result(string answer, string outcome) =>
        new(true, false, null, null, answer, outcome);

    private static bool IsConfirm(string q) => q is "confirm" or "confirm it" or "確認" or "确认" or "確認執行" or "确认执行";
    private static bool IsAffirmative(string q) => q is "yes" or "yes please" or "ok" or "okay" or "好" or "好的" or "是" or "是的" or "對" or "对";
    private static bool IsCancel(string q) => q is "cancel" or "取消" or "取消指令" or "取消命令";

    private static bool IsPrepare(string q, RequestedTireCategory category)
    {
        // Advice and negation must never create a service command. Colloquial
        // requests still only stage a proposal; another utterance must confirm it.
        if (Contains(q, "should", "can i", "要不要", "該不該", "该不该", "應該", "应该", "是否", "是不是",
            "建議", "建议", "不要", "不用", "別", "别", "不換", "不换", "don't", "do not")) return false;
        var imperative = Contains(q, "prepare", "set", "select", "fit", "準備", "准备", "預選", "预选", "換上", "换上");
        imperative |= Regex.IsMatch(q,
            @"(?:換|换)(?:上|成|回)?\s*(?:乾胎|干胎|雨胎|濕胎|湿胎)|\b(?:switch|change)(?:\s+(?:to|back\s+to))?\s+(?:dry\s+(?:tyres?|tires?)|wet\s+(?:tyres?|tires?)|slicks?|wets?)\b");
        if (!imperative) return false;
        return category == RequestedTireCategory.Wet
            ? Contains(q, "wet tyre", "wet tire", "wets", "雨胎", "濕胎", "湿胎")
            : Contains(q, "dry tyre", "dry tire", "slick", "乾胎", "干胎");
    }

    private static RequestedTireCategory? Category(string? value)
    {
        var q = value?.ToLowerInvariant() ?? "";
        if (Contains(q, "wet", "rain", "雨", "濕", "湿")) return RequestedTireCategory.Wet;
        if (Contains(q, "dry", "slick", "乾", "干")) return RequestedTireCategory.Dry;
        return null;
    }

    private static string Name(RequestedTireCategory category, bool english) => category switch
    {
        RequestedTireCategory.Wet when english => "wet",
        RequestedTireCategory.Dry when english => "dry",
        RequestedTireCategory.Wet => "雨胎",
        _ => "乾胎"
    };

    private static bool Contains(string value, params string[] candidates) => candidates.Any(value.Contains);
    private sealed record PendingCommand(
        RequestedTireCategory Category,
        int CompoundId,
        DateTimeOffset CreatedAt,
        int? SessionId,
        int? SubSessionId,
        int PlayerCarIndex);
}
