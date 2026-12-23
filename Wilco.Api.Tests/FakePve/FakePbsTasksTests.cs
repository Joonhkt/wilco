using Wilco.FakePve;

namespace Wilco.Api.Tests.FakePve;

/// <summary>
///     Tasks and roles of the fake PBS, in the real PBS 4 format: paginated log (start, limit), stopping a task (one's own, or Sys.Modify
///     on /system/tasks, Admin role limited to this path), Audit role without Remote.Audit (RemoteAudit role on /remote).
/// </summary>
[TestFixture]
public sealed class FakePbsTasksTests
{
    private const string Token = "wilco@pbs!wilco";

    private static FakePbsState State(params string[] denied) =>
        new(new FakePveOptions
        {
            Mode = "pbs", ClusterName = "pbs-test", TokenId = Token, TokenSecret = "secret", TaskDuration = TimeSpan.FromMinutes(5), DeniedPrivileges = denied
        });

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("TaskLog_WhenStartAndLimit_ShouldReturnThatPageNumberedFromOne", TaskLog_WhenStartAndLimit_ShouldReturnThatPageNumberedFromOne),
            ("RunPrune_ShouldNameTheTaskAfterItsDatastoreLikePbs", RunPrune_ShouldNameTheTaskAfterItsDatastoreLikePbs),
            ("StopTask_WhenOwnRunningTask_ShouldAbortIt", StopTask_WhenOwnRunningTask_ShouldAbortIt),
            ("StopTask_WhenRunningBackupOfAnotherIdentityAndAdminOnSystemTasks_ShouldAbortIt", StopTask_WhenRunningBackupOfAnotherIdentityAndAdminOnSystemTasks_ShouldAbortIt),
            ("Permissions_ShouldGiveRemoteAuditOnlyThroughTheRemoteAuditRoleOnRemote", Permissions_ShouldGiveRemoteAuditOnlyThroughTheRemoteAuditRoleOnRemote),
            ("Permissions_ShouldGiveSysModifyOnlyOnSystemTasksThroughTheAdminRole", Permissions_ShouldGiveSysModifyOnlyOnSystemTasksThroughTheAdminRole),
            ("StopTask_WhenTaskOfAnotherIdentityWithoutSysModify_ShouldBeRefusedLikePbs", StopTask_WhenTaskOfAnotherIdentityWithoutSysModify_ShouldBeRefusedLikePbs));

        void TaskLog_WhenStartAndLimit_ShouldReturnThatPageNumberedFromOne()
        {
            var state = State();
            var upid = state.StartGc(Token, "backups");

            var all = state.TaskLog(Token, upid, 0, 50);
            var page = state.TaskLog(Token, upid, 1, 2);

            Assert.Multiple(() =>
            {
                Assert.That(all, Has.Count.GreaterThan(3));
                Assert.That(page.Select(l => l["n"]), Is.EqualTo(new object[] { 2, 3 }));
                Assert.That(page.Select(l => l["t"]), Is.EqualTo(all.Skip(1).Take(2).Select(l => l["t"])));
                Assert.That(state.TaskLog(Token, upid, 100, 50), Is.Empty, "au-delà de la dernière ligne");
            });
        }

        void RunPrune_ShouldNameTheTaskAfterItsDatastoreLikePbs()
        {
            var state = State();
            var root = state.RunPrune(Token, "p-backups-root");
            var ns = state.RunPrune(Token, "p-pve-paris");

            var tasks = state.Tasks(Token, 100);
            string? WorkerId(string upid) => (string?)tasks.First(t => (string?)t["upid"] == upid)["worker_id"];
            Assert.Multiple(() =>
            {
                Assert.That(WorkerId(root), Is.EqualTo("backups"), "racine : le datastore seul (la purge en cours se reconnaît)");
                Assert.That(WorkerId(ns), Is.EqualTo("backups:pve-paris"));
                Assert.That(ns.Split(':'), Has.Length.EqualTo(10), "« : » échappé dans l'UPID (9 champs et le « : » final)");
            });
        }

        void StopTask_WhenOwnRunningTask_ShouldAbortIt()
        {
            var state = State();
            var upid = state.StartGc(Token, "backups");

            state.StopTask(Token, upid);

            var status = state.TaskStatus(Token, upid);
            Assert.Multiple(() =>
            {
                Assert.That(status["status"], Is.EqualTo("stopped"));
                Assert.That(status["exitstatus"], Is.EqualTo("task aborted"));
                Assert.That(state.TaskLog(Token, upid, 0, 50).Select(l => l["t"]), Has.Some.EqualTo("TASK task aborted"));
            });
        }

        void StopTask_WhenRunningBackupOfAnotherIdentityAndAdminOnSystemTasks_ShouldAbortIt()
        {
            var state = State();
            var backup = state.Tasks(Token, 100).First(t => (string?)t["worker_type"] == "backup" && !t.ContainsKey("endtime"));
            var upid = (string)backup["upid"]!;

            state.StopTask(Token, upid);

            Assert.Multiple(() =>
            {
                Assert.That(backup["user"], Is.EqualTo(FakePbsState.BackupUser), "sauvegarde vzdump, pas une tâche du jeton");
                Assert.That(state.TaskStatus(Token, upid)["exitstatus"], Is.EqualTo("task aborted"));
            });
        }

        void Permissions_ShouldGiveRemoteAuditOnlyThroughTheRemoteAuditRoleOnRemote()
        {
            var state = State();

            var root = state.Permissions(Token, "/");
            var remote = state.Permissions(Token, "/remote");

            Assert.Multiple(() =>
            {
                Assert.That(((Dictionary<string, object?>)root["/"]!).Keys, Is.EquivalentTo(new[] { "Datastore.Audit", "Sys.Audit" }), "rôle Audit");
                Assert.That(((Dictionary<string, object?>)remote["/remote"]!).Keys, Does.Contain("Remote.Audit"));
            });
        }

        void Permissions_ShouldGiveSysModifyOnlyOnSystemTasksThroughTheAdminRole()
        {
            var state = State();

            Assert.Multiple(() =>
            {
                Assert.That(((Dictionary<string, object?>)state.Permissions(Token, "/system/tasks")["/system/tasks"]!).Keys, Does.Contain("Sys.Modify"));
                Assert.That(((Dictionary<string, object?>)state.Permissions(Token, "/")["/"]!).Keys, Does.Not.Contain("Sys.Modify"));
                Assert.That(((Dictionary<string, object?>)state.Permissions(Token, "/system/status")["/system/status"]!).Keys, Does.Not.Contain("Sys.Modify"));
            });
        }

        void StopTask_WhenTaskOfAnotherIdentityWithoutSysModify_ShouldBeRefusedLikePbs()
        {
            var state = State("Sys.Modify");
            var other = (string)state.Tasks(Token, 100).First(t => (string?)t["user"] != Token)["upid"]!;

            var error = Assert.Throws<FakePveException>(() => state.StopTask(Token, other));

            Assert.That(error!.Status, Is.EqualTo(403));
        }
    }
}
