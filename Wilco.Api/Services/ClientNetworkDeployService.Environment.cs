using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     "Compose an environment", Machines, Applications and Monitoring steps: the machines (configured S / M / L) go as
///     values to the OpenTofu module with the network, then each checked application package is installed by the generic Ansible playbook of
///     Semaphore (address, checksum and command from its page, never a typed command), the checksum checked again just before; finally the
///     Gatus probes
///     are created and the client's page activated. Each step is recorded, success and failure.
/// </summary>
internal sealed partial class ClientNetworkDeployService
{
    private const string SecretAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";

    /// <summary>Interval (s) and failures before alert of the probes set by the deployment, checked at plan time as at creation.</summary>
    private const int ProbeInterval = 60;

    private const int ProbeAlertAfter = 3;

    private IReadOnlyList<ClientMachineSizeDto> Sizes() =>
    [
        ClientMachineRules.ParseSize(ClientMachineSize.S, settings.GetText(ClientsSettings.MachineSizeS)),
        ClientMachineRules.ParseSize(ClientMachineSize.M, settings.GetText(ClientsSettings.MachineSizeM)),
        ClientMachineRules.ParseSize(ClientMachineSize.L, settings.GetText(ClientsSettings.MachineSizeL))
    ];

    /// <summary>The network plan completed: machines, installations (page command filled in, secrets masked) and probes; 400 otherwise.</summary>
    private async Task<ClientNetworkDeployPlanDto> EnvironmentAsync(ClientNetworkDeployPlanDto plan, ClientNetworkDeployRequest request, CancellationToken ct)
    {
        if (ClientMachineRules.Validate(request.Machines) is { } invalid)
            throw ApiException.Validation(invalid);
        // Compose (monitoring answered): at least one machine; the network alone (without monitoring) stays allowed.
        if (request.Monitoring is not null && ClientMachineRules.Required(request.Machines) is { } none)
            throw ApiException.Validation(none);
        if (ClientMachineRules.SiteError(request.Monitoring?.SiteUrl) is { } badSite)
            throw ApiException.Validation(badSite);
        if ((ClientMachineRules.MailError(request.Monitoring?.MailTo) ?? ClientMachineRules.ResourcesError(request.Monitoring) ?? ClientMachineRules.BackupError(request.Backups)) is { } bad)
            throw ApiException.Validation(bad);
        var storage = settings.GetText(ClientsSettings.BackupStorage).Trim();
        if (request.Backups is not null && storage.Length == 0)
            throw ApiException.Validation(Messages.ClientEnv_Backup_NoStorage);
        var machines = ClientMachineRules.Machines(settings.ClientNetwork(), plan.Cc, request.Machines, Sizes());
        var known = request.Applications.Count == 0 ? [] : await packages.GetAllAsync(ct);
        // The same pair (machine, package) twice: both steps would read the answers of the first.
        if (AppPackageRules.DuplicateChoice(request.Applications) is { } duplicate)
            throw ApiException.Validation(F(Messages.AppPackage_DuplicateChoice, duplicate.Machine, duplicate.PackageId));
        var applications = new List<ClientAppPlanDto>();
        var ports = new List<(string Machine, int Port)>();
        foreach (var choice in request.Applications)
        {
            var machine = machines.FirstOrDefault(m => m.Name == choice.Machine) ?? throw ApiException.Validation(F(Messages.AppPackage_UnknownMachine, choice.Machine));
            var package = known.FirstOrDefault(p => p.Id == choice.PackageId) ?? throw ApiException.Validation(Messages.AppPackage_NotFound);
            if (package.Withdrawn)
                throw ApiException.Validation(F(Messages.AppPackage_Withdrawn, package.Manifest.Name, package.Manifest.Version));
            if (AppPackageRules.UrlError(package.Url) is { } badUrl)
                throw ApiException.Validation(badUrl);
            if (!AppPackageRules.Fits(package.Manifest, machine.System))
                throw ApiException.Validation(F(Messages.AppPackage_NotForSystem, package.Manifest.Name, ClientMachineRules.SystemLabel(machine.System)));
            var command = AppPackageRules.Render(package.Manifest, choice.Values, machine, out var error) ?? throw ApiException.Validation(error ?? "?");
            applications.Add(new ClientAppPlanDto(machine.Name, package.Id, package.Manifest.Name, package.Manifest.Version, command.Shown));
            if (package.Manifest.Port is { } port)
                ports.Add((machine.Name, port));
        }

        // Safety net: the plan never promises a probe or a "Notify" that the last step would refuse, with all the rest done.
        var probes = ClientMachineRules.Probes(machines, ports, request.Monitoring);
        foreach (var probe in probes)
        {
            if (ProbeValidator.Probe(new ProbeRequest
                {
                    ClientCode = plan.Code, Name = probe.Name, Type = probe.Type, Target = probe.Target, Conditions = ClientMachineRules.ProbeConditions(probe.Type),
                    IntervalSeconds = ProbeInterval, AlertAfterFailures = ProbeAlertAfter
                }) is { } badProbe)
                throw ApiException.Validation(badProbe);
        }

        var alerts = ClientMachineRules.Alerts(plan.Code, request.Monitoring);
        if (alerts is not null && ProbeValidator.Alerts(alerts) is { } badAlerts)
            throw ApiException.Validation(badAlerts);

        return plan with
        {
            Machines = machines, Applications = applications, Probes = probes,
            Backup = ClientMachineRules.BackupPlan(request.Backups, storage, BackupTime(), (int)settings.GetInteger(ClientsSettings.BackupKeepDays), plan.Pool),
            SnapshotBeforeInstall = request.SnapshotBeforeInstall && applications.Count > 0,
            Alerts = alerts
        };
    }

    /// <summary>Time of the configured backup; unreadable: 02:00.</summary>
    private string BackupTime() =>
        ClientMachineRules.BackupError(new ClientBackupRequest { Time = settings.GetText(ClientsSettings.BackupTime) }) is null ? settings.GetText(ClientsSettings.BackupTime).Trim() : "02:00";

    /// <summary>After the network and the machines: one installation per checked package, then the probes and the page.</summary>
    private IEnumerable<JobStep> EnvironmentSteps(NetworkRun run)
    {
        foreach (var app in run.Plan.Applications)
        {
            var choice = run.Choices.First(c => c.Machine == app.Machine && c.PackageId == app.PackageId);
            yield return new JobStep(F(Messages.ClientEnv_Step_Install, app.Machine, app.Package, app.Version), (context, token) => InstallStepAsync(run, app, choice, context, token))
            {
                Guard = true, NoReplay = true
            };
        }

        if (run.Plan.Backup is { } backup)
            yield return new JobStep(Messages.ClientEnv_Step_Backups, (context, token) => BackupStepAsync(run, backup, context, token)) { Guard = true, NoReplay = true };

        yield return new JobStep(Messages.ClientEnv_Step_Probes, (context, token) => ProbesStepAsync(run, context, token)) { Guard = true, NoReplay = true };
    }

    /// <summary>The template of the packages playbook, otherwise why it is missing (Semaphore not set up, template not found).</summary>
    private async Task<string?> PackageLauncherProblemAsync(CancellationToken ct)
    {
        if (!await semaphore.IsConfiguredAsync(ct))
            return F(Messages.ClientNetwork_Launcher_NotConfigured, "Semaphore");
        var name = settings.GetText(ClientsSettings.PackageSemaphoreTemplate).Trim();
        if (name.Length == 0)
            return F(Messages.ClientSettings_NotSet, ClientsSettings.PackageSemaphoreTemplate.Label);
        try
        {
            return await SemaphoreTemplateAsync(name, ct) is null ? F(Messages.ClientNetwork_Launcher_NoTemplate, name, ClientsSettings.PackageSemaphoreTemplate.Key) : null;
        }
        catch (ApiException ex)
        {
            return ex.Message;
        }
    }

    /// <summary>
    ///     Installs a package on a machine: checksum checked again (different: package removed, step failed), page command filled in,
    ///     secrets drawn at random and passed as a secret variable, Semaphore task tracked; installation kept (secrets encrypted) and recorded.
    /// </summary>
    private async Task<string?> InstallStepAsync(NetworkRun run, ClientAppPlanDto app, ClientAppChoice choice, JobStepContext context, CancellationToken ct)
    {
        var machine = run.Plan.Machines.First(m => m.Name == app.Machine);
        AppPackageDto? package = null;
        Dictionary<string, string> secrets = [];
        (int VmId, string Name, string Snapshot)? kept = null;
        ClientAppInstallRow? row = null;
        try
        {
            package = await packages.EnsureIntactAsync(app.PackageId, run.User, ct);
            if (run.Plan.SnapshotBeforeInstall)
                kept = await SnapshotBeforeInstallAsync(run, machine, context, ct);
            var command = AppPackageRules.Render(package.Manifest, choice.Values, machine, out var invalid) ?? throw ApiException.Validation(invalid ?? "?");
            secrets = command.Secrets.ToDictionary(name => name, _ => RandomNumberGenerator.GetString(SecretAlphabet, 24), StringComparer.Ordinal);
            var name = settings.GetText(ClientsSettings.PackageSemaphoreTemplate).Trim();
            if (name.Length == 0)
                throw ApiException.Validation(F(Messages.ClientSettings_NotSet, ClientsSettings.PackageSemaphoreTemplate.Label));
            var (project, template) = await SemaphoreTemplateAsync(name, ct)
                                      ?? throw ApiException.Validation(F(Messages.ClientNetwork_Launcher_NoTemplate, name, ClientsSettings.PackageSemaphoreTemplate.Key));
            var variables = new JsonObject
            {
                ["client_code"] = run.Plan.Code, ["target_host"] = machine.Name, ["target_address"] = machine.Address,
                ["target_windows"] = ClientMachineRules.IsWindows(machine.System), ["package_url"] = package.Url, ["package_sha256"] = package.Sha256,
                ["package_command"] = command.Command
            };
            var secretJson = secrets.Count == 0 ? null : new JsonObject { ["package_secrets"] = JsonSerializer.SerializeToNode(secrets) }.ToJsonString();
            // Kept before the launch: once the task has started, the secrets drawn may already be in place on the machine, whatever follows.
            row = await RecordInstallAsync(run, app, package, secrets, false, Messages.ClientEnv_InstallLaunched);
            var launched = time.GetUtcNow();
            SemaphoreTaskDto? task;
            try
            {
                task = await semaphore.StartTaskAsync(project, template.Id, null, variables.ToJsonString(), ct, secretJson);
            }
            catch (SemaphoreLaunchUnknownException ex)
            {
                task = await FindLaunchedAsync(project, template.Id, launched,
                           t => IsForClient(t, run) && string.Equals(ClientRules.Variable(t.ExtraVarsJson, "target_host"), machine.Name, StringComparison.OrdinalIgnoreCase), ct)
                       ?? throw ApiException.ConnectorUnavailable(F(Messages.ClientEnv_InstallUnknown, ex.Message));
            }

            while (!Finished(task.Status))
            {
                await PauseAsync(ct);
                var id = task.Id;
                try
                {
                    task = await ReadLauncherAsync(() => semaphore.GetTaskAsync(project, id, ct), ct);
                }
                catch (Exception ex) when (IsUnread(ex))
                {
                    throw ApiException.ConnectorUnavailable(F(Messages.ClientEnv_InstallUnknown, ex.Message));
                }
            }

            if (task.Status != SemaphoreTaskStatus.Success)
                throw ApiException.Conflict(F(Messages.ClientNetwork_Run_Failed, $"Semaphore {task.Id}", task.Message ?? task.Status.ToString()));
            var done = F(Messages.ClientEnv_Installed, app.Package, app.Version, machine.Name, task.Id);
            await CloseInstallAsync(row, true, done);
            if (kept is { } snapshot)
                done += " " + await RemoveInstallSnapshotAsync(run, snapshot, ct);
            await audit.LogAsync(run.User, AuditActions.ClientAppInstall, AuditEntityTypes.Client, run.Plan.Code, new AuditContext
            {
                EntityName = run.Plan.Name, Datacenter = run.Datacenter,
                Detail = AuditDetail.Of(nameof(Messages.AuditText_ClientApp_Installed), app.Package, app.Version, machine.Name, run.Plan.Name, package.Sha256)
            });
            await context.ReportAsync(done);
            return null;
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException)
        {
            if (kept is { } snapshot)
                await context.ReportAsync(F(Messages.ClientEnv_SnapshotKept, snapshot.Snapshot, snapshot.Name));
            if (row is null)
                await RecordInstallAsync(run, app, package, secrets, false, ex.Message);
            else
                await CloseInstallAsync(row, false, ex.Message);
            await audit.LogAsync(run.User, AuditActions.ClientAppInstall, AuditEntityTypes.Client, run.Plan.Code, new AuditContext
            {
                EntityName = run.Plan.Name, Datacenter = run.Datacenter, Success = false,
                Detail = AuditDetail.Of(nameof(Messages.AuditText_ClientApp_Failed), app.Package, app.Version, machine.Name, run.Plan.Name, ex.Message)
            });
            throw;
        }
    }

    /// <summary>
    ///     "Snapshot before each installation": the machine found by its name in the client's pool, inventory read again, snapshot taken by the VM
    ///     service (arming veto, audit, task tracked); impossible (VM not found, task failed): the installation is not launched.
    /// </summary>
    private async Task<(int VmId, string Name, string Snapshot)> SnapshotBeforeInstallAsync(NetworkRun run, ClientMachinePlanDto machine, JobStepContext context,
        CancellationToken ct)
    {
        inventory.Invalidate(run.Datacenter.Id);
        // Never a machine of the same name outside the client's pool: it is someone else's.
        var guest = (await inventory.GetGuestsAsync(run.Datacenter, ct))
                    .FirstOrDefault(g => !g.IsTemplate && g.Pool == run.Plan.Pool && string.Equals(g.Name, machine.Name, StringComparison.OrdinalIgnoreCase))
                    ?? throw ApiException.Conflict(F(Messages.ClientEnv_SnapshotNoVm, machine.Name));
        var name = ClientMachineRules.InstallSnapshotName(time.GetLocalNow());
        var started = await guestOps.CreateSnapshotAsync(run.Datacenter.Id, guest.VmId,
            new SnapshotCreateRequest { Name = name, Description = F(Messages.ClientEnv_SnapshotDescription, run.Plan.Name) }, run.User, ct);
        if (started.Upid is { } upid && (await tracker.WaitAsync(upid, ct)).State is not (TaskState.Ok or TaskState.Warning))
            throw ApiException.Conflict(F(Messages.ClientEnv_SnapshotFailed, name, guest.Name));
        await context.ReportAsync(F(Messages.ClientEnv_SnapshotTaken, name, guest.Name));
        return (guest.VmId, guest.Name, name);
    }

    /// <summary>Successful installation: the snapshot taken before is removed; a failed removal is reported, the installation stays
    /// successful.</summary>
    private async Task<string> RemoveInstallSnapshotAsync(NetworkRun run, (int VmId, string Name, string Snapshot) kept, CancellationToken ct)
    {
        try
        {
            var removed = await guestOps.DeleteSnapshotAsync(run.Datacenter.Id, kept.VmId, kept.Snapshot, kept.Name, run.User, ct);
            if (removed.Upid is { } upid && (await tracker.WaitAsync(upid, ct)).State is not (TaskState.Ok or TaskState.Warning))
                throw ApiException.Conflict(F(Messages.ClientEnv_SnapshotKept, kept.Snapshot, kept.Name));
            return F(Messages.ClientEnv_SnapshotRemoved, kept.Snapshot, kept.Name);
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException)
        {
            logger.LogWarning("Snapshot {Snapshot} de {Vm} non retiré après l'installation : {Message}", kept.Snapshot, kept.Name, ex.Message);
            return F(Messages.ClientEnv_SnapshotKept, kept.Snapshot, kept.Name);
        }
    }

    private async Task<ClientAppInstallRow> RecordInstallAsync(NetworkRun run, ClientAppPlanDto app, AppPackageDto? package, IReadOnlyDictionary<string, string> secrets, bool success,
        string message)
    {
        await using var db = await contexts.CreateDbContextAsync(CancellationToken.None);
        var row = new ClientAppInstallRow
        {
            ClientCode = run.Plan.Code, Machine = app.Machine, PackageId = app.PackageId, Package = app.Package, Version = app.Version, Sha256 = package?.Sha256 ?? "",
            Secrets = secrets.Count == 0 ? null : encryption.Encrypt(JsonSerializer.Serialize(secrets)), Success = success,
            Message = Kept(message), By = run.User.Email, At = time.GetUtcNow()
        };
        db.ClientAppInstalls.Add(row);
        await db.SaveChangesAsync(CancellationToken.None);
        return row;
    }

    /// <summary>Outcome written on the installation kept before its launch.</summary>
    private async Task CloseInstallAsync(ClientAppInstallRow row, bool success, string message)
    {
        await using var db = await contexts.CreateDbContextAsync(CancellationToken.None);
        var (kept, now) = (Kept(message), time.GetUtcNow());
        await db.ClientAppInstalls.Where(r => r.Id == row.Id)
            .ExecuteUpdateAsync(u => u.SetProperty(r => r.Success, success).SetProperty(r => r.Message, kept).SetProperty(r => r.At, now), CancellationToken.None);
    }

    private static string Kept(string message) => message.Length > 2000 ? message[..2000] : message;

    /// <summary>Gatus probes of the plan (alert after 3 failures), client alerts (Teams, mail), then the client's page activated.</summary>
    /// <summary>The scheduled backup of the client's pool: by the datacenter's backup service (arming veto, audit).</summary>
    private async Task<string?> BackupStepAsync(NetworkRun run, ClientBackupPlanDto backup, JobStepContext context, CancellationToken ct)
    {
        var job = ClientMachineRules.BackupJob(run.Plan.Code, run.Plan.Name, backup);
        await clusterConfig.SaveBackupJobAsync(run.Datacenter.Id, null, job, run.User, ct);
        await context.ReportAsync(F(Messages.ClientEnv_BackupsDone, job.Id, backup.Time, backup.KeepDays, backup.Storage));
        return null;
    }

    private async Task<string?> ProbesStepAsync(NetworkRun run, JobStepContext context, CancellationToken ct)
    {
        foreach (var probe in run.Plan.Probes)
        {
            var added = await sondes.AddAsync(new ProbeRequest
            {
                ClientCode = run.Plan.Code, Name = probe.Name, Type = probe.Type, Target = probe.Target, Conditions = ClientMachineRules.ProbeConditions(probe.Type),
                IntervalSeconds = ProbeInterval, AlertAfterFailures = ProbeAlertAfter
            }, run.User, ct);
            // Resources: the heartbeat comes from a metrics agent not installed yet, the probe waits paused (otherwise it would alert for no reason).
            if (probe.Type == ProbeType.External)
                await sondes.SetPausedAsync(added.Id, true, run.User, ct);
        }

        if (ClientMachineRules.Alerts(run.Plan.Code, run.Monitoring) is { } alerts)
            await sondes.SetAlertsAsync(alerts, run.User, ct);

        await registry.ActivateDeployedAsync(run.Plan.Code, run.User.Email, CancellationToken.None);
        await audit.LogAsync(run.User, AuditActions.ClientProbesCreate, AuditEntityTypes.Client, run.Plan.Code, new AuditContext
        {
            EntityName = run.Plan.Name, Datacenter = run.Datacenter,
            Detail = AuditDetail.Of(nameof(Messages.AuditText_ClientProbes_Created), run.Plan.Name, run.Plan.Probes.Count)
        });
        await context.ReportAsync(F(Messages.ClientEnv_ProbesDone, run.Plan.Probes.Count));
        return null;
    }

}
