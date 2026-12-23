using System.Net;
using System.Net.Http.Json;
using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>Check of an ISO upload before sending: an empty file is reported as empty, not "too large".</summary>
[TestFixture]
public sealed class IsoUploadIntegrationTests
{
    [TestCase(0)]
    [TestCase(-5)]
    public async Task IsoUploadCheck_WhenTheFileIsEmpty_ShouldSayItIsEmptyNotTooLarge(long length)
    {
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);

        var check = await client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/isos/upload/check?fileName=test.iso&length={length}&node=pve-node-01", new { }, ApiFactory.Json);
        var body = await check.Content.ReadFromJsonAsync<ApiResponse<string>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(check.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(body?.Error?.Message, Does.StartWith("Fichier vide").And.Not.Contain("trop grosse"));
        });
    }
}
