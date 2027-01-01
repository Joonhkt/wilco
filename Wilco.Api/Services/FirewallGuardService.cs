using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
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

/// <summary>
///     Automatic firewall rollback, set on the nodes like the network one: 1. each targeted node keeps cluster.fw and its
///     host.fw and arms its timer ("fw-guard", maintenance key, armed, audited): a single failure, nothing is written; 2. write through the API
///     (armed client, by the caller); a failure puts the old firewall back right away, unless nothing was written: the kept files would erase
///     what somebody else has just changed; 3. wait (Proxmox applies within 10 s at most), then wilco's access
///     re-read for each node: API (nodes/{n}/status) and key ("check"); 4. everything answers: "fw-keep" on each node (no click);
///     otherwise "fw-revert" on those the key still reaches, the others revert on their own when their timer fires (cluster.fw is shared: put back
///     once, the others have nothing left to do). With no news from wilco (stopped, cut off), each node reverts on its own. One change at a time
///     per datacenter. The check and the rollback never follow the cancellation of the request (a closed page does not leave a rollback unfinished).
/// </summary>
internal sealed class FirewallGuardService(
    NodeSshService ssh,
    IProxmoxClientFactory clients,
    ISettingsService settings,
    TimeProvider time,
    ILogger<FirewallGuardService> logger)
{
    /// <summary>Datacenters where a change is waiting for its check.</summary>
    private readonly ConcurrentDictionary<string, byte> _Running = new(StringComparer.Ordinal);

    /// <summary>Reason for refusing any change on these nodes (automatic rollback impossible to set), null if it can be done.</summary>
    public async Task<string?> BlockedAsync(DatacenterRecord datacenter, IReadOnlyCollection<string> nodes, CancellationToken ct) =>
        FirewallGuardRules.Blocked(await ssh.IsReadyAsync(ct), await ssh.JoinedAsync(datacenter.Id, ct), nodes);

    /// <summary>
    ///     A firewall change under automatic rollback: refusal if the guard cannot be set on each node, write, check,
    ///     keep or undo. A refusal or a rollback raises <see cref="ApiException" /> (the caller audits it); the reason says what was put back.
    /// </summary>
    public async Task RunAsync(DatacenterRecord datacenter, AppUser user, IReadOnlyList<string> nodes, string what, Func<ProxmoxClient, Task> write, CancellationToken ct)
    {
        if (await BlockedAsync(datacenter, nodes, ct) is { } blocked)
            throw ApiException.InvalidState(blocked);
        if (!_Running.TryAdd(datacenter.Id, 0))
            throw ApiException.InvalidState(F(Messages.FwGuard_Running, datacenter.Name));
        try
        {
            var wait = Math.Max(0, settings.GetInteger(NoeudsSettings.FirewallCheckWaitSeconds));
            var seconds = FirewallGuardRules.GuardSeconds(settings.GetInteger(NoeudsSettings.FirewallRevertSeconds), wait);
            var argument = seconds.ToString(CultureInfo.InvariantCulture);
            var revertAt = time.GetUtcNow().AddSeconds(seconds);

            // 1. Timer set on each node before any write; a failure removes those already set, nothing is written.
            var armed = new List<string>();
            foreach (var node in nodes)
            {
                NodeSshRun guard;
                try
                {
                    guard = await ssh.RunAsync(datacenter, node, NodeSshCommand.FwGuard, user, _ => Task.CompletedTask, ct, argument,
                        auditDetails: F(Messages.FwGuard_AuditGuard, node, seconds, what), auditAction: AuditActions.Firewall);
                }
                catch
                {
                    // Request cut, arming expired: the timers already set are removed, otherwise they would later put a previous
                    // cluster.fw back over another change that was kept.
                    await DisarmAsync(datacenter, user, armed);
                    throw;
                }

                if (!guard.Success)
                {
                    await DisarmAsync(datacenter, user, armed);
                    if (guard.ExitCode == 3 && FirewallGuardRules.Held(guard.Output) is { } held)
                    {
                        throw ApiException.InvalidState(F(held.Why switch
                        {
                            FirewallHeld.Newer => Messages.FwGuard_HeldNewer,
                            FirewallHeld.Retry => Messages.FwGuard_HeldRetry,
                            _ => Messages.FwGuard_HeldWaiting
                        }, node, held.Since.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)));
                    }

                    throw ApiException.InvalidState(F(Messages.FwGuard_GuardFailed, node, guard.ErrorAndTail()));
                }

                armed.Add(node);
            }

            // 2. Write through the API; a failure (even midway) puts the old firewall back right away.
            var writer = clients.CreateWriter(datacenter, user);
            var changedMeanwhile = false;
            try
            {
                await write(writer);
            }
            // The list changed meanwhile: put back, the kept files would remove what somebody else has just written. What was written before that
            // closes nothing by its order: checked like a whole change, then kept.
            catch (ApiException ex) when (writer.HasWritten && IsChangedMeanwhile(ex))
            {
                changedMeanwhile = true;
            }
            catch (Exception ex) when (!writer.HasWritten && ex is ApiException or OperationCanceledException or HttpRequestException)
            {
                var reason = F(Messages.FwGuard_WriteFailed, ex.Message);
                var later = await DisarmAsync(datacenter, user, armed);
                throw ApiException.InvalidState(later.Count == 0 ? reason : F(Messages.FwGuard_RevertLater, reason, ObjectList.Block(later), ClockText.Seconds(revertAt)));
            }
            catch (Exception ex) when (ex is ApiException or OperationCanceledException or HttpRequestException)
            {
                var back = await RevertAsync(datacenter, user, armed, armed, F(Messages.FwGuard_WriteFailed, ex.Message), revertAt);
                throw ApiException.InvalidState(back);
            }

            // 3. Proxmox applies the firewall within 10 s at most: wait, then wilco's access re-read, node by node.
            if (wait > 0)
                await Task.Delay(TimeSpan.FromSeconds(wait), time, CancellationToken.None);
            var reach = new List<FirewallReach>();
            foreach (var node in armed)
                reach.Add(new FirewallReach(node, await ApiReachesAsync(datacenter, node), await KeyReachesAsync(datacenter, user, node)));
            var verdict = FirewallGuardRules.Decide(reach);

            // 4. Keep (no click) or undo.
            if (!verdict.Keep)
            {
                logger.LogWarning("Pare-feu de {Datacenter} : accès perdu ({Lost}), retour de {What}", datacenter.Name, verdict.Lost, what);
                var reachable = reach.Where(r => r.Key).Select(r => r.Node).ToList();
                throw ApiException.InvalidState(await RevertAsync(datacenter, user, armed, reachable, F(Messages.FwGuard_Lost, verdict.Lost), revertAt));
            }

            foreach (var node in armed)
            {
                var keep = await ssh.RunAsync(datacenter, node, NodeSshCommand.FwKeep, user, _ => Task.CompletedTask, CancellationToken.None,
                    auditDetails: F(Messages.FwGuard_AuditKeep, node), auditAction: AuditActions.Firewall);
                if (keep.Success)
                    continue;
                // The node kept nothing: delay already passed (old firewall put back), or its timer will put it back.
                throw ApiException.InvalidState(keep.ExitCode == 3
                    ? F(Messages.FwGuard_AlreadyBack, node)
                    : F(Messages.FwGuard_KeepFailed, node, keep.ErrorAndTail(), ClockText.Seconds(revertAt)));
            }

            if (changedMeanwhile)
                throw ApiException.Conflict(F(Messages.FwGuard_Left, Messages.Firewall_Changed));
        }
        finally
        {
            _Running.TryRemove(datacenter.Id, out _);
        }
    }

    /// <summary>Refused because the list is no longer the one read, by Proxmox (version sent along) or by the check before the write.</summary>
    private static bool IsChangedMeanwhile(ApiException ex) =>
        ex.Message.Contains(ClusterFirewallService.ModifiedReason, StringComparison.OrdinalIgnoreCase) || ex.Message == Messages.Firewall_Changed;

    /// <summary>Access through the API: the node status can still be read, on a new connection (one opened before the change still passes the firewall).</summary>
    private async Task<bool> ApiReachesAsync(DatacenterRecord datacenter, string node)
    {
        try
        {
            await clients.ReadOnNewConnectionAsync(datacenter, c => c.GetAsync<JsonElement>($"nodes/{Uri.EscapeDataString(node)}/status", ct: CancellationToken.None));
            return true;
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException or OperationCanceledException)
        {
            logger.LogWarning("Pare-feu : {Node} ne répond plus par l'API ({Error})", node, ex.Message);
            return false;
        }
    }

    /// <summary>Access through the key: the script still answers "check" (read-only).</summary>
    private async Task<bool> KeyReachesAsync(DatacenterRecord datacenter, AppUser user, string node)
    {
        var check = await ssh.RunAsync(datacenter, node, NodeSshCommand.Check, user, _ => Task.CompletedTask, CancellationToken.None);
        if (!check.Success)
            logger.LogWarning("Pare-feu : {Node} ne répond plus par la clé ({Error})", node, check.Error);
        return check.Success;
    }

    /// <summary>
    ///     Old firewall put back through the key, on the nodes it reaches; the others revert on their own when their timer fires. Returns the refusal
    ///     sentence: the reason, then what was put back or will be.
    /// </summary>
    private async Task<string> RevertAsync(DatacenterRecord datacenter, AppUser user, IReadOnlyList<string> armed, IReadOnlyList<string> reachable,
        string reason, DateTimeOffset revertAt)
    {
        var later = new List<string>(armed.Except(reachable, StringComparer.Ordinal));
        var newer = new List<string>();
        var partial = new List<string>();
        foreach (var node in reachable)
        {
            try
            {
                var revert = await ssh.RunAsync(datacenter, node, NodeSshCommand.FwRevert, user, _ => Task.CompletedTask, CancellationToken.None,
                    auditDetails: F(Messages.FwGuard_AuditRevert, node, reason), auditAction: AuditActions.Firewall);
                // Code 3: nothing pending (already put back by the timer); 4: never put back over newer rules; otherwise the node's timer will do it.
                if (revert.ExitCode == 4)
                    newer.Add(node);
                else if (revert.ExitCode == 5 && revert.Stderr.Contains("a disparu", StringComparison.Ordinal))
                    partial.Add(node);
                else if (!revert.Success && revert.ExitCode != 3)
                    later.Add(node);
            }
            catch (Exception ex) when (ex is ApiException or HttpRequestException or OperationCanceledException or TimeoutException)
            {
                // Connection broken on this node: the others are still put back right away, this one by its timer.
                logger.LogWarning("Pare-feu : retour de {Node} interrompu ({Error}), sa minuterie le fera", node, ex.Message);
                later.Add(node);
            }
        }

        var said = new List<string>
        {
            later.Count > 0 ? F(Messages.FwGuard_RevertLater, reason, ObjectList.Block(later), ClockText.Seconds(revertAt))
            : newer.Count + partial.Count > 0 ? reason
            : F(Messages.FwGuard_Reverted, reason)
        };
        if (newer.Count > 0)
            said.Add(F(Messages.FwGuard_NotBack, ObjectList.Block(newer)));
        if (partial.Count > 0)
            said.Add(F(Messages.FwGuard_PartlyBack, ObjectList.Block(partial)));
        return ObjectList.Lines(said);
    }

    /// <summary>
    ///     Nothing was written: timers already set removed ("fw-keep" puts nothing back, the files have not changed). Returns the nodes that
    ///     did not do it: their timer goes on.
    /// </summary>
    private async Task<IReadOnlyList<string>> DisarmAsync(DatacenterRecord datacenter, AppUser user, IReadOnlyList<string> armed)
    {
        var later = new List<string>();
        foreach (var node in armed)
        {
            try
            {
                var keep = await ssh.RunAsync(datacenter, node, NodeSshCommand.FwKeep, user, _ => Task.CompletedTask, CancellationToken.None,
                    auditDetails: F(Messages.FwGuard_AuditDisarm, node), auditAction: AuditActions.Firewall);
                // Code 3: nothing pending any more.
                if (!keep.Success && keep.ExitCode != 3)
                    later.Add(node);
            }
            catch (Exception ex) when (ex is ApiException or HttpRequestException or OperationCanceledException or TimeoutException)
            {
                logger.LogWarning("Pare-feu : minuterie de {Node} pas retirée ({Error})", node, ex.Message);
                later.Add(node);
            }
        }

        return later;
    }
}
