extern alias WilcoWeb;
using WilcoWeb::Wilco.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Front-end base: defects common to all screens.</summary>
[TestFixture]
public sealed class WebBaseDownloadAndTitleTests
{
    private static string Web(params string[] parts) => ReadSource(Path.Combine([RepositoryRoot(), "Wilco.Web", .. parts]));

    /// <summary>
    ///     Double click on a download button (.rdp, certificate, theme, audit export): two files. The common function
    ///     returns only one file for a same content requested again right away, without a guard to copy into each screen.
    /// </summary>
    [Test]
    public void Download_WhenTheSameContentIsAskedTwiceAtOnce_ShouldSaveOneFile()
    {
        var js = Web("wwwroot", "js", "download.js");
        var body = js[js.IndexOf("window.downloadFileFromBytes", StringComparison.Ordinal)..js.IndexOf("window.openInNewTab", StringComparison.Ordinal)];

        Assert.Multiple(() =>
        {
            Assert.That(body, Does.Contain("lastDownload.base64 === base64 && lastDownload.contentType === contentType"));
            Assert.That(body.IndexOf("return;", StringComparison.Ordinal), Is.LessThan(body.IndexOf("link.click()", StringComparison.Ordinal)),
                "le doublon est écarté avant le téléchargement");
            Assert.That(body, Does.Contain("}, 1500);"), "un second téléchargement voulu, plus tard, passe");
        });
    }

    /// <summary>Breadcrumb of a wall's configurator: it showed the address name ("principal") instead of the wall's title.</summary>
    [Test]
    public void SetPageTitle_WhenAPageNamesItself_ShouldGiveTheTitleAndTellTheBreadcrumbOnce()
    {
        var ui = new UiState();
        var changes = 0;
        ui.Changed += () => changes++;

        ui.SetPageTitle("/reports/walls/principal", "Salle de supervision");
        ui.SetPageTitle("/reports/walls/principal", "Salle de supervision");
        ui.SetPageTitle("/reports/walls/autre", " ");

        Assert.Multiple(() =>
        {
            Assert.That(ui.PageTitle("/reports/walls/principal"), Is.EqualTo("Salle de supervision"));
            Assert.That(ui.PageTitle("/reports/walls/autre"), Is.Null, "sans titre, le fil garde « Écran mural »");
            Assert.That(changes, Is.EqualTo(1));
        });
    }

    [Test]
    public void Breadcrumb_WhenOnAWallEditor_ShouldShowTheTitleReadByThePage()
    {
        var crumb = Web("Shared", "Components", "Layout", "Breadcrumb.razor");
        var editor = Web("Pages", "Reports", "WallEditor.razor");

        Assert.Multiple(() =>
        {
            Assert.That(crumb, Does.Contain("_Ui.PageTitle(path) ?? T(\"Écran mural\")"));
            Assert.That(crumb.IndexOf("_Ui.PageTitle(path)", StringComparison.Ordinal), Is.LessThan(crumb.IndexOf("\"inventory\" =>", StringComparison.Ordinal)),
                "avant les noms de pages : un mur nommé « new » ou « tasks » garde son titre");
            Assert.That(editor, Does.Contain("_Ui.SetPageTitle($\"/reports/walls/{Name}\", wall.Title);"));
            Assert.That(editor, Does.Contain("_Ui.SetPageTitle($\"/reports/walls/{Name}\", saved.Title);"), "titre changé puis enregistré : le fil suit");
        });
    }

    /// <summary>
    ///     System "reduce motion": scrolling to an element (help, page under the list, Settings panel) stayed
    ///     animated, because requested as "smooth" by the script, which overrides the CSS rule. No script forces it anymore without reading the
    ///     setting.
    /// </summary>
    [Test]
    public void Scroll_WhenTheSystemAsksForReducedMotion_ShouldNeverBeForcedSmoothByAScript()
    {
        var folder = Path.Combine(RepositoryRoot(), "Wilco.Web", "wwwroot", "js");
        var forced = Directory.EnumerateFiles(folder, "*.js")
            .SelectMany(f => File.ReadAllLines(f).Where(l => l.Contains("'smooth'", StringComparison.Ordinal) && !l.Contains("? 'auto' : 'smooth'", StringComparison.Ordinal))
                .Select(l => Path.GetFileName(f) + " : " + l.Trim()))
            .ToList();

        Assert.Multiple(() =>
        {
            Assert.That(forced, Is.Empty);
            Assert.That(Web("wwwroot", "js", "dialog-helper.js"), Does.Contain("(prefers-reduced-motion: reduce)').matches ? 'auto' : 'smooth'"));
            Assert.That(Web("wwwroot", "js", "settings-page.js"), Does.Contain("(prefers-reduced-motion: reduce)').matches;"));
        });
    }
}
