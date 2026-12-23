using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Qualification R12 (V10A breakage): a template marked by wilco then renamed by an admin is still refreshed; the kept copy bears the name
///     derived from the image ("tpl-debian-13-ancien-MMjj") and its mark, so the cleanup recognizes it (no more forgotten copy per refresh).
/// </summary>
[TestFixture]
public sealed class QualifR12CloudIntegrationTests
{
    [Test]
    public async Task CloudModelRefresh_WhenAMarkedModelWasRenamedByAnAdmin_ShouldNameItsCopyFromTheImageSoItStaysCleanable()
    {
        var feed = new TestFeed();
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync();
        await using var api = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddSingleton<ICloudImageFeed>(feed)));
        using var client = api.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        (await client.PutAsJsonAsync("/api/settings/operations.modeles.images", new SettingUpdateRequest { Value = "debian-12=9201, debian-13=9010" }, ApiFactory.Json))
            .EnsureSuccessStatusCode();
        feed.Dates["debian-13"] = new DateOnly(2026, 10, 10);
        using var pve = factory.CreateFakePveClient();
        var node = (await client.GetFromJsonAsync<ApiResponse<IReadOnlyList<CloudTemplateDto>>>($"/api/datacenters/{dc.Id}/cloud-templates", ApiFactory.Json))!
            .Data!.Single(t => t.VmId == 9010).Node;
        using (var rename = new FormUrlEncodedContent(new Dictionary<string, string>
               {
                   ["name"] = "tpl-debian-13-prod", ["description"] = CloudModelRules.Mark("debian-13", new DateOnly(2026, 9, 1))
               }))
            (await pve.PutAsync($"api2/json/nodes/{node}/qemu/9010/config", rename)).EnsureSuccessStatusCode();
        api.Services.GetRequiredService<IInventoryService>().Invalidate(dc.Id);

        var response = await client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/cloud-models/debian-13", new { }, ApiFactory.Json);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
        Assert.That(body.Success, Is.True, body.Error?.Message);
        var job = await client.PollJobAsync(body.Data!.Id, 120);
        var after = (await client.GetFromJsonAsync<ApiResponse<IReadOnlyList<CloudTemplateDto>>>($"/api/datacenters/{dc.Id}/cloud-templates", ApiFactory.Json))!.Data!;
        var copy = after.SingleOrDefault(t => t.Name.Contains("-ancien-", StringComparison.Ordinal));
        string? description = null;
        if (copy is not null)
        {
            using var config = JsonDocument.Parse(await pve.GetStringAsync($"api2/json/nodes/{copy.Node}/qemu/{copy.VmId}/config"));
            description = config.RootElement.GetProperty("data").TryGetProperty("description", out var d) ? d.GetString() : null;
        }

        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.EqualTo(JobState.Ok), "modèle marqué renommé : rafraîchi");
            Assert.That(copy?.Name, Does.StartWith("tpl-debian-13-ancien-"), "copie nommée d'après l'image, pas d'après le nom actuel");
            Assert.That(CloudModelRules.OwnOldModel(description, copy?.Name), Is.Not.Null, "copie marquée et nommée par wilco : nettoyable après le délai");
        });
    }

    [Test]
    public void OwnOldModel_WhenACopyCarriesTheMarkButAnotherName_ShouldStayUntouched()
    {
        var day = new DateOnly(2026, 10, 20);
        var image = CloudImages.Find("debian-12")!;
        var mark = CloudModelRules.OldMark(image.Id, 9201, day);
        Assert.Multiple(() =>
        {
            Assert.That(CloudModelRules.OwnOldModel(mark, CloudModelRules.OldModelName(image, day)), Is.EqualTo(day));
            Assert.That(CloudModelRules.OldModelName(image, day), Is.EqualTo("tpl-debian-12-ancien-1020"));
            Assert.That(CloudModelRules.OwnOldModel(mark, "tpl-debian-12-prod-ancien-1020"), Is.Null, "copie d'un autre nom (d'avant) : jamais détruite d'office");
        });
    }

    private sealed class TestFeed : ICloudImageFeed
    {
        public ConcurrentDictionary<string, DateOnly> Dates { get; } = new(StringComparer.Ordinal);

        public Task<DateOnly?> PublishedAsync(CloudImage image, CancellationToken ct) =>
            Task.FromResult(Dates.TryGetValue(image.Id, out var date) ? date : (DateOnly?)null);

        public Task<string?> ReadTextAsync(string url, CancellationToken ct) => Task.FromResult<string?>(null);
    }
}
