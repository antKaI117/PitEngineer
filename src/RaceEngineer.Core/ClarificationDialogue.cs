using System.Text.RegularExpressions;

namespace RaceEngineer.Core;

/// <summary>Topic-only PTT state: no snapshot, race values or service commands are retained.</summary>
public sealed class ClarificationDialogue
{
    private Pending? _pending;
    public void Clear() => _pending = null;

    public void Begin(AiClarification clarification, RaceSnapshot snapshot, DateTimeOffset now) =>
        _pending = new(clarification, now, snapshot.Lap, Session(snapshot));

    public (string? ToolKey, string? Question, bool Expired) Resolve(string text, RaceSnapshot snapshot, DateTimeOffset now)
    {
        if (_pending is not { } pending) return (null, null, false);
        var normalized = Normalize(text);
        var matches = pending.Clarification.Options.Where(option => Matches(normalized, option)).ToArray();
        var isRepeat = normalized is "不知道" or "不清楚" or "都可以" or "不明白" or "repeat" or "say again" or "重复" or "重複" ||
            Regex.IsMatch(normalized, @"^(?:what did you just ask\s*)?say (?:that )?again$|^(?:剛才|刚才)?你問什麼.*再說一次$|^(?:刚才)?你问什么.*再说一次$");
        _pending = null;
        if (now - pending.CreatedAt > TimeSpan.FromSeconds(45) || now < pending.CreatedAt ||
            snapshot.Lap < pending.Lap || snapshot.Lap - pending.Lap > 2 || Session(snapshot) != pending.Session)
            return (null, null, matches.Length > 0 || isRepeat);
        if (matches.Length == 1) return (matches[0].ToolKey, null, false);
        if (matches.Length > 1 || isRepeat)
        {
            _pending = pending; // Repeating the question does not extend its lifetime.
            return (null, pending.Clarification.Question, false);
        }
        return (null, null, false); // A new topic supersedes the pending question.
    }

    private static bool Matches(string text, AiClarificationOption option)
    {
        if (text == Normalize(option.Label) || text == option.ToolKey) return true;
        // Only a short subject choice may consume the pending metric. New requests
        // such as 'forget that, fuel...' must clear it rather than stage any action.
        text = Regex.Replace(text, @"^(?:(?:i mean(?:t)?|just|the one|running)\s+|我指的是|我指|就是我|就是|是我|說|说)+", "");
        text = Regex.Replace(text, @"(?:\s*,?\s*please|\s+(?:of )?(?:me|us)|就好|的那一位)+$", "").Trim();
        text = text.Replace("那輛", "那辆").Replace("那台", "").Replace("那辆车", "车");
        if (option.ToolKey.EndsWith("_ahead", StringComparison.Ordinal) &&
            text is "前车" or "前面" or "前面的" or "前面的车" or "car ahead" or "the car ahead" or "ahead" or "front car" or "the car in front" or "car in front") return true;
        if (option.ToolKey.EndsWith("_behind", StringComparison.Ordinal) &&
            text is "后车" or "后面" or "后头" or "后面的" or "后面的车" or "后面车" or "car behind" or "the car behind" or "behind" or "rear car") return true;
        return false;
    }

    private static string Normalize(string text) => Regex.Replace(text.Trim().ToLowerInvariant()
        .Replace("車", "车").Replace("後", "后").Replace("頭", "头"), @"[。.!！?？,，]", "").Trim();
    private static string Session(RaceSnapshot snapshot) =>
        $"{snapshot.IsSimulated}|{snapshot.SessionId}|{snapshot.SubSessionId}|{snapshot.PlayerCarIndex}|{snapshot.TrackName}|{snapshot.TrackConfigName}|{snapshot.SessionName}|{snapshot.SessionType}";
    private sealed record Pending(AiClarification Clarification, DateTimeOffset CreatedAt, int Lap, string Session);
}
