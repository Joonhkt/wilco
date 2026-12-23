using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Readable addresses: splitting, datacenter and VM found by their name, "?shutdown" action.</summary>
[TestFixture]
public sealed class ReadableUrlRulesTests
{
    private static readonly (string Id, string Name, int Number)[] _Datacenters = [("dc-a", "Paris Nord", 1), ("dc-b", "Cobalt", 2)];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("FindGuest_WhenNameNumberOrTwins_ShouldFindOnlyAnUniqueOne", FindGuest_WhenNameNumberOrTwins_ShouldFindOnlyAnUniqueOne),
            ("TwinsAndFindNode_WhenNamesRepeatOrCaseDiffers_ShouldHelp", TwinsAndFindNode_WhenNamesRepeatOrCaseDiffers_ShouldHelp),
            ("Parse_WhenGuestWithShutdown_ShouldGiveGuestAndAction", Parse_WhenGuestWithShutdown_ShouldGiveGuestAndAction),
            ("Guest_WhenBuilt_ShouldReadBackToTheSameObject", Guest_WhenBuilt_ShouldReadBackToTheSameObject),
            ("""Slug_WhenNameHasSpacesAndAccents_ShouldGiveLowercaseDashes ("Paris Nord", "paris-nord")""", () => Slug_WhenNameHasSpacesAndAccents_ShouldGiveLowercaseDashes("Paris Nord", "paris-nord")),
            ("""Slug_WhenNameHasSpacesAndAccents_ShouldGiveLowercaseDashes ("Évry — Sud", "evry-sud")""", () => Slug_WhenNameHasSpacesAndAccents_ShouldGiveLowercaseDashes("Évry — Sud", "evry-sud")),
            ("""Slug_WhenNameHasSpacesAndAccents_ShouldGiveLowercaseDashes ("  ", "")""", () => Slug_WhenNameHasSpacesAndAccents_ShouldGiveLowercaseDashes("  ", "")),
            ("""Parse_WhenReadable_ShouldSplitIt ("/paris/host/pve2?tab=updates", ReadableKind.Host, "pve2", null, "updates")""", () => Parse_WhenReadable_ShouldSplitIt("/paris/host/pve2?tab=updates", ReadableKind.Host, "pve2", null, "updates")),
            ("""Parse_WhenReadable_ShouldSplitIt ("/paris/inventory", ReadableKind.Inventory, null, null, null)""", () => Parse_WhenReadable_ShouldSplitIt("/paris/inventory", ReadableKind.Inventory, null, null, null)),
            ("""Parse_WhenReadable_ShouldSplitIt ("/paris/vm/101?do=REBOOT", ReadableKind.Guest, "101", "reboot", null)""", () => Parse_WhenReadable_ShouldSplitIt("/paris/vm/101?do=REBOOT", ReadableKind.Guest, "101", "reboot", null)),
            ("""Parse_WhenReadable_ShouldSplitIt ("/paris/vm/101?format", ReadableKind.Guest, "101", null, null)""", () => Parse_WhenReadable_ShouldSplitIt("/paris/vm/101?format", ReadableKind.Guest, "101", null, null)),
            ("""Parse_WhenKindInCapitals_ShouldStillRead ("/paris/INVENTORY", ReadableKind.Inventory, null, null, null)""", () => Parse_WhenKindInCapitals_ShouldStillRead("/paris/INVENTORY", ReadableKind.Inventory, null, null, null)),
            ("""FindDatacenter_WhenNameIdOrNumber_ShouldFindIt ("paris-nord", "dc-a")""", () => FindDatacenter_WhenNameIdOrNumber_ShouldFindIt("paris-nord", "dc-a")),
            ("""FindDatacenter_WhenNameIdOrNumber_ShouldFindIt ("Paris Nord", "dc-a")""", () => FindDatacenter_WhenNameIdOrNumber_ShouldFindIt("Paris Nord", "dc-a")),
            ("""FindDatacenter_WhenNameIdOrNumber_ShouldFindIt ("dc-b", "dc-b")""", () => FindDatacenter_WhenNameIdOrNumber_ShouldFindIt("dc-b", "dc-b")),
            ("""FindDatacenter_WhenNameIdOrNumber_ShouldFindIt ("2", "dc-b")""", () => FindDatacenter_WhenNameIdOrNumber_ShouldFindIt("2", "dc-b")),
            ("""FindDatacenter_WhenNameIdOrNumber_ShouldFindIt ("lyon", null)""", () => FindDatacenter_WhenNameIdOrNumber_ShouldFindIt("lyon", null)),
            ("""Parse_WhenNotReadable_ShouldGiveNull ("/tools/backup-planner")""", () => Parse_WhenNotReadable_ShouldGiveNull("/tools/backup-planner")),
            ("""Parse_WhenNotReadable_ShouldGiveNull ("/paris/vm")""", () => Parse_WhenNotReadable_ShouldGiveNull("/paris/vm")),
            ("""Parse_WhenNotReadable_ShouldGiveNull ("")""", () => Parse_WhenNotReadable_ShouldGiveNull("")));

        void FindGuest_WhenNameNumberOrTwins_ShouldFindOnlyAnUniqueOne()
        {
            (int, string)[] guests = [(101, "compta2"), (102, "CRM Prod"), (103, "web"), (104, "web")];

            Assert.Multiple(() =>
            {
                Assert.That(ReadableUrlRules.FindGuest(guests, "compta2"), Is.EqualTo(101));
                Assert.That(ReadableUrlRules.FindGuest(guests, "crm-prod"), Is.EqualTo(102));
                Assert.That(ReadableUrlRules.FindGuest(guests, "104"), Is.EqualTo(104));
                Assert.That(ReadableUrlRules.FindGuest(guests, "web"), Is.Null, "deux VM du même nom : le numéro est demandé");
                Assert.That(ReadableUrlRules.FindGuest(guests, "999"), Is.Null);
            });
        }

        void TwinsAndFindNode_WhenNamesRepeatOrCaseDiffers_ShouldHelp()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ReadableUrlRules.Twins([(103, "web"), (104, "Web"), (105, "db")], "web"), Is.EqualTo(new[] { 103, 104 }));
                Assert.That(ReadableUrlRules.FindNode(["pve1", "pve2"], "PVE1"), Is.EqualTo("pve1"));
                Assert.That(ReadableUrlRules.FindNode(["pve1"], "pve9"), Is.Null);
            });
        }

        void Parse_WhenGuestWithShutdown_ShouldGiveGuestAndAction()
        {
            var url = ReadableUrlRules.Parse("/paris-nord/vm/compta2?shutdown");

            Assert.That(url, Is.EqualTo(new ReadableUrl("paris-nord", ReadableKind.Guest, "compta2", "shutdown", null)));
        }

        void Guest_WhenBuilt_ShouldReadBackToTheSameObject()
        {
            var url = ReadableUrlRules.Parse(ReadableUrlRules.Guest("Paris Nord", "compta 2"));

            Assert.That(url, Is.EqualTo(new ReadableUrl("paris-nord", ReadableKind.Guest, "compta 2", null, null)));
        }

        void Slug_WhenNameHasSpacesAndAccents_ShouldGiveLowercaseDashes(string name, string expected) =>
            Assert.That(ReadableUrlRules.Slug(name), Is.EqualTo(expected));

        void Parse_WhenReadable_ShouldSplitIt(string path, ReadableKind kind, string? name, string? action, string? tab) =>
            Assert.That(ReadableUrlRules.Parse(path), Is.EqualTo(new ReadableUrl("paris", kind, name, action, tab)));

        void Parse_WhenKindInCapitals_ShouldStillRead(string path, ReadableKind kind, string? name, string? action, string? tab) =>
            Assert.That(ReadableUrlRules.Parse(path), Is.EqualTo(new ReadableUrl("paris", kind, name, action, tab)));

        void FindDatacenter_WhenNameIdOrNumber_ShouldFindIt(string token, string? expected) =>
            Assert.That(ReadableUrlRules.FindDatacenter(_Datacenters, token), Is.EqualTo(expected));

        void Parse_WhenNotReadable_ShouldGiveNull(string path) => Assert.That(ReadableUrlRules.Parse(path), Is.Null);
    }

    [Test]
    public void Parse_WhenStatsSuffix_ShouldOpenTheStatsPage()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ReadableUrlRules.Parse("/paris/host/pve2/stats?m=cpu"), Is.EqualTo(new ReadableUrl("paris", ReadableKind.Host, "pve2", null, null, true)));
            Assert.That(ReadableUrlRules.Parse("/paris/vm/web/STATS"), Is.EqualTo(new ReadableUrl("paris", ReadableKind.Guest, "web", null, null, true)));
            Assert.That(ReadableUrlRules.Parse("/paris/vm/web/other"), Is.Null);
        });
    }
}
