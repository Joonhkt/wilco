using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Integration;

/// <summary>Wall screens end to end: main wall created by the migration, rights (read / configure), creation, copy, main one not deletable.</summary>
[TestFixture]
public sealed class WallsIntegrationTests
{
    [Test]
    public async Task AllRules()
    {
        await using var admin = new ApiFactory();
        using var adminClient = admin.CreateClient();
        await using var support = new ApiFactory(
            "Support", new Dictionary<string, string> { ["ConnectionStrings:Wilco"] = admin.ConnectionString, ["Authentication:DevUser"] = "support" });
        using var supportClient = support.CreateClient();
        await using var pilotage = new ApiFactory(
            "Wilco.Pilotage", new Dictionary<string, string> { ["ConnectionStrings:Wilco"] = admin.ConnectionString, ["Authentication:DevUser"] = "direction" });
        using var pilotageClient = pilotage.CreateClient();
        var request = new WallSaveRequest("salle-noc", "Salle NOC", 30, true, WallRules.MainBlocks.Take(2).ToList());

        await Scenarios.RunAsync(
            ("Get_WhenMigrated_ShouldServeMainWallWithOriginalBlocks", Get_WhenMigrated_ShouldServeMainWallWithOriginalBlocks),
            ("Routes_WhenRightsRefusedOrGranted_ShouldAnswer403Or200", Routes_WhenRightsRefusedOrGranted_ShouldAnswer403Or200),
            ("Duplicate_WhenCopyExists_ShouldTakeNextFreeName", Duplicate_WhenCopyExists_ShouldTakeNextFreeName),
            ("Delete_WhenMainWall_ShouldConflict", Delete_WhenMainWall_ShouldConflict),
            ("Save_WhenWallChanged_ShouldWriteAnAuditLine", Save_WhenWallChanged_ShouldWriteAnAuditLine),
            ("Display_WhenCreatorDeletedDisabledOrWithoutRole_ShouldAnswer401", Display_WhenCreatorDeletedDisabledOrWithoutRole_ShouldAnswer401),
            ("Display_WhenTokenValidRevokedWrongOrOtherWall_ShouldServeOnlyItsWallThen401", Display_WhenTokenValidRevokedWrongOrOtherWall_ShouldServeOnlyItsWallThen401));

        async Task Display_WhenTokenValidRevokedWrongOrOtherWall_ShouldServeOnlyItsWallThen401()
        {
            await using var web = new ApiFactory(
                "Wilco.Web", new Dictionary<string, string> { ["ConnectionStrings:Wilco"] = admin.ConnectionString, ["Authentication:DevUser"] = "service:web" });
            using var webClient = web.CreateClient();
            var created = await DataAsync<WallLinkCreatedDto>(await adminClient.PostAsJsonAsync("/api/walls/salle-noc/links", new WallLinkCreateRequest("Télé NOC"), ApiFactory.Json));
            var main = await DataAsync<WallLinkCreatedDto>(await adminClient.PostAsJsonAsync("/api/walls/principal/links", new WallLinkCreateRequest(""), ApiFactory.Json));
            using var supportCreate = await supportClient.PostAsJsonAsync("/api/walls/salle-noc/links", new WallLinkCreateRequest("x"), ApiFactory.Json);
            using var valid = await DisplayAsync(webClient, created.Token);
            var view = await DataAsync<WallViewDto>(await DisplayAsync(webClient, created.Token));
            var other = await DataAsync<WallViewDto>(await DisplayAsync(webClient, main.Token));
            using var wrong = await DisplayAsync(webClient, WallLinkRules.Generate());
            using var none = await DisplayAsync(webClient, null);
            // Dev mode or demo (the interface has no technical token there): the /tv route accepts the call without a technical token and judges the display token.
            using var devNoToken = await DisplayAsync(adminClient, null);
            using var devWithToken = await DisplayAsync(adminClient, created.Token);
            using var revoke = await adminClient.DeleteAsync($"/api/walls/salle-noc/links/{created.Link.Id}");
            using var revoked = await DisplayAsync(webClient, created.Token);
            var links = await DataAsync<IReadOnlyList<WallLinkDto>>(await adminClient.GetAsync("/api/walls/salle-noc/links"));
            var audit = await DataAsync<AuditPage>(await adminClient.GetAsync($"/api/audit?Action={AuditActions.WallLinkCreate}"));
            Assert.Multiple(() =>
            {
                Assert.That(valid.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                Assert.That(created.Token, Does.StartWith(WallLinkRules.Prefix));
                Assert.That(created.Link.Hint, Is.EqualTo(created.Token[..WallLinkRules.HintLength]));
                Assert.That(view.Title, Is.EqualTo("Salle NOC 2"));
                Assert.That(view.Blocks.Select(b => b.Kind), Is.SubsetOf(WallLinkRules.PublicKinds));
                Assert.That(other.Title, Is.Not.EqualTo(view.Title), "le jeton d'un autre mur sert cet autre mur, jamais celui-ci");
                Assert.That(supportCreate.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
                Assert.That(wrong.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
                Assert.That(none.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
                Assert.That(devNoToken.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), "Dev : le jeton d'affichage est jugé, pas refusé en 403");
                Assert.That(devWithToken.StatusCode, Is.EqualTo(HttpStatusCode.OK), "Dev : la télé marche sans jeton technique");
                Assert.That(revoke.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                Assert.That(revoked.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), "révoqué : refusé aussitôt");
                Assert.That(links.Select(l => l.Id), Does.Not.Contain(created.Link.Id));
                Assert.That(audit.Items.Any(a => a.EntityId == "wall/salle-noc"), Is.True);
            });
        }

        async Task Display_WhenCreatorDeletedDisabledOrWithoutRole_ShouldAnswer401()
        {
            await using var web = new ApiFactory(
                "Wilco.Web", new Dictionary<string, string> { ["ConnectionStrings:Wilco"] = admin.ConnectionString, ["Authentication:DevUser"] = "service:web" });
            using var webClient = web.CreateClient();
            var created = await DataAsync<WallLinkCreatedDto>(await adminClient.PostAsJsonAsync("/api/walls/salle-noc/links", new WallLinkCreateRequest("Télé créateur"), ApiFactory.Json));
            using var before = await DisplayAsync(webClient, created.Token);
            // The creator becomes a local account that no longer exists, then disabled, then active without any role: each time, the TV stops.
            var answers = new List<HttpStatusCode>();
            foreach (var (creator, enabled) in new[] { ("user:supprime", true), ("user:coupe", false), ("user:sans-role", true) })
            {
                await using (var db = await admin.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
                {
                    var localId = creator[5..];
                    if (creator != "user:supprime" && !await db.Users.AnyAsync(u => u.Id == localId))
                        db.Users.Add(new UserRow { Id = localId, Login = localId, DisplayName = creator, Enabled = enabled, CreatedAt = DateTimeOffset.UtcNow });
                    await db.WallLinks.Where(l => l.Hint == created.Link.Hint).ExecuteUpdateAsync(u => u.SetProperty(l => l.CreatedById, creator).SetProperty(l => l.CreatedRoles, "DevOps"));
                    await db.SaveChangesAsync();
                }

                using var answer = await DisplayAsync(webClient, created.Token);
                answers.Add(answer.StatusCode);
            }

            Assert.Multiple(() =>
            {
                Assert.That(before.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                Assert.That(answers, Is.All.EqualTo(HttpStatusCode.Unauthorized), "supprimé, désactivé, sans rôle : refusé (le rôle de la création ne compte pas pour un compte de la base)");
            });
        }

        static Task<HttpResponseMessage> DisplayAsync(HttpClient client, string? token)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, "/api/wall-display");
            if (token is not null)
                request.Headers.TryAddWithoutValidation(WallLinkRules.Header, token);
            return client.SendAsync(request);
        }

        async Task Get_WhenMigrated_ShouldServeMainWallWithOriginalBlocks()
        {
            var main = await DataAsync<WallDto>(await adminClient.GetAsync("/api/walls/principal"));
            Assert.Multiple(() =>
            {
                Assert.That(main.IsMain, Is.True);
                Assert.That(main.Blocks, Is.EqualTo(WallRules.MainBlocks));
            });
        }

        async Task Routes_WhenRightsRefusedOrGranted_ShouldAnswer403Or200()
        {
            using var created = await adminClient.PostAsJsonAsync("/api/walls", request, ApiFactory.Json);
            using var supportRead = await supportClient.GetAsync("/api/walls");
            using var supportWrite = await supportClient.PostAsJsonAsync("/api/walls", request with { Name = "par-le-support" }, ApiFactory.Json);
            using var pilotageRead = await pilotageClient.GetAsync("/api/walls");
            Assert.Multiple(() =>
            {
                Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                Assert.That(supportRead.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                Assert.That(supportWrite.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
                Assert.That(pilotageRead.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            });
        }

        async Task Duplicate_WhenCopyExists_ShouldTakeNextFreeName()
        {
            var first = await DataAsync<WallDto>(await adminClient.PostAsync("/api/walls/salle-noc/duplicate", null));
            var second = await DataAsync<WallDto>(await adminClient.PostAsync("/api/walls/salle-noc/duplicate", null));
            Assert.Multiple(() =>
            {
                Assert.That((first.Name, second.Name), Is.EqualTo(("salle-noc-copie", "salle-noc-copie-2")));
                Assert.That(second.Blocks, Is.EqualTo(request.Blocks));
                Assert.That(second.IsMain, Is.False);
            });
        }

        async Task Delete_WhenMainWall_ShouldConflict()
        {
            using var main = await adminClient.DeleteAsync("/api/walls/principal");
            using var copy = await adminClient.DeleteAsync("/api/walls/salle-noc-copie");
            Assert.Multiple(() =>
            {
                Assert.That(main.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
                Assert.That(copy.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            });
        }

        async Task Save_WhenWallChanged_ShouldWriteAnAuditLine()
        {
            await DataAsync<WallDto>(await adminClient.PutAsJsonAsync("/api/walls/salle-noc", request with { Title = "Salle NOC 2" }, ApiFactory.Json));
            var audit = await DataAsync<AuditPage>(await adminClient.GetAsync($"/api/audit?Action={AuditActions.WallEdit}"));
            Assert.That(audit.Items.Select(i => i.EntityId), Has.Some.EqualTo("wall/salle-noc"));

            // Wall in columns: pages kept (empty page removed), block settings read again, X/Y recomputed from the columns.
            IReadOnlyList<WallBlockDto> columns =
            [
                new(WallBlockKind.VmList, 0, 0, 8, 3, null, null, null, 5, 0) { Column = 2, Size = WallBlockSize.L, Tags = ["prod"], Title = "Top CPU" },
                new(WallBlockKind.Chart, 0, 0, 8, 3, null, null, null, null, 2) { Column = 1, Window = WallWindow.Week }
            ];
            var saved = await DataAsync<WallDto>(await adminClient.PutAsJsonAsync("/api/walls/salle-noc",
                request with { Title = "Salle NOC 2", Blocks = columns, Pages = [new WallPageDto(3), new WallPageDto(2), new WallPageDto(4)] }, ApiFactory.Json));
            var read = await DataAsync<WallDto>(await adminClient.GetAsync("/api/walls/salle-noc"));
            Assert.Multiple(() =>
            {
                Assert.That(read.Pages?.Select(p => p.Columns), Is.EqualTo(new[] { 3, 4 }));
                Assert.That(read.Blocks.Select(b => (b.Kind, b.Page, b.Column, b.X, b.W, b.H)),
                    Is.EqualTo(new[] { (WallBlockKind.VmList, 0, 2, 11, 5, 4), (WallBlockKind.Chart, 1, 1, 4, 4, 3) }));
                Assert.That(read.Blocks[0].Tags, Is.EqualTo(new[] { "prod" }));
                Assert.That(read.Blocks[0].Title, Is.EqualTo("Top CPU"));
                Assert.That(read.Blocks[1].Window, Is.EqualTo(WallWindow.Week));
                Assert.That(saved.Pages, Has.Count.EqualTo(2));
            });
        }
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
