using System.Text.Json.Nodes;
using Entities.Models;
using Microsoft.Extensions.Configuration;
using Wilco.Connecteur.Host;

namespace Wilco.Api.Tests.Tunnel;

/// <summary>Datacenters served by the connector of a VM, added by command (secret on input, never on screen).</summary>
[TestFixture]
public sealed class DatacentersHoteTests
{
    private const string Empreinte = "AB:CD:EF:01:23:45:67:89:AB:CD:EF:01:23:45:67:89:AB:CD:EF:01:23:45:67:89:AB:CD:EF:01:23:45:67:89";

    private static readonly string[] _Labo =
        ["pve-demo", "--nom", "Labo", "--url", "https://192.0.2.11:8006/", "--jeton-id", "wilco@pve!connecteur", "--empreinte", Empreinte, "--protection", "test"];

    [TestCase("--url", "http://192.0.2.11:8006")]
    [TestCase("--url", "https://192.0.2.11:8006/api2/json")]
    [TestCase("--jeton-id", "wilco@pve")]
    [TestCase("--empreinte", "pas-une-empreinte")]
    [TestCase("--protection", "parfois")]
    [TestCase("--inconnue", "x")]
    [TestCase("--ac", "../pve-root-ca.pem")]
    public void LireAjout_WhenAnArgumentIsWrong_ShouldRefuseWithAReason(string option, string valeur)
    {
        var (ajout, erreur) = DatacentersHote.LireAjout([.. _Labo, option, valeur]);

        Assert.Multiple(() =>
        {
            Assert.That(ajout, Is.Null);
            Assert.That(erreur, Is.Not.Empty);
        });
    }

    [Test]
    public void Ajouter_WhenConfigurationIsReadBack_ShouldGiveTheDatacenterToTheHostAndKeepTheEnrolment()
    {
        var (ajout, _) = DatacentersHote.LireAjout(_Labo);
        var racine = new JsonObject { ["Connecteur"] = new JsonObject { ["Id"] = "labo-vm", ["Coeur"] = "wss://198.51.100.2:7425/tunnel" } };

        var deux = DatacentersHote.Ajouter(DatacentersHote.Ajouter(racine, ajout!, "/etc/wilco-connecteur/secrets/pve-demo.secret"), ajout!, "/s");
        using var flux = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(deux.ToJsonString()));
        var options = new ConfigurationBuilder().AddJsonStream(flux).Build().GetSection("Connecteur").Get<OptionsHote>()!;

        Assert.Multiple(() =>
        {
            Assert.That(options.Id, Is.EqualTo("labo-vm"));
            Assert.That(options.Coeur, Is.EqualTo("wss://198.51.100.2:7425/tunnel"));
            Assert.That(options.Datacenters, Has.Count.EqualTo(1), "même identifiant : remplacé, pas doublé");
            Assert.That(options.Datacenters[0].Url, Is.EqualTo("https://192.0.2.11:8006"));
            Assert.That(options.Datacenters[0].JetonId, Is.EqualTo("wilco@pve!connecteur"));
            Assert.That(options.Datacenters[0].Empreinte, Is.EqualTo(Empreinte));
            Assert.That(options.Datacenters[0].Protection, Is.EqualTo(DatacenterProtection.Test));
            Assert.That(options.Datacenters[0].FichierSecret, Is.EqualTo("/s"));
            Assert.That(racine["Connecteur"]!["Datacenters"], Is.Null, "configuration d'origine non modifiée");
        });
    }

    [Test]
    public void Ajouter_WhenTheDatacenterIsAlreadyServed_ShouldKeepItsNodesItsSshKeyAndItsKind()
    {
        var (ajout, _) = DatacentersHote.LireAjout(_Labo);
        var racine = JsonNode.Parse("""
            {"Connecteur":{"Datacenters":[{"Id":"pve-demo","Nom":"Ancien","Nature":"Pbs","fichierCleSsh":"/etc/ssh.pem",
             "Noeuds":[{"Nom":"pve1","Adresse":"192.0.2.11","EmpreinteSsh":"SHA256:a"}]}]}}
            """)!.AsObject();

        var suite = DatacentersHote.Ajouter(racine, ajout!, "/s");
        using var flux = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(suite.ToJsonString()));
        var datacenter = new ConfigurationBuilder().AddJsonStream(flux).Build().GetSection("Connecteur").Get<OptionsHote>()!.Datacenters.Single();

        Assert.Multiple(() =>
        {
            Assert.That(datacenter.Nom, Is.EqualTo("Labo"));
            Assert.That(datacenter.Nature, Is.EqualTo(EndpointKind.Pbs));
            Assert.That(datacenter.FichierCleSsh, Is.EqualTo("/etc/ssh.pem"));
            Assert.That(datacenter.Noeuds.Select(n => (n.Nom, n.EmpreinteSsh)), Is.EqualTo(new[] { ("pve1", "SHA256:a") }));
        });
    }

    [Test]
    public void Executer_WhenAddedThenRemoved_ShouldWriteTheSecretOnlyToItsFileThenEraseIt()
    {
        var dossier = Directory.CreateTempSubdirectory("wilco-dc-").FullName;
        try
        {
            var sortie = new StringWriter();
            var ajout = DatacentersHote.Executer(["ajouter", .. _Labo, "--dossier", dossier], new StringReader(" SECRET-DU-JETON \n"), sortie, TextWriter.Null);
            var fichier = DatacentersHote.FichierSecret(dossier, "pve-demo");
            var json = ReadSource(Path.Combine(dossier, "connecteur.json"));
            var secret = File.ReadAllText(fichier);
            var mode = OperatingSystem.IsWindows() ? UnixFileMode.UserRead : File.GetUnixFileMode(fichier);

            var retrait = DatacentersHote.Executer(["retirer", "pve-demo", "--dossier", dossier], TextReader.Null, sortie, TextWriter.Null);

            Assert.Multiple(() =>
            {
                Assert.That((ajout, retrait), Is.EqualTo((0, 0)));
                Assert.That(secret, Is.EqualTo("SECRET-DU-JETON"));
                Assert.That(mode, Is.EqualTo(UnixFileMode.UserRead));
                Assert.That(json, Does.Not.Contain("SECRET"));
                Assert.That(sortie.ToString(), Does.Not.Contain("SECRET"));
                Assert.That(File.Exists(fichier), Is.False);
                Assert.That(ReadSource(Path.Combine(dossier, "connecteur.json")), Does.Not.Contain("pve-demo"));
            });
        }
        finally
        {
            Directory.Delete(dossier, true);
        }
    }

    [Test]
    public void Executer_WhenTheClusterCaIsGiven_ShouldPinItForTheConnectionAndRefuseAFileThatIsNotACa()
    {
        var dossier = Directory.CreateTempSubdirectory("wilco-dc-").FullName;
        try
        {
            using var cle = System.Security.Cryptography.ECDsa.Create();
            var demande = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=Proxmox Virtual Environment", cle,
                System.Security.Cryptography.HashAlgorithmName.SHA256);
            demande.CertificateExtensions.Add(new System.Security.Cryptography.X509Certificates.X509BasicConstraintsExtension(true, false, 0, true));
            using var ac = demande.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
            File.WriteAllText(Path.Combine(dossier, "ac-labo.pem"), ac.ExportCertificatePem());
            File.WriteAllText(Path.Combine(dossier, "faux.pem"), "pas une AC");

            var refus = DatacentersHote.Executer(["ajouter", .. _Labo, "--ac", "faux.pem", "--dossier", dossier], new StringReader("SECRET\n"), TextWriter.Null,
                TextWriter.Null);
            var refusSansFichier = File.Exists(Path.Combine(dossier, "connecteur.json"));
            var code = DatacentersHote.Executer(["ajouter", .. _Labo, "--ac", "ac-labo.pem", "--dossier", dossier], new StringReader("SECRET\n"), TextWriter.Null,
                TextWriter.Null);
            using var flux = File.OpenRead(Path.Combine(dossier, "connecteur.json"));
            var options = new ConfigurationBuilder().AddJsonStream(flux).Build().GetSection("Connecteur").Get<OptionsHote>()!;
            var datacenter = options.Datacenters[0];
            var connexion = datacenter.Connexion("SECRET", File.ReadAllText(datacenter.FichierAc!));

            Assert.Multiple(() =>
            {
                Assert.That((refus, refusSansFichier, code), Is.EqualTo((2, false, 0)));
                Assert.That(datacenter.FichierAc, Is.EqualTo(Path.Combine(dossier, "ac-labo.pem")));
                Assert.That(connexion.TlsCaCertificate, Does.Contain("BEGIN CERTIFICATE"));
            });
        }
        finally
        {
            Directory.Delete(dossier, true);
        }
    }

    [Test]
    public void Executer_WhenNoSecretOnInput_ShouldWriteNothing()
    {
        var dossier = Directory.CreateTempSubdirectory("wilco-dc-").FullName;
        try
        {
            var code = DatacentersHote.Executer(["ajouter", .. _Labo, "--dossier", dossier], new StringReader("\n"), TextWriter.Null, TextWriter.Null);

            Assert.Multiple(() =>
            {
                Assert.That(code, Is.EqualTo(2));
                Assert.That(Directory.EnumerateFileSystemEntries(dossier), Is.Empty);
            });
        }
        finally
        {
            Directory.Delete(dossier, true);
        }
    }
}
