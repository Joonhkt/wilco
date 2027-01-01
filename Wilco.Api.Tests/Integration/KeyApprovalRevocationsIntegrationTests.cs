using System.Net.Http.Headers;
using System.Net.Http.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.Connecteur.Zone.Passkeys;

namespace Wilco.Api.Tests.Integration;

/// <summary>Approvals given to the API keys of a person who loses a right, a passkey or a group: over, and not back with the right.</summary>
[TestFixture]
public sealed class KeyApprovalRevocationsIntegrationTests
{
    private static readonly string _Owner = DevAuthenticationHandler.PrincipalId("tester@example.com");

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
    public async Task Approval_WhenARightIsRemoved_ShouldEndAndNotComeBackWithIt()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);
        using var agent = await TokenClientAsync("ci-right");
        var right = await AssignAsync();
        var id = await ApprovedAsync(agent, dc.Id);

        (await _Client.DeleteAsync($"/api/rights/assignments/{right}")).EnsureSuccessStatusCode();
        await EndedAsync(id);
        await AssignAsync();
        var start = await agent.PostAsJsonAsync($"/api/datacenters/{dc.Id}/guests/107/power", new PowerRequest { Action = PowerAction.Start });

        var refused = await start.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        Assert.That(refused!.Error?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
    }

    [Test]
    public async Task Approval_WhenAPasskeyIsRemoved_ShouldEnd()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);
        using var agent = await TokenClientAsync("ci-passkey");
        await _Factory.Services.GetRequiredService<IStockPasskeys>().EcrireAsync(new PasskeyConnue("second", _Owner, "Second", [3], [4], 0, false,
            EtatPasskey.Active, DateTimeOffset.UtcNow, null, true), CancellationToken.None);
        var id = await ApprovedAsync(agent, dc.Id);

        var refusal = await _Factory.Services.GetRequiredService<ServicePasskeys>().RetirerAsync(_Owner, "second", CancellationToken.None);

        Assert.That(refusal, Is.Null);
        await EndedAsync(id);
    }

    [TestCase(false, true)]
    [TestCase(true, true)]
    [TestCase(false, false)]
    [TestCase(true, false)]
    public async Task Approval_WhenItsPersonLosesAGroup_ShouldEndForThemOnlyIfItGaveARight(bool deleted, bool gives)
    {
        var suffix = (deleted ? "deleted" : "left") + (gives ? "-gives" : "-empty");
        await using (var db = await Db())
        {
            db.Groups.Add(new GroupRow { Id = "g-" + suffix, Name = "Group " + suffix, Description = "", CreatedAt = DateTimeOffset.UtcNow });
            if (gives)
                db.RoleAssignments.Add(new RoleAssignmentRow
                {
                    PrincipalType = PrincipalType.Group, PrincipalId = "g-" + suffix, Profile = Profiles.LectureInfra, ScopeType = ScopeType.All,
                    CreatedAt = DateTimeOffset.UtcNow, CreatedBy = "test"
                });
            await db.SaveChangesAsync();
        }

        var member = await UserAsync("member-" + suffix);
        var other = await UserAsync("other-" + suffix);
        var joined = await _Client.PutAsJsonAsync($"/api/rights/groups/g-{suffix}/members", new GroupMembersRequest { UserIds = [member] });
        Assert.That(joined.IsSuccessStatusCode, Is.True, await joined.Content.ReadAsStringAsync());
        var decided = DateTimeOffset.UtcNow;
        var (theirs, others) = (await InsertAsync("user:" + member, decided), await InsertAsync("user:" + other, decided));

        var lost = deleted
            ? await _Client.DeleteAsync($"/api/rights/groups/g-{suffix}")
            : await _Client.PutAsJsonAsync($"/api/rights/groups/g-{suffix}/members", new GroupMembersRequest { UserIds = [] });

        Assert.That(lost.IsSuccessStatusCode, Is.True, await lost.Content.ReadAsStringAsync());
        if (gives)
            await EndedAsync(theirs);
        else
            Assert.That(await UntilAsync(theirs), Is.GreaterThan(DateTimeOffset.UtcNow), "no right lost");
        Assert.That(await UntilAsync(others), Is.GreaterThan(DateTimeOffset.UtcNow));
    }

    [Test]
    public async Task EndAsync_WhenTheDatabaseIsAwayAtFirst_ShouldTryAgainAndLeaveALaterApproval()
    {
        var asked = DateTimeOffset.UtcNow;
        var (before, after) = (await InsertAsync("user:away", asked.AddMinutes(-1)), await InsertAsync("user:away", asked.AddMinutes(1)));
        var real = _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();
        var calls = 0;
        var contexts = Substitute.For<IDbContextFactory<WilcoDbContext>>();
        contexts.CreateDbContextAsync(Arg.Any<CancellationToken>())
            .Returns(_ => ++calls == 1 ? throw new InvalidOperationException("database away") : real.CreateDbContextAsync());
        using var service = new KeyApprovalRevocations(contexts, _Factory.Services.GetRequiredService<RegistrePortees>(), TimeProvider.System,
            NullLogger<KeyApprovalRevocations>.Instance);

        await service.EndAsync("user:away", asked, CancellationToken.None);

        Assert.Multiple(async () =>
        {
            Assert.That(calls, Is.EqualTo(2));
            Assert.That(await UntilAsync(before), Is.LessThanOrEqualTo(asked));
            Assert.That(await UntilAsync(after), Is.GreaterThan(asked), "given since then");
        });
    }

    [Test]
    public async Task StopAsync_WhenCalledTwiceDuringAWithdrawal_ShouldWriteItBeforeEither()
    {
        var id = await InsertAsync("user:stop", DateTimeOffset.UtcNow.AddMinutes(-1));
        var real = _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();
        var (asked, open) = (new TaskCompletionSource(), new TaskCompletionSource());
        var contexts = Substitute.For<IDbContextFactory<WilcoDbContext>>();
        contexts.CreateDbContextAsync(Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            asked.TrySetResult();
            await open.Task;
            return await real.CreateDbContextAsync();
        });
        var scopes = new RegistrePortees(TimeProvider.System);
        var service = new KeyApprovalRevocations(contexts, scopes, TimeProvider.System, NullLogger<KeyApprovalRevocations>.Instance);
        await service.StartAsync(CancellationToken.None);
        scopes.RevoquerPersonne("user:stop");
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var first = service.StopAsync(CancellationToken.None);
        var second = service.StopAsync(CancellationToken.None);
        Assert.That((first.IsCompleted, second.IsCompleted), Is.EqualTo((false, false)), "the withdrawal is not written yet");
        open.SetResult();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(10));
        service.Dispose();

        Assert.That(await UntilAsync(id), Is.LessThanOrEqualTo(DateTimeOffset.UtcNow));
    }

    [Test]
    public async Task StopAsync_WhenAnotherStopHasAlreadyReleasedIt_ShouldNotFail()
    {
        var service = new KeyApprovalRevocations(_Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>(), new RegistrePortees(TimeProvider.System),
            TimeProvider.System, NullLogger<KeyApprovalRevocations>.Instance);
        await service.StartAsync(CancellationToken.None);
        await service.StopAsync(CancellationToken.None);
        service.Dispose();

        await Assert.ThatAsync(() => service.StopAsync(CancellationToken.None), Throws.Nothing);
    }

    private async Task<WilcoDbContext> Db() => await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();

    private async Task<HttpClient> TokenClientAsync(string name)
    {
        var response = await _Client.PostAsJsonAsync("/api/me/tokens", new ApiTokenCreateRequest { Name = name, Days = 7, Scope = ApiTokenScopes.WriteAll });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<ApiTokenCreatedDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        var client = _Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body.Data!.Token);
        return client;
    }

    /// <summary>Asked by the key, allowed by its person.</summary>
    private async Task<long> ApprovedAsync(HttpClient agent, string datacenterId)
    {
        var url = $"/api/datacenters/{datacenterId}/arming-requests";
        var response = await agent.PostAsJsonAsync(url, new TokenArmingRequestCreate { Gestures = [TokenArmingRules.Start], VmIds = [107], Minutes = 5 });
        var asked = await response.Content.ReadFromJsonAsync<ApiResponse<TokenArmingRequestDto>>(ApiFactory.Json);
        Assert.That(asked!.Success, Is.True, asked.Error?.Message);
        var granted = await ArmingApproval.GrantAsync(_Client, $"{url}/{asked.Data!.Id}/grant");
        Assert.That(granted.State, Is.EqualTo(TokenArmingState.Granted));
        Assert.That(await UntilAsync(granted.Id), Is.GreaterThan(DateTimeOffset.UtcNow.AddMinutes(4)));
        return granted.Id;
    }

    /// <summary>The person of the development session has no account: written as the import of a configuration does.</summary>
    private async Task<long> AssignAsync()
    {
        await using var db = await Db();
        var row = new RoleAssignmentRow
        {
            PrincipalType = PrincipalType.User, PrincipalId = _Owner, Profile = Profiles.LectureInfra, ScopeType = ScopeType.All, CreatedAt = DateTimeOffset.UtcNow,
            CreatedBy = "test"
        };
        db.RoleAssignments.Add(row);
        await db.SaveChangesAsync();
        return row.Id;
    }

    private async Task<string> UserAsync(string login)
    {
        var response = await _Client.PostAsJsonAsync("/api/rights/users", new UserUpsertRequest { Login = login, DisplayName = login });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<TemporaryPasswordDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!.User.Id;
    }

    private async Task<long> InsertAsync(string owner, DateTimeOffset decided)
    {
        await using var db = await Db();
        var row = new TokenArmingRequestRow
        {
            TokenId = 1, TokenName = "key", OwnerId = owner, OwnerLogin = owner, OwnerName = owner, DatacenterId = "dc", DatacenterName = "dc", Gestures = TokenArmingRules.Start, VmIds = "107",
            VmNames = "", Minutes = 30, State = TokenArmingState.Granted, CreatedAt = decided, ExpiresAt = decided.AddMinutes(10), DecidedAt = decided,
            GrantedUntil = decided.AddMinutes(30)
        };
        db.TokenArmingRequests.Add(row);
        await db.SaveChangesAsync();
        return row.Id;
    }

    private async Task<DateTimeOffset?> UntilAsync(long id)
    {
        await using var db = await Db();
        return await db.TokenArmingRequests.Where(r => r.Id == id).Select(r => r.GrantedUntil).SingleAsync();
    }

    private async Task EndedAsync(long id) =>
        await Assert.ThatAsync(async () => await UntilAsync(id) <= DateTimeOffset.UtcNow, Is.True.After(10).Seconds.PollEvery(50).MilliSeconds, "approval ended");
}
