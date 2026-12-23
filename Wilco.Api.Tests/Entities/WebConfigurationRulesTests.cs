using Entities.Models;
using Entities.Services;
using Entities.Settings;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class WebConfigurationRulesTests
{
    private static Func<string, string?> Legacy(params (string Key, string Value)[] values) =>
        key => values.FirstOrDefault(v => v.Key == key).Value;

    private static readonly Func<string, string?> _None = _ => null;

    [Test]
    public void Resolve_WhenApiNotReadAndNoOldVariable_ShouldServeWilcoCertificateTrustingLoopbackOnly()
    {
        var configuration = WebConfigurationRules.Resolve(null, _None, false);

        Assert.Multiple(() =>
        {
            Assert.That(configuration.Tls, Is.EqualTo(TlsMode.Auto));
            Assert.That(configuration.ServesHttps, Is.True);
            Assert.That(configuration.TrustedProxies, Is.Empty);
            Assert.That(configuration.CertificateNames, Is.EqualTo(new[] { "localhost" }));
            Assert.That(configuration.LegacyKeys, Is.Empty);
        });
    }

    [Test]
    public void Resolve_WhenSettingsAreSet_ShouldWinOverOldVariables()
    {
        var api = new WebConfigurationDto
        {
            PublicUrl = "https://wilco.example.com", TrustedProxies = "192.0.2.10", HttpsMode = SecuritySettings.HttpsProxy, CertificateNames = "wilco.lan"
        };
        var legacy = Legacy((WebConfigurationRules.LegacyTrustedProxies, "10.0.0.9"), (WebConfigurationRules.LegacyTlsNames, "old.lan"),
            (WebConfigurationRules.LegacyPublicUrl, "https://old.example.com"));

        var configuration = WebConfigurationRules.Resolve(api, legacy, false);

        Assert.Multiple(() =>
        {
            Assert.That(configuration.Tls, Is.EqualTo(TlsMode.Off));
            Assert.That(configuration.UseHsts, Is.False);
            Assert.That(configuration.TrustedProxies, Is.EqualTo("192.0.2.10"));
            Assert.That(configuration.PublicUrl, Is.EqualTo("https://wilco.example.com"));
            Assert.That(configuration.CertificateNames, Is.EqualTo(new[] { "localhost", "wilco.example.com", "wilco.lan" }));
            Assert.That(configuration.LegacyKeys, Is.Empty);
        });
    }

    [Test]
    public void Resolve_WhenSettingsEmpty_ShouldReadOldVariablesAndSaySo()
    {
        var legacy = Legacy((WebConfigurationRules.LegacyTrustedProxies, "10.0.0.9"), (WebConfigurationRules.LegacyTlsNames, "198.51.100.2"),
            (WebConfigurationRules.LegacyPublicUrl, "https://labo.example.com:8082"), (WebConfigurationRules.LegacyTlsMode, "off"));

        var configuration = WebConfigurationRules.Resolve(new WebConfigurationDto { HttpsMode = SecuritySettings.HttpsWilco }, legacy, false);

        Assert.Multiple(() =>
        {
            Assert.That(configuration.Tls, Is.EqualTo(TlsMode.Off), "réglage au défaut : l'ancienne variable dit ce que servait l'installation");
            Assert.That(configuration.TrustedProxies, Is.EqualTo("10.0.0.9"));
            Assert.That(configuration.CertificateNames, Is.EqualTo(new[] { "198.51.100.2", "labo.example.com", "localhost" }));
            Assert.That(configuration.LegacyKeys, Is.EquivalentTo(WebConfigurationRules.LegacyKeys));
        });
    }

    [Test]
    public void Resolve_WhenOldModeEqualsTheSetting_ShouldNotCountAsOldVariable()
    {
        var configuration = WebConfigurationRules.Resolve(new WebConfigurationDto { HttpsMode = "auto" }, Legacy((WebConfigurationRules.LegacyTlsMode, "auto")), false);

        Assert.That(configuration.LegacyKeys, Is.Empty);
    }

    [Test]
    public void Resolve_WhenSettingSaysProxyButOldVariableSaysAuto_ShouldFollowTheSetting()
    {
        var configuration = WebConfigurationRules.Resolve(new WebConfigurationDto { HttpsMode = "off" }, Legacy((WebConfigurationRules.LegacyTlsMode, "auto")), false);

        Assert.That(configuration.Tls, Is.EqualTo(TlsMode.Off));
    }

    [Test]
    public void Resolve_WhenOldFileMode_ShouldKeepTheGivenCertificateWithHsts()
    {
        var configuration = WebConfigurationRules.Resolve(new WebConfigurationDto { HttpsMode = "off" }, Legacy((WebConfigurationRules.LegacyTlsMode, "file")), false);

        Assert.Multiple(() =>
        {
            Assert.That(configuration.Tls, Is.EqualTo(TlsMode.File));
            Assert.That(configuration.UseHsts, Is.True);
            Assert.That(configuration.LegacyKeys, Does.Contain(WebConfigurationRules.LegacyTlsMode));
        });
    }

    [Test]
    public void Resolve_WhenDevelopmentWithoutOldMode_ShouldNotServeHttps() =>
        Assert.That(WebConfigurationRules.Resolve(new WebConfigurationDto { HttpsMode = "auto" }, _None, true).ServesHttps, Is.False);

    [Test]
    public void Resolve_WhenOldModeUnknown_ShouldStop() =>
        Assert.Throws<InvalidOperationException>(() => WebConfigurationRules.Resolve(null, Legacy((WebConfigurationRules.LegacyTlsMode, "maybe")), false));

    [Test]
    public void Resolve_WhenSettingModeUnknown_ShouldFallBackToTheDefault() =>
        Assert.That(WebConfigurationRules.Resolve(new WebConfigurationDto { HttpsMode = "bizarre" }, _None, false).Tls, Is.EqualTo(TlsMode.Auto));

    [TestCase(null, null)]
    [TestCase("wilco.lan, 198.51.100.2 ,*.example.com", null)]
    [TestCase("wilco.lan,bad_name", "bad_name")]
    [TestCase("ok.lan;-dash.lan", "-dash.lan")]
    [TestCase("fe80::1", null)]
    public void CertificateNamesError_WhenNamesGiven_ShouldPointAtTheFirstWrongOne(string? names, string? expected) =>
        Assert.That(WebConfigurationRules.CertificateNamesError(names), Is.EqualTo(expected));
}

[TestFixture]
public sealed class AuthModeRulesTests
{
    [TestCase(null, false)]
    [TestCase("", false)]
    [TestCase("Local", false)]
    [TestCase("local", false)]
    [TestCase("Dev", true)]
    [TestCase(" dev ", true)]
    public void IsDev_WhenModeGiven_ShouldOnlyBeTrueForDev(string? mode, bool expected) =>
        Assert.That(AuthModeRules.IsDev(mode), Is.EqualTo(expected));

    [Test]
    public void IsDev_WhenModeUnknown_ShouldStop() => Assert.Throws<InvalidOperationException>(() => AuthModeRules.IsDev("Entr"));

    [Test]
    public void Resolve_WhenTheSettingIsFile_ShouldServeTheProvidedCertificateWithoutAnOldVariable()
    {
        var api = new WebConfigurationDto { HttpsMode = SecuritySettings.HttpsFile };

        var configuration = WebConfigurationRules.Resolve(api, _ => null, false);

        Assert.Multiple(() =>
        {
            Assert.That(configuration.Tls, Is.EqualTo(TlsMode.File));
            Assert.That(configuration.ServesHttps, Is.True);
            Assert.That(configuration.LegacyKeys, Is.Empty);
        });
    }
}
