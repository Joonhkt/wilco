using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Wilco.Api.Services;
using Wilco.FakePve;
using LaboCatalog = Entities.Settings.LaboSettings;
using Wilco.Demo;

namespace Wilco.Api.Tests.Integration;

/// <summary>Demo Lab: a living fleet from the first startup, recreated at each startup if it has disappeared from the fake Proxmox.</summary>
[TestFixture]
// One factory per test: the tests of the class also run in parallel with each other (four at most in total, see TestRun).
[Parallelizable(ParallelScope.All)]
public sealed class LaboDemoSeederTests
{
    private static readonly Dictionary<string, string> _Demo = new()
    {
        ["Wilco:DemoDatacenters:0:Name"] = "Démo Lyon",
        ["Wilco:DemoDatacenters:0:ApiUrl"] = "http://fake-pve.test:8006",
        ["Wilco:DemoDatacenters:0:TokenId"] = ApiFactory.FakeToken,
        ["Wilco:DemoDatacenters:0:TokenSecret"] = ApiFactory.FakeSecret,
        ["Wilco:DemoDatacenters:0:Protection"] = "Test"
    };

    /// <summary>Short tasks on the fake Proxmox: the fleet is prepared by chaining dozens of tasks, without observing anything meanwhile.</summary>
    private static FakePveOptions FastTasks(FakePveOptions options) => options with { TaskDuration = TimeSpan.FromMilliseconds(50) };

    /// <summary>Waits for the demo fleet to be ready (prepared in the background: the fake Proxmox starts in parallel).</summary>
    private static async Task<IReadOnlyList<LaboEnvironmentDto>> FleetAsync(HttpClient client, Func<IReadOnlyList<LaboEnvironmentDto>, bool>? done = null)
    {
        IReadOnlyList<LaboEnvironmentDto> environments = [];
        var deadline = DateTime.UtcNow.AddSeconds(240);
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(1000);
            environments = (await client.GetFromJsonAsync<ApiResponse<IReadOnlyList<LaboEnvironmentDto>>>("/api/labo/admin/environments", ApiFactory.Json))?.Data ?? [];
            var pending = (await client.GetFromJsonAsync<ApiResponse<IReadOnlyList<LaboExtensionRequestDto>>>("/api/labo/admin/extension-requests?pending=true",
                ApiFactory.Json))?.Data ?? [];
            if (environments.Count == LaboDemoPlan.Environments.Count && pending.Count == 2 && Seeded(environments) && (done?.Invoke(environments) ?? true))
                break;
        }

        return environments;
    }

    /// <summary>Each environment of the plan has received its story: state, expiry, VMs on or off, no operation running.</summary>
    private static bool Seeded(IReadOnlyList<LaboEnvironmentDto> fleet)
    {
        var now = DateTimeOffset.UtcNow;
        return LaboDemoPlan.Environments.All(spec => fleet.Any(e => e.Name == spec.Name && e.JobId is null
                                                                    && e.State == (spec.DaysLeft < 0 ? LaboState.Expired : LaboState.Ready)
                                                                    && (spec.DaysLeft < 0 || LaboRules.DaysLeft(now, e.ExpiresAt) == spec.DaysLeft)
                                                                    && e.Vms.All(v => v.Status == "running" == spec.Running)));
    }

    private static async Task<IReadOnlyList<LaboExtensionRequestDto>> RequestsAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<ApiResponse<IReadOnlyList<LaboExtensionRequestDto>>>("/api/labo/admin/extension-requests?pending=false", ApiFactory.Json))!
        .Data!;

    private static async Task<LaboSettingsDto> SettingsAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<ApiResponse<LaboSettingsDto>>("/api/labo/admin/settings", ApiFactory.Json))!.Data!;

    [Test]
    public async Task Startup_WhenDemoDatacentersConfigured_ShouldSeedALivelyFleetWithRequestsAndTemplateAccess()
    {
        await using var factory = new ApiFactory(settings: _Demo);
        await factory.InitializeFakePveAsync(FastTasks);
        using var client = factory.CreateClient();

        var fleet = await FleetAsync(client);

        var requests = await RequestsAsync(client);
        var mine = (await client.GetFromJsonAsync<ApiResponse<AccueilLaboDto>>("/api/labo/accueil", ApiFactory.Json))!.Data!;
        var settings = await SettingsAsync(client);
        var access = (await client.GetFromJsonAsync<ApiResponse<LaboTemplateAccessPageDto>>("/api/labo/admin/template-access", ApiFactory.Json))!.Data!;
        var stabilization = factory.Services.GetRequiredService<ISettingsService>().GetInteger(LaboCatalog.StabilizationSeconds);
        var jobs = (await client.GetFromJsonAsync<ApiResponse<IReadOnlyList<JobDto>>>("/api/jobs", ApiFactory.Json))!.Data!;
        var now = DateTimeOffset.UtcNow;
        Assert.Multiple(() =>
        {
            Assert.That(fleet.Select(e => e.Name), Is.EquivalentTo(LaboDemoPlan.Environments.Select(e => e.Name)), "le parc entier");
            Assert.That(jobs.Where(j => j.Tool == LaboService.ToolId && j.Title.EndsWith(" recette-2-3", StringComparison.Ordinal)).Select(j => j.RequestedBy),
                Is.Not.Empty.And.All.EqualTo("démo"), "jobs semés par la démo, pas par la personne qui présente (« Mes actions »)");
            Assert.That(fleet.Where(e => e.State == LaboState.Expired).Select(e => e.Name), Is.EqualTo(new[] { "debug-export-pdf" }), "un seul expiré");
            Assert.That(fleet.SelectMany(e => e.Vms).Select(v => v.Status), Is.All.Not.EqualTo(LaboService.AbsentVm), "toutes les VM existent");
            Assert.That(fleet.Where(e => e.Name is "support-citadelle" or "debug-export-pdf").SelectMany(e => e.Vms).Select(v => v.Status),
                Is.All.Not.EqualTo("running"), "éteints");
            Assert.That(fleet.Single(e => e.Name == "compil").Extensions, Is.EqualTo(2), "prolongations en libre-service épuisées");
            Assert.That(requests.Where(r => r.State == LaboExtensionState.Pending).Select(r => r.EnvironmentName),
                Is.EquivalentTo(new[] { "compil", "demo-sso-delta" }), "deux demandes en attente, de deux personnes");
            Assert.That(requests.Where(r => r.State != LaboExtensionState.Pending).Select(r => (r.EnvironmentName, r.State, r.EnvironmentExists)),
                Is.EquivalentTo(new[] { ("debug-export-pdf", LaboExtensionState.Refused, true), ("recette-boreal", LaboExtensionState.Granted, false) }));
            Assert.That(mine.Environments.Select(e => (e.Name, LaboRules.DaysLeft(now, e.ExpiresAt))),
                Is.EquivalentTo(new[] { ("recette-2-3", 3), ("test-api", 6) }), "Mes environnements de la personne qui présente");
            Assert.That(mine.Environments.Single(e => e.Name == "test-api") is { MemoryMb: 4096, Vms: [{ SshUser: "debian" }] }, Is.True,
                "VM Linux seule, taille M, rejointe en SSH");
            Assert.That(mine.Sizes.Select(z => (z.Label, z.Cores, z.MemoryMb)), Is.EqualTo(new[] { ("S", 2, 2048L), ("M", 2, 4096L), ("L", 4, 8192L) }));
            Assert.That(mine.Environments.Single(e => e.Name == "recette-2-3").PersonalSnapshots.Select(s => s.Name),
                Is.EquivalentTo(new[] { "apres-install-2-3", "avant-migration" }));
            Assert.That(stabilization, Is.EqualTo(5), "stabilisation de démo : quelques secondes");
            Assert.That(settings is { ClusterRamMaxPercent: 85, NodeRamMaxPercent: 90, LaboRamMaxGb: 96, LifetimeDays: 30, MaxExtensions: 2 }, Is.True);
            Assert.That(settings.VlanPerEnvironment, Is.False, "option documentée, désactivée");
            Assert.That(settings is { GuacamoleEnabled: false, GuacamoleGroup: null }, Is.True, "pas de valeurs de démo pour Guacamole : RDP navigateur coupé");
            Assert.That(access.Lines.Where(l => l.PrincipalType == LaboPrincipalType.Everyone).Select(l => l.TemplateVmId),
                Is.EquivalentTo(new[] { 9002, 9003, LaboDemoPlan.DebianTemplate }));
            Assert.That(access.Lines.Where(l => l.PrincipalType != LaboPrincipalType.Everyone).Select(l => (l.TemplateVmId, l.Label)),
                Is.EquivalentTo(new[] { (9001, "Équipe dev"), (9004, "Équipe dev"), (9005, "Support"), (9004, "Sophie Laurent") }));
        });
    }

    [Test]
    public async Task Startup_WhenTheFakeProxmoxLostAnEnvironment_ShouldRebuildItAndKeepItsRequestsCoherent()
    {
        // Without stabilization (checked by the first startup test): only the rebuild matters here.
        await using var factory = new ApiFactory(settings: _Demo) { SavedSettings = new Dictionary<string, string> { [LaboCatalog.StabilizationSeconds.Key] = "0" } };
        await factory.InitializeFakePveAsync(FastTasks);
        using var client = factory.CreateClient();
        var before = await FleetAsync(client);
        var compil = before.Single(e => e.Name == "compil");

        // Restart of the fake Proxmox (in-memory state): the build VMs disappear; then a new startup of the application.
        foreach (var vm in compil.Vms)
            factory.FakePveState.Forget(vm.VmId);
        factory.Services.GetRequiredService<IInventoryService>().Invalidate((await SettingsAsync(client)).DatacenterId!);
        await factory.Services.GetServices<IHostedService>().OfType<DemoSeeder>().Single().StartAsync(CancellationToken.None);
        var after = await FleetAsync(client, fleet => fleet.FirstOrDefault(e => e.Name == "compil")?.Id is { } id && id != compil.Id);

        var requests = await RequestsAsync(client);
        var rebuilt = after.Single(e => e.Name == "compil");
        Assert.Multiple(() =>
        {
            Assert.That(rebuilt.Id, Is.Not.EqualTo(compil.Id), "recréé");
            Assert.That(rebuilt.Vms.Select(v => v.Status), Is.All.EqualTo("running"));
            Assert.That(requests.Where(r => r.EnvironmentName == "compil").Select(r => (r.EnvironmentId, r.State)),
                Is.EqualTo(new[] { (rebuilt.Id, LaboExtensionState.Pending) }), "une seule demande, sur l'environnement recréé");
            Assert.That(after.Where(e => e.Name != "compil").Select(e => e.Id), Is.EquivalentTo(before.Where(e => e.Name != "compil").Select(e => e.Id)),
                "les autres restent");
            Assert.That(requests.Count(r => r.EnvironmentName == "recette-boreal"), Is.EqualTo(1), "historique ajouté une fois");
        });
    }

    [Test]
    public async Task Startup_WhenDemoGuacamoleIsSet_ShouldTurnOnTheBrowserRdpOnTheLaboGroupOfTheFakeGuacamole()
    {
        await using var services = FakeServicesApp.Build(new FakeServicesOptions { SmtpPort = -1 }, configure: builder => builder.WebHost.UseTestServer());
        await services.StartAsync();
        var fake = services.Services.GetRequiredService<FakeGuacamoleState>();
        var demo = new FakeServicesOptions();
        await using var factory = new ApiFactory(settings: new Dictionary<string, string>(_Demo)
        {
            ["Integrations:Demo:GuacamoleUrl"] = "http://fake-services.test/guacamole",
            ["Integrations:Demo:GuacamolePublicUrl"] = "http://localhost:8090/guacamole",
            ["Integrations:Demo:GuacamoleUser"] = demo.GuacamoleUser,
            ["Integrations:Demo:GuacamolePassword"] = demo.GuacamolePassword
        }) { FakeServices = () => services.GetTestServer() };
        await factory.InitializeFakePveAsync(FastTasks);
        using var client = factory.CreateClient();

        // Set in the background, after the demo Lab: we wait for the option.
        LaboSettingsDto settings = new();
        var deadline = DateTime.UtcNow.AddSeconds(90);
        while (!settings.GuacamoleEnabled && DateTime.UtcNow < deadline)
        {
            await Task.Delay(500);
            settings = (await client.GetFromJsonAsync<ApiResponse<LaboSettingsDto>>("/api/labo/admin/settings", ApiFactory.Json))?.Data ?? settings;
        }

        Assert.Multiple(() =>
        {
            Assert.That(settings.GuacamoleEnabled, Is.True, "RDP dans le navigateur activé pour la démo");
            Assert.That(settings.GuacamoleGroup, Is.EqualTo(fake.LaboGroupId), "groupe « Labo » du faux Guacamole");
        });
    }
}
