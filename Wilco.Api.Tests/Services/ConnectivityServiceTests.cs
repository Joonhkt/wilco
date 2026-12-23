using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Entities.Models;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Connecteur.Proxmox;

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
    private IProxmoxClientFactory _Clients = null!;
    private IHubNotifier _Hub = null!;
    private ConnectivityService _Service = null!;

    [SetUp]
    public void SetUp()
    {
        _Datacenters = Substitute.For<IDatacenterRepository>();
        var pbs = Substitute.For<IPbsServerRepository>();
        pbs.GetAllAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<DatacenterRecord>>([]));
        _Clients = Substitute.For<IProxmoxClientFactory>();
        _Hub = Substitute.For<IHubNotifier>();
        _Service = new ConnectivityService(_Datacenters, pbs, _Clients, _Hub, Substitute.For<IAvailabilityService>(),
            Substitute.For<ISettingsService>(), TimeProvider.System, NullLogger<ConnectivityService>.Instance);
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
