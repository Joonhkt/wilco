using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Settings;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Removing a node from the cluster, end to end against the fake Proxmox (SSH key played by it, Wilco:SimulatedNodeShell): online node
///     with VMs and OSDs, everything done by the job (HA, migrations, Ceph drained, storage.cfg, shutdown, delnode, traces); dead node with one
///     VM on shared storage (recovered) and one on a local disk (lost, named beforehand); refusal when quorum would be lost.
/// </summary>
[TestFixture]
public sealed class NodeRemovalIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [TearDown]
    public void TearDown() => _Client.Dispose();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task Remove_WhenTheNodeIsOnlineWithVmsAndOsds_ShouldDoEverythingInOneJob()
    {
        const string node = "pve-node-04";
        // Seed 1 (Ceph of the scenario) on 4 nodes: 4 OSDs per node, one monitor and one manager on each, pools with 3 copies; healthy Ceph.
        var dc = await SetUpAsync(1, o => o with { NodeCount = 4, CephFlags = [], CephRecovery = TimeSpan.Zero }, "pve-node-01", "pve-node-02", "pve-node-03");
        var before = _Factory.FakePveState.GuestsOn(node);

        var page = await GetAsync<NodeRemovalPageDto>($"/api/datacenters/{dc.Id}/node-removal?node={node}");
        var plan = page.Plan!;
        var wrongName = await _Client.PostAsJsonAsync(Url(dc.Id, node), new NodeRemovalRequest { Confirm = "pve-node-0" }, ApiFactory.Json);
        var job = await PostAsync<JobDto>(Url(dc.Id, node), new NodeRemovalRequest { Confirm = node });
        var done = await WaitAsync(job.Id);
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.NodeRemove}&datacenterId={dc.Id}&pageSize=200");
        var nodes = _Factory.FakePveState.ClusterStatus().Where(s => (string?)s["type"] == "node").Select(s => (string?)s["name"]).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(page.Nodes.Select(n => n.Name), Is.EqualTo(new[] { "pve-node-01", "pve-node-02", "pve-node-03", node }));
            Assert.That(page.Nodes.Single(n => n.Name == node).Osds, Is.EqualTo(4));
            Assert.That(page.Nodes.Single(n => n.Name == node).Guests, Is.EqualTo(before.Count), "tuile : modèles compris, comme « Déplacer les VM »");
            Assert.That(before, Is.Not.Empty, "des VM à déplacer");
            Assert.That(plan.Refusals, Is.Empty, string.Join(" ; ", plan.Refusals));
            Assert.That(plan.Ready, Is.True);
            Assert.That(plan.Steps.Select(s => s.Kind), Is.EqualTo(new[]
            {
                NodeRemovalStepKind.Ha, NodeRemovalStepKind.MoveGuests, NodeRemovalStepKind.Ceph, NodeRemovalStepKind.Config, NodeRemovalStepKind.Shutdown,
                NodeRemovalStepKind.Delnode, NodeRemovalStepKind.Traces
            }));
            Assert.That(plan.Steps.Single(s => s.Kind == NodeRemovalStepKind.Ceph).Detail, Does.StartWith("OSD sortis, rééquilibrage attendu, puis purgés :\nosd.12\nosd.13\nosd.14\nosd.15"));
            Assert.That(plan.Steps.Single(s => s.Kind == NodeRemovalStepKind.Config).Detail, Does.Contain("stockage zfs-nvme retiré"));
            Assert.That(plan.Quorum, Is.EqualTo($"Quorum sans {node} : 3 votes sur 3, gardé."));
            Assert.That(wrongName.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "nom ressaisi faux");
            Assert.That(job.Tool, Is.EqualTo(ToolIds.NodeRemove));
            Assert.That(done.State, Is.EqualTo(JobState.Ok), Summary(done));
            Assert.That(nodes, Is.EquivalentTo(new[] { "pve-node-01", "pve-node-02", "pve-node-03" }), "nœud sorti du cluster");
            Assert.That(before.Select(id => _Factory.FakePveState.GuestsOn("pve-node-01").Concat(_Factory.FakePveState.GuestsOn("pve-node-02"))
                .Concat(_Factory.FakePveState.GuestsOn("pve-node-03")).Contains(id)), Is.All.True, "chaque VM a migré");
            Assert.That(_Factory.FakePveState.CephOsdIds(), Is.EqualTo(Enumerable.Range(0, 12)), "OSD du nœud purgés");
            Assert.That(_Factory.FakePveState.StorageNodes().ContainsKey("zfs-nvme"), Is.False, "stockage limité au nœud retiré");
            Assert.That((string?)_Factory.FakePveState.HaGroups().Single()["nodes"], Does.Not.Contain(node), "sorti du groupe HA");
            Assert.That(audit.Items.Where(a => a.EntityId == node && a.Success), Is.Not.Empty);
            Assert.That(audit.Items.Count(a => a.EntityId == node && !a.Success), Is.EqualTo(1), "seul le nom mal ressaisi, refusé et audité");
            Assert.That(audit.Items.Select(a => a.Details), Has.Some.Contains($"delnode {node}"));
            Assert.That(audit.Items.Select(a => a.Details), Has.Some.Contains($"node-forget {node}"));
        });
    }

    [Test]
    public async Task Remove_WhenTheNodeIsDead_ShouldRecoverSharedVmsAndDropTheLocalOneNamedBeforehand()
    {
        const string node = "pve-node-03";
        var dc = await SetUpAsync(2, null, "pve-node-01", "pve-node-02");
        _Factory.FakePveState.NodeCommand(node, "shutdown");
        var before = _Factory.FakePveState.GuestsOn(node);

        var plan = (await GetAsync<NodeRemovalPageDto>($"/api/datacenters/{dc.Id}/node-removal?node={node}")).Plan!;
        var job = await PostAsync<JobDto>(Url(dc.Id, node), new NodeRemovalRequest { Confirm = node });
        var done = await WaitAsync(job.Id);
        var everywhere = _Factory.FakePveState.GuestsOn("pve-node-01").Concat(_Factory.FakePveState.GuestsOn("pve-node-02")).ToList();
        var nodes = _Factory.FakePveState.ClusterStatus().Where(s => (string?)s["type"] == "node").Select(s => (string?)s["name"]).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(before, Does.Contain(102).And.Contain(111), "102 sur stockage partagé, 111 sur local-lvm");
            Assert.That(plan.Online, Is.False);
            Assert.That(plan.Refusals, Is.Empty, string.Join(" ; ", plan.Refusals));
            Assert.That(plan.Steps.Select(s => s.Kind), Is.EqualTo(new[]
            {
                NodeRemovalStepKind.Ha, NodeRemovalStepKind.RecoverGuests, NodeRemovalStepKind.DropLost, NodeRemovalStepKind.Config, NodeRemovalStepKind.Delnode,
                NodeRemovalStepKind.Traces
            }));
            Assert.That(plan.Steps.Single(s => s.Kind == NodeRemovalStepKind.DropLost).Warning, Does.Contain("old-crm (local-lvm)"), "VM perdue nommée avant");
            Assert.That(done.State, Is.EqualTo(JobState.Ok), Summary(done));
            Assert.That(nodes, Is.EquivalentTo(new[] { "pve-node-01", "pve-node-02" }));
            Assert.That(before.Where(id => id != 111), Is.SubsetOf(everywhere), "VM sur stockage partagé reprises");
            Assert.That(everywhere, Does.Not.Contain(111), "VM sur disque local : configuration supprimée");
        });
    }

    [Test]
    public async Task Remove_WhenTheQuorumWouldBeLost_ShouldRefuseAndLaunchNothing()
    {
        const string node = "pve-node-03";
        var dc = await SetUpAsync(2, null, "pve-node-01", "pve-node-02");
        _Factory.FakePveState.NodeCommand("pve-node-02", "shutdown");

        var plan = (await GetAsync<NodeRemovalPageDto>($"/api/datacenters/{dc.Id}/node-removal?node={node}")).Plan!;
        var refused = await _Client.PostAsJsonAsync(Url(dc.Id, node), new NodeRemovalRequest { Confirm = node }, ApiFactory.Json);
        var body = await refused.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.NodeRemove}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(plan.Ready, Is.False);
            Assert.That(plan.Refusals, Has.Some.StartsWith($"Quorum perdu sans {node}"));
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body?.Error?.Message, Does.Contain("Quorum perdu"));
            Assert.That(_Factory.FakePveState.ClusterStatus().Count(s => (string?)s["type"] == "node"), Is.EqualTo(3), "rien n'est lancé");
            Assert.That(audit.Items.Select(a => (a.EntityId, a.Success)), Is.EqualTo(new[] { (node, false) }), "refus audité");
            Assert.That(audit.Items.Single().Details, Does.Contain("Quorum perdu"));
        });
    }

    // ------------------------------------------------------------------------------------------------

    private static string Url(string dcId, string node) => $"/api/datacenters/{dcId}/node-removal/{node}";

    private static string Summary(JobDto job) =>
        string.Join(" ; ", job.Phases.Where(p => p.Message is not null).Select(p => $"{p.Label} : {p.State} {p.Message}")
            .Concat(job.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}")));

    /// <summary>Fake cluster, test datacenter, check interval of 1 s, SSH key created and tried on the remaining nodes.</summary>
    private async Task<DatacenterDto> SetUpAsync(int seed, Func<FakePveOptions, FakePveOptions>? options, params string[] joined)
    {
        _Factory = await _Hosts.GetAsync(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await _Factory.InitializeFakePveAsync(options, seed: seed);
        _Client = _Factory.CreateClient();
        await ApiFactory.AllowSlowMachineAsync(_Client);
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var saved = await _Client.PutAsJsonAsync($"/api/settings/{MaintenanceSettings.PollSeconds.Key}", new SettingUpdateRequest { Value = "1" });
        Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        foreach (var name in joined)
            Assert.That((await PostAsync<NodeSshTestDto>($"/api/node-ssh/test/{dc.Id}/{name}", new { })).Success, Is.True, name);
        return dc;
    }

    private Task<JobDto> WaitAsync(string id) => _Client.WaitJobAsync(id, 180 * ApiFactory.SlowMachineFactor, j => j.IsFinished || j.State == JobState.Waiting);

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);

    private Task<T> PostAsync<T>(string url, object request) => _Client.PostDataAsync<T>(url, request);
}
