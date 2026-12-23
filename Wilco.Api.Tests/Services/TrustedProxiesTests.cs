using System.Net;
using Entities.Services;
using Entities.Settings;

namespace Wilco.Api.Tests.Services;

[TestFixture]
public sealed class TrustedProxiesTests
{
    private static readonly (IPAddress, int)[] _Stack = [(IPAddress.Parse("172.18.0.3"), 16)];

    private static bool Trusts(string? setting, string caller, params (IPAddress, int)[] interfaces)
    {
        var (networks, addresses) = TrustedProxies.Resolve(setting, interfaces);
        var ip = IPAddress.Parse(caller);
        return addresses.Contains(ip) || networks.Any(n => n.Contains(ip));
    }

    [Test]
    public void Resolve_WhenSettingIsEmpty_ShouldTrustTheStackNetworkAndLoopback()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Trusts("", "172.18.0.5", _Stack), Is.True);
            Assert.That(Trusts(null, "127.0.0.1", _Stack), Is.True);
            Assert.That(Trusts("  ", "::1", _Stack), Is.True);
        });
    }

    [TestCase("192.0.2.13")]
    [TestCase("192.168.1.20")]
    [TestCase("172.19.0.5")]
    [TestCase("172.16.0.1")]
    public void Resolve_WhenSettingIsEmpty_ShouldNotTrustAPrivateAddressOutsideTheStackNetwork(string caller)
    {
        Assert.That(Trusts("", caller, _Stack), Is.False);
    }

    [Test]
    public void Resolve_WhenSettingIsFilled_ShouldTrustOnlyThatList()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Trusts("192.0.2.10, 192.168.5.0/24", "192.0.2.10", _Stack), Is.True);
            Assert.That(Trusts("192.0.2.10, 192.168.5.0/24", "192.168.5.77", _Stack), Is.True);
            Assert.That(Trusts("192.0.2.10, 192.168.5.0/24", "172.18.0.5", _Stack), Is.False);
            Assert.That(Trusts("192.0.2.10", "192.0.2.11", _Stack), Is.False);
        });
    }

    [Test]
    public void Resolve_WhenInterfacesCarryHostBits_ShouldMaskThemToTheirNetwork()
    {
        var (networks, _) = TrustedProxies.Resolve("", [(IPAddress.Parse("10.20.7.9"), 24), (IPAddress.Parse("fd00:1::5"), 64)]);

        Assert.That(networks.Select(n => $"{n.BaseAddress}/{n.PrefixLength}"), Does.Contain("10.20.7.0/24").And.Contain("fd00:1::/64"));
    }

    [Test]
    public void Resolve_WhenTheSameNetworkIsOnTwoInterfaces_ShouldListItOnce()
    {
        var (networks, _) = TrustedProxies.Resolve("", [(IPAddress.Parse("172.18.0.3"), 16), (IPAddress.Parse("172.18.0.9"), 16)]);

        Assert.That(networks.Count(n => n.BaseAddress.Equals(IPAddress.Parse("172.18.0.0"))), Is.EqualTo(1));
    }

    [TestCase("10.0.0.1, 192.168.0.0/16", null)]
    [TestCase("", null)]
    [TestCase("10.0.0.1, abc", "abc")]
    [TestCase("10.0.0.0/33", "10.0.0.0/33")]
    public void Error_WhenAnEntryIsUnreadable_ShouldNameTheFirstOne(string list, string? expected)
    {
        Assert.That(TrustedProxies.Error(list), Is.EqualTo(expected));
    }

    [Test]
    public void Validate_WhenTheProxyListHasAWrongEntry_ShouldRefuseIt()
    {
        Assert.Multiple(() =>
        {
            Assert.That(SettingRules.Validate(SecuritySettings.TrustedProxies, "10.0.0.1, nope"), Is.Not.Null);
            Assert.That(SettingRules.Validate(SecuritySettings.TrustedProxies, "10.0.0.1, 172.18.0.0/16"), Is.Null);
            Assert.That(SettingRules.Validate(SecuritySettings.TrustedProxies, ""), Is.Null);
        });
    }

    [Test]
    public void LocalInterfaces_WhenRead_ShouldNeverReturnTheLoopback()
    {
        Assert.That(TrustedProxies.LocalInterfaces().Any(i => IPAddress.IsLoopback(i.Address)), Is.False);
    }
}
