using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class InventoryIpSearchTests
{
    private static readonly string[] _Ips = ["fe80::be24:11ff:fe01:2", "172.21.3.12/24", "203.0.113.7", "192.0.2.21/24"];

    private static readonly (string query, string expected)[] Match_WhenTheQueryTargetsAnAddressOfTheVm_ShouldReturnItCases =
    [
        ("172.21.3.12", "172.21.3.12"), // full address
        ("172.21.3.", "172.21.3.12"), // start of an address
        ("172.21", "172.21.3.12"),
        ("172.21.3.0/24", "172.21.3.12"), // CIDR network
        ("3.12", "172.21.3.12"), // piece taken at a dot ("110.112")
        ("203.0.113.7", "203.0.113.7"), // an address other than the first
        ("192.0.2.21", "192.0.2.21"), // full address with its mask in the list
        ("FE80::BE24:11FF:FE01:2", "fe80::be24:11ff:fe01:2"), // IPv6, case ignored
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Match_WhenTheQueryTargetsAnAddressOfTheVm_ShouldReturnIt", Match_WhenTheQueryTargetsAnAddressOfTheVm_ShouldReturnIt),
            ("IsIpQuery_WhenTextIsTyped_ShouldRecogniseAddressesOnly", IsIpQuery_WhenTextIsTyped_ShouldRecogniseAddressesOnly),
            ("""Match_WhenNoAddressFits_ShouldBeNull ("172.21.3.1")""", () => Match_WhenNoAddressFits_ShouldBeNull("172.21.3.1")),
            ("""Match_WhenNoAddressFits_ShouldBeNull ("172.21.4.0/24")""", () => Match_WhenNoAddressFits_ShouldBeNull("172.21.4.0/24")),
            ("""Match_WhenNoAddressFits_ShouldBeNull ("192.168.")""", () => Match_WhenNoAddressFits_ShouldBeNull("192.168.")),
            ("""Match_WhenNoAddressFits_ShouldBeNull ("0.3.12")""", () => Match_WhenNoAddressFits_ShouldBeNull("0.3.12")));

        void Match_WhenTheQueryTargetsAnAddressOfTheVm_ShouldReturnIt()
        {
            var fautes = new List<string>();
            foreach (var (query, expected) in Match_WhenTheQueryTargetsAnAddressOfTheVm_ShouldReturnItCases)
            {
                try { Check(query, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({query}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string query, string expected)
            {
                Assert.That(InventoryIpSearch.Match(query, _Ips), Is.EqualTo(expected));
            }
        }

        void IsIpQuery_WhenTextIsTyped_ShouldRecogniseAddressesOnly()
        {
            var fautes = new List<string>();
            foreach (var (text, expected) in IsIpQuery_WhenTextIsTyped_ShouldRecogniseAddressesOnlyCases)
            {
                try { Check(text, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({text}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string text, bool expected)
            {
                Assert.That(InventoryIpSearch.IsIpQuery(text), Is.EqualTo(expected));
            }
        }

        void Match_WhenNoAddressFits_ShouldBeNull(string query) =>
            Assert.That(InventoryIpSearch.Match(query, _Ips), Is.Null);
    }

    private static readonly (string text, bool expected)[] IsIpQuery_WhenTextIsTyped_ShouldRecogniseAddressesOnlyCases =
    [
        ("10", false), // a number alone searches names and numbers
        ("web-01", false),
        ("172.21", true),
        ("172.21.3.0/24", true),
        ("172.21.3.0/99", false),
        ("fe80::1", true),
        ("", false),
    ];
}
