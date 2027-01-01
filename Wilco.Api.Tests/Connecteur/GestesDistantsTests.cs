using System.Net;
using System.Text.Json;
using Wilco.Connecteur.Bmc;
using Wilco.Connecteur.Host;
using Wilco.Connecteur.Ssh;
using Wilco.Connecteur.Zone;
using Wilco.Contrats;

namespace Wilco.Api.Tests.Connecteur;

/// <summary>
///     Actions through the tunnel: outputs returned to the core (<see cref="SortiesGestes" />), VM targets
///     (<see cref="CiblesHote" />) and contract (Redfish body optional, never displayed). Invariant 10: no secret leaves the connector.
/// </summary>
[TestFixture]
public sealed class GestesDistantsTests
{
    [Test]
    public void LireCommande_WhenRoundTripped_ShouldKeepCodeHostKeyStderrAndLines()
    {
        var donnees = SortiesGestes.Commande(new NodeShellResult(3, "SHA256:abc", "erreur apt"), ["ligne 1", "ligne 2"]);

        var (sortie, lignes) = SortiesGestes.LireCommande(donnees);

        Assert.Multiple(() =>
        {
            Assert.That(sortie, Is.EqualTo(new NodeShellResult(3, "SHA256:abc", "erreur apt")));
            Assert.That(lignes, Is.EqualTo(new[] { "ligne 1", "ligne 2" }));
        });
    }

    [Test]
    public void Commande_WhenOutputExceedsTheBound_ShouldKeepTheLastLinesOnly()
    {
        var longue = new string('x', SortiesGestes.MaxCaracteres / 2);

        var (_, lignes) = SortiesGestes.LireCommande(SortiesGestes.Commande(new NodeShellResult(0, "", ""), ["premiere", longue, longue, "derniere"]));

        Assert.Multiple(() =>
        {
            Assert.That(lignes[^1], Is.EqualTo("derniere"));
            Assert.That(lignes, Does.Not.Contain("premiere"));
            Assert.That(lignes.Sum(l => l.Length), Is.LessThanOrEqualTo(SortiesGestes.MaxCaracteres));
        });
    }

    [Test]
    public void Alleger_WhenLinesNeverEnd_ShouldKeepTheEndAndStillSayItWasCut()
    {
        var lignes = Enumerable.Range(0, 100_000).Select(i => $"ligne {i}").ToList();
        var attendu = SortiesGestes.Commande(new NodeShellResult(0, "", ""), lignes).GetRawText();

        var reste = SortiesGestes.Alleger(lignes);

        Assert.Multiple(() =>
        {
            Assert.That(reste, Is.EqualTo(lignes.Sum(l => (long)l.Length + 1)).And.LessThan(3L * SortiesGestes.MaxCaracteres));
            Assert.That(SortiesGestes.Commande(new NodeShellResult(0, "", ""), lignes).GetRawText(), Is.EqualTo(attendu), "même résultat rendu au cœur");
        });
    }

    [Test]
    public void LireCommande_WhenDataMissing_ShouldThrow() =>
        Assert.Throws<InvalidOperationException>(() => SortiesGestes.LireCommande(null));

    [Test]
    public void LireEnvoi_WhenRoundTripped_ShouldKeepStatusBodyLocationAndCertificate()
    {
        using var corps = JsonDocument.Parse("""{"ok":true}""");
        var envoi = new RedfishEnvoi(HttpStatusCode.Accepted, corps.RootElement.Clone(), new Uri("https://bmc.test/redfish/v1/TaskService/Tasks/1"), "AB:CD");

        var lu = SortiesGestes.LireEnvoi(SortiesGestes.Envoi(envoi));

        Assert.Multiple(() =>
        {
            Assert.That(lu.Status, Is.EqualTo(HttpStatusCode.Accepted));
            Assert.That(lu.Body?.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(lu.Location, Is.EqualTo(envoi.Location));
            Assert.That(lu.Presented, Is.EqualTo("AB:CD"));
        });
    }

    [Test]
    public void Ssh_WhenNodeKnown_ShouldReadTheKeyFromTheVmFile()
    {
        var cibles = Cibles(out var lus);

        var cible = cibles.Ssh("dc1", "pve1");

        Assert.Multiple(() =>
        {
            Assert.That(cible?.Cible.Address, Is.EqualTo("10.0.0.1"));
            Assert.That(cible?.Cle, Is.EqualTo("CLE-PRIVEE"));
            Assert.That(cible?.Cible.ExpectedHostKey, Is.EqualTo("SHA256:hote"));
            Assert.That(cible?.Cible.Input, Is.Null);
            Assert.That(cible?.ToString(), Does.Not.Contain("CLE-PRIVEE"), "la clé ne sort jamais dans un texte");
            Assert.That(lus, Does.Contain("/etc/wilco-connecteur/ssh.pem"));
        });
    }

    [Test]
    public void Ssh_WhenNoFingerprintIsConfigured_ShouldRememberTheFirstKeyAcrossRestartsThenRequireIt()
    {
        var dossier = Directory.CreateTempSubdirectory("wilco-ssh-").FullName;
        try
        {
            CibleSshZone Cible() => new CiblesHote([Datacenter()], _ => "CLE-PRIVEE",
                new ClesHotesFichier(Path.Combine(dossier, "cles-hotes.json"), Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance)).Ssh("dc1", "pve2")!;

            var avant = Cible().Cible;
            var premiere = avant.PremiereCle!("SHA256:premiere");
            var pendant = avant.PremiereCle!("SHA256:autre");
            var apres = Cible().Cible;

            Assert.Multiple(() =>
            {
                Assert.That(avant.ExpectedHostKey, Is.Null);
                Assert.That((premiere, pendant), Is.EqualTo((true, false)), "deux premières connexions à la fois : une seule clé retenue");
                Assert.That(apres.ExpectedHostKey, Is.EqualTo("SHA256:premiere"));
            });
        }
        finally
        {
            Directory.Delete(dossier, true);
        }
    }

    [Test]
    public void Ssh_WhenNodeOrDatacenterUnknown_ShouldReturnNull()
    {
        var cibles = Cibles(out _);

        Assert.Multiple(() =>
        {
            Assert.That(cibles.Ssh("dc1", "pve9"), Is.Null);
            Assert.That(cibles.Ssh("dc2", "pve1"), Is.Null);
        });
    }

    [Test]
    public void Ipmi_WhenCardDesignatedByItsSignedHost_ShouldCarryThePasswordFromTheVmFile()
    {
        var cible = Cibles(out _).Ipmi("dc1", Catalogue.Ipmi("10.0.1.1", 623)[0].Valeur);

        Assert.Multiple(() =>
        {
            Assert.That(cible?.Node, Is.EqualTo("pve1"));
            Assert.That(cible?.Password.Resoudre(null), Is.EqualTo("MDP-IPMI"));
            Assert.That(Cibles(out _).Ipmi("dc1", "10.0.1.9:623"), Is.Null);
        });
    }

    [Test]
    public void Redfish_WhenCardDesignatedByItsRoot_ShouldCarryThePasswordFromTheVmFile()
    {
        var cible = Cibles(out _).Redfish("dc1", "https://10.0.1.2");

        Assert.Multiple(() =>
        {
            Assert.That(cible?.Node, Is.EqualTo("pve2"));
            Assert.That(cible?.Password.Resoudre(null), Is.EqualTo("MDP-REDFISH"));
            Assert.That(Cibles(out _).Redfish("dc1", "https://10.0.1.1"), Is.Null, "une carte IPMI n'est pas une carte Redfish");
        });
    }

    [Test]
    public void Ipmi_WhenPasswordFileMissing_ShouldReturnNull()
    {
        var cibles = new CiblesHote([Datacenter()], _ => null);

        Assert.That(cibles.Ipmi("dc1", "10.0.1.1:623"), Is.Null);
    }

    [Test]
    public void Geste_WhenSerializedWithoutBody_ShouldOmitTheFieldForOlderConnectors()
    {
        var json = System.Text.Encoding.UTF8.GetString(SerialisationContrat.Ecrire(Ordre(new Geste(GestesBmc.IpmiDemarrer, Catalogue.Ipmi("h", 623)))));

        Assert.That(json, Does.Not.Contain("contenu"));
    }

    [Test]
    public void Geste_WhenBodyPresent_ShouldRoundTripAndNeverShowItInToString()
    {
        var geste = new Geste(GestesBmc.RedfishAction, [], """{"Password":"secret"}""");

        var lu = SerialisationContrat.LireOrdre(SerialisationContrat.Ecrire(Ordre(geste)));

        Assert.Multiple(() =>
        {
            Assert.That((lu?.Corps as Geste)?.Contenu, Is.EqualTo(geste.Contenu));
            Assert.That(geste.ToString(), Does.Not.Contain("secret"));
        });
    }

    private static Ordre Ordre(CorpsOrdre corps)
    {
        var maintenant = DateTimeOffset.UtcNow;
        return new Ordre(VersionsContrat.Courante, NumeroOrdre.Nouveau(), maintenant, maintenant.AddSeconds(60), "prod1", "dc1",
            new Emetteur(null, null, NatureEmetteur.Systeme, null, null), null, corps);
    }

    private static CiblesHote Cibles(out List<string> lus)
    {
        var fichiers = new Dictionary<string, string>
        {
            ["/etc/wilco-connecteur/ssh.pem"] = "CLE-PRIVEE", ["/etc/wilco-connecteur/ipmi1"] = "MDP-IPMI", ["/etc/wilco-connecteur/redfish2"] = "MDP-REDFISH"
        };
        var journal = new List<string>();
        lus = journal;
        return new CiblesHote([Datacenter()], chemin =>
        {
            journal.Add(chemin);
            return fichiers.GetValueOrDefault(chemin);
        });
    }

    private static DatacenterHote Datacenter() => new()
    {
        Id = "dc1", FichierCleSsh = "/etc/wilco-connecteur/ssh.pem",
        Noeuds =
        [
            new NoeudHote
            {
                Nom = "pve1", Adresse = "10.0.0.1", EmpreinteSsh = "SHA256:hote",
                Carte = new CarteHote { Nature = "ipmi", Adresse = "10.0.1.1", Utilisateur = "admin", FichierMotDePasse = "/etc/wilco-connecteur/ipmi1" }
            },
            new NoeudHote
            {
                Nom = "pve2", Adresse = "10.0.0.2",
                Carte = new CarteHote { Nature = "redfish", Adresse = "https://10.0.1.2", Utilisateur = "root", FichierMotDePasse = "/etc/wilco-connecteur/redfish2" }
            }
        ]
    };
}
