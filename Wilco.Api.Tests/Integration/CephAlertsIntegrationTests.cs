using System.Net;
using System.Net.Http.Json;
using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Ceph "Clean up the alerts" (No. 32·91) against the fake Proxmox: two daemons crashed yesterday, Ceph is in HEALTH_WARN
///     (RECENT_CRASH). The window first lists the crashes (daemon, node, date) and the alerts that will remain; the cleanup archives those
///     and only those (SSH key, audited); a still active alert (too few PGs) is never hidden.
/// </summary>
[TestFixture]
public sealed class CephAlertsIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [TearDown]
    public void TearDown() => _Client.Dispose();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task Alerts_WhenDaemonsCrashedRecently_ShouldListThemFirstAndKeepTheActiveAlertsWithTheirReason()
    {
        var dc = await SetUpAsync();

        var alerts = await GetAsync<CephAlertsDto>($"/api/datacenters/{dc.Id}/ceph/alerts");
        var overview = await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true");

        Assert.Multiple(() =>
        {
            Assert.That(alerts.Blocked, Is.Null, "rien n'empêche de nettoyer");
            Assert.That(overview.Checks.Select(c => c.Code), Does.Contain("RECENT_CRASH"));
            Assert.That(overview.Health, Is.EqualTo("HEALTH_WARN"));
            Assert.That(alerts.Crashes, Has.Count.EqualTo(2));
            Assert.That(alerts.Crashes.All(c => c.Daemon.StartsWith("osd.", StringComparison.Ordinal) && c.Node.StartsWith("pve-node-", StringComparison.Ordinal) && c.At is not null), Is.True,
                "démon, nœud et date");
            Assert.That(alerts.Crashes[0].At, Is.GreaterThan(alerts.Crashes[1].At!.Value), "du plus récent au plus ancien");
            Assert.That(alerts.CanClean && alerts.Blocked is null, Is.True);
            Assert.That(alerts.Node, Is.Not.Null);
            Assert.That(alerts.Remaining.Select(c => c.Code), Is.EqualTo(new[] { "POOL_TOO_FEW_PGS" }), "l'alerte encore active reste, avec sa raison");
            Assert.That(alerts.Remaining[0].Message, Does.Contain("too few placement groups"));
            Assert.That(_Factory.FakePveState.CephCrashesArchived, Is.Empty, "lecture seule : rien n'est archivé");
        });
    }

    [Test]
    public async Task Clean_ShouldArchiveTheShownCrashesOnlyAuditThemAndLeaveTheActiveAlertsAlone()
    {
        var dc = await SetUpAsync();
        var alerts = await GetAsync<CephAlertsDto>($"/api/datacenters/{dc.Id}/ceph/alerts");
        // A crash happens after the window opened: it was not seen, it is not archived.
        var late = _Factory.FakePveState.AddCephCrash("osd.1", "pve-node-01", DateTimeOffset.UtcNow);

        var result = await PostAsync<CephAlertsCleanDto>($"/api/datacenters/{dc.Id}/ceph/alerts/clean", new CephAlertsCleanRequest { Ids = [.. alerts.Crashes.Select(c => c.Id)] });
        var after = await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true");
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.CephCrash}&datacenterId={dc.Id}&pageSize=100");

        Assert.Multiple(() =>
        {
            Assert.That(result.Archived.Select(c => c.Id), Is.EquivalentTo(alerts.Crashes.Select(c => c.Id)));
            Assert.That(_Factory.FakePveState.CephCrashesArchived, Is.EquivalentTo(alerts.Crashes.Select(c => c.Id)));
            Assert.That(_Factory.FakePveState.CephCrashesPending, Is.EqualTo(new[] { late }), "celui qui n'a pas été vu reste, et l'alerte avec lui");
            Assert.That(after.Checks.Single(c => c.Code == "RECENT_CRASH").Message, Does.StartWith("1 daemons"));
            Assert.That(result.Remaining.Select(c => c.Code), Is.EqualTo(new[] { "POOL_TOO_FEW_PGS" }), "jamais masquée");
            Assert.That(after.Checks.Any(c => c.Code == "POOL_TOO_FEW_PGS"), Is.True);
            Assert.That(audit.Items.Where(e => e.Success).Select(e => e.Details), Has.Some.Contain("2 plantage(s) de démons Ceph archivé(s)"), "armé et audité");
            Assert.That(audit.Items.Select(e => e.OperationNumber).Distinct().Single(), Does.StartWith("3291"), "Ceph · nettoyer les alertes (docs/numeros.md)");
        });
    }

    [Test]
    public async Task Clean_WhenEveryShownCrashIsArchived_ShouldClearTheRecentCrashAlert()
    {
        var dc = await SetUpAsync();
        var alerts = await GetAsync<CephAlertsDto>($"/api/datacenters/{dc.Id}/ceph/alerts");

        await PostAsync<CephAlertsCleanDto>($"/api/datacenters/{dc.Id}/ceph/alerts/clean", new CephAlertsCleanRequest { Ids = [.. alerts.Crashes.Select(c => c.Id)] });
        var after = await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true");
        var again = await GetAsync<CephAlertsDto>($"/api/datacenters/{dc.Id}/ceph/alerts");

        Assert.Multiple(() =>
        {
            Assert.That(after.Checks.Select(c => c.Code), Has.None.EqualTo("RECENT_CRASH"));
            Assert.That(again.Crashes, Is.Empty);
            Assert.That(again.CanClean, Is.False);
            Assert.That(again.Blocked, Is.EqualTo("Aucun plantage récent à archiver : Ceph n'en signale pas."));
        });
    }

    [Test]
    public async Task Clean_WhenNothingShownIsStillThere_ShouldRefuseAndArchiveNothing()
    {
        var dc = await SetUpAsync();

        var empty = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/alerts/clean", new CephAlertsCleanRequest { Ids = [] }, ApiFactory.Json);
        var unknown = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/alerts/clean",
            new CephAlertsCleanRequest { Ids = ["2026-01-01T00:00:00.000000Z_00000000-0000-0000-0000-000000000000"] }, ApiFactory.Json);
        var forged = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/alerts/clean", new CephAlertsCleanRequest { Ids = ["x; rm -rf /"] }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(empty.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(unknown.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(forged.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "un identifiant qui n'est pas dans la liste de Ceph n'est jamais envoyé");
            Assert.That(_Factory.FakePveState.CephCrashesArchived, Is.Empty);
        });
    }

    [Test]
    public async Task Alerts_WhenTheNodesScriptIsTooOld_ShouldSayWhatToDoAndNotOfferTheCleaning()
    {
        var dc = await SetUpAsync(scriptVersion: 30);

        var alerts = await GetAsync<CephAlertsDto>($"/api/datacenters/{dc.Id}/ceph/alerts");
        var clean = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/alerts/clean", new CephAlertsCleanRequest { Ids = ["2026-01-01T00:00:00.000000Z_00000000-0000-0000-0000-000000000000"] }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(alerts.CanClean, Is.False);
            Assert.That(alerts.Blocked, Does.Contain("version 31 ou plus").And.Contain("mettez le script à jour"));
            Assert.That(alerts.Crashes, Is.Empty);
            Assert.That(clean.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(_Factory.FakePveState.CephCrashesArchived, Is.Empty);
        });
    }

    // ------------------------------------------------------------------ outils

    private async Task<DatacenterDto> SetUpAsync(int scriptVersion = 0)
    {
        _Factory = await _Hosts.GetAsync(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await _Factory.InitializeFakePveAsync(o =>
        {
            var healthy = o with { CephRecovery = TimeSpan.Zero, CephFlags = [], CephCrashes = 2 };
            return scriptVersion > 0 ? healthy with { SshScriptVersion = scriptVersion } : healthy;
        }, seed: 1);
        _Client = _Factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        foreach (var node in new[] { "pve-node-01", "pve-node-02", "pve-node-03" })
            Assert.That((await PostAsync<NodeSshTestDto>($"/api/node-ssh/test/{dc.Id}/{node}", new { })).Success, Is.True, node);
        return dc;
    }

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);

    private Task<T> PostAsync<T>(string url, object body) => _Client.PostDataAsync<T>(url, body);
}
