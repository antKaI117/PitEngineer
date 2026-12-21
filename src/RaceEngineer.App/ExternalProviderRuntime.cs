using System.Net.Http;
using RaceEngineer.Core;

namespace RaceEngineer.App;

/// <summary>
/// Owns the reusable HTTP transports used by external model and transcription adapters.
/// Reapplying settings replaces lightweight providers without creating a new socket pool.
/// </summary>
internal sealed class ExternalProviderRuntime : IDisposable
{
    private readonly HttpClient _modelHttp = new() { Timeout = TimeSpan.FromSeconds(12) };
    private readonly HttpClient _transcriptionHttp = new() { Timeout = TimeSpan.FromSeconds(30) };

    public IAiProvider CreateModelProvider(EngineerSettings settings, Func<IAiProvider> localProvider) =>
        settings.Provider == "Local"
            ? localProvider()
            : new OpenAiCompatibleProvider(_modelHttp, settings);

    public ISpeechToTextProvider CreateTranscriptionProvider(EngineerSettings settings) =>
        new OpenAiCompatibleSpeechToTextProvider(_transcriptionHttp, settings);

    public void Dispose()
    {
        _modelHttp.Dispose();
        _transcriptionHttp.Dispose();
    }
}
