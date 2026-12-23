using System.Net.Http.Json;
using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>Redesigned VM page: networks offered to the NICs, HA groups and comment, disk I/O of the activity, against the fake Proxmox.</summary>
[TestFixture]
public sealed class GuestSheetIntegrationTests
{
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

    [Test]
    public async Task GetNetworkChoices_WhenSdnAndBridgesExist_ShouldListVnetsThenNodeBridges()
    {
        var body = await _Client.GetFromJsonAsync<ApiResponse<GuestNetworkChoicesDto>>($"/api/datacenters/{_Datacenter.Id}/guests/103/network-choices",
            ApiFactory.Json);

        Assert.That(body!.Success, Is.True, body.Error?.Message);
        var choices = body.Data!.Choices;
        var vnet = choices[0];
        Assert.Multiple(() =>
        {
            Assert.That((vnet.Name, vnet.Kind, vnet.Alias, vnet.Tag), Is.EqualTo(("vnet20", NetworkChoiceKind.Vnet, "dmz", (int?)20)));
            Assert.That(vnet.Subnets, Has.Count.EqualTo(1));
            Assert.That(choices.Where(c => c.Kind == NetworkChoiceKind.Bridge).Select(c => c.Name), Does.Contain("vmbr0"));
            Assert.That(choices.Where(c => c.Kind == NetworkChoiceKind.Bridge).Select(c => c.Name), Does.Not.Contain("bond0"));
        });
    }

    [Test]
    public async Task UpdateConfig_WhenCardJoinsAVnet_ShouldDropItsVlanTag()
    {
        var response = await _Client.PutAsJsonAsync($"/api/datacenters/{_Datacenter.Id}/guests/103/config", new GuestConfigUpdateRequest
        {
            Networks = [new NetworkUpdate { Key = "net0", Bridge = "vnet20", VlanTag = null }]
        });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);

        var net0 = (await GetGuestAsync(103)).Networks.Single(n => n.Key == "net0");
        Assert.That((net0.Bridge, net0.VlanTag), Is.EqualTo(("vnet20", (int?)null)));
    }

    [Test]
    public async Task GetHaGroups_WhenClusterHasGroups_ShouldListThemWithTheirNodes()
    {
        var body = await _Client.GetFromJsonAsync<ApiResponse<IReadOnlyList<HaGroupDto>>>($"/api/datacenters/{_Datacenter.Id}/guests/102/ha-groups",
            ApiFactory.Json);

        Assert.That(body!.Success, Is.True, body.Error?.Message);
        Assert.That(body.Data!.Single().Name, Is.EqualTo("prod"));
        Assert.That(body.Data!.Single().Nodes, Is.Not.Empty);
    }

    [Test]
    public async Task SetHa_WhenGroupAndCommentChange_ShouldShowThemOnTheSheetThenDropThem()
    {
        var add = await _Client.PutAsJsonAsync($"/api/datacenters/{_Datacenter.Id}/guests/106/ha",
            new HaRequest { State = HaRequestedState.Started, Comment = "frontal client", Group = "prod" });
        var added = await add.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        Assert.That(added!.Success, Is.True, added.Error?.Message);
        var sheet = await GetGuestAsync(106);
        Assert.That((sheet.HaManaged, sheet.HaGroup, sheet.HaComment), Is.EqualTo((true, "prod", "frontal client")));

        var update = await _Client.PutAsJsonAsync($"/api/datacenters/{_Datacenter.Id}/guests/106/ha",
            new HaRequest { State = HaRequestedState.Started, Comment = "", Group = "" });
        var updated = await update.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        Assert.That(updated!.Success, Is.True, updated.Error?.Message);
        sheet = await GetGuestAsync(106);
        Assert.That((sheet.HaManaged, sheet.HaGroup, sheet.HaComment), Is.EqualTo((true, (string?)null, (string?)null)));
    }

    [Test]
    public async Task SetHa_WhenGroupIsInvalid_ShouldAnswerValidationError()
    {
        var response = await _Client.PutAsJsonAsync($"/api/datacenters/{_Datacenter.Id}/guests/106/ha",
            new HaRequest { State = HaRequestedState.Started, Group = "prod; rm -rf" });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);

        Assert.That(body!.Success, Is.False);
        Assert.That(body.Error!.Message, Is.EqualTo("Groupe HA invalide."));
    }

    [Test]
    public async Task SetHa_WhenTheGuestIsATemplate_ShouldRefuseBeforeWriting()
    {
        var response = await _Client.PutAsJsonAsync($"/api/datacenters/{_Datacenter.Id}/guests/9001/ha", new HaRequest { State = HaRequestedState.Started });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);

        Assert.That(body!.Success, Is.False);
        Assert.That(body.Error!.Message, Does.Contain("modèle"), "Proxmox le refuserait en cours de route");
    }

    [Test]
    public async Task TemplateRefusals_WhenHaOrSnapshotIsAskedOnATemplate_ShouldBeWrittenToTheAudit()
    {
        await _Client.PutAsJsonAsync($"/api/datacenters/{_Datacenter.Id}/guests/9001/ha", new HaRequest { State = HaRequestedState.Started });
        var snapshot = await _Client.PostAsJsonAsync($"/api/datacenters/{_Datacenter.Id}/guests/9001/snapshots", new SnapshotCreateRequest { Name = "avant" });

        var ha = await _Client.GetFromJsonAsync<ApiResponse<AuditPage>>($"/api/audit?action={AuditActions.HaAdd}&datacenterId={_Datacenter.Id}", ApiFactory.Json);
        var taken = await _Client.GetFromJsonAsync<ApiResponse<AuditPage>>($"/api/audit?action={AuditActions.SnapshotCreate}&datacenterId={_Datacenter.Id}", ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That((int)snapshot.StatusCode, Is.EqualTo(409));
            Assert.That(ha!.Data!.Items.Where(i => i.EntityId == "9001" && !i.Success).Select(i => i.Details), Has.Some.Contains("modèle"));
            Assert.That(taken!.Data!.Items.Where(i => i.EntityId == "9001" && !i.Success).Select(i => i.Details), Has.Some.Contains("modèle"));
        });
    }

    [Test]
    public async Task GetRrd_WhenVmRuns_ShouldGiveDiskReadAndWrite()
    {
        var body = await _Client.GetFromJsonAsync<ApiResponse<IReadOnlyList<RrdPoint>>>($"/api/datacenters/{_Datacenter.Id}/guests/101/rrd?timeframe=day",
            ApiFactory.Json);

        Assert.That(body!.Success, Is.True, body.Error?.Message);
        Assert.That(body.Data!, Is.Not.Empty);
        Assert.That(body.Data!.All(p => p.DiskRead > 0 && p.DiskWrite > 0), Is.True);
    }

    private async Task<GuestDetailDto> GetGuestAsync(int vmId)
    {
        var body = await _Client.GetFromJsonAsync<ApiResponse<GuestDetailDto>>($"/api/datacenters/{_Datacenter.Id}/guests/{vmId}", ApiFactory.Json);
        return body!.Data!;
    }
}
