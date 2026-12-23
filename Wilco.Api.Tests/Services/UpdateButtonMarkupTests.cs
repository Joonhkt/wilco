namespace Wilco.Api.Tests.Services;

/// <summary>"Update glibc" of a vulnerability's detail: never on two lines, the icon stays alone when room is lacking.</summary>
[TestFixture]
public sealed class UpdateButtonMarkupTests
{
    [Test]
    public void UpdateButton_WhenRowIsNarrow_ShouldKeepOnlyTheIconWithNameInTitleAndAriaLabel()
    {
        var razor = Read("Wilco.Web", "Shared", "Components", "VulnerabilityDetail.razor");
        var css = Read("Wilco.Web", "Shared", "Components", "VulnerabilityDetail.razor.css");

        Assert.Multiple(() =>
        {
            Assert.That(razor, Does.Contain("title=\"@label\"").And.Contain("aria-label=\"@label\"").And.Contain("<span class=\"fd-upd-label\">"));
            Assert.That(css, Does.Contain("container-type: inline-size").And.Contain(".fd-upd { white-space: nowrap; }").And.Contain("@container (max-width:").And.Contain(".fd-upd-label { display: none; }"));
        });

        var report = Read("Wilco.Web", "Pages", "Reports", "VulnerabilitiesReport.razor");
        var reportCss = Read("Wilco.Web", "Pages", "Reports", "VulnerabilitiesReport.razor.css");
        Assert.Multiple(() =>
        {
            // Vulnerabilities: the button alone and large (40 px, 1.25 rem icon), without text next to it; the name stays in a tooltip and aria-label.
            Assert.That(report, Does.Contain("title=\"@updateLabel\"").And.Contain("aria-label=\"@updateLabel\"").And.Not.Contain("vr-upd-label"));
            Assert.That(reportCss, Does.Contain("width: 40px").And.Contain("height: 40px").And.Contain(".vr-upd .bi { font-size: 1.25rem; }"));
        });
    }

    private static string Read(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), .. path]));
}
