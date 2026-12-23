using System.Text.Json;
using Entities.Models;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;
using Wilco.Connecteur.Proxmox;

namespace Wilco.Api.Tests.Services;

/// <summary>Monitoring of tasks launched outside the application: state of a round never half written.</summary>
[TestFixture]
public sealed class OutsideTaskWatcherTests
{
    private const string Running = "UPID:pve1:00001000:00000001:6A000001:qmstart:100:root@pam:";
    private const string Finished = "UPID:pve1:00001001:00000002:6A000002:qmstop:101:root@pam:";

    [Test]
    public async Task Read_WhenTimeoutDuringEndOf_ShouldNotMarkListed()
    {
        var record = new DatacenterRecord { Id = "dc1", Name = "Metz", ApiUrl = "https://203.0.113.10:8006", TokenId = "wilco@pve!wilco", TokenSecret = "s", Kind = EndpointKind.Pve };
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<DatacenterRecord>>([record]));
        var transport = new ScriptedTransport();
        var clients = Substitute.For<IProxmoxClientFactory>();
        clients.CreateReader(Arg.Any<DatacenterRecord>()).Returns(_ => new ProxmoxClient(ProxmoxConnection.From(record), transport,
            new EntryFailover([record.ApiUrl], TimeProvider.System), NullLogger.Instance, TimeSpan.FromSeconds(5)));
        var tracker = Substitute.For<ITaskTracker>();
        tracker.GetRecent().Returns([]);
        var notifier = Substitute.For<IHubNotifier>();
        var watcher = new OutsideTaskWatcher(datacenters, clients, tracker, notifier, Substitute.For<IInventoryService>(), Substitute.For<IAccessContext>(),
            CatalogSettings.With((ProxmoxSettings.SlowSeconds, 1)), TimeProvider.System, NullLogger<OutsideTaskWatcher>.Instance);

        // First read: a running task is pushed.
        transport.List = [Item(Running, running: true)];
        await watcher.RefreshAsync(CancellationToken.None);
        // Second read: it leaves the list, its status does not answer before the timeout; another task, already finished, has appeared.
        transport.List = [Item(Finished, running: false)];
        transport.StatusHangs = true;
        await watcher.RefreshAsync(CancellationToken.None);
        notifier.ClearReceivedCalls();
        // Third read: the status answers; the finished task, never pushed, must be pushed now.
        transport.StatusHangs = false;
        await watcher.RefreshAsync(CancellationToken.None);

        var pushed = notifier.ReceivedCalls().Where(c => c.GetMethodInfo().Name == nameof(IHubNotifier.TaskUpdatedAsync)).Select(c => ((TaskDto)c.GetArguments()[0]!).Upid).ToList();
        Assert.That(pushed, Does.Contain(Finished), "la tâche finie pendant le tour au délai n'est pas perdue");
    }

    private static string Item(string upid, bool running) =>
        running
            ? $$"""{"upid":"{{upid}}","node":"pve1","type":"qmstart","id":"100","user":"root@pam","starttime":1750000000,"status":"running"}"""
            : $$"""{"upid":"{{upid}}","node":"pve1","type":"qmstop","id":"101","user":"root@pam","starttime":1750000001,"endtime":1750000005,"status":"OK"}""";

    private sealed class ScriptedTransport : IProxmoxTransport
    {
        public IReadOnlyList<string> List { get; set; } = [];

        public bool StatusHangs { get; set; }

        public async Task<JsonElement> SendAsync(HttpMethod method, string path, IEnumerable<KeyValuePair<string, string?>>? form, Func<HttpContent>? body,
            TimeSpan timeout, CancellationToken ct)
        {
            if (path.Contains("/status", StringComparison.Ordinal))
            {
                if (StatusHangs)
                    await Task.Delay(Timeout.Infinite, ct);
                using var status = JsonDocument.Parse("""{"data":{"status":"stopped","exitstatus":"OK"}}""");
                return status.RootElement.Clone();
            }

            using var document = JsonDocument.Parse("{\"data\":[" + string.Join(",", List) + "]}");
            return document.RootElement.Clone();
        }

        public Task<ProxmoxDownload> DownloadAsync(string path, IReadOnlyDictionary<string, string?>? query, TimeSpan timeout, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<EntryPointProbe>> ProbeEntryPointsAsync(TimeSpan timeout, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
