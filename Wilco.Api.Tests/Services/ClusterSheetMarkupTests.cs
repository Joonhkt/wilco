using System.Reflection;
using Entities.Models;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Action dialogs (button order, opening at the top, "Arm" visible), Administration
///     row of the datacenter page in a single line, complete "Tool" filter of wilco Jobs, confirmation of HA deletion.
/// </summary>
[TestFixture]
public sealed class ClusterSheetMarkupTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("DatacenterHeader_AdministrationRow_ShouldGroupClusterOperationsInOneMenu", DatacenterHeader_AdministrationRow_ShouldGroupClusterOperationsInOneMenu),
            ("JobHistory_ToolFilter_ShouldOfferEveryToolThatLaunchesAJob", JobHistory_ToolFilter_ShouldOfferEveryToolThatLaunchesAJob),
            ("DatacenterHa_DeleteConfirmation_ShouldSayTypeTheNameOnlyOnce", DatacenterHa_DeleteConfirmation_ShouldSayTypeTheNameOnlyOnce),
            ("DetailDialog_WhenFormHasAnAction_ShouldPutCancelBeforeIt", DetailDialog_WhenFormHasAnAction_ShouldPutCancelBeforeIt),
            ("DatacenterHa_WhenARuleIsPutBack_ShouldSayAContradictionBeforeSending", DatacenterHa_WhenARuleIsPutBack_ShouldSayAContradictionBeforeSending),
            ("ProxmoxAlertsCard_Switch_ShouldFollowTheRightOnEachDatacenter", ProxmoxAlertsCard_Switch_ShouldFollowTheRightOnEachDatacenter),
            ("ReplicationTab_WhenNoJobIsActive_ShouldShowNoGreenZeroChip", ReplicationTab_WhenNoJobIsActive_ShouldShowNoGreenZeroChip),
            ("ReplicationTab_WhenTheUserOnlyReads_ShouldStillOfferTheLog", ReplicationTab_WhenTheUserOnlyReads_ShouldStillOfferTheLog),
            ("ReplicationTab_WhenAJobIsBeingRemoved_ShouldGreyRunEditAndToggleWithTheReason", ReplicationTab_WhenAJobIsBeingRemoved_ShouldGreyRunEditAndToggleWithTheReason));

        void ReplicationTab_WhenTheUserOnlyReads_ShouldStillOfferTheLog()
        {
            var markup = Read("Wilco.Web", "Pages", "Datacenters", "DatacenterReplicationTab.razor");
            var cell = markup[markup.IndexOf("<td class=\"drp-acts\">", StringComparison.Ordinal)..markup.IndexOf("</RowTemplate>", StringComparison.Ordinal)];
            var log = cell.IndexOf("_Log!.ShowAsync", StringComparison.Ordinal);
            var guarded = cell[..log];
            Assert.That(guarded.Split("@if (CanManage)").Length - 1, Is.EqualTo(guarded.Split("    }").Length - 1),
                "Journal hors de « CanManage » : l'API le lit avec ReadInventory");
            Assert.That(markup, Does.Not.Contain("@if (CanManage)\n                {\n                    <td class=\"drp-acts\">"), "colonne d'actions cachée aux lecteurs");
        }

        void ReplicationTab_WhenAJobIsBeingRemoved_ShouldGreyRunEditAndToggleWithTheReason()
        {
            var markup = Read("Wilco.Web", "Pages", "Datacenters", "DatacenterReplicationTab.razor");
            Assert.That(markup, Does.Contain("disabled=\"@(job.Disabled || job.Removing)\" @onclick=\"() => RunAsync(job)\""), "Lancer actif pendant la suppression");
            Assert.That(markup, Does.Contain("disabled=\"@job.Removing\" @onclick=\"() => _Edit!.ShowAsync"), "Modifier actif pendant la suppression");
            Assert.That(markup, Does.Contain("disabled=\"@job.Removing\" @onclick=\"() => ToggleAsync(job)\""), "Couper actif pendant la suppression");
            Assert.That(markup.Split("job.Removing ? RemovingReason").Length - 1, Is.EqualTo(3), "bouton grisé sans la raison");
        }

        void ReplicationTab_WhenNoJobIsActive_ShouldShowNoGreenZeroChip()
        {
            var markup = Read("Wilco.Web", "Pages", "Datacenters", "DatacenterReplicationTab.razor");
            Assert.That(markup, Does.Contain("_Jobs.Jobs.Count(j => !j.Disabled) is > 0 and var active"), "« 0 actives » en vert sur un onglet vide");
        }

        void DatacenterHa_WhenARuleIsPutBack_ShouldSayAContradictionBeforeSending()
        {
            var markup = Read("Wilco.Web", "Pages", "Datacenters", "DatacenterHa.razor");
            var toggle = markup[markup.IndexOf("private async Task ToggleAsync", StringComparison.Ordinal)..];
            var check = toggle.IndexOf("HaResourceAffinityRules.Problem(request", StringComparison.Ordinal);
            Assert.That(check, Is.GreaterThan(0).And.LessThan(toggle.IndexOf("_Runner.RunClientAsync", StringComparison.Ordinal)),
                "« Remettre » une règle contraire : refus dit avant l'envoi");
        }

        void ProxmoxAlertsCard_Switch_ShouldFollowTheRightOnEachDatacenter()
        {
            var markup = Read("Wilco.Web", "Pages", "Settings", "ProxmoxAlertsCard.razor");
            Assert.Multiple(() =>
            {
                Assert.That(markup, Does.Contain("_Access.CanOnDatacenter(Capabilities.NodesMaintenance, row.Datacenter.Id)"), "droit de l'API, jamais en « voir comme »");
                Assert.That(markup, Does.Not.Contain("disabled=\"@(!CanEdit)\""));
            });
        }

        void DatacenterHeader_AdministrationRow_ShouldGroupClusterOperationsInOneMenu()
        {
            var markup = Read("Wilco.Web", "Pages", "Datacenters", "DatacenterHeader.razor");
            var admin = markup[markup.IndexOf("class=\"dhd-mass dhd-adminmenu\"", StringComparison.Ordinal)..markup.IndexOf("<ClusterPowerDialog", StringComparison.Ordinal)];

            Assert.Multiple(() =>
            {
                Assert.That(markup, Does.Not.Contain("class=\"dhd-admin\""), "une seule rangée de boutons, plus de ligne Administration");
                foreach (var item in new[] { "Administration ▾", "Maintenance d'un nœud", "Évacuer un nœud", "Redémarrer", "Arrêt complet", "Renouveler les certificats", "Script SSH" })
                    Assert.That(admin, Does.Contain(item));
                Assert.That(admin, Does.Not.Contain("Script SSH et bandeau"), "une seule entrée du script de la clé SSH");
                Assert.That(admin, Does.Not.Contain("Tous les nœuds ▾"));
            });
        }

        void JobHistory_ToolFilter_ShouldOfferEveryToolThatLaunchesAJob()
        {
            var catalog = Read("Wilco.Web", "Services", "ToolCatalog.cs");
            var missing = typeof(ToolIds).GetFields(BindingFlags.Public | BindingFlags.Static)
                .Where(f => f.IsLiteral && !catalog.Contains($"ToolIds.{f.Name},", StringComparison.Ordinal))
                .Select(f => f.Name)
                .ToList();

            Assert.Multiple(() =>
            {
                Assert.That(missing, Is.Empty, "chaque outil a son nom au catalogue des outils ou des jobs (ToolCatalog.JobTools)");
                Assert.That(Read("Wilco.Web", "Pages", "Tasks", "JobHistoryTab.razor"), Does.Contain("ToolCatalog.JobTools"), "le filtre lit la même liste");
            });
        }

        void DatacenterHa_DeleteConfirmation_ShouldSayTypeTheNameOnlyOnce()
        {
            var markup = Read("Wilco.Web", "Pages", "Datacenters", "DatacenterHa.razor");

            Assert.Multiple(() =>
            {
                Assert.That(markup, Does.Not.Contain("de le groupe"));
                Assert.That(markup, Does.Not.Contain("Tapez le nom"), "la confirmation dit déjà « Tapez … pour confirmer »");
            });
        }

        void DetailDialog_WhenFormHasAnAction_ShouldPutCancelBeforeIt()
        {
            var markup = Read("Wilco.Web", "Shared", "Components", "Dialog", "DetailDialog.razor");
            var footer = markup[markup.IndexOf("<footer", StringComparison.Ordinal)..markup.IndexOf("</footer>", StringComparison.Ordinal)];

            Assert.That(footer.IndexOf("@CloseLabel", StringComparison.Ordinal), Is.LessThan(footer.IndexOf("@Footer", StringComparison.Ordinal)),
                "« Annuler » puis l'action à droite, comme les autres fenêtres");
        }
    }

    private static string Read(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), .. path]));
}
