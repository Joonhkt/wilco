using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     VMs around the stop of a node: a VM shut down on an answer given during the maintenance starts again at its end, even when
///     "Bring back" was not asked (the VMs evacuated stay where they are), after a resume too; and the node is read again as empty just before
///     the order that stops it, however long the steps before took.
/// </summary>
public sealed partial class MaintenanceIntegrationTests
{
    [Test]
    public async Task ForceStop_WhenBringBackWasNotAsked_ShouldStartOnlyTheStoppedVmAgainAtTheEnd()
    {
        var dc = await SetUpAsync(o => o);
        var evacuated = (await GuestsAsync(dc.Id)).First(g => g is { Node: Node, IsRunning: true, Type: GuestType.Qemu, HaState: null });
        var job = await StartAsync(dc.Id, new MaintenanceRequest
        {
            Operations = MaintenanceOperations.Evacuate | MaintenanceOperations.Reboot, Reboot = MaintenanceRebootMode.Always, ManualOperations = MaintenanceOperations.Reboot
        });
        var gate = Question(await WaitAsync(job.Id, j => j.IsFinished || Question(j) is not null));
        Assert.That(gate?.Manual?.Gate, Is.True, "feu vert du redémarrage");

        // A VM arrives on the emptied node while the green light is awaited.
        var late = await ArriveAsync(dc.Id, evacuated.VmId);
        await ResolveAsync(job.Id, gate!.Index, JobManualResolution.Done);
        var busy = await WaitAsync(job.Id, j => j.IsFinished || Question(j) is { } q && q.Index != gate.Index);
        await ChooseAsync(job.Id, Question(busy)!.Index, GuestStopRules.ForceStop);
        var done = await WaitAsync(job.Id, j => j.IsFinished || j.Phases.Any(p => p.AwaitingDecision), seconds: 150);
        var guests = await GuestsAsync(dc.Id);

        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.AnyOf(JobState.Ok, JobState.Warning), Failures(done));
            Assert.That(guests.Single(g => g.VmId == late.VmId).IsRunning, Is.True, "arrêtée par la maintenance : relancée à la fin");
            Assert.That(guests.Single(g => g.VmId == evacuated.VmId).Node, Is.Not.EqualTo(Node), "« Ramener » non demandé : l'évacuée reste où elle est");
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ShutDownAnswer_WhenBringBackWasNotAsked_ShouldStartTheVmAgainEvenAfterAResume(bool resume)
    {
        var dc = await SetUpAsync(o => o);
        var state = _Factory.FakePveState;
        var stuck = (await GuestsAsync(dc.Id)).First(g => g is { Node: Node, IsRunning: true, Type: GuestType.Qemu, HaState: null });
        state.MigrationFails.Add(stuck.VmId);
        try
        {
            var job = await StartAsync(dc.Id, new MaintenanceRequest
            {
                Operations = MaintenanceOperations.Evacuate | MaintenanceOperations.Control, ManualOperations = MaintenanceOperations.Control
            });
            var asked = Question(await WaitAsync(job.Id, j => j.IsFinished || Question(j) is not null, seconds: 150));
            Assert.That(asked?.Manual?.Choices.Select(c => c.Id), Does.Contain(MaintenanceStuckRules.Shutdown), asked?.Label);
            await ChooseAsync(job.Id, asked!.Index, MaintenanceStuckRules.Shutdown);
            var gate = Question(await WaitAsync(job.Id, j => j.IsFinished || Question(j) is { Manual.Gate: true }))!;
            Assert.That((await GuestsAsync(dc.Id)).Single(g => g.VmId == stuck.VmId).IsRunning, Is.False, "éteinte par la réponse");
            if (resume)
            {
                await _Client.PostAsync($"/api/jobs/{job.Id}/cancel", null);
                await WaitAsync(job.Id, j => j.IsFinished);
                var resumed = await _Client.PostAsync($"/api/datacenters/{dc.Id}/maintenance/resume/{job.Id}", null);
                Assert.That(resumed.StatusCode, Is.EqualTo(HttpStatusCode.OK), await resumed.Content.ReadAsStringAsync());
                gate = Question(await WaitAsync(job.Id, j => j.IsFinished || Question(j) is { Manual.Gate: true }))!;
            }

            await ResolveAsync(job.Id, gate.Index, JobManualResolution.Done);
            var done = await WaitAsync(job.Id, j => j.IsFinished, seconds: 150);
            var after = (await GuestsAsync(dc.Id)).Single(g => g.VmId == stuck.VmId);

            Assert.Multiple(() =>
            {
                Assert.That(done.State, Is.AnyOf(JobState.Ok, JobState.Warning), Failures(done));
                Assert.That(after.IsRunning, Is.True, "relancée à la fin de la maintenance");
            });
        }
        finally
        {
            state.MigrationFails.Clear();
        }
    }

    [TestCase(MaintenanceOperations.Reboot, AuditActions.NodeReboot)]
    [TestCase(MaintenanceOperations.Shutdown, AuditActions.NodeShutdown)]
    public async Task NodeStop_WhenAVmArrivedAfterTheEmptyNodeCheck_ShouldNotBeSentAndNameIt(MaintenanceOperations stop, string action)
    {
        var dc = await SetUpAsync(o => o);
        var state = _Factory.FakePveState;
        state.PowerRefused.Add(Node);
        var job = await StartAsync(dc.Id, new MaintenanceRequest { Operations = MaintenanceOperations.Evacuate | stop, Reboot = MaintenanceRebootMode.Always });
        var suspended = await WaitAsync(job.Id, j => j.IsFinished || j.Phases.Any(p => p.AwaitingDecision), seconds: 150);
        var failed = suspended.Steps.Single(s => s.State == JobState.Error);

        // The order was refused; when it is played again, a VM has arrived on the node, checked empty long before.
        var late = await ArriveAsync(dc.Id);
        state.PowerRefused.Clear();
        (await _Client.PostAsync($"/api/jobs/{job.Id}/retry-phase", null)).EnsureSuccessStatusCode();
        var again = await WaitAsync(job.Id, j => j.IsFinished || j.Steps.Single(s => s.Index == failed.Index) is { State: JobState.Ok or JobState.Warning }
                                                 || Question(j) is not null
                                                 || (j.Phases.Any(p => p.AwaitingDecision) && j.Steps.Single(s => s.Index == failed.Index) is { State: JobState.Error, Message: var m }
                                                     && m != failed.Message
                                                     && !j.Steps.Any(s => s.Phase == failed.Phase && s.State is JobState.Pending or JobState.Running)), seconds: 150);
        var orders = await AuditAsync($"action={action}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(orders.Items.Where(a => a.Success), Is.Empty, "aucun ordre d'arrêt envoyé");
            Assert.That(again.Steps.Select(s => s.Message + s.Manual?.Instruction), Has.Some.Contains($"({late.VmId})"), Failures(again));
            Assert.That(state.GuestsStoppedWithTheirNode(), Does.Not.Contain(late.VmId));
            Assert.That(late.Status, Is.EqualTo("running"));
        });
    }

    /// <summary>Question or manual action awaited, if there is one.</summary>
    private static JobStepDto? Question(JobDto job) => job.Steps.FirstOrDefault(s => s is { State: JobState.Waiting, Manual: not null });

    /// <summary>A running VM of another node (outside HA, not started with its node) moves to the maintained node, as a migration done in Proxmox.</summary>
    private async Task<FakeGuest> ArriveAsync(string dcId, int? except = null)
    {
        var guest = (await GuestsAsync(dcId)).First(g => g is { IsRunning: true, Type: GuestType.Qemu, HaState: null } && g.Node != Node && g.VmId != except);
        var fake = _Factory.FakePveState.Guest(guest.Node, "qemu", guest.VmId);
        fake.Config["onboot"] = "0";
        fake.Node = Node;
        return fake;
    }

    private async Task ChooseAsync(string id, int index, string choice)
    {
        var response = await _Client.PostAsJsonAsync($"/api/jobs/{id}/steps/{index}/manual",
            new JobManualRequest { Resolution = JobManualResolution.Done, Choice = choice }, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
    }


    [Test]
    public async Task Return_WhenTheIdentityOfAStoppedGuestCannotBeProven_ShouldKeepItOfferedForTheNextReturn()
    {
        var dc = await SetUpAsync(o => o, speed: 5);
        var saved = await _Client.PutAsJsonAsync($"/api/settings/{OperationsSettings.IdentityNoMarkerSeconds.Key}", new SettingUpdateRequest { Value = "10" });
        Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        // A container without a card carries no marker: only the history of its number proves that it is still the same one.
        var guest = (await GuestsAsync(dc.Id)).First(g => g is { IsRunning: true, Type: GuestType.Lxc, HaState: null });
        using (var pve = _Factory.CreateFakePveClient())
        using (var put = new FormUrlEncodedContent(new Dictionary<string, string> { ["delete"] = "net0" }))
            (await pve.PutAsync($"api2/json/nodes/{guest.Node}/lxc/{guest.VmId}/config", put)).EnsureSuccessStatusCode();
        var job = await StartAsync(dc.Id, new MaintenanceRequest
        {
            Operations = MaintenanceOperations.Evacuate | MaintenanceOperations.Return, ManualOperations = MaintenanceOperations.Return, ShutdownVmIds = [guest.VmId]
        }, guest.Node);
        var gate = Question(await WaitAsync(job.Id, j => j.IsFinished || Question(j) is { Manual.Gate: true }, seconds: 150));
        Assert.That(gate, Is.Not.Null, "feu vert du retour");
        await Task.Delay(4000);

        var other = (await GuestsAsync(dc.Id)).Select(g => g.Node).First(n => n != guest.Node);
        _Factory.FakePveState.UnreadablePath = $"/nodes/{other}/tasks";
        JobDto done;
        try
        {
            await ResolveAsync(job.Id, gate!.Index, JobManualResolution.Done);
            done = await WaitAsync(job.Id, j => j.IsFinished || j.Phases.Any(p => p.AwaitingDecision), seconds: 150);
        }
        finally
        {
            _Factory.FakePveState.UnreadablePath = null;
        }

        var offered = (await GetAsync<IReadOnlyList<NodeMaintenanceStatusDto>>($"/api/datacenters/{dc.Id}/maintenance")).SelectMany(n => n.ShutDownStopped).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(done.Steps.Where(s => s.State == JobState.Warning).Select(s => s.Message), Has.Some.Contains("non prouvée"), Failures(done));
            Assert.That(offered, Does.Contain(guest.VmId), "toujours proposée au prochain retour");
        });
    }

    [Test]
    public async Task Control_WhenACancelledClusterMaintenanceLeftNoout_ShouldRemoveItAtTheEndOfTheNextOne()
    {
        var dc = await SetUpAsync(o => o);
        var state = _Factory.FakePveState;
        var start = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/cluster",
            new ClusterUpdateRequest { UpdateMode = MaintenanceUpdateMode.Manual, ArrivalStorages = _CephEverywhere }, ApiFactory.Json);
        var body = await start.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        await WaitAsync(body.Data!.Id, j => j.IsFinished || j.Steps.Any(s => s.Label == Messages.Maintenance_Step_NooutSet && s.State == JobState.Ok));
        await CancelClusterAsync(dc.Id, body.Data.Id);
        Assert.That(state.CephFlag("noout"), Is.EqualTo(1), "la maintenance interrompue laisse noout posé");

        var job = await StartAsync(dc.Id, new MaintenanceRequest { Operations = MaintenanceOperations.Prepare | MaintenanceOperations.Control });
        var done = await FinishAsync(job.Id);

        Assert.That(state.CephFlag("noout"), Is.Zero, string.Join(" | ", done.Steps.Select(s => $"{s.Label} : {s.Message}")));
    }
}
