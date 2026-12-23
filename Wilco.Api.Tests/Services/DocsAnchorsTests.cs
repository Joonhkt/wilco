using Entities.Localization;
using Entities.Services;
using Markdig;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Internal links of the help (docs/*.md): each link to a page targets an existing file, and each anchor ("sante.md#ceph",
///     "#parametres") a heading of the targeted page. Anchors are computed as the Help page renders them (Markdig, advanced extensions:
///     automatic identifiers in ASCII, or explicit "{#anchor}"), once "{app}" is replaced by the name.
/// </summary>
[TestFixture]
public sealed class DocsAnchorsTests
{
    /// <summary>Same rendering as DocsService (interface).</summary>
    private static readonly MarkdownPipeline _Pipeline = new MarkdownPipelineBuilder().UseAdvancedExtensions().DisableHtml().Build();

    private readonly Dictionary<string, MarkdownDocument> _Pages = new(StringComparer.OrdinalIgnoreCase);

    [OneTimeSetUp]
    public void ReadDocs()
    {
        for (var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory); dir is not null; dir = dir.Parent)
        {
            var docs = Path.Combine(dir.FullName, "docs");
            if (Directory.Exists(docs) && File.Exists(Path.Combine(dir.FullName, "Wilco.slnx")))
            {
                foreach (var file in Directory.GetFiles(docs, "*.md"))
                    _Pages[Path.GetFileNameWithoutExtension(file)] = Markdown.Parse(AppIdentity.Apply(File.ReadAllText(file)), _Pipeline);
                return;
            }
        }

        Assert.Fail("docs/ introuvable au-dessus du dossier des tests.");
    }

    [Test]
    public void Links_ShouldTargetExistingPagesAndAnchors()
    {
        var broken = new List<string>();
        foreach (var (page, document) in _Pages)
        {
            foreach (var link in document.Descendants<LinkInline>().Where(l => !l.IsImage && l.Url is { Length: > 0 }))
            {
                var url = link.Url!;
                var hash = url.IndexOf('#', StringComparison.Ordinal);
                string target;
                if (url.StartsWith('#'))
                    target = page;
                else if (DocsLinks.PageOf(hash < 0 ? url : url[..hash]) is { } slug)
                    target = slug;
                else
                    continue;

                if (!_Pages.TryGetValue(target, out var targetDocument))
                    broken.Add($"{page}.md → {url} : page absente");
                else if (hash >= 0 && !Anchors(targetDocument).Contains(url[(hash + 1)..]))
                    broken.Add($"{page}.md → {url} : ancre absente");
            }
        }

        Assert.That(broken, Is.Empty, "liens de l'aide cassés (titre renommé ? ajouter une ancre explicite « {#ancre} » au titre)");
    }

    private static HashSet<string> Anchors(MarkdownDocument document) =>
        document.Descendants<HeadingBlock>().Select(h => h.GetAttributes().Id).OfType<string>().ToHashSet(StringComparer.Ordinal);
}
