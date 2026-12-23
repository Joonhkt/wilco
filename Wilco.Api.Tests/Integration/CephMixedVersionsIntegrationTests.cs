using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>Ceph with mixed versions, against the demo's fake Proxmox: one node on 19.2.2, the others on 19.2.3.</summary>
[TestFixture]
public sealed class CephMixedVersionsIntegrationTests
{
    [Test]
    public async Task Overview_WhenOneNodeLagsBehind_ShouldLetThePageNameIt()
    {
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var datacenter = await ApiFactory.CreateDatacenterAsync(client);

        var overview = (await client.GetFromJsonAsync<ApiResponse<CephOverviewDto>>($"/api/datacenters/{datacenter.Id}/ceph/overview", ApiFactory.Json))!.Data!;
        var mixed = CephPageRules.Mixed(overview.Hosts);

        Assert.Multiple(() =>
        {
            Assert.That(mixed, Is.Not.Null);
            Assert.That(mixed!.Newest, Is.EqualTo("19.2.3"));
            Assert.That(mixed.Behind.Select(b => b.Version), Is.EqualTo(new[] { "19.2.2" }));
            Assert.That(mixed.UpToDate, Is.Not.Empty);
        });
    }
}
