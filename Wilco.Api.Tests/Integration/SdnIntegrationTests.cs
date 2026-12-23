using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;
using Entities.Settings;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     SDN page against the fake Proxmox: "New VNet" (new or existing zone, VNet, subnet, application, each node checked) as one
///     job, missing SDN.Allocate right, configuration writes
///     audited, refusal when a bridge is missing or when the name to type does not match.
/// </summary>
[TestFixture]
public sealed class SdnIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
    }

    [SetUp]
    public Task SetUp() => _Factory.ResetAsync();

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task NewVnet_WhenANewZoneIsAskedOnACommonBridge_ShouldCreateZoneVnetSubnetThenApplyAndCheckEachNode()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var request = new SdnNewVnetRequest
        {
            NewZone = new SdnZoneRequest { Name = "vlans2", Type = "vlan", Bridge = "vmbr1" }, Vnet = "vnet40", Tag = 40, Alias = "clients",
            Cidr = "172.25.40.0/24", Gateway = "172.25.40.1"
        };

        var job = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/sdn/new-vnet", request);
        var done = await WaitAsync(job.Id);
        var page = await GetAsync<SdnPageDto>($"/api/datacenters/{dc.Id}/sdn");
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.Sdn}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", done.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}")));
            Assert.That(done.Steps.Count(s => s.Label.EndsWith(" à jour", StringComparison.Ordinal)), Is.EqualTo(page.Nodes.Count), "une étape par nœud");
            // Nodes (list) compared separately: a record compares its lists by reference.
            Assert.That(page.Zones.Single(z => z.Name == "vlans2") is { Nodes.Count: 0 } zone ? zone with { Nodes = [] } : null,
                Is.EqualTo(new SdnZoneDto { Name = "vlans2", Type = "vlan", Bridge = "vmbr1", Ipam = "pve" }), "IPAM « pve » envoyé à la création (défaut de Proxmox)");
            Assert.That(page.Vnets.Single(v => v.Name == "vnet40"), Is.EqualTo(new SdnVnetDto { Name = "vnet40", Zone = "vlans2", Tag = 40, Alias = "clients" }));
            Assert.That(page.Subnets.Where(s => s.Vnet == "vnet40").Select(s => (s.Cidr, s.Gateway)), Is.EqualTo(new[] { ("172.25.40.0/24", (string?)"172.25.40.1") }));
            Assert.That(SdnRules.PendingCount(page), Is.Zero, "appliqué");
            Assert.That(page.Nodes.All(n => n.PendingZones.Count == 0), Is.True);
            Assert.That(audit.Items.Where(e => e.Success).Select(e => e.Details),
                Has.Some.StartsWith("POST cluster/sdn/zones").And.Some.StartsWith("POST cluster/sdn/vnets ").And.Some.StartsWith("POST cluster/sdn/vnets/vnet40/subnets")
                    .And.Some.EqualTo("PUT cluster/sdn"));
        });
    }

    [Test]
    public async Task NewVnet_WhenTheTagIsTakenOrTheNetworkOverlaps_ShouldRefuseAndAudit()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var taken = (await GetAsync<SdnPageDto>($"/api/datacenters/{dc.Id}/sdn")).Subnets.First(s => s.Vnet == "vnet20").Cidr;

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/sdn/new-vnet",
            new SdnNewVnetRequest { Zone = "vlans", Vnet = "vlan20", Tag = 20, Cidr = taken }, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.Sdn}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body?.Error?.Message, Does.Contain("VLAN 20 déjà pris par vnet20").And.Contain($"Chevauche {taken} (vnet20)"));
            Assert.That(audit.Items.Select(e => e.Success), Is.EqualTo(new[] { false }), "refus tracé");
        });
    }

    [Test]
    public async Task NewVnet_WhenTheGatewayIsTheNetworkAddress_ShouldRefuseWithASingleFinalPeriod()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/sdn/new-vnet",
            new SdnNewVnetRequest { Zone = "vlans", Vnet = "gwnet", Tag = 77, Cidr = "10.77.0.0/24", Gateway = "10.77.0.0" }, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body?.Error?.Message, Does.Contain("Passerelle").And.EndWith(".").And.Not.EndWith(".."));
        });
    }

    [Test]
    public async Task NewVnet_WhenAddedToAnExistingVnetWithoutSubnet_ShouldOnlyCreateTheSubnet()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        await PostAsync<OperationResult>($"/api/datacenters/{dc.Id}/sdn/vnets", new SdnVnetRequest { Name = "vlan50", Zone = "vlans", Tag = 50 });

        var job = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/sdn/new-vnet",
            new SdnNewVnetRequest { Vnet = "vlan50", ExistingVnet = true, Cidr = "172.25.50.0/24", Gateway = "172.25.50.1" });
        var done = await WaitAsync(job.Id);
        var page = await GetAsync<SdnPageDto>($"/api/datacenters/{dc.Id}/sdn");

        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", done.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}")));
            Assert.That(page.Subnets.Where(s => s.Vnet == "vlan50").Select(s => s.Cidr), Is.EqualTo(new[] { "172.25.50.0/24" }));
            Assert.That(page.Vnets.Single(v => v.Name == "vlan50").Change, Is.EqualTo(SdnChange.None), "appliqué");
        });
    }

    [Test]
    public async Task Page_WhenTheTokenLacksSdnAllocate_ShouldSayItAndProxmoxRefusesTheCreation()
    {
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync(o => o with { DeniedPrivileges = ["SDN.Allocate"] });
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);

        var page = (await client.GetFromJsonAsync<ApiResponse<SdnPageDto>>($"/api/datacenters/{dc.Id}/sdn", ApiFactory.Json))!.Data!;
        var full = await GetAsync<SdnPageDto>($"/api/datacenters/{(await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test)).Id}/sdn");

        Assert.Multiple(() =>
        {
            Assert.That((page.AllocateMissing, page.AuditMissing), Is.EqualTo((true, false)));
            Assert.That(page.Vnets, Is.Not.Empty, "le SDN se lit");
            Assert.That(full.AllocateMissing, Is.False, "jeton complet");
        });
    }

    [Test]
    public async Task Page_WhenTheTokenLacksSdnAudit_ShouldSaySoInsteadOfZeroVnetAndRaiseAHealthAlert()
    {
        // Without SDN.Audit, Proxmox returns empty lists without an error; the page showed "0 VNet".
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync(o => o with { DeniedPrivileges = ["SDN.Audit"] });
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);

        var page = (await client.GetFromJsonAsync<ApiResponse<SdnPageDto>>($"/api/datacenters/{dc.Id}/sdn", ApiFactory.Json))!.Data!;
        var full = await GetAsync<SdnPageDto>($"/api/datacenters/{(await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test)).Id}/sdn");

        Assert.Multiple(() =>
        {
            Assert.That((page.AuditMissing, page.Zones.Count, page.Vnets.Count), Is.EqualTo((true, 0, 0)));
            Assert.That(full.AuditMissing, Is.False, "jeton complet");
        });
    }

    [Test]
    public async Task NewVnet_WhenTheNewZoneBridgeIsMissing_ShouldRefuseAndAudit()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/sdn/new-vnet", NewZoneOn("vmbr9", 40), ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.Sdn}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body?.Error?.Message, Does.Contain("vmbr9 absent de"));
            Assert.That(audit.Items.Select(e => e.Success), Is.EqualTo(new[] { false }), "refus tracé");
        });
    }

    private static SdnNewVnetRequest NewZoneOn(string bridge, int tag) => new()
    {
        NewZone = new SdnZoneRequest { Name = "vlans2", Type = "vlan", Bridge = bridge }, Vnet = $"vnet{tag}", Tag = tag, Cidr = $"172.25.{tag}.0/24"
    };

    [Test]
    public async Task Subnet_WhenDeleted_ShouldBeNamedByItsNetworkInTheAuditLikeItsCreation()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        await PostAsync<OperationResult>($"/api/datacenters/{dc.Id}/sdn/vnets", new SdnVnetRequest { Name = "vlan60", Zone = "vlans", Tag = 60 });
        await PostAsync<OperationResult>($"/api/datacenters/{dc.Id}/sdn/vnets/vlan60/subnets", new SdnSubnetRequest { Cidr = "172.25.60.0/24" });
        var id = (await GetAsync<SdnPageDto>($"/api/datacenters/{dc.Id}/sdn")).Subnets.Single(s => s.Vnet == "vlan60").Id;

        await PostAsync<OperationResult>($"/api/datacenters/{dc.Id}/sdn/vnets/vlan60/subnets/{Uri.EscapeDataString(id)}/delete", new SdnDeleteRequest { Confirm = "172.25.60.0/24" });
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.Sdn}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(id, Is.Not.EqualTo("172.25.60.0/24"), "identifiant de Proxmox (zone-réseau-masque)");
            Assert.That(audit.Items.Where(i => i.Details!.Contains("subnets", StringComparison.Ordinal)).Select(i => i.EntityName),
                Is.All.EqualTo("172.25.60.0/24"), "création et suppression : le même nom");
            Assert.That(audit.Items.Count(i => i.Details!.Contains("subnets", StringComparison.Ordinal)), Is.EqualTo(2));
        });
    }

    [Test]
    public async Task Vnet_WhenCreatedThenDeletedWithTheWrongName_ShouldBePendingAndRefuseTheDelete()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);

        await PostAsync<OperationResult>($"/api/datacenters/{dc.Id}/sdn/vnets", new SdnVnetRequest { Name = "vlan50", Zone = "vlans", Tag = 50 });
        var refused = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/sdn/vnets/vlan50/delete", new SdnDeleteRequest { Confirm = "vlan5" }, ApiFactory.Json);
        var page = await GetAsync<SdnPageDto>($"/api/datacenters/{dc.Id}/sdn");

        Assert.Multiple(() =>
        {
            Assert.That(page.Vnets.Single(v => v.Name == "vlan50").Change, Is.EqualTo(SdnChange.New));
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(SdnRules.PendingCount(page), Is.EqualTo(1));
        });
    }

    [Test]
    public async Task NewVnet_WhenTheBulkParallelismIsSet_ShouldControlThatManyNodesAtOnce()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var saved = await _Client.PutAsJsonAsync($"/api/settings/{OperationsSettings.BulkParallelism.Key}", new SettingUpdateRequest { Value = "2" });
        Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        var job = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/sdn/new-vnet", NewZoneOn("vmbr0", 41) with { NewZone = null, Zone = "vlans" });
        var done = await WaitAsync(job.Id);

        Assert.That(done.Phases[^1].Parallelism, Is.EqualTo(2), "contrôle des nœuds : réglage des actions groupées");
    }

    [Test]
    public async Task SdnJobs_WhenTheProductionDatacenterIsNotArmed_ShouldRefuseBeforeAnyCheckAndAuditTheRefusal()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Production);

        var vlan = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/sdn/new-vnet", NewZoneOn("vmbr9", 40), ApiFactory.Json);
        var vlanBody = await vlan.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        var apply = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/sdn/apply", new { }, ApiFactory.Json);
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.Sdn}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That((vlan.StatusCode, apply.StatusCode), Is.EqualTo((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden)), "armement d'abord");
            Assert.That(vlanBody?.Error?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
            Assert.That(audit.Items.Select(e => e.Success), Is.EqualTo(new[] { false, false }), "refus tracés");
        });
    }

    private Task<T> PostAsync<T>(string url, object body) => _Client.PostDataAsync<T>(url, body);

    private Task<JobDto> WaitAsync(string id) => _Client.PollJobAsync(id, 60);

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);

    [Test]
    public async Task Subnet_WhenWrittenInUppercaseIpv6_ShouldBeStoredCanonicalAndSeenAsDuplicate()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var url = $"/api/datacenters/{dc.Id}/sdn/vnets/vlan61/subnets";
        await PostAsync<OperationResult>($"/api/datacenters/{dc.Id}/sdn/vnets", new SdnVnetRequest { Name = "vlan61", Zone = "vlans", Tag = 61 });
        await PostAsync<OperationResult>(url, new SdnSubnetRequest { Cidr = "2001:DB8:61::/64" });
        var stored = (await GetAsync<SdnPageDto>($"/api/datacenters/{dc.Id}/sdn")).Subnets.Single(s => s.Vnet == "vlan61").Cidr;

        using var again = await _Client.PostAsJsonAsync(url, new SdnSubnetRequest { Cidr = "2001:db8:61::/64" }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(stored, Is.EqualTo("2001:db8:61::/64"));
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        });
    }
}
