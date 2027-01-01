using System.Net.WebSockets;
using System.Text.Json;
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
using Wilco.Api.Tunnel;
using Wilco.Connecteur.Proxmox;
using Wilco.Connecteur.Ssh;
using Wilco.Connecteur.Zone.Passkeys;
using Wilco.Contrats;
using Wilco.Contrats.Modules;

namespace Wilco.Api.Tests.Tunnel;

/// <summary>A connector that takes the word of the core: every change is judged here, then told; nothing leaves that the core refuses.</summary>
[TestFixture]
public sealed class ParolesCoeurTests
{
    private const string Id = "prod1";
    private const string Prod = "dc-prod";
    private const string Start = "nodes/pve1/qemu/104/status/start";
    private static readonly AppUser _Alice = new("oid-alice", "alice@example.com", [], null, null);
    private static readonly AppUser _Key = _Alice with { TokenId = 7 };

    private readonly List<Ordre> _Received = [];
    private string _Folder = "";
    private AcInterne _Authority = null!;
    private ISettingsService _Settings = null!;
    private ITokenArmingGrants _Grants = null!;
    private IAuditService _Audit = null!;
    private RegistrePortees _Scopes = null!;
    private ArmingService _Arming = null!;
    private RegistreConnecteurs _Links = null!;
    private ProxmoxClientFactory _Factory = null!;
    private DatacenterProtection _Protection;
    private TunnelPaire? _Pair;
    private CancellationTokenSource _End = null!;

    [SetUp]
    public void SetUp()
    {
        _Received.Clear();
        _Protection = DatacenterProtection.Production;
        _End = new CancellationTokenSource();
        _Folder = Directory.CreateTempSubdirectory("wilco-parole-").FullName;
        _Authority = AcInterne.Creer(DateTimeOffset.UtcNow);
        var file = Path.Combine(_Folder, "connecteurs.json");
        var now = DateTimeOffset.UtcNow;
        File.WriteAllText(file, JsonSerializer.Serialize(new[] { new EnrolementConnecteur(Id, "Prod 1", [Prod], EtatEnrolement.Lie, now, now.AddHours(1), "admin") },
            JsonSerializerOptions.Web));
        _Settings = Substitute.For<ISettingsService>();
        _Settings.GetInteger(SecuritySettings.ArmingMinutes).Returns(30);
        _Settings.GetInteger(ProxmoxSettings.CallTimeoutSeconds).Returns(20);
        _Settings.GetInteger(ZoneSettings.OrderExpirySeconds).Returns(60);
        _Grants = Substitute.For<ITokenArmingGrants>();
        _Audit = Substitute.For<IAuditService>();
        var numbers = 0;
        _Audit.ReserveNumberAsync(Arg.Any<OperationCode>(), Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>())
            .Returns(call => $"{call.Arg<OperationCode>()}1.26A-{++numbers}");
        _Scopes = new RegistrePortees(TimeProvider.System);
        _Arming = new ArmingService(TimeProvider.System, _Settings, _Scopes);
        _Links = new RegistreConnecteurs(TimeProvider.System, NullLoggerFactory.Instance, new PasskeyRemoteRevocationMemory(TimeProvider.System));
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAsync(Prod, Arg.Any<CancellationToken>()).Returns(_ => Datacenter());
        _Factory = new ProxmoxClientFactory(Substitute.For<IProxmoxHttpHandlerFactory>(), _Arming, _Grants, datacenters, Substitute.For<IPbsServerRepository>(), _Settings,
            TimeProvider.System, NullLoggerFactory.Instance, _Audit, portees: _Scopes,
            enrolements: new ServiceEnrolement(_Authority, file, TimeProvider.System, NullLogger<ServiceEnrolement>.Instance), distants: _Links);
        OperationScope.Current = "11111.26A-1";
    }

    [TearDown]
    public async Task TearDown()
    {
        OperationScope.Current = null;
        OperationScope.Direct = null;
        await _End.CancelAsync();
        if (_Pair is not null)
            await _Pair.DisposeAsync();
        _Pair = null;
        _Factory.Dispose();
        _Authority.Dispose();
        _End.Dispose();
        Directory.Delete(_Folder, true);
    }

    [Test]
    public async Task Write_WhenThePersonIsArmed_ShouldTellTheConnectorUntilTheEndOfTheArming()
    {
        await LinkAsync();
        var until = _Arming.Arm(_Alice.Id, Datacenter()).ArmedUntil!.Value;

        await StartAsync(_Alice);
        OperationScope.Current = "11111.26A-2";
        await StartAsync(_Alice);

        var orders = Orders();
        Assert.Multiple(() =>
        {
            Assert.That(orders.Select(o => o.Preuve), Is.All.Null);
            Assert.That(orders[0].Armement, Is.EqualTo(new Proof.Armed(orders[0].Armement!.Arming, _Alice.Id, null, Prod, 100, until.ToUnixTimeSeconds())));
            Assert.That(orders[0].Armement!.Arming, Does.Match("^[0-9a-f]{64}$"));
            Assert.That(orders[1].Armement, Is.EqualTo(orders[0].Armement), "one identifier for the whole arming");
        });
    }

    [Test]
    public async Task Write_WhenAHundredOperationsWereTold_ShouldGiveAnotherIdentifierAndTakeBothBack()
    {
        await LinkAsync();
        _Arming.Arm(_Alice.Id, Datacenter());
        for (var number = 1; number <= ParolesCoeur.OperationsMax + 1; number++)
        {
            OperationScope.Current = $"11111.26A-{number}";
            await StartAsync(_Alice);
        }

        // The last operation goes on under the same identifier.
        await StartAsync(_Alice);
        var told = Orders().Select(o => o.Armement!.Arming).ToList();
        _Arming.Disarm(_Alice.Id, Datacenter());
        await UntilAsync(() => Revoked().Count == 2);

        Assert.Multiple(() =>
        {
            Assert.That(told.GroupBy(a => a).Select(g => g.Count()), Is.EqualTo(new[] { 100, 2 }));
            Assert.That(Revoked(), Is.EquivalentTo(told.Distinct()));
        });
    }

    [Test]
    public async Task Write_WhenNobodyIsArmed_ShouldBeLockedAndNeverLeave()
    {
        await LinkAsync();

        var error = await Assert.ThrowsAsync<ApiException>(() => StartAsync(_Alice));

        Assert.Multiple(() =>
        {
            Assert.That(error!.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
            Assert.That(Orders(), Is.Empty);
        });
    }

    // Another connector refuses a field that it does not know.
    [TestCase(null)]
    [TestCase(Approbations.Passkey)]
    public async Task Write_WhenTheConnectorAsksForAPasskey_ShouldNeverCarryTheWordOfTheCore(string? approval)
    {
        await LinkAsync(approval);
        _Arming.Arm(_Alice.Id, Datacenter());

        await StartAsync(_Alice);

        Assert.That(Orders().Single().Armement, Is.Null);
    }

    [Test]
    public async Task Write_WhenNothingHasToBeArmed_ShouldSayNothing([Values] bool test)
    {
        await LinkAsync();
        _Protection = test ? DatacenterProtection.Test : DatacenterProtection.Production;

        // A console on a production is exempt; everything is on a test.
        await _Factory.CreateWriter(Datacenter(), _Alice).PostAsync(test ? Start : "nodes/pve1/qemu/104/vncproxy", null);

        Assert.That(Orders().Single().Armement, Is.Null);
    }

    [Test]
    public async Task Write_WhenAKeyWasApproved_ShouldGiveEachOrderAnIdentifierOfItsOwn()
    {
        await LinkAsync();
        _Grants.AllowsAsync(_Key, Arg.Any<DatacenterRecord>(), Arg.Any<ProxmoxWrite>(), Arg.Any<CancellationToken>()).Returns(true);

        await StartAsync(_Key);
        await StartAsync(_Key);

        var words = Orders().Select(o => o.Armement!).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(words.Select(w => w.Count), Is.EqualTo(new[] { 1, 1 }));
            Assert.That(words[0].Arming, Is.Not.EqualTo(words[1].Arming));
        });
    }

    // Passkeys are judged here, count included; the connector only hears that a person armed.
    [Test]
    public async Task Write_WhenArmingByPasskeyIsOn_ShouldJudgeTheSignatureHere()
    {
        _Settings.GetBoolean(ZoneSettings.ProductionPasskey).Returns(true);
        await LinkAsync();
        var unsigned = await Assert.ThrowsAsync<ApiException>(() => StartAsync(_Alice));
        Sign("1111", ["qemu/104"], TimeSpan.FromMinutes(5));

        await StartAsync(_Alice);
        await StartAsync(_Alice);
        OperationScope.Current = "11111.26A-2";
        var second = await Assert.ThrowsAsync<ApiException>(() => StartAsync(_Alice));

        var orders = Orders();
        Assert.Multiple(() =>
        {
            Assert.That((unsigned!.Code, second!.Code), Is.EqualTo((ApiErrorCodes.DatacenterLocked, ApiErrorCodes.DatacenterLocked)));
            Assert.That(orders.Select(o => o.Preuve), Is.All.Null);
            Assert.That(orders.Select(o => o.Armement!.Count), Is.EqualTo(new[] { 1, 1 }), "this operation alone, not a hundred");
            Assert.That(orders[1].Armement, Is.EqualTo(orders[0].Armement), "the same operation goes on");
        });
    }

    [Test]
    public async Task Screen_WhenItsSignatureEnds_ShouldCloseThoughTheConnectorKnowsNoSignature()
    {
        _Settings.GetBoolean(ZoneSettings.ProductionPasskey).Returns(true);
        _Settings.GetBoolean(ZoneSettings.ConsolePasskey).Returns(true);
        await LinkAsync();
        OperationScope.Current = "11911.26A-1";
        Sign("1191", ["qemu/104", "open/screen"], TimeSpan.FromSeconds(3));

        using var screen = await _Factory.OpenSessionSocketAsync(Datacenter(), _Alice, NatureFlux.Vnc, "nodes/pve1/qemu/104/vncwebsocket?port=5900&vncticket=PVEVNC%3Aabc",
            CancellationToken.None);
        var end = await screen.ReceiveAsync(new byte[16], CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.That(end.MessageType, Is.EqualTo(WebSocketMessageType.Close));
    }

    // The connector asks for a number, which an action without a job did not have.
    [Test]
    public async Task Write_WhenItHasNoNumber_ShouldTakeTheOneOfAnActionThatSendsIt()
    {
        await LinkAsync();
        _Arming.Arm(_Alice.Id, Datacenter());
        OperationScope.Current = null;
        OperationScope.Direct = new DirectNumbers();

        await StartAsync(_Alice);

        var order = Orders().Single();
        Assert.Multiple(() =>
        {
            Assert.That(order.Emetteur.NumeroOperation, Is.Not.Null);
            Assert.That(JugeGestes.GestesDe(order, ArmementCoeur.EcritureDe(order)), Does.Contain(PorteePasskey.GesteDe(order)));
        });
    }

    [TestCase(Approbations.Coeur, "SHA256:kept")]
    [TestCase(null, null)]
    public async Task NodeCommandAsync_WhenTheConnectorTakesTheWordOfTheCore_ShouldGiveItTheHostKeyKeptHere(string? approval, string? expected)
    {
        await LinkAsync(approval);

        await ReadNodeAsync();

        Assert.That(((CommandeNoeud)Orders().Single().Corps).CleHote, Is.EqualTo(expected));
    }

    /// <summary>The answer of this connector holds no output: only the order counts.</summary>
    private async Task ReadNodeAsync()
    {
        try
        {
            await _Factory.NodeCommandAsync(Datacenter(), AppUser.System, "pve1", "check", new SshNodeTarget("192.0.2.1", "SHA256:kept"), _ => Task.CompletedTask, CancellationToken.None);
        }
        catch (Exception ex) when (ex is ApiException or JsonException or InvalidOperationException)
        {
            TestContext.Out.WriteLine(ex.Message);
        }
    }

    private DatacenterRecord Datacenter() => TestData.Datacenter(Prod, _Protection);

    private void Sign(string gesture, string[] targets, TimeSpan span) =>
        _Scopes.Enregistrer(new PorteePasskey(Id, Prod, _Alice.Id, [gesture], targets, 1, DateTimeOffset.UtcNow + span, null));

    private Task StartAsync(AppUser user) => _Factory.CreateWriter(Datacenter(), user).PostAsync(Start, null);

    private List<Ordre> Orders()
    {
        lock (_Received)
            return [.. _Received.Where(o => o.Corps is not RevoquerPortees)];
    }

    private List<string> Revoked()
    {
        lock (_Received)
            return [.. _Received.Select(o => o.Corps).OfType<RevoquerPortees>().SelectMany(r => r.Portees).Select(p => p.Id).Distinct()];
    }

    /// <summary>A connector that accepts everything, linked.</summary>
    private async Task LinkAsync(string? approval = Approbations.Coeur)
    {
        var pair = _Pair = await TunnelPaire.OuvrirAsync();
        var link = _Links.Obtenir(Id);
        _ = link.ServirAsync(pair.Coeur, TunnelPaire.Bonjour with { Approbation = approval }, _End.Token);
        _ = Task.Run(async () =>
        {
            while (await pair.Connecteur.RecevoirAsync(CancellationToken.None) is { } frame)
            {
                if (frame.Type != TypeTrame.Ordre || SerialisationContrat.LireEnveloppe(frame.Charge.Span) is not { } envelope
                    || Correlation.LireNonVerifie(envelope) is not { } order)
                    continue;
                lock (_Received)
                    _Received.Add(order);
                await pair.Connecteur.EnvoyerAsync(TunnelPaire.TrameResultat(new Resultat(order.Id, StatutResultat.Ok, null, null, null, null, null, 1)), CancellationToken.None);
            }
        });
        await UntilAsync(() => link.Connecte);
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (!condition())
            await Task.Delay(20, limit.Token);
    }
}
