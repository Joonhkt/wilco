using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Ceiling of "Permissions and accounts": a blocked person counts with their rights outside Blocked (password, leaving a
///     blocked group, blocked group deleted or linked elsewhere); an imported schedule belongs to whoever imports; linking a group to a
///     client's portal requires the Clients functions of that client.
/// </summary>
[TestFixture]
public sealed class RightsCeilingBlockedIntegrationTests
{
    private const string NewPassword = "Bleu-Horizon-2026";
    private static readonly System.Text.Json.JsonSerializerOptions _Web = new(System.Text.Json.JsonSerializerDefaults.Web);
    private static readonly byte[] _Key = RandomNumberGenerator.GetBytes(48);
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
        _ManagerRole = (await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles",
            new RoleUpsertRequest { Name = "Gestion des droits seule", Functions = [Capabilities.RightsManage] })).Id;
        _Manager = await ActivateAsync("cd.gestion", "Gestionnaire");
        await GrantAsync(PrincipalType.User, _Manager.Id, _ManagerRole);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Admin.Dispose();
        _Clients.ForEach(c => c.Dispose());
        await _Factory.DisposeAsync();
    }

    private async Task<int> GrantsOfAsync(string userId) =>
        (await SendAsync<EffectiveAccessDto>(_Admin, HttpMethod.Get, "/api/rights/access/user:" + userId, null)).Grants.Count;

    /// <summary>Blocked group G holding victim V (Développeur via a direct right). Returns (G, V).</summary>
    private async Task<(GroupDto Group, LocalUser Victim)> BlockedGroupAsync(string tag, string? role = null)
    {
        var victim = await ActivateAsync("cd.v" + tag, "Victime " + tag);
        await GrantAsync(PrincipalType.User, victim.Id, role ?? Profiles.Developpeur);
        var group = await SendAsync<GroupDto>(_Admin, HttpMethod.Post, "/api/rights/groups", new GroupUpsertRequest { Name = "CD bloqués " + tag });
        await GrantAsync(PrincipalType.Group, group.Id, Profiles.Bloque);
        await SendAsync<GroupDto>(_Admin, HttpMethod.Put, $"/api/rights/groups/{group.Id}/members", new GroupMembersRequest { UserIds = [victim.Id] });
        return (group, victim);
    }

    [Test]
    public async Task RevokeBlock_WhenManagerLacksMemberRights_ShouldBeForbidden()
    {
        var (group, victim) = await BlockedGroupAsync("c");
        var assignments = await SendAsync<IReadOnlyList<AssignmentDto>>(_Admin, HttpMethod.Get, "/api/rights/assignments", null);
        var block = assignments.First(a => a.PrincipalId == group.Id && a.Profile == Profiles.Bloque);
        var before = await GrantsOfAsync(victim.Id);
        var response = await _Manager.Client.DeleteAsync($"/api/rights/assignments/{block.Id}");
        TestContext.Out.WriteLine($"control revoke Bloqué: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()} victimGrantsBefore={before}");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }

    [Test]
    public async Task SetMembers_WhenManagerRemovesPersonFromBlockedGroup_ShouldBeForbidden()
    {
        var (group, victim) = await BlockedGroupAsync("m");
        var before = await GrantsOfAsync(victim.Id);
        var response = await _Manager.Client.PutAsJsonAsync($"/api/rights/groups/{group.Id}/members", new GroupMembersRequest { UserIds = [] });
        var after = await GrantsOfAsync(victim.Id);
        TestContext.Out.WriteLine($"members [] by manager: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()} victimGrants {before} -> {after}");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), $"victim unblocked: grants {before} -> {after}");
    }

    [Test]
    public async Task DeleteGroup_WhenGroupIsBlockedAndManagerLacksMemberRights_ShouldBeForbidden()
    {
        var (group, victim) = await BlockedGroupAsync("d");
        var before = await GrantsOfAsync(victim.Id);
        var response = await _Manager.Client.DeleteAsync($"/api/rights/groups/{group.Id}");
        var after = await GrantsOfAsync(victim.Id);
        TestContext.Out.WriteLine($"delete blocked group by manager: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()} victimGrants {before} -> {after}");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), $"victim unblocked: grants {before} -> {after}");
    }

    [Test]
    public async Task PasswordReset_WhenPersonIsBlockedThroughGroup_ShouldBeForbidden()
    {
        var (_, victim) = await BlockedGroupAsync("p");
        var response = await _Manager.Client.PostAsync($"/api/rights/users/{victim.Id}/password-reset", null);
        TestContext.Out.WriteLine($"password reset of blocked dev by manager: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }

    [Test]
    public async Task PasswordResetThenUnblock_WhenManagerChainsThem_ShouldNeverGiveStrongerRights()
    {
        var (group, victim) = await BlockedGroupAsync("x", Profiles.OperateurInfra);
        var reset = await _Manager.Client.PostAsync($"/api/rights/users/{victim.Id}/password-reset", null);
        Assert.That(reset.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "reset of a blocked operator by a rights manager");
        var temp = (await reset.Content.ReadFromJsonAsync<ApiResponse<TemporaryPasswordDto>>(ApiFactory.Json))?.Data?.Password ?? "";
        var unblock = await _Manager.Client.PutAsJsonAsync($"/api/rights/groups/{group.Id}/members", new GroupMembersRequest { UserIds = [] });
        using var web = _Factory.CreateClient();
        web.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token("service:web", "web", [UserRoles.WilcoWeb]));
        var login = await web.PostAsJsonAsync("/api/auth/local/verify", new LocalLoginRequest { Login = "cd.vx", Password = temp });
        using var asVictim = _Factory.CreateClient();
        asVictim.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token("user:" + victim.Id, "cd.vx", []));
        var change = await asVictim.PostAsJsonAsync("/api/me/password", new PasswordChangeRequest { CurrentPassword = temp, NewPassword = "Rouge-Couchant-2026" });
        var me = await SendAsync<EffectiveAccessDto>(asVictim, HttpMethod.Get, "/api/me/access", null);
        var mgr = await SendAsync<EffectiveAccessDto>(_Manager.Client, HttpMethod.Get, "/api/me/access", null);
        var extra = me.Grants.Select(g => g.Capability).Except(mgr.Grants.Select(g => g.Capability)).Distinct().ToList();
        TestContext.Out.WriteLine($"chain: reset {(int)reset.StatusCode}, unblock {(int)unblock.StatusCode}, login verify {(int)login.StatusCode}, pw change {(int)change.StatusCode}; victim functions the manager lacks: {string.Join(",", extra)}");
        Assert.That(extra, Is.Empty, "manager, knowing the victim's password, now acts with functions he does not hold");
    }

    [Test]
    public async Task UpdateGroup_WhenManagerRelinksBlockedGroup_ShouldBeForbidden()
    {
        var contexts = _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();
        await using (var db = await contexts.CreateDbContextAsync())
        {
            db.ExternalPeople.Add(new ExternalPersonRow { Id = "cd-ext-1", Source = "entra", Login = "ext1@x", DisplayName = "Ext Un", GroupKeys = ["0b6a1c2e-1111-4a4a-9b9b-000000000001"],
                FirstLoginAt = DateTimeOffset.UtcNow, LastLoginAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }
        await GrantAsync(PrincipalType.User, "cd-ext-1", Profiles.Developpeur);
        var group = await SendAsync<GroupDto>(_Admin, HttpMethod.Post, "/api/rights/groups", new GroupUpsertRequest { Name = "CD bloqués entra", EntraGroupId = "0b6a1c2e-1111-4a4a-9b9b-000000000001" });
        await GrantAsync(PrincipalType.Group, group.Id, Profiles.Bloque);
        var before = (await SendAsync<EffectiveAccessDto>(_Admin, HttpMethod.Get, "/api/rights/access/cd-ext-1", null)).Grants.Count;
        var response = await _Manager.Client.PutAsJsonAsync($"/api/rights/groups/{group.Id}", new GroupUpsertRequest { Name = "CD bloqués entra", EntraGroupId = "0b6a1c2e-2222-4a4a-9b9b-000000000002" });
        var after = (await SendAsync<EffectiveAccessDto>(_Admin, HttpMethod.Get, "/api/rights/access/cd-ext-1", null)).Grants.Count;
        TestContext.Out.WriteLine($"entra relink of blocked group by manager: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()} extGrants {before} -> {after}");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), $"external person unblocked: grants {before} -> {after}");
    }

    [Test]
    public async Task ClientGroupLink_WhenManagerHasNoClientFunction_ShouldBeForbidden()
    {
        var dcs = await SendAsync<IReadOnlyList<DatacenterDto>>(_Admin, HttpMethod.Get, "/api/datacenters", null);
        var contexts = _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();
        await using (var db = await contexts.CreateDbContextAsync())
        {
            db.Clients.Add(new ClientRow { Code = "acmecd", Name = "Acme CD", DatacenterId = dcs[0].Id, Pool = "acme" });
            await db.SaveChangesAsync();
        }
        var response = await _Manager.Client.PostAsJsonAsync("/api/rights/client-groups", new ClientDirectoryLinkRequest
        {
            GroupId = "0b6a1c2e-3333-4a4a-9b9b-000000000003", GroupName = "Acme ops", Role = PortalRole.Exploitation, ScopeType = PortalScopeType.Client, ScopeCode = "acmecd"
        });
        var mgr = await SendAsync<EffectiveAccessDto>(_Manager.Client, HttpMethod.Get, "/api/me/access", null);
        TestContext.Out.WriteLine($"client portal link by manager: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()} managerFunctions={string.Join(",", mgr.Grants.Select(g => g.Capability).Distinct())}");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }

    [Test]
    public async Task SetMembers_WhenManagerJoinsOperatorGroup_ShouldBeForbidden()
    {
        var group = await SendAsync<GroupDto>(_Admin, HttpMethod.Post, "/api/rights/groups", new GroupUpsertRequest { Name = "CD opérateurs" });
        await GrantAsync(PrincipalType.Group, group.Id, Profiles.OperateurInfra);
        var response = await _Manager.Client.PutAsJsonAsync($"/api/rights/groups/{group.Id}/members", new GroupMembersRequest { UserIds = [_Manager.Id] });
        TestContext.Out.WriteLine($"control self-join operator group: {(int)response.StatusCode}");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }

    [Test]
    public async Task ImportSchedules_WhenFileNamesAnotherOwner_ShouldBeOwnedByImporter()
    {
        var role = (await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles",
            new RoleUpsertRequest { Name = "CD transfert seul", Functions = [Capabilities.ConfigurationTransfer] })).Id;
        var t = await ActivateAsync("cd.transfert", "Transfert");
        await GrantAsync(PrincipalType.User, t.Id, role);
        var op = await ActivateAsync("cd.op", "Opérateur");
        await GrantAsync(PrincipalType.User, op.Id, Profiles.OperateurInfra);
        var dcs = await SendAsync<IReadOnlyList<DatacenterDto>>(_Admin, HttpMethod.Get, "/api/datacenters", null);
        var json = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
        var contexts = _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();
        await using (var db = await contexts.CreateDbContextAsync())
        {
            db.ActionSchedules.Add(new ActionScheduleRow
            {
                DatacenterId = dcs[0].Id, Name = "CD mine", VmIdsJson = "[100]", StepsJson = "[]", WhenJson = "{}", Active = false,
                CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow, UserId = "user:" + t.Id, UserEmail = "cd.transfert", UserRolesJson = "[]",
                AccessJson = System.Text.Json.JsonSerializer.Serialize(new Wilco.Api.Auth.AccessInputs("user:" + t.Id, "cd.transfert", [], []), _Web)
            });
            await db.SaveChangesAsync();
        }
        var export = await SendAsync<ConfigurationExportDto>(t.Client, HttpMethod.Post, "/api/configuration/export",
            new ConfigurationExportRequest { Parts = ["programmations"], Secrets = ConfigurationSecrets.Excluded });
        var bytes = Convert.FromBase64String(export.ContentBase64);
        using var buffer = new MemoryStream();
        buffer.Write(bytes);
        using (var zip = new System.IO.Compression.ZipArchive(buffer, System.IO.Compression.ZipArchiveMode.Update, leaveOpen: true))
        {
            var entry = zip.Entries.First(e => e.FullName.Contains("programmations", StringComparison.Ordinal));
            string text;
            using (var r = new StreamReader(entry.Open())) text = r.ReadToEnd();
            TestContext.Out.WriteLine("exported part (cut): " + text[..Math.Min(text.Length, 300)]);
            var forged = text.Replace("user:" + t.Id, "user:" + op.Id, StringComparison.Ordinal).Replace("CD mine", "CD forged", StringComparison.Ordinal)
                .Replace("tokenRoles\\\":[]", "tokenRoles\\\":[\\\"DevOps\\\"]", StringComparison.Ordinal)
                .Replace("\"UserRolesJson\": \"[]\"", "\"UserRolesJson\": \"[\\\"DevOps\\\"]\"", StringComparison.Ordinal);
            entry.Delete();
            using var w = new StreamWriter(zip.CreateEntry(entry.FullName).Open());
            w.Write(forged);
        }
        var modes = new Dictionary<string, ConfigurationImportMode> { ["programmations"] = ConfigurationImportMode.Replace };
        var content = Convert.ToBase64String(buffer.ToArray());
        var verify = await t.Client.PostAsJsonAsync("/api/configuration/verifier", new ConfigurationImportRequest { ContentBase64 = content, Modes = modes });
        var vbody = await verify.Content.ReadFromJsonAsync<ApiResponse<ConfigurationImportReportDto>>(ApiFactory.Json);
        var import = await t.Client.PostAsJsonAsync("/api/configuration/importer",
            new ConfigurationImportRequest { ContentBase64 = content, Modes = modes, VerificationToken = vbody?.Data?.VerificationToken });
        TestContext.Out.WriteLine($"verify {(int)verify.StatusCode} {vbody?.Error?.Message}; import {(int)import.StatusCode} {await import.Content.ReadAsStringAsync()}");
        await using (var db = await contexts.CreateDbContextAsync())
        {
            foreach (var row in db.ActionSchedules.AsNoTracking().ToList())
                TestContext.Out.WriteLine($"schedule in db: name={row.Name} userId={row.UserId} access={row.AccessJson}");
            var opAccess = await SendAsync<EffectiveAccessDto>(_Admin, HttpMethod.Get, "/api/rights/access/user:" + op.Id, null);
            TestContext.Out.WriteLine("forged principal functions: " + string.Join(",", opAccess.Grants.Select(g => g.Capability).Distinct()));
            Assert.That(db.ActionSchedules.AsNoTracking().AsEnumerable().Any(s => s.UserId == "user:" + op.Id || s.AccessJson.Contains(op.Id, StringComparison.Ordinal) || s.UserRolesJson.Contains("DevOps", StringComparison.Ordinal)), Is.False,
                "transfer-only user planted a schedule that runs as another person with more rights");
            Assert.That(db.ActionSchedules.Single(s => s.Name == "CD forged").UserId, Is.EqualTo("user:" + t.Id), "imported schedule belongs to the importer");
        }
    }

    [Test]
    public async Task ImportSchedules_WhenFileCarriesPbsArmed_ShouldClearIt()
    {
        var dcs = await SendAsync<IReadOnlyList<DatacenterDto>>(_Admin, HttpMethod.Get, "/api/datacenters", null);
        var contexts = _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();
        await using (var db = await contexts.CreateDbContextAsync())
        {
            db.ActionSchedules.Add(new ActionScheduleRow
            {
                DatacenterId = dcs[0].Id, Name = "PF1B armed", VmIdsJson = "[100]", StepsJson = "[]", WhenJson = "{}", Active = false, PbsArmed = true,
                CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow, UserId = "user:other", UserEmail = "other", UserRolesJson = "[]",
                AccessJson = System.Text.Json.JsonSerializer.Serialize(new Wilco.Api.Auth.AccessInputs("user:other", "other", [], []), _Web)
            });
            await db.SaveChangesAsync();
        }
        var export = await SendAsync<ConfigurationExportDto>(_Admin, HttpMethod.Post, "/api/configuration/export",
            new ConfigurationExportRequest { Parts = ["programmations"], Secrets = ConfigurationSecrets.Excluded });
        using var buffer = new MemoryStream();
        buffer.Write(Convert.FromBase64String(export.ContentBase64));
        using (var zip = new System.IO.Compression.ZipArchive(buffer, System.IO.Compression.ZipArchiveMode.Update, leaveOpen: true))
        {
            var entry = zip.Entries.First(e => e.FullName.Contains("programmations", StringComparison.Ordinal));
            string text;
            using (var r = new StreamReader(entry.Open())) text = r.ReadToEnd();
            entry.Delete();
            using var w = new StreamWriter(zip.CreateEntry(entry.FullName).Open());
            w.Write(text.Replace("PF1B armed", "PF1B imported", StringComparison.Ordinal));
        }
        var modes = new Dictionary<string, ConfigurationImportMode> { ["programmations"] = ConfigurationImportMode.Replace };
        var content = Convert.ToBase64String(buffer.ToArray());
        var verify = await _Admin.PostAsJsonAsync("/api/configuration/verifier", new ConfigurationImportRequest { ContentBase64 = content, Modes = modes });
        var vbody = await verify.Content.ReadFromJsonAsync<ApiResponse<ConfigurationImportReportDto>>(ApiFactory.Json);
        var import = await _Admin.PostAsJsonAsync("/api/configuration/importer",
            new ConfigurationImportRequest { ContentBase64 = content, Modes = modes, VerificationToken = vbody?.Data?.VerificationToken });
        TestContext.Out.WriteLine($"verify {(int)verify.StatusCode}; import {(int)import.StatusCode}");
        Assert.That(import.IsSuccessStatusCode, Is.True, await import.Content.ReadAsStringAsync());
        await using (var db = await contexts.CreateDbContextAsync())
        {
                Assert.That(db.ActionSchedules.AsNoTracking().Single(s => s.Name == "PF1B imported").PbsArmed, Is.False, "imported schedule must be re-armed by the importer");
            // Row imported by the admin (its roles): removed so as not to skew the other import tests of the class.
            await db.ActionSchedules.Where(s => s.Name.StartsWith("PF1B ")).ExecuteDeleteAsync();
        }
    }

    [Test]
    public async Task ClientGroupLink_WhenManagerHoldsClientFunctions_ShouldLink()
    {
        var dcs = await SendAsync<IReadOnlyList<DatacenterDto>>(_Admin, HttpMethod.Get, "/api/datacenters", null);
        var contexts = _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();
        await using (var db = await contexts.CreateDbContextAsync())
        {
            db.Clients.Add(new ClientRow { Code = "betacd", Name = "Beta CD", DatacenterId = dcs[0].Id, Pool = "beta" });
            await db.SaveChangesAsync();
        }
        var role = (await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles",
            new RoleUpsertRequest { Name = "CD clients", Functions = [Capabilities.ClientsView, Capabilities.ClientsOperate] })).Id;
        var holder = await ActivateAsync("cd.clients", "Gestion clients");
        // Second rights manager: only a confirmation from another admin would grant it through the API, the database is enough here.
        foreach (var profile in new[] { _ManagerRole, role })
            await _Factory.SeedLegacyAssignmentAsync(new AssignmentRequest { PrincipalType = PrincipalType.User, PrincipalId = holder.Id, Profile = profile });
        var response = await holder.Client.PostAsJsonAsync("/api/rights/client-groups", new ClientDirectoryLinkRequest
        {
            GroupId = "0b6a1c2e-4444-4a4a-9b9b-000000000004", GroupName = "Beta ops", Role = PortalRole.Exploitation, ScopeType = PortalScopeType.Client, ScopeCode = "betacd"
        });
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
    }

    [TestCase("pf1bp")]
    [TestCase("PF1BP")]
    public async Task PartnerGroupLink_WhenManagerHasNoFunctionOnItsClients_ShouldBeForbiddenWhateverTheCase(string code)
    {
        await PortalPartnerAsync("pf1b.lier");
        var response = await _Manager.Client.PostAsJsonAsync("/api/rights/client-groups", new ClientDirectoryLinkRequest
        {
            GroupId = "0b6a1c2e-5555-4a4a-9b9b-00000000000" + (code == "PF1BP" ? "1" : "2"), GroupName = "PF1B ops", Role = PortalRole.Exploitation, ScopeType = PortalScopeType.Partner, ScopeCode = code
        });
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), await response.Content.ReadAsStringAsync());
    }

    /// <summary>Partner "pf1bp" (client pf1ba attached) linked to the portal by "pf1b.lier", which only holds the client functions on pf1ba.</summary>
    private async Task<IDbContextFactory<WilcoDbContext>> PortalPartnerAsync(string linker)
    {
        var dcs = await SendAsync<IReadOnlyList<DatacenterDto>>(_Admin, HttpMethod.Get, "/api/datacenters", null);
        var contexts = _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();
        await using var db = await contexts.CreateDbContextAsync();
        if (!await db.Partners.AnyAsync(p => p.Code == "pf1bp"))
        {
            db.Clients.AddRange(new ClientRow { Code = "pf1ba", Name = "PF1B A", DatacenterId = dcs[0].Id, Pool = "pf1ba" },
                new ClientRow { Code = "pf1bb", Name = "PF1B B", DatacenterId = dcs[0].Id, Pool = "pf1bb" });
            db.Partners.Add(new PartnerRow { Code = "pf1bp", Name = "PF1B partenaire", CreatedAt = DateTimeOffset.UtcNow, CreatedBy = "test" });
            db.ClientPartners.Add(new ClientPartnerRow { ClientCode = "pf1ba", PartnerCode = "pf1bp", AttachedAt = DateTimeOffset.UtcNow, AttachedBy = "test" });
            db.ClientDirectoryGroups.Add(new ClientDirectoryGroupRow
            {
                GroupId = "0b6a1c2e-4444-4a4a-9b9b-0000000000f1", Role = (int)PortalRole.Exploitation, ScopeType = (int)PortalScopeType.Partner, ScopeCode = "pf1bp",
                UpdatedAt = DateTimeOffset.UtcNow, UpdatedBy = linker
            });
            await db.SaveChangesAsync();
        }
        return contexts;
    }

    [Test]
    public async Task PartnerAttach_WhenPartnerIsLinkedToPortalAndCallerLacksClientRights_ShouldBeForbidden()
    {
        await PortalPartnerAsync("pf1b.lier");
        var role = (await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles",
            new RoleUpsertRequest { Name = "PF1B registre seul", Functions = [Capabilities.ClientsRegistry] })).Id;
        var registry = await ActivateAsync("pf1b.registre", "Registre");
        await GrantAsync(PrincipalType.User, registry.Id, role);
        var response = await registry.Client.PostAsJsonAsync("/api/clients-registry/partners/pf1bp/clients", new PartnerAttachRequest { Clients = ["pf1bb"] });
        var body = await response.Content.ReadAsStringAsync();
        TestContext.Out.WriteLine($"attach by registry-only: {(int)response.StatusCode} {body}");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), body);
        Assert.That(body, Does.Contain("PF1B B"), "message names the client");
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        Assert.That(await db.ClientPartners.AnyAsync(l => l.ClientCode == "pf1bb" && l.PartnerCode == "pf1bp"), Is.False, "refused attach leaves nothing");
    }

    [Test]
    public async Task PortalAccess_WhenClientAttachedLaterToLinkedPartner_ShouldOnlyGiveWhatLinkerHoldsNow()
    {
        var linker = await ActivateAsync("pf1b.lier", "Lieur");
        await PortalPartnerAsync("pf1b.lier");
        var role = (await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles",
            new RoleUpsertRequest { Name = "PF1B clients", Functions = [Capabilities.ClientsView, Capabilities.ClientsOperate] })).Id;
        await _Factory.SeedLegacyAssignmentAsync(new AssignmentRequest
            { PrincipalType = PrincipalType.User, PrincipalId = linker.Id, Profile = role, ScopeType = ScopeType.Client, ScopeId = "pf1ba" });
        var attach = await _Admin.PostAsJsonAsync("/api/clients-registry/partners/pf1bp/clients", new PartnerAttachRequest { Clients = ["pf1bb"] });
        Assert.That(attach.StatusCode, Is.EqualTo(HttpStatusCode.OK), await attach.Content.ReadAsStringAsync());
        var acces = (await _Factory.Services.GetRequiredService<Wilco.Api.Portail.Annuaire.IClientDirectoryGroups>().AccesAsync(CancellationToken.None))
            .Where(a => a.Groupe == "0b6a1c2e-4444-4a4a-9b9b-0000000000f1").Select(a => a.Client).ToList();
        TestContext.Out.WriteLine("portal clients of the partner link: " + string.Join(",", acces));
        Assert.That(acces, Is.EquivalentTo(new[] { "pf1ba" }), "client attached later is not opened beyond the linker's current rights");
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
