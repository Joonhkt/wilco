using Entities.Models;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

/// <summary>SDN subnet: neither the network address nor the broadcast serves as gateway or DHCP bound (IPv4).</summary>
[TestFixture]
public sealed class SdnSubnetEdgeTests
{
    [TestCase("10.0.40.0/24", "10.0.40.0", null, null, false)]
    [TestCase("10.0.40.0/24", "10.0.40.255", null, null, false)]
    [TestCase("10.0.40.0/24", "10.0.40.1", null, null, true)]
    [TestCase("10.0.40.0/24", "10.0.40.254", null, null, true)]
    [TestCase("10.0.40.0/24", "10.0.40.1", "10.0.40.0", "10.0.40.50", false)]
    [TestCase("10.0.40.0/24", "10.0.40.1", "10.0.40.50", "10.0.40.255", false)]
    [TestCase("10.0.40.0/24", "10.0.40.1", "10.0.40.2", "10.0.40.254", true)]
    [TestCase("10.0.40.0/31", "10.0.40.0", null, null, true)]
    [TestCase("2001:db8:10::/64", "2001:db8:10::", null, null, true)]
    public void Subnet_WhenGatewayOrRangeIsNetworkOrBroadcast_ShouldRefuseIt(string cidr, string? gateway, string? start, string? end, bool valid) =>
        Assert.That(SdnValidator.Subnet(new SdnSubnetRequest { Cidr = cidr, Gateway = gateway, DhcpStart = start, DhcpEnd = end }) is null, Is.EqualTo(valid));
}
