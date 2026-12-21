using System.IO;

namespace RaceEngineer.App;

internal static class SessionSecretLoader
{
    private const string EnvironmentVariable = "RACE_ENGINEER_POE_API_KEY";
    private const string FileName = "apikey.txt";
    private const string SolutionName = "iRacingRaceEngineer.sln";

    public static string LoadPoeApiKey()
    {
        var configured = Environment.GetEnvironmentVariable(EnvironmentVariable)?.Trim();
        if (!string.IsNullOrWhiteSpace(configured)) return configured;
        if (PackagedVoiceAssets.Exists(AppContext.BaseDirectory)) return "";

        foreach (var directory in CandidateDirectories())
        {
            var path = Path.Combine(directory, FileName);
            try
            {
                if (!File.Exists(path)) continue;
                var value = File.ReadAllText(path).Trim();
                if (!string.IsNullOrWhiteSpace(value)) return value;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        return "";
    }

    private static IEnumerable<string> CandidateDirectories()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            DirectoryInfo? directory;
            try { directory = new DirectoryInfo(Path.GetFullPath(start)); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { continue; }

            for (var depth = 0; directory is not null && depth < 8; depth++, directory = directory.Parent)
            {
                if (!seen.Add(directory.FullName)) continue;
                if (depth == 0 || File.Exists(Path.Combine(directory.FullName, SolutionName)))
                    yield return directory.FullName;
            }
        }
    }
}
