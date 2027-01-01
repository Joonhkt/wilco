using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Resources;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Scopes: a person limited to datacenter A is refused on datacenter B, accepted on their own;
///     a function that only makes sense on "all" (muting vulnerabilities) is refused to whoever only has it on one datacenter.
/// </summary>
[TestFixture]
public sealed class ScopeFixesIntegrationTests
{
    private const string NewPassword = "Bleu-Horizon-2026";
    private const int VmId = 5000;
    private static readonly byte[] _Key = RandomNumberGenerator.GetBytes(48);
    private readonly List<HttpClient> _Clients = [];
    private ApiFactory _Factory = null!;
    private HttpClient _Admin = null!;
    private DatacenterDto _A = null!;
    private DatacenterDto _B = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Authentication:Mode"] = "Local",
            ["Authentication:LocalSigningKey"] = Convert.ToBase64String(_Key),
            ["Authentication:ReservedLogins"] = "admin",
            ["Wilco:ModulesOpen"] = "true"
        });
        await _Factory.InitializeFakePveAsync(o => o with { Seed = FakePveState.MetzSeed });
        _Admin = Client("local:admin", "admin", [UserRoles.DevOps]);
        _A = await SendAsync<DatacenterDto>(_Admin, HttpMethod.Post, "/api/datacenters", ApiFactory.FakeDatacenter("DC A", DatacenterProtection.Test));
        _B = await SendAsync<DatacenterDto>(_Admin, HttpMethod.Post, "/api/datacenters", ApiFactory.FakeDatacenter("DC B", DatacenterProtection.Test));
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Admin.Dispose();
        _Clients.ForEach(c => c.Dispose());
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task GuestTaskPage_WhenAPackageUpdateFailedWithoutProxmoxTask_ShouldListItOnlyForWhoReadsTheJournal()
    {
        // The failed package update (no Proxmox task) stays in the Tasks tab, as in "Its life"; the row
        // comes from the journal, so only with the right to read it.
        await _Factory.Services.GetRequiredService<IAuditRepository>().InsertAsync(new AuditRecord
        {
            Timestamp = DateTimeOffset.UtcNow.AddMinutes(-1), UserId = "user:operator", UserEmail = "alice@example.com", Action = AuditActions.GuestPackages,
            EntityType = AuditEntityTypes.VirtualMachine, EntityId = VmId.ToString(System.Globalization.CultureInfo.InvariantCulture), DatacenterId = _A.Id,
            DatacenterName = _A.Name, Success = false, Details = "Dépôts injoignables"
        }, CancellationToken.None);
        var reader = await PersonAsync("taches-journal", (ScopeType.Datacenter, _A, [Capabilities.Infrastructure]), (ScopeType.All, null, [Capabilities.AuditRead]));
        var blind = await PersonAsync("taches-sans-journal", (ScopeType.Datacenter, _A, [Capabilities.Infrastructure]));

        var seen = await GetAsync<TaskPageDto>(reader, $"/api/tasks/guests/{_A.Id}/{VmId}");
        var hidden = await GetAsync<TaskPageDto>(blind, $"/api/tasks/guests/{_A.Id}/{VmId}");

        Assert.Multiple(() =>
        {
            var line = seen.Tasks.SingleOrDefault(t => t.Upid.StartsWith(global::Entities.Services.GuestLifeStoryRules.WilcoOnlyPrefix, StringComparison.Ordinal));
            Assert.That(line, Is.Not.Null, "la ligne de wilco est listée");
            Assert.That((line?.State, line?.ExitStatus, line?.IsLocal), Is.EqualTo(((TaskState?)TaskState.Error, "Dépôts injoignables", (bool?)true)));
            Assert.That(hidden.Tasks.Any(t => t.Upid.StartsWith(global::Entities.Services.GuestLifeStoryRules.WilcoOnlyPrefix, StringComparison.Ordinal)), Is.False,
                "sans droit de lire le journal : rien de lui");
        });
    }

    // One route for every kind: the right to link a module, and that of the form of this very server.
    [Test]
    public async Task PlaceLink_WhenTheRightIsThatOfAnotherServer_ShouldBeRefused()
    {
        var configurer = await PersonAsync("link-docker", (ScopeType.Datacenter, _A, [Capabilities.Infrastructure, Capabilities.VmConfig]), (ScopeType.Datacenter, _B, [Capabilities.Infrastructure]),
            (ScopeType.All, null, [Capabilities.SettingsManage]));
        var servers = await PersonAsync("link-pbs", (ScopeType.All, null, [Capabilities.Datacenters, Capabilities.SettingsManage]));
        var integrations = await PersonAsync("link-proxy", (ScopeType.All, null, [Capabilities.IntegrationsManage, Capabilities.SettingsManage]));
        var settings = await PersonAsync("link-settings", (ScopeType.All, null, [Capabilities.SettingsManage]));
        var forms = await PersonAsync("link-forms", (ScopeType.All, null, [Capabilities.VmConfig, Capabilities.Datacenters, Capabilities.IntegrationsManage]));
        var (hostA, hostB) = ($"{_A.Id}/{VmId}", $"{_B.Id}/{VmId}");

        Assert.Multiple(async () =>
        {
            Assert.That(await PassingAsync(configurer), Is.EqualTo(new[] { "docker " + hostA }));
            Assert.That(await PassingAsync(servers), Is.EqualTo(new[] { "pbs nowhere", "other nowhere" }));
            Assert.That(await PassingAsync(integrations), Is.EqualTo(new[] { "haproxy nowhere", "traefik nowhere" }));
            Assert.That(await PassingAsync(settings), Is.Empty);
            Assert.That(await PassingAsync(forms), Is.Empty);
            Assert.That((await PassingAsync(_Admin)).Count, Is.EqualTo(6));
        });

        async Task<List<string>> PassingAsync(HttpClient person)
        {
            var passing = new List<string>();
            foreach (var (kind, record) in new[] { ("docker", hostA), ("docker", hostB), ("pbs", "nowhere"), ("haproxy", "nowhere"), ("traefik", "nowhere"), ("other", "nowhere") })
            {
                using var answer = await person.PostAsJsonAsync("/api/modules/places/link", new ModulePlaceLinkRequest { Kind = kind, Record = record, Place = "none" }, ApiFactory.Json);
                Assert.That(answer.IsSuccessStatusCode, Is.False);
                // Of a datacenter that this person does not see, nothing is said.
                var said = (await answer.Content.ReadFromJsonAsync<ApiResponse<ModulePlaceLinkedDto>>(ApiFactory.Json))!.Error!.Message;
                if (answer.StatusCode != HttpStatusCode.Forbidden && said != string.Format(CultureInfo.InvariantCulture, Messages.Error_Datacenter_NotFound, record.Split('/')[0]))
                    passing.Add($"{kind} {record}");
            }

            return passing;
        }
    }

    private static Task<T> GetAsync<T>(HttpClient client, string url) => client.GetDataAsync<T>(url);

    [Test]
    public async Task ContainerOptions_WhenFeaturesAreWrittenAsRootByTheKey_ShouldAlsoNeedTheNodeMaintenanceFunction()
    {
        // keyctl, fuse and NFS go through the maintenance SSH key (root): "Node maintenance" on top of
        // "VM configuration"; the token (nesting of an unprivileged container) keeps "VM configuration" only.
        const int ctId = 9811;
        var node = (await GetAsync<DashboardDto>(_Admin, $"/api/dashboard?datacenterId={_A.Id}")).Guests[0].Node;
        _Factory.FakePveState.CreateContainer(node, ctId, new Dictionary<string, string>
        {
            ["ostemplate"] = "local:vztmpl/debian-12-standard_12.7-1_amd64.tar.zst", ["hostname"] = "ct-droits", ["rootfs"] = "local-lvm:4", ["memory"] = "512"
        });
        _Factory.Services.GetRequiredService<IInventoryService>().Invalidate(_A.Id);
        var ct = (await GetAsync<DashboardDto>(_Admin, $"/api/dashboard?datacenterId={_A.Id}")).Guests.First(g => g.VmId == ctId);
        var fake = _Factory.FakePveState.Guest(ct.Node, "lxc", ct.VmId);
        fake.Lock = null;
        var saved = new Dictionary<string, string>(fake.Config);
        var url = $"/api/datacenters/{_A.Id}/guests/{ct.VmId}/container/options";
        var configurer = await PersonAsync("ct-config", (ScopeType.Datacenter, _A, [Capabilities.Infrastructure, Capabilities.VmConfig]));
        var maintainer = await PersonAsync("ct-maint", (ScopeType.Datacenter, _A, [Capabilities.Infrastructure, Capabilities.VmConfig, Capabilities.NodesMaintenance]));
        try
        {
            fake.Config.Remove("unprivileged");
            fake.Config.Remove("features");
            var rootOnly = new UpdateContainerOptionsRequest { Features = ["keyctl"] };
            var without = await configurer.PutAsJsonAsync(url, rootOnly, ApiFactory.Json);
            var withoutBody = await without.Content.ReadAsStringAsync();
            var detailWithout = await GetAsync<GuestDetailDto>(configurer, $"/api/datacenters/{_A.Id}/guests/{ct.VmId}");
            var detailWith = await GetAsync<GuestDetailDto>(maintainer, $"/api/datacenters/{_A.Id}/guests/{ct.VmId}");
            var with = await maintainer.PutAsJsonAsync(url, rootOnly, ApiFactory.Json);
            var withBody = await with.Content.ReadAsStringAsync();
            fake.Config["unprivileged"] = "1";
            var byToken = await configurer.PutAsJsonAsync(url, new UpdateContainerOptionsRequest { Features = ["nesting"] }, ApiFactory.Json);
            var audit = await _Admin.GetStringAsync($"/api/audit?action={AuditActions.ContainerOptions}&datacenterId={_A.Id}");

            Assert.Multiple(() =>
            {
                Assert.That(without.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), withoutBody);
                Assert.That(withoutBody, Does.Contain("keyctl").And.Contain("Maintenance des nœuds"), "la raison est dite");
                Assert.That(fake.Config.ContainsKey("features") && fake.Config["features"].Contains("keyctl", StringComparison.Ordinal), Is.False, "rien d'écrit");
                Assert.That(detailWithout.Container?.RootAllowed, Is.False, "la fenêtre le sait");
                Assert.That(detailWith.Container?.RootAllowed, Is.True);
                Assert.That(with.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), withBody);
                Assert.That(withBody, Does.Contain("clé SSH"), "avec le droit, on passe au contrôle de la clé (non jointe ici)");
                Assert.That(byToken.StatusCode, Is.EqualTo(HttpStatusCode.OK), "le chemin du jeton ne demande pas la fonction");
                Assert.That(audit, Does.Contain(AuditActions.ContainerOptions), "le refus est audité");
            });
        }
        finally
        {
            fake.Config.Clear();
            foreach (var (key, value) in saved)
                fake.Config[key] = value;
            fake.Pending.Clear();
        }
    }

    [Test]
    public async Task PbsGuestBackups_WhenPbsIsOnEverythingButTheVmsOnlyOnDatacenterA_ShouldHideDatacenterB()
    {
        var person = await PersonAsync("s3", (ScopeType.All, null, [Capabilities.Pbs]), (ScopeType.Datacenter, _A, [Capabilities.Infrastructure]));

        var other = await person.GetAsync($"/api/datacenters/{_B.Id}/guests/{VmId}/pbs-backups");
        var own = await person.GetAsync($"/api/datacenters/{_A.Id}/guests/{VmId}/pbs-backups");

        Assert.Multiple(async () =>
        {
            Assert.That(other.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(own.StatusCode, Is.EqualTo(HttpStatusCode.OK), await own.Content.ReadAsStringAsync());
        });
    }

    [Test]
    public async Task LoadCpuTarget_WhenTheDatacentersFunctionIsOnDatacenterA_ShouldRefuseDatacenterB()
    {
        // The function is only granted on "all"; the datacenter check of the route closes the door if it were one day granted elsewhere.
        var limited = await PersonAsync("s4a", (ScopeType.Datacenter, _A, [Capabilities.Datacenters, Capabilities.Infrastructure]));
        var person = await PersonAsync("s4b", (ScopeType.All, null, [Capabilities.Datacenters, Capabilities.Infrastructure]));
        var request = new LoadCpuTargetRequest { Model = "EPYC 9354", Cores = 32, Threads = 64 };
        var inventory = _Factory.Services.GetRequiredService<IInventoryService>();
        var node = (await inventory.GetNodesAsync(await inventory.GetDatacenterAsync(_A.Id, CancellationToken.None), CancellationToken.None))[0].Name;

        var other = await limited.PutAsJsonAsync($"/api/reports/load/{_B.Id}/targets/{node}", request, ApiFactory.Json);
        var own = await person.PutAsJsonAsync($"/api/reports/load/{_A.Id}/targets/{node}", request, ApiFactory.Json);
        var check = typeof(Wilco.Api.Controllers.LoadCapacityPlanController).GetCustomAttributes(typeof(Wilco.Api.Auth.FunctionAttribute), false).OfType<Wilco.Api.Auth.FunctionAttribute>().Single().Check;

        Assert.Multiple(async () =>
        {
            Assert.That(check, Is.EqualTo(Wilco.Api.Auth.FunctionCheck.Datacenter));
            Assert.That(other.StatusCode, Is.AnyOf(HttpStatusCode.Forbidden, HttpStatusCode.NotFound));
            Assert.That(own.StatusCode, Is.EqualTo(HttpStatusCode.OK), await own.Content.ReadAsStringAsync());
        });
    }

    [Test]
    public async Task VulnerabilityMute_WhenTheConfigurationFunctionIsOnlyOnOneDatacenter_ShouldBeForbiddenButAllowedOnEverything()
    {
        var limited = await PersonAsync("s5a", (ScopeType.Datacenter, _A, [Capabilities.VmConfig, Capabilities.Infrastructure]));
        var everywhere = await PersonAsync("s5b", (ScopeType.All, null, [Capabilities.VmConfig, Capabilities.Infrastructure]));
        var request = new VulnerabilityMuteRequest
        {
            Value = "CVE-2024-0001", Reason = "Corrigé par le pare-feu", ReviewOn = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30))
        };

        var refused = await limited.PostAsJsonAsync("/api/vulnerabilities/mutes", request, ApiFactory.Json);
        var accepted = await everywhere.PostAsJsonAsync("/api/vulnerabilities/mutes", request, ApiFactory.Json);

        Assert.Multiple(async () =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(accepted.StatusCode, Is.EqualTo(HttpStatusCode.OK), await accepted.Content.ReadAsStringAsync());
        });
    }

    [Test]
    public async Task PackagesSnapshots_WhenTheDeleteFunctionIsMissing_ShouldRefuseTheDeletionAndTheAutomaticOne()
    {
        var taker = await PersonAsync("s6a", (ScopeType.Datacenter, _A, [Capabilities.Infrastructure, Capabilities.VmConfig, Capabilities.VmSnapshots]));
        var remover = await PersonAsync("s6b", (ScopeType.Datacenter, _A,
            [Capabilities.Infrastructure, Capabilities.VmConfig, Capabilities.VmSnapshots, Capabilities.VmSnapshotsDelete]));
        var automatic = new GuestPackagesRequest
        {
            Targets = [new GuestTarget { DatacenterId = _A.Id, VmId = VmId }], Snapshot = true, AutoDelete = SnapshotAutoDelete.Now
        };

        var deleteRefused = await taker.PostAsync("/api/guest-packages/jobs/inconnu/snapshots/delete", null);
        var deleteAllowed = await remover.PostAsync("/api/guest-packages/jobs/inconnu/snapshots/delete", null);
        var autoRefused = await taker.PostAsJsonAsync("/api/guest-packages", automatic, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(deleteRefused.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "bouton du bilan");
            Assert.That(deleteAllowed.StatusCode, Is.Not.EqualTo(HttpStatusCode.Forbidden), "fonction présente : job inconnu");
            Assert.That(autoRefused.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "suppression automatique");
        });
    }

    [Test]
    public async Task MigrateAndMoveDisks_WhenSnapshotsAreToDeleteWithoutTheDeleteFunction_ShouldBeForbidden()
    {
        string[] functions = [Capabilities.Infrastructure, Capabilities.VmMigrate, Capabilities.VmDisks];
        var mover = await PersonAsync("s7a", (ScopeType.Datacenter, _A, functions));
        var remover = await PersonAsync("s7b", (ScopeType.Datacenter, _A, [.. functions, Capabilities.VmSnapshotsDelete]));
        var request = new MigrateRequest { TargetNode = "metz-pve-02", DeleteSnapshots = ["avant-maj"] };
        var url = $"/api/datacenters/{_A.Id}/guests/{VmId}/migrate-and-move-disks";

        var refused = await mover.PostAsJsonAsync(url, request, ApiFactory.Json);
        var allowed = await remover.PostAsJsonAsync(url, request, ApiFactory.Json);

        Assert.Multiple(async () =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(allowed.StatusCode, Is.Not.EqualTo(HttpStatusCode.Forbidden), await allowed.Content.ReadAsStringAsync());
        });
    }

    [Test]
    public async Task AdminInfraOnDatacenterA_WhenActingOnAOnBAndOnGlobalPages_ShouldOnlyActOnA()
    {
        var created = await SendAsync<TemporaryPasswordDto>(_Admin, HttpMethod.Post, "/api/rights/users", new UserUpsertRequest { Login = "adm-a", DisplayName = "adm-a" });
        var admin = Client("user:" + created.User.Id, "adm-a", []);
        await SendAsync<bool>(admin, HttpMethod.Post, "/api/me/password", new PasswordChangeRequest { CurrentPassword = created.Password, NewPassword = NewPassword });
        var assignment = await SendAsync<AssignmentDto>(_Admin, HttpMethod.Post, "/api/rights/assignments", new AssignmentRequest
        {
            PrincipalType = PrincipalType.User, PrincipalId = created.User.Id, Profile = Profiles.AdminInfra, ScopeType = ScopeType.Group,
            ScopeId = ObjectGroupRules.BuiltInId(_A.Id), ScopeLabel = _A.Name
        });

        var ownIsos = await admin.GetAsync($"/api/datacenters/{_A.Id}/isos");
        var ownHa = await admin.GetAsync($"/api/datacenters/{_A.Id}/cluster-config/ha");
        var otherIsos = await admin.GetAsync($"/api/datacenters/{_B.Id}/isos");
        var otherHa = await admin.GetAsync($"/api/datacenters/{_B.Id}/cluster-config/ha");
        var rights = await admin.GetAsync("/api/rights/users");
        var settings = await admin.GetAsync("/api/settings");
        var certificates = await admin.GetAsync("/api/certificates");
        var datacenters = await admin.PostAsJsonAsync("/api/datacenters", ApiFactory.FakeDatacenter("DC C", DatacenterProtection.Test), ApiFactory.Json);
        var access = await SendAsync<EffectiveAccessDto>(admin, HttpMethod.Get, "/api/me/access", null);

        Assert.Multiple(async () =>
        {
            Assert.That(assignment.ScopeType, Is.EqualTo(ScopeType.Group), "le datacenter par son groupe d'office");
            Assert.That(ownIsos.StatusCode, Is.EqualTo(HttpStatusCode.OK), await ownIsos.Content.ReadAsStringAsync());
            Assert.That(ownHa.StatusCode, Is.EqualTo(HttpStatusCode.OK), await ownHa.Content.ReadAsStringAsync());
            Assert.That(otherIsos.StatusCode, Is.AnyOf(HttpStatusCode.Forbidden, HttpStatusCode.NotFound));
            Assert.That(otherHa.StatusCode, Is.AnyOf(HttpStatusCode.Forbidden, HttpStatusCode.NotFound));
            Assert.That(rights.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "Droits et comptes");
            Assert.That(settings.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "Paramètres");
            Assert.That(certificates.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "Certificats");
            Assert.That(datacenters.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "Datacenters");
            Assert.That(access.Roles, Does.Not.Contain(UserRoles.DevOps));
            Assert.That(access.Grants.All(g => g.ScopeType == ScopeType.Datacenter && g.ScopeId == _A.Id), Is.True);
        });
    }

    [Test]
    public async Task AdminInfraOnDatacenter_WhenTheOnlyAdminOnEverythingIsBlocked_ShouldNotCountAsAnotherAdmin()
    {
        // The last admin (Rights and accounts on "all") never gets blocked: an Admin infra of one datacenter does not count as a second one.
        var root = await SendAsync<TemporaryPasswordDto>(_Admin, HttpMethod.Post, "/api/rights/users", new UserUpsertRequest { Login = "adm-root", DisplayName = "adm-root" });
        var local = await SendAsync<TemporaryPasswordDto>(_Admin, HttpMethod.Post, "/api/rights/users", new UserUpsertRequest { Login = "adm-b", DisplayName = "adm-b" });
        await SendAsync<AssignmentDto>(_Admin, HttpMethod.Post, "/api/rights/assignments", new AssignmentRequest
        {
            PrincipalType = PrincipalType.User, PrincipalId = root.User.Id, Profile = Profiles.AdminInfra, ScopeType = ScopeType.All
        });
        await SendAsync<AssignmentDto>(_Admin, HttpMethod.Post, "/api/rights/assignments", new AssignmentRequest
        {
            PrincipalType = PrincipalType.User, PrincipalId = local.User.Id, Profile = Profiles.AdminInfra, ScopeType = ScopeType.Group,
            ScopeId = ObjectGroupRules.BuiltInId(_B.Id), ScopeLabel = _B.Name
        });

        var block = await _Admin.PostAsJsonAsync("/api/rights/assignments", new AssignmentRequest
        {
            PrincipalType = PrincipalType.User, PrincipalId = root.User.Id, Profile = Profiles.Bloque, ScopeType = ScopeType.All
        }, ApiFactory.Json);
        var body = await block.Content.ReadFromJsonAsync<ApiResponse<AssignmentDto>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(block.IsSuccessStatusCode, Is.False);
            Assert.That(body!.Error!.Message, Is.EqualTo(Messages.Rights_Error_LastAdminBlocked));
        });
    }

    private async Task<HttpClient> PersonAsync(string login, params (ScopeType Scope, DatacenterDto? Datacenter, string[] Functions)[] grants)
    {
        var created = await SendAsync<TemporaryPasswordDto>(_Admin, HttpMethod.Post, "/api/rights/users", new UserUpsertRequest { Login = login, DisplayName = login });
        var client = Client("user:" + created.User.Id, login, []);
        await SendAsync<bool>(client, HttpMethod.Post, "/api/me/password", new PasswordChangeRequest { CurrentPassword = created.Password, NewPassword = NewPassword });
        foreach (var (scope, datacenter, functions) in grants)
        {
            var role = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles", new RoleUpsertRequest
            {
                Name = $"{login}-{scope}-{Guid.NewGuid().ToString("N")[..8]}", Description = "Test de périmètre", Functions = functions
            });
            await _Factory.GrantAsync(_Admin, new AssignmentRequest
            {
                PrincipalType = PrincipalType.User, PrincipalId = created.User.Id, Profile = role.Id, ScopeType = scope, ScopeId = datacenter?.Id, ScopeLabel = datacenter?.Name
            });
        }

        return client;
    }

    private HttpClient Client(string subject, string name, string[] roles)
    {
        var client = _Factory.CreateClient();
        var now = DateTime.UtcNow;
        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = LocalAuth.Issuer, Audience = LocalAuth.Audience,
            Claims = new Dictionary<string, object> { ["sub"] = subject, ["preferred_username"] = name, ["roles"] = roles },
            NotBefore = now, IssuedAt = now, Expires = now + LocalAuth.TokenLifetime,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(_Key), SecurityAlgorithms.HmacSha256)
        });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        _Clients.Add(client);
        return client;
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
