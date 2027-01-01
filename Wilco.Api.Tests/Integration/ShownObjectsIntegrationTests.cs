using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Entities.Models;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     What a window showed is sent back with the action: another volume, another card, another version of a profile or other pending changes since
///     then, and nothing is written (409). Reads that fail are said in "Checks not done" of the Health page.
/// </summary>
[TestFixture]
[Category("Integration")]
public sealed class ShownObjectsIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    private async Task<(ApiFactory Factory, HttpClient Client, string DcId)> SetUpAsync(bool nodeShell = false)
    {
        var factory = await _Hosts.GetAsync(settings: nodeShell ? ApiFactory.NodeShell : null);
        await factory.InitializeFakePveAsync();
        var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        if (nodeShell)
            await factory.JoinNodesAsync(client, dc.Id);
        return (factory, client, dc.Id);
    }

    private static async Task<GuestDetailDto> VmAsync(HttpClient client, string dc)
    {
        var guests = (await client.GetFromJsonAsync<ApiResponse<DashboardDto>>($"/api/dashboard?datacenterId={dc}", ApiFactory.Json))!.Data!.Guests;
        foreach (var guest in guests.Where(g => g is { Type: GuestType.Qemu, IsTemplate: false }))
        {
            var detail = (await client.GetFromJsonAsync<ApiResponse<GuestDetailDto>>($"/api/datacenters/{dc}/guests/{guest.VmId}", ApiFactory.Json))!.Data!;
            if (detail.Disks.Any(d => d.Key == "scsi0") && detail.Networks.Any(n => n.Mac is not null))
                return detail;
        }

        throw new AssertionException("aucune VM avec scsi0 et une carte");
    }

    private static async Task<string> ConfigAsync(ApiFactory factory, GuestSummary vm)
    {
        using var pve = factory.CreateFakePveClient();
        using var document = JsonDocument.Parse(await pve.GetStringAsync($"api2/json/nodes/{vm.Node}/qemu/{vm.VmId}/config"));
        return document.RootElement.GetProperty("data").GetRawText();
    }

    [Test]
    public async Task DiskActions_WhenAnotherVolumeTookTheKey_ShouldRefuseAndWriteNothing()
    {
        var (factory, client, dc) = await SetUpAsync();
        using var _ = client;
        var vm = await VmAsync(client, dc);
        var disk = vm.Disks.First(d => d.Key == "scsi0");
        var root = $"/api/datacenters/{dc}/guests/{vm.Summary.VmId}/disks";
        var before = await ConfigAsync(factory, vm.Summary);
        const string Other = "ceph-vm:vm-1-disk-0";

        using var removed = await client.PostAsJsonAsync($"{root}/remove", new RemoveDiskRequest { Disk = disk.Key, ConfirmName = disk.Key, ShownVolume = Other }, ApiFactory.Json);
        using var detached = await client.PostAsJsonAsync($"{root}/detach", new DetachDiskRequest { Disk = disk.Key, ShownVolume = Other }, ApiFactory.Json);
        using var edited = await client.PostAsJsonAsync($"{root}/edit", new UpdateDiskRequest { Disk = disk.Key, ShownVolume = Other, Cache = "writeback", Backup = !disk.BackupOff }, ApiFactory.Json);
        var after = await ConfigAsync(factory, vm.Summary);
        using var same = await client.PostAsJsonAsync($"{root}/detach", new DetachDiskRequest { Disk = disk.Key, ShownVolume = disk.VolumeId }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(removed.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(detached.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(edited.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(after, Is.EqualTo(before), "rien n'est écrit");
            Assert.That(same.StatusCode, Is.EqualTo(HttpStatusCode.OK), "le volume affiché : l'action se fait");
        });
    }

    [Test]
    public async Task NetworkActions_WhenAnotherCardTookTheKey_ShouldRefuseAndWriteNothing()
    {
        var (factory, client, dc) = await SetUpAsync();
        using var _ = client;
        var vm = await VmAsync(client, dc);
        var card = vm.Networks.First(n => n.Mac is not null);
        var url = $"/api/datacenters/{dc}/guests/{vm.Summary.VmId}/network/{card.Key}";
        var before = await ConfigAsync(factory, vm.Summary);
        const string Other = "BC:24:11:FF:FF:01";

        using var edited = await client.PutAsJsonAsync(url, new UpdateNetworkRequest { Bridge = card.Bridge!, RateMbps = 7, ShownMac = Other }, ApiFactory.Json);
        using var removed = await client.DeleteAsync($"{url}?mac={Uri.EscapeDataString(Other)}");
        var after = await ConfigAsync(factory, vm.Summary);
        using var same = await client.DeleteAsync($"{url}?mac={Uri.EscapeDataString(card.Mac!)}");

        Assert.Multiple(() =>
        {
            Assert.That(edited.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(removed.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(after, Is.EqualTo(before), "rien n'est écrit");
            Assert.That(same.StatusCode, Is.EqualTo(HttpStatusCode.OK), "la carte affichée : l'action se fait");
        });
    }

    [Test]
    public async Task FirewallProfile_WhenSavedSinceItWasShown_ShouldRefuseTheSaveAndTheApply()
    {
        var (_, client, dc) = await SetUpAsync();
        using var _ = client;
        var vm = await VmAsync(client, dc);
        var request = new FirewallProfileRequest { Name = "Version", Rules = [new FirewallProfileRuleDto { Action = "ACCEPT", Proto = "tcp", Dport = "9100" }] };
        var shown = await client.PostDataAsync<FirewallProfileDto>("/api/firewall-profiles", request);
        var url = $"/api/firewall-profiles/{shown.Key}";
        using var first = await client.PutAsJsonAsync(url, request with { Description = "un", Version = shown.Version }, ApiFactory.Json);

        using var second = await client.PutAsJsonAsync(url, request with { Description = "deux", Version = shown.Version }, ApiFactory.Json);
        using var applied = await client.PostAsJsonAsync("/api/firewall-profiles/apply", new FirewallProfileApplyRequest
        {
            Targets = [new FirewallProfileTarget { Kind = FirewallTargetKind.Guest, DatacenterId = dc, VmId = vm.Summary.VmId, GuestName = vm.Summary.Name }],
            Profiles = [new FirewallProfileChoice { Key = shown.Key, Version = shown.Version }]
        }, ApiFactory.Json);
        var kept = (await client.GetFromJsonAsync<ApiResponse<IReadOnlyList<FirewallProfileDto>>>("/api/firewall-profiles", ApiFactory.Json))!.Data!.Single(p => p.Key == shown.Key);

        Assert.Multiple(() =>
        {
            Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(kept.Description, Is.EqualTo("un"), "le premier enregistrement reste");
            Assert.That(applied.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        });
    }

    [Test]
    public async Task NodeNetworkApply_WhenThePendingChangesAreNotThoseShown_ShouldRefuse()
    {
        var (_, client, dc) = await SetUpAsync(nodeShell: true);
        using var _ = client;
        var url = $"/api/datacenters/{dc}/nodes/pve-node-01/network-edit";
        var shown = await client.PostDataAsync<NodeNetworkStateDto>($"{url}/interfaces", new NodeIfaceEditRequest { Create = true, Kind = NodeIfaceKind.Bridge, Name = "vmbr7", Ports = ["eno4"] });

        using var changed = await client.PostAsJsonAsync($"{url}/apply", new NodeNetworkApplyShownRequest { Shown = shown.Changes + "+ autre" }, ApiFactory.Json);
        var still = (await client.GetFromJsonAsync<ApiResponse<NodeNetworkStateDto>>(url, ApiFactory.Json))!.Data!;
        using var same = await client.PostAsJsonAsync($"{url}/apply", new NodeNetworkApplyShownRequest { Shown = shown.Changes }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(changed.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That((still.Pending, still.Guard), Is.EqualTo((true, (NodeNetworkGuardDto?)null)), "rien d'appliqué, pas de minuterie");
            Assert.That(same.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    [Test]
    public async Task WilcoAddress_WhenOnlyOneDatacenterReadsIt_ShouldStayUnknownForTheOther()
    {
        var (factory, client, dc) = await SetUpAsync(nodeShell: true);
        using var _ = client;
        var other = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var reader = factory.Services.GetRequiredService<IWilcoAddress>();

        await reader.RefreshAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(reader.For(dc), Is.Not.Null.And.EqualTo(reader.Current));
            Assert.That(reader.For(other.Id), Is.Null, "jamais l'adresse vue par un autre datacenter");
        });
    }

    [TestCase("/cluster/backup", "sauvegardes programmées")]
    [TestCase("/cluster/config/nodes", "liens corosync")]
    [TestCase("/cluster/sdn/zones", "changements SDN en attente")]
    public async Task Health_WhenAListCannotBeRead_ShouldSayTheCheckIsNotDone(string path, string check)
    {
        var (factory, client, _) = await SetUpAsync();
        using var __ = client;
        factory.FakePveState.UnreadablePath = path;
        try
        {
            var report = (await client.GetFromJsonAsync<ApiResponse<HealthReportDto>>("/api/health?refresh=true", ApiFactory.Json))!.Data!;

            Assert.That(report.Sections.SelectMany(s => s.Skipped), Has.Some.Contains(check));
        }
        finally
        {
            factory.FakePveState.UnreadablePath = null;
        }
    }
}
