using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Entities.Settings;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     White label (ratchet): no displayed text (markup of the .razor files, Messages.resx, Ui/en dictionaries, help) says "Wilco" for
///     the tool; the tool's name is written "{app}". The default name is written in only one place in the code: the settings catalog.
/// </summary>
[TestFixture]
public sealed partial class AppNameRepositoryTests
{
    /// <summary>
    ///     Lines of code that keep the default name hard-coded: technical identifiers (Swagger documentation of the API,
    ///     scripts placed on the nodes, whose version follows the text).
    /// </summary>
    private static readonly string[] _TechnicalLines =
    [
        "Wilco.Api/Program.cs",
        "Entities/Services/ObservabiliteRules.cs", // fixed identifier of the Grafana folder and name of the Prometheus job: never the displayed name
        "Entities/Services/NodeSshRules.cs",
        "Entities/Services/NodeSshRules.Packages.cs",
        "Entities/Services/NodeSshRules.DistUpgrade.cs",
        "Entities/Services/DistUpgradeRules.cs", // reads back the "wilco: repo … " lines written by the SSH key script
        "Entities/Services/PackageUpdateRules.cs", // reads back the "wilco: … " lines written by the SSH key script
        "Entities/Constants/Product.cs",
        "Entities/Services/IdentityBlockRules.cs", // preparation commands of the "wilco" realm on Proxmox
        "Entities/Services/IdentityPrep.cs", // "wilco" realm, groups and account of Proxmox (fixed identifiers)
        "Entities/Services/PbsIdentityPrep.cs", // "wilco-provision" creation account of PBS (fixed identifier)
        "Entities/Services/ReverseProxyEditRules.cs", // header and "# wilco begin" blocks of a proxy's files: read back to recognize its sites
        "Entities/Services/ProxmoxAlertsRules.cs", // "wilco" target and rule of Proxmox notifications (fixed names on the Proxmox side)
        "Entities/Services/NodeSshRules.Windows.cs",
        "Entities/Services/QemuGaRules.cs",
        "Entities/Services/ThemeTokens.cs",
        "Wilco.Connecteur/Identite/ProxmoxIdentityRules.cs" // "wilco" realm and token: fixed names on the Proxmox side, which do not follow the tool's displayed name
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("DisplayedTexts_WhenScanned_ShouldNeverNameWilcoInsteadOfTheAppName", DisplayedTexts_WhenScanned_ShouldNeverNameWilcoInsteadOfTheAppName),
            ("DefaultName_WhenSearched_ShouldBeWrittenOnlyInTheSettingsCatalog", DefaultName_WhenSearched_ShouldBeWrittenOnlyInTheSettingsCatalog));

        void DisplayedTexts_WhenScanned_ShouldNeverNameWilcoInsteadOfTheAppName()
        {
            var root = RepositoryRoot();
            var found = new List<string>();

            // Markup: texts between tags and strings (T("…"), title, placeholder); the C# code of the .razor files (Accueil parameter of the lab)
            // is not read.
            foreach (var file in Files(root, "Wilco.Web", "*.razor"))
            {
                var markup = RazorComment().Replace(File.ReadAllText(file), m => new string('\n', m.Value.Count(c => c == '\n')));
                found.AddRange(markup.Split('\n').Select((line, i) => (Line: line, Number: i + 1))
                    .Where(l => !l.Line.TrimStart().StartsWith("//", StringComparison.Ordinal)
                                && RazorShownText().Matches(l.Line).Any(m => NamesWilco(m.Value)))
                    .Select(l => $"{Relative(root, file)}:{l.Number} : {l.Line.Trim()}"));
            }

            foreach (var file in new[] { "Messages.resx", "Messages.en.resx" }.Select(f => Path.Combine(root, "Entities", "Resources", f)))
            {
                found.AddRange(XDocument.Load(file).Root!.Elements("data")
                    .Where(d => NamesWilco((string?)d.Element("value") ?? ""))
                    .Select(d => $"{Path.GetFileName(file)} : {(string)d.Attribute("name")!}"));
            }

            foreach (var file in Files(root, Path.Combine("Entities", "Resources", "Ui", "en"), "*.json"))
            {
                var entries = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file)) ?? [];
                found.AddRange(entries.Where(e => NamesWilco(e.Key) || NamesWilco(e.Value)).Select(e => $"{Path.GetFileName(file)} : {e.Key}"));
            }

            // Help: code (`…`, ``` blocks) is made of technical identifiers (configuration sections, roles, default name).
            foreach (var file in Files(root, "docs", "*.md"))
            {
                var text = MarkdownCode().Replace(File.ReadAllText(file), m => new string('\n', m.Value.Count(c => c == '\n')));
                found.AddRange(text.Split('\n').Select((line, i) => (Line: line, Number: i + 1)).Where(l => NamesWilco(l.Line))
                    .Select(l => $"{Relative(root, file)}:{l.Number} : {l.Line.Trim()}"));
            }

            Assert.That(found, Is.Empty, "texte affiché qui dit « wilco » : « {app} » (sans article : « {app} », « de {app} »), ou un texte neutre");
        }

        void DefaultName_WhenSearched_ShouldBeWrittenOnlyInTheSettingsCatalog()
        {
            var root = RepositoryRoot();
            var name = IdentitySettings.AppName.Default;

            var found = new[] { "Entities", "Wilco.Web", "Wilco.Api" }
                .SelectMany(dir => Files(root, dir, "*.cs").Concat(Files(root, dir, "*.razor")))
                .Where(f => !Relative(root, f).Contains("/Migrations/", StringComparison.Ordinal)
                            && !Relative(root, f).EndsWith("DemoSeeder.cs", StringComparison.Ordinal)
                            && !_TechnicalLines.Contains(Relative(root, f)))
                .SelectMany(f => WithoutRazorComments(f).Select((line, i) => (File: f, Line: line, Number: i + 1)))
                .Where(l => !IsComment(l.Line) && !IsNamespaceLine(l.Line) && !l.Line.Contains("ancien nom, gardé", StringComparison.Ordinal)
                            && NamesTheTool(l.Line, name))
                .Select(l => $"{Relative(root, l.File)}:{l.Number}")
                .ToList();

            Assert.That(found, Has.Count.EqualTo(1).And.All.StartsWith("Entities/Settings/IdentitySettings.cs:"),
                "le nom par défaut s'écrit une seule fois, dans IdentitySettings ; ailleurs AppIdentity.Name ou « {app} » : " + string.Join(", ", found));
        }
    }

    /// <summary>
    ///     The name as a whole word, outside a technical name: "Wilco" is also the root of the namespaces (Wilco.Api…), and the
    ///     lowercase technical names (wilco-maint, wilco.timeout, svc-wilco) are not the displayed name.
    /// </summary>
    private static bool NamesTheTool(string line, string name) => Regex.IsMatch(line, $@"(?<![\w.\-/@]){Regex.Escape(name)}(?![\w.\-/@{{])");

    private static bool IsNamespaceLine(string line) => line.TrimStart() is var t && (t.StartsWith("using ", StringComparison.Ordinal)
                                                                                  || t.StartsWith("@using ", StringComparison.Ordinal)
                                                                                  || t.StartsWith("namespace ", StringComparison.Ordinal)
                                                                                  || t.StartsWith("@namespace ", StringComparison.Ordinal));

    /// <summary>"Wilco" for the tool, once the technical names of the allow list are removed (<see cref="TechnicalWilco" />).</summary>
    private static bool NamesWilco(string text) => WilcoWord().IsMatch(TechnicalWilco().Replace(text, ""));

    /// <summary>Lines of a file; in the markup, the "@* … *@" comments, often on several lines, are emptied.</summary>
    private static string[] WithoutRazorComments(string file) =>
        file.EndsWith(".razor", StringComparison.Ordinal)
            ? RazorComment().Replace(File.ReadAllText(file), m => new string('\n', m.Value.Count(c => c == '\n'))).Split('\n')
            : File.ReadAllLines(file);

    private static bool IsComment(string line) => line.TrimStart() is var t && (t.StartsWith("//", StringComparison.Ordinal) || t.StartsWith("@*", StringComparison.Ordinal)
                                                                               || t.StartsWith('*'));

    private static string Relative(string root, string file) => Path.GetRelativePath(root, file).Replace('\\', '/');

    private static IEnumerable<string> Files(string root, string dir, string pattern) =>
        Directory.GetFiles(Path.Combine(root, dir), pattern, SearchOption.AllDirectories)
            .Where(f => !Relative(root, f).Contains("/obj/", StringComparison.Ordinal) && !Relative(root, f).Contains("/bin/", StringComparison.Ordinal));

    [GeneratedRegex(@"@\*.*?\*@", RegexOptions.Singleline)]
    private static partial Regex RazorComment();

    /// <summary>"Wilco" as a whole word: not WilcoLabo, WilcoAddress or RolesWilco.</summary>
    [GeneratedRegex(@"\bWilco\b")]
    private static partial Regex WilcoWord();

    /// <summary>
    ///     Allow list, technical names kept for compatibility: HTTP headers
    ///     ("X-Wilco-Signature", "X-Wilco-Event", "X-Wilco-View-As"), configuration keys and application roles
    ///     ("Wilco:Instance", "Wilco.VmPower"): joined to a hyphen, or to a colon or dot followed by a letter.
    /// </summary>
    [GeneratedRegex(@"X-\p{Lu}\w*-[\w-]+|\bWilco[:.](?=\p{L})")]
    private static partial Regex TechnicalWilco();

    /// <summary>Displayed text of a .razor line: a quoted string, or text between two tags.</summary>
    [GeneratedRegex(@"""(?:[^""\\]|\\.)*""|>[^<>]*<")]
    private static partial Regex RazorShownText();

    /// <summary>Code in the help: ``` blocks and inline `…`.</summary>
    [GeneratedRegex(@"```.*?```|`[^`\n]*`", RegexOptions.Singleline)]
    private static partial Regex MarkdownCode();
}
