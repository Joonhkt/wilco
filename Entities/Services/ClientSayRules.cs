using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Summary of the Ansible recap ("PLAY RECAP") of a run: hosts, including failed or unreachable ones, and changed ones.</summary>
public sealed record AnsibleRecapSummary(int Hosts, int Failed, int Changed);

/// <summary>
///     Pure core of client support: "What to tell the client" per problem (checks and alerts, one sentence per kind, no duplicates),
///     last stop of a VM read from its Proxmox tasks (who, when), and one-line summary of an operation's Ansible recap.
/// </summary>
public static partial class ClientSayRules
{
    /// <summary>Sentence for a problem from the checks, one per level: VPN down, VPN unstable, certificate, service; null otherwise.</summary>
    public static string? SayingOf(string key) => key switch
    {
        "vpn" => Messages.ClientSay_Vpn,
        "vpn-ping" => Messages.ClientSay_VpnPing,
        "certificate" => Messages.ClientSay_Certificate,
        _ when key.StartsWith("service:", StringComparison.Ordinal) => string.Format(CultureInfo.CurrentCulture, Messages.ClientSay_Service, key["service:".Length..]),
        _ => null
    };


    /// <summary>
    ///     Last successful stop of a VM (shutdown or forced stop) among its Proxmox tasks: its end and its author; null without a known stop, or
    ///     if the VM was restarted since (then stopped without a task: from the OS, crash), in which case that stop is not today's.
    /// </summary>
    public static (DateTimeOffset At, string? By)? LastStop(IEnumerable<TaskDto> tasks)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        var list = tasks.Where(t => TaskExitRules.Succeeded(t.State, t.ExitStatus)).ToList();
        var stop = list.Where(t => t.Type is "qmshutdown" or "qmstop" or "vzshutdown" or "vzstop")
            .OrderByDescending(t => t.EndedAt ?? t.StartedAt).FirstOrDefault();
        if (stop is null || list.Any(t => t.Type is "qmstart" or "vzstart" && t.StartedAt >= (stop.EndedAt ?? stop.StartedAt)))
            return null;
        return (stop.EndedAt ?? stop.StartedAt, stop.RequestedBy ?? stop.ProxmoxUser);
    }

    /// <summary>Summary of Ansible's "PLAY RECAP"; null without a recap (task in progress, other tool).</summary>
    public static AnsibleRecapSummary? Recap(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        int hosts = 0, failed = 0, changed = 0;
        var inRecap = false;
        foreach (var line in lines)
        {
            if (line.Contains("PLAY RECAP", StringComparison.Ordinal))
            {
                (inRecap, hosts, failed, changed) = (true, 0, 0, 0);
                continue;
            }

            if (!inRecap || RecapLine().Match(line) is not { Success: true } m)
                continue;
            hosts++;
            if (Count(m, "failed") > 0 || Count(m, "unreachable") > 0)
                failed++;
            if (Count(m, "changed") > 0)
                changed++;
        }

        return inRecap && hosts > 0 ? new AnsibleRecapSummary(hosts, failed, changed) : null;
    }

    private static int Count(Match m, string group) => int.Parse(m.Groups[group].Value, NumberStyles.None, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^\s*\S+\s*:\s*ok=\d+\s+changed=(?<changed>\d+)\s+unreachable=(?<unreachable>\d+)\s+failed=(?<failed>\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex RecapLine();
}
