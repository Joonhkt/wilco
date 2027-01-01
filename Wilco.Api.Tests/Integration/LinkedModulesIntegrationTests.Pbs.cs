using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using Entities.Models;
using Entities.Resources;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.LinkedModules;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.LinkedModules;
using Wilco.Contrats.Modules;

namespace Wilco.Api.Tests.Integration;

/// <summary>A PBS that was given to its module: every page and every job reads it there, and nothing is asked of the PBS itself.</summary>
public sealed partial class LinkedModulesIntegrationTests
{
    private const string _PbsTask = "UPID:pbs1:00000001:00000002:00000003:65A00000:prunejob:backups:wilco@pbs:";
    private const long _LastBackup = 1_792_458_000;

    [Test]
    public async Task Pbs_WhenGivenToAModule_ShouldBeReadThereByEveryPage()
    {
        var (far, _) = await PbsModuleAsync();
        var server = await PbsAsync("dns-1", DatacenterProtection.Test);
        var direct = DirectReads();

        var overview = (await SendAsync<PbsOverviewDto>(HttpMethod.Get, $"/api/pbs/{server}/overview?refresh=true")).Data!;
        var store = overview.Datastores.Single();
        Assert.Multiple(() =>
        {
            Assert.That((overview.Reachable, overview.Version, overview.StatusReadable, overview.CpuCount), Is.EqualTo((true, "4.0", true, (int?)8)), overview.Error?.Message);
            Assert.That((store.Name, store.Used, store.GroupCount, store.SnapshotCount, store.DedupFactor, store.LastGcStatus), Is.EqualTo(("backups", 10L, 1, 2, 4.5, "OK")));
            Assert.That(overview.Jobs.Select(j => j.Type), Is.EquivalentTo(new[] { "gc", "prune" }));
            Assert.That((overview.Access?.TokenId, overview.Access?.CheckCommand, overview.Access?.FixCommands.Count), Is.EqualTo(("dns-1", "", 0)), "the token of the module, not that of wilco");
        });

        var config = (await SendAsync<PbsConfigDto>(HttpMethod.Get, $"/api/pbs/{server}/config")).Data!;
        Assert.That((config.Jobs.Single().Id, config.Remotes.Single().Name, config.Disks.Single().Datastore), Is.EqualTo(("nightly", "far-pbs", "backups")));
        Assert.That(new[] { config.JobsError, config.RemotesError, config.DatastoresError, config.DisksError }, Is.All.Null);

        var root = $"/api/pbs/{server}/datastores/backups";
        Assert.That((await SendAsync<List<PbsGroupDto>>(HttpMethod.Get, $"{root}/groups")).Data!.Single().BackupId, Is.EqualTo("101"));
        Assert.That((await SendAsync<List<PbsSnapshotDto>>(HttpMethod.Get, $"{root}/snapshots?type=vm&backupId=101")).Data, Has.Count.EqualTo(1));
        Assert.That((await SendAsync<PbsDatastoreContentDto>(HttpMethod.Get, $"{root}/content?refresh=true")).Error, Is.Null);
        Assert.That((await SendAsync<PbsUpdatesDto>(HttpMethod.Get, $"/api/pbs/{server}/updates")).Error, Is.Null);
        Assert.That((await SendAsync<PbsHistoryDto>(HttpMethod.Get, $"/api/pbs/{server}/history")).Error, Is.Null);
        Assert.That((await SendAsync<PbsAccessDto>(HttpMethod.Get, $"/api/pbs/{server}/access?refresh=true")).Data!.TokenId, Is.EqualTo("dns-1"));
        Assert.That((await SendAsync<List<TaskDto>>(HttpMethod.Get, $"/api/pbs/{server}/tasks")).Data!.Single().Upid, Is.EqualTo(_PbsTask));
        var log = await _Api.Services.GetRequiredService<ITaskQueryService>().GetLogAsync(server, _PbsTask, CancellationToken.None);
        Assert.That((string.Join('|', log.Lines), log.State), Is.EqualTo(("one|two", TaskState.Ok)));

        Assert.That(far.Asked.Distinct().Order(), Is.SupersetOf(new[]
        {
            "backup.list", "datastore.history", "datastore.list", "disk.list", "group.list", "job.list", "namespace.list", "remote.list", "server.history", "server.rights",
            "server.status", "server.updates", "task.list", "task.log", "task.state"
        }));
        Assert.That(direct, Is.Empty, "the token of wilco is not used any more");
    }

    // Going back to the direct client would go round the module.
    [Test]
    public async Task Pbs_WhenItsModuleIsSilentOrGone_ShouldNeverBeReachedDirectly()
    {
        var (_, session) = await PbsModuleAsync();
        var server = await PbsAsync("dns-1", DatacenterProtection.Test);
        var direct = DirectReads();
        Assert.That((await SendAsync<List<TaskDto>>(HttpMethod.Get, $"/api/pbs/{server}/tasks")).Error, Is.Null);

        await Links.Hub.ClosedAsync(session, CancellationToken.None);
        var silent = await SendAsync<List<TaskDto>>(HttpMethod.Get, $"/api/pbs/{server}/tasks");
        Assert.That((silent.Status, silent.Error?.Code), Is.EqualTo((HttpStatusCode.ServiceUnavailable, ModuleErrorCodes.Unreachable)));
        var overview = (await SendAsync<PbsOverviewDto>(HttpMethod.Get, $"/api/pbs/{server}/overview?refresh=true")).Data!;
        Assert.That((overview.Reachable, overview.Error?.Code), Is.EqualTo((false, ModuleErrorCodes.Unreachable)));

        await Links.RemoveAsync(session.Module);
        var gone = await SendAsync<List<TaskDto>>(HttpMethod.Get, $"/api/pbs/{server}/tasks");
        Assert.That((gone.Status, gone.Error?.Code), Is.EqualTo((HttpStatusCode.NotFound, ModuleErrorCodes.UnknownPlace)));
        Assert.That(direct, Is.Empty);

        await Places.TakeBackAsync("pbs", server, CancellationToken.None);
        Assert.That((await SendAsync<List<TaskDto>>(HttpMethod.Get, $"/api/pbs/{server}/tasks")).Error, Is.Null);
        Assert.That(direct, Is.Not.Empty, "the present client again");
    }

    [Test]
    public async Task Pbs_WhenGivenInTheMiddleOfARequest_ShouldNotBeChangedDirectly()
    {
        await PbsModuleAsync();
        var created = await SendAsync<DatacenterDto>(HttpMethod.Post, "/api/pbs", ApiFactory.FakePbsServer($"PBS {Guid.NewGuid():N}"));
        var server = await _Api.Services.GetRequiredService<IPbsServerRepository>().GetAsync(created.Data!.Id, CancellationToken.None);
        var clients = _Api.Services.GetRequiredService<IProxmoxClientFactory>();
        var writer = clients.CreateWriter(server!, _Person);
        await GiveAsync("pbs", server!.Id);
        var direct = DirectReads();

        Assert.That(await CodeOfAsync(writer.PostAsync("admin/datastore/backups/gc")), Is.EqualTo(ApiErrorCodes.InvalidState));
        Assert.That(direct, Is.Empty);

        // What the nodes do with the token of wilco is still judged on this token.
        await clients.CreateOwnTokenReader(server).GetAsync<System.Text.Json.JsonElement>("access/users");
        Assert.That(direct, Has.Count.EqualTo(1));
    }

    // Hidden from the token, or too many: what is not in the list may be there all the same.
    [Test]
    public async Task Pbs_WhenAListIsNotWhole_ShouldConcludeAndDeleteNothingFromIt()
    {
        var (far, _) = await PbsModuleAsync();
        var server = await PbsAsync("dns-1", DatacenterProtection.Test);
        var direct = DirectReads();
        var root = $"/api/pbs/{server}/datastores/backups";
        var whole = far.Said["backup.list"];
        var partial = whole.Replace("\"partial\":false", "\"partial\":true", StringComparison.Ordinal);
        var backup = DateTimeOffset.FromUnixTimeSeconds(_LastBackup);
        var snapshot = new PbsSnapshotRequest { BackupType = "vm", BackupId = "101", Time = backup, Action = PbsSnapshotAction.Delete, Confirm = "vm/101" };
        var groups = new PbsGroupsRequest
        {
            Action = PbsGroupAction.Delete, Confirm = "vm/101", Groups = [new PbsGroupRef { BackupType = "vm", BackupId = "101", SeenCount = 1, SeenLast = backup }]
        };

        async Task RefusedAsync(string what, HttpMethod method, string path, object? body = null)
        {
            var refused = await SendAsync<object>(method, path, body);
            Assert.That(refused.Status, Is.EqualTo(HttpStatusCode.Conflict), $"{what}: {refused.Error?.Message}");
            Assert.That(refused.Error?.Message ?? "", Does.Contain(Messages.PbsOps_GroupNotWhole), what);
        }

        using var every = Assert.EnterMultipleScope();
        // Shown, with a word where the page has a place for it; what is drawn from a group is only drawn from a whole one.
        far.Said["backup.list"] = partial.Replace("\"id\":\"101\"", "\"id\":\"102\"", StringComparison.Ordinal);
        var content = (await SendAsync<PbsDatastoreContentDto>(HttpMethod.Get, $"{root}/content?refresh=true")).Data!;
        Assert.That(content.Warnings, Has.Some.Contains(Messages.PbsOps_GroupNotWhole));
        Assert.That(content.Groups.Single().SnapshotsRead, Is.False);
        far.Said["backup.list"] = partial;
        content = (await SendAsync<PbsDatastoreContentDto>(HttpMethod.Get, $"{root}/content?refresh=true")).Data!;
        Assert.That(content.Groups.Single().SnapshotsRead, Is.True, "its one backup is there");
        Assert.That((await SendAsync<List<PbsSnapshotDto>>(HttpMethod.Get, $"{root}/snapshots?type=vm&backupId=101")).Data, Has.Count.EqualTo(1));

        await RefusedAsync("what a prune would remove", HttpMethod.Get, $"{root}/prune/simulation");
        await RefusedAsync("what a job would remove", HttpMethod.Post, $"/api/pbs/{server}/jobs/prune-preview", new PbsPrunePreviewRequest { Store = "backups", KeepLast = 1 });
        await RefusedAsync("one backup", HttpMethod.Post, $"{root}/snapshots/run", snapshot);
        await RefusedAsync("one that is not listed", HttpMethod.Post, $"{root}/snapshots/run", snapshot with { Action = PbsSnapshotAction.Notes, Time = backup.AddHours(-1) });

        // The group was whole a moment ago: it is read again where it is deleted, or protected.
        var protection = (await SendAsync<JobDto>(HttpMethod.Post, $"{root}/groups/run", groups with { Action = PbsGroupAction.Protect })).Data!;
        protection = await _Client.WaitJobAsync(protection.Id, 60);
        Assert.That((protection.State, protection.Steps.Single().Message), Is.EqualTo((JobState.Error, Messages.PbsOps_GroupNotWhole)));
        far.Said["backup.list"] = whole;
        content = (await SendAsync<PbsDatastoreContentDto>(HttpMethod.Get, $"{root}/content?refresh=true")).Data!;
        Assert.That(content.Warnings, Has.None.Contains(Messages.PbsOps_GroupNotWhole));
        far.Said["backup.list"] = partial;
        var deletion = await SendAsync<JobDto>(HttpMethod.Post, $"{root}/groups/run", groups);
        var why = deletion.Error?.Message ?? (await _Client.WaitJobAsync(deletion.Data!.Id, 60)).Steps.Single().Message;
        Assert.That(why ?? "", Does.Contain(Messages.PbsOps_GroupNotWhole));

        // Not in the list: not gone for all that.
        var gone = await Assert.ThrowsAsync<ApiException>(() => _Api.Services.GetRequiredService<IPbsService>()
            .DeleteSnapshotsAsync(server, "backups", "", "vm", "101", [backup.AddHours(-1)], _Person, CancellationToken.None));
        Assert.That(gone?.Message, Is.EqualTo(Messages.PbsOps_GroupNotWhole), "one that is not listed is not gone");

        // Nothing at all would read as "no backup".
        far.Said["backup.list"] = """{"backups":[],"unreadable":0,"partial":true}""";
        far.Said["group.list"] = """{"groups":[],"partial":true}""";
        await RefusedAsync("the backups of a group", HttpMethod.Get, $"{root}/snapshots?type=vm&backupId=101");
        await RefusedAsync("the groups", HttpMethod.Get, $"{root}/groups");
        content = (await SendAsync<PbsDatastoreContentDto>(HttpMethod.Get, $"{root}/content?refresh=true")).Data!;
        Assert.That(content.Warnings, Has.Some.Contains(Messages.PbsOps_GroupNotWhole));
        far.Said["namespace.list"] = """{"namespaces":[{"namespace":""}],"partial":true}""";
        content = (await SendAsync<PbsDatastoreContentDto>(HttpMethod.Get, $"{root}/content?refresh=true")).Data!;
        Assert.That(content.Warnings, Has.Some.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Pbs_Content_NamespacesNotAll, "backups")));
        Assert.That(direct, Is.Empty);
    }

    // The sheet of a VM, its deletion, its restore and the copies of a node say "none", "the last one" or "gone" from these lists.
    [Test]
    public async Task Pbs_WhenTheBackupsOfAGuestAreNotAllListed_ShouldNotSayWhichIsTheLastNorThatOneIsGone()
    {
        var (far, _) = await PbsModuleAsync();
        var datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var server = await PbsAsync("dns-1", DatacenterProtection.Test);
        var whole = far.Said["backup.list"].Replace("\"id\":\"101\"", "\"id\":\"100\"", StringComparison.Ordinal);
        var backup = DateTimeOffset.FromUnixTimeSeconds(_LastBackup);
        var restore = $"/api/datacenters/{datacenter.Id}/pbs-restore/{server}/backups";
        async Task<GuestPbsGroupDto> GroupAsync() =>
            (await SendAsync<GuestPbsBackupsDto>(HttpMethod.Get, $"/api/datacenters/{datacenter.Id}/guests/100/pbs-backups")).Data!.Groups.Single();
        async Task<HostBackupDto> CopiesAsync() => (await SendAsync<HostBackupDto>(HttpMethod.Get, $"/api/datacenters/{datacenter.Id}/nodes/pve-node-01/host-backup")).Data!;
        Task<Reply<object>> GoneAsync() => SendAsync<object>(HttpMethod.Get, $"{restore}/options?ns=pve-test&type=vm&id=100&time={_LastBackup - 3600}");

        using var every = Assert.EnterMultipleScope();
        far.Said["backup.list"] = whole;
        var read = await GroupAsync();
        Assert.That((read.Error, read.Exists, read.LastBackup), Is.EqualTo(((string?)null, true, (DateTimeOffset?)backup)));
        Assert.That((await CopiesAsync()).ReadError, Is.Null);
        Assert.That((await GoneAsync()).Status, Is.EqualTo(HttpStatusCode.NotFound));

        far.Said["backup.list"] = whole.Replace("\"partial\":false", "\"partial\":true", StringComparison.Ordinal);
        read = await GroupAsync();
        Assert.That((read.Error, read.LastBackup, read.Deletable.Count), Is.EqualTo((Messages.PbsOps_GroupNotWhole, (DateTimeOffset?)null, 0)));
        var plan = await _Api.Services.GetRequiredService<IGuestDeleteService>()
            .PlanAsync([new GuestTarget { DatacenterId = datacenter.Id, VmId = 100 }], CancellationToken.None);
        Assert.That(plan.Guests.Single().BackupsProblem ?? "", Does.Contain(Messages.PbsOps_GroupNotWhole), "deleted without its backups, or not at all");
        Assert.That((await CopiesAsync()).ReadError ?? "", Does.Contain(Messages.PbsOps_GroupNotWhole));
        var gone = await GoneAsync();
        var tested = await SendAsync<object>(HttpMethod.Post, $"{restore}/test?ns=pve-test", new PbsRestoreTestRequest { BackupType = "vm", BackupId = "100" });
        foreach (var refused in new[] { gone, tested })
            Assert.That((refused.Status, refused.Error?.Message), Is.EqualTo((HttpStatusCode.Conflict, Messages.PbsOps_GroupNotWhole)));
    }

    /// <summary>What wilco asks of the PBS itself.</summary>
    private ConcurrentQueue<string> DirectReads()
    {
        var asked = new ConcurrentQueue<string>();
        _Api.Network.Tamper("/api2/json/", uri =>
        {
            if (uri.Host == "fake-pbs.test")
                asked.Enqueue(uri.AbsolutePath);
            return null;
        });
        return asked;
    }

    /// <summary>The module of two PBS, "dns-1" and "dns-2", everything accepted; it answers by itself.</summary>
    private async Task<(PbsFar Far, ModuleSession Session)> PbsModuleAsync(Protection protection = Protection.Test, ProofBy proof = ProofBy.Core)
    {
        await _Api.InitializeFakePveAsync(pve => pve with { PbsServer = "fake-pbs.test" });
        var (id, _, _) = await LinkedAsync(protection, product: "pbs");
        var declared = DeclarationOf(protection, false, "pbs");
        declared = declared with { Places = [.. declared.Places, new Place("dns-2", "Other", protection)], Functions = PbsFar.Functions };
        var far = new PbsFar(Links.Hub);
        far.Session = await Links.Hub.OpenedAsync(id, declared, far, CancellationToken.None);
        Links.Hub.ToldHealth(far.Session, new AllHealth(new Dictionary<string, Health>(), proof));
        await Links.Hub.ChangeAsync(registry => registry.Accept(id, ModuleHouse.AllOf(declared)), CancellationToken.None);
        return (far, far.Session);
    }

    private sealed class PbsFar(ModuleHub hub) : IModuleTunnel
    {
        private static readonly Accepts _Name = new Accepts.Text(512);
        private static readonly Accepts _Count = new Accepts.Number(0, 1_000_000);
        private static readonly Accepts _Date = new Accepts.Number(1, 253_402_300_799);
        private static readonly Accepts _Kind = new Accepts.Choice(["vm", "ct", "host"]);
        private static readonly Accepts _YesNo = new Accepts.YesNo();

        /// <summary>The functions of the module of PBS that wilco uses, with its own parameters.</summary>
        public static readonly IReadOnlyList<Function> Functions =
        [
            Read("server.status"), Read("server.history", Period, Of), Read("server.updates"), Read("server.network"), Read("server.certificate"),
            Read("server.rights", new Parameter("path", _Name)), Read("datastore.list"), Read("datastore.history", Store, Period, Of), Read("disk.list"),
            Read("namespace.list", Store), Read("group.list", Store, May("namespace", _Name)),
            Read("backup.list", Store, May("namespace", _Name), May("kind", _Kind), May("id", _Name)), Read("job.list"), Read("remote.list"),
            Read("task.list", May("kind", _Name), May("running", new Accepts.YesNo()), May("since", _Date), May("until", _Date), May("start", _Count),
                May("limit", new Accepts.Number(1, 2000))),
            Read("task.state", new Parameter("task", _Name)), Read("task.log", new Parameter("task", _Name), May("start", _Count), May("limit", new Accepts.Number(1, 5000))),
            Danger("server.power", new Parameter("action", new Accepts.Choice(["reboot", "shutdown"]))), Change("server.restart-service"),
            Change("datastore.verify", Store, May("ignore-verified", _YesNo)), Danger("datastore.clean", Store),
            Danger("datastore.schedule-cleanup", Store, May("schedule", new Accepts.Text(128))),
            Change("datastore.create", Store, new Parameter("path", new Accepts.Text(1024)), May("schedule", new Accepts.Text(128)), May("comment", new Accepts.Text(128))),
            Danger("disk.format", Store, new Parameter("disk", new Accepts.Text(64)), May("shown-serial", new Accepts.Text(128)),
                new Parameter("shown-size", new Accepts.Number(0, long.MaxValue)), new Parameter("filesystem", new Accepts.Choice(["ext4", "xfs"]))),
            Change("namespace.create", Store, May("parent", new Accepts.Text(256)), new Parameter("name", new Accepts.Text(64))),
            Change("group.verify", Group()), Change("group.owner", Group(new Parameter("owner", new Accepts.Text(128)))), Change("group.protect", Group()),
            Change("group.unprotect", Group(new Parameter("shown", new Accepts.Text(64)))), Danger("group.prune", Group(May("rules", new Accepts.Text(4096)))),
            Danger("group.delete", Group(new Parameter("shown", new Accepts.Text(64)))),
            Change("backup.protect", Group(new Parameter("time", _Date), new Parameter("protected", _YesNo))),
            Change("backup.notes", Group(new Parameter("time", _Date), new Parameter("notes", new Accepts.Text(1024)))),
            Danger("backup.delete", Group(new Parameter("time", _Date))),
            Danger("job.save-sync", [.. Job, May("existing", _YesNo), new Parameter("remote", new Accepts.Text(32)), .. Copied, May("rate", new Accepts.Number(0, 100_000))]),
            Danger("job.save-prune", [.. Job, May("existing", _YesNo), .. new[] { "last", "hourly", "daily", "weekly", "monthly", "yearly" }.Select(k => May("keep-" + k, new Accepts.Number(0, 10_000)))]),
            Change("job.save-verify", [.. Job, May("existing", _YesNo), May("ignore-verified", _YesNo), May("outdated-after", new Accepts.Number(1, 3650))]),
            Change("job.delete", new Parameter("kind", new Accepts.Choice(["sync", "prune", "verify"])), Id),
            Danger("job.run", new Parameter("kind", new Accepts.Choice(["sync", "prune"])), Id, May("rules", new Accepts.Text(4096))), Change("job.verify", Id),
            Change("remote.add", new Parameter("name", new Accepts.Text(32)), new Parameter("host", new Accepts.Text(253)), May("port", new Accepts.Number(1, 65_535)),
                new Parameter("account", new Accepts.Text(128)), new Parameter("secret", new Accepts.Secret(1024)), May("fingerprint", new Accepts.Text(95)), May("comment", new Accepts.Text(128))),
            Change("remote.delete", new Parameter("name", new Accepts.Text(32))),
            Danger("sync.pair", [.. Job, new Parameter("source", new Accepts.Text(64)), .. Copied]), Change("task.stop", new Parameter("task", _Name))
        ];

        /// <summary>What each function answers.</summary>
        public ConcurrentDictionary<string, string> Said { get; } = new(new Dictionary<string, string>
        {
            ["server.status"] = """{"version":"4.0","release":"1","cpu":0.2,"uptime":60,"cores":8,"memoryUsed":1,"memoryTotal":2,"kernel":"6.14","partial":false}""",
            ["server.history"] = "[]",
            ["server.updates"] = "[]",
            ["server.network"] = "[]",
            ["server.certificate"] = "[]",
            ["server.rights"] = """{"path":"/","privileges":["Sys.Audit"]}""",
            ["datastore.list"] = """
                                 {"datastores":[{"name":"backups","path":"/mnt/b","total":100,"used":10,"free":90,"counts":{"vm":{"groups":1,"backups":2}},"deduplication":4.5}],"partial":false}
                                 """,
            ["datastore.history"] = "[]",
            ["disk.list"] = """{"disks":[{"name":"sdb","size":5,"datastore":"backups","partitions":[]}],"partial":false}""",
            ["namespace.list"] = """{"namespaces":[{"namespace":"","comment":null}],"partial":false}""",
            ["group.list"] = $$"""{"groups":[{"kind":"vm","id":"101","count":1,"last":{{_LastBackup}}}],"partial":false}""",
            ["backup.list"] = $$"""{"backups":[{"kind":"vm","id":"101","time":{{_LastBackup}},"size":10,"protected":false}],"unreadable":0,"partial":false,"shown":"d1","shownProtected":"d2"}""",
            ["job.list"] = """
                           {"jobs":[{"kind":"clean","id":"backups","store":"backups","schedule":"daily","enabled":true,"lastResult":"succeeded","lastMessage":"OK","lastEnded":1792458000},
                           {"kind":"prune","id":"nightly","store":"backups","schedule":"daily","enabled":true,"keepLast":3}],"errors":[],"partial":false}
                           """,
            ["remote.list"] = """{"remotes":[{"name":"far-pbs"}],"partial":false}""",
            ["task.list"] = $$"""{"tasks":[{"task":"{{_PbsTask}}","kind":"prunejob","object":"backups","started":1,"ended":2,"running":false,"result":"succeeded","message":"OK"}],"partial":false}""",
            ["task.state"] = $$"""{"task":"{{_PbsTask}}","running":false,"result":"succeeded","message":"OK"}""",
            ["task.log"] = """{"lines":["one","two"],"start":0,"total":2,"partial":false}"""
        });

        private static Parameter Store => new("store", new Accepts.Text(32));
        private static Parameter Period => new("period", new Accepts.Choice(["hour", "day", "week", "month", "year", "decade"]));
        private static Parameter Of => May("of", new Accepts.Choice(["average", "most"]));

        public ModuleSession Session { get; set; } = null!;

        public ConcurrentQueue<string> Asked { get; } = [];

        public Task<IModuleStream?> OpenAsync(Order order, CancellationToken ct) => throw new NotSupportedException();

        public ConcurrentQueue<Order> Orders { get; } = [];

        /// <summary>The changes that left, without what was read nor rehearsed.</summary>
        public IReadOnlyList<Order> Changes => [.. Orders.Where(o => !o.DryRun && Functions.Any(f => f.Name == o.Function && f.Kind != Kind.Read))];

        /// <summary>The steps of what is rehearsed.</summary>
        public ConcurrentDictionary<string, string> Steps { get; } = new() { ["job.run"] = _ByRules, ["group.prune"] = _ByRules };

        /// <summary>What a read says of this order; null: <see cref="Said" />.</summary>
        public Func<Order, string?> Reading { get; set; } = _ => null;

        /// <summary>Another end than <see cref="Said" />, or what happens before the answer.</summary>
        public Func<Order, Answer?> Answering { get; set; } = _ => null;

        public Task<bool> SendAsync(Order order, CancellationToken ct)
        {
            Asked.Enqueue(order.Function);
            Orders.Enqueue(order);
            _ = Task.Run(() => hub.Answered(Session, order.Number, order.DryRun ? ModuleHouse.Done(Steps.GetValueOrDefault(order.Function, $"[\"{order.Function}\"]"))
                : Answering(order) ?? (_Tasks.Contains(order.Function) ? new Answer.Started(_PbsTask) : ModuleHouse.Done(Reading(order) ?? Said.GetValueOrDefault(order.Function, "{}")))), CancellationToken.None);
            return Task.FromResult(true);
        }

        public Task<bool> AskOutcomeAsync(string number, CancellationToken ct) => Task.FromResult(true);

        public Task<bool> AskHealthAsync(CancellationToken ct) => Task.FromResult(true);

        public void Close(string why)
        {
        }

        private const string _ByRules = """["rules: keep-last=3","remove one backup"]""";

        /// <summary>What answers with a task to follow.</summary>
        private static readonly string[] _Tasks = ["datastore.verify", "datastore.clean", "group.verify", "job.run", "job.verify"];

        private static Parameter Id => new("id", new Accepts.Text(32));

        private static IEnumerable<Parameter> Job =>
            [Id, Store, May("namespace", new Accepts.Text(256)), new("schedule", new Accepts.Text(128)), May("comment", new Accepts.Text(128)), May("depth", new Accepts.Number(0, 7))];

        private static IEnumerable<Parameter> Copied =>
            [new("remote-store", new Accepts.Text(32)), May("remote-namespace", new Accepts.Text(256)), May("remove-vanished", _YesNo), May("confirm", new Accepts.Text(32))];

        private static Parameter[] Group(params Parameter[] more) => [Store, May("namespace", _Name), new("kind", _Kind), new("id", _Name), .. more];

        private static Function Change(string name, params Parameter[] parameters) => new(name, 1, Kind.Change, 60, parameters, Shape.Values);

        private static Function Danger(string name, params Parameter[] parameters) => new(name, 1, Kind.Danger, 60, parameters, Shape.Values);

        private static Parameter May(string name, Accepts accepts) => new(name, accepts, true);

        private static Function Read(string name, params Parameter[] parameters) =>
            new(name, 1, Kind.Read, 60, parameters, name is "server.history" or "server.updates" or "server.network" or "server.certificate" or "datastore.history" ? Shape.Table : Shape.Values);
    }
}
