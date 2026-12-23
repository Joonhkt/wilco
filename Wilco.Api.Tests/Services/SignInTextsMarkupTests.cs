namespace Wilco.Api.Tests.Services;

/// <summary>Texts left hard-coded: title of the sign-in tab, "Changes things" and breadcrumb.</summary>
[TestFixture]
public sealed class SignInTextsMarkupTests
{
    [TestCase("Components/LoginPage.razor", "<title>@T(\"Connexion - {app}\")</title>", "<title>Connexion - ")]
    [TestCase("Shared/Components/Layout/Breadcrumb.razor", "aria-label=\"@T(\"Fil d'Ariane\")\"", "aria-label=\"breadcrumb\"")]
    // "0 of 8 irreversible action" in the singular next to "2 of 40 functions": the noun follows the total, always plural.
    [TestCase("Pages/Rights/RolesTab.razor", "@T(\"sur {0}\", RoleLevels.IrreversibleTotal) @T(\"gestes sans retour\")", "T(\"geste sans retour\")")]
    // "0 members · Entra ID" in People for a linked group that has 2 in Entra: "signed in", like the Linked groups tab.
    [TestCase("Pages/Rights/RightsPage.razor.cs", "Words.N(count, T(\"déjà venu\"), T(\"déjà venus\"))", "Words.N(group.MemberIds.Count + group.PeopleCount, T(\"membre\")")]
    public void Markup_WhenShown_ShouldTranslateTheText(string file, string expected, string hardCoded)
    {
        var markup = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", file));

        Assert.Multiple(() =>
        {
            Assert.That(markup, Does.Contain(expected));
            Assert.That(markup, Does.Not.Contain(hardCoded));
        });
    }
}
