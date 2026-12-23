using System.Net;
using System.Net.Http.Json;
using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     "Plug back in" / "Unplug" a network device against the fake Proxmox: <c>link_down</c> of the netN line rewritten by
///     <c>PUT …/config</c> (model, MAC and options kept), state read again on the page, warning when a running machine already declares
///     the address, armed datacenter, refusal of an unknown card or one already in the requested state, audit under no. 68.
/// </summary>
[TestFixture]
public sealed class NicLinkIntegrationTests
{
    private const int OriginalId = 104;
    private const int CopyId = 105;
    private const int ContainerId = 200;
    private const string Ip = "ip=10.30.0.12/24,gw=10.30.0.254";

    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client);
        await _Client.ArmAsync(_Datacenter.Id);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    private string Guests(int vmId) => $"/api/datacenters/{_Datacenter.Id}/guests/{vmId}";

    private async Task<FakeConfig> ConfigOfAsync(int vmId, string type = "qemu")
    {
        var node = (await GetAsync<GuestDetailDto>(Guests(vmId))).Summary.Node;
        return new FakeConfig(_Factory.FakePveState.Guest(node, type, vmId).Config);
    }

    private sealed record FakeConfig(Dictionary<string, string> Values)
    {
        public string this[string key]
        {
            get => Values[key];
            set => Values[key] = value;
        }
    }

    [Test]
    public async Task Reconnect_WhenACopySharesTheIpOfARunningOriginal_ShouldWarnThenWriteLinkDown0AndKeepTheRestOfTheLine()
    {
        var original = await ConfigOfAsync(OriginalId);
        original["ipconfig0"] = Ip;
        var copy = await ConfigOfAsync(CopyId);
        copy["ipconfig0"] = Ip;
        copy["net0"] = "virtio=BC:24:11:AB:CD:EF,bridge=vmbr0,firewall=1,link_down=1";
        var originalName = (await GetAsync<GuestDetailDto>(Guests(OriginalId))).Summary.Name;

        var sheet = await GetAsync<GuestDetailDto>(Guests(CopyId));
        var plan = await GetAsync<GuestNicLinkDto>($"{Guests(CopyId)}/nics/net0/link");
        var done = await PutAsync($"{Guests(CopyId)}/nics/net0/link", connected: true);
        var after = await GetAsync<GuestDetailDto>(Guests(CopyId));
        var planAfter = await GetAsync<GuestNicLinkDto>($"{Guests(CopyId)}/nics/net0/link");
        using var again = await _Client.PutAsJsonAsync($"{Guests(CopyId)}/nics/net0/link", new GuestNicLinkRequest { Connected = true }, ApiFactory.Json);
        var audit = await _Client.GetStringAsync($"/api/audit?action={AuditActions.GuestNicLink}&datacenterId={_Datacenter.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(sheet.Networks.Single(n => n.Key == "net0").LinkDown, Is.True, "la fiche signale la carte débranchée");
            Assert.That((plan.Connected, plan.Ips, plan.Bridge, plan.Mac), Is.EqualTo((false, new[] { "10.30.0.12" }, "vmbr0", "BC:24:11:AB:CD:EF")));
            Assert.That(plan.Conflicts.Select(c => (c.VmId, c.Name)), Is.EqualTo(new[] { (OriginalId, originalName) }), "l'originale tourne avec la même IP");
            Assert.That(done.Success, Is.True, done.Error?.Message);
            Assert.That(done.Data!.OperationNumber, Does.StartWith("1168"), "n° 68 d'une VM");
            Assert.That(copy["net0"], Is.EqualTo("virtio=BC:24:11:AB:CD:EF,bridge=vmbr0,firewall=1,link_down=0"));
            Assert.That(after.Networks.Single(n => n.Key == "net0").LinkDown, Is.False);
            Assert.That((planAfter.Connected, planAfter.Conflicts), Is.EqualTo((true, Array.Empty<NicLinkConflictDto>())), "branchée : rien à signaler");
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "déjà branchée");
            Assert.That(audit, Does.Contain("net0: link_down=0"));
        });
    }

    [Test]
    public async Task Unplug_WhenAContainerRuns_ShouldAppendLinkDown1AndKeepItsAddressesThenPlugBack()
    {
        var container = await ConfigOfAsync(ContainerId, "lxc");
        var line = container["net0"];

        var off = await PutAsync($"{Guests(ContainerId)}/nics/net0/link", connected: false);
        var unplugged = container["net0"];
        var sheet = await GetAsync<GuestDetailDto>(Guests(ContainerId));
        var on = await PutAsync($"{Guests(ContainerId)}/nics/net0/link", connected: true);

        Assert.Multiple(() =>
        {
            Assert.That(off.Success, Is.True, off.Error?.Message);
            Assert.That(off.Data!.OperationNumber, Does.StartWith("1268"), "n° 68 d'un conteneur");
            Assert.That(unplugged, Is.EqualTo(line + ",link_down=1"), "ip, passerelle et hwaddr gardés");
            Assert.That(sheet.Networks.Single(n => n.Key == "net0").LinkDown, Is.True);
            Assert.That(on.Success, Is.True, on.Error?.Message);
            Assert.That(container["net0"], Is.EqualTo(line + ",link_down=0"));
        });
    }

    [Test]
    public async Task Put_WhenTheCardIsUnknownOrAlreadyInTheWantedState_ShouldRefuseAndChangeNothing()
    {
        var config = await ConfigOfAsync(106);
        var line = config["net0"];

        using var unknown = await _Client.PutAsJsonAsync($"{Guests(106)}/nics/net7/link", new GuestNicLinkRequest { Connected = false }, ApiFactory.Json);
        using var invalid = await _Client.PutAsJsonAsync($"{Guests(106)}/nics/net40/link", new GuestNicLinkRequest { Connected = false }, ApiFactory.Json);
        using var plugged = await _Client.PutAsJsonAsync($"{Guests(106)}/nics/net0/link", new GuestNicLinkRequest { Connected = true }, ApiFactory.Json);
        using var read = await _Client.GetAsync($"{Guests(106)}/nics/net7/link");

        Assert.Multiple(() =>
        {
            Assert.That(unknown.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(invalid.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(plugged.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "déjà branchée");
            Assert.That(read.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(config["net0"], Is.EqualTo(line));
        });
    }

    [Test]
    public async Task Put_WhenTheDatacenterIsNotArmed_ShouldRefuseAndChangeNothing()
    {
        var unarmed = await ApiFactory.CreateDatacenterAsync(_Client);
        var config = await ConfigOfAsync(107);
        var line = config["net0"];

        using var response = await _Client.PutAsJsonAsync($"/api/datacenters/{unarmed.Id}/guests/107/nics/net0/link", new GuestNicLinkRequest { Connected = false }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(response.IsSuccessStatusCode, Is.False, "production non armée : écriture refusée");
            Assert.That(config["net0"], Is.EqualTo(line));
        });
    }

    private async Task<ApiResponse<OperationResult>> PutAsync(string url, bool connected)
    {
        using var response = await _Client.PutAsJsonAsync(url, new GuestNicLinkRequest { Connected = connected }, ApiFactory.Json);
        return (await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json))!;
    }

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);
}
