using System.Text.RegularExpressions;

namespace RaceEngineer.Core;

/// <summary>One presented radio subject, isolated from the PTT conversation queue.</summary>
public sealed class ReportFollowUpContext
{
    private (string Session, DateTimeOffset PresentedAt, int Lap, int CarIndex)? _subject;

    public void Clear() => _subject = null;

    public void Present(SituationReport report, RaceSnapshot snapshot, DateTimeOffset now)
    {
        Clear();
        if (report.SelectedItems.Count != 1 || snapshot.DataAge > TimeSpan.FromMilliseconds(500)) return;
        var item = report.SelectedItems[0];
        if (item.EventType is not ("rear_pressure" or "sector_loss_behind") || item.Confidence < .5) return;
        if (item.Facts.TryGetValue("opponent_car_index", out var value) &&
            int.TryParse(value?.ToString(), out var index) && index >= 0)
            _subject = (Session(snapshot), now, snapshot.Lap, index);
    }

    public (string Question, int CarIndex)? Resolve(string question, RaceSnapshot snapshot, DateTimeOffset now)
    {
        if (_subject is not { } subject) return null;
        if (Session(snapshot) != subject.Session || now - subject.PresentedAt > TimeSpan.FromSeconds(30) ||
            snapshot.Lap < subject.Lap || snapshot.Lap - subject.Lap > 2)
        {
            Clear();
            return null;
        }
        // Explicit subjects and unrelated questions always own their own topic.
        if (Regex.IsMatch(question, @"前車|前车|後車|后车|P\s*\d|\bcar\s+(ahead|behind)\b|\bP\d|油|fuel|雨|rain|tyre|tire", RegexOptions.IgnoreCase))
            return null;
        if (!Regex.IsMatch(question, @"他|佢|它|剛才|刚才|\b(he|him|that car)\b", RegexOptions.IgnoreCase)) return null;
        var resolved = Regex.IsMatch(question, @"哪|哪里|哪裡|哪裏|邊|where|corner|sector", RegexOptions.IgnoreCase)
            ? "後車在哪些彎道比我快？"
            : Regex.IsMatch(question, @"多遠|多远|差距|gap|distance|far", RegexOptions.IgnoreCase)
                ? "後車離我多遠？"
                : Regex.IsMatch(question, @"快|慢|追|faster|slower|catch|closing|gaining", RegexOptions.IgnoreCase)
                    ? "後車每圈比我快多少？" : null;
        return resolved is null ? null : (resolved, subject.CarIndex);
    }

    private static string Session(RaceSnapshot snapshot) =>
        $"{snapshot.IsSimulated}\n{snapshot.SessionId}\n{snapshot.SubSessionId}\n{snapshot.TrackName}\n{snapshot.TrackConfigName}\n{snapshot.SessionName}\n{snapshot.SessionType}";
}
