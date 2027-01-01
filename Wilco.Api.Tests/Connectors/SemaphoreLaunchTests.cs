using System.Net;
using Entities.Models;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Connectors;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Connectors;

/// <summary>Task sent to Semaphore: a clear refusal is a refusal; a lost or unreadable answer leaves the task possibly running, and says so.</summary>
[TestFixture]
public sealed class SemaphoreLaunchTests
{
    private const string EnvironmentBody = """{"id":4,"project_id":1,"name":"acme","json":"{\"client_code\":\"acme\"}"}""";

    /// <summary>Environment read normally; the launch of the task gets the given answer, or none (null).</summary>
    private sealed class Handler(HttpStatusCode? lancement, string corps) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Get)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(EnvironmentBody) });
            return lancement is { } statut
                ? Task.FromResult(new HttpResponseMessage(statut) { Content = new StringContent(corps) })
                : Task.FromException<HttpResponseMessage>(new HttpRequestException(HttpRequestError.ResponseEnded, "The response ended prematurely."));
        }
    }

    private static async Task<ApiException?> LancerAsync(HttpStatusCode? statut, string corps = "")
    {
        var store = Substitute.For<IIntegrationStore>();
        store.GetAsync(IntegrationType.Semaphore, Arg.Any<CancellationToken>()).Returns(new IntegrationSettings
        {
            Type = IntegrationType.Semaphore, Enabled = true, Url = "https://semaphore.test", Secret = "jeton-test", UpdatedAt = DateTimeOffset.UtcNow
        });
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(Arg.Any<string>()).Returns(_ => new HttpClient(new Handler(statut, corps)));
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(Arg.Any<SettingDefinition>()).Returns(10);
        settings.GetText(Arg.Any<SettingDefinition>()).Returns("");
        var client = new SemaphoreClient(store, new ConnectorHttp(factory, settings, TimeProvider.System), NullLogger<SemaphoreClient>.Instance);
        try
        {
            await client.StartTaskAsync(1, 7, 4, null, CancellationToken.None);
            return null;
        }
        catch (ApiException ex)
        {
            return ex;
        }
    }

    [TestCase(null, "")]
    [TestCase(HttpStatusCode.BadGateway, "")]
    [TestCase(HttpStatusCode.GatewayTimeout, "")]
    [TestCase(HttpStatusCode.RequestTimeout, "")]
    [TestCase(HttpStatusCode.Created, "<html></html>")]
    public async Task StartTaskAsync_WhenTheAnswerIsLost_ShouldSayTheTaskMayBeRunning(HttpStatusCode? statut, string corps) =>
        Assert.That(await LancerAsync(statut, corps), Is.InstanceOf<SemaphoreLaunchUnknownException>());

    [TestCase(HttpStatusCode.BadRequest)]
    [TestCase(HttpStatusCode.Unauthorized)]
    [TestCase(HttpStatusCode.Forbidden)]
    [TestCase(HttpStatusCode.NotFound)]
    public async Task StartTaskAsync_WhenSemaphoreRefuses_ShouldBeAPlainRefusal(HttpStatusCode statut) =>
        Assert.That(await LancerAsync(statut), Is.Not.Null.And.Not.InstanceOf<SemaphoreLaunchUnknownException>());
}
