using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Configurable rights, end to end (Local mode, accounts from the Permissions page, fake Metz cluster where each client has its pool):
///     built-in and custom roles, datacenter and pool scopes applied everywhere (lists, pages, operations, bulk actions, tasks,
///     health, Ceph, PBS), safeguards (Admin infra locked, role still granted, one's own right), "view as" traced.
/// </summary>
[TestFixture]
public sealed class RolesIntegrationTests
{
    private const string NewPassword = "Bleu-Horizon-2026";
    private static readonly byte[] _Key = RandomNumberGenerator.GetBytes(48);
    private readonly List<HttpClient> _Clients = [];
    private ApiFactory _Factory = null!;
    private HttpClient _Admin = null!;

    /// <summary>Test datacenter (armed by default) and production datacenter, on the same fake Metz cluster.</summary>
    private DatacenterDto _A = null!;

    private DatacenterDto _B = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Authentication:Mode"] = "Local",
            ["Authentication:LocalSigningKey"] = Convert.ToBase64String(_Key),
            ["Authentication:ReservedLogins"] = "admin"
        });
        // Long tasks on the fake PBS: a GC started by a test is still running when it interrupts it.
        await _Factory.InitializeFakePveAsync(o => o with { Seed = FakePveState.MetzSeed }, pbs => pbs with { TaskDuration = TimeSpan.FromMinutes(10) });
        _Admin = _Factory.CreateClient();
        _Admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token("local:admin", "admin", [UserRoles.DevOps]));
        _A = await SendAsync<DatacenterDto>(_Admin, HttpMethod.Post, "/api/datacenters", ApiFactory.FakeDatacenter("DC A", DatacenterProtection.Test));
        _B = await SendAsync<DatacenterDto>(_Admin, HttpMethod.Post, "/api/datacenters", ApiFactory.FakeDatacenter("DC B"));
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Admin.Dispose();
        _Clients.ForEach(c => c.Dispose());
        await _Factory.DisposeAsync();
    }

    // ------------------------------------------------------------------------------------------- Roles

    [Test]
    public async Task GetRoles_ShouldListBuiltInRolesWithTheirIdsAndInfraProfiles()
    {
        var roles = await GetAsync<IReadOnlyList<RoleDto>>(_Admin, "/api/rights/roles");
        var functions = await GetAsync<IReadOnlyList<FunctionDto>>(_Admin, "/api/rights/functions");

        Assert.Multiple(() =>
        {
            Assert.That(roles.Where(r => r.BuiltIn).Select(r => r.Id), Is.EqualTo(Profiles.All));
            Assert.That(roles.Single(r => r.Id == Profiles.AdminInfra) is { Locked: true }, Is.True);
            Assert.That(roles.Single(r => r.Id == Profiles.AdminInfra).Functions, Is.EquivalentTo(Capabilities.All));
            Assert.That(roles.Single(r => r.Id == Profiles.LectureInfra).Name, Is.EqualTo(Messages.Profile_LectureInfra));
            Assert.That(roles.Single(r => r.Id == Profiles.OperateurInfra).Functions, Does.Contain(Capabilities.VmPower));
            Assert.That(functions.Select(f => f.Id), Is.EqualTo(Capabilities.All));
        });
    }

    [Test]
    public async Task Grant_WhenExistingBuiltInProfiles_ShouldKeepTheirFunctions()
    {
        // Assignments from before roles (profile = identifier of the built-in role) keep exactly their rights.
        var user = await ActivateAsync("marc.metz", "Marc Metz");
        await GrantAsync(PrincipalType.User, user.Id, Profiles.OperateurClient, ScopeType.Datacenter, _A.Id, _A.Name);
        await GrantAsync(PrincipalType.User, user.Id, Profiles.Developpeur, ScopeType.Labo);

        var access = await GetAsync<EffectiveAccessDto>(_Admin, $"/api/rights/access/user:{user.Id}");
        var expected = AccessRules.Grants([
            new AssignmentDto { PrincipalId = "x", Profile = Profiles.OperateurClient, ScopeType = ScopeType.Datacenter, ScopeId = _A.Id, ScopeLabel = _A.Name },
            new AssignmentDto { PrincipalId = "x", Profile = Profiles.Developpeur, ScopeType = ScopeType.Labo }
        ]);
        var roles = await GetAsync<IReadOnlyList<RoleDto>>(_Admin, "/api/rights/roles");

        Assert.Multiple(() =>
        {
            Assert.That(access.Grants, Is.EqualTo(expected));
            Assert.That(access.Spaces, Is.EqualTo(new[] { Spaces.Labo, Spaces.Clients }));
            Assert.That(access.RoleNames[Profiles.OperateurClient], Is.EqualTo(Messages.Profile_OperateurClient));
            Assert.That(roles.Single(r => r.Id == Profiles.OperateurClient).AssignmentCount, Is.GreaterThanOrEqualTo(1));
        });
    }

    /// <summary>The single "Settings" function opens the Security page, but not the creation of a fallback account (Admin infra on everything).</summary>
    [Test]
    public async Task CreateBreakGlass_WhenCallerHasOnlyTheSettingsFunction_ShouldBeRefused()
    {
        var role = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles", new RoleUpsertRequest
        {
            Name = "Paramètres seuls", Description = "Paramètres", Functions = [Capabilities.SettingsManage]
        });
        var person = await ActivateAsync("paul.b032", "Paul Parametres");
        var assignment = await GrantAsync(PrincipalType.User, person.Id, role.Id);

        var refused = await person.Client.PostAsJsonAsync("/api/signin-methods/break-glass", new BreakGlassRequest { Login = "secours-b032", DisplayName = "Secours" },
            ApiFactory.Json);
        var refusal = await refused.Content.ReadFromJsonAsync<ApiResponse<object>>(ApiFactory.Json);
        await SendAsync<RevokeResultDto>(_Admin, HttpMethod.Delete, $"/api/rights/assignments/{assignment.Id}", null);
        await _Admin.DeleteAsync($"/api/rights/roles/{role.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(refusal!.Error!.Message, Is.EqualTo(Messages.BreakGlass_Error_AdminOnly));
        });
    }

    [Test]
    public async Task DeleteRole_WhenItHasNotificationDefaults_ShouldDeleteThemToo()
    {
        var role = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles", new RoleUpsertRequest
        {
            Name = "Notifs orphelines", Description = "Notifications", Functions = [Capabilities.VmSnapshots]
        });
        using (var scope = _Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WilcoDbContext>();
            db.NotificationChoices.Add(new NotificationChoiceRow { IsProfile = true, OwnerId = role.Id, Family = BellFamily.Tasks, Route = NotificationRoute.Mail, Enabled = true, UpdatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }

        await _Admin.DeleteAsync($"/api/rights/roles/{role.Id}");

        using var check = _Factory.Services.CreateScope();
        Assert.That(await check.ServiceProvider.GetRequiredService<WilcoDbContext>().NotificationChoices.AnyAsync(c => c.OwnerId == role.Id), Is.False,
            "plus de choix de profil sans rôle");
    }

    /// <summary>Role still granted to a person who came through OpenID or the directory: the refusal names them, never by their raw identifier.</summary>
    [Test]
    public async Task DeleteRole_WhenGivenToAnExternalPerson_ShouldNameThePersonInTheRefusal()
    {
        var role = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles", new RoleUpsertRequest
        {
            Name = "Snapshots externes", Description = "Snapshots", Functions = [Capabilities.VmSnapshots]
        });
        const string personId = "oidc:b094-ext";
        using (var scope = _Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WilcoDbContext>();
            db.ExternalPeople.Add(new ExternalPersonRow
            {
                Id = personId, Source = "oidc", Login = "lea.b094", DisplayName = "Léa Externe", GroupKeys = [], GroupNames = [],
                FirstLoginAt = DateTimeOffset.UtcNow, LastLoginAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        }

        var assignment = await GrantAsync(PrincipalType.User, personId, role.Id);
        var refused = await _Admin.DeleteAsync($"/api/rights/roles/{role.Id}");
        var refusal = await refused.Content.ReadFromJsonAsync<ApiResponse<object>>(ApiFactory.Json);
        await SendAsync<RevokeResultDto>(_Admin, HttpMethod.Delete, $"/api/rights/assignments/{assignment.Id}", null);
        await _Admin.DeleteAsync($"/api/rights/roles/{role.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(refusal!.Error!.Message, Does.Contain("Léa Externe").And.Not.Contain(personId));
        });
    }

    [Test]
    public async Task CustomRole_WhenGivenToAGroup_ShouldApplyToItsMembersAndRefuseDeletionWhileAssigned()
    {
        var role = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles", new RoleUpsertRequest
        {
            Name = "Snapshots d'astreinte", Description = "Prendre et restaurer des snapshots", Functions = [Capabilities.VmSnapshots]
        });
        var member = await ActivateAsync("nadia.astreinte", "Nadia Astreinte");
        var group = await SendAsync<GroupDto>(_Admin, HttpMethod.Post, "/api/rights/groups", new GroupUpsertRequest { Name = "Astreinte" });
        await SendAsync<GroupDto>(_Admin, HttpMethod.Put, $"/api/rights/groups/{group.Id}/members", new GroupMembersRequest { UserIds = [member.Id] });
        var assignment = await GrantAsync(PrincipalType.Group, group.Id, role.Id, ScopeType.Datacenter, _A.Id, _A.Name);

        var access = await GetAsync<EffectiveAccessDto>(member.Client, "/api/me/access");
        var listed = (await GetAsync<IReadOnlyList<RoleDto>>(_Admin, "/api/rights/roles")).Single(r => r.Id == role.Id);
        var refused = await _Admin.DeleteAsync($"/api/rights/roles/{role.Id}");
        var refusal = await refused.Content.ReadFromJsonAsync<ApiResponse<object>>(ApiFactory.Json);
        await SendAsync<RevokeResultDto>(_Admin, HttpMethod.Delete, $"/api/rights/assignments/{assignment.Id}", null);
        var deleted = await _Admin.DeleteAsync($"/api/rights/roles/{role.Id}");
        var audit = await GetAsync<AuditPage>(_Admin, $"/api/audit?entityType={AuditEntityTypes.Role}");

        Assert.Multiple(() =>
        {
            Assert.That(role is { BuiltIn: false, Functions: [Capabilities.VmSnapshots] }, Is.True);
            Assert.That(access.Grants.Where(g => g.Capability == Capabilities.VmSnapshots).Select(g => (g.ScopeType, g.ScopeId)),
                Is.EqualTo(new[] { (ScopeType.Datacenter, (string?)_A.Id) }));
            Assert.That(access.Spaces, Is.EqualTo(new[] { Spaces.Infrastructure }), "les snapshots impliquent la lecture de l'infrastructure");
            Assert.That(access.Roles, Does.Contain(UserRoles.Of(Capabilities.VmSnapshots)));
            Assert.That(access.RoleNames[role.Id], Is.EqualTo("Snapshots d'astreinte"));
            Assert.That(listed.AssignmentCount, Is.EqualTo(1));
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(refusal!.Error!.Message, Does.Contain("groupe Astreinte"));
            Assert.That(deleted.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(audit.Items.Select(i => i.Action), Is.SupersetOf(new[] { AuditActions.RoleCreate, AuditActions.RoleDelete }));
            Assert.That(audit.Items.Any(i => i is { Action: AuditActions.RoleDelete, Success: false }), Is.True, "le refus est tracé");
        });
    }

    [Test]
    public async Task AdminInfra_ShouldBeLocked()
    {
        var update = await _Admin.PutAsJsonAsync($"/api/rights/roles/{Profiles.AdminInfra}",
            new RoleUpsertRequest { Name = Messages.Profile_AdminInfra, Functions = [Capabilities.Infrastructure] });
        var reset = await _Admin.PostAsync($"/api/rights/roles/{Profiles.AdminInfra}/reset", null);
        var delete = await _Admin.DeleteAsync($"/api/rights/roles/{Profiles.AdminInfra}");
        var deleteBuiltIn = await _Admin.DeleteAsync($"/api/rights/roles/{Profiles.SupportClient}");

        Assert.Multiple(() =>
        {
            Assert.That(update.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(reset.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(delete.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(deleteBuiltIn.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        });
    }

    [Test]
    public async Task BuiltInRole_WhenModifiedThenReset_ShouldTraceBeforeAfterAndComeBack()
    {
        var modified = await SendAsync<RoleDto>(_Admin, HttpMethod.Put, $"/api/rights/roles/{Profiles.SupportClient}", new RoleUpsertRequest
        {
            Name = Messages.Profile_SupportClient, Description = "Support, sans Guacamole", Functions = [Capabilities.ClientsView, Capabilities.LaboUse]
        });
        var renamed = await _Admin.PutAsJsonAsync($"/api/rights/roles/{Profiles.SupportClient}",
            new RoleUpsertRequest { Name = "Autre nom", Functions = [Capabilities.ClientsView] });
        var reset = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, $"/api/rights/roles/{Profiles.SupportClient}/reset", null);
        var audit = await GetAsync<AuditPage>(_Admin, $"/api/audit?action={AuditActions.RoleUpdate}");

        Assert.Multiple(() =>
        {
            Assert.That(modified is { Modified: true, Functions: [Capabilities.LaboUse, Capabilities.ClientsView] }, Is.True);
            Assert.That(renamed.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "un rôle intégré garde son nom");
            Assert.That(reset.Modified, Is.False);
            Assert.That(reset.Functions, Is.EquivalentTo(FunctionCatalog.DefaultFunctions(Profiles.SupportClient)));
            Assert.That(audit.Items.Any(i => i.Details?.Contains('→', StringComparison.Ordinal) == true && i.EntityId == Profiles.SupportClient), Is.True);
        });
    }

    [Test]
    public async Task BuiltInRoles_WhenReadAndSavedInEnglish_ShouldShowEnglishNamesAndStayUnchanged()
    {
        using var english = _Factory.CreateClient();
        english.DefaultRequestHeaders.Authorization = _Admin.DefaultRequestHeaders.Authorization;
        english.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en-GB");

        var roles = await GetAsync<IReadOnlyList<RoleDto>>(english, "/api/rights/roles");
        var direction = roles.Single(r => r.Id == Profiles.Direction);
        var saved = await SendAsync<RoleDto>(english, HttpMethod.Put, $"/api/rights/roles/{Profiles.Direction}",
            new RoleUpsertRequest { Name = direction.Name, Description = direction.Description, Functions = direction.Functions });
        var french = (await GetAsync<IReadOnlyList<RoleDto>>(_Admin, "/api/rights/roles")).Single(r => r.Id == Profiles.Direction);

        Assert.Multiple(() =>
        {
            Assert.That(roles.Single(r => r.Id == Profiles.Bloque).Name, Is.EqualTo("Blocked"));
            Assert.That(direction.Modified, Is.False, "la description française d'origine n'est pas « changée » en anglais");
            Assert.That(saved.Modified, Is.False);
            Assert.That((french.Name, french.Description), Is.EqualTo((FunctionCatalog.BuiltInOrigin(Profiles.Direction)!.Name, FunctionCatalog.BuiltInOrigin(Profiles.Direction)!.Description)));
        });
    }

    [Test]
    public async Task UpdateRole_WhenItWouldRemoveMyOwnRightsManagement_ShouldBeRefused()
    {
        var role = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles",
            new RoleUpsertRequest { Name = "Gestion des droits", Functions = [Capabilities.RightsManage] });
        var chef = await ActivateAsync("chef.droits", "Chef des droits");
        await GrantAsync(PrincipalType.User, chef.Id, role.Id);

        var mine = await chef.Client.PutAsJsonAsync($"/api/rights/roles/{role.Id}",
            new RoleUpsertRequest { Name = "Gestion des droits", Functions = [Capabilities.AuditRead] });
        var body = await mine.Content.ReadFromJsonAsync<ApiResponse<RoleDto>>(ApiFactory.Json);
        var widened = await chef.Client.PutAsJsonAsync($"/api/rights/roles/{role.Id}",
            new RoleUpsertRequest { Name = "Gestion des droits", Description = "Gère les droits", Functions = [Capabilities.RightsManage] });

        Assert.Multiple(() =>
        {
            Assert.That(mine.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body!.Error!.Message, Is.EqualTo(Messages.Account_Error_SelfAdmin));
            Assert.That(widened.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    [Test]
    public async Task Grant_WhenRoleGivesNothingOnTheScope_ShouldExplain()
    {
        var user = await ActivateAsync("dir.ection", "Direction Test");

        var response = await _Admin.PostAsJsonAsync("/api/rights/assignments", new AssignmentRequest
        {
            PrincipalType = PrincipalType.User, PrincipalId = user.Id, Profile = Profiles.Direction, ScopeType = ScopeType.Pool, ScopeId = $"{_A.Id}/acme"
        });
        var unknown = await _Admin.PostAsJsonAsync("/api/rights/assignments", new AssignmentRequest
        {
            PrincipalType = PrincipalType.User, PrincipalId = user.Id, Profile = "RoleInexistant"
        });

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(unknown.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        });
    }

    [Test]
    public async Task ScopeOptions_ShouldListThePoolsOfADatacenterWithTheirVms()
    {
        var options = await GetAsync<ScopeOptionsDto>(_Admin, $"/api/rights/datacenters/{_A.Id}/scopes");
        var acme = options.Pools.Single(p => p.Id == "acme");

        Assert.Multiple(() =>
        {
            Assert.That(options.Error, Is.Null);
            Assert.That(acme.Comment, Is.EqualTo("ACME Industrie"));
            Assert.That(acme.ScopeId, Is.EqualTo($"{_A.Id}/acme"));
            Assert.That(acme.ScopeLabel, Is.EqualTo("pool acme (DC A)"));
            Assert.That(acme.Members.Select(m => m.VmId), Is.EqualTo(new[] { 5000, 5001, 5002 }));
            Assert.That(options.Pools.Select(p => p.Id), Does.Contain("labo"), "pool vide, lu sur /pools");
            Assert.That(options.Guests.Select(g => g.VmId), Does.Contain(5010));
        });
    }

    [Test]
    public async Task ScopeOptions_WhenTheTokenLacksPoolAudit_ShouldWarnThatTheTokenRightsAreIncomplete()
    {
        // Without Pool.Audit, Proxmox returns no error: empty GET /pools, pool removed from the VMs of /cluster/resources.
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync(o => o with { DeniedPrivileges = ["Pool.Audit"] });
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);

        var body = await client.GetFromJsonAsync<ApiResponse<ScopeOptionsDto>>($"/api/rights/datacenters/{dc.Id}/scopes", ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(body?.Success, Is.True, body?.Error?.Message);
            Assert.That(body!.Data!.Pools, Is.Empty);
            Assert.That(body.Data.Guests, Is.Not.Empty);
            Assert.That(body.Data.Error, Does.Contain("Pool.Audit").And.Contain(dc.Name));
        });
    }

    [Test]
    public async Task LaboQuotas_ShouldListEveryRoleThatGivesTheLaboIncludingCustomOnes()
    {
        var role = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles",
            new RoleUpsertRequest { Name = "Stagiaires du labo", Functions = [Capabilities.LaboUse] });

        var quotas = await GetAsync<IReadOnlyList<LaboQuotaDto>>(_Admin, "/api/labo/admin/quotas");
        var saved = await SendAsync<IReadOnlyList<LaboQuotaDto>>(_Admin, HttpMethod.Put, "/api/labo/admin/quotas",
            quotas.Select(q => q.Profile == role.Id ? q with { MaxEnvironments = 1, MaxMemoryMb = 4096, IsDefault = false } : q).ToList());
        var unknown = await _Admin.PutAsJsonAsync("/api/labo/admin/quotas", new[] { new LaboQuotaDto { Profile = "RoleInexistant" } });
        await SendAsync<bool>(_Admin, HttpMethod.Delete, $"/api/rights/roles/{role.Id}", null);
        var afterDelete = await GetAsync<IReadOnlyList<LaboQuotaDto>>(_Admin, "/api/labo/admin/quotas");

        Assert.Multiple(() =>
        {
            Assert.That(quotas.Single(q => q.Profile == role.Id) is { RoleName: "Stagiaires du labo", MaxEnvironments: 2, MaxMemoryMb: 16384, IsDefault: true },
                Is.True, "rôle personnalisé du labo : quota par défaut des Paramètres tant qu'il n'est pas réglé");
            Assert.That(quotas.Single(q => q.Profile == Profiles.Developpeur).RoleName, Is.EqualTo(Messages.Profile_Developpeur));
            Assert.That(quotas.Single(q => q.Profile == Profiles.Developpeur).IsDefault, Is.False, "quota de départ d'un rôle intégré");
            Assert.That(quotas.Any(q => q.Profile == Profiles.Direction), Is.False, "Direction n'a pas le labo");
            Assert.That(saved.Single(q => q.Profile == role.Id) is { MaxEnvironments: 1, IsDefault: false }, Is.True);
            Assert.That(unknown.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(afterDelete.Any(q => q.Profile == role.Id), Is.False, "le quota part avec le rôle");
        });
    }

    [Test]
    public async Task LaboQuota_WhenTheRoleHasNoQuota_ShouldFollowTheDefaultSettingUntilOneIsSetEvenAtZero()
    {
        // "Grant extensions" gives "Use the Lab": without a configured quota, the default quota (2 environments).
        var role = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles",
            new RoleUpsertRequest { Name = "Prolongations seules", Functions = [Capabilities.LaboExtensions] });
        var user = await ActivateAsync("prolongations.seules", "Prolongations Seules");
        await GrantAsync(PrincipalType.User, user.Id, role.Id);
        var setting = $"/api/settings/{LaboSettings.DefaultQuotaEnvironments.Key}";

        var before = await GetAsync<AccueilLaboDto>(user.Client, "/api/labo/accueil");
        await SendAsync<SettingDto>(_Admin, HttpMethod.Put, setting, new SettingUpdateRequest { Value = "4" });
        var changed = await GetAsync<AccueilLaboDto>(user.Client, "/api/labo/accueil");
        var quotas = await GetAsync<IReadOnlyList<LaboQuotaDto>>(_Admin, "/api/labo/admin/quotas");
        await SendAsync<IReadOnlyList<LaboQuotaDto>>(_Admin, HttpMethod.Put, "/api/labo/admin/quotas",
            quotas.Select(q => q.Profile == role.Id ? q with { MaxEnvironments = 0, IsDefault = false } : q).ToList());
        var zero = await GetAsync<AccueilLaboDto>(user.Client, "/api/labo/accueil");
        var afterSave = await GetAsync<IReadOnlyList<LaboQuotaDto>>(_Admin, "/api/labo/admin/quotas");
        await SendAsync<SettingDto>(_Admin, HttpMethod.Delete, setting, null);

        Assert.Multiple(() =>
        {
            Assert.That(before.Quota is { MaxEnvironments: 2, MaxMemoryMb: 16384, MaxDays: 30 }, Is.True, "défaut des Paramètres : 2 environnements");
            Assert.That(changed.Quota.MaxEnvironments, Is.EqualTo(4), "le paramètre vaut aussitôt pour un rôle sans quota réglé");
            Assert.That(quotas.Single(q => q.Profile == role.Id) is { MaxEnvironments: 4, IsDefault: true }, Is.True, "la page des quotas montre le défaut");
            Assert.That(zero.Quota.MaxEnvironments, Is.EqualTo(0), "un quota réglé l'emporte, même à 0");
            Assert.That(afterSave.Where(q => q.IsDefault).Select(q => q.Profile), Does.Not.Contain(role.Id));
            Assert.That(afterSave.Where(q => q.Profile != role.Id).Select(q => q.IsDefault), Is.EqualTo(quotas.Where(q => q.Profile != role.Id).Select(q => q.IsDefault)),
                "les autres rôles renvoyés avec le défaut le gardent (non réglés)");
        });
    }

    // ------------------------------------------------------------------------------------------- Infra read on a datacenter

    [Test]
    public async Task LectureInfra_OnDatacenterA_ShouldSeeNothingOfDatacenterB()
    {
        var reader = await ActivateAsync("lecture.a", "Lecture A");
        await GrantAsync(PrincipalType.User, reader.Id, Profiles.LectureInfra, ScopeType.Datacenter, _A.Id, _A.Name);
        var client = reader.Client;

        var datacenters = await GetAsync<IReadOnlyList<DatacenterDto>>(client, "/api/datacenters");
        var dashboard = await GetAsync<DashboardDto>(client, "/api/dashboard");
        var tasks = await GetAsync<IReadOnlyList<TaskDto>>(client, "/api/tasks");
        var health = await GetAsync<HealthReportDto>(client, "/api/health");
        var ceph = await GetAsync<IReadOnlyList<CephDatacenterDto>>(client, "/api/ceph/datacenters");
        var jobs = await GetAsync<JobPage>(client, "/api/jobs/history");

        Assert.Multiple(async () =>
        {
            Assert.That(datacenters.Select(d => d.Id), Is.EqualTo(new[] { _A.Id }));
            Assert.That(dashboard.Datacenters.Select(d => d.Datacenter.Id), Is.EqualTo(new[] { _A.Id }));
            Assert.That(dashboard.Guests.All(g => g.DatacenterId == _A.Id), Is.True);
            Assert.That(dashboard.Nodes, Is.Not.Empty, "datacenter lu en entier : ses nœuds");
            Assert.That(tasks.All(t => t.DatacenterId == _A.Id), Is.True);
            Assert.That(health.Findings.Where(f => f.Link?.StartsWith("/pbs", StringComparison.Ordinal) != true).Select(f => f.DatacenterName).Distinct(),
                Is.EqualTo(new[] { _A.Name }).Or.Empty);
            Assert.That(health.Findings.Any(f => f.DatacenterName == _B.Name), Is.False);
            Assert.That(ceph.Select(c => c.Datacenter.Id), Is.EqualTo(new[] { _A.Id }));
            Assert.That(jobs.Items.All(j => j.DatacenterId == _A.Id), Is.True, "historique des jobs : ceux du datacenter lu en entier");
            Assert.That((await client.GetAsync($"/api/datacenters/{_B.Id}")).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That((await client.GetAsync($"/api/datacenters/{_B.Id}/overview")).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That((await client.GetAsync($"/api/datacenters/{_B.Id}/guests/5000")).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That((await client.GetAsync($"/api/tasks?datacenterId={_B.Id}")).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That((await client.GetAsync($"/api/dashboard?datacenterId={_B.Id}")).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That((await client.GetAsync($"/api/datacenters/{_B.Id}/ceph/overview")).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That((await client.GetAsync($"/api/datacenters/{_B.Id}/capacity")).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That((await client.GetAsync($"/api/datacenters/{_A.Id}/guests/5000")).StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await client.GetAsync("/api/pbs")).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "les PBS se lisent sur tout");
            Assert.That((await client.PostAsJsonAsync($"/api/datacenters/{_A.Id}/guests/5000/power", new PowerRequest { Action = PowerAction.Reboot }))
                .StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "lecture seule");
            Assert.That((await client.PostAsync($"/api/datacenters/{_B.Id}/arming/challenge", null)).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    [Test]
    public async Task LectureInfra_OnDatacenterA_ShouldSeeNoReverseProxy()
    {
        // Proxies shared by all datacenters (sites, targets, ports): a read limited to one datacenter sees none of them.
        var proxy = await SendAsync<ReverseProxyDto>(_Admin, HttpMethod.Post, "/api/reverse-proxies", new ReverseProxyRequest
        {
            Name = "Traefik commun", Kind = ReverseProxyKind.Traefik, Address = "http://traefik.invalid:9"
        });
        try
        {
            var reader = await ActivateAsync("lecture.proxy.a", "Lecture proxy A");
            await GrantAsync(PrincipalType.User, reader.Id, Profiles.LectureInfra, ScopeType.Datacenter, _A.Id, _A.Name);

            var seen = await GetAsync<ReverseProxyPageDto>(reader.Client, "/api/reverse-proxies");
            var admin = await GetAsync<ReverseProxyPageDto>(_Admin, "/api/reverse-proxies");

            Assert.Multiple(() =>
            {
                Assert.That(seen.Proxies, Is.Empty);
                Assert.That(admin.Proxies.Select(p => p.Proxy.Id), Does.Contain(proxy.Id), "l'admin (sur tout) les voit");
            });
        }
        finally
        {
            await _Admin.DeleteAsync($"/api/reverse-proxies/{proxy.Id}");
        }
    }

    [Test]
    public async Task LectureInfra_OnDatacenterA_ShouldFollowAndRelaunchOnlyTheHealthOfDatacenterA()
    {
        const string login = "lecture.sante.a";
        var reader = await ActivateAsync(login, "Lecture santé A");
        await GrantAsync(PrincipalType.User, reader.Id, Profiles.LectureInfra, ScopeType.Datacenter, _A.Id, _A.Name);
        var pushed = new ConcurrentQueue<HealthStatusDto>();
        await using var hub = new HubConnectionBuilder()
            .WithUrl(new Uri(reader.Client.BaseAddress!, HubMethods.HubPath), options =>
            {
                options.HttpMessageHandlerFactory = _ => _Factory.Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
                options.AccessTokenProvider = () => Task.FromResult<string?>(Token("user:" + reader.Id, login, []));
            })
            .Build();
        hub.On<HealthStatusDto>(HubMethods.HealthUpdated, pushed.Enqueue);
        await hub.StartAsync();

        // The admin reruns everything, then datacenter B only; the restricted person reruns "everything" (what they see).
        await SendAsync<HealthReportDto>(_Admin, HttpMethod.Post, "/api/health/refresh", null);
        await SendAsync<HealthReportDto>(_Admin, HttpMethod.Post, $"/api/health/{_B.Id}/refresh", null);
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline && pushed.IsEmpty)
            await Task.Delay(100);
        var own = await SendAsync<HealthReportDto>(reader.Client, HttpMethod.Post, "/api/health/refresh", null);
        var status = await GetAsync<HealthStatusDto>(reader.Client, "/api/health/status");
        var history = await GetAsync<IReadOnlyList<HealthRunDto>>(reader.Client, "/api/health/history");
        var adminHistory = await GetAsync<IReadOnlyList<HealthRunDto>>(_Admin, "/api/health/history");

        Assert.Multiple(() =>
        {
            Assert.That(pushed, Is.Not.Empty, "la progression atteint le lecteur du datacenter A");
            Assert.That(pushed.All(s => s is { Scoped: true, Current: null, LastFull: null }), Is.True, "un simple signal, sans bloc ni demandeur");
            Assert.That(adminHistory[0].Targets?.Select(t => t.Id), Is.EqualTo(new[] { _A.Id }), "sa relance complète ne vise que son datacenter");
            Assert.That(own.Sections.Select(s => s.Id), Is.EqualTo(new[] { _A.Id }));
            Assert.That(status.LastFull!.RequestedBy, Is.Null, "relance complète de l'admin : demandeur masqué");
            Assert.That(status.LastFull.Total, Is.EqualTo(1), "compteurs recalculés sur ses blocs");
            Assert.That(adminHistory.Any(r => r.Targets?.Select(t => t.Id).SequenceEqual([_B.Id]) == true), Is.True);
            Assert.That(history.Any(r => r.Targets?.Any(t => t.Id != _A.Id) == true), Is.False, "aucune exécution ni cible de B");
            Assert.That(history.Where(r => r.IsFull).All(r => r.RequestedBy is null && r.Total <= 1), Is.True);
            Assert.That(history[0].RequestedBy, Is.EqualTo(adminHistory[0].RequestedBy).And.Not.Null, "sa propre relance reste à son nom");
        });
    }

    [Test]
    public async Task LiveRights_WhenTheScopeChanges_ShouldMoveTheHubConnectionToTheNewDatacentersWithoutReconnecting()
    {
        const string login = "lecture.direct";
        var reader = await ActivateAsync(login, "Lecture en direct");
        var onA = await GrantAsync(PrincipalType.User, reader.Id, Profiles.LectureInfra, ScopeType.Datacenter, _A.Id, _A.Name);
        var notifier = _Factory.Services.GetRequiredService<IHubNotifier>();
        var pushed = new ConcurrentQueue<string>();
        await using var hub = new HubConnectionBuilder()
            .WithUrl(new Uri(reader.Client.BaseAddress!, HubMethods.HubPath), options =>
            {
                options.HttpMessageHandlerFactory = _ => _Factory.Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
                options.AccessTokenProvider = () => Task.FromResult<string?>(Token("user:" + reader.Id, login, []));
            })
            .Build();
        hub.On<string>(HubMethods.InventoryChanged, pushed.Enqueue);
        await hub.StartAsync();
        var connection = hub.ConnectionId;

        // A signal from each datacenter, the control one last (sends to one connection arrive in order), repeated until
        // the groups have caught up: the change of rights recomputes them in the background.
        async Task<IReadOnlyList<string>> UntilAsync(string first, string witness, Func<IReadOnlyList<string>, bool> done)
        {
            var deadline = DateTime.UtcNow.AddSeconds(15);
            IReadOnlyList<string> seen;
            do
            {
                pushed.Clear();
                await notifier.InventoryChangedAsync(first);
                await notifier.InventoryChangedAsync(witness);
                var wait = DateTime.UtcNow.AddSeconds(2);
                while (DateTime.UtcNow < wait && !pushed.Contains(witness))
                    await Task.Delay(50);
                seen = [.. pushed];
            } while (!done(seen) && DateTime.UtcNow < deadline);

            return seen;
        }

        var before = await UntilAsync(_B.Id, _A.Id, seen => seen.Contains(_A.Id));
        await GrantAsync(PrincipalType.User, reader.Id, Profiles.LectureInfra, ScopeType.Datacenter, _B.Id, _B.Name);
        var gained = await UntilAsync(_B.Id, _A.Id, seen => seen.Contains(_B.Id));
        var revoked = await _Admin.DeleteAsync($"/api/rights/assignments/{onA.Id}");
        var lost = await UntilAsync(_A.Id, _B.Id, seen => seen.Contains(_B.Id) && !seen.Contains(_A.Id));

        Assert.Multiple(() =>
        {
            Assert.That(before.Distinct(), Is.EqualTo(new[] { _A.Id }), "au départ : le seul datacenter A (un signal de fond peut doubler)");
            Assert.That(gained.Distinct(), Is.EquivalentTo(new[] { _B.Id, _A.Id }), "B donné : ses signaux arrivent sans reconnexion");
            Assert.That(revoked.IsSuccessStatusCode, Is.True);
            Assert.That(lost, Does.Contain(_B.Id).And.Not.Contain(_A.Id), "A retiré : plus rien de A");
            Assert.That(hub.ConnectionId, Is.EqualTo(connection), "invisible : même connexion");
            Assert.That(hub.State, Is.EqualTo(HubConnectionState.Connected));
        });
    }

    // ------------------------------------------------------------------------------------------- Infra operator on a pool

    [Test]
    public async Task OperateurInfra_OnPoolAcme_ShouldRestartItsVmsOnly()
    {
        var operatorUser = await ActivateAsync("operateur.acme", "Opérateur ACME");
        await GrantAsync(PrincipalType.User, operatorUser.Id, Profiles.OperateurInfra, ScopeType.Pool, $"{_A.Id}/acme", "pool acme (DC A)");
        await GrantAsync(PrincipalType.User, operatorUser.Id, Profiles.OperateurInfra, ScopeType.Pool, $"{_B.Id}/acme", "pool acme (DC B)");
        var client = operatorUser.Client;

        var dashboard = await GetAsync<DashboardDto>(client, $"/api/dashboard?datacenterId={_A.Id}");
        var detail = await GetAsync<GuestDetailDto>(client, $"/api/datacenters/{_A.Id}/guests/5000");
        var overview = await GetAsync<DatacenterOverviewDto>(client, $"/api/datacenters/{_A.Id}/overview");
        var restart = await client.PostAsJsonAsync($"/api/datacenters/{_A.Id}/guests/5000/power", new PowerRequest { Action = PowerAction.Reboot });
        var other = await client.PostAsJsonAsync($"/api/datacenters/{_A.Id}/guests/5010/power", new PowerRequest { Action = PowerAction.Reboot });
        var bulk = await SendAsync<BulkPowerResult>(client, HttpMethod.Post, "/api/guests/bulk-power", new BulkPowerRequest
        {
            Action = PowerAction.Reboot, Targets = [await ApiFactory.TargetAsync(_Admin, _A.Id, 5001), await ApiFactory.TargetAsync(_Admin, _A.Id, 5011)]
        });
        var armed = await client.ArmAsync(_B.Id);
        var tasks = await GetAsync<IReadOnlyList<TaskDto>>(client, $"/api/tasks?datacenterId={_A.Id}");

        Assert.Multiple(async () =>
        {
            Assert.That(dashboard.Guests.Select(g => g.VmId), Is.EquivalentTo(new[] { 5000, 5001, 5002 }));
            Assert.That(dashboard.Nodes, Is.Empty, "un pool ne montre pas les nœuds du datacenter");
            Assert.That(overview.Nodes, Is.Empty);
            Assert.That(overview.Totals.GuestsTotal, Is.EqualTo(3));
            Assert.That(overview.Partial, Is.True);
            Assert.That(detail.Functions, Does.Contain(Capabilities.VmPower).And.Not.Contain(Capabilities.VmMigrate));
            Assert.That(restart.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(other.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "une VM d'un autre pool n'existe pas pour lui");
            Assert.That(bulk.Items.Select(i => (i.VmId, i.Success)), Is.EqualTo(new[] { (5001, true), (5011, false) }));
            Assert.That(bulk.Items[1].Error!.Code, Is.EqualTo(ApiErrorCodes.NotFound));
            Assert.That(armed.IsArmed, Is.True, "un pool permet d'armer son datacenter");
            Assert.That(tasks.Select(t => t.TargetId).Distinct(), Is.SubsetOf(new[] { "5000", "5001", "5002" }));
            Assert.That(tasks.Any(t => t.TargetId == "5000"), Is.True);
            Assert.That((await client.GetAsync($"/api/datacenters/{_A.Id}/guests/5010")).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That((await client.GetAsync($"/api/datacenters/{_A.Id}/guests/5000/migration-plan")).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await client.GetAsync($"/api/datacenters/{_A.Id}/ceph/overview")).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden),
                "Ceph se lit avec le datacenter entier");
            Assert.That((await client.GetAsync($"/api/datacenters/{_A.Id}/nodes")).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden),
                "ni les nœuds ni le résumé Ceph de la fiche datacenter");
            Assert.That((await client.GetAsync($"/api/datacenters/{_A.Id}/tools/onboot/preview")).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    [Test]
    public async Task GuestTools_OnPoolAcme_ShouldShowAndLaunchOnItsVmsOnly()
    {
        // "VM object" tools reduced to their VMs, VM from elsewhere = nonexistent.
        var role = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles", new RoleUpsertRequest
        {
            Name = "Outils ACME", Description = "Configurer et déplacer les disques du pool acme", Functions = [Capabilities.VmConfig, Capabilities.VmDisks]
        });
        var user = await ActivateAsync("outils.acme", "Outils ACME");
        await GrantAsync(PrincipalType.User, user.Id, role.Id, ScopeType.Pool, $"{_A.Id}/acme", "pool acme (DC A)");
        int[] acme = [5000, 5001, 5002];
        var url = $"/api/datacenters/{_A.Id}/tools/disk-move/preview";
        var allSources = (await GetAsync<ToolPreviewDto>(_Admin, url)).Choices;
        var source = allSources[0];
        var whole = await GetAsync<ToolPreviewDto>(_Admin, $"{url}?choice={source}");
        var mine = await GetAsync<ToolPreviewDto>(user.Client, $"{url}?choice={source}");
        var sources = await GetAsync<ToolPreviewDto>(user.Client, url);
        async Task<HttpStatusCode> LaunchAsync(int vmId, string choice) => (await user.Client.PostAsJsonAsync($"/api/datacenters/{_A.Id}/tools/disk-move/apply",
            new ToolApplyRequest { Items = [new ToolTarget { VmId = vmId, Argument = "scsi0" }], Choice = choice })).StatusCode;

        Assert.Multiple(async () =>
        {
            Assert.That(whole.Items.Any(i => !acme.Contains(i.VmId)), Is.True, "l'aperçu complet a des VM d'autres pools");
            Assert.That(mine.Items.Select(i => (i.VmId, i.Argument)), Is.EqualTo(whole.Items.Where(i => acme.Contains(i.VmId)).Select(i => (i.VmId, i.Argument))));
            Assert.That(mine.Items, Is.Not.Empty);
            Assert.That(mine.Choices, Is.Empty, "aucun stockage cible hors de ses groupes d'objets");
            Assert.That(whole.Choices, Is.Not.Empty);
            Assert.That(sources.Choices, Is.SubsetOf(allSources), "sources : celles de ses disques");
            Assert.That(await LaunchAsync(5010, source), Is.EqualTo(HttpStatusCode.NotFound), "VM d'un autre pool : inconnue pour lui");
            Assert.That(await LaunchAsync(987654, source), Is.EqualTo(HttpStatusCode.NotFound), "même réponse qu'une VM inexistante");
            Assert.That(await LaunchAsync(5000, source), Is.EqualTo(HttpStatusCode.Forbidden), "stockage hors de ses groupes, revérifié au lancement");
            Assert.That((await user.Client.GetAsync($"/api/datacenters/{_A.Id}/tools/rebalance/preview")).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden),
                "outil d'infrastructure : jamais ouvert");
            Assert.That((await user.Client.GetAsync($"/api/datacenters/{_B.Id}/tools/disk-move/preview")).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        });
    }

    [Test]
    public async Task Datacenters_ShouldShowTheirConfigurationOnlyToWhoManagesThem()
    {
        var reader = await ActivateAsync("lecture.config", "Lecture Config");
        await GrantAsync(PrincipalType.User, reader.Id, Profiles.LectureInfra, ScopeType.Datacenter, _A.Id, _A.Name);
        var pool = await ActivateAsync("pool.config", "Pool Config");
        await GrantAsync(PrincipalType.User, pool.Id, Profiles.OperateurInfra, ScopeType.Pool, $"{_A.Id}/acme", "pool acme (DC A)");

        var admin = (await GetAsync<IReadOnlyList<DatacenterDto>>(_Admin, "/api/datacenters")).Single(d => d.Id == _A.Id);
        var whole = (await GetAsync<IReadOnlyList<DatacenterDto>>(reader.Client, "/api/datacenters")).Single();
        var partial = (await GetAsync<IReadOnlyList<DatacenterDto>>(pool.Client, "/api/datacenters")).Single();
        var partialOne = await GetAsync<DatacenterDto>(pool.Client, $"/api/datacenters/{_A.Id}");
        var partialOverview = await GetAsync<DatacenterOverviewDto>(pool.Client, $"/api/datacenters/{_A.Id}/overview");
        var wholeOverview = await GetAsync<DatacenterOverviewDto>(reader.Client, $"/api/datacenters/{_A.Id}/overview");

        Assert.Multiple(() =>
        {
            Assert.That(admin.TokenId, Is.EqualTo(ApiFactory.FakeToken), "la fonction Datacenters voit toute la configuration");
            Assert.That(whole is { TokenId: "", TlsFingerprint: null, TlsCaCertificate: null, FallbackUrls.Count: 0 }, Is.True);
            Assert.That(whole.ApiUrl, Is.EqualTo(_A.ApiUrl), "le lecteur du datacenter entier garde l'URL (liens vers Proxmox)");
            Assert.That(wholeOverview.Datacenter.ApiUrl, Is.EqualTo(_A.ApiUrl));
            Assert.That(wholeOverview.Datacenter.TokenId, Is.Empty);
            foreach (var shown in new[] { partial, partialOne, partialOverview.Datacenter })
            {
                Assert.That(shown is { ApiUrl: "", TokenId: "", TlsFingerprint: null, TlsCaCertificate: null, FallbackUrls.Count: 0, EntryPoints.Count: 0 },
                    Is.True, "un pool ne montre ni l'adresse ni la configuration du datacenter");
                Assert.That(shown.Name, Is.EqualTo(_A.Name));
            }
        });
    }

    [Test]
    public async Task Operation_WhenVmVisibleButFunctionMissing_ShouldAnswerForbiddenWithTheFunction()
    {
        var user = await ActivateAsync("mixte.acme", "Mixte ACME");
        await GrantAsync(PrincipalType.User, user.Id, Profiles.LectureInfra, ScopeType.Datacenter, _A.Id, _A.Name);
        await GrantAsync(PrincipalType.User, user.Id, Profiles.OperateurInfra, ScopeType.Pool, $"{_A.Id}/acme", "pool acme (DC A)");

        var outside = await user.Client.PostAsJsonAsync($"/api/datacenters/{_A.Id}/guests/5010/power", new PowerRequest { Action = PowerAction.Reboot });
        var body = await outside.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        var inside = await user.Client.PostAsJsonAsync($"/api/datacenters/{_A.Id}/guests/5002/power", new PowerRequest { Action = PowerAction.Reboot });
        var denied = await DeniedAsync("user:" + user.Id, 1);

        Assert.Multiple(() =>
        {
            Assert.That(outside.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(body!.Error!.Message, Does.Contain("Cycle de vie des VM"));
            Assert.That(inside.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(denied.Select(d => d.Details), Has.Some.Contains("Cycle de vie des VM"), "le refus est tracé dans l'audit");
        });
    }

    [Test]
    public async Task Operation_WhenVmOutsideEveryScope_ShouldAnswerNotFoundAndLeaveATraceInTheAudit()
    {
        var operatorUser = await ActivateAsync("operateur.trace", "Opérateur Trace");
        await GrantAsync(PrincipalType.User, operatorUser.Id, Profiles.OperateurInfra, ScopeType.Pool, $"{_A.Id}/acme", "pool acme (DC A)");

        var single = await operatorUser.Client.PostAsJsonAsync($"/api/datacenters/{_A.Id}/guests/5010/power", new PowerRequest { Action = PowerAction.Reboot });
        var bulk = await SendAsync<BulkPowerResult>(operatorUser.Client, HttpMethod.Post, "/api/guests/bulk-power", new BulkPowerRequest
        {
            Action = PowerAction.Start, Targets = [new GuestTarget { DatacenterId = _A.Id, VmId = 5020 }]
        });
        var read = await operatorUser.Client.GetAsync($"/api/datacenters/{_A.Id}/guests/5011");
        var denied = await DeniedAsync("user:" + operatorUser.Id, 2);

        Assert.Multiple(() =>
        {
            Assert.That(single.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "rien n'est révélé de la VM d'un autre pool");
            Assert.That(bulk.Items.Single().Success, Is.False);
            Assert.That(read.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(denied, Has.Count.EqualTo(2), "la tentative unitaire et la VM refusée de l'action groupée ; pas la simple lecture");
            Assert.That(denied.All(d => d is { Success: false, EntityType: AuditEntityTypes.Security }), Is.True);
            Assert.That(denied.Select(d => d.Details), Has.Some.Contains("hors du périmètre").And.Some.Contains("5020"));
        });
    }

    [Test]
    public async Task Refusals_ShouldEachBeAuditedOnceAsAccessDenied_ButNotALockedDatacenter()
    {
        var user = await ActivateAsync("refus.trace", "Refus Trace");
        await GrantAsync(PrincipalType.User, user.Id, Profiles.LectureInfra, ScopeType.Datacenter, _A.Id, _A.Name);
        await GrantAsync(PrincipalType.User, user.Id, Profiles.OperateurInfra, ScopeType.Pool, $"{_B.Id}/acme", "pool acme (DC B)");

        // Role missing: refused by authorization, before any controller.
        var role = await user.Client.PostAsJsonAsync("/api/datacenters", ApiFactory.FakeDatacenter("Refusé"));
        // Function missing on the VM (FunctionFilter, which traces it itself).
        var function = await user.Client.PostAsJsonAsync($"/api/datacenters/{_A.Id}/guests/5010/power", new PowerRequest { Action = PowerAction.Reboot });
        // Unarmed production datacenter: refusal of the operation, traced by it (not an access denied).
        var locked = await user.Client.PostAsJsonAsync($"/api/datacenters/{_B.Id}/guests/5000/power", new PowerRequest { Action = PowerAction.Reboot });
        var lockedBody = await locked.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        await DeniedAsync("user:" + user.Id, 2);
        await Task.Delay(300);
        var denied = await DeniedAsync("user:" + user.Id, 2);

        Assert.Multiple(() =>
        {
            Assert.That(role.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(function.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(locked.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(lockedBody!.Error!.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
            Assert.That(denied, Has.Count.EqualTo(2), "un refus de rôle et un refus de fonction, chacun une fois ; rien pour le datacenter verrouillé");
            Assert.That(denied.Count(d => d.EntityId == "POST /api/datacenters" && d.Details!.Contains("HTTP 403", StringComparison.Ordinal)), Is.EqualTo(1));
            Assert.That(denied.Count(d => d.Details!.Contains("Cycle de vie des VM", StringComparison.Ordinal)), Is.EqualTo(1));
        });
    }

    [Test]
    public async Task MigrationPlan_WhenReadingTheWholeDatacenter_ShouldStayReadableAsInV01()
    {
        var reader = await ActivateAsync("lecture.plan", "Lecture Plan");
        await GrantAsync(PrincipalType.User, reader.Id, Profiles.LectureInfra, ScopeType.Datacenter, _A.Id, _A.Name);
        var support = Client("entra-support-plan", "support.plan@example.com", [UserRoles.Support]);

        var plan = await GetAsync<MigrationPlanDto>(reader.Client, $"/api/datacenters/{_A.Id}/guests/5000/migration-plan");
        var supportPlan = await support.GetAsync($"/api/datacenters/{_B.Id}/guests/5000/migration-plan");
        var storages = await reader.Client.GetAsync($"/api/datacenters/{_A.Id}/guests/5000/disk-storages");
        var otherDatacenter = await reader.Client.GetAsync($"/api/datacenters/{_B.Id}/guests/5000/migration-plan");

        Assert.Multiple(() =>
        {
            Assert.That(plan.SourceNode, Is.Not.Empty, "le lecteur du datacenter entier en voit déjà les nœuds");
            Assert.That(supportPlan.StatusCode, Is.EqualTo(HttpStatusCode.OK), "rôle de base Support : il lit le plan");
            Assert.That(storages.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(otherDatacenter.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        });
    }

    [Test]
    public async Task BulkMigrationTargets_WhenMigratingOnAPoolOnly_ShouldGiveTheNodesForItsVmsOnly()
    {
        // The overview of a pool has no nodes: bulk migration reads its targets here, with the function on at least one ticked VM.
        var role = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles", new RoleUpsertRequest
        {
            Name = "Migration ACME", Description = "Migrer les VM du pool acme", Functions = [Capabilities.VmMigrate]
        });
        var user = await ActivateAsync("migration.acme", "Migration ACME");
        await GrantAsync(PrincipalType.User, user.Id, role.Id, ScopeType.Pool, $"{_A.Id}/acme", "pool acme (DC A)");
        var reader = await ActivateAsync("lecture.cibles", "Lecture Cibles");
        await GrantAsync(PrincipalType.User, reader.Id, Profiles.LectureInfra, ScopeType.Datacenter, _A.Id, _A.Name);

        var overview = await GetAsync<DatacenterOverviewDto>(user.Client, $"/api/datacenters/{_A.Id}/overview");
        var adminNodes = await GetAsync<DatacenterOverviewDto>(_Admin, $"/api/datacenters/{_A.Id}/overview");
        var targets = await GetAsync<IReadOnlyList<MigrationTargetNodeDto>>(user.Client,
            $"/api/guests/migration-targets?datacenterId={_A.Id}&vmIds=5000&vmIds=5010");
        var otherPool = await user.Client.GetAsync($"/api/guests/migration-targets?datacenterId={_A.Id}&vmIds=5010");
        var otherDatacenter = await user.Client.GetAsync($"/api/guests/migration-targets?datacenterId={_B.Id}&vmIds=5000");
        var empty = await user.Client.GetAsync($"/api/guests/migration-targets?datacenterId={_A.Id}");
        var readOnly = await reader.Client.GetAsync($"/api/guests/migration-targets?datacenterId={_A.Id}&vmIds=5000");

        Assert.Multiple(() =>
        {
            Assert.That(overview is { Partial: true, Nodes.Count: 0 }, Is.True);
            // Without a node in their scope, no target named (the migration takes "(auto)").
            Assert.That(targets, Is.Empty);
            Assert.That(adminNodes.Nodes, Is.Not.Empty);
            Assert.That(targets.All(n => n.MemTotal > 0), Is.True);
            Assert.That(otherPool.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "VM d'un autre pool : inconnue pour lui");
            Assert.That(otherDatacenter.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(empty.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(readOnly.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "la lecture seule ne migre pas");
        });
    }

    // ------------------------------------------------------------------------------------------- Pastilles de connexion

    [Test]
    public async Task Connectivity_WhenReadingTheInfrastructureWithoutPbs_ShouldHideThePbsPills()
    {
        var pbs = await SendAsync<DatacenterDto>(_Admin, HttpMethod.Post, "/api/pbs", ApiFactory.FakePbsServer("PBS pastilles"));
        try
        {
            var role = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles", new RoleUpsertRequest
            {
                Name = "Infrastructure sans PBS", Description = "Voir les datacenters, pas les PBS", Functions = [Capabilities.Infrastructure]
            });
            var infra = await ActivateAsync("infra.sans.pbs", "Infra Sans PBS");
            await GrantAsync(PrincipalType.User, infra.Id, role.Id);
            var reader = await ActivateAsync("lecture.pastilles", "Lecture Pastilles");
            await GrantAsync(PrincipalType.User, reader.Id, Profiles.LectureInfra);

            var withoutPbs = await GetAsync<IReadOnlyList<InfraStatusDto>>(infra.Client, "/api/connectivity");
            var withPbs = await GetAsync<IReadOnlyList<InfraStatusDto>>(reader.Client, "/api/connectivity");

            Assert.Multiple(() =>
            {
                Assert.That(withoutPbs.Select(s => s.Id), Does.Contain(_A.Id).And.Contain(_B.Id), "tous les datacenters : lecture sur « tout »");
                Assert.That(withoutPbs.Any(s => s.Kind == EndpointKind.Pbs), Is.False, "pas de pastille PBS sans « Voir les serveurs PBS »");
                Assert.That(withPbs.Select(s => s.Id), Does.Contain(pbs.Id));
            });
        }
        finally
        {
            await _Admin.DeleteAsync($"/api/pbs/{pbs.Id}");
        }
    }

    // ------------------------------------------------------------------------------------------- Pilotage

    [Test]
    public async Task PilotageCosts_WithoutSettingsManage_ShouldWriteThePilotageGroupOnly()
    {
        var role = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles", new RoleUpsertRequest
        {
            Name = "Contrôle de gestion", Description = "Régler les coûts du pilotage", Functions = [Capabilities.PilotageCosts]
        });
        var user = await ActivateAsync("controle.gestion", "Contrôle Gestion");
        await GrantAsync(PrincipalType.User, user.Id, role.Id);
        var ram = PilotageSettings.RamCostPerGbMonth.Key;
        var other = OperationsSettings.BulkMaxTargets.Key;

        var listed = await GetAsync<IReadOnlyList<SettingDto>>(user.Client, "/api/settings/pilotage");
        var saved = await SendAsync<SettingDto>(user.Client, HttpMethod.Put, $"/api/settings/pilotage/{ram}", new SettingUpdateRequest { Value = "3" });
        var refused = await user.Client.PutAsJsonAsync($"/api/settings/pilotage/{other}", new SettingUpdateRequest { Value = "40" });
        var refusal = await refused.Content.ReadFromJsonAsync<ApiResponse<SettingDto>>(ApiFactory.Json);
        var refusedReset = await user.Client.DeleteAsync($"/api/settings/pilotage/{other}");
        var unknown = await user.Client.PutAsJsonAsync("/api/settings/pilotage/pilotage.inconnu", new SettingUpdateRequest { Value = "1" });
        var general = await user.Client.GetAsync("/api/settings");
        var generalWrite = await user.Client.PutAsJsonAsync($"/api/settings/{ram}", new SettingUpdateRequest { Value = "4" });
        var reset = await SendAsync<SettingDto>(user.Client, HttpMethod.Delete, $"/api/settings/pilotage/{ram}", null);
        var all = await GetAsync<IReadOnlyList<SettingDto>>(_Admin, "/api/settings");

        Assert.Multiple(() =>
        {
            Assert.That(listed.Select(s => s.Group), Has.All.EqualTo(SettingGroups.Pilotage));
            Assert.That(listed.Select(s => s.Key), Does.Contain(ram).And.Contain(PilotageSettings.SnapshotRetentionDays.Key));
            Assert.That(saved is { Value: "3", Source: SettingSource.Saved }, Is.True);
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "une clé d'un autre groupe");
            Assert.That(refusal!.Error!.Message, Does.Contain(OperationsSettings.BulkMaxTargets.Label));
            Assert.That(refusedReset.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(unknown.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(general.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "« Régler les paramètres » reste nécessaire pour le reste");
            Assert.That(generalWrite.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(reset.Source, Is.Not.EqualTo(SettingSource.Saved));
            Assert.That(all.Single(s => s.Key == other).Source, Is.Not.EqualTo(SettingSource.Saved), "le paramètre refusé n'a pas bougé");
        });
    }

    // ------------------------------------------------------------------------------------------- Journal d'audit

    [Test]
    public async Task AuditDatacenters_WithAuditReadOnly_ShouldListTheJournalChoicesWithoutReadingTheInfrastructure()
    {
        await _Factory.Services.GetRequiredService<IAuditRepository>().InsertAsync(new AuditRecord
        {
            Timestamp = DateTimeOffset.UtcNow, UserId = "user:audit", UserEmail = "audit@example.com", Action = AuditActions.Start,
            EntityType = AuditEntityTypes.VirtualMachine, EntityId = "5000", DatacenterId = _A.Id, DatacenterName = _A.Name, Success = true
        }, CancellationToken.None);
        var role = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles",
            new RoleUpsertRequest { Name = "Lecture de l'audit seule", Description = "Lire l'audit", Functions = [Capabilities.AuditRead] });
        var auditor = await ActivateAsync("lecture.audit", "Lecture Audit");
        var other = await ActivateAsync("sans.audit", "Sans Audit");
        await GrantAsync(PrincipalType.User, auditor.Id, role.Id);
        await GrantAsync(PrincipalType.User, other.Id, Profiles.LectureInfra, ScopeType.Datacenter, _A.Id, _A.Name);

        var choices = await GetAsync<IReadOnlyList<AuditDatacenterDto>>(auditor.Client, "/api/audit/datacenters");
        var filtered = await GetAsync<AuditPage>(auditor.Client, $"/api/audit?datacenterIds={Uri.EscapeDataString(_A.Id)}&datacenterIds={Uri.EscapeDataString(_B.Id)}");

        Assert.Multiple(async () =>
        {
            Assert.That(choices.Where(c => c.Id == _A.Id).Select(c => c.Name), Is.EqualTo(new[] { _A.Name }));
            Assert.That(filtered.Items, Is.Not.Empty.And.All.Matches<AuditEntryDto>(e => e!.DatacenterId == _A.Id || e.DatacenterId == _B.Id));
            Assert.That((await auditor.Client.GetAsync("/api/datacenters")).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden),
                "la lecture de l'audit ne donne pas l'infrastructure");
            Assert.That((await other.Client.GetAsync("/api/audit/datacenters")).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden),
                "protégé comme la lecture de l'audit");
        });
    }

    [Test]
    public async Task SettingsManage_ShouldSeeAndWriteThePilotageGroupInTheAdministrationPage()
    {
        var role = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles", new RoleUpsertRequest
        {
            Name = "Réglages seuls", Description = "Régler les paramètres", Functions = [Capabilities.SettingsManage]
        });
        var user = await ActivateAsync("reglages.seuls", "Réglages Seuls");
        await GrantAsync(PrincipalType.User, user.Id, role.Id);
        var node = PilotageSettings.NodeRamGb.Key;

        var listed = await GetAsync<IReadOnlyList<SettingDto>>(user.Client, "/api/settings");
        var saved = await SendAsync<SettingDto>(user.Client, HttpMethod.Put, $"/api/settings/{node}", new SettingUpdateRequest { Value = "768" });
        var reset = await SendAsync<SettingDto>(user.Client, HttpMethod.Delete, $"/api/settings/{node}", null);

        Assert.Multiple(() =>
        {
            Assert.That(listed.Where(s => s.Group == SettingGroups.Pilotage).Select(s => s.Key),
                Is.EquivalentTo(SettingsCatalog.All.Where(d => d.Group == SettingGroups.Pilotage).Select(d => d.Key)),
                "tout le groupe Pilotage dans Administration › Paramètres");
            Assert.That(listed.Select(s => s.Group).Distinct(), Is.EquivalentTo(SettingGroups.All));
            Assert.That(saved is { Value: "768", Source: SettingSource.Saved }, Is.True);
            Assert.That(reset.Source, Is.EqualTo(SettingSource.Default));
        });
    }

    // ------------------------------------------------------------------------------------------- PBS tasks, Lab tasks

    [Test]
    public async Task PbsRoles_ShouldReadPbsTaskLogsAndStopThemWithOperatePbsOnly()
    {
        var server = await SendAsync<DatacenterDto>(_Admin, HttpMethod.Post, "/api/pbs", ApiFactory.FakePbsServer("PBS rôles"));
        var readRole = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles",
            new RoleUpsertRequest { Name = "Lecture PBS seule", Description = "Voir les serveurs PBS", Functions = [Capabilities.Pbs] });
        var operateRole = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles",
            new RoleUpsertRequest { Name = "Exploitation PBS seule", Description = "Opérer les serveurs PBS", Functions = [Capabilities.PbsOperate] });
        var reader = await ActivateAsync("lecteur.pbs", "Lecteur PBS");
        var operatorUser = await ActivateAsync("exploitant.pbs", "Exploitant PBS");
        await GrantAsync(PrincipalType.User, reader.Id, readRole.Id);
        await GrantAsync(PrincipalType.User, operatorUser.Id, operateRole.Id);

        var gc = await SendAsync<OperationResult>(operatorUser.Client, HttpMethod.Post, $"/api/pbs/{server.Id}/datastores/backups/gc", null);
        var task = $"datacenterId={server.Id}&upid={Uri.EscapeDataString(gc.Upid!)}";
        var listed = await GetAsync<IReadOnlyList<TaskDto>>(reader.Client, $"/api/pbs/{server.Id}/tasks");
        var log = await GetAsync<TaskLogDto>(reader.Client, $"/api/tasks/log?{task}");
        var readerStop = await reader.Client.DeleteAsync($"/api/tasks?{task}");
        await SendAsync<OperationResult>(operatorUser.Client, HttpMethod.Delete, $"/api/tasks?{task}", null);
        var stopped = await GetAsync<TaskLogDto>(operatorUser.Client, $"/api/tasks/log?{task}");
        // Task of a datacenter: refused before any read in Proxmox.
        var pveTask = $"datacenterId={_A.Id}&upid={Uri.EscapeDataString("UPID:pve-node-01:0000AAAA:0000BBBB:6A000000:qmstart:5000:root@pam:")}";
        var pveLog = await operatorUser.Client.GetAsync($"/api/tasks/log?{pveTask}");
        var pveStop = await operatorUser.Client.DeleteAsync($"/api/tasks?{pveTask}");
        var audit = await GetAsync<AuditPage>(_Admin, $"/api/audit?action={AuditActions.StopTask}");

        Assert.Multiple(() =>
        {
            Assert.That(gc.Task?.EndpointKind, Is.EqualTo(EndpointKind.Pbs), "tâche suivie d'un PBS");
            Assert.That(listed.Where(t => t.Upid == gc.Upid).Select(t => t.EndpointKind), Is.EqualTo(new[] { EndpointKind.Pbs }));
            Assert.That(log.State, Is.EqualTo(TaskState.Running), "« Voir les serveurs PBS » lit le journal d'une tâche PBS");
            Assert.That(readerStop.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "l'arrêt demande « Opérer les serveurs PBS »");
            Assert.That(stopped.State, Is.EqualTo(TaskState.Error));
            Assert.That(stopped.ExitStatus, Is.EqualTo("task aborted"));
            Assert.That(pveLog.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "les droits PBS ne donnent rien sur les datacenters");
            Assert.That(pveStop.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(audit.Items.Where(i => i.EntityId == gc.Upid).Select(i => i.Success), Is.EqualTo(new[] { true }));
        });
    }

    // ------------------------------------------------------------------------------------------- Jobs

    [Test]
    public async Task CancelJob_WhenTheLauncherHasNoStopFunction_ShouldStillInterruptHisOwnJobButNotAnothers()
    {
        var role = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles", new RoleUpsertRequest
        {
            Name = "Outils sans interrompre", Description = "Lancer les outils, sans la fonction Interrompre", Functions = [Capabilities.Tools]
        });
        var launcher = await ActivateAsync("outils.lanceur", "Outils Lanceur");
        await GrantAsync(PrincipalType.User, launcher.Id, role.Id, ScopeType.Datacenter, _A.Id, _A.Name);
        var mine = await StartReturnJobAsync(launcher.Client);
        // One mass action at a time per cluster: the other's job is an ordinary job (starting a VM).
        var others = await SendAsync<JobDto>(_Admin, HttpMethod.Post, "/api/guests/bulk-power-job",
            new BulkPowerRequest { Action = PowerAction.Start, Targets = [new GuestTarget { DatacenterId = _A.Id, VmId = 5000 }] });

        var own = await launcher.Client.PostAsync($"/api/jobs/{mine.Id}/cancel", null);
        var foreign = await launcher.Client.PostAsync($"/api/jobs/{others.Id}/cancel", null);
        var denied = await DeniedAsync("user:" + launcher.Id, 1);

        Assert.Multiple(() =>
        {
            Assert.That(own.StatusCode, Is.EqualTo(HttpStatusCode.OK), "le lanceur peut toujours interrompre son job, même sans « Interrompre »");
            Assert.That(foreign.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "le job d'un autre demande la fonction « Interrompre »");
            Assert.That(denied.Any(d => d is { EntityType: AuditEntityTypes.Job, Success: false } && d.EntityId == others.Id), Is.True, "refus tracé");
        });
    }

    [Test]
    public async Task LaboProfile_ShouldFollowItsOwnTasksAndReadTheirLogOnly()
    {
        var developer = await ActivateAsync("dev.taches", "Dev Tâches");
        await GrantAsync(PrincipalType.User, developer.Id, Profiles.Developpeur, ScopeType.Labo);
        var mine = (await SendAsync<OperationResult>(_Admin, HttpMethod.Post, $"/api/datacenters/{_A.Id}/guests/5001/power",
            new PowerRequest { Action = PowerAction.Reboot })).Task!;
        // Task of another person: refused before any read in Proxmox.
        var other = $"UPID:{mine.Node}:0000AAAA:0000BBBB:6A000000:qmstart:5000:root@pam:";
        // Task started for this person (what a Lab operation does): tracked under their name.
        using (var scope = _Factory.Services.CreateScope())
        {
            var endpoint = (await scope.ServiceProvider.GetRequiredService<IEndpointResolver>().FindAsync(_A.Id, CancellationToken.None))!;
            await _Factory.Services.GetRequiredService<ITaskTracker>()
                .TrackAsync(endpoint, mine.Upid, "Démarrer ab-test-1", new AppUser("user:" + developer.Id, "dev.taches", [], null, null));
        }

        var tracked = await GetAsync<IReadOnlyList<TaskDto>>(developer.Client, "/api/tasks/tracked");
        var log = await developer.Client.GetAsync($"/api/tasks/log?datacenterId={_A.Id}&upid={Uri.EscapeDataString(mine.Upid)}");
        var otherLog = await developer.Client.GetAsync($"/api/tasks/log?datacenterId={_A.Id}&upid={Uri.EscapeDataString(other)}");
        var recent = await developer.Client.GetAsync("/api/tasks");
        var stop = await developer.Client.DeleteAsync($"/api/tasks?datacenterId={_A.Id}&upid={Uri.EscapeDataString(mine.Upid)}");

        Assert.Multiple(() =>
        {
            Assert.That(tracked.Select(t => t.Upid), Is.EqualTo(new[] { mine.Upid }), "ses tâches seulement");
            Assert.That(log.StatusCode, Is.EqualTo(HttpStatusCode.OK), "le journal de sa tâche (bandeau des tâches)");
            Assert.That(otherLog.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "datacenter hors de son périmètre");
            Assert.That(recent.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "la liste des tâches reste à l'infrastructure");
            Assert.That(stop.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    [Test]
    public async Task JobActions_OutsideTheScopeOfTheJob_ShouldBeRefusedAndTracedOrHidden()
    {
        // "Done" / "Skip" follow the job's tool: "Tools" for a Bring back, on the job's datacenter; a step's output is read like the job.
        var role = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles", new RoleUpsertRequest
        {
            Name = "Outils seuls", Description = "Valider les actions manuelles d'un Ramener", Functions = [Capabilities.Tools]
        });
        var outsider = await ActivateAsync("maintenance.b", "Maintenance B");
        await GrantAsync(PrincipalType.User, outsider.Id, role.Id, ScopeType.Datacenter, _B.Id, _B.Name);
        var insider = await ActivateAsync("maintenance.a", "Maintenance A");
        await GrantAsync(PrincipalType.User, insider.Id, role.Id, ScopeType.Datacenter, _A.Id, _A.Name);
        var job = await StartReturnJobAsync(_Admin);
        var done = new JobManualRequest { Resolution = JobManualResolution.Done };

        var manual = await outsider.Client.PostAsJsonAsync($"/api/jobs/{job.Id}/steps/0/manual", done, ApiFactory.Json);
        var output = await outsider.Client.GetAsync($"/api/jobs/{job.Id}/steps/0/output");
        var insiderManual = await insider.Client.PostAsJsonAsync($"/api/jobs/{job.Id}/steps/0/manual", done, ApiFactory.Json);
        var insiderOutput = await insider.Client.GetAsync($"/api/jobs/{job.Id}/steps/0/output");
        var denied = await DeniedAsync("user:" + outsider.Id, 1);

        Assert.Multiple(() =>
        {
            Assert.That(manual.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "hors de son périmètre");
            Assert.That(denied.Any(d => d is { EntityType: AuditEntityTypes.Job, Success: false } && d.EntityId == job.Id), Is.True, "refus tracé");
            Assert.That(output.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "un job qu'il ne voit pas n'existe pas pour lui");
            Assert.That(insiderManual.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "dans son périmètre : l'étape n'attend simplement rien");
            Assert.That(insiderOutput.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    /// <summary>"Role" filter of the journal: the roles granted or removed, without searching in the detail.</summary>
    [Test]
    public async Task Audit_WhenFilteredByRole_ShouldListOnlyThatRoleGivenOrRemoved()
    {
        var user = await ActivateAsync("filtre.role", "Filtre Rôle");
        await GrantAsync(PrincipalType.User, user.Id, Profiles.Direction);
        var given = await GrantAsync(PrincipalType.User, user.Id, Profiles.LectureInfra);
        await SendAsync<RevokeResultDto>(_Admin, HttpMethod.Delete, $"/api/rights/assignments/{given.Id}", null);

        var audit = await GetAsync<AuditPage>(_Admin, $"/api/audit?roles={Profiles.LectureInfra}");

        var mine = audit.Items.Where(i => i.EntityId == user.Id).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(mine.Select(i => i.Action), Is.EquivalentTo(new[] { AuditActions.RightGrant, AuditActions.RightRevoke }));
            Assert.That(audit.Items.All(i => i.Action is AuditActions.RightGrant or AuditActions.RightRevoke), Is.True);
        });
    }

    // ------------------------------------------------------------------------------------------- View as

    [Test]
    public async Task ViewAs_WhenStartedAndStopped_ShouldBeAudited()
    {
        var user = await ActivateAsync("vue.par.admin", "Vue Par Admin");

        var started = await SendAsync<EffectiveAccessDto>(_Admin, HttpMethod.Post, $"/api/rights/view-as/user:{user.Id}", null);
        await SendAsync<bool>(_Admin, HttpMethod.Delete, $"/api/rights/view-as/user:{user.Id}", null);
        var audit = await GetAsync<AuditPage>(_Admin, $"/api/audit?entityType={AuditEntityTypes.User}");

        Assert.Multiple(() =>
        {
            Assert.That(started is { ViewAs: true, DisplayName: "Vue Par Admin" }, Is.True);
            Assert.That(audit.Items.Where(i => i.EntityId == $"user:{user.Id}").Select(i => i.Action),
                Is.SupersetOf(new[] { AuditActions.ViewAsStart, AuditActions.ViewAsStop }));
        });
    }

    [Test]
    public async Task ViewAs_WhenGivenAlone_ShouldListAccountsAndViewAsButChangeNothing()
    {
        var role = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles", new RoleUpsertRequest
        {
            Name = "Voir comme seul", Description = "Support : regarder ce que voit une personne", Functions = [Capabilities.ViewAs]
        });
        var viewer = await ActivateAsync("voir.comme.seul", "Voir Comme Seul");
        var seen = await ActivateAsync("vue.par.support", "Vue Par Support");
        await GrantAsync(PrincipalType.User, viewer.Id, role.Id);

        var users = await GetAsync<IReadOnlyList<UserDto>>(viewer.Client, "/api/rights/users");
        var started = await SendAsync<EffectiveAccessDto>(viewer.Client, HttpMethod.Post, $"/api/rights/view-as/user:{seen.Id}", null);
        await SendAsync<bool>(viewer.Client, HttpMethod.Delete, $"/api/rights/view-as/user:{seen.Id}", null);

        Assert.Multiple(async () =>
        {
            Assert.That(users.Select(u => u.Login), Does.Contain("vue.par.support"));
            Assert.That(started.ViewAs, Is.True);
            Assert.That((await viewer.Client.GetAsync("/api/rights/groups")).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await viewer.Client.GetAsync("/api/rights/assignments")).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await viewer.Client.PostAsJsonAsync("/api/rights/users", new UserUpsertRequest { Login = "intrus", DisplayName = "Intrus" }))
                .StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "lecture seule : aucun compte créé");
        });
    }

    [Test]
    public async Task Hub_WhenViewingAs_ShouldConnectAndPushOnlyWhatTheViewedPersonSees()
    {
        var seen = await ActivateAsync("vue.par.le.hub", "Vue Par Le Hub");
        await GrantAsync(PrincipalType.User, seen.Id, Profiles.LectureInfra, ScopeType.Datacenter, _B.Id, _B.Name);
        var adminToken = Token("local:admin", "admin", [UserRoles.DevOps]);

        HubConnection Connect(string? viewAs, ConcurrentQueue<JobDto> jobs)
        {
            var hub = new HubConnectionBuilder()
                .WithUrl(new Uri(_Admin.BaseAddress!, HubMethods.HubPath), options =>
                {
                    options.HttpMessageHandlerFactory = _ => _Factory.Server.CreateHandler();
                    options.Transports = HttpTransportType.LongPolling;
                    options.AccessTokenProvider = () => Task.FromResult<string?>(adminToken);
                    if (viewAs is not null)
                        options.Headers["X-Wilco-View-As"] = viewAs;
                })
                .Build();
            hub.On<JobDto>(HubMethods.JobUpdated, jobs.Enqueue);
            return hub;
        }

        var own = new ConcurrentQueue<JobDto>();
        var viewed = new ConcurrentQueue<JobDto>();
        await using var adminHub = Connect(null, own);
        await using var viewAsHub = Connect("user:" + seen.Id, viewed);
        await adminHub.StartAsync();
        string? refused = null;
        try
        {
            await viewAsHub.StartAsync();
        }
        catch (HttpRequestException ex)
        {
            refused = ex.Message;
        }

        // Admin's job on datacenter A, which the viewed person (read on B only) does not see.
        var job = await StartReturnJobAsync(_Admin);
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline && !own.Any(j => j.Id == job.Id))
            await Task.Delay(100);
        await Task.Delay(500);
        var audit = await GetAsync<AuditPage>(_Admin, $"/api/audit?action={AuditActions.AccessDenied}&user={Uri.EscapeDataString("local:admin")}");

        Assert.Multiple(() =>
        {
            Assert.That(refused, Is.Null, "la connexion en Voir comme est acceptée");
            Assert.That(viewAsHub.State, Is.EqualTo(HubConnectionState.Connected));
            Assert.That(own.Any(j => j.Id == job.Id), Is.True, "l'admin suit son job");
            Assert.That(viewed.Any(j => j.Id == job.Id), Is.False, "rien de l'admin n'arrive à la connexion Voir comme");
            Assert.That(audit.Items.Any(i => i.EntityId.Contains(HubMethods.HubPath, StringComparison.Ordinal)), Is.False, "aucun refus du hub tracé");
        });
    }

    [Test]
    public async Task MeExplain_WhenViewingAsWithoutManagingRights_ShouldBeForbidden()
    {
        var role = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles", new RoleUpsertRequest
        {
            Name = "Voir comme et rien d'autre", Description = "Regarder ce que voit une personne", Functions = [Capabilities.ViewAs]
        });
        var viewer = await ActivateAsync("voir.comme.explique", "Voir Comme Explique");
        var seen = await ActivateAsync("vue.expliquee", "Vue Expliquee");
        await GrantAsync(PrincipalType.User, seen.Id, Profiles.LectureInfra);
        await GrantAsync(PrincipalType.User, viewer.Id, role.Id);

        HttpRequestMessage Explain()
        {
            var request = new HttpRequestMessage(HttpMethod.Get, "/api/me/explain");
            request.Headers.Add("X-Wilco-View-As", "user:" + seen.Id);
            return request;
        }

        using var byViewer = Explain();
        using var byAdmin = Explain();
        var viewerResponse = await viewer.Client.SendAsync(byViewer);
        var adminResponse = await _Admin.SendAsync(byAdmin);
        var own = await viewer.Client.GetAsync("/api/me/explain");

        Assert.Multiple(() =>
        {
            Assert.That(viewerResponse.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "l'explication d'un autre demande la gestion des droits");
            Assert.That(adminResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(own.StatusCode, Is.EqualTo(HttpStatusCode.OK), "la sienne reste lisible");
        });
    }

    [Test]
    public async Task LegacyRoles_ShouldMapToTheirClosestBuiltInRoles()
    {
        var support = Client("entra-support", "support@example.com", [UserRoles.Support]);
        var proxmox = Client("entra-proxmox", "proxmox@example.com", [UserRoles.Proxmox]);

        var supportAccess = await GetAsync<EffectiveAccessDto>(support, "/api/me/access");
        var proxmoxAccess = await GetAsync<EffectiveAccessDto>(proxmox, "/api/me/access");

        Assert.Multiple(async () =>
        {
            Assert.That(supportAccess.Profiles, Is.EqualTo(new[] { Profiles.LectureInfra }));
            Assert.That(supportAccess.Spaces, Is.EqualTo(new[] { Spaces.Infrastructure }));
            Assert.That(proxmoxAccess.Profiles, Is.EqualTo(new[] { FunctionCatalog.LegacyProxmoxRole }));
            Assert.That(proxmoxAccess.RoleNames[FunctionCatalog.LegacyProxmoxRole], Is.EqualTo(Messages.Roles_LegacyProxmox));
            Assert.That(proxmoxAccess.Grants.Select(g => g.Capability), Does.Contain(Capabilities.VmMigrate), "le rôle de base permet de migrer");
            Assert.That((await support.GetAsync("/api/datacenters")).StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await support.PostAsJsonAsync($"/api/datacenters/{_A.Id}/guests/5000/power", new PowerRequest { Action = PowerAction.Reboot }))
                .StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    [Test]
    public async Task LegacySupport_WhenLectureInfraIsModified_ShouldLoseWhatTheRoleLost()
    {
        var support = Client("entra-support-modifie", "support.modifie@example.com", [UserRoles.Support]);
        await SendAsync<RoleDto>(_Admin, HttpMethod.Put, $"/api/rights/roles/{Profiles.LectureInfra}", new RoleUpsertRequest
        {
            Name = Messages.Profile_LectureInfra, Description = "Lecture sans les PBS", Functions = [Capabilities.Infrastructure]
        });
        try
        {
            var pbs = await support.GetAsync("/api/pbs");
            var datacenters = await support.GetAsync("/api/datacenters");
            var denied = await DeniedAsync("entra-support-modifie", 1);

            Assert.Multiple(() =>
            {
                Assert.That(pbs.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "« Lecture infra » n'a plus les PBS");
                Assert.That(datacenters.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                // The raw "Support" claim still passes the ReadPbs role set, but the function is checked against the effective
                // rights (those of the modified built-in role): refusal traced with the missing function.
                Assert.That(denied.Single().Details, Does.Contain(FunctionCatalog.Find(Capabilities.Pbs)!.Label));
            });
        }
        finally
        {
            await SendAsync<RoleDto>(_Admin, HttpMethod.Post, $"/api/rights/roles/{Profiles.LectureInfra}/reset", null);
        }
    }

    // ------------------------------------------------------------------------------------------- Outils

    private sealed record LocalUser(string Id, HttpClient Client);

    /// <summary>Account from the Permissions page, temporary password already replaced: its rights are active.</summary>
    private async Task<LocalUser> ActivateAsync(string login, string name)
    {
        var created = await SendAsync<TemporaryPasswordDto>(_Admin, HttpMethod.Post, "/api/rights/users", new UserUpsertRequest { Login = login, DisplayName = name });
        var client = Client("user:" + created.User.Id, login, []);
        await SendAsync<bool>(client, HttpMethod.Post, "/api/me/password", new PasswordChangeRequest { CurrentPassword = created.Password, NewPassword = NewPassword });
        return new LocalUser(created.User.Id, client);
    }

    private async Task<AssignmentDto> GrantAsync(PrincipalType type, string id, string role, ScopeType scope = ScopeType.All, string? scopeId = null,
        string? label = null) =>
        await _Factory.GrantAsync(_Admin, new AssignmentRequest
        {
            PrincipalType = type, PrincipalId = id, Profile = role, ScopeType = scope, ScopeId = scopeId, ScopeLabel = label
        });

    /// <summary>Access refusals traced for this person (the audit of a refusal is written after the answer: read again up to <paramref name="expected" />).</summary>
    private async Task<IReadOnlyList<AuditEntryDto>> DeniedAsync(string userId, int expected)
    {
        for (var attempt = 0;; attempt++)
        {
            var page = await GetAsync<AuditPage>(_Admin, $"/api/audit?action={AuditActions.AccessDenied}&user={Uri.EscapeDataString(userId)}");
            if (page.Items.Count >= expected || attempt >= 50)
                return page.Items;
            await Task.Delay(100);
        }
    }

    /// <summary>Short job on the test datacenter: "Bring back" with nothing to bring back (a step that says so).</summary>
    private Task<JobDto> StartReturnJobAsync(HttpClient client) =>
        SendAsync<JobDto>(client, HttpMethod.Post, $"/api/datacenters/{_A.Id}/tools/{ToolIds.ReturnGuests}/apply",
            new ToolApplyRequest { Choice = "pve-node-01", Items = [new ToolTarget { VmId = 5000 }] });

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

    private static async Task<T> GetAsync<T>(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, $"{url} : {(int)response.StatusCode} {body?.Error?.Message}");
        return body!.Data!;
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
