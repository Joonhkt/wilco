using System.Net;
using System.Net.Http.Json;
using Entities.Constants;
using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Integration;

/// <summary>Permissions page: accounts, groups, assignments, read-only "view as", sign-in of local accounts.</summary>
[TestFixture]
public sealed class RightsIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Admin = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        _Admin = _Factory.CreateClient();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Admin.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Grant_WhenSupportOnClientAndLabo_ShouldShowClientsAndLaboSpacesOnly()
    {
        var user = await CreateUserAsync("sophie.laurent", "Sophie Laurent");
        await GrantAsync(PrincipalType.User, user.Id, Profiles.SupportClient, ScopeType.Client, "tlf", "Transports Lefort");
        await GrantAsync(PrincipalType.User, user.Id, Profiles.SupportClient, ScopeType.Labo);

        var access = await GetAsync<EffectiveAccessDto>($"/api/rights/access/user:{user.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(access.DisplayName, Is.EqualTo("Sophie Laurent"));
            Assert.That(access.Spaces, Is.EqualTo(new[] { Spaces.Labo, Spaces.Clients }));
            // One authorization role per granted function; those of the Lab and of the clients keep their original name.
            Assert.That(access.Roles, Is.SupersetOf(new[] { UserRoles.WilcoLabo, UserRoles.WilcoClients }));
            Assert.That(access.Roles, Does.Not.Contain(UserRoles.DevOps).And.Not.Contain(UserRoles.Of(Capabilities.Infrastructure)));
            Assert.That(access.Grants.Where(g => g.Capability == Capabilities.ClientsOperate).Select(g => g.ScopeLabel),
                Is.EqualTo(new[] { "Transports Lefort" }));
        });
    }

    [Test]
    public async Task Grant_WhenGivenToGroup_ShouldApplyToItsMembers()
    {
        var user = await CreateUserAsync("karim.benali", "Karim Benali");
        var group = await SendAsync<GroupDto>(HttpMethod.Post, "/api/rights/groups", new GroupUpsertRequest { Name = "Support" });
        await SendAsync<GroupDto>(HttpMethod.Put, $"/api/rights/groups/{group.Id}/members", new GroupMembersRequest { UserIds = [user.Id] });
        await GrantAsync(PrincipalType.Group, group.Id, Profiles.SupportClient);

        var access = await GetAsync<EffectiveAccessDto>($"/api/rights/access/user:{user.Id}");
        var groupAccess = await GetAsync<EffectiveAccessDto>($"/api/rights/access/group:{group.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(access.Profiles, Is.EqualTo(new[] { Profiles.SupportClient }));
            Assert.That(access.Spaces, Does.Contain(Spaces.Clients));
            Assert.That(groupAccess.DisplayName, Is.EqualTo("Support"));
            Assert.That(access.GroupIds, Is.EqualTo(new[] { group.Id }));
        });
    }

    [Test]
    public async Task SetGroupMembers_WhenSavedFromAnOldPage_ShouldNotGiveBackTheRightsOfARemovedMember()
    {
        var removed = await CreateUserAsync("ancien.membre", "Ancien Membre");
        var added = await CreateUserAsync("nouveau.membre", "Nouveau Membre");
        var group = await SendAsync<GroupDto>(HttpMethod.Post, "/api/rights/groups", new GroupUpsertRequest { Name = "Page ancienne" });
        var url = $"/api/rights/groups/{group.Id}/members";
        await SendAsync<GroupDto>(HttpMethod.Put, url, new GroupMembersRequest { UserIds = [removed.Id] });
        await GrantAsync(PrincipalType.Group, group.Id, Profiles.SupportClient);
        await SendAsync<GroupDto>(HttpMethod.Put, url, new GroupMembersRequest { UserIds = [] });

        // The page still shows the removed member: the person only adds somebody.
        await SendAsync<GroupDto>(HttpMethod.Put, url, new GroupMembersRequest { UserIds = [removed.Id, added.Id], SeenUserIds = [removed.Id] });
        var before = await GetAsync<EffectiveAccessDto>($"/api/rights/access/user:{removed.Id}");
        var now = await GetAsync<EffectiveAccessDto>($"/api/rights/access/user:{added.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(before.GroupIds, Does.Not.Contain(group.Id));
            Assert.That(before.Profiles, Is.Empty);
            Assert.That(now.GroupIds, Does.Contain(group.Id));
        });
    }

    // A new right goes on "all" or an object group; direct datacenter, pool or VM refused.
    [Test]
    public async Task Grant_WhenTheScopeIsAnOldDirectOne_ShouldAnswerValidationErrorAndKeepTheExistingOnes()
    {
        var user = await CreateUserAsync("marc.dupuis", "Marc Dupuis");
        var statuses = new List<(ScopeType, HttpStatusCode, string?)>();
        foreach (var (profile, scope, id) in new[]
                 {
                     (Profiles.AdminInfra, ScopeType.Pool, "dc/acme"), (Profiles.LectureInfra, ScopeType.Datacenter, "dc"), (Profiles.OperateurInfra, ScopeType.Pool, "dc/acme"),
                     (Profiles.LectureInfra, ScopeType.Vm, "dc/101")
                 })
        {
            var response = await _Admin.PostAsJsonAsync("/api/rights/assignments", new AssignmentRequest
            {
                PrincipalType = PrincipalType.User, PrincipalId = user.Id, Profile = profile, ScopeType = scope, ScopeId = id
            });
            statuses.Add((scope, response.StatusCode, (await response.Content.ReadFromJsonAsync<ApiResponse<AssignmentDto>>(ApiFactory.Json))?.Error?.Message));
        }

        await _Factory.SeedLegacyAssignmentAsync(new AssignmentRequest
        {
            PrincipalType = PrincipalType.User, PrincipalId = user.Id, Profile = Profiles.LectureInfra, ScopeType = ScopeType.Datacenter, ScopeId = "dc"
        });
        var access = await GetAsync<EffectiveAccessDto>($"/api/rights/access/user:{user.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(statuses.Select(s => s.Item2), Has.All.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(statuses.Skip(1).Select(s => s.Item3), Has.All.Contains("groupe d'objets"), "message clair");
            Assert.That(access.Grants.Any(g => g.ScopeType == ScopeType.Datacenter && g.ScopeId == "dc"), Is.True, "droit d'avant : valable");
        });
    }

    [Test]
    public async Task ViewAs_WhenAdminSeesDeveloper_ShouldBeReadOnlyWithDeveloperRights()
    {
        var user = await CreateUserAsync("julie.martin", "Julie Martin");
        await GrantAsync(PrincipalType.User, user.Id, Profiles.Developpeur, ScopeType.Labo);

        using var asJulie = new HttpRequestMessage(HttpMethod.Get, "/api/me/access");
        asJulie.Headers.Add("X-Wilco-View-As", "user:" + user.Id);
        var seen = await (await _Admin.SendAsync(asJulie)).Content.ReadFromJsonAsync<ApiResponse<EffectiveAccessDto>>(ApiFactory.Json);

        // With Julie's rights, the Permissions page (admin) is refused, and so is any write.
        using var rights = new HttpRequestMessage(HttpMethod.Get, "/api/rights/users");
        rights.Headers.Add("X-Wilco-View-As", "user:" + user.Id);
        var rightsResponse = await _Admin.SendAsync(rights);
        using var write = new HttpRequestMessage(HttpMethod.Post, "/api/rights/groups") { Content = JsonContent.Create(new GroupUpsertRequest { Name = "Interdit" }) };
        write.Headers.Add("X-Wilco-View-As", "user:" + user.Id);
        var writeResponse = await _Admin.SendAsync(write);

        Assert.Multiple(() =>
        {
            Assert.That(seen!.Data!.ViewAs, Is.True);
            Assert.That(seen.Data.Spaces, Is.EqualTo(new[] { Spaces.Labo }));
            Assert.That(rightsResponse.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(writeResponse.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    [Test]
    public async Task ViewAs_WhenOnlyTheHeaderIsSent_ShouldAuditTheFirstReadOnceAndGroupTheNext()
    {
        var user = await CreateUserAsync("paul.audit", "Paul Audit");
        await GrantAsync(PrincipalType.User, user.Id, Profiles.Developpeur, ScopeType.Labo);
        var target = "user:" + user.Id;

        for (var i = 0; i < 3; i++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/me/access");
            request.Headers.Add("X-Wilco-View-As", target);
            Assert.That((await _Admin.SendAsync(request)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }

        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<AuditDbContext>>().CreateDbContextAsync();
        var audited = await db.AuditLog.AsNoTracking().CountAsync(a => a.Action == AuditActions.ViewAsStart && a.EntityId == target);
        Assert.That(audited, Is.EqualTo(1), "lecture « voir comme » par le seul en-tête : tracée une fois, les suivantes regroupées");
    }

    [Test]
    public async Task ViewAs_WhenCallerIsNotAdmin_ShouldBeRefused()
    {
        await using var factory = new ApiFactory(roles: "Support");
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/me/access");
        request.Headers.Add("X-Wilco-View-As", "user:quelquun");

        var response = await client.SendAsync(request);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }

    // Double click on "Give" = two requests at once; a single right, the other refused with a clear message.
    [Test]
    public async Task Grant_WhenTheSameRightIsSentSeveralTimesAtOnce_ShouldKeepOneAndRefuseTheOthers()
    {
        var user = await CreateUserAsync("double.clic", "Double Clic");
        var request = new AssignmentRequest { PrincipalType = PrincipalType.User, PrincipalId = user.Id, Profile = Profiles.SupportClient, ScopeType = ScopeType.All };

        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => _Admin.PostAsJsonAsync("/api/rights/assignments", request)));
        var refused = responses.Where(r => r.StatusCode == HttpStatusCode.Conflict).ToList();
        var message = refused.Count == 0 ? null : (await refused[0].Content.ReadFromJsonAsync<ApiResponse<AssignmentDto>>(ApiFactory.Json))?.Error?.Message;
        var assignments = await GetAsync<IReadOnlyList<AssignmentDto>>("/api/rights/assignments");

        Assert.Multiple(() =>
        {
            Assert.That(responses.Count(r => r.StatusCode == HttpStatusCode.OK), Is.EqualTo(1));
            Assert.That(refused, Has.Count.EqualTo(3));
            Assert.That(message, Does.Contain("déjà donné"));
            Assert.That(assignments.Count(a => a.PrincipalId == user.Id), Is.EqualTo(1));
        });
    }

    [Test]
    public async Task DeleteUser_WhenUserHasAssignments_ShouldRemoveThemToo()
    {
        var user = await CreateUserAsync("temp.user", "Compte Temporaire");
        await GrantAsync(PrincipalType.User, user.Id, Profiles.SupportClient);

        var delete = await _Admin.DeleteAsync($"/api/rights/users/{user.Id}");
        var assignments = await GetAsync<IReadOnlyList<AssignmentDto>>("/api/rights/assignments");

        Assert.Multiple(() =>
        {
            Assert.That(delete.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(assignments.Any(a => a.PrincipalId == user.Id), Is.False);
        });
    }

    [Test]
    public async Task VerifyLocalLogin_WhenCalledByWebService_ShouldCheckPasswordAndEnabledFlag()
    {
        var created = await SendAsync<TemporaryPasswordDto>(HttpMethod.Post, "/api/rights/users",
            new UserUpsertRequest { Login = "login.test", DisplayName = "Compte de connexion" });
        await using var web = new ApiFactory(roles: UserRoles.WilcoWeb, settings: new Dictionary<string, string>
        {
            ["ConnectionStrings:Wilco"] = _Factory.ConnectionString
        });
        using var client = web.CreateClient();

        var ok = await client.PostAsJsonAsync("/api/auth/local/verify", new LocalLoginRequest { Login = "login.test", Password = created.Password });
        var wrong = await client.PostAsJsonAsync("/api/auth/local/verify", new LocalLoginRequest { Login = "login.test", Password = "mauvais-2026" });
        var asAdmin = await _Admin.PostAsJsonAsync("/api/auth/local/verify", new LocalLoginRequest { Login = "login.test", Password = created.Password });
        var body = await ok.Content.ReadFromJsonAsync<ApiResponse<LocalLoginResult>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(ok.StatusCode, Is.EqualTo(HttpStatusCode.OK), "le mot de passe provisoire ouvre la connexion");
            Assert.That(body!.Data!.UserId, Is.EqualTo(created.User.Id));
            Assert.That(wrong.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(asAdmin.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "seule l'interface vérifie un mot de passe");
        });
    }

    [Test]
    public async Task VerifyLocalLogin_WhenTheLoginCarriesAnInvisibleCharacterOrAnotherCase_ShouldFindTheSameAccount()
    {
        var created = await SendAsync<TemporaryPasswordDto>(HttpMethod.Post, "/api/rights/users",
            new UserUpsertRequest { Login = "invisible.test", DisplayName = "Compte invisible" });
        await using var web = new ApiFactory(roles: UserRoles.WilcoWeb, settings: new Dictionary<string, string>
        {
            ["ConnectionStrings:Wilco"] = _Factory.ConnectionString
        });
        using var client = web.CreateClient();

        var hidden = await client.PostAsJsonAsync("/api/auth/local/verify", new LocalLoginRequest { Login = "invisible\u200B.te\u00ADst", Password = created.Password });
        var upper = await client.PostAsJsonAsync("/api/auth/local/verify", new LocalLoginRequest { Login = "Invisible.Test", Password = created.Password });
        var body = await hidden.Content.ReadFromJsonAsync<ApiResponse<LocalLoginResult>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(hidden.StatusCode, Is.EqualTo(HttpStatusCode.OK), "même compte, donc même compteur");
            Assert.That(body!.Data!.Login, Is.EqualTo("invisible.test"));
            Assert.That(upper.StatusCode, Is.EqualTo(HttpStatusCode.OK), "connexion insensible à la casse");
        });
    }

    private async Task<UserDto> CreateUserAsync(string login, string name) =>
        (await SendAsync<TemporaryPasswordDto>(HttpMethod.Post, "/api/rights/users", new UserUpsertRequest { Login = login, DisplayName = name })).User;

    private async Task GrantAsync(PrincipalType type, string id, string profile, ScopeType scope = ScopeType.All, string? scopeId = null,
        string? label = null) =>
        await _Factory.GrantAsync(_Admin, new AssignmentRequest
        {
            PrincipalType = type, PrincipalId = id, Profile = profile, ScopeType = scope, ScopeId = scopeId, ScopeLabel = label
        });

    private Task<T> GetAsync<T>(string url) => _Admin.GetDataAsync<T>(url);

    private async Task<T> SendAsync<T>(HttpMethod method, string url, object payload)
    {
        using var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(payload) };
        var response = await _Admin.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }
}
