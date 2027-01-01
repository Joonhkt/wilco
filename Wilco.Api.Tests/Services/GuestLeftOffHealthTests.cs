using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>VM stopped by a job and still off after it: Health point outside a running job, on the same VM, and its "Start" action.</summary>
[TestFixture]
public sealed class GuestLeftOffHealthTests
{
    private static readonly DatacenterRecord _Dc = TestData.Datacenter();

    private static (IGuestStopStore Store, IInventoryService Inventory, IJobRunner Jobs) Setup(string name = "web-01", string status = GuestStatuses.Stopped, int minutes = 60)
    {
        var store = Substitute.For<IGuestStopStore>();
        store.PendingAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new GuestStopRecord(_Dc.Id, 101, "web-01", "pve1", "job1", DateTimeOffset.UtcNow.AddMinutes(-minutes)),
            new GuestStopRecord("autre-dc", 101, "ailleurs", "pve1", null, DateTimeOffset.UtcNow.AddMinutes(-minutes))
        ]);
        var inventory = Substitute.For<IInventoryService>();
        inventory.GetDatacenterAsync(_Dc.Id, Arg.Any<CancellationToken>()).Returns(_Dc);
        inventory.GetGuestsAsync(_Dc, Arg.Any<CancellationToken>()).Returns(
            [new GuestSummary { VmId = 101, Name = name, Node = "pve1", Status = status, Type = GuestType.Qemu, DatacenterId = _Dc.Id, DatacenterName = _Dc.Name }]);
        var jobs = Substitute.For<IJobRunner>();
        jobs.GetAsync("job1", Arg.Any<CancellationToken>()).Returns(Job(JobState.Cancelled));
        return (store, inventory, jobs);
    }

    private static JobDto Job(JobState state) => new()
    {
        Id = "job1", Tool = ToolIds.GuestRestore, Title = "t", DatacenterId = _Dc.Id, DatacenterName = _Dc.Name, RequestedBy = "ali@x", State = state, OperationNumber = "11321.26C-42"
    };

    private static IGuestOperationsService Guests(params TaskDto[] tasks)
    {
        var guests = Substitute.For<IGuestOperationsService>();
        guests.GetGuestTasksAsync(_Dc.Id, 101, Arg.Any<CancellationToken>()).Returns((IReadOnlyList<TaskDto>)tasks);
        return guests;
    }

    private static async Task<List<(string? Subject, string Title, string? Detail)>> CheckAsync(IGuestStopStore store, IInventoryService inventory, IJobRunner jobs,
        IGuestOperationsService? guests = null)
    {
        var found = new List<(string?, string, string?)>();
        guests ??= Guests();
        var services = Substitute.For<IServiceProvider>();
        services.GetService(typeof(IGuestOperationsService)).Returns(guests);
        await new GuestLeftOffHealthContribution(store, inventory, jobs, TimeProvider.System, services, NullLogger<GuestLeftOffHealthContribution>.Instance).CheckDatacenterAsync(_Dc,
            (alert, _, _, title, detail, _, _, _) => found.Add((alert.Subject, title(), detail?.Invoke())), CancellationToken.None);
        return found;
    }

    [Test]
    public async Task CheckDatacenterAsync_WhenTheJobEndedWithTheVmOff_ShouldNameItAndItsOperation()
    {
        var (store, inventory, jobs) = Setup();

        var found = await CheckAsync(store, inventory, jobs);

        Assert.That(found, Has.Count.EqualTo(1));
        Assert.That(found[0].Subject, Is.EqualTo("101"));
        Assert.That(found[0].Title, Does.StartWith("web-01").And.Contain("pas redémarrée"));
        Assert.That(found[0].Detail, Does.Contain("Restauration n° 26C-42"));
    }

    /// <summary>Lock removed: only the tasks still say that its rollback stopped halfway.</summary>
    [Test]
    public async Task LeftOff_WhenItsRollbackDidNotFinish_ShouldWarnInHealthAndBeforeStart()
    {
        var (store, inventory, jobs) = Setup();
        var guests = Guests(new TaskDto
        {
            Upid = "u", DatacenterId = _Dc.Id, DatacenterName = _Dc.Name, Node = "pve1", Type = "qmrollback", TargetId = "101", State = TaskState.Error,
            StartedAt = DateTimeOffset.UtcNow.AddMinutes(-61), EndedAt = DateTimeOffset.UtcNow.AddMinutes(-60)
        });
        var context = new HealthFixContext(AppUser.System, _Dc.Id, new HealthFindingDto { Category = "VM", Title = "t", Check = HealthCheckIds.GuestLeftOff, Subject = "101" });

        var found = await CheckAsync(store, inventory, jobs, guests);
        var shown = await new GuestLeftOffFix(store, inventory, jobs, guests, TimeProvider.System).DiagnoseAsync(context, CancellationToken.None);

        Assert.That(found.Single().Detail, Does.EndWith(Messages.Guest_RollbackHalfway));
        Assert.That(shown.LeftOff!.RollbackHalfway, Is.True);
    }

    [Test]
    public async Task CheckDatacenterAsync_WhenTheJobIsStillRunning_ShouldSayNothing()
    {
        var (store, inventory, jobs) = Setup();
        jobs.Get("job1").Returns(Job(JobState.Running));

        Assert.That(await CheckAsync(store, inventory, jobs), Is.Empty);
        await store.DidNotReceiveWithAnyArgs().CloseAsync("", 0, default);
    }

    [TestCase("web-01", GuestStatuses.Running, 60, true)]
    [TestCase("autre", GuestStatuses.Stopped, 60, true)]
    [TestCase("web-01", GuestStatuses.Running, 1, false)]
    public async Task CheckDatacenterAsync_WhenTheVmRunsAgainOrTheNumberWasReused_ShouldForgetTheNoteOnceItIsNoLongerFresh(string name, string status, int minutes, bool forgotten)
    {
        var (store, inventory, jobs) = Setup(name, status, minutes);

        Assert.That(await CheckAsync(store, inventory, jobs), Is.Empty);
        await store.Received(forgotten ? 1 : 0).CloseAsync(_Dc.Id, 101, Arg.Any<CancellationToken>());
        await store.DidNotReceive().CloseAsync("autre-dc", Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task ApplyAsync_WhenTheVmIsStillOff_ShouldStartItAndRefuseOnceItRuns()
    {
        var guests = Guests();
        guests.PowerAsync(_Dc.Id, 101, PowerAction.Start, Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(new OperationResult { Upid = "UPID:start" });
        var context = new HealthFixContext(AppUser.System, _Dc.Id, new HealthFindingDto { Category = "VM", Title = "t", Check = HealthCheckIds.GuestLeftOff, Subject = "101" });
        var (store, inventory, jobs) = Setup();
        var fix = new GuestLeftOffFix(store, inventory, jobs, guests, TimeProvider.System);
        var (runningStore, running, _) = Setup(status: GuestStatuses.Running);
        var late = new GuestLeftOffFix(runningStore, running, jobs, guests, TimeProvider.System);

        var shown = await fix.DiagnoseAsync(context, CancellationToken.None);
        var result = await fix.ApplyAsync(context, CancellationToken.None);
        var blocked = await late.DiagnoseAsync(context, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(shown.Gesture, Is.EqualTo("Démarrer"));
            Assert.That(shown.LeftOff, Is.EqualTo(new HealthFixLeftOffDto("web-01", shown.LeftOff!.Since, "Restauration n° 26C-42")));
            Assert.That(result.Upid, Is.EqualTo("UPID:start"));
            Assert.That(blocked.Blocker, Is.Not.Null);
        });
        await Assert.ThatAsync(() => late.ApplyAsync(context, CancellationToken.None), Throws.InstanceOf<ApiException>());
        await guests.Received(1).PowerAsync(_Dc.Id, 101, PowerAction.Start, Arg.Any<AppUser>(), Arg.Any<CancellationToken>());
    }
}
