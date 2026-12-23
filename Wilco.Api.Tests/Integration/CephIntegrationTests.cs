using System.Net;
using Entities.Constants;
using Entities.Models;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>Ceph page of the API (status, alerts, capacity, pools, OSD, MON / MGR, PG, flags), PG calculation and health, against the fake Proxmox.</summary>
[TestFixture]
public sealed class CephIntegrationTests
{
    private const long Tib = 1L << 40;

    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;

    // Read-only: one fake cluster for the whole class.
    [OneTimeSetUp]
    public async Task SetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
    }

    [OneTimeTearDown]
    public async Task TearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Overview_ShouldReturnStatusCapacityPoolsOsdsAndMessages()
    {
        var ceph = await GetAsync<CephOverviewDto>($"/api/datacenters/{_Datacenter.Id}/ceph/overview");

        Assert.Multiple(() =>
        {
            Assert.That(ceph.Available, Is.True, ceph.Error);
            Assert.That(ceph.Node, Is.EqualTo("pve-node-01"));
            Assert.That(ceph.Health, Is.EqualTo("HEALTH_WARN"));
            Assert.That(ceph.Checks.Select(c => c.Code), Is.EquivalentTo(new[] { "OSDMAP_FLAGS", "PG_DEGRADED", "POOL_TOO_FEW_PGS", "RECENT_CRASH" }));
            Assert.That(ceph.Checks[^1].Code, Is.EqualTo("RECENT_CRASH"), "en sourdine, a la fin");
            Assert.That(ceph.Checks.Single(c => c.Code == "RECENT_CRASH").Muted, Is.True);
            Assert.That(ceph.Checks.Single(c => c.Code == "PG_DEGRADED").Details, Has.Count.EqualTo(3));
            Assert.That(ceph.Checks.Single(c => c.Code == "POOL_TOO_FEW_PGS").Details.Single(), Does.Contain("ceph-bulk"));

            Assert.That((ceph.Capacity!.Total, ceph.Capacity.Used, ceph.Capacity.Available, ceph.Capacity.Stored),
                Is.EqualTo((63 * Tib, 39 * Tib, 24 * Tib, 13 * Tib)));

            Assert.That(ceph.Pools.Select(p => p.Name), Is.EqualTo(new[] { "ceph-vm", "ceph-bulk", ".mgr" }));
            var bulk = ceph.Pools.Single(p => p.Name == "ceph-bulk");
            Assert.That((bulk.CrushRule, bulk.DeviceClass, bulk.Osds, bulk.PgNumFinal), Is.EqualTo(("replicated_ssd", "ssd", 12, (int?)256)));
            Assert.That((double)bulk.MaxAvailable!.Value, Is.EqualTo(8.0 * Tib).Within(Tib / 1000.0), "MAX AVAIL deduit de %USED");
            Assert.That(bulk.Applications, Is.EqualTo(new[] { "rbd" }));
            Assert.That(ceph.Pools.Single(p => p.Name == ".mgr").System, Is.True);

            Assert.That((ceph.Osds.Total, ceph.Osds.Up, ceph.Osds.In), Is.EqualTo((12, 12, 12)));
            Assert.That(ceph.Hosts.Select(h => h.Name), Is.EqualTo(new[] { "pve-node-01", "pve-node-02", "pve-node-03" }));
            Assert.That(ceph.Hosts.SelectMany(h => h.Osds).All(o => o is { Up: true, In: true, DeviceClass: "ssd", UsedRatio: > 0.5 and < 0.7 }), Is.True);
            Assert.That(ceph.Hosts.SelectMany(h => h.Osds).All(o => o.Pgs > 0 && o.ApplyLatencyMs is not null), Is.True);

            Assert.That(ceph.Monitors.Select(m => m.Name), Is.EqualTo(new[] { "pve-node-01", "pve-node-02", "pve-node-03" }));
            Assert.That(ceph.Monitors.All(m => m.InQuorum && m.Address!.EndsWith(":6789", StringComparison.Ordinal)), Is.True);
            Assert.That((ceph.Managers.Active, ceph.Managers.Standbys.Count), Is.EqualTo(("pve-node-01", 2)));

            Assert.That((ceph.Pgs.Total, ceph.Pgs.Clean), Is.EqualTo((161, 158)));
            Assert.That(ceph.Pgs.RecoveringBytesPerSecond, Is.GreaterThan(0));
            Assert.That(ceph.Pgs.Progress.Single().Message, Does.StartWith("Global Recovery Event"));

            Assert.That(ceph.Flags.Select(f => f.Name), Is.EqualTo(new[] { "noout" }));
            Assert.That(ceph.Versions, Is.EqualTo(new[] { "19.2.2", "19.2.3" }), "le premier nœud attend sa mise à jour de Ceph");
            Assert.That(ceph.Release, Is.EqualTo("squid"));
            Assert.That(ceph.OsdsByRule, Is.True);
            Assert.That(ceph.Unread, Is.Empty);
        });
    }

    [Test]
    public async Task Report_ShouldKeepRealUsageOfPoolWithoutRatioAndWarnAboutStrongIncrease()
    {
        var report = await GetAsync<CephReportDto>($"/api/datacenters/{_Datacenter.Id}/ceph");
        var vm = report.Pools.Single(p => p.Name == "ceph-vm");
        var bulk = report.Pools.Single(p => p.Name == "ceph-bulk");

        Assert.Multiple(() =>
        {
            Assert.That(report.Available, Is.True);
            Assert.That(report.OsdsByRule, Is.True);
            Assert.That(report.Notes, Is.Empty);
            Assert.That(report.HealthChecks, Has.None.Contains("RECENT_CRASH"), "alerte en sourdine");
            Assert.That(vm.DataShare, Is.EqualTo(12.0 / 63).Within(1e-9), "occupation réelle malgré le ratio de ceph-bulk");
            Assert.That(vm.RecommendedPg, Is.EqualTo(64));
            Assert.That(bulk.RecommendedPg, Is.EqualTo(256));
            Assert.That(bulk.Advice, Is.EqualTo(CephPgAdvice.StrongIncrease));
            Assert.That(bulk.PgSteps, Is.EqualTo(new[] { 64, 128, 256 }));
            Assert.That(bulk.BackfillBytes, Is.EqualTo((long)(27 * Tib * 0.875)));
        });
    }

    [Test]
    public async Task Datacenters_ShouldTellWhichDatacentersHaveCeph()
    {
        var list = await GetAsync<IReadOnlyList<CephDatacenterDto>>("/api/ceph/datacenters");
        var entry = list.Single(d => d.Datacenter.Id == _Datacenter.Id);

        Assert.Multiple(() =>
        {
            Assert.That((entry.Installed, entry.Health, entry.Error), Is.EqualTo((true, "HEALTH_WARN", (string?)null)));
            Assert.That((entry.Capacity!.Total, entry.Capacity.Used), Is.EqualTo((63 * Tib, 39 * Tib)));
            Assert.That((entry.Osds!.Total, entry.Osds.Up, entry.Osds.In), Is.EqualTo((12, 12, 12)));
            Assert.That((entry.PgsTotal, entry.PgsClean), Is.EqualTo((161, 158)));
            Assert.That(entry.Alerts, Is.EqualTo(3), "OSDMAP_FLAGS, PG_DEGRADED, POOL_TOO_FEW_PGS ; RECENT_CRASH est en sourdine");
            Assert.That(entry.Flags, Is.EqualTo(new[] { "noout" }));
        });
    }

    [Test]
    public async Task DatacenterNodes_ShouldCarryTheCephSummaryOfTheDatacenterCard()
    {
        var nodes = await GetAsync<DatacenterNodesDto>($"/api/datacenters/{_Datacenter.Id}/nodes");
        var ceph = nodes.Ceph!;

        Assert.Multiple(() =>
        {
            Assert.That((ceph.Datacenter.Id, ceph.Installed, ceph.Health), Is.EqualTo((_Datacenter.Id, true, "HEALTH_WARN")));
            Assert.That(ceph.Capacity!.UsedRatio, Is.EqualTo(39.0 / 63).Within(1e-9));
            Assert.That((ceph.Osds!.Up, ceph.Osds.In, ceph.Osds.Total), Is.EqualTo((12, 12, 12)));
            Assert.That((ceph.PgsClean, ceph.PgsTotal, ceph.Alerts), Is.EqualTo((158, 161, 3)));
            Assert.That(ceph.Flags, Is.EqualTo(new[] { "noout" }));
        });
    }

    [Test]
    public async Task Health_ShouldTurnCephChecksIntoFindingsWithoutDuplicates()
    {
        var report = await GetAsync<HealthReportDto>("/api/health?refresh=true");
        var ceph = report.Findings.Where(f => f.Category == "Ceph" && f.DatacenterName == _Datacenter.Name).ToList();

        Assert.Multiple(() =>
        {
            // Several information items are intended (OSD SED, msgr2 network): we target the rebuild one, outside these two checks.
            Assert.That(ceph.Single(f => f.Severity == HealthSeverity.Info && f.Check != HealthCheckIds.DiskEncryption && f.Check != HealthCheckIds.CephNetworkEncryption).Title,
                Is.EqualTo("Ceph attend avant de reconstruire un disque en panne"));
            var degraded = ceph.Single(f => f.Check == "ceph.pg_degraded");
            Assert.That(degraded.Severity, Is.EqualTo(HealthSeverity.Warning));
            Assert.That(degraded.Detail, Does.Contain("pg 3.1a is active+recovering+degraded"));
            Assert.That(ceph.Select(f => f.Check), Has.Some.EqualTo("ceph.pool_too_few_pgs"));
            Assert.That(ceph.Select(f => f.Title), Has.None.Contains("RECENT_CRASH").And.None.Contains("OSDMAP_FLAGS"));
            // The items of Ceph's own checks (alerts, capacity); the SED item ("OSDs without encryption") and the msgr2 network are counted separately.
            var checks = ceph.Where(f => f.Check != HealthCheckIds.DiskEncryption && f.Check != HealthCheckIds.CephNetworkEncryption).ToList();
            Assert.That(checks, Has.Count.EqualTo(3), "capacité brute à 62 % : sous le seuil de 75 %");
            Assert.That(checks.All(f => f.Link == $"/datacenters/{_Datacenter.Id}?tab=ceph"), Is.True, "onglet Ceph de la fiche du datacenter");
            Assert.That(ceph.Where(f => f.Check == HealthCheckIds.DiskEncryption).Select(f => f.Link), Has.All.EqualTo($"/datacenters/{_Datacenter.Id}?tab=ceph&view=disques"),
                "le point SED ouvre la liste des disques");
            Assert.That(report.Skipped, Has.None.Contains("Ceph"));
        });
    }

    [Test]
    public async Task Overview_WhenRefreshIsFalse_ShouldServeTheLastReadAndTrueShouldReadAgain()
    {
        var read = await GetAsync<CephOverviewDto>($"/api/datacenters/{_Datacenter.Id}/ceph/overview?refresh=true");
        await Task.Delay(20);

        var served = await GetAsync<CephOverviewDto>($"/api/datacenters/{_Datacenter.Id}/ceph/overview?refresh=false");
        var reread = await GetAsync<CephOverviewDto>($"/api/datacenters/{_Datacenter.Id}/ceph/overview?refresh=true");

        Assert.Multiple(() =>
        {
            Assert.That(served.Available, Is.True, served.Error);
            Assert.That(served.CheckedAt, Is.EqualTo(read.CheckedAt), "dernière lecture servie sans relire Ceph");
            Assert.That(reread.CheckedAt, Is.GreaterThan(read.CheckedAt), "« Relire Ceph » relit aussitôt");
        });
    }

    [Test]
    public async Task Overview_WhenUnknownDatacenter_ShouldBeNotFound()
    {
        var response = await _Client.GetAsync("/api/datacenters/inconnu/ceph/overview");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    [Test]
    public async Task Overview_WhenLaboProfileOnly_ShouldBeForbidden()
    {
        await using var labo = new ApiFactory(roles: UserRoles.WilcoLabo, settings: new Dictionary<string, string>
        {
            ["ConnectionStrings:Wilco"] = _Factory.ConnectionString, ["Authentication:DevUser"] = "dev@example.com"
        });
        using var client = labo.CreateClient();

        var overview = await client.GetAsync($"/api/datacenters/{_Datacenter.Id}/ceph/overview");
        var datacenters = await client.GetAsync("/api/ceph/datacenters");

        Assert.Multiple(() =>
        {
            Assert.That(overview.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(datacenters.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);
}
