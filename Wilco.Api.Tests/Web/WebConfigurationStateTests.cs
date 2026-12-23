extern alias WilcoWeb;

using System.Net;
using Entities.Models;
using Entities.Services;
using Microsoft.Extensions.Logging.Abstractions;
using WilcoWeb::Wilco.Services;

namespace Wilco.Api.Tests.Web;

[TestFixture]
public sealed class WebConfigurationStateTests
{
    [Test]
    public void Apply_WhenTheApiChangesProxies_ShouldSwitchAtOnceAndRaiseChanged()
    {
        var state = new WebConfigurationState(_ => null, false) { Logger = NullLogger.Instance };
        WebConfiguration? raised = null;
        state.Changed += c => raised = c;

        var changed = state.Apply(new WebConfigurationDto { TrustedProxies = "192.0.2.10", HttpsMode = "off" });
        var again = state.Apply(new WebConfigurationDto { TrustedProxies = "192.0.2.10", HttpsMode = "off" });

        Assert.Multiple(() =>
        {
            Assert.That(changed, Is.True);
            Assert.That(again, Is.False, "même configuration : rien à refaire");
            Assert.That(state.Current.TrustedProxies, Is.EqualTo("192.0.2.10"));
            Assert.That(state.Current.ServesHttps, Is.False);
            Assert.That(raised?.Tls, Is.EqualTo(TlsMode.Off));
        });
    }

    [Test]
    public void Changed_WhenCertificateFileMissingFirstTime_ShouldRetryNextPoll()
    {
        var state = new WebConfigurationState(_ => null, false) { Logger = NullLogger.Instance };
        var raised = 0;
        // First pass: supplied certificate not readable yet, the follow-up asks for another attempt.
        state.Changed += _ =>
        {
            if (++raised == 1)
                state.RetryNextApply();
        };
        var dto = new WebConfigurationDto { HttpsMode = global::Entities.Settings.SecuritySettings.HttpsFile };

        var first = state.Apply(dto);
        var second = state.Apply(dto);
        var third = state.Apply(dto);

        Assert.Multiple(() =>
        {
            Assert.That(first, Is.True);
            Assert.That(second, Is.True, "même configuration, mais le basculement avait échoué : réessayé");
            Assert.That(third, Is.False, "basculement fait : rien à refaire");
            Assert.That(raised, Is.EqualTo(2));
        });
    }

    [Test]
    public void Current_WhenApiNeverRead_ShouldUseOldVariables()
    {
        var state = new WebConfigurationState(key => key == WebConfigurationRules.LegacyTrustedProxies ? "172.16.0.0/12" : null, false);

        Assert.That(state.Current.TrustedProxies, Is.EqualTo("172.16.0.0/12"));
    }

    [Test]
    public void OptionsFor_WhenProxiesGiven_ShouldTrustOnlyThem()
    {
        var options = HotForwardedHeadersMiddleware.OptionsFor("192.0.2.10, 172.16.0.0/12");

        Assert.Multiple(() =>
        {
            Assert.That(options.KnownProxies, Is.EqualTo(new[] { IPAddress.Parse("192.0.2.10") }));
            Assert.That(options.KnownIPNetworks.Select(n => n.ToString()), Is.EqualTo(new[] { "172.16.0.0/12" }));
        });
    }

    [Test]
    public void OptionsFor_WhenEmpty_ShouldTrustTheLoopbackOnly()
    {
        var options = HotForwardedHeadersMiddleware.OptionsFor("");

        Assert.That(options.KnownProxies.Concat(options.KnownIPNetworks.Select(n => n.BaseAddress)).All(IPAddress.IsLoopback), Is.True);
    }
}
