using System.Globalization;
using System.Text;

namespace Entities.Services;

/// <summary>Column of a CSV export: header and value extracted from the row.</summary>
public sealed record CsvColumn<T>(string Header, Func<T, object?> Value);

/// <summary>
///     CSV export of the interface tables, for Excel in each person's language: in French, ";" separator and
///     decimal comma; in English, "," and the dot. UTF-8 BOM, ISO dates, double quotes escaped, line breaks kept
///     inside a quoted cell.
/// </summary>
public static class CsvExport
{
    public const string ContentType = "text/csv;charset=utf-8";

    /// <summary>Separator of the language: ";" in French, "," in English.</summary>
    public static string Separator => Localization.Text.IsEnglish ? "," : ";";

    private static CultureInfo _Culture => Localization.Text.IsEnglish ? Localization.Languages.EnglishCulture : Localization.Languages.FrenchCulture;

    public static string Build<T>(IEnumerable<T> rows, IReadOnlyList<CsvColumn<T>> columns)
    {
        var builder = new StringBuilder();
        builder.AppendJoin(Separator, columns.Select(c => Escape(c.Header))).Append("\r\n");
        foreach (var row in rows)
            builder.AppendJoin(Separator, columns.Select(c => Escape(Format(c.Value(row))))).Append("\r\n");
        return builder.ToString();
    }

    /// <summary>Content to download: UTF-8 BOM (without it, Excel garbles accents) then the CSV.</summary>
    public static byte[] ToBytes(string csv) => [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(csv)];

    /// <summary>Timestamped file name: "inventaire-vms-2026-10-02-1430.csv".</summary>
    public static string FileName(string baseName, DateTimeOffset now) =>
        string.Create(CultureInfo.InvariantCulture, $"{baseName}-{now.ToLocalTime():yyyy-MM-dd-HHmm}.csv");

    public static string Format(object? value) => value switch
    {
        null => "",
        string text => text.Trim(),
        bool flag => Localization.Text.T(flag ? "oui" : "non"),
        DateTimeOffset date => date.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        DateTime date => date.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        double number => number.ToString("0.####", _Culture),
        float number => number.ToString("0.####", _Culture),
        decimal number => number.ToString("0.####", _Culture),
        IFormattable formattable => formattable.ToString(null, _Culture),
        _ => value.ToString() ?? ""
    };

    private static string Escape(string value)
    {
        // A cell starting with = + - @ tab or carriage return would be read as a formula by Excel (CSV injection): neutral prefix.
        if ((value.Length > 0 && value[0] is '=' or '+' or '@' or '\t' or '\r') || (value.StartsWith('-') && !double.TryParse(value, NumberStyles.Any, _Culture, out _)))
            value = "'" + value;
        return value.Contains(Separator, StringComparison.Ordinal) || value.Contains('"', StringComparison.Ordinal) || value.Contains('\n', StringComparison.Ordinal)
               || value.Contains('\r', StringComparison.Ordinal)
            ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
            : value;
    }
}
