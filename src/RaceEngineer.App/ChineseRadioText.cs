using System.Runtime.InteropServices;
using System.Text;

namespace RaceEngineer.App;

/// <summary>Windows presentation adapter for simplified Chinese radio and speech.</summary>
internal static class ChineseRadioText
{
    public static string Format(string text, string language)
    {
        if (string.IsNullOrEmpty(text) || language.StartsWith("en", StringComparison.OrdinalIgnoreCase) ||
            !OperatingSystem.IsWindows()) return text;
        // Windows preserves the ambiguous character 乾. Resolve only known dry
        // racing terms, keeping names such as 乾隆 intact.
        text = text.Replace("乾燥", "干燥", StringComparison.Ordinal)
            .Replace("乾胎", "干胎", StringComparison.Ordinal).Replace("乾地", "干地", StringComparison.Ordinal)
            .Replace("乾淨", "干净", StringComparison.Ordinal).Replace("後", "后", StringComparison.Ordinal)
            .Replace("於", "于", StringComparison.Ordinal).Replace("麽", "么", StringComparison.Ordinal);
        const uint simplifiedChinese = 0x02000000;
        var length = LCMapStringEx("zh-CN", simplifiedChinese, text, -1, null, 0, IntPtr.Zero, IntPtr.Zero, 0);
        if (length <= 0) return text;
        var output = new StringBuilder(length);
        return LCMapStringEx("zh-CN", simplifiedChinese, text, -1, output, length,
            IntPtr.Zero, IntPtr.Zero, 0) > 0 ? output.ToString() : text;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int LCMapStringEx(string locale, uint flags, string source, int sourceLength,
        StringBuilder? destination, int destinationLength, IntPtr version, IntPtr reserved, nint sortHandle);
}
