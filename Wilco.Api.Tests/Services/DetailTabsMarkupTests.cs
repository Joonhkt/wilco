using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Tabs and Back: "replace" everywhere. Link tabs (datacenter, node, PBS pages) replace the address
///     like the button tabs of the VM page; middle click and Ctrl+click keep the browser's new tab.
/// </summary>
[TestFixture]
public sealed class DetailTabsMarkupTests
{
    [Test]
    public void DetailTabs_WhenTabsOverflow_ShouldOfferAnIconOnlyMenuButtonForTheTabsThatDoNotFit()
    {
        var markup = Source("Wilco.Web", "Shared", "Components", "DetailTabs.razor");
        var more = Source("Wilco.Web", "Shared", "Components", "TabFitMore.razor");

        Assert.Multiple(() =>
        {
            // Bar adjusted by tab-fit.js: "⋯" for the tabs that do not fit, then icons only.
            Assert.That(markup, Does.Contain("data-tab-fit").And.Contain("data-fit-item").And.Contain("tab-fit-label").And.Contain("<TabFitMore"));
            // "⋯" button without text: name and title only, menu as a DropdownMenu (menu role, Escape and outside click).
            Assert.That(more, Does.Contain("<i class=\"bi bi-three-dots\" aria-hidden=\"true\"></i>").And.Contain("aria-label=\"@T(\"Autres onglets\")\""));
            Assert.That(more, Does.Contain("<DropdownMenu").And.Contain("aria-haspopup=\"menu\"").And.Contain("role=\"menuitem\"").And.Contain("data-fit-index"));
            Assert.That(Regex.Match(more, @"<button[^>]*tab-fit-morebtn[^>]*>(.*?)</button>", RegexOptions.Singleline).Groups[1].Value.Trim(),
                Is.EqualTo("<i class=\"bi bi-three-dots\" aria-hidden=\"true\"></i>"), "aucun texte dans le bouton");
        });
    }

    private static string Source(params string[] parts) => ReadSource(Path.Combine([RepositoryRoot(), .. parts]));
}
