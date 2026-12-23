using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     System disk of a node, common to "Free the system disk" (node-peak-disk) and "Free the monitor disk" (MON_DISK_LOW):
///     "sys-usage" reading (neither armed nor audited) and "sys-clean" cleanup (journal shrunk to the setting, apt cache emptied, unneeded
///     packages removed, boot refreshed; arming, audit 2360).
/// </summary>
internal static class SystemDiskUsage
{
    /// <summary>Reading of what would be freed (KB per folder); failure returned as is.</summary>
    public static Task<NodeSshRun> ReadAsync(NodeSshService ssh, DatacenterRecord datacenter, string node, CancellationToken ct) =>
        ssh.RunAsync(datacenter, node, NodeSshCommand.SysUsage, AppUser.System, static _ => Task.CompletedTask, ct);

    /// <summary>Readable size of a key of the output (KB), 0 if missing.</summary>
    public static string Size(string output, string key) => InventoryFigures.Size((NodeSshRules.OutputNumber(output, key) ?? 0) * 1024);

    /// <summary>"Largest folders: …" when the script reads /var/lib/vz, otherwise null.</summary>
    public static string? Top(string output) =>
        NodeSshRules.OutputNumber(output, "vz") is null
            ? null
            : string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_SysClean_Top, Size(output, "vz"), Size(output, "iso"), Size(output, "dump"));

    /// <summary>Argument of "sys-clean" (journal size kept, Health setting).</summary>
    public static string Argument(ISettingsService settings) =>
        NodeSshRules.SysCleanArgument((int)settings.GetInteger(HealthSettings.SysCleanJournalMb)) ?? throw ApiException.InvalidState(Messages.Sante_Fix_SysClean_Gesture);

    /// <summary>"sys-clean" on a node (arming, audit); space gained in KB; failure: <see cref="ApiException" /> with the node.</summary>
    public static async Task<long> CleanAsync(NodeSshService ssh, DatacenterRecord datacenter, string node, string argument, AppUser user, CancellationToken ct)
    {
        var run = await HealthFixScript.RunAsync(ssh, datacenter, node, NodeSshCommand.SysClean, user, ct, argument,
            string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_SysClean_Audit, node, argument));
        return Math.Max(0, NodeSshRules.OutputNumber(run.Output, "freed") ?? 0);
    }
}

/// <summary>
///     ceph.mon_disk_low: monitors cited by the alert, each on the node of its name (pveceph), present in the Ceph monitor list
///     and in that of the nodes; diagnosis by "sys-usage" node by node; "Free the monitor disk" runs "sys-clean"
///     on each reachable node, one by one, stop at the first failure. Never a node that the alert does not name; nothing else is erased
///     (ISOs, backups, /var/lib/vz stay). Ceph read again afterwards (up to the setting, in 10 s steps): monitor still low at the end of the
///     delay, warning; Ceph unreadable, said as is.
/// </summary>
internal sealed class CephMonDiskLowFix(ICephService ceph, IInventoryService inventory, NodeSshService ssh, ISettingsService settings) : IHealthFix
{
    private const string Code = "MON_DISK_LOW";

    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.CephCheck(Code)];
    public bool IsSafeAuto => false;
    public bool IsDeletion => true;
    public bool IsHeavyRead => true;

    /// <summary>Monitor cited by the alert and its node; <paramref name="Node" /> null: node not found (action greyed for it only).</summary>
    internal sealed record Target(string Monitor, int? FreePercent, string? Node);

    private sealed record Plan(HealthFixDiagnosis Diagnosis, DatacenterRecord? Datacenter, IReadOnlyList<Target> Ready, IReadOnlyList<string> Outdated);

    /// <summary>
    ///     Monitors of the alert linked to their node: name present in the Ceph monitor list and among the nodes of the datacenter;
    ///     otherwise unknown node. Only those nodes can be touched.
    /// </summary>
    internal static IReadOnlyList<Target> Targets(CephCheckDto check, IEnumerable<string> monitors, IEnumerable<string> nodes)
    {
        var mons = monitors.ToHashSet(StringComparer.Ordinal);
        var known = nodes.ToHashSet(StringComparer.Ordinal);
        return [.. CephNewAlertRules.MonDiskLowMonitors(check).Select(m => new Target(m.Monitor, m.FreePercent, mons.Contains(m.Monitor) && known.Contains(m.Monitor) ? m.Monitor : null))];
    }

    /// <summary>
    ///     Cleans each target, one by one, in order: "sys-clean", then the monitor database compacted if the node script knows
    ///     how; the first failing step stops everything (the following nodes are not touched). Space gained in KB.
    /// </summary>
    internal static async Task<IReadOnlyList<(Target Target, long FreedKb)>> CleanEachAsync(IReadOnlyList<Target> targets, IReadOnlyDictionary<string, int?> versions,
        Func<string, Task<long>> clean, Func<string, string, Task<long>> compact)
    {
        var done = new List<(Target, long)>();
        foreach (var target in targets)
        {
            var node = target.Node ?? throw ApiException.InvalidState(Messages.Sante_Fix_MonDisk_Gesture);
            var freed = await clean(node);
            if (versions.GetValueOrDefault(node) >= NodeSshRules.BootCephSince && NodeSshRules.CephDaemonArgument(target.Monitor) is { } monitor)
                freed += await compact(node, monitor);
            done.Add((target, freed));
        }

        return done;
    }

    /// <summary>Nodes shown in the dialog (arming target), sent back at launch.</summary>
    internal static string Shown(IReadOnlyList<Target> ready) => string.Join(',', ready.Select(t => t.Node));

    /// <summary>Action that erases: only the nodes shown when the dialog was opened; a list changed since is refused (409).</summary>
    internal static void EnsureShown(string? shown, IReadOnlyList<Target> ready)
    {
        if (!string.Equals(shown, Shown(ready), StringComparison.Ordinal))
            throw ApiException.Conflict(Messages.Sante_Fix_Changed);
    }

    /// <summary>Step between two readings of Ceph after the cleanup.</summary>
    internal static readonly TimeSpan RereadInterval = TimeSpan.FromSeconds(10);

    /// <summary>Handled monitors still low at the reread, or the reason if Ceph stayed unreadable.</summary>
    internal sealed record Reread(IReadOnlyList<string> StillLow, string? Unreadable);

    /// <summary>
    ///     Reads MON_DISK_LOW again for up to <paramref name="wait" /> (a step of <paramref name="interval" /> between two readings) and stops as
    ///     soon as the named monitors are no longer low: a monitor takes a while to refresh its free space, a reading too early would give a
    ///     false "still low". Ceph unreadable at the last reading: the reason, never a threshold warning.
    /// </summary>
    internal static async Task<Reread> RereadAsync(Func<Task<CephOverviewDto>> read, IReadOnlyCollection<string> monitors, TimeSpan wait, TimeSpan interval,
        Func<TimeSpan, Task> delay)
    {
        var waited = TimeSpan.Zero;
        while (true)
        {
            Reread result;
            try
            {
                var overview = await read();
                var low = overview.Error is null && overview.Checks.FirstOrDefault(c => c.Code == Code && !c.Muted) is { } check
                    ? CephNewAlertRules.MonDiskLowMonitors(check).Select(m => m.Monitor).Where(monitors.Contains).Distinct(StringComparer.Ordinal).ToList()
                    : [];
                result = new Reread(low, overview.Error);
            }
            catch (ApiException ex)
            {
                result = new Reread([], ex.Message);
            }

            if ((result.Unreadable is null && result.StillLow.Count == 0) || waited >= wait)
                return result;
            var step = TimeSpan.FromTicks(Math.Min(interval.Ticks, (wait - waited).Ticks));
            await delay(step);
            waited += step;
        }
    }

    private static string F(string format, params object?[] args) => string.Format(CultureInfo.CurrentCulture, format, args);

    private static string Free(int? percent) => percent?.ToString(CultureInfo.CurrentCulture) ?? "?";

    private async Task<Plan> PlanAsync(HealthFixContext context, CancellationToken ct)
    {
        DatacenterRecord datacenter;
        CephOverviewDto overview;
        IReadOnlyList<NodeSummary> nodes;
        try
        {
            datacenter = await inventory.GetDatacenterAsync(context.TargetId, ct);
            overview = await ceph.GetOverviewAsync(datacenter.Id, true, ct);
            nodes = await inventory.GetNodesAsync(datacenter, ct);
        }
        catch (ApiException ex)
        {
            return new Plan(new HealthFixDiagnosis(HealthFixService.CauseOf(context.Finding), Messages.Sante_Fix_MonDisk_Gesture, "bi-trash", null, ex.Message), null, [], []);
        }

        // Ceph unreadable: the reason, never "nothing left to fix".
        if (overview.Error is { } unread)
            return new Plan(new HealthFixDiagnosis(HealthFixService.CauseOf(context.Finding), Messages.Sante_Fix_MonDisk_Gesture, "bi-trash", null, unread),
                datacenter, [], []);
        if (overview.Checks.FirstOrDefault(c => c.Code == Code && !c.Muted) is not { } check)
            return new Plan(new HealthFixDiagnosis(Messages.CephFix_Cause_Fixed), datacenter, [], []);
        var targets = Targets(check, overview.Monitors.Select(m => m.Name), nodes.Select(n => n.Name));
        if (targets.Count == 0)
            return new Plan(new HealthFixDiagnosis(CephNewAlertRules.Explain(check), Messages.Sante_Fix_MonDisk_Gesture, "bi-trash", null,
                Messages.Sante_Fix_MonDisk_None), datacenter, [], []);
        var known = targets.Where(t => t.Node is not null).Select(t => t.Node!).ToList();
        // Old script: "Update the script" first, never a greyed action with no way out.
        if (await HealthFixScript.OutdatedAsync(ssh, datacenter.Id, known, NodeSshRules.SysUsageTopSince, ct) is { Count: > 0 } outdated)
            return new Plan(HealthFixScript.UpdateDiagnosis(outdated), datacenter, [], outdated);

        var lines = new List<string>();
        var ready = new List<Target>();
        string? lastRefusal = null;
        foreach (var target in targets)
        {
            if (target.Node is not { } node)
            {
                lines.Add(lastRefusal = F(Messages.Sante_Fix_MonDisk_Unknown, target.Monitor));
                continue;
            }

            NodeSshRun run;
            try
            {
                run = await SystemDiskUsage.ReadAsync(ssh, datacenter, node, ct);
            }
            catch (ApiException ex)
            {
                run = new NodeSshRun(false, ex.Message, null);
            }

            // Silent node or missing key: greyed for it only, the others remain.
            if (!run.Success)
            {
                lines.Add(lastRefusal = F(Messages.Sante_Fix_Ssh_Failed, node, run.Error));
                continue;
            }

            ready.Add(target);
            lines.Add(F(Messages.Sante_Fix_MonDisk_Measured, target.Monitor, Free(target.FreePercent), SystemDiskUsage.Size(run.Output, "journal"),
                SystemDiskUsage.Size(run.Output, "apt")));
            if (SystemDiskUsage.Top(run.Output) is { } top)
                lines.Add(top);
        }

        var diagnosis = new HealthFixDiagnosis(ObjectList.Lines(lines), Messages.Sante_Fix_MonDisk_Gesture, "bi-trash",
            ready.Count == 0 ? null : ObjectList.Lines(ready.Select(t => t.Node!)), ready.Count == 0 ? lastRefusal : null, Shown: ready.Count == 0 ? null : Shown(ready));
        return new Plan(diagnosis, datacenter, ready, []);
    }

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        return (await PlanAsync(context, ct)).Diagnosis;
    }

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var plan = await PlanAsync(context, ct);
        if (plan is { Datacenter: { } current, Outdated.Count: > 0 })
        {
            await HealthFixScript.UpdateAsync(ssh, current.Id, plan.Outdated, context.User, ct);
            return new OperationResult();
        }

        if (plan is not { Datacenter: { } datacenter, Ready.Count: > 0 })
            throw ApiException.InvalidState(plan.Diagnosis.Blocker ?? plan.Diagnosis.Cause);
        EnsureShown(context.Shown, plan.Ready);
        var argument = SystemDiskUsage.Argument(settings);
        var compacted = new List<string>();
        var done = await CleanEachAsync(plan.Ready, await ssh.JoinedAsync(datacenter.Id, ct),
            node => SystemDiskUsage.CleanAsync(ssh, datacenter, node, argument, context.User, ct),
            async (node, monitor) =>
            {
                var run = await HealthFixScript.RunAsync(ssh, datacenter, node, NodeSshCommand.CephMonCompact, context.User, ct, monitor,
                    F(Messages.Sante_Fix_MonDisk_CompactAudit, monitor));
                var before = NodeSshRules.OutputNumber(run.Output, "mon-store-before");
                var after = NodeSshRules.OutputNumber(run.Output, "mon-store-after");
                compacted.Add(F(Messages.Sante_Fix_MonDisk_Compacted, monitor, before is { } b ? InventoryFigures.Size(b * 1024) : "?",
                    after is { } a ? InventoryFigures.Size(a * 1024) : "?"));
                return before is { } x && after is { } y ? Math.Max(0, x - y) : 0;
            });
        var lines = done.Select(d => F(Messages.Sante_Fix_MonDisk_Done, d.Target.Monitor, InventoryFigures.Size(d.FreedKb * 1024))).Concat(compacted).ToList();
        // Ceph read again up to the setting (the monitor refreshes its space with a delay): warn only if, the delay passed, it is still low.
        var reread = await RereadAsync(async () => await ceph.GetOverviewAsync(datacenter.Id, true, ct),
            done.Select(d => d.Target.Monitor).ToList(), TimeSpan.FromSeconds(settings.GetInteger(HealthSettings.MonDiskRereadSeconds)), RereadInterval,
            delay => Task.Delay(delay, ct));
        if (reread.Unreadable is { } unread)
        {
            lines.Add(F(Messages.Sante_Fix_MonDisk_Unread, unread));
            return new OperationResult { Warning = ObjectList.Lines(lines) };
        }

        if (reread.StillLow.Count > 0)
        {
            lines.Add(Messages.Sante_Fix_MonDisk_StillLow);
            return new OperationResult { Warning = ObjectList.Lines(lines) };
        }

        return new OperationResult { Done = ObjectList.Lines(lines) };
    }
}
