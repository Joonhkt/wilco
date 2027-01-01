using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Web;

/// <summary>API/MCP keys: guards read in the markup of the choice of a key's object groups (My account and Permissions).</summary>
[TestFixture]
public sealed class KeyPerimeterScreenMarkupTests
{
    private static string Account(string name) => ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Account", name));

    private static string Rights(string name) => ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Rights", name));

    [Test]
    public void Markup_WhenAKeyIsCreatedOrEdited_ShouldOfferThePerimeterPickerInMyAccountAndInRights()
    {
        var mine = Account("ApiTokensBlock.razor");
        var admin = Rights("ApiTokensTab.razor");

        Assert.Multiple(() =>
        {
            Assert.That(mine, Does.Contain("<ApiTokenPerimeterPicker Choices=\"_List.Groups\" @bind-OnlyHere=\"_OnlyHere\""), "création");
            Assert.That(mine, Does.Contain("<ApiTokenPerimeterPicker Choices=\"_List.Groups\" @bind-OnlyHere=\"_EditOnlyHere\""), "modification");
            Assert.That(admin, Does.Contain("<ApiTokenPerimeterPicker Choices=\"item.Groups\""));
            Assert.That(admin, Does.Contain("WholeAllowed=\"@(!ApiTokenPerimeterRules.IsNarrowed(token))\""), "un administrateur n'élargit pas une clé resserrée");
        });
    }

    [Test]
    public void Markup_WhenTheKeysAreListed_ShouldShowTheirPerimeterAsChipsEverywhereTheirRightsAre()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Regex.Count(Account("ApiTokensBlock.razor"), "<ApiTokenPerimeterChips"), Is.EqualTo(2), "clé créée et liste");
            Assert.That(Rights("ApiTokensTab.razor"), Does.Contain("<ApiTokenPerimeterChips Token=\"token\""));
        });
    }

    [Test]
    public void Markup_WhenTheCreateButtonIsShown_ShouldStayGreyedWhileOnlyHereHasNoGroup()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Account("ApiTokensBlock.razor"), Does.Contain("!ApiTokenPerimeterRules.CanSave(_OnlyHere, _Ticked)"));
            Assert.That(Account("ApiTokensBlock.razor"), Does.Contain("!ApiTokenPerimeterRules.CanSave(_EditOnlyHere, _EditTicked)"));
            Assert.That(Rights("ApiTokensTab.razor"), Does.Contain("!ApiTokenPerimeterRules.CanSave(_EditOnlyHere, _EditTicked)"));
        });
    }

    [Test]
    public void Markup_WhenTheKeyScreensChooseGroups_ShouldUseTheSharedMultiSelect() =>
        // Never a native <select>: guarded for all screens by HouseRulesMarkupTests.
        Assert.That(Account("ApiTokenPerimeterPicker.razor"), Does.Contain("<MultiSelect TValue=\"string\" Choice=\"true\""));

    [Test]
    public void Save_WhenTheKeyPerimeterChanges_ShouldGoThroughTheSameWindowAsTheRights()
    {
        // One window per action: the groups are changed with the rights, in the same save, never through a separate confirmation.
        var mine = Account("ApiTokensBlock.razor");
        var admin = Rights("ApiTokensTab.razor");

        Assert.Multiple(() =>
        {
            Assert.That(mine, Does.Contain("UpdateMyTokenScopeAsync(token.Id, _EditScope ?? \"\", _EditIps ?? \"\", ApiTokenPerimeterRules.Request(_EditOnlyHere, _EditTicked))"));
            Assert.That(admin, Does.Contain("UpdateTokenScopeAsync(item.Token.Id, _EditScope ?? \"\", ApiTokenPerimeterRules.Request(_EditOnlyHere, _EditTicked))"));
            Assert.That(Account("ApiTokenPerimeterPicker.razor"), Does.Not.Contain("ConfirmAsync"));
        });
    }

    [Test]
    public void Markup_WhenTheKeyHasNoPerimeterChoice_ShouldGreyOnlyHereAndSayWhy()
    {
        var picker = Account("ApiTokenPerimeterPicker.razor");

        Assert.That(picker, Does.Contain("disabled=\"@(Choices.Count == 0)\""));
        Assert.That(picker, Does.Contain("Aucun groupe d'objets à cocher"));
    }
}
