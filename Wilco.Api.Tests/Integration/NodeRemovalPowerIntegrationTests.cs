using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Settings;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Services;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Removing a node, what the cluster's membership does not say: a node seen offline is only removed once nothing answers at its addresses any
///     more (read at the plan, then before its VMs are given to others and before delnode); when nothing can be checked from here, the plan
///     says so and the request must repeat it; an online node is read again as empty before Ceph and before its shutdown.
/// </summary>
[TestFixture]
public sealed class NodeRemovalPowerIntegrationTests
{
    private const string Dead = "pve-node-03";

    /// <summary>Network seen from wilco: the addresses that answer (ping, 8006, 22).</summary>
    private sealed class FakeReach : INodeReachability
    {
        public Func<string, int, bool> Answers { get; set; } = (_, _) => false;

        public Task<ReachResult> PingAsync(string host, TimeSpan timeout, CancellationToken ct) => Task.FromResult(new ReachResult(Answers(host, 0)));

        public Task<ReachResult> ConnectAsync(string host, int port, TimeSpan timeout, CancellationToken ct) => Task.FromResult(new ReachResult(Answers(host, port)));
    }

    private readonly FakeReach _Reach = new();
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp() =>
        _Factory = new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" },
            extraServices: services => services.AddSingleton<INodeReachability>(_Reach));

    [TearDown]
    public void TearDown() => _Client.Dispose();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Factory.DisposeAsync();

    [TestCase(0)]
    [TestCase(22)]
    [TestCase(8006)]
    public async Task Remove_WhenANodeSeenOfflineStillAnswers_ShouldRefuseNameWhatAnsweredAndMoveNothing(int port)
    {
        var dc = await SetUpAsync(2, null, "pve-node-01", "pve-node-02");
        var ip = Ip(Dead);
        _Factory.FakePveState.NodeCommand(Dead, "shutdown");
        _Reach.Answers = (host, p) => !Links(Dead).Contains(host) || (host == ip && p == port);

        var plan = await PlanAsync(dc.Id, Dead);
        var refused = await _Client.PostAsJsonAsync(Url(dc.Id, Dead), new NodeRemovalRequest { Confirm = Dead }, ApiFactory.Json);
        var body = await refused.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(plan.Refusals, Has.Some.Contains(ip), "le plan nomme l'adresse qui répond");
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body?.Error?.Message, Does.Contain(ip));
            Assert.That(_Factory.FakePveState.GuestsOn(Dead), Does.Contain(102).And.Contain(111), "aucune VM reprise ni effacée");
        });
    }

    [TestCase(102)]
    [TestCase(111)]
    public async Task Remove_WhenTheNodeAnswersAgainDuringTheJob_ShouldStopBeforeTheNextWrite(int moved)
    {
        // 102: taken over, then the node answers again: the lost VM keeps its configuration. 111: erased, then it answers: no delnode.
        var dc = await SetUpAsync(2, null, "pve-node-01", "pve-node-02");
        var ip = Ip(Dead);
        _Factory.FakePveState.NodeCommand(Dead, "shutdown");
        _Reach.Answers = (host, _) => !Links(Dead).Contains(host) || (host == ip && !_Factory.FakePveState.GuestsOn(Dead).Contains(moved));

        var job = await PostAsync<JobDto>(Url(dc.Id, Dead), new { Confirm = Dead, PoweredOff = true });
        var done = await WaitAsync(job.Id);

        Assert.Multiple(() =>
        {
            Assert.That(done.Steps.Where(s => s.State == JobState.Error).Select(s => s.Message), Has.Some.Contains(ip), Summary(done));
            Assert.That(NodeNames(), Does.Contain(Dead), "nœud toujours dans le cluster");
            Assert.That(_Factory.FakePveState.GuestsOn(Dead).Contains(111), Is.EqualTo(moved == 102));
        });
    }

    [Test]
    public async Task Remove_WhenNothingCanBeCheckedFromHere_ShouldSayItAndOnlyRunWhenTheRequestRepeatsIt()
    {
        // No answer from the dead node, nor from the online ones: this server does not reach their network, silence proves nothing.
        var dc = await SetUpAsync(2, null, "pve-node-01", "pve-node-02");
        _Factory.FakePveState.NodeCommand(Dead, "shutdown");
        _Reach.Answers = (_, _) => false;

        var plan = await PlanAsync(dc.Id, Dead);
        var refused = await _Client.PostAsJsonAsync(Url(dc.Id, Dead), new { Confirm = Dead }, ApiFactory.Json);
        var untouched = _Factory.FakePveState.GuestsOn(Dead).Contains(102);
        var done = await WaitAsync((await PostAsync<JobDto>(Url(dc.Id, Dead), new { Confirm = Dead, PoweredOff = true })).Id);

        Assert.Multiple(() =>
        {
            Assert.That(plan.Refusals, Is.Empty, string.Join(" ; ", plan.Refusals));
            Assert.That(plan.Steps.Single(s => s.Kind == NodeRemovalStepKind.Delnode).Warning, Does.Contain(Dead).And.Contain("éteint"), "dit dans le plan");
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "demande qui ne reprend pas ce que dit le plan");
            Assert.That(untouched, Is.True);
            Assert.That(done.State, Is.EqualTo(JobState.Ok), Summary(done));
            Assert.That(NodeNames(), Does.Not.Contain(Dead));
        });
    }

    [Test]
    public async Task Remove_WhenTheNodeIsSilentAndTheOthersAnswer_ShouldStillAskThePersonToConfirmItIsOff()
    {
        // Cut from the network, it is as silent as off: its neighbours prove nothing about it.
        var dc = await SetUpAsync(2, null, "pve-node-01", "pve-node-02");
        _Factory.FakePveState.NodeCommand(Dead, "shutdown");
        _Reach.Answers = (host, _) => !Links(Dead).Contains(host);

        var plan = await PlanAsync(dc.Id, Dead);
        var refused = await _Client.PostAsJsonAsync(Url(dc.Id, Dead), new { Confirm = Dead }, ApiFactory.Json);
        var untouched = _Factory.FakePveState.GuestsOn(Dead).Contains(102);
        var done = await WaitAsync((await PostAsync<JobDto>(Url(dc.Id, Dead), new { Confirm = Dead, PoweredOff = true })).Id);

        Assert.Multiple(() =>
        {
            Assert.That(plan.Refusals, Is.Empty, string.Join(" ; ", plan.Refusals));
            Assert.That(plan.OffUnproven, Is.True);
            Assert.That(plan.Steps.Single(s => s.Kind == NodeRemovalStepKind.Delnode).Warning, Does.Contain(Dead));
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(untouched, Is.True);
            Assert.That(done.State, Is.EqualTo(JobState.Ok), Summary(done));
            Assert.That(NodeNames(), Does.Not.Contain(Dead));
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Remove_WhenAVmArrivesOnAnOnlineNodeDuringTheJob_ShouldNotTouchItsOsdsNorShutItDown(bool emptyAtLaunch)
    {
        // Emptied at launch: no "move the VMs" subtask, the VM arrives with the first write (HA), before Ceph. Otherwise: it arrives when the
        // first OSD stops, long after the check of the moves.
        const string node = "pve-node-04";
        var dc = await SetUpAsync(1, o => o with { NodeCount = 4, CephFlags = [], CephRecovery = TimeSpan.Zero }, "pve-node-01", "pve-node-02", "pve-node-03");
        var state = _Factory.FakePveState;
        if (emptyAtLaunch)
            foreach (var id in state.GuestsOn(node))
                Fake(node, id).Node = "pve-node-01";
        var late = Fake("pve-node-01", state.GuestsOn("pve-node-01").First(id => state.RunningGuests().Contains(id)));
        var osds = state.CephOsdIds().Count;
        state.OnWrite = (_, path) =>
        {
            if (path.Contains(emptyAtLaunch ? "/cluster/ha/" : $"/nodes/{node}/ceph/stop", StringComparison.Ordinal))
                late.Node = node;
            return WriteFault.None;
        };
        try
        {
            var done = await WaitAsync((await PostAsync<JobDto>(Url(dc.Id, node), new { Confirm = node })).Id);

            Assert.Multiple(() =>
            {
                Assert.That(done.State, Is.Not.EqualTo(JobState.Ok), Summary(done));
                Assert.That(done.Steps.Where(s => s.State == JobState.Error).Select(s => s.Message), Has.Some.Contains($"({late.VmId})"), Summary(done));
                Assert.That(state.NodeStates().Single(n => n.Name == node).Online, Is.True, "nœud jamais éteint");
                Assert.That(late.Status, Is.EqualTo("running"));
                if (emptyAtLaunch)
                    Assert.That(state.CephOsdIds(), Has.Count.EqualTo(osds), "aucun OSD sorti");
            });
        }
        finally
        {
            state.OnWrite = null;
        }
    }

    [Test]
    public async Task Remove_WhenANetworkChangeIsPendingOnTheOnlineNode_ShouldRefuseAndNameIt()
    {
        var dc = await SetUpAsync(2, null, "pve-node-01", "pve-node-02");
        _Factory.FakePveState.AddPendingNetworkForTest(Dead);

        var plan = await PlanAsync(dc.Id, Dead);
        var refused = await _Client.PostAsJsonAsync(Url(dc.Id, Dead), new NodeRemovalRequest { Confirm = Dead }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(plan.Refusals, Has.Some.Contains("réseau préparé").And.Some.Contains(Dead), string.Join(" ; ", plan.Refusals));
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(NodeNames(), Does.Contain(Dead));
        });
    }

    // ------------------------------------------------------------------------------------------------

    private static string Url(string dcId, string node) => $"/api/datacenters/{dcId}/node-removal/{node}";

    private static string Summary(JobDto job) =>
        string.Join(" ; ", job.Phases.Where(p => p.Message is not null).Select(p => $"{p.Label} : {p.State} {p.Message}")
            .Concat(job.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}")));

    private FakeGuest Fake(string node, int vmId)
    {
        try
        {
            return _Factory.FakePveState.Guest(node, "qemu", vmId);
        }
        catch (FakePveException)
        {
            return _Factory.FakePveState.Guest(node, "lxc", vmId);
        }
    }

    private List<string?> NodeNames() =>
        [.. _Factory.FakePveState.ClusterStatus().Where(s => (string?)s["type"] == "node").Select(s => (string?)s["name"])];

    /// <summary>Addresses of a node, corosync links included.</summary>
    private HashSet<string> Links(string node) =>
        [Ip(node), .. _Factory.FakePveState.CorosyncNodes().Single(n => (string?)n["name"] == node).Where(e => e.Key.StartsWith("ring", StringComparison.Ordinal)).Select(e => (string)e.Value!)];

    private string Ip(string node) => (string)_Factory.FakePveState.ClusterStatus().Single(s => (string?)s["type"] == "node" && (string?)s["name"] == node)["ip"]!;

    private async Task<NodeRemovalPlanDto> PlanAsync(string dcId, string node) =>
        (await _Client.GetDataAsync<NodeRemovalPageDto>($"/api/datacenters/{dcId}/node-removal?node={node}")).Plan!;

    /// <summary>Fake cluster, test datacenter, check interval of 1 s, SSH key created and tried on the remaining nodes.</summary>
    private async Task<DatacenterDto> SetUpAsync(int seed, Func<FakePveOptions, FakePveOptions>? options, params string[] joined)
    {
        await _Factory.ResetAsync();
        await _Factory.InitializeFakePveAsync(options, seed: seed);
        _Reach.Answers = (_, _) => false;
        _Client = _Factory.CreateClient();
        await ApiFactory.AllowSlowMachineAsync(_Client);
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        (await _Client.PutAsJsonAsync($"/api/settings/{MaintenanceSettings.PollSeconds.Key}", new SettingUpdateRequest { Value = "1" })).EnsureSuccessStatusCode();
        (await _Client.PostAsync("/api/node-ssh/key", null)).EnsureSuccessStatusCode();
        foreach (var name in joined)
            Assert.That((await PostAsync<NodeSshTestDto>($"/api/node-ssh/test/{dc.Id}/{name}", new { })).Success, Is.True, name);
        return dc;
    }

    private Task<JobDto> WaitAsync(string id) => _Client.WaitJobAsync(id, 180 * ApiFactory.SlowMachineFactor, j => j.IsFinished || j.State == JobState.Waiting);

    private Task<T> PostAsync<T>(string url, object request) => _Client.PostDataAsync<T>(url, request);
}
