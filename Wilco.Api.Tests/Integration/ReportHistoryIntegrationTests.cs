using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>Reports in the database: runs written and extended, vulnerabilities tracked (new, fixed), rights per datacenter, purge.</summary>
[TestFixture]
public sealed class ReportHistoryIntegrationTests
{
    private ApiFactory _Factory = null!;
    private ReportHistoryService _History = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakeMetzAsync();
        _History = (ReportHistoryService)_Factory.Services.GetRequiredService<IReportHistory>();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Factory.DisposeAsync();

    private static string NewDatacenter() => "dc-" + Guid.NewGuid().ToString("N")[..8];

    private static ReportRunWrite Run(string dc, int nodes, DateTimeOffset? at = null) => new(ReportHistoryKind.Updates, dc, "Paris", at ?? DateTimeOffset.UtcNow,
        at ?? DateTimeOffset.UtcNow, ReportRunStatus.Ok, new Dictionary<string, int> { ["nodes"] = nodes }, "[]",
        Items: [new ReportRunItemDto { Key = "pve1", Name = "pve1", State = "updates", Count = 3 }]);

    private static readonly IReadOnlyDictionary<string, HashSet<int>> _None = new Dictionary<string, HashSet<int>>();

    [Test]
    public async Task RecordRun_WhenTheSameResultComesTwice_ShouldProlongTheRunThenOpenANewOneOnChange()
    {
        var dc = NewDatacenter();
        _History.RecordRun(Run(dc, 2));
        _History.RecordRun(Run(dc, 2));
        _History.RecordRun(Run(dc, 3));
        await _History.FlushAsync();

        var runs = await _History.GetRunsAsync(ReportHistoryKind.Updates, id => id == dc, CancellationToken.None);
        var detail = await _History.GetRunAsync(runs[^1].Id, id => id == dc, CancellationToken.None);

        Assert.That(runs.Select(r => r.Reads), Is.EqualTo(new[] { 1, 2 }), "le plus récent d'abord");
        Assert.That(runs[0].Counters.Single(c => c.Key == "nodes").Value, Is.EqualTo(3));
        Assert.That(detail!.Items.Single().Count, Is.EqualTo(3));
        Assert.That(_History.LastFailure, Is.Null);
        Assert.That((await _History.LatestSnapshotsAsync(ReportHistoryKind.Updates, CancellationToken.None)).Any(s => s.DatacenterId == dc), Is.True);
    }

    [Test]
    public async Task RecordRun_WhenOnlyTheSnapshotMoves_ShouldProlongTheRunAndKeepTheLatestSnapshot()
    {
        var dc = NewDatacenter();
        _History.RecordRun(Run(dc, 2) with { Snapshot = "{\"memUsed\":1}" });
        _History.RecordRun(Run(dc, 2) with { Snapshot = "{\"memUsed\":2}" });
        await _History.FlushAsync();

        var runs = await _History.GetRunsAsync(ReportHistoryKind.Updates, id => id == dc, CancellationToken.None);
        var latest = (await _History.LatestSnapshotsAsync(ReportHistoryKind.Updates, CancellationToken.None)).Single(s => s.DatacenterId == dc);

        Assert.That(runs.Select(r => r.Reads), Is.EqualTo(new[] { 2 }), "une ligne, prolongée");
        Assert.That(latest.Snapshot, Is.EqualTo("{\"memUsed\":2}"));
    }

    [Test]
    public async Task GetRuns_WhenTheCallerDoesNotReadTheDatacenter_ShouldHideItsRunsAndRefuseTheDetail()
    {
        var dc = NewDatacenter();
        _History.RecordRun(Run(dc, 1));
        await _History.FlushAsync();
        var mine = await _History.GetRunsAsync(ReportHistoryKind.Updates, id => id == dc, CancellationToken.None);

        var hidden = await _History.GetRunsAsync(ReportHistoryKind.Updates, id => id != dc, CancellationToken.None);

        Assert.That(hidden.Any(r => r.DatacenterId == dc), Is.False);
        Assert.That(await _History.GetRunAsync(mine.Single().Id, id => id != dc, CancellationToken.None), Is.Null);
    }

    [Test]
    public async Task RecordVulnerabilities_WhenAFlawDisappearsFromARereadVm_ShouldSayItIsFixedAndKeepTheOthersOpen()
    {
        var dc = NewDatacenter();
        static GuestSoftwareDto Guest(string dc, int vmId, params string[] ids) => new()
        {
            DatacenterId = dc, VmId = vmId, Name = "vm" + vmId,
            Packages = [new PackageDto { Name = "openssl", Version = "3.0", Vulnerabilities = [.. ids.Select(i => new VulnerabilityDto { Id = i, Severity = VulnerabilitySeverity.High })] }]
        };
        static GuestRefDto Ref(string dc, int vmId) => new() { DatacenterId = dc, DatacenterName = "Paris", VmId = vmId, Name = "vm" + vmId };

        _History.RecordVulnerabilities(DateTimeOffset.UtcNow, [(Ref(dc, 101), Guest(dc, 101, "CVE-1", "CVE-2")), (Ref(dc, 102), Guest(dc, 102, "CVE-1"))]);
        await _History.FlushAsync();
        var first = await _History.GetVulnerabilityHistoryAsync(id => id == dc, _None, CancellationToken.None);
        // Second run: VM 101 read again without CVE-2, VM 102 not read again (stopped).
        _History.RecordVulnerabilities(DateTimeOffset.UtcNow, [(Ref(dc, 101), Guest(dc, 101, "CVE-1"))]);
        await _History.FlushAsync();

        var history = await _History.GetVulnerabilityHistoryAsync(id => id == dc, _None, CancellationToken.None);
        var hidden = await _History.GetVulnerabilityHistoryAsync(id => id != dc, _None, CancellationToken.None);
        // Account limited to VM 102 (pool or VM): its vulnerabilities only, never those of 101.
        var scoped = await _History.GetVulnerabilityHistoryAsync(_ => false, new Dictionary<string, HashSet<int>> { [dc] = [102] }, CancellationToken.None);
        var runs = await _History.GetRunsAsync(ReportHistoryKind.Vulnerabilities, id => id == dc, CancellationToken.None);

        Assert.That(first.Open, Has.Count.EqualTo(3));
        Assert.That(history.Open.Select(o => (o.VmId, o.VulnerabilityId)), Is.EquivalentTo(new[] { (101, "CVE-1"), (102, "CVE-1") }));
        Assert.That(history.Fixed.Select(f => (f.VmId, f.VulnerabilityId, f.Cve)), Is.EqualTo(new[] { (101, "CVE-2", (string?)"CVE-2") }));
        Assert.That(history.Open.Single(o => o.VmId == 101).FirstSeen, Is.EqualTo(first.Open.Single(o => o.VmId == 101 && o.VulnerabilityId == "CVE-1").FirstSeen));
        Assert.That(hidden.Open.Any(o => o.DatacenterId == dc) || hidden.Fixed.Any(f => f.DatacenterId == dc), Is.False);
        Assert.That(scoped.Open.Select(o => (o.VmId, o.VulnerabilityId)), Is.EqualTo(new[] { (102, "CVE-1") }));
        Assert.That(scoped.Fixed, Is.Empty, "le correctif de la 101 n'est pas à lui");
        Assert.That(runs.Select(r => r.Counters.Single(c => c.Key == "findings").Value), Is.EqualTo(new[] { 1, 3 }));
    }

    [Test]
    public async Task RecordVulnerabilities_WhenPackagesAreUnreadOrAHostIsRead_ShouldCountOnlyVmsAndNeverSayNoFlaw()
    {
        var dc = NewDatacenter();
        static GuestRefDto Ref(string dc, int vmId, string? node = null) => new() { DatacenterId = dc, DatacenterName = "Paris", VmId = vmId, Name = node ?? "vm" + vmId, Node = node };
        var read = new GuestSoftwareDto { DatacenterId = dc, VmId = 101, Name = "vm101", Packages = [new PackageDto { Name = "openssl", Version = "3.0" }] };
        var unread = new GuestSoftwareDto { DatacenterId = dc, VmId = 102, Name = "vm102", Notice = "Paquets non lus : rpm empêché." };
        var host = new GuestSoftwareDto { DatacenterId = dc, VmId = 0, Name = "pve1", Packages = [new PackageDto { Name = "pve-manager", Version = "9" }] };

        _History.RecordVulnerabilities(DateTimeOffset.UtcNow, [(Ref(dc, 101), read), (Ref(dc, 102), unread), (Ref(dc, 0, "pve1"), host)]);
        await _History.FlushAsync();

        var run = (await _History.GetRunsAsync(ReportHistoryKind.Vulnerabilities, id => id == dc, CancellationToken.None)).Single();
        var detail = await _History.GetRunAsync(run.Id, id => id == dc, CancellationToken.None);
        Assert.That(run.Counters.Single(c => c.Key == "guests").Value, Is.EqualTo(2), "VM seulement : les hôtes ne sont pas des VM du rapport");
        Assert.That(run.Counters.Single(c => c.Key == "unread").Value, Is.EqualTo(1));
        var item = detail!.Items.Single(i => i.Name == "vm102");
        Assert.That((item.State, item.Reason), Is.EqualTo(("unread", "Paquets non lus : rpm empêché.")));
        Assert.That(detail.Items.Single(i => i.Name == "vm101").State, Is.EqualTo("none"));
    }

    [Test]
    public async Task PurgeAsync_WhenRowsAreOlderThanTheCutoff_ShouldRemoveThemAndKeepRecentOnes()
    {
        var old = NewDatacenter();
        var recent = NewDatacenter();
        _History.RecordRun(Run(old, 1, DateTimeOffset.UtcNow.AddDays(-100)));
        _History.RecordRun(Run(recent, 1));
        await _History.FlushAsync();
        var oldId = (await _History.GetRunsAsync(ReportHistoryKind.Updates, id => id == old, CancellationToken.None)).Single().Id;

        var purged = await _History.PurgeAsync(DateTimeOffset.UtcNow.AddDays(-50), CancellationToken.None);

        Assert.That(purged, Is.GreaterThanOrEqualTo(1));
        Assert.That(await _History.GetRunsAsync(ReportHistoryKind.Updates, id => id == old, CancellationToken.None), Is.Empty);
        Assert.That(await _History.GetRunsAsync(ReportHistoryKind.Updates, id => id == recent, CancellationToken.None), Has.Count.EqualTo(1));
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        Assert.That(await db.ReportRunItems.AnyAsync(i => i.RunId == oldId), Is.False, "lignes du run effacées avec lui");
    }

    [Test]
    public async Task GetHistory_WhenCalledOverHttp_ShouldAnswerOkAndUnknownRunNotFound()
    {
        using var client = _Factory.CreateClient();

        var runs = await client.GetAsync("/api/reports/history/updates");
        var vulnerabilities = await client.GetAsync("/api/reports/history/vulnerabilities");
        var missing = await client.GetAsync("/api/reports/history/run/999999999");

        Assert.That(runs.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(vulnerabilities.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(missing.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    [Test]
    public async Task GetRuns_ForVulnerabilitiesKind_ShouldAnswerAListOfRuns()
    {
        using var client = _Factory.CreateClient();

        var runs = await client.GetFromJsonAsync<ApiResponse<IReadOnlyList<ReportRunDto>>>("/api/reports/history/vulnerabilities", ApiFactory.Json);
        var openFixed = await client.GetFromJsonAsync<ApiResponse<VulnerabilityHistoryDto>>("/api/reports/history/vulnerabilities/open-fixed", ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(runs?.Data, Is.Not.Null, "les passages gardés du rapport Failles sont une liste");
            Assert.That(openFixed?.Data, Is.Not.Null, "l'historique des failles ouvertes et corrigées a sa propre adresse");
        });
    }
}
