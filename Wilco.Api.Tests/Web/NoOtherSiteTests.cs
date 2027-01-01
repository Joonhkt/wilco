extern alias WilcoWeb;
using System.Net;
using System.Text.RegularExpressions;
using Entities.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     No page of the interface asks anything of another site: icons, scripts and styles are served by wilco itself (no Internet access
///     needed, nobody told which page is open), and the content security policy refuses the rest.
/// </summary>
[TestFixture]
public sealed partial class NoOtherSiteTests
{
    private const string Icons = "lib/bootstrap-icons/bootstrap-icons.min.css";

    /// <summary>The complete pages: each one writes its own head.</summary>
    private static readonly string[] _PagesWithIcons =
    [
        "Wilco.Web/App.razor", "Wilco.Web/Components/ErrorPage.razor", "Wilco.Web/Components/FirstLaunchPage.razor",
        "Wilco.Web/Components/LoginPage.razor", "Wilco.Web/Components/PendingPage.razor"
    ];

    private static string FullPath(string relative) => Path.Combine(RepositoryFiles.RepositoryRoot(), relative);

    private static IEnumerable<string> Files(string folder, string pattern) =>
        Directory.EnumerateFiles(FullPath(folder), pattern, SearchOption.AllDirectories)
            .Where(f => !f.Contains("/bin/", StringComparison.Ordinal) && !f.Contains("/obj/", StringComparison.Ordinal)
                        && !f.Contains(@"\bin\", StringComparison.Ordinal) && !f.Contains(@"\obj\", StringComparison.Ordinal));

    [TestCaseSource(nameof(_PagesWithIcons))]
    public void Page_WhenItShowsIcons_ShouldTakeThemFromWilco(string page) =>
        Assert.That(File.ReadAllText(FullPath(page)), Does.Contain(Icons));

    [Test]
    public void Icons_WhenServed_ShouldComeWithTheirFontAndTheirLicence()
    {
        var folder = Path.GetDirectoryName(FullPath("Wilco.Web/wwwroot/" + Icons))!;
        var fonts = CssAddress().Matches(File.ReadAllText(FullPath("Wilco.Web/wwwroot/" + Icons))).Select(m => m.Groups["url"].Value.Split('?')[0]).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(fonts, Is.Not.Empty);
            foreach (var font in fonts)
                Assert.That(File.Exists(Path.Combine(folder, font)), Is.True, font);
            Assert.That(File.ReadAllText(Path.Combine(folder, "LICENSE.txt")), Does.Contain("MIT"));
            Assert.That(File.Exists(Path.Combine(folder, "README.txt")), Is.True);
        });
    }

    [Test]
    public void Markup_ShouldNeverLoadAnythingFromAnotherSite()
    {
        var found = Files("Wilco.Web", "*.razor")
            .SelectMany(f => LoadedFromElsewhere().Matches(File.ReadAllText(f)).Select(m => $"{Path.GetFileName(f)} : {m.Value}"))
            .Concat(Files("Wilco.Web/wwwroot", "*.css").SelectMany(f => CssAddress().Matches(File.ReadAllText(f))
                .Where(m => m.Groups["url"].Value.StartsWith("http", StringComparison.OrdinalIgnoreCase) || m.Groups["url"].Value.StartsWith("//", StringComparison.Ordinal))
                .Select(m => $"{Path.GetFileName(f)} : {m.Value}")));

        Assert.That(found, Is.Empty);
    }

    /// <summary>The policy refuses any script written in the page: such a script or handler would simply no longer run.</summary>
    [Test]
    public void Markup_ShouldNeverWriteAScriptInThePage()
    {
        var found = Files("Wilco.Web", "*.razor")
            .SelectMany(f => InlineScript().Matches(File.ReadAllText(f)).Select(m => $"{Path.GetFileName(f)} : {m.Value}"));

        Assert.That(found, Is.Empty);
    }

    [TestCase("default-src", "'self'")]
    [TestCase("script-src", "'self'")]
    [TestCase("font-src", "'self' data:")]
    [TestCase("img-src", "'self' data: blob:")]
    [TestCase("connect-src", "'self'")]
    [TestCase("object-src", "'none'")]
    [TestCase("base-uri", "'self'")]
    [TestCase("frame-ancestors", "'none'")]
    public void Policy_ShouldKeepEachKindOfContentOnWilco(string directive, string sources)
    {
        var policy = UiSecurityHeaders.ContentPolicy.Split(';', StringSplitOptions.TrimEntries)
            .ToDictionary(d => d.Split(' ')[0], d => d[(d.IndexOf(' ', StringComparison.Ordinal) + 1)..], StringComparer.Ordinal);

        Assert.That(policy.GetValueOrDefault(directive), Is.EqualTo(sources));
    }

    [Test]
    public async Task Page_WhenServed_ShouldOnlyNameFilesThatWilcoServes()
    {
        await using var factory = new WebApplicationFactory<WilcoWeb::Program>().WithWebHostBuilder(host =>
        {
            host.UseEnvironment("Development");
            host.UseSetting("Authentication:Mode", "Dev");
        });
        using var client = factory.CreateClient();

        using var page = await client.GetAsync(new Uri("/Error", UriKind.Relative));
        var files = LoadedFile().Matches(await page.Content.ReadAsStringAsync()).Select(m => m.Groups["url"].Value).ToList();
        var answers = new Dictionary<string, HttpStatusCode>(StringComparer.Ordinal);
        foreach (var file in files.Append("/lib/bootstrap-icons/fonts/bootstrap-icons.woff2"))
        {
            using var answer = await client.GetAsync(new Uri(file, UriKind.RelativeOrAbsolute));
            answers[file] = answer.StatusCode;
        }

        Assert.Multiple(() =>
        {
            Assert.That(files, Has.All.StartsWith("/").And.None.StartsWith("//"));
            Assert.That(files, Does.Contain("/" + Icons));
            Assert.That(answers.Where(a => a.Value != HttpStatusCode.OK), Is.Empty);
        });
    }

    /// <summary>wilco opened by an internal address: the public one is another site for the browser, its logo would be refused.</summary>
    [Test]
    public void ReportPreview_WhenThePublicAddressIsNotTheOneOpened_ShouldAskTheLogoToTheOpenedSite()
    {
        var mail = new ReportMail("Report", """<a href="https://wilco.example/jobs"><img src="https://wilco.example/theme-fichier/acme/logo.png?v=1"></a><img src="cid:anneau-1">""",
            "", [new ReportImage("anneau-1", [1, 2, 3])]);

        Assert.That(ReportMailRender.ForBrowser(mail, "https://wilco.example/"),
            Is.EqualTo("""<a href="https://wilco.example/jobs"><img src="/theme-fichier/acme/logo.png?v=1"></a><img src="data:image/png;base64,AQID">"""));
    }

    [GeneratedRegex("""<(?:link|script|img|iframe|source|video|audio|embed)\b[^>]*?\b(?:href|src)\s*=\s*"(?:https?:)?//[^"]*""", RegexOptions.IgnoreCase)]
    private static partial Regex LoadedFromElsewhere();

    [GeneratedRegex("""url\(\s*["']?(?<url>[^"')]+)|@import\s+["'](?<url>[^"']+)""", RegexOptions.IgnoreCase)]
    private static partial Regex CssAddress();

    // Case matters: "onclick" is the browser's, "OnClick" is a parameter of a component.
    [GeneratedRegex("""<script(?![^>]*\bsrc=)[^>]*>|\son[a-z]+\s*=\s*"[^"@]*"|href\s*=\s*"javascript:[^"]*""")]
    private static partial Regex InlineScript();

    [GeneratedRegex("""<(?:link|script|img)\b[^>]*?\b(?:href|src)="(?<url>[^"]*)""", RegexOptions.IgnoreCase)]
    private static partial Regex LoadedFile();
}
