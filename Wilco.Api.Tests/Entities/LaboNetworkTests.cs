using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class LaboNetworkTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Usable_ShouldRuleOutApipaLoopbackAndLinkLocal", Usable_ShouldRuleOutApipaLoopbackAndLinkLocal),
            ("RdpFile_ShouldUseTheLocalAccountAndBracketIpv6", RdpFile_ShouldUseTheLocalAccountAndBracketIpv6),
            ("NextVlan_ShouldTakeTheSmallestFreeTagOfTheRange", NextVlan_ShouldTakeTheSmallestFreeTagOfTheRange),
            ("ConnectAddress_ShouldPreferAUsableIpv4", ConnectAddress_ShouldPreferAUsableIpv4),
            ("""LocalAccount_ShouldQualifyALocalAccountOnly ("Administrateur", ".\\Administrateur")""", () => LocalAccount_ShouldQualifyALocalAccountOnly("Administrateur", ".\\Administrateur")),
            ("""LocalAccount_ShouldQualifyALocalAccountOnly ("LABO\\admin", "LABO\\admin")""", () => LocalAccount_ShouldQualifyALocalAccountOnly("LABO\\admin", "LABO\\admin")),
            ("""LocalAccount_ShouldQualifyALocalAccountOnly ("admin@labo.local", "admin@labo.local")""", () => LocalAccount_ShouldQualifyALocalAccountOnly("admin@labo.local", "admin@labo.local")));

        void Usable_ShouldRuleOutApipaLoopbackAndLinkLocal()
        {
            (string address, bool expected)[] table =
            [
                ("172.21.3.12", true),
                ("192.168.1.20", true),
                ("169.254.10.5", false),
                ("127.0.0.1", false),
                ("127.5.0.1", false),
                ("0.0.0.0", false),
                ("::1", false),
                ("fe80::be24:11ff:fe00:1", false),
                ("2001:db8::25", true),
                ("::ffff:169.254.1.1", false),
                ("pas-une-adresse", false),
                ("", false),
            ];
            var fautes = new List<string>();
            foreach (var (address, expected) in table)
                try { Usable_ShouldRuleOutApipaLoopbackAndLinkLocalCas(address, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({address}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void RdpFile_ShouldUseTheLocalAccountAndBracketIpv6()
        {
            var ipv4 = LaboNetwork.RdpFile("172.21.3.12", "Administrateur", "ab-test-1");
            var ipv6 = LaboNetwork.RdpFile("2001:db8::25", "Administrateur", "ab-test-1");

            Assert.Multiple(() =>
            {
                Assert.That(ipv4, Does.StartWith("full address:s:172.21.3.12:3389\r\n"));
                Assert.That(ipv4, Does.Contain("username:s:.\\Administrateur\r\n"));
                Assert.That(ipv4, Does.Contain("title:s:ab-test-1"));
                Assert.That(ipv6, Does.StartWith("full address:s:[2001:db8::25]:3389"));
            });
        }

        void NextVlan_ShouldTakeTheSmallestFreeTagOfTheRange()
        {
            Assert.Multiple(() =>
            {
                Assert.That(LaboNetwork.NextVlan(100, 110, []), Is.EqualTo(100));
                Assert.That(LaboNetwork.NextVlan(100, 110, [100, null, 101, 103, 30]), Is.EqualTo(102));
                Assert.That(LaboNetwork.NextVlan(100, 101, [100, 101]), Is.Null, "plage épuisée");
                Assert.That(LaboNetwork.NextVlan(200, 200, [100]), Is.EqualTo(200));
            });
        }

        void ConnectAddress_ShouldPreferAUsableIpv4()
        {
            Assert.Multiple(() =>
            {
                Assert.That(LaboNetwork.ConnectAddress(["fe80::1", "2001:db8::25", "169.254.3.4", "172.21.3.12"]), Is.EqualTo("172.21.3.12"));
                Assert.That(LaboNetwork.ConnectAddress(["169.254.3.4", "2001:db8::25"]), Is.EqualTo("2001:db8::25"));
                Assert.That(LaboNetwork.ConnectAddress(["169.254.3.4", "127.0.0.1"]), Is.Null, "Windows sans DHCP : pas d'adresse à donner");
            });
        }

        void LocalAccount_ShouldQualifyALocalAccountOnly(string user, string expected) =>
            Assert.That(LaboNetwork.LocalAccount(user), Is.EqualTo(expected));
    }

    private static void Usable_ShouldRuleOutApipaLoopbackAndLinkLocalCas(string address, bool expected) =>
        Assert.That(LaboNetwork.Usable(address), Is.EqualTo(expected));
}
