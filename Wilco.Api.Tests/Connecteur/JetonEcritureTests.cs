using System.Net;
using System.Security.Cryptography;
using Entities.Models;
using Entities.Settings;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;
using Wilco.Connecteur.Coffre;
using Wilco.Connecteur.Identite;
using Wilco.Connecteur.Proxmox;
using Wilco.Connecteur.Zone;
using Wilco.Contrats;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Connecteur;

/// <summary>
///     Every write goes out with the token of the order's person, their <c>!auto</c> for a scheduled action, the assumed
///     account of a system order; never a fallback to the shared token.
/// </summary>
[TestFixture]
public sealed class JetonEcritureTests
{
    private const string Dc = "dc1";
    private const string Alice = "alice@example.net@wilco";

    private static Emetteur Person(string oid = "oid-alice", string? upn = "alice@example.net", NatureEmetteur nature = NatureEmetteur.Personne) =>
        new(oid, upn, nature, null, null);

    private static ChoixJeton Choose(bool active, Emetteur emetteur, Dictionary<string, string>? links = null, params string[] secrets) =>
        JetonEcriture.Choisir(active, emetteur, p => links?.GetValueOrDefault(p), (user, token) => secrets.Contains($"{user}!{token}"));

    [Test]
    public void Choisir_WhenProvisioningIsNotActive_ShouldKeepTheDatacenterToken()
    {
        var choice = Choose(false, Person());

        Assert.That(choice, Is.EqualTo(new ChoixJeton(SourceJeton.Datacenter, null, null)));
    }

    // Token of the person bound to the order's identifier.
    [Test]
    public void Choisir_WhenThePersonIsLinkedAndHasHerToken_ShouldUseHerWilcoToken()
    {
        var choice = Choose(true, Person(), new() { ["oid-alice"] = Alice }, $"{Alice}!wilco", $"{Alice}!auto");

        Assert.That(choice.TokenId, Is.EqualTo($"{Alice}!wilco"));
        Assert.That(choice.Source, Is.EqualTo(SourceJeton.Personne));
    }

    // PO's answer: scheduled or automatic action started by the person = "auto" token.
    [Test]
    public void Choisir_WhenTheOrderIsAutomated_ShouldUseHerAutoToken()
    {
        var choice = Choose(true, Person(nature: NatureEmetteur.Auto), new() { ["oid-alice"] = Alice }, $"{Alice}!wilco", $"{Alice}!auto");

        Assert.That(choice.TokenId, Is.EqualTo($"{Alice}!auto"));
        Assert.That(choice.Source, Is.EqualTo(SourceJeton.Auto));
    }

    // No identity, refusal, never the shared token.
    [TestCase(false)]
    [TestCase(true)]
    public void Choisir_WhenTheIdentityIsNotReady_ShouldRefuseWithoutFallingBackOnTheSharedToken(bool linked)
    {
        var choice = Choose(true, Person(), linked ? new() { ["oid-alice"] = Alice } : null);

        Assert.That(choice.Source, Is.EqualTo(SourceJeton.Refus));
        Assert.That(choice.TokenId, Is.Null);
    }

    // The token follows the person's identifier (vault link), not the UPN the order announces.
    [Test]
    public void Choisir_WhenTheOrderClaimsAnotherUpn_ShouldStillUseTheLinkOfItsPerson()
    {
        var links = new Dictionary<string, string> { ["oid-alice"] = Alice, ["oid-bob"] = "bob@example.net@wilco" };

        var choice = Choose(true, Person(upn: "bob@example.net"), links, $"{Alice}!wilco", "bob@example.net@wilco!wilco");

        Assert.That(choice.TokenId, Is.EqualTo($"{Alice}!wilco"));
    }

    // A system order goes out with its assumed account, never a person's.
    [TestCase("system", "wilco-systeme@wilco")]
    [TestCase("system:labo", "wilco-labo@wilco")]
    [TestCase("system:modeles", "wilco-modeles@wilco")]
    public void Choisir_WhenTheOrderComesFromASystemUser_ShouldUseItsAssumedAccount(string principal, string assumed)
    {
        var links = new Dictionary<string, string> { [principal] = Alice };

        var choice = Choose(true, Person(principal, "planificateur", NatureEmetteur.Systeme), links, $"{assumed}!wilco", $"{Alice}!wilco");
        var missing = Choose(true, Person(principal, "planificateur", NatureEmetteur.Systeme), links, $"{Alice}!wilco");

        Assert.Multiple(() =>
        {
            Assert.That(choice.TokenId, Is.EqualTo($"{assumed}!wilco"));
            Assert.That(choice.Source, Is.EqualTo(SourceJeton.Assume));
            Assert.That(missing.Source, Is.EqualTo(SourceJeton.Refus));
        });
    }

    [Test]
    public void EmetteurDe_WhenTheUserIsAutomatedOrTechnical_ShouldSetTheNature()
    {
        var person = new AppUser("oid-alice", "alice@example.net", [], null, null);

        Assert.Multiple(() =>
        {
            Assert.That(EmetteurOrdres.EmetteurDe(person).Nature, Is.EqualTo(NatureEmetteur.Personne));
            Assert.That(EmetteurOrdres.EmetteurDe(person with { Automated = true }).Nature, Is.EqualTo(NatureEmetteur.Auto));
            Assert.That(EmetteurOrdres.EmetteurDe(AppUser.System).Nature, Is.EqualTo(NatureEmetteur.Systeme));
            Assert.That(EmetteurOrdres.EmetteurDe(new AppUser("system:labo", "planificateur", [], null, null)).Nature, Is.EqualTo(NatureEmetteur.Systeme));
        });
    }

    // ---------------------------------------------------------------- connector: header sent, refusals, WebSocket

    // The Authorization header of a write is the person's.
    [Test]
    public async Task ExecuterAsync_WhenIdentitiesAreActive_ShouldSendThePersonalTokenHeader()
    {
        using var zone = new Zone();
        zone.Ready("oid-alice", Alice);

        var result = await zone.ExecuteAsync(Person());

        Assert.Multiple(() =>
        {
            Assert.That(result.Statut, Is.EqualTo(StatutResultat.Ok));
            Assert.That(zone.Headers, Is.EqualTo(new[] { $"PVEAPIToken={Alice}!wilco=secret-wilco" }));
            Assert.That(result.Jeton, Is.EqualTo($"Personne {Alice}!wilco"));
        });
    }

    // Missing identity: refused, nothing goes out, no fallback.
    [Test]
    public async Task ExecuterAsync_WhenTheIdentityIsMissing_ShouldRefuseAndSendNothing()
    {
        using var zone = new Zone();
        zone.Ready("oid-alice", Alice);

        var result = await zone.ExecuteAsync(Person("oid-bob", "bob@example.net"));

        Assert.Multiple(() =>
        {
            Assert.That(result.Statut, Is.EqualTo(StatutResultat.Refuse));
            Assert.That(result.Code, Is.EqualTo(CodesVeto.IdentiteAbsente));
            Assert.That(zone.Headers, Is.Empty);
        });
    }

    [Test]
    public async Task ExecuterAsync_WhenProvisioningIsNotActive_ShouldKeepTheDatacenterTokenAndSayIt()
    {
        using var zone = new Zone();

        var result = await zone.ExecuteAsync(Person());

        Assert.Multiple(() =>
        {
            Assert.That(zone.Headers, Is.EqualTo(new[] { "PVEAPIToken=manager@pve!test=secret" }));
            Assert.That(result.Jeton, Is.EqualTo("Datacenter"));
        });
    }

    // An action from the VM catalog, identities off (default): datacenter token, as before.
    [Test]
    public async Task Geste_WhenIdentitiesOff_ShouldUseDatacenterToken()
    {
        using var zone = new Zone();

        var result = await zone.ExecuteGestureAsync(Person());

        Assert.Multiple(() =>
        {
            Assert.That(result.Statut, Is.EqualTo(StatutResultat.Ok));
            Assert.That(zone.Headers, Is.EqualTo(new[] { "PVEAPIToken=manager@pve!test=secret" }));
            Assert.That(result.Jeton, Is.EqualTo("Datacenter"));
        });
    }

    // Identities active, a VM action goes out with the person's token, never the shared token.
    [Test]
    public async Task Geste_WhenIdentitiesOn_ShouldUseThePersonalToken()
    {
        using var zone = new Zone();
        zone.Ready("oid-alice", Alice);

        var result = await zone.ExecuteGestureAsync(Person());

        Assert.That(zone.Headers, Is.EqualTo(new[] { $"PVEAPIToken={Alice}!wilco=secret-wilco" }));
    }

    // Identities active with no identity ready: refusal, nothing goes out.
    [Test]
    public async Task Geste_WhenIdentitiesOnWithoutIdentity_ShouldRefuseIdentiteAbsente()
    {
        using var zone = new Zone();
        zone.Ready("oid-alice", Alice);

        var result = await zone.ExecuteGestureAsync(Person("oid-bob", "bob@example.net"));

        Assert.Multiple(() =>
        {
            Assert.That(result.Code, Is.EqualTo(CodesVeto.IdentiteAbsente));
            Assert.That(zone.Headers, Is.Empty);
        });
    }

    // The WebSocket that follows vncproxy / termproxy goes out with the same personal token.
    [Test]
    public async Task OuvrirFluxAsync_WhenIdentitiesAreActive_ShouldOpenTheSocketWithThePersonalToken()
    {
        using var zone = new Zone();
        zone.Ready("oid-alice", Alice);
        ProxmoxConnection? used = null;
        zone.Handlers.ConnectWebSocketAsync(Arg.Do<ProxmoxConnection>(c => used = c), Arg.Any<Uri>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<System.Net.WebSockets.WebSocket>(null!));

        var alice = await zone.OpenSocketAsync(Person());
        var bob = await zone.OpenSocketAsync(Person("oid-bob"));

        Assert.Multiple(() =>
        {
            Assert.That(alice.Resultat.Statut, Is.EqualTo(StatutResultat.Ok));
            Assert.That(used?.AuthorizationHeader, Is.EqualTo($"PVEAPIToken={Alice}!wilco=secret-wilco"));
            Assert.That(bob.Resultat.Code, Is.EqualTo(CodesVeto.IdentiteAbsente));
            Assert.That(bob.Socket, Is.Null);
        });
    }

    // Demo and tests: the fake Proxmox recognizes the tokens of the people it created, and only those.
    [Test]
    public async Task FakePve_WhenCalledWithAPersonalToken_ShouldAcceptOnlyAKnownSecret()
    {
        var options = new FakePveOptions();
        await using var pve = FakePveApp.Build(options, configure: builder => builder.WebHost.UseTestServer());
        await pve.StartAsync();
        using var admin = pve.GetTestClient();
        admin.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", $"PVEAPIToken={options.TokenId}={options.TokenSecret}");
        (await admin.PostAsync("/api2/json/access/users", new FormUrlEncodedContent(new Dictionary<string, string>
            { ["userid"] = Alice, ["groups"] = "wilco-operateur-infra", ["comment"] = "oid-alice" }))).EnsureSuccessStatusCode();
        (await admin.PostAsync($"/api2/json/access/users/{Uri.EscapeDataString(Alice)}/token/wilco", new FormUrlEncodedContent(new Dictionary<string, string>
            { ["privsep"] = "0", ["expire"] = "0" }))).EnsureSuccessStatusCode();
        var secret = (pve.Services.GetService(typeof(FakePveState)) as FakePveState)!.IdentityTokenSecret(Alice, "wilco");

        Assert.That(await StatusAsync(pve, $"PVEAPIToken={Alice}!wilco={secret}"), Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await StatusAsync(pve, $"PVEAPIToken={Alice}!wilco=faux"), Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(await StatusAsync(pve, $"PVEAPIToken={Alice}!auto={secret}"), Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    private static async Task<HttpStatusCode> StatusAsync(WebApplication pve, string header)
    {
        using var client = pve.GetTestClient();
        client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", header);
        return (await client.GetAsync("/api2/json/version")).StatusCode;
    }

    /// <summary>Local connector of a test datacenter (armed by default), in-memory vault, sent headers kept.</summary>
    private sealed class Zone : IDisposable
    {
        private readonly ECDsa _Key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        private readonly TrousseauCles _Keyring = new();
        private readonly MemoryCoffre _Coffre = new();
        private readonly ArmementCoeur _Armement;

        public Zone()
        {
            _Keyring.Ajouter("k", _Key.ExportSubjectPublicKeyInfo());
            var settings = Substitute.For<ISettingsService>();
            settings.GetInteger(SecuritySettings.ArmingMinutes).Returns(30);
            settings.GetInteger(ProxmoxSettings.CallTimeoutSeconds).Returns(20);
            var datacenters = Substitute.For<IDatacenterRepository>();
            Datacenter = TestData.Datacenter(Dc, DatacenterProtection.Test);
            datacenters.GetAsync(Dc, Arg.Any<CancellationToken>()).Returns(Datacenter);
            Handlers.Create(Arg.Any<ProxmoxConnection>(), Arg.Any<CertificateCapture?>()).Returns(_ => new Recorder(Headers));
            _Armement = new ArmementCoeur(new ArmingService(TimeProvider.System, settings), Substitute.For<ITokenArmingGrants>(), datacenters,
                Substitute.For<IPbsServerRepository>(), null);
            Connector = new ConnecteurLocal("local", _Keyring, Handlers, _Armement, settings, TimeProvider.System, NullLogger.Instance, null, null, _Coffre);
            Connector.Ouvrir(ProxmoxConnection.From(Datacenter));
        }

        public IProxmoxHttpHandlerFactory Handlers { get; } = Substitute.For<IProxmoxHttpHandlerFactory>();
        public List<string> Headers { get; } = [];
        public ConnecteurLocal Connector { get; }
        public DatacenterRecord Datacenter { get; }

        /// <summary>Provisioning active, person linked, their two tokens in the vault.</summary>
        public void Ready(string principal, string user)
        {
            _Coffre.Ecrire(CleSecret.DuProvisionnement(Dc), "provision");
            _Coffre.Ecrire(CleSecret.DuLien(Dc, principal), user);
            _Coffre.Ecrire(CleSecret.DeLaPersonne(Dc, user, "wilco"), "secret-wilco");
            _Coffre.Ecrire(CleSecret.DeLaPersonne(Dc, user, "auto"), "secret-auto");
        }

        public async Task<Resultat> ExecuteAsync(Emetteur emetteur)
        {
            var user = new AppUser(emetteur.Oid!, emetteur.Upn ?? "", [], null, null);
            using var scope = _Armement.Ouvrir(user, Datacenter);
            var now = TimeProvider.System.GetUtcNow();
            var order = new Ordre(VersionsContrat.Courante, NumeroOrdre.Nouveau(), now, now.AddSeconds(30), "local", Dc, emetteur, scope.Id,
                new Ecriture(CibleEcriture.Pve, "POST", "nodes/n1/qemu/100/status/start", [], 20));
            return await Connector.ExecuterAsync(new SignataireOrdres("k", _Key).Signer(order), null, CancellationToken.None);
        }

        /// <summary>"start" action from the VM catalog on VM 100 of n1.</summary>
        public async Task<Resultat> ExecuteGestureAsync(Emetteur emetteur)
        {
            var user = new AppUser(emetteur.Oid!, emetteur.Upn ?? "", [], null, null);
            using var scope = _Armement.Ouvrir(user, Datacenter);
            var now = TimeProvider.System.GetUtcNow();
            var order = new Ordre(VersionsContrat.Courante, NumeroOrdre.Nouveau(), now, now.AddSeconds(30), "local", Dc, emetteur, scope.Id,
                new Geste(GestesVm.Demarrer, [new(GestesVm.Noeud, "n1"), new(GestesVm.VmId, "100")]));
            return await Connector.ExecuterAsync(new SignataireOrdres("k", _Key).Signer(order), null, CancellationToken.None);
        }

        /// <summary>Console socket through a signed <see cref="OuvrirFlux" /> order.</summary>
        public async Task<FluxOuvert> OpenSocketAsync(Emetteur emetteur)
        {
            var user = new AppUser(emetteur.Oid!, emetteur.Upn ?? "", [], null, null);
            using var scope = _Armement.Ouvrir(user, Datacenter);
            var now = TimeProvider.System.GetUtcNow();
            var order = new Ordre(VersionsContrat.Courante, NumeroOrdre.Nouveau(), now, now.AddSeconds(30), "local", Dc, emetteur, scope.Id,
                new OuvrirFlux(NatureFlux.Vnc, "nodes/n1/qemu/100/vncwebsocket?port=5900&vncticket=x"));
            return await Connector.OuvrirFluxAsync(new SignataireOrdres("k", _Key).Signer(order), CancellationToken.None);
        }

        public void Dispose()
        {
            Connector.Dispose();
            _Keyring.Dispose();
            _Key.Dispose();
        }
    }

    private sealed class Recorder(List<string> headers) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (headers)
                headers.Add(request.Headers.GetValues("Authorization").Single());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"data\":\"UPID:n1:00000001:00000001:00000001:qmstart:100:x:\"}"), RequestMessage = request
            });
        }
    }

    private sealed class MemoryCoffre : ICoffreSecrets
    {
        private readonly Dictionary<string, string> _Values = new(StringComparer.Ordinal);
        public string? Lire(CleSecret cle) => _Values.GetValueOrDefault(cle.Texte);
        public void Ecrire(CleSecret cle, string valeur) => _Values[cle.Texte] = valeur;
        public bool Effacer(CleSecret cle) => _Values.Remove(cle.Texte);
    }
}
