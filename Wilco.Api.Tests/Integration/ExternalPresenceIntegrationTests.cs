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
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Wilco.Api.Data;
using Wilco.Api.Services.Connexion;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Security: a directory person that the reread no longer finds loses their API tokens (revoked, traced) and rights,
///     like a disabled local account; a person still there, or an unreachable directory, changes nothing.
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
    public async Task ApiToken_WhenItsOwnerIsNoLongerInTheDirectory_ShouldBeRevokedAndAudited()
    {
        await SeedPersonAsync("ldap:parti", "parti");
        var token = await SeedTokenAsync("ldap:parti", "parti");
        _Directory.Gone.Add("parti");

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
            Assert.That((await byToken.GetAsync("/api/me/access")).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), "ses jetons aussi");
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

    private async Task SeedPersonAsync(string id, string login)
    {
        await using var db = await Db();
        db.ExternalPeople.Add(new ExternalPersonRow
        {
            Id = id, Source = SignInRules.DirectorySource, Login = login, DisplayName = login, GroupKeys = [], GroupNames = [],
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

    /// <summary>In-memory directory: everyone is there, except the departed identifiers; unreachable for those of "Down".</summary>
    private sealed class FakeDirectory : IDirectoryClient
    {
        public HashSet<string> Gone { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Down { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Task<DirectoryTestResultDto> TestAsync(DirectoryConfig config, CancellationToken ct) => Task.FromResult(new DirectoryTestResultDto());

        public Task<DirectoryPerson?> AuthenticateAsync(DirectoryConfig config, string login, string password, CancellationToken ct) =>
            FindAsync(config, login, ct);

        public Task<DirectoryPerson?> FindAsync(DirectoryConfig config, string login, CancellationToken ct)
        {
            if (Down.Contains(login))
                throw new DirectoryUnavailableException("annuaire injoignable");
            return Task.FromResult(Gone.Contains(login) ? null : new DirectoryPerson("cn=" + login, "ldap:" + login, login, login, null, []));
        }

        public Task<IReadOnlyList<(string Key, string Name)>> SearchGroupsAsync(DirectoryConfig config, string text, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<(string Key, string Name)>>([]);
    }
}
