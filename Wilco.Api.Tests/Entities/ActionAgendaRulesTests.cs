using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Calendar of the action planner: dragging a schedule, block durations, overlaps.</summary>
[TestFixture]
public sealed class ActionAgendaRulesTests
{
    private static readonly TimeZoneInfo _Zone = TimeZoneInfo.Utc;

    // Mardi 03/11/2026 22:00 UTC.
    private static readonly DateTimeOffset _At = new(2026, 11, 3, 22, 0, 0, TimeSpan.Zero);

    private static ActionAgendaBlock Block(string key, DateTimeOffset start, int minutes, PlanTargetKind kind, int[]? vms = null, string[]? nodes = null, string dc = "dc1") =>
        new(key, dc, start, minutes, ActionAgendaRules.Targets(kind, vms ?? [], nodes ?? [], null));

    private static ActionAgendaBackup Backup(string schedule, int minutes, BackupSelection selection = BackupSelection.VmIds, int[]? vms = null, string? node = null) =>
        new("dc1", new BackupJobDto { Id = "b", Schedule = schedule, Selection = selection, Enabled = true, Node = node, VmIds = vms ?? [] }, minutes);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Move_WhenOnce_ShouldShiftOnlyThatRun", Move_WhenOnce_ShouldShiftOnlyThatRun),
            ("Move_WhenWeeklyCrossesMidnight_ShouldShiftTheTimeAndEveryDay", Move_WhenWeeklyCrossesMidnight_ShouldShiftTheTimeAndEveryDay),
            ("Move_WhenMonthlyOrDaily_ShouldKeepTheDayInsideTheRow", Move_WhenMonthlyOrDaily_ShouldKeepTheDayInsideTheRow),
            ("Estimate_WhenRunsKnownOrNot_ShouldGiveMeanAndLongest", Estimate_WhenRunsKnownOrNot_ShouldGiveMeanAndLongest),
            ("Overlaps_WhenSameVmOrNodeAtTheSameTime_ShouldMarkBothAndCountOnePair", Overlaps_WhenSameVmOrNodeAtTheSameTime_ShouldMarkBothAndCountOnePair),
            ("Overlaps_WhenBackupOfTheSameVmsRuns_ShouldMarkTheAction", Overlaps_WhenBackupOfTheSameVmsRuns_ShouldMarkTheAction));
    }

    private static void Move_WhenOnce_ShouldShiftOnlyThatRun()
    {
        var moved = ActionAgendaRules.Move(new ActionScheduleWhen { Repeat = ActionRepeat.Once, RunAt = _At }, 22 * 60, (23 * 60) + 30, _Zone);
        Assert.That(moved?.RunAt, Is.EqualTo(_At.AddMinutes(90)));
        Assert.That(ActionAgendaRules.Move(new ActionScheduleWhen { Repeat = ActionRepeat.Once, RunAt = _At }, 600, 600, _Zone), Is.Null);
    }

    private static void Move_WhenWeeklyCrossesMidnight_ShouldShiftTheTimeAndEveryDay()
    {
        var when = new ActionScheduleWhen { Repeat = ActionRepeat.Weekly, Time = new TimeOnly(23, 0), Days = [DayOfWeek.Saturday, DayOfWeek.Monday] };
        var later = ActionAgendaRules.Move(when, 23 * 60, (25 * 60) + 15, _Zone)!;
        Assert.Multiple(() =>
        {
            Assert.That(later.Time, Is.EqualTo(new TimeOnly(1, 15)));
            Assert.That(later.Days, Is.EqualTo(new[] { DayOfWeek.Sunday, DayOfWeek.Tuesday }));
            Assert.That(ActionAgendaRules.Move(when, 23 * 60, 21 * 60, _Zone)!.Days, Is.EqualTo(when.Days));
        });
    }

    private static void Move_WhenMonthlyOrDaily_ShouldKeepTheDayInsideTheRow()
    {
        var monthly = ActionAgendaRules.Move(new ActionScheduleWhen { Repeat = ActionRepeat.Monthly, Time = new TimeOnly(2, 0), DayOfMonth = 31 }, 120, 60, _Zone)!;
        var daily = ActionAgendaRules.Move(new ActionScheduleWhen { Repeat = ActionRepeat.Daily, Time = new TimeOnly(2, 0) }, 120, 135, _Zone)!;
        Assert.Multiple(() =>
        {
            Assert.That((monthly.Time, monthly.DayOfMonth), Is.EqualTo((new TimeOnly(1, 0), (int?)31)));
            Assert.That(daily.Time, Is.EqualTo(new TimeOnly(2, 15)));
        });
    }

    private static void Estimate_WhenRunsKnownOrNot_ShouldGiveMeanAndLongest()
    {
        Assert.That(ActionAgendaRules.Estimate([10, 20, 45]), Is.EqualTo(((int?)25, (int?)45)));
        Assert.That(ActionAgendaRules.Estimate([]), Is.EqualTo(((int?)null, (int?)null)));
    }

    private static void Overlaps_WhenSameVmOrNodeAtTheSameTime_ShouldMarkBothAndCountOnePair()
    {
        IReadOnlyList<ActionAgendaBlock> blocks =
        [
            Block("Planner/1", _At, 60, PlanTargetKind.Vm, vms: [101, 102]),
            Block("Planner/2", _At.AddMinutes(30), 30, PlanTargetKind.Vm, vms: [102]),
            Block("Planner/3", _At.AddMinutes(30), 30, PlanTargetKind.Vm, vms: [103]),
            Block("Planner/4", _At.AddMinutes(30), 30, PlanTargetKind.Vm, vms: [101], dc: "dc2"),
            Block("Planner/5", _At.AddHours(5), 30, PlanTargetKind.Node, nodes: ["pve1"]),
            Block("Planner/6", _At.AddHours(5), 30, PlanTargetKind.Cluster)
        ];
        var overlaps = ActionAgendaRules.Overlaps(blocks, [], _Zone);
        Assert.Multiple(() =>
        {
            Assert.That(overlaps.Blocks, Is.EquivalentTo(new[] { 0, 1, 4, 5 }));
            Assert.That((overlaps.TargetPairs, overlaps.BackupPairs), Is.EqualTo((2, 0)));
        });
    }

    private static void Overlaps_WhenBackupOfTheSameVmsRuns_ShouldMarkTheAction()
    {
        IReadOnlyList<ActionAgendaBlock> blocks =
        [
            Block("Planner/1", _At, 30, PlanTargetKind.Vm, vms: [101]),
            Block("Planner/2", _At, 30, PlanTargetKind.Vm, vms: [200]),
            Block("Planner/3", _At.AddHours(3), 30, PlanTargetKind.Node, nodes: ["pve1"])
        ];
        // Backup of 101 at 21:30 for 45 min (ends 22:15); backup of node pve1 at 01:00.
        var overlaps = ActionAgendaRules.Overlaps(blocks, [Backup("21:30", 45, vms: [101]), Backup("01:00", 20, BackupSelection.All, node: "pve1")], _Zone);
        Assert.Multiple(() =>
        {
            Assert.That(overlaps.Blocks, Is.EquivalentTo(new[] { 0, 2 }));
            Assert.That(overlaps.BackupPairs, Is.EqualTo(2));
        });
    }
}
