using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Health page: a stray "}" showed at the bottom of the page (one Razor brace too many, rendered as text). Each
///     "@if / else / @foreach" block opened in the markup is closed once, no more.
/// </summary>
[TestFixture]
public sealed partial class HealthPageMarkupTests
{
    [Test]
    public void HealthPage_ShouldCloseEachRazorBlockOnceAndRenderNoStrayBrace()
    {
        var markup = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Health", "HealthPage.razor"));
        var lines = markup[..markup.IndexOf("@code", StringComparison.Ordinal)].Split('\n').Select(l => l.Trim()).ToList();
        var opened = lines.Count(l => l == "{" || l == "@{" || (l.EndsWith('{') && Opener().IsMatch(l)));
        var closed = lines.Count(l => l == "}");

        Assert.That(closed, Is.EqualTo(opened), "autant de « } » que de blocs ouverts : un « } » de plus s'affiche dans la page");
    }

    [GeneratedRegex(@"^(@?(if|else|foreach|for|while|switch)\b|@\{)")]
    private static partial Regex Opener();

    [Test]
    public void Buttons_WhenTheDatacenterOrItsJobsCannotBeRead_ShouldSayItInsteadOfDoingNothing()
    {
        var code = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Health", "HealthPage.razor.cs"));
        var reader = code[code.IndexOf("private async Task<DatacenterDto?> ReadDatacenterAsync", StringComparison.Ordinal)..];
        reader = reader[..reader.IndexOf("\n    }", StringComparison.Ordinal)];
        var jobs = code[code.IndexOf("var jobs = await _Api.GetBackupJobsAsync(dcId);", StringComparison.Ordinal)..];

        Assert.Multiple(() =>
        {
            Assert.That(Regex.Count(code, @"_Api\.GetDatacenterAsync\("), Is.EqualTo(1), "une seule lecture du datacenter : celle qui annonce son échec");
            Assert.That(reader, Does.Contain("_Toasts.ShowError("));
            Assert.That(jobs[..jobs.IndexOf("return;", StringComparison.Ordinal)], Does.Contain("_Toasts.ShowError("));
        });
    }
}
