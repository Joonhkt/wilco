using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>Personal API tokens end to end: creation, allowed call, revocation, expiry, owner's rights, audit.</summary>
[TestFixture]
public sealed class ApiTokensIntegrationTests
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
    public async Task Create_WhenListed_ShouldShowTheTokenOnceAndKeepOnlyItsHash()
    {
        var created = await CreateAsync("liste");
        // Double click on "Create" (same name, key still active) → refused, never a second key with a secret never shown.
        var again = await _Client.PostAsJsonAsync("/api/me/tokens", new ApiTokenCreateRequest { Name = "Liste", Days = 7, Scope = global::Entities.Services.ApiTokenScopes.ReadAll });

        var list = await GetAsync<ApiTokenListDto>(_Client, "/api/me/tokens");
        var stored = await RowAsync(created.Info.Id);
        Assert.Multiple(() =>
        {
            Assert.That(created.Token, Does.StartWith("wlc_"));
            Assert.That(again.StatusCode, Is.EqualTo(System.Net.HttpStatusCode.Conflict));
            Assert.That(list.Tokens.Count(t => t.Name == "liste" || t.Name == "Liste"), Is.EqualTo(1));
            Assert.That(list.Tokens.Single(t => t.Id == created.Info.Id).Hint, Is.EqualTo(created.Token[..8]));
            Assert.That(list.Enabled && list.McpEnabled, Is.True);
            Assert.That(stored.Hash, Is.Not.EqualTo(created.Token).And.Length.EqualTo(64));
            Assert.That(stored.Roles, Is.EqualTo(UserRoles.DevOps), "rôles de la personne à la création");
        });
    }

    [Test]
    public async Task Call_WhenTokenIsValid_ShouldActAsItsOwnerAndNoteTheUse()
    {
        var created = await CreateAsync("appel");
        using var client = TokenClient(created.Token);

        var account = await GetAsync<MyAccountDto>(client, "/api/me/account");

        Assert.Multiple(async () =>
        {
            Assert.That(account.Login, Is.EqualTo("tester@example.com"));
            Assert.That((await RowAsync(created.Info.Id)).LastUsedAt, Is.Not.Null);
        });
    }

    [Test]
    public async Task Call_WhenTokenIsUnknownRevokedOrExpired_ShouldAnswer401WithoutFallingBackToTheUsualScheme()
    {
        var revoked = await CreateAsync("revoque");
        var expired = await CreateAsync("expire");
        var delete = await _Client.DeleteAsync($"/api/me/tokens/{revoked.Info.Id}");
        Assert.That(delete.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
            await db.ApiTokens.Where(t => t.Id == expired.Info.Id).ExecuteUpdateAsync(s => s.SetProperty(t => t.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)));

        foreach (var token in new[] { revoked.Token, expired.Token, "wlc_" + new string('A', 43) })
        {
            using var client = TokenClient(token);
            var response = await client.GetAsync("/api/me/account");
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), token[..8]);
        }

        await using var audit = await _Factory.Services.GetRequiredService<IDbContextFactory<AuditDbContext>>().CreateDbContextAsync();
        var refusals = await audit.AuditLog.AsNoTracking().Where(a => a.Action == AuditActions.AccessDenied && a.Details!.Contains("clé API/MCP"))
            .Select(a => a.Details).ToListAsync();
        Assert.Multiple(() =>
        {
            Assert.That(refusals, Has.Some.Contains("« revoque » révoqué"));
            Assert.That(refusals, Has.Some.Contains("« expire » expiré"));
            Assert.That(refusals, Has.Some.Contains("inconnu"));
        });
    }

    /// <summary>"Renew": same name and same duration, new secret; the old one is refused, the renewal audited.</summary>
    [Test]
    public async Task Renew_WhenATokenIsRenewed_ShouldGiveANewSecretAndRevokeTheOldOne()
    {
        var old = await CreateAsync("renouvele");

        var response = await _Client.PostAsJsonAsync($"/api/me/tokens/{old.Info.Id}/renew", new { });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<ApiTokenCreatedDto>>(ApiFactory.Json);
        var renewed = body!.Data!;
        using var oldClient = TokenClient(old.Token);
        using var newClient = TokenClient(renewed.Token);
        var again = await _Client.PostAsJsonAsync($"/api/me/tokens/{old.Info.Id}/renew", new { });

        Assert.Multiple(async () =>
        {
            Assert.That(body.Success, Is.True, body.Error?.Message);
            Assert.That(renewed.Token, Is.Not.EqualTo(old.Token));
            Assert.That(renewed.Info.Name, Is.EqualTo("renouvele"));
            Assert.That((renewed.Info.ExpiresAt - renewed.Info.CreatedAt).TotalDays, Is.EqualTo(7).Within(0.01), "même durée");
            Assert.That((await oldClient.GetAsync("/api/me/account")).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That((await newClient.GetAsync("/api/me/account")).StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "un jeton révoqué ne se renouvelle pas");
            Assert.That((await RowAsync(old.Info.Id)).RevokedAt, Is.Not.Null);
        });
    }

    /// <summary>Revocation committed while the renewal is running (row held by the revoking transaction): no new key comes out of it.</summary>
    [Test]
    public async Task Renew_WhenTheTokenIsRevokedMeanwhile_ShouldGiveNoNewToken()
    {
        var old = await CreateAsync("renewed-revoked");
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        await using var revocation = await db.Database.BeginTransactionAsync();
        await db.ApiTokens.Where(t => t.Id == old.Info.Id).ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, DateTimeOffset.UtcNow));

        var renewal = _Client.PostAsJsonAsync($"/api/me/tokens/{old.Info.Id}/renew", new { });
        await WaitForABlockedWriteAsync(renewal);
        await revocation.CommitAsync();
        var response = await renewal;
        var active = await db.ApiTokens.AsNoTracking().CountAsync(t => t.Name == "renewed-revoked" && t.RevokedAt == null);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(active, Is.Zero, "no valid key left");
        });
    }

    /// <summary>Renewal committed while the key is being revoked: the caller learns that this key no longer exists, never "revoked" while the new one lives.</summary>
    [Test]
    public async Task Revoke_WhenTheTokenIsRenewedMeanwhile_ShouldSayNotFound()
    {
        var old = await CreateAsync("revoked-renewed");
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        await using var renewal = await db.Database.BeginTransactionAsync();
        await db.ApiTokens.Where(t => t.Id == old.Info.Id).ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, DateTimeOffset.UtcNow));

        var revocation = _Client.DeleteAsync($"/api/me/tokens/{old.Info.Id}");
        await WaitForABlockedWriteAsync(revocation);
        await renewal.CommitAsync();

        Assert.That((await revocation).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    /// <summary>Renewal committed while everything is being revoked (password changed): the key it created is revoked too.</summary>
    [Test]
    public async Task RevokeAll_WhenATokenIsRenewedMeanwhile_ShouldRevokeTheNewTokenToo()
    {
        const string owner = "user:renewed-all";
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        var old = Row(owner, "old");
        db.ApiTokens.Add(old);
        await db.SaveChangesAsync();
        await using var renewal = await db.Database.BeginTransactionAsync();
        await db.ApiTokens.Where(t => t.Id == old.Id).ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, DateTimeOffset.UtcNow));
        db.ApiTokens.Add(Row(owner, "new"));
        await db.SaveChangesAsync();

        var revocation = _Factory.Services.GetRequiredService<IApiTokenService>().RevokeAllAsync(owner, AppUser.System, CancellationToken.None);
        await WaitForABlockedWriteAsync(revocation);
        await renewal.CommitAsync();
        await revocation;

        Assert.That(await db.ApiTokens.AsNoTracking().CountAsync(t => t.OwnerId == owner && t.RevokedAt == null), Is.Zero);
    }

    private static ApiTokenRow Row(string owner, string name)
    {
        var token = global::Entities.Services.ApiTokenRules.Generate();
        return new ApiTokenRow
        {
            OwnerId = owner, OwnerLogin = owner, Name = name, Hash = global::Entities.Services.ApiTokenRules.Hash(token), Hint = global::Entities.Services.ApiTokenRules.Hint(token),
            CreatedAt = DateTimeOffset.UtcNow, ExpiresAt = DateTimeOffset.UtcNow.AddDays(30)
        };
    }

    /// <summary>Waits until the running call is blocked on the row held by the test (at most 20 s), or has already answered.</summary>
    private async Task WaitForABlockedWriteAsync(Task running)
    {
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        for (var i = 0; i < 200 && !running.IsCompleted; i++)
        {
            if (await db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM pg_locks l JOIN pg_stat_activity a ON a.pid = l.pid WHERE NOT l.granted AND a.datname = current_database()")
                    .SingleAsync() > 0)
                return;
            await Task.Delay(100);
        }

        Assert.That(running.IsCompleted, Is.True, "the call never reached the held row");
    }

    [Test]
    public async Task Call_WhenOwnerHasOnlyTheLabo_ShouldKeepItsRights()
    {
        var tokens = _Factory.Services.GetRequiredService<IApiTokenService>();
        var owner = new AccessInputs("dev-labo@example.com", "labo@example.com", [UserRoles.WilcoLabo], []);
        var created = await tokens.CreateAsync(owner, "Labo seul", new ApiTokenCreateRequest { Name = "labo", Scope = global::Entities.Services.ApiTokenScopes.WriteAll }, new HashSet<string>(), AppUser.System, CancellationToken.None);
        using var client = TokenClient(created.Token);

        var labo = await client.GetAsync("/api/labo/accueil");
        var datacenter = await client.PostAsJsonAsync("/api/datacenters", ApiFactory.FakeDatacenter("Interdit", DatacenterProtection.Test));

        Assert.Multiple(() =>
        {
            Assert.That(labo.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(datacenter.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    [Test]
    public async Task Call_WhenTheTokenOnlyReads_ShouldRefuseTheGetsOfAWriteFunctionButLeaveTheSessionAlone()
    {
        var datacenter = await ApiFactory.CreateDatacenterAsync(_Client);
        var created = await CreateAsync("lecture", global::Entities.Services.ApiTokenScopes.ReadAll);
        using var client = TokenClient(created.Token);
        var download = $"/api/datacenters/{datacenter.Id}/guests/100/backup-files/download?volume=x&path=/etc/hosts";

        var tokenDownload = await client.GetAsync(download);
        var credentials = await client.GetAsync("/api/labo/environments/x/vms/100/credentials");
        var read = await client.GetAsync("/api/me/account");
        var sessionDownload = await _Client.GetAsync(download);

        Assert.Multiple(() =>
        {
            Assert.That(tokenDownload.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "fichier de sauvegarde téléchargé par un jeton « Lecture de tout »");
            Assert.That(credentials.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "mot de passe du labo lu par un jeton « Lecture de tout »");
            Assert.That(read.StatusCode, Is.EqualTo(HttpStatusCode.OK), "une lecture reste permise");
            Assert.That(sessionDownload.StatusCode, Is.Not.EqualTo(HttpStatusCode.Forbidden), "la session n'est pas limitée");
        });
    }

    [Test]
    public async Task ManageTokens_WhenCalledWithAToken_ShouldBeRefused()
    {
        var created = await CreateAsync("chaine");
        using var client = TokenClient(created.Token);

        var response = await client.PostAsJsonAsync("/api/me/tokens", new ApiTokenCreateRequest { Name = "fils", Scope = global::Entities.Services.ApiTokenScopes.WriteAll });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }

    [Test]
    public async Task Arming_WhenCalledWithAToken_ShouldBeRefusedSinceTheCodeIsMeantForAPerson()
    {
        var datacenter = await ApiFactory.CreateDatacenterAsync(_Client);
        var created = await CreateAsync("armement");
        using var client = TokenClient(created.Token);
        var url = ArmingHttp.DatacenterArming(datacenter.Id);

        var challenge = await client.PostAsync(url + "/challenge", null);
        var arm = await client.PostAsJsonAsync(url, new ArmRequest { ChallengeId = "x", Code = "0000" });
        var labo = await client.PostAsync(ArmingHttp.LaboArming + "/challenge", null);
        var disarm = await client.DeleteAsync(url);

        Assert.Multiple(() =>
        {
            Assert.That(challenge.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "code d'armement donné à un jeton");
            Assert.That(arm.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(labo.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(disarm.StatusCode, Is.EqualTo(HttpStatusCode.OK), "désarmer reste permis");
        });
    }

    [Test]
    public async Task Audit_WhenAnActionComesFromAToken_ShouldNameTheToken()
    {
        var datacenter = await ApiFactory.CreateDatacenterAsync(_Client);
        var created = await CreateAsync("trace");
        using var client = TokenClient(created.Token);
        var path = ArmingHttp.DatacenterArming(datacenter.Id) + "/challenge";

        var response = await client.PostAsync(path, null);

        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<AuditDbContext>>().CreateDbContextAsync();
        var entry = await db.AuditLog.AsNoTracking().Where(a => a.EntityId == "POST " + path).OrderByDescending(a => a.Id).FirstOrDefaultAsync();
        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(entry?.Details, Does.EndWith($"(clé API/MCP n° {created.Info.Id})"));
        });
    }

    [Test]
    public async Task Create_WhenDaysAboveTheMaximum_ShouldRefuse()
    {
        var response = await _Client.PostAsJsonAsync("/api/me/tokens", new ApiTokenCreateRequest { Name = "long", Days = 1000, Scope = global::Entities.Services.ApiTokenScopes.WriteAll });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    [Test]
    public async Task Call_WhenTokensAreDisabled_ShouldAnswer401()
    {
        var created = await CreateAsync("coupe");
        await SetAsync(ApiTokenSettings.Enabled.Key, "false");
        try
        {
            using var client = TokenClient(created.Token);
            Assert.That((await client.GetAsync("/api/me/account")).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        }
        finally
        {
            await SetAsync(ApiTokenSettings.Enabled.Key, "true");
        }
    }

    [Test]
    public async Task AdminTokens_WhenAnAdminRevokesSomeoneElsesToken_ShouldListItRevokeItAuditItAndRefuseItNext()
    {
        var tokens = _Factory.Services.GetRequiredService<IApiTokenService>();
        var owner = new AccessInputs("user:autre", "autre@example.com", [], []);
        var created = await tokens.CreateAsync(owner, "Autre", new ApiTokenCreateRequest { Name = "script", Days = 30, Scope = global::Entities.Services.ApiTokenScopes.WriteAll }, new HashSet<string>(), AppUser.System, CancellationToken.None);

        var listed = await GetAsync<List<ApiTokenAdminDto>>(_Client, "/api/admin/tokens");
        var revoke = await _Client.DeleteAsync($"/api/admin/tokens/{created.Info.Id}");
        using var client = TokenClient(created.Token);
        var after = await client.GetAsync("/api/me/account");
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<AuditDbContext>>().CreateDbContextAsync();
        var audited = await db.AuditLog.AsNoTracking().AnyAsync(a => a.Action == AuditActions.ApiTokenRevoke && a.Details!.Contains("de autre@example.com révoqué"));

        Assert.Multiple(() =>
        {
            Assert.That(listed.Single(t => t.Token.Id == created.Info.Id) is { OwnerLogin: "autre@example.com", RightsFrozen: false }, Is.True);
            Assert.That(revoke.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(after.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(audited, Is.True);
        });
    }

    [Test]
    public async Task Create_WhenTheAccountIsEntra_ShouldCapTheLifetimeAtTheEntraMaximum()
    {
        var list = await GetAsync<ApiTokenListDto>(_Client, "/api/me/tokens");
        var tooLong = await _Client.PostAsJsonAsync("/api/me/tokens", new ApiTokenCreateRequest { Name = "entra", Days = 30, Scope = global::Entities.Services.ApiTokenScopes.WriteAll });

        Assert.Multiple(() =>
        {
            Assert.That(list is { RightsFrozen: true, MaxDays: 7, DefaultDays: 7 }, Is.True, "utilisateur du mode Dev : comme Entra ID");
            Assert.That(tooLong.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        });
    }

    private async Task SetAsync(string key, string value)
    {
        var response = await _Client.PutAsJsonAsync("/api/settings/" + key, new SettingUpdateRequest { Value = value });
        Assert.That(response.IsSuccessStatusCode, Is.True, await response.Content.ReadAsStringAsync());
    }

    private HttpClient TokenClient(string token)
    {
        var client = _Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private async Task<ApiTokenCreatedDto> CreateAsync(string name, string scope = global::Entities.Services.ApiTokenScopes.WriteAll)
    {
        var response = await _Client.PostAsJsonAsync("/api/me/tokens", new ApiTokenCreateRequest { Name = name, Days = 7, Scope = scope });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<ApiTokenCreatedDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }

    private async Task<ApiTokenRow> RowAsync(long id)
    {
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        return await db.ApiTokens.AsNoTracking().SingleAsync(t => t.Id == id);
    }

    private static Task<T> GetAsync<T>(HttpClient client, string url) => client.GetDataAsync<T>(url);
}
