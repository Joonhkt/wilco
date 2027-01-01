using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

public interface IGuestPackagesService
{
    /// <summary>"Update packages" dialog: each targeted VM (system, tool, pending, packages with a vulnerability, reason that rules it out).</summary>
    Task<GuestPackagesPlanDto> PlanAsync(GuestPackagesPlanRequest request, CancellationToken ct);

    /// <summary>VM page: reboot required, action possible or its reason, pending updates.</summary>
    Task<GuestPackagesStateDto> GetStateAsync(string datacenterId, int vmId, CancellationToken ct);

    /// <summary>
    ///     Launches the update of the VMs of a datacenter: one VM, a job of three steps (snapshot, followed update, reboot required);
    ///     several, one job, one step per VM, a few at a time. Arming checked beforehand, then at each command.
    /// </summary>
    Task<JobDto> StartAsync(GuestPackagesRequest request, AppUser user, CancellationToken ct, AccessInputs? inputs = null);

    /// <summary>
    ///     Summary of a job (operation page): VMs to restart, snapshots kept, and their automatic deletion (planned, done, cancelled,
    ///     kept) read from the database: it survives the API restart, not the rest of the summary.
    /// </summary>
    Task<GuestPackagesJobDto> GetJobAsync(string jobId, CancellationToken ct);

    /// <summary>
    ///     "Delete the N snapshots" of the job page: the snapshots kept by this job on the permitted VMs, one job, one step per
    ///     VM (deletion of a snapshot, audited under 43); once deleted, the summary no longer shows it.
    /// </summary>
    Task<JobDto> DeleteSnapshotsAsync(string jobId, IReadOnlyList<GuestTarget> allowed, AppUser user, CancellationToken ct);

    /// <summary>"Upgrade the release" button of the VM page: Debian recognized by the software and a newer version in the rules.</summary>
    Task<DistUpgradeOfferDto> GetDistOfferAsync(string datacenterId, int vmId, CancellationToken ct);

    /// <summary>"Upgrade the release" dialog: checks read inside the VM ("dist-check", nothing is written), third-party repositories, mandatory snapshot.</summary>
    Task<DistUpgradeStateDto> GetDistUpgradeAsync(string datacenterId, int vmId, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Launches the release upgrade (one VM: five steps; a batch: one VM at a time, stop at the first failure); checks read again,
    ///     mandatory snapshot, control input checked, arming checked beforehand then at each command.
    /// </summary>
    Task<JobDto> StartDistUpgradeAsync(DistUpgradeRequest request, AppUser user, CancellationToken ct, AccessInputs? inputs = null);

}

/// <summary>
///     Package updates inside VMs through the maintenance SSH key: the command returns
///     right away, the output is read again until the end (maximum duration of a job step); snapshot by the VM snapshots, restart
///     by its lifecycle, job by <see cref="IJobRunner" /> (in bulk: one step per VM, like the other bulk actions). Audit of the
///     command on the VM, under the action number (VM 81, container 1281, bulk 97).
/// </summary>
internal sealed partial class GuestPackagesService(
    IInventoryService inventory,
    IGuestOperationsService guests,
    IVulnerabilityService vulnerabilities,
    IGuestSoftwareStore software,
    IGuestServicesService services,
    IGuestPackageStore store,
    ISnapshotExpiryService expiries,
    NodeSshService ssh,
    IProxmoxClientFactory clients,
    IJobRunner jobs,
    ITaskTracker tracker,
    IAuditService audit,
    ISettingsService settings,
    TimeProvider time,
    ILogger<GuestPackagesService> logger) : IGuestPackagesService
{
    public async Task<GuestPackagesPlanDto> PlanAsync(GuestPackagesPlanRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var targets = guests.CheckLotTargets(request.Targets);
        var result = new List<GuestPackagesGuestDto>();
        foreach (var target in targets)
            result.Add(await DescribeAsync(target.DatacenterId, target.VmId, request.Packages, ct));
        var package = (request.Packages.Count > 0 ? request.Packages[0] : null);
        return new GuestPackagesPlanDto
        {
            Guests = result,
            SnapshotName = PackageUpdateRules.SnapshotName(package is null ? PackageUpdateMode.All : PackageUpdateMode.Package, package, time.GetLocalNow()),
            DefaultAutoDelete = SnapshotExpiryRules.FromSetting(settings.GetText(PaquetsSettings.SnapshotAuto))
        };
    }

    public async Task<GuestPackagesStateDto> GetStateAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var guest = await DescribeAsync(datacenterId, vmId, [], ct);
        return new GuestPackagesStateDto
        {
            RebootRequired = guest.RebootRequired, RebootReason = guest.RebootReason, Blocked = guest.Blocked, Pending = guest.Pending,
            PendingSecurity = guest.PendingSecurity, PendingFailed = guest.PendingFailed, Windows = guest.Windows, PendingAt = guest.PendingAt, Updates = guest.Updates, Winget = guest.Winget,
            WingetApps = guest.WingetApps
        };
    }

    public async Task<GuestPackagesJobDto> GetJobAsync(string jobId, CancellationToken ct)
    {
        var autos = await expiries.ForJobAsync(jobId, ct);
        // Snapshot already deleted on its own: the summary no longer shows it (as after "Delete the N snapshots").
        var guests = store.Outcomes(jobId).Select(o => o.Snapshot is not null
                                                       && autos.Any(a => a is { State: SnapshotAutoState.Done } && a.DatacenterId == o.DatacenterId && a.VmId == o.VmId)
            ? o with { Snapshot = null }
            : o).ToList();
        return new GuestPackagesJobDto { JobId = jobId, Guests = guests, AutoDeletes = autos };
    }

    public async Task<JobDto> DeleteSnapshotsAsync(string jobId, IReadOnlyList<GuestTarget> allowed, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(allowed);
        var kept = (await GetJobAsync(jobId, ct)).Guests.Where(o => o.Snapshot is not null && allowed.Any(a => a.DatacenterId == o.DatacenterId && a.VmId == o.VmId)).ToList();
        if (kept.Count == 0)
            throw ApiException.Validation(Messages.Packages_NoSnapshotKept);
        if (kept.Select(o => o.DatacenterId).Distinct(StringComparer.Ordinal).Count() != 1)
            throw ApiException.Validation(Messages.Packages_OneDatacenter);
        var datacenter = await inventory.GetDatacenterAsync(kept[0].DatacenterId, ct);
        // The VM number counts as confirmation (the dialog showed the list); the snapshot is the one the job took, never a name sent.
        // Identity gate: the VM of the job, confirmed now against the markers taken at the job (renamed since: tolerated if all equal), checked again
        // right before the deletion.
        var gate = await guests.ConfirmShownAsync(
            [.. kept.Select(o => new GuestTarget { DatacenterId = o.DatacenterId, VmId = o.VmId, Name = o.Name, Known = o.Identity })], ct);
        var steps = kept.Select(o => new JobStep($"{o.Name} ({o.VmId})",
            async token => (await PassedAsync(gate, o, token) ?? await guests.DeleteSnapshotAsync(o.DatacenterId, o.VmId, o.Snapshot!, o.VmId.ToString(CultureInfo.InvariantCulture), user, token)).Upid,
            _ =>
            {
                if (store.Outcomes(jobId).FirstOrDefault(c => c.DatacenterId == o.DatacenterId && c.VmId == o.VmId) is { } current)
                    store.RecordOutcome(jobId, current with { Snapshot = null });
                // Its planned automatic deletion no longer has a purpose.
                return expiries.DeletedByHandAsync(jobId, o.DatacenterId, o.VmId, CancellationToken.None);
            })
        {
            TokenWrite = new TokenArmingWrite(TokenArmingRules.SnapshotDelete, o.VmId, null)
        }).ToList();
        return await jobs.StartAsync(ToolIds.PackagesSnapshotDelete, steps.Count == 1 ? F(Messages.Packages_SnapshotDelete_TitleOne, kept[0].Snapshot) : F(Messages.Packages_SnapshotDelete_Title, steps.Count, kept[0].Snapshot), datacenter, user,
            steps, (int)Math.Max(1, settings.GetInteger(OperationsSettings.BulkParallelism)), $"/jobs/{Uri.EscapeDataString(jobId)}");
    }

    /// <summary>Snapshot impossible according to Proxmox (storage of a disk or mount point): the reason, null otherwise or if it could not be read.</summary>
    private async Task<string?> SnapshotBlockedAsync(GuestContext context, CancellationToken ct)
    {
        if (await GuestOperationsService.EfiWithoutOvmfAsync(clients, context, ct))
            return Messages.Error_Snapshot_EfiWithoutOvmf;
        try
        {
            var feature = await clients.CreateReader(context.Datacenter).GetAsync<PveGuestFeature>($"{context.Path}/feature",
                new Dictionary<string, string?> { ["feature"] = "snapshot" }, ct);
            return feature.HasFeature == 0
                ? context.Guest.Type == GuestType.Lxc ? Messages.Packages_SnapshotUnavailableLxc : Messages.Packages_SnapshotUnavailable
                : null;
        }
        catch (ApiException ex)
        {
            logger.LogDebug("Paquets : snapshot possible de {Vm} illisible ({Message})", context.Guest.VmId, ex.Message);
            return null;
        }
    }

    /// <summary>A VM seen by the dialog: system and tool (last software reading), pending, packages with a vulnerability, reason that rules it out.</summary>
    /// <summary>"Debian 11 (bullseye) has not been supported since 31/08/2026" when the VM system is out of support, otherwise null.</summary>
    private async Task<string?> OsEndedReasonAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        try
        {
            if (software.Get(datacenterId, vmId) is null)
                return null;
            var read = await vulnerabilities.GetGuestAsync(datacenterId, vmId, ct);
            var system = read.Software.FirstOrDefault(s => s.Category == SoftwareCategory.System);
            return OsSupportRules.FailureReason(system is null ? null : $"{system.Name} {system.Version}".Trim(), read.OsSupport);
        }
        catch (ApiException ex)
        {
            logger.LogDebug("Paquets : support du système de {Vm} illisible ({Message})", vmId, ex.Message);
            return null;
        }
    }

    private async Task<GuestPackagesGuestDto> DescribeAsync(string datacenterId, int vmId, IReadOnlyList<string> packages, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var guest = context.Guest;
        var record = software.Get(datacenterId, vmId);
        GuestSoftwareDto? read = null;
        try
        {
            read = record is null ? null : await vulnerabilities.GetGuestAsync(datacenterId, vmId, ct);
        }
        catch (ApiException ex)
        {
            logger.LogDebug("Paquets : logiciels de {Vm} illisibles ({Message})", vmId, ex.Message);
        }

        var manager = read?.Manager?.ToLowerInvariant();
        var windows = manager == "windows" || record?.Read?.Os?.Id == "windows" || record?.AgentOs?.Contains("Windows", StringComparison.OrdinalIgnoreCase) == true;
        var system = read?.Software.FirstOrDefault(s => s.Category == SoftwareCategory.System) is { } os ? $"{os.Name} {os.Version}".Trim() : null;
        var pending = store.Pending(datacenterId, vmId);
        var reboot = RebootOf(datacenterId, guest);
        // Windows: Windows Update through the QEMU agent; only a group policy that disables it rules the VM out.
        var gpo = pending?.Read.Windows?.Gpo is not null ? Messages.Packages_Blocked_Gpo : null;
        // Agent missing or stuck: retained by the software, or by the services alone (software not read yet); the reason, never a greyed button
        // without a tooltip.
        var servicesError = services.GetGuest(datacenterId, vmId)?.Error;
        var blocked = gpo ?? PackageUpdateRules.Blocked(guest.Type, guest.IsTemplate, guest.IsRunning, false,
            Is(record?.Error, nameof(Messages.Services_NoAgent)) || Is(servicesError, nameof(Messages.Services_NoAgent)),
            Is(record?.Error, nameof(Messages.Services_ExecBlocked)) || Is(servicesError, nameof(Messages.Services_ExecBlocked)) || PackageUpdateRules.Confined(record?.Read?.Context, record?.Read?.Enforcing),
            await SshProblemAsync(context, ct));
        var installed = packages.Count == 0 ? null : read?.Packages.FirstOrDefault(p => string.Equals(p.Name, packages[0], StringComparison.Ordinal))?.Version;
        return new GuestPackagesGuestDto
        {
            DatacenterId = datacenterId, DatacenterName = context.Datacenter.Name, Protection = context.Datacenter.Protection, VmId = vmId, Name = guest.Name, Type = guest.Type, Node = guest.Node,
            Pool = guest.Pool, System = system,
            Manager = windows ? "Windows Update" : manager switch { "dpkg" => "apt", "rpm" => "dnf", _ => pending?.Read.Tool ?? manager },
            Blocked = blocked, Pending = pending is { Read.Failed: false } ? pending.Value.Read.Packages.Count : null,
            PendingSecurity = pending is { Read.Failed: false } ? pending.Value.Read.Security : null, PendingFailed = pending is { Read.Failed: true }, PendingAt = pending?.At,
            Vulnerable = read is null ? [] : SoftwareSheetRules.VulnerableNames(read),
            SoftwareAt = read?.ReadAt, InstalledVersion = installed, RebootRequired = reboot is not null, RebootReason = reboot?.Reason,
            SnapshotBlocked = blocked is null ? await SnapshotBlockedAsync(context, ct) : null, Windows = windows, Updates = pending?.Read.Windows?.Updates ?? [], Winget = pending?.Read.Windows?.Winget,
            MissingKbs = windows && pending?.Read.Windows is { } update ? SoftwareSheetRules.MissingKbs(update.Updates, read) : [],
            WingetApps = pending?.Read.Windows?.WingetApps ?? []
        };
    }

    /// <summary>Reboot required still valid: the VM has not restarted since (otherwise it is forgotten).</summary>
    private (string? Reason, DateTimeOffset Since)? RebootOf(string datacenterId, GuestSummary guest)
    {
        if (store.Reboot(datacenterId, guest.VmId) is not { } reboot)
            return null;
        if (PackageUpdateRules.StillRequired(reboot.Since, guest.IsRunning, guest.UptimeSeconds, time.GetUtcNow()))
            return reboot;
        store.ClearReboot(datacenterId, guest.VmId);
        return null;
    }

    /// <summary>Retained error message equal to this message (in French or in English: the background reading may have been done in either).</summary>
    private static bool Is(string? error, string name) =>
        error is not null && (error == Messages.ResourceManager.GetString(name, CultureInfo.CurrentCulture)
                              || error == Messages.ResourceManager.GetString(name, CultureInfo.InvariantCulture)
                              || error == Messages.ResourceManager.GetString(name, CultureInfo.GetCultureInfo("en")));

    /// <summary>SSH key missing, node not reached, script to paste again: the reason; null if the command can go (an old script updates itself).</summary>
    private Task<string?> SshProblemAsync(GuestContext context, CancellationToken ct) =>
        ssh.GuestProblemAsync(context, NodeSshRules.MinVersion(NodeSshCommand.PkgUpdate), ct);

    private static async Task<OperationResult?> PassedAsync(IGuestGate gate, GuestPackagesOutcomeDto guest, CancellationToken ct)
    {
        await gate.PassAsync(new GuestTarget { DatacenterId = guest.DatacenterId, VmId = guest.VmId, Name = guest.Name }, ct);
        return null;
    }

    // ------------------------------------------------------------------ lancement

    public async Task<JobDto> StartAsync(GuestPackagesRequest request, AppUser user, CancellationToken ct, AccessInputs? inputs = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (SnapshotExpiryRules.Validate(request.AutoDelete, request.AutoDeleteHours) is { } invalid)
            throw ApiException.Validation(invalid);
        var targets = guests.CheckLotTargets(request.Targets);
        var datacenterIds = targets.Select(t => t.DatacenterId).Distinct(StringComparer.Ordinal).ToList();
        if (datacenterIds.Count != 1)
            throw ApiException.Validation(Messages.Packages_OneDatacenter);
        var packages = request.Mode == PackageUpdateMode.Package ? request.Packages.Distinct(StringComparer.Ordinal).ToList() : [];
        if (PackageUpdateRules.UpdateArgument(100, request.Mode, "abcdef", packages) is null)
            throw ApiException.Validation(F(Messages.Packages_Invalid, NodeSshRules.PackagesMax));
        // Displayed name (title, audit, snapshot): one of the installed packages, never free text unrelated to them.
        request = request with
        {
            Package = request.Mode != PackageUpdateMode.Package ? null
                : request.Package is { } named && packages.Contains(named, StringComparer.Ordinal) ? named : packages.FirstOrDefault()
        };

        var datacenter = await inventory.GetDatacenterAsync(datacenterIds[0], ct);
        // Arming checked right away (clear refusal in the dialog), then by each command and each write of the job.
        await clients.EnsureNodeCommandArmedAsync(datacenter, user, NodeSshCommand.PkgUpdate, ct);

        var runs = new List<PackageRun>();
        var refused = new List<string>();
        var all = new List<GuestPackagesGuestDto>();
        foreach (var target in targets)
            all.Add(await DescribeAsync(target.DatacenterId, target.VmId, packages, ct));
        // Before launching: the QEMU agent must answer (otherwise the script would return code 125 without doing anything).
        var silent = await SilentAgentsAsync(datacenter, all, ct);
        var recent = jobs.GetRecent();
        foreach (var described in all)
        {
            if (described.Blocked is { } reason)
                refused.Add(Words.Labeled(described.Name, reason));
            else if (PackagesJobActions.RunningOn(recent, described.DatacenterId, described.VmId) is { } running)
                // One update at a time per VM: the second one would read the apt lists locked by the first.
                refused.Add(F(Messages.Lock_Busy, described.Name, running.Title));
            else if (silent.Contains(described.VmId))
                refused.Add(Words.Labeled(described.Name, Messages.Packages_AgentSilent));
            else if (described.Windows && request.Mode == PackageUpdateMode.Package && !PackageUpdateRules.IsKbList(packages))
                // Windows Update only knows KBs ("pkg" mode of the script): a Linux package name is refused there.
                refused.Add(Words.Labeled(described.Name, Messages.Packages_Win_NoPackageMode));
            else
                runs.Add(new PackageRun(datacenter, described, request with { Packages = packages }, user) { Bulk = targets.Count > 1, Inputs = inputs });
        }

        if (runs.Count == 0)
            throw ApiException.Validation(string.Join(Words.Semicolon, refused));

        var snapshot = PackageUpdateRules.SnapshotName(request.Mode, request.Package ?? (packages.Count > 0 ? packages[0] : null), time.GetLocalNow());
        // Storage without snapshots ("snapshot feature is not available"): the update goes without one, the dialog said so.
        foreach (var run in runs)
            run.Snapshot = request.Snapshot && run.Guest.SnapshotBlocked is null ? snapshot : null;
        await ConfirmRunsAsync(runs, ct);

        if (runs.Count == 1 && targets.Count == 1)
        {
            var run = runs[0];
            var code = new OperationCode(run.Guest.Type == GuestType.Lxc ? OperationObjects.Lxc : OperationObjects.Vm, 81);
            run.JobTitle = Title(run);
            return await jobs.StartAsync(ToolIds.GuestPackages, run.JobTitle,
                datacenter, user, run.Guest.Windows ? WindowsSteps(run) : SingleSteps(run), 1,
                AppLinks.Guest(datacenter.Id, run.Guest.VmId), code);
        }

        var steps = runs.Select(run => new JobStep($"{run.Guest.Name} ({run.Guest.VmId})", (context, token) => GuardedAsync(run, context, async () =>
        {
            var upid = await RunBulkStepAsync(run, context, token);
            await CheckAndDeleteAsync(run, context, token);
            return upid;
        }))
        {
            TokenWrite = new TokenArmingWrite(TokenArmingRules.Packages, run.Guest.VmId, null), MaxDuration = run.Guest.Windows ? TotalTime : null
        }).ToList();
        // VMs left aside (lock taken, silent agent, out of support): a step names them with their reason, instead of leaving them unmentioned.
        if (refused.Count > 0)
        {
            var skipped = F(Messages.Packages_Skipped_Step, string.Join(Words.Semicolon, refused));
            steps.Insert(0, new JobStep(skipped, async (context, _) =>
            {
                await context.ReportAsync(skipped);
                return null;
            }));
        }

        var title = runs.Any(r => r.Guest.Windows) ? F(Messages.Packages_Win_JobTitleMany, runs.Count) : F(Messages.Packages_Job_TitleMany, runs.Count);
        return await jobs.StartAsync(ToolIds.BulkGuestPackages, title, datacenter, user, steps,
            (int)Math.Max(1, settings.GetInteger(OperationsSettings.BulkParallelism)), AppLinks.Inventory(datacenter.Id));
    }

    /// <summary>Link of a step failed on the QEMU agent side (codes 125, 124, 3): Help › Troubleshooting.</summary>
    private static JobLinkDto HelpLink => new(Messages.Packages_HelpLink, DocsLinks.BasePath + "/depannage");

    /// <summary>
    ///     VMs (QEMU) whose agent does not answer a reading (agent/get-osinfo, agent timeout of the Settings), read together: refused before
    ///     any launch, with the reason; a container has no agent.
    /// </summary>
    private async Task<HashSet<int>> SilentAgentsAsync(DatacenterRecord datacenter, IReadOnlyList<GuestPackagesGuestDto> described, CancellationToken ct)
    {
        var timeout = settings.AgentTimeout();
        var checks = await Task.WhenAll(described.Where(d => d.Blocked is null && d.Type == GuestType.Qemu)
            .Select(async d => (d.VmId, Answers: await AgentAnswersAsync(datacenter, d.Node, d.VmId, timeout, ct))));
        return [.. checks.Where(c => !c.Answers).Select(c => c.VmId)];
    }

    /// <summary>
    ///     "Update packages of monitoring", "Update openssl on monitoring", "Update Windows on srv1": the title of the
    ///     job and that of its bar in "My tasks" (a single name for the action).
    /// </summary>
    private static string Title(PackageRun run) =>
        run.Guest.Windows ? F(Messages.Packages_Win_JobTitle, run.Guest.Name)
        : run.Request.Mode == PackageUpdateMode.Package && (run.Request.Package ?? (run.Request.Packages.Count > 0 ? run.Request.Packages[0] : null)) is { } package
            ? F(Messages.Packages_Job_TitlePackage, package, run.Guest.Name)
            : F(Messages.Packages_Job_Title, run.Guest.Name);

    /// <summary>
    ///     "Update" bar of the VM in the "My tasks" banner during the update run inside the VM (no Proxmox task, hence no UPID):
    ///     after the snapshot bar, before that of its deletion. Green end, or red if the update fails.
    /// </summary>
    private async Task<T> WithUpdateBarAsync<T>(PackageRun run, JobStepContext context, Func<Task<T>> body)
    {
        var id = await tracker.BeginLocalAsync(run.Datacenter, Title(run), run.User, run.JobTitle is null ? null : context.JobId,
            run.JobTitle, run.Guest.VmId.ToString(CultureInfo.InvariantCulture));
        run.BarId = id;
        try
        {
            var result = await body();
            await EndUpdateAsync(run, id, run.Warning is null ? TaskState.Ok : TaskState.Warning, run.Warning);
            return result;
        }
        catch (Exception ex)
        {
            await EndUpdateAsync(run, id, TaskState.Error, ex.Message);
            throw;
        }
        finally
        {
            // Out of the update: no more bar (the next launch is not audited on a finished bar).
            run.BarId = null;
        }
    }

    /// <summary>
    ///     End of the bar, and outcome of the audit entry of the launch ("pkg-update" returns right away): the life of the VM says the real
    ///     outcome of the update, never "succeeded" just because it started (for instance: unreachable repositories).
    /// </summary>
    private async Task EndUpdateAsync(PackageRun run, string id, TaskState state, string? exitStatus)
    {
        await tracker.EndLocalAsync(id, state, exitStatus);
        if (!run.LaunchAudited)
            return;
        try
        {
            await audit.CompleteTaskAsync(id, state, exitStatus);
        }
        catch (Exception ex)
        {
            // The update is done: an audit that does not follow does not make it fail.
            logger.LogError(ex, "Issue de la mise à jour {Id} non écrite à l'audit", id);
        }
    }

    /// <summary>One VM: snapshot (if requested), update followed to the end, then reboot required (restarted if the box is ticked).</summary>
    private List<JobStep> SingleSteps(PackageRun run)
    {
        var steps = new List<JobStep>();
        if (run.Snapshot is { } name)
        {
            // "Kept" only once the Proxmox task has finished successfully (OnSuccess), never from the request: a failed snapshot does not exist.
            steps.Add(new JobStep(F(Messages.Packages_Step_Snapshot, name, run.Guest.Name),
                async (context, token) => await SnapshotAsync(run, name, token), _ =>
                {
                    run.SnapshotTaken = true;
                    return Task.CompletedTask;
                })
            {
                Guard = true, TokenWrite = new TokenArmingWrite(TokenArmingRules.Snapshot, run.Guest.VmId, null),
                Explain = (message, _) => Task.FromResult(ExplainSnapshotFailure(message))
            });
        }

        steps.Add(new JobStep(F(Messages.Packages_Step_Update, run.Guest.Name, ModeLabel(run.Request)), (context, token) => GuardedAsync(run, context, async () =>
        {
            await WithUpdateBarAsync(run, context, async () =>
            {
                await UpdateAsync(run, context, token);
                return 0;
            });
            return null;
        }))
        {
            TokenWrite = new TokenArmingWrite(TokenArmingRules.Packages, run.Guest.VmId, null)
        });

        steps.Add(new JobStep(Messages.Packages_Step_Reboot, async (context, token) =>
        {
            if (run.End is not { } end)
            {
                await context.ReportAsync(Messages.Packages_Check_NotRun);
                return null;
            }

            // Update failed (code ≠ 0, unreachable repositories): never "no" like a successful end, the step is skipped and says so.
            if (run.Outcome is { Succeeded: false })
                throw new JobStepSkippedException(Messages.Packages_Check_NotRun);

            // Software read again before a possible restart (the packages are already installed): the fixed vulnerability disappears right away.
            await RereadSoftwareAsync(run, token);
            if (!end.RebootRequired)
            {
                // Unreadable inside the VM: never "no" (AlmaLinux 9 without needs-restarting).
                if (end.RebootUnknown)
                    context.Warn(Messages.Packages_Check_Unknown);
                else
                    await context.ReportAsync(Messages.Packages_Check_No);
                return null;
            }

            if (run.Request.Reboot)
            {
                var upid = await RebootAsync(run, context, token);
                await context.ReportAsync(F(Messages.Packages_Check_Rebooted, end.RebootReason ?? Messages.Packages_Check_YesUnknown));
                return upid;
            }

            context.Warn(F(Messages.Packages_Check_Yes, end.RebootReason ?? Messages.Packages_Check_YesUnknown));
            return null;
        })
        {
            Closing = true, TokenWrite = run.Request.Reboot ? new TokenArmingWrite(TokenArmingRules.Reboot, run.Guest.VmId, null) : null
        });
        AddAutoCheckStep(run, steps);
        return steps;
    }

    /// <summary>A VM of a bulk update: everything in its step (snapshot, update, restart), its progress in the message.</summary>
    private async Task<string?> RunBulkStepAsync(PackageRun run, JobStepContext context, CancellationToken ct)
    {
        var mode = ModeLabel(run.Request, run.Guest.Windows);
        if (run.Snapshot is { } name)
        {
            await context.ReportAsync(F(Messages.Packages_Bulk_Snapshot, mode));
            if (await SnapshotAsync(run, name, ct) is { } upid)
            {
                var task = await tracker.WaitAsync(upid, ct);
                if (task.State is not (TaskState.Ok or TaskState.Warning))
                {
                    // Proxmox log of the snapshot kept in the step output: the cause stays readable afterwards.
                    var log = await tracker.ReadLogTailAsync(upid, (int)settings.GetInteger(MaintenanceSettings.StepOutputMaxLines), ct);
                    if (log.Count > 0)
                        await context.AppendOutputAsync(log);
                    throw new InvalidOperationException(F(Messages.Packages_Bulk_SnapshotFailed, ExplainSnapshotFailure(task.ExitStatus) ?? task.ExitStatus));
                }
            }

            run.SnapshotTaken = true;

            await context.ReportAsync(F(Messages.Packages_Bulk_SnapshotTaken, mode));
            await PlanAutoDeleteAsync(run, context, ct);
        }

        if (run.Guest.Windows)
        {
            await WithUpdateBarAsync(run, context, async () =>
            {
                await RunWindowsBulkAsync(run, context, ct);
                return 0;
            });
            return null;
        }

        await WithUpdateBarAsync(run, context, async () =>
        {
            await UpdateAsync(run, context, ct);
            return 0;
        });
        await RereadSoftwareAsync(run, ct);
        var end = run.End!;
        var updated = F(run.Updated == 1 ? Messages.Packages_UpdatedOne : Messages.Packages_UpdatedMany, run.Updated);
        if (!end.RebootRequired)
        {
            if (end.RebootUnknown)
                context.Warn(F(Messages.Packages_Bulk_RebootUnknown, updated));
            else
                await context.ReportAsync(F(Messages.Packages_Bulk_NoReboot, updated));
            return null;
        }

        if (run.Request.Reboot)
        {
            if (await RebootAsync(run, context, ct) is { } upid)
                await tracker.WaitAsync(upid, ct);
            await context.ReportAsync(F(Messages.Packages_Bulk_Rebooted, updated));
            return null;
        }

        context.Warn(F(Messages.Packages_Bulk_RebootNeeded, updated));
        return null;
    }

    private static string ModeLabel(GuestPackagesRequest request, bool windows) =>
        windows && request.Mode != PackageUpdateMode.Package
            ? (request.Mode == PackageUpdateMode.Security ? Messages.Packages_Win_ModeSecurity : Messages.Packages_Win_ModeAll)
            : ModeLabel(request);

    private static string ModeLabel(GuestPackagesRequest request) =>
        PackageUpdateRules.ModeLabel(request.Mode, request.Package ?? (request.Packages.Count > 0 ? request.Packages[0] : null));

    /// <summary>
    ///     VM software read again at the end of the update (same reading as "Read again" on the page): the fixed vulnerability and the displayed
    ///     version follow without waiting for the scheduled reading. No effect on the job summary if the reading fails (services disabled on
    ///     the datacenter, agent not back yet): the next scheduled reading takes care of it.
    /// </summary>
    private async Task RereadSoftwareAsync(PackageRun run, CancellationToken ct)
    {
        try
        {
            await services.RefreshGuestAsync(run.Guest.DatacenterId, run.Guest.VmId, ct);
        }
        catch (Exception ex) when (ex is ApiException or InvalidOperationException or HttpRequestException or TimeoutException)
        {
            logger.LogInformation("Mise à jour de {Guest} ({VmId}) : logiciels non relus à la fin ({Message})", run.Guest.Name, run.Guest.VmId, ex.Message);
        }
    }

    // ------------------------------------------------------------------ automatic snapshot deletion

    /// <summary>
    ///     The snapshot has just been taken: its automatic deletion is recorded (planned time, identity of who launches, rights recomputed at
    ///     the set time). "Manual": nothing. No repeated effect (one row per VM and per job).
    /// </summary>
    private async Task PlanAutoDeleteAsync(PackageRun run, JobStepContext context, CancellationToken ct)
    {
        if (!run.SnapshotTaken || run.Snapshot is not { } name || run.Request.AutoDelete == SnapshotAutoDelete.Manual)
            return;
        await expiries.PlanAsync(context.JobId, run.Datacenter, run.Guest, name, run.Request.AutoDelete, run.Request.AutoDeleteHours, time.GetUtcNow(), run.User,
            run.Inputs, ct);
    }

    /// <summary>
    ///     Step of a VM: the automatic deletion is recorded as soon as the snapshot exists; if the step fails (update failed, Windows
    ///     agent lost, job cancelled), the planned deletion is abandoned and the snapshot kept for going back.
    /// </summary>
    private async Task<string?> GuardedAsync(PackageRun run, JobStepContext context, Func<Task<string?>> body)
    {
        if (run.Snapshot is null)
            return await body();
        try
        {
            await PlanAutoDeleteAsync(run, context, CancellationToken.None);
            return await body();
        }
        catch (Exception)
        {
            await KeepSnapshotAsync(run, context, SnapshotKeepReason.UpdateFailed);
            throw;
        }
    }

    private async Task KeepSnapshotAsync(PackageRun run, JobStepContext context, SnapshotKeepReason reason)
    {
        try
        {
            await expiries.KeepAsync(context.JobId, run.Guest.DatacenterId, run.Guest.VmId, reason, run.User, CancellationToken.None);
        }
        // The snapshot stays in place whatever happens here; the original error of the job must not be masked.
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Snapshot de {Vm} : suppression automatique non abandonnée ({Message})", run.Guest.VmId, ex.Message);
        }
    }

    /// <summary>"0 min": one more step, at the end of the job of a VM (after its restart if there is one); nothing for the other choices.</summary>
    private void AddAutoCheckStep(PackageRun run, List<JobStep> steps)
    {
        if (run.Snapshot is null || run.Request.AutoDelete != SnapshotAutoDelete.Now)
            return;
        steps.Add(new JobStep(SnapshotExpiryRules.AutoCheckStepLabel(run.Guest.Type == GuestType.Qemu, run.Guest.Name), async (context, token) =>
        {
            await CheckAndDeleteAsync(run, context, token);
            return null;
        })
        {
            Closing = true, TokenWrite = new TokenArmingWrite(TokenArmingRules.SnapshotDelete, run.Guest.VmId, null)
        });
    }

    /// <summary>
    ///     "0 min": the update is finished (and the VM restarted if needed); the snapshot is only deleted if the update installed
    ///     everything, no restart is still due and the QEMU agent answers a ping then runs a simple command. Otherwise it is kept
    ///     and the summary says why.
    /// </summary>
    private async Task CheckAndDeleteAsync(PackageRun run, JobStepContext context, CancellationToken ct)
    {
        if (run.Snapshot is null || run.Request.AutoDelete != SnapshotAutoDelete.Now || !run.SnapshotTaken)
            return;
        var row = await expiries.BeginAsync(context.JobId, run.Guest.DatacenterId, run.Guest.VmId, ct);
        if (row is null)
            return;
        await context.ReportAsync(Messages.Packages_Auto_Checking);
        var succeeded = run.Outcome is { Succeeded: true } && run.Warning is null;
        var rebootPending = run.Outcome is { RebootRequired: true, Rebooted: false };
        var qemu = run.Guest.Type == GuestType.Qemu;
        bool? pings = null, execWorks = null;
        if (succeeded && !rebootPending && qemu)
        {
            // VM restarted by the job: its agent takes a while to come back (bounded wait from the Settings); otherwise a single try.
            pings = await AgentPingsAsync(run, run.Outcome?.Rebooted == true, ct);
            if (pings == true)
                execWorks = await ProbeExecAsync(run, ct);
        }

        var reason = SnapshotExpiryRules.Decide(qemu, succeeded, rebootPending, pings, execWorks);
        if (reason != SnapshotKeepReason.None)
        {
            await expiries.KeepAsync(context.JobId, run.Guest.DatacenterId, run.Guest.VmId, reason, run.User, ct);
            context.Warn(SnapshotExpiryRules.KeptText(reason));
            return;
        }

        await PassGateAsync(run, ct);
        if (await expiries.DeleteAsync(row, run.User, ct, run.JobTitle is null ? null : context.JobId, run.JobTitle) == SnapshotAutoState.Failed)
            context.Warn(F(Messages.Packages_SnapshotKept));
        else
            await context.ReportAsync(F(Messages.Packages_Auto_Checked, run.Snapshot));
    }

    /// <summary>The QEMU agent answers a ping (POST agent/ping); with <paramref name="wait" />, up to the agent wait of the Settings.</summary>
    private async Task<bool> AgentPingsAsync(PackageRun run, bool wait, CancellationToken ct)
    {
        var limit = wait ? TimeSpan.FromMinutes(Math.Max(1, settings.GetInteger(PaquetsSettings.WindowsAgentWaitMinutes))) : TimeSpan.Zero;
        var pause = TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(TasksSettings.LogRefreshSeconds)));
        var started = time.GetUtcNow();
        while (true)
        {
            try
            {
                var context = await inventory.FindGuestAsync(run.Guest.DatacenterId, run.Guest.VmId, ct);
                await clients.CreateWriter(run.Datacenter, run.User).PostAsync($"{context.Path}/agent/ping", null, ct);
                return true;
            }
            catch (ApiException ex) when (ex.Code != ApiErrorCodes.DatacenterLocked)
            {
                logger.LogDebug("Snapshot « 0 min » : agent QEMU de {Vm} muet ({Message})", run.Guest.VmId, ex.Message);
            }

            if (time.GetUtcNow() - started >= limit)
                return false;
            await Task.Delay(pause, time, ct);
        }
    }

    /// <summary>
    ///     The agent's guest-exec still works: "pkg-status" of the update that just finished, read again through the SSH key (like all the
    ///     tracking, the Proxmox token does not have the VM.GuestAgent.Unrestricted right and refused a direct "agent/exec": 403, snapshot kept
    ///     wrongly). It runs a command inside the VM, returns and only reads past the end of the output: nothing changes.
    /// </summary>
    private async Task<bool> ProbeExecAsync(PackageRun run, CancellationToken ct)
    {
        try
        {
            if (run.RunId is not { } runId || PackageUpdateRules.StatusArgument(run.Guest.VmId, runId, 999_999_999) is not { } argument)
                return false;
            var node = (await inventory.FindGuestAsync(run.Guest.DatacenterId, run.Guest.VmId, ct)).Guest.Node;
            var status = await ssh.RunAsync(run.Datacenter, node, NodeSshCommand.PkgStatus, run.User, static _ => Task.CompletedTask, ct, argument);
            return status.Success;
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException or TaskCanceledException)
        {
            logger.LogDebug("Snapshot « 0 min » : commande simple de {Vm} en échec ({Message})", run.Guest.VmId, ex.Message);
            return false;
        }
    }

    private async Task<string?> SnapshotAsync(PackageRun run, string name, CancellationToken ct)
    {
        try
        {
            await PassGateAsync(run, ct);
            var result = await guests.CreateSnapshotAsync(run.Guest.DatacenterId, run.Guest.VmId,
                new SnapshotCreateRequest
                {
                    Name = name, Description = run.Guest.Type == GuestType.Lxc ? Messages.Packages_SnapshotDescriptionLxc : Messages.Packages_SnapshotDescription
                }, run.User, ct);
            // wilco's snapshot changes the config (section, digest): the next action judges the VM from it.
            OwnStep(run, result.Upid);
            return result.Upid;
        }
        catch (ApiException ex)
        {
            // Refused before starting (name already taken, VM not found): no Proxmox task nor entry on the VM;
            // the update is noted there as failed with its reason, so that the page (Tasks, "Its life") shows it like the Audit.
            await AuditRefusedAsync(run, ex.Message);
            throw;
        }
    }

    /// <summary>VM of the launch as read on demand (name included): the identity gate checks it again before each action.</summary>
    private static GuestTarget Shown(PackageRun run) => new() { DatacenterId = run.Guest.DatacenterId, VmId = run.Guest.VmId, Name = run.Guest.Name };

    /// <summary>Common identity gate right before each action on the VM (snapshot, command, restart, snapshot deletion): never skipped.</summary>
    private static Task PassGateAsync(PackageRun run, CancellationToken ct) =>
        (run.Gate ?? throw new InvalidOperationException("Porte d'identité absente : geste refusé")).PassAsync(Shown(run), ct);

    /// <summary>wilco step done on the VM (task, or null: command without a task): the gate resumes its baseline at the next pass.</summary>
    private static void OwnStep(PackageRun run, string? upid) => run.Gate?.Own(Shown(run), upid);

    /// <summary>One gate for all the launched VMs, confirmed now (markers read again, name read on demand).</summary>
    private async Task ConfirmRunsAsync(IReadOnlyList<PackageRun> runs, CancellationToken ct)
    {
        var gate = await guests.ConfirmShownAsync([.. runs.Select(Shown)], ct);
        foreach (var run in runs)
            run.Gate = gate;
    }

    // Failed "package update" entry on the VM, under the job number; the audit never masks the original refusal.
    private async Task AuditRefusedAsync(PackageRun run, string reason)
    {
        try
        {
            await audit.LogAsync(run.User, AuditActions.GuestPackages, AuditEntityTypes.FromGuest(run.Guest.Type), run.Guest.VmId.ToString(CultureInfo.InvariantCulture),
                new AuditContext { EntityName = run.Guest.Name, Datacenter = run.Datacenter, Success = false, Detail = Entities.Localization.AuditDetail.Verbatim(reason) });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Audit du refus de la mise à jour des paquets de {VmId} impossible", run.Guest.VmId);
        }
    }

    /// <summary>Snapshot failure said clearly when QEMU cannot find a disk (efidisk0 without OVMF, otherwise the named disk); null: task message kept.</summary>
    private static string? ExplainSnapshotFailure(string? message) => SnapshotQemuRules.MissingDrive(message) switch
    {
        null => null,
        "efidisk0" => Messages.Error_Snapshot_EfiWithoutOvmf,
        var drive => F(Messages.Error_Snapshot_DriveMissing, drive)
    };

    /// <summary>Restart requested by the "Restart at the end if needed" box: the badge of the page clears, the summary says so.</summary>
    private async Task<string?> RebootAsync(PackageRun run, JobStepContext context, CancellationToken ct)
    {
        await PassGateAsync(run, ct);
        var result = await guests.PowerAsync(run.Guest.DatacenterId, run.Guest.VmId, PowerAction.Reboot, run.User, ct);
        OwnStep(run, result.Upid);
        // The restart is only counted as done at the successful end of its task: lock taken or shutdown ignored, the badge stays and the summary
        // says so.
        if (result.Upid is { } upid && await tracker.WaitAsync(upid, ct) is var task && !PackageUpdateRules.RebootSucceeded(task.State))
            throw new InvalidOperationException(F(Messages.Packages_Reboot_Failed, task.ExitStatus ?? task.State.ToString()));
        // That task ends at the stop: the VM must also be seen running again.
        await guests.EnsureRestartedAsync(run.Guest.DatacenterId, run.Guest.VmId, null, ct);
        store.ClearReboot(run.Guest.DatacenterId, run.Guest.VmId);
        if (run.Outcome is { } outcome)
            store.RecordOutcome(context.JobId, run.Outcome = outcome with { Rebooted = true });
        return result.Upid;
    }

    /// <summary>
    ///     "pkg-update" (returns right away), then "pkg-status" at the log reread interval until the end: output added
    ///     to the step, progress "6 packages out of 10". Failed end: the reason (dpkg busy, unreachable repositories, code). The summary goes to
    ///     the store.
    /// </summary>
    private async Task UpdateAsync(PackageRun run, JobStepContext context, CancellationToken ct)
    {
        var guest = run.Guest;
        var runId = PackageUpdateRules.RunId(Guid.NewGuid());
        var argument = PackageUpdateRules.UpdateArgument(guest.VmId, run.Request.Mode, runId, run.Request.Packages)
                       ?? throw ApiException.Validation(F(Messages.Packages_Invalid, NodeSshRules.PackagesMax));
        run.RunId = runId;
        var (end, output, tool) = await FollowAsync(run, context, argument, runId, ct);
        run.End = end;
        run.Updated = PackageUpdateRules.Updated(output);
        var at = time.GetUtcNow();
        // No repository reached: apt returns 0 but nothing was done, it is a failure (never "OK, 0 package").
        var reposDown = end.Code == 0 && PackageUpdateRules.ReposUnreachable(output);
        // Windows Server out of support (end of extended updates): nothing delivered is not "up to date", the failure says so (never a false success).
        var outOfSupport = guest.Windows && PackageUpdateRules.WindowsEndOfSupport(guest.System) && (end.Code != 0 || run.Updated == 0);
        // Lock of the apt lists taken by another apt: nothing read again nor installed, it is a failure (never "OK, 0 package").
        var listsLocked = end.Code == 0 && !guest.Windows && PackageUpdateRules.ListsLocked(output);
        var succeeded = end.Code == 0 && !reposDown && !outOfSupport && !listsLocked;
        if (succeeded && end.RebootRequired)
            store.MarkReboot(guest.DatacenterId, guest.VmId, end.RebootReason, at);
        // A package or security update leaves the rest pending: the list is read again inside the VM, not emptied.
        if (succeeded && PackageUpdateRules.PendingAfterUpdate(guest.VmId, tool, run.Request.Mode, end, await ReadPendingAsync(run, ct)) is { } pending)
            store.RecordPending(guest.DatacenterId, pending, at);
        Record(run, context, succeeded, succeeded && end.RebootRequired, end.RebootReason);
        if (!succeeded)
        {
            // Lists refreshed by the update (and the archiving): the pending updates are read again, never "up to date" by default.
            if (await ReadPendingAsync(run, ct) is { } reread)
                store.RecordPending(guest.DatacenterId, reread, at);
            var reason = outOfSupport ? F(Messages.Packages_Failed_WindowsEndOfSupport, guest.System)
                : reposDown ? Messages.Packages_Failed_Repos : PackageUpdateRules.FailureReason(output, end.Code);
            // System out of support: it is the likely cause of a repository failure, said next.
            if (await OsEndedReasonAsync(guest.DatacenterId, guest.VmId, ct) is { } osReason)
                reason = $"{reason} {osReason}";
            throw new InvalidOperationException(run.SnapshotTaken ? $"{reason} {Messages.Packages_SnapshotKept}" : reason);
        }

        await context.ReportAsync(F(run.Updated == 1 ? Messages.Packages_UpdatedOne : Messages.Packages_UpdatedMany, run.Updated));
    }

    /// <summary>Pending updates read again inside the VM ("pkg-pending"); null if the reading fails.</summary>
    private async Task<PackagePendingRead?> ReadPendingAsync(PackageRun run, CancellationToken ct)
    {
        var node = (await inventory.FindGuestAsync(run.Guest.DatacenterId, run.Guest.VmId, ct)).Guest.Node;
        var read = await ssh.RunAsync(run.Datacenter, node, NodeSshCommand.PkgPending, run.User, static _ => Task.CompletedTask, ct,
            run.Guest.VmId.ToString(CultureInfo.InvariantCulture));
        return read.Success && PackageUpdateRules.ParsePending(read.Output, [run.Guest.VmId]) is [var mine, ..] ? mine : null;
    }

    /// <summary>Summary of a VM for the operation page (reboot required, snapshot kept, warning), rewritten at each step.</summary>
    private void Record(PackageRun run, JobStepContext context, bool succeeded, bool rebootRequired, string? reason)
    {
        var guest = run.Guest;
        store.RecordOutcome(context.JobId, run.Outcome = new GuestPackagesOutcomeDto
        {
            DatacenterId = guest.DatacenterId, VmId = guest.VmId, Name = guest.Name, Type = guest.Type, Succeeded = succeeded, Updated = run.Updated,
            RebootRequired = rebootRequired, RebootReason = reason, Rebooted = run.Outcome?.Rebooted ?? false,
            Snapshot = run.SnapshotTaken ? run.Snapshot : null, Warning = run.Warning, Reboots = run.Reboots, Windows = guest.Windows,
            AgentLost = run.AgentLost, AgentWaitMinutes = run.AgentWaitMinutes, Identity = run.Gate?.Confirmed(Shown(run)) ?? run.Outcome?.Identity
        });
    }

    /// <summary>
    ///     "pkg-update" (returns right away), then "pkg-status" at the log reread interval until the end: output added
    ///     to the step, progress "6 packages out of 10". Returns the end, the whole output and the tool (apt, dnf, windows).
    /// </summary>
    private async Task<(PackageRunEnd End, List<string> Output, string Tool)> FollowAsync(PackageRun run, JobStepContext context, string argument, string runId,
        CancellationToken ct, NodeSshCommand command = NodeSshCommand.PkgUpdate, string? auditDetails = null)
    {
        // Identity gate right before the command run inside the VM (update, Windows pass, distribution upgrade); once the command is finished,
        // wilco did it itself: the next action (restart, snapshot deletion) judges the VM from it.
        await PassGateAsync(run, ct);
        var followed = await FollowCoreAsync(run, context, argument, runId, command, auditDetails, ct);
        OwnStep(run, null);
        return followed;
    }

    private async Task<(PackageRunEnd End, List<string> Output, string Tool)> FollowCoreAsync(PackageRun run, JobStepContext context, string argument,
        string runId, NodeSshCommand command, string? auditDetails, CancellationToken ct)
    {
        var guest = run.Guest;
        var mode = ModeLabel(run.Request, guest.Windows);
        // A single VM: the mode is already in the step title; in bulk, it opens the VM's message.
        string Said(string message) => run.Bulk ? $"{mode} · {message}" : message;
        var node = (await inventory.FindGuestAsync(guest.DatacenterId, guest.VmId, ct)).Guest.Node;
        await context.ReportAsync(Said(Messages.Packages_Starting));
        var started = await ssh.RunAsync(run.Datacenter, node, command, run.User, static _ => Task.CompletedTask, ct, argument,
            auditDetails: auditDetails ?? F(Messages.Packages_Audit, guest.Name, guest.VmId, mode, run.Snapshot ?? Messages.Packages_Audit_NoSnapshot),
            auditGuest: new NodeSshAuditGuest(guest.VmId, guest.Name, guest.Type, run.BarId));
        // Audit entry written on the VM with the bar: its outcome follows the end of the update.
        run.LaunchAudited = run.BarId is not null;
        var tool = started.Success ? PackageUpdateRules.Started(started.Output) : null;
        if (tool is null)
        {
            // Script codes (125, 124, 3) translated, its error output attached (the exact message of qm); the help link next to it.
            var (message, help) = started.Success
                ? (started.Tail ?? Messages.Packages_NotStarted, false)
                : PackageUpdateRules.CommandFailure(started.ExitCode, started.Stderr, started.Error);
            if (help)
                await context.LinkAsync(HelpLink);
            throw new InvalidOperationException(message);
        }

        await context.AppendOutputAsync([F(Messages.Packages_Output_Head, guest.Type == GuestType.Lxc ? "pct exec" : "qm guest exec", guest.VmId,
            NodeSshRules.Wire(command, argument), NodeSshRules.ScriptVersionText)]);

        var output = new List<string>();
        var position = 0;
        // First of the reads failed in a row: node or tunnel cut, QEMU agent restarting during its own update.
        DateTimeOffset? cutSince = null;
        var pause = TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(TasksSettings.LogRefreshSeconds)));
        PackageRunEnd? end = null;
        while (end is null)
        {
            await Task.Delay(pause, time, ct);
            var status = await ReadStatusAsync(run, node, PackageUpdateRules.StatusArgument(guest.VmId, runId, position), ct);
            if (!status.Success)
            {
                // QEMU agent restarting (its own update), VM migrated: read again on the next round, on its current node. Windows VM agent
                // busy ("agent busy"): pending, not a failure.
                var allowed = TimeSpan.FromMinutes(Math.Max(1, settings.GetInteger(PaquetsSettings.FollowCutMinutes)));
                if (!PackageUpdateRules.AgentBusy(status.Stderr) && time.GetUtcNow() - (cutSince ??= time.GetUtcNow()) >= allowed)
                {
                    var (message, help) = PackageUpdateRules.CommandFailure(status.ExitCode, status.Stderr, status.Error);
                    if (help)
                        await context.LinkAsync(HelpLink);
                    throw new InvalidOperationException(F(Messages.Packages_StatusLost, (int)allowed.TotalMinutes, message));
                }

                node = await CurrentNodeAsync(guest, node, ct);
                continue;
            }

            cutSince = null;
            var chunk = PackageUpdateRules.ParseStatus(status.Output, position);
            position = chunk.Position;
            if (chunk.Output.Count > 0)
            {
                output.AddRange(chunk.Output);
                await context.AppendOutputAsync(chunk.Output);
                var progress = PackageUpdateRules.Progress(output);
                // Bar of the VM page: packages done out of the announced total (same measure as the step message).
                if (run.BarId is { } barId)
                    await tracker.ReportLocalAsync(barId, progress.Done, progress.Total);
                if (progress.Total is { } total and > 0)
                    await context.ReportAsync(Said(F(guest.Windows ? Messages.Packages_Win_Progress : Messages.Packages_Progress, progress.Done, total)));
            }

            end = chunk.End;
        }

        return (end, output, tool);
    }

    /// <summary>Reads the output of the update; a datacenter that does not answer (node, tunnel) is a failed read, like an error of the script.</summary>
    private async Task<NodeSshRun> ReadStatusAsync(PackageRun run, string node, string? argument, CancellationToken ct)
    {
        try
        {
            return await ssh.RunAsync(run.Datacenter, node, NodeSshCommand.PkgStatus, run.User, static _ => Task.CompletedTask, ct, argument);
        }
        catch (ApiException ex) when (ex.Code == ApiErrorCodes.ProxmoxUnreachable)
        {
            return new NodeSshRun(false, ex.Message, null, "", false, ex.Text);
        }
    }

    /// <summary>Node where the VM is now; the last known one while the inventory cannot be read.</summary>
    private async Task<string> CurrentNodeAsync(GuestPackagesGuestDto guest, string known, CancellationToken ct)
    {
        try
        {
            return (await inventory.FindGuestAsync(guest.DatacenterId, guest.VmId, ct)).Guest.Node;
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Nœud de {Guest} ({VmId}) non relu pendant sa mise à jour : {Reason}", guest.Name, guest.VmId, ex.Message);
            return known;
        }
    }

    /// <summary>A VM of a launch: its request, then what the update said about it (end, packages, snapshot taken, restarted).</summary>
    private sealed class PackageRun(DatacenterRecord datacenter, GuestPackagesGuestDto guest, GuestPackagesRequest request, AppUser user)
    {
        public DatacenterRecord Datacenter { get; } = datacenter;
        public GuestPackagesGuestDto Guest { get; } = guest;
        public GuestPackagesRequest Request { get; } = request;
        public AppUser User { get; } = user;
        public string? Snapshot { get; set; }

        /// <summary>Identity gate of the operation (<see cref="IGuestOperationsService.ConfirmShownAsync" />), passed before each action on the VM.</summary>
        public IGuestGate? Gate { get; set; }

        /// <summary>Local "Update" bar opened for this VM (its progress is reported there); null outside the update.</summary>
        public string? BarId { get; set; }

        /// <summary>Title of the job of a single VM: its banner bars (snapshot, update, deletion) are grouped under it; null for a bulk update.</summary>
        public string? JobTitle { get; set; }

        /// <summary>Identifier of the update run inside the VM (read again by "pkg-status" afterwards: the agent still executes).</summary>
        public string? RunId { get; set; }

        /// <summary>Launch traced in the audit with the update bar (its outcome is reported there at the end).</summary>
        public bool LaunchAudited { get; set; }

        /// <summary>Rights of who launches, kept with the automatic deletion of the snapshot (recomputed at the set time).</summary>
        public AccessInputs? Inputs { get; init; }

        /// <summary>A VM of a launch of several: everything in one step, the mode at the head of its messages.</summary>
        public bool Bulk { get; init; }

        public bool SnapshotTaken { get; set; }

        /// <summary>Major release upgrade: the rule followed; null for a package update.</summary>
        public DistUpgradeRule? Dist { get; init; }

        /// <summary>Version upgrade: third-party repositories accepted for the target version.</summary>
        public IReadOnlyList<string> Keep { get; init; } = [];

        /// <summary>Release upgrade: systemd units failed before (the check afterwards accepts no more).</summary>
        public int? FailedBefore { get; set; }
        public GuestPackagesOutcomeDto? Outcome { get; set; }
        public PackageRunEnd? End { get; set; }
        public int Updated { get; set; }

        /// <summary>To look at despite the success (failed KBs), null otherwise.</summary>
        public string? Warning { get; set; }

        /// <summary>Windows VM: restarts done, restart still requested (and by which KB), end of the total duration allowed.</summary>
        public int Reboots { get; set; }

        public bool NeedsReboot { get; set; }
        public DateTimeOffset Deadline { get; set; } = DateTimeOffset.MaxValue;

        /// <summary>Windows VM: restart after which the QEMU agent did not come back in time, and the exceeded wait (minutes).</summary>
        public int? AgentLost { get; set; }

        public int AgentWaitMinutes { get; set; }
    }
}
