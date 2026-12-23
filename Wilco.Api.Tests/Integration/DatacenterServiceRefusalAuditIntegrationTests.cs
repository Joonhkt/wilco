using System.Net;
using System.Net.Http.Json;
using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>Refused addition of a datacenter (name already taken): traced as a failure in the log, with its reason.</summary>
[TestFixture]
public sealed class DatacenterServiceRefusalAuditIntegrationTests
{
    [Test]
    public async Task CreateAsync_WhenTheNameIsTaken_ShouldAuditTheRefusal()
    {
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var first = await ApiFactory.CreateDatacenterAsync(client);

        var again = await client.PostAsJsonAsync("/api/datacenters", ApiFactory.FakeDatacenter(first.Name));
        var audit = (await client.GetFromJsonAsync<ApiResponse<AuditPage>>($"/api/audit?action={AuditActions.Create}", ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(audit.Items.Any(i => !i.Success && i.Details?.Contains(first.Name, StringComparison.Ordinal) == true), Is.True,
                "refus tracé en échec");
        });
    }
}
