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
        var job = await PostAsync<JobDto>(Url(dc.Id, node), new NodeRemovalRequest { Confirm = node, PoweredOff = plan.OffUnproven });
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

    /// <summary>
    ///     Dead node, disks replicated to a node that is still there: wilco does not take the VM over (the script refuses a disk that is not shared), and it
    ///     says so before anything is launched: where the copy is, that what was written since is lost, what to type. Its configuration is never erased.
    /// </summary>
    [TestCase("qemu", TestName = "Remove_WhenTheDeadNodeHasAReplicatedVm_ShouldSayWhereItsCopyIsAndChangeNothing")]
    [TestCase("lxc", TestName = "Remove_WhenTheDeadNodeHasAReplicatedContainer_ShouldSayWhereItsCopyIsAndChangeNothing")]
    public async Task Remove_WhenTheDeadNodeHasAReplicatedGuest_ShouldSayWhereItsCopyIsAndChangeNothing(string type)
    {
        const string node = "pve-node-03";
        var dc = await SetUpAsync(2, null, "pve-node-01", "pve-node-02");
        var guest = Replicated(type, node, "pve-node-02", new FakeReplicationRun(DateTimeOffset.UtcNow.AddMinutes(-10), DateTimeOffset.UtcNow.AddMinutes(-10)));
        _Factory.FakePveState.NodeCommand(node, "shutdown");
        var before = _Factory.FakePveState.GuestsOn(node);

        var plan = (await GetAsync<NodeRemovalPageDto>($"/api/datacenters/{dc.Id}/node-removal?node={node}")).Plan!;
        var refused = await _Client.PostAsJsonAsync(Url(dc.Id, node), new NodeRemovalRequest { Confirm = node, PoweredOff = true });
        var folder = type == "lxc" ? "lxc" : "qemu-server";

        Assert.Multiple(() =>
        {
            Assert.That(plan.Steps.SelectMany(s => new[] { s.Detail, s.Warning }).OfType<string>(), Has.None.Contains(guest.Name), "ni reprise, ni perdue");
            Assert.That(plan.Refusals, Has.One.StartsWith($"{guest.Name} ({guest.VmId}) : ses disques ont une copie sur pve-node-02"), string.Join(" ; ", plan.Refusals));
            Assert.That(plan.Refusals, Has.One.Contains($"mv /etc/pve/nodes/{node}/{folder}/{guest.VmId}.conf /etc/pve/nodes/pve-node-02/{folder}/")
                .And.Contains("est perdu").And.Matches($"(?s){node} est éteint et ne redémarrera pas.*zfs list.*mv /etc/pve").And.Contains($"zfs list -t snapshot -o name,creation | grep -- -{guest.VmId}-"));
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(_Factory.FakePveState.GuestsOn(node), Is.EqualTo(before), "aucune configuration touchée");
        });
    }

    /// <summary>The person has taken the VM over as wilco said: the removal goes to its end, the VM keeps its disks.</summary>
    [Test]
    public async Task Remove_WhenTheReplicatedVmWasTakenOverByHand_ShouldGoToTheEnd()
    {
        const string node = "pve-node-03";
        var dc = await SetUpAsync(2, null, "pve-node-01", "pve-node-02");
        var guest = Replicated("qemu", node, "pve-node-02", new FakeReplicationRun(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
        _Factory.FakePveState.NodeCommand(node, "shutdown");
        _Factory.FakePveState.TakeOverByHand(guest.VmId, "pve-node-02");

        var plan = (await GetAsync<NodeRemovalPageDto>($"/api/datacenters/{dc.Id}/node-removal?node={node}")).Plan!;
        var job = await PostAsync<JobDto>(Url(dc.Id, node), new NodeRemovalRequest { Confirm = node, PoweredOff = plan.OffUnproven });
        var done = await WaitAsync(job.Id);

        Assert.Multiple(() =>
        {
            Assert.That(plan.Refusals, Is.Empty, string.Join(" ; ", plan.Refusals));
            Assert.That(done.State, Is.EqualTo(JobState.Ok), Summary(done));
            Assert.That(_Factory.FakePveState.GuestsOn("pve-node-02"), Does.Contain(guest.VmId));
            Assert.That(_Factory.FakePveState.VolumesOf(guest.VmId), Is.Not.Empty.And.All.StartsWith("pve-node-02/tank:"));
        });
    }

    /// <summary>A copy that wilco cannot vouch for (a disk left out, storage or replications unreadable) is not "no copy": never erased as lost.</summary>
    [TestCase("partial")]
    [TestCase("storage")]
    [TestCase("jobs")]
    public async Task Remove_WhenTheCopyIsDoubtful_ShouldRefuseInsteadOfErasingTheVm(string doubt)
    {
        const string node = "pve-node-03";
        var dc = await SetUpAsync(2, null, "pve-node-01", "pve-node-02");
        var guest = Replicated("qemu", node, "pve-node-02", new FakeReplicationRun(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
        if (doubt == "partial")
            guest.Config["scsi9"] = $"tank:vm-{guest.VmId}-disk-9,replicate=0,size=4G";
        _Factory.FakePveState.NodeCommand(node, "shutdown");
        _Factory.FakePveState.UnreadablePath = doubt switch { "storage" => "/storage/tank/content", "jobs" => "/cluster/replication", _ => null };

        var plan = (await GetAsync<NodeRemovalPageDto>($"/api/datacenters/{dc.Id}/node-removal?node={node}")).Plan!;
        _Factory.FakePveState.UnreadablePath = null;

        Assert.Multiple(() =>
        {
            Assert.That(plan.Steps.Where(s => s.Kind == NodeRemovalStepKind.DropLost).Select(s => s.Warning), Has.None.Contains(guest.Name), "pas « perdue »");
            Assert.That(plan.Refusals, Has.Some.Contains(doubt == "jobs" ? "réplications illisibles" : $"{guest.Name} ({guest.VmId}) : la copie de ses disques sur pve-node-02"),
                string.Join(" ; ", plan.Refusals));
        });
    }

    /// <summary>The only copy is on a node that is off too, and the cluster keeps its quorum: nothing else would stop the removal.</summary>
    [TestCase("qemu")]
    [TestCase("lxc")]
    public async Task Remove_WhenTheNodeOfTheCopyIsOffToo_ShouldWaitInsteadOfErasingTheVm(string type)
    {
        const string node = "pve-node-05";
        const string copy = "pve-node-04";
        var dc = await SetUpAsync(2, o => o with { NodeCount = 5 }, "pve-node-01", "pve-node-02", "pve-node-03");
        var guest = Replicated(type, node, copy, new FakeReplicationRun(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
        _Factory.FakePveState.NodeCommand(node, "shutdown");
        _Factory.FakePveState.NodeCommand(copy, "shutdown");

        var plan = (await GetAsync<NodeRemovalPageDto>($"/api/datacenters/{dc.Id}/node-removal?node={node}")).Plan!;
        var answer = await _Client.PostAsJsonAsync(Url(dc.Id, node), new NodeRemovalRequest { Confirm = node, PoweredOff = true });
        if (answer.IsSuccessStatusCode)
            await WaitAsync((await answer.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!.Data!.Id);

        Assert.Multiple(() =>
        {
            Assert.That(plan.Quorum, Does.Contain("gardé"), "nothing else refuses");
            Assert.That(plan.Steps.Where(s => s.Kind == NodeRemovalStepKind.DropLost).Select(s => s.Warning), Has.None.Contains(guest.Name));
            Assert.That(plan.Refusals, Has.Some.Contains($"{guest.Name} ({guest.VmId}) : la copie de ses disques sur {copy}"), string.Join(" ; ", plan.Refusals));
            Assert.That(_Factory.FakePveState.GuestsOn(node), Does.Contain(guest.VmId), "its configuration is still there");
        });
    }

    /// <summary>A replication that never ran leaves nothing on the target: the VM is lost, and named.</summary>
    [Test]
    public async Task Remove_WhenTheReplicationNeverRan_ShouldNameTheVmAsLost()
    {
        const string node = "pve-node-03";
        var dc = await SetUpAsync(2, null, "pve-node-01", "pve-node-02");
        var guest = Replicated("qemu", node, "pve-node-02", new FakeReplicationRun(null, null));
        _Factory.FakePveState.NodeCommand(node, "shutdown");

        var plan = (await GetAsync<NodeRemovalPageDto>($"/api/datacenters/{dc.Id}/node-removal?node={node}")).Plan!;

        Assert.That(plan.Steps.Single(s => s.Kind == NodeRemovalStepKind.DropLost).Warning, Does.Contain($"{guest.Name} (tank)"));
    }

    /// <summary>A VM or container of the node on ZFS, replicated to <paramref name="target" />.</summary>
    private FakeGuest Replicated(string type, string node, string target, FakeReplicationRun run)
    {
        var state = _Factory.FakePveState;
        state.AddZfsStorage("tank");
        var row = state.Resources().First(r => (string?)r.GetValueOrDefault("type") == type && r.GetValueOrDefault("template") is not 1);
        var guest = state.Guest((string)row["node"]!, type, (int)row["vmid"]!);
        guest.Node = node;
        state.PutDisksOn(guest.VmId, "tank");
        state.SetReplication(guest.VmId, target, run);
        return guest;
    }

    /// <summary>HA not readable at the time of removing a lost VM: the step is refused, otherwise HA would keep looking for a VM without configuration.</summary>
    [Test]
    public async Task Remove_WhenTheHaResourcesAreUnreadable_ShouldKeepTheConfigurationOfTheLostVm()
    {
        const string node = "pve-node-03";
        var dc = await SetUpAsync(2, null, "pve-node-01", "pve-node-02");
        _Factory.FakePveState.NodeCommand(node, "shutdown");

        var plan = (await GetAsync<NodeRemovalPageDto>($"/api/datacenters/{dc.Id}/node-removal?node={node}")).Plan!;
        _Factory.FakePveState.UnreadablePath = "/cluster/ha/resources";
        var job = await PostAsync<JobDto>(Url(dc.Id, node), new NodeRemovalRequest { Confirm = node, PoweredOff = plan.OffUnproven });
        var stopped = await WaitAsync(job.Id);
        var guests = _Factory.FakePveState.GuestsOn(node);
        var nodes = _Factory.FakePveState.ClusterStatus().Where(s => (string?)s["type"] == "node").Select(s => (string?)s["name"]).ToList();
        _Factory.FakePveState.UnreadablePath = null;

        Assert.Multiple(() =>
        {
            Assert.That(plan.Refusals, Is.Empty, string.Join(" ; ", plan.Refusals));
            Assert.That(stopped.State, Is.Not.EqualTo(JobState.Ok), Summary(stopped));
            Assert.That(guests, Does.Contain(111), "configuration de la VM perdue gardée : " + Summary(stopped));
            Assert.That(nodes, Does.Contain(node), "le nœud n'est pas retiré");
            Assert.That(stopped.Steps.Where(s => s.State == JobState.Error).Select(s => $"{s.Label} : {s.Message}"), Has.Some.Contains("(111)").And.Some.Contains("HA illisible"), Summary(stopped));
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
