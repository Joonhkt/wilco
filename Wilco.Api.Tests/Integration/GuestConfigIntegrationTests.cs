using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>Configured resources, IP addresses, cluster HA and bulk actions, against the fake Proxmox.</summary>
[TestFixture]
public sealed class GuestConfigIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client);
        await _Client.ArmAsync(_Datacenter.Id);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task UpdateConfig_WhenMemoryAndDiskGrow_ShouldWriteConfigAndResize()
    {
        var before = await GetGuestAsync(109);
        var disk = before.Disks.First(d => d.Key == "scsi0");

        var response = await _Client.PutAsJsonAsync($"/api/datacenters/{_Datacenter.Id}/guests/109/config", new GuestConfigUpdateRequest
        {
            MemoryMb = before.MemoryMb + 2048, DiskResizes = [new DiskResize { Disk = "scsi0", AddGb = 10, FromBytes = disk.SizeBytes }]
        });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        await WaitUntilAsync(async () => (await GetGuestAsync(109)).Disks.First(d => d.Key == "scsi0").SizeBytes > disk.SizeBytes);

        var after = await GetGuestAsync(109);
        Assert.Multiple(() =>
        {
            Assert.That(after.MemoryMb, Is.EqualTo(before.MemoryMb + 2048));
            Assert.That(after.Disks.First(d => d.Key == "scsi0").SizeBytes, Is.EqualTo(disk.SizeBytes + (10L << 30)));
        });
    }

    /// <summary>Without its starting size, a growth sent again would add up: refused, the current size said to write it.</summary>
    [Test]
    public async Task UpdateConfig_WhenAGrowthDoesNotSayItsStartingSize_ShouldRefuseAndSayTheCurrentOne()
    {
        var disk = (await GetGuestAsync(109)).Disks.First(d => d.Key == "scsi0");

        var response = await _Client.PutAsJsonAsync($"/api/datacenters/{_Datacenter.Id}/guests/109/config",
            new GuestConfigUpdateRequest { DiskResizes = [new DiskResize { Disk = "scsi0", AddGb = 1 }] }, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(System.Net.HttpStatusCode.BadRequest));
            Assert.That(body!.Error!.Message, Does.Contain("fromBytes").And.Contain(disk.SizeBytes!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        });
    }

    /// <summary>Answer lost, growth asked again from the size shown before: the disk grows once.</summary>
    [Test]
    public async Task UpdateConfig_WhenTheSameGrowthIsSentTwice_ShouldGrowTheDiskOnce()
    {
        var shown = (await GetGuestAsync(108)).Disks.First(d => d.Key == "scsi0").SizeBytes;
        var request = new GuestConfigUpdateRequest { DiskResizes = [new DiskResize { Disk = "scsi0", AddGb = 5, FromBytes = shown }] };

        using var first = await _Client.PutAsJsonAsync($"/api/datacenters/{_Datacenter.Id}/guests/108/config", request);
        await WaitUntilAsync(async () => (await GetGuestAsync(108)).Disks.First(d => d.Key == "scsi0").SizeBytes > shown);
        using var again = await _Client.PutAsJsonAsync($"/api/datacenters/{_Datacenter.Id}/guests/108/config", request);
        if (again.IsSuccessStatusCode)
            await WaitUntilAsync(async () => (await GetGuestAsync(108)).Disks.First(d => d.Key == "scsi0").SizeBytes > shown + (5L << 30));
        var after = (await GetGuestAsync(108)).Disks.First(d => d.Key == "scsi0").SizeBytes;

        Assert.Multiple(() =>
        {
            Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(after, Is.EqualTo(shown + (5L << 30)));
        });
    }

    [Test]
    public async Task SetNotes_WhenWrittenThenEmptied_ShouldSetThenRemoveTheProxmoxDescription()
    {
        var path = $"/api/datacenters/{_Datacenter.Id}/guests/107/notes";

        var written = await _Client.PutAsJsonAsync(path, new GuestNotesRequest { Notes = "  Comptabilité.\nContact : Julie Martin.  " });
        var withNote = await GetGuestAsync(107);
        var emptied = await _Client.PutAsJsonAsync(path, new GuestNotesRequest { Notes = "" });
        var withoutNote = await GetGuestAsync(107);
        var tooLong = await _Client.PutAsJsonAsync(path, new GuestNotesRequest { Notes = new string('a', 8193) });

        Assert.Multiple(() =>
        {
            Assert.That(written.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(withNote.Description, Is.EqualTo("Comptabilité.\nContact : Julie Martin."));
            Assert.That(emptied.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(withoutNote.Description, Is.Null.Or.Empty);
            Assert.That(tooLong.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        });
    }

    [Test]
    public async Task RevertPendingConfig_WhenMemoryWaitsForRestart_ShouldShowItThenKeepTheCurrentValue()
    {
        var before = await GetGuestAsync(110);
        _Factory.FakePveState.Guest(before.Summary.Node, "qemu", 110).Pending["memory"] = (before.MemoryMb * 2).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var path = $"/api/datacenters/{_Datacenter.Id}/guests/110/pending/revert";

        var pending = await GetGuestAsync(110);
        var reverted = await _Client.PostAsJsonAsync(path, new PendingRevertRequest("memory"));
        var revertedBody = await reverted.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        var after = await GetGuestAsync(110);
        var again = await _Client.PostAsJsonAsync(path, new PendingRevertRequest("memory"));
        var invalid = await _Client.PostAsJsonAsync(path, new PendingRevertRequest("Memory;rm"));

        Assert.Multiple(() =>
        {
            Assert.That(pending.PendingConfig?.Changes.Select(c => c.Key), Is.EqualTo(new[] { "memory" }));
            Assert.That(revertedBody!.Success, Is.True, revertedBody.Error?.Message);
            Assert.That(after.PendingConfig?.Changes, Is.Empty);
            Assert.That(after.MemoryMb, Is.EqualTo(before.MemoryMb));
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(invalid.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        });
    }

    [Test]
    public async Task SetAgent_WhenTheVmRuns_ShouldWaitForTheRestartThenApplyIt()
    {
        // A running VM with the agent, outside HA, that the other tests do not touch (100 to 115).
        var vmId = 0;
        var ids = _Factory.FakePveState.Resources()
            .Where(r => (string?)r["type"] == "qemu" && (string?)r["status"] == "running" && !r.ContainsKey("hastate"))
            .Select(r => Convert.ToInt32(r["vmid"], System.Globalization.CultureInfo.InvariantCulture))
            .Where(id => id > 115)
            .Order();
        foreach (var id in ids)
        {
            var candidate = await _Client.GetFromJsonAsync<ApiResponse<GuestDetailDto>>($"/api/datacenters/{_Datacenter.Id}/guests/{id}", ApiFactory.Json);
            if (candidate?.Data is { Summary.IsTemplate: false, Agent: true, HaManaged: false })
            {
                vmId = id;
                break;
            }
        }

        Assume.That(vmId, Is.Not.Zero, "une VM en marche avec l'agent dans le faux Proxmox");
        var node = (await GetGuestAsync(vmId)).Summary.Node;

        var set = await _Client.PutAsJsonAsync($"/api/datacenters/{_Datacenter.Id}/guests/{vmId}/agent", new GuestAgentRequest { Enabled = false });
        var setBody = await set.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        var pending = await GetGuestAsync(vmId);
        var current = _Factory.FakePveState.Config(_Factory.FakePveState.Guest(node, "qemu", vmId), current: true).GetValueOrDefault("agent");
        var reboot = await _Client.PostAsJsonAsync($"/api/datacenters/{_Datacenter.Id}/guests/{vmId}/power", new PowerRequest { Action = PowerAction.Reboot });
        await WaitUntilAsync(async () => (await GetGuestAsync(vmId)).PendingConfig is { Changes.Count: 0 });
        var after = await GetGuestAsync(vmId);

        Assert.Multiple(() =>
        {
            Assert.That(setBody!.Success, Is.True, setBody.Error?.Message);
            Assert.That(pending.PendingConfig?.Changes.Select(c => c.Key), Is.EqualTo(new[] { "agent" }), "en attente du redémarrage");
            Assert.That(pending.Agent, Is.False, "la configuration lue porte la valeur à venir, comme Proxmox");
            Assert.That(PendingConfigRules.PendingAgent(pending.PendingConfig?.Changes), Is.False);
            Assert.That(GuestAgentRules.IsEnabled(current), Is.True, "la VM tourne encore avec l'agent");
            Assert.That(reboot.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(after.PendingConfig?.Changes, Is.Empty, "appliqué au redémarrage");
            Assert.That(after.Agent, Is.False);
        });
    }

    /// <summary>
    ///     "Guest agent" tool: a VM with the option disabled shows up in the "missing" group of the Network report read again;
    ///     "Enable the agent" in bulk (a job, one step per VM, no. 1152) enables it and leaves aside a VM that already has it.
    /// </summary>
    [Test]
    public async Task BulkAgentJob_WhenOneVmHasNoAgentAndAnotherHasIt_ShouldListTheFirstThenEnableItAndLeaveTheOtherAlone()
    {
        var candidates = new List<int>();
        var ids = _Factory.FakePveState.Resources()
            .Where(r => (string?)r["type"] == "qemu" && (string?)r["status"] == "running" && !r.ContainsKey("hastate"))
            .Select(r => Convert.ToInt32(r["vmid"], System.Globalization.CultureInfo.InvariantCulture))
            .Where(id => id > 115)
            .Order();
        foreach (var id in ids.Where(_ => candidates.Count < 2))
        {
            var candidate = await _Client.GetFromJsonAsync<ApiResponse<GuestDetailDto>>($"/api/datacenters/{_Datacenter.Id}/guests/{id}", ApiFactory.Json);
            if (candidate?.Data is { Summary.IsTemplate: false, Agent: true, HaManaged: false })
                candidates.Add(id);
        }

        Assume.That(candidates, Has.Count.EqualTo(2), "deux VM en marche avec l'agent dans le faux Proxmox");
        int off = candidates[0], on = candidates[1];
        using var disabled = await _Client.PutAsJsonAsync($"/api/datacenters/{_Datacenter.Id}/guests/{off}/agent", new GuestAgentRequest { Enabled = false });
        var triage = (await _Client.GetFromJsonAsync<ApiResponse<GuestAgentTriageDto>>($"/api/datacenters/{_Datacenter.Id}/guest-agents/triage?refresh=true", ApiFactory.Json))!.Data!;

        using var response = await _Client.PostAsJsonAsync("/api/guests/bulk-agent-job", new BulkAgentRequest
        {
            Targets = new[] { off, on }.Select(id => new GuestTarget { DatacenterId = _Datacenter.Id, VmId = id }).ToList()
        });
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
        Assert.That(body.Success, Is.True, body.Error?.Message);
        await WaitUntilAsync(async () =>
            (await _Client.GetFromJsonAsync<ApiResponse<JobDto>>($"/api/jobs/{body.Data!.Id}", ApiFactory.Json))!.Data!.IsFinished);
        var job = (await _Client.GetFromJsonAsync<ApiResponse<JobDto>>($"/api/jobs/{body.Data!.Id}", ApiFactory.Json))!.Data!;
        var after = await GetGuestAsync(off);

        Assert.Multiple(() =>
        {
            Assert.That(disabled.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(triage.Error, Is.Null);
            Assert.That(triage.Guests, Does.Contain(new GuestAgentStateDto(off, GuestAgentTriageRules.Absent)), "option désactivée : groupe « absent »");
            Assert.That(triage.Guests.Any(g => g.VmId == on && g.Group == GuestAgentTriageRules.Absent), Is.False);
            Assert.That(job.Tool, Is.EqualTo(ToolIds.BulkAgent), "un seul job");
            Assert.That(job.Steps, Has.Count.EqualTo(2), "une étape par VM");
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => s.Message)));
            Assert.That(job.OperationNumber, Does.StartWith("1152"), "n° du geste « agent »");
            Assert.That(after.Agent, Is.True, "option remise à 1");
        });
    }

    [Test]
    public async Task UpdateConfig_WhenNothingChanges_ShouldAnswerValidationError()
    {
        var guest = await GetGuestAsync(110);

        var response = await _Client.PutAsJsonAsync($"/api/datacenters/{_Datacenter.Id}/guests/110/config",
            new GuestConfigUpdateRequest { Cores = guest.Cores });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    [Test]
    public async Task GetAddresses_WhenRunningWithAgent_ShouldListIpWithoutLoopbackOrLinkLocal()
    {
        var vm = await GetAddressesAsync(110);
        var ct = await GetAddressesAsync(200);

        Assert.Multiple(() =>
        {
            Assert.That(vm, Has.Count.EqualTo(1));
            Assert.That(vm[0].Address, Does.StartWith("172.21."));
            Assert.That(ct, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public async Task FileSystems_WhenARunningVmHasItsAgent_ShouldListRealVolumesOnly()
    {
        var volumes = new List<GuestFileSystemDto>();
        foreach (var id in _Factory.FakePveState.RunningGuests())
        {
            var body = await _Client.GetFromJsonAsync<ApiResponse<IReadOnlyList<GuestFileSystemDto>>>(
                $"/api/datacenters/{_Datacenter.Id}/guests/{id}/filesystems", ApiFactory.Json);
            Assert.That(body!.Success, Is.True, body.Error?.Message);
            if (body.Data is { Count: > 0 } found)
            {
                volumes.AddRange(found);
                break;
            }
        }

        Assert.Multiple(() =>
        {
            Assert.That(volumes, Is.Not.Empty, "une VM en marche avec l'agent");
            Assert.That(volumes.Select(v => v.Type), Has.None.EqualTo("tmpfs"), "pseudo-systèmes écartés");
            Assert.That(volumes.All(v => v.Percent is >= 0 and <= 100), Is.True);
        });
    }

    private async Task<IReadOnlyList<GuestIpAddress>> GetAddressesAsync(int vmId)
    {
        var body = await _Client.GetFromJsonAsync<ApiResponse<IReadOnlyList<GuestIpAddress>>>($"/api/datacenters/{_Datacenter.Id}/guests/{vmId}/addresses",
            ApiFactory.Json);
        return body!.Data!;
    }

    [Test]
    public async Task Overview_WhenHaResources_ShouldSummarizeQuorumMasterAndLrm()
    {
        var body = await _Client.GetFromJsonAsync<ApiResponse<DatacenterOverviewDto>>($"/api/datacenters/{_Datacenter.Id}/overview", ApiFactory.Json);
        var ha = body!.Data!.Ha;

        Assert.Multiple(() =>
        {
            Assert.That(ha.Enabled, Is.True);
            Assert.That(ha.Quorate, Is.True);
            Assert.That(ha.MasterNode, Is.Not.Null);
            Assert.That(ha.Lrm, Has.Count.EqualTo(3));
            Assert.That(ha.Lrm.Values, Has.Some.EqualTo("active"));
            Assert.That(ha.Groups, Is.EqualTo(new[] { "prod" }));
        });
    }

    [Test]
    public async Task BulkBackup_WhenTwoVms_ShouldLaunchOneTaskPerVm()
    {
        var response = await _Client.PostAsJsonAsync("/api/guests/bulk-backup", new BulkBackupRequest
        {
            Backup = new BackupRequest { Storage = "pbs" },
            Targets = [new GuestTarget { DatacenterId = _Datacenter.Id, VmId = 112 }, new GuestTarget { DatacenterId = _Datacenter.Id, VmId = 113 }]
        });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<BulkPowerResult>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(body!.Success, Is.True, body.Error?.Message);
            Assert.That(body.Data!.Succeeded, Is.EqualTo(2), string.Join(" | ", body.Data.Items.Select(i => i.Error?.Message)));
            Assert.That(body.Data.Items.All(i => i.Task is not null), Is.True);
        });
    }

    [Test]
    public async Task BulkMigrate_WhenTargetIsSourceOfOneVm_ShouldStartOneJobForTheOther()
    {
        var first = await GetGuestAsync(102);
        var second = await GetGuestAsync(104);
        Assume.That(first.Summary.Node, Is.Not.EqualTo(second.Summary.Node));
        GuestTarget[] targets = [new() { DatacenterId = _Datacenter.Id, VmId = 102, Name = first.Summary.Name }, new() { DatacenterId = _Datacenter.Id, VmId = 104, Name = second.Summary.Name }];

        var planResponse = await _Client.PostAsJsonAsync("/api/guests/bulk-migration-plan", new BulkMigrationPlanRequest { Targets = targets });
        var plan = (await planResponse.Content.ReadFromJsonAsync<ApiResponse<BulkMigrationPlanDto>>(ApiFactory.Json))!;
        var response = await _Client.PostAsJsonAsync("/api/guests/bulk-migrate", new BulkMigrateRequest { TargetNode = second.Summary.Node, Targets = targets });
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;

        Assert.Multiple(() =>
        {
            Assert.That(plan.Success, Is.True, plan.Error?.Message);
            Assert.That(plan.Data!.GuestCount, Is.EqualTo(2));
            Assert.That(plan.Data.SourceNodes, Is.EquivalentTo(new[] { first.Summary.Node, second.Summary.Node }));
            Assert.That(plan.Data.Candidates.Single(c => c.Node == second.Summary.Node).Moving, Is.EqualTo(1), "104 y est déjà : seule 102 part");
            Assert.That(body.Success, Is.True, body.Error?.Message);
            Assert.That(body.Data!.Tool, Is.EqualTo(ToolIds.Migration), "une seule tâche parente");
            Assert.That(body.Data.Steps.Select(s => s.Label), Has.Exactly(1).Contains("(102)"), "une étape par VM qui part");
        });

        await WaitUntilAsync(async () =>
            (await _Client.GetFromJsonAsync<ApiResponse<JobDto>>($"/api/jobs/{body.Data!.Id}", ApiFactory.Json))!.Data!.IsFinished);
        var job = (await _Client.GetFromJsonAsync<ApiResponse<JobDto>>($"/api/jobs/{body.Data!.Id}", ApiFactory.Json))!.Data!;
        Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => s.Message)));
    }

    [Test]
    public async Task BulkPowerJob_WhenThreeVms_ShouldStartOneJobWithOneStepPerVm()
    {
        var running = new List<int>();
        var runningNames = new Dictionary<int, string>();
        for (var id = 100; id <= 115 && running.Count < 3; id++)
        {
            if ((await GetGuestAsync(id)).Summary is { IsRunning: true, IsTemplate: false } summary)
            {
                running.Add(id);
                runningNames[id] = summary.Name;
            }
        }

        Assume.That(running, Has.Count.EqualTo(3), "trois VM en marche dans le faux Proxmox");
        var response = await _Client.PostAsJsonAsync("/api/guests/bulk-power-job", new BulkPowerRequest
        {
            Action = PowerAction.Reboot, Targets = [.. running.Select(id => new GuestTarget { DatacenterId = _Datacenter.Id, VmId = id, Name = runningNames[id] })]
        });
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;

        Assert.Multiple(() =>
        {
            Assert.That(body.Success, Is.True, body.Error?.Message);
            Assert.That(body.Data!.Tool, Is.EqualTo(ToolIds.BulkPower), "un seul job");
            Assert.That(body.Data.Steps, Has.Count.EqualTo(3), "une étape par VM");
            Assert.That(body.Data.Steps.Select(s => s.Label), Has.Exactly(1).Contains($"({running[0]})"));
        });

        await WaitUntilAsync(async () =>
            (await _Client.GetFromJsonAsync<ApiResponse<JobDto>>($"/api/jobs/{body.Data!.Id}", ApiFactory.Json))!.Data!.IsFinished);
        var job = (await _Client.GetFromJsonAsync<ApiResponse<JobDto>>($"/api/jobs/{body.Data!.Id}", ApiFactory.Json))!.Data!;
        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => s.Message)));
            Assert.That(job.Steps.All(s => s is { State: JobState.Ok, Upid: not null }), Is.True, "chaque VM a sa tâche Proxmox");
        });
    }

    /// <summary>
    ///     "Start the N stopped VMs" of the node: the node's startup delay first, then the Proxmox startup order (order 1, then
    ///     order 2), each VM through its individual start.
    /// </summary>
    [Test]
    public async Task BulkPowerJob_WhenStartingAWholeNode_ShouldWaitTheNodeDelayThenFollowTheStartupOrder()
    {
        var stopped = (await _Client.GetFromJsonAsync<ApiResponse<DashboardDto>>($"/api/dashboard?datacenterId={_Datacenter.Id}", ApiFactory.Json))!.Data!.Guests
            .Where(g => g is { IsStopped: true, IsTemplate: false } && g.HaState is null).OrderBy(g => g.VmId).ToList();

        var pair = stopped.GroupBy(g => g.Node).FirstOrDefault(g => g.Count() >= 2)?.Take(2).ToList();
        Assume.That(pair, Is.Not.Null, "deux VM arrêtées sur un même nœud du faux Proxmox");
        var (first, second) = (pair![0], pair[1]);
        _Factory.FakePveState.SetStartup(first.VmId, "order=2");
        _Factory.FakePveState.SetStartup(second.VmId, "order=1");
        _Factory.FakePveState.SetStartallDelay(first.Node, 1);

        var response = await _Client.PostAsJsonAsync("/api/guests/bulk-power-job", new BulkPowerRequest
        {
            Action = PowerAction.Start, WholeNode = true, Targets = [.. pair.Select(g => new GuestTarget { DatacenterId = _Datacenter.Id, VmId = g.VmId, Name = g.Name })]
        });
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
        Assert.That(body.Success, Is.True, body.Error?.Message);
        Assert.That(body.Data!.Steps.Select(s => s.Label), Is.EqualTo(new[]
        {
            StartupOrderSteps.NodeDelayLabel(1), $"{second.Name} ({second.VmId})",
            string.Format(CultureInfo.CurrentCulture, Messages.Startup_Step_Next, ClusterPowerRules.GroupLabel(2)), $"{first.Name} ({first.VmId})"
        }));

        await WaitUntilAsync(async () =>
            (await _Client.GetFromJsonAsync<ApiResponse<JobDto>>($"/api/jobs/{body.Data!.Id}", ApiFactory.Json))!.Data!.IsFinished);
        var job = (await _Client.GetFromJsonAsync<ApiResponse<JobDto>>($"/api/jobs/{body.Data!.Id}", ApiFactory.Json))!.Data!;
        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => s.Message)));
            Assert.That(job.Steps[1].EndedAt, Is.LessThanOrEqualTo(job.Steps[3].StartedAt!.Value), "l'ordre 2 attend la fin de l'ordre 1");
        });
    }

    /// <summary>Bulk snapshot on VMs of two datacenters: refused with a 400 that mentions the bulk action, not a "bulk migration".</summary>
    [Test]
    public async Task BulkSnapshotJob_WhenTheVmsAreInTwoDatacenters_ShouldRefuseWithoutTalkingAboutAMigration()
    {
        var targets = new[] { new GuestTarget { DatacenterId = _Datacenter.Id, VmId = 105 }, new GuestTarget { DatacenterId = "autre-datacenter", VmId = 106 } };

        using var response = await _Client.PostAsJsonAsync("/api/guests/bulk-snapshot-job", new BulkSnapshotRequest { Targets = targets, Name = "snap-lot-test" });
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(body.Error?.Message, Is.EqualTo(Messages.Error_BulkJob_OneDatacenter).And.Not.EqualTo(Messages.Error_BulkMigration_OneDatacenter));
        });
    }

    /// <summary>
    ///     Bulk snapshot (inventory toolbar): a job, one step per VM, each through the single-VM snapshot (RAM only for running
    ///     VMs); a name refused by Proxmox starts nothing.
    /// </summary>
    [Test]
    public async Task BulkSnapshotJob_WhenTwoVms_ShouldStartOneJobWithOneStepPerVmAndRefuseABadName()
    {
        int[] ids = [105, 106];
        var targets = ids.Select(id => new GuestTarget { DatacenterId = _Datacenter.Id, VmId = id }).ToList();

        using var bad = await _Client.PostAsJsonAsync("/api/guests/bulk-snapshot-job", new BulkSnapshotRequest { Targets = targets, Name = "1-faux" });
        var response = await _Client.PostAsJsonAsync("/api/guests/bulk-snapshot-job", new BulkSnapshotRequest
        {
            Targets = targets, Name = "snap-lot-test", Description = "avant la mise à jour", IncludeRam = true
        });
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
        Assert.That(body.Success, Is.True, body.Error?.Message);
        await WaitUntilAsync(async () =>
            (await _Client.GetFromJsonAsync<ApiResponse<JobDto>>($"/api/jobs/{body.Data!.Id}", ApiFactory.Json))!.Data!.IsFinished);
        var job = (await _Client.GetFromJsonAsync<ApiResponse<JobDto>>($"/api/jobs/{body.Data!.Id}", ApiFactory.Json))!.Data!;
        var snapshots = new List<IReadOnlyList<SnapshotDto>>();
        foreach (var id in ids)
            snapshots.Add((await _Client.GetFromJsonAsync<ApiResponse<IReadOnlyList<SnapshotDto>>>($"/api/datacenters/{_Datacenter.Id}/guests/{id}/snapshots", ApiFactory.Json))!.Data!);

        Assert.Multiple(() =>
        {
            Assert.That(bad.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(job.Tool, Is.EqualTo(ToolIds.BulkSnapshot), "un seul job");
            Assert.That(job.Steps, Has.Count.EqualTo(2), "une étape par VM");
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => s.Message)));
            Assert.That(job.OperationNumber, Does.StartWith("1141"), "n° du geste snapshot");
            Assert.That(snapshots.Select(list => list.Any(s => s.Name == "snap-lot-test" && s.Description == "avant la mise à jour")), Is.All.True);
        });
    }

    /// <summary>Grouped actions that stop VMs or remove a safeguard: a VM without the name that was shown is refused before anything.</summary>
    [Test]
    public async Task BulkGestures_WhenATargetHasNoShownName_ShouldRefuseWhatStopsOrRemovesASafeguard()
    {
        IReadOnlyList<GuestTarget> targets = [new GuestTarget { DatacenterId = _Datacenter.Id, VmId = 108 }];
        async Task<HttpStatusCode> PostAsync(string path, object body)
        {
            using var response = await _Client.PostAsJsonAsync($"/api/guests/{path}", body, ApiFactory.Json);
            return response.StatusCode;
        }

        var disabled = await PostAsync("bulk-ha", new BulkHaRequest { Action = BulkHaAction.Disabled, Targets = targets });
        var disabledJob = await PostAsync("bulk-ha-job", new BulkHaRequest { Action = BulkHaAction.Disabled, Targets = targets });
        var removed = await PostAsync("bulk-ha-job", new BulkHaRequest { Action = BulkHaAction.Remove, Targets = targets });
        var unprotected = await PostAsync("bulk-protection-job", new BulkProtectionRequest { Protected = false, Targets = targets });
        var ram = await PostAsync("bulk-ram-reduction", new BulkMemoryRequest
        {
            RestartNow = true, Items = [new GuestMemoryTarget { DatacenterId = _Datacenter.Id, VmId = 108, MemoryMb = 512 }]
        });

        Assert.That(new[] { disabled, disabledJob, removed, unprotected, ram }, Is.All.EqualTo(HttpStatusCode.BadRequest));
    }

    /// <summary>
    ///     Proxmox protection: set from the page (no. 1139), it shows on the page and the Delete window refuses it in advance;
    ///     removed in bulk (a job, one step per VM, same number), it disappears.
    /// </summary>
    [Test]
    public async Task SetProtection_WhenSetOnTheSheetThenRemovedInBulk_ShouldShowItRefuseDeleteThenClearIt()
    {
        int[] ids = [111, 108];
        var targets = new List<GuestTarget>();
        foreach (var id in ids)
            targets.Add(new GuestTarget { DatacenterId = _Datacenter.Id, VmId = id, Name = (await GetGuestAsync(id)).Summary.Name });

        using var set = await _Client.PutAsJsonAsync($"/api/datacenters/{_Datacenter.Id}/guests/111/protection", new GuestProtectionRequest { Protected = true });
        var setBody = (await set.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json))!;
        var protectedVm = await GetGuestAsync(111);
        using var planned = await _Client.PostAsJsonAsync("/api/guests/delete-plan", new GuestDeleteRequest { Targets = [targets[0]] });
        var plan = (await planned.Content.ReadFromJsonAsync<ApiResponse<GuestDeletePlanDto>>(ApiFactory.Json))!.Data!;
        using var response = await _Client.PostAsJsonAsync("/api/guests/bulk-protection-job", new BulkProtectionRequest { Targets = targets, Protected = false });
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
        Assert.That(body.Success, Is.True, body.Error?.Message);
        await WaitUntilAsync(async () =>
            (await _Client.GetFromJsonAsync<ApiResponse<JobDto>>($"/api/jobs/{body.Data!.Id}", ApiFactory.Json))!.Data!.IsFinished);
        var job = (await _Client.GetFromJsonAsync<ApiResponse<JobDto>>($"/api/jobs/{body.Data!.Id}", ApiFactory.Json))!.Data!;
        var after = new List<GuestDetailDto>();
        foreach (var id in ids)
            after.Add(await GetGuestAsync(id));

        Assert.Multiple(() =>
        {
            Assert.That(setBody.Success, Is.True, setBody.Error?.Message);
            Assert.That(setBody.Data?.OperationNumber, Does.StartWith("1139"), "n° du geste protéger");
            Assert.That(protectedVm.Protected, Is.True, "pastille « protégée » sur la fiche");
            Assert.That(plan.Guests.Single().Refusal, Does.Contain("protégée"), "Supprimer refusé avant Proxmox");
            Assert.That(job.Tool, Is.EqualTo(ToolIds.BulkProtection), "un seul job");
            Assert.That(job.Steps, Has.Count.EqualTo(2), "une étape par VM");
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => s.Message)));
            Assert.That(job.OperationNumber, Does.StartWith("1139"));
            Assert.That(after.Select(g => g.Protected), Is.All.False, "protection retirée");
        });
    }

    [Test]
    public async Task Snapshot_WhenTheGuestIsATemplate_ShouldRefuseLikeProxmoxWithoutCallingIt()
    {
        var path = $"/api/datacenters/{_Datacenter.Id}/guests/9001/snapshots";

        using var created = await _Client.PostAsJsonAsync(path, new SnapshotCreateRequest { Name = "essai-modele" });
        var body = (await created.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json))!;
        using var rollback = await _Client.PostAsJsonAsync($"{path}/essai-modele/rollback", new SnapshotRollbackRequest { ConfirmName = "tpl-build-2026-3" });
        var snapshots = (await _Client.GetFromJsonAsync<ApiResponse<IReadOnlyList<SnapshotDto>>>(path, ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body.Error?.Message, Does.Contain("modèle"));
            Assert.That(rollback.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(snapshots.Where(s => s.Name != "current"), Is.Empty);
        });
    }

    [Test]
    public async Task BulkMigrate_WhenEveryVmIsAlreadyOnTheTarget_ShouldRefuse()
    {
        var guest = await GetGuestAsync(104);

        var response = await _Client.PostAsJsonAsync("/api/guests/bulk-migrate", new BulkMigrateRequest
        {
            TargetNode = guest.Summary.Node, Targets = [new GuestTarget { DatacenterId = _Datacenter.Id, VmId = 104, Name = guest.Summary.Name }]
        });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
    }

    [Test]
    public async Task Power_WhenTheStateForbidsIt_ShouldExplainInFrenchAndAuditTheRefusal()
    {
        GuestDetailDto? running = null;
        for (var id = 100; id <= 110 && running is null; id++)
        {
            var guest = await GetGuestAsync(id);
            if (guest.Summary is { IsRunning: true, IsTemplate: false })
                running = guest;
        }

        Assume.That(running, Is.Not.Null, "une VM en marche dans le faux Proxmox");
        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{_Datacenter.Id}/guests/{running!.Summary.VmId}/power",
            new PowerRequest { Action = PowerAction.Start });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        var audit = await _Client.GetFromJsonAsync<ApiResponse<AuditPage>>("/api/audit?action=Start", ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body!.Error?.Message, Does.Contain("« en marche »"), "état en français, pas « running »");
            Assert.That(audit!.Data!.Items.Any(e => !e.Success && e.EntityId == running.Summary.VmId.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                Is.True, "refus audité comme un échec");
        });
    }

    private async Task<GuestDetailDto> GetGuestAsync(int vmId)
    {
        var body = await _Client.GetFromJsonAsync<ApiResponse<GuestDetailDto>>($"/api/datacenters/{_Datacenter.Id}/guests/{vmId}", ApiFactory.Json);
        return body!.Data!;
    }

    private static Task WaitUntilAsync(Func<Task<bool>> condition) => ApiCalls.WaitUntilAsync(condition);
}
