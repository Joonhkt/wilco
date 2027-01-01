using System.Collections.Concurrent;
using System.Globalization;
using Entities.Localization;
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

public interface IHostBackupService
{
    /// <summary>"Host backup" card: where the copies go, those of the PBS, the grid of the last nights, what prevents.</summary>
    Task<HostBackupDto> GetAsync(string datacenterId, string node, CancellationToken ct);

    /// <summary>
    ///     Backs up the host configuration right away: exempt from arming by the whitelist (like the backup of a VM);
    ///     audited. Refused if the node script is too old (updating it stays armed).
    /// </summary>
    Task<HostBackupDto> BackupAsync(string datacenterId, string node, AppUser user, CancellationToken ct);

    /// <summary>Puts a copy alongside on the node (/root/restauration-jj-mm-hhmm), never on top: arming, audit.</summary>
    Task<HostRestoreResultDto> RestoreAsync(string datacenterId, string node, HostRestoreRequest request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Night backup: each online and reached node that has no copy since the last slot, one at a time; a node with a
    ///     script too old is skipped (the card says so).
    /// </summary>
    Task RunNightlyAsync(CancellationToken ct);
}

/// <summary>
///     Backup of the host configuration to the default PBS of the datacenter: proxmox-backup-client run on the node through the application's
///     SSH key (<see cref="NodeSshService.RunAsync" />, "host-backup" and "host-restore" commands), with the PBS token already
///     known to wilco (its secret goes on standard input, never as an argument nor in a log). The copies are read in the PBS
///     (snapshots of the group host/dc&lt;n&gt;-&lt;nœud&gt;, <see cref="HostBackupRules.BackupId" />); nothing of the VMs is backed up. A
///     restore is put alongside, never on top.
/// </summary>
internal sealed class HostBackupService(
    NodeSshService ssh,
    IInventoryService inventory,
    IDatacenterRepository datacenters,
    IPbsServerRepository pbsServers,
    IProxmoxClientFactory clients,
    IAuditService audit,
    ISettingsService settings,
    TimeProvider time,
    ILogger<HostBackupService> logger) : IHostBackupService
{
    /// <summary>Default time if the setting is unreadable.</summary>
    private static readonly TimeOnly _DefaultTime = new(3, 10);

    /// <summary>Last slot attempted per node ("dc|nœud"): one attempt per night, even if it fails.</summary>
    private readonly ConcurrentDictionary<string, DateTimeOffset> _Attempted = new(StringComparer.Ordinal);

    private TimeOnly NightTime => HostBackupRules.ParseTime(settings.GetText(SauvegardeHoteSettings.Time), _DefaultTime);

    private int Keep => (int)Math.Clamp(settings.GetInteger(SauvegardeHoteSettings.Keep), 1, HostBackupRules.MaxKeep);

    private TimeSpan MaxDuration => TimeSpan.FromMinutes(Math.Max(1, settings.GetInteger(SauvegardeHoteSettings.MaxMinutes)));

    /// <summary>A node of the datacenter only: another name would be looked up in the PBS and taken for a host to back up.</summary>
    private async Task EnsureNodeAsync(DatacenterRecord datacenter, string node, CancellationToken ct)
    {
        if (!(await inventory.GetNodesAsync(datacenter, ct)).Any(n => string.Equals(n.Name, node, StringComparison.Ordinal)))
            throw ApiException.NotFound(F(Messages.Maintenance_NodeNotFound, node, datacenter.Name));
    }

    public async Task<HostBackupDto> GetAsync(string datacenterId, string node, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        await EnsureNodeAsync(datacenter, node, ct);
        var (target, problem) = await ResolveAsync(datacenter, ct);
        problem ??= await SshProblemAsync(datacenter, node, ct);
        var dto = new HostBackupDto
        {
            Node = node, Problem = problem, PbsName = target?.Server.Name, Datastore = target?.Datastore, Namespace = target?.Namespace,
            Nightly = settings.GetBoolean(SauvegardeHoteSettings.Nightly), Time = NightTime.ToString("HH:mm", CultureInfo.InvariantCulture), Keep = Keep
        };
        if (target is null)
            return dto with { Nights = HostBackupRules.Nights([], time.GetUtcNow(), time.LocalTimeZone, NightTime, Keep) };

        dto = dto with { NightHeld = await NightHeldAsync(datacenter, target.Server, ct) };
        try
        {
            var (read, isPartial) = await CopiesAsync(target, datacenter, node, ct);
            var copies = read.Select(c => c.Copy).ToList();
            return dto with
            {
                ReadError = isPartial ? F(Messages.HostBackup_CopiesUnreadable, target.Server.Name, Messages.PbsOps_GroupNotWhole)
                    : target.Server.TokenSecret.Length == 0 ? SecretProblem(target.Server) : null,
                Copies = copies, Nights = HostBackupRules.Nights([.. copies.Select(c => c.Time)], time.GetUtcNow(), time.LocalTimeZone, NightTime, Keep)
            };
        }
        catch (ApiException ex)
        {
            return dto with
            {
                ReadError = F(Messages.HostBackup_CopiesUnreadable, target.Server.Name, ex.Message),
                Nights = HostBackupRules.Nights([], time.GetUtcNow(), time.LocalTimeZone, NightTime, Keep)
            };
        }
    }

    /// <summary>What keeps <see cref="RunNightlyAsync" /> from saving the hosts of this datacenter on this PBS. "Back up now" does not depend on it.</summary>
    private async Task<string?> NightHeldAsync(DatacenterRecord datacenter, DatacenterRecord server, CancellationToken ct)
    {
        if (!settings.GetBoolean(SauvegardeHoteSettings.Nightly))
            return null;
        var waits = await datacenters.GetAutomaticWaitsAsync(ct);
        return new[] { datacenter, server }.FirstOrDefault(p => waits.ContainsKey(p.Id)) is { } point ? F(Messages.HostBackup_NightNotAllowed, point.Name) : null;
    }

    public async Task<HostBackupDto> BackupAsync(string datacenterId, string node, AppUser user, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        await EnsureNodeAsync(datacenter, node, ct);
        var (target, problem) = await ResolveAsync(datacenter, ct);
        if (target is null)
            throw ApiException.InvalidState(problem ?? "");
        // No key, node not reached, script too old: said right away, nothing is attempted.
        if (await SshProblemAsync(datacenter, node, ct) is { } sshProblem)
            throw ApiException.InvalidState(sshProblem);
        var run = await RunBackupAsync(datacenter, node, target, user, nightly: false, ct);
        if (!run.Success)
            throw ApiException.ConnectorUnavailable(run.Error ?? "", run.Tail);
        var dto = await GetAsync(datacenterId, node, ct);
        return HostBackupRules.PruneFailed(run.Output) ? dto with { PruneError = F(Messages.HostBackup_PruneFailed, target.Server.Name, Keep) } : dto;
    }

    public async Task<HostRestoreResultDto> RestoreAsync(string datacenterId, string node, HostRestoreRequest request, AppUser user, CancellationToken ct)
    {
        if (HostBackupRules.RestoreRefusal(request) is { } refusal)
            throw ApiException.Validation(refusal);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        await EnsureNodeAsync(datacenter, node, ct);
        var (target, problem) = await ResolveAsync(datacenter, ct);
        if (target is null)
            throw ApiException.InvalidState(problem ?? "");
        await ssh.EnsureJoinedAsync(datacenter, node, ct);

        var copy = DateTimeOffset.FromUnixTimeSeconds(request.BackupTime);
        // Copy of the stable id, or old one (id drawn from the datacenter name): restored from its own group.
        var (copies, isPartial) = await CopiesAsync(target, datacenter, node, ct);
        if (copies.FirstOrDefault(c => c.Copy.Time == copy) is not { Id: { } group })
            throw isPartial ? ApiException.InvalidState(F(Messages.HostBackup_CopiesUnreadable, target.Server.Name, Messages.PbsOps_GroupNotWhole)) : ApiException.NotFound(F(Messages.HostRestore_CopyGone, TimeZoneInfo.ConvertTime(copy, time.LocalTimeZone).ToString("dd/MM HH:mm", CultureInfo.InvariantCulture)));
        var argument = HostBackupRules.RestoreArgument(request.BackupTime, request.Parts, HostBackupRules.Stamp(copy, time.LocalTimeZone),
                           group, target.Namespace, target.Repository)
                       ?? throw ApiException.InvalidState(F(Messages.HostBackup_BadRepository, target.Server.Name));
        var input = HostBackupRules.Input(target.Server.TokenSecret, target.Fingerprint)
                    ?? throw ApiException.InvalidState(SecretProblem(target.Server));

        // Arming veto, audit (success and failure) and output: NodeSshService, like any command that modifies the node.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(MaxDuration);
        NodeSshRun run;
        try
        {
            run = await ssh.RunAsync(datacenter, node, NodeSshCommand.HostRestore, user, _ => Task.CompletedTask, limit.Token, argument, input: input);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Timeout exceeded: already audited as failed by NodeSshService.
            throw ApiException.ConnectorUnavailable(F(Messages.HostBackup_Timeout, node, (int)MaxDuration.TotalMinutes));
        }

        if (!run.Success)
            throw ApiException.ConnectorUnavailable(run.Error ?? "", run.Tail);
        var folder = HostBackupRules.Folder(copy, time.LocalTimeZone);
        return new HostRestoreResultDto { Folder = folder, Commands = HostBackupRules.DiffCommands(folder, request.Parts) };
    }

    public async Task RunNightlyAsync(CancellationToken ct)
    {
        if (!settings.GetBoolean(SauvegardeHoteSettings.Nightly) || !await ssh.IsReadyAsync(ct))
            return;
        var slot = HostBackupRules.LatestSlot(time.GetUtcNow(), time.LocalTimeZone, NightTime);
        foreach (var datacenter in await datacenters.GetAutomaticAsync(ct))
        {
            var joined = await ssh.JoinedAsync(datacenter.Id, ct);
            if (joined.Count == 0)
                continue;
            var (target, problem) = await ResolveAsync(datacenter, ct);
            if (target is null)
            {
                logger.LogDebug("Sauvegarde des hôtes de {Datacenter} sautée : {Problem}", datacenter.Name, problem);
                continue;
            }

            // The copies are written there.
            if ((await pbsServers.GetAutomaticWaitsAsync(ct)).ContainsKey(target.Server.Id))
            {
                logger.LogWarning("Backup of the hosts of {Datacenter} skipped: {Pbs} not allowed yet", datacenter.Name, target.Server.Name);
                continue;
            }

            IReadOnlyList<NodeSummary> nodes;
            try
            {
                nodes = await inventory.GetNodesAsync(datacenter, ct);
            }
            catch (ApiException ex)
            {
                logger.LogWarning("Sauvegarde des hôtes de {Datacenter} : nœuds illisibles ({Error})", datacenter.Name, ex.Message);
                continue;
            }

            foreach (var node in nodes.Where(n => n.Online && joined.ContainsKey(n.Name)).Select(n => n.Name).Order(StringComparer.Ordinal))
            {
                // Script too old for "host-backup": nothing is attempted (the card says to update it, which requires arming).
                if (HostBackupRules.ScriptTooOld(joined[node]))
                {
                    logger.LogDebug("Sauvegarde de {Node} ({Datacenter}) sautée : script en version {Version}", node, datacenter.Name, joined[node]);
                    continue;
                }

                var key = $"{datacenter.Id}|{node}";
                if (_Attempted.TryGetValue(key, out var attempted) && attempted >= slot)
                    continue;
                try
                {
                    // Already a copy since the slot ("Back up now", API restart): nothing to redo this night.
                    if ((await CopiesAsync(target, datacenter, node, ct)).Copies.Any(c => c.Copy.Time >= slot))
                    {
                        _Attempted[key] = slot;
                        continue;
                    }
                }
                catch (ApiException ex)
                {
                    logger.LogWarning("Sauvegarde de {Node} ({Datacenter}) : copies illisibles dans {Pbs} ({Error})", node, datacenter.Name, target.Server.Name, ex.Message);
                }

                _Attempted[key] = slot;
                await RunBackupAsync(datacenter, node, target, AppUser.System, nightly: true, ct);
            }
        }
    }

    /// <summary>
    ///     Runs "host-backup" on the node (bounded timeout): veto (whitelist exemption) and audit, successful or not, by
    ///     <see cref="NodeSshService.RunAsync" />; audited here only when nothing was sent (unusable repository or secret).
    /// </summary>
    private async Task<NodeSshRun> RunBackupAsync(DatacenterRecord datacenter, string node, HostBackupTarget target, AppUser user, bool nightly,
        CancellationToken ct)
    {
        var details = F(nightly ? Messages.HostBackup_Audit_Nightly : Messages.HostBackup_Audit, node, target.Server.Name,
            string.IsNullOrEmpty(target.Namespace) ? target.Datastore : $"{target.Datastore}/{target.Namespace}");
        NodeSshRun run;
        var argument = HostBackupRules.BackupArgument(Keep, HostBackupRules.BackupId(datacenter.Number, node), target.Namespace, target.Repository);
        var input = HostBackupRules.Input(target.Server.TokenSecret, target.Fingerprint);
        if (argument is null || input is null)
        {
            run = new NodeSshRun(false, argument is null ? F(Messages.HostBackup_BadRepository, target.Server.Name) : SecretProblem(target.Server), null);
            await audit.LogAsync(user, AuditActions.NodeHostBackup, AuditEntityTypes.Node, node, new AuditContext
            {
                EntityName = node, Datacenter = datacenter, Success = false, Detail = AuditDetail.Failure(details, run.Error)
            });
        }
        else
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(MaxDuration);
            try
            {
                run = await ssh.RunAsync(datacenter, node, NodeSshCommand.HostBackup, user, _ => Task.CompletedTask, limit.Token, argument, input: input,
                    auditDetails: details);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // Timeout exceeded: already audited as failed by NodeSshService.
                run = new NodeSshRun(false, F(Messages.HostBackup_Timeout, node, (int)MaxDuration.TotalMinutes), null);
            }
        }

        if (!run.Success)
            logger.LogWarning("Sauvegarde de l'hôte {Node} ({Datacenter}) en échec : {Error}", node, datacenter.Name, run.Error);
        else if (HostBackupRules.PruneFailed(run.Output))
            logger.LogWarning("Sauvegarde de l'hôte {Node} ({Datacenter}) faite, purge des anciennes copies en échec dans {Pbs}", node, datacenter.Name,
                target.Server.Name);
        return run;
    }

    /// <summary>
    ///     Copies of the host in the PBS, most recent first, with the group of each: host/dc&lt;n&gt;-&lt;nœud&gt; (stable id), then
    ///     the old ones under host/&lt;nom du datacenter&gt;-&lt;nœud&gt;, read again to be shown and restored (never purged).
    /// </summary>
    private async Task<(IReadOnlyList<(HostBackupCopyDto Copy, string Id)> Copies, bool IsPartial)> CopiesAsync(HostBackupTarget target, DatacenterRecord datacenter,
        string node, CancellationToken ct)
    {
        var isPartial = false;
        var ids = new[] { HostBackupRules.BackupId(datacenter.Number, node), HostBackupRules.LegacyBackupId(datacenter.Name, node) }
            .OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        var copies = new List<(HostBackupCopyDto Copy, string Id)>();
        foreach (var id in ids)
        {
            var query = new Dictionary<string, string?> { ["backup-type"] = "host", ["backup-id"] = id };
            if (!string.IsNullOrEmpty(target.Namespace))
                query["ns"] = target.Namespace;
            var (snapshots, isCut) = await clients.CreateReader(target.Server)
                .GetListAsync<List<PbsSnapshot>>($"admin/datastore/{Uri.EscapeDataString(target.Datastore)}/snapshots", query, null, ct);
            isPartial |= isCut;
            copies.AddRange(snapshots.Where(s => s.BackupType == "host" && s.BackupId == id)
                .Select(s => (new HostBackupCopyDto { Time = PbsUnixTime.FromSeconds(s.BackupTime), Size = s.Size ?? 0 }, id)));
        }

        return ([.. copies.OrderByDescending(c => c.Copy.Time)], isPartial);
    }

    /// <summary>The node sends its copy with the secret of wilco: a module that keeps the PBS does not give its own.</summary>
    private static string SecretProblem(DatacenterRecord server) =>
        F(server.TokenSecret.Length == 0 ? Messages.Error_Proxmox_NoSecret : Messages.HostBackup_BadSecret, server.Name);

    /// <summary>No key, node not reached or script too old for "host-backup": the reason, otherwise null.</summary>
    private async Task<string?> SshProblemAsync(DatacenterRecord datacenter, string node, CancellationToken ct)
    {
        if (!await ssh.IsReadyAsync(ct))
            return Messages.NodeSsh_NoKey;
        if (!(await ssh.JoinedAsync(datacenter.Id, ct)).TryGetValue(node, out var version))
            return F(Messages.NodeSsh_NotJoined, node);
        return HostBackupRules.ScriptTooOld(version)
            ? F(Messages.HostBackup_ScriptOutdated, NodeScriptVersion.Text(version), NodeSshRules.MinVersion(NodeSshCommand.HostBackup))
            : null;
    }

    /// <summary>
    ///     Default PBS of the datacenter: its default backup storage if it is of PBS type (otherwise the only PBS storage), matched
    ///     with a PBS server declared in wilco (host and port, or fingerprint) whose token is used by proxmox-backup-client.
    /// </summary>
    private async Task<(HostBackupTarget? Target, string? Problem)> ResolveAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        List<PveStorageConfig> configs;
        try
        {
            configs = await clients.CreateReader(datacenter).GetAsync<List<PveStorageConfig>>("storage", new Dictionary<string, string?> { ["type"] = "pbs" }, ct);
        }
        catch (ApiException ex)
        {
            return (null, F(Messages.HostBackup_PbsUnreadable, datacenter.Name, ex.Message));
        }

        var usable = configs.Where(c => c.Type == "pbs" && c.Disable != 1 && c.Accepts("backup") && !string.IsNullOrWhiteSpace(c.Datastore)).ToList();
        if (HostBackupRules.ChooseStorage(datacenter.BackupDefaults.Storage, [.. usable.Select(c => c.Storage)]) is not { } chosen)
            return (null, F(Messages.HostBackup_NoPbsStorage, datacenter.Name));
        var storage = usable.First(c => c.Storage == chosen);
        var server = (await pbsServers.GetAllAsync(ct)).FirstOrDefault(s => PbsWriterMatcher.Matches(s, storage.Server, storage.Port, storage.Fingerprint));
        if (server is null)
            return (null, F(Messages.HostBackup_PbsUnknown, storage.Server, storage.Storage));
        var url = Uri.TryCreate(server.ApiUrl, UriKind.Absolute, out var parsed) ? parsed : null;
        var repository = HostBackupRules.Repository(server.TokenId, url?.Host ?? storage.Server, url?.Port ?? storage.Port ?? PbsWriterMatcher.DefaultPort,
            storage.Datastore);
        return (new HostBackupTarget(server, storage.Datastore!.Trim(), storage.Namespace?.Trim() ?? "", repository, server.TlsFingerprint ?? storage.Fingerprint),
            null);
    }

    /// <summary>Where the copies go: PBS server (token), datastore, namespace, proxmox-backup-client repository (null: unusable), fingerprint.</summary>
    private sealed record HostBackupTarget(DatacenterRecord Server, string Datastore, string Namespace, string? Repository, string? Fingerprint)
    {
        /// <summary>Never the token secret, not even in a log.</summary>
        public override string ToString() => $"{nameof(HostBackupTarget)} {{ Server = {Server.Name}, Datastore = {Datastore}, Namespace = {Namespace} }}";
    }
}

/// <summary>
///     Night backup of the hosts: at the set time ("Host backup: time"), each reached node that does not have its copy yet
///     since the slot; reads the setting again at least every 10 minutes. An API started after the slot catches up the day's copy.
/// </summary>
internal sealed class HostBackupScheduler(
    IHostBackupService backups,
    ISettingsService settings,
    TimeProvider time,
    ILogger<HostBackupScheduler> logger) : BackgroundService
{
    /// <summary>Reread of the setting (time, enabled): not a configurable delay, just the pace at which a change is taken into account.</summary>
    private static readonly TimeSpan _Recheck = TimeSpan.FromMinutes(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var next = HostBackupRules.NextSlot(time.GetUtcNow(), time.LocalTimeZone,
                    HostBackupRules.ParseTime(settings.GetText(SauvegardeHoteSettings.Time), new TimeOnly(3, 10)));
                var wait = next - time.GetUtcNow();
                await Task.Delay(wait < _Recheck ? wait + TimeSpan.FromSeconds(1) : _Recheck, time, stoppingToken);
                try
                {
                    await backups.RunNightlyAsync(stoppingToken);
                }
                // Any error (database unavailable…): an exception that got out of here would stop the API; new try on the next round.
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogError(ex, "Sauvegarde de nuit des hôtes en échec, nouvel essai dans {Interval}", _Recheck);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // API shutdown.
        }
    }
}
