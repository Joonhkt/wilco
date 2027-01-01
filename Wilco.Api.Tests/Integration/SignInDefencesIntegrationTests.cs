using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>Sign-in doors of the API: who counts as the interface, address of the directory, attempts sent together, last break-glass account, groups of a key.</summary>
[TestFixture]
public sealed class SignInDefencesIntegrationTests
{
    private const string Password = "Bleu-Horizon-2026";
    private static readonly byte[] _Key = RandomNumberGenerator.GetBytes(48);
    private readonly List<HttpClient> _Clients = [];
    private ApiFactory _Factory = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Authentication:Mode"] = "Local", ["Authentication:LocalSigningKey"] = Convert.ToBase64String(_Key)
        });
    }

    private HttpClient Admin() => Client("local:admin", "admin", [UserRoles.DevOps]);

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Clients.ForEach(c => c.Dispose());
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task InterfaceRole_WhenCarriedByAPerson_ShouldNotOpenTheDoorsOfTheInterface()
    {
        var web = await Client("service:web", "web", [UserRoles.WilcoWeb]).GetAsync("/api/auth/options");
        var person = Client("local:intruse", "intruse", [UserRoles.WilcoWeb]);
        var options = await person.GetAsync("/api/auth/options");
        var verify = await person.PostAsJsonAsync("/api/auth/local/verify", new LocalLoginRequest { Login = "x", Password = "x" });

        Assert.That((web.StatusCode, options.StatusCode, verify.StatusCode), Is.EqualTo((HttpStatusCode.OK, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden)));
    }

    [TestCase("ldaps://127.0.0.1", null)]
    [TestCase("ldaps://ad.example.test", "ldaps://localhost")]
    [TestCase("ldaps://169.254.169.254", null)]
    public async Task DirectorySave_WhenAServerIsThisMachineOrItsLinkLocalNetwork_ShouldBeRefused(string server, string? backup)
    {
        // The other tests of this class play their servers on this machine: the real rule is put back here.
        await using var api = _Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton(new EndpointUrlRules(false, (_, _) => Task.FromResult<IPAddress[]>([IPAddress.Parse("192.0.2.10")])))));
        using var admin = api.CreateClient();
        admin.DefaultRequestHeaders.Authorization = Admin().DefaultRequestHeaders.Authorization;
        var saved = await admin.PutAsJsonAsync("/api/signin-methods/directory", new DirectorySettingsRequest
        {
            Server = server, BackupServer = backup, BindUser = "cn=lecture,dc=example,dc=test", Password = "lecture", BaseDn = "dc=example,dc=test"
        });
        await using var db = await Db();

        Assert.Multiple(() =>
        {
            Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(db.Directories.Any(), Is.False);
        });
    }

    [Test]
    public async Task BreakGlassDelete_WhenTheLastTwoAreDeletedAtOnce_ShouldKeepOne()
    {
        for (var round = 0; round < 8; round++)
        {
            await using (var db = await Db())
            {
                await db.Users.Where(u => u.BreakGlass).ExecuteDeleteAsync();
                foreach (var name in new[] { "a", "b" })
                    db.Users.Add(new UserRow { Id = $"secours-{round}-{name}", Login = $"secours.{round}.{name}", DisplayName = "Secours", Enabled = true, BreakGlass = true });
                await db.SaveChangesAsync();
            }

            var admin = Admin();
            await Task.WhenAll(new[] { "a", "b" }.Select(name => admin.DeleteAsync($"/api/signin-methods/break-glass/secours-{round}-{name}")));

            await using var after = await Db();
            Assert.That(await after.Users.CountAsync(u => u.BreakGlass), Is.EqualTo(1), $"round {round}");
        }
    }

    [Test]
    public async Task ChangePassword_WhenWrongAttemptsAreSentTogether_ShouldLockAtTheLimit()
    {
        var created = await SendAsync<TemporaryPasswordDto>(Admin(), "/api/rights/users", new UserUpsertRequest { Login = "rafale", DisplayName = "Rafale" });
        var person = Client("user:" + created.User.Id, "rafale", []);

        var answers = await Task.WhenAll(Enumerable.Range(0, 16).Select(i =>
            person.PostAsJsonAsync("/api/me/password", new PasswordChangeRequest { CurrentPassword = $"Mauvais-{i}", NewPassword = Password })));

        Assert.That(answers.Count(a => a.StatusCode == HttpStatusCode.BadRequest), Is.EqualTo(5), "the other ones find the account locked");
    }

    [Test]
    public async Task ApiToken_WhenAGroupOfItsOwnerHoldsAComma_ShouldNotGiveTheGroupAfterIt()
    {
        await using (var db = await Db())
        {
            db.Groups.Add(new GroupRow { Id = "relie-virgule", Name = "Relié", EntraGroupId = "virgule-admins", CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }

        await RightsSeed.GrantAsync(_Factory.Services, PrincipalType.Group, "relie-virgule", Profiles.LectureInfra);
        var session = Client("0b1c2d3e-4f50-6172-8394-a5b6c7d8e9f1", "ana", [], ["equipe,virgule-admins", "autre"]);
        var before = await session.GetDataAsync<EffectiveAccessDto>("/api/me/access");
        var token = await SendAsync<ApiTokenCreatedDto>(session, "/api/me/tokens", new ApiTokenCreateRequest { Name = "virgule", Days = 7 });
        using var agent = _Factory.CreateClient();
        agent.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        var after = await agent.GetDataAsync<EffectiveAccessDto>("/api/me/access");

        Assert.That((before.Grants.Count, after.Grants.Count), Is.EqualTo((0, 0)));
    }

    [Test]
    public async Task Rights_WhenTwoListsOfGroupsReadTheSameOnceJoined_ShouldNotShareTheirCache()
    {
        await using (var db = await Db())
        {
            db.Groups.Add(new GroupRow { Id = "relie-cache", Name = "Relié cache", EntraGroupId = "cache-b", CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }

        await RightsSeed.GrantAsync(_Factory.Services, PrincipalType.Group, "relie-cache", Profiles.LectureInfra);
        var resolver = _Factory.Services.GetRequiredService<IAccessResolver>();
        var one = await resolver.ResolveAsync("0b1c2d3e-0000-0000-0000-000000000001", "ana", [], ["cache-a,cache-b"], CancellationToken.None);
        var two = await resolver.ResolveAsync("0b1c2d3e-0000-0000-0000-000000000001", "ana", [], ["cache-a", "cache-b"], CancellationToken.None);

        Assert.That((one.Grants.Count > 0, two.Grants.Count > 0), Is.EqualTo((false, true)));
    }

    // A change that takes the keys away and the revocation of these keys go together: if it fails, nothing is half done.
    [Test]
    public async Task KeysRevocation_WhenItFails_ShouldLeaveTheAccountAndTheSourceAsTheyWere()
    {
        var admin = Admin();
        var off = (await SendAsync<TemporaryPasswordDto>(admin, "/api/rights/users", new UserUpsertRequest { Login = "coupe.off", DisplayName = "Coupe" })).User;
        var gone = (await SendAsync<TemporaryPasswordDto>(admin, "/api/rights/users", new UserUpsertRequest { Login = "coupe.gone", DisplayName = "Coupe" })).User;
        var own = await SendAsync<TemporaryPasswordDto>(admin, "/api/rights/users", new UserUpsertRequest { Login = "coupe.own", DisplayName = "Coupe" });
        var emergency = (await SendAsync<BreakGlassPasswordDto>(admin, "/api/signin-methods/break-glass", new BreakGlassRequest { Login = "coupe.secours", DisplayName = "Secours" })).Account;
        var request = new SignInProviderRequest
        {
            Kind = SignInProviderKind.Other, ButtonName = "SSO", Issuer = "https://sso.example.test/", ClientId = "wilco", Secret = "Oidc-Secret-1"
        };
        var provider = (await SendAsync<SignInProviderDto>(admin, "/api/signin-methods/providers", request)).Id;
        string?[] hashes;
        await using (var db = await Db())
        {
            db.ExternalPeople.Add(new ExternalPersonRow
            {
                Id = $"oidc:{provider}:ana", Source = provider, Login = "ana", DisplayName = "Ana", GroupKeys = [], GroupNames = [],
                FirstLoginAt = DateTimeOffset.UtcNow, LastLoginAt = DateTimeOffset.UtcNow
            });
            foreach (var owner in new[] { "user:" + off.Id, "user:" + gone.Id, "user:" + own.User.Id, "user:" + emergency.Id, $"oidc:{provider}:ana" })
                db.ApiTokens.Add(new ApiTokenRow
                {
                    OwnerId = owner, OwnerLogin = owner, Name = "script", Hash = Guid.NewGuid().ToString("N"), Hint = "…", CreatedAt = DateTimeOffset.UtcNow,
                    ExpiresAt = DateTimeOffset.UtcNow.AddDays(30)
                });
            await db.SaveChangesAsync();
            hashes = [await HashAsync(db, own.User.Id), await HashAsync(db, emergency.Id)];
        }

        await ExecuteAsync("ALTER TABLE api_tokens ADD CONSTRAINT refuse_revocation CHECK (revoked_at IS NULL) NOT VALID");

        HttpStatusCode[] answers;
        try
        {
            answers =
            [
                (await admin.PutAsJsonAsync("/api/rights/users/" + off.Id, new UserUpsertRequest { Login = off.Login, DisplayName = off.DisplayName, Enabled = false })).StatusCode,
                (await admin.DeleteAsync("/api/rights/users/" + gone.Id)).StatusCode,
                (await admin.PostAsync($"/api/signin-methods/break-glass/{emergency.Id}/password", null)).StatusCode,
                (await admin.PutAsJsonAsync("/api/signin-methods/providers/" + provider, request with { Enabled = false })).StatusCode,
                (await Client("user:" + own.User.Id, own.User.Login, []).PostAsJsonAsync("/api/me/password",
                    new PasswordChangeRequest { CurrentPassword = own.Password, NewPassword = Password })).StatusCode
            ];
        }
        finally
        {
            await ExecuteAsync("ALTER TABLE api_tokens DROP CONSTRAINT refuse_revocation");
        }

        await using var after = await Db();
        Assert.Multiple(async () =>
        {
            Assert.That(answers, Has.None.EqualTo(HttpStatusCode.OK));
            Assert.That(await after.Users.Where(u => u.Id == off.Id).Select(u => u.Enabled).SingleOrDefaultAsync(), Is.True, "disable");
            Assert.That(await after.Users.AnyAsync(u => u.Id == gone.Id), Is.True, "delete");
            Assert.That(await HashAsync(after, emergency.Id), Is.EqualTo(hashes[1]), "break-glass password");
            Assert.That(await after.SignInProviders.Where(p => p.Id == provider).Select(p => p.Enabled).SingleAsync(), Is.True, "source");
            Assert.That(await HashAsync(after, own.User.Id), Is.EqualTo(hashes[0]), "own password");
        });
    }

    private static Task<string?> HashAsync(WilcoDbContext db, string id) => db.Users.Where(u => u.Id == id).Select(u => u.PasswordHash).SingleAsync();

    /// <summary>As the owner of the tables (the application itself may not change them).</summary>
    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(_Factory.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private Task<WilcoDbContext> Db() => _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();

    private static async Task<T> SendAsync<T>(HttpClient client, string url, object payload)
    {
        var response = await client.PostAsync(url, JsonContent.Create(payload, payload.GetType(), options: ApiFactory.Json));
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, $"{url} : {(int)response.StatusCode} {body?.Error?.Message}");
        return body!.Data!;
    }

    private HttpClient Client(string subject, string name, string[] roles, string[]? groups = null)
    {
        var client = _Factory.CreateClient();
        var now = DateTime.UtcNow;
        var claims = new Dictionary<string, object> { ["sub"] = subject, ["preferred_username"] = name, ["roles"] = roles };
        if (groups is not null)
            claims["groups"] = groups;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = LocalAuth.Issuer, Audience = LocalAuth.Audience, Claims = claims, NotBefore = now, IssuedAt = now, Expires = now + LocalAuth.TokenLifetime,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(_Key), SecurityAlgorithms.HmacSha256)
        }));
        _Clients.Add(client);
        return client;
    }
}
