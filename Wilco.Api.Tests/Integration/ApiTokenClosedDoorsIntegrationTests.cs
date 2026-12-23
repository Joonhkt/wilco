using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Doors closed to the API token, end to end: the real HTTP request "Authorization: Bearer wlc_…" of a token with
///     the widest rights ("everything in write", then a token from before "All my rights") of an account that has all roles. Writes of
///     Permissions, sign-in methods, security settings, export with secrets, import: 403 with the refusal message, nothing written;
///     reads pass; the same call by a session passes. Completes the tests of the filters alone (<c>AccountsNotByTokenTests</c>,
///     <c>ConfigurationNotByTokenTests</c>, <c>SecuritySettingsByTokenTests</c>), which the Lab could not replay (break-glass account without token).
/// </summary>
[TestFixture]
public sealed class ApiTokenClosedDoorsIntegrationTests
{
    private const string ExportPassword = "mot-de-passe-export";

    private ApiFactory _Factory = null!;
    private HttpClient _Session = null!;
    private HttpClient _WriteAll = null!;
    private HttpClient _Before = null!;
    private UserDto _User = null!;
    private GroupDto _Group = null!;
    private RoleDto _Role = null!;

    /// <summary>All writes of Permissions and sign-in methods: method, route (as declared), valid body.</summary>
    private static readonly (string Method, string Route, object? Body)[] _AccountWrites =
    [
        ("POST", "api/rights/users", new UserUpsertRequest { Login = "par-jeton", DisplayName = "Par jeton" }),
        ("PUT", "api/rights/users/{id}", new UserUpsertRequest { Login = "cible-jeton", DisplayName = "Changé par jeton" }),
        ("POST", "api/rights/users/{id}/password-reset", null),
        ("DELETE", "api/rights/users/{id}", null),
        ("POST", "api/rights/groups", new GroupUpsertRequest { Name = "Par jeton" }),
        ("PUT", "api/rights/groups/{id}", new GroupUpsertRequest { Name = "Changé par jeton" }),
        ("PUT", "api/rights/groups/{id}/members", new GroupMembersRequest()),
        ("DELETE", "api/rights/groups/{id}", null),
        ("POST", "api/rights/roles", new RoleUpsertRequest { Name = "Par jeton", Functions = [Capabilities.Infrastructure] }),
        ("PUT", "api/rights/roles/{id}", new RoleUpsertRequest { Name = "Changé par jeton", Functions = [Capabilities.Infrastructure] }),
        ("POST", "api/rights/roles/{id}/reset", null),
        ("DELETE", "api/rights/roles/{id}", null),
        ("POST", "api/rights/assignments", new AssignmentRequest { PrincipalType = PrincipalType.User, PrincipalId = "{user}", Profile = "{role}" }),
        ("DELETE", "api/rights/assignments/{id:long}", null),
        ("POST", "api/rights/admin-revocations/{id}/confirm", null),
        ("POST", "api/rights/admin-revocations/{id}/code", null),
        ("PUT", "api/rights/roles/{id}/notifications", new NotificationChoicesRequest()),
        ("POST", "api/rights/admin-revocations/{id}/refuse", null),
        ("POST", "api/rights/admin-revocations/{id}/cancel", null),
        ("POST", "api/rights/admin-revocations/link", new AdminRevocationLinkRequest { Token = "lien" }),
        ("POST", "api/rights/admin-revocations/link/confirm", new AdminRevocationLinkRequest { Token = "lien" }),
        ("POST", "api/rights/admin-revocations/link/refuse", new AdminRevocationLinkRequest { Token = "lien" }),
        ("POST", "api/signin-methods/providers", new SignInProviderRequest { ButtonName = "Par jeton", Issuer = "https://idp.example", ClientId = "wilco" }),
        ("PUT", "api/signin-methods/providers/{id}", new SignInProviderRequest { ButtonName = "Par jeton", Issuer = "https://idp.example", ClientId = "wilco" }),
        ("DELETE", "api/signin-methods/providers/{id}", null),
        ("POST", "api/signin-methods/providers/test", new SignInProviderTestRequest()),
        ("PUT", "api/signin-methods/directory", new DirectorySettingsRequest { Server = "ldaps://annuaire.example", BindUser = "cn=wilco", BaseDn = "dc=example" }),
        ("DELETE", "api/signin-methods/directory", null),
        ("POST", "api/signin-methods/directory/test", new DirectorySettingsRequest { Server = "ldaps://annuaire.example", BindUser = "cn=wilco", BaseDn = "dc=example" }),
        ("POST", "api/signin-methods/break-glass", new BreakGlassRequest { Login = "secours-jeton", DisplayName = "Secours par jeton" }),
        ("POST", "api/signin-methods/break-glass/{id}/password", null),
        ("DELETE", "api/signin-methods/break-glass/{id}", null),
        ("POST", "api/rights/linked-groups", new LinkGroupRequest { Key = "g-jeton", Name = "Par jeton", Source = "entra", Profile = "{role}" }),
        ("PUT", "api/rights/linked-groups/{groupId}", new LinkGroupRequest { Key = "g-jeton", Name = "Par jeton", Source = "entra", Profile = "{role}" })
    ];

    /// <summary>Reads of the same pages, open to the token.</summary>
    private static readonly string[] _Reads =
    [
        "/api/rights/users", "/api/rights/groups", "/api/rights/roles", "/api/rights/functions", "/api/rights/assignments",
        "/api/rights/admin-revocations", "/api/rights/linked-groups", "/api/signin-methods", "/api/settings", "/api/configuration",
        "/api/public-address"
    ];

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        // The whole security catalog is written by two tokens of the same person: changes rate raised by the factory.
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Session = _Factory.CreateClient();
        _WriteAll = TokenClient((await CreateTokenAsync("tout-ecrire")).Token);
        // Token from before per-token rights ("All my rights"): no domain filter, only the closed doors stop it.
        var before = await CreateTokenAsync("avant");
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
            await db.ApiTokens.Where(t => t.Id == before.Info.Id).ExecuteUpdateAsync(set => set.SetProperty(t => t.Scope, (string?)null));
        _Before = TokenClient(before.Token);

        _User = (await SendAsync<TemporaryPasswordDto>(_Session, "POST", "/api/rights/users", new UserUpsertRequest { Login = "cible-jeton", DisplayName = "Cible" })).User;
        _Group = await SendAsync<GroupDto>(_Session, "POST", "/api/rights/groups", new GroupUpsertRequest { Name = "Cible du jeton" });
        _Role = await SendAsync<RoleDto>(_Session, "POST", "/api/rights/roles",
            new RoleUpsertRequest { Name = "Cible du jeton", Functions = [Capabilities.Infrastructure] });
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Before.Dispose();
        _WriteAll.Dispose();
        _Session.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public void AccountWrites_WhenListed_ShouldCoverEveryWriteOfTheRightsAndSignInControllers()
    {
        // A write added to these controllers without a row here: this test fails, and the added row proves its refusal to the token.
        var declared = _Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Select(e => (Endpoint: e, Action: e.Metadata.GetMetadata<ControllerActionDescriptor>()))
            .Where(e => e.Action is not null
                        && (e.Action.ControllerTypeInfo.AsType() == typeof(RightsController) || e.Action.ControllerTypeInfo.AsType() == typeof(SignInMethodsController))
                        && ApiTokenScopeMap.IsWrite(e.Action.MethodInfo))
            .SelectMany(e => e.Endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Select(m => $"{m} {e.Endpoint.RoutePattern.RawText}"))
            .ToList();

        Assert.That(declared, Is.SubsetOf(_AccountWrites.Select(w => $"{w.Method} {w.Route}").ToList()));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task AccountWrites_WhenSentByAToken_ShouldAllBeRefusedAndWriteNothing(bool before)
    {
        var token = before ? _Before : _WriteAll;
        var refusals = new List<string>();

        foreach (var (method, route, body) in _AccountWrites)
        {
            using var response = await SendRawAsync(token, method, Url(route), Filled(body));
            var message = (await response.Content.ReadFromJsonAsync<ApiResponse<object>>(ApiFactory.Json))?.Error?.Message;
            if (response.StatusCode != HttpStatusCode.Forbidden || message != Messages.Error_ApiToken_NoAccounts)
                refusals.Add($"{method} {route} → {(int)response.StatusCode} « {message} »");
        }

        var users = await SendAsync<IReadOnlyList<UserDto>>(_Session, "GET", "/api/rights/users", null);
        var groups = await SendAsync<IReadOnlyList<GroupDto>>(_Session, "GET", "/api/rights/groups", null);
        var roles = await SendAsync<IReadOnlyList<RoleDto>>(_Session, "GET", "/api/rights/roles", null);
        var assignments = await SendAsync<IReadOnlyList<AssignmentDto>>(_Session, "GET", "/api/rights/assignments", null);
        var linked = await SendAsync<IReadOnlyList<LinkedGroupDto>>(_Session, "GET", "/api/rights/linked-groups", null);
        Assert.Multiple(() =>
        {
            Assert.That(refusals, Is.Empty, "403 et « Un jeton ne gère pas les comptes… » attendus partout");
            Assert.That(users.Select(u => u.Login), Has.None.EqualTo("par-jeton").And.None.EqualTo("secours-jeton"));
            Assert.That(users.Single(u => u.Id == _User.Id).DisplayName, Is.EqualTo("Cible"));
            Assert.That(groups.Single(g => g.Id == _Group.Id).Name, Is.EqualTo("Cible du jeton"));
            Assert.That(groups.Select(g => g.Name), Has.None.EqualTo("Par jeton"));
            Assert.That(roles.Single(r => r.Id == _Role.Id).Name, Is.EqualTo("Cible du jeton"));
            Assert.That(roles.Select(r => r.Name), Has.None.EqualTo("Par jeton"));
            Assert.That(assignments.Select(a => a.PrincipalId), Has.None.EqualTo(_User.Id));
            Assert.That(linked, Is.Empty);
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task Reads_WhenSentByAToken_ShouldPass(bool before)
    {
        var token = before ? _Before : _WriteAll;
        var failures = new List<string>();

        foreach (var url in _Reads)
        {
            using var response = await token.GetAsync(url);
            if (response.StatusCode != HttpStatusCode.OK)
                failures.Add($"GET {url} → {(int)response.StatusCode}");
        }

        Assert.That(failures, Is.Empty);
    }

    [Test]
    public async Task AccountWrite_WhenSentByASession_ShouldPass()
    {
        // The same call as the token, by the person: the refusal does come from the token, not from the request.
        var role = await SendAsync<RoleDto>(_Session, "POST", "/api/rights/roles",
            new RoleUpsertRequest { Name = "Par la personne", Functions = [Capabilities.Infrastructure] });
        using var deleted = await SendRawAsync(_Session, "DELETE", $"/api/rights/roles/{role.Id}", null);

        Assert.That(deleted.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task SecuritySettings_WhenWrittenByAToken_ShouldAllBeRefusedAndKeepTheirValue(bool before)
    {
        var token = before ? _Before : _WriteAll;
        var settingsBefore = await SettingsAsync();
        var closed = SettingsCatalog.All.Where(SettingsService.ClosedToToken).ToList();
        var failures = new List<string>();

        // The application address is not set through this route by anyone (400): its window, refused to the token below.
        foreach (var definition in closed.Where(d => d.Key != SecuritySettings.PublicAddress.Key))
        {
            using var set = await SendRawAsync(token, "PUT", $"/api/settings/{definition.Key}", new SettingUpdateRequest { Value = definition.Default });
            var message = (await set.Content.ReadFromJsonAsync<ApiResponse<object>>(ApiFactory.Json))?.Error?.Message;
            if (set.StatusCode != HttpStatusCode.Forbidden || message != Messages.Error_ApiToken_NoSecuritySettings)
                failures.Add($"PUT {definition.Key} → {(int)set.StatusCode} « {message} »");
        }

        // Back to the default: a few keys are enough (same guard, changes rate spared).
        foreach (var definition in closed.Where(d => d.Key == SecuritySettings.RateLimitStrict.Key || d.Key.StartsWith("securite.zone.", StringComparison.Ordinal)).Take(3))
        {
            using var reset = await SendRawAsync(token, "DELETE", $"/api/settings/{definition.Key}", null);
            if (reset.StatusCode != HttpStatusCode.Forbidden)
                failures.Add($"DELETE {definition.Key} → {(int)reset.StatusCode}");
        }

        using var address = await SendRawAsync(token, "PUT", "/api/public-address", new PublicAddressRequest { Url = "https://wilco.example" });
        var settingsAfter = await SettingsAsync();

        Assert.Multiple(() =>
        {
            Assert.That(closed, Has.Count.GreaterThan(10), "tout le groupe Sécurité");
            Assert.That(failures, Is.Empty, "403 et « Un jeton ne change pas les réglages de sécurité… » attendus partout");
            Assert.That(address.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "adresse de l'application");
            Assert.That(settingsAfter, Is.EqualTo(settingsBefore), "aucune valeur changée");
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task OtherSetting_WhenWrittenByAToken_ShouldPass(bool before)
    {
        // Outside the Security group, "Settings: write" stays open to the token: the closed door only closes security.
        var key = DirectSettings.RhythmSeconds.Key;
        var value = (await SettingsAsync())[key];

        using var set = await SendRawAsync(before ? _Before : _WriteAll, "PUT", $"/api/settings/{key}", new SettingUpdateRequest { Value = value });

        Assert.That(set.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    [Test]
    public async Task SecuritySetting_WhenWrittenByASession_ShouldPass()
    {
        var key = SecuritySettings.RateLimitStrict.Key;
        var value = (await SettingsAsync())[key];

        using var set = await SendRawAsync(_Session, "PUT", $"/api/settings/{key}", new SettingUpdateRequest { Value = value });

        Assert.That(set.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task Export_WhenSentByAToken_ShouldRefuseSecretsAndDatabaseAndAllowTheRest(bool before)
    {
        var token = before ? _Before : _WriteAll;

        using var secrets = await SendRawAsync(token, "POST", "/api/configuration/export",
            new ConfigurationExportRequest { Parts = ConfigurationParts.All, Secrets = ConfigurationSecrets.Encrypted, Password = ExportPassword });
        var secretsMessage = (await secrets.Content.ReadFromJsonAsync<ApiResponse<object>>(ApiFactory.Json))?.Error?.Message;
        using var database = await SendRawAsync(token, "POST", "/api/configuration/export",
            new ConfigurationExportRequest { Parts = ConfigurationParts.All, Secrets = ConfigurationSecrets.Excluded, Database = true, Password = ExportPassword });
        using var plain = await SendRawAsync(token, "POST", "/api/configuration/export",
            new ConfigurationExportRequest { Parts = ConfigurationParts.All, Secrets = ConfigurationSecrets.Excluded });
        var file = await plain.Content.ReadFromJsonAsync<ApiResponse<ConfigurationExportDto>>(ApiFactory.Json);
        using var session = await SendRawAsync(_Session, "POST", "/api/configuration/export",
            new ConfigurationExportRequest { Parts = ConfigurationParts.All, Secrets = ConfigurationSecrets.Encrypted, Password = ExportPassword });

        Assert.Multiple(() =>
        {
            Assert.That(secrets.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(secretsMessage, Is.EqualTo(Messages.Error_ApiToken_NoSecretExport));
            Assert.That(database.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "base complète");
            Assert.That(plain.StatusCode, Is.EqualTo(HttpStatusCode.OK), "sans les secrets : ouvert au jeton");
            Assert.That(file!.Data!.Secrets, Is.EqualTo(ConfigurationSecrets.Excluded));
            Assert.That(session.StatusCode, Is.EqualTo(HttpStatusCode.OK), "la personne exporte les secrets chiffrés");
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task Import_WhenSentByAToken_ShouldBeRefusedAndCreateNoAccount(bool before)
    {
        var token = before ? _Before : _WriteAll;
        var login = before ? "importe-avant" : "importe-tout";
        // A file carrying an account the database no longer has: importing it would recreate it.
        var account = (await SendAsync<TemporaryPasswordDto>(_Session, "POST", "/api/rights/users", new UserUpsertRequest { Login = login, DisplayName = login })).User;
        var export = await SendAsync<ConfigurationExportDto>(_Session, "POST", "/api/configuration/export",
            new ConfigurationExportRequest { Parts = [ConfigurationParts.Rights], Secrets = ConfigurationSecrets.Excluded });
        await SendAsync<bool>(_Session, "DELETE", $"/api/rights/users/{account.Id}", null);
        var request = new ConfigurationImportRequest
        {
            ContentBase64 = export.ContentBase64, Modes = new Dictionary<string, ConfigurationImportMode> { [ConfigurationParts.Rights] = ConfigurationImportMode.Merge }
        };

        using var import = await SendRawAsync(token, "POST", "/api/configuration/importer", request);
        var message = (await import.Content.ReadFromJsonAsync<ApiResponse<object>>(ApiFactory.Json))?.Error?.Message;
        using var verify = await SendRawAsync(token, "POST", "/api/configuration/verifier", request);
        var afterToken = await SendAsync<IReadOnlyList<UserDto>>(_Session, "GET", "/api/rights/users", null);
        var verified = await SendAsync<ConfigurationImportReportDto>(_Session, "POST", "/api/configuration/verifier", request);
        var report = await SendAsync<ConfigurationImportReportDto>(_Session, "POST", "/api/configuration/importer", request with { VerificationToken = verified.VerificationToken });
        var afterSession = await SendAsync<IReadOnlyList<UserDto>>(_Session, "GET", "/api/rights/users", null);

        Assert.Multiple(() =>
        {
            Assert.That(import.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(message, Is.EqualTo(Messages.Error_ApiToken_NoImport));
            Assert.That(verify.StatusCode, Is.EqualTo(HttpStatusCode.OK), "vérifier n'écrit rien : ouvert au jeton");
            Assert.That(afterToken.Select(u => u.Login), Has.None.EqualTo(login), "aucun compte créé par le jeton");
            Assert.That(report.Applied, Is.True, "la personne importe le même fichier");
            Assert.That(afterSession.Select(u => u.Login), Has.Some.EqualTo(login));
        });
    }

    /// <summary>Declared route → address: the identifiers target the real objects created by the person (the token would change them without the refusal).</summary>
    private string Url(string route) =>
        "/" + route
            .Replace("users/{id}", $"users/{_User.Id}", StringComparison.Ordinal)
            .Replace("groups/{id}", $"groups/{_Group.Id}", StringComparison.Ordinal)
            .Replace("roles/{id}", $"roles/{_Role.Id}", StringComparison.Ordinal)
            .Replace("{id:long}", "1", StringComparison.Ordinal)
            .Replace("{id}", "inconnu", StringComparison.Ordinal)
            .Replace("{groupId}", "g-jeton", StringComparison.Ordinal);

    private object? Filled(object? body) => body switch
    {
        AssignmentRequest assignment => assignment with { PrincipalId = _User.Id, Profile = _Role.Id },
        LinkGroupRequest link => link with { Profile = _Role.Id },
        GroupMembersRequest members => members with { UserIds = [_User.Id] },
        _ => body
    };

    private async Task<Dictionary<string, string>> SettingsAsync() =>
        (await SendAsync<IReadOnlyList<SettingDto>>(_Session, "GET", "/api/settings", null)).ToDictionary(s => s.Key, s => s.Value, StringComparer.Ordinal);

    private HttpClient TokenClient(string token)
    {
        var client = _Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private async Task<ApiTokenCreatedDto> CreateTokenAsync(string name) =>
        await SendAsync<ApiTokenCreatedDto>(_Session, "POST", "/api/me/tokens", new ApiTokenCreateRequest { Name = name, Days = 7, Scope = ApiTokenScopes.WriteAll });

    private static async Task<HttpResponseMessage> SendRawAsync(HttpClient client, string method, string url, object? body)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (body is not null)
            request.Content = JsonContent.Create(body, body.GetType(), options: ApiFactory.Json);
        return await client.SendAsync(request);
    }

    private static async Task<T> SendAsync<T>(HttpClient client, string method, string url, object? body)
    {
        using var response = await SendRawAsync(client, method, url, body);
        var result = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(result!.Success, Is.True, $"{method} {url} : {result.Error?.Message}");
        return result.Data!;
    }
}
