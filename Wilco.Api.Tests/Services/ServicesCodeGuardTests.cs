using Entities.Models;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Services: fixes without a service test bench, guarded by reading the code or through the core touched.
/// </summary>
[TestFixture]
public sealed class ServicesCodeGuardTests
{
    private static string Source(params string[] path) => File.ReadAllText(Path.Combine([RepositoryFiles.RepositoryRoot(), "Wilco.Api", .. path]));

    // Expired and finished entries are forgotten (folders of a backup browsed once, diagnoses).
    [Test]
    public async Task GetOrAddAsync_WhenKeysAreNeverReadAgain_ShouldForgetExpiredEntries()
    {
        var time = new ManualTimeProvider(DateTimeOffset.UtcNow);
        var cache = new AsyncTtlCache<int>(time);
        for (var i = 0; i < 100; i++)
            await cache.GetOrAddAsync("a" + i, TimeSpan.FromSeconds(30), _ => Task.FromResult(i), CancellationToken.None);
        time.Advance(TimeSpan.FromMinutes(5));
        for (var i = 0; i < 100; i++)
            await cache.GetOrAddAsync("b" + i, TimeSpan.FromSeconds(30), _ => Task.FromResult(i), CancellationToken.None);

        Assert.That(cache.Count, Is.LessThanOrEqualTo(100));
    }

    // The update of ONE Windows VM records its snapshot taken (automatic deletion, "snapshot kept"), as on Linux.
    [Test]
    public void WindowsSteps_WhenASnapshotIsAsked_ShouldMarkItTaken()
    {
        var source = Source("Services", "GuestPackagesService.Windows.cs");
        var step = source.IndexOf("Messages.Packages_Step_Snapshot", StringComparison.Ordinal);

        Assert.That(source.IndexOf("run.SnapshotTaken = true", step, StringComparison.Ordinal) - step, Is.InRange(0, 400));
    }

    // "Free" (storage full) erases backups: backup right required.
    [Test]
    public void StorageFullFix_WhenDeclared_ShouldRequireTheBackupRight()
    {
        var source = Source("Services", "HealthFixes.Storage.cs");
        var fix = source.IndexOf("class StorageFullFix", StringComparison.Ordinal);

        Assert.That(source.IndexOf("Right { get; } = new(UserRoles.BackupVm, Capabilities.VmBackups)", fix, StringComparison.Ordinal) - fix, Is.InRange(0, 900));
    }

    // "Restart now" of the RAM reduction also requires the "Power on / off" function.
    [Test]
    public void BulkRamReduction_WhenRestartNow_ShouldCheckThePowerFunction()
    {
        var source = Source("Controllers", "BulkGuestsController.cs");
        var action = source.IndexOf("BulkRamReductionAsync(", StringComparison.Ordinal);

        Assert.That(source.IndexOf("request.RestartNow ? RunAsync(Capabilities.VmPower", action, StringComparison.Ordinal) - action, Is.InRange(0, 1200));
    }

    // The items of the whole application are read before the "datacenter unreachable" of the first datacenter.
    [Test]
    public void CheckDatacenterAsync_WhenTheFirstDatacenterIsUnreachable_ShouldStillReadApplicationPoints()
    {
        var source = Source("Services", "HealthService.cs");

        Assert.That(source.IndexOf("CheckWebCertificateAsync(dc, findings, ct)", StringComparison.Ordinal),
            Is.LessThan(source.IndexOf("if (!overview.Health.Reachable)", StringComparison.Ordinal)));
    }

    private static void Before(string file, string first, string second) =>
        Assert.That(file.IndexOf(first, StringComparison.Ordinal), Is.GreaterThanOrEqualTo(0).And.LessThan(file.IndexOf(second, StringComparison.Ordinal)), first);

    // The Ceph flags of the shutdown are recorded before being set; a failed flags task makes the step fail.
    [Test]
    public void PauseCephAsync_WhenFlagsAreSet_ShouldRecordThemFirstAndCheckTheTask()
    {
        var source = Source("Services", "ClusterPowerService.cs");

        Before(source, "await SaveFlagsAsync(run.Datacenter.Id, missing, ct);", "await CephWriteAsync(run, changes, ct);");
        Assert.That(source, Does.Contain("Messages.ClusterPower_CephFlagsFailed"));
    }

    // pg_restore stopped early does not freeze the writing of the dump, and never outlives a reading that fails.
    [Test]
    public void RestoreAsync_WhenPgRestoreStopsEarly_ShouldNotWaitForever() =>
        Assert.That(Source("Data", "DatabaseRebuild.cs"), Does.Contain("catch (IOException)").And.Contain("PostgresTools.Kill(restore);"));

    // A preset refused at write time no longer cuts the first launch halfway.
    [Test]
    public void FinishAsync_WhenAPresetValueIsRefused_ShouldSkipIt()
    {
        var source = Source("Services", "FirstLaunchService.cs");
        var loop = source.IndexOf("foreach (var entry in preset?.Values ?? [])", StringComparison.Ordinal);

        Assert.That(source.IndexOf("catch (ApiException ex)", loop, StringComparison.Ordinal) - loop, Is.InRange(0, 400));
    }

    // Shutdown before restore: the VM is seen stopped (status reread), not only the task finished (VM under HA).
    [Test]
    public void StopGuestAsync_WhenTheShutdownTaskEnds_ShouldWaitForTheStoppedStatus() =>
        Assert.That(Source("Services", "GuestOperationsService.Backups.cs"), Does.Contain("&& await SeenStoppedAsync(context, ct))"));

    // Semaphore task launched then followed even if the request is abandoned.
    [TestCase("ClientsService.Operations.cs", 4)]
    [TestCase("ClientsService.Deploy.cs", 2)]
    [TestCase("ClientsService.Recovery.cs", 2)]
    public void ClientLaunch_WhenTheRequestIsAborted_ShouldStillStartAndRecord(string file, int count) =>
        Assert.That(System.Text.RegularExpressions.Regex.Count(Source("Services", file), @"await (StartAsync|RecordRunAsync)\([^;]*CancellationToken\.None\);"),
            Is.EqualTo(count));

    // Number kept reserved between two plans, an impossible template does not stop the others, bounded reads.
    [Test]
    public void CloudModels_WhenSeveralRefreshesArePlanned_ShouldReserveKeepIdsAndContinue()
    {
        var source = Source("Services", "CloudTemplateService.Models.cs");

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("!_KeepIds.TryReserve(datacenter.Id, candidate)"));
            Assert.That(source, Does.Contain("template impossible to plan"));
            Assert.That(source, Does.Contain("await gate.WaitAsync(ct);"));
        });
    }

    // The output of an MCP command is cut in UTF-8 bytes, like its bound (start of the output, end of the log).
    [Test]
    public void Utf8HeadAndTail_WhenAccentedTextExceedsTheByteLimit_ShouldCutInBytes() =>
        Assert.Multiple(() =>
        {
            Assert.That(global::Entities.Services.GuestCommandRules.Utf8Head("éééé", 5), Is.EqualTo("éé"));
            Assert.That(global::Entities.Services.GuestCommandRules.Utf8Tail("abéé", 4), Is.EqualTo("éé"));
            Assert.That(global::Entities.Services.GuestCommandRules.Utf8Tail("abc", 5), Is.EqualTo("abc"));
        });

    // A background Docker read bounded; updates forgotten with the host.
    [Test]
    public void DockerRefreshAll_WhenAHostHangs_ShouldBeBoundedAndForgetUpdates()
    {
        var source = Source("Services", "DockerService.cs");

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("await ReadAsync(row.DatacenterId, row.VmId, true, bound.Token);"));
            Assert.That(source, Does.Contain("_Updates.TryRemove(key, out _);"));
        });
    }

    // A step that fell before its own rollback lets the closing put back the nodes already changed.
    [Test]
    public void FinalAsync_WhenAStepFailedBeforeItsRollback_ShouldRollBackTheChangedNodes() =>
        Assert.That(Source("Services", "CorosyncLinksService.cs"), Does.Contain("if (run.Done.Count > 0 && !run.Lost)"));

    // The copy of a profile with a 64-character name fits within the limit and never takes the original name.
    [Test]
    public void CopyName_WhenTheSourceNameIsAtTheLimit_ShouldFitAndDiffer()
    {
        var source = new string('p', global::Entities.Services.FirewallProfileRules.MaxNameLength);
        var first = global::Entities.Services.FirewallProfileRules.CopyName(source, 1);
        var second = global::Entities.Services.FirewallProfileRules.CopyName(source, 2);

        Assert.Multiple(() =>
        {
            Assert.That(first.Length, Is.LessThanOrEqualTo(global::Entities.Services.FirewallProfileRules.MaxNameLength));
            Assert.That(second.Length, Is.LessThanOrEqualTo(global::Entities.Services.FirewallProfileRules.MaxNameLength));
            Assert.That(new[] { source, first, second }.Distinct().Count(), Is.EqualTo(3));
        });
    }

    // The relaunched migration goes to the verified target; "Renew with ACME" returns its job and rereads the diagnosis;
    // The update bar is forgotten after it; the displayed name is one of the installed packages.
    [Test]
    public void SmallGestures_WhenRerunOrRenewed_ShouldUseWhatWasChecked()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Source("Services", "HealthGestures2Service.cs"), Does.Contain("TargetNode = plan.Target ??"));
            Assert.That(Source("Services", "HealthFixes.Certificats.cs"), Does.Contain("return new OperationResult { Job = job, OperationNumber = job.OperationNumber };"));
            Assert.That(Source("Services", "GuestPackagesService.cs"), Does.Contain("run.BarId = null;").And.Contain("packages.Contains(named, StringComparer.Ordinal)"));
        });
    }

    // Code trials in parallel, signed scopes forgotten, KEV cut, timers removed, failure
    // by default, pause between two rereads, useless read removed: code-reading guards, no deterministic bench.
    [Test]
    public void SmallFixes_WhenRead_ShouldKeepTheirGuard()
    {
        Assert.Multiple(() =>
        {
            var account = Source("Services", "AccountService.cs");
            Assert.That(account.IndexOf("_CodeGates.GetOrAdd(row.Id", account.IndexOf("VerifyEmailAsync(", StringComparison.Ordinal), StringComparison.Ordinal), Is.GreaterThan(0));
            Assert.That(System.Text.RegularExpressions.Regex.Count(Source("Services", "ApiTokenService.cs"), "await ForgetSignedScopesAsync\\("), Is.EqualTo(4));
            Assert.That(Source("Services", "ExploitSources.cs"), Does.Contain("or IOException"));
            Assert.That(Source("Services", "FirewallGuardService.cs"), Does.Contain("NodeSshRun guard;"));
            Assert.That(Source("Services", "GuestCommandService.cs"), Does.Contain("string? failure = F(Messages.Docker_Interrupted, service);"));
            Assert.That(Source("Services", "DockerService.Actions.cs"), Does.Contain("await Task.Delay(TimeSpan.FromSeconds(1), time, ct);"));
            var io = Source("Services", "GuestOperationsService.SanteGestes.cs").ReplaceLineEndings("\n");
            var start = io.IndexOf("public async Task<NodeIoLoadDto> GetNodeIoLoadAsync(", StringComparison.Ordinal);
            Assert.That(io.Substring(start, io.IndexOf("\n    }\n", start, StringComparison.Ordinal) - start), Does.Not.Contain("GuestCreationReader"));
        });
    }

    // The state kept for a number is only forgotten once the clone is accepted; decisions filtered like the items.
    [Test]
    public void CloneAndDecisions_WhenRead_ShouldForgetAfterAcceptAndHideLikePoints()
    {
        var create = Source("Services", "GuestOperationsService.Create.cs");
        Before(create, "var result = await ExecuteAsync(context, user, AuditActions.Clone", "Reborn(context.Datacenter.Id, newVmId);");
        Assert.That(Source("Services", "HealthService.Decisions.cs"), Does.Contain(".Where(d => !hidden.Contains(d.Check))"));
    }

    // A deleted VM (reused number) leaves neither pending updates nor a reboot to the new VM; bounded reports.
    [Test]
    public async Task ForgetGuestsAsync_WhenAVmIsDeleted_ShouldForgetItsPendingUpdatesAndReboot()
    {
        var store = new GuestPackageStore();
        var at = DateTimeOffset.UtcNow;
        store.RecordPending("dc1", new global::Entities.Services.PackagePendingRead(150, "apt", ["openssl"], 1, true, "noyau", false), at);
        for (var i = 0; i < 600; i++)
            store.RecordOutcome("job" + i, new GuestPackagesOutcomeDto { DatacenterId = "dc1", VmId = 150 });

        await ((IGuestStateKeeper)store).ForgetGuestsAsync("dc1", [150], at.AddSeconds(1), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(store.Pending("dc1", 150), Is.Null);
            Assert.That(store.Reboot("dc1", 150), Is.Null);
            Assert.That(store.Outcomes("job0"), Is.Empty, "bilans les plus anciens oubliés");
            Assert.That(store.Outcomes("job599"), Is.Not.Empty);
        });
    }

    // Web ports forgotten, pass handed back if the API stops between the reservation and the launch.
    [Test]
    public void ProbeAndPlanner_WhenRead_ShouldPruneAndGiveThePassageBack()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Source("Services", "DockerWebProbe.cs"), Does.Contain("now - seen.At > 2 * keep"));
            Assert.That(Source("Services", "ActionPlannerService.cs"), Does.Contain("SetProperty(x => x.NextRunAt, dueAt).SetProperty(x => x.Active, true), CancellationToken.None)"));
        });
    }

    // Audit of the team keys hard-coded in French, progress counted by the complete read only.
    [Test]
    public void TeamKeysAndServices_WhenRead_ShouldUseMessagesAndCountTheFullReadOnly()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Source("Services", "CloudInitKeyService.cs"), Does.Not.Contain("$\"ajoutée").And.Not.Contain("\"Clés SSH de l'équipe\""));
            Assert.That(Source("Services", "GuestServicesService.cs"), Does.Contain("if (counts)").And.Contain("token, counts: true)"));
        });
    }

    // Maintenance guard: the MDS failover never fails, even on a refusal of the veto or the connector (ApiException).
    [Test]
    public void MdsFail_WhenTheCommandThrows_ShouldWarnAndNeverFailTheStep()
    {
        var source = Source("Services", "MaintenanceService.Mds.cs");
        var call = source.IndexOf("NodeSshCommand.CephMdsFail", StringComparison.Ordinal);

        Assert.That(source.LastIndexOf("try", call, StringComparison.Ordinal), Is.GreaterThan(source.IndexOf("foreach (var mds in plan.Names)", StringComparison.Ordinal)));
        Assert.That(source.IndexOf("catch (ApiException", call, StringComparison.Ordinal), Is.GreaterThan(call));
    }

    // Reading /boot (kernels, "Upgrade to 9") returns the reason of a refusal from the connector or the inventory, never an exception.
    [Test]
    public void BootFacts_WhenTheReadThrows_ShouldGiveTheReasonAndNeverThrow()
    {
        var source = Source("Services", "NodeBootService.cs");
        var start = source.IndexOf("Task<(NodeBootFacts? Facts, LocalText? Error)> ReadAsync", StringComparison.Ordinal);
        var call = source.IndexOf("NodeSshCommand.BootFacts", start, StringComparison.Ordinal);

        Assert.That(source.LastIndexOf("try", call, StringComparison.Ordinal), Is.GreaterThan(start));
        Assert.That(source.IndexOf("catch (ApiException", call, StringComparison.Ordinal), Is.GreaterThan(call));
    }

    // The inserted reason already ends with a period: "… (code 3).." and "(… .) " in the kernel and MDS log.
    [Test]
    public void KernelsAndMdsTexts_WhenAReasonIsInserted_ShouldNotDoubleThePeriod()
    {
        var kernels = Source("Services", "MaintenanceService.Kernels.cs");
        var mds = Source("Services", "MaintenanceService.Mds.cs");

        Assert.Multiple(() =>
        {
            Assert.That(kernels, Does.Contain("Maintenance_Kernels_Unread, run.Node, error?.ToString().TrimEnd('.', ' ')"));
            Assert.That(kernels, Does.Contain("Maintenance_Kernels_Failed, run.Node, purge.Error?.TrimEnd('.', ' ')"));
            Assert.That(mds, Does.Contain("(result.Error ?? result.Tail ?? \"?\").TrimEnd('.', ' ')").And.Contain("ex.Message.TrimEnd('.', ' ')"));
        });
    }

    // Resume of a job with subtasks: labels rebuilt in each language (rebuild), otherwise refusal "subtasks changed" for a
    // person of a language other than that of the launch.
    [Test]
    public void ResumePhasesAsync_WhenCalledByAService_ShouldRebuildTheLabelsInEachLanguage()
    {
        var calls = Directory.GetFiles(Path.Combine(RepositoryFiles.RepositoryRoot(), "Wilco.Api", "Services"), "*.cs")
            .SelectMany(f => File.ReadAllText(f).Split("jobs.ResumePhasesAsync(").Skip(1).Select(c => (File: Path.GetFileName(f), Call: c[..c.IndexOf(';', StringComparison.Ordinal)])))
            .ToList();

        Assert.Multiple(() =>
        {
            Assert.That(calls, Is.Not.Empty);
            foreach (var (file, call) in calls)
                Assert.That(call, Does.Contain("rebuild:").Or.Contain("() => Phases("), file);
        });
    }

    // Arming refusal of an answer to a job: the action is written as a Messages key, read in the person's language.
    [Test]
    public void EnsureResolverArmedAsync_WhenAJobAnswerIsRefused_ShouldWriteTheGestureFromMessages()
    {
        var code = string.Join("\n", Directory.GetFiles(Path.Combine(RepositoryFiles.RepositoryRoot(), "Wilco.Api", "Services"), "JobRunner*.cs").Select(File.ReadAllText));

        Assert.Multiple(() =>
        {
            Assert.That(code, Does.Not.Contain("continuer après l'échec de"));
            Assert.That(code, Does.Not.Contain("relancer la tâche de l'étape"));
            Assert.That(code, Does.Not.Contain("user, \"reprise\""));
            Assert.That(code, Does.Not.Contain(": passer\""));
            Assert.That(code, Does.Not.Contain("$\"réessayer « {"));
            Assert.That(code, Does.Not.Contain("étape(s)\", steps"));
            Assert.That(code, Does.Not.Contain("{phases.Count} sous-tâche(s)\","));
            Assert.That(code, Does.Not.Contain("\"c'est fait\" : \"passée\""));
            Assert.That(code, Does.Not.Contain("\"portée passkey (\""));
        });
    }
}
