using System.IO;
using System.Text;
using System.Text.Json;
using RaceEngineer.Core;

namespace RaceEngineer.App;

internal static class PackageDiagnostics
{
    public static async Task<int> RunAsync(string outputPath)
    {
        var checks = new List<string>();
        try
        {
            if (!PackagedVoiceAssets.Exists(AppContext.BaseDirectory)) throw new InvalidDataException("No packaged voice assets.");
            await PackagedVoiceAssets.VerifyAsync(AppContext.BaseDirectory);
            checks.Add("asset_hashes");
            var settings = System.Windows.Application.Current.Dispatcher.Invoke(() =>
            {
                var window = new MainWindow();
                try { return window.ApplySettingsForPackageDiagnostics(); }
                finally { window.Close(); }
            });
            var englishOnly = PackagedVoiceAssets.IsEnglishOnly(AppContext.BaseDirectory);
            if (!settings.UseLocalVoiceRuntime) throw new InvalidDataException("Packaged local STT is not enabled by default.");
            if (!File.Exists(Path.Combine(settings.LocalWhisperModel, "model.bin")))
                throw new FileNotFoundException("Settings initialization did not preserve the installed Whisper model.");
            checks.Add("window_settings_preserve_whisper_path");
            if (englishOnly)
            {
                if (settings.VoiceLanguage != "en" || settings.LocalChineseTtsEngine == "melo" ||
                    Directory.Exists(Path.Combine(AppContext.BaseDirectory, "voice-runtime", "melo")))
                    throw new InvalidDataException("EnglishTTS edition has an invalid Chinese voice configuration.");
                checks.Add("english_tts_only_defaults");
            }
            else if (settings.LocalChineseTtsEngine != "melo") throw new InvalidDataException("Chinese voice is not MeloTTS.");
            using var runtime = new LocalVoiceRuntime();
            var stages = new List<VoiceStartupStage>();
            await runtime.StartAsync(settings, startupProgress: stages.Add);
            if (!stages.SequenceEqual(new[]
                {
                    VoiceStartupStage.WorkerStart, VoiceStartupStage.WorkerConfigure, VoiceStartupStage.TtsWarmup,
                    VoiceStartupStage.SttWarmup, VoiceStartupStage.SemanticWarmup
                }))
                throw new InvalidDataException("Packaged voice startup stages are missing or out of order.");
            checks.Add("voice_startup_stages");
            if (runtime.SttEngine != "faster-whisper" || runtime.SupportsStreamingStt)
                throw new InvalidDataException("Bundled faster-whisper STT is unavailable.");
            if (!runtime.SemanticIntentAvailable) throw new InvalidDataException("Bundled semantic model is unavailable.");
            checks.Add("faster_whisper_small_offline_warmup");
            checks.Add("semantic_intent");
            foreach (var language in englishOnly ? new[] { "en" } : new[] { "zh-CN", "en" })
            {
                var text = language == "en" ? "The car ahead is two seconds away." : "前车的 gap 是两点八秒，这圈不要 pit。";
                var audio = await runtime.SynthesizeAsync(text, language);
                if (audio.Length < 44 || Encoding.ASCII.GetString(audio, 0, 4) != "RIFF")
                    throw new InvalidDataException("Invalid synthesized WAV.");
                checks.Add(language == "en" ? "kusal_and_radio_fx" : "melo_mixed_and_radio_fx");
            }
            await File.WriteAllTextAsync(outputPath, JsonSerializer.Serialize(new { passed = true, checks }));
            return 0;
        }
        catch (Exception ex)
        {
            await File.WriteAllTextAsync(outputPath, JsonSerializer.Serialize(new { passed = false, checks, error = ex.Message }));
            return 1;
        }
    }
}
