using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Core of the HA, Tags and VNet filters of the inventory.</summary>
[TestFixture]
public sealed class InventoryFilterRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("HaValues_WhenLevelIsGiven_ShouldGiveFilterValues", HaValues_WhenLevelIsGiven_ShouldGiveFilterValues),
            ("PoolValues_WhenNoPool_ShouldGiveNoPoolValue", PoolValues_WhenNoPool_ShouldGiveNoPoolValue),
            ("TagValues_WhenNoTag_ShouldGiveNoTagValue", TagValues_WhenNoTag_ShouldGiveNoTagValue),
            ("VnetValues_WhenNoVnet_ShouldGiveNoVnetValue", VnetValues_WhenNoVnet_ShouldGiveNoVnetValue),
            ("OsValues_WhenSupportEnded_ShouldAddOutOfSupport", OsValues_WhenSupportEnded_ShouldAddOutOfSupport),
            ("""OsFamily_WhenLabelIsGiven_ShouldKeepTheWordsBeforeTheVersion ("Debian 12", "Debian")""", () => OsFamily_WhenLabelIsGiven_ShouldKeepTheWordsBeforeTheVersion("Debian 12", "Debian")),
            ("""OsFamily_WhenLabelIsGiven_ShouldKeepTheWordsBeforeTheVersion ("Windows Server 2025", "Windows Server")""", () => OsFamily_WhenLabelIsGiven_ShouldKeepTheWordsBeforeTheVersion("Windows Server 2025", "Windows Server")),
            ("""OsFamily_WhenLabelIsGiven_ShouldKeepTheWordsBeforeTheVersion ("Linux", "Linux")""", () => OsFamily_WhenLabelIsGiven_ShouldKeepTheWordsBeforeTheVersion("Linux", "Linux")),
            ("""OsFamily_WhenLabelIsGiven_ShouldKeepTheWordsBeforeTheVersion ("pfSense 2.7", "pfSense")""", () => OsFamily_WhenLabelIsGiven_ShouldKeepTheWordsBeforeTheVersion("pfSense 2.7", "pfSense")),
            ("""OsFamily_WhenLabelIsGiven_ShouldKeepTheWordsBeforeTheVersion (null, "")""", () => OsFamily_WhenLabelIsGiven_ShouldKeepTheWordsBeforeTheVersion(null, "")));

        void HaValues_WhenLevelIsGiven_ShouldGiveFilterValues()
        {
            Assert.Multiple(() =>
            {
                Assert.That(InventoryFilterRules.HaValues(null), Is.EqualTo(new[] { InventoryFilterRules.HaUnmanaged }));
                Assert.That(InventoryFilterRules.HaValues(HaLevel.Error), Is.EqualTo(new[] { InventoryFilterRules.HaManaged, InventoryFilterRules.HaError }));
                Assert.That(InventoryFilterRules.HaValues(HaLevel.Off), Is.EqualTo(new[] { InventoryFilterRules.HaManaged }));
            });
        }

        void PoolValues_WhenNoPool_ShouldGiveNoPoolValue()
        {
            Assert.Multiple(() =>
            {
                Assert.That(InventoryFilterRules.PoolValues(null), Is.EqualTo(new[] { InventoryFilterRules.NoPool }));
                Assert.That(InventoryFilterRules.PoolValues(" "), Is.EqualTo(new[] { InventoryFilterRules.NoPool }));
                Assert.That(InventoryFilterRules.PoolValues("labo"), Is.EqualTo(new[] { "labo" }));
            });
        }

        void TagValues_WhenNoTag_ShouldGiveNoTagValue()
        {
            Assert.Multiple(() =>
            {
                Assert.That(InventoryFilterRules.TagValues([]), Is.EqualTo(new[] { InventoryFilterRules.NoTag }));
                Assert.That(InventoryFilterRules.TagValues(["prod", "web"]), Is.EqualTo(new[] { "prod", "web" }));
            });
        }

        void VnetValues_WhenNoVnet_ShouldGiveNoVnetValue()
        {
            Assert.Multiple(() =>
            {
                Assert.That(InventoryFilterRules.VnetValues([]), Is.EqualTo(new[] { InventoryFilterRules.NoVnet }));
                Assert.That(InventoryFilterRules.VnetValues(["vnet1"]), Is.EqualTo(new[] { "vnet1" }));
            });
        }

        void OsValues_WhenSupportEnded_ShouldAddOutOfSupport()
        {
            Assert.Multiple(() =>
            {
                Assert.That(InventoryFilterRules.OsValues("Debian 10", global::Entities.Models.OsSupportState.Ended), Is.EqualTo(new[] { "Debian", InventoryFilterRules.OsOutOfSupport }));
                Assert.That(InventoryFilterRules.OsValues("Debian 12", global::Entities.Models.OsSupportState.Supported), Is.EqualTo(new[] { "Debian" }));
            });
        }

        void OsFamily_WhenLabelIsGiven_ShouldKeepTheWordsBeforeTheVersion(string? label, string family) =>
            Assert.That(InventoryFilterRules.OsFamily(label), Is.EqualTo(family));
    }
}
