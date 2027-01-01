using System.Text;
using System.Text.Json;

namespace Wilco.Contrats.Tests;

[TestFixture]
public sealed class SerialisationContratTests
{
    private static IEnumerable<CorpsOrdre> Corps()
    {
        yield return new Lecture("/cluster/resources", [new ChampFormulaire("type", "vm")]);
        yield return new Ecriture(CibleEcriture.Pbs, "DELETE", "/admin/datastore/ds1/snapshots", [new ChampFormulaire("backup-id", "100")], 30);
        yield return new Ecriture(CibleEcriture.Pve, "POST", "/nodes/pve1/storage/local/upload", [], 600, new ContenuEnvoye(7, "multipart/form-data; boundary=x", 1024));
        yield return new Geste("vm.redemarrer", [new ChampFormulaire("vmid", "100")]);
        yield return new CommandeNoeud("upgrade", "pve1", ["--yes"]);
        yield return new OuvrirFlux(NatureFlux.Telechargement, "local:iso/debian.iso", 9, 30);
        yield return new Provisionner("oid-2", "ops@example.com", "operateur");
        yield return new Config(["https://10.0.0.1:8006", "https://10.0.0.2:8006"], ["AB:CD"], "prod");
        yield return new CommandeNoeud("join", "pve4", ["10.0.0.1 --link0 10.0.0.4"], DelaiSecondes: 3600, Entree: new ContenuEnvoye(11, "text/plain; charset=utf-8", 12));
        yield return new LectureCarte(NatureLectureCarte.IpmiJournal, "10.0.1.1:623", Nombre: 50);
        yield return new LectureCarte(NatureLectureCarte.Redfish, "https://10.0.1.2", "/redfish/v1/Systems/1");
        yield return new ProvisionnerZone([new SouhaitIdentite("Entra", "oid-1", "jules@example.com", "operateur", true, "entra:oid-1")], 90, 3600);
    }

    [Test]
    public void Ecrire_WhenNodeCommandHasNoInput_ShouldWriteTheSameJsonAsBefore()
    {
        string json = Encoding.UTF8.GetString(SerialisationContrat.Ecrire(Fabrique.Ordre(Fabrique.T0, corps: new CommandeNoeud("check", "pve1", []))));

        Assert.That(json, Does.Not.Contain("entree"));
    }

    [Test]
    public void Ecrire_WhenNodeCommandHasInput_ShouldAnnounceOnlyItsChannel()
    {
        var corps = new CommandeNoeud("join", "pve4", ["10.0.0.1"], Entree: new ContenuEnvoye(3, "text/plain; charset=utf-8", 8));

        string json = Encoding.UTF8.GetString(SerialisationContrat.Ecrire(Fabrique.Ordre(Fabrique.T0, corps: corps)));

        Assert.That(json, Does.Contain("\"entree\":{\"canal\":3"));
    }

    [TestCaseSource(nameof(Corps))]
    public void LireOrdre_WhenWrittenThenRead_ShouldKeepEveryBodyType(CorpsOrdre corps)
    {
        Ordre ordre = Fabrique.Ordre(Fabrique.T0, corps: corps);

        Ordre? relu = SerialisationContrat.LireOrdre(SerialisationContrat.Ecrire(ordre));

        Assert.That(relu, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(relu!.Corps.GetType(), Is.EqualTo(corps.GetType()));
            Assert.That(SerialisationContrat.Ecrire(relu), Is.EqualTo(SerialisationContrat.Ecrire(ordre)));
        });
    }

    // The portal's client travels in the signed order; absent from the JSON otherwise (nothing changes for another order).
    [Test]
    public void LireOrdre_WhenThePortalNamesItsClient_ShouldKeepTheClientAndOmitItOtherwise()
    {
        var emetteur = new Emetteur("system:portail", "portail alpha/jean", NatureEmetteur.Systeme, null, null, "alpha");
        Ordre ordre = Fabrique.Ordre(Fabrique.T0, corps: new Geste("vm.demarrer", [new ChampFormulaire("vmid", "101")])) with { Emetteur = emetteur };

        Ordre? relu = SerialisationContrat.LireOrdre(SerialisationContrat.Ecrire(ordre));
        string sans = Encoding.UTF8.GetString(SerialisationContrat.Ecrire(Fabrique.Ordre(Fabrique.T0)));

        Assert.Multiple(() =>
        {
            Assert.That(relu?.Emetteur.Client, Is.EqualTo("alpha"));
            Assert.That(sans, Does.Not.Contain("\"client\""));
        });
    }

    // A connector from before this field reads strictly: the "client" field is unknown to it, it refuses the order (never a fallback to another account).
    [Test]
    public void LireOrdre_WhenAnOlderReaderMeetsTheClientField_ShouldRefuseTheWholeOrder()
    {
        string json = Encoding.UTF8.GetString(SerialisationContrat.Ecrire(Fabrique.Ordre(Fabrique.T0)));

        Assert.That(SerialisationContrat.LireOrdre(Encoding.UTF8.GetBytes(json.Replace("\"nature\":\"Personne\"", "\"nature\":\"Personne\",\"clientX\":\"a\"",
            StringComparison.Ordinal))), Is.Null);
    }

    [Test]
    public void LireOrdre_WhenAClientAccountIsWished_ShouldKeepItsPool()
    {
        var corps = new ProvisionnerZone([new SouhaitIdentite("Client", "client:alpha", "alpha", null, true, null, "alpha-pool")], 90);

        var relu = SerialisationContrat.LireOrdre(SerialisationContrat.Ecrire(Fabrique.Ordre(Fabrique.T0, corps: corps)));

        Assert.That(((ProvisionnerZone)relu!.Corps).Souhaits.Single().Pool, Is.EqualTo("alpha-pool"));
    }

    [Test]
    public void Ecrire_WhenOrder_ShouldUseContractFieldNames()
    {
        string json = Encoding.UTF8.GetString(SerialisationContrat.Ecrire(Fabrique.Ordre(Fabrique.T0)));

        Assert.That(json, Does.StartWith("""{"v":1,"id":"""));
        Assert.That(json, Does.Contain(""","connecteur":"cn-prod-1","datacenter":"dc-prod","emetteur":{"oid":"oid-1","""));
        Assert.That(json, Does.Contain("\"nature\":\"Personne\""));
        Assert.That(json, Does.Contain("\"corps\":{\"type\":\"ecriture\",\"cible\":\"Pve\",\"methode\":\"POST\","));
    }

    [Test]
    public void LireOrdre_WhenFieldIsUnknown_ShouldReturnNull()
    {
        string json = Encoding.UTF8.GetString(SerialisationContrat.Ecrire(Fabrique.Ordre(Fabrique.T0)));

        Assert.That(SerialisationContrat.LireOrdre(Encoding.UTF8.GetBytes(json.Replace("{\"v\":1,", "{\"v\":1,\"x\":0,", StringComparison.Ordinal))),
            Is.Null);
    }

    [Test]
    public void LireOrdre_WhenRequiredFieldIsMissing_ShouldReturnNull()
    {
        Assert.That(SerialisationContrat.LireOrdre("""{"v":1,"id":"00000000000000000000000000000000"}"""u8), Is.Null);
    }

    [Test]
    public void LireOrdre_WhenNonNullableFieldIsNull_ShouldReturnNull()
    {
        string json = Encoding.UTF8.GetString(SerialisationContrat.Ecrire(Fabrique.Ordre(Fabrique.T0)));

        Assert.That(SerialisationContrat.LireOrdre(Encoding.UTF8.GetBytes(
            json.Replace("\"connecteur\":\"cn-prod-1\"", "\"connecteur\":null", StringComparison.Ordinal))), Is.Null);
    }

    [Test]
    public void LireOrdre_WhenBodyTypeIsUnknown_ShouldReturnNull()
    {
        string json = Encoding.UTF8.GetString(SerialisationContrat.Ecrire(Fabrique.Ordre(Fabrique.T0)));

        Assert.That(SerialisationContrat.LireOrdre(Encoding.UTF8.GetBytes(
            json.Replace("\"type\":\"ecriture\"", "\"type\":\"shell\"", StringComparison.Ordinal))), Is.Null);
    }

    [Test]
    public void LireResultat_WhenWrittenThenRead_ShouldKeepRawProxmoxData()
    {
        using JsonDocument data = JsonDocument.Parse("""[{"vmid":100,"status":"running"}]""");
        Resultat resultat = new("0123456789abcdef0123456789abcdef", StatutResultat.Ok, null, null, null, data.RootElement.Clone(),
            "UPID:pve1:1", 12);

        Resultat? relu = SerialisationContrat.LireResultat(SerialisationContrat.Ecrire(resultat));

        Assert.That(relu, Is.Not.Null);
        Assert.That(relu!.Donnees!.Value.GetRawText(), Is.EqualTo("""[{"vmid":100,"status":"running"}]"""));
    }

    [Test]
    public void LireBonjour_WhenWrittenThenRead_ShouldKeepVersions()
    {
        Bonjour bonjour = new("cn-prod-1", [1, 2], "1.0.0", "SHA256:AA", null);

        Assert.That(SerialisationContrat.LireBonjour(SerialisationContrat.Ecrire(bonjour))!.Versions, Is.EqualTo(new[] { 1, 2 }));
    }

    [Test]
    public void LireEnveloppe_WhenWrittenThenRead_ShouldUseContractFieldNames()
    {
        EnveloppeSignee enveloppe = new(1, "k1", "YWJj", "c2ln");
        byte[] octets = SerialisationContrat.Ecrire(enveloppe);

        Assert.Multiple(() =>
        {
            Assert.That(Encoding.UTF8.GetString(octets), Is.EqualTo("""{"v":1,"kid":"k1","charge":"YWJj","sig":"c2ln"}"""));
            Assert.That(SerialisationContrat.LireEnveloppe(octets), Is.EqualTo(enveloppe));
        });
    }

    [Test]
    public void ToString_WhenFormContainsASecret_ShouldNeverShowTheValue()
    {
        ChampFormulaire champ = new("cipassword", "S3cret!");
        using System.Security.Cryptography.ECDsa cle = Fabrique.NouvelleCle();
        EnveloppeSignee enveloppe = new SignataireOrdres("k1", cle).Signer(
            Fabrique.Ordre(Fabrique.T0, corps: new Ecriture(CibleEcriture.Pve, "PUT", "/nodes/pve1/qemu/100/config", [champ], null)));

        Assert.Multiple(() =>
        {
            Assert.That(champ.ToString(), Does.Not.Contain("S3cret!"));
            Assert.That(enveloppe.ToString(), Does.Not.Contain(enveloppe.Charge));
        });
    }
}
