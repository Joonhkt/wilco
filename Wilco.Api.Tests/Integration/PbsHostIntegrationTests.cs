using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>Actions on the PBS server itself against the fake PBS: reboot, shut down, update, test the connection.</summary>
[TestFixture]
public sealed class PbsHostIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Pbs = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync(pve => pve with { PbsServer = "fake-pbs.test" }, pbs => pbs);
        _Client = _Factory.CreateClient();
    }

    [SetUp]
    public async Task SetUp()
    {
        await _Factory.ResetAsync();
        var response = await _Client.PostAsJsonAsync("/api/pbs", ApiFactory.FakePbsServer("PBS gestes") with { TokenId = ApiFactory.FakePbsToken });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        _Pbs = body.Data!;
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [TestCase(PbsPowerCommand.Reboot)]
    [TestCase(PbsPowerCommand.Shutdown)]
    public async Task Power_WhenAsked_ShouldBeAcceptedByThePbs(PbsPowerCommand command)
    {
        var response = await _Client.PostAsJsonAsync($"/api/pbs/{_Pbs.Id}/power", new PbsPowerRequest { Command = command }, ApiFactory.Json);
        var text = await response.Content.ReadAsStringAsync();
        Assert.That(response.IsSuccessStatusCode, Is.True, $"{(int)response.StatusCode} {text}");
    }

    [TestCase("{}")]
    [TestCase("{\"command\":7}")]
    public async Task Power_WhenTheCommandIsMissingOrUnknown_ShouldRefuseIt(string body)
    {
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        var response = await _Client.PostAsync($"/api/pbs/{_Pbs.Id}/power", content);
        Assert.That(response.StatusCode, Is.EqualTo(System.Net.HttpStatusCode.BadRequest), await response.Content.ReadAsStringAsync());
    }

    [Test]
    public async Task Upgrade_WhenAsked_ShouldStartAJob()
    {
        var response = await _Client.PostAsJsonAsync($"/api/pbs/{_Pbs.Id}/upgrade", new { }, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        Assert.That(body.Data!.Job, Is.Not.Null);
    }

    [Test]
    public async Task Test_WhenReachable_ShouldReturnTheVersion() =>
        Assert.That(await _Factory.Services.GetRequiredService<IPbsHostService>().TestAsync(_Pbs.Id, AppUser.System, CancellationToken.None), Is.EqualTo("4.2.1"));

    [Test]
    public async Task Upgrade_WhenAnotherActionIsSigned_ShouldBeRefused()
    {
        var create = await _Client.PostAsJsonAsync("/api/pbs", ApiFactory.FakePbsServer("PBS prod", DatacenterProtection.Production) with { TokenId = ApiFactory.FakePbsToken });
        var pbs = (await create.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!.Data!;
        await ProductionPasskeyTestSetup.SetForTesterAsync(_Factory.Services);
        try
        {
            async Task<System.Net.HttpStatusCode> UpgradeAsync(PasskeyPlan plan)
            {
                await ProductionPasskeyTestSetup.SignAsync(_Client, pbs.Id, plan);
                return (await _Client.PostAsJsonAsync($"/api/pbs/{pbs.Id}/upgrade", new { }, ApiFactory.Json)).StatusCode;
            }

            var other = await UpgradeAsync(PasskeyPlan.ForAudit(AuditActions.PbsRemote, kind: EndpointKind.Pbs));
            var own = await UpgradeAsync(PasskeyPlan.ForTool(ToolIds.PbsUpgrade, kind: EndpointKind.Pbs));

            Assert.That((other, own), Is.EqualTo((System.Net.HttpStatusCode.Forbidden, System.Net.HttpStatusCode.OK)));
        }
        finally
        {
            await ProductionPasskeyTestSetup.SetAsync(_Factory.Services, false);
        }
    }
}
