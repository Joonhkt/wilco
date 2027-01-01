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
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Actions on an OSD (restart, stop, start, recreate, remove): the targeted OSD read again, Ceph's refusals, the steps of the job (noout, out,
///     wait for "drained", stop, deletion, creation, start) and the passes through the SSH key. Rules: <see cref="CephSetupRules" />.
/// </summary>
internal sealed partial class CephSetupService
{
    public async Task<CephOsdActionInfoDto> OsdInfoAsync(string datacenterId, int osdId, CancellationToken ct) =>
        (await ReadOsdAsync(await FindOsdAsync(datacenterId, osdId, ct), ct)).Info;

    public async Task<JobDto> RestartOsdAsync(string datacenterId, int osdId, AppUser user, bool ignoreConsistency = false, CancellationToken ct = default)
    {
        EnsureIdle(datacenterId);
        // Before any action: safe stop according to Ceph (cmd-safety), unless the targeted OSD is itself out of service.
        var target = await FindOsdAsync(datacenterId, osdId, ct);
        await EnsureConsistentAsync(target.Datacenter, CephGesture.Osd, ignoreConsistency, user, F(Messages.CephOsd_Title_Restart, target.Osd.Name, target.Node), ct);
        var (safe, status) = await StopSafetyAsync(clients.CreateReader(target.Datacenter), target, ct);
        if (CephSetupRules.RestartReasons(!target.Osd.Up, safe, status) is { Count: > 0 } reasons)
            throw await RefuseAsync(target.Datacenter, user, F(Messages.CephOsd_Title_Restart, target.Osd.Name, target.Node),
                ApiException.InvalidState(F(Messages.CephOsd_RestartRefused, string.Join(Words.Semicolon, reasons))));
        return await OsdJobAsync(target, CephSetupRules.RestartCommands, null, user, ct);
    }

    public async Task<JobDto> StopOsdAsync(string datacenterId, int osdId, AppUser user, bool ignoreConsistency = false, CancellationToken ct = default)
    {
        EnsureIdle(datacenterId);
        // Before any action: OSD running, safe stop according to Ceph (cmd-safety: no PG made unavailable).
        var target = await FindOsdAsync(datacenterId, osdId, ct);
        var title = F(Messages.CephOsd_Title_Stop, target.Osd.Name, target.Node);
        await EnsureConsistentAsync(target.Datacenter, CephGesture.Osd, ignoreConsistency, user, title, ct);
        var (safe, status) = await StopSafetyAsync(clients.CreateReader(target.Datacenter), target, ct);
        if (CephSetupRules.StopReasons(!target.Osd.Up, safe, status) is { Count: > 0 } reasons)
            throw await RefuseAsync(target.Datacenter, user, title,
                ApiException.InvalidState(F(Messages.CephOsd_StopRefused, string.Join(Words.Semicolon, reasons))));
        return await OsdJobAsync(target, CephSetupRules.StopCommands, null, user, ct, title: title);
    }

    public async Task<JobDto> StartOsdAsync(string datacenterId, int osdId, AppUser user, bool ignoreConsistency = false, CancellationToken ct = default)
    {
        EnsureIdle(datacenterId);
        var target = await FindOsdAsync(datacenterId, osdId, ct);
        var title = F(Messages.CephOsd_Title_Start, target.Osd.Name, target.Node);
        await EnsureConsistentAsync(target.Datacenter, CephGesture.Osd, ignoreConsistency, user, title, ct);
        if (CephSetupRules.StartReasons(!target.Osd.Up) is { Count: > 0 } reasons)
            throw await RefuseAsync(target.Datacenter, user, title,
                ApiException.InvalidState(F(Messages.CephOsd_StartRefused, string.Join(Words.Semicolon, reasons))));
        return await OsdJobAsync(target, CephSetupRules.StartCommands, null, user, ct, title: title, starting: true);
    }

    public Task<JobDto> OutOsdAsync(string datacenterId, int osdId, AppUser user, bool ignoreConsistency = false, CancellationToken ct = default) =>
        InOutOsdAsync(datacenterId, osdId, user, ignoreConsistency, true, ct);

    public Task<JobDto> InOsdAsync(string datacenterId, int osdId, AppUser user, bool ignoreConsistency = false, CancellationToken ct = default) =>
        InOutOsdAsync(datacenterId, osdId, user, ignoreConsistency, false, ct);

    /// <summary>
    ///     "Take out" (out) or "Enable" (in) an OSD: the OSD keeps running. Taking out is refused as by Health (copies of each pool, room
    ///     on the other OSDs under nearfull) and if a pool would keep fewer OSDs of its class than its min_size (pools read just before); refusals
    ///     audited.
    /// </summary>
    private async Task<JobDto> InOutOsdAsync(string datacenterId, int osdId, AppUser user, bool ignoreConsistency, bool takeOut, CancellationToken ct)
    {
        EnsureIdle(datacenterId);
        var target = await FindOsdAsync(datacenterId, osdId, ct);
        var title = F(takeOut ? Messages.CephOsd_Title_Out : Messages.CephOsd_Title_In, target.Osd.Name, target.Node);
        await EnsureConsistentAsync(target.Datacenter, CephGesture.Osd, ignoreConsistency, user, title, ct);
        var reasons = takeOut
            ? OutReasons(target, await NearfullRatioAsync(clients.CreateReader(target.Datacenter), target.Node, ct))
            : CephSetupRules.InReasons(target.Osd.In);
        if (reasons.Count > 0)
            throw await RefuseAsync(target.Datacenter, user, title,
                ApiException.InvalidState(F(takeOut ? Messages.CephOsd_OutRefused : Messages.CephOsd_InRefused, string.Join(Words.Semicolon, reasons))));
        return await OsdJobAsync(target, takeOut ? CephSetupRules.OutCommands : CephSetupRules.InCommands, null, user, ct, title: title);
    }

    /// <summary>Reasons to refuse "Take out", on the Ceph view read again (OSDs, pools with size and min_size, room on the other OSDs).</summary>
    private static IReadOnlyList<string> OutReasons(OsdTarget target, double nearfull) =>
        CephSetupRules.OutReasons(target.Osd.Id, [.. target.Overview.Hosts.SelectMany(h => h.Osds)], [.. target.Overview.Pools],
            target.Overview.Pools.Count > 0 || target.Overview.Pgs.Total == 0, nearfull);

    public async Task<JobDto> RecreateOsdAsync(string datacenterId, int osdId, CephOsdRecreateRequest request, AppUser user, CancellationToken ct)
    {
        // The arming of the datacenter is enough (checked by the veto at each write): typing a name is reserved for deletions.
        EnsureIdle(datacenterId);

        // Before any action: healthy Ceph, flags, room, disk found, neither shared between several OSDs nor with a separate DB/WAL.
        var target = await FindOsdAsync(datacenterId, osdId, ct);
        await EnsureConsistentAsync(target.Datacenter, CephGesture.Osd, request.IgnoreConsistency, user, F(Messages.CephOsd_Title_Recreate, target.Osd.Name, target.Node), ct);
        var (info, device, disk) = await ReadOsdAsync(target, ct);
        if (info.RecreateReasons.Count > 0)
            throw await RefuseAsync(target.Datacenter, user, F(Messages.CephOsd_Title_Recreate, target.Osd.Name, target.Node),
                ApiException.InvalidState(F(Messages.CephOsd_RecreateRefused, string.Join(Words.Semicolon, info.RecreateReasons))));
        // Hours of draining lie ahead: without the identity of the disk now, nothing would prove it is still the same one at the deletion.
        if (disk is null)
            throw await RefuseAsync(target.Datacenter, user, F(Messages.CephOsd_Title_Recreate, target.Osd.Name, target.Node),
                ApiException.InvalidState(F(Messages.CephOsd_DiskChanged, device, target.Node)));
        return await OsdJobAsync(target, CephSetupRules.RecreateCommands, device, user, ct, disk: disk);
    }

    public async Task<JobDto> RemoveOsdAsync(string datacenterId, int osdId, CephOsdRemoveRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureIdle(datacenterId);
        var target = await FindOsdAsync(datacenterId, osdId, ct);
        var name = CephSetupRules.OsdName(osdId);
        var title = F(Messages.CephOsd_Title_Remove, target.Osd.Name, target.Node);
        // Final action (disk wiped): the name typed again, checked again here; then healthy Ceph and room on the other OSDs. Refusals audited.
        if (!ConfirmNameRules.Matches(request.Confirm, name))
            throw await RefuseAsync(target.Datacenter, user, title, ApiException.Validation(F(Messages.CephOsd_RemoveConfirm, name)));
        await EnsureConsistentAsync(target.Datacenter, CephGesture.Osd, request.IgnoreConsistency, user, title, ct);
        var (info, _, _) = await ReadOsdAsync(target, ct);
        if (info.RemoveReasons.Count > 0)
            throw await RefuseAsync(target.Datacenter, user, title,
                ApiException.InvalidState(F(Messages.CephOsd_RemoveRefused, string.Join(Words.Semicolon, info.RemoveReasons))));
        return await OsdJobAsync(target, CephSetupRules.RemoveCommands, null, user, ct, remove: true);
    }

    // ------------------------------------------------------------------ actions on an OSD

    /// <summary>Targeted OSD: its node (checked), Ceph read again.</summary>
    private sealed record OsdTarget(DatacenterRecord Datacenter, string Node, CephOsdDto Osd, CephOverviewDto Overview);

    /// <summary>
    ///     What the steps of an action pass on to each other: noout set by it (or of unreadable state), actions started (take out, stop,
    ///     deletion), OSD deleted, recreated, put back "in", started, and its number.
    /// </summary>
    private sealed class OsdRun(int osdId, bool wasIn)
    {
        public bool NooutOwned { get; set; }
        public bool NooutUnknown { get; set; }
        public bool WasIn { get; } = wasIn;
        public bool OutAttempted { get; set; }
        public bool StopAttempted { get; set; }
        public bool DestroyAttempted { get; set; }
        public bool Destroyed { get; set; }
        public bool Created { get; set; }
        public bool BackIn { get; set; }
        public bool StartSent { get; set; }

        /// <summary>"Remove": the deletion is the intended end (no creation nor start afterwards).</summary>
        public bool Removing { get; init; }

        /// <summary>"Start": the OSD is stopped at the outset, starting it is the goal (no stop in the job).</summary>
        public bool Starting { get; init; }

        public int OriginalId { get; } = osdId;
        public int CurrentId { get; set; } = osdId;

        /// <summary>ceph-… group of the disk before the deletion (null: unreadable): a recreated OSD carries another one.</summary>
        public string? OldGroup { get; set; }
    }

    private async Task<OsdTarget> FindOsdAsync(string datacenterId, int osdId, CancellationToken ct)
    {
        var name = CephSetupRules.OsdName(osdId);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var overview = await ceph.GetOverviewAsync(datacenterId, true, ct);
        // Ceph unreadable: the OSD is not "not found", it is Ceph that does not answer (its error).
        if (overview is { Available: false, Error: { } error })
            throw ApiException.InvalidState(error);
        var found =overview.Hosts.SelectMany(h => h.Osds.Select(o => (Host: o.Host ?? h.Name, Osd: o))).FirstOrDefault(x => x.Osd.Id == osdId);
        var nodes = (await inventory.GetNodesAsync(datacenter, ct)).Select(n => n.Name).ToHashSet(StringComparer.Ordinal);
        if (osdId < 0 || found.Osd is null || ProxmoxValidator.NodeName(found.Host) is not null || !nodes.Contains(found.Host))
            throw ApiException.NotFound(F(Messages.CephOsd_Unknown, name));
        return new OsdTarget(datacenter, found.Host, found.Osd, overview);
    }

    /// <summary>
    ///     Disk of the OSD (the one "Recreate" will use, with its identity), Ceph health and reasons to refuse each action (all of them), read
    ///     before any action.
    /// </summary>
    private async Task<(CephOsdActionInfoDto Info, string? Device, DiskIdentity? Disk)> ReadOsdAsync(OsdTarget target, CancellationToken ct)
    {
        var reader = clients.CreateReader(target.Datacenter);
        var osdId = target.Osd.Id;
        List<PveDisk> disks;
        try
        {
            disks = await reader.GetAsync<List<PveDisk>>($"nodes/{target.Node}/disks/list", ct: ct);
        }
        catch (ApiException)
        {
            disks = [];
        }

        var device = CephSetupRules.OsdDisk(disks.Select(d => (d.DevPath, d.OsdId, d.OsdIds)), osdId, target.Osd.Device);
        var disk = disks.FirstOrDefault(d => d.DevPath == device);
        var osdsOnDisk = disk is null ? [] : CephSetupRules.OsdsOn(disk.OsdId, disk.OsdIds);
        var separate = await SeparateDbWalAsync(reader, target.Node, osdId, ct);
        var nearfull = await NearfullRatioAsync(reader, target.Node, ct);
        var osds = target.Overview.Hosts.SelectMany(h => h.Osds).ToList();
        var recreate = CephSetupRules.RecreateReasons(osdId, CephSetupRules.HealthIssues(target.Overview, osdId), device, osdsOnDisk, separate,
            target.Overview.Flags.Select(f => f.Name), CephSetupRules.FillAfterOut(osds, osdId), nearfull);
        var remove = CephSetupRules.RemoveReasons(CephSetupRules.HealthIssues(target.Overview, osdId), target.Overview.Flags.Select(f => f.Name),
            CephSetupRules.FillAfterOut(osds, osdId), nearfull);
        var running = Running(target.Datacenter.Id);
        var (safe, status) = await StopSafetyAsync(reader, target, ct);
        var info = new CephOsdActionInfoDto
        {
            OsdId = osdId, Node = target.Node, Health = target.Overview.Health, Level = CephHealthLevel.Of(target.Overview),
            Disk = device is null ? null : new CephOsdDiskDto { DevPath = device, Model = disk?.Model, Serial = disk?.Serial, Size = disk?.Size },
            RestartReasons = CephSetupRules.RestartReasons(!target.Osd.Up, safe, status), RecreateReasons = recreate, RemoveReasons = remove,
            StopReasons = CephSetupRules.StopReasons(!target.Osd.Up, safe, status), StartReasons = CephSetupRules.StartReasons(!target.Osd.Up),
            OutReasons = OutReasons(target, nearfull), InReasons = CephSetupRules.InReasons(target.Osd.In),
            RunningJobId = running?.Id, RunningJobTitle = running?.Title, OsdBySsh = (await OsdBySshAsync(target.Datacenter, ct))(target.Node)
        };
        return (info, device, disk is null ? null : IdentityOf(disk));
    }

    private static DiskIdentity IdentityOf(PveDisk disk) => DiskIdentity.Of(disk.Serial, disk.Wwn, disk.Model, disk.Size);

    /// <summary>Identity of the disks of a node now, by "/dev" name; unreadable: none (what follows is then refused).</summary>
    private async Task<IReadOnlyDictionary<string, DiskIdentity>> DiskIdentitiesAsync(DatacenterRecord datacenter, string node, CancellationToken ct)
    {
        try
        {
            return (await clients.CreateReader(datacenter).GetAsync<List<PveDisk>>($"nodes/{node}/disks/list", ct: ct))
                .DistinctBy(d => d.DevPath, StringComparer.Ordinal).ToDictionary(d => d.DevPath, IdentityOf, StringComparer.Ordinal);
        }
        catch (ApiException ex)
        {
            _Logger.LogWarning("Disques de {Node} illisibles avant une écriture : {Message}", node, ex.Message);
            return new Dictionary<string, DiskIdentity>(StringComparer.Ordinal);
        }
    }

    /// <summary>
    ///     Right before what erases a disk: the one chosen at launch still carries this "/dev" name (names move after a restart or a disk
    ///     change). Another one, missing or unreadable: refused, nothing is erased.
    /// </summary>
    private async Task EnsureSameDisksAsync(DatacenterRecord datacenter, string node, IReadOnlyDictionary<string, DiskIdentity?> chosen, CancellationToken ct)
    {
        var now = await DiskIdentitiesAsync(datacenter, node, ct);
        foreach (var (device, disk) in chosen)
            if (disk is null || now.GetValueOrDefault(device) != disk)
                throw ApiException.InvalidState(F(Messages.CephOsd_DiskChanged, device, node));
    }

    /// <summary>
    ///     The answer of "safe to destroy" may be hours old at the deletion (other OSD down, step retried): asked again; no, or unreadable: refused.
    /// </summary>
    private async Task EnsureStillSafeAsync(OsdStepArgs step, CancellationToken ct)
    {
        string status;
        try
        {
            var (safe, text) = Safety(await clients.CreateReader(step.Datacenter).GetAsync<JsonElement>($"nodes/{step.Node}/ceph/cmd-safety",
                new Dictionary<string, string?> { ["service"] = "osd", ["id"] = step.Id, ["action"] = "destroy" }, ct));
            if (safe == true)
                return;
            status = text;
        }
        catch (ApiException ex)
        {
            status = ex.Message;
        }

        throw ApiException.InvalidState(F(Messages.CephOsd_NoLongerSafe, step.Name, status));
    }

    /// <summary>
    ///     Safe stop according to Ceph (GET …/ceph/cmd-safety, action=stop: { safe, status }) for "Reboot" and "Stop"; not read if the targeted
    ///     OSD is already out of service (useless: the rules do not use it). Unreadable: (null, null), refused by the rules.
    /// </summary>
    private static async Task<(bool? Safe, string? Status)> StopSafetyAsync(ProxmoxClient reader, OsdTarget target, CancellationToken ct)
    {
        if (!target.Osd.Up)
            return (null, null);
        try
        {
            var query = new Dictionary<string, string?>
            {
                ["service"] = "osd", ["id"] = target.Osd.Id.ToString(CultureInfo.InvariantCulture), ["action"] = "stop"
            };
            return Safety(await reader.GetAsync<JsonElement>($"nodes/{target.Node}/ceph/cmd-safety", query, ct));
        }
        catch (ApiException)
        {
            return (null, null);
        }
    }

    /// <summary>Answer of cmd-safety: safe (0/1 or boolean; absent: unreadable) and status (Ceph's explanation).</summary>
    private static (bool? Safe, string Status) Safety(JsonElement safety)
    {
        var status = safety.ValueKind == JsonValueKind.Object && safety.TryGetProperty("status", out var text) && text.ValueKind == JsonValueKind.String
            ? text.GetString() ?? ""
            : "";
        if (safety.ValueKind != JsonValueKind.Object || !safety.TryGetProperty("safe", out var safe))
            return (null, status);
        return (safe.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number => safe.TryGetInt32(out var n) ? n != 0 : null,
            _ => null
        }, status);
    }

    /// <summary>DB or WAL of the OSD on another device (GET …/ceph/osd/{id}/metadata, devices[].device); null: unreadable.</summary>
    private static async Task<bool?> SeparateDbWalAsync(ProxmoxClient reader, string node, int osdId, CancellationToken ct)
    {
        try
        {
            var metadata = await reader.GetAsync<JsonElement>($"nodes/{node}/ceph/osd/{osdId.ToString(CultureInfo.InvariantCulture)}/metadata", ct: ct);
            if (metadata.ValueKind != JsonValueKind.Object || !metadata.TryGetProperty("devices", out var devices) || devices.ValueKind != JsonValueKind.Array)
                return null;
            return devices.EnumerateArray().Any(d => d.ValueKind == JsonValueKind.Object && d.TryGetProperty("device", out var kind)
                                                                                           && kind.GetString() is "db" or "wal");
        }
        catch (ApiException)
        {
            return null;
        }
    }

    /// <summary>
    ///     Ceph's "nearfull" threshold: read from its configuration (GET …/ceph/cfg/value, mon_osd_nearfull_ratio; the Proxmox API does not give
    ///     osd dump), otherwise Ceph's default value (0.85).
    /// </summary>
    private static async Task<double> NearfullRatioAsync(ProxmoxClient reader, string node, CancellationToken ct)
    {
        const string Key = "mon_osd_nearfull_ratio";
        var fallback = new CephCapacityDto().NearfullRatio;
        try
        {
            var values = await reader.GetAsync<JsonElement>($"nodes/{node}/ceph/cfg/value",
                new Dictionary<string, string?> { ["config-keys"] = $"mon:{Key};global:{Key}" }, ct);
            foreach (var section in new[] { "mon", "global" })
            {
                if (values.ValueKind == JsonValueKind.Object && values.TryGetProperty(section, out var keys) && keys.ValueKind == JsonValueKind.Object
                    && keys.TryGetProperty(Key, out var value)
                    && double.TryParse(value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText(), NumberStyles.Float,
                        CultureInfo.InvariantCulture, out var ratio)
                    && ratio is > 0 and <= 1)
                    return ratio;
            }
        }
        catch (ApiException)
        {
            // Endpoint absent (old Proxmox) or permissions: Ceph's default value.
        }

        return fallback;
    }

    private async Task<JobDto> OsdJobAsync(OsdTarget target, IReadOnlyList<CephOsdCommand> commands, string? device, AppUser user, CancellationToken ct,
        bool remove = false, string? title = null, bool starting = false, DiskIdentity? disk = null)
    {
        var name = CephSetupRules.OsdName(target.Osd.Id);
        var run = new OsdRun(target.Osd.Id, target.Osd.In) { Removing = remove, Starting = starting };
        // Each step waits for the previous one and stops at the first failure; creation always follows deletion; removing noout, putting the
        // OSD back "in" and restarting it are always attempted.
        var steps = commands.Select(command => OsdStep(new OsdStepArgs(target, user, device, run) { Disk = disk }, command) with
        {
            Guard = !CephSetupRules.IsFinal(command), Closing = CephSetupRules.IsFinal(command), Always = CephSetupRules.IsFinal(command),
            WithPrevious = CephSetupRules.IsBoundToPrevious(command)
        }).ToList();
        title ??= F(remove ? Messages.CephOsd_Title_Remove : device is null ? Messages.CephOsd_Title_Restart : Messages.CephOsd_Title_Recreate, name, target.Node);
        var datacenter = target.Datacenter;
        return await LaunchAsync(datacenter.Id,
            () => jobs.StartAsync(ToolIds.CephOsd, title, datacenter, user, steps, 1, OriginPath(datacenter)), ct);
    }

    private JobStep OsdStep(OsdStepArgs step, CephOsdCommand command)
    {
        return command switch
        {
            CephOsdCommand.SetNoout => SetNooutStep(step),
            CephOsdCommand.ResetFailed => ResetFailedStep(step),
            CephOsdCommand.Restart => RestartStep(step),
            CephOsdCommand.UnsetNoout => UnsetNooutStep(step),
            CephOsdCommand.Out => OutStep(step),
            CephOsdCommand.WaitSafe => WaitSafeStep(step),
            CephOsdCommand.Stop => StopStep(step),
            CephOsdCommand.Destroy => DestroyStep(step),
            CephOsdCommand.Create => CreateStep(step),
            CephOsdCommand.BackIn => BackInStep(step),
            CephOsdCommand.In => InStep(step),
            _ => StartStep(step)
        };
    }

    /// <summary>What the steps of a job on an OSD share: the target, who launches it, the disk (recreation) and the job state.</summary>
    private sealed record OsdStepArgs(OsdTarget Target, AppUser User, string? Device, OsdRun Run)
    {
        public DatacenterRecord Datacenter => Target.Datacenter;
        public string Node => Target.Node;
        public int OsdId => Target.Osd.Id;
        public string Name => CephSetupRules.OsdName(Target.Osd.Id);
        public string Id => Target.Osd.Id.ToString(CultureInfo.InvariantCulture);

        /// <summary>Identity of <see cref="Device" /> at launch (recreation).</summary>
        public DiskIdentity? Disk { get; init; }
    }

    private Task<string?> OsdWriteAsync(OsdStepArgs step, string details, Func<ProxmoxClient, Task<string?>> write) =>
        WriteAsync(step.Datacenter, step.User, AuditActions.CephOsd, step.Node, details, write);

    private JobStep SetNooutStep(OsdStepArgs step) =>
        new(Messages.CephOsd_Step_NooutSet, async (context, token) =>
        {
            // Already set (maintenance in progress…): left as is, and not removed at the end. Unreadable: set, and never removed (it
            // may belong to someone else).
            var set = await NooutSetAsync(step.Datacenter, token);
            if (set == true)
            {
                await context.ReportAsync(Messages.CephOsd_NooutAlready);
                return null;
            }

            if (set is null)
            {
                step.Run.NooutUnknown = true;
                await context.ReportAsync(Messages.CephOsd_NooutUnreadable);
            }
            else
                step.Run.NooutOwned = true;

            return await OsdWriteAsync(step, $"noout = 1 ({step.Name})", w => w.PutAsync("cluster/ceph/flags/noout", [new("value", "1")], token));
        });

    private JobStep RestartStep(OsdStepArgs step)
    {
        // A successful srvrestart task does not prove the return: the old process can keep the disk. The OSD is read again.
        var label = F(Messages.CephOsd_Step_Restart, step.Name);
        // On failure (systemctl "exit code 1", or OSD never back), the cause read from the log and classified replaces the Proxmox message.
        var failing = new CephFailingService(step.Name, "osd", step.Node);
        return new JobStep(label,
            token => OsdWriteAsync(step, label, w => w.PostAsync($"nodes/{step.Node}/ceph/restart", [new("service", step.Name)], token)),
            async token =>
            {
                try
                {
                    await WaitBackAsync(step.Datacenter, step.OsdId, step.Target.Osd.In, token);
                }
                catch (ApiException ex)
                {
                    throw await CauseFailureAsync(step.Datacenter, failing, ex.Message, token, ex);
                }
            }) { Explain = (message, token) => CauseTextAsync(step.Datacenter, failing, token) };
    }

    private JobStep UnsetNooutStep(OsdStepArgs step) =>
        new(Messages.CephOsd_Step_NooutUnset, async (context, token) =>
        {
            if (!step.Run.NooutOwned)
            {
                if (step.Run.NooutUnknown)
                    context.Warn(Messages.CephOsd_NooutLeft);
                else
                    await context.ReportAsync(Messages.CephOsd_NooutAlready);
                return null;
            }

            return await OsdWriteAsync(step, $"noout = 0 ({step.Name})", w => w.PutAsync("cluster/ceph/flags/noout", [new("value", "0")], token));
        });

    private JobStep OutStep(OsdStepArgs step)
    {
        var label = F(Messages.CephOsd_Step_Out, step.Name);
        return new JobStep(label, token =>
        {
            step.Run.OutAttempted = true;
            return OsdWriteAsync(step, label, w => w.PostAsync($"nodes/{step.Node}/ceph/osd/{step.Id}/out", null, token));
        });
    }

    private JobStep InStep(OsdStepArgs step)
    {
        var label = F(Messages.CephOsd_Step_In, step.Name);
        return new JobStep(label, token => OsdWriteAsync(step, label, w => w.PostAsync($"nodes/{step.Node}/ceph/osd/{step.Id}/in", null, token)));
    }

    private JobStep WaitSafeStep(OsdStepArgs step)
    {
        // Wait longer than the maximum duration of a step: its own (parameter + 1 h), never cut before its own timeout.
        var hours = Math.Max(1, settings.GetInteger(CephSettings.OsdSafeHours));
        return new JobStep(F(Messages.CephOsd_Step_WaitSafe, step.Name),
            (context, token) => WaitSafeAsync(step.Datacenter, step.Node, step.OsdId, context, token))
        {
            MaxDuration = TimeSpan.FromHours(hours + 1)
        };
    }

    private JobStep StopStep(OsdStepArgs step)
    {
        var label = F(Messages.CephOsd_Step_Stop, step.Name);
        return new JobStep(label, token =>
        {
            step.Run.StopAttempted = true;
            return OsdWriteAsync(step, label, w => w.PostAsync($"nodes/{step.Node}/ceph/stop", [new("service", step.Name)], token));
        });
    }

    private JobStep DestroyStep(OsdStepArgs step)
    {
        // pveceph osd destroy --cleanup 1 (reserved to root@pam): through the SSH key, otherwise by hand, validated as soon as the OSD has disappeared.
        var (datacenter, node, device, run) = (step.Datacenter, step.Node, step.Device, step.Run);
        var label = F(Messages.CephOsd_Step_Destroy, step.Name);
        return new JobStep(label, async (context, token) =>
        {
            // Both read again before the deletion, which cannot be undone; refused here, the OSD is intact and takes its place back.
            if (!run.DestroyAttempted)
            {
                await EnsureStillSafeAsync(step, token);
                if (device is not null)
                    await EnsureSameDisksAsync(datacenter, node, new Dictionary<string, DiskIdentity?> { [device] = step.Disk }, token);
            }

            run.DestroyAttempted = true;
            run.OldGroup ??= device is null ? null : await DiskGroupAsync(datacenter, node, device, token);
            return await OsdShellAsync(datacenter, step.User, node, NodeSshCommand.OsdDestroy, step.Id, canSkip: false, context, token, step.OsdId);
        }, _ =>
        {
            run.Destroyed = true;
            return Task.CompletedTask;
        });
    }

    private JobStep CreateStep(OsdStepArgs step)
    {
        // Orphan ceph-… group left on the disk (deletion without wipe): deleted first; then pveceph osd create.
        var (datacenter, user, node, device) = (step.Datacenter, step.User, step.Node, step.Device);
        var label = F(Messages.CephOsd_Step_Create, device);
        return new JobStep(label, async (context, token) =>
            {
                await EnsureSameDisksAsync(datacenter, node, new Dictionary<string, DiskIdentity?> { [device!] = step.Disk }, token);
                await WipeOrphanNowAsync(datacenter, user, AuditActions.CephOsd, node, device!, false, context, token);
                return await OsdShellAsync(datacenter, user, node, NodeSshCommand.OsdCreate, device!, canSkip: false, context, token,
                    previous: step.Run);
            },
            _ =>
            {
                step.Run.Created = true;
                return Task.CompletedTask;
            });
    }

    private JobStep BackInStep(OsdStepArgs step) =>
        new(F(Messages.CephOsd_Step_BackIn, step.Name), async (context, token) =>
        {
            // Only if the OSD was taken out by this job, was "in" before, has not been recreated and is still there when read again (drain failed,
            // exceeded or interrupted, stop failed, deletion failed or never made): it takes its place back, intact.
            var run = step.Run;
            var stillThere = run is { OutAttempted: true, WasIn: true, Created: false }
                ? await OsdExistsAsync(step.Datacenter, step.OsdId, token)
                : null;
            if (!CephSetupRules.NeedsBackIn(run.OutAttempted, run.WasIn, run.DestroyAttempted, run.Created, stillThere))
            {
                await context.ReportAsync(Messages.CephOsd_BackInNotNeeded);
                return null;
            }

            await OsdWriteAsync(step, F(Messages.CephOsd_Step_BackIn, step.Name),
                w => w.PostAsync($"nodes/{step.Node}/ceph/osd/{step.Id}/in", null, token));
            run.BackIn = true;
            await context.ReportAsync(F(Messages.CephOsd_BackIn, step.Name));
            return null;
        });

    private JobStep StartStep(OsdStepArgs step)
    {
        var (datacenter, node, osdId, name, device, run) = (step.Datacenter, step.Node, step.OsdId, step.Name, step.Device, step.Run);
        return new JobStep(F(Messages.CephOsd_Step_Start, name), async (context, token) =>
        {
            // Removed: that was the goal, nothing to start.
            if (run is { Removing: true, Destroyed: true })
            {
                await context.ReportAsync(F(Messages.CephOsd_Removed, name));
                return null;
            }

            // Deleted but not recreated: nothing to start, the disk is wiped (to be recreated).
            if (run.Destroyed && !run.Created)
                throw ApiException.InvalidState(F(Messages.CephOsd_DestroyedNotCreated, name, device));
            // Never stopped (failure or interruption before the stop): left as it was.
            if (!run.StopAttempted && !run.Created && !run.Starting)
            {
                await context.ReportAsync(F(Messages.CephOsd_NotStopped, name));
                return null;
            }

            // Recreated: Ceph may have given it another number (the smallest free one); the disk's number is authoritative.
            run.CurrentId = run.Created && device is not null ? await CreatedIdAsync(datacenter, node, device, osdId, token) : osdId;
            var service = CephSetupRules.OsdName(run.CurrentId);
            if (run.CurrentId != osdId)
                await context.ReportAsync(F(Messages.CephOsd_Created, service));
            run.StartSent = true;
            return await OsdWriteAsync(step, F(Messages.CephOsd_Step_Start, service),
                w => w.PostAsync($"nodes/{node}/ceph/start", [new("service", service)], token));
        }, token => run.StartSent ? WaitBackAsync(datacenter, run.CurrentId, run.Created || run.BackIn || (run.Starting && run.WasIn), token) : Task.CompletedTask);
    }

    /// <summary>noout already set (GET /cluster/ceph/flags/noout); null: unreadable (set as a precaution, never removed).</summary>
    private Task<bool?> NooutSetAsync(DatacenterRecord datacenter, CancellationToken ct) => FlagSetAsync(datacenter, "noout", ct);

    /// <summary>Ceph flag already set (GET /cluster/ceph/flags/{flag}); null: unreadable.</summary>
    private async Task<bool?> FlagSetAsync(DatacenterRecord datacenter, string flag, CancellationToken ct)
    {
        try
        {
            var value = await clients.CreateReader(datacenter).GetAsync<JsonElement>($"cluster/ceph/flags/{flag}", ct: ct);
            return value.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.Number => value.TryGetInt32(out var n) ? n != 0 : null,
                JsonValueKind.String => value.GetString() switch
                {
                    "1" or "true" => true,
                    "0" or "false" => false,
                    _ => null
                },
                _ => null
            };
        }
        catch (ApiException)
        {
            return null;
        }
    }

    /// <summary>
    ///     OSD read again (Ceph view) until it is back ("up", and "in" if expected), at most for the delay of the "ceph.osd.retour" parameter: otherwise
    ///     the step fails.
    /// </summary>
    private async Task WaitBackAsync(DatacenterRecord datacenter, int osdId, bool wantIn, CancellationToken ct)
    {
        var deadline = time.GetUtcNow() + TimeSpan.FromSeconds(settings.GetInteger(CephSettings.OsdBackSeconds));
        var poll = settings.PollInterval();
        while (true)
        {
            var overview = await ceph.GetOverviewAsync(datacenter.Id, true, ct);
            if (CephSetupRules.IsBack(overview.Hosts.SelectMany(h => h.Osds).FirstOrDefault(o => o.Id == osdId), wantIn))
                return;
            if (time.GetUtcNow() >= deadline)
                throw ApiException.InvalidState(F(Messages.CephOsd_NotBack, CephSetupRules.OsdName(osdId)));
            await Task.Delay(poll, time, ct);
        }
    }

    /// <summary>
    ///     Waits for Ceph to have drained the OSD taken out (GET /nodes/{node}/ceph/cmd-safety, action=destroy), read again at the check interval,
    ///     at most for the delay of the "ceph.osd.attente" parameter: beyond it the step fails, and the OSD is put back "in", intact.
    /// </summary>
    private async Task<string?> WaitSafeAsync(DatacenterRecord datacenter, string node, int osdId, JobStepContext context, CancellationToken ct)
    {
        var name = CephSetupRules.OsdName(osdId);
        var hours = Math.Max(1, settings.GetInteger(CephSettings.OsdSafeHours));
        var deadline = time.GetUtcNow() + TimeSpan.FromHours(hours);
        var poll = settings.PollInterval();
        var query = new Dictionary<string, string?> { ["service"] = "osd", ["id"] = osdId.ToString(CultureInfo.InvariantCulture), ["action"] = "destroy" };
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct, context.Interrupted);
        while (true)
        {
            string status;
            try
            {
                var (safe, text) = Safety(await clients.CreateReader(datacenter).GetAsync<JsonElement>($"nodes/{node}/ceph/cmd-safety", query, wait.Token));
                if (safe == true)
                {
                    await context.ReportAsync(F(Messages.CephOsd_Safe, name));
                    return null;
                }

                status = text;
            }
            catch (ApiException ex)
            {
                status = ex.Message;
            }

            await context.ReportAsync(F(Messages.CephOsd_NotSafeYet, name, status));
            if (time.GetUtcNow() >= deadline)
                throw ApiException.InvalidState(F(Messages.CephOsd_SafeTimeout, name, hours));
            await Task.Delay(poll, time, wait.Token);
        }
    }

    /// <summary>Number of the OSD created on this disk (disks/list), the previous one if it is not told.</summary>
    private async Task<int> CreatedIdAsync(DatacenterRecord datacenter, string node, string device, int fallback, CancellationToken ct)
    {
        try
        {
            var disks = await clients.CreateReader(datacenter).GetAsync<List<PveDisk>>($"nodes/{node}/disks/list", ct: ct);
            return disks.FirstOrDefault(d => d.DevPath == device) is { } disk && CephSetupRules.OsdsOn(disk.OsdId, disk.OsdIds) is [var id, ..] ? id : fallback;
        }
        catch (ApiException)
        {
            return fallback;
        }
    }

    // ------------------------------------------------------------------ create, delete an OSD (root@pam: SSH key or by hand)

    /// <summary>
    ///     Nodes where an OSD can be created and deleted through the maintenance SSH key (<see cref="CephSetupRules.OsdBySsh" />: key created, node
    ///     reached,
    ///     script that can update itself).
    /// </summary>
    private async Task<Func<string, bool>> OsdBySshAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        var key = await ssh.IsReadyAsync(ct);
        IReadOnlyDictionary<string, int?> joined = key ? await ssh.JoinedAsync(datacenter.Id, ct) : new Dictionary<string, int?>(StringComparer.Ordinal);
        return node => CephSetupRules.OsdBySsh(key, joined.TryGetValue(node, out var version), version);
    }

    /// <summary>
    ///     pveceph osd create (disk <paramref name="device" />) or osd destroy (<paramref name="osdId" />), which the Proxmox API reserves to
    ///     root@pam: through the maintenance SSH key when it is installed (arming checked before the connection, audit of success and failure by
    ///     <see cref="NodeSshService" />); without a key, script too old or node unreachable, a manual step with the exact command, validated
    ///     by itself as soon as the OSD appears (or has disappeared). The command run and failed on the node fails the step.
    /// </summary>
    private async Task<string?> OsdShellAsync(DatacenterRecord datacenter, AppUser user, string node, NodeSshCommand command, string device, bool canSkip,
        JobStepContext context, CancellationToken ct, int osdId = -1, OsdRun? previous = null, string? deviceClass = null, bool encrypted = false,
        string? dbDev = null, string? walDev = null)
    {
        var create = command == NodeSshCommand.OsdCreate;
        var name = CephSetupRules.OsdName(osdId);
        var argument = create ? NodeSshRules.OsdCreateArgument(device, deviceClass, encrypted, dbDev, walDev) : NodeSshRules.OsdIdArgument(osdId);
        var shell = create
            ? NodeSshRules.OsdCreateCommand(device, deviceClass, encrypted, dbDev, walDev)
            : (argument is null ? null : NodeSshRules.OsdShellCommand(command, argument)) ?? $"pveceph osd destroy {osdId.ToString(CultureInfo.InvariantCulture)} --cleanup 1";
        Func<CancellationToken, Task<bool>> detect = create
            ? token => OsdOnDiskAsync(datacenter, node, device, previous, token)
            : async token => await OsdExistsAsync(datacenter, osdId, token) == false;
        JobManualActionRequiredException Manual(string reason, string? output) =>
            new(new JobManualAction($"{reason} {F(create ? Messages.CephOsd_Manual_Create : Messages.CephOsd_Manual_Destroy, node, name)}", shell, output, canSkip)
            {
                Detect = detect, DoneMustBeSeen = true
            });

        if (argument is null || !(await OsdBySshAsync(datacenter, ct))(node))
            throw Manual(F(Messages.CephOsd_Ssh_NotReady, ObjectList.Block(node)), null);
        var run = await ssh.RunAsync(datacenter, node, command, user, lines => context.AppendOutputAsync(lines), ct, argument);
        if (run.Success)
        {
            await context.ReportAsync(F(Messages.CephOsd_Ssh_Done, shell));
            return null;
        }

        if (run.CommandFailed)
        {
            throw ApiException.InvalidState(F(Messages.CephOsd_Ssh_Failed, shell, node, LastLine(run) ?? run.Error));
        }

        throw Manual(F(Messages.CephOsd_Ssh_Unavailable, run.Error), run.Tail);
    }

    /// <summary>
    ///     An OSD of the cluster is on this disk (disks/list read again, Ceph view read again) and, after a deletion
    ///     (<paramref name="previous" />), it is
    ///     a new one (<see cref="CephSetupRules.IsNewOsd" />): creation observed.
    /// </summary>
    private async Task<bool> OsdOnDiskAsync(DatacenterRecord datacenter, string node, string device, OsdRun? previous, CancellationToken ct)
    {
        var disks = await clients.CreateReader(datacenter).GetAsync<List<PveDisk>>($"nodes/{node}/disks/list", ct: ct);
        var on = disks.FirstOrDefault(d => d.DevPath == device) is { } disk ? CephSetupRules.OsdsOn(disk.OsdId, disk.OsdIds) : [];
        if (on.Count == 0)
            return false;
        var overview = await ceph.GetOverviewAsync(datacenter.Id, true, ct);
        if (!overview.Available)
            return false;
        var cluster = overview.Hosts.SelectMany(h => h.Osds).Select(o => o.Id).ToHashSet();
        var seen = on.Where(cluster.Contains).ToList();
        if (previous is null || seen.Count == 0)
            return seen.Count > 0;
        var group = seen.Contains(previous.OriginalId) && previous.OldGroup is not null ? await DiskGroupAsync(datacenter, node, device, ct) : null;
        return CephSetupRules.IsNewOsd(seen, previous.OriginalId, previous.OldGroup, group, previous.Destroyed);
    }

    /// <summary>LVM group of the disk (GET /nodes/{node}/disks/lvm); null: unreadable, none or several.</summary>
    private async Task<string?> DiskGroupAsync(DatacenterRecord datacenter, string node, string device, CancellationToken ct) =>
        await ReadGroupsAsync(clients.CreateReader(datacenter), node, ct) is { } groups
        && groups.Where(g => g.Devices.Contains(device, StringComparer.Ordinal)).ToList() is [var single]
            ? single.Name
            : null;

    /// <summary>The OSD is in the cluster (Ceph view read again); null: unreadable.</summary>
    private async Task<bool?> OsdExistsAsync(DatacenterRecord datacenter, int osdId, CancellationToken ct) =>
        await ClusterOsdsAsync(datacenter, ct) is { } osds ? osds.Contains(osdId) : null;
}
