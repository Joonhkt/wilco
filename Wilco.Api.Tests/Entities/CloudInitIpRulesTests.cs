using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Static cloud-init IPs: changed addresses to check, free IP suggested.</summary>
[TestFixture]
public sealed class CloudInitIpRulesTests
{
    private static CloudInitNicDto Was(string key, CloudInitAddressMode mode, string? address) => new() { Key = key, Mode = mode, Address = address };

    private static CloudInitNicRequest Wants(string key, CloudInitAddressMode mode, string? address) => new() { Key = key, Mode = mode, Address = address };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("FreeOctet_WhenFieldHoldsFirstFree_ShouldProposeNext", FreeOctet_WhenFieldHoldsFirstFree_ShouldProposeNext),
            ("ChangedAddresses_WhenDhcpBecomesStatic_ShouldReturnTheNewIp", ChangedAddresses_WhenDhcpBecomesStatic_ShouldReturnTheNewIp),
            ("ChangedAddresses_WhenAddressKept_ShouldNotRecheckIt", ChangedAddresses_WhenAddressKept_ShouldNotRecheckIt),
            ("ChangedAddresses_WhenNotStatic_ShouldBeEmpty", ChangedAddresses_WhenNotStatic_ShouldBeEmpty));

        void FreeOctet_WhenFieldHoldsFirstFree_ShouldProposeNext()
        {
            var vnet = new NewVmVnetDto { Prefix = "198.51.100", FreeOctets = [40, 41, 42] };
            Assert.Multiple(() =>
            {
                Assert.That(CloudInitIpRules.FreeOctet(vnet, null), Is.EqualTo(40));
                Assert.That(CloudInitIpRules.FreeOctet(vnet, "198.51.100.40/24"), Is.EqualTo(41));
                Assert.That(CloudInitIpRules.FreeOctet(vnet with { FreeOctets = [] }, null), Is.Null);
            });
        }

        void ChangedAddresses_WhenDhcpBecomesStatic_ShouldReturnTheNewIp() =>
            Assert.That(CloudInitIpRules.ChangedAddresses([Was("net0", CloudInitAddressMode.Dhcp, null)], [Wants("net0", CloudInitAddressMode.Static, "198.51.100.41/24")]),
                Is.EqualTo(new[] { "198.51.100.41" }));

        void ChangedAddresses_WhenAddressKept_ShouldNotRecheckIt() =>
            Assert.That(CloudInitIpRules.ChangedAddresses([Was("net0", CloudInitAddressMode.Static, "198.51.100.41/24")], [Wants("net0", CloudInitAddressMode.Static, "198.51.100.41/24")]),
                Is.Empty);

        void ChangedAddresses_WhenNotStatic_ShouldBeEmpty() =>
            Assert.That(CloudInitIpRules.ChangedAddresses([Was("net0", CloudInitAddressMode.Static, "198.51.100.41/24")], [Wants("net0", CloudInitAddressMode.Dhcp, null)]), Is.Empty);
    }
}
