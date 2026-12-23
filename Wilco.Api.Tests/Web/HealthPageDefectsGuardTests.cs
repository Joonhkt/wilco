using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Defects of the Health page and its windows (no bUnit here: the guard reads the component source, like the other page guards).
///     Each case names the visible behaviour from before.
/// </summary>
[TestFixture]
public sealed partial class HealthPageDefectsGuardTests
{
    [Test]
    public void LongTest_WhenRefused_ShouldKeepChoice()
    {
        var source = Source("Health/HealthFixDialog.razor");
        var disk = Regex.Match(source, @"private async Task RunDiskAsync\(string\? choice\)\s*\{.*?\n    \}", RegexOptions.Singleline).Value;

        Assert.Multiple(() =>
        {
            Assert.That(disk, Is.Not.Empty, "RunDiskAsync introuvable");
            Assert.That(disk, Does.Not.Contain("_DiskChoice ="), "le test long écrasait le choix : après un refus, le bouton principal changeait de verbe");
            Assert.That(disk, Does.Contain("RunCoreAsync(choice)"), "le choix part en paramètre");
            Assert.That(source, Does.Contain("DiskGestureOf(diskChoice ?? _DiskChoice)").And.Contain("ShownOf(fix, diskChoice)"));
        });
    }

    [Test]
    public void TestLongEnEchecGardeLesVerbesDesBoutons() => LongTest_WhenRefused_ShouldKeepChoice();

    [Test]
    public void ReouvertureRemetLeChoixDesDepotsAZero()
    {
        var show = Regex.Match(Source("Health/HealthFixDialog.razor"), @"public async Task ShowAsync\(.*?\n    \}", RegexOptions.Singleline).Value;

        Assert.That(show, Does.Contain("_KeepRepos").And.Contain("false, false, false)"), "« Garder le dépôt entreprise » ne doit pas survivre à la fermeture");
    }

    [Test]
    public void AjouterASauvegardeSansVmAfficheUneErreur()
    {
        var open = Regex.Match(Source("Health/HealthPage.razor"), @"private async Task OpenBackupAddAsync\(.*?\n    \}", RegexOptions.Singleline).Value;
        var empty = open.IndexOf("guests.Count == 0", StringComparison.Ordinal);

        Assert.Multiple(() =>
        {
            Assert.That(empty, Is.GreaterThan(0), "aucune VM lue : le bouton restait muet");
            Assert.That(open[empty..], Does.StartWith("guests.Count == 0").And.Contain("_Toasts.ShowError("));
            Assert.That(empty, Is.LessThan(open.IndexOf("datacenter is null", StringComparison.Ordinal)), "l'erreur passe avant le retour silencieux");
        });
    }

    [Test]
    public void ApplyQuery_WhenSeverityRemoved_ShouldClearFilter()
    {
        var current = new HashSet<HealthSeverity> { HealthSeverity.Critical } as IReadOnlySet<HealthSeverity>;
        var (filter, fromAddress) = HealthOverview.AddressFilter("critical", new HashSet<HealthSeverity>(), null);
        var (cleared, none) = HealthOverview.AddressFilter(null, filter, fromAddress);
        var (kept, _) = HealthOverview.AddressFilter(null, current, fromAddress);
        var (changedByHand, _) = HealthOverview.AddressFilter("", current, null);

        Assert.Multiple(() =>
        {
            Assert.That(filter, Is.EquivalentTo(new[] { HealthSeverity.Critical }));
            Assert.That(cleared, Is.Empty, "le lien suivant sans gravité repart sans filtre");
            Assert.That(none, Is.Null);
            Assert.That(kept, Is.SameAs(current), "un filtre posé à la main n'est jamais effacé par un lien");
            Assert.That(changedByHand, Is.SameAs(current));
        });
        Assert.That(Source("Health/HealthPage.razor"), Does.Contain("HealthOverview.AddressFilter(Gravite, _SeverityFilter, _AddressSeverity)"));
    }

    [Test]
    public void NotChecked_WhenLimitedAccount_ShouldNotOfferCheckNow()
    {
        var page = Source("Health/HealthPage.razor");
        var pending = Regex.Match(page, @"@foreach \(var target in report\.NotChecked\).*?health-block-pending.*?</section>", RegexOptions.Singleline).Value;
        var button = pending.IndexOf("RefreshAsync(target.Id)", StringComparison.Ordinal);

        Assert.Multiple(() =>
        {
            Assert.That(button, Is.GreaterThan(0));
            Assert.That(pending[..button], Does.Contain("target.Kind == HealthSectionKind.Pbs || _Access.ReadsWholeDatacenter(target.Id)"),
                "un compte limité à des VM ne lance pas la vérification du datacenter entier");
        });
    }

    [Test]
    public void ErreurEnregistrementGardeLeFormulaire()
    {
        var source = Source("Health/HealthPbsMuteDialog.razor");

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("else if (_Error is not null && _State is null)"), "l'alerte seule est réservée à l'erreur de lecture");
            Assert.That(source, Does.Contain("@if (_Error is not null)").And.Contain("hp-save-error"), "l'erreur d'enregistrement s'affiche dans le formulaire");
        });
    }

    [Test]
    public void CarteDeGestionEnregistreApresArmement()
    {
        var source = Source("Health/HealthPbsMuteDialog.razor");
        var save = Regex.Match(source, @"<ArmedSubmit [^>]*OnClick=""SaveAsync"">").Value;

        Assert.Multiple(() =>
        {
            Assert.That(save, Does.Contain("Ready=\"_Ready\""), "l'enregistrement de la carte attend l'armement de la cible, l'API l'exige");
            Assert.That(source, Does.Not.Contain("!CardForm(state))"), "la carte de cible reste affichée dans le formulaire de la carte");
            Assert.That(source, Does.Contain("CardForm(state) ? AuditActions.PbsManagementCard"), "la passkey signe l'enregistrement de la carte");
        });
    }

    [Test]
    public void Interval_ShouldBeGrammatical()
    {
        var source = Source("Health/HealthReplicateDialog.razor");

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Not.Contain("T(\"Toutes les\")"), "« Toutes les heure »");
            Assert.That(source, Does.Contain("<label for=\"hr-every\">@T(\"Fréquence\")</label>"));
            Assert.That(source, Does.Contain("i == 60 ? T(\"1 heure\")"));
        });
    }

    private static string Source(string file) =>
        RepositoryFiles.ReadSource(Path.Combine(RepositoryFiles.RepositoryRoot(), "Wilco.Web", "Pages", file)).ReplaceLineEndings("\n");
}
