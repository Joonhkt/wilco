using System.Text.Json;
using Entities.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;
using Wilco.Connecteur.Proxmox;

namespace Wilco.Api.Tests.Services;

/// <summary>"Change the CPU" of several VMs: the preview and the launch read each VM separately, an unreadable VM does not stop the
/// others.</summary>
[TestFixture]
public sealed class CpuBulkServiceTests
{
    private static readonly DatacenterRecord _Datacenter = new()
    {
        Id = "dc1", Name = "Labo", ApiUrl = "https://203.0.113.10:8006", TokenId = "wilco@pve!wilco", TokenSecret = "s", Kind = EndpointKind.Pve
    };

    private static GuestSummary Guest(int vmId, string node) => new()
    {
        DatacenterId = "dc1", DatacenterName = "Labo", VmId = vmId, Name = $"vm{vmId}", Node = node, Type = GuestType.Qemu, Status = "running"
    };

    private static CpuBulkService Service(ScriptedTransport transport, params GuestSummary[] guests)
    {
        var inventory = Substitute.For<IInventoryService>();
        inventory.GetDatacenterAsync("dc1", Arg.Any<CancellationToken>()).Returns(_Datacenter);
        inventory.GetGuestsAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<GuestSummary>>(guests));
        inventory.GetNodesAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<NodeSummary>>(
            [new NodeSummary { DatacenterId = "dc1", DatacenterName = "Labo", Name = "pve1", CpuCores = 16 }, new NodeSummary { DatacenterId = "dc1", DatacenterName = "Labo", Name = "pve2", CpuCores = 16 }]));
        var clients = Substitute.For<IProxmoxClientFactory>();
        clients.CreateReader(Arg.Any<DatacenterRecord>()).Returns(_ => new ProxmoxClient(ProxmoxConnection.From(_Datacenter), transport,
            new EntryFailover([_Datacenter.ApiUrl], TimeProvider.System), NullLogger.Instance, TimeSpan.FromSeconds(5)));
        return new CpuBulkService(inventory, Substitute.For<IGuestOperationsService>(), clients, Substitute.For<ICpuTypeService>(), Substitute.For<IJobRunner>(),
            CatalogSettings.With());
    }

    [Test]
    public async Task Preview_WhenOneVmUnreadable_ShouldRefuseOnlyThatVm()
    {
        var transport = new ScriptedTransport { Unreadable = { "nodes/pve2/qemu/102/config" } };
        var service = Service(transport, Guest(101, "pve1"), Guest(102, "pve2"), Guest(103, "pve1"));

        var preview = await service.PreviewAsync("dc1", new CpuBulkRequest { VmIds = [101, 102, 103], Cores = 4 }, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(preview.Items.Select(i => i.VmId), Is.EqualTo(new[] { 101, 102, 103 }), "chaque VM demandée a sa ligne");
            Assert.That(preview.Items.Single(i => i.VmId == 102).Outcome, Is.EqualTo(CpuBulkOutcome.Refused));
            Assert.That(preview.Items.Single(i => i.VmId == 102).Reason, Does.Contain("node offline"), "la raison reprend l'erreur lue");
            Assert.That(preview.Items.Single(i => i.VmId == 102).Current.Total, Is.Zero, "aucun CPU inventé pour une VM illisible");
            Assert.That(preview.Items.Single(i => i.VmId == 102).After.Total, Is.Zero);
            Assert.That(preview.Items.Where(i => i.VmId != 102).Select(i => i.Outcome), Has.None.EqualTo(CpuBulkOutcome.Refused), "les autres VM restent lancées");
        });
    }

    private sealed class ScriptedTransport : IProxmoxTransport
    {
        /// <summary>Config paths that Proxmox does not return (node offline).</summary>
        public HashSet<string> Unreadable { get; } = new(StringComparer.Ordinal);

        public Task<JsonElement> SendAsync(HttpMethod method, string path, IEnumerable<KeyValuePair<string, string?>>? form, Func<HttpContent>? body,
            TimeSpan timeout, CancellationToken ct)
        {
            if (Unreadable.Contains(path.TrimStart('/')))
                throw new ProxmoxTransportException("PROXMOX_UNREACHABLE", "node offline", 502, null, null, "dc1");
            using var document = JsonDocument.Parse("""{"data":{"cores":2,"sockets":1,"cpu":"x86-64-v2-AES"}}""");
            return Task.FromResult(document.RootElement.Clone());
        }

        public Task<ProxmoxDownload> DownloadAsync(string path, IReadOnlyDictionary<string, string?>? query, TimeSpan timeout, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<EntryPointProbe>> ProbeEntryPointsAsync(TimeSpan timeout, CancellationToken ct) => throw new NotSupportedException();
    }
}
