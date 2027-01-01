using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Entities.Constants;
using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using LaboCatalog = Entities.Settings.LaboSettings;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Lab safeguards end to end against the fake Proxmox, with real accounts (Local mode): Lab datacenter frozen as long as
///     environments remain, each environment read and deleted on its own datacenter, Lab datacenter not deletable,
///     "Grant extensions" and "Administer the Lab" alone, templates reserved to a custom role, requests closed with their
///     environment, deletion refused without a stuck environment, no operation during a job, distinct VM names, configurable personal
///     snapshots.
/// </summary>
[TestFixture]
public sealed class LaboSafetyIntegrationTests
{
    private const string NewPassword = "Bleu-Horizon-2026";
    private static readonly byte[] _Key = RandomNumberGenerator.GetBytes(48);
    private readonly List<HttpClient> _Clients = [];
    private ApiFactory _Factory = null!;
    private DatacenterDto _Datacenter = null!;

    /// <summary>Server configuration administrator (DevOps role).</summary>
    private HttpClient _Admin = null!;

    /// <summary>Léa: developer (Lab).</summary>
    private HttpClient _Lea = null!;

    private string _LeaId = "";

    /// <summary>Custom role "Grant extensions" only.</summary>
    private HttpClient _Approver = null!;

    /// <summary>Custom role "Administer the Lab" only, without "See the infrastructure".</summary>
    private HttpClient _LaboAdmin = null!;

    /// <summary>Custom role "Use the Lab" (templates reserved to this role).</summary>
    private HttpClient _Tester = null!;

    private RoleDto _TesterRole = null!;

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
        await SendAsync<SettingDto>(_Admin, HttpMethod.Put, "/api/settings/" + LaboCatalog.StabilizationSeconds.Key, new SettingUpdateRequest { Value = "0" });
        await SaveSettingsAsync(new LaboSettingsDto { DatacenterId = _Datacenter.Id, Pool = "labo", Bridge = "vmbr1" });
        foreach (var template in new[] { 9002, 9003 })
        {
            await SendAsync<LaboTemplateAccessDto>(_Admin, HttpMethod.Post, "/api/labo/admin/template-access",
                new LaboTemplateAccessRequest { TemplateVmId = template, PrincipalType = LaboPrincipalType.Everyone, PrincipalId = "" });
        }

        var lea = await CreateUserAsync("lea.garnier", "Léa Garnier", "lea.garnier@example.com");
        _LeaId = "user:" + lea.User.Id;
        await AssignAsync(lea, Profiles.Developpeur, ScopeType.Labo);
        _Lea = await ActivateAsync(lea);

        var approver = await CreateUserAsync("marc.it", "Marc IT", "marc.it@example.com");
        await AssignAsync(approver, (await CreateRoleAsync("Approbateur labo", Capabilities.LaboExtensions)).Id, ScopeType.All);
        _Approver = await ActivateAsync(approver);

        var laboAdmin = await CreateUserAsync("nina.labo", "Nina Labo", "nina.labo@example.com");
        await AssignAsync(laboAdmin, (await CreateRoleAsync("Responsable labo", Capabilities.Administration)).Id, ScopeType.All);
        _LaboAdmin = await ActivateAsync(laboAdmin);

        var tester = await CreateUserAsync("theo.test", "Théo Test", "theo.test@example.com");
        _TesterRole = await CreateRoleAsync("Testeurs labo", Capabilities.LaboUse);
        await AssignAsync(tester, _TesterRole.Id, ScopeType.Labo);
        _Tester = await ActivateAsync(tester);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Admin.Dispose();
        _Clients.ForEach(c => c.Dispose());
        await _Factory.DisposeAsync();
    }

    // ------------------------------------------------------------------------------------------- Lab datacenter

    [Test]
    public async Task SaveSettings_WhenEnvironmentsRemainOnTheLaboDatacenter_ShouldRefuseToMoveTheLaboUntilTheyAreDeleted()
    {
        var settings = await GetAsync<LaboSettingsDto>(_Admin, "/api/labo/admin/settings");
        var other = await ApiFactory.CreateDatacenterAsync(_Admin, DatacenterProtection.Test);
        var env = await CreateAsync(_Lea, "reste-ici");
        try
        {
            var refused = await _Admin.PutAsJsonAsync("/api/labo/admin/settings", settings with { DatacenterId = other.Id });
            var unchanged = await GetAsync<LaboSettingsDto>(_Admin, "/api/labo/admin/settings");
            var datacenters = await GetAsync<IReadOnlyList<LaboDatacenterDto>>(_Admin, "/api/labo/admin/datacenters");
            var audit = await _Admin.GetStringAsync("/api/audit?action=" + AuditActions.LaboSettings);

            await Assert.MultipleAsync(async () =>
            {
                Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
                Assert.That((await ErrorAsync(refused))?.Message, Does.Contain(_Datacenter.Name), "le refus dit où sont les environnements");
                Assert.That(unchanged.DatacenterId, Is.EqualTo(_Datacenter.Id), "réglages inchangés");
                Assert.That(datacenters.Single(d => d.Id == _Datacenter.Id).Environments, Is.EqualTo(1), "la page Réglages voit l'environnement");
                Assert.That(datacenters.Single(d => d.Id == other.Id).Environments, Is.Zero);
                Assert.That(audit, Does.Contain("changement du datacenter du labo refusé"), "refus tracé");
            });

            // No environment left: the Lab can change datacenter.
            await DeleteAsync(_Lea, env.Id);
            var moved = await SaveSettingsAsync(settings with { DatacenterId = other.Id });
            Assert.That(moved.DatacenterId, Is.EqualTo(other.Id));
        }
        finally
        {
            await SaveSettingsAsync(settings);
            await _Admin.DeleteAsync($"/api/datacenters/{other.Id}");
        }
    }

    [Test]
    public async Task Quotas_WhenReadInEnglish_ShouldNameBuiltInRolesLikeTheRightsPage()
    {
        var names = new Dictionary<string, string>();
        foreach (var language in new[] { "fr", "en-GB" })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/labo/admin/quotas");
            request.Headers.AcceptLanguage.ParseAdd(language);
            var response = await _Admin.SendAsync(request);
            var body = await response.Content.ReadFromJsonAsync<ApiResponse<IReadOnlyList<LaboQuotaDto>>>(ApiFactory.Json);
            foreach (var quota in body!.Data!)
                names[language + ":" + quota.Profile] = quota.RoleName!;
        }

        Assert.Multiple(() =>
        {
            Assert.That(names["fr:" + Profiles.Developpeur], Is.EqualTo("Développeur"));
            Assert.That(names["en-GB:" + Profiles.Developpeur], Is.EqualTo("Developer"));
            Assert.That(names["en-GB:" + Profiles.AdminInfra], Is.EqualTo("Infra admin"));
        });
    }

    [Test]
    public async Task TemplateAccess_WhenTheLaboDatacenterIsUnreachable_ShouldSayItAndMarkNoTemplateAbsent()
    {
        var other = await SendAsync<DatacenterDto>(_Admin, HttpMethod.Post, "/api/datacenters",
            ApiFactory.FakeDatacenter("Labo coupé", DatacenterProtection.Test) with { ApiUrl = "http://coupe-pve.test:8006" });
        await SetLaboDatacenterAsync(other.Id);
        _Factory.Network.Kill("coupe-pve.test");
        try
        {
            var page = await GetAsync<LaboTemplateAccessPageDto>(_Admin, "/api/labo/admin/template-access");

            Assert.Multiple(() =>
            {
                Assert.That(page.Reachable, Is.False);
                Assert.That(page.Datacenter?.Name, Is.EqualTo("Labo coupé"));
                Assert.That(page.Templates.Any(t => !t.Present), Is.False, "aucun template déclaré absent faute d'inventaire");
            });
        }
        finally
        {
            _Factory.Network.Revive("coupe-pve.test");
            await SetLaboDatacenterAsync(_Datacenter.Id);
            await _Admin.DeleteAsync($"/api/datacenters/{other.Id}");
        }

        Assert.That((await GetAsync<LaboTemplateAccessPageDto>(_Admin, "/api/labo/admin/template-access")).Reachable, Is.True, "datacenter lisible : comme avant");
    }

    [Test]
    public async Task Schedule_WhenAnEnvironmentLivesOnAnotherDatacenterThanTheLabo_ShouldReadAndDeleteItOnItsOwnDatacenter()
    {
        var env = await CreateAsync(_Lea, "ancien-dc");
        var vmId = (await GetAsync<LaboEnvironmentDto>(_Lea, $"/api/labo/environments/{env.Id}")).Vms.Single().VmId;
        // Lab moved to another datacenter before this safeguard (settings written in the database), unreachable since: the environment itself stayed
        // on the datacenter where it was created.
        var other = await SendAsync<DatacenterDto>(_Admin, HttpMethod.Post, "/api/datacenters",
            ApiFactory.FakeDatacenter("Autre labo", DatacenterProtection.Test) with { ApiUrl = "http://autre-pve.test:8006" });
        await SetLaboDatacenterAsync(other.Id);
        _Factory.Network.Kill("autre-pve.test");
        try
        {
            var accueil = await GetAsync<AccueilLaboDto>(_Lea, "/api/labo/accueil");
            Assert.That(accueil.Environments.Single(e => e.Id == env.Id).Vms.Single().Status, Is.EqualTo("running"),
                "lu sur son datacenter, pas sur celui du labo");

            // Long expired: the scheduler deletes it, VMs included, on its datacenter.
            await using (var db = await Contexts().CreateDbContextAsync())
            {
                await db.LaboEnvironments.Where(e => e.Id == env.Id).ExecuteUpdateAsync(set => set.SetProperty(e => e.State, LaboState.Expired)
                    .SetProperty(e => e.ExpiresAt, DateTimeOffset.UtcNow.AddDays(-30)).SetProperty(e => e.ExpiredNoticeAt, DateTimeOffset.UtcNow.AddDays(-30)));
            }

            await _Factory.Services.GetRequiredService<ILaboService>().RunScheduleAsync(DateTimeOffset.Now, CancellationToken.None);
            var job = _Factory.Services.GetRequiredService<IJobRunner>().GetRecent().First(j => j.Title == global::Entities.Services.FrenchText.Elide($"Supprimer {env.Name}"));
            await WaitJobAsync(job.Id);

            var gone = await _Lea.GetAsync($"/api/labo/environments/{env.Id}");
            var guest = await _Admin.GetAsync($"/api/datacenters/{_Datacenter.Id}/guests/{vmId}");
            Assert.Multiple(() =>
            {
                Assert.That(job.DatacenterId, Is.EqualTo(_Datacenter.Id), "job (et armement) sur le datacenter de l'environnement");
                Assert.That(gone.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "environnement supprimé");
                Assert.That(guest.IsSuccessStatusCode, Is.False, "VM détruite dans Proxmox, pas laissée orpheline");
            });
        }
        finally
        {
            _Factory.Network.Revive("autre-pve.test");
            await SetLaboDatacenterAsync(_Datacenter.Id);
            await _Admin.DeleteAsync($"/api/datacenters/{other.Id}");
        }
    }

    /// <summary>A pass of the scheduler opens its environment alone: neither its technical account nor another VM of the datacenter.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task Schedule_WhenTheLaboIsOnAProduction_ShouldExpireThenDeleteWithoutArmingItsAccount(bool passkeys)
    {
        var env = await CreateAsync(_Lea, passkeys ? "prod-passkey" : "prod-code");
        var vmId = (await GetAsync<LaboEnvironmentDto>(_Lea, $"/api/labo/environments/{env.Id}")).Vms.Single().VmId;
        var labo = _Factory.Services.GetRequiredService<ILaboService>();
        var arming = _Factory.Services.GetRequiredService<IArmingService>();
        var armed = new List<bool>();
        await SetProtectionAsync(DatacenterProtection.Production);
        if (passkeys)
            await ProductionPasskeyTestSetup.SetAsync(_Factory.Services, true);
        try
        {
            var record = await _Factory.Services.GetRequiredService<IInventoryService>().GetDatacenterAsync(_Datacenter.Id, CancellationToken.None);
            await ExpireAsync(LaboState.Ready, DateTimeOffset.UtcNow.AddMinutes(-1));
            await labo.RunScheduleAsync(DateTimeOffset.Now, CancellationToken.None);
            armed.Add(arming.IsArmed(LaboService.SchedulerUser.Id, record));
            var expired = await GetAsync<LaboEnvironmentDto>(_Lea, $"/api/labo/environments/{env.Id}");
            Assert.That((expired.State, expired.Notice), Is.EqualTo((LaboState.Expired, (string?)null)), "extinction acceptée");

            await ExpireAsync(LaboState.Expired, DateTimeOffset.UtcNow.AddDays(-30));
            await labo.RunScheduleAsync(DateTimeOffset.Now, CancellationToken.None);
            armed.Add(arming.IsArmed(LaboService.SchedulerUser.Id, record));
            var job = _Factory.Services.GetRequiredService<IJobRunner>().GetRecent().First(j => j.Title == global::Entities.Services.FrenchText.Elide($"Supprimer {env.Name}"));
            await WaitJobAsync(job.Id);
        }
        finally
        {
            await ProductionPasskeyTestSetup.SetAsync(_Factory.Services, false);
            await SetProtectionAsync(DatacenterProtection.Test);
        }

        var guest = await _Admin.GetAsync($"/api/datacenters/{_Datacenter.Id}/guests/{vmId}");
        Assert.Multiple(() =>
        {
            Assert.That(guest.IsSuccessStatusCode, Is.False, "VM détruite dans Proxmox");
            Assert.That(armed, Is.All.False);
        });
        return;

        async Task ExpireAsync(LaboState state, DateTimeOffset at)
        {
            await using var db = await Contexts().CreateDbContextAsync();
            await db.LaboEnvironments.Where(e => e.Id == env.Id).ExecuteUpdateAsync(set => set.SetProperty(e => e.State, state).SetProperty(e => e.CreatedAt, at.AddDays(-20))
                .SetProperty(e => e.ExpiresAt, at).SetProperty(e => e.ExpiredNoticeAt, (DateTimeOffset?)at));
        }

        async Task SetProtectionAsync(DatacenterProtection protection)
        {
            await using var db = await Contexts().CreateDbContextAsync();
            await db.Endpoints.Where(e => e.Id == _Datacenter.Id).ExecuteUpdateAsync(set => set.SetProperty(e => e.Protection, protection));
        }
    }

    [Test]
    public async Task Wilco_WhenALaboEnvironmentRunsANewerVersion_ShouldProposeItAsTheLatestOfItsChannel()
    {
        await using (var db = await Contexts().CreateDbContextAsync())
        {
            db.LaboEnvironments.Add(new LaboEnvironmentRow
            {
                Id = "recette-plus-recente", Name = "recette-plus-recente", OwnerId = _LeaId, OwnerName = "Léa Garnier", DatacenterId = _Datacenter.Id,
                ModelName = "Combo", State = LaboState.Failed, CreatedAt = DateTimeOffset.UtcNow, ExpiresAt = DateTimeOffset.UtcNow.AddDays(5),
                AppVersion = "2.99.9"
            });
            await db.SaveChangesAsync();
        }

        try
        {
            var accueil = await GetAsync<AccueilLaboDto>(_Lea, "/api/labo/accueil");

            Assert.That(accueil.Versions.FirstOrDefault(v => v.Channel.Major == 2)?.Version, Is.EqualTo("2.99.9"),
                "même calcul que la fiche : les environnements du labo comptent");
        }
        finally
        {
            await using var db = await Contexts().CreateDbContextAsync();
            await db.LaboEnvironments.Where(e => e.Id == "recette-plus-recente").ExecuteDeleteAsync();
        }
    }

    [Test]
    public async Task DeleteDatacenter_WhenItIsTheLaboDatacenterOrCarriesEnvironments_ShouldRefuseWithTheReason()
    {
        var other = await ApiFactory.CreateDatacenterAsync(_Admin, DatacenterProtection.Test);
        await using (var db = await Contexts().CreateDbContextAsync())
        {
            db.LaboEnvironments.Add(new LaboEnvironmentRow
            {
                Id = "sur-autre-dc", Name = "sur-autre-dc", OwnerId = _LeaId, OwnerName = "Léa Garnier", DatacenterId = other.Id, ModelName = "Combo",
                State = LaboState.Failed, CreatedAt = DateTimeOffset.UtcNow, ExpiresAt = DateTimeOffset.UtcNow.AddDays(5)
            });
            await db.SaveChangesAsync();
        }

        var labo = await _Admin.DeleteAsync($"/api/datacenters/{_Datacenter.Id}");
        var carrying = await _Admin.DeleteAsync($"/api/datacenters/{other.Id}");
        await using (var db = await Contexts().CreateDbContextAsync())
            await db.LaboEnvironments.Where(e => e.Id == "sur-autre-dc").ExecuteDeleteAsync();
        var free = await _Admin.DeleteAsync($"/api/datacenters/{other.Id}");
        var audit = await _Admin.GetStringAsync("/api/audit?action=" + AuditActions.Delete);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(labo.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That((await ErrorAsync(labo))?.Message, Does.Contain("datacenter du labo"));
            Assert.That(carrying.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That((await ErrorAsync(carrying))?.Message, Does.Contain("environnements du labo (1)"));
            Assert.That(free.IsSuccessStatusCode, Is.True, "sans environnement, il se supprime");
            Assert.That(audit, Does.Contain("suppression refusée"), "refus tracés");
        });
    }

    // ------------------------------------------------------------------------------------------- Lab functions alone

    [Test]
    public async Task ExtensionApprover_WhenItIsTheirOnlyFunction_ShouldReachTheLaboAndDecideRequestsWithoutTheSettings()
    {
        var settings = await GetAsync<LaboSettingsDto>(_Admin, "/api/labo/admin/settings");
        await SaveSettingsAsync(settings with { MaxExtensions = 0 });
        var env = await CreateAsync(_Lea, "a-prolonger");
        try
        {
            var request = await SendAsync<LaboExtensionRequestDto>(_Lea, HttpMethod.Post, $"/api/labo/environments/{env.Id}/extension-requests",
                new LaboExtensionRequestCreate { Reason = "Recette client prolongée d'une semaine" });
            var access = await GetAsync<EffectiveAccessDto>(_Approver, "/api/me/access");
            var accueil = await _Approver.GetAsync("/api/labo/accueil");
            var requests = await GetAsync<IReadOnlyList<LaboExtensionRequestDto>>(_Approver, "/api/labo/admin/extension-requests?pending=true");
            var labSettings = await _Approver.GetAsync("/api/labo/admin/settings");
            var sheet = await _Approver.GetAsync($"/api/labo/environments/{env.Id}");
            var granted = await SendAsync<LaboExtensionRequestDto>(_Approver, HttpMethod.Post, $"/api/labo/admin/extension-requests/{request.Id}/grant",
                new LaboExtensionDecision { Response = "D'accord." });

            Assert.Multiple(() =>
            {
                Assert.That(access.Spaces, Does.Contain(Spaces.Labo), "l'espace Labo s'ouvre : la page des demandes y est");
                Assert.That(accueil.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                Assert.That(requests.Single(r => r.Id == request.Id).ExtensionDays, Is.EqualTo(30), "durée d'un accord, sans lire les réglages");
                Assert.That(labSettings.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "réglages réservés à l'administration du labo");
                Assert.That(sheet.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "fiche d'autrui fermée : la page des demandes ne fait pas de lien");
                Assert.That(granted.State, Is.EqualTo(LaboExtensionState.Granted));
            });
        }
        finally
        {
            await SaveSettingsAsync(settings);
            await DeleteAsync(_Lea, env.Id);
        }
    }

    [Test]
    public async Task LaboAdministrator_WithoutInfrastructure_ShouldListTheDatacentersAndStoragesOfTheSettings()
    {
        var infrastructure = await _LaboAdmin.GetAsync("/api/datacenters");
        var listed = infrastructure.IsSuccessStatusCode && (await infrastructure.Content.ReadAsStringAsync()).Contains(_Datacenter.Id, StringComparison.Ordinal);
        var datacenters = await GetAsync<IReadOnlyList<LaboDatacenterDto>>(_LaboAdmin, "/api/labo/admin/datacenters");
        var storages = await GetAsync<IReadOnlyList<string>>(_LaboAdmin, $"/api/labo/admin/datacenters/{_Datacenter.Id}/storages");
        var lea = await _Lea.GetAsync("/api/labo/admin/datacenters");

        Assert.Multiple(() =>
        {
            Assert.That(listed, Is.False, "sans « Voir l'infrastructure », la liste générale ne lui donne rien");
            Assert.That(datacenters.Select(d => d.Id), Does.Contain(_Datacenter.Id), "la liste du labo, elle, les donne");
            Assert.That(datacenters.Single(d => d.Id == _Datacenter.Id).Protection, Is.EqualTo(DatacenterProtection.Test));
            Assert.That(storages, Does.Contain("ceph-vm").And.Not.Contain("local"), "stockages qui acceptent les disques de VM");
            Assert.That(lea.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "réservé à l'administration du labo");
        });
    }

    [Test]
    public async Task Model_WhenReservedToACustomRole_ShouldBeOfferedToItsMembersOnly()
    {
        var model = await SendAsync<LaboModelDto>(_Admin, HttpMethod.Post, "/api/labo/admin/models", new LaboModelRequest
        {
            Name = "Poste testeurs", Description = "Poste seul", Vms = [new LaboModelVm { TemplateVmId = 9003, Role = "Poste" }], Profiles = [_TesterRole.Id]
        });
        try
        {
            var unknown = await _Admin.PostAsJsonAsync("/api/labo/admin/models", new LaboModelRequest
            {
                Name = "Rôle inconnu", Vms = [new LaboModelVm { TemplateVmId = 9003, Role = "Poste" }], Profiles = ["role-inexistant"]
            });
            var tester = await GetAsync<AccueilLaboDto>(_Tester, "/api/labo/accueil");
            var lea = await GetAsync<AccueilLaboDto>(_Lea, "/api/labo/accueil");

            Assert.Multiple(() =>
            {
                Assert.That(model.Profiles, Is.EqualTo(new[] { _TesterRole.Id }));
                Assert.That(unknown.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "rôle qui n'existe pas");
                Assert.That(tester.Models.Select(m => m.Name), Does.Contain("Poste testeurs"), "membre du rôle personnalisé");
                Assert.That(lea.Models.Select(m => m.Name), Does.Not.Contain("Poste testeurs"));
            });
        }
        finally
        {
            await SendAsync<bool>(_Admin, HttpMethod.Delete, $"/api/labo/admin/models/{model.Id}", null);
        }
    }

    // ------------------------------------------------------------------------------------------- Demandes, suppression, jobs

    [Test]
    public async Task ExtensionRequest_WhenTheEnvironmentIsDeleted_ShouldBeClosedAndARefusalOfAGoneEnvironmentShouldStillMailTheRequester()
    {
        var settings = await GetAsync<LaboSettingsDto>(_Admin, "/api/labo/admin/settings");
        await SaveSettingsAsync(settings with { MaxExtensions = 0 });
        try
        {
            // Deleted before the answer: the request does not stay pending.
            var env = await CreateAsync(_Lea, "parti-avant");
            var request = await SendAsync<LaboExtensionRequestDto>(_Lea, HttpMethod.Post, $"/api/labo/environments/{env.Id}/extension-requests",
                new LaboExtensionRequestCreate { Reason = "Encore une semaine de recette" });
            await DeleteAsync(_Lea, env.Id);
            var closed = (await GetAsync<IReadOnlyList<LaboExtensionRequestDto>>(_Admin, "/api/labo/admin/extension-requests")).Single(r => r.Id == request.Id);

            // Request left pending for a vanished environment (before this fix): the refusal still notifies the requester.
            long orphan;
            await using (var db = await Contexts().CreateDbContextAsync())
            {
                var row = new LaboExtensionRequestRow
                {
                    EnvironmentId = "disparu", EnvironmentName = "disparu", OwnerId = _LeaId, OwnerName = "Léa Garnier", RequesterId = _LeaId,
                    RequesterName = "Léa Garnier", RequesterEmail = "lea.garnier@example.com", Reason = "Demande d'avant", State = LaboExtensionState.Pending,
                    CreatedAt = DateTimeOffset.UtcNow.AddDays(-2)
                };
                db.LaboExtensionRequests.Add(row);
                await db.SaveChangesAsync();
                orphan = row.Id;
            }

            var refused = await SendAsync<LaboExtensionRequestDto>(_Admin, HttpMethod.Post, $"/api/labo/admin/extension-requests/{orphan}/refuse",
                new LaboExtensionDecision { Response = "Environnement déjà supprimé." });
            var mails = await GetAsync<NotificationPage>(_Admin, "/api/notifications?search=" + Uri.EscapeDataString("« disparu »"));

            Assert.Multiple(() =>
            {
                Assert.That(closed.State, Is.EqualTo(LaboExtensionState.Refused), "close avec son environnement");
                Assert.That(closed.Response, Does.Contain("supprimé"));
                Assert.That(refused.State, Is.EqualTo(LaboExtensionState.Refused));
                Assert.That(mails.Items.Any(n => n is { Channel: NotificationChannel.Email, Recipient: "lea.garnier@example.com" }), Is.True,
                    "le demandeur est prévenu du refus");
            });
        }
        finally
        {
            await SaveSettingsAsync(settings);
        }
    }

    [Test]
    public async Task DecideExtension_WhenGrantedAndRefusedAtOnce_ShouldKeepASingleDecision()
    {
        var settings = await GetAsync<LaboSettingsDto>(_Admin, "/api/labo/admin/settings");
        await SaveSettingsAsync(settings with { MaxExtensions = 0 });
        var env = await CreateAsync(_Lea, "deux-avis");
        try
        {
            var request = await SendAsync<LaboExtensionRequestDto>(_Lea, HttpMethod.Post, $"/api/labo/environments/{env.Id}/extension-requests",
                new LaboExtensionRequestCreate { Reason = "Recette prolongée" });
            var responses = await Task.WhenAll(
                _Approver.PostAsJsonAsync($"/api/labo/admin/extension-requests/{request.Id}/grant", new LaboExtensionDecision(), ApiFactory.Json),
                _Admin.PostAsJsonAsync($"/api/labo/admin/extension-requests/{request.Id}/refuse", new LaboExtensionDecision { Response = "Plus de place." },
                    ApiFactory.Json));
            var final = (await GetAsync<IReadOnlyList<LaboExtensionRequestDto>>(_Admin, "/api/labo/admin/extension-requests")).Single(r => r.Id == request.Id);
            var after = await GetAsync<LaboEnvironmentDto>(_Lea, $"/api/labo/environments/{env.Id}");

            Assert.Multiple(() =>
            {
                Assert.That(responses.Count(r => r.IsSuccessStatusCode), Is.EqualTo(1), "une seule décision");
                Assert.That(after.Extensions, Is.EqualTo(final.State == LaboExtensionState.Granted ? 1 : 0), "la prolongation suit la décision gardée");
            });
        }
        finally
        {
            await DeleteAsync(_Lea, env.Id);
            await SaveSettingsAsync(settings);
        }
    }

    [Test]
    public async Task Delete_WhenTheJobIsRefused_ShouldLeaveTheEnvironmentAsItWas()
    {
        var env = await CreateAsync(_Lea, "non-supprime");
        var production = await ApiFactory.CreateDatacenterAsync(_Admin);
        try
        {
            // Environment on a production datacenter that Léa has not armed: the deletion job is refused.
            await MoveEnvironmentAsync(env.Id, production.Id);
            var refused = await _Lea.DeleteAsync($"/api/labo/environments/{env.Id}");
            var after = await GetAsync<LaboEnvironmentDto>(_Lea, $"/api/labo/environments/{env.Id}");

            await Assert.MultipleAsync(async () =>
            {
                Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
                Assert.That((await ErrorAsync(refused))?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
                Assert.That(after.State, Is.EqualTo(LaboState.Ready), "pas resté « en suppression » sans job");
            });
        }
        finally
        {
            await MoveEnvironmentAsync(env.Id, _Datacenter.Id);
            await DeleteAsync(_Lea, env.Id);
            await _Admin.DeleteAsync($"/api/datacenters/{production.Id}");
        }
    }

    [Test]
    public async Task Delete_WhenTheNumberBearsAnotherNameSinceTheInventory_ShouldNeverStopNorDestroyIt()
    {
        var env = await CreateAsync(_Lea, "numero-repris");
        // Inventory just read (kept one second), then the number bears another machine.
        var vmId = (await GetAsync<LaboEnvironmentDto>(_Lea, $"/api/labo/environments/{env.Id}")).Vms.Single().VmId;
        _Factory.FakePveState.RenameGuestForTest(vmId, "machine-d-un-autre");

        await DeleteAsync(_Lea, env.Id);

        Assert.That(_Factory.FakePveState.GuestExists(vmId), Is.True);
    }

    [Test]
    public async Task Power_WhenAJobIsRunning_ShouldRefuse()
    {
        var env = await CreateAsync(_Lea, "occupe");
        var reset = await SendAsync<LaboEnvironmentDto>(_Lea, HttpMethod.Post, $"/api/labo/environments/{env.Id}/reset", new { });
        var power = await _Lea.PostAsJsonAsync($"/api/labo/environments/{env.Id}/power", new LaboPowerRequest { Action = LaboPowerAction.Stop });
        await WaitJobAsync(reset.JobId!);

        Assert.That(power.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "pas d'arrêt pendant le retour à l'état propre");
        await DeleteAsync(_Lea, env.Id);
    }

    /// <summary>
    ///     Start right after Shut down (My Lab, MCP tool) skipped the VM, still "running" during the clean shutdown, and answered
    ///     done; it ended up stopped. Now: clear refusal during the shutdown, or a real start; never "done" on a VM that stays stopped.
    /// </summary>
    [Test]
    public async Task Power_WhenStartRightAfterAShutdown_ShouldRefuseOrEndRunningNeverSayDoneAndStayStopped()
    {
        var env = await CreateAsync(_Lea, "relance");
        try
        {
            await SendAsync<LaboEnvironmentDto>(_Lea, HttpMethod.Post, $"/api/labo/environments/{env.Id}/power", new LaboPowerRequest { Action = LaboPowerAction.Shutdown });
            var start = await _Lea.PostAsJsonAsync($"/api/labo/environments/{env.Id}/power", new LaboPowerRequest { Action = LaboPowerAction.Start });
            var body = (await start.Content.ReadFromJsonAsync<ApiResponse<LaboEnvironmentDto>>(ApiFactory.Json))!;

            if (!body.Success)
            {
                Assert.That(start.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
                Assert.That(body.Error?.Message, Does.StartWith("Arrêt en cours sur").And.Contain("rien n'est démarré"));
                return;
            }

            // Start answered done: once the stop and the start are over (300 ms each), the VM runs, read at the source (page).
            await Task.Delay(TimeSpan.FromSeconds(2));
            var vmId = (await GetAsync<LaboEnvironmentDto>(_Lea, $"/api/labo/environments/{env.Id}")).Vms.Single().VmId;
            var detail = await GetAsync<GuestDetailDto>(_Admin, $"/api/datacenters/{_Datacenter.Id}/guests/{vmId}");
            Assert.That(detail.Summary.Status, Is.EqualTo("running"), "démarrage répondu fait : la VM doit tourner");
        }
        finally
        {
            await DeleteAsync(_Lea, env.Id);
        }
    }

    [Test]
    public async Task Create_WhenTwoEnvironmentsWithSimilarNamesStartAtOnce_ShouldGiveTheirVmsDistinctNames()
    {
        // "jumeau-alpha1" and "jumeau-alpha2" give the same VM name (lg-jumeaual-1): the second must take another one.
        var created = await Task.WhenAll(new[] { "jumeau-alpha1", "jumeau-alpha2" }.Select(name => SendAsync<LaboEnvironmentDto>(_Lea, HttpMethod.Post,
            "/api/labo/environments", new LaboCreateRequest { TemplateVmId = 9003, Name = name, Days = 5 })));
        foreach (var env in created)
            await WaitJobAsync(env.JobId!);

        var names = new List<string>();
        foreach (var env in created)
            names.AddRange((await GetAsync<LaboEnvironmentDto>(_Lea, $"/api/labo/environments/{env.Id}")).Vms.Select(v => v.Name));
        foreach (var env in created)
            await DeleteAsync(_Lea, env.Id);

        Assert.That(names, Has.Count.EqualTo(2).And.Unique, "nom de machine Windows unique sur le réseau du labo");
    }

    [Test]
    public async Task CreateSnapshot_WhenTheSettingIsLowered_ShouldRefuseBeyondTheConfiguredNumber()
    {
        await SendAsync<SettingDto>(_Admin, HttpMethod.Put, "/api/settings/" + LaboCatalog.MaxPersonalSnapshots.Key, new SettingUpdateRequest { Value = "1" });
        var env = await CreateAsync(_Lea, "un-snapshot");
        try
        {
            var first = await SendAsync<LaboEnvironmentDto>(_Lea, HttpMethod.Post, $"/api/labo/environments/{env.Id}/snapshots",
                new LaboSnapshotRequest { Name = "premier" });
            await WaitJobAsync(first.JobId!);
            var second = await _Lea.PostAsJsonAsync($"/api/labo/environments/{env.Id}/snapshots", new LaboSnapshotRequest { Name = "second" });
            var published = await GetAsync<Dictionary<string, string>>(_Lea, "/api/settings/public");

            await Assert.MultipleAsync(async () =>
            {
                Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
                Assert.That((await ErrorAsync(second))?.Message, Does.StartWith("1 snapshots perso au plus"));
                Assert.That(published.GetValueOrDefault(LaboCatalog.MaxPersonalSnapshots.Key), Is.EqualTo("1"), "publié pour la fiche de l'environnement");
            });
        }
        finally
        {
            await _Admin.DeleteAsync("/api/settings/" + LaboCatalog.MaxPersonalSnapshots.Key);
            await DeleteAsync(_Lea, env.Id);
        }
    }

    [Test]
    public async Task Delete_WhenClickedTwiceAtOnce_ShouldStartASingleDeletion()
    {
        var env = await CreateAsync(_Lea, "double-clic");

        var responses = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => _Lea.DeleteAsync($"/api/labo/environments/{env.Id}")));
        var accepted = responses.Where(r => r.IsSuccessStatusCode).ToList();
        foreach (var response in accepted)
            await WaitJobAsync((await response.Content.ReadFromJsonAsync<ApiResponse<LaboEnvironmentDto>>(ApiFactory.Json))!.Data!.JobId!);

        Assert.Multiple(() =>
        {
            Assert.That(accepted, Has.Count.EqualTo(1), "une seule suppression lancée");
            Assert.That(responses.Count(r => r.StatusCode == HttpStatusCode.Conflict), Is.EqualTo(1), "le second clic est refusé (opération en cours)");
        });
    }

    [Test]
    public async Task Delete_WhenAVmNumberWasTakenByAnotherVm_ShouldDeleteTheEnvironmentAndLeaveThatVmAlone()
    {
        var env = await CreateAsync(_Lea, "numero-repris");
        var vmId = (await GetAsync<LaboEnvironmentDto>(_Lea, $"/api/labo/environments/{env.Id}")).Vms.Single().VmId;
        // Lab VM deleted by hand then number reused: the VM present under this number no longer carries the name of the row.
        await using (var db = await Contexts().CreateDbContextAsync())
            await db.LaboVms.Where(v => v.EnvironmentId == env.Id).ExecuteUpdateAsync(set => set.SetProperty(v => v.Name, "ancienne-vm-du-labo"));

        await DeleteAsync(_Lea, env.Id);

        var gone = await _Lea.GetAsync($"/api/labo/environments/{env.Id}");
        var guest = await _Admin.GetAsync($"/api/datacenters/{_Datacenter.Id}/guests/{vmId}");
        Assert.Multiple(() =>
        {
            Assert.That(gone.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "environnement supprimé, pas « suppression incomplète » pour toujours");
            Assert.That(guest.IsSuccessStatusCode, Is.True, "la VM qui a repris le numéro n'est ni arrêtée ni supprimée");
        });
    }

    [Test]
    public async Task Delete_WhenTheJobIsInterrupted_ShouldNotLeaveTheEnvironmentDeleting()
    {
        var env = await CreateAsync(_Lea, "interrompu");
        var deleting = await SendAsync<LaboEnvironmentDto>(_Lea, HttpMethod.Delete, $"/api/labo/environments/{env.Id}", null);
        await _Admin.PostAsJsonAsync($"/api/jobs/{deleting.JobId}/cancel", new { }, ApiFactory.Json);
        await WaitFinishedAsync(deleting.JobId!);
        var after = await GetAsync<LaboEnvironmentDto>(_Lea, $"/api/labo/environments/{env.Id}");

        Assert.That(after.State, Is.EqualTo(LaboState.Failed), "suppression interrompue : en échec avec ce qui reste, jamais « en suppression » sans job");
        await DeleteAsync(_Lea, env.Id);
    }

    [Test]
    public async Task Create_WhenTheJobIsInterrupted_ShouldEndFailedInsteadOfStayingCreating()
    {
        var created = await SendAsync<LaboEnvironmentDto>(_Lea, HttpMethod.Post, "/api/labo/environments",
            new LaboCreateRequest { TemplateVmId = 9003, Name = "creation-coupee", Days = 5, AutoShutdown = false });
        await _Admin.PostAsJsonAsync($"/api/jobs/{created.JobId}/cancel", new { }, ApiFactory.Json);
        await WaitFinishedAsync(created.JobId!);
        var after = await GetAsync<LaboEnvironmentDto>(_Lea, $"/api/labo/environments/{created.Id}");

        Assert.That(after.State, Is.EqualTo(LaboState.Failed), "création interrompue : en échec, supprimable, jamais « en création » sans job");
        await DeleteAsync(_Lea, created.Id);
    }

    [Test]
    public async Task Promote_WhenTheJobIsInterrupted_ShouldKeepTheOldDateAndSayTheCleanStateIsMissing()
    {
        var env = await CreateAsync(_Lea, "propre-coupe");
        var before = await GetAsync<LaboEnvironmentDto>(_Lea, $"/api/labo/environments/{env.Id}");
        var promoting = await SendAsync<LaboEnvironmentDto>(_Lea, HttpMethod.Post, $"/api/labo/environments/{env.Id}/promote", new { });
        await _Admin.PostAsJsonAsync($"/api/jobs/{promoting.JobId}/cancel", new { }, ApiFactory.Json);
        await WaitFinishedAsync(promoting.JobId!);
        var after = await GetAsync<LaboEnvironmentDto>(_Lea, $"/api/labo/environments/{env.Id}");
        await DeleteAsync(_Lea, env.Id);

        Assert.Multiple(() =>
        {
            Assert.That(after.CleanAt, Is.EqualTo(before.CleanAt), "pas de nouvelle date sans nouvel état propre");
            Assert.That(after.Notice, Does.Contain("Garder l'état actuel"), "la fiche dit quoi faire");
        });
    }

    [Test]
    public async Task AddKey_WhenClickedTwiceAtOnce_ShouldAddItOnceAndRefuseTheOtherWithAConflict()
    {
        const string line = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIAABAgMEBQYHCAkKCwwNDg8QERITFBUWFxgZGhscHR4f lea-double-clic";

        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => _Lea.PostAsJsonAsync("/api/labo/keys", new LaboSshKeyRequest { Line = line },
            ApiFactory.Json)));
        var accueil = await GetAsync<AccueilLaboDto>(_Lea, "/api/labo/accueil");
        foreach (var key in accueil.MyKeys.Where(k => k.Name == "lea-double-clic"))
            await _Lea.DeleteAsync($"/api/labo/keys/{key.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(responses.Count(r => r.IsSuccessStatusCode), Is.EqualTo(1));
            Assert.That(responses.Where(r => !r.IsSuccessStatusCode).Select(r => r.StatusCode), Is.All.EqualTo(HttpStatusCode.Conflict), "jamais d'erreur 500");
        });
    }

    // ------------------------------------------------------------------------------------------- Proxmox illisible ou muet

    private const string Unreadable = """{"data":"proxy page"}""";

    /// <summary>The inventory of the datacenter is no longer readable: the address answers, with something else.</summary>
    private void BreakInventory(string datacenterId)
    {
        _Factory.Network.Tamper("/cluster/resources", Unreadable);
        _Factory.Services.GetRequiredService<IInventoryService>().Invalidate(datacenterId);
    }

    private void RepairInventory(string datacenterId)
    {
        _Factory.Network.Untamper("/cluster/resources");
        _Factory.Services.GetRequiredService<IInventoryService>().Invalidate(datacenterId);
    }

    [Test]
    public async Task Power_WhenTheInventoryIsUnreadable_ShouldReturnTheErrorInsteadOfASuccess()
    {
        var env = await CreateAsync(_Lea, "arret-illisible");
        BreakInventory(_Datacenter.Id);
        HttpResponseMessage response;
        try
        {
            response = await _Lea.PostAsJsonAsync($"/api/labo/environments/{env.Id}/power", new LaboPowerRequest { Action = LaboPowerAction.Stop }, ApiFactory.Json);
        }
        finally
        {
            RepairInventory(_Datacenter.Id);
        }

        var after = await GetAsync<LaboEnvironmentDto>(_Lea, $"/api/labo/environments/{env.Id}");
        await DeleteAsync(_Lea, env.Id);

        Assert.Multiple(() =>
        {
            Assert.That(after.Vms.Single().Status, Is.EqualTo("running"), "rien n'a été arrêté");
            Assert.That(response.IsSuccessStatusCode, Is.False, "et la réponse le dit");
        });
    }

    [Test]
    public async Task Schedule_WhenTheInventoryIsUnreadable_ShouldLeaveTheEnvironmentForTheNextPass()
    {
        var env = await CreateAsync(_Lea, "echeance-illisible");
        await using (var db = await Contexts().CreateDbContextAsync())
        {
            await db.LaboEnvironments.Where(e => e.Id == env.Id).ExecuteUpdateAsync(set => set.SetProperty(e => e.CreatedAt, DateTimeOffset.UtcNow.AddDays(-20))
                .SetProperty(e => e.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
        }

        var labo = _Factory.Services.GetRequiredService<ILaboService>();
        BreakInventory(_Datacenter.Id);
        try
        {
            await labo.RunScheduleAsync(DateTimeOffset.Now, CancellationToken.None);
        }
        finally
        {
            RepairInventory(_Datacenter.Id);
        }

        var unread = await GetAsync<LaboEnvironmentDto>(_Lea, $"/api/labo/environments/{env.Id}");
        await labo.RunScheduleAsync(DateTimeOffset.Now, CancellationToken.None);
        var read = await GetAsync<LaboEnvironmentDto>(_Lea, $"/api/labo/environments/{env.Id}");
        await DeleteAsync(_Lea, env.Id);

        Assert.Multiple(() =>
        {
            Assert.That(unread.State, Is.EqualTo(LaboState.Ready), "pas « expiré » avec des VM restées allumées");
            Assert.That(read.State, Is.EqualTo(LaboState.Expired), "au passage suivant, inventaire lu");
        });
    }

    [Test]
    public async Task CreateSnapshot_WhenTheExistingOnesCannotBeRead_ShouldReturnTheError()
    {
        var env = await CreateAsync(_Lea, "snapshots-illisibles");
        var vmId = (await GetAsync<LaboEnvironmentDto>(_Lea, $"/api/labo/environments/{env.Id}")).Vms.Single().VmId;
        HttpResponseMessage response;
        _Factory.Network.Tamper($"/qemu/{vmId}/snapshot", Unreadable);
        try
        {
            response = await _Lea.PostAsJsonAsync($"/api/labo/environments/{env.Id}/snapshots", new LaboSnapshotRequest { Name = "avant" });
            if (response.IsSuccessStatusCode)
                await WaitFinishedAsync((await response.Content.ReadFromJsonAsync<ApiResponse<LaboEnvironmentDto>>(ApiFactory.Json))!.Data!.JobId!);
        }
        finally
        {
            _Factory.Network.Untamper($"/qemu/{vmId}/snapshot");
        }

        await DeleteAsync(_Lea, env.Id);
        Assert.That(response.IsSuccessStatusCode, Is.False, "ni le plafond ni les noms pris n'ont pu être vérifiés");
    }

    [Test]
    public async Task Home_WhenTwoDatacentersUseTheSameVmNumber_ShouldNotShowTheAddressOfTheOther()
    {
        var env = await CreateAsync(_Lea, "adresse-ici");
        var vm = (await GetAsync<LaboEnvironmentDto>(_Lea, $"/api/labo/environments/{env.Id}")).Vms.Single();
        var other = await ApiFactory.CreateDatacenterAsync(_Admin, DatacenterProtection.Test);
        const string otherId = "adresse-ailleurs-id";
        await using (var db = await Contexts().CreateDbContextAsync())
        {
            var row = await db.LaboEnvironments.AsNoTracking().SingleAsync(e => e.Id == env.Id);
            row.Id = otherId;
            row.Name = "adresse-ailleurs";
            row.DatacenterId = other.Id;
            row.JobId = null;
            db.LaboEnvironments.Add(row);
            // Same number on the other datacenter, whose VM is not the one of the lab any more: nothing is read for it.
            db.LaboVms.Add(new LaboVmRow { EnvironmentId = otherId, VmId = vm.VmId, Name = "autre-machine", Role = "Poste", TemplateVmId = 9003 });
            await db.SaveChangesAsync();
        }

        var home = await GetAsync<AccueilLaboDto>(_Lea, "/api/labo/accueil");
        await using (var db = await Contexts().CreateDbContextAsync())
            await db.LaboEnvironments.Where(e => e.Id == otherId).ExecuteDeleteAsync();
        await DeleteAsync(_Lea, env.Id);
        await _Admin.DeleteAsync($"/api/datacenters/{other.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(home.Environments.Single(e => e.Id == env.Id).Vms.Single().Ip, Is.Not.Null.And.Not.Empty);
            Assert.That(home.Environments.Single(e => e.Id == otherId).Vms.Single().Ip, Is.Null, "adresse d'une VM d'un autre datacenter");
        });
    }

    [Test]
    public async Task Create_WhenTheAnswerOfTheCloneIsLost_ShouldKeepTheVmSoThatTheDeletionRemovesIt()
    {
        var inventory = _Factory.Services.GetRequiredService<IInventoryService>();
        var datacenter = (await _Factory.Services.GetRequiredService<IDatacenterRepository>().GetAsync(_Datacenter.Id, CancellationToken.None))!;
        var known = (await inventory.GetGuestsAsync(datacenter, CancellationToken.None)).Select(g => g.VmId).ToHashSet();
        _Factory.Network.LoseAnswer("/clone");
        var created = await SendAsync<LaboEnvironmentDto>(_Lea, HttpMethod.Post, "/api/labo/environments",
            new LaboCreateRequest { TemplateVmId = 9003, Name = "clone-muet", Days = 10, AutoShutdown = false });
        await WaitFinishedAsync(created.JobId!);

        var failed = await GetAsync<LaboEnvironmentDto>(_Lea, $"/api/labo/environments/{created.Id}");
        // The clone goes on in Proxmox without wilco: its end is awaited before the deletion.
        await Task.Delay(1500);
        inventory.Invalidate(_Datacenter.Id);
        var before = await inventory.GetGuestsAsync(datacenter, CancellationToken.None);
        await DeleteAsync(_Lea, created.Id);
        inventory.Invalidate(_Datacenter.Id);
        var after = await inventory.GetGuestsAsync(datacenter, CancellationToken.None);

        var cloned = before.Where(g => !known.Contains(g.VmId)).Select(g => g.VmId).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(failed.State, Is.EqualTo(LaboState.Failed));
            Assert.That(cloned, Has.Count.EqualTo(1), "Proxmox a bien cloné");
            Assert.That(after.Select(g => g.VmId).Intersect(cloned), Is.Empty, "la VM ne reste pas dans Proxmox sans personne pour la supprimer");
        });
    }

    [Test]
    public async Task Create_WhenStartingAgainAFailedEnvironmentUnderItsName_ShouldBeAccepted()
    {
        var failed = await CreateAsync(_Lea, "on-recommence");
        await using (var db = await Contexts().CreateDbContextAsync())
            await db.LaboEnvironments.Where(e => e.Id == failed.Id).ExecuteUpdateAsync(set => set.SetProperty(e => e.State, LaboState.Failed));

        var response = await _Lea.PostAsJsonAsync("/api/labo/environments",
            new LaboCreateRequest { TemplateVmId = 9003, Name = "on-recommence", Days = 10, AutoShutdown = false, ReplacesEnvironmentId = failed.Id });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<LaboEnvironmentDto>>(ApiFactory.Json);
        if (response.IsSuccessStatusCode)
        {
            await WaitJobAsync(body!.Data!.JobId!);
            await DeleteAsync(_Lea, body.Data.Id);
        }
        else
            await DeleteAsync(_Lea, failed.Id);

        Assert.That(response.IsSuccessStatusCode, Is.True, body?.Error?.Message);
    }

    [Test]
    public async Task Create_WhenStartingAgainIsRefused_ShouldGiveItsNameBackToTheFailedEnvironment()
    {
        var failed = await CreateAsync(_Lea, "garde-son-nom");
        await using (var db = await Contexts().CreateDbContextAsync())
        {
            await db.LaboEnvironments.Where(e => e.Id == failed.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(e => e.State, LaboState.Failed).SetProperty(e => e.VlanTag, 3990));
        }

        // Only VLAN of the range, still held by the failed environment: the new creation is refused after the choice of the name.
        var settings = await GetAsync<LaboSettingsDto>(_Admin, "/api/labo/admin/settings");
        await SaveSettingsAsync(settings with { VlanPerEnvironment = true, VlanRangeStart = 3990, VlanRangeEnd = 3990 });
        HttpResponseMessage refused;
        try
        {
            refused = await _Lea.PostAsJsonAsync("/api/labo/environments",
                new LaboCreateRequest { TemplateVmId = 9003, Name = "garde-son-nom", Days = 10, AutoShutdown = false, ReplacesEnvironmentId = failed.Id });
        }
        finally
        {
            await SaveSettingsAsync(settings);
        }

        var after = await GetAsync<LaboEnvironmentDto>(_Lea, $"/api/labo/environments/{failed.Id}");
        await DeleteAsync(_Lea, failed.Id);

        Assert.Multiple(() =>
        {
            Assert.That(refused.IsSuccessStatusCode, Is.False);
            Assert.That(after.Name, Is.EqualTo("garde-son-nom"));
        });
    }

    [Test]
    public async Task Extend_WhenTheVmNumberWasTakenByAnotherVm_ShouldNotWriteItsNote()
    {
        var env = await CreateAsync(_Lea, "note-autre-vm");
        var vm = (await GetAsync<LaboEnvironmentDto>(_Lea, $"/api/labo/environments/{env.Id}")).Vms.Single();
        await RenameRowAsync("ancienne-vm-du-labo");
        var before = await NoteAsync();

        await SendAsync<LaboEnvironmentDto>(_Lea, HttpMethod.Post, $"/api/labo/environments/{env.Id}/extend", new LaboExtendRequest { Days = 3 });
        var after = await NoteAsync();
        await RenameRowAsync(vm.Name);
        await DeleteAsync(_Lea, env.Id);

        Assert.Multiple(() =>
        {
            Assert.That(before, Does.Contain("note-autre-vm"));
            Assert.That(after, Is.EqualTo(before), "la VM qui porte ce numéro n'est pas celle du labo");
        });
        return;

        async Task RenameRowAsync(string name)
        {
            await using var db = await Contexts().CreateDbContextAsync();
            await db.LaboVms.Where(v => v.EnvironmentId == env.Id).ExecuteUpdateAsync(set => set.SetProperty(v => v.Name, name));
        }

        async Task<string> NoteAsync()
        {
            var datacenter = (await _Factory.Services.GetRequiredService<IDatacenterRepository>().GetAsync(_Datacenter.Id, CancellationToken.None))!;
            var guest = await _Factory.Services.GetRequiredService<IInventoryService>().FindGuestAsync(_Datacenter.Id, vm.VmId, CancellationToken.None);
            var config = await _Factory.Services.GetRequiredService<IProxmoxClientFactory>().CreateReader(datacenter)
                .GetAsync<System.Text.Json.JsonElement>($"{guest.Path}/config", ct: CancellationToken.None);
            return config.GetProperty("description").GetString()!;
        }
    }

    [Test]
    public async Task Schedule_WhenAnExtensionIsGrantedWhileTheReminderLeaves_ShouldKeepTheNextReminders()
    {
        var env = await CreateAsync(_Lea, "rappel-croise");
        await using var db = await Contexts().CreateDbContextAsync();
        await db.LaboEnvironments.Where(e => e.Id == env.Id).ExecuteUpdateAsync(set => set.SetProperty(e => e.CreatedAt, DateTimeOffset.UtcNow.AddDays(-20))
            .SetProperty(e => e.ExpiresAt, DateTimeOffset.UtcNow.AddDays(2)));
        // The extension arrives at the moment when the reminder is recorded as sent.
        await using var owner = new NpgsqlConnection(_Factory.ConnectionString);
        await owner.OpenAsync();
        await using var create = new NpgsqlCommand("""
            CREATE FUNCTION test_extend() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
              UPDATE labo_environments SET expires_at = expires_at + interval '10 days', reminder_sent_at = NULL WHERE name = 'rappel-croise';
              RETURN NEW;
            END $$;
            CREATE TRIGGER test_extend AFTER INSERT ON notifications FOR EACH ROW WHEN (NEW.subject LIKE '%rappel-croise%') EXECUTE FUNCTION test_extend();
            """, owner);
        await create.ExecuteNonQueryAsync();
        try
        {
            await _Factory.Services.GetRequiredService<ILaboService>().RunScheduleAsync(DateTimeOffset.Now, CancellationToken.None);
        }
        finally
        {
            await using var drop = new NpgsqlCommand("DROP TRIGGER test_extend ON notifications; DROP FUNCTION test_extend();", owner);
            await drop.ExecuteNonQueryAsync();
        }

        var row = await db.LaboEnvironments.AsNoTracking().SingleAsync(e => e.Id == env.Id);
        await DeleteAsync(_Lea, env.Id);

        Assert.Multiple(() =>
        {
            Assert.That(row.ExpiresAt, Is.GreaterThan(DateTimeOffset.UtcNow.AddDays(5)), "prolongé pendant l'envoi");
            Assert.That(row.ReminderSentAt, Is.Null, "le rappel de la nouvelle échéance partira");
        });
    }

    // ------------------------------------------------------------------------------------------- Outils

    private async Task WaitFinishedAsync(string id)
    {
        var deadline = DateTime.UtcNow.AddSeconds(45);
        while (DateTime.UtcNow < deadline)
        {
            if ((await _Admin.GetFromJsonAsync<ApiResponse<JobDto>>($"/api/jobs/{id}", ApiFactory.Json))!.Data!.IsFinished)
                return;
            await Task.Delay(100);
        }

        Assert.Fail($"Job {id} non terminé à temps");
    }

    private IDbContextFactory<WilcoDbContext> Contexts() => _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();

    private async Task<LaboEnvironmentDto> CreateAsync(HttpClient client, string name)
    {
        var created = await SendAsync<LaboEnvironmentDto>(client, HttpMethod.Post, "/api/labo/environments",
            new LaboCreateRequest { TemplateVmId = 9003, Name = name, Days = 10, AutoShutdown = false });
        await WaitJobAsync(created.JobId!);
        return created;
    }

    private async Task SetLaboDatacenterAsync(string datacenterId)
    {
        await using var db = await Contexts().CreateDbContextAsync();
        await db.LaboSettings.ExecuteUpdateAsync(set => set.SetProperty(s => s.DatacenterId, datacenterId));
    }

    private async Task MoveEnvironmentAsync(string environmentId, string datacenterId)
    {
        await using var db = await Contexts().CreateDbContextAsync();
        await db.LaboEnvironments.Where(e => e.Id == environmentId).ExecuteUpdateAsync(set => set.SetProperty(e => e.DatacenterId, datacenterId));
    }

    private async Task<LaboSettingsDto> SaveSettingsAsync(LaboSettingsDto settings) =>
        await SendAsync<LaboSettingsDto>(_Admin, HttpMethod.Put, "/api/labo/admin/settings", settings);

    private async Task<RoleDto> CreateRoleAsync(string name, string function) =>
        await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles",
            new RoleUpsertRequest { Name = name, Description = "Rôle de test du labo", Functions = [function] });

    private async Task AssignAsync(TemporaryPasswordDto user, string role, ScopeType scope) =>
        await SendAsync<AssignmentDto>(_Admin, HttpMethod.Post, "/api/rights/assignments", new AssignmentRequest
        {
            PrincipalType = PrincipalType.User, PrincipalId = user.User.Id, Profile = role, ScopeType = scope
        });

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

    private async Task WaitJobAsync(string id)
    {
        var deadline = DateTime.UtcNow.AddSeconds(45);
        while (DateTime.UtcNow < deadline)
        {
            var job = (await _Admin.GetFromJsonAsync<ApiResponse<JobDto>>($"/api/jobs/{id}", ApiFactory.Json))!.Data!;
            if (job.IsFinished)
            {
                Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Where(s => s.Message is not null).Select(s => s.Label + " : " + s.Message)));
                return;
            }

            await Task.Delay(100);
        }

        Assert.Fail($"Job {id} non terminé à temps");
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

    /// <summary>A job running on the datacenter (maintenance, bulk migration): its deletion is refused, naming the job.</summary>
    [Test]
    public async Task DeleteDatacenter_WhenAJobRunsOnIt_ShouldRefuseNamingTheJob()
    {
        var other = await ApiFactory.CreateDatacenterAsync(_Admin, DatacenterProtection.Test);
        await using (var db = await Contexts().CreateDbContextAsync())
        {
            db.Jobs.Add(new JobRow
            {
                Id = "job-en-cours-r3", Tool = "maintenance", Title = "Maintenance de pve-1", DatacenterId = other.Id, StartedAt = DateTimeOffset.UtcNow,
                State = JobState.Running
            });
            await db.SaveChangesAsync();
        }

        var running = await _Admin.DeleteAsync($"/api/datacenters/{other.Id}");
        await using (var db = await Contexts().CreateDbContextAsync())
            await db.Jobs.Where(j => j.Id == "job-en-cours-r3").ExecuteUpdateAsync(set => set.SetProperty(j => j.State, JobState.Ok));
        var ended = await _Admin.DeleteAsync($"/api/datacenters/{other.Id}");

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(running.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That((await ErrorAsync(running))?.Message, Does.Contain("Maintenance de pve-1"));
            Assert.That(ended.IsSuccessStatusCode, Is.True, "job fini : il se supprime");
        });
    }
}
