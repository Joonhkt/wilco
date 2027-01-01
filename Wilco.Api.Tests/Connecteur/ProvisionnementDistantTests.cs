using Entities.Services;
using System.Text;
using Wilco.Connecteur.Identite;
using Wilco.Connecteur.Zone;
using Wilco.Contrats;

namespace Wilco.Api.Tests.Connecteur;

[TestFixture]
public sealed class ProvisionnementDistantTests
{
    [Test]
    public void Lire_WhenWishesWrittenToTheContract_ShouldReadTheSameWishes()
    {
        IReadOnlyList<ProxmoxIdentityWish> souhaits =
        [
            new(ProxmoxPersonKind.Entra, "oid-1", "jules@example.com", "operateur", true, "entra:oid-1"),
            new(ProxmoxPersonKind.Assumed, "assume:wilco-systeme", "wilco-systeme", "systeme", true)
        ];

        var relus = ProvisionnementDistant.Lire(ProvisionnementDistant.Souhaits(souhaits));

        Assert.That(relus, Is.EqualTo(souhaits));
    }

    [TestCase("Inconnu", "oid", "jules")]
    [TestCase("42", "oid", "jules")]
    [TestCase("Entra", "", "jules")]
    [TestCase("Entra", "oid", " ")]
    public void Lire_WhenAWishIsMalformed_ShouldRefuseTheWholePass(string nature, string id, string connexion)
    {
        var relus = ProvisionnementDistant.Lire([new SouhaitIdentite("Local", "u1", "a", null, true), new SouhaitIdentite(nature, id, connexion, null, true)]);

        Assert.That(relus, Is.Null);
    }

    [Test]
    public void LireBilan_WhenWrittenByTheConnector_ShouldKeepReportAuditAndDepartures()
    {
        var bilan = new BilanProvisionnement(true, new ProvisioningReport(1, 2, 3, 0, 0, 4, [], true),
            [new IdentityAuditEntry("dc1", ProxmoxIdentityActionKind.CreateUser, "jules@wilco", null, "wilco-operateur", true, null)], ["local:u2"]);

        var relu = ProvisionnementDistant.LireBilan(ProvisionnementDistant.Ecrire(bilan));

        Assert.Multiple(() =>
        {
            Assert.That(relu.Actif, Is.True);
            Assert.That(relu.Rapport!.Created, Is.EqualTo(1));
            Assert.That(relu.Rapport.Skipped, Is.EqualTo(4));
            Assert.That(relu.Audit.Single(), Is.EqualTo(bilan.Audit[0]));
            Assert.That(relu.Departs, Is.EqualTo(new[] { "local:u2" }));
        });
    }

    [Test]
    public void LireBilan_WhenDataIsNotABilan_ShouldThrow()
    {
        Assert.Throws<InvalidOperationException>(() => ProvisionnementDistant.LireBilan(null));
    }

    [TestCase(8, "MDP-ROOT", "MDP-ROOT")]
    [TestCase(64, "MDP-ROOT", null)]
    [TestCase(4, "MDP-ROOT", null)]
    [TestCase(null, "MDP-ROOT", null)]
    public async Task EntreeAsync_WhenSignedLengthCompared_ShouldGiveTheInputOnlyIfItMatches(int? longueur, string envoye, string? attendu)
    {
        var entree = await ConnecteurLocal.EntreeAsync(() => new ByteArrayContent(Encoding.UTF8.GetBytes(envoye)),
            new ContenuEnvoye(3, "text/plain; charset=utf-8", longueur), 64, CancellationToken.None);

        Assert.That(entree, Is.EqualTo(attendu));
    }

    [Test]
    public void EntreeMax_WhenCommandGiven_ShouldBeLargerForTheScriptOnly() =>
        Assert.Multiple(() =>
        {
            Assert.That(ConnecteurLocal.EntreeMax(NodeSshCommand.SelfUpdate), Is.EqualTo(1024 * 1024));
            Assert.That(Enum.GetValues<NodeSshCommand>().Where(c => c != NodeSshCommand.SelfUpdate).Select(ConnecteurLocal.EntreeMax), Is.All.EqualTo(256 * 1024));
        });

    [Test]
    public async Task EntreeAsync_WhenSignedLengthAboveTheLimit_ShouldRefuseWithoutReading()
    {
        var lu = false;
        var entree = await ConnecteurLocal.EntreeAsync(() =>
            {
                lu = true;
                return new ByteArrayContent([]);
            },
            new ContenuEnvoye(3, "text/plain", 65), 64, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(entree, Is.Null);
            Assert.That(lu, Is.False);
        });
    }

    [TestCase(NodeSshCommand.Join, true)]
    [TestCase(NodeSshCommand.NetApply, true)]
    [TestCase(NodeSshCommand.JoinFacts, false)]
    public void PrendEntree_WhenCommandGiven_ShouldAllowInputOnlyForJoinAndConfigurationFiles(NodeSshCommand commande, bool attendu)
    {
        Assert.That(Catalogue.PrendEntree(commande), Is.EqualTo(attendu));
    }
}
