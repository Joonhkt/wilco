using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Entities.Constants;
using Entities.Models;
using Entities.Settings;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Wilco.Api.Connectors;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Operations of the Clients area end to end, against the fake Metz cluster (seed 3) and the fake Semaphore, with real accounts
///     (Local mode): catalog offered from the templates, operation started from the page and followed to its end (audit of the launch
///     and of the end, person kept in the history), refusal without the function or outside the scope, code not retyped, arming, deployment
///     wizard (collisions, then client deployed and activated), destruction (retyping, arming, page marked destroyed).
/// </summary>
[TestFixture]
public sealed class ClientsOperationsIntegrationTests
{
    private const string NewPassword = "Bleu-Horizon-2026";
    private const string SemaphoreToken = "jeton-semaphore-operations";
    private static readonly byte[] _Key = RandomNumberGenerator.GetBytes(48);
    private readonly List<HttpClient> _Clients = [];
    private WebApplication _Services = null!;
    private ApiFactory _Factory = null!;
    private DatacenterDto _Metz = null!;
    private HttpClient _Admin = null!;

    /// <summary>Client support of the single client "acme": Operate clients, not updates.</summary>
    private HttpClient _SupportAcme = null!;

    /// <summary>Consultant who only sees VM 5001 (ACME database): partial view, without operations.</summary>
    private HttpClient _ConsultantVm = null!;

    /// <summary>Client operator on everything: catalog, updates, deployment, destruction.</summary>
    private HttpClient _Operator = null!;

    private IReadOnlyList<ClientCatalogProposalDto> _Proposals = [];
    private IReadOnlyList<ClientOperationDto> _Catalog = [];

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Services = FakeServicesApp.Build(new FakeServicesOptions
        {
            SmtpPort = -1, SemaphoreToken = SemaphoreToken, SemaphoreStep = TimeSpan.FromMilliseconds(15)
        }, configure: builder => builder.WebHost.UseTestServer());
        await _Services.StartAsync();

        _Factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Authentication:Mode"] = "Local", ["Authentication:LocalSigningKey"] = Convert.ToBase64String(_Key)
        }) { FakeServices = () => _Services.GetTestServer() };
        await _Factory.InitializeFakeMetzAsync();
        _Admin = Client("local:admin", "admin", [UserRoles.DevOps]);
        _Metz = await SendAsync<DatacenterDto>(_Admin, HttpMethod.Post, "/api/datacenters", ApiFactory.FakeDatacenter("Metz"));
        await SendAsync<IntegrationDto>(_Admin, HttpMethod.Put, $"/api/integrations/{IntegrationType.Semaphore}", new IntegrationUpsertRequest
        {
            Enabled = true, Url = "http://fake-services.test/semaphore", Secret = SemaphoreToken, Options = new IntegrationOptions { ProjectId = 1 }
        });
        await SendAsync<ClientImportResultDto>(_Admin, HttpMethod.Post, "/api/clients-registry/import", new ClientImportRequest { DatacenterId = _Metz.Id });
        // Semaphore tasks reread at each display: the history immediately shows those a test just started.
        await SendAsync<SettingDto>(_Admin, HttpMethod.Put, $"/api/settings/{ClientsSettings.StateCacheSeconds.Key}", new SettingUpdateRequest { Value = "0" });

        _SupportAcme = await PersonAsync("support.acme", Profiles.SupportClient, ScopeType.Client, "acme");
        _ConsultantVm = await PersonAsync("conso.vm", Profiles.SupportClient, ScopeType.Vm, $"{_Metz.Id}/5001");
        _Operator = await PersonAsync("marc.metz", Profiles.OperateurClient, ScopeType.All, null);

        // Catalog offered from the templates of the fake Semaphore, all retained: it is the Client operator who holds it.
        _Proposals = (await GetAsync<ClientCatalogProposalsDto>(_Operator, "/api/clients-catalog/proposals")).Proposals;
        _Catalog = await SendAsync<IReadOnlyList<ClientOperationDto>>(_Operator, HttpMethod.Post, "/api/clients-catalog/import",
            new ClientCatalogImportRequest { Operations = [.. _Proposals.Select(p => p.Operation)] });
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Admin.Dispose();
        _Clients.ForEach(c => c.Dispose());
        await _Factory.DisposeAsync();
        await _Services.DisposeAsync();
    }

    // ------------------------------------------------------------------------------------------- Catalogue

    [Test]
    public async Task Catalog_WhenProposedFromTemplates_ShouldClassifyEachTemplateAndBeTraced()
    {
        var byTemplate = _Catalog.ToDictionary(o => o.TemplateName);
        var support = await _SupportAcme.GetAsync("/api/clients-catalog");
        var audit = await AuditAsync(AuditActions.ClientCatalogCreate);

        Assert.Multiple(() =>
        {
            Assert.That(_Proposals.Select(p => p.Operation.TemplateName), Does.Not.Contain("Mise à jour d'un nœud Proxmox"), "projet des clients seulement");
            Assert.That(byTemplate["Redémarrer le service de l'application"] is { Category: ClientOperationCategory.Maintenance,
                Confirmation: ClientOperationConfirmation.Retype, Label: "Redémarrer le service de l'application" }, Is.True);
            Assert.That(byTemplate["Mettre à jour l'application"] is { Category: ClientOperationCategory.Update, Capability: Capabilities.ClientsUpdate,
                Confirmation: ClientOperationConfirmation.RetypeArmed }, Is.True);
            Assert.That(byTemplate["Déployer un client"] is { Category: ClientOperationCategory.Deploy, Capability: Capabilities.ClientsDeploy }, Is.True);
            Assert.That(byTemplate["Détruire un environnement"] is { Category: ClientOperationCategory.Destroy, Confirmation: ClientOperationConfirmation.RetypeArmed }, Is.True);
            Assert.That(byTemplate["Mettre à jour l'application"].Parameters.Select(p => p.Name), Does.Contain("version_cible"), "paramètres du questionnaire");
            Assert.That(support.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "le support ne tient pas le catalogue");
            Assert.That(audit.Count(a => a.UserEmail == "marc.metz"), Is.GreaterThanOrEqualTo(_Catalog.Count), "chaque ajout tracé");
        });
    }

    [Test]
    public async Task Catalog_WhenOperationIsInvalidOrStale_ShouldBeRefused()
    {
        var restart = Restart;
        var request = Upsert(restart);
        var badCapability = await _Operator.PutAsJsonAsync($"/api/clients-catalog/{restart.Id}", request with { Capability = Capabilities.ClientsDestroy },
            ApiFactory.Json);
        var missingTemplate = await _Operator.PostAsJsonAsync("/api/clients-catalog", request with { TemplateId = 999 }, ApiFactory.Json);
        var updated = await SendAsync<ClientOperationDto>(_Operator, HttpMethod.Put, $"/api/clients-catalog/{restart.Id}",
            request with { Description = "Arrête puis relance le service de l'application du client." });
        var stale = await _Operator.PutAsJsonAsync($"/api/clients-catalog/{restart.Id}", request with { Label = "Relancer" }, ApiFactory.Json);

        Assert.Multiple(async () =>
        {
            Assert.That(badCapability.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(missingTemplate.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await ErrorAsync(missingTemplate))?.Message, Does.Contain("Template 999 introuvable"));
            Assert.That(updated.Description, Is.EqualTo("Arrête puis relance le service de l'application du client."));
            Assert.That(stale.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "version lue dépassée : refusé, pas écrasé");
        });
        _Catalog = await GetAsync<IReadOnlyList<ClientOperationDto>>(_Operator, "/api/clients-catalog");
    }

    // ------------------------------------------------------------------------------------------- Launch and follow-up

    [Test]
    public async Task Launch_WhenSupportRunsAnOperation_ShouldFollowTheTaskToSuccessAndTraceTheLauncher()
    {
        var operations = await GetAsync<ClientOperationsDto>(_SupportAcme, "/api/clients/acme/operations");
        var restart = Restart;
        var run = await SendAsync<ClientRunDto>(_SupportAcme, HttpMethod.Post, $"/api/clients/acme/operations/{restart.Id}",
            new ClientOperationLaunchRequest { ConfirmCode = "acme" });
        var detail = await FollowAsync(_SupportAcme, "acme", run.Id);
        var history = await GetAsync<ClientHistoryDto>(_SupportAcme, "/api/clients/acme/history");
        var launched = (await AuditAsync(AuditActions.ClientRun)).Where(a => a.EntityId == "acme" && a.Success).ToList();
        var ended = (await AuditAsync(AuditActions.ClientRunEnd)).Where(a => a.EntityId == "acme").ToList();

        Assert.Multiple(() =>
        {
            Assert.That(operations.Operations.Select(o => o.Operation.Category), Is.All.Not.EqualTo(ClientOperationCategory.Update),
                "le support n'a pas « Mettre à jour les clients »");
            Assert.That(operations.Operations.Select(o => o.Operation.Id), Does.Contain(restart.Id));
            Assert.That(operations.CanDestroy, Is.False);
            Assert.That(detail.Run.Status, Is.EqualTo(SemaphoreTaskStatus.Success));
            Assert.That(detail.Run.User, Is.EqualTo("Support Acme"), "nom affiché, tiré de l'identifiant");
            Assert.That(history.Entries.Any(e => e.Source == ClientHistorySource.Semaphore && e.SemaphoreTaskId == run.TaskId && e.User == "Support Acme"),
                Is.True, "la personne, pas le compte de service de Semaphore");
            Assert.That(launched.Any(a => a.UserEmail == "support.acme" && a.Details!.Contains("Redémarrer le service de l'application", StringComparison.Ordinal)), Is.True);
            Assert.That(ended.Any(a => a.UserEmail == "support.acme" && a.Success && a.Details!.Contains($"tâche Semaphore {run.TaskId}", StringComparison.Ordinal)),
                Is.True, "fin tracée au nom de la personne qui l'a lancée");
        });
    }

    [Test]
    public async Task Launch_WhenATaskIsLaunched_ShouldBeFollowedByAOneStepJobUntilItsEnd()
    {
        var restart = Restart;
        var ok = await SendAsync<ClientRunDto>(_SupportAcme, HttpMethod.Post, $"/api/clients/acme/operations/{restart.Id}",
            new ClientOperationLaunchRequest { ConfirmCode = "acme" });
        var okJob = await FollowJobAsync(ok);
        var seen = await _Admin.GetAsync($"/api/jobs/{okJob.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(okJob.State, Is.EqualTo(JobState.Ok), "réussie avec la tâche");
            Assert.That(okJob.Title, Is.EqualTo($"{restart.Label} · {ok.ClientName}"));
            Assert.That(okJob.RequestedBy, Is.EqualTo("support.acme"), "le bandeau de la personne qui l'a lancée");
            Assert.That(okJob.Steps, Has.Count.EqualTo(1), "un job d'une étape");
            Assert.That(okJob.Steps[0].Link?.Url, Is.EqualTo($"http://fake-services.test/semaphore/project/{ok.ProjectId}/history?t={ok.TaskId}"),
                "lien vers le journal de la tâche");
            Assert.That(okJob.OperationNumber, Is.Not.Null.And.StartsWith("5152"), "son n°, comme les autres jobs (lancer, client)");
            Assert.That(okJob.Origin, Is.EqualTo("/clients/acme?tab=operations"));
            Assert.That(seen.StatusCode, Is.EqualTo(HttpStatusCode.OK), "vu dans Tâches par qui lit l'infrastructure");
        });
    }

    [Test]
    public async Task Launch_WhenFunctionIsMissingOrClientIsOutOfScope_ShouldBeRefusedAndTraced()
    {
        var update = _Catalog.Single(o => o.Category == ClientOperationCategory.Update);
        var restart = Restart;
        var noFunction = await _SupportAcme.PostAsJsonAsync($"/api/clients/acme/operations/{update.Id}",
            new ClientOperationLaunchRequest { Values = new Dictionary<string, string?> { ["version_cible"] = "1.4.0" }, ConfirmCode = "acme" }, ApiFactory.Json);
        var otherClient = await _SupportAcme.PostAsJsonAsync($"/api/clients/boreal/operations/{restart.Id}", new ClientOperationLaunchRequest(), ApiFactory.Json);
        var partial = await _ConsultantVm.PostAsJsonAsync($"/api/clients/acme/operations/{restart.Id}", new ClientOperationLaunchRequest(), ApiFactory.Json);
        var partialList = await GetAsync<ClientOperationsDto>(_ConsultantVm, "/api/clients/acme/operations");
        var denied = await AuditAsync(AuditActions.AccessDenied);

        Assert.Multiple(async () =>
        {
            Assert.That(noFunction.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await ErrorAsync(noFunction))?.Message, Does.Contain("Mettre à jour les clients"));
            Assert.That(otherClient.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "client hors périmètre : inconnu");
            Assert.That(partial.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "une VM du client ne suffit pas");
            Assert.That(partialList.Operations, Is.Empty);
            Assert.That(denied.Any(a => a.EntityId == "client:acme" && a.UserEmail == "support.acme"), Is.True);
            Assert.That(denied.Any(a => a.EntityId == "client:boreal" && a.UserEmail == "support.acme"), Is.True);
        });
    }

    [Test]
    public async Task Launch_WhenTheCodeIsNotRetyped_ShouldBeRefused()
    {
        var withoutRetype = await _SupportAcme.PostAsJsonAsync($"/api/clients/acme/operations/{Restart.Id}", new ClientOperationLaunchRequest(), ApiFactory.Json);

        Assert.Multiple(async () =>
        {
            Assert.That(withoutRetype.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await ErrorAsync(withoutRetype))?.Code, Is.EqualTo(ApiErrorCodes.ConfirmationRequired));
        });
    }

    [Test]
    public async Task Launch_WhenAValueDoesNotFitItsParameter_ShouldBeRefusedWith400AndStartNothing()
    {
        var update = _Catalog.Single(o => o.Category == ClientOperationCategory.Update);
        var before = (await GetAsync<ClientOperationsDto>(_Operator, "/api/clients/boreal/operations")).Runs.Count;
        var refused = await _Operator.PostAsJsonAsync($"/api/clients/boreal/operations/{update.Id}",
            new ClientOperationLaunchRequest { Values = new Dictionary<string, string?> { ["version_cible"] = "1.4.0", ["redemarrer"] = "peut-etre" }, ConfirmCode = "boreal" },
            ApiFactory.Json);
        var after = (await GetAsync<ClientOperationsDto>(_Operator, "/api/clients/boreal/operations")).Runs.Count;

        Assert.Multiple(() =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(after, Is.EqualTo(before), "rien lancé");
        });
    }

    [Test]
    public async Task Update_WhenDatacenterIsNotArmed_ShouldBeLockedThenLaunchedOnceArmed()
    {
        var update = _Catalog.Single(o => o.Category == ClientOperationCategory.Update);
        var request = new ClientOperationLaunchRequest
        {
            Values = new Dictionary<string, string?> { ["version_cible"] = "1.4.0", ["redemarrer"] = "non" }, ConfirmCode = "boreal"
        };
        // Arming holds for the whole datacenter (Metz): another test may have armed it for the operator.
        using (await _Operator.DeleteAsync("/api/clients/boreal/arming"))
        {
        }

        var locked = await _Operator.PostAsJsonAsync($"/api/clients/boreal/operations/{update.Id}", request, ApiFactory.Json);
        await ArmClientAsync(_Operator, "boreal");
        // Task kept running until stopped: under load, the script (15 ms steps) finished before ("Task is not running").
        var semaphore = _Services.Services.GetRequiredService<FakeSemaphoreState>();
        semaphore.HoldLaunchedTasks = true;
        ClientRunDto run, stopped;
        try
        {
            run = await SendAsync<ClientRunDto>(_Operator, HttpMethod.Post, $"/api/clients/boreal/operations/{update.Id}", request);
            stopped = await SendAsync<ClientRunDto>(_Operator, HttpMethod.Post, $"/api/clients/boreal/runs/{run.Id}/stop", null);
        }
        finally
        {
            semaphore.HoldLaunchedTasks = false;
        }

        var detail = await FollowAsync(_Operator, "boreal", run.Id);
        var refusals = (await AuditAsync(AuditActions.ClientRun)).Where(a => a.EntityId == "boreal" && !a.Success).ToList();
        var stops = (await AuditAsync(AuditActions.ClientRunStop)).Where(a => a.EntityId == "boreal").ToList();

        Assert.Multiple(async () =>
        {
            Assert.That(locked.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await ErrorAsync(locked))?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
            Assert.That(refusals.Any(a => a.Details!.Contains("lecture seule", StringComparison.Ordinal)), Is.True, "refus de l'armement tracé au nom du client");
            Assert.That(stopped.Id, Is.EqualTo(run.Id));
            Assert.That(detail.Run.Status, Is.EqualTo(SemaphoreTaskStatus.Stopped), "arrêt demandé dans Semaphore");
            Assert.That(stops.Single().UserEmail, Is.EqualTo("marc.metz"));
            Assert.That(detail.Run.Values.Select(v => v.Value), Is.EquivalentTo(new[] { "1.4.0", "Non" }), "libellé du choix");
        });
    }

    [Test]
    public async Task Update_WhenRoleOnlyUpdatesTheClient_ShouldArmThroughTheFicheAndLaunchNothingElse()
    {
        var role = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles",
            new RoleUpsertRequest { Name = "Mises à jour clients", Description = "Mettre à jour les clients seulement", Functions = [Capabilities.ClientsUpdate] });
        var updater = await PersonAsync("maj.delta", role.Id, ScopeType.Client, "delta");
        var update = _Catalog.Single(o => o.Category == ClientOperationCategory.Update);
        var restart = Restart;

        await ArmClientAsync(updater, "delta");
        var run = await SendAsync<ClientRunDto>(updater, HttpMethod.Post, $"/api/clients/delta/operations/{update.Id}", new ClientOperationLaunchRequest
        {
            Values = new Dictionary<string, string?> { ["version_cible"] = "1.4.0" }, ConfirmCode = "delta"
        });
        var detail = await FollowAsync(updater, "delta", run.Id);
        var operate = await updater.PostAsJsonAsync($"/api/clients/delta/operations/{restart.Id}", new ClientOperationLaunchRequest(), ApiFactory.Json);
        var vm = await updater.PostAsJsonAsync("/api/clients/delta/vms/5030/power", new ClientPowerRequest { Action = PowerAction.Reboot }, ApiFactory.Json);
        var fiche = await GetAsync<ClientDetailDto>(updater, "/api/clients/delta");

        Assert.Multiple(() =>
        {
            Assert.That(detail.Run.Status, Is.EqualTo(SemaphoreTaskStatus.Success), "armement par la fiche du client, mise à jour lancée");
            Assert.That(operate.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "« Opérer les clients » absent");
            Assert.That(vm.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "pas de geste sur les VM sans « Opérer les clients »");
            Assert.That(fiche is { CanRunOperations: true, CanOperate: false, CanDestroy: false }, Is.True);
        });
    }

    // ------------------------------------------------------------------------------------------- Deployment

    [Test]
    public async Task Deploy_WhenCodeCollidesThenNewClient_ShouldListCollisionsThenDeployAndActivateTheClient()
    {
        var setup = await GetAsync<ClientDeploySetupDto>(_Operator, "/api/clients-deploy/setup");
        var values = new Dictionary<string, string?> { ["app_version"] = "1.3.0", ["taille"] = "M" };
        var collision = await SendAsync<ClientDeployPlanDto>(_Operator, HttpMethod.Post, "/api/clients-deploy/plan",
            new ClientDeployRequest { Code = "acme", Name = "ACME bis", Values = values });
        var plan = await SendAsync<ClientDeployPlanDto>(_Operator, HttpMethod.Post, "/api/clients-deploy/plan",
            new ClientDeployRequest { Code = "gamma", Name = "Gamma Conseil", Values = values });
        var refused = await _Operator.PostAsJsonAsync("/api/clients-deploy", new ClientDeployRequest { Code = "acme", Name = "ACME bis", Values = values, ConfirmCode = "acme" },
            ApiFactory.Json);
        var noRetype = await _Operator.PostAsJsonAsync("/api/clients-deploy", new ClientDeployRequest { Code = "gamma", Name = "Gamma Conseil", Values = values },
            ApiFactory.Json);
        var support = await _SupportAcme.GetAsync("/api/clients-deploy/setup");

        var result = await SendAsync<ClientDeployResultDto>(_Operator, HttpMethod.Post, "/api/clients-deploy",
            new ClientDeployRequest { Code = "gamma", Name = "Gamma Conseil", Values = values, ConfirmCode = "gamma" });
        var detail = await FollowAsync(_Operator, "gamma", result.Run.Id);
        // The background tracking can close the task first: its record is activated, then the end is audited, just after.
        async Task<List<AuditEntryDto>> EndedAsync() => [.. (await AuditAsync(AuditActions.ClientRunEnd)).Where(a => a.EntityId == "gamma")];
        var ended = await EndedAsync();
        for (var watch = Stopwatch.StartNew(); ended.Count == 0 && watch.Elapsed < TimeSpan.FromSeconds(30); ended = await EndedAsync())
            await Task.Delay(100);
        var client = (await GetAsync<IReadOnlyList<ClientDto>>(_Operator, "/api/clients-registry")).Single(c => c.Code == "gamma");

        Assert.Multiple(async () =>
        {
            Assert.That(setup is { Error: null, Rules.VmIdBase: 5000, Rules.VmIdStep: 10, RulesValidated: false }, Is.True, setup.Error);
            Assert.That(setup.Datacenter?.Name, Is.EqualTo("Metz"));
            Assert.That(collision.Collisions.Select(c => c.Kind), Is.SupersetOf(new[]
            {
                ClientCollisionKind.Code, ClientCollisionKind.Pool, ClientCollisionKind.VmName, ClientCollisionKind.Environment
            }));
            Assert.That(plan.CanDeploy, Is.True, string.Join(" ", plan.Collisions.Select(c => c.Message)));
            Assert.That(plan.Vms.Select(v => (v.VmId, v.Name)), Is.EqualTo(new[] { (5160, "gamma-app-01"), (5161, "gamma-db-01") }), "première tranche libre");
            Assert.That(plan.Vlan, Is.EqualTo(216));
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "collision : rien n'est créé");
            Assert.That(noRetype.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(support.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "le support ne déploie pas");
            Assert.That(result.Client.Active, Is.False, "inactive tant que le déploiement n'a pas réussi");
            Assert.That(detail.Run.Status, Is.EqualTo(SemaphoreTaskStatus.Success), string.Join("\n", detail.Output.Select(l => l.Output)));
            Assert.That(client is { Active: true, Pool: "gamma", AppVersion: "1.3.0", SemaphoreEnvironmentName: "gamma" }, Is.True, "fiche activée");
            Assert.That(ended.Single().Details, Does.Contain("fiche du client activée"));
            Assert.That((await AuditAsync(AuditActions.ClientDeploy)).Any(a => a.EntityId == "gamma" && a.Success && a.Details!.Contains("gamma-app-01 (5160)", StringComparison.Ordinal)),
                Is.True);
        });
    }

    [Test]
    public async Task Deploy_WhenAKeyAsksOnProduction_ShouldWaitForThePerson()
    {
        var key = (await SendAsync<ApiTokenCreatedDto>(_Operator, HttpMethod.Post, "/api/me/tokens", new ApiTokenCreateRequest
        {
            Name = "deploiement", Scope = global::Entities.Services.ApiTokenScopes.WriteAll
        })).Token;
        var request = new ClientDeployRequest
        {
            Code = "oscar", Name = "Oscar Conseil", Values = new Dictionary<string, string?> { ["app_version"] = "1.3.0", ["taille"] = "M" }, ConfirmCode = "oscar"
        };
        using var api = _Factory.CreateClient();
        api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        var byApi = await api.PostAsJsonAsync("/api/clients-deploy", request, ApiFactory.Json);

        var http = _Factory.CreateClient();
        await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(http.BaseAddress!, "/mcp"), TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + key }
        }, http, NullLoggerFactory.Instance, ownsHttpClient: true));
        var arguments = new Dictionary<string, object?>
        {
            ["code"] = "oscar", ["name"] = "Oscar Conseil", ["values"] = new[] { "app_version=1.3.0", "taille=M" }, ["confirmName"] = "oscar"
        };
        var preview = Text(await mcp.CallToolAsync("deploy_client_deploy", arguments));
        arguments["previewId"] = Regex.Match(preview, "previewId[ =:]+([0-9a-f]{12})").Groups[1].Value;
        var asked = Text(await mcp.CallToolAsync("deploy_client_deploy", arguments));
        var clients = await GetAsync<IReadOnlyList<ClientDto>>(_Operator, "/api/clients-registry");

        Assert.Multiple(() =>
        {
            Assert.That(byApi.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(asked, Does.StartWith("Rien n'est fait").And.Contain($"/arming/{_Metz.Id}/"), preview);
            Assert.That(clients.Select(c => c.Code), Does.Not.Contain("oscar"), "rien n'est créé avant l'accord");
        });

        static string Text(CallToolResult result) => string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text));
    }

    // ------------------------------------------------------------------------------------------- Destruction

    [Test]
    public async Task Destroy_WithoutRetypeOrArming_ShouldBeRefusedThenMarkTheClientDestroyed()
    {
        var noRetype = await _Operator.PostAsJsonAsync("/api/clients/fjord/destroy", new ClientDestroyRequest { Reason = "Fin de contrat" }, ApiFactory.Json);
        var noReason = await _Operator.PostAsJsonAsync("/api/clients/fjord/destroy", new ClientDestroyRequest { ConfirmCode = "fjord" }, ApiFactory.Json);
        using (await _Operator.DeleteAsync("/api/clients/fjord/arming"))
        {
        }

        var notArmed = await _Operator.PostAsJsonAsync("/api/clients/fjord/destroy", new ClientDestroyRequest { ConfirmCode = "fjord", Reason = "Fin de contrat" },
            ApiFactory.Json);
        var support = await _SupportAcme.PostAsJsonAsync("/api/clients/acme/destroy", new ClientDestroyRequest { ConfirmCode = "acme", Reason = "Essai" }, ApiFactory.Json);
        await ArmClientAsync(_Operator, "fjord");
        var run = await SendAsync<ClientRunDto>(_Operator, HttpMethod.Post, "/api/clients/fjord/destroy",
            new ClientDestroyRequest { ConfirmCode = "fjord", Reason = "Fin de contrat" });
        var detail = await FollowAsync(_Operator, "fjord", run.Id);
        var fiche = await GetAsync<ClientDetailDto>(_Operator, "/api/clients/fjord");
        var reactivate = await _Operator.PutAsJsonAsync("/api/clients-registry/fjord/active", new ClientActiveRequest { Active = true }, ApiFactory.Json);
        var afterwards = await _Operator.PostAsJsonAsync($"/api/clients/fjord/operations/{Restart.Id}", new ClientOperationLaunchRequest(), ApiFactory.Json);
        var destroys = (await AuditAsync(AuditActions.ClientDestroy)).Where(a => a.EntityId == "fjord").ToList();

        Assert.Multiple(async () =>
        {
            Assert.That(noRetype.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await ErrorAsync(noRetype))?.Code, Is.EqualTo(ApiErrorCodes.ConfirmationRequired));
            Assert.That(noReason.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(notArmed.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await ErrorAsync(notArmed))?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
            Assert.That(support.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "le support ne détruit pas");
            Assert.That(detail.Run.Status, Is.EqualTo(SemaphoreTaskStatus.Success), string.Join("\n", detail.Output.Select(l => l.Output)));
            Assert.That(detail.Run.Reason, Is.EqualTo("Fin de contrat"));
            Assert.That(fiche.Client is { IsDestroyed: true, Active: false, DestroyedBy: "marc.metz" }, Is.True, "fiche gardée, marquée détruite");
            Assert.That(fiche is { CanRunOperations: false, CanDestroy: false }, Is.True);
            Assert.That(reactivate.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "un client détruit ne se réactive pas");
            Assert.That(afterwards.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(destroys.Count(a => !a.Success), Is.GreaterThanOrEqualTo(2), "refus (ressaisie, armement) tracés");
            Assert.That(destroys.Any(a => a.Success && a.Details!.Contains("motif : Fin de contrat", StringComparison.Ordinal)), Is.True);
        });
    }

    [Test]
    public async Task StopRun_WhenADestructionRunsAndTheDatacenterIsNotArmed_ShouldBeLocked()
    {
        await ArmClientAsync(_Operator, "eole");
        var run = await SendAsync<ClientRunDto>(_Operator, HttpMethod.Post, "/api/clients/eole/destroy",
            new ClientDestroyRequest { ConfirmCode = "eole", Reason = "Fin de contrat" });
        using (await _Operator.DeleteAsync("/api/clients/eole/arming"))
        {
        }

        using var stop = await _Operator.PostAsync($"/api/clients/eole/runs/{run.Id}/stop", null);
        var error = await ErrorAsync(stop);
        var refused = (await AuditAsync(AuditActions.ClientRunStop)).Where(a => a.EntityId == "eole" && !a.Success).ToList();
        await FollowAsync(_Operator, "eole", run.Id);

        Assert.Multiple(() =>
        {
            Assert.That(stop.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "destruction arrêtée en cours : client à moitié détruit");
            Assert.That(error?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
            Assert.That(refused, Is.Not.Empty, "refus tracé");
        });
    }

    [Test]
    public async Task StopRun_WhenTheTaskIsAlreadyOverInSemaphore_ShouldStopNothingAndRecordItsEnd()
    {
        var run = await RestartAcmeAsync();
        await UpdateRunAsync(run.Id, run.ProjectId, run.TaskId);

        using var stop = await _SupportAcme.PostAsync($"/api/clients/acme/runs/{run.Id}/stop", null);
        var error = await ErrorAsync(stop);

        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        var row = await db.ClientRuns.AsNoTracking().SingleAsync(r => r.Id == run.Id);
        Assert.Multiple(() =>
        {
            Assert.That(stop.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), error?.Message);
            Assert.That(row is { Status: SemaphoreTaskStatus.Success, EndedAt: not null }, Is.True, "its real end, not a stop");
        });
    }

    [Test]
    public async Task StopRun_WhenThePlanWaitsForItsConfirmation_ShouldRejectIt()
    {
        var semaphore = _Factory.Services.GetRequiredService<ISemaphoreClient>();
        var template = (await semaphore.GetTemplatesAsync(FakeSemaphoreState.InfraProject, CancellationToken.None)).First(t => t.App == "tofu");
        var plan = await semaphore.StartPlanTaskAsync(FakeSemaphoreState.InfraProject, template.Id, """{"client_code":"acme","client_cc":10}""", CancellationToken.None);
        while (!plan.AwaitsConfirmation)
        {
            await Task.Delay(50);
            plan = await semaphore.GetTaskAsync(FakeSemaphoreState.InfraProject, plan.Id, CancellationToken.None);
        }

        var run = await RestartAcmeAsync();
        await UpdateRunAsync(run.Id, FakeSemaphoreState.InfraProject, plan.Id);

        await SendAsync<ClientRunDto>(_SupportAcme, HttpMethod.Post, $"/api/clients/acme/runs/{run.Id}/stop", null);
        var detail = await FollowAsync(_SupportAcme, "acme", run.Id);

        Assert.Multiple(() =>
        {
            Assert.That(detail.Run.Status, Is.EqualTo(SemaphoreTaskStatus.Stopped));
            Assert.That(detail.Output.Select(l => l.Output), Has.None.Contains("stopped by user"), "rejected: a stop would leave it stopping for ever");
        });
    }

    // ------------------------------------------------------------------------------------------- Outils

    /// <summary>A restart of acme, launched then followed to its end.</summary>
    private async Task<ClientRunDto> RestartAcmeAsync()
    {
        var run = await SendAsync<ClientRunDto>(_SupportAcme, HttpMethod.Post, $"/api/clients/acme/operations/{Restart.Id}",
            new ClientOperationLaunchRequest { ConfirmCode = "acme" });
        return (await FollowAsync(_SupportAcme, "acme", run.Id)).Run;
    }

    /// <summary>The row as wilco had it before the end of its task.</summary>
    private async Task UpdateRunAsync(long id, int project, int task)
    {
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        await db.ClientRuns.Where(r => r.Id == id).ExecuteUpdateAsync(u => u.SetProperty(r => r.ProjectId, project).SetProperty(r => r.TaskId, task)
            .SetProperty(r => r.Status, SemaphoreTaskStatus.Running).SetProperty(r => r.EndedAt, (DateTimeOffset?)null));
    }

    /// <summary>"Redémarrer le service de l'application": a maintenance operation, without parameter, client code retyped.</summary>
    private ClientOperationDto Restart => _Catalog.First(o => o.TemplateName == "Redémarrer le service de l'application");

    private static ClientOperationUpsertRequest Upsert(ClientOperationDto o) => new()
    {
        Version = o.Version, ProjectId = o.ProjectId, TemplateId = o.TemplateId, TemplateName = o.TemplateName, Label = o.Label, Description = o.Description,
        Category = o.Category, Capability = o.Capability, Parameters = o.Parameters, Confirmation = o.Confirmation,
        Active = o.Active, SortOrder = o.SortOrder
    };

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

    /// <summary>Job that follows the task, until its end.</summary>
    private async Task<JobDto> FollowJobAsync(ClientRunDto run)
    {
        var jobs = _Factory.Services.GetRequiredService<IJobRunner>();
        var title = $"{run.Label} · {run.ClientName}";
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var job = jobs.GetRecent().FirstOrDefault(j => j.Tool == ToolIds.ClientRun && j.Title == title && j.StartedAt >= run.StartedAt.AddSeconds(-5)
                                                         && j.Steps.Any(s => s.Link?.Url.EndsWith($"t={run.TaskId}", StringComparison.Ordinal) == true));
            if (job is { IsFinished: true } || watch.Elapsed > TimeSpan.FromSeconds(40))
                return job ?? throw new AssertionException($"aucun job pour la tâche {run.TaskId}");
            await Task.Delay(200);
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
    private async Task<HttpClient> PersonAsync(string login, string role, ScopeType scope, string? scopeId)
    {
        var created = await SendAsync<TemporaryPasswordDto>(_Admin, HttpMethod.Post, "/api/rights/users",
            new UserUpsertRequest { Login = login, DisplayName = login, Email = login + "@example.com" });
        await _Factory.GrantAsync(_Admin, new AssignmentRequest
        {
            PrincipalType = PrincipalType.User, PrincipalId = created.User.Id, Profile = role, ScopeType = scope, ScopeId = scopeId
        });
        var client = Client("user:" + created.User.Id, login, []);
        await SendAsync<bool>(client, HttpMethod.Post, "/api/me/password", new PasswordChangeRequest { CurrentPassword = created.Password, NewPassword = NewPassword });
        return client;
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
