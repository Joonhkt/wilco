using System.Net.Http.Json;
using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Health, "Switch to the no-subscription repository" through the API on the fake Proxmox: enterprise repository without subscription,
///     target decided node by node, refused without arming in Production, then "repos" set through the SSH key once armed.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class RepositoriesFixIntegrationTests
{
    [Test]
    public async Task RepositoriesFix_WhenEnterpriseWithoutSubscription_ShouldRefuseUnarmedThenSwitchArmed()
    {
        await using var factory = new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await factory.InitializeFakePveAsync(o => o with { NoSubscription = true });
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Production);
        Assert.That((await client.PostAsync("/api/node-ssh/key", null)).IsSuccessStatusCode, Is.True);
        Assert.That((await client.PostAsync($"/api/node-ssh/test/{dc.Id}/pve-node-01", null)).IsSuccessStatusCode, Is.True);
        Assert.That((await client.PostAsync("/api/health/refresh", null)).IsSuccessStatusCode, Is.True);
        var url = $"/api/health/fix/host-repo-enterprise/pve-node-01?target={dc.Id}";
        var fix = (await client.GetFromJsonAsync<ApiResponse<HealthFixDto>>(url, ApiFactory.Json))!.Data!;
        var row = fix.Repos.First(r => r.Node == "pve-node-01");
        foreach (var other in fix.Repos.Where(r => r.Node != "pve-node-01"))
            await client.PostAsync($"/api/node-ssh/test/{dc.Id}/{other.Node}", null);

        var locked = await client.PostAsJsonAsync(url, new { fix.Shown }, ApiFactory.Json);
        await client.ArmAsync(dc.Id);
        var done = await client.PostAsJsonAsync(url, new { fix.Shown }, ApiFactory.Json);
        var body = await done.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        var finished = body?.Data?.Job is { } job ? await WaitAsync(client, job.Id) : null;
        // Repository set: the dot clears (404) or the window reads "no-subscription" again on this node.
        using var afterResponse = await client.GetAsync(url);
        var after = afterResponse.IsSuccessStatusCode ? (await afterResponse.Content.ReadFromJsonAsync<ApiResponse<HealthFixDto>>(ApiFactory.Json))?.Data : null;

        Assert.Multiple(() =>
        {
            Assert.That(fix.Existing, Is.False, "le geste part de la fenêtre Régler, plus de la page Nouvel hôte");
            Assert.That(row.Subscription, Is.False);
            Assert.That(row.Target, Is.EqualTo("no-subscription"), "cible de CE nœud, d'après son abonnement");
            Assert.That(row.Changes, Does.Contain("- enterprise").And.Contain("+ no-subscription"));
            Assert.That(locked.IsSuccessStatusCode, Is.False, "non armé en Production : veto");
            Assert.That(body?.Success, Is.True, body?.Error?.Message);
            Assert.That(finished, Is.Not.Null.And.Property(nameof(JobDto.IsFinished)).True);
            Assert.That(finished?.Failed, Is.Zero, string.Join(" | ", finished?.Steps.Select(s => s.Message) ?? []));
            Assert.That(after?.Repos.FirstOrDefault(r => r.Node == "pve-node-01")?.Current ?? "no-subscription", Is.EqualTo("no-subscription"), "dépôt posé par la clé");
            Assert.That(afterResponse.IsSuccessStatusCode || afterResponse.StatusCode == System.Net.HttpStatusCode.NotFound, Is.True, "point levé ou relu");
        });
    }

    /// <summary>"apt update" ended with warnings: the packages were read, the repositories stay; stopped by hand, they go back as before.</summary>
    [TestCase("WARNINGS: 1", "no-subscription", ExpectedResult = true)]
    [TestCase("interrupted by signal", "enterprise", ExpectedResult = false)]
    public async Task<bool> RepositoriesFix_WhenAptUpdateDoesNotEndWithOk_ShouldOnlyGoBackIfItDidNotFinish(string exit, string repository)
    {
        await using var factory = new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await factory.InitializeFakePveAsync(o => o with { NoSubscription = true });
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        Assert.That((await client.PostAsync("/api/node-ssh/key", null)).IsSuccessStatusCode, Is.True);
        Assert.That((await client.PostAsync($"/api/node-ssh/test/{dc.Id}/pve-node-01", null)).IsSuccessStatusCode, Is.True);
        Assert.That((await client.PostAsync("/api/health/refresh", null)).IsSuccessStatusCode, Is.True);
        var url = $"/api/health/fix/host-repo-enterprise/pve-node-01?target={dc.Id}";
        var fix = (await client.GetFromJsonAsync<ApiResponse<HealthFixDto>>(url, ApiFactory.Json))!.Data!;
        foreach (var other in fix.Repos.Where(r => r.Node != "pve-node-01"))
            await client.PostAsync($"/api/node-ssh/test/{dc.Id}/{other.Node}", null);
        factory.FakePveState.EndsAs["aptupdate"] = exit;

        var done = await client.PostAsJsonAsync(url, new { fix.Shown }, ApiFactory.Json);
        var body = await done.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        Assert.That(body?.Data?.Job, Is.Not.Null, body?.Error?.Message);
        var finished = (await WaitAsync(client, body!.Data!.Job!.Id))!;
        using var pve = factory.CreateFakePveClient();
        var after = await pve.GetStringAsync("api2/json/nodes/pve-node-01/apt/repositories");

        Assert.That(System.Text.RegularExpressions.Regex.Matches(after, """\{[^{}]*"status":\s*1[^{}]*\}""").Select(m => m.Value), Has.Some.Contains($"\"{repository}\""),
            string.Join(" | ", finished.Steps.Select(s => s.Message)));
        return finished.State == JobState.Ok;
    }

    private static async Task<JobDto?> WaitAsync(HttpClient client, string id)
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        JobDto? last = null;
        while (DateTime.UtcNow < deadline)
        {
            last = (await client.GetFromJsonAsync<ApiResponse<JobDto>>($"/api/jobs/{id}", ApiFactory.Json))?.Data;
            if (last is { IsFinished: true })
                return last;
            await Task.Delay(200);
        }

        return last;
    }
}
