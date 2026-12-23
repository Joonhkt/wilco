using Wilco.Connecteur.Proxmox;
using System.Collections.Concurrent;
using System.Net;
using Entities.Models;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Against a very slow display of hosts: a node's page keeps packages, versions, subscription and certificates, the curves
///     are kept too, and opening a datacenter preloads its online nodes. The status is still read at each opening.
/// </summary>
[TestFixture]
public sealed class NodeServiceKeptReadsTests
{
    private static readonly AppUser _User = new("alice", "alice@example.com", [], null, null);

    private readonly List<ProxmoxClientFactory> _Factories = [];
    private CountingHandler _Handler = null!;
    private ManualTimeProvider _Time = null!;
    private NodeService _Service = null!;

    [SetUp]
    public void SetUp()
    {
        var record = TestData.Datacenter();
        _Handler = new CountingHandler();
        _Time = new ManualTimeProvider(new DateTimeOffset(2026, 10, 21, 10, 0, 0, TimeSpan.Zero));
        var inventory = Substitute.For<IInventoryService>();
        inventory.GetDatacenterAsync(record.Id, Arg.Any<CancellationToken>()).Returns(record);
        inventory.GetOverviewAsync(record.Id, _User, Arg.Any<CancellationToken>()).Returns(new DatacenterOverviewDto
        {
            Datacenter = new DatacenterDto { Id = record.Id, Name = record.Name, ApiUrl = record.ApiUrl, TokenId = record.TokenId },
            Health = new DatacenterHealth { Datacenter = record.ToRef(), Reachable = true, ClusterName = "pve-paris", Quorate = true },
            Nodes = [Node("pve1", "online"), Node("pve2", "offline")]
        });
        inventory.GetGuestsAsync(record, Arg.Any<CancellationToken>()).Returns(new List<GuestSummary>());
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(NoeudsSettings.DetailKeepSeconds).Returns(300);
        settings.GetInteger(NoeudsSettings.RrdKeepSeconds).Returns(60);
        var clients = Substitute.For<IProxmoxClientFactory>();
        var reader = Reader(_Handler);
        clients.CreateReader(Arg.Any<DatacenterRecord>()).Returns(reader);
        _Service = new NodeService(Substitute.For<IDatacenterService>(), inventory, Substitute.For<IReportsService>(), Substitute.For<ICephService>(), clients,
            Substitute.For<ITaskTracker>(), settings, Substitute.For<INodeConsoleStore>(), Substitute.For<IAuditService>(), _Time,
            NullLogger<NodeService>.Instance);
    }

    [TearDown]
    public void TearDown()
    {
        foreach (var factory in _Factories)
            factory.Dispose();
        _Factories.Clear();
        _Handler.Dispose();
    }

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunEachAsync(
            SetUp,
            TearDown,
            ("GetNodeAsync_WhenOpenedTwiceWithinTheKeptTime_ShouldReadTheStatusAgainButNotThePackages", GetNodeAsync_WhenOpenedTwiceWithinTheKeptTime_ShouldReadTheStatusAgainButNotThePackages),
            ("GetDatacenterAsync_WhenOpened_ShouldPreloadEveryOnlineNodeSoItsPageOpensWithoutReadingAgain", GetDatacenterAsync_WhenOpened_ShouldPreloadEveryOnlineNodeSoItsPageOpensWithoutReadingAgain),
            ("GetNodeAsync_WhenAPartFailed_ShouldReadItAgainAtTheNextOpening", GetNodeAsync_WhenAPartFailed_ShouldReadItAgainAtTheNextOpening),
            ("GetRrdAsync_WhenTheKeptTimeIsOver_ShouldServeTheLastReadAndReadAgainInTheBackground", GetRrdAsync_WhenTheKeptTimeIsOver_ShouldServeTheLastReadAndReadAgainInTheBackground),
            ("GetNodeAsync_WhenRefreshAsked_ShouldReadThePackagesAgain", GetNodeAsync_WhenRefreshAsked_ShouldReadThePackagesAgain));

        async Task GetNodeAsync_WhenOpenedTwiceWithinTheKeptTime_ShouldReadTheStatusAgainButNotThePackages()
        {
            await _Service.GetNodeAsync("dc1", "pve1", _User, false, CancellationToken.None);
            _Time.Advance(TimeSpan.FromSeconds(30));
            await _Service.GetNodeAsync("dc1", "pve1", _User, false, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(_Handler.Count("nodes/pve1/status"), Is.EqualTo(2));
                Assert.That(_Handler.Count("nodes/pve1/apt/update"), Is.EqualTo(1));
                Assert.That(_Handler.Count("nodes/pve1/apt/versions"), Is.EqualTo(1));
                Assert.That(_Handler.Count("nodes/pve1/subscription"), Is.EqualTo(1));
                Assert.That(_Handler.Count("nodes/pve1/certificates/info"), Is.EqualTo(1));
            });
        }

        async Task GetDatacenterAsync_WhenOpened_ShouldPreloadEveryOnlineNodeSoItsPageOpensWithoutReadingAgain()
        {
            await _Service.GetDatacenterAsync("dc1", _User, false, CancellationToken.None);
            await _Handler.WaitForAsync("nodes/pve1/certificates/info");
            await _Handler.WaitForAsync("nodes/pve1/rrddata");
            await _Service.GetNodeAsync("dc1", "pve1", _User, false, CancellationToken.None);
            await _Service.GetRrdAsync("dc1", "pve1", "day", _User, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(_Handler.Count("nodes/pve1/apt/update"), Is.EqualTo(1));
                Assert.That(_Handler.Count("nodes/pve1/rrddata"), Is.EqualTo(1));
                Assert.That(_Handler.Count("nodes/pve2/apt/update"), Is.Zero, "hors ligne : rien à précharger");
            });
        }

        async Task GetNodeAsync_WhenAPartFailed_ShouldReadItAgainAtTheNextOpening()
        {
            _Handler.Forbid("nodes/pve1/subscription");
            var first = await _Service.GetNodeAsync("dc1", "pve1", _User, false, CancellationToken.None);
            await _Service.GetNodeAsync("dc1", "pve1", _User, false, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(first.SubscriptionError, Is.Not.Null);
                Assert.That(_Handler.Count("nodes/pve1/subscription"), Is.EqualTo(2));
            });
        }

        async Task GetRrdAsync_WhenTheKeptTimeIsOver_ShouldServeTheLastReadAndReadAgainInTheBackground()
        {
            await _Service.GetRrdAsync("dc1", "pve1", "hour", _User, CancellationToken.None);
            _Time.Advance(TimeSpan.FromSeconds(90));
            await _Service.GetRrdAsync("dc1", "pve1", "hour", _User, CancellationToken.None);
            await _Handler.WaitForAsync("nodes/pve1/rrddata", 2);

            Assert.That(_Handler.Count("nodes/pve1/rrddata"), Is.EqualTo(2));
        }

        async Task GetNodeAsync_WhenRefreshAsked_ShouldReadThePackagesAgain()
        {
            await _Service.GetNodeAsync("dc1", "pve1", _User, false, CancellationToken.None);
            await _Service.GetNodeAsync("dc1", "pve1", _User, true, CancellationToken.None);

            Assert.That(_Handler.Count("nodes/pve1/apt/update"), Is.EqualTo(2));
        }
    }

    private ProxmoxClient Reader(HttpMessageHandler handler)
    {
        var handlers = Substitute.For<IProxmoxHttpHandlerFactory>();
        handlers.Create(Arg.Any<ProxmoxConnection>(), Arg.Any<CertificateCapture?>()).Returns(_ => handler);
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(ProxmoxSettings.CallTimeoutSeconds).Returns(20);
        settings.GetInteger(SecuritySettings.ArmingMinutes).Returns(30);
        var factory = new ProxmoxClientFactory(handlers, new ArmingService(TimeProvider.System, settings), Substitute.For<ITokenArmingGrants>(),
            Substitute.For<IDatacenterRepository>(), Substitute.For<IPbsServerRepository>(), settings, TimeProvider.System, NullLoggerFactory.Instance);
        _Factories.Add(factory);
        return factory.CreateReader(TestData.Datacenter());
    }

    private static NodeSummary Node(string name, string status) =>
        new() { DatacenterId = "dc1", DatacenterName = "Paris dc1", Name = name, Status = status, CpuCores = 32, MemTotal = 64L << 30 };

    /// <summary>Fake node: counts the reads per path, answers an empty list (an object for status and subscription), or a refusal.</summary>
    private sealed class CountingHandler : HttpMessageHandler
    {
        private readonly ConcurrentDictionary<string, int> _Counts = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, bool> _Forbidden = new(StringComparer.Ordinal);

        public int Count(string path) => _Counts.GetValueOrDefault(path);

        public void Forbid(string path) => _Forbidden[path] = true;

        public async Task WaitForAsync(string path, int count = 1)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (Count(path) < count)
                await Task.Delay(10, timeout.Token);
            // The counted read must also be kept: a short moment for the preload to store it.
            await Task.Delay(50, timeout.Token);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var key = path[(path.IndexOf("nodes/", StringComparison.Ordinal))..];
            _Counts.AddOrUpdate(key, 1, (_, n) => n + 1);
            if (_Forbidden.ContainsKey(key))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden) { ReasonPhrase = "Permission check failed", RequestMessage = request });
            var body = key.EndsWith("/status", StringComparison.Ordinal) || key.EndsWith("/subscription", StringComparison.Ordinal)
                ? """{"data":{"status":"active"}}"""
                : """{"data":[]}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body), RequestMessage = request });
        }
    }
}
