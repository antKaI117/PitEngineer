using System.Text.Json;
using RaceEngineer.Core;
using RaceEngineer.App;

internal static class PackagedVoiceDefaultsTests
{
    public static async Task RunAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "race-first-run-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var assets = Path.Combine(root, "voice-runtime");
            Directory.CreateDirectory(assets);
            File.WriteAllText(Path.Combine(assets, "package.json"), JsonSerializer.Serialize(new
            {
                schemaVersion = 1, runtimePython = "python/python.exe", englishModel = "en.onnx",
                ffmpeg = "ffmpeg.exe", sttEngine = "faster-whisper", sttModel = "models/faster-whisper-small",
                meloPython = "melo/python/python.exe", meloSource = "melo/source", meloData = "melo/data"
            }));
            var store = new EngineerSettingsStore(Path.Combine(root, "profile"), root);
            var fresh = new EngineerSettings();
            store.LoadInto(fresh);
            Check(fresh.UseLocalVoiceRuntime && fresh.LocalChineseTtsEngine == "melo", "Fresh install needs local STT and Chinese TTS");
            Check(fresh.LocalSttEngine == "faster-whisper", "Manifest STT engine not selected");
            Check(fresh.VoiceLanguage == "zh-CN" && fresh.PackagedVoiceDefaultsVersion == 1, "Fresh defaults not versioned");
            Check(fresh.LocalWhisperModel == Path.Combine(assets, "models", "faster-whisper-small"), "Bundled STT path missing");
            // Applying provider settings copies the model picker first. The package
            // must replace the old picker-derived python/models path before startup.
            var packagedWhisper = fresh.LocalWhisperModel;
            fresh.LocalWhisperModel = Path.Combine(assets, "python", "models", "faster-whisper-small");
            store.ApplyDefaults(fresh);
            Check(fresh.LocalWhisperModel == packagedWhisper, "Provider settings overwrote the packaged Whisper model path");
            Check(fresh.LocalMeloPython == Path.Combine(assets, "melo", "python", "python.exe"), "Bundled TTS path missing");
            Check(!fresh.UseVoiceServer && !fresh.EnablePitCommands, "Onboarding enabled remote routing or commands");

            // Existing legacy JSON with Local STT false, but no usable external route.
            var legacy = new EngineerSettings { UseLocalVoiceRuntime = false, VoiceLanguage = "en",
                PttVirtualKey = 0x75, ReportVirtualKey = 0x76, Provider = "DeepSeek", Model = "custom-model" };
            store.Save(legacy);
            var restored = new EngineerSettings(); store.LoadInto(restored);
            Check(restored.UseLocalVoiceRuntime && restored.LocalChineseTtsEngine == "melo", "Unconfigured legacy profile not repaired");
            Check(restored.VoiceLanguage == "en" && restored.PttVirtualKey == 0x75 && restored.ReportVirtualKey == 0x76,
                "Migration changed language or hotkeys");
            Check(restored.Provider == "DeepSeek" && restored.Model == "custom-model", "Migration changed provider");

            // Once initialized, an explicit opt-out must remain off across repeated loads and UI default application.
            restored.UseLocalVoiceRuntime = false;
            restored.LocalChineseTtsEngine = "piper";
            restored.ApiKey = "synthetic-provider-secret";
            restored.TranscriptionApiKey = "synthetic-stt-secret";
            restored.VoiceServerToken = "synthetic-server-secret";
            store.Save(restored);
            var json = File.ReadAllText(Path.Combine(root, "profile", "settings.json"));
            Check(!json.Contains("synthetic-"), "Credential persisted");
            for (var i = 0; i < 2; i++)
            {
                var optOut = new EngineerSettings(); store.LoadInto(optOut); store.ApplyDefaults(optOut);
                Check(!optOut.UseLocalVoiceRuntime && optOut.LocalChineseTtsEngine == "piper", "Explicit opt-out overwritten");
                Check(optOut.PackagedVoiceDefaultsVersion == 1, "Version did not round-trip");
                store.Save(optOut);
            }

            foreach (var external in new[] {
                new EngineerSettings { TranscriptionBaseUrl = "https://example.invalid/v1", VoiceLanguage = "en" },
                new EngineerSettings { UseVoiceServer = true, VoiceLanguage = "en" }
            })
            {
                store.Save(external);
                var loaded = new EngineerSettings(); store.LoadInto(loaded);
                Check(!loaded.UseLocalVoiceRuntime && loaded.VoiceLanguage == "en", "External route overridden");
                Check(loaded.UseVoiceServer == external.UseVoiceServer && loaded.TranscriptionBaseUrl == external.TranscriptionBaseUrl,
                    "External route changed");
            }

            var model = Path.Combine(root, "custom.onnx");
            File.WriteAllText(model, "fixture"); File.WriteAllText(model + ".json", "{}");
            store.Save(new EngineerSettings { LocalChineseTtsEngine = "piper", LocalPiperChineseModel = model });
            var custom = new EngineerSettings(); store.LoadInto(custom);
            Check(custom.UseLocalVoiceRuntime && custom.LocalChineseTtsEngine == "piper", "Valid custom Chinese voice replaced");

            // An older settings file can omit the flag entirely.
            File.WriteAllText(Path.Combine(root, "profile", "settings.json"), "{\"Language\":\"en\"}");
            var missingFlag = new EngineerSettings(); store.LoadInto(missingFlag);
            Check(missingFlag.UseLocalVoiceRuntime && missingFlag.Language == "en", "Missing old flag not repaired");
            File.WriteAllText(Path.Combine(root, "profile", "settings.json"), "{broken");
            var corrupt = new EngineerSettings(); store.LoadInto(corrupt);
            Check(corrupt.UseLocalVoiceRuntime, "Corrupt settings prevented packaged defaults");

            File.WriteAllText(Path.Combine(assets, "package.json"), JsonSerializer.Serialize(new
            {
                schemaVersion = 1, edition = "EnglishTTS", runtimePython = "python/python.exe",
                englishModel = "en.onnx", ffmpeg = "ffmpeg.exe", sttEngine = "faster-whisper",
                sttModel = "models/faster-whisper-small"
            }));
            var englishStore = new EngineerSettingsStore(Path.Combine(root, "english-profile"), root);
            var english = new EngineerSettings(); englishStore.LoadInto(english);
            Check(english.UseLocalVoiceRuntime && english.LocalSttEngine == "faster-whisper" &&
                english.VoiceLanguage == "en" && english.LocalChineseTtsEngine != "melo",
                "English-only first-run defaults incorrect");
            englishStore.Save(new EngineerSettings
            {
                Language = "zh-CN", SttLanguage = "zh-CN", VoiceLanguage = "zh-CN",
                LocalChineseTtsEngine = "melo", LocalPiperChineseModel = model
            });
            englishStore.LoadInto(english);
            Check(english.Language == "zh-CN" && english.SttLanguage == "zh-CN" &&
                english.VoiceLanguage == "en" && string.IsNullOrEmpty(english.LocalPiperChineseModel),
                "English-only TTS changed UI/STT languages or retained a Chinese voice");

            var nonPackagedRoot = Path.Combine(root, "development"); Directory.CreateDirectory(nonPackagedRoot);
            var development = new EngineerSettings();
            new EngineerSettingsStore(Path.Combine(nonPackagedRoot, "profile"), nonPackagedRoot).LoadInto(development);
            Check(!development.UseLocalVoiceRuntime && development.PackagedVoiceDefaultsVersion == 0,
                "Development build enabled a missing local runtime");
            development.LocalSttEngine = "faster-whisper";
            development.LocalWhisperModel = Path.Combine(nonPackagedRoot, "removed-model");
            new EngineerSettingsStore(Path.Combine(nonPackagedRoot, "profile"), nonPackagedRoot).ApplyDefaults(development);
            Check(development.LocalWhisperModel == "small", "Removed development model path not repaired");
            var failure = VoiceStartupDiagnostic.Capture(VoiceStartupStage.SttWarmup,
                new OperationCanceledException("private error text"), TimeSpan.FromSeconds(90), TimeSpan.FromSeconds(95));
            await failure.TrySaveAsync(root);
            var startupLog = File.ReadAllText(Path.Combine(root, "voice-startup-failure.json"));
            Check(startupLog.Contains("SttWarmup") && startupLog.Contains("timeout") &&
                startupLog.Contains("90000") && startupLog.Contains("95000") && !startupLog.Contains("private error text"),
                "Voice startup diagnostic did not preserve safe stage and elapsed time");
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }
}
