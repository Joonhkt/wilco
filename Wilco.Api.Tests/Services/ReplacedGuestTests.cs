using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Reused VM number (security): an action kept for a number (scheduled action, putting back under HA, reboot after maintenance) never
///     goes to the new VM that reused the number of a deleted VM. Pure rules, guard of a schedule's pass, bell line.
/// </summary>
[TestFixture]
public sealed class ReplacedGuestTests
{
    private static readonly DateTimeOffset _Noted = new(2026, 11, 12, 22, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan _Margin = TimeSpan.FromSeconds(60);

    [Test]
    public void Replaced_WhenTheLifeOfTheNumberStartedAfterTheNote_ShouldBeAnotherGuest() =>
        Assert.Multiple(() =>
        {
            Assert.That(GuestLifeRules.Replaced(_Noted, _Noted.AddHours(1), _Margin), Is.True, "VM née après la note : une autre");
            Assert.That(GuestLifeRules.Replaced(_Noted, _Noted.AddDays(-30), _Margin), Is.False, "VM née avant : la même");
            Assert.That(GuestLifeRules.Replaced(_Noted, _Noted.AddSeconds(30), _Margin), Is.False, "dans la marge des horloges : la même");
            Assert.That(GuestLifeRules.Replaced(_Noted, null, _Margin), Is.False, "création inconnue : rien ne le prouve");
        });

    [Test]
    public void Replaced_WhenANameWasNoted_ShouldRequireTheSameName() =>
        Assert.Multiple(() =>
        {
            Assert.That(GuestLifeRules.Replaced(_Noted, null, _Margin, "web1", "web1"), Is.False, "même nom, création inconnue : la même");
            Assert.That(GuestLifeRules.Replaced(_Noted, null, _Margin, "web1", "alma-neuve"), Is.True, "autre nom : doute, le geste ne part pas");
            Assert.That(GuestLifeRules.Replaced(_Noted, _Noted.AddHours(1), _Margin, "web1", "web1"), Is.True, "même nom mais née après : une autre");
        });

    [Test]
    public void Without_WhenSomeGuestsEnded_ShouldRemoveThemOnceAndKeepTheOthersInOrder()
    {
        var (kept, removed) = GuestLifeRules.Without([103, 101, 102, 101], id => id is 101 or 999);
        var (same, none) = GuestLifeRules.Without([103, 102], id => id == 101);

        Assert.Multiple(() =>
        {
            Assert.That(kept, Is.EqualTo(new[] { 103, 102 }));
            Assert.That(removed, Is.EqualTo(new[] { 101 }));
            Assert.That(same, Is.EqualTo(new[] { 103, 102 }));
            Assert.That(none, Is.Empty);
        });
    }

    [Test]
    public void FromScheduleGuests_WhenAGuestWasRemoved_ShouldTellItsAuthorAndOpenThePlanner()
    {
        var item = BellRules.FromScheduleGuests([new ScheduleGuestLine("42", "VM web1 (108) retirée de la programmation Nuit : supprimée", "Labo", _Noted)]).Single();

        Assert.Multiple(() =>
        {
            Assert.That(item.Key, Is.EqualTo("tasks:plan-guest:42"));
            Assert.That(item.Family, Is.EqualTo(BellFamily.Tasks));
            Assert.That(item.Title, Is.EqualTo("VM web1 (108) retirée de la programmation Nuit : supprimée"));
            Assert.That(item.Detail, Is.EqualTo("Labo"));
            Assert.That(item.Link, Is.EqualTo("/tools/action-planner"));
            Assert.That(item.Tone, Is.EqualTo(BellTone.Warning));
            Assert.That(BellRules.ScheduleGuestKeys, Has.All.Matches<string>(key => Messages.ResourceManager.GetString(key!, System.Globalization.CultureInfo.InvariantCulture) is not null));
        });
    }

    [Test]
    public async Task RunChainAsync_WhenANewVmTookTheNumberSinceTheTargetsWereChosen_ShouldSkipItWithAClearLine()
    {
        var setup = new RunnerSetup();
        setup.Guests.GetCreationAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns(new GuestCreation(_Noted.AddHours(2), null));
        var messages = new List<string>();

        await setup.Runner.RunChainAsync(setup.Run(_Noted), setup.User, 101, "t", Context(messages), CancellationToken.None);

        Assert.That(messages, Is.EqualTo(new[] { Messages.ActionPlanner_Vm_Replaced }));
        await setup.Guests.DidNotReceiveWithAnyArgs().PowerAsync(default!, default, default, default!, default);
    }

    [Test]
    public async Task RunChainAsync_WhenTheVmIsTheOneChosen_ShouldRunItsActions()
    {
        var setup = new RunnerSetup();
        setup.Guests.GetCreationAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns(new GuestCreation(_Noted.AddDays(-10), _Noted.AddDays(-10)));
        setup.Guests.PowerAsync("dc1", 101, PowerAction.Reboot, Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(new OperationResult());
        var messages = new List<string>();

        await setup.Runner.RunChainAsync(setup.Run(_Noted), setup.User, 101, "t", Context(messages), CancellationToken.None);

        Assert.That(messages, Has.None.EqualTo(Messages.ActionPlanner_Vm_Replaced));
        await setup.Guests.Received(1).PowerAsync("dc1", 101, PowerAction.Reboot, Arg.Any<AppUser>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task RunChainAsync_WhenTheVmsAreThoseOfANodeOfTheMoment_ShouldNotJudgeTheirBirth()
    {
        // Node: its current VMs, reread at each pass; a new VM of the node is indeed targeted.
        var setup = new RunnerSetup();
        setup.Guests.GetCreationAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns(new GuestCreation(_Noted.AddHours(2), null));
        setup.Guests.PowerAsync("dc1", 101, PowerAction.Reboot, Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(new OperationResult());
        var messages = new List<string>();

        await setup.Runner.RunChainAsync(setup.Run(_Noted) with { TargetKind = PlanTargetKind.Node }, setup.User, 101, "t", Context(messages), CancellationToken.None);

        Assert.That(messages, Has.None.EqualTo(Messages.ActionPlanner_Vm_Replaced));
        await setup.Guests.Received(1).PowerAsync("dc1", 101, PowerAction.Reboot, Arg.Any<AppUser>(), Arg.Any<CancellationToken>());
    }

    /// <summary>No trace of the creation: only a snapshot from before the schedule proves that the number still holds the chosen VM.</summary>
    [TestCase(-1, true)]
    [TestCase(1, false)]
    public async Task RunChainAsync_WhenTheCreationIsUnknown_ShouldGoBackOnlyWithASnapshotFromBeforeTheSchedule(int hours, bool goesBack)
    {
        var setup = new RunnerSetup();
        var last = new SnapshotDto { Name = "last", Created = _Noted.AddHours(hours) };
        setup.Guests.GetCreationAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns(new GuestCreation(null, null));
        setup.Guests.RollbackSnapshotAsync("dc1", 101, "last", Arg.Any<SnapshotRollbackRequest>(), Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(new OperationResult());
        var run = setup.Run(_Noted) with
        {
            Steps = [new ActionStepDto { Kind = ActionStepKind.RollbackLast }], LastSnapshots = new Dictionary<int, SnapshotsAtStart> { [101] = new(last, last.Created) }
        };

        async Task RunAsync() => await setup.Runner.RunChainAsync(run, setup.User, 101, "t", Context([]), CancellationToken.None);

        if (goesBack)
            await RunAsync();
        else
            await Assert.ThatAsync(() => RunAsync(), Throws.InstanceOf<ApiException>().With.Message.EqualTo(Messages.ActionPlanner_Vm_Unproved));
        await setup.Guests.Received(goesBack ? 1 : 0).RollbackSnapshotAsync("dc1", 101, "last", Arg.Any<SnapshotRollbackRequest>(), Arg.Any<AppUser>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task ReplacedAsync_WhenTheCreationIsKeptInMemory_ShouldReadItAgain()
    {
        // The creation kept in memory may be that of the old VM of that number: forgotten before the pass's read.
        var setup = new RunnerSetup();
        await setup.Creations.GetAsync("dc1", 101, _ => Task.FromResult(new GuestCreation(_Noted.AddDays(-10), null)), CancellationToken.None);
        setup.Guests.GetCreationAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns(new GuestCreation(_Noted.AddHours(2), null));

        var replaced = await setup.Runner.ReplacedAsync(setup.Run(_Noted), 101, CancellationToken.None);
        var unknown = await setup.Runner.ReplacedAsync(setup.Run(null), 101, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(replaced, Is.True);
            Assert.That(setup.Creations.Known("dc1", 101), Is.Null, "création gardée oubliée : la lecture suivante relit Proxmox");
            Assert.That(unknown, Is.False, "passage sans date de choix (lancé à la main dans un test) : pas de garde");
        });
    }

    [Test]
    public async Task ReplacedAsync_WhenTheVmIsGone_ShouldLeaveItToTheMissingVmLine()
    {
        var setup = new RunnerSetup();
        setup.Guests.GetCreationAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns<GuestCreation>(_ => throw ApiException.NotFound("VM introuvable"));

        Assert.That(await setup.Runner.ReplacedAsync(setup.Run(_Noted), 101, CancellationToken.None), Is.False);
    }

    private static JobStepContext Context(List<string> messages) => new("job1", 0, m =>
    {
        messages.Add(m);
        return Task.CompletedTask;
    }, _ => Task.CompletedTask);

    private sealed class RunnerSetup
    {
        public RunnerSetup()
        {
            var inventory = Substitute.For<IInventoryService>();
            var settings = Substitute.For<ISettingsService>();
            settings.GetInteger(InventaireSettings.ReusedNumberMarginSeconds).Returns(60);
            Runner = new ActionPlanRunner(inventory, Guests, Substitute.For<IGuestPackagesService>(), Substitute.For<IMaintenanceService>(),
                Substitute.For<INodeHardwareService>(), Substitute.For<IToolsService>(), Substitute.For<INodeTuningService>(),
                Substitute.For<IHostBackupService>(), Substitute.For<IClusterPowerService>(), Substitute.For<IClusterNodeOpsService>(), Substitute.For<ICephSetupService>(),
                Substitute.For<IPbsService>(), Substitute.For<IDockerService>(), Substitute.For<IDatacenterActionsService>(), Substitute.For<IPbsHostService>(),
                Substitute.For<ITaskTracker>(), Substitute.For<IJobRunner>(), Substitute.For<IArmingService>(), Substitute.For<IPbsServerRepository>(),
                Substitute.For<IAccessResolver>(), Substitute.For<IAuditService>(), settings, TimeProvider.System, NullLogger<ActionPlanRunner>.Instance,
                creations: Creations);
            var datacenter = TestData.Datacenter();
            inventory.FindGuestAsync("dc1", 101, Arg.Any<CancellationToken>())
                .Returns(new GuestContext(datacenter, new GuestSummary
                    { DatacenterId = "dc1", DatacenterName = "DC 1", VmId = 101, Node = "pve1", Name = "alma-neuve", Status = "running" }));
        }

        public IGuestOperationsService Guests { get; } = Substitute.For<IGuestOperationsService>();
        public GuestCreationCache Creations { get; } = new(TimeProvider.System);
        public ActionPlanRunner Runner { get; }
        public AppUser User { get; } = new("u1", "u1@x", [], null, null);

        public ActionPlanRun Run(DateTimeOffset? targetsSetAt) => new(1, "Nuit", "dc1", [101], [new ActionStepDto { Kind = ActionStepKind.Reboot }],
            DateTimeOffset.UtcNow, DatacenterProtection.Test, User, new AccessInputs("u1", "u1@x", [], []), TargetsSetAt: targetsSetAt);
    }
}
