using System.Collections.ObjectModel;

namespace RaceEngineer.App;

internal sealed record RadioConversationEntry(
    bool IsDriver,
    string Speaker,
    string Text,
    string TimeText,
    string? AutomaticEventKey = null);

internal sealed class RadioConversationHistory
{
    private const int MaxEntries = 200;

    public ObservableCollection<RadioConversationEntry> Entries { get; } = [];

    public RadioConversationEntry? Add(bool isDriver, string speaker, string text)
    {
        text = text.Trim();
        if (text.Length == 0) return null;
        var previous = Entries.LastOrDefault();
        if (previous is not null && previous.IsDriver == isDriver && previous.Text == text)
            return previous;
        var entry = new RadioConversationEntry(isDriver, speaker, text, DateTime.Now.ToString("HH:mm:ss"));
        Entries.Add(entry);
        while (Entries.Count > MaxEntries) Entries.RemoveAt(0);
        return entry;
    }

    public RadioConversationEntry? AddOrUpdateAutomatic(string eventKey, string speaker, string text)
    {
        text = text.Trim();
        if (eventKey.Length == 0 || text.Length == 0) return null;
        for (var index = Entries.Count - 1; index >= 0; index--)
        {
            var existing = Entries[index];
            if (existing.AutomaticEventKey is null) continue;
            if (!string.Equals(existing.AutomaticEventKey, eventKey, StringComparison.Ordinal)) break;
            var updated = existing with { Speaker = speaker, Text = text, TimeText = DateTime.Now.ToString("HH:mm:ss") };
            Entries[index] = updated;
            return updated;
        }

        var entry = new RadioConversationEntry(false, speaker, text, DateTime.Now.ToString("HH:mm:ss"), eventKey);
        Entries.Add(entry);
        while (Entries.Count > MaxEntries) Entries.RemoveAt(0);
        return entry;
    }

    public void Clear() => Entries.Clear();
}
