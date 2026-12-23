using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Entities.Models;
using Entities.Validation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Connectors;
using Wilco.Api.Exceptions;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Connectors of the Clients area end to end against the fake in-memory Semaphore, Guacamole and Uptime Kuma (named HTTP clients
///     redirected by <see cref="ApiFactory.FakeServices" />): reads, launch of a task followed until its end, environments,
///     Guacamole links, probes, and errors (not configured, unreachable, refusal) without ever a secret in the response.
/// </summary>
[TestFixture]
public sealed class ConnectorsIntegrationTests
{
    private const string SemaphoreToken = "jeton-semaphore-de-test-9c1d";
    private const string GuacamolePassword = "mot de passe Guacamole 7€";
    private const string ServicesUrl = "http://fake-services.test";
    private const string GuacamolePublicUrl = "https://guacamole.example.com/guacamole";
    private static readonly TimeSpan _TaskTimeout = TimeSpan.FromSeconds(20);

    private WebApplication _Services = null!;
    private FakeSemaphoreState _Semaphore = null!;
    private FakeGuacamoleState _Guacamole = null!;
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Services = FakeServicesApp.Build(new FakeServicesOptions
        {
            SmtpPort = -1, SemaphoreToken = SemaphoreToken, SemaphoreStep = TimeSpan.FromMilliseconds(20), GuacamoleUser = "wilco",
            GuacamolePassword = GuacamolePassword
        }, configure: builder => builder.WebHost.UseTestServer());
        await _Services.StartAsync();
        _Semaphore = _Services.Services.GetRequiredService<FakeSemaphoreState>();
        _Guacamole = _Services.Services.GetRequiredService<FakeGuacamoleState>();

        _Factory = new ApiFactory { FakeServices = () => _Services.GetTestServer() };
        _Client = _Factory.CreateClient();
        await SaveAsync(_Client, IntegrationType.Semaphore, SemaphoreSettings());
        await SaveAsync(_Client, IntegrationType.Guacamole, GuacamoleSettings());
        await SaveAsync(_Client, IntegrationType.UptimeKuma, KumaSettings());
        await SaveAsync(_Client, IntegrationType.Gatus, new IntegrationUpsertRequest { Enabled = true, Url = ServicesUrl + "/gatus" });
        await SaveAsync(_Client, IntegrationType.Terrakube, TerrakubeSettings());
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
        await _Services.DisposeAsync();
    }

    private ISemaphoreClient Semaphore => _Factory.Services.GetRequiredService<ISemaphoreClient>();
    private IGuacamoleClient Guacamole => _Factory.Services.GetRequiredService<IGuacamoleClient>();
    private IGatusClient Gatus => _Factory.Services.GetRequiredService<IGatusClient>();

    private IUptimeKumaClient Kuma => _Factory.Services.GetRequiredService<IUptimeKumaClient>();

    private static IntegrationUpsertRequest SemaphoreSettings(string url = ServicesUrl + "/semaphore", string token = SemaphoreToken, int? project = 1) => new()
    {
        Enabled = true, Url = url, Secret = token, Options = new IntegrationOptions { ProjectId = project }
    };

    private static IntegrationUpsertRequest GuacamoleSettings(string url = ServicesUrl + "/guacamole", string password = GuacamolePassword) => new()
    {
        Enabled = true, Url = url, Username = "wilco", Secret = password, Options = new IntegrationOptions { PublicUrl = GuacamolePublicUrl }
    };

    private static IntegrationUpsertRequest TerrakubeSettings() => new() { Enabled = true, Url = ServicesUrl + "/terrakube", Secret = "demo-terrakube-token" };

    private static IntegrationUpsertRequest KumaSettings(string url = ServicesUrl + "/kuma", params string[] pages) => new()
    {
        Enabled = true, Url = url, Options = new IntegrationOptions { StatusPages = pages.Length == 0 ? [FakeUptimeKumaState.Slug] : pages }
    };

    [Test]
    public async Task Semaphore_WhenConfigured_ShouldReadProjectsTemplatesEnvironmentsAndHistory()
    {
        var projects = await GetAsync<IReadOnlyList<SemaphoreProjectDto>>(_Client, "/api/connectors/semaphore/projects");
        var templates = await GetAsync<IReadOnlyList<SemaphoreTemplateDto>>(_Client, "/api/connectors/semaphore/projects/1/templates");
        var environmentsRaw = await _Client.GetStringAsync("/api/connectors/semaphore/projects/1/environments");
        var environments = await GetAsync<IReadOnlyList<SemaphoreEnvironmentDto>>(_Client, "/api/connectors/semaphore/projects/1/environments");
        var tasks = await GetAsync<IReadOnlyList<SemaphoreTaskDto>>(_Client, "/api/connectors/semaphore/projects/1/tasks?limit=200");
        var update = templates.Single(t => t.Name == "Mettre à jour l'application");
        var deploy = templates.Single(t => t.Name == "Déployer un client");
        var updates = tasks.Where(t => t.TemplateName == "Mettre à jour l'application" && (t.ExtraVarsJson ?? "").Contains("\"client_code\":\"acme\"", StringComparison.Ordinal)).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(projects.Select(p => p.Name), Is.EquivalentTo(new[] { "Metz", "Infrastructure" }));
            Assert.That(templates.Select(t => t.Name), Is.SupersetOf(new[]
            {
                "Déployer un client", "Détruire un environnement", "Mettre à jour l'application", "Redémarrer le service de l'application"
            }));
            Assert.That(update.SurveyVars[0] is { Name: "version_cible", Required: true }, Is.True, "version_cible obligatoire");
            Assert.That(deploy.EnvironmentId, Is.EqualTo(FakeSemaphoreState.DeploymentEnvironment));
            Assert.That(deploy.SurveyVars.Single(v => v.Name == "taille") is { Type: "enum", DefaultValue: "M", Values.Count: 3 }, Is.True, "choix d'un enum");
            Assert.That(environments.Select(e => e.Name), Is.SupersetOf(new[] { ".regles", "acme", "boreal", "citadel", "delta", "eole", "fjord" }));
            Assert.That(environments.Single(e => e.Name == ".regles").ExtraVarsJson, Does.Contain("\"vmid_base\":5000").And.Contain("\"vlan_base\":200"));
            Assert.That(environments.Single(e => e.Name == "acme").ExtraVarsJson, Does.Contain("\"client_name\":\"ACME Industrie\"").And.Contain("acme-app-01"));
            Assert.That(environmentsRaw, Does.Not.Contain("mariadb_root_password").And.Not.Contain("password"), "secrets jamais relus");
            Assert.That(updates.Select(t => t.Status), Is.SupersetOf(new[] { SemaphoreTaskStatus.Success, SemaphoreTaskStatus.Error }),
                "une MAJ réussie et une en échec par client");
            Assert.That(tasks.Zip(tasks.Skip(1)).All(p => p.First.Created >= p.Second.Created), Is.True, "les plus récentes d'abord");
            Assert.That(tasks.Where(t => !t.IsFinished).Select(t => t.TemplateName), Is.EqualTo(new[] { "Déployer un client" }),
                "historique terminé, sauf le déploiement en cours de la démo");
            Assert.That(tasks.Where(t => t.IsFinished).All(t => t.Start is not null && t.End is not null), Is.True);
        });
    }

    [Test]
    public async Task StartTask_WhenClientEnvironmentGiven_ShouldRunWithItsVariablesUntilSuccess()
    {
        var restart = await TemplateAsync("Redémarrer le service de l'application");
        var acme = await EnvironmentAsync("acme");

        var started = await Semaphore.StartTaskAsync(1, restart.Id, acme.Id, null, CancellationToken.None);
        var finished = await WaitAsync(started.Id);
        var output = await GetAsync<IReadOnlyList<SemaphoreOutputLine>>(_Client, $"/api/connectors/semaphore/projects/1/tasks/{started.Id}/output");
        var viaApi = await GetAsync<SemaphoreTaskDto>(_Client, $"/api/connectors/semaphore/projects/1/tasks/{started.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(started.Status, Is.EqualTo(SemaphoreTaskStatus.Waiting));
            Assert.That(started is { TemplateName: "Redémarrer le service de l'application", EnvironmentId: not null }, Is.True);
            Assert.That(finished.Status, Is.EqualTo(SemaphoreTaskStatus.Success));
            Assert.That(finished.ExtraVarsJson, Does.Contain("\"client_code\":\"acme\""), "variables de l'environnement du client");
            Assert.That(viaApi is { Status: SemaphoreTaskStatus.Success, TemplateName: "Redémarrer le service de l'application" }, Is.True, "nom du template relu");
            Assert.That(output.Select(l => l.Output), Has.Some.Contains("changed: [acme-app-01]"));
            Assert.That(output.Select(l => l.Output), Has.Some.StartsWith("PLAY RECAP"));
            Assert.That(output.Zip(output.Skip(1)).All(p => p.First.Time <= p.Second.Time), Is.True, "ordre chronologique");
            Assert.That(_Semaphore.LaunchedTaskIds, Does.Contain(started.Id));
        });
    }

    [Test]
    public async Task StopTask_WhenRunning_ShouldEndStoppedAndRefuseASecondStop()
    {
        var update = await TemplateAsync("Mettre à jour l'application");
        var delta = await EnvironmentAsync("delta");

        var task = await Semaphore.StartTaskAsync(1, update.Id, delta.Id, "{\"version_cible\": \"1.3.0\"}", CancellationToken.None);
        await Semaphore.StopTaskAsync(1, task.Id, CancellationToken.None);
        var stopped = await WaitAsync(task.Id);
        var again = await Assert.ThrowsAsync<ApiException>(() => Semaphore.StopTaskAsync(1, task.Id, CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(stopped.Status, Is.EqualTo(SemaphoreTaskStatus.Stopped));
            Assert.That(again!.Code, Is.EqualTo(ApiErrorCodes.BadRequest));
            Assert.That(again.Message, Does.Contain("Task is not running"));
        });
    }

    [Test]
    public async Task Environments_WhenCreatedThenUpdated_ShouldKeepTheirEnvironmentVariablesAndNeverTheSecrets()
    {
        var created = await Semaphore.CreateEnvironmentAsync(1, "gamma", "{\"client_code\": \"gamma\"}", CancellationToken.None);
        var eole = await EnvironmentAsync("eole");
        var variables = JsonNode.Parse(eole.ExtraVarsJson)!.AsObject();
        variables["note"] = "mise à jour par les tests";
        var updated = await Semaphore.UpdateEnvironmentAsync(1, eole.Id, "eole", variables.ToJsonString(), CancellationToken.None);
        var all = await Semaphore.GetEnvironmentsAsync(1, CancellationToken.None);
        var invalid = await Assert.ThrowsAsync<ApiException>(() => Semaphore.CreateEnvironmentAsync(1, "delta-bis", "[1, 2]", CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(created is { Name: "gamma", ProjectId: 1 } && created.Id > 0, Is.True);
            Assert.That(created.ExtraVarsJson, Is.EqualTo("{\"client_code\":\"gamma\"}"));
            Assert.That(all.Single(e => e.Id == created.Id).Name, Is.EqualTo("gamma"));
            Assert.That(updated.ExtraVarsJson, Does.Contain("mise à jour par les tests"));
            Assert.That(all.Single(e => e.Id == eole.Id).ExtraVarsJson, Does.Contain("mise à jour par les tests").And.Contain("\"client_code\":\"eole\""));
            Assert.That(_Semaphore.EnvironmentVariables(eole.Id), Is.EqualTo("{\"TZ\":\"Europe/Paris\"}"), "variables d'environnement reportées");
            Assert.That(invalid!.Code, Is.EqualTo(ApiErrorCodes.ValidationError), "variables : un objet JSON");
        });
    }

    [Test]
    public async Task Guacamole_WhenConfigured_ShouldListConnectionsByClientAndReuseItsToken()
    {
        var logins = _Guacamole.Logins;
        var links = await GetAsync<IReadOnlyList<GuacamoleConnectionLinkDto>>(_Client, "/api/connectors/guacamole/connections");
        var again = await Guacamole.GetConnectionsAsync(CancellationToken.None);
        var reused = _Guacamole.Logins - logins;
        _Guacamole.ExpireTokens();
        var afterExpiry = await Guacamole.GetConnectionsAsync(CancellationToken.None);

        var acme = links.Single(l => l.Connection.Name == "acme-app-01 (RDP)");
        var encoded = acme.Url![(GuacamolePublicUrl + "/#/client/").Length..];
        var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(Uri.UnescapeDataString(encoded)));

        Assert.Multiple(() =>
        {
            Assert.That(links, Has.Count.EqualTo(35), "une connexion par VM des 14 clients déployés, plus 2 d'infrastructure");
            Assert.That(acme.Connection is { Protocol: "rdp", GroupName: "ACME Industrie", ActiveConnections: 1 }, Is.True);
            Assert.That(links.Single(l => l.Connection.Name == "boreal-db-01 (SSH)").Connection.Protocol, Is.EqualTo("ssh"));
            Assert.That(acme.Url, Does.StartWith(GuacamolePublicUrl + "/#/client/"), "adresse pour le navigateur");
            Assert.That(decoded, Is.EqualTo($"{acme.Connection.Identifier}\0c\0mysql"));
            Assert.That(acme.Url, Does.Not.Contain("token"), "jamais de jeton dans un lien");
            Assert.That(again, Has.Count.EqualTo(35));
            Assert.That(reused, Is.LessThanOrEqualTo(1), "jeton réutilisé d'un appel à l'autre");
            Assert.That(afterExpiry, Has.Count.EqualTo(35), "jeton expiré : renouvelé sans erreur");
            Assert.That(_Guacamole.Logins - logins, Is.EqualTo(reused + 1));
        });
    }

    [Test]
    public async Task Guacamole_WhenTheTokenIsRefused_ShouldLogTheDiscardedSessionOutBeforeOpeningANewOne()
    {
        await Guacamole.GetConnectionsAsync(CancellationToken.None);
        var (logins, logouts) = (_Guacamole.Logins, _Guacamole.Logouts);
        _Guacamole.ExpireTokens();

        var again = await Guacamole.GetConnectionsAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(again, Is.Not.Empty);
            Assert.That(_Guacamole.Logins - logins, Is.EqualTo(1), "une seule nouvelle session");
            Assert.That(_Guacamole.Logouts - logouts, Is.EqualTo(1), "l'ancienne session est rendue, pas laissée ouverte côté serveur");
        });
    }

    [Test]
    public async Task Gatus_WhenConfigured_ShouldReadEndpointsWithTheirUptime()
    {
        var endpoints = await Gatus.GetEndpointsAsync(CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(endpoints, Has.Count.EqualTo(4));
            Assert.That(endpoints.Single(e => e.Group == "citadelle").Healthy, Is.False);
            Assert.That(endpoints.First(e => e.Key == "acme_portail").Uptime30d, Is.EqualTo(0.9998));
            Assert.That(Gatus.CheckHealthAsync(CancellationToken.None).Result, Is.Null);
        });
    }

    [Test]
    public async Task UptimeKuma_WhenConfigured_ShouldReadMonitorsWithTheirLastState()
    {
        var monitors = await GetAsync<IReadOnlyList<UptimeMonitorDto>>(_Client, "/api/connectors/uptime-kuma/monitors");
        var shared = await Kuma.GetMonitorsAsync(CancellationToken.None);
        var acme = monitors.Single(m => m.Name == "acme · app");

        Assert.Multiple(() =>
        {
            Assert.That(monitors, Has.Count.EqualTo(28), "deux sondes par client déployé");
            Assert.That(shared.Select(m => m.Id), Is.EqualTo(monitors.Select(m => m.Id)), "lecture partagée");
            Assert.That(monitors.Single(m => m.Name == "citadel · app") is { Status: UptimeStatus.Down, Message: "timeout of 48000ms exceeded" }, Is.True);
            Assert.That(monitors.Single(m => m.Name == "eole · MariaDB").Status, Is.EqualTo(UptimeStatus.Maintenance));
            Assert.That(acme is { Status: UptimeStatus.Up, GroupName: "ACME Industrie", Message: "200 - OK" }, Is.True);
            Assert.That(acme.Uptime24h, Is.InRange(0.99, 1));
            Assert.That(acme.PingMs, Is.Not.Null);
            Assert.That(acme.LastCheck, Is.EqualTo(DateTimeOffset.UtcNow).Within(TimeSpan.FromMinutes(2)));
        });
    }

    [Test]
    public async Task Test_WhenConnectorsSaved_ShouldReportWhatEachOneReads()
    {
        var semaphore = await TestAsync(_Client, IntegrationType.Semaphore, SemaphoreSettings(token: ""));
        var guacamole = await TestAsync(_Client, IntegrationType.Guacamole, GuacamoleSettings(password: ""));
        var kuma = await TestAsync(_Client, IntegrationType.UptimeKuma, KumaSettings());
        var gatus = await TestAsync(_Client, IntegrationType.Gatus, new IntegrationUpsertRequest { Enabled = true, Url = ServicesUrl + "/gatus" });
        var terrakube = await TestAsync(_Client, IntegrationType.Terrakube, TerrakubeSettings());
        var missingProject = await TestAsync(_Client, IntegrationType.Semaphore, SemaphoreSettings(project: 42));
        var integrations = await GetAsync<IReadOnlyList<IntegrationDto>>(_Client, "/api/integrations");

        Assert.Multiple(() =>
        {
            Assert.That(semaphore.Success, Is.True, semaphore.Message + " " + semaphore.TechnicalDetails);
            Assert.That(semaphore.Message, Does.Contain("v2.10.43").And.Contain("Metz (n° 1)").And.Contain("Projet par défaut « Metz ». Templates : 9"),
                "dont la vérification du VPN, la lecture des règles du pare-feu, le test de restauration et les relances de la fiche client (application, VPN)");
            Assert.That(guacamole.Success, Is.True, guacamole.Message);
            Assert.That(guacamole.Message, Does.Contain("Connexions : 35").And.Contain("mysql"));
            Assert.That(kuma.Message, Does.Contain("Sondes : 28").And.Contain("1 en panne, 1 en maintenance"));
            Assert.That(gatus.Message, Does.Contain("4 sonde(s)").And.Contain("1 en échec"));
            Assert.That(terrakube.Message, Does.Contain("espaces de travail : 2"), terrakube.Message);
            Assert.That(missingProject is { Success: false, Message: "Le projet par défaut n° 42 n'existe pas ou n'est pas visible avec ce jeton." }, Is.True);
            Assert.That(integrations.Where(i => IntegrationValidator.IsConnector(i.Type)).All(i => i is { Configured: true, LastTestSuccess: true }), Is.True,
                "le test des réglages enregistrés devient leur dernier test");
            Assert.That(integrations.Single(i => i.Type == IntegrationType.Semaphore).HasSecret, Is.True);
        });
    }

    [Test]
    public async Task Test_WhenSemaphoreTokenIsTested_ShouldReturnTheVisibleProjectsAsData()
    {
        var withoutProject = await TestAsync(_Client, IntegrationType.Semaphore, SemaphoreSettings(token: "", project: null));
        var withProject = await TestAsync(_Client, IntegrationType.Semaphore, SemaphoreSettings(token: ""));
        var missingProject = await TestAsync(_Client, IntegrationType.Semaphore, SemaphoreSettings(token: "", project: 42));

        Assert.Multiple(() =>
        {
            Assert.That(withoutProject.Readiness?.Projects.Select(p => (p.Id, p.Name)),
                Is.EquivalentTo(new[] { (FakeSemaphoreState.MetzProject, "Metz"), (FakeSemaphoreState.InfraProject, "Infrastructure") }));
            Assert.That(withoutProject.Readiness is { ProjectId: null, Templates: 0, Checks.Count: 0 }, Is.True, "aucun projet lu");
            Assert.That(withProject.Readiness is { ProjectId: 1, Templates: 9, Environments: > 0 }, Is.True);
            Assert.That(withProject.Readiness!.Checks, Is.Not.Empty, "ce que wilco attend du projet");
            Assert.That(missingProject is { Success: false, Readiness.Projects.Count: 2 }, Is.True, "les projets visibles, pour en choisir un autre");
        });
    }

    [Test]
    public async Task SemaphoreReadiness_WhenConfigured_ShouldFindEverythingWilcoExpectsInTheFakeProject()
    {
        var readiness = await GetAsync<ConnectorReadinessDto>(_Client, "/api/connectors/semaphore/readiness");

        Assert.Multiple(() =>
        {
            Assert.That(readiness is { ProjectId: 1, Templates: 9, Projects.Count: 2 }, Is.True);
            Assert.That(readiness.Checks.Where(c => c.Kind == ReadinessKind.Template).Select(c => c.Name),
                Is.EquivalentTo(new[] { "Contrôler le tunnel VPN", "Lire les règles du pare-feu", "Essai de restauration", "Relancer les services", "Relancer le tunnel VPN" }));
            Assert.That(readiness.Checks.Where(c => c.Kind == ReadinessKind.Environment).Select(c => c.Name), Is.EqualTo(new[] { ".reference", ".regles" }));
            Assert.That(readiness.Checks.Where(c => c.Kind == ReadinessKind.Variable).Select(c => c.Name), Does.Contain("vmid_base").And.Contain("template_db"));
            Assert.That(readiness.Checks.Where(c => c.State != ReadinessState.Ok), Is.Empty, "le faux Semaphore porte tout ce qui est attendu");
        });
    }

    [Test]
    public async Task Test_WhenGuacamoleAndKumaAreTested_ShouldCountWhatTheAssistantShows()
    {
        var guacamole = await TestAsync(_Client, IntegrationType.Guacamole, GuacamoleSettings(password: ""));
        var kuma = await TestAsync(_Client, IntegrationType.UptimeKuma, KumaSettings());

        Assert.Multiple(() =>
        {
            Assert.That(guacamole.Readiness is { Connections: 35, Groups: > 0, DataSource: "mysql" }, Is.True);
            Assert.That(guacamole.Readiness!.ClientsMatched, Is.LessThanOrEqualTo(guacamole.Readiness.Clients));
            Assert.That(kuma.Readiness is { Monitors: 28 }, Is.True);
            Assert.That(kuma.Readiness!.Checks.Select(c => (c.Kind, c.State)),
                Is.EqualTo(new[] { (ReadinessKind.Tags, ReadinessState.Ok), (ReadinessKind.Certificates, ReadinessState.Ok) }), "page publiée avec étiquettes et certificats");
        });
    }

    [Test]
    public async Task Test_WhenAddressOnly_ShouldSayIfEachServiceAnswersWithoutCredentials()
    {
        var before = (await GetAsync<IReadOnlyList<IntegrationDto>>(_Client, "/api/integrations")).Single(i => i.Type == IntegrationType.Semaphore).LastTestAt;
        var semaphore = await AddressAsync(IntegrationType.Semaphore, ServicesUrl + "/semaphore");
        var guacamole = await AddressAsync(IntegrationType.Guacamole, ServicesUrl + "/guacamole");
        var kuma = await AddressAsync(IntegrationType.UptimeKuma, ServicesUrl + "/kuma");
        var wrongPath = await AddressAsync(IntegrationType.Semaphore, ServicesUrl + "/ailleurs");
        var dead = await AddressAsync(IntegrationType.Guacamole, "http://dead-guacamole.test/guacamole");
        var empty = await _Client.PostAsJsonAsync("/api/integrations/Semaphore/test",
            new IntegrationTestRequest { Settings = new IntegrationUpsertRequest(), AddressOnly = true }, ApiFactory.Json);
        var after = (await GetAsync<IReadOnlyList<IntegrationDto>>(_Client, "/api/integrations")).Single(i => i.Type == IntegrationType.Semaphore).LastTestAt;

        Assert.Multiple(() =>
        {
            Assert.That(semaphore is { Success: true, Message: "Semaphore répond à cette adresse.", Readiness: null }, Is.True, semaphore.Message);
            Assert.That(guacamole.Success, Is.True, guacamole.Message);
            Assert.That(kuma.Success, Is.True, kuma.Message);
            Assert.That(wrongPath.Success, Is.False, "l'adresse ne mène pas à Semaphore");
            Assert.That(dead is { Success: false }, Is.True);
            Assert.That(dead.Message, Does.StartWith("Guacamole injoignable"));
            Assert.That(empty.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "adresse requise");
            Assert.That(after, Is.EqualTo(before), "une adresse seule ne devient pas le dernier test");
        });
    }

    [Test]
    public async Task RegistryReadiness_WhenNoDatacenterCarriesTheClients_ShouldNameTheUnknownOnes()
    {
        var readiness = await GetAsync<RegistryReadinessDto>(_Client, "/api/connectors/clients-registry/readiness");

        Assert.Multiple(() =>
        {
            Assert.That(readiness.Names, Is.EqualTo(new[] { "Metz" }), "paramètre par défaut");
            Assert.That(readiness.Unknown, Is.EquivalentTo(readiness.Names.Except(readiness.Datacenters.Select(d => d.Name), StringComparer.OrdinalIgnoreCase)));
            Assert.That(readiness is { SemaphoreConfigured: true, SemaphoreProjectId: 1 }, Is.True);
        });
    }

    [Test]
    public async Task Test_WhenGuacamoleDataSourceIsForced_ShouldUseItOrNameTheAvailableOnes()
    {
        var unknown = await TestAsync(_Client, IntegrationType.Guacamole,
            GuacamoleSettings(password: "") with { Options = new IntegrationOptions { DataSource = "postgresql" } });
        var empty = await TestAsync(_Client, IntegrationType.Guacamole,
            GuacamoleSettings(password: "") with { Options = new IntegrationOptions { DataSource = "mysql-shared" } });

        Assert.Multiple(() =>
        {
            Assert.That(unknown is { Success: false }, Is.True, unknown.Message);
            Assert.That(unknown.Message, Is.EqualTo("Source de données Guacamole « postgresql » indisponible pour ce compte (disponibles : mysql, mysql-shared)."));
            Assert.That(empty is { Success: true }, Is.True, empty.Message);
            Assert.That(empty.Message, Does.Contain("source « mysql-shared »").And.Contain("aucune connexion visible"));
        });
    }

    [Test]
    public async Task Test_WhenCredentialsAreWrong_ShouldExplainWithoutEchoingThem()
    {
        var semaphoreResponse = await _Client.PostAsJsonAsync("/api/integrations/Semaphore/test",
            new IntegrationTestRequest { Settings = SemaphoreSettings(token: "jeton-faux-0000") }, ApiFactory.Json);
        var guacamoleResponse = await _Client.PostAsJsonAsync("/api/integrations/Guacamole/test",
            new IntegrationTestRequest { Settings = GuacamoleSettings(password: "MotDePasseFaux!") }, ApiFactory.Json);
        var kuma = await TestAsync(_Client, IntegrationType.UptimeKuma, KumaSettings(pages: "inconnue"));
        var semaphoreRaw = await semaphoreResponse.Content.ReadAsStringAsync();
        var guacamoleRaw = await guacamoleResponse.Content.ReadAsStringAsync();
        var semaphore = (await semaphoreResponse.Content.ReadFromJsonAsync<ApiResponse<IntegrationTestResult>>(ApiFactory.Json))!.Data!;
        var guacamole = (await guacamoleResponse.Content.ReadFromJsonAsync<ApiResponse<IntegrationTestResult>>(ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(semaphore is { Success: false } && semaphore.Message.Contains("refusé l'authentification (HTTP 401)", StringComparison.Ordinal), Is.True, semaphore.Message);
            Assert.That(guacamole is { Success: false } && guacamole.Message.Contains("a refusé le compte de service « wilco »", StringComparison.Ordinal), Is.True, guacamole.Message);
            Assert.That(kuma is { Success: false } && kuma.Message.Contains("« inconnue » introuvable", StringComparison.Ordinal), Is.True, kuma.Message);
            Assert.That(semaphoreRaw, Does.Not.Contain("jeton-faux-0000").And.Not.Contain(SemaphoreToken));
            Assert.That(guacamoleRaw, Does.Not.Contain("MotDePasseFaux!").And.Not.Contain(GuacamolePassword));
        });
    }

    [Test]
    public async Task Connectors_WhenNotConfiguredThenUnreachableThenDisabled_ShouldAnswerClearErrorsWithoutSecrets()
    {
        await using var factory = new ApiFactory { FakeServices = () => _Services.GetTestServer() };
        using var client = factory.CreateClient();
        var guacamole = factory.Services.GetRequiredService<IGuacamoleClient>();

        var notConfigured = await ErrorAsync(client, "/api/connectors/semaphore/projects");
        var guacamoleNotConfigured = await ErrorAsync(client, "/api/connectors/guacamole/connections");
        var kumaNotConfigured = await ErrorAsync(client, "/api/connectors/uptime-kuma/monitors");
        var link = await guacamole.ClientUrlAsync("1", CancellationToken.None);
        var configured = await factory.Services.GetRequiredService<ISemaphoreClient>().IsConfiguredAsync(CancellationToken.None);

        await SaveAsync(client, IntegrationType.Semaphore, SemaphoreSettings(url: "http://dead-semaphore.test/semaphore"));
        await SaveAsync(client, IntegrationType.Guacamole, GuacamoleSettings(url: "http://dead-guacamole.test/guacamole"));
        var unreachable = await ErrorAsync(client, "/api/connectors/semaphore/projects");
        var guacamoleUnreachable = await ErrorAsync(client, "/api/connectors/guacamole/connections");

        await SaveAsync(client, IntegrationType.Semaphore, SemaphoreSettings(url: "http://dead-semaphore.test/semaphore") with { Enabled = false });
        var disabled = await ErrorAsync(client, "/api/connectors/semaphore/projects");

        Assert.Multiple(() =>
        {
            Assert.That(notConfigured is { Status: HttpStatusCode.Conflict, Error.Code: ApiErrorCodes.ConnectorNotConfigured }, Is.True);
            Assert.That(notConfigured.Error.Message, Is.EqualTo("Semaphore n'est pas réglé : Administration › Intégrations."));
            Assert.That(guacamoleNotConfigured.Error.Code, Is.EqualTo(ApiErrorCodes.ConnectorNotConfigured));
            Assert.That(kumaNotConfigured.Error.Code, Is.EqualTo(ApiErrorCodes.ConnectorNotConfigured));
            Assert.That(link, Is.Null, "pas de lien sans réglages");
            Assert.That(configured, Is.False);
            Assert.That(unreachable is { Status: HttpStatusCode.BadGateway, Error.Code: ApiErrorCodes.ConnectorUnavailable }, Is.True);
            Assert.That(unreachable.Error.Message, Does.StartWith("Semaphore injoignable (http://dead-semaphore.test/semaphore)"));
            Assert.That(unreachable.Raw, Does.Not.Contain(SemaphoreToken), "jeton jamais renvoyé");
            Assert.That(guacamoleUnreachable.Error.Code, Is.EqualTo(ApiErrorCodes.ConnectorUnavailable));
            Assert.That(guacamoleUnreachable.Raw, Does.Not.Contain(GuacamolePassword));
            Assert.That(disabled.Error.Message, Is.EqualTo("Semaphore est désactivé : Administration › Intégrations."));
        });
    }

    [Test]
    public async Task Connectors_WhenCallerIsNotAdmin_ShouldBeForbidden()
    {
        await using var factory = new ApiFactory(roles: "Support") { FakeServices = () => _Services.GetTestServer() };
        using var client = factory.CreateClient();

        var projects = await client.GetAsync("/api/connectors/semaphore/projects");
        var connections = await client.GetAsync("/api/connectors/guacamole/connections");

        Assert.Multiple(() =>
        {
            Assert.That(projects.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(connections.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    [Test]
    public async Task Tasks_WhenFilteredByTemplate_ShouldListOnlyItsLatestTasks()
    {
        var update = await TemplateAsync("Mettre à jour l'application");

        var tasks = await GetAsync<IReadOnlyList<SemaphoreTaskDto>>(_Client, $"/api/connectors/semaphore/projects/1/tasks?templateId={update.Id}&limit=5");

        Assert.Multiple(() =>
        {
            Assert.That(tasks, Has.Count.EqualTo(5), "le nombre demandé, sur les 12 de l'historique");
            Assert.That(tasks.All(t => t.TemplateId == update.Id && t.TemplateName == "Mettre à jour l'application"), Is.True);
            Assert.That(tasks.Zip(tasks.Skip(1)).All(p => p.First.Created >= p.Second.Created), Is.True, "les plus récentes d'abord");
        });
    }

    [Test]
    public async Task FakeServices_WhenCalledDirectly_ShouldAnswerInTheFormatsOfTheRealServices()
    {
        using var http = _Services.GetTestServer().CreateClient();

        var page = await http.GetStringAsync("/guacamole/");
        using var withoutToken = await http.GetAsync("/semaphore/api/projects");
        using var unknownPage = await http.GetAsync("/kuma/api/status-page/inconnue");
        using var badLogin = await http.PostAsync("/guacamole/api/tokens",
            new FormUrlEncodedContent([KeyValuePair.Create("username", "wilco"), KeyValuePair.Create("password", "faux")]));
        var unknownPageBody = await unknownPage.Content.ReadAsStringAsync();
        var badLoginBody = await badLogin.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(page, Does.Contain("Faux Guacamole").And.Contain("#\\/client\\/"), "page ouverte par les liens « Ouvrir »");
            Assert.That(withoutToken.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(unknownPage.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(unknownPageBody, Does.Contain("\"status\":\"fail\""));
            Assert.That(badLogin.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(badLoginBody, Does.Contain("INVALID_CREDENTIALS"));
        });
    }

    [Test]
    public async Task Tasks_WhenLimitIsOutOfBounds_ShouldAnswerValidationError()
    {
        var error = await ErrorAsync(_Client, "/api/connectors/semaphore/projects/1/tasks?limit=500");
        var unknownProject = await ErrorAsync(_Client, "/api/connectors/semaphore/projects/99/templates");

        Assert.Multiple(() =>
        {
            Assert.That(error is { Status: HttpStatusCode.BadRequest, Error.Code: ApiErrorCodes.ValidationError }, Is.True);
            Assert.That(unknownProject is { Status: HttpStatusCode.NotFound }, Is.True);
            Assert.That(unknownProject.Error.Message, Is.EqualTo("Semaphore : projet n° 99 introuvable."));
        });
    }

    private async Task<SemaphoreTemplateDto> TemplateAsync(string name) =>
        (await Semaphore.GetTemplatesAsync(1, CancellationToken.None)).Single(t => t.Name == name);

    private async Task<SemaphoreEnvironmentDto> EnvironmentAsync(string name) =>
        (await Semaphore.GetEnvironmentsAsync(1, CancellationToken.None)).Single(e => e.Name == name);

    private async Task<SemaphoreTaskDto> WaitAsync(int taskId)
    {
        var deadline = DateTimeOffset.UtcNow + _TaskTimeout;
        while (true)
        {
            var task = await Semaphore.GetTaskAsync(1, taskId, CancellationToken.None);
            if (task.IsFinished || DateTimeOffset.UtcNow > deadline)
                return task;
            await Task.Delay(50);
        }
    }

    private static async Task SaveAsync(HttpClient client, IntegrationType type, IntegrationUpsertRequest request)
    {
        var response = await client.PutAsJsonAsync($"/api/integrations/{type}", request, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<IntegrationDto>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, body?.Error?.Message);
    }

    private static async Task<IntegrationTestResult> TestAsync(HttpClient client, IntegrationType type, IntegrationUpsertRequest settings)
    {
        var response = await client.PostAsJsonAsync($"/api/integrations/{type}/test", new IntegrationTestRequest { Settings = settings }, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<IntegrationTestResult>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, body?.Error?.Message);
        return body!.Data!;
    }

    private async Task<IntegrationTestResult> AddressAsync(IntegrationType type, string url)
    {
        var response = await _Client.PostAsJsonAsync($"/api/integrations/{type}/test",
            new IntegrationTestRequest { Settings = new IntegrationUpsertRequest { Url = url }, AddressOnly = true }, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<IntegrationTestResult>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, body?.Error?.Message);
        return body!.Data!;
    }

    private static async Task<(HttpStatusCode Status, ErrorDetail Error, string Raw)> ErrorAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        var raw = await response.Content.ReadAsStringAsync();
        var body = System.Text.Json.JsonSerializer.Deserialize<ApiResponse<object>>(raw, ApiFactory.Json);
        Assert.That(body?.Success, Is.False, raw);
        return (response.StatusCode, body!.Error!, raw);
    }

    private static Task<T> GetAsync<T>(HttpClient client, string url) => client.GetDataAsync<T>(url);
}
