using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using Entities.Constants;
using Entities.Models;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>VM locked in a job (the step waits in yellow) and lock left without a task (unlocked through the SSH key), against the fake Proxmox.</summary>
[TestFixture]
public sealed class GuestLockIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await _Factory.InitializeFakePveAsync(seed: 1);
        _Client = _Factory.CreateClient();
        var poll = await _Client.PutAsJsonAsync($"/api/settings/{OperationsSettings.LockWaitPollSeconds.Key}", new SettingUpdateRequest { Value = "1" });
        Assert.That(poll.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        await _Client.ArmAsync(_Datacenter.Id);
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        foreach (var node in new[] { "pve-node-01", "pve-node-02", "pve-node-03" })
            Assert.That((await PostAsync<NodeSshTestDto>($"/api/node-ssh/test/{_Datacenter.Id}/{node}", new { })).Success, Is.True, node);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task BulkMigrate_WhenALockStayedOnTheVm_ShouldWaitInYellowUntilUnlockedThenMigrate()
    {
        var guest = await GetAsync<GuestDetailDto>($"/api/datacenters/{_Datacenter.Id}/guests/102");
        var target = new[] { "pve-node-01", "pve-node-02", "pve-node-03" }.First(n => n != guest.Summary.Node);
        _Factory.FakePveState.SetLock(102, "backup");

        var lockBefore = await GetAsync<GuestLockDto?>($"/api/datacenters/{_Datacenter.Id}/guests/102/lock");
        var started = await PostAsync<JobDto>("/api/guests/bulk-migrate",
            new BulkMigrateRequest { TargetNode = target, Targets = [new GuestTarget { DatacenterId = _Datacenter.Id, VmId = 102, Name = guest.Summary.Name }] });
        var waiting = await WaitAsync(started.Id, j => j.Steps.Any(s => s.Watch is not null));
        var unlocked = await _Client.PostAsync($"/api/datacenters/{_Datacenter.Id}/guests/102/unlock", null);
        var lockAfter = await GetAsync<GuestLockDto?>($"/api/datacenters/{_Datacenter.Id}/guests/102/lock");
        var job = await WaitAsync(started.Id, j => j.IsFinished);

        Assert.Multiple(() =>
        {
            Assert.That(lockBefore is { Stale: true, Holding: null, Lock: "backup" }, Is.True, "aucune tâche ne tient la VM : verrou resté");
            Assert.That(waiting.Steps.FirstOrDefault(s => s.Watch is not null)?.Watch?.Reason ?? "", Does.Contain("resté"),
                $"l'étape attend en jaune au lieu d'échouer : {string.Join(" | ", waiting.Steps.Select(s => s.Message))}");
            Assert.That(waiting.Steps.FirstOrDefault(s => s.Watch is not null)?.Watch?.StaleLock,
                Is.EqualTo(new JobWatchLockDto { DatacenterId = _Datacenter.Id, VmId = 102, Name = guest.Summary.Name }), "« Retirer le verrou » sur la carte d'attente");
            Assert.That(unlocked.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(lockAfter, Is.Null, "débloquée par la clé SSH");
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => s.Message)));
            Assert.That(job.Steps.Single().Message, Does.Contain("attente"), "le bilan garde la trace de l'attente");
        });
    }

    /// <summary>Proxmox stops answering for a moment during the wait: the step goes on waiting instead of failing.</summary>
    [Test]
    public async Task BulkMigrate_WhenProxmoxStopsAnsweringDuringTheWait_ShouldGoOnWaiting()
    {
        var guest = await GetAsync<GuestDetailDto>($"/api/datacenters/{_Datacenter.Id}/guests/107");
        var target = new[] { "pve-node-01", "pve-node-02", "pve-node-03" }.First(n => n != guest.Summary.Node);
        _Factory.FakePveState.SetLock(107, "backup");
        var started = await PostAsync<JobDto>("/api/guests/bulk-migrate",
            new BulkMigrateRequest { TargetNode = target, Targets = [new GuestTarget { DatacenterId = _Datacenter.Id, VmId = 107, Name = guest.Summary.Name }] });
        await WaitAsync(started.Id, j => j.Steps.Any(s => s.Watch is not null));

        _Factory.FakePveState.UnreadablePath = "/qemu/107/status/current";
        await Task.Delay(2500);
        _Factory.FakePveState.UnreadablePath = null;
        _Factory.FakePveState.SetLock(107, null);
        var job = await WaitAsync(started.Id, j => j.IsFinished);

        Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => s.Message)));
    }

    /// <summary>A line built from a reading older than the wait is not written over what changed during it.</summary>
    [Test]
    public async Task UpdateDisk_WhenTheDiskMovedDuringTheWait_ShouldNotWriteTheOldVolumeBack()
    {
        var node = (await GetAsync<GuestDetailDto>($"/api/datacenters/{_Datacenter.Id}/guests/108")).Summary.Node;
        var fake = _Factory.FakePveState.Guest(node, "qemu", 108);
        var disk = fake.Config.Keys.First(k => k is "scsi0" or "virtio0");
        var before = fake.Config[disk];
        var volume = before.Split(',')[0];
        _Factory.FakePveState.SetLock(108, "backup");
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/datacenters/{_Datacenter.Id}/guests/108/disks/edit")
        {
            Content = JsonContent.Create(new UpdateDiskRequest { Disk = disk, Cache = "writethrough", Backup = true }, options: ApiFactory.Json)
        };
        request.Headers.Add(ApiHeaders.QueueIfBusy, "1");
        using var answer = await _Client.SendAsync(request);
        var queued = (await answer.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json))!;
        Assert.That(queued.Data?.Job, Is.Not.Null, $"{(int)answer.StatusCode} {queued.Error?.Message}");
        // The queue reads the configuration once (identity), then the action reads it: busy again right after that, a move of the disk ends.
        const string Path = "/qemu/108/config";
        var reads = 0;
        _Factory.Network.Tamper(Path, uri =>
        {
            if (Interlocked.Increment(ref reads) == 2)
            {
                _Factory.FakePveState.SetLock(108, "disk");
                _ = Task.Run(async () =>
                {
                    await Task.Delay(2500);
                    fake.Config[disk] = before.Replace(volume, volume + "-deplace", StringComparison.Ordinal);
                    _Factory.FakePveState.SetLock(108, null);
                });
            }

            return null;
        });

        _Factory.FakePveState.SetLock(108, null);
        var job = await WaitAsync(queued.Data!.Job!.Id, j => j.IsFinished);
        _Factory.Network.Untamper(Path);
        var after = fake.Config[disk];
        fake.Config[disk] = before;

        Assert.Multiple(() =>
        {
            Assert.That(after, Does.StartWith(volume + "-deplace"), string.Join(" | ", job.Steps.Select(s => $"{s.Label} {s.State} {s.Message}")));
            Assert.That(job.State, Is.Not.EqualTo(JobState.Ok));
        });
    }

    [Test]
    public async Task Migrate_WhenTwoArriveAtOnce_ShouldRefuseTheSecondNamingTheMigrationInsteadOfProxmoxWords()
    {
        // Both passed the lock reading, the second received the raw Proxmox refusal "VM is locked (migrate)".
        var guest = await GetAsync<GuestDetailDto>($"/api/datacenters/{_Datacenter.Id}/guests/106");
        var targets = new[] { "pve-node-01", "pve-node-02", "pve-node-03" }.Where(n => n != guest.Summary.Node).ToList();

        var responses = await Task.WhenAll(targets.Select(target => _Client.PostAsJsonAsync($"/api/datacenters/{_Datacenter.Id}/guests/106/migrate",
            new MigrateRequest { TargetNode = target, Online = true }, ApiFactory.Json)));
        var answers = await Task.WhenAll(responses.Select(r => r.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json)));
        var refused = answers.Where(a => a?.Success == false).Select(a => a!.Error!.Message).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(answers.Count(a => a?.Success == true), Is.EqualTo(1), "une migration part");
            Assert.That(refused, Has.Count.EqualTo(1).And.All.Not.Contain("is locked").And.All.Contain("migration en cours"),
                "l'autre est refusée avec les mots de l'application");
        });
    }

    [Test]
    public async Task Unlock_WhenAMigrationHoldsTheVm_ShouldRefuseAndKeepTheLock()
    {
        var plan = await GetAsync<MigrationPlanDto>($"/api/datacenters/{_Datacenter.Id}/guests/103/migration-plan");
        await PostAsync<OperationResult>($"/api/datacenters/{_Datacenter.Id}/guests/103/migrate",
            new MigrateRequest { TargetNode = plan.Candidates.First(c => c is { Allowed: true, Fits: true }).Node });

        var held = await GetAsync<GuestLockDto?>($"/api/datacenters/{_Datacenter.Id}/guests/103/lock");
        var refused = await _Client.PostAsync($"/api/datacenters/{_Datacenter.Id}/guests/103/unlock", null);
        var body = await refused.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(held is { Stale: false, Holding: not null }, Is.True, "la migration tient la VM");
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body!.Error!.Message, Does.Contain("arrêtez-la"));
        });
    }

    [Test]
    public async Task Unlock_WhenTheNodeKeyWasNeverTried_ShouldAskToTryItFirst()
    {
        var guest = await GetAsync<GuestDetailDto>($"/api/datacenters/{_Datacenter.Id}/guests/104");
        var node = guest.Summary.Node;
        _Factory.FakePveState.SetLock(104, "backup");
        Assert.That((await _Client.DeleteAsync($"/api/node-ssh/hosts/{_Datacenter.Id}/{node}")).StatusCode, Is.EqualTo(HttpStatusCode.OK));

        var refused = await _Client.PostAsync($"/api/datacenters/{_Datacenter.Id}/guests/104/unlock", null);
        var body = await refused.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        var still = await GetAsync<GuestLockDto?>($"/api/datacenters/{_Datacenter.Id}/guests/104/lock");
        var tried = await PostAsync<NodeSshTestDto>($"/api/node-ssh/test/{_Datacenter.Id}/{node}", new { });
        var unlocked = await _Client.PostAsync($"/api/datacenters/{_Datacenter.Id}/guests/104/unlock", null);

        Assert.Multiple(() =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body!.Error!.Message, Does.Contain("Essayer"));
            Assert.That(still, Is.Not.Null, "verrou gardé");
            Assert.That(tried.Success, Is.True);
            Assert.That(unlocked.StatusCode, Is.EqualTo(HttpStatusCode.OK), "une fois essayée, la clé débloque");
        });
    }

    /// <summary>Between two tasks of a move, the VM keeps its lock without a task: the move holds it, nobody is told to unlock it.</summary>
    [Test]
    public async Task Lock_WhenTheVmIsMovingToAnotherDatacenter_ShouldNotBeSaidLeftBehind()
    {
        _Factory.FakePveState.SetLock(105, "migrate");
        var record = await _Factory.Services.GetRequiredService<IInventoryService>().GetDatacenterAsync(_Datacenter.Id, CancellationToken.None);
        var hold = new TaskCompletionSource();
        var job = await _Factory.Services.GetRequiredService<IJobRunner>().StartAsync("relocation", "Déménager", record, AppUser.System,
            [new JobStep("copie", async _ => { await hold.Task; return (string?)null; })], 1);
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
        {
            db.Relocations.Add(new RelocationRow
            {
                JobId = job.Id, UserId = "u", SourceId = _Datacenter.Id, SourceName = "A", VmId = 105, Name = "vm", Type = GuestType.Qemu, DestinationId = "dc2", DestinationName = "B",
                Mode = RelocationMode.Direct, State = RelocationState.Running, StartedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        }

        var moving = await GetAsync<GuestLockDto?>($"/api/datacenters/{_Datacenter.Id}/guests/105/lock");
        hold.SetResult();
        await WaitAsync(job.Id, j => j.IsFinished);
        var left = await GetAsync<GuestLockDto?>($"/api/datacenters/{_Datacenter.Id}/guests/105/lock");

        Assert.That((moving?.Lock, moving?.Stale, left?.Stale), Is.EqualTo(("migrate", false, true)), "once the job is over, the lock is left behind");
    }

    /// <summary>The API restarts: it no longer follows the task, the audit still says who launched it, on the page of the VM too.</summary>
    [Test]
    public async Task GuestTasks_WhenTheTaskIsNoLongerFollowed_ShouldKeepItsAuthorAndLabel()
    {
        var guest = (await GetAsync<GuestDetailDto>($"/api/datacenters/{_Datacenter.Id}/guests/106")).Summary;
        await PostAsync<OperationResult>($"/api/datacenters/{_Datacenter.Id}/guests/106/power", new PowerRequest { Action = guest.IsRunning ? PowerAction.Stop : PowerAction.Start });
        async Task<TaskDto> LastAsync() => (await GetAsync<List<TaskDto>>($"/api/datacenters/{_Datacenter.Id}/guests/106/tasks")).First(t => t.Type is "qmstop" or "qmstart");
        var before = await LastAsync();
        var tracker = _Factory.Services.GetRequiredService<ITaskTracker>();
        foreach (var name in new[] { "_Running", "_Finished" })
        {
            var memory = tracker.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(tracker)!;
            memory.GetType().GetMethod("Clear")!.Invoke(memory, null);
        }

        var after = await LastAsync();

        Assert.That(before.RequestedBy, Is.Not.Null.And.Not.Empty);
        Assert.That((after.Upid, after.RequestedBy, after.RequestedById, after.Description), Is.EqualTo((before.Upid, before.RequestedBy, before.RequestedById, before.Description)));
    }

    private async Task<JobDto> WaitAsync(string id, Func<JobDto, bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(90);
        JobDto? last = null;
        while (DateTime.UtcNow < deadline)
        {
            last = await GetAsync<JobDto>($"/api/jobs/{id}");
            if (done(last) || last.IsFinished)
                return last;
            await Task.Delay(200);
        }

        Assert.Fail($"Job {id} : {last?.State}, {string.Join(" | ", last?.Steps.Select(s => s.Message) ?? [])}");
        return last!;
    }

    [Test]
    public async Task MaintenancePreview_WhenALockStayedOnAVmOfTheNode_ShouldWarnAndClearOnceUnlockedWithHealth()
    {
        var guest = await GetAsync<GuestDetailDto>($"/api/datacenters/{_Datacenter.Id}/guests/101");
        var node = guest.Summary.Node;
        _Factory.FakePveState.SetLock(101, "backup");

        var before = await GetAsync<MaintenancePreviewDto>($"/api/datacenters/{_Datacenter.Id}/maintenance/{node}/preview");
        bool LockedInHealth(HealthReportDto report) => report.Findings.Any(f => f.Check == HealthCheckIds.VmLocked && f.Subject == "101");
        var healthBefore = await GetAsync<HealthReportDto>("/api/health?refresh=true");
        var unlocked = await _Client.PostAsync($"/api/datacenters/{_Datacenter.Id}/guests/101/unlock", null);
        var after = await GetAsync<MaintenancePreviewDto>($"/api/datacenters/{_Datacenter.Id}/maintenance/{node}/preview");
        // Health run again in the background by the lock removal (without "Run the checks again").
        var healthAfter = healthBefore;
        for (var i = 0; i < 100 && LockedInHealth(healthAfter); i++)
        {
            await Task.Delay(200);
            healthAfter = await GetAsync<HealthReportDto>("/api/health");
        }

        Assert.Multiple(() =>
        {
            Assert.That(before.StaleLocks.Select(l => (l.VmId, l.Lock)), Is.EquivalentTo(new[] { (101, "backup") }));
            Assert.That(before.Checks.Single(c => c.Code == "locks").Status, Is.EqualTo(MaintenanceCheckStatus.Warning));
            Assert.That(before.Checks.Single(c => c.Code == "locks").Message, Does.Contain($"{guest.Summary.Name} (101) « backup »"));
            Assert.That(before.Checks.Single(c => c.Code == "non-migratable").Message, Does.Not.Contain("Toutes les VM du nœud peuvent partir."),
                "plus de « tout part » avec un verrou resté");
            Assert.That(unlocked.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(after.StaleLocks, Is.Empty);
            Assert.That(after.Checks.Select(c => c.Code), Has.None.EqualTo("locks"));
            Assert.That(LockedInHealth(healthBefore), Is.True, "la Santé voit le verrou resté");
            Assert.That(LockedInHealth(healthAfter), Is.False, "point « verrouillée » retiré sans attendre la vérification planifiée");
        });
    }

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);

    private Task<T> PostAsync<T>(string url, object body) => _Client.PostDataAsync<T>(url, body);
}
