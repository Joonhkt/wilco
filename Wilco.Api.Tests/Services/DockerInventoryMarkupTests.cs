namespace Wilco.Api.Tests.Services;

/// <summary>Docker, LXC, Inventory: interface behaviors checked in the sources.</summary>
[TestFixture]
public sealed class DockerInventoryMarkupTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("InventoryMigrate_ShouldCarryTemplatesLikeStoppedVms", InventoryMigrate_ShouldCarryTemplatesLikeStoppedVms),
            ("PbsRestoreCopy_WhenTheOriginalExists_ShouldGreyStartAfterAndNeverSendIt", PbsRestoreCopy_WhenTheOriginalExists_ShouldGreyStartAfterAndNeverSendIt));

        void InventoryMigrate_ShouldCarryTemplatesLikeStoppedVms() =>
            Assert.Multiple(() =>
            {
                var markup = Source("Wilco.Web", "Pages", "Vms", "VmInventory.razor");
                Assert.That(markup, Does.Contain("SplitLocked(guests)"), "un modèle coché part avec les autres, hors ligne");
                Assert.That(markup, Does.Contain("MigrateDisabled=\"@migrateOff\""));
                Assert.That(markup, Does.Not.Contain("il ne migre pas"), "« Migrer » n'est plus refusé à un modèle");
            });

        void PbsRestoreCopy_WhenTheOriginalExists_ShouldGreyStartAfterAndNeverSendIt() =>
            Assert.Multiple(() =>
            {
                var markup = Source("Wilco.Web", "Pages", "Pbs", "PbsRestoreDialog.razor");
                Assert.That(markup, Does.Contain("Disabled=\"@(StartRefusal is not null)\" DisabledReason=\"@StartRefusal\""), "carré grisé, avec la raison");
                Assert.That(markup, Does.Contain("NewVmId = NewVmId, StartAfter = StartAfter && !Live,"), "jamais envoyée cochée pour une copie à côté de l'originale");
                Assert.That(Source("Wilco.Api", "Services", "PbsRestoreService.cs"), Does.Contain("PbsRestoreRules.StartAfterRefusal(origin, request.LinkDown && keylessPlan is null)"), "l'API revalide (cartes branchées ; sans clé, jamais débranchées)");
            });
    }

    private static string Source(params string[] parts)
    {
        for (var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Wilco.slnx")))
            {
                // A page whose code is in ".razor.cs" is read with it (markup then code).
                var file = Path.Combine([dir.FullName, .. parts]);
                return ReadSource(file);
            }
        }

        Assert.Fail("Racine du dépôt introuvable au-dessus du dossier des tests.");
        return "";
    }
}
