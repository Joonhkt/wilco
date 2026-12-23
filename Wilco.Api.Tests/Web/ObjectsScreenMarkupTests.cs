namespace Wilco.Api.Tests.Web;

/// <summary>Permissions › Objects: guards read in the markup of the object groups screen and of the quick row.</summary>
[TestFixture]
public sealed class ObjectsScreenMarkupTests
{
    private static string Read(string name) => ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Rights", name)).ReplaceLineEndings("\n");

    [Test]
    public void Tabs_WhenTheRightsPageIsOpened_ShouldHaveAnObjectsTabBetweenLinkedGroupsAndRoles()
    {
        var page = Read("RightsPage.razor.cs");

        Assert.That(page, Does.Contain("new(ObjectsTabKey, \"Objets@@droits\", \"bi-boxes\")"));
        Assert.That(page.IndexOf("LinkedTabKey, \"Groupes reliés\"", StringComparison.Ordinal), Is.LessThan(page.IndexOf("ObjectsTabKey, \"Objets@@droits\"", StringComparison.Ordinal)));
        Assert.That(page.IndexOf("ObjectsTabKey, \"Objets@@droits\"", StringComparison.Ordinal), Is.LessThan(page.IndexOf("RolesTabKey, \"Rôles\"", StringComparison.Ordinal)));
        Assert.That(Read("RightsPage.razor"), Does.Contain("<ObjectsTab OnChanged=\"LoadObjectGroupsAsync\" OnOpenHolder=\"OpenHolderAsync\"/>"));
    }

    [Test]
    public void Markup_WhenTheObjectSearchChoosesAType_ShouldUseTheSharedMultiSelect() =>
        // Never a native <select>: guarded for all screens by HouseRulesMarkupTests.
        Assert.That(Read("ObjectSearch.razor"), Does.Contain("<MultiSelect TValue=\"ObjectMemberType\""));

    [Test]
    public void Markup_WhenTheObjectsScreensShowNoData_ShouldUseTheSharedEmptyStateAndRefreshButton()
    {
        var tab = Read("ObjectsTab.razor");

        Assert.That(tab, Does.Contain("<EmptyState Icon=\"bi-folder2-open\""));
        Assert.That(tab, Does.Contain("<RefreshButton OnClick=\"LoadAsync\""));
        Assert.That(Read("ObjectUsageDialog.razor"), Does.Contain("<EmptyState"));
        Assert.That(Read("ObjectSearch.razor"), Does.Contain("<RefreshButton"));
    }

    [Test]
    public void Markup_WhenTheObjectsScreensOpenWindows_ShouldUseTheSharedDialogsAndOneWindowPerAction()
    {
        // One window per action: the editor shows "What it changes" in its own window, never a confirmation on top.
        var editor = Read("ObjectGroupEditor.razor");
        var delete = Read("ObjectGroupDeleteDialog.razor");

        Assert.That(editor, Does.Contain("<DetailDialog @ref=\"_Dialog\" Form=\"true\""));
        Assert.That(editor, Does.Contain("PreviewObjectGroupChangeAsync"));
        Assert.That(delete, Does.Contain("<DetailDialog @ref=\"_Dialog\""));
        Assert.That(Read("ObjectUsageDialog.razor"), Does.Contain("<DetailDialog @ref=\"_Dialog\""));
    }

    [Test]
    public void Markup_WhenAGroupIsDeleted_ShouldAskThePreviewFirstAndNameWhoHoldsIt()
    {
        var delete = Read("ObjectGroupDeleteDialog.razor");

        // Refused: those who hold it are named; otherwise the window says from which groups it will be removed, and the button says it again.
        Assert.That(delete.IndexOf("PreviewObjectGroupDeleteAsync(group.Id)", StringComparison.Ordinal), Is.LessThan(delete.IndexOf("DeleteObjectGroupAsync(_Id)", StringComparison.Ordinal)));
        Assert.That(delete, Does.Contain("ObjectGroupViewRules.HolderText(holder)"));
        Assert.That(delete, Does.Contain("T(\"Il sera retiré de : {0}\""));
        Assert.That(delete, Does.Contain("T(\"Supprimer et retirer de {0}\""));
        Assert.That(delete, Does.Contain("T(\"Où est-il utilisé ?\")"));
    }

    [Test]
    public void Markup_WhenTheQuickRuleLineGivesARole_ShouldOfferAllOrGroupsAndNoMoreDatacenterPoolOrVm()
    {
        var page = Read("RightsPage.razor");
        var line = page[page.IndexOf("<div class=\"rt-grant\"", StringComparison.Ordinal)..];
        line = line[..line.IndexOf("<FormError Message=\"@_GrantError\"/>", StringComparison.Ordinal)];

        Assert.That(line, Does.Contain("<MultiSelect TValue=\"string\" Choice=\"true\" CssClass=\"w-auto\" Label=\"Groupes d'objets\" AllLabel=\"Tout\""));
        Assert.That(line, Does.Not.Contain("ScopeType.Pool").And.Not.Contain("ScopeType.Vm").And.Not.Contain("ScopeType.Datacenter"));
        Assert.That(line, Does.Not.Contain("Choisir le pool").And.Not.Contain("Choisir la VM").And.Not.Contain("Choisir le datacenter"));
        Assert.That(page, Does.Contain("GrantScopeRules.ByRole(direct)"));
    }

    [Test]
    public void Search_WhenTheNameIsTyped_ShouldWaitForAPauseBeforeReadingAgain()
    {
        var source = Read("ObjectSearch.razor");

        Assert.That(source, Does.Contain("await Task.Delay(300, token);"));
        Assert.That(source, Does.Contain("_Debounce.Renew()"));
        Assert.That(source, Does.Contain("ObjectGroupRules.Searchable"));
    }

    [Test]
    public void Markup_WhenAnObjectsWindowOpensOnAnotherTarget_ShouldRenderTheNewStateAndPassTheEditedGroupToThePicker()
    {
        // These windows have no parameter that changes: without StateHasChanged they open empty or on the previous target.
        Assert.That(Read("ObjectUsageDialog.razor"), Does.Contain("StateHasChanged();\n        await _Dialog.ShowAsync();").And.Contain("_Error = response.Error;\n        StateHasChanged();"));
        Assert.That(Read("ObjectGroupDeleteDialog.razor"), Does.Contain("StateHasChanged();\n        await _Dialog.ShowAsync();"));
        // "@": without it, the identifier passed is the string "_Id" and the group itself is offered.
        Assert.That(Read("ObjectGroupEditor.razor"), Does.Contain("EditedId=\"@_Id\""));
        Assert.That(Read("RolesTab.razor"), Does.Contain("scopes.Where(s => !RightsValidator.IsLegacyScope(s))"));
        // Mandate without an arming code (disabled): step 2 is not titled "Confirm with your code".
        Assert.That(ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Account", "ApiTokenMandateDialog.razor")), Does.Contain("Required: true } ? T(\"Confirmer avec votre code\") : T(\"Confirmer le mandat\")"));
    }
}
