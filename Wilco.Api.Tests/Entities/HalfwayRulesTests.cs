using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>What is left halfway (copy of a move, restore cut), and what a page may still conclude: only the gestures that can succeed, the right author.</summary>
[TestFixture]
public sealed class HalfwayRulesTests
{
    private static readonly DateTimeOffset _At = new(2026, 12, 31, 7, 39, 4, TimeSpan.Zero);

    private static GuestDetailDto Guest(string status, string? qmp = null, string? lockName = null, params GuestDisk[] disks) => new()
    {
        Datacenter = new DatacenterRef("dc1", "Paris", DatacenterProtection.Production), QmpStatus = qmp, Disks = disks,
        Summary = new GuestSummary { DatacenterId = "dc1", DatacenterName = "Paris", VmId = 101, Name = "vm-a", Status = status, Node = "pve-1", Type = GuestType.Qemu, Lock = lockName }
    };

    private static TaskDto Task(string type, int start, int? end, string? by = null, string node = "pve-1", string user = "wilco@pve", TaskState state = TaskState.Ok, string id = "101") => new()
    {
        Upid = $"{type}-{start}-{node}-{id}", DatacenterId = "dc1", DatacenterName = "Paris", Node = node, Type = type, TargetId = id, State = state, ProxmoxUser = user, RequestedBy = by,
        RequestedById = by, StartedAt = _At.AddSeconds(start), EndedAt = end is { } e ? _At.AddSeconds(e) : null
    };

    [Test]
    public void HalfCopy_ShouldOnlyBeStopped()
    {
        Assert.That(GuestPowerRules.Allowed(GuestType.Qemu, GuestStatuses.Running, GuestStatuses.InMigrate), Is.EqualTo(new[] { PowerAction.Stop }));
        Assert.That(GuestLockRules.BlockedReason(Guest("running", GuestStatuses.InMigrate)), Is.EqualTo(Messages.Ui_Guest_HalfCopyTooltip));
        Assert.That(GuestLockRules.BlockedReason(Guest("running", "running")), Is.Null);
    }

    [Test]
    public void RestoreCut_ShouldOnlyHoldAVmLeftUnusable()
    {
        var disk = new GuestDisk { Key = "scsi0" };
        var failed = Task("qmrestore", 0, 60, state: TaskState.Error);
        Assert.Multiple(() =>
        {
            Assert.That(GuestGoneRestoreRules.LeftUnusable(Guest("stopped"), [failed]), Is.True, "no disk left");
            Assert.That(GuestGoneRestoreRules.LeftUnusable(Guest("stopped", lockName: "create", disks: disk), [failed]), Is.True, "still being created");
            Assert.That(GuestGoneRestoreRules.LeftUnusable(Guest("stopped", disks: disk), [failed]), Is.False, "refused before the disks were touched");
            Assert.That(GuestGoneRestoreRules.LeftUnusable(Guest("stopped"), [failed, Task("qmrestore", 90, 120)]), Is.False, "restored since");
            Assert.That(GuestGoneRestoreRules.LeftUnusable(Guest("stopped"), [Task("qmrestore", 0, null, state: TaskState.Running)]), Is.False, "still running");
            Assert.That(GuestGoneRestoreRules.LeftUnusable(Guest("running"), [failed]), Is.False);
        });
    }

    [Test]
    public void RollbackHalfway_ShouldLastUntilTheDisksAreReplacedOrUsed()
    {
        var failed = Task("qmrollback", 0, 60, state: TaskState.Error);
        Assert.Multiple(() =>
        {
            Assert.That(GuestTaskHistory.RollbackHalfway([failed]), Is.True);
            Assert.That(GuestTaskHistory.RollbackHalfway([failed, Task("qmstart", 90, 91, state: TaskState.Error)]), Is.True, "a refused start used nothing");
            Assert.That(GuestTaskHistory.RollbackHalfway([Task("qmrollback", 90, 120), failed]), Is.False, "rolled back again");
            Assert.That(GuestTaskHistory.RollbackHalfway([failed, Task("qmrestore", 90, 120)]), Is.False, "restored since");
            Assert.That(GuestTaskHistory.RollbackHalfway([failed, Task("qmstart", 90, 91)]), Is.False, "started since");
            Assert.That(GuestTaskHistory.RollbackHalfway([failed, Task("qmshutdown", 90, 91)]), Is.False, "it was still running");
            Assert.That(GuestTaskHistory.RollbackHalfway([Task("vzrollback", 0, null, state: TaskState.Running)]), Is.False, "still running");
            Assert.That(GuestTaskHistory.RollbackHalfway([]), Is.False);
        });
    }

    [Test]
    public void MigrationTarget_WhenThePlanIsReadAgain_ShouldKeepTheChoiceOrSayItIsLost()
    {
        MigrationCandidate Node(string name, bool allowed = true, bool recommended = false) => new() { Node = name, Online = true, Allowed = allowed, Fits = true, Recommended = recommended };
        Assert.Multiple(() =>
        {
            Assert.That(MigrationReserveRules.TargetOf([Node("a"), Node("b", recommended: true)], null), Is.EqualTo(("b", false)), "opening: the recommended one");
            Assert.That(MigrationReserveRules.TargetOf([Node("a"), Node("b", recommended: true)], "a"), Is.EqualTo(("a", false)), "read again: the choice stays");
            Assert.That(MigrationReserveRules.TargetOf([Node("a", allowed: false), Node("b", recommended: true)], "a"), Is.EqualTo(("b", true)), "no longer possible: said");
        });
    }

    [Test]
    public void RebootStart_ShouldBelongToThePersonOnlyWithinTheSecondOfTheReboot()
    {
        var reboot = Task("qmreboot", 0, 7, by: "alice@x");
        string? By(TaskDto start) => TaskDisplay.WithRebootStarts([start, reboot])[0].RequestedBy;
        Assert.Multiple(() =>
        {
            Assert.That(By(Task("qmstart", 7, 9, user: "root@pam")), Is.EqualTo("alice@x"));
            Assert.That(By(Task("qmstart", 9, 11, user: "root@pam")), Is.Null, "started later by someone");
            Assert.That(By(Task("qmstart", 6, 8, user: "root@pam")), Is.Null, "before the end of the reboot");
            Assert.That(By(Task("qmstart", 7, 9, user: "bob@pve")), Is.Null, "a named account");
            Assert.That(By(Task("qmstart", 7, 9, user: "root@pam", node: "pve-2")), Is.Null, "another node");
            Assert.That(By(Task("qmstart", 7, 9, user: "root@pam", id: "102")), Is.Null, "another VM");
        });
    }

    [Test]
    public void Launched_ShouldOnlyWriteALabelThatTheAuditSaysInFull()
    {
        AuditEntryDto Entry(string action) => new() { UserEmail = "alice@x", UserId = "alice", Action = action, EntityName = "vm-a" };
        var (power, other) = (TaskDisplay.Launched(Task("qmreboot", 0, 7), Entry(AuditActions.FromPower(PowerAction.Reboot))), TaskDisplay.Launched(Task("vzdump", 0, 7), Entry("autre.action")));
        Assert.Multiple(() =>
        {
            Assert.That((power.RequestedBy, power.Description), Is.EqualTo(("alice@x", "Redémarrer vm-a")));
            Assert.That((other.RequestedBy, other.Description), Is.EqualTo(("alice@x", (string?)null)));
        });
    }
}
