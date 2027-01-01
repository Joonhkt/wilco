using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>Catalogues read on the Internet: each connection refuses this machine and the metadata of a cloud, like the webhooks.</summary>
[TestFixture]
public sealed class PublicCatalogGuardTests
{
    [Test]
    public async Task Get_WhenTheAddressLeadsToThisMachine_ShouldRefuseTheConnection()
    {
        await using var factory = new ApiFactory();
        var clients = factory.Services.GetRequiredService<IHttpClientFactory>();

        foreach (var name in new[] { HttpHelperScriptSource.ClientName, HttpCloudImageFeed.HttpClientName })
        {
            using var client = clients.CreateClient(name);
            var error = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("http://127.0.0.1:9/"));
            Assert.That(error!.Message + error.InnerException?.Message, Does.Contain("refusée (boucle locale"), name);
        }
    }
}
