using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Mvc.Testing;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Cluster maintenance: a VM to be shut down refuses to stop on the 2nd node. "Leave it
///     running" goes on evacuating the other VMs; before the update, the node is rechecked: never an action on a node that still has
///     a running VM, three choices (force stop, move to the next node, stop the maintenance).
/// </summary>
[TestFixture]
public sealed class ClusterMaintenanceStubbornVmIntegrationTests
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

    [Test]
    public async Task StartCluster_WhenAVmRefusesToStopAndIsLeftRunning_ShouldMoveTheOtherVmsThenNeverUpdateTheNode()
    {
        var (job, second, stubborn, others) = await LeaveTheStubbornVmRunningAsync();

        var asked = await DriveAsync(job.Id, j => EmptyQuestion(j) is not null || j.IsFinished || j.Phases.Any(p => p.AwaitingDecision));
        var question = EmptyQuestion(asked);
        var guests = await GuestsAsync();
        var stopStep = asked.Steps.Single(s => s.Label == StopLabel(stubborn));

        Assert.Multiple(() =>
        {
            Assert.That(question, Is.Not.Null, "étape bloquante « nœud vide » attendue : " + Failures(asked));
            Assert.That(question?.Manual!.Choices.Select(c => c.Id),
                Is.EqualTo(new[] { GuestStopRules.ForceStop, GuestStopRules.SkipNode, GuestStopRules.StopMaintenance }), "VM choisie pour l'arrêt, pas de relance à 0 VM");
            Assert.That(question?.Manual!.Instruction, Does.Contain(stubborn.Name).And.Contain(second), "la VM et le nœud nommés");
            Assert.That(asked.Phases.Any(p => p.AwaitingDecision), Is.False, "pas de « continuer quand même »");
            Assert.That(guests.Where(g => others.Contains(g.VmId)).Select(g => g.Node), Has.None.EqualTo(second), "les autres VM sont parties");
            Assert.That(stopStep.Message, Does.Contain(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Shutdown_LeftRunning, stubborn.Name)));
            Assert.That(UpdateSteps(asked, second).Where(s => s.State is JobState.Ok or JobState.Running or JobState.Waiting), Is.Empty,
                "aucune mise à jour sur un nœud qui a une VM allumée");
        });
    }

    [Test]
    public async Task EmptyNodeCheck_WhenForceStopIsChosen_ShouldStopTheVmThenUpdateTheNode()
    {
        var (job, second, stubborn, _) = await LeaveTheStubbornVmRunningAsync();
        var question = EmptyQuestion(await DriveAsync(job.Id, j => EmptyQuestion(j) is not null || j.IsFinished))!;

        await ChooseAsync(job.Id, question.Index, GuestStopRules.ForceStop);
        var done = await DriveAsync(job.Id, j => j.IsFinished);
        var back = (await GuestsAsync()).Single(g => g.VmId == stubborn.VmId);

        Assert.Multiple(() =>
        {
            Assert.That(done.Steps.Where(s => s.State == JobState.Error), Is.Empty, Failures(done));
            Assert.That(UpdateSteps(done, second).Select(s => s.State), Has.Some.EqualTo(JobState.Ok), "le nœud vidé est mis à jour");
            Assert.That(back.IsRunning, Is.True, "rallumée au retour");
        });
    }

    [Test]
    public async Task EmptyNodeCheck_WhenSkipNodeIsChosen_ShouldLeaveTheNodeBringTheVmsBackAndUpdateTheNextOne()
    {
        var (job, second, _, others) = await LeaveTheStubbornVmRunningAsync();
        var question = EmptyQuestion(await DriveAsync(job.Id, j => EmptyQuestion(j) is not null || j.IsFinished))!;

        await ChooseAsync(job.Id, question.Index, GuestStopRules.SkipNode);
        var done = await DriveAsync(job.Id, j => j.IsFinished);
        var guard = done.Steps.Single(s => s.Index == question.Index);
        var third = JobPhases.Groups(done).Select(g => g.Group).Last();
        var guests = await GuestsAsync();

        Assert.Multiple(() =>
        {
            Assert.That(done.Steps.Where(s => s.State == JobState.Error), Is.Empty, Failures(done));
            Assert.That(guard.Message, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_NodeBusy_Skipped, second)));
            Assert.That(UpdateSteps(done, second).Where(s => s.State is JobState.Ok or JobState.Running), Is.Empty, "nœud pas touché");
            Assert.That(UpdateSteps(done, third).Select(s => s.State), Has.Some.EqualTo(JobState.Ok), "le nœud suivant est mis à jour");
            Assert.That(guests.Where(g => others.Contains(g.VmId)).Select(g => g.Node), Is.All.EqualTo(second), "les VM déplacées sont revenues");
        });
    }

    [Test]
    public async Task EmptyNodeCheck_WhenStopMaintenanceIsChosen_ShouldEndTheJobWithoutTouchingAnyOtherNode()
    {
        var (job, second, _, _) = await LeaveTheStubbornVmRunningAsync();
        var question = EmptyQuestion(await DriveAsync(job.Id, j => EmptyQuestion(j) is not null || j.IsFinished))!;

        await ChooseAsync(job.Id, question.Index, GuestStopRules.StopMaintenance);
        var done = await DriveAsync(job.Id, j => j.IsFinished);
        var third = JobPhases.Groups(done).Select(g => g.Group).Last();

        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.AnyOf(JobState.Cancelled, JobState.Error), "maintenance arrêtée à la demande");
            Assert.That(UpdateSteps(done, second).Where(s => s.State is JobState.Ok or JobState.Running), Is.Empty);
            Assert.That(UpdateSteps(done, third).Where(s => s.State is JobState.Ok or JobState.Running), Is.Empty, "rien sur le nœud suivant");
        });
    }

    // ------------------------------------------------------------------------------------------------

    /// <summary>Started with a VM of the 2nd node to shut down, whose three stops fail; at the question, "leave it running and continue".</summary>
    private async Task<(JobDto Job, string Second, MaintenanceGuestDto Stubborn, IReadOnlyList<int> Others)> LeaveTheStubbornVmRunningAsync()
    {
        var preview = await GetAsync<ClusterUpdatePreviewDto>($"/api/datacenters/{_Datacenter.Id}/maintenance/cluster/preview");
        var order = preview.Nodes.Where(n => !n.UpToDate).Concat(preview.Nodes.Where(n => n.UpToDate)).Select(n => n.Node).ToList();
        var second = order[1];
        var movable = (await GetAsync<MaintenancePreviewDto>($"/api/datacenters/{_Datacenter.Id}/maintenance/{second}/preview?operations={(int)MaintenanceOperations.Evacuate}"))
            .Guests.Where(g => g is { Status: "running", Migratable: true, HaMoved: false }).ToList();
        var stubborn = movable[0];
        var others = movable.Skip(1).Select(g => g.VmId).ToList();
        Assert.That(others, Is.Not.Empty, "d'autres VM à déplacer sur ce nœud");
        _Factory.FakePveState.FailPower(stubborn.VmId, shutdowns: 2, stops: 1);

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{_Datacenter.Id}/maintenance/cluster",
            new ClusterUpdateRequest { UpdateMode = MaintenanceUpdateMode.Manual, Order = order, ShutdownVmIds = [stubborn.VmId], ArrivalStorages = order.ToDictionary(n => n, _ => "ceph-vm", StringComparer.Ordinal) }, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        var job = body.Data!;

        var asked = await DriveAsync(job.Id, j => StopQuestion(j, stubborn) is not null || j.IsFinished || j.Phases.Any(p => p.AwaitingDecision));
        var question = StopQuestion(asked, stubborn);
        Assert.That(question, Is.Not.Null, "question à choix attendue après les essais : " + Failures(asked));
        Assert.That(question!.Manual!.Choices.Select(c => c.Id), Is.EqualTo(new[] { GuestStopRules.Retry, GuestStopRules.LeaveRunning }), "déjà forcé : pas de « Forcer »");
        await ChooseAsync(job.Id, question.Index, GuestStopRules.LeaveRunning);
        return (job, second, stubborn, others);
    }

    private static string StopLabel(MaintenanceGuestDto guest) => string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Step_Shutdown, guest.Name, guest.VmId);

    private static JobStepDto? StopQuestion(JobDto job, MaintenanceGuestDto guest) =>
        job.Steps.FirstOrDefault(s => s is { State: JobState.Waiting, Manual: not null } && s.Label == StopLabel(guest));

    private static JobStepDto? EmptyQuestion(JobDto job) =>
        job.Steps.FirstOrDefault(s => s is { State: JobState.Waiting, Manual.Choices.Count: > 0 } && s.Manual.Choices.Any(c => c.Id == GuestStopRules.SkipNode));

    private static List<JobStepDto> UpdateSteps(JobDto job, string node) =>
    [
        .. JobPhases.Groups(job).Single(g => g.Group == node).Phases
            .Where(p => JobPhases.ShortLabel(p) == MaintenancePlanner.Label(MaintenanceOperations.Update))
            .SelectMany(p => JobPhases.StepsOf(job, p.Index))
            .Where(s => s.Label == string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Step_Update, node))
    ];

    private async Task ChooseAsync(string id, int index, string choice)
    {
        var response = await _Client.PostAsJsonAsync($"/api/jobs/{id}/steps/{index}/manual",
            new JobManualRequest { Resolution = JobManualResolution.Done, Choice = choice }, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
    }

    /// <summary>Drives the job until the condition: each manual action without choice gets "Done"; a choice question waits for the test.</summary>
    private async Task<JobDto> DriveAsync(string id, Func<JobDto, bool> until)
    {
        var deadline = DateTime.UtcNow.AddSeconds(400);
        var answered = new HashSet<int>();
        while (DateTime.UtcNow < deadline)
        {
            var job = await GetAsync<JobDto>($"/api/jobs/{id}");
            if (until(job))
                return job;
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

    private async Task<IReadOnlyList<GuestSummary>> GuestsAsync() =>
        (await GetAsync<DashboardDto>($"/api/dashboard?datacenterId={_Datacenter.Id}")).Guests;

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);

    private static string Failures(JobDto job) =>
        string.Join(" ; ", job.Phases.Where(p => p.Message is not null).Select(p => $"[{p.Label}] {p.Message}")
            .Concat(job.Steps.Where(s => s.State is JobState.Error or JobState.Warning or JobState.Waiting).Select(s => $"{s.Label} : {s.Message}")));
}
