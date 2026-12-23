using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Content of a PBS datastore (panel): inconsistent owner, search, sort, age, checked boxes, restore test badge.</summary>
[TestFixture]
public sealed class PbsContentPanelRulesTests
{
    private static PbsGroupDto Group(string type, string id, string ns = "", string? owner = null, int count = 1, long? size = null, DateTimeOffset? last = null,
        string? vm = null, bool ownerAlert = false) => new()
    {
        BackupType = type, BackupId = id, Namespace = ns, Owner = owner, Count = count, LastSize = size, LastBackup = last,
        Match = new PbsGuestMatchDto { Name = vm, DatacenterName = vm is null ? null : "Labo" },
        OwnerAlert = ownerAlert ? new PbsOwnerAlertDto { Owner = owner ?? "", ExpectedOwner = "bkp@pbs", ChangeOwnerCommand = "x" } : null
    };

    private static string[] Ids(IEnumerable<PbsGroupDto> groups) => [.. groups.Select(g => $"{g.BackupType}/{g.BackupId}")];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("OwnerValues_WhenOwnerAndAlert_ShouldListOwnerThenMismatch", OwnerValues_WhenOwnerAndAlert_ShouldListOwnerThenMismatch),
            ("OnlyOwnerMismatch_WhenOnlyThatValue_ShouldBeTrue", OnlyOwnerMismatch_WhenOnlyThatValue_ShouldBeTrue),
            ("MatchesSearch_WhenEmptyOrPartOfAField_ShouldIgnoreCase", MatchesSearch_WhenEmptyOrPartOfAField_ShouldIgnoreCase),
            ("DescendingFirst_WhenCountOrSize_ShouldBeTrue", DescendingFirst_WhenCountOrSize_ShouldBeTrue),
            ("Sorted_WhenEachColumn_ShouldOrderThenTieBreakByTypeAndNumericId", Sorted_WhenEachColumn_ShouldOrderThenTieBreakByTypeAndNumericId),
            ("Sorted_WhenDescending_ShouldReverseTheColumnOrder", Sorted_WhenDescending_ShouldReverseTheColumnOrder),
            ("Age_WhenUnderAnHourUnder48HoursOrMore_ShouldSwitchUnit", Age_WhenUnderAnHourUnder48HoursOrMore_ShouldSwitchUnit),
            ("AllSelected_WhenEveryRowChecked_ShouldBeTrue", AllSelected_WhenEveryRowChecked_ShouldBeTrue),
            ("Columns_WhenCanOperate_ShouldAddTheMenuColumn", Columns_WhenCanOperate_ShouldAddTheMenuColumn),
            ("SnapshotMenuKey_ShouldUseTheUnixTime", SnapshotMenuKey_ShouldUseTheUnixTime),
            ("JobOrigin_WhenSpecialCharacters_ShouldEscapeThem", JobOrigin_WhenSpecialCharacters_ShouldEscapeThem),
            ("WithoutGroups_WhenSomeDeleted_ShouldKeepTheOthers", WithoutGroups_WhenSomeDeleted_ShouldKeepTheOthers),
            ("TestBadge_WhenEachStatus_ShouldGiveClassIconAndText", TestBadge_WhenEachStatus_ShouldGiveClassIconAndText));
    }

    private static void OwnerValues_WhenOwnerAndAlert_ShouldListOwnerThenMismatch()
    {
        Assert.Multiple(() =>
        {
            Assert.That(PbsContentPanelRules.OwnerValues(Group("vm", "1", owner: "a@pbs", ownerAlert: true)), Is.EqualTo(new[] { "a@pbs", "*incoherent*" }));
            Assert.That(PbsContentPanelRules.OwnerValues(Group("vm", "1", owner: "a@pbs")), Is.EqualTo(new[] { "a@pbs" }));
            Assert.That(PbsContentPanelRules.OwnerValues(Group("vm", "1")), Is.Empty);
        });
    }

    private static void OnlyOwnerMismatch_WhenOnlyThatValue_ShouldBeTrue()
    {
        Assert.Multiple(() =>
        {
            Assert.That(PbsContentPanelRules.OnlyOwnerMismatch(new HashSet<string> { PbsContentPanelRules.OwnerMismatch }), Is.True);
            Assert.That(PbsContentPanelRules.OnlyOwnerMismatch(new HashSet<string> { PbsContentPanelRules.OwnerMismatch, "a@pbs" }), Is.False);
            Assert.That(PbsContentPanelRules.OnlyOwnerMismatch(new HashSet<string>()), Is.False);
        });
    }

    private static void MatchesSearch_WhenEmptyOrPartOfAField_ShouldIgnoreCase()
    {
        var group = Group("vm", "101", "cobalt", "bkp@pbs", vm: "Web01");
        Assert.Multiple(() =>
        {
            Assert.That(PbsContentPanelRules.MatchesSearch(group, ""), Is.True);
            Assert.That(PbsContentPanelRules.MatchesSearch(group, "vm/101"), Is.True);
            Assert.That(PbsContentPanelRules.MatchesSearch(group, "WEB"), Is.True);
            Assert.That(PbsContentPanelRules.MatchesSearch(group, "cobalt"), Is.True);
            Assert.That(PbsContentPanelRules.MatchesSearch(group, "labo"), Is.True);
            Assert.That(PbsContentPanelRules.MatchesSearch(group, "inconnu"), Is.False);
        });
    }

    private static void DescendingFirst_WhenCountOrSize_ShouldBeTrue()
    {
        Assert.Multiple(() =>
        {
            Assert.That(PbsContentPanelRules.DescendingFirst(PbsGroupSort.Count), Is.True);
            Assert.That(PbsContentPanelRules.DescendingFirst(PbsGroupSort.Size), Is.True);
            Assert.That(PbsContentPanelRules.DescendingFirst(PbsGroupSort.Last), Is.False);
            Assert.That(PbsContentPanelRules.DescendingFirst(PbsGroupSort.Group), Is.False);
        });
    }

    private static void Sorted_WhenEachColumn_ShouldOrderThenTieBreakByTypeAndNumericId()
    {
        var t = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
        PbsGroupDto[] groups =
        [
            Group("vm", "100", "b", "z", 5, 300, t, "Zeta"), Group("ct", "100", "a", "y", 2, 100, t.AddDays(1), "Alpha"),
            Group("vm", "20", "a", null, 9, null, null), Group("vm", "3", "a", "x", 1, 200, t.AddDays(-1), null)
        ];
        Assert.Multiple(() =>
        {
            Assert.That(Ids(PbsContentPanelRules.Sorted(groups, PbsGroupSort.Group, false)), Is.EqualTo(new[] { "ct/100", "vm/3", "vm/20", "vm/100" }));
            Assert.That(Ids(PbsContentPanelRules.Sorted(groups, PbsGroupSort.Vm, false)), Is.EqualTo(new[] { "ct/100", "vm/100", "vm/3", "vm/20" }));
            Assert.That(Ids(PbsContentPanelRules.Sorted(groups, PbsGroupSort.Last, false)), Is.EqualTo(new[] { "vm/20", "vm/3", "vm/100", "ct/100" }));
            Assert.That(Ids(PbsContentPanelRules.Sorted(groups, PbsGroupSort.Count, false)), Is.EqualTo(new[] { "vm/3", "ct/100", "vm/100", "vm/20" }));
            Assert.That(Ids(PbsContentPanelRules.Sorted(groups, PbsGroupSort.Size, false)), Is.EqualTo(new[] { "vm/20", "ct/100", "vm/3", "vm/100" }));
            Assert.That(Ids(PbsContentPanelRules.Sorted(groups, PbsGroupSort.Owner, false)), Is.EqualTo(new[] { "vm/20", "vm/3", "ct/100", "vm/100" }));
        });
    }

    private static void Sorted_WhenDescending_ShouldReverseTheColumnOrder()
    {
        PbsGroupDto[] groups = [Group("vm", "1", count: 2), Group("vm", "2", count: 7), Group("vm", "3", count: 4)];
        Assert.That(Ids(PbsContentPanelRules.Sorted(groups, PbsGroupSort.Count, true)), Is.EqualTo(new[] { "vm/2", "vm/3", "vm/1" }));
    }

    private static void Age_WhenUnderAnHourUnder48HoursOrMore_ShouldSwitchUnit()
    {
        Assert.Multiple(() =>
        {
            Assert.That(PbsContentPanelRules.Age(TimeSpan.FromMinutes(30)), Is.EqualTo("il y a moins d'1 h"));
            Assert.That(PbsContentPanelRules.Age(TimeSpan.FromHours(47.9)), Is.EqualTo("il y a 47 h"));
            Assert.That(PbsContentPanelRules.Age(TimeSpan.FromHours(48)), Is.EqualTo("il y a 2 j"));
            Assert.That(PbsContentPanelRules.Age(TimeSpan.FromDays(10.5)), Is.EqualTo("il y a 10 j"));
        });
    }

    private static void AllSelected_WhenEveryRowChecked_ShouldBeTrue()
    {
        PbsGroupDto[] rows = [Group("vm", "1", "a"), Group("vm", "2", "a")];
        Assert.Multiple(() =>
        {
            Assert.That(PbsContentPanelRules.AllSelected(rows, new HashSet<string> { "a|vm/1", "a|vm/2", "a|vm/3" }), Is.True);
            Assert.That(PbsContentPanelRules.AllSelected(rows, new HashSet<string> { "a|vm/1" }), Is.False);
        });
    }

    private static void Columns_WhenCanOperate_ShouldAddTheMenuColumn() =>
        Assert.That((PbsContentPanelRules.Columns(true), PbsContentPanelRules.Columns(false)), Is.EqualTo((9, 8)));

    private static void SnapshotMenuKey_ShouldUseTheUnixTime() =>
        Assert.That(PbsContentPanelRules.SnapshotMenuKey(new PbsSnapshotDto
        {
            BackupType = "vm", BackupId = "1", Time = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000)
        }), Is.EqualTo("snapshot|1700000000"));

    private static void JobOrigin_WhenSpecialCharacters_ShouldEscapeThem() =>
        Assert.That(PbsContentPanelRules.JobOrigin("pbs 1", "a/b"), Is.EqualTo("/pbs/pbs%201?store=a%2Fb"));

    private static void WithoutGroups_WhenSomeDeleted_ShouldKeepTheOthers()
    {
        PbsGroupDto[] groups = [Group("vm", "1", "a"), Group("vm", "1", "b"), Group("ct", "2", "a")];
        Assert.That(Ids(PbsContentPanelRules.WithoutGroups(groups, [groups[0]])), Is.EqualTo(new[] { "vm/1", "ct/2" }));
    }

    private static void TestBadge_WhenEachStatus_ShouldGiveClassIconAndText()
    {
        Assert.Multiple(() =>
        {
            Assert.That(PbsContentPanelRules.TestBadgeClass(PbsRestoreTestStatus.Ok), Is.EqualTo("badge-success"));
            Assert.That(PbsContentPanelRules.TestBadgeClass(PbsRestoreTestStatus.Failed), Is.EqualTo("badge-danger"));
            Assert.That(PbsContentPanelRules.TestBadgeClass(PbsRestoreTestStatus.Running), Is.EqualTo("badge-secondary"));
            Assert.That(PbsContentPanelRules.TestBadgeIcon(PbsRestoreTestStatus.Ok), Is.EqualTo("bi-check-circle"));
            Assert.That(PbsContentPanelRules.TestBadgeIcon(PbsRestoreTestStatus.Failed), Is.EqualTo("bi-x-circle"));
            Assert.That(PbsContentPanelRules.TestBadgeIcon(PbsRestoreTestStatus.Running), Is.EqualTo("bi-hourglass-split"));
            Assert.That(PbsContentPanelRules.TestBadgeText(PbsRestoreTestStatus.Ok), Is.EqualTo("Restauration testée"));
            Assert.That(PbsContentPanelRules.TestBadgeText(PbsRestoreTestStatus.Failed), Is.EqualTo("Test en échec"));
            Assert.That(PbsContentPanelRules.TestBadgeText(PbsRestoreTestStatus.Running), Is.EqualTo("Test en cours"));
        });
    }
}
