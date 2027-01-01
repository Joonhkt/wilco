using Wilco.Connecteur.Proxmox;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Arming requested by an API token, approved through a link, end to end: request, approval for this token and these actions only,
///     refusal, expiry, audit under a same number.
/// </summary>
[TestFixture]
public sealed class TokenArmingIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        await ArmingApproval.AddPasskeyAsync(_Factory);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Request_WhenGranted_ShouldArmThatTokenForItsGesturesOnlyAndAuditUnderOneNumber()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);
        using var agent = await TokenClientAsync("ci-accord");

        // VM 107 and 111: stopped in the fake cluster (start allowed by their state).
        var before = await PowerAsync(agent, dc.Id, 107);
        var created = await CreateAsync(agent, dc.Id, new TokenArmingRequestCreate { Gestures = [TokenArmingRules.Start], VmIds = [107], Minutes = 5 });
        var seen = await GetAsync(_Client, dc.Id, created.Id);
        var granted = await DecideAsync(_Client, dc.Id, created.Id, "grant");
        var agentView = await GetAsync(agent, dc.Id, created.Id);
        var inScope = await PowerAsync(agent, dc.Id, 107);
        var otherVm = await PowerAsync(agent, dc.Id, 111);
        var person = await PowerAsync(_Client, dc.Id, 111);
        var again = await _Client.PostAsync($"{Url(dc.Id)}/{created.Id}/grant", null);

        var audit = await AuditAsync(dc.Id);
        Assert.Multiple(() =>
        {
            Assert.That(before.Error?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked), "verrouillé avant l'accord");
            Assert.That(created is { State: TokenArmingState.Pending, Minutes: 5, TokenName: "ci-accord" }, Is.True);
            Assert.That(created.Summary, Does.StartWith("Démarrer "));
            Assert.That(seen is { CanDecide: true, State: TokenArmingState.Pending, Protection: DatacenterProtection.Production }, Is.True);
            Assert.That(granted.State, Is.EqualTo(TokenArmingState.Granted));
            Assert.That(granted.GrantedUntil, Is.GreaterThan(DateTimeOffset.UtcNow.AddMinutes(4)).And.LessThan(DateTimeOffset.UtcNow.AddMinutes(6)));
            Assert.That(agentView is { State: TokenArmingState.Granted, CanDecide: false }, Is.True, "l'agent lit la réponse, sans pouvoir décider");
            Assert.That(inScope.Success, Is.True, inScope.Error?.Message);
            Assert.That(otherVm.Error?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked), "VM hors de la demande");
            Assert.That(person.Error?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked), "la personne, hors jeton, n'est pas armée");
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "une seule réponse");
            var request = audit.Single(a => a.Action == AuditActions.TokenArmingRequest && a.Details!.Contains($"demande n° {created.Id})", StringComparison.Ordinal));
            var grant = audit.Single(a => a.Action == AuditActions.TokenArmingGrant && a.Details!.Contains($"demande n° {created.Id})", StringComparison.Ordinal));
            Assert.That(request.OperationNumber, Is.Not.Null.And.StartsWith("2151"));
            Assert.That(grant.OperationNumber, Is.EqualTo(request.OperationNumber));
            Assert.That(created.OperationNumber, Is.EqualTo(request.OperationNumber));
        });
    }

    /// <summary>One of another version may not say which call it was for: it would open every write of its actions.</summary>
    [Test]
    public async Task Start_WhenAnApprovalIsLeftFromBefore_ShouldEndItWithWhatIsStillAsked()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);
        // Another test may have started it.
        _Factory.FakePveState.Guest((await GuestAsync(dc.Id, 107)).Summary.Node, "qemu", 107).Status = "stopped";
        _Factory.Services.GetRequiredService<IInventoryService>().Invalidate(dc.Id);
        using var agent = await TokenClientAsync("ci-restart");
        var approved = await CreateAsync(agent, dc.Id, new TokenArmingRequestCreate { Gestures = [TokenArmingRules.Start], VmIds = [107], Minutes = 5 });
        Assert.That((await DecideAsync(_Client, dc.Id, approved.Id, "grant")).State, Is.EqualTo(TokenArmingState.Granted));
        var asked = await CreateAsync(agent, dc.Id, new TokenArmingRequestCreate { Gestures = [TokenArmingRules.Start], VmIds = [111], Minutes = 5 });

        using (var next = ActivatorUtilities.CreateInstance<TokenArmingExpiry>(_Factory.Services))
        {
            await next.StartAsync(CancellationToken.None);
            await next.StopAsync(CancellationToken.None);
        }

        Assert.That((await PowerAsync(agent, dc.Id, 107)).Error?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
        var late = await _Client.PostAsync($"{Url(dc.Id)}/{asked.Id}/grant", null);
        Assert.That(late.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
    }

    /// <summary>"Allow" on a production that is not armed by passkey: one click, without any passkey.</summary>
    [Test]
    public async Task Grant_WhenTheProductionIsNotArmedByPasskey_ShouldNeedOneClickOnly()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);
        using var agent = await TokenClientAsync("ci-clic");
        var request = await CreateAsync(agent, dc.Id, new TokenArmingRequestCreate { Gestures = [TokenArmingRules.Start], VmIds = [107] });

        var clicked = await ArmingApproval.PostAsync(_Client, $"{Url(dc.Id)}/{request.Id}/grant", null);

        Assert.That(clicked.Data is { State: TokenArmingState.Granted, Challenge: null }, Is.True, clicked.Error?.Message);
    }

    /// <summary>"Allow" on a production armed by passkey: the click alone grants nothing, only the passkey that signs this very request does, once.</summary>
    [Test]
    public async Task Grant_WhenThePasskeyDoesNotSignThisRequest_ShouldGrantNothing()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);
        using var agent = await TokenClientAsync("ci-signature");
        var first = await CreateAsync(agent, dc.Id, new TokenArmingRequestCreate { Gestures = [TokenArmingRules.Start], VmIds = [107] });
        var second = await CreateAsync(agent, dc.Id, new TokenArmingRequestCreate { Gestures = [TokenArmingRules.Stop], VmIds = [107] });

        await ProductionPasskeyTestSetup.SetAsync(_Factory.Services, true);
        try
        {
            var clicked = await ArmingApproval.PostAsync(_Client, $"{Url(dc.Id)}/{first.Id}/grant", null);
            var afterClick = await GetAsync(_Client, dc.Id, first.Id);
            Assert.That(afterClick.State, Is.EqualTo(TokenArmingState.Pending), "un clic seul n'accorde rien");
            var signature = ArmingApproval.Simulated(clicked.Data!.Challenge!);
            var onAnother = await ArmingApproval.PostAsync(_Client, $"{Url(dc.Id)}/{second.Id}/grant", signature);
            var other = await GetAsync(_Client, dc.Id, second.Id);
            var signed = await ArmingApproval.GrantAsync(_Client, $"{Url(dc.Id)}/{first.Id}/grant");

            Assert.Multiple(() =>
            {
                Assert.That(clicked.Data.Challenge, Is.Not.Null);
                Assert.That(onAnother.Success, Is.False, "signature d'une autre demande");
                Assert.That(other.State, Is.EqualTo(TokenArmingState.Pending));
                Assert.That(signed is { State: TokenArmingState.Granted, Challenge: null }, Is.True);
            });
        }
        finally
        {
            await ProductionPasskeyTestSetup.SetAsync(_Factory.Services, false);
        }
    }

    [Test]
    public async Task Grant_WhenThePersonHasNoPasskey_ShouldRefuseAndStillLetThemRefuse()
    {
        var factory = new ApiFactory();
        await factory.InitializeFakePveAsync();
        await using var owned = factory;
        using var person = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(person);
        var created = await person.PostAsJsonAsync("/api/me/tokens", new ApiTokenCreateRequest { Name = "ci-sans-passkey", Scope = ApiTokenScopes.WriteAll });
        using var agent = factory.CreateClient();
        agent.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            (await created.Content.ReadFromJsonAsync<ApiResponse<ApiTokenCreatedDto>>(ApiFactory.Json))!.Data!.Token);
        var request = await CreateAsync(agent, dc.Id, new TokenArmingRequestCreate { Gestures = [TokenArmingRules.Start], VmIds = [107] });
        // On since: a key that writes is signed itself when it is made under this setting.
        await ProductionPasskeyTestSetup.SetAsync(factory.Services, true);

        var grant = await person.PostAsync($"{Url(dc.Id)}/{request.Id}/grant", null);
        var after = await GetAsync(person, dc.Id, request.Id);
        var refused = await ArmingApproval.PostAsync(person, $"{Url(dc.Id)}/{request.Id}/refuse", null);

        Assert.Multiple(() =>
        {
            Assert.That(grant.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(after.State, Is.EqualTo(TokenArmingState.Pending));
            Assert.That(refused.Data?.State, Is.EqualTo(TokenArmingState.Refused), "refuser ne demande pas de passkey");
        });
    }

    [Test]
    public async Task Grant_WhenTheWriteIsAnotherGestureOrAnotherToken_ShouldNotArm()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);
        using var agent = await TokenClientAsync("ci-portee");
        var created = await CreateAsync(agent, dc.Id,
            new TokenArmingRequestCreate { Gestures = [TokenArmingRules.Migrate], VmIds = [100], TargetNode = "pve2" });
        await DecideAsync(_Client, dc.Id, created.Id, "grant");
        var grants = _Factory.Services.GetRequiredService<ITokenArmingGrants>();
        var record = (await _Factory.Services.GetRequiredService<IDatacenterRepository>().GetAsync(dc.Id, CancellationToken.None))!;
        var tokenUser = new AppUser("tester@example.com", "tester@example.com", [], null, null) { TokenId = await TokenIdAsync("ci-portee") };

        async Task<bool> Allows(AppUser user, HttpMethod method, string path, params (string, string?)[] form) =>
            await grants.AllowsAsync(user, record, new ProxmoxWrite(method, path, form.ToDictionary(f => f.Item1, f => f.Item2)), CancellationToken.None);

        var migrate = await Allows(tokenUser, HttpMethod.Post, "nodes/pve1/qemu/100/migrate", ("target", "pve2"));
        var otherNode = await Allows(tokenUser, HttpMethod.Post, "nodes/pve1/qemu/100/migrate", ("target", "pve3"));
        var stop = await Allows(tokenUser, HttpMethod.Post, "nodes/pve1/qemu/100/status/stop");
        var config = await Allows(tokenUser, HttpMethod.Put, "nodes/pve1/qemu/100/config", ("memory", "4096"));
        var otherToken = await Allows(tokenUser with { TokenId = tokenUser.TokenId + 1000 }, HttpMethod.Post, "nodes/pve1/qemu/100/migrate", ("target", "pve2"));
        var noToken = await Allows(tokenUser with { TokenId = null }, HttpMethod.Post, "nodes/pve1/qemu/100/migrate", ("target", "pve2"));

        Assert.Multiple(() =>
        {
            Assert.That(migrate, Is.True);
            Assert.That(otherNode, Is.False, "autre nœud cible");
            Assert.That(stop, Is.False, "geste hors de la demande");
            Assert.That(config, Is.False, "écriture qui n'est pas un geste demandable");
            Assert.That(otherToken, Is.False, "autre jeton");
            Assert.That(noToken, Is.False, "la personne dans l'interface");
        });
    }

    [Test]
    public async Task Rights_WhenTheKeyIsOverByTheShorterLifeOfFrozenRights_ShouldBeNone()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);
        using var agent = await TokenClientAsync("ci-figee");
        var created = await CreateAsync(agent, dc.Id, new TokenArmingRequestCreate { Gestures = [TokenArmingRules.Start], VmIds = [107] });
        var before = await GetAsync(_Client, dc.Id, created.Id);
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
            await db.ApiTokens.Where(t => t.Name == "ci-figee")
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.CreatedAt, DateTimeOffset.UtcNow.AddDays(-30)).SetProperty(t => t.ExpiresAt, DateTimeOffset.UtcNow.AddDays(30)));

        var after = await GetAsync(_Client, dc.Id, created.Id);

        Assert.That((before.Rights is { Count: > 0 }, after.Rights is { Count: > 0 }), Is.EqualTo((true, false)), "this key no longer signs in");
    }

    [Test]
    public async Task BulkMigrate_WhenTheGrantCoversEachVm_ShouldRunTheJobAndRefuseAVmOutOfIt()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);
        using var agent = await TokenClientAsync("ci-lot");
        var first = await GuestAsync(dc.Id, 102);
        var second = await GuestAsync(dc.Id, 104);
        Assume.That(first.Summary.Node, Is.Not.EqualTo(second.Summary.Node));
        var target = second.Summary.Node;
        GuestTarget[] onlyFirst = [new() { DatacenterId = dc.Id, VmId = 102, Name = first.Summary.Name }];

        var before = await BulkMigrateAsync(agent, target, onlyFirst);
        var created = await CreateAsync(agent, dc.Id, new TokenArmingRequestCreate { Gestures = [TokenArmingRules.Migrate], VmIds = [102], TargetNode = target });
        var seen = await GetAsync(_Client, dc.Id, created.Id);
        await DecideAsync(_Client, dc.Id, created.Id, "grant");
        var outOfGrant = await BulkMigrateAsync(agent, first.Summary.Node, [new() { DatacenterId = dc.Id, VmId = 104, Name = second.Summary.Name }]);
        var started = await BulkMigrateAsync(agent, target, onlyFirst);
        Assert.That(started.Success, Is.True, started.Error?.Message);
        var job = await WaitFinishedAsync(started.Data!.Id);

        Assert.Multiple(() =>
        {
            Assert.That(before.Error?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked), "verrouillé avant l'accord");
            Assert.That(seen.Rights, Is.EqualTo(new[] { "Migration des VM" }), "droits du jeton pour ce geste");
            Assert.That(outOfGrant.Error?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked), "VM hors de l'accord");
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => s.Message)));
        });
    }

    /// <summary>
    ///     The rights shown to the person approving are those of the key (its limit), never those of the whole person: a "Docker"-only
    ///     key (arming allowed as soon as it writes) that requests a migration has no right to migrate, the page must not lend it "VM migration".
    /// </summary>
    [Test]
    public async Task Rights_WhenTheKeyDomainsDoNotOpenTheGesture_ShouldShowNone()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);
        using var agent = await TokenClientAsync("ci-cle-docker", "docker:w");
        var created = await CreateAsync(agent, dc.Id,
            new TokenArmingRequestCreate { Gestures = [TokenArmingRules.Migrate], VmIds = [100], TargetNode = "pve2" });

        var seen = await GetAsync(_Client, dc.Id, created.Id);

        Assert.That(seen.Rights, Is.Empty, "la clé n'ouvre pas les VM : aucun droit pour ce geste");
    }

    [Test]
    public async Task Request_WhenRefused_ShouldStayLockedAndAuditTheRefusalUnderTheSameNumber()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);
        using var agent = await TokenClientAsync("ci-refus");
        var created = await CreateAsync(agent, dc.Id, new TokenArmingRequestCreate { Gestures = [TokenArmingRules.Start], VmIds = [111] });

        var refused = await DecideAsync(_Client, dc.Id, created.Id, "refuse");
        var start = await PowerAsync(agent, dc.Id, 111);

        var audit = await AuditAsync(dc.Id);
        Assert.Multiple(() =>
        {
            Assert.That(refused is { State: TokenArmingState.Refused, GrantedUntil: null, DecidedBy: "tester@example.com" }, Is.True);
            Assert.That(start.Error?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
            Assert.That(audit.Single(a => a.Action == AuditActions.TokenArmingRefuse).OperationNumber, Is.EqualTo(created.OperationNumber));
        });
    }

    [Test]
    public async Task Request_WhenNoAnswerBeforeItsDeadline_ShouldExpireOnceAuditItAndRefuseALateAnswer()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);
        using var agent = await TokenClientAsync("ci-echeance");
        var created = await CreateAsync(agent, dc.Id, new TokenArmingRequestCreate { Gestures = [TokenArmingRules.Reboot], VmIds = [100] });
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
            await db.TokenArmingRequests.Where(r => r.Id == created.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)));

        // Background monitoring may make it drop first: the expiry is audited only once, whatever the pass.
        await _Factory.Services.GetRequiredService<ITokenArmingService>().ExpireDueAsync(CancellationToken.None);
        var agentView = await GetAsync(agent, dc.Id, created.Id);
        var late = await _Client.PostAsync($"{Url(dc.Id)}/{created.Id}/grant", null);

        var audit = await AuditAsync(dc.Id);
        Assert.Multiple(() =>
        {
            Assert.That(agentView.State, Is.EqualTo(TokenArmingState.Expired));
            Assert.That(late.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(audit.Where(a => a.Action == AuditActions.TokenArmingExpire).Select(a => a.OperationNumber), Is.EqualTo(new[] { created.OperationNumber }),
                "une seule échéance auditée, sous le n° de la demande");
        });
    }

    [Test]
    public async Task Request_WhenNotFromATokenOrForATestDatacenterOrDecidedByAToken_ShouldBeRefused()
    {
        var production = await ApiFactory.CreateDatacenterAsync(_Client);
        var test = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        using var agent = await TokenClientAsync("ci-refusee");
        var body = new TokenArmingRequestCreate { Gestures = [TokenArmingRules.Start], VmIds = [107] };

        var person = await _Client.PostAsJsonAsync(Url(production.Id), body);
        var onTest = await agent.PostAsJsonAsync(Url(test.Id), body);
        var unknownGesture = await agent.PostAsJsonAsync(Url(production.Id), body with { Gestures = ["format"] });
        var created = await CreateAsync(agent, production.Id, body);
        var selfGrant = await agent.PostAsync($"{Url(production.Id)}/{created.Id}/grant", null);

        Assert.Multiple(() =>
        {
            Assert.That(person.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "dans l'interface, on arme directement");
            Assert.That(onTest.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(unknownGesture.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(selfGrant.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "un jeton n'accorde jamais");
        });
    }

    /// <summary>
    ///     Key revoked while a job it started still holds its arming: the next write is refused with a clear message, an exempted one (backup of
    ///     a VM) included, and nothing more leaves for Proxmox.
    /// </summary>
    [Test]
    public async Task CreateWriter_WhenTheKeyIsRevokedDuringItsJob_ShouldRefuseTheNextWrite()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);
        using var agent = await TokenClientAsync("ci-revoquee");
        var tokenId = await TokenIdAsync("ci-revoquee");
        var record = (await _Factory.Services.GetRequiredService<IDatacenterRepository>().GetAsync(dc.Id, CancellationToken.None))!;
        var user = new AppUser("tester@example.com", "tester@example.com", [], null, null) { TokenId = tokenId };
        var node = (await GuestAsync(dc.Id, 100)).Summary.Node;
        var arming = _Factory.Services.GetRequiredService<IArmingService>();
        var writer = _Factory.Services.GetRequiredService<Wilco.Api.Proxmox.IProxmoxClientFactory>().CreateWriter(record, user);
        arming.Arm(user.ArmingId, record);

        using var job = arming.EnterJob("job-revoquee");
        arming.HoldForJob("job-revoquee", user.ArmingId, record);
        await writer.PutAsync($"nodes/{node}/qemu/100/config", new Dictionary<string, string?> { ["description"] = "avant" });
        var revoked = await _Client.DeleteAsync($"/api/me/tokens/{tokenId}");
        var next = await Assert.CatchAsync<Wilco.Api.Exceptions.ApiException>(async () =>
            await writer.PutAsync($"nodes/{node}/qemu/100/config", new Dictionary<string, string?> { ["description"] = "après" }));
        var exempted = await Assert.CatchAsync<Wilco.Api.Exceptions.ApiException>(async () =>
            await writer.PostAsync($"nodes/{node}/vzdump", new Dictionary<string, string?> { ["vmid"] = "100", ["storage"] = "pbs", ["mode"] = "snapshot", ["remove"] = "0" }));
        var config = await _Factory.Services.GetRequiredService<Wilco.Api.Proxmox.IProxmoxClientFactory>().CreateReader(record)
            .GetAsync<System.Text.Json.JsonElement>($"nodes/{node}/qemu/100/config", null, CancellationToken.None);
        arming.ReleaseJob("job-revoquee");

        Assert.Multiple(() =>
        {
            Assert.That(revoked.IsSuccessStatusCode, Is.True);
            Assert.That(next?.Code, Is.EqualTo(ApiErrorCodes.Forbidden));
            Assert.That(next?.Message, Does.Contain("révoquée"));
            Assert.That(exempted?.Message, Does.Contain("révoquée"), "sauvegarde d'une VM, dispensée d'armement");
            Assert.That(config.GetProperty("description").GetString(), Is.EqualTo("avant"), "la seconde écriture n'est pas partie");
        });
    }

    /// <summary>Key renewed during a job: the job follows the new key, until that one is revoked.</summary>
    [Test]
    public async Task RevokedAsync_WhenTheKeyWasRenewed_ShouldFollowTheNewKey()
    {
        using var agent = await TokenClientAsync("ci-renouvelee");
        var old = await TokenIdAsync("ci-renouvelee");
        var user = new AppUser("tester@example.com", "tester@example.com", [], null, null) { TokenId = old };
        var grants = _Factory.Services.GetRequiredService<ITokenArmingGrants>();

        var renewed = await (await _Client.PostAsync($"/api/me/tokens/{old}/renew", null)).Content.ReadFromJsonAsync<ApiResponse<ApiTokenCreatedDto>>(ApiFactory.Json);
        var afterRenewal = await grants.RevokedAsync(user, CancellationToken.None);
        await _Client.DeleteAsync($"/api/me/tokens/{renewed!.Data!.Info.Id}");
        var afterRevocation = await grants.RevokedAsync(user, CancellationToken.None);

        Assert.That((afterRenewal, afterRevocation), Is.EqualTo((false, true)));
    }

    // An unknown PBS server is called "PBS server", not "datacenter" (same table, /pbs route).
    [Test]
    public async Task Get_WhenThePbsServerIsUnknown_ShouldNameAPbsServer()
    {
        var response = await _Client.GetAsync("/api/pbs/absent/arming-requests/1");
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<TokenArmingRequestDto>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(body!.Error!.Message, Does.Contain("PBS").And.Contain("absent"));
            Assert.That(body.Error.Message, Does.Not.Contain("Datacenter"));
        });
    }

    // The value of "with" is never returned in full in the error: a short message, not 5,000 characters echoed back.
    [Test]
    public async Task ArmingChallenge_WhenWithIsLongJunk_ShouldAnswer404WithAShortMessage()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);
        var junk = new string('x', 5000);

        var response = await _Client.PostAsync($"/api/datacenters/{dc.Id}/arming/challenge?with={junk}", null);
        var text = await response.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(text.Length, Is.LessThan(500), "l'écho complet de « with » fait 5 000 caractères : " + text[..Math.Min(text.Length, 200)]);
        });
    }

    private static string Url(string datacenterId) => $"/api/datacenters/{datacenterId}/arming-requests";

    private async Task<HttpClient> TokenClientAsync(string name, string scope = global::Entities.Services.ApiTokenScopes.WriteAll)
    {
        var response = await _Client.PostAsJsonAsync("/api/me/tokens", new ApiTokenCreateRequest { Name = name, Days = 7, Scope = scope });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<ApiTokenCreatedDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        var client = _Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body.Data!.Token);
        return client;
    }

    private async Task<long> TokenIdAsync(string name)
    {
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        return await db.ApiTokens.Where(t => t.Name == name).Select(t => t.Id).SingleAsync();
    }

    private static async Task<TokenArmingRequestDto> CreateAsync(HttpClient agent, string datacenterId, TokenArmingRequestCreate request)
    {
        var response = await agent.PostAsJsonAsync(Url(datacenterId), request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<TokenArmingRequestDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }

    private static async Task<TokenArmingRequestDto> GetAsync(HttpClient client, string datacenterId, long id)
    {
        var body = await client.GetFromJsonAsync<ApiResponse<TokenArmingRequestDto>>($"{Url(datacenterId)}/{id}", ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }

    private static async Task<TokenArmingRequestDto> DecideAsync(HttpClient client, string datacenterId, long id, string decision)
    {
        return await ArmingApproval.GrantAsync(client, $"{Url(datacenterId)}/{id}/{decision}");
    }

    private static async Task<ApiResponse<OperationResult>> PowerAsync(HttpClient client, string datacenterId, int vmId)
    {
        var response = await client.PostAsJsonAsync($"/api/datacenters/{datacenterId}/guests/{vmId}/power", new PowerRequest { Action = PowerAction.Start });
        return (await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json))!;
    }

    private async Task<GuestDetailDto> GuestAsync(string datacenterId, int vmId) =>
        (await _Client.GetFromJsonAsync<ApiResponse<GuestDetailDto>>($"/api/datacenters/{datacenterId}/guests/{vmId}", ApiFactory.Json))!.Data!;

    private static async Task<ApiResponse<JobDto>> BulkMigrateAsync(HttpClient client, string targetNode, GuestTarget[] targets)
    {
        var response = await client.PostAsJsonAsync("/api/guests/bulk-migrate", new BulkMigrateRequest { TargetNode = targetNode, Targets = targets });
        return (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
    }

    private Task<JobDto> WaitFinishedAsync(string id) => _Client.PollJobAsync(id, 15);

    private async Task<List<AuditEntryRow>> AuditAsync(string datacenterId)
    {
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<AuditDbContext>>().CreateDbContextAsync();
        return await db.AuditLog.AsNoTracking().Where(a => a.DatacenterId == datacenterId || a.EntityId == datacenterId).ToListAsync();
    }
}
