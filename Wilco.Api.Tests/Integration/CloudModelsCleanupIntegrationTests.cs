using System.Collections.Concurrent;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>Cloud templates: the cleanup of the expired old templates of a datacenter is attached to a single scheduler job.</summary>
[TestFixture]
public sealed class CloudModelsCleanupIntegrationTests
{
    /// <summary>Expired, and never the day of the test: the templates replaced today carry it in their name.</summary>
    private static readonly DateOnly _Replaced = DateOnly.FromDateTime(DateTime.Now).AddDays(-200);

    [Test]
    public async Task RunSchedule_ShouldCleanOnceNotPerModel()
    {
        var feed = new TestFeed();
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync();
        await using var api = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddSingleton<ICloudImageFeed>(feed)));
        using var client = api.CreateClient();
        var datacenter = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        await ApiFactory.AllowAutomaticTasksAsync(client, datacenter.Id);
        feed.Dates["debian-12"] = new DateOnly(2026, 9, 1);
        feed.Dates["rocky-9"] = new DateOnly(2026, 9, 1);
        foreach (var image in new[] { "debian-12", "rocky-9" })
            Assert.That((await Post(client, datacenter, image)).State, Is.EqualTo(JobState.Ok));

        await SeedExpiredOldModelAsync(factory, client, datacenter);
        // Inventory reread: the old template is in it.
        api.Services.GetRequiredService<IInventoryService>().Invalidate(datacenter.Id);
        feed.Dates["debian-12"] = new DateOnly(2026, 10, 9);
        feed.Dates["rocky-9"] = new DateOnly(2026, 10, 9);
        var runner = api.Services.GetRequiredService<IJobRunner>();
        var before = runner.GetRecent().Select(j => j.Id).ToHashSet();

        var started = await api.Services.GetRequiredService<ICloudModelService>().RunScheduleAsync(CancellationToken.None);
        var jobs = runner.GetRecent().Where(j => !before.Contains(j.Id) && j.Tool == ToolIds.CloudModel).ToList();
        var deadline = DateTime.UtcNow.AddSeconds(120);
        while (runner.GetRecent().Any(j => !before.Contains(j.Id) && !j.IsFinished) && DateTime.UtcNow < deadline)
            await Task.Delay(200);
        var cleans = jobs.SelectMany(j => j.Steps).Count(s => s.Label.Contains(CloudModelRules.OldName("tpl-debian-12", _Replaced), StringComparison.Ordinal));

        Assert.Multiple(() =>
        {
            Assert.That(started, Is.EqualTo(2), "un job de rafraîchissement par modèle en retard");
            Assert.That(cleans, Is.EqualTo(1), "l'ancien modèle expiré n'est supprimé que par un seul job : " + string.Join(" || ", jobs.Select(j => j.Title + " => " + string.Join(" | ", j.Steps.Select(s => s.Label)))));
        });
    }

    [Test]
    public async Task Start_WhenTwoStaleModelsAreRefreshedTogether_ShouldCleanOnce()
    {
        var feed = new TestFeed();
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync();
        await using var api = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddSingleton<ICloudImageFeed>(feed)));
        using var client = api.CreateClient();
        var datacenter = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        feed.Dates["debian-12"] = new DateOnly(2026, 9, 1);
        feed.Dates["rocky-9"] = new DateOnly(2026, 9, 1);
        foreach (var image in new[] { "debian-12", "rocky-9" })
            Assert.That((await Post(client, datacenter, image)).State, Is.EqualTo(JobState.Ok));
        await SeedExpiredOldModelAsync(factory, client, datacenter);
        api.Services.GetRequiredService<IInventoryService>().Invalidate(datacenter.Id);
        feed.Dates["debian-12"] = new DateOnly(2026, 10, 9);
        feed.Dates["rocky-9"] = new DateOnly(2026, 10, 9);

        var started = new List<JobDto>();
        foreach (var image in new[] { "debian-12", "rocky-9" })
        {
            var response = await client.PostAsJsonAsync($"/api/datacenters/{datacenter.Id}/cloud-models/{image}", new { }, ApiFactory.Json);
            var body = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
            Assert.That(body.Success, Is.True, body.Error?.Message);
            started.Add(body.Data!);
        }

        var cleans = started.SelectMany(j => j.Steps).Count(s => s.Label.Contains(CloudModelRules.OldName("tpl-debian-12", _Replaced), StringComparison.Ordinal));
        foreach (var job in started)
            await client.PollJobAsync(job.Id, 120);

        Assert.That(cleans, Is.EqualTo(1), "deux « Rafraîchir » à la suite : l'ancien modèle expiré n'est supprimé que par le premier job");
    }

    private static async Task RetryAsync(Func<Task<HttpResponseMessage>> send)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        HttpResponseMessage response;
        while (!(response = await send()).IsSuccessStatusCode && DateTime.UtcNow < deadline)
            await Task.Delay(200);
        response.EnsureSuccessStatusCode();
    }

    [Test]
    public async Task RunSchedule_WhenTheDatacenterIsProduction_ShouldNeitherRefreshNorCleanAnything()
    {
        var feed = new TestFeed();
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync();
        await using var api = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddSingleton<ICloudImageFeed>(feed)));
        using var client = api.CreateClient();
        var production = await ApiFactory.CreateDatacenterAsync(client);
        await ApiFactory.AllowAutomaticTasksAsync(client, production.Id);
        await client.ArmAsync(production.Id);
        feed.Dates["debian-12"] = new DateOnly(2026, 9, 1);
        Assert.That((await Post(client, production, "debian-12")).State, Is.EqualTo(JobState.Ok));
        await SeedExpiredOldModelAsync(factory, client, production);
        api.Services.GetRequiredService<IInventoryService>().Invalidate(production.Id);
        feed.Dates["debian-12"] = new DateOnly(2026, 10, 9);
        var runner = api.Services.GetRequiredService<IJobRunner>();
        var before = runner.GetRecent().Count;

        var started = await api.Services.GetRequiredService<ICloudModelService>().RunScheduleAsync(CancellationToken.None);
        var node = (await client.GetFromJsonAsync<ApiResponse<CloudModelColumnDto>>($"/api/datacenters/{production.Id}/cloud-models", ApiFactory.Json))!.Data!.Cells
            .Single(c => c.ImageId == "debian-12").Node!;
        using var pve = factory.CreateFakePveClient();
        var oldModel = await pve.GetAsync($"api2/json/nodes/{node}/qemu/9300/config");

        Assert.Multiple(() =>
        {
            Assert.That(started, Is.Zero, "production : aucun job planifié, ni rafraîchissement ni nettoyage");
            Assert.That(runner.GetRecent(), Has.Count.EqualTo(before));
            Assert.That(oldModel.IsSuccessStatusCode, Is.True, "l'ancien modèle expiré reste en place sans armement ni clic");
        });
    }

    /// <summary>A kept old template (number 9300, copy of the Debian template 9201) replaced long ago: expired, to be deleted by the cleanup.</summary>
    private static async Task SeedExpiredOldModelAsync(ApiFactory factory, HttpClient client, DatacenterDto datacenter)
    {
        var column = (await client.GetFromJsonAsync<ApiResponse<CloudModelColumnDto>>($"/api/datacenters/{datacenter.Id}/cloud-models", ApiFactory.Json))!.Data!;
        var node = column.Cells.Single(c => c.ImageId == "debian-12").Node!;
        var oldName = CloudModelRules.OldName("tpl-debian-12", _Replaced);
        using var pve = factory.CreateFakePveClient();
        using (var clone = new FormUrlEncodedContent(new Dictionary<string, string> { ["newid"] = "9300", ["name"] = oldName, ["full"] = "1" }))
            (await pve.PostAsync($"api2/json/nodes/{node}/qemu/9201/clone", clone)).EnsureSuccessStatusCode();
        // The copy holds its "clone" lock for a moment: the mark and the conversion wait for it to drop.
        await RetryAsync(() => pve.PutAsync($"api2/json/nodes/{node}/qemu/9300/config",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["description"] = CloudModelRules.OldMark("debian-12", 9201, _Replaced) })));
        await RetryAsync(() => pve.PostAsync($"api2/json/nodes/{node}/qemu/9300/template", new FormUrlEncodedContent(new Dictionary<string, string>())));
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!(await pve.GetStringAsync($"api2/json/nodes/{node}/qemu/9300/config")).Contains("\"template\":\"1\"", StringComparison.Ordinal) && DateTime.UtcNow < until)
            await Task.Delay(200);
    }

    private static async Task<JobDto> Post(HttpClient client, DatacenterDto datacenter, string image)
    {
        var response = await client.PostAsJsonAsync($"/api/datacenters/{datacenter.Id}/cloud-models/{image}", new { }, ApiFactory.Json);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
        Assert.That(body.Success, Is.True, body.Error?.Message);
        return await client.PollJobAsync(body.Data!.Id, 90);
    }

    private sealed class TestFeed : ICloudImageFeed
    {
        public ConcurrentDictionary<string, DateOnly> Dates { get; } = new(StringComparer.Ordinal);

        public Task<DateOnly?> PublishedAsync(CloudImage image, CancellationToken ct) =>
            Task.FromResult(Dates.TryGetValue(image.Id, out var date) ? date : (DateOnly?)null);

        public Task<string?> ReadTextAsync(string url, CancellationToken ct) => Task.FromResult<string?>(null);
    }
}
