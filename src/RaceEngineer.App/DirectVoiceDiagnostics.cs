using System.IO;
using System.Text.Json;
using RaceEngineer.Core;

namespace RaceEngineer.App;

internal static class DirectVoiceDiagnostics
{
    public static async Task<int> RunAsync(string root, string python, string assets, string outputPath)
    {
        var checks = new List<string>();
        var directory = Path.Combine(Path.GetDirectoryName(outputPath)!, "direct-audio-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        using var runtime = new DirectLocalSpeechRuntime();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
            var settings = new EngineerSettings
            {
                UseLocalVoiceRuntime = true, LocalSttEngine = "faster-whisper", LocalWhisperModel = Path.Combine(assets, "models", "faster-whisper-small"),
                LocalWhisperBeamSize = 1, LocalChineseTtsEngine = "melo", PreferIntelEfficiencyCores = false,
                LocalPiperEnglishModel = Path.Combine(assets, "models", "en_US-kusal-medium.onnx"),
                LocalMeloPython = Path.Combine(assets, "melo", "python", "python.exe"),
                LocalMeloSource = Path.Combine(assets, "melo", "source"), LocalMeloData = Path.Combine(assets, "melo", "data"),
                LocalFfmpegExecutable = Path.Combine(assets, "bin", "ffmpeg.exe")
            };
            await runtime.StartAsync(settings, root, python, timeout.Token);
            if (!runtime.IsReady || !runtime.SemanticReady) throw new InvalidOperationException("Direct speech/E5 warmup did not complete.");
            checks.Add("csharp_direct_stt_tts_and_embedding_warmup");
            var semantic = new List<object>();
            foreach (var question in new[] { "前车差距", "还剩多少油", "天气怎么样", "What is the gap behind?", "What is our fuel status?", "What is the weather?" })
            {
                var result = await runtime.ClassifyAsync(question, timeout.Token);
                if (result.Candidates.Count == 0) throw new InvalidDataException("No semantic candidates.");
                semantic.Add(new { question, result.Intent, result.Score, result.Margin, result.Accepted, result.Candidates });
            }
            checks.Add("six_bilingual_csharp_semantic_classifications");
            foreach (var (language, text) in new[] { ("zh-CN", "收到，保持节奏。"), ("en", "Copy. Hold your pace.") })
            {
                var bytes = await runtime.SynthesizeAsync(text, language, null, "full", timeout.Token);
                var path = Path.Combine(directory, language + ".wav");
                await File.WriteAllBytesAsync(path, bytes, timeout.Token);
                checks.Add(language + "_csharp_tts_and_fx");
                if (language == "en")
                {
                    var result = await runtime.TranscribeAsync(path, language, timeout.Token);
                    if (string.IsNullOrWhiteSpace(result.Text)) throw new InvalidDataException("No synthetic transcript.");
                    checks.Add("csharp_synthetic_stt");
                }
            }
            await File.WriteAllTextAsync(outputPath, JsonSerializer.Serialize(new { passed = true, checks, semantic,
                scope = "Local synthetic speech only; no microphone, race or model-provider API" }));
            return 0;
        }
        catch (Exception error)
        {
            await File.WriteAllTextAsync(outputPath, JsonSerializer.Serialize(new { passed = false, checks, error = error.GetType().Name + ": " + error.Message }));
            return 1;
        }
    }
}
