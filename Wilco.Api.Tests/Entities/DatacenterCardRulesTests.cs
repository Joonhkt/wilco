using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Datacenters page on the interface side: overall summary, critical points, state of the node bricks, rings, roofs, card footers.</summary>
[TestFixture]
public sealed class DatacenterCardRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Summarize_WhenADatacenterIsUnreachable_ShouldCountOnlyTheReachableOnesAndNameOfflineNodes", Summarize_WhenADatacenterIsUnreachable_ShouldCountOnlyTheReachableOnesAndNameOfflineNodes),
            ("Host_ShouldKeepTheHostAndAnUnusualPort", Host_ShouldKeepTheHostAndAnUnusualPort),
            ("BrickState_ShouldFollowTheAttentionRulesOfTheHostsTable", BrickState_ShouldFollowTheAttentionRulesOfTheHostsTable),
            ("NotCounted_WhenADatacenterIsUnreachable_ShouldNameItNextToTheHomeTotals", NotCounted_WhenADatacenterIsUnreachable_ShouldNameItNextToTheHomeTotals),
            ("Ordered_WhenNamesAndNumbersDisagree_ShouldFollowTheNumbers", Ordered_WhenNamesAndNumbersDisagree_ShouldFollowTheNumbers),
            ("Summarize_WhenNoDatacenter_ShouldBeEmpty", Summarize_WhenNoDatacenter_ShouldBeEmpty),
            ("Worst_ShouldGiveTheMostSeriousSeverity (2, 1, HealthSeverity.Critical)", () => Worst_ShouldGiveTheMostSeriousSeverity(2, 1, HealthSeverity.Critical)),
            ("Worst_ShouldGiveTheMostSeriousSeverity (1, 0, HealthSeverity.Critical)", () => Worst_ShouldGiveTheMostSeriousSeverity(1, 0, HealthSeverity.Critical)),
            ("Worst_ShouldGiveTheMostSeriousSeverity (0, 3, HealthSeverity.Warning)", () => Worst_ShouldGiveTheMostSeriousSeverity(0, 3, HealthSeverity.Warning)),
            ("Worst_ShouldGiveTheMostSeriousSeverity (0, 0, null)", () => Worst_ShouldGiveTheMostSeriousSeverity(0, 0, null)),
            ("LrmWorthShowing_WhenTheAgentIsNotActiveNorIdle_ShouldBeTrue (null, false)", () => LrmWorthShowing_WhenTheAgentIsNotActiveNorIdle_ShouldBeTrue(null, false)),
            ("""LrmWorthShowing_WhenTheAgentIsNotActiveNorIdle_ShouldBeTrue ("active", false)""", () => LrmWorthShowing_WhenTheAgentIsNotActiveNorIdle_ShouldBeTrue("active", false)),
            ("""LrmWorthShowing_WhenTheAgentIsNotActiveNorIdle_ShouldBeTrue ("idle", false)""", () => LrmWorthShowing_WhenTheAgentIsNotActiveNorIdle_ShouldBeTrue("idle", false)),
            ("""LrmWorthShowing_WhenTheAgentIsNotActiveNorIdle_ShouldBeTrue ("maintenance", true)""", () => LrmWorthShowing_WhenTheAgentIsNotActiveNorIdle_ShouldBeTrue("maintenance", true)),
            ("""LrmWorthShowing_WhenTheAgentIsNotActiveNorIdle_ShouldBeTrue ("lost_agent_lock", true)""", () => LrmWorthShowing_WhenTheAgentIsNotActiveNorIdle_ShouldBeTrue("lost_agent_lock", true)),
            ("""RingDash_ShouldDrawTheFilledPartOnACircumferenceOfAHundred (0.383, "38 100")""", () => RingDash_ShouldDrawTheFilledPartOnACircumferenceOfAHundred(0.383, "38 100")),
            ("""RingDash_ShouldDrawTheFilledPartOnACircumferenceOfAHundred (0, "0 100")""", () => RingDash_ShouldDrawTheFilledPartOnACircumferenceOfAHundred(0, "0 100")),
            ("""RingDash_ShouldDrawTheFilledPartOnACircumferenceOfAHundred (1.4, "100 100")""", () => RingDash_ShouldDrawTheFilledPartOnACircumferenceOfAHundred(1.4, "100 100")),
            ("""RingDash_ShouldDrawTheFilledPartOnACircumferenceOfAHundred (-0.2, "0 100")""", () => RingDash_ShouldDrawTheFilledPartOnACircumferenceOfAHundred(-0.2, "0 100")),
            ("""RingDash_ShouldDrawTheFilledPartOnACircumferenceOfAHundred (double.NaN, "0 100")""", () => RingDash_ShouldDrawTheFilledPartOnACircumferenceOfAHundred(double.NaN, "0 100")),
            ("""RingValue_ShouldRoundToAWholePercent (0.383, "38")""", () => RingValue_ShouldRoundToAWholePercent(0.383, "38")),
            ("""RingValue_ShouldRoundToAWholePercent (0.875, "88")""", () => RingValue_ShouldRoundToAWholePercent(0.875, "88")),
            ("""RingValue_ShouldRoundToAWholePercent (1.2, "100")""", () => RingValue_ShouldRoundToAWholePercent(1.2, "100")),
            ("""RingValue_ShouldRoundToAWholePercent (double.NaN, "0")""", () => RingValue_ShouldRoundToAWholePercent(double.NaN, "0")),
            ("RoofTone_ShouldTakeTheThreeTonesInTurn (0, 1)", () => RoofTone_ShouldTakeTheThreeTonesInTurn(0, 1)),
            ("RoofTone_ShouldTakeTheThreeTonesInTurn (1, 2)", () => RoofTone_ShouldTakeTheThreeTonesInTurn(1, 2)),
            ("RoofTone_ShouldTakeTheThreeTonesInTurn (2, 3)", () => RoofTone_ShouldTakeTheThreeTonesInTurn(2, 3)),
            ("RoofTone_ShouldTakeTheThreeTonesInTurn (3, 1)", () => RoofTone_ShouldTakeTheThreeTonesInTurn(3, 1)),
            ("RoofTone_ShouldTakeTheThreeTonesInTurn (7, 2)", () => RoofTone_ShouldTakeTheThreeTonesInTurn(7, 2)));

        void Summarize_WhenADatacenterIsUnreachable_ShouldCountOnlyTheReachableOnesAndNameOfflineNodes()
        {
            var paris = Datacenter("Paris DC1", reachable: true, new ResourceTotals { NodesOnline = 2, NodesTotal = 3, GuestsRunning = 40, GuestsTotal = 48 },
                Node("pve-paris-01", "online"), Node("pve-paris-02", "offline"), Node("pve-paris-03", "online"));
            var lyon = Datacenter("Lyon Lab", reachable: true, new ResourceTotals { NodesOnline = 1, NodesTotal = 1, GuestsRunning = 9, GuestsTotal = 15 },
                Node("pve-lyon-01", "online"));
            var metz = Datacenter("Metz", reachable: false, new ResourceTotals { NodesOnline = 9, NodesTotal = 9, GuestsRunning = 99, GuestsTotal = 99 });

            var summary = DatacenterCardRules.Summarize([paris, lyon, metz]);

            Assert.Multiple(() =>
            {
                Assert.That((summary.NodesOnline, summary.NodesTotal), Is.EqualTo((3, 4)));
                Assert.That((summary.GuestsRunning, summary.GuestsTotal), Is.EqualTo((49, 63)));
                Assert.That(summary.OfflineNodes, Is.EqualTo(new[] { "Paris DC1 / pve-paris-02" }));
                Assert.That(summary.Unreachable, Is.EqualTo(new[] { "Metz" }));
            });
        }

        void Host_ShouldKeepTheHostAndAnUnusualPort()
        {
            var fautes = new List<string>();
            foreach (var (url, expected) in Host_ShouldKeepTheHostAndAnUnusualPortCases)
            {
                try { Check(url, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({url}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string? url, string expected)
            {
                Assert.That(DatacenterCardRules.Host(url), Is.EqualTo(expected));
            }
        }

        void BrickState_ShouldFollowTheAttentionRulesOfTheHostsTable()
        {
            var node = new NodeOverviewDto { Summary = Summary("pve1", "online") };

            Assert.Multiple(() =>
            {
                Assert.That(DatacenterCardRules.BrickState(node with { Summary = Summary("pve1", "offline"), RebootRequired = true }),
                    Is.EqualTo(NodeBrickState.Offline));
                Assert.That(DatacenterCardRules.BrickState(node with { RebootRequired = true }), Is.EqualTo(NodeBrickState.Attention));
                Assert.That(DatacenterCardRules.BrickState(node with { LrmState = "maintenance" }), Is.EqualTo(NodeBrickState.Attention));
                Assert.That(DatacenterCardRules.BrickState(node with { PendingUpdates = 12, KernelUpdatePending = true }), Is.EqualTo(NodeBrickState.Online));
                Assert.That(DatacenterCardRules.BrickState(node), Is.EqualTo(NodeBrickState.Online));
            });
        }

        void NotCounted_WhenADatacenterIsUnreachable_ShouldNameItNextToTheHomeTotals()
        {
            DatacenterHealth Dc(string name, bool reachable) => new() { Datacenter = new DatacenterRef(name, name, DatacenterProtection.Test), Reachable = reachable };

            Assert.Multiple(() =>
            {
                Assert.That(DatacenterCardRules.NotCounted([Dc("Paris DC1", true), Dc("Lyon Lab", false)]), Is.EqualTo("sans Lyon Lab (injoignable)"));
                Assert.That(DatacenterCardRules.NotCounted([Dc("Lyon", false), Dc("Nice", false)]), Is.EqualTo("sans Lyon, Nice (injoignables)"));
                Assert.That(DatacenterCardRules.NotCounted([Dc("Paris DC1", true)]), Is.Null, "tout est compté : rien à dire");
            });
        }

        void Ordered_WhenNamesAndNumbersDisagree_ShouldFollowTheNumbers()
        {
            DatacenterNodesDto Dc(string name, int number) =>
                Datacenter(name, reachable: true, new ResourceTotals()) with { Datacenter = new DatacenterDto { Id = name, Name = name, Number = number, ApiUrl = "https://pve:8006", TokenId = "t@pve!t" } };

            var ordered = DatacenterCardRules.Ordered([Dc("Bruxelles", 2), Dc("Charleroi", 3), Dc("Anvers", 1)]);

            Assert.That(ordered.Select(d => d.Datacenter.Number), Is.EqualTo(new[] { 1, 2, 3 }));
        }

        void Summarize_WhenNoDatacenter_ShouldBeEmpty()
        {
            var summary = DatacenterCardRules.Summarize([]);

            Assert.That((summary.NodesOnline, summary.NodesTotal, summary.GuestsRunning, summary.GuestsTotal), Is.EqualTo((0, 0, 0, 0)));
        }

        void Worst_ShouldGiveTheMostSeriousSeverity(int critical, int warning, HealthSeverity? expected) =>
            Assert.That(DatacenterCardRules.Worst(critical, warning), Is.EqualTo(expected));

        void LrmWorthShowing_WhenTheAgentIsNotActiveNorIdle_ShouldBeTrue(string? state, bool expected) =>
            Assert.That(DatacenterCardRules.LrmWorthShowing(state), Is.EqualTo(expected));

        void RingDash_ShouldDrawTheFilledPartOnACircumferenceOfAHundred(double fraction, string expected) =>
            Assert.That(DatacenterCardRules.RingDash(fraction), Is.EqualTo(expected));

        void RingValue_ShouldRoundToAWholePercent(double fraction, string expected) =>
            Assert.That(DatacenterCardRules.RingValue(fraction), Is.EqualTo(expected));

        void RoofTone_ShouldTakeTheThreeTonesInTurn(int index, int expected) =>
            Assert.That(DatacenterCardRules.RoofTone(index), Is.EqualTo(expected));
    }

    private static readonly (string? url, string expected)[] Host_ShouldKeepTheHostAndAnUnusualPortCases =
    [
        ("https://pve-paris-01.example.com:8006", "pve-paris-01.example.com"),
        ("https://pve-paris-01.example.com:8006/", "pve-paris-01.example.com"),
        ("https://10.30.1.11", "10.30.1.11"),
        ("https://proxmox.example.org:9443", "proxmox.example.org:9443"),
        ("pas une url", "pas une url"),
        (null, ""),
    ];

    private static NodeSummary Summary(string name, string status) =>
        new() { DatacenterId = "dc", DatacenterName = "DC", Name = name, Status = status };

    private static NodeOverviewDto Node(string name, string status) => new() { Summary = Summary(name, status) };

    private static DatacenterNodesDto Datacenter(string name, bool reachable, ResourceTotals totals, params NodeOverviewDto[] nodes) => new()
    {
        Datacenter = new DatacenterDto { Id = name, Name = name, ApiUrl = "https://pve:8006", TokenId = "t@pve!t" },
        Health = new DatacenterHealth { Datacenter = new DatacenterRef(name, name, DatacenterProtection.Production), Reachable = reachable },
        Totals = totals,
        Nodes = nodes
    };
}
