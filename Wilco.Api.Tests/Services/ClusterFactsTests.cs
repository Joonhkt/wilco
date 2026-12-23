using Wilco.Connecteur.Proxmox;
using System.Net;
using Entities.Localization;
using Entities.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>Tolerant resilience reads: responses of the various Proxmox versions, missing right, absent API endpoint.</summary>
[TestFixture]
public sealed class ClusterFactsTests
{
    private static readonly NodeSummary[] _TwoNodes = [Node("pve1"), Node("pve2")];

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("ReadReplicationAsync_WhenOneNodeIsUnreadable_ShouldKeepTheOthersAndTheReason", ReadReplicationAsync_WhenOneNodeIsUnreadable_ShouldKeepTheOthersAndTheReason),
            ("ReadHaAffinityAsync_WhenPve9HasNoGroups_ShouldUseNodeAffinityRules", ReadHaAffinityAsync_WhenPve9HasNoGroups_ShouldUseNodeAffinityRules),
            ("ReadQuorumAsync_WhenPermissionIsMissing_ShouldBeUnknownWithTheReason", ReadQuorumAsync_WhenPermissionIsMissing_ShouldBeUnknownWithTheReason),
            ("ReadReplicationAsync_WhenNoJob_ShouldNotQueryTheNodes", ReadReplicationAsync_WhenNoJob_ShouldNotQueryTheNodes),
            ("ReadQuorumAsync_WhenEmptyObject_ShouldBeAbsent", ReadQuorumAsync_WhenEmptyObject_ShouldBeAbsent),
            ("ReadQuorumAsync_WhenOlderVersionAnswers500NotConfigured_ShouldBeAbsent", ReadQuorumAsync_WhenOlderVersionAnswers500NotConfigured_ShouldBeAbsent),
            ("ReadHaAffinityAsync_WhenHaIsUnreadable_ShouldBeEmpty", ReadHaAffinityAsync_WhenHaIsUnreadable_ShouldBeEmpty),
            ("NodeNoKvmAsync_WhenHvmIsOneButTheLastStartWasRefused_ShouldBeNoKvm", NodeNoKvmAsync_WhenHvmIsOneButTheLastStartWasRefused_ShouldBeNoKvm));

        async Task ReadReplicationAsync_WhenOneNodeIsUnreadable_ShouldKeepTheOthersAndTheReason()
        {
            var snapshot = await ClusterFacts.ReadReplicationAsync(Responding(new()
            {
                ["cluster/replication"] = Ok("""[{"id":"100-0","guest":100,"target":"pve2"}]"""),
                ["nodes/pve1/replication"] = Ok("""[{"id":"100-0","guest":100,"target":"pve2","fail_count":2,"error":"zfs error","last_sync":0}]"""),
                ["nodes/pve2/replication"] = Fail(403, "Permission check failed (/nodes/pve2, Sys.Audit)")
            }), _TwoNodes, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(snapshot.Jobs.Single().FailCount, Is.EqualTo(2));
                Assert.That(LanguageScope.Render(Languages.French, () => snapshot.Error!.ToString()), Does.StartWith("pve2 : ").And.Contain("Permission check failed"));
                // Read in the background (Health), the reason is then rendered in the language of whoever reads.
                Assert.That(LanguageScope.Render(Languages.English, () => snapshot.Error!.ToString()), Does.StartWith("pve2: The API token lacks permissions"));
            });
        }

        async Task ReadHaAffinityAsync_WhenPve9HasNoGroups_ShouldUseNodeAffinityRules()
        {
            var affinity = await ClusterFacts.ReadHaAffinityAsync(Responding(new()
            {
                ["cluster/ha/resources"] = Ok("""[{"sid":"vm:101","state":"started","failback":1}]"""),
                ["cluster/ha/groups"] = Fail(501, "Method 'GET /cluster/ha/groups' not implemented"),
                ["cluster/ha/rules"] = Ok("""[{"rule":"ha-group-prod","type":"node-affinity","resources":"vm:101","nodes":"pve2:2,pve1:1","strict":0}]""")
            }), CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(affinity["vm:101"].Label, Is.EqualTo("règle HA « ha-group-prod »"));
                Assert.That(HaAffinityRules.ReturnsTo(affinity["vm:101"], "pve2", "pve1"), Is.True);
            });
        }

        async Task ReadQuorumAsync_WhenPermissionIsMissing_ShouldBeUnknownWithTheReason()
        {
            var quorum = await ClusterFacts.ReadQuorumAsync(Responding(new() { ["cluster/config/qdevice"] = Fail(403, "Permission check failed (/, Sys.Audit)") }),
                _TwoNodes, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(quorum.QDevice, Is.EqualTo(QDeviceState.Unknown));
                Assert.That(quorum.QDeviceError, Does.Contain("Sys.Audit"));
                Assert.That(quorum.NodeLossBreaksQuorum, Is.Null);
            });
        }

        async Task ReadReplicationAsync_WhenNoJob_ShouldNotQueryTheNodes()
        {
            var handler = new StubHandler(new() { ["cluster/replication"] = Ok("[]") });

            var snapshot = await ClusterFacts.ReadReplicationAsync(Client(handler), _TwoNodes, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(snapshot.Jobs, Is.Empty);
                Assert.That(snapshot.Error, Is.Null);
                Assert.That(handler.Requests, Is.EqualTo(new[] { "cluster/replication" }));
            });
        }

        async Task ReadQuorumAsync_WhenEmptyObject_ShouldBeAbsent()
        {
            var quorum = await ClusterFacts.ReadQuorumAsync(Responding(new() { ["cluster/config/qdevice"] = Ok("{}") }), _TwoNodes, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(quorum.QDevice, Is.EqualTo(QDeviceState.Absent));
                Assert.That(quorum.TwoNodesWithoutQDevice, Is.True);
            });
        }

        async Task ReadQuorumAsync_WhenOlderVersionAnswers500NotConfigured_ShouldBeAbsent()
        {
            var quorum = await ClusterFacts.ReadQuorumAsync(Responding(new() { ["cluster/config/qdevice"] = Fail(500, "QDevice not configured") }), _TwoNodes,
                CancellationToken.None);

            Assert.That(quorum.QDevice, Is.EqualTo(QDeviceState.Absent));
        }

        async Task NodeNoKvmAsync_WhenHvmIsOneButTheLastStartWasRefused_ShouldBeNoKvm()
        {
            var status = System.Text.Json.JsonDocument.Parse("""{"uptime":3600,"cpuinfo":{"hvm":"1"}}""").RootElement.Clone();
            var refused = Responding(new() { ["nodes/pve3/tasks"] = Ok("""[{"upid":"UPID:pve3:1:1:1:qmstart:104:root@pam:","status":"KVM virtualisation configured, but not available. Either disable in VM configuration or enable in BIOS."}]""") });
            var fine = Responding(new() { ["nodes/pve3/tasks"] = Ok("""[{"upid":"UPID:pve3:1:1:1:qmstart:104:root@pam:","status":"OK"}]""") });

            Assert.Multiple(async () =>
            {
                Assert.That(await ClusterFacts.NodeNoKvmAsync(refused, "pve3", status, DateTimeOffset.UnixEpoch.AddDays(1), CancellationToken.None), Is.True);
                Assert.That(await ClusterFacts.NodeNoKvmAsync(fine, "pve3", status, DateTimeOffset.UnixEpoch.AddDays(1), CancellationToken.None), Is.False);
            });
        }

        async Task ReadHaAffinityAsync_WhenHaIsUnreadable_ShouldBeEmpty()
        {
            var affinity = await ClusterFacts.ReadHaAffinityAsync(Responding(new() { ["cluster/ha/resources"] = Fail(403, "Permission check failed") }),
                CancellationToken.None);

            Assert.That(affinity, Is.Empty);
        }
    }

    private static (HttpStatusCode Status, string Body, string? Reason) Ok(string data) => (HttpStatusCode.OK, $$"""{"data":{{data}}}""", null);

    private static (HttpStatusCode Status, string Body, string? Reason) Fail(int status, string reason) =>
        ((HttpStatusCode)status, $$"""{"data":null,"message":"{{reason}}\n"}""", reason);

    private static ProxmoxClient Responding(Dictionary<string, (HttpStatusCode Status, string Body, string? Reason)> responses) => Client(new StubHandler(responses));

    private static ProxmoxClient Client(StubHandler handler) =>
        DirectProxmox.Client(new ProxmoxConnection
            {
                DatacenterId = "dc", DatacenterName = "Lyon", ApiUrl = "http://pve.test:8006", TokenId = "a@pve!b", TokenSecret = "s", VerifyTls = true
            }, new HttpClient(handler) { BaseAddress = new Uri("http://pve.test:8006/api2/json/"), Timeout = Timeout.InfiniteTimeSpan },
            new EntryFailover(["http://pve.test:8006"], TimeProvider.System), (_, _) => Task.CompletedTask, NullLogger.Instance, TimeSpan.FromSeconds(5));

    private static NodeSummary Node(string name) => new() { DatacenterId = "dc", DatacenterName = "Lyon", Name = name, Status = "online" };

    /// <summary>Responses by path (without the query string); an unknown path answers 501, like Proxmox.</summary>
    private sealed class StubHandler(Dictionary<string, (HttpStatusCode Status, string Body, string? Reason)> responses) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath.Replace("/api2/json/", "", StringComparison.Ordinal);
            lock (Requests)
                Requests.Add(path);
            var (status, body, reason) = responses.TryGetValue(path, out var response)
                ? response
                : (HttpStatusCode.NotImplemented, """{"data":null}""", $"Method 'GET /{path}' not implemented");
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body), ReasonPhrase = reason });
        }
    }
}
