using System.Text.RegularExpressions;
using Entities.Constants;
using Entities.Localization;
using Markdig;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Entities.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     The repository's documentation (docs/), as the Help page serves it: one help per area, each page filed in a section of the
///     table of contents (otherwise no menu shows it), no broken link.
/// </summary>
[TestFixture]
public sealed partial class DocsRepositoryTests
{
    private string _Docs = "";

    [OneTimeSetUp]
    public void FindDocs()
    {
        for (var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "docs", "README.md")) && File.Exists(Path.Combine(dir.FullName, "Wilco.slnx")))
            {
                _Docs = Path.Combine(dir.FullName, "docs");
                return;
            }
        }

        Assert.Fail("docs/README.md introuvable au-dessus du dossier des tests.");
    }

    private IReadOnlyList<DocsSection> Sections() => DocsSections.Parse(ReadSource(Path.Combine(_Docs, "README.md")));

    /// <summary>Pages of docs/ (without extension).</summary>
    private IEnumerable<string> Pages() =>
        Directory.GetFiles(_Docs, "*.md").Select(f => Path.GetFileNameWithoutExtension(f));

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Docs_ShouldOnlyLinkExistingAnchors", Docs_ShouldOnlyLinkExistingAnchors),
            ("Docs_ShouldOnlyLinkExistingPagesAndImages", Docs_ShouldOnlyLinkExistingPagesAndImages),
            ("Readme_ShouldListEveryPageInAHelpOrInCommonPages", Readme_ShouldListEveryPageInAHelpOrInCommonPages),
            ("Readme_ShouldHaveOneHelpPerSpaceWithItsHomeAndCommonPages", Readme_ShouldHaveOneHelpPerSpaceWithItsHomeAndCommonPages),
            ("Docs_ShouldNameTheProductByItsPlaceholder", Docs_ShouldNameTheProductByItsPlaceholder),
            ("Sante_ShouldNameEveryCheckThatHadNoRow", Sante_ShouldNameEveryCheckThatHadNoRow),
            ("Docs_ShouldHaveWellFormedTables", Docs_ShouldHaveWellFormedTables));

        void Docs_ShouldOnlyLinkExistingAnchors()
        {
            // Same pipeline as the Help page (DocsService): the anchors are the identifiers it gives to headings.
            var pipeline = new MarkdownPipelineBuilder().UseAdvancedExtensions().DisableHtml().Build();
            var anchors = Pages().ToDictionary(p => p, p => Markdown.Parse(AppIdentity.Apply(ReadSource(Path.Combine(_Docs, p + ".md"))), pipeline)
                .Descendants<HeadingBlock>()
                .Select(h => h.TryGetAttributes()?.Id)
                .OfType<string>()
                .ToHashSet(StringComparer.Ordinal));

            var broken = new List<string>();
            foreach (var page in anchors.Keys)
            {
                foreach (Match link in LinkRegex().Matches(ReadSource(Path.Combine(_Docs, page + ".md"))))
                {
                    var url = link.Groups["url"].Value;
                    var hash = url.IndexOf('#', StringComparison.Ordinal);
                    if (hash < 0 || url.Contains("://", StringComparison.Ordinal))
                        continue;
                    var target = hash == 0 ? page : DocsLinks.PageOf(url[..hash]);
                    if (target is null || !anchors.TryGetValue(target, out var ids) || !ids.Contains(url[(hash + 1)..]))
                        broken.Add($"{page}.md → {url}");
                }
            }

            Assert.That(broken, Is.Empty, "Liens vers une ancre absente (titre renommé, ou page inconnue) : la page Aide s'ouvre en haut.");
        }

        void Docs_ShouldOnlyLinkExistingPagesAndImages()
        {
            var broken = new List<string>();
            foreach (var file in Pages().Select(p => Path.Combine(_Docs, p + ".md")))
            {
                foreach (Match link in LinkRegex().Matches(File.ReadAllText(file)))
                {
                    var url = link.Groups["url"].Value;
                    var target = url.StartsWith("images/", StringComparison.Ordinal) ? url : DocsLinks.PageOf(url) is { } page ? page + ".md" : null;
                    if (target is not null && !File.Exists(Path.Combine(_Docs, target)))
                        broken.Add($"{Path.GetFileName(file)} → {url}");
                }
            }

            Assert.That(broken, Is.Empty, "Liens vers une page ou une image absente de docs/.");
        }

        void Readme_ShouldListEveryPageInAHelpOrInCommonPages()
        {
            var listed = Sections().Where(s => s.Space is not null || s.IsCommon).SelectMany(s => s.Entries).Select(e => e.Slug).ToList();
            var pages = Pages().Where(p => p != "README").ToList();

            Assert.Multiple(() =>
            {
                Assert.That(pages.Except(listed), Is.Empty,
                    "Pages absentes du sommaire : à ranger dans docs/README.md sous « ## Infrastructure », « ## Labo », « ## Clients » ou « ## Commun ».");
                Assert.That(listed.Except(pages), Is.Empty, "Pages citées par docs/README.md mais absentes de docs/.");
            });
        }

        void Readme_ShouldHaveOneHelpPerSpaceWithItsHomeAndCommonPages()
        {
            var sections = Sections();

            Assert.Multiple(() =>
            {
                foreach (var space in new[] { Spaces.Infrastructure, Spaces.Labo, Spaces.Clients })
                    Assert.That(DocsSections.HelpOf(sections, space)?.Home, Is.Not.Null, $"docs/README.md : section « ## {space} » absente ou vide");
                Assert.That(DocsSections.CommonOf(sections)?.Entries.Count ?? 0, Is.GreaterThan(0), "docs/README.md : section « ## Commun » absente ou vide");
            });
        }

        // The Help page replaces {app} with the brand: a hard-coded "wilco" would stay "wilco" on an installation under the client's brand.
        void Docs_ShouldNameTheProductByItsPlaceholder()
        {
            // Kept on purpose: theme named "wilco", name of the MCP server, history of the names, technical names of the installation, reserved words.
            var kept = new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["compte.md"] = ["« wilco »", "“wilco”"], ["parametres.md"] = ["« wilco »", "“wilco”"], ["themes.md"] = ["**wilco**"],
                ["developpement.md"] = ["wilco"], ["premiers-pas.md"] = ["renommage en wilco", "rename to wilco"],
                ["labo-mcp.md"] = ["**wilco**"], ["mcp-outils.md"] = ["**wilco**"],
                ["installation.md"] = ["utilisateur wilco", "pile wilco", "user wilco", "wilco stack", "wilco wilco", "the wilco user", "new wilco"],
                ["clients-admin.md"] = ["wilco, accueil", "wilco, home", "wilco, welcome"]
            };
            var found = new List<string>();
            foreach (var file in Directory.GetFiles(_Docs, "*.md").Concat(Directory.GetFiles(Path.Combine(_Docs, "en"), "*.md")).Order(StringComparer.Ordinal))
            {
                var name = Path.GetFileName(file);
                var fenced = false;
                var number = 0;
                foreach (var line in File.ReadLines(file))
                {
                    number++;
                    if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
                    {
                        fenced = !fenced;
                        continue;
                    }

                    if (fenced)
                        continue;
                    var prose = AnchorOrCodeRegex().Replace(line, "");
                    foreach (Match m in BareProductRegex().Matches(prose))
                    {
                        var around = prose[Math.Max(0, m.Index - 25)..Math.Min(prose.Length, m.Index + m.Length + 12)];
                        if (!kept.GetValueOrDefault(name, []).Any(k => around.Contains(k, StringComparison.Ordinal)))
                            found.Add($"{(file.Contains($"{Path.DirectorySeparatorChar}en{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ? "en/" : "")}{name}:{number}");
                    }
                }
            }

            Assert.That(found, Is.Empty, "« wilco » écrit en dur dans l'aide : écrire {app}, que la page Aide remplace par le nom de la marque.");
        }

        // docs/sante.md lists each HealthService check: three had no line (changed pool, departure, default certificate of a node).
        void Sante_ShouldNameEveryCheckThatHadNoRow()
        {
            var fr = File.ReadAllText(Path.Combine(_Docs, "sante.md"));
            var en = File.ReadAllText(Path.Combine(_Docs, "en", "sante.md"));
            var toolsFr = File.ReadAllText(Path.Combine(_Docs, "outils.md"));
            var toolsEn = File.ReadAllText(Path.Combine(_Docs, "en", "outils.md"));
            Assert.Multiple(() =>
            {
                Assert.That(toolsFr, Does.Contain("Redémarrer Ceph, Réparer / cohérence, Pause, OSD, Pools et quotas, Faire de la place, Maintenance par zone"), "docs/outils.md : tuile Ceph d'Outils incomplète");
                Assert.That(toolsEn, Does.Contain("Restart Ceph, Repair / consistency, Pause, OSD, Pools and quotas, Make room, Maintenance by zone"), "docs/en/outils.md : tuile Ceph d'Outils incomplète");
                foreach (var title in new[] { "| Certificat par défaut d'un nœud |", "| VM changées de pool |", "| Programmations arrêtées par un départ |" })
                    Assert.That(fr, Does.Contain(title), "docs/sante.md : vérification sans ligne");
                foreach (var title in new[] { "| A node's default certificate |", "| VMs moved to another pool |", "| Schedules stopped by a departure |" })
                    Assert.That(en, Does.Contain(title), "docs/en/sante.md : vérification sans ligne");
            });
        }

        // A table has its header then its line of dashes, only once: otherwise the Help page shows it as lines of text (a line separated
        // by a blank, a line of dashes in the middle, a header copied in the middle of the table); the English help also keeps its English headers.
        void Docs_ShouldHaveWellFormedTables()
        {
            var broken = new List<string>();
            foreach (var file in Directory.GetFiles(_Docs, "*.md").Concat(Directory.GetFiles(Path.Combine(_Docs, "en"), "*.md")).Order(StringComparer.Ordinal))
            {
                var lines = File.ReadAllLines(file);
                var name = file.Contains($"{Path.DirectorySeparatorChar}en{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ? "en/" + Path.GetFileName(file) : Path.GetFileName(file);
                var fenced = false;
                for (var i = 0; i < lines.Length; i++)
                {
                    if (lines[i].TrimStart().StartsWith("```", StringComparison.Ordinal))
                        fenced = !fenced;
                    if (fenced || !lines[i].StartsWith('|'))
                        continue;
                    var rowBefore = i > 0 && lines[i - 1].StartsWith('|');
                    if (!rowBefore && !(i + 1 < lines.Length && TableRuleRegex().IsMatch(lines[i + 1])))
                        broken.Add($"{name}:{i + 1} tableau sans ligne de tirets sous son en-tête");
                    if (TableRuleRegex().IsMatch(lines[i]) && rowBefore && i > 1 && lines[i - 2].StartsWith('|') && !TableRuleRegex().IsMatch(lines[i - 2]))
                        broken.Add($"{name}:{i + 1} ligne de tirets au milieu d'un tableau");
                    if (name.StartsWith("en/", StringComparison.Ordinal) && lines[i].Trim() is "| Outil | Effet |" or "| Fonction | Ce qu'elle fait | Aide |")
                        broken.Add($"{name}:{i + 1} en-tête de tableau français dans l'aide anglaise");
                }
            }

            Assert.That(broken, Is.Empty, "Tableaux mal formés de l'aide.");
        }
    }

    [GeneratedRegex(@"\]\((?<url>[^)\s]+)", RegexOptions.CultureInvariant)]
    private static partial Regex LinkRegex();

    [GeneratedRegex(@"^\|(?=[\s:|]*-)[\s:|-]+\|\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex TableRuleRegex();

    [GeneratedRegex(@"`[^`]*`|\]\([^)]*\)|\{#[^}]*\}", RegexOptions.CultureInvariant)]
    private static partial Regex AnchorOrCodeRegex();

    [GeneratedRegex(@"(?<![\w\-./@_<])[Ww]ilco(?![\w\-./_:>@])", RegexOptions.CultureInvariant)]
    private static partial Regex BareProductRegex();
}
