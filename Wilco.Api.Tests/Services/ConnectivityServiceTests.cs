using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Connecteur.Proxmox;
using Wilco.Connecteur.Zone;
using Wilco.Contrats;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Connection badge of a datacenter: never the state of a replaced configuration (changed fingerprint), and default entry points
///     (cluster members by their corosync address) that are silent and degrade nothing.
/// </summary>
[TestFixture]
public sealed class ConnectivityServiceTests
{
    private const string Primary = "https://metz-host3.example.com:8006";
    private const string MemberDoor = "https://172.29.253.9:8006";
    private static readonly DateTimeOffset At0 = new(2026, 11, 7, 11, 0, 0, TimeSpan.Zero);
    private static readonly ConnectivityViewer Infra = new(true, new HashSet<string>(), true);

    private IDatacenterRepository _Datacenters = null!;
    private IPbsServerRepository _PbsServers = null!;
    private IProxmoxClientFactory _Clients = null!;
    private IHubNotifier _Hub = null!;
    private ConnectivityService _Service = null!;

    [SetUp]
    public void SetUp()
    {
        _Datacenters = Substitute.For<IDatacenterRepository>();
        _PbsServers = Substitute.For<IPbsServerRepository>();
        _PbsServers.GetAllAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<DatacenterRecord>>([]));
        _Clients = Substitute.For<IProxmoxClientFactory>();
        _Hub = Substitute.For<IHubNotifier>();
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(HealthSettings.EntryPointProbeSeconds).Returns(5);
        settings.GetInteger(DashboardSettings.PingSlowMs).Returns(60_000);
        _Service = new ConnectivityService(_Datacenters, _PbsServers, _Clients, _Hub, Substitute.For<IAvailabilityService>(),
            settings, TimeProvider.System, NullLogger<ConnectivityService>.Instance);
    }

    [TearDown]
    public void TearDown() => _Service.Dispose();

    [Test]
    public async Task GetAsync_WhenConfigurationChangedSinceLastCheck_ShouldShowUncheckedNotOldState()
    {
        var before = Record(At0);
        Serve(before);
        _Clients.CreateReader(Arg.Any<DatacenterRecord>()).Returns(_ => throw new InvalidOperationException("certificat refusé"));
        await _Service.CheckAllAsync(CancellationToken.None);
        Assert.That((await _Service.GetAsync(Infra, CancellationToken.None)).Single().State, Is.Not.EqualTo(InfraState.Unknown));

        Serve(before with { UpdatedAt = At0.AddMinutes(10) });

        Assert.That((await _Service.GetAsync(Infra, CancellationToken.None)).Single().State, Is.EqualTo(InfraState.Unknown));
    }

    [Test]
    public async Task GetAsync_WhenTheViewerIsNotInfrastructure_ShouldKeepTheStateAndTheCountsOnly()
    {
        var record = Record(At0);
        Serve(record);
        StubReader(record, [new EntryPointProbe(Primary, 0, null) { Version = "9.1.2" }]);
        await _Service.CheckAllAsync(CancellationToken.None);

        var full = (await _Service.GetAsync(Infra, CancellationToken.None)).Single();
        var reduced = (await _Service.GetAsync(new ConnectivityViewer(false, new HashSet<string> { record.Id }, false, PartialOnly: new HashSet<string> { record.Id }), CancellationToken.None)).Single();

        Assert.Multiple(() =>
        {
            Assert.That((full.ClusterName, full.Version), Is.EqualTo(("metz", "9.1.2")));
            Assert.That((reduced.ClusterName, reduced.Version), Is.EqualTo(((string?)null, (string?)null)));
            Assert.That(reduced.NodesOffline, Is.Empty);
            Assert.That((reduced.State, reduced.NodesOnline, reduced.NodesTotal), Is.EqualTo((full.State, full.NodesOnline, full.NodesTotal)));
        });
    }

    [Test]
    public async Task CheckAllAsync_WhenSavedWithSameState_ShouldSignalSoTheGreyCardRefreshes()
    {
        var before = Record(At0);
        Serve(before);
        _Clients.CreateReader(Arg.Any<DatacenterRecord>()).Returns(_ => throw new InvalidOperationException("certificat refusé"));
        await _Service.CheckAllAsync(CancellationToken.None);
        _Hub.ClearReceivedCalls();

        Serve(before with { UpdatedAt = At0.AddMinutes(10) });
        await _Service.CheckAllAsync(CancellationToken.None);

        await _Hub.Received(1).InfraStatusChangedAsync();
    }

    [Test]
    public async Task CheckAllAsync_WhenNothingChanged_ShouldNotSignal()
    {
        Serve(Record(At0));
        _Clients.CreateReader(Arg.Any<DatacenterRecord>()).Returns(_ => throw new InvalidOperationException("certificat refusé"));
        await _Service.CheckAllAsync(CancellationToken.None);
        _Hub.ClearReceivedCalls();

        await _Service.CheckAllAsync(CancellationToken.None);

        await _Hub.DidNotReceive().InfraStatusChangedAsync();
    }

    [Test]
    public async Task CheckAllAsync_WhenAutoMemberDoorNeverAnswers_ShouldStayUpWithoutListingIt()
    {
        var record = Record(At0);
        Serve(record);
        StubReader(record, [new EntryPointProbe(Primary, 0, null, TimeSpan.FromMilliseconds(55)), new EntryPointProbe(MemberDoor, 1, "délai dépassé")]);

        await _Service.CheckAllAsync(CancellationToken.None);
        var status = (await _Service.GetAsync(Infra, CancellationToken.None)).Single();

        Assert.Multiple(() =>
        {
            Assert.That(status.State, Is.EqualTo(InfraState.Up));
            Assert.That(status.Issues, Is.Empty);
            Assert.That(status.Entries, Is.Empty);
        });
    }

    [Test]
    public async Task CheckAllAsync_WhenConfiguredFallbackDoesNotAnswer_ShouldStillBeDegraded()
    {
        var record = Record(At0) with { FallbackUrls = [MemberDoor] };
        Serve(record);
        StubReader(record, [new EntryPointProbe(Primary, 0, null, TimeSpan.FromMilliseconds(55)), new EntryPointProbe(MemberDoor, 1, "délai dépassé")]);

        await _Service.CheckAllAsync(CancellationToken.None);
        var status = (await _Service.GetAsync(Infra, CancellationToken.None)).Single();

        Assert.Multiple(() =>
        {
            Assert.That(status.State, Is.EqualTo(InfraState.Degraded));
            Assert.That(status.Issues.Select(i => i.Kind), Does.Contain(ConnectivityIssueKind.EntriesDown));
            Assert.That(status.Entries, Has.Count.EqualTo(2));
        });
    }

    // Known by the client of the core before the server was given to a module, and never read again since.
    [TestCase(false)]
    [TestCase(true)]
    public async Task CheckAllAsync_WhenTheModuleReadsTheServer_ShouldForgetTheFallbackThatWasInUse(bool byModule)
    {
        var record = Record(At0) with { FallbackUrls = [MemberDoor] };
        Serve(record);
        StubReader(record, [new EntryPointProbe(Primary, 0, null, TimeSpan.FromMilliseconds(55)) { ByModule = byModule }]);
        var known = new EntryFailover([Primary, MemberDoor], TimeProvider.System);
        known.Failed(0, "délai dépassé");
        known.Succeeded(1);
        _Clients.EntryPoints(Arg.Any<DatacenterRecord>()).Returns(known.Snapshot());

        await _Service.CheckAllAsync(CancellationToken.None);
        var status = (await _Service.GetAsync(Infra, CancellationToken.None)).Single();

        Assert.That((status.FallbackInUse, status.ActiveUrl, status.State),
            Is.EqualTo(byModule ? (false, Primary, InfraState.Up) : (true, MemberDoor, InfraState.Degraded)));
    }

    /// <summary>Its entry points are only seen by its connector: its state is what the connector reads, never "unreachable" for want of a probe.</summary>
    [TestCase(EndpointKind.Pve, null, null)]
    [TestCase(EndpointKind.Pbs, null, null)]
    [TestCase(EndpointKind.Pve, 401, ConnectivityIssueKind.TokenRefused)]
    [TestCase(EndpointKind.Pbs, 401, ConnectivityIssueKind.TokenRefused)]
    [TestCase(EndpointKind.Pve, 0, ConnectivityIssueKind.Unreachable)]
    public async Task CheckAllAsync_WhenBehindARemoteConnector_ShouldShowWhatTheConnectorReads(EndpointKind kind, int? refused, ConnectivityIssueKind? issue)
    {
        var record = Record(At0) with { Kind = kind };
        if (kind == EndpointKind.Pve)
            Serve(record);
        else
        {
            _Datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<DatacenterRecord>>([]));
            _PbsServers.GetAllAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<DatacenterRecord>>([record]));
        }

        var connector = Substitute.For<IConnecteurZone>();
        connector.ExecuterAsync(Arg.Any<EnveloppeSignee>(), Arg.Any<Func<HttpContent>?>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var order = Correlation.LireNonVerifie(call.Arg<EnveloppeSignee>())!;
            if (refused == 0)
                return new Resultat(order.Id, StatutResultat.Erreur, CodesTunnel.Absent, null, null, null, null, 0);
            if (refused is { } status)
                throw new ProxmoxTransportException(ApiErrorCodes.ProxmoxError, "no such token", 502, status, null, null);
            using var data = JsonDocument.Parse(((Lecture)order.Corps).Chemin switch
            {
                "version" => """{"version":"9.1.2"}""",
                "cluster/status" => """[{"type":"cluster","name":"metz","quorate":1},{"type":"node","name":"metz-host3","online":1}]""",
                _ => """[{"store":"main"}]"""
            });
            return new Resultat(order.Id, StatutResultat.Ok, null, null, null, data.RootElement.Clone(), null, 1);
        });
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var transport = new TransportDistant(record, connector, new EmetteurOrdres("prod1", new SignataireOrdres("k", key), null!, () => TimeSpan.FromSeconds(60), TimeProvider.System));
        var entries = new EntryFailover([Primary], TimeProvider.System);
        _Clients.CreateReader(Arg.Any<DatacenterRecord>()).Returns(_ => new ProxmoxClient(ProxmoxConnection.From(record), transport, entries, NullLogger.Instance,
            TimeSpan.FromSeconds(5)));
        _Clients.EntryPoints(Arg.Any<DatacenterRecord>()).Returns(entries.Snapshot());

        await _Service.CheckAllAsync(CancellationToken.None);
        var status = (await _Service.GetAsync(Infra, CancellationToken.None)).Single();

        Assert.Multiple(() =>
        {
            Assert.That(status.State, Is.EqualTo(issue is null ? InfraState.Up : InfraState.Down), status.Reason);
            Assert.That(status.Issues.Select(i => (ConnectivityIssueKind?)i.Kind), issue is null ? Is.Empty : Is.EqualTo(new[] { issue }));
            Assert.That(status.Version, Is.EqualTo(issue is null ? "9.1.2" : null));
            Assert.That(status.LatencyMs, issue is null ? Is.Not.Null : Is.Null);
            if (refused == 401)
                Assert.That(status.Reason, Does.Contain("no such token"));
            if (issue is null && kind == EndpointKind.Pbs)
                Assert.That(status.DatastoreCount, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task CheckAllAsync_WhenHealthStaysUnreachableAfterAnOutageThatNoPassSaw_ShouldRerunItAFewTimesAtMost()
    {
        var record = Record(At0);
        Serve(record);
        StubReader(record, [new EntryPointProbe(Primary, 0, null, TimeSpan.FromMilliseconds(20))]);
        var health = Substitute.For<IHealthService>();
        var services = Substitute.For<IServiceProvider>();
        services.GetService(typeof(IHealthService)).Returns(health);
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(HealthSettings.EntryPointProbeSeconds).Returns(5);
        settings.GetInteger(DashboardSettings.PingSlowMs).Returns(60_000);
        using var service = new ConnectivityService(_Datacenters, _PbsServers, _Clients, _Hub, Substitute.For<IAvailabilityService>(),
            settings, TimeProvider.System, NullLogger<ConnectivityService>.Instance, new HealthAfterChange(services));

        await service.CheckAllAsync(CancellationToken.None);
        health.DidNotReceive().RefreshAfterChange(Arg.Any<string>());

        health.UnreachableAt("metz").Returns(At0);
        for (var pass = 0; pass < HealthRefreshRules.MaxReturnRuns + 2; pass++)
            await service.CheckAllAsync(CancellationToken.None);

        health.Received(HealthRefreshRules.MaxReturnRuns).RefreshAfterChange("metz");

        // A failed service, read while its node was starting: its own runs, even with those of "unreachable" used up.
        health.ServiceFailedAt("metz").Returns(At0);
        for (var pass = 0; pass < HealthRefreshRules.MaxReturnRuns + 2; pass++)
            await service.CheckAllAsync(CancellationToken.None);

        health.Received(2 * HealthRefreshRules.MaxReturnRuns).RefreshAfterChange("metz");
    }

    private static DatacenterRecord Record(DateTimeOffset updated) => new()
    {
        Id = "metz", Name = "Metz", ApiUrl = Primary, TokenId = "wilco@pve!wilco", TokenSecret = "s", Kind = EndpointKind.Pve,
        TlsFingerprint = "AA:BB", UpdatedAt = updated
    };

    private void Serve(DatacenterRecord record) =>
        _Datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<DatacenterRecord>>([record]));

    private void StubReader(DatacenterRecord record, IReadOnlyList<EntryPointProbe> probes)
    {
        var transport = new ProbedTransport(probes);
        var urls = probes.Select(p => p.Url).ToList();
        _Clients.CreateReader(Arg.Any<DatacenterRecord>()).Returns(_ => new ProxmoxClient(ProxmoxConnection.From(record), transport,
            new EntryFailover(urls, TimeProvider.System), NullLogger.Instance, TimeSpan.FromSeconds(5)));
        _Clients.EntryPoints(Arg.Any<DatacenterRecord>()).Returns(new EntryFailover(urls, TimeProvider.System).Snapshot());
    }

    /// <summary>Entry nodes probed as given; any read returns a cluster of one online node, with quorum.</summary>
    private sealed class ProbedTransport(IReadOnlyList<EntryPointProbe> probes) : IProxmoxTransport
    {
        public Task<JsonElement> SendAsync(HttpMethod method, string path, IEnumerable<KeyValuePair<string, string?>>? form, Func<HttpContent>? body,
            TimeSpan timeout, CancellationToken ct)
        {
            using var document = JsonDocument.Parse("""{"data":[{"type":"cluster","name":"metz","quorate":1},{"type":"node","name":"metz-host3","online":1}]}""");
            return Task.FromResult(document.RootElement.Clone());
        }

        public Task<ProxmoxDownload> DownloadAsync(string path, IReadOnlyDictionary<string, string?>? query, TimeSpan timeout, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<EntryPointProbe>> ProbeEntryPointsAsync(TimeSpan timeout, CancellationToken ct) => Task.FromResult(probes);
    }
}
