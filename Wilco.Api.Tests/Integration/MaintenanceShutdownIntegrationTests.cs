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
///     Shutdown of a VM during maintenance, against the fake Proxmox: clean shutdowns that fail then a forced stop that succeeds, with
///     nobody involved; three failures, a question: retry or leave it running.
/// </summary>
[TestFixture]
public sealed class MaintenanceShutdownIntegrationTests
{
    private const string Node = "pve-node-03";

    /// <summary>Accelerated API clock (maintenance waits: rereads, spaced retries); the fake Proxmox stays in real time.</summary>
    private readonly ScalableTimeProvider _Clock = new();
    private ApiFactory _Factory = null!;
    /// <summary>Server served with <see cref="_Clock" />: client and services use it.</summary>
    private WebApplicationFactory<Program> _Api = null!;
    private HttpClient _Client = null!;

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
    public Task SetUp()
    {
        _Clock.Reset();
        _Clock.Speed = 5;
        return _Factory.ResetSharedAsync(_Api);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Api.DisposeAsync();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Maintenance_WhenTheCleanShutdownFailsTwice_ShouldForceTheThirdTryWithoutAnybody()
    {
        var dc = await SetUpAsync();
        var chosen = await ChosenAsync(dc.Id);
        _Factory.FakePveState.FailPower(chosen.VmId, shutdowns: 2);

        var job = await StartAsync(dc.Id, chosen.VmId);
        var done = await WaitAsync(job.Id, j => j.IsFinished || j.Steps.Any(s => s.State == JobState.Waiting) || j.Phases.Any(p => p.AwaitingDecision));
        var step = done.Steps.Single(s => s.Label == StepLabel(chosen));
        var after = (await GuestsAsync(dc.Id)).Single(g => g.VmId == chosen.VmId);

        Assert.Multiple(() =>
        {
            Assert.That(done.IsFinished, Is.True, Failures(done));
            Assert.That(done.Steps.Where(s => s.State == JobState.Error), Is.Empty, Failures(done));
            Assert.That(step.State, Is.EqualTo(JobState.Warning), "arrêt forcé : à regarder");
            Assert.That(step.Message, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Shutdown_Forced, chosen.Name, 3, 3)));
            Assert.That(after.IsRunning, Is.True, "rallumée à la récupération");
        });
    }

    [Test]
    public async Task Maintenance_WhenAllTriesFail_ShouldAskRetryOrLeaveRunningThenEndOnRetryOnceTheVmIsStoppedByHand()
    {
        var dc = await SetUpAsync();
        var chosen = await ChosenAsync(dc.Id);
        _Factory.FakePveState.FailPower(chosen.VmId, shutdowns: 2, stops: 1);

        var job = await StartAsync(dc.Id, chosen.VmId);
        var waiting = await WaitAsync(job.Id, j => j.IsFinished || j.Steps.Any(s => s is { State: JobState.Waiting, Manual: not null }));
        var asked = waiting.Steps.FirstOrDefault(s => s is { State: JobState.Waiting, Manual: not null });
        Assert.That(asked, Is.Not.Null, Failures(waiting));
        // The person shuts it down themselves (the 4th shutdown no longer fails), then "Retry": the step sees it stopped.
        await StopByHandAsync(chosen.VmId);
        await ChooseAsync(job.Id, asked!.Index, GuestStopRules.Retry);
        var done = await WaitAsync(job.Id, j => j.IsFinished || j.Phases.Any(p => p.AwaitingDecision));
        var step = done.Steps.Single(s => s.Index == asked.Index);

        Assert.Multiple(() =>
        {
            Assert.That(asked.Label, Is.EqualTo(StepLabel(chosen)));
            Assert.That(asked.Manual!.Instruction, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Shutdown_Ask, chosen.Name, 3)));
            Assert.That(asked.Manual.Choices.Select(c => c.Id), Is.EqualTo(new[] { GuestStopRules.Retry, GuestStopRules.LeaveRunning }), "déjà forcée au 3ᵉ essai");
            Assert.That(done.IsFinished, Is.True, Failures(done));
            Assert.That(step.State, Is.EqualTo(JobState.Ok), Failures(done));
            Assert.That(done.Steps.Where(s => s.State == JobState.Error), Is.Empty, Failures(done));
        });
    }

    [Test]
    public async Task EmptyNodeCheck_WhenTheVmWasLeftRunningThenStoppedByHand_ShouldRebootTheNodeWithoutContinueAnyway()
    {
        var dc = await SetUpAsync();
        var chosen = await ChosenAsync(dc.Id);
        _Factory.FakePveState.FailPower(chosen.VmId, shutdowns: 2, stops: 1);
        var job = await StartAsync(dc.Id, chosen.VmId,
            new MaintenanceRequest { Operations = MaintenanceOperations.Evacuate | MaintenanceOperations.Reboot, Reboot = MaintenanceRebootMode.Always });

        // "Leave it running": the evacuation finishes (warning), then the "empty node" check before the reboot asks the question.
        var waiting = await WaitAsync(job.Id, j => j.IsFinished || j.Steps.Any(s => s is { State: JobState.Waiting, Manual: not null }));
        var asked = waiting.Steps.First(s => s is { State: JobState.Waiting, Manual: not null });
        await ChooseAsync(job.Id, asked.Index, GuestStopRules.LeaveRunning);
        var busy = await WaitAsync(job.Id, j => j.IsFinished || j.Phases.Any(p => p.AwaitingDecision)
                                                || j.Steps.Any(s => s is { State: JobState.Waiting, Manual: not null } && s.Index != asked.Index));
        var question = busy.Steps.FirstOrDefault(s => s is { State: JobState.Waiting, Manual: not null } && s.Index != asked.Index);
        Assert.That(question?.Manual!.Choices.Select(c => c.Id), // VM chosen for shutdown, it does not leave: "Migrate the VMs (retry)" is not offered (endless retry with 0 VMs).
            Is.EqualTo(new[] { GuestStopRules.ForceStop, GuestStopRules.StopMaintenance }),
            Failures(busy));

        // PO shuts it down themselves, then "Force stop": already stopped, the node reboot follows.
        await StopByHandAsync(chosen.VmId);
        await ChooseAsync(job.Id, question!.Index, GuestStopRules.ForceStop);
        var done = await WaitAsync(job.Id, j => j.IsFinished);

        Assert.Multiple(() =>
        {
            Assert.That(done.Phases.Where(p => p.ContinuedBy is not null || p.AwaitingDecision), Is.Empty, "pas de « continuer quand même »");
            Assert.That(done.Steps.Where(s => s.State == JobState.Error), Is.Empty, Failures(done));
            Assert.That(done.Steps.Single(s => s.Index == asked.Index).Message,
                Does.Contain(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Shutdown_LeftRunning, chosen.Name)));
            Assert.That(done.Phases[^1].State, Is.Not.EqualTo(JobState.Skipped), "la suite a tourné");
        });
    }

    [Test]
    public async Task Maintenance_WhenAPausedVmStaysOnTheNode_ShouldNameItAndNotRebootTheNode()
    {
        var dc = await SetUpAsync();
        var onNode = (await GuestsAsync(dc.Id)).Where(g => g is { Node: Node, IsRunning: true, Type: GuestType.Qemu }).ToList();
        // Left on the node by the person; HA would move it away before the reboot.
        var paused = onNode.First(g => g.HaState is null);
        _Factory.FakePveState.Guest(Node, "qemu", paused.VmId).Status = "paused";

        var job = await StartAsync(dc.Id, onNode.First(g => g != paused).VmId,
            new MaintenanceRequest { Operations = MaintenanceOperations.Evacuate | MaintenanceOperations.Reboot, Reboot = MaintenanceRebootMode.Always, StoppedStayVmIds = [paused.VmId] });
        var held = await WaitAsync(job.Id, j => j.IsFinished || j.Phases.Any(p => p.AwaitingDecision));

        Assert.That(held.Steps.Where(s => s.State == JobState.Error).Select(s => s.Message), Has.Some.Contains($"({paused.VmId}, {Messages.Ui_GuestStatus_Paused})"), Failures(held));
        Assert.That(_Factory.FakePveState.Guest(Node, "qemu", paused.VmId).Status, Is.EqualTo("paused"), "its memory is kept: the node was not rebooted");
    }

    private async Task StopByHandAsync(int vmId)
    {
        using var pve = _Factory.CreateFakePveClient();
        var stop = await pve.PostAsync($"api2/json/nodes/{Node}/qemu/{vmId}/status/stop", null);
        Assert.That(stop.IsSuccessStatusCode, Is.True, await stop.Content.ReadAsStringAsync());
        for (var i = 0; i < 100 && !(await pve.GetStringAsync($"api2/json/nodes/{Node}/qemu/{vmId}/status/current")).Contains("\"stopped\"", StringComparison.Ordinal); i++)
            await Task.Delay(100);
    }

    private async Task ChooseAsync(string id, int index, string choice)
    {
        var response = await _Client.PostAsJsonAsync($"/api/jobs/{id}/steps/{index}/manual",
            new JobManualRequest { Resolution = JobManualResolution.Done, Choice = choice }, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
    }

    // ------------------------------------------------------------------------------------------------

    private async Task<DatacenterDto> SetUpAsync()
    {
        var token = ApiFactory.FakeToken;
        var saved = await _Client.PutAsJsonAsync($"/api/settings/{MaintenanceSettings.PollSeconds.Key}", new SettingUpdateRequest { Value = "1" });
        Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var request = ApiFactory.FakeDatacenter("DC " + Guid.NewGuid().ToString("N")[..6], DatacenterProtection.Test) with { TokenId = token };
        var response = await _Client.PostAsJsonAsync("/api/datacenters", request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, body?.Error?.Message);
        return body!.Data!;
    }

    private async Task<GuestSummary> ChosenAsync(string dcId) =>
        (await GuestsAsync(dcId)).First(g => g is { Node: Node, IsRunning: true, Type: GuestType.Qemu });

    private async Task<JobDto> StartAsync(string dcId, int vmId, MaintenanceRequest? asked = null)
    {
        var request = (asked ?? new MaintenanceRequest { Operations = MaintenanceOperations.Evacuate | MaintenanceOperations.Return }) with { ShutdownVmIds = [vmId] };
        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dcId}/maintenance/{Node}", request, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }

    private static string StepLabel(GuestSummary guest) => string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Step_Shutdown, guest.Name, guest.VmId);

    private Task<JobDto> WaitAsync(string id, Func<JobDto, bool> condition) => _Client.WaitJobAsync(id, 150, condition);

    private async Task<IReadOnlyList<GuestSummary>> GuestsAsync(string dcId) =>
        (await GetAsync<DashboardDto>($"/api/dashboard?datacenterId={dcId}")).Guests;

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);

    private static string Failures(JobDto job) =>
        string.Join(" ; ", job.Phases.Where(p => p.Message is not null).Select(p => $"[{p.Label}] {p.Message}")
            .Concat(job.Steps.Where(s => s.State is JobState.Error or JobState.Warning or JobState.Waiting).Select(s => $"{s.Label} : {s.Message}")));
}
