using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     Rules of the content of a PBS datastore: matching a group with a VM of the datacenters, consistency of the owner with
///     the user of the PVE storage that backs up into it, vzdump failures read in the logs.
/// </summary>
public static partial class PbsContentRules
{
    /// <summary>Label of a match, the same in the screen filter and in the CSV export (never the internal name).</summary>
    public static string MatchLabel(PbsMatchKind kind) => kind switch
    {
        PbsMatchKind.Matched => T("VM rapprochée"),
        PbsMatchKind.Probable => T("Par le seul VMID"),
        PbsMatchKind.Ambiguous => T("Collision de VMID"),
        PbsMatchKind.Orphan => T("Orpheline"),
        PbsMatchKind.Unread => T("Non vérifiable"),
        PbsMatchKind.Host => T("Hôte"),
        _ => kind.ToString()
    };

    /// <summary>PBS API port when neither the storage definition nor the address gives one.</summary>
    public const int DefaultPort = 8007;

    /// <summary>
    ///     Host and port of a PBS declared in wilco: those of its API address, as wilco reaches it ("https://pbs" = 443, never 8007:
    ///     the pinned certificate is that of this port). Null: unreadable address.
    /// </summary>
    public static (string Host, int Port)? ApiEndpoint(string apiUrl) =>
        Uri.TryCreate(apiUrl, UriKind.Absolute, out var uri) ? (uri.Host.Trim('[', ']'), uri.Port) : null;

    /// <summary>Root namespace: empty string (PBS writes it that way, and sometimes omits it).</summary>
    public static string Namespace(string? ns) => (ns ?? "").Trim().Trim('/');

    /// <summary>Depth of a normalized namespace: 0 at the root, 1 for "a", 2 for "a/b".</summary>
    public static int Depth(string ns) => ns.Length == 0 ? 0 : ns.Count(c => c == '/') + 1;

    /// <summary>
    ///     Machine numbers of the "vm/N" and "ct/N" groups of the given namespace: they count as taken (a new machine with that number would mix
    ///     its backups with those of an old one).
    /// </summary>
    public static IReadOnlySet<int> GuestIds(IEnumerable<PbsGroupDto> groups, string? ns)
    {
        ArgumentNullException.ThrowIfNull(groups);
        var wanted = Namespace(ns);
        return groups.Where(g => g.BackupType is "vm" or "ct" && Namespace(g.Namespace) == wanted)
            .Select(g => int.TryParse(g.BackupId, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id) ? id : 0)
            .Where(id => id > 0).ToHashSet();
    }

    /// <summary>
    ///     Number of namespaces of a datastore, root included (the Content tab always reads it: "1 namespace" for a datastore without sub-namespace);
    ///     the Namespaces column of Datastores counts the same way (and not "0" on one side, "1" on the other).
    /// </summary>
    public static int NamespaceCount(IEnumerable<string> namespaces)
    {
        ArgumentNullException.ThrowIfNull(namespaces);
        return namespaces.Select(Namespace).Prepend("").Distinct(StringComparer.Ordinal).Count();
    }

    /// <summary>Label of a namespace ("racine" for the root).</summary>
    public static string NamespaceLabel(string? ns) => Namespace(ns) is { Length: > 0 } name ? name : Messages.Pbs_Namespace_Root;

    /// <summary>
    ///     PBS groups shown on a VM page (PBS side): those that exist, or that say something (unreadable, VMID collision,
    ///     owner); an empty group of a VM never backed up ("vm/140062 · 0 · aucune") is not a row (Lab).
    /// </summary>
    public static IReadOnlyList<GuestPbsGroupDto> ShownGroups(IEnumerable<GuestPbsGroupDto> groups) =>
        [.. groups.Where(g => g.Exists || g.Error is not null || g.Collisions.Count > 0 || g.OwnerAlert is not null)];

    /// <summary>
    ///     PBS rule (check_backup_owner): a backup is accepted if the group's owner is the author itself, or a token
    ///     of the author. "bkp@pbs" writes into a group owned by "bkp@pbs!pve": yes; owned by "root@pam": no.
    /// </summary>
    public static bool OwnerAccepts(string owner, string writer)
    {
        owner = owner.Trim();
        writer = writer.Trim();
        if (string.Equals(owner, writer, StringComparison.Ordinal))
            return true;
        var bang = owner.IndexOf('!', StringComparison.Ordinal);
        return bang > 0 && string.Equals(owner[..bang], writer, StringComparison.Ordinal);
    }

    /// <summary>
    ///     Matches a group with a VM. The datacenters that write into the group's namespace settle VMID collisions between
    ///     clusters; without a known storage for this namespace, the match is made on the VMID alone ("probable").
    /// </summary>
    /// <param name="backupType">vm, ct or host.</param>
    /// <param name="backupId">VMID (or host name).</param>
    /// <param name="ns">Namespace of the group.</param>
    /// <param name="writers">PVE storages that write into this datastore (all namespaces).</param>
    /// <param name="guests">VMs and CTs of all the datacenters read.</param>
    /// <param name="unread">
    ///     Datacenters whose inventory could not be read: a VM absent from the list may exist there, so the group is not called
    ///     orphan (the "Delete orphans" menu would offer it) but "cannot tell".
    /// </param>
    public static PbsGuestMatchDto Match(string backupType, string backupId, string? ns, IReadOnlyList<PbsWriterDto> writers,
        IReadOnlyList<GuestSummary> guests, IReadOnlySet<string>? unread = null)
    {
        if (backupType is not ("vm" or "ct") || !int.TryParse(backupId, NumberStyles.None, CultureInfo.InvariantCulture, out var vmId))
            return new PbsGuestMatchDto { Kind = PbsMatchKind.Host };

        ns = Namespace(ns);
        var type = backupType == "ct" ? GuestType.Lxc : GuestType.Qemu;
        // A backed up template (9001…) has its group: matched and marked "template", never counted among the orphans.
        var sameId = guests.Where(g => g.VmId == vmId).ToList();
        var sameType = sameId.Where(g => g.Type == type).ToList();
        var nsWriters = writers.Where(w => Namespace(w.Namespace) == ns).ToList();

        if (nsWriters.Count > 0)
        {
            var datacenters = nsWriters.Select(w => w.DatacenterId).ToHashSet(StringComparer.Ordinal);
            var found = sameType.Where(g => datacenters.Contains(g.DatacenterId)).ToList();
            if (found.Count == 1)
                return Matched(found[0], PbsMatchKind.Matched, null);
            if (found.Count > 1)
                return Ambiguous(found, F(Messages.Pbs_Match_Collision, vmId, NamespaceLabel(ns)));

            var names = string.Join(", ", nsWriters.Select(w => w.DatacenterName).Distinct(StringComparer.Ordinal));
            if (unread is { Count: > 0 } && nsWriters.Where(w => unread.Contains(w.DatacenterId)).Select(w => w.DatacenterName).Distinct(StringComparer.Ordinal)
                    .ToList() is { Count: > 0 } blind)
                return new PbsGuestMatchDto { Kind = PbsMatchKind.Unread, VmId = vmId, Note = F(Messages.Pbs_Match_Unread, vmId, string.Join(", ", blind)) };
            var reused = sameId.FirstOrDefault(g => datacenters.Contains(g.DatacenterId));
            return new PbsGuestMatchDto
            {
                Kind = PbsMatchKind.Orphan, VmId = vmId, VmIdReused = reused is not null,
                Note = reused is null
                    ? F(Messages.Pbs_Match_Gone, vmId, names)
                    : F(Messages.Pbs_Match_Reused, vmId, reused.DatacenterName, reused.Name, reused.Type == GuestType.Lxc ? "CT" : "VM")
            };
        }

        return sameType.Count switch
        {
            1 => Matched(sameType[0], PbsMatchKind.Probable, Messages.Pbs_Match_ByVmIdOnly),
            > 1 => Ambiguous(sameType, F(Messages.Pbs_Match_NoWriterSeveral, vmId)),
            _ when unread is { Count: > 0 } => new PbsGuestMatchDto { Kind = PbsMatchKind.Unread, VmId = vmId, Note = F(Messages.Pbs_Match_UnreadAny, vmId) },
            _ => new PbsGuestMatchDto { Kind = PbsMatchKind.Orphan, VmId = vmId, Note = F(Messages.Pbs_Match_NotFound, vmId) }
        };
    }

    /// <summary>
    ///     Group of an old VM with the same number: the matched VM (<see cref="Match" />) has reused the number, but these backups
    ///     are those of the one before it. The group stays matched (never orphan: "Delete orphans" does not offer it, even just after
    ///     a VM recovered from it); only its name and note change. Signals, without any extra reading: 1. the group's notes ("{{guestname}}",
    ///     taken only if they have the shape of a VM name) that name the current VM: its own; 2. the last backup before the
    ///     known creation of the VM (<see cref="GuestCreationRules.Ownership" />): old, after: its own (renamed since); 3. without a creation
    ///     date, notes that name another VM: old. Nothing says so: the current VM, as before.
    /// </summary>
    /// <param name="match">Match of the group (<see cref="Match" />); only Matched and Probable are examined.</param>
    /// <param name="notes">Comment of the group (first line of the notes of its last backup).</param>
    /// <param name="lastBackup">Last backup of the group.</param>
    /// <param name="created">Known creation of the current VM of that number (wilco log, memory), null if none.</param>
    /// <param name="margin">Margin on "meta: ctime" (<c>PbsSettings.EarlierGuestMarginSeconds</c>).</param>
    public static PbsGuestMatchDto MarkEarlierGuest(PbsGuestMatchDto match, string? notes, DateTimeOffset? lastBackup, GuestCreation? created,
        TimeSpan margin)
    {
        ArgumentNullException.ThrowIfNull(match);
        if (match.Kind is not (PbsMatchKind.Matched or PbsMatchKind.Probable) || match.VmId is not { } vmId)
            return match;
        var named = notes?.Trim() is { Length: > 0 } text && Validation.ProxmoxValidator.GuestName(text) is null ? text : null;
        if (named is not null && string.Equals(named, match.Name, StringComparison.OrdinalIgnoreCase))
            return match;
        var ownership = lastBackup is { } last ? GuestCreationRules.Ownership(last, created, margin) : BackupOwnership.Unknown;
        var earlier = ownership switch
        {
            BackupOwnership.Earlier => true,
            BackupOwnership.Own => false,
            _ => named is not null
        };
        return !earlier
            ? match
            : match with
            {
                OfEarlierGuest = true, Name = named, Node = null, Status = null, IsTemplate = false,
                Note = F(Messages.Pbs_Match_Reused, vmId, match.DatacenterName, match.Name, match.Type == GuestType.Lxc ? "CT" : "VM")
            };
    }

    /// <summary>
    ///     Inconsistent owner: the matched VM is backed up into this namespace by a storage whose user will not be
    ///     accepted by PBS. In case of collision, each candidate datacenter is examined. Null if all is well or if nothing allows to tell.
    /// </summary>
    /// <param name="backupType">vm, ct or host.</param>
    /// <param name="backupId">VMID (or host name).</param>
    /// <param name="ns">Namespace of the group.</param>
    /// <param name="owner">Owner of the group.</param>
    /// <param name="match">Match of the group with a VM.</param>
    /// <param name="writers">PVE storages that write into this datastore.</param>
    /// <param name="repositoryServer">Address of the PBS for the command, when the storage definition gives none.</param>
    /// <param name="repositoryPort">Port of this address (null: 8007).</param>
    /// <param name="unread">Datacenters whose inventory could not be read: the same number may exist there.</param>
    public static PbsOwnerAlertDto? OwnerAlert(string backupType, string backupId, string? ns, string? owner, PbsGuestMatchDto match,
        IReadOnlyList<PbsWriterDto> writers, string repositoryServer, int? repositoryPort = null, IReadOnlySet<string>? unread = null)
    {
        if (string.IsNullOrWhiteSpace(owner) || match.Kind is PbsMatchKind.Host or PbsMatchKind.Orphan or PbsMatchKind.Unread or PbsMatchKind.Probable)
            return null;

        ns = Namespace(ns);
        List<string> datacenters = match.Kind == PbsMatchKind.Matched
            ? [match.DatacenterId!]
            : writers.Where(w => Namespace(w.Namespace) == ns).Select(w => w.DatacenterId).Distinct(StringComparer.Ordinal).ToList();
        var writer = writers.FirstOrDefault(w => datacenters.Contains(w.DatacenterId) && Namespace(w.Namespace) == ns && !w.Disabled
                                                 && w.Username is { Length: > 0 } user && !OwnerAccepts(owner, user));
        return writer is null
            ? null
            : new PbsOwnerAlertDto
            {
                Owner = owner,
                ExpectedOwner = writer.Username!,
                Storage = writer.Storage,
                DatacenterId = writer.DatacenterId,
                DatacenterName = writer.DatacenterName,
                ChangeOwnerCommand = string.IsNullOrEmpty(writer.Server)
                    ? ChangeOwnerCommand($"{backupType}/{backupId}", writer.Username!, ns, repositoryServer, writer.Datastore, repositoryPort)
                    : ChangeOwnerCommand($"{backupType}/{backupId}", writer.Username!, ns, writer.Server, writer.Datastore, writer.Port)
            }.WithContested(Contested(backupType, backupId, ns, owner, writer.DatacenterId, match, writers, unread));
    }

    /// <summary>
    ///     Why the group must not change owner (null: it may): several datacenters have this number in this space, another one that writes here could
    ///     not be read, or the current owner is the account of another one (its VM may be gone, its backups are still there). Given to
    ///     <paramref name="datacenterId" />, these backups would be erased by its retention.
    /// </summary>
    public static string? Contested(string backupType, string backupId, string? ns, string owner, string? datacenterId, PbsGuestMatchDto match,
        IReadOnlyList<PbsWriterDto> writers, IReadOnlySet<string>? unread = null)
    {
        ArgumentNullException.ThrowIfNull(match);
        ArgumentNullException.ThrowIfNull(writers);
        ns = Namespace(ns);
        // A disabled storage counts: what it wrote is still there.
        var others = writers.Where(w => Namespace(w.Namespace) == ns && w.DatacenterId != datacenterId).ToList();
        var rivals = match.Kind == PbsMatchKind.Ambiguous
            ? match.Candidates
            : [.. others.Where(w => unread?.Contains(w.DatacenterId) == true || (w.Username is { Length: > 0 } user && OwnerAccepts(owner, user)))
                .Select(w => w.DatacenterName).Distinct(StringComparer.Ordinal)];
        // No known storage writes here: a datacenter that could not be read may be the one that does.
        return rivals.Count > 0 ? F(Messages.Pbs_Owner_Contested, $"{backupType}/{backupId}", ObjectList.Block(rivals))
            : match.Kind == PbsMatchKind.Probable && unread is { Count: > 0 } ? F(Messages.Pbs_Match_UnreadAny, backupId)
            : null;
    }

    /// <summary>The alert with the reason not to change the owner, and then without the command that would do it.</summary>
    public static PbsOwnerAlertDto WithContested(this PbsOwnerAlertDto alert, string? contested)
    {
        ArgumentNullException.ThrowIfNull(alert);
        return contested is null ? alert : alert with { Contested = contested, ChangeOwnerCommand = "" };
    }

    /// <summary>
    ///     Fix command: <c>proxmox-backup-client change-owner</c>, with an account that has Datastore.Modify on the datastore
    ///     (root@pam here, password asked). Repository in PBS format: <c>utilisateur@serveur[:port]:datastore</c>, the port being written
    ///     only if it is not the default one.
    /// </summary>
    public static string ChangeOwnerCommand(string group, string newOwner, string? ns, string server, string datastore, int? port = null)
    {
        var host = NetworkAddress.UrlHost(server);
        var address = port is { } p && p != DefaultPort ? string.Create(CultureInfo.InvariantCulture, $"{host}:{p}") : host;
        // Values read from the PBS: never interpreted by the shell once pasted.
        var nsOption = Namespace(ns) is { Length: > 0 } name ? $" --ns {TokenCommands.Word(name)}" : "";
        return $"proxmox-backup-client change-owner {TokenCommands.Word(group)} {TokenCommands.Q(newOwner)}{nsOption} --repository {TokenCommands.Q($"root@pam@{address}:{datastore}")}";
    }

    /// <summary>
    ///     "Backup of VM 990115 failed - message" failures of a vzdump task log (the last one per VM). For a container, the PBS
    ///     refusal is written higher up by proxmox-backup-client ("INFO: Error: backup owner check failed (…)") and the failure line only quotes
    ///     the command ("command '…' failed: exit code 255"): the refusal read since "Starting Backup of VM 990115" becomes the message.
    /// </summary>
    public static IReadOnlyList<(int VmId, string Message)> VzdumpFailures(IEnumerable<string> lines)
    {
        var failures = new Dictionary<int, string>();
        int? current = null;
        string? refusal = null;
        foreach (var line in lines)
        {
            var start = VzdumpStartRegex().Match(line);
            if (start.Success)
            {
                current = int.TryParse(start.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var started) ? started : null;
                refusal = null;
                continue;
            }

            var match = VzdumpFailureRegex().Match(line);
            if (match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var vmId))
            {
                var message = ErrorText.Short(match.Groups[2].Value.Trim());
                failures[vmId] = vmId == current && refusal is not null && !OwnerCheckRegex().IsMatch(message) ? refusal : message;
                continue;
            }

            if (current is not null && OwnerCheckRegex().Match(line) is { Success: true } owner)
                refusal = owner.Value;
        }

        return failures.Select(f => (f.Key, f.Value)).ToList();
    }

    /// <summary>
    ///     Last vzdump failure of a VM still relevant for a group: a failure followed by a successful backup in this group is
    ///     settled, it is no longer attached.
    /// </summary>
    public static PbsBackupFailureDto? OpenFailure(IEnumerable<PbsBackupFailureDto> failures, string? datacenterId, int? vmId, DateTimeOffset? lastBackup) =>
        datacenterId is null || vmId is null
            ? null
            : failures.FirstOrDefault(f => f.DatacenterId == datacenterId && f.VmId == vmId && !(lastBackup > f.Time));

    /// <summary>"backup owner check failed (bkp@pbs != root@pam)": the refused author and the owner of the group.</summary>
    public static (string Writer, string Owner)? OwnerCheckFailure(string? message)
    {
        var match = OwnerCheckRegex().Match(message ?? "");
        return match.Success ? (match.Groups[1].Value, match.Groups[2].Value) : null;
    }

    // Commas of a quoted message do not separate fields (message="Sauvegarde, puis migration").
    private static IEnumerable<string> SplitOutsideQuotes(string raw)
    {
        var start = 0;
        var quoted = false;
        for (var i = 0; i <= raw.Length; i++)
        {
            if (i < raw.Length && raw[i] == '"')
                quoted = !quoted;
            if (i != raw.Length && (raw[i] != ',' || quoted))
                continue;
            if (raw[start..i].Trim() is { Length: > 0 } part)
                yield return part;
            start = i + 1;
        }
    }

    /// <summary>
    ///     Maintenance mode of a datastore, as PBS writes it in its configuration ("type=read-only,message="Migration""), in plain words:
    ///     "lecture seule : Migration". Null outside maintenance.
    /// </summary>
    public static string? Maintenance(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        string? type = null;
        string? message = null;
        foreach (var part in SplitOutsideQuotes(raw))
        {
            var pair = part.Split('=', 2, StringSplitOptions.TrimEntries);
            if (pair.Length == 1)
                type ??= pair[0];
            else if (pair[0] == "type")
                type = pair[1];
            else if (pair[0] == "message")
                message = pair[1].Trim('"');
        }

        if (string.IsNullOrEmpty(type))
            return null;
        var label = type switch
        {
            "read-only" => Messages.Pbs_Maintenance_ReadOnly,
            "offline" => Messages.Pbs_Maintenance_Offline,
            "unmount" => Messages.Pbs_Maintenance_Unmount,
            "delete" => Messages.Pbs_Maintenance_Delete,
            _ => type
        };
        return string.IsNullOrWhiteSpace(message) ? label : $"{label} : {message}";
    }

    /// <summary>Level of the age of a last backup: "ok", "warning", "danger" (no backup: "danger").</summary>
    public static string AgeLevel(DateTimeOffset? last, DateTimeOffset now, long warningHours, long alertHours)
    {
        if (last is not { } date)
            return "danger";
        var hours = (now - date).TotalHours;
        return hours >= alertHours ? "danger" : hours >= warningHours ? "warning" : "ok";
    }

    /// <summary>State of a group (content filter): a verification of its snapshots has failed.</summary>
    public const string StateFailed = "failed";

    /// <summary>State of a group: its last snapshot has never been verified (snapshots read).</summary>
    public const string StateUnverified = "unverified";

    /// <summary>State of a group: recent vzdump failure read in the logs of the datacenters.</summary>
    public const string StateError = "error";

    /// <summary>State of a group: its last backup is abnormally smaller than the previous one.</summary>
    public const string StateSmaller = "smaller";

    /// <summary>
    ///     Abnormally small last backup (pure core): its size dropped by at least <paramref name="dropPercent" />% compared with
    ///     the previous one of the same group. Unknown sizes or zero previous one: false. Returns the drop in % (rounded) or null.
    /// </summary>
    public static int? SizeDrop(long? last, long? previous, int dropPercent)
    {
        if (last is not { } now || previous is not > 0 || now < 0)
            return null;
        var drop = (previous.Value - now) * 100.0 / previous.Value;
        return drop >= Math.Clamp(dropPercent, 1, 100) ? (int)Math.Round(drop) : null;
    }

    /// <summary>
    ///     States of a group for the "State" filter of the content of a datastore: the age level of its last backup (<see cref="AgeLevel" />),
    ///     plus <see cref="StateFailed" />, <see cref="StateUnverified" />, <see cref="StateError" /> and <see cref="StateSmaller" /> (if <paramref name="sizeDropPercent" /> &gt; 0) when they apply. A group often
    ///     has several: it passes the filter if it has one of the ticked states.
    /// </summary>
    public static IReadOnlyList<string> GroupStates(PbsGroupDto group, DateTimeOffset now, long warningHours, long alertHours, int sizeDropPercent = 0)
    {
        ArgumentNullException.ThrowIfNull(group);
        List<string> states = [AgeLevel(group.LastBackup, now, warningHours, alertHours)];
        if (group.LastVerification == "failed" || group.FailedVerifications > 0)
            states.Add(StateFailed);
        // Snapshots not read (too many groups, timeout): whether they are verified is unknown.
        if (group.SnapshotsRead && group.LastVerification is null)
            states.Add(StateUnverified);
        if (group.LastFailure is not null)
            states.Add(StateError);
        if (sizeDropPercent > 0 && SizeDrop(group.LastSize, group.PreviousSize, sizeDropPercent) is not null)
            states.Add(StateSmaller);
        return states;
    }

    private static PbsGuestMatchDto Matched(GuestSummary guest, PbsMatchKind kind, string? note) => new()
    {
        Kind = kind, DatacenterId = guest.DatacenterId, DatacenterName = guest.DatacenterName, VmId = guest.VmId, Name = guest.Name, Type = guest.Type,
        Node = guest.Node, Status = guest.Status, Note = note, IsTemplate = guest.IsTemplate, Pool = guest.Pool
    };

    private static PbsGuestMatchDto Ambiguous(IReadOnlyList<GuestSummary> guests, string note) => new()
    {
        Kind = PbsMatchKind.Ambiguous, VmId = guests[0].VmId, Type = guests[0].Type, Note = note,
        Candidates = guests.Select(g => $"{g.DatacenterName} : {g.Name}").ToList()
    };

    [GeneratedRegex(@"Backup of VM (\d+) failed - (.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex VzdumpFailureRegex();

    [GeneratedRegex(@"Starting Backup of VM (\d+) ", RegexOptions.CultureInvariant)]
    private static partial Regex VzdumpStartRegex();

    [GeneratedRegex(@"backup owner check failed \(([^\s()]+) != ([^\s()]+)\)", RegexOptions.CultureInvariant)]
    private static partial Regex OwnerCheckRegex();
}

/// <summary>
///     Preselected storage of a backup: that of the scheduled task covering the VM, otherwise the datacenter default, if they
///     are available on the VM's node, otherwise the only PBS storage, otherwise the first of the list. The interface and the API apply the
///     same rule.
/// </summary>
public static class BackupStorageChooser
{
    public static (string? Storage, BackupDefaultSource Source) Choose(IEnumerable<BackupStorageDto> available, string? configured, string? scheduled = null) =>
        Choose(available.Select(s => (s.Storage, s.Type)), configured, scheduled);

    public static (string? Storage, BackupDefaultSource Source) Choose(IEnumerable<(string Storage, string Type)> available, string? configured,
        string? scheduled = null)
    {
        var list = available.ToList();
        if (!string.IsNullOrWhiteSpace(scheduled) && list.Any(s => s.Storage == scheduled))
            return (scheduled, BackupDefaultSource.ScheduledJob);
        if (!string.IsNullOrWhiteSpace(configured) && list.Any(s => s.Storage == configured))
            return (configured, BackupDefaultSource.Datacenter);
        var pbs = list.Where(s => s.Type == "pbs").ToList();
        if (pbs.Count == 1)
            return (pbs[0].Storage, BackupDefaultSource.OnlyPbs);
        return list.Count > 0 ? (list[0].Storage, BackupDefaultSource.First) : (null, BackupDefaultSource.None);
    }

    /// <summary>
    ///     Backup storages active on each of the given nodes (bulk action on VMs of several nodes), in name order.
    /// </summary>
    public static IReadOnlyList<(string Storage, string Type)> AvailableOnAll(IEnumerable<StorageSummary> storages, IReadOnlyCollection<string> nodes)
    {
        var backup = storages.Where(s => s.Active && s.Accepts("backup")).ToList();
        return backup
            .GroupBy(s => s.Storage, StringComparer.Ordinal)
            .Where(g => nodes.Count == 0 || nodes.All(n => g.Any(s => s.Node == n)))
            .Select(g => (g.Key, g.First().Type))
            .OrderBy(s => s.Key, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Text "(datacenter default)", "(only PBS)"… displayed next to the preselected storage.</summary>
    public static string? SourceLabel(BackupDefaultSource source) => source switch
    {
        BackupDefaultSource.ScheduledJob => Messages.Pbs_BackupDefault_FromJob,
        BackupDefaultSource.Datacenter => Messages.Pbs_BackupDefault_FromDatacenter,
        BackupDefaultSource.OnlyPbs => Messages.Pbs_BackupDefault_OnlyPbs,
        BackupDefaultSource.First => Messages.Pbs_BackupDefault_First,
        _ => null
    };
}
