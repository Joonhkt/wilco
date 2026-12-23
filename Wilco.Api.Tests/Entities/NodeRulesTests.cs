using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

/// <summary>Datacenters page and page of a node on the interface side: alerts per datacenter, VM counts, refresh, menu, links, validation.</summary>
[TestFixture]
public sealed class NodeRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("WebLinks_ShouldOpenTheActiveEntryPointEvenWhenTheMainUrlIsDown", WebLinks_ShouldOpenTheActiveEntryPointEvenWhenTheMainUrlIsDown),
            ("Alerts_WhenAPbsServerHasTheSameName_ShouldCountOnlyTheFindingsOfTheDatacenterBlock", Alerts_WhenAPbsServerHasTheSameName_ShouldCountOnlyTheFindingsOfTheDatacenterBlock),
            ("Attention_ShouldGiveTheMostSeriousPointOfANode", Attention_ShouldGiveTheMostSeriousPointOfANode),
            ("RefreshInterval_ShouldReadThePublicSettingAndAllowToTurnItOff", RefreshInterval_ShouldReadThePublicSettingAndAllowToTurnItOff),
            ("Console_ShouldOpenNoVncForAVmAndXtermForAContainer", Console_ShouldOpenNoVncForAVmAndXtermForAContainer),
            ("NodeShell_ShouldOpenTheShellOfTheNodeInProxmox", NodeShell_ShouldOpenTheShellOfTheNodeInProxmox),
            ("Guests_WhenTheNodeHasTemplates_ShouldGiveTheInventoryCountWhichLeavesThemOut", Guests_WhenTheNodeHasTemplates_ShouldGiveTheInventoryCountWhichLeavesThemOut),
            ("PrefetchesPlan_WhenReadFailedOrDatacenterPartlySeen_ShouldNotReadTheBlocks (true, true, false, false, true, true)", () => PrefetchesPlan_WhenReadFailedOrDatacenterPartlySeen_ShouldNotReadTheBlocks(true, true, false, false, true, true)),
            ("PrefetchesPlan_WhenReadFailedOrDatacenterPartlySeen_ShouldNotReadTheBlocks (true, false, true, false, true, true)", () => PrefetchesPlan_WhenReadFailedOrDatacenterPartlySeen_ShouldNotReadTheBlocks(true, false, true, false, true, true)),
            ("PrefetchesPlan_WhenReadFailedOrDatacenterPartlySeen_ShouldNotReadTheBlocks (true, false, false, false, true, false)", () => PrefetchesPlan_WhenReadFailedOrDatacenterPartlySeen_ShouldNotReadTheBlocks(true, false, false, false, true, false)),
            ("PrefetchesPlan_WhenReadFailedOrDatacenterPartlySeen_ShouldNotReadTheBlocks (false, true, false, false, true, false)", () => PrefetchesPlan_WhenReadFailedOrDatacenterPartlySeen_ShouldNotReadTheBlocks(false, true, false, false, true, false)),
            ("PrefetchesPlan_WhenReadFailedOrDatacenterPartlySeen_ShouldNotReadTheBlocks (true, true, false, true, true, false)", () => PrefetchesPlan_WhenReadFailedOrDatacenterPartlySeen_ShouldNotReadTheBlocks(true, true, false, true, true, false)),
            ("PrefetchesPlan_WhenReadFailedOrDatacenterPartlySeen_ShouldNotReadTheBlocks (true, false, true, true, true, false)", () => PrefetchesPlan_WhenReadFailedOrDatacenterPartlySeen_ShouldNotReadTheBlocks(true, false, true, true, true, false)),
            ("PrefetchesPlan_WhenReadFailedOrDatacenterPartlySeen_ShouldNotReadTheBlocks (true, true, false, false, false, false)", () => PrefetchesPlan_WhenReadFailedOrDatacenterPartlySeen_ShouldNotReadTheBlocks(true, true, false, false, false, false)),
            ("""NavPaths_ShouldMatchPatternsWithOneSegmentWildcard ("/datacenters/abc/vms/100", "/datacenters/*/vms/", true)""", () => NavPaths_ShouldMatchPatternsWithOneSegmentWildcard("/datacenters/abc/vms/100", "/datacenters/*/vms/", true)),
            ("""NavPaths_ShouldMatchPatternsWithOneSegmentWildcard ("/datacenters/abc/vms/100", "/Datacenters/*/VMS/", true)""", () => NavPaths_ShouldMatchPatternsWithOneSegmentWildcard("/datacenters/abc/vms/100", "/Datacenters/*/VMS/", true)),
            ("""NavPaths_ShouldMatchPatternsWithOneSegmentWildcard ("/datacenters/abc/nodes/pve1", "/datacenters/*/vms/", false)""", () => NavPaths_ShouldMatchPatternsWithOneSegmentWildcard("/datacenters/abc/nodes/pve1", "/datacenters/*/vms/", false)),
            ("""NavPaths_ShouldMatchPatternsWithOneSegmentWildcard ("/datacenters/abc", "/datacenters/*/vms/", false)""", () => NavPaths_ShouldMatchPatternsWithOneSegmentWildcard("/datacenters/abc", "/datacenters/*/vms/", false)),
            ("""NavPaths_ShouldMatchPatternsWithOneSegmentWildcard ("/datacenters//vms/100", "/datacenters/*/vms/", false)""", () => NavPaths_ShouldMatchPatternsWithOneSegmentWildcard("/datacenters//vms/100", "/datacenters/*/vms/", false)),
            ("""NavPaths_ShouldMatchPatternsWithOneSegmentWildcard ("/datacenters/abc/nodes/pve1", "/datacenters/", true)""", () => NavPaths_ShouldMatchPatternsWithOneSegmentWildcard("/datacenters/abc/nodes/pve1", "/datacenters/", true)),
            ("""Timeframe_ShouldOnlyAcceptProxmoxPeriods ("hour", true)""", () => Timeframe_ShouldOnlyAcceptProxmoxPeriods("hour", true)),
            ("""Timeframe_ShouldOnlyAcceptProxmoxPeriods ("week", true)""", () => Timeframe_ShouldOnlyAcceptProxmoxPeriods("week", true)),
            ("""Timeframe_ShouldOnlyAcceptProxmoxPeriods ("year", true)""", () => Timeframe_ShouldOnlyAcceptProxmoxPeriods("year", true)),
            ("""Timeframe_ShouldOnlyAcceptProxmoxPeriods ("decade", false)""", () => Timeframe_ShouldOnlyAcceptProxmoxPeriods("decade", false)),
            ("""Timeframe_ShouldOnlyAcceptProxmoxPeriods ("HOUR", false)""", () => Timeframe_ShouldOnlyAcceptProxmoxPeriods("HOUR", false)),
            ("Timeframe_ShouldOnlyAcceptProxmoxPeriods (null, false)", () => Timeframe_ShouldOnlyAcceptProxmoxPeriods(null, false)),
            ("""Name_ShouldOnlyAcceptHostNames ("pve-node-01", true)""", () => Name_ShouldOnlyAcceptHostNames("pve-node-01", true)),
            ("""Name_ShouldOnlyAcceptHostNames ("pve1.example.local", true)""", () => Name_ShouldOnlyAcceptHostNames("pve1.example.local", true)),
            ("""Name_ShouldOnlyAcceptHostNames ("../etc", false)""", () => Name_ShouldOnlyAcceptHostNames("../etc", false)),
            ("""Name_ShouldOnlyAcceptHostNames ("pve1/qemu", false)""", () => Name_ShouldOnlyAcceptHostNames("pve1/qemu", false)),
            ("""Name_ShouldOnlyAcceptHostNames ("", false)""", () => Name_ShouldOnlyAcceptHostNames("", false)));

        void WebLinks_ShouldOpenTheActiveEntryPointEvenWhenTheMainUrlIsDown()
        {
            var dc = new DatacenterDto
            {
                Id = "dc", Name = "Paris", ApiUrl = "https://pve1.example.local:8006", TokenId = "t", FallbackUrls = ["https://pve2.example.local:8006"],
                EntryPoints =
                [
                    new EntryPointStatusDto { Url = "https://pve1.example.local:8006", DownSince = DateTimeOffset.UnixEpoch },
                    new EntryPointStatusDto { Url = "https://pve2.example.local:8006", Active = true }
                ]
            };

            Assert.Multiple(() =>
            {
                Assert.That(WebLinks.Ui(dc), Is.EqualTo("https://pve2.example.local:8006"));
                Assert.That(WebLinks.Root(dc), Is.EqualTo("https://pve2.example.local:8006/"));
                Assert.That(WebLinks.Node(dc, "pve3"), Is.EqualTo("https://pve2.example.local:8006/#v1:0:=node%2Fpve3"));
                Assert.That(WebLinks.Guest(dc, GuestType.Lxc, 200), Is.EqualTo("https://pve2.example.local:8006/#v1:0:=lxc%2F200"));
                Assert.That(WebLinks.NodeDirect(dc, "10.0.0.13"), Is.EqualTo("https://10.0.0.13:8006/"));
                Assert.That(WebLinks.Ui(dc with { EntryPoints = [] }), Is.EqualTo("https://pve1.example.local:8006"), "état inconnu : l'URL principale");
            });
        }

        void Alerts_WhenAPbsServerHasTheSameName_ShouldCountOnlyTheFindingsOfTheDatacenterBlock()
        {
            HealthFindingDto Finding(HealthSeverity severity, string? datacenter) =>
                new() { Severity = severity, Category = "Nœud", Title = "t", DatacenterName = datacenter };
            HealthSectionDto Section(HealthSectionKind kind, string id, params HealthFindingDto[] findings) =>
                new() { Kind = kind, Id = id, Name = "Paris DC1", Findings = findings };

            var alerts = NodeRules.Alerts(
            [
                Section(HealthSectionKind.Datacenter, "dc1", Finding(HealthSeverity.Critical, "Paris DC1"), Finding(HealthSeverity.Warning, "Paris DC1"),
                    Finding(HealthSeverity.Warning, "Paris DC1"), Finding(HealthSeverity.Info, "Paris DC1")),
                Section(HealthSectionKind.Pbs, "pbs1", Finding(HealthSeverity.Critical, "Paris DC1"), Finding(HealthSeverity.Warning, "Paris DC1")),
                Section(HealthSectionKind.Datacenter, "dc2", Finding(HealthSeverity.Critical, "Lyon Lab"))
            ], "dc1");

            Assert.That(alerts, Is.EqualTo((1, 2, 1)));
        }

        void Attention_ShouldGiveTheMostSeriousPointOfANode()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeRules.Attention(Node() with { Summary = Node().Summary with { Status = "offline" }, RebootRequired = true }),
                    Is.EqualTo(HealthSeverity.Critical));
                Assert.That(NodeRules.Attention(Node() with { RebootRequired = true, PendingUpdates = 4 }), Is.EqualTo(HealthSeverity.Warning));
                Assert.That(NodeRules.Attention(Node() with { LrmState = "maintenance" }), Is.EqualTo(HealthSeverity.Warning));
                Assert.That(NodeRules.Attention(Node() with { PendingUpdates = 4 }), Is.EqualTo(HealthSeverity.Info));
                Assert.That(NodeRules.Attention(Node() with { PendingUpdates = 0 }), Is.Null);
            });
        }

        void RefreshInterval_ShouldReadThePublicSettingAndAllowToTurnItOff()
        {
            var key = NoeudsSettings.ListRefreshSeconds.Key;
            Assert.Multiple(() =>
            {
                Assert.That(NodeRules.RefreshInterval(null), Is.EqualTo(TimeSpan.FromSeconds(30)), "défaut du paramètre");
                Assert.That(NodeRules.RefreshInterval(new Dictionary<string, string> { [key] = "45" }), Is.EqualTo(TimeSpan.FromSeconds(45)));
                Assert.That(NodeRules.RefreshInterval(new Dictionary<string, string> { [key] = "0" }), Is.Null);
                Assert.That(NodeRules.RefreshInterval(new Dictionary<string, string> { [key] = "abc" }), Is.EqualTo(TimeSpan.FromSeconds(30)));
                Assert.That(NodeRules.RefreshInterval(new Dictionary<string, string> { [key] = "99999" }), Is.EqualTo(TimeSpan.FromSeconds(600)), "borné au maximum");
            });
        }

        void Console_ShouldOpenNoVncForAVmAndXtermForAContainer()
        {
            Assert.Multiple(() =>
            {
                Assert.That(WebLinks.Console("https://pve2:8006/", GuestType.Qemu, 100, "dev sql", "pve-node-01"),
                    Is.EqualTo("https://pve2:8006/?console=kvm&novnc=1&vmid=100&vmname=dev%20sql&node=pve-node-01&resize=off&cmd="));
                Assert.That(WebLinks.Console("https://pve2:8006", GuestType.Lxc, 200, "dns", "pve-node-02"), Does.Contain("console=lxc&xtermjs=1&vmid=200"));
            });
        }

        void NodeShell_ShouldOpenTheShellOfTheNodeInProxmox() =>
            Assert.That(WebLinks.NodeShell("https://pve2:8006/", "pve node"),
                Is.EqualTo("https://pve2:8006/?console=shell&xtermjs=1&vmid=0&vmname=&node=pve%20node&cmd="));

        void Guests_WhenTheNodeHasTemplates_ShouldGiveTheInventoryCountWhichLeavesThemOut() =>
            Assert.That(NodeRules.Guests(Node() with { Templates = 3 }), Is.EqualTo((4, 10)), "modèles déjà hors du compte : pas retirés deux fois");

        void PrefetchesPlan_WhenReadFailedOrDatacenterPartlySeen_ShouldNotReadTheBlocks(bool onPlan, bool first, bool manual, bool failed,
        bool readsWholeDatacenter, bool expected) =>
            Assert.That(NodeRules.PrefetchesPlan(onPlan, first, manual, failed, readsWholeDatacenter), Is.EqualTo(expected));

        void NavPaths_ShouldMatchPatternsWithOneSegmentWildcard(string path, string pattern, bool expected) =>
            Assert.That(NavPaths.StartsWith(path, pattern), Is.EqualTo(expected));

        void Timeframe_ShouldOnlyAcceptProxmoxPeriods(string? timeframe, bool valid) =>
            Assert.That(NodeValidator.Timeframe(timeframe) is null, Is.EqualTo(valid));

        void Name_ShouldOnlyAcceptHostNames(string node, bool valid) => Assert.That(NodeValidator.Name(node) is null, Is.EqualTo(valid));
    }

    private static NodeOverviewDto Node() => new()
    {
        Summary = new NodeSummary { DatacenterId = "dc", DatacenterName = "DC", Name = "pve1", Status = "online", GuestCount = 10, RunningGuestCount = 4 }
    };
}
