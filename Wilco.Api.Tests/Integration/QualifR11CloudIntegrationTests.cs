using System.Collections.Concurrent;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Qualification R11 (V9A breakage): a template without a wilco mark placed under the catalog number is only replaceable under the name
///     wilco gives the template; a template with another name (a client's golden image) is shown as "no. taken", never copied, destroyed
///     or recreated.
/// </summary>
[TestFixture]
public sealed class QualifR11CloudIntegrationTests
{
    [TestCase("golden-win2022", false)]
    [TestCase("tpl-debian-13", true)]
    public async Task CloudModelRefresh_WhenAnUnmarkedTemplateSitsOnTheSlot_ShouldOnlyReplaceTheWilcoNamedOne(string templateName, bool replaced)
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
        using (var rename = new FormUrlEncodedContent(new Dictionary<string, string> { ["name"] = templateName, ["description"] = "Image dorée du client, ne pas toucher" }))
            (await pve.PutAsync($"api2/json/nodes/{node}/qemu/9010/config", rename)).EnsureSuccessStatusCode();
        api.Services.GetRequiredService<IInventoryService>().Invalidate(dc.Id);

        var cell = (await client.GetFromJsonAsync<ApiResponse<CloudModelColumnDto>>($"/api/datacenters/{dc.Id}/cloud-models", ApiFactory.Json))!.Data!.Cells
            .Single(c => c.ImageId == "debian-13");
        var response = await client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/cloud-models/debian-13", new { }, ApiFactory.Json);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
        var job = body.Success ? await client.PollJobAsync(body.Data!.Id, 120) : null;
        var after = (await client.GetFromJsonAsync<ApiResponse<IReadOnlyList<CloudTemplateDto>>>($"/api/datacenters/{dc.Id}/cloud-templates", ApiFactory.Json))!.Data!;
        var config = await pve.GetStringAsync($"api2/json/nodes/{node}/qemu/9010/config");

        Assert.Multiple(() =>
        {
            if (replaced)
            {
                Assert.That(cell.State, Is.EqualTo(CloudModelState.Stale), "ancien modèle de wilco sans marque : en retard");
                Assert.That(job?.State, Is.EqualTo(JobState.Ok), body.Error?.Message);
            }
            else
            {
                Assert.That(cell.State, Is.EqualTo(CloudModelState.Taken), "template étranger : n° pris, montré à l'admin");
                Assert.That(body.Success, Is.False, "aucun job sur un template étranger");
                Assert.That(config, Does.Contain("\"name\":\"golden-win2022\"").And.Contain("Image dor"), "template du client intact sous 9010");
                Assert.That(after.Select(t => t.Name), Has.None.Contains("-ancien-"), "aucune copie faite (rien à nettoyer plus tard)");
            }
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
