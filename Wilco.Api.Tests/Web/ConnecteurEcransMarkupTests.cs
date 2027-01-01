using Wilco.Api.Tests.FakePve;

namespace Wilco.Api.Tests.Web;

/// <summary>Connector screens: Semaphore card without a project, "Add a production" wizard closed, status dots read again.</summary>
[TestFixture]
public sealed class ConnecteurEcransMarkupTests
{
    private static string Read(params string[] parts) => File.ReadAllText(Path.Combine([DemoCompose.Root, .. parts]));

    [Test]
    public void SemaphoreCard_WhenTokenSeesNoProject_ShouldShowAMessage()
    {
        var page = Read("Wilco.Web", "Pages", "Integrations", "ConnectorExplorer.razor");

        Assert.Multiple(() =>
        {
            Assert.That(page, Does.Contain("else if (_Projects is { Count: 0 })"));
            Assert.That(page, Does.Contain("@T(\"Aucun projet visible avec ce jeton.\")"));
        });
    }

    [Test]
    public void AjouterProd_WhenTokenCancelledOrRevoked_ShouldEndTheFollowUpAndHideTheButtons()
    {
        var fenetre = Read("Wilco.Web", "Shared", "Components", "Admin", "AjouterProdDialog.razor");

        Assert.Multiple(() =>
        {
            Assert.That(fenetre, Does.Contain("ConnecteurEnrolRules.Fini(_Etat?.Etat)"));
            Assert.That(fenetre, Does.Contain("ConnecteurEnrolRules.EstCelui(_Cree?.Id, c.Id)"));
            Assert.That(fenetre, Does.Contain("while (!ct.IsCancellationRequested && !_Lie && !_Fini)"));
            Assert.That(fenetre, Does.Contain("else if (!_Lie && !_Fini && _PasskeyRequise)"));
            Assert.That(fenetre, Does.Contain("else if (!_Lie && !_Fini)"));
            Assert.That(fenetre, Does.Contain("@if (_Cree is null || _Fini)"), "jeton fini : « Créer la commande de liaison » revient");
        });
    }

    [Test]
    public void ConnectionPills_WhenViewAsChangesDuringARead_ShouldReadAgain()
    {
        var pastilles = Read("Wilco.Web", "Shared", "Components", "Layout", "ConnectionPills.razor");

        Assert.Multiple(() =>
        {
            Assert.That(pastilles, Does.Contain("ReloadGate _Reads = new()"));
            Assert.That(pastilles, Does.Contain("while (_Reads.Finish())"));
        });
    }

    [TestCase("Annule", true)]
    [TestCase("Revoque", true)]
    [TestCase("Lie", false)]
    [TestCase("AttenteLiaison", false)]
    [TestCase(null, false)]
    public void Cancelled_OrRevoked_ShouldEndTheFollowUp(string? etat, bool fini) =>
        Assert.That(global::Entities.Services.ConnecteurEnrolRules.Fini(etat), Is.EqualTo(fini));

    [TestCase("prod-3-a1b2c3", "prod-3-a1b2c3", true)]
    [TestCase("prod-3-a1b2c3", "prod-3-a1b2c3-958d6b3229552c28", true)]
    [TestCase("prod-3-a1b2c3", "prod-3-a1b2c4-958d6b3229552c28", false)]
    [TestCase("prod-3-a1b2c3", "prod-3-a1b2c34", false)]
    [TestCase(null, "prod-3-a1b2c3", false)]
    public void EstCelui_WhenLinked_ShouldFollowTheNumberThatEndsWithItsMark(string? cree, string id, bool attendu) =>
        Assert.That(global::Entities.Services.ConnecteurEnrolRules.EstCelui(cree, id), Is.EqualTo(attendu));

    [Test]
    public void ReloadGate_WhenARequestArrivesDuringARead_ShouldReadOnceMore()
    {
        var porte = new global::Entities.Services.ReloadGate();

        var premiere = porte.TryStart();
        var pendant = porte.TryStart();
        var encorePendant = porte.TryStart();
        var relire = porte.Finish();
        var fin = porte.Finish();
        var suivante = porte.TryStart();

        Assert.Multiple(() =>
        {
            Assert.That(premiere, Is.True);
            Assert.That((pendant, encorePendant), Is.EqualTo((false, false)), "une lecture à la fois");
            Assert.That(relire, Is.True, "la demande arrivée pendant la lecture est relue");
            Assert.That(fin, Is.False, "une seule fois de plus");
            Assert.That(suivante, Is.True);
        });
    }
}
