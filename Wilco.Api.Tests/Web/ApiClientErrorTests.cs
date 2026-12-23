extern alias WilcoWeb;

using System.Net;
using System.Text;
using Microsoft.Extensions.Configuration;
using ProxmoxApiClient = WilcoWeb::Wilco.Services.ProxmoxApiClient;
using ViewAsState = WilcoWeb::Wilco.Services.ViewAsState;

namespace Wilco.Api.Tests.Web;

/// <summary>API error as seen by the front end: the API message goes through as is, never "The API answered 400".</summary>
[TestFixture]
public sealed class ApiClientErrorTests
{
    private const string FailureBody =
        """{"success":false,"data":null,"error":{"code":"VALIDATION_ERROR","message":"Confirmation invalide : saisissez le nom exact du partenaire (Nuit)."}}""";

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("DeletePartnerAsync_WhenTheApiRefusesWithNullData_ShouldShowTheRealMessage", DeletePartnerAsync_WhenTheApiRefusesWithNullData_ShouldShowTheRealMessage),
            ("GetPartnerAsync_WhenTheBodyIsNotTheContract_ShouldFallBackToTheHttpStatus", GetPartnerAsync_WhenTheBodyIsNotTheContract_ShouldFallBackToTheHttpStatus));

        // Actions without data (bool) answer "data: null" on failure: the error must not get lost while reading the data.
        void DeletePartnerAsync_WhenTheApiRefusesWithNullData_ShouldShowTheRealMessage()
        {
            var response = Client(HttpStatusCode.BadRequest, FailureBody).DeletePartnerAsync("nuit-p", "NUIT-P").GetAwaiter().GetResult();
            Assert.Multiple(() =>
            {
                Assert.That(response.Success, Is.False);
                Assert.That(response.Error?.Code, Is.EqualTo("VALIDATION_ERROR"));
                Assert.That(response.Error?.Message, Does.StartWith("Confirmation invalide"));
            });
        }

        void GetPartnerAsync_WhenTheBodyIsNotTheContract_ShouldFallBackToTheHttpStatus()
        {
            var response = Client(HttpStatusCode.BadRequest, "<html>proxy</html>").GetPartnerAsync("nuit-p").GetAwaiter().GetResult();
            Assert.Multiple(() =>
            {
                Assert.That(response.Error?.Code, Is.EqualTo("TRANSPORT_ERROR"));
                Assert.That(response.Error?.Message, Does.Contain("400"));
            });
        }
    }

    private static ProxmoxApiClient Client(HttpStatusCode status, string body)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ApiBaseUrl"] = "http://api.test/api" }).Build();
        return new ProxmoxApiClient(new HttpClient(new FixedHandler(status, body)), configuration, new ViewAsState());
    }

    private sealed class FixedHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
    }
}
