using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Resources;
using System.Text;
using System.Text.RegularExpressions;
using Entities.Resources;

namespace Entities.Localization;

/// <summary>
///     A text written from Messages, rendered in each language (pure core, tested): the text is recognized by its template
///     ("Labo : création de {0}", in either language), its values are taken as is, then the same template is rendered in
///     each language. Used for texts written once (title and steps of a job) then read in each person's language, without changing whoever
///     writes them. A value that is itself a Messages text of several words ("Démarrer web-01" in "{0} : {1}") is rendered
///     too; a single word (VM name) stays as is. An unrecognized text (name, Proxmox output) has no other language.
/// </summary>
public static partial class ResourceTexts
{
    /// <summary>Depth of values that are rendered in turn ("{0} : {1}", whose {1} is "Démarrer {0}").</summary>
    private const int MaxDepth = 2;

    /// <summary>
    ///     Letters in a template (values excluded) from which an unrecognized value of several words is taken as is
    ///     ("Labo : création de {0}"); below that ("{0} sur {1}"), the text is not recognized by this template.
    /// </summary>
    private const int StrongLetters = 8;

    /// <summary>Texts kept once rendered (same title, same step read again at each progress update); beyond that, the memory starts over from zero.</summary>
    private const int MaxCached = 20_000;

    /// <summary>
    ///     Templates that wrap the error of a step: the wrapped text is read as deep as if it were alone, and a label of step
    ///     ("Arrêter") is rendered even though it is a single word.
    /// </summary>
    private static readonly HashSet<string> _StepTemplates = new(StringComparer.Ordinal)
    {
        nameof(Messages.ActionPlanner_Step_Failed), nameof(Messages.ActionPlanner_Step_Running), nameof(Messages.ActionPlanner_Step_Skipped),
        nameof(Messages.ActionPlanner_Node_GuestFailed), nameof(Messages.ActionPlanner_Node_GuestFailedRest)
    };

    private static readonly TimeSpan _MatchTimeout = TimeSpan.FromMilliseconds(200);

    private static Catalog? _Catalog;

    /// <summary>Language of the current person (request, circuit), "fr" or "en".</summary>
    public static string Current => Languages.Normalize(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName) ?? Languages.French;

    /// <summary>
    ///     The text in each language ("fr", "en"), the given text being the one for its own language; null if it is not recognized, or if it is
    ///     the same in all languages ("web-01 (101) → pve-node-02").
    /// </summary>
    public static IReadOnlyDictionary<string, string>? InEachLanguage(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var catalog = CurrentCatalog();
        if (catalog.Cache.TryGetValue(text, out var cached))
            return cached;
        var texts = catalog.Translate(text, 0, nested: false);
        var result = texts is null || texts.Values.Distinct(StringComparer.Ordinal).Count() < 2 ? null : texts;
        if (catalog.Cache.Count >= MaxCached)
            catalog.Cache.Clear();
        catalog.Cache[text] = result;
        return result;
    }

    /// <summary>
    ///     The text in the person's language: the one from <paramref name="texts" /> when <paramref name="text" /> is one of its languages,
    ///     otherwise <paramref name="text" /> as is (text written earlier, or changed since without its languages).
    /// </summary>
    [return: NotNullIfNotNull(nameof(text))]
    public static string? Pick(string? text, IReadOnlyDictionary<string, string>? texts) =>
        text is null || texts is null || !texts.Values.Contains(text, StringComparer.Ordinal) ? text : texts.GetValueOrDefault(Current) ?? text;

    /// <summary>
    ///     A saved text (database, cache, result of a background reading) rendered in the language of whoever reads it: recognized by its
    ///     Messages template, otherwise as is (name, raw output, row written earlier).
    /// </summary>
    [return: NotNullIfNotNull(nameof(text))]
    public static string? InViewerLanguage(string? text) => Pick(text, InEachLanguage(text));

    /// <summary>
    ///     A name chosen by the user, which may also be a text of the application (Semaphore template, operation label): translated only when it is
    ///     exactly a Messages text without values. A template never applies: "Contrôler le tunnel VPN" must not become "Check le tunnel VPN".
    /// </summary>
    [return: NotNullIfNotNull(nameof(text))]
    public static string? NameInViewerLanguage(string? text) => text is null ? null : CurrentCatalog().FixedText(text) ?? text;

    /// <summary>The languages of a text that is still up to date, otherwise recomputed ones (the text has changed, or had none).</summary>
    public static IReadOnlyDictionary<string, string>? Refresh(string? text, IReadOnlyDictionary<string, string>? texts) =>
        text is null ? null : texts is not null && texts.Values.Contains(text, StringComparer.Ordinal) ? texts : InEachLanguage(text);

    private static Catalog CurrentCatalog()
    {
        var name = AppIdentity.Name;
        var catalog = Volatile.Read(ref _Catalog);
        if (catalog is not null && string.Equals(catalog.AppName, name, StringComparison.Ordinal))
            return catalog;
        catalog = Catalog.Load(name);
        Volatile.Write(ref _Catalog, catalog);
        return catalog;
    }

    /// <summary>A Messages template in one language: pieces of text and value numbers, in order.</summary>
    private sealed record Template(string Key, string Text, IReadOnlyList<(string? Literal, int Index, bool Formatted)> Parts)
    {
        private Regex? _Regex;

        public IEnumerable<int> Indexes => Parts.Where(p => p.Literal is null).Select(p => p.Index);

        public bool HasValues => Parts.Any(p => p.Literal is null);

        /// <summary>Letters outside values: the most specific template is tried first.</summary>
        public int Letters { get; } = Parts.Where(p => p.Literal is not null).Sum(p => p.Literal!.Count(char.IsLetter));

        /// <summary>Characters outside values: with equal letters, the longest template first ("Maintenance de {0} : {1}").</summary>
        public int Length { get; } = Parts.Where(p => p.Literal is not null).Sum(p => p.Literal!.Length);

        /// <summary>Longest piece of text: a text that does not contain it is not tried.</summary>
        public string Longest { get; } = Parts.Where(p => p.Literal is not null).Select(p => p.Literal!).MaxBy(l => l.Length) ?? "";

        /// <summary>Two adjacent values ("{0}{1}") cannot be separated: template never tried.</summary>
        public bool Separable { get; } = !Parts.Zip(Parts.Skip(1)).Any(p => p.First.Literal is null && p.Second.Literal is null);

        public Regex Regex => _Regex ??= Build();

        private Regex Build()
        {
            var pattern = new StringBuilder("^");
            var seen = new HashSet<int>();
            foreach (var part in Parts)
                pattern.Append(part.Literal is { } literal ? Regex.Escape(literal) : seen.Add(part.Index) ? $"(?<p{part.Index}>.*?)" : $@"\k<p{part.Index}>");
            return new Regex(pattern.Append('$').ToString(), RegexOptions.Singleline | RegexOptions.CultureInvariant, _MatchTimeout);
        }
    }

    private sealed class Catalog
    {
        private Catalog(string appName) => AppName = appName;

        public string AppName { get; }

        public ConcurrentDictionary<string, IReadOnlyDictionary<string, string>?> Cache { get; } = new(StringComparer.Ordinal);

        /// <summary>Text of each key, per language ("{app}" replaced).</summary>
        private Dictionary<string, Dictionary<string, string>> Texts { get; } = new(StringComparer.Ordinal);

        /// <summary>Per language: text without values → key (the first one, in key order).</summary>
        private Dictionary<string, Dictionary<string, string>> Fixed { get; } = new(StringComparer.Ordinal);

        /// <summary>Per language of the reader: templates with values of every language, the most specific first.</summary>
        private Dictionary<string, List<(string Language, Template Template)>> Formats { get; } = new(StringComparer.Ordinal);

        public static Catalog Load(string appName)
        {
            var catalog = new Catalog(appName);
            var manager = Messages.ResourceManager;
            var neutral = Entries(manager.GetResourceSet(CultureInfo.InvariantCulture, true, true));
            var english = Entries(manager.GetResourceSet(CultureInfo.GetCultureInfo(Languages.English), true, false));
            var templates = new List<(string Language, Template Template)>();
            foreach (var language in Languages.All)
                catalog.Fixed[language] = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (var (key, french) in neutral.OrderBy(e => e.Key, StringComparer.Ordinal))
            {
                var texts = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [Languages.French] = AppIdentity.Apply(french, appName),
                    [Languages.English] = AppIdentity.Apply(english.GetValueOrDefault(key) ?? french, appName)
                };
                catalog.Texts[key] = texts;
                foreach (var (language, text) in texts)
                {
                    var parts = Parse(text);
                    if (parts is null || parts.All(p => p.Literal is not null))
                        catalog.Fixed[language].TryAdd(Unescape(text, parts), key);
                    else if (new Template(key, text, parts) is { Separable: true, Longest.Length: > 0 } template)
                        templates.Add((language, template));
                }
            }

            // The most specific template first, whatever its language: a text may be read first by a person of the other language, and what is
            // found then is kept for everybody. Equal: the language of the person first.
            foreach (var current in Languages.All)
            {
                catalog.Formats[current] =
                [
                    .. templates.OrderByDescending(f => f.Template.Letters).ThenByDescending(f => f.Template.Length).ThenBy(f => f.Language == current ? 0 : 1)
                        .ThenBy(f => f.Template.Key, StringComparer.Ordinal)
                ];
            }

            return catalog;
        }

        /// <summary>The text in the current language when it is exactly a text without values, otherwise null.</summary>
        public string? FixedText(string text)
        {
            foreach (var language in Languages.All.OrderBy(l => l == Current ? 0 : 1))
                if (Fixed[language].TryGetValue(text, out var key))
                    return language == Current ? text : Unescape(Texts[key][Current], Parse(Texts[key][Current]));
            return null;
        }

        /// <summary>
        ///     The text in each language, or null if it is not recognized. The first template that changes it from one language to another wins;
        ///     failing that, the first one that recognizes it (same text everywhere).
        /// </summary>
        public Dictionary<string, string>? Translate(string text, int depth, bool nested, int parentLetters = int.MaxValue)
        {
            var order = Languages.All.OrderBy(l => l == Current ? 0 : 1).ToList();
            foreach (var language in order)
            {
                if (Fixed[language].TryGetValue(text, out var key) && (!nested || text.Contains(' ', StringComparison.Ordinal)))
                {
                    return Languages.All.ToDictionary(l => l, l => l == language ? text : Unescape(Texts[key][l], Parse(Texts[key][l])),
                        StringComparer.Ordinal);
                }
            }

            if (nested && TranslateList(text, order) is { } list)
                return list;

            Dictionary<string, string>? same = null;
            Dictionary<string, string>? partial = null;
            foreach (var (language, template) in Formats[order[0]])
            {
                if (nested && template.Letters == 0)
                    continue;
                if (!text.Contains(template.Longest, StringComparison.Ordinal) || Values(template, text) is not { } values)
                    continue;
                // "{0}:{1}" (a name, then its list, which brings its own space): "11:53:33" is a time, never rendered "11 :53:33".
                if (template is { Letters: 0, Longest: ":" } && !values.Values.Any(v => v.Length > 0 && char.IsWhiteSpace(v[0])))
                    continue;
                // A value read inside a word ("nœud" in the "{0}d" of days, rendered "nœuj") is not a number: a template of one letter
                // or less ("{0}d", "{0}h") only recognizes digits in a value. Also at the first level for a
                // "value + unit" template (one value, one letter): a datacenter name "DC 27220d", or a title that mentions it, is not a
                // duration of 27220 days ("{0} : {1}", without letters, remains free to read names there).
                // A value "12345d" next to a word in a template without letters ("{0} {1}" on "DC 12345d") is a piece of a name, not days.
                if (nested && parentLetters < 2 && template.Letters == 1 && template.Indexes.Distinct().Count() == 1)
                    continue;
                if (template.Letters < 2 && (nested || template.Letters == 1 && template.Indexes.Distinct().Count() == 1) && values.Values.Any(v => v.Any(char.IsLetter)))
                    continue;
                if (Render(template, values, language, depth, out var incomplete) is not { } rendered)
                    continue;
                if (rendered.Values.Distinct(StringComparer.Ordinal).Skip(1).Any())
                {
                    // A template that leaves a piece of several words unrecognized ("Redémarrer {0}" on "Redémarrer la pile web · vm") only
                    // comes after the templates that recognize all their values.
                    if (!incomplete)
                        return rendered;
                    partial ??= rendered;
                    continue;
                }

                same ??= rendered;
            }

            return partial ?? same;
        }

        /// <summary>
        ///     Value made of a list of Messages labels in lowercase ("évacuer, mettre à jour, redémarrer" in the title of a maintenance):
        ///     each label rendered in each language, in lowercase; null if a single piece is not recognized
        ///     (list of VM names) or if there is only one piece.
        /// </summary>
        private Dictionary<string, string>? TranslateList(string text, IReadOnlyList<string> order)
        {
            var parts = text.Split(", ");
            if (parts.Length < 2 || parts.Any(p => p.Length == 0 || p.Any(char.IsUpper)))
                return null;
            foreach (var language in order)
            {
                var keys = parts.Select(p => Fixed[language].FirstOrDefault(f => string.Equals(f.Key, p, StringComparison.OrdinalIgnoreCase)).Value).ToList();
                if (keys.Any(k => k is null))
                    continue;
                return Languages.All.ToDictionary(l => l, l => l == language ? text
                        : string.Join(", ", keys.Select(k => Unescape(Texts[k!][l], Parse(Texts[k!][l])).ToLower(Languages.CultureOf(l)))),
                    StringComparer.Ordinal);
            }

            return null;
        }

        /// <summary>
        ///     The template rendered in each language with the values read; null if a language asks for a value missing from the text, or if a
        ///     value of several words is not recognized while the template is too short to be trusted ("{0} sur {1}" in a Proxmox
        ///     error: nothing to translate). <paramref name="incomplete" />: a value of several words is not recognized.
        /// </summary>
        private Dictionary<string, string>? Render(Template source, Dictionary<int, string> values, string language, int depth, out bool incomplete)
        {
            var count = values.Keys.Max() + 1;
            var step = _StepTemplates.Contains(source.Key);
            var next = step ? depth : depth + 1;
            var nested = values.ToDictionary(v => v.Key, v => step && StepLabel(v.Value, language) is { } label ? label
                : next < MaxDepth ? Translate(v.Value, next, nested: true, source.Letters) ?? (step ? WithoutFinalDot(v.Value, next, source.Letters) : null) : null);
            // The VM of a failed node ("web (101)") and the ones left as they were are names: nothing to translate, only the error is.
            var names = source.Key is nameof(Messages.ActionPlanner_Node_GuestFailed) or nameof(Messages.ActionPlanner_Node_GuestFailedRest);
            incomplete = values.Any(v => nested[v.Key] is null && v.Value.Any(char.IsWhiteSpace) && !(names && v.Key != 1));
            if (source.Letters < StrongLetters && incomplete)
                return null;
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var target in Languages.All)
            {
                var format = Texts[source.Key][target];
                if (Parse(format) is not { } parts || parts.Where(p => p.Literal is null).Any(p => !values.ContainsKey(p.Index)))
                    return null;
                var args = new object?[count];
                foreach (var (index, value) in values)
                    args[index] = target == language ? value : nested[index]?.GetValueOrDefault(target) ?? value;
                try
                {
                    result[target] = Text.AgreeWithCount(string.Format(Languages.CultureOf(target), format, args), target == Languages.English);
                }
                catch (FormatException)
                {
                    return null;
                }
            }

            return result;
        }

        /// <summary>Label of a step of the planner in each language, or null.</summary>
        private Dictionary<string, string>? StepLabel(string text, string language) =>
            Fixed[language].TryGetValue(text, out var key) && Texts[key] is { } texts ? new Dictionary<string, string>(texts, StringComparer.Ordinal) : null;

        /// <summary>An error whose final dot was removed to continue the sentence: recognized with it, rendered without it.</summary>
        private Dictionary<string, string>? WithoutFinalDot(string text, int depth, int parentLetters) =>
            text.Contains(' ', StringComparison.Ordinal) && Translate(text + ".", depth, nested: true, parentLetters) is { } texts
                ? texts.ToDictionary(t => t.Key, t => t.Value.TrimEnd('.'), StringComparer.Ordinal) : null;

        /// <summary>Values read in the text (number → value) if the template reproduces it exactly.</summary>
        private static Dictionary<int, string>? Values(Template template, string text)
        {
            try
            {
                var match = template.Regex.Match(text);
                if (!match.Success)
                    return null;
                var values = template.Indexes.Distinct().ToDictionary(i => i, i => match.Groups[$"p{i}"].Value);
                var args = new object?[values.Keys.Max() + 1];
                foreach (var (index, value) in values)
                    args[index] = value;
                return string.Equals(string.Format(CultureInfo.InvariantCulture, template.Text, args), text, StringComparison.Ordinal) ? values : null;
            }
            catch (Exception ex) when (ex is RegexMatchTimeoutException or FormatException)
            {
                return null;
            }
        }

        private static Dictionary<string, string> Entries(ResourceSet? set)
        {
            var entries = new Dictionary<string, string>(StringComparer.Ordinal);
            if (set is null)
                return entries;
            foreach (System.Collections.DictionaryEntry entry in set)
            {
                if (entry is { Key: string key, Value: string value })
                    entries[key] = value;
            }

            return entries;
        }
    }

    /// <summary>
    ///     Pieces of a string.Format template ("{{" and "}}" rendered as a brace); null if the text is not a valid template (lone
    ///     brace): it is then read as is.
    /// </summary>
    private static List<(string? Literal, int Index, bool Formatted)>? Parse(string text)
    {
        var parts = new List<(string? Literal, int Index, bool Formatted)>();
        var literal = new StringBuilder();
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '{' && i + 1 < text.Length && text[i + 1] == '{' || c == '}' && i + 1 < text.Length && text[i + 1] == '}')
            {
                literal.Append(c);
                i++;
                continue;
            }

            if (c == '}')
                return null;
            if (c != '{')
            {
                literal.Append(c);
                continue;
            }

            var end = text.IndexOf('}', i);
            if (end < 0 || Placeholder().Match(text, i, end - i + 1) is not { Success: true } match)
                return null;
            if (literal.Length > 0)
                parts.Add((literal.ToString(), -1, false));
            literal.Clear();
            parts.Add((null, int.Parse(match.Groups["index"].Value, CultureInfo.InvariantCulture), match.Groups["rest"].Length > 0));
            i = end;
        }

        if (literal.Length > 0)
            parts.Add((literal.ToString(), -1, false));
        return parts;
    }

    /// <summary>Text without values as displayed: doubled braces rendered as single ones when it is a template, otherwise as is.</summary>
    private static string Unescape(string text, List<(string? Literal, int Index, bool Formatted)>? parts) =>
        parts is null ? text : string.Concat(parts.Select(p => p.Literal));

    [GeneratedRegex(@"\G\{(?<index>\d{1,2})(?<rest>[,:][^{}]*)?\}", RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();
}
