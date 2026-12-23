using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     "Clean up the alerts" of the Ceph page (no. 32·91): the recent daemon crashes, cause of "N daemons have recently
///     crashed", are read through the SSH key ("ceph-crash-list", read only), shown, then archived ("ceph-crash-archive", armed and audited by
///     <see cref="NodeSshService" />). Rules: <see cref="CephCrashRules" />. Past BlueStore slowdowns
///     (BLUESTORE_SLOW_OP_ALERT, <see cref="CephPastAlertRules" />) are muted non-sticky ("ceph-mute", duration read by
///     "ceph-config-get"), same arming, same audit, same no. 32·91, only if no slowdown is in progress. "Clear past
///     events" (no. 32·92): all the transient alerts of <see cref="CephEventRules" /> (slow disk, slow network, reads to
///     redo) go in a single "ceph-events-clear" command, for the duration of the ceph.evenements.duree-masquage parameter. An alert
///     still active (OSD down, degraded PGs, slowdowns in progress…) is never touched: it stays in the response, with its reason.
/// </summary>
internal sealed partial class CephSetupService
{
    /// <summary>Reading of crashes at most (seconds): beyond it, the node is reported unreadable.</summary>
    private static readonly TimeSpan _CrashLimit = TimeSpan.FromSeconds(30);

    public async Task<CephAlertsDto> AlertsAsync(string datacenterId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var overview = await ceph.GetOverviewAsync(datacenter.Id, true, ct);
        var slow = CephPastAlertRules.PastSlow(overview.Checks);
        var dto = new CephAlertsDto { Datacenter = datacenter.ToRef(), Health = overview.Health ?? "", Remaining = CephPastAlertRules.Remaining(overview.Checks) };
        if (!overview.Available)
            return dto with { Blocked = overview.Error ?? Messages.CephOsd_Health_Unreadable };
        if (Running(datacenter.Id) is { } running)
            return dto with { Blocked = F(Messages.Ceph_Busy, running.Title) };
        var since = slow.Count > 0 ? NodeSshRules.CephEventsSince : NodeSshRules.CephCrashSince;
        var node = await CleanNodeAsync(datacenter, overview, since, ct);
        if (node is null)
            return dto with { Blocked = F(Messages.CephAlerts_NoSshNode, since) };
        var (crashes, error) = await ReadCrashesAsync(datacenter, node, ct);
        if (crashes is null)
            return dto with { Node = node, Blocked = F(Messages.CephAlerts_Unreadable, node, error) };
        var seconds = slow.Count > 0 ? MuteHours() * 3_600 : 0;
        var clean = crashes.Count > 0 || slow.Count > 0;
        return dto with { Node = node, Crashes = crashes, SlowOps = slow, MuteSeconds = seconds, CanClean = clean, Blocked = clean ? null : Messages.CephAlerts_NothingToClean };
    }

    public async Task<CephAlertsCleanDto> CleanAlertsAsync(string datacenterId, CephAlertsCleanRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        EnsureIdle(datacenter.Id);
        var overview = await ceph.GetOverviewAsync(datacenter.Id, true, ct);
        if (!overview.Available)
            throw ApiException.InvalidState(overview.Error ?? Messages.CephOsd_Health_Unreadable);
        // Past slowdowns are evaluated again now: only the slowdown the window showed, still past (no active slowdown
        // alert), is muted; a code outside the allow list is ignored.
        var slowNow = CephPastAlertRules.PastSlow(overview.Checks);
        var codes = (request.Codes ?? []).Where(CephEventRules.IsClearable).Distinct(StringComparer.Ordinal)
            .Where(code => slowNow.Any(c => c.Code == code)).ToList();
        var wantsCrashes = (request.Ids ?? []).Count > 0;
        if (!wantsCrashes && codes.Count == 0)
            throw ApiException.InvalidState(Messages.CephAlerts_Changed);
        var since = codes.Count > 0 ? NodeSshRules.CephEventsSince : NodeSshRules.CephCrashSince;
        var node = await CleanNodeAsync(datacenter, overview, since, ct) ?? throw ApiException.InvalidState(F(Messages.CephAlerts_NoSshNode, since));
        // The list is read again now: only the crashes the window showed, and that are still there, are archived.
        IReadOnlyList<CephCrashDto> chosen = [];
        if (wantsCrashes)
        {
            var (listed, error) = await ReadCrashesAsync(datacenter, node, ct);
            if (listed is null)
                throw ApiException.InvalidState(F(Messages.CephAlerts_Unreadable, node, error));
            if (listed.Count == 0 && codes.Count == 0)
                throw ApiException.InvalidState(Messages.CephAlerts_NothingToClean);
            chosen = CephCrashRules.ToArchive(request.Ids ?? [], listed);
            if (chosen.Count == 0 && codes.Count == 0)
                throw ApiException.InvalidState(Messages.CephAlerts_Changed);
        }

        var archived = new List<CephCrashDto>();
        foreach (var batch in chosen.Chunk(NodeSshRules.CrashArchiveMax))
        {
            var argument = NodeSshRules.CrashArchiveArgument([.. batch.Select(c => c.Id)])
                           ?? throw ApiException.Validation(Messages.CephAlerts_Changed);
            var details = F(Messages.CephAlerts_Audit, batch.Length, ObjectList.Block(batch.Select(c => $"{c.Daemon} ({c.Node})")));
            var run = await ssh.RunAsync(datacenter, node, NodeSshCommand.CephCrashArchive, user, _ => Task.CompletedTask, ct, argument, auditDetails: details);
            if (!run.Success)
                throw ApiException.InvalidState(run.Error ?? run.Tail ?? Messages.CephAlerts_Changed);
            archived.AddRange(batch);
        }

        // Transient alerts: non-sticky mute for the duration of the parameter, a single command (allow list validated again by the script).
        var seconds = 0;
        if (codes.Count > 0)
        {
            var hours = MuteHours();
            seconds = hours * 3_600;
            var argument = CephEventRules.Argument(codes, hours) ?? throw ApiException.Validation(Messages.CephAlerts_Changed);
            var osds = ObjectList.Block(slowNow.Where(c => codes.Contains(c.Code)).SelectMany(CephPastAlertRules.Osds).Distinct(StringComparer.Ordinal));
            var details = F(Messages.CephAlerts_AuditMute, string.Join(", ", codes), CephPastAlertRules.Duration(seconds), osds);
            var run = await ssh.RunAsync(datacenter, node, NodeSshCommand.CephEventsClear, user, _ => Task.CompletedTask, ct, argument, auditDetails: details);
            if (!run.Success)
                throw ApiException.InvalidState(run.Error ?? run.Tail ?? Messages.CephAlerts_Changed);
        }

        // What remains is read again from Ceph: alerts still active are returned with their reason, nothing is hidden.
        var after = await ceph.GetOverviewAsync(datacenter.Id, true, ct);
        return new CephAlertsCleanDto
        {
            Archived = archived, Muted = codes, MuteSeconds = seconds, Remaining = CephPastAlertRules.Remaining(after.Checks), Health = after.Health ?? ""
        };
    }

    /// <summary>
    ///     Node through which to read, archive and mute: a monitor in quorum (where Ceph answers), online, whose script has at least the
    ///     required version (key created, node reached); null if there is none.
    /// </summary>
    private async Task<string?> CleanNodeAsync(DatacenterRecord datacenter, CephOverviewDto overview, int minVersion, CancellationToken ct)
    {
        if (!await ssh.IsReadyAsync(ct))
            return null;
        var joined = await ssh.JoinedAsync(datacenter.Id, ct);
        var online = (await inventory.GetNodesAsync(datacenter, ct)).Where(n => n.Online).Select(n => n.Name).ToHashSet(StringComparer.Ordinal);
        var monitors = overview.Monitors.Where(m => m.InQuorum).Select(m => m.Name).ToList();
        return monitors.Concat(online.Order(StringComparer.Ordinal))
            .FirstOrDefault(n => online.Contains(n) && joined.TryGetValue(n, out var version) && version >= minVersion);
    }

    /// <summary>Duration of the mute of transient alerts, in hours (ceph.evenements.duree-masquage parameter, bounded).</summary>
    private int MuteHours() => CephEventRules.Hours(settings.GetInteger(CephSettings.EventMuteHours));

    /// <summary>"ceph-crash-list" (read only, neither arming nor audit): the crashes, or null and the reason.</summary>
    private async Task<(IReadOnlyList<CephCrashDto>? Crashes, string? Error)> ReadCrashesAsync(DatacenterRecord datacenter, string node, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(_CrashLimit);
        try
        {
            var run = await ssh.RunAsync(datacenter, node, NodeSshCommand.CephCrashList, AppUser.System, static _ => Task.CompletedTask, limit.Token);
            return run.Success ? (CephCrashRules.Parse(run.Output), null) : (null, run.Error ?? run.Tail);
        }
        catch (ApiException ex)
        {
            return (null, ex.Message);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (null, "timeout");
        }
    }
}
