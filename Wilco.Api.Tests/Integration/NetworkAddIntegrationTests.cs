using System.Net;
using System.Net.Http.Json;
using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     "Add a network device" against the fake Proxmox: virtio card on the first free netN (MAC drawn by Proxmox),
///     container on ethN DHCP, refusal of an unknown network, of a VLAN on a VNet and of an unknown model, unarmed datacenter, audit.
/// </summary>
[TestFixture]
public sealed class NetworkAddIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;
    private GuestSummary _Vm = null!;
    private GuestSummary _Ct = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client);
        await _Client.ArmAsync(_Datacenter.Id);
        var guests = (await _Client.GetFromJsonAsync<ApiResponse<DashboardDto>>($"/api/dashboard?datacenterId={_Datacenter.Id}", ApiFactory.Json))!.Data!.Guests;
        _Vm = guests.First(g => g is { Type: GuestType.Qemu, IsTemplate: false, IsRunning: false });
        _Ct = guests.First(g => g is { Type: GuestType.Lxc, IsTemplate: false });
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    private string Root(GuestSummary g) => $"/api/datacenters/{_Datacenter.Id}/guests/{g.VmId}/network";

    private Dictionary<string, string> Config(GuestSummary g) => _Factory.FakePveState.Guest(g.Node, g.Type == GuestType.Lxc ? "lxc" : "qemu", g.VmId).Config;

    [Test]
    public async Task AddNetwork_ForAVm_ShouldWriteTheFirstFreeNetKeyWithAMacAndAudit()
    {
        var before = Config(_Vm).Keys.Where(k => k.StartsWith("net", StringComparison.Ordinal)).ToHashSet();

        using var response = await _Client.PostAsJsonAsync(Root(_Vm), new AddNetworkRequest { Bridge = "vmbr0", VlanTag = 20, Model = "e1000", Firewall = true }, ApiFactory.Json);
        var added = Config(_Vm).Keys.Where(k => k.StartsWith("net", StringComparison.Ordinal)).Except(before).ToList();
        var audit = await _Client.GetStringAsync($"/api/audit?action={AuditActions.AddNetwork}&datacenterId={_Datacenter.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), BodyOf(response));
            Assert.That(added, Has.Count.EqualTo(1));
            Assert.That(added[0], Is.EqualTo(global::Entities.Services.NicAddRules.NextKey(before)));
            Assert.That(Config(_Vm)[added[0]], Does.StartWith("e1000=BC:24:").And.Contain("bridge=vmbr0").And.Contain("firewall=1").And.Contain("tag=20"));
            Assert.That(audit, Does.Contain(AuditActions.AddNetwork));
        });
    }

    [Test]
    public async Task AddNetwork_ForAContainer_ShouldNameTheInterfaceAndTakeDhcp()
    {
        var before = Config(_Ct).Keys.Where(k => k.StartsWith("net", StringComparison.Ordinal)).ToHashSet();

        using var response = await _Client.PostAsJsonAsync(Root(_Ct), new AddNetworkRequest { Bridge = "vmbr0" }, ApiFactory.Json);
        var added = Config(_Ct).Keys.Where(k => k.StartsWith("net", StringComparison.Ordinal)).Except(before).Single();

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(Config(_Ct)[added], Does.StartWith($"name=eth{added[3..]},bridge=vmbr0").And.EndWith("ip=dhcp"));
        });
    }

    [Test]
    public async Task AddNetwork_WhenTheNetworkIsUnknownOrTheModelInvalid_ShouldRefuseAndChangeNothing()
    {
        var count = Config(_Vm).Count;

        using var unknown = await _Client.PostAsJsonAsync(Root(_Vm), new AddNetworkRequest { Bridge = "nopebr9" }, ApiFactory.Json);
        using var model = await _Client.PostAsJsonAsync(Root(_Vm), new AddNetworkRequest { Bridge = "vmbr0", Model = "ne2k" }, ApiFactory.Json);
        using var vlan = await _Client.PostAsJsonAsync(Root(_Vm), new AddNetworkRequest { Bridge = "vmbr0", VlanTag = 5000 }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(unknown.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(model.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(vlan.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(Config(_Vm), Has.Count.EqualTo(count));
        });
    }

    [Test]
    public async Task AddNetwork_WhenTheDatacenterIsNotArmed_ShouldRefuseAndChangeNothing()
    {
        var unarmed = await ApiFactory.CreateDatacenterAsync(_Client);
        var count = Config(_Vm).Count;

        using var response = await _Client.PostAsJsonAsync($"/api/datacenters/{unarmed.Id}/guests/{_Vm.VmId}/network", new AddNetworkRequest { Bridge = "vmbr0" }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(response.IsSuccessStatusCode, Is.False, "production non armée : écriture refusée");
            Assert.That(Config(_Vm), Has.Count.EqualTo(count));
        });
    }

    private static string BodyOf(HttpResponseMessage response) => response.Content.ReadAsStringAsync().GetAwaiter().GetResult();

    [Test]
    public async Task AddNetwork_WhenTheNodeInterfacesCannotBeRead_ShouldNotBlockTheAdd()
    {
        // Without the audit right on the node, reading its interfaces is refused: the card is added anyway (Proxmox decides).
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync(o => o with { DeniedPrivileges = ["Sys.Audit"] });
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client);
        await client.ArmAsync(dc.Id);
        var vm = (await client.GetFromJsonAsync<ApiResponse<DashboardDto>>($"/api/dashboard?datacenterId={dc.Id}", ApiFactory.Json))!.Data!.Guests
            .First(g => g is { Type: GuestType.Qemu, IsTemplate: false, IsRunning: false });
        var before = factory.FakePveState.Guest(vm.Node, "qemu", vm.VmId).Config.Keys.Where(k => k.StartsWith("net", StringComparison.Ordinal)).ToHashSet();

        using var response = await client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/guests/{vm.VmId}/network", new AddNetworkRequest { Bridge = "vmbr0" }, ApiFactory.Json);
        var added = factory.FakePveState.Guest(vm.Node, "qemu", vm.VmId).Config.Keys.Where(k => k.StartsWith("net", StringComparison.Ordinal)).Except(before).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), BodyOf(response));
            Assert.That(added, Has.Count.EqualTo(1));
        });
    }
}
