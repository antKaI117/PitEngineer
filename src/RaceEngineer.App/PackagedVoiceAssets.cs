using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using RaceEngineer.Core;

namespace RaceEngineer.App;

internal static class PackagedVoiceAssets
{
    public static bool Exists(string baseDirectory) => File.Exists(ManifestPath(baseDirectory));
    private static string ManifestPath(string baseDirectory) => Path.Combine(baseDirectory, "voice-runtime", "package.json");

    public static bool IsEnglishOnly(string baseDirectory)
    {
        if (!Exists(baseDirectory)) return false;
        using var document = JsonDocument.Parse(File.ReadAllText(ManifestPath(baseDirectory)));
        return IsEnglishOnly(document.RootElement);
    }

    private static bool IsEnglishOnly(JsonElement manifest) =>
        manifest.TryGetProperty("edition", out var edition) && edition.GetString() == "EnglishTTS";

    public static string Resolve(string root, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative))
            throw new InvalidDataException("Package asset paths must be relative.");
        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(fullRoot, relative));
        if (!full.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Package asset path escapes its directory.");
        return full;
    }

    public static void Apply(EngineerSettings settings, string baseDirectory)
    {
        if (!Exists(baseDirectory)) return;
        var root = Path.Combine(baseDirectory, "voice-runtime");
        using var document = JsonDocument.Parse(File.ReadAllText(ManifestPath(baseDirectory)));
        var manifest = document.RootElement;
        if (manifest.GetProperty("schemaVersion").GetInt32() != 1)
            throw new InvalidDataException("Unsupported voice package manifest.");
        string Asset(string key) => Resolve(root, manifest.GetProperty(key).GetString()!);
        string FileDefault(string current, string key) => File.Exists(current) ? current : Asset(key);
        string DirectoryDefault(string current, string key) => Directory.Exists(current) ? current : Asset(key);
        settings.LocalVoiceRuntimePath = FileDefault(settings.LocalVoiceRuntimePath, "runtimePython");
        settings.LocalPiperEnglishModel = FileDefault(settings.LocalPiperEnglishModel, "englishModel");
        settings.LocalFfmpegExecutable = FileDefault(settings.LocalFfmpegExecutable, "ffmpeg");
        if (IsEnglishOnly(manifest))
        {
            settings.VoiceLanguage = "en";
            settings.LocalChineseTtsEngine = "piper";
            settings.LocalPiperChineseModel = "";
            settings.LocalMeloPython = settings.LocalMeloSource = settings.LocalMeloData = "";
        }
        else
        {
            settings.LocalMeloPython = FileDefault(settings.LocalMeloPython, "meloPython");
            settings.LocalMeloSource = DirectoryDefault(settings.LocalMeloSource, "meloSource");
            settings.LocalMeloData = DirectoryDefault(settings.LocalMeloData, "meloData");
        }
        if (manifest.TryGetProperty("sttEngine", out var sttEngine))
        {
            settings.LocalSttEngine = sttEngine.GetString()!;
            settings.LocalWhisperModel = Asset("sttModel");
        }
        else if (string.IsNullOrWhiteSpace(settings.LocalSttEngine)) settings.LocalSttEngine = "sherpa-onnx";
    }

    public static async Task VerifyAsync(string baseDirectory, Action<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!Exists(baseDirectory)) return;
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(ManifestPath(baseDirectory), cancellationToken));
        var files = document.RootElement.GetProperty("integrity").EnumerateArray().ToArray();
        if (files.Length == 0) throw new InvalidDataException("Voice package has no integrity records.");
        for (var index = 0; index < files.Length; index++)
        {
            var item = files[index];
            var path = Resolve(Path.Combine(baseDirectory, "voice-runtime"), item.GetProperty("path").GetString()!);
            await using var stream = File.OpenRead(path);
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken));
            if (!hash.Equals(item.GetProperty("sha256").GetString(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Voice asset is damaged; reinstall the package: " + Path.GetFileName(path));
            progress?.Invoke((index + 1) * 100 / files.Length);
        }
    }
}
