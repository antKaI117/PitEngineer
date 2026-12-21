using System.IO;
using System.Text.Json;

namespace RaceEngineer.App;

internal enum VoiceStartupStage
{
    AssetVerification, RuntimeStart, WorkerStart, WorkerConfigure, TtsWarmup, SttWarmup, SemanticWarmup
}

internal sealed record VoiceStartupDiagnostic(
    DateTimeOffset AtUtc, VoiceStartupStage Stage, string Reason, long StageMilliseconds, long TotalMilliseconds)
{
    internal static VoiceStartupDiagnostic Capture(VoiceStartupStage stage, Exception error, TimeSpan step, TimeSpan total) =>
        new(DateTimeOffset.UtcNow, stage, error switch
        {
            TimeoutException or OperationCanceledException => "timeout",
            FileNotFoundException or DirectoryNotFoundException => "file_missing",
            UnauthorizedAccessException => "access_denied",
            InvalidDataException or JsonException => "invalid_data",
            System.ComponentModel.Win32Exception => "process_error",
            IOException => "io_or_worker_error",
            _ => "unexpected_error"
        }, (long)step.TotalMilliseconds, (long)total.TotalMilliseconds);

    internal async Task TrySaveAsync(string dataDirectory)
    {
        try
        {
            Directory.CreateDirectory(dataDirectory);
            await File.WriteAllTextAsync(Path.Combine(dataDirectory, "voice-startup-failure.json"),
                JsonSerializer.Serialize(this, new JsonSerializerOptions
                {
                    WriteIndented = true,
                    Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
                }));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
