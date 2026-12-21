using System;
using System.IO;

namespace RaceEngineer.App;

internal static class PiperVoiceModel
{
    public static bool IsAvailable(string path) =>
        !string.IsNullOrWhiteSpace(path) &&
        string.Equals(Path.GetExtension(path), ".onnx", StringComparison.OrdinalIgnoreCase) &&
        File.Exists(path) && File.Exists(path + ".json");
}
