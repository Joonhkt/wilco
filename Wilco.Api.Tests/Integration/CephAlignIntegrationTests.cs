using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     "Align" (Ceph page, No. 32·81) against the fake Proxmox: pve-node-01 runs 19.2.2, the others 19.2.3. The job sets noout, updates
///     the node's Ceph packages by the SSH key, restarts its monitor, its manager then its OSDs one by one, removes noout and checks the version.
/// </summary>
[TestFixture]
public sealed class CephAlignIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [TearDown]
    public void TearDown() => _Client.Dispose();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task Align_WhenOneNodeLagsBehind_ShouldUpgradeItsPackagesThenRestartMonitorManagerAndOsdsInOrder()
    {
        var dc = await SetUpAsync();
        var before = await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true");

        var job = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/align", new CephAlignRequest { Node = "pve-node-01" });
        var done = await WaitAsync(job.Id);
        var after = await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true");
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.CephAlign}&datacenterId={dc.Id}&pageSize=100");
        var restarts = _Factory.FakePveState.CephRestarts;

        Assert.Multiple(() =>
        {
            Assert.That(CephPageRules.Mixed(before.Hosts)!.Behind.Select(b => b.Host), Is.EqualTo(new[] { "pve-node-01" }), "au départ : versions mêlées");
            Assert.That(done.State, Is.EqualTo(JobState.Ok), Steps(done));
            Assert.That(done.Tool, Is.EqualTo(ToolIds.CephAlign));
            Assert.That(done.OperationNumber, Does.StartWith("3281"), "Ceph · mettre à jour (docs/numeros.md)");
            Assert.That(done.Title, Is.EqualTo("Aligner Ceph · pve-node-01"));
            Assert.That(done.Steps.Select(s => s.Label), Is.EqualTo(new[]
            {
                "Maintenance Ceph (noout) le temps de l'opération", "Paquets Ceph de pve-node-01 : 19.2.2 → 19.2.3",
                "Redémarrer mon.pve-node-01", "Redémarrer mgr.pve-node-01", "Redémarrer osd.0", "Redémarrer osd.1", "Redémarrer osd.2", "Redémarrer osd.3",
                "Fin de la maintenance Ceph (noout)", "Contrôle : 19.2.3 partout"
            }));
            Assert.That(_Factory.FakePveState.CephUpgrades, Is.EqualTo(new[] { "pve-node-01" }), "paquets du seul nœud en retard");
            Assert.That(restarts, Is.EqualTo(new[]
            {
                "pve-node-01/mon.pve-node-01", "pve-node-01/mgr.pve-node-01", "pve-node-01/osd.0", "pve-node-01/osd.1", "pve-node-01/osd.2", "pve-node-01/osd.3"
            }), "moniteur, manager, puis les OSD un par un, après les paquets");
            Assert.That(CephPageRules.Mixed(after.Hosts), Is.Null, "plus de versions mêlées");
            Assert.That(after.Flags.Select(f => f.Name), Has.No.Member("noout"), "noout retiré à la fin");
            Assert.That(audit.Items.Where(e => e.Success).Select(e => e.Details),
                Has.Some.EqualTo("noout = 1").And.Some.EqualTo("noout = 0").And.Some.Contains("ceph-upgrade").And.Some.Contains("Redémarrer osd.3"));
            Assert.That(audit.Items.Select(e => e.OperationNumber).Distinct().Single(), Is.EqualTo(done.OperationNumber), "un seul n° pour tout le job");
        });
    }

    [Test]
    public async Task Align_WhenNooutWasAlreadySet_ShouldLeaveItSetAtTheEnd()
    {
        var dc = await SetUpAsync(o => o with { CephFlags = ["noout"] });

        var done = await WaitAsync((await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/align", new CephAlignRequest { Node = "pve-node-01" })).Id);
        var after = await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true");
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.CephAlign}&datacenterId={dc.Id}&pageSize=100");

        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.EqualTo(JobState.Ok), Steps(done));
            Assert.That(after.Flags.Select(f => f.Name), Has.Member("noout"), "posé par quelqu'un d'autre : jamais retiré");
            Assert.That(audit.Items.Select(e => e.Details), Has.None.EqualTo("noout = 0").And.None.EqualTo("noout = 1"));
            Assert.That(CephPageRules.Mixed(after.Hosts), Is.Null);
        });
    }

    [Test]
    public async Task Align_WhenCephIsNotHealthy_ShouldRefuseAuditItAndLaunchNothing()
    {
        var dc = await SetUpAsync(o => o with { CephRecovery = TimeSpan.FromHours(1) });

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/align", new CephAlignRequest { Node = "pve-node-01" }, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        var jobs = await GetAsync<IReadOnlyList<JobDto>>("/api/jobs");
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.CephAlign}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body?.Error?.Message, Does.StartWith("Alignement refusé").And.Contain("groupes de données pas sains"));
            Assert.That(jobs, Is.Empty);
            Assert.That(_Factory.FakePveState.CephUpgrades, Is.Empty, "rien n'est parti sur le nœud");
            Assert.That(audit.Items.Where(e => !e.Success).Select(e => e.Details), Has.Some.Contains("pve-node-01").And.Some.Contains("Alignement refusé"), "refus tracé");
        });
    }

    [Test]
    public async Task Align_WhenTheNodeIsNotBehindOrTheSshKeyIsMissing_ShouldRefuse()
    {
        var dc = await SetUpAsync();
        var current = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/align", new CephAlignRequest { Node = "pve-node-02" }, ApiFactory.Json);
        await _Client.DeleteAsync("/api/node-ssh/key");

        var noKey = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/align", new CephAlignRequest { Node = "pve-node-01" }, ApiFactory.Json);
        var noKeyBody = await noKey.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(current.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "pve-node-02 est déjà à jour");
            Assert.That(noKey.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(noKeyBody?.Error?.Message, Does.Contain("clé SSH"));
            Assert.That(_Factory.FakePveState.CephUpgrades, Is.Empty);
        });
    }

    [Test]
    public async Task Align_WhenNoNodeKnowsTheBootCephCommands_ShouldRefuseBeforeThePackages()
    {
        var dc = await SetUpAsync(o => o with { SshScriptVersion = 71 });

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/align", new CephAlignRequest { Node = "pve-node-01" }, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "accord de Ceph illisible : rien n'est lancé");
            Assert.That(body?.Error?.Message, Does.Contain("Arrêt sûr non vérifié"));
            Assert.That(_Factory.FakePveState.CephUpgrades, Is.Empty, "paquets jamais installés");
        });
    }

    private async Task<DatacenterDto> SetUpAsync(Func<FakePveOptions, FakePveOptions>? variant = null)
    {
        _Factory = await _Hosts.GetAsync(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await _Factory.InitializeFakePveAsync(o =>
        {
            var healthy = o with { CephRecovery = TimeSpan.Zero, CephFlags = [] };
            return variant is null ? healthy : variant(healthy);
        }, seed: 1);
        _Client = _Factory.CreateClient();
        var saved = await _Client.PutAsJsonAsync($"/api/settings/{MaintenanceSettings.PollSeconds.Key}", new SettingUpdateRequest { Value = "1" });
        Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        foreach (var node in new[] { "pve-node-01", "pve-node-02", "pve-node-03" })
            Assert.That((await PostAsync<NodeSshTestDto>($"/api/node-ssh/test/{dc.Id}/{node}", new { })).Success, Is.True, node);
        return dc;
    }

    private static string Steps(JobDto job) => string.Join(" ; ", job.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}"));

    private Task<JobDto> WaitAsync(string id) => _Client.WaitJobAsync(id, 90, j => j.IsFinished || j.Phases.Any(p => p.AwaitingDecision));

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);

    private Task<T> PostAsync<T>(string url, object body) => _Client.PostDataAsync<T>(url, body);
}
