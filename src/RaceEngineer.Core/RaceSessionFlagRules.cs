namespace RaceEngineer.Core;

/// <summary>
/// Shared interpretation of iRacing session flags that neutralize race pace.
/// A lap touched by any of these flags is retained for history, but excluded
/// from pace, gap-trend and catch predictions.
/// </summary>
public static class RaceSessionFlagRules
{
    public const int Yellow = 0x0008;
    public const int YellowWaving = 0x0100;
    public const int Caution = 0x4000;
    public const int CautionWaving = 0x8000;

    public static bool IsFullCourseCaution(int flags) =>
        (flags & (Caution | CautionWaving)) != 0;

    public static bool IsYellowOrCaution(int flags) =>
        (flags & (Yellow | YellowWaving | Caution | CautionWaving)) != 0;
}
