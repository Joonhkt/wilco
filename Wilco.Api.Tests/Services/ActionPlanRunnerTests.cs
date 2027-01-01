using Entities.Services;
using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute.ExceptionExtensions;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

[TestFixture]
public sealed class ActionPlanRunnerTests
{
    private IInventoryService _Inventory = null!;
    private IGuestOperationsService _Guests = null!;
    private IJobRunner _Jobs = null!;
    private IArmingService _Arming = null!;
    private IAccessResolver _Resolver = null!;
    private ITaskTracker _Tracker = null!;
    private IGuestPackagesService _Packages = null!;
    private DatacenterRecord _Datacenter = null!;
    private ActionPlanRunner _Runner = null!;
    private IMaintenanceService _Maintenance = null!;
    private MaintenanceRegistry _Maintenances = null!;
    private readonly IClusterPowerService _ClusterPower = Substitute.For<IClusterPowerService>();
    private readonly IClusterNodeOpsService _NodeOps = Substitute.For<IClusterNodeOpsService>();
    private IPbsServerRepository _PbsServers = null!;
    private readonly ICephSetupService _Ceph = Substitute.For<ICephSetupService>();
    private readonly INodeHardwareService _Hardware = Substitute.For<INodeHardwareService>();
    private IAuditService _Audit = null!;

    [SetUp]
    public void SetUp()
    {
        _Inventory = Substitute.For<IInventoryService>();
        _Guests = Substitute.For<IGuestOperationsService>();
        _Jobs = Substitute.For<IJobRunner>();
        _Arming = Substitute.For<IArmingService>();
        _PbsServers = Substitute.For<IPbsServerRepository>();
        _Resolver = Substitute.For<IAccessResolver>();
        _Tracker = Substitute.For<ITaskTracker>();
        _Packages = Substitute.For<IGuestPackagesService>();
        _Datacenter = TestData.Datacenter();
        _Inventory.GetDatacenterAsync("dc1", Arg.Any<CancellationToken>()).Returns(_Datacenter);
        _Inventory.GetGuestsAsync(_Datacenter, Arg.Any<CancellationToken>()).Returns([]);
        _Resolver.ResolveAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns(new EffectiveAccessDto
            {
                PrincipalId = "u1", Grants = [new AccessGrant(Capabilities.VmPower, ScopeType.All, null, null), new AccessGrant(Capabilities.VmSnapshots, ScopeType.All, null, null)]
            });
        _Jobs.StartAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<DatacenterRecord>(), Arg.Any<AppUser>(), Arg.Any<IReadOnlyList<JobStep>>(), Arg.Any<int>(),
            Arg.Any<string?>(), Arg.Any<global::Entities.Services.OperationCode?>()).Returns(new JobDto { Id = "job1", Title = "t", Tool = ToolIds.ActionPlanner, DatacenterId = "dc1", DatacenterName = "DC 1", RequestedBy = "u1@x" });
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(global::Entities.Settings.ActionPlannerSettings.Parallelism).Returns(4);
        _Maintenance = Substitute.For<IMaintenanceService>();
        _Audit = Substitute.For<IAuditService>();
        _Runner = new ActionPlanRunner(_Inventory, _Guests, _Packages, _Maintenance, _Hardware, Substitute.For<IToolsService>(),
            Substitute.For<INodeTuningService>(), Substitute.For<IHostBackupService>(), _ClusterPower, _NodeOps, _Ceph, Substitute.For<IPbsService>(), Substitute.For<IDockerService>(), Substitute.For<IDatacenterActionsService>(), Substitute.For<IPbsHostService>(), _Tracker, _Jobs, _Arming, _PbsServers, _Resolver,
            _Audit, settings, TimeProvider.System, NullLogger<ActionPlanRunner>.Instance, maintenances: _Maintenances = new MaintenanceRegistry(_Jobs, Substitute.For<IProxmoxClientFactory>()));
    }

    private static ActionPlanRun Run(params ActionStepDto[] steps) => new(1, "Nuit", "dc1", [101, 102, 103],
        steps.Length == 0 ? [new ActionStepDto { Kind = ActionStepKind.Reboot }] : steps, DateTimeOffset.UtcNow, DatacenterProtection.Production,
        new AppUser("u1", "u1@x", [], null, null), new AccessInputs("u1", "u1@x", [], []));

    /// <summary>The same, left at its set time under the approval of its author.</summary>
    private static ActionPlanRun Approved(ActionPlanRun run) => run with { User = run.User with { Automated = true }, ApprovedBy = ScheduleArmedBy.Code };

    private static JobStepContext Context(List<string> messages) => new("job1", 0, m =>
    {
        messages.Add(m);
        return Task.CompletedTask;
    }, _ => Task.CompletedTask);

    /// <summary>Two runs at once would go back twice to "the last snapshot", or cut a VM twice.</summary>
    [Test]
    public async Task LaunchAsync_WhenTheFormerRunOfTheScheduleIsNotFinished_ShouldRefuseUntilItEnds()
    {
        _Arming.IsArmed("u1", _Datacenter).Returns(true);
        var job = new JobDto { Id = "job1", Title = "t", Tool = ToolIds.ActionPlanner, DatacenterId = "dc1", DatacenterName = "DC 1", RequestedBy = "u1@x" };
        _Jobs.Get("job1").Returns(job with { State = JobState.Running });

        var first = await _Runner.LaunchAsync(Run(), CancellationToken.None);
        var second = await _Runner.LaunchAsync(Run(), CancellationToken.None);
        var other = await _Runner.LaunchAsync(Run() with { ScheduleId = 2 }, CancellationToken.None);
        _Jobs.Get("job1").Returns(job with { State = JobState.Ok });
        var after = await _Runner.LaunchAsync(Run(), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(first.Job, Is.Not.Null);
            Assert.That(second.Job, Is.Null, "le passage précédent tourne encore");
            Assert.That(second.Refusal, Does.Contain("précédent"));
            Assert.That(other.Job, Is.Not.Null, "une autre programmation n'attend pas");
            Assert.That(after.Job, Is.Not.Null);
        });
    }

    /// <summary>The first failure stops the node: the message names the VM that failed and those that were not handled.</summary>
    [TestCase(202, "Échec sur vm202 (202) : ", "plein. La suite du nœud n'a pas été traitée : vm203 (203)", new[] { 201, 202 })]
    [TestCase(201, "Échec sur vm201 (201) : ", "plein. La suite du nœud n'a pas été traitée :\nvm202 (202)\nvm203 (203)", new[] { 201 })]
    [TestCase(203, "Échec sur vm203 (203) : ", "plein.", new[] { 201, 202, 203 })]
    public async Task NodeStep_WhenAVmFails_ShouldStopThereAndNameTheRest(int failing, string start, string end, int[] handled)
    {
        List<int> moved = [];
        _Arming.IsArmed("u1", _Datacenter).Returns(true);
        _Resolver.ResolveAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns(new EffectiveAccessDto { PrincipalId = "u1", Grants = [new AccessGrant(Capabilities.VmDisks, ScopeType.All, null, null)] });
        _Inventory.GetNodesAsync(_Datacenter, Arg.Any<CancellationToken>()).Returns([new NodeSummary { DatacenterId = "dc1", DatacenterName = "DC 1", Name = "pve1" }]);
        _Inventory.GetGuestsAsync(_Datacenter, Arg.Any<CancellationToken>()).Returns([Guest(203), Guest(201), Guest(202)]);
        _Inventory.FindGuestAsync("dc1", Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(c => new GuestContext(_Datacenter, Guest(c.ArgAt<int>(1))));
        _Guests.GetDetailAsync("dc1", Arg.Any<int>(), false, Arg.Any<CancellationToken>()).Returns(c => new GuestDetailDto
        {
            Datacenter = new DatacenterRef("dc1", "DC 1", DatacenterProtection.Production), Summary = Guest(c.ArgAt<int>(1)),
            Disks = [new GuestDisk { Key = "scsi0", Storage = "local", Movable = true }]
        });
        _Guests.MoveDisksAsync("dc1", Arg.Any<int>(), Arg.Any<MoveDisksRequest>(), Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(c =>
        {
            moved.Add(c.ArgAt<int>(1));
            return c.ArgAt<int>(1) == failing ? throw ApiException.InvalidState("Stockage plein.") : FinishedJob();
        });
        await _Runner.LaunchAsync(Run(new ActionStepDto { Kind = ActionStepKind.MoveDisks, Storage = "fast" }) with { VmIds = [], TargetKind = PlanTargetKind.Node, NodeNames = ["pve1"] },
            CancellationToken.None);
        var steps = (IReadOnlyList<JobStep>)_Jobs.ReceivedCalls().Single(c => c.GetMethodInfo().Name == nameof(IJobRunner.StartAsync)).GetArguments()[4]!;

        var error = (await Assert.ThrowsAsync<InvalidOperationException>(() => steps.Single().Run!(Context([]), CancellationToken.None)))!;

        Assert.Multiple(() =>
        {
            Assert.That(error.Message, Does.StartWith(start).And.EndWith(end));
            Assert.That(moved, Is.EqualTo(handled), "les suivantes ne sont pas touchées");
        });
    }

    /// <summary>A node says once, at its end, how many actions were done on all its VMs.</summary>
    [Test]
    public async Task NodeStep_WhenSeveralVmsAreHandled_ShouldCountTheirActionsTogether()
    {
        _Arming.IsArmed("u1", _Datacenter).Returns(true);
        _Resolver.ResolveAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns(new EffectiveAccessDto { PrincipalId = "u1", Grants = [new AccessGrant(Capabilities.VmDisks, ScopeType.All, null, null)] });
        _Inventory.GetNodesAsync(_Datacenter, Arg.Any<CancellationToken>()).Returns([new NodeSummary { DatacenterId = "dc1", DatacenterName = "DC 1", Name = "pve1" }]);
        _Inventory.GetGuestsAsync(_Datacenter, Arg.Any<CancellationToken>()).Returns([Guest(201), Guest(202)]);
        _Inventory.FindGuestAsync("dc1", Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(c => new GuestContext(_Datacenter, Guest(c.ArgAt<int>(1))));
        _Guests.GetDetailAsync("dc1", Arg.Any<int>(), false, Arg.Any<CancellationToken>()).Returns(c => new GuestDetailDto
        {
            Datacenter = new DatacenterRef("dc1", "DC 1", DatacenterProtection.Production), Summary = Guest(c.ArgAt<int>(1)),
            Disks = [new GuestDisk { Key = "scsi0", Storage = "local", Movable = true }]
        });
        _Guests.MoveDisksAsync("dc1", Arg.Any<int>(), Arg.Any<MoveDisksRequest>(), Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(_ => FinishedJob());
        await _Runner.LaunchAsync(Run(new ActionStepDto { Kind = ActionStepKind.MoveDisks, Storage = "fast" }) with { VmIds = [], TargetKind = PlanTargetKind.Node, NodeNames = ["pve1"] },
            CancellationToken.None);
        var steps = (IReadOnlyList<JobStep>)_Jobs.ReceivedCalls().Single(c => c.GetMethodInfo().Name == nameof(IJobRunner.StartAsync)).GetArguments()[4]!;
        var messages = new List<string>();

        await steps.Single().Run!(Context(messages), CancellationToken.None);

        Assert.That(messages.Where(m => m.StartsWith("Terminé", StringComparison.Ordinal)), Is.EqualTo(new[] { "Terminé : 2 actions faites" }));
    }

    [Test]
    public async Task RunChainAsync_WhenMoveDisks_ShouldKeepTheOldVolumes()
    {
        _Inventory.FindGuestAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns(new GuestContext(_Datacenter, Guest(101)));
        _Guests.GetDetailAsync("dc1", 101, false, Arg.Any<CancellationToken>()).Returns(new GuestDetailDto
        {
            Datacenter = new DatacenterRef("dc1", "DC 1", DatacenterProtection.Production), Summary = Guest(101), Disks = [new GuestDisk { Key = "scsi0", Storage = "local", Movable = true }, new GuestDisk { Key = "scsi1", Storage = "fast", Movable = true }]
        });
        _Guests.MoveDisksAsync("dc1", 101, Arg.Any<MoveDisksRequest>(), Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(_ => FinishedJob());

        await _Runner.RunChainAsync(Run(new ActionStepDto { Kind = ActionStepKind.MoveDisks, Storage = "fast" }), new AppUser("u1", "u1@x", [], null, null), 101, "t",
            Context([]), CancellationToken.None);

        await _Guests.Received(1).MoveDisksAsync("dc1", 101, Arg.Is<MoveDisksRequest>(r => !r.DeleteSource && r.Moves.Count == 1 && r.Moves[0].Disk == "scsi0"),
            Arg.Any<AppUser>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunEachAsync(
            SetUp,
            null,
            ("LaunchAsync_WhenThePbsWasArmedAtCreationAndIsNoMoreArmed_ShouldStartAndHoldTheJobForThePbs", LaunchAsync_WhenThePbsWasArmedAtCreationAndIsNoMoreArmed_ShouldStartAndHoldTheJobForThePbs),
            ("RunChainAsync_WhenTheFinishedEventIsMissed_ShouldReadTheJobStateAgain", RunChainAsync_WhenTheFinishedEventIsMissed_ShouldReadTheJobStateAgain),
            ("RunChainAsync_WhenAnActionFails_ShouldStopThisVmOnly", RunChainAsync_WhenAnActionFails_ShouldStopThisVmOnly),
            ("RunChainAsync_WhenRollbackLastDeleteWithoutSnapshotInTheChain_ShouldUseTheLatestOfTheVmThenDeleteIt", RunChainAsync_WhenRollbackLastDeleteWithoutSnapshotInTheChain_ShouldUseTheLatestOfTheVmThenDeleteIt),
            ("LaunchAsync_WhenASnapshotIsTakenAfterTheStart_ShouldGoBackToTheOneOfTheStart", LaunchAsync_WhenASnapshotIsTakenAfterTheStart_ShouldGoBackToTheOneOfTheStart),
            ("RunChainAsync_WhenTheSnapshotsWereUnreadableAtTheStart_ShouldFailWithoutGoingBack", RunChainAsync_WhenTheSnapshotsWereUnreadableAtTheStart_ShouldFailWithoutGoingBack),
            ("LaunchAsync_WhenMadeByAKey_ShouldStartTheJobUnderTheKey", LaunchAsync_WhenMadeByAKey_ShouldStartTheJobUnderTheKey),
            ("RunObjectStepAsync_WhenCephAlign_ShouldAlignEachNodeBehindInTurn", RunObjectStepAsync_WhenCephAlign_ShouldAlignEachNodeBehindInTurn),
            ("LaunchAsync_WhenThePbsFunctionIsOnlyOnTheDatacenter_ShouldRefuse", LaunchAsync_WhenThePbsFunctionIsOnlyOnTheDatacenter_ShouldRefuse),
            ("LaunchAsync_WhenDatacenterTarget_ShouldReadItsVmsOfTheMoment", LaunchAsync_WhenDatacenterTarget_ShouldReadItsVmsOfTheMoment),
            ("LaunchAsync_WhenClusterTarget_ShouldRunOneObjectStep", LaunchAsync_WhenClusterTarget_ShouldRunOneObjectStep),
            ("ActionPlannerController_WhenMutating_ShouldRequireScheduleRolesAndStrictLimit", () => { ActionPlannerController_WhenMutating_ShouldRequireScheduleRolesAndStrictLimit(); return Task.CompletedTask; }),
            ("RunNodeStepAsync_WhenNodeStarted_ShouldWaitUntilItIsOnline", RunNodeStepAsync_WhenNodeStarted_ShouldWaitUntilItIsOnline),
            ("RunNodeStepAsync_WhenItStopsANode_ShouldLeaveItsStartFree", RunNodeStepAsync_WhenItStopsANode_ShouldLeaveItsStartFree),
            ("RunChainAsync_WhenThePackagesJobEndsInWarning_ShouldGoOn", RunChainAsync_WhenThePackagesJobEndsInWarning_ShouldGoOn),
            ("RunChainAsync_WhenVmDeleted_ShouldReportAndSkip", RunChainAsync_WhenVmDeleted_ShouldReportAndSkip),
            ("LaunchAsync_WhenArmed_ShouldStartOneJobWithOneStepPerVm", LaunchAsync_WhenArmed_ShouldStartOneJobWithOneStepPerVm),
            ("RunChainAsync_WhenTheVmIsAlreadyOutOfHa_ShouldSkipTheRemoval", RunChainAsync_WhenTheVmIsAlreadyOutOfHa_ShouldSkipTheRemoval),
            ("RunNodeStepAsync_WhenFirmwareNothingToUpdate_ShouldSkip", RunNodeStepAsync_WhenFirmwareNothingToUpdate_ShouldSkip),
            ("RunChainAsync_WhenForceStopOnRunningVm_ShouldCallStop", RunChainAsync_WhenForceStopOnRunningVm_ShouldCallStop),
            ("RunChainAsync_WhenTheVmIsAlreadyInTheWantedPowerState_ShouldSayItAndNotCountTheActionDone", RunChainAsync_WhenTheVmIsAlreadyInTheWantedPowerState_ShouldSayItAndNotCountTheActionDone),
            ("LaunchAsync_WhenNotArmed_ShouldRefuseWithoutJob", LaunchAsync_WhenNotArmed_ShouldRefuseWithoutJob),
            ("LaunchAsync_WhenThePbsWasNotMemorizedArmed_ShouldKeepTheFormerBehaviourWithoutHoldingThePbs", LaunchAsync_WhenThePbsWasNotMemorizedArmed_ShouldKeepTheFormerBehaviourWithoutHoldingThePbs),
            ("LaunchAsync_WhenThePbsWasArmedButTheDatacenterIsNot_ShouldStillRefuse", LaunchAsync_WhenThePbsWasArmedButTheDatacenterIsNot_ShouldStillRefuse),
            ("RunNodeStepAsync_WhenNodeCertificate_ShouldRenewThatNodeOnly", RunNodeStepAsync_WhenNodeCertificate_ShouldRenewThatNodeOnly),
            ("RunNodeStepAsync_WhenNodeSshScript_ShouldUpdateThatNodeInAJobOfItsOwn", RunNodeStepAsync_WhenNodeSshScript_ShouldUpdateThatNodeInAJobOfItsOwn),
            ("RunNodeStepAsync_WhenTheScriptIsUpToDate_ShouldSkip", RunNodeStepAsync_WhenTheScriptIsUpToDate_ShouldSkip),
            ("LaunchAsync_WhenNodesTarget_ShouldRunOneStepPerNodeOneAtATime", LaunchAsync_WhenNodesTarget_ShouldRunOneStepPerNodeOneAtATime),
            ("LaunchAsync_WhenRightWithdrawn_ShouldRefuse", LaunchAsync_WhenRightWithdrawn_ShouldRefuse),
            ("LaunchAsync_WhenTheKeyThatMadeItIsRevoked_ShouldRefuseAndAuditItAsTheKeys", LaunchAsync_WhenTheKeyThatMadeItIsRevoked_ShouldRefuseAndAuditItAsTheKeys),
            ("LaunchAsync_WhenAKeyMadeItAndOnlyItsPersonIsArmed_ShouldRefuse", LaunchAsync_WhenAKeyMadeItAndOnlyItsPersonIsArmed_ShouldRefuse),
            ("LaunchAsync_WhenTheKeyNoLongerOpensTheGesture_ShouldRefuseAndAuditItAsTheKeys", LaunchAsync_WhenTheKeyNoLongerOpensTheGesture_ShouldRefuseAndAuditItAsTheKeys),
            ("RunNodeStepAsync_WhenNodeStaysOffline_ShouldFailAfterTheDelay", () => { RunNodeStepAsync_WhenNodeStaysOffline_ShouldFailAfterTheDelay(); return Task.CompletedTask; }));

        async Task LaunchAsync_WhenThePbsWasArmedAtCreationAndIsNoMoreArmed_ShouldStartAndHoldTheJobForThePbs()
        {
            var server = TestData.Datacenter("pbs1");
            _PbsServers.GetAsync("pbs1", Arg.Any<CancellationToken>()).Returns(server);

            IReadOnlyList<JobStep> steps = [];
            _Jobs.StartAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<DatacenterRecord>(), Arg.Any<AppUser>(), Arg.Do<IReadOnlyList<JobStep>>(s => steps = s), Arg.Any<int>(),
                Arg.Any<string?>(), Arg.Any<global::Entities.Services.OperationCode?>()).Returns(new JobDto { Id = "job1", Title = "t", Tool = ToolIds.ActionPlanner, DatacenterId = "dc1", DatacenterName = "DC 1", RequestedBy = "u1@x" });

            var launch = await _Runner.LaunchAsync(Approved(PbsRun(pbsArmed: true)), CancellationToken.None);
            // Nothing is set after the launch (the job is already running); the PBS guard is set by the step, before its first write.
            var afterLaunch = _Arming.ReceivedCalls().Count(c => (string?)c.GetArguments().FirstOrDefault() == "job1");
            // The step then fails on the fake PBS service: only the guard, set before, matters.
            await Assert.ThatAsync(() => steps[0].Run!(Context([]), CancellationToken.None), Throws.InstanceOf<InvalidOperationException>());

            Assert.Multiple(() =>
            {
                Assert.That(launch.Job?.Id, Is.EqualTo("job1"));
                Assert.That(afterLaunch, Is.Zero, "garde posée après le démarrage du job");
            });
            _Arming.Received(1).HoldForScheduledJob("job1", "u1", server);
        }

        async Task RunChainAsync_WhenTheFinishedEventIsMissed_ShouldReadTheJobStateAgain()
        {
            _Inventory.FindGuestAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns(new GuestContext(_Datacenter, Guest(101)));
            _Packages.StartAsync(Arg.Any<GuestPackagesRequest>(), Arg.Any<AppUser>(), Arg.Any<CancellationToken>(), Arg.Any<AccessInputs?>())
                .Returns(Job("pk", JobState.Running));
            // No Finished event: only the reread state says the job is finished.
            _Jobs.Get("pk").Returns(Job("pk", JobState.Ok));
            var run = Run(new ActionStepDto { Kind = ActionStepKind.PackagesUpdate });
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

            var messages = new List<string>();
            await _Runner.RunChainAsync(run, new AppUser("u1", "u1@x", [], null, null), 101, "t", Context(messages), timeout.Token);

            Assert.That(messages[^1], Is.EqualTo("Terminé : 1 action faite"));
        }

        async Task RunChainAsync_WhenAnActionFails_ShouldStopThisVmOnly()
        {
            foreach (var vm in new[] { 101, 102 })
                _Inventory.FindGuestAsync("dc1", vm, Arg.Any<CancellationToken>()).Returns(new GuestContext(_Datacenter, Guest(vm)));
            _Guests.PowerAsync("dc1", 101, PowerAction.Reboot, Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).ThrowsAsync(ApiException.InvalidState("verrouillée"));
            _Guests.PowerAsync("dc1", 102, Arg.Any<PowerAction>(), Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(new OperationResult());
            var run = Run(new ActionStepDto { Kind = ActionStepKind.Reboot }, new ActionStepDto { Kind = ActionStepKind.Shutdown });
            var user = new AppUser("u1", "u1@x", [], null, null);

            await Assert.ThatAsync(() => _Runner.RunChainAsync(run, user, 101, "t", Context([]), CancellationToken.None), Throws.InstanceOf<InvalidOperationException>());
            await _Runner.RunChainAsync(run, user, 102, "t", Context([]), CancellationToken.None);

            await _Guests.DidNotReceive().PowerAsync("dc1", 101, PowerAction.Shutdown, Arg.Any<AppUser>(), Arg.Any<CancellationToken>());
            await _Guests.Received(1).PowerAsync("dc1", 102, PowerAction.Reboot, Arg.Any<AppUser>(), Arg.Any<CancellationToken>());
            await _Guests.Received(1).PowerAsync("dc1", 102, PowerAction.Shutdown, Arg.Any<AppUser>(), Arg.Any<CancellationToken>());
        }

        async Task RunChainAsync_WhenRollbackLastDeleteWithoutSnapshotInTheChain_ShouldUseTheLatestOfTheVmThenDeleteIt()
        {
            _Inventory.FindGuestAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns(new GuestContext(_Datacenter, Guest(101)));
            var recent = new SnapshotDto { Name = "recent", Created = DateTimeOffset.UtcNow };
            _Guests.RollbackSnapshotAsync("dc1", 101, "recent", Arg.Any<SnapshotRollbackRequest>(), Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(new OperationResult());
            _Guests.DeleteSnapshotAsync("dc1", 101, "recent", "vm101", Arg.Any<AppUser>(), Arg.Any<CancellationToken>(), recent.Created).Returns(new OperationResult());

            await _Runner.RunChainAsync(Run(new ActionStepDto { Kind = ActionStepKind.RollbackLastDelete }) with { LastSnapshots = new Dictionary<int, SnapshotsAtStart> { [101] = new(recent, recent.Created) } }, new AppUser("u1", "u1@x", [], null, null), 101, "t",
                Context([]), CancellationToken.None);

            await _Guests.Received(1).RollbackSnapshotAsync("dc1", 101, "recent", Arg.Is<SnapshotRollbackRequest>(r => r.StartAfter && r.ConfirmName == "vm101" && r.Created == recent.Created),
                Arg.Any<AppUser>(), Arg.Any<CancellationToken>());
            await _Guests.Received(1).DeleteSnapshotAsync("dc1", 101, "recent", "vm101", Arg.Any<AppUser>(), Arg.Any<CancellationToken>(), recent.Created);
        }

        async Task LaunchAsync_WhenASnapshotIsTakenAfterTheStart_ShouldGoBackToTheOneOfTheStart()
        {
            _Arming.IsArmed("u1", _Datacenter).Returns(true);
            _Inventory.GetGuestsAsync(_Datacenter, Arg.Any<CancellationToken>()).Returns([Guest(101)]);
            _Inventory.FindGuestAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns(new GuestContext(_Datacenter, Guest(101)));
            _Guests.GetSnapshotsAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns([new SnapshotDto { Name = "wanted", Created = DateTimeOffset.UtcNow.AddDays(-1) }]);
            _Guests.RollbackSnapshotAsync("dc1", 101, Arg.Any<string>(), Arg.Any<SnapshotRollbackRequest>(), Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(new OperationResult());

            var launch = await _Runner.LaunchAsync(Run(new ActionStepDto { Kind = ActionStepKind.RollbackLast }) with { VmIds = [101] }, CancellationToken.None);
            var steps = (IReadOnlyList<JobStep>)_Jobs.ReceivedCalls().Single(c => c.GetMethodInfo().Name == nameof(IJobRunner.StartAsync)).GetArguments()[4]!;
            // Somebody takes a snapshot while the job waits for its turn.
            _Guests.GetSnapshotsAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns([
                new SnapshotDto { Name = "wanted", Created = DateTimeOffset.UtcNow.AddDays(-1) }, new SnapshotDto { Name = "later", Created = DateTimeOffset.UtcNow }
            ]);
            await steps[0].Run!(Context([]), CancellationToken.None);

            Assert.That(launch.Job, Is.Not.Null, launch.Refusal);
            await _Guests.Received(1).RollbackSnapshotAsync("dc1", 101, "wanted", Arg.Any<SnapshotRollbackRequest>(), Arg.Any<AppUser>(), Arg.Any<CancellationToken>());
            await _Guests.DidNotReceive().RollbackSnapshotAsync("dc1", 101, "later", Arg.Any<SnapshotRollbackRequest>(), Arg.Any<AppUser>(), Arg.Any<CancellationToken>());
        }

        async Task RunChainAsync_WhenTheSnapshotsWereUnreadableAtTheStart_ShouldFailWithoutGoingBack()
        {
            _Inventory.FindGuestAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns(new GuestContext(_Datacenter, Guest(101)));
            _Guests.GetSnapshotsAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns([new SnapshotDto { Name = "recent", Created = DateTimeOffset.UtcNow }]);

            await Assert.ThatAsync(() => _Runner.RunChainAsync(Run(new ActionStepDto { Kind = ActionStepKind.RollbackLast }) with { LastSnapshots = new Dictionary<int, SnapshotsAtStart>() },
                new AppUser("u1", "u1@x", [], null, null), 101, "t", Context([]), CancellationToken.None), Throws.Exception);

            await _Guests.DidNotReceiveWithAnyArgs().RollbackSnapshotAsync(default!, default, default!, default!, default!, default);
        }

        async Task LaunchAsync_WhenMadeByAKey_ShouldStartTheJobUnderTheKey()
        {
            _Resolver.KeyNowAsync(7, Arg.Any<CancellationToken>()).Returns(new KeyNow(true, null, "plan"));
            _Arming.IsArmed(AppUser.ArmingIdOf("u1", 7), _Datacenter).Returns(true);

            var launch = await _Runner.LaunchAsync(Run() with { Inputs = new AccessInputs("u1", "u1@x", [], [], null, 7) }, CancellationToken.None);
            var user = (AppUser)_Jobs.ReceivedCalls().Single(c => c.GetMethodInfo().Name == nameof(IJobRunner.StartAsync)).GetArguments()[3]!;

            Assert.That(launch.Job, Is.Not.Null, launch.Refusal);
            Assert.That((user.TokenId, user.ArmingId), Is.EqualTo(((long?)7, AppUser.ArmingIdOf("u1", 7))));
        }

        async Task RunObjectStepAsync_WhenCephAlign_ShouldAlignEachNodeBehindInTurn()
        {
            _Ceph.BehindNodesAsync("dc1", Arg.Any<CancellationToken>()).Returns(["pve2", "pve3"]);
            _Ceph.AlignAsync("dc1", Arg.Any<CephAlignRequest>(), Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(_ => FinishedJob());
            var done = await _Runner.RunObjectStepAsync(Run() with { TargetKind = PlanTargetKind.Cluster }, new AppUser("u1", "u1@x", [], null, null), _Datacenter,
                new PlanTargetResolution([], []), new ActionStepDto { Kind = ActionStepKind.CephAlign }, CancellationToken.None);
            Assert.That(done, Is.True);
            Received.InOrder(() =>
            {
                _Ceph.AlignAsync("dc1", Arg.Is<CephAlignRequest>(r => r.Node == "pve2"), Arg.Any<AppUser>(), Arg.Any<CancellationToken>());
                _Ceph.AlignAsync("dc1", Arg.Is<CephAlignRequest>(r => r.Node == "pve3"), Arg.Any<AppUser>(), Arg.Any<CancellationToken>());
            });
        }

        async Task LaunchAsync_WhenThePbsFunctionIsOnlyOnTheDatacenter_ShouldRefuse()
        {
            // The PBS API asks for the function on "all"; at the scheduled time, a right on the datacenter alone is not enough.
            _Arming.IsArmed("u1", _Datacenter).Returns(true);
            var run = PbsRun(pbsArmed: false);
            _Resolver.ResolveAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
                .Returns(new EffectiveAccessDto { PrincipalId = "u1", Grants = [new AccessGrant(Capabilities.PbsOperate, ScopeType.Datacenter, "dc1", null)] });

            var launch = await _Runner.LaunchAsync(run, CancellationToken.None);

            Assert.That(launch.Job, Is.Null);
            Assert.That(launch.Refusal, Does.Contain("u1@x"));
        }

        async Task LaunchAsync_WhenDatacenterTarget_ShouldReadItsVmsOfTheMoment()
        {
            _Arming.IsArmed("u1", _Datacenter).Returns(true);
            GivenNodesAndGuests();
            _Resolver.ResolveAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
                .Returns(new EffectiveAccessDto { PrincipalId = "u1", Grants = [new AccessGrant(Capabilities.VmBackups, ScopeType.All, null, null)] });
            await _Runner.LaunchAsync(Run(new ActionStepDto { Kind = ActionStepKind.Backup, Storage = "pbs" }) with { VmIds = [], TargetKind = PlanTargetKind.Datacenter },
                CancellationToken.None);
            await _Jobs.Received(1).StartAsync(ToolIds.ActionPlanner, Arg.Any<string>(), _Datacenter, Arg.Any<AppUser>(),
                Arg.Is<IReadOnlyList<JobStep>>(s => s.Count == 3), 4, Arg.Any<string?>(), Arg.Any<global::Entities.Services.OperationCode?>());
        }

        async Task LaunchAsync_WhenClusterTarget_ShouldRunOneObjectStep()
        {
            _Arming.IsArmed("u1", _Datacenter).Returns(true);
            GivenNodesAndGuests();
            _Resolver.ResolveAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
                .Returns(new EffectiveAccessDto { PrincipalId = "u1", Grants = [new AccessGrant(Capabilities.NodesMaintenance, ScopeType.All, null, null)] });
            await _Runner.LaunchAsync(Run(new ActionStepDto { Kind = ActionStepKind.ClusterCertificates }) with { VmIds = [], TargetKind = PlanTargetKind.Cluster, TargetId = "dc1" },
                CancellationToken.None);
            await _Jobs.Received(1).StartAsync(ToolIds.ActionPlanner, Arg.Any<string>(), _Datacenter, Arg.Any<AppUser>(),
                Arg.Is<IReadOnlyList<JobStep>>(s => s.Count == 1), 1, Arg.Any<string?>(), Arg.Any<global::Entities.Services.OperationCode?>());
        }

        void ActionPlannerController_WhenMutating_ShouldRequireScheduleRolesAndStrictLimit()
        {
            // The entry also opens to action functions on VMs (account limited to pools or VMs), and
            // only to them: the service checks each action again on each of its VMs, "VM" target only, node and storage in its
            // groups (ActionPlannerScope); a datacenter read in full keeps "Node maintenance" (RequireManage).
            var expected = string.Join(',', new[] { UserRoles.ScheduleActions }
                .Concat(ActionPlannerScope.GuestFunctions.Select(f => UserRoles.FunctionPrefix + f)));
            Assert.That(expected, Is.EqualTo(UserRoles.ScheduleGuestActions), "rien de plus que les fonctions revérifiées VM par VM");
            foreach (var name in new[] { "CreateAsync", "UpdateAsync", "DeleteAsync", "PauseAsync", "ResumeAsync", "RunNowAsync" })
            {
                var method = typeof(ActionPlannerController).GetMethod(name)!;
                Assert.That(method.GetCustomAttributes(typeof(AuthorizeAttribute), false).Cast<AuthorizeAttribute>().Single().Roles, Is.EqualTo(UserRoles.ScheduleGuestActions), name);
                Assert.That(method.GetCustomAttributes(typeof(EnableRateLimitingAttribute), false).Cast<EnableRateLimitingAttribute>().Single().PolicyName,
                    Is.EqualTo("strict"), name);
            }
        }

        async Task RunNodeStepAsync_WhenNodeStarted_ShouldWaitUntilItIsOnline()
        {
            NodeSummary Node(bool online) => new() { DatacenterId = "dc1", DatacenterName = "DC 1", Name = "pve1", Status = online ? "online" : "offline" };
            _Inventory.GetNodesAsync(_Datacenter, Arg.Any<CancellationToken>()).Returns([Node(false)], [Node(true)]);
            var done = await _Runner.RunNodeStepAsync(Run() with { TargetKind = PlanTargetKind.Node }, new AppUser("u1", "u1@x", [], null, null), _Datacenter, "pve1",
                new ActionStepDto { Kind = ActionStepKind.NodeStart }, "t", Context([]), CancellationToken.None);
            Assert.That(done, Is.True);
            await _Hardware.Received(1).PowerOnAsync("dc1", "pve1", Arg.Any<AppUser>(), Arg.Any<CancellationToken>());
            await _Inventory.Received(2).GetNodesAsync(_Datacenter, Arg.Any<CancellationToken>());
        }

        // Stopped in the evening, started in the morning: the maintenance of the stop stays open until the node is back.
        async Task RunNodeStepAsync_WhenItStopsANode_ShouldLeaveItsStartFree()
        {
            _Jobs.Get("stop").Returns(Job("stop", JobState.Waiting));
            _Jobs.Get("hand").Returns(Job("hand", JobState.Waiting));
            _Maintenance.StartAsync("dc1", "pve1", Arg.Any<MaintenanceRequest>(), Arg.Any<AppUser>(), Arg.Any<CancellationToken>(), true).Returns(_ =>
            {
                _Maintenances.Register("dc1", "pve1", "stop");
                return Job("stop", JobState.Running);
            });
            var done = await _Runner.RunNodeStepAsync(Run() with { TargetKind = PlanTargetKind.Node }, new AppUser("u1", "u1@x", [], null, null), _Datacenter, "pve1",
                new ActionStepDto { Kind = ActionStepKind.NodeShutdown }, "t", Context([]), CancellationToken.None);
            _Maintenances.Register("dc1", "pve2", "hand");

            Assert.Multiple(() =>
            {
                Assert.That(done, Is.True);
                Assert.That(_Maintenances.Active("dc1", "pve1"), Is.Not.Null, "still in maintenance for everything else");
                Assert.That(_Maintenances.StartRefusal("dc1", "pve1"), Is.Null);
                Assert.That(_Maintenances.StartRefusal("dc1", "pve2"), Is.Not.Null);
            });
        }

        async Task RunChainAsync_WhenThePackagesJobEndsInWarning_ShouldGoOn()
        {
            _Inventory.FindGuestAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns(new GuestContext(_Datacenter, Guest(101)));
            _Packages.StartAsync(Arg.Any<GuestPackagesRequest>(), Arg.Any<AppUser>(), Arg.Any<CancellationToken>(), Arg.Any<AccessInputs?>())
                .Returns(Job("pk", JobState.Warning));
            _Guests.PowerAsync("dc1", 101, PowerAction.Reboot, Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(new OperationResult());
            var run = Run(new ActionStepDto { Kind = ActionStepKind.PackagesUpdate }, new ActionStepDto { Kind = ActionStepKind.Reboot });

            await _Runner.RunChainAsync(run, new AppUser("u1", "u1@x", [], null, null), 101, "t", Context([]), CancellationToken.None);

            await _Guests.Received(1).PowerAsync("dc1", 101, PowerAction.Reboot, Arg.Any<AppUser>(), Arg.Any<CancellationToken>());
        }

        async Task RunChainAsync_WhenVmDeleted_ShouldReportAndSkip()
        {
            _Inventory.FindGuestAsync("dc1", 101, Arg.Any<CancellationToken>()).ThrowsAsync(ApiException.NotFound("absente"));
            var messages = new List<string>();
            var result = await _Runner.RunChainAsync(Run(), new AppUser("u1", "u1@x", [], null, null), 101, "t", Context(messages), CancellationToken.None);
            Assert.That(result, Is.Null);
            Assert.That(messages, Does.Contain(global::Entities.Resources.Messages.ActionPlanner_Vm_Missing));
            await _Guests.DidNotReceiveWithAnyArgs().PowerAsync(default!, default, default, default!, default);
        }

        async Task LaunchAsync_WhenArmed_ShouldStartOneJobWithOneStepPerVm()
        {
            _Arming.IsArmed("u1", _Datacenter).Returns(true);
            var launch = await _Runner.LaunchAsync(Run(), CancellationToken.None);
            Assert.That(launch.Job?.Id, Is.EqualTo("job1"));
            await _Jobs.Received(1).StartAsync(ToolIds.ActionPlanner, Arg.Any<string>(), _Datacenter, Arg.Any<AppUser>(),
                Arg.Is<IReadOnlyList<JobStep>>(s => s.Count == 3), 4, Arg.Any<string?>(), Arg.Any<global::Entities.Services.OperationCode?>());
            _Arming.DidNotReceiveWithAnyArgs().HoldForJob(default!, default!, default!); // set by each step (JobRunner), never after the launch
            // Done by a person (no key): no key reread, nothing changes.
            await _Resolver.DidNotReceiveWithAnyArgs().KeyNowAsync(default, default);
        }

        // Schedule made by an API/MCP key: key revoked or expired at the scheduled time = audited refusal, said of the key (the author's bell repeats
        // it).
        async Task LaunchAsync_WhenTheKeyThatMadeItIsRevoked_ShouldRefuseAndAuditItAsTheKeys()
        {
            _Arming.IsArmed("u1", _Datacenter).Returns(true);
            _Resolver.KeyNowAsync(7, Arg.Any<CancellationToken>()).Returns(new KeyNow(false, null, "ci"));

            var launch = await _Runner.LaunchAsync(Run() with { Inputs = new AccessInputs("u1", "u1@x", [], [], null, 7) }, CancellationToken.None);

            Assert.That(launch.Job, Is.Null);
            Assert.That(launch.Refusal, Does.Contain("ci"));
            await _Jobs.DidNotReceiveWithAnyArgs().StartAsync(default!, default!, default!, default!, default!, default, default, default);
            AssertAuditedAsKeyRefusal();
        }

        // The person's arming is for what they do themselves, never for what one of their keys has scheduled.
        async Task LaunchAsync_WhenAKeyMadeItAndOnlyItsPersonIsArmed_ShouldRefuse()
        {
            _Arming.IsArmed("u1", _Datacenter).Returns(true);
            _Resolver.KeyNowAsync(7, Arg.Any<CancellationToken>()).Returns(new KeyNow(true, null, "ci"));

            var launch = await _Runner.LaunchAsync(Run() with { Inputs = new AccessInputs("u1", "u1@x", [], [], null, 7) }, CancellationToken.None);

            Assert.That(launch.Job, Is.Null);
            await _Jobs.DidNotReceiveWithAnyArgs().StartAsync(default!, default!, default!, default!, default!, default, default, default);
        }

        // Key tightened since scheduling: its limit of today (not that of the creation) closes the action.
        async Task LaunchAsync_WhenTheKeyNoLongerOpensTheGesture_ShouldRefuseAndAuditItAsTheKeys()
        {
            _Arming.IsArmed("u1", _Datacenter).Returns(true);
            var narrowed = new KeyLimit("docker:w", null);
            _Resolver.KeyNowAsync(7, Arg.Any<CancellationToken>()).Returns(new KeyNow(true, narrowed, "ci"));
            _Resolver.ForKeyAsync(Arg.Any<EffectiveAccessDto>(), narrowed, Arg.Any<CancellationToken>()).Returns(new EffectiveAccessDto { PrincipalId = "u1", Grants = [] });

            var launch = await _Runner.LaunchAsync(Run() with { Inputs = new AccessInputs("u1", "u1@x", [], [], new KeyLimit(null, null), 7) }, CancellationToken.None);

            Assert.That(launch.Job, Is.Null);
            Assert.That(launch.Refusal, Does.Contain("clé API"));
            AssertAuditedAsKeyRefusal();
        }

        void AssertAuditedAsKeyRefusal() =>
            Assert.That(_Audit.ReceivedCalls().SelectMany(c => c.GetArguments()).OfType<AuditContext>()
                .Any(a => !a.Success && a.Detail!.Parts.Any(p => p.Key == global::Entities.Services.BellRules.ScheduleKeyKey)), Is.True,
                "refus audité sous le texte que la cloche reprend");

        async Task RunChainAsync_WhenTheVmIsAlreadyOutOfHa_ShouldSkipTheRemoval()
        {
            _Inventory.FindGuestAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns(new GuestContext(_Datacenter, Guest(101)));
            var messages = new List<string>();

            await _Runner.RunChainAsync(Run(new ActionStepDto { Kind = ActionStepKind.HaRemove }), new AppUser("u1", "u1@x", [], null, null), 101, "t",
                Context(messages), CancellationToken.None);

            await _Guests.DidNotReceiveWithAnyArgs().RemoveHaAsync(default!, default, default!, default);
            Assert.That(messages, Has.Some.Contains(global::Entities.Resources.Messages.ActionPlanner_Step_HaRemove));
        }

        async Task RunNodeStepAsync_WhenFirmwareNothingToUpdate_ShouldSkip()
        {
            _Hardware.UpdateFirmwareAsync("dc1", "pve1", Arg.Any<FirmwareUpdateRequest>(), Arg.Any<AppUser>(), Arg.Any<CancellationToken>())
                .Returns<JobDto>(_ => throw ApiException.InvalidState(string.Format(System.Globalization.CultureInfo.CurrentCulture, global::Entities.Resources.Messages.Hardware_NothingToUpdate, "pve1")));
            var done = await _Runner.RunNodeStepAsync(Run() with { TargetKind = PlanTargetKind.Node }, new AppUser("u1", "u1@x", [], null, null), _Datacenter, "pve1",
                new ActionStepDto { Kind = ActionStepKind.NodeFirmware }, "t", Context([]), CancellationToken.None);
            Assert.That(done, Is.False);
            await _Hardware.Received(1).UpdateFirmwareAsync("dc1", "pve1", Arg.Is<FirmwareUpdateRequest>(r => r.Drain && r.Keys == null), Arg.Any<AppUser>(), Arg.Any<CancellationToken>());
        }

        async Task RunChainAsync_WhenForceStopOnRunningVm_ShouldCallStop()
        {
            var guest = Guest(101) with { Status = "running" };
            _Inventory.FindGuestAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns(new GuestContext(_Datacenter, guest));
            _Guests.PowerAsync("dc1", 101, PowerAction.Stop, Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(new OperationResult());
            await _Runner.RunChainAsync(Run(new ActionStepDto { Kind = ActionStepKind.ForceStop }), new AppUser("u1", "u1@x", [], null, null), 101, "t", Context([]),
                CancellationToken.None);
            await _Guests.Received(1).PowerAsync("dc1", 101, PowerAction.Stop, Arg.Any<AppUser>(), Arg.Any<CancellationToken>());
        }

        async Task RunChainAsync_WhenTheVmIsAlreadyInTheWantedPowerState_ShouldSayItAndNotCountTheActionDone()
        {
            var stopped = Guest(101) with { Status = "stopped" };
            _Inventory.FindGuestAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns(new GuestContext(_Datacenter, stopped));
            var messages = new List<string>();
            await _Runner.RunChainAsync(Run(new ActionStepDto { Kind = ActionStepKind.ForceStop }), new AppUser("u1", "u1@x", [], null, null), 101, "t", Context(messages),
                CancellationToken.None);
            await _Guests.DidNotReceiveWithAnyArgs().PowerAsync(default!, default, default, default!, default);
            Assert.That(messages, Does.Contain(string.Format(System.Globalization.CultureInfo.CurrentCulture, global::Entities.Resources.Messages.ClusterPower_GuestAlreadyStopped, stopped.Name)));
            Assert.That(messages[^1], Is.EqualTo("Terminé : 0 action faite"));
        }

        async Task LaunchAsync_WhenNotArmed_ShouldRefuseWithoutJob()
        {
            _Arming.IsArmed("u1", _Datacenter).Returns(false);
            var launch = await _Runner.LaunchAsync(Run(), CancellationToken.None);
            Assert.That(launch.Job, Is.Null);
            Assert.That(launch.Refusal, Does.Contain(_Datacenter.Name));
            await _Jobs.DidNotReceiveWithAnyArgs().StartAsync(default!, default!, default!, default!, default!, default);
        }

        async Task LaunchAsync_WhenThePbsWasNotMemorizedArmed_ShouldKeepTheFormerBehaviourWithoutHoldingThePbs()
        {
            _Arming.IsArmed("u1", _Datacenter).Returns(true);

            var launch = await _Runner.LaunchAsync(PbsRun(pbsArmed: false), CancellationToken.None);

            Assert.That(launch.Job?.Id, Is.EqualTo("job1"));
            await _PbsServers.DidNotReceiveWithAnyArgs().GetAsync(default!, default);
            _Arming.DidNotReceiveWithAnyArgs().HoldForScheduledJob(default!, default!, default!);
        }

        async Task LaunchAsync_WhenThePbsWasArmedButTheDatacenterIsNot_ShouldStillRefuse()
        {
            _PbsServers.GetAsync("pbs1", Arg.Any<CancellationToken>()).Returns(TestData.Datacenter("pbs1"));
            _Arming.IsArmed("u1", _Datacenter).Returns(false);

            var launch = await _Runner.LaunchAsync(PbsRun(pbsArmed: true), CancellationToken.None);

            Assert.That(launch.Job, Is.Null);
            _Arming.DidNotReceiveWithAnyArgs().HoldForScheduledJob(default!, default!, default!);
        }

        async Task RunNodeStepAsync_WhenNodeCertificate_ShouldRenewThatNodeOnly()
        {
            _NodeOps.StartCertificatesAsync("dc1", Arg.Any<AppUser>(), Arg.Any<CancellationToken>(), "pve1").Returns(_ => FinishedJob());
            var done = await _Runner.RunNodeStepAsync(Run() with { TargetKind = PlanTargetKind.Node }, new AppUser("u1", "u1@x", [], null, null), _Datacenter, "pve1",
                new ActionStepDto { Kind = ActionStepKind.NodeCertificate }, "t", Context([]), CancellationToken.None);
            Assert.That(done, Is.True);
            await _NodeOps.Received(1).StartCertificatesAsync("dc1", Arg.Any<AppUser>(), Arg.Any<CancellationToken>(), "pve1");
        }

        async Task RunNodeStepAsync_WhenNodeSshScript_ShouldUpdateThatNodeInAJobOfItsOwn()
        {
            _NodeOps.StartScriptsAsync("dc1", Arg.Any<NodeScriptsRequest>(), Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(_ => FinishedJob());
            Assert.That(await ScriptStepAsync(), Is.True);
            await _NodeOps.Received(1).StartScriptsAsync("dc1", Arg.Is<NodeScriptsRequest>(r => r.Nodes.Single() == "pve1" && r.UpdateScript && !r.RemoveNag),
                Arg.Any<AppUser>(), Arg.Any<CancellationToken>());
        }

        async Task RunNodeStepAsync_WhenTheScriptIsUpToDate_ShouldSkip()
        {
            _NodeOps.StartScriptsAsync("dc1", Arg.Any<NodeScriptsRequest>(), Arg.Any<AppUser>(), Arg.Any<CancellationToken>())
                .Returns<JobDto>(_ => throw ApiException.InvalidState(global::Entities.Resources.Messages.ClusterOps_NothingToDo));
            Assert.That(await ScriptStepAsync(), Is.False);
        }

        Task<bool> ScriptStepAsync() => _Runner.RunNodeStepAsync(Run() with { TargetKind = PlanTargetKind.Node }, new AppUser("u1", "u1@x", [], null, null), _Datacenter, "pve1",
            new ActionStepDto { Kind = ActionStepKind.NodeSshScript }, "t", Context([]), CancellationToken.None);

        async Task LaunchAsync_WhenNodesTarget_ShouldRunOneStepPerNodeOneAtATime()
        {
            _Arming.IsArmed("u1", _Datacenter).Returns(true);
            GivenNodesAndGuests();
            await _Runner.LaunchAsync(Run() with { VmIds = [], TargetKind = PlanTargetKind.Node, NodeNames = ["pve2", "pve1"] }, CancellationToken.None);
            await _Jobs.Received(1).StartAsync(ToolIds.ActionPlanner, Arg.Any<string>(), _Datacenter, Arg.Any<AppUser>(),
                Arg.Is<IReadOnlyList<JobStep>>(s => s.Count == 2 && s[0].Label == "pve2"), 1, Arg.Any<string?>(), Arg.Any<global::Entities.Services.OperationCode?>());
        }

        async Task LaunchAsync_WhenRightWithdrawn_ShouldRefuse()
        {
            _Arming.IsArmed("u1", _Datacenter).Returns(true);
            var launch = await _Runner.LaunchAsync(Run(new ActionStepDto { Kind = ActionStepKind.Backup, Storage = "pbs" }), CancellationToken.None);
            Assert.That(launch.Job, Is.Null);
            Assert.That(launch.Refusal, Does.Contain("u1@x"));
        }

        void RunNodeStepAsync_WhenNodeStaysOffline_ShouldFailAfterTheDelay()
        {
            _Inventory.GetNodesAsync(_Datacenter, Arg.Any<CancellationToken>()).Returns([new NodeSummary { DatacenterId = "dc1", DatacenterName = "DC 1", Name = "pve1", Status = "offline" }]);
            Assert.That(() => _Runner.RunNodeStepAsync(Run() with { TargetKind = PlanTargetKind.Node }, new AppUser("u1", "u1@x", [], null, null), _Datacenter, "pve1",
                new ActionStepDto { Kind = ActionStepKind.NodeStart }, "t", Context([]), CancellationToken.None), Throws.InstanceOf<InvalidOperationException>());
        }
    }

    private ActionPlanRun PbsRun(bool pbsArmed)
    {
        _Resolver.ResolveAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns(new EffectiveAccessDto { PrincipalId = "u1", Grants = [new AccessGrant(Capabilities.PbsOperate, ScopeType.All, null, null)] });
        return Run(new ActionStepDto { Kind = ActionStepKind.PbsVerify }) with
        {
            VmIds = [], TargetKind = PlanTargetKind.Pbs, TargetId = "pbs1", PbsArmed = pbsArmed
        };
    }

    private static JobDto Job(string id, JobState state) =>
        new() { Id = id, Title = "MAJ", Tool = ToolIds.GuestPackages, DatacenterId = "dc1", DatacenterName = "DC 1", RequestedBy = "u1@x", State = state };

    /// <summary>"Shut down, Back up, Start" whose backup fails: the VM is started again if it is still the same one, and the message says what became of it.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task RunChainAsync_WhenTheBackupFailsAfterTheShutdown_ShouldStartTheSameVmAgainOrSayItIsOff(bool replaced)
    {
        GivenAVmShutDownThenABackupThatFails();
        if (replaced)
            _Guests.EnsureSameGuestAsync(Arg.Any<GuestIdentity?>(), Arg.Any<CancellationToken>(), true).ThrowsAsync(new GuestReplacedException("autre machine"));
        _Guests.StartStoppedGuestAsync("dc1", 101, "vm101", Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(new StoppedGuestStart(true, "vm101 redémarrée."));
        var run = Run(new ActionStepDto { Kind = ActionStepKind.Shutdown }, new ActionStepDto { Kind = ActionStepKind.Backup, Storage = "pbs" },
            new ActionStepDto { Kind = ActionStepKind.Start });

        var error = (await Assert.ThrowsAsync<InvalidOperationException>(() => _Runner.RunChainAsync(run, run.User, 101, "t", Context([]), CancellationToken.None)))!;

        Assert.That(error.Message, Does.Contain("Stockage plein. ").And.EndWith(replaced ? "vm101, arrêtée par ce passage, n'a pas été redémarrée : autre machine" : "vm101 redémarrée."));
        await _Guests.Received(replaced ? 0 : 1).StartStoppedGuestAsync("dc1", 101, "vm101", Arg.Any<AppUser>(), Arg.Any<CancellationToken>());
    }

    /// <summary>No "Start" in the sequence: never started by wilco, but said off.</summary>
    [Test]
    public async Task RunChainAsync_WhenTheBackupFailsAndNoStartWasPlanned_ShouldOnlySayTheVmIsOff()
    {
        GivenAVmShutDownThenABackupThatFails();
        var run = Run(new ActionStepDto { Kind = ActionStepKind.Shutdown }, new ActionStepDto { Kind = ActionStepKind.Backup, Storage = "pbs" });

        var error = (await Assert.ThrowsAsync<InvalidOperationException>(() => _Runner.RunChainAsync(run, run.User, 101, "t", Context([]), CancellationToken.None)))!;

        Assert.That(error.Message, Does.EndWith("vm101, arrêtée par ce passage, reste éteinte."));
        await _Guests.DidNotReceiveWithAnyArgs().StartStoppedGuestAsync(default!, default, default!, default!, default);
    }

    private void GivenAVmShutDownThenABackupThatFails()
    {
        _Inventory.FindGuestAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns(new GuestContext(_Datacenter, Guest(101)));
        _Guests.PowerAsync("dc1", 101, PowerAction.Shutdown, Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(new OperationResult());
        _Guests.BackupAsync("dc1", 101, Arg.Any<BackupRequest>(), Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).ThrowsAsync(ApiException.InvalidState("Stockage plein."));
        _Guests.LiveStateAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns(new GuestLiveState(false, false));
    }

    private static GuestSummary Guest(int vmId) => new()
    {
        VmId = vmId, Name = $"vm{vmId}", Node = "pve1", Status = GuestStatuses.Running, DatacenterId = "dc1", DatacenterName = "DC 1"
    };

    private void GivenNodesAndGuests()
    {
        _Inventory.GetNodesAsync(_Datacenter, Arg.Any<CancellationToken>()).Returns([
            new NodeSummary { DatacenterId = "dc1", DatacenterName = "DC 1", Name = "pve1" }, new NodeSummary { DatacenterId = "dc1", DatacenterName = "DC 1", Name = "pve2" }]);
        _Inventory.GetGuestsAsync(_Datacenter, Arg.Any<CancellationToken>()).Returns([
            new GuestSummary { DatacenterId = "dc1", DatacenterName = "DC 1", VmId = 201, Node = "pve1" },
            new GuestSummary { DatacenterId = "dc1", DatacenterName = "DC 1", VmId = 202, Node = "pve2" },
            new GuestSummary { DatacenterId = "dc1", DatacenterName = "DC 1", VmId = 203, Node = "pve2" }]);
    }

    /// <summary>Internal job finished as soon as it is launched: the pass sees it at once (event raised before the response).</summary>
    private JobDto FinishedJob()
    {
        var job = new JobDto { Id = "inner", Title = "t", Tool = ToolIds.ActionPlanner, DatacenterId = "dc1", DatacenterName = "DC 1", RequestedBy = "u1@x", State = JobState.Ok };
        _Jobs.Finished += Raise.Event<Action<JobDto>>(job);
        return job;
    }
}
