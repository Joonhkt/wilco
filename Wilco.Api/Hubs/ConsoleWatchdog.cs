using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Hubs;

/// <summary>Outcome of a recheck while a console is open.</summary>
/// <param name="AccountActive">The account has been neither disabled nor deleted.</param>
/// <param name="CanOperate">The person still has the function of the session on this VM (its datacenter, its pool, its VMID).</param>
/// <param name="DatacenterExists">The datacenter is still registered in the application.</param>
/// <param name="Armed">Node shell: the person's arming still holds on this datacenter (always true for a VM console).</param>
internal sealed record ConsoleCheck(bool AccountActive, bool CanOperate, bool DatacenterExists, bool Armed = true);

/// <summary>
///     Lifetime of an open console (pure core, tested): closed at the maximum duration, or as soon as a recheck shows a
///     disabled account, a removed right to operate the VM or a removed datacenter.
/// </summary>
internal static class ConsoleSessionRules
{
    /// <summary>Smallest accepted interval: a setting of zero must not make the watch spin.</summary>
    internal static readonly TimeSpan MinimumInterval = TimeSpan.FromSeconds(1);

    /// <summary>Wait until the next wake-up: the recheck, or the end of the session if it comes first (never negative).</summary>
    public static TimeSpan NextWake(TimeSpan elapsed, TimeSpan maxSession, TimeSpan interval)
    {
        var remaining = maxSession - elapsed;
        var wait = remaining < interval ? remaining : interval;
        return wait < TimeSpan.Zero ? TimeSpan.Zero : wait;
    }

    /// <summary>Reason for closing, or null if the console can go on; the maximum duration comes before everything else.</summary>
    /// <param name="elapsed">Time elapsed since opening.</param>
    /// <param name="maxSession">Maximum duration ("securite.console.duree-max" setting).</param>
    /// <param name="check">Last recheck, null if it could not be done (the console goes on).</param>
    public static string? CloseReason(TimeSpan elapsed, TimeSpan maxSession, ConsoleCheck? check)
    {
        if (elapsed >= maxSession)
            return F(Messages.N3_Console_MaxDuration, Describe(maxSession));
        if (check is null)
            return null;
        if (!check.DatacenterExists)
            return Messages.N3_Console_DatacenterRemoved;
        if (!check.AccountActive)
            return Messages.N3_Console_AccountDisabled;
        if (!check.CanOperate)
            return Messages.N3_Console_RightsRevoked;
        return check.Armed ? null : Messages.NodeShell_ArmingEnded;
    }

    /// <summary>Does the right to open the session still hold? Its function on this VM ("VM console" by default), as at opening.</summary>
    public static bool CanOperate(IReadOnlyCollection<AccessGrant> grants, string datacenterId, int vmId, string? pool, string function = Capabilities.VmConsole) =>
        AccessRules.AllowsGuest(grants, function, datacenterId, vmId, pool);

    /// <summary>
    ///     Console opened from a client's page (Support): "VM access" still granted on this VM of the client (the whole client, or
    ///     the VM alone), and the VM is still in the client's pool (a VM taken out of the pool closes its console).
    /// </summary>
    public static bool CanOpenForClient(IReadOnlyCollection<AccessGrant> grants, ClientDto client, int vmId, string? pool) =>
        string.Equals(pool, client.Pool, StringComparison.Ordinal) && ClientRules.AllowsVm(grants, Capabilities.ClientsAccess, client, vmId);

    /// <summary>VMID of a Proxmox path "nodes/{noeud}/{qemu|lxc}/{vmid}", 0 if there is none.</summary>
    public static int VmIdOf(string guestPath) =>
        int.TryParse(guestPath[(guestPath.LastIndexOf('/') + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var vmId) ? vmId : 0;

    /// <summary>"8 h", "1 h 30", "45 min", "20 s".</summary>
    internal static string Describe(TimeSpan duration) => Durations.Format(duration);
}

/// <summary>Watch of an open console: rechecks the rights at regular intervals and closes at the maximum duration.</summary>
internal static class ConsoleWatchdog
{
    /// <summary>
    ///     Checks as soon as it opens, then wakes up at each recheck and at the maximum duration; returns the reason for closing, or
    ///     null when the console closed
    ///     by itself (<paramref name="ct" /> cancelled).
    /// </summary>
    /// <param name="check">Recheck (account, right, datacenter); null if it could not be done.</param>
    /// <param name="maxSession">Maximum duration of the session.</param>
    /// <param name="interval">Interval between rechecks.</param>
    /// <param name="time">Clock.</param>
    /// <param name="ct">End of the console.</param>
    public static async Task<string?> WatchAsync(Func<CancellationToken, Task<ConsoleCheck?>> check, TimeSpan maxSession, TimeSpan interval, TimeProvider time,
        CancellationToken ct)
    {
        maxSession = maxSession < ConsoleSessionRules.MinimumInterval ? ConsoleSessionRules.MinimumInterval : maxSession;
        interval = interval < ConsoleSessionRules.MinimumInterval ? ConsoleSessionRules.MinimumInterval : interval;
        var opened = time.GetUtcNow();
        try
        {
            // First recheck as soon as it connects: a right removed between the session request and the browser's connection does not
            // leave the console open until the next recheck (5 min by default).
            if (ConsoleSessionRules.CloseReason(TimeSpan.Zero, maxSession, await CheckAsync()) is { } refused)
                return refused;
            while (true)
            {
                await Task.Delay(ConsoleSessionRules.NextWake(time.GetUtcNow() - opened, maxSession, interval), time, ct);
                var elapsed = time.GetUtcNow() - opened;
                var reason = ConsoleSessionRules.CloseReason(elapsed, maxSession, elapsed >= maxSession ? null : await CheckAsync());
                if (reason is not null)
                    return reason;
            }
        }
        catch (OperationCanceledException)
        {
            return null;
        }

        // A recheck that never answers does not keep the console open beyond its maximum duration.
        async Task<ConsoleCheck?> CheckAsync()
        {
            var left = maxSession - (time.GetUtcNow() - opened);
            try
            {
                return await check(ct).WaitAsync(left < TimeSpan.Zero ? TimeSpan.Zero : left, time, ct);
            }
            catch (TimeoutException)
            {
                return null;
            }
        }
    }
}
