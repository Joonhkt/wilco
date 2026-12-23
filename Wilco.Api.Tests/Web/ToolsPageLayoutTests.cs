namespace Wilco.Api.Tests.Web;

/// <summary>Tools page: the tool names of the tiles are never cut.</summary>
[TestFixture]
public sealed class ToolsPageLayoutTests
{
    [Test]
    public void ReportName_WhenLongEnglishTitle_ShouldNotBeTruncated()
    {
        var css = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Tools", "ToolsPage.razor.css"));
        var start = css.IndexOf(".tools-report-name {", StringComparison.Ordinal);
        Assert.That(start, Is.GreaterThanOrEqualTo(0));
        var rule = css[start..css.IndexOf('}', start)];

        Assert.Multiple(() =>
        {
            Assert.That(rule, Does.Not.Contain("text-overflow"), "pas d'ellipse");
            Assert.That(rule, Does.Not.Contain("overflow: hidden"), "rien de rogné");
            Assert.That(rule, Does.Not.Contain("nowrap"), "le nom passe à la ligne");
            Assert.That(rule, Does.Contain("white-space: normal").And.Contain("overflow-wrap: anywhere"));
        });
    }
}
