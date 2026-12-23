using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>Operations pages: layouts checked in the sources.</summary>
[TestFixture]
public sealed class SdnNamesMarkupTests
{
    [Test]
    public void SdnNames_WhenLimitedTo8Characters_ShouldSayItNextToTheField() =>
        Assert.Multiple(() =>
        {
            // Proxmox limits the identifier of a zone or a VNet to 8 characters: "claudetest" became "claudete" without saying so.
            foreach (var file in new[] { "SdnNewVnetDialog.razor", "SdnObjectDialog.razor" })
            {
                var markup = Source("Wilco.Web", "Pages", "Sdn", file);
                var limited = Regex.Count(markup, "maxlength=\"8\"");
                Assert.That(limited, Is.GreaterThan(0), file);
                Assert.That(Regex.Count(markup, "8 caractères au plus\"\\)"), Is.GreaterThanOrEqualTo(limited), file);
            }
        });

    private static string Source(params string[] parts) => ReadSource(Path.Combine([RepositoryRoot(), .. parts]));
}
