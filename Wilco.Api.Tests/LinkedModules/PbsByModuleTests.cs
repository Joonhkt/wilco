using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Exceptions;
using Wilco.Api.LinkedModules;
using Wilco.Api.Proxmox;
using Wilco.Api.Tests.Support;
using Wilco.Connecteur.Proxmox;

namespace Wilco.Api.Tests.LinkedModules;

/// <summary>A PBS read through its module: what the module is asked, and the shapes that the services of the core read.</summary>
[TestFixture]
public sealed class PbsByModuleTests
{
    private const string _Task = "UPID:pbs1:00000001:00000002:00000003:00000004:prunejob:backups:wilco@pbs:";

    private readonly List<string> _Asked = [];
    private Func<string, string> _Said = _ => "{}";
    private string? _Place = "pbs-1";
    private bool _IsChangedByModule = true;
    private Direct _Direct = null!;
    private ProxmoxClient _Client = null!;

    [SetUp]
    public void SetUp()
    {
        _Asked.Clear();
        (_Place, _IsChangedByModule, _Direct) = ("pbs-1", true, new Direct());
        _Client = new ProxmoxClient(
            new ProxmoxConnection { DatacenterId = "7", DatacenterName = "PBS Paris", ApiUrl = "https://pbs.test:8007", TokenId = "wilco@pbs!t", TokenSecret = "s" },
            new PbsByModule("PBS Paris", "https://pbs.test:8007", _ => Task.FromResult<string?>(_Place), _ => Task.FromResult(_IsChangedByModule), async (place, function, arguments, ct) =>
            {
                var asked = function + string.Concat(arguments.OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => $" {a.Key}={a.Value}"));
                lock (_Asked)
                    _Asked.Add(asked);
                await Task.Delay(20, ct);
                Assert.That(place, Is.EqualTo("pbs-1"));
                return JsonSerializer.Deserialize<JsonElement>(_Said(asked));
            }, _Direct, NullLogger.Instance), new EntryFailover(["https://pbs.test:8007"], new ManualTimeProvider(DateTimeOffset.UnixEpoch)), NullLogger.Instance,
            TimeSpan.FromSeconds(5));
    }

    [TearDown]
    public void TearDown()
    {
        if (_Place is not null)
            Assert.That(_Direct.Requests, Is.Zero, "never the PBS itself");
    }

    [Test]
    public async Task Get_WhenNoModuleHasThePbs_ShouldAskThePbsItself()
    {
        _Place = null;

        Assert.That((await _Client.GetAsync<PveVersion>("version")).Version, Is.EqualTo("direct"));
        await _Client.PostAsync("admin/datastore/backups/gc");
        await _Client.GetAsync<JsonElement>("access/users");

        Assert.That((_Direct.Requests, _Asked.Count), Is.EqualTo((3, 0)));
    }

    [Test]
    public async Task Get_WhenTheStateIsAsked_ShouldTakeTheShapeOfPbs()
    {
        _Said = _ => """{"version":"4.0","release":"1","cpu":0.25,"uptime":60,"cores":8,"memoryUsed":10,"memoryTotal":20,"kernel":"6.14","partial":false}""";

        var version = await _Client.GetAsync<PveVersion>("version");
        var state = await _Client.GetAsync<PbsNodeStatus>("nodes/localhost/status");

        Assert.That((version.Version, version.Release), Is.EqualTo(("4.0", "1")));
        Assert.That((state.Cpu, state.Uptime, state.Cpuinfo?.Cpus, state.Memory, state.CurrentKernel?.Release),
            Is.EqualTo((0.25, 60L, 8, new PbsMemory(20, 10), "6.14")));
    }

    [Test]
    public async Task Get_WhenTheModuleOnlyGivesItsVersion_ShouldSayThatTheStateIsRefused()
    {
        _Said = _ => """{"version":"4.0","partial":true}""";

        Assert.That((await _Client.GetAsync<PveVersion>("version")).Version, Is.EqualTo("4.0"));
        var refused = await Assert.ThrowsAsync<ProxmoxApiException>(() => _Client.GetAsync<PbsNodeStatus>("nodes/localhost/status"));
        Assert.That(refused!.ProxmoxStatus, Is.EqualTo(403));
    }

    [Test]
    public async Task Get_WhenTheStoragesAreAsked_ShouldTakeTheShapesOfPbsAndAskOnceForAllOfThem()
    {
        _Said = _ => """
                     {"datastores":[{"name":"backups","comment":"Main","maintenance":"read-only","maintenanceMessage":"disk, then back","path":"/mnt/b","cleanupSchedule":"daily",
                     "fullAt":1792458000,"error":null,"total":100,"used":10,"free":90,"counts":{"vm":{"groups":2,"backups":5},"ct":{"groups":1,"backups":null}},"deduplication":4.5}],"partial":false}
                     """;

        var usage = _Client.GetAsync<List<PbsDatastoreUsage>>("status/datastore-usage");
        var list = _Client.GetAsync<List<PbsDatastoreListItem>>("admin/datastore");
        var config = _Client.GetAsync<List<PbsDatastoreConfigItem>>("config/datastore");
        var status = _Client.GetAsync<PbsDatastoreStatus>("admin/datastore/backups/status", new Dictionary<string, string?> { ["verbose"] = "true" });

        Assert.That((await usage).Single(), Is.EqualTo(new PbsDatastoreUsage { Store = "backups", Total = 100, Used = 10, Avail = 90, EstimatedFullDate = 1792458000 }));
        Assert.That((await list).Single(), Is.EqualTo(new PbsDatastoreListItem { Store = "backups", Comment = "Main", Maintenance = "type=read-only,message=\"disk, then back\"" }));
        Assert.That((await config).Single(), Is.EqualTo(new PbsDatastoreConfigItem { Name = "backups", Path = "/mnt/b", GcSchedule = "daily", Comment = "Main" }));
        var counts = (await status).Counts!.All.Single();
        Assert.That((counts.Groups, counts.Snapshots, (await status).GcStatus?.Deduplication), Is.EqualTo((3L, 5L, 4.5)));
        Assert.That(_Asked, Is.EqualTo(new[] { "datastore.list" }));

        await _Client.GetAsync<List<PbsDatastoreUsage>>("status/datastore-usage");
        Assert.That(_Asked, Has.Count.EqualTo(2), "read again later");
        Assert.That((await Assert.ThrowsAsync<ProxmoxApiException>(() => _Client.GetAsync<PbsDatastoreStatus>("admin/datastore/other/status")))!.ProxmoxStatus, Is.EqualTo(404));
    }

    // Some of the answers of a page are asked for by one who leaves first.
    [Test]
    public async Task Get_WhenTheFirstWhoAskedLeaves_ShouldStillAnswerTheOthers()
    {
        _Said = _ => """{"datastores":[{"name":"backups"}],"partial":false}""";
        using var leaves = new CancellationTokenSource();

        var first = _Client.GetAsync<List<PbsDatastoreUsage>>("status/datastore-usage", ct: leaves.Token);
        var second = _Client.GetAsync<List<PbsDatastoreListItem>>("admin/datastore");
        await leaves.CancelAsync();

        Assert.That(async () => await first, Throws.InstanceOf<OperationCanceledException>());
        Assert.That((await second).Single().Store, Is.EqualTo("backups"));
        Assert.That(_Asked, Has.Count.EqualTo(1));
    }

    [TestCase("snapshots", "backup.list", """{"backups":[],"unreadable":0,"partial":true}""")]
    [TestCase("snapshots?backup-type=vm&backup-id=101", "backup.list", """{"backups":[],"unreadable":0,"partial":true}""")]
    [TestCase("snapshots?backup-type=vm&backup-id=101", "backup.list", """{"backups":[],"unreadable":2,"partial":false}""")]
    [TestCase("groups", "group.list", """{"groups":[],"partial":true}""")]
    [TestCase("namespace", "namespace.list", """{"namespaces":[],"partial":true}""")]
    public async Task GetList_WhenTheModuleSaysThatSomeMayBeMissing_ShouldSayIt(string path, string function, string partial)
    {
        // A namespace that does not fit in one answer is read group by group: whole as soon as each of them is.
        var isWhole = false;
        _Said = asked => asked.StartsWith(function, StringComparison.Ordinal) && !isWhole ? partial
            : asked.StartsWith("group", StringComparison.Ordinal) ? """{"groups":[{"kind":"vm","id":"101"}],"partial":false}"""
            : """{"backups":[],"groups":[],"namespaces":[],"unreadable":0,"partial":false}""";

        Assert.That((await _Client.GetListAsync<List<JsonElement>>("admin/datastore/backups/" + path, null, null, CancellationToken.None)).IsPartial, Is.True);
        isWhole = true;
        Assert.That((await _Client.GetListAsync<List<JsonElement>>("admin/datastore/backups/" + path, null, null, CancellationToken.None)).IsPartial, Is.False);
    }

    [Test]
    public async Task Get_WhenOneGroupIsAsked_ShouldNameItToTheModule()
    {
        _Said = _ => """
                     {"backups":[{"kind":"vm","id":"101","time":1792458000,"size":10,"owner":"wilco@pbs","comment":"n","protected":true,"verified":"ok","encrypted":"aa:bb"},
                     {"kind":"vm","id":"101","time":1792457000,"size":null,"protected":false,"encrypted":"1"}],"unreadable":0,"partial":true}
                     """;

        var backups = await _Client.GetAsync<List<PbsSnapshot>>("admin/datastore/backups/snapshots",
            new Dictionary<string, string?> { ["ns"] = "lyon/a", ["backup-type"] = "vm", ["backup-id"] = "101" });

        Assert.That(_Asked, Is.EqualTo(new[] { "backup.list id=101 kind=vm namespace=lyon/a store=backups" }));
        Assert.That((backups[0].BackupTime, backups[0].Protected, backups[0].Verification?.GetProperty("state").GetString(), backups[0].Fingerprint, backups[0].Files),
            Is.EqualTo((1792458000L, true, "ok", "aa:bb", (List<PbsSnapshotFile>?)null)));
        Assert.That((backups[1].Fingerprint, backups[1].Files!.Single().CryptMode), Is.EqualTo(((string?)null, "encrypt")), "encrypted, with a key that is not known");
    }

    // A list that is cut would show fewer backups than there are.
    [Test]
    public async Task Get_WhenANamespaceDoesNotFitInOneAnswer_ShouldReadItGroupByGroup()
    {
        _Said = asked => asked switch
        {
            "backup.list store=backups" => """{"backups":[{"kind":"vm","id":"101","time":1,"protected":false}],"unreadable":0,"partial":true}""",
            "group.list store=backups" => """{"groups":[{"kind":"vm","id":"101","count":2,"last":2,"owner":"o"},{"kind":"ct","id":"102"}],"partial":false}""",
            "backup.list id=101 kind=vm store=backups" =>
                """{"backups":[{"kind":"vm","id":"101","time":1,"protected":false},{"kind":"vm","id":"101","time":2,"protected":false}],"unreadable":0,"partial":false}""",
            _ => """{"backups":[{"kind":"ct","id":"102","time":3,"protected":false}],"unreadable":0,"partial":false}"""
        };

        var backups = await _Client.GetAsync<List<PbsSnapshot>>("admin/datastore/backups/snapshots");

        Assert.That(backups.Select(b => (b.BackupId, b.BackupTime)), Is.EqualTo(new[] { ("101", 1L), ("101", 2L), ("102", 3L) }));
        var group = (await _Client.GetAsync<List<PbsGroup>>("admin/datastore/backups/groups"))[0];
        Assert.That((group.BackupType, group.BackupId, group.BackupCount, group.LastBackup, group.Owner), Is.EqualTo(("vm", "101", 2, 2L, "o")));
    }

    [Test]
    public async Task Get_WhenTheJobsAreAsked_ShouldGiveEachKindAndOnlyFailThatWhichIsUnreadable()
    {
        _Said = _ => """
                     {"jobs":[{"kind":"clean","id":"backups","store":"backups","schedule":"daily","enabled":true,"lastTask":"UPID:a","lastResult":"succeeded","lastMessage":null,"lastEnded":5,"next":9},
                     {"kind":"sync","id":"far","store":"backups","namespace":"lyon","depth":2,"enabled":false,"lastResult":"failed","lastMessage":"connection refused","remote":"far-pbs","remoteStore":"main",
                     "remoteNamespace":"a","removeVanished":true,"rate":"10 MiB"},
                     {"kind":"prune","id":"nightly","store":"backups","enabled":true,"keepLast":3}],"errors":[{"kind":"verify","text":"permission check failed"}],"partial":true}
                     """;

        var gc = _Client.GetAsync<List<PbsJob>>("admin/gc");
        var sync = _Client.GetAsync<List<PbsJob>>("admin/sync");
        var set = _Client.GetAsync<List<PbsJobConfigItem>>("config/sync");
        var prune = _Client.GetAsync<List<PbsPruneJob>>("admin/prune");
        var verify = Assert.ThrowsAsync<ProxmoxApiException>(() => _Client.GetAsync<List<PbsJob>>("admin/verify"));

        var cleaned = (await gc).Single();
        Assert.That((cleaned.Store, cleaned.Schedule, cleaned.LastRunState, cleaned.LastRunEndTime, cleaned.LastRunUpid, cleaned.NextRun, cleaned.Disable),
            Is.EqualTo(("backups", "daily", "OK", 5L, "UPID:a", 9L, false)));
        var run = (await sync).Single();
        Assert.That((run.Id, run.Ns, run.MaxDepth, run.LastRunState, run.Disable), Is.EqualTo(("far", "lyon", 2, "connection refused", true)));
        var job = (await set).Single();
        Assert.That((job.Remote, job.RemoteStore, job.RemoteNs, job.RemoveVanished, job.RateIn?.GetString()), Is.EqualTo(("far-pbs", "main", "a", true, "10 MiB")));
        Assert.That((await prune).Single().KeepLast, Is.EqualTo(3));
        var unreadable = (await verify)!;
        Assert.That((unreadable.ProxmoxStatus, unreadable.StatusCode, unreadable.Message), Is.EqualTo((500, 502, "permission check failed")));
        Assert.That(_Asked, Is.EqualTo(new[] { "job.list" }));
    }

    [Test]
    public async Task Get_WhenTheTasksAreAsked_ShouldOnlySendWhatHasAValue()
    {
        _Said = _ => $$"""
                       {"tasks":[{"task":"{{_Task}}","kind":"prunejob","object":"backups","account":"wilco@pbs","started":1,"ended":2,"running":false,"result":"succeeded","message":"OK"},
                       {"task":"UPID:b","kind":"verify","started":1,"ended":null,"running":true,"result":null}],"partial":false}
                       """;

        var tasks = await _Client.GetAsync<List<PbsTaskListItem>>("nodes/localhost/tasks", new Dictionary<string, string?>
        {
            ["typefilter"] = "prunejob", ["running"] = "1", ["start"] = "0", ["limit"] = "9000", ["since"] = "12"
        });

        Assert.That(_Asked, Is.EqualTo(new[] { "task.list kind=prunejob limit=2000 running=True since=12" }));
        Assert.That((tasks[0].Upid, tasks[0].WorkerType, tasks[0].WorkerId, tasks[0].User, tasks[0].StartTime, tasks[0].EndTime, tasks[0].Status),
            Is.EqualTo((_Task, "prunejob", "backups", "wilco@pbs", 1L, 2L, "OK")));
        Assert.That((tasks[1].EndTime, tasks[1].Status), Is.EqualTo(((long?)null, (string?)null)));
    }

    [TestCase("""{"running":true}""", "running", null)]
    [TestCase("""{"running":false,"result":"succeeded"}""", "stopped", "OK")]
    [TestCase("""{"running":false,"result":"failed","message":"job errors"}""", "stopped", "job errors")]
    [TestCase("""{"running":false,"result":"unknown"}""", "stopped", "unknown")]
    public async Task Get_WhenATaskIsAsked_ShouldTellItsEndInTheWordsOfPbs(string said, string state, string? end)
    {
        _Said = _ => said;

        var status = await _Client.GetAsync<PveTaskStatus>($"nodes/localhost/tasks/{Uri.EscapeDataString(_Task)}/status");

        Assert.That((status.Status, status.ExitStatus), Is.EqualTo((state, end)));
        Assert.That(_Asked, Is.EqualTo(new[] { $"task.state task={_Task}" }));
    }

    [Test]
    public async Task Get_WhenALogIsCutByTheModule_ShouldGoOnFromItsLastLine()
    {
        _Said = asked => asked.Contains("start=10 ", StringComparison.Ordinal) ? """{"lines":["k","l"],"start":10,"total":13,"partial":true}"""
            : """{"lines":["m"],"start":12,"total":13,"partial":false}""";
        var path = $"nodes/localhost/tasks/{Uri.EscapeDataString(_Task)}/log";

        var lines = await _Client.GetAsync<List<PveTaskLogLine>>(path, new Dictionary<string, string?> { ["start"] = "10", ["limit"] = "50" });
        var count = await _Client.GetEnvelopeAsync(path + "?limit=1");

        Assert.That(lines, Is.EqualTo(new[] { new PveTaskLogLine(11, "k"), new PveTaskLogLine(12, "l"), new PveTaskLogLine(13, "m") }));
        Assert.That(count.GetProperty("total").GetInt32(), Is.EqualTo(13));
        Assert.That(_Asked[0], Is.EqualTo($"task.log limit=50 start=10 task={_Task}"));
        Assert.That(_Asked, Has.Count.EqualTo(3), "one line was asked for the length");
    }

    [Test]
    public async Task Get_WhenTheHostIsAsked_ShouldTakeTheShapesOfPbs()
    {
        _Said = asked => asked.Split(' ')[0] switch
        {
            "remote.list" => """{"remotes":[{"name":"far-pbs","host":"192.0.2.9","port":8007,"account":"sync@pbs","fingerprint":"aa"}],"partial":false}""",
            "disk.list" =>
                """{"disks":[{"name":"sdb","size":5,"model":"M","used":"partitions","type":"ssd","health":"passed","datastore":"backups","partitions":[{"name":"sdb1","size":4,"mounted":true}]}],"partial":false}""",
            "server.updates" => """[{"package":"pbs","installed":"4.0","available":"4.1","title":"T","origin":"Proxmox"}]""",
            "server.certificate" => """[{"subject":"CN=pbs","issuer":"CN=ca","fingerprint":"aa","names":["pbs.test"],"starts":1,"ends":1792458000,"served":true}]""",
            "server.network" => """[{"name":"vmbr0","type":"bridge","active":true,"cidr":"192.0.2.2/24","gateway":null,"ports":"eno1 eno2","comment":"Main"}]""",
            "server.rights" => """{"path":"/datastore/backups","privileges":["Datastore.Audit","Datastore.Read"]}""",
            "server.history" => """[{"time":1,"cpu":0.5,"memoryUsed":2,"memoryTotal":4,"networkIn":1,"networkOut":2}]""",
            _ => """[{"time":1,"used":3,"total":9,"read":5,"written":6}]"""
        };

        var remote = (await _Client.GetAsync<List<PbsRemoteItem>>("config/remote")).Single();
        Assert.That((remote.Name, remote.Host, remote.Port, remote.AuthId, remote.Fingerprint), Is.EqualTo(("far-pbs", "192.0.2.9", 8007, "sync@pbs", "aa")));
        var disk = (await _Client.GetAsync<List<PbsDiskItem>>("nodes/localhost/disks/list?include-partitions=1")).Single();
        Assert.That((disk.Name, disk.Size, disk.DiskType, disk.Status, disk.Datastore, disk.Partitions!.Single().Mounted), Is.EqualTo(("sdb", 5L, "ssd", "passed", "backups", true)));
        Assert.That(await _Client.GetAsync<List<PbsDiskDirectoryItem>>("nodes/localhost/disks/directory"), Is.Empty);
        Assert.That((await _Client.GetAsync<List<PveAptPackage>>("nodes/localhost/apt/update")).Single(),
            Is.EqualTo(new PveAptPackage { Package = "pbs", OldVersion = "4.0", Version = "4.1", Title = "T", Origin = "Proxmox" }));
        var certificate = NodeParsers.Certificates(await _Client.GetAsync<JsonElement>("nodes/localhost/certificates/info"), DateTimeOffset.UnixEpoch, 30, 7).Single();
        Assert.That((certificate.Filename, certificate.Fingerprint), Is.EqualTo(("proxy.pem", "aa")), "the one that PBS serves");
        var bridge = NodeParsers.Network(await _Client.GetAsync<JsonElement>("nodes/localhost/network")).Single();
        Assert.That((bridge.Name, bridge.Cidr, string.Join(',', bridge.BridgePorts), bridge.Comments), Is.EqualTo(("vmbr0", "192.0.2.2/24", "eno1,eno2", "Main")));
        Assert.That(await TokenPrivileges.ReadAsync(_Client, "/datastore/backups", CancellationToken.None), Is.EquivalentTo(new[] { "Datastore.Audit", "Datastore.Read" }));

        var load = (await _Client.GetAsync<List<PbsRrdPoint>>("nodes/localhost/rrd?timeframe=day&cf=MAX")).Single();
        Assert.That((load.Cpu, load.MemUsed, load.MemTotal, load.Netin, load.Netout), Is.EqualTo((0.5, 2.0, 4.0, 1.0, 2.0)));
        var room = (await _Client.GetAsync<List<PbsRrdPoint>>("admin/datastore/backups/rrd?timeframe=week&cf=AVERAGE")).Single();
        Assert.That((room.Used, room.Total, room.ReadBytes, room.WriteBytes), Is.EqualTo((3.0, 9.0, 5.0, 6.0)));
        Assert.That(_Asked[^2..], Is.EqualTo(new[] { "server.history of=most period=day", "datastore.history of=average period=week store=backups" }));
    }

    [TestCase("no-right", 403, false)]
    [TestCase("not-found", 404, false)]
    [TestCase("refused", 400, false)]
    [TestCase("no-account", 400, false)]
    [TestCase("changed", 409, false)]
    [TestCase("unreachable", null, false)]
    [TestCase("timeout", null, false)]
    [TestCase("certificate", null, true)]
    [TestCase("anything", 500, false)]
    public async Task Get_WhenTheModuleRefuses_ShouldBeAnAnswerOfProxmox(string code, int? status, bool isTls)
    {
        _Said = _ => throw ModuleErrors.Failed(code, "words of the module");

        var refused = (await Assert.ThrowsAsync<ProxmoxApiException>(() => _Client.GetAsync<PveVersion>("version")))!;

        Assert.That((refused.ProxmoxStatus, refused.Tls, refused.ModuleCode, refused.Context), Is.EqualTo((status, isTls, code, "words of the module")));
        if (code is "refused" or "not-found" or "anything")
            Assert.That(refused.Message, Is.EqualTo("words of the module"), "its code has no sentence");
        if (code == "no-account")
            Assert.That((refused.Message, refused.TechnicalDetails), Is.EqualTo((Messages.Pbs_NoAccountForPerson, "words of the module")));
    }

    [TestCase(ModuleErrorCodes.Unreachable, null)]
    [TestCase(ModuleErrorCodes.OutcomeUnknown, null)]
    [TestCase(ModuleErrorCodes.Busy, 503)]
    [TestCase(ModuleErrorCodes.BadAnswer, 503)]
    public async Task Get_WhenTheModuleDoesNotAnswer_ShouldKeepItsCode(string code, int? status)
    {
        _Said = _ => throw ModuleErrors.Of(new ModuleRefusedException(code));

        var silent = (await Assert.ThrowsAsync<ProxmoxApiException>(() => _Client.GetAsync<PveVersion>("version")))!;

        Assert.That((silent.Code, silent.ProxmoxStatus), Is.EqualTo((code, status)));
    }

    [Test]
    public async Task Get_WhenTheAnswerHasAnotherShape_ShouldBeUnreadable()
    {
        _Said = _ => """{"stores":[]}""";

        Assert.That((await Assert.ThrowsAsync<ProxmoxApiException>(() => _Client.GetAsync<List<PbsDatastoreUsage>>("status/datastore-usage")))!.Code, Is.EqualTo(ModuleErrorCodes.BadAnswer));
    }

    // Whoever forgot to ask who keeps this PBS.
    [Test]
    public async Task Send_WhenTheModuleKeepsThePbs_ShouldRefuseWhatItCannotTranslate()
    {
        var read = (await Assert.ThrowsAsync<ApiException>(() => _Client.GetAsync<JsonElement>("access/users")))!;
        Assert.That(read.Code, Is.EqualTo(ModuleErrorCodes.UnknownFunction));

        foreach (var change in new Func<Task>[]
                 {
                     () => _Client.PostAsync("admin/datastore/backups/gc"), () => _Client.PutAsync("config/prune/nightly"), () => _Client.DeleteAsync("config/remote/far-pbs"),
                     () => _Client.DownloadAsync("admin/datastore/backups/download", null, TimeSpan.FromSeconds(1), CancellationToken.None)
                 })
        {
            var refused = (await Assert.ThrowsAsync<ApiException>(change))!;
            Assert.That((refused.Code, refused.Message), Is.EqualTo((ApiErrorCodes.InvalidState, Messages.Docker_NotByModule.Replace("{0}", "PBS Paris", StringComparison.Ordinal))));
        }

        Assert.That(_Asked, Is.Empty);
    }

    [Test]
    public async Task Send_WhenAKeyCannotSignForTheModule_ShouldLeaveItsChangeToTheClientOfTheCore()
    {
        _IsChangedByModule = false;

        await _Client.PostAsync("admin/datastore/backups/gc");

        Assert.That(_Direct.Requests, Is.EqualTo(1));
        _Place = null;
    }

    [Test]
    public async Task Probe_WhenTheModuleDoesNotAnswerInTime_ShouldSayThatItWentThroughIt()
    {
        var probe = (await _Client.ProbeEntryPointsAsync(TimeSpan.Zero, CancellationToken.None)).Single();

        Assert.That((probe.Url, probe.Index, probe.Error, probe.Failure, probe.ByModule),
            Is.EqualTo(("https://pbs.test:8007", 0, Messages.Connectivity_ModuleTooSlow, ProbeFailure.Timeout, true)));
    }

    private sealed class Direct : IProxmoxTransport
    {
        public int Requests { get; private set; }

        public Task<JsonElement> SendAsync(HttpMethod method, string path, IEnumerable<KeyValuePair<string, string?>>? form, Func<HttpContent>? body, TimeSpan timeout,
            CancellationToken ct)
        {
            Requests++;
            return Task.FromResult(JsonSerializer.Deserialize<JsonElement>("""{"data":{"version":"direct"}}"""));
        }

        public Task<ProxmoxDownload> DownloadAsync(string path, IReadOnlyDictionary<string, string?>? query, TimeSpan timeout, CancellationToken ct)
        {
            Requests++;
            throw new NotSupportedException();
        }

        public Task<IReadOnlyList<EntryPointProbe>> ProbeEntryPointsAsync(TimeSpan timeout, CancellationToken ct)
        {
            Requests++;
            return Task.FromResult<IReadOnlyList<EntryPointProbe>>([]);
        }
    }
}
