extern alias WilcoWeb;

using System.Net;
using System.Text;
using Entities.Models;
using Entities.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Exceptions;
using Wilco.Api.Portail.Annuaire;
using ApiRelay = WilcoWeb::Wilco.Services.ApiRelay;
using ApiTimeoutHandler = WilcoWeb::Wilco.Services.ApiTimeoutHandler;
using AppIdentityLoader = WilcoWeb::Wilco.Services.AppIdentityLoader;
using ProxmoxApiClient = WilcoWeb::Wilco.Services.ProxmoxApiClient;
using ViewAsState = WilcoWeb::Wilco.Services.ViewAsState;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Interface → API and API → Graph when the network drops: body that does not come after the headers, read that breaks, long call of the
///     free command, Graph unreachable.
/// </summary>
[TestFixture]
public sealed class ApiTransportTests
{
    [Test]
    public async Task SendAsync_WhenTheBodyStallsAfterHeaders_ShouldTimeOut()
    {
        using var client = new HttpClient(new ApiTimeoutHandler { InnerHandler = new Respond(_ => new StreamContent(new Stalling())) })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://api.test/api/x");
        request.Options.Set(ApiTimeoutHandler.Timeout, TimeSpan.FromMilliseconds(200));

        var call = client.SendAsync(request);
        var first = await Task.WhenAny(call, Task.Delay(TimeSpan.FromSeconds(10)));

        Assert.Multiple(() =>
        {
            Assert.That(first, Is.SameAs(call), "le délai couvre aussi le corps");
            Assert.That(call.IsCanceled || call.Exception?.InnerException is TaskCanceledException, Is.True, "délai dépassé, pas une réponse");
        });
    }

    [Test]
    public async Task ExecuteAsync_WhenTheBodyReadFails_ShouldRetryInsteadOfStoppingTheHost()
    {
        var calls = 0;
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(AppIdentityLoader.HttpClientName).Returns(_ => new HttpClient(new Respond(_ =>
            Interlocked.Increment(ref calls) == 1 ? new StreamContent(new Broken()) : new StringContent("{}", Encoding.UTF8, "application/json"))));
        var loader = new AppIdentityLoader(factory, Configuration(), NullLogger<AppIdentityLoader>.Instance);

        await loader.StartAsync(CancellationToken.None);
        var done = await Task.WhenAny(loader.ExecuteTask!, Task.Delay(TimeSpan.FromSeconds(10)));

        Assert.Multiple(() =>
        {
            Assert.That(done, Is.SameAs(loader.ExecuteTask));
            Assert.That(loader.ExecuteTask!.IsCompletedSuccessfully, Is.True, loader.ExecuteTask.Exception?.ToString());
            Assert.That(calls, Is.EqualTo(2));
        });
    }

    [Test]
    public async Task RunGuestCommandAsync_WhenTheLongestCommandRuns_ShouldWaitLongerThanTheApi()
    {
        TimeSpan? timeout = null;
        var api = new ProxmoxApiClient(new HttpClient(new Respond(request =>
        {
            timeout = request.Options.TryGetValue(ApiTimeoutHandler.Timeout, out var given) ? given : null;
            return new StringContent("""{"success":true,"data":null}""", Encoding.UTF8, "application/json");
        })), Configuration(), new ViewAsState());

        await api.RunGuestCommandAsync("dc1", 101, new GuestCommandRequest { Command = "id" });

        Assert.That(timeout, Is.GreaterThan(TimeSpan.FromSeconds(GuestCommandRules.MaxSeconds + GuestCommandRules.MarginSeconds)));
    }

    [Test]
    public async Task CreateGroupAsync_WhenGraphIsUnreachable_ShouldRefuseLikeAGraphError()
    {
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(Arg.Any<string>()).Returns(_ => new HttpClient(new Throwing()));
        var token = Substitute.For<IClientDirectoryToken>();
        token.GraphToken.Returns("jeton");
        var graph = new ClientDirectoryGraph(factory, token);

        await Assert.ThrowsAsync<ApiException>(() => graph.CreateGroupAsync("client-test", CancellationToken.None));
    }

    [Test]
    public async Task OpenAsync_WhenTheApiIsUnreachable_ShouldAnswer502Json()
    {
        var http = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        http.Response.Body = new MemoryStream();

        var response = await ApiRelay.OpenAsync(http, () => throw new HttpRequestException("connexion refusée"));

        http.Response.Body.Position = 0;
        var body = await new StreamReader(http.Response.Body).ReadToEndAsync();
        Assert.Multiple(() =>
        {
            Assert.That(response, Is.Null);
            Assert.That(http.Response.StatusCode, Is.EqualTo(502));
            Assert.That(body, Does.Contain("\"success\":false").And.Contain(ApiErrorCodes.TransportError));
        });
    }

    private static IConfiguration Configuration() =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ApiBaseUrl"] = "http://api.test/api" }).Build();

    private sealed class Respond(Func<HttpRequestMessage, HttpContent> content) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content(request), RequestMessage = request });
    }

    private sealed class Throwing : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("connexion refusée");
    }

    /// <summary>Body that never comes (connection silent after the headers): only cancellation ends it.</summary>
    private sealed class Stalling : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>Body cut while being read (connection reset).</summary>
    private sealed class Broken : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("connexion coupée");
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => throw new IOException("connexion coupée");
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => throw new IOException("connexion coupée");
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
