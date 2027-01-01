using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.Api.Services.Connexion;
using Wilco.Connecteur.Zone.Passkeys;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Security: a directory person that the reread no longer finds, or finds disabled, loses their rights like a disabled local account;
///     their API tokens are revoked only if the account is disabled. A person still there, or an unreachable directory, changes nothing.
/// </summary>
[TestFixture]
public sealed class ExternalPresenceIntegrationTests
{
    private static readonly byte[] _Key = RandomNumberGenerator.GetBytes(48);
    private readonly FakeDirectory _Directory = new();
    private ApiFactory _Factory = null!;
    private WebApplicationFactory<Program> _Api = null!;
    private HttpClient _Admin = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Authentication:Mode"] = "Local", ["Authentication:LocalSigningKey"] = Convert.ToBase64String(_Key)
        });
        _Api = _Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IDirectoryClient>();
            services.AddSingleton<IDirectoryClient>(_Directory);
        }));
        _Admin = Client(Jwt("local:admin", "admin", [UserRoles.DevOps]));
        var directory = await _Admin.PutAsJsonAsync("/api/signin-methods/directory", new DirectorySettingsRequest
        {
            Server = "ldaps://dc1.example.local", BindUser = "cn=lecture,dc=example,dc=local", Password = "lecture", BaseDn = "dc=example,dc=local"
        });
        Assert.That(directory.StatusCode, Is.EqualTo(HttpStatusCode.OK), await directory.Content.ReadAsStringAsync());
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Admin.Dispose();
        await _Api.DisposeAsync();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task ApiToken_WhenItsOwnerIsDisabledInTheDirectory_ShouldBeRevokedAndAudited()
    {
        await SeedPersonAsync("ldap:parti", "parti");
        var token = await SeedTokenAsync("ldap:parti", "parti");
        _Directory.Disabled.Add("parti");

        using var person = Client(token);
        var first = await person.GetAsync("/api/me/access");
        var second = await person.GetAsync("/api/me/access");
        await using var db = await Db();
        var row = await db.ApiTokens.AsNoTracking().SingleAsync(t => t.OwnerId == "ldap:parti");
        var audit = await _Admin.GetStringAsync($"/api/audit?action={AuditActions.ApiTokenRevoke}");

        Assert.Multiple(async () =>
        {
            Assert.That((await first.Content.ReadFromJsonAsync<ApiResponse<EffectiveAccessDto>>(ApiFactory.Json))!.Data!.Active, Is.False, "plus aucun droit");
            Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), "jeton révoqué");
            Assert.That(row.RevokedAt, Is.Not.Null);
            Assert.That(audit, Does.Contain("parti introuvable à la relecture").And.Contain("clés API/MCP révoquées : 1"));
        });
    }

    /// <summary>Login given again to somebody else: the keys of the person who left do not come back to life for them.</summary>
    [TestCase("ldap:0b0f1c52-6a1f-4a53-9a55-0f6d2f1f7a01", "ldap:0b0f1c52-6a1f-4a53-9a55-0f6d2f1f7a02", true)]
    [TestCase("ldap:cn=repris,ou=a", "ldap:cn=repris,ou=b", false)]
    public async Task ApiToken_WhenTheLoginNowBelongsToAnotherAccount_ShouldBeRefused(string known, string found, bool revoked)
    {
        var login = revoked ? "repris" : "deplace";
        await SeedPersonAsync(known, login);
        using var byToken = Client(await SeedTokenAsync(known, login));
        _Directory.Ids[login] = found;

        var active = await ActiveAsync(byToken);
        await using var db = await Db();
        var row = await db.ApiTokens.AsNoTracking().SingleAsync(t => t.OwnerId == known);

        Assert.Multiple(() =>
        {
            Assert.That(active, Is.False);
            Assert.That(row.RevokedAt is not null, Is.EqualTo(revoked));
        });
    }

    [Test]
    public async Task Session_WhenThePersonIsNoLongerInTheDirectory_ShouldLoseItsRightsLikeADisabledAccount()
    {
        // Rights reread by the interface (every 5 minutes): Active false, the session closes.
        await SeedPersonAsync("ldap:quitte", "quitte");
        var token = await SeedTokenAsync("ldap:quitte", "quitte");
        _Directory.Gone.Add("quitte");

        using var session = Client(Jwt("ldap:quitte", "quitte", [], SignInRules.DirectorySource));
        var access = await session.GetFromJsonAsync<ApiResponse<EffectiveAccessDto>>("/api/me/access", ApiFactory.Json);
        using var byToken = Client(token);

        Assert.Multiple(async () =>
        {
            Assert.That(access!.Data!.Active, Is.False);
            Assert.That(await ActiveAsync(byToken), Is.False, "ses jetons aussi");
        });
    }

    // A read account that sees less (narrowed base or filter, lost right) answers "nobody", not an error: put right, the keys work again.
    [Test]
    public async Task ApiToken_WhenTheDirectoryNoLongerShowsItsOwner_ShouldBeSuspendedUntilTheyAreBack()
    {
        await SeedPersonAsync("ldap:masque", "masque");
        using var byToken = Client(await SeedTokenAsync("ldap:masque", "masque"));
        var resolver = _Api.Services.GetRequiredService<IAccessResolver>();
        var cache = _Api.Services.GetRequiredService<IMemoryCache>();
        long key;
        await using (var db = await Db())
            key = await db.ApiTokens.Where(t => t.OwnerId == "ldap:masque").Select(t => t.Id).SingleAsync();
        _Directory.Gone.Add("masque");

        // What a schedule set by this key reads, without any request of the person, then a request.
        var scheduled = (await resolver.KeyNowAsync(key, CancellationToken.None))!.Active;
        var absent = await ActiveAsync(byToken);
        cache.Remove(ExternalPresenceService.CacheKey("ldap:masque"));
        await ActiveAsync(byToken);
        var audit = await _Admin.GetDataAsync<AuditPage>($"/api/audit?action={AuditActions.ApiTokenRevoke}&pageSize=100");
        _Directory.Gone.Remove("masque");
        cache.Remove(ExternalPresenceService.CacheKey("ldap:masque"));
        var back = await ActiveAsync(byToken);

        Assert.Multiple(async () =>
        {
            Assert.That((scheduled, absent), Is.EqualTo((false, false)), "nothing goes through while they are not found");
            Assert.That(back, Is.True);
            Assert.That((await resolver.KeyNowAsync(key, CancellationToken.None))!.Active, Is.True);
            Assert.That(audit.Items.Count(e => e.EntityId == "ldap:masque"), Is.EqualTo(1), "traced once, not at each re-read");
        });
    }

    [Test]
    public async Task ApiToken_WhenTheOwnerIsStillThereOrTheDirectoryIsDown_ShouldKeepWorking()
    {
        await SeedPersonAsync("ldap:reste", "reste");
        await SeedPersonAsync("ldap:panne", "panne");
        var staying = await SeedTokenAsync("ldap:reste", "reste");
        var unknown = await SeedTokenAsync("ldap:panne", "panne");
        _Directory.Down.Add("panne");

        using var first = Client(staying);
        using var second = Client(unknown);

        Assert.Multiple(async () =>
        {
            Assert.That((await first.GetAsync("/api/me/access")).StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await second.GetAsync("/api/me/access")).StatusCode, Is.EqualTo(HttpStatusCode.OK), "annuaire injoignable : gardée");
        });
    }

    // Directory disabled → nothing rereads its people anymore: their API tokens are revoked.
    [Test]
    public async Task ApiToken_WhenItsDirectoryIsDisabled_ShouldBeRevoked()
    {
        await SeedPersonAsync("ldap:source-off", "source-off");
        await SeedTokenAsync("ldap:source-off", "source-off");
        var request = new DirectorySettingsRequest
        {
            Server = "ldaps://dc1.example.local", BindUser = "cn=lecture,dc=example,dc=local", BaseDn = "dc=example,dc=local"
        };

        var disabled = await _Admin.PutAsJsonAsync("/api/signin-methods/directory", request with { Enabled = false });
        var enabled = await _Admin.PutAsJsonAsync("/api/signin-methods/directory", request);
        await using var db = await Db();
        var row = await db.ApiTokens.AsNoTracking().SingleAsync(t => t.OwnerId == "ldap:source-off");

        Assert.Multiple(() =>
        {
            Assert.That((disabled.StatusCode, enabled.StatusCode), Is.EqualTo((HttpStatusCode.OK, HttpStatusCode.OK)));
            Assert.That(row.RevokedAt, Is.Not.Null, "jeton révoqué avec la source");
        });
    }

    // Source turned off or removed: the open sessions of its people are refused at their next request, without waiting for a re-read.
    [Test]
    public async Task Session_WhenItsSourceIsDisabledOrRemoved_ShouldNoLongerBeAccepted()
    {
        var request = new SignInProviderRequest
        {
            Kind = SignInProviderKind.Other, ButtonName = "SSO", Issuer = "https://sso.example.test/", ClientId = "wilco", Secret = "Oidc-Secret-1"
        };
        var disabled = await AddProviderAsync(request);
        var removed = await AddProviderAsync(request with { ButtonName = "SSO 2" });
        await SeedPersonAsync($"oidc:{disabled}:ana", "ana", disabled);
        await SeedPersonAsync($"oidc:{removed}:bea", "bea", removed);
        await SeedPersonAsync("ldap:session-off", "session-off");
        using var ana = Client(Jwt($"oidc:{disabled}:ana", "ana", [], disabled));
        using var bea = Client(Jwt($"oidc:{removed}:bea", "bea", [], removed));
        using var directory = Client(Jwt("ldap:session-off", "session-off", [], SignInRules.DirectorySource));
        var before = new[] { await ActiveAsync(ana), await ActiveAsync(bea), await ActiveAsync(directory) };
        var settings = new DirectorySettingsRequest
        {
            Server = "ldaps://dc1.example.local", BindUser = "cn=lecture,dc=example,dc=local", BaseDn = "dc=example,dc=local"
        };

        await _Admin.PutAsJsonAsync($"/api/signin-methods/providers/{disabled}", request with { Enabled = false });
        await _Admin.DeleteAsync($"/api/signin-methods/providers/{removed}");
        await _Admin.PutAsJsonAsync("/api/signin-methods/directory", settings with { Enabled = false });
        var after = new[] { await ActiveAsync(ana), await ActiveAsync(bea), await ActiveAsync(directory) };
        await _Admin.PutAsJsonAsync("/api/signin-methods/directory", settings);

        Assert.Multiple(() =>
        {
            Assert.That(before, Is.All.True);
            Assert.That(after, Is.All.False, "disabled provider, removed provider, disabled directory");
        });
    }

    // Password of a local account, active or not: checked here only, never handed to the directory, whatever the form of the name.
    [Test]
    public async Task DirectoryLogin_WhenALocalAccountHasThisName_ShouldNeverSendThePasswordToTheDirectory()
    {
        await using (var db = await Db())
        {
            db.Users.Add(new UserRow { Id = "local-off", Login = "local.off", DisplayName = "Local", Enabled = false });
            db.Users.Add(new UserRow { Id = "local-on", Login = "local.on", DisplayName = "Local", Enabled = true });
            await db.SaveChangesAsync();
        }

        using var web = Client(Jwt("service:web", "web", [UserRoles.WilcoWeb]));
        var statuses = new List<HttpStatusCode>();
        foreach (var login in new[] { "local.off", "LOCAL.On", @"EXAMPLE\local.off", "local.off@example.local", " local.\u200Boff ", "lôcal.off", "admin" })
            statuses.Add((await web.PostAsJsonAsync("/api/auth/directory/login", new DirectoryLoginRequest { Login = login, Password = "Local-Secret-1" })).StatusCode);
        var other = await web.PostAsJsonAsync("/api/auth/directory/login", new DirectoryLoginRequest { Login = "directory.only", Password = "Directory-1" });

        Assert.Multiple(() =>
        {
            Assert.That(_Directory.Asked, Is.EqualTo(new[] { "directory.only" }), "logins whose password reached the directory");
            Assert.That(statuses, Is.All.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(other.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    // Directory down: a wrong password on a local account is a wrong password (counted and recorded by the sign-in page), not a failure of the directory.
    [Test]
    public async Task DirectoryLogin_WhenTheDirectoryIsDown_ShouldStillAnswerForALocalAccount()
    {
        await using (var db = await Db())
        {
            db.Users.Add(new UserRow { Id = "local-down", Login = "local.down", DisplayName = "Local", Enabled = true });
            await db.SaveChangesAsync();
        }

        _Directory.Down.UnionWith(["local.down", "other.down"]);
        using var web = Client(Jwt("service:web", "web", [UserRoles.WilcoWeb]));

        var local = await web.PostAsJsonAsync("/api/auth/directory/login", new DirectoryLoginRequest { Login = "local.down", Password = "Wrong-1" });
        var other = await web.PostAsJsonAsync("/api/auth/directory/login", new DirectoryLoginRequest { Login = "other.down", Password = "Wrong-1" });

        Assert.That((local.StatusCode, other.StatusCode), Is.EqualTo((HttpStatusCode.Unauthorized, HttpStatusCode.ServiceUnavailable)));
    }

    // Cutting a source signs its people out at once: if they hold the only admins, nobody could turn it on again.
    [Test]
    public async Task Source_WhenItsPeopleAreTheOnlyAdminsLeft_ShouldNotBeDisabledNorRemoved()
    {
        var request = new SignInProviderRequest
        {
            Kind = SignInProviderKind.Other, ButtonName = "SSO admins", Issuer = "https://admins.example.test/", ClientId = "wilco", Secret = "Oidc-Secret-1"
        };
        var directory = new DirectorySettingsRequest
        {
            Server = "ldaps://dc1.example.local", BindUser = "cn=lecture,dc=example,dc=local", BaseDn = "dc=example,dc=local"
        };
        var provider = await AddProviderAsync(request);
        await SeedPersonAsync($"oidc:{provider}:chef", "chef.oidc", provider);
        await SeedPersonAsync("ldap:chef", "chef.ldap");
        _Directory.Ids["chef.ldap"] = "ldap:chef";
        using var byProvider = Client(Jwt($"oidc:{provider}:chef", "chef.oidc", [], provider));
        using var byDirectory = Client(Jwt("ldap:chef", "chef.ldap", [], SignInRules.DirectorySource));

        await SeedAdminAsync($"oidc:{provider}:chef");
        var refused = new List<HttpStatusCode>
        {
            (await byProvider.PutAsJsonAsync($"/api/signin-methods/providers/{provider}", request with { Enabled = false })).StatusCode,
            (await byProvider.DeleteAsync($"/api/signin-methods/providers/{provider}")).StatusCode
        };
        await RemoveAdminsAsync();
        await SeedAdminAsync("ldap:chef");
        refused.Add((await byDirectory.PutAsJsonAsync("/api/signin-methods/directory", directory with { Enabled = false })).StatusCode);
        refused.Add((await byDirectory.DeleteAsync("/api/signin-methods/directory")).StatusCode);
        // A local admin can still come in: allowed.
        await using (var db = await Db())
        {
            db.Users.Add(new UserRow { Id = "local-chef", Login = "local.chef", DisplayName = "Local", Enabled = true });
            await db.SaveChangesAsync();
        }

        await SeedAdminAsync("local-chef");
        var allowed = await byDirectory.PutAsJsonAsync("/api/signin-methods/directory", directory with { Enabled = false });
        await _Admin.PutAsJsonAsync("/api/signin-methods/directory", directory);
        await RemoveAdminsAsync();

        Assert.Multiple(() =>
        {
            Assert.That(refused, Is.All.EqualTo(HttpStatusCode.Conflict));
            Assert.That(allowed.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    // An admin of a cut source cannot come in, so cannot confirm: a request must not wait for them.
    [Test]
    public async Task AdminGain_WhenTheOnlyOtherAdminComesFromACutSource_ShouldNotWaitForThem()
    {
        var request = new SignInProviderRequest
        {
            Kind = SignInProviderKind.Other, ButtonName = "SSO cut", Issuer = "https://cut.example.test/", ClientId = "wilco", Secret = "Oidc-Secret-1"
        };
        var provider = await AddProviderAsync(request);
        await SeedPersonAsync($"oidc:{provider}:absent", "absent", provider);
        await SeedAdminAsync($"oidc:{provider}:absent");
        await using (var db = await Db())
        {
            db.Users.Add(new UserRow { Id = "local-gain", Login = "local.gain", DisplayName = "Local", Enabled = true });
            await db.SaveChangesAsync();
        }

        await _Admin.PutAsJsonAsync($"/api/signin-methods/providers/{provider}", request with { Enabled = false });
        var given = await _Admin.PostAsJsonAsync("/api/rights/assignments",
            new AssignmentRequest { PrincipalType = PrincipalType.User, PrincipalId = "local-gain", Profile = Profiles.AdminInfra });
        await RemoveAdminsAsync();

        Assert.That(given.StatusCode, Is.EqualTo(HttpStatusCode.OK), await given.Content.ReadAsStringAsync());
    }

    // Real time, consoles, schedules: rights recomputed outside a request ask the same question as a request.
    [Test]
    public async Task Rights_WhenRecomputedAfterTheSourceIsCutOrThePersonIsGone_ShouldBeNone()
    {
        var request = new SignInProviderRequest
        {
            Kind = SignInProviderKind.Other, ButtonName = "SSO rights", Issuer = "https://rights.example.test/", ClientId = "wilco", Secret = "Oidc-Secret-1"
        };
        var provider = await AddProviderAsync(request);
        var cut = $"oidc:{provider}:rights";
        await SeedPersonAsync(cut, "rights", provider);
        await SeedPersonAsync("ldap:rights-gone", "rights-gone");
        var ids = new[] { cut, "ldap:rights-gone" };
        foreach (var id in ids)
            await RightsSeed.GrantAsync(_Api.Services, PrincipalType.User, id, Profiles.LectureInfra);
        var resolver = _Api.Services.GetRequiredService<IAccessResolver>();
        async Task<bool[]> OpenAsync() => [.. await Task.WhenAll(ids.Select(async id =>
            await resolver.ResolveAsync(new AccessInputs(id, id, [], []), CancellationToken.None) is { Active: true, Grants.Count: > 0 }))];

        var before = await OpenAsync();
        await _Admin.PutAsJsonAsync($"/api/signin-methods/providers/{provider}", request with { Enabled = false });
        _Directory.Gone.Add("rights-gone");
        _Api.Services.GetRequiredService<IMemoryCache>().Remove(ExternalPresenceService.CacheKey("ldap:rights-gone"));
        var after = await OpenAsync();

        Assert.Multiple(() =>
        {
            Assert.That(before, Is.All.True);
            Assert.That(after, Is.All.False);
        });
    }

    // A schedule judged at its set time uses the groups the directory gives now, not those of the last sign-in.
    [Test]
    public async Task ScheduledRights_WhenThePersonLeftAGroupOfTheDirectory_ShouldNoLongerComeFromIt()
    {
        const string key = "cn=exploitation,dc=example,dc=local";
        var logins = new[] { "group-left", "group-kept", "group-cut", "group-down" };
        await using (var db = await Db())
        {
            db.Groups.Add(new GroupRow { Id = "ldap-exploitation", Name = "Exploitation", EntraGroupId = key, Source = SignInRules.DirectorySource, CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }

        await RightsSeed.GrantAsync(_Api.Services, PrincipalType.Group, "ldap-exploitation", Profiles.LectureInfra);
        foreach (var login in logins)
            await SeedPersonAsync("ldap:" + login, login, groups: [key]);
        _Directory.Groups["group-kept"] = [(key, "Exploitation")];
        _Directory.GroupsCut.Add("group-cut");
        _Directory.Down.Add("group-down");
        var resolver = _Api.Services.GetRequiredService<IAccessResolver>();

        var grants = new List<int>();
        foreach (var login in logins)
            grants.Add((await resolver.ResolveScheduledAsync(new AccessInputs("ldap:" + login, login, [], []), CancellationToken.None)).Grants.Count);
        await using var read = await Db();
        var left = await read.ExternalPeople.AsNoTracking().SingleAsync(p => p.Id == "ldap:group-left");
        var audit = await _Admin.GetStringAsync($"/api/audit?action={AuditActions.GroupMembers}");

        Assert.Multiple(() =>
        {
            Assert.That(grants[0], Is.Zero, "group left: nothing any more");
            Assert.That(grants.Skip(1), Is.All.GreaterThan(0), "still in it, groups not all given, directory unreachable: nothing taken away");
            Assert.That(left.GroupKeys, Is.Empty);
            Assert.That(audit, Does.Contain("Exploitation").And.Contain("group-left").And.Not.Contain("group-cut"));
        });
    }

    // Signed passkey scopes follow the keys: nothing armed is left to a person whose source is cut, or whose account is disabled there.
    [Test]
    public async Task PasskeyScopes_WhenTheSourceIsCutOrTheAccountDisabledThere_ShouldBeDropped()
    {
        var request = new SignInProviderRequest
        {
            Kind = SignInProviderKind.Other, ButtonName = "SSO scopes", Issuer = "https://scopes.example.test/", ClientId = "wilco", Secret = "Oidc-Secret-1"
        };
        var provider = await AddProviderAsync(request);
        var cut = $"oidc:{provider}:scopes";
        await SeedPersonAsync(cut, "scopes", provider);
        await SeedPersonAsync("ldap:scopes-off", "scopes-off");
        var scopes = _Api.Services.GetRequiredService<RegistrePortees>();
        foreach (var id in new[] { cut, "ldap:scopes-off" })
            scopes.Enregistrer(new PorteePasskey("local", "dc-prod", id, ["1113"], [], 3, DateTimeOffset.UtcNow.AddMinutes(30), null));
        int[] Left() => [scopes.Actives(cut, "dc-prod").Count, scopes.Actives("ldap:scopes-off", "dc-prod").Count];

        var before = Left();
        await _Admin.DeleteAsync($"/api/signin-methods/providers/{provider}");
        _Directory.Disabled.Add("scopes-off");
        await _Api.Services.GetRequiredService<IExternalPresence>().StillPresentAsync("ldap:scopes-off", CancellationToken.None);

        Assert.That((before, Left()), Is.EqualTo((new[] { 1, 1 }, new[] { 0, 0 })));
    }

    private async Task SeedAdminAsync(string principalId)
    {
        await using var db = await Db();
        db.RoleAssignments.Add(new RoleAssignmentRow
        {
            PrincipalType = PrincipalType.User, PrincipalId = principalId, Profile = Profiles.AdminInfra, ScopeType = ScopeType.All,
            CreatedAt = DateTimeOffset.UtcNow, CreatedBy = "test"
        });
        await db.SaveChangesAsync();
        _Api.Services.GetRequiredService<IAccessResolver>().Invalidate();
    }

    private async Task RemoveAdminsAsync()
    {
        await using var db = await Db();
        await db.RoleAssignments.ExecuteDeleteAsync();
        _Api.Services.GetRequiredService<IAccessResolver>().Invalidate();
    }

    private async Task<string> AddProviderAsync(SignInProviderRequest request)
    {
        var response = await _Admin.PostAsJsonAsync("/api/signin-methods/providers", request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<SignInProviderDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!.Id;
    }

    private static async Task<bool> ActiveAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<ApiResponse<EffectiveAccessDto>>("/api/me/access", ApiFactory.Json))!.Data!.Active;

    private async Task SeedPersonAsync(string id, string login, string source = SignInRules.DirectorySource, string[]? groups = null)
    {
        await using var db = await Db();
        db.ExternalPeople.Add(new ExternalPersonRow
        {
            Id = id, Source = source, Login = login, DisplayName = login, GroupKeys = [.. groups ?? []], GroupNames = [.. groups ?? []],
            FirstLoginAt = DateTimeOffset.UtcNow, LastLoginAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
    }

    private async Task<string> SeedTokenAsync(string owner, string login)
    {
        var token = ApiTokenRules.Generate();
        await using var db = await Db();
        db.ApiTokens.Add(new ApiTokenRow
        {
            OwnerId = owner, OwnerLogin = login, Name = "script", Hash = ApiTokenRules.Hash(token), Hint = ApiTokenRules.Hint(token),
            CreatedAt = DateTimeOffset.UtcNow, ExpiresAt = DateTimeOffset.UtcNow.AddDays(30)
        });
        await db.SaveChangesAsync();
        return token;
    }

    private Task<WilcoDbContext> Db() => _Api.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();

    private HttpClient Client(string token)
    {
        var client = _Api.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static string Jwt(string subject, string name, string[] roles, string? source = null)
    {
        var now = DateTime.UtcNow;
        var claims = new Dictionary<string, object> { ["sub"] = subject, ["preferred_username"] = name, ["roles"] = roles };
        if (source is not null)
            claims[SignInRules.SourceClaim] = source;
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = LocalAuth.Issuer, Audience = LocalAuth.Audience, Claims = claims, NotBefore = now, IssuedAt = now, Expires = now + LocalAuth.TokenLifetime,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(_Key), SecurityAlgorithms.HmacSha256)
        });
    }

    /// <summary>In-memory directory: everyone is there, except the departed identifiers; disabled or unreachable for those of the other lists.</summary>
    private sealed class FakeDirectory : IDirectoryClient
    {
        public HashSet<string> Gone { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Disabled { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Down { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Logins whose groups are not all given.</summary>
        public HashSet<string> GroupsCut { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, IReadOnlyList<(string Key, string Name)>> Groups { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Identifier of the account that bears a login, when it is not "ldap:login".</summary>
        public Dictionary<string, string> Ids { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Logins received with a password, in order.</summary>
        public List<string> Asked { get; } = [];

        public Task<DirectoryTestResultDto> TestAsync(DirectoryConfig config, CancellationToken ct) => Task.FromResult(new DirectoryTestResultDto());

        public Task<DirectoryPerson?> AuthenticateAsync(DirectoryConfig config, string login, string password, CancellationToken ct)
        {
            Asked.Add(login);
            return FindAsync(config, login, ct);
        }

        public Task<DirectoryPerson?> FindAsync(DirectoryConfig config, string login, CancellationToken ct)
        {
            if (Down.Contains(login))
                throw new DirectoryUnavailableException("annuaire injoignable");
            return Task.FromResult(Gone.Contains(login) ? null : new DirectoryPerson("cn=" + login, Ids.GetValueOrDefault(login, "ldap:" + login), login, login, null, Groups.GetValueOrDefault(login) ?? [])
            {
                Disabled = Disabled.Contains(login), GroupsComplete = !GroupsCut.Contains(login)
            });
        }

        public Task<IReadOnlyList<(string Key, string Name)>> SearchGroupsAsync(DirectoryConfig config, string text, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<(string Key, string Name)>>([]);
    }
}
