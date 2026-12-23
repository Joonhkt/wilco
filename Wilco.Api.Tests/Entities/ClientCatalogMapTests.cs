using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ClientCatalogMapTests
{
    private static ClientOperationDto Op(int id, string label, ClientOperationCategory category, bool active = true, int sortOrder = 100) =>
        new()
        {
            Id = id, TemplateId = 100 + id, TemplateName = "Template " + id, Label = label, Category = category, Active = active, SortOrder = sortOrder
        };

    private static ClientCatalogProposalDto Proposal(int templateId, string name, ClientOperationCategory category, bool known = false) =>
        new()
        {
            Operation = new ClientOperationUpsertRequest { TemplateId = templateId, TemplateName = name, Label = name, Category = category }, Known = known
        };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Rows_WhenOperationsHaveAPlace_ShouldSayWhereTheyAppear", Rows_WhenOperationsHaveAPlace_ShouldSayWhereTheyAppear),
            ("Rows_WhenCatalogIsMixed_ShouldOrderFicheThenLifecycle", Rows_WhenCatalogIsMixed_ShouldOrderFicheThenLifecycle),
            ("Rows_WhenProposalsAreGiven_ShouldAddOnlyTemplatesNotYetInTheCatalog", Rows_WhenProposalsAreGiven_ShouldAddOnlyTemplatesNotYetInTheCatalog),
            ("EditTitle_WhenParametersAreAsked_ShouldListThemWithRequiredMarks", EditTitle_WhenParametersAreAsked_ShouldListThemWithRequiredMarks),
            ("Rows_WhenTwoDeployOperationsAreActive_ShouldMarkTheSecondUnused", Rows_WhenTwoDeployOperationsAreActive_ShouldMarkTheSecondUnused));

        void Rows_WhenOperationsHaveAPlace_ShouldSayWhereTheyAppear()
        {
            var catalog = new[]
            {
                Op(3, "MAJ serveurs", ClientOperationCategory.Update),
                Op(4, "Vider le cache", ClientOperationCategory.Maintenance),
                Op(5, "Déployer un client", ClientOperationCategory.Deploy),
                Op(6, "Détruire un environnement", ClientOperationCategory.Destroy),
                Op(7, "Reconstruire les index", ClientOperationCategory.Maintenance, active: false)
            };

            var rows = ClientCatalogMap.Rows(catalog).ToDictionary(r => r.Operation!.Id);

            Assert.Multiple(() =>
            {
                Assert.That(rows[3].PlaceLabel, Is.EqualTo("Fiche · Mise à jour"));
                Assert.That(rows[4].PlaceLabel, Is.EqualTo("Fiche · Maintenance"));
                Assert.That(rows[5].Place, Is.EqualTo(ClientCatalogPlace.DeployWizard));
                Assert.That(rows[5].PlaceLabel, Is.EqualTo("Assistant Nouveau client"));
                Assert.That(rows[6].PlaceLabel, Is.EqualTo("Fiche · Opérations › ⋯ Détruire"));
                Assert.That(rows[7].Place, Is.EqualTo(ClientCatalogPlace.Disabled));
                Assert.That(rows[7].PlaceLabel, Is.EqualTo("désactivée"));
            });
        }

        void Rows_WhenCatalogIsMixed_ShouldOrderFicheThenLifecycle()
        {
            var catalog = new[]
            {
                Op(1, "Déployer un client", ClientOperationCategory.Deploy),
                Op(2, "Vider le cache", ClientOperationCategory.Maintenance),
                Op(5, "Détruire un environnement", ClientOperationCategory.Destroy),
                Op(6, "MAJ serveurs", ClientOperationCategory.Update),
                Op(8, "Reconstruire les index", ClientOperationCategory.Maintenance, active: false, sortOrder: 1)
            };

            var rows = ClientCatalogMap.Rows(catalog);

            Assert.Multiple(() =>
            {
                Assert.That(rows.Select(r => r.Operation!.Id), Is.EqualTo(new[] { 6, 2, 8, 1, 5 }));
                Assert.That(rows.Select(r => r.Lane).Distinct(), Is.EqualTo(new[] { ClientCatalogLane.Fiche, ClientCatalogLane.Lifecycle }));
            });
        }

        void Rows_WhenProposalsAreGiven_ShouldAddOnlyTemplatesNotYetInTheCatalog()
        {
            var proposals = new[]
            {
                Proposal(11, "Sauvegarde de la base", ClientOperationCategory.Maintenance),
                Proposal(4, "Redémarrer la base", ClientOperationCategory.Maintenance, known: true),
                Proposal(12, "MAJ des connecteurs", ClientOperationCategory.Update)
            };

            var rows = ClientCatalogMap.Rows([Op(1, "Vider le cache", ClientOperationCategory.Maintenance)], proposals);

            Assert.Multiple(() =>
            {
                Assert.That(rows, Has.Count.EqualTo(3));
                Assert.That(rows.Skip(1).Select(r => (r.Lane, r.TemplateId, r.PlaceLabel)), Is.EqualTo(new[]
                {
                    (ClientCatalogLane.Proposal, 11, "→ Maintenance"), (ClientCatalogLane.Proposal, 12, "→ Mise à jour")
                }));
                Assert.That(rows[1].Operation, Is.Null);
                Assert.That(rows[1].Proposal!.TemplateName, Is.EqualTo("Sauvegarde de la base"));
            });
        }

        void EditTitle_WhenParametersAreAsked_ShouldListThemWithRequiredMarks()
        {
            ClientOperationParameter[] parameters =
            [
                new() { Name = "client_code", Label = "Code" }, new() { Name = "version_cible", Label = "Version cible", Required = true },
                new() { Name = "redemarrer", Label = "Redémarrer le serveur" }
            ];

            Assert.Multiple(() =>
            {
                Assert.That(ClientCatalogMap.EditTitle("MAJ serveurs", parameters),
                    Is.EqualTo("Modifier « MAJ serveurs » (paramètres : Version cible *, Redémarrer le serveur)"));
                Assert.That(ClientCatalogMap.EditTitle("Relancer la base", []), Is.EqualTo("Modifier « Relancer la base »"));
            });
        }

        void Rows_WhenTwoDeployOperationsAreActive_ShouldMarkTheSecondUnused()
        {
            var catalog = new[]
            {
                Op(1, "Déployer v1", ClientOperationCategory.Deploy, sortOrder: 50), Op(2, "Déployer v2", ClientOperationCategory.Deploy, sortOrder: 10)
            };

            var rows = ClientCatalogMap.Rows(catalog);

            Assert.Multiple(() =>
            {
                Assert.That(rows.Select(r => r.Operation!.Id), Is.EqualTo(new[] { 2, 1 }));
                Assert.That(rows.Select(r => r.Place), Is.EqualTo(new[] { ClientCatalogPlace.DeployWizard, ClientCatalogPlace.Unused }));
            });
        }
    }
}
