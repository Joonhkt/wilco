namespace Wilco.Api.Tests.Services;

/// <summary>Following a task launched outside Wilco: an icon on the line, one API endpoint, no write to Proxmox.</summary>
[TestFixture]
public sealed class FollowTaskMarkupTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("TaskTable_WhenTheTaskRunsOutsideWilco_ShouldOfferFollowOnItsRow", TaskTable_WhenTheTaskRunsOutsideWilco_ShouldOfferFollowOnItsRow),
            ("FollowAsync_ShouldReadOnlyAndTrackWithoutWritingToProxmox", FollowAsync_ShouldReadOnlyAndTrackWithoutWritingToProxmox));

        void TaskTable_WhenTheTaskRunsOutsideWilco_ShouldOfferFollowOnItsRow()
        {
            var table = Read("Wilco.Web", "Shared", "Components", "Proxmox", "TaskTable.razor");
            var client = Read("Wilco.Web", "Services", "ProxmoxApiClient.cs");
            var english = Read("Entities", "Resources", "Ui", "en", "commun.json");

            Assert.Multiple(() =>
            {
                Assert.That(table, Does.Contain("task.State == TaskState.Running && string.IsNullOrEmpty(task.RequestedById)").And.Contain("UserRoles.FollowTasks")
                    .And.Contain("CommandIcons.Follow").And.Contain("_Api.FollowTaskAsync(task.DatacenterId, task.Upid)"), "en cours, hors de l'application, droit de suivre");
                Assert.That(table, Does.Not.Contain("ShowSuccess"), "pas de toast : la ligne arrive dans Mes tâches");
                Assert.That(client, Does.Contain("/tasks/follow?datacenterId="), "point d'API");
                Assert.That(english, Does.Contain("\"Suivre dans Mes tâches\": \"Follow in My tasks\""), "libellé anglais");
            });
        }

        void FollowAsync_ShouldReadOnlyAndTrackWithoutWritingToProxmox()
        {
            var service = Read("Wilco.Api", "Services", "TaskQueryService.cs");
            var start = service.IndexOf("public async Task<TaskDto> FollowAsync", StringComparison.Ordinal);
            var end = service.IndexOf("public async Task<OperationResult> StopAsync", StringComparison.Ordinal);
            var body = service[start..end];

            Assert.Multiple(() =>
            {
                Assert.That(body, Does.Contain("scope.EnsureTaskAsync(Capabilities.Infrastructure").And.Contain("tracker.TrackAsync"), "périmètre du journal, puis suivi");
                Assert.That(body, Does.Contain("Messages.Error_Task_AlreadyFinished"), "tâche déjà finie : refusée");
                Assert.That(body, Does.Not.Contain("CreateWriter"), "aucune écriture vers Proxmox");
            });
        }
    }

    private static string Read(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), .. path]));
}
