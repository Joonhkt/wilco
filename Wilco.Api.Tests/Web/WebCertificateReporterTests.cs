extern alias WilcoWeb;

using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using UiAuthenticationOptions = WilcoWeb::Wilco.Services.Auth.UiAuthenticationOptions;
using WebCertificateReporter = WilcoWeb::Wilco.Services.WebCertificateReporter;
using WebConfigurationState = WilcoWeb::Wilco.Services.WebConfigurationState;
using WilcoCertificateStore = WilcoWeb::Wilco.Services.WilcoCertificateStore;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Sending the interface certificate to the API: a 401/403 refusal is not retried (each attempt would leave an audit line),
///     and without a signing key (Dev mode) the API is not called.
/// </summary>
[TestFixture]
public sealed class WebCertificateReporterTests
{
    private sealed class Counting(HttpStatusCode status) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(status));
        }
    }

    private static WebCertificateReporter Reporter(Counting handler, string? key, string mode)
    {
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(Arg.Any<string>()).Returns(_ => new HttpClient(handler, false));
        var directory = Directory.CreateTempSubdirectory("reporter-").FullName;
        var store = new WilcoCertificateStore(global::Entities.Services.TlsMode.Auto, () => null, directory, null);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ApiBaseUrl"] = "http://api.test/api" }).Build();
        return new WebCertificateReporter(store, new WebConfigurationState(_ => null, true), factory, config,
            Options.Create(new UiAuthenticationOptions { Mode = mode, LocalSigningKey = key }), TimeProvider.System, NullLogger<WebCertificateReporter>.Instance);
    }

    [TestCase(HttpStatusCode.Forbidden)]
    [TestCase(HttpStatusCode.Unauthorized)]
    public async Task Send_WhenTheApiRefusesTheInterface_ShouldAnswerDoneSoItIsNotRetried(HttpStatusCode status)
    {
        var handler = new Counting(status);
        using var reporter = Reporter(handler, Convert.ToBase64String(new byte[64]), "");

        var done = await reporter.SendAsync(null, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(done, Is.True, "un refus de droit ne se règle pas en réessayant");
            Assert.That(handler.Calls, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task Send_WhenTheApiIsDown_ShouldAnswerNotDoneToRetryLater()
    {
        var handler = new Counting(HttpStatusCode.BadGateway);
        using var reporter = Reporter(handler, Convert.ToBase64String(new byte[64]), "");

        Assert.That(await reporter.SendAsync(null, CancellationToken.None), Is.False);
    }

    [Test]
    public async Task Send_WhenThereIsNoSigningKeyInDevMode_ShouldNotCallTheApi()
    {
        var handler = new Counting(HttpStatusCode.Forbidden);
        using var reporter = Reporter(handler, null, "Dev");

        var done = await reporter.SendAsync(null, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(done, Is.True);
            Assert.That(handler.Calls, Is.Zero, "l'API refuserait l'appel et l'inscrirait à l'audit à chaque minute");
        });
    }
}
