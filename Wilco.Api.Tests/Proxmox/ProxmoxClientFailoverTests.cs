using Wilco.Connecteur.Proxmox;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using Entities.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>
///     Client failover between entry nodes: a read is replayed on the next URL, a modification only if it could not be
///     sent; never on an HTTP error response; always under the arming veto.
/// </summary>
[TestFixture]
public sealed class ProxmoxClientFailoverTests
{
    private const string Primary = "https://pve1.test:8006";
    private const string Fallback = "https://pve2.test:8006";

    private Network _Network = null!;
    private EntryFailover _Entries = null!;
    private HttpClient _Http = null!;

    [SetUp]
    public void SetUp()
    {
        _Network = new Network();
        _Entries = new EntryFailover([Primary, Fallback], new ManualTimeProvider(DateTimeOffset.UnixEpoch));
        _Http = new HttpClient(_Network, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
    }

    [TearDown]
    public void TearDown()
    {
        _Http.Dispose();
        _Network.Dispose();
    }

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunEachAsync(
            SetUp,
            TearDown,
            ("ProbeEntryPointsAsync_ShouldTellWhyAnEntryFailedAndReadTheServerClockAndVersion", ProbeEntryPointsAsync_ShouldTellWhyAnEntryFailedAndReadTheServerClockAndVersion),
            ("PostAsync_WhenArmingExpiresBeforeReplay_ShouldStopUnderTheVeto", PostAsync_WhenArmingExpiresBeforeReplay_ShouldStopUnderTheVeto),
            ("GetAsync_WhenPrimaryRefusesConnection_ShouldAnswerFromFallbackAndKeepIt", GetAsync_WhenPrimaryRefusesConnection_ShouldAnswerFromFallbackAndKeepIt),
            ("""Send_WhenThePathHasADotSegment_ShouldRefuseBeforeTheGuardAndTheNetwork ("cluster/ha/resources/../status")""", () => Send_WhenThePathHasADotSegment_ShouldRefuseBeforeTheGuardAndTheNetwork("cluster/ha/resources/../status")),
            ("""Send_WhenThePathHasADotSegment_ShouldRefuseBeforeTheGuardAndTheNetwork ("nodes/pve1/storage/%2E%2E/content")""", () => Send_WhenThePathHasADotSegment_ShouldRefuseBeforeTheGuardAndTheNetwork("nodes/pve1/storage/%2E%2E/content")),
            ("""Send_WhenThePathHasADotSegment_ShouldRefuseBeforeTheGuardAndTheNetwork ("nodes/pve1/qemu/100/snapshot/./rollback")""", () => Send_WhenThePathHasADotSegment_ShouldRefuseBeforeTheGuardAndTheNetwork("nodes/pve1/qemu/100/snapshot/./rollback")),
            ("TransportFailure_ShouldTellWhetherTheRequestCouldHaveLeft", () => { TransportFailure_ShouldTellWhetherTheRequestCouldHaveLeft(); return Task.CompletedTask; }),
            ("ProbeEntryPointsAsync_ShouldTryEachUrlAndRecordWhichOnesAnswer", ProbeEntryPointsAsync_ShouldTryEachUrlAndRecordWhichOnesAnswer),
            ("GetAsync_WhenEveryUrlRefuses_ShouldFailWithEachUrlInDetails", GetAsync_WhenEveryUrlRefuses_ShouldFailWithEachUrlInDetails),
            ("PostAsync_WhenResponseTimesOut_ShouldNeverReplay", PostAsync_WhenResponseTimesOut_ShouldNeverReplay),
            ("GetAsync_WhenPrimaryAnswersHttpError_ShouldNotFailOver", GetAsync_WhenPrimaryAnswersHttpError_ShouldNotFailOver),
            ("PostAsync_WhenNotArmed_ShouldSendNothing", PostAsync_WhenNotArmed_ShouldSendNothing),
            ("PostAsync_WhenPrimaryRefusesConnection_ShouldSendOnceToFallback", PostAsync_WhenPrimaryRefusesConnection_ShouldSendOnceToFallback),
            ("GetAsync_WhenConnectionCutAfterSending_ShouldReplayTheRead", GetAsync_WhenConnectionCutAfterSending_ShouldReplayTheRead),
            ("GetAsync_WhenTlsRefusedInCaMode_ShouldExplainTheCaNotTheFingerprint", GetAsync_WhenTlsRefusedInCaMode_ShouldExplainTheCaNotTheFingerprint),
            ("PostAsync_WhenConnectionCutAfterSending_ShouldNotReplay", PostAsync_WhenConnectionCutAfterSending_ShouldNotReplay),
            ("PostAsync_WhenConnectionFailsBeforeSending_ShouldUseFallback (Behavior.Tls)", () => PostAsync_WhenConnectionFailsBeforeSending_ShouldUseFallback(Behavior.Tls)),
            ("PostAsync_WhenConnectionFailsBeforeSending_ShouldUseFallback (Behavior.Dns)", () => PostAsync_WhenConnectionFailsBeforeSending_ShouldUseFallback(Behavior.Dns)),
            ("PostAsync_WhenConnectionFailsBeforeSending_ShouldUseFallback (Behavior.ConnectTimeout)", () => PostAsync_WhenConnectionFailsBeforeSending_ShouldUseFallback(Behavior.ConnectTimeout)),
            ("""IsSafePath_WhenAPathIsChecked_ShouldRefuseDotSegmentsOnly ("nodes/pve1/qemu/100/config", true)""", () => { IsSafePath_WhenAPathIsChecked_ShouldRefuseDotSegmentsOnly("nodes/pve1/qemu/100/config", true); return Task.CompletedTask; }),
            ("""IsSafePath_WhenAPathIsChecked_ShouldRefuseDotSegmentsOnly ("nodes/pve-1.lan/storage/local/content/local%3Aiso%2Fa..b.iso", true)""", () => { IsSafePath_WhenAPathIsChecked_ShouldRefuseDotSegmentsOnly("nodes/pve-1.lan/storage/local/content/local%3Aiso%2Fa..b.iso", true); return Task.CompletedTask; }),
            ("""IsSafePath_WhenAPathIsChecked_ShouldRefuseDotSegmentsOnly ("cluster/resources?type=vm&x=..", true)""", () => { IsSafePath_WhenAPathIsChecked_ShouldRefuseDotSegmentsOnly("cluster/resources?type=vm&x=..", true); return Task.CompletedTask; }),
            ("""IsSafePath_WhenAPathIsChecked_ShouldRefuseDotSegmentsOnly ("pools/..", false)""", () => { IsSafePath_WhenAPathIsChecked_ShouldRefuseDotSegmentsOnly("pools/..", false); return Task.CompletedTask; }),
            ("""IsSafePath_WhenAPathIsChecked_ShouldRefuseDotSegmentsOnly ("pools/%2e", false)""", () => { IsSafePath_WhenAPathIsChecked_ShouldRefuseDotSegmentsOnly("pools/%2e", false); return Task.CompletedTask; }),
            ("""IsSafePath_WhenAPathIsChecked_ShouldRefuseDotSegmentsOnly ("http://attaquant/x", false)""", () => { IsSafePath_WhenAPathIsChecked_ShouldRefuseDotSegmentsOnly("http://attaquant/x", false); return Task.CompletedTask; }),
            ("""IsSafePath_WhenAPathIsChecked_ShouldRefuseDotSegmentsOnly ("https://attaquant.example/api2/json", false)""", () => { IsSafePath_WhenAPathIsChecked_ShouldRefuseDotSegmentsOnly("https://attaquant.example/api2/json", false); return Task.CompletedTask; }),
            ("""IsSafePath_WhenAPathIsChecked_ShouldRefuseDotSegmentsOnly ("/http://attaquant/x", false)""", () => { IsSafePath_WhenAPathIsChecked_ShouldRefuseDotSegmentsOnly("/http://attaquant/x", false); return Task.CompletedTask; }),
            ("""IsSafePath_WhenAPathIsChecked_ShouldRefuseDotSegmentsOnly ("file:///etc/passwd", false)""", () => { IsSafePath_WhenAPathIsChecked_ShouldRefuseDotSegmentsOnly("file:///etc/passwd", false); return Task.CompletedTask; }),
            ("""IsSafePath_WhenAPathIsChecked_ShouldRefuseDotSegmentsOnly ("nodes/pve1#/x", false)""", () => { IsSafePath_WhenAPathIsChecked_ShouldRefuseDotSegmentsOnly("nodes/pve1#/x", false); return Task.CompletedTask; }),
            ("""IsSafePath_WhenAPathIsChecked_ShouldRefuseDotSegmentsOnly ("nodes\\..\\access", false)""", () => { IsSafePath_WhenAPathIsChecked_ShouldRefuseDotSegmentsOnly("nodes\\..\\access", false); return Task.CompletedTask; }));

        async Task ProbeEntryPointsAsync_ShouldTellWhyAnEntryFailedAndReadTheServerClockAndVersion()
        {
            _Network.Behaviors["pve1.test"] = Behavior.Versioned;
            _Network.Behaviors["pve2.test"] = Behavior.Unauthorized;

            var probes = await Client().ProbeEntryPointsAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
            _Network.Behaviors["pve2.test"] = Behavior.Tls;
            var tls = await Client().ProbeEntryPointsAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
            _Network.Behaviors["pve2.test"] = Behavior.ServerError;
            var bad = await Client().ProbeEntryPointsAsync(TimeSpan.FromSeconds(10), CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(probes[0].Failure, Is.EqualTo(ProbeFailure.None));
                Assert.That(probes[0].Version, Is.EqualTo("9.0.10"));
                Assert.That(probes[0].ServerDate, Is.EqualTo(Network.ServerDate));
                Assert.That(probes[1].Failure, Is.EqualTo(ProbeFailure.Token));
                Assert.That(tls[1].Failure, Is.EqualTo(ProbeFailure.Certificate));
                Assert.That(bad[1].Failure, Is.EqualTo(ProbeFailure.BadAnswer));
            });
        }

        async Task PostAsync_WhenArmingExpiresBeforeReplay_ShouldStopUnderTheVeto()
        {
            _Network.Behaviors["pve1.test"] = Behavior.Refuse;
            var calls = 0;
            var client = Client(guard: () =>
            {
                if (++calls > 1)
                    throw ApiException.Locked("verrouillé", "dc");
            });

            var error = await Assert.ThrowsAsync<ApiException>(async () => await client.PostAsync("nodes/n1/qemu/100/status/start"));

            Assert.Multiple(() =>
            {
                Assert.That(error!.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
                Assert.That(calls, Is.EqualTo(2), "veto réévalué avant le second envoi");
                Assert.That(_Network.Received, Is.Empty);
            });
        }

        async Task GetAsync_WhenPrimaryRefusesConnection_ShouldAnswerFromFallbackAndKeepIt()
        {
            _Network.Behaviors["pve1.test"] = Behavior.Refuse;
            var client = Client();

            var first = await client.GetAsync<string>("version");
            var second = await client.GetAsync<string>("cluster/status");

            Assert.Multiple(() =>
            {
                Assert.That(first, Is.EqualTo("pve2.test"));
                Assert.That(second, Is.EqualTo("pve2.test"));
                Assert.That(_Network.Received, Is.EqualTo(new[] { "GET pve2.test/api2/json/version", "GET pve2.test/api2/json/cluster/status" }));
                Assert.That(client.ActiveUrl, Is.EqualTo(Fallback));
                Assert.That(client.ActiveBaseAddress.ToString(), Is.EqualTo(Fallback + "/api2/json/"));
            });
        }

        async Task Send_WhenThePathHasADotSegment_ShouldRefuseBeforeTheGuardAndTheNetwork(string path)
        {
            var guarded = 0;
            var client = Client(guard: () => guarded++);

            var write = await Assert.ThrowsAsync<ApiException>(async () => await client.DeleteAsync(path));
            var read = await Assert.ThrowsAsync<ApiException>(async () => await client.GetAsync<string>(path));

            Assert.Multiple(() =>
            {
                Assert.That(write!.Code, Is.EqualTo(ApiErrorCodes.ValidationError));
                Assert.That(read!.Code, Is.EqualTo(ApiErrorCodes.ValidationError));
                Assert.That(guarded, Is.Zero);
                Assert.That(_Network.Received, Is.Empty, "rien n'est parti vers Proxmox");
            });
        }

        void TransportFailure_ShouldTellWhetherTheRequestCouldHaveLeft()
        {
            var connectTimeout = TransportFailure.From(Primary, new TaskCanceledException("connect", new TimeoutException()), deadlineExpired: false);
            var responseTimeout = TransportFailure.From(Primary, new TaskCanceledException("délai"), deadlineExpired: true);
            var refused = TransportFailure.From(Primary, Network.Refused("pve1.test"), deadlineExpired: false);
            var cut = TransportFailure.From(Primary, new HttpRequestException(HttpRequestError.ResponseEnded, "ended"), deadlineExpired: false);

            Assert.Multiple(() =>
            {
                Assert.That((connectTimeout.BeforeSend, connectTimeout.EntryDown), Is.EqualTo((true, true)));
                Assert.That((responseTimeout.BeforeSend, responseTimeout.EntryDown), Is.EqualTo((false, false)));
                Assert.That((refused.BeforeSend, refused.EntryDown), Is.EqualTo((true, true)));
                Assert.That((cut.BeforeSend, cut.EntryDown), Is.EqualTo((false, true)));
            });
        }

        async Task ProbeEntryPointsAsync_ShouldTryEachUrlAndRecordWhichOnesAnswer()
        {
            _Network.Behaviors["pve2.test"] = Behavior.Refuse;

            var probes = await Client().ProbeEntryPointsAsync(TimeSpan.FromSeconds(10), CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(probes.Select(p => p.Url), Is.EqualTo(new[] { Primary, Fallback }));
                Assert.That(probes[0].Error, Is.Null);
                Assert.That(probes[1].Error, Does.StartWith("connexion impossible"));
                Assert.That(_Entries.Snapshot()[1].DownSince, Is.Not.Null);
                Assert.That(_Entries.Active, Is.Zero);
            });
        }

        async Task GetAsync_WhenEveryUrlRefuses_ShouldFailWithEachUrlInDetails()
        {
            _Network.Behaviors["pve1.test"] = Behavior.Refuse;
            _Network.Behaviors["pve2.test"] = Behavior.Dns;

            var error = await Assert.ThrowsAsync<ProxmoxApiException>(async () => await Client().GetAsync<string>("version"));

            Assert.Multiple(() =>
            {
                Assert.That(error!.Code, Is.EqualTo(ApiErrorCodes.ProxmoxUnreachable));
                Assert.That(error.Message, Does.Contain("injoignable"));
                Assert.That(error.TechnicalDetails, Does.Contain(Primary + " : connexion impossible").And.Contain(Fallback + " : nom introuvable (DNS)"));
                Assert.That(_Entries.Snapshot().All(e => e.DownSince is not null), Is.True);
            });
        }

        async Task PostAsync_WhenResponseTimesOut_ShouldNeverReplay()
        {
            _Network.Behaviors["pve1.test"] = Behavior.Hang;

            var error = await Assert.ThrowsAsync<ProxmoxApiException>(async () => await Client(TimeSpan.FromMilliseconds(200)).PostAsync("nodes/n1/vzdump"));

            Assert.Multiple(() =>
            {
                Assert.That(error!.Code, Is.EqualTo(ApiErrorCodes.ProxmoxUnreachable));
                Assert.That(error.StatusCode, Is.EqualTo(504));
                Assert.That(_Network.Received, Is.EqualTo(new[] { "POST pve1.test/api2/json/nodes/n1/vzdump" }), "la sauvegarde est peut-être lancée : pas de second envoi");
                Assert.That(_Entries.Snapshot()[0].DownSince, Is.Null, "un délai de réponse ne met pas le nœud en cause");
            });
        }

        async Task GetAsync_WhenPrimaryAnswersHttpError_ShouldNotFailOver()
        {
            _Network.Behaviors["pve1.test"] = Behavior.ServerError;

            var error = await Assert.ThrowsAsync<ProxmoxApiException>(async () => await Client().GetAsync<string>("nodes/n9/status"));

            Assert.Multiple(() =>
            {
                Assert.That(error!.Message, Does.Contain("hostname lookup 'n9' failed"));
                Assert.That(_Network.Received, Is.EqualTo(new[] { "GET pve1.test/api2/json/nodes/n9/status" }));
                Assert.That(_Entries.Active, Is.Zero, "le nœud a répondu : il est joignable");
            });
        }

        async Task PostAsync_WhenNotArmed_ShouldSendNothing()
        {
            var client = Client(guard: () => throw ApiException.Locked("verrouillé", "dc"));

            var error = await Assert.ThrowsAsync<ApiException>(async () => await client.PostAsync("nodes/n1/qemu/100/status/start"));

            Assert.Multiple(() =>
            {
                Assert.That(error!.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
                Assert.That(_Network.Attempts, Is.Zero);
            });
        }

        async Task PostAsync_WhenPrimaryRefusesConnection_ShouldSendOnceToFallback()
        {
            _Network.Behaviors["pve1.test"] = Behavior.Refuse;

            var upid = await Client().PostAsync("nodes/n1/qemu/100/status/start");

            Assert.Multiple(() =>
            {
                Assert.That(upid, Is.EqualTo("pve2.test"));
                Assert.That(_Network.Received, Is.EqualTo(new[] { "POST pve2.test/api2/json/nodes/n1/qemu/100/status/start" }), "rien n'est parti vers pve1");
            });
        }

        async Task GetAsync_WhenConnectionCutAfterSending_ShouldReplayTheRead()
        {
            _Network.Behaviors["pve1.test"] = Behavior.Cut;

            var data = await Client().GetAsync<string>("cluster/resources");

            Assert.Multiple(() =>
            {
                Assert.That(data, Is.EqualTo("pve2.test"));
                Assert.That(_Network.Received, Is.EqualTo(new[] { "GET pve1.test/api2/json/cluster/resources", "GET pve2.test/api2/json/cluster/resources" }));
            });
        }

        async Task GetAsync_WhenTlsRefusedInCaMode_ShouldExplainTheCaNotTheFingerprint()
        {
            _Network.Behaviors["pve1.test"] = Behavior.Tls;
            _Network.Behaviors["pve2.test"] = Behavior.Tls;
            var client = Client(connection: Connection() with { TlsCaCertificate = "pem" });

            var error = await Assert.ThrowsAsync<ProxmoxApiException>(async () => await client.GetAsync<string>("version"));

            Assert.That(error!.Message, Does.Contain("CA épinglée"));
        }

        async Task PostAsync_WhenConnectionCutAfterSending_ShouldNotReplay()
        {
            _Network.Behaviors["pve1.test"] = Behavior.Cut;

            await Assert.ThrowsAsync<ProxmoxApiException>(async () => await Client().PostAsync("nodes/n1/qemu/100/status/stop"));

            Assert.That(_Network.Received, Is.EqualTo(new[] { "POST pve1.test/api2/json/nodes/n1/qemu/100/status/stop" }));
        }

        async Task PostAsync_WhenConnectionFailsBeforeSending_ShouldUseFallback(Behavior failure)
        {
            _Network.Behaviors["pve1.test"] = failure;

            var upid = await Client().PostAsync("nodes/n1/qemu/100/status/start");

            Assert.That(upid, Is.EqualTo("pve2.test"));
        }

        void IsSafePath_WhenAPathIsChecked_ShouldRefuseDotSegmentsOnly(string path, bool safe) =>
            Assert.That(ProxmoxClient.IsSafePath(path), Is.EqualTo(safe));
    }

    // An encoded slash or "%" outside a volume identifier would hide a segment from the judges (agent%2Fexec).
    [TestCase("nodes/n1/qemu/100/agent%2Fexec", false)]
    [TestCase("nodes/n1/qemu/100%2Fagent/exec", false)]
    [TestCase("nodes/n1/qemu/100/agent%2fexec", false)]
    [TestCase("nodes/n1/qemu/100/agent%252Fexec", false)]
    [TestCase("nodes/n1/qemu/100/agent%5Cexec", false)]
    [TestCase("nodes/n1/storage/local/content/local%3Aiso%2F..%2F..%2Fqemu", false)]
    [TestCase("nodes/n1/storage/local/content/local%3Aiso%2Fa.iso", true)]
    [TestCase("nodes/n1/qemu/100/agent/file-read?file=%2Fetc%2Fhosts", true)]
    // The volume only in its place: a node, a VM or a storage named "content" opens nothing.
    [TestCase("nodes/content/qemu%2F100%2Fagent%2Fexec", false)]
    [TestCase("nodes/n1/storage/content/qemu%2F100", false)]
    [TestCase("cluster/content/a%2Fb", false)]
    [TestCase("nodes/n1/storage/content/content/content%3Aiso%2Fa.iso", true)]
    // Closed list: the address of an IPSet (CIDR) and the UPID of a PBS task ("\" of its escaping) keep their place, nothing else.
    [TestCase("cluster/firewall/ipset/lyon/172.22.0.0%2F24", true)]
    [TestCase("nodes/n1/qemu/100/firewall/ipset/lyon/fd00%3A%3A%2F64", true)]
    [TestCase("cluster/firewall/ipset/lyon/agent%2Fexec", false)]
    [TestCase("cluster/firewall/ipset/lyon/..%2F24", false)]
    [TestCase("cluster/firewall/ipset/agent%2Fexec", false)]
    [TestCase("nodes/localhost/tasks/UPID%3Apbs%3A000004E4%3A00001235%3A00000001%3A6720A000%3Abackup%3Astore1%5Cx3avm%5Cx2f100%3Abkp%40pbs%3A/log", true)]
    [TestCase("nodes/localhost/tasks/UPID%3Apbs%3Aagent%2Fexec", false)]
    [TestCase("nodes/localhost/tasks/x%5Cy", false)]
    [TestCase("nodes/n1/storage/local/content/local%3Aiso%5Ca.iso", false)]
    public void IsSafePath_WhenEncodedSlash_ShouldRefuse(string path, bool safe) =>
        Assert.That(ProxmoxPaths.IsSafePath(path), Is.EqualTo(safe));

    // What .NET strips or cuts from an address after the judgment: the path sent would not be the judged one.
    [TestCase("nodes/n1/qemu/100/agent/exec ", false)]
    [TestCase("nodes/n1/qemu/100/status/stop?skiplock=1 ", false)]
    [TestCase("/ nodes/n1/qemu", false)]
    [TestCase("nodes/n1/qemu/100/config?mp0=1#", false)]
    [TestCase("nodes/n1/qemu/100/config?a=1\t", false)]
    [TestCase("nodes/n1/qemu/100/config?a=1\nb", false)]
    [TestCase("nodes/n1/tasks?userfilter=jean dupont&errors=1", true)]
    [TestCase("nodes/n1/tasks?userfilter=%23%20%0A", true)]
    public void IsSafePath_WhenTheAddressSentWouldDiffer_ShouldRefuse(string path, bool safe) =>
        Assert.That(ProxmoxPaths.IsSafePath(path), Is.EqualTo(safe));

    // Scoped alias referenced by an IPSet entry (created on the Proxmox side): removing the entry and the list is possible; nothing else passes.
    [TestCase("cluster/firewall/ipset/lyon/dc%2Fserveurs", true)]
    [TestCase("nodes/n1/qemu/100/firewall/ipset/lyon/guest%2Fweb-01", true)]
    [TestCase("cluster/firewall/ipset/lyon/dc%2F..%2Fx", false)]
    [TestCase("cluster/firewall/ipset/lyon/dc%2F..", false)]
    [TestCase("cluster/firewall/ipset/lyon/vm%2Fweb", false)]
    [TestCase("cluster/firewall/ipset/lyon/dc%2Fa%25b", false)]
    public void IsSafePath_WhenIpsetEntryIsScopedAlias_ShouldAccept(string path, bool safe) =>
        Assert.That(ProxmoxPaths.IsSafePath(path), Is.EqualTo(safe));

    private ProxmoxClient Client(TimeSpan? timeout = null, Action? guard = null, ProxmoxConnection? connection = null) =>
        DirectProxmox.Client(connection ?? Connection(), _Http, _Entries, (_, _) =>
        {
            guard?.Invoke();
            return Task.CompletedTask;
        }, NullLogger.Instance, timeout ?? TimeSpan.FromSeconds(5));

    private static ProxmoxConnection Connection() => new()
    {
        DatacenterId = "dc", DatacenterName = "Paris", ApiUrl = Primary, FallbackUrls = [Fallback], TokenId = "a@pve!b", TokenSecret = "s"
    };

    public enum Behavior
    {
        Answer,
        Refuse,
        Dns,
        Tls,
        ConnectTimeout,
        Hang,
        Cut,
        ServerError,
        Unauthorized,
        Versioned
    }

    /// <summary>Simulated network: each host has a behaviour; only the requests that are "sent" are noted in <see cref="Received" />.</summary>
    private sealed class Network : HttpMessageHandler
    {
        private int _Attempts;

        /// <summary>Date header of the <see cref="Behavior.Versioned" /> response (server clock).</summary>
        public static readonly DateTimeOffset ServerDate = new(2026, 10, 5, 14, 0, 0, TimeSpan.Zero);

        public Dictionary<string, Behavior> Behaviors { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Received { get; } = [];
        public int Attempts => _Attempts;

        public static HttpRequestException Refused(string host) =>
            new(HttpRequestError.ConnectionError, $"Connection refused ({host}:8006)", new SocketException((int)SocketError.ConnectionRefused));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _Attempts);
            var host = request.RequestUri!.Host;
            switch (Behaviors.GetValueOrDefault(host))
            {
                case Behavior.Refuse:
                    throw Refused(host);
                case Behavior.Dns:
                    throw new HttpRequestException(HttpRequestError.NameResolutionError, $"No such host is known ({host}:8006)",
                        new SocketException((int)SocketError.HostNotFound));
                case Behavior.Tls:
                    throw new HttpRequestException(HttpRequestError.SecureConnectionError, "The SSL connection could not be established, see inner exception.",
                        new AuthenticationException("The remote certificate was rejected by the provided RemoteCertificateValidationCallback."));
                case Behavior.ConnectTimeout:
                    throw new TaskCanceledException("connect", new TimeoutException("A connection could not be established within the configured ConnectTimeout."));
            }

            lock (Received)
                Received.Add($"{request.Method} {host}{request.RequestUri.AbsolutePath}");
            switch (Behaviors.GetValueOrDefault(host))
            {
                case Behavior.Hang:
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                    break;
                case Behavior.Cut:
                    throw new HttpRequestException(HttpRequestError.ResponseEnded, "The response ended prematurely.");
                case Behavior.Unauthorized:
                    return new HttpResponseMessage(HttpStatusCode.Unauthorized) { ReasonPhrase = "authentication failure", Content = new StringContent("""{"data":null}""") };
                case Behavior.Versioned:
                {
                    var response = new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("""{"data":{"version":"9.0.10","release":"9.0","repoid":"abc"}}""")
                    };
                    response.Headers.Date = ServerDate;
                    return response;
                }
                case Behavior.ServerError:
                    return new HttpResponseMessage(HttpStatusCode.InternalServerError)
                    {
                        ReasonPhrase = "hostname lookup 'n9' failed - failed to get address info for: n9: Name or service not known",
                        Content = new StringContent("""{"data":null}""")
                    };
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($$"""{"data":"{{host}}"}""") };
        }
    }
}
