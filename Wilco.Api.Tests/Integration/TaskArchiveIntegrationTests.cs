using System.Globalization;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Task archive against the fake Proxmox (4 months of deep history on its nodes) and the fake PBS: full collection then without
///     duplicates, Tasks page and Tasks tab of a VM by slices to the end, migrated VM, reused VMID, deleted VM, retention.
/// </summary>
[TestFixture]
public sealed class TaskArchiveIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;
    private DatacenterDto _Pbs = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUpAsync()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Factory.FakePveState.SeedOldTasks(DateTimeOffset.UtcNow);
        _Client = _Factory.CreateClient();
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var response = await _Client.PostAsJsonAsync("/api/pbs", ApiFactory.FakePbsServer("PBS " + Guid.NewGuid().ToString("N")[..6]));
        _Pbs = (await response.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!.Data!;
        // Short slices: several calls per node during collection, several slices on screen.
        await SetAsync(TasksSettings.ArchivePageSize.Key, "50");
        await SetAsync(TasksSettings.QueryMaxTasks.Key, "100");
        await Collector().CollectAllAsync(CancellationToken.None);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDownAsync()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task CollectAll_WhenRunAgain_ShouldHaveKeptEveryFinishedTaskOfEveryNodeOnceAndReachedTheEnd()
    {
        var nodes = new[] { "pve-node-01", "pve-node-02", "pve-node-03" };
        var onProxmox = nodes.SelectMany(n => _Factory.FakePveState.Tasks(n, null, 100_000, source: "archive")).Select(t => (string)t["upid"]!).ToHashSet();
        var before = await ArchivedUpidsAsync(_Datacenter.Id);

        await Collector().CollectAllAsync(CancellationToken.None);
        var after = await ArchivedUpidsAsync(_Datacenter.Id);
        await using var db = await Contexts().CreateDbContextAsync();
        var cursors = await db.TaskArchiveCursors.AsNoTracking().Where(c => c.EndpointId == _Datacenter.Id).ToListAsync();

        Assert.Multiple(() =>
        {
            Assert.That(onProxmox, Has.Count.GreaterThan(500), "historique profond du faux Proxmox");
            Assert.That(before, Is.SupersetOf(onProxmox), "toutes les tâches terminées de chaque nœud, jusqu'à la plus ancienne");
            Assert.That(after, Has.Count.EqualTo(before.Count), "un second passage n'ajoute aucun doublon");
            Assert.That(cursors.Select(c => c.Node), Is.EquivalentTo(nodes));
            Assert.That(cursors, Has.All.Matches<TaskArchiveCursorRow>(c => c!.BackfillDone && c.Since != null));
        });
    }

    [Test]
    public async Task CollectAll_WhenAPbsServerIsDeclared_ShouldKeepItsFinishedTasksToo()
    {
        var archived = await ArchivedUpidsAsync(_Pbs.Id);

        Assert.That(archived, Is.Not.Empty.And.All.StartsWith("UPID:"), "les tâches finies du PBS sont gardées sous leur UPID");
    }

    [Test]
    public async Task GetPage_WhenTheArchiveGoesBackFurtherThanProxmoxRecentTasks_ShouldLoadTranchesDownToTheOldestWithoutDuplicate()
    {
        var archived = await ArchivedUpidsAsync(_Datacenter.Id);

        var pages = await AllPagesAsync(cursor => $"/api/tasks/page?datacenterId={_Datacenter.Id}{Older(cursor)}");
        var finished = pages.SelectMany(p => p.Tasks).Where(t => t.IsFinished).ToList();
        // "N failures in 24 h" of the dashboard counts like Health, archive included (not just the loaded slice).
        var failures = (await _Client.GetFromJsonAsync<ApiResponse<int>>("/api/tasks/failures?hours=720", ApiFactory.Json))!.Data;
        var since = DateTimeOffset.UtcNow.AddHours(-720);
        var errors = finished.Count(t => t.State == TaskState.Error && (t.EndedAt ?? t.StartedAt) >= since);

        Assert.Multiple(() =>
        {
            Assert.That(failures, Is.GreaterThanOrEqualTo(errors));
            Assert.That(pages, Has.Count.GreaterThan(3), "plusieurs tranches de 100");
            Assert.That(pages.Take(pages.Count - 1).Select(p => p.Tasks.Count(t => t.IsFinished)), Has.All.EqualTo(100));
            Assert.That(finished.Select(t => t.Upid), Is.Unique);
            Assert.That(finished.Select(t => t.Upid), Is.SupersetOf(archived), "jusqu'à la plus ancienne gardée");
            Assert.That(finished.Select(t => t.StartedAt), Is.Ordered.Descending);
        });
    }

    [Test]
    public async Task GetGuestPage_WhenTheVmMigratedFromAnotherNode_ShouldShowItsTasksFromBothNodes()
    {
        var vmId = await MigratedVmAsync();

        var pages = await AllPagesAsync(cursor => $"/api/tasks/guests/{_Datacenter.Id}/{vmId}?x=1{Older(cursor)}");
        var tasks = pages.SelectMany(p => p.Tasks).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(tasks.Select(t => t.Node).Distinct().Count(), Is.GreaterThanOrEqualTo(2), "celles d'avant la migration, sur l'autre nœud");
            Assert.That(tasks, Has.All.Matches<TaskDto>(t => t!.TargetId == vmId.ToString(CultureInfo.InvariantCulture)));
            Assert.That(tasks.Select(t => t.Upid), Is.Unique);
            Assert.That(tasks.Any(t => t.Type == "qmigrate"), Is.True);
        });
    }

    [Test]
    public async Task GuestPages_WhenTheVmIdBelongedToAnOlderDeletedVm_ShouldKeepItsTasksOnTheDeletedVmOnly()
    {
        var vmId = await MigratedVmAsync();
        var id = vmId.ToString(CultureInfo.InvariantCulture);
        var at = DateTimeOffset.UtcNow.AddDays(-200);
        await using (var db = await Contexts().CreateDbContextAsync())
        {
            db.ArchivedTasks.AddRange(
                Row($"UPID:pve-node-01:0000A001:00000001:{at.ToUnixTimeSeconds():X8}:qmstart:{id}:root@pam:", "qmstart", vmId, at, "ancienne-vm"),
                Row($"UPID:pve-node-01:0000A002:00000002:{at.AddDays(1).ToUnixTimeSeconds():X8}:qmdestroy:{id}:root@pam:", "qmdestroy", vmId, at.AddDays(1), "ancienne-vm"));
            await db.SaveChangesAsync();
        }

        var current = (await AllPagesAsync(cursor => $"/api/tasks/guests/{_Datacenter.Id}/{vmId}?x=1{Older(cursor)}")).SelectMany(p => p.Tasks).ToList();
        var gone = (await AllPagesAsync(cursor => $"/api/tasks/guests/{_Datacenter.Id}/{vmId}/gone?x=1{Older(cursor)}")).SelectMany(p => p.Tasks).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(current.Select(t => t.TargetName), Has.None.EqualTo("ancienne-vm"), "pas les tâches de l'ancienne VM du même VMID");
            Assert.That(current, Is.Not.Empty);
            Assert.That(gone.Select(t => t.Type), Is.EquivalentTo(new[] { "qmstart", "qmdestroy" }), "la VM supprimée : sa vie, jusqu'à sa suppression");
            Assert.That(gone.Select(t => t.TargetName), Has.All.EqualTo("ancienne-vm"), "nom au moment de la tâche");
        });
    }

    [Test]
    public async Task CollectAll_WhenARetentionIsSet_ShouldPurgeOlderTasksAndKeepEverythingByDefault()
    {
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync();
        factory.FakePveState.SeedOldTasks(DateTimeOffset.UtcNow);
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var collector = factory.Services.GetRequiredService<ITaskArchiveCollector>();
        var contexts = factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();

        await collector.CollectAllAsync(CancellationToken.None);
        DateTimeOffset oldestByDefault;
        await using (var db = await contexts.CreateDbContextAsync())
            oldestByDefault = await db.ArchivedTasks.Where(t => t.EndpointId == dc.Id).MinAsync(t => t.StartedAt);
        using var saved = await client.PutAsJsonAsync($"/api/settings/{TasksSettings.ArchiveDays.Key}", new SettingUpdateRequest { Value = "30" });
        await collector.CollectAllAsync(CancellationToken.None);
        DateTimeOffset oldestAfter;
        await using (var db = await contexts.CreateDbContextAsync())
            oldestAfter = await db.ArchivedTasks.Where(t => t.EndpointId == dc.Id).MinAsync(t => t.StartedAt);

        Assert.Multiple(() =>
        {
            Assert.That(saved.IsSuccessStatusCode, Is.True);
            Assert.That(oldestByDefault, Is.LessThan(DateTimeOffset.UtcNow.AddDays(-100)), "0 par défaut : tout est gardé");
            Assert.That(oldestAfter, Is.GreaterThan(DateTimeOffset.UtcNow.AddDays(-30).AddMinutes(-5)), "30 jours : les plus anciennes retirées");
        });
    }

    private ITaskArchiveCollector Collector() => _Factory.Services.GetRequiredService<ITaskArchiveCollector>();

    private IDbContextFactory<WilcoDbContext> Contexts() => _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();

    private async Task SetAsync(string key, string value)
    {
        using var response = await _Client.PutAsJsonAsync($"/api/settings/{key}", new SettingUpdateRequest { Value = value });
        Assert.That(response.IsSuccessStatusCode, Is.True, key);
    }

    private async Task<HashSet<string>> ArchivedUpidsAsync(string endpointId)
    {
        await using var db = await Contexts().CreateDbContextAsync();
        return (await db.ArchivedTasks.AsNoTracking().Where(t => t.EndpointId == endpointId).Select(t => t.Upid).ToListAsync()).ToHashSet();
    }

    /// <summary>An existing VM migrated according to the deep history (qmigrate kept by the archive).</summary>
    private async Task<int> MigratedVmAsync()
    {
        await using var db = await Contexts().CreateDbContextAsync();
        var vmId = await db.ArchivedTasks.AsNoTracking().Where(t => t.EndpointId == _Datacenter.Id && t.Type == "qmigrate" && t.VmId != null)
            .OrderBy(t => t.VmId).Select(t => t.VmId).FirstAsync();
        return vmId!.Value;
    }

    private async Task<List<TaskPageDto>> AllPagesAsync(Func<TaskCursor?, string> url)
    {
        var pages = new List<TaskPageDto>();
        TaskCursor? cursor = null;
        do
        {
            var body = (await _Client.GetFromJsonAsync<ApiResponse<TaskPageDto>>(url(cursor), ApiFactory.Json))!;
            Assert.That(body.Success, Is.True, body.Error?.Message);
            pages.Add(body.Data!);
            cursor = body.Data!.Older;
        } while (cursor is not null && pages.Count < 100);

        return pages;
    }

    private static string Older(TaskCursor? cursor) =>
        cursor is null ? "" : $"&before={cursor.Before.ToString(CultureInfo.InvariantCulture)}&upid={Uri.EscapeDataString(cursor.Upid)}";

    private ArchivedTaskRow Row(string upid, string type, int vmId, DateTimeOffset at, string name) => new()
    {
        EndpointId = _Datacenter.Id, Upid = upid, Node = "pve-node-01", Type = type, TargetId = vmId.ToString(CultureInfo.InvariantCulture), VmId = vmId,
        TargetName = name, ProxmoxUser = "root@pam", StartedAt = at, EndedAt = at.AddSeconds(5), State = TaskState.Ok, ExitStatus = "OK"
    };
}
