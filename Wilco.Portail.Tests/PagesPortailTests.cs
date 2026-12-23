using Microsoft.Extensions.Configuration;
using Wilco.Contrats;

namespace Wilco.Portail.Tests;

/// <summary>Rendering of the portal pages: figures, tones, banners and buttons decided on the same value as the one shown.</summary>
[TestFixture]
public sealed class PagesPortailTests
{
    private const string Serveur = "AAAAAAAAAAAAAAAAAAAAAA";
    private static readonly DateTimeOffset _Debut = new(2026, 11, 3, 10, 0, 0, TimeSpan.Zero);

    private static ContextePage Contexte(long? age) => new(new IdentitePortail("marie@acme", "Marie", "alpha"), "Alpha SA", age,
        ReglagesPortail.Lire(new ConfigurationBuilder().Build()), new JetonFormulaire("jeton", "x"), _Debut);

    [Test]
    public void Gauge_When89Point6_ShouldNotShowGreen90()
    {
        var capacite = new CapaciteServeur(null, null, 89.6, 89.6, 89.6, 89.6);
        var vue = new VueClient("alpha", "Alpha SA", [new ServeurClient(Serveur, "srv", EtatServeur.Allume, 89.6, 89.6, 60, Capacite: capacite)],
            Seuils: new SeuilsCapacite(80, 90, 90, 95, 90, 95));

        var accueil = PagesPortail.Accueil(Contexte(5), vue, [], null);
        var fiche = PagesPortail.Fiche(Contexte(5), vue.Serveurs[0], [], null, vue);

        Assert.Multiple(() =>
        {
            Assert.That(accueil, Does.Not.Contain("90 %"), "un chiffre arrondi vers le haut ne passe pas le seuil sans le franchir");
            Assert.That(accueil, Does.Contain("<span class=\"puce ok\"><b>89 %</b>"));
            Assert.That(fiche, Does.Not.Contain("<b>90 %</b>").And.Not.Contain("valeur\">90 %"));
            Assert.That(fiche, Does.Contain("<b class=\"valeur\">89 %</b>"));
        });
    }

    [Test]
    public void Banner_WhenLinkCut_ShouldMentionRequestValidity()
    {
        var coupe = PagesPortail.Accueil(Contexte(95), null, [], null);
        var sansDonnee = PagesPortail.Accueil(Contexte(null), null, [], null);

        Assert.Multiple(() =>
        {
            Assert.That(coupe, Does.Contain("10 min").And.Not.Contain("partiront"));
            Assert.That(sansDonnee, Does.Contain("10 min").And.Not.Contain("partiront"));
        });
    }

    [Test]
    public void Fiche_WhenServerStateIsUnknown_ShouldOfferNoRestoreButton()
    {
        var sauvegardes = new[] { new SauvegardeClient("SAUVEGARDEAAAAAAAAAAA1", _Debut.AddDays(-1), 1000) };
        var vue = new VueClient("alpha", "Alpha SA", [new ServeurClient(Serveur, "srv", EtatServeur.Inconnu, null, null, null, sauvegardes)],
            [GestePortail.Demarrer, GestePortail.Restaurer]);
        var allume = vue with { Serveurs = [vue.Serveurs[0] with { Etat = EtatServeur.Allume }] };

        Assert.Multiple(() =>
        {
            Assert.That(PagesPortail.Fiche(Contexte(5), vue.Serveurs[0], [], null, vue), Does.Not.Contain("/restaurer/"));
            Assert.That(PagesPortail.Fiche(Contexte(5), allume.Serveurs[0], [], null, allume), Does.Contain("/restaurer/"));
        });
    }
}
