using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     PBS part end to end against the fake PBS 4 and the fake Proxmox: diagnosis of the token rights (token without ACL: empty lists
///     and explained 403s, never zeros), content of a datastore matched with the VMs (namespaces, VMID collisions, orphans),
///     inconsistent owner confirmed by the vzdump log, PBS backups of a VM, Health page, default backup of a datacenter.
/// </summary>
[TestFixture]
public sealed class PbsIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUpAsync()
    {
        _Factory = new ApiFactory();
        // The "pbs" storage of the fake cluster writes to the "pve-test" namespace of the fake PBS (same address as the declared PBS server).
        await _Factory.InitializeFakePveAsync(pve => pve with { PbsServer = "fake-pbs.test" }, pbs => pbs with { PbsNamespaces = ["pve-test", "pve-lyon"] });
        _Client = _Factory.CreateClient();
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDownAsync()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    // ------------------------------------------------------------------ rights diagnosis

    [Test]
    public async Task TestConnection_WhenTokenHasNoRights_ShouldWarnWithCommandsForThisToken()
    {
        var response = await _Client.PostAsJsonAsync("/api/pbs/test",
            new ConnectionTestRequest { Settings = ApiFactory.FakePbsServer() with { TokenId = FakePbsState.RestrictedTokenId } });
        var result = (await response.Content.ReadFromJsonAsync<ApiResponse<ConnectionTestResult>>(ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, "le jeton est accepté : seule la lecture est vide");
            Assert.That(result.Version, Is.EqualTo("4.2.1"));
            Assert.That(result.DatastoreCount, Is.Zero);
            Assert.That(result.Warnings, Has.Some.Contains("Aucun datastore pour").And.Some.Contains(FakePbsState.RestrictedTokenId));
            Assert.That(result.PbsAccess!.MissingRequired, Is.True);
            Assert.That(result.PbsAccess.FixCommands, Has.Some.EqualTo($"proxmox-backup-manager acl update / Audit --auth-id '{FakePbsState.RestrictedTokenId}'"));
            Assert.That(result.PbsAccess.FixCommands, Has.Some.EqualTo("proxmox-backup-manager acl update / Audit --auth-id 'nopriv@pbs'"),
                "l'utilisateur du jeton aussi : droits effectifs = intersection");
            Assert.That(result.PbsAccess.CheckCommand, Is.EqualTo($"proxmox-backup-manager user permissions '{FakePbsState.RestrictedTokenId}' --path /"));
        });

        var audit = await GetAsync<AuditPage>("/api/audit?action=TestConnection");
        Assert.That(audit.Items.Select(i => i.Details), Has.Some.Contains("PBS 4.2.1, datastores visibles : 0"), "plus « Proxmox 4.2, 0 nœud(s) »");
    }

    [Test]
    public async Task TestConnection_WhenTokenHasRights_ShouldCountVisibleDatastoresWithoutWarning()
    {
        var response = await _Client.PostAsJsonAsync("/api/pbs/test", new ConnectionTestRequest { Settings = ApiFactory.FakePbsServer() });
        var result = (await response.Content.ReadFromJsonAsync<ApiResponse<ConnectionTestResult>>(ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.ErrorMessage);
            Assert.That(result.DatastoreCount, Is.EqualTo(2));
            Assert.That(result.Warnings, Is.Empty);
            Assert.That(result.PbsAccess!.Checks, Is.Not.Empty.And.All.Matches<PbsPrivilegeCheckDto>(c => c!.Granted));
        });
    }

    [Test]
    public async Task Overview_WhenTokenHasNoRights_ShouldSayWhatIsMissingInsteadOfZeros()
    {
        var server = await CreatePbsAsync("PBS sans droits", FakePbsState.RestrictedTokenId);

        var overview = await GetAsync<PbsOverviewDto>($"/api/pbs/{server.Id}/overview");

        Assert.Multiple(() =>
        {
            Assert.That(overview.Reachable, Is.True, overview.Error?.Message);
            Assert.That(overview.StatusReadable, Is.False, "nodes/localhost/status : 403");
            Assert.That(overview.JobsReadable, Is.False);
            Assert.That(overview.TasksReadable, Is.False);
            Assert.That(overview.Datastores, Is.Empty);
            Assert.That(overview.Access!.MissingRequired, Is.True);
            Assert.That(overview.Access.Checks.Where(c => !c.Granted).Select(c => c.Path),
                Is.SupersetOf(new[] { "/datastore/backups", "/system/status", "/system/tasks" }),
                "le datastore écrit par le stockage PVE est contrôlé même s'il est invisible");
            Assert.That(overview.Writers.Select(w => w.Storage), Is.EqualTo(new[] { "pbs" }));
        });

        var tasks = await GetAsync<IReadOnlyList<TaskDto>>($"/api/pbs/{server.Id}/tasks");
        Assert.That(tasks, Is.Empty, "sans Sys.Audit, seules les tâches du jeton");
    }

    [Test]
    public async Task Overview_WhenSysAuditDenied_ShouldMarkStatusUnreadableAndGiveCommands()
    {
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync(pbs: o => o with { DeniedPrivileges = ["Sys.Audit"] });
        using var client = factory.CreateClient();
        var created = await client.PostAsJsonAsync("/api/pbs", ApiFactory.FakePbsServer());
        var server = (await created.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!.Data!;

        var overview = (await client.GetFromJsonAsync<ApiResponse<PbsOverviewDto>>($"/api/pbs/{server.Id}/overview", ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(overview.Datastores.Select(d => d.Name), Is.EquivalentTo(new[] { "backups", "archive" }));
            Assert.That(overview.StatusReadable, Is.False);
            Assert.That(overview.TasksReadable, Is.False);
            Assert.That(overview.JobsReadable, Is.True);
            Assert.That(overview.Access!.Checks.Where(c => !c.Granted).Select(c => c.Privilege), Is.All.EqualTo("Sys.Audit"));
            Assert.That(overview.Access.FixCommands, Has.Some.Contains("acl update / Audit"));
        });
    }

    [Test]
    public async Task Prune_WhenTokenCannotSeeThePruneJobs_ShouldSaySoInsteadOfAskingToCreateOne()
    {
        // Without Datastore.Audit, PBS does not list the jobs: "no scheduled prune, create one" would create a duplicate in PBS.
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync(pbs: o => o with { DeniedPrivileges = ["Datastore.Audit"] });
        using var client = factory.CreateClient();
        var created = await client.PostAsJsonAsync("/api/pbs", ApiFactory.FakePbsServer());
        var server = (await created.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!.Data!;

        var response = await client.PostAsync($"/api/pbs/{server.Id}/datastores/backups/prune", null);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json))!;

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body.Error!.Message, Does.Contain("Datastore.Audit").And.Not.Contain("créez-en"));
        });
    }

    [Test]
    public async Task Prune_WhenSeveralPruneJobsOnTheDatastore_ShouldRunThemOneAfterTheOther()
    {
        // Root and two namespaces: run together, the prunes would cross on the same groups ("ENOENT").
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync(pbs: o => o with { PbsNamespaces = ["pve-test", "pve-lyon"] });
        using var client = factory.CreateClient();
        var created = await client.PostAsJsonAsync("/api/pbs", ApiFactory.FakePbsServer());
        var server = (await created.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!.Data!;
        await client.ArmPbsAsync(server.Id);

        var response = await client.PostAsync($"/api/pbs/{server.Id}/datastores/backups/prune", null);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json))!;
        var tasks = (await client.GetFromJsonAsync<ApiResponse<IReadOnlyList<TaskDto>>>($"/api/pbs/{server.Id}/tasks", ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), body.Error?.Message);
            Assert.That(body.Data!.Job, Is.Not.Null, "un job, une étape par purge, puis le GC");
            Assert.That(body.Data.Job!.Steps, Has.Count.EqualTo(4), "trois purges puis le GC");
            Assert.That(tasks.Count(t => t is { Type: "prunejob", State: TaskState.Running }), Is.LessThanOrEqualTo(1));
        });
    }

    [Test]
    public async Task Prune_WhenTheRunningPruneIsOlderThanTheLastTasksRead_ShouldStillSeeIt()
    {
        // Night of backups: the running prune is no longer among the last N tasks; a second prune does not start for all that.
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync(pbs: o => o with { TaskDuration = TimeSpan.FromSeconds(90) });
        using var client = factory.CreateClient();
        var created = await client.PostAsJsonAsync("/api/pbs", ApiFactory.FakePbsServer());
        var server = (await created.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!.Data!;
        await client.ArmPbsAsync(server.Id);
        (await client.PutAsJsonAsync($"/api/settings/{PbsSettings.TaskCount.Key}", new SettingUpdateRequest { Value = "10" })).EnsureSuccessStatusCode();
        var prune = $"/api/pbs/{server.Id}/datastores/backups/prune";
        var first = (await (await client.PostAsync(prune, null)).Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json))!.Data!;
        for (var i = 0; i < 50 && !(await GetTasksAsync(client, server.Id)).Any(t => t is { Type: "prunejob", State: TaskState.Running }); i++)
            await Task.Delay(100);

        for (var i = 0; i < 12; i++)
            (await client.PostAsJsonAsync($"/api/pbs/{server.Id}/datastores/backups/verify", new PbsDatastoreActionRequest { IgnoreVerified = true })).EnsureSuccessStatusCode();
        var second = await client.PostAsync(prune, null);

        var job = (await client.GetFromJsonAsync<ApiResponse<JobDto>>($"/api/jobs/{first.Job!.Id}", ApiFactory.Json))!.Data!;
        var tasks = await GetTasksAsync(client, server.Id);
        var audit = (await client.GetFromJsonAsync<ApiResponse<AuditPage>>($"/api/audit?action={AuditActions.PbsPrune}&pageSize=50", ApiFactory.Json))!.Data!;
        Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.Conflict),
            string.Join(" ; ", job.Steps.Select(s => $"{s.Label} {s.State} {s.Message}")) + " | " + string.Join(" ; ", tasks.Select(t => $"{t.Type} {t.State} {t.TargetId}")));
        Assert.That(audit.Items.Where(a => !a.Success).Select(a => a.DatacenterId), Is.EqualTo(new[] { server.Id }), "le refus est audité sur le serveur PBS");
    }

    private static async Task<IReadOnlyList<TaskDto>> GetTasksAsync(HttpClient client, string serverId) =>
        (await client.GetFromJsonAsync<ApiResponse<IReadOnlyList<TaskDto>>>($"/api/pbs/{serverId}/tasks", ApiFactory.Json))!.Data!;

    [Test]
    public async Task Access_WhenRemoteAuditMissing_ShouldProposeTheRemoteAuditRoleOnRemote()
    {
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync(pbs: o => o with { DeniedPrivileges = ["Remote.Audit"] });
        using var client = factory.CreateClient();
        var created = await client.PostAsJsonAsync("/api/pbs", ApiFactory.FakePbsServer());
        var server = (await created.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!.Data!;

        var access = (await client.GetFromJsonAsync<ApiResponse<PbsAccessDto>>($"/api/pbs/{server.Id}/access?refresh=true", ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(access.MissingRequired, Is.False, "les synchronisations sont facultatives");
            Assert.That(access.Checks.Where(c => !c.Granted).Select(c => (c.Path, c.Privilege)), Is.EqualTo(new[] { ("/remote", "Remote.Audit") }));
            // The PBS Audit role does not give Remote.Audit: that is the RemoteAudit role, for the user and the token.
            Assert.That(access.FixCommands, Has.Some.EqualTo("proxmox-backup-manager acl update /remote RemoteAudit --auth-id 'wilco@pbs'"));
            Assert.That(access.FixCommands, Has.Some.EqualTo($"proxmox-backup-manager acl update /remote RemoteAudit --auth-id '{ApiFactory.FakePbsToken}'"));
            Assert.That(access.FixCommands, Has.None.Contains(" / Audit"));
        });
    }

    [Test]
    public async Task Access_ShouldListEveryCheckForTheMainToken()
    {
        var server = await CreatePbsAsync("PBS droits");

        var access = await GetAsync<PbsAccessDto>($"/api/pbs/{server.Id}/access?refresh=true");

        Assert.Multiple(() =>
        {
            Assert.That(access.PermissionsRead, Is.True, access.PermissionsError);
            Assert.That(access.TokenId, Is.EqualTo(ApiFactory.FakePbsToken));
            Assert.That(access.Checks.Select(c => c.Path), Is.SupersetOf(new[] { "/datastore/archive", "/datastore/backups", "/system/status", "/remote" }));
            Assert.That(access.MissingRequired || access.MissingOptional, Is.False);
            Assert.That(access.FixCommands, Is.Empty);
            Assert.That(access.Checks.Where(c => c.Privilege == "Sys.Modify").Select(c => (c.Path, c.Optional)), Is.EqualTo(new[] { ("/system/tasks", true) }));
        });
    }

    [Test]
    public async Task Tasks_WhenPbsListsThem_ShouldGiveWorkerIdsInClearLikeTheRealPbs()
    {
        var server = await CreatePbsAsync("PBS identifiants des tâches");

        var tasks = await GetAsync<IReadOnlyList<TaskDto>>($"/api/pbs/{server.Id}/tasks");
        var backup = tasks.First(t => t.Type == "backup");

        Assert.Multiple(() =>
        {
            Assert.That(tasks.Select(t => t.TargetId ?? ""), Has.None.Contains("\\x"), "la liste du vrai PBS rend l'identifiant en clair");
            Assert.That(backup.TargetId, Does.Match("^backups:([^:]+/)?(vm|ct|host)/[^/]+$"), "« backups:vm/100 »");
            Assert.That(backup.Upid, Does.Contain(":backup:backups\\x3a"), "l'UPID, lui, l'échappe");
        });
    }

    [Test]
    public async Task StopTask_WhenPbsTaskLaunchedElsewhereAndAdminOnSystemTasks_ShouldStopIt()
    {
        var server = await CreatePbsAsync("PBS arrêt");
        var backup = (await GetAsync<IReadOnlyList<TaskDto>>($"/api/pbs/{server.Id}/tasks"))
            .First(t => t is { Type: "backup", State: TaskState.Running });
        var access = await GetAsync<PbsAccessDto>($"/api/pbs/{server.Id}/access?refresh=true");

        var response = await _Client.DeleteAsync($"/api/tasks?datacenterId={server.Id}&upid={Uri.EscapeDataString(backup.Upid)}");
        var log = await GetAsync<TaskLogDto>($"/api/tasks/log?datacenterId={server.Id}&upid={Uri.EscapeDataString(backup.Upid)}");

        Assert.Multiple(() =>
        {
            Assert.That(backup.ProxmoxUser, Is.EqualTo(FakePbsState.BackupUser), "sauvegarde vzdump : pas une tâche du jeton");
            Assert.That(PbsPrivileges.MissingTaskStop(access, backup.ProxmoxUser), Is.Null, "le jeton a Sys.Modify sur /system/tasks");
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(log.ExitStatus, Is.EqualTo("task aborted"));
        });
    }

    [Test]
    public async Task GarbageCollect_WhenOneIsAlreadyRunning_ShouldFollowItInsteadOfFailing()
    {
        // Long enough to still run when the second is asked for.
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync(pbs: o => o with { TaskDuration = TimeSpan.FromSeconds(90) });
        using var client = factory.CreateClient();
        var created = await client.PostAsJsonAsync("/api/pbs", ApiFactory.FakePbsServer());
        var server = (await created.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!.Data!;
        await client.ArmPbsAsync(server.Id);
        var url = $"/api/pbs/{server.Id}/datastores/backups/gc";

        var first = await client.PostAsync(url, null);
        var second = await client.PostAsync(url, null);
        var firstUpid = (await first.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json))!.Data!.Upid;
        var secondUpid = (await second.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json))!.Data!.Upid;

        Assert.Multiple(() =>
        {
            Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.OK), "« already running » de PBS : pas une erreur");
            Assert.That(firstUpid, Is.Not.Null);
            Assert.That(secondUpid, Is.EqualTo(firstUpid), "le nettoyage en cours est suivi, pas un second");
        });
    }

    [Test]
    public async Task StopTask_WhenTheTaskIsAlreadyFinished_ShouldSaySoInsteadOfDone()
    {
        var server = await CreatePbsAsync("PBS déjà finie");
        var gc = await _Client.PostAsync($"/api/pbs/{server.Id}/datastores/backups/gc", null);
        var upid = (await gc.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json))!.Data!.Upid!;
        var url = $"/api/tasks?datacenterId={server.Id}&upid={Uri.EscapeDataString(upid)}";

        var first = await _Client.DeleteAsync(url);
        var second = await _Client.DeleteAsync(url);
        var body = await second.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "Proxmox accepte sans rien faire : pas « fait »");
            Assert.That(body!.Error?.Message, Is.EqualTo(Messages.Error_Task_AlreadyFinished));
        });
    }

    [Test]
    public async Task StopTask_WhenPbsTaskLaunchedElsewhereWithoutSysModify_ShouldSayWhyAndProposeAdminOnSystemTasks()
    {
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync(pbs: o => o with { DeniedPrivileges = ["Sys.Modify"] });
        using var client = factory.CreateClient();
        var created = await client.PostAsJsonAsync("/api/pbs", ApiFactory.FakePbsServer());
        var server = (await created.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!.Data!;
        var tasks = (await client.GetFromJsonAsync<ApiResponse<IReadOnlyList<TaskDto>>>($"/api/pbs/{server.Id}/tasks", ApiFactory.Json))!.Data!;
        var backup = tasks.First(t => t is { Type: "backup", State: TaskState.Running });
        var access = (await client.GetFromJsonAsync<ApiResponse<PbsAccessDto>>($"/api/pbs/{server.Id}/access?refresh=true", ApiFactory.Json))!.Data!;

        var response = await client.DeleteAsync($"/api/tasks?datacenterId={server.Id}&upid={Uri.EscapeDataString(backup.Upid)}");
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        var audit = (await client.GetFromJsonAsync<ApiResponse<AuditPage>>($"/api/audit?action={AuditActions.StopTask}", ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(access.MissingRequired, Is.False, "l'arrêt des tâches des autres est facultatif");
            Assert.That(access.MissingOptional, Is.True);
            Assert.That(PbsPrivileges.MissingTaskStop(access, backup.ProxmoxUser)?.Path, Is.EqualTo("/system/tasks"), "bouton désactivé, raison en infobulle");
            Assert.That(PbsPrivileges.MissingTaskStop(access, ApiFactory.FakePbsToken), Is.Null, "ses propres tâches restent arrêtables");
            Assert.That(access.FixCommands, Has.Some.EqualTo("proxmox-backup-manager acl update /system/tasks Admin --auth-id 'wilco@pbs'"));
            Assert.That(access.FixCommands, Has.Some.EqualTo($"proxmox-backup-manager acl update /system/tasks Admin --auth-id '{ApiFactory.FakePbsToken}'"));
            Assert.That(body!.Success, Is.False, "PBS refuse : 403 permission check failed");
            Assert.That(audit.Items.Where(i => i.EntityId == backup.Upid).Select(i => i.Success), Is.EqualTo(new[] { false }), "refus tracé");
        });
    }

    // ------------------------------------------------------------------ PBS page

    [Test]
    public async Task Overview_ShouldReadDedupMaintenanceNamespacesAndWriters()
    {
        var server = await CreatePbsAsync("PBS vue");

        var overview = await GetAsync<PbsOverviewDto>($"/api/pbs/{server.Id}/overview");
        var backups = overview.Datastores.Single(d => d.Name == "backups");
        var archive = overview.Datastores.Single(d => d.Name == "archive");

        Assert.Multiple(() =>
        {
            Assert.That(overview.StatusReadable && overview.JobsReadable && overview.TasksReadable, Is.True);
            Assert.That(backups.UsageReadable, Is.True);
            Assert.That(backups.DedupFactor, Is.EqualTo(9.6).Within(0.01));
            Assert.That(backups.Namespaces, Is.EqualTo(new[] { "", "pve-lyon", "pve-test" }));
            Assert.That(backups.GroupCount, Is.EqualTo(60 + 2 * 20));
            Assert.That(backups.LastGcStatus, Is.EqualTo("OK"));
            Assert.That(archive.Maintenance, Is.EqualTo("lecture seule : Migration vers la nouvelle baie"));
            Assert.That(archive.LastGcStatus, Does.Contain("no space"));
            Assert.That(overview.Jobs.Where(j => j.Type == "prune").Select(j => j.Namespace), Has.Some.EqualTo("pve-test"));
            Assert.That(overview.Writers.Single(), Has.Property(nameof(PbsWriterDto.Namespace)).EqualTo("pve-test")
                .And.Property(nameof(PbsWriterDto.Username)).EqualTo("bkp@pbs")
                .And.Property(nameof(PbsWriterDto.DatacenterId)).EqualTo(_Datacenter.Id));
        });
    }

    [Test]
    public async Task Content_ShouldMatchGroupsToVmsAndFlagTheOwnerMismatch()
    {
        var server = await CreatePbsAsync("PBS contenu");

        var content = await GetAsync<PbsDatastoreContentDto>($"/api/pbs/{server.Id}/datastores/backups/content?refresh=true");
        PbsGroupDto Group(string ns, string type, string id) => content.Groups.Single(g => g.Namespace == ns && g.BackupType == type && g.BackupId == id);

        var vm100 = Group("pve-test", "vm", "100");
        var vm106 = Group("pve-test", "vm", "106");
        Assert.Multiple(() =>
        {
            Assert.That(content.Namespaces, Is.EqualTo(new[] { "", "pve-lyon", "pve-test" }));
            Assert.That(content.Groups, Has.Count.EqualTo(100));
            Assert.That(vm100.Match.Kind, Is.EqualTo(PbsMatchKind.Matched));
            Assert.That(vm100.Match.DatacenterId, Is.EqualTo(_Datacenter.Id));
            Assert.That(vm100.Match.Name, Is.EqualTo("dev-sql-01"));
            Assert.That(vm100.SnapshotsRead, Is.True);
            Assert.That(vm100.LastSize, Is.GreaterThan(0));
            Assert.That(vm100.OwnerAlert, Is.Null);
            Assert.That(Group("pve-test", "vm", "104").LastVerification, Is.EqualTo("failed"));
            Assert.That(Group("pve-test", "vm", "120").Match.Kind, Is.EqualTo(PbsMatchKind.Orphan), "VM supprimée depuis");
            Assert.That(Group("pve-lyon", "vm", "100").Match.Kind, Is.EqualTo(PbsMatchKind.Probable), "aucun stockage connu n'écrit dans pve-lyon");
            Assert.That(Group("", "ct", "103049").Match.Kind, Is.EqualTo(PbsMatchKind.Orphan), "cluster non déclaré");
            Assert.That(Group("", "ct", "103049").OwnerAlert, Is.Null, "personne n'y sauvegarde plus");

            Assert.That(vm106.OwnerAlert, Is.Not.Null);
            Assert.That(vm106.OwnerAlert!.Owner, Is.EqualTo("root@pam"));
            Assert.That(vm106.OwnerAlert.ExpectedOwner, Is.EqualTo("bkp@pbs"));
            Assert.That(vm106.OwnerAlert.Storage, Is.EqualTo("pbs"));
            Assert.That(vm106.OwnerAlert.ConfirmedByTask, Is.True, "journal de la tâche vzdump en échec");
            Assert.That(vm106.OwnerAlert.ChangeOwnerCommand,
                Is.EqualTo("proxmox-backup-client change-owner vm/106 'bkp@pbs' --ns pve-test --repository 'root@pam@fake-pbs.test:backups'"));
            Assert.That(vm106.LastFailure!.Message, Does.Contain("backup owner check failed (bkp@pbs != root@pam)"));
        });
    }

    [Test]
    public async Task Content_WhenTwoDatacentersWriteTheSameNamespace_ShouldReportTheVmIdCollision()
    {
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync(pve => pve with { PbsServer = "fake-pbs.test" }, pbs => pbs with { PbsNamespaces = ["pve-test"] });
        using var client = factory.CreateClient();
        // Two datacenters on the same fake cluster: same VMIDs, same "pbs" storage, same namespace.
        await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var created = await client.PostAsJsonAsync("/api/pbs", ApiFactory.FakePbsServer());
        var server = (await created.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!.Data!;

        var content = (await client.GetFromJsonAsync<ApiResponse<PbsDatastoreContentDto>>($"/api/pbs/{server.Id}/datastores/backups/content",
            ApiFactory.Json))!.Data!;
        var vm100 = content.Groups.Single(g => g is { Namespace: "pve-test", BackupType: "vm", BackupId: "100" });

        Assert.Multiple(() =>
        {
            Assert.That(vm100.Match.Kind, Is.EqualTo(PbsMatchKind.Ambiguous));
            Assert.That(vm100.Match.Candidates, Has.Count.EqualTo(2));
            Assert.That(vm100.Match.Note, Does.Contain("mélangées"));
        });
    }

    [Test]
    public async Task Content_WhenTokenHasNoRights_ShouldSayAccessIsLimited()
    {
        var server = await CreatePbsAsync("PBS sans droits contenu", FakePbsState.RestrictedTokenId);

        var content = await GetAsync<PbsDatastoreContentDto>($"/api/pbs/{server.Id}/datastores/backups/content");

        Assert.Multiple(() =>
        {
            Assert.That(content.AccessLimited, Is.True);
            Assert.That(content.Groups, Is.Empty);
            Assert.That(content.Warnings, Has.Some.Contains("permission check failed"));
        });
    }

    [Test]
    public async Task Content_WhenTheDatastoreDoesNotExist_ShouldAnswerNotFound()
    {
        var server = await CreatePbsAsync("PBS datastore inventé");

        var response = await _Client.GetAsync($"/api/pbs/{server.Id}/datastores/invente-1/content");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    [Test]
    public async Task Snapshots_WhenNamespaceInvalid_ShouldRefuse()
    {
        var server = await CreatePbsAsync("PBS validation");

        var response = await _Client.GetAsync($"/api/pbs/{server.Id}/datastores/backups/snapshots?type=vm&backupId=100&ns=../etc");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    [Test]
    public async Task GuestPbsBackups_ShouldShowNamespaceOwnerAndAlert()
    {
        var server = await CreatePbsAsync("PBS fiche VM");

        var vm106 = await GetAsync<GuestPbsBackupsDto>($"/api/datacenters/{_Datacenter.Id}/guests/106/pbs-backups");
        var vm100 = await GetAsync<GuestPbsBackupsDto>($"/api/datacenters/{_Datacenter.Id}/guests/100/pbs-backups");

        var group106 = vm106.Groups.Single();
        var group100 = vm100.Groups.Single();
        Assert.Multiple(() =>
        {
            Assert.That(group106.ServerId, Is.Not.Null);
            Assert.That(group106.Storage, Is.EqualTo("pbs"));
            Assert.That(group106.Datastore, Is.EqualTo("backups"));
            Assert.That(group106.Namespace, Is.EqualTo("pve-test"));
            Assert.That(group106.Group, Is.EqualTo("vm/106"));
            Assert.That(group106.Owner, Is.EqualTo("root@pam"));
            Assert.That(group106.OwnerAlert!.ExpectedOwner, Is.EqualTo("bkp@pbs"));
            Assert.That(group100.Exists, Is.True);
            Assert.That(group100.Count, Is.EqualTo(28));
            Assert.That(group100.OwnerAlert, Is.Null);
            Assert.That(group100.Collisions, Is.Empty);
            Assert.That(server.Id, Is.Not.Empty);
        });
    }

    [Test]
    public async Task Backup_WhenPbsRefusesTheOwner_ShouldFailWithTheReasonInTheLog()
    {
        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{_Datacenter.Id}/guests/106/backups", new BackupRequest { Storage = "pbs" });
        var started = (await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json))!.Data!;

        var task = await WaitForTaskAsync(started.Upid!);
        var log = await GetAsync<TaskLogDto>($"/api/tasks/log?datacenterId={_Datacenter.Id}&upid={Uri.EscapeDataString(started.Upid!)}");
        Assert.Multiple(() =>
        {
            Assert.That(task.State, Is.EqualTo(TaskState.Error));
            Assert.That(log.Lines, Has.Some.Contains("backup owner check failed (bkp@pbs != root@pam)"));
        });
    }

    [Test]
    public async Task TaskLog_WhenPbsTask_ShouldBeReadFromThePbsServer()
    {
        var server = await CreatePbsAsync("PBS tâches");

        var tasks = await GetAsync<IReadOnlyList<TaskDto>>($"/api/pbs/{server.Id}/tasks");
        var gc = tasks.First(t => t.Type == "garbage_collection");
        var log = await GetAsync<TaskLogDto>($"/api/tasks/log?datacenterId={server.Id}&upid={Uri.EscapeDataString(gc.Upid)}");

        Assert.Multiple(() =>
        {
            Assert.That(tasks.Select(t => t.Type), Is.SupersetOf(new[] { "backup", "garbage_collection", "verificationjob", "prunejob" }));
            // A "backup owner check failed" refusal has no task on the PBS side (refused before): it is read in the PVE vzdump log.
            Assert.That(tasks.Where(t => t.State == TaskState.Error).Select(t => t.ExitStatus), Has.Some.Contains("connection reset by peer"));
            Assert.That(tasks.Select(t => t.StartedAt), Is.Ordered.Descending);
            Assert.That(gc.DatacenterId, Is.EqualTo(server.Id));
            Assert.That(log.Lines, Is.Not.Empty);
        });
    }

    [Test]
    public async Task BulkBackup_WithoutStorage_ShouldApplyTheDefaultOfEachVm()
    {
        var response = await _Client.PostAsJsonAsync("/api/guests/bulk-backup", new BulkBackupRequest
        {
            Backup = new BackupRequest(),
            Targets = [new GuestTarget { DatacenterId = _Datacenter.Id, VmId = 100 }, new GuestTarget { DatacenterId = _Datacenter.Id, VmId = 101 }]
        });
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<BulkPowerResult>>(ApiFactory.Json))!;

        Assert.That(body.Success, Is.True, body.Error?.Message);
        Assert.Multiple(() =>
        {
            Assert.That(body.Data!.Failed, Is.Zero, string.Join(" | ", body.Data.Items.Select(i => i.Error?.Message)));
            Assert.That(body.Data.Items.Select(i => i.Task!.Description), Is.All.EndsWith("vers pbs"), "sans défaut du datacenter : le seul PBS du nœud");
        });
    }

    [Test]
    public async Task Health_ShouldReportTokenRightsAndOwnerMismatch()
    {
        await CreatePbsAsync("PBS santé");
        await CreatePbsAsync("PBS santé sans droits", FakePbsState.RestrictedTokenId);

        var report = await GetAsync<HealthReportDto>("/api/health?refresh=true");
        var pbs = report.Findings.Where(f => f.Category == "PBS").ToList();
        var owner = pbs.FirstOrDefault(f => f.Title.Contains("mauvais propriétaire", StringComparison.Ordinal) && f.DatacenterName == "PBS santé");

        Assert.Multiple(() =>
        {
            Assert.That(pbs.Where(f => f.DatacenterName == "PBS santé sans droits").Select(f => f.Title), Has.Some.Contains("droits de lecture incomplets"));
            Assert.That(owner, Is.Not.Null, string.Join(" | ", pbs.Select(f => f.Title)));
            Assert.That(owner!.Severity, Is.EqualTo(HealthSeverity.Critical), "confirmé par l'échec vzdump");
            Assert.That(owner.Items.Select(i => i.Link), Has.Some.EqualTo($"/datacenters/{_Datacenter.Id}/vms/106?tab=backups"));
            Assert.That(owner.Link, Does.Contain("store=backups"));
        });
    }

    // ------------------------------------------------------------------ default backup

    [Test]
    public async Task BackupStorages_ShouldListBackupStoragesWithPbsFirst()
    {
        var storages = await GetAsync<IReadOnlyList<DatacenterBackupStorageDto>>($"/api/datacenters/{_Datacenter.Id}/backup-storages");

        Assert.Multiple(() =>
        {
            Assert.That(storages[0].Storage, Is.EqualTo("pbs"));
            Assert.That(storages[0].Datastore, Is.EqualTo("backups"));
            Assert.That(storages[0].Namespace, Is.EqualTo("pve-test"));
            Assert.That(storages.Select(s => s.Storage), Is.SupersetOf(new[] { "nfs-backup", "local" }));
            Assert.That(storages.Select(s => s.Storage), Has.None.EqualTo("local-lvm"), "pas de contenu « backup »");
            Assert.That(storages.First(s => s.Storage == "nfs-backup").MissingOn, Is.Empty);
        });
    }

    [Test]
    public async Task Backup_WithoutStorage_ShouldUseTheScheduledJobBeforeTheDatacenterDefault()
    {
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync(pve => pve with { PbsServer = "fake-pbs.test" });
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);

        // The scheduled task of the fake PVE (backup-nightly) covers VM 103 and writes to "pbs".
        var withoutDefault = await PostBackupAsync(client, dc.Id, 103, new BackupRequest());
        Assert.That(withoutDefault.Task!.Description, Does.EndWith("vers pbs"));
        // The VM is busy while the backup runs (every write refused until the end): the second one waits for the first.
        for (var tries = 0; tries < 200; tries++)
        {
            var tasks = (await client.GetFromJsonAsync<ApiResponse<IReadOnlyList<TaskDto>>>($"/api/datacenters/{dc.Id}/guests/103/tasks", ApiFactory.Json))!.Data!;
            if (tasks.Any(t => t.Upid == withoutDefault.Upid && t.IsFinished))
                break;
            await Task.Delay(100);
        }

        var saved = await client.PutAsJsonAsync($"/api/datacenters/{dc.Id}", ApiFactory.FakeDatacenter(dc.Name, DatacenterProtection.Test) with
        {
            TokenSecret = null,
            BackupDefaults = new BackupDefaultsDto { Storage = "nfs-backup", Mode = BackupMode.Suspend, Compression = BackupCompression.Gzip }
        });
        var updated = (await saved.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!;
        Assert.That(updated.Success, Is.True, updated.Error?.Message);

        var backups = (await client.GetFromJsonAsync<ApiResponse<GuestBackupsDto>>($"/api/datacenters/{dc.Id}/guests/103/backups", ApiFactory.Json))!.Data!;
        var withDefault = await PostBackupAsync(client, dc.Id, 103, new BackupRequest());
        var audit = (await client.GetFromJsonAsync<ApiResponse<AuditPage>>("/api/audit?action=Backup", ApiFactory.Json))!.Data!;
        var changes = (await client.GetFromJsonAsync<ApiResponse<AuditPage>>("/api/audit?action=Update", ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(updated.Data!.BackupDefaults.Storage, Is.EqualTo("nfs-backup"));
            Assert.That(backups.DefaultStorage, Is.EqualTo("pbs"), "la tâche planifiée passe avant le défaut du datacenter");
            Assert.That(backups.DefaultSource, Is.EqualTo(BackupDefaultSource.ScheduledJob));
            Assert.That(backups.ConfiguredStorage, Is.EqualTo("nfs-backup"));
            Assert.That(backups.DefaultMode, Is.EqualTo(BackupMode.Suspend));
            Assert.That(backups.DefaultCompression, Is.EqualTo(BackupCompression.Gzip));
            Assert.That(withDefault.Task!.Description, Does.EndWith("vers pbs"));
            Assert.That(audit.Items.Select(i => i.Details), Has.Some.Contains("storage=pbs (défaut); mode=Suspend"));
            Assert.That(changes.Items.Select(i => i.Details), Has.Some.Contains("Sauvegarde par défaut : aucune → nfs-backup, mode Suspend, compression Gzip"));
        });

        // A modification without the field (old client) keeps the default.
        var kept = await client.PutAsJsonAsync($"/api/datacenters/{dc.Id}",
            ApiFactory.FakeDatacenter(dc.Name, DatacenterProtection.Test) with { TokenSecret = null, Description = "sans le champ" });
        var keptBody = (await kept.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!;
        Assert.That(keptBody.Data!.BackupDefaults.Storage, Is.EqualTo("nfs-backup"));
    }

    [TestCase("local-lvm", "n'accepte pas les sauvegardes")]
    [TestCase("inconnu", "n'existe pas")]
    [TestCase("bad storage!", "Stockage invalide")]
    public async Task UpdateDatacenter_WhenBackupStorageCannotBackup_ShouldRefuse(string storage, string expected)
    {
        var response = await _Client.PutAsJsonAsync($"/api/datacenters/{_Datacenter.Id}",
            ApiFactory.FakeDatacenter(_Datacenter.Name, DatacenterProtection.Test) with
            {
                TokenSecret = null, BackupDefaults = new BackupDefaultsDto { Storage = storage }
            });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(body!.Error!.Message, Does.Contain(expected));
        });
    }

    // ------------------------------------------------------------------

    private async Task<DatacenterDto> CreatePbsAsync(string name, string? tokenId = null)
    {
        var request = ApiFactory.FakePbsServer(name) with { TokenId = tokenId ?? ApiFactory.FakePbsToken };
        var response = await _Client.PostAsJsonAsync("/api/pbs", request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);

    private static async Task<OperationResult> PostBackupAsync(HttpClient client, string dcId, int vmId, BackupRequest request)
    {
        var response = await client.PostAsJsonAsync($"/api/datacenters/{dcId}/guests/{vmId}/backups", request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }

    private async Task<TaskDto> WaitForTaskAsync(string upid)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            var task = (await GetAsync<IReadOnlyList<TaskDto>>("/api/tasks/tracked")).FirstOrDefault(t => t.Upid == upid);
            if (task is { IsFinished: true })
                return task;
            await Task.Delay(150);
        }

        Assert.Fail("La tâche n'est pas terminée à temps");
        throw new InvalidOperationException("inaccessible");
    }
}
