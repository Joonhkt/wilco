using Entities.Models;
using Entities.Resources;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

/// <summary>Access of a firewall and UniFi controller: input, and secret that is never sent to an address other than its own.</summary>
[TestFixture]
public sealed class NetworkAccessValidatorTests
{
    private static readonly NetworkFirewallRequest _PfSense = new()
    {
        Name = "fw-lyon", GatewayIp = "172.22.0.1", Kind = FirewallKind.PfSense, Mode = FirewallAccessMode.Api, Address = "https://172.22.0.1", Secret = "cle"
    };

    private static readonly NetworkFirewallDto _Saved = new()
    {
        Id = "fw1", Name = "fw-lyon", GatewayIp = "172.22.0.1", Kind = FirewallKind.PfSense, Mode = FirewallAccessMode.Api, Address = "https://172.22.0.1", HasSecret = true
    };

    [Test]
    public void Firewall_WhenTheRequestIsComplete_ShouldAccept()
    {
        Assert.Multiple(() =>
        {
            Assert.That(NetworkAccessValidator.Firewall(_PfSense, null), Is.Null);
            Assert.That(NetworkAccessValidator.Firewall(_PfSense with { Kind = FirewallKind.StrongSwan, Mode = FirewallAccessMode.Ssh, Address = "fw-metz", Username = "wilco", Secret = null },
                null), Is.Null);
            Assert.That(NetworkAccessValidator.Firewall(_PfSense with { Kind = FirewallKind.Stormshield, Username = "wilco-ro" }, null), Is.Null);
        });
    }

    [Test]
    public void Firewall_WhenSomethingIsMissingOrWrong_ShouldSayWhat()
    {
        Assert.Multiple(() =>
        {
            Assert.That(NetworkAccessValidator.Firewall(_PfSense with { Name = " " }, null), Is.EqualTo(Messages.Validation_Network_FirewallName));
            Assert.That(NetworkAccessValidator.Firewall(_PfSense with { GatewayIp = "172.22.0" }, null), Is.EqualTo(Messages.Validation_Network_Ip));
            Assert.That(NetworkAccessValidator.Firewall(_PfSense with { Address = "172.22.0.1" }, null), Is.EqualTo(Messages.Validation_Network_FirewallUrl));
            Assert.That(NetworkAccessValidator.Firewall(_PfSense with { Secret = null }, null), Is.EqualTo(Messages.Validation_Network_FirewallKey));
            Assert.That(NetworkAccessValidator.Firewall(_PfSense with { Kind = FirewallKind.Stormshield }, null), Is.EqualTo(Messages.Validation_Network_FirewallUser));
            Assert.That(NetworkAccessValidator.Firewall(_PfSense with { Kind = FirewallKind.StrongSwan }, null), Is.EqualTo(Messages.Validation_Network_FirewallMode));
            Assert.That(NetworkAccessValidator.Firewall(_PfSense with { Mode = FirewallAccessMode.Ssh, Address = "https://fw", Username = "wilco" }, null),
                Is.EqualTo(Messages.Validation_Network_FirewallHost));
            Assert.That(NetworkAccessValidator.Firewall(_PfSense with { Mode = FirewallAccessMode.Ssh, Address = "fw", Username = "root; reboot" }, null),
                Is.EqualTo(Messages.Validation_Network_FirewallSshUser));
            Assert.That(NetworkAccessValidator.Firewall(_PfSense with { Mode = FirewallAccessMode.Ssh, Address = "fw", Username = "wilco", Port = 70000 }, null),
                Is.EqualTo(Messages.Validation_Network_FirewallPort));
        });
    }

    [Test]
    public void Firewall_WhenTheStoredSecretWouldGoElsewhere_ShouldAskToTypeItAgain()
    {
        Assert.Multiple(() =>
        {
            Assert.That(NetworkAccessValidator.Firewall(_PfSense with { Secret = null, Name = "renommé" }, _Saved), Is.Null, "même adresse : clé gardée");
            Assert.That(NetworkAccessValidator.Firewall(_PfSense with { Secret = null, Address = "https://attaquant.example" }, _Saved),
                Is.EqualTo(Messages.Validation_Network_SecretNewDestination));
            Assert.That(NetworkAccessValidator.Firewall(_PfSense with { Secret = null, SkipTlsVerification = true }, _Saved),
                Is.EqualTo(Messages.Validation_Network_SecretNewDestination));
            Assert.That(NetworkAccessValidator.Firewall(_PfSense with { Address = "https://autre.example" }, _Saved), Is.Null, "clé retapée");
        });
    }

    [Test]
    public void Unifi_ShouldCheckUrlSiteKeyAndDestination()
    {
        var request = new NetworkUnifiRequest { Name = "UniFi Paris", Url = "https://10.0.100.1", Site = "default", ApiKey = "cle" };
        var saved = new NetworkUnifiControllerDto { Id = "u1", Name = "UniFi Paris", Url = "https://10.0.100.1", Site = "default", HasApiKey = true };

        Assert.Multiple(() =>
        {
            Assert.That(NetworkAccessValidator.Unifi(request, null), Is.Null);
            Assert.That(NetworkAccessValidator.Unifi(request with { Url = "10.0.100.1" }, null), Is.EqualTo(Messages.Validation_Network_UnifiUrl));
            Assert.That(NetworkAccessValidator.Unifi(request with { Site = "a/b" }, null), Is.EqualTo(Messages.Validation_Network_UnifiSite));
            Assert.That(NetworkAccessValidator.Unifi(request with { ApiKey = null }, null), Is.EqualTo(Messages.Validation_Network_UnifiKey));
            Assert.That(NetworkAccessValidator.Unifi(request with { ApiKey = null, Site = "lyon" }, saved), Is.Null);
            Assert.That(NetworkAccessValidator.Unifi(request with { ApiKey = null, Url = "https://ailleurs.example" }, saved), Is.EqualTo(Messages.Validation_Network_SecretNewDestination));
        });
    }

    [Test]
    public void Requests_ToString_ShouldHideTheSecret()
    {
        const string secret = "11111111-2222-3333-4444-555555555555";

        Assert.Multiple(() =>
        {
            Assert.That(_PfSense with { Secret = secret }, Has.Property("Address").EqualTo("https://172.22.0.1"));
            Assert.That((_PfSense with { Secret = secret }).ToString(), Does.Not.Contain(secret).And.Contain("***").And.Contain("https://172.22.0.1"));
            Assert.That((_PfSense with { Secret = null }).ToString(), Does.Contain("(vide)"));
            Assert.That(new NetworkUnifiRequest { Url = "https://10.0.100.1", ApiKey = secret }.ToString(), Does.Not.Contain(secret).And.Contain("***"));
            Assert.That(new Wilco.Api.Data.FirewallTarget("fw1", "fw", "172.22.0.1", FirewallKind.PfSense, FirewallAccessMode.Api, "https://fw", null, null, secret, false, null)
                .ToString(), Does.Not.Contain(secret));
            Assert.That(new Wilco.Api.Data.UnifiTarget("u1", "u", "https://u", "default", secret, false).ToString(), Does.Not.Contain(secret));
        });
    }
    [TestCase("https://127.0.0.1")]
    [TestCase("http://localhost:8443")]
    [TestCase("http://169.254.169.254/latest")]
    [TestCase("https://[::1]")]
    [TestCase("http://metadata.google.internal")]
    public void Firewall_WhenTheAddressIsLocalOrMetadataOutsideDemo_ShouldRefuseItLikeTheReverseProxy(string address)
    {
        var unifi = new NetworkUnifiRequest { Name = "UniFi Paris", Url = address, Site = "default", ApiKey = "cle" };

        Assert.Multiple(() =>
        {
            Assert.That(NetworkAccessValidator.Firewall(_PfSense with { Address = address }, null), Is.EqualTo(Messages.Validation_Webhook_Forbidden));
            Assert.That(NetworkAccessValidator.Unifi(unifi, null), Is.EqualTo(Messages.Validation_Webhook_Forbidden));
        });
    }

    [Test]
    public void Firewall_WhenAnSshHostIsLocalOutsideDemo_ShouldRefuseIt()
    {
        var ssh = _PfSense with { Kind = FirewallKind.StrongSwan, Mode = FirewallAccessMode.Ssh, Username = "wilco", Secret = null };

        Assert.Multiple(() =>
        {
            Assert.That(NetworkAccessValidator.Firewall(ssh with { Address = "127.0.0.1" }, null), Is.EqualTo(Messages.Validation_Webhook_Forbidden));
            Assert.That(NetworkAccessValidator.Firewall(ssh with { Address = "localhost" }, null), Is.EqualTo(Messages.Validation_Webhook_Forbidden));
            Assert.That(NetworkAccessValidator.Firewall(ssh with { Address = "fw-metz" }, null), Is.Null);
        });
    }

    [Test]
    public void Firewall_WhenTheAddressIsLocalInTheDemo_ShouldAcceptTheFakeAppliances()
    {
        var unifi = new NetworkUnifiRequest { Name = "UniFi Paris", Url = "http://127.0.0.1:8090/unifi", Site = "default", ApiKey = "cle" };

        Assert.Multiple(() =>
        {
            Assert.That(NetworkAccessValidator.Firewall(_PfSense with { Address = "http://127.0.0.1:8090/pfsense" }, null, allowLocalHosts: true), Is.Null);
            Assert.That(NetworkAccessValidator.Firewall(_PfSense with { Kind = FirewallKind.StrongSwan, Mode = FirewallAccessMode.Ssh, Address = "localhost", Username = "wilco", Secret = null },
                null, allowLocalHosts: true), Is.Null);
            Assert.That(NetworkAccessValidator.Unifi(unifi, null, allowLocalHosts: true), Is.Null);
        });
    }
}
