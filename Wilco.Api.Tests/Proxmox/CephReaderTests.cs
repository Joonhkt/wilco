using Wilco.Connecteur.Proxmox;
using System.Net;
using Entities.Models;
using Entities.Resources;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Proxmox;
using Wilco.FakePve;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Ceph reads against the fake Proxmox (real format): node without pveceph, cluster without Ceph, unreadable part, rights.</summary>
[TestFixture]
public sealed class CephReaderTests
{
    private const string Token = "wilco@pve!wilco";
    private const string Secret = "11111111-2222-3333-4444-555555555555";

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("ReadAsync_WhenANodeAnsweredLastTime_ShouldAskItFirst", ReadAsync_WhenANodeAnsweredLastTime_ShouldAskItFirst),
            ("ReadAsync_WhenClusterHasCeph_ShouldReadEveryPartFromTheSameNode", ReadAsync_WhenClusterHasCeph_ShouldReadEveryPartFromTheSameNode),
            ("ReadAsync_WhenFirstNodeHasNoCeph_ShouldAskTheNextOnlineNode", ReadAsync_WhenFirstNodeHasNoCeph_ShouldAskTheNextOnlineNode),
            ("ReadAsync_WhenAPartIsForbidden_ShouldKeepTheOthersAndSayWhy", ReadAsync_WhenAPartIsForbidden_ShouldKeepTheOthersAndSayWhy),
            ("ReadAsync_WhenStatusForbidden_ShouldReturnTheReason", ReadAsync_WhenStatusForbidden_ShouldReturnTheReason),
            ("Order_WhenAPreferredNodeIsOnline_ShouldAskItFirstThenTheOthersInTheirOrder", () => { Order_WhenAPreferredNodeIsOnline_ShouldAskItFirstThenTheOthersInTheirOrder(); return Task.CompletedTask; }),
            ("ReadAsync_WhenNoNodeOnline_ShouldNotCallProxmox", ReadAsync_WhenNoNodeOnline_ShouldNotCallProxmox),
            ("ReadAsync_WhenNoNodeHasCeph_ShouldSayNotInstalledWithoutError", ReadAsync_WhenNoNodeHasCeph_ShouldSayNotInstalledWithoutError),
            ("ReadAsync_WhenANodeHangs_ShouldPassItAfterItsLimitAndShowTheRest", ReadAsync_WhenANodeHangs_ShouldPassItAfterItsLimitAndShowTheRest));

        // pve-demo2 stopped, the Ceph page stayed empty for 40 s. Node remembered as silent: skipped after the short delay; silent part:
        // "not read", the rest right away.
        async Task ReadAsync_WhenANodeHangs_ShouldPassItAfterItsLimitAndShowTheRest()
        {
            await using var fake = await StartAsync(seed: 1);
            var memory = new CephNodeMemory();
            memory.Remember("dc", "pve-node-01");
            var handler = new Hang(fake.GetTestServer().CreateHandler(),
                path => path.EndsWith("/nodes/pve-node-01/ceph/status", StringComparison.Ordinal) || path.EndsWith("/nodes/pve-node-02/ceph/osd", StringComparison.Ordinal));
            var clock = System.Diagnostics.Stopwatch.StartNew();

            var snapshot = await CephReader.ReadAsync(Client(handler, TimeSpan.FromSeconds(10)), [Node("pve-node-01"), Node("pve-node-02")], CephParts.All, memory,
                CancellationToken.None, nodeLimit: TimeSpan.FromMilliseconds(300));

            Assert.Multiple(() =>
            {
                Assert.That((snapshot.Installed, snapshot.Node, snapshot.Unreachable), Is.EqualTo((true, "pve-node-02", false)));
                Assert.That(snapshot.Pools, Is.Not.Null, "le reste de la vue est lu");
                Assert.That(snapshot.OsdTree, Is.Null);
                Assert.That(snapshot.Unread, Has.Count.EqualTo(1));
                Assert.That(clock.Elapsed, Is.LessThan(TimeSpan.FromSeconds(5)), "deux délais courts, pas le délai d'un appel");
            });
        }

        async Task ReadAsync_WhenANodeAnsweredLastTime_ShouldAskItFirst()
        {
            await using var fake = await StartAsync(seed: 1);
            // pve-node-01: compute node without pveceph; the first read skips it, the next one goes straight to the node that answered.
            var handler = new Intercept(fake.GetTestServer().CreateHandler(),
                path => path.Contains("/nodes/pve-node-01/ceph/", StringComparison.Ordinal) ? (HttpStatusCode.InternalServerError, "binary not installed: /usr/bin/ceph-mon") : null);
            var memory = new CephNodeMemory();
            NodeSummary[] nodes = [Node("pve-node-01"), Node("pve-node-03")];

            await CephReader.ReadAsync(Client(handler), nodes, CephParts.Status, memory, CancellationToken.None);
            handler.Paths.Clear();
            var second = await CephReader.ReadAsync(Client(handler), nodes, CephParts.Status, memory, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That((second.Installed, second.Node), Is.EqualTo((true, "pve-node-03")));
                Assert.That(handler.Paths, Has.Count.EqualTo(1), "un seul appel : le nœud qui a répondu la dernière fois");
                Assert.That(memory.Preferred("dc"), Is.EqualTo("pve-node-03"));
            });
        }

        async Task ReadAsync_WhenClusterHasCeph_ShouldReadEveryPartFromTheSameNode()
        {
            await using var fake = await StartAsync(seed: 1);

            var snapshot = await CephReader.ReadAsync(Client(fake.GetTestServer().CreateHandler()), [Node("pve-node-01"), Node("pve-node-02")], CephParts.All,
                CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That((snapshot.Installed, snapshot.Error, snapshot.Node), Is.EqualTo((true, (string?)null, "pve-node-01")));
                Assert.That(snapshot.Pools!.Select(p => p.Name), Is.EqualTo(new[] { ".mgr", "ceph-vm", "ceph-bulk" }));
                Assert.That(snapshot.OsdTree, Is.Not.Null);
                Assert.That(snapshot.Flags, Is.Not.Null);
                Assert.That(snapshot.CrushMap, Does.Contain("step take default class ssd"));
                Assert.That(snapshot.Unread, Is.Empty);
            });
        }

        async Task ReadAsync_WhenFirstNodeHasNoCeph_ShouldAskTheNextOnlineNode()
        {
            await using var fake = await StartAsync(seed: 1);
            // pve-node-01: compute node without pveceph; pve-node-02 offline, never queried.
            var handler = new Intercept(fake.GetTestServer().CreateHandler(),
                path => path.Contains("/nodes/pve-node-01/ceph/", StringComparison.Ordinal) ? (HttpStatusCode.InternalServerError, "binary not installed: /usr/bin/ceph-mon") : null);

            var snapshot = await CephReader.ReadAsync(Client(handler), [Node("pve-node-01"), Node("pve-node-02", online: false), Node("pve-node-03")],
                CephParts.Status, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That((snapshot.Installed, snapshot.Node), Is.EqualTo((true, "pve-node-03")));
                Assert.That(handler.Paths, Has.None.Contains("pve-node-02"));
                Assert.That(handler.Paths, Has.Count.EqualTo(2), "statut seul : un appel par noeud essaye");
            });
        }

        async Task ReadAsync_WhenAPartIsForbidden_ShouldKeepTheOthersAndSayWhy()
        {
            await using var fake = await StartAsync(seed: 1);
            var handler = new Intercept(fake.GetTestServer().CreateHandler(),
                path => path.EndsWith("/cluster/ceph/flags", StringComparison.Ordinal) ? (HttpStatusCode.Forbidden, "Permission check failed (/, Sys.Audit)") : null);

            var snapshot = await CephReader.ReadAsync(Client(handler), [Node("pve-node-01")], CephParts.All, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(snapshot.Installed, Is.True);
                Assert.That(snapshot.Flags, Is.Null);
                Assert.That(snapshot.OsdTree, Is.Not.Null);
                Assert.That(snapshot.Unread.Single(), Does.StartWith("Flags : lecture impossible").And.Contain("Permission check failed"));
            });
        }

        async Task ReadAsync_WhenStatusForbidden_ShouldReturnTheReason()
        {
            await using var fake = await StartAsync(seed: 1);
            var handler = new Intercept(fake.GetTestServer().CreateHandler(),
                path => path.EndsWith("/ceph/status", StringComparison.Ordinal) ? (HttpStatusCode.Forbidden, "Permission check failed (/, Sys.Audit|Datastore.Audit)") : null);

            var snapshot = await CephReader.ReadAsync(Client(handler), [Node("pve-node-01"), Node("pve-node-02")], CephParts.All, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(snapshot.Error, Does.Contain("Permission check failed"));
                Assert.That(handler.Paths, Has.Count.EqualTo(1), "une erreur de droits n'est pas un noeud sans Ceph : on s'arrete");
            });
        }

        void Order_WhenAPreferredNodeIsOnline_ShouldAskItFirstThenTheOthersInTheirOrder()
        {
            NodeSummary[] nodes = [Node("pve-node-01"), Node("pve-node-02", online: false), Node("pve-node-03"), Node("pve-node-04")];

            Assert.Multiple(() =>
            {
                Assert.That(CephReader.Order(nodes, "pve-node-03").Select(n => n.Name), Is.EqualTo(new[] { "pve-node-03", "pve-node-01", "pve-node-04" }));
                Assert.That(CephReader.Order(nodes, "pve-node-02").Select(n => n.Name), Is.EqualTo(new[] { "pve-node-01", "pve-node-03", "pve-node-04" }),
                    "nœud retenu hors ligne : ignoré");
                Assert.That(CephReader.Order(nodes, null).Select(n => n.Name), Is.EqualTo(new[] { "pve-node-01", "pve-node-03", "pve-node-04" }));
                // The node in maintenance (name or address) goes after the others, even if remembered; alone online, it is still queried.
                Assert.That(CephReader.Order(nodes, "pve-node-01", ["pve-node-01"]).Select(n => n.Name), Is.EqualTo(new[] { "pve-node-03", "pve-node-04", "pve-node-01" }));
                Assert.That(CephReader.Order([Node("pve-node-01")], null, ["pve-node-01"]).Select(n => n.Name), Is.EqualTo(new[] { "pve-node-01" }));
            });
        }

        async Task ReadAsync_WhenNoNodeOnline_ShouldNotCallProxmox()
        {
            var handler = new Intercept(new HttpClientHandler(), _ => (HttpStatusCode.InternalServerError, "jamais appele"));

            var snapshot = await CephReader.ReadAsync(Client(handler), [Node("pve-node-01", online: false)], CephParts.All, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(snapshot.Error, Is.EqualTo(Messages.Ceph_NoOnlineNode));
                Assert.That(handler.Paths, Is.Empty);
            });
        }

        async Task ReadAsync_WhenNoNodeHasCeph_ShouldSayNotInstalledWithoutError()
        {
            await using var fake = await StartAsync(seed: 2);

            var snapshot = await CephReader.ReadAsync(Client(fake.GetTestServer().CreateHandler()), [Node("pve-node-01"), Node("pve-node-02")], CephParts.All,
                CancellationToken.None);

            Assert.That((snapshot.Installed, snapshot.Error), Is.EqualTo((false, (string?)null)), "« binary not installed » n'est pas une erreur");
        }
    }

    private static async Task<WebApplication> StartAsync(int seed)
    {
        var app = FakePveApp.Build(new FakePveOptions { ClusterName = "pve-test", TokenId = Token, TokenSecret = Secret, Seed = seed },
            configure: builder => builder.WebHost.UseTestServer());
        await app.StartAsync();
        return app;
    }

    /// <summary>Test client: call timeout of 2 min by default (measured on the real clock, the machine may saturate); shorter only for the silent node.</summary>
    private static ProxmoxClient Client(HttpMessageHandler handler, TimeSpan? callLimit = null) =>
        DirectProxmox.Client(new ProxmoxConnection { DatacenterId = "dc", DatacenterName = "pve-test", ApiUrl = "http://fake-pve.test:8006", TokenId = Token, TokenSecret = Secret },
            new HttpClient(handler) { BaseAddress = new Uri("http://fake-pve.test:8006/api2/json/"), Timeout = Timeout.InfiniteTimeSpan },
            new EntryFailover(["http://fake-pve.test:8006"], TimeProvider.System), (_, _) => Task.CompletedTask, NullLogger.Instance, callLimit ?? TimeSpan.FromMinutes(2));

    private static NodeSummary Node(string name, bool online = true) =>
        new() { DatacenterId = "dc", DatacenterName = "pve-test", Name = name, Status = online ? "online" : "offline" };

    /// <summary>Silent node (stopped, relay that does not go through): the chosen paths never answer, until the call is abandoned.</summary>
    private sealed class Hang(HttpMessageHandler inner, Func<string, bool> mute) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (mute(request.RequestUri!.AbsolutePath))
                await Task.Delay(Timeout.Infinite, cancellationToken);
            return await base.SendAsync(request, cancellationToken);
        }
    }

    /// <summary>Answers like Proxmox (error, HTTP reason) on the chosen paths, passes the others to the fake Proxmox.</summary>
    private sealed class Intercept(HttpMessageHandler inner, Func<string, (HttpStatusCode Status, string Reason)?> rule) : DelegatingHandler(inner)
    {
        public List<string> Paths { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            lock (Paths)
                Paths.Add(path);
            if (rule(path) is not { } error)
                return base.SendAsync(request, cancellationToken);
            return Task.FromResult(new HttpResponseMessage(error.Status)
            {
                ReasonPhrase = error.Reason, Content = new StringContent($$"""{"data":null,"message":"{{error.Reason}}\n"}""")
            });
        }
    }
}
