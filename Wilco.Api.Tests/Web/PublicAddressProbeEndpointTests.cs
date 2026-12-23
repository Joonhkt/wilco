extern alias WilcoWeb;

using System.Net;
using System.Text;
using PublicAddressProbeEndpoint = WilcoWeb::Wilco.Services.PublicAddressProbeEndpoint;

namespace Wilco.Api.Tests.Web;

/// <summary>Anonymous challenge of the application address: a failure of the API call counts as "no", never an internal error.</summary>
[TestFixture]
public sealed class PublicAddressProbeEndpointTests
{
    private const string Nonce = "0123456789abcdef0123456789abcdef";

    [TestCase(HttpStatusCode.OK, """{"match":true}""", true)]
    [TestCase(HttpStatusCode.OK, """{"match":false}""", false)]
    [TestCase(HttpStatusCode.OK, "<html>proxy</html>", false)]
    [TestCase(HttpStatusCode.OK, "", false)]
    [TestCase(HttpStatusCode.BadGateway, """{"match":true}""", false)]
    public async Task MatchesAsync_WhenTheApiAnswers_ShouldSayYesOnlyOnItsOwnYes(HttpStatusCode status, string body, bool expected)
    {
        string? asked = null;
        using var client = new HttpClient(new Handler(request =>
        {
            asked = request.RequestUri!.AbsoluteUri;
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, body.StartsWith('<') ? "text/html" : "application/json") };
        }));

        var match = await PublicAddressProbeEndpoint.MatchesAsync(client, "http://api.test/api/", Nonce, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(match, Is.EqualTo(expected));
            Assert.That(asked, Is.EqualTo($"http://api.test/api/public-address/probe/{Nonce}"));
        });
    }

    [Test]
    public async Task MatchesAsync_WhenTheApiIsTooSlowOrUnreachable_ShouldSayNo()
    {
        using var slow = new HttpClient(new Handler(_ => throw new TaskCanceledException("délai dépassé")));
        using var down = new HttpClient(new Handler(_ => throw new HttpRequestException("refusé")));

        var whenSlow = await PublicAddressProbeEndpoint.MatchesAsync(slow, "http://api.test/api", Nonce, CancellationToken.None);
        var whenDown = await PublicAddressProbeEndpoint.MatchesAsync(down, "http://api.test/api", Nonce, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(whenSlow, Is.False, "délai dépassé");
            Assert.That(whenDown, Is.False, "API injoignable");
        });
    }

    [Test]
    public void MatchesAsync_WhenTheCallerLeaves_ShouldStop()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        using var client = new HttpClient(new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK)));

        Assert.That(async () => await PublicAddressProbeEndpoint.MatchesAsync(client, "http://api.test/api", Nonce, cancelled.Token), Throws.InstanceOf<OperationCanceledException>());
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(answer(request));
    }
}
