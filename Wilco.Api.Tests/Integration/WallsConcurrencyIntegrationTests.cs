using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>Two people save the same wall: the second, who has not read the first one's, is refused instead of overwriting it.</summary>
[TestFixture]
public sealed class WallsConcurrencyIntegrationTests
{
    [Test]
    public async Task Save_WhenWallChangedSinceItWasRead_ShouldRefuseWith409AndKeepTheFirstSave()
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var created = await DataAsync<WallDto>(await client.PostAsJsonAsync("/api/walls", new WallSaveRequest("mur-course", "Mur course", null, true, []), ApiFactory.Json));
        var blocks = WallRules.MainBlocks.Take(2).ToList();

        using var first = await client.PutAsJsonAsync("/api/walls/mur-course",
            new WallSaveRequest("mur-course", "Mur A", null, true, blocks, null, created.UpdatedAt), ApiFactory.Json);
        var firstSaved = await DataAsync<WallDto>(first);
        using var second = await client.PutAsJsonAsync("/api/walls/mur-course",
            new WallSaveRequest("mur-course", "Mur B", null, true, blocks.Take(1).ToList(), null, created.UpdatedAt), ApiFactory.Json);
        var body = await second.Content.ReadFromJsonAsync<ApiResponse<WallDto>>(ApiFactory.Json);
        var read = await DataAsync<WallDto>(await client.GetAsync("/api/walls/mur-course"));
        using var third = await client.PutAsJsonAsync("/api/walls/mur-course",
            new WallSaveRequest("mur-course", "Mur C", null, true, blocks, null, firstSaved.UpdatedAt), ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "la seconde sauvegarde, faite sur une lecture périmée, est refusée");
            Assert.That(body?.Error?.Code, Is.EqualTo(ApiErrorCodes.Conflict));
            Assert.That(body?.Error?.Message, Does.Contain("modifié par quelqu'un d'autre"));
            Assert.That(read.Title, Is.EqualTo("Mur A"));
            Assert.That(read.Blocks, Has.Count.EqualTo(2), "le travail de la première personne est gardé");
            Assert.That(third.StatusCode, Is.EqualTo(HttpStatusCode.OK), "avec la version rendue par la première sauvegarde, la suite passe");
        });
    }

    [Test]
    public async Task DuplicateAsync_WhenTheCallerSeesOnlySomeDatacenters_ShouldLeaveTheOtherBlocksOutOfTheAnswer()
    {
        await using var factory = new ApiFactory();
        var contexts = factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();
        var user = new AppUser("user:alice", "alice@example.com", [], null, null);
        var access = Substitute.For<IAccessContext>();
        access.Scope(Arg.Any<string>()).Returns(AccessScope.Everything);
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAllAsync(Arg.Any<CancellationToken>())
            .Returns([new DatacenterRecord { Id = "a", Name = "A", Number = 1, ApiUrl = "https://a:8006", TokenId = "t@pve!x", TokenSecret = "s" }]);
        var users = Substitute.For<ICurrentUserAccessor>();
        users.Current.Returns(user);
        var service = new WallService(contexts, Substitute.For<IAuditService>(), TimeProvider.System, access, datacenters, users);
        WallBlockDto Block(int x, int datacenter) => new(WallBlockKind.Datacenters, x, 0, 4, 4, [datacenter], null, null, null);
        await service.CreateAsync(new WallSaveRequest("mur-partage", "Mur partagé", null, true, [Block(0, 1), Block(4, 2)]), user, CancellationToken.None);
        access.Scope(Arg.Any<string>()).Returns(call => AccessScope.Of([new AccessGrant(call.Arg<string>(), ScopeType.Datacenter, "a", null)], call.Arg<string>()));

        var copy = await service.DuplicateAsync("mur-partage", user, CancellationToken.None);

        Assert.That(copy.Blocks.SelectMany(b => b.DatacenterIds ?? []), Is.EqualTo(new[] { 1 }));
    }

    [Test]
    public async Task Save_WhenNoVersionSent_ShouldStillSave()
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        await DataAsync<WallDto>(await client.PostAsJsonAsync("/api/walls", new WallSaveRequest("mur-libre", "Mur libre", null, true, []), ApiFactory.Json));
        using var saved = await client.PutAsJsonAsync("/api/walls/mur-libre", new WallSaveRequest("mur-libre", "Mur libre 2", null, true, []), ApiFactory.Json);
        Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.OK));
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
