using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class InventoryLinkRulesTests
{
    private static readonly string[] _Known = ["dc-a", "dc-b"];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Query_WhenFiltering_ShouldWriteEveryFilterAndDropTheEmptyOnes", Query_WhenFiltering_ShouldWriteEveryFilterAndDropTheEmptyOnes),
            ("SearchToApply_WhenAddressSearchChanges_ShouldFillOnlyANewTrimmedOne", SearchToApply_WhenAddressSearchChanges_ShouldFillOnlyANewTrimmedOne),
            ("TypesOf_WhenGivenAnAddress_ShouldReadItsTypes", TypesOf_WhenGivenAnAddress_ShouldReadItsTypes),
            ("Query_WhenNoTagOrNoVnetIsChosen_ShouldKeepItThroughTheAddress", Query_WhenNoTagOrNoVnetIsChosen_ShouldKeepItThroughTheAddress),
            ("Query_WhenPoolsAreChosen_ShouldKeepThemAndNoPoolThroughTheAddress", Query_WhenPoolsAreChosen_ShouldKeepThemAndNoPoolThroughTheAddress),
            ("SwitchTo_WhenLinkNamesAnotherKnownDatacenter_ShouldSwitchToIt", SwitchTo_WhenLinkNamesAnotherKnownDatacenter_ShouldSwitchToIt),
            ("SwitchTo_WhenAddressHadNoDatacenter_ShouldSwitchToTheLinkOne", SwitchTo_WhenAddressHadNoDatacenter_ShouldSwitchToTheLinkOne),
            ("""SwitchTo_WhenNoNewKnownOtherDatacenter_ShouldStay (null, "dc-a", "dc-a")""", () => SwitchTo_WhenNoNewKnownOtherDatacenter_ShouldStay(null, "dc-a", "dc-a")),
            ("""SwitchTo_WhenNoNewKnownOtherDatacenter_ShouldStay ("", null, "dc-a")""", () => SwitchTo_WhenNoNewKnownOtherDatacenter_ShouldStay("", null, "dc-a")),
            ("""SwitchTo_WhenNoNewKnownOtherDatacenter_ShouldStay ("dc-a", null, "dc-a")""", () => SwitchTo_WhenNoNewKnownOtherDatacenter_ShouldStay("dc-a", null, "dc-a")),
            ("""SwitchTo_WhenNoNewKnownOtherDatacenter_ShouldStay ("dc-x", null, "dc-a")""", () => SwitchTo_WhenNoNewKnownOtherDatacenter_ShouldStay("dc-x", null, "dc-a")),
            ("""SwitchTo_WhenNoNewKnownOtherDatacenter_ShouldStay ("dc-a", "dc-a", "dc-b")""", () => SwitchTo_WhenNoNewKnownOtherDatacenter_ShouldStay("dc-a", "dc-a", "dc-b")),
            ("""NodeToApply_WhenAddressNodeChanges_ShouldApplyOnlyANewOne ("pve2", "pve1", "pve2")""", () => NodeToApply_WhenAddressNodeChanges_ShouldApplyOnlyANewOne("pve2", "pve1", "pve2")),
            ("""NodeToApply_WhenAddressNodeChanges_ShouldApplyOnlyANewOne ("pve1", null, "pve1")""", () => NodeToApply_WhenAddressNodeChanges_ShouldApplyOnlyANewOne("pve1", null, "pve1")),
            ("""NodeToApply_WhenAddressNodeChanges_ShouldApplyOnlyANewOne ("pve1", "pve1", null)""", () => NodeToApply_WhenAddressNodeChanges_ShouldApplyOnlyANewOne("pve1", "pve1", null)),
            ("""NodeToApply_WhenAddressNodeChanges_ShouldApplyOnlyANewOne (null, "pve1", null)""", () => NodeToApply_WhenAddressNodeChanges_ShouldApplyOnlyANewOne(null, "pve1", null)),
            ("""NodeToApply_WhenAddressNodeChanges_ShouldApplyOnlyANewOne ("", null, null)""", () => NodeToApply_WhenAddressNodeChanges_ShouldApplyOnlyANewOne("", null, null)),
            ("NewVm_WhenLinkDatacenterShownWithItsDialog_ShouldOpen", NewVm_WhenLinkDatacenterShownWithItsDialog_ShouldOpen),
            ("NewVm_WhenLinkHasNoDatacenter_ShouldOpenForTheDisplayedOne", NewVm_WhenLinkHasNoDatacenter_ShouldOpenForTheDisplayedOne),
            ("NewVm_WhenDialogOfLinkDatacenterNotRenderedYet_ShouldWait (null)", () => NewVm_WhenDialogOfLinkDatacenterNotRenderedYet_ShouldWait(null)),
            ("""NewVm_WhenDialogOfLinkDatacenterNotRenderedYet_ShouldWait ("dc-a")""", () => NewVm_WhenDialogOfLinkDatacenterNotRenderedYet_ShouldWait("dc-a")),
            ("NewVm_WhenAnotherDatacenterIsDisplayed_ShouldDropRatherThanOpenItsDialog", NewVm_WhenAnotherDatacenterIsDisplayed_ShouldDropRatherThanOpenItsDialog),
            ("NewVm_WhenRightMissing_ShouldDrop", NewVm_WhenRightMissing_ShouldDrop),
            ("""NewVm_WhenDatacenterUnknown_ShouldDrop ("dc-x", "dc-a")""", () => NewVm_WhenDatacenterUnknown_ShouldDrop("dc-x", "dc-a")),
            ("""NewVm_WhenDatacenterUnknown_ShouldDrop (null, "")""", () => NewVm_WhenDatacenterUnknown_ShouldDrop(null, "")),
            ("""Query_WhenSearching_ShouldKeepTheTextAsTyped ("web ", "web ")""", () => Query_WhenSearching_ShouldKeepTheTextAsTyped("web ", "web ")),
            ("""Query_WhenSearching_ShouldKeepTheTextAsTyped ("  ", null)""", () => Query_WhenSearching_ShouldKeepTheTextAsTyped("  ", null)));

        void Query_WhenFiltering_ShouldWriteEveryFilterAndDropTheEmptyOnes()
        {
            var query = InventoryLinkRules.Query("paris", "compta", InventoryTypes.Parse("modeles,vm"), ["stopped"], [], ["pve2", "pve1"], [], ["vnet20"]);

            Assert.Multiple(() =>
            {
                Assert.That(query["dc"], Is.EqualTo("paris"));
                Assert.That(query["q"], Is.EqualTo("compta"));
                Assert.That(query["type"], Is.EqualTo("templates,vm"));
                Assert.That(query["status"], Is.EqualTo("stopped"));
                Assert.That(query["node"], Is.EqualTo("pve1,pve2"), "triés");
                Assert.That(query["ha"], Is.Null, "vide : paramètre retiré");
                Assert.That(query["tag"], Is.Null);
                Assert.That(query["vnet"], Is.EqualTo("vnet20"));
            });
        }

        void SearchToApply_WhenAddressSearchChanges_ShouldFillOnlyANewTrimmedOne()
        {
            var fautes = new List<string>();
            foreach (var (query, applied, expected) in SearchToApply_WhenAddressSearchChanges_ShouldFillOnlyANewTrimmedOneCases)
            {
                try { Check(query, applied, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({query}, {applied}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string? query, string? applied, string? expected)
            {
                Assert.That(InventoryLinkRules.SearchToApply(query, applied), Is.EqualTo(expected));
            }
        }

        void TypesOf_WhenGivenAnAddress_ShouldReadItsTypes()
        {
            var fautes = new List<string>();
            foreach (var (value, expected) in TypesOf_WhenGivenAnAddress_ShouldReadItsTypesCases)
            {
                try { Check(value, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({value}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string? value, string? expected)
            {
                Assert.That(InventoryLinkRules.TypesOf(value).Key, Is.EqualTo(expected));
            }
        }

        void Query_WhenNoTagOrNoVnetIsChosen_ShouldKeepItThroughTheAddress()
        {
            var query = InventoryLinkRules.Query("lyon", "", InventoryTypes.All, [], [], [], ["", "web"], [""]);

            Assert.Multiple(() =>
            {
                Assert.That(query["tag"], Is.EqualTo("-,web"), "« (sans tag) » disparaissait : un rechargement montrait tout");
                Assert.That(query["vnet"], Is.EqualTo("-"));
                Assert.That(InventoryLinkRules.ListOf((string?)query["tag"]), Is.EquivalentTo(new[] { "", "web" }));
                Assert.That(InventoryLinkRules.ListOf("vnet20"), Is.EquivalentTo(new[] { "vnet20" }));
                Assert.That(InventoryLinkRules.ListOf(null), Is.Empty);
            });
        }

        void Query_WhenPoolsAreChosen_ShouldKeepThemAndNoPoolThroughTheAddress()
        {
            var query = InventoryLinkRules.Query("lyon", "", InventoryTypes.All, [], [], [], [], [], ["", "labo"]);

            Assert.Multiple(() =>
            {
                Assert.That(query["pool"], Is.EqualTo("-,labo"));
                Assert.That(InventoryLinkRules.ListOf((string?)query["pool"]), Is.EquivalentTo(new[] { "", "labo" }));
                Assert.That(InventoryLinkRules.Query("lyon", "", InventoryTypes.All, [], [], [], [], [])["pool"], Is.Null);
            });
        }

        void SwitchTo_WhenLinkNamesAnotherKnownDatacenter_ShouldSwitchToIt() =>
            Assert.That(InventoryLinkRules.SwitchTo("dc-b", "dc-a", "dc-a", _Known), Is.EqualTo("dc-b"));

        void SwitchTo_WhenAddressHadNoDatacenter_ShouldSwitchToTheLinkOne() =>
            Assert.That(InventoryLinkRules.SwitchTo("dc-b", null, "dc-a", _Known), Is.EqualTo("dc-b"));

        void SwitchTo_WhenNoNewKnownOtherDatacenter_ShouldStay(string? requested, string? applied, string current) =>
            Assert.That(InventoryLinkRules.SwitchTo(requested, applied, current, _Known), Is.Null);

        void NodeToApply_WhenAddressNodeChanges_ShouldApplyOnlyANewOne(string? node, string? applied, string? expected) =>
            Assert.That(InventoryLinkRules.NodeToApply(node, applied), Is.EqualTo(expected));

        void NewVm_WhenLinkDatacenterShownWithItsDialog_ShouldOpen() =>
            Assert.That(InventoryLinkRules.NewVm("dc-b", "dc-b", _Known, canCreate: true, dialogDatacenter: "dc-b"), Is.EqualTo(NewVmLinkStep.Open));

        void NewVm_WhenLinkHasNoDatacenter_ShouldOpenForTheDisplayedOne() =>
            Assert.That(InventoryLinkRules.NewVm(null, "dc-a", _Known, canCreate: true, dialogDatacenter: "dc-a"), Is.EqualTo(NewVmLinkStep.Open));

        void NewVm_WhenDialogOfLinkDatacenterNotRenderedYet_ShouldWait(string? dialogDatacenter) =>
            Assert.That(InventoryLinkRules.NewVm("dc-b", "dc-b", _Known, canCreate: true, dialogDatacenter), Is.EqualTo(NewVmLinkStep.Wait));

        void NewVm_WhenAnotherDatacenterIsDisplayed_ShouldDropRatherThanOpenItsDialog() =>
            Assert.That(InventoryLinkRules.NewVm("dc-b", "dc-a", _Known, canCreate: true, dialogDatacenter: "dc-a"), Is.EqualTo(NewVmLinkStep.Drop));

        void NewVm_WhenRightMissing_ShouldDrop() =>
            Assert.That(InventoryLinkRules.NewVm("dc-b", "dc-b", _Known, canCreate: false, dialogDatacenter: "dc-b"), Is.EqualTo(NewVmLinkStep.Drop));

        void NewVm_WhenDatacenterUnknown_ShouldDrop(string? requested, string displayed) =>
            Assert.That(InventoryLinkRules.NewVm(requested, displayed, _Known, canCreate: true, dialogDatacenter: null), Is.EqualTo(NewVmLinkStep.Drop));

        void Query_WhenSearching_ShouldKeepTheTextAsTyped(string search, string? expected) =>
            Assert.That(InventoryLinkRules.Query("paris", search, InventoryTypes.All, [], [], [], [], [])["q"], Is.EqualTo(expected));
    }

    private static readonly (string? query, string? applied, string? expected)[] SearchToApply_WhenAddressSearchChanges_ShouldFillOnlyANewTrimmedOneCases =
    [
        ("web", null, "web"),
        ("  web 01 ", null, "web 01"),
        ("db", "web", "db"),
        ("web", "web", null),
        ("   ", null, null),
        (null, "web", null),
    ];

    private static readonly (string? value, string? expected)[] TypesOf_WhenGivenAnAddress_ShouldReadItsTypesCases =
    [
        ("lxc", "lxc"),
        ("DOCKER", "docker"),
        ("vm,modeles", "templates,vm"),
        ("2", null),
        ("nimporte", null),
        (null, null),
    ];
}
