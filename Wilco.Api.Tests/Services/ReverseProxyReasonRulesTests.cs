using Entities.Resources;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

[TestFixture]
public sealed class ReverseProxyReasonRulesTests
{
    [TestCase("No route to host", nameof(Messages.Proxy_Reason_NoRoute))]
    [TestCase("ssh: Name or service not known", nameof(Messages.Proxy_Reason_NameUnknown))]
    [TestCase("Connection refused", nameof(Messages.Proxy_Reason_Refused))]
    [TestCase("Connection timed out", nameof(Messages.Proxy_Reason_TimedOut))]
    [TestCase("Permission denied (publickey)", nameof(Messages.Proxy_Reason_PermissionDenied))]
    [TestCase("Host key verification failed", nameof(Messages.Proxy_Reason_HostKeyFailed))]
    public void Friendly_WhenTheReasonIsCommon_ShouldGiveTheSentenceOfTheInterface(string raw, string key)
    {
        var expected = typeof(Messages).GetProperty(key)!.GetValue(null) as string;
        Assert.That(ReverseProxyReasonRules.Friendly(raw), Is.EqualTo(expected));
    }

    [Test]
    public void Friendly_WhenTheReasonIsUnknown_ShouldKeepTheRawText() =>
        Assert.That(ReverseProxyReasonRules.Friendly("Weird failure 42"), Is.EqualTo("Weird failure 42"));
}
