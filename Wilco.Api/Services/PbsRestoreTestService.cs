using System.Globalization;
using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     "Test the restore" of a PBS group: the latest backup restored into a temporary VM (free number, marked name,
///     network cards disconnected), started, observed (QEMU agent within the set delay), then stopped and deleted even on failure.
///     Invariants: the original VM is never touched, never a number already taken, never a connected network, the temporary VM always deleted
///     (otherwise the next test of the datacenter deletes it first; only a machine that bears the marked name is stopped or deleted).
/// </summary>
public interface IPbsRestoreTestService
{
    /// <summary>Launches the test (a job) on the latest backup of the group, through the given datacenter.</summary>
    Task<OperationResult> StartAsync(string datacenterId, string serverId, string store, string? ns, PbsRestoreTestRequest request, AppUser user,
        CancellationToken ct);

    /// <summary>Latest tests of the group through this datacenter, the most recent first.</summary>
    Task<IReadOnlyList<PbsRestoreTestDto>> ListAsync(string datacenterId, string serverId, string store, string? ns, string backupType, string backupId,
        CancellationToken ct);
}

internal sealed class PbsRestoreTestService(
    IDbContextFactory<WilcoDbContext> contexts,
    IPbsRestoreService restore,
    IPbsService pbs,
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    IGuestOperationsService guests,
    IArmingService arming,
    IJobRunner jobs,
    ISettingsService settings,
    IAccessContext access,
    TimeProvider time,
    ILogger<PbsRestoreTestService> logger) : IPbsRestoreTestService
{
    private static readonly TimeSpan _Poll = TimeSpan.FromSeconds(5);

    public async Task<IReadOnlyList<PbsRestoreTestDto>> ListAsync(string datacenterId, string serverId, string store, string? ns, string backupType,
        string backupId, CancellationToken ct)
    {
        var space = PbsContentRules.Namespace(ns);
        // Like "Restore": a partial scope only reads the tests of a machine it covers.
        var backups = access.Scope(Capabilities.VmBackups);
        if (!backups.CoversDatacenter(datacenterId))
        {
            var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
            var holder = PbsRestoreRules.GuestTypeOf(backupType) is { } type
                         && int.TryParse(backupId, NumberStyles.None, CultureInfo.InvariantCulture, out var vmId)
                ? (await inventory.GetGuestsAsync(datacenter, ct)).FirstOrDefault(g => g.VmId == vmId && g.Type == type)
                : null;
            if (holder is null || !backups.CoversGuest(datacenter.Id, holder.VmId, holder.Pool))
                return [];
        }

        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.PbsRestoreTests.AsNoTracking()
            .Where(r => r.DatacenterId == datacenterId && r.ServerId == serverId && r.Store == store && r.Namespace == space && r.BackupType == backupType
                        && r.BackupId == backupId)
            .OrderByDescending(r => r.StartedAt).Take(5).ToListAsync(ct);
        return [.. rows.Select(ToDto)];
    }

    public async Task<OperationResult> StartAsync(string datacenterId, string serverId, string store, string? ns, PbsRestoreTestRequest request, AppUser user,
        CancellationToken ct)
    {
        if (PbsRestoreRules.GuestTypeOf(request.BackupType) is not { } type)
            throw ApiException.Validation(Messages.Pbs_Validation_BackupType);
        // A backup being written has no size yet (no manifest): never tested.
        var latest = (await pbs.GetAllSnapshotsAsync(serverId, store, ns, request.BackupType, request.BackupId, ct)).Where(s => s.Size > 0).MaxBy(s => s.Time)
                     ?? throw ApiException.InvalidState(Messages.PbsRestoreTest_NoBackup);
        // Same checks as "Restore" (scope, datacenter that writes to this datastore, backup read again), then creation required.
        var options = await restore.GetOptionsAsync(datacenterId, serverId, store, ns, request.BackupType, request.BackupId, latest.Time, ct);
        if (!options.CanCreate)
            throw ApiException.Forbidden(F(Messages.PbsRestore_OriginDenied,
                PbsOperationRules.Label(request.BackupType, request.BackupId)));
        // Storage with a key, plaintext backup: Proxmox would refuse the restore; refused outright, without a job or a half-made VM.
        if (options.KeyRefused)
            throw ApiException.InvalidState(Messages.PbsRestore_KeyRefused);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        await clients.EnsureArmedAsync(datacenter, user, OperationCodes.ForTool(ToolIds.PbsRestoreTest), ct);
        var (node, storage) = PbsRestoreTestRules.Target(options)
                              ?? throw ApiException.InvalidState(F(Messages.PbsRestoreTest_NoTarget, datacenter.Name));

        await using var db = await contexts.CreateDbContextAsync(ct);
        // "A test already running" check and insertion in a single action per datacenter: two requests together do not both start.
        var gate = _Gates.GetOrAdd(datacenter.Id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            return await StartLockedAsync(db, datacenter, serverId, store, ns, request, user, type, latest, options, node, storage, ct);
        }
        finally
        {
            gate.Release();
        }
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> _Gates = new(StringComparer.Ordinal);

    private async Task<OperationResult> StartLockedAsync(WilcoDbContext db, DatacenterRecord datacenter, string serverId, string store, string? ns,
        PbsRestoreTestRequest request, AppUser user, GuestType type, PbsSnapshotDto latest, PbsRestoreOptionsDto options, string node, string storage,
        CancellationToken ct)
    {
        if (await db.PbsRestoreTests.AnyAsync(r => r.DatacenterId == datacenter.Id && r.Status == PbsRestoreTestStatus.Running, ct))
            throw ApiException.InvalidState(F(Messages.PbsRestoreTest_Running, datacenter.Name));
        // Number drawn from /cluster/nextid, distinct from that of the backup and of any known machine.
        var vmId = options.FirstFreeVmId;
        if (!PbsRestoreTestRules.IsSafeVmId(vmId, request.BackupId, (await inventory.GetGuestsAsync(datacenter, ct)).Select(g => g.VmId)))
            throw ApiException.InvalidState(F(Messages.PbsRestoreTest_UnsafeVmId, vmId));
        var leftovers = await db.PbsRestoreTests.Where(r => r.DatacenterId == datacenter.Id && !r.Cleaned && r.Status != PbsRestoreTestStatus.Running)
            .ToListAsync(ct);

        var id = Guid.NewGuid().ToString("N");
        var marker = PbsRestoreTestRules.MarkerName(id);
        var label = PbsOperationRules.Label(request.BackupType, request.BackupId);
        var row = new PbsRestoreTestRow
        {
            Id = id, DatacenterId = datacenter.Id, DatacenterName = datacenter.Name, ServerId = serverId, Store = store,
            Namespace = PbsContentRules.Namespace(ns), BackupType = request.BackupType, BackupId = request.BackupId, BackupTime = latest.Time,
            TempVmId = vmId, TempName = marker, Node = node, StartedAt = time.GetUtcNow(), Status = PbsRestoreTestStatus.Running, By = user.Email
        };
        db.PbsRestoreTests.Add(row);
        await db.SaveChangesAsync(ct);

        var state = new RunState(type == GuestType.Qemu);
        var steps = new List<JobStep>();
        foreach (var old in leftovers)
            steps.AddRange(CleanupSteps(datacenter, old.Id, old.TempVmId, old.TempName, user, null));
        // Leftovers of past tests that the database does not retain (cleanup wrongly reported as successful): every machine with the marked name,
        // never another.
        foreach (var (orphanId, orphanName) in await OrphansAsync(datacenter, leftovers.Select(l => l.TempVmId), vmId, ct))
            steps.AddRange(CleanupSteps(datacenter, "", orphanId, orphanName, user, null));
        var source = PbsRestoreRules.Source(options.BackupName, label, TimeZoneInfo.ConvertTime(latest.Time, time.LocalTimeZone));
        steps.Add(new JobStep(F(Messages.PbsRestoreTest_Step_Restore, source, vmId), async (_, token) => await RestoreAsync(datacenter, node, type, vmId,
            options.VolId, label, source, marker, storage, user, token), _ => Mark(() => state.Restored = true)) { Guard = true });
        steps.Add(new JobStep(F(Messages.PbsRestoreTest_Step_Network, marker), async (_, token) =>
        {
            await UnplugAsync(datacenter, vmId, marker, state, user, token);
            return null;
        }) { Guard = true });
        steps.Add(new JobStep(F(Messages.PbsRestoreTest_Step_Start, marker), async (_, token) =>
        {
            if (!state.Unplugged)
                throw new InvalidOperationException(Messages.PbsRestoreTest_FailNetwork);
            arming.KeepArmed(user.ArmingId, datacenter);
            return (await guests.PowerAsync(datacenter.Id, vmId, PowerAction.Start, user, token)).Upid;
        }, _ => Mark(() => state.Started = true)) { Guard = true });
        steps.Add(new JobStep(F(Messages.PbsRestoreTest_Step_Check, marker), async (step, token) =>
        {
            await CheckAsync(datacenter, vmId, marker, state, user, token);
            await step.ReportAsync(state.Message);
            return null;
        }) { Guard = true, MaxDuration = TimeSpan.FromSeconds(settings.GetInteger(PbsSettings.RestoreTestAgentSeconds) + 120) });
        steps.AddRange(CleanupSteps(datacenter, id, vmId, marker, user, state));
        steps.Add(new JobStep(Messages.PbsRestoreTest_Step_Record, async (_, token) =>
        {
            await RecordAsync(id, state);
            return null;
        }) { Closing = true, Always = true });

        JobDto? job = null;
        try
        {
            job = await jobs.StartAsync(ToolIds.PbsRestoreTest, F(Messages.PbsRestoreTest_Title, source), datacenter, user, steps, 1);
            row.JobId = job.Id;
            await db.SaveChangesAsync(CancellationToken.None);
            return new OperationResult { Job = job, OperationNumber = job.OperationNumber };
        }
        catch when (job is null)
        {
            // Only when nothing started: the job running writes its result in this row.
            db.PbsRestoreTests.Remove(row);
            await db.SaveChangesAsync(CancellationToken.None);
            throw;
        }
    }

    /// <summary>Restore to the temporary number (never the original one), without start, cards disconnected by default, new MACs.</summary>
    private async Task<string?> RestoreAsync(DatacenterRecord datacenter, string node, GuestType type, int vmId, string volId, string label, string source,
        string marker, string storage, AppUser user, CancellationToken ct)
    {
        arming.KeepArmed(user.ArmingId, datacenter);
        // Checked again just before writing: number free in the cluster (400 otherwise); Proxmox also refuses to overwrite an existing machine (no
        // force).
        await VmIds.EnsureFreeAsync(clients.CreateReader(datacenter), vmId, ct);
        var result = await guests.RestoreToNewAsync(datacenter.Id, node, type, vmId, volId, label, source, false, marker, storage, true, user, ct,
            isCopy: true, regenerateMac: true, extras: new RestoreExtras([], [], CleanHalf: true));
        if (result.Upid is not null || result.Job is not { } queued)
            return result.Upid;
        // Restore queue: wait for the end of the job that is restoring.
        while (await jobs.GetAsync(queued.Id, ct) is { State: JobState.Pending or JobState.Running })
            await Task.Delay(_Poll, time, ct);
        if (await jobs.GetAsync(queued.Id, ct) is not { State: JobState.Ok })
            throw new InvalidOperationException(Messages.PbsRestoreTest_FailRestore);
        return null;
    }

    /// <summary>Every netN card disconnected (link_down=1), protection removed; read again afterwards, otherwise no start.</summary>
    private async Task UnplugAsync(DatacenterRecord datacenter, int vmId, string marker, RunState state, AppUser user, CancellationToken ct)
    {
        arming.KeepArmed(user.ArmingId, datacenter);
        inventory.Invalidate(datacenter.Id);
        var config = await OurConfigAsync(datacenter, vmId, marker, ct)
                     ?? throw new InvalidOperationException(F(Messages.PbsRestoreTest_NotOurs, vmId, marker));
        foreach (var gesture in PbsRestoreTestRules.UnplugPlan(config))
        {
            if (gesture == "protection")
                await guests.SetProtectionAsync(datacenter.Id, vmId, false, user, ct);
            else
                await guests.SetNicLinkAsync(datacenter.Id, vmId, gesture, false, user, ct);
        }

        var reread = await OurConfigAsync(datacenter, vmId, marker, ct)
                     ?? throw new InvalidOperationException(F(Messages.PbsRestoreTest_NotOurs, vmId, marker));
        if (PbsRestoreTestRules.LinkedNets(reread) is { Count: > 0 } linked)
            throw new InvalidOperationException(F(Messages.PbsRestoreTest_StillLinked, ObjectList.Block(linked)));
        state.AgentExpected = state.Qemu && PbsRestoreTestRules.AgentEnabled(reread);
        state.Unplugged = true;
    }

    /// <summary>The VM runs, then (VM with agent) the agent answers, within the set delay.</summary>
    private async Task CheckAsync(DatacenterRecord datacenter, int vmId, string marker, RunState state, AppUser user, CancellationToken ct)
    {
        var seconds = settings.GetInteger(PbsSettings.RestoreTestAgentSeconds);
        var deadline = time.GetUtcNow().AddSeconds(seconds);
        var started = time.GetUtcNow();
        while (time.GetUtcNow() < deadline)
        {
            arming.KeepArmed(user.ArmingId, datacenter);
            if (await LocateAsync(datacenter, vmId, ct) is { } place && PbsRestoreTestRules.IsOurs(place.Name, marker) && place.Running
                && (!state.AgentExpected || await PingAsync(datacenter, place.Node, vmId, user, ct)))
            {
                state.Answered = true;
                var took = PbsRestoreTestRules.Took(time.GetUtcNow() - started);
                state.Message = F(state.AgentExpected ? Messages.PbsRestoreTest_Ok : Messages.PbsRestoreTest_OkNoAgent, took);
                return;
            }

            await Task.Delay(_Poll, time, ct);
        }

        throw new InvalidOperationException(F(state.AgentExpected ? Messages.PbsRestoreTest_NoAnswer : Messages.PbsRestoreTest_NotRunning, seconds));
    }

    private async Task<bool> PingAsync(DatacenterRecord datacenter, string node, int vmId, AppUser user, CancellationToken ct)
    {
        try
        {
            await clients.CreateWriter(datacenter, user).PostAsync($"nodes/{Uri.EscapeDataString(node)}/qemu/{vmId}/agent/ping", null, ct);
            return true;
        }
        catch (ProxmoxApiException ex)
        {
            logger.LogDebug("Test de restauration : agent de {VmId} pas encore joignable : {Message}", vmId, ex.Message);
            return false;
        }
    }

    /// <summary>
    ///     Forced stop then deletion, closing steps always attempted; only if the machine at the number bears the marked name (name read in
    ///     its configuration, never in a cached list). A deletion only succeeds once the machine has disappeared (read again), otherwise the step
    ///     fails.
    /// </summary>
    private IEnumerable<JobStep> CleanupSteps(DatacenterRecord datacenter, string testId, int vmId, string marker, AppUser user, RunState? state)
    {
        yield return new JobStep(F(Messages.PbsRestoreTest_Step_Stop, marker, vmId), async (_, token) =>
        {
            arming.KeepArmed(user.ArmingId, datacenter);
            return await LocateAsync(datacenter, vmId, token) is { Running: true } place && PbsRestoreTestRules.IsOurs(place.Name, marker)
                ? (await guests.PowerAsync(datacenter.Id, vmId, PowerAction.Stop, user, token)).Upid
                : null;
        }) { Closing = state is not null, Always = true };
        var destroyed = false;
        yield return new JobStep(F(Messages.PbsRestoreTest_Step_Delete, marker, vmId), async (_, token) =>
        {
            arming.KeepArmed(user.ArmingId, datacenter);
            destroyed = false;
            if (await LocateAsync(datacenter, vmId, token) is not { } place || !PbsRestoreTestRules.IsOurs(place.Name, marker))
                return null;
            inventory.Invalidate(datacenter.Id);
            // Protection set (disconnection failed): the deletion would be refused.
            if (await ConfigAsync(datacenter, place.Node, place.Type, vmId, token) is { } config && PbsRestoreTestRules.IsProtected(config))
                await guests.SetProtectionAsync(datacenter.Id, vmId, false, user, token);
            destroyed = true;
            return (await guests.DestroyAsync(datacenter.Id, vmId, user, token)).Upid;
        }, async token =>
        {
            // Task finished: the machine must have disappeared (read again until the set delay), otherwise the step fails and the test stays "to clean
            // up".
            if (destroyed && !await GoneAsync(datacenter, vmId, marker, token))
                throw new InvalidOperationException(F(Messages.PbsRestoreTest_StillThere, marker, vmId));
            if (state is not null)
                state.Deleted = true;
            await MarkCleanedAsync(testId, token);
        }) { Closing = state is not null, Always = true };
    }

    /// <summary>
    ///     No machine left at the given number bearing the marked name, observed at the source (short wait: the cluster list follows with a delay).
    /// </summary>
    private async Task<bool> GoneAsync(DatacenterRecord datacenter, int vmId, string marker, CancellationToken ct)
    {
        var attempts = PbsRestoreTestRules.GoneAttempts(settings.GetInteger(PbsSettings.RestoreTestGoneSeconds), _Poll);
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            if (await LocateAsync(datacenter, vmId, ct) is not { } place || !PbsRestoreTestRules.IsOurs(place.Name, marker))
                return true;
            await Task.Delay(_Poll, time, ct);
        }

        return false;
    }

    /// <summary>
    ///     Machine at the given number, read at the source (cluster/resources): node, type, running; null if it does not exist. The name is that of
    ///     the configuration (fresh): the cluster list keeps "qemu-&lt;n°&gt;" for a moment after a creation.
    /// </summary>
    private async Task<(string Node, string Type, string? Name, bool Running)?> LocateAsync(DatacenterRecord datacenter, int vmId, CancellationToken ct)
    {
        var resources = await clients.CreateReader(datacenter).GetAsync<List<JsonElement>>("cluster/resources",
            new Dictionary<string, string?> { ["type"] = "vm" }, ct);
        foreach (var r in resources)
        {
            if (!r.TryGetProperty("vmid", out var id) || !id.TryGetInt32(out var found) || found != vmId)
                continue;
            var node = r.GetProperty("node").GetString() ?? "";
            var type = r.TryGetProperty("type", out var t) && t.GetString() == "lxc" ? "lxc" : "qemu";
            var listed = r.TryGetProperty("name", out var n) ? n.GetString() : null;
            var config = await ConfigAsync(datacenter, node, type, vmId, ct);
            return (node, type, PbsRestoreTestRules.FreshName(listed, config?.GetValueOrDefault("name") ?? config?.GetValueOrDefault("hostname")),
                r.TryGetProperty("status", out var s) && s.GetString() == "running");
        }

        return null;
    }

    /// <summary>Configuration read at the source; null if Proxmox does not give it (machine gone in the meantime).</summary>
    private async Task<IReadOnlyDictionary<string, string?>?> ConfigAsync(DatacenterRecord datacenter, string node, string type, int vmId, CancellationToken ct)
    {
        try
        {
            var json = await clients.CreateReader(datacenter).GetAsync<JsonElement>($"nodes/{Uri.EscapeDataString(node)}/{type}/{vmId}/config", null, ct);
            return json.EnumerateObject().ToDictionary(p => p.Name,
                p => p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : p.Value.ToString(), StringComparer.Ordinal);
        }
        catch (ProxmoxApiException ex)
        {
            logger.LogDebug("Test de restauration : configuration de {VmId} illisible : {Message}", vmId, ex.Message);
            return null;
        }
    }

    /// <summary>Configuration of the machine at the given number if it bears the marked name; null otherwise (never touched).</summary>
    private async Task<IReadOnlyDictionary<string, string?>?> OurConfigAsync(DatacenterRecord datacenter, int vmId, string marker, CancellationToken ct)
    {
        if (await LocateAsync(datacenter, vmId, ct) is not { } place || !PbsRestoreTestRules.IsOurs(place.Name, marker))
            return null;
        return await ConfigAsync(datacenter, place.Node, place.Type, vmId, ct);
    }

    /// <summary>Machines marked "wilco-test-restau-…" of the datacenter that belong to no known test: leftovers of old tests.</summary>
    private async Task<IReadOnlyList<(int VmId, string Name)>> OrphansAsync(DatacenterRecord datacenter, IEnumerable<int> handled, int newVmId, CancellationToken ct)
    {
        var resources = await clients.CreateReader(datacenter).GetAsync<List<JsonElement>>("cluster/resources",
            new Dictionary<string, string?> { ["type"] = "vm" }, ct);
        var listed = new List<(int, string?)>();
        foreach (var r in resources)
        {
            if (r.TryGetProperty("vmid", out var id) && id.TryGetInt32(out var vmId))
                listed.Add((vmId, r.TryGetProperty("name", out var n) ? n.GetString() : null));
        }

        return PbsRestoreTestRules.Orphans(listed, handled, newVmId);
    }

    private async Task MarkCleanedAsync(string testId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        await db.PbsRestoreTests.Where(r => r.Id == testId).ExecuteUpdateAsync(u => u.SetProperty(r => r.Cleaned, true), ct);
    }

    private async Task RecordAsync(string testId, RunState state)
    {
        var status = PbsRestoreTestRules.Status(state.Restored, state.Unplugged, state.Started, state.Answered);
        var message = PbsRestoreTestRules.FailedStage(state.Restored, state.Unplugged, state.Started, state.Answered) switch
        {
            null => state.Message,
            "restore" => Messages.PbsRestoreTest_FailRestore,
            "network" => Messages.PbsRestoreTest_FailNetwork,
            "start" => Messages.PbsRestoreTest_FailStart,
            _ => Messages.PbsRestoreTest_FailAgent
        };
        await using var db = await contexts.CreateDbContextAsync(CancellationToken.None);
        var now = time.GetUtcNow();
        await db.PbsRestoreTests.Where(r => r.Id == testId).ExecuteUpdateAsync(u => u
            .SetProperty(r => r.Status, status).SetProperty(r => r.Message, message).SetProperty(r => r.FinishedAt, now)
            .SetProperty(r => r.Cleaned, r => r.Cleaned || state.Deleted), CancellationToken.None);
        logger.LogInformation("Test de restauration {Id} : {Status} ({Message})", testId, status, message);
    }

    private static Task Mark(Action set)
    {
        set();
        return Task.CompletedTask;
    }

    internal static PbsRestoreTestDto ToDto(PbsRestoreTestRow r) => new()
    {
        Id = r.Id, DatacenterId = r.DatacenterId, DatacenterName = r.DatacenterName, BackupType = r.BackupType, BackupId = r.BackupId,
        BackupTime = r.BackupTime, TempVmId = r.TempVmId, Node = r.Node, StartedAt = r.StartedAt, FinishedAt = r.FinishedAt, Status = r.Status,
        Message = r.Message, Cleaned = r.Cleaned, By = r.By
    };

    /// <summary>Steps passed by a test (written by the job steps, read by the last one).</summary>
    private sealed class RunState(bool qemu)
    {
        public bool Qemu { get; } = qemu;
        public bool AgentExpected { get; set; }
        public bool Restored { get; set; }
        public bool Unplugged { get; set; }
        public bool Started { get; set; }
        public bool Answered { get; set; }
        public bool Deleted { get; set; }
        public string Message { get; set; } = "";
    }
}

/// <summary>
///     At API startup: a test left "in progress" was interrupted; noted as failed, its temporary VM remains to be deleted (the
///     next test of the datacenter deletes it first, armed: no write to Proxmox without arming).
/// </summary>
internal sealed class PbsRestoreTestRecovery(IDbContextFactory<WilcoDbContext> contexts, TimeProvider time, ILogger<PbsRestoreTestRecovery> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using var db = await contexts.CreateDbContextAsync(stoppingToken);
            var now = time.GetUtcNow();
            var count = await db.PbsRestoreTests.Where(r => r.Status == PbsRestoreTestStatus.Running).ExecuteUpdateAsync(u => u
                .SetProperty(r => r.Status, PbsRestoreTestStatus.Failed).SetProperty(r => r.Message, Messages.PbsRestoreTest_Interrupted)
                .SetProperty(r => r.FinishedAt, now), stoppingToken);
            if (count > 0)
                logger.LogWarning("{Count} test(s) de restauration interrompu(s) : VM temporaire supprimée au prochain test du datacenter", count);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Tests de restauration interrompus : relecture impossible");
        }
    }
}
