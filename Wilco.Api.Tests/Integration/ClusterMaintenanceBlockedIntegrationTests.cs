using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Mvc.Testing;
using Wilco.Api.Tests.Support;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Cluster maintenance stopped by a blocking step, against the fake Proxmox: a VM locked on the 2nd server asks the
///     three-choice question (move anyway, shut down, stop the update), each choice leads to the right state; "continue anyway"
///     after failed checks really leads to the server's actions (not 0 / 0), the job ends as partial failures and "Resume"
///     starts again from the failed action without counting the redone steps as "not started".
/// </summary>
[TestFixture]
public sealed class ClusterMaintenanceBlockedIntegrationTests
{
    /// <summary>Accelerated API clock (maintenance waits: rereads, spaced retries); the fake Proxmox stays in real time.</summary>
    private readonly ScalableTimeProvider _Clock = new();
    private ApiFactory _Factory = null!;
    /// <summary>Server served with <see cref="_Clock" />: client and services use it.</summary>
    private WebApplicationFactory<Program> _Api = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;

    // One API for the whole class, reset before each test (database, fake cluster, settings).
    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync(o => o with { CephFlags = [], CephRecovery = TimeSpan.Zero });
        _Api = _Factory.WithClock(_Clock);
        _Client = _Api.CreateClient();
    }

    [SetUp]
    public async Task SetUp()
    {
        _Clock.Reset();
        _Clock.Speed = 5;
        await _Factory.ResetSharedAsync(_Api);
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        foreach (var (key, value) in new[] { (MaintenanceSettings.PollSeconds.Key, "1"), (OperationsSettings.LockWaitPollSeconds.Key, "1") })
            Assert.That((await _Client.PutAsJsonAsync($"/api/settings/{key}", new SettingUpdateRequest { Value = value })).StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Api.DisposeAsync();
        await _Factory.DisposeAsync();
    }

    [TestCase(MaintenanceStuckRules.Move)]
    [TestCase(MaintenanceStuckRules.Shutdown)]
    [TestCase(MaintenanceStuckRules.Stop)]
    public async Task StartCluster_WhenAVmIsLockedAtTheSecondServer_ShouldAskTheThreeChoicesAndEachOneLeadToTheRightState(string choice)
    {
        var (order, second) = await OrderAsync();
        var vm = (await GetAsync<MaintenancePreviewDto>($"/api/datacenters/{_Datacenter.Id}/maintenance/{second}/preview?operations={(int)MaintenanceOperations.Evacuate}"))
            .Guests.First(g => g is { Status: "running", Migratable: true, HaMoved: false });
        var job = await StartAsync(order);
        // Locked by a backup right after launch: the initial plan did not see it, the 2nd server finds it in turn.
        _Factory.FakePveState.SetLock(vm.VmId, "backup", refusePlan: true);

        var asked = await DriveAsync(job.Id, j => Question(j) is not null);
        var question = Question(asked)!;
        var checksOfSecond = JobPhases.Groups(asked).Single(g => g.Group == second).Phases[0];

        Assert.Multiple(() =>
        {
            Assert.That(question.Manual!.Choices.Select(c => c.Id), Is.EqualTo(new[] { MaintenanceStuckRules.Move, MaintenanceStuckRules.Shutdown, MaintenanceStuckRules.Ignore, MaintenanceStuckRules.Stop }));
            Assert.That(question.Phase, Is.EqualTo(checksOfSecond.Index), "posée par les vérifications du 2ᵉ serveur");
            Assert.That(question.Manual!.Instruction, Does.Contain(vm.Name).And.Contain("verrouillée (backup)"), "le verrou dit comme tel, pas « ressources locales »");
            Assert.That(question.Manual!.Instruction, Does.Not.Contain("ressources locales"));
            Assert.That(asked.Phases.Any(p => p.AwaitingDecision), Is.False, "une question, pas un échec muet");
        });

        await ChooseAsync(job.Id, question.Index, choice);
        if (choice == MaintenanceStuckRules.Stop)
        {
            var stopped = await DriveAsync(job.Id, j => j.IsFinished);
            var onSecond = JobPhases.Groups(stopped).Single(g => g.Group == second).Phases.Skip(1).SelectMany(p => JobPhases.StepsOf(stopped, p.Index));
            Assert.Multiple(() =>
            {
                Assert.That(stopped.State, Is.AnyOf(JobState.Cancelled, JobState.Error), "mise à jour arrêtée à la demande");
                Assert.That(onSecond.Where(s => s.State is JobState.Ok or JobState.Running), Is.Empty, "rien n'est évacué, mis à jour ni redémarré sur le 2ᵉ serveur");
            });
            return;
        }

        // The migration (or stop) of the VM waits for its lock: in yellow, or ("move anyway") the end of the backup told in one
        // line, same target; the backup ends.
        var backupWait = string.Format(System.Globalization.CultureInfo.CurrentCulture, global::Entities.Resources.Messages.Maintenance_BackupLock_Waiting, $"{vm.Name} ({vm.VmId})");
        var done = await DriveAsync(job.Id, j => j.IsFinished, tick: j =>
        {
            if (j.Steps.Any(s => s.Watch is not null || s.Message == backupWait))
                _Factory.FakePveState.SetLock(vm.VmId, null);
            return Task.CompletedTask;
        });
        var evacuate = JobPhases.Groups(done).Single(g => g.Group == second).Phases.Single(p => JobPhases.ShortLabel(p) == MaintenancePlanner.Label(MaintenanceOperations.Evacuate));
        var wanted = JobPhases.StepsOf(done, evacuate.Index).Where(s => s.Label.Contains(vm.Name, StringComparison.Ordinal)).ToList();
        var back = (await GetAsync<GuestDetailDto>($"/api/datacenters/{_Datacenter.Id}/guests/{vm.VmId}")).Summary;
        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.AnyOf(JobState.Ok, JobState.Warning), Failures(done));
            Assert.That(wanted, Is.Not.Empty, "la VM a son geste dans l'évacuation");
            Assert.That(wanted.Select(s => s.State), Is.All.EqualTo(JobState.Ok), Failures(done));
            Assert.That(wanted[0].Label, choice == MaintenanceStuckRules.Move ? Does.Contain("→") : Does.Not.Contain("→"), "déplacée, ou éteinte sur place");
            Assert.That(back.Node, Is.EqualTo(second), "ramenée à la fin");
            Assert.That(back.Status, Is.EqualTo("running"), "redémarrée à la récupération si elle avait été éteinte");
        });
    }

    [Test]
    public async Task StartCluster_WhenABackupRunsOnTheSecondServerAtItsChecks_ShouldWaitItsEndWithoutAskingThenGoOn()
    {
        var (order, second) = await OrderAsync();
        var vm = (await GetAsync<MaintenancePreviewDto>($"/api/datacenters/{_Datacenter.Id}/maintenance/{second}/preview?operations={(int)MaintenanceOperations.Evacuate}"))
            .Guests.First(g => g is { Status: "running", Migratable: true, HaMoved: false });
        var job = await StartAsync(order);
        // Backup started right after "Run": the checks of the 2nd server find it in progress.
        var upid = _Factory.FakePveState.StartBackup(vm.VmId);
        var waiting = string.Format(System.Globalization.CultureInfo.CurrentCulture, global::Entities.Resources.Messages.Maintenance_Checks_BackupWaiting, second,
            global::Entities.Services.ObjectList.Block(vm.VmId.ToString(System.Globalization.CultureInfo.InvariantCulture)), Durations.Format(TimeSpan.FromMinutes(1)));
        var waitedPrefix = global::Entities.Resources.Messages.Maintenance_Checks_BackupWaited.Split('{')[0];
        var sawWaiting = false;
        var asked = false;

        var done = await DriveAsync(job.Id, j => j.IsFinished, tick: j =>
        {
            asked |= Question(j) is not null;
            // End of the backup a few polls after the waiting line.
            if (j.Steps.Any(s => s.Message == waiting))
            {
                sawWaiting = true;
                _Factory.FakePveState.EndBackup(upid);
            }

            return Task.CompletedTask;
        });
        var checksOfSecond = JobPhases.StepsOf(done, JobPhases.Groups(done).Single(g => g.Group == second).Phases[0].Index);
        var back = (await GetAsync<GuestDetailDto>($"/api/datacenters/{_Datacenter.Id}/guests/{vm.VmId}")).Summary;
        Assert.Multiple(() =>
        {
            Assert.That(asked, Is.False, "une sauvegarde qui finit : aucune question");
            Assert.That(sawWaiting, Is.True, "l'attente dite en une ligne");
            Assert.That(checksOfSecond.Select(s => s.State), Is.All.AnyOf(JobState.Ok, JobState.Warning), Failures(done));
            Assert.That(checksOfSecond.Select(s => s.Message), Has.Some.StartsWith(waitedPrefix), "vérification refaite sur l'état relu");
            Assert.That(done.State, Is.AnyOf(JobState.Ok, JobState.Warning), Failures(done));
            Assert.That(back.Node, Is.EqualTo(second), "ramenée à la fin");
        });
    }

    [Test]
    public async Task StartCluster_WhenTheChecksFailAndAnAdminContinues_ShouldRunTheGesturesOfTheServerEndPartialThenResumeFromTheFailedStep()
    {
        var (order, second) = await OrderAsync();
        var job = await StartAsync(order);
        var returnLabel = MaintenancePlanner.Label(MaintenanceOperations.Return);

        // Ceph degrades while the 1st server brings back its VMs: the checks of the 2nd server refuse it in turn.
        await DriveAsync(job.Id, j => JobPhases.Groups(j)[0].Phases.Any(p => JobPhases.ShortLabel(p) == returnLabel && p.State == JobState.Running));
        _Factory.FakePveState.SetCephIncident(FakeCephIncident.OneOsdDown);
        var failed = await DriveAsync(job.Id, j => JobPhases.AwaitingDecision(j) is not null);
        _Factory.FakePveState.SetCephIncident();
        var response = await _Client.PostAsync($"/api/jobs/{job.Id}/continue", null);
        var done = await DriveAsync(job.Id, j => j.IsFinished);

        var ofSecond = JobPhases.Groups(done).Single(g => g.Group == second).Phases;
        var gestures = ofSecond.Skip(1).Where(p => JobPhases.StepsOf(done, p.Index).Count > 0).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(JobPhases.AwaitingDecision(failed)?.Group, Is.EqualTo(second), Failures(failed));
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(gestures, Is.Not.Empty, "« Continuer quand même » mène aux gestes du serveur, pas à 0 / 0");
            Assert.That(gestures.SelectMany(p => JobPhases.StepsOf(done, p.Index)).Count(s => s.State is JobState.Ok or JobState.Warning), Is.GreaterThan(0));
            Assert.That(done.State, Is.EqualTo(JobState.Warning), "échecs partiels : la vérification en échec reste dite");
            Assert.That(JobResume.CanResume(done), Is.True, "« Reprendre » proposé aussi après des échecs partiels");
        });

        var resume = await _Client.PostAsync($"/api/datacenters/{_Datacenter.Id}/maintenance/resume/{job.Id}", null);
        var resumed = await DriveAsync(job.Id, j => j.IsFinished);
        Assert.Multiple(() =>
        {
            Assert.That(resume.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(resumed.State, Is.AnyOf(JobState.Ok, JobState.Warning), Failures(resumed));
            Assert.That(resumed.Steps.Any(s => s.Resumed), Is.True, "l'étape en échec est gardée dans l'historique");
            Assert.That(JobRules.NotLaunched(resumed), Is.EqualTo(resumed.Steps.Count(s => s.State is JobState.Skipped or JobState.Cancelled && !s.Resumed)),
                "seules les étapes jamais refaites restent « non lancées »");
            Assert.That(JobResume.FirstToRedo(resumed), Is.Null, "plus rien à reprendre");
        });
    }

    private async Task<(IReadOnlyList<string> Order, string Second)> OrderAsync()
    {
        var preview = await GetAsync<ClusterUpdatePreviewDto>($"/api/datacenters/{_Datacenter.Id}/maintenance/cluster/preview");
        var order = preview.Nodes.Where(n => !n.UpToDate).Concat(preview.Nodes.Where(n => n.UpToDate)).Select(n => n.Node).ToList();
        return (order, order[1]);
    }

    private async Task<JobDto> StartAsync(IReadOnlyList<string> order)
    {
        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{_Datacenter.Id}/maintenance/cluster",
            new ClusterUpdateRequest { UpdateMode = MaintenanceUpdateMode.Manual, Order = order, ArrivalStorages = order.ToDictionary(n => n, _ => "ceph-vm", StringComparer.Ordinal) }, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }

    /// <summary>Step that asks the "VM that cannot leave" choice question.</summary>
    private static JobStepDto? Question(JobDto job) => job.Steps.FirstOrDefault(s => s is { State: JobState.Waiting, Manual.Choices.Count: > 0 });

    private async Task ChooseAsync(string id, int index, string choice)
    {
        var response = await _Client.PostAsJsonAsync($"/api/jobs/{id}/steps/{index}/manual",
            new JobManualRequest { Resolution = JobManualResolution.Done, Choice = choice }, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
    }

    /// <summary>Drives the job until the condition: each manual action without choice gets "Done"; a choice question waits for the test.</summary>
    private async Task<JobDto> DriveAsync(string id, Func<JobDto, bool> until, Func<JobDto, Task>? tick = null)
    {
        var deadline = DateTime.UtcNow.AddSeconds(400);
        var answered = new HashSet<int>();
        while (DateTime.UtcNow < deadline)
        {
            var job = await GetAsync<JobDto>($"/api/jobs/{id}");
            if (until(job))
                return job;
            if (tick is not null)
                await tick(job);
            foreach (var step in job.Steps.Where(s => s is { State: JobState.Waiting, Manual.Choices.Count: 0 } && !answered.Contains(s.Index)))
            {
                var response = await _Client.PostAsJsonAsync($"/api/jobs/{id}/steps/{step.Index}/manual", new JobManualRequest { Resolution = JobManualResolution.Done }, ApiFactory.Json);
                var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
                Assert.That(body!.Success, Is.True, body.Error?.Message);
                answered.Add(step.Index);
            }

            await Task.Delay(200);
        }

        var last = await GetAsync<JobDto>($"/api/jobs/{id}");
        Assert.Fail($"Le job {id} n'est pas arrivé à temps : " + string.Join(" | ", last.Phases.Select(p => $"{p.Label}={p.State}")) + " ; " + Failures(last));
        throw new InvalidOperationException("inaccessible");
    }

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);

    private static string Failures(JobDto job) =>
        string.Join(" ; ", job.Phases.Where(p => p.Message is not null).Select(p => $"[{p.Label}] {p.Message}")
            .Concat(job.Steps.Where(s => s.State is JobState.Error or JobState.Warning).Select(s => $"{s.Label} : {s.Message}")));
}
