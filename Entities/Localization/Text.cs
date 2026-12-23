using System.Collections.Frozen;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Entities.Localization;

/// <summary>
///     Interface translation: the French text is the key, its English translation comes from the dictionaries
///     <c>Entities/Resources/Ui/en/*.json</c> (one per area, { "français": "English" }). In French, or without a translation, the text stays
///     as is. In a component: <c>@T("Créer la VM")</c>, <c>@T("{0} VM arrêtées", count)</c> (<c>using static</c> in _Imports.razor);
///     in a generic component whose type parameter is named T: <c>Text.T(...)</c>. Messages.resx keeps its keys and its
///     translation (Messages.en.resx).
///     The same French text with a different meaning depending on the screen takes a context after <c>@@</c>, never displayed:
///     <c>@T("{0} sur {1}@@lieu")</c> ("3 sauvegardes sur pbs1") next to <c>@T("{0} sur {1}")</c> ("3 sur 5").
/// </summary>
public static partial class Text
{
    private const string _Prefix = "Entities.Resources.Ui.en.";

    private static readonly FrozenDictionary<string, string> _English = Load(typeof(Text).Assembly).ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>Merged English dictionary (tests, tools).</summary>
    public static IReadOnlyDictionary<string, string> English => _English;

    /// <summary>True when the person reads the interface in English (culture of the circuit or the request).</summary>
    public static bool IsEnglish => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == Languages.English;

    /// <summary>The text in the person's language, "{app}" replaced by the application name (<see cref="AppIdentity" />).</summary>
    public static string T(string french) =>
        AppIdentity.Apply(IsEnglish && _English.TryGetValue(french, out var english) ? english : WithoutContext(french));

    /// <summary>The French text without its context ("{0} sur {1}@@lieu" → "{0} sur {1}").</summary>
    public static string WithoutContext(string french) =>
        french.IndexOf(Context, StringComparison.Ordinal) is var at and >= 0 ? french[..at] : french;

    /// <summary>
    ///     A quoted command ("CLI equivalent") in the person's language: the command stays as is, only its French placeholders
    ///     are translated ("pvesh get /nodes/&lt;nœud&gt;/tasks" → "pvesh get /nodes/&lt;node&gt;/tasks").
    /// </summary>
    public static string Command(string command) =>
        IsEnglish ? Placeholder().Replace(command, m => $"<{T(m.Groups[1].Value)}>") : command;

    [GeneratedRegex(@"<([^<>\s/]+)>")]
    private static partial Regex Placeholder();

    /// <summary>Separator of a key's context.</summary>
    public const string Context = "@@";

    /// <summary>
    ///     The text in the person's language, values inserted ({0}, {1:N0}) in their culture; "{app}" is replaced first, otherwise
    ///     string.Format would refuse it.
    /// </summary>
    public static string T(string french, params object?[] args) => AgreeWithCount(string.Format(CultureInfo.CurrentCulture, T(french), args));

    /// <summary>
    ///     Plurals and zero: "1 VMs" becomes "1 VM" (English) and "0 sauvegardes" or "1 tâches" become "0 sauvegarde",
    ///     "1 tâche" (French: 0 and 1 are singular). Application-wide safety net for a text with a counter written only in the plural; only the
    ///     counted nouns listed below are adjusted, a decimal or longer number ("11 VMs", "1,5 jetons") never is.
    /// </summary>
    public static string AgreeWithCount(string text) => AgreeWithCount(text, IsEnglish);

    /// <summary>Same for a given language (text rendered in a language other than the person's: job titles in each language).</summary>
    public static string AgreeWithCount(string text, bool english)
    {
        if (text.Length < 3 || !(text.Contains('0', StringComparison.Ordinal) || text.Contains('1', StringComparison.Ordinal)))
            return text;
        return english
            ? EnglishCounted().Replace(text, m => m.Groups[1].Value + (m.Groups[2].Value.EndsWith("ies", StringComparison.Ordinal) ? m.Groups[2].Value[..^3] + "y" : m.Groups[2].Value[..^1]))
            : FrenchCounted().Replace(text, m => m.Groups[1].Value + m.Groups[2].Value[..^1]);
    }

    [GeneratedRegex(@"(?<![\d.,/:\-])(\b1 )(VMs|CTs|VLANs|nodes|disks|backups|tasks|snapshots|hosts|servers|users|groups|jobs|rules|pools|volumes|storages|containers|stacks|networks|steps|entries|files|alerts|checks|errors|failures|packages|tokens|datacenters|machines|devices|interfaces|bridges|zones|sites|clusters|members|replicas|months)\b")]
    private static partial Regex EnglishCounted();

    [GeneratedRegex(@"(?<![\d.,/:\-])(\b[01] )(sauvegardes|tâches|nœuds|disques|instantanés|snapshots|hôtes|serveurs|utilisateurs|groupes|règles|volumes|stockages|conteneurs|piles|réseaux|étapes|entrées|fichiers|alertes|vérifications|erreurs|échecs|paquets|jetons|datacenters|machines|appareils|interfaces|ponts|zones|sites|clusters|membres|réplications)\b")]
    private static partial Regex FrenchCounted();

    /// <summary>
    ///     Already translated text (resx, <see cref="T(string)" />) formatted in the person's culture: the only wrapper around
    ///     <c>string.Format(CultureInfo.CurrentCulture, …)</c>, with <c>using static Entities.Localization.Text;</c>.
    /// </summary>
    public static string F(string format, params object?[] args) => string.Format(CultureInfo.CurrentCulture, format, args);

    /// <summary>Each embedded dictionary, by file name.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Files(Assembly assembly)
    {
        var files = new SortedDictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith(_Prefix, StringComparison.Ordinal) && n.EndsWith(".json", StringComparison.Ordinal)))
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            files[name[_Prefix.Length..]] = JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? [];
        }

        return files;
    }

    /// <summary>
    ///     Keys translated differently by two dictionaries ("file: text"); the language test refuses them. At run time, the
    ///     first translation wins: a duplicate never brings the interface down.
    /// </summary>
    public static IReadOnlyList<string> Conflicts(Assembly assembly)
    {
        var seen = new Dictionary<string, string>(StringComparer.Ordinal);
        var conflicts = new List<string>();
        foreach (var (file, entries) in Files(assembly))
            foreach (var (french, english) in entries)
                if (!seen.TryAdd(french, english) && seen[french] != english)
                    conflicts.Add($"{file} : {french}");
        return conflicts;
    }

    private static Dictionary<string, string> Load(Assembly assembly)
    {
        var all = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (_, entries) in Files(assembly))
            foreach (var (french, english) in entries)
                all.TryAdd(french, english);
        return all;
    }
}
