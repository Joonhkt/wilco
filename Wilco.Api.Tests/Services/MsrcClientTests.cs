using System.Net;
using System.Text;
using Entities.Settings;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>MSRC client: a monthly document is read as a stream, under the cap for external responses (Settings › Security).</summary>
[TestFixture]
public sealed class MsrcClientTests
{
    private const string Head =
        "{\"DocumentTracking\":{\"Identification\":{\"ID\":{\"Value\":\"2026-Oct\"}},\"InitialReleaseDate\":\"2026-10-14T07:00:00Z\",\"CurrentReleaseDate\":\"2026-10-14T07:00:00Z\"},\"Padding\":\"";

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("DocumentAsync_WhenTheStreamedDocumentExceedsTheCap_ShouldRefuseIt", () => { DocumentAsync_WhenTheStreamedDocumentExceedsTheCap_ShouldRefuseIt(); return Task.CompletedTask; }),
            ("DocumentAsync_WhenUnderTheCap_ShouldReadIt", DocumentAsync_WhenUnderTheCap_ShouldReadIt));

        void DocumentAsync_WhenTheStreamedDocumentExceedsTheCap_ShouldRefuseIt()
        {
            // Without an announced length (stream), 2 MB for a 1 MB cap: the read stops at the cap.
            var json = Head + new string('x', 2 * 1024 * 1024) + "\"}";
            var client = Client(new StreamContent(new NonSeekableStream(Encoding.UTF8.GetBytes(json))));

            Assert.That(async () => await client.DocumentAsync("2026-Oct", CancellationToken.None), Throws.TypeOf<VulnerabilitySourceException>());
        }

        async Task DocumentAsync_WhenUnderTheCap_ShouldReadIt()
        {
            var client = Client(new StringContent(Head + "x\"}", Encoding.UTF8, "application/json"));

            var document = await client.DocumentAsync("2026-Oct", CancellationToken.None);

            Assert.That(document?.Id, Is.EqualTo("2026-Oct"));
        }
    }

    private static MsrcClient Client(HttpContent content)
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetText(FaillesSettings.MsrcUrl).Returns("https://api.msrc.example/");
        settings.GetInteger(FaillesSettings.TimeoutSeconds).Returns(30);
        settings.GetInteger(SecuritySettings.OutboundResponseMaxMegabytes).Returns(1);
        var http = Substitute.For<IHttpClientFactory>();
        http.CreateClient(MsrcClient.ClientName).Returns(_ => new HttpClient(new Answer(content)));
        return new MsrcClient(http, settings);
    }

    private sealed class Answer(HttpContent content) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
    }

    /// <summary>Stream without a length ("chunked" response): the cap cannot be read from the header.</summary>
    private sealed class NonSeekableStream(byte[] data) : MemoryStream(data)
    {
        public override bool CanSeek => false;
    }
}
