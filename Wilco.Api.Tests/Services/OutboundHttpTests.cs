using System.Net;
using Entities.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;
using Wilco.Api.Connectors;
using Wilco.Api.Extensions;
using Wilco.Api.Integrations;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     HTTP clients to a service entered by a user: the response read is bounded by the setting of the Settings page, without which
///     a service that answers endlessly would fill the API's memory.
/// </summary>
[TestFixture]
public sealed class OutboundHttpTests
{
    private static readonly string[] _Clients =
    [
        ConnectorHttp.SemaphoreClient, ConnectorHttp.GuacamoleClient, ConnectorHttp.UptimeKumaClient, TeamsNotifier.HttpClientName,
        OdooTicketService.HttpClientName, WebhookSender.HttpClientName, WebhookSender.PersonalHttpClientName, NetworkApplianceHttp.ClientName,
        NetworkApplianceHttp.GuardedClientName, NetworkApplianceHttp.GuardedInsecureClientName
    ];

    private static ServiceProvider Services(long megabytes, Func<HttpMessageHandler>? handler = null)
    {
        var settings = CatalogSettings.With((SecuritySettings.OutboundResponseMaxMegabytes, megabytes));
        var services = new ServiceCollection();
        services.AddSingleton(settings);
        services.AddSingleton(TimeProvider.System);
        services.AddIntegrationServices(new ConfigurationBuilder().Build());
        services.AddNetworkAccessServices();
        if (handler is not null)
        {
            foreach (var name in _Clients)
                services.AddHttpClient(name).ConfigurePrimaryHttpMessageHandler(handler);
        }

        return services.BuildServiceProvider();
    }

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("CreateClient_WhenAnOutboundClientIsCreated_ShouldBoundTheResponseToTheSetting", () => { CreateClient_WhenAnOutboundClientIsCreated_ShouldBoundTheResponseToTheSetting(); return Task.CompletedTask; }),
            ("SendAsync_WhenTheServiceAnswersMoreThanTheLimit_ShouldRefuseTheResponse", SendAsync_WhenTheServiceAnswersMoreThanTheLimit_ShouldRefuseTheResponse),
            ("CreateClient_WhenOdooIsCalled_ShouldNeverFollowARedirectNorReachLoopback", CreateClient_WhenOdooIsCalled_ShouldNeverFollowARedirectNorReachLoopback),
            ("CreateClient_WhenAPersonalWebhookIsCalled_ShouldRefuseAnInternalAddress", CreateClient_WhenAPersonalWebhookIsCalled_ShouldRefuseAnInternalAddress));

        // Personal webhook: separate client, without proxy, whose connection refuses any internal address (including a private one written as is).
        async Task CreateClient_WhenAPersonalWebhookIsCalled_ShouldRefuseAnInternalAddress()
        {
            using var provider = Services(32);
            var options = provider.GetRequiredService<IOptionsMonitor<HttpClientFactoryOptions>>().Get(WebhookSender.PersonalHttpClientName);
            var builder = provider.GetRequiredService<HttpMessageHandlerBuilder>();
            foreach (var action in options.HttpMessageHandlerBuilderActions)
                action(builder);
            using var primary = builder.PrimaryHandler;
            var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(WebhookSender.PersonalHttpClientName);
            using var content = new StringContent("{}");

            await Assert.ThrowsAsync<HttpRequestException>(() => client.PostAsync(new Uri("https://10.0.0.5:9/hook"), content));

            Assert.Multiple(() =>
            {
                Assert.That(primary, Is.InstanceOf<SocketsHttpHandler>());
                Assert.That((primary as SocketsHttpHandler)?.UseProxy, Is.False);
                Assert.That((primary as SocketsHttpHandler)?.ConnectCallback, Is.Not.Null);
            });
        }

        // Odoo's JSON-RPC body carries the identifier and the API key: a 307 or 308 redirect would send them to another address.
        async Task CreateClient_WhenOdooIsCalled_ShouldNeverFollowARedirectNorReachLoopback()
        {
            using var provider = Services(32);
            var options = provider.GetRequiredService<IOptionsMonitor<HttpClientFactoryOptions>>().Get(OdooTicketService.HttpClientName);
            var builder = provider.GetRequiredService<HttpMessageHandlerBuilder>();
            foreach (var action in options.HttpMessageHandlerBuilderActions)
                action(builder);
            using var primary = builder.PrimaryHandler;
            var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(OdooTicketService.HttpClientName);
            using var content = new StringContent("{}");

            var refused = await Assert.ThrowsAsync<HttpRequestException>(() => client.PostAsync(new Uri("http://127.0.0.1:9/jsonrpc"), content));

            Assert.Multiple(() =>
            {
                Assert.That(primary, Is.InstanceOf<SocketsHttpHandler>());
                Assert.That((primary as SocketsHttpHandler)?.AllowAutoRedirect, Is.False);
                Assert.That((primary as SocketsHttpHandler)?.UseProxy, Is.False);
                Assert.That(refused!.Message, Does.Contain("127.0.0.1"));
            });
        }

        void CreateClient_WhenAnOutboundClientIsCreated_ShouldBoundTheResponseToTheSetting()
        {
            using var provider = Services(32);
            var factory = provider.GetRequiredService<IHttpClientFactory>();

            Assert.Multiple(() =>
            {
                foreach (var name in _Clients)
                    Assert.That(factory.CreateClient(name).MaxResponseContentBufferSize, Is.EqualTo(32L * 1024 * 1024), name);
            });
        }

        async Task SendAsync_WhenTheServiceAnswersMoreThanTheLimit_ShouldRefuseTheResponse()
        {
            using var provider = Services(1, () => new HugeBodyHandler(3 * 1024 * 1024));
            var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(ConnectorHttp.SemaphoreClient);

            await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(new Uri("https://semaphore.test/api/ping")));
        }
    }

    private sealed class HugeBodyHandler(int size) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[size]) });
    }
}
