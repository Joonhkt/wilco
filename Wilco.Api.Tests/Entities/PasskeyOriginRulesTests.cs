using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class PasskeyOriginRulesTests
{
    [TestCase("https://198.51.100.2:8082")]
    [TestCase("https://[::1]:8082")]
    public void Error_WhenIpAddress_ShouldRefuse(string origin) => Assert.That(PasskeyOriginRules.Error(origin), Does.StartWith("Adresse des passkeys : une adresse https avec un nom de domai"));

    [Test]
    public void Error_WhenHttp_ShouldRefuse() => Assert.That(PasskeyOriginRules.Error("http://wilco.example.com"), Does.StartWith("Adresse des passkeys : une adresse https avec un nom de domai"));

    [TestCase("https://wilco")]
    [TestCase("wilco")]
    public void Error_WhenHostWithoutDot_ShouldRefuse(string origin) => Assert.That(PasskeyOriginRules.Error(origin), Does.StartWith("Adresse des passkeys : une adresse https avec un nom de domai"));

    [Test]
    public void Error_WhenPathOrQuery_ShouldRefuse() => Assert.Multiple(() =>
    {
        Assert.That(PasskeyOriginRules.Error("https://wilco.example.com/app"), Does.StartWith("Adresse des passkeys : une adresse https avec un nom de domai"));
        Assert.That(PasskeyOriginRules.Error("https://wilco.example.com/?a=1"), Does.StartWith("Adresse des passkeys : une adresse https avec un nom de domai"));
    });

    [TestCase("https://wilco.example.com:8443")]
    [TestCase("https://wilco.example.com")]
    [TestCase("https://wilco.example.com/")]
    public void Error_WhenHttpsDomainWithPort_ShouldAccept(string origin) => Assert.That(PasskeyOriginRules.Error(origin), Is.Null);

    [TestCase("")]
    [TestCase(null)]
    [TestCase("  ")]
    public void Error_WhenEmpty_ShouldAccept(string? origin) => Assert.That(PasskeyOriginRules.Error(origin), Is.Null);
}
