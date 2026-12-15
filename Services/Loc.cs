namespace VpnShareBridge.Services;

public static class Loc
{
    public static string CurrentLanguage { get; set; } = "fa";

    public static bool IsEnglish =>
        string.Equals(CurrentLanguage, "en", StringComparison.OrdinalIgnoreCase);

    public static string Normalize(string? lang) =>
        string.Equals(lang, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "fa";

    public static string Tr(string fa, string en) => IsEnglish ? en : fa;
}
