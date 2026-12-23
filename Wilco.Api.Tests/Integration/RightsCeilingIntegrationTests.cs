using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Ceiling of "Permissions and accounts": a rights manager only gives, removes or changes what they have. Separate database: a single
///     manager (admin in the sense of confirmation by another admin), the other accounts do not manage rights.
/// </summary>
[TestFixture]
public sealed class RightsCeilingIntegrationTests
{
    private const string NewPassword = "Bleu-Horizon-2026";
    private static readonly byte[] _Key = RandomNumberGenerator.GetBytes(48);
    private static readonly string _CeilingPrefix = Messages.Rights_Error_CeilingGive.Split('{')[0];
    private static readonly string _ChangePrefix = Messages.Rights_Error_CeilingChange.Split('{')[0];
    private readonly List<HttpClient> _Clients = [];
    private ApiFactory _Factory = null!;
    private HttpClient _Admin = null!;
    private LocalUser _Manager = null!;
    private string _ManagerRole = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Authentication:Mode"] = "Local",
            ["Authentication:LocalSigningKey"] = Convert.ToBase64String(_Key),
            ["Authentication:ReservedLogins"] = "admin"
        });
        await _Factory.InitializeFakePveAsync();
        _Admin = _Factory.CreateClient();
        _Admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token("local:admin", "admin", [UserRoles.DevOps]));
        await SendAsync<DatacenterDto>(_Admin, HttpMethod.Post, "/api/datacenters", ApiFactory.FakeDatacenter("DC A", DatacenterProtection.Test));
        // Account that only has "Permissions and accounts" (on everything), through a role of its own.
        _ManagerRole = (await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles",
            new RoleUpsertRequest { Name = "Gestion des droits seule", Functions = [Capabilities.RightsManage] })).Id;
        _Manager = await ActivateAsync("plafond.gestion", "Gestionnaire");
        await GrantAsync(PrincipalType.User, _Manager.Id, _ManagerRole);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Admin.Dispose();
        _Clients.ForEach(c => c.Dispose());
        await _Factory.DisposeAsync();
    }

    private static async Task<(HttpStatusCode Status, string? Message)> RefusalAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<object>>(ApiFactory.Json);
        return (response.StatusCode, body?.Error?.Message);
    }

    [Test]
    public async Task Grant_WhenRightsManagerGivesARoleHeDoesNotHold_ShouldBeForbidden()
    {
        var manager = _Manager;
        var other = await ActivateAsync("plafond.a2", "Autre A");

        var self = await RefusalAsync(await manager.Client.PostAsJsonAsync("/api/rights/assignments",
            new AssignmentRequest { PrincipalType = PrincipalType.User, PrincipalId = manager.Id, Profile = Profiles.AdminInfra }));
        var dev = await RefusalAsync(await manager.Client.PostAsJsonAsync("/api/rights/assignments",
            new AssignmentRequest { PrincipalType = PrincipalType.User, PrincipalId = other.Id, Profile = Profiles.Developpeur }));
        var held = await manager.Client.PostAsJsonAsync("/api/rights/assignments",
            new AssignmentRequest { PrincipalType = PrincipalType.User, PrincipalId = other.Id, Profile = _ManagerRole });

        Assert.Multiple(() =>
        {
            Assert.That(self.Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(self.Message, Does.StartWith(_CeilingPrefix));
            Assert.That(dev.Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(held.StatusCode, Is.Not.EqualTo(HttpStatusCode.Forbidden), "a role he holds passes the ceiling (another admin may still confirm)");
        });
    }

    [Test]
    public async Task Grant_WhenRightsManagerGivesToAGroupOrOnAnObjectGroup_ShouldBeForbidden()
    {
        var manager = _Manager;
        var group = await SendAsync<GroupDto>(manager.Client, HttpMethod.Post, "/api/rights/groups", new GroupUpsertRequest { Name = "Plafond groupe B" });
        var objects = await SendAsync<IReadOnlyList<ObjectGroupDto>>(_Admin, HttpMethod.Get, "/api/rights/objects/groups", null);

        var toGroup = await RefusalAsync(await manager.Client.PostAsJsonAsync("/api/rights/assignments",
            new AssignmentRequest { PrincipalType = PrincipalType.Group, PrincipalId = group.Id, Profile = Profiles.AdminInfra }));
        var onObjects = await RefusalAsync(await manager.Client.PostAsJsonAsync("/api/rights/assignments",
            new AssignmentRequest { PrincipalType = PrincipalType.User, PrincipalId = manager.Id, Profile = Profiles.Developpeur, ScopeType = ScopeType.Group, ScopeId = objects[0].Id }));

        Assert.Multiple(() =>
        {
            Assert.That(toGroup.Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(onObjects.Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(onObjects.Message, Does.StartWith(_CeilingPrefix));
        });
    }

    [Test]
    public async Task Roles_WhenRightsManagerCreatesOrEditsWithFunctionsHeLacks_ShouldBeForbidden()
    {
        var manager = _Manager;

        var created = await RefusalAsync(await manager.Client.PostAsJsonAsync("/api/rights/roles",
            new RoleUpsertRequest { Name = "Plafond escalade", Functions = [Capabilities.Arming, Capabilities.Administration] }));
        var allowed = await manager.Client.PostAsJsonAsync("/api/rights/roles", new RoleUpsertRequest { Name = "Plafond permis", Functions = [Capabilities.RightsManage] });
        var renamed = await RefusalAsync(await manager.Client.PutAsJsonAsync($"/api/rights/roles/{Profiles.Developpeur}",
            new RoleUpsertRequest { Name = FunctionCatalog.BuiltIn(Profiles.Developpeur)!.Name, Description = "Plafond", Functions = [Capabilities.RightsManage] }));

        Assert.Multiple(() =>
        {
            Assert.That(created.Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(created.Message, Does.Contain(FunctionCatalog.Find(Capabilities.Arming)!.Label));
            Assert.That(allowed.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(renamed.Status, Is.EqualTo(HttpStatusCode.Forbidden), "a role that holds functions he lacks is not his to change");
        });
    }

    [Test]
    public async Task Change_WhenRightsManagerStripsAnAdmin_ShouldBeForbidden()
    {
        var manager = _Manager;
        var admin = await ActivateAsync("plafond.dev", "Développeur D");
        var adminRight = await GrantAsync(PrincipalType.User, admin.Id, Profiles.Developpeur);
        var group = await SendAsync<GroupDto>(_Admin, HttpMethod.Post, "/api/rights/groups", new GroupUpsertRequest { Name = "Plafond groupe D" });
        await GrantAsync(PrincipalType.Group, group.Id, Profiles.Developpeur);

        var revoke = await RefusalAsync(await manager.Client.DeleteAsync($"/api/rights/assignments/{adminRight.Id}"));
        var block = await RefusalAsync(await manager.Client.PostAsJsonAsync("/api/rights/assignments",
            new AssignmentRequest { PrincipalType = PrincipalType.User, PrincipalId = admin.Id, Profile = Profiles.Bloque }));
        var reset = await RefusalAsync(await manager.Client.PostAsync($"/api/rights/users/{admin.Id}/password-reset", null));
        var join = await RefusalAsync(await manager.Client.PutAsJsonAsync($"/api/rights/groups/{group.Id}/members", new GroupMembersRequest { UserIds = [manager.Id] }));
        var link = await RefusalAsync(await manager.Client.PutAsJsonAsync($"/api/rights/groups/{group.Id}",
            new GroupUpsertRequest { Name = "Plafond groupe D", EntraGroupId = "00000000-0000-0000-0000-00000000000d" }));

        Assert.Multiple(() =>
        {
            Assert.That(revoke.Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(revoke.Message, Does.StartWith(_ChangePrefix));
            Assert.That(block.Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(reset.Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(join.Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(link.Status, Is.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    [Test]
    public async Task Grant_WhenFullAdmin_ShouldKeepFullPower()
    {
        var other = await ActivateAsync("plafond.e", "Autre E");

        var response = await _Admin.PostAsJsonAsync("/api/rights/assignments",
            new AssignmentRequest { PrincipalType = PrincipalType.User, PrincipalId = other.Id, Profile = Profiles.Developpeur });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    [Test]
    public async Task TokenScope_WhenRightsManagerChangesTheKeyOfSomeoneWithMoreRights_ShouldBeForbidden()
    {
        var other = await ActivateAsync("plafond.f", "Autre F");
        await GrantAsync(PrincipalType.User, other.Id, Profiles.Developpeur);
        var key = await SendAsync<ApiTokenCreatedDto>(other.Client, HttpMethod.Post, "/api/me/tokens", new ApiTokenCreateRequest { Name = "cle-f", Days = 1, Scope = "*:r" });

        var widened = await _Manager.Client.PutAsJsonAsync($"/api/admin/tokens/{key.Info.Id}/scope", new ApiTokenScopeRequest { Scope = "*:w" }, ApiFactory.Json);
        var byAdmin = await _Admin.PutAsJsonAsync($"/api/admin/tokens/{key.Info.Id}/scope", new ApiTokenScopeRequest { Scope = "*:w" }, ApiFactory.Json);

        var (status, message) = await RefusalAsync(widened);
        Assert.Multiple(() =>
        {
            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(message, Does.StartWith(_ChangePrefix));
            Assert.That(byAdmin.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    [Test]
    public async Task ObjectGroup_WhenRightsManagerAddsAnObjectToAGroupHeldByARoleHeDoesNotHold_ShouldBeForbidden()
    {
        // Adding an object to a group held by "Développeur" is giving "Développeur" on that object.
        var dc = await SendAsync<DatacenterDto>(_Admin, HttpMethod.Post, "/api/datacenters", ApiFactory.FakeDatacenter("DC Plafond", DatacenterProtection.Test));
        var group = await SendAsync<ObjectGroupDto>(_Admin, HttpMethod.Post, "/api/rights/objects/groups", new ObjectGroupUpsertRequest { Name = "Plafond vide" });
        var holder = await ActivateAsync("plafond.og", "Titulaire");
        await _Factory.GrantAsync(_Admin, new AssignmentRequest
        {
            PrincipalType = PrincipalType.User, PrincipalId = holder.Id, Profile = Profiles.Developpeur, ScopeType = ScopeType.Group, ScopeId = group.Id, ScopeLabel = group.Name
        });
        var grown = new ObjectGroupUpsertRequest { Name = group.Name, Members = [new ObjectGroupMemberDto { Type = ObjectMemberType.Datacenter, Id = dc.Id, Label = dc.Name }] };

        var (status, message) = await RefusalAsync(await _Manager.Client.PutAsJsonAsync($"/api/rights/objects/groups/{group.Id}", grown, ApiFactory.Json));
        var byAdmin = await _Admin.PutAsJsonAsync($"/api/rights/objects/groups/{group.Id}", grown, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(message, Does.StartWith(_CeilingPrefix));
            Assert.That(byAdmin.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    [Test]
    public async Task Confirm_WhenRightsManagerConfirmsTheRemovalOfAnAdminRequestedByAnother_ShouldBeForbidden()
    {
        // Removal of an admin role requested by an admin (pending request, as the action leaves it): confirming it is doing the action
        // that the ceiling denies them.
        var target = await ActivateAsync("plafond.rev", "Développeur R");
        var right = await GrantAsync(PrincipalType.User, target.Id, Profiles.Developpeur);
        var requestId = Guid.NewGuid().ToString("N");
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
        {
            db.AdminRevocations.Add(new AdminRevocationRow
            {
                Id = requestId, AssignmentId = right.Id, Gesture = AdminGesture.RoleRevoke, PrincipalType = PrincipalType.User, PrincipalId = target.Id,
                PrincipalName = "Développeur R", Profile = Profiles.Developpeur, ScopeType = ScopeType.All, RequestedById = "local:admin", RequestedByName = "admin",
                RequestedAt = DateTimeOffset.UtcNow, ExpiresAt = DateTimeOffset.UtcNow.AddHours(1), Status = AdminRevocationStatus.Pending
            });
            await db.SaveChangesAsync();
        }

        var (status, message) = await RefusalAsync(await _Manager.Client.PostAsJsonAsync($"/api/rights/admin-revocations/{requestId}/confirm", new { }));
        var pending = await SendAsync<IReadOnlyList<AdminRevocationDto>>(_Admin, HttpMethod.Get, "/api/rights/admin-revocations", null);
        var kept = await SendAsync<IReadOnlyList<AssignmentDto>>(_Admin, HttpMethod.Get, "/api/rights/assignments", null);

        Assert.Multiple(() =>
        {
            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(message, Does.StartWith(_ChangePrefix));
            Assert.That(pending.Any(r => r.Id == requestId && r.Status == AdminRevocationStatus.Pending), Is.True, "demande toujours en attente");
            Assert.That(kept.Any(a => a.Id == right.Id), Is.True, "rôle d'admin gardé");
        });
    }

    [Test]
    public async Task Block_WhenRightsManagerLiftsTheBlockOfSomeoneWithMoreRights_ShouldBeForbidden()
    {
        // Blocked takes away everything: removing it gives the person back rights they do not have (Developer).
        var target = await ActivateAsync("plafond.bloc", "Développeur bloqué");
        await GrantAsync(PrincipalType.User, target.Id, Profiles.Developpeur);
        var block = await GrantAsync(PrincipalType.User, target.Id, Profiles.Bloque);

        var (status, message) = await RefusalAsync(await _Manager.Client.DeleteAsync($"/api/rights/assignments/{block.Id}"));
        var kept = await SendAsync<IReadOnlyList<AssignmentDto>>(_Admin, HttpMethod.Get, "/api/rights/assignments", null);

        Assert.Multiple(() =>
        {
            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(message, Does.StartWith(_ChangePrefix));
            Assert.That(kept.Any(a => a.Id == block.Id), Is.True, "Bloqué gardé");
        });
    }

    [Test]
    public async Task Block_WhenRightsManagerBlocksOrUnblocksAGroupWithoutRolesWhoseMemberHasMoreRights_ShouldBeForbidden()
    {
        // Blocked on a group takes away everything from each of its members, even if the group gives no role.
        var member = await ActivateAsync("plafond.membre", "Membre développeur");
        await GrantAsync(PrincipalType.User, member.Id, Profiles.Developpeur);
        var empty = await SendAsync<GroupDto>(_Admin, HttpMethod.Post, "/api/rights/groups", new GroupUpsertRequest { Name = "Plafond sans rôle" });
        await SendAsync<GroupDto>(_Admin, HttpMethod.Put, $"/api/rights/groups/{empty.Id}/members", new GroupMembersRequest { UserIds = [member.Id] });
        var blocked = await SendAsync<GroupDto>(_Admin, HttpMethod.Post, "/api/rights/groups", new GroupUpsertRequest { Name = "Plafond bloqué" });
        await SendAsync<GroupDto>(_Admin, HttpMethod.Put, $"/api/rights/groups/{blocked.Id}/members", new GroupMembersRequest { UserIds = [member.Id] });
        var block = await GrantAsync(PrincipalType.Group, blocked.Id, Profiles.Bloque);

        var grant = await RefusalAsync(await _Manager.Client.PostAsJsonAsync("/api/rights/assignments",
            new AssignmentRequest { PrincipalType = PrincipalType.Group, PrincipalId = empty.Id, Profile = Profiles.Bloque }));
        var revoke = await RefusalAsync(await _Manager.Client.DeleteAsync($"/api/rights/assignments/{block.Id}"));

        Assert.Multiple(() =>
        {
            Assert.That(grant.Status, Is.EqualTo(HttpStatusCode.Forbidden), "bloquer le groupe");
            Assert.That(grant.Message, Does.StartWith(_CeilingPrefix));
            Assert.That(revoke.Status, Is.EqualTo(HttpStatusCode.Forbidden), "débloquer le groupe");
            Assert.That(revoke.Message, Does.StartWith(_ChangePrefix));
        });
    }

    [Test]
    public async Task ObjectGroup_WhenRightsManagerDeletesAChildOfAGroupHeldByARoleHeDoesNotHold_ShouldBeForbidden()
    {
        // Deleting a subgroup is removing from each of its objects the role held on its parent.
        var dc = await SendAsync<DatacenterDto>(_Admin, HttpMethod.Post, "/api/datacenters", ApiFactory.FakeDatacenter("DC Plafond enfant", DatacenterProtection.Test));
        var child = await SendAsync<ObjectGroupDto>(_Admin, HttpMethod.Post, "/api/rights/objects/groups", new ObjectGroupUpsertRequest
        {
            Name = "Plafond enfant", Members = [new ObjectGroupMemberDto { Type = ObjectMemberType.Datacenter, Id = dc.Id, Label = dc.Name }]
        });
        var parent = await SendAsync<ObjectGroupDto>(_Admin, HttpMethod.Post, "/api/rights/objects/groups", new ObjectGroupUpsertRequest
        {
            Name = "Plafond parent", Members = [new ObjectGroupMemberDto { Type = ObjectMemberType.Group, Id = child.Id, Label = child.Name }]
        });
        var holder = await ActivateAsync("plafond.parent", "Titulaire parent");
        await _Factory.GrantAsync(_Admin, new AssignmentRequest
        {
            PrincipalType = PrincipalType.User, PrincipalId = holder.Id, Profile = Profiles.Developpeur, ScopeType = ScopeType.Group, ScopeId = parent.Id, ScopeLabel = parent.Name
        });

        var (status, message) = await RefusalAsync(await _Manager.Client.DeleteAsync($"/api/rights/objects/groups/{child.Id}"));
        var byAdmin = await _Admin.DeleteAsync($"/api/rights/objects/groups/{child.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(message, Does.StartWith(_CeilingPrefix));
            Assert.That(byAdmin.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    private sealed record LocalUser(string Id, HttpClient Client);

    /// <summary>Account from the Permissions page, temporary password already replaced: its rights are active.</summary>
    private async Task<LocalUser> ActivateAsync(string login, string name)
    {
        var created = await SendAsync<TemporaryPasswordDto>(_Admin, HttpMethod.Post, "/api/rights/users", new UserUpsertRequest { Login = login, DisplayName = name });
        var client = _Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token("user:" + created.User.Id, login, []));
        _Clients.Add(client);
        await SendAsync<bool>(client, HttpMethod.Post, "/api/me/password", new PasswordChangeRequest { CurrentPassword = created.Password, NewPassword = NewPassword });
        return new LocalUser(created.User.Id, client);
    }

    private async Task<AssignmentDto> GrantAsync(PrincipalType type, string id, string role) =>
        await _Factory.GrantAsync(_Admin, new AssignmentRequest { PrincipalType = type, PrincipalId = id, Profile = role });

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

    private static async Task<T> SendAsync<T>(HttpClient client, HttpMethod method, string url, object? payload)
    {
        using var request = new HttpRequestMessage(method, url);
        if (payload is not null)
            request.Content = JsonContent.Create(payload, payload.GetType(), options: ApiFactory.Json);
        var response = await client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, $"{method} {url} : {(int)response.StatusCode} {body?.Error?.Message}");
        return body!.Data!;
    }
}
