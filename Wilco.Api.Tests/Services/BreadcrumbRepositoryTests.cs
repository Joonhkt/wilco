using System.Text.RegularExpressions;
using Entities.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Breadcrumb, as the repository declares it: each fixed segment of a page address (Wilco.Web/Pages, main
///     layout) has its label in Breadcrumb.razor; otherwise the breadcrumb shows the raw segment ("reverse-proxy").
/// </summary>
[TestFixture]
public sealed partial class BreadcrumbRepositoryTests
{
    /// <summary>Segments handled before the generic label (breadcrumb specific to the page: name of the datacenter, VM, operation).</summary>
    private static readonly HashSet<string> _HandledBeforeSwitch = ["datacenters", "docker", "jobs", "operations", "nodes", "sdn", "environments", "arming", "vm", "host", "conversations"];

    private string _Web = "";

    [OneTimeSetUp]
    public void FindWeb()
    {
        for (var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Wilco.slnx")) && Directory.Exists(Path.Combine(dir.FullName, "Wilco.Web", "Pages")))
            {
                _Web = Path.Combine(dir.FullName, "Wilco.Web");
                break;
            }
        }

        if (_Web.Length == 0)
            Assert.Fail("Wilco.Web/Pages introuvable au-dessus du dossier des tests.");
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Breadcrumb_WhenTrailIsGeneric_ShouldLinkOnlyToPages", Breadcrumb_WhenTrailIsGeneric_ShouldLinkOnlyToPages),
            ("Breadcrumb_WhenPageHasFixedSegment_ShouldHaveLabelForIt", Breadcrumb_WhenPageHasFixedSegment_ShouldHaveLabelForIt));

        // <summary>
        // Generic breadcrumb (one link per segment): each address prefix it shows is a page. Pages with their own breadcrumb ("segments[0] == "
        // in Breadcrumb.razor, the lab environment) and readable addresses ("/{Dc}/vm/{Name}") are outside the generic breadcrumb.
        // </summary>
        void Breadcrumb_WhenTrailIsGeneric_ShouldLinkOnlyToPages()
        {
            var breadcrumb = ReadSource(Path.Combine(_Web, "Shared", "Components", "Layout", "Breadcrumb.razor"));
            var ownTrail = OwnTrailRegex().Matches(breadcrumb).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
            var pages = Directory.GetFiles(_Web, "*.razor", SearchOption.AllDirectories)
                .Select(File.ReadAllText)
                .Select(text => (Text: text, Routes: PageRegex().Matches(text).Select(m => m.Groups[1].Value).ToList()))
                .ToList();
            var patterns = pages.SelectMany(p => p.Routes).Select(r => new Regex("^" + ParameterRegex().Replace(r, "[^/]+") + "$")).ToList();

            var dead = pages.Where(p => !p.Text.Contains("@layout ", StringComparison.Ordinal))
                .SelectMany(p => p.Routes)
                .Where(route => !AdministrationMenu.IsAdministration(route) && !route.StartsWith("/{", StringComparison.Ordinal)
                                                                             && !route.StartsWith("/lab/environments/", StringComparison.Ordinal))
                .Select(route => route.Split('/', StringSplitOptions.RemoveEmptyEntries))
                .Where(segments => segments.Length > 1 && !ownTrail.Contains(segments[0]))
                .SelectMany(segments => Enumerable.Range(1, segments.Length - 1).Select(n => "/" + string.Join('/', segments.Take(n))))
                .Where(prefix => !patterns.Any(p => p.IsMatch(prefix)))
                .Distinct()
                .Order()
                .ToList();

            Assert.That(dead, Is.Empty, "Liens du fil d'Ariane vers une page qui n'existe pas : " + string.Join(", ", dead));
        }

        void Breadcrumb_WhenPageHasFixedSegment_ShouldHaveLabelForIt()
        {
            var breadcrumb = ReadSource(Path.Combine(_Web, "Shared", "Components", "Layout", "Breadcrumb.razor"));
            var labelled = LabelRegex().Matches(breadcrumb).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
            // Module pages: label read from their declaration (ModuleCatalog), as a fallback of the switch.
            labelled.UnionWith(global::Entities.Modules.ModuleCatalog.Pages.Select(p => p.Href.Trim('/')));

            var missing = Directory.GetFiles(Path.Combine(_Web, "Pages"), "*.razor", SearchOption.AllDirectories)
                .Select(File.ReadAllText)
                .Where(text => !text.Contains("@layout ", StringComparison.Ordinal))
                .SelectMany(text => PageRegex().Matches(text).Select(m => m.Groups[1].Value))
                .Where(route => !AdministrationMenu.IsAdministration(route))
                .SelectMany(route => route.Split('/', StringSplitOptions.RemoveEmptyEntries))
                .Where(segment => !segment.StartsWith('{') && !_HandledBeforeSwitch.Contains(segment) && !labelled.Contains(segment))
                .Distinct()
                .Order()
                .ToList();

            Assert.That(missing, Is.Empty, "Segments sans libellé dans Breadcrumb.razor (affichés bruts) : " + string.Join(", ", missing));
        }
    }

    [GeneratedRegex("""segments\[0\] == "([a-z0-9-]+)"\)""")]
    private static partial Regex OwnTrailRegex();

    [GeneratedRegex(@"\{[^}]+\}")]
    private static partial Regex ParameterRegex();

    [GeneratedRegex("@page \"([^\"]+)\"")]
    private static partial Regex PageRegex();

    [GeneratedRegex("""^\s*"([a-z0-9-]+)" => \(""", RegexOptions.Multiline)]
    private static partial Regex LabelRegex();
}
