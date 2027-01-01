using System.Text;
using Wilco.Contrats;
using Wilco.Contrats.Modules;

namespace Wilco.Api.Tests.Tunnel;

/// <summary>What a connector says of the approval that it asks, and the word of the core: bytes of a connector written in another language.</summary>
[TestFixture]
public sealed class ApprobationsContratTests
{
    private const string Hello = """{"id":"prod-1-a1b2c3","versions":[1],"versionImage":"1.0.0","empreinteCertificat":"abababababababababababababababababababababababababababababababab","derniereTeteAudit":null,"tailleMaxTrame":1048576""";

    private const string Write = """{"v":1,"id":"00000000000000000000000000000002","emis":"2025-12-24T18:13:19+00:00","expire":"2025-12-24T18:14:19+00:00","connecteur":"prod-1-a1b2c3","datacenter":"dc1","emetteur":{"oid":"alice","upn":"alice@example.test","nature":"Personne","job":null,"numeroOperation":"11131.26A-2"},"portee":null,"corps":{"type":"ecriture","cible":"Pve","methode":"POST","chemin":"nodes/pve1/qemu/104/status/start","formulaire":[],"delaiSecondes":null,"contenu":null}""";

    private const string Word = ""","armement":{"arming":"5a5a5a5a5a5a5a5a5a5a5a5a5a5a5a5a5a5a5a5a5a5a5a5a5a5a5a5a5a5a5a5a","person":"alice","job":null,"place":"dc1","count":100,"end":1766603600}""";

    [TestCase("}", null)]
    [TestCase(",\"approbation\":\"core\"}", Approbations.Coeur)]
    [TestCase(",\"approbation\":\"both\"}", "both")]
    public void LireBonjour_WhenItSaysWhatItAsks_ShouldTakeItAsIs(string end, string? expected) =>
        Assert.That(SerialisationContrat.LireBonjour(Encoding.UTF8.GetBytes(Hello + end))?.Approbation, Is.EqualTo(expected));

    [Test]
    public void Ecrire_WhenTheOrderCarriesTheWordOfTheCore_ShouldGiveTheAgreedBytes()
    {
        var emitted = DateTimeOffset.FromUnixTimeSeconds(1766599999);
        var order = new Ordre(1, "00000000000000000000000000000002", emitted, emitted.AddMinutes(1), "prod-1-a1b2c3", "dc1",
            new Emetteur("alice", "alice@example.test", NatureEmetteur.Personne, null, "11131.26A-2"), null,
            new Ecriture(CibleEcriture.Pve, "POST", "nodes/pve1/qemu/104/status/start", [], null));
        var told = order with { Armement = new Proof.Armed(string.Concat(Enumerable.Repeat("5a", 32)), "alice", null, "dc1", 100, 1766603600) };

        Assert.Multiple(() =>
        {
            Assert.That(Encoding.UTF8.GetString(SerialisationContrat.Ecrire(told)), Is.EqualTo(Write + Word + "}"));
            Assert.That(Encoding.UTF8.GetString(SerialisationContrat.Ecrire(order)), Is.EqualTo(Write + "}"), "unknown to an earlier connector");
        });
    }

    [TestCase("SHA256:kept", ",\"cleHote\":\"SHA256:kept\"")]
    [TestCase(null, "")]
    public void Ecrire_WhenANodeCommandGivesTheHostKeyOfTheCore_ShouldGiveTheAgreedBytes(string? kept, string expected)
    {
        var order = new Ordre(1, "5", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, "prod-1-a1b2c3", "dc1", new Emetteur(null, null, NatureEmetteur.Systeme, null, null), null,
            new CommandeNoeud("check", "pve1", [], kept));

        Assert.That(Encoding.UTF8.GetString(SerialisationContrat.Ecrire(order)),
            Does.EndWith("\"corps\":{\"type\":\"commandeNoeud\",\"commande\":\"check\",\"noeud\":\"pve1\",\"arguments\":[]" + expected + "}}"));
    }
}
