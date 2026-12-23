using System.Globalization;
using System.Net.Http.Json;
using Entities.Models;
using Microsoft.AspNetCore.TestHost;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

[TestFixture]
public sealed class DemoSeederTests
{
    [Test]
    public async Task Startup_WhenDemoDatacentersConfiguredAndDatabaseEmpty_ShouldRegisterThem()
    {
        await using var factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Wilco:DemoDatacenters:0:Name"] = "Démo Paris",
            ["Wilco:DemoDatacenters:0:ApiUrl"] = "http://fake-pve.test:8006",
            ["Wilco:DemoDatacenters:0:TokenId"] = ApiFactory.FakeToken,
            ["Wilco:DemoDatacenters:0:TokenSecret"] = ApiFactory.FakeSecret,
            ["Wilco:DemoDatacenters:0:Protection"] = "Production",
            ["Wilco:DemoDatacenters:1:Name"] = ""
        });
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();

        var list = await client.GetFromJsonAsync<ApiResponse<IReadOnlyList<DatacenterDto>>>("/api/datacenters", ApiFactory.Json);
        var dashboard = await client.GetFromJsonAsync<ApiResponse<DashboardDto>>("/api/dashboard", ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(list!.Data!.Select(d => d.Name), Is.EqualTo(new[] { "Démo Paris" }), "une entrée sans nom est ignorée");
            Assert.That(list.Data![0].Protection, Is.EqualTo(DatacenterProtection.Production));
            Assert.That(dashboard!.Data!.Datacenters.Single().Reachable, Is.True);
        });

        var people = await client.GetFromJsonAsync<ApiResponse<IReadOnlyList<UserDto>>>("/api/rights/users", ApiFactory.Json);
        Assert.That(people!.Data!.Select(u => u.Login), Does.Contain("sophie.laurent"), "personnes fictives de la démo");
    }

    [Test]
    public async Task Startup_WhenMetzDemoDatacenterIsConfigured_ShouldImportItsClientsAndGiveDemoRightsByClient()
    {
        await using var factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Wilco:DemoDatacenters:0:Name"] = "Paris DC1",
            ["Wilco:DemoDatacenters:0:ApiUrl"] = "http://fake-pve-paris.test:8006",
            ["Wilco:DemoDatacenters:0:TokenId"] = ApiFactory.FakeToken,
            ["Wilco:DemoDatacenters:0:TokenSecret"] = ApiFactory.FakeSecret,
            ["Wilco:DemoDatacenters:1:Name"] = "",
            ["Wilco:DemoDatacenters:2:Name"] = "Metz",
            ["Wilco:DemoDatacenters:2:ApiUrl"] = "http://fake-pve-metz.test:8006",
            ["Wilco:DemoDatacenters:2:TokenId"] = ApiFactory.FakeToken,
            ["Wilco:DemoDatacenters:2:TokenSecret"] = ApiFactory.FakeSecret,
            ["Wilco:DemoDatacenters:2:Protection"] = "Production"
        });
        // Every URL leads to the same fake Proxmox: that of the clients (seed 3).
        await factory.InitializeFakeMetzAsync();
        using var client = factory.CreateClient();

        IReadOnlyList<ClientDto> registry = [];
        for (var attempt = 0; attempt < 150 && registry.Count < 15; attempt++)
        {
            await Task.Delay(200);
            registry = (await client.GetFromJsonAsync<ApiResponse<IReadOnlyList<ClientDto>>>("/api/clients-registry", ApiFactory.Json))!.Data!;
        }

        IReadOnlyList<AssignmentDto> assignments = [];
        for (var attempt = 0; attempt < 50 && assignments.Count(a => a.ScopeType == ScopeType.Client) < 4; attempt++)
        {
            await Task.Delay(100);
            assignments = (await client.GetFromJsonAsync<ApiResponse<IReadOnlyList<AssignmentDto>>>("/api/rights/assignments", ApiFactory.Json))!.Data!;
        }

        var people = (await client.GetFromJsonAsync<ApiResponse<IReadOnlyList<UserDto>>>("/api/rights/users", ApiFactory.Json))!.Data!;
        var groups = (await client.GetFromJsonAsync<ApiResponse<IReadOnlyList<GroupDto>>>("/api/rights/groups", ApiFactory.Json))!.Data!;
        var sophie = people.Single(u => u.Login == "sophie.laurent").Id;
        var support = groups.Single(g => g.Name == "Support").Id;

        Assert.Multiple(() =>
        {
            Assert.That(registry.Select(c => c.Code), Is.EquivalentTo(new[]
            {
                "acme", "boreal", "citadel", "delta", "eole", "fjord", "granit", "horizon", "iris", "ondine", "sirocco", "mistral", "kappa", "lumiere", "nova"
            }), "pools de Metz importés, sauf deux laissés à l'import ; deux déploiements et un client détruit");
            Assert.That(registry.All(c => c.DatacenterName == "Metz"), Is.True);
            Assert.That(registry.Single(c => c.Code == "mistral") is { Active: false, IsDestroyed: false }, Is.True, "client désactivé");
            Assert.That(registry.Single(c => c.Code == "nova") is { Active: false, IsDestroyed: true }, Is.True, "client détruit");
            Assert.That(registry.Where(c => c.Code is "kappa" or "lumiere").All(c => !c.Active && c.SemaphoreEnvironmentId is null), Is.True,
                "déploiements inachevés, inactifs (sans Semaphore : sans environnement)");
            Assert.That(assignments.Where(a => a.PrincipalId == sophie && a.ScopeType == ScopeType.Client).Select(a => a.ScopeId),
                Is.EquivalentTo(new[] { "acme", "boreal" }), "Sophie : consultante sur deux clients");
            Assert.That(assignments.Where(a => a.PrincipalId == support && a.ScopeType == ScopeType.Client).Select(a => a.ScopeLabel),
                Is.EquivalentTo(new[] { "Citadelle Assurances", "Delta Santé" }), "Support (Karim) : deux clients");
            Assert.That(assignments.Any(a => a.PrincipalId == support && a.ScopeType == ScopeType.All), Is.False, "plus de support sur tous les clients");
        });
    }

    [Test]
    public async Task Startup_WhenDemoSemaphoreIsConfigured_ShouldFillTheCatalogFromItsTemplatesOnce()
    {
        await using var services = FakeServicesApp.Build(new FakeServicesOptions { SmtpPort = -1 }, configure: builder => builder.WebHost.UseTestServer());
        await services.StartAsync();
        await using var factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Wilco:DemoDatacenters:0:Name"] = "",
            ["Wilco:DemoDatacenters:1:Name"] = "",
            ["Wilco:DemoDatacenters:2:Name"] = "Metz",
            ["Wilco:DemoDatacenters:2:ApiUrl"] = "http://fake-pve-metz.test:8006",
            ["Wilco:DemoDatacenters:2:TokenId"] = ApiFactory.FakeToken,
            ["Wilco:DemoDatacenters:2:TokenSecret"] = ApiFactory.FakeSecret,
            ["Integrations:Demo:SemaphoreUrl"] = "http://fake-services.test/semaphore",
            ["Integrations:Demo:SemaphoreToken"] = new FakeServicesOptions().SemaphoreToken,
            ["Integrations:Demo:SemaphoreProjectId"] = "1"
        }) { FakeServices = () => services.GetTestServer() };
        await factory.InitializeFakeMetzAsync();
        using var client = factory.CreateClient();

        IReadOnlyList<ClientOperationDto> catalog = [];
        for (var attempt = 0; attempt < 600 && catalog.Count < 4; attempt++)
        {
            await Task.Delay(200);
            catalog = (await client.GetFromJsonAsync<ApiResponse<IReadOnlyList<ClientOperationDto>>>("/api/clients-catalog", ApiFactory.Json))!.Data!;
        }

        Assert.Multiple(() =>
        {
            Assert.That(catalog.Select(o => o.TemplateName), Is.EquivalentTo(new[]
            {
                "Déployer un client", "Détruire un environnement", "Mettre à jour l'application", "Redémarrer le service de l'application"
            }), "un template par opération, projet des clients seulement");
            Assert.That(catalog.All(o => o is { Active: true, CreatedBy: "system" }), Is.True);
            Assert.That(catalog.Count(o => o.Category == ClientOperationCategory.Maintenance), Is.EqualTo(1), "la relance du service, en maintenance");
        });

        // Matching with the fake Semaphore: the state of deployments comes from their task, the contact from the environment.
        IReadOnlyList<ClientDto> registry = [];
        // Up to 5 min: under the load of the full suite, the seeder's retries (every 3 s) follow each other slowly. Nova awaited
        // too: the register reads the pages then the deployment tasks in two queries, a read straddling the matching already sees
        // Lumière as in progress but Nova not yet returned to its author.
        for (var attempt = 0; attempt < 1500 && (registry.SingleOrDefault(c => c.Code == "lumiere")?.DeployState != ClientDeployState.Running
                                               || registry.SingleOrDefault(c => c.Code == "acme")?.Contact is null
                                               || registry.SingleOrDefault(c => c.Code == "nova")?.DestroyedBy is null or "system"); attempt++)
        {
            await Task.Delay(200);
            registry = (await client.GetFromJsonAsync<ApiResponse<IReadOnlyList<ClientDto>>>("/api/clients-registry", ApiFactory.Json))!.Data!;
        }

        var runs = (await client.GetFromJsonAsync<ApiResponse<ClientOperationsDto>>("/api/clients/acme/operations", ApiFactory.Json))!.Data!.Runs;
        Assert.Multiple(() =>
        {
            Assert.That(registry.Single(c => c.Code == "kappa").DeployState, Is.EqualTo(ClientDeployState.Failed), "déploiement en échec");
            Assert.That(registry.Single(c => c.Code == "lumiere").DeployState, Is.EqualTo(ClientDeployState.Running), "déploiement en cours");
            var acme = registry.Single(c => c.Code == "acme");
            Assert.That(acme.Contact, Is.Not.Null.And.Contain("Nathalie Roux"),
                $"contact repris de Semaphore (environnement de la fiche : {acme.SemaphoreEnvironmentId?.ToString(CultureInfo.InvariantCulture) ?? "aucun"})");
            Assert.That(registry.Single(c => c.Code == "iris").Contact, Is.Null, "fiche à compléter");
            Assert.That(registry.Single(c => c.Code == "nova").DestroyedBy, Is.EqualTo("marc.dupuis@example.com"), "détruit par l'opérateur client");
            Assert.That(runs.Select(r => r.User).Distinct(), Is.SupersetOf(new[] { "Marc Dupuis", "Karim Benali" }), "lancées par des personnes fictives");
        });
    }

    [Test]
    public async Task Startup_WhenDemoEntriesAreEmpty_ShouldSeedNeitherDatacentersNorPeople()
    {
        // Like the production compose: empty DEMO_* variables give entries without name or URL.
        await using var factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Wilco:DemoDatacenters:0:Name"] = "",
            ["Wilco:DemoDatacenters:0:ApiUrl"] = "",
            ["Wilco:DemoDatacenters:1:Name"] = ""
        });
        using var client = factory.CreateClient();

        var list = await client.GetFromJsonAsync<ApiResponse<IReadOnlyList<DatacenterDto>>>("/api/datacenters", ApiFactory.Json);
        var people = await client.GetFromJsonAsync<ApiResponse<IReadOnlyList<UserDto>>>("/api/rights/users", ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(list!.Data, Is.Empty);
            Assert.That(people!.Data, Is.Empty);
        });
    }

    [Test]
    public void DemoUptime_WhenTheDayIsPast_ShouldBeFullWithAFewRealisticDips()
    {
        var days = Enumerable.Range(1, 29).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(global::Wilco.Demo.DemoSeeder.DemoUptime("citadel", "citadel · app", 1), Is.EqualTo(0.968), "Citadelle dégradé depuis hier");
            Assert.That(global::Wilco.Demo.DemoSeeder.DemoUptime("delta", "delta · MariaDB", 8), Is.EqualTo(0.992));
            Assert.That(days.Select(d => global::Wilco.Demo.DemoSeeder.DemoUptime("granit", "granit · app", d)), Is.All.InRange(0.999, 1),
                "un client sans histoire");
        });
    }

    [TestCase(ClientOperationCategory.Maintenance, "karim.benali")]
    [TestCase(ClientOperationCategory.Update, "marc.dupuis")]
    [TestCase(ClientOperationCategory.Destroy, "marc.dupuis")]
    public void DemoLauncher_WhenTheTaskVaries_ShouldNameAFictitiousPerson(ClientOperationCategory category, string expected) =>
        Assert.That(global::Wilco.Demo.DemoSeeder.DemoLauncher(category), Is.EqualTo(expected));

    [Test]
    public void ObsoleteClientGrants_WhenDemoPredatesTheRegistry_ShouldDropAllAndUnknownClients()
    {
        AssignmentDto[] assignments =
        [
            new() { Id = 1, PrincipalId = "g", Profile = "SupportClient", ScopeType = ScopeType.All },
            new() { Id = 2, PrincipalId = "g", Profile = "SupportClient", ScopeType = ScopeType.Labo },
            new() { Id = 3, PrincipalId = "s", Profile = "SupportClient", ScopeType = ScopeType.Client, ScopeId = "tlf" },
            new() { Id = 4, PrincipalId = "s", Profile = "SupportClient", ScopeType = ScopeType.Client, ScopeId = "acme" }
        ];

        var obsolete = global::Wilco.Demo.DemoSeeder.ObsoleteClientGrants(assignments, new HashSet<string> { "acme", "boreal" });

        Assert.That(obsolete.Select(a => a.Id), Is.EqualTo(new long[] { 1, 3 }),
            "support sur « Tout » (Karim verrait tous les clients) et client fictif absent du registre ; le labo et les vrais clients restent");
    }
}
