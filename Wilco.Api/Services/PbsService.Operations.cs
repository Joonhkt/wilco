using Entities.Constants;
using System.Collections.Concurrent;
using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.LinkedModules;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;
using static Wilco.Api.Services.TolerantReads;

namespace Wilco.Api.Services;

/// <summary>
///     Operations on the content of a datastore: on ticked groups (one job), on one backup of a group, and the PBS entries of
///     the Ctrl+K palette. Every write goes through the server's client, under its arming; successes and failures audited.
/// </summary>
internal sealed partial class PbsService
{
    // "Prune" jobs started by the application, per server and datastore: between their launch and the start of the PBS task, the prune is
    // not yet in the running PBS tasks; a deletion during that time would collide with the prune ("ENOENT").
    private static readonly ConcurrentDictionary<string, string> _PruneJobs = new(StringComparer.Ordinal);

    // "Prune" being started (checked, job not yet created), with the time: a second simultaneous "Prune" is refused.
    private static readonly ConcurrentDictionary<string, DateTimeOffset> _PruneStarting = new(StringComparer.Ordinal);

    /// <summary>
    ///     Prune of the datastore in progress: running PBS task, or "Prune" job of the application not yet finished. Tasks unreadable with
    ///     <paramref name="tolerant" />: only the application's job counts (PBS decides for the rest).
    /// </summary>
    private async Task<TaskDto?> RunningPruneAsync(string serverId, string store, CancellationToken ct, bool tolerant = false)
    {
        var tasks = tolerant ? await OptionalAsync(() => GetRunningTasksAsync(serverId, ct)) : await GetRunningTasksAsync(serverId, ct);
        if (tasks is not null && PbsPruneRules.RunningPrune(tasks, store) is { } running)
            return running;
        var key = serverId + "/" + store;
        if (_PruneStarting.TryGetValue(key, out var since))
            return PruneJobTask(serverId, store, "", since);
        if (!_PruneJobs.TryGetValue(key, out var jobId))
            return null;
        if (jobs.Get(jobId) is { State: JobState.Pending or JobState.Running } job)
            return PruneJobTask(serverId, store, jobId, job.StartedAt);
        _PruneJobs.TryRemove(new KeyValuePair<string, string>(key, jobId));
        return null;
    }

    private static TaskDto PruneJobTask(string serverId, string store, string jobId, DateTimeOffset startedAt) =>
        new() { Upid = jobId, DatacenterId = serverId, DatacenterName = "", Node = "", Type = "prunejob", TargetId = store, State = TaskState.Running, StartedAt = startedAt };

    /// <summary>Refusal of a prune before any write: audited on the PBS server (its name, its number, its operation code), then the error.</summary>
    private async Task<ApiException> RefusedAsync(AppUser user, string action, string serverId, string store, ApiException refusal, CancellationToken ct)
    {
        var server = await GetServerAsync(serverId, ct);
        await audit.LogAsync(user, action, AuditEntityTypes.PbsServer, server.Id, new AuditContext
        {
            EntityName = $"{server.Name}/{store}", Datacenter = server, Success = false, Detail = refusal.Message
        });
        return refusal;
    }

    /// <summary>"Une purge de {store} tourne depuis HH:mm" (local time): the refusal shared by everything that would collide with a prune.</summary>
    private ApiException PruneRunningRefusal(string store, TaskDto running) =>
        ApiException.InvalidState(F(Messages.PbsOps_PruneRunning, store,
            running.StartedAt.ToOffset(time.LocalTimeZone.GetUtcOffset(running.StartedAt)).ToString("HH:mm", CultureInfo.CurrentCulture)));

    /// <summary>
    ///     Refusal of a deletion while a read of the backup is open (PBS would say "Bad Request"): in how many minutes to
    ///     try again; tasks unreadable: PBS decides.
    /// </summary>
    private async Task<ApiException?> OpenReaderAsync(string serverId, string store, string? ns, string backupType, string backupId, long backupTime,
        string label, CancellationToken ct)
    {
        var tasks = await OptionalAsync(() => GetRunningTasksAsync(serverId, ct));
        if (tasks is null || PbsPruneRules.OpenReader(tasks, store, ns, backupType, backupId, backupTime) is not { } reader)
            return null;
        var wait = PbsPruneRules.ReaderWaitMinutes(reader.StartedAt, time.GetUtcNow(), (int)settings.GetInteger(FichiersSauvegardeSettings.ReaderIdleMinutes));
        return ApiException.InvalidState(F(Messages.Pbs_Snapshot_ReaderOpen, label, wait));
    }

    public async Task<JobDto> RunGroupsAsync(string serverId, string store, PbsGroupsRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        Validate(PbsValidator.Datastore(store));
        if (!Enum.IsDefined(request.Action))
            throw ApiException.Validation(Messages.PbsOps_NoGroup);
        if (request.Groups.Count == 0)
            throw ApiException.Validation(Messages.PbsOps_NoGroup);
        foreach (var g in request.Groups)
            Validate(PbsValidator.Group(store, g.Namespace, g.BackupType, g.BackupId));
        // PBS scope: every group in a covered namespace.
        foreach (var ns in request.Groups.Select(g => g.Namespace).Distinct(StringComparer.Ordinal))
            await EnsureNamespaceAsync(Capabilities.PbsOperate, serverId, store, ns, ct);

        var server = await GetServerAsync(serverId, ct);
        var labels = string.Join(", ", request.Groups.Select(PbsOperationRules.Label));
        var action = AuditAction(request.Action);
        async Task<ApiException> RefuseAsync(ApiException refusal)
        {
            await audit.LogAsync(user, action, AuditEntityTypes.PbsServer, server.Id, new AuditContext
            {
                EntityName = $"{server.Name}/{store}", Datacenter = server, Success = false, Detail = AuditDetail.Failure(labels, refusal.Message)
            });
            return refusal;
        }

        // Irreversible action: the group (or the number of groups) typed again, checked again here.
        var expected = PbsOperationRules.Expected(request.Groups);
        if (request.Action == PbsGroupAction.Delete && !ConfirmNameRules.Matches(request.Confirm, expected))
            throw await RefuseAsync(ApiException.Validation(F(Messages.Pbs_Delete_Confirm, expected)));

        // Content read again: each group still exists and lends itself to the operation (no protected backup to delete…).
        var content = await GetContentAsync(serverId, store, true, ct);
        // Prune: the retention of the datastore's prune jobs; a group with no job covering it is refused before anything.
        IReadOnlyList<PbsRetention> retentions = [];
        if (request.Action == PbsGroupAction.Prune)
        {
            try
            {
                retentions = await RetentionsAsync(server, ct);
            }
            catch (ApiException ex)
            {
                // Prune jobs unreadable (missing permission, unreachable server): the real reason, not "no retention".
                throw await RefuseAsync(ex);
            }
        }
        var groups = new List<(PbsGroupDto Group, IReadOnlyList<PbsWriterDto>? Through)>();
        var place = await modules.PlaceToChangeAsync(user, server, ct);
        var asked = new List<PbsOrder.Asked>();
        foreach (var wanted in request.Groups)
        {
            var namespaceLabel = string.IsNullOrEmpty(wanted.Namespace) ? store : $"{store}/{wanted.Namespace}";
            var found = content.Groups.FirstOrDefault(g => g.Namespace == wanted.Namespace && g.BackupType == wanted.BackupType && g.BackupId == wanted.BackupId)
                        ?? throw await RefuseAsync(ApiException.NotFound(F(Messages.Pbs_Delete_NotFound,
                            PbsOperationRules.Label(wanted), namespaceLabel)));
            // A module deletes, or takes the protection off, exactly what was read with this digest.
            string? shown = null;
            if (place is not null && request.Action is PbsGroupAction.Delete or PbsGroupAction.Unprotect)
            {
                try
                {
                    var now = await modules.GroupAsync(user, place!, store, found, ct);
                    found = found with
                    {
                        SnapshotsRead = true, Count = now.Backups.Count, ProtectedCount = now.Backups.Count(b => b.Protected == true),
                        LastBackup = now.Backups.Count == 0 ? null : PbsUnixTime.FromSeconds(now.Backups.Max(b => b.Time))
                    };
                    shown = request.Action == PbsGroupAction.Delete ? now.Shown : now.ShownProtected;
                }
                catch (ApiException ex)
                {
                    throw await RefuseAsync(ApiException.InvalidState(F(Messages.PbsOps_GroupUnread, PbsOperationRules.Label(wanted), ex.Message)));
                }
            }

            // Snapshots not read (setting, timeout): without the count of protected ones, PBS would remove the others then refuse (group half
            // deleted); they are counted here, group by group.
            if (request.Action == PbsGroupAction.Delete && !found.SnapshotsRead)
            {
                try
                {
                    found = found with { ProtectedCount = (await GroupSnapshotsAsync(server, store, found, ct)).Count(s => s.Protected == true) };
                }
                catch (ApiException ex)
                {
                    throw await RefuseAsync(ApiException.InvalidState(F(Messages.PbsOps_GroupUnread, PbsOperationRules.Label(wanted), ex.Message)));
                }
            }

            if (PbsOperationRules.Refusal(request.Action, found) is { } refusal)
                throw await RefuseAsync(ApiException.InvalidState(refusal));
            var through = await reach.OnlyThroughAsync(server, store, found.Namespace, ct);
            if (await UnprovenAsync(through, server, store, request.Action, found, ct) is { } unproven)
                throw await RefuseAsync(unproven);
            // Never a backup that the person has not seen.
            if (request.Action == PbsGroupAction.Delete && (found.Count > (wanted.SeenCount ?? int.MaxValue) || found.LastBackup > wanted.SeenLast))
                throw await RefuseAsync(ApiException.InvalidState(F(Messages.PbsOps_GroupNewer, PbsOperationRules.Label(wanted))));
            if (request.Action == PbsGroupAction.Prune && PbsOperationRules.RetentionFor(retentions, store, found.Namespace) is null)
                throw await RefuseAsync(ApiException.InvalidState(F(Messages.PbsOps_NoRetention,
                    PbsOperationRules.Label(wanted), namespaceLabel)));
            groups.Add((found, through));
            asked.Add(GroupOrder(store, request.Action, found, shown));
        }

        var ready = await modules.ForJobAsync(user, server, asked, ct);
        var steps = groups.Select((kept, i) =>
        {
            var (g, through) = kept;
            var reference = new PbsGroupRef { Namespace = g.Namespace, BackupType = g.BackupType, BackupId = g.BackupId };
            return new JobStep(PbsOperationRules.Step(request.Action, reference),
                token => RunGroupAsync(server, store, request.Action, g, through, user, ready?.Orders[i], token, PbsOperationRules.RetentionFor(retentions, store, g.Namespace)));
        }).ToList();
        return await StartJobAsync(ToolIds.PbsGroups, PbsOperationRules.Title(request.Action, request.Groups), server, user, steps,
            $"/pbs/{Uri.EscapeDataString(server.Id)}?store={Uri.EscapeDataString(store)}", ready?.IsSigned == true);
    }

    // isSigned: its only order is signed for the module of this PBS; neither the arming nor the signature of the server is asked too.
    private Task<JobDto> StartJobAsync(string tool, string title, DatacenterRecord server, AppUser user, IReadOnlyList<JobStep> steps, string page, bool isSigned) =>
        isSigned ? jobs.FollowAsync(tool, title, server, user, steps.Single(), page, OperationCodes.ForTool(tool, server.Kind))
            : jobs.StartAsync(tool, title, server, user, steps, 1, page);

    // shown: digest of the backups that a deletion takes, or that lose their protection.
    private static PbsOrder.Asked GroupOrder(string store, PbsGroupAction action, PbsGroupDto group, string? shown) => new(action switch
    {
        PbsGroupAction.Delete => "group.delete",
        PbsGroupAction.Verify => "group.verify",
        PbsGroupAction.ChangeOwner => "group.owner",
        PbsGroupAction.Prune => "group.prune",
        PbsGroupAction.Protect => "group.protect",
        PbsGroupAction.Unprotect => "group.unprotect",
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null)
    }, new
    {
        store, @namespace = group.Namespace, kind = group.BackupType, id = group.BackupId,
        owner = action == PbsGroupAction.ChangeOwner ? group.OwnerAlert!.ExpectedOwner : null, shown
    });

    public async Task RunSnapshotAsync(string serverId, string store, PbsSnapshotRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        Validate(PbsValidator.Group(store, request.Namespace, request.BackupType, request.BackupId));
        await EnsureNamespaceAsync(Capabilities.PbsOperate, serverId, store, request.Namespace, ct);
        if (!Enum.IsDefined(request.Action))
            throw ApiException.Validation(Messages.Pbs_Validation_Notes);
        if (request.Action == PbsSnapshotAction.Notes)
            Validate(PbsValidator.Notes(request.Notes));

        var server = await GetServerAsync(serverId, ct);
        var group = PbsOperationRules.Label(request.BackupType, request.BackupId);
        var label = PbsOperationRules.SnapshotLabel(request.BackupType, request.BackupId, request.Time);
        var action = request.Action switch
        {
            PbsSnapshotAction.Delete => AuditActions.PbsSnapshotDelete,
            PbsSnapshotAction.Notes => AuditActions.PbsNotes,
            _ => AuditActions.PbsProtect
        };
        async Task<ApiException> RefuseAsync(ApiException refusal)
        {
            await audit.LogAsync(user, action, AuditEntityTypes.PbsServer, server.Id, new AuditContext
            {
                EntityName = $"{server.Name}/{store}", Datacenter = server, Success = false, Detail = AuditDetail.Failure(label, refusal.Message)
            });
            return refusal;
        }

        if (request.Action == PbsSnapshotAction.Delete && !ConfirmNameRules.Matches(request.Confirm, group))
            throw await RefuseAsync(ApiException.Validation(F(Messages.Pbs_Delete_Confirm, group)));

        var unix = request.Time.ToUnixTimeSeconds();
        var (snapshots, isPartial) = await SnapshotsAsync(clients.CreateReader(server), store, GroupQuery(request.Namespace, request.BackupType, request.BackupId), ct);
        var listed = snapshots.FirstOrDefault(s => s.BackupTime == unix);
        // Some may be missing: nothing is deleted from such a list, nor is one that is not in it said to be gone.
        if (isPartial && (listed is null || request.Action == PbsSnapshotAction.Delete))
            throw await RefuseAsync(NotWhole());
        var snapshot = listed ?? throw await RefuseAsync(ApiException.NotFound(F(Messages.Pbs_Snapshot_NotFound, label)));
        if (request.Action is PbsSnapshotAction.Delete or PbsSnapshotAction.Unprotect
            && await reach.OnlyThroughAsync(server, store, request.Namespace, ct) is { } through
            && await UnprovenAsync(through, request.BackupType, request.BackupId, [PbsUnixTime.FromSeconds(unix)], ct) is { } unproven)
            throw await RefuseAsync(unproven);
        if (request.Action == PbsSnapshotAction.Delete && snapshot.Protected == true)
            throw await RefuseAsync(ApiException.InvalidState(F(Messages.Pbs_Snapshot_Protected, label)));
        // Like a group: not during a prune of the datastore, which walks through these directories ("ENOENT"); tasks unreadable: PBS decides.
        if (request.Action == PbsSnapshotAction.Delete && await RunningPruneAsync(server.Id, store, ct, tolerant: true) is { } running)
            throw await RefuseAsync(PruneRunningRefusal(store, running));

        if (request.Action == PbsSnapshotAction.Delete && await OpenReaderAsync(server.Id, store, request.Namespace, request.BackupType, request.BackupId, unix, label, ct)
                is { } readerOpen)
            throw await RefuseAsync(readerOpen);

        var query = NsQuery(request.Namespace, new Dictionary<string, string?>
        {
            ["backup-type"] = request.BackupType, ["backup-id"] = request.BackupId, ["backup-time"] = unix.ToString(CultureInfo.InvariantCulture)
        });
        var details = request.Action switch
        {
            PbsSnapshotAction.Protect => $"{label} ; protégée",
            PbsSnapshotAction.Unprotect => $"{label} ; protection retirée",
            PbsSnapshotAction.Notes => $"{label} ; note : {request.Notes}",
            _ => label
        };
        var asked = new Dictionary<string, object?>
        {
            ["store"] = store, ["namespace"] = request.Namespace, ["kind"] = request.BackupType, ["id"] = request.BackupId, ["time"] = unix
        };
        var order = request.Action switch
        {
            PbsSnapshotAction.Delete => new PbsOrder.Asked("backup.delete", asked),
            PbsSnapshotAction.Notes => new PbsOrder.Asked("backup.notes", new Dictionary<string, object?>(asked) { ["notes"] = request.Notes ?? "" }),
            _ => new PbsOrder.Asked("backup.protect", new Dictionary<string, object?>(asked) { ["protected"] = request.Action == PbsSnapshotAction.Protect })
        };
        try
        {
            await ExecuteAsync(server.Id, store, user, action, Messages.Task_PbsVerify, details, order, (client, path) => request.Action switch
            {
                PbsSnapshotAction.Delete => client.DeleteAsync($"{path}/snapshots", query, ct),
                PbsSnapshotAction.Notes => client.PutAsync($"{path}/notes", new Dictionary<string, string?>(query) { ["notes"] = request.Notes ?? "" }, ct),
                _ => client.PutAsync($"{path}/protected",
                    new Dictionary<string, string?>(query) { ["protected"] = request.Action == PbsSnapshotAction.Protect ? "true" : "false" }, ct)
            }, ct);
        }
        finally
        {
            ForgetContent(server, store);
        }
    }

    public async Task<IReadOnlyList<PbsSearchItemDto>> SearchAsync(AppUser user, CancellationToken ct)
    {
        var overviews = await GetOverviewsAsync(user, false, ct);
        var mine = await reach.ReachAsync(Capabilities.Pbs, ct);
        var items = new List<PbsSearchItemDto>();
        foreach (var overview in overviews)
        {
            var server = overview.Server;
            string Href(string store, string? search) =>
                $"/pbs/{Uri.EscapeDataString(server.Id)}?store={Uri.EscapeDataString(store)}" + (search is null ? "" : $"&q={Uri.EscapeDataString(search)}");

            // PBS storages of the datacenters ("pbs-demo1"): lead to the content of the datastore they write to.
            items.AddRange(overview.Writers.DistinctBy(w => (w.DatacenterId, w.Storage)).Select(w => new PbsSearchItemDto
            {
                Label = w.Storage, Kind = T("Stockage PBS"), Href = Href(w.Datastore, null),
                Hint = $"{w.DatacenterName} → {server.Name} · {w.Datastore}{(w.Namespace.Length > 0 ? "/" + w.Namespace : "")}"
            }));

            // Groups of the last contents read: "name of the VM (vm/101)", opened filtered on the group.
            foreach (var store in overview.Datastores.Select(d => d.Name))
            {
                if (!_LatestContents.TryGetValue($"{server.Id}|{store}", out var content))
                    continue;
                items.AddRange(mine.Groups(server.Id, store, content.Groups).Select(g =>
                {
                    var group = PbsOperationRules.Label(g.BackupType, g.BackupId);
                    var name = g.Match.Name ?? g.Comment;
                    return new PbsSearchItemDto
                    {
                        Label = string.IsNullOrEmpty(name) ? group : $"{name} ({group})", Kind = T("Sauvegarde PBS"), Href = Href(store, group),
                        Hint = $"{server.Name} · {store}{(g.Namespace.Length > 0 ? "/" + g.Namespace : "")}"
                    };
                }));
            }
        }

        return items;
    }

    public async Task<PbsPruneSimulationDto> SimulatePruneAsync(string serverId, string store, AppUser user, CancellationToken ct)
    {
        Validate(PbsValidator.Datastore(store));
        var server = await GetServerAsync(serverId, ct);
        var reader = clients.CreateReader(server);
        // An unknown datastore is "not found", not PBS's raw "Bad Request".
        if (await OptionalAsync(() => VisibleStoresAsync(reader, ct)) is { Count: > 0 } visible && !visible.Contains(store))
            throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Error_Pbs_DatastoreNotFound, store, server.Name));
        var retentionsTask = RetentionsAsync(server, ct);
        var overviewTask = OverviewAsync(server, user, false, ct);
        var (namespaces, isPartial) = await NamespacesAsync(reader, store, ct);
        // What it would remove is told whole, or not at all.
        if (isPartial)
            throw NotWhole();
        var nsList = (namespaces ?? []).Select(n => PbsContentRules.Namespace(n.Ns)).Prepend("").Distinct(StringComparer.Ordinal).ToList();
        var perNamespace = await PerNamespaceAsync(nsList, async ns =>
            (await AllSnapshotsAsync(reader, store, NsQuery(ns), ct))
            .Select(s => new PbsPruneSnapshot(ns, s.BackupType, s.BackupId, s.BackupTime, s.Size ?? 0, s.Protected == true, Finished: s.Size is not null, s.Comment)), ct);
        var dedup = (await overviewTask).Datastores.FirstOrDefault(d => d.Name == store)?.DedupFactor;
        return PbsPruneSimulator.Simulate(perNamespace.SelectMany(p => p), await retentionsTask, store, dedup, time.LocalTimeZone);
    }

    public async Task<OperationResult> PruneAsync(string serverId, string store, AppUser user, CancellationToken ct)
    {
        Validate(PbsValidator.Datastore(store));
        var overview = await GetOverviewAsync(serverId, user, true, ct);
        var ids = PbsOperationRules.PruneJobs(overview.Jobs, store);
        if (ids.Count == 0)
        {
            throw await RefusedAsync(user, AuditActions.PbsPrune, serverId, store, await NoPruneJobAsync(overview, store, ct), ct);
        }

        // A prune is already running on this datastore: a second one would erase directories the first one is walking through ("ENOENT").
        if (await RunningPruneAsync(serverId, store, ct) is { } running)
            throw await RefusedAsync(user, AuditActions.PbsPrune, serverId, store, PruneRunningRefusal(store, running), ct);
        // Reserved until the job is created: two simultaneous "Prune" would both pass the check above.
        var key = serverId + "/" + store;
        var now = time.GetUtcNow();
        if (!_PruneStarting.TryAdd(key, now))
            throw await RefusedAsync(user, AuditActions.PbsPrune, serverId, store, PruneRunningRefusal(store, PruneJobTask(serverId, store, "", now)), ct);
        try
        {
            return await StartPruneAsync(serverId, store, ids, user, ct);
        }
        finally
        {
            _PruneStarting.TryRemove(key, out _);
        }
    }

    private async Task<OperationResult> StartPruneAsync(string serverId, string store, IReadOnlyList<string> ids, AppUser user, CancellationToken ct)
    {
        var server = await GetServerAsync(serverId, ct);
        var ready = await modules.ForJobAsync(user, server, [.. ids.Select(id => RunOrder(PbsHealthFixRules.Prune, id)), CleanOrder(store)], ct);
        async Task<OperationResult> RunJobAsync(string id, PbsOrder? order, CancellationToken token)
        {
            try
            {
                return await ExecuteAsync(serverId, store, user, AuditActions.PbsPrune, Messages.Task_PbsPrune, id, order,
                    (client, _) => client.PostAsync($"admin/prune/{Uri.EscapeDataString(id)}/run", ct: token), token);
            }
            finally
            {
                ForgetContent(server, store);
            }
        }

        // The jobs (root and namespaces) one after the other, each followed to its end; started together, they would collide on the
        // same groups ("ENOENT", the rule above). Then the GC: without it, the prune does not give the space back (pbs-datastore-full).
        var steps = ids.Select((id, i) => new JobStep(F(Messages.PbsOps_Prune, id),
                async token => (await RunJobAsync(id, ready?.Orders[i], token)).Upid))
            .Append(new JobStep(F(Messages.PbsOps_GcAfterPrune, store),
                async token => (await GarbageCollectAsync(serverId, store, user, ready?.Orders[^1], token)).Upid))
            .ToList();
        var job = await jobs.StartAsync(ToolIds.PbsGroups, F(Messages.PbsOps_Prune, store), server, user, steps, 1,
            $"/pbs/{Uri.EscapeDataString(server.Id)}?store={Uri.EscapeDataString(store)}");
        _PruneJobs[serverId + "/" + store] = job.Id;
        return new OperationResult { Job = job };
    }

    private static PbsOrder.Asked RunOrder(string type, string id) =>
        type == PbsHealthFixRules.Verify ? new PbsOrder.Asked("job.verify", new { id }) : new PbsOrder.Asked("job.run", new { kind = type, id });

    public async Task<OperationResult> RunJobAsync(string serverId, string type, string id, AppUser user, CancellationToken ct)
    {
        var overview = await GetOverviewAsync(serverId, user, true, ct);
        var job = overview.Jobs.FirstOrDefault(j => j.Type == type && j.Id == id)
            ?? throw ApiException.NotFound(F(Messages.PbsFix_JobNotFound, $"{type}/{id}", overview.Server.Name));
        var store = job.Store ?? job.Id;
        if (PbsHealthFixRules.RunPath(type, id) is not { } path)
            return await GarbageCollectAsync(serverId, store, user, ct);
        var (action, task) = PbsHealthFixRules.Audit(type);
        if (type != PbsHealthFixRules.Prune)
            return await ExecuteAsync(serverId, store, user, action, task, $"{type}/{id}", RunOrder(type, id), (client, _) => client.PostAsync(path, ct: ct), ct);
        if (await RunningPruneAsync(serverId, store, ct) is { } running)
            throw await RefusedAsync(user, action, serverId, store, PruneRunningRefusal(store, running), ct);
        // Reserved until PBS has it, like "Prune": two launches at once would both pass the check above.
        var key = serverId + "/" + store;
        var now = time.GetUtcNow();
        if (!_PruneStarting.TryAdd(key, now))
            throw await RefusedAsync(user, action, serverId, store, PruneRunningRefusal(store, PruneJobTask(serverId, store, "", now)), ct);
        try
        {
            return await ExecuteAsync(serverId, store, user, action, task, $"{type}/{id}", RunOrder(type, id), (client, _) => client.PostAsync(path, ct: ct), ct);
        }
        finally
        {
            _PruneStarting.TryRemove(key, out _);
            ForgetContent(await GetServerAsync(serverId, ct), store);
        }
    }

    // ------------------------------------------------------------------------------------------------

    /// <summary>One step of the job: the operation on a group; a UPID (verification) is followed to its end by the job.</summary>
    // order: the same for the module of this PBS, prepared when the job started. through: see IPbsScope.OnlyThroughAsync.
    private async Task<string?> RunGroupAsync(DatacenterRecord server, string store, PbsGroupAction action, PbsGroupDto group, IReadOnlyList<PbsWriterDto>? through,
        AppUser user, PbsOrder? order, CancellationToken ct, PbsRetention? retention = null)
    {
        var label = PbsOperationRules.Label(group.BackupType, group.BackupId);
        var query = NsQuery(group.Namespace, new Dictionary<string, string?> { ["backup-type"] = group.BackupType, ["backup-id"] = group.BackupId });
        try
        {
            switch (action)
            {
                case PbsGroupAction.Delete:
                    await WaitForPruneAsync(server, store, ct);
                    await EnsureStillDeletableAsync(server, store, group, label, user, ct);
                    await EnsureProvenAsync(through, server, store, action, group, user, ct);
                    await DeleteGroupAsync(server.Id, store, group.Namespace, group.BackupType, group.BackupId, user, order, ct);
                    return null;
                case PbsGroupAction.Verify:
                    return (await ExecuteAsync(server.Id, store, user, AuditActions.PbsVerify, Messages.Task_PbsVerify, label, order,
                        (client, path) => client.PostAsync($"{path}/verify", new Dictionary<string, string?>(query) { ["ignore-verified"] = "false" }, ct), ct)).Upid;
                case PbsGroupAction.ChangeOwner:
                    // Read again: another datacenter may have taken this number, or its account, since the job started.
                    var now = (await GetContentAsync(server.Id, store, true, ct)).Groups.FirstOrDefault(g => g.Namespace == group.Namespace && g.BackupType == group.BackupType
                                                                                                        && g.BackupId == group.BackupId)
                              ?? throw ApiException.InvalidState(F(Messages.Pbs_Delete_NotFound, label, store));
                    if (PbsOperationRules.Refusal(action, now) is { } refusal)
                        throw ApiException.InvalidState(refusal);
                    var owner = group.OwnerAlert!.ExpectedOwner;
                    if (now.OwnerAlert!.ExpectedOwner != owner)
                        throw ApiException.InvalidState(Messages.Sante_Fix_Changed);
                    await ExecuteAsync(server.Id, store, user, AuditActions.PbsChangeOwner, Messages.Task_PbsVerify, $"{label} ; {group.Owner} → {owner}", order,
                        (client, path) => client.PostAsync($"{path}/change-owner", new Dictionary<string, string?>(query) { ["new-owner"] = owner }, ct), ct);
                    return null;
                case PbsGroupAction.Prune:
                    var namespaceLabel = string.IsNullOrEmpty(group.Namespace) ? store : $"{store}/{group.Namespace}";
                    var keep = retention ?? throw ApiException.InvalidState(F(Messages.PbsOps_NoRetention, label, namespaceLabel));
                    var prune = new Dictionary<string, string?>(query);
                    foreach (var (name, value) in PbsOperationRules.KeepQuery(keep))
                        prune[name] = value;
                    // Like a deletion: not during the prune of the datastore (directories removed on the way, "ENOENT").
                    await WaitForPruneAsync(server, store, ct);
                    await EnsureProvenAsync(through, server, store, action, group, user, ct);
                    // PBS answers with the list of backups kept or removed, not with a UPID: nothing to follow or to audit as a task.
                    await ExecuteAsync(server.Id, store, user, AuditActions.PbsPrune, Messages.Task_PbsPrune, label, order, async (client, path) =>
                    {
                        await client.PostAsync($"{path}/prune", prune, ct);
                        return null;
                    }, ct);
                    return null;
                default:
                    await EnsureProvenAsync(through, server, store, action, group, user, ct);
                    return await ProtectAsync(server, store, action == PbsGroupAction.Protect, label, query, user, order, ct);
            }
        }
        finally
        {
            ForgetContent(server, store);
        }
    }

    /// <summary>Backups of a group, read again from PBS.</summary>
    private Task<List<PbsSnapshot>> GroupSnapshotsAsync(DatacenterRecord server, string store, PbsGroupDto group, CancellationToken ct) =>
        AllSnapshotsAsync(clients.CreateReader(server), store, GroupQuery(group.Namespace, group.BackupType, group.BackupId), ct);

    /// <summary>At its turn: another datacenter may have written to the group since the job started. Refusal audited.</summary>
    private async Task EnsureProvenAsync(IReadOnlyList<PbsWriterDto>? through, DatacenterRecord server, string store, PbsGroupAction action, PbsGroupDto group,
        AppUser user, CancellationToken ct)
    {
        if (await UnprovenAsync(through, server, store, action, group, ct) is not { } refusal)
            return;
        await audit.LogAsync(user, AuditAction(action), AuditEntityTypes.PbsServer, server.Id, new AuditContext
        {
            EntityName = $"{server.Name}/{store}", Datacenter = server, Success = false,
            Detail = AuditDetail.Failure(PbsOperationRules.Label(group.BackupType, group.BackupId), refusal.Message)
        });
        throw refusal;
    }

    /// <summary>
    ///     Refusal of what a group would lose (backups deleted or pruned, protections taken off) to a person who acts there only through their
    ///     datacenters (<paramref name="through" />, see <see cref="IPbsScope.OnlyThroughAsync" />); null: nothing to say.
    /// </summary>
    private async Task<ApiException?> UnprovenAsync(IReadOnlyList<PbsWriterDto>? through, DatacenterRecord server, string store, PbsGroupAction action,
        PbsGroupDto group, CancellationToken ct)
    {
        if (through is null || action is not (PbsGroupAction.Delete or PbsGroupAction.Unprotect or PbsGroupAction.Prune))
            return null;
        try
        {
            // PBS never prunes a protected one.
            var lost = (await GroupSnapshotsAsync(server, store, group, ct))
                .Where(s => action == PbsGroupAction.Delete || (s.Protected == true) == (action == PbsGroupAction.Unprotect));
            return await UnprovenAsync(through, group.BackupType, group.BackupId, [.. lost.Select(s => PbsUnixTime.FromSeconds(s.BackupTime))], ct);
        }
        catch (ApiException ex)
        {
            return ApiException.InvalidState(F(Messages.PbsOps_GroupUnread, PbsOperationRules.Label(group.BackupType, group.BackupId), ex.Message));
        }
    }

    /// <summary>
    ///     As on the page of the VM: on a space that another datacenter also writes to, or may write to, each of these backups must be proven to
    ///     be that of the VM of its number, in one of the datacenters of the person.
    /// </summary>
    private async Task<ApiException?> UnprovenAsync(IReadOnlyList<PbsWriterDto> through, string backupType, string backupId, IReadOnlyList<DateTimeOffset> times,
        CancellationToken ct)
    {
        var left = times;
        foreach (var writer in through)
        {
            if (left.Count == 0)
                break;
            if (await datacenters.GetAsync(writer.DatacenterId, ct) is not { } datacenter)
                continue;
            if ((await writers.BackupStorageSharingAsync(datacenter, writer.Storage, ct)).Alone)
                return null;
            // The backup of a host is that of no VM: never proven.
            if (backupType == "host" || !int.TryParse(backupId, NumberStyles.None, CultureInfo.InvariantCulture, out var vmId))
                continue;
            var volumes = left.Distinct().ToDictionary(at => PbsRestoreRules.VolId(writer.Storage, backupType, backupId, at), StringComparer.Ordinal);
            var unproven = await PerNamespaceAsync([.. volumes.Keys], async volume => await IsProvenAsync(datacenter, vmId, volume, ct) ? null : volume, ct);
            left = [.. unproven.OfType<string>().Select(v => volumes[v])];
        }

        return left.Count == 0 ? null : ApiException.InvalidState(F(left.Count == 1 ? Messages.PbsOps_NotProven_One : Messages.PbsOps_NotProven_Many,
            PbsOperationRules.Label(backupType, backupId), left.Count));
    }

    private async Task<bool> IsProvenAsync(DatacenterRecord datacenter, int vmId, string volume, CancellationToken ct)
    {
        try
        {
            return await guests.IsBackupProvenAsync(datacenter.Id, vmId, volume, ct);
        }
        catch (ApiException ex)
        {
            // No VM of this number any more, or datacenter that does not answer.
            logger.LogInformation("Backup {Volume} not proven in {Datacenter}: {Message}", volume, datacenter.Name, ex.Message);
            return false;
        }
    }

    /// <summary>
    ///     Group read again at its turn (queue, prune awaited): protected ones or a backup made since the confirmation, or group unreadable:
    ///     nothing is deleted (PBS would remove the others before refusing the protected ones). Refusal audited.
    /// </summary>
    private async Task EnsureStillDeletableAsync(DatacenterRecord server, string store, PbsGroupDto group, string label, AppUser user, CancellationToken ct)
    {
        string? refusal;
        try
        {
            var snapshots = await GroupSnapshotsAsync(server, store, group, ct);
            refusal = PbsOperationRules.Refusal(PbsGroupAction.Delete, group with { ProtectedCount = snapshots.Count(s => s.Protected == true) })
                      ?? (snapshots.Count > group.Count || snapshots.Any(s => PbsUnixTime.FromSeconds(s.BackupTime) > (group.LastBackup ?? DateTimeOffset.MaxValue))
                          ? F(Messages.PbsOps_GroupNewer, label)
                          : null);
        }
        catch (ApiException ex)
        {
            refusal = F(Messages.PbsOps_GroupUnread, label, ex.Message);
        }

        if (refusal is null)
            return;
        await audit.LogAsync(user, AuditActions.PbsGroupDelete, AuditEntityTypes.PbsServer, server.Id, new AuditContext
        {
            EntityName = $"{server.Name}/{store}", Datacenter = server, Success = false, Detail = AuditDetail.Failure(label, refusal)
        });
        throw ApiException.InvalidState(refusal);
    }

    /// <summary>Protects (or unprotects) each backup of the group that is not yet so; a single audit entry per group.</summary>
    private async Task<string?> ProtectAsync(DatacenterRecord server, string store, bool protect, string label,
        Dictionary<string, string?> query, AppUser user, PbsOrder? order, CancellationToken ct)
    {
        var snapshots = await AllSnapshotsAsync(clients.CreateReader(server), store, query, ct);
        var changing = snapshots.Where(s => (s.Protected == true) != protect).ToList();
        var details = $"{label} ; {(protect ? "protégées" : "protection retirée")} : {changing.Count}";
        await ExecuteAsync(server.Id, store, user, AuditActions.PbsProtect, Messages.Task_PbsVerify, details, order, async (client, path) =>
        {
            foreach (var snapshot in changing)
            {
                await client.PutAsync($"{path}/protected", new Dictionary<string, string?>(query)
                {
                    ["backup-time"] = snapshot.BackupTime.ToString(CultureInfo.InvariantCulture), ["protected"] = protect ? "true" : "false"
                }, ct);
            }

            return null;
        }, ct);
        return null;
    }

    /// <summary>
    ///     Deletion or prune of a group during a prune of the same datastore: the job step waits for it to end, in yellow (read again and
    ///     maximum duration of pending operations), instead of removing its directories on the way. Outside a job: nothing to wait for, PBS decides.
    /// </summary>
    private async Task WaitForPruneAsync(DatacenterRecord server, string store, CancellationToken ct)
    {
        if (GuestLockWaiter.Step.Value is not { } step)
            return;
        var started = time.GetUtcNow();
        var maxMinutes = settings.GetInteger(OperationsSettings.LockWaitMaxMinutes);
        var interval = TimeSpan.FromSeconds(settings.GetInteger(OperationsSettings.LockWaitPollSeconds));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, step.Interrupted);
        while (PbsPruneRules.RunningPrune(await GetRunningTasksAsync(server.Id, linked.Token), store) is { } running)
        {
            var now = time.GetUtcNow();
            if (now - started >= TimeSpan.FromMinutes(maxMinutes))
                throw PruneRunningRefusal(store, running);
            await step.WatchAsync(new JobWatchDto
            {
                Reason = F(Messages.PbsOps_PruneWait, store),
                Measure = F(Messages.PbsOps_PruneWaitMeasure,
                    running.StartedAt.ToOffset(time.LocalTimeZone.GetUtcOffset(running.StartedAt)).ToString("HH:mm", CultureInfo.CurrentCulture)),
                Trend = WatchTrend.Stable, StartedAt = started, MeasuredAt = now, NextCheckAt = now + interval, Deadline = started + TimeSpan.FromMinutes(maxMinutes)
            });
            await Task.Delay(interval, time, linked.Token);
        }

        await step.WatchAsync(null);
    }

    /// <summary>
    ///     No prune job seen on this datastore: the real reason when PBS is unreachable or the token cannot see the jobs (without
    ///     Datastore.Audit, PBS does not list them), never a wrong "create one" (a duplicate would appear in PBS).
    /// </summary>
    private async Task<ApiException> NoPruneJobAsync(PbsOverviewDto overview, string store, CancellationToken ct)
    {
        try
        {
            await RetentionsAsync(await GetServerAsync(overview.Server.Id, ct), ct);
        }
        catch (ApiException ex)
        {
            return ex;
        }

        return ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture,
            overview.JobsReadable ? Messages.PbsOps_NoPruneJob : Messages.PbsOps_PruneJobsHidden, store));
    }

    private void ForgetContent(DatacenterRecord server, string store) => _Contents.Invalidate($"{server.Id}|{server.UpdatedAt.UtcTicks}|{store}");

    /// <summary>Retention of the server's prune jobs (GET admin/prune); a read error is passed up as is.</summary>
    private async Task<IReadOnlyList<PbsRetention>> RetentionsAsync(DatacenterRecord server, CancellationToken ct) =>
    [
        .. (await clients.CreateReader(server).GetAsync<List<PbsPruneJob>>("admin/prune", ct: ct) ?? [])
            .Where(j => j.Store is not null)
            .Select(j => new PbsRetention
            {
                Store = j.Store!, Ns = (j.Ns ?? "").Trim('/'), MaxDepth = j.MaxDepth, Disabled = j.Disable == true, KeepLast = j.KeepLast,
                KeepHourly = j.KeepHourly, KeepDaily = j.KeepDaily, KeepWeekly = j.KeepWeekly, KeepMonthly = j.KeepMonthly, KeepYearly = j.KeepYearly
            })
    ];

    private static string AuditAction(PbsGroupAction action) => action switch
    {
        PbsGroupAction.Prune => AuditActions.PbsPrune,
        PbsGroupAction.Delete => AuditActions.PbsGroupDelete,
        PbsGroupAction.Verify => AuditActions.PbsVerify,
        PbsGroupAction.ChangeOwner => AuditActions.PbsChangeOwner,
        _ => AuditActions.PbsProtect
    };
}
