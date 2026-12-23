using System.Net;
using System.Net.Http.Json;
using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     "Clean up the alerts" and BlueStore's past slow operations (No. 32·91) against the fake Proxmox: 9 OSDs had slow operations
///     (BLUESTORE_SLOW_OP_ALERT), nothing is slow anymore. The cleanup mutes the alert, non-sticky, for the lifetime
///     read on Ceph, audited; a slow operation still in progress (SLOW_OPS) or a code outside the allowlist: refusal, nothing is hidden.
/// </summary>
[TestFixture]
public sealed class CephSlowOpsIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [TearDown]
    public void TearDown() => _Client.Dispose();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task Alerts_WhenTheSlownessIsPast_ShouldListItWithItsOsdsAndTheLifetimeAndKeepTheOtherAlerts()
    {
        var dc = await SetUpAsync();

        var alerts = await GetAsync<CephAlertsDto>($"/api/datacenters/{dc.Id}/ceph/alerts");

        Assert.Multiple(() =>
        {
            Assert.That(alerts.Blocked, Is.Null);
            Assert.That(alerts.CanClean, Is.True, "sans aucun plantage, les lenteurs passées suffisent");
            Assert.That(alerts.Crashes, Is.Empty);
            Assert.That(alerts.SlowOps.Select(c => c.Code), Is.EqualTo(new[] { "BLUESTORE_SLOW_OP_ALERT" }));
            Assert.That(alerts.SlowOps[0].Details, Has.Count.EqualTo(9));
            Assert.That(alerts.MuteSeconds, Is.EqualTo(86_400), "la durée de vie lue sur Ceph");
            Assert.That(alerts.Remaining.Select(c => c.Code), Has.None.EqualTo("BLUESTORE_SLOW_OP_ALERT").And.Contain("POOL_TOO_FEW_PGS"));
            Assert.That(_Factory.FakePveState.CephMutes, Is.Empty, "lecture seule : rien n'est masqué");
        });
    }

    [Test]
    public async Task Clean_ShouldMuteThePastSlownessForTheSettingDurationAndAuditItAndLeaveTheOtherAlerts()
    {
        var dc = await SetUpAsync();
        _Factory.FakePveState.CephSlowOpsLifetime = 7_200; // ignored: the duration comes from the setting
        var alerts = await GetAsync<CephAlertsDto>($"/api/datacenters/{dc.Id}/ceph/alerts");

        var result = await PostAsync<CephAlertsCleanDto>($"/api/datacenters/{dc.Id}/ceph/alerts/clean", new CephAlertsCleanRequest { Codes = [.. alerts.SlowOps.Select(c => c.Code)] });
        var after = await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true");
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.CephEvents}&datacenterId={dc.Id}&pageSize=100");

        Assert.Multiple(() =>
        {
            Assert.That(alerts.MuteSeconds, Is.EqualTo(86_400));
            Assert.That(_Factory.FakePveState.CephMutes, Is.EqualTo(new Dictionary<string, int> { ["BLUESTORE_SLOW_OP_ALERT"] = 86_400 }), "durée du paramètre ceph.evenements.duree-masquage");
            Assert.That(result.Muted, Is.EqualTo(new[] { "BLUESTORE_SLOW_OP_ALERT" }));
            Assert.That(result.MuteSeconds, Is.EqualTo(86_400));
            Assert.That(after.Checks.Single(c => c.Code == "BLUESTORE_SLOW_OP_ALERT").Muted, Is.True, "en sourdine, pas effacée de Ceph");
            Assert.That(result.Remaining.Where(c => !c.Muted).Select(c => c.Code), Is.EqualTo(new[] { "POOL_TOO_FEW_PGS" }), "l'alerte encore active reste, jamais masquée");
            Assert.That(after.Checks.Single(c => c.Code == "POOL_TOO_FEW_PGS").Muted, Is.False);
            Assert.That(audit.Items.Where(e => e.Success).Select(e => e.Details), Has.Some.Contain("BLUESTORE_SLOW_OP_ALERT").And.Some.Contain("1j").And.Some.Contain("osd.0").And.Some.Contain("osd.8"), "armé et audité");
            Assert.That(audit.Items.Select(e => e.OperationNumber).Distinct().Single(), Does.StartWith("3292"), "effacer les événements passés (docs/numeros.md)");
        });
    }

    [Test]
    public async Task Clean_WhenACrashAndPastSlownessAreShown_ShouldArchiveAndMuteInOneGesture()
    {
        var dc = await SetUpAsync(crashes: 2);
        var alerts = await GetAsync<CephAlertsDto>($"/api/datacenters/{dc.Id}/ceph/alerts");

        var result = await PostAsync<CephAlertsCleanDto>($"/api/datacenters/{dc.Id}/ceph/alerts/clean",
            new CephAlertsCleanRequest { Ids = [.. alerts.Crashes.Select(c => c.Id)], Codes = [.. alerts.SlowOps.Select(c => c.Code)] });

        Assert.Multiple(() =>
        {
            Assert.That(alerts.Crashes, Has.Count.EqualTo(2));
            Assert.That(alerts.SlowOps, Has.Count.EqualTo(1));
            Assert.That(result.Archived, Has.Count.EqualTo(2));
            Assert.That(result.Muted, Has.Count.EqualTo(1));
            Assert.That(_Factory.FakePveState.CephCrashesPending, Is.Empty);
            Assert.That(_Factory.FakePveState.CephMutes.Keys, Is.EqualTo(new[] { "BLUESTORE_SLOW_OP_ALERT" }));
        });
    }

    [Test]
    public async Task Alerts_WhenASlownessIsStillActive_ShouldNotOfferToMuteAndKeepBothAlertsShown()
    {
        var dc = await SetUpAsync(slowActive: true);

        var alerts = await GetAsync<CephAlertsDto>($"/api/datacenters/{dc.Id}/ceph/alerts");
        var clean = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/alerts/clean", new CephAlertsCleanRequest { Codes = ["BLUESTORE_SLOW_OP_ALERT"] }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(alerts.SlowOps, Is.Empty);
            Assert.That(alerts.CanClean, Is.False);
            Assert.That(alerts.Blocked, Is.EqualTo("Aucun plantage récent à archiver : Ceph n'en signale pas."));
            Assert.That(alerts.Remaining.Select(c => c.Code), Is.SupersetOf(new[] { "BLUESTORE_SLOW_OP_ALERT", "SLOW_OPS" }), "restent affichées");
            Assert.That(clean.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "lenteur en cours : refus");
            Assert.That(_Factory.FakePveState.CephMutes, Is.Empty);
        });
    }

    [Test]
    public async Task Clean_WhenTheCodeIsNotOnTheWhitelist_ShouldRefuseAndMuteNothing()
    {
        var dc = await SetUpAsync();

        var forged = new[] { "SLOW_OPS", "RECENT_CRASH", "OSD_DOWN", "POOL_TOO_FEW_PGS", "x; reboot", "" };
        var statuses = new List<HttpStatusCode>();
        foreach (var code in forged)
            statuses.Add((await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/alerts/clean", new CephAlertsCleanRequest { Codes = [code] }, ApiFactory.Json)).StatusCode);

        Assert.Multiple(() =>
        {
            Assert.That(statuses, Has.All.EqualTo(HttpStatusCode.Conflict));
            Assert.That(_Factory.FakePveState.CephMutes, Is.Empty);
        });
    }

    [Test]
    public async Task Alerts_WhenTheNodesScriptIsVersion34_ShouldAskForVersion35AndNotMute()
    {
        var dc = await SetUpAsync(scriptVersion: 34);

        var alerts = await GetAsync<CephAlertsDto>($"/api/datacenters/{dc.Id}/ceph/alerts");
        var clean = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/alerts/clean", new CephAlertsCleanRequest { Codes = ["BLUESTORE_SLOW_OP_ALERT"] }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(alerts.CanClean, Is.False);
            Assert.That(alerts.Blocked, Does.Contain("version 35 ou plus").And.Contain("mettez le script à jour"));
            Assert.That(clean.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(_Factory.FakePveState.CephMutes, Is.Empty);
        });
    }

    // ------------------------------------------------------------------ outils

    private async Task<DatacenterDto> SetUpAsync(int scriptVersion = 0, int crashes = 0, bool slowActive = false)
    {
        _Factory = await _Hosts.GetAsync(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await _Factory.InitializeFakePveAsync(o =>
        {
            var healthy = o with { CephRecovery = TimeSpan.Zero, CephFlags = [], CephCrashes = crashes, CephSlowOps = 9, CephSlowActive = slowActive };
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
