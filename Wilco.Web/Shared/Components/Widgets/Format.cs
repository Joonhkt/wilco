using System.Globalization;
using Entities.Localization;
using Entities.Services;

namespace Wilco.Shared.Components.Widgets;

/// <summary>Formats of the steering widgets (GB, TB, euros, weeks), in French.</summary>
internal static class Format
{
    private static CultureInfo _Culture => CultureInfo.CurrentCulture;

    public static string Gb(double value) => string.Create(_Culture, $"{value:#,##0.#} {Text.T("Go")}");

    public static string Tb(double value) => string.Create(_Culture, $"{value:#,##0.##} {Text.T("To")}");

    /// <summary>Amount: to the nearest euro above 100 €, to the cent below (unit costs).</summary>
    public static string Euros(double value) =>
        Math.Abs(value) >= 100 ? string.Create(_Culture, $"{value:#,##0} €") : string.Create(_Culture, $"{value:#,##0.##} €");

    public static string Number(double value) => string.Create(_Culture, $"{value:#,##0.#}");

    public static string Date(DateOnly date) => DisplayFormat.Date(date);

    public static string ShortDate(DateOnly date) => date.ToString("dd/MM", _Culture);

    /// <summary>"2026-09" → "sept. 2026".</summary>
    public static string Month(string month) =>
        DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date.ToString("MMM yyyy", _Culture)
            : month;
}
