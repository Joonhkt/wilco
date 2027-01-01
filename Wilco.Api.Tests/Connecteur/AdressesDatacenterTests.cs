using System.Net;
using System.Security.Cryptography;
using Entities.Models;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;
using Wilco.Connecteur.Coffre;
using Wilco.Connecteur.Proxmox;
using Wilco.Connecteur.Zone;
using Wilco.Contrats;

namespace Wilco.Api.Tests.Connecteur;

/// <summary>What was learned or created at the address of a datacenter never serves for another address: tokens of the people, creation token, members.</summary>
[TestFixture]
public sealed class AdressesDatacenterTests
{
    private const string Dc = "dc1";
    private const string Ancienne = "https://10.0.0.1:8006";
    private const string Nouvelle = "https://10.9.0.1:8006";
    private const string Alice = "alice@example.net@wilco";
    private static readonly DateTimeOffset _Debut = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly List<(string Hote, string Jeton)> _Envois = [];
    private ECDsa _Cle = null!;
    private TrousseauCles _Trousseau = null!;
    private CoffreMemoire _Coffre = null!;
    private ConnecteurLocal _Connecteur = null!;
    private ArmementCoeur _Armement = null!;

    private static DatacenterRecord Fiche(string adresse, int minute, params string[] secours) => TestData.Datacenter(Dc, DatacenterProtection.Test) with
    {
        ApiUrl = adresse, FallbackUrls = secours, UpdatedAt = _Debut.AddMinutes(minute), TlsCaCertificate = "ca"
    };

    [SetUp]
    public void SetUp()
    {
        _Envois.Clear();
        _Cle = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        _Trousseau = new TrousseauCles();
        _Trousseau.Ajouter("k", _Cle.ExportSubjectPublicKeyInfo());
        _Coffre = new CoffreMemoire();
        var reglages = Substitute.For<ISettingsService>();
        reglages.GetInteger(SecuritySettings.ArmingMinutes).Returns(30);
        reglages.GetInteger(ProxmoxSettings.CallTimeoutSeconds).Returns(20);
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAsync(Dc, Arg.Any<CancellationToken>()).Returns(Fiche(Ancienne, 0));
        _Armement = new ArmementCoeur(new ArmingService(TimeProvider.System, reglages), Substitute.For<ITokenArmingGrants>(), datacenters,
            Substitute.For<IPbsServerRepository>(), null);
        var handlers = Substitute.For<IProxmoxHttpHandlerFactory>();
        handlers.Create(Arg.Any<ProxmoxConnection>(), Arg.Any<CertificateCapture?>()).Returns(_ => new Proxmox(_Envois));
        _Connecteur = new ConnecteurLocal("local", _Trousseau, handlers, _Armement, reglages, TimeProvider.System, NullLogger.Instance, coffre: _Coffre);
    }

    [TearDown]
    public void TearDown()
    {
        _Connecteur.Dispose();
        _Trousseau.Dispose();
        _Cle.Dispose();
    }

    private void Prete()
    {
        _Coffre.Ecrire(CleSecret.DuProvisionnement(Dc), "provision");
        _Coffre.Ecrire(CleSecret.DuLien(Dc, "oid-alice"), Alice);
        _Coffre.Ecrire(CleSecret.DeLaPersonne(Dc, Alice, "wilco"), "secret-alice");
    }

    private async Task<Resultat> EcrireAsync()
    {
        var fiche = Fiche(Ancienne, 0);
        using var portee = _Armement.Ouvrir(new AppUser("oid-alice", "alice@example.net", [], null, null), fiche);
        var maintenant = TimeProvider.System.GetUtcNow();
        var ordre = new Ordre(VersionsContrat.Courante, NumeroOrdre.Nouveau(), maintenant, maintenant.AddSeconds(30), "local", Dc,
            new Emetteur("oid-alice", "alice@example.net", NatureEmetteur.Personne, null, null), portee.Id,
            new Ecriture(CibleEcriture.Pve, "POST", "nodes/n1/qemu/100/status/start", [], 20));
        return await _Connecteur.ExecuterAsync(new SignataireOrdres("k", _Cle).Signer(ordre), null, CancellationToken.None);
    }

    private Task LireMembresAsync(DatacenterRecord fiche) =>
        _Connecteur.Ouvrir(ProxmoxConnection.From(fiche)).Lecture.SendAsync(HttpMethod.Get, "cluster/status", null, null, TimeSpan.FromSeconds(5), CancellationToken.None);

    private IEnumerable<string> Portes(DatacenterRecord fiche) => _Connecteur.Entrees(ProxmoxConnection.From(fiche)).Select(e => e.Url);

    [Test]
    public async Task ExecuterAsync_WhenTheAddressOfTheDatacenterChanged_ShouldForgetTheTokensOfThePeopleAndRefuse()
    {
        Prete();
        _Connecteur.Ouvrir(ProxmoxConnection.From(Fiche(Ancienne, 0)));
        var avant = await EcrireAsync();

        _Connecteur.Ouvrir(ProxmoxConnection.From(Fiche(Nouvelle, 1)));
        var apres = await EcrireAsync();

        Assert.Multiple(() =>
        {
            Assert.That(avant.Statut, Is.EqualTo(StatutResultat.Ok), avant.Code);
            Assert.That(apres.Code, Is.EqualTo(CodesVeto.IdentiteAbsente), "jamais le jeton du datacenter à la place de celui de la personne");
            Assert.That(_Envois.Where(e => e.Hote == "10.9.0.1"), Is.Empty);
            Assert.That(_Coffre.Lire(CleSecret.DuProvisionnement(Dc)), Is.Null);
            Assert.That(_Coffre.Lire(CleSecret.DeLaPersonne(Dc, Alice, "wilco")), Is.Null);
        });
    }

    [Test]
    public async Task ExecuterAsync_WhenAnAddressIsOnlyMovedOrRemoved_ShouldKeepTheTokensOfThePeople()
    {
        Prete();
        _Connecteur.Ouvrir(ProxmoxConnection.From(Fiche(Ancienne, 0, "https://10.0.0.2:8006")));

        _Connecteur.Ouvrir(ProxmoxConnection.From(Fiche("https://10.0.0.2:8006", 1)));
        var apres = await EcrireAsync();

        Assert.Multiple(() =>
        {
            Assert.That(apres.Statut, Is.EqualTo(StatutResultat.Ok), apres.Code);
            Assert.That(_Envois.Single(), Is.EqualTo(("10.0.0.2", $"PVEAPIToken={Alice}!wilco=secret-alice")));
        });
    }

    /// <summary>The Rust core notes erased identities under a name of its own: they are missing, not off, or the writes would leave with the shared token.</summary>
    [Test]
    public void IdentitesActives_WhenTheOtherCoreErasedThem_ShouldStayActiveUntilANewCreationToken()
    {
        var note = CleSecret.DuTexte($"IdentitesActives/{Dc}");
        Assert.That(note?.Texte, Is.EqualTo($"IdentitesActives/{Dc}"));
        _Coffre.Ecrire(note!.Value, "1");

        Assert.That(AdressesJetons.IdentitesActives(_Coffre, Dc) && AdressesJetons.IdentitesEffacees(_Coffre, Dc), Is.True);

        AdressesJetons.Ranger(_Coffre, CleSecret.DuProvisionnement(Dc), "creation", [Ancienne]);
        Assert.That(AdressesJetons.IdentitesEffacees(_Coffre, Dc), Is.False);
    }

    // A pass that began before the change creates tokens at the former address: they are not kept for the new one.
    [Test]
    public void Ranger_WhenTheAddressChangedMeanwhile_ShouldNotKeepTheToken()
    {
        AdressesJetons.Changer(_Coffre, Dc, [Ancienne], [Nouvelle], 1, marquer: true);

        Assert.That(AdressesJetons.Ranger(_Coffre, CleSecret.DuProvisionnement(Dc), "provision", [Ancienne]), Is.False);
        Assert.That(() => new CoffreLie(_Coffre, [Ancienne]).Ecrire(CleSecret.DeLaPersonne(Dc, Alice, "wilco"), "x"), Throws.InvalidOperationException);
        Assert.That(_Coffre.Lire(CleSecret.DeLaPersonne(Dc, Alice, "wilco")), Is.Null);
        Assert.That(AdressesJetons.Ranger(_Coffre, CleSecret.DuProvisionnement(Dc), "provision", [Nouvelle]), Is.True);
    }

    [Test]
    public void OuvrirProvisionnement_WhenTheAddressChangedSinceTheRecordWasRead_ShouldNotSendTheTokenToTheNewOne()
    {
        _Connecteur.Ouvrir(ProxmoxConnection.From(Fiche(Nouvelle, 1)));

        Assert.That(() => _Connecteur.OuvrirProvisionnement(ProxmoxConnection.From(Fiche(Ancienne, 0)), ("wilco-provision@pve!provision", "provision"),
            TimeSpan.FromSeconds(5)).ListGroupsAsync(CancellationToken.None), Throws.InvalidOperationException);
        Assert.That(_Envois, Is.Empty);
    }

    [Test]
    public async Task Ouvrir_WhenTheAddressOfTheDatacenterChanged_ShouldForgetTheMembersLearned()
    {
        await LireMembresAsync(Fiche(Ancienne, 0));
        var avant = Portes(Fiche(Ancienne, 0)).ToList();

        _Connecteur.Ouvrir(ProxmoxConnection.From(Fiche(Nouvelle, 1)));

        Assert.Multiple(() =>
        {
            Assert.That(avant, Is.EqualTo(new[] { Ancienne, "https://10.0.0.2:8006" }));
            Assert.That(Portes(Fiche(Nouvelle, 1)), Is.EqualTo(new[] { Nouvelle }));
        });
    }

    private sealed class Proxmox(List<(string Hote, string Jeton)> envois) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (envois)
                envois.Add((request.RequestUri!.Host, request.Headers.GetValues("Authorization").Single()));
            var corps = request.RequestUri.AbsolutePath.EndsWith("cluster/status", StringComparison.Ordinal)
                ? """{"data":[{"type":"cluster","name":"lab"},{"type":"node","name":"pve1","ip":"10.0.0.1"},{"type":"node","name":"pve2","ip":"10.0.0.2"}]}"""
                : """{"data":"UPID:n1:00000001:00000001:00000001:qmstart:100:x:"}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(corps), RequestMessage = request });
        }
    }

    internal sealed class CoffreMemoire : ICoffreSecrets
    {
        private readonly Dictionary<string, (CleSecret Cle, string Valeur)> _Secrets = new(StringComparer.Ordinal);

        public string? Lire(CleSecret cle) => _Secrets.TryGetValue(cle.Texte, out var secret) ? secret.Valeur : null;

        public void Ecrire(CleSecret cle, string valeur) => _Secrets[cle.Texte] = (cle, valeur);

        public bool Effacer(CleSecret cle) => _Secrets.Remove(cle.Texte);

        public IReadOnlyList<CleSecret> DuPoint(string pointAcces) => [.. _Secrets.Values.Select(s => s.Cle).Where(c => c.PointAcces == pointAcces)];
    }
}
