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
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.Api.Services.Connexion;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     A person added to the infra group must be in it: reading the linked Entra groups again gives
///     their rights to a person already seen and added to the group, removes them from a person who left, without signing in again; Graph
///     permission missing: nothing moves and Health says so with "Grant in Entra ID". Graph is a fake: no call to Microsoft.
/// </summary>
[TestFixture]
public sealed class LinkedGroupSyncIntegrationTests
{
    private const string InfraKey = "6c1f0e2a-4b7d-4e19-9a3c-2f5b8d7e1a90";
    private const string AdminKey = "7d2a1f3b-5c8e-4f2a-8b4d-3a6c9e8f2b01";
    private const string DirectoryAdminKey = "cn=wilco-admins,ou=groups,dc=example,dc=local";
    private static readonly AppUser _OtherAdmin = new("user:u-adm2", "adm2@contoso.com", [], null, null);
    private static readonly byte[] _Key = RandomNumberGenerator.GetBytes(48);
    private readonly FakeGraph _Graph = new();
    private readonly FakeDirectory _Directory = new();
    private ApiFactory _Factory = null!;
    private WebApplicationFactory<Program> _Api = null!;
    private string _Provider = "";

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Authentication:Mode"] = "Local", ["Authentication:LocalSigningKey"] = Convert.ToBase64String(_Key)
        });
        await _Factory.InitializeFakePveAsync();
        _Api = _Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IEntraGroupMembers>();
            services.AddSingleton<IEntraGroupMembers>(_Graph);
            services.RemoveAll<IDirectoryClient>();
            services.AddSingleton<IDirectoryClient>(_Directory);
        }));
        using var admin = _Api.CreateClient();
        admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Jwt("local:admin", "admin", [UserRoles.DevOps]));
        var added = await admin.PostAsJsonAsync("/api/signin-methods/providers", new SignInProviderRequest
        {
            Kind = SignInProviderKind.Entra, ButtonName = "Microsoft", Tenant = "contoso.onmicrosoft.com", ClientId = "3f2a8c51-6b0e-4d7a-9e12-0c55a7e391c4",
            Secret = "Secret-De-Test-1"
        });
        Assert.That(added.StatusCode, Is.EqualTo(HttpStatusCode.OK), await added.Content.ReadAsStringAsync());
        _Provider = (await added.Content.ReadFromJsonAsync<ApiResponse<SignInProviderDto>>(ApiFactory.Json))!.Data!.Id;
        // (Fake) directory: sign-in goes through the real path (/api/auth/directory/login), only the LDAP server is simulated.
        var directory = await admin.PutAsJsonAsync("/api/signin-methods/directory", new DirectorySettingsRequest
        {
            Server = "ldap.example.local", BindUser = "cn=admin,dc=example,dc=local", Password = "adminpw", BaseDn = "dc=example,dc=local",
            LoginWith = DirectoryLoginField.Username
        });
        Assert.That(directory.StatusCode, Is.EqualTo(HttpStatusCode.OK), await directory.Content.ReadAsStringAsync());
        // One block for Health (the point common to the application is carried by the first one).
        await ApiFactory.CreateDatacenterAsync(admin);

        await using var db = await Db();
        db.Groups.Add(new GroupRow { Id = "g-infra", Name = "Infra", Description = "", EntraGroupId = InfraKey, Source = _Provider, CreatedAt = DateTimeOffset.UtcNow });
        db.RoleAssignments.Add(new RoleAssignmentRow
        {
            PrincipalType = PrincipalType.Group, PrincipalId = "g-infra", Profile = Profiles.LectureInfra, ScopeType = ScopeType.All, CreatedAt = DateTimeOffset.UtcNow,
            CreatedBy = "test"
        });
        // Access request: a linked group that makes an admin, and another admin (local account) to accept.
        db.Groups.Add(new GroupRow { Id = "g-admins", Name = "Admins", Description = "", EntraGroupId = AdminKey, Source = _Provider, CreatedAt = DateTimeOffset.UtcNow });
        db.RoleAssignments.Add(new RoleAssignmentRow
        {
            PrincipalType = PrincipalType.Group, PrincipalId = "g-admins", Profile = Profiles.AdminInfra, ScopeType = ScopeType.All, CreatedAt = DateTimeOffset.UtcNow,
            CreatedBy = "test"
        });
        db.Groups.Add(new GroupRow
        {
            Id = "g-dir-admins", Name = "wilco-admins", Description = "", EntraGroupId = DirectoryAdminKey, Source = SignInRules.DirectorySource,
            CreatedAt = DateTimeOffset.UtcNow
        });
        db.RoleAssignments.Add(new RoleAssignmentRow
        {
            PrincipalType = PrincipalType.Group, PrincipalId = "g-dir-admins", Profile = Profiles.AdminInfra, ScopeType = ScopeType.All, CreatedAt = DateTimeOffset.UtcNow,
            CreatedBy = "test"
        });
        db.Users.Add(new UserRow { Id = "u-adm2", Login = "adm2", DisplayName = "Adm Deux", Email = "adm2@contoso.com", CreatedAt = DateTimeOffset.UtcNow });
        db.RoleAssignments.Add(new RoleAssignmentRow
        {
            PrincipalType = PrincipalType.User, PrincipalId = "u-adm2", Profile = Profiles.AdminInfra, ScopeType = ScopeType.All, CreatedAt = DateTimeOffset.UtcNow,
            CreatedBy = "test"
        });
        await db.SaveChangesAsync();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        await _Api.DisposeAsync();
        await _Factory.DisposeAsync();
    }

    [SetUp]
    public void SetUp()
    {
        _Graph.Denied = false;
        _Graph.Members.Clear();
        _Graph.Admins.Clear();
    }

    [Test]
    public async Task Sync_WhenAPersonWasAddedToTheLinkedGroupAfterSigningIn_ShouldGiveTheRightsWithoutSignIn()
    {
        await SeedPersonAsync("aaaaaaaa-0000-0000-0000-00000000000b", "lea.roux", []);
        Assert.That((await AccessAsync("aaaaaaaa-0000-0000-0000-00000000000b")).Grants, Is.Empty, "avant : venu sans le groupe");
        _Graph.Members.Add("AAAAAAAA-0000-0000-0000-00000000000B");

        var state = await Sync().SyncAsync(CancellationToken.None);
        var access = await AccessAsync("aaaaaaaa-0000-0000-0000-00000000000b");
        var audit = await AuditAsync();

        Assert.Multiple(() =>
        {
            Assert.That(state.PermissionMissing, Is.False);
            Assert.That(access.Grants, Is.Not.Empty, "droits de Lecture infra par le groupe");
            Assert.That(audit, Does.Contain("lea.roux"), "ajout tracé");
        });
    }

    [Test]
    public async Task Sync_WhenAPersonLeftTheLinkedGroup_ShouldRemoveTheRights()
    {
        await SeedPersonAsync("aaaaaaaa-0000-0000-0000-00000000000c", "parti", [InfraKey]);
        Assert.That((await AccessAsync("aaaaaaaa-0000-0000-0000-00000000000c")).Grants, Is.Not.Empty, "avant : droits du groupe");

        await Sync().SyncAsync(CancellationToken.None);

        Assert.That((await AccessAsync("aaaaaaaa-0000-0000-0000-00000000000c")).Grants, Is.Empty);
    }

    [Test]
    public async Task Schedule_WhenItsAuthorLeftTheLinkedGroupSince_ShouldNoLongerHaveTheRightsOfTheGroup()
    {
        const string id = "aaaaaaaa-0000-0000-0000-0000000000a7";
        await SeedPersonAsync(id, "planif", [InfraKey]);
        // What a schedule keeps of a person who signed in with Entra ID: neither role nor group.
        var kept = new AccessInputs(id, "planif@contoso.com", [], []);
        var access = _Api.Services.GetRequiredService<IAccessResolver>();
        access.Invalidate();
        Assert.That((await access.ResolveScheduledAsync(kept, CancellationToken.None)).Grants, Is.Not.Empty, "avant : droits du groupe");

        await Sync().SyncAsync(CancellationToken.None);

        Assert.That((await access.ResolveScheduledAsync(kept, CancellationToken.None)).Grants, Is.Empty, "à l'heure dite : relu, plus dans le groupe");
    }

    [Test]
    public async Task Sync_WhenTheGraphPermissionIsMissing_ShouldChangeNothingAndWarnTheHealthPage()
    {
        await SeedPersonAsync("aaaaaaaa-0000-0000-0000-00000000000d", "garde", [InfraKey]);
        _Graph.Denied = true;

        var state = await Sync().SyncAsync(CancellationToken.None);
        var findings = new List<(string Check, string? Link)>();
        var datacenter = (await _Api.Services.GetRequiredService<IDatacenterRepository>().GetAllAsync(CancellationToken.None))[0];
        var contribution = _Api.Services.GetServices<IHealthContribution>().OfType<LinkedGroupSyncHealthContribution>().Single();
        await contribution.CheckDatacenterAsync(datacenter, (alert, _, _, _, _, target, _, _) => findings.Add((alert.Check, target)), CancellationToken.None);

        Assert.Multiple(async () =>
        {
            Assert.That(state.PermissionMissing, Is.True);
            Assert.That((await AccessAsync("aaaaaaaa-0000-0000-0000-00000000000d")).Grants, Is.Not.Empty, "jamais un retrait sur un échec");
            Assert.That(findings.Single().Check, Is.EqualTo(LinkedGroupSyncHealthContribution.Check));
            Assert.That(findings.Single().Link, Does.StartWith(SignInRules.GraphConsentPrefix), "le bouton « Accorder dans Entra ID »");
            Assert.That(HealthText.LinkLabel(findings.Single().Link), Is.Not.EqualTo(HealthText.LinkLabel("/autre")));
        });
    }

    [Test]
    public async Task Refresh_WhenAPersonWasAddedToTheGroup_ShouldGiveTheGroupAndListNewcomers()
    {
        await SeedPersonAsync("aaaaaaaa-0000-0000-0000-000000000010", "rafraichi", []);
        _Graph.Members.AddRange(["aaaaaaaa-0000-0000-0000-000000000010", "aaaaaaaa-0000-0000-0000-000000000011"]);
        using var admin = _Api.CreateClient();
        admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Jwt("local:admin", "admin", [UserRoles.DevOps]));

        var response = await admin.PostAsJsonAsync("/api/rights/linked-groups/g-infra/refresh", new { });
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        var refresh = (await response.Content.ReadFromJsonAsync<ApiResponse<LinkedGroupRefreshDto>>(ApiFactory.Json))!.Data!;

        Assert.Multiple(async () =>
        {
            Assert.That(_Graph.Fresh, Is.True, "lu chez Microsoft, pas dans la mémoire courte");
            Assert.That(refresh.Arrived, Is.EqualTo(new[] { "rafraichi" }));
            Assert.That(refresh.NeverSignedIn, Is.EqualTo(new[] { "aaaaaaaa-0000-0000-0000-000000000011" }), "membre jamais venu");
            Assert.That((await AccessAsync("aaaaaaaa-0000-0000-0000-000000000010")).Grants, Is.Not.Empty, "droits du groupe sans reconnexion");
            Assert.That(await CountAsync(AuditActions.LinkedGroupRefresh, "g-infra"), Is.EqualTo(1), "tracé (92·79)");
        });
    }

    [Test]
    public async Task Sync_WhenThePersonWouldBecomeAdminThroughTheGroup_ShouldHoldTheGroupAndAskAnotherAdmin()
    {
        const string person = "aaaaaaaa-0000-0000-0000-00000000000e";
        await SeedPersonAsync(person, "nouvelle.admin", []);
        _Graph.Admins.Add(person);

        await Sync().SyncAsync(CancellationToken.None);
        await Sync().SyncAsync(CancellationToken.None);

        var requests = await RequestsAsync(person);
        // "See members" says what their page says ("Admin infra" group, "No permissions" page): the role waits for the request.
        using var admin = _Api.CreateClient();
        admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Jwt("local:admin", "admin", [UserRoles.DevOps]));
        var member = (await admin.GetDataAsync<LinkedGroupMembersDto>("/api/rights/linked-groups/g-admins/directory-members")).Members.Single();
        Assert.Multiple(async () =>
        {
            Assert.That(member.SignedIn, Is.True);
            Assert.That(member.Roles, Is.Empty, "pas « Admin infra » tant que la demande n'est pas acceptée");
            Assert.That(member.AwaitingRoles, Is.Not.Empty, "le rôle du groupe, sur demande d'accès");
            Assert.That(IsAdmin(await AccessAsync(person)), Is.False, "pas admin en silence");
            Assert.That(requests.Select(r => r.Status), Is.EqualTo(new[] { AdminRevocationStatus.Pending }), "une seule demande, pas une par relecture");
            Assert.That(requests[0].Gesture, Is.EqualTo(AdminGesture.GroupArrival));
            Assert.That(requests[0].RequestedById, Is.EqualTo(person), "demandée par la personne : elle ne peut pas l'accepter");
            Assert.That(await CountAsync(AuditActions.AccessRequest, person), Is.EqualTo(1), "tracé (92·87)");
            Assert.That(await CountAsync(AuditActions.AdminGranted, person), Is.Zero);
        });
    }

    [Test]
    public async Task AccessRequest_WhenAnotherAdminAccepts_ShouldMakeThePersonAdmin()
    {
        const string person = "aaaaaaaa-0000-0000-0000-000000000012";
        var request = await HeldAsync(person);

        var code = await Rights().AccessRequestCodeAsync(request.Id, _OtherAdmin, CancellationToken.None);
        var accepted = await Rights().DecideAdminRevocationAsync(request.Id, true, _OtherAdmin, new ArmRequest { ChallengeId = code.ChallengeId, Code = code.Code }, CancellationToken.None);
        await Sync().SyncAsync(CancellationToken.None);

        Assert.Multiple(async () =>
        {
            Assert.That(accepted.Status, Is.EqualTo(AdminRevocationStatus.Confirmed));
            Assert.That(IsAdmin(await AccessAsync(person)), Is.True);
            Assert.That(await CountAsync(AuditActions.AccessRequestAccept, person), Is.EqualTo(1), "tracé (92·88)");
            Assert.That(await CountAsync(AuditActions.AdminGranted, person), Is.EqualTo(1), "« Nouvel administrateur » une fois, pas à la relecture suivante");
            Assert.That((await RequestsAsync(person)).Count, Is.EqualTo(1), "la relecture suivante ne redemande pas");
        });
    }

    [Test]
    public async Task AccessRequest_WhenAnAdminAcceptsFromTheBell_ShouldMakeThePersonAdminAndLeaveTheBell()
    {
        const string person = "aaaaaaaa-0000-0000-0000-000000000016";
        var request = await HeldAsync(person);
        using var admin = _Api.CreateClient();
        admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Jwt("local:admin", "admin", [UserRoles.DevOps]));

        using var other = Client("user:u-adm2", "adm2", []);
        var line = (await admin.GetDataAsync<BellDto>("/api/bell")).Items.Single(i => i.Key == "admin:" + request.Id);
        var accept = line.Actions.Single(a => a.Kind == BellActionKind.AccessAccept);
        // Granting admin asks for the code to retype: without it, or with a wrong one, nothing changes; refusing never asks for it.
        var without = await admin.PostAsJsonAsync($"/api/rights/admin-revocations/{accept.Target}/confirm", new { });
        var challenge = (await (await admin.PostAsJsonAsync($"/api/rights/admin-revocations/{accept.Target}/code", new { })).Content
            .ReadFromJsonAsync<ApiResponse<ArmingChallengeDto>>(ApiFactory.Json))!.Data!;
        var wrong = await admin.PostAsJsonAsync($"/api/rights/admin-revocations/{accept.Target}/confirm",
            new ArmRequest { ChallengeId = challenge.ChallengeId, Code = challenge.Code == "0000" ? "1111" : "0000" });
        var response = await admin.PostAsJsonAsync($"/api/rights/admin-revocations/{accept.Target}/confirm", new ArmRequest { ChallengeId = challenge.ChallengeId, Code = challenge.Code });

        Assert.Multiple(async () =>
        {
            Assert.That(line.Actions.Select(a => a.Kind), Is.EqualTo(new[] { BellActionKind.AccessAccept, BellActionKind.AccessRefuse }));
            Assert.That(without.IsSuccessStatusCode, Is.False, "pas de code, pas d'admin");
            Assert.That(wrong.IsSuccessStatusCode, Is.False, "faux code");
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
            Assert.That(IsAdmin(await AccessAsync(person)), Is.True);
            Assert.That((await admin.GetDataAsync<BellDto>("/api/bell")).Items.Any(i => i.Key == "admin:" + request.Id), Is.False, "la ligne a disparu de la cloche");
            Assert.That((await BellAsync(other)).Items.Any(i => i.Key == "admin:" + request.Id), Is.False, "et de celle des autres admins");
        });
    }

    [Test]
    public async Task AccessRequest_WhenThePersonAcceptsHerOwnRequest_ShouldRefuse()
    {
        const string person = "aaaaaaaa-0000-0000-0000-000000000013";
        var request = await HeldAsync(person);

        await Assert.ThrowsAsync<Wilco.Api.Exceptions.ApiException>(() =>
            Rights().DecideAdminRevocationAsync(request.Id, true, new AppUser(person, "soi-meme", [], null, null), null, CancellationToken.None));
        Assert.That(IsAdmin(await AccessAsync(person)), Is.False);
        Assert.That(await CountAsync(AuditActions.AccessRequestAccept, person), Is.EqualTo(1), "le refus est tracé");
    }

    [Test]
    public async Task AccessRequest_WhenRefused_ShouldKeepThePersonOutAndNotAskAgain()
    {
        const string person = "aaaaaaaa-0000-0000-0000-000000000014";
        var request = await HeldAsync(person);

        await Rights().DecideAdminRevocationAsync(request.Id, false, _OtherAdmin, null, CancellationToken.None);
        await Sync().SyncAsync(CancellationToken.None);

        Assert.Multiple(async () =>
        {
            Assert.That(IsAdmin(await AccessAsync(person)), Is.False);
            Assert.That((await RequestsAsync(person)).Select(r => r.Status), Is.EqualTo(new[] { AdminRevocationStatus.Refused }), "pas redemandée tant qu'elle reste dans le groupe");
            Assert.That(await CountAsync(AuditActions.AccessRequestRefuse, person), Is.EqualTo(1), "tracé (92·89)");
        });
    }

    /// <summary>
    ///     Only the mail expires, not the request: once the delay has passed, the request still waits in the
    ///     bell; the mail link is refused with a message that points to wilco; a new code, taken in the application, accepts it.
    /// </summary>
    [Test]
    public async Task AccessRequest_WhenTheMailLinkHasExpired_ShouldStayPendingAndBeAcceptedFromTheAppWithAFreshCode()
    {
        const string person = "aaaaaaaa-0000-0000-0000-000000000015";
        var request = await HeldAsync(person);
        const string token = "jeton-de-mail-echu-0015";
        await using (var db = await Db())
        {
            db.AdminRevocationLinks.Add(new AdminRevocationLinkRow { RequestId = request.Id, AdminId = "user:u-adm2", TokenHash = AdminRevocationRules.Hash(token) });
            await db.SaveChangesAsync();
            await db.AdminRevocations.Where(r => r.Id == request.Id).ExecuteUpdateAsync(u => u.SetProperty(r => r.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
        }

        await Sync().SyncAsync(CancellationToken.None);
        using var other = Client("user:u-adm2", "adm2", []);
        var bell = await BellAsync(other);
        var open = await other.PostAsJsonAsync("/api/rights/admin-revocations/link", new AdminRevocationLinkRequest { Token = token });
        var byLink = await other.PostAsJsonAsync("/api/rights/admin-revocations/link/refuse", new AdminRevocationLinkRequest { Token = token });
        var stillPending = (await RequestsAsync(person)).Select(r => r.Status).ToList();
        var challenge = (await (await other.PostAsJsonAsync($"/api/rights/admin-revocations/{request.Id}/code", new { })).Content
            .ReadFromJsonAsync<ApiResponse<ArmingChallengeDto>>(ApiFactory.Json))!.Data!;
        var accepted = await other.PostAsJsonAsync($"/api/rights/admin-revocations/{request.Id}/confirm", new ArmRequest { ChallengeId = challenge.ChallengeId, Code = challenge.Code });

        Assert.Multiple(async () =>
        {
            Assert.That(stillPending, Is.EqualTo(new[] { AdminRevocationStatus.Pending }), "la demande n'expire pas");
            Assert.That(bell.Items.Select(i => i.Key), Does.Contain("admin:" + request.Id), "toujours dans la cloche après le délai");
            Assert.That(open.IsSuccessStatusCode, Is.False);
            Assert.That(await open.Content.ReadAsStringAsync(), Does.Contain("wilco"), "le message renvoie à l'application");
            Assert.That(byLink.IsSuccessStatusCode, Is.False, "le lien échu ne tranche rien, pas même un refus");
            Assert.That(accepted.StatusCode, Is.EqualTo(HttpStatusCode.OK), await accepted.Content.ReadAsStringAsync());
            Assert.That(IsAdmin(await AccessAsync(person)), Is.True, "acceptée depuis l'application avec un code neuf");
            Assert.That(await CountAsync(AuditActions.AccessRequestExpire, person), Is.Zero, "jamais « expirée »");
            Assert.That((await BellAsync(other)).Items.Any(i => i.Key == "admin:" + request.Id), Is.False, "la ligne quitte la cloche");
        });
    }

    /// <summary>
    ///     The request must show in the bell: a person signs in through the real path, their linked group would
    ///     make them admin; the request is in the bell of every other admin, not in theirs, and stays there beyond the lifetime of the mail link.
    /// </summary>
    [Test]
    public async Task SignIn_WhenALinkedGroupWouldMakeThePersonAdmin_ShouldPutTheRequestInTheBellOfEveryOtherAdmin()
    {
        const string person = "ldap:aaaaaaaa-0000-0000-0000-000000000017";
        _Directory.Person = new DirectoryPerson("cn=nouvel.admin", person, "nouvel.admin", "Nouvel Admin", "nouvel.admin@contoso.com",
            [(DirectoryAdminKey, "wilco-admins")]);
        using var web = Client("service:web", "web", [UserRoles.WilcoWeb]);
        using var admin = Client("local:admin", "admin", [UserRoles.DevOps]);
        using var other = Client("user:u-adm2", "adm2", []);
        using var self = Client(person, "nouvel.admin", [], SignInRules.DirectorySource);

        // The second admin has turned off the Admin family in their bell (My account): an access request is not hidden for all that.
        await using (var db = await Db())
        {
            db.BellPreferences.Add(new BellPreferenceRow { OwnerId = "user:u-adm2", Muted = nameof(BellFamily.Admin), UpdatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }

        var signIn = await web.PostAsJsonAsync("/api/auth/directory/login", new DirectoryLoginRequest { Login = "nouvel.admin", Password = "MotDePasse1" });
        var request = (await RequestsAsync(person)).Single();
        var key = "admin:" + request.Id;
        var first = await BellAsync(admin);
        await admin.PostAsJsonAsync("/api/bell/read-all", new BellReadAllRequest());
        var afterReadAll = await BellAsync(admin);
        var second = await BellAsync(other);
        var own = await self.GetAsync("/api/bell");
        var ownList = await self.GetAsync("/api/rights/admin-revocations");

        Assert.Multiple(async () =>
        {
            Assert.That(signIn.StatusCode, Is.EqualTo(HttpStatusCode.OK), await signIn.Content.ReadAsStringAsync());
            Assert.That(request.Status, Is.EqualTo(AdminRevocationStatus.Pending));
            Assert.That(first.Items.Select(i => i.Key), Does.Contain(key), "cloche du premier admin");
            Assert.That(second.Items.Select(i => i.Key), Does.Contain(key), "cloche du second admin, famille Admin coupée ou non");
            Assert.That(afterReadAll.Items.Single(i => i.Key == key).ReadAt, Is.Null, "« Tout marquer lu » ne la range pas : elle attend");
            Assert.That(ownList.IsSuccessStatusCode, Is.False, "la liste des demandes n'est pas pour qui n'est pas admin");
            Assert.That(await own.Content.ReadAsStringAsync(), Does.Not.Contain(request.Id), "jamais dans la cloche de qui demande");
            Assert.That(IsAdmin(await AccessAsync(person)), Is.False, "rien n'est donné par la notification");
        });
    }

    /// <summary>Person already seen, added to the Admins group: read again, the group is retained and their request waits.</summary>
    private async Task<AdminRevocationRow> HeldAsync(string person)
    {
        await SeedPersonAsync(person, "p" + person[^2..], []);
        _Graph.Admins.Add(person);
        await Sync().SyncAsync(CancellationToken.None);
        return (await RequestsAsync(person)).Single();
    }

    private async Task<List<AdminRevocationRow>> RequestsAsync(string person)
    {
        await using var db = await Db();
        return await db.AdminRevocations.AsNoTracking().Where(r => r.PrincipalId == person).ToListAsync();
    }

    private async Task<int> CountAsync(string action, string entityId)
    {
        await using var db = await _Api.Services.GetRequiredService<IDbContextFactory<AuditDbContext>>().CreateDbContextAsync();
        return await db.AuditLog.CountAsync(a => a.Action == action && a.EntityId == entityId);
    }

    private static bool IsAdmin(EffectiveAccessDto access) => AccessRules.Allows(access.Grants, Capabilities.RightsManage, ScopeType.All, null);

    private IRightsService Rights() => _Api.Services.GetRequiredService<IRightsService>();

    private ILinkedGroupSync Sync() => _Api.Services.GetRequiredService<ILinkedGroupSync>();

    private Task<EffectiveAccessDto> AccessAsync(string principal)
    {
        var access = _Api.Services.GetRequiredService<IAccessResolver>();
        access.Invalidate();
        return access.ResolveAsync(principal, principal, [], [], CancellationToken.None);
    }

    private async Task<string> AuditAsync()
    {
        using var admin = _Api.CreateClient();
        admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Jwt("local:admin", "admin", [UserRoles.DevOps]));
        return await admin.GetStringAsync($"/api/audit?action={AuditActions.GroupMembers}");
    }

    private async Task SeedPersonAsync(string id, string login, List<string> keys)
    {
        await using var db = await Db();
        db.ExternalPeople.Add(new ExternalPersonRow
        {
            Id = id, Source = _Provider, Login = login, DisplayName = login, Email = login + "@contoso.com", GroupKeys = keys,
            GroupNames = keys.Select(_ => "Infra").ToList(), FirstLoginAt = DateTimeOffset.UtcNow, LastLoginAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
    }

    private HttpClient Client(string subject, string name, string[] roles, string? source = null)
    {
        var client = _Api.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Jwt(subject, name, roles, source));
        return client;
    }

    private static Task<BellDto> BellAsync(HttpClient client) => client.GetDataAsync<BellDto>("/api/bell");

    private Task<WilcoDbContext> Db() => _Api.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();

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

    /// <summary>Microsoft Graph in memory: the members of the linked group, or a permission refusal (403).</summary>
    private sealed class FakeGraph : IEntraGroupMembers
    {
        public bool Denied { get; set; }
        public bool Fresh { get; private set; }
        public List<string> Members { get; } = [];
        public List<string> Admins { get; } = [];

        public Task<IReadOnlyList<GraphUser>> GroupPeopleAsync(OidcProvider provider, string groupId, CancellationToken ct, bool fresh = false)
        {
            Fresh = fresh;
            if (Denied)
                throw new GraphPermissionException("Authorization_RequestDenied");
            var members = groupId == InfraKey ? Members : groupId == AdminKey ? Admins : [];
            return Task.FromResult<IReadOnlyList<GraphUser>>(members.Select(m => new GraphUser(m, m, null, m)).ToList());
        }
    }

    /// <summary>LDAP server in memory: the person recognized by password, with their groups.</summary>
    private sealed class FakeDirectory : IDirectoryClient
    {
        public DirectoryPerson? Person { get; set; }

        public Task<DirectoryTestResultDto> TestAsync(DirectoryConfig config, CancellationToken ct) => Task.FromResult(new DirectoryTestResultDto());

        public Task<DirectoryPerson?> AuthenticateAsync(DirectoryConfig config, string login, string password, CancellationToken ct) =>
            Task.FromResult(Person is { } p && p.Login == login ? p : null);

        public Task<DirectoryPerson?> FindAsync(DirectoryConfig config, string login, CancellationToken ct) =>
            Task.FromResult(Person is { } p && p.Login == login ? p : null);

        public Task<IReadOnlyList<(string Key, string Name)>> SearchGroupsAsync(DirectoryConfig config, string text, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<(string Key, string Name)>>([]);
    }
}
