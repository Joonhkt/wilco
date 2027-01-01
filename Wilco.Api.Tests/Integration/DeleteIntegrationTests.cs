using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Deletions against the fake Proxmox and the fake PBS: an orphan group from the PBS page (safeguards, group retyped,
///     audit); stopped VMs from the Inventory or the page, with or without their PBS backups (name or number retyped, refusal of a running
///     VM).
/// </summary>
[TestFixture]
public sealed class DeleteIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;
    private DatacenterDto _Pbs = null!;

    // One API per test (new database and fake cluster), released at TearDown.
    [SetUp]
    public async Task SetUp()
    {
        _Factory = await _Hosts.GetAsync();
        await _Factory.InitializeFakePveAsync(pve => pve with { PbsServer = "fake-pbs.test" }, pbs => pbs with { PbsNamespaces = ["pve-test", "pve-lyon"] });
        _Client = _Factory.CreateClient();
        // The "pbs" storage of the fake cluster writes into the "pve-test" namespace of the fake PBS.
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var response = await _Client.PostAsJsonAsync("/api/pbs", ApiFactory.FakePbsServer("PBS ménage") with { TokenId = ApiFactory.FakePbsToken });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        _Pbs = body.Data!;
    }

    [TearDown]
    public void TearDown() => _Client.Dispose();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task RunGroups_WhenDeleting_ShouldAskTheGroupThenDeleteEvenAMatchedOneAndAudit()
    {
        var url = $"/api/pbs/{_Pbs.Id}/datastores/backups/groups/run";
        PbsGroupRef Group(string id) => new() { Namespace = "pve-test", BackupType = "vm", BackupId = id };
        var before = await GetAsync<PbsDatastoreContentDto>($"/api/pbs/{_Pbs.Id}/datastores/backups/content?refresh=true");
        var matched = before.Groups.First(g => g is { Namespace: "pve-test", BackupType: "vm", Match.Kind: PbsMatchKind.Matched, ProtectedCount: 0 }).BackupId;

        var wrongName = await _Client.PostAsJsonAsync(url, new PbsGroupsRequest { Action = PbsGroupAction.Delete, Groups = [Group("120")], Confirm = "vm/12" },
            ApiFactory.Json);
        var job = await PostAsync<JobDto>(url, new PbsGroupsRequest { Action = PbsGroupAction.Delete, Groups = [Group("120"), Group(matched)], Confirm = "2" });
        var done = await WaitAsync(job.Id);
        var content = await GetAsync<PbsDatastoreContentDto>($"/api/pbs/{_Pbs.Id}/datastores/backups/content?refresh=true");
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.PbsGroupDelete}&pageSize=50");

        Assert.Multiple(() =>
        {
            Assert.That(wrongName.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "groupe mal ressaisi");
            Assert.That(done.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", done.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}")));
            Assert.That(content.Groups.Any(g => g is { Namespace: "pve-test", BackupType: "vm" } && (g.BackupId == "120" || g.BackupId == matched)), Is.False,
                "orphelin et groupe d'une VM existante supprimés");
            Assert.That(audit.Items.Count(a => a.Success), Is.EqualTo(2));
            Assert.That(audit.Items.Count(a => !a.Success), Is.EqualTo(1), "le refus audité");
        });
    }

    /// <summary>
    ///     The group is read again just before its deletion: unreadable, a backup protected or a backup added since the confirmation, nothing
    ///     is deleted (PBS would remove the unprotected ones before refusing).
    /// </summary>
    [TestCase("unreadable")]
    [TestCase("protected")]
    [TestCase("newer")]
    [TestCase("older added")]
    public async Task RunGroups_WhenTheGroupChangedOrIsUnreadableAtTheDeletion_ShouldDeleteNothing(string change)
    {
        var url = $"/api/pbs/{_Pbs.Id}/datastores/backups";
        var before = await GetAsync<PbsDatastoreContentDto>($"{url}/content?refresh=true");
        var target = before.Groups.First(g => g is { Namespace: "pve-test", BackupType: "vm", ProtectedCount: 0, Count: > 1 });
        var time = change == "newer" ? target.LastBackup!.Value.AddHours(1) : target.LastBackup!.Value;
        var answer = change == "unreadable"
            ? "{\"data\":\"busy\"}"
            // "older added": more backups than shown, none newer (brought by a synchronization).
            : $"{{\"data\":[{string.Join(',', Enumerable.Range(0, change == "older added" ? target.Count + 1 : 1).Select(i => $"{{\"backup-type\":\"vm\",\"backup-id\":\"{target.BackupId}\",\"backup-time\":{time.AddHours(-i).ToUnixTimeSeconds()},\"size\":1,\"protected\":{(change == "protected" ? "true" : "false")}}}"))}]}}";
        const string Path = "/datastore/backups/snapshots";
        _Factory.Network.Tamper(Path, uri => uri.Query.Contains($"backup-id={target.BackupId}", StringComparison.Ordinal) ? answer : null);

        var job = await PostAsync<JobDto>($"{url}/groups/run", new PbsGroupsRequest
        {
            Action = PbsGroupAction.Delete, Confirm = $"vm/{target.BackupId}",
            Groups = [new PbsGroupRef { Namespace = target.Namespace, BackupType = target.BackupType, BackupId = target.BackupId }]
        });
        var done = await WaitAsync(job.Id);
        _Factory.Network.Untamper(Path);
        var after = await GetAsync<PbsDatastoreContentDto>($"{url}/content?refresh=true");
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.PbsGroupDelete}&pageSize=50");

        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.EqualTo(JobState.Error));
            Assert.That(after.Groups.FirstOrDefault(g => g.Key == target.Key)?.Count, Is.EqualTo(target.Count));
            Assert.That(audit.Items.Count(a => !a.Success), Is.EqualTo(1), "refus audité");
        });
    }

    /// <summary>A backup made since the list was shown: the group is refused at the request.</summary>
    [Test]
    public async Task RunGroups_WhenTheGroupHoldsMoreThanWhatWasShown_ShouldRefuseTheDeletion()
    {
        var url = $"/api/pbs/{_Pbs.Id}/datastores/backups";
        var before = await GetAsync<PbsDatastoreContentDto>($"{url}/content?refresh=true");
        var target = before.Groups.First(g => g is { Namespace: "pve-test", BackupType: "vm", ProtectedCount: 0, Count: > 1 });

        using var refused = await _Client.PostAsJsonAsync($"{url}/groups/run", new PbsGroupsRequest
        {
            Action = PbsGroupAction.Delete, Confirm = $"vm/{target.BackupId}",
            Groups =
            [
                new PbsGroupRef
                {
                    Namespace = target.Namespace, BackupType = target.BackupType, BackupId = target.BackupId, SeenCount = target.Count - 1, SeenLast = target.LastBackup
                }
            ]
        }, ApiFactory.Json);

        Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
    }

    [Test]
    public async Task RunGroups_WhenPruning_ShouldApplyTheRetentionOfThePruneJobAndAudit()
    {
        // Retention of the fake prune job: 14 daily, 8 weekly, 6 monthly (the fake keeps the 28 most recent and the protected ones).
        var url = $"/api/pbs/{_Pbs.Id}/datastores/backups/groups/run";
        var before = await GetAsync<PbsDatastoreContentDto>($"/api/pbs/{_Pbs.Id}/datastores/backups/content?refresh=true");
        var biggest = before.Groups.Where(g => g.Namespace == "pve-test").MaxBy(g => g.Count)!;

        var job = await PostAsync<JobDto>(url, new PbsGroupsRequest
        {
            Action = PbsGroupAction.Prune, Groups = [new PbsGroupRef { Namespace = biggest.Namespace, BackupType = biggest.BackupType, BackupId = biggest.BackupId }]
        });
        var done = await WaitAsync(job.Id);
        var after = await GetAsync<PbsDatastoreContentDto>($"/api/pbs/{_Pbs.Id}/datastores/backups/content?refresh=true");
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.PbsPrune}&pageSize=50");
        var kept = after.Groups.Single(g => g.Key == biggest.Key).Count;

        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", done.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}")));
            Assert.That(kept, Is.LessThanOrEqualTo(Math.Min(biggest.Count, 28 + biggest.ProtectedCount)), "28 gardées au plus, plus les protégées");
            Assert.That(audit.Items.Count(a => a.Success), Is.EqualTo(1));
        });
    }

    [Test]
    public async Task RunGroups_WhenPruningWhileADatastorePruneRuns_ShouldWaitForItsEnd()
    {
        // Like a deletion: pruning a group during the datastore prune would take folders away from it mid-way ("ENOENT").
        await _Client.ArmPbsAsync(_Pbs.Id);
        var before = await GetAsync<PbsDatastoreContentDto>($"/api/pbs/{_Pbs.Id}/datastores/backups/content?refresh=true");
        var biggest = before.Groups.Where(g => g.Namespace == "pve-test").MaxBy(g => g.Count)!;
        var datastore = await PostAsync<OperationResult>($"/api/pbs/{_Pbs.Id}/datastores/backups/prune", new { });

        var job = await PostAsync<JobDto>($"/api/pbs/{_Pbs.Id}/datastores/backups/groups/run", new PbsGroupsRequest
        {
            Action = PbsGroupAction.Prune, Groups = [new PbsGroupRef { Namespace = biggest.Namespace, BackupType = biggest.BackupType, BackupId = biggest.BackupId }]
        });
        // Wait observed (the job shows that it waits for the datastore prune), without a fixed delay.
        var waiting = await GetAsync<JobDto>($"/api/jobs/{job.Id}");
        for (var i = 0; i < 300 && !waiting.IsFinished && !waiting.Steps.Any(s => s.Watch is not null); i++)
        {
            await Task.Delay(50);
            waiting = await GetAsync<JobDto>($"/api/jobs/{job.Id}");
        }

        Assert.That(waiting.Steps.Any(s => s.Watch is not null), Is.True, "le job affiche qu'il attend la purge du datastore");
        var done = await WaitAsync(job.Id);
        if (datastore.Job is { } prunes)
            await WaitAsync(prunes.Id);

        Assert.Multiple(() =>
        {
            Assert.That(waiting.IsFinished, Is.False, "la purge du groupe attend celle du datastore");
            Assert.That(done.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", done.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}")));
        });
    }

    [Test]
    public async Task RunGroups_WhenDeletingAProtectedGroupWithSnapshotsUnread_ShouldStillRefuseAndKeepItWhole()
    {
        // Snapshots not read (setting off): PBS would remove the unprotected backups before refusing; the API counts the protected ones.
        var url = $"/api/pbs/{_Pbs.Id}/datastores/backups/groups/run";
        var read = await GetAsync<PbsDatastoreContentDto>($"/api/pbs/{_Pbs.Id}/datastores/backups/content?refresh=true");
        var target = read.Groups.First(g => g.ProtectedCount > 0);
        (await _Client.PutAsJsonAsync($"/api/settings/{PbsSettings.ReadSnapshots.Key}", new SettingUpdateRequest { Value = "false" })).EnsureSuccessStatusCode();
        var unread = await GetAsync<PbsDatastoreContentDto>($"/api/pbs/{_Pbs.Id}/datastores/backups/content?refresh=true");
        var label = $"{target.BackupType}/{target.BackupId}";

        var response = await _Client.PostAsJsonAsync(url, new PbsGroupsRequest
        {
            Action = PbsGroupAction.Delete, Confirm = label,
            Groups = [new PbsGroupRef { Namespace = target.Namespace, BackupType = target.BackupType, BackupId = target.BackupId }]
        }, ApiFactory.Json);
        var snapshots = await GetAsync<IReadOnlyList<PbsSnapshotDto>>(
            $"/api/pbs/{_Pbs.Id}/datastores/backups/snapshots?ns={target.Namespace}&type={target.BackupType}&backupId={target.BackupId}");

        Assert.Multiple(() =>
        {
            Assert.That(unread.Groups.Single(g => g.Key == target.Key).SnapshotsRead, Is.False);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(snapshots, Has.Count.EqualTo(target.Count), "aucune sauvegarde retirée");
        });
    }

    [Test]
    public async Task RunSnapshot_WhenDeletingDuringADatastorePrune_ShouldRefuse()
    {
        await _Client.ArmPbsAsync(_Pbs.Id);
        var snapshots = await GetAsync<IReadOnlyList<PbsSnapshotDto>>($"/api/pbs/{_Pbs.Id}/datastores/backups/snapshots?ns=pve-test&type=vm&backupId=100");
        var target = snapshots.First(s => !s.Protected);
        var prunes = await PostAsync<OperationResult>($"/api/pbs/{_Pbs.Id}/datastores/backups/prune", new { });

        var response = await _Client.PostAsJsonAsync($"/api/pbs/{_Pbs.Id}/datastores/backups/snapshots/run", new PbsSnapshotRequest
        {
            Namespace = "pve-test", BackupType = "vm", BackupId = "100", Time = target.Time, Action = PbsSnapshotAction.Delete, Confirm = "vm/100"
        }, ApiFactory.Json);
        if (prunes.Job is { } job)
            await WaitAsync(job.Id);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "une purge tourne sur le datastore");
    }

    [Test]
    public async Task RunSnapshot_WhenAReadOfTheBackupIsOpen_ShouldRefuseInFrenchAndDeleteAnotherOne()
    {
        // Fake PBS where the latest backup of vm/105 has an open read ("Browse files").
        _Client.Dispose();
        _Factory = await _Hosts.GetAsync();
        await _Factory.InitializeFakePveAsync(pve => pve with { PbsServer = "fake-pbs.test" },
            pbs => pbs with { PbsNamespaces = ["pve-test", "pve-lyon"], PbsOpenReader = "vm/105" });
        _Client = _Factory.CreateClient();
        await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var server = await PostAsync<DatacenterDto>("/api/pbs", ApiFactory.FakePbsServer("PBS ménage") with { TokenId = ApiFactory.FakePbsToken });
        await _Client.ArmPbsAsync(server.Id);
        var list = $"/api/pbs/{server.Id}/datastores/backups/snapshots?ns=pve-test&type=vm&backupId=105";
        var snapshots = await GetAsync<IReadOnlyList<PbsSnapshotDto>>(list);
        var (read, other) = (snapshots.MaxBy(s => s.Time)!, snapshots.Where(s => !s.Protected).MinBy(s => s.Time)!);
        PbsSnapshotRequest Delete(PbsSnapshotDto s) => new()
        {
            Namespace = "pve-test", BackupType = "vm", BackupId = "105", Time = s.Time, Action = PbsSnapshotAction.Delete, Confirm = "vm/105"
        };

        var refused = await _Client.PostAsJsonAsync($"/api/pbs/{server.Id}/datastores/backups/snapshots/run", Delete(read), ApiFactory.Json);
        var refusal = await refused.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        await PostAsync<OperationResult>($"/api/pbs/{server.Id}/datastores/backups/snapshots/run", Delete(other));
        var after = await GetAsync<IReadOnlyList<PbsSnapshotDto>>(list);

        Assert.Multiple(() =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "lecture ouverte : refus avant PBS");
            Assert.That(refusal!.Error?.Message, Does.Contain("Une lecture de la sauvegarde").And.Contain("réessayer dans").And.Not.Contain("Bad Request"));
            Assert.That(after.Select(s => s.Time), Does.Contain(read.Time).And.Not.Contain(other.Time), "seule l'autre est supprimée");
        });
    }

    [Test]
    public async Task RunSnapshot_ShouldProtectNoteThenRefuseAProtectedDeleteAndDeleteOnceUnprotected()
    {
        var url = $"/api/pbs/{_Pbs.Id}/datastores/backups/snapshots/run";
        var snapshots = await GetAsync<IReadOnlyList<PbsSnapshotDto>>(
            $"/api/pbs/{_Pbs.Id}/datastores/backups/snapshots?ns=pve-test&type=vm&backupId=100");
        var target = snapshots.First(s => !s.Protected);
        PbsSnapshotRequest Request(PbsSnapshotAction action) =>
            new() { Namespace = "pve-test", BackupType = "vm", BackupId = "100", Time = target.Time, Action = action };

        await PostAsync<OperationResult>(url, Request(PbsSnapshotAction.Protect));
        await PostAsync<OperationResult>(url, Request(PbsSnapshotAction.Notes) with { Notes = "avant migration" });
        var protectedDelete = await _Client.PostAsJsonAsync(url, Request(PbsSnapshotAction.Delete) with { Confirm = "vm/100" }, ApiFactory.Json);
        var noted = (await GetAsync<IReadOnlyList<PbsSnapshotDto>>(
            $"/api/pbs/{_Pbs.Id}/datastores/backups/snapshots?ns=pve-test&type=vm&backupId=100")).Single(s => s.Time == target.Time);
        await PostAsync<OperationResult>(url, Request(PbsSnapshotAction.Unprotect));
        await PostAsync<OperationResult>(url, Request(PbsSnapshotAction.Delete) with { Confirm = "vm/100" });
        var after = await GetAsync<IReadOnlyList<PbsSnapshotDto>>(
            $"/api/pbs/{_Pbs.Id}/datastores/backups/snapshots?ns=pve-test&type=vm&backupId=100");

        Assert.Multiple(() =>
        {
            Assert.That(noted.Protected, Is.True);
            Assert.That(noted.Comment, Is.EqualTo("avant migration"));
            Assert.That(protectedDelete.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "protégée : refus");
            Assert.That(after.Any(s => s.Time == target.Time), Is.False, "supprimée une fois déprotégée");
            Assert.That(after, Has.Count.EqualTo(snapshots.Count - 1));
        });
    }

    [Test]
    public async Task DeleteGuests_WhenTheVmRuns_ShouldRefuseUnlessStoppedFirstThenDeleteWithItsBackups()
    {
        var before = await GetAsync<PbsDatastoreContentDto>($"/api/pbs/{_Pbs.Id}/datastores/backups/content?refresh=true");
        var mine = before.Groups.Where(g => g is { BackupType: "vm", Match.Kind: PbsMatchKind.Matched } && g.Match.DatacenterId == _Datacenter.Id).ToList();
        var stopped = mine.First(g => g.Match.Status == "stopped" && g.ProtectedCount == 0);
        var running = mine.First(g => g.Match.Status == "running");
        GuestTarget Target(PbsGroupDto g) => new() { DatacenterId = _Datacenter.Id, VmId = g.Match.VmId!.Value };
        // Created well before their backups (meta ctime): they are theirs, offered for deletion (unknown creation date: none, see next test).
        SetCreatedLongAgo(stopped);
        SetCreatedLongAgo(running);

        var plan = await PostAsync<GuestDeletePlanDto>("/api/guests/delete-plan", new GuestDeleteRequest { Targets = [Target(stopped), Target(running)] });
        var both = await _Client.PostAsJsonAsync("/api/guests/delete",
            new GuestDeleteRequest { Targets = [Target(stopped), Target(running)], Confirm = "supprimer 2 VM" }, ApiFactory.Json);
        var bothBody = await both.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        var wrongName = await _Client.PostAsJsonAsync("/api/guests/delete",
            new GuestDeleteRequest { Targets = [Target(stopped)], Confirm = "pas le nom" }, ApiFactory.Json);
        var job = await PostAsync<JobDto>("/api/guests/delete",
            new GuestDeleteRequest { Targets = [Target(stopped)], Confirm = stopped.Match.Name, Backups = true, SeenBackups = await SeenBackupsAsync(Target(stopped)) });
        var done = await WaitAsync(job.Id);
        var gone = await _Client.GetAsync($"/api/datacenters/{_Datacenter.Id}/guests/{stopped.Match.VmId}");
        var after = await GetAsync<PbsDatastoreContentDto>($"/api/pbs/{_Pbs.Id}/datastores/backups/content?refresh=true");

        // "Stop then delete": the running VM is shut down first, then deleted.
        var stopThenDelete = await PostAsync<JobDto>("/api/guests/delete",
            new GuestDeleteRequest { Targets = [Target(running)], Confirm = running.Match.Name, StopFirst = true });
        var stoppedThenDeleted = await WaitAsync(stopThenDelete.Id);
        var runningGone = await _Client.GetAsync($"/api/datacenters/{_Datacenter.Id}/guests/{running.Match.VmId}");

        Assert.Multiple(() =>
        {
            Assert.That(plan.Guests.Single(g => g.VmId == stopped.Match.VmId).Backups.Select(b => b.Group), Has.Some.EqualTo($"vm/{stopped.BackupId}"));
            Assert.That(plan.Guests.Single(g => g.VmId == running.Match.VmId).Running, Is.True);
            Assert.That(plan.Guests.Single(g => g.VmId == running.Match.VmId).Refusal, Is.Null, "en marche : arrêter puis supprimer, plus un refus");
            Assert.That(both.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "une VM en marche : rien n'est lancé");
            Assert.That(bothBody?.Error?.Message, Does.Contain("en marche"));
            Assert.That(wrongName.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "nom mal ressaisi");
            Assert.That(done.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", done.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}")));
            Assert.That(gone.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "VM supprimée");
            Assert.That(after.Groups.Any(g => g.Namespace == stopped.Namespace && g.BackupId == stopped.BackupId && g.BackupType == "vm"), Is.False,
                "sauvegardes supprimées avec elle");
            Assert.That(stoppedThenDeleted.State, Is.EqualTo(JobState.Ok),
                string.Join(" ; ", stoppedThenDeleted.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}")));
            Assert.That(stoppedThenDeleted.Steps[0].Label, Does.StartWith("Éteindre"));
            Assert.That(runningGone.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "VM en marche arrêtée puis supprimée");
        });
    }

    /// <summary>One backup of the VM refuses to go (being read): the others go, it alone is named, and "Retry" does not stumble over those already gone.</summary>
    [Test]
    public async Task DeleteGuests_WhenOneBackupIsRefused_ShouldDeleteTheOthersAndNameTheOneLeftThenRetryOnlyIt()
    {
        var content = await GetAsync<PbsDatastoreContentDto>($"/api/pbs/{_Pbs.Id}/datastores/backups/content?refresh=true");
        var id = content.Groups.First(g => g is { Namespace: "pve-test", BackupType: "vm", Match.Kind: PbsMatchKind.Matched, ProtectedCount: 0, Count: > 2 }
                                           && g.Match.DatacenterId == _Datacenter.Id && g.Match.Status == "stopped").BackupId;
        _Client.Dispose();
        _Factory = await _Hosts.GetAsync();
        await _Factory.InitializeFakePveAsync(pve => pve with { PbsServer = "fake-pbs.test" },
            pbs => pbs with { PbsNamespaces = ["pve-test", "pve-lyon"], PbsOpenReader = $"vm/{id}" });
        _Client = _Factory.CreateClient();
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        _Pbs = await PostAsync<DatacenterDto>("/api/pbs", ApiFactory.FakePbsServer("PBS ménage") with { TokenId = ApiFactory.FakePbsToken });
        var group = (await GetAsync<PbsDatastoreContentDto>($"/api/pbs/{_Pbs.Id}/datastores/backups/content?refresh=true")).Groups
            .First(g => g is { Namespace: "pve-test", BackupType: "vm" } && g.BackupId == id);
        SetCreatedLongAgo(group);
        var target = new GuestTarget { DatacenterId = _Datacenter.Id, VmId = group.Match.VmId!.Value };
        var list = $"/api/pbs/{_Pbs.Id}/datastores/backups/snapshots?ns=pve-test&type=vm&backupId={id}";
        var before = await GetAsync<IReadOnlyList<PbsSnapshotDto>>(list);
        var read = before.Max(s => s.Time);

        var job = await PostAsync<JobDto>("/api/guests/delete",
            new GuestDeleteRequest { Targets = [target], Confirm = group.Match.Name, Backups = true, SeenBackups = await SeenBackupsAsync(target) });
        var first = (await WaitAsync(job.Id)).Steps.Single(s => s.State == JobState.Error);
        var left = await GetAsync<IReadOnlyList<PbsSnapshotDto>>(list);
        // Launched again with the same backups, as the retried operation does.
        var again = await Assert.CatchAsync(() => _Factory.Services.GetRequiredService<IPbsService>()
            .DeleteSnapshotsAsync(_Pbs.Id, "backups", "pve-test", "vm", id, [.. before.Select(s => s.Time)], new AppUser("user:am", "am@example.com", [], null, null), CancellationToken.None));
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.PbsSnapshotDelete}&pageSize=100");

        var label = PbsOperationRules.SnapshotLabel("vm", id, read);
        Assert.Multiple(() =>
        {
            Assert.That(before, Has.Count.GreaterThan(2));
            Assert.That(left.Select(s => s.Time), Is.EqualTo(new[] { read }), "les autres sont supprimées, seule la sauvegarde en cours de lecture reste");
            Assert.That(first.Message, Does.Contain(label), "celle qui reste est nommée");
            Assert.That(again!.Message, Does.Contain(label).And.Not.Contain("does not exist"), "celles déjà supprimées ne sont pas rejouées en échec");
            Assert.That(audit.Items.Count(a => a.Success), Is.EqualTo(before.Count - 1), "une ligne par sauvegarde supprimée");
            Assert.That(audit.Items.Where(a => !a.Success).Select(a => a.Details), Is.All.Contain(label), "seul refus au journal : celui de la sauvegarde qui reste");
        });
    }

    /// <summary>Storage unreadable when the window opens: its backups cannot be counted, so they stay, and the window names the storage.</summary>
    [Test]
    public async Task DeletePlan_WhenABackupStorageIsUnreadable_ShouldNameItInTheWarnings()
    {
        var vm = _Factory.FakePveState.Resources().First(r => r["type"] is "qemu" && r["status"] is "stopped" && r["template"] is 0);
        var target = new GuestTarget { DatacenterId = _Datacenter.Id, VmId = (int)vm["vmid"]! };
        _Factory.FakePveState.UnreadablePath = "/storage/local/content";

        var plan = await PostAsync<GuestDeletePlanDto>("/api/guests/delete-plan", new GuestDeleteRequest { Targets = [target] });
        _Factory.FakePveState.UnreadablePath = null;

        Assert.That(plan.Warnings.Where(w => w.Contains("illisible", StringComparison.Ordinal)), Has.Some.Contains("local"), string.Join(" ; ", plan.Warnings));
    }

    /// <summary>
    ///     Datacenter and PBS in production, armed by passkey: the signature of the VM does not cover its backups on the PBS. Each one takes its own number,
    ///     counted in the signature given for the PBS.
    /// </summary>
    [TestCase(0, 0, TestName = "DeleteGuests_WhenThePbsIsSignedForAnotherAction_ShouldKeepItsBackups")]
    [TestCase(1, 1, TestName = "DeleteGuests_WhenThePbsIsSignedForOneBackup_ShouldDeleteOnlyOne")]
    [TestCase(-1, -1, TestName = "DeleteGuests_WhenThePbsIsSignedForAllBackups_ShouldDeleteThemUnderTheirOwnNumbers")]
    public async Task DeleteGuests_WhenArmedByPasskey_ShouldNumberEachBackupOnThePbs(int signed, int expected)
    {
        var datacenter = await ApiFactory.CreateDatacenterAsync(_Client);
        var pbs = await PostAsync<DatacenterDto>("/api/pbs", ApiFactory.FakePbsServer("PBS signé", DatacenterProtection.Production) with { TokenId = ApiFactory.FakePbsToken });
        // The datacenter and the PBS of the SetUp write to the same place: they leave, otherwise the backups are shared.
        await _Client.DeleteAsync($"/api/datacenters/{_Datacenter.Id}");
        await _Client.DeleteAsync($"/api/pbs/{_Pbs.Id}");
        var group = (await GetAsync<PbsDatastoreContentDto>($"/api/pbs/{pbs.Id}/datastores/backups/content?refresh=true")).Groups
            .First(g => g is { Namespace: "pve-test", BackupType: "vm", Match.Kind: PbsMatchKind.Matched, ProtectedCount: 0, Count: > 2, Match.Status: "stopped" });
        SetCreatedLongAgo(group);
        var target = new GuestTarget { DatacenterId = datacenter.Id, VmId = group.Match.VmId!.Value };
        var seen = await SeenBackupsAsync(target);
        await ProductionPasskeyTestSetup.SetForTesterAsync(_Factory.Services);
        await ProductionPasskeyTestSetup.SignAsync(_Client, datacenter.Id, PasskeyPlan.ForGuestDelete([(GuestType.Qemu, target.VmId)]));
        await ProductionPasskeyTestSetup.SignAsync(_Client, pbs.Id,
            signed == 0 ? PasskeyPlan.ForAudit(AuditActions.PbsGarbageCollect, kind: EndpointKind.Pbs) : PasskeyPlan.ForPbsBackups(signed < 0 ? seen.Count : signed));

        var job = await PostAsync<JobDto>("/api/guests/delete", new GuestDeleteRequest { Targets = [target], Confirm = group.Match.Name, Backups = true, SeenBackups = seen });
        var done = await WaitAsync(job.Id);
        var vm = (await GetAsync<AuditPage>($"/api/audit?datacenterId={datacenter.Id}&action={AuditActions.Destroy}&pageSize=50")).Items;
        var backups = (await GetAsync<AuditPage>($"/api/audit?action={AuditActions.PbsSnapshotDelete}&pageSize=200")).Items;

        var all = seen.Count;
        var deleted = backups.Where(a => a.Success).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(all, Is.GreaterThan(2));
            Assert.That(vm.Any(a => a.Success), Is.True, "la VM, signée, est supprimée");
            Assert.That(done.State == JobState.Ok, Is.EqualTo(expected < 0), string.Join(" ; ", done.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}")));
            Assert.That(deleted, Has.Count.EqualTo(expected < 0 ? all : expected));
            Assert.That(deleted.Select(a => a.OperationNumber?[..4]), Is.All.EqualTo("3137"));
            Assert.That(deleted.Select(a => a.OperationNumber), Is.Unique);
        });
    }

    // Known creation date ("meta: ctime", Proxmox format) five years before any backup of the fake PBS.
    private void SetCreatedLongAgo(PbsGroupDto group)
    {
        var vm = _Factory.FakePveState.Resources().First(r => r["type"] is "qemu" && (int)r["vmid"]! == group.Match.VmId!.Value);
        _Factory.FakePveState.Guest((string)vm["node"]!, "qemu", group.Match.VmId!.Value).Config["meta"] =
            $"creation-qemu=9.0.2,ctime={DateTimeOffset.UtcNow.AddYears(-5).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture)}";
    }

    [Test]
    public async Task DeleteGuests_WhenTheCreationDateIsUnknown_ShouldNotOfferItsBackupsAndKeepThePbsGroup()
    {
        var before = await GetAsync<PbsDatastoreContentDto>($"/api/pbs/{_Pbs.Id}/datastores/backups/content?refresh=true");
        var stopped = before.Groups.First(g => g is { BackupType: "vm", Match.Kind: PbsMatchKind.Matched } && g.Match.DatacenterId == _Datacenter.Id
                                                                                                            && g.Match.Status == "stopped" && g.ProtectedCount == 0);
        var target = new GuestTarget { DatacenterId = _Datacenter.Id, VmId = stopped.Match.VmId!.Value };
        var vm = _Factory.FakePveState.Resources().First(r => r["type"] is "qemu" && (int)r["vmid"]! == target.VmId);
        _Factory.FakePveState.Guest((string)vm["node"]!, "qemu", target.VmId).WithoutMeta = true;

        // No trace of birth (no meta ctime, log or creation task): data safety first, nothing of the backup is offered.
        var plan = await PostAsync<GuestDeletePlanDto>("/api/guests/delete-plan", new GuestDeleteRequest { Targets = [target] });
        var job = await PostAsync<JobDto>("/api/guests/delete", new GuestDeleteRequest { Targets = [target], Confirm = stopped.Match.Name, Backups = true, SeenBackups = await SeenBackupsAsync(target) });
        var done = await WaitAsync(job.Id);
        var gone = await _Client.GetAsync($"/api/datacenters/{_Datacenter.Id}/guests/{stopped.Match.VmId}");
        var after = await GetAsync<PbsDatastoreContentDto>($"/api/pbs/{_Pbs.Id}/datastores/backups/content?refresh=true");

        Assert.Multiple(() =>
        {
            Assert.That(plan.Guests.Single().Backups.Select(b => b.Group), Has.None.EqualTo($"vm/{stopped.BackupId}"), "date de création inconnue : aucune sauvegarde proposée");
            Assert.That(done.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", done.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}")));
            Assert.That(gone.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "la VM est bien supprimée");
            Assert.That(after.Groups.Any(g => g.Namespace == stopped.Namespace && g.BackupId == stopped.BackupId && g.BackupType == "vm"), Is.True,
                "le groupe PBS reste : l'origine des sauvegardes n'est pas prouvée");
        });
    }

    [Test]
    public async Task DeleteGuests_WhenItsNasBackupsAreDeletedToo_ShouldDeleteThemAndNoLongerShowThemOnTheGonePage()
    {
        var vm = _Factory.FakePveState.Resources()
            .First(r => r["type"] is "qemu" && r["status"] is "stopped" && r["template"] is 0);
        var (node, vmId, name) = ((string)vm["node"]!, (int)vm["vmid"]!, (string)vm["name"]!);
        // Created yesterday (meta ctime): the backup made afterwards is indeed its own, offered for deletion.
        _Factory.FakePveState.Guest(node, "qemu", vmId).Config["meta"] =
            $"creation-qemu=9.0.2,ctime={DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture)}";
        await PostAsync<OperationResult>($"/api/datacenters/{_Datacenter.Id}/guests/{vmId}/backups", new BackupRequest { Storage = "local" });
        using var pve = _Factory.CreateFakePveClient();
        for (var i = 0; i < 100 && !(await pve.GetStringAsync($"api2/json/nodes/{node}/storage/local/content?content=backup&vmid={vmId}")).Contains("volid", StringComparison.Ordinal); i++)
            await Task.Delay(100);
        // The backups report reads everything, the new backup included (read kept for one minute, shared with the page).
        await GetAsync<BackupsReportDto>("/api/reports/backups");
        var target = new GuestTarget { DatacenterId = _Datacenter.Id, VmId = vmId };

        var job = await PostAsync<JobDto>("/api/guests/delete",
            new GuestDeleteRequest { Targets = [target], Confirm = name, Backups = true, SeenBackups = await SeenBackupsAsync(target) });
        var done = await WaitAsync(job.Id);
        var remains = await GetAsync<GuestRemainsDto>($"/api/datacenters/{_Datacenter.Id}/remains/{vmId}");

        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", done.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}")));
            Assert.That(remains.Backups.Select(b => b.Storage), Does.Not.Contain("local"),
                "sauvegarde supprimée avec elle, pas « ce qui reste d'elle » : " + string.Join(" ; ", done.Steps.Select(s => s.Label)));
        });
    }

    [Test]
    public async Task DeleteGuests_WhenABackupIsMadeAfterTheWindowOpened_ShouldRefuseAndKeepTheVmAndAllItsBackups()
    {
        // The window showed one backup; another is made in the meantime (other session, scheduled task), then Delete.
        var vm = _Factory.FakePveState.Resources()
            .First(r => r["type"] is "qemu" && r["status"] is "stopped" && r["template"] is 0);
        var (node, vmId, name) = ((string)vm["node"]!, (int)vm["vmid"]!, (string)vm["name"]!);
        _Factory.FakePveState.Guest(node, "qemu", vmId).Config["meta"] =
            $"creation-qemu=9.0.2,ctime={DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture)}";
        var target = new GuestTarget { DatacenterId = _Datacenter.Id, VmId = vmId };
        await BackupToLocalAsync(node, vmId, 1);
        var seen = await SeenBackupsAsync(target);
        await Task.Delay(1020 - DateTime.UtcNow.Millisecond); // file name accurate to the second: until the next second
        await BackupToLocalAsync(node, vmId, 2);
        var current = await SeenBackupsAsync(target);

        using var response = await _Client.PostAsJsonAsync("/api/guests/delete",
            new GuestDeleteRequest { Targets = [target], Confirm = name, Backups = true, SeenBackups = seen }, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        var still = await _Client.GetAsync($"/api/datacenters/{_Datacenter.Id}/guests/{vmId}");
        using var pve = _Factory.CreateFakePveClient();
        var files = await pve.GetStringAsync($"api2/json/nodes/{node}/storage/local/content?content=backup&vmid={vmId}");

        Assert.Multiple(() =>
        {
            Assert.That(seen.Count(k => k.Contains("|file|", StringComparison.Ordinal)), Is.EqualTo(1), "la fenêtre a vu une sauvegarde");
            Assert.That(current.Count(k => k.Contains("|file|", StringComparison.Ordinal)), Is.EqualTo(2), "la seconde est bien relue");
            Assert.That(body!.Success, Is.False, "refusé : une sauvegarde faite entre-temps");
            Assert.That(body.Error?.Message, Does.Contain("rouvrez la fenêtre"));
            Assert.That(still.StatusCode, Is.EqualTo(HttpStatusCode.OK), "la VM reste");
            Assert.That(files.Split("\"volid\"").Length - 1, Is.EqualTo(2), "les deux sauvegardes restent : " + files);
        });
    }

    /// <summary>The backups the window shows and sends back at launch (plan read at opening).</summary>
    private async Task<IReadOnlyList<string>> SeenBackupsAsync(GuestTarget target) =>
        GuestDeleteRules.BackupKeys((await PostAsync<GuestDeletePlanDto>("/api/guests/delete-plan", new GuestDeleteRequest { Targets = [target] })).Guests);

    /// <summary>A backup of the VM on "local" (fake Proxmox), awaited up to the Nth, then the backup read refreshed.</summary>
    private async Task BackupToLocalAsync(string node, int vmId, int expected)
    {
        await PostAsync<OperationResult>($"/api/datacenters/{_Datacenter.Id}/guests/{vmId}/backups", new BackupRequest { Storage = "local" });
        using var pve = _Factory.CreateFakePveClient();
        for (var i = 0; i < 100 && (await pve.GetStringAsync($"api2/json/nodes/{node}/storage/local/content?content=backup&vmid={vmId}")).Split("\"volid\"").Length - 1 < expected; i++)
            await Task.Delay(100);
        await GetAsync<BackupsReportDto>("/api/reports/backups");
    }

    [Test]
    public async Task DeleteGuests_WhenTheVmIsProtectedInProxmox_ShouldShowItAndRefuseDeleteAndRestoreBeforeProxmox()
    {
        var vm = _Factory.FakePveState.Resources()
            .First(r => r["type"] is "qemu" && r["status"] is "stopped" && r["template"] is 0);
        var (node, vmId, name) = ((string)vm["node"]!, (int)vm["vmid"]!, (string)vm["name"]!);
        _Factory.FakePveState.Guest(node, "qemu", vmId).Config["protection"] = "1";
        var target = new GuestTarget { DatacenterId = _Datacenter.Id, VmId = vmId };

        var detail = await GetAsync<GuestDetailDto>($"/api/datacenters/{_Datacenter.Id}/guests/{vmId}");
        var plan = await PostAsync<GuestDeletePlanDto>("/api/guests/delete-plan", new GuestDeleteRequest { Targets = [target] });
        using var delete = await _Client.PostAsJsonAsync("/api/guests/delete", new GuestDeleteRequest { Targets = [target], Confirm = name }, ApiFactory.Json);
        using var restore = await _Client.PostAsJsonAsync($"/api/datacenters/{_Datacenter.Id}/guests/{vmId}/backups/restore",
            new RestoreRequest { VolId = "local:backup/vzdump-qemu-1.vma.zst", ConfirmName = name }, ApiFactory.Json);
        var restoreBody = await restore.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        using var still = await _Client.GetAsync($"/api/datacenters/{_Datacenter.Id}/guests/{vmId}");

        Assert.Multiple(() =>
        {
            Assert.That(detail.Protected, Is.True, "protection lue");
            Assert.That(plan.Guests.Single().Refusal, Does.Contain("protégée"));
            Assert.That(delete.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "suppression refusée avant Proxmox");
            Assert.That(restore.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(restoreBody?.Error?.Message, Does.Contain("protégée"));
            Assert.That(still.StatusCode, Is.EqualTo(HttpStatusCode.OK), "la VM est toujours là");
        });
    }

    [Test]
    public async Task DeleteGuests_WhenTheVmIsPausedAndStoppedFirst_ShouldForceTheStopThenDelete()
    {
        // 104: running QEMU VM of the fake cluster, paused (Shut down is then refused, only forced stop is allowed).
        const int vmId = 104;
        var paused = await _Client.PostAsJsonAsync($"/api/datacenters/{_Datacenter.Id}/guests/{vmId}/power",
            new PowerRequest { Action = PowerAction.Suspend }, ApiFactory.Json);
        Assert.That(paused.StatusCode, Is.EqualTo(HttpStatusCode.OK), await paused.Content.ReadAsStringAsync());
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while ((await GetAsync<GuestDetailDto>($"/api/datacenters/{_Datacenter.Id}/guests/{vmId}")).QmpStatus != "paused" && DateTime.UtcNow < deadline)
            await Task.Delay(200);
        var detail = await GetAsync<GuestDetailDto>($"/api/datacenters/{_Datacenter.Id}/guests/{vmId}");
        Assert.That(detail.QmpStatus, Is.EqualTo("paused"), "VM en pause avant la suppression");
        _Factory.Services.GetRequiredService<Wilco.Api.Services.IInventoryService>().Invalidate(_Datacenter.Id);
        var plan = await PostAsync<GuestDeletePlanDto>("/api/guests/delete-plan",
            new GuestDeleteRequest { Targets = [new GuestTarget { DatacenterId = _Datacenter.Id, VmId = vmId }] });
        Assert.That((plan.Guests.Single().Running, plan.Guests.Single().Paused), Is.EqualTo((true, true)), "la fenêtre dit « en pause », arrêt d'abord");

        var job = await PostAsync<JobDto>("/api/guests/delete",
            new GuestDeleteRequest { Targets = [new GuestTarget { DatacenterId = _Datacenter.Id, VmId = vmId }], Confirm = detail.Summary.Name, StopFirst = true });
        var done = await WaitAsync(job.Id);
        var gone = await _Client.GetAsync($"/api/datacenters/{_Datacenter.Id}/guests/{vmId}");

        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", done.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}")));
            Assert.That(done.Steps[0].Message, Does.Contain("arrêt forcé"), "the step says how the VM was stopped");
            Assert.That(gone.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "VM en pause arrêtée (forcé) puis supprimée");
        });
    }

    [Test]
    public async Task DeleteGuests_WhenTheStopIsForcedRightAway_ShouldSendStopAndNeverShutdown()
    {
        // "Force stop right away": an immediate stop (audited as such), not the clean shutdown that waits for the OS; unchecked, the clean shutdown goes.
        var guests = (await GetAsync<DashboardDto>($"/api/dashboard?datacenterId={_Datacenter.Id}")).Guests
            .Where(g => g is { IsRunning: true, IsTemplate: false, HaState: null, Type: GuestType.Qemu }).OrderBy(g => g.VmId).ToList();
        Assume.That(guests, Has.Count.GreaterThanOrEqualTo(2), "deux VM en marche hors HA dans le faux cluster");
        var (forced, clean) = (guests[0], guests[1]);

        var forcedJob = await PostAsync<JobDto>("/api/guests/delete", new GuestDeleteRequest
        {
            Targets = [new GuestTarget { DatacenterId = _Datacenter.Id, VmId = forced.VmId }], Confirm = forced.Name, StopFirst = true, ForceStop = true
        });
        var forcedDone = await WaitAsync(forcedJob.Id);
        var cleanJob = await PostAsync<JobDto>("/api/guests/delete", new GuestDeleteRequest
        {
            Targets = [new GuestTarget { DatacenterId = _Datacenter.Id, VmId = clean.VmId }], Confirm = clean.Name, StopFirst = true
        });
        var cleanDone = await WaitAsync(cleanJob.Id);
        var stops = (await GetAsync<AuditPage>($"/api/audit?datacenterId={_Datacenter.Id}&action={AuditActions.FromPower(PowerAction.Stop)}&pageSize=50")).Items;
        var shutdowns = (await GetAsync<AuditPage>($"/api/audit?datacenterId={_Datacenter.Id}&action={AuditActions.FromPower(PowerAction.Shutdown)}&pageSize=50")).Items;

        Assert.Multiple(() =>
        {
            Assert.That(forcedDone.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", forcedDone.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}")));
            Assert.That(forcedDone.Steps[0].Label, Does.StartWith("Forcer l'arrêt"));
            Assert.That(stops.Select(a => a.EntityName), Does.Contain(forced.Name), "stop envoyé");
            Assert.That(shutdowns.Select(a => a.EntityName), Does.Not.Contain(forced.Name), "jamais d'arrêt propre sur la VM forcée");
            Assert.That(cleanDone.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", cleanDone.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}")));
            Assert.That(cleanDone.Steps[0].Message ?? "", Does.Not.Contain("forcé"));
            Assert.That(shutdowns.Select(a => a.EntityName), Does.Contain(clean.Name), "case décochée : l'arrêt propre part");
        });
    }

    [Test]
    public async Task DeleteGuests_WhenTheFirstForcedStopFails_ShouldRetryAndDelete()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        foreach (var key in new[] { OperationsSettings.DeleteStopRetryPauseSeconds.Key })
            Assert.That((await client.PutAsJsonAsync($"/api/settings/{key}", new SettingUpdateRequest { Value = "0" })).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var guest = (await client.GetFromJsonAsync<ApiResponse<DashboardDto>>($"/api/dashboard?datacenterId={dc.Id}", ApiFactory.Json))!.Data!.Guests
            .First(g => g is { IsRunning: true, IsTemplate: false, HaState: null, Type: GuestType.Qemu });
        factory.FakePveState.FailPower(guest.VmId, shutdowns: 0, stops: 1);

        var response = await client.PostAsJsonAsync("/api/guests/delete", new GuestDeleteRequest
        {
            Targets = [new GuestTarget { DatacenterId = dc.Id, VmId = guest.VmId }], Confirm = guest.Name, StopFirst = true, ForceStop = true
        }, ApiFactory.Json);
        var job = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!.Data!;
        var started = System.Diagnostics.Stopwatch.StartNew();
        JobDto? done = null;
        while (done is not { IsFinished: true } && started.Elapsed < TimeSpan.FromSeconds(60))
        {
            done = (await client.GetFromJsonAsync<ApiResponse<JobDto>>($"/api/jobs/{job.Id}", ApiFactory.Json))!.Data;
            await Task.Delay(200);
        }

        Assert.Multiple(async () =>
        {
            Assert.That(done?.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", done?.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}") ?? []));
            Assert.That((await client.GetAsync($"/api/datacenters/{dc.Id}/guests/{guest.VmId}")).StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "VM supprimée au 2e essai");
        });
    }

    [Test]
    public async Task DeleteGuests_WhenTheCleanShutdownTakesLongerThanTheSetting_ShouldForceTheStopAndDelete()
    {
        // A VM not answering ACPI (2 min clean shutdown): "Deletion: wait for the clean shutdown" (5 s here), then forced stop.
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync(o => o with { ShutdownTakes = TimeSpan.FromMinutes(2) });
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var saved = await client.PutAsJsonAsync($"/api/settings/{OperationsSettings.DeleteGracefulWaitSeconds.Key}", new SettingUpdateRequest { Value = "5" });
        Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var guest = (await client.GetFromJsonAsync<ApiResponse<DashboardDto>>($"/api/dashboard?datacenterId={dc.Id}", ApiFactory.Json))!.Data!.Guests
            .First(g => g is { IsRunning: true, IsTemplate: false, HaState: null, Type: GuestType.Qemu });

        var started = System.Diagnostics.Stopwatch.StartNew();
        var response = await client.PostAsJsonAsync("/api/guests/delete", new GuestDeleteRequest
        {
            Targets = [new GuestTarget { DatacenterId = dc.Id, VmId = guest.VmId }], Confirm = guest.Name, StopFirst = true
        }, ApiFactory.Json);
        var job = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!.Data!;
        JobDto? done = null;
        while (done is not { IsFinished: true } && started.Elapsed < TimeSpan.FromSeconds(90))
        {
            done = (await client.GetFromJsonAsync<ApiResponse<JobDto>>($"/api/jobs/{job.Id}", ApiFactory.Json))!.Data;
            await Task.Delay(200);
        }

        var audit = async (PowerAction action) => (await client.GetFromJsonAsync<ApiResponse<AuditPage>>(
            $"/api/audit?datacenterId={dc.Id}&action={AuditActions.FromPower(action)}&pageSize=50", ApiFactory.Json))!.Data!.Items.Select(a => a.EntityName).ToList();

        Assert.Multiple(async () =>
        {
            Assert.That(done?.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", done?.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}") ?? []));
            Assert.That(started.Elapsed, Is.LessThan(TimeSpan.FromSeconds(60)), "l'arrêt propre n'est pas attendu 2 minutes");
            Assert.That(await audit(PowerAction.Shutdown), Does.Contain(guest.Name), "l'arrêt propre d'abord");
            Assert.That(await audit(PowerAction.Stop), Does.Contain(guest.Name), "puis l'arrêt forcé");
            Assert.That((await client.GetAsync($"/api/datacenters/{dc.Id}/guests/{guest.VmId}")).StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "VM supprimée");
        });
    }

    [Test]
    public async Task DeleteGuests_WhenTheVmIsUnderHaAndStoppedFirst_ShouldWaitForTheHaStopThenDelete()
    {
        // Like Proxmox: stopping a VM under HA (101) is only a request (short "hastop" task), picked up 2 s later by the local agent.
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync(o => o with { HaStopAfter = TimeSpan.FromSeconds(1), HaPickupDelay = TimeSpan.FromSeconds(2) });
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var poll = await client.PutAsJsonAsync($"/api/settings/{MaintenanceSettings.PollSeconds.Key}", new SettingUpdateRequest { Value = "1" });
        Assert.That(poll.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        const int vmId = 101;
        var detail = (await client.GetFromJsonAsync<ApiResponse<GuestDetailDto>>($"/api/datacenters/{dc.Id}/guests/{vmId}", ApiFactory.Json))!.Data!;
        Assert.That(detail.HaManaged, Is.True, "VM sous HA");

        var response = await client.PostAsJsonAsync("/api/guests/delete",
            new GuestDeleteRequest { Targets = [new GuestTarget { DatacenterId = dc.Id, VmId = vmId }], Confirm = detail.Summary.Name, StopFirst = true }, ApiFactory.Json);
        var job = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
        Assert.That(job.Success, Is.True, job.Error?.Message);
        var deadline = DateTime.UtcNow.AddSeconds(120);
        var done = job.Data!;
        while (!done.IsFinished && DateTime.UtcNow < deadline)
        {
            await Task.Delay(250);
            done = (await client.GetFromJsonAsync<ApiResponse<JobDto>>($"/api/jobs/{done.Id}", ApiFactory.Json))!.Data!;
        }

        var gone = await client.GetAsync($"/api/datacenters/{dc.Id}/guests/{vmId}");
        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", done.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}")));
            Assert.That(gone.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "VM sous HA arrêtée puis supprimée");
        });
    }

    // ------------------------------------------------------------------

    [Test]
    public async Task DeletePlan_WhenABackupJobTakesTheVm_ShouldSayItLeavesIt()
    {
        var jobs = await GetAsync<BackupJobsDto>($"/api/datacenters/{_Datacenter.Id}/cluster-config/backup-jobs");
        var guests = (await GetAsync<DashboardDto>($"/api/dashboard?datacenterId={_Datacenter.Id}")).Guests.Where(g => !g.IsTemplate).ToList();
        var taken = guests.First(g => jobs.Jobs.Any(j => BackupCoverageRules.Covers(j with { Enabled = true }, g)));

        var plan = await PostAsync<GuestDeletePlanDto>("/api/guests/delete-plan",
            new GuestDeleteRequest { Targets = [new GuestTarget { DatacenterId = _Datacenter.Id, VmId = taken.VmId }] });

        Assert.That(plan.Warnings, Has.Some.EqualTo(GuestDeleteRules.JobsWarning(taken, jobs.Jobs)).And.Some.StartsWith(taken.Name + " est dans "));
    }

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);

    private Task<T> PostAsync<T>(string url, object request) => _Client.PostDataAsync<T>(url, request);

    private Task<JobDto> WaitAsync(string id) => _Client.WaitJobAsync(id, 120);
}
