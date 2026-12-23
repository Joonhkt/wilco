using System.Text.Json;
using Entities.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Connecteur.Proxmox;

namespace Wilco.Api.Tests.Services;

/// <summary>Live: a Ceph read that fails otherwise than with "not installed" does not make the datacenter unreachable.</summary>
[TestFixture]
public sealed class LiveFeedTests
{
    private static readonly PveResource[] _Nodes =
    [
        new() { Type = "node", Node = "pve1", Status = "online" },
        new() { Type = "node", Node = "pve2", Status = "online" }
    ];

    [Test]
    public async Task ReadCeph_WhenEveryNodeAnswersAnErrorOtherThanNotInstalled_ShouldGiveNoCephInsteadOfThrowing()
    {
        var state = new LiveFeed.ReadState();
        var transport = new CephTransport(failing: ["pve1", "pve2"]);

        var ceph = await LiveFeed.ReadCephAsync(Client(transport), _Nodes, state, () => { }, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(ceph, Is.Null, "Ceph nul pour cet échantillon");
            Assert.That(state.CephAbsent, Is.False, "une erreur passagère ne dit pas « Ceph absent » : il est relu au relevé suivant");
        });
    }

    [Test]
    public async Task ReadCeph_WhenTheFirstNodeFailsAndTheNextAnswers_ShouldReadItFromTheNextNode()
    {
        var state = new LiveFeed.ReadState();
        var transport = new CephTransport(failing: ["pve1"]);

        var ceph = await LiveFeed.ReadCephAsync(Client(transport), _Nodes, state, () => { }, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(ceph, Is.Not.Null);
            Assert.That(state.CephNode, Is.EqualTo("pve2"));
        });
    }

    [Test]
    public async Task ReadCeph_WhenNoNodeHasCeph_ShouldRemainAbsent()
    {
        var state = new LiveFeed.ReadState();
        var transport = new CephTransport(failing: [], notInstalled: ["pve1", "pve2"]);

        var ceph = await LiveFeed.ReadCephAsync(Client(transport), _Nodes, state, () => { }, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(ceph, Is.Null);
            Assert.That(state.CephAbsent, Is.True, "Ceph n'est installé nulle part : plus demandé");
        });
    }

    [Test]
    public async Task ReadCeph_WhenTheTokenHasNoCephRight_ShouldStopAskingEveryNode()
    {
        var state = new LiveFeed.ReadState();
        var transport = new CephTransport(failing: [], forbidden: ["pve1", "pve2"]);

        var ceph = await LiveFeed.ReadCephAsync(Client(transport), _Nodes, state, () => { }, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(ceph, Is.Null);
            Assert.That(state.CephAbsent, Is.True, "refus permanent : plus demandé à chaque relevé");
        });
    }

    private static ProxmoxClient Client(IProxmoxTransport transport)
    {
        var record = new DatacenterRecord { Id = "dc1", Name = "Labo", ApiUrl = "https://203.0.113.10:8006", TokenId = "wilco@pve!wilco", TokenSecret = "s", Kind = EndpointKind.Pve };
        return new ProxmoxClient(ProxmoxConnection.From(record), transport, new EntryFailover([record.ApiUrl], TimeProvider.System), NullLogger.Instance, TimeSpan.FromSeconds(5));
    }

    private sealed class CephTransport(string[] failing, string[]? notInstalled = null, string[]? forbidden = null) : IProxmoxTransport
    {
        public Task<JsonElement> SendAsync(HttpMethod method, string path, IEnumerable<KeyValuePair<string, string?>>? form, Func<HttpContent>? body,
            TimeSpan timeout, CancellationToken ct)
        {
            var node = path.Split('/')[1];
            if (notInstalled?.Contains(node) == true)
                throw new ApiException("PROXMOX_ERROR", "binary not installed: /usr/bin/ceph-mon", 500);
            if (forbidden?.Contains(node) == true)
                throw new ApiException("PROXMOX_ERROR", "Permission check failed", 403);
            if (failing.Contains(node))
                throw new ApiException("PROXMOX_ERROR", "error with cluster configuration: no quorum", 500);
            if (path.Contains("/ceph/osd", StringComparison.Ordinal))
                throw new ApiException("PROXMOX_ERROR", "permission check failed", 403);
            using var document = JsonDocument.Parse("""{"data":{"pgmap":{"read_bytes_sec":10,"write_bytes_sec":20,"read_op_per_sec":1,"write_op_per_sec":2}}}""");
            return Task.FromResult(document.RootElement.Clone());
        }

        public Task<ProxmoxDownload> DownloadAsync(string path, IReadOnlyDictionary<string, string?>? query, TimeSpan timeout, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<EntryPointProbe>> ProbeEntryPointsAsync(TimeSpan timeout, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
