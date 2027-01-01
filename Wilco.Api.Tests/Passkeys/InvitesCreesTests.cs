using System.Net;
using System.Security.Cryptography;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;
using Wilco.Connecteur.Proxmox;
using Wilco.Connecteur.Ssh;
using Wilco.Connecteur.Zone;
using Wilco.Connecteur.Zone.Passkeys;
using Wilco.Contrats;

namespace Wilco.Api.Tests.Passkeys;

/// <summary>An action that creates a guest goes on with this one only, once its task has succeeded: whole path of the connector, up to Proxmox.</summary>
[TestFixture]
public sealed class InvitesCreesTests
{
    private const string Creer = "POST nodes/pve1/qemu vmid=900";
    private const string Cloner = "POST nodes/pve1/qemu/104/clone newid=900";
    private const string Demarrer = "POST nodes/pve1/qemu/900/status/start";
    private static readonly AppUser _Alice = new("oid-alice", "alice@example.com", [], null, null);

    private readonly DatacenterRecord _Prod = TestData.Datacenter(protection: DatacenterProtection.Production);
    private ECDsa _Cle = null!;
    private TrousseauCles _Trousseau = null!;
    private RegistrePortees _Portees = null!;
    private ArmementCoeur _Armement = null!;
    private ConnecteurLocal _Connecteur = null!;

    /// <summary>End of the tasks, as Proxmox says it; null: still running.</summary>
    private string? _Fin;

    [SetUp]
    public void SetUp()
    {
        _Fin = "OK";
        _Cle = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        _Trousseau = new TrousseauCles();
        _Trousseau.Ajouter("k", _Cle.ExportSubjectPublicKeyInfo());
        _Portees = new RegistrePortees(TimeProvider.System);
        var reglages = Substitute.For<ISettingsService>();
        reglages.GetInteger(ProxmoxSettings.CallTimeoutSeconds).Returns(20);
        reglages.GetBoolean(ZoneSettings.ProductionPasskey).Returns(true);
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAsync(_Prod.Id, Arg.Any<CancellationToken>()).Returns(_Prod);
        _Armement = new ArmementCoeur(new ArmingService(TimeProvider.System, reglages), Substitute.For<ITokenArmingGrants>(), datacenters,
            Substitute.For<IPbsServerRepository>(), null, _Portees, reglages);
        var handlers = Substitute.For<IProxmoxHttpHandlerFactory>();
        handlers.Create(Arg.Any<ProxmoxConnection>(), Arg.Any<CertificateCapture?>()).Returns(_ => new Proxmox(() => _Fin));
        _Connecteur = new ConnecteurLocal("local", _Trousseau, handlers, _Armement, reglages, TimeProvider.System, NullLogger.Instance);
        _Connecteur.Ouvrir(ProxmoxConnection.From(_Prod));
    }

    [TearDown]
    public void TearDown()
    {
        _Connecteur.Dispose();
        _Trousseau.Dispose();
        _Cle.Dispose();
    }

    [TestCase("1171", Creer)]
    [TestCase("1172", Cloner)]
    [TestCase("5371", Cloner)]
    public async Task ExecuterAsync_WhenTheOperationCreatedAGuest_ShouldOnlyWriteToThisOne(string geste, string creation)
    {
        Signer(geste);

        var avant = await EnvoyerAsync(geste, 1, Demarrer);
        var creee = await EnvoyerAsync(geste, 1, creation);
        var apres = await EnvoyerAsync(geste, 1, Demarrer);
        var autre = await EnvoyerAsync(geste, 1, "POST nodes/pve1/qemu/105/status/start");
        var autreOperation = await EnvoyerAsync(geste, 2, Demarrer);

        Assert.Multiple(() =>
        {
            Assert.That(avant, Is.EqualTo(CodesVeto.NonArme), "pas encore créée");
            Assert.That(creee, Is.Null);
            Assert.That(apres, Is.Null);
            Assert.That(autre, Is.EqualTo(CodesVeto.NonArme), "une VM qui existait");
            Assert.That(autreOperation, Is.EqualTo(CodesVeto.NonArme), "un autre numéro ne l'a pas créée");
        });
    }

    // Proxmox looks for the number of a clone in the task only: accepted, a creation may still fail on a guest that exists.
    [TestCase(null)]
    [TestCase("unable to create VM 900: config file already exists")]
    [TestCase("interrupted by signal")]
    public async Task ExecuterAsync_WhenTheCreationHasNotSucceeded_ShouldRefuseTheRest(string? fin)
    {
        _Fin = fin;
        Signer("1172");
        Assert.That(await EnvoyerAsync("1172", 1, Cloner), Is.Null);

        Assert.That(await EnvoyerAsync("1172", 1, Demarrer), Is.EqualTo(CodesVeto.NonArme));
    }

    // The restore test deletes the guest it created, once: afterwards the number may be the one of another guest.
    [Test]
    public async Task ExecuterAsync_WhenTheCreatedGuestIsDeleted_ShouldForgetIt()
    {
        const string supprimer = "DELETE nodes/pve1/qemu/900";
        Signer("3132");
        Assert.That(await EnvoyerAsync("3132", 1, supprimer), Is.EqualTo(CodesVeto.NonArme));
        Assert.That(await EnvoyerAsync("3132", 1, Creer), Is.Null);

        Assert.That(await EnvoyerAsync("3132", 1, supprimer), Is.Null);
        Assert.That(await EnvoyerAsync("3132", 1, supprimer), Is.EqualTo(CodesVeto.NonArme));
    }

    // A template made from a copy: the original is not signed, it is never touched.
    [Test]
    public async Task ExecuterAsync_WhenATemplateIsMadeFromACopy_ShouldRefuseTheOriginal()
    {
        Signer("1471");

        Assert.That(await EnvoyerAsync("1471", 1, Cloner), Is.Null);
        Assert.That(await EnvoyerAsync("1471", 1, "POST nodes/pve1/qemu/104/template"), Is.EqualTo(CodesVeto.NonArme));
        Assert.That(await EnvoyerAsync("1471", 1, "POST nodes/pve1/qemu/900/template"), Is.Null);
    }

    // Made in place: the signed VM, stopped once only; a refused order does not take the place of the next one.
    [Test]
    public async Task ExecuterAsync_WhenAnOrderIsSentOnceOnly_ShouldRefuseTheSecond()
    {
        const string arreter = "POST nodes/pve1/qemu/104/status/shutdown";
        Assert.That(await EnvoyerAsync("1471", 1, arreter), Is.EqualTo(CodesVeto.NonArme), "rien de signé");
        Signer("1471", "qemu/104");

        Assert.That(await EnvoyerAsync("1471", 1, "POST nodes/pve1/qemu/105/status/shutdown"), Is.EqualTo(CodesVeto.NonArme), "une autre VM");
        Assert.That(await EnvoyerAsync("1471", 1, arreter), Is.Null);
        Assert.That(await EnvoyerAsync("1471", 1, arreter), Is.EqualTo(CodesVeto.NonArme));
        Assert.That(await EnvoyerAsync("1471", 1, "POST nodes/pve1/qemu/104/template"), Is.Null);
        Assert.That(await EnvoyerAsync("1471", 2, arreter), Is.Null, "une autre opération");
    }

    // The cleanup runs in the guest: this text only, once, in the VM that becomes a template.
    [Test]
    public async Task ExecuterCommandeAsync_WhenATemplateIsCleaned_ShouldRunItsOwnTextOnceInItsVm()
    {
        Signer("1471", "qemu/104");

        Assert.That(await LancerAsync("1471", 1, 104, "id"), Is.EqualTo(CodesVeto.CommandeNonSignee), "un autre texte");
        Assert.That(await LancerAsync("1479", 1, 104, ReadyTemplateRules.CleanCommand), Is.EqualTo(CodesVeto.CommandeNonSignee), "un autre geste");
        Assert.That(await LancerAsync("1471", 1, 105, ReadyTemplateRules.CleanCommand), Is.EqualTo(CodesVeto.NonArme), "une autre VM");
        Assert.That(await LancerAsync("1471", 1, 104, ReadyTemplateRules.CleanCommand), Is.Null);
        Assert.That(await LancerAsync("1471", 1, 104, ReadyTemplateRules.CleanCommand), Is.EqualTo(CodesVeto.NonArme), "une seule fois");
    }

    [Test]
    public async Task ExecuterCommandeAsync_WhenTheTemplateIsACopy_ShouldCleanTheCopyOnly()
    {
        Signer("1471");

        Assert.That(await EnvoyerAsync("1471", 1, Cloner), Is.Null);
        Assert.That(await LancerAsync("1471", 1, 104, ReadyTemplateRules.CleanCommand), Is.EqualTo(CodesVeto.NonArme), "l'original");
        Assert.That(await LancerAsync("1471", 1, 900, ReadyTemplateRules.CleanCommand), Is.Null);
    }

    private void Signer(string geste, params string[] cibles) =>
        _Portees.Enregistrer(new PorteePasskey("local", _Prod.Id, _Alice.Id, [geste], cibles, 5, DateTimeOffset.UtcNow.AddMinutes(30), null));

    /// <summary>Refusal code of an order of the operation, null if it passes.</summary>
    private async Task<string?> EnvoyerAsync(string geste, int numero, string appel)
    {
        var mots = appel.Split(' ');
        var champs = mots.Skip(2).Select(c => c.Split('=')).Select(c => new ChampFormulaire(c[0], c[1])).ToList();
        using var portee = _Armement.Ouvrir(_Alice, _Prod);
        var ordre = Signe(geste, numero, portee.Id, new Ecriture(CibleEcriture.Pve, mots[0], mots[1], champs, 20));
        var resultat = await _Connecteur.ExecuterAsync(ordre, null, CancellationToken.None);
        return resultat.Statut == StatutResultat.Ok ? null : resultat.Code;
    }

    /// <summary>Refusal code of a command run in a VM, null if it leaves (without a key, it goes no further).</summary>
    private async Task<string?> LancerAsync(string geste, int numero, int vmId, string commande)
    {
        using var portee = _Armement.Ouvrir(_Alice, _Prod);
        var ordre = Signe(geste, numero, portee.Id,
            new CommandeNoeud(NodeSshRules.Wire(NodeSshCommand.GuestRun), "pve1", [GuestCommandRules.Argument(GuestType.Qemu, vmId, 30, 1000, commande)!]));
        try
        {
            return (await _Connecteur.ExecuterCommandeAsync(ordre, new SshNodeTarget("127.0.0.1", "SHA256:known"), _ => Task.CompletedTask, CancellationToken.None)).Resultat.Code;
        }
        catch (NodeShellUnreachableException)
        {
            return null;
        }
    }

    private EnveloppeSignee Signe(string geste, int numero, string? portee, CorpsOrdre corps)
    {
        var maintenant = TimeProvider.System.GetUtcNow();
        return new SignataireOrdres("k", _Cle).Signer(new Ordre(VersionsContrat.Courante, NumeroOrdre.Nouveau(), maintenant, maintenant.AddSeconds(30), "local", _Prod.Id,
            new Emetteur(_Alice.Id, _Alice.Email, NatureEmetteur.Personne, null, $"{geste}1.26A-{numero}"), portee, corps));
    }

    /// <summary>Fake Proxmox: a task for every write, and its end.</summary>
    private sealed class Proxmox(Func<string?> fin) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var donnees = request.Method != HttpMethod.Get ? "\"UPID:pve1:00000001:00000001:00000001:qmcreate:900:root@pam:\""
                : fin() is { } texte ? $$"""{"status":"stopped","exitstatus":"{{texte}}"}""" : """{"status":"running"}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($$"""{"data":{{donnees}}}"""), RequestMessage = request });
        }
    }
}
