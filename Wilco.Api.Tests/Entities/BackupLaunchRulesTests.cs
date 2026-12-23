using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Backup launched from the application: its PBS task is not "launched outside the application".</summary>
[TestFixture]
public sealed class BackupLaunchRulesTests
{
    private static readonly DateTimeOffset Start = new(2000, 1, 1, 10, 0, 0, TimeSpan.Zero);

    private static TaskDto Vzdump(string vmId, string? by = "alice@example.com", int minutes = 0, bool app = true) => new()
    {
        Upid = "UPID:vz" + vmId + minutes, DatacenterId = "dc", DatacenterName = "Paris", Node = "n1", Type = "vzdump", TargetId = vmId,
        RequestedBy = by, ByApplication = app, StartedAt = Start.AddMinutes(minutes), EndedAt = Start.AddMinutes(minutes + 2), State = TaskState.Ok
    };

    private static TaskDto Pbs(string target, int minutes = 1) => new()
    {
        Upid = "UPID:pbs" + target + minutes, DatacenterId = "pbs", DatacenterName = "pbs1", Node = "localhost", EndpointKind = EndpointKind.Pbs,
        Type = "backup", TargetId = target, StartedAt = Start.AddMinutes(minutes), EndedAt = Start.AddMinutes(minutes + 1), State = TaskState.Ok
    };

    [Test]
    public void Link_WhenPbsBackupFollowsAnApplicationBackupOfTheSameGuest_ShouldNotBeOutside()
    {
        Scenarios.Run(
            ("même VM, pendant le vzdump : auteur repris, pas hors de l'application", () =>
            {
                var linked = BackupLaunchRules.Link([Vzdump("109"), Pbs("lab:vm/109")]);
                Assert.That(OperationsPanel.IsOutside(linked[1]), Is.False);
                Assert.That(linked[1].RequestedBy, Is.EqualTo("alice@example.com"));
            }),
            ("sans auteur connu mais lancée par le jeton de l'application : plus hors de l'application", () =>
            {
                var linked = BackupLaunchRules.Link([Vzdump("109", by: null), Pbs("lab:ct/109")]);
                Assert.That(OperationsPanel.IsOutside(linked[1]), Is.False);
            }),
            ("autre VM : reste hors de l'application", () =>
                Assert.That(OperationsPanel.IsOutside(BackupLaunchRules.Link([Vzdump("110"), Pbs("lab:vm/109")])[1]), Is.True)),
            ("bien après le vzdump : reste hors de l'application (sauvegarde programmée)", () =>
                Assert.That(OperationsPanel.IsOutside(BackupLaunchRules.Link([Vzdump("109"), Pbs("lab:vm/109", minutes: 60)])[1]), Is.True)),
            ("vzdump lancé hors de l'application : reste hors de l'application", () =>
                Assert.That(OperationsPanel.IsOutside(BackupLaunchRules.Link([Vzdump("109", by: null, app: false), Pbs("lab:vm/109")])[1]), Is.True)),
            ("cible qui n'est pas une VM : inchangée", () =>
                Assert.That(OperationsPanel.IsOutside(BackupLaunchRules.Link([Vzdump("109"), Pbs("lab:host/nas")])[1]), Is.True)));
    }
}
