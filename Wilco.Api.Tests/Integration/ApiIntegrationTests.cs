using System.Net;
using System.Net.Http.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Settings;

namespace Wilco.Api.Tests.Integration;

[TestFixture]
public sealed class ApiIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task CreateDatacenter_WhenReachable_ShouldPersistWithoutReturningSecret()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);

        var raw = await _Client.GetStringAsync($"/api/datacenters/{dc.Id}");
        Assert.Multiple(() =>
        {
            Assert.That(dc.HasTokenSecret, Is.True);
            Assert.That(dc.Arming.IsArmed, Is.False, "un datacenter de production démarre verrouillé");
            Assert.That(raw, Does.Not.Contain(ApiFactory.FakeSecret));
        });
    }

    [Test]
    public async Task CreateDatacenter_WhenWrongSecret_ShouldRefuseWithProxmoxMessage()
    {
        var response = await _Client.PostAsJsonAsync("/api/datacenters", ApiFactory.FakeDatacenter("Mauvais secret", secret: "wrong"));
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(body!.Error!.Message, Does.Contain("jeton"));
        });
    }

    [Test]
    public async Task CreateDatacenter_WhenBodyMalformed_ShouldAnswerApiResponseValidationError()
    {
        using var content = new StringContent("""{"name": 42, "apiUrl": [}""", System.Text.Encoding.UTF8, "application/json");
        var response = await _Client.PostAsync("/api/datacenters", content);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(body!.Success, Is.False);
            Assert.That(body.Error!.Code, Is.EqualTo(ApiErrorCodes.ValidationError));
        });
    }

    [Test]
    public async Task Dashboard_ShouldAggregateNodesAndGuestsOfFakeCluster()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);

        var body = await _Client.GetFromJsonAsync<ApiResponse<DashboardDto>>($"/api/dashboard?datacenterId={dc.Id}", ApiFactory.Json);
        var dashboard = body!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(dashboard.Datacenters.Single().Reachable, Is.True);
            Assert.That(dashboard.Datacenters.Single().ClusterName, Is.EqualTo("pve-test"));
            Assert.That(dashboard.Nodes, Has.Count.EqualTo(3));
            Assert.That(dashboard.Nodes.All(n => n.Ip is not null), Is.True);
            Assert.That(dashboard.Guests.Count(g => g.Type == GuestType.Lxc), Is.EqualTo(3));
            Assert.That(dashboard.Totals.GuestsRunning, Is.EqualTo(dashboard.Guests.Count(g => g.IsRunning)));
        });
    }

    [Test]
    public async Task Power_WhenProductionNotArmed_ShouldBeLockedAndAudited()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);

        // VM 111: stopped, and no other test starts it (the fake cluster is shared by the fixture).
        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/guests/111/power", new PowerRequest { Action = PowerAction.Start });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(body!.Error!.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
        });

        var audit = await _Client.GetFromJsonAsync<ApiResponse<AuditPage>>($"/api/audit?datacenterId={dc.Id}&action=Start", ApiFactory.Json);
        Assert.That(audit!.Data!.Items.Any(e => e is { Success: false, EntityId: "111" }), Is.True);
    }

    [Test]
    public async Task Power_WhenArmed_ShouldLaunchTaskTrackItToOkAndUpdateInventory()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);
        await _Client.ArmAsync(dc.Id);

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/guests/107/power", new PowerRequest { Action = PowerAction.Start });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        var upid = body.Data!.Upid!;
        Assert.That(upid, Does.StartWith("UPID:"));

        var task = await WaitForTaskAsync(upid);
        Assert.That(task.State, Is.EqualTo(TaskState.Ok));

        var guest = await _Client.GetFromJsonAsync<ApiResponse<GuestDetailDto>>($"/api/datacenters/{dc.Id}/guests/107", ApiFactory.Json);
        Assert.Multiple(() =>
        {
            Assert.That(guest!.Data!.Summary.Status, Is.EqualTo("running"));
            Assert.That(guest.Data.AllowedActions, Does.Contain(PowerAction.Shutdown));
        });

        var audit = await _Client.GetFromJsonAsync<ApiResponse<AuditPage>>($"/api/audit?datacenterId={dc.Id}&action=Start", ApiFactory.Json);
        Assert.That(audit!.Data!.Items.Single(e => e.Upid == upid).TaskStatus, Is.EqualTo("OK"));
    }

    [Test]
    public async Task BulkPower_WhenTargetsInTwoDatacenters_ShouldRunEachUnderItsOwnLock()
    {
        // Inventory, "All": a single grouped request, each VM under its datacenter's lock. The two datacenters are the
        // same fake cluster: two distinct VMs, otherwise the reboot started on the test side occupies the VM and production says it is busy
        // (409) before getting to the lock, depending on the order of the two parallel requests.
        var test = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var production = await ApiFactory.CreateDatacenterAsync(_Client);
        var request = new BulkPowerRequest
        {
            Action = PowerAction.Reboot,
            Targets = [await ApiFactory.TargetAsync(_Client, test.Id, 100), await ApiFactory.TargetAsync(_Client, production.Id, 108)]
        };

        var response = await _Client.PostAsJsonAsync("/api/guests/bulk-power", request);
        var items = (await response.Content.ReadFromJsonAsync<ApiResponse<BulkPowerResult>>(ApiFactory.Json))!.Data!.Items;
        var done = items.Single(i => i.DatacenterId == test.Id);

        Assert.Multiple(() =>
        {
            Assert.That(done.Success, Is.True, done.Error?.Message);
            Assert.That(items.Single(i => i.DatacenterId == production.Id).Error?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked), "production non armée");
        });
        Assert.That((await WaitForTaskAsync(done.Upid!)).State, Is.EqualTo(TaskState.Ok));
    }

    [Test]
    public async Task Power_WhenActionImpossible_ShouldReturnInvalidState()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/guests/100/power", new PowerRequest { Action = PowerAction.Start });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body!.Error!.Code, Is.EqualTo(ApiErrorCodes.InvalidState));
        });
    }

    [Test]
    public async Task MigrationPlan_WhenDiskOnNodeLocalStorage_ShouldOfferTargetStoragesOfEachNode()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);

        // VM 100: disk on zfs-fast, present on the first node only (like zfs_local in the scripts); the other nodes have
        // local-lvm and ceph-vm, the last one also has its own zfs-nvme.
        var body = await _Client.GetFromJsonAsync<ApiResponse<MigrationPlanDto>>($"/api/datacenters/{dc.Id}/guests/100/migration-plan", ApiFactory.Json);
        var plan = body!.Data!;
        var last = plan.Candidates.Single(c => c.Node.EndsWith("-03", StringComparison.Ordinal));

        Assert.Multiple(() =>
        {
            Assert.That(plan.Candidates, Has.Count.EqualTo(2));
            Assert.That(plan.Candidates.All(c => c.Allowed), Is.True, "un stockage cible possible leve le refus « stockage indisponible »");
            Assert.That(plan.LocalDisks, Is.Not.Empty);
            Assert.That(last.TargetStorages, Does.Contain("zfs-nvme").And.Contain("local-lvm").And.Contain("ceph-vm"));
            Assert.That(last.DefaultTargetStorage, Is.EqualTo(last.TargetStorages[0]), "le plus libre, choisi d'office");
        });

        var refused = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/guests/100/migrate",
            new MigrateRequest { TargetNode = last.Node, TargetStorage = "zfs-fast" });
        Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "zfs-fast n'existe pas sur la cible");
        // Nothing chosen (Health "Set up" window included): never a storage by default, refusal that asks for one.
        var unchosen = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/guests/100/migrate", new MigrateRequest { TargetNode = last.Node });
        Assert.That(unchosen.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "stockage d'arrivée pas choisi");

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/guests/100/migrate",
            new MigrateRequest { TargetNode = last.Node, TargetStorage = "zfs-nvme" });
        var result = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        Assert.That(result!.Success, Is.True, result.Error?.Message);
        Assert.That((await WaitForTaskAsync(result.Data!.Upid!)).State, Is.EqualTo(TaskState.Ok));

        var guest = (await _Client.GetFromJsonAsync<ApiResponse<GuestDetailDto>>($"/api/datacenters/{dc.Id}/guests/100", ApiFactory.Json))!.Data!;
        Assert.Multiple(() =>
        {
            Assert.That(guest.Summary.Node, Is.EqualTo(last.Node));
            Assert.That(guest.Disks.Where(d => !d.IsCdrom).Select(d => d.Storage), Has.All.EqualTo("zfs-nvme"));
        });
    }

    [Test]
    public async Task Migrate_WhenSharedStorage_ShouldMoveGuestToRecommendedNode()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var plan = (await _Client.GetFromJsonAsync<ApiResponse<MigrationPlanDto>>($"/api/datacenters/{dc.Id}/guests/101/migration-plan",
            ApiFactory.Json))!.Data!;
        var target = plan.Candidates.Single(c => c.Recommended).Node;

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/guests/101/migrate", new MigrateRequest { TargetNode = target });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        Assert.That((await WaitForTaskAsync(body.Data!.Upid!)).State, Is.EqualTo(TaskState.Ok));

        var guest = await _Client.GetFromJsonAsync<ApiResponse<GuestDetailDto>>($"/api/datacenters/{dc.Id}/guests/101", ApiFactory.Json);
        Assert.That(guest!.Data!.Summary.Node, Is.EqualTo(target));
    }

    [Test]
    public async Task MigrateAndMoveDisks_WhenDiskIsShared_ShouldMigrateThenMoveItOnTheTarget()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var guests = $"/api/datacenters/{dc.Id}/guests/103";
        var plan = (await _Client.GetFromJsonAsync<ApiResponse<MigrationPlanDto>>($"{guests}/migration-plan", ApiFactory.Json))!.Data!;
        var candidate = plan.Candidates.Single(c => c.Recommended);
        var disk = (await _Client.GetFromJsonAsync<ApiResponse<GuestDetailDto>>(guests, ApiFactory.Json))!.Data!.Disks.First(d => d.Movable);
        var local = candidate.StorageChoices.First(s => !s.Shared && s.Storage != disk.Storage).Storage;

        var response = await _Client.PostAsJsonAsync($"{guests}/migrate-and-move-disks", new MigrateRequest
        {
            TargetNode = candidate.Node, MovesAfter = [new DiskMoveItem { Disk = disk.Key, TargetStorage = local }]
        });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        var deadline = DateTime.UtcNow.AddSeconds(60);
        var job = body.Data!;
        while (!job.IsFinished && DateTime.UtcNow < deadline)
        {
            await Task.Delay(150);
            job = (await _Client.GetFromJsonAsync<ApiResponse<JobDto>>($"/api/jobs/{job.Id}", ApiFactory.Json))!.Data!;
        }

        var guest = (await _Client.GetFromJsonAsync<ApiResponse<GuestDetailDto>>(guests, ApiFactory.Json))!.Data!;
        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.EqualTo(JobState.Ok), job.Steps.LastOrDefault(s => s.Message is not null)?.Message);
            Assert.That(guest.Summary.Node, Is.EqualTo(candidate.Node));
            Assert.That(guest.Disks.Single(d => d.Key == disk.Key).Storage, Is.EqualTo(local));
        });
    }

    [Test]
    public async Task MigrateAndMoveDisks_WhenTheVmUsesALocalDevice_ShouldRefuseBeforeDeletingAnySnapshot()
    {
        // VM 114: local PCI device, hence not migratable. The job must not delete its snapshots (irreversible) then see the migration refused.
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var guests = $"/api/datacenters/{dc.Id}/guests/114";
        using var created = await _Client.PostAsJsonAsync($"{guests}/snapshots", new SnapshotCreateRequest { Name = "avant-maj" });
        Assert.That(created.IsSuccessStatusCode, Is.True);
        await Task.Delay(800);
        var plan = (await _Client.GetFromJsonAsync<ApiResponse<MigrationPlanDto>>($"{guests}/migration-plan", ApiFactory.Json))!.Data!;

        var response = await _Client.PostAsJsonAsync($"{guests}/migrate-and-move-disks",
            new MigrateRequest { TargetNode = plan.Candidates[0].Node, DeleteSnapshots = ["avant-maj"] });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        await Task.Delay(800);

        var snapshots = (await _Client.GetFromJsonAsync<ApiResponse<IReadOnlyList<SnapshotDto>>>($"{guests}/snapshots", ApiFactory.Json))!.Data!;
        Assert.Multiple(() =>
        {
            Assert.That(body!.Success, Is.False, "refusé avant de lancer le job");
            Assert.That(snapshots.Select(s => s.Name), Does.Contain("avant-maj"), "snapshot conservé");
        });
    }

    [Test]
    public async Task Snapshot_WhenAMigrationLocksTheVm_ShouldAskThenWaitInAJobOnlyOnceThenRunItself()
    {
        // Its own fake Proxmox, long migration (3 s by default): it still holds the VM when the three requests arrive, even under the
        // load of the full suite; VM 103 has not already moved (the other tests of the class migrate it).
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync(o => o with { CopyDuration = TimeSpan.FromSeconds(15) });
        using var client = factory.CreateClient();
        using var poll = await client.PutAsJsonAsync($"/api/settings/{OperationsSettings.LockWaitPollSeconds.Key}",
            new SettingUpdateRequest { Value = "1" }, ApiFactory.Json);
        Assert.That(poll.IsSuccessStatusCode, Is.True);
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var plan = (await client.GetFromJsonAsync<ApiResponse<MigrationPlanDto>>($"/api/datacenters/{dc.Id}/guests/103/migration-plan",
            ApiFactory.Json))!.Data!;
        var migrate = await client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/guests/103/migrate",
            new MigrateRequest { TargetNode = plan.Candidates.First(c => c is { Allowed: true, Fits: true }).Node });
        var started = await migrate.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        Assert.That(started!.Success, Is.True, started.Error?.Message);

        // Without the person's approval: the VM says what it is running, nothing is queued.
        var asked = await client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/guests/103/snapshots", new SnapshotCreateRequest { Name = "pendant" });
        var question = await asked.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        Assert.That(question!.Error?.Code, Is.EqualTo(ApiErrorCodes.GuestBusy), question.Error?.Message);

        using var queued = new HttpRequestMessage(HttpMethod.Post, $"/api/datacenters/{dc.Id}/guests/103/snapshots")
        {
            Content = JsonContent.Create(new SnapshotCreateRequest { Name = "pendant" })
        };
        queued.Headers.Add(ApiHeaders.QueueIfBusy, "1");
        var waiting = await client.SendAsync(queued);
        var body = await waiting.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        Assert.Multiple(() =>
        {
            Assert.That(waiting.StatusCode, Is.EqualTo(HttpStatusCode.OK), body?.Error?.Message);
            Assert.That(body!.Data!.Job, Is.Not.Null, "mise en attente dans un job");
            Assert.That(body.Data.Waiting, Does.StartWith("VM occupée (migration en cours"));
        });

        // A single pending operation per VM.
        using var second = new HttpRequestMessage(HttpMethod.Post, $"/api/datacenters/{dc.Id}/guests/103/snapshots")
        {
            Content = JsonContent.Create(new SnapshotCreateRequest { Name = "encore" })
        };
        second.Headers.Add(ApiHeaders.QueueIfBusy, "1");
        var refused = await (await client.SendAsync(second)).Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        Assert.That(refused!.Error?.Code, Is.EqualTo(ApiErrorCodes.Conflict), refused.Error?.Message);

        var job = body!.Data!.Job!;
        for (var i = 0; i < 240 && !job.IsFinished; i++)
        {
            await Task.Delay(500);
            job = (await client.GetFromJsonAsync<ApiResponse<JobDto>>($"/api/jobs/{job.Id}", ApiFactory.Json))!.Data!;
        }

        var snapshots = (await client.GetFromJsonAsync<ApiResponse<IReadOnlyList<SnapshotDto>>>($"/api/datacenters/{dc.Id}/guests/103/snapshots",
            ApiFactory.Json))!.Data!;
        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.EqualTo(JobState.Ok), job.Steps.LastOrDefault(s => s.Message is not null)?.Message);
            Assert.That(job.Tool, Is.EqualTo(ToolIds.LockWait));
            Assert.That(snapshots.Select(s => s.Name), Does.Contain("pendant"), "le snapshot part seul une fois la migration finie");
        });
    }

    [Test]
    public async Task Snapshot_WhenTwoDesksQueueOnABusyVmAtTheSameTime_ShouldKeepOnlyOneWaiting()
    {
        // Its own fake Proxmox: VM 103 has not moved yet (the other tests of the class migrate it); long migration, so that it
        // still holds the VM when the three requests arrive, even under the load of the full suite.
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync(o => o with { TaskDuration = TimeSpan.FromSeconds(15) });
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var plan = (await client.GetFromJsonAsync<ApiResponse<MigrationPlanDto>>($"/api/datacenters/{dc.Id}/guests/103/migration-plan",
            ApiFactory.Json))!.Data!;
        var migrate = await client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/guests/103/migrate",
            new MigrateRequest { TargetNode = plan.Candidates.First(c => c is { Allowed: true, Fits: true }).Node });
        var started = (await migrate.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json))!;
        Assert.That(started.Success, Is.True, started.Error?.Message);

        async Task<ApiResponse<OperationResult>> QueueAsync(string name)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/datacenters/{dc.Id}/guests/103/snapshots")
            {
                Content = JsonContent.Create(new SnapshotCreateRequest { Name = name })
            };
            request.Headers.Add(ApiHeaders.QueueIfBusy, "1");
            return (await (await client.SendAsync(request)).Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json))!;
        }

        var answers = await Task.WhenAll(QueueAsync("poste-a"), QueueAsync("poste-b"), QueueAsync("poste-c"));

        Assert.Multiple(() =>
        {
            Assert.That(answers.Count(a => a.Data?.Job is not null), Is.EqualTo(1), "une seule action en attente sur la VM, même au même instant");
            Assert.That(answers.Count(a => a.Error?.Code == ApiErrorCodes.Conflict), Is.EqualTo(2), "les autres refusées : une action attend déjà");
        });
    }

    [Test]
    public async Task SnapshotRollback_WhenConfirmationMissing_ShouldRefuse()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/guests/101/snapshots/avant-maj/rollback",
            new SnapshotRollbackRequest { ConfirmName = "pas-le-bon-nom" });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);

        Assert.That(body!.Error!.Code, Is.EqualTo(ApiErrorCodes.ConfirmationRequired));
    }

    [Test]
    public async Task Snapshot_CreateThenList_ShouldAppearAfterTask()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/guests/102/snapshots",
            new SnapshotCreateRequest { Name = "test-snap", Description = "Test d'intégration" });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        await WaitForTaskAsync(body.Data!.Upid!);

        var snapshots = await _Client.GetFromJsonAsync<ApiResponse<IReadOnlyList<SnapshotDto>>>($"/api/datacenters/{dc.Id}/guests/102/snapshots",
            ApiFactory.Json);
        Assert.That(snapshots!.Data!.Select(s => s.Name), Does.Contain("test-snap"));
    }

    /// <summary>The window still shows a snapshot that was deleted and taken again under its name: the new one is neither gone back to nor deleted.</summary>
    [Test]
    public async Task Snapshot_WhenAnotherOneHasItsNameSince_ShouldRefuseUntilItIsTheOneShown()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var path = $"/api/datacenters/{dc.Id}/guests/102/snapshots";
        using var taken = await _Client.PostAsJsonAsync(path, new SnapshotCreateRequest { Name = "same-name" });
        await WaitForTaskAsync((await taken.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json))!.Data!.Upid!);
        var guest = (await _Client.GetFromJsonAsync<ApiResponse<GuestDetailDto>>($"/api/datacenters/{dc.Id}/guests/102", ApiFactory.Json))!.Data!.Summary;
        var now = (await _Client.GetFromJsonAsync<ApiResponse<IReadOnlyList<SnapshotDto>>>(path, ApiFactory.Json))!.Data!.Single(s => s.Name == "same-name").Created!.Value;
        string Delete(DateTimeOffset at) => $"{path}/same-name?confirmName={Uri.EscapeDataString(guest.Name)}&created={Uri.EscapeDataString($"{at:O}")}";

        using var back = await _Client.PostAsJsonAsync($"{path}/same-name/rollback", new SnapshotRollbackRequest { ConfirmName = guest.Name, Created = now.AddDays(-1) });
        using var other = await _Client.DeleteAsync(Delete(now.AddDays(-1)));
        using var shown = await _Client.DeleteAsync(Delete(now));

        Assert.Multiple(() =>
        {
            Assert.That(back.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(other.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(shown.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    /// <summary>On production nobody armed: a backup only copies, and never asks for the arming (<c>ArmingExemptions.GuestBackup</c>).</summary>
    [TestCase(DatacenterProtection.Test)]
    [TestCase(DatacenterProtection.Production)]
    public async Task Backup_WithoutArming_ShouldListStoragesAndCreateArchive(DatacenterProtection protection)
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, protection);
        var before = (await _Client.GetFromJsonAsync<ApiResponse<GuestBackupsDto>>($"/api/datacenters/{dc.Id}/guests/103/backups", ApiFactory.Json))!.Data!;
        Assert.That(before.Storages.Select(s => s.Storage), Does.Contain("nfs-backup"));

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/guests/103/backups", new BackupRequest { Storage = "nfs-backup" });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        await WaitForTaskAsync(body.Data!.Upid!);

        var after = (await _Client.GetFromJsonAsync<ApiResponse<GuestBackupsDto>>($"/api/datacenters/{dc.Id}/guests/103/backups", ApiFactory.Json))!.Data!;
        Assert.That(after.Backups.Count(b => b.Storage == "nfs-backup"), Is.EqualTo(before.Backups.Count(b => b.Storage == "nfs-backup") + 1));
    }

    [Test]
    public async Task Ha_AddThenRemove_ShouldBeReflectedInOverview()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);

        var add = await _Client.PutAsJsonAsync($"/api/datacenters/{dc.Id}/guests/102/ha", new HaRequest { State = HaRequestedState.Started });
        Assert.That(add.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var overview = await _Client.GetFromJsonAsync<ApiResponse<DatacenterOverviewDto>>($"/api/datacenters/{dc.Id}/overview", ApiFactory.Json);
        Assert.That(overview!.Data!.HaResources.Select(h => h.Sid), Does.Contain("vm:102"));

        var remove = await _Client.DeleteAsync($"/api/datacenters/{dc.Id}/guests/102/ha");
        Assert.That(remove.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    /// <summary>Name shown for this VM: what stops it or removes a safeguard asks for it.</summary>
    private async Task<string> GuestNameAsync(string datacenterId, int vmId) =>
        (await _Client.GetFromJsonAsync<ApiResponse<GuestDetailDto>>($"/api/datacenters/{datacenterId}/guests/{vmId}", ApiFactory.Json))!.Data!.Summary.Name;

    [Test]
    public async Task BulkHa_WhenIgnoredThenRemoved_ShouldKeepOrDropTheResourceAndRefuseVmsOutsideHa()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        GuestTarget Vm(int vmId) => new() { DatacenterId = dc.Id, VmId = vmId };

        var ignored = await _Client.PostAsJsonAsync("/api/guests/bulk-ha", new BulkHaRequest { Action = BulkHaAction.Ignored, Targets = [Vm(101), Vm(102)] }, ApiFactory.Json);
        var ignoredBody = (await ignored.Content.ReadFromJsonAsync<ApiResponse<BulkPowerResult>>(ApiFactory.Json))!.Data!;
        var afterIgnored = (await _Client.GetFromJsonAsync<ApiResponse<DatacenterOverviewDto>>($"/api/datacenters/{dc.Id}/overview", ApiFactory.Json))!.Data!;
        var removed = await _Client.PostAsJsonAsync("/api/guests/bulk-ha",
            new BulkHaRequest { Action = BulkHaAction.Remove, Targets = [Vm(105) with { Name = await GuestNameAsync(dc.Id, 105) }] }, ApiFactory.Json);
        var removedBody = (await removed.Content.ReadFromJsonAsync<ApiResponse<BulkPowerResult>>(ApiFactory.Json))!.Data!;
        var afterRemoved = (await _Client.GetFromJsonAsync<ApiResponse<DatacenterOverviewDto>>($"/api/datacenters/{dc.Id}/overview", ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(ignoredBody.Items.Single(i => i.VmId == 101).Success, Is.True, ignoredBody.Items.Single(i => i.VmId == 101).Error?.Message);
            Assert.That(ignoredBody.Items.Single(i => i.VmId == 102).Success, Is.False, "hors HA : refusée, jamais ajoutée");
            Assert.That(afterIgnored.HaResources.Single(h => h.Sid == "vm:101").State, Is.EqualTo("ignored"));
            Assert.That(afterIgnored.HaResources.Single(h => h.Sid == "vm:101").Group, Is.EqualTo("prod"), "groupe gardé");
            Assert.That(afterIgnored.HaResources.Select(h => h.Sid), Does.Not.Contain("vm:102"));
            Assert.That(removedBody.Succeeded, Is.EqualTo(1), removedBody.Items[0].Error?.Message);
            Assert.That(afterRemoved.HaResources.Select(h => h.Sid), Does.Not.Contain("vm:105"));
        });
    }

    [Test]
    public async Task BulkHa_WhenAdding_ShouldPutVmsAndContainersUnderHaStartedAndAuditEach()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        GuestTarget Vm(int vmId) => new() { DatacenterId = dc.Id, VmId = vmId };

        var response = await _Client.PostAsJsonAsync("/api/guests/bulk-ha", new BulkHaRequest { Action = BulkHaAction.Add, Targets = [Vm(104), Vm(201)] },
            ApiFactory.Json);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<BulkPowerResult>>(ApiFactory.Json))!.Data!;
        var overview = (await _Client.GetFromJsonAsync<ApiResponse<DatacenterOverviewDto>>($"/api/datacenters/{dc.Id}/overview", ApiFactory.Json))!.Data!;
        var audit = (await _Client.GetFromJsonAsync<ApiResponse<AuditPage>>("/api/audit?action=HaAdd", ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(body.Succeeded, Is.EqualTo(2), string.Join(" ; ", body.Items.Select(i => i.Error?.Message)));
            Assert.That(body.Skipped, Is.Zero);
            Assert.That(overview.HaResources.Single(h => h.Sid == "vm:104").State, Is.EqualTo("started"));
            Assert.That(overview.HaResources.Select(h => h.Sid), Does.Contain("ct:201"), "sid ct: pour un conteneur");
            Assert.That(audit.Items.Where(a => a.Success && a.DatacenterId == dc.Id).Select(a => a.Details),
                Has.Some.Contains("sid=vm:104").And.Some.Contains("max_restart=1; max_relocate=1"), "audit par VM, avec les valeurs Proxmox par défaut");
        });
        // Fake Proxmox shared by the tests of the class: put back as before.
        await _Client.DeleteAsync($"/api/datacenters/{dc.Id}/guests/104/ha");
        await _Client.DeleteAsync($"/api/datacenters/{dc.Id}/guests/201/ha");
    }

    [Test]
    public async Task BulkHa_WhenAddingVmAlreadyUnderHa_ShouldSkipAndCountItWithoutTouchingIt()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        GuestTarget Vm(int vmId) => new() { DatacenterId = dc.Id, VmId = vmId };

        var response = await _Client.PostAsJsonAsync("/api/guests/bulk-ha", new BulkHaRequest { Action = BulkHaAction.Add, Targets = [Vm(101), Vm(106)] },
            ApiFactory.Json);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<BulkPowerResult>>(ApiFactory.Json))!.Data!;
        var overview = (await _Client.GetFromJsonAsync<ApiResponse<DatacenterOverviewDto>>($"/api/datacenters/{dc.Id}/overview", ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(body.Items.Single(i => i.VmId == 101) is { Success: true, Skipped: true, Upid: null }, Is.True, "déjà sous HA : laissée de côté");
            Assert.That(body.Skipped, Is.EqualTo(1));
            Assert.That(body.Succeeded, Is.EqualTo(1), body.Items.Single(i => i.VmId == 106).Error?.Message);
            Assert.That(body.Failed, Is.Zero);
            Assert.That(overview.HaResources.Single(h => h.Sid == "vm:101").Group, Is.EqualTo("prod"), "ressource existante intacte");
            Assert.That(overview.HaResources.Select(h => h.Sid), Does.Contain("vm:106"));
        });
        await _Client.DeleteAsync($"/api/datacenters/{dc.Id}/guests/106/ha");
    }

    [Test]
    public async Task BulkHa_WhenVmIsOutsideHa_ShouldAuditTheRefusal()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var name = await GuestNameAsync(dc.Id, 103);
        GuestTarget Vm(int vmId) => new() { DatacenterId = dc.Id, VmId = vmId, Name = name };

        var removed = await _Client.PostAsJsonAsync("/api/guests/bulk-ha", new BulkHaRequest { Action = BulkHaAction.Remove, Targets = [Vm(103)] }, ApiFactory.Json);
        var disabled = await _Client.PostAsJsonAsync("/api/guests/bulk-ha", new BulkHaRequest { Action = BulkHaAction.Disabled, Targets = [Vm(103)] }, ApiFactory.Json);
        var removeAudit = (await _Client.GetFromJsonAsync<ApiResponse<AuditPage>>($"/api/audit?datacenterId={dc.Id}&action=HaRemove", ApiFactory.Json))!.Data!;
        var updateAudit = (await _Client.GetFromJsonAsync<ApiResponse<AuditPage>>($"/api/audit?datacenterId={dc.Id}&action=HaUpdate", ApiFactory.Json))!.Data!;

        Assert.Multiple(async () =>
        {
            Assert.That((await removed.Content.ReadFromJsonAsync<ApiResponse<BulkPowerResult>>(ApiFactory.Json))!.Data!.Failed, Is.EqualTo(1));
            Assert.That((await disabled.Content.ReadFromJsonAsync<ApiResponse<BulkPowerResult>>(ApiFactory.Json))!.Data!.Failed, Is.EqualTo(1));
            Assert.That(removeAudit.Items.Any(e => e is { Success: false, EntityId: "103" }), Is.True, "refus de « Sortir de la HA » audité");
            Assert.That(updateAudit.Items.Any(e => e is { Success: false, EntityId: "103" }), Is.True, "refus d'un état HA audité");
        });
    }

    [Test]
    public async Task AuditExport_ShouldReturnCsvWithBom()
    {
        await ApiFactory.CreateDatacenterAsync(_Client);

        var response = await _Client.GetAsync("/api/audit/export");
        var bytes = await response.Content.ReadAsByteArrayAsync();

        Assert.Multiple(() =>
        {
            Assert.That(response.Content.Headers.ContentType!.MediaType, Is.EqualTo("text/csv"));
            Assert.That(bytes.Take(3), Is.EqualTo(new byte[] { 0xEF, 0xBB, 0xBF }));
        });
    }

    [Test]
    public async Task Live_WhenCalledAnonymously_ShouldGiveTheStatusWithoutTheVersion()
    {
        var response = await _Client.GetAsync("/health/live");
        using var body = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body.RootElement.GetProperty("status").GetString(), Is.EqualTo("Healthy"));
            Assert.That(body.RootElement.TryGetProperty("version", out _), Is.False, "aucune version donnée sans connexion");
        });
    }

    [Test]
    public async Task Health_ShouldBeAnonymousAndReady()
    {
        await Assert.MultipleAsync(async () =>
        {
            Assert.That((await _Client.GetAsync("/health/live")).StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await _Client.GetAsync("/health/ready")).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    [Test]
    public async Task TaskLog_WhenProxmoxNoLongerKnowsTheTask_ShouldAnswerTaskNotFound()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);
        const string upid = "UPID:pve-node-01:0000AAAA:0000BBBB:6A000000:qmstart:100:root@pam:";

        var response = await _Client.GetAsync($"/api/tasks/log?datacenterId={dc.Id}&upid={Uri.EscapeDataString(upid)}");
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<TaskLogDto>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(body!.Error!.Code, Is.EqualTo(ApiErrorCodes.TaskNotFound));
            Assert.That(body.Error.Message, Is.EqualTo("Tâche introuvable."));
        });
    }

    private async Task<TaskDto> WaitForTaskAsync(string upid)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            var tracked = await _Client.GetFromJsonAsync<ApiResponse<IReadOnlyList<TaskDto>>>("/api/tasks/tracked", ApiFactory.Json);
            var task = tracked!.Data!.FirstOrDefault(t => t.Upid == upid);
            if (task is { IsFinished: true })
                return task;
            await Task.Delay(100);
        }

        Assert.Fail($"La tâche {upid} n'est pas terminée à temps");
        throw new InvalidOperationException("inaccessible");
    }
}

[TestFixture]
public sealed class ApiAuthorizationTests
{
    [Test]
    public async Task SupportRole_ShouldReadButNotOperate()
    {
        await using var support = new ApiFactory("Support");
        await support.InitializeFakePveAsync();
        using var client = support.CreateClient();

        await Assert.MultipleAsync(async () =>
        {
            Assert.That((await client.GetAsync("/api/datacenters")).StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await client.PostAsJsonAsync("/api/datacenters", ApiFactory.FakeDatacenter())).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await client.GetAsync("/api/audit")).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await client.PostAsJsonAsync("/api/guests/bulk-power", new BulkPowerRequest())).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        });
    }
}
