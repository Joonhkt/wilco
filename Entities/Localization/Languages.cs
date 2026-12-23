using System.Globalization;

namespace Entities.Localization;

/// <summary>Interface languages: the original French, and English; short code in the database and in Settings.</summary>
public static class Languages
{
    public const string French = "fr";
    public const string English = "en";

    /// <summary>Cultures for dates and numbers: French, and United Kingdom English (day/month/year, 24 h).</summary>
    public static readonly CultureInfo FrenchCulture = CultureInfo.GetCultureInfo("fr-FR");

    public static readonly CultureInfo EnglishCulture = CultureInfo.GetCultureInfo("en-GB");

    public static IReadOnlyList<string> All { get; } = [French, English];

    public static IReadOnlyList<CultureInfo> Cultures { get; } = [FrenchCulture, EnglishCulture];

    /// <summary>Known code, otherwise null (missing or old value).</summary>
    public static string? Normalize(string? language) =>
        language?.Trim().ToLowerInvariant() is { } code && All.Contains(code) ? code : null;

    public static CultureInfo CultureOf(string? language) => Normalize(language) == English ? EnglishCulture : FrenchCulture;

    /// <summary>Language in effect: the one chosen by the person, otherwise the one from Settings, otherwise French.</summary>
    public static string Effective(string? chosen, string? fallback) => Normalize(chosen) ?? Normalize(fallback) ?? French;
}
