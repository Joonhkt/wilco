using Entities.Settings;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>Grouped actions on a batch of VMs: power, HA, snapshots, migration, backup, targets checked.</summary>
internal sealed partial class GuestOperationsService
{
    public Task<BulkPowerResult> BulkPowerAsync(BulkPowerRequest request, AppUser user, CancellationToken ct)
    {
        if (request.Action != PowerAction.Start)
            RequireShown(request.Targets);
        var shutdown = CheckedShutdown(request);
        return RunBulkAsync(request.Targets, (target, token) => PowerAsync(target.DatacenterId, target.VmId, request.Action, shutdown, user, token), ct,
            harmless: request.Action == PowerAction.Start, launch: (user, count => string.Format(CultureInfo.CurrentCulture, Messages.Job_BulkPower_Title, ActionWords.Of(request.Action), count)));
    }

    public Task<JobDto> BulkPowerJobAsync(BulkPowerRequest request, AppUser user, CancellationToken ct)
    {
        if (request.Action != PowerAction.Start)
            RequireShown(request.Targets);
        var shutdown = CheckedShutdown(request);
        return StartBulkJobAsync(ToolIds.BulkPower, request.Targets,
            count => string.Format(CultureInfo.CurrentCulture, Messages.Job_BulkPower_Title, ActionWords.Of(request.Action), count),
            async (target, context, token) =>
            {
                var result = await PowerAsync(target.DatacenterId, target.VmId, request.Action, shutdown, user, token);
                if (request.Action == PowerAction.Reboot && result.Upid is { } upid)
                {
                    await context.FollowAsync(upid);
                    await EnsureRestartedAsync(target.DatacenterId, target.VmId, upid, token);
                }

                return result;
            }, user, ct,
            request.Action.ToString().ToLowerInvariant(), startup: request.Action == PowerAction.Start ? (request.WholeNode ? StartupScope.WholeNode : StartupScope.Guests) : null);
    }

    /// <summary>Delay and forced cut of a grouped action: refused before anything is sent if out of bounds; null without a choice.</summary>
    private static ShutdownOptions? CheckedShutdown(BulkPowerRequest request)
    {
        var options = ShutdownRules.Of(request.TimeoutSeconds, request.ForceStop);
        if (ProxmoxValidator.Shutdown(request.Action, options) is { } error)
            throw ApiException.Validation(error);
        return options;
    }

    /// <summary>HA "disabled" stops the VM, "removed" takes its safeguard away: only the machine shown, never another one under its number.</summary>
    private static IReadOnlyList<GuestTarget> HaTargets(BulkHaRequest request)
    {
        if (request.Action is BulkHaAction.Disabled or BulkHaAction.Remove)
            RequireShown(request.Targets);
        return request.Targets;
    }

    private static IReadOnlyList<GuestTarget> ProtectionTargets(BulkProtectionRequest request)
    {
        if (!request.Protected)
            RequireShown(request.Targets);
        return request.Targets;
    }

    public Task<JobDto> BulkHaJobAsync(BulkHaRequest request, AppUser user, CancellationToken ct) =>
        StartBulkJobAsync(ToolIds.BulkHa, HaTargets(request),
            count => string.Format(CultureInfo.CurrentCulture, Messages.Job_BulkHa_Title, count, HaLabel(request.Action)),
            async (target, step, token) =>
            {
                // Put under HA: a VM already under HA (re-read just before) is left aside, never modified.
                if (request.Action == BulkHaAction.Add && await IsUnderHaAsync(target, token))
                {
                    await step.ReportAsync(Messages.Job_BulkHa_AlreadyHa);
                    return null;
                }

                return await (request.Action switch
                {
                    BulkHaAction.Add => AddHaAsync(target.DatacenterId, target.VmId, user, token),
                    BulkHaAction.Remove => RemoveHaAsync(target.DatacenterId, target.VmId, user, token),
                    BulkHaAction.Ignored => SetHaStateAsync(target.DatacenterId, target.VmId, HaRequestedState.Ignored, user, token),
                    _ => SetHaStateAsync(target.DatacenterId, target.VmId, HaRequestedState.Disabled, user, token)
                });
            }, user, ct);

    public Task<JobDto> BulkSnapshotJobAsync(BulkSnapshotRequest request, AppUser user, CancellationToken ct)
    {
        var name = request.Name.Trim();
        if ((ProxmoxValidator.SnapshotName(name) ?? ProxmoxValidator.Description(request.Description)) is { } error)
            throw ApiException.Validation(error);
        var snapshot = new SnapshotCreateRequest { Name = name, Description = request.Description, IncludeRam = request.IncludeRam };
        return StartBulkJobAsync(ToolIds.BulkSnapshot, request.Targets,
            count => string.Format(CultureInfo.CurrentCulture, count == 1 ? Messages.Job_BulkSnapshot_TitleOne : Messages.Job_BulkSnapshot_Title, count, name),
            async (target, _, token) => await CreateSnapshotAsync(target.DatacenterId, target.VmId, snapshot, user, token), user, ct,
            TokenArmingRules.Snapshot);
    }

    private static string HaLabel(BulkHaAction action) => action switch
    {
        BulkHaAction.Add => Messages.Ui_BulkHa_Add,
        BulkHaAction.Remove => Messages.Ui_BulkHa_Remove,
        BulkHaAction.Ignored => Messages.Ui_BulkHa_Ignored,
        _ => Messages.Ui_BulkHa_Disabled
    };

    /// <summary>
    ///     Grouped action as a job (VMs of the same datacenter): one "name (VMID)" step per VM, a few at a time (parallel grouped actions
    ///     setting); each step goes through the unit operation (refusal, waiting for a locked VM, audit). A start
    ///     (<paramref name="startup" />) follows the Proxmox startup order: groups by order, "up" pause, node delay for "all
    ///     the node's VMs".
    /// </summary>
    private async Task<JobDto> StartBulkJobAsync(string tool, IReadOnlyList<GuestTarget> requested, Func<int, string> title,
        Func<GuestTarget, JobStepContext, CancellationToken, Task<OperationResult?>> operation, AppUser user, CancellationToken ct,
        string? gesture = null, StartupScope? startup = null)
    {
        var targets = CheckBulkTargets(requested);
        var datacenterId = SingleDatacenter(targets);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var guests = (await inventory.GetGuestsAsync(datacenter, ct)).ToDictionary(g => g.VmId);
        TokenArmingWrite? Write(GuestTarget t) => gesture is null ? null : new TokenArmingWrite(gesture, t.VmId, null);
        // Start (the only action with a startup order): without risk, a machine without a marker starts even at the end of a long queue.
        var gate = await ConfirmShownAsync(targets, ct, harmless: startup is not null);
        JobStep Step(GuestTarget t) => new(
            guests.GetValueOrDefault(t.VmId) is { } guest ? $"{guest.Name} ({t.VmId})" : t.VmId.ToString(CultureInfo.InvariantCulture),
            async (context, token) =>
            {
                await gate.PassAsync(t, token);
                return (await operation(t, context, token))?.Upid;
            })
        {
            TokenWrite = Write(t)
        };
        IReadOnlyList<JobStep> steps = startup is { } scope
            ? StartupOrderSteps.Flat(await StartupPlanAsync(datacenter, guests, targets, scope == StartupScope.WholeNode, ct), Step, Write, time)
            : [.. targets.Select(Step)];
        return await jobs.StartAsync(tool, title(targets.Count), datacenter, user, steps,
            (int)Math.Max(1, settings.GetInteger(OperationsSettings.BulkParallelism)), $"/inventory?dc={Uri.EscapeDataString(datacenterId)}");
    }

    /// <summary>Step line of a migration with local disks: "…, disks on S" (operation page).</summary>
    internal static async Task<string?> ArrivedAsync(JobStepContext context, string label, OperationResult result)
    {
        if (result.Arrival is { } arrival)
            await context.RenameAsync(label + string.Format(CultureInfo.CurrentCulture, Messages.Migration_DisksOn, arrival));
        return result.Upid;
    }

    /// <summary>Rights of a limited account taken at the launch of a bulk migration, re-read by each step.</summary>
    private sealed record BulkLimit(AccessScope Migrate, AccessScope Infrastructure);

    /// <summary>
    ///     Target of a bulk migration step: named node rechecked with the rights of the limited launcher (otherwise unknown node, without
    ///     name); "(auto)" = the freest allowed target for this VM.
    /// </summary>
    private async Task<string> BulkTargetAsync(string datacenterId, int vmId, BulkMigrateRequest request, BulkLimit? limit, CancellationToken ct)
    {
        if (request.TargetNode != ResourceScopeRules.AutoNodeAlias)
        {
            return limit is null || limit.Infrastructure.CoversNode(datacenterId, request.TargetNode) ? request.TargetNode
                : throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Error_Migration_UnknownNode, Messages.Maintenance_Hidden_Node));
        }

        var plan = await BuildMigrationPlanAsync(await inventory.FindGuestAsync(datacenterId, vmId, ct), ct, null, MigrationStorageRules.UserReserve(request.OverrideReserve));
        return ResourceScopeRules.MigrationAutomaticNode(plan.Candidates,
                   n => limit is null || ResourceScopeRules.NodeAllowed(limit.Migrate, limit.Infrastructure, datacenterId, n))
               ?? throw ApiException.InvalidState(Messages.Error_Migration_NoAutoTarget);
    }

    public async Task<JobDto> BulkMigrateAsync(BulkMigrateRequest request, AppUser user, CancellationToken ct)
    {
        RequireShown(request.Targets);
        var auto = request.TargetNode == ResourceScopeRules.AutoNodeAlias;
        if (!auto && ProxmoxValidator.NodeName(request.TargetNode) is { } error)
            throw ApiException.Validation(error);
        if (!string.IsNullOrEmpty(request.TargetStorage) && ProxmoxValidator.StorageId(request.TargetStorage) is { } storageError)
            throw ApiException.Validation(storageError);
        var targets = CheckLotTargets(request.Targets);
        var datacenterId = SingleDatacenter(targets, Messages.Error_BulkMigration_OneDatacenter);
        // Destination storage within their object groups, as for a single migration (403 traced), before the job.
        if (!string.IsNullOrWhiteSpace(request.TargetStorage))
            await services.GetRequiredService<IResourceScope>().EnsureStorageAsync(Capabilities.VmMigrate, datacenterId, request.TargetStorage, ct);
        // A limited account only targets its nodes, or "(auto)"; another named node = unknown node, word for word, before the job.
        // Its rights are taken here: the step (outside a request, where everything is allowed) rechecks the target with them.
        var access = services.GetRequiredService<IAccessContext>();
        var infrastructure = access.Scope(Capabilities.Infrastructure);
        BulkLimit? limit = infrastructure.CoversDatacenter(datacenterId) ? null : new BulkLimit(access.Scope(Capabilities.VmMigrate), infrastructure);
        if (limit is not null && !auto && !infrastructure.CoversNode(datacenterId, request.TargetNode))
            throw UnknownTarget(datacenterId, request.TargetNode);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var guests = (await inventory.GetGuestsAsync(datacenter, ct)).ToDictionary(g => g.VmId);
        // A VM already on the target has nothing to do; each other one is a step, checked and audited at launch like a single migration.
        var moving = targets.Where(t => auto || !guests.TryGetValue(t.VmId, out var g) || g.Node != request.TargetNode).ToList();
        if (moving.Count == 0)
            throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Error_Migration_SameNode, request.TargetNode));
        var gate = await ConfirmShownAsync(moving, ct);
        var steps = moving.Select(t =>
        {
            var guest = guests.GetValueOrDefault(t.VmId);
            var label = guest is null ? $"{t.VmId} → {request.TargetNode}" : $"{guest.Name} ({t.VmId}) {guest.Node} → {request.TargetNode}";
            return new JobStep(label, async (context, token) => await ArrivedAsync(context, label, await PassedAsync(gate, t, token) ?? await MigrateAsync(datacenterId, t.VmId,
                new MigrateRequest
                {
                    // A single destination storage for all the VMs, revalidated VM by VM; ignored for a VM with shared disks.
                    Reserve = MigrationStorageRules.UserReserve(request.OverrideReserve),
                    TargetNode = await BulkTargetAsync(datacenterId, t.VmId, request, limit, token), Online = request.Online,
                    TargetStorage = string.IsNullOrWhiteSpace(request.TargetStorage) ? null : request.TargetStorage
                }, user, token)))
            {
                TokenWrite = new TokenArmingWrite(TokenArmingRules.Migrate, t.VmId, request.TargetNode)
            };
        }).ToList();
        var title = (steps.Count == 1
                        ? string.Format(CultureInfo.CurrentCulture, Messages.Job_BulkMigration_Title_One, request.TargetNode)
                        : string.Format(CultureInfo.CurrentCulture, Messages.Job_BulkMigration_Title, steps.Count, request.TargetNode))
                    + (string.IsNullOrWhiteSpace(request.TargetStorage) ? "" : string.Format(CultureInfo.CurrentCulture, Messages.Migration_DisksOn, request.TargetStorage));
        var parallelism = (int)Math.Max(1, settings.GetInteger(OperationsSettings.BulkParallelism));
        var origin = $"/inventory?dc={Uri.EscapeDataString(datacenterId)}";
        // More VMs than the grouped action cap: a single job, one subtask per batch, run one after the other; a
        // refusal does not stop the following batches.
        var lots = BulkLots.Split(steps, (int)Math.Max(1, settings.GetInteger(OperationsSettings.BulkMaxTargets)));
        // Mass action: only one at a time per cluster, reservation shared with maintenance and the tools; refusal audited,
        // with the name of the action in progress.
        if (!maintenances.TryReserve(datacenter.Id))
            throw await MassRefusedAsync(datacenter, user, string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_StartingOnDatacenter, datacenter.Name));
        try
        {
            if (MassGestureRules.Running(jobs.GetRecent(), datacenter.Id) is { } busy)
                throw await MassRefusedAsync(datacenter, user, MassGestureRules.Refusal(busy));
            if (lots.Count <= 1)
                return await jobs.StartAsync(ToolIds.Migration, title, datacenter, user, steps, parallelism, origin);
            var phases = lots.Select((lot, i) => JobPhase.Of(
                string.Format(CultureInfo.CurrentCulture, Messages.Job_BulkMigration_Lot, i + 1, lots.Count, lot.Count), lot, parallelism, blocking: false)).ToList();
            return await jobs.StartPhasesAsync(ToolIds.Migration, title, datacenter, user, phases, origin);
        }
        finally
        {
            maintenances.Release(datacenter.Id);
        }
    }

    /// <summary>Bulk migration refused (mass action in progress): traced on the datacenter, returned as 409.</summary>
    private async Task<ApiException> MassRefusedAsync(Data.DatacenterRecord datacenter, AppUser user, string reason)
    {
        await audit.LogAsync(user, AuditActions.Migrate, AuditEntityTypes.Datacenter, datacenter.Id, new AuditContext
        {
            EntityName = datacenter.Name, Datacenter = datacenter, Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_Tool_RefusedShort), ToolIds.Migration, reason)
        });
        return ApiException.Conflict(reason);
    }

    public async Task<BulkMigrationPlanDto> GetBulkMigrationPlanAsync(IReadOnlyList<GuestTarget> targets, CancellationToken ct)
    {
        var checkedTargets = CheckLotTargets(targets);
        var datacenterId = SingleDatacenter(checkedTargets, Messages.Error_BulkMigration_OneDatacenter);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var nodes = await inventory.GetNodesAsync(datacenter, ct);
        var guests = new List<BulkMigrationGuest>();
        var localBytes = new List<(string Node, long Bytes, bool Running, IReadOnlyList<string> Storages)>();
        foreach (var target in checkedTargets)
        {
            var context = await inventory.FindGuestAsync(datacenterId, target.VmId, ct);
            var constraints = await ReadMigrationConstraintsAsync(context, ct);
            guests.Add(new BulkMigrationGuest(context.Guest.Name, context.Guest.Node, context.Guest.IsRunning, context.Guest.MemUsed, context.Guest.MemTotal,
                context.Guest.HaState is not null, constraints.Placement, constraints.LocalResources, constraints.LocalDisks,
                context.Guest.Type == GuestType.Lxc));
            if (constraints.LocalStorages.Count > 0 && constraints.LocalResources.Count == 0)
                localBytes.Add((context.Guest.Node, constraints.LocalBytes, context.Guest.IsRunning, constraints.LocalStorages));
        }

        // A limited account only reads its target nodes and their RAM; without a member node, none ("(auto)").
        var plan = ResourceScopeRules.BulkMigrationPlan(BulkMigrationPlanner.Combine(guests, nodes.Select(n => new PlacementNode(n.Name, n.Online, n.MemUsed, n.MemTotal)),
            settings.PlacementReserve(datacenter)), services.GetRequiredService<IAccessContext>().Scope(Capabilities.Infrastructure), datacenterId);
        if (localBytes.Count == 0)
            return plan;
        // Local disks: destination storages offered per node, those that have room for the disks of the VMs leaving from them.
        // Only those of the object groups of the caller.
        var storages = ResourceScopeRules.Storages(await inventory.GetStoragesAsync(datacenter, ct),
            services.GetRequiredService<IResourceScope>().Of(Capabilities.VmMigrate), datacenterId, s => s.Storage);
        return plan with
        {
            Candidates = [.. plan.Candidates.Select(c => c with
            {
                // One storage for all: a stopped VM only takes one of the type of its own, as in the window of a single VM.
                StorageChoices =
                [
                    .. MigrationStorageRules.FittingChoices(c.Node, storages, localBytes.Where(l => l.Node != c.Node).Sum(l => l.Bytes))
                        .Where(s => localBytes.Where(l => l.Node != c.Node && !l.Running).All(l => MigrationStorageRules.SourceTypes(l.Storages, storages) is var types
                                                                                                  && (types.Count == 0 || types.Contains(s.Type))))
                ]
            })]
        };
    }

    /// <summary>
    ///     A grouped action as a job (start, snapshot, HA…) targets a single datacenter: otherwise clear refusal, which only mentions migration for
    ///     a migration (<paramref name="message" />).
    /// </summary>
    private static string SingleDatacenter(IReadOnlyList<GuestTarget> targets, string? message = null)
    {
        var ids = targets.Select(t => t.DatacenterId).Distinct(StringComparer.Ordinal).ToList();
        return ids.Count == 1 ? ids[0] : throw ApiException.Validation(message ?? Messages.Error_BulkJob_OneDatacenter);
    }

    public Task<BulkPowerResult> BulkBackupAsync(BulkBackupRequest request, AppUser user, CancellationToken ct) =>
        RunBulkAsync(request.Targets, (target, token) => BackupAsync(target.DatacenterId, target.VmId, request.Backup, user, token), ct,
            launch: (user, count => string.Format(CultureInfo.CurrentCulture, Messages.Ui_BulkBackup_Title, count)));

    public Task<BulkPowerResult> BulkHaAsync(BulkHaRequest request, AppUser user, CancellationToken ct)
    {
        (AppUser, Func<int, string>) launch = (user, count => string.Format(CultureInfo.CurrentCulture, Messages.Job_BulkHa_Title, count, HaLabel(request.Action)));
        return request.Action == BulkHaAction.Add
            // Put under HA: a VM already under HA is left aside (counted apart), never modified.
            ? RunBulkAsync(request.Targets, (target, token) => AddHaAsync(target.DatacenterId, target.VmId, user, token), ct,
                (target, token) => IsUnderHaAsync(target, token), launch)
            : RunBulkAsync(HaTargets(request), (target, token) => request.Action switch
            {
                BulkHaAction.Remove => RemoveHaAsync(target.DatacenterId, target.VmId, user, token),
                BulkHaAction.Ignored => SetHaStateAsync(target.DatacenterId, target.VmId, HaRequestedState.Ignored, user, token),
                _ => SetHaStateAsync(target.DatacenterId, target.VmId, HaRequestedState.Disabled, user, token)
            }, ct, launch: launch);
    }

    /// <summary>
    ///     Same operation on several VMs, a few at a time: a failed VM does not stop the others; <paramref name="skip" /> (read
    ///     just before) discards a VM already in the wanted state, without error.
    /// </summary>
    private async Task<BulkPowerResult> RunBulkAsync(IReadOnlyList<GuestTarget> requested, Func<GuestTarget, CancellationToken, Task<OperationResult>> operation,
        CancellationToken ct, Func<GuestTarget, CancellationToken, Task<bool>>? skip = null, (AppUser User, Func<int, string> Title)? launch = null,
        bool harmless = false)
    {
        var targets = CheckBulkTargets(requested);
        var results = new BulkPowerItemResult[targets.Count];
        // One grouped action, one number (grouped job, 97): each VM, its task and its audit entry take that of the launch.
        var number = launch is { } l ? await AuditBulkLaunchAsync(targets, l.User, l.Title(targets.Count), ct) : null;
        OperationScope.Current = number;
        // Several VMs at once: their tasks fit on one row and raise only one alert, at the end (PopRules).
        var bulkId = launch is not null && targets.Count > 1 ? Guid.NewGuid().ToString("N") : null;
        if (bulkId is not null)
        {
            tracker.BeginBulk(bulkId);
            OperationScope.Bulk = (bulkId, launch!.Value.Title(targets.Count), targets.Count);
        }

        try
        {
            await RunBulkTargetsAsync(targets, results, operation, skip, harmless, ct);
        }
        finally
        {
            if (bulkId is not null)
            {
                OperationScope.Bulk = null;
                await tracker.EndBulkAsync(bulkId);
            }
        }

        return new BulkPowerResult { Items = results, OperationNumber = number };
    }

    private async Task RunBulkTargetsAsync(IReadOnlyList<GuestTarget> targets, BulkPowerItemResult[] results,
        Func<GuestTarget, CancellationToken, Task<OperationResult>> operation, Func<GuestTarget, CancellationToken, Task<bool>>? skip, bool harmless,
        CancellationToken ct)
    {
        var gate = await ConfirmShownAsync(targets, ct, harmless);
        await Parallel.ForEachAsync(Enumerable.Range(0, targets.Count),
            new ParallelOptions { MaxDegreeOfParallelism = (int)Math.Max(1, settings.GetInteger(OperationsSettings.BulkParallelism)), CancellationToken = ct },
            async (index, token) =>
            {
                var target = targets[index];
                try
                {
                    if (skip is not null && await skip(target, token))
                    {
                        results[index] = new BulkPowerItemResult { DatacenterId = target.DatacenterId, VmId = target.VmId, Success = true, Skipped = true };
                        return;
                    }

                    await gate.PassAsync(target, token);
                    var result = await operation(target, token);
                    results[index] = new BulkPowerItemResult
                    {
                        DatacenterId = target.DatacenterId, VmId = target.VmId, Name = result.Task?.Description, Success = true, Upid = result.Upid,
                        Task = result.Task
                    };
                }
                catch (ApiException ex)
                {
                    results[index] = new BulkPowerItemResult
                    {
                        DatacenterId = target.DatacenterId,
                        VmId = target.VmId,
                        Success = false,
                        Error = new ErrorDetail { Code = ex.Code, Message = ex.Message, TechnicalDetails = ex.TechnicalDetails, Context = ex.Context }
                    };
                }
            });
    }

    /// <summary>Launch of a grouped action, traced once: its number (null if the write fails).</summary>
    private async Task<string?> AuditBulkLaunchAsync(IReadOnlyList<GuestTarget> targets, AppUser user, string title, CancellationToken ct)
    {
        var ids = targets.Select(t => t.DatacenterId).Distinct(StringComparer.Ordinal).ToList();
        Data.DatacenterRecord? datacenter = null;
        if (ids.Count == 1)
        {
            try
            {
                datacenter = await inventory.GetDatacenterAsync(ids[0], ct);
            }
            catch (ApiException)
            {
                // Unreadable datacenter: each VM will say so; the launch is traced without it.
            }
        }

        var number = await audit.LogAsync(user, AuditActions.RunTool, AuditEntityTypes.Job, Guid.NewGuid().ToString("N"), new AuditContext
        {
            EntityName = title, Datacenter = datacenter, Code = new OperationCode(OperationObjects.Vm, 97),
            Detail = string.Join(", ", targets.Select(t => t.VmId.ToString(CultureInfo.InvariantCulture)))
        });
        return string.IsNullOrEmpty(number) ? null : number;
    }

    public async Task<IGuestGate> ConfirmShownAsync(IReadOnlyList<GuestTarget> targets, CancellationToken ct, bool harmless = false, bool clicked = false)
    {
        ArgumentNullException.ThrowIfNull(targets);
        var shown = targets.Where(t => !string.IsNullOrEmpty(t.Name)).DistinctBy(t => (t.DatacenterId, t.VmId)).ToList();
        var confirmed = new ConcurrentDictionary<(string, int), GuestIdentity>();
        var refused = new ConcurrentDictionary<(string, int), ApiException>();
        var places = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var group in shown.GroupBy(t => t.DatacenterId, StringComparer.Ordinal))
        {
            var datacenter = await inventory.GetDatacenterAsync(group.Key, ct);
            places[datacenter.Id] = datacenter.Name;
            // Task list read once per datacenter: those that delete, recreate or restore each number already there at confirmation.
            var tasks = await ClusterTasksAsync(datacenter, group.First().VmId, ct);
            // Offline nodes noted once per datacenter, as when taking a single identity (R18): a node already off no longer blocks.
            var offline = await OfflineNodesAsync(datacenter, ct);
            await Parallel.ForEachAsync(group, new ParallelOptions
            {
                MaxDegreeOfParallelism = (int)Math.Max(1, settings.GetInteger(OperationsSettings.BulkParallelism)), CancellationToken = ct
            }, async (t, token) =>
            {
                try
                {
                    var context = await inventory.FindGuestAsync(t.DatacenterId, t.VmId, token);
                    var raw = await clients.RawConfigAsync(context, token);
                    // The confirmed name is the one shown: another VM already under the number is refused at the step ("expected / found"). Only exception:
                    // markers taken by wilco during a previous job (Known), all equal now and nothing recreated since: a rename is tolerated.
                    var name = t.Known is { } known && RenamedSince(known, raw, tasks) is { } renamed ? renamed : t.Name!;
                    confirmed[(t.DatacenterId, t.VmId)] = Baseline(t.DatacenterId, t.VmId, name, raw, ReplacingTasks(tasks, t.VmId), offline);
                }
                catch (ApiException ex)
                {
                    refused[(t.DatacenterId, t.VmId)] = ex;
                }
            });
        }

        return Gate(confirmed, refused, places, harmless, clicked, renamed: false);
    }

    public IGuestGate KeptGate(IReadOnlyList<GuestIdentity> kept)
    {
        ArgumentNullException.ThrowIfNull(kept);
        var confirmed = new ConcurrentDictionary<(string, int), GuestIdentity>(
            kept.DistinctBy(k => (k.DatacenterId, k.VmId)).Select(k => KeyValuePair.Create((k.DatacenterId, k.VmId), k)));
        return Gate(confirmed, new ConcurrentDictionary<(string, int), ApiException>(), new Dictionary<string, string>(StringComparer.Ordinal), harmless: true,
            clicked: false, renamed: true);
    }

    private GuestGateRun Gate(ConcurrentDictionary<(string, int), GuestIdentity> confirmed, ConcurrentDictionary<(string, int), ApiException> refused,
        Dictionary<string, string> places, bool harmless, bool clicked, bool renamed)
    {
        // wilco steps of this operation, successful on a VM since its last pass (task, or null: write without a task).
        var owned = new ConcurrentDictionary<(string, int), ConcurrentQueue<string?>>();
        // Markers expected after a wilco snapshot rollback (snapshot configuration read just before, on the confirmed machine).
        var expected = new ConcurrentDictionary<(string, int), GuestIdentity>();
        // Time of the click that confirms the question (gate taken at display): start of the "without list" window, never a new baseline.
        DateTimeOffset? clickedAt = null;
        return new GuestGateRun(async (target, token) =>
        {
            if (string.IsNullOrEmpty(target.Name))
                return;
            var key = (target.DatacenterId, target.VmId);
            if (refused.TryGetValue(key, out var error))
                throw error;
            // What wilco has just changed itself (rollback that restores name and vmgenid, snapshot, write) does not make another machine:
            // baseline taken again on the VM after its step, if no other task has deleted, recreated or restored this number in the meantime.
            var snapshot = expected.TryRemove(key, out var then) ? then : null;
            if (owned.TryRemove(key, out var own) && confirmed.GetValueOrDefault(key) is { } before
                && await RebaselineAsync(before, [.. own], snapshot, token) is { } after)
                confirmed[key] = after;
            if (await EnsureSameGuestAsync(confirmed.GetValueOrDefault(key), harmless, clicked, clickedAt, token, renamed) == GuestIdentityMatch.Gone)
                throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Error_Guest_NotFound, target.VmId,
                    places.GetValueOrDefault(target.DatacenterId, target.DatacenterId)));
        }, (target, upid) => owned.GetOrAdd((target.DatacenterId, target.VmId), _ => new ConcurrentQueue<string?>()).Enqueue(upid),
            target => confirmed.GetValueOrDefault((target.DatacenterId, target.VmId)),
            (target, snapshot) => expected[(target.DatacenterId, target.VmId)] = snapshot, () => clickedAt = time.GetUtcNow());
    }

    /// <summary>
    ///     Grouped action that cuts, moves or rolls back (power except start, migration, rollback to the last snapshot): each VM must carry
    ///     the name shown, otherwise "identity required" refusal before anything (never an identity check skipped for lack of a name).
    /// </summary>
    public static void RequireShown(IEnumerable<GuestTarget> targets)
    {
        if (targets.FirstOrDefault(t => string.IsNullOrWhiteSpace(t.Name)) is { } missing)
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.GuestIdentity_Required, missing.VmId));
    }

    /// <summary>Gate <paramref name="gate" /> passed then null: the step continues with its action (another machine under the number:
    /// refusal, nothing is done).</summary>
    private static async Task<OperationResult?> PassedAsync(IGuestGate gate, GuestTarget target, CancellationToken ct)
    {
        await gate.PassAsync(target, ct);
        return null;
    }

    public IReadOnlyList<GuestTarget> CheckBulkTargets(IReadOnlyList<GuestTarget> requested)
    {
        var targets = requested.DistinctBy(t => (t.DatacenterId, t.VmId)).ToList();
        if (targets.Count == 0)
            throw ApiException.Validation(Messages.Error_Bulk_Empty);
        var maxTargets = settings.GetInteger(OperationsSettings.BulkMaxTargets);
        if (targets.Count > maxTargets)
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Error_Bulk_TooMany, maxTargets));
        return targets;
    }

    public IReadOnlyList<GuestTarget> CheckLotTargets(IReadOnlyList<GuestTarget> requested)
    {
        var targets = requested.DistinctBy(t => (t.DatacenterId, t.VmId)).ToList();
        return targets.Count > 0 ? targets : throw ApiException.Validation(Messages.Error_Bulk_Empty);
    }

    public Task<JobDto> BulkProtectionJobAsync(BulkProtectionRequest request, AppUser user, CancellationToken ct) =>
        StartBulkJobAsync(ToolIds.BulkProtection, ProtectionTargets(request),
            count => string.Format(CultureInfo.CurrentCulture, request.Protected ? Messages.Job_BulkProtectionOn_Title : Messages.Job_BulkProtectionOff_Title, count),
            async (target, _, token) => await SetProtectionAsync(target.DatacenterId, target.VmId, request.Protected, user, token), user, ct);

    public Task<JobDto> BulkAgentJobAsync(BulkAgentRequest request, AppUser user, CancellationToken ct) =>
        StartBulkJobAsync(ToolIds.BulkAgent, request.Targets, count => string.Format(CultureInfo.CurrentCulture, Messages.Job_BulkAgent_Title, count),
            async (target, step, token) =>
            {
                // A VM that already has the option enabled (re-read just before) is left aside, never modified.
                var context = await inventory.FindGuestAsync(target.DatacenterId, target.VmId, token);
                if (context.Guest.Type == GuestType.Qemu
                    && GuestAgentRules.IsEnabled(PveJson.TextMap(await clients.CreateReader(context.Datacenter).GetAsync<JsonElement>($"{context.Path}/config", ct: token))
                        .GetValueOrDefault("agent")))
                {
                    await step.ReportAsync(Messages.Job_BulkAgent_AlreadyOn);
                    return null;
                }

                return await SetAgentAsync(target.DatacenterId, target.VmId, true, user, token);
            }, user, ct);

    public async Task<IReadOnlyList<GuestTarget>> GetProtectedAsync(IReadOnlyList<GuestTarget> targets, CancellationToken ct)
    {
        // Proxmox only gives "protection" in the config of each VM (not in cluster/resources): read-only, only for the VMs
        // ticked, four at a time; an unreadable VM is left aside (the button stays active).
        using var gate = new SemaphoreSlim(4);
        var reads = targets.Select(async target =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var context = await inventory.FindGuestAsync(target.DatacenterId, target.VmId, ct);
                var raw = await clients.RawConfigAsync(context, ct);
                return GuestConfigParser.Parse(context.Guest.Type, raw).Protected ? target : null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return null;
            }
            finally
            {
                gate.Release();
            }
        });
        return [.. (await Task.WhenAll(reads)).OfType<GuestTarget>()];
    }
}

/// <summary>Identity gate returned by <see cref="IGuestOperationsService.ConfirmShownAsync" />: to be passed just before the action of each VM.</summary>
public interface IGuestGate
{
    /// <summary>Just before the action: another machine under the number (or a machine without a marker past the delay), refusal; gone: not found.</summary>
    Task PassAsync(GuestTarget target, CancellationToken ct);

    /// <summary>
    ///     wilco step of this same operation run on the VM (<paramref name="upid" />: its Proxmox task, null: successful write without a task):
    ///     at the next pass, the identity baseline is taken again on the VM after this step, if its task ended without error and if nothing else has
    ///     deleted, recreated or restored this number.
    /// </summary>
    void Own(GuestTarget target, string? upid);

    /// <summary>Identity held by the gate for this VM (markers of the confirmation, or of the last baseline taken); null if nothing was confirmed.</summary>
    GuestIdentity? Confirmed(GuestTarget target);

    /// <summary>
    ///     wilco snapshot rollback on the VM, just after the gate: <paramref name="snapshot" /> (markers of the snapshot configuration)
    ///     also serves as baseline at the next pass, if the wilco task (<see cref="Own" />) ended without error and if nothing has recreated the number.
    /// </summary>
    void Expect(GuestTarget target, GuestIdentity snapshot);

    /// <summary>
    ///     Gate taken when a question is displayed, confirmed now with a click: the baseline stays the machine shown; only the window of a
    ///     machine without a marker for lack of a task list starts from this click.
    /// </summary>
    void Clicked();
}

/// <summary>Gate of an operation (<see cref="IGuestGate" />).</summary>
internal sealed class GuestGateRun(Func<GuestTarget, CancellationToken, Task> pass, Action<GuestTarget, string?> own, Func<GuestTarget, GuestIdentity?> confirmed,
    Action<GuestTarget, GuestIdentity> expect, Action clicked)
    : IGuestGate
{
    public void Clicked() => clicked();

    public void Expect(GuestTarget target, GuestIdentity snapshot) => expect(target, snapshot);

    public Task PassAsync(GuestTarget target, CancellationToken ct) => pass(target, ct);

    public void Own(GuestTarget target, string? upid) => own(target, upid);

    public GuestIdentity? Confirmed(GuestTarget target) => confirmed(target);
}
