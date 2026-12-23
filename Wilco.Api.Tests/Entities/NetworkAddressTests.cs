using System.Net;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class NetworkAddressTests
{
    /// <summary>An IPv4 written with a leading zero (read as octal) is not an address.</summary>
    [Test]
    public void Ip_WhenAnOctetHasALeadingZero_ShouldBeNull()
    {
        Assert.Multiple(() =>
        {
            Assert.That(NetworkAddress.Ip("198.51.100.010"), Is.Null);
            Assert.That(NetworkAddress.Ip("198.51.100.10"), Is.Not.Null);
            Assert.That(NetworkAddress.Ip("198.51.100.0"), Is.Not.Null);
        });
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("NetworkOf_ShouldMaskTheAddressWithItsPrefix", NetworkOf_ShouldMaskTheAddressWithItsPrefix),
            ("Ip_ShouldAcceptOnlyFullAddresses", Ip_ShouldAcceptOnlyFullAddresses),
            ("ContainsAndOverlaps_ShouldCompareNetworksAndAddresses", ContainsAndOverlaps_ShouldCompareNetworksAndAddresses),
            ("Bares_WhenAddressesCarryPrefixesAndRepeats_ShouldGiveEachBareAddressOnce", Bares_WhenAddressesCarryPrefixesAndRepeats_ShouldGiveEachBareAddressOnce),
            ("Split_ShouldAcceptCommasSemicolonsAndSpaces", Split_ShouldAcceptCommasSemicolonsAndSpaces),
            ("""CommonPrefix_ShouldCountTheSharedLeadingBits ("10.40.9.10", "10.40.8.14", 23)""", () => CommonPrefix_ShouldCountTheSharedLeadingBits("10.40.9.10", "10.40.8.14", 23)),
            ("""CommonPrefix_ShouldCountTheSharedLeadingBits ("10.40.9.10", "10.0.103.11", 10)""", () => CommonPrefix_ShouldCountTheSharedLeadingBits("10.40.9.10", "10.0.103.11", 10)),
            ("""CommonPrefix_ShouldCountTheSharedLeadingBits ("10.0.0.1", "10.0.0.1", 32)""", () => CommonPrefix_ShouldCountTheSharedLeadingBits("10.0.0.1", "10.0.0.1", 32)),
            ("""CommonPrefix_ShouldCountTheSharedLeadingBits ("10.0.0.1", "2001:db8::1", 0)""", () => CommonPrefix_ShouldCountTheSharedLeadingBits("10.0.0.1", "2001:db8::1", 0)),
            ("""HostOf_ShouldKeepOnlyTheHost ("https://172.21.3.20:8007", "172.21.3.20")""", () => HostOf_ShouldKeepOnlyTheHost("https://172.21.3.20:8007", "172.21.3.20")),
            ("""HostOf_ShouldKeepOnlyTheHost ("pbs-metz.local:8007", "pbs-metz.local")""", () => HostOf_ShouldKeepOnlyTheHost("pbs-metz.local:8007", "pbs-metz.local")),
            ("""HostOf_ShouldKeepOnlyTheHost ("pbs-metz", "pbs-metz")""", () => HostOf_ShouldKeepOnlyTheHost("pbs-metz", "pbs-metz")),
            ("""HostOf_ShouldKeepOnlyTheHost ("https://[2001:db8::20]:8007", "2001:db8::20")""", () => HostOf_ShouldKeepOnlyTheHost("https://[2001:db8::20]:8007", "2001:db8::20")));

        void NetworkOf_ShouldMaskTheAddressWithItsPrefix()
        {
            (string cidr, string? expected)[] table =
            [
                ("172.21.3.11/24", "172.21.3.0/24"),
                ("172.21.3.11/22", "172.21.0.0/22"),
                ("172.21.3.11", "172.21.3.11/32"),
                ("2001:db8::25/64", "2001:db8::/64"),
                ("172.21.3.11/33", null),
                ("172.21.3/24", null),
                ("10/8", null),
                ("pas-une-adresse/24", null),
                ("", null),
            ];
            var fautes = new List<string>();
            foreach (var (cidr, expected) in table)
                try { NetworkOf_ShouldMaskTheAddressWithItsPrefixCas(cidr, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({cidr}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Ip_ShouldAcceptOnlyFullAddresses()
        {
            (string text, bool valid)[] table =
            [
                ("172.21.3.1", true),
                (" 2001:db8::1 ", true),
                ("172.21.3", false),
                ("10", false),
                ("172.21.3.256", false),
                ("0x0A.1.1.1", false),
                ("pbs-metz", false),
            ];
            var fautes = new List<string>();
            foreach (var (text, valid) in table)
                try { Ip_ShouldAcceptOnlyFullAddressesCas(text, valid); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({text}, {valid}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void ContainsAndOverlaps_ShouldCompareNetworksAndAddresses()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NetworkAddress.Contains("172.21.3.0/24", "172.21.3.200"), Is.True);
                Assert.That(NetworkAddress.Contains("172.21.3.0/24", "172.21.4.1"), Is.False);
                Assert.That(NetworkAddress.Contains("172.21.3.0/24", "pas-une-ip"), Is.False);
                Assert.That(NetworkAddress.Overlaps("172.21.0.0/16", "172.21.3.0/24"), Is.True);
                Assert.That(NetworkAddress.Overlaps("172.21.3.0/24", "172.21.0.0/16"), Is.True);
                Assert.That(NetworkAddress.Overlaps("172.21.3.0/24", "172.21.3.7"), Is.True);
                Assert.That(NetworkAddress.Overlaps("172.21.3.0/24", "10.30.0.0/24"), Is.False);
            });
        }

        void Bares_WhenAddressesCarryPrefixesAndRepeats_ShouldGiveEachBareAddressOnce()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NetworkAddress.Bares([" 172.22.30.77/24", "172.22.30.77", "", "/24", "FE80::1", "fe80::1"]),
                    Is.EqualTo(new[] { "172.22.30.77", "FE80::1" }));
            });
        }

        void Split_ShouldAcceptCommasSemicolonsAndSpaces() =>
            Assert.That(NetworkAddress.Split(" 172.21.3.0/24, 10.40.8.0/24;10.40.9.0/24  172.21.3.0/24 "),
                Is.EqualTo(new[] { "172.21.3.0/24", "10.40.8.0/24", "10.40.9.0/24" }));

        void CommonPrefix_ShouldCountTheSharedLeadingBits(string a, string b, int bits) =>
            Assert.That(NetworkAddress.CommonPrefix(IPAddress.Parse(a), IPAddress.Parse(b)), Is.EqualTo(bits));

        void HostOf_ShouldKeepOnlyTheHost(string text, string expected) =>
            Assert.That(NetworkAddress.HostOf(text), Is.EqualTo(expected));
    }

    private static void NetworkOf_ShouldMaskTheAddressWithItsPrefixCas(string cidr, string? expected) =>
        Assert.That(NetworkAddress.NetworkOf(cidr), Is.EqualTo(expected));

    private static void Ip_ShouldAcceptOnlyFullAddressesCas(string text, bool valid) =>
        Assert.That(NetworkAddress.Ip(text) is not null, Is.EqualTo(valid));
}
