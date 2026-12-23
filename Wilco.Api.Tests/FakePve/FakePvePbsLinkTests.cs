using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wilco.FakePve;

namespace Wilco.Api.Tests.FakePve;

/// <summary>
///     Fake Proxmox linked to the fake PBS (FAKEPVE_PBS_URL), like the real one: the "pbs" storage reads its backups from the fake PBS and
///     writes there the ones it makes; a group deleted on the PBS disappears from the storage; fake PBS unreachable: the fake Proxmox's own list.
/// </summary>
[TestFixture]
public sealed class FakePvePbsLinkTests
{
    private const string PbsToken = "wilco@pbs!wilco";
    private const string Secret = "secret";

    private WebApplication? _Pbs;
    private WebApplication? _Pve;

    [TearDown]
    public async Task TearDown()
    {
        if (_Pve is not null)
            await _Pve.DisposeAsync();
        if (_Pbs is not null)
            await _Pbs.DisposeAsync();
    }

    private async Task<(FakePveState State, FakePbsLink Link, string Node)> StartAsync(bool pbsReachable = true)
    {
        _Pbs = FakePveApp.Build(new FakePveOptions
        {
            Mode = "pbs", ClusterName = "pbs-paris", TokenId = PbsToken, TokenSecret = Secret, Showcase = true, PbsNamespaces = ["pve-paris"]
        }, configure: builder => builder.WebHost.UseTestServer());
        await _Pbs.StartAsync();
        _Pve = FakePveApp.Build(new FakePveOptions
        {
            ClusterName = "pve-paris", NodePrefix = "pve-node", Seed = 1, Showcase = true, TokenSecret = Secret, TaskDuration = TimeSpan.FromMilliseconds(20),
            PbsUrl = "http://pbs-paris.test:8007"
        }, configure: builder =>
        {
            builder.WebHost.UseTestServer();
            builder.Services.AddHttpClient(FakePbsLink.ClientName).ConfigurePrimaryHttpMessageHandler(() =>
                pbsReachable ? _Pbs.GetTestServer().CreateHandler() : new UnreachableHandler());
        });
        await _Pve.StartAsync();
        var state = _Pve.Services.GetRequiredService<FakePveState>();
        var node = (string)state.Resources().First(r => Equals(r.GetValueOrDefault("vmid"), 101))["node"]!;
        return (state, _Pve.Services.GetRequiredService<FakePbsLink>(), node);
    }

    private static async Task<List<Dictionary<string, object?>>> ContentAsync(FakePbsLink link, string node, int vmId) =>
        (List<Dictionary<string, object?>>)await link.StorageContentAsync(node, "pbs", "backup", vmId, CancellationToken.None);

    private async Task<List<JsonElement>> PbsSnapshotsAsync(string id)
    {
        using var client = _Pbs!.GetTestServer().CreateClient();
        client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", $"PBSAPIToken={PbsToken}:{Secret}");
        var body = await client.GetFromJsonAsync<JsonElement>($"/api2/json/admin/datastore/backups/snapshots?ns=pve-paris&backup-type=vm&backup-id={id}");
        return [.. body.GetProperty("data").EnumerateArray()];
    }

    private static async Task<Dictionary<string, object?>> BackupDoneAsync(FakePbsLink link, string node, int vmId, int before)
    {
        for (var i = 0; i < 100; i++)
        {
            await Task.Delay(20);
            if ((await ContentAsync(link, node, vmId)) is { } content && content.Count > before)
                return content.MaxBy(b => (long)b["ctime"]!)!;
        }

        throw new AssertionException("la sauvegarde n'est jamais arrivée");
    }

    [Test]
    public async Task Backup_WhenPbsLinked_ShouldBeWrittenToThePbsAndReadBackFromIt()
    {
        var (state, link, node) = await StartAsync();
        var before = (await ContentAsync(link, node, 101)).Count;
        var pbsBefore = (await PbsSnapshotsAsync("101")).Count;

        state.Backup(node, 101, "pbs", "faite dans la démo", false);
        var made = await BackupDoneAsync(link, node, 101, before);
        var onPbs = await PbsSnapshotsAsync("101");

        Assert.Multiple(() =>
        {
            Assert.That(before, Is.EqualTo(pbsBefore), "au départ, les mêmes sauvegardes des deux côtés");
            Assert.That(onPbs, Has.Count.EqualTo(pbsBefore + 1), "la sauvegarde est arrivée au PBS");
            Assert.That(onPbs.Max(s => s.GetProperty("backup-time").GetInt64()), Is.EqualTo((long)made["ctime"]!));
            Assert.That(onPbs.Single(s => s.GetProperty("backup-time").GetInt64() == (long)made["ctime"]!).GetProperty("comment").GetString(),
                Is.EqualTo("faite dans la démo"));
            Assert.That((string)made["volid"]!, Does.StartWith("pbs:backup/vm/101/"));
            Assert.That(made["verification"], Is.Null, "pas encore vérifiée par le PBS");
        });
    }

    [Test]
    public async Task StorageContent_WhenGroupDeletedOnThePbs_ShouldNoLongerListItsBackups()
    {
        var (_, link, node) = await StartAsync();
        var before = await ContentAsync(link, node, 101);

        using var client = _Pbs!.GetTestServer().CreateClient();
        client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", $"PBSAPIToken={PbsToken}:{Secret}");
        using var deleted = await client.DeleteAsync("/api2/json/admin/datastore/backups/groups?ns=pve-paris&backup-type=vm&backup-id=101");
        var after = await ContentAsync(link, node, 101);

        Assert.Multiple(() =>
        {
            Assert.That(deleted.IsSuccessStatusCode, Is.True);
            Assert.That(before, Is.Not.Empty);
            Assert.That(after, Is.Empty, "« Supprimer aussi ses sauvegardes » : plus rien sur le stockage pbs");
        });
    }

    [Test]
    public async Task StorageContent_WhenPbsUnreachable_ShouldFallBackOnItsOwnList()
    {
        var (state, link, node) = await StartAsync(pbsReachable: false);
        var before = (await ContentAsync(link, node, 101)).Count;

        state.Backup(node, 101, "pbs", null, false);
        var made = await BackupDoneAsync(link, node, 101, before);

        Assert.Multiple(() =>
        {
            Assert.That(before, Is.EqualTo(11), "la liste propre du faux Proxmox");
            Assert.That((string)made["volid"]!, Does.StartWith("pbs:backup/vm/101/"));
        });
    }

    [Test]
    public void Demo_ShouldLinkEveryClusterToTheFakePbs()
    {
        var pbs = DemoCompose.Options(DemoCompose.Pbs);
        var urls = DemoCompose.Clusters.Select(s => DemoCompose.Options(s).PbsUrl).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(urls, Has.All.EqualTo($"http://{DemoCompose.Aliases(DemoCompose.Pbs).Single()}:8007"));
            Assert.That(DemoCompose.Environment(DemoCompose.Pbs)["ASPNETCORE_URLS"], Does.EndWith(":8007"));
            Assert.That(DemoCompose.Clusters.Select(s => DemoCompose.Options(s).TokenSecret), Has.All.EqualTo(pbs.TokenSecret), "même secret : le jeton bkp@pbs");
        });
    }

    private sealed class UnreachableHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("Connection refused (pbs-paris.test:8007)");
    }
}
