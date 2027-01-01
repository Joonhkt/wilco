using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Links to the application's pages: page of a node and inventory limited to its VMs.</summary>
[TestFixture]
public sealed class AppLinksTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("DatacenterLinks_WhenTheNameIsUnknown_ShouldCarryTheEscapedId", DatacenterLinks_WhenTheNameIsUnknown_ShouldCarryTheEscapedId),
            ("GuestAndPbs_ShouldLeadToTheGuestAndServerPages", GuestAndPbs_ShouldLeadToTheGuestAndServerPages),
            ("Node_ShouldLeadToTheNodePageAtTheRequestedTab", Node_ShouldLeadToTheNodePageAtTheRequestedTab),
            ("Datacenter_WhenTabIsGiven_ShouldPutTheTabAndTheFailedFilterInTheAddress", Datacenter_WhenTabIsGiven_ShouldPutTheTabAndTheFailedFilterInTheAddress),
            ("DatacenterTab_WhenStorageIsWrittenInAnyOfTheThreeNames_ShouldGiveStorages", DatacenterTab_WhenStorageIsWrittenInAnyOfTheThreeNames_ShouldGiveStorages),
            ("Ceph_WhenLinked_ShouldBeATabOfTheDatacenterSheet", Ceph_WhenLinked_ShouldBeATabOfTheDatacenterSheet),
            ("NodeInventory_ShouldFilterTheInventoryOnTheNode", NodeInventory_ShouldFilterTheInventoryOnTheNode),
            ("TagInventory_ShouldFilterTheInventoryOnTheTag", TagInventory_ShouldFilterTheInventoryOnTheTag),
            ("Datacenter_ShouldLeadToTheDatacenterPage", Datacenter_ShouldLeadToTheDatacenterPage),
            ("CephHome_WhenNoneOrSeveral_ShouldBeNull", CephHome_WhenNoneOrSeveral_ShouldBeNull),
            ("""SpaceHome_WhenSpaceIsKnownOrMissing_ShouldLeadToItsHomePage ("Labo", "/lab")""", () => SpaceHome_WhenSpaceIsKnownOrMissing_ShouldLeadToItsHomePage("Labo", "/lab")),
            ("""SpaceHome_WhenSpaceIsKnownOrMissing_ShouldLeadToItsHomePage ("Clients", "/clients")""", () => SpaceHome_WhenSpaceIsKnownOrMissing_ShouldLeadToItsHomePage("Clients", "/clients")),
            ("""SpaceHome_WhenSpaceIsKnownOrMissing_ShouldLeadToItsHomePage ("Infrastructure", "/")""", () => SpaceHome_WhenSpaceIsKnownOrMissing_ShouldLeadToItsHomePage("Infrastructure", "/")),
            ("""SpaceHome_WhenSpaceIsKnownOrMissing_ShouldLeadToItsHomePage (null, "/")""", () => SpaceHome_WhenSpaceIsKnownOrMissing_ShouldLeadToItsHomePage(null, "/")),
            ("Network_ShouldLeadToTheNetworkReportOfTheDatacenter", Network_ShouldLeadToTheNetworkReportOfTheDatacenter),
            ("CephHome_WhenOneDatacenterHasCeph_ShouldOpenItsCephPage", CephHome_WhenOneDatacenterHasCeph_ShouldOpenItsCephPage),
            ("""JobsOfTool_ShouldFilterOnTheToolWhenThereIsOne (null, "/tasks?tab=jobs")""", () => JobsOfTool_ShouldFilterOnTheToolWhenThereIsOne(null, "/tasks?tab=jobs")),
            ("""JobsOfTool_ShouldFilterOnTheToolWhenThereIsOne ("", "/tasks?tab=jobs")""", () => JobsOfTool_ShouldFilterOnTheToolWhenThereIsOne("", "/tasks?tab=jobs")),
            ("""JobsOfTool_ShouldFilterOnTheToolWhenThereIsOne ("evacuate", "/tasks?tab=jobs&tool=evacuate")""", () => JobsOfTool_ShouldFilterOnTheToolWhenThereIsOne("evacuate", "/tasks?tab=jobs&tool=evacuate")));

        void DatacenterTab_WhenStorageIsWrittenInAnyOfTheThreeNames_ShouldGiveStorages() =>
            Assert.Multiple(() =>
            {
                Assert.That(new[] { "storages", "storage", "stockage", "Stockage" }.Select(AppLinks.DatacenterTab), Is.All.EqualTo("storages"));
                Assert.That(AppLinks.DatacenterTab("ha"), Is.EqualTo("ha"));
                Assert.That(AppLinks.DatacenterTab(null), Is.Null);
            });

        void DatacenterLinks_WhenTheNameIsUnknown_ShouldCarryTheEscapedId() =>
            Assert.Multiple(() =>
            {
                Assert.That(AppLinks.Dc("dc 1"), Is.EqualTo("dc%201"));
                Assert.That(AppLinks.Health("dc-1"), Is.EqualTo("/health?dc=dc-1"));
                Assert.That(AppLinks.Health(), Is.EqualTo("/health"));
                Assert.That(AppLinks.Pra("dc-1"), Is.EqualTo("/reports/pra?dc=dc-1"));
                Assert.That(AppLinks.ServicesReading("dc-1"), Is.EqualTo("/reports/services?view=reading&dc=dc-1"));
                Assert.That(AppLinks.ArmingRequest("dc-1", 12), Is.EqualTo("/arming/dc-1/12"));
                Assert.That(AppLinks.Guest("dc-1", 104, "backups"), Is.EqualTo("/datacenters/dc-1/vms/104?tab=backups"));
                Assert.That(AppLinks.GuestFlaw("dc-1", 104, "pkg:libc++"), Is.EqualTo("/datacenters/dc-1/vms/104?tab=software&flaw=pkg%3Alibc%2B%2B"));
                Assert.That(AppLinks.BackupPlanner("dc-1"), Is.EqualTo("/tools/backup-planner?dc=dc-1"));
            });

        void GuestAndPbs_ShouldLeadToTheGuestAndServerPages() =>
            Assert.Multiple(() =>
            {
                Assert.That(AppLinks.Guest("dc-1", 110), Is.EqualTo("/datacenters/dc-1/vms/110"));
                Assert.That(AppLinks.Pbs("pbs-1"), Is.EqualTo("/pbs/pbs-1"));
                Assert.That(AppLinks.Pbs("pbs 1", "backups 2"), Is.EqualTo("/pbs/pbs%201?store=backups%202"), "segments échappés");
                Assert.That(AppLinks.PbsGroup("pbs-1", "backups", "vm/5000", "pve-paris"),
                    Is.EqualTo("/pbs/pbs-1?store=backups&tab=content&q=vm%2F5000%20pve-paris"), "contenu filtré sur le groupe de la VM");
            });

        void Node_ShouldLeadToTheNodePageAtTheRequestedTab() =>
            Assert.Multiple(() =>
            {
                Assert.That(AppLinks.Node("dc-1", "pve-node-01"), Is.EqualTo("/datacenters/dc-1/nodes/pve-node-01"));
                Assert.That(AppLinks.Node("dc-1", "pve-node-01", "updates"), Is.EqualTo("/datacenters/dc-1/nodes/pve-node-01?tab=updates"));
                Assert.That(AppLinks.Node("dc 1", "pve/1"), Is.EqualTo("/datacenters/dc%201/nodes/pve%2F1"), "segments échappés");
            });

        void Datacenter_WhenTabIsGiven_ShouldPutTheTabAndTheFailedFilterInTheAddress() =>
            Assert.Multiple(() =>
            {
                Assert.That(AppLinks.Datacenter("dc-1", null), Is.EqualTo("/datacenters/dc-1"), "vue d'ensemble : pas d'onglet");
                Assert.That(AppLinks.Datacenter("dc-1", "ha"), Is.EqualTo("/datacenters/dc-1?tab=ha"));
                Assert.That(AppLinks.Datacenter("dc-1", "tasks", failedOnly: true), Is.EqualTo("/datacenters/dc-1?tab=tasks&state=error"));
            });

        void Ceph_WhenLinked_ShouldBeATabOfTheDatacenterSheet() =>
            Assert.Multiple(() =>
            {
                Assert.That(AppLinks.Ceph("dc-1"), Is.EqualTo("/datacenters/dc-1?tab=ceph"));
                Assert.That(AppLinks.Ceph("dc/1"), Is.EqualTo("/datacenters/dc%2F1?tab=ceph"), "segment échappé");
                Assert.That(AppLinks.Sdn("dc-1"), Is.EqualTo("/datacenters/dc-1?tab=sdn"));
                Assert.That(AppLinks.CephAction("dc-1", AppLinks.CephPauseAction), Is.EqualTo("/datacenters/dc-1?tab=ceph&action=pause"), "geste ouvert à l'arrivée");
                Assert.That(AppLinks.CephAction("dc/1", AppLinks.CephPoolsAction), Is.EqualTo("/datacenters/dc%2F1?tab=ceph&action=pools"));
            });

        void NodeInventory_ShouldFilterTheInventoryOnTheNode() =>
            Assert.Multiple(() =>
            {
                Assert.That(AppLinks.NodeInventory("dc-1", "pve-node-01"), Is.EqualTo("/inventory?dc=dc-1&node=pve-node-01"));
                Assert.That(AppLinks.NodeInventory("dc-1", "pve-node-01", AppLinks.SortCpu), Is.EqualTo("/inventory?dc=dc-1&node=pve-node-01&sort=cpu"));
            });

        void TagInventory_ShouldFilterTheInventoryOnTheTag() =>
            Assert.Multiple(() =>
            {
                Assert.That(AppLinks.TagInventory("dc-1", "citadel"), Is.EqualTo("/inventory?dc=dc-1&tag=citadel"));
                Assert.That(InventoryLinkRules.ListOf("citadel"), Is.EquivalentTo(new[] { "citadel" }), "relu par l'inventaire");
            });

        void Datacenter_ShouldLeadToTheDatacenterPage() =>
            Assert.Multiple(() =>
            {
                Assert.That(AppLinks.Datacenter("dc-1"), Is.EqualTo("/datacenters/dc-1"));
                Assert.That(AppLinks.Datacenter("dc 1"), Is.EqualTo("/datacenters/dc%201"), "segment échappé");
            });

        void CephHome_WhenNoneOrSeveral_ShouldBeNull() =>
            Assert.Multiple(() =>
            {
                Assert.That(AppLinks.CephHome([]), Is.Null);
                Assert.That(AppLinks.CephHome(["dc1", "dc2"]), Is.Null);
            });

        void SpaceHome_WhenSpaceIsKnownOrMissing_ShouldLeadToItsHomePage(string? space, string expected) =>
            Assert.That(AppLinks.SpaceHome(space), Is.EqualTo(expected));

        void Network_ShouldLeadToTheNetworkReportOfTheDatacenter() =>
            Assert.That(AppLinks.Network("dc 1"), Is.EqualTo("/reports/network?dc=dc%201"));

        void CephHome_WhenOneDatacenterHasCeph_ShouldOpenItsCephPage() =>
            Assert.That(AppLinks.CephHome(["dc1", "dc1"]), Is.EqualTo(AppLinks.Ceph("dc1")));

        void JobsOfTool_ShouldFilterOnTheToolWhenThereIsOne(string? toolId, string expected) =>
            Assert.That(AppLinks.JobsOfTool(toolId), Is.EqualTo(expected));
    }
}
