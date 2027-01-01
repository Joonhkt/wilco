using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.Connecteur.Proxmox;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Mandate of an API/MCP key end to end: given with the code by the key's person, an action of the key on
///     production passes without asking anything and the use is audited with the mandate number; other action or other VM, lapsed mandate, reduced key,
///     call by the key, wrong code: nothing. The code goes out by mail and in the bell, never in the response; another person who can decide
///     on an arming request of the key also gives a mandate, a person who cannot is refused.
/// </summary>
[TestFixture]
public sealed partial class ApiTokenMandateIntegrationTests
{
    private static readonly string _MasterKey = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Dc = null!;
    private ObjectGroupDto _Group = null!;
    private DatacenterRecord _Record = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string> { ["Encryption:MasterKey"] = _MasterKey });
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        _Dc = await ApiFactory.CreateDatacenterAsync(_Client);
        _Record = (await _Factory.Services.GetRequiredService<IDatacenterRepository>().GetAsync(_Dc.Id, CancellationToken.None))!;
        // VM 107: stopped in the fake cluster (start allowed by its state); alone in the group.
        var response = await _Client.PostAsJsonAsync("/api/rights/objects/groups", new ObjectGroupUpsertRequest
        {
            Name = "mandat-" + Guid.NewGuid().ToString("N")[..6],
            Members = [new ObjectGroupMemberDto { Type = ObjectMemberType.Vm, Id = AccessRules.VmScopeId(_Dc.Id, 107), Label = "vm107" }]
        });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<ObjectGroupDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        _Group = body.Data!;
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Power_WhenAMandateCoversTheGestureAndVm_ShouldPassWithoutArmingAndAuditTheUse()
    {
        var (key, id) = await KeyAsync("mdt-usage");
        using var agent = key;
        var before = await PowerAsync(agent, 107);
        var mandate = await GiveAsync(id, [TokenArmingRules.Start]);

        var after = await PowerAsync(agent, 107);

        var list = await ListAsync(id);
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<AuditDbContext>>().CreateDbContextAsync();
        var uses = await db.AuditLog.AsNoTracking().Where(a => a.Action == AuditActions.ApiTokenMandateUse && a.DatacenterId == _Dc.Id).ToListAsync();
        Assert.Multiple(() =>
        {
            Assert.That(before.Error?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked), "verrouillé sans mandat");
            Assert.That(mandate is { State: ApiTokenMandateState.Active, DaysLeft: 30 }, Is.True, "30 jours par défaut");
            Assert.That(after.Success, Is.True, after.Error?.Message);
            Assert.That(uses.Count(a => a.Details!.Contains($"mandat n° {mandate.Id}", StringComparison.Ordinal)), Is.EqualTo(1), "un usage audité, n° du mandat");
            Assert.That(list.Mandates.Single(m => m.Id == mandate.Id).Uses, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task Allows_WhenTheWriteIsAnotherGestureOrAnotherVm_ShouldNotArm()
    {
        var (key, id) = await KeyAsync("mdt-portee");
        key.Dispose();
        await GiveAsync(id, [TokenArmingRules.Snapshot]);

        Assert.Multiple(async () =>
        {
            Assert.That(await AllowsAsync(id, "nodes/pve1/qemu/107/snapshot"), Is.True, "geste et VM du mandat");
            Assert.That(await AllowsAsync(id, "nodes/pve1/qemu/107/status/stop"), Is.False, "autre geste");
            Assert.That(await AllowsAsync(id, "nodes/pve1/qemu/111/snapshot"), Is.False, "VM hors du groupe");
            Assert.That(await AllowsAsync(id + 1000, "nodes/pve1/qemu/107/snapshot"), Is.False, "autre clé");
        });
    }

    [Test]
    public async Task Allows_WhenTheMandateHasEnded_ShouldNotArm()
    {
        var (key, id) = await KeyAsync("mdt-fin");
        key.Dispose();
        var mandate = await GiveAsync(id, [TokenArmingRules.Snapshot]);
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
            await db.ApiTokenMandates.Where(m => m.Id == mandate.Id).ExecuteUpdateAsync(s => s.SetProperty(m => m.EndsAt, DateTimeOffset.UtcNow.AddMinutes(-1)));

        var allowed = await AllowsAsync(id, "nodes/pve1/qemu/107/snapshot");

        Assert.Multiple(async () =>
        {
            Assert.That(allowed, Is.False);
            Assert.That((await ListAsync(id)).Mandates.Single(m => m.Id == mandate.Id).State, Is.EqualTo(ApiTokenMandateState.Ended));
        });
    }

    [Test]
    public async Task Withdraw_WhenTheMandateHadAlreadyOpenedAGesture_ShouldCutItToo()
    {
        var (key, id) = await KeyAsync("mdt-retrait");
        key.Dispose();
        var mandate = await GiveAsync(id, [TokenArmingRules.Snapshot]);
        var arming = _Factory.Services.GetRequiredService<IArmingService>();
        var armingId = AppUser.ArmingIdOf(await OwnerAsync(id), id);
        using var opened = arming.EnterToolGrant(armingId, _Record, DateTimeOffset.UtcNow.AddMinutes(10));
        var before = arming.IsArmed(armingId, _Record);

        var withdrawn = await _Client.DeleteAsync($"/api/me/tokens/{id}/mandates/{mandate.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(withdrawn.IsSuccessStatusCode, Is.True);
            Assert.That((before, arming.IsArmed(armingId, _Record)), Is.EqualTo((true, false)));
        });
    }

    [Test]
    public async Task UpdateScope_WhenTheKeyLosesTheGesture_ShouldMakeTheMandateFall()
    {
        var (key, id) = await KeyAsync("mdt-reduite");
        key.Dispose();
        var mandate = await GiveAsync(id, [TokenArmingRules.Snapshot]);

        var narrowed = await _Client.PutAsJsonAsync($"/api/me/tokens/{id}/scope", new ApiTokenScopeRequest { Scope = ApiTokenScopes.ReadAll });
        var allowed = await AllowsAsync(id, "nodes/pve1/qemu/107/snapshot");

        var after = (await ListAsync(id)).Mandates.Single(m => m.Id == mandate.Id);
        Assert.Multiple(() =>
        {
            Assert.That(narrowed.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(allowed, Is.False);
            Assert.That(after.State, Is.EqualTo(ApiTokenMandateState.Fallen));
            Assert.That(after.FallText, Does.StartWith("La clé ne peut plus"));
        });
    }

    [Test]
    public async Task Create_WhenCalledByTheKeyItself_ShouldBeRefused()
    {
        var (key, id) = await KeyAsync("mdt-soi");
        using var agent = key;

        var challenge = await agent.PostAsJsonAsync($"/api/me/tokens/{id}/mandates/challenge", Request([TokenArmingRules.Start]));
        var create = await agent.PostAsJsonAsync($"/api/me/tokens/{id}/mandates", Request([TokenArmingRules.Start]) with { Code = "0000", ChallengeId = "x" });

        Assert.Multiple(async () =>
        {
            Assert.That(challenge.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(create.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await ListAsync(id)).Mandates, Is.Empty);
        });
    }

    [Test]
    public async Task Create_WhenTheCodeIsWrong_ShouldGiveNothing()
    {
        var (key, id) = await KeyAsync("mdt-code");
        key.Dispose();
        var challenge = await PostAsync<ApiTokenMandateChallengeDto>($"/api/me/tokens/{id}/mandates/challenge", Request([TokenArmingRules.Start]));
        Assert.That(challenge.Data?.Challenge, Is.Not.Null.And.Property(nameof(ArmingChallengeDto.Required)).True, challenge.Error?.Message);
        var right = await BellCodeAsync(_Factory, await OwnerAsync(id));
        var wrong = right == "1111" ? "2222" : "1111";

        var response = await _Client.PostAsJsonAsync($"/api/me/tokens/{id}/mandates",
            Request([TokenArmingRules.Start]) with { ChallengeId = challenge.Data.Challenge.ChallengeId, Code = wrong });

        Assert.Multiple(async () =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await ListAsync(id)).Mandates, Is.Empty);
        });
    }

    [Test]
    public async Task Create_WhenTheSameMandateIsStillActive_ShouldRefuseTheSecond()
    {
        var (key, id) = await KeyAsync("mdt-double");
        key.Dispose();
        await GiveAsync(id, [TokenArmingRules.Start]);
        var challenge = await PostAsync<ApiTokenMandateChallengeDto>($"/api/me/tokens/{id}/mandates/challenge", Request([TokenArmingRules.Start]));

        var response = await _Client.PostAsJsonAsync($"/api/me/tokens/{id}/mandates",
            Request([TokenArmingRules.Start]) with { ChallengeId = challenge.Data!.Challenge.ChallengeId, Code = await BellCodeAsync(_Factory, await OwnerAsync(id)) });

        Assert.Multiple(async () =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That((await ListAsync(id)).Mandates, Has.Count.EqualTo(1));
        });
    }

    // The code goes out for a precise request (actions, group, duration, stated in the mail): another request with this code is refused without
    // using it, it stays good for its own (actions in another order included).
    [Test]
    public async Task Create_WhenTheRequestDiffersFromTheMailedOne_ShouldRefuseItAndKeepTheCodeForTheMailedOne()
    {
        var (key, id) = await KeyAsync("mdt-lie");
        key.Dispose();
        var mailed = Request([TokenArmingRules.Reboot, TokenArmingRules.Start]) with { Days = 3 };
        var challenge = await PostAsync<ApiTokenMandateChallengeDto>($"/api/me/tokens/{id}/mandates/challenge", mailed);
        Assert.That(challenge.Data?.Challenge, Is.Not.Null.And.Property(nameof(ArmingChallengeDto.Required)).True, challenge.Error?.Message);
        var copy = mailed with { ChallengeId = challenge.Data.Challenge.ChallengeId, Code = await BellCodeAsync(_Factory, await OwnerAsync(id)) };

        var otherGestures = await _Client.PostAsJsonAsync($"/api/me/tokens/{id}/mandates", copy with { Gestures = [TokenArmingRules.Reboot] });
        var longer = await _Client.PostAsJsonAsync($"/api/me/tokens/{id}/mandates", copy with { Days = 90 });
        var sameInAnotherOrder = await PostAsync<ApiTokenMandateDto>($"/api/me/tokens/{id}/mandates",
            copy with { Gestures = [TokenArmingRules.Start, TokenArmingRules.Reboot] });

        var otherBody = await otherGestures.Content.ReadFromJsonAsync<ApiResponse<ApiTokenMandateDto>>(ApiFactory.Json);
        var longerBody = await longer.Content.ReadFromJsonAsync<ApiResponse<ApiTokenMandateDto>>(ApiFactory.Json);
        var mandates = (await ListAsync(id)).Mandates;
        Assert.Multiple(() =>
        {
            Assert.That(otherGestures.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "autres gestes");
            Assert.That(otherBody!.Error?.Message, Is.EqualTo(Messages.Error_Arming_CodeMismatch));
            Assert.That(longer.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "autre durée");
            Assert.That(longerBody!.Error?.Message, Is.EqualTo(Messages.Error_Arming_CodeMismatch));
            Assert.That(sameInAnotherOrder.Success, Is.True, sameInAnotherOrder.Error?.Message);
            Assert.That(mandates, Has.Count.EqualTo(1));
            Assert.That(mandates[0].EndsAt, Is.LessThan(DateTimeOffset.UtcNow.AddDays(4)), "durée du mail");
        });
    }

    // Code already used, code of another request, code worn out by too many errors: each its own reason, never "retype the code".
    [Test]
    public async Task Create_WhenTheCodeIsUsedUnknownOrExhausted_ShouldSayWhy()
    {
        var (key, id) = await KeyAsync("mdt-raison");
        key.Dispose();
        var url = $"/api/me/tokens/{id}/mandates";
        var challenge = await PostAsync<ApiTokenMandateChallengeDto>(url + "/challenge", Request([TokenArmingRules.Start]));
        var copy = Request([TokenArmingRules.Start]) with { ChallengeId = challenge.Data!.Challenge.ChallengeId, Code = await BellCodeAsync(_Factory, await OwnerAsync(id)) };
        var given = await PostAsync<ApiTokenMandateDto>(url, copy);
        Assert.That(given.Success, Is.True, given.Error?.Message);
        var reused = await PostAsync<ApiTokenMandateDto>(url, copy);
        var unknown = await PostAsync<ApiTokenMandateDto>(url, copy with { ChallengeId = Guid.NewGuid().ToString("N") });

        var second = await PostAsync<ApiTokenMandateChallengeDto>(url + "/challenge", Request([TokenArmingRules.Reboot]));
        var right = await BellCodeAsync(_Factory, await OwnerAsync(id));
        var retry = Request([TokenArmingRules.Reboot]) with { ChallengeId = second.Data!.Challenge.ChallengeId, Code = right == "1111" ? "2222" : "1111" };
        for (var i = 0; i < 3; i++)
            await PostAsync<ApiTokenMandateDto>(url, retry);
        var exhausted = await PostAsync<ApiTokenMandateDto>(url, retry with { Code = right });

        Assert.Multiple(() =>
        {
            Assert.That(reused.Error?.Message, Is.EqualTo(Messages.Error_Arming_CodeUsed), "déjà servi");
            Assert.That(unknown.Error?.Message, Is.EqualTo(Messages.Error_Arming_CodeUnknown), "autre demande");
            Assert.That(exhausted.Error?.Message, Is.EqualTo(Messages.Error_Arming_CodeExhausted), "trop d'erreurs");
        });
    }

    // Duration outside 1 to N days: refused with the bounds, never silently adjusted.
    [TestCase(0)]
    [TestCase(-5)]
    [TestCase(91)]
    [TestCase(int.MaxValue)]
    public async Task Challenge_WhenTheDaysAreOutOfRange_ShouldRefuseWithTheRange(int days)
    {
        var (key, id) = await KeyAsync("mdt-jours-" + Guid.NewGuid().ToString("N")[..4]);
        key.Dispose();

        var response = await _Client.PostAsJsonAsync($"/api/me/tokens/{id}/mandates/challenge", Request([TokenArmingRules.Start]) with { Days = days });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<ApiTokenMandateChallengeDto>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(body!.Error?.Message, Does.Contain("90"));
        });
    }

    [Test]
    public async Task Challenge_WhenACodeIsNeeded_ShouldSendItOutOfBandAndNeverInTheResponse()
    {
        var (key, id) = await KeyAsync("mdt-hors-bande");
        key.Dispose();

        var response = await _Client.PostAsJsonAsync($"/api/me/tokens/{id}/mandates/challenge", Request([TokenArmingRules.Start]));
        var raw = await response.Content.ReadAsStringAsync();
        var body = System.Text.Json.JsonSerializer.Deserialize<ApiResponse<ApiTokenMandateChallengeDto>>(raw, ApiFactory.Json)!;
        var code = await BellCodeAsync(_Factory, await OwnerAsync(id));

        Assert.Multiple(() =>
        {
            Assert.That(body.Data!.Challenge.Required, Is.True);
            Assert.That(body.Data.Challenge.Code, Is.Null, "jamais dans la réponse");
            Assert.That(code, Has.Length.EqualTo(4), "dans la cloche de la personne");
            Assert.That(ArmingApproval.Shows(raw, code), Is.False);
        });
    }

    [Test]
    public async Task RequestMandate_WhenAnotherPersonCanDecideTheRequest_ShouldGiveTheMandate()
    {
        // Started first: a start ends the requests still pending.
        await using var other = await OtherAsync("approbateur@example.com", "DevOps");
        using var approver = other.CreateClient();
        var (key, id) = await KeyAsync("mdt-autre");
        using var agent = key;
        var arming = await agent.PostAsJsonAsync($"/api/datacenters/{_Dc.Id}/arming-requests",
            new TokenArmingRequestCreate { Gestures = [TokenArmingRules.Snapshot], VmIds = [107] });
        var request = (await arming.Content.ReadFromJsonAsync<ApiResponse<TokenArmingRequestDto>>(ApiFactory.Json))!.Data!;
        var url = $"/api/datacenters/{_Dc.Id}/arming-requests/{request.Id}/mandate";

        var seen = (await approver.GetFromJsonAsync<ApiResponse<TokenArmingRequestDto>>($"/api/datacenters/{_Dc.Id}/arming-requests/{request.Id}", ApiFactory.Json))!.Data!;
        var challenge = await approver.PostAsJsonAsync(url + "/challenge", Request([TokenArmingRules.Snapshot]));
        var challenged = (await challenge.Content.ReadFromJsonAsync<ApiResponse<ApiTokenMandateChallengeDto>>(ApiFactory.Json))!;
        Assert.That(challenged.Success, Is.True, challenged.Error?.Message);
        var code = await BellCodeAsync(other, await PersonIdAsync(approver));
        var given = await approver.PostAsJsonAsync(url, Request([TokenArmingRules.Snapshot]) with { ChallengeId = challenged.Data!.Challenge.ChallengeId, Code = code });
        var mandate = (await given.Content.ReadFromJsonAsync<ApiResponse<ApiTokenMandateDto>>(ApiFactory.Json))!;

        Assert.Multiple(async () =>
        {
            Assert.That(seen.CanGiveMandate, Is.True, "une personne qui peut décider de la demande");
            Assert.That(mandate.Success, Is.True, mandate.Error?.Message);
            Assert.That(mandate.Data?.GivenBy, Is.EqualTo("approbateur@example.com"));
            Assert.That(await AllowsAsync(id, "nodes/pve1/qemu/107/snapshot"), Is.True, "la clé agit sous ce mandat");
        });
    }

    [Test]
    public async Task RequestMandate_WhenThePersonCannotArm_ShouldBeRefused()
    {
        var (key, id) = await KeyAsync("mdt-refus");
        using var agent = key;
        var arming = await agent.PostAsJsonAsync($"/api/datacenters/{_Dc.Id}/arming-requests",
            new TokenArmingRequestCreate { Gestures = [TokenArmingRules.Snapshot], VmIds = [107] });
        var request = (await arming.Content.ReadFromJsonAsync<ApiResponse<TokenArmingRequestDto>>(ApiFactory.Json))!.Data!;
        await using var other = await OtherAsync("lecteur@example.com", "Support");
        using var reader = other.CreateClient();

        var challenge = await reader.PostAsJsonAsync($"/api/datacenters/{_Dc.Id}/arming-requests/{request.Id}/mandate/challenge", Request([TokenArmingRules.Snapshot]));

        Assert.Multiple(async () =>
        {
            Assert.That(challenge.StatusCode, Is.AnyOf(HttpStatusCode.Forbidden, HttpStatusCode.NotFound));
            Assert.That((await ListAsync(id)).Mandates, Is.Empty);
        });
    }

    [Test]
    public async Task Mandate_WhenTheProductionIsArmedByPasskey_ShouldBeRefusedAndAGivenOneShouldNotArm()
    {
        var (key, id) = await KeyAsync("mdt-passkey");
        key.Dispose();
        await GiveAsync(id, [TokenArmingRules.Snapshot]);
        await ProductionPasskeyTestSetup.SetAsync(_Factory.Services, true);
        try
        {
            var refused = await _Client.PostAsJsonAsync($"/api/me/tokens/{id}/mandates/challenge", Request([TokenArmingRules.Snapshot]));
            var arms = await AllowsAsync(id, "nodes/pve1/qemu/107/snapshot");

            Assert.Multiple(() =>
            {
                Assert.That(_Record.Protection, Is.EqualTo(DatacenterProtection.Production), "garde du test");
                Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "le code n'arme plus cette production");
                Assert.That(arms, Is.False, "mandat donné avant la passkey : n'arme plus");
            });
        }
        finally
        {
            await ProductionPasskeyTestSetup.SetAsync(_Factory.Services, false);
        }
    }

    /// <summary>Another person, on the same database (other identity, other roles).</summary>
    private async Task<ApiFactory> OtherAsync(string user, string roles)
    {
        var factory = new ApiFactory(roles, new Dictionary<string, string>
        {
            ["ConnectionStrings:Wilco"] = _Factory.ConnectionString, ["Authentication:DevUser"] = user, ["Encryption:MasterKey"] = _MasterKey
        });
        await factory.InitializeFakePveAsync();
        return factory;
    }

    /// <summary>The code sent outside the window: the bell line of this person (in memory, never in the database).</summary>
    private static Task<string> BellCodeAsync(ApiFactory factory, string personId)
    {
        var notices = factory.Services.GetRequiredService<BellNotices>().For(personId);
        var notice = notices.Count > 0 ? notices[^1] : null;
        Assert.That(notice, Is.Not.Null, "code dans la cloche");
        return Task.FromResult(System.Text.RegularExpressions.Regex.Match(notice!.Title, @"\d{4}").Value);
    }

    private async Task<string> OwnerAsync(long tokenId)
    {
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        return await db.ApiTokens.Where(t => t.Id == tokenId).Select(t => t.OwnerId).SingleAsync();
    }

    /// <summary>Identifier of a client's person: that of their first key.</summary>
    private async Task<string> PersonIdAsync(HttpClient client)
    {
        var created = await client.PostAsJsonAsync("/api/me/tokens", new ApiTokenCreateRequest { Name = "id-" + Guid.NewGuid().ToString("N")[..6], Days = 1 });
        var id = (await created.Content.ReadFromJsonAsync<ApiResponse<ApiTokenCreatedDto>>(ApiFactory.Json))!.Data!.Info.Id;
        return await OwnerAsync(id);
    }

    private ApiTokenMandateCreate Request(IReadOnlyList<string> gestures) => new() { Gestures = gestures, GroupId = _Group.Id };

    /// <summary>Mandate given as on screen: step 1 (code shown), then the code retyped.</summary>
    private async Task<ApiTokenMandateDto> GiveAsync(long id, IReadOnlyList<string> gestures)
    {
        var challenge = await PostAsync<ApiTokenMandateChallengeDto>($"/api/me/tokens/{id}/mandates/challenge", Request(gestures));
        Assert.That(challenge.Success, Is.True, challenge.Error?.Message);
        var given = await PostAsync<ApiTokenMandateDto>($"/api/me/tokens/{id}/mandates",
            Request(gestures) with { ChallengeId = challenge.Data!.Challenge.ChallengeId, Code = await BellCodeAsync(_Factory, await OwnerAsync(id)) });
        Assert.That(given.Success, Is.True, given.Error?.Message);
        return given.Data!;
    }

    private async Task<ApiTokenMandateListDto> ListAsync(long id) =>
        (await _Client.GetFromJsonAsync<ApiResponse<ApiTokenMandateListDto>>($"/api/me/tokens/{id}/mandates", ApiFactory.Json))!.Data!;

    private async Task<ApiResponse<T>> PostAsync<T>(string url, object body)
    {
        var response = await _Client.PostAsJsonAsync(url, body);
        return (await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json))!;
    }

    private async Task<(HttpClient Client, long Id)> KeyAsync(string name)
    {
        var created = await PostAsync<ApiTokenCreatedDto>("/api/me/tokens", new ApiTokenCreateRequest { Name = name, Days = 7, Scope = ApiTokenScopes.WriteAll });
        Assert.That(created.Success, Is.True, created.Error?.Message);
        var client = _Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", created.Data!.Token);
        return (client, created.Data.Info.Id);
    }

    /// <summary>Would the veto let this write of the key through (approval or mandate)?</summary>
    private async Task<bool> AllowsAsync(long tokenId, string path)
    {
        var user = new AppUser("tester@example.com", "tester@example.com", [], null, null) { TokenId = tokenId };
        var write = new ProxmoxWrite(HttpMethod.Post, path, new Dictionary<string, string?>());
        return await _Factory.Services.GetRequiredService<ITokenArmingGrants>().AllowsAsync(user, _Record, write, CancellationToken.None);
    }

    // MCP action on several VMs of which only one is covered by the mandate: nothing is done, the mandate is neither counted nor audited.
    [Test]
    public async Task McpMassGesture_WhenTheMandateCoversOnlyPartOfTheVms_ShouldNotCountTheMandate()
    {
        var created = await PostAsync<ApiTokenCreatedDto>("/api/me/tokens", new ApiTokenCreateRequest { Name = "mdt-partiel", Days = 7, Scope = ApiTokenScopes.WriteAll });
        Assert.That(created.Success, Is.True, created.Error?.Message);
        var mandate = await GiveAsync(created.Data!.Info.Id, [TokenArmingRules.Start]);
        Dictionary<string, object?> Power(string? previewId) => new() { ["datacenter"] = _Dc.Id, ["vmIds"] = new[] { 107, 101 }, ["action"] = "start", ["previewId"] = previewId };

        await using var mcp = await ConnectAsync(created.Data.Token);
        var preview = Text(await mcp.CallToolAsync("bulk_guests_power_job", Power(null)));
        var previewId = Regex.Match(preview, "previewId [:=] ([0-9a-f]{12})").Groups[1].Value;
        var asked = Text(await mcp.CallToolAsync("bulk_guests_power_job", Power(previewId)));

        var list = await ListAsync(created.Data.Info.Id);
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<AuditDbContext>>().CreateDbContextAsync();
        var uses = await db.AuditLog.AsNoTracking().Where(a => a.Action == AuditActions.ApiTokenMandateUse && a.DatacenterId == _Dc.Id).ToListAsync();
        Assert.Multiple(() =>
        {
            Assert.That(previewId, Is.Not.Empty, preview);
            Assert.That(asked, Does.StartWith("Rien n'est fait"), "la VM hors du mandat demande l'armement");
            Assert.That(list.Mandates.Single(m => m.Id == mandate.Id).Uses, Is.EqualTo(0), "rien n'est fait : le mandat n'est pas compté");
            Assert.That(uses.Any(a => a.Details!.Contains($"mandat n° {mandate.Id}", StringComparison.Ordinal)), Is.False, "ni audité");
        });
    }

    private async Task<McpClient> ConnectAsync(string token)
    {
        var http = _Factory.CreateClient();
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(http.BaseAddress!, "/mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + token }
        }, http, NullLoggerFactory.Instance, ownsHttpClient: true);
        return await McpClient.CreateAsync(transport);
    }

    private static string Text(CallToolResult result) => string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text));

    private async Task<ApiResponse<OperationResult>> PowerAsync(HttpClient client, int vmId)
    {
        var response = await client.PostAsJsonAsync($"/api/datacenters/{_Dc.Id}/guests/{vmId}/power", new PowerRequest { Action = PowerAction.Start });
        return (await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json))!;
    }
}
