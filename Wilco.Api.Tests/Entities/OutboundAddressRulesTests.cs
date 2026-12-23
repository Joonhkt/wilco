using System.Net;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Wilco.Api.Integrations;

namespace Wilco.Api.Tests.Entities;

/// <summary>Outbound HTTP to a typed address (webhooks, Teams): no loopback, link-local or metadata, at input and at connection.</summary>
[TestFixture]
public sealed class OutboundAddressRulesTests
{
    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("IsForbidden_WhenLoopbackLinkLocalOrMetadata_ShouldRefuse", () => { IsForbidden_WhenLoopbackLinkLocalOrMetadata_ShouldRefuse(); return Task.CompletedTask; }),
            ("IsForbidden_WhenPublicOrPrivateLan_ShouldAllow", () => { IsForbidden_WhenPublicOrPrivateLan_ShouldAllow(); return Task.CompletedTask; }),
            ("Validate_WhenWebhookTargetsMetadataOrLoopback_ShouldRefuse", () => { Validate_WhenWebhookTargetsMetadataOrLoopback_ShouldRefuse(); return Task.CompletedTask; }),
            ("ResolveAllowedAsync_WhenNameResolvesToAForbiddenAddress_ShouldRefuse", ResolveAllowedAsync_WhenNameResolvesToAForbiddenAddress_ShouldRefuse),
            ("ResolveAllowedAsync_WhenNameResolvesToLanOrPublic_ShouldKeepTheCheckedAddresses", ResolveAllowedAsync_WhenNameResolvesToLanOrPublic_ShouldKeepTheCheckedAddresses));

        void IsForbidden_WhenLoopbackLinkLocalOrMetadata_ShouldRefuse()
        {
            string[] refused =
            [
                "169.254.169.254", "169.254.1.1", "127.0.0.1", "127.8.8.8", "0.0.0.0", "::1", "::", "fe80::1", "::ffff:169.254.169.254",
                "::ffff:127.0.0.1", "64:ff9b::a9fe:a9fe", "fd00:ec2::254", "100.100.100.200", "168.63.129.16", "224.0.0.1", "255.255.255.255", "ff02::1"
            ];
            Assert.Multiple(() =>
            {
                foreach (var ip in refused)
                    Assert.That(OutboundAddressRules.IsForbidden(IPAddress.Parse(ip)), Is.True, ip);
            });
        }

        void IsForbidden_WhenPublicOrPrivateLan_ShouldAllow()
        {
            string[] allowed = ["10.0.42.98", "192.168.1.10", "172.16.0.5", "8.8.8.8", "2001:4860::8888", "fd12:3456::1", "100.64.0.1"];
            Assert.Multiple(() =>
            {
                foreach (var ip in allowed)
                    Assert.That(OutboundAddressRules.IsForbidden(IPAddress.Parse(ip)), Is.False, ip);
            });
        }

        void Validate_WhenWebhookTargetsMetadataOrLoopback_ShouldRefuse()
        {
            WebhookRequest With(string url) => new() { Name = "CI", Format = WebhookFormat.Json, Url = url };
            string[] refused =
            [
                "http://169.254.169.254/latest/meta-data/", "http://127.0.0.1:8080/x", "http://localhost/x", "http://api.localhost/x",
                "http://[::1]/x", "http://[fe80::1]/x", "http://metadata.google.internal/computeMetadata/v1/", "http://0x7f000001/x",
                "http://2852039166/x"
            ];
            Assert.Multiple(() =>
            {
                foreach (var url in refused)
                    Assert.That(WebhookValidator.Validate(With(url), null), Is.EqualTo(Messages.Validation_Webhook_Forbidden), url);
                Assert.That(WebhookValidator.Validate(With("http://10.0.42.98:8080/hook"), null), Is.Null, "réseau privé permis (http:// en interne)");
                Assert.That(WebhookValidator.Validate(With("https://hooks.slack.com/services/x"), null), Is.Null);
            });
        }

        async Task ResolveAllowedAsync_WhenNameResolvesToAForbiddenAddress_ShouldRefuse()
        {
            // DNS rebinding: a harmless name pointing to the metadata (or mixing it in among others) is refused at connection.
            Task<IPAddress[]> Rebound(string host, CancellationToken ct) => Task.FromResult(new[] { IPAddress.Parse("8.8.8.8"), IPAddress.Parse("169.254.169.254") });
            Task<IPAddress[]> Nothing(string host, CancellationToken ct) => Task.FromResult(Array.Empty<IPAddress>());

            var rebound = await Assert.ThrowsAsync<HttpRequestException>(() => WebhookSender.ResolveAllowedAsync("hooks.test", Rebound, CancellationToken.None));
            var loopback = await Assert.ThrowsAsync<HttpRequestException>(() => WebhookSender.ResolveAllowedAsync("[::1]", Nothing, CancellationToken.None));
            var localhost = await Assert.ThrowsAsync<HttpRequestException>(() => WebhookSender.ResolveAllowedAsync("localhost", Nothing, CancellationToken.None));
            var empty = await Assert.ThrowsAsync<HttpRequestException>(() => WebhookSender.ResolveAllowedAsync("hooks.test", Nothing, CancellationToken.None));
            Assert.Multiple(() =>
            {
                Assert.That(rebound!.Message, Does.Contain("hooks.test"));
                Assert.That(new[] { loopback, localhost, empty }, Is.All.Not.Null);
            });
        }

        async Task ResolveAllowedAsync_WhenNameResolvesToLanOrPublic_ShouldKeepTheCheckedAddresses()
        {
            IPAddress[] resolved = [IPAddress.Parse("10.0.42.98"), IPAddress.Parse("2001:db8::5")];
            var addresses = await WebhookSender.ResolveAllowedAsync("gitlab.lan", (_, _) => Task.FromResult(resolved), CancellationToken.None);

            Assert.That(addresses, Is.EqualTo(resolved));
        }
    }

    [TestCase("https://hooks.example.com/x", "", true)]
    [TestCase("http://hooks.example.com/x", "", false)]
    [TestCase("https://10.0.0.5/hook", "", false)]
    [TestCase("https://[fd00::5]/hook", "", false)]
    [TestCase("https://100.64.1.2/hook", "", false)]
    [TestCase("https://10.0.0.5/hook", "gitlab.lan, 10.0.0.5", true)]
    [TestCase("https://localhost/hook", "localhost", false)]
    public void IsAllowedPersonalWebhook_WhenAddressIsGiven_ShouldAllowOnlyHttpsPublicOrListed(string url, string allowList, bool allowed)
    {
        Assert.That(OutboundAddressRules.IsAllowedPersonalWebhook(new Uri(url), allowList), Is.EqualTo(allowed));
    }

    [TestCase("hooks.example.com", "203.0.113.7", "", true)]
    [TestCase("hooks.example.com", "192.168.1.9", "", false)]
    [TestCase("gitlab.lan", "10.0.42.98", "gitlab.lan", true)]
    [TestCase("gitlab.lan", "127.0.0.1", "gitlab.lan", false)]
    public void IsAllowedPersonalAddresses_WhenNameResolves_ShouldRefuseInternalUnlessListed(string host, string address, string allowList, bool allowed)
    {
        Assert.That(OutboundAddressRules.IsAllowedPersonalAddresses(host, [IPAddress.Parse(address)], allowList), Is.EqualTo(allowed));
    }
}
