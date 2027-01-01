using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Resources;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Write done by Proxmox whose answer is lost, or state unreadable right after: nothing set by the maintenance (backups cut, noout)
///     is left behind at the end.
/// </summary>
public sealed partial class MaintenanceIntegrationTests
{
    private const string SoonJob = "bientot";

    [Test]
    public async Task Start_WhenTheAnswerOfTheBackupPauseIsLostAndTheStateUnreadable_ShouldStillResumeTheBackupAtControl()
    {
        var dc = await SetUpAsync(o => o);
        await CreateSoonBackupAsync(dc.Id);
        var state = _Factory.FakePveState;
        state.OnWrite = (method, path) =>
        {
            if (method != "PUT" || !path.Contains("/cluster/backup/", StringComparison.Ordinal))
                return WriteFault.None;
            state.OnWrite = null;
            state.UnreadablePath = "/cluster/backup";
            return WriteFault.AnswerLost;
        };

        var job = await StartAsync(dc.Id, _PauseThenControl);
        var gate = await WaitAsync(job.Id, j => j.IsFinished || j.Steps.Any(s => s is { State: JobState.Waiting, Manual.Gate: true }));
        state.UnreadablePath = null;
        var cut = await SoonBackupAsync(dc.Id);
        await ResolveAsync(job.Id, gate.Steps.First(s => s.State == JobState.Waiting).Index, JobManualResolution.Done);
        var done = await FinishAsync(job.Id);
        var after = await SoonBackupAsync(dc.Id);

        Assert.Multiple(() =>
        {
            Assert.That(cut.Enabled, Is.False, "Proxmox a bien coupé la sauvegarde, sans que wilco reçoive la réponse");
            Assert.That(after.Enabled, Is.True, $"sauvegarde laissée coupée : {string.Join(" | ", done.Steps.Select(s => $"{s.Label} : {s.Message}"))}");
        });
    }

    [Test]
    public async Task Start_WhenTheBackupsAreUnreadableAtControl_ShouldNotCallThemResumedAndResumeThemOnRetry()
    {
        var dc = await SetUpAsync(o => o);
        await CreateSoonBackupAsync(dc.Id);
        var state = _Factory.FakePveState;

        var job = await StartAsync(dc.Id, _PauseThenControl);
        var gate = await WaitAsync(job.Id, j => j.IsFinished || j.Steps.Any(s => s is { State: JobState.Waiting, Manual.Gate: true }));
        state.UnreadablePath = "/cluster/backup";
        await ResolveAsync(job.Id, gate.Steps.First(s => s.State == JobState.Waiting).Index, JobManualResolution.Done);
        var control = await WaitAsync(job.Id, j => j.IsFinished || j.Phases.Any(p => p.AwaitingDecision));
        state.UnreadablePath = null;
        if (!control.IsFinished)
        {
            using var retried = await _Client.PostAsync($"/api/jobs/{job.Id}/retry-phase", null);
            Assert.That(retried.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            await WaitAsync(job.Id, j => j.IsFinished);
        }

        var after = await SoonBackupAsync(dc.Id);
        Assert.Multiple(() =>
        {
            Assert.That(control.Steps.Where(s => s.Label == Messages.Maintenance_Step_BackupsResume).Select(s => s.Message),
                Has.None.EqualTo(Messages.Maintenance_BackupsAlreadyOn), "rien n'a pu être lu");
            Assert.That(after.Enabled, Is.True, "sauvegarde laissée coupée");
        });
    }

    [TestCase(1, false)]
    [TestCase(int.MaxValue, true)]
    public async Task Start_WhenProxmoxRefusesToTurnTheBackupsBackOn_ShouldTryAgainThenSayWhichAreOff(int refusals, bool stillOff)
    {
        var dc = await SetUpAsync(o => o);
        await CreateSoonBackupAsync(dc.Id);
        var state = _Factory.FakePveState;

        var job = await StartAsync(dc.Id, _PauseThenControl);
        var gate = await WaitAsync(job.Id, j => j.IsFinished || j.Steps.Any(s => s is { State: JobState.Waiting, Manual.Gate: true }));
        state.OnWrite = (method, path) => method == "PUT" && path.Contains("/cluster/backup/", StringComparison.Ordinal) && refusals-- > 0 ? WriteFault.Refused : WriteFault.None;
        await ResolveAsync(job.Id, gate.Steps.First(s => s.State == JobState.Waiting).Index, JobManualResolution.Done);
        var control = await WaitAsync(job.Id, j => j.IsFinished || j.Phases.Any(p => p.AwaitingDecision));
        state.OnWrite = null;
        var after = await SoonBackupAsync(dc.Id);
        if (!control.IsFinished)
            await _Client.PostAsync($"/api/jobs/{job.Id}/cancel", null);

        Assert.Multiple(() =>
        {
            Assert.That(after.Enabled, Is.EqualTo(!stillOff));
            var resume = control.Steps.Single(s => s.Label == Messages.Maintenance_Step_BackupsResume);
            Assert.That(resume.State, Is.EqualTo(stillOff ? JobState.Error : JobState.Ok), resume.Message);
            Assert.That(resume.Message, Does.Contain(SoonJob));
            if (stillOff)
                Assert.That(resume.Message, Does.Contain(Messages.Maintenance_BackupsStillOff.Split('}')[1].Split('{')[0]));
        });
    }

    [Test]
    public async Task Start_WhenTheAnswerOfNooutIsLost_ShouldRemoveItAtTheEnd()
    {
        var dc = await SetUpAsync(o => o);
        var state = _Factory.FakePveState;
        state.OnWrite = LoseNoout(state, unreadableAfter: false);

        var job = await StartAsync(dc.Id, new MaintenanceRequest { Operations = MaintenanceOperations.Prepare | MaintenanceOperations.Control });
        var done = await FinishAsync(job.Id);

        Assert.That(state.CephFlag("noout"), Is.Zero, $"noout laissé sur Ceph : {string.Join(" | ", done.Steps.Select(s => $"{s.Label} : {s.Message}"))}");
    }

    [Test]
    public async Task Resume_WhenTheAnswerOfNooutWasLostAndTheMaintenanceStopped_ShouldRemoveItAtTheEnd()
    {
        var dc = await SetUpAsync(o => o);
        var state = _Factory.FakePveState;
        state.OnWrite = LoseNoout(state, unreadableAfter: true);

        var job = await StartAsync(dc.Id, new MaintenanceRequest { Operations = MaintenanceOperations.Prepare | MaintenanceOperations.Control });
        await WaitAsync(job.Id, j => j.IsFinished || j.Phases.Any(p => p.AwaitingDecision));
        await _Client.PostAsync($"/api/jobs/{job.Id}/cancel", null);
        var stopped = await WaitAsync(job.Id, j => j.IsFinished);
        state.UnreadablePath = null;
        using var resumed = await _Client.PostAsync($"/api/datacenters/{dc.Id}/maintenance/resume/{job.Id}", null);
        var body = await resumed.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, $"{body.Error?.Message} ({Failures(stopped)})");
        var done = await FinishAsync(job.Id);

        Assert.That(state.CephFlag("noout"), Is.Zero, $"noout laissé sur Ceph : {string.Join(" | ", done.Steps.Select(s => $"{s.Label} : {s.Message}"))}");
    }

    /// <summary>"Prepare" (backups cut), then "Check" behind its green light.</summary>
    private static readonly MaintenanceRequest _PauseThenControl = new()
    {
        Operations = MaintenanceOperations.Prepare | MaintenanceOperations.Control, ManualOperations = MaintenanceOperations.Control
    };

    /// <summary>The first "noout = 1" is applied by Ceph, its answer never comes back.</summary>
    private static Func<string, string, WriteFault> LoseNoout(FakePveState state, bool unreadableAfter) => (method, path) =>
    {
        if (method != "PUT" || !path.EndsWith("/ceph/flags/noout", StringComparison.Ordinal))
            return WriteFault.None;
        state.OnWrite = null;
        if (unreadableAfter)
            state.UnreadablePath = "/ceph/flags";
        return WriteFault.AnswerLost;
    };

    /// <summary>Job driven to its end; a subtask in failure is tried again once.</summary>
    private async Task<JobDto> FinishAsync(string id)
    {
        var job = await WaitAsync(id, j => j.IsFinished || j.Phases.Any(p => p.AwaitingDecision));
        if (job.IsFinished)
            return job;
        using var retried = await _Client.PostAsync($"/api/jobs/{id}/retry-phase", null);
        Assert.That(retried.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        return await WaitAsync(id, j => j.IsFinished);
    }

    /// <summary>Backup of the node due in an hour: "Prepare" cuts it.</summary>
    private async Task CreateSoonBackupAsync(string dcId)
    {
        var url = $"/api/datacenters/{dcId}/cluster-config/backup-jobs";
        var storages = await GetAsync<BackupJobsDto>(url);
        using var created = await _Client.PostAsJsonAsync(url, new BackupJobRequest
        {
            Id = SoonJob, Schedule = DateTimeOffset.Now.AddHours(1).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture),
            Storage = storages.Storages[0], Selection = BackupSelection.All, Comment = SoonJob, Node = Node
        }, ApiFactory.Json);
        Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    private async Task<BackupJobDto> SoonBackupAsync(string dcId) =>
        (await GetAsync<BackupJobsDto>($"/api/datacenters/{dcId}/cluster-config/backup-jobs")).Jobs.Single(j => j.Id == SoonJob);
}
