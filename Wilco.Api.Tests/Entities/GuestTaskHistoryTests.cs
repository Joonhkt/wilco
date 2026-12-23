using Entities.Models;
using Entities.Services;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Entities;

/// <summary>Tasks of a VM: those of an earlier VM with the same VMID (deleted) are not shown on the new one.</summary>
[TestFixture]
public sealed class GuestTaskHistoryTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 18, 10, 0, 0, TimeSpan.Zero);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("NameCurrentGuests_WhenTheVmIdWasReused_ShouldNameOnlyTheNewVmTasks", NameCurrentGuests_WhenTheVmIdWasReused_ShouldNameOnlyTheNewVmTasks),
            ("RenameCurrentLife_WhenTasksFollowTheLastDestroy_ShouldGiveThemTheCurrentNameOnly", RenameCurrentLife_WhenTasksFollowTheLastDestroy_ShouldGiveThemTheCurrentNameOnly),
            ("LastLife_WhenTheVmIdWasDestroyedTwice_ShouldKeepTheTasksBetweenBothDestroysAndTheLastDestroy", LastLife_WhenTheVmIdWasDestroyedTwice_ShouldKeepTheTasksBetweenBothDestroysAndTheLastDestroy),
            ("CurrentGuestOnly_WhenTheVmIdWasDestroyedThenReused_ShouldDropTheOldVmTasks", CurrentGuestOnly_WhenTheVmIdWasDestroyedThenReused_ShouldDropTheOldVmTasks),
            ("LastLife_WhenNoDestroyIsKnown_ShouldKeepEverything", LastLife_WhenNoDestroyIsKnown_ShouldKeepEverything),
            ("CurrentGuestOnly_WhenTheDestroyFailed_ShouldKeepEverything", CurrentGuestOnly_WhenTheDestroyFailed_ShouldKeepEverything),
            ("CurrentGuestOnly_WhenSeveralDestroys_ShouldCutAtTheLatestOneAlsoForContainers", CurrentGuestOnly_WhenSeveralDestroys_ShouldCutAtTheLatestOneAlsoForContainers),
            ("CurrentGuestOnly_WhenNoDestroy_ShouldKeepEverything", CurrentGuestOnly_WhenNoDestroy_ShouldKeepEverything),
            ("LastDestroyAt_WhenDeletedThenRecreatedBeforeTheArchiveKeepsIt_ShouldCutAtTheLiveOrJournalDestroy", LastDestroyAt_WhenDeletedThenRecreatedBeforeTheArchiveKeepsIt_ShouldCutAtTheLiveOrJournalDestroy));

        void LastDestroyAt_WhenDeletedThenRecreatedBeforeTheArchiveKeepsIt_ShouldCutAtTheLiveOrJournalDestroy()
        {
            // Fake Proxmox: VM created, deleted, recreated under the same number, cluster list read right away (the archive has nothing yet).
            const string node = "pve-node-01";
            const int id = 990001;
            var state = new FakePveState(new FakePveOptions { ClusterName = "pve-test", Seed = 1, NodeCount = 3, TaskDuration = TimeSpan.Zero });
            Dictionary<string, string> form = new() { ["vmid"] = "990001", ["name"] = "t-reuse", ["ostype"] = "l26", ["memory"] = "1024", ["scsi0"] = "ceph-vm:8" };
            state.TaskStatus(node, state.CreateVm(node, id, form));
            state.TaskStatus(node, state.Destroy(state.Guest(node, "qemu", id)));
            state.TaskStatus(node, state.CreateVm(node, id, form));
            var live = state.Tasks(null, null, 200).Where(t => (string?)t["id"] == "990001").Select(t => new TaskDto
            {
                Upid = (string)t["upid"]!, DatacenterId = "dc1", DatacenterName = "Labo", Node = node, Type = (string)t["type"]!, TargetId = "990001",
                StartedAt = DateTimeOffset.FromUnixTimeSeconds(Convert.ToInt64(t["starttime"], System.Globalization.CultureInfo.InvariantCulture)),
                State = t.GetValueOrDefault("status") is "OK" ? TaskState.Ok : TaskState.Running
            }).ToList();
            var destroy = live.Single(t => t.Type == "qmdestroy");
            Assert.That(GuestTaskHistory.LastDestroyAt(live, [], id), Is.EqualTo(destroy.StartedAt), "suppression lue en direct");

            // Log alone (cluster list rotated): a deletion launched from here also cuts; that of another number or a failed one does not.
            AuditEntryDto Row(int minutes, string entity, bool success) => new()
            {
                Timestamp = _Now.AddMinutes(minutes), Action = AuditActions.Destroy, EntityId = entity, Success = success, UserId = "u", EntityType = "vm"
            };
            Assert.That(GuestTaskHistory.LastDestroyAt([Task("old-clone", "qmclone", -10)], [Row(-5, "140002", true), Row(-2, "140002", false), Row(-1, "140003", true)], 140002),
                Is.EqualTo(_Now.AddMinutes(-5)));
            Assert.That(GuestTaskHistory.LastDestroyAt([], [], 140002), Is.Null);
        }

        void NameCurrentGuests_WhenTheVmIdWasReused_ShouldNameOnlyTheNewVmTasks()
        {
            TaskDto[] tasks =
            [
                Task("old-start", "qmstart", -60), Task("old-destroy", "qmdestroy", -50), Task("new-start", "qmstart", -30),
                Task("other-dc", "qmstart", -60) with { DatacenterId = "dc2" }
            ];

            var named = GuestTaskHistory.NameCurrentGuests(tasks, _ => "nouvelle").ToDictionary(t => t.Upid, t => t.TargetName);

            Assert.That(named, Is.EqualTo(new Dictionary<string, string?>
            {
                ["old-start"] = null, ["old-destroy"] = null, ["new-start"] = "nouvelle", ["other-dc"] = "nouvelle"
            }));
        }

        void RenameCurrentLife_WhenTasksFollowTheLastDestroy_ShouldGiveThemTheCurrentNameOnly()
        {
            TaskDto[] tasks =
            [
                Task("old-start", "qmstart", -60) with { TargetName = "ancienne" }, Task("old-destroy", "qmdestroy", -50) with { TargetName = "ancienne" },
                Task("new-start", "qmstart", -30) with { TargetName = "ancienne" }, Task("other", "qmstart", -30) with { TargetId = "9", TargetName = "x" }
            ];

            var named = GuestTaskHistory.RenameCurrentLife(tasks, _ => "nouvelle").ToDictionary(t => t.Upid, t => t.TargetName);

            Assert.That(named, Is.EqualTo(new Dictionary<string, string?>
            {
                ["old-start"] = "ancienne", ["old-destroy"] = "ancienne", ["new-start"] = "nouvelle", ["other"] = "x"
            }));
            Assert.That(GuestTaskHistory.RenameCurrentLife([Task("a", "qmstart", -5) with { TargetName = "garde" }], _ => "autre")[0].TargetName, Is.EqualTo("garde"),
                "sans suppression dans la liste, rien ne change");
        }

        void LastLife_WhenTheVmIdWasDestroyedTwice_ShouldKeepTheTasksBetweenBothDestroysAndTheLastDestroy()
        {
            TaskDto[] tasks =
            [
                Task("old-start", "qmstart", -90), Task("d1", "qmdestroy", -80), Task("mid-create", "qmcreate", -70), Task("mid-start", "qmstart", -60),
                Task("d2", "qmdestroy", -50), Task("failed", "qmdestroy", -40) with { State = TaskState.Error }
            ];

            var life = GuestTaskHistory.LastLife(tasks);
            var kept = tasks.Where(t => GuestTaskHistory.InLife(t, life)).Select(t => t.Upid);

            Assert.That(kept, Is.EqualTo(new[] { "mid-create", "mid-start", "d2" }), "sa dernière vie, sa suppression comprise ; la suppression en échec ne compte pas");
        }

        void CurrentGuestOnly_WhenTheVmIdWasDestroyedThenReused_ShouldDropTheOldVmTasks()
        {
            TaskDto[] tasks =
            [
                Task("old-start", "qmstart", -60), Task("old-destroy", "qmdestroy", -50), Task("new-create", "qmcreate", -40),
                Task("new-start", "qmstart", -30)
            ];

            var kept = GuestTaskHistory.CurrentGuestOnly(tasks).Select(t => t.Upid);

            Assert.That(kept, Is.EquivalentTo(new[] { "new-create", "new-start" }));
        }

        void LastLife_WhenNoDestroyIsKnown_ShouldKeepEverything()
        {
            var life = GuestTaskHistory.LastLife([Task("a", "qmstart", -10)]);

            Assert.That(life, Is.EqualTo(((DateTimeOffset?)null, (DateTimeOffset?)null)));
            Assert.That(GuestTaskHistory.InLife(Task("a", "qmstart", -10), life), Is.True);
        }

        void CurrentGuestOnly_WhenTheDestroyFailed_ShouldKeepEverything()
        {
            TaskDto[] tasks = [Task("start", "qmstart", -60), Task("destroy", "qmdestroy", -50) with { State = TaskState.Error }, Task("stop", "qmstop", -40)];

            Assert.That(GuestTaskHistory.CurrentGuestOnly(tasks).Count(), Is.EqualTo(3));
        }

        void CurrentGuestOnly_WhenSeveralDestroys_ShouldCutAtTheLatestOneAlsoForContainers()
        {
            TaskDto[] tasks = [Task("d1", "vzdestroy", -90), Task("a", "vzstart", -80), Task("d2", "vzdestroy", -70), Task("b", "vzcreate", -10)];

            Assert.That(GuestTaskHistory.CurrentGuestOnly(tasks).Select(t => t.Upid), Is.EqualTo(new[] { "b" }));
        }

        void CurrentGuestOnly_WhenNoDestroy_ShouldKeepEverything() =>
            Assert.That(GuestTaskHistory.CurrentGuestOnly([Task("a", "qmstart", -5), Task("b", "qmshutdown", -1)]).Count(), Is.EqualTo(2));
    }

    private static TaskDto Task(string upid, string type, int minutes) => new()
    {
        Upid = upid, DatacenterId = "dc1", DatacenterName = "Labo", Node = "pve1", Type = type, TargetId = "140002", StartedAt = _Now.AddMinutes(minutes),
        State = TaskState.Ok
    };
}
