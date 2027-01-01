using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Destructive actions on a number reused by Proxmox (qualification): retry of a lost deletion, queued restore, grouped deletion and
///     stop of a list shown before; the VM that took the number is never touched.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class DeleteIdentityIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [TearDown]
    public async Task TearDown()
    {
        _Client?.Dispose();
        if (_Factory is not null)
            await _Factory.DisposeAsync();
    }

    private async Task StartAsync(TimeSpan task)
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync(o => o with { TaskDuration = task });
        _Client = _Factory.CreateClient();
        await ApiFactory.AllowSlowMachineAsync(_Client);
    }

    private async Task<T> GetAsync<T>(string url) => (await _Client.GetFromJsonAsync<ApiResponse<T>>(url, ApiFactory.Json))!.Data!;

    private async Task<T> PostAsync<T>(string url, object body)
    {
        var r = await _Client.PostAsJsonAsync(url, body, ApiFactory.Json);
        var text = await r.Content.ReadAsStringAsync();
        var b = JsonSerializer.Deserialize<ApiResponse<T>>(text, ApiFactory.Json);
        Assert.That(b!.Success, Is.True, $"{url} {(int)r.StatusCode} {text}");
        return b.Data!;
    }

    private async Task<JobDto> WaitJobAsync(string id, Func<JobDto, bool> cond, int seconds)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        JobDto job;
        do
        {
            job = await GetAsync<JobDto>($"/api/jobs/{id}");
            if (cond(job))
                return job;
            await Task.Delay(300);
        } while (DateTime.UtcNow < end);
        Assert.Fail($"timeout job {id}: " + Steps(job));
        return job;
    }

    private static string Steps(JobDto j) => string.Join(" | ", j.Steps.Select(s => $"[{s.Index}] {s.Label}={s.State} retry={s.CanRetry}:{s.Message}"));

    private Dictionary<string, object?>? Fake(int vmId) =>
        _Factory.FakePveState.Resources().FirstOrDefault(r => r["type"] is "qemu" && (int)r["vmid"]! == vmId);

    /// <summary>Proxmox gives the number to another VM (same effect as deletion then creation with the same number): other name, other ctime.</summary>
    private void Reuse(string node, int vmId, string newName)
    {
        var g = _Factory.FakePveState.Guest(node, "qemu", vmId);
        g.Config["name"] = newName;
        g.Config["meta"] = $"creation-qemu=9.0.2,ctime={DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)}";
        g.Config["description"] = "VM neuve";
    }

    private async Task WaitBackupAsync(string dc, int id)
    {
        await PostAsync<OperationResult>($"/api/datacenters/{dc}/guests/{id}/backups", new BackupRequest { Storage = "nfs-backup" });
        for (var i = 0; i < 100; i++)
        {
            var list = await GetAsync<GuestBackupsDto>($"/api/datacenters/{dc}/guests/{id}/backups");
            if (list.Backups.Any(b => b.Storage == "nfs-backup"))
                return;
            await Task.Delay(300);
        }

        Assert.Fail("backup never seen " + id);
    }

    [Test]
    public async Task Delete_WhenTheLostDestroyIsRetriedAfterTheNumberWasReused_ShouldNeverDestroyTheNewVm()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync(o => o with { TaskDuration = TimeSpan.FromSeconds(1) });
        _Client = _Factory.CreateClient();
        await ApiFactory.AllowSlowMachineAsync(_Client);
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var saved = await _Client.PutAsJsonAsync($"/api/settings/{TasksSettings.TrackerMaxFailures.Key}", new SettingUpdateRequest { Value = "10" });
        Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        var vm = _Factory.FakePveState.Resources()
            .First(r => r["type"] is "qemu" && r["status"] is "stopped" && r["template"] is 0 && r["vmid"] is not (101 or 105));
        var (node, vmId, name) = ((string)vm["node"]!, (int)vm["vmid"]!, (string)vm["name"]!);
        // Unreadable follow-up of the deletion task (unexpected response): abandoned beyond the threshold, "unknown outcome, can be retried".
        _Factory.Network.Tamper("%3Aqmdestroy%3A", "not json");
        _Factory.Network.Tamper(":qmdestroy:", "not json");

        var job = await PostAsync<JobDto>("/api/guests/delete",
            new GuestDeleteRequest { Targets = [new GuestTarget { DatacenterId = dc.Id, VmId = vmId }], Confirm = name });
        var failed = await WaitJobAsync(job.Id, j => j.IsFinished, 120);
        TestContext.Out.WriteLine("after lost: " + Steps(failed));
        var step = failed.Steps.Single(s => s.CanRetry);
        Assert.That(Fake(vmId), Is.Null, "Proxmox a bien supprimé la VM (seul le suivi est perdu)");

        // Proxmox gives the freed number to the next VM (clone, creation by a colleague).
        using var pve = _Factory.CreateFakePveClient();
        var created = await pve.PostAsync($"api2/json/nodes/{node}/qemu",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["vmid"] = vmId.ToString(CultureInfo.InvariantCulture), ["name"] = "new-db", ["memory"] = "1024" }));
        TestContext.Out.WriteLine("create: " + (int)created.StatusCode + " " + await created.Content.ReadAsStringAsync());
        for (var i = 0; i < 50 && Fake(vmId) is null; i++)
            await Task.Delay(200);
        Assert.That(Fake(vmId)?["name"], Is.EqualTo("new-db"), "nouvelle VM au même n°");
        _Factory.Network.Untamper("%3Aqmdestroy%3A");
        _Factory.Network.Untamper(":qmdestroy:");

        var retry = await _Client.PostAsync($"/api/jobs/{job.Id}/steps/{step.Index}/retry", null);
        TestContext.Out.WriteLine("retry: " + (int)retry.StatusCode + " " + await retry.Content.ReadAsStringAsync());
        await Task.Delay(1500);
        var after = await WaitJobAsync(job.Id, j => j.IsFinished, 60);
        for (var i = 0; i < 20 && Fake(vmId) is not null; i++)
            await Task.Delay(250);
        TestContext.Out.WriteLine("after retry: " + Steps(after));
        Assert.That(Fake(vmId), Is.Not.Null,
            $"la relance de « Supprimer {name} ({vmId}) » a supprimé « new-db », VM d'un autre qui avait repris le n° {vmId}");
    }


    [Test]
    public async Task Restore_WhenQueuedAndTheNumberIsTakenByAnotherVmMeanwhile_ShouldFailWithoutOverwritingIt()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync(o => o with { TaskDuration = TimeSpan.FromSeconds(4) });
        _Client = _Factory.CreateClient();
        await ApiFactory.AllowSlowMachineAsync(_Client);
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var state = _Factory.FakePveState;
        var node = (string)state.Resources().First(r => r["type"] is "qemu" && r["vmid"] is 101)["node"]!;
        var onNode = state.Resources().Where(r => r["type"] is "qemu" && r["template"] is 0 && (string?)r["node"] == node && r["vmid"] is not (101 or 105)).ToList();
        var b = (int)onNode.First(r => r["status"] is "stopped")["vmid"]!;
        var a = (int)onNode.First(r => (int)r["vmid"]! != b)["vmid"]!;
        TestContext.Out.WriteLine($"a={a} b={b} node={node}");
        var storage = (await GetAsync<IReadOnlyList<StorageSummary>>($"/api/datacenters/{dc.Id}/guests/{a}/disk-storages"))[0].Storage;
        await WaitBackupAsync(dc.Id, a);
        await WaitBackupAsync(dc.Id, b);
        RestoreRequest Req(int id) => new()
        {
            VolId = GetAsync<GuestBackupsDto>($"/api/datacenters/{dc.Id}/guests/{id}/backups").Result.Backups.First(x => x.Storage == "nfs-backup").VolId,
            Storage = storage, ConfirmName = (string)state.Resources().First(r => r["type"] is "qemu" && (int)r["vmid"]! == id)["name"]!, StopFirst = true
        };

        var first = await PostAsync<OperationResult>($"/api/datacenters/{dc.Id}/guests/{a}/backups/restore", Req(a));
        var second = await PostAsync<OperationResult>($"/api/datacenters/{dc.Id}/guests/{b}/backups/restore", Req(b));
        TestContext.Out.WriteLine($"first job={first.Job?.Id} upid={first.Upid} ; second job={second.Job?.Id} waiting={second.Waiting}");
        Assert.That(second.Job, Is.Not.Null, "deuxième restauration en file");

        // During the wait: VM b is deleted (by hand) and Proxmox gives its number to another, stopped VM (same instant effect here:
        // same number, other name, other creation date).
        var g = state.Guest(node, "qemu", b);
        g.Config["name"] = "autre-vm-collegue";
        g.Config["meta"] = $"creation-qemu=9.0.2,ctime={DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)}";
        g.Config["description"] = "VM neuve";

        var done = await WaitJobAsync(second.Job!.Id, j => j.IsFinished, 90);
        TestContext.Out.WriteLine("queued restore: " + done.State + " " + Steps(done));
        TestContext.Out.WriteLine("vm b after: name=" + state.Guest(node, "qemu", b).Config.GetValueOrDefault("name") + " desc=" + state.Guest(node, "qemu", b).Config.GetValueOrDefault("description"));
        Assert.That(state.Guest(node, "qemu", b).Config.GetValueOrDefault("name"), Is.EqualTo("autre-vm-collegue"), "VM du collègue écrasée");
        Assert.That(done.State, Is.Not.EqualTo(JobState.Ok),
            $"la restauration en file de la VM {b} est partie (force=1) sur « autre-vm-collegue », VM différente au même n°, sans rien demander");
    }

    [Test]
    public async Task Delete_WhenSeveralVmsAndANumberIsReusedAfterTheWindowWasShown_ShouldRefuseAndDeleteNothing()
    {
        await StartAsync(TimeSpan.FromSeconds(1));
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var stopped = _Factory.FakePveState.Resources()
            .Where(r => r["type"] is "qemu" && r["status"] is "stopped" && r["template"] is 0 && r["vmid"] is not (101 or 105)).Take(2).ToList();
        var (a, b, nodeB) = ((int)stopped[0]["vmid"]!, (int)stopped[1]["vmid"]!, (string)stopped[1]["node"]!);
        var plan = await PostAsync<GuestDeletePlanDto>("/api/guests/delete-plan",
            new GuestDeleteRequest { Targets = [new GuestTarget { DatacenterId = dc.Id, VmId = a }, new GuestTarget { DatacenterId = dc.Id, VmId = b }] });

        Reuse(nodeB, b, "new-db");
        var response = await _Client.PostAsJsonAsync("/api/guests/delete", new
        {
            Targets = plan.Guests.Select(g => new { g.DatacenterId, g.VmId, g.Name }).ToArray(), Confirm = "supprimer 2 VM"
        }, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        if (body!.Success)
            await WaitJobAsync(body.Data!.Id, j => j.IsFinished, 90);
        Assert.Multiple(() =>
        {
            Assert.That(body.Success, Is.False, "suppression groupée acceptée alors qu'un n° montré a été repris");
            Assert.That(Fake(b), Is.Not.Null, $"« new-db » ({b}), jamais montrée, supprimée");
            Assert.That(Fake(a), Is.Not.Null, "rien n'est supprimé quand une VM n'est plus celle montrée");
        });
    }

    [Test]
    public async Task BulkPower_WhenTheListIsStaleAndTheNumberReused_ShouldSkipTheNewVm()
    {
        await StartAsync(TimeSpan.FromSeconds(1));
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var running = _Factory.FakePveState.Resources()
            .First(r => r["type"] is "qemu" && r["status"] is "running" && r["template"] is 0 && r["vmid"] is not (101 or 105));
        var (id, node, name) = ((int)running["vmid"]!, (string)running["node"]!, (string)running["name"]!);
        Reuse(node, id, "new-db");
        var result = await PostAsync<BulkPowerResult>("/api/guests/bulk-power",
            new { Action = PowerAction.Stop, Targets = new[] { new { DatacenterId = dc.Id, VmId = id, Name = name } } });
        await Task.Delay(2000);
        Assert.Multiple(() =>
        {
            Assert.That(Fake(id)?["status"], Is.EqualTo("running"), $"arrêt groupé de « {name} » ({id}) : « new-db » coupée");
            Assert.That(result.Items.Single().Success, Is.False, "VM qui n'est plus celle montrée : laissée de côté et dite");
        });
    }

    [Test]
    public async Task FirewallProfileApply_WhenANumberIsReusedAfterThePreview_ShouldNotFirewallTheNewVm()
    {
        await StartAsync(TimeSpan.FromSeconds(1));
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var state = _Factory.FakePveState;
        var vms = state.Resources().Where(r => r["type"] is "qemu" && r["template"] is 0 && r["vmid"] is not (101 or 105))
            .Select(r => (Id: (int)r["vmid"]!, Node: (string)r["node"]!, Name: (string)r["name"]!))
            .Where(v => state.GuestFirewallOptionsNow(state.Guest(v.Node, "qemu", v.Id)).GetValueOrDefault("enable") is not (1 or "1" or true))
            .Take(2).ToList();
        Assert.That(vms, Has.Count.EqualTo(2), "two VMs with firewall off");
        var profile = await PostAsync<FirewallProfileDto>("/api/firewall-profiles", new FirewallProfileRequest
        {
            Name = "test-web", PolicyIn = "DROP", EnableFirewall = true,
            Rules = [new FirewallProfileRuleDto { Type = "in", Action = "ACCEPT", Proto = "tcp", Dport = "443", Comment = "web" }]
        });
        var request = new
        {
            Targets = vms.Select(v => new { Kind = FirewallTargetKind.Guest, DatacenterId = dc.Id, VmId = v.Id, GuestName = v.Name }).ToArray(),
            Profiles = new[] { new FirewallProfileChoice { Key = profile.Key } }
        };
        await PostAsync<JsonElement>("/api/firewall-profiles/preview", request);

        var b = vms[1];
        Reuse(b.Node, b.Id, "new-db");
        var launched = await PostAsync<FirewallProfileJobsDto>("/api/firewall-profiles/apply", request);
        foreach (var job in launched.Jobs)
            await WaitJobAsync(job.Id, j => j.IsFinished, 60);
        var after = state.GuestFirewallOptionsNow(state.Guest(b.Node, "qemu", b.Id));
        Assert.That(after.GetValueOrDefault("enable"), Is.Not.EqualTo(1).And.Not.EqualTo("1").And.Not.EqualTo(true),
            $"profil (pare-feu activé, entrée DROP) posé sur « new-db » ({b.Id}), jamais montrée dans l'aperçu (« {b.Name} »)");
    }

    /// <summary>The deletion step waits for the lock of its VM; the number is taken by another VM during this wait: that one stays.</summary>
    [Test]
    public async Task Delete_WhenTheNumberIsReusedWhileTheStepWaitsForTheLock_ShouldNotDestroyTheNewVm()
    {
        await StartAsync(TimeSpan.FromSeconds(1));
        using var poll = await _Client.PutAsJsonAsync($"/api/settings/{OperationsSettings.LockWaitPollSeconds.Key}", new SettingUpdateRequest { Value = "1" }, ApiFactory.Json);
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var vm = _Factory.FakePveState.Resources().First(r => r["type"] is "qemu" && r["template"] is 0 && r["status"] is "running" && r["vmid"] is not (101 or 105));
        var (vmId, node, name) = ((int)vm["vmid"]!, (string)vm["node"]!, (string)vm["name"]!);
        // Busy again as soon as it is stopped: the deletion step passes its check, then waits.
        _Factory.FakePveState.Guest(vmId)!.LockOnceStopped = "backup";

        var job = await PostAsync<JobDto>("/api/guests/delete", new GuestDeleteRequest
        {
            Targets = [new GuestTarget { DatacenterId = dc.Id, VmId = vmId }], Confirm = name, StopFirst = true, ForceStop = true
        });
        await WaitJobAsync(job.Id, j => j.IsFinished || j.Steps.Any(s => s.Watch is not null), 60);
        Reuse(node, vmId, "vm-neuve-collegue");
        _Factory.FakePveState.SetLock(vmId, null);
        var done = await WaitJobAsync(job.Id, j => j.IsFinished, 60);

        Assert.Multiple(() =>
        {
            Assert.That(Fake(vmId)?["name"], Is.EqualTo("vm-neuve-collegue"), "VM neuve supprimée après l'attente : " + Steps(done));
            Assert.That(done.State, Is.Not.EqualTo(JobState.Ok), Steps(done));
        });
    }

    /// <summary>VM gone before its step without having been destroyed here (moved to another cluster, for instance): its backups stay.</summary>
    [Test]
    public async Task Delete_WhenTheVmLeftWithoutBeingDestroyed_ShouldKeepItsBackups()
    {
        await StartAsync(TimeSpan.FromSeconds(1));
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var stopped = _Factory.FakePveState.Resources().Where(r => r["type"] is "qemu" && r["template"] is 0 && r["status"] is "stopped" && r["vmid"] is not (101 or 105)).Take(2).ToList();
        var (first, vm) = ((int)stopped[0]["vmid"]!, stopped[1]);
        var vmId = (int)vm["vmid"]!;
        // Born yesterday: the backup made now is its own.
        _Factory.FakePveState.Guest((string)vm["node"]!, "qemu", vmId).Config["meta"] =
            $"creation-qemu=9.0.2,ctime={DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)}";
        await WaitBackupAsync(dc.Id, vmId);
        GuestTarget[] targets = [new GuestTarget { DatacenterId = dc.Id, VmId = first }, new GuestTarget { DatacenterId = dc.Id, VmId = vmId }];
        var plan = await PostAsync<GuestDeletePlanDto>("/api/guests/delete-plan", new GuestDeleteRequest { Targets = targets });
        var volId = plan.Guests.Single(g => g.VmId == vmId).FileBackups.Select(b => b.VolId).FirstOrDefault();
        Assert.That(volId, Is.Not.Null, "une sauvegarde partirait avec la VM : " + string.Join(" | ", plan.Warnings));
        // It leaves while the first one is being deleted, without a deletion task.
        _Factory.FakePveState.OnWrite = (method, path) =>
        {
            if (method == "DELETE" && path.EndsWith($"/qemu/{first.ToString(CultureInfo.InvariantCulture)}", StringComparison.Ordinal))
                _Factory.FakePveState.RemoveVmForTest(vmId);
            return Wilco.FakePve.WriteFault.None;
        };

        var job = await PostAsync<JobDto>("/api/guests/delete", new GuestDeleteRequest
        {
            Targets = targets, Confirm = "supprimer 2 VM", Backups = true, SeenBackups = [.. GuestDeleteRules.BackupKeys(plan.Guests)]
        });
        var done = await WaitJobAsync(job.Id, j => j.IsFinished, 90);
        _Factory.FakePveState.OnWrite = null;
        using var pve = _Factory.CreateFakePveClient();
        var content = await pve.GetStringAsync($"api2/json/nodes/{(string)vm["node"]!}/storage/nfs-backup/content?content=backup");

        Assert.Multiple(() =>
        {
            Assert.That(content, Does.Contain(volId!.Split('/')[^1]), "sauvegarde supprimée : " + Steps(done));
            Assert.That(done.State, Is.Not.EqualTo(JobState.Ok), Steps(done));
        });
    }

    /// <summary>A VM whose move to another datacenter runs is not deleted, neither at the request nor at the step.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task Delete_WhenAMoveToAnotherDatacenterRuns_ShouldRefuse(bool startedAfterTheRequest)
    {
        await StartAsync(TimeSpan.FromSeconds(1));
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var state = _Factory.FakePveState;
        var vms = state.Resources().Where(r => r["type"] is "qemu" && r["template"] is 0 && r["status"] is "running" && r["vmid"] is not (101 or 105)).Take(2).ToList();
        var (vmId, name, other) = ((int)vms[0]["vmid"]!, (string)vms[0]["name"]!, (int)vms[1]["vmid"]!);
        // Any job that is still running stands for that of the move: it waits for the lock of another VM.
        state.SetLock(other, "backup");
        var target = state.Resources().Where(r => r["type"] is "node").Select(r => (string)r["node"]!).First(n => n != (string)vms[1]["node"]!);
        var moving = await PostAsync<JobDto>("/api/guests/bulk-migrate",
            new BulkMigrateRequest { TargetNode = target, Targets = [new GuestTarget { DatacenterId = dc.Id, VmId = other, Name = (string)vms[1]["name"]! }] });
        var store = _Factory.Services.GetRequiredService<Wilco.Api.Data.IRelocationStore>();
        Task MoveAsync() => store.AddAsync(
        [
            new Wilco.Api.Data.RelocationRow
            {
                JobId = moving.Id, UserId = "a", SourceId = dc.Id, SourceName = dc.Name, VmId = vmId, Name = name, Type = GuestType.Qemu, DestinationId = "autre",
                DestinationName = "Autre", Mode = RelocationMode.Pbs, State = RelocationState.Running, StartedAt = DateTimeOffset.UtcNow
            }
        ], CancellationToken.None);
        if (startedAfterTheRequest)
        {
            var done = 0;
            state.OnWrite = (method, path) =>
            {
                if (path.EndsWith($"/qemu/{vmId.ToString(CultureInfo.InvariantCulture)}/status/stop", StringComparison.Ordinal) && Interlocked.Exchange(ref done, 1) == 0)
                    MoveAsync().GetAwaiter().GetResult();
                return Wilco.FakePve.WriteFault.None;
            };
        }
        else
        {
            await MoveAsync();
        }

        using var answer = await _Client.PostAsJsonAsync("/api/guests/delete", new GuestDeleteRequest
        {
            Targets = [new GuestTarget { DatacenterId = dc.Id, VmId = vmId }], Confirm = name, StopFirst = true, ForceStop = true
        }, ApiFactory.Json);
        var body = await answer.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        var said = body!.Success ? Steps(await WaitJobAsync(body.Data!.Id, j => j.IsFinished, 60)) : body.Error!.Message;
        state.OnWrite = null;
        state.SetLock(other, null);

        Assert.Multiple(() =>
        {
            Assert.That(Fake(vmId), Is.Not.Null, "VM supprimée pendant son déménagement : " + said);
            Assert.That(said, Does.Contain("Autre"));
            if (!startedAfterTheRequest)
                Assert.That(body.Success, Is.False);
        });
    }

    /// <summary>Stop queued on a locked VM; the number is taken by another VM during the wait: that one is not stopped.</summary>
    [Test]
    public async Task Power_WhenQueuedAndTheNumberIsReusedMeanwhile_ShouldNotStopTheNewVm()
    {
        await StartAsync(TimeSpan.FromSeconds(1));
        using var poll = await _Client.PutAsJsonAsync($"/api/settings/{OperationsSettings.LockWaitPollSeconds.Key}", new SettingUpdateRequest { Value = "1" },
            ApiFactory.Json);
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var vm = _Factory.FakePveState.Resources().First(r => r["type"] is "qemu" && r["template"] is 0 && r["status"] is "running");
        var vmId = (int)vm["vmid"]!;
        var node = (string)vm["node"]!;
        _Factory.FakePveState.SetLock(vmId, "backup");
        using var queued = new HttpRequestMessage(HttpMethod.Post, $"/api/datacenters/{dc.Id}/guests/{vmId}/power")
        {
            Content = JsonContent.Create(new PowerRequest { Action = PowerAction.Stop }, options: ApiFactory.Json)
        };
        queued.Headers.Add(ApiHeaders.QueueIfBusy, "1");
        var reply = await _Client.SendAsync(queued);
        var body = JsonSerializer.Deserialize<ApiResponse<OperationResult>>(await reply.Content.ReadAsStringAsync(), ApiFactory.Json);
        Assert.That(body?.Data?.Job, Is.Not.Null, $"arrêt mis à la suite : {(int)reply.StatusCode} {body?.Error?.Message}");

        Reuse(node, vmId, "vm-neuve-collegue");
        _Factory.FakePveState.SetLock(vmId, null);
        var done = await WaitJobAsync(body!.Data!.Job!.Id, j => j.IsFinished, 60);

        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.Not.EqualTo(JobState.Ok), Steps(done));
            Assert.That(Steps(done), Does.Contain("plus celle confirmée"));
            Assert.That(Fake(vmId)!["status"], Is.EqualTo("running"), "la VM neuve au même n° n'est pas arrêtée");
        });
    }
}
