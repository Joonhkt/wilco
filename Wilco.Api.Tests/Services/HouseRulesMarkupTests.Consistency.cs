using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>Consistency: a single Refresh button, a single "not found", a skip link, percentages in the same form.</summary>
public sealed partial class HouseRulesMarkupTests
{
    [GeneratedRegex(@"<button[^>]*\brefresh-btn\b[^>]*\bbtn-icon\b|<button[^>]*\bbtn-icon\b[^>]*\brefresh-btn\b")]
    private static partial Regex HandMadeRefreshButton();

    [GeneratedRegex(@"\$""[^""\n]*\{[^{}""]+\} %")]
    private static partial Regex HardPercentInterpolation();

    /// <summary>Hand-made Refresh buttons (refresh-btn icon square): only those that do not reread remain (Check again, Regenerate); the number
    /// can only go down.</summary>
    private const int HandMadeRefreshButtonsMax = 3;

    [Test]
    public void RefreshButtons_WhenMarkupScanned_ShouldUseTheSharedRefreshButton()
    {
        var component = Razor(Path.Combine(RepositoryRoot(), "Wilco.Web", "Shared", "Components", "RefreshButton.razor"));
        var count = WebFiles(".razor").Where(f => !f.EndsWith("RefreshButton.razor", StringComparison.Ordinal)).Sum(f => HandMadeRefreshButton().Count(Razor(f)));
        Assert.Multiple(() =>
        {
            Assert.That(component, Does.Contain("refresh-btn").And.Contain("T(\"Rafraîchir\")"), "une bulle « Rafraîchir » par défaut");
            Assert.That(count, Is.LessThanOrEqualTo(HandMadeRefreshButtonsMax), "Rafraîchir = le composant RefreshButton, pas un bouton refresh-btn de plus");
        });
    }

    [Test]
    public void NotFound_WhenPagesScanned_ShouldUseTheSingleNotFoundScreen()
    {
        var faults = new List<string>();
        foreach (var (page, need) in new[] { ("Tasks/OperationPage.razor", "NotFoundScreen"), ("Vms/ConsoleWindow.razor", "NotFoundScreen"), ("ReadableRoute.razor", "NotFoundScreen"),
                     ("Arming/TokenArmingRequestPage.razor", "NotFoundScreen"), ("Jobs/JobPage.razor", "NotFoundScreen"), ("Pbs/PbsDetail.razor", "NotFoundScreen"),
                     ("Tasks/ConversationPage.razor", "NotFoundScreen") })
        {
            if (!Razor(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", page)).Contains(need, StringComparison.Ordinal))
                faults.Add(page);
        }

        Assert.That(faults, Is.Empty, "« introuvable » = <NotFoundScreen/>, un seul gabarit\n" + string.Join("\n", faults));
    }

    [Test]
    public void MainLayout_WhenScanned_ShouldOfferTheSkipLinkToTheContent()
    {
        var layout = Razor(Path.Combine(RepositoryRoot(), "Wilco.Web", "Shared", "MainLayout.razor"));
        Assert.Multiple(() =>
        {
            Assert.That(layout, Does.Contain("class=\"skip-link\" href=\"#main-content\""), "lien « Aller au contenu » en tête de page");
            Assert.That(layout, Does.Contain("id=\"main-content\""), "la cible du lien");
        });
    }

    [Test]
    public void Percents_WhenMarkupScanned_ShouldNotWriteThePercentSignByHand()
    {
        var faults = WebFiles(".razor").Where(f => HardPercentInterpolation().IsMatch(Razor(f))).Select(WebRelative).ToList();
        Assert.That(faults, Is.Empty, "un % affiché passe par DisplayFormat (WholePercent, WholePercentOf100), jamais « {x} % » écrit à la main\n" + string.Join("\n", faults));
    }
}
