using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class WilcoAddressRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Normalize_WhenGivenAnAddress_ShouldKeepOnlyAUsableIpv4OrIpv6", Normalize_WhenGivenAnAddress_ShouldKeepOnlyAUsableIpv4OrIpv6),
            ("ParseClientIp_WhenReadingTheScriptAnswer_ShouldReturnOnlyAValidAddress", ParseClientIp_WhenReadingTheScriptAnswer_ShouldReturnOnlyAValidAddress),
            ("""Choose_WhenAnAddressIsForced_ShouldPreferItOverTheReadOne ("172.21.3.9", "172.21.3.2", "172.21.3.9")""", () => Choose_WhenAnAddressIsForced_ShouldPreferItOverTheReadOne("172.21.3.9", "172.21.3.2", "172.21.3.9")),
            ("""Choose_WhenAnAddressIsForced_ShouldPreferItOverTheReadOne ("", "172.21.3.2", "172.21.3.2")""", () => Choose_WhenAnAddressIsForced_ShouldPreferItOverTheReadOne("", "172.21.3.2", "172.21.3.2")),
            ("""Choose_WhenAnAddressIsForced_ShouldPreferItOverTheReadOne ("pas une adresse", "172.21.3.2", "172.21.3.2")""", () => Choose_WhenAnAddressIsForced_ShouldPreferItOverTheReadOne("pas une adresse", "172.21.3.2", "172.21.3.2")),
            ("Choose_WhenAnAddressIsForced_ShouldPreferItOverTheReadOne (null, null, null)", () => Choose_WhenAnAddressIsForced_ShouldPreferItOverTheReadOne(null, null, null)),
            ("""Choose_WhenAnAddressIsForced_ShouldPreferItOverTheReadOne ("", "127.0.0.1", null)""", () => Choose_WhenAnAddressIsForced_ShouldPreferItOverTheReadOne("", "127.0.0.1", null)));

        void Normalize_WhenGivenAnAddress_ShouldKeepOnlyAUsableIpv4OrIpv6()
        {
            (string? address, string? expected)[] table =
            [
                ("172.21.3.2", "172.21.3.2"),
                (" 172.21.3.2 ", "172.21.3.2"),
                ("2001:db8::2", "2001:db8::2"),
                ("2001:DB8:0:0::2", "2001:db8::2"),
                ("::ffff:172.21.3.2", "172.21.3.2"),
                ("010.10.3.2", null),
                ("172.21.3", null),
                ("1", null),
                ("172.21.3.256", null),
                ("127.0.0.1", null),
                ("::1", null),
                ("0.0.0.0", null),
                ("::", null),
                ("224.0.0.1", null),
                ("255.255.255.255", null),
                ("fe80::1%eth0", null),
                ("docker1", null),
                ("172.21.3.2;reboot", null),
                ("", null),
                (null, null),
            ];
            var fautes = new List<string>();
            foreach (var (address, expected) in table)
                try { Normalize_WhenGivenAnAddress_ShouldKeepOnlyAUsableIpv4OrIpv6Cas(address, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({address}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void ParseClientIp_WhenReadingTheScriptAnswer_ShouldReturnOnlyAValidAddress()
        {
            (string? output, string? expected)[] table =
            [
                ("client-ip=172.21.3.2\n", "172.21.3.2"),
                ("bonjour\nclient-ip=172.21.3.2", "172.21.3.2"),
                ("client-ip=", null),
                ("client-ip=127.0.0.1", null),
                ("client-ip=172.21.3.2 51234 22", null),
                ("172.21.3.2", null),
                ("", null),
                (null, null),
            ];
            var fautes = new List<string>();
            foreach (var (output, expected) in table)
                try { ParseClientIp_WhenReadingTheScriptAnswer_ShouldReturnOnlyAValidAddressCas(output, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({output}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Choose_WhenAnAddressIsForced_ShouldPreferItOverTheReadOne(string? forced, string? read, string? expected) =>
            Assert.That(WilcoAddressRules.Choose(forced, read), Is.EqualTo(expected));
    }

    private static void Normalize_WhenGivenAnAddress_ShouldKeepOnlyAUsableIpv4OrIpv6Cas(string? address, string? expected) =>
        Assert.That(WilcoAddressRules.Normalize(address), Is.EqualTo(expected));

    private static void ParseClientIp_WhenReadingTheScriptAnswer_ShouldReturnOnlyAValidAddressCas(string? output, string? expected) =>
        Assert.That(WilcoAddressRules.ParseClientIp(output), Is.EqualTo(expected));
}
