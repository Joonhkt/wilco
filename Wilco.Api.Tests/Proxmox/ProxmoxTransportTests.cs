using Wilco.Connecteur.Proxmox;
using System.Net;
using System.Text.Json;
using Entities.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>
///     Sending extracted from <see cref="ProxmoxClient" /> behind <see cref="IProxmoxTransport" />: the client checks the path, hands
///     the send to the transport and reads "data"; the HTTP transport keeps the veto before each send and checks the path again.
/// </summary>
[TestFixture]
public sealed class ProxmoxTransportTests
{
    private static readonly TimeSpan _DefaultTimeout = TimeSpan.FromSeconds(7);

    [Test]
    public async Task PostAsync_WhenCalled_ShouldHandTheWriteToTheTransportWithTheDefaultTimeout()
    {
        var transport = new RecordingTransport("""{"data":"UPID:pve1:1"}""");

        var upid = await Client(transport).PostAsync("nodes/pve1/qemu/100/status/start", [new("timeout", "30"), new("skip", null)]);

        Assert.Multiple(() =>
        {
            Assert.That(upid, Is.EqualTo("UPID:pve1:1"));
            Assert.That(transport.Calls, Has.Count.EqualTo(1));
            Assert.That(transport.Calls[0].Method, Is.EqualTo(HttpMethod.Post));
            Assert.That(transport.Calls[0].Path, Is.EqualTo("nodes/pve1/qemu/100/status/start"));
            Assert.That(transport.Calls[0].Form, Is.EqualTo(new KeyValuePair<string, string?>[] { new("timeout", "30"), new("skip", null) }));
            Assert.That(transport.Calls[0].Timeout, Is.EqualTo(_DefaultTimeout));
        });
    }

    [Test]
    public async Task GetAsync_WhenTheTransportAnswers_ShouldReadOnlyTheDataField()
    {
        var transport = new RecordingTransport("""{"data":{"version":"9.0.10"},"changes":"x"}""");

        var version = await Client(transport).GetAsync<Dictionary<string, string>>("version", new Dictionary<string, string?> { ["a"] = "1" },
            TimeSpan.FromSeconds(3), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(version, Is.EqualTo(new Dictionary<string, string> { ["version"] = "9.0.10" }));
            Assert.That(transport.Calls[0].Method, Is.EqualTo(HttpMethod.Get));
            Assert.That(transport.Calls[0].Path, Is.EqualTo("version?a=1"));
            Assert.That(transport.Calls[0].Timeout, Is.EqualTo(TimeSpan.FromSeconds(3)));
        });
    }

    [Test]
    public async Task GetEnvelopeAsync_WhenTheTransportAnswers_ShouldReturnTheWholeResponse()
    {
        var transport = new RecordingTransport("""{"data":[],"changes":"--- a"}""");

        var envelope = await Client(transport).GetEnvelopeAsync("nodes/pve1/network");

        Assert.That(envelope.GetProperty("changes").GetString(), Is.EqualTo("--- a"));
    }

    [Test]
    public async Task GetAsync_WhenTheResponseHasNoData_ShouldFailAsAnEmptyProxmoxResponse()
    {
        var transport = new RecordingTransport("{}");

        var error = await Assert.ThrowsAsync<ProxmoxApiException>(async () => await Client(transport).GetAsync<string>("version"));

        Assert.That(error!.Code, Is.EqualTo(ApiErrorCodes.ProxmoxError));
    }

    [Test]
    public async Task PostAsync_WhenThePathHasADotSegment_ShouldNeverReachTheTransport()
    {
        var transport = new RecordingTransport("""{"data":null}""");

        await Assert.ThrowsAsync<ApiException>(async () => await Client(transport).PostAsync("nodes/pve1/qemu/100/../../../access/acl"));

        Assert.That(transport.Calls, Is.Empty);
    }

    [Test]
    public async Task DownloadAsync_WhenThePathHasADotSegment_ShouldNeverReachTheTransport()
    {
        var transport = new RecordingTransport("""{"data":null}""");

        await Assert.ThrowsAsync<ApiException>(async () =>
            await Client(transport).DownloadAsync("nodes/pve1/storage/%2E%2E/file", null, TimeSpan.FromSeconds(1), CancellationToken.None));

        Assert.That(transport.Downloads, Is.Zero);
    }

    [Test]
    public async Task SendAsync_WhenTheGuardRefusesAWrite_ShouldSendNothing()
    {
        using var handler = new CountingHandler();
        using var http = new HttpClient(handler, disposeHandler: false);
        var transport = HttpTransport(http, () => throw ApiException.Locked("verrouillé", "dc"));

        var error = await Assert.ThrowsAsync<ApiException>(async () =>
            await transport.SendAsync(HttpMethod.Delete, "nodes/pve1/qemu/100", null, null, _DefaultTimeout, CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(error!.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
            Assert.That(handler.Sent, Is.Zero);
        });
    }

    [Test]
    public async Task SendAsync_WhenTheRequestIsARead_ShouldNotAskTheGuardAndReturnTheWholeResponse()
    {
        using var handler = new CountingHandler();
        using var http = new HttpClient(handler, disposeHandler: false);
        var guarded = 0;
        var transport = HttpTransport(http, () => guarded++);

        var response = await transport.SendAsync(HttpMethod.Get, "version", null, null, _DefaultTimeout, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(guarded, Is.Zero);
            Assert.That(handler.Sent, Is.EqualTo(1));
            Assert.That(response.GetProperty("data").GetString(), Is.EqualTo("ok"));
        });
    }

    [Test]
    public async Task SendAsync_WhenThePathHasADotSegment_ShouldRefuseBeforeTheGuardAndTheNetwork()
    {
        using var handler = new CountingHandler();
        using var http = new HttpClient(handler, disposeHandler: false);
        var guarded = 0;
        var transport = HttpTransport(http, () => guarded++);

        var error = await Assert.ThrowsAsync<ProxmoxTransportException>(async () =>
            await transport.SendAsync(HttpMethod.Post, "nodes/pve1/%2e%2e/access", null, null, _DefaultTimeout, CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(error!.PathRefused, Is.True);
            Assert.That(guarded, Is.Zero);
            Assert.That(handler.Sent, Is.Zero);
        });
    }

    [Test]
    public void From_WhenTheConnectorReportsAProxmoxError_ShouldKeepCodeMessageStatusesDetailsAndContext()
    {
        var error = new ProxmoxTransportException(ApiErrorCodes.ProxmoxUnreachable, "Paris : certificat refusé", 503, null, "détails", "Paris")
        {
            Tls = true
        };

        var translated = ProxmoxApiErrors.From(error);

        Assert.That(translated, Is.TypeOf<ProxmoxApiException>());
        var proxmox = (ProxmoxApiException)translated;
        Assert.Multiple(() =>
        {
            Assert.That(proxmox.Code, Is.EqualTo(ApiErrorCodes.ProxmoxUnreachable));
            Assert.That(proxmox.Message, Is.EqualTo("Paris : certificat refusé"));
            Assert.That(proxmox.StatusCode, Is.EqualTo(503));
            Assert.That(proxmox.ProxmoxStatus, Is.Null);
            Assert.That(proxmox.TechnicalDetails, Is.EqualTo("détails"));
            Assert.That(proxmox.Context, Is.EqualTo("Paris"));
            Assert.That(proxmox.Tls, Is.True);
        });
    }

    [Test]
    public void From_WhenTheConnectorRefusedThePath_ShouldBeAValidationError()
    {
        var translated = ProxmoxApiErrors.From(ProxmoxTransportException.UnsafePath("refusé"));

        Assert.Multiple(() =>
        {
            Assert.That(translated, Is.Not.InstanceOf<ProxmoxApiException>());
            Assert.That(translated.Code, Is.EqualTo(ApiErrorCodes.ValidationError));
            Assert.That(translated.StatusCode, Is.EqualTo(400));
            Assert.That(translated.Message, Is.EqualTo("refusé"));
        });
    }

    [Test]
    public async Task GetAsync_WhenTheTransportFails_ShouldThrowTheApiErrorOfTheClient()
    {
        var client = Client(new FailingTransport(new ProxmoxTransportException(ApiErrorCodes.ProxmoxAuthFailed, "jeton refusé", 502, 401, "raison", "Paris")));

        var error = await Assert.ThrowsAsync<ProxmoxApiException>(async () => await client.GetAsync<JsonElement>("version"));

        Assert.Multiple(() =>
        {
            Assert.That(error!.Code, Is.EqualTo(ApiErrorCodes.ProxmoxAuthFailed));
            Assert.That(error.ProxmoxStatus, Is.EqualTo(401));
            Assert.That(error.Message, Is.EqualTo("jeton refusé"));
        });
    }

    private sealed class FailingTransport(ProxmoxTransportException error) : IProxmoxTransport
    {
        public Task<JsonElement> SendAsync(HttpMethod method, string path, IEnumerable<KeyValuePair<string, string?>>? form, Func<HttpContent>? body,
            TimeSpan timeout, CancellationToken ct) => Task.FromException<JsonElement>(error);

        public Task<ProxmoxDownload> DownloadAsync(string path, IReadOnlyDictionary<string, string?>? query, TimeSpan timeout, CancellationToken ct) =>
            Task.FromException<ProxmoxDownload>(error);

        public Task<IReadOnlyList<EntryPointProbe>> ProbeEntryPointsAsync(TimeSpan timeout, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<EntryPointProbe>>([]);
    }

    private static ProxmoxConnection Connection() => new()
    {
        DatacenterId = "dc", DatacenterName = "Paris", ApiUrl = "https://pve1.test:8006", TokenId = "a@pve!b", TokenSecret = "s"
    };

    private static ProxmoxClient Client(IProxmoxTransport transport) =>
        new(Connection(), transport, Entries(), NullLogger.Instance, _DefaultTimeout);

    private static EntryFailover Entries() => new(["https://pve1.test:8006"], new ManualTimeProvider(DateTimeOffset.UnixEpoch));

    private static HttpProxmoxTransport HttpTransport(HttpClient http, Action guard) =>
        new(Connection(), http, Entries(), (_, _) =>
        {
            guard();
            return Task.CompletedTask;
        }, NullLogger.Instance);

    private sealed record Call(HttpMethod Method, string Path, KeyValuePair<string, string?>[]? Form, TimeSpan Timeout);

    /// <summary>Transport that records each send and always returns the same whole response.</summary>
    private sealed class RecordingTransport(string response) : IProxmoxTransport
    {
        public List<Call> Calls { get; } = [];

        public int Downloads { get; private set; }

        public Task<JsonElement> SendAsync(HttpMethod method, string path, IEnumerable<KeyValuePair<string, string?>>? form, Func<HttpContent>? body,
            TimeSpan timeout, CancellationToken ct)
        {
            Calls.Add(new Call(method, path, form?.ToArray(), timeout));
            using var document = JsonDocument.Parse(response);
            return Task.FromResult(document.RootElement.Clone());
        }

        public Task<ProxmoxDownload> DownloadAsync(string path, IReadOnlyDictionary<string, string?>? query, TimeSpan timeout, CancellationToken ct)
        {
            Downloads++;
            throw new NotSupportedException();
        }

        public Task<IReadOnlyList<EntryPointProbe>> ProbeEntryPointsAsync(TimeSpan timeout, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<EntryPointProbe>>([]);
    }

    /// <summary>Simulated Proxmox that counts the requests received and answers "ok".</summary>
    private sealed class CountingHandler : HttpMessageHandler
    {
        public int Sent { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Sent++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"data":"ok"}""") });
        }
    }
}
