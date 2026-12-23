using System.Net.Http.Json;
using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>"Show the list" of the prune, against the fake PBS: the list comes from the same simulation as the message.</summary>
[TestFixture]
public sealed class PbsPruneListIntegrationTests
{
    [Test]
    public async Task SimulatePrune_WhenTheRetentionRemovesBackups_ShouldListThemGroupByGroup()
    {
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var created = await client.PostAsJsonAsync("/api/pbs", ApiFactory.FakePbsServer());
        var server = (await created.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!.Data!;

        var simulation = (await client.GetFromJsonAsync<ApiResponse<PbsPruneSimulationDto>>($"/api/pbs/{server.Id}/datastores/backups/prune/simulation",
            ApiFactory.Json))!.Data!;
        // Unknown datastore: "not found", not the PBS "Bad Request".
        var unknown = await client.GetAsync($"/api/pbs/{server.Id}/datastores/inconnu/prune/simulation");
        var unknownError = (await unknown.Content.ReadFromJsonAsync<ApiResponse<PbsPruneSimulationDto>>(ApiFactory.Json))?.Error?.Message;

        Assert.Multiple(() =>
        {
            Assert.That((unknown.StatusCode, unknownError), Is.EqualTo((System.Net.HttpStatusCode.NotFound,
                string.Format(System.Globalization.CultureInfo.CurrentCulture, global::Entities.Resources.Messages.Error_Pbs_DatastoreNotFound, "inconnu", server.Name))));
            Assert.That(simulation.RemovedCount, Is.GreaterThan(0), "le faux PBS garde plus que sa rétention");
            Assert.That(simulation.Groups, Has.Count.EqualTo(simulation.GroupCount));
            Assert.That(simulation.Groups.Sum(g => g.Removed.Count), Is.EqualTo(simulation.RemovedCount));
            Assert.That(simulation.Groups.Sum(g => g.RemovedSize), Is.EqualTo(simulation.RemovedSize));
            Assert.That(simulation.Groups, Has.All.Matches<PbsPruneGroupDto>(g => g!.Removed.SequenceEqual(g.Removed.OrderByDescending(t => t))));
            Assert.That(simulation.Groups, Has.Some.Matches<PbsPruneGroupDto>(g => !string.IsNullOrEmpty(g!.Name)), "nom lu dans le commentaire");
        });
    }
}
