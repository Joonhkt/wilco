namespace Wilco.Api.Tests.Services;

/// <summary>New VMs in series, Backups: what is checked in the page sources.</summary>
[TestFixture]
public sealed class SerieVmMarkupTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("NewVmDialog_WhenASeries_ShouldListOneRowPerVmWithItsErrorAndTheNextFreeOne", NewVmDialog_WhenASeries_ShouldListOneRowPerVmWithItsErrorAndTheNextFreeOne),
            ("NewVmDialog_WhenAVm_ShouldOfferANumberCappedBySettingsNextToTheName", NewVmDialog_WhenAVm_ShouldOfferANumberCappedBySettingsNextToTheName));

        void NewVmDialog_WhenASeries_ShouldListOneRowPerVmWithItsErrorAndTheNextFreeOne()
        {
            var markup = Read("Wilco.Web", "Pages", "Vms", "NewVmDialog.razor");

            Assert.Multiple(() =>
            {
                Assert.That(markup, Does.Contain("<div class=\"sv-row\">"));
                Assert.That(markup, Does.Contain("NewVmSeriesRules.NameSuggestion(_Series, i, UsedNames)"), "nom pris : le libre suivant d'un clic");
                Assert.That(markup, Does.Contain("NewVmSeriesRules.OctetSuggestions(_Series"), "IP prise : la libre suivante d'un clic");
                Assert.That(markup, Does.Contain("T(\"Reprendre la suite\")"));
                Assert.That(markup, Does.Contain("T(\"Créer les {0} VM\", _Series.Count)"));
                Assert.That(markup, Does.Contain("?? SeriesBlocker ?? BridgeRefusal;"), "le bouton grisé dit combien de VM corriger");
                Assert.That(markup, Does.Contain("Series = Series ? [.. _Series"), "un seul appel : l'API crée la série en un job");
            });
        }

        void NewVmDialog_WhenAVm_ShouldOfferANumberCappedBySettingsNextToTheName()
        {
            var markup = Read("Wilco.Web", "Pages", "Vms", "NewVmDialog.razor");

            Assert.Multiple(() =>
            {
                Assert.That(markup, Does.Contain("<div class=\"nv-field sv-count\">"), "« Nombre » à côté du nom");
                Assert.That(markup, Does.Contain("Max=\"@Math.Max(1, defaults.SeriesMax)\""), "plafond : réglage, jamais en dur");
                Assert.That(markup, Does.Contain("T(\"{0} au plus (Paramètres › Opérations)\", defaults.SeriesMax)"), "le réglage nommé au plafond");
                Assert.That(markup, Does.Contain("private bool Series => _Kind == CreateKind.Vm && _Series.Count > 1;"), "VM seulement ; à 1, rien ne change");
            });
        }
    }

    // A page whose code is in ".razor.cs" is read with it (markup then code).
    private static string Read(params string[] path)
    {
        var file = Path.Combine([RepositoryRoot(), .. path]);
        return ReadSource(file);
    }
}
