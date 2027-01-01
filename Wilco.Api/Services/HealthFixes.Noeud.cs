using System.Globalization;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.LinkedModules;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

// Health, actions of the "node and host" family: node off, loaded node, time zones, entry URL.
// None of these classes runs on its own: a node may be off on purpose (maintenance), migrating moves load, changing a time zone
// shifts the backups, an entry URL changes the connection.

/// <summary>
///     node-offline: node off, powered on by its IPMI (<c>PowerOnAsync</c>, "NodePowerOn" audit); frozen node (on according to its IPMI,
///     silent to Proxmox, no running VM visible), cold restarted (<c>PowerCycleAsync</c>, "NodePowerCycle" audit). Arming.
/// </summary>
public sealed class NodeOfflineFix(INodeHardwareService hardware, IInventoryService inventory) : IHealthFix
{
    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.NodeOffline];
    public bool IsSafeAuto => false;
    public bool IsDeletion => false;
    public bool IsHeavyRead => true;

    private const string PowerOn = "on";
    private const string PowerCycle = "cycle";

    private async Task<(HealthFixDiagnosis Diagnosis, bool Cycle)> PlanAsync(HealthFixContext context, CancellationToken ct)
    {
        var node = context.Subject ?? "";
        var cause = HealthFixService.CauseOf(context.Finding);
        var dto = await hardware.GetAsync(context.TargetId, node, ct);
        if (dto.Card is null)
            return (new HealthFixDiagnosis(cause, Blocker: string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_PowerOn_NoCard, node)), false);
        if (!dto.Read)
            return (new HealthFixDiagnosis(cause, Blocker: string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_PowerOn_Unread, node, dto.Error)), false);
        // Off for its maintenance: somebody may be working in it, only the person who put it there turns it back on.
        if (dto.Maintenance is { } maintenance)
            return (new HealthFixDiagnosis(cause, Blocker: string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Quorum_NoCard, node,
                string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Quorum_InMaintenance, maintenance))), false);
        if (dto.CanPowerOn)
            return (new HealthFixDiagnosis(string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_PowerOn_Cause, node), Messages.Sante_Fix_PowerOn_Gesture, "bi-power", node,
                Shown: PowerOn), false);
        if (dto.Power != HostPowerState.On)
            return (new HealthFixDiagnosis(cause, Blocker: string.Format(CultureInfo.CurrentCulture, Messages.Hardware_NoPowerOn, node)), false);

        // On according to the IPMI: frozen only if it no longer answers the API and shows no running VM.
        var datacenter = await inventory.GetDatacenterAsync(context.TargetId, ct);
        if (NodeHardwareRules.PowerCycleRefusal(await inventory.GetNodesAsync(datacenter, ct), node) is { } refusal)
            return (new HealthFixDiagnosis(cause, Blocker: refusal), false);
        var running = NodeHardwareRules.GuestsThatMayRun(await inventory.GetGuestsAsync(datacenter, ct), node).Select(g => g.Name).Take(5).ToList();
        if (running.Count > 0)
            return (new HealthFixDiagnosis(cause, Blocker: string.Format(CultureInfo.CurrentCulture, Messages.Hardware_PowerCycleGuests, node, ObjectList.Block(running))), false);
        return (new HealthFixDiagnosis(string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_PowerCycle_Cause, node), Messages.Sante_Fix_PowerCycle_Gesture,
            "bi-arrow-repeat", node, Shown: PowerCycle), true);
    }

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        return (await PlanAsync(context, ct)).Diagnosis;
    }

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var (diagnosis, cycle) = await PlanAsync(context, ct);
        if (diagnosis.Blocker is { } blocker)
            throw ApiException.InvalidState(blocker);
        // "Power on" dialog, node powered on in the meantime (it is still booting): never a cold restart instead.
        HealthFixShown.Ensure(context, diagnosis);
        if (cycle)
            await hardware.PowerCycleAsync(context.TargetId, context.Subject ?? "", context.User, ct);
        else
            await hardware.PowerOnAsync(context.TargetId, context.Subject ?? "", context.User, ct);
        return new OperationResult();
    }
}

/// <summary>
///     node-cpu, node-ram, node-peak-cpu, node-peak-ram: live migrate the most demanding VM of the node to the advised node
///     (<c>GuestOperationsService.MigrateAsync</c>: plan, audit, task tracking). For a past peak, the VM is chosen on the "24 h"
///     history at the time of the peak; without history, the most demanding one of the moment. A VM that already left the node after the peak
///     (migration audit): item settled, nothing more offered as long as no peak is measured after that action. node-iowait has its own action:
///     <see cref="NodeIoWaitFix" />.
/// </summary>
internal sealed class NodeLoadMigrateFix(IInventoryService inventory, IGuestOperationsService guests, UsagePeakCache? peaks = null, ISettingsService? settings = null,
    IAuditRepository? audits = null) : IHealthFix
{
    /// <summary>Tolerated gap between the time of the peak and the reading of a VM: one step of the "day" history (30 min).</summary>
    internal const long PeakWindowSeconds = 1800;

    /// <summary>Right of "Migrate" on the VM page.</summary>
    public HealthFixRight Right { get; } = new(UserRoles.MigrateVm, Capabilities.VmMigrate);

    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.NodeCpu, HealthCheckIds.NodeRam, HealthCheckIds.NodePeakCpu, HealthCheckIds.NodePeakRam];
    public bool IsSafeAuto => false;
    public bool IsDeletion => false;

    private async Task<(HealthFixDiagnosis Diagnosis, GuestSummary? Guest, string? Target)> PlanAsync(HealthFixContext context, CancellationToken ct)
    {
        var node = context.Subject ?? "";
        var datacenter = await inventory.GetDatacenterAsync(context.TargetId, ct);
        var kind = context.Check is HealthCheckIds.NodePeakRam or HealthCheckIds.NodeRam ? NodeLoadKind.Ram : NodeLoadKind.Cpu;
        var peakTime = PeakTimeOf(context, node, kind);
        if (peakTime is { } peakAt && await ReliefAsync(context.TargetId, node, peakAt, ct) is { } relief)
        {
            // Already relieved after the peak: nothing more (nor the next VM) as long as no new peak is measured after the action.
            if (PeakAfter(context.TargetId, node, kind, relief) is not { } again)
            {
                var handled = string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Migrate_Relieved, node,
                    DateTimeOffset.FromUnixTimeSeconds(relief).ToLocalTime().ToString("dd/MM HH:mm", CultureInfo.CurrentCulture));
                return (new HealthFixDiagnosis(handled, Blocker: handled), null, null);
            }

            peakTime = again.Time;
        }

        var all = await inventory.GetGuestsAsync(datacenter, ct);
        var guest = peakTime is { } at ? AtPeak(all, context.TargetId, node, kind, at) : null;
        var cause = HealthFixService.CauseOf(context.Finding);
        var atPeak = guest is not null;
        guest ??= NodeFixRules.Heaviest(all, node, kind);
        if (guest is null)
            return (new HealthFixDiagnosis(cause, Blocker: string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Migrate_NoGuest, node)), null, null);
        var plan = await guests.GetMigrationPlanAsync(context.TargetId, guest.VmId, ct);
        var target = NodeFixRules.HotTarget(plan);
        var blocked = NodeFixRules.ColdOnly(plan) ? Messages.Sante_Fix_Migrate_ColdOnly : Messages.Sante_Fix_Migrate_NoTarget;
        // The most demanding one fits nowhere: the next ones (at most 4 more), which also relieve the node.
        foreach (var next in NodeFixRules.ByLoad(all, node, kind).Where(g => g.VmId != guest.VmId).Take(target is null ? 4 : 0))
        {
            var nextPlan = await guests.GetMigrationPlanAsync(context.TargetId, next.VmId, ct);
            if (NodeFixRules.HotTarget(nextPlan) is not { } found)
                continue;
            (guest, target, atPeak, plan) = (next, found, false, nextPlan);
            break;
        }

        if (target is null)
            // Action named but blocked: the row shows "Migrate" greyed with the reason, or "Free the RAM" for a RAM item.
            return (new HealthFixDiagnosis(cause, Messages.Sante_Fix_Migrate_Gesture, "bi-arrow-left-right",
                Blocker: string.Format(CultureInfo.CurrentCulture, blocked, guest.Name)), guest, null);
        var (arrival, noArrival) = await HealthFixShown.ArrivalAsync(inventory, datacenter, plan, target, guest.Name, ct);
        if (noArrival is not null)
            return (new HealthFixDiagnosis(cause, Messages.Sante_Fix_Migrate_Gesture, "bi-arrow-left-right", Blocker: noArrival), guest, null);
        var line = atPeak && peakTime is { } time
            ? string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Migrate_PeakCause, node, guest.Name, target.Node,
                DateTimeOffset.FromUnixTimeSeconds(time).ToLocalTime().ToString("dd/MM HH:mm", CultureInfo.CurrentCulture))
            : string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Migrate_Cause, node, guest.Name, target.Node);
        return (new HealthFixDiagnosis(line, Messages.Sante_Fix_Migrate_Gesture, "bi-arrow-left-right", $"{guest.Name} → {target.Node}",
            Shown: HealthFixShown.Migration(guest.VmId, target.Node), Arrival: arrival), guest, target.Node);
    }

    /// <summary>Time of the peak of a "peak" item (period from the Settings); null for a current item or without history.</summary>
    private long? PeakTimeOf(HealthFixContext context, string node, NodeLoadKind kind) =>
        context.Check is HealthCheckIds.NodePeakCpu or HealthCheckIds.NodePeakRam && peaks is not null && settings is not null
            ? peaks.NodePeakTime(context.TargetId, node, kind == NodeLoadKind.Ram, (int)settings.GetInteger(HealthSettings.NodePeakHours))
            : null;

    /// <summary>Last migration of a VM off the node started after the peak (audit); null without one or without a readable audit.</summary>
    private async Task<long?> ReliefAsync(string datacenterId, string node, long peakTime, CancellationToken ct)
    {
        if (audits is null)
            return null;
        var page = await audits.QueryAsync(new AuditQuery
        {
            Action = AuditActions.Migrate, DatacenterId = datacenterId, From = DateTimeOffset.FromUnixTimeSeconds(peakTime)
        }, ct);
        return NodePeakRules.ReliefAfter(page.Items, node, peakTime);
    }

    /// <summary>Node peak measured after the action, above the threshold of the Settings; null otherwise.</summary>
    private NodePeakBreach? PeakAfter(string datacenterId, string node, NodeLoadKind kind, long relief)
    {
        if (peaks?.Get(datacenterId) is not { } history || !history.Nodes.TryGetValue(node, out var series) || settings is null)
            return null;
        var ram = kind == NodeLoadKind.Ram;
        var threshold = settings.GetInteger(ram ? HealthSettings.NodePeakRamPercent : HealthSettings.NodePeakCpuPercent) / 100.0;
        return NodePeakRules.PeakAfterRelief(ram ? NodePeakMetric.Memory : NodePeakMetric.Cpu, ram ? series.Mem : series.Cpu, threshold, relief, PeakWindowSeconds);
    }

    private GuestSummary? AtPeak(IReadOnlyList<GuestSummary> all, string datacenterId, string node, NodeLoadKind kind, long time) =>
        peaks?.Get(datacenterId) is { } history
            ? NodeFixRules.HeaviestAt(all.Select(g => (g, history.Guests.TryGetValue(g.VmId, out var h) ? kind == NodeLoadKind.Ram ? h.Mem : h.Cpu : null)), node, time,
                PeakWindowSeconds)
            : null;

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        return (await PlanAsync(context, ct)).Diagnosis;
    }

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var (diagnosis, guest, target) = await PlanAsync(context, ct);
        if (diagnosis.Blocker is not null || guest is null || target is null)
            throw ApiException.InvalidState(diagnosis.Blocker ?? diagnosis.Cause);
        return await HealthFixShown.MigrateAsync(guests, context, diagnosis, guest.VmId, target, ct);
    }
}

/// <summary>
///     host-timezones: the nodes with the minority time zone move to the majority time zone through the "ntp" verb (<c>timedatectl set-timezone</c>),
///     with the NTP servers they already have (read by "host-facts"), otherwise those of the Settings. Arming and audit by the maintenance key.
/// </summary>
internal sealed class HostTimezonesFix(IInventoryService inventory, NodeSshService ssh, ISettingsService settings) : IHealthFix
{
    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.HostTimezones];
    public bool IsSafeAuto => false;
    public bool IsDeletion => false;

    internal static Dictionary<string, string> ZonesOf(HealthFindingDto finding) =>
        (finding.Items ?? []).Where(i => !string.IsNullOrEmpty(i.Label) && !string.IsNullOrEmpty(i.Note)).ToDictionary(i => i.Label!, i => i.Note!, StringComparer.Ordinal);

    public Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var zones = ZonesOf(context.Finding);
        var target = NodeFixRules.TargetTimezone(zones, context.Shown, out _);
        var wrong = target is null ? [] : NodeFixRules.NodesToAlign(zones, target);
        if (target is null || wrong.Count == 0)
            return Task.FromResult(new HealthFixDiagnosis(HealthFixService.CauseOf(context.Finding), Blocker: Messages.Sante_Fix_Zones_Nothing));
        // Tied time zones: the dialog lets the target be chosen, the choice comes back through Shown.
        var tied = NodeFixRules.TiedTimezones(zones);
        var cause = tied.Count > 1
            ? string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Zones_CauseTie, string.Join(", ", tied), target, ObjectList.Block(wrong))
            : string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Zones_Cause, target, ObjectList.Block(wrong));
        return Task.FromResult(new HealthFixDiagnosis(cause, Messages.Sante_Fix_Zones_Gesture, "bi-clock", ObjectList.Lines(wrong), Shown: tied.Count > 1 ? target : null,
            Zones: tied));
    }

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var zones = ZonesOf(context.Finding);
        var majority = NodeFixRules.TargetTimezone(zones, context.Shown, out var stale) ?? throw ApiException.InvalidState(Messages.Sante_Fix_Zones_Nothing);
        if (stale)
            throw ApiException.InvalidState(Messages.Sante_Fix_Zones_Changed);
        var wrong = NodeFixRules.NodesToAlign(zones, majority);
        if (wrong.Count == 0)
            throw ApiException.InvalidState(Messages.Sante_Fix_Zones_Nothing);
        var datacenter = await inventory.GetDatacenterAsync(context.TargetId, ct);
        var failures = new List<string>();
        foreach (var node in wrong)
        {
            var facts = await ssh.RunAsync(datacenter, node, NodeSshCommand.HostFacts, context.User, _ => Task.CompletedTask, ct,
                NodeSshRules.HostFactsArgument([], []) is { Length: > 0 } argument ? argument : null);
            var servers = facts.Success && NodeSshRules.ParseHostFacts(facts.Output) is { NtpServers.Count: > 0 } known
                ? known.NtpServers
                : [.. settings.GetText(NouvelHoteSettings.NtpServers).Split([',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
            if (NodeSshRules.NtpArgument(majority, servers) is not { } ntp)
            {
                failures.Add(node);
                continue;
            }

            var run = await ssh.RunAsync(datacenter, node, NodeSshCommand.Ntp, context.User, _ => Task.CompletedTask, ct, ntp,
                auditDetails: string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Zones_Audit, node, majority));
            if (!run.Success)
                failures.Add($"{node} ({run.Error})");
        }

        if (failures.Count > 0)
            throw ApiException.InvalidState(ObjectList.Lines(failures));
        return new OperationResult();
    }
}

/// <summary>
///     node-iowait: diagnosis first, the most loaded disk of the node ("disk-io" of the key, read only) and the VM that reads and writes the
///     most (rrddata of the API, last minutes); action: live migrate this VM to the advised node. No VM involved: the cause is
///     on the host, diagnosis only with the reason. VM on shared storage (no local disk): migrating does not relieve the disk, diagnosis only
///     that says so (the I/O cap awaits a decision on the right of the action).
/// </summary>
internal sealed class NodeIoWaitFix(IInventoryService inventory, IGuestOperationsService guests, IStorageIoReader storage, ISettingsService settings) : IHealthFix
{
    /// <summary>Points of the "hour" history (one minute each) averaged per VM: the last minutes, not the whole hour.</summary>
    internal const int RecentPoints = 10;

    public HealthFixRight Right { get; } = new(UserRoles.MigrateVm, Capabilities.VmMigrate);
    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.NodeIoWait];
    public bool IsSafeAuto => false;
    public bool IsDeletion => false;
    public bool IsHeavyRead => true;

    private async Task<(HealthFixDiagnosis Diagnosis, GuestSummary? Guest, string? Target)> PlanAsync(HealthFixContext context, CancellationToken ct)
    {
        var node = context.Subject ?? "";
        var datacenter = await inventory.GetDatacenterAsync(context.TargetId, ct);
        var cause = HealthFixService.CauseOf(context.Finding);
        var running = (await inventory.GetGuestsAsync(datacenter, ct)).Where(g => g.Node == node && g.IsRunning && !g.IsTemplate && string.IsNullOrEmpty(g.Lock)).ToList();
        var seconds = (int)Math.Clamp(settings.GetInteger(DirectSettings.RhythmSeconds), 2, NodeSshRules.StorageIoMaxSeconds);
        var diskTask = storage.ReadAsync(datacenter, node, seconds, ct);
        var rates = await Task.WhenAll(running.Select(async g =>
        {
            try
            {
                return (g, (IReadOnlyList<RrdPoint>?)await guests.GetRrdAsync(context.TargetId, g.VmId, "hour", ct));
            }
            catch (ApiException)
            {
                return (g, null);
            }
        }));
        var disk = NodeFixRules.BusiestDisk(await diskTask);
        var diskText = disk is { } d
            ? string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_IoWait_Disk, d.Name, NodeFixRules.MegaBytes(d.BytesPerSecond))
            : "";
        if (NodeFixRules.HeaviestIo(rates, RecentPoints) is not { } heaviest)
            return (new HealthFixDiagnosis(cause, Blocker: string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_IoWait_NoGuest, node, diskText)), null, null);
        var plan = await guests.GetMigrationPlanAsync(context.TargetId, heaviest.Guest.VmId, ct);
        // All disks on a shared storage, migrating the VM does not relieve the disk (the same storage follows it): it is said, without offering
        // the migration.
        if (plan.LocalDisks.Count == 0)
        {
            return (new HealthFixDiagnosis(cause, Blocker: string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_IoWait_Shared, heaviest.Guest.Name,
                NodeFixRules.MegaBytes(heaviest.BytesPerSecond), diskText)), heaviest.Guest, null);
        }

        if (NodeFixRules.HotTarget(plan) is not { } target)
        {
            return (new HealthFixDiagnosis(cause, Blocker: string.Format(CultureInfo.CurrentCulture,
                NodeFixRules.ColdOnly(plan) ? Messages.Sante_Fix_Migrate_ColdOnly : Messages.Sante_Fix_Migrate_NoTarget, heaviest.Guest.Name)), heaviest.Guest, null);
        }

        var (arrival, noArrival) = await HealthFixShown.ArrivalAsync(inventory, datacenter, plan, target, heaviest.Guest.Name, ct);
        if (noArrival is not null)
            return (new HealthFixDiagnosis(cause, Messages.Sante_Fix_Migrate_Gesture, "bi-arrow-left-right", Blocker: noArrival), heaviest.Guest, null);
        var line = string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_IoWait_Cause, node, diskText, heaviest.Guest.Name,
            NodeFixRules.MegaBytes(heaviest.BytesPerSecond), target.Node);
        return (new HealthFixDiagnosis(line, Messages.Sante_Fix_Migrate_Gesture, "bi-arrow-left-right", $"{heaviest.Guest.Name} → {target.Node}",
            Shown: HealthFixShown.Migration(heaviest.Guest.VmId, target.Node), Arrival: arrival), heaviest.Guest, target.Node);
    }

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        return (await PlanAsync(context, ct)).Diagnosis;
    }

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var (diagnosis, guest, target) = await PlanAsync(context, ct);
        if (diagnosis.Blocker is not null || guest is null || target is null)
            throw ApiException.InvalidState(diagnosis.Blocker ?? diagnosis.Cause);
        return await HealthFixShown.MigrateAsync(guests, context, diagnosis, guest.VmId, target, ct);
    }
}

/// <summary>
///     node-peak-disk: diagnosis first, what would be freed (journal, apt cache, free space) read by the "sys-usage" read verb
///     (neither armed nor audited); "Free the system disk" runs "sys-clean" (journal shrunk to the configured size, apt cache emptied,
///     unneeded packages removed, boot refreshed; arming, audit 2360, space gained in the detail). Never done on its own.
/// </summary>
internal sealed class SystemDiskCleanFix(IInventoryService inventory, NodeSshService ssh, ISettingsService settings) : IHealthFix
{
    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.NodePeakDisk];
    public bool IsSafeAuto => false;
    public bool IsDeletion => true;
    public bool IsHeavyRead => true;

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var node = context.Subject ?? "";
        var cause = HealthFixService.CauseOf(context.Finding);
        try
        {
            var datacenter = await inventory.GetDatacenterAsync(context.TargetId, ct);
            // Old script: the reading would fail and "Free" would stay greyed; the script update comes first.
            if (await HealthFixScript.OutdatedAsync(ssh, datacenter.Id, [node], NodeSshRules.SysUsageTopSince, ct) is { Count: > 0 } outdated)
                return HealthFixScript.UpdateDiagnosis(outdated);
            var run = await SystemDiskUsage.ReadAsync(ssh, datacenter, node, ct);
            if (!run.Success)
                return new HealthFixDiagnosis(cause, Messages.Sante_Fix_SysClean_Gesture, "bi-trash", node, string.Format(CultureInfo.CurrentCulture,
                    Messages.Sante_Fix_Ssh_Failed, node, run.Error));
            cause = string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_SysClean_Measured, node, SystemDiskUsage.Size(run.Output, "journal"),
                SystemDiskUsage.Size(run.Output, "apt"));
            if (SystemDiskUsage.Top(run.Output) is { } top)
                cause += " " + top;
        }
        catch (ApiException ex)
        {
            return new HealthFixDiagnosis(cause, Messages.Sante_Fix_SysClean_Gesture, "bi-trash", node, ex.Message);
        }

        return new HealthFixDiagnosis(cause, Messages.Sante_Fix_SysClean_Gesture, "bi-trash", node);
    }

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var node = context.Subject ?? throw ApiException.InvalidState(Messages.Sante_Fix_SysClean_Gesture);
        var current = await inventory.GetDatacenterAsync(context.TargetId, ct);
        if (await HealthFixScript.OutdatedAsync(ssh, current.Id, [node], NodeSshRules.SysUsageTopSince, ct) is { Count: > 0 } outdated)
        {
            await HealthFixScript.UpdateAsync(ssh, current.Id, outdated, context.User, ct);
            return new OperationResult();
        }

        var argument = SystemDiskUsage.Argument(settings);
        var datacenter = await inventory.GetDatacenterAsync(context.TargetId, ct);
        await SystemDiskUsage.CleanAsync(ssh, datacenter, node, argument, context.User, ct);
        return new OperationResult();
    }
}

/// <summary>
///     entry-point and dc-unreachable: silent datacenter (no URL answers): ping, API port and IPMI of each entry node are
///     tested, the diagnosis says which one is off, without pveproxy or frozen, and "Power on" goes through the IPMI (arming and audit of the
///     service). Otherwise, the fallback URL that does not answer is paused (it stays in the list, the alert comes back if
///     the node stays silent after the configured duration); a dead main URL gives its place to the first fallback URL that answers (the old one
///     becomes a fallback). wilco database only, without arming; audited (datacenter "Update", or the "Ignore" decision).
/// </summary>
internal sealed class EntryPointFix(IDatacenterRepository datacenters, IPbsServerRepository pbsServers, IProxmoxClientFactory clients, IInventoryService inventory,
    ISettingsService settings, IAuditService audit, TimeProvider time, IHealthService? health = null, INodeHardwareService? hardware = null,
    INodeReachability? reach = null, ModulePlaces? places = null) : IHealthFix
{
    /// <summary>Right to modify a datacenter: the connection URLs only change with it.</summary>
    public HealthFixRight Right { get; } = new(UserRoles.ManageDatacenters, Capabilities.Datacenters);

    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.EntryPoint, HealthCheckIds.DatacenterUnreachable];
    public bool IsSafeAuto => false;
    public bool IsDeletion => false;

    /// <summary><paramref name="PauseUrl" />: fallback URL to pause (no write on the datacenter); null: the address changes.</summary>
    private sealed record Plan(DatacenterRecord Datacenter, string Api, IReadOnlyList<string> Fallbacks, string Gesture, string Cause, string? PauseUrl = null,
        IReadOnlyList<string>? PowerOn = null);

    private async Task<(Plan? Plan, string? Blocker, DatacenterRecord? Datacenter)> PlanAsync(HealthFixContext context, CancellationToken ct)
    {
        // Datacenter or PBS server: the item comes from both kinds.
        var datacenter = await datacenters.GetAsync(context.TargetId, ct) ?? await pbsServers.GetAsync(context.TargetId, ct);
        if (datacenter is null)
            return (null, Messages.Sante_Fix_Entry_Gone, null);
        // Its module would go on with the old address, and says nothing of the other ones: refused before asking which ones answer.
        if (datacenter.Kind == EndpointKind.Pbs && places is not null && await places.IsGivenAsync(ModuleServers.Pbs, datacenter.Id, ct))
            return (null, Messages.Sante_Fix_Entry_ByModule, datacenter);
        var probes = await clients.CreateReader(datacenter).ProbeEntryPointsAsync(TimeSpan.FromSeconds(settings.GetInteger(HealthSettings.EntryPointProbeSeconds)), ct);
        if (context.Check == HealthCheckIds.DatacenterUnreachable && datacenter.Kind != EndpointKind.Pbs && probes.All(p => p.Error is not null)
            && hardware is not null && reach is not null)
            return await MuteAsync(datacenter, context, ct);
        var url = context.Check == HealthCheckIds.EntryPoint ? context.Subject : datacenter.ApiUrl;
        if (url is null || probes.FirstOrDefault(p => p.Url == url) is not { Error: not null })
            return (null, context.Check == HealthCheckIds.EntryPoint ? Messages.Sante_Fix_Entry_Gone : Messages.Sante_Fix_Entry_NoneAnswers, datacenter);
        if (url != datacenter.ApiUrl)
        {
            return (new Plan(datacenter, datacenter.ApiUrl, datacenter.FallbackUrls, Messages.Sante_Fix_Entry_Pause_Gesture,
                string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Entry_Pause_Cause, url, PauseHours), url), null, datacenter);
        }

        return NodeFixRules.Promote(datacenter.ApiUrl, datacenter.FallbackUrls, probes) is { } promoted
            ? (new Plan(datacenter, promoted.Api, promoted.Fallbacks, Messages.Sante_Fix_Entry_Switch_Gesture,
                string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Entry_Switch_Cause, url, promoted.Api)), null, datacenter)
            : (null, Messages.Sante_Fix_Entry_NoneAnswers, datacenter);
    }

    /// <summary>
    ///     Silent datacenter: each host of the URLs is tested (ping, API port), then the management card of the node it designates is read.
    ///     When no card designates a host by its name, all the cards of the datacenter are read. "Power on": the nodes that are off, one by one.
    /// </summary>
    private async Task<(Plan? Plan, string? Blocker, DatacenterRecord? Datacenter)> MuteAsync(DatacenterRecord datacenter, HealthFixContext context, CancellationToken ct)
    {
        // Light reading of the row: the tests (ping, IPMI) are done in the dialog only.
        if (context.Light)
            return (new Plan(datacenter, datacenter.ApiUrl, datacenter.FallbackUrls, Messages.Sante_Fix_Mute_Gesture, HealthFixService.CauseOf(context.Finding), PowerOn: []), null, datacenter);
        var timeout = TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(HealthSettings.EntryPointProbeSeconds)));
        var cards = await hardware!.NodesWithCardAsync(datacenter.Id, ct);
        var entries = new[] { datacenter.ApiUrl }.Concat(datacenter.FallbackUrls).Select(u => Uri.TryCreate(u, UriKind.Absolute, out var uri) ? uri : null)
            .OfType<Uri>().DistinctBy(u => u.Host, StringComparer.OrdinalIgnoreCase).ToList();
        var tested = await Task.WhenAll(entries.Select(async uri =>
        {
            var ping = await reach!.PingAsync(uri.Host, timeout, ct);
            var port = await reach.ConnectAsync(uri.Host, uri.Port, timeout, ct);
            var node = NodeFixRules.CardNodeFor(uri.Host, cards);
            var power = HostPowerState.Unknown;
            if (node is not null)
            {
                try
                {
                    var card = await hardware.GetAsync(datacenter.Id, node, ct);
                    power = card is { Card: not null, Read: true } ? card.Power : HostPowerState.Unknown;
                }
                catch (ApiException)
                {
                    // Unreadable card: the verdict rests on the network alone.
                }
            }

            return (Uri: uri, Node: node, Ping: ping.Unavailable ? (bool?)null : ping.Reached, Port: port.Reached, Power: power);
        }));
        var lines = new List<string>();
        var off = new List<string>();
        foreach (var t in tested)
        {
            var label = t.Node is null || t.Node.Equals(t.Uri.Host, StringComparison.OrdinalIgnoreCase) ? t.Uri.Host : $"{t.Node} ({t.Uri.Host})";
            var verdict = NodeFixRules.MuteVerdictOf(t.Ping, t.Port, t.Power);
            var format = verdict switch
            {
                MuteVerdict.PoweredOff => Messages.Sante_Fix_Mute_PoweredOff,
                MuteVerdict.ProxyDown => Messages.Sante_Fix_Mute_ProxyDown,
                MuteVerdict.PortOpen => Messages.Sante_Fix_Mute_PortOpen,
                MuteVerdict.Frozen => Messages.Sante_Fix_Mute_Frozen,
                _ => Messages.Sante_Fix_Mute_Silent
            };
            lines.Add(string.Format(CultureInfo.CurrentCulture, format, label, t.Uri.Port));
            if (verdict == MuteVerdict.PoweredOff && t.Node is not null)
                off.Add(t.Node);
        }

        var report = string.Join(" ", lines);
        if (off.Count == 0)
            return (null, $"{report} {Messages.Sante_Fix_Mute_Nothing}", datacenter);
        return (new Plan(datacenter, datacenter.ApiUrl, datacenter.FallbackUrls, Messages.Sante_Fix_Mute_Gesture, report, PowerOn: [.. off.Order(StringComparer.Ordinal)]),
            null, datacenter);
    }

    /// <summary>Duration of the pause of a fallback URL, in hours (setting).</summary>
    private int PauseHours => (int)settings.GetInteger(HealthSettings.EntryPointPauseHours);

    /// <summary>Address to pause or address that takes over, as the dialog shows it and sends it back.</summary>
    private static string AddressShown(Plan plan) => plan.PauseUrl is { } url ? $"pause:{url}" : $"switch:{plan.Api}";

    /// <summary>Nodes to power on, as the dialog shows them and sends them back.</summary>
    private static string PowerOnShown(Plan plan) => string.Join(',', plan.PowerOn ?? []);

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var (plan, blocker, _) = await PlanAsync(context, ct);
        return plan is null
            ? new HealthFixDiagnosis(HealthFixService.CauseOf(context.Finding), Blocker: blocker)
            : plan.PowerOn is not null
                ? new HealthFixDiagnosis(plan.Cause, plan.Gesture, "bi-power", ObjectList.Lines(plan.PowerOn), Shown: PowerOnShown(plan))
                : new HealthFixDiagnosis(plan.Cause, plan.Gesture, plan.PauseUrl is null ? "bi-link-45deg" : "bi-pause-circle", plan.Datacenter.Name,
                    Shown: AddressShown(plan));
    }

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var (plan, blocker, _) = await PlanAsync(context, ct);
        if (plan is null)
            throw ApiException.InvalidState(blocker ?? Messages.Sante_Fix_Entry_Gone);
        if (plan.PowerOn is not null)
        {
            // The plan read again must be the one the dialog showed (a fallback URL may answer again between the opening and the click).
            HealthFixShown.Ensure(context, new HealthFixDiagnosis(plan.Cause, Shown: PowerOnShown(plan)));
            // One by one: each power-on is armed and audited by the IPMI service; a refusal stops what follows.
            foreach (var node in plan.PowerOn)
                await hardware!.PowerOnAsync(context.TargetId, node, context.User, ct);
            return new OperationResult();
        }

        HealthFixShown.Ensure(context, new HealthFixDiagnosis(plan.Cause, Shown: AddressShown(plan)));
        if (plan.PauseUrl is not null)
        {
            // Pause: the URL stays in the list, nothing is written on the datacenter; the "Ignore" decision (audit, reason "planned") carries the deadline.
            if (health is null || context.Finding.Key is not { Length: > 0 } key)
                throw ApiException.InvalidState(Messages.Sante_Fix_Entry_Gone);
            await health.PauseAsync(context.User, key, TimeSpan.FromHours(PauseHours), ct);
            return new OperationResult();
        }

        var updated = plan.Datacenter with { ApiUrl = plan.Api, FallbackUrls = plan.Fallbacks, UpdatedAt = time.GetUtcNow() };
        var pbs = updated.Kind == EndpointKind.Pbs;
        await (pbs ? (IEndpointRepository)pbsServers : datacenters).UpdateAsync(updated, ct);
        clients.Evict(updated.Id);
        inventory.Invalidate(updated.Id);
        await audit.LogAsync(context.User, AuditActions.Update, pbs ? AuditEntityTypes.PbsServer : AuditEntityTypes.Datacenter, updated.Id,
            new AuditContext { EntityName = updated.Name, Detail = AuditDetail.Of(nameof(Messages.Sante_Fix_Entry_Audit), plan.Cause) });
        return new OperationResult();
    }
}

/// <summary>What the dialog showed, sent back with the action: a plan read again that differs is refused, never done instead.</summary>
internal static class HealthFixShown
{
    public static string Migration(int vmId, string node) => $"{vmId.ToString(CultureInfo.InvariantCulture)}>{node}";

    /// <summary>Numbers of the VMs targeted, in the order of the list shown.</summary>
    public static string Guests(IEnumerable<int> vmIds) => string.Join(',', vmIds.Select(id => id.ToString(CultureInfo.InvariantCulture)));

    /// <summary>The plan read again just before the action must be the one shown (409 otherwise); done on its own, nothing was shown to anyone.</summary>
    public static void Ensure(HealthFixContext context, HealthFixDiagnosis diagnosis)
    {
        if (!context.Auto && !string.Equals(context.Shown, diagnosis.Shown, StringComparison.Ordinal))
            throw ApiException.Conflict(Messages.Sante_Fix_Changed);
    }

    /// <summary>
    ///     Local disks on a storage missing on the target (same rule as migration, <see cref="MigrationStorageRules.Missing" />): the possible
    ///     destination storages to choose in the dialog; none possible: the reason that greys the action. Nothing to choose: (null, null).
    /// </summary>
    public static async Task<(HealthFixArrivalDto? Arrival, string? Blocker)> ArrivalAsync(IInventoryService inventory, DatacenterRecord datacenter, MigrationPlanDto plan,
        MigrationCandidate target, string guestName, CancellationToken ct)
    {
        if (plan.LocalStorages.Count == 0)
            return (null, null);
        var missing = MigrationStorageRules.Missing(target.Node, plan.LocalStorages, await inventory.GetStoragesAsync(datacenter, ct));
        if (missing.Count == 0)
            return (null, null);
        return target.StorageChoices.Count == 0
            ? (null, string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Migrate_NoArrival, target.Node, guestName))
            : (new HealthFixArrivalDto(target.Node, missing, target.StorageChoices), null);
    }

    /// <summary>
    ///     Live migration from Health: what the dialog showed, without the chosen storage, must be today's plan (otherwise 409); the
    ///     destination storage goes into <see cref="MigrateRequest.TargetStorage" />, checked again by the migration (missing or unknown: audited
    ///     refusal).
    /// </summary>
    public static Task<OperationResult> MigrateAsync(IGuestOperationsService guests, HealthFixContext context, HealthFixDiagnosis diagnosis, int vmId, string target,
        CancellationToken ct)
    {
        var (shown, storage) = HealthFixArrival.Split(context.Shown);
        // VM or node recomputed since the dialog was opened: nothing other than the "web1 → pve2" shown is migrated.
        Ensure(context with { Shown = shown }, diagnosis);
        return guests.MigrateAsync(context.TargetId, vmId, new MigrateRequest { TargetNode = target, Online = true, TargetStorage = diagnosis.Arrival is null ? null : storage },
            context.User, ct);
    }
}
