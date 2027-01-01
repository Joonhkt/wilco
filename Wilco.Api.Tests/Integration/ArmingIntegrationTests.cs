using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Settings;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Arming by code to retype, end to end against the fake Proxmox: datacenter, PBS server and production lab datacenter,
///     reasoned and audited refusals, single use, disabled setting, "view as".
/// </summary>
[TestFixture]
public sealed class ArmingIntegrationTests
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

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Arm_WhenProductionWithoutCode_ShouldRefuseAndAuditTheFailure()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);

        var (response, body) = await _Client.PostArmAsync(ArmingHttp.DatacenterArming(dc.Id), null);
        var after = await _Client.GetFromJsonAsync<ApiResponse<DatacenterDto>>($"/api/datacenters/{dc.Id}", ApiFactory.Json);
        var audit = await ArmAuditAsync(dc.Id);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(body!.Error!.Code, Is.EqualTo(ApiErrorCodes.ArmingCodeRequired));
            Assert.That(after!.Data!.Arming.IsArmed, Is.False);
            Assert.That(audit.Any(e => e is { Success: false, EntityType: AuditEntityTypes.Security } && e.EntityId == dc.Id), Is.True);
        });
    }

    [Test]
    public async Task Arm_WhenCodeCopied_ShouldArmOnceAndRefuseTheSameCodeAgain()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);
        var url = ArmingHttp.DatacenterArming(dc.Id);
        var challenge = await _Client.GetChallengeAsync(url);
        var copied = new ArmRequest { ChallengeId = challenge.ChallengeId, Code = challenge.Code };

        var (first, armed) = await _Client.PostArmAsync(url, copied);
        await _Client.DeleteAsync(url);
        var (again, refused) = await _Client.PostArmAsync(url, copied);

        Assert.Multiple(() =>
        {
            Assert.That(challenge.Required, Is.True);
            Assert.That(challenge.Code, Does.Match("^[0-9]{4}$"));
            Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(armed!.Data!.IsArmed, Is.True);
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(refused!.Error!.Code, Is.EqualTo(ApiErrorCodes.ArmingCodeRequired));
        });
    }

    [Test]
    public async Task Arm_WhenWrongCode_ShouldRefuseKeepTheCodeAndNeverWriteItInTheAudit()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);
        var url = ArmingHttp.DatacenterArming(dc.Id);
        var challenge = await _Client.GetChallengeAsync(url);
        var wrong = ((int.Parse(challenge.Code!, CultureInfo.InvariantCulture) + 1) % 10_000).ToString("D4", CultureInfo.InvariantCulture);

        var (response, body) = await _Client.PostArmAsync(url, new ArmRequest { ChallengeId = challenge.ChallengeId, Code = wrong });
        var (_, armed) = await _Client.PostArmAsync(url, new ArmRequest { ChallengeId = challenge.ChallengeId, Code = challenge.Code });
        var audit = await ArmAuditAsync(dc.Id);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(body!.Error!.Code, Is.EqualTo(ApiErrorCodes.ArmingCodeWrong));
            Assert.That(armed!.Data!.IsArmed, Is.True, "le même code reste valable après une erreur");
            Assert.That(audit.Count(e => !e.Success), Is.EqualTo(1));
            Assert.That(audit.Count(e => e.Success), Is.EqualTo(1));
            // The reason of the refusal, never the typed code nor the shown code.
            Assert.That(audit.Where(e => !e.Success).Select(e => e.Details ?? "")
                .Any(d => d.Contains(wrong, StringComparison.Ordinal) || d.Contains(challenge.Code!, StringComparison.Ordinal)), Is.False);
        });
    }

    [Test]
    public async Task Arm_WhenSettingDisabled_ShouldArmWithoutCode()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);
        var url = ArmingHttp.DatacenterArming(dc.Id);
        await SaveSettingAsync(SecuritySettings.ArmingCodeRequired.Key, "false");
        try
        {
            var challenge = await _Client.GetChallengeAsync(url);
            var (response, body) = await _Client.PostArmAsync(url, null);

            Assert.Multiple(() =>
            {
                Assert.That(challenge.Required, Is.False);
                Assert.That(challenge.Code, Is.Null);
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                Assert.That(body!.Data!.IsArmed, Is.True);
            });
        }
        finally
        {
            using var reset = await _Client.DeleteAsync($"/api/settings/{SecuritySettings.ArmingCodeRequired.Key}");
            Assert.That(reset.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }
    }

    [Test]
    public async Task ArmPbs_WhenProduction_ShouldRequireTheCode()
    {
        var create = await _Client.PostAsJsonAsync("/api/pbs", ApiFactory.FakePbsServer("PBS prod", DatacenterProtection.Production));
        var server = (await create.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!;
        Assert.That(server.Success, Is.True, server.Error?.Message);
        var id = server.Data!.Id;

        var (response, body) = await _Client.PostArmAsync(ArmingHttp.PbsArming(id), null);
        var armed = await _Client.ArmPbsAsync(id);
        var audit = await ArmAuditAsync(id);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(body!.Error!.Code, Is.EqualTo(ApiErrorCodes.ArmingCodeRequired));
            Assert.That(armed.ArmedUntil, Is.Not.Null);
            Assert.That(audit.Count(e => !e.Success), Is.EqualTo(1));
        });
    }

    [Test]
    public async Task ArmLabo_WhenLaboDatacenterIsProduction_ShouldRequireTheCodeAndAuditTheFailure()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);
        using var settings = await _Client.PutAsJsonAsync("/api/labo/admin/settings",
            new LaboSettingsDto { DatacenterId = dc.Id, Pool = "labo", Bridge = "vmbr1", VlanTag = 30 }, ApiFactory.Json);
        Assert.That(settings.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        var (response, body) = await _Client.PostArmAsync(ArmingHttp.LaboArming, null);
        var armed = await _Client.ArmLaboAsync();
        var status = await _Client.GetFromJsonAsync<ApiResponse<ArmingStatusDto>>(ArmingHttp.LaboArming, ApiFactory.Json);
        // Another machine of the same datacenter: the arming of the lab does not cover it.
        var elsewhere = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/guests/111/power", new PowerRequest { Action = PowerAction.Start }, ApiFactory.Json);
        var audit = await ArmAuditAsync(dc.Id);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(body!.Error!.Code, Is.EqualTo(ApiErrorCodes.ArmingCodeRequired));
            Assert.That(armed.ArmedUntil, Is.Not.Null);
            Assert.That(status!.Data!.IsArmed, Is.True);
            Assert.That(elsewhere.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "hors du labo : pas armé");
            Assert.That(audit.Any(e => e is { Success: false, EntityType: AuditEntityTypes.Security } && e.Details!.StartsWith("Armement pour le labo", StringComparison.Ordinal)),
                Is.True);
            // A successful lab arming is also a "Security" entry (as for a datacenter or a PBS).
            Assert.That(audit.Any(e => e is { Success: true, EntityType: AuditEntityTypes.Security } &&
                                       e.Details!.StartsWith("Armement pour le labo, jusqu'à", StringComparison.Ordinal)),
                Is.True);
        });
    }

    [Test]
    public async Task Challenge_WhenViewingAsSomeoneElse_ShouldBeRefused()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);
        using var challenge = new HttpRequestMessage(HttpMethod.Post, ArmingHttp.DatacenterArming(dc.Id) + "/challenge");
        challenge.Headers.Add("X-Wilco-View-As", "user:quelquun");
        using var arm = new HttpRequestMessage(HttpMethod.Post, ArmingHttp.DatacenterArming(dc.Id)) { Content = JsonContent.Create(new ArmRequest()) };
        arm.Headers.Add("X-Wilco-View-As", "user:quelquun");

        using var challengeResponse = await _Client.SendAsync(challenge);
        using var armResponse = await _Client.SendAsync(arm);

        Assert.Multiple(() =>
        {
            Assert.That(challengeResponse.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(armResponse.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    [Test]
    public async Task Challenge_WhenTestDatacenter_ShouldAskNoCode()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);

        var challenge = await _Client.GetChallengeAsync(ArmingHttp.DatacenterArming(dc.Id));

        Assert.That(challenge.Required, Is.False);
    }

    private async Task<IReadOnlyList<AuditEntryDto>> ArmAuditAsync(string datacenterId)
    {
        var page = await _Client.GetFromJsonAsync<ApiResponse<AuditPage>>($"/api/audit?datacenterId={datacenterId}&action={AuditActions.Arm}", ApiFactory.Json);
        return page!.Data!.Items;
    }

    private async Task SaveSettingAsync(string key, string value)
    {
        using var response = await _Client.PutAsJsonAsync($"/api/settings/{key}", new SettingUpdateRequest { Value = value }, ApiFactory.Json);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }
}
