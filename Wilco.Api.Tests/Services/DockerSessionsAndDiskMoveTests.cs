using Entities.Services;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Jobs and VMs: Docker sessions, VM dialogs, maintenance wizard.</summary>
[TestFixture]
public sealed class DockerSessionsAndDiskMoveTests
{
    private static readonly string[] _DialogsWithActionError =
    [
        "Wilco.Web/Pages/Vms/GuestHaDialog.razor", "Wilco.Web/Pages/Vms/CloudInitDialog.razor", "Wilco.Web/Pages/Vms/GuestRestoreDialog.razor",
        "Wilco.Web/Pages/Vms/GuestRebootDialog.razor", "Wilco.Web/Pages/Vms/GuestDisksMoveDialog.razor", "Wilco.Web/Pages/Vms/GuestFirewallDeleteDialog.razor",
        "Wilco.Web/Pages/Vms/GuestAddDiskDialog.razor", "Wilco.Web/Pages/Vms/BulkSnapshotDialog.razor", "Wilco.Web/Pages/Vms/GuestCdromDialog.razor",
        "Wilco.Web/Pages/Vms/GuestCloneDialog.razor", "Wilco.Web/Pages/Vms/GuestMigrationDialog.razor", "Wilco.Web/Pages/Vms/GuestStaleLockDialog.razor",
        "Wilco.Web/Pages/Vms/GuestStartupDialog.razor", "Wilco.Web/Pages/Vms/BulkMigrationDialog.razor", "Wilco.Web/Pages/Vms/GuestRenameDialog.razor",
        "Wilco.Web/Pages/Vms/GuestBackupDialog.razor", "Wilco.Web/Pages/Vms/GuestFirewallRuleDialog.razor",
        "Wilco.Web/Shared/Components/Proxmox/GuestPackagesDialog.razor", "Wilco.Web/Pages/Vms/NewVmDialog.razor"
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Take_WhenAnotherPersonAsks_ShouldKeepTheSessionForItsOwner", Take_WhenAnotherPersonAsks_ShouldKeepTheSessionForItsOwner),
            ("Dialogs_WhenTheApiRefuses_ShouldShowTheErrorInsideTheWindow", Dialogs_WhenTheApiRefuses_ShouldShowTheErrorInsideTheWindow),
            ("DisksMove_WhenSnapshotsAreDeletedFirst_ShouldNameAndSendTheListFrozenAtOpening", DisksMove_WhenSnapshotsAreDeletedFirst_ShouldNameAndSendTheListFrozenAtOpening),
            ("DisksMove_WhenTheWindowOpens_ShouldTickDeleteSourceByDefault", DisksMove_WhenTheWindowOpens_ShouldTickDeleteSourceByDefault));

        void Take_WhenAnotherPersonAsks_ShouldKeepTheSessionForItsOwner()
        {
            var store = new DockerSessionStore(TimeProvider.System, Substitute.For<ISettingsService>());
            var id = store.Add(new DockerSession("dc1", 100, "alice", new DockerCommand(DockerVerb.Check, "x"), "vm"));

            Assert.Multiple(() =>
            {
                Assert.That(store.Take(id, "bob"), Is.Null, "une autre personne n'obtient rien");
                Assert.That(store.Take(id, "alice"), Is.Not.Null, "la session de son propriétaire est encore là");
                Assert.That(store.Take(id, "alice"), Is.Null, "à usage unique");
            });
        }

        void Dialogs_WhenTheApiRefuses_ShouldShowTheErrorInsideTheWindow()
        {
            var root = RepositoryRoot();
            // The forms unfolded in the Disks and Network windows hand their refusals to their common base.
            var shared = ReadSource(Path.Combine(root, "Wilco.Web/Shared/Components/Dialog/GuestPanelForm.cs"));
            var missing = _DialogsWithActionError.Where(f =>
            {
                var text = Component(Path.Combine(root, f));
                if (text.Contains("@inherits GuestPanelForm", StringComparison.Ordinal) && text.Contains("Refused));", StringComparison.Ordinal))
                    text += shared;
                return !text.Contains("<ApiErrorAlert Error=\"_ActionError\"", StringComparison.Ordinal) || !text.Contains("_ActionError = error", StringComparison.Ordinal)
                       && !text.Contains("_ActionError = _Openings.IsCurrent(opening) ? error : _ActionError", StringComparison.Ordinal);
            }).ToList();

            Assert.That(missing, Is.Empty, "un refus de l'API s'affiche dans la fenêtre (onError), pas en toast sous elle");
        }

        void DisksMove_WhenSnapshotsAreDeletedFirst_ShouldNameAndSendTheListFrozenAtOpening()
        {
            // The page rereads the snapshots every second; the dialog sent the live list, a snapshot taken
            // while it was open went away with the others.
            var text = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web/Pages/Vms/GuestDisksMoveDialog.razor"));
            Assert.Multiple(() =>
            {
                Assert.That(text, Does.Contain("_SeenSnapshots = SnapshotNames is { } names ? [.. names] : null;"), "liste figée à l'ouverture");
                Assert.That(text, Does.Contain("Snapshots = DeleteSnapshots ? [.. _SeenSnapshots!] : []"), "la liste figée est envoyée");
                Assert.That(text, Does.Contain("seront supprimés : {1}\", SeenCount, ObjectList.Below(_SeenSnapshots!)"), "noms affichés");
                Assert.That(text, Does.Not.Contain("SnapshotNames ?? []"), "jamais la liste en direct");
            });
        }

        void DisksMove_WhenTheWindowOpens_ShouldTickDeleteSourceByDefault()
        {
            // The checkbox was initialized checked but ShowAsync set it back to false at each opening.
            var text = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web/Pages/Vms/GuestDisksMoveDialog.razor"));
            Assert.That(text, Does.Contain("(_Target, _PerDisk, _DeleteSource, _DeleteSnapshots, _StopAndRestart, _Busy) = (null, false, true, false, true, false);"),
                "« Supprimer les anciens volumes » cochée à l'ouverture");
        }
    }
}
