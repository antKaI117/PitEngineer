using RaceEngineer.Core;

namespace RaceEngineer.App;

internal sealed record RadioKeyOption(int VirtualKey, string Label);

internal static class RadioHotkeys
{
    public static IReadOnlyList<RadioKeyOption> Options { get; } =
        Enumerable.Range(0x70, 24).Select(key => new RadioKeyOption(key, $"F{key - 0x6F}"))
        .Concat(Enumerable.Range(0x41, 26).Select(key => new RadioKeyOption(key, ((char)key).ToString())))
        .Concat(Enumerable.Range(0x30, 10).Select(key => new RadioKeyOption(key, ((char)key).ToString())))
        .Concat(Enumerable.Range(0x60, 10).Select(key => new RadioKeyOption(key, $"Num {key - 0x60}")))
        .Concat(new[] { new RadioKeyOption(0x20, "Space"), new(0x21, "Page Up"), new(0x22, "Page Down"),
            new(0x24, "Home"), new(0x23, "End"), new(0x2D, "Insert"), new(0x2E, "Delete"),
            new(0x13, "Pause"), new(0x91, "Scroll Lock") }).ToArray();

    public static string Label(int key) => Options.FirstOrDefault(option => option.VirtualKey == key)?.Label ?? $"VK {key:X2}";
    public static bool IsValidPair(int ptt, int report) => ptt != report &&
        Options.Any(option => option.VirtualKey == ptt) && Options.Any(option => option.VirtualKey == report);

    public static void Normalize(EngineerSettings settings)
    {
        if (!Options.Any(option => option.VirtualKey == settings.PttVirtualKey)) settings.PttVirtualKey = 0x78;
        if (!Options.Any(option => option.VirtualKey == settings.ReportVirtualKey) || settings.ReportVirtualKey == settings.PttVirtualKey)
            settings.ReportVirtualKey = settings.PttVirtualKey == 0x79 ? 0x78 : 0x79;
    }
}
