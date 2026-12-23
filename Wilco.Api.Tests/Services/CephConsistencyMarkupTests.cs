namespace Wilco.Api.Tests.Services;

/// <summary>Ceph consistency before an action, screen side: what is checked in the page sources.</summary>
[TestFixture]
public sealed class CephConsistencyMarkupTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("TheBlock_ShouldOfferEachRepairInItsOwnArmedWindowAndKeepTheDecisionTraced", TheBlock_ShouldOfferEachRepairInItsOwnArmedWindowAndKeepTheDecisionTraced),
            ("""EveryCephGesture_ShouldShowTheGapsInItsOwnWindowAndWaitForTheDecision ("Ceph", "CephOsdActionDialog.razor", "CephGesture.Osd")""", () => EveryCephGesture_ShouldShowTheGapsInItsOwnWindowAndWaitForTheDecision("Ceph", "CephOsdActionDialog.razor", "CephGesture.Osd")),
            ("""EveryCephGesture_ShouldShowTheGapsInItsOwnWindowAndWaitForTheDecision ("Ceph", "CephOsdBatchDialog.razor", "CephGesture.Setup")""", () => EveryCephGesture_ShouldShowTheGapsInItsOwnWindowAndWaitForTheDecision("Ceph", "CephOsdBatchDialog.razor", "CephGesture.Setup")),
            ("""EveryCephGesture_ShouldShowTheGapsInItsOwnWindowAndWaitForTheDecision ("Ceph", "CephServiceFixDialog.razor", "CephGesture.Unblock")""", () => EveryCephGesture_ShouldShowTheGapsInItsOwnWindowAndWaitForTheDecision("Ceph", "CephServiceFixDialog.razor", "CephGesture.Unblock")),
            ("""EveryCephGesture_ShouldShowTheGapsInItsOwnWindowAndWaitForTheDecision ("Tools", "CephSetupPanel.razor", "CephGesture.Setup")""", () => EveryCephGesture_ShouldShowTheGapsInItsOwnWindowAndWaitForTheDecision("Tools", "CephSetupPanel.razor", "CephGesture.Setup")),
            ("PoolCreate_WhenTheAutoscalerIsOn_ShouldCallThePgNumberAStartingPointNotIgnored", PoolCreate_WhenTheAutoscalerIsOn_ShouldCallThePgNumberAStartingPointNotIgnored));

        void PoolCreate_WhenTheAutoscalerIsOn_ShouldCallThePgNumberAStartingPointNotIgnored()
        {
            // --pg_num is always sent (CephCreateIntegrationTests): Ceph creates the pool with it, then the autoscaler adjusts it. The text says so.
            var dialog = Read("Wilco.Web", "Pages", "Ceph", "CephPoolCreateDialog.razor");
            Assert.That(dialog, Does.Not.Contain("Ignoré tant que l'autoscaler").And.Contain("Point de départ : l'autoscaler l'ajuste ensuite."), "« PG au départ » dit ignoré alors qu'il est envoyé");
        }

        void TheBlock_ShouldOfferEachRepairInItsOwnArmedWindowAndKeepTheDecisionTraced()
        {
            var block = Read("Wilco.Web", "Pages", "Ceph", "CephConsistencyBlock.razor");
            var dialog = Read("Wilco.Web", "Pages", "Ceph", "CephRepairDialog.razor");

            Assert.Multiple(() =>
            {
                Assert.That(block, Does.Contain("<CephRepairDialog").And.Contain("GetCephConsistencyAsync").And.Contain("bi-wrench-adjustable").And.Contain("tracé dans l'audit"));
                Assert.That(dialog, Does.Contain("<ArmedDialog").And.Contain("<OperationTargetCard").And.Contain("<ArmedSubmit").And.Contain("RepairCephConsistencyAsync"), "une fenêtre armée par réparation");
                Assert.That(dialog, Does.Contain("jamais supprimé").And.Contain("l'ancien reste sur le nœud"), "dossier mis de côté, ceph.conf sauvegardé");
            });
        }

        void EveryCephGesture_ShouldShowTheGapsInItsOwnWindowAndWaitForTheDecision(string folder, string file, string gesture)
        {
            var page = Read("Wilco.Web", "Pages", folder, file);

            Assert.Multiple(() =>
            {
                Assert.That(page, Does.Contain("<CephConsistencyBlock").And.Contain($"Gesture=\"{gesture}\"").And.Contain("@bind-Ignore=\"_Ignore\""), "écarts dans la fenêtre du geste");
                Assert.That(page, Does.Contain("_Blocked"), "le bouton du geste attend");
                Assert.That(page, Does.Contain("_Ignore"), "la décision explicite part avec la demande");
            });
        }
    }

    private static string Read(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), .. path]));
}
