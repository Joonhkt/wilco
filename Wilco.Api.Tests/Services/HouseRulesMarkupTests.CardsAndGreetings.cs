namespace Wilco.Api.Tests.Services;

/// <summary>
///     "Design" and "visual" areas: fixed defects, guarded by reading the style sheets and the markup.
/// </summary>
public sealed partial class HouseRulesMarkupTests
{
    [Test]
    public void HealthWidget_WhenOpenButtonShown_ShouldUseTheTextButtonHeightToken()
    {
        var css = Source("Wilco.Web", "Shared", "Components", "Widgets", "HealthWidget.razor.css");

        Assert.That(css, Does.Contain("min-height: var(--btn-h);").And.Not.Contain("min-height: 44px"), "« Ouvrir Santé » a la hauteur d'un bouton à texte (jeton --btn-h), jamais une hauteur en dur");
    }

    [Test]
    public void ClusterStats_WhenCardsShown_ShouldNotRepeatTheirSubtitleInTheSectionTitle()
    {
        var page = Source("Wilco.Web", "Pages", "Stats", "ClusterStats.razor");

        Assert.That(page, Does.Not.Contain("SectionNote="), "la phrase « une courbe par nœud » est déjà sous le titre de la carte : pas deux fois à 40 px d'écart");
    }

    [Test]
    public void PasswordGreetings_WhenNameShown_ShouldShowTheFullDisplayName()
    {
        var change = Source("Wilco.Web", "Pages", "Account", "PasswordChangePage.razor");
        var rights = Source("Wilco.Web", "Pages", "Rights", "RightsPage.razor");

        Assert.Multiple(() =>
        {
            Assert.That(change, Does.Not.Contain("FirstName(_Account.DisplayName)"), "« Bonjour Léa Roux », jamais le premier mot seul (« Léa »)");
            Assert.That(rights, Does.Not.Contain("FirstName(temporary.User.DisplayName)"), "La fenêtre du mot de passe provisoire nomme la personne en entier");
        });
    }
}
