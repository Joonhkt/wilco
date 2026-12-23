namespace Wilco.Api.Tests.Services;

/// <summary>Display rules: lying texts, untranslated labels, dialogs opened on a failure.</summary>
[TestFixture]
public sealed class DialogsAndReportFilterMarkupTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ReclaimDialog_WhenABackupStorageHasNothingToDelete_ShouldNotSendToTheDiskMoveTool", ReclaimDialog_WhenABackupStorageHasNothingToDelete_ShouldNotSendToTheDiskMoveTool),
            ("NotificationPendingDialog_WhenTheReadFails_ShouldNotOpenOnAnEmptyOrStaleList", NotificationPendingDialog_WhenTheReadFails_ShouldNotOpenOnAnEmptyOrStaleList),
            ("ReportClientFilter_WhenRendered_ShouldTranslateItsAriaLabel", ReportClientFilter_WhenRendered_ShouldTranslateItsAriaLabel),
            ("ReportClientFilter_WhenTheClientRecordIsUnreadable_ShouldTellInsteadOfShowingASilentEmptyReport", ReportClientFilter_WhenTheClientRecordIsUnreadable_ShouldTellInsteadOfShowingASilentEmptyReport));

        void ReclaimDialog_WhenABackupStorageHasNothingToDelete_ShouldNotSendToTheDiskMoveTool()
        {
            // A backup storage where everything is kept is not "filled by VM disks".
            var dialog = Read("Wilco.Web", "Pages", "Health", "HealthFixDialog.razor");
            var reclaim = Read("Wilco.Web", "Pages", "Health", "HealthFixReclaim.razor");

            Assert.That(dialog, Does.Contain("Backups: false"));
            Assert.That(reclaim, Does.Contain("Il ne reste que des sauvegardes gardées"));
        }

        void NotificationPendingDialog_WhenTheReadFails_ShouldNotOpenOnAnEmptyOrStaleList()
        {
            // Without a read, the dialog said "nothing is waiting to be sent" (or showed the previous list).
            var dialog = Read("Wilco.Web", "Shared", "Components", "NotificationPendingDialog.razor");

            Assert.That(dialog, Does.Contain("T(\"Événements en cours illisibles.\"));\n            return;").Or.Contain("T(\"Événements en cours illisibles.\"));\r\n            return;"));
        }

        void ReportClientFilter_WhenRendered_ShouldTranslateItsAriaLabel()
        {
            var filter = Read("Wilco.Web", "Pages", "Reports", "ReportClientFilter.razor");

            Assert.That(filter, Does.Not.Contain("AriaLabel=\"Client\""));
        }

        void ReportClientFilter_WhenTheClientRecordIsUnreadable_ShouldTellInsteadOfShowingASilentEmptyReport()
        {
            var filter = Read("Wilco.Web", "Pages", "Reports", "ReportClientFilter.razor");

            Assert.That(filter, Does.Contain("_Toasts.ShowError(response.Error, T(\"Fiche du client illisible"));
        }
    }

    private static string Read(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), .. path]));
}
