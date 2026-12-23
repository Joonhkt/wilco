using System.Text.Json;
using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Pure core of the configuration drift of a client: extra variables (JSON) of its Semaphore environment compared with those of the
///     model environment, excluding variables specific to each client ("vpn_*" patterns). Values are compared as JSON (a number and
///     its string differ), shown as text; secrets are never read (Semaphore does not give them).
/// </summary>
public static class ConfigDrift
{
    private const int MaxValueLength = 200;

    /// <summary>Masked value of a sensitive variable.</summary>
    public const string Masked = "••••••";

    /// <summary>Drifts (differences, missing variables, extra variables) by name, and number of variables compared.</summary>
    /// <exception cref="JsonException">Unreadable JSON.</exception>
    public static (IReadOnlyList<ConfigDriftLineDto> Lines, int Compared) Compare(string? modelJson, string? clientJson, string? ignoredPatterns)
    {
        var model = Read(modelJson);
        var client = Read(clientJson);
        var ignored = Patterns(ignoredPatterns);
        var names = model.Keys.Union(client.Keys, StringComparer.Ordinal).Where(n => !ignored.Any(p => p.IsMatch(n)))
            .OrderBy(n => n, StringComparer.Ordinal).ToList();
        var lines = new List<ConfigDriftLineDto>();
        foreach (var name in names)
        {
            var inModel = model.TryGetValue(name, out var expected);
            var inClient = client.TryGetValue(name, out var actual);
            var sensitive = IsSensitive(name);
            if (inModel && !inClient)
                lines.Add(new ConfigDriftLineDto(name, Display(expected, sensitive), null, ConfigDriftStatus.Missing));
            else if (!inModel && inClient)
                lines.Add(new ConfigDriftLineDto(name, null, Display(actual, sensitive), ConfigDriftStatus.Extra));
            else if (!JsonElement.DeepEquals(expected, actual))
                lines.Add(new ConfigDriftLineDto(name, Display(expected, sensitive), Display(actual, sensitive), ConfigDriftStatus.Different));
        }

        return (lines, names.Count);
    }

    /// <summary>Drift to report (orange): a different value or a model variable missing; extra variables are allowed.</summary>
    public static ClientCheckLevel Level(IEnumerable<ConfigDriftLineDto> lines) =>
        lines.Any(l => l.Status is ConfigDriftStatus.Different or ConfigDriftStatus.Missing) ? ClientCheckLevel.Warning : ClientCheckLevel.Ok;

    /// <summary>Does the name match one of the patterns (comma separated, "*" = any sequence of characters, case-insensitive)?</summary>
    public static bool IsIgnored(string name, string? patterns) => Patterns(patterns).Any(p => p.IsMatch(name));

    private static List<Regex> Patterns(string? patterns) =>
    [
        .. TextRules.CommaList(patterns)
            .Select(p => new Regex("^" + Regex.Escape(p).Replace("\\*", ".*", StringComparison.Ordinal) + "$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)))
    ];

    private static Dictionary<string, JsonElement> Read(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new JsonException("Objet JSON attendu.");
        return document.RootElement.EnumerateObject().GroupBy(p => p.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Last().Value.Clone(), StringComparer.Ordinal);
    }

    /// <summary>
    ///     Variable that looks like a secret put by mistake in the extra variables (password, token, key): compared, never shown.
    /// </summary>
    public static bool IsSensitive(string name) =>
        _Sensitive.Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase));

    private static readonly string[] _Sensitive = ["pass", "pwd", "mdp", "secret", "token", "jeton", "key", "credential"];

    private static bool HoldsSensitive(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Object => value.EnumerateObject().Any(p => IsSensitive(p.Name) || HoldsSensitive(p.Value)),
        JsonValueKind.Array => value.EnumerateArray().Any(HoldsSensitive),
        _ => false
    };

    private static string Display(JsonElement value, bool sensitive)
    {
        // Secret stored further down ("db": { "password": … }): the whole value is masked.
        if (sensitive || HoldsSensitive(value))
            return Masked;
        var text = value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.GetRawText();
        return text.Length <= MaxValueLength ? text : text[..MaxValueLength] + "…";
    }
}
