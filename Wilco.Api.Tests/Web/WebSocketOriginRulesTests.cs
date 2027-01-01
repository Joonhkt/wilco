extern alias WilcoWeb;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Configuration;
using WilcoWeb::Wilco.Services;

namespace Wilco.Api.Tests.Web;

[TestFixture]
public sealed class WebSocketOriginRulesTests
{
    private static readonly string[] _Names = ["198.51.100.2", "host.example.local", "localhost"];

    [TestCase("https://wilco.example.org", "https://wilco.example.org/", null, true)]
    [TestCase("https://evil.example", "https://wilco.example.org", null, false)]
    [TestCase("https://lab.local:8082", "https://wilco.example.org", "https://lab.local:8082", true)]
    [TestCase("https://evil.example", "https://wilco.example.org", "*", true)]
    [TestCase("", "https://wilco.example.org", null, true, TestName = "NoOriginHeader_NotABrowser")]
    [TestCase("https://198.51.100.2:8443", "https://wilco.example.org", null, true, TestName = "IpInTlsNames_PublishedPort_Allowed")]
    [TestCase("https://HOST.example.local:8443", "https://wilco.example.org", null, true, TestName = "NameInTlsNames_CaseInsensitive")]
    [TestCase("https://198.51.100.2:9999", "https://wilco.example.org", null, false, TestName = "IpInTlsNames_OtherPort_Refused")]
    [TestCase("https://198.51.100.3:8443", "https://wilco.example.org", null, false, TestName = "IpNotInTlsNames_Refused")]
    [TestCase("http://198.51.100.2:8443", "https://wilco.example.org", null, false, TestName = "IpInTlsNames_PlainHttp_Refused")]
    [TestCase("https://evil.example:8443", "https://wilco.example.org", null, false, TestName = "ForeignOrigin_Refused")]
    public void Allowed_WhenOriginComparedToConfiguration_ShouldLimitToIt(string origin, string? publicUrl, string? extras, bool expected) =>
        Assert.That(WebSocketOriginRules.Allowed(origin, publicUrl, _Names, [8443], extras), Is.EqualTo(expected));

    [Test]
    public void Allowed_WhenNothingConfigured_ShouldLeaveTheDefaultSameHostCheck() =>
        Assert.That(WebSocketOriginRules.Allowed("https://evil.example", null, [], [8443], null), Is.True);

    /// <summary>wilco opened by its IP while the address typed in the wizard is a name: the live page works all the same.</summary>
    [TestCase("https://198.51.100.9:8443", StatusCodes.Status200OK)]
    [TestCase("https://evil.example:8443", StatusCodes.Status403Forbidden)]
    public async Task InvokeAsync_WhenTheBrowserIsNotOnThePublicAddress_ShouldOnlyAcceptItsOwnHost(string origin, int expected)
    {
        var state = new WebConfigurationState(_ => null, false);
        state.Apply(new WebConfigurationDto { PublicUrl = "https://wilco.example.org" });
        var context = new DefaultHttpContext();
        context.Features.Set(Substitute.For<IHttpWebSocketFeature>());
        context.Features.Get<IHttpWebSocketFeature>()!.IsWebSocketRequest.Returns(true);
        context.Request.Host = new HostString("198.51.100.9:8443");
        context.Request.Headers.Origin = origin;

        await new WebSocketOriginMiddleware(_ => Task.CompletedTask, state, new ConfigurationBuilder().Build()).InvokeAsync(context);

        Assert.That(context.Response.StatusCode, Is.EqualTo(expected));
    }
}
