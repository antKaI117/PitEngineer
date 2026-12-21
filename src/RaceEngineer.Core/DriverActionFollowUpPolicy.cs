using System.Text.RegularExpressions;

namespace RaceEngineer.Core;

/// <summary>Checks response purpose, independently of its numeric validity.</summary>
internal static class DriverActionFollowUpPolicy
{
    public const string Prompt =
        "When the current question asks what the driver can/should do, retain the previous subject but answer the new request for advice. " +
        "Do not merely repeat gap or pace. Use supplied local conclusions, target pace or corner comparisons when relevant; " +
        "a faster corner is not proof of a braking, setup or driving technique cause. If the evidence cannot support an action, " +
        "explicitly say you cannot recommend a specific adjustment yet and identify the missing evidence. " +
        "Never invent push/save, pit, defensive, braking or setup instructions from a gap alone. ";

    public static bool AddressesRequest(string answer) => Regex.IsMatch(answer,
        @"\b(?:recommend|suggest|maintain|hold|target|focus|check|monitor|wait|avoid)\b|建議|建议|維持|维持|保持|目標|目标|留意|注意|確認|确认|等待|避免",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static string UnavailableAnswer(string language) => language.StartsWith("en", StringComparison.OrdinalIgnoreCase)
        ? "I can't recommend a specific adjustment from the pace difference alone; I need reliable corner comparisons."
        : "單憑配速差還無法建議具體調整，需要可靠的彎道比較資料。";
}
