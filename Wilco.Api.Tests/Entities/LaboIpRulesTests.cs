using Entities.Models;
using Entities.Services;
using Entities.Settings;

namespace Wilco.Api.Tests.Entities;

/// <summary>Lab: VLAN of the profile and free static IPs of the VMs of an environment (pure core).</summary>
[TestFixture]
public sealed class LaboIpRulesTests
{
    private static readonly NewVmVnetDto _Vnet = new() { Name = "vnet20", Tag = 20, Prefix = "10.0.120", Gateway = 254, PrefixLength = 24 };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ProfileVlan_ShouldTakeTheFirstListedRoleThePersonHas", ProfileVlan_ShouldTakeTheFirstListedRoleThePersonHas),
            ("Settings_WhenNeutral_ShouldKeepDhcpAndNoProfileVlan", Settings_WhenNeutral_ShouldKeepDhcpAndNoProfileVlan),
            ("FreeOctets_ShouldSkipDhcpGatewayAndTakenAddressesInsideTheRange", FreeOctets_ShouldSkipDhcpGatewayAndTakenAddressesInsideTheRange),
            ("ParseProfileVlans_WhenLinesAreMixed_ShouldKeepTheReadableOnesInOrder", ParseProfileVlans_WhenLinesAreMixed_ShouldKeepTheReadableOnesInOrder),
            ("FreeOctets_WhenTheRangeIsFull_ShouldGiveNothing", FreeOctets_WhenTheRangeIsFull_ShouldGiveNothing),
            ("FreeOctets_ShouldNeverGiveTheGatewayEvenInsideTheRange", FreeOctets_ShouldNeverGiveTheGatewayEvenInsideTheRange),
            ("ParseProfileVlans_WhenTheSettingIsEmpty_ShouldGiveNothing (null)", () => ParseProfileVlans_WhenTheSettingIsEmpty_ShouldGiveNothing(null)),
            ("""ParseProfileVlans_WhenTheSettingIsEmpty_ShouldGiveNothing ("")""", () => ParseProfileVlans_WhenTheSettingIsEmpty_ShouldGiveNothing("")),
            ("""ParseProfileVlans_WhenTheSettingIsEmpty_ShouldGiveNothing ("   ")""", () => ParseProfileVlans_WhenTheSettingIsEmpty_ShouldGiveNothing("   ")),
            ("IpConfig_ShouldWriteTheAddressWithItsPrefixAndTheGateway", IpConfig_ShouldWriteTheAddressWithItsPrefixAndTheGateway));

        void ProfileVlan_ShouldTakeTheFirstListedRoleThePersonHas()
        {
            const string text = "SupportClient : 150 ; Developpeur : 120";

            Assert.Multiple(() =>
            {
                Assert.That(LaboIpRules.ProfileVlan(text, ["Developpeur"]), Is.EqualTo(120));
                Assert.That(LaboIpRules.ProfileVlan(text, ["Developpeur", "supportclient"]), Is.EqualTo(150), "ordre de la liste, majuscules sans effet");
                Assert.That(LaboIpRules.ProfileVlan(text, ["OperateurClient"]), Is.Null, "aucun rôle de la liste : VLAN des Réglages du labo");
                Assert.That(LaboIpRules.ProfileVlan("", ["Developpeur"]), Is.Null);
            });
        }

        void Settings_WhenNeutral_ShouldKeepDhcpAndNoProfileVlan()
        {
            Assert.Multiple(() =>
            {
                Assert.That(LaboSettings.FixedIp.Default, Is.EqualTo("false"));
                Assert.That(LaboSettings.ProfileVlans.Default, Is.Empty);
            });
        }

        void FreeOctets_ShouldSkipDhcpGatewayAndTakenAddressesInsideTheRange()
        {
            var taken = new HashSet<string>(StringComparer.Ordinal) { "10.0.120.50", "10.0.120.52" };

            var octets = LaboIpRules.FreeOctets(_Vnet, new VmIpRange(50, 149), 51, 53, taken, 3);

            Assert.That(octets, Is.EqualTo(new[] { 54, 55, 56 }), "50 pris, 51 à 53 en DHCP, 52 pris");
        }

        void ParseProfileVlans_WhenLinesAreMixed_ShouldKeepTheReadableOnesInOrder()
        {
            var lines = LaboIpRules.ParseProfileVlans("Developpeur : 120 ; OperateurClient:150\nvide : \n : 130 ; hors : 5000 ; un : 1 ; SupportClient : abc");

            Assert.That(lines, Is.EqualTo(new[] { ("Developpeur", 120), ("OperateurClient", 150) }));
        }

        void FreeOctets_WhenTheRangeIsFull_ShouldGiveNothing()
        {
            var taken = Enumerable.Range(50, 100).Select(o => $"10.0.120.{o}").ToHashSet(StringComparer.Ordinal);

            Assert.That(LaboIpRules.FreeOctets(_Vnet, new VmIpRange(50, 149), 151, 199, taken, 5), Is.Empty);
        }

        void FreeOctets_ShouldNeverGiveTheGatewayEvenInsideTheRange()
        {
            var vnet = _Vnet with { Gateway = 51 };

            Assert.That(LaboIpRules.FreeOctets(vnet, new VmIpRange(50, 53), 151, 199, new HashSet<string>(), 10), Is.EqualTo(new[] { 50, 52, 53 }));
        }

        void ParseProfileVlans_WhenTheSettingIsEmpty_ShouldGiveNothing(string? text) =>
            Assert.That(LaboIpRules.ParseProfileVlans(text), Is.Empty);

        void IpConfig_ShouldWriteTheAddressWithItsPrefixAndTheGateway() =>
            Assert.That(LaboIpRules.IpConfig(_Vnet, 54), Is.EqualTo("ip=10.0.120.54/24,gw=10.0.120.254"));
    }
}
