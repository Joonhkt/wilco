using System.Text.RegularExpressions;
using Entities.Localization;
using Entities.Services;
using Markdig;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     The English help (docs/en) follows the French one: each page has its twin there, the table of contents keeps the same sections in the
///     same order, and the help's links and anchors work in both languages (a translated heading keeps the French anchor "{#anchor}").
/// </summary>
[TestFixture]
public sealed partial class EnglishDocsRepositoryTests
{
    private static readonly MarkdownPipeline _Pipeline = new MarkdownPipelineBuilder().UseAdvancedExtensions().DisableHtml().Build();

    private string _Docs = "";
    private string _English = "";

    [OneTimeSetUp]
    public void FindDocs()
    {
        for (var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "docs", "en", "README.md")) && File.Exists(Path.Combine(dir.FullName, "Wilco.slnx")))
            {
                _Docs = Path.Combine(dir.FullName, "docs");
                _English = Path.Combine(_Docs, DocsLanguage.EnglishFolder);
                return;
            }
        }

        Assert.Fail("docs/en/README.md introuvable au-dessus du dossier des tests.");
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("EnglishPages_ShouldOnlyLinkExistingPagesImagesAndAnchors", EnglishPages_ShouldOnlyLinkExistingPagesImagesAndAnchors),
            ("EnglishPages_ShouldKeepEveryFrenchAnchorThatIsLinked", EnglishPages_ShouldKeepEveryFrenchAnchorThatIsLinked),
            ("EnglishReadme_ShouldKeepTheSectionsAndPagesInTheSameOrder", EnglishReadme_ShouldKeepTheSectionsAndPagesInTheSameOrder),
            ("Numeros_WhenComparedToEnglish_ShouldHaveSameTableRowCount", Numeros_WhenComparedToEnglish_ShouldHaveSameTableRowCount),
            ("EnglishPages_ShouldEachHaveTheirFrenchPage", EnglishPages_ShouldEachHaveTheirFrenchPage),
            ("FrenchPages_ShouldEachHaveTheirEnglishPage", FrenchPages_ShouldEachHaveTheirEnglishPage),
            ("TokenHelp_WhenComparedToTokenCommands_ShouldGiveTheSameRolesAndPrivileges", TokenHelp_WhenComparedToTokenCommands_ShouldGiveTheSameRolesAndPrivileges));

        // A single source of privileges (TokenCommands, the one of the token guide): the help copies its commands identically, in fr and en.
        void TokenHelp_WhenComparedToTokenCommands_ShouldGiveTheSameRolesAndPrivileges()
        {
            string[] expected =
            [
                $"--comment \"{AppIdentity.Token} {TokenCommands.PveUserTag}\"",
                $"pveum role add {TokenCommands.PveRole} --privs \"{TokenCommands.PveRolePrivileges}\"\n",
                $"pveum aclmod / -user {AppIdentity.SlugToken}@pve -role {TokenCommands.PveRole}\n",
                $"pveum role add {TokenCommands.PveLaboRole} --privs \"{TokenCommands.PveLaboRolePrivileges}\"\n",
                $"-role {TokenCommands.PveLaboRole}\n"
            ];
            foreach (var page in new[] { Path.Combine(_Docs, "premiers-pas.md"), Path.Combine(_English, "premiers-pas.md") })
            {
                var text = File.ReadAllText(page).ReplaceLineEndings("\n");
                Assert.That(expected.Where(e => !text.Contains(e, StringComparison.Ordinal)), Is.Empty, page);
            }
        }

        void EnglishPages_ShouldOnlyLinkExistingPagesImagesAndAnchors()
        {
            var broken = new List<string>();
            foreach (var page in Pages(_English))
            {
                var document = Markdown.Parse(AppIdentity.Apply(ReadSource(Path.Combine(_English, page + ".md"))), _Pipeline);
                foreach (var link in document.Descendants<LinkInline>().Where(l => l.Url is { Length: > 0 } url && !url.Contains("://", StringComparison.Ordinal)))
                {
                    var url = link.Url!;
                    if (link.IsImage)
                    {
                        if (!url.StartsWith("../images/", StringComparison.Ordinal) || !File.Exists(Path.Combine(_Docs, url[3..])))
                            broken.Add($"en/{page}.md → {url} : image absente de docs/images (« ../images/… »)");
                        continue;
                    }

                    var hash = url.IndexOf('#', StringComparison.Ordinal);
                    var target = hash == 0 ? page : DocsLinks.PageOf(hash < 0 ? url : url[..hash]);
                    if (target is null)
                        continue;
                    var served = Served(target);
                    if (served is null)
                        broken.Add($"en/{page}.md → {url} : page absente");
                    else if (hash >= 0 && !Anchors(served).Contains(url[(hash + 1)..]))
                        broken.Add($"en/{page}.md → {url} : ancre absente");
                }
            }

            Assert.That(broken, Is.Empty, "liens de l'aide anglaise cassés");
        }

        void EnglishPages_ShouldKeepEveryFrenchAnchorThatIsLinked()
        {
            var linked = Pages(_Docs).Concat(Pages(_English).Select(p => Path.Combine(DocsLocalPrefix, p)))
                .SelectMany(LinkedAnchors)
                .ToHashSet(StringComparer.Ordinal);

            var lost = new List<string>();
            foreach (var page in Pages(_English).Where(p => p != "README"))
            {
                var english = Anchors(Path.Combine(_English, page + ".md"));
                lost.AddRange(Anchors(Path.Combine(_Docs, page + ".md")).Where(a => linked.Contains($"{page}#{a}") && !english.Contains(a)).Select(a => $"en/{page}.md#{a}"));
            }

            Assert.That(lost, Is.Empty, "ancre française citée par un lien, absente de la page anglaise : ajouter « {#ancre} » au titre traduit");
        }

        void EnglishReadme_ShouldKeepTheSectionsAndPagesInTheSameOrder()
        {
            static IEnumerable<string> Outline(string path) =>
                DocsSections.Parse(File.ReadAllText(path)).Select(s => $"{s.Space ?? (s.IsCommon ? "commun" : s.Title)} : {string.Join(", ", s.Entries.Select(e => e.Slug))}");

            Assert.That(Outline(Path.Combine(_English, "README.md")), Is.EqualTo(Outline(Path.Combine(_Docs, "README.md"))),
                "docs/en/README.md : mêmes sections (Infrastructure, Lab, Clients, Common) et mêmes pages, dans le même ordre que docs/README.md");
        }

        void Numeros_WhenComparedToEnglish_ShouldHaveSameTableRowCount()
        {
            static int Rows(string path) => File.ReadLines(path).Count(l => l.StartsWith("| ", StringComparison.Ordinal));

            Assert.That(Rows(Path.Combine(_English, "numeros.md")), Is.EqualTo(Rows(Path.Combine(_Docs, "numeros.md"))),
                "docs/en/numeros.md : autant de lignes de tableau que docs/numeros.md (le registre s'écrit avant le code)");
        }

        void EnglishPages_ShouldEachHaveTheirFrenchPage()
        {
            var orphans = Pages(_English).Where(p => !File.Exists(Path.Combine(_Docs, p + ".md"))).ToList();

            Assert.That(orphans, Is.Empty, "docs/en : page sans jumelle française dans docs/");
        }

        void FrenchPages_ShouldEachHaveTheirEnglishPage()
        {
            var missing = Pages(_Docs).Where(p => !File.Exists(Path.Combine(_English, p + ".md"))).ToList();

            Assert.That(missing, Is.Empty, "docs : page sans jumelle anglaise dans docs/en");
        }
    }

    private const string DocsLocalPrefix = "en";

    /// <summary>Anchors targeted by a page's links ("sante#seuils"), the page itself for an anchor alone.</summary>
    private IEnumerable<string> LinkedAnchors(string page)
    {
        var file = Path.Combine(_Docs, page + ".md");
        var slug = Path.GetFileName(page);
        foreach (Match match in LinkRegex().Matches(File.ReadAllText(file)))
        {
            var url = match.Groups["url"].Value;
            var hash = url.IndexOf('#', StringComparison.Ordinal);
            if (hash < 0 || url.Contains("://", StringComparison.Ordinal))
                continue;
            var target = hash == 0 ? slug : DocsLinks.PageOf(url[..hash]);
            if (target is not null)
                yield return $"{target}#{url[(hash + 1)..]}";
        }
    }

    /// <summary>File served for a page in English: docs/en, otherwise the French one.</summary>
    private string? Served(string slug) =>
        DocsLanguage.PathOf(_Docs, slug == "README" ? "README.md" : $"{slug}.md", true, File.Exists);

    private static HashSet<string> Anchors(string path) =>
        Markdown.Parse(AppIdentity.Apply(File.ReadAllText(path)), _Pipeline).Descendants<HeadingBlock>().Select(h => h.GetAttributes().Id).OfType<string>().ToHashSet(StringComparer.Ordinal);

    private static IEnumerable<string> Pages(string dir) =>
        Directory.GetFiles(dir, "*.md").Select(f => Path.GetFileNameWithoutExtension(f));

    [GeneratedRegex(@"\]\((?<url>[^)\s]+)", RegexOptions.CultureInvariant)]
    private static partial Regex LinkRegex();
}
