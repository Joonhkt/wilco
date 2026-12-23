extern alias WilcoWeb;

using System.Net;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute.ExceptionExtensions;
using ApiAuthorizationMessageHandler = WilcoWeb::Wilco.Services.ApiAuthorizationMessageHandler;
using IApiTokenProvider = WilcoWeb::Wilco.Services.Auth.IApiTokenProvider;
using ToastService = WilcoWeb::Wilco.Services.ToastService;
using ProxmoxApiClient = WilcoWeb::Wilco.Services.ProxmoxApiClient;
using ViewAsState = WilcoWeb::Wilco.Services.ViewAsState;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     API client on the interface side: "view as" set on each request and no longer on the client's shared headers,
///     "too many requests" warning in the person's circuit, message of an unreadable token kept in the log.
/// </summary>
[TestFixture]
public sealed class ApiClientHeadersTests
{
    private sealed class Recorder(HttpStatusCode status) : HttpMessageHandler
    {
        public List<string?> ViewAs { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (ViewAs)
                ViewAs.Add(request.Headers.TryGetValues(ProxmoxApiClient.ViewAsHeader, out var values) ? values.Single() : null);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent("""{"success":true,"data":null}""", Encoding.UTF8, "application/json") });
        }
    }

    private static IConfiguration Configuration() =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ApiBaseUrl"] = "http://api.test/api" }).Build();

    private static ApiAuthorizationMessageHandler Handler(HttpMessageHandler inner, IApiTokenProvider? tokens = null)
    {
        if (tokens is null)
        {
            tokens = Substitute.For<IApiTokenProvider>();
            tokens.GetTokenAsync().Returns("jeton");
        }

        return new ApiAuthorizationMessageHandler(tokens, Substitute.For<IHttpContextAccessor>(), NullLogger<ApiAuthorizationMessageHandler>.Instance) { InnerHandler = inner };
    }

    [Test]
    public async Task SendApiAsync_WhenViewingAs_ShouldPutTheHeaderOnEachRequestAndNeverOnTheSharedClient()
    {
        var recorder = new Recorder(HttpStatusCode.OK);
        var http = new HttpClient(Handler(recorder));
        var viewAs = new ViewAsState();
        var client = new ProxmoxApiClient(http, Configuration(), viewAs);

        viewAs.Start("user:7", "Bob");
        await client.GetPartnerAsync("p");
        var shared = http.DefaultRequestHeaders.Contains(ProxmoxApiClient.ViewAsHeader);
        viewAs.Stop();
        await client.GetPartnerAsync("p");

        Assert.Multiple(() =>
        {
            Assert.That(recorder.ViewAs, Is.EqualTo(new string?[] { "user:7", null }));
            Assert.That(shared, Is.False, "en-têtes partagés du client jamais modifiés (deux appels simultanés)");
        });
    }

    [Test]
    public async Task SendApiAsync_WhenTwoCallsRunTogether_ShouldEachKeepItsOwnViewAs()
    {
        var recorder = new Recorder(HttpStatusCode.OK);
        var http = new HttpClient(Handler(recorder));
        var viewAs = new ViewAsState();
        var client = new ProxmoxApiClient(http, Configuration(), viewAs);
        viewAs.Start("user:7", "Bob");

        await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => client.GetPartnerAsync("p")));

        Assert.That(recorder.ViewAs, Has.Count.EqualTo(50).And.All.EqualTo("user:7"));
    }

    [Test]
    public async Task SendApiAsync_WhenTheApiAnswersTooManyRequests_ShouldWarnInThePersonsCircuit()
    {
        var toasts = new ToastService();
        var shown = 0;
        toasts.OnShow += _ => shown++;
        using var services = new ServiceCollection().AddScoped<WilcoWeb::Wilco.Services.IToastService>(_ => toasts).BuildServiceProvider();
        var client = new ProxmoxApiClient(new HttpClient(new Recorder(HttpStatusCode.TooManyRequests)), Configuration(), new ViewAsState(), services);

        await client.GetPartnerAsync("p");

        Assert.That(shown, Is.EqualTo(1));
    }

    [Test]
    public async Task SendAsync_WhenTheTokenCannotBeRead_ShouldKeepTheReasonOutOfTheAnswer()
    {
        var tokens = Substitute.For<IApiTokenProvider>();
        tokens.GetTokenAsync().ThrowsAsync(new InvalidOperationException("clé de signature secrète illisible"));
        using var http = new HttpClient(Handler(new Recorder(HttpStatusCode.OK), tokens));

        using var response = await http.GetAsync(new Uri("http://api.test/api/x"));
        var body = await response.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(body, Does.Not.Contain("clé de signature"));
        });
    }
}
