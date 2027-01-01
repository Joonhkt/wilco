using System.Net.Http.Json;
using System.Text.Json;
using Entities.Models;
using Entities.Settings;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;
using Wilco.Api.Tests.Support;
using Wilco.FakePve;
using LaboCatalog = Entities.Settings.LaboSettings;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     VM without a stable marker (no MAC, uuid or creation date) that wilco stops for longer than the "no marker" window: the history of its
///     number proves it is the same one. Not proven: said, and started again if it was to be restored. Number taken meanwhile: never touched.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class StoppedGuestIdentityIntegrationTests
{
    private const int VmId = 103;

    private readonly ScalableTimeProvider _Clock = new();
    private ApiFactory _Factory = null!;
    private WebApplicationFactory<Program> _Api = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Dc = null!;

    public enum Doubt
    {
        None,
        HistoryUnreadable,
        NodeUnreachable,
        ConfigUnreadable
    }

    [SetUp]
    public async Task SetUp()
    {
        _Clock.Reset();
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Api = _Factory.WithClock(_Clock);
        _Client = _Api.CreateClient();
        _Dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
    }

    [TearDown]
    public async Task TearDown()
    {
        _Client.Dispose();
        await _Api.DisposeAsync();
        await _Factory.DisposeAsync();
    }

    private string Guests => $"/api/datacenters/{_Dc.Id}/guests/{VmId}";

    [Test]
    public async Task Restore_WhenTheStopOutlastsTheWindow_ShouldGoToItsEnd()
    {
        var (_, name, backup) = await PrepareAsync();
        StopSlowly();

        var job = await RestoreAsync(name, backup);

        Assert.Multiple(async () =>
        {
            Assert.That(job.State, Is.EqualTo(JobState.Ok), Said(job));
            Assert.That(await StatusAsync(), Is.EqualTo("running"));
            Assert.That((await AuditAsync(AuditActions.Restore)).Select(e => e.Success), Is.EqualTo(new[] { true }));
        });
    }

    /// <summary>A stop that cuts the VM is said on the step; a clean one says nothing.</summary>
    [TestCase(true)]
    [TestCase(false)]
    public async Task Restore_WhenTheStopIsForced_ShouldSayItOnItsStep(bool forced)
    {
        var (_, name, backup) = await PrepareAsync();
        if (forced)
            _Factory.FakePveState.FailPower(VmId, shutdowns: 1);

        var job = await RestoreAsync(name, backup);

        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.EqualTo(JobState.Ok), Said(job));
            Assert.That(job.Steps[0].Message, forced ? Is.EqualTo($"{name} ne s'est pas éteinte d'elle-même : arrêt forcé.") : Is.Null.Or.Empty);
        });
    }

    /// <summary>The stop worked, its check failed: read again once, the restore goes on; still unreadable, it is said and wilco keeps its note.</summary>
    [TestCase(true)]
    [TestCase(false)]
    public async Task Restore_WhenTheStopCannotBeChecked_ShouldReadItAgainAndNeverLeaveItOffInSilence(bool once)
    {
        var (guest, name, backup) = await PrepareAsync();
        var failed = 0;
        _Factory.Network.Tamper($"/qemu/{VmId}/status/current",
            _ => guest.Status == "stopped" && (!once || Interlocked.Exchange(ref failed, 1) == 0) ? "not json" : null);
        var writes = StopSlowly();

        var job = await RestoreAsync(name, backup);

        Assert.Multiple(async () =>
        {
            Assert.That(job.State, Is.EqualTo(once ? JobState.Ok : JobState.Error), Said(job));
            Assert.That(guest.Status, Is.EqualTo(once ? "running" : "stopped"));
            Assert.That(Said(job), once ? Is.Empty : Does.Contain($"L'état de {name} n'a pas pu être relu"));
            Assert.That(writes.Any(w => w.EndsWith("/qemu", StringComparison.Ordinal)), Is.EqualTo(once));
            Assert.That((await PendingStopsAsync()).Select(s => s.VmId), once ? Is.Empty : Is.EqualTo(new[] { VmId }));
        });
    }

    [TestCase(Doubt.HistoryUnreadable)]
    [TestCase(Doubt.NodeUnreachable)]
    [TestCase(Doubt.ConfigUnreadable)]
    public async Task Restore_WhenTheProofIsMissingAfterTheStop_ShouldStartTheVmAgainAndSayIt(Doubt doubt)
    {
        var (guest, name, backup) = await PrepareAsync();
        var writes = StopSlowly(() => Doubtful(doubt, guest));

        var job = await RestoreAsync(name, backup);

        Assert.Multiple(async () =>
        {
            Assert.That(job.State, Is.EqualTo(JobState.Error));
            Assert.That(Said(job), Does.Contain($"Après l'arrêt de la VM n° {VmId} « {name} »").And.Contain($"{name} n'a pas été modifiée et a été redémarrée"));
            Assert.That(Said(job), Does.Not.Contain("rien n'est fait").IgnoreCase);
            Assert.That(guest.Status, Is.EqualTo("running"));
            Assert.That(writes, Has.None.EndsWith("/qemu"), "rien d'écrasé");
            Assert.That(await PendingStopsAsync(), Is.Empty);
        });
    }

    /// <summary>Without "start afterwards": restored, it is off on purpose; the task failed and its disks are still there, wilco recalls it.</summary>
    [TestCase(true)]
    [TestCase(false)]
    public async Task Restore_WhenItIsNotStartedAfterwards_ShouldRecallTheVmOnlyIfItFailed(bool fails)
    {
        var (guest, name, backup) = await PrepareAsync();
        if (fails)
            foreach (var follow in new[] { "%3Aqmrestore%3A", ":qmrestore:" })
                _Factory.Network.Tamper(follow, uri => uri.AbsolutePath.EndsWith("/status", StringComparison.Ordinal)
                    ? """{"data":{"status":"stopped","exitstatus":"can't lock file - got timeout"}}""" : null);

        var job = await RestoreAsync(name, backup, startAfter: false);

        Assert.Multiple(async () =>
        {
            Assert.That(job.State, fails ? Is.Not.EqualTo(JobState.Ok) : Is.EqualTo(JobState.Ok), Said(job));
            Assert.That(Said(job), fails ? Does.Contain($"{name} est arrêtée, sa restauration n'est pas confirmée. can't lock file") : Is.Empty);
            Assert.That(guest.Status, Is.EqualTo("stopped"));
            Assert.That((await PendingStopsAsync()).Any(s => s.VmId == VmId), Is.EqualTo(fails));
        });
    }

    /// <summary>Follow-up lost while the disks are not there yet: not "erased", and wilco keeps recalling the VM.</summary>
    [Test]
    public async Task Restore_WhenItsFollowUpIsLostDuringTheCopy_ShouldNotSayTheVmIsErased()
    {
        await SetAsync(TasksSettings.TrackerMaxFailures.Key, "10");
        var (_, name, backup) = await PrepareAsync();
        foreach (var follow in new[] { "%3Aqmrestore%3A", ":qmrestore:" })
            _Factory.Network.Tamper(follow, "not json");
        _Factory.FakePveState.FailNextRestoreHalfway();

        var job = await RestoreAsync(name, backup);

        Assert.Multiple(async () =>
        {
            Assert.That(job.Steps[0].CanRetry, Is.True, Said(job));
            Assert.That(Said(job), Does.Contain($"{name} est arrêtée, sa restauration n'est pas confirmée").And.Not.Contain("est effacée"));
            Assert.That((await PendingStopsAsync()).Select(s => s.VmId), Is.EqualTo(new[] { VmId }));
        });
    }

    /// <summary>Shut down by someone while the restore waited its turn, then refused: wilco did not stop it, it does not start it.</summary>
    [Test]
    public async Task Restore_WhenSomeoneShutTheVmDownDuringTheWait_ShouldNotStartItAgainOnceRefused()
    {
        var (guest, name, backup) = await PrepareAsync();
        var line = _Api.Services.GetRequiredService<Wilco.Api.Services.IRestoreLine>();
        var ahead = line.Enter(_Dc.Id, guest.Node, [null]);
        var queued = await PostAsync<OperationResult>($"{Guests}/backups/restore", new RestoreRequest { VolId = backup, ConfirmName = name, StopFirst = true });
        guest.Status = "stopped";
        var writes = new System.Collections.Concurrent.ConcurrentQueue<string>();
        _Factory.FakePveState.OnWrite = (_, path) =>
        {
            writes.Enqueue(path);
            return path.EndsWith("/qemu", StringComparison.Ordinal) ? WriteFault.Refused : WriteFault.None;
        };
        line.Release(ahead);

        var job = await _Client.WaitJobAsync(queued.Job!.Id, 60);

        Assert.Multiple(async () =>
        {
            Assert.That(job.State, Is.Not.EqualTo(JobState.Ok));
            Assert.That(guest.Status, Is.EqualTo("stopped"), Said(job));
            Assert.That(writes, Has.Some.EndsWith("/qemu").And.None.EndsWith("/status/start"));
            Assert.That(await PendingStopsAsync(), Is.Empty);
        });
    }

    /// <summary>The end of the restore was lost: tried again, its own first restore is not another machine.</summary>
    [TestCase(true)]
    [TestCase(false)]
    public async Task Restore_WhenItsLostTaskIsRetried_ShouldNotTakeItsOwnRestoreForAnotherMachine(bool running)
    {
        await SetAsync(TasksSettings.TrackerMaxFailures.Key, "10");
        var (guest, name, backup) = await PrepareAsync();
        if (!running)
        {
            await PostAsync<OperationResult>($"{Guests}/power", new PowerRequest { Action = PowerAction.Stop });
            Assert.That(() => guest.Status, Is.EqualTo("stopped").After(10_000, 100));
        }

        foreach (var follow in new[] { "%3Aqmrestore%3A", ":qmrestore:" })
            _Factory.Network.Tamper(follow, "not json");
        var lost = await RestoreAsync(name, backup);
        Assert.That(lost.Steps[0].CanRetry, Is.True, Said(lost));
        foreach (var follow in new[] { "%3Aqmrestore%3A", ":qmrestore:" })
            _Factory.Network.Untamper(follow);

        (await _Client.PostAsync($"/api/jobs/{lost.Id}/steps/0/retry", null)).EnsureSuccessStatusCode();
        var retried = await _Client.WaitJobAsync(lost.Id, 60, j => j.IsFinished && j.Steps[0].Upid != lost.Steps[0].Upid);

        Assert.Multiple(async () =>
        {
            Assert.That(retried.State, Is.EqualTo(JobState.Ok), Said(retried));
            Assert.That(retried.Steps[^1].State, Is.EqualTo(JobState.Ok), "« démarrer ensuite » suit la relance");
            Assert.That(guest.Status, Is.EqualTo("running"));
            Assert.That(await PendingStopsAsync(), Is.Empty);
        });
    }

    /// <summary>Another name, or the same name and only the full history that tells, the list of recent tasks being readable or not.</summary>
    [TestCase(true, true)]
    [TestCase(false, true)]
    [TestCase(false, false)]
    public async Task Restore_WhenTheNumberIsTakenDuringTheStop_ShouldNeitherOverwriteNorStartAnything(bool renamed, bool listed)
    {
        var (guest, name, backup) = await PrepareAsync();
        var writes = StopSlowly(() =>
        {
            Take(guest, renamed);
            if (!listed)
                _Factory.Network.Tamper("/cluster/tasks", _ => "not json");
        });

        var job = await RestoreAsync(name, backup);

        Assert.Multiple(async () =>
        {
            Assert.That(job.State, Is.EqualTo(JobState.Error));
            Assert.That(Said(job), Does.Contain($"wilco a arrêté la VM n° {VmId} « {name} », puis une autre machine, « {(renamed ? "new-db" : name)} », a pris son numéro"));
            Assert.That(guest.Status, Is.EqualTo("stopped"), "l'autre machine n'est pas démarrée");
            Assert.That(writes, Has.None.EndsWith("/qemu").And.None.EndsWith("/status/start"));
            Assert.That(await PendingStopsAsync(), Is.Empty, "plus rien à rappeler sous ce numéro");
        });
    }

    /// <summary>Proxmox stops the VM by itself for a rollback; failed halfway, it stays off: wilco recalls it, alone or in a job.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task Rollback_WhenItFailsHalfway_ShouldRecallTheVmLeftOff(bool inJob)
    {
        var (guest, name) = WithSnapshot();
        _Factory.FakePveState.RollbackHalfway.Add(VmId);

        if (inJob)
        {
            var request = new BulkSnapshotLastRequest { Targets = [new GuestTarget { DatacenterId = _Dc.Id, VmId = VmId, Name = name }], Action = SnapshotLastAction.Rollback };
            var seen = (await PostAsync<BulkSnapshotLastPlanDto>("/api/guests/bulk-snapshot-last-plan", request)).Items;
            var job = await _Client.WaitJobAsync((await PostAsync<JobDto>("/api/guests/bulk-snapshot-rollback-job", request with { Seen = seen, Confirm = name })).Id, 60);
            Assert.That(Said(job), Does.Contain($"{name} est restée éteinte, et ses disques peuvent être à deux dates différentes").And.Contain("rbd error"));
        }
        else
            await PostAsync<OperationResult>($"{Guests}/snapshots/avant/rollback", new SnapshotRollbackRequest { ConfirmName = name, StartAfter = true });

        await ApiCalls.WaitUntilAsync(async () => (await PendingStopsAsync()).Any(s => s.VmId == VmId), 30, "wilco la rappelle");
        Assert.That((guest.Status, guest.Lock), Is.EqualTo(("stopped", "rollback")));
    }

    /// <summary>Backup in stop mode, stopped while Proxmox shuts the VM down for it: off, no lock left, nothing in Proxmox recalls it.</summary>
    [Test]
    public async Task Backup_WhenItIsCutAfterTheStop_ShouldRecallTheVmLeftOff()
    {
        var (guest, _) = WithSnapshot();
        _Factory.FakePveState.BackupCutAtTheStop.Add(VmId);

        await PostAsync<OperationResult>($"{Guests}/backups", new BackupRequest { Storage = "nfs-backup", Mode = BackupMode.Stop });

        await ApiCalls.WaitUntilAsync(async () => (await PendingStopsAsync()).Any(s => s.VmId == VmId), 30, "wilco la rappelle");
        Assert.That(guest.Status, Is.EqualTo("stopped"));
    }

    [Test]
    public async Task Rollback_WhenTheVmRunsAgain_ShouldRecallNothing()
    {
        var (guest, name) = WithSnapshot();

        var sent = await PostAsync<OperationResult>($"{Guests}/snapshots/avant/rollback", new SnapshotRollbackRequest { ConfirmName = name, StartAfter = true });
        await _Api.Services.GetRequiredService<Wilco.Api.Services.ITaskTracker>().WaitAsync(sent.Upid!, CancellationToken.None);
        await Task.Delay(1000);

        Assert.That(guest.Status, Is.EqualTo("running"));
        Assert.That(await PendingStopsAsync(), Is.Empty);
    }

    private (FakeGuest Guest, string Name) WithSnapshot()
    {
        var state = _Factory.FakePveState;
        var guest = state.Guest((string)state.Resources().First(r => r["type"] is "qemu" && (int)r["vmid"]! == VmId)["node"]!, "qemu", VmId);
        Assert.That(guest.Status, Is.EqualTo("running"));
        guest.Snapshots.Clear();
        guest.Snapshots.Add(new FakeSnapshot("avant", null, 0, false, null));
        return (guest, guest.Config["name"]);
    }

    [Test]
    public async Task Delete_WhenTheStopOutlastsTheWindow_ShouldGoToItsEnd()
    {
        var (_, name, _) = await PrepareAsync();
        StopSlowly();

        var job = await DeleteAsync(name);

        Assert.Multiple(async () =>
        {
            Assert.That(job.State, Is.EqualTo(JobState.Ok), Said(job));
            Assert.That(Exists(VmId), Is.False);
            Assert.That(await PendingStopsAsync(), Is.Empty);
        });
    }

    /// <summary>Interrupted during the stop, or its check unreadable: the VM is kept but off, wilco recalls it.</summary>
    [TestCase(true)]
    [TestCase(false)]
    public async Task Delete_WhenItEndsBetweenTheStopAndTheDeletion_ShouldKeepTheNoteOfTheStop(bool interrupted)
    {
        var (guest, name, _) = await PrepareAsync();
        string? id = null;
        if (!interrupted)
            _Factory.Network.Tamper("/cluster/resources", _ => guest.Status == "stopped" ? "not json" : null);
        _Factory.FakePveState.OnWrite = (_, path) =>
        {
            if (interrupted && path.EndsWith("/status/shutdown", StringComparison.Ordinal))
            {
                SpinWait.SpinUntil(() => Volatile.Read(ref id) is not null, TimeSpan.FromSeconds(10));
                _Client.PostAsJsonAsync($"/api/jobs/{id}/cancel", new { }, ApiFactory.Json).GetAwaiter().GetResult().EnsureSuccessStatusCode();
            }

            return WriteFault.None;
        };

        Volatile.Write(ref id, (await SendDeleteAsync(name)).Id);
        var job = await _Client.WaitJobAsync(id!, 60);

        Assert.Multiple(async () =>
        {
            Assert.That(job.State, Is.Not.EqualTo(JobState.Ok));
            Assert.That((Exists(VmId), guest.Status), Is.EqualTo((true, "stopped")));
            Assert.That(Said(job), interrupted ? Is.Empty : Does.Contain($"L'état de {name} n'a pas pu être relu"));
            Assert.That((await PendingStopsAsync()).Select(s => s.VmId), Is.EqualTo(new[] { VmId }), "wilco la rappelle");
        });
    }

    [TestCase(Doubt.HistoryUnreadable)]
    [TestCase(Doubt.NodeUnreachable)]
    public async Task Delete_WhenTheProofIsMissingAfterTheStop_ShouldSayItIsStoppedAndNotDeleted(Doubt doubt)
    {
        var (guest, name, _) = await PrepareAsync();
        var writes = StopSlowly(() => Doubtful(doubt, guest));

        var job = await DeleteAsync(name);

        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.Not.EqualTo(JobState.Ok));
            Assert.That(Said(job), Does.Contain($"{name} a été arrêtée mais n'est pas supprimée. Après l'arrêt"));
            Assert.That(Said(job), Does.Not.Contain("rien n'est fait").IgnoreCase);
            Assert.That((Exists(VmId), guest.Status), Is.EqualTo((true, "stopped")), "ni supprimée, ni relancée");
            Assert.That(writes, Has.None.EndsWith("/status/start"));
        });
    }

    /// <summary>Refused at once (request) or by its task: Proxmox keeps the VM, that wilco had stopped.</summary>
    [TestCase(true, true)]
    [TestCase(false, true)]
    [TestCase(false, false)]
    public async Task Delete_WhenProxmoxRefusesIt_ShouldSayWhetherWilcoStoppedTheVm(bool atOnce, bool running)
    {
        var (guest, name, _) = await PrepareAsync();
        if (!running)
        {
            await PostAsync<OperationResult>($"{Guests}/power", new PowerRequest { Action = PowerAction.Stop });
            Assert.That(() => guest.Status, Is.EqualTo("stopped").After(10_000, 100));
        }

        if (!atOnce)
            _Factory.FakePveState.DestroyTaskFailures.Add(VmId);
        _Factory.FakePveState.OnWrite = (method, _) => atOnce && method == "DELETE" ? WriteFault.Refused : WriteFault.None;

        var job = await DeleteAsync(name);

        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.Not.EqualTo(JobState.Ok));
            Assert.That(Said(job), running ? Does.StartWith($"{name} a été arrêtée mais n'est pas supprimée. ") : Does.Not.Contain("a été arrêtée"));
            Assert.That(Said(job).Length, Is.GreaterThan(running ? $"{name} a été arrêtée mais n'est pas supprimée. ".Length : 0), "la raison de Proxmox");
            Assert.That((Exists(VmId), guest.Status), Is.EqualTo((true, "stopped")));
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task Delete_WhenTheNumberIsTakenDuringTheStop_ShouldLeaveTheOtherMachine(bool renamed)
    {
        var (guest, name, _) = await PrepareAsync();
        StopSlowly(() => Take(guest, renamed));

        var job = await DeleteAsync(name);

        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.Not.EqualTo(JobState.Ok));
            Assert.That(Said(job), Does.Contain("a pris son numéro"));
            Assert.That(Exists(VmId), Is.True, "l'autre machine reste");
        });
    }

    /// <summary>Its first check, before the stop, stays strict: a VM without a marker confirmed too long ago is not even stopped.</summary>
    [Test]
    public async Task Restore_WhenTheWaitBeforeTheStopOutlastsTheWindow_ShouldRefuseWithoutStopping()
    {
        var (guest, name, backup) = await PrepareAsync();
        var writes = StopSlowly();
        var line = _Api.Services.GetRequiredService<Wilco.Api.Services.IRestoreLine>();
        var ahead = line.Enter(_Dc.Id, guest.Node, [null]);
        var queued = await PostAsync<OperationResult>($"{Guests}/backups/restore", new RestoreRequest { VolId = backup, ConfirmName = name, StopFirst = true });
        _Clock.Advance(TimeSpan.FromMinutes(3));
        line.Release(ahead);

        var job = await _Client.WaitJobAsync(queued.Job!.Id, 60);

        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.Not.EqualTo(JobState.Ok));
            Assert.That(Said(job), Does.Contain("rien n'est fait"));
            Assert.That(guest.Status, Is.EqualTo("running"));
            Assert.That(writes, Is.Empty);
        });
    }

    [TestCase(Doubt.None, false)]
    [TestCase(Doubt.HistoryUnreadable, false)]
    [TestCase(Doubt.None, true)]
    public async Task LaboDelete_WhenTheStopOutlastsTheWindow_ShouldDeleteOrSayItIsStopped(Doubt doubt, bool refused)
    {
        var (env, guest) = await LabAsync();
        StopSlowly(() => Doubtful(doubt, guest));
        if (refused)
            _Factory.FakePveState.DestroyTaskFailures.Add(guest.VmId);

        var job = await DeleteLabAsync(env);

        Assert.Multiple(async () =>
        {
            Assert.That(Exists(guest.VmId), Is.EqualTo(refused || doubt != Doubt.None), Said(job));
            Assert.That((await PendingStopsAsync()).Any(s => s.VmId == guest.VmId), Is.EqualTo(refused || doubt != Doubt.None), "wilco la rappelle tant qu'elle est là");
            Assert.That(Said(job), refused ? Does.Contain($"{guest.Config["name"]} a été arrêtée mais n'est pas supprimée. ")
                : doubt == Doubt.None ? Is.Empty : Does.Contain($"{guest.Config["name"]} a été arrêtée mais n'est pas supprimée. Après l'arrêt"));
        });
    }

    /// <summary>The stop fails: the lab VM still runs, its refused deletion never says that it is off.</summary>
    [Test]
    public async Task LaboDelete_WhenTheStopFails_ShouldNotSayTheVmIsStopped()
    {
        var (env, guest) = await LabAsync();
        _Factory.FakePveState.FailPower(guest.VmId, shutdowns: 0, stops: 1);

        var job = await DeleteLabAsync(env);

        Assert.Multiple(() =>
        {
            Assert.That((Exists(guest.VmId), guest.Status), Is.EqualTo((true, "running")));
            Assert.That(Said(job), Is.Not.Empty.And.Not.Contain("a été arrêtée"));
        });
    }

    /// <summary>Lab environment of one running VM, without any marker.</summary>
    private async Task<(string Env, FakeGuest Guest)> LabAsync()
    {
        await SetAsync(LaboCatalog.StabilizationSeconds.Key, "0");
        (await _Client.PutAsJsonAsync("/api/labo/admin/settings", new LaboSettingsDto { DatacenterId = _Dc.Id, Pool = "labo", Bridge = "vmbr1" })).EnsureSuccessStatusCode();
        await PostAsync<LaboTemplateAccessDto>("/api/labo/admin/template-access",
            new LaboTemplateAccessRequest { TemplateVmId = 9003, PrincipalType = LaboPrincipalType.Everyone, PrincipalId = "" });
        var env = await PostAsync<LaboEnvironmentDto>("/api/labo/environments", new LaboCreateRequest { TemplateVmId = 9003, Name = "lent", Days = 10, AutoShutdown = false });
        Assert.That((await _Client.WaitJobAsync(env.JobId!, 90)).State, Is.EqualTo(JobState.Ok));
        var vm = (await GetAsync<LaboEnvironmentDto>($"/api/labo/environments/{env.Id}")).Vms[0];
        return (env.Id, Strip(vm.VmId));
    }

    private async Task<JobDto> DeleteLabAsync(string env)
    {
        using var response = await _Client.DeleteAsync($"/api/labo/environments/{env}");
        var deleting = (await response.Content.ReadFromJsonAsync<ApiResponse<LaboEnvironmentDto>>(ApiFactory.Json))!.Data!;
        return await _Client.WaitJobAsync(deleting.JobId!, 60);
    }

    /// <summary>VM running, saved, then without any marker.</summary>
    private async Task<(FakeGuest Guest, string Name, string Backup)> PrepareAsync()
    {
        await PostAsync<OperationResult>($"{Guests}/backups", new BackupRequest { Storage = "nfs-backup" });
        BackupDto? backup = null;
        for (var i = 0; i < 100 && backup is null; i++)
        {
            await Task.Delay(200);
            backup = (await GetAsync<GuestBackupsDto>($"{Guests}/backups")).Backups.FirstOrDefault(b => b.Storage == "nfs-backup");
        }

        Assert.That(backup, Is.Not.Null, "sauvegarde faite");
        var guest = Strip(VmId);
        Assert.That(guest.Status, Is.EqualTo("running"));
        return (guest, guest.Config["name"], backup!.VolId);
    }

    private FakeGuest Strip(int vmId)
    {
        var state = _Factory.FakePveState;
        var guest = state.Guest((string)state.Resources().First(r => r["type"] is "qemu" && (int)r["vmid"]! == vmId)["node"]!, "qemu", vmId);
        foreach (var key in guest.Config.Keys.Where(k => k is "meta" or "smbios1" or "vmgenid" || k.StartsWith("net", StringComparison.Ordinal)).ToList())
            guest.Config.Remove(key);
        guest.WithoutMeta = true;
        return guest;
    }

    /// <summary>The first stop takes three minutes; <paramref name="meanwhile" />: what happens during it. Returns the writes received.</summary>
    private System.Collections.Concurrent.ConcurrentQueue<string> StopSlowly(Action? meanwhile = null)
    {
        var writes = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var stops = 0;
        _Factory.FakePveState.OnWrite = (_, path) =>
        {
            writes.Enqueue(path);
            if ((path.EndsWith("/status/shutdown", StringComparison.Ordinal) || path.EndsWith("/status/stop", StringComparison.Ordinal))
                && Interlocked.Increment(ref stops) == 1)
            {
                _Clock.Advance(TimeSpan.FromMinutes(3));
                meanwhile?.Invoke();
            }

            return WriteFault.None;
        };
        return writes;
    }

    private void Doubtful(Doubt doubt, FakeGuest guest)
    {
        var state = _Factory.FakePveState;
        var vmId = guest.VmId;
        switch (doubt)
        {
            case Doubt.HistoryUnreadable:
                History(vmId, "not json");
                break;
            case Doubt.NodeUnreachable:
                state.PowerOff(state.NodeStates().First(n => n.Online && n.Name != guest.Node).Name);
                break;
            case Doubt.ConfigUnreadable:
                // Read well again once the restore is refused: the VM can be started.
                _Factory.Network.Tamper($"/qemu/{vmId}/config", _ => guest.Status == "stopped" ? "not json" : null);
                break;
        }
    }

    private void Take(FakeGuest guest, bool renamed)
    {
        if (renamed)
            guest.Config["name"] = "new-db";
        else
        {
            var start = _Clock.GetUtcNow().ToUnixTimeSeconds();
            History(guest.VmId, JsonSerializer.Serialize(new
            {
                data = new[]
                {
                    new
                    {
                        type = "qmcreate", id = $"{guest.VmId}", upid = $"UPID:{guest.Node}:0000A1B2:00C3D4E5:{start:X8}:qmcreate:{guest.VmId}:root@pam:", node = guest.Node,
                        user = "root@pam", starttime = start, endtime = start + 1, status = "OK"
                    }
                }
            }));
        }
    }

    /// <summary>Full history of the number, as the identity gate asks for it.</summary>
    private void History(int vmId, string body) =>
        _Factory.Network.Tamper("/tasks", uri => uri.Query.Contains($"vmid={vmId}&since=", StringComparison.Ordinal) ? body : null);

    private async Task<JobDto> RestoreAsync(string name, string backup, bool startAfter = true) => await _Client.WaitJobAsync(
        (await PostAsync<OperationResult>($"{Guests}/backups/restore", new RestoreRequest { VolId = backup, ConfirmName = name, StopFirst = true, StartAfter = startAfter })).Job!.Id, 60);

    private async Task<JobDto> DeleteAsync(string name) => await _Client.WaitJobAsync((await SendDeleteAsync(name)).Id, 60);

    private Task<JobDto> SendDeleteAsync(string name) => PostAsync<JobDto>("/api/guests/delete", new GuestDeleteRequest
    {
        Targets = [new GuestTarget { DatacenterId = _Dc.Id, VmId = VmId, Name = name }], Confirm = name, StopFirst = true
    });

    private bool Exists(int vmId) => _Factory.FakePveState.Resources().Any(r => r["type"] is "qemu" && (int)r["vmid"]! == vmId);

    private static string Said(JobDto job) => string.Join(" | ", job.Steps.Where(s => s.State == JobState.Error).Select(s => s.Message));

    private Task<IReadOnlyList<GuestStopRecord>> PendingStopsAsync() => _Api.Services.GetRequiredService<IGuestStopStore>().PendingAsync(CancellationToken.None);

    private async Task<string> StatusAsync()
    {
        _Api.Services.GetRequiredService<Wilco.Api.Services.IInventoryService>().Invalidate(_Dc.Id);
        return (await GetAsync<GuestDetailDto>(Guests)).Summary.Status;
    }

    private async Task<IReadOnlyList<AuditEntryDto>> AuditAsync(string action) => (await GetAsync<AuditPage>($"/api/audit?datacenterId={_Dc.Id}&action={action}")).Items;

    private async Task SetAsync(string key, string value) =>
        (await _Client.PutAsJsonAsync($"/api/settings/{key}", new SettingUpdateRequest { Value = value }, ApiFactory.Json)).EnsureSuccessStatusCode();

    private async Task<T> GetAsync<T>(string url) => (await _Client.GetFromJsonAsync<ApiResponse<T>>(url, ApiFactory.Json))!.Data!;

    private async Task<T> PostAsync<T>(string url, object body)
    {
        using var response = await _Client.PostAsJsonAsync(url, body, ApiFactory.Json);
        var text = await response.Content.ReadAsStringAsync();
        var read = JsonSerializer.Deserialize<ApiResponse<T>>(text, ApiFactory.Json);
        Assert.That(read?.Success, Is.True, $"{url} {(int)response.StatusCode} {text}");
        return read!.Data!;
    }
}
