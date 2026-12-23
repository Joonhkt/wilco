using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Blocked role ("rights add up, except a ban"): given to the person or to one of their groups, it cancels all their
///     other rights; locked, on "all" only; an admin does not block themselves and the last admin never is. A new database
///     per test: the admin count does not depend on the other tests.
/// </summary>
[TestFixture]
public sealed class BlockedRoleIntegrationTests
{
    private const string NewPassword = "Bleu-Horizon-2026";
    private static readonly byte[] _Key = RandomNumberGenerator.GetBytes(48);
    private readonly List<HttpClient> _Clients = [];
    private readonly SharedApiHosts _Hosts = new();
    private ApiFactory _Factory = null!;

    /// <summary>Administrator of the server configuration ("local:admin", DevOps role): outside the accounts of the Permissions page.</summary>
    private HttpClient _Admin = null!;

    [SetUp]
    public async Task SetUp()
    {
        _Factory = await _Hosts.GetAsync(settings: new Dictionary<string, string>
        {
            ["Authentication:Mode"] = "Local", ["Authentication:LocalSigningKey"] = Convert.ToBase64String(_Key)
        });
        _Admin = _Factory.CreateClient();
        _Admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token("local:admin", "admin", [UserRoles.DevOps]));
    }

    [TearDown]
    public void TearDown()
    {
        _Admin.Dispose();
        _Clients.ForEach(c => c.Dispose());
        _Clients.Clear();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task Blocked_WhenGivenToOneOfHisGroups_ShouldWinOverHisAdminInfraAndSeeNothing()
    {
        var (other, otherClient) = await AdminAsync("autre.admin", "Autre Admin");
        var created = await CreateAsync("paul.morel", "Paul Morel");
        await RightsSeed.GrantAsync(_Factory.Services, PrincipalType.User, created.User.Id, Profiles.AdminInfra);
        var paul = await ActivateAsync(created);
        var group = await SendAsync<GroupDto>(_Admin, HttpMethod.Post, "/api/rights/groups", new GroupUpsertRequest { Name = "Partis" });
        await SendAsync<GroupDto>(_Admin, HttpMethod.Put, $"/api/rights/groups/{group.Id}/members", new GroupMembersRequest { UserIds = [created.User.Id] });
        var block = await GrantAsync(PrincipalType.Group, group.Id, Profiles.Bloque);
        // Paul loses admin: another admin confirms.
        var pending = (await block.Content.ReadFromJsonAsync<ApiResponse<AssignmentDto>>(ApiFactory.Json))!.Error!.Context;
        var confirmed = await otherClient.PostAsJsonAsync($"/api/rights/admin-revocations/{pending}/confirm", new { });

        var mine = await GetAsync<EffectiveAccessDto>(paul, "/api/me/access");
        var seen = await GetAsync<EffectiveAccessDto>(_Admin, $"/api/rights/access/user:{created.User.Id}");
        var users = await paul.GetAsync("/api/rights/users");
        var datacenters = await paul.GetAsync("/api/datacenters");
        var otherAccess = await GetAsync<EffectiveAccessDto>(_Admin, $"/api/rights/access/user:{other.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(block.StatusCode, Is.EqualTo(HttpStatusCode.Accepted));
            Assert.That(confirmed.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(mine.Blocked, Is.True);
            Assert.That(mine.Grants, Is.Empty);
            Assert.That(mine.Spaces, Is.Empty);
            Assert.That(mine.Roles, Is.Empty);
            Assert.That(seen.Profiles, Does.Contain(Profiles.Bloque).And.Contain(Profiles.AdminInfra), "« Ce que voit » liste encore ses rôles");
            Assert.That(seen.Blocked, Is.True);
            Assert.That(users.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(datacenters.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(otherAccess.Blocked, Is.False);
        });
    }

    [Test]
    public async Task Block_WhenAdminBlocksHimselfOrTheLastAdmin_ShouldRefuseAndAudit()
    {
        var (chefUser, chef) = await AdminAsync("chef.infra", "Chef Infra");
        var group = await SendAsync<GroupDto>(_Admin, HttpMethod.Post, "/api/rights/groups", new GroupUpsertRequest { Name = "Équipe" });
        await SendAsync<GroupDto>(_Admin, HttpMethod.Put, $"/api/rights/groups/{group.Id}/members", new GroupMembersRequest { UserIds = [chefUser.Id] });

        var self = await chef.PostAsJsonAsync("/api/rights/assignments", Request(PrincipalType.User, chefUser.Id, Profiles.Bloque));
        var ownGroup = await chef.PostAsJsonAsync("/api/rights/assignments", Request(PrincipalType.Group, group.Id, Profiles.Bloque));
        // A break-glass account does not count as the remaining admin.
        await SendAsync<BreakGlassPasswordDto>(_Admin, HttpMethod.Post, "/api/signin-methods/break-glass",
            new BreakGlassRequest { Login = "secours.bloque", DisplayName = "Secours" });
        var last = await GrantAsync(PrincipalType.User, chefUser.Id, Profiles.Bloque);
        var lastBody = await last.Content.ReadFromJsonAsync<ApiResponse<AssignmentDto>>(ApiFactory.Json);
        var selfBody = await self.Content.ReadFromJsonAsync<ApiResponse<AssignmentDto>>(ApiFactory.Json);

        // A second admin: blocking the first becomes possible, but the second does not join a blocked group.
        var (secondUser, second) = await AdminAsync("second.admin", "Second Admin");
        var blocked = await second.PostAsJsonAsync("/api/rights/assignments", Request(PrincipalType.User, chefUser.Id, Profiles.Bloque));
        // Blocking an admin takes admin away from them: an admin other than the requester confirms.
        var pending = (await blocked.Content.ReadFromJsonAsync<ApiResponse<AssignmentDto>>(ApiFactory.Json))!.Error!.Context;
        var confirmed = await _Admin.PostAsJsonAsync($"/api/rights/admin-revocations/{pending}/confirm", new { });
        var barred = await SendAsync<GroupDto>(_Admin, HttpMethod.Post, "/api/rights/groups", new GroupUpsertRequest { Name = "Bannis" });
        await GrantAsync(PrincipalType.Group, barred.Id, Profiles.Bloque);
        var join = await second.PutAsJsonAsync($"/api/rights/groups/{barred.Id}/members", new GroupMembersRequest { UserIds = [secondUser.Id] });
        var chefAfter = await chef.GetAsync("/api/rights/users");
        var audit = await GetAsync<AuditPage>(_Admin, $"/api/audit?action={AuditActions.RightGrant}");

        Assert.Multiple(() =>
        {
            Assert.That(self.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(selfBody!.Error!.Message, Is.EqualTo(Messages.Account_Error_SelfBlock));
            Assert.That(ownGroup.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "son propre groupe le bloquerait");
            Assert.That(last.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(lastBody!.Error!.Message, Is.EqualTo(Messages.Rights_Error_LastAdminBlocked));
            Assert.That(blocked.StatusCode, Is.EqualTo(HttpStatusCode.Accepted), "un autre admin reste : demande à confirmer");
            Assert.That(confirmed.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(join.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "entrer dans un groupe bloqué, c'est se bloquer");
            Assert.That(chefAfter.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(audit.Items.Any(e => !e.Success && e.Details == Messages.Account_Error_SelfBlock), Is.True, "refus tracé");
            Assert.That(audit.Items.Any(e => !e.Success && e.Details == Messages.Rights_Error_LastAdminBlocked), Is.True, "refus tracé");
        });
    }

    [Test]
    public async Task BlockedRole_WhenChangedOrGivenOnADatacenter_ShouldBeRefused()
    {
        var created = await CreateAsync("lea.roux", "Léa Roux");

        var update = await _Admin.PutAsJsonAsync($"/api/rights/roles/{Profiles.Bloque}",
            new RoleUpsertRequest { Name = "Bloqué", Description = "", Functions = [Capabilities.Infrastructure] });
        var delete = await _Admin.DeleteAsync($"/api/rights/roles/{Profiles.Bloque}");
        var onDatacenter = await _Admin.PostAsJsonAsync("/api/rights/assignments",
            Request(PrincipalType.User, created.User.Id, Profiles.Bloque) with { ScopeType = ScopeType.Datacenter, ScopeId = "dc1" });
        var roles = await GetAsync<IReadOnlyList<RoleDto>>(_Admin, "/api/rights/roles");

        Assert.Multiple(() =>
        {
            Assert.That(update.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(delete.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(onDatacenter.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(roles.Single(r => r.Id == Profiles.Bloque) is { Locked: true, BuiltIn: true, Functions.Count: 0 }, Is.True);
        });
    }

    // ------------------------------------------------------------------------------------------- Outils

    /// <summary>Account of the Permissions page with Infra admin, temporary password already changed.</summary>
    private async Task<(UserDto User, HttpClient Client)> AdminAsync(string login, string name)
    {
        var created = await CreateAsync(login, name);
        await RightsSeed.GrantAsync(_Factory.Services, PrincipalType.User, created.User.Id, Profiles.AdminInfra);
        return (created.User, await ActivateAsync(created));
    }

    private async Task<TemporaryPasswordDto> CreateAsync(string login, string name) =>
        await SendAsync<TemporaryPasswordDto>(_Admin, HttpMethod.Post, "/api/rights/users", new UserUpsertRequest { Login = login, DisplayName = name });

    private static AssignmentRequest Request(PrincipalType type, string id, string profile) =>
        new() { PrincipalType = type, PrincipalId = id, Profile = profile, ScopeType = ScopeType.All };

    private Task<HttpResponseMessage> GrantAsync(PrincipalType type, string id, string profile) =>
        _Admin.PostAsJsonAsync("/api/rights/assignments", Request(type, id, profile));

    private async Task<HttpClient> ActivateAsync(TemporaryPasswordDto created)
    {
        var client = Client("user:" + created.User.Id, created.User.Login, []);
        await SendAsync<bool>(client, HttpMethod.Post, "/api/me/password", new PasswordChangeRequest { CurrentPassword = created.Password, NewPassword = NewPassword });
        return client;
    }

    private HttpClient Client(string subject, string name, string[] roles)
    {
        var client = _Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(subject, name, roles));
        _Clients.Add(client);
        return client;
    }

    /// <summary>Same token as LocalApiTokenProvider on the interface side.</summary>
    private static string Token(string subject, string name, string[] roles)
    {
        var now = DateTime.UtcNow;
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = LocalAuth.Issuer,
            Audience = LocalAuth.Audience,
            Claims = new Dictionary<string, object> { ["sub"] = subject, ["preferred_username"] = name, ["roles"] = roles },
            NotBefore = now,
            IssuedAt = now,
            Expires = now + LocalAuth.TokenLifetime,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(_Key), SecurityAlgorithms.HmacSha256)
        });
    }

    private static Task<T> GetAsync<T>(HttpClient client, string url) => client.GetDataAsync<T>(url);

    private static async Task<T> SendAsync<T>(HttpClient client, HttpMethod method, string url, object payload)
    {
        using var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(payload) };
        var response = await client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }
}
