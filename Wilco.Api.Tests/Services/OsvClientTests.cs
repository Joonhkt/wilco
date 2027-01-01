using System.Net;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Answer of OSV in valid JSON but of another form: a failure of the source, with its reason, never an unexpected error.</summary>
[TestFixture]
public sealed class OsvClientTests
{
    private static OsvClient Client(string body)
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetText(FaillesSettings.OsvUrl).Returns("https://osv.example.org");
        settings.GetInteger(Arg.Any<SettingDefinition>()).Returns(100);
        var http = Substitute.For<IHttpClientFactory>();
        http.CreateClient(Arg.Any<string>()).Returns(_ => new HttpClient(new Answer(body)));
        return new OsvClient(http, settings);
    }

    [TestCase("[]")]
    [TestCase("3")]
    public void QueryAsync_WhenTheAnswerHasAnotherForm_ShouldFailLikeAnUnreadableSource(string body) =>
        Assert.That(async () => await Client(body).QueryAsync([new OsvQuery("Debian:12", "nginx", "1.0")], CancellationToken.None), Throws.InstanceOf<VulnerabilitySourceException>());

    [TestCase("[]")]
    [TestCase("3")]
    public void GetAsync_WhenTheAnswerHasAnotherForm_ShouldFailLikeAnUnreadableSource(string body) =>
        Assert.That(async () => await Client(body).GetAsync("CVE-1", CancellationToken.None), Throws.InstanceOf<VulnerabilitySourceException>());

    private sealed class Answer(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
    }
}
