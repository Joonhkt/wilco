using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Entities.Constants;
using Entities.Models;
using Entities.Settings;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Wilco.Api.Connectors;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Resuming a failed client deployment and Semaphore environment kept up to date, end to end against the fake Metz cluster and the
///     fake Semaphore, with real accounts (Local mode): deployment stopped → failed → restarted with the same environment → successful, page
///     active; abandon (wizard environment deleted, code reusable by the wizard); abandon refused when the pool exists;
///     rights ("Deploy a client", "view as"); company name and version of a page written into its environment, target version
///     of a successful update taken over; environment created or attached from the register.
/// </summary>
[TestFixture]
public sealed class ClientsRepriseIntegrationTests
{
    private const string NewPassword = "Bleu-Horizon-2026";
    private const string SemaphoreToken = "jeton-semaphore-reprise";
    private const string SemaphoreUrl = "http://fake-services.test/semaphore";
    private static readonly byte[] _Key = RandomNumberGenerator.GetBytes(48);
    private static readonly Dictionary<string, string?> _DeployValues = new() { ["app_version"] = "1.3.0", ["taille"] = "L" };
    private readonly List<HttpClient> _Clients = [];
    private WebApplication _Services = null!;
    private ApiFactory _Factory = null!;
    private DatacenterDto _Metz = null!;
    private HttpClient _Admin = null!;

    /// <summary>Client operator on everything: deployment, destruction, register, catalog.</summary>
    private HttpClient _Operator = null!;

    private string _OperatorId = "";

    /// <summary>Support of the single client "acme": neither deployment nor register.</summary>
    private HttpClient _Support = null!;

    private IReadOnlyList<ClientOperationDto> _Catalog = [];

    private ISemaphoreClient Semaphore => _Factory.Services.GetRequiredService<ISemaphoreClient>();

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        // A task that a test stops is held until then (HeldAsync), whatever the step.
        _Services = FakeServicesApp.Build(new FakeServicesOptions
        {
            SmtpPort = -1, SemaphoreToken = SemaphoreToken, SemaphoreStep = TimeSpan.FromMilliseconds(60)
        }, configure: builder => builder.WebHost.UseTestServer());
        await _Services.StartAsync();

        _Factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Authentication:Mode"] = "Local", ["Authentication:LocalSigningKey"] = Convert.ToBase64String(_Key)
        }) { FakeServices = () => _Services.GetTestServer() };
        await _Factory.InitializeFakeMetzAsync();
        _Admin = Client("local:admin", "admin", [UserRoles.DevOps]);
        _Metz = await SendAsync<DatacenterDto>(_Admin, HttpMethod.Post, "/api/datacenters", ApiFactory.FakeDatacenter("Metz"));
        await SaveSemaphoreAsync(SemaphoreUrl);
        await SendAsync<ClientImportResultDto>(_Admin, HttpMethod.Post, "/api/clients-registry/import", new ClientImportRequest { DatacenterId = _Metz.Id });
        await SendAsync<SettingDto>(_Admin, HttpMethod.Put, $"/api/settings/{ClientsSettings.StateCacheSeconds.Key}", new SettingUpdateRequest { Value = "0" });

        (_Operator, _OperatorId) = await PersonAsync("marc.metz", Profiles.OperateurClient, ScopeType.All, null);
        (_Support, _) = await PersonAsync("support.acme", Profiles.SupportClient, ScopeType.Client, "acme");
        var proposals = (await GetAsync<ClientCatalogProposalsDto>(_Operator, "/api/clients-catalog/proposals")).Proposals;
        _Catalog = await SendAsync<IReadOnlyList<ClientOperationDto>>(_Operator, HttpMethod.Post, "/api/clients-catalog/import",
            new ClientCatalogImportRequest { Operations = [.. proposals.Select(p => p.Operation)] });
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Admin.Dispose();
        _Clients.ForEach(c => c.Dispose());
        await _Factory.DisposeAsync();
        await _Services.DisposeAsync();
    }

    // ------------------------------------------------------------------------------------------- Relance

    [Test]
    public async Task Retry_WhenDeployWasStopped_ShouldBeFailedThenRelaunchedWithTheSameEnvironmentAndActivateTheClient()
    {
        var first = await DeployAndStopAsync("hotel", "Hôtel Lumière");
        var fiche = await GetAsync<ClientDetailDto>(_Operator, "/api/clients/hotel");
        var listed = (await GetAsync<IReadOnlyList<ClientDto>>(_Operator, "/api/clients-registry")).Single(c => c.Code == "hotel");
        var setup = await GetAsync<ClientDeploySetupDto>(_Operator, "/api/clients-deploy/setup");
        var recovery = await GetAsync<ClientDeployRecoveryDto>(_Operator, "/api/clients-deploy/hotel/recovery");

        var noRetype = await _Operator.PostAsJsonAsync("/api/clients-deploy/hotel/retry", new ClientDeployRetryRequest { Values = recovery.Values }, ApiFactory.Json);
        var retried = await SendAsync<ClientDeployResultDto>(_Operator, HttpMethod.Post, "/api/clients-deploy/hotel/retry",
            new ClientDeployRetryRequest { Values = recovery.Values, ConfirmCode = "hotel" });
        var during = (await GetAsync<IReadOnlyList<ClientDto>>(_Operator, "/api/clients-registry")).Single(c => c.Code == "hotel");
        var done = await FollowAsync(_Operator, "hotel", retried.Run.Id);
        var after = await WaitForAsync(async () => (await GetAsync<IReadOnlyList<ClientDto>>(_Operator, "/api/clients-registry")).Single(c => c.Code == "hotel"),
            c => c.Active);
        var again = await _Operator.PostAsJsonAsync("/api/clients-deploy/hotel/retry",
            new ClientDeployRetryRequest { Values = recovery.Values, ConfirmCode = "hotel" }, ApiFactory.Json);
        var environments = (await Semaphore.GetEnvironmentsAsync(FakeSemaphoreState.MetzProject, CancellationToken.None)).Where(e => e.Name == "hotel").ToList();
        var retries = (await AuditAsync(AuditActions.ClientDeployRetry)).Where(a => a.EntityId == "hotel").ToList();
        var ends = (await AuditAsync(AuditActions.ClientRunEnd)).Where(a => a.EntityId == "hotel").ToList();

        Assert.Multiple(async () =>
        {
            Assert.That(first.Status, Is.EqualTo(SemaphoreTaskStatus.Stopped));
            Assert.That(fiche.Client.DeployState, Is.EqualTo(ClientDeployState.Failed));
            Assert.That(fiche is { CanRecoverDeploy: true, DeployRun.Status: SemaphoreTaskStatus.Stopped }, Is.True);
            Assert.That(listed.DeployState, Is.EqualTo(ClientDeployState.Failed), "badge distinct au registre");
            Assert.That(setup.FailedDeploys.Select(c => c.Code), Does.Contain("hotel"), "proposé à la reprise par l'assistant");
            Assert.That(recovery is { State: ClientDeployState.Failed, Attempts: 1, RetryUnavailable: null, AbandonUnavailable: null, PoolExists: false }, Is.True,
                $"{recovery.RetryUnavailable} / {recovery.AbandonUnavailable}");
            Assert.That(recovery.Values["taille"], Is.EqualTo("L"), "paramètres de la tentative précédente");
            Assert.That(recovery.Values["app_version"], Is.EqualTo("1.3.0"));
            Assert.That(noRetype.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await ErrorAsync(noRetype))?.Code, Is.EqualTo(ApiErrorCodes.ConfirmationRequired));
            Assert.That(during.DeployState, Is.EqualTo(ClientDeployState.Running));
            Assert.That(done.Run.Status, Is.EqualTo(SemaphoreTaskStatus.Success), string.Join("\n", done.Output.Select(l => l.Output)));
            Assert.That(done.Run.Kind, Is.EqualTo(ClientRunKind.Deploy));
            Assert.That(after is { Active: true, DeployState: ClientDeployState.None }, Is.True, "fiche activée au succès de la relance");
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "plus rien à relancer");
            Assert.That(environments, Has.Count.EqualTo(1), "même environnement Semaphore, pas un second");
            Assert.That(retries.Any(a => a.Success && a.Details!.Contains("réutilisé tel quel", StringComparison.Ordinal)), Is.True);
            Assert.That(retries.Any(a => !a.Success && a.UserEmail == "marc.metz"), Is.True, "refus tracé");
            Assert.That(ends.Any(a => a.Success && a.Details!.Contains("fiche du client activée", StringComparison.Ordinal)), Is.True);
        });
    }

    // ------------------------------------------------------------------------------------------- Abandon

    [Test]
    public async Task Abandon_WhenPoolIsAbsent_ShouldDeleteTheAssistantEnvironmentAndFreeTheCode()
    {
        await DeployAndStopAsync("india", "India Conseil");
        var noRetype = await _Operator.PostAsJsonAsync("/api/clients-deploy/india/abandon", new ClientDeployAbandonRequest(), ApiFactory.Json);
        var abandoned = await SendAsync<ClientDeployAbandonResultDto>(_Operator, HttpMethod.Post, "/api/clients-deploy/india/abandon",
            new ClientDeployAbandonRequest { ConfirmCode = "india" });
        var registry = await GetAsync<IReadOnlyList<ClientDto>>(_Operator, "/api/clients-registry");
        var fiche = await _Operator.GetAsync("/api/clients/india");
        var environments = await Semaphore.GetEnvironmentsAsync(FakeSemaphoreState.MetzProject, CancellationToken.None);
        var plan = await SendAsync<ClientDeployPlanDto>(_Operator, HttpMethod.Post, "/api/clients-deploy/plan",
            new ClientDeployRequest { Code = "india", Name = "India Conseil", Values = _DeployValues });
        var audit = (await AuditAsync(AuditActions.ClientDeployAbandon)).Where(a => a.EntityId == "india").ToList();
        // Fake Semaphore in the real format: the environment of a template cannot be deleted.
        var inUse = await Assert.ThrowsAsync<ApiException>(async () => await Semaphore.DeleteEnvironmentAsync(FakeSemaphoreState.MetzProject,
            FakeSemaphoreState.DeploymentEnvironment, CancellationToken.None));

        Assert.Multiple(async () =>
        {
            Assert.That(noRetype.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "code à ressaisir");
            Assert.That((await ErrorAsync(noRetype))?.Code, Is.EqualTo(ApiErrorCodes.ConfirmationRequired));
            Assert.That(abandoned.EnvironmentDeleted, Does.Contain("« india »"));
            Assert.That(abandoned.RunsRemoved, Is.EqualTo(1));
            Assert.That(registry.Select(c => c.Code), Does.Not.Contain("india"), "fiche retirée");
            Assert.That(fiche.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(environments.Select(e => e.Name), Does.Not.Contain("india"), "environnement de l'assistant supprimé");
            Assert.That(plan.Collisions.Select(c => c.Kind), Has.None.EqualTo(ClientCollisionKind.Code), "code réutilisable par l'assistant");
            Assert.That(plan.Collisions.Select(c => c.Kind), Has.None.EqualTo(ClientCollisionKind.Environment));
            Assert.That(audit.Any(a => a.Success && a.Details!.Contains("supprimé", StringComparison.Ordinal) && a.Details.Contains("code india libre", StringComparison.Ordinal)),
                Is.True);
            Assert.That(audit.Any(a => !a.Success), Is.True, "refus (code non ressaisi) tracé");
            Assert.That(inUse!.StatusCode, Is.EqualTo(400));
            Assert.That(inUse.Message, Does.Contain("in use by one or more templates"));
        });
    }

    [Test]
    public async Task Abandon_WhenThePoolExists_ShouldBeRefusedTowardsDestroy()
    {
        await DeployAndStopAsync("juliet", "Juliet Transports");
        // The deployment had time to create the pool before the stop.
        using (var pve = _Factory.CreateFakePveClient())
        {
            var created = await pve.PostAsync("api2/json/pools", new FormUrlEncodedContent(new Dictionary<string, string> { ["poolid"] = "juliet" }));
            Assert.That(created.IsSuccessStatusCode, Is.True);
        }

        var recovery = await GetAsync<ClientDeployRecoveryDto>(_Operator, "/api/clients-deploy/juliet/recovery");
        var refused = await _Operator.PostAsJsonAsync("/api/clients-deploy/juliet/abandon", new ClientDeployAbandonRequest { ConfirmCode = "juliet" }, ApiFactory.Json);
        var fiche = await GetAsync<ClientDetailDto>(_Operator, "/api/clients/juliet");
        var environments = await Semaphore.GetEnvironmentsAsync(FakeSemaphoreState.MetzProject, CancellationToken.None);
        var audit = (await AuditAsync(AuditActions.ClientDeployAbandon)).Where(a => a.EntityId == "juliet").ToList();

        Assert.Multiple(async () =>
        {
            Assert.That(recovery is { PoolExists: true, RetryUnavailable: null }, Is.True);
            Assert.That(recovery.AbandonUnavailable, Does.Contain("Détruire un client"));
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That((await ErrorAsync(refused))?.Message, Does.Contain("Pool « juliet » présent sur Metz"));
            Assert.That(fiche.Client.DeployState, Is.EqualTo(ClientDeployState.Failed), "fiche gardée");
            Assert.That(fiche.CanDestroy, Is.True, "« Détruire un client » reste permis sur la fiche inactive");
            Assert.That(environments.Select(e => e.Name), Does.Contain("juliet"), "rien n'est supprimé");
            Assert.That(audit.Single().Success, Is.False);
        });
    }

    [Test]
    public async Task Abandon_WhenAPortalAccountIsAttached_ShouldBeRefusedThenRemoveEverythingTiedToTheCode()
    {
        await DeployAndStopAsync("mikado", "Mikado Services");
        var contexts = _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();
        await using (var db = await contexts.CreateDbContextAsync())
        {
            db.ClientDirectoryAccounts.Add(new ClientDirectoryAccountRow
            {
                ClientCode = "mikado", GroupId = "groupe-mikado", GroupName = "mikado", AccountId = "compte-mikado", Email = "contact@example.com", UpdatedBy = "test"
            });
            db.Partners.Add(new PartnerRow { Code = "mikado-part", Name = "Partenaire Mikado", CreatedBy = "test" });
            db.ClientPartners.Add(new ClientPartnerRow { ClientCode = "mikado", PartnerCode = "mikado-part", AttachedBy = "test" });
            db.ClientServiceDays.Add(new ClientServiceDayRow { ClientCode = "mikado", MonitorId = 1, Day = new DateOnly(2000, 1, 1), Uptime = 1 });
            db.ClientServiceMonths.Add(new ClientServiceMonthRow { ClientCode = "mikado", MonitorId = 1, Month = new DateOnly(2000, 1, 1), Sum = 1, Count = 1 });
            db.ProbeClientAlerts.Add(new ProbeClientAlertRow { ClientCode = "mikado" });
            await db.SaveChangesAsync();
        }

        var refused = await _Operator.PostAsJsonAsync("/api/clients-deploy/mikado/abandon", new ClientDeployAbandonRequest { ConfirmCode = "mikado" }, ApiFactory.Json);
        var environmentsAfterRefusal = await Semaphore.GetEnvironmentsAsync(FakeSemaphoreState.MetzProject, CancellationToken.None);
        await using (var db = await contexts.CreateDbContextAsync())
            await db.ClientDirectoryAccounts.Where(r => r.ClientCode == "mikado").ExecuteUpdateAsync(s => s.SetProperty(r => r.AccountId, (string?)null));
        var abandoned = await _Operator.PostAsJsonAsync("/api/clients-deploy/mikado/abandon", new ClientDeployAbandonRequest { ConfirmCode = "mikado" }, ApiFactory.Json);
        int[] left;
        await using (var db = await contexts.CreateDbContextAsync())
            left =
            [
                db.ClientPartners.Count(l => l.ClientCode == "mikado"), db.ClientServiceDays.Count(d => d.ClientCode == "mikado"),
                db.ClientServiceMonths.Count(m => m.ClientCode == "mikado"), db.ProbeClientAlerts.Count(a => a.ClientCode == "mikado")
            ];

        Assert.Multiple(async () =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That((await ErrorAsync(refused))?.Message, Does.Contain("portail"));
            Assert.That(environmentsAfterRefusal.Select(e => e.Name), Does.Contain("mikado"), "refus : rien n'est supprimé");
            Assert.That(abandoned.StatusCode, Is.EqualTo(HttpStatusCode.OK), "compte retiré : l'abandon passe");
            Assert.That(left, Is.EqualTo(new[] { 0, 0, 0, 0 }), "partenaire, jours et mois de service, alertes des sondes retirés avec la fiche");
        });
    }

    // ------------------------------------------------------------------------------------------- Droits

    [Test]
    public async Task Recovery_WithoutTheDeployFunctionOrWhileViewingAs_ShouldBeRefusedAndTraced()
    {
        var supportRead = await _Support.GetAsync("/api/clients-deploy/acme/recovery");
        var supportRetry = await _Support.PostAsJsonAsync("/api/clients-deploy/acme/retry", new ClientDeployRetryRequest { ConfirmCode = "acme" }, ApiFactory.Json);
        using var viewAsRead = ViewAs(HttpMethod.Get, "/api/clients-deploy/acme/recovery");
        var seen = await _Admin.SendAsync(viewAsRead);
        using var viewAsAbandon = ViewAs(HttpMethod.Post, "/api/clients-deploy/acme/abandon");
        viewAsAbandon.Content = JsonContent.Create(new ClientDeployAbandonRequest { ConfirmCode = "acme" }, options: ApiFactory.Json);
        var abandon = await _Admin.SendAsync(viewAsAbandon);
        var recovery = (await seen.Content.ReadFromJsonAsync<ApiResponse<ClientDeployRecoveryDto>>(ApiFactory.Json))?.Data;
        var denied = await AuditAsync(AuditActions.AccessDenied);

        Assert.Multiple(() =>
        {
            Assert.That(supportRead.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "« Déployer un client » absent");
            Assert.That(supportRetry.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(denied.Any(a => a.UserEmail == "support.acme" && a.EntityId.Contains("/api/clients-deploy/acme/retry", StringComparison.Ordinal)), Is.True,
                "refus tracé");
            Assert.That(seen.StatusCode, Is.EqualTo(HttpStatusCode.OK), "voir comme : lecture permise");
            Assert.That(recovery?.State, Is.EqualTo(ClientDeployState.None), "ACME est déployé : rien à reprendre");
            Assert.That(abandon.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "voir comme : lecture seule");
            Assert.That(denied.Any(a => a.EntityId.Contains("/api/clients-deploy/acme/abandon", StringComparison.Ordinal)), Is.True);
        });
    }

    [Test]
    public async Task Setup_WhenThePersonMayNotDeployOnTheDatacenter_ShouldNotGiveTheRules()
    {
        var (elsewhere, _) = await PersonAsync("nadia.acme", Profiles.OperateurClient, ScopeType.Client, "acme");

        var setup = await GetAsync<ClientDeploySetupDto>(elsewhere, "/api/clients-deploy/setup");
        var allowed = await GetAsync<ClientDeploySetupDto>(_Operator, "/api/clients-deploy/setup");
        using var plan = await elsewhere.PostAsJsonAsync("/api/clients-deploy/plan", new ClientDeployRequest { Code = "sierra", Name = "Sierra", Values = _DeployValues }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(setup is { Denied: true, Error: not null }, Is.True, "the wizard says why it is closed");
            Assert.That((setup.RulesJson, setup.Rules, setup.EnvironmentId, setup.Operation, setup.Datacenter),
                Is.EqualTo(((string?)null, (ClientDeployRules?)null, (int?)null, (ClientOperationDto?)null, (DatacenterRef?)null)));
            Assert.That(allowed is { RulesJson: not null, Rules: not null, Datacenter: not null }, Is.True);
            Assert.That(plan.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    [Test]
    public async Task Recovery_WhenTheDatacenterIsGoneAndTheRightIsMissing_ShouldAnswerLikeAMadeUpCode()
    {
        using (var pve = _Factory.CreateFakePveClient())
            Assert.That((await pve.PostAsync("api2/json/pools", Form(("poolid", "tango")))).IsSuccessStatusCode, Is.True);
        await SendAsync<ClientDto>(_Operator, HttpMethod.Post, "/api/clients-registry",
            new ClientUpsertRequest { Code = "tango", Name = "Tango Musique", DatacenterId = _Metz.Id, Pool = "tango" });
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
            await db.Clients.Where(c => c.Code == "tango").ExecuteUpdateAsync(s => s.SetProperty(c => c.DatacenterId, "datacenter-gone"));
        var (elsewhere, _) = await PersonAsync("omar.acme", Profiles.OperateurClient, ScopeType.Client, "acme");

        using var hidden = await elsewhere.GetAsync("/api/clients-deploy/tango/recovery");
        using var madeUp = await elsewhere.GetAsync("/api/clients-deploy/tangoo/recovery");
        var (hiddenError, madeUpError) = (await ErrorAsync(hidden), await ErrorAsync(madeUp));
        using var allowed = await _Operator.GetAsync("/api/clients-deploy/tango/recovery");
        var allowedError = await ErrorAsync(allowed);
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
            await db.Clients.Where(c => c.Code == "tango").ExecuteDeleteAsync();

        Assert.Multiple(() =>
        {
            Assert.That(hidden.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(hiddenError!.Message, Is.EqualTo(madeUpError!.Message.Replace("tangoo", "tango", StringComparison.Ordinal)));
            Assert.That(allowedError!.Message, Does.Contain("datacenter-gone"), "who may deploy everywhere learns what is missing");
        });
    }

    // ------------------------------------------------------------------------------------------- Environment kept up to date

    [Test]
    public async Task Update_WhenNameOrVersionChange_ShouldWriteThemIntoTheEnvironmentAndSayItWhenSemaphoreFails()
    {
        var acme = await RegistryAsync("acme");
        var updated = await SendAsync<ClientDto>(_Operator, HttpMethod.Put, "/api/clients-registry/acme",
            Upsert(acme) with { Name = "ACME Industrie SA", AppVersion = "1.4.1", Version = acme.Version });
        var environment = await EnvironmentAsync("acme");
        var vars = JsonNode.Parse(environment.ExtraVarsJson)!.AsObject();
        var env = _Services.Services.GetRequiredService<FakeSemaphoreState>().EnvironmentVariables(environment.Id);
        var contactOnly = await SendAsync<ClientDto>(_Operator, HttpMethod.Put, "/api/clients-registry/acme", Upsert(updated) with { Contact = "Alice" });

        ClientDto failed;
        await SaveSemaphoreAsync("http://dead-semaphore.test/semaphore");
        try
        {
            failed = await SendAsync<ClientDto>(_Operator, HttpMethod.Put, "/api/clients-registry/acme", Upsert(contactOnly) with { Name = "ACME Industrie" });
        }
        finally
        {
            await SaveSemaphoreAsync(SemaphoreUrl);
        }

        // Semaphore answers again: a save without a company name change makes up the gap left by the failure.
        var healed = await SendAsync<ClientDto>(_Operator, HttpMethod.Put, "/api/clients-registry/acme", Upsert(failed) with { Contact = "Bob" });
        var healedName = JsonNode.Parse((await EnvironmentAsync("acme")).ExtraVarsJson)!["client_name"]!.GetValue<string>();
        var audit = (await AuditAsync(AuditActions.ClientSemaphoreSync)).Where(a => a.EntityId == "acme").ToList();

        Assert.Multiple(() =>
        {
            Assert.That(updated.SemaphoreSync is { Success: true }, Is.True, updated.SemaphoreSync?.Message);
            Assert.That(updated.SemaphoreSync!.Message, Does.Contain("mis à jour"));
            Assert.That(vars["client_name"]!.GetValue<string>(), Is.EqualTo("ACME Industrie SA"));
            Assert.That(vars["app_version"]!.GetValue<string>(), Is.EqualTo("1.4.1"));
            Assert.That(vars["vlan"]!.GetValue<int>(), Is.EqualTo(200), "les autres variables restent");
            Assert.That(vars["vms"]!.AsArray(), Has.Count.EqualTo(3));
            Assert.That(env, Does.Contain("Europe/Paris"), "variables d'environnement reportées");
            Assert.That(contactOnly.SemaphoreSync, Is.Null, "rien à écrire dans Semaphore");
            Assert.That(failed is { Name: "ACME Industrie", SemaphoreSync.Success: false }, Is.True, "fiche enregistrée malgré Semaphore");
            Assert.That(failed.SemaphoreSync!.Message, Does.StartWith("La fiche est enregistrée"));
            Assert.That(healed.SemaphoreSync is { Success: true }, Is.True, "écart rattrapé au prochain enregistrement");
            Assert.That(healedName, Is.EqualTo("ACME Industrie"));
            Assert.That(audit.Any(a => a.Success && a.Details!.Contains("client_name", StringComparison.Ordinal)), Is.True);
            Assert.That(audit.Any(a => !a.Success), Is.True, "échec tracé");
        });
    }

    [Test]
    public async Task UpdateOperation_WhenItSucceeds_ShouldSetTheVersionOfTheFicheAndOfTheEnvironment()
    {
        var update = _Catalog.Single(o => o.Category == ClientOperationCategory.Update);
        await ArmClientAsync(_Operator, "boreal");
        var run = await SendAsync<ClientRunDto>(_Operator, HttpMethod.Post, $"/api/clients/boreal/operations/{update.Id}", new ClientOperationLaunchRequest
        {
            Values = new Dictionary<string, string?> { ["version_cible"] = "1.5.0", ["redemarrer"] = "non" }, ConfirmCode = "boreal"
        });
        var detail = await FollowAsync(_Operator, "boreal", run.Id);
        var fiche = await WaitForAsync(() => RegistryAsync("boreal"), c => c.AppVersion == "1.5.0");
        var environment = await WaitForAsync(() => EnvironmentAsync("boreal"), e => e.ExtraVarsJson.Contains("1.5.0", StringComparison.Ordinal));
        var accueil = await GetAsync<AccueilClientsDto>(_Operator, "/api/clients/accueil");
        var changes = (await AuditAsync(AuditActions.ClientUpdate)).Where(a => a.EntityId == "boreal").ToList();
        var ended = await WaitForAsync(async () => (await AuditAsync(AuditActions.ClientRunEnd)).Where(a => a.EntityId == "boreal").ToList(),
            list => list.Count > 0);

        Assert.Multiple(() =>
        {
            Assert.That(detail.Run.Status, Is.EqualTo(SemaphoreTaskStatus.Success), string.Join("\n", detail.Output.Select(l => l.Output)));
            Assert.That(fiche.AppVersion, Is.EqualTo("1.5.0"));
            Assert.That(JsonNode.Parse(environment.ExtraVarsJson)!["app_version"]!.GetValue<string>(), Is.EqualTo("1.5.0"));
            Assert.That(accueil.Clients.Single(c => c.Code == "boreal").AppVersion, Is.EqualTo("1.5.0"), "le tableau de bord montre la bonne version");
            Assert.That(changes.Any(a => a.UserEmail == "marc.metz" && a.Details!.Contains("→ 1.5.0 (après « Mettre à jour l'application »", StringComparison.Ordinal)),
                Is.True, "au nom de la personne qui a lancé la mise à jour");
            Assert.That(ended.Single().Details, Does.Contain("version de la fiche : 1.5.0"));
        });
    }

    [Test]
    public async Task CreateEnvironment_FromTheRegistry_ShouldMatchTheExistingOneOrCreateItWithTheVmsAndVlan()
    {
        // Page without environment whose code an environment carries: attached, nothing is written into it.
        var delta = await RegistryAsync("delta");
        await SendAsync<ClientDto>(_Operator, HttpMethod.Put, "/api/clients-registry/delta",
            Upsert(delta) with { SemaphoreProjectId = null, SemaphoreEnvironmentId = null });
        var matched = await SendAsync<ClientDto>(_Operator, HttpMethod.Post, "/api/clients-registry/delta/semaphore-environment", null);
        var twice = await _Operator.PostAsync("/api/clients-registry/delta/semaphore-environment", null);

        // New "kilo" pool that takes over VM 5050 (Fjord application server, VLAN 205), without a Semaphore environment.
        using (var pve = _Factory.CreateFakePveClient())
        {
            Assert.That((await pve.PutAsync("api2/json/pools/fjord", Form(("vms", "5050"), ("delete", "1")))).IsSuccessStatusCode, Is.True);
            Assert.That((await pve.PostAsync("api2/json/pools", Form(("poolid", "kilo"), ("comment", "Kilo Distribution")))).IsSuccessStatusCode, Is.True);
            Assert.That((await pve.PutAsync("api2/json/pools/kilo", Form(("vms", "5050")))).IsSuccessStatusCode, Is.True);
        }

        await Task.Delay(1500);
        await SendAsync<ClientDto>(_Operator, HttpMethod.Post, "/api/clients-registry", new ClientUpsertRequest
        {
            Code = "kilo", Name = "Kilo Distribution", DatacenterId = _Metz.Id, Pool = "kilo", AppVersion = "1.2.0"
        });
        var created = await SendAsync<ClientDto>(_Operator, HttpMethod.Post, "/api/clients-registry/kilo/semaphore-environment", null);
        var vars = JsonNode.Parse((await EnvironmentAsync("kilo")).ExtraVarsJson)!.AsObject();
        var support = await _Support.PostAsync("/api/clients-registry/acme/semaphore-environment", null);
        var audit = await AuditAsync(AuditActions.ClientSemaphoreSync);

        Assert.Multiple(() =>
        {
            Assert.That(matched is { SemaphoreEnvironmentName: "delta", SemaphoreSync.Success: true }, Is.True);
            Assert.That(matched.SemaphoreSync!.Message, Does.Contain("existait déjà"));
            Assert.That(twice.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "la fiche a déjà un environnement");
            Assert.That(created is { SemaphoreEnvironmentName: "kilo", SemaphoreSync.Success: true }, Is.True, created.SemaphoreSync?.Message);
            Assert.That(vars["client_code"]!.GetValue<string>(), Is.EqualTo("kilo"));
            Assert.That(vars["client_name"]!.GetValue<string>(), Is.EqualTo("Kilo Distribution"));
            Assert.That(vars["pool"]!.GetValue<string>(), Is.EqualTo("kilo"));
            Assert.That(vars["app_version"]!.GetValue<string>(), Is.EqualTo("1.2.0"));
            Assert.That(vars["vlan"]!.GetValue<int>(), Is.EqualTo(205), "VLAN lu sur net0");
            Assert.That(vars["vms"]!.ToJsonString(), Is.EqualTo("""[{"vmid":5050,"name":"fjord-app-01","role":"app"}]"""));
            Assert.That(support.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "fonction du registre");
            Assert.That(audit.Any(a => a.EntityId == "delta" && a.Success && a.Details!.Contains("rattaché", StringComparison.Ordinal)), Is.True);
            Assert.That(audit.Any(a => a.EntityId == "kilo" && a.Success && a.Details!.Contains("créé", StringComparison.Ordinal)), Is.True);
        });
    }

    // ------------------------------------------------------------------------------------------- Launch refused, operation in progress

    [Test]
    public async Task Deploy_WhenSemaphoreRefusesTheTask_ShouldRemoveTheFicheAndTheEnvironmentAndFreeTheCode()
    {
        await using var refusing = HostWithStart(_ => throw ApiException.ConnectorUnavailable("Semaphore : tâche refusée (essai)"));
        using var deployer = OperatorOf(refusing);

        var refused = await deployer.PostAsJsonAsync("/api/clients-deploy",
            new ClientDeployRequest { Code = "lima", Name = "Lima Industrie", Values = _DeployValues, ConfirmCode = "lima" }, ApiFactory.Json);
        var body = await refused.Content.ReadAsStringAsync();
        var registry = await GetAsync<IReadOnlyList<ClientDto>>(_Operator, "/api/clients-registry");
        var environments = await Semaphore.GetEnvironmentsAsync(FakeSemaphoreState.MetzProject, CancellationToken.None);
        var plan = await SendAsync<ClientDeployPlanDto>(_Operator, HttpMethod.Post, "/api/clients-deploy/plan",
            new ClientDeployRequest { Code = "lima", Name = "Lima Industrie", Values = _DeployValues });
        // Audit written by the other host (same database), a moment later.
        var audit = await WaitForAsync(async () => (await AuditAsync(AuditActions.ClientDeploy)).Where(a => a.EntityId == "lima").ToList(), l => l.Any(a => !a.Success));

        Assert.Multiple(() =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.BadGateway), body);
            Assert.That(registry.Select(c => c.Code), Does.Not.Contain("lima"), "pas de fiche inactive sans tâche (ni relançable, ni abandonnable)");
            Assert.That(environments.Select(e => e.Name), Does.Not.Contain("lima"), "environnement de l'assistant supprimé");
            Assert.That(plan.Collisions.Select(c => c.Kind), Has.None.EqualTo(ClientCollisionKind.Code), "code libre pour l'assistant");
            Assert.That(plan.Collisions.Select(c => c.Kind), Has.None.EqualTo(ClientCollisionKind.Environment));
            Assert.That(audit.Any(a => !a.Success), Is.True, "refus de Semaphore tracé");
        });
    }

    [Test]
    public async Task Deploy_WhenTheNumbersChangedSinceTheConfirmation_ShouldBeRefused()
    {
        var plan = await SendAsync<ClientDeployPlanDto>(_Operator, HttpMethod.Post, "/api/clients-deploy/plan",
            new ClientDeployRequest { Code = "victor", Name = "Victor Optique", Values = _DeployValues });
        // Another deployment takes the numbers that are on screen.
        await DeployAndStopAsync("whisky", "Whisky Distribution");

        using var refused = await _Operator.PostAsJsonAsync("/api/clients-deploy",
            new { Code = "victor", Name = "Victor Optique", Values = _DeployValues, ConfirmCode = "victor", ShownPlan = plan.VariablesJson }, ApiFactory.Json);
        var error = await ErrorAsync(refused);
        var registry = await GetAsync<IReadOnlyList<ClientDto>>(_Operator, "/api/clients-registry");

        Assert.Multiple(() =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "numbers never confirmed");
            Assert.That(error?.Message, Does.Contain("victor-app-01"), "the new numbers are given");
            Assert.That(registry.Select(c => c.Code), Does.Not.Contain("victor"));
        });
    }

    [Test]
    public async Task Deploy_WhenTwoStartTogether_ShouldNeverTakeTheSameNumbers()
    {
        string[] codes = ["xray", "yankee", "zoulou"];

        var results = await Task.WhenAll(codes.Select(code => _Operator.PostAsJsonAsync("/api/clients-deploy",
            new ClientDeployRequest { Code = code, Name = "Client " + code, Values = _DeployValues, ConfirmCode = code }, ApiFactory.Json)));
        var environments = (await Semaphore.GetEnvironmentsAsync(FakeSemaphoreState.MetzProject, CancellationToken.None)).Where(e => codes.Contains(e.Name)).ToList();
        var vlans = environments.Select(e => JsonNode.Parse(e.ExtraVarsJson)!["vlan"]!.GetValue<int>()).ToList();
        foreach (var (code, response) in codes.Zip(results))
        {
            var run = (await response.Content.ReadFromJsonAsync<ApiResponse<ClientDeployResultDto>>(ApiFactory.Json))!.Data!.Run;
            await FollowAsync(_Operator, code, run.Id);
        }

        Assert.Multiple(() =>
        {
            Assert.That(results.Select(r => r.StatusCode), Is.All.EqualTo(HttpStatusCode.OK));
            Assert.That(vlans, Has.Count.EqualTo(3).And.Unique);
        });
    }

    [Test]
    public async Task Deploy_WhenTheAnswerOfTheLaunchIsLost_ShouldKeepTheFicheThenFindTheTaskAndFinish()
    {
        await using var lossy = HostWithStart(async start =>
        {
            await start();
            throw new SemaphoreLaunchUnknownException("Semaphore : pas de réponse (essai)");
        });
        using var deployer = OperatorOf(lossy);

        var result = await SendAsync<ClientDeployResultDto>(deployer, HttpMethod.Post, "/api/clients-deploy",
            new ClientDeployRequest { Code = "oscar", Name = "Oscar Conseil", Values = _DeployValues, ConfirmCode = "oscar" });
        var environments = await Semaphore.GetEnvironmentsAsync(FakeSemaphoreState.MetzProject, CancellationToken.None);
        var done = await FollowAsync(_Operator, "oscar", result.Run.Id);
        var after = await WaitForAsync(() => RegistryAsync("oscar"), c => c.Active);

        Assert.Multiple(() =>
        {
            Assert.That(result.Run is { TaskId: 0, EndedAt: null, Message: not null }, Is.True, "launch unknown, said as such");
            Assert.That(environments.Select(e => e.Name), Does.Contain("oscar"));
            Assert.That(done.Run is { Status: SemaphoreTaskStatus.Success, TaskId: > 0 }, Is.True, "task found in Semaphore, followed to its end");
            Assert.That(after.Active, Is.True);
        });
    }

    [Test]
    public async Task GetRun_WhenOnlyTheLogIsMissing_ShouldKeepFollowingTheTask()
    {
        await using var silent = HostWithStart(start => start(), noLog: true);
        using var deployer = OperatorOf(silent);

        var result = await SendAsync<ClientDeployResultDto>(deployer, HttpMethod.Post, "/api/clients-deploy",
            new ClientDeployRequest { Code = "cobalt", Name = "Cobalt Transports", Values = _DeployValues, ConfirmCode = "cobalt" });
        var early = await GetAsync<ClientRunDetailDto>(deployer, $"/api/clients/cobalt/runs/{result.Run.Id}");
        var done = await FollowAsync(_Operator, "cobalt", result.Run.Id);

        Assert.Multiple(() =>
        {
            Assert.That(early.Run.Status, Is.Not.EqualTo(SemaphoreTaskStatus.Unknown), "la tâche répond encore : jamais close");
            Assert.That(done.Run.Status, Is.EqualTo(SemaphoreTaskStatus.Success));
        });
    }

    [Test]
    public async Task Deploy_WhenTheTaskIsNeverFoundAfterALostAnswer_ShouldStayLockedThenBecomeFailed()
    {
        await using var lossy = HostWithStart(_ => throw new SemaphoreLaunchUnknownException("Semaphore : pas de réponse (essai)"));
        using var deployer = OperatorOf(lossy);
        var result = await SendAsync<ClientDeployResultDto>(deployer, HttpMethod.Post, "/api/clients-deploy",
            new ClientDeployRequest { Code = "papa", Name = "Papa Services", Values = _DeployValues, ConfirmCode = "papa" });

        var early = await GetAsync<ClientRunDetailDto>(_Operator, $"/api/clients/papa/runs/{result.Run.Id}");
        var retry = await _Operator.PostAsJsonAsync("/api/clients-deploy/papa/retry", new ClientDeployRetryRequest { Values = _DeployValues, ConfirmCode = "papa" }, ApiFactory.Json);
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
            await db.ClientRuns.Where(r => r.Id == result.Run.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.StartedAt, DateTimeOffset.UtcNow.AddMinutes(-30)));
        var late = await FollowAsync(_Operator, "papa", result.Run.Id);
        var fiche = await RegistryAsync("papa");
        var abandoned = await _Operator.PostAsJsonAsync("/api/clients-deploy/papa/abandon", new ClientDeployAbandonRequest { ConfirmCode = "papa" }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(early.Run.EndedAt, Is.Null, "the task may still appear");
            Assert.That(retry.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "no second task while the first is unknown");
            Assert.That(late.Run is { Status: SemaphoreTaskStatus.Unknown, EndedAt: not null }, Is.True);
            Assert.That(fiche.DeployState, Is.EqualTo(ClientDeployState.Failed), "a person decides: launch again or abandon");
            Assert.That(abandoned.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    [Test]
    public async Task Launch_WhenTheAnswerIsLost_ShouldLockTheClientForASecondLaunch()
    {
        var restart = _Catalog.Single(o => o.TemplateName == "Redémarrer le service de l'application");
        await using var lossy = HostWithStart(_ => throw new SemaphoreLaunchUnknownException("Semaphore : pas de réponse (essai)"));
        using var launcher = OperatorOf(lossy);

        var first = await launcher.PostAsJsonAsync($"/api/clients/fjord/operations/{restart.Id}", new ClientOperationLaunchRequest { ConfirmCode = "fjord" }, ApiFactory.Json);
        var second = await _Operator.PostAsJsonAsync($"/api/clients/fjord/operations/{restart.Id}", new ClientOperationLaunchRequest { ConfirmCode = "fjord" }, ApiFactory.Json);
        var launches = (await WaitForAsync(async () => (await AuditAsync(AuditActions.ClientRun)).Where(a => a.EntityId == "fjord").ToList(), l => l.Count >= 2)).ToList();
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
            await db.ClientRuns.Where(r => r.ClientCode == "fjord").ExecuteDeleteAsync();

        Assert.Multiple(() =>
        {
            Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(launches.Any(a => a.Success), Is.False, "a launch without an answer is not recorded as a success");
        });
    }

    [Test]
    public async Task Retry_WhileTheDestructionIsRunning_ShouldBeRefusedAsLocked()
    {
        await DeployAndStopAsync("quebec", "Québec Négoce");
        var destroy = await HeldAsync(() => SendAsync<ClientRunDto>(_Operator, HttpMethod.Post, "/api/clients/quebec/destroy",
            new ClientDestroyRequest { ConfirmCode = "quebec", Reason = "Essai" }));
        var retry = await _Operator.PostAsJsonAsync("/api/clients-deploy/quebec/retry", new ClientDeployRetryRequest { Values = _DeployValues, ConfirmCode = "quebec" }, ApiFactory.Json);
        var runs = (await GetAsync<ClientOperationsDto>(_Operator, "/api/clients/quebec/operations")).Runs;
        var refusals = (await AuditAsync(AuditActions.ClientDeployRetry)).Where(a => a.EntityId == "quebec").ToList();
        await _Operator.PostAsync($"/api/clients/quebec/runs/{destroy.Id}/stop", null);
        await FollowAsync(_Operator, "quebec", destroy.Id);

        Assert.Multiple(() =>
        {
            Assert.That(retry.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(runs.Count(r => r.Kind == ClientRunKind.Deploy), Is.EqualTo(1), "no deployment beside the destruction");
            Assert.That(refusals.Single().Success, Is.False, "refusal recorded");
        });
    }

    [Test]
    public async Task Abandon_WhileAnotherLaunchIsStarting_ShouldBeRefused()
    {
        await DeployAndStopAsync("romeo", "Roméo Pièces");
        var sequences = _Factory.Services.GetRequiredService<ClientSequenceStore>();
        HttpResponseMessage during, retry;
        using (sequences.TryReserve("romeo"))
        {
            during = await _Operator.PostAsJsonAsync("/api/clients-deploy/romeo/abandon", new ClientDeployAbandonRequest { ConfirmCode = "romeo" }, ApiFactory.Json);
            retry = await _Operator.PostAsJsonAsync("/api/clients-deploy/romeo/retry", new ClientDeployRetryRequest { Values = _DeployValues, ConfirmCode = "romeo" }, ApiFactory.Json);
        }

        Assert.That((during.StatusCode, retry.StatusCode), Is.EqualTo((HttpStatusCode.Conflict, HttpStatusCode.Conflict)));
    }

    [Test]
    public async Task Destroy_WhileTheDeployIsRunning_ShouldBeRefusedAsLocked()
    {
        // Arming of the Metz datacenter (the same for all its clients) before deployment: destruction follows right after its launch.
        await ArmClientAsync(_Operator, "acme");
        var deploy = await HeldAsync(() => SendAsync<ClientDeployResultDto>(_Operator, HttpMethod.Post, "/api/clients-deploy",
            new ClientDeployRequest { Code = "mike", Name = "Mike Logistique", Values = _DeployValues, ConfirmCode = "mike" }));
        var destroy = await _Operator.PostAsJsonAsync("/api/clients/mike/destroy", new ClientDestroyRequest { ConfirmCode = "mike", Reason = "Essai" },
            ApiFactory.Json);
        await SendAsync<ClientRunDto>(_Operator, HttpMethod.Post, $"/api/clients/mike/runs/{deploy.Run.Id}/stop", null);
        await FollowAsync(_Operator, "mike", deploy.Run.Id);
        var refusals = (await AuditAsync(AuditActions.ClientDestroy)).Where(a => a.EntityId == "mike").ToList();

        Assert.Multiple(() =>
        {
            Assert.That(destroy.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "opération en cours sur le client");
            Assert.That(refusals.Any(a => !a.Success), Is.True, "refus tracé");
        });
    }

    // ------------------------------------------------------------------------------------------- Outils

    /// <summary>Second host on the same database, whose task launches go through <paramref name="start" /> (it receives the real launch).</summary>
    private WebApplicationFactory<Program> HostWithStart(Func<Func<Task<SemaphoreTaskDto>>, Task<SemaphoreTaskDto>> start, bool noLog = false)
    {
        // Same encryption key as the main host: the saved Semaphore token stays readable.
        var masterKey = _Factory.Services.GetRequiredService<IConfiguration>()["Encryption:MasterKey"];
        return _Factory.WithWebHostBuilder(builder => builder.UseSetting("Encryption:MasterKey", masterKey).ConfigureTestServices(services =>
            services.AddSingleton<ISemaphoreClient>(sp => new StartingSemaphore(sp.GetRequiredService<SemaphoreClient>(), start, noLog))));
    }

    private HttpClient OperatorOf(WebApplicationFactory<Program> host)
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token("user:" + _OperatorId, "marc.metz", []));
        return client;
    }

    /// <summary>Semaphore whose task launches are replaced (the rest goes to the real connector, plugged into the fake Semaphore).</summary>
    private sealed class StartingSemaphore(ISemaphoreClient inner, Func<Func<Task<SemaphoreTaskDto>>, Task<SemaphoreTaskDto>> start, bool noLog) : ISemaphoreClient
    {
        public Task<bool> IsConfiguredAsync(CancellationToken ct) => inner.IsConfiguredAsync(ct);
        public Task<int?> GetDefaultProjectIdAsync(CancellationToken ct) => inner.GetDefaultProjectIdAsync(ct);
        public Task<IReadOnlyList<SemaphoreProjectDto>> GetProjectsAsync(CancellationToken ct) => inner.GetProjectsAsync(ct);
        public Task<IReadOnlyList<SemaphoreTemplateDto>> GetTemplatesAsync(int projectId, CancellationToken ct) => inner.GetTemplatesAsync(projectId, ct);
        public Task<IReadOnlyList<SemaphoreEnvironmentDto>> GetEnvironmentsAsync(int projectId, CancellationToken ct) => inner.GetEnvironmentsAsync(projectId, ct);

        public Task<SemaphoreEnvironmentDto> CreateEnvironmentAsync(int projectId, string name, string extraVarsJson, CancellationToken ct) =>
            inner.CreateEnvironmentAsync(projectId, name, extraVarsJson, ct);

        public Task<SemaphoreEnvironmentDto> UpdateEnvironmentAsync(int projectId, int environmentId, string name, string extraVarsJson, CancellationToken ct) =>
            inner.UpdateEnvironmentAsync(projectId, environmentId, name, extraVarsJson, ct);

        public Task DeleteEnvironmentAsync(int projectId, int environmentId, CancellationToken ct) => inner.DeleteEnvironmentAsync(projectId, environmentId, ct);

        public Task<IReadOnlyList<SemaphoreTaskDto>> GetTasksAsync(int projectId, int? templateId, int limit, CancellationToken ct) =>
            inner.GetTasksAsync(projectId, templateId, limit, ct);

        public Task<SemaphoreTaskDto> GetTaskAsync(int projectId, int taskId, CancellationToken ct) => inner.GetTaskAsync(projectId, taskId, ct);
        public Task<IReadOnlyList<SemaphoreOutputLine>> GetTaskOutputAsync(int projectId, int taskId, CancellationToken ct) =>
            noLog ? throw ApiException.NotFound("Semaphore : journal introuvable (essai)") : inner.GetTaskOutputAsync(projectId, taskId, ct);

        public Task<SemaphoreTaskDto> StartTaskAsync(int projectId, int templateId, int? environmentId, string? extraVarsJson, CancellationToken ct,
            string? secretVarsJson = null) =>
            start(() => inner.StartTaskAsync(projectId, templateId, environmentId, extraVarsJson, ct, secretVarsJson));

        public Task StopTaskAsync(int projectId, int taskId, CancellationToken ct) => inner.StopTaskAsync(projectId, taskId, ct);
    }

    /// <summary>The task that <paramref name="launch" /> starts runs until it is stopped: under load, it finished before the stop.</summary>
    private async Task<T> HeldAsync<T>(Func<Task<T>> launch)
    {
        var semaphore = _Services.Services.GetRequiredService<FakeSemaphoreState>();
        semaphore.HoldLaunchedTasks = true;
        try
        {
            return await launch();
        }
        finally
        {
            semaphore.HoldLaunchedTasks = false;
        }
    }

    /// <summary>Deploys a new client through the wizard, stops the task, and follows it until its end (stopped).</summary>
    private async Task<ClientRunDto> DeployAndStopAsync(string code, string name)
    {
        var result = await HeldAsync(() => SendAsync<ClientDeployResultDto>(_Operator, HttpMethod.Post, "/api/clients-deploy",
            new ClientDeployRequest { Code = code, Name = name, Values = _DeployValues, ConfirmCode = code }));
        // Stopping a deployment requires the Metz datacenter armed (the same for all its clients).
        await ArmClientAsync(_Operator, "acme");
        await SendAsync<ClientRunDto>(_Operator, HttpMethod.Post, $"/api/clients/{code}/runs/{result.Run.Id}/stop", null);
        var stopped = (await FollowAsync(_Operator, code, result.Run.Id)).Run;
        Assert.That(stopped.Status, Is.EqualTo(SemaphoreTaskStatus.Stopped));
        return stopped;
    }

    private async Task<ClientDto> RegistryAsync(string code) => (await GetAsync<IReadOnlyList<ClientDto>>(_Operator, "/api/clients-registry")).Single(c => c.Code == code);

    private async Task<SemaphoreEnvironmentDto> EnvironmentAsync(string name) =>
        (await Semaphore.GetEnvironmentsAsync(FakeSemaphoreState.MetzProject, CancellationToken.None)).Single(e => e.Name == name);

    private async Task SaveSemaphoreAsync(string url) =>
        await SendAsync<IntegrationDto>(_Admin, HttpMethod.Put, $"/api/integrations/{IntegrationType.Semaphore}", new IntegrationUpsertRequest
        {
            Enabled = true, Url = url, Secret = SemaphoreToken, Options = new IntegrationOptions { ProjectId = FakeSemaphoreState.MetzProject }
        });

    private static ClientUpsertRequest Upsert(ClientDto c) => new()
    {
        Code = c.Code, Name = c.Name, DatacenterId = c.DatacenterId, Pool = c.Pool, SemaphoreProjectId = c.SemaphoreProjectId,
        SemaphoreEnvironmentId = c.SemaphoreEnvironmentId, GuacamoleGroup = c.GuacamoleGroup, UptimeFilter = c.UptimeFilter, AppVersion = c.AppVersion,
        Contact = c.Contact, Notes = c.Notes, Active = c.Active
    };

    private static FormUrlEncodedContent Form(params (string Key, string Value)[] fields) =>
        new(fields.Select(f => new KeyValuePair<string, string>(f.Key, f.Value)));

    private HttpRequestMessage ViewAs(HttpMethod method, string url)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Add("X-Wilco-View-As", "user:" + _OperatorId);
        return request;
    }

    /// <summary>Rereads until the condition holds (the end of a task can be traced by the background follow-up, a moment later).</summary>
    private static async Task<T> WaitForAsync<T>(Func<Task<T>> read, Func<T, bool> done)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var value = await read();
            if (done(value) || watch.Elapsed > TimeSpan.FromSeconds(15))
                return value;
            await Task.Delay(150);
        }
    }

    /// <summary>Rereads the task as the page follows it, until its end.</summary>
    private static async Task<ClientRunDetailDto> FollowAsync(HttpClient client, string code, long runId)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var detail = await GetAsync<ClientRunDetailDto>(client, $"/api/clients/{code}/runs/{runId}");
            if (detail.Run.IsFinished || watch.Elapsed > TimeSpan.FromSeconds(30))
                return detail;
            await Task.Delay(100);
        }
    }

    private static async Task ArmClientAsync(HttpClient client, string code)
    {
        var url = $"/api/clients/{code}/arming";
        var challenge = await client.GetChallengeAsync(url);
        var (_, body) = await client.PostArmAsync(url, new ArmRequest { ChallengeId = challenge.ChallengeId, Code = challenge.Code });
        Assert.That(body?.Success, Is.True, body?.Error?.Message);
    }

    private async Task<IReadOnlyList<AuditEntryDto>> AuditAsync(string action)
    {
        await using var scope = _Factory.Services.CreateAsyncScope();
        var page = await scope.ServiceProvider.GetRequiredService<IAuditRepository>().QueryAsync(new AuditQuery { Action = action, PageSize = 500 }, CancellationToken.None);
        return page.Items;
    }

    /// <summary>Local account that replaced its temporary password, with a role on a scope.</summary>
    private async Task<(HttpClient Client, string Id)> PersonAsync(string login, string role, ScopeType scope, string? scopeId)
    {
        var created = await SendAsync<TemporaryPasswordDto>(_Admin, HttpMethod.Post, "/api/rights/users",
            new UserUpsertRequest { Login = login, DisplayName = login, Email = login + "@example.com" });
        await _Factory.GrantAsync(_Admin, new AssignmentRequest
        {
            PrincipalType = PrincipalType.User, PrincipalId = created.User.Id, Profile = role, ScopeType = scope, ScopeId = scopeId
        });
        var client = Client("user:" + created.User.Id, login, []);
        await SendAsync<bool>(client, HttpMethod.Post, "/api/me/password", new PasswordChangeRequest { CurrentPassword = created.Password, NewPassword = NewPassword });
        return (client, created.User.Id);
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
