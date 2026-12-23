using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Tests.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Health of the demo (fake Proxmox and fake PBS set as in docker-compose.yml (demo profile), SSH key created as at first startup):
///     an almost compliant infrastructure, a few chosen warnings and at most one critical item.
/// </summary>
[TestFixture]
public sealed class DemoHealthIntegrationTests
{
    private static readonly Dictionary<string, string> _Urls = new(StringComparer.Ordinal)
    {
        [DemoCompose.Paris] = "DEMO_DC1_URL", [DemoCompose.Lyon] = "DEMO_DC2_URL", [DemoCompose.Metz] = "DEMO_DC3_URL"
    };

    /// <summary>Health items of the datacenter of this fake cluster and of the PBS, as the demo shows them.</summary>
    private static async Task<(HealthSectionDto Datacenter, HealthSectionDto Pbs)> CheckAsync(string service)
    {
        await using var factory = new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await factory.InitializeFakePveAsync(
            o => DemoCompose.Options(service) with { TokenId = o.TokenId, TokenSecret = o.TokenSecret, TaskDuration = o.TaskDuration },
            o => DemoCompose.Options(DemoCompose.Pbs) with { TokenId = o.TokenId, TokenSecret = o.TokenSecret, TaskDuration = o.TaskDuration });
        using var client = factory.CreateClient();
        var production = service == DemoCompose.Lyon ? DatacenterProtection.Test : DatacenterProtection.Production;
        var dc = await PostAsync<DatacenterDto>(client, "/api/datacenters",
            ApiFactory.FakeDatacenter(service, production) with { ApiUrl = DemoCompose.DotEnv[_Urls[service]] });
        await PostAsync<DatacenterDto>(client, "/api/pbs", ApiFactory.FakePbsServer() with { ApiUrl = DemoCompose.DotEnv["DEMO_PBS_URL"] });
        using (var key = await client.PostAsync("/api/node-ssh/key", null))
            Assert.That(key.IsSuccessStatusCode, Is.True, await key.Content.ReadAsStringAsync());
        // Installation set like the SSH key: vault recovery code created (otherwise one more warning in each block).
        await factory.Services.GetRequiredService<Wilco.Api.Data.ICoffreSecours>()
            .CreerAsync(new Wilco.Api.Auth.AppUser("demo", "demo@example.com", [global::Entities.Constants.UserRoles.DevOps], null, null), CancellationToken.None);

        var report = await PostAsync<HealthReportDto>(client, "/api/health/refresh", null);
        foreach (var finding in report.Findings)
            await TestContext.Out.WriteLineAsync($"{service} · {finding.Severity} · {finding.Category} · {finding.Title}");
        return (report.Sections.Single(s => s.Id == dc.Id), report.Sections.Single(s => s.Kind == HealthSectionKind.Pbs));
    }

    [Test]
    public async Task Refresh_WhenTheDemoRuns_ShouldShowAMostlyCompliantInfrastructure()
    {
        var paris = await CheckAsync(DemoCompose.Paris);
        var lyon = await CheckAsync(DemoCompose.Lyon);
        var metz = await CheckAsync(DemoCompose.Metz);
        HealthSectionDto[] sections = [paris.Datacenter, lyon.Datacenter, metz.Datacenter, paris.Pbs];

        Assert.Multiple(() =>
        {
            Assert.That(sections.Select(s => s.Error), Has.All.Null);
            Assert.That(sections.Sum(s => s.Critical), Is.LessThanOrEqualTo(1), "au plus un point critique");
            // 9 before host health, which adds three chosen ones: the drifted clock in Paris, root@pam without 2FA in Lyon, the
            // Metz hosts lagging behind the already updated one (to reboot).
            // The stopped chrony of the second node and the pending updates of the demo are added.
            // "Prod without isolation" (the demo connector runs in the core's stack) is added.
            Assert.That(sections.Sum(s => s.Warnings), Is.InRange(3, 18), "quelques avertissements choisis (dont le verrou resté de Paris)");
            Assert.That(lyon.Datacenter.Findings.Select(f => f.Check), Does.Contain("node-ram-assigned"),
                "Lyon montre la RAM attribuée d'un nœud (VM en marche au-delà de sa RAM)");
            Assert.That(sections.Select(s => s.Warnings), Has.All.LessThanOrEqualTo(7),
                "aucun bloc chargé d'alertes (Paris : 7 avec « Prod sans isolement »,  son verrou resté, son horloge décalée, chrony arrêté et des mises à jour en attente)");
        });
    }

    /// <summary>"Set up" window: each item as the API returns it (real identifier) has something to show, never an empty window.</summary>
    [Test]
    public async Task Refresh_WhenTheDemoRuns_ShouldGiveEveryFindingSomethingToShowInTheStepsDialog()
    {
        var all = new[] { await CheckAsync(DemoCompose.Paris), await CheckAsync(DemoCompose.Lyon), await CheckAsync(DemoCompose.Metz) }
            .SelectMany(c => c.Datacenter.Findings.Concat(c.Pbs.Findings)).ToList();
        Assert.That(all, Is.Not.Empty);
        foreach (var finding in all)
            Assert.That(HealthSolutionRules.ExplanationOrDetail(finding.Check, finding.Detail), Is.Not.Empty.And.None.Matches<string>(string.IsNullOrWhiteSpace), $"{finding.Check} : {finding.Title}");
    }

    private static async Task<T> PostAsync<T>(HttpClient client, string url, object? body)
    {
        using var response = body is null ? await client.PostAsync(url, null) : await client.PostAsJsonAsync(url, body, ApiFactory.Json);
        var result = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(result?.Success, Is.True, $"{url} : {result?.Error?.Message}");
        return result!.Data!;
    }
}
