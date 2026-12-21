namespace RaceEngineer.Core;

/// <summary>Radio categories, independent of the raw SDK/recording compound label.</summary>
public static class TyrePresentation
{
    public static string Chinese(string? raw) => Category(raw) switch
    {
        "Dry" => "乾胎", "Wet" => "雨胎", _ => "未知胎種"
    };
    public static string? Category(string? raw) => raw?.Trim().ToLowerInvariant() switch
    {
        "dry" or "slick" or "slicks" or "hard" or "medium" or "soft" or "qualifying" => "Dry",
        "wet" or "wets" or "rain" => "Wet",
        _ => null
    };
}
