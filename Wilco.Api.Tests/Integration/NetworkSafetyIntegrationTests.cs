using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Settings;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Services;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Network changes that must never leave a node or its VMs cut off, against the fake Proxmox with the maintenance key: SDN not applied over
///     the pending changes of a node, "Align names" guarded by the node timer, stopped cleanly, and never on the bridge of wilco's own VM.
/// </summary>
[TestFixture]
[Category("Integration")]
public sealed partial class NetworkSafetyIntegrationTests
{
    private const string OldBridge = "vmbr7";
    private const string NewBridge = "vmbr1";
    private readonly SharedApiHosts _Hosts = new();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    private async Task<(ApiFactory Factory, HttpClient Client, string DcId)> SetUpAsync(TimeSpan? taskDuration = null)
    {
        var factory = await _Hosts.GetAsync(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await factory.InitializeFakePveAsync(o => o with { TaskDuration = taskDuration ?? o.TaskDuration });
        // A node that carries VMs under HA refuses any change of its network.
        factory.FakePveState.ClearHaForTest();
        var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client);
        Assert.That((await client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        foreach (var (name, _) in factory.FakePveState.NodeStates())
        {
            using var tested = await client.PostAsJsonAsync($"/api/node-ssh/test/{dc.Id}/{name}", new { }, ApiFactory.Json);
            Assert.That((await tested.Content.ReadFromJsonAsync<ApiResponse<NodeSshTestDto>>(ApiFactory.Json))?.Data?.Success, Is.True, name);
        }

        await client.ArmAsync(dc.Id);
        return (factory, client, dc.Id);
    }

    /// <summary>The last node names "vmbr7" the bridge the others name "vmbr1", and a VM is plugged into it.</summary>
    private static (string Node, int VmId) Misname(ApiFactory factory)
    {
        var node = factory.FakePveState.NodeStates().Select(n => n.Name).Order(StringComparer.Ordinal).Last();
        factory.FakePveState.RenameBridgeForTest(node, NewBridge, OldBridge);
        return (node, factory.FakePveState.AttachGuestForTest(node, OldBridge));
    }

    private static Task<HttpResponseMessage> AlignAsync(HttpClient client, string dc, string node) =>
        client.PostAsJsonAsync($"/api/datacenters/{dc}/network-alignment/apply",
            new NetworkAlignmentApplyRequest { Changes = [new NetworkAlignmentPick(node, OldBridge, NewBridge)] }, ApiFactory.Json);

    private static async Task<JobDto> StartedAsync(HttpResponseMessage response)
    {
        using var __ = response;
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), body?.Error?.Message);
        return body!.Data!;
    }

    private static async Task<string> RefusedAsync(HttpResponseMessage response)
    {
        using var __ = response;
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), body?.Error?.Message);
        return body!.Error!.Message;
    }

    private static string Steps(JobDto job) => string.Join(" ; ", job.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}"));

    /// <summary>Waits until a step whose label starts with this text is running.</summary>
    private static Task<JobDto> StepRunningAsync(HttpClient client, string job, string label) =>
        client.PollJobAsync(job, 60, j => j.IsFinished || j.Steps.Any(s => s.State == JobState.Running && s.Label.StartsWith(label, StringComparison.Ordinal)));

    private static string? Net(ApiFactory factory, string node, int vmId) => factory.FakePveState.Guest(node, "qemu", vmId).Config["net1"] as string;

    // ------------------------------------------------------------------ SDN

    [Test]
    public async Task SdnApply_WhenANodeHasPendingNetworkChanges_ShouldRefuseAndNameTheNode()
    {
        var (factory, client, dc) = await SetUpAsync();
        using var _ = client;
        await client.PostDataAsync<OperationResult>($"/api/datacenters/{dc}/sdn/vnets", new SdnVnetRequest { Name = "vlan50", Zone = "vlans", Tag = 50 });
        factory.FakePveState.AddPendingNetworkForTest("pve-node-02");

        var apply = await RefusedAsync(await client.PostAsJsonAsync($"/api/datacenters/{dc}/sdn/apply", new { }, ApiFactory.Json));
        var vnet = await RefusedAsync(await client.PostAsJsonAsync($"/api/datacenters/{dc}/sdn/new-vnet",
            new SdnNewVnetRequest { Zone = "vlans", Vnet = "vnet42", Tag = 42, Cidr = "172.25.42.0/24" }, ApiFactory.Json));

        Assert.Multiple(() =>
        {
            Assert.That(apply, Does.Contain("pve-node-02"));
            Assert.That(vnet, Does.Contain("pve-node-02"));
            Assert.That(factory.FakePveState.HasPendingNetwork("pve-node-02"), Is.True, "le changement de la personne reste en attente");
        });
    }

    [Test]
    public async Task SdnApply_WhenANodeWaitsForKeep_ShouldRefuseAndNameTheNode()
    {
        var (_, client, dc) = await SetUpAsync();
        using var _ = client;
        await client.PostDataAsync<OperationResult>($"/api/datacenters/{dc}/sdn/vnets", new SdnVnetRequest { Name = "vlan50", Zone = "vlans", Tag = 50 });
        var url = $"/api/datacenters/{dc}/nodes/pve-node-01/network-edit";
        await client.PostDataAsync<NodeNetworkStateDto>($"{url}/interfaces", new NodeIfaceEditRequest { Create = true, Kind = NodeIfaceKind.Bridge, Name = "vmbr7", Ports = ["eno4"] });
        var applied = await client.PostDataAsync<NodeNetworkStateDto>($"{url}/apply", new { });
        Assert.That(applied.Guard, Is.Not.Null);

        var refusal = await RefusedAsync(await client.PostAsJsonAsync($"/api/datacenters/{dc}/sdn/apply", new { }, ApiFactory.Json));

        Assert.That(refusal, Does.Contain("pve-node-01"));
    }

    [Test]
    public async Task DeleteVnet_WhenAVmHasACardOnIt_ShouldRefuseAndNameTheVm()
    {
        var (factory, client, dc) = await SetUpAsync();
        using var _ = client;
        await client.PostDataAsync<OperationResult>($"/api/datacenters/{dc}/sdn/vnets", new SdnVnetRequest { Name = "vlan50", Zone = "vlans", Tag = 50 });
        var vmId = factory.FakePveState.AttachGuestForTest("pve-node-01", "vlan50");

        var refusal = await RefusedAsync(await client.PostAsJsonAsync($"/api/datacenters/{dc}/sdn/vnets/vlan50/delete", new SdnDeleteRequest { Confirm = "vlan50" }, ApiFactory.Json));

        Assert.That(refusal, Does.Contain(vmId.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }

    // ------------------------------------------------------------------ "Align names"

    [Test]
    public async Task Align_WhenApplied_ShouldArmTheNodeTimerThenKeep()
    {
        var (factory, client, dc) = await SetUpAsync(TimeSpan.FromSeconds(2));
        using var _ = client;
        var (node, vmId) = Misname(factory);

        var job = await StartedAsync(await AlignAsync(client, dc, node));
        await StepRunningAsync(client, job.Id, "Appliquer le réseau");
        // The timer is set over SSH at the start of this step: on a busy machine the step is seen running a little before it.
        for (var i = 0; i < 200 && !factory.FakePveState.HasNetGuard(node); i++)
            await Task.Delay(50);
        var guarded = factory.FakePveState.HasNetGuard(node);
        var done = await client.PollJobAsync(job.Id, 60);

        Assert.Multiple(() =>
        {
            Assert.That(guarded, Is.True, "retour automatique posé avant d'appliquer");
            Assert.That(done.State, Is.EqualTo(JobState.Ok), Steps(done));
            Assert.That(factory.FakePveState.HasNetGuard(node), Is.False, "gardé une fois le nœud joint");
            Assert.That(Net(factory, node, vmId), Does.Contain($"bridge={NewBridge}"));
        });
    }

    [Test]
    public async Task Align_WhenTheNodeIsCutByTheChange_ShouldNotRewireAndLetTheTimerBringTheBridgeBack()
    {
        var (factory, client, dc) = await SetUpAsync();
        using var _ = client;
        var (node, vmId) = Misname(factory);
        factory.FakePveState.NetworkCutsAccess.Add(node);

        var job = await StartedAsync(await AlignAsync(client, dc, node));
        var done = await client.PollJobAsync(job.Id, 60, j => j.IsFinished || j.Phases.Any(p => p.AwaitingDecision));
        factory.FakePveState.ExpireNetGuardForTest(node);

        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.Not.EqualTo(JobState.Ok), Steps(done));
            Assert.That(factory.FakePveState.Network(node).Select(i => i["iface"]), Does.Contain(OldBridge).And.Not.Contain(NewBridge));
            Assert.That(Net(factory, node, vmId), Does.Contain($"bridge={OldBridge}"), "carte jamais laissée sur un pont absent");
        });
    }

    [TestCase(5, "Le nœud remet seul l'ancienne configuration")]
    [TestCase(6, "pas encore en service")]
    public async Task Align_WhenTheNodeIsStillPuttingItsNetworkBack_ShouldWriteNothingOnTheBridges(int exit, string said)
    {
        var (factory, client, dc) = await SetUpAsync();
        using var _ = client;
        var (node, _) = Misname(factory);
        factory.FakePveState.FailNetworkApply.Add(node);
        factory.FakePveState.SshAnswers[(node, "net-revert")] = () => new FakeShellAnswer(exit, []);

        var job = await StartedAsync(await AlignAsync(client, dc, node));
        var done = await client.PollJobAsync(job.Id, 60, j => j.IsFinished || j.Phases.Any(p => p.AwaitingDecision));

        Assert.Multiple(() =>
        {
            Assert.That(Steps(done), Does.Contain(said));
            Assert.That(factory.FakePveState.Network(node).Select(i => i["iface"]), Does.Contain(NewBridge).And.Not.Contain(OldBridge),
                "ponts laissés au nœud, qui remet son fichier");
            Assert.That(factory.FakePveState.HasPendingNetwork(node), Is.False);
        });
    }

    [Test]
    public async Task Align_WhenATimerAlreadyRunsOnTheNode_ShouldApplyNothing()
    {
        var (factory, client, dc) = await SetUpAsync();
        using var _ = client;
        var (node, vmId) = Misname(factory);
        // A timer set before a restart of wilco: known only to the node.
        factory.FakePveState.AddPendingNetworkForTest(node);
        factory.FakePveState.NetGuardSsh(node, "net-guard 600");
        factory.FakePveState.NetworkApply(node);

        var job = await StartedAsync(await AlignAsync(client, dc, node));
        var done = await client.PollJobAsync(job.Id, 60, j => j.IsFinished || j.Phases.Any(p => p.AwaitingDecision));

        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.Not.EqualTo(JobState.Ok), Steps(done));
            Assert.That(factory.FakePveState.Network(node).Select(i => i["iface"]), Does.Contain(OldBridge).And.Not.Contain(NewBridge));
            Assert.That(factory.FakePveState.HasPendingNetwork(node), Is.False, "rien ne reste en attente");
            Assert.That(factory.FakePveState.HasNetGuard(node), Is.True, "la minuterie de l'autre changement n'est pas touchée");
            Assert.That(Net(factory, node, vmId), Does.Contain($"bridge={OldBridge}"));
        });
    }

    [Test]
    public async Task Align_WhenStoppedWhileApplying_ShouldStillRewireTheCards()
    {
        var (factory, client, dc) = await SetUpAsync(TimeSpan.FromSeconds(3));
        using var _ = client;
        var (node, vmId) = Misname(factory);

        var job = await StartedAsync(await AlignAsync(client, dc, node));
        await StepRunningAsync(client, job.Id, "Appliquer le réseau");
        using var stop = await client.PostAsJsonAsync($"/api/jobs/{job.Id}/cancel", new { }, ApiFactory.Json);
        var done = await client.PollJobAsync(job.Id, 60);

        Assert.Multiple(() =>
        {
            Assert.That(stop.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(factory.FakePveState.Network(node).Select(i => i["iface"]), Does.Contain(NewBridge), Steps(done));
            Assert.That(Net(factory, node, vmId), Does.Contain($"bridge={NewBridge}"), "aucune VM laissée sur un pont qui n'existe plus");
            Assert.That(factory.FakePveState.HasNetGuard(node), Is.False);
        });
    }

    [Test]
    public async Task Align_WhenStoppedWhilePreparing_ShouldLeaveNothingPending()
    {
        var (factory, client, dc) = await SetUpAsync();
        using var _ = client;
        var (node, _) = Misname(factory);

        // Held between the removal of the old bridge and the creation of the new one: the stop arrives before "Apply".
        var hold = factory.FakePveState.NetworkCreateHold = new FakeCorosyncHold(node);
        var job = await StartedAsync(await AlignAsync(client, dc, node));
        try
        {
            await hold.Arrived.WaitAsync(TimeSpan.FromSeconds(60));
            Assert.That(factory.FakePveState.HasPendingNetwork(node), Is.True);
            using var stop = await client.PostAsJsonAsync($"/api/jobs/{job.Id}/cancel", new { }, ApiFactory.Json);
            Assert.That(stop.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }
        finally
        {
            hold.Release();
        }

        var done = await client.PollJobAsync(job.Id, 60);

        Assert.Multiple(() =>
        {
            Assert.That(factory.FakePveState.HasPendingNetwork(node), Is.False, Steps(done));
            Assert.That(factory.FakePveState.Network(node).Select(i => i["iface"]), Does.Contain(OldBridge));
        });
    }

    [Test]
    public async Task Align_WhenAVmArrivesAfterThePlan_ShouldRewireItToo()
    {
        var (factory, client, dc) = await SetUpAsync(TimeSpan.FromSeconds(3));
        using var _ = client;
        var (node, vmId) = Misname(factory);
        var inventory = factory.Services.GetRequiredService<IInventoryService>();
        var lateId = (await inventory.GetGuestsAsync(await inventory.GetDatacenterAsync(dc, CancellationToken.None), CancellationToken.None))
            .First(g => g.Node == node && g.Type == GuestType.Qemu && !g.IsTemplate && g.VmId != vmId).VmId;

        var job = await StartedAsync(await AlignAsync(client, dc, node));
        await StepRunningAsync(client, job.Id, "Appliquer le réseau");
        factory.FakePveState.Guest(node, "qemu", lateId).Config["net1"] = $"virtio=BC:24:11:EE:EE:02,bridge={OldBridge}";
        var done = await client.PollJobAsync(job.Id, 60);

        Assert.That(Net(factory, node, lateId), Does.Contain($"bridge={NewBridge}"), Steps(done));
    }

    [Test]
    public async Task Align_WhenTheBridgeCarriesTheVmOfWilco_ShouldExcludeIt()
    {
        var (factory, client, dc) = await SetUpAsync();
        using var _ = client;
        var (node, vmId) = Misname(factory);
        var network = factory.Services.GetRequiredService<INetworkService>();
        await network.RefreshAllAsync(CancellationToken.None);
        var address = network.LatestGuestIps(dc).First(g => g.VmId == vmId).Ips[0];
        await factory.Services.GetRequiredService<ISettingsService>().SetAsync(ServicesSettings.LinksWilcoAddress.Key, address, AppUser.System, CancellationToken.None);

        var proposal = await client.GetDataAsync<NetworkAlignmentDto>($"/api/datacenters/{dc}/network-alignment");
        var refusal = await RefusedAsync(await AlignAsync(client, dc, node));

        Assert.Multiple(() =>
        {
            Assert.That(proposal.Changes.Single().Excluded, Does.Contain("wilco"));
            Assert.That(refusal, Does.Contain("wilco"));
        });
    }

    // ------------------------------------------------------------------ network of a node

    [Test]
    public async Task NodeApply_WhenTheAnswerIsLost_ShouldLeaveTheNodeTimerRunning()
    {
        var (factory, client, dc) = await SetUpAsync();
        using var _ = client;
        const string node = "pve-node-01";
        var url = $"/api/datacenters/{dc}/nodes/{node}/network-edit";
        await client.PostDataAsync<NodeNetworkStateDto>($"{url}/interfaces", new NodeIfaceEditRequest { Create = true, Kind = NodeIfaceKind.Bridge, Name = "vmbr7", Ports = ["eno4"] });
        factory.FakePveState.LoseNetworkApplyAnswer.Add(node);

        var message = await RefusedAsync(await client.PostAsJsonAsync($"{url}/apply", new { }, ApiFactory.Json));
        var early = await RefusedAsync(await client.PostAsJsonAsync($"{url}/keep", new { }, ApiFactory.Json));
        var guarded = factory.FakePveState.HasNetGuard(node);
        // The node finishes the change: nothing pending any more, "Keep" is accepted.
        factory.FakePveState.NetworkApply(node);
        var kept = await client.PostDataAsync<NodeNetworkStateDto>($"{url}/keep", new { });

        Assert.Multiple(() =>
        {
            Assert.That(guarded, Is.True, "Proxmox peut encore appliquer : la minuterie reste");
            Assert.That(message, Does.Not.Contain("Rien n'est appliqué"));
            Assert.That(early, Does.Contain(node));
            Assert.That(kept.Guard, Is.Null);
            Assert.That(factory.FakePveState.HasNetGuard(node), Is.False);
        });
    }
}
