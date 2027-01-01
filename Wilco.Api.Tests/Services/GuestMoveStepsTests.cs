using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     "Move" step of an evacuation, played with doubles: putting back under HA a VM that has already left, real target in the HA log,
///     title that keeps "disks on", destination storage recomputed for the node chosen by "Move anyway".
/// </summary>
[TestFixture]
public sealed class GuestMoveStepsTests
{
    private static readonly DatacenterRecord _Datacenter = new()
    {
        Id = "dc1", Name = "Labo", ApiUrl = "https://192.0.2.10:8006", TokenId = "wilco@pve!t", TokenSecret = "secret"
    };

    private static readonly AppUser _User = new("u1", "admin@example.org", [], null, null);

    private sealed class NoReach : INodeReachability
    {
        public Task<ReachResult> PingAsync(string host, TimeSpan timeout, CancellationToken ct) => System.Threading.Tasks.Task.FromResult(new ReachResult(false));

        public Task<ReachResult> ConnectAsync(string host, int port, TimeSpan timeout, CancellationToken ct) => System.Threading.Tasks.Task.FromResult(new ReachResult(false));
    }

    private sealed class Rig
    {
        public IGuestOperationsService Guests { get; } = Substitute.For<IGuestOperationsService>();
        public ITaskTracker Tracker { get; } = Substitute.For<ITaskTracker>();
        public IInventoryService Inventory { get; } = Substitute.For<IInventoryService>();
        public List<string> Reports { get; } = [];
        public List<string> Renames { get; } = [];
        public GuestMoveSteps Steps { get; }
        public JobStepContext Context { get; }

        public Rig(GuestSummary guest)
        {
            Inventory.GetGuestsAsync(_Datacenter, Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<GuestSummary>>([guest]));
            Guests.PendingPutBackAsync("dc1", guest.VmId, Arg.Any<CancellationToken>()).Returns(Task.FromResult<HaResourceOptions?>(null));
            Guests.PutBackUnderHaAsync("dc1", guest.VmId, Arg.Any<HaResourceOptions>(), Arg.Any<AppUser>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult<string?>(null));
            var settings = Substitute.For<ISettingsService>();
            var waiter = new JobWaiter(settings, TimeProvider.System, new NoReach());
            Steps = new GuestMoveSteps(Inventory, Guests, Substitute.For<IEvacuationRepository>(), settings, waiter, Substitute.For<IProxmoxClientFactory>(),
                Tracker, TimeProvider.System);
            Context = new JobStepContext("job1", 0, message =>
            {
                Reports.Add(message);
                return Task.CompletedTask;
            }, _ => Task.CompletedTask, rename: label =>
            {
                Renames.Add(label);
                return Task.CompletedTask;
            });
        }

        public Task<string?> RunAsync(JobStep step) => step.Run!(Context, CancellationToken.None);
    }

    private static GuestSummary Guest(string node, string? haState = null) => new()
    {
        DatacenterId = "dc1", DatacenterName = "Labo", VmId = 105, Type = GuestType.Lxc, Name = "web", Node = node, HaState = haState
    };

    private static TaskDto Done(string upid, TaskState state, string? exit = null) => new()
    {
        Upid = upid, DatacenterId = "dc1", DatacenterName = "Labo", Node = "A", State = state, ExitStatus = exit
    };

    [Test]
    public async Task Move_WhenAlreadyMovedAndTheHaOptionsWerePending_ShouldPutTheVmBackUnderHaAndSayIt()
    {
        var rig = new Rig(Guest("B"));
        var options = new HaResourceOptions { Sid = "vm:105" };
        rig.Guests.PendingPutBackAsync("dc1", 105, Arg.Any<CancellationToken>()).Returns(Task.FromResult<HaResourceOptions?>(options));

        var upid = await rig.RunAsync(rig.Steps.Move(_Datacenter, _User, "A", 105, "web (105) A → Z", "Z", true));

        Assert.Multiple(() =>
        {
            Assert.That(upid, Is.Null);
            _ = rig.Guests.Received(1).PutBackUnderHaAsync("dc1", 105, options, _User, Arg.Any<CancellationToken>());
            Assert.That(rig.Reports, Has.Some.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_HaError_Back, "web (105)")),
                "le journal dit que la VM est remise sous HA");
        });
    }

    [Test]
    public async Task Move_WhenAlreadyMovedWithNothingPending_ShouldNotTouchTheHa()
    {
        var rig = new Rig(Guest("B"));

        await rig.RunAsync(rig.Steps.Move(_Datacenter, _User, "A", 105, "web (105) A → Z", "Z", true));

        _ = rig.Guests.DidNotReceive().PutBackUnderHaAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<HaResourceOptions>(), Arg.Any<AppUser>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task Move_WhenTheHaServiceIsInErrorAndTheNodeIsRetargeted_ShouldNameTheRealTargetInTheQuestion()
    {
        var rig = new Rig(Guest("A", "error"));
        IReadOnlyCollection<string>? tried = null;
        StuckAnswerAsync ask = (_, _, list, _, _, _) =>
        {
            tried = list;
            return Task.FromResult(new MoveStuckAnswer(MoveStuckChoice.ShutDown));
        };
        RetargetAsync retarget = (_, _, _) => Task.FromResult<EvacuationTarget?>(new EvacuationTarget("B", () => { }));

        await rig.RunAsync(rig.Steps.Move(_Datacenter, _User, "A", 105, "web (105) A → Z", "Z", true, whenStuck: ask, retarget: retarget));

        Assert.That(tried, Is.EqualTo(new[] { "B" }), "la cible relue, pas celle du plan");
    }

    [Test]
    public async Task Move_WhenTheTargetChangesAfterTheStorageWasChosen_ShouldKeepTheDisksOnTextInTheTitle()
    {
        var rig = new Rig(Guest("A"));
        rig.Guests.MigrateAsync("dc1", 105, Arg.Any<MigrateRequest>(), _User, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new OperationResult { Upid = "UPID:1", Arrival = "ceph-ssd" }));
        rig.Tracker.WaitAsync("UPID:1", Arg.Any<CancellationToken>()).Returns(Task.FromResult(Done("UPID:1", TaskState.Ok)));
        StuckAnswerAsync ask = (_, _, _, _, _, _) => Task.FromResult(new MoveStuckAnswer(MoveStuckChoice.ShutDown));
        RetargetAsync retarget = (_, _, _) => Task.FromResult<EvacuationTarget?>(new EvacuationTarget("B", () => { }));

        await rig.RunAsync(rig.Steps.Move(_Datacenter, _User, "A", 105, "web (105) A → Z", "Z", true, whenStuck: ask, retarget: retarget));

        var suffix = string.Format(CultureInfo.CurrentCulture, Messages.Migration_DisksOn, "ceph-ssd");
        Assert.Multiple(() =>
        {
            Assert.That(rig.Renames, Is.Not.Empty);
            Assert.That(rig.Renames[^1], Is.EqualTo("web (105) A → B" + suffix), "le dernier titre dit la vraie cible et le stockage d'arrivée");
        });
    }

    [Test]
    public async Task Move_WhenASnapshotWasTakenSinceTheChecks_ShouldAskThenLeaveToTheSameTarget()
    {
        var rig = new Rig(Guest("A"));
        var sent = new List<string>();
        rig.Guests.MigrateAsync("dc1", 105, Arg.Any<MigrateRequest>(), _User, Arg.Any<CancellationToken>()).Returns(call =>
        {
            sent.Add(call.Arg<MigrateRequest>().TargetNode);
            return sent.Count == 1
                ? Task.FromException<OperationResult>(new MigrationSnapshotsRefusedException("before-update"))
                : Task.FromResult(new OperationResult { Upid = "UPID:1" });
        });
        rig.Tracker.WaitAsync("UPID:1", Arg.Any<CancellationToken>()).Returns(Task.FromResult(Done("UPID:1", TaskState.Ok)));
        var asked = new List<(string Refusal, bool Failed)>();
        StuckAnswerAsync ask = (_, _, _, refusal, failed, _) =>
        {
            asked.Add((refusal, failed));
            return Task.FromResult(new MoveStuckAnswer(MoveStuckChoice.SnapshotsDeleted));
        };

        var upid = await rig.RunAsync(rig.Steps.Move(_Datacenter, _User, "A", 105, "web (105) A → Z", "Z", true, whenStuck: ask));

        Assert.Multiple(() =>
        {
            Assert.That(upid, Is.EqualTo("UPID:1"));
            Assert.That(asked, Is.EqualTo(new[] { ("before-update", true) }));
            Assert.That(sent, Is.EqualTo(new[] { "Z", "Z" }));
        });
    }

    [Test]
    public async Task Move_WhenMoveAnywayPicksAnotherNode_ShouldRecomputeTheArrivalStorageForThatNode()
    {
        var rig = new Rig(Guest("A"));
        var sent = new List<MigrateRequest>();
        rig.Guests.MigrateAsync("dc1", 105, Arg.Any<MigrateRequest>(), _User, Arg.Any<CancellationToken>()).Returns(call =>
        {
            sent.Add(call.Arg<MigrateRequest>());
            return Task.FromResult(new OperationResult { Upid = $"UPID:{sent.Count}" });
        });
        rig.Tracker.WaitAsync("UPID:1", Arg.Any<CancellationToken>()).Returns(Task.FromResult(Done("UPID:1", TaskState.Error, "refus")));
        rig.Tracker.WaitAsync("UPID:2", Arg.Any<CancellationToken>()).Returns(Task.FromResult(Done("UPID:2", TaskState.Ok)));
        StuckAnswerAsync ask = (_, _, _, _, _, _) => Task.FromResult(new MoveStuckAnswer(MoveStuckChoice.MoveAnyway, "C"));
        var arrivals = new Dictionary<string, string> { ["Z"] = "stoZ", ["C"] = "stoC" };

        await rig.RunAsync(rig.Steps.Move(_Datacenter, _User, "A", 105, "web (105) A → Z", "Z", true, whenStuck: ask, arrivals: arrivals));

        Assert.Multiple(() =>
        {
            Assert.That(sent, Has.Count.EqualTo(2));
            Assert.That(sent[0].TargetStorage, Is.EqualTo("stoZ"));
            Assert.That(sent[1].TargetNode, Is.EqualTo("C"));
            Assert.That(sent[1].TargetStorage, Is.EqualTo("stoC"), "le stockage choisi pour C, pas celui de l'ancien nœud");
        });
    }
}
