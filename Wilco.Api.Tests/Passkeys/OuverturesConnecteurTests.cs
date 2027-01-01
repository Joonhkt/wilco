using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using Entities.Models;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;
using Wilco.Connecteur.Proxmox;
using Wilco.Connecteur.Zone;
using Wilco.Connecteur.Zone.Passkeys;
using Wilco.Contrats;

namespace Wilco.Api.Tests.Passkeys;

/// <summary>Screen, terminal and backup files of a production, from the core to Proxmox: free, or signed when arming by passkey is on.</summary>
[TestFixture]
public sealed class OuverturesConnecteurTests
{
    private const string Volume = "pbs:backup/vm/104/2026-10-23T04:22:13Z";
    private const string Hosts = "L2V0Yy9ob3N0cw==";
    private const string Session = "vncwebsocket?port=5900&vncticket=PVEVNC%3Aabc";
    private const string EndedReason = "signature-ended";
    private static readonly AppUser _Alice = new("oid-alice", "alice@example.com", [], null, null);
    private static readonly AppUser _Key = _Alice with { TokenId = 7 };

    private ISettingsService _Settings = null!;
    private RegistrePortees _Portees = null!;
    private IPasskeyTokenScopes _TokenScopes = null!;
    private IProxmoxHttpHandlerFactory _Handlers = null!;
    private TimeProvider _Time = null!;
    private int _Opened;

    public enum Door { Screen, Terminal, ScreenStream, TerminalStream, Files }

    [SetUp]
    public void SetUp()
    {
        _Opened = 0;
        _Time = TimeProvider.System;
        _Settings = Substitute.For<ISettingsService>();
        _Settings.GetInteger(SecuritySettings.ArmingMinutes).Returns(30);
        _Settings.GetInteger(ProxmoxSettings.CallTimeoutSeconds).Returns(20);
        Set(true, true);
        _Portees = new RegistrePortees(_Time);
        _TokenScopes = Substitute.For<IPasskeyTokenScopes>();
        // Key signed for every action on a VM.
        _TokenScopes.VerifyAsync(Arg.Any<long>(), Arg.Any<string>(), Arg.Any<Ordre>(), Arg.Any<ProxmoxWrite?>(), Arg.Any<CancellationToken>())
            .Returns(call => Scope("11", []).Couvre(call.Arg<Ordre>(), call.Arg<ProxmoxWrite?>(), DateTimeOffset.UtcNow) ? null : CodesVeto.NonArme);
        _Handlers = Substitute.For<IProxmoxHttpHandlerFactory>();
        _Handlers.Create(Arg.Any<ProxmoxConnection>(), Arg.Any<CertificateCapture?>()).Returns(_ => new Handler(() => Interlocked.Increment(ref _Opened)));
        _Handlers.ConnectWebSocketAsync(Arg.Any<ProxmoxConnection>(), Arg.Any<Uri>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            Interlocked.Increment(ref _Opened);
            return new SilentSocket();
        });
    }

    [TearDown]
    public void TearDown() => OperationScope.Current = null;

    // The usual case: nothing is asked, API key included, whatever the setting of the consoles.
    [Test]
    public async Task Open_WhenArmingByPasskeyIsOff_ShouldAskNothing([Values] Door door, [Values] bool key, [Values] bool consoles)
    {
        Set(false, consoles);
        using var factory = Factory();

        await OpenAsync(factory, door, key ? _Key : _Alice);

        Assert.That(_Opened, Is.EqualTo(1));
    }

    [Test]
    public async Task Open_WhenTheConsoleSettingIsOff_ShouldAskNothing([Values] Door door, [Values] bool key)
    {
        Set(true, false);
        using var factory = Factory();

        await OpenAsync(factory, door, key ? _Key : _Alice);

        Assert.That(_Opened, Is.EqualTo(1));
    }

    [Test]
    public async Task Open_WhenTheDatacenterIsATestOne_ShouldAskNothing([Values] Door door, [Values] bool key)
    {
        using var factory = Factory(DatacenterProtection.Test);

        await OpenAsync(factory, door, key ? _Key : _Alice, DatacenterProtection.Test);

        Assert.That(_Opened, Is.EqualTo(1));
    }

    [Test]
    public async Task Open_WhenNothingIsSigned_ShouldAskForThePasskeyAndOpenNothing([Values] Door door)
    {
        using var factory = Factory();

        var error = await Assert.ThrowsAsync<ApiException>(async () => await OpenAsync(factory, door, _Alice));

        Assert.Multiple(() =>
        {
            Assert.That(error!.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked), "l'écran demande alors la passkey");
            Assert.That(error.Message, Does.Contain("passkey"));
            Assert.That(_Opened, Is.Zero);
        });
    }

    // Neither its own signature nor the one of its person opens anything.
    [Test]
    public async Task Open_WhenAnApiKeyAsks_ShouldRefuseClearlyAndOpenNothing([Values] Door door)
    {
        Sign(door);
        using var factory = Factory();

        var error = await Assert.ThrowsAsync<ApiException>(async () => await OpenAsync(factory, door, _Key));

        Assert.Multiple(() =>
        {
            Assert.That(error!.Code, Is.EqualTo(ApiErrorCodes.Forbidden));
            Assert.That(error.Message, Does.StartWith("Une clé").And.Contain("passkey"));
            Assert.That(_Opened, Is.Zero);
        });
    }

    [Test]
    public async Task Open_WhenSigned_ShouldOpenThatDoorOnly([Values] Door door, [Values] Door signed)
    {
        Sign(signed);
        using var factory = Factory();
        var expected = Kind(door) == Kind(signed);

        ApiException? error = null;
        try
        {
            await OpenAsync(factory, door, _Alice);
        }
        catch (ApiException ex)
        {
            error = ex;
        }

        Assert.That((error is null, _Opened), Is.EqualTo((expected, expected ? 1 : 0)));
    }

    [Test]
    public async Task Open_WhenAnotherGuestIsSigned_ShouldRefuse([Values(Door.Screen, Door.ScreenStream)] Door door)
    {
        _Portees.Enregistrer(Scope("1191", ["qemu/105", "open/screen"]));
        using var factory = Factory();

        await Assert.ThrowsAsync<ApiException>(async () => await OpenAsync(factory, door, _Alice));

        Assert.That(_Opened, Is.Zero);
    }

    // Shell of a node (2392): its ticket already asked for its own arming, the stream is unchanged.
    [Test]
    public async Task Open_WhenANodeShellStreams_ShouldAskNothingMore()
    {
        using var factory = Factory();

        await factory.OpenSessionSocketAsync(Datacenter(), _Alice, NatureFlux.Shell, "nodes/pve1/" + Session, CancellationToken.None);

        Assert.That(_Opened, Is.EqualTo(1));
    }

    [Test]
    public async Task Stream_WhenTheSignatureEnds_ShouldCloseWithItsReason([Values(Door.ScreenStream, Door.TerminalStream)] Door door)
    {
        // One minute signed, one second here.
        _Time = new AcceleratedTimeProvider(60);
        _Portees = new RegistrePortees(_Time);
        Sign(door, _Time.GetUtcNow().AddMinutes(1));
        using var factory = Factory();
        using var socket = await StreamAsync(factory, door);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var received = await socket.ReceiveAsync(new byte[16].AsMemory(), timeout.Token);

        Assert.Multiple(() =>
        {
            Assert.That(received.MessageType, Is.EqualTo(WebSocketMessageType.Close));
            Assert.That(socket.CloseStatus, Is.EqualTo(WebSocketCloseStatus.PolicyViolation));
            Assert.That(socket.CloseStatusDescription, Is.EqualTo(EndedReason));
        });
        await Assert.ThrowsAsync<WebSocketException>(async () => await socket.SendAsync(new byte[1].AsMemory(), WebSocketMessageType.Binary, true, timeout.Token));
    }

    [Test]
    public async Task Stream_WhenNothingIsRequired_ShouldKeepTheSocketAsIs()
    {
        Set(false, true);
        using var factory = Factory();

        Assert.That(await StreamAsync(factory, Door.ScreenStream), Is.TypeOf<SilentSocket>());
    }

    // A started download goes to its end, even after the signature.
    [Test]
    public async Task Download_WhenTheSignatureEnds_ShouldGoOn()
    {
        _Time = new AcceleratedTimeProvider(60);
        _Portees = new RegistrePortees(_Time);
        Sign(Door.Files, _Time.GetUtcNow().AddMinutes(1));
        using var factory = Factory();
        OperationScope.Current = "11301.26A-1";
        await using var download = await DownloadAsync(factory, _Alice, Datacenter());

        await Task.Delay(1500);

        using var reader = new StreamReader(download.Content);
        Assert.That(await reader.ReadToEndAsync(), Is.EqualTo(Handler.Body));
    }

    // Connector in its VM: it judges with its own settings and its own trusted passkeys.
    [TestCase(true, true, true, true)]
    [TestCase(true, true, false, false)]
    [TestCase(true, false, false, true)]
    [TestCase(false, true, false, true)]
    public async Task OuvrirFluxAsync_WhenTheConnectorIsRemote_ShouldFollowItsOwnSettings(bool passkey, bool consoles, bool proof, bool expected)
    {
        Set(passkey, consoles);
        var trusted = new StockPasskeysMemoire();
        await trusted.EcrireAsync(PasskeysDistantTests.Passkey("pk-alice", _Alice.Id, false), CancellationToken.None);
        using var arming = new ArmementDistant("prod1", ["dc-prod"], trusted, new VerificateurSimule(), _Settings, new CompteurPorteesMemoire(), _Time, NullLogger.Instance);
        using var signing = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var keyring = new TrousseauCles();
        keyring.Ajouter("k", signing.ExportSubjectPublicKeyInfo());
        using var connector = new ConnecteurLocal("prod1", keyring, _Handlers, arming, _Settings, _Time, NullLogger.Instance);
        connector.Ouvrir(ProxmoxConnection.From(Datacenter()));
        var now = _Time.GetUtcNow();
        var order = new Ordre(VersionsContrat.Courante, NumeroOrdre.Nouveau(), now, now.AddSeconds(30), "prod1", "dc-prod",
            new Emetteur(_Alice.Id, null, NatureEmetteur.Personne, null, "11911.26A-1"), null, new OuvrirFlux(NatureFlux.Vnc, "nodes/pve1/qemu/104/" + Session),
            proof ? PasskeysDistantTests.Preuve(Scope("1191", ["qemu/104", "open/screen"]) with { Connecteur = "prod1" }) : null);

        await using var flux = await connector.OuvrirFluxAsync(new SignataireOrdres("k", signing).Signer(order), CancellationToken.None);

        Assert.That((flux.Resultat.Statut == StatutResultat.Ok, _Opened), Is.EqualTo((expected, expected ? 1 : 0)));
    }

    private void Set(bool passkey, bool consoles)
    {
        _Settings.GetBoolean(ZoneSettings.ProductionPasskey).Returns(passkey);
        _Settings.GetBoolean(ZoneSettings.ConsolePasskey).Returns(consoles);
    }

    private static string Kind(Door door) => door switch
    {
        Door.Screen or Door.ScreenStream => "open/screen",
        Door.Terminal or Door.TerminalStream => "open/terminal",
        _ => "file/" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Volume + "\n" + Hosts)))
    };

    private void Sign(Door door, DateTimeOffset? end = null) =>
        _Portees.Enregistrer(Scope(door == Door.Files ? "1130" : "1191", ["qemu/104", Kind(door)], end));

    private static PorteePasskey Scope(string code, IReadOnlyList<string> targets, DateTimeOffset? end = null) =>
        new("local", "dc-prod", _Alice.Id, [code], targets, PorteePasskey.NombreLimite, end ?? DateTimeOffset.UtcNow.AddHours(1), null);

    private static DatacenterRecord Datacenter(DatacenterProtection protection = DatacenterProtection.Production) => TestData.Datacenter("dc-prod", protection);

    private ProxmoxClientFactory Factory(DatacenterProtection protection = DatacenterProtection.Production)
    {
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAsync("dc-prod", Arg.Any<CancellationToken>()).Returns(Datacenter(protection));
        return new ProxmoxClientFactory(_Handlers, new ArmingService(_Time, _Settings, _Portees), Substitute.For<ITokenArmingGrants>(), datacenters,
            Substitute.For<IPbsServerRepository>(), _Settings, _Time, NullLoggerFactory.Instance, portees: _Portees, tokenScopes: _TokenScopes);
    }

    private static async Task OpenAsync(ProxmoxClientFactory factory, Door door, AppUser user, DatacenterProtection protection = DatacenterProtection.Production)
    {
        var datacenter = Datacenter(protection);
        OperationScope.Current = door == Door.Files ? "11301.26A-1" : "11911.26A-1";
        switch (door)
        {
            case Door.Screen:
                await factory.CreateWriter(datacenter, user).PostAsync("nodes/pve1/qemu/104/vncproxy", new Dictionary<string, string?> { ["websocket"] = "1" });
                break;
            case Door.Terminal:
                await factory.CreateWriter(datacenter, user).PostAsync("nodes/pve1/qemu/104/termproxy", new Dictionary<string, string?> { ["serial"] = "serial0" });
                break;
            case Door.Files:
                await (await DownloadAsync(factory, user, datacenter)).DisposeAsync();
                break;
            default:
                (await StreamAsync(factory, door, user, datacenter)).Dispose();
                break;
        }
    }

    private static Task<WebSocket> StreamAsync(ProxmoxClientFactory factory, Door door, AppUser? user = null, DatacenterRecord? datacenter = null)
    {
        OperationScope.Current = "11911.26A-1";
        return factory.OpenSessionSocketAsync(datacenter ?? Datacenter(), user ?? _Alice, door == Door.ScreenStream ? NatureFlux.Vnc : NatureFlux.Terminal,
            "nodes/pve1/qemu/104/" + Session, CancellationToken.None);
    }

    private static Task<ProxmoxDownload> DownloadAsync(ProxmoxClientFactory factory, AppUser user, DatacenterRecord datacenter) =>
        factory.CreateWriter(datacenter, user).DownloadAsync("nodes/pve1/storage/pbs/file-restore/download",
            new Dictionary<string, string?> { ["volume"] = Volume, ["filepath"] = Hosts, ["tar"] = "0" }, TimeSpan.FromSeconds(20), CancellationToken.None);

    /// <summary>Fake Proxmox: a UPID to a write, a text to a download.</summary>
    private sealed class Handler(Action opened) : HttpMessageHandler
    {
        public const string Body = "127.0.0.1 localhost";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            opened();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new StringContent(request.Method == HttpMethod.Get ? Body : "{\"data\":\"UPID:pve1:00000001:00000001:00000001:vncproxy:104:root@pam:\"}")
            });
        }
    }
}
