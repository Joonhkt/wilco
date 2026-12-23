using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Backup of a host's configuration to the PBS (proxmox-backup-client run over the SSH key, "host-backup" and "host-restore" commands of
///     the script): arguments built and checked as the script does, folder of the restore put alongside, comparison commands, night slot
///     and grid of the last nights. The PBS token secret never goes as an argument: it goes on standard input (<see cref="Input" />).
/// </summary>
public static partial class HostBackupRules
{
    /// <summary>Maximum copies kept (script bound: 3 digits).</summary>
    public const int MaxKeep = 999;

    /// <summary>Folder where the copy is put on the node, followed by the day and time of the copy ("20-10-0310").</summary>
    public const string FolderPrefix = "/root/restauration-";

    /// <summary>Namespace of the datastore root in an argument.</summary>
    public const string RootNamespace = "_";

    /// <summary>Maximum length of a backup id (script bound).</summary>
    public const int MaxBackupIdLength = 100;

    /// <summary>Copy of the card called "last night" if it is made before this local time (otherwise "today at 10:12").</summary>
    public const int NightEndHour = 6;

    /// <summary>
    ///     Id of the host group in the PBS ("host/&lt;id&gt;"): datacenter number and node, "dc3-pve1": stable when the datacenter is renamed,
    ///     and two clusters that each have a "pve1" on the same PBS neither read nor purge each other's copies; null if the script would
    ///     refuse it.
    /// </summary>
    public static string? BackupId(int datacenterNumber, string? node)
    {
        if (datacenterNumber < 1 || string.IsNullOrWhiteSpace(node))
            return null;
        var id = $"dc{datacenterNumber.ToString(CultureInfo.InvariantCulture)}-{node.Trim()}";
        return id.Length <= MaxBackupIdLength && BackupIdRegex().IsMatch(id) ? id : null;
    }

    /// <summary>
    ///     Old group id (old versions): datacenter name and node, "dc-a-pve1", read again only to show and restore the copies made before; null
    ///     if it has the shape of a stable id ("dc2-pve1": it would be the group of another datacenter) or if the script would refuse it.
    /// </summary>
    public static string? LegacyBackupId(string? datacenterName, string? node)
    {
        if (string.IsNullOrWhiteSpace(node))
            return null;
        var slug = ReadableUrlRules.Slug(datacenterName);
        var id = $"{(slug.Length == 0 ? "dc" : slug)}-{node.Trim()}";
        return id.Length <= MaxBackupIdLength && BackupIdRegex().IsMatch(id) && !StableIdRegex().IsMatch(id) ? id : null;
    }

    /// <summary>Output of "host-backup": the purge of old copies (keep-last) failed ("prune=failed"), the copy being made.</summary>
    public static bool PruneFailed(string? output) =>
        output is not null && output.Split('\n').Any(l => l.Trim() == "prune=failed");

    /// <summary>The node script does not know "host-backup" yet (older version read): to be updated, nothing is attempted.</summary>
    public static bool ScriptTooOld(int? version) => version is { } seen && seen < NodeSshRules.MinVersion(NodeSshCommand.HostBackup);

    /// <summary>Day of the last copy for the card: "last night" (between 0 h and 6 h today), "today", "yesterday", "on 18/10".</summary>
    public static string CopyDay(DateTimeOffset copy, DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var local = TimeZoneInfo.ConvertTime(copy, zone);
        var today = TimeZoneInfo.ConvertTime(now, zone).Date;
        if (local.Date == today)
            return local.Hour < NightEndHour ? Messages.HostBackup_Day_Night : Messages.HostBackup_Day_Today;
        return local.Date == today.AddDays(-1)
            ? Messages.HostBackup_Day_Yesterday
            : string.Format(CultureInfo.CurrentCulture, Messages.HostBackup_Day_Date, local.ToString("dd/MM", CultureInfo.InvariantCulture));
    }

    /// <summary>Word of each part in the argument of "host-restore".</summary>
    public static string Wire(HostRestorePart part) => part switch
    {
        HostRestorePart.Network => "network",
        HostRestorePart.Ssh => "ssh",
        HostRestorePart.Etc => "etc",
        HostRestorePart.Cluster => "cluster",
        HostRestorePart.Root => "root",
        _ => "cron"
    };

    /// <summary>
    ///     proxmox-backup-client repository: "utilisateur@royaume!jeton@hôte:port:datastore"; null if a part would be refused by the script
    ///     (IPv6 host, unexpected character, port out of bounds).
    /// </summary>
    public static string? Repository(string? tokenId, string? host, int port, string? datastore)
    {
        if (string.IsNullOrWhiteSpace(tokenId) || string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(datastore) || port is < 1 or > 65535)
            return null;
        var repository = string.Create(CultureInfo.InvariantCulture, $"{tokenId.Trim()}@{host.Trim()}:{port}:{datastore.Trim()}");
        return RepositoryRegex().IsMatch(repository) ? repository : null;
    }

    /// <summary>Namespace in an argument: "_" for the root, otherwise the path if it is valid (null: refused).</summary>
    public static string? NamespaceArgument(string? ns) =>
        string.IsNullOrWhiteSpace(ns) ? RootNamespace : NamespaceRegex().IsMatch(ns.Trim()) ? ns.Trim() : null;

    /// <summary>Argument of "host-backup": "copies,id,namespace,dépôt"; null if a value is outside the script bounds.</summary>
    public static string? BackupArgument(int keep, string? backupId, string? ns, string? repository) =>
        keep is >= 1 and <= MaxKeep && IsBackupId(backupId) && NamespaceArgument(ns) is { } space && repository is not null
        && RepositoryRegex().IsMatch(repository)
            ? string.Create(CultureInfo.InvariantCulture, $"{keep},{backupId},{space},{repository}")
            : null;

    /// <summary>
    ///     Argument of "host-restore": "heure,parties,dossier,id,namespace,dépôt" (snapshot time in Unix seconds, parts joined by "+" in order,
    ///     "jj-mm-hhmm" of the folder); null if a value would be refused by the script.
    /// </summary>
    public static string? RestoreArgument(long backupTime, IReadOnlyCollection<HostRestorePart> parts, string stamp, string? backupId, string? ns,
        string? repository)
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (backupTime is < 1 or > 99_999_999_999 || parts.Count == 0 || parts.Any(p => !Enum.IsDefined(p)) || !StampRegex().IsMatch(stamp ?? "")
            || !IsBackupId(backupId) || NamespaceArgument(ns) is not { } space || repository is null || !RepositoryRegex().IsMatch(repository))
            return null;
        var words = string.Join('+', parts.Distinct().Order().Select(Wire));
        return string.Create(CultureInfo.InvariantCulture, $"{backupTime},{words},{stamp},{backupId},{space},{repository}");
    }

    private static bool IsBackupId(string? id) => id is { Length: > 0 and <= MaxBackupIdLength } && BackupIdRegex().IsMatch(id);

    /// <summary>PBS certificate fingerprint for PBS_FINGERPRINT: "aa:bb:…" in lowercase, empty without a fingerprint; null if unreadable.</summary>
    public static string? Fingerprint(string? fingerprint)
    {
        if (string.IsNullOrWhiteSpace(fingerprint))
            return "";
        var hex = fingerprint.Trim().Replace(":", "", StringComparison.Ordinal).ToLowerInvariant();
        var value = hex.Length == 64 ? string.Join(':', Enumerable.Range(0, 32).Select(i => hex.Substring(i * 2, 2))) : hex;
        return FingerprintRegex().IsMatch(value) ? value : null;
    }

    /// <summary>Standard input of the script: the token secret, then the (empty) fingerprint; null if the secret spans more than one line.</summary>
    public static string? Input(string? secret, string? fingerprint) =>
        string.IsNullOrEmpty(secret) || secret.Contains('\n', StringComparison.Ordinal) || secret.Contains('\r', StringComparison.Ordinal)
            || Fingerprint(fingerprint) is not { } print
            ? null
            : $"{secret}\n{print}\n";

    /// <summary>
    ///     Day and time of the copy (local time), "jj-mm-hhmm": name of the folder put on the node; two copies of the same day (night, then
    ///     "Back up now") do not fall into the same folder.
    /// </summary>
    public static string Stamp(DateTimeOffset copy, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(copy, zone).ToString("dd-MM-HHmm", CultureInfo.InvariantCulture);

    /// <summary>Folder where the copy is put on the node: "/root/restauration-jj-mm-hhmm".</summary>
    public static string Folder(DateTimeOffset copy, TimeZoneInfo zone) => FolderPrefix + Stamp(copy, zone);

    /// <summary>Commands to compare the copy put there with what is in place, one or two per restored part.</summary>
    public static IReadOnlyList<string> DiffCommands(string folder, IReadOnlyCollection<HostRestorePart> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        return [.. parts.Distinct().Order().SelectMany(part => Paths(part)).Select(path => $"diff -r {folder}{path} {path}")];

        static IEnumerable<string> Paths(HostRestorePart part) => part switch
        {
            HostRestorePart.Network => ["/etc/network"],
            HostRestorePart.Ssh => ["/etc/ssh", "/root/.ssh"],
            HostRestorePart.Etc => ["/etc"],
            HostRestorePart.Cluster => ["/var/lib/pve-cluster"],
            HostRestorePart.Root => ["/root"],
            _ => ["/etc/cron.d", "/var/spool/cron"]
        };
    }

    /// <summary>Last representable backup time (31/12/9999 23:59:59, in Unix seconds): beyond it, the date does not exist.</summary>
    public const long MaxBackupTime = 253402300799;

    /// <summary>Reason to refuse a restore request (no part, absent copy); null if it is admissible.</summary>
    public static string? RestoreRefusal(HostRestoreRequest? request)
    {
        if (request is null || request.BackupTime <= 0 || request.BackupTime > MaxBackupTime)
            return Messages.HostRestore_NoCopy;
        return request.Parts.Count == 0 || request.Parts.Any(p => !Enum.IsDefined(p)) ? Messages.HostRestore_NoPart : null;
    }

    /// <summary>Time of the night backup ("03:10"); <paramref name="fallback" /> if it is unreadable.</summary>
    public static TimeOnly ParseTime(string? text, TimeOnly fallback) => TryParseTime(text, out var time) ? time : fallback;

    /// <summary>Readable time ("03:10", "3:10"): check of the Settings page, the same as that of the night backup.</summary>
    public static bool TryParseTime(string? text, out TimeOnly time) =>
        TimeOnly.TryParseExact(text?.Trim(), ["HH:mm", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out time);

    /// <summary>Last night slot already passed (today at this local time, otherwise yesterday).</summary>
    public static DateTimeOffset LatestSlot(DateTimeOffset now, TimeZoneInfo zone, TimeOnly time)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var slot = ActionScheduleRules.At(today, time, zone);
        return slot <= now ? slot : ActionScheduleRules.At(today.AddDays(-1), time, zone);
    }

    /// <summary>Next night slot, strictly after <paramref name="now" />.</summary>
    public static DateTimeOffset NextSlot(DateTimeOffset now, TimeZoneInfo zone, TimeOnly time)
    {
        var latest = LatestSlot(now, zone, time);
        return ActionScheduleRules.At(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(latest, zone).DateTime).AddDays(1), time, zone);
    }

    /// <summary>
    ///     Grid of the last <paramref name="count" /> nights (oldest first), up to today if its slot has passed or if it already has a copy,
    ///     otherwise yesterday: a copy that day (local time), "missed" if the host already had one before, otherwise nothing.
    /// </summary>
    public static IReadOnlyList<HostBackupNightDto> Nights(IReadOnlyList<DateTimeOffset> copies, DateTimeOffset now, TimeZoneInfo zone, TimeOnly time,
        int count)
    {
        ArgumentNullException.ThrowIfNull(copies);
        ArgumentNullException.ThrowIfNull(zone);
        var days = copies.Select(c => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(c, zone).DateTime)).ToHashSet();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var last = days.Contains(today) || ActionScheduleRules.At(today, time, zone) <= now ? today : today.AddDays(-1);
        var first = days.Count == 0 ? (DateOnly?)null : days.Min();
        return
        [
            .. Enumerable.Range(0, Math.Max(0, count)).Select(i => last.AddDays(i - Math.Max(0, count) + 1)).Select(day => new HostBackupNightDto
            {
                Date = day,
                State = days.Contains(day) ? HostBackupNightState.Ok : first is { } start && day > start ? HostBackupNightState.Missed : HostBackupNightState.None
            })
        ];
    }

    /// <summary>
    ///     PBS storage for the backup of a host: the datacenter default one if it is of PBS type, otherwise the only PBS storage; null if there
    ///     is none, or several without a default.
    /// </summary>
    public static string? ChooseStorage(string? defaultStorage, IReadOnlyCollection<string> pbsStorages)
    {
        ArgumentNullException.ThrowIfNull(pbsStorages);
        if (defaultStorage is not null && pbsStorages.Contains(defaultStorage, StringComparer.Ordinal))
            return defaultStorage;
        return pbsStorages.Count == 1 ? pbsStorages.First() : null;
    }

    /// <summary>Repository accepted by the script: token, host (name or IPv4), port, datastore.</summary>
    [GeneratedRegex(@"^[A-Za-z0-9._-]+@[A-Za-z0-9._-]+(![A-Za-z0-9._-]+)?@[A-Za-z0-9.-]+:[0-9]{1,5}:[A-Za-z0-9_][A-Za-z0-9._-]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex RepositoryRegex();

    /// <summary>PBS namespace: up to 7 levels of letters, digits, "_" and "-".</summary>
    [GeneratedRegex(@"^[A-Za-z0-9_-]+(/[A-Za-z0-9_-]+){0,6}\z", RegexOptions.CultureInvariant)]
    private static partial Regex NamespaceRegex();

    [GeneratedRegex(@"^[0-3][0-9]-[01][0-9]-[0-2][0-9][0-5][0-9]\z", RegexOptions.CultureInvariant)]
    private static partial Regex StampRegex();

    /// <summary>Backup id accepted by PBS and by the script.</summary>
    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9._-]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex BackupIdRegex();

    [GeneratedRegex("^dc[0-9]+-", RegexOptions.CultureInvariant)]
    private static partial Regex StableIdRegex();

    [GeneratedRegex(@"^[0-9a-f]{2}(:[0-9a-f]{2}){31}\z", RegexOptions.CultureInvariant)]
    private static partial Regex FingerprintRegex();
}
