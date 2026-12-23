namespace Wilco.Api.Tests.Web;

/// <summary>Permissions › "Give rights" wizard and "What … has rights to": guards read in the markup.</summary>
[TestFixture]
public sealed class AssistantScreenMarkupTests
{
    private static string Read(string name) => ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Rights", name));

    [Test]
    public void Markup_WhenTheAssistantChoosesFromAList_ShouldUseTheSharedSelects()
    {
        // Never a native <select>: guarded for all screens by HouseRulesMarkupTests.
        var assistant = Read("GrantAssistant.razor");
        Assert.That(assistant, Does.Contain("<SingleSelect TValue=\"string\""));
        Assert.That(assistant, Does.Contain("<MultiSelect TValue=\"string\" Choice=\"true\""));
    }

    [Test]
    public void Markup_WhenTheAssistantOpens_ShouldBeOneWindowWithFourStepsAndNoConfirmationOnTop()
    {
        var assistant = Read("GrantAssistant.razor");

        Assert.That(assistant, Does.Contain("<DetailDialog @ref=\"_Dialog\" Form=\"true\""));
        foreach (var step in new[] { "T(\"Qui ?\")", "T(\"Pour quoi faire ?\")", "T(\"Où ?\")", "T(\"Résumé\")" })
            Assert.That(assistant, Does.Contain(step));
        Assert.That(assistant, Does.Contain("GetPoolSuggestionsAsync"));
        Assert.That(assistant, Does.Contain("CreateObjectGroupAsync"));
    }

    [Test]
    public void Markup_WhenTheQuickRuleLineAndTheFicheOfferTheAssistant_ShouldOpenTheSameWindow()
    {
        var page = Read("RightsPage.razor");

        Assert.That(page, Does.Contain("<GrantAssistant @ref=\"_Assistant\""));
        Assert.That(page.Split("OpenAssistantAsync(type, id)").Length - 1, Is.EqualTo(2), "ligne rapide et « À quoi a droit »");
        Assert.That(page, Does.Contain("T(\"Assistant\")"));
        Assert.That(page, Does.Contain("T(\"Donner des droits\")"));
    }

    [Test]
    public void Markup_WhenAFicheIsOpened_ShouldShowWhatTheyHaveARightToInsteadOfWhatTheySee()
    {
        var page = Read("RightsPage.razor");
        var code = Read("RightsPage.razor.cs");

        Assert.That(page, Does.Contain("T(\"À quoi a droit {0}\", name)"));
        Assert.That(page, Does.Contain("<AccessExplainBody Explanation=\"_Explanation\""));
        Assert.That(page, Does.Not.Contain("Ce que voit {0}"));
        var load = code[code.IndexOf("private async Task LoadAccessAsync", StringComparison.Ordinal)..];
        load = load[..load.IndexOf("_Explanation = explanation.Data;", StringComparison.Ordinal)];
        // A person picked during the reading never shows the explanation of the previous one.
        Assert.That(load.IndexOf("GetAccessExplanationAsync(principal)", StringComparison.Ordinal), Is.GreaterThan(0));
        Assert.That(load, Does.Contain("if (_Selected != (type, id))"));
    }

    [Test]
    public void Markup_WhenTheExplanationIsShown_ShouldLinkTheGroupToWhereItIsUsedAndSayNeverWhatStaysClosed()
    {
        var body = Read("AccessExplainBody.razor");

        Assert.That(body, Does.Contain("current.Reason.ObjectGroupId"));
        Assert.That(body, Does.Contain("T(\"Où est-il utilisé ?\")"));
        Assert.That(body, Does.Contain("T(\"Jamais\")"));
        Assert.That(body, Does.Contain("<EmptyState"));
        Assert.That(body, Does.Contain("<LoadingSpinner"));
    }
}
