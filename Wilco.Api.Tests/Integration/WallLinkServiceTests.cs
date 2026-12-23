using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>TV of a display link: the scope of the link is that of its creator, never that of the TV (no account).</summary>
[TestFixture]
[Category("Integration")]
public sealed class WallLinkServiceTests
{
    private readonly SharedApiHosts _Hosts = new();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task GetLinked_WhenBlockReservedToDatacenter_ShouldKeepIt()
    {
        var admin = await _Hosts.GetAsync();
        await admin.InitializeFakePveAsync();
        using var adminClient = admin.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(adminClient, DatacenterProtection.Test);
        await using var web = new ApiFactory(
            "Wilco.Web", new Dictionary<string, string> { ["ConnectionStrings:Wilco"] = admin.ConnectionString, ["Authentication:DevUser"] = "service:web" });
        await web.InitializeFakePveAsync();
        using var webClient = web.CreateClient();
        WallBlockDto[] blocks =
        [
            new(WallBlockKind.Datacenters, 0, 0, 4, 4, [dc.Number], null, null, null) { Title = "Réservé" },
            new(WallBlockKind.Datacenters, 4, 0, 4, 4, [dc.Number + 100], null, null, null) { Title = "Autre datacenter" }
        ];
        using var created = await adminClient.PostAsJsonAsync("/api/walls", new WallSaveRequest("salle-reservee", "Salle", 30, true, blocks), ApiFactory.Json);
        Assert.That(created.IsSuccessStatusCode, Is.True);
        var link = await DataAsync<WallLinkCreatedDto>(await adminClient.PostAsJsonAsync("/api/walls/salle-reservee/links", new WallLinkCreateRequest("Télé"), ApiFactory.Json));

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/wall-display");
        request.Headers.TryAddWithoutValidation(WallLinkRules.Header, link.Token);
        var view = await DataAsync<WallViewDto>(await webClient.SendAsync(request));

        Assert.That(view.Blocks.Select(b => b.Title), Is.EqualTo(new[] { "Réservé" }),
            "le bloc réservé à un datacenter du lien reste ; celui d'un datacenter hors du lien n'est pas montré");
    }

    private static async Task<T> DataAsync<T>(HttpResponseMessage response)
    {
        using (response)
        {
            var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
            Assert.That(body?.Success, Is.True, body?.Error?.Message);
            return body!.Data!;
        }
    }
}
