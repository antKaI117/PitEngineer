namespace RaceEngineer.Application;

/// <summary>One in-memory set per active voice. No synthesis on the question path.</summary>
public sealed class RadioAcknowledgements
{
    private readonly List<(string Phrase, byte[] Wave)> _clips = [];
    private string? _last;
    private string? _language;
    private int _generation;

    public void Reset()
    {
        _generation++;
        _clips.Clear();
        _language = null;
        _last = null;
    }

    // Warm-up and selection run on the same interaction context. Replacing the
    // runtime or language invalidates even a synthesis that is already underway.
    public async Task WarmAsync(string language, Func<string, Task<byte[]>> synthesize)
    {
        Reset();
        _language = language;
        int generation = _generation;
        string[] phrases = language.StartsWith("en", StringComparison.OrdinalIgnoreCase)
            ? ["Copy, checking.", "Stand by.", "Checking.", "Copy, stand by."]
            : ["收到，正在确认。", "稍等。", "我查一下。", "收到，稍等。"];
        foreach (var phrase in phrases)
        {
            try
            {
                var audio = await synthesize(phrase);
                if (generation != _generation) return;
                if (audio.Length > 44) _clips.Add((phrase, audio));
            }
            catch (Exception) { return; } // Optional clips must not fail voice startup.
        }
    }

    public async Task PlayWhilePendingAsync(Task response, string language, int delayMs,
        Func<bool> enabled, Func<string, byte[], Func<bool>, Task<bool>> play)
    {
        var generation = _generation;
        bool Pending() => !response.IsCompleted && generation == _generation && language == _language && enabled();
        try
        {
            if (!Pending()) return;
            var delay = Task.Delay(Math.Clamp(delayMs, 250, 5000));
            if (await Task.WhenAny(response, delay) != delay || !Pending()) return;
            var choices = _clips.Where(c => c.Phrase != _last).ToArray();
            if (choices.Length == 0) return;
            var clip = choices[Random.Shared.Next(choices.Length)];
            if (await play(clip.Phrase, clip.Wave, Pending) && generation == _generation)
                _last = clip.Phrase;
        }
        catch (Exception) { /* Silence is preferable to losing the answer. */ }
    }
}
