using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     OSDs restarted by Health (datacenter, OSD, when), kept in the database: still slow afterwards, including after a restart of {app},
///     the action becomes "Take the OSD out". One reserved settings row per OSD ("systeme." prefix, outside the catalog).
/// </summary>
public interface ICephRestartLog
{
    Task<DateTimeOffset?> LastAsync(string datacenterId, int osdId, CancellationToken ct);

    Task MarkAsync(string datacenterId, int osdId, DateTimeOffset at, CancellationToken ct);
}

internal sealed class CephRestartLog(IDbContextFactory<WilcoDbContext> contexts) : ICephRestartLog
{
    private static string RowKey(string datacenterId, int osdId) => $"{SettingsService.SystemPrefix}sante.osd.{datacenterId}:{osdId.ToString(CultureInfo.InvariantCulture)}";

    public async Task<DateTimeOffset?> LastAsync(string datacenterId, int osdId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var key = RowKey(datacenterId, osdId);
        var value = await db.AppSettings.AsNoTracking().Where(s => s.Key == key).Select(s => s.Value).FirstOrDefaultAsync(ct);
        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at) ? at : null;
    }

    public async Task MarkAsync(string datacenterId, int osdId, DateTimeOffset at, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var key = RowKey(datacenterId, osdId);
        var value = at.ToString("O", CultureInfo.InvariantCulture);
        var row = await db.AppSettings.FirstOrDefaultAsync(s => s.Key == key, ct);
        if (row is null)
            db.AppSettings.Add(new SettingRow { Key = key, Value = value, UpdatedAt = at, UpdatedBy = "Wilco" });
        else
        {
            row.Value = value;
            row.UpdatedAt = at;
        }

        await db.SaveChangesAsync(ct);
    }
}

/// <summary>
///     Ceph actions of Health, common to the items that target an OSD. Invariants: only one OSD out at a time if
///     the redundancy does not allow it (<see cref="CephHealthFixRules.OutRefusal" />, checked again by the API before writing); never any
///     destruction of an OSD here ("Remove" stays ticked by hand, name retyped); noout set and removed by the same action (restart). Writes
///     through <see cref="ICephSetupService" /> (arming veto, audit, job); no Ceph action is done on its own.
/// </summary>
internal sealed class CephHealthGestures(ICephService ceph, ICephSetupService setup, ISettingsService settings, TimeProvider time, ICephRestartLog restarts)
{

    internal sealed record Plan(CephOsdGesture Gesture, string Cause, int OsdId = -1, string? Service = null, string? Target = null, string? Blocker = null);

    private static string Label(CephOsdDto osd) => osd.Host is null ? osd.Name : $"{osd.Name} ({osd.Host})";

    private Task<CephOverviewDto> OverviewAsync(string datacenterId, CancellationToken ct) => ceph.GetOverviewAsync(datacenterId, true, ct);

    private async Task<IReadOnlyList<CephFailureDto>> FailuresAsync(string datacenterId, CancellationToken ct)
    {
        try
        {
            return (await setup.FailuresAsync(datacenterId, ct)).Items;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Unreadable cause (no key, unreachable node): the diagnosis falls back to the restart.
            return [];
        }
    }

    /// <summary>Stopped or out OSD to handle first and its action; null: none left.</summary>
    public async Task<Plan?> StoppedAsync(string datacenterId, CancellationToken ct)
    {
        var overview = await OverviewAsync(datacenterId, ct);
        var osds = overview.Hosts.SelectMany(h => h.Osds).ToList();
        if (CephHealthFixRules.FirstStopped(osds) is not { } osd)
            return null;
        var failure = (await FailuresAsync(datacenterId, ct)).FirstOrDefault(f => f.Service == osd.Name);
        var gesture = CephHealthFixRules.ChooseStopped(osd, failure);
        var cause = gesture switch
        {
            CephOsdGesture.None when osd.Status == "destroyed" => F(Messages.CephFix_Cause_Destroyed, osd.Name),
            CephOsdGesture.None => F(Messages.CephFix_Cause_KeyRefused, osd.Name),
            _ => F(Messages.CephFix_Cause_OsdStopped, osd.Name, osd.Host ?? failure?.Node ?? "?", failure?.State ?? (osd.Up ? Messages.Ceph_Osd_Out : Messages.Ceph_Osd_Down))
        };
        var blocker = gesture == CephOsdGesture.TakeOut ? CephHealthFixRules.OutRefusal(overview.Pools, osds, osd.Id) : null;
        return new Plan(gesture, cause, osd.Id, osd.Name, Label(osd), blocker);
    }

    /// <summary>Slow OSD to handle (those cited by Ceph first): restart, or mark out if still slow after a recent restart.</summary>
    public async Task<Plan?> SlowAsync(string datacenterId, IReadOnlyList<int> cited, CancellationToken ct, Func<CephOsdDto, CancellationToken, Task<string?>>? wornDisk = null)
    {
        var overview = await OverviewAsync(datacenterId, ct);
        var osds = overview.Hosts.SelectMany(h => h.Osds).ToList();
        if (CephHealthFixRules.SlowTarget(osds, cited, settings.GetInteger(FicheDatacenterSettings.CephSlowOsdMs)) is not { } osd)
            return null;
        var window = TimeSpan.FromHours(Math.Max(1, settings.GetInteger(HealthSettings.SafeFixesWindowHours)));
        // SMART and disk wear read before the action; worn disk, the OSD is marked out without restarting it first.
        var worn = wornDisk is null ? null : await wornDisk(osd, ct);
        var gesture = CephHealthFixRules.ChooseSlow(await restarts.LastAsync(datacenterId, osd.Id, ct), time.GetUtcNow(), window, worn is not null);
        var cause = worn is not null
            ? F(Messages.CephFix_Cause_WornDisk, osd.Name, osd.Host ?? "?", worn)
            : gesture == CephOsdGesture.TakeOut
            ? F(Messages.CephFix_Cause_StillSlow, osd.Name, osd.Host ?? "?")
            : F(Messages.CephFix_Cause_Slow, osd.Name, osd.Host ?? "?", CephPageRules.LatencyText(osd));
        var blocker = gesture == CephOsdGesture.TakeOut ? CephHealthFixRules.OutRefusal(overview.Pools, osds, osd.Id) : null;
        return new Plan(gesture, cause, osd.Id, osd.Name, Label(osd), blocker);
    }

    /// <summary>Stopped monitor (cause read by the SSH key): "Restart the monitor".</summary>
    public async Task<Plan?> MonitorAsync(string datacenterId, CancellationToken ct)
    {
        var failure = (await FailuresAsync(datacenterId, ct)).FirstOrDefault(f => f.Kind == "mon");
        return failure is null
            ? null
            : new Plan(failure.CanFix ? CephOsdGesture.Unblock : CephOsdGesture.None, F(Messages.CephFix_Cause_MonDown, failure.Service, failure.Node),
                Service: failure.Service, Target: failure.Service, Blocker: failure.CanFix ? null : failure.Note);
    }

    public static HealthFixDiagnosis Diagnosis(Plan? plan, bool monitor = false) => plan switch
    {
        null => new HealthFixDiagnosis(Messages.CephFix_Cause_Fixed),
        { Gesture: CephOsdGesture.None } => new HealthFixDiagnosis(plan.Cause, Blocker: plan.Blocker),
        _ => new HealthFixDiagnosis(plan.Cause, GestureLabel(plan.Gesture, monitor), GestureIcon(plan.Gesture), plan.Target, plan.Blocker, Shown: Shown(plan))
    };

    /// <summary>Action and daemon shown by the dialog, sent back with the action: a restart never becomes an exit.</summary>
    private static string Shown(Plan plan) => $"{plan.Gesture}:{plan.Service}";

    private static string GestureLabel(CephOsdGesture gesture, bool monitor) => gesture switch
    {
        CephOsdGesture.Unblock => monitor ? Messages.CephFix_Gesture_Monitor : Messages.CephFix_Gesture_Unblock,
        CephOsdGesture.Restart => Messages.CephFix_Gesture_Restart,
        CephOsdGesture.TakeOut => Messages.CephFix_Gesture_TakeOut,
        _ => Messages.CephFix_Gesture_BackIn
    };

    private static string GestureIcon(CephOsdGesture gesture) => gesture switch
    {
        CephOsdGesture.TakeOut => "bi-box-arrow-right",
        CephOsdGesture.BackIn => "bi-box-arrow-in-left",
        _ => "bi-arrow-repeat"
    };

    /// <summary>The action of the plan (read again just now by the caller); refused if there is none, if redundancy forbids it or if it is not the
    /// one shown.</summary>
    public async Task<OperationResult> RunAsync(HealthFixContext context, Plan? plan, CancellationToken ct)
    {
        var (datacenterId, user) = (context.TargetId, context.User);
        if (plan is null || plan.Gesture == CephOsdGesture.None || plan.Blocker is not null)
            throw ApiException.InvalidState(plan?.Blocker ?? plan?.Cause ?? Messages.CephFix_Cause_Fixed);
        HealthFixShown.Ensure(context, Diagnosis(plan));
        var job = plan.Gesture switch
        {
            CephOsdGesture.Unblock => await setup.UnblockAsync(datacenterId, plan.Service!, user, false, ct),
            CephOsdGesture.Restart => await setup.RestartOsdAsync(datacenterId, plan.OsdId, user, false, ct),
            CephOsdGesture.TakeOut => await setup.TakeOutOsdAsync(datacenterId, plan.OsdId, user, ct),
            _ => await setup.BackInOsdAsync(datacenterId, plan.OsdId, user, ct)
        };
        if (plan.Gesture == CephOsdGesture.Restart)
            await restarts.MarkAsync(datacenterId, plan.OsdId, time.GetUtcNow(), ct);
        return new OperationResult { Job = job, OperationNumber = job.OperationNumber };
    }
}

/// <summary>ceph-osd: OSD stopped or out → start again, restart, mark out (missing disk: copy again then remove the disk) or bring back in.</summary>
internal sealed class CephOsdHealthFix(ICephService ceph, ICephSetupService setup, ISettingsService settings, TimeProvider time, ICephRestartLog restarts) : IHealthFix
{
    private readonly CephHealthGestures _Gestures = new(ceph, setup, settings, time, restarts);

    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.CephOsd];
    public bool IsSafeAuto => false;
    public bool IsDeletion => false;

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct) =>
        CephHealthGestures.Diagnosis(await _Gestures.StoppedAsync(context.TargetId, ct));

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct) =>
        await _Gestures.RunAsync(context, await _Gestures.StoppedAsync(context.TargetId, ct), ct);
}

/// <summary>
///     ceph-slow-osd and the BlueStore slow operations alert: restart the OSD (noout set then removed); still slow afterwards → mark it out.
///     The BlueStore alert is then cleared with "Clean up the events".
/// </summary>
internal sealed class CephSlowOsdHealthFix(ICephService ceph, ICephSetupService setup, ISettingsService settings, TimeProvider time, ICephRestartLog restarts,
    IInventoryService? inventory = null, IProxmoxClientFactory? clients = null) : IHealthFix
{
    private readonly CephHealthGestures _Gestures = new(ceph, setup, settings, time, restarts);

    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.CephSlowOsd, HealthCheckIds.CephCheck("BLUESTORE_SLOW_OP_ALERT")];
    public bool IsSafeAuto => false;
    public bool IsDeletion => false;

    private static IReadOnlyList<int> Cited(HealthFindingDto finding) =>
        CephHealthFixRules.OsdIdsIn(string.Join(' ', new[] { finding.Title, finding.Detail }.Concat(finding.Items.Select(i => i.Label)).OfType<string>()));

    /// <summary>Reason said if the OSD disk is worn (SMART failed or wear below the threshold of the settings); null: healthy or unreadable disk.</summary>
    private async Task<string?> WornDiskAsync(string datacenterId, CephOsdDto osd, CancellationToken ct)
    {
        if (inventory is null || clients is null || string.IsNullOrEmpty(osd.Host))
            return null;
        try
        {
            var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
            var disks = await clients.CreateReader(datacenter).GetAsync<List<PveDisk>>($"nodes/{Uri.EscapeDataString(osd.Host)}/disks/list", ct: ct);
            var disk = disks.FirstOrDefault(d => d.OsdId == osd.Id || d.OsdIds?.Contains(osd.Id) == true);
            return disk is null ? null : WornReason(disk.Health, NodeHealthRules.Wearout(disk.Wearout),
                DiskHealthThresholds.From(setting => settings.GetInteger(setting)));
        }
        catch (Exception ex) when (ex is ProxmoxApiException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            // Unreadable disks: the action stays the previous one (restart first).
            return null;
        }
    }

    /// <summary>SMART failed, otherwise wear below the warning threshold: the reason in a few words; null: healthy disk.</summary>
    internal static string? WornReason(string? health, int? remaining, DiskHealthThresholds thresholds)
    {
        if (NodeHealthRules.Smart(health) is not null)
            return string.Format(CultureInfo.CurrentCulture, Messages.CephFix_Worn_Smart, health);
        return thresholds.Wearout(remaining) is not null
            ? string.Format(CultureInfo.CurrentCulture, Messages.CephFix_Worn_Wearout, remaining)
            : null;
    }

    private Task<CephHealthGestures.Plan?> PlanAsync(HealthFixContext context, CancellationToken ct) =>
        _Gestures.SlowAsync(context.TargetId, Cited(context.Finding), ct, (osd, token) => WornDiskAsync(context.TargetId, osd, token));

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct) =>
        CephHealthGestures.Diagnosis(await PlanAsync(context, ct));

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct) =>
        await _Gestures.RunAsync(context, await PlanAsync(context, ct), ct);
}

/// <summary>ceph.mon_down: "Restart the monitor" (wait for quorum, reset-failed and restart).</summary>
internal sealed class CephMonitorHealthFix(ICephService ceph, ICephSetupService setup, ISettingsService settings, TimeProvider time, ICephRestartLog restarts) : IHealthFix
{
    private readonly CephHealthGestures _Gestures = new(ceph, setup, settings, time, restarts);

    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.CephCheck("MON_DOWN")];
    public bool IsSafeAuto => false;
    public bool IsDeletion => false;

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct) =>
        CephHealthGestures.Diagnosis(await _Gestures.MonitorAsync(context.TargetId, ct), monitor: true);

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct) =>
        await _Gestures.RunAsync(context, await _Gestures.MonitorAsync(context.TargetId, ct), ct);
}

/// <summary>ceph-status (degraded status without a readable alert): router to the action of the stopped OSD, then of the slow OSD; otherwise
/// nothing.</summary>
internal sealed class CephStatusHealthFix(ICephService ceph, ICephSetupService setup, ISettingsService settings, TimeProvider time, ICephRestartLog restarts) : IHealthFix
{
    private readonly CephHealthGestures _Gestures = new(ceph, setup, settings, time, restarts);

    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.CephStatus];
    public bool IsSafeAuto => false;
    public bool IsDeletion => false;

    private async Task<CephHealthGestures.Plan> RouteAsync(string datacenterId, CancellationToken ct) =>
        await _Gestures.StoppedAsync(datacenterId, ct) ?? await _Gestures.SlowAsync(datacenterId, [], ct)
        ?? new CephHealthGestures.Plan(CephOsdGesture.None, Messages.CephFix_Cause_Unknown);

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct) =>
        CephHealthGestures.Diagnosis(await RouteAsync(context.TargetId, ct));

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct) =>
        await _Gestures.RunAsync(context, await RouteAsync(context.TargetId, ct), ct);
}

/// <summary>ceph-capacity and nearly full OSDs: free disks of the Ceph nodes → "Add OSDs"; otherwise space is freed by hand (ticked).</summary>
internal sealed class CephCapacityHealthFix(ICephSetupService setup) : IHealthFix
{
    public IReadOnlyCollection<string> Checks { get; } =
        [HealthCheckIds.CephCapacity, HealthCheckIds.CephCheck("OSD_NEARFULL"), HealthCheckIds.CephCheck("OSD_BACKFILLFULL")];

    public bool IsSafeAuto => false;
    public bool IsDeletion => false;

    /// <summary>Free disks of only the nodes that already carry OSDs (checked again by the API before creation).</summary>
    private async Task<IReadOnlyList<CephDiskRef>> FreeDisksAsync(string datacenterId, CancellationToken ct) =>
        (await setup.PlanAsync(datacenterId, ct)).Nodes.Where(n => n.Osds > 0)
        .SelectMany(n => n.FreeDisks.Select(d => new CephDiskRef { Node = n.Name, DevPath = d.DevPath })).ToList();

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var disks = await FreeDisksAsync(context.TargetId, ct);
        var shown = Shown(disks);
        return disks.Count == 0
            ? new HealthFixDiagnosis(Messages.CephFix_Cause_NoFreeDisk)
            : new HealthFixDiagnosis(string.Format(CultureInfo.CurrentCulture, Messages.CephFix_Cause_FreeDisks, disks.Count), Messages.CephFix_Gesture_AddOsds,
                "bi-plus-circle", shown, Shown: shown);
    }

    /// <summary>List shown in the dialog, sent back with the action: only those disks are erased.</summary>
    internal static string Shown(IEnumerable<CephDiskRef> disks) => string.Join(", ", disks.Select(d => $"{d.Node} {d.DevPath}"));

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var disks = await FreeDisksAsync(context.TargetId, ct);
        if (disks.Count == 0)
            throw ApiException.InvalidState(Messages.CephFix_Cause_NoFreeDisk);
        // A disk plugged in (or removed) since the dialog was opened: nothing is erased without having been shown.
        if (!string.Equals(context.Shown, Shown(disks), StringComparison.Ordinal))
            throw ApiException.Conflict(Messages.Sante_Fix_Changed);
        var job = await setup.AddOsdsAsync(context.TargetId, new CephOsdBatchRequest { Disks = disks }, context.User, ct);
        return new OperationResult { Job = job, OperationNumber = job.OperationNumber };
    }
}

/// <summary>
///     ceph.pool_no_redundancy: single-copy pools moved to size 3 / min_size 2 (<c>ICephSetupService.SetRedundancyAsync</c>: job,
///     arming, audit). Refused without three nodes with OSDs; the list shown must be the one read again at the action, otherwise 409. Never done
///     on its own: Ceph copies the data again and takes three times the space.
/// </summary>
internal sealed class CephPoolRedundancyHealthFix(ICephService ceph, ICephSetupService setup) : IHealthFix
{
    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.CephCheck("POOL_NO_REDUNDANCY")];
    public bool IsSafeAuto => false;
    public bool IsDeletion => false;

    /// <summary>Right of the Ceph page: manage Ceph on the datacenter.</summary>
    public HealthFixRight Right { get; } = new(UserRoles.ManageCeph, Capabilities.NodesMaintenance);

    private async Task<(IReadOnlyList<string> Pools, string? Blocker)> PlanAsync(string datacenterId, CancellationToken ct)
    {
        var overview = await ceph.GetOverviewAsync(datacenterId, true, ct);
        var pools = CephHealthFixRules.NoRedundancy(overview.Pools);
        return ([.. pools.Select(p => p.Name)], pools.Count == 0 ? Messages.CephFix_Cause_RedundancyNone : CephHealthFixRules.RedundancyRefusal(overview, pools));
    }

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var (pools, blocker) = await PlanAsync(context.TargetId, ct);
        var names = string.Join(", ", pools);
        return pools.Count == 0
            ? new HealthFixDiagnosis(Messages.CephFix_Cause_RedundancyNone, Blocker: blocker)
            : new HealthFixDiagnosis(string.Format(CultureInfo.CurrentCulture, Messages.CephFix_Cause_Redundancy, ObjectList.Block(pools)), Messages.CephFix_Gesture_Redundancy,
                "bi-files", ObjectList.Lines(pools), blocker, Shown: names);
    }

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var (pools, blocker) = await PlanAsync(context.TargetId, ct);
        if (blocker is not null)
            throw ApiException.InvalidState(blocker);
        if (!string.Equals(context.Shown, string.Join(", ", pools), StringComparison.Ordinal))
            throw ApiException.Conflict(Messages.Sante_Fix_Changed);
        var job = await setup.SetRedundancyAsync(context.TargetId, pools, context.User, ct);
        return new OperationResult { Job = job, OperationNumber = job.OperationNumber };
    }
}

/// <summary>ceph-pool-sites: the existing 2-site rule applied to the pool (data copy announced); without a rule, "Ceph sites" creates it.</summary>
internal sealed class CephPoolSitesHealthFix(ICephService ceph, ICephSetupService setup) : IHealthFix
{
    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.CephPoolSites];
    public bool IsSafeAuto => false;
    public bool IsDeletion => false;

    /// <summary>
    ///     All the pools that do not spread, in one dialog (one row each): targeted rule, volume to move, pace (one pool at a
    ///     time by default); greyed with the reason when it is not safe.
    /// </summary>
    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var overview = await ceph.GetOverviewAsync(context.TargetId, true, ct);
        var plan = CephSiteRules.SpreadPlan(overview.Hosts, overview.Pools);
        if (plan.Pools.Count == 0)
            return new HealthFixDiagnosis(Messages.CephFix_SpreadNothing);
        var why = overview.Pools.FirstOrDefault(p => p.Name == context.Subject)?.SitesWhy;
        var cause = (plan.Pools is [var one] ? string.Format(CultureInfo.CurrentCulture, Messages.CephFix_Cause_SitesOne, one.Pool)
            : string.Format(CultureInfo.CurrentCulture, Messages.CephFix_Cause_Sites, plan.Pools.Count)) + (why is null ? "" : " " + why + ".");
        var target = plan.Pools is [var only] ? only.Pool : string.Format(CultureInfo.CurrentCulture, Messages.CephFix_Target_Pools, plan.Pools.Count);
        return new HealthFixDiagnosis(cause, Messages.CephFix_Gesture_SpreadAll, "bi-diagram-3", target, CephSiteRules.SpreadRefusal(overview, plan),
            Shown: CephHealthFixRules.SpreadOneByOne, PoolSites: new HealthFixPoolSitesDto(plan.Pools, plan.RulesToCreate, plan.Bytes));
    }

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var job = await setup.SpreadPoolsAsync(context.TargetId, context.Shown != CephHealthFixRules.SpreadAll, context.User, ct);
        return new OperationResult { Job = job, OperationNumber = job.OperationNumber };
    }
}
