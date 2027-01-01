using Entities.Models;
using Entities.Services;
using Entities.Validation;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Entities;

/// <summary>A task stopped before its end did not do its work; a clean shutdown lost from sight is not a failed one.</summary>
[TestFixture]
public sealed class TaskExitRulesTests
{
    [TestCase(TaskState.Ok, "OK", true)]
    [TestCase(TaskState.Warning, "WARNINGS: 1", true)]
    [TestCase(TaskState.Warning, "interrupted by signal", false)]
    [TestCase(TaskState.Error, "command failed", false)]
    [TestCase(TaskState.Running, null, false)]
    public void Succeeded_ShouldRefuseATaskStoppedBeforeItsEnd(TaskState state, string? exit, bool expected) =>
        Assert.That(TaskExitRules.Succeeded(state, exit), Is.EqualTo(expected));

    [TestCase(TaskState.Ok, "OK", false, true)]
    [TestCase(TaskState.Error, "node silent", true, true, TestName = "perdue de vue : la VM garde son délai")]
    [TestCase(TaskState.Error, "interrupted by signal", false, true)]
    [TestCase(TaskState.Error, "VM quit/powerdown failed - got timeout", false, false)]
    public void ShutdownMayFollow_ShouldOnlyGiveUpOnAShutdownProxmoxSaysFailed(TaskState state, string exit, bool lost, bool expected) =>
        Assert.That(TaskExitRules.ShutdownMayFollow(new TaskDto { Upid = "u", DatacenterId = "d", DatacenterName = "D", Node = "n", State = state, ExitStatus = exit, Lost = lost }), Is.EqualTo(expected));

    [TestCase("ceph", null, null, false)]
    [TestCase("local", null, null, false, TestName = "stockage du même nom : la HA fait pareil")]
    [TestCase("local", null, "ceph", true)]
    [TestCase("local", null, "local", false)]
    [TestCase("local", "local", null, true, TestName = "absent du nœud d'arrivée")]
    public void HaIgnoresChoice_ShouldTellWhenTheHaManagerWouldNotDoWhatWasAsked(string source, string? missing, string? chosen, bool expected) =>
        Assert.That(MigrationStorageRules.HaIgnoresChoice([source], missing is null ? [] : [missing], chosen, null), Is.EqualTo(expected));

    [TestCase("monday 02:00", "mon 02:00")]
    [TestCase("Monday..Friday 21:30", "mon..fri 21:30")]
    [TestCase("tuesday,thursday,saturday 01:00", "tue,thu,sat 01:00")]
    [TestCase("semi-annually", "semiannually")]
    public void Schedule_WhenWrittenInLongWords_ShouldBeAcceptedAndFallAtTheSameTime(string written, string same)
    {
        var now = new DateTimeOffset(2026, 12, 25, 8, 0, 0, TimeSpan.Zero);
        Assert.Multiple(() =>
        {
            Assert.That(ProxmoxValidator.BackupSchedule(written), Is.Null);
            Assert.That(ProxmoxCalendar.Next(written, now, TimeZoneInfo.Utc, 400), Is.Not.Null.And.EqualTo(ProxmoxCalendar.Next(same, now, TimeZoneInfo.Utc, 400)));
        });
    }
}
