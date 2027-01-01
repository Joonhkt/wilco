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
using Wilco.Api.LinkedModules;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;
using Wilco.Connecteur;
using Wilco.Connecteur.Proxmox;
using Wilco.Connecteur.Zone;
using Wilco.Contrats;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Veto in the connector.</summary>
[TestFixture]
public sealed class VetoConnecteurTests
{
    private static readonly AppUser _User = new("user:alice", "alice@example.com", [], null, null);

    private IDatacenterRepository _Datacenters = null!;
    private ISettingsService _Settings = null!;
    private ArmingService _Arming = null!;
    private CountingHandler _Handler = null!;
    private IProxmoxHttpHandlerFactory _Handlers = null!;

    [SetUp]
    public void SetUp()
    {
        _Datacenters = Substitute.For<IDatacenterRepository>();
        _Settings = Substitute.For<ISettingsService>();
        _Settings.GetInteger(SecuritySettings.ArmingMinutes).Returns(30);
        _Settings.GetInteger(ProxmoxSettings.CallTimeoutSeconds).Returns(20);
        _Arming = new ArmingService(TimeProvider.System, _Settings);
        _Handler = new CountingHandler();
        _Handlers = Substitute.For<IProxmoxHttpHandlerFactory>();
        _Handlers.Create(Arg.Any<ProxmoxConnection>(), Arg.Any<CertificateCapture?>()).Returns(_ => new Relay(_Handler));
    }

    // Invariant 1: no request to Proxmox built outside Wilco.Connecteur.
    [Test]
    public void ProxmoxTypes_WhenInspected_ShouldHoldNoHttpClientOutsideTheConnector()
    {
        var offenders = typeof(ProxmoxClient).Assembly.GetTypes()
            .Where(t => t.Namespace == typeof(ProxmoxClient).Namespace)
            .Where(t => t.GetFields(BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public).Any(f => IsHttp(f.FieldType))
                        || t.GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                            .Any(c => c.GetParameters().Any(p => IsHttp(p.ParameterType))))
            .Select(t => t.Name)
            .ToList();

        Assert.That(offenders, Is.Empty, "Wilco.Api.Proxmox ne construit aucune requête : clients HTTP et handlers vivent dans Wilco.Connecteur");
    }

    // Invariant 1: the core's only transport goes through the connector.
    [Test]
    public void Transports_WhenInspected_ShouldBeTheConnectorTransportOnlyInTheCore()
    {
        var transports = typeof(ProxmoxClient).Assembly.GetTypes()
            .Where(t => !t.IsInterface && typeof(IProxmoxTransport).IsAssignableFrom(t))
            .ToList();

        // TransportDistant: reads of a production outside the stack as signed orders through the tunnel, without an HTTP client.
        // PbsByModule: a PBS given to a module, asked through its tunnel; without a module, the transport that it was given.
        Assert.That(transports, Is.EquivalentTo(new[] { typeof(ConnecteurTransport), typeof(TransportDistant), typeof(PbsByModule) }));
        Assert.That(transports.Where(t => t.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).Any(f => IsHttp(f.FieldType))), Is.Empty);
    }

    // Invariant 2: a ProxmoxClient has no HttpClient.
    [Test]
    public void ProxmoxClient_WhenInspected_ShouldHaveNoHttpClient()
    {
        var fields = typeof(ProxmoxClient).GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        var parameters = typeof(ProxmoxClient).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            .SelectMany(c => c.GetParameters());

        Assert.Multiple(() =>
        {
            Assert.That(fields.Where(f => IsHttp(f.FieldType)), Is.Empty);
            Assert.That(parameters.Where(p => IsHttp(p.ParameterType)), Is.Empty);
        });
    }

    // Invariant 2: a write from a CreateWriter client becomes a signed Ordre, verifiable by the connector.
    [Test]
    public async Task ConnecteurTransport_WhenWriting_ShouldSendASignedOrderCarryingTheWrite()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var keyring = new TrousseauCles();
        keyring.Ajouter("k", key.ExportSubjectPublicKeyInfo());
        var verifier = new VerificateurOrdres("local", keyring, new OptionsVerification(), TimeProvider.System);
        var connector = Substitute.For<IConnecteurZone>();
        EnveloppeSignee? sent = null;
        Ordre? order = null;
        connector.ExecuterAsync(Arg.Any<EnveloppeSignee>(), Arg.Any<Func<HttpContent>?>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            sent = call.Arg<EnveloppeSignee>();
            order = verifier.Verifier(sent).Ordre;
            return new Resultat(order?.Id ?? "", StatutResultat.Ok, null, null, null, null, "UPID:n1:1", 0);
        });
        var reads = new CountingReads();
        var datacenter = TestData.Datacenter();
        var armement = new ArmementCoeur(_Arming, Substitute.For<ITokenArmingGrants>(), _Datacenters, Substitute.For<IPbsServerRepository>(), null);
        var transport = new ConnecteurTransport(datacenter, _User, reads, connector,
            new EmetteurOrdres("local", new SignataireOrdres("k", key), armement, () => TimeSpan.FromSeconds(30), TimeProvider.System));

        await transport.SendAsync(HttpMethod.Post, "nodes/n1/qemu/100/status/start", [new("timeout", "5"), new("skip", null)], null,
            TimeSpan.FromSeconds(20), CancellationToken.None);

        Assert.That(order, Is.Not.Null, "enveloppe acceptée par le vérificateur du connecteur");
        var write = order!.Corps as Ecriture;
        Assert.Multiple(() =>
        {
            Assert.That(write, Is.Not.Null);
            Assert.That(write!.Methode, Is.EqualTo("POST"));
            Assert.That(write.Chemin, Is.EqualTo("nodes/n1/qemu/100/status/start"));
            Assert.That(write.Formulaire.Select(c => (c.Nom, c.Valeur)), Is.EqualTo(new[] { ("timeout", "5") }));
            Assert.That(order.Datacenter, Is.EqualTo(datacenter.Id));
            Assert.That(order.Emetteur.Oid, Is.EqualTo(_User.Id));
            Assert.That(order.Portee, Is.Not.Null);
        });
        Assert.That(reads.Calls, Is.Zero, "une écriture ne passe pas par les lectures");
    }

    // Invariant 4: a non-exempt write on a production without arming: refused by the connector, nothing goes out.
    [Test]
    public async Task ConnecteurLocal_WhenProductionIsNotArmed_ShouldRefuseTheSignedWrite()
    {
        using var zone = new Zone(this);
        var datacenter = Known(zone, DatacenterProtection.Production);

        var result = await zone.ExecuteAsync(datacenter, _User, "nodes/n1/qemu/100/status/stop");

        Assert.Multiple(() =>
        {
            Assert.That(result.Statut, Is.EqualTo(StatutResultat.Refuse));
            Assert.That(result.Code, Is.EqualTo(CodesVeto.NonArme));
            Assert.That(_Handler.Requests, Is.Zero);
        });
    }

    // Invariant 4: even armed, a write without a scope, or with another person's scope, is refused.
    [Test]
    public async Task ConnecteurLocal_WhenTheOrderHasNoValidScope_ShouldRefuseItEvenIfArmed()
    {
        using var zone = new Zone(this);
        var datacenter = Known(zone, DatacenterProtection.Production);
        _Arming.Arm(_User.Id, datacenter);
        var bob = new AppUser("user:bob", "bob@example.com", [], null, null);

        var noScope = await zone.Connector.ExecuterAsync(zone.Sign(Zone.Order(datacenter, _User, null)), null, CancellationToken.None);
        using var bobScope = zone.Armement.Ouvrir(bob, datacenter);
        var otherPerson = await zone.Connector.ExecuterAsync(zone.Sign(Zone.Order(datacenter, _User, bobScope.Id)), null, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(noScope.Code, Is.EqualTo(CodesVeto.PorteeInvalide));
            Assert.That(otherPerson.Code, Is.EqualTo(CodesVeto.PorteeInvalide));
            Assert.That(_Handler.Requests, Is.Zero);
        });
    }

    // The exemption judges the form: a streamed body, sent in its place, is never exempt.
    [Test]
    public async Task ConnecteurLocal_WhenAnExemptWriteCarriesAStreamedBody_ShouldRequireArming()
    {
        using var zone = new Zone(this);
        var datacenter = Known(zone, DatacenterProtection.Production);
        using var scope = zone.Armement.Ouvrir(_User, datacenter);
        EnveloppeSignee Backup() => zone.Sign(Zone.Order(datacenter, _User, scope.Id) with
        {
            Corps = new Ecriture(CibleEcriture.Pve, "POST", "nodes/n1/vzdump", [new("vmid", "100"), new("mode", "snapshot"), new("remove", "0")], 20)
        });
        HttpContent Body() => new FormUrlEncodedContent([new("all", "1"), new("mode", "stop")]);

        var form = await zone.Connector.ExecuterAsync(Backup(), null, CancellationToken.None);
        var streamed = await zone.Connector.ExecuterAsync(Backup(), Body, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(form.Statut, Is.EqualTo(StatutResultat.Ok), "sauvegarde d'une VM : sans armement");
            Assert.That(streamed.Code, Is.EqualTo(CodesVeto.NonArme));
            Assert.That(_Handler.Requests, Is.EqualTo(1));
        });
    }

    // Host-level access: refused whatever the arming (accepted here for everything); the usual volumes keep passing.
    [TestCase("POST", "nodes/n1/execute", "commands", "[]", false)]
    [TestCase("POST", "nodes/n1/%65xecute/", null, null, false)]
    [TestCase("POST", "nodes/n1/EXECUTE", null, null, false)]
    [TestCase("POST", "nodes/n1/spiceshell", null, null, false)]
    [TestCase("POST", "nodes/n1/qemu/100/spiceproxy", null, null, false)]
    [TestCase("POST", "nodes/n1/lxc/100/spiceproxy", null, null, false)]
    [TestCase("PUT", "nodes/n1/lxc/100/config", "mp0", "/etc,mp=/mnt/etc", false)]
    [TestCase("PUT", "nodes/n1/lxc/100/config", "MP12", "mp=/mnt/etc,volume=/etc", false)]
    [TestCase("POST", "nodes/n1/lxc", "rootfs", " /srv/ct", false)]
    [TestCase("PUT", "nodes/n1/lxc/100/config?mp0=%2Fetc%2Cmp%3D%2Fx", null, null, false)]
    [TestCase("PUT", "nodes/n1/lxc/100/config?a=1;%6Dp0=%2Fetc", null, null, false)]
    [TestCase("PUT", "nodes/n1/qemu/100/config", "ide2", "cdrom,media=cdrom", false)]
    [TestCase("PUT", "nodes/n1/qemu/100/config", "cdrom", "CDROM", false)]
    [TestCase("PUT", "nodes/n1/qemu/100/config", "scsi1", "media=cdrom,file=/dev/sr0", false)]
    [TestCase("POST", "nodes/n1/qemu", "sata0", "/dev/sda", false)]
    [TestCase("PUT", "nodes/n1/lxc/100/config", "mp0", "local-lvm:vm-100-disk-1,mp=/data,backup=1", true)]
    [TestCase("PUT", "nodes/n1/lxc/100/config", "rootfs", "volume=local-lvm:vm-100-disk-0,size=8G", true)]
    [TestCase("PUT", "nodes/n1/qemu/100/config", "ide2", "local:iso/debian.iso,media=cdrom", true)]
    [TestCase("PUT", "nodes/n1/qemu/100/config", "ide2", "none,media=cdrom", true)]
    [TestCase("PUT", "nodes/n1/qemu/100/config", "description", "/dev/sr0, cdrom", true)]
    [TestCase("DELETE", "pools/execute", null, null, true)]
    public async Task EcritureAsync_WhenWriteReachesTheHost_ShouldRefuseEvenArmed(string method, string path, string? key, string? value, bool accepted)
    {
        KeyValuePair<string, string?>[] form = key is null ? [] : [new(key, "local-lvm:1"), new(key, value)];

        var refusal = await ArmedVeto().EcritureAsync(AnyOrder(), new ProxmoxWrite(new HttpMethod(method), path, form), CancellationToken.None);

        Assert.That(refusal?.Code, Is.EqualTo(accepted ? null : CodesVeto.HorsCatalogue));
    }

    // A streamed body (form, JSON) cannot be judged field by field: never to a guest; a file upload to a storage keeps passing.
    [TestCase("nodes/n1/lxc/100/config", CodesVeto.HorsCatalogue)]
    [TestCase("nodes/n1/qemu", CodesVeto.HorsCatalogue)]
    [TestCase("nodes/n1/storage/local/upload", null)]
    public async Task ExecuterAsync_WhenAStreamedBodyTargetsAGuest_ShouldRefuseEvenArmed(string path, string? expected)
    {
        using var zone = new Zone(this);
        var datacenter = Known(zone, DatacenterProtection.Production);
        _Arming.Arm(_User.Id, datacenter);
        using var scope = zone.Armement.Ouvrir(_User, datacenter);

        var result = await zone.Connector.ExecuterAsync(zone.Sign(Zone.Order(datacenter, _User, scope.Id, path)),
            () => new StringContent("{\"mp0\":\"/etc,mp=/x\"}", System.Text.Encoding.UTF8, "application/json"), CancellationToken.None);

        Assert.That(result.Code, Is.EqualTo(expected));
    }

    // Invariant 4 (and 3): an order signed by another key, or replayed, does not go out.
    [Test]
    public async Task ConnecteurLocal_WhenTheOrderIsForgedOrReplayed_ShouldRefuseIt()
    {
        using var zone = new Zone(this);
        var datacenter = Known(zone, DatacenterProtection.Test);
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var scope = zone.Armement.Ouvrir(_User, datacenter);
        var forged = new SignataireOrdres(Zone.Kid, other).Signer(Zone.Order(datacenter, _User, scope.Id));
        var genuine = zone.Sign(Zone.Order(datacenter, _User, scope.Id));

        var forgedResult = await zone.Connector.ExecuterAsync(forged, null, CancellationToken.None);
        var first = await zone.Connector.ExecuterAsync(genuine, null, CancellationToken.None);
        var replay = await zone.Connector.ExecuterAsync(genuine, null, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(forgedResult.Code, Is.EqualTo(nameof(CodeRefus.SignatureFausse)));
            Assert.That(first.Statut, Is.EqualTo(StatutResultat.Ok));
            Assert.That(first.Upid, Does.StartWith("UPID:"));
            Assert.That(replay.Code, Is.EqualTo(nameof(CodeRefus.NumeroDejaVu)));
            Assert.That(_Handler.Requests, Is.EqualTo(1), "seul l'ordre authentique est parti, une fois");
        });
    }

    // Production armed by passkey, consoles included: the console of a production VM is no longer exempt.
    [Test]
    public async Task CreateWriter_WhenConsolesAreSigned_ShouldRequireArmingForAProductionConsole()
    {
        _Settings.GetBoolean(ZoneSettings.ProductionPasskey).Returns(true);
        _Settings.GetBoolean(ZoneSettings.ConsolePasskey).Returns(true);
        using var factory = Factory();
        var datacenter = TestData.Datacenter(protection: DatacenterProtection.Production);
        _Datacenters.GetAsync(datacenter.Id, Arg.Any<CancellationToken>()).Returns(datacenter);
        var writer = factory.CreateWriter(datacenter, _User);

        var error = await Assert.ThrowsAsync<ApiException>(async () =>
            await writer.PostAsync("nodes/n1/qemu/100/vncproxy", new Dictionary<string, string?> { ["websocket"] = "1" }));
        await writer.PostAsync("nodes/n1/vzdump", new Dictionary<string, string?> { ["vmid"] = "100", ["storage"] = "pbs", ["mode"] = "snapshot", ["remove"] = "0" });

        Assert.Multiple(() =>
        {
            Assert.That(error!.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
            Assert.That(_Handler.Requests, Is.EqualTo(1), "la sauvegarde d'une VM reste sans armement");
        });
    }

    // Veto alone (SSH, IPMI, Redfish): same "read only" refusal; the backup of a host remains exempt.
    [Test]
    public async Task EnsureArmedAsync_WhenProductionIsNotArmed_ShouldRefuseThroughTheConnector()
    {
        using var factory = Factory();
        var datacenter = TestData.Datacenter(protection: DatacenterProtection.Production);
        _Datacenters.GetAsync(datacenter.Id, Arg.Any<CancellationToken>()).Returns(datacenter);

        var error = await Assert.ThrowsAsync<ApiException>(async () => await factory.EnsureArmedAsync(datacenter, _User, null, CancellationToken.None));
        var ssh = await Assert.ThrowsAsync<ApiException>(async () =>
            await factory.EnsureNodeCommandArmedAsync(datacenter, _User, NodeSshCommand.PkgUpdate, CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(error!.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
            Assert.That(error.Message, Does.Contain(datacenter.Name));
            Assert.That(ssh!.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
        });
        await factory.EnsureNodeCommandArmedAsync(datacenter, _User, NodeSshCommand.HostBackup, CancellationToken.None);
    }

    // Allow list of SSH commands: each wire word designates a single command (the exemption of a host backup does not spill over).
    [Test]
    public void Commande_WhenGivenEachWireWord_ShouldNameThatCommandOnly()
    {
        var all = Enum.GetValues<NodeSshCommand>();

        Assert.That(all.Select(c => ConnecteurLocal.Commande(NodeSshRules.Wire(c))), Is.EqualTo(all.Cast<NodeSshCommand?>()));
    }

    // Invariant 7: a read = GET in the allow list; agent/* and access/* outside the list are refused.
    [TestCase("GET", "nodes/n1/qemu/100/status/current", true)]
    [TestCase("GET", "nodes/n1/qemu/100/agent/network-get-interfaces", true)]
    [TestCase("GET", "/access/groups", true)]
    [TestCase("GET", "access/users?full=1", true)]
    [TestCase("GET", "nodes/n1/qemu/100/agent/exec-status?pid=1", false)]
    [TestCase("GET", "nodes/n1/qemu/100/agent/get-osinfo/extra", false)]
    [TestCase("GET", "access/ticket", false)]
    [TestCase("GET", "access", false)]
    [TestCase("GET", "nodes/n1/../access/ticket", false)]
    [TestCase("POST", "nodes/n1/qemu/100/status/current", false)]
    public void Autorise_WhenReading_ShouldFollowTheReadWhitelist(string method, string path, bool expected) =>
        Assert.That(LecturesAutorisees.Autorise(new HttpMethod(method), path), Is.EqualTo(expected));

    // Reading a file in a VM is not a free read ("vm.lire-fichier" action under arming).
    [TestCase("nodes/n1/qemu/100/agent/file-read?file=/etc/shadow")]
    [TestCase("nodes/n1/qemu/100/agent/file-read")]
    public void Autorise_WhenAgentFileRead_ShouldRefuse(string path) =>
        Assert.That(LecturesAutorisees.Autorise(HttpMethod.Get, path), Is.False);

    // Under access/, each read keeps only its own URL parameters (closed list); the ACL list, read by the diagnosis of a
    // token's rights, takes no parameter or sub-path.
    [TestCase("access/acl?exact=1")]
    [TestCase("access/acl/x")]
    [TestCase("access/users?full=1&enabled=0")]
    [TestCase("access/users?full=1;enabled=0")]
    [TestCase("access/permissions?path=/vms&userid=x@pve&autre=1")]
    [TestCase("access/tfa?userid=x@pve")]
    [TestCase("access/roles")]
    public void Autorise_WhenAccessQueryOrPathOutsideList_ShouldRefuse(string path) =>
        Assert.That(LecturesAutorisees.Autorise(HttpMethod.Get, path), Is.False);

    // The account reads that Wilco needs remain allowed (health, rights of a token).
    [TestCase("access/users?full=1")]
    [TestCase("access/tfa")]
    [TestCase("access/domains")]
    [TestCase("access/permissions?path=/vms&userid=x@pve")]
    [TestCase("access/permissions?path=%2Fnodes%2Fpve1")]
    [TestCase("access/acl")]
    public void Autorise_WhenAccessUsers_ShouldAccept(string path) =>
        Assert.That(LecturesAutorisees.Autorise(HttpMethod.Get, path), Is.True);

    // Invariant 7: a CreateReader client refuses a read outside the list before any send.
    [Test]
    public async Task CreateReader_WhenReadingOutsideTheWhitelist_ShouldRefuseBeforeSending()
    {
        using var factory = Factory();
        var reader = factory.CreateReader(TestData.Datacenter(protection: DatacenterProtection.Test));

        var error = await Assert.ThrowsAsync<ApiException>(async () => await reader.GetAsync<string>("nodes/n1/qemu/100/agent/exec-status"));
        await reader.GetAsync<string>("nodes/n1/qemu/100/status/current");

        Assert.Multiple(() =>
        {
            Assert.That(error!.Code, Is.EqualTo(ApiErrorCodes.ValidationError));
            Assert.That(_Handler.Requests, Is.EqualTo(1));
        });
    }

    // Record reread from the database (µs) after the one kept in memory at save time (100 ns): same key, same client, same state of the URLs.
    [Test]
    public void CacheKey_WhenTheRecordIsReadBackAtMicrosecondPrecision_ShouldStayTheSame()
    {
        var saved = TestData.Datacenter() with { UpdatedAt = new DateTimeOffset(2026, 11, 13, 10, 0, 0, TimeSpan.Zero).AddTicks(1_234_567) };
        var readBack = saved with { UpdatedAt = saved.UpdatedAt.AddTicks(-(saved.UpdatedAt.UtcTicks % TimeSpan.TicksPerMicrosecond)) };

        Assert.That(ProxmoxConnection.From(readBack).CacheKey, Is.EqualTo(ProxmoxConnection.From(saved).CacheKey));
    }

    // A client kept for a newer record also serves the state of the entry nodes read with an older record.
    [Test]
    public void Entrees_WhenAnOlderRecordAsksAfterTheServingClientFailedOver_ShouldShowTheFallbackAsActive()
    {
        using var zone = new Zone(this);
        var older = TestData.Datacenter() with { FallbackUrls = ["https://pve2.example.test:8006"], UpdatedAt = new DateTimeOffset(2026, 11, 13, 10, 0, 0, TimeSpan.Zero) };
        var newer = older with { UpdatedAt = older.UpdatedAt.AddSeconds(1) };
        var (_, entrees) = zone.Connector.Ouvrir(ProxmoxConnection.From(newer));
        entrees.Failed(0, "connexion impossible");
        entrees.Succeeded(1);

        var seen = zone.Connector.Entrees(ProxmoxConnection.From(older));

        Assert.Multiple(() =>
        {
            Assert.That(seen[0].DownSince, Is.Not.Null);
            Assert.That(seen[1].Active, Is.True);
        });
    }

    private ProxmoxClientFactory Factory() =>
        new(_Handlers, _Arming, Substitute.For<ITokenArmingGrants>(), _Datacenters, Substitute.For<IPbsServerRepository>(), _Settings, TimeProvider.System,
            NullLoggerFactory.Instance);

    private DatacenterRecord Known(Zone zone, DatacenterProtection protection)
    {
        var datacenter = TestData.Datacenter(protection: protection);
        _Datacenters.GetAsync(datacenter.Id, Arg.Any<CancellationToken>()).Returns(datacenter);
        zone.Connector.Ouvrir(ProxmoxConnection.From(datacenter));
        return datacenter;
    }

    private static Ordre AnyOrder() => Zone.Order(TestData.Datacenter(), _User, "scope");

    /// <summary>Veto whose arming accepts everything.</summary>
    private static Veto ArmedVeto()
    {
        var arming = Substitute.For<IArmementZone>();
        arming.VerifierAsync(Arg.Any<Ordre>(), Arg.Any<ProxmoxWrite?>(), Arg.Any<CancellationToken>()).Returns((RefusArmement?)null);
        return new Veto(null!, arming, Substitute.For<IConnecteurSettings>(), NullLogger.Instance);
    }

    private static bool IsHttp(Type type) => typeof(HttpClient).IsAssignableFrom(type) || typeof(HttpMessageHandler).IsAssignableFrom(type);

    /// <summary>Local connector and core arming, test key.</summary>
    private sealed class Zone : IDisposable
    {
        public const string Kid = "k";
        private readonly ECDsa _Key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        private readonly TrousseauCles _Keyring = new();

        public Zone(VetoConnecteurTests test)
        {
            _Keyring.Ajouter(Kid, _Key.ExportSubjectPublicKeyInfo());
            Armement = new ArmementCoeur(test._Arming, Substitute.For<ITokenArmingGrants>(), test._Datacenters, Substitute.For<IPbsServerRepository>(), null);
            Connector = new ConnecteurLocal("local", _Keyring, test._Handlers, Armement, test._Settings, TimeProvider.System, NullLogger.Instance);
        }

        public ArmementCoeur Armement { get; }

        public ConnecteurLocal Connector { get; }

        public static Ordre Order(DatacenterRecord datacenter, AppUser user, string? scope, string path = "nodes/n1/qemu/100/status/start")
        {
            var now = TimeProvider.System.GetUtcNow();
            return new Ordre(VersionsContrat.Courante, NumeroOrdre.Nouveau(), now, now.AddSeconds(30), "local", datacenter.Id,
                new Emetteur(user.Id, user.Email, NatureEmetteur.Personne, null, null), scope, new Ecriture(CibleEcriture.Pve, "POST", path, [], 20));
        }

        public EnveloppeSignee Sign(Ordre order) => new SignataireOrdres(Kid, _Key).Signer(order);

        public async Task<Resultat> ExecuteAsync(DatacenterRecord datacenter, AppUser user, string path)
        {
            using var scope = Armement.Ouvrir(user, datacenter);
            return await Connector.ExecuterAsync(Sign(Order(datacenter, user, scope.Id, path)), null, CancellationToken.None);
        }

        public void Dispose()
        {
            Connector.Dispose();
            _Keyring.Dispose();
            _Key.Dispose();
        }
    }

    /// <summary>Fake Proxmox: a UPID to every request, sends counted.</summary>
    private sealed class CountingHandler
    {
        private int _Requests;

        public int Requests => Volatile.Read(ref _Requests);

        public HttpResponseMessage Answer(HttpRequestMessage request)
        {
            Interlocked.Increment(ref _Requests);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"data\":\"UPID:n1:00000001:00000001:00000001:qmstart:100:root@pam:\"}"), RequestMessage = request
            };
        }
    }

    /// <summary>Connector reads, counted.</summary>
    private sealed class CountingReads : IProxmoxTransport
    {
        public int Calls { get; private set; }

        public Task<System.Text.Json.JsonElement> SendAsync(HttpMethod method, string path, IEnumerable<KeyValuePair<string, string?>>? form,
            Func<HttpContent>? body, TimeSpan timeout, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(default(System.Text.Json.JsonElement));
        }

        public Task<ProxmoxDownload> DownloadAsync(string path, IReadOnlyDictionary<string, string?>? query, TimeSpan timeout, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<EntryPointProbe>> ProbeEntryPointsAsync(TimeSpan timeout, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class Relay(CountingHandler counter) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(counter.Answer(request));
    }
}
