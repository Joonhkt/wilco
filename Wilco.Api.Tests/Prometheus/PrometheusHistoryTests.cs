using System.Net;
using System.Text;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Modules.Prometheus;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Prometheus;

[TestFixture]
public sealed class PrometheusHistoryTests
{
    private static readonly DateTimeOffset _Now = new(2026, 11, 3, 10, 0, 0, TimeSpan.Zero);

    private IPrometheusClient _Client = null!;
    private ISettingsService _Settings = null!;
    private PrometheusHistory _History = null!;

    [SetUp]
    public void SetUp()
    {
        _Client = Substitute.For<IPrometheusClient>();
        _Client.Configured.Returns(true);
        _Settings = Substitute.For<ISettingsService>();
        _Settings.GetText(PrometheusSettings.LabelFilter).Returns("");
        _History = new PrometheusHistory(_Client, _Settings, new FixedTime(_Now), NullLogger<PrometheusHistory>.Instance);
    }

    private static IReadOnlyList<PromSeries> Two(double a, double b) => [new PromSeries([(100, a), (200, b)])];

    [Test]
    public async Task GuestAsync_WhenPrometheusAnswers_ShouldGivePointsFromPrometheus()
    {
        _Client.QueryRangeAsync(Arg.Any<string>(), Arg.Any<PromWindow>(), Arg.Any<CancellationToken>()).Returns(Two(0.1, 0.2));

        var points = await _History.GuestAsync("dc1", false, 100, "day", CancellationToken.None);

        Assert.That(points, Is.Not.Null);
        Assert.That(points!.Select(p => p.Cpu), Is.EqualTo(new double?[] { 0.1, 0.2 }));
    }

    [Test]
    public async Task GuestAsync_WhenNotConfigured_ShouldBeNullWithoutAnyRead()
    {
        _Client.Configured.Returns(false);

        Assert.That(await _History.GuestAsync("dc1", false, 100, "day", CancellationToken.None), Is.Null);
        await _Client.DidNotReceiveWithAnyArgs().QueryRangeAsync(default!, default, default);
    }

    [Test]
    public async Task GuestAsync_WhenPrometheusFails_ShouldFallBackToProxmoxByNull()
    {
        _Client.QueryRangeAsync(Arg.Any<string>(), Arg.Any<PromWindow>(), Arg.Any<CancellationToken>()).Returns<IReadOnlyList<PromSeries>>(_ => throw new PrometheusException("injoignable"));

        Assert.That(await _History.GuestAsync("dc1", false, 100, "hour", CancellationToken.None), Is.Null);
    }

    [Test]
    public async Task GuestAsync_WhenSeveralSeriesAnswer_ShouldFallBackByNull()
    {
        _Client.QueryRangeAsync(Arg.Any<string>(), Arg.Any<PromWindow>(), Arg.Any<CancellationToken>()).Returns([.. Two(0.1, 0.2), .. Two(0.8, 0.9)]);

        Assert.That(await _History.GuestAsync("dc1", false, 100, "day", CancellationToken.None), Is.Null, "deux clusters ont cette VM : laquelle ne se devine pas");
    }

    [Test]
    public async Task GuestAsync_WhenPrometheusHasNoPoints_ShouldFallBackByNull()
    {
        _Client.QueryRangeAsync(Arg.Any<string>(), Arg.Any<PromWindow>(), Arg.Any<CancellationToken>()).Returns([]);

        Assert.That(await _History.GuestAsync("dc1", true, 100, "year", CancellationToken.None), Is.Null);
    }

    [Test]
    public async Task GuestAsync_WhenLxcAndFilter_ShouldQueryLxcIdWithDatacenterLabel()
    {
        _Settings.GetText(PrometheusSettings.LabelFilter).Returns("cluster=\"{datacenter}\"");
        _Client.QueryRangeAsync(Arg.Any<string>(), Arg.Any<PromWindow>(), Arg.Any<CancellationToken>()).Returns(Two(1, 2));

        await _History.GuestAsync("prod", true, 7, "week", CancellationToken.None);

        await _Client.Received().QueryRangeAsync(Arg.Is<string>(q => q.Contains("id=\"lxc/7\",cluster=\"prod\"")), Arg.Any<PromWindow>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task GuestAsync_WhenFilterInvalid_ShouldFallBackWithoutAnyRead()
    {
        _Settings.GetText(PrometheusSettings.LabelFilter).Returns("up or vector(1)");

        Assert.That(await _History.GuestAsync("dc1", false, 100, "day", CancellationToken.None), Is.Null);
        await _Client.DidNotReceiveWithAnyArgs().QueryRangeAsync(default!, default, default);
    }

    [Test]
    public async Task GuestAsync_WhenCancelled_ShouldNotBeSwallowed()
    {
        _Client.QueryRangeAsync(Arg.Any<string>(), Arg.Any<PromWindow>(), Arg.Any<CancellationToken>()).Returns<IReadOnlyList<PromSeries>>(_ => throw new OperationCanceledException());

        await Assert.ThrowsAsync<OperationCanceledException>(() => _History.GuestAsync("dc1", false, 100, "day", CancellationToken.None));
    }

    [Test]
    public async Task NodeAsync_WhenPrometheusAnswers_ShouldQueryNodeId()
    {
        _Client.QueryRangeAsync(Arg.Any<string>(), Arg.Any<PromWindow>(), Arg.Any<CancellationToken>()).Returns(Two(0.3, 0.4));

        var points = await _History.NodeAsync("dc1", "pve1", "day", CancellationToken.None);

        Assert.That(points, Has.Count.EqualTo(2));
        await _Client.Received().QueryRangeAsync(Arg.Is<string>(q => q.Contains("id=\"node/pve1\"")), Arg.Any<PromWindow>(), Arg.Any<CancellationToken>());
    }

    // --- HTTP client: token in a header, never in the address, no address in errors.

    [Test]
    public async Task QueryRangeAsync_WhenTokenStored_ShouldSendBearerHeaderOnly()
    {
        var handler = new StubHandler(HttpStatusCode.OK, """{"status":"success","data":{"resultType":"matrix","result":[{"metric":{},"values":[[1,"2"]]}]}}""");
        var client = Build(handler, "s3cr3t-token");

        var series = await client.QueryRangeAsync("up", new PromWindow(1, 2, 1), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(series, Has.Count.EqualTo(1));
            Assert.That(handler.Request!.Headers.Authorization!.ToString(), Is.EqualTo("Bearer s3cr3t-token"));
            Assert.That(handler.Request.RequestUri!.ToString(), Does.Not.Contain("s3cr3t"));
            Assert.That(handler.Request.Method, Is.EqualTo(HttpMethod.Get));
        });
    }

    [Test]
    public async Task QueryRangeAsync_WhenNoToken_ShouldSendNoAuthorization()
    {
        var handler = new StubHandler(HttpStatusCode.OK, """{"status":"success","data":{"resultType":"matrix","result":[]}}""");

        await Build(handler, null).QueryRangeAsync("up", new PromWindow(1, 2, 1), CancellationToken.None);

        Assert.That(handler.Request!.Headers.Authorization, Is.Null);
    }

    [Test]
    public async Task QueryRangeAsync_WhenServerError_ShouldThrowWithoutAddressNorToken()
    {
        var ex = await Assert.ThrowsAsync<PrometheusException>(() => Build(new StubHandler(HttpStatusCode.BadGateway, "oops"), "tok-123456").QueryRangeAsync("up", new PromWindow(1, 2, 1), CancellationToken.None));

        Assert.That(ex!.Message, Does.Contain("502").And.Not.Contain("prom.test").And.Not.Contain("tok-123456"));
    }

    [Test]
    public async Task QueryRangeAsync_WhenNetworkFails_ShouldThrowWithoutAddress()
    {
        var ex = await Assert.ThrowsAsync<PrometheusException>(() => Build(new StubHandler(new HttpRequestException("connect to prom.test:9090 failed")), null).QueryRangeAsync("up", new PromWindow(1, 2, 1), CancellationToken.None));

        Assert.That(ex!.Message, Does.Not.Contain("prom.test"));
    }

    [Test]
    public void Configured_WhenUrlEmpty_ShouldBeFalse()
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetText(PrometheusSettings.Url).Returns("");

        Assert.That(new PrometheusClient(Substitute.For<IHttpClientFactory>(), settings, Substitute.For<IPrometheusKeyStore>()).Configured, Is.False);
    }

    private static PrometheusClient Build(StubHandler handler, string? token)
    {
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(PrometheusClient.ClientName).Returns(_ => new HttpClient(handler, false));
        var settings = Substitute.For<ISettingsService>();
        settings.GetText(PrometheusSettings.Url).Returns("http://prom.test:9090");
        settings.GetInteger(PrometheusSettings.TimeoutSeconds).Returns(5);
        settings.GetInteger(Arg.Is<SettingDefinition>(d => d == SecuritySettings.OutboundResponseMaxMegabytes)).Returns(8);
        var keys = Substitute.For<IPrometheusKeyStore>();
        keys.GetAsync(Arg.Any<CancellationToken>()).Returns(token);
        return new PrometheusClient(factory, settings, keys);
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly HttpStatusCode _Status;
        private readonly string _Body = "";
        private readonly Exception? _Failure;

        public StubHandler(HttpStatusCode status, string body) => (_Status, _Body) = (status, body);

        public StubHandler(Exception failure) => _Failure = failure;

        public HttpRequestMessage? Request { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            return _Failure is not null
                ? Task.FromException<HttpResponseMessage>(_Failure)
                : Task.FromResult(new HttpResponseMessage(_Status) { Content = new StringContent(_Body, Encoding.UTF8, "application/json") });
        }
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
