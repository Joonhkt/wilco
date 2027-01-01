using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Proxmox;

/// <summary>ZFS replication of a VM from Health, pure core: eligibility, frequencies, job identifier.</summary>
internal static class ReplicationPlanRules
{
    public static readonly IReadOnlyList<int> Intervals = [5, 15, 30, 60];
    public const int DefaultInterval = 15;

    /// <summary>pvesr schedule: "*&#47;N" for 5, 15, 30 minutes, "hourly" for one hour; null: frequency not allowed.</summary>
    public static string? Schedule(int minutes) => minutes switch { 5 or 15 or 30 => $"*/{minutes}", 60 => "hourly", _ => null };

    /// <summary>First free "vm-n" among the existing jobs ("104-0", then "104-1"…).</summary>
    public static string NextJobId(int vmId, IEnumerable<string> existingIds)
    {
        var prefix = vmId.ToString(CultureInfo.InvariantCulture) + "-";
        var used = existingIds.Where(i => i.StartsWith(prefix, StringComparison.Ordinal))
            .Select(i => int.TryParse(i.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : -1).ToHashSet();
        var next = 0;
        while (used.Contains(next))
            next++;
        return prefix + next.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    ///     Why the VM cannot be replicated, or null (eligible): unreadable configuration, host resource, nothing local, disk not on ZFS
    ///     (<c>typeOf</c> returns the storage type), already replicated, or on a node other than the window's source.
    /// </summary>
    public static string? Reason(GuestLocality locality, Func<string, string?> typeOf, string guestNode, string source, string? alreadyTo)
    {
        if (locality.Error is not null)
            return string.Format(CultureInfo.CurrentCulture, Messages.Sante_Gestes2_Repl_Unreadable, locality.Error);
        if (locality.LocalResources.Count > 0)
            return Messages.Sante_Gestes2_Repl_HostResource;
        if (locality.LocalStorages.Count == 0)
            return Messages.Sante_Gestes2_Repl_Shared;
        if (locality.LocalStorages.FirstOrDefault(s => !string.Equals(typeOf(s), "zfspool", StringComparison.Ordinal)) is { } bad)
            return string.Format(CultureInfo.CurrentCulture, Messages.Sante_Gestes2_Repl_NotZfs, bad);
        if (alreadyTo is not null)
            return string.Format(CultureInfo.CurrentCulture, Messages.Sante_Gestes2_Repl_Already, alreadyTo);
        return string.Equals(guestNode, source, StringComparison.Ordinal) ? null
            : string.Format(CultureInfo.CurrentCulture, Messages.Sante_Gestes2_Repl_OtherNode, guestNode);
    }

    /// <summary>
    ///     VMs asked for that get no replication, each with its reason ("web (101) : …"), for the reservation of the result: no longer eligible since
    ///     the window was opened, or no longer there. Null: all are done.
    /// </summary>
    public static string? NotDone(IReadOnlyList<int> asked, IReadOnlyList<ReplicationVmDto> vms)
    {
        var left = asked.Distinct().Select(id => vms.FirstOrDefault(v => v.VmId == id) is not { } vm ? id.ToString(CultureInfo.InvariantCulture)
                : vm.Eligible ? null : Words.Labeled($"{vm.Name} ({vm.VmId})", vm.Reason ?? ""))
            .OfType<string>().ToList();
        return left.Count == 0 ? null : string.Format(CultureInfo.CurrentCulture, Messages.Sante_Gestes2_Repl_Partial, ObjectList.Block(left));
    }
}

/// <summary>What the log of a failed migration says: target, mode, local disks, error.</summary>
internal sealed record MigrationLogRead(string? Target, bool Online, bool LocalDisks, bool NeedsLocalDisks, string? Error);

/// <summary>Retry of a failed migration, pure core: reading of the log ("starting migration of VM … to node"), checks.</summary>
internal static partial class MigrationRerunRules
{
    [GeneratedRegex(@"starting migration of (?:VM|CT) \d+ to node '(?<node>[^']+)'", RegexOptions.CultureInvariant)]
    private static partial Regex StartLine();

    public static bool IsMigration(string? type) => type is "qmigrate" or "vzmigrate";

    public static MigrationLogRead ReadLog(IEnumerable<string> lines)
    {
        string? target = null, error = null;
        bool online = false, local = false, needs = false;
        foreach (var line in lines)
        {
            if (StartLine().Match(line) is { Success: true } m)
                target ??= m.Groups["node"].Value;
            online |= line.Contains("online/live", StringComparison.Ordinal) || line.Contains("online migration", StringComparison.Ordinal);
            local |= line.Contains("found local disk", StringComparison.Ordinal);
            needs |= line.Contains("--with-local-disks", StringComparison.Ordinal);
            if (line.StartsWith("ERROR:", StringComparison.Ordinal) && !line.Contains("migration aborted", StringComparison.Ordinal))
                error = line["ERROR:".Length..].Trim();
        }

        return new MigrationLogRead(target, online, local || needs, needs, error);
    }

    /// <summary>
    ///     The four checks before starting again: the VM is still on the source (blocks otherwise), not locked (blocks), the target has room
    ///     (blocks); the cause of the failure (only warns when "local disks" is ticked this time).
    /// </summary>
    public static IReadOnlyList<MigrationCheckDto> Checks(string vm, string? currentNode, string source, string? lockName, string target, long targetFree, long vmMemory,
        bool causeAddressed)
    {
        return
        [
            string.Equals(currentNode, source, StringComparison.Ordinal)
                ? new("ok", F(Messages.Sante_Gestes2_Mig_Still, vm, source))
                : new("block", F(Messages.Sante_Gestes2_Mig_Moved, vm, currentNode ?? "?")),
            lockName is null ? new("ok", Messages.Sante_Gestes2_Mig_NoLock) : new("block", F(Messages.Sante_Gestes2_Mig_Locked, lockName)),
            targetFree >= vmMemory
                ? new("ok", F(Messages.Sante_Gestes2_Mig_Room, target, DisplayFormat.Bytes(targetFree), DisplayFormat.Bytes(vmMemory)))
                : new("block", F(Messages.Sante_Gestes2_Mig_NoRoom, target, DisplayFormat.Bytes(targetFree), DisplayFormat.Bytes(vmMemory))),
            causeAddressed ? new("warn", Messages.Sante_Gestes2_Mig_Cause) : new("ok", Messages.Sante_Gestes2_Mig_NoCause)
        ];
    }
}

/// <summary>Silent PBS, pure core: classifies the PBS API error in question (DNS, port, fingerprint, timeout, token).</summary>
internal static partial class PbsMuteRules
{
    public static string Classify(string? error)
    {
        var text = (error ?? "").ToLowerInvariant();
        if (text.Length == 0)
            return PbsMuteCauses.Unknown;
        // Network or TLS error phrases, never a fragment searched anywhere: the server name or its port, repeated in the message,
        // must not decide the cause ("dns-pbs", "tls-backup", ":4010").
        if (Has(text, "name or service not known", "no such host", "nodename nor servname", "temporary failure in name resolution", "dns error", "failed to lookup address"))
            return PbsMuteCauses.Dns;
        if (Has(text, "connection refused", "no route to host", "network is unreachable", "connection timed out"))
            return PbsMuteCauses.Port;
        if (Has(text, "fingerprint", "certificate", "handshake") || TlsError().IsMatch(text))
            return PbsMuteCauses.Fingerprint;
        if (HttpAuth().IsMatch(text) || Has(text, "unauthorized", "authentication", "invalid token", "permission", "forbidden", "jeton"))
            return PbsMuteCauses.Token;
        return Has(text, "timeout", "timed out", "canceled", "cancelled", "délai") ? PbsMuteCauses.Delay : PbsMuteCauses.Unknown;
    }

    /// <summary>"tls:", "ssl error" at the start of a word: never the "tls" of a server name ("backup-tls").</summary>
    [GeneratedRegex(@"(?<![\w.-])(ssl|tls)(:| error)", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex TlsError();

    /// <summary>Isolated HTTP code 401 or 403 (never a piece of a name or port number).</summary>
    [GeneratedRegex(@"(?<![\w.:-])(401|403)(?![\w.-])", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex HttpAuth();

    private static bool Has(string text, params string[] words) => words.Any(w => text.Contains(w, StringComparison.Ordinal));

    /// <summary>"Power on": the card is read and the host off; "Restart the service": the host is not read as off (on, or card missing or silent).</summary>
    public static (bool PowerOn, bool Restart) Gestures(bool cardRead, HostPowerState power) =>
        (cardRead && power == HostPowerState.Off, !(cardRead && power == HostPowerState.Off));
}
