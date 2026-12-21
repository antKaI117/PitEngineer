namespace RaceEngineer.Core;

public sealed record AiProviderPreset(string BaseUrl, string Model);

/// <summary>Editable connection defaults, not a second race-analysis/provider contract.</summary>
public static class AiProviderPresets
{
    public static AiProviderPreset? Find(string? provider) => provider switch
    {
        "Poe" => new("https://api.poe.com/v1", ""),
        "Ollama" => new("http://localhost:11434/v1", ""),
        "DeepSeek" => new("https://api.deepseek.com", "deepseek-flash"),
        "Qwen" => new("https://dashscope.aliyuncs.com/compatible-mode/v1", "qwen3.8-flash"),
        "Gemini" => new("https://generativelanguage.googleapis.com/v1beta/openai", "gemini-3.1-flash-lite"),
        _ => null
    };

    // Only the verified default models get vendor-specific latency options.
    // Arbitrary custom models keep the generic Chat Completions request.
    internal static void AddCompatibilityOptions(Dictionary<string, object?> body, string provider, string model)
    {
        if (provider == "DeepSeek" && model == "deepseek-flash")
            body["thinking"] = new { type = "disabled" };
        else if (provider == "Qwen" && model == "qwen3.8-flash")
            body["enable_thinking"] = false;
        else if (provider == "Gemini" && model == "gemini-3.1-flash-lite")
            body["reasoning_effort"] = "minimal";
    }
}
