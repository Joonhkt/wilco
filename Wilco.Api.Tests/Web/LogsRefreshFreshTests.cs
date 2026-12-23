extern alias WilcoWeb;

using System.Net;
using System.Text;
using Entities.Models;
using Microsoft.Extensions.Configuration;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Modules.Journaux;
using ProxmoxApiClient = WilcoWeb::Wilco.Services.ProxmoxApiClient;
using ViewAsState = WilcoWeb::Wilco.Services.ViewAsState;

namespace Wilco.Api.Tests.Web;

/// <summary>Logs: "Refresh" sent a reading without "fresh" and served the recent VM reading again; the request goes all the way to the service.</summary>
[TestFixture]
public sealed class LogsRefreshFreshTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ReadLogsAsync_WhenFresh_ShouldSendFreshInTheAddress", ReadLogsAsync_WhenFresh_ShouldSendFreshInTheAddress),
            ("ReadLogsAsync_WhenNotFresh_ShouldNotSendFresh", ReadLogsAsync_WhenNotFresh_ShouldNotSendFresh),
            ("ReadAsync_WhenFreshIsAsked_ShouldPassItToTheService", ReadAsync_WhenFreshIsAsked_ShouldPassItToTheService));

        void ReadLogsAsync_WhenFresh_ShouldSendFreshInTheAddress() =>
            Assert.That(Address(new LogsQuery { Hours = 1, Fresh = true }), Does.Contain("fresh=true"));

        void ReadLogsAsync_WhenNotFresh_ShouldNotSendFresh() =>
            Assert.That(Address(new LogsQuery { Hours = 1 }), Does.Not.Contain("fresh"));

        void ReadAsync_WhenFreshIsAsked_ShouldPassItToTheService()
        {
            var logs = Substitute.For<ILogsService>();
            var controller = new LogsController(logs, Substitute.For<ILogAlertService>(), Substitute.For<ICurrentUserAccessor>(), null!);
            controller.ReadAsync(null, null, 1, null, null, null, CancellationToken.None, fresh: true).GetAwaiter().GetResult();
            logs.Received(1).ReadAsync(Arg.Is<LogsQuery>(q => q.Fresh), Arg.Any<AppUser>(), Arg.Any<CancellationToken>());
        }
    }

    private static string Address(LogsQuery query)
    {
        var handler = new CaptureHandler();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ApiBaseUrl"] = "http://api.test/api" }).Build();
        new ProxmoxApiClient(new HttpClient(handler), configuration, new ViewAsState()).ReadLogsAsync(query).GetAwaiter().GetResult();
        return handler.Uri?.ToString() ?? "";
    }

    private sealed class CaptureHandler : HttpMessageHandler
    {
        public Uri? Uri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Uri = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent("""{"success":true,"data":null,"error":null}""", Encoding.UTF8, "application/json") });
        }
    }
}
