using System.Globalization;
using System.Text;
using Entities.Localization;
using Entities.Models;

namespace Entities.Services;

/// <summary>Piece of a text, highlighted when it matches the search.</summary>
public sealed record HighlightSegment(string Text, bool Match);

/// <summary>
///     Settings page, "search first" (pure core): search ignoring case and accents ("delai" finds "Délai"), highlighting of the searched
///     words, ranking (label before explanation), − / + buttons of a numeric value and position of a value on its scale.
/// </summary>
public static class SettingSearch
{
    /// <summary>Searched words, folded (lowercase, without accents).</summary>
    public static IReadOnlyList<string> Words(string? query) =>
        Fold(query ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>The setting contains all the words (label, explanation, group or key); any setting matches without a word.</summary>
    public static bool Matches(SettingDto setting, IReadOnlyList<string> words)
    {
        if (words.Count == 0)
            return true;
        var haystack = Fold($"{setting.Label} {setting.Description} {setting.Group} {setting.Key}");
        return words.All(w => haystack.Contains(w, StringComparison.Ordinal));
    }

    /// <summary>Rank of a result: 0 when all the words are in the label, 1 otherwise (found through the explanation, the group or the key).</summary>
    public static int Rank(SettingDto setting, IReadOnlyList<string> words)
    {
        var label = Fold(setting.Label);
        return words.All(w => label.Contains(w, StringComparison.Ordinal)) ? 0 : 1;
    }

    /// <summary>Matching settings, those found by label first, otherwise in catalog order.</summary>
    public static IReadOnlyList<SettingDto> Filter(IEnumerable<SettingDto> settings, string? query, bool onlyChanged)
    {
        var words = Words(query);
        return settings
            .Where(s => !onlyChanged || AdministrationOverview.IsModified(s))
            .Where(s => Matches(s, words))
            .Select((s, index) => (Setting: s, Index: index))
            .OrderBy(x => words.Count == 0 ? 0 : Rank(x.Setting, words))
            .ThenBy(x => x.Index)
            .Select(x => x.Setting)
            .ToList();
    }

    /// <summary>The text cut into pieces, those matching a searched word being marked (ignoring case and accents).</summary>
    public static IReadOnlyList<HighlightSegment> Highlight(string? text, IReadOnlyList<string> words)
    {
        text ??= "";
        if (text.Length == 0)
            return [];

        var marked = new bool[text.Length];
        var (folded, origin) = FoldWithOrigin(text);
        foreach (var word in words.Where(w => w.Length > 0))
        {
            for (var start = folded.IndexOf(word, StringComparison.Ordinal); start >= 0;
                 start = folded.IndexOf(word, start + 1, StringComparison.Ordinal))
            {
                for (var i = start; i < start + word.Length; i++)
                    marked[origin[i]] = true;
            }
        }

        var segments = new List<HighlightSegment>();
        var from = 0;
        for (var i = 1; i <= text.Length; i++)
        {
            if (i < text.Length && marked[i] == marked[from])
                continue;
            segments.Add(new HighlightSegment(text[from..i], marked[from]));
            from = i;
        }

        return segments;
    }

    /// <summary>
    ///     Value after a press on − (<paramref name="direction" /> negative) or +: a step of 1 for an integer, of the last decimal digit of
    ///     the value or of the default for a decimal (a hundredth at the finest), bounded. An unreadable input starts again from the value in use. Nothing
    ///     for a setting that is not a number.
    /// </summary>
    public static string? Step(SettingDto setting, string? draft, int direction)
    {
        if (setting.Type is not (SettingType.Integer or SettingType.Decimal) || direction == 0)
            return null;

        var current = Parse(draft) ?? Parse(setting.Value) ?? Parse(setting.Default) ?? 0;
        var decimals = setting.Type == SettingType.Integer ? 0 : Math.Min(2, Math.Max(Decimals(draft), Decimals(setting.Default)));
        // Next step on the step grid (0.125 + 0.01 → 0.13), counted in whole steps to avoid floating-point discrepancies.
        var step = Math.Pow(10, -decimals);
        var steps = Math.Round(current / step, 6);
        var next = (direction > 0 ? Math.Floor(steps) + 1 : Math.Ceiling(steps) - 1) / Math.Pow(10, decimals);
        if (setting.Min is { } min)
            next = Math.Max(next, min);
        if (setting.Max is { } max)
            next = Math.Min(next, max);
        return next.ToString(setting.Type == SettingType.Integer ? "0" : "0.####", CultureInfo.InvariantCulture);
    }

    /// <summary>
    ///     Subsection of a setting in its theme (view A of the Settings page): the beginning of the label before ":" ("Services: re-read"
    ///     → "Services", "Re-read"); without a prefix, "General" and the whole label.
    /// </summary>
    /// <summary>
    ///     Subsection of a setting: the beginning of its label; without one ("Dashboard RAM threshold"), the page it configures, read from its key
    ///     (Interface › General mixed some thirty settings of the dashboard, the pages and the inventory). Otherwise "General".
    /// </summary>
    public static (string Section, string Label) Section(SettingDto setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        var (section, label) = Section(setting.Label);
        if (section != Text.T("Général"))
            return (section, label);
        var page = _KeySections.FirstOrDefault(p => setting.Key.StartsWith(p.Prefix, StringComparison.Ordinal)).Page;
        return (page is null ? section : Text.T(page), label);
    }

    /// <summary>Configured page, from the beginning of the key (the name of the section, translated on display).</summary>
    private static readonly (string Prefix, string Page)[] _KeySections =
    [
        ("interface.dashboard.", "Tableau de bord"), ("interface.vm.", "Fiche d'une VM"), ("interface.noeud.", "Fiche d'un nœud"),
        ("interface.datacenter.", "Fiche d'un datacenter"), ("interface.datacenters.", "Page Datacenters"), ("interface.inventaire.", "Inventaire"),
        ("interface.rapports.", "Rapports"), ("interface.ceph.", "Page Ceph"), ("interface.direct.", "En direct"), ("securite.portail.", "Portail client")
    ];

    public static (string Section, string Label) Section(string label)
    {
        ArgumentNullException.ThrowIfNull(label);
        // "Section : libellé" in French, "Section: label" in English.
        var cut = label.IndexOf(" : ", StringComparison.Ordinal);
        var width = 3;
        if (cut <= 0)
            (cut, width) = (label.IndexOf(": ", StringComparison.Ordinal), 2);
        if (cut <= 0)
            return (Text.T("Général"), label);
        var rest = label[(cut + width)..].Trim();
        // First letter capitalized, except an acronym ("vCPU suggestions" stays as is).
        var keep = rest.Length == 0 || (rest.Length > 1 && char.IsUpper(rest[1]));
        return (label[..cut].Trim(), rest.Length == 0 ? label : keep ? rest : char.ToUpper(rest[0], CultureInfo.CurrentCulture) + rest[1..]);
    }

    /// <summary>Position (0 to 100 %) of a value on the scale of its bounds; nothing without both bounds or for an unreadable value.</summary>
    public static double? Position(SettingDto setting, string? value)
    {
        if (setting.Type is not (SettingType.Integer or SettingType.Decimal) || setting is not { Min: { } min, Max: { } max } || max <= min)
            return null;
        return Parse(value) is { } number ? Math.Clamp((number - min) / (max - min) * 100, 0, 100) : null;
    }

    /// <summary>Number read with a dot or a comma, like the page input.</summary>
    private static double? Parse(string? text) =>
        double.TryParse((text ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number)
            ? number
            : null;

    private static int Decimals(string? text)
    {
        var normalized = (text ?? "").Trim().Replace(',', '.');
        var dot = normalized.IndexOf('.', StringComparison.Ordinal);
        return dot < 0 || Parse(normalized) is null ? 0 : normalized.Length - dot - 1;
    }

    /// <summary>Lowercase without accents, ligatures expanded ("nœud" is searched as "noeud"), typographic apostrophe straightened.</summary>
    private static string Fold(string text) => FoldWithOrigin(text).Folded;

    /// <summary>Folded text and, for each of its characters, the position of the original character (to highlight the displayed text).</summary>
    private static (string Folded, int[] Origin) FoldWithOrigin(string text)
    {
        var folded = new StringBuilder(text.Length);
        var origin = new List<int>(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = char.ToLowerInvariant(text[i]);
            var replacement = c switch
            {
                '’' or '‘' => "'",
                'œ' => "oe",
                'æ' => "ae",
                _ when char.IsSurrogate(c) => c.ToString(),
                _ => c.ToString().Normalize(NormalizationForm.FormD)[..1]
            };
            foreach (var r in replacement)
            {
                folded.Append(r);
                origin.Add(i);
            }
        }

        return (folded.ToString(), origin.ToArray());
    }
}
