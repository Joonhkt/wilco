using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class InventoryViewRulesTests
{
    private static readonly string[] _Known = ["dc-a", "dc-b"];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("PreferenceOf_WhenViewWritten_ShouldRoundTrip", PreferenceOf_WhenViewWritten_ShouldRoundTrip),
            ("ViewOf_WhenPreferenceRead_ShouldGiveTheView", ViewOf_WhenPreferenceRead_ShouldGiveTheView),
            ("StartView_WhenAddressCarriesTheView_ShouldPreferItToTheRememberedOne", StartView_WhenAddressCarriesTheView_ShouldPreferItToTheRememberedOne),
            ("Groups_WhenAll_ShouldKeepSameNamedNodesOfTwoDatacentersApart", Groups_WhenAll_ShouldKeepSameNamedNodesOfTwoDatacentersApart),
            ("WithLayout_WhenGroupedViewChangesLayout_ShouldKeepTheGroupingAndReplaceTheLayout", WithLayout_WhenGroupedViewChangesLayout_ShouldKeepTheGroupingAndReplaceTheLayout),
            ("OpensSheetInPage_WhenView_ShouldBeTrueForTheTwoTrialViewsOnly", OpensSheetInPage_WhenView_ShouldBeTrueForTheTwoTrialViewsOnly),
            ("OpenedAfterViewChange_WhenGroupingChangesInSideBySide_ShouldKeepTheSheetOpen", OpenedAfterViewChange_WhenGroupingChangesInSideBySide_ShouldKeepTheSheetOpen),
            ("ByDatacenter_ShouldGroupSelectionInTabOrder", ByDatacenter_ShouldGroupSelectionInTabOrder),
            ("SingleDatacenter_ShouldReturnItOnlyWhenAllVmShareIt", SingleDatacenter_ShouldReturnItOnlyWhenAllVmShareIt),
            ("Groups_WhenOneDatacenter_ShouldGroupByNodeNamedAlone", Groups_WhenOneDatacenter_ShouldGroupByNodeNamedAlone),
            ("StartTab_WhenASingleDatacenter_ShouldShowItEvenIfAllWasRemembered", StartTab_WhenASingleDatacenter_ShouldShowItEvenIfAllWasRemembered),
            ("Where_ShouldNameTheDatacenterOnlyWhenAllAreShown", Where_ShouldNameTheDatacenterOnlyWhenAllAreShown),
            ("ByDatacenter_WhenUnknownDatacenter_ShouldPutItLast", ByDatacenter_WhenUnknownDatacenter_ShouldPutItLast),
            ("""StartTab_ShouldTakeTheRestoredThenTheLinkThenTheRememberedTab ("dc-b", "dc-a", "dc-a", "dc-b")""", () => StartTab_ShouldTakeTheRestoredThenTheLinkThenTheRememberedTab("dc-b", "dc-a", "dc-a", "dc-b")),
            ("""StartTab_ShouldTakeTheRestoredThenTheLinkThenTheRememberedTab (null, "dc-b", "dc-a", "dc-b")""", () => StartTab_ShouldTakeTheRestoredThenTheLinkThenTheRememberedTab(null, "dc-b", "dc-a", "dc-b")),
            ("""StartTab_ShouldTakeTheRestoredThenTheLinkThenTheRememberedTab (null, null, "dc-b", "dc-b")""", () => StartTab_ShouldTakeTheRestoredThenTheLinkThenTheRememberedTab(null, null, "dc-b", "dc-b")),
            ("""StartTab_ShouldTakeTheRestoredThenTheLinkThenTheRememberedTab ("*", "dc-a", null, "*")""", () => StartTab_ShouldTakeTheRestoredThenTheLinkThenTheRememberedTab("*", "dc-a", null, "*")),
            ("""StartTab_ShouldTakeTheRestoredThenTheLinkThenTheRememberedTab (null, null, "*", "*")""", () => StartTab_ShouldTakeTheRestoredThenTheLinkThenTheRememberedTab(null, null, "*", "*")),
            ("""StartTab_WhenNothingKnownIsAsked_ShouldShowAllDatacenters ("dc-x", "dc-y", "dc-z")""", () => StartTab_WhenNothingKnownIsAsked_ShouldShowAllDatacenters("dc-x", "dc-y", "dc-z")),
            ("StartTab_WhenNothingKnownIsAsked_ShouldShowAllDatacenters (null, null, null)", () => StartTab_WhenNothingKnownIsAsked_ShouldShowAllDatacenters(null, null, null)));

        void OpenedAfterViewChange_WhenGroupingChangesInSideBySide_ShouldKeepTheSheetOpen()
        {
            (string, int)? opened = ("labo", 217);
            var grouped = InventoryViewRules.WithGrouping(InventoryView.SideBySide, true);
            Assert.Multiple(() =>
            {
                Assert.That(InventoryViewRules.OpenedAfterViewChange(opened, grouped), Is.EqualTo(opened), "par nœud + côte à côte : même VM");
                Assert.That(InventoryViewRules.OpenedAfterViewChange(opened, InventoryView.Panel), Is.EqualTo(opened), "panneau : même VM");
                Assert.That(InventoryViewRules.OpenedAfterViewChange(opened, InventoryView.ByHost), Is.Null, "pleine page : plus de place pour la fiche");
            });
        }

        void PreferenceOf_WhenViewWritten_ShouldRoundTrip()
        {
            var fautes = new List<string>();
            foreach (var (view, expected) in PreferenceOf_WhenViewWritten_ShouldRoundTripCases)
            {
                try { Check(view, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({view}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(InventoryView view, string expected)
            {
                Assert.That(InventoryViewRules.PreferenceOf(view), Is.EqualTo(expected));
                Assert.That(InventoryViewRules.ViewOf(InventoryViewRules.PreferenceOf(view)), Is.EqualTo(view));
            }
        }

        void ViewOf_WhenPreferenceRead_ShouldGiveTheView()
        {
            var fautes = new List<string>();
            foreach (var (preference, expected) in ViewOf_WhenPreferenceRead_ShouldGiveTheViewCases)
            {
                try { Check(preference, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({preference}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string? preference, InventoryView expected)
            {
                Assert.That(InventoryViewRules.ViewOf(preference), Is.EqualTo(expected));
            }
        }

        void StartView_WhenAddressCarriesTheView_ShouldPreferItToTheRememberedOne()
        {
            Assert.Multiple(() =>
            {
                Assert.That(InventoryViewRules.StartView("cote", null), Is.EqualTo(InventoryView.SideBySide));
                Assert.That(InventoryViewRules.StartView("panneau", "cote"), Is.EqualTo(InventoryView.Panel));
                Assert.That(InventoryViewRules.StartView(null, "hote-cote"), Is.EqualTo(InventoryView.ByHost | InventoryView.SideBySide));
                Assert.That(InventoryViewRules.StartView("", ""), Is.EqualTo(InventoryView.List));
                var query = InventoryLinkRules.Query("lyon", "", InventoryTypes.All, [], [], [], [], [], null, null, InventoryViewRules.PreferenceOf(InventoryView.Panel));
                Assert.That(query["view"], Is.EqualTo("panel"));
                Assert.That(InventoryLinkRules.Query("lyon", "", InventoryTypes.All, [], [], [], [], [])["view"], Is.Null);
            });
        }

        void Groups_WhenAll_ShouldKeepSameNamedNodesOfTwoDatacentersApart()
        {
            var groups = InventoryViewRules.Groups(_Vms, true, v => v.Dc, v => v.Node, NameOf, _Known);

            Assert.Multiple(() =>
            {
                Assert.That(groups.Select(g => g.Label), Is.EqualTo(new[] { "Lyon › pve-01", "Lyon › pve-02", "Paris › pve-01" }), "ordre des onglets, puis nœuds");
                Assert.That(groups.Select(g => g.Key).Distinct().Count(), Is.EqualTo(3), "deux pve-01 distincts");
                Assert.That(groups[2].Items.Select(v => v.Name), Is.EqualTo(new[] { "web-b", "api-b" }), "ordre reçu gardé");
                Assert.That(groups[0].Key, Is.EqualTo(InventoryViewRules.GroupKey(true, "dc-a", "pve-01")));
                Assert.That(groups[0].Key, Is.Not.EqualTo(InventoryViewRules.GroupKey(false, "dc-a", "pve-01")));
            });
        }

        void WithLayout_WhenGroupedViewChangesLayout_ShouldKeepTheGroupingAndReplaceTheLayout()
        {
            var grouped = InventoryView.ByHost | InventoryView.SideBySide;

            Assert.Multiple(() =>
            {
                Assert.That(InventoryViewRules.WithLayout(grouped, InventoryView.Panel), Is.EqualTo(InventoryView.ByHost | InventoryView.Panel));
                Assert.That(InventoryViewRules.WithLayout(grouped, InventoryView.List), Is.EqualTo(InventoryView.ByHost));
                Assert.That(InventoryViewRules.WithGrouping(grouped, false), Is.EqualTo(InventoryView.SideBySide));
                Assert.That(InventoryViewRules.WithGrouping(InventoryView.Panel, true), Is.EqualTo(InventoryView.ByHost | InventoryView.Panel));
                Assert.That(InventoryViewRules.LayoutOf(grouped), Is.EqualTo(InventoryView.SideBySide));
            });
        }

        void OpensSheetInPage_WhenView_ShouldBeTrueForTheTwoTrialViewsOnly()
        {
            Assert.Multiple(() =>
            {
                Assert.That(InventoryViewRules.OpensSheetInPage(InventoryView.SideBySide), Is.True);
                Assert.That(InventoryViewRules.OpensSheetInPage(InventoryView.Panel), Is.True);
                Assert.That(InventoryViewRules.OpensSheetInPage(InventoryView.List), Is.False);
                Assert.That(InventoryViewRules.OpensSheetInPage(InventoryView.ByHost), Is.False);
                Assert.That(InventoryViewRules.OpensSheetInPage(InventoryView.ByHost | InventoryView.Panel), Is.True);
            });
        }

        void ByDatacenter_ShouldGroupSelectionInTabOrder()
        {
            var byDc = InventoryViewRules.ByDatacenter(_Vms, v => v.Dc, _Known);

            Assert.Multiple(() =>
            {
                Assert.That(byDc.Select(g => g.DatacenterId), Is.EqualTo(new[] { "dc-a", "dc-b" }));
                Assert.That(byDc[0].Items.Select(v => v.Name), Is.EqualTo(new[] { "db-a", "web-a" }));
                Assert.That(byDc[1].Items, Has.Count.EqualTo(2));
            });
        }

        void SingleDatacenter_ShouldReturnItOnlyWhenAllVmShareIt()
        {
            Assert.Multiple(() =>
            {
                Assert.That(InventoryViewRules.SingleDatacenter(["dc-a", "dc-a"]), Is.EqualTo("dc-a"));
                Assert.That(InventoryViewRules.SingleDatacenter(["dc-a", "dc-b"]), Is.Null, "plusieurs datacenters");
                Assert.That(InventoryViewRules.SingleDatacenter([]), Is.Null, "aucune VM");
            });
        }

        void Groups_WhenOneDatacenter_ShouldGroupByNodeNamedAlone()
        {
            var groups = InventoryViewRules.Groups(_Vms.Where(v => v.Dc == "dc-a"), false, v => v.Dc, v => v.Node, NameOf, _Known);

            Assert.Multiple(() =>
            {
                Assert.That(groups.Select(g => g.Key), Is.EqualTo(new[] { "pve-01", "pve-02" }));
                Assert.That(groups.Select(g => g.Label), Is.EqualTo(new[] { "pve-01", "pve-02" }));
            });
        }

        void StartTab_WhenASingleDatacenter_ShouldShowItEvenIfAllWasRemembered()
        {
            Assert.Multiple(() =>
            {
                Assert.That(InventoryViewRules.StartTab(null, null, InventoryViewRules.All, ["dc-a"]), Is.EqualTo("dc-a"));
                Assert.That(InventoryViewRules.StartTab(null, null, null, []), Is.Empty, "aucun datacenter");
            });
        }

        void Where_ShouldNameTheDatacenterOnlyWhenAllAreShown()
        {
            Assert.Multiple(() =>
            {
                Assert.That(InventoryViewRules.Where(false, "Cobalt", "pve-01"), Is.EqualTo("pve-01"));
                Assert.That(InventoryViewRules.Where(true, "Cobalt", "pve-01"), Is.EqualTo("Cobalt · pve-01"));
            });
        }

        void ByDatacenter_WhenUnknownDatacenter_ShouldPutItLast() =>
            Assert.That(InventoryViewRules.ByDatacenter(new[] { "dc-x", "dc-b" }, v => v, _Known).Select(g => g.DatacenterId),
                Is.EqualTo(new[] { "dc-b", "dc-x" }));

        void StartTab_ShouldTakeTheRestoredThenTheLinkThenTheRememberedTab(string? restored, string? link, string? remembered, string expected) =>
            Assert.That(InventoryViewRules.StartTab(restored, link, remembered, _Known), Is.EqualTo(expected));

        void StartTab_WhenNothingKnownIsAsked_ShouldShowAllDatacenters(string? restored, string? link, string? remembered) =>
            Assert.That(InventoryViewRules.StartTab(restored, link, remembered, _Known), Is.EqualTo(InventoryViewRules.All));
    }

    private static readonly (string Dc, string Node, string Name)[] _Vms =
    [
        ("dc-b", "pve-01", "web-b"), ("dc-a", "pve-02", "db-a"), ("dc-a", "pve-01", "web-a"), ("dc-b", "pve-01", "api-b")
    ];

    private static string NameOf(string id) => id == "dc-a" ? "Lyon" : "Paris";

    private static readonly (string? preference, InventoryView expected)[] ViewOf_WhenPreferenceRead_ShouldGiveTheViewCases =
    [
        ("hote", InventoryView.ByHost),
        ("cote", InventoryView.SideBySide),
        ("panneau", InventoryView.Panel),
        ("", InventoryView.List),
        (null, InventoryView.List),
        ("inconnue", InventoryView.List),
        ("hote-cote", InventoryView.ByHost | InventoryView.SideBySide),
        ("hote-panneau", InventoryView.ByHost | InventoryView.Panel),
    ];

    private static readonly (InventoryView view, string expected)[] PreferenceOf_WhenViewWritten_ShouldRoundTripCases =
    [
        (InventoryView.List, ""),
        (InventoryView.ByHost, "host"),
        (InventoryView.SideBySide, "side"),
        (InventoryView.Panel, "panel"),
        (InventoryView.ByHost | InventoryView.SideBySide, "host-side"),
        (InventoryView.ByHost | InventoryView.Panel, "host-panel"),
    ];
}
