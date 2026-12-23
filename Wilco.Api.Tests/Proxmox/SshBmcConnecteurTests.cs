using Wilco.Connecteur.Coffre;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;
using Wilco.Connecteur.Bmc;
using Wilco.Connecteur.Proxmox;
using Wilco.Connecteur.Ssh;
using Wilco.Connecteur.Zone;
using Wilco.Contrats;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>SSH, IPMI and Redfish through the connector.</summary>
[TestFixture]
public sealed class SshBmcConnecteurTests
{
    private static readonly AppUser _User = new("user:alice", "alice@example.com", [], null, null);
    private static readonly Uri _Root = new("https://bmc.example.test/redfish/v1");

    private IDatacenterRepository _Datacenters = null!;
    private ISettingsService _Settings = null!;
    private ArmingService _Arming = null!;
    private CountingCards _Cards = null!;

    [SetUp]
    public void SetUp()
    {
        _Datacenters = Substitute.For<IDatacenterRepository>();
        _Settings = Substitute.For<ISettingsService>();
        _Settings.GetInteger(SecuritySettings.ArmingMinutes).Returns(30);
        _Settings.GetInteger(MaterielSettings.CallSeconds).Returns(5);
        _Arming = new ArmingService(TimeProvider.System, _Settings);
        _Cards = new CountingCards();
    }

    [TearDown]
    public void TearDown() => _Cards.Dispose();

    // Invariant 13: each named node command goes into the catalog as is.
    [Test]
    public void Commande_WhenGivenEachNamedCommand_ShouldAcceptIt()
    {
        var all = Enum.GetValues<NodeSshCommand>();

        Assert.That(all.Select(c => Catalogue.Commande(new CommandeNoeud(NodeSshRules.Wire(c), "pve-1", []))), Is.EqualTo(all.Cast<NodeSshCommand?>()));
    }

    // Invariant 13: outside the catalog or out of bounds, refused.
    [TestCase("rm", "pve-1", null)]
    [TestCase("check;id", "pve-1", null)]
    [TestCase("check", "../etc", null)]
    [TestCase("pkg-update", "pve-1", "a\nreboot")]
    [TestCase("pkg-update", "pve-1", "a\0")]
    public void Commande_WhenOutsideTheCatalogue_ShouldRefuse(string wire, string node, string? argument) =>
        Assert.That(Catalogue.Commande(new CommandeNoeud(wire, node, argument is null ? [] : [argument])), Is.Null);

    // Invariant 13: an argument that is too long or two arguments are refused.
    [Test]
    public void Commande_WhenArgumentsAreOutOfBounds_ShouldRefuse()
    {
        var wire = NodeSshRules.Wire(NodeSshCommand.PkgUpdate);

        Assert.Multiple(() =>
        {
            Assert.That(Catalogue.Commande(new CommandeNoeud(wire, "pve-1", [new string('a', Catalogue.MaxArgument + 1)])), Is.Null);
            Assert.That(Catalogue.Commande(new CommandeNoeud(wire, "pve-1", ["a", "b"])), Is.Null);
            Assert.That(Catalogue.Commande(new CommandeNoeud(wire, "pve-1", ["a"])), Is.EqualTo(NodeSshCommand.PkgUpdate));
        });
    }

    // Invariant 13: card actions in a closed list, expected arguments only.
    [Test]
    public void GesteBmc_WhenChecked_ShouldAcceptOnlyTheClosedList()
    {
        var ipmi = Catalogue.Ipmi("10.0.0.5", 623);

        Assert.Multiple(() =>
        {
            Assert.That(Catalogue.GesteBmc(new Geste(GestesBmc.IpmiCouper, ipmi)), Is.True);
            Assert.That(Catalogue.GesteBmc(new Geste(GestesBmc.RedfishAction, Catalogue.Redfish(_Root, new Uri(_Root, "/redfish/v1/x"), "{}"))), Is.True);
            Assert.That(Catalogue.GesteBmc(new Geste("bmc.ipmi.raw", ipmi)), Is.False);
            Assert.That(Catalogue.GesteBmc(new Geste(GestesBmc.IpmiCouper, [.. ipmi, new ChampFormulaire("x", "y")])), Is.False);
            Assert.That(Catalogue.GesteBmc(new Geste(GestesBmc.IpmiCouper, [new ChampFormulaire(GestesBmc.Hote, "")])), Is.False);
            Assert.That(Catalogue.GesteBmc(new Geste(GestesBmc.RedfishAction, ipmi)), Is.False);
        });
    }

    // Invariant 1: a Redfish action on an unarmed production is refused by the connector, nothing goes to the card.
    [Test]
    public async Task RedfishAsync_WhenProductionIsNotArmed_ShouldRefuseBeforeAnyRequest()
    {
        using var factory = Factory();
        var datacenter = Known(DatacenterProtection.Production);

        var error = await Assert.ThrowsAsync<ApiException>(async () =>
            await factory.RedfishAsync(datacenter, _User, Card(), new Uri(_Root, "/redfish/v1/Systems/1/Actions/ComputerSystem.Reset"), "{}", CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(error!.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
            Assert.That(_Cards.Requests, Is.Empty);
        });
    }

    // Invariant 1: once armed, the action goes out from the connector (POST, account, path), once.
    [Test]
    public async Task RedfishAsync_WhenAllowed_ShouldSendTheActionFromTheConnector()
    {
        using var factory = Factory();
        var datacenter = Known(DatacenterProtection.Test);

        var reply = await factory.RedfishAsync(datacenter, _User, Card(), new Uri(_Root, "/redfish/v1/Systems/1/Actions/ComputerSystem.Reset"),
            "{\"ResetType\":\"On\"}", CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(reply.Status, Is.EqualTo(HttpStatusCode.NoContent));
            Assert.That(_Cards.Requests, Is.EqualTo(new[] { "POST /redfish/v1/Systems/1/Actions/ComputerSystem.Reset Basic" }));
        });
    }

    // Only the Redfish actions of the closed list go out; a signed POST outside the list (account creation) is refused, nothing goes out.
    [TestCase("/redfish/v1/AccountService/Accounts")]
    [TestCase("/redfish/v1/Managers/1/Actions/Oem/Hpe.ResetToFactoryDefaults")]
    [TestCase("/redfish/v1/Managers/1/NetworkProtocol")]
    public async Task Redfish_WhenActionOutsideList_ShouldRefuseHorsCatalogue(string chemin)
    {
        using var zone = new Zone(this);
        var datacenter = Known(DatacenterProtection.Test);
        var uri = new Uri(_Root, chemin);
        const string json = "{\"UserName\":\"x\"}";
        var geste = new Geste(GestesBmc.RedfishAction, Catalogue.Redfish(_Root, uri, json));

        var (resultat, reponse) = await zone.Connector.ExecuterRedfishAsync(zone.Sign(Zone.Order(datacenter, geste)), Card(), uri, json, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(resultat.Code, Is.EqualTo(CodesVeto.HorsCatalogue));
            Assert.That(reponse, Is.Null);
            Assert.That(_Cards.Requests, Is.Empty);
        });
    }

    [TestCase("/redfish/v1/Systems/1/Actions/ComputerSystem.Reset", true)]
    [TestCase("/redfish/v1/Systems/1/Actions/ComputerSystem.Reset/", true)]
    [TestCase("/redfish/v1/UpdateService/Actions/UpdateService.SimpleUpdate", true)]
    [TestCase("/redfish/v1/Dell/Managers/iDRAC.Embedded.1/DellLCService/Actions/DellLCService.ExportServerScreenShot", true)]
    [TestCase("/redfish/v1/AccountService/Accounts/3", false)]
    [TestCase("/redfish/v1/Systems/1/Actions/ComputerSystem.Reset/x", false)]
    public void IsCatalogueAction_WhenGivenAPath_ShouldFollowTheClosedList(string chemin, bool permise) =>
        Assert.That(NodeHardwareRules.IsCatalogueAction(chemin), Is.EqualTo(permise));

    // Invariant 13: the signed order binds the action to its body; another body is refused, nothing goes out.
    [Test]
    public async Task ExecuterRedfishAsync_WhenTheBodyDiffersFromTheSignedOrder_ShouldRefuse()
    {
        using var zone = new Zone(this);
        var datacenter = Known(DatacenterProtection.Test);
        var uri = new Uri(_Root, "/redfish/v1/Systems/1/Actions/ComputerSystem.Reset");
        var geste = new Geste(GestesBmc.RedfishAction, Catalogue.Redfish(_Root, uri, "{\"ResetType\":\"On\"}"));

        var (resultat, reponse) = await zone.Connector.ExecuterRedfishAsync(zone.Sign(Zone.Order(datacenter, geste)), Card(), uri,
            "{\"ResetType\":\"ForceOff\"}", CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(resultat.Code, Is.EqualTo(CodesVeto.HorsCatalogue));
            Assert.That(reponse, Is.Null);
            Assert.That(_Cards.Requests, Is.Empty);
        });
    }

    // Invariant 13: an IPMI action signed for another card is refused before any socket.
    [Test]
    public async Task ExecuterIpmiAsync_WhenTheOrderNamesAnotherCard_ShouldRefuse()
    {
        using var zone = new Zone(this);
        var datacenter = Known(DatacenterProtection.Test);
        var order = Zone.Order(datacenter, new Geste(GestesBmc.IpmiCouper, Catalogue.Ipmi("10.0.0.9", 623)));

        var resultat = await zone.Connector.ExecuterIpmiAsync(zone.Sign(order), new IpmiCible("pve-1", "192.0.2.1", 623, "admin", MotDePasseCarte.Saisi("secret")),
            CancellationToken.None);

        Assert.That(resultat.Code, Is.EqualTo(CodesVeto.HorsCatalogue));
    }

    // Invariants 1 and 13: a node command outside the catalog, or one that modifies an unarmed production, is refused before any SSH connection.
    [Test]
    public async Task ExecuterCommandeAsync_WhenOutsideTheCatalogueOrNotArmed_ShouldRefuseBeforeSsh()
    {
        using var zone = new Zone(this);
        var production = Known(DatacenterProtection.Production);
        var target = new SshNodeTarget("192.0.2.1", null);
        using var scope = zone.Armement.Ouvrir(_User, production);

        var (outside, _) = await zone.Connector.ExecuterCommandeAsync(zone.Sign(Zone.Order(production, new CommandeNoeud("bash", "pve-1", ["-c id"]))),
            target, _ => Task.CompletedTask, CancellationToken.None);
        var (unarmed, sortie) = await zone.Connector.ExecuterCommandeAsync(
            zone.Sign(Zone.Order(production, new CommandeNoeud(NodeSshRules.Wire(NodeSshCommand.PkgUpdate), "pve-1", []), scope.Id)), target, _ => Task.CompletedTask,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(outside.Code, Is.EqualTo(CodesVeto.HorsCatalogue));
            Assert.That(unarmed.Code, Is.EqualTo(CodesVeto.NonArme));
            Assert.That(sortie, Is.Null);
        });
    }

    // Invariant 1: the core's clients to a card (IPMI, Redfish) and the nodes' SSH key hold no network client.
    [Test]
    public void CoreClients_WhenInspected_ShouldHoldNoNetworkClient()
    {
        Type[] core = [typeof(IpmiClient), typeof(RedfishClient), typeof(ConnecteurNodeShell), typeof(ProxmoxClientFactory)];

        var offenders = core.Where(t => t.GetFields(BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public).Any(f => IsNetwork(f.FieldType))
                                        || t.GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                                            .Any(c => c.GetParameters().Any(p => IsNetwork(p.ParameterType) && p.ParameterType != typeof(IHttpClientFactory))))
            .Select(t => t.Name);

        Assert.That(offenders, Is.Empty);
    }

    // Invariant 1: outside the frozen list (tools, integrations, probes; SSH of Docker VMs, firewall, proxy waiting for the flows), no
    // core type keeps a network client or an SSH session.
    [Test]
    public void CoreTypes_WhenInspected_ShouldHoldNetworkClientsOnlyInTheFrozenList()
    {
        var offenders = typeof(ProxmoxClient).Assembly.GetTypes()
            .Where(t => t.GetFields(BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly)
                            .Any(f => IsNetwork(f.FieldType))
                        || t.GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                            .Any(c => c.GetParameters().Any(p => IsNetwork(p.ParameterType))))
            .Select(t => t.FullName!)
            .Where(n => !_FrozenList.Any(n.StartsWith))
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.That(offenders, Is.Empty, "client réseau hors de Wilco.Connecteur et hors de la liste figée : " + string.Join(" | ", offenders));
    }

    // Frozen list: what leaves the core for something other than Proxmox, PBS, a BMC or a node.
    // The prefix covers nested types (state machines of async methods: their local variables become fields there).
    private static readonly string[] _FrozenList =
    [
        // Tools, integrations, identity, AI, sources of vulnerabilities and images, Docker (engine API), network devices, demo.
        "Wilco.Api.Connectors.ConnectorHttp", "Wilco.Api.Integrations.", "Wilco.Api.Services.AnthropicAiClient", "Wilco.Api.Services.Connexion.GraphClient",
        "Wilco.Api.Services.Connexion.OidcClient", "Wilco.Api.Services.DebianTrackerClient", "Wilco.Api.Services.EndOfLifeClient", "Wilco.Api.Services.EpssClient",
        "Wilco.Api.Services.KevClient", "Wilco.Api.Services.MsrcClient", "Wilco.Api.Services.OsvClient", "Wilco.Api.Services.VulnerabilityHttp",
        "Wilco.Api.Services.HttpCloudImageFeed", "Wilco.Api.Services.HttpHelperScriptSource", "Wilco.Api.Services.DockerService",
        "Wilco.Api.Services.DockerWebProbe", "Wilco.Api.Services.ComposeNetwork", "Wilco.Api.Services.NetworkApplianceHttp", "Wilco.Api.Services.Simulated",
        // Factory of named HTTP clients relayed to the connector (Redfish card): the core builds none of its requests.
        "Wilco.Api.Proxmox.ProxmoxClientFactory",
        // Waiting (flows): SSH of Docker VMs, firewall and reverse proxy; TCP probe of a node.
        "Wilco.Api.Services.SshDockerShell", "Wilco.Api.Services.SshFirewallShell", "Wilco.Api.Services.SshReverseProxyShell",
        "Wilco.Api.Services.NodeReachability",
        // Optional Loki (node logs): named HTTP client of the Logs module, address from Settings, secret in the vault.
        "Wilco.Api.Modules.Journaux.LokiClient",
        // Read-only access to the Prometheus history (address from Settings): named HTTP client of the Prometheus module.
        "Wilco.Api.Modules.Prometheus.PrometheusClient",
        // Optional Grafana (provided dashboards pushed into the tool's folder): named HTTP client of the Grafana module, address from Settings,
        // token in the vault.
        "Wilco.Api.Modules.Grafana.GrafanaClient",
        // Directory of the portal's clients: ARM and Microsoft Graph, named HTTP client, operator tokens in memory, secret in the vault.
        "Wilco.Api.Portail.Annuaire.ClientDirectoryProvisioner",
        // A client's portal account: Microsoft Graph only, same named HTTP client, operator token in memory.
        "Wilco.Api.Portail.Annuaire.ClientDirectoryGraph"
    ];

    private static bool IsNetwork(Type type) =>
        typeof(HttpClient).IsAssignableFrom(type) || typeof(HttpMessageHandler).IsAssignableFrom(type) || type == typeof(IHttpClientFactory)
        || type.Namespace?.StartsWith("Renci.SshNet", StringComparison.Ordinal) == true || type == typeof(System.Net.Sockets.Socket)
        || type == typeof(System.Net.Sockets.UdpClient) || type == typeof(System.Net.Sockets.TcpClient);

    private static RedfishCible Card() => new("pve-1", _Root, "admin", MotDePasseCarte.Saisi("secret"), null);

    private ProxmoxClientFactory Factory() =>
        new(Substitute.For<IProxmoxHttpHandlerFactory>(), _Arming, Substitute.For<ITokenArmingGrants>(), _Datacenters, Substitute.For<IPbsServerRepository>(),
            _Settings, TimeProvider.System, NullLoggerFactory.Instance, http: _Cards);

    private DatacenterRecord Known(DatacenterProtection protection)
    {
        var datacenter = TestData.Datacenter(protection: protection);
        _Datacenters.GetAsync(datacenter.Id, Arg.Any<CancellationToken>()).Returns(datacenter);
        return datacenter;
    }

    /// <summary>Local connector and core arming, test key, counted cards.</summary>
    private sealed class Zone : IDisposable
    {
        private const string Kid = "k";
        private readonly ECDsa _Key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        private readonly TrousseauCles _Keyring = new();

        public Zone(SshBmcConnecteurTests test)
        {
            _Keyring.Ajouter(Kid, _Key.ExportSubjectPublicKeyInfo());
            Armement = new ArmementCoeur(test._Arming, Substitute.For<ITokenArmingGrants>(), test._Datacenters, Substitute.For<IPbsServerRepository>(), null);
            Connector = new ConnecteurLocal("local", _Keyring, Substitute.For<IProxmoxHttpHandlerFactory>(), Armement, test._Settings, TimeProvider.System,
                NullLogger.Instance, http: test._Cards);
        }

        public ArmementCoeur Armement { get; }

        public ConnecteurLocal Connector { get; }

        public static Ordre Order(DatacenterRecord datacenter, CorpsOrdre corps, string? scope = null)
        {
            var now = TimeProvider.System.GetUtcNow();
            return new Ordre(VersionsContrat.Courante, NumeroOrdre.Nouveau(), now, now.AddSeconds(30), "local", datacenter.Id,
                new Emetteur(_User.Id, _User.Email, NatureEmetteur.Personne, null, null), scope, corps);
        }

        public EnveloppeSignee Sign(Ordre order) => new SignataireOrdres(Kid, _Key).Signer(order);

        public void Dispose()
        {
            Connector.Dispose();
            _Keyring.Dispose();
            _Key.Dispose();
        }
    }

    /// <summary>Fake Redfish card: 204 to every request, recorded as "method path authentication-scheme".</summary>
    private sealed class CountingCards : HttpMessageHandler, IHttpClientFactory
    {
        public List<string> Requests { get; } = [];

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (Requests)
                Requests.Add($"{request.Method} {request.RequestUri!.AbsolutePath} {request.Headers.Authorization?.Scheme}");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent) { RequestMessage = request });
        }
    }
}
