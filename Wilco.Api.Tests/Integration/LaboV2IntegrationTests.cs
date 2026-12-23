using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Entities.Constants;
using Entities.Resources;
using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Wilco.Api.Data;
using Wilco.Api.Services;
using LaboCatalog = Entities.Settings.LaboSettings;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Lab V2 end to end against the fake Proxmox, with real accounts (Local mode): access to templates per person, group or
///     everyone, pool VMs, capacity and placement safeguards, extensions then request to administrators, VLAN per environment, distinct VMIDs
///     for two simultaneous creations, resumption after a restart, pool creation.
/// </summary>
[TestFixture]
public sealed class LaboV2IntegrationTests
{
    private const string NewPassword = "Bleu-Horizon-2026";
    private static readonly byte[] _Key = RandomNumberGenerator.GetBytes(48);
    private readonly List<HttpClient> _Clients = [];
    private ApiFactory _Factory = null!;
    private DatacenterDto _Datacenter = null!;

    /// <summary>Server configuration administrator (DevOps role: Lab admin, sees all the templates).</summary>
    private HttpClient _Admin = null!;

    /// <summary>Léa: developer, member of the "Testeurs" group, which sees the AD template.</summary>
    private HttpClient _Lea = null!;

    /// <summary>Paul: developer, outside the group.</summary>
    private HttpClient _Paul = null!;

    private GroupDto _Testers = null!;
    private LaboModelDto _Combo = null!;
    private LaboModelDto _ComboAd = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Authentication:Mode"] = "Local", ["Authentication:LocalSigningKey"] = Convert.ToBase64String(_Key)
        });
        await _Factory.InitializeFakePveAsync();
        _Admin = Client("local:admin", "admin", [UserRoles.DevOps]);
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Admin, DatacenterProtection.Test);
        // No stabilization after the first startup (the fake Proxmox agent answers as soon as the VM runs).
        await SendAsync<SettingDto>(_Admin, HttpMethod.Put, "/api/settings/" + LaboCatalog.StabilizationSeconds.Key, new SettingUpdateRequest { Value = "0" });
        await SendAsync<LaboSettingsDto>(_Admin, HttpMethod.Put, "/api/labo/admin/settings",
            new LaboSettingsDto { DatacenterId = _Datacenter.Id, Pool = "labo", Bridge = "vmbr1" });

        var lea = await CreateUserAsync("lea.garnier", "Léa Garnier", "lea.garnier@example.com");
        var paul = await CreateUserAsync("paul.morel", "Paul Morel", "paul.morel@example.com");
        _Testers = await SendAsync<GroupDto>(_Admin, HttpMethod.Post, "/api/rights/groups", new GroupUpsertRequest { Name = "Testeurs" });
        await SendAsync<GroupDto>(_Admin, HttpMethod.Put, $"/api/rights/groups/{_Testers.Id}/members", new GroupMembersRequest { UserIds = [lea.User.Id] });
        foreach (var user in new[] { lea.User, paul.User })
        {
            await SendAsync<AssignmentDto>(_Admin, HttpMethod.Post, "/api/rights/assignments", new AssignmentRequest
            {
                PrincipalType = PrincipalType.User, PrincipalId = user.Id, Profile = Profiles.Developpeur, ScopeType = ScopeType.Labo
            });
        }

        _Lea = await ActivateAsync(lea);
        _Paul = await ActivateAsync(paul);

        // Workstations open to everyone, AD template to the "Testeurs" group only.
        foreach (var template in new[] { 9002, 9003 })
            await AddAccessAsync(template, LaboPrincipalType.Everyone, "");
        await AddAccessAsync(9004, LaboPrincipalType.Group, _Testers.Id);
        _Combo = await SendAsync<LaboModelDto>(_Admin, HttpMethod.Post, "/api/labo/admin/models", new LaboModelRequest
        {
            Name = "Combo", Description = "Serveur et poste", Vms = [Vm(9002, "Serveur"), Vm(9003, "Poste")]
        });
        _ComboAd = await SendAsync<LaboModelDto>(_Admin, HttpMethod.Post, "/api/labo/admin/models", new LaboModelRequest
        {
            Name = "Combo + AD", Description = "Serveur, poste et contrôleur AD", Vms = [Vm(9002, "Serveur"), Vm(9003, "Poste"), Vm(9004, "AD")]
        });
    }

    /// <summary>After each test: the remaining environments of the admin account are deleted (a failed test does not leave its quota to the next ones), without judging the state of the jobs.</summary>
    [TearDown]
    public async Task TearDown()
    {
        var home = await _Admin.GetDataAsync<AccueilLaboDto>("/api/labo/accueil");
        foreach (var env in home.Environments)
        {
            if (env.State is LaboState.Creating or LaboState.Deleting && env.JobId is { } running)
                await WaitJobEndAsync(running);
            await CleanUpAsync(env.Id);
        }
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Admin.Dispose();
        _Clients.ForEach(c => c.Dispose());
        await _Factory.DisposeAsync();
    }

    // ------------------------------------------------------------------------------------------- Template access

    [Test]
    public async Task TemplateAccess_WhenLineTargetsAGroup_ShouldShowTheTemplateToItsMembersOnly()
    {
        var lea = await GetAsync<AccueilLaboDto>(_Lea, "/api/labo/accueil");
        var paul = await GetAsync<AccueilLaboDto>(_Paul, "/api/labo/accueil");
        var page = await GetAsync<LaboTemplateAccessPageDto>(_Admin, "/api/labo/admin/template-access");

        Assert.Multiple(() =>
        {
            Assert.That(lea.Templates.Select(t => t.VmId), Is.EquivalentTo(new[] { 9002, 9003, 9004 }), "membre du groupe");
            Assert.That(lea.Models.Select(m => m.Name), Is.EquivalentTo(new[] { "Combo", "Combo + AD" }));
            Assert.That(paul.Templates.Select(t => t.VmId), Is.EquivalentTo(new[] { 9002, 9003 }), "hors du groupe");
            Assert.That(paul.Models.Select(m => m.Name), Is.EqualTo(new[] { "Combo" }), "un modèle dont un template est caché n'est pas proposé");
            Assert.That(page.Templates.Select(t => t.VmId), Is.SupersetOf(new[] { 9001, 9002, 9003, 9004, 9005 }), "tous les templates du datacenter");
            Assert.That(page.Lines.Single(l => l.PrincipalType == LaboPrincipalType.Group).Label, Is.EqualTo("Testeurs"));
            Assert.That(page.Groups.Select(g => g.Label), Does.Contain("Testeurs"));
            Assert.That(page.People.Select(p => p.Label), Is.SupersetOf(new[] { "Léa Garnier", "Paul Morel" }));
        });

        var model = await _Paul.PostAsJsonAsync("/api/labo/environments", new LaboCreateRequest { ModelId = _ComboAd.Id, Name = "vole-ad", Days = 5 });
        var template = await _Paul.PostAsJsonAsync("/api/labo/environments", new LaboCreateRequest { TemplateVmId = 9004, Name = "vole-ad", Days = 5 });
        var addLine = await _Paul.PostAsJsonAsync("/api/labo/admin/template-access",
            new LaboTemplateAccessRequest { TemplateVmId = 9004, PrincipalType = LaboPrincipalType.Everyone });
        Assert.Multiple(() =>
        {
            Assert.That(model.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "modèle avec un template caché");
            Assert.That(template.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "template caché");
            Assert.That(addLine.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "page réservée aux admins");
        });
    }

    [Test]
    public async Task TemplateAccess_WhenLineIsAddedTwiceOrRemoved_ShouldRefuseTheDuplicateAndHideTheTemplateAgain()
    {
        var paulId = "user:" + (await GetAsync<IReadOnlyList<UserDto>>(_Admin, "/api/rights/users")).Single(u => u.Login == "paul.morel").Id;
        var line = await AddAccessAsync(9005, LaboPrincipalType.User, paulId);
        var duplicate = await _Admin.PostAsJsonAsync("/api/labo/admin/template-access",
            new LaboTemplateAccessRequest { TemplateVmId = 9005, PrincipalType = LaboPrincipalType.User, PrincipalId = paulId });
        var seen = await GetAsync<AccueilLaboDto>(_Paul, "/api/labo/accueil");
        var notSeen = await GetAsync<AccueilLaboDto>(_Lea, "/api/labo/accueil");

        await SendAsync<bool>(_Admin, HttpMethod.Delete, $"/api/labo/admin/template-access/{line.Id}", null);
        var after = await GetAsync<AccueilLaboDto>(_Paul, "/api/labo/accueil");

        Assert.Multiple(() =>
        {
            Assert.That(line.Label, Is.EqualTo("Paul Morel"));
            Assert.That(duplicate.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(seen.Templates.Select(t => t.VmId), Does.Contain(9005), "ligne nominative");
            Assert.That(notSeen.Templates.Select(t => t.VmId), Does.Not.Contain(9005));
            Assert.That(after.Templates.Select(t => t.VmId), Does.Not.Contain(9005), "ligne retirée");
        });
    }

    // ------------------------------------------------------------------------------------------- VM from a template, deployed by, IP, pool

    [Test]
    public async Task Create_WhenFromAVisibleTemplate_ShouldCloneOneVmShowItsDeployerAndAddressAndListItInThePool()
    {
        var created = await SendAsync<LaboEnvironmentDto>(_Lea, HttpMethod.Post, "/api/labo/environments",
            new LaboCreateRequest { TemplateVmId = 9004, Name = "ad-seul", Days = 10 });
        await WaitJobAsync(created.JobId!);

        var env = await GetAsync<LaboEnvironmentDto>(_Lea, $"/api/labo/environments/{created.Id}");
        var vm = env.Vms.Single();
        // The page read again within 30 s reuses the address read, without querying the agent again.
        _Factory.Network.Tamper($"/qemu/{vm.VmId}/agent/network-get-interfaces",
            """{"data":{"result":[{"name":"eth0","ip-addresses":[{"ip-address":"10.99.99.99","ip-address-type":"ipv4","prefix":24}]}]}}""");
        LaboEnvironmentDto again;
        try
        {
            again = await GetAsync<LaboEnvironmentDto>(_Lea, $"/api/labo/environments/{created.Id}");
        }
        finally
        {
            _Factory.Network.Untamper($"/qemu/{vm.VmId}/agent/network-get-interfaces");
        }

        Assert.That(again.Vms.Single().Ip, Is.EqualTo(vm.Ip), "adresse gardée reprise");

        // Silent agent (VM frozen by a snapshot) = the last known address is kept, and the failure is remembered.
        await SetSettingAsync(LaboCatalog.AddressKeepSeconds.Key, "0");
        _Factory.Network.Tamper($"/qemu/{vm.VmId}/agent/network-get-interfaces", """{"data":{"result":[]}}""");
        try
        {
            var silent = await GetAsync<LaboEnvironmentDto>(_Lea, $"/api/labo/environments/{created.Id}");
            Assert.That(silent.Vms.Single().Ip, Is.EqualTo(vm.Ip), "agent muet : dernière adresse gardée");
        }
        finally
        {
            _Factory.Network.Untamper($"/qemu/{vm.VmId}/agent/network-get-interfaces");
            await ResetSettingAsync(LaboCatalog.AddressKeepSeconds.Key);
        }

        var snapshots = await GetAsync<IReadOnlyList<SnapshotDto>>(_Admin, $"/api/datacenters/{_Datacenter.Id}/guests/{vm.VmId}/snapshots");
        var rdp = await GetAsync<string>(_Lea, $"/api/labo/environments/{env.Id}/vms/{vm.VmId}/rdp");
        Assert.Multiple(() =>
        {
            Assert.That(env.State, Is.EqualTo(LaboState.Ready), env.LastError);
            Assert.That(env.ModelName, Is.EqualTo("tpl-ad-entra"));
            Assert.That(vm.Role, Is.EqualTo("tpl-ad-entra"), "rôle = nom du template");
            Assert.That(vm.DeployedBy, Is.EqualTo("Léa Garnier"));
            Assert.That(vm.Ip, Does.StartWith("172.21."), "adresse de l'agent, ni 127.* ni fe80::");
            Assert.That(snapshots.Single(s => s.Name == LaboRules.CleanSnapshot).IncludesRam, Is.True, "état propre pris VM démarrée, avec la RAM");
            Assert.That(rdp, Does.Contain("username:s:.\\Administrateur"), "compte local explicite");
            Assert.That(env.DeleteAt, Is.EqualTo(env.ExpiresAt.AddDays(7)).Within(TimeSpan.FromSeconds(1)), "délai de grâce par défaut");
        });

        // The pool: Léa's VM first for her; for Paul, read-only (neither VMID nor environment); a VM set up by the infra team.
        using (var fake = _Factory.CreateFakePveClient())
            (await fake.PutAsync("api2/json/pools/labo", new FormUrlEncodedContent(new Dictionary<string, string> { ["vms"] = "101" }))).EnsureSuccessStatusCode();
        await Task.Delay(TimeSpan.FromSeconds(1.2));
        var mine = await GetAsync<LaboPoolDto>(_Lea, "/api/labo/pool");
        var others = await GetAsync<LaboPoolDto>(_Paul, "/api/labo/pool");
        var admin = await GetAsync<LaboPoolDto>(_Admin, "/api/labo/pool");
        using (var fake = _Factory.CreateFakePveClient())
            await fake.PutAsync("api2/json/pools/labo", new FormUrlEncodedContent(new Dictionary<string, string> { ["vms"] = "101", ["delete"] = "1" }));

        var seenByPaul = others.Vms.Single(v => v.Name == vm.Name);
        Assert.Multiple(() =>
        {
            Assert.That(mine.Vms[0] is { Mine: true, Shared: false }, Is.True, "ses VM en tête");
            Assert.That(mine.Vms[0].VmId, Is.EqualTo(vm.VmId));
            Assert.That(mine.Vms[0].EnvironmentId, Is.EqualTo(env.Id));
            Assert.That(seenByPaul is { Mine: false, VmId: 0, EnvironmentId: null, DeployedBy: "Léa Garnier", EnvironmentName: "ad-seul" }, Is.True,
                "VM d'une autre personne : lecture seule");
            Assert.That(seenByPaul.DeleteAt, Is.EqualTo(env.DeleteAt).Within(TimeSpan.FromSeconds(1)));
            Assert.That(others.Vms.Any(v => v is { Shared: true, VmId: 0 }), Is.True, "VM partagée de l'infra, sans identifiant");
            Assert.That(admin.Vms.Single(v => v.Name == vm.Name).VmId, Is.EqualTo(vm.VmId), "un admin garde l'identifiant");
            Assert.That(admin.Vms.Single(v => v.Shared).VmId, Is.EqualTo(101));
        });

        await DeleteAsync(_Lea, env.Id);
    }

    [Test]
    public async Task Create_WhenTheLinuxTemplateHasItsOwnCloudInitUser_ShouldAnnounceAndKeepThatAccount()
    {
        var access = await AddAccessAsync(9010, LaboPrincipalType.Everyone, "");
        var before = await GetAsync<AccueilLaboDto>(_Lea, "/api/labo/accueil");
        var template = _Factory.FakePveState.Guest(before.Templates.Single(t => t.VmId == 9010).Node!, "qemu", 9010);
        var previous = template.Config.GetValueOrDefault("ciuser");
        template.Config["ciuser"] = "almalinux";
        try
        {
            var accueil = await GetAsync<AccueilLaboDto>(_Lea, "/api/labo/accueil");
            var created = await SendAsync<LaboEnvironmentDto>(_Lea, HttpMethod.Post, "/api/labo/environments",
                new LaboCreateRequest { TemplateVmId = 9010, Name = "api-alma", Days = 5 });
            await WaitJobAsync(created.JobId!);
            var env = await GetAsync<LaboEnvironmentDto>(_Lea, $"/api/labo/environments/{created.Id}");
            var vm = env.Vms.Single();
            using var fake = _Factory.CreateFakePveClient();
            var config = (await fake.GetFromJsonAsync<JsonElement>($"api2/json/nodes/{vm.Node}/qemu/{vm.VmId}/config")).GetProperty("data");
            Assert.Multiple(() =>
            {
                Assert.That(accueil.Templates.Single(t => t.VmId == 9010).CloudInitUser, Is.EqualTo("almalinux"), "compte annoncé : celui du template");
                Assert.That(env.State, Is.EqualTo(LaboState.Ready), env.LastError);
                Assert.That(vm.SshUser, Is.EqualTo("almalinux"), "pas « debian » des Paramètres");
                Assert.That(config.GetProperty("ciuser").GetString(), Is.EqualTo("almalinux"));
            });
            await DeleteAsync(_Lea, env.Id);
        }
        finally
        {
            if (previous is null)
                template.Config.Remove("ciuser");
            else
                template.Config["ciuser"] = previous;
            await SendAsync<bool>(_Admin, HttpMethod.Delete, $"/api/labo/admin/template-access/{access.Id}", null);
        }
    }

    [Test]
    public async Task GetCredentials_WhenTheLinuxVmUsesItsOwnSshUser_ShouldGiveThatUserNotTheDefaultAdmin()
    {
        var access = await AddAccessAsync(9010, LaboPrincipalType.Everyone, "");
        var before = await GetAsync<AccueilLaboDto>(_Lea, "/api/labo/accueil");
        var template = _Factory.FakePveState.Guest(before.Templates.Single(t => t.VmId == 9010).Node!, "qemu", 9010);
        var previous = template.Config.GetValueOrDefault("ciuser");
        template.Config["ciuser"] = "almalinux";
        string? createdId = null;
        try
        {
            var created = await SendAsync<LaboEnvironmentDto>(_Lea, HttpMethod.Post, "/api/labo/environments",
                new LaboCreateRequest { TemplateVmId = 9010, Name = "api-creds", Days = 5 });
            createdId = created.Id;
            await WaitJobAsync(created.JobId!);
            var env = await GetAsync<LaboEnvironmentDto>(_Lea, $"/api/labo/environments/{created.Id}");
            Assert.That(env.State, Is.EqualTo(LaboState.Ready), env.LastError);
            var vm = env.Vms.Single();
            var credentials = await GetAsync<LaboCredentialsDto>(_Lea, $"/api/labo/environments/{created.Id}/vms/{vm.VmId}/credentials");
            Assert.That(credentials.User, Is.EqualTo("almalinux"), "le compte configuré sur le clone, pas celui des Paramètres");
            // The person deletes their environment themselves (job checked); the finally cleanup then only serves if an assertion failed earlier.
            await DeleteAsync(_Lea, env.Id);
            createdId = null;
        }
        finally
        {
            // Cleanup even if an assertion failed: the environment does not remain for the following tests.
            if (createdId is not null)
                await CleanUpAsync(createdId);
            if (previous is null)
                template.Config.Remove("ciuser");
            else
                template.Config["ciuser"] = previous;
            await SendAsync<bool>(_Admin, HttpMethod.Delete, $"/api/labo/admin/template-access/{access.Id}", null);
        }
    }

    [Test]
    public async Task Create_WhenFromALinuxTemplateWithASize_ShouldSizeTheVmAndLetHerInWithHerKeysAndTheTeamOnes()
    {
        const string team = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIAABAgMEBQYHCAkKCwwNDg8QERITFBUWFxgZGhscHR4f equipe-infra";
        const string hers = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAICAhIiMkJSYnKCkqKywtLi8wMTIzNDU2Nzg5Ojs8PT4/ lea@poste";
        var access = await AddAccessAsync(9010, LaboPrincipalType.Everyone, "");
        await SendAsync<CloudInitTeamKeyDto>(_Admin, HttpMethod.Post, "/api/cloudinit/keys", new CloudInitTeamKeyRequest { Line = team, Default = true });
        var key = await SendAsync<LaboSshKeyDto>(_Lea, HttpMethod.Post, "/api/labo/keys", new LaboSshKeyRequest { Line = hers });
        var duplicate = await _Lea.PostAsJsonAsync("/api/labo/keys", new LaboSshKeyRequest { Line = hers });
        var accueil = await GetAsync<AccueilLaboDto>(_Lea, "/api/labo/accueil");

        // Cloud-init template prepared by the application: without a network card, the clone gets one on the Lab bridge.
        var template = _Factory.FakePveState.Guest(accueil.Templates.Single(t => t.VmId == 9010).Node!, "qemu", 9010);
        var templateNet = template.Config["net0"];
        template.Config.Remove("net0");
        var created = await SendAsync<LaboEnvironmentDto>(_Lea, HttpMethod.Post, "/api/labo/environments",
            new LaboCreateRequest { TemplateVmId = 9010, Name = "api-linux", Days = 5, Size = LaboSize.Large });
        await WaitJobAsync(created.JobId!);
        template.Config["net0"] = templateNet;
        var env = await GetAsync<LaboEnvironmentDto>(_Lea, $"/api/labo/environments/{created.Id}");
        var vm = env.Vms.Single();
        using var fake = _Factory.CreateFakePveClient();
        var config = (await fake.GetFromJsonAsync<JsonElement>($"api2/json/nodes/{vm.Node}/qemu/{vm.VmId}/config")).GetProperty("data");
        var keys = Uri.UnescapeDataString(config.GetProperty("sshkeys").GetString()!);
        await SendAsync<bool>(_Lea, HttpMethod.Delete, $"/api/labo/keys/{key.Id}", null);
        var after = await GetAsync<AccueilLaboDto>(_Lea, "/api/labo/accueil");
        Assert.Multiple(() =>
        {
            Assert.That(duplicate.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "une clé une seule fois");
            Assert.That(accueil.MyKeys.Select(k => k.Name), Is.EqualTo(new[] { "lea@poste" }));
            Assert.That(accueil.TeamKeys, Does.Contain("equipe-infra"));
            Assert.That(env.State, Is.EqualTo(LaboState.Ready), env.LastError);
            Assert.That(env.MemoryMb, Is.EqualTo(8192), "taille L réservée au quota");
            Assert.That(vm.SshUser, Is.EqualTo("debian"), "compte cloud-init des Paramètres");
            Assert.That(config.GetProperty("cores").ToString(), Is.EqualTo("4"));
            Assert.That(config.GetProperty("memory").ToString(), Is.EqualTo("8192"));
            Assert.That(config.GetProperty("ciuser").GetString(), Is.EqualTo("debian"));
            Assert.That(config.GetProperty("net0").GetString(), Does.Contain("bridge=vmbr1"), "carte ajoutée sur le pont du labo");
            Assert.That(keys, Does.Contain("equipe-infra").And.Contain("lea@poste"), "clés de l'équipe et de Léa");
            Assert.That(after.MyKeys, Is.Empty, "clé retirée");
        });

        await DeleteAsync(_Lea, env.Id);
        await SendAsync<bool>(_Admin, HttpMethod.Delete, $"/api/labo/admin/template-access/{access.Id}", null);
    }

    // ------------------------------------------------------------------------------------------- Capacity safeguards

    [Test]
    public async Task Create_WhenACapacityCapWouldBeExceeded_ShouldRefuseWithTheReason()
    {
        var settings = await GetAsync<LaboSettingsDto>(_Admin, "/api/labo/admin/settings");
        try
        {
            await SaveSettingsAsync(settings with { LaboRamMaxGb = 4 });
            var laboCap = await _Lea.PostAsJsonAsync("/api/labo/environments", new LaboCreateRequest { ModelId = _Combo.Id, Name = "trop-gros", Days = 5 });
            await SaveSettingsAsync(settings with { ClusterRamMaxPercent = 10 });
            var clusterCap = await _Lea.PostAsJsonAsync("/api/labo/environments", new LaboCreateRequest { ModelId = _Combo.Id, Name = "trop-gros", Days = 5 });
            var accueil = await GetAsync<AccueilLaboDto>(_Admin, "/api/labo/accueil");
            var check = LaboCapacity.Check(accueil.Capacity!, LaboCapacity.Templates(accueil.Capacity!, [9002, 9003])!);

            await Assert.MultipleAsync(async () =>
            {
                Assert.That(laboCap.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
                Assert.That((await ErrorAsync(laboCap))?.Message, Does.Contain("4"), "plafond du labo dans le refus");
                Assert.That(clusterCap.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
                Assert.That((await ErrorAsync(clusterCap))?.Message, Does.Contain("10 %"), "plafond du cluster dans le refus");
                Assert.That(check.Accepted, Is.False, "l'interface fait le même calcul et grise « Créer »");
                Assert.That(accueil.Environments.Select(e => e.Name), Does.Not.Contain("trop-gros"), "rien n'est créé");
            });
        }
        finally
        {
            await SaveSettingsAsync(settings);
        }
    }

    [Test]
    public async Task Capacity_WhenTheUserHasNoInfrastructureRight_ShouldGiveTheAggregateWithoutNodesNorTemplates()
    {
        var admin = await GetAsync<LaboCapacityDto>(_Admin, "/api/labo/capacity");
        var lea = await GetAsync<LaboCapacityDto>(_Lea, "/api/labo/capacity");
        var leaHome = await GetAsync<AccueilLaboDto>(_Lea, "/api/labo/accueil");
        var adminHome = await GetAsync<AccueilLaboDto>(_Admin, "/api/labo/accueil");

        Assert.Multiple(() =>
        {
            Assert.That(admin.Nodes, Is.Not.Empty, "l'admin garde le détail des nœuds");
            Assert.That(admin.Templates, Is.Not.Empty);
            Assert.That(adminHome.Capacity!.Nodes, Is.Not.Empty);
            Assert.That(lea.Nodes, Is.Empty, "ni nom de nœud, ni RAM par nœud, ni raison de maintenance");
            Assert.That(lea.Restricted, Is.True);
            Assert.That(lea.Templates, Is.Not.Empty, "la place de chaque template, sans son nom ni son nœud");
            Assert.That(lea.Templates.Select(t => (t.Name, t.Node)), Has.All.EqualTo(("", (string?)null)));
            Assert.That((lea.LaboRamMaxMb, lea.LaboReservedMb, lea.ClusterRamMaxPercent), Is.EqualTo((admin.LaboRamMaxMb, admin.LaboReservedMb, admin.ClusterRamMaxPercent)), "le cumul reste");
            Assert.That(leaHome.Capacity, Is.Not.Null);
            Assert.That(leaHome.Capacity!.Nodes, Is.Empty, "l'accueil suit la même règle que l'API");
            Assert.That(leaHome.Capacity.Restricted, Is.True);
        });
    }

    [Test]
    public async Task Create_WhenNodesAreTooFull_ShouldGreyForEveryoneButNameTheNodesOnlyToTheAdmin()
    {
        var settings = await GetAsync<LaboSettingsDto>(_Admin, "/api/labo/admin/settings");
        try
        {
            await SaveSettingsAsync(settings with { NodeRamMaxPercent = 10 });
            var leaHome = await GetAsync<AccueilLaboDto>(_Lea, "/api/labo/accueil");
            var adminHome = await GetAsync<AccueilLaboDto>(_Admin, "/api/labo/accueil");
            var leaCheck = LaboCapacity.Check(leaHome.Capacity!, LaboCapacity.Templates(leaHome.Capacity!, [9002, 9003])!);
            var adminCheck = LaboCapacity.Check(adminHome.Capacity!, LaboCapacity.Templates(adminHome.Capacity!, [9002, 9003])!);
            var leaRefusal = await _Lea.PostAsJsonAsync("/api/labo/environments", new LaboCreateRequest { ModelId = _Combo.Id, Name = "trop-plein", Days = 5 });
            var adminRefusal = await _Admin.PostAsJsonAsync("/api/labo/environments", new LaboCreateRequest { ModelId = _Combo.Id, Name = "trop-plein", Days = 5 });
            var nodeNames = adminHome.Capacity!.Nodes.Select(n => n.Name).ToList();

            await Assert.MultipleAsync(async () =>
            {
                Assert.That(adminCheck.Accepted, Is.False, "le plafond par nœud refuse");
                Assert.That(leaCheck.Accepted, Is.False, "« Créer » est grisé aussi sans droit sur l'infrastructure");
                Assert.That(leaCheck.Reason, Is.EqualTo(Messages.Labo_Capacity_Full));
                Assert.That(leaRefusal.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
                Assert.That((await ErrorAsync(leaRefusal))?.Message, Is.EqualTo(Messages.Labo_Capacity_Full), "refus général, sans nœud");
                Assert.That(adminRefusal.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
                Assert.That((await ErrorAsync(adminRefusal))?.Message, Does.Contain(nodeNames[0]), "l'admin garde le détail");
            });
        }
        finally
        {
            await SaveSettingsAsync(settings);
        }
    }

    [Test]
    public async Task SaveModel_WhenTheNameIsTakenIgnoringCase_ShouldRefuseOnCreateAndRename()
    {
        var created = await _Admin.PostAsJsonAsync("/api/labo/admin/models", new LaboModelRequest { Name = "cOMBO", Vms = [Vm(9002, "Serveur")] });
        var renamed = await _Admin.PutAsJsonAsync($"/api/labo/admin/models/{_ComboAd.Id}", new LaboModelRequest { Name = " combo ", Vms = [Vm(9002, "Serveur")] });
        var sameName = await _Admin.PutAsJsonAsync($"/api/labo/admin/models/{_Combo.Id}", new LaboModelRequest { Name = "Combo", Description = "même nom", Vms = [Vm(9002, "Serveur"), Vm(9003, "Poste")] });

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That((await ErrorAsync(created))?.Message, Does.Contain("cOMBO"));
            Assert.That(renamed.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(sameName.StatusCode, Is.EqualTo(HttpStatusCode.OK), "garder son propre nom n'est pas un doublon");
        });
    }

    [Test]
    public async Task Create_WhenTemplatesAreOnSharedStorage_ShouldCloneEachVmOnTheNodeChosenByTheGuardrail()
    {
        var capacity = await GetAsync<LaboCapacityDto>(_Admin, "/api/labo/capacity");
        var expected = LaboCapacity.Check(capacity, LaboCapacity.Templates(capacity, [9002, 9003])!);
        Assert.That(expected.Accepted, Is.True, expected.Reason);

        var created = await SendAsync<LaboEnvironmentDto>(_Admin, HttpMethod.Post, "/api/labo/environments",
            new LaboCreateRequest { ModelId = _Combo.Id, Name = "reparti", Days = 5 });
        await WaitJobAsync(created.JobId!);
        var env = await GetAsync<LaboEnvironmentDto>(_Admin, $"/api/labo/environments/{created.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(capacity.Templates.Single(t => t.VmId == 9002).SharedStorage, Is.True, "disques sur ceph-vm");
            Assert.That(env.Vms.Select(v => v.Node), Is.EqualTo(expected.Placement), "clone avec target = nœud choisi");
        });
        await DeleteAsync(_Admin, env.Id);
    }

    // ------------------------------------------------------------------------------------------- Lifetime and extensions

    [Test]
    public async Task Extend_WhenAnAdminExtendsBeyondTheProfileCap_ShouldBeCappedUnlessTheSettingIsOn()
    {
        var created = await SendAsync<LaboEnvironmentDto>(_Lea, HttpMethod.Post, "/api/labo/environments",
            new LaboCreateRequest { TemplateVmId = 9003, Name = "plafond-admin", Days = 10 });
        await WaitJobAsync(created.JobId!);
        var before = await GetAsync<IReadOnlyList<LaboQuotaDto>>(_Admin, "/api/labo/admin/quotas");
        try
        {
            await SendAsync<IReadOnlyList<LaboQuotaDto>>(_Admin, HttpMethod.Put, "/api/labo/admin/quotas",
                before.Select(q => q.Profile == Profiles.AdminInfra ? q with { MaxDays = 30, IsDefault = false } : q).ToList());
            var capped = await SendAsync<LaboEnvironmentDto>(_Admin, HttpMethod.Post, $"/api/labo/environments/{created.Id}/extend", new { });
            Assert.That(capped.ExpiresAt, Is.LessThanOrEqualTo(created.ExpiresAt.AddDays(20) + TimeSpan.FromSeconds(1)),
                "durée réglée (30 j) plafonnée au maximum du profil (30 j depuis la création : 10 j + 20 j), l'admin aussi");
            await SetSettingAsync(global::Entities.Settings.LaboSettings.AdminExtensionUncapped.Key, "true");
            var free = await SendAsync<LaboEnvironmentDto>(_Admin, HttpMethod.Post, $"/api/labo/environments/{created.Id}/extend", new { });
            Assert.That(free.ExpiresAt, Is.GreaterThan(capped.ExpiresAt.AddDays(20)), "réglage activé : l'admin n'est pas plafonné");
        }
        finally
        {
            // Nothing remains for the following tests of the class: environment, quotas and setting given back.
            await ResetSettingAsync(global::Entities.Settings.LaboSettings.AdminExtensionUncapped.Key);
            await SendAsync<IReadOnlyList<LaboQuotaDto>>(_Admin, HttpMethod.Put, "/api/labo/admin/quotas", before);
            await DeleteAsync(_Lea, created.Id);
        }
    }

    [Test]
    public async Task Extend_WhenSelfServiceIsUsedUp_ShouldRefuseThenSendTheRequestToItAndLetAnAdminGrantIt()
    {
        var created = await SendAsync<LaboEnvironmentDto>(_Lea, HttpMethod.Post, "/api/labo/environments",
            new LaboCreateRequest { TemplateVmId = 9003, Name = "prolonge", Days = 10 });
        await WaitJobAsync(created.JobId!);
        var start = created.ExpiresAt;

        var notOffered = await _Lea.PostAsJsonAsync($"/api/labo/environments/{created.Id}/extend", new LaboExtendRequest { Days = 5 });
        var first = await SendAsync<LaboEnvironmentDto>(_Lea, HttpMethod.Post, $"/api/labo/environments/{created.Id}/extend", new LaboExtendRequest { Days = 3 });
        var second = await SendAsync<LaboEnvironmentDto>(_Lea, HttpMethod.Post, $"/api/labo/environments/{created.Id}/extend", new { });
        var third = await _Lea.PostAsJsonAsync($"/api/labo/environments/{created.Id}/extend", new { });
        var tooShort = await _Lea.PostAsJsonAsync($"/api/labo/environments/{created.Id}/extension-requests", new LaboExtensionRequestCreate { Reason = "svp" });
        Assert.Multiple(() =>
        {
            Assert.That(notOffered.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "durée non proposée : +1, +3, +7 ou la durée réglée");
            Assert.That(first.ExpiresAt, Is.EqualTo(start.AddDays(3)).Within(TimeSpan.FromSeconds(1)), "durée choisie, à partir de l'expiration actuelle");
            Assert.That(first is { Extensions: 1, ExtensionsLeft: 1 }, Is.True, "un choix court compte pour une prolongation");
            Assert.That(second.ExpiresAt, Is.EqualTo(start.AddDays(20)).Within(TimeSpan.FromSeconds(1)),
                "rien de choisi : la durée réglée, plafonnée au maximum du profil (30 j) compté depuis la création (10 j + 20 j)");
            Assert.That(second is { Extensions: 2, ExtensionsLeft: 0 }, Is.True);
            Assert.That(third.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "maximum en libre-service atteint");
            Assert.That(tooShort.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "motif obligatoire");
        });

        var request = await SendAsync<LaboExtensionRequestDto>(_Lea, HttpMethod.Post, $"/api/labo/environments/{created.Id}/extension-requests",
            new LaboExtensionRequestCreate { Reason = "Recette client prolongée jusqu'à fin novembre" });
        var again = await _Lea.PostAsJsonAsync($"/api/labo/environments/{created.Id}/extension-requests",
            new LaboExtensionRequestCreate { Reason = "Encore une fois, s'il vous plaît" });
        var pending = await GetAsync<IReadOnlyList<LaboExtensionRequestDto>>(_Admin, "/api/labo/admin/extension-requests?pending=true");
        var count = await GetAsync<int>(_Admin, "/api/labo/admin/extension-requests/pending-count");
        var forbidden = await _Lea.GetAsync("/api/labo/admin/extension-requests");
        var journal = await GetAsync<NotificationPage>(_Admin, "/api/notifications?search=" + Uri.EscapeDataString("prolonge"));
        var env = await GetAsync<LaboEnvironmentDto>(_Lea, $"/api/labo/environments/{created.Id}");
        Assert.Multiple(() =>
        {
            Assert.That(request is { State: LaboExtensionState.Pending, RequesterName: "Léa Garnier" }, Is.True);
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "une seule demande en attente");
            Assert.That(pending.Select(r => r.Id), Does.Contain(request.Id));
            Assert.That(count, Is.EqualTo(1));
            Assert.That(forbidden.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(journal.Items.Where(n => n.Channel == NotificationChannel.Email).Select(n => n.Status), Does.Contain(NotificationStatus.Disabled),
                "mail aux destinataires de la messagerie, SMTP non réglé");
            Assert.That(journal.Items.Select(n => n.Channel), Does.Contain(NotificationChannel.Odoo), "ticket Odoo demandé");
            Assert.That(env.LastRequest?.State, Is.EqualTo(LaboExtensionState.Pending), "la fiche montre la demande");
        });

        var refusalWithoutReason = await _Admin.PostAsJsonAsync($"/api/labo/admin/extension-requests/{request.Id}/refuse", new LaboExtensionDecision());
        var granted = await SendAsync<LaboExtensionRequestDto>(_Admin, HttpMethod.Post, $"/api/labo/admin/extension-requests/{request.Id}/grant",
            new LaboExtensionDecision { Response = "D'accord pour un mois de plus." });
        var twice = await _Admin.PostAsJsonAsync($"/api/labo/admin/extension-requests/{request.Id}/refuse", new LaboExtensionDecision { Response = "Trop tard" });
        env = await GetAsync<LaboEnvironmentDto>(_Lea, $"/api/labo/environments/{created.Id}");
        var mails = await GetAsync<NotificationPage>(_Admin, "/api/notifications?search=" + Uri.EscapeDataString("lea.garnier@example.com"));
        var audit = await _Admin.GetStringAsync("/api/audit?action=" + AuditActions.LaboExtension);
        Assert.Multiple(() =>
        {
            Assert.That(refusalWithoutReason.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "un refus est motivé");
            Assert.That(granted is { State: LaboExtensionState.Granted, Response: "D'accord pour un mois de plus." }, Is.True);
            Assert.That(twice.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "demande déjà traitée");
            Assert.That(env.ExpiresAt, Is.EqualTo(start.AddDays(50)).Within(TimeSpan.FromSeconds(1)),
                "l'admin accorde 30 j de plus au-delà du plafond (3 + 17 jusqu'au plafond + 30)");
            Assert.That(env.Extensions, Is.EqualTo(3));
            Assert.That(mails.Items.Any(n => n.Channel == NotificationChannel.Email && n.Recipient == "lea.garnier@example.com"), Is.True,
                "le demandeur est prévenu par mail");
            Assert.That(audit, Does.Contain("demande de prolongation accordée"));
            Assert.That(audit, Does.Contain("Une demande de prolongation est déjà en attente"), "refus de la seconde demande tracé");
            Assert.That(audit, Does.Contain("Cette demande a déjà reçu une réponse"), "décision en double tracée");
        });

        await DeleteAsync(_Lea, env.Id);
    }

    [Test]
    public async Task DecideExtension_WhenTheRequesterGrantsItself_ShouldRefuseUnlessTheSettingAllowsIt()
    {
        var created = await SendAsync<LaboEnvironmentDto>(_Admin, HttpMethod.Post, "/api/labo/environments",
            new LaboCreateRequest { TemplateVmId = 9003, Name = "soi-meme", Days = 10 });
        await WaitJobAsync(created.JobId!);
        try
        {
            await SendAsync<LaboEnvironmentDto>(_Admin, HttpMethod.Post, $"/api/labo/environments/{created.Id}/extend", new LaboExtendRequest { Days = 1 });
            await SendAsync<LaboEnvironmentDto>(_Admin, HttpMethod.Post, $"/api/labo/environments/{created.Id}/extend", new LaboExtendRequest { Days = 1 });
            var request = await SendAsync<LaboExtensionRequestDto>(_Admin, HttpMethod.Post, $"/api/labo/environments/{created.Id}/extension-requests",
                new LaboExtensionRequestCreate { Reason = "Recette prolongée de quelques jours" });

            var refused = await _Admin.PostAsJsonAsync($"/api/labo/admin/extension-requests/{request.Id}/grant", new LaboExtensionDecision());
            var refusedBody = await refused.Content.ReadAsStringAsync();
            var stillPending = await GetAsync<IReadOnlyList<LaboExtensionRequestDto>>(_Admin, "/api/labo/admin/extension-requests?pending=true");
            await SetSettingAsync(global::Entities.Settings.LaboSettings.SelfGrantExtension.Key, "true");
            var granted = await SendAsync<LaboExtensionRequestDto>(_Admin, HttpMethod.Post, $"/api/labo/admin/extension-requests/{request.Id}/grant", new LaboExtensionDecision());

            Assert.Multiple(() =>
            {
                Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "réglage désactivé d'office : on n'accorde pas sa propre demande");
                Assert.That(refusedBody, Does.Contain("propre demande"));
                Assert.That(stillPending.Select(r => r.Id), Does.Contain(request.Id), "la demande refusée reste en attente pour un autre administrateur");
                Assert.That(granted.State, Is.EqualTo(LaboExtensionState.Granted), "réglage activé : accordée");
            });
        }
        finally
        {
            await ResetSettingAsync(global::Entities.Settings.LaboSettings.SelfGrantExtension.Key);
            await DeleteAsync(_Admin, created.Id);
        }
    }

    [Test]
    public async Task Schedule_WhenExpiryNearsThenPasses_ShouldMailTheOwnerOnceForEachStepAndExpireTheEnvironment()
    {
        var created = await SendAsync<LaboEnvironmentDto>(_Lea, HttpMethod.Post, "/api/labo/environments",
            new LaboCreateRequest { TemplateVmId = 9003, Name = "echeance", Days = 10, AutoShutdown = false });
        await WaitJobAsync(created.JobId!);
        var labo = _Factory.Services.GetRequiredService<ILaboService>();

        // Created 20 days ago, expires in 2 days: the reminder (3 days before, by default) is due, only once.
        await SetDatesAsync(DateTimeOffset.UtcNow.AddDays(-20), DateTimeOffset.UtcNow.AddDays(2));
        await labo.RunScheduleAsync(DateTimeOffset.Now, CancellationToken.None);
        await labo.RunScheduleAsync(DateTimeOffset.Now, CancellationToken.None);
        var before = await MailsAsync();

        // Expiry passed: VMs off, "expired" state, expiry mail with the deletion date.
        await SetDatesAsync(DateTimeOffset.UtcNow.AddDays(-20), DateTimeOffset.UtcNow.AddMinutes(-1));
        await labo.RunScheduleAsync(DateTimeOffset.Now, CancellationToken.None);
        await labo.RunScheduleAsync(DateTimeOffset.Now, CancellationToken.None);
        var after = await MailsAsync();
        var env = await GetAsync<LaboEnvironmentDto>(_Lea, $"/api/labo/environments/{created.Id}");
        await using (var db = await Contexts().CreateDbContextAsync())
        {
            var row = await db.LaboEnvironments.AsNoTracking().SingleAsync(e => e.Id == created.Id);
            Assert.Multiple(() =>
            {
                Assert.That(before.Count(m => m.Subject.Contains("expire le", StringComparison.Ordinal)), Is.EqualTo(1), "rappel avant l'expiration, une fois");
                Assert.That(before.All(m => m.Recipient == "lea.garnier@example.com"), Is.True, "e-mail du compte local, gardé sur l'environnement");
                Assert.That(after.Count(m => m.Subject.Contains("a expiré", StringComparison.Ordinal)), Is.EqualTo(1), "mail d'expiration, une fois");
                Assert.That(env.State, Is.EqualTo(LaboState.Expired));
                Assert.That(row is { ReminderSentAt: not null, ExpiredNoticeAt: not null, DeletionNoticeAt: null }, Is.True, "horodatage de chaque rappel");
            });
        }

        // An extension resets the reminders and makes the environment usable again.
        var extended = await SendAsync<LaboEnvironmentDto>(_Lea, HttpMethod.Post, $"/api/labo/environments/{created.Id}/extend", new { });
        Assert.That(extended.State, Is.EqualTo(LaboState.Ready));
        await DeleteAsync(_Lea, created.Id);
        return;

        async Task SetDatesAsync(DateTimeOffset createdAt, DateTimeOffset expiresAt)
        {
            await using var db = await Contexts().CreateDbContextAsync();
            await db.LaboEnvironments.Where(e => e.Id == created.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(e => e.CreatedAt, createdAt).SetProperty(e => e.ExpiresAt, expiresAt));
        }

        async Task<IReadOnlyList<NotificationDto>> MailsAsync() =>
            (await GetAsync<NotificationPage>(_Admin, "/api/notifications?search=" + Uri.EscapeDataString("« echeance »"))).Items
            .Where(n => n.Channel == NotificationChannel.Email).ToList();
    }

    // ------------------------------------------------------------------------------------------- VLAN, VMID, reprise

    [Test]
    public async Task Create_WhenVlanPerEnvironment_ShouldGiveEachEnvironmentItsOwnTagAndRefuseWhenTheRangeIsUsedUp()
    {
        var settings = await GetAsync<LaboSettingsDto>(_Admin, "/api/labo/admin/settings");
        var created = new List<LaboEnvironmentDto>();
        try
        {
            await SaveSettingsAsync(settings with { VlanPerEnvironment = true, VlanRangeStart = 200, VlanRangeEnd = 201 });
            foreach (var name in new[] { "vlan-a", "vlan-b" })
            {
                var env = await SendAsync<LaboEnvironmentDto>(_Admin, HttpMethod.Post, "/api/labo/environments",
                    new LaboCreateRequest { TemplateVmId = 9003, Name = name, Days = 5 });
                created.Add(env);
                await WaitJobAsync(env.JobId!);
            }

            var exhausted = await _Admin.PostAsJsonAsync("/api/labo/environments", new LaboCreateRequest { TemplateVmId = 9003, Name = "vlan-c", Days = 5 });
            var tags = new List<int?>();
            foreach (var env in created)
            {
                var vm = (await GetAsync<LaboEnvironmentDto>(_Admin, $"/api/labo/environments/{env.Id}")).Vms.Single();
                tags.Add((await GetAsync<GuestDetailDto>(_Admin, $"/api/datacenters/{_Datacenter.Id}/guests/{vm.VmId}")).Networks.Single().VlanTag);
            }

            var audit = await _Admin.GetStringAsync("/api/audit?action=" + AuditActions.LaboEnvironment);
            await Assert.MultipleAsync(async () =>
            {
                Assert.That(created.Select(e => e.VlanTag), Is.EqualTo(new int?[] { 200, 201 }), "plus petit VLAN libre");
                Assert.That(tags, Is.EqualTo(new int?[] { 200, 201 }), "net0 des clones");
                Assert.That(exhausted.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
                Assert.That((await ErrorAsync(exhausted))?.Message, Does.Contain("200").And.Contain("201"));
                Assert.That(audit, Does.Contain("Plus aucun VLAN libre"), "refus tracé dans l'audit");
            });
        }
        finally
        {
            foreach (var env in created)
                await DeleteAsync(_Admin, env.Id);
            await SaveSettingsAsync(settings);
        }
    }

    [Test]
    public async Task Create_WhenFixedIpIsOn_ShouldGiveEachVmAFreeIpOnTheVlanOfItsProfile()
    {
        // Developer -> VLAN 20: the "vnet20" VNet of the fake Proxmox (10.x.20.0/24, gateway .1).
        await SetSettingAsync(LaboCatalog.FixedIp.Key, "true");
        await SetSettingAsync(LaboCatalog.ProfileVlans.Key, $"{Profiles.Developpeur} : 20");
        var created = new List<(HttpClient Client, LaboEnvironmentDto Env)>();
        try
        {
            // Two people (16 GB RAM quota each), two creations of 2 VMs one after the other.
            foreach (var (client, name) in new[] { (_Lea, "ipfixe-a"), (_Paul, "ipfixe-b") })
            {
                var env = await SendAsync<LaboEnvironmentDto>(client, HttpMethod.Post, "/api/labo/environments", new LaboCreateRequest { ModelId = _Combo.Id, Name = name, Days = 5 });
                created.Add((client, env));
                await WaitJobAsync(env.JobId!);
            }

            var addresses = new List<(string Address, string? Gateway, int? Tag)>();
            foreach (var (client, env) in created)
            {
                foreach (var vm in (await GetAsync<LaboEnvironmentDto>(client, $"/api/labo/environments/{env.Id}")).Vms)
                {
                    var nic = (await GetAsync<CloudInitDto>(_Admin, $"/api/datacenters/{_Datacenter.Id}/guests/{vm.VmId}/cloudinit")).Nics.Single(n => n.Key == "net0");
                    var detail = await GetAsync<GuestDetailDto>(_Admin, $"/api/datacenters/{_Datacenter.Id}/guests/{vm.VmId}");
                    addresses.Add((nic.Address ?? "", nic.Gateway, detail.Networks.Single().VlanTag));
                }
            }

            var octets = addresses.Select(a => int.Parse(a.Address.Split('/')[0].Split('.')[3], System.Globalization.CultureInfo.InvariantCulture)).ToList();
            await Assert.MultipleAsync(() =>
            {
                Assert.That(addresses, Has.Count.EqualTo(4), "deux VM par environnement");
                Assert.That(addresses.Select(a => a.Address), Is.Unique, "jamais la même IP deux fois, même entre deux créations");
                Assert.That(addresses.Select(a => a.Address), Has.All.Matches(@"^10\.0\.120\.\d+/24$"), "dans le réseau du VLAN 20");
                Assert.That(addresses.Select(a => a.Gateway), Has.All.Matches(@"^10\.0\.120\.1$"));
                Assert.That(addresses.Select(a => a.Tag), Has.All.EqualTo(20), "VLAN du profil sur net0");
                Assert.That(octets, Has.All.InRange(2, 254).And.Not.InRange(151, 199).And.Not.EqualTo(1), "hors plage DHCP et passerelle");
                return Task.CompletedTask;
            });
        }
        finally
        {
            foreach (var (client, env) in created)
                await DeleteAsync(client, env.Id);
            await ResetSettingAsync(LaboCatalog.FixedIp.Key);
            await ResetSettingAsync(LaboCatalog.ProfileVlans.Key);
        }
    }

    [Test]
    public async Task Create_WhenTwoPeopleCreateAtTheSameTime_ShouldNeverGiveTheSameIpTwice()
    {
        await SetSettingAsync(LaboCatalog.FixedIp.Key, "true");
        await SetSettingAsync(LaboCatalog.ProfileVlans.Key, $"{Profiles.Developpeur} : 20");
        var created = new List<(HttpClient Client, LaboEnvironmentDto Env)>();
        try
        {
            // Two creations started together (risk: "same IP as another environment").
            var pairs = new[] { (_Lea, "ipsimul-a"), (_Paul, "ipsimul-b") };
            var envs = await Task.WhenAll(pairs.Select(p =>
                SendAsync<LaboEnvironmentDto>(p.Item1, HttpMethod.Post, "/api/labo/environments", new LaboCreateRequest { ModelId = _Combo.Id, Name = p.Item2, Days = 5 })));
            created.AddRange(pairs.Select((p, i) => (p.Item1, envs[i])));
            await Task.WhenAll(envs.Select(e => WaitJobAsync(e.JobId!)));

            var addresses = new List<string>();
            foreach (var (client, env) in created)
            {
                foreach (var vm in (await GetAsync<LaboEnvironmentDto>(client, $"/api/labo/environments/{env.Id}")).Vms)
                    addresses.Add((await GetAsync<CloudInitDto>(_Admin, $"/api/datacenters/{_Datacenter.Id}/guests/{vm.VmId}/cloudinit")).Nics.Single(n => n.Key == "net0").Address ?? "");
            }

            Assert.That(addresses, Has.Count.EqualTo(4).And.Unique.And.All.Matches(@"^10\.0\.120\.\d+/24$"));
        }
        finally
        {
            foreach (var (client, env) in created)
                await DeleteAsync(client, env.Id);
            await ResetSettingAsync(LaboCatalog.FixedIp.Key);
            await ResetSettingAsync(LaboCatalog.ProfileVlans.Key);
        }
    }

    [Test]
    public async Task Create_WhenFixedIpIsOnAndTheVlanHasNoNetwork_ShouldRefuseBeforeAnyCloneAndKeepNothing()
    {
        await SetSettingAsync(LaboCatalog.FixedIp.Key, "true");
        await SetSettingAsync(LaboCatalog.ProfileVlans.Key, $"{Profiles.Developpeur} : 3999");
        try
        {
            var refused = await _Lea.PostAsJsonAsync("/api/labo/environments", new LaboCreateRequest { ModelId = _Combo.Id, Name = "ipfixe-sans-reseau", Days = 5 });
            var mine = await GetAsync<AccueilLaboDto>(_Lea, "/api/labo/accueil");
            await Assert.MultipleAsync(async () =>
            {
                Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
                Assert.That((await ErrorAsync(refused))?.Message, Does.Contain("3999"));
                Assert.That(mine.Environments.Select(e => e.Name), Does.Not.Contain("ipfixe-sans-reseau"), "l'environnement n'est pas gardé en création");
            });
        }
        finally
        {
            await ResetSettingAsync(LaboCatalog.FixedIp.Key);
            await ResetSettingAsync(LaboCatalog.ProfileVlans.Key);
        }
    }

    [Test]
    public async Task Create_WhenFixedIpIsOff_ShouldKeepDhcpEvenWithAProfileVlan()
    {
        await SetSettingAsync(LaboCatalog.ProfileVlans.Key, $"{Profiles.Developpeur} : 20");
        LaboEnvironmentDto? env = null;
        try
        {
            env = await SendAsync<LaboEnvironmentDto>(_Lea, HttpMethod.Post, "/api/labo/environments", new LaboCreateRequest { TemplateVmId = 9003, Name = "dhcp-vlan", Days = 5 });
            await WaitJobAsync(env.JobId!);
            var vm = (await GetAsync<LaboEnvironmentDto>(_Lea, $"/api/labo/environments/{env.Id}")).Vms.Single();
            var nic = (await GetAsync<CloudInitDto>(_Admin, $"/api/datacenters/{_Datacenter.Id}/guests/{vm.VmId}/cloudinit")).Nics.Single(n => n.Key == "net0");
            var detail = await GetAsync<GuestDetailDto>(_Admin, $"/api/datacenters/{_Datacenter.Id}/guests/{vm.VmId}");
            Assert.Multiple(() =>
            {
                Assert.That(nic.Mode, Is.EqualTo(CloudInitAddressMode.Dhcp), "DHCP d'office");
                Assert.That(detail.Networks.Single().VlanTag, Is.EqualTo(20), "le VLAN du profil vaut aussi sans IP fixe");
            });
        }
        finally
        {
            if (env is not null)
                await DeleteAsync(_Lea, env.Id);
            await ResetSettingAsync(LaboCatalog.ProfileVlans.Key);
        }
    }

    [Test]
    public async Task Create_WhenTwoCreationsStartAtOnce_ShouldBothSucceedWithDistinctVmIds()
    {
        var requests = new[] { "simultane-a", "simultane-b" }.Select(name => SendAsync<LaboEnvironmentDto>(_Admin, HttpMethod.Post, "/api/labo/environments",
            new LaboCreateRequest { ModelId = _Combo.Id, Name = name, Days = 5 }));
        LaboEnvironmentDto[] created = [];
        try
        {
            created = await Task.WhenAll(requests);
            foreach (var env in created)
                await WaitJobAsync(env.JobId!);

            var vms = new List<int>();
            foreach (var env in created)
            {
                var fresh = await GetAsync<LaboEnvironmentDto>(_Admin, $"/api/labo/environments/{env.Id}");
                Assert.That(fresh.State, Is.EqualTo(LaboState.Ready), fresh.LastError);
                vms.AddRange(fresh.Vms.Select(v => v.VmId));
            }

            Assert.That(vms, Has.Count.EqualTo(4).And.Unique, "chaque clone a son propre VMID");
        }
        finally
        {
            foreach (var env in created)
                await CleanUpAsync(env.Id);
        }
    }

    [Test]
    public async Task RecoverInterrupted_WhenAnEnvironmentWasLeftCreatingOrDeleting_ShouldMarkItFailedWithoutDestroyingAnything()
    {
        var now = DateTimeOffset.UtcNow;
        await using (var db = await Contexts().CreateDbContextAsync())
        {
            db.LaboEnvironments.AddRange(Row("coupe-creation", LaboState.Creating, now.AddHours(-1)), Row("coupe-suppression", LaboState.Deleting, now.AddDays(-3)),
                Row("tout-juste", LaboState.Creating, now.AddMinutes(1)));
            await db.SaveChangesAsync();
        }

        var recovered = await _Factory.Services.GetRequiredService<ILaboService>().RecoverInterruptedAsync(now, CancellationToken.None);

        var creating = await GetAsync<LaboEnvironmentDto>(_Admin, "/api/labo/environments/coupe-creation");
        var deleting = await GetAsync<LaboEnvironmentDto>(_Admin, "/api/labo/environments/coupe-suppression");
        var fresh = await GetAsync<LaboEnvironmentDto>(_Admin, "/api/labo/environments/tout-juste");
        Assert.Multiple(() =>
        {
            Assert.That(recovered, Is.EqualTo(2));
            Assert.That(creating.State, Is.EqualTo(LaboState.Failed));
            Assert.That(creating.LastError, Is.Not.Empty, "message qui dit quoi faire");
            Assert.That(deleting.State, Is.EqualTo(LaboState.Failed));
            Assert.That(fresh.State, Is.EqualTo(LaboState.Creating), "création lancée après le démarrage : son job va partir");
        });

        await using (var db = await Contexts().CreateDbContextAsync())
            await db.LaboEnvironments.Where(e => e.Id == "coupe-creation" || e.Id == "coupe-suppression" || e.Id == "tout-juste").ExecuteDeleteAsync();
        return;

        LaboEnvironmentRow Row(string id, LaboState state, DateTimeOffset createdAt) => new()
        {
            Id = id, Name = id, OwnerId = "local:admin", OwnerName = "admin", DatacenterId = _Datacenter.Id, ModelName = "Combo", State = state,
            CreatedAt = createdAt, ExpiresAt = createdAt.AddDays(5)
        };
    }

    // ------------------------------------------------------------------------------------------- Pool Proxmox

    [Test]
    public async Task SaveSettings_WhenThePoolIsMissing_ShouldCreateItInProxmoxAndKeepTheNewSettings()
    {
        var settings = await GetAsync<LaboSettingsDto>(_Admin, "/api/labo/admin/settings");
        try
        {
            var saved = await SaveSettingsAsync(settings with { Pool = "labo-v2", LifetimeDays = 21, ExtensionDays = 14, MaxExtensions = 3, NodeRamMaxPercent = 80 });
            using var fake = _Factory.CreateFakePveClient();
            var pools = await fake.GetStringAsync("api2/json/pools");
            var invalid = await _Admin.PutAsJsonAsync("/api/labo/admin/settings", settings with { VlanPerEnvironment = true });

            Assert.Multiple(() =>
            {
                Assert.That(pools, Does.Contain("\"labo-v2\""), "pool créé dans Proxmox");
                Assert.That(saved is { Pool: "labo-v2", LifetimeDays: 21, ExtensionDays: 14, MaxExtensions: 3, NodeRamMaxPercent: 80 }, Is.True);
                Assert.That(invalid.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "VLAN par environnement sans plage");
            });
        }
        finally
        {
            await SaveSettingsAsync(settings);
        }
    }

    [Test]
    public async Task Labo_WhenItsDatacenterIsAnUnarmedProduction_ShouldRefuseWithoutLeavingAnythingThenWorkOnceArmedWithTheCode()
    {
        var settings = await GetAsync<LaboSettingsDto>(_Admin, "/api/labo/admin/settings");
        var production = await ApiFactory.CreateDatacenterAsync(_Admin);
        try
        {
            // Missing pool: creating it requires arming, and nothing is half saved.
            var refused = await _Admin.PutAsJsonAsync("/api/labo/admin/settings", settings with { DatacenterId = production.Id, Pool = "labo-prod" });
            var unchanged = await GetAsync<LaboSettingsDto>(_Admin, "/api/labo/admin/settings");
            await _Admin.ArmAsync(production.Id);
            await SaveSettingsAsync(settings with { DatacenterId = production.Id, Pool = "labo-prod" });

            // Creation without arming: refused, with no environment left "being created"; armed with the code, it goes through.
            var locked = await _Lea.PostAsJsonAsync("/api/labo/environments", new LaboCreateRequest { TemplateVmId = 9003, Name = "non-arme", Days = 5 });
            var accueil = await GetAsync<AccueilLaboDto>(_Lea, "/api/labo/accueil");
            await _Lea.ArmLaboAsync();
            var created = await SendAsync<LaboEnvironmentDto>(_Lea, HttpMethod.Post, "/api/labo/environments",
                new LaboCreateRequest { TemplateVmId = 9003, Name = "non-arme", Days = 5 });
            await WaitJobAsync(created.JobId!);
            await DeleteAsync(_Lea, created.Id);

            await Assert.MultipleAsync(async () =>
            {
                Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
                Assert.That((await ErrorAsync(refused))?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
                Assert.That(unchanged.DatacenterId, Is.EqualTo(_Datacenter.Id), "réglages inchangés");
                Assert.That(locked.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
                Assert.That((await ErrorAsync(locked))?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
                Assert.That(accueil.Environments.Select(e => e.Name), Does.Not.Contain("non-arme"), "aucun environnement fantôme");
            });
        }
        finally
        {
            await SaveSettingsAsync(settings);
        }
    }

    [Test]
    public async Task Extend_WhenTheDatacenterIsNoLongerArmed_ShouldSaveItAndWarnThatTheVmNotesWereNotWritten()
    {
        var settings = await GetAsync<LaboSettingsDto>(_Admin, "/api/labo/admin/settings");
        var production = await ApiFactory.CreateDatacenterAsync(_Admin);
        try
        {
            await _Admin.ArmAsync(production.Id);
            await SaveSettingsAsync(settings with { DatacenterId = production.Id, Pool = "labo-prolonge" });
            await _Lea.ArmLaboAsync();
            var created = await SendAsync<LaboEnvironmentDto>(_Lea, HttpMethod.Post, "/api/labo/environments",
                new LaboCreateRequest { TemplateVmId = 9003, Name = "prolonge-sans-armement", Days = 5 });
            await WaitJobAsync(created.JobId!);

            var armed = await SendAsync<LaboEnvironmentDto>(_Lea, HttpMethod.Post, $"/api/labo/environments/{created.Id}/extend", new LaboExtendRequest { Days = 3 });
            (await _Admin.DeleteAsync($"/api/datacenters/{production.Id}/arming")).EnsureSuccessStatusCode();
            (await _Lea.DeleteAsync("/api/labo/arming")).EnsureSuccessStatusCode();
            var unarmed = await SendAsync<LaboEnvironmentDto>(_Lea, HttpMethod.Post, $"/api/labo/environments/{created.Id}/extend", new LaboExtendRequest { Days = 3 });

            Assert.Multiple(() =>
            {
                Assert.That(armed.Warning, Is.Null, "armé : les notes sont écrites, rien à dire");
                Assert.That(unarmed.ExpiresAt, Is.GreaterThan(armed.ExpiresAt), "la prolongation est bien enregistrée");
                Assert.That(unarmed.Warning, Is.EqualTo(global::Entities.Resources.Messages.Labo_Warning_ExtendedNotesNotWritten));
            });
            await _Lea.ArmLaboAsync();
            await DeleteAsync(_Lea, created.Id);
            await _Lea.DeleteAsync("/api/labo/arming");
        }
        finally
        {
            await SaveSettingsAsync(settings);
        }
    }

    // ------------------------------------------------------------------------------------------- Clean state after the first startup

    [Test]
    public async Task Create_WhenTheTemplateHasNoQemuAgent_ShouldNotWaitAndTakeTheCleanStateWithoutRamWithANotice()
    {
        // Template without the "agent" option: the agent will never answer, the wait (15 min by default) would be wasted.
        using var fake = _Factory.CreateFakePveClient();
        var node = (await GetAsync<GuestDetailDto>(_Admin, $"/api/datacenters/{_Datacenter.Id}/guests/9005")).Summary.Node;
        (await fake.PutAsync($"api2/json/nodes/{node}/qemu/9005/config", new FormUrlEncodedContent(new Dictionary<string, string> { ["agent"] = "0" })))
            .EnsureSuccessStatusCode();
        var line = await AddAccessAsync(9005, LaboPrincipalType.Everyone, "");
        try
        {
            var created = await SendAsync<LaboEnvironmentDto>(_Admin, HttpMethod.Post, "/api/labo/environments",
                new LaboCreateRequest { TemplateVmId = 9005, Name = "sans-agent", Days = 5 });
            var job = await WaitJobAsync(created.JobId!, JobState.Warning);
            var env = await GetAsync<LaboEnvironmentDto>(_Admin, $"/api/labo/environments/{created.Id}");
            var snapshots = await GetAsync<IReadOnlyList<SnapshotDto>>(_Admin, $"/api/datacenters/{_Datacenter.Id}/guests/{env.Vms.Single().VmId}/snapshots");

            Assert.Multiple(() =>
            {
                Assert.That(env.State, Is.EqualTo(LaboState.Ready), "l'environnement est utilisable");
                Assert.That(env.Notice, Does.Contain(env.Vms.Single().Name), "avertissement sur la fiche");
                Assert.That(job.Steps.Single(s => s.State == JobState.Error).Message, Does.Contain("agent"), "l'étape d'attente dit pourquoi");
                Assert.That(snapshots.Single(s => s.Name == LaboRules.CleanSnapshot).IncludesRam, Is.False, "état propre sans la RAM");
            });
            await DeleteAsync(_Admin, env.Id);
        }
        finally
        {
            await fake.PutAsync($"api2/json/nodes/{node}/qemu/9005/config", new FormUrlEncodedContent(new Dictionary<string, string> { ["agent"] = "1" }));
            await SendAsync<bool>(_Admin, HttpMethod.Delete, $"/api/labo/admin/template-access/{line.Id}", null);
        }
    }

    // ------------------------------------------------------------------------------------------- Outils

    private static LaboModelVm Vm(int template, string role) => new() { TemplateVmId = template, Role = role };

    private IDbContextFactory<WilcoDbContext> Contexts() => _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();

    private async Task<LaboTemplateAccessDto> AddAccessAsync(int template, LaboPrincipalType type, string principal) =>
        await SendAsync<LaboTemplateAccessDto>(_Admin, HttpMethod.Post, "/api/labo/admin/template-access",
            new LaboTemplateAccessRequest { TemplateVmId = template, PrincipalType = type, PrincipalId = principal });

    private Task SetSettingAsync(string key, string value) =>
        SendAsync<SettingDto>(_Admin, HttpMethod.Put, "/api/settings/" + key, new SettingUpdateRequest { Value = value });

    private async Task ResetSettingAsync(string key) => await _Admin.DeleteAsync("/api/settings/" + key);

    private async Task<LaboSettingsDto> SaveSettingsAsync(LaboSettingsDto settings) =>
        await SendAsync<LaboSettingsDto>(_Admin, HttpMethod.Put, "/api/labo/admin/settings", settings);

    private async Task<TemporaryPasswordDto> CreateUserAsync(string login, string name, string email) =>
        await SendAsync<TemporaryPasswordDto>(_Admin, HttpMethod.Post, "/api/rights/users", new UserUpsertRequest { Login = login, DisplayName = name, Email = email });

    /// <summary>Account that replaced its temporary password: its rights are active.</summary>
    private async Task<HttpClient> ActivateAsync(TemporaryPasswordDto created)
    {
        var client = Client("user:" + created.User.Id, created.User.Login, []);
        await SendAsync<bool>(client, HttpMethod.Post, "/api/me/password", new PasswordChangeRequest { CurrentPassword = created.Password, NewPassword = NewPassword });
        return client;
    }

    private async Task DeleteAsync(HttpClient client, string id)
    {
        var deleting = await SendAsync<LaboEnvironmentDto>(client, HttpMethod.Delete, $"/api/labo/environments/{id}", null);
        await WaitJobAsync(deleting.JobId!);
    }

    /// <summary>Deletes one of the admin's environments and waits for the end of its job, without asserting the state of the environment or of the job.</summary>
    private async Task CleanUpAsync(string id)
    {
        var response = await _Admin.DeleteAsync($"/api/labo/environments/{id}");
        if (!response.IsSuccessStatusCode)
            return;
        var deleting = (await response.Content.ReadFromJsonAsync<ApiResponse<LaboEnvironmentDto>>(ApiFactory.Json))?.Data;
        if (deleting?.JobId is { } job)
            await WaitJobEndAsync(job);
    }

    private async Task WaitJobEndAsync(string id)
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (DateTime.UtcNow < deadline)
        {
            var job = (await _Admin.GetFromJsonAsync<ApiResponse<JobDto>>($"/api/jobs/{id}", ApiFactory.Json))?.Data;
            if (job is null || job.IsFinished)
                return;
            await Task.Delay(100);
        }
    }

    private async Task<JobDto> WaitJobAsync(string id, JobState expected = JobState.Ok)
    {
        var deadline = DateTime.UtcNow.AddSeconds(45);
        while (DateTime.UtcNow < deadline)
        {
            var job = (await _Admin.GetFromJsonAsync<ApiResponse<JobDto>>($"/api/jobs/{id}", ApiFactory.Json))!.Data!;
            if (job.IsFinished)
            {
                Assert.That(job.State, Is.EqualTo(expected), string.Join(" | ", job.Steps.Where(s => s.Message is not null).Select(s => s.Label + " : " + s.Message)));
                return job;
            }

            await Task.Delay(100);
        }

        Assert.Fail($"Job {id} non terminé à temps");
        return null!;
    }

    private static async Task<ErrorDetail?> ErrorAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<ApiResponse<object>>(ApiFactory.Json))?.Error;

    private static Task<T> GetAsync<T>(HttpClient client, string url) => client.GetDataAsync<T>(url);

    private static async Task<T> SendAsync<T>(HttpClient client, HttpMethod method, string url, object? payload)
    {
        using var request = new HttpRequestMessage(method, url) { Content = payload is null ? null : JsonContent.Create(payload, payload.GetType(), options: ApiFactory.Json) };
        var response = await client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, $"{method} {url} : {body.Error?.Message}");
        return body.Data!;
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
}
