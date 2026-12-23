using System.Net;
using Entities.Settings;
using Wilco.Api.Modules.Grafana;
using Wilco.Api.Modules.Journaux;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>The reasons returned by the Loki and Grafana clients show as is in Settings: in the person's language.</summary>
[TestFixture]
public sealed class ObservabiliteClientsMessagesTests
{
    private const string French = @"[éèêàùç]|répondu|absent|réglé|temps|coffre";

    private sealed class Answer(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent("{}") });
    }

    private static IHttpClientFactory Http(HttpStatusCode status)
    {
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(Arg.Any<string>()).Returns(_ => new HttpClient(new Answer(status)));
        return factory;
    }

    private static ISettingsService Settings()
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetText(GrafanaSettings.Url).Returns("https://grafana.example.test");
        settings.GetText(LokiSettings.Url).Returns("https://loki.example.test");
        settings.GetText(LokiSettings.Auth).Returns("bearer");
        settings.GetText(LokiSettings.OrgId).Returns("");
        settings.GetInteger(Arg.Any<SettingDefinition>()).Returns(c => long.Parse(c.Arg<SettingDefinition>().Default, System.Globalization.CultureInfo.InvariantCulture));
        return settings;
    }

    [Test]
    [SetCulture("en-US")]
    [SetUICulture("en-US")]
    public async Task MessagesSontEnAnglaisEnCultureAnglaise()
    {
        var tokens = Substitute.For<IGrafanaTokenStore>();
        tokens.GetAsync(Arg.Any<CancellationToken>()).Returns("token-123456");
        var noToken = Substitute.For<IGrafanaTokenStore>();
        noToken.GetAsync(Arg.Any<CancellationToken>()).Returns((string?)null);
        var credential = Substitute.For<ILokiCredentialStore>();
        credential.GetAsync(Arg.Any<CancellationToken>()).Returns("secret-123456");
        var noCredential = Substitute.For<ILokiCredentialStore>();
        noCredential.GetAsync(Arg.Any<CancellationToken>()).Returns((string?)null);

        var grafanaRefused = await Assert.ThrowsAsync<HttpRequestException>(async () => await new GrafanaClient(Http(HttpStatusCode.Unauthorized), Settings(), tokens).EnsureFolderAsync(CancellationToken.None));
        var grafanaNoToken = await Assert.ThrowsAsync<HttpRequestException>(async () => await new GrafanaClient(Http(HttpStatusCode.OK), Settings(), noToken).EnsureFolderAsync(CancellationToken.None));
        var lokiRefused = await new LokiClient(Http(HttpStatusCode.Unauthorized), Settings(), credential).TestAsync(CancellationToken.None);
        var lokiNoCredential = await new LokiClient(Http(HttpStatusCode.OK), Settings(), noCredential).TestAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(grafanaRefused!.Message, Does.Contain("401").And.Not.Match(French));
            Assert.That(grafanaNoToken!.Message, Does.Not.Match(French));
            Assert.That(lokiRefused, Does.Contain("401").And.Not.Match(French));
            Assert.That(lokiNoCredential, Does.Not.Match(French));
        });
    }
}
