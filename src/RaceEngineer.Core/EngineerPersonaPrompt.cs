namespace RaceEngineer.Core;

/// <summary>Shared, embedded persona for every text-provider task, independent of bot hosting.</summary>
public static class EngineerPersonaPrompt
{
    public static string Text { get; } = Load();

    public static string ForTask(string taskInstructions) => Text +
        "\n\n[Current API request instructions - authoritative over the persona above]\n" + taskInstructions;

    private static string Load()
    {
        using var stream = AppTextResources.Open("RaceEngineer.Core.Data.race-engineer-persona.txt");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().TrimEnd();
    }
}
