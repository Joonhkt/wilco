using System.Net;
using System.Net.Http.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Integration;

public sealed partial class AttackSweepIntegrationTests
{
    /// <summary>A limited account only sees the main wall and its own walls; someone else's answers like an unknown name.</summary>
    [Test]
    public async Task Walls_WhenTwoLimitedAccounts_ShouldEachSeeOnlyMainWallAndTheirOwn()
    {
        var reader = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles",
            new RoleUpsertRequest { Name = "Murs lecture", Description = "", Functions = [Capabilities.Infrastructure] });
        var settings = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles",
            new RoleUpsertRequest { Name = "Murs réglage", Description = "", Functions = [Capabilities.SettingsManage] });
        var alice = await ActivateAsync("murs.alice", "Murs Alice");
        var bob = await ActivateAsync("murs.bob", "Murs Bob");
        await GrantAsync(alice.Id, reader.Id, ScopeType.Datacenter, _A.Id, _A.Name);
        await GrantAsync(alice.Id, settings.Id);
        await GrantAsync(bob.Id, reader.Id, ScopeType.Datacenter, _A.Id, _A.Name);
        var blocks = WallRules.MainBlocks.Take(1).ToList();
        await SendAsync<WallDto>(_Admin, HttpMethod.Post, "/api/walls", new WallSaveRequest("mur-admin", "Mur admin", null, false, blocks));
        await SendAsync<WallDto>(alice.Client, HttpMethod.Post, "/api/walls", new WallSaveRequest("mur-alice", "Mur Alice", null, false, blocks));

        var adminSees = await NamesAsync(_Admin);
        var aliceSees = await NamesAsync(alice.Client);
        var bobSees = await NamesAsync(bob.Client);
        var unknown = await StatusAsync(bob.Client, HttpMethod.Get, "/api/walls/mur-inconnu");
        var foreign = await StatusAsync(bob.Client, HttpMethod.Get, "/api/walls/mur-alice");
        var aliceSave = await StatusAsync(alice.Client, HttpMethod.Put, "/api/walls/mur-admin", new WallSaveRequest("mur-admin", "Pris", null, false, blocks));
        var aliceLinks = await StatusAsync(alice.Client, HttpMethod.Get, "/api/walls/mur-admin/links");
        // Name taken by a wall they do not see: refusal that does not confirm it (same text as for a name taken by their own).
        var takenHidden = await StatusAsync(alice.Client, HttpMethod.Post, "/api/walls", new WallSaveRequest("mur-admin", "Pris", null, false, blocks));
        var takenOwn = await StatusAsync(alice.Client, HttpMethod.Post, "/api/walls", new WallSaveRequest("mur-alice", "Pris", null, false, blocks));
        // Copy: the next name does not visibly skip a "mur-alice-copie" they do not see.
        await SendAsync<WallDto>(_Admin, HttpMethod.Post, "/api/walls", new WallSaveRequest("mur-alice-copie", "Caché", null, false, blocks));
        var aliceCopy = await SendAsync<WallDto>(alice.Client, HttpMethod.Post, "/api/walls/mur-alice/duplicate", null);

        Assert.Multiple(() =>
        {
            Assert.That(adminSees, Is.SupersetOf(new[] { "principal", "mur-admin", "mur-alice" }), "admin inchangé");
            Assert.That(aliceSees, Is.EqualTo(new[] { "principal", "mur-alice" }));
            Assert.That(bobSees, Is.EqualTo(new[] { "principal" }));
            Assert.That(foreign, Is.EqualTo(unknown with { Message = foreign.Message }), "même réponse qu'un nom inconnu");
            Assert.That(foreign.Message, Is.EqualTo(unknown.Message?.Replace("mur-inconnu", "mur-alice", StringComparison.Ordinal)));
            Assert.That(aliceSave.Status, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(aliceLinks.Status, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(takenHidden.Status, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(takenHidden.Message, Does.Not.Contain("mur-admin").And.EqualTo(takenOwn.Message), "pas d'oracle sur le nom");
            Assert.That(aliceCopy.Name, Does.StartWith("mur-alice-copie-").And.Not.EqualTo("mur-alice-copie-2"), "copie sans oracle");
        });
    }

    /// <summary>A limited account saving the shared wall does not delete the blocks reserved to other datacenters, does not see them in the response and does not duplicate them.</summary>
    [Test]
    public async Task Walls_WhenLimitedAccountSavesTheSharedWallTwice_ShouldKeepHiddenBlocksOnceAndNeverReturnThem()
    {
        var reader = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles",
            new RoleUpsertRequest { Name = "Murs lecture 2", Description = "", Functions = [Capabilities.Infrastructure] });
        var settings = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles",
            new RoleUpsertRequest { Name = "Murs réglage 2", Description = "", Functions = [Capabilities.SettingsManage] });
        var carol = await ActivateAsync("murs.carol", "Murs Carol");
        await GrantAsync(carol.Id, reader.Id, ScopeType.Datacenter, _A.Id, _A.Name);
        await GrantAsync(carol.Id, settings.Id);
        var open = new WallBlockDto(WallBlockKind.Datacenters, 0, 0, 4, 4, [_A.Number], null, null, null) { Title = "Visible" };
        var secret = new WallBlockDto(WallBlockKind.Datacenters, 4, 0, 4, 4, [_B.Number], null, null, null) { Title = "Secret" };
        await SendAsync<WallDto>(_Admin, HttpMethod.Put, "/api/walls/principal", new WallSaveRequest("principal", "Principal", null, false, [open, secret]));

        var seen = await SendAsync<WallDto>(carol.Client, HttpMethod.Get, "/api/walls/principal", null);
        var first = await SendAsync<WallDto>(carol.Client, HttpMethod.Put, "/api/walls/principal", new WallSaveRequest("principal", "Principal", null, false, seen.Blocks));
        var second = await SendAsync<WallDto>(carol.Client, HttpMethod.Put, "/api/walls/principal", new WallSaveRequest("principal", "Principal", null, false, first.Blocks));
        var whole = await SendAsync<WallDto>(_Admin, HttpMethod.Get, "/api/walls/principal", null);

        Assert.Multiple(() =>
        {
            Assert.That(first.Blocks.Select(b => b.Title), Is.EqualTo(new[] { "Visible" }), "la réponse d'un compte limité ne porte pas les blocs qu'il ne voit pas");
            Assert.That(second.Blocks.Select(b => b.Title), Is.EqualTo(new[] { "Visible" }));
            Assert.That(whole.Blocks.Select(b => b.Title), Is.EqualTo(new[] { "Visible", "Secret" }), "le bloc réservé reste, une seule fois");
        });
    }

    private static async Task<List<string>> NamesAsync(HttpClient client) =>
        [.. (await SendAsync<List<WallDto>>(client, HttpMethod.Get, "/api/walls", null)).Select(w => w.Name)];

    private sealed record Answer(HttpStatusCode Status, string? Code, string? Message);

    private static async Task<Answer> StatusAsync(HttpClient client, HttpMethod method, string url, object? payload = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (payload is not null)
            request.Content = JsonContent.Create(payload, payload.GetType(), options: ApiFactory.Json);
        using var response = await client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<object>>(ApiFactory.Json);
        return new Answer(response.StatusCode, body?.Error?.Code, body?.Error?.Message);
    }
}
