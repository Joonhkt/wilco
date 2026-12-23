using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>The token of Loki, Prometheus or Grafana only goes to the origin it was given for.</summary>
[TestFixture]
public sealed class BoundSecretRulesTests
{
    [TestCase("https://loki.example.com:3100", "https://loki.example.com:3100/", true)]
    [TestCase("https://loki.example.com:3100", "https://LOKI.example.com:3100/x", true)]
    [TestCase("https://loki.example.com:3100", "https://autre.example.com:3100", false)]
    [TestCase("https://loki.example.com:3100", "http://loki.example.com:3100", false)]
    [TestCase("https://loki.example.com:3100", "https://loki.example.com:3200", false)]
    [TestCase("", "https://loki.example.com", false)]
    [TestCase("", "", true)]
    public void SameOrigin_WhenTheAddressChanges_ShouldTellIfTheSecretStays(string before, string after, bool expected) =>
        Assert.That(BoundSecretRules.SameOrigin(before, after), Is.EqualTo(expected));
}
