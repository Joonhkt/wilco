using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Contrats.Modules;

namespace Wilco.Api.Tests.Integration;

/// <summary>The changes of a PBS that was given to its module: made there, once, and never through the client of the core for a person.</summary>
public sealed partial class LinkedModulesIntegrationTests
{
    private const string _OfTheBackup = """{"store":"backups","namespace":"","kind":"vm","id":"101","time":1792458000""";
    private const string _OfTheGroup = """{"store":"backups","namespace":"","kind":"vm","id":"101" """;
    private const string _OfTheJob = """{"id":"weekly","existing":false,"store":"backups","namespace":"","schedule":"sat 03:00","comment":"" """;

    private IPbsService Pbs => _Api.Services.GetRequiredService<IPbsService>();

    private static PbsGroupsRequest OfGroups(PbsGroupAction action, params string[] ids) => new()
    {
        Action = action, Confirm = ids.Length == 1 ? "vm/" + ids[0] : ids.Length.ToString(CultureInfo.InvariantCulture),
        Groups = [.. ids.Select(id => new PbsGroupRef { BackupType = "vm", BackupId = id, SeenCount = 1, SeenLast = DateTimeOffset.FromUnixTimeSeconds(_LastBackup) })]
    };

    private static PbsSnapshotRequest OfTheBackup(PbsSnapshotAction action) => new()
    {
        BackupType = "vm", BackupId = "101", Time = DateTimeOffset.FromUnixTimeSeconds(_LastBackup), Action = action, Notes = "", Confirm = "vm/101"
    };

    private static PbsJobRequest OfAJob(PbsJobKind kind) => new() { Kind = kind, Id = "weekly", Store = "backups", Schedule = "sat 03:00", Comment = "" };

    private static IEnumerable<TestCaseData> Gestures()
    {
        const string Store = "/datastores/backups";
        static TestCaseData Of(string path, object body, string function, string arguments) => new TestCaseData(path, body, function, arguments).SetArgDisplayNames(function, path);
        yield return Of(Store + "/gc", new PbsDatastoreActionRequest(), "datastore.clean", """{"store":"backups"}""");
        yield return Of(Store + "/verify", new PbsDatastoreActionRequest { IgnoreVerified = true }, "datastore.verify", """{"store":"backups","ignore-verified":true}""");
        yield return Of(Store + "/namespaces", new PbsNamespaceRequest { Name = "lyon" }, "namespace.create", """{"store":"backups","parent":"","name":"lyon"}""");
        yield return Of(Store + "/snapshots/run", OfTheBackup(PbsSnapshotAction.Notes), "backup.notes", _OfTheBackup + ""","notes":""}""");
        yield return Of(Store + "/snapshots/run", OfTheBackup(PbsSnapshotAction.Protect), "backup.protect", _OfTheBackup + ""","protected":true}""");
        yield return Of(Store + "/snapshots/run", OfTheBackup(PbsSnapshotAction.Unprotect), "backup.protect", _OfTheBackup + ""","protected":false}""");
        yield return Of(Store + "/snapshots/run", OfTheBackup(PbsSnapshotAction.Delete), "backup.delete", _OfTheBackup + "}");
        yield return Of(Store + "/groups/run", OfGroups(PbsGroupAction.Delete, "101"), "group.delete", _OfTheGroup + ""","shown":"d1"}""");
        yield return Of(Store + "/groups/run", OfGroups(PbsGroupAction.Protect, "101"), "group.protect", _OfTheGroup + "}");
        yield return Of(Store + "/groups/run", OfGroups(PbsGroupAction.Unprotect, "101"), "group.unprotect", _OfTheGroup + ""","shown":"d2"}""");
        yield return Of(Store + "/groups/run", OfGroups(PbsGroupAction.Verify, "101"), "group.verify", _OfTheGroup + "}");
        yield return Of(Store + "/groups/run", OfGroups(PbsGroupAction.Prune, "101"), "group.prune", _OfTheGroup + ""","rules":"keep-last=3"}""");
        yield return Of("/jobs", OfAJob(PbsJobKind.Prune) with { KeepLast = 5, KeepDaily = 0 }, "job.save-prune", _OfTheJob + ""","keep-last":5}""");
        yield return Of("/jobs", OfAJob(PbsJobKind.Verify) with { IgnoreVerified = true, OutdatedAfter = 30 }, "job.save-verify", _OfTheJob + ""","ignore-verified":true,"outdated-after":30}""");
        yield return Of("/jobs", OfAJob(PbsJobKind.Sync) with { Remote = "far-pbs", RemoteStore = "main", RemoveVanished = true, Confirm = "weekly" }, "job.save-sync",
            _OfTheJob + ""","remote":"far-pbs","remote-store":"main","remote-namespace":"","remove-vanished":true,"confirm":"weekly"}""");
        yield return Of("/jobs/prune/nightly/delete", new { }, "job.delete", """{"kind":"prune","id":"nightly"}""");
        yield return Of("/jobs/prune/nightly/run", new { }, "job.run", """{"kind":"prune","id":"nightly","rules":"keep-last=3"}""");
        yield return Of("/remotes", new PbsRemoteRequest { Name = "other-pbs", Host = "192.0.2.9", AuthId = "sync@pbs!t", Password = "hush-hush" }, "remote.add",
            """{"name":"other-pbs","host":"192.0.2.9","account":"sync@pbs!t","secret":"hush-hush"}""");
        yield return Of("/remotes/far-pbs/delete", new { }, "remote.delete", """{"name":"far-pbs"}""");
        yield return Of("/datastores", new PbsDatastoreRequest { Name = "new", Source = PbsDatastoreSource.Directory, Path = "/mnt/new/", GcSchedule = "daily" }, "datastore.create",
            """{"store":"new","path":"/mnt/new","schedule":"daily"}""");
        yield return Of("/power?withoutQuorum=true", new PbsPowerRequest { Command = PbsPowerCommand.Reboot }, "server.power", """{"action":"reboot"}""");
        yield return Of("/mute/restart-service", new { }, "server.restart-service", "{}");
    }

    // With arguments that the real module admits: those of its declaration.
    [TestCaseSource(nameof(Gestures))]
    public async Task PbsGesture_WhenGivenToAModule_ShouldBeItsOneOrder(string path, object body, string function, string arguments)
    {
        var (far, _) = await PbsModuleAsync();
        var server = await PbsAsync("dns-1", DatacenterProtection.Test);
        var direct = DirectReads();
        if (function == "group.unprotect")
            far.Said["backup.list"] = far.Said["backup.list"].Replace("\"protected\":false", "\"protected\":true", StringComparison.Ordinal);

        var made = await SendAsync<JsonElement>(HttpMethod.Post, $"/api/pbs/{server}{path}", body);
        Assert.That(made.Status, Is.EqualTo(HttpStatusCode.OK), made.Error?.Message);
        await FinishedAsync(made.Data);

        var order = far.Changes.Single();
        Assert.That((order.Place, order.Function), Is.EqualTo(("dns-1", function)));
        Assert.That(JsonNode.DeepEquals(JsonSerializer.SerializeToNode(order.Arguments), JsonNode.Parse(arguments)), Is.True, JsonSerializer.Serialize(order.Arguments));
        Assert.That(direct, Is.Empty);
        Assert.That(await AuditAsync(), Does.Not.Contain("hush-hush"));
    }

    [Test]
    public async Task PbsTask_WhenItsPbsIsGivenToAModule_ShouldBeStoppedThere()
    {
        var (far, _) = await PbsModuleAsync();
        var server = await PbsAsync("dns-1", DatacenterProtection.Test);
        far.Said["task.state"] = $$"""{"task":"{{_PbsTask}}","running":true}""";
        var direct = DirectReads();

        var stopped = await SendAsync<object>(HttpMethod.Delete, $"/api/tasks?datacenterId={server}&upid={Uri.EscapeDataString(_PbsTask)}");

        Assert.That(stopped.Status, Is.EqualTo(HttpStatusCode.OK), stopped.Error?.Message);
        Assert.That((far.Changes.Single().Function, far.Changes.Single().Arguments["task"].GetString()), Is.EqualTo(("task.stop", _PbsTask)));
        Assert.That(direct, Is.Empty);
    }

    // Going back to the direct client would go round the module.
    [Test]
    public async Task PbsChange_WhenItsModuleIsSilentOrGone_ShouldNeverBeMadeDirectly()
    {
        var (far, session) = await PbsModuleAsync();
        var server = await PbsAsync("dns-1", DatacenterProtection.Test);
        var direct = DirectReads();
        Task<OperationResult> CleanAsync() => Pbs.GarbageCollectAsync(server, "backups", _Person, CancellationToken.None);
        await CleanAsync();

        await Links.Hub.ClosedAsync(session, CancellationToken.None);
        Assert.That(await CodeOfAsync(CleanAsync()), Is.EqualTo(ModuleErrorCodes.Unreachable));
        Assert.That(await CodeOfAsync(Pbs.RunGroupsAsync(server, "backups", OfGroups(PbsGroupAction.Delete, "101"), _Person, CancellationToken.None)), Is.Not.Null);
        await Links.RemoveAsync(session.Module);
        Assert.That(await CodeOfAsync(CleanAsync()), Is.EqualTo(ModuleErrorCodes.UnknownPlace));
        Assert.That((far.Changes.Count, direct.Count), Is.EqualTo((1, 0)));

        await Places.TakeBackAsync("pbs", server, CancellationToken.None);
        await CleanAsync();
        Assert.That(direct, Has.Some.EndsWith("/admin/datastore/backups/gc"), "the present client again");
    }

    // Refused first with what it would do, then made once with the proof of exactly that.
    [Test]
    public async Task PbsChange_WhenAPasskeyIsAsked_ShouldBeShownThenSignedWithTheRulesThatItDeletesBy()
    {
        var (far, _) = await PbsModuleAsync(Protection.Production, ProofBy.Passkey);
        var server = await PbsAsync("dns-1", DatacenterProtection.Production);
        var direct = DirectReads();
        // Of this test alone: the end of a task is written on every entry of the audit that has its name.
        var task = _PbsTask.Replace("65A00000", Guid.NewGuid().ToString("N")[..8].ToUpperInvariant(), StringComparison.Ordinal);
        far.Answering = order => order.Function == "job.run" ? new Answer.Started(task) : null;
        Task<Reply<OperationResult>> RunAsync() => SendAsync<OperationResult>(HttpMethod.Post, $"/api/pbs/{server}/jobs/prune/nightly/run", new { });

        var toSign = ToSign(await RunAsync());
        Assert.That(toSign.Steps, Is.EqualTo(new[] { "rules: keep-last=3", "remove one backup" }));

        // The job was edited between the window and the touch.
        far.Steps["job.run"] = """["rules: keep-last=1"]""";
        using (Signed(toSign))
            Assert.That((await RunAsync()).Error?.Code, Is.EqualTo(ApiErrorCodes.Forbidden));
        Assert.That(far.Changes, Is.Empty);

        using (Signed(ToSign(await RunAsync())))
        {
            var made = await RunAsync();
            Assert.That(made.Data?.Upid, Is.EqualTo(task), made.Error?.Message);
            Assert.That((await RunAsync()).Error?.Code, Is.EqualTo(ApiErrorCodes.Forbidden), "one touch, one order");
        }

        var order = far.Changes.Single();
        Assert.That((order.Proof is Proof.Signed, order.Arguments["rules"].GetString()), Is.EqualTo((true, "keep-last=1")));
        Assert.That(direct, Is.Empty);

        // Waiting for the passkey is no failure: only the two refused proofs are.
        var audit = (await SendAsync<AuditPage>(HttpMethod.Get, $"/api/audit?action={AuditActions.PbsPrune}&pageSize=50")).Data!;
        Assert.That(audit.Items.Where(a => a.EntityId?.StartsWith(server, StringComparison.Ordinal) == true).Select(a => a.Success), Is.EquivalentTo(new[] { false, true, false }));
    }

    // Never told as done, nor as not done; and never sent again.
    [TestCase("outcome-unknown", true)]
    [TestCase("bad-result", true)]
    [TestCase("too-large", true)]
    [TestCase("no-right", false)]
    [TestCase("in-use", false)]
    public async Task PbsChange_WhenItsEndIsNotKnown_ShouldBePerhapsDone(string said, bool isPerhapsDone)
    {
        var (far, _) = await PbsModuleAsync();
        var server = await PbsAsync("dns-1", DatacenterProtection.Test);
        var direct = DirectReads();
        far.Answering = order => order.Function == "datastore.verify" ? new Answer.Failed(said, "cut") : null;

        var error = await Assert.CatchAsync<ApiException>(() => Pbs.VerifyAsync(server, "backups", new PbsDatastoreActionRequest(), _Person, CancellationToken.None));

        Assert.That((error!.AnswerLost, error.Code == ModuleErrorCodes.OutcomeUnknown, far.Changes.Count, direct.Count), Is.EqualTo((isPerhapsDone, isPerhapsDone, 1, 0)), error.Message);
    }

    // The job sends what was signed, and nothing when what it takes has changed since.
    [Test]
    public async Task PbsJob_WhenItsOneOrderIsSigned_ShouldSendThatOrderAndNothingElse()
    {
        var (far, _) = await PbsModuleAsync(Protection.Production, ProofBy.Passkey);
        var server = await PbsAsync("dns-1", DatacenterProtection.Production);
        var direct = DirectReads();
        Task<Reply<JobDto>> DeleteAsync() => SendAsync<JobDto>(HttpMethod.Post, $"/api/pbs/{server}/datastores/backups/groups/run", OfGroups(PbsGroupAction.Delete, "101"));

        var toSign = ToSign(await DeleteAsync());
        far.Said["backup.list"] = far.Said["backup.list"].Replace("\"d1\"", "\"d9\"", StringComparison.Ordinal);
        using (Signed(toSign))
        {
            var changed = await DeleteAsync();
            Assert.That(changed.Error is not null || (await _Client.WaitJobAsync(changed.Data!.Id, 60)).State == JobState.Error, Is.True);
        }

        Assert.That(far.Changes, Is.Empty);
        using (Signed(ToSign(await DeleteAsync())))
        {
            var started = await DeleteAsync();
            Assert.That(started.Data, Is.Not.Null, started.Error?.Message);
            var job = await _Client.WaitJobAsync(started.Data!.Id, 60);
            Assert.That(job.State, Is.EqualTo(JobState.Ok), job.Steps.Single().Message);
        }

        var order = far.Changes.Single();
        Assert.That((order.Function, order.Proof is Proof.Signed, order.Arguments["shown"].GetString()), Is.EqualTo(("group.delete", true, "d9")));
        Assert.That(direct, Is.Empty);
    }

    // One touch covers one order: the first is not sent either.
    [Test]
    public async Task PbsJob_WhenSeveralOrdersWouldBeSigned_ShouldBeRefusedBeforeTheFirst()
    {
        var (far, _) = await PbsModuleAsync(Protection.Production, ProofBy.Passkey);
        var server = await PbsAsync("dns-1", DatacenterProtection.Production);
        var direct = DirectReads();
        TwoGroups(far);
        FreeDisk(far);
        var root = $"/api/pbs/{server}/datastores";

        foreach (var (path, body) in new (string, object)[]
                 {
                     ($"{root}/backups/prune", new { }), ($"{root}/backups/groups/run", OfGroups(PbsGroupAction.Delete, "101", "102")), (root, _OnADisk)
                 })
        {
            var refused = await SendAsync<object>(HttpMethod.Post, path, body);
            Assert.That((refused.Status, refused.Error?.Message), Is.EqualTo((HttpStatusCode.Conflict, Messages.Error_Module_SeveralSignatures)), path);
        }

        Assert.That((far.Changes.Count, direct.Count), Is.EqualTo((0, 0)));
    }

    // The disk that is formatted is the one that was read; its cleaning is planned afterwards.
    [Test]
    public async Task PbsDatastore_WhenOnADisk_ShouldBeFormattedThenCleaned()
    {
        var (far, _) = await PbsModuleAsync();
        var server = await PbsAsync("dns-1", DatacenterProtection.Test);
        var direct = DirectReads();
        FreeDisk(far);

        var made = await SendAsync<JsonElement>(HttpMethod.Post, $"/api/pbs/{server}/datastores", _OnADisk);
        Assert.That(made.Status, Is.EqualTo(HttpStatusCode.OK), made.Error?.Message);
        await FinishedAsync(made.Data);

        Assert.That(far.Changes.Select(o => o.Function), Is.EqualTo(new[] { "disk.format", "datastore.schedule-cleanup" }));
        Assert.That(JsonNode.DeepEquals(JsonSerializer.SerializeToNode(far.Changes[0].Arguments),
            JsonNode.Parse("""{"store":"new","disk":"sdc","filesystem":"ext4","shown-serial":"S-1","shown-size":4096}""")), Is.True, JsonSerializer.Serialize(far.Changes[0].Arguments));
        Assert.That(far.Changes[1].Arguments["schedule"].GetString(), Is.EqualTo("daily"));
        Assert.That(direct, Is.Empty);
    }

    [Test]
    public async Task PbsPrune_WhenGivenToAModule_ShouldRunItsJobsThenClean()
    {
        var (far, _) = await PbsModuleAsync();
        var server = await PbsAsync("dns-1", DatacenterProtection.Test);
        var direct = DirectReads();

        var made = await SendAsync<JsonElement>(HttpMethod.Post, $"/api/pbs/{server}/datastores/backups/prune", new { });
        Assert.That(made.Status, Is.EqualTo(HttpStatusCode.OK), made.Error?.Message);
        await FinishedAsync(made.Data);

        Assert.That(far.Changes.Select(o => o.Function), Is.EqualTo(new[] { "job.run", "datastore.clean" }));
        Assert.That(direct, Is.Empty);
    }

    // Nobody is in front of a page to sign: where a passkey is asked, they keep the present client.
    [Test]
    public async Task PbsChange_WhenNobodyCanSign_ShouldKeepThePresentClientUntilTheModuleTakesTheArming()
    {
        var (far, session) = await PbsModuleAsync(Protection.Production, ProofBy.Passkey);
        var server = await PbsAsync("dns-1", DatacenterProtection.Production);
        var record = await RecordOfAsync(server);
        var direct = DirectReads();
        Arming.Arm(_Tester, record);

        await Pbs.GarbageCollectAsync(server, "backups", _Scheduled, CancellationToken.None);
        using (Arming.EnterToolGrant(_Key.ArmingId, record, DateTimeOffset.UtcNow.AddMinutes(10)))
            await Pbs.GarbageCollectAsync(server, "backups", _Key, CancellationToken.None);
        Assert.That((direct.Count(p => p.EndsWith("/gc", StringComparison.Ordinal)), far.Changes.Count), Is.EqualTo((2, 0)));

        Links.Hub.ToldHealth(session, new AllHealth(new Dictionary<string, Health>(), ProofBy.Core));
        await Pbs.GarbageCollectAsync(server, "backups", _Scheduled, CancellationToken.None);
        Assert.That((direct.Count(p => p.EndsWith("/gc", StringComparison.Ordinal)), far.Changes.Single().Proof is Proof.Armed), Is.EqualTo((2, true)), "their arming is enough");
    }

    // The strictest of the module and of wilco counts, for a person too.
    [Test]
    public async Task PbsChange_WhenTheModuleCallsAProductionATest_ShouldStillBeSigned()
    {
        var (far, _) = await PbsModuleAsync(Protection.Test, ProofBy.Passkey);
        var production = await PbsAsync("dns-1", DatacenterProtection.Production);
        var test = await PbsAsync("dns-2", DatacenterProtection.Test);

        ToSign(await SendAsync<object>(HttpMethod.Post, $"/api/pbs/{production}/datastores/backups/gc"));
        ToSign(await SendAsync<object>(HttpMethod.Post, $"/api/pbs/{production}/datastores/backups/groups/run", OfGroups(PbsGroupAction.Delete, "101")));
        Assert.That(far.Changes, Is.Empty);

        Assert.That((await SendAsync<object>(HttpMethod.Post, $"/api/pbs/{test}/datastores/backups/gc")).Error, Is.Null);
        Assert.That(far.Changes.Single().Place, Is.EqualTo("dns-2"));
    }

    // Under the approval of a person, for this server, whatever its module calls it.
    [TestCase(Protection.Production)]
    [TestCase(Protection.Test)]
    public async Task PbsChange_WhenAKeyAsks_ShouldWantItsApprovalForThisServer(Protection said)
    {
        var (far, _) = await PbsModuleAsync(said);
        var server = await RecordOfAsync(await PbsAsync("dns-1", DatacenterProtection.Production));
        var other = await RecordOfAsync(await PbsAsync("dns-2", DatacenterProtection.Production));
        var direct = DirectReads();
        Task<OperationResult> CleanAsync() => Pbs.GarbageCollectAsync(server.Id, "backups", _Key, CancellationToken.None);
        async Task RefusedAsync(string why)
        {
            Assert.That(await CodeOfAsync(CleanAsync()), Is.EqualTo(ApiErrorCodes.DatacenterLocked), why);
            string? group;
            try
            {
                var job = await Pbs.RunGroupsAsync(server.Id, "backups", OfGroups(PbsGroupAction.Delete, "101"), _Key, CancellationToken.None);
                group = (await _Client.WaitJobAsync(job.Id, 60)).State.ToString();
            }
            catch (ApiException refused)
            {
                group = refused.Code;
            }

            Assert.That(group, Is.EqualTo(ApiErrorCodes.DatacenterLocked), why);
        }

        // Its person is armed: that is not for the key.
        Arming.Arm(_Tester, server);
        await RefusedAsync("no approval");
        using (Arming.EnterToolGrant(_Key.ArmingId, other, DateTimeOffset.UtcNow.AddMinutes(10)))
            await RefusedAsync("of another server");
        Assert.That(far.Changes, Is.Empty);

        using (Arming.EnterToolGrant(_Key.ArmingId, server, DateTimeOffset.UtcNow.AddMinutes(10)))
            await CleanAsync();
        Assert.That(far.Changes.Single().Proof, Is.TypeOf<Proof.Armed>());
        Assert.That(direct, Is.Empty);
    }

    [Test]
    public async Task PbsJob_WhenItsKeyIsRevokedInTheMiddle_ShouldStopThereAndSayIt()
    {
        var (far, _) = await PbsModuleAsync();
        var server = await PbsAsync("dns-1", DatacenterProtection.Test);
        var direct = DirectReads();
        TwoGroups(far);
        // Before its answer: the next order finds the key revoked.
        far.Answering = order =>
        {
            if (order.Function == "group.delete")
                SaveKeyAsync(DateTimeOffset.UtcNow).GetAwaiter().GetResult();
            return null;
        };

        var job = await Pbs.RunGroupsAsync(server, "backups", OfGroups(PbsGroupAction.Delete, "101", "102"), _Key, CancellationToken.None);
        var ended = await _Client.WaitJobAsync(job.Id, 60);

        Assert.That(ended.Steps.Take(2).Select(s => s.State), Is.EqualTo(new[] { JobState.Ok, JobState.Error }));
        Assert.That(string.Join('|', ended.Steps.Select(s => s.Message)), Does.Contain(Messages.Error_ApiToken_Revoked));
        Assert.That(far.Changes.Select(o => o.Function), Is.EqualTo(new[] { "group.delete" }));
        Assert.That(direct, Is.Empty);
    }

    // The rest of the job is not sent, and says why; what was done stays told as done.
    [Test]
    public async Task PbsJob_WhenItsArmingEndsInTheMiddle_ShouldStopThere()
    {
        var (far, _) = await PbsModuleAsync(Protection.Production);
        var server = await RecordOfAsync(await PbsAsync("dns-1", DatacenterProtection.Production));
        var direct = DirectReads();
        TwoGroups(far);
        await _Client.ArmPbsAsync(server.Id);
        // Before its answer: the next order finds nobody armed.
        far.Answering = order =>
        {
            if (order.Function == "group.delete")
                Arming.Disarm(_Tester, server);
            return null;
        };

        var started = await SendAsync<JobDto>(HttpMethod.Post, $"/api/pbs/{server.Id}/datastores/backups/groups/run", OfGroups(PbsGroupAction.Delete, "101", "102"));
        Assert.That(started.Data, Is.Not.Null, started.Error?.Message);
        var job = await _Client.WaitJobAsync(started.Data!.Id, 60);

        Assert.That(job.Steps.Take(2).Select(s => s.State), Is.EqualTo(new[] { JobState.Ok, JobState.Error }), string.Join('|', job.Steps.Select(s => s.Message)));
        Assert.That(far.Changes.Single().Arguments["id"].GetString(), Is.EqualTo("101"));
        Assert.That(direct, Is.Empty);
    }

    // One order for the two; half of it through the present client would go round the module.
    [Test]
    public async Task PbsSyncPair_WhenTheTwoAreGivenToTheModule_ShouldBeOneOrderOfTheTarget()
    {
        var (far, _) = await PbsModuleAsync();
        var source = await RecordOfAsync(await PbsAsync("dns-1", DatacenterProtection.Production));
        var other = (await SendAsync<DatacenterDto>(HttpMethod.Post, "/api/pbs", ApiFactory.FakePbsServer("PBS Lyon") with { ApiUrl = "http://fake-pbs2.test:8007" })).Data!.Id;
        var direct = DirectReads();
        var request = new PbsSyncPairRequest
        {
            OtherServerId = other, Direction = PbsSyncDirection.To, SourceStore = "backups", TargetStore = "backups", JobId = "copy-1", Schedule = "daily"
        };
        Task<Reply<object>> CreateAsync() => SendAsync<object>(HttpMethod.Post, $"/api/pbs/{source.Id}/sync-pairs", request);

        Arming.Arm(_Tester, source);
        var one = await CreateAsync();
        Assert.That((one.Status, one.Error?.Message), Is.EqualTo((HttpStatusCode.Conflict, Messages.PbsSync_OneModule)));

        // Its account is made on the one that is copied: a production there counts, whatever the other is.
        await GiveAsync("pbs", other, "dns-2");
        Arming.Disarm(_Tester, source);
        Assert.That((await CreateAsync()).Error?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
        Assert.That(far.Changes, Is.Empty);

        Arming.Arm(_Tester, source);
        Assert.That((await CreateAsync()).Error, Is.Null);
        var order = far.Changes.Single();
        Assert.That((order.Place, order.Function, order.Arguments["source"].GetString(), order.Arguments["id"].GetString()), Is.EqualTo(("dns-2", "sync.pair", "dns-1", "copy-1")));
        Assert.That(direct, Is.Empty);
    }

    // The VM would be gone before anyone could sign for its backups.
    [Test]
    public async Task GuestDelete_WhenItsBackupsWouldBeSigned_ShouldBeRefusedBeforeTheVmIsDeleted()
    {
        var (far, _) = await PbsModuleAsync(Protection.Production, ProofBy.Passkey);
        far.Said["backup.list"] = far.Said["backup.list"].Replace("\"id\":\"101\"", "\"id\":\"100\"", StringComparison.Ordinal);
        var datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        await PbsAsync("dns-1", DatacenterProtection.Production);
        var service = _Api.Services.GetRequiredService<IGuestDeleteService>();
        var target = new GuestTarget { DatacenterId = datacenter.Id, VmId = 100 };
        var guest = (await service.PlanAsync([target], CancellationToken.None)).Guests.Single();
        Assert.That(guest.Backups, Is.Not.Empty, guest.BackupsProblem);
        var request = new GuestDeleteRequest
        {
            Targets = [target], Confirm = guest.Name, Backups = true, StopFirst = true, SeenBackups = [.. GuestDeleteRules.BackupKeys([guest])]
        };

        var refused = await Assert.ThrowsAsync<ApiException>(() => service.DeleteAsync(request, _Person, CancellationToken.None));

        Assert.That((refused!.Message, far.Changes.Count), Is.EqualTo((Messages.Error_Module_SeveralSignatures, 0)));
    }

    // Every planned action of a PBS, from its run: under the approval given when it was saved, its author is not armed.
    [TestCase(ActionStepKind.PbsVerify, "datastore.verify")]
    [TestCase(ActionStepKind.PbsGarbageCollect, "datastore.clean")]
    [TestCase(ActionStepKind.PbsPrune, "job.run", "datastore.clean")]
    [TestCase(ActionStepKind.PbsVerifyGroups, "group.verify")]
    [TestCase(ActionStepKind.PbsReboot, "server.power")]
    [TestCase(ActionStepKind.PbsShutdown, "server.power")]
    [TestCase(ActionStepKind.PbsTestConnection)]
    public async Task PbsSchedule_WhenItsPbsIsGivenToAModule_ShouldGoThroughIt(ActionStepKind kind, params string[] functions)
    {
        var (far, _) = await PbsModuleAsync(Protection.Production);
        var datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var server = await PbsAsync("dns-1", DatacenterProtection.Production);
        var direct = DirectReads();
        async Task<ActionPlanLaunch> RunAsync(ScheduleArmedBy? approvedBy)
        {
            var step = new ActionStepDto { Kind = kind, Storage = "backups", Groups = [new PbsGroupRef { BackupType = "vm", BackupId = "101" }] };
            return await _Api.Services.GetRequiredService<IActionPlanRunner>().LaunchAsync(
                new ActionPlanRun(1, "Night", datacenter.Id, [], [step], DateTimeOffset.UtcNow, DatacenterProtection.Test, _Scheduled with { Roles = [UserRoles.DevOps] },
                    new AccessInputs(_Tester, "tester@example.com", [UserRoles.DevOps], []), TargetKind: PlanTargetKind.Pbs, TargetId: server, PbsArmed: true) { ApprovedBy = approvedBy },
                CancellationToken.None);
        }

        Assert.That((await RunAsync(null)).Refusal, Is.EqualTo(Messages.ActionPlanner_Refused_ToSave));
        Assert.That(far.Changes, Is.Empty);

        var asked = far.Asked.Count;
        var launched = await RunAsync(ScheduleArmedBy.Code);
        Assert.That(launched.Refusal, Is.Null);
        var job = await _Client.WaitJobAsync(launched.Job!.Id, 60);
        Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join('|', job.Steps.Select(s => s.Message)));
        // A prune goes on in a job of its own.
        for (var i = 0; i < 300 && far.Changes.Count < functions.Length; i++)
            await Task.Delay(100);

        Assert.That(far.Changes.Select(o => o.Function), Is.EqualTo(functions));
        Assert.That(far.Changes.Select(o => o.Proof), Is.All.TypeOf<Proof.Armed>());
        Assert.That(far.Changes.Select(o => o.Place), Is.All.EqualTo("dns-1"));
        if (functions is ["server.power"])
            Assert.That(far.Changes.Single().Arguments["action"].GetString(), Is.EqualTo(kind == ActionStepKind.PbsReboot ? "reboot" : "shutdown"));
        Assert.That(far.Asked.Count, Is.GreaterThan(asked));
        Assert.That(direct, Is.Empty);
    }

    // --- Steps ---

    private static readonly PbsDatastoreRequest _OnADisk = new() { Name = "new", Source = PbsDatastoreSource.Disk, Disk = "sdc", DiskSerial = "S-1", GcSchedule = "daily", Confirm = "sdc" };

    private static void FreeDisk(PbsFar far) => far.Said["disk.list"] = """{"disks":[{"name":"sdc","size":4096,"serial":"S-1","used":"unused","partitions":[]}],"partial":false}""";

    /// <summary>The groups 101 and 102, one backup each.</summary>
    private static void TwoGroups(PbsFar far)
    {
        far.Said["group.list"] = $$"""{"groups":[{"kind":"vm","id":"101","count":1,"last":{{_LastBackup}}},{"kind":"vm","id":"102","count":1,"last":{{_LastBackup}}}],"partial":false}""";
        far.Reading = order => order.Function == "backup.list" && order.Arguments.TryGetValue("id", out var id)
            ? far.Said["backup.list"].Replace("\"id\":\"101\"", $"\"id\":\"{id.GetString()}\"", StringComparison.Ordinal)
            : null;
    }

    private async Task<DatacenterRecord> RecordOfAsync(string server) => (await _Api.Services.GetRequiredService<IPbsServerRepository>().GetAsync(server, CancellationToken.None))!;

    /// <summary>What was started, to its end, without a failure.</summary>
    private async Task FinishedAsync(JsonElement made)
    {
        if (made.ValueKind != JsonValueKind.Object || (made.TryGetProperty("job", out var started) ? started : made) is not { ValueKind: JsonValueKind.Object } job
                                                   || !job.TryGetProperty("steps", out _))
            return;
        var over = await _Client.WaitJobAsync(job.GetProperty("id").GetString()!, 60);
        Assert.That(over.State, Is.EqualTo(JobState.Ok), string.Join('|', over.Steps.Select(s => s.Message)));
    }

    /// <summary>What the page has to show and sign: nothing was made yet.</summary>
    private static ModuleToSignDto ToSign<T>(Reply<T> refused)
    {
        Assert.That((refused.Status, refused.Error?.Code), Is.EqualTo((HttpStatusCode.Forbidden, ApiErrorCodes.PasskeySignatureRequired)), refused.Error?.Message);
        return JsonSerializer.Deserialize<ModuleToSignDto>(refused.Error!.Context!)!;
    }

    /// <summary>The page repeats its request with this signature, until the end of the scope.</summary>
    private Headers Signed(ModuleToSignDto toSign)
    {
        _Client.DefaultRequestHeaders.Add(ApiHeaders.ModuleProof,
            JsonSerializer.Serialize(new ModuleProofDto { ChallengeId = toSign.Challenge.ChallengeId, Response = Simulated(toSign.Challenge.Options) }));
        return new Headers(_Client);
    }

    private readonly struct Headers(HttpClient client) : IDisposable
    {
        public void Dispose() => client.DefaultRequestHeaders.Remove(ApiHeaders.ModuleProof);
    }
}
