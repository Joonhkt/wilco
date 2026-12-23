using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ToolChoiceHintsTests
{
    private const long Gib = 1024L * 1024 * 1024;

    private static StorageSummary Storage(string node, long used, long total, bool shared = false, string type = "rbd") =>
        new() { DatacenterId = "dc1", Storage = "ceph-vm", Node = node, Type = type, Shared = shared, Used = used, Total = total };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("TargetRefusal_WhenGuestsComeFromSeveralNodes_ShouldAcceptEachOnlineNode", TargetRefusal_WhenGuestsComeFromSeveralNodes_ShouldAcceptEachOnlineNode),
            ("Maintenance_WhenTheServerRunsGuestsAndSomeAwaitTheirReturn_ShouldGiveRunningRamAndPending", Maintenance_WhenTheServerRunsGuestsAndSomeAwaitTheirReturn_ShouldGiveRunningRamAndPending),
            ("Maintenance_WhenTheServerIsOfflineInHaMaintenanceAndUnderMaintenance_ShouldSayItWithoutRunningGuests", Maintenance_WhenTheServerIsOfflineInHaMaintenanceAndUnderMaintenance_ShouldSayItWithoutRunningGuests),
            ("Target_WhenTheStorageIsShared_ShouldGiveTypeSharedAndFreeSpace", Target_WhenTheStorageIsShared_ShouldGiveTypeSharedAndFreeSpace),
            ("Target_WhenTheStorageIsLocal_ShouldGiveTheSmallestFreeSpace", Target_WhenTheStorageIsLocal_ShouldGiveTheSmallestFreeSpace),
            ("Evacuate_WhenTheNodeCarriesGuests_ShouldGiveRunningOverTotalAndRam", Evacuate_WhenTheNodeCarriesGuests_ShouldGiveRunningOverTotalAndRam),
            ("Evacuate_WhenTheNodeIsEmptyAndInHaMaintenance_ShouldSaySo", Evacuate_WhenTheNodeIsEmptyAndInHaMaintenance_ShouldSaySo),
            ("Return_WhenGuestsAwaitTheirReturn_ShouldCountThem", Return_WhenGuestsAwaitTheirReturn_ShouldCountThem),
            ("Return_WhenNothingAwaitsAndTheNodeIsOffline_ShouldSayBoth", Return_WhenNothingAwaitsAndTheNodeIsOffline_ShouldSayBoth),
            ("Source_WhenAStorageCarriesDisks_ShouldCountDisksAndGuests", Source_WhenAStorageCarriesDisks_ShouldCountDisksAndGuests),
            ("Target_WhenTheSizeIsUnknown_ShouldNotTellTheFreeSpace", Target_WhenTheSizeIsUnknown_ShouldNotTellTheFreeSpace),
            ("Datacenter_WhenProductionWithADescription_ShouldGiveBoth", Datacenter_WhenProductionWithADescription_ShouldGiveBoth),
            ("Datacenter_WhenTestWithoutDescription_ShouldGiveTheProtectionOnly", Datacenter_WhenTestWithoutDescription_ShouldGiveTheProtectionOnly),
            ("TargetRefusal_WhenTheNodeIsOffline_ShouldSaySo", TargetRefusal_WhenTheNodeIsOffline_ShouldSaySo),
            ("TargetRefusal_WhenAllGuestsAreAlreadyOnTheNode_ShouldRefuseIt", TargetRefusal_WhenAllGuestsAreAlreadyOnTheNode_ShouldRefuseIt),
            ("Join_WhenSomePartsAreEmpty_ShouldSkipThem", Join_WhenSomePartsAreEmpty_ShouldSkipThem));

        void TargetRefusal_WhenGuestsComeFromSeveralNodes_ShouldAcceptEachOnlineNode()
        {
            Assert.That(ToolChoiceHints.TargetRefusal("pve-01", online: true, ["pve-01", "pve-02"]), Is.Null);
            Assert.That(ToolChoiceHints.TargetRefusal("pve-03", online: true, ["pve-01"]), Is.Null);
        }

        void Maintenance_WhenTheServerRunsGuestsAndSomeAwaitTheirReturn_ShouldGiveRunningRamAndPending()
        {
            var node = new NodeMaintenanceStatusDto { Node = "pve-paris-03", Online = true, Running = 12, MemUsed = 58 * Gib, MemTotal = 100 * Gib, PendingReturn = 3 };

            Assert.That(ToolChoiceHints.Maintenance(node), Is.EqualTo("12 VM en marche · RAM 58 % · 3 VM évacuées"));
            var now = new DateTimeOffset(2026, 11, 2, 12, 0, 0, TimeSpan.Zero);
            Assert.That(ToolChoiceHints.Evacuated(1, now.AddDays(-1), now), Is.EqualTo("1 VM évacuée hier"));
            Assert.That(ToolChoiceHints.Evacuated(3, now.AddDays(-4), now), Is.EqualTo("3 VM évacuées il y a 4 jours"));
        }

        void Maintenance_WhenTheServerIsOfflineInHaMaintenanceAndUnderMaintenance_ShouldSayItWithoutRunningGuests()
        {
            var node = new NodeMaintenanceStatusDto { Node = "n", Online = false, MemTotal = 100 * Gib, HaMaintenance = true, ActiveJobId = "job" };

            Assert.That(ToolChoiceHints.Maintenance(node), Is.EqualTo("hors ligne · maintenance HA · maintenance en cours"));
        }

        void Target_WhenTheStorageIsShared_ShouldGiveTypeSharedAndFreeSpace()
        {
            var hint = ToolChoiceHints.Target([Storage("pve-node-01", 2 * Gib, 10 * Gib, shared: true), Storage("pve-node-02", 2 * Gib, 10 * Gib, shared: true)]);

            Assert.That(hint, Is.EqualTo("rbd · partagé · 8,0 Go libres"));
        }

        void Target_WhenTheStorageIsLocal_ShouldGiveTheSmallestFreeSpace()
        {
            var hint = ToolChoiceHints.Target([Storage("pve-node-01", 1 * Gib, 10 * Gib, type: "lvmthin"), Storage("pve-node-02", 7 * Gib, 10 * Gib, type: "lvmthin")]);

            Assert.That(hint, Is.EqualTo("lvmthin · 3,0 Go libres"));
        }

        void Evacuate_WhenTheNodeCarriesGuests_ShouldGiveRunningOverTotalAndRam()
        {
            Assert.That(ToolChoiceHints.Evacuate(9, 12, 63 * Gib, 100 * Gib, haMaintenance: false), Is.EqualTo("9 VM en marche sur 12 · RAM 63 %"));
        }

        void Evacuate_WhenTheNodeIsEmptyAndInHaMaintenance_ShouldSaySo()
        {
            Assert.That(ToolChoiceHints.Evacuate(0, 0, 0, 0, haMaintenance: true), Is.EqualTo("aucune VM · maintenance HA"));
        }

        void Return_WhenGuestsAwaitTheirReturn_ShouldCountThem()
        {
            Assert.That(ToolChoiceHints.Return(3, online: true, haMaintenance: false), Is.EqualTo("3 VM à récupérer"));
        }

        void Return_WhenNothingAwaitsAndTheNodeIsOffline_ShouldSayBoth()
        {
            Assert.That(ToolChoiceHints.Return(0, online: false, haMaintenance: true), Is.EqualTo("rien à récupérer · hors ligne · maintenance HA"));
        }

        void Source_WhenAStorageCarriesDisks_ShouldCountDisksAndGuests()
        {
            Assert.That(ToolChoiceHints.Source(8, 5), Is.EqualTo("Disques : 8 sur 5 VM"));
        }

        void Target_WhenTheSizeIsUnknown_ShouldNotTellTheFreeSpace()
        {
            Assert.That(ToolChoiceHints.Target([Storage("pve-node-01", 0, 0, type: "nfs")]), Is.EqualTo("nfs"));
        }

        void Datacenter_WhenProductionWithADescription_ShouldGiveBoth()
        {
            Assert.That(ToolChoiceHints.Datacenter(DatacenterProtection.Production, "Lyon"), Is.EqualTo("production · Lyon"));
        }

        void Datacenter_WhenTestWithoutDescription_ShouldGiveTheProtectionOnly()
        {
            Assert.That(ToolChoiceHints.Datacenter(DatacenterProtection.Test, null), Is.EqualTo("test"));
        }

        void TargetRefusal_WhenTheNodeIsOffline_ShouldSaySo()
        {
            Assert.That(ToolChoiceHints.TargetRefusal("pve-02", online: false, ["pve-01"]), Is.EqualTo("pve-02 est hors ligne : rien ne peut y être lancé."));
        }

        void TargetRefusal_WhenAllGuestsAreAlreadyOnTheNode_ShouldRefuseIt()
        {
            Assert.That(ToolChoiceHints.TargetRefusal("pve-01", online: true, ["pve-01"]), Is.EqualTo("Toutes les VM cochées sont déjà sur pve-01."));
        }

        void Join_WhenSomePartsAreEmpty_ShouldSkipThem()
        {
            Assert.That(ToolChoiceHints.Join("a", null, "", "b"), Is.EqualTo("a · b"));
        }
    }
}
