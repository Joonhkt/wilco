using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     Cluster configuration from a datacenter's page: HA groups (PVE 8) or node affinity rules (PVE 9), scheduled
///     backups, datacenter options (migration, bandwidth limits). Every write goes through the arming veto and is audited (success and failure).
/// </summary>
public interface IClusterConfigService
{
    /// <summary>HA groups (PVE 8) or rules (PVE 9) and resources.</summary>
    Task<HaRulesDto> GetHaAsync(string datacenterId, CancellationToken ct);

    /// <summary>Creates (<paramref name="name" /> null) or edits an HA group or rule; returns the state read again.</summary>
    Task<HaRulesDto> SaveHaAsync(string datacenterId, string? name, HaRuleRequest request, AppUser user, CancellationToken ct);

    /// <summary>Deletes an HA group or rule, its name typed again (<paramref name="confirm" />); returns the state read again.</summary>
    Task<HaRulesDto> DeleteHaAsync(string datacenterId, string name, string? confirm, AppUser user, CancellationToken ct);

    /// <summary>Scheduled backups, backup storages and offered pools.</summary>
    Task<BackupJobsDto> GetBackupJobsAsync(string datacenterId, CancellationToken ct);

    /// <summary>Creates (<paramref name="id" /> null) or edits a scheduled backup; returns the list read again.</summary>
    Task<BackupJobsDto> SaveBackupJobAsync(string datacenterId, string? id, BackupJobRequest request, AppUser user, CancellationToken ct);

    /// <summary>Deletes a scheduled backup, its identifier typed again; returns the list read again.</summary>
    Task<BackupJobsDto> DeleteBackupJobAsync(string datacenterId, string id, string? confirm, AppUser user, CancellationToken ct);

    /// <summary>Runs the scheduled backup right away: one vzdump per node with its settings and VMs; audited, success and failure.</summary>
    Task<BackupJobsDto> RunBackupJobAsync(string datacenterId, string id, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Planner: enables, disables, changes the storage, schedule or comment of backups of the datacenter. Everything is checked
    ///     before the first write; each one goes through the arming veto and is audited as a change.
    /// </summary>
    Task<BackupJobsDto> ChangeBackupJobsAsync(string datacenterId, BackupJobsChangeRequest change, AppUser user, CancellationToken ct);

    /// <summary>Migration (type, network), bandwidth limits, and networks present on all online nodes.</summary>
    Task<ClusterOptionsDto> GetOptionsAsync(string datacenterId, CancellationToken ct);

    /// <summary>Only the values of the options (one call to Proxmox, without the nodes' network): repeated readings by Health.</summary>
    Task<ClusterOptionsValues> GetOptionValuesAsync(string datacenterId, CancellationToken ct);

    /// <summary>Writes the options; a migration network absent from an online node is refused.</summary>
    Task<ClusterOptionsDto> SaveOptionsAsync(string datacenterId, ClusterOptionsRequest request, AppUser user, CancellationToken ct);
}

internal sealed class ClusterConfigService(
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    IAuditService audit,
    IBackupPlannerInvalidation planner,
    IPbsServerRepository pbsServers,
    HealthAfterChange health,
    ISettingsService settings,
    PrunedBackups pruned,
    ILogger<ClusterConfigService> logger) : IClusterConfigService
{
    // ------------------------------------------------------------------ HA

    public async Task<HaRulesDto> GetHaAsync(string datacenterId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        return (await ReadHaAsync(clients.CreateReader(datacenter), ct)).Dto;
    }

    public async Task<HaRulesDto> SaveHaAsync(string datacenterId, string? name, HaRuleRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var state = await ReadHaAsync(clients.CreateReader(datacenter), ct);
        var isCreate = name is null;
        request = request with { Name = (name ?? request.Name).Trim() };
        // The type of a rule no longer changes after creation (PVE 9), "together / apart" direction included: refused, as on screen.
        if (!isCreate && state.Dto.UsesRules && state.Dto.Placements.FirstOrDefault(p => p.Name == request.Name) is { } read
            && HaResourceAffinityRules.TypeChange(read, request) is { } locked)
            throw ApiException.Validation(locked);
        var nodeList = await inventory.GetNodesAsync(datacenter, ct);
        var nodes = nodeList.Select(n => n.Name).ToList();
        if (ProxmoxValidator.HaRule(request, state.Dto.UsesRules, nodes) is { } invalid)
            throw ApiException.Validation(invalid);
        if (HaResourceAffinityRules.Problem(request, state.Dto.Placements, nodeList.Count(n => n.Online), sid => sid) is not null)
        {
            // Refusal stated with the VM names, like the window ("db-demo1 (213)"), not "vm:213": the inventory is only read for a refusal.
            var names = (await inventory.GetGuestsAsync(datacenter, ct)).GroupBy(g => g.VmId).ToDictionary(g => g.Key, g => g.First().Name);
            throw ApiException.InvalidState(HaResourceAffinityRules.Problem(request, state.Dto.Placements, nodeList.Count(n => n.Online), sid =>
                sid.Split(':') is [_, var id] && int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var vmId) && names.TryGetValue(vmId, out var name)
                    ? $"{name} ({vmId})"
                    : sid)!);
        }
        var exists = state.Dto.Placements.Any(p => p.Name == request.Name);
        if (isCreate && state.Dto.Placements.Any(p => p.Name == request.Name))
            throw ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.ClusterConfig_Exists, request.Name));
        if (!isCreate && !exists)
            throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.ClusterConfig_HaNotFound, request.Name));
        if (state.Dto.UsesRules && request.Resources.FirstOrDefault(r => !state.Failback.ContainsKey(r)) is { } unknown)
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.ClusterConfig_HaUnknownResource, unknown));

        var form = state.Dto.UsesRules ? ClusterConfigParsers.HaRuleForm(request, isCreate) : ClusterConfigParsers.HaGroupForm(request, isCreate);
        var path = state.Dto.UsesRules ? "cluster/ha/rules" : "cluster/ha/groups";
        // Change: values before and after (log); creation: what is written.
        var previous = state.Dto.Placements.FirstOrDefault(p => p.Name == request.Name);
        // PVE 9: failback to the preferred node is set on each VM of the rule (failback), only those that change; box left as
        // is, a VM set otherwise in Proxmox is not rewritten.
        var nodeRule = request.Kind == HaRuleKinds.Node;
        IReadOnlyList<string> failbacks = state.Dto.UsesRules && nodeRule ? HaAffinityRules.FailbackWrites(state.Failback, isCreate ? null : previous, request) : [];
        // VMs removed from the rule: their failback returns to the default (1).
        var resets = state.Dto.UsesRules && nodeRule && !isCreate && previous is not null
            ? HaAffinityRules.FailbackResets(state.Failback, previous.Resources, request.Resources)
            : [];
        var written = isCreate || previous is null
            ? Technical(form)
            : Changed(state.Dto.UsesRules ? ClusterConfigParsers.HaRuleForm(ClusterConfigParsers.Request(previous), false)
                : ClusterConfigParsers.HaGroupForm(ClusterConfigParsers.Request(previous), false), form);
        var details = written + (failbacks.Count > 0 ? $" ; failback={(request.Failback ? 1 : 0)} : {string.Join(',', failbacks)}" : "")
                      + (resets.Count > 0 ? $" ; failback=1 (sorties de la règle) : {string.Join(',', resets)}" : "");
        await WriteAsync(datacenter, user, AuditActions.HaRule, request.Name,
            string.Format(CultureInfo.CurrentCulture, isCreate ? Messages.ClusterConfig_Audit_Created : Messages.ClusterConfig_Audit_Updated, details),
            async writer =>
            {
                if (isCreate)
                    await writer.PostAsync(path, form, ct);
                else
                    await writer.PutAsync($"{path}/{Uri.EscapeDataString(request.Name)}", form, ct);
                foreach (var sid in failbacks)
                    await writer.PutAsync($"cluster/ha/resources/{Uri.EscapeDataString(sid)}",
                        [new KeyValuePair<string, string?>("failback", request.Failback ? "1" : "0")], ct);
                await ResetFailbacksAsync(writer, resets, ct);
            });
        return await GetHaAsync(datacenterId, ct);
    }

    public async Task<HaRulesDto> DeleteHaAsync(string datacenterId, string name, string? confirm, AppUser user, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var state = await ReadHaAsync(clients.CreateReader(datacenter), ct);
        var placement = state.Dto.Placements.FirstOrDefault(p => p.Name == name)
                        ?? throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.ClusterConfig_HaNotFound, name));
        EnsureConfirmed(name, confirm);
        var path = $"{(state.Dto.UsesRules ? "cluster/ha/rules" : "cluster/ha/groups")}/{Uri.EscapeDataString(name)}";
        // Log: what is deleted (nodes, priorities, VMs), not only its name.
        var content = placement.Kind is "group" or "node-affinity" or "resource-affinity"
            ? Technical(state.Dto.UsesRules ? ClusterConfigParsers.HaRuleForm(ClusterConfigParsers.Request(placement), false)
                : ClusterConfigParsers.HaGroupForm(ClusterConfigParsers.Request(placement), false))
            : $"type={placement.Kind} resources={string.Join(',', placement.Resources)}";
        // PVE 9: the VMs of the rule leave it, their disabled failback returns to the default (1).
        var resets = state.Dto.UsesRules && placement.Kind == "node-affinity" ? HaAffinityRules.FailbackResets(state.Failback, placement.Resources, []) : [];
        if (resets.Count > 0)
            content += $" ; failback=1 : {string.Join(',', resets)}";
        await WriteAsync(datacenter, user, AuditActions.HaRule, name,
            string.Format(CultureInfo.CurrentCulture, Messages.ClusterConfig_Audit_Deleted, $"{path} ({content})"),
            async writer =>
            {
                await writer.DeleteAsync(path, ct: ct);
                await ResetFailbacksAsync(writer, resets, ct);
            });
        return await GetHaAsync(datacenterId, ct);
    }

    /// <summary>Failback reset to the Proxmox default (1) on these HA resources (VMs that left a node affinity rule).</summary>
    private static async Task ResetFailbacksAsync(ProxmoxClient writer, IReadOnlyList<string> sids, CancellationToken ct)
    {
        foreach (var sid in sids)
            await writer.PutAsync($"cluster/ha/resources/{Uri.EscapeDataString(sid)}", [new KeyValuePair<string, string?>("failback", "1")], ct);
    }

    /// <summary>Groups readable: PVE 8; otherwise the rules (PVE 9, "ha groups have been migrated to rules"). Failback of each resource.</summary>
    private async Task<HaState> ReadHaAsync(ProxmoxClient reader, CancellationToken ct)
    {
        List<PveHaGroup>? groups;
        try
        {
            groups = await reader.GetAsync<List<PveHaGroup>>("cluster/ha/groups", ct: ct);
        }
        catch (ApiException ex)
        {
            logger.LogDebug("Groupes HA illisibles, règles PVE 9 : {Message}", ex.Message);
            groups = null;
        }

        var rules = groups is null ? await reader.GetAsync<List<PveHaRule>>("cluster/ha/rules", ct: ct) : [];
        var resources = await reader.GetAsync<List<PveHaResourceEntry>>("cluster/ha/resources", ct: ct);
        var failback = resources.GroupBy(r => r.Sid, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Failback != 0, StringComparer.Ordinal);
        var placements = HaAffinityRules.Placements(groups ?? [], rules)
            .Select(p => p.Kind == "node-affinity" && p.Resources.Count > 0
                ? p with { NoFailback = p.Resources.All(sid => failback.TryGetValue(sid, out var back) && !back) }
                : p)
            .ToList();
        return new HaState(new HaRulesDto { UsesRules = groups is null, Placements = placements, Resources = [.. failback.Keys.Order(StringComparer.Ordinal)] },
            failback);
    }

    private sealed record HaState(HaRulesDto Dto, IReadOnlyDictionary<string, bool> Failback);

    // ------------------------------------------------------------------ Scheduled backups

    public async Task<BackupJobsDto> GetBackupJobsAsync(string datacenterId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var reader = clients.CreateReader(datacenter);
        var storagesTask = inventory.GetStoragesAsync(datacenter, ct);
        var poolsTask = ReadPoolsAsync(reader, ct);
        IReadOnlyList<BackupJobDto> jobs;
        try
        {
            jobs = await ReadJobsAsync(reader, ct);
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Sauvegardes programmées de {Datacenter} illisibles : {Message}", datacenter.Name, ex.Message);
            return new BackupJobsDto { Error = ex.Message };
        }

        var storages = await storagesTask;
        var guests = await inventory.GetGuestsAsync(datacenter, ct);
        return new BackupJobsDto
        {
            Jobs = jobs,
            PbsNames = [.. BackupCoverageRules.PbsGuestNames((await pbsServers.GetAllAsync(ct)).Select(s => (s.Name, (string?)s.ApiUrl)))
                .Where(n => guests.Any(g => string.Equals(g.Name, n, StringComparison.OrdinalIgnoreCase)))],
            SkippedPrefixes = BackupCoverageRules.ParsePrefixes(settings.GetText(CouvertureSauvegardeSettings.SkippedPrefixes)),
            Storages = [.. storages.Where(IsBackupStorage).Select(s => s.Storage).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            ImageStorages =
            [
                .. storages.Where(s => s.Accepts("images")).Select(s => s.Storage)
                    .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
            ],
            FleecingStorages = FleecingRules.Storages(storages),
            Pools = await poolsTask
        };
    }

    public async Task<BackupJobsDto> SaveBackupJobAsync(string datacenterId, string? id, BackupJobRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var isCreate = id is null;
        request = request with { Id = (id ?? request.Id ?? "").Trim() };
        if (ProxmoxValidator.BackupJob(request, isCreate) is { } invalid)
            throw ApiException.Validation(invalid);
        var jobs = await ReadJobsAsync(clients.CreateReader(datacenter), ct);
        var previous = jobs.FirstOrDefault(j => j.Id == request.Id);
        // Shown before someone else's change: refused, never a silent overwrite of it.
        if (!isCreate && previous is not null && request.Digest is { } shown && shown != BackupJobRules.Digest(previous))
            throw ApiException.Conflict(Messages.ActionPlanner_ChangedMeanwhile);
        // Advanced settings left null (planner, MCP, "Add to"): their current value is kept.
        request = ClusterConfigParsers.WithUntouched(request, previous) with { DropProxmoxMail = request.DropProxmoxMail && previous?.MailTo is not null };
        // Storage kept as is on change: accepted even if no longer listed (disabled, nodes absent), to be able at least to
        // disable or fix the backup.
        var storages = (await inventory.GetStoragesAsync(datacenter, ct)).Where(IsBackupStorage).Select(s => s.Storage).ToHashSet(StringComparer.Ordinal);
        if (!storages.Contains(request.Storage) && (isCreate || request.Storage != previous?.Storage))
            throw ApiException.Validation(Messages.Validation_StorageId);
        if (!string.IsNullOrEmpty(request.Node) && (isCreate || request.Node != previous?.Node)
                                                && (await inventory.GetNodesAsync(datacenter, ct)).All(n => n.Name != request.Node))
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Validation_HaRuleUnknownNode, request.Node));
        var exists = previous is not null;
        if (isCreate && exists)
            throw ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.ClusterConfig_Exists, request.Id));
        if (!isCreate && !exists)
            throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.ClusterConfig_BackupNotFound, request.Id));
        await EnsurePrunesOursAsync(datacenter, request, previous, ct);
        var folder = request.NewFleecingFolder;
        var reused = (folder is not null || (request.FleecingStorage is { Length: > 0 } && (isCreate || request.FleecingStorage != previous?.FleecingStorage)))
                     && await CheckFleecingAsync(datacenter, request, ct);
        request = request with { NewFleecingFolder = null };

        // Fleecing folder: its storage first (arming veto, audited), the scheduled backup next, in the same save.
        var created = folder is not null && !reused;
        if (created)
        {
            var storageForm = FleecingRules.Form(folder!);
            await WriteAsync(datacenter, user, AuditActions.StorageAdd, folder!.Storage.Trim(), Technical(storageForm),
                writer => writer.PostAsync("storage", storageForm, ct));
        }

        // Retention that the form does not show (keep-hourly, keep-yearly, keep-all): kept.
        var other = previous?.OtherRetention;
        var form = ClusterConfigParsers.BackupJobForm(request, isCreate, other);
        // Change: values before and after (complete forms, without the write "delete"s); creation: what is written.
        var details = previous is null
            ? Technical(form)
            : Changed(ClusterConfigParsers.BackupJobForm(ClusterConfigParsers.Request(previous), true, other),
                ClusterConfigParsers.BackupJobForm(request, true, other));
        if (request.DropProxmoxMail)
            details = string.Join("; ", new[] { details, $"mailto: {previous!.MailTo} → —" }.Where(d => d.Length > 0));
        try
        {
            await WriteAsync(datacenter, user, AuditActions.BackupJob, BackupPlannerRules.LogName(request.Id, request.Comment),
                string.Format(CultureInfo.CurrentCulture, isCreate ? Messages.ClusterConfig_Audit_Created : Messages.ClusterConfig_Audit_Updated, details),
                writer => isCreate ? writer.PostAsync("cluster/backup", form, ct) : writer.PutAsync($"cluster/backup/{Uri.EscapeDataString(request.Id)}", form, ct));
        }
        catch (ApiException) when (created)
        {
            // Backup refused by Proxmox: the storage created just before is removed, a new attempt starts from scratch.
            await RemoveFleecingStorageAsync(datacenter, user, folder!.Storage.Trim());
            throw;
        }

        return await GetBackupJobsAsync(datacenterId, ct);
    }

    /// <summary>"Run now" starts without a prune when the backups are not all told apart by then: the backup that is asked for does not wait for it.</summary>
    private static readonly TimeSpan _RunPatience = TimeSpan.FromSeconds(20);

    private async Task<bool> PrunesOursInTimeAsync(DatacenterRecord datacenter, BackupJobDto job, CancellationToken ct)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(ct);
        patience.CancelAfter(_RunPatience);
        try
        {
            return await pruned.UnprovenAsync(datacenter, job, null, patience.Token) is { Count: 0 };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return false;
        }
    }

    /// <summary>
    ///     Proxmox prunes by number: refused if the retention could take the backups of a VM of another datacenter, or if nothing tells. Also asked of a
    ///     backup saved switched off: switching it on writes nothing else. One that prunes no more than before goes on as it is, only its new VMs count.
    /// </summary>
    private async Task EnsurePrunesOursAsync(DatacenterRecord datacenter, BackupJobRequest request, BackupJobDto? previous, CancellationToken ct)
    {
        var job = new BackupJobDto
        {
            Id = request.Id ?? "", Storage = request.Storage, Selection = request.Selection, VmIds = request.VmIds, Excluded = request.Excluded, Pool = request.Pool,
            Node = request.Node, KeepLast = request.KeepLast, KeepHourly = request.KeepHourly, KeepDaily = request.KeepDaily, KeepWeekly = request.KeepWeekly,
            KeepMonthly = request.KeepMonthly, OtherRetention = previous?.OtherRetention
        };
        var unproven = await pruned.UnprovenAsync(datacenter, job, previous, ct)
                       ?? throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.ClusterConfig_PruneUnknown, request.Storage));
        if (unproven.Count > 0)
            throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.ClusterConfig_PruneShared, request.Storage,
                ObjectList.Block(unproven.Select(id => id.ToString(CultureInfo.InvariantCulture)))));
    }

    /// <summary>
    ///     Removes the fleecing storage created for a backup that Proxmox refused: DELETE /storage/{id} through the arming veto, audited;
    ///     on failure, only logged (a new attempt reuses the storage if it is identical).
    /// </summary>
    private async Task RemoveFleecingStorageAsync(DatacenterRecord datacenter, AppUser user, string storage)
    {
        var path = $"storage/{Uri.EscapeDataString(storage)}";
        try
        {
            await WriteAsync(datacenter, user, AuditActions.StorageAdd, storage, string.Format(CultureInfo.CurrentCulture, Messages.Fleecing_RolledBack, path),
                writer => writer.DeleteAsync(path, ct: CancellationToken.None));
        }
        catch (ApiException ex)
        {
            logger.LogWarning("Stockage de fleecing {Storage} de {Datacenter} non retiré après le refus de la sauvegarde : {Message}", storage, datacenter.Name,
                ex.Message);
        }
    }

    public async Task<BackupJobsDto> DeleteBackupJobAsync(string datacenterId, string id, string? confirm, AppUser user, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var job = (await ReadJobsAsync(clients.CreateReader(datacenter), ct)).FirstOrDefault(j => j.Id == id)
                  ?? throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.ClusterConfig_BackupNotFound, id));
        EnsureConfirmed(id, confirm);
        var path = $"cluster/backup/{Uri.EscapeDataString(id)}";
        // Log: the content of the deleted backup (schedule, storage, VMs, retention), not only its name.
        var content = Technical(ClusterConfigParsers.BackupJobForm(ClusterConfigParsers.Request(job), false, job.OtherRetention).Where(p => p.Key != "delete"));
        await WriteAsync(datacenter, user, AuditActions.BackupJob, BackupPlannerRules.LogName(id, job.Comment),
            string.Format(CultureInfo.CurrentCulture, Messages.ClusterConfig_Audit_Deleted, $"{path} ({content})"),
            writer => writer.DeleteAsync(path, ct: ct));
        return await GetBackupJobsAsync(datacenterId, ct);
    }

    public async Task<BackupJobsDto> RunBackupJobAsync(string datacenterId, string id, AppUser user, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var job = (await ReadJobsAsync(clients.CreateReader(datacenter), ct)).FirstOrDefault(j => j.Id == id)
                  ?? throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.ClusterConfig_BackupNotFound, id));
        var forms = BackupRunRules.Forms(job, await inventory.GetGuestsAsync(datacenter, ct));
        if (forms.Count == 0)
            throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.BackupRun_NothingToSave, id));
        // Backups that may be of another VM, or not told apart in time: the backup is made, nothing is pruned after it.
        var kept = !await PrunesOursInTimeAsync(datacenter, job, ct);
        if (kept)
            foreach (var (_, form) in forms)
            {
                form.Remove("prune-backups");
                form["remove"] = "0";
            }

        // One vzdump per node, like Proxmox's "Run now"; a refusal stops the rest and stays in the audit.
        await WriteAsync(datacenter, user, AuditActions.BackupJobRun, BackupPlannerRules.LogName(id, job.Comment),
            string.Format(CultureInfo.CurrentCulture, Messages.BackupRun_Audit, id, ObjectList.Block(forms.Select(f => $"{f.Node}: {f.Form["vmid"]}")))
            + (kept ? string.Format(CultureInfo.CurrentCulture, Messages.BackupRun_NotPruned, job.Storage) : ""),
            async writer =>
            {
                // "OK" without a task: the VMs left this node since, nothing is saved there; the other nodes still start.
                var idle = new List<string>();
                foreach (var (node, form) in forms)
                {
                    if (!Upid.TryParse(await writer.PostAsync($"nodes/{Uri.EscapeDataString(node)}/vzdump", form, ct), out _))
                        idle.Add(node);
                }

                if (idle.Count > 0)
                    throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.BackupRun_NotStarted, ObjectList.Block(idle)));
            });
        return await GetBackupJobsAsync(datacenterId, ct);
    }

    public async Task<BackupJobsDto> ChangeBackupJobsAsync(string datacenterId, BackupJobsChangeRequest change, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(change);
        var ids = change.JobIds.Where(i => !string.IsNullOrWhiteSpace(i)).Select(i => i.Trim()).Distinct(StringComparer.Ordinal).ToList();
        if (ids.Count == 0)
            throw ApiException.Validation(Messages.Planner_NoJob);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var jobs = await ReadJobsAsync(clients.CreateReader(datacenter), ct);
        var value = change.Value?.Trim() ?? "";
        if (change.Change == BackupJobsChange.Schedule && value.Length == 0)
            throw ApiException.Validation(Messages.Planner_ScheduleMissing);
        if (change.Change == BackupJobsChange.Storage
            && !(await inventory.GetStoragesAsync(datacenter, ct)).Where(IsBackupStorage).Any(s => s.Storage == value))
            throw ApiException.Validation(Messages.Validation_StorageId);

        var writes = new List<(BackupJobDto Previous, BackupJobRequest Request)>();
        foreach (var id in ids)
        {
            var previous = jobs.FirstOrDefault(j => j.Id == id)
                           ?? throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.ClusterConfig_BackupNotFound, id));
            // Validation on the whole backup (mode and compression absent: those of the node); only the changed field is written.
            var current = ClusterConfigParsers.Request(previous);
            var request = change.Change switch
            {
                BackupJobsChange.Enable => current with { Enabled = true },
                BackupJobsChange.Disable => current with { Enabled = false },
                BackupJobsChange.Storage => current with { Storage = value },
                BackupJobsChange.Schedule => current with { Schedule = value },
                _ => throw ApiException.Validation(Messages.Planner_NoJob)
            };
            if (ProxmoxValidator.BackupJob(request, false) is { } invalid)
                throw ApiException.Validation(invalid);
            await EnsurePrunesOursAsync(datacenter, request, previous, ct);
            writes.Add((previous, request));
        }

        foreach (var (previous, request) in writes)
        {
            var other = previous.OtherRetention;
            List<KeyValuePair<string, string?>> form = change.Change switch
            {
                BackupJobsChange.Storage => [new("storage", request.Storage)],
                BackupJobsChange.Schedule => [new("schedule", request.Schedule.Trim())],
                _ => [new("enabled", request.Enabled ? "1" : "0")]
            };
            var details = Changed(ClusterConfigParsers.BackupJobForm(ClusterConfigParsers.Request(previous), true, other),
                ClusterConfigParsers.BackupJobForm(ClusterConfigParsers.Request(previous) with
                {
                    Enabled = request.Enabled, Storage = request.Storage, Schedule = request.Schedule
                }, true, other));
            await WriteAsync(datacenter, user, AuditActions.BackupJob, BackupPlannerRules.LogName(request.Id, previous.Comment),
                string.Format(CultureInfo.CurrentCulture, Messages.ClusterConfig_Audit_Updated, details),
                writer => writer.PutAsync($"cluster/backup/{Uri.EscapeDataString(request.Id)}", form, ct));
        }

        return await GetBackupJobsAsync(datacenterId, ct);
    }

    private static async Task<IReadOnlyList<BackupJobDto>> ReadJobsAsync(ProxmoxClient reader, CancellationToken ct)
    {
        var jobs = await reader.GetAsync<JsonElement>("cluster/backup", ct: ct);
        return jobs.ValueKind != JsonValueKind.Array
            ? []
            : [.. jobs.EnumerateArray().Where(j => j.ValueKind == JsonValueKind.Object).Select(ClusterConfigParsers.BackupJob).Where(j => j.Id.Length > 0)
                .OrderBy(j => j.Id, StringComparer.Ordinal)];
    }

    /// <summary>Pools of the datacenter (choice of a backup by pool); unreadable: none.</summary>
    private async Task<IReadOnlyList<string>> ReadPoolsAsync(ProxmoxClient reader, CancellationToken ct)
    {
        try
        {
            var pools = await reader.GetAsync<JsonElement>("pools", ct: ct);
            return pools.ValueKind != JsonValueKind.Array
                ? []
                : [.. pools.EnumerateArray().Select(p => NodeParsers.Text(p, "poolid")).OfType<string>().Order(StringComparer.Ordinal)];
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Pools illisibles : {Message}", ex.Message);
            return [];
        }
    }

    private static bool IsBackupStorage(StorageSummary storage) =>
        storage.Accepts("backup");

    /// <summary>
    ///     Fleecing checked again before any write: a chosen storage must be on all hosts concerned by the backup; a folder to
    ///     create must carry a free name, target nodes of the datacenter and cover those hosts.
    /// </summary>
    /// <returns>True: the requested folder already exists, identical (storage reused, nothing to create).</returns>
    private async Task<bool> CheckFleecingAsync(DatacenterRecord datacenter, BackupJobRequest request, CancellationToken ct)
    {
        var nodes = (await inventory.GetNodesAsync(datacenter, ct)).Select(n => n.Name).ToList();
        var hosts = FleecingRules.Hosts(request.Selection, request.VmIds, request.Pool, request.Node, await inventory.GetGuestsAsync(datacenter, ct), nodes);
        if (request.NewFleecingFolder is { } folder)
        {
            if (folder.Nodes.FirstOrDefault(n => !nodes.Contains(n, StringComparer.Ordinal)) is { } unknown)
                throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Fleecing_NodeUnknown, unknown));
            if (hosts.Except(folder.Nodes, StringComparer.Ordinal).Any())
                throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Fleecing_NotOnHosts, folder.Storage.Trim(), ObjectList.Block(hosts)));
            var same = (await clients.CreateReader(datacenter).GetAsync<List<JsonElement>>("storage", ct: ct))
                .FirstOrDefault(s => string.Equals(JsonRead.Str(s, "storage"), folder.Storage.Trim(), StringComparison.OrdinalIgnoreCase));
            if (same.ValueKind == JsonValueKind.Undefined)
                return false;
            // Already there and identical (previous attempt whose backup was refused): reused as is; otherwise the name is taken.
            return FleecingRules.SameFolder(folder, JsonRead.Str(same, "type"), JsonRead.Str(same, "path"), JsonRead.Str(same, "nodes"), JsonRead.Str(same, "content"))
                ? true
                : throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Fleecing_StorageTaken, folder.Storage.Trim()));
        }

        var choices = FleecingRules.Choices(FleecingRules.Storages(await inventory.GetStoragesAsync(datacenter, ct)), hosts);
        return choices.Any(c => c.Storage == request.FleecingStorage)
            ? false
            : throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Fleecing_NotOnHosts, request.FleecingStorage, ObjectList.Block(hosts)));
    }

    // ------------------------------------------------------------------ Datacenter options

    public async Task<ClusterOptionsDto> GetOptionsAsync(string datacenterId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var reader = clients.CreateReader(datacenter);
        var addressesTask = ReadAddressesAsync(datacenter, reader, ct);
        var options = ClusterConfigParsers.Options(await reader.GetAsync<JsonElement>("cluster/options", ct: ct));
        var addresses = await addressesTask;
        return options with
        {
            Networks = ClusterConfigRules.CommonNetworks(addresses.Where(a => a.Value is not null).ToDictionary(a => a.Key, a => a.Value!, StringComparer.Ordinal))
        };
    }

    public async Task<ClusterOptionsValues> GetOptionValuesAsync(string datacenterId, CancellationToken ct) =>
        ClusterConfigParsers.Options(await clients.CreateReader(await inventory.GetDatacenterAsync(datacenterId, ct)).GetAsync<JsonElement>("cluster/options", ct: ct)).Values;

    public async Task<ClusterOptionsDto> SaveOptionsAsync(string datacenterId, ClusterOptionsRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Enum.IsDefined(request.Group))
            throw ApiException.Validation(Messages.Validation_ClusterOptionChoice);
        if (ProxmoxValidator.ClusterOptions(request.Values, request.Group) is { } invalid)
            throw ApiException.Validation(invalid);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        // Read just before: only the keys of the group that change are sent (a setting made elsewhere in the meantime is not overwritten).
        var rawOptions = await clients.CreateReader(datacenter).GetAsync<JsonElement>("cluster/options", ct: ct);
        var previous = ClusterConfigParsers.Options(rawOptions).Values;
        var realPrevious = ClusterConfigParsers.Options(rawOptions, maskSecrets: false).Values;
        // Window opened before a change made elsewhere (two tabs): refused, otherwise the window's stale value would overwrite it.
        if (ClusterOptionsRules.ChangedSince(request.Seen, previous, request.Group))
            throw ApiException.Conflict(Messages.ClusterOptions_Changed);
        // crs sub-keys that wilco does not manage: always those of Proxmox, never those of a client that does not know them.
        // Replication type: not shown, kept as read.
        // HTTP proxy: the identifier masked on screen comes back as is; the real identifier is put back for comparison and writing.
        var wanted = request.Values with { CrsOther = previous.CrsOther, ReplicationType = previous.ReplicationType };
        if (ClusterOptionsRules.ProxyCredentialsDropped(wanted.HttpProxy, realPrevious.HttpProxy))
            throw ApiException.Validation(Messages.ClusterOptions_ProxyCredentials);
        var wantedReal = wanted with { HttpProxy = ClusterOptionsRules.RestoreProxyCredentials(wanted.HttpProxy, realPrevious.HttpProxy) };
        var form = ClusterOptionsRules.Form(realPrevious, wantedReal, request.Group);
        if (form.Count == 0)
            return await GetOptionsAsync(datacenterId, ct);
        // Migration and replication networks: each must exist on every online node.
        foreach (var chosen in request.Group == ClusterOptionsGroup.Migration ? new[] { request.Values.MigrationNetwork, request.Values.ReplicationNetwork } : [])
        {
            if (string.IsNullOrWhiteSpace(chosen))
                continue;
            // The network must exist on every online node (an unreadable node counts as absent): otherwise its migrations would fail.
            var network = NetworkAddress.NetworkOf(chosen)!;
            var addresses = await ReadAddressesAsync(datacenter, clients.CreateReader(datacenter), ct);
            var read = addresses.Where(a => a.Value is not null).ToDictionary(a => a.Key, a => a.Value!, StringComparer.Ordinal);
            var missing = ClusterConfigRules.NodesWithout(network, read).Concat(addresses.Where(a => a.Value is null).Select(a => a.Key))
                .Order(StringComparer.Ordinal).ToList();
            if (missing.Count > 0)
                throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.ClusterConfig_MigrationNetworkMissing, network,
                    ObjectList.Block(missing)));
        }

        // Log: the group, then each changed key "before → after".
        await WriteAsync(datacenter, user, AuditActions.ClusterOptions, datacenter.Name,
            string.Format(CultureInfo.CurrentCulture, Messages.ClusterOptions_Audit_Updated, GroupName(request.Group),
                Changed(ClusterOptionsRules.GroupForm(previous, request.Group), ClusterOptionsRules.GroupForm(wanted with { HttpProxy = ClusterOptionsRules.MaskProxy(wanted.HttpProxy) }, request.Group))),
            writer => writer.PutAsync("cluster/options", form, ct));
        return await GetOptionsAsync(datacenterId, ct);
    }

    /// <summary>Name of a cluster options group in the log.</summary>
    private static string GroupName(ClusterOptionsGroup group) => group switch
    {
        ClusterOptionsGroup.Migration => Messages.ClusterOptions_Group_Migration,
        ClusterOptionsGroup.Bandwidth => Messages.ClusterOptions_Group_Bandwidth,
        ClusterOptionsGroup.Ha => Messages.ClusterOptions_Group_Ha,
        ClusterOptionsGroup.NextId => Messages.ClusterOptions_Group_NextId,
        ClusterOptionsGroup.Tags => Messages.ClusterOptions_Group_Tags,
        ClusterOptionsGroup.Console => Messages.ClusterOptions_Group_Console,
        _ => Messages.ClusterOptions_Group_Misc
    };

    /// <summary>Addresses (CIDR) of each online node; null for a node whose network is unreadable.</summary>
    private async Task<IReadOnlyDictionary<string, IReadOnlyList<string>?>> ReadAddressesAsync(DatacenterRecord datacenter, ProxmoxClient reader,
        CancellationToken ct)
    {
        var nodes = (await inventory.GetNodesAsync(datacenter, ct)).Where(n => n.Online).ToList();
        var reads = await Task.WhenAll(nodes.Select(async node =>
        {
            try
            {
                var interfaces = NodeParsers.Network(await reader.GetAsync<JsonElement>($"nodes/{Uri.EscapeDataString(node.Name)}/network", ct: ct));
                return (node.Name, (IReadOnlyList<string>?)[.. interfaces.SelectMany(i => new[] { i.Cidr, i.Cidr6 }).OfType<string>()]);
            }
            catch (ApiException ex)
            {
                logger.LogInformation("Réseau de {Node} illisible : {Message}", node.Name, ex.Message);
                return (node.Name, null);
            }
        }));
        return reads.ToDictionary(r => r.Name, r => r.Item2, StringComparer.Ordinal);
    }

    // ------------------------------------------------------------------ Commun

    /// <summary>Write under the arming veto (CreateWriter), audited on success and on failure, then the inventory is read again.</summary>
    private async Task WriteAsync(DatacenterRecord datacenter, AppUser user, string action, string entityName, string details,
        Func<ProxmoxClient, Task> write)
    {
        var context = new AuditContext { EntityName = entityName, Datacenter = datacenter, Details = details };
        try
        {
            await write(clients.CreateWriter(datacenter, user));
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, action, AuditEntityTypes.Datacenter, datacenter.Id, context.Failed(ex.Message));
            throw;
        }
        finally
        {
            inventory.Invalidate(datacenter.Id);
            planner.Invalidate(datacenter.Id);
        }

        await audit.LogAsync(user, action, AuditEntityTypes.Datacenter, datacenter.Id, context);
        // Scheduled backup re-enabled, created or deleted: the "disabled" and "fleecing" points of Health follow without waiting.
        if (action == AuditActions.BackupJob)
            health.Request(datacenter.Id);
    }

    /// <summary>The name typed again must be exactly that of the deleted item.</summary>
    private static void EnsureConfirmed(string name, string? confirm)
    {
        if (!ConfirmNameRules.Matches(confirm, name))
            throw ApiException.ConfirmationRequired(string.Format(CultureInfo.CurrentCulture, Messages.ClusterConfig_ConfirmName, name));
    }

    /// <summary>Changed values "key: before → after"; nothing changed: said as such.</summary>
    private static string Changed(IEnumerable<KeyValuePair<string, string?>> before, IEnumerable<KeyValuePair<string, string?>> after) =>
        ClusterConfigParsers.Changes(before, after) is { Length: > 0 } changes ? changes : Messages.ClusterConfig_Audit_NoChange;

    /// <summary>Parameters sent, in clear for the audit ("nodes=pve1:2,pve2 restricted=0").</summary>
    private static string Technical(IEnumerable<KeyValuePair<string, string?>> form) => string.Join(' ', form.Select(p => $"{p.Key}={p.Value}"));
}
