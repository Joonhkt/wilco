using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>"Keep" and "Revert" while a reload runs, SDN changes nobody saw, networks and VMs of the nodes that the SDN would cut.</summary>
public sealed partial class NetworkSafetyIntegrationTests
{
    private const string Node = "pve-node-01";

    private static string Edit(string dc, string node = Node) => $"/api/datacenters/{dc}/nodes/{node}/network-edit";

    private static readonly NodeIfaceEditRequest _Added = new() { Create = true, Kind = NodeIfaceKind.Bridge, Name = "vmbr7", Ports = ["eno4"] };

    private static async Task<string> NetworkOfAsync(HttpClient client, string dc) =>
        (await client.GetDataAsync<NodeNetworkStateDto>(Edit(dc))).Interfaces.Single(i => i.Name == "vmbr0").Cidr!;

    // ------------------------------------------------------------------ "Keep" and "Revert"

    [Test]
    public async Task KeepAndRevert_WhenTheReloadStillRuns_ShouldRefuseAndLeaveTheNodeTimer()
    {
        var (factory, client, dc) = await SetUpAsync(TimeSpan.FromSeconds(5));
        using var _ = client;
        await client.PostDataAsync<NodeNetworkStateDto>($"{Edit(dc)}/interfaces", _Added);

        var applying = client.PostAsJsonAsync($"{Edit(dc)}/apply", new { }, ApiFactory.Json);
        for (var i = 0; i < 100 && !(factory.FakePveState.HasNetGuard(Node) && !factory.FakePveState.HasPendingNetwork(Node)); i++)
            await Task.Delay(50);
        await RefusedAsync(await client.PostAsJsonAsync($"{Edit(dc)}/keep", new { }, ApiFactory.Json));
        await RefusedAsync(await client.PostAsJsonAsync($"{Edit(dc)}/revert", new { }, ApiFactory.Json));
        var guarded = factory.FakePveState.HasNetGuard(Node);
        using var applied = await applying;
        var kept = await client.PostDataAsync<NodeNetworkStateDto>($"{Edit(dc)}/keep", new { });

        Assert.Multiple(() =>
        {
            Assert.That(guarded, Is.True, "le retour automatique court encore pendant le rechargement");
            Assert.That(applied.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(kept.Guard, Is.Null, "gardé une fois le rechargement fini");
            Assert.That(factory.FakePveState.HasNetGuard(Node), Is.False);
        });
    }

    [Test]
    public async Task Keep_WhenTheClusterCannotBeReadAnyMore_ShouldRefuseAndLeaveTheNodeTimer()
    {
        var (factory, client, dc) = await SetUpAsync();
        using var _ = client;
        await client.PostDataAsync<NodeNetworkStateDto>($"{Edit(dc)}/interfaces", _Added);
        await client.PostDataAsync<NodeNetworkStateDto>($"{Edit(dc)}/apply", new { });

        factory.FakePveState.UnreadablePath = "/cluster/status";
        await RefusedAsync(await client.PostAsJsonAsync($"{Edit(dc)}/keep", new { }, ApiFactory.Json));
        factory.FakePveState.UnreadablePath = null;

        Assert.That(factory.FakePveState.HasNetGuard(Node), Is.True);
    }

    [Test]
    public async Task NetworkChangedElsewhere_WhenAnotherNodeWaitsForKeep_ShouldRefuseAndOtherwiseCountAsRunning()
    {
        var (factory, client, dc) = await SetUpAsync();
        using var _ = client;
        var service = factory.Services.GetRequiredService<INodeNetworkEditService>();
        await client.PostDataAsync<NodeNetworkStateDto>($"{Edit(dc)}/interfaces", _Added);
        await client.PostDataAsync<NodeNetworkStateDto>($"{Edit(dc)}/apply", new { });
        var ran = false;

        // What the MTU fix of Health goes through, with its own timer on the node.
        Task Alone(Func<Action, Task> change) => service.AloneAsync(dc, "pve-node-02", AppUser.System, 90, "vmbr1", change, CancellationToken.None);
        await Assert.ThrowsAsync<ApiException>(() => Alone(_ =>
        {
            ran = true;
            return Task.CompletedTask;
        }));
        await client.PostDataAsync<NodeNetworkStateDto>($"{Edit(dc)}/keep", new { });
        IReadOnlyList<string> during = [];
        await Alone(async _ =>
        {
            during = service.GuardedNodes(dc);
            await RefusedAsync(await client.PostAsJsonAsync($"/api/datacenters/{dc}/sdn/apply", new { }, ApiFactory.Json));
        });

        Assert.Multiple(() =>
        {
            Assert.That(ran, Is.False, "un nœud à la fois");
            Assert.That(during, Is.EqualTo(new[] { "pve-node-02" }), "vu des autres opérations réseau");
            Assert.That(service.GuardedNodes(dc), Is.Empty);
        });
    }

    // ------------------------------------------------------------------ nothing unread, nothing unseen

    [Test]
    public async Task Save_WhenTheClusterAddressesCannotBeRead_ShouldRefuse()
    {
        var (factory, client, dc) = await SetUpAsync();
        using var _ = client;

        factory.FakePveState.UnreadablePath = "/cluster/status";
        await RefusedAsync(await client.PostAsJsonAsync($"{Edit(dc)}/interfaces", _Added, ApiFactory.Json));
        factory.FakePveState.UnreadablePath = null;

        Assert.That(factory.FakePveState.HasPendingNetwork(Node), Is.False);
    }

    [Test]
    public async Task Delete_WhenTheCardsOfAVmCannotBeRead_ShouldRefuseAndNameIt()
    {
        var (factory, client, dc) = await SetUpAsync();
        using var _ = client;
        await client.PostDataAsync<NodeNetworkStateDto>($"{Edit(dc)}/interfaces", _Added);
        await client.PostDataAsync<NodeNetworkStateDto>($"{Edit(dc)}/apply", new { });
        await client.PostDataAsync<NodeNetworkStateDto>($"{Edit(dc)}/keep", new { });
        var vmId = factory.FakePveState.AttachGuestForTest(Node, "vmbr7");

        factory.FakePveState.UnreadablePath = $"/qemu/{vmId}/config";
        var refusal = await RefusedAsync(await client.DeleteAsync($"{Edit(dc)}/interfaces/vmbr7"));
        factory.FakePveState.UnreadablePath = null;

        Assert.Multiple(() =>
        {
            Assert.That(refusal, Does.Contain($"{vmId}"));
            Assert.That(factory.FakePveState.HasPendingNetwork(Node), Is.False);
        });
    }

    [Test]
    public async Task Cancel_WhenAnotherChangeWasSavedSinceTheWindow_ShouldRefuse()
    {
        var (factory, client, dc) = await SetUpAsync();
        using var _ = client;
        var seen = await client.PostDataAsync<NodeNetworkStateDto>($"{Edit(dc)}/interfaces", _Added);
        await client.PostDataAsync<NodeNetworkStateDto>($"{Edit(dc)}/interfaces", new NodeIfaceEditRequest { Create = true, Kind = NodeIfaceKind.Bridge, Name = "vmbr8" });

        await RefusedAsync(await client.PostAsJsonAsync($"{Edit(dc)}/cancel", new { shown = seen.Changes }, ApiFactory.Json));

        Assert.That(factory.FakePveState.HasPendingNetwork(Node), Is.True);
    }

    [Test]
    public async Task Align_WhenTheCardsOfAVmCannotBeRead_ShouldRefuseAndNameIt()
    {
        var (factory, client, dc) = await SetUpAsync();
        using var _ = client;
        var (node, vmId) = Misname(factory);

        factory.FakePveState.UnreadablePath = $"/qemu/{vmId}/config";
        var refusal = await RefusedAsync(await AlignAsync(client, dc, node));
        factory.FakePveState.UnreadablePath = null;

        Assert.That(refusal, Does.Contain($"{vmId}"));
    }

    // ------------------------------------------------------------------ SDN

    [Test]
    public async Task NewVnet_WhenAnotherSdnChangeIsPending_ShouldRefuseAndNameIt()
    {
        var (_, client, dc) = await SetUpAsync();
        using var _ = client;
        await client.PostDataAsync<OperationResult>($"/api/datacenters/{dc}/sdn/vnets", new SdnVnetRequest { Name = "vlan50", Zone = "vlans", Tag = 50 });

        var refusal = await RefusedAsync(await client.PostAsJsonAsync($"/api/datacenters/{dc}/sdn/new-vnet",
            new SdnNewVnetRequest { Zone = "vlans", Vnet = "vnet42", Tag = 42, Cidr = "172.25.42.0/24" }, ApiFactory.Json));

        Assert.That(refusal, Does.Contain("vlan50"));
    }

    [Test]
    public async Task SdnRollback_WhenAnotherChangeWasSavedSinceTheWindow_ShouldRefuse()
    {
        var (_, client, dc) = await SetUpAsync();
        using var _ = client;
        await client.PostDataAsync<OperationResult>($"/api/datacenters/{dc}/sdn/vnets", new SdnVnetRequest { Name = "vlan50", Zone = "vlans", Tag = 50 });

        await RefusedAsync(await client.PostAsJsonAsync($"/api/datacenters/{dc}/sdn/rollback", new { shown = "autre chose" }, ApiFactory.Json));

        Assert.That((await client.GetDataAsync<SdnPageDto>($"/api/datacenters/{dc}/sdn")).Vnets.Single(v => v.Name == "vlan50").Change, Is.EqualTo(SdnChange.New));
    }

    [Test]
    public async Task NewVnet_WhenASimpleZoneTakesTheNetworkOfTheNodes_ShouldRefuseButAcceptItOnAVlan()
    {
        var (_, client, dc) = await SetUpAsync();
        using var _ = client;
        var cidr = NetworkAddress.NetworkOf(await NetworkOfAsync(client, dc))!;
        var url = $"/api/datacenters/{dc}/sdn/new-vnet";

        var refusal = await RefusedAsync(await client.PostAsJsonAsync(url,
            new SdnNewVnetRequest { NewZone = new SdnZoneRequest { Name = "local1", Type = "simple" }, Vnet = "vnet42", Cidr = cidr }, ApiFactory.Json));
        var vlan = await StartedAsync(await client.PostAsJsonAsync(url, new SdnNewVnetRequest { Zone = "vlans", Vnet = "vnet43", Tag = 43, Cidr = cidr }, ApiFactory.Json));
        await client.PollJobAsync(vlan.Id, 60);

        Assert.That(refusal, Does.Contain("vmbr0"));
    }

    [Test]
    public async Task Subnet_WhenASimpleZoneTakesTheNetworkOfTheNodes_ShouldRefuse()
    {
        var (_, client, dc) = await SetUpAsync();
        using var _ = client;
        var cidr = NetworkAddress.NetworkOf(await NetworkOfAsync(client, dc))!;
        await client.PostDataAsync<OperationResult>($"/api/datacenters/{dc}/sdn/zones", new SdnZoneRequest { Name = "local1", Type = "simple" });
        await client.PostDataAsync<OperationResult>($"/api/datacenters/{dc}/sdn/vnets", new SdnVnetRequest { Name = "vnet42", Zone = "local1" });

        var refusal = await RefusedAsync(await client.PostAsJsonAsync($"/api/datacenters/{dc}/sdn/vnets/vnet42/subnets", new SdnSubnetRequest { Cidr = cidr }, ApiFactory.Json));

        Assert.That(refusal, Does.Contain("vmbr0"));
    }

    [Test]
    public async Task SdnApply_WhenAVmWasPluggedIntoADeletedVnetSince_ShouldRefuseAndNameTheVm()
    {
        var (factory, client, dc) = await SetUpAsync();
        using var _ = client;
        await client.PostDataAsync<OperationResult>($"/api/datacenters/{dc}/sdn/vnets", new SdnVnetRequest { Name = "vlan50", Zone = "vlans", Tag = 50 });
        var applied = await StartedAsync(await client.PostAsJsonAsync($"/api/datacenters/{dc}/sdn/apply", new { }, ApiFactory.Json));
        await client.PollJobAsync(applied.Id, 60);
        await client.PostDataAsync<OperationResult>($"/api/datacenters/{dc}/sdn/vnets/vlan50/delete", new SdnDeleteRequest { Confirm = "vlan50" });
        var vmId = factory.FakePveState.AttachGuestForTest(Node, "vlan50");

        var refusal = await RefusedAsync(await client.PostAsJsonAsync($"/api/datacenters/{dc}/sdn/apply", new { }, ApiFactory.Json));

        Assert.That(refusal, Does.Contain($"{vmId}"));
    }

    [Test]
    public async Task SdnApply_WhenAZoneLeavesTheNodeOfAVm_ShouldRefuseAndNameTheVm()
    {
        var (factory, client, dc) = await SetUpAsync();
        using var _ = client;
        await client.PostDataAsync<OperationResult>($"/api/datacenters/{dc}/sdn/vnets", new SdnVnetRequest { Name = "vlan50", Zone = "vlans", Tag = 50 });
        var applied = await StartedAsync(await client.PostAsJsonAsync($"/api/datacenters/{dc}/sdn/apply", new { }, ApiFactory.Json));
        await client.PollJobAsync(applied.Id, 60);
        var vmId = factory.FakePveState.AttachGuestForTest(Node, "vlan50");
        var zone = (await client.GetDataAsync<SdnPageDto>($"/api/datacenters/{dc}/sdn")).Zones.Single(z => z.Name == "vlans");
        using var limited = await client.PutAsJsonAsync($"/api/datacenters/{dc}/sdn/zones/vlans",
            new SdnZoneRequest { Name = zone.Name, Type = zone.Type, Bridge = zone.Bridge, Nodes = ["pve-node-02"] }, ApiFactory.Json);
        Assert.That(limited.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        var refusal = await RefusedAsync(await client.PostAsJsonAsync($"/api/datacenters/{dc}/sdn/apply", new { }, ApiFactory.Json));

        Assert.That(refusal, Does.Contain($"{vmId}"));
    }
}
