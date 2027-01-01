using System.Net;
using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Machines of a maintenance are the ones of its launch: between a stop and its resume, another machine that took a number, even under the
///     same name, is neither shut down nor moved.
/// </summary>
public sealed partial class MaintenanceIntegrationTests
{
    [TestCase(true)]
    [TestCase(false)]
    public async Task Resume_WhenAnotherVmTookTheNumberUnderTheSameName_ShouldNeitherStopNorMoveIt(bool shutdown)
    {
        var dc = await SetUpAsync(o => o);
        var chosen = (await GuestsAsync(dc.Id)).First(g => g is { Node: Node, IsRunning: true, Type: GuestType.Qemu, HaState: null });
        var job = await StartAsync(dc.Id, new MaintenanceRequest
        {
            Operations = MaintenanceOperations.Evacuate, ManualOperations = MaintenanceOperations.Evacuate, ShutdownVmIds = shutdown ? [chosen.VmId] : []
        });
        var gate = Question(await WaitAsync(job.Id, j => j.IsFinished || Question(j) is { Manual.Gate: true }));
        Assert.That(gate, Is.Not.Null, "feu vert de l'évacuation");
        await _Client.PostAsync($"/api/jobs/{job.Id}/cancel", null);
        await WaitAsync(job.Id, j => j.IsFinished);
        var other = await ReplaceUnderTheSameNameAsync(dc.Id, chosen);

        var resumed = await _Client.PostAsync($"/api/datacenters/{dc.Id}/maintenance/resume/{job.Id}", null);
        Assert.That(resumed.StatusCode, Is.EqualTo(HttpStatusCode.OK), await resumed.Content.ReadAsStringAsync());
        gate = Question(await WaitAsync(job.Id, j => j.IsFinished || Question(j) is { Manual.Gate: true }));
        if (gate is not null)
            await ResolveAsync(job.Id, gate.Index, JobManualResolution.Done);
        var after = await WaitAsync(job.Id, j => j.IsFinished || j.Phases.Any(p => p.AwaitingDecision) || Question(j) is { Manual.Gate: false }, seconds: 150);

        Assert.Multiple(() =>
        {
            Assert.That(other.Status, Is.EqualTo("running"), "autre machine arrêtée : " + Failures(after));
            Assert.That(other.Node, Is.EqualTo(Node), "autre machine déplacée : " + Failures(after));
            Assert.That(after.Steps.Select(s => s.Message + s.Manual?.Instruction), Has.Some.Contains(chosen.Name), "la personne est prévenue");
        });
    }

    [Test]
    public async Task Prepare_WhenAnEarlierMaintenanceWasCutDuringItsNooutOrder_ShouldRemoveNooutAtTheEnd()
    {
        var dc = await SetUpAsync(o => o);
        var state = _Factory.FakePveState;
        state.OnWrite = LoseNoout(state, unreadableAfter: true);
        var request = new MaintenanceRequest { Operations = MaintenanceOperations.Prepare | MaintenanceOperations.Control };
        var cut = await StartAsync(dc.Id, request);
        await WaitAsync(cut.Id, j => j.IsFinished || j.Phases.Any(p => p.AwaitingDecision));
        await _Client.PostAsync($"/api/jobs/{cut.Id}/cancel", null);
        await WaitAsync(cut.Id, j => j.IsFinished);
        state.UnreadablePath = null;
        Assert.That(state.CephFlag("noout"), Is.EqualTo(1), "témoin : noout posé malgré la réponse perdue");

        var done = await FinishAsync((await StartAsync(dc.Id, request)).Id);

        Assert.That(state.CephFlag("noout"), Is.Zero, $"noout laissé sur Ceph : {string.Join(" | ", done.Steps.Select(s => $"{s.Label} : {s.Message}"))}");
    }

    [Test]
    public async Task Prepare_WhenSomeoneElseSetNoout_ShouldLeaveIt()
    {
        var dc = await SetUpAsync(o => o);
        var state = _Factory.FakePveState;
        var request = new MaintenanceRequest { Operations = MaintenanceOperations.Prepare | MaintenanceOperations.Control };
        await FinishAsync((await StartAsync(dc.Id, request)).Id);
        Assert.That(state.CephFlag("noout"), Is.Zero, "témoin : la première maintenance retire le sien");
        state.SetCephFlag("noout", "1");

        await FinishAsync((await StartAsync(dc.Id, request)).Id);

        Assert.That(state.CephFlag("noout"), Is.EqualTo(1), "noout d'une autre personne : jamais retiré");
    }

    /// <summary>The machine is deleted and another one, running, takes its number and its name on the same node.</summary>
    private async Task<Wilco.FakePve.FakeGuest> ReplaceUnderTheSameNameAsync(string dcId, GuestSummary guest)
    {
        var state = _Factory.FakePveState;
        var old = state.Guest(guest.Node, "qemu", guest.VmId);
        old.Config.Remove("protection");
        old.Status = "stopped";
        state.Destroy(old);
        // The deletion is a task, ended by the next read: only then is its number free.
        await ApiCalls.WaitUntilAsync(() => Task.FromResult(!state.HasGuest(guest.VmId)), 15 * ApiFactory.SlowMachineFactor, "VM jamais supprimée");
        state.CreateVm(guest.Node, guest.VmId, new Dictionary<string, string>
        {
            ["name"] = guest.Name, ["ostype"] = "l26", ["memory"] = "1024", ["smbios1"] = "uuid=11111111-2222-3333-4444-555555555555",
            ["net0"] = "virtio=BC:24:11:99:88:77,bridge=vmbr0",
            ["meta"] = "creation-qemu=9.0.0,ctime=" + DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture)
        });
        await Task.Delay(1500);
        var created = state.Guest(guest.Node, "qemu", guest.VmId);
        created.Status = "running";
        await GetAsync<DashboardDto>($"/api/dashboard?datacenterId={dcId}&refresh=true");
        return created;
    }
}
