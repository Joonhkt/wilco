using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Services;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Network of a node and mappings against the fake Proxmox, one dataset per test: pending write, application with automatic
///     rollback (keep, roll back, delay elapsed, failed reload, node cut off), protected management chain, one node at a time.
/// </summary>
[TestFixture]
[Category("Integration")]
public sealed class NodeNetworkEditIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    private async Task<(ApiFactory Factory, HttpClient Client, string DcId, string Node)> SetUpAsync(Func<FakePveOptions, FakePveOptions>? options = null)
    {
        var factory = await _Hosts.GetAsync(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await factory.InitializeFakePveAsync(options);
        var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client);
        Assert.That((await client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        foreach (var (name, _) in factory.FakePveState.NodeStates())
        {
            using var tested = await client.PostAsJsonAsync($"/api/node-ssh/test/{dc.Id}/{name}", new { }, ApiFactory.Json);
            Assert.That((await tested.Content.ReadFromJsonAsync<ApiResponse<NodeSshTestDto>>(ApiFactory.Json))?.Data?.Success, Is.True, name);
        }

        await client.ArmAsync(dc.Id);
        return (factory, client, dc.Id, factory.FakePveState.NodeStates().Select(n => n.Name).Order(StringComparer.Ordinal).First());
    }

    private static string Url(string dc, string node) => $"/api/datacenters/{dc}/nodes/{node}/network-edit";

    private static async Task<NodeNetworkStateDto> GetAsync(HttpClient client, string url) =>
        (await client.GetFromJsonAsync<ApiResponse<NodeNetworkStateDto>>(url, ApiFactory.Json))!.Data!;

    private static async Task<(HttpStatusCode Status, NodeNetworkStateDto? State, string? Error)> PostAsync(HttpClient client, string url, object? body = null)
    {
        using var response = await client.PostAsJsonAsync(url, body ?? new { }, ApiFactory.Json);
        var parsed = await response.Content.ReadFromJsonAsync<ApiResponse<NodeNetworkStateDto>>(ApiFactory.Json);
        return (response.StatusCode, parsed?.Data, parsed?.Error?.Message);
    }

    private static readonly NodeIfaceEditRequest _NewBridge = new() { Create = true, Kind = NodeIfaceKind.Bridge, Name = "vmbr7", Ports = ["eno4"], Comment = "essai" };

    private static async Task CreateAndApplyAsync(HttpClient client, string url)
    {
        var created = await PostAsync(client, $"{url}/interfaces", _NewBridge);
        Assert.That(created.State?.Pending, Is.True, $"{created.Status} {created.Error}");
        var applied = await PostAsync(client, $"{url}/apply");
        Assert.That(applied.State?.Guard, Is.Not.Null, $"{applied.Status} {applied.Error}");
    }

    [Test]
    public async Task Apply_WhenKept_ShouldStopTheNodeTimerAndKeepTheBridge()
    {
        var (factory, client, dc, node) = await SetUpAsync();
        using var __ = client;
        var url = Url(dc, node);

        await CreateAndApplyAsync(client, url);
        Assert.That(factory.FakePveState.HasNetGuard(node), Is.True);
        var kept = await PostAsync(client, $"{url}/keep");

        Assert.That(kept.State?.Guard, Is.Null, $"{kept.Status} {kept.Error}");
        Assert.That(factory.FakePveState.HasNetGuard(node), Is.False);
        Assert.That(kept.State!.Pending, Is.False);
        Assert.That(kept.State.Interfaces.Select(i => i.Name), Does.Contain("vmbr7"));
    }

    [Test]
    public async Task Apply_WhenNodeTimerExpires_ShouldRestoreOldNetworkAndRefuseKeep()
    {
        var (factory, client, dc, node) = await SetUpAsync();
        using var __ = client;
        var url = Url(dc, node);

        await CreateAndApplyAsync(client, url);
        factory.FakePveState.ExpireNetGuardForTest(node);
        var kept = await PostAsync(client, $"{url}/keep");

        Assert.That(kept.Status, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That((await GetAsync(client, url)).Interfaces.Select(i => i.Name), Does.Not.Contain("vmbr7"));
    }

    [Test]
    public async Task Apply_WhenReloadFails_ShouldRevertAtOnce()
    {
        var (factory, client, dc, node) = await SetUpAsync();
        using var __ = client;
        var url = Url(dc, node);
        Assert.That((await PostAsync(client, $"{url}/interfaces", _NewBridge)).State?.Pending, Is.True);
        factory.FakePveState.FailNetworkApply.Add(node);

        var applied = await PostAsync(client, $"{url}/apply");

        Assert.That(applied.Status, Is.EqualTo(HttpStatusCode.Conflict), applied.Error);
        Assert.That(factory.FakePveState.HasNetGuard(node), Is.False);
        var state = await GetAsync(client, url);
        Assert.That(state.Interfaces.Select(i => i.Name), Does.Not.Contain("vmbr7"));
        Assert.That(state.Guard, Is.Null);
    }

    [Test]
    public async Task Keep_WhenTheChangeCutsTheKey_ShouldRefuseAndLetTheNodeRevert()
    {
        var (factory, client, dc, node) = await SetUpAsync();
        using var __ = client;
        var url = Url(dc, node);
        factory.FakePveState.NetworkCutsAccess.Add(node);

        await CreateAndApplyAsync(client, url);
        var kept = await PostAsync(client, $"{url}/keep");

        Assert.That(kept.Status, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That(factory.FakePveState.HasNetGuard(node), Is.True, "la minuterie du nœud court encore");
        factory.FakePveState.ExpireNetGuardForTest(node);
        Assert.That((await GetAsync(client, url)).Interfaces.Select(i => i.Name), Does.Not.Contain("vmbr7"));
    }

    [Test]
    public async Task Revert_WhenAsked_ShouldRestoreAtOnce()
    {
        var (factory, client, dc, node) = await SetUpAsync();
        using var __ = client;
        var url = Url(dc, node);

        await CreateAndApplyAsync(client, url);
        var reverted = await PostAsync(client, $"{url}/revert");

        Assert.That(reverted.State?.Guard, Is.Null, $"{reverted.Status} {reverted.Error}");
        Assert.That(reverted.State!.Interfaces.Select(i => i.Name), Does.Not.Contain("vmbr7"));
        Assert.That(factory.FakePveState.HasNetGuard(node), Is.False);
    }

    [Test]
    public async Task Revert_WhenTheOldNetworkIsNotInServiceYet_ShouldSayItAndKeepTheNodeWaiting()
    {
        var (factory, client, dc, node) = await SetUpAsync();
        using var __ = client;
        var url = Url(dc, node);

        await CreateAndApplyAsync(client, url);
        factory.FakePveState.SshAnswers[(node, "net-revert")] = () => new FakeShellAnswer(6, []);
        var reverted = await PostAsync(client, $"{url}/revert");

        Assert.That(reverted.Status, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That(reverted.Error, Does.Contain("pas encore en service").And.Contain(node));
        Assert.That((await GetAsync(client, url)).Guard, Is.Not.Null, "aucun autre changement pendant ce temps");
    }

    [TestCase("held 1790000000 1790000090 trying", "pas encore en service")]
    [TestCase("held 1790000000 1790000090 stuck", "redémarrez")]
    [TestCase("held 1790000000 1790000090 alone", "n'a pas encore remis")]
    [TestCase("back 1790000090 timer", "a déjà remis")]
    [TestCase(null, "a déjà remis")]
    public async Task Keep_WhenTheDelayIsOver_ShouldSayWhatTheNodeDidWithItsOldNetwork(string? netBack, string said)
    {
        var (factory, client, dc, node) = await SetUpAsync();
        using var __ = client;
        var service = factory.Services.GetRequiredService<INodeNetworkEditService>();
        if (netBack is not null)
            factory.FakePveState.SshAnswers[(node, "facts")] = () => new FakeShellAnswer(0, ["version=1.0.0", $"node={node}", $"net-back={netBack}"]);
        // A change whose delay is already over, left without an end.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.AloneAsync(dc, node, AppUser.System, 0, "vmbr1", _ => throw new InvalidOperationException(), CancellationToken.None));

        var kept = await PostAsync(client, $"{Url(dc, node)}/keep");

        Assert.That(kept.Status, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That(kept.Error, Does.Contain(said).And.Contain(node));
    }

    [Test]
    public async Task Apply_WhenAnotherNodeWaits_ShouldRefuseOneNodeAtATime()
    {
        var (factory, client, dc, node) = await SetUpAsync();
        using var __ = client;
        var other = factory.FakePveState.NodeStates().Select(n => n.Name).Order(StringComparer.Ordinal).Skip(1).First();

        await CreateAndApplyAsync(client, Url(dc, node));
        Assert.That((await PostAsync(client, $"{Url(dc, other)}/interfaces", _NewBridge)).State?.Pending, Is.True);
        var second = await PostAsync(client, $"{Url(dc, other)}/apply");

        Assert.That(second.Status, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That(second.Error, Does.Contain(node));
        Assert.That(factory.FakePveState.HasNetGuard(other), Is.False);
    }

    [Test]
    public async Task Apply_WhenHaResourcesAreActiveOnTheNode_ShouldRefuseAndProposeTheMaintenanceFirst()
    {
        var (factory, client, dc, _) = await SetUpAsync();
        using var __ = client;
        // It carries vm:101, under HA and started.
        const string node = "pve-node-02";
        var url = Url(dc, node);
        await PostAsync(client, $"{url}/interfaces", _NewBridge);

        var shown = await GetAsync(client, url);
        var refused = await PostAsync(client, $"{url}/apply");
        var untouched = factory.FakePveState.HasPendingNetwork(node) && !factory.FakePveState.HasNetGuard(node);
        factory.FakePveState.UnreadablePath = "/cluster/ha/status/manager_status";
        var unread = await PostAsync(client, $"{url}/apply");
        factory.FakePveState.UnreadablePath = null;
        factory.FakePveState.ClearHaForTest();
        var applied = await PostAsync(client, $"{url}/apply");

        Assert.Multiple(() =>
        {
            Assert.That(shown.EvacuateFirst, Is.True);
            Assert.That(shown.HaBlocked, Does.Contain("vm:101"));
            Assert.That(refused.Status, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(refused.Error, Does.Contain("vm:101"));
            Assert.That(untouched, Is.True, "rien d'appliqué, pas de minuterie");
            Assert.That(unread.Status, Is.EqualTo(HttpStatusCode.Conflict), "HA illisible : refusé");
            Assert.That(applied.State?.Guard, Is.Not.Null, applied.Error);
        });
    }

    [Test]
    public async Task Delete_WhenManagementChain_ShouldRefuseAndWriteNothing()
    {
        var (factory, client, dc, node) = await SetUpAsync();
        using var __ = client;
        var url = Url(dc, node);
        var state = await GetAsync(client, url);
        Assert.That(state.Management, Does.Contain("vmbr0"));
        Assert.That(state.ManagementChain, Does.Contain("bond0"));

        using var response = await client.DeleteAsync($"{url}/interfaces/bond0");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That((await GetAsync(client, url)).Pending, Is.False);
    }

    [Test]
    public async Task Save_WhenManagementBridgeWithoutConsole_ShouldRefuse()
    {
        var (factory, client, dc, node) = await SetUpAsync();
        using var __ = client;
        var url = Url(dc, node);
        var vmbr0 = (await GetAsync(client, url)).Interfaces.Single(i => i.Name == "vmbr0");
        var edit = new NodeIfaceEditRequest
        {
            Kind = NodeIfaceKind.Bridge, Name = "vmbr0", Ports = vmbr0.BridgePorts, Cidr = vmbr0.Cidr, Gateway = vmbr0.Gateway, VlanAware = true,
            Comment = "changé"
        };

        Assert.That((await PostAsync(client, $"{url}/interfaces", edit)).Status, Is.EqualTo(HttpStatusCode.Conflict));
        var accepted = await PostAsync(client, $"{url}/interfaces", edit with { ConsoleAccess = true });
        Assert.That(accepted.State?.Pending, Is.True, accepted.Error);
        var cancelled = await PostAsync(client, $"{url}/cancel");
        Assert.That(cancelled.State?.Pending, Is.False);
    }

    [Test]
    public async Task Save_WhenTheInterfaceHasFieldsTheScreenDoesNotShow_ShouldKeepThem()
    {
        var (factory, client, dc, node) = await SetUpAsync();
        using var __ = client;
        var url = Url(dc, node);
        factory.FakePveState.NetworkCreate(node, new Dictionary<string, string>
        {
            ["iface"] = "vmbr8", ["type"] = "bridge", ["cidr"] = "192.0.2.10/24", ["cidr6"] = "2001:db8::10/64", ["gateway6"] = "2001:db8::1", ["autostart"] = "1",
            ["bridge_vlan_aware"] = "1", ["bridge_vids"] = "2-100"
        });
        var edit = new NodeIfaceEditRequest { Kind = NodeIfaceKind.Bridge, Name = "vmbr8", Cidr = "192.0.2.10/24", VlanAware = true, Comment = "a" };

        var renamed = await PostAsync(client, $"{url}/interfaces", edit);
        var plain = await PostAsync(client, $"{url}/interfaces", edit with { VlanAware = false });

        Assert.That((renamed.Status, plain.Status), Is.EqualTo((HttpStatusCode.OK, HttpStatusCode.OK)), $"{renamed.Error} {plain.Error}");
        var (kept, off) = (renamed.State!.Interfaces.Single(i => i.Name == "vmbr8"), plain.State!.Interfaces.Single(i => i.Name == "vmbr8"));
        Assert.Multiple(() =>
        {
            Assert.That(kept.Comments, Is.EqualTo("a"));
            Assert.That((kept.Cidr6, kept.Gateway6), Is.EqualTo(("2001:db8::10/64", "2001:db8::1")));
            Assert.That((kept.Autostart, kept.VlanAware, kept.BridgeVids), Is.EqualTo((true, true, "2-100")));
            Assert.That((off.VlanAware, off.BridgeVids), Is.EqualTo((false, (string?)null)), "l'option décochée est vraiment retirée");
            Assert.That((off.Cidr6, off.Gateway6), Is.EqualTo(("2001:db8::10/64", "2001:db8::1")));
        });
    }

    [Test]
    public async Task CreateMapping_WhenTokenLacksModify_ShouldRefuseThenAcceptWithTheRight()
    {
        foreach (var right in new[] { false, true })
        {
            var (factory, client, dc, node) = await SetUpAsync(o => o with { MappingModify = right });
            using var __ = client;
            var mappings = (await client.GetFromJsonAsync<ApiResponse<HardwareMappingsDto>>($"/api/datacenters/{dc}/mappings", ApiFactory.Json))!.Data!;
            Assert.That(mappings.CanModify, Is.EqualTo(right));
            var hardware = (await client.GetFromJsonAsync<ApiResponse<NodeHardwareListDto>>($"/api/datacenters/{dc}/nodes/{node}/devices", ApiFactory.Json))!.Data!;
            var gpu = hardware.Pci.Single(p => p.Path == "0000:01:00.0");
            Assert.That(hardware.Iommu, Is.True);

            using var response = await client.PostAsJsonAsync($"/api/datacenters/{dc}/mappings", new HardwareMappingCreateRequest
            {
                Name = "gpu-t400", Type = "pci", Entries = [new HardwareMappingEntryDto { Node = node, Path = gpu.Path, VendorDevice = gpu.VendorDevice, IommuGroup = gpu.IommuGroup }]
            }, ApiFactory.Json);

            Assert.That(response.StatusCode, Is.EqualTo(right ? HttpStatusCode.OK : HttpStatusCode.Conflict));
            Assert.That(factory.FakePveState.Mappings("pci"), right ? Has.Count.EqualTo(1) : Is.Empty);
        }
    }
}
