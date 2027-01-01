using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ActionPlannerFormTests
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Paris");

    [Test]
    public void ModeDeSauvegardeGardePourBackupUncovered()
    {
        var uncovered = new ActionStepEdit { Kind = ActionStepKind.BackupUncovered, Storage = "pbs1", BackupMode = BackupMode.Stop }.ToDto();
        var backup = new ActionStepEdit { Kind = ActionStepKind.Backup, Storage = "pbs1", BackupMode = BackupMode.Suspend }.ToDto();
        var other = new ActionStepEdit { Kind = ActionStepKind.Snapshot, BackupMode = BackupMode.Stop }.ToDto();

        Assert.Multiple(() =>
        {
            Assert.That(uncovered.BackupMode, Is.EqualTo(BackupMode.Stop));
            Assert.That(backup.BackupMode, Is.EqualTo(BackupMode.Suspend));
            Assert.That(other.BackupMode, Is.Null);
        });
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ToRequest_WhenOnce_ShouldUseTheZoneOffsetAndIgnoreRepeatFields", ToRequest_WhenOnce_ShouldUseTheZoneOffsetAndIgnoreRepeatFields),
            ("From_WhenExistingSchedule_ShouldGiveTheSameRequestBack", From_WhenExistingSchedule_ShouldGiveTheSameRequestBack),
            ("From_WhenOnceIsOver_ShouldRunAtTheTimeGivenNext", From_WhenOnceIsOver_ShouldRunAtTheTimeGivenNext),
            ("ToRequest_WhenWeekly_ShouldOrderDaysFromMondayAndDropOtherParameters", ToRequest_WhenWeekly_ShouldOrderDaysFromMondayAndDropOtherParameters),
            ("Move_WhenAtTheEdge_ShouldKeepOrderAndReturnFalse", Move_WhenAtTheEdge_ShouldKeepOrderAndReturnFalse),
            ("ToDto_WhenSettingsComeFromTheActionWindows_ShouldKeepGovernorJobAndGroups", ToDto_WhenSettingsComeFromTheActionWindows_ShouldKeepGovernorJobAndGroups),
            ("CanAdd_WhenNoSnapshotBefore_ShouldRefuseDeleteSnapshot", CanAdd_WhenNoSnapshotBefore_ShouldRefuseDeleteSnapshot),
            ("""ParseVmIds_WhenTextFromTheInventory_ShouldKeepValidDistinctIds ("101,102", new[] { 101, 102 })""", () => ParseVmIds_WhenTextFromTheInventory_ShouldKeepValidDistinctIds("101,102", new[] { 101, 102 })),
            ("""ParseVmIds_WhenTextFromTheInventory_ShouldKeepValidDistinctIds (" 5 , 5 ,x,-3,0,7", new[] { 5, 7 })""", () => ParseVmIds_WhenTextFromTheInventory_ShouldKeepValidDistinctIds(" 5 , 5 ,x,-3,0,7", new[] { 5, 7 })),
            ("""ParseVmIds_WhenTextFromTheInventory_ShouldKeepValidDistinctIds ("", new int[0])""", () => ParseVmIds_WhenTextFromTheInventory_ShouldKeepValidDistinctIds("", Array.Empty<int>())),
            ("ParseVmIds_WhenTextFromTheInventory_ShouldKeepValidDistinctIds (null, new int[0])", () => ParseVmIds_WhenTextFromTheInventory_ShouldKeepValidDistinctIds(null, Array.Empty<int>())),
            ("ToDto_WhenBackupUncovered_ShouldKeepTheStorage", ToDto_WhenBackupUncovered_ShouldKeepTheStorage));

        void ToRequest_WhenOnce_ShouldUseTheZoneOffsetAndIgnoreRepeatFields()
        {
            var form = new ActionPlannerForm
            {
                Name = "  MAJ  ", DatacenterId = "dc1", Repeat = ActionRepeat.Once, Day = new DateOnly(2026, 7, 14), RunTime = new TimeOnly(22, 0),
                Time = new TimeOnly(3, 0), DayOfMonth = 5
            };
            form.VmIds.UnionWith([102, 101]);
            form.Days.Add(DayOfWeek.Monday);
            form.Steps.Add(new ActionStepEdit { Kind = ActionStepKind.Snapshot, SnapshotName = " avant ", IncludeRam = true });

            var request = form.ToRequest(Zone);

            Assert.That(request.Name, Is.EqualTo("MAJ"));
            Assert.That(request.VmIds, Is.EqualTo(new[] { 101, 102 }));
            Assert.That(request.When.RunAt, Is.EqualTo(new DateTimeOffset(2026, 7, 14, 22, 0, 0, TimeSpan.FromHours(2))));
            Assert.That(request.When.Time, Is.Null);
            Assert.That(request.When.Days, Is.Empty);
            Assert.That(request.When.DayOfMonth, Is.Null);
            Assert.That(request.Steps[0].SnapshotName, Is.EqualTo("avant"));
            Assert.That(request.Steps[0].IncludeRam, Is.True);
        }

        void From_WhenExistingSchedule_ShouldGiveTheSameRequestBack()
        {
            var at = new DateTimeOffset(2026, 11, 3, 21, 30, 0, TimeSpan.FromHours(1));
            var dto = new ActionScheduleDto
            {
                Id = 4, DatacenterId = "dc1", Name = "Patch", VmIds = [7, 9], Active = false,
                Steps = [new ActionStepDto { Kind = ActionStepKind.Migrate, TargetNode = "pve-2", Online = false }],
                When = new ActionScheduleWhen { Repeat = ActionRepeat.Once, RunAt = at }
            };

            var request = ActionPlannerForm.From(dto, Zone, at.AddDays(-1)).ToRequest(Zone);

            Assert.That(request.When.RunAt, Is.EqualTo(at));
            Assert.That(request.VmIds, Is.EqualTo(new[] { 7, 9 }));
            Assert.That(request.Steps[0].TargetNode, Is.EqualTo("pve-2"));
            Assert.That(request.Steps[0].Online, Is.False);
            Assert.That(request.Active, Is.False);
            Assert.That(ActionPlannerForm.From(dto with { StoppedByWilco = true }, Zone, at.AddDays(-1)).ToRequest(Zone).Active, Is.True, "arrêtée par wilco : l'enregistrer la reprend");
        }

        void From_WhenOnceIsOver_ShouldRunAtTheTimeGivenNext()
        {
            var at = new DateTimeOffset(2026, 11, 3, 21, 30, 0, TimeSpan.FromHours(1));
            var once = new ActionScheduleDto { DatacenterId = "dc1", Name = "Patch", VmIds = [7], Active = false, When = new ActionScheduleWhen { Repeat = ActionRepeat.Once, RunAt = at } };
            var daily = once with { When = new ActionScheduleWhen { Repeat = ActionRepeat.Daily, Time = new TimeOnly(3, 0) } };

            Assert.That(ActionPlannerForm.From(once with { LastOutcome = ActionRunOutcome.Started, LastRunAt = at }, Zone, at.AddDays(1)).Active, Is.True, "déjà partie");
            Assert.That(ActionPlannerForm.From(once, Zone, at.AddDays(1)).Active, Is.True, "importée, son heure est passée");
            Assert.That(ActionPlannerForm.From(once, Zone, at.AddHours(-1)).Active, Is.False, "en pause, son heure est à venir");
            Assert.That(ActionPlannerForm.From(daily, Zone, at.AddDays(1)).Active, Is.False, "répétée, en pause");
        }

        void ToRequest_WhenWeekly_ShouldOrderDaysFromMondayAndDropOtherParameters()
        {
            var form = new ActionPlannerForm { DatacenterId = "dc1", Repeat = ActionRepeat.Weekly, Time = new TimeOnly(3, 0) };
            form.Days.UnionWith([DayOfWeek.Sunday, DayOfWeek.Wednesday, DayOfWeek.Monday]);
            form.Steps.Add(new ActionStepEdit { Kind = ActionStepKind.Reboot, SnapshotName = "x", IncludeRam = true, TargetNode = "n1", Storage = "s" });

            var request = form.ToRequest(Zone);

            Assert.That(request.When.Days, Is.EqualTo(new[] { DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Sunday }));
            Assert.That(request.When.RunAt, Is.Null);
            Assert.That(request.Steps[0].SnapshotName, Is.Null);
            Assert.That(request.Steps[0].TargetNode, Is.Null);
            Assert.That(request.Steps[0].Storage, Is.Null);
        }

        void Move_WhenAtTheEdge_ShouldKeepOrderAndReturnFalse()
        {
            var form = new ActionPlannerForm();
            form.Steps.AddRange([new ActionStepEdit { Kind = ActionStepKind.Snapshot }, new ActionStepEdit { Kind = ActionStepKind.Start }]);

            Assert.That(form.Move(0, -1), Is.False);
            Assert.That(form.Move(1, 1), Is.False);
            Assert.That(form.Move(0, 1), Is.True);
            Assert.That(form.Steps.Select(s => s.Kind), Is.EqualTo(new[] { ActionStepKind.Start, ActionStepKind.Snapshot }));
        }

        void ToDto_WhenSettingsComeFromTheActionWindows_ShouldKeepGovernorJobAndGroups()
        {
            var group = new PbsGroupRef { Namespace = "", BackupType = "vm", BackupId = "100" };

            Assert.That(new ActionStepEdit { Kind = ActionStepKind.NodeGovernor, Governor = "performance" }.ToDto().Governor, Is.EqualTo("performance"));
            var job = new ActionStepEdit { Kind = ActionStepKind.BackupJobSwitch, BackupJob = "backup-1", JobEnabled = false }.ToDto();
            Assert.That((job.BackupJob, job.JobEnabled), Is.EqualTo(("backup-1", false)));
            var verify = new ActionStepEdit { Kind = ActionStepKind.PbsVerifyGroups, Storage = "store1", Groups = [group] }.ToDto();
            Assert.That((verify.Storage, verify.Groups), Is.EqualTo(("store1", new[] { group })));
        }

        void CanAdd_WhenNoSnapshotBefore_ShouldRefuseDeleteSnapshot()
        {
            var form = new ActionPlannerForm();

            Assert.That(form.CanAdd(ActionStepKind.DeleteSnapshot), Is.False);
            form.Steps.Add(new ActionStepEdit { Kind = ActionStepKind.Snapshot });
            Assert.That(form.CanAdd(ActionStepKind.DeleteSnapshot), Is.True);
            Assert.That(form.CanAdd(ActionStepKind.Reboot), Is.True);
        }

        void ParseVmIds_WhenTextFromTheInventory_ShouldKeepValidDistinctIds(string? text, int[] expected) =>
            Assert.That(ActionPlannerForm.ParseVmIds(text), Is.EqualTo(expected));

        void ToDto_WhenBackupUncovered_ShouldKeepTheStorage() =>
            Assert.That(new ActionStepEdit { Kind = ActionStepKind.BackupUncovered, Storage = "local" }.ToDto().Storage, Is.EqualTo("local"));
    }
}
