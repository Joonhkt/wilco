using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Detected clients end to end: zone VLANs (default plan) of the fake Metz Proxmox (FAKEPVE_CLIENT_VLANS) and OpenTofu state of the fake
///     Terrakube; "Resume" creates the page alone, datacenter armed, refusal traced.
/// </summary>
[TestFixture]
public sealed class ClientEnvironmentIntegrationTests
{
    private const string ServicesUrl = "http://fake-services.test";
    private const string Token = "jeton-terrakube-de-test";
    private WebApplication _Services = null!;
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Metz = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Services = FakeServicesApp.Build(new FakeServicesOptions { SmtpPort = -1, TerrakubeToken = Token }, configure: builder => builder.WebHost.UseTestServer());
        await _Services.StartAsync();
        _Factory = new ApiFactory { FakeServices = () => _Services.GetTestServer() };
        await _Factory.InitializeFakeMetzAsync(o => o with { ClientVlans = true });
        _Client = _Factory.CreateClient();
        _Metz = await _Client.PostDataAsync<DatacenterDto>("/api/datacenters", ApiFactory.FakeDatacenter("Metz"));
        var saved = await _Client.PutAsJsonAsync($"/api/integrations/{IntegrationType.Terrakube}",
            new IntegrationUpsertRequest { Enabled = true, Url = ServicesUrl + "/terrakube", Secret = Token }, ApiFactory.Json);
        Assert.That(saved.IsSuccessStatusCode, Is.True, await saved.Content.ReadAsStringAsync());
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
        await _Services.DisposeAsync();
    }

    [Test]
    public async Task Detect_WhenMetzHasClientVlansAndTerrakubeHasItsState_ShouldCompareThemReadOnly()
    {
        var read = await _Client.GetDataAsync<DetectedClientsDto>("/api/clients-registry/detected");
        var acme = read.Clients.Single(c => c.Cc == 10);
        var citadel = read.Clients.Single(c => c.Cc == 12);

        Assert.Multiple(() =>
        {
            Assert.That(read is { TerrakubeConfigured: true, TerrakubeError: null, NextFreeCc: 13 }, Is.True, read.TerrakubeError);
            Assert.That(read.Clients.Select(c => c.Cc), Is.EqualTo(new[] { 10, 11, 12 }));
            Assert.That(acme is { Pool: "acme", Name: "ACME Industrie", Workspace: FakeTerrakubeApi.WorkspaceName, LastRun: OpenTofuRunState.Succeeded }, Is.True);
            Assert.That(acme.Vlans.Select(v => v.State), Is.EqualTo(new[] { ClientVlanState.UpToDate, ClientVlanState.UpToDate, ClientVlanState.Drift }));
            Assert.That(acme.Machines.Count(m => m.Origin == ClientMachineOrigin.Outside), Is.EqualTo(1), "la dernière machine, absente de l'état");
            Assert.That(citadel.Missing, Does.Contain(ClientMissingPart.BackVlan));
        });
    }

    [Test]
    public async Task TakeOver_WhenNotArmedThenArmed_ShouldRefuseAndTraceThenCreateOnlyTheSheet()
    {
        var request = new ClientTakeOverRequest { DatacenterId = _Metz.Id, Cc = 11 };
        var vnetsBefore = await FakePveCountAsync("cluster/sdn/vnets");
        var poolsBefore = await FakePveCountAsync("pools");

        var refused = await _Client.PostAsJsonAsync("/api/clients-registry/detected/take-over", request, ApiFactory.Json);
        await _Client.ArmAsync(_Metz.Id);
        var created = await _Client.PostDataAsync<ClientDto>("/api/clients-registry/detected/take-over", request);
        var again = await _Client.PostAsJsonAsync("/api/clients-registry/detected/take-over", request, ApiFactory.Json);
        var sheet = await _Client.GetDataAsync<ClientEnvironmentDto>("/api/clients/boreal/environment");

        await using var scope = _Factory.Services.CreateAsyncScope();
        var audit = (await scope.ServiceProvider.GetRequiredService<IAuditRepository>()
            .QueryAsync(new AuditQuery { Action = AuditActions.ClientTakeOver, PageSize = 50 }, CancellationToken.None)).Items.OrderBy(a => a.Timestamp).ToList();
        var (vnetsAfter, poolsAfter) = (await FakePveCountAsync("cluster/sdn/vnets"), await FakePveCountAsync("pools"));
        Assert.Multiple(() =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "datacenter verrouillé");
            Assert.That(created is { Code: "boreal", Pool: "boreal", Name: "Boréal Distribution", Active: true }, Is.True);
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "déjà au registre");
            Assert.That(sheet.Client?.Cc, Is.EqualTo(11), "la fiche retrouve ses VLAN");
            Assert.That(audit.Select(a => a.Success), Is.EqualTo(new[] { false, true, false }), "refus compris");
            Assert.That(vnetsAfter, Is.EqualTo(vnetsBefore), "rien écrit dans Proxmox");
            Assert.That(poolsAfter, Is.EqualTo(poolsBefore));
        });
    }

    private async Task<int> FakePveCountAsync(string path)
    {
        using var pve = _Factory.CreateFakePveClient();
        var body = await pve.GetFromJsonAsync<System.Text.Json.JsonElement>($"api2/json/{path}");
        return body.GetProperty("data").GetArrayLength();
    }
}
