using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Validation;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     Pure core of the configuration of a PBS from wilco: jobs (sync, prune, verify), remotes, datastores
///     (existing directory or free disk formatted) and namespaces. Each refusal is stated before anything is sent; the API revalidates
///     everything with these rules.
/// </summary>
public static class PbsConfigRules
{
    public const int MaxJobIdLength = 32;
    public const int MaxCommentLength = 256;
    public const int MaxKeep = 10000;
    public const int MaxOutdatedDays = 3650;
    public const int MaxRateMib = 100000;

    /// <summary>
    ///     True if PBS answers "already exists": two creations of the same job at the same time both pass the reading of the configuration, the
    ///     second one runs into PBS (message in English, to be replaced by <see cref="Messages.PbsConfig_JobExists" />).
    /// </summary>
    public static bool IsJobIdTaken(string? message) => message?.Contains("already exists", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>File systems offered for a formatted disk (ext4 recommended).</summary>
    public static readonly IReadOnlyList<string> Filesystems = ["ext4", "xfs"];

    /// <summary>"Free" usage of a disk according to PBS: only such a disk can be formatted.</summary>
    public const string Unused = "unused";

    // System directories where a datastore has no business being (nor the root).
    private static readonly string[] _SystemRoots =
        ["/bin", "/boot", "/dev", "/etc", "/lib", "/lib64", "/proc", "/root", "/run", "/sbin", "/sys", "/tmp", "/usr", "/var"];

    public static string Type(PbsJobKind kind) => kind switch
    {
        PbsJobKind.Sync => "sync",
        PbsJobKind.Prune => "prune",
        _ => "verify"
    };

    /// <summary>API type ("sync") to job type; null for a type wilco does not create (gc).</summary>
    public static PbsJobKind? Kind(string? type) => type switch
    {
        "sync" => PbsJobKind.Sync,
        "prune" => PbsJobKind.Prune,
        "verify" => PbsJobKind.Verify,
        _ => null
    };

    public static string? Schedule(string? value) =>
        string.IsNullOrWhiteSpace(value) || !RegexPatterns.PbsSchedule().IsMatch(value.Trim()) ? Messages.PbsConfig_Schedule : null;

    public static string? Comment(string? value) =>
        value is not null && (value.Length > MaxCommentLength || value.Any(char.IsControl)) ? Messages.PbsConfig_Comment : null;

    /// <summary>Name of a job, a remote or a datastore: PBS safe identifier, 32 characters at most.</summary>
    public static string? Name(string? value) =>
        string.IsNullOrWhiteSpace(value) || value.Length > MaxJobIdLength || !RegexPatterns.PbsSafeId().IsMatch(value) ? Messages.PbsConfig_Name : null;

    /// <summary>
    ///     Invalid job (null: valid): name, existing or not according to <see cref="PbsJobRequest.Existing" />, datastore and namespace, schedule,
    ///     then depending on the type: known remote and "remove vanished" confirmed by the job name (<see cref="VanishedToConfirm" />), at least
    ///     one "keep" rule, reverification delay.
    /// </summary>
    public static string? JobRefusal(PbsJobRequest request, IReadOnlyCollection<string> stores, IReadOnlyCollection<string> remotes,
        IReadOnlyCollection<PbsJobConfigDto> jobs)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(stores);
        ArgumentNullException.ThrowIfNull(remotes);
        ArgumentNullException.ThrowIfNull(jobs);
        if (!Enum.IsDefined(request.Kind))
            return Messages.PbsConfig_JobKind;
        if (Name(request.Id) is { } name)
            return name;
        var existing = jobs.FirstOrDefault(j => j.Kind == request.Kind && j.Id == request.Id);
        if (request.Existing && existing is null)
            return F(Messages.PbsConfig_JobNotFound, request.Id);
        if (!request.Existing && jobs.Any(j => j.Id == request.Id && j.Kind == request.Kind))
            return F(Messages.PbsConfig_JobExists, request.Id);
        if (!stores.Contains(request.Store))
            return F(Messages.PbsConfig_StoreUnknown, request.Store);
        if ((PbsValidator.Namespace(request.Ns) ?? Schedule(request.Schedule) ?? Comment(request.Comment)) is { } invalid)
            return invalid;
        if (request.MaxDepth is < 0 or > PbsValidator.MaxNamespaceDepth)
            return Messages.PbsConfig_MaxDepth;
        return request.Kind switch
        {
            PbsJobKind.Sync => SyncRefusal(request, remotes, existing),
            PbsJobKind.Prune => Keeps(request).Any(k => k is < 0 or > MaxKeep) || !Keeps(request).Any(k => k > 0) ? Messages.PbsConfig_Keep : null,
            _ => request.OutdatedAfter is < 1 or > MaxOutdatedDays ? Messages.PbsConfig_OutdatedAfter : null
        };
    }

    private static string? SyncRefusal(PbsJobRequest request, IReadOnlyCollection<string> remotes, PbsJobConfigDto? existing)
    {
        if (string.IsNullOrEmpty(request.Remote))
            return remotes.Count == 0 ? Messages.PbsConfig_NoRemote : Messages.PbsConfig_RemoteMissing;
        if (!remotes.Contains(request.Remote))
            return F(Messages.PbsConfig_RemoteUnknown, request.Remote);
        if ((PbsValidator.Datastore(request.RemoteStore) ?? PbsValidator.Namespace(request.RemoteNs)) is { } invalid)
            return invalid;
        if (request.RateIn is < 0 or > MaxRateMib)
            return Messages.PbsConfig_Rate;
        if (VanishedToConfirm(request, existing) && !ConfirmNameRules.Matches(request.Confirm, request.Id))
            return F(Messages.PbsConfig_VanishedConfirm, request.Id);
        return null;
    }

    /// <summary>
    ///     A sync that removes what has disappeared, whose name must be typed: the box was just ticked, or the source or the target changed since (another
    ///     source: every backup it does not have would go). The same job with the same ends is not asked again at each edit.
    /// </summary>
    public static bool VanishedToConfirm(PbsJobRequest request, PbsJobConfigDto? existing)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request is { Kind: PbsJobKind.Sync, RemoveVanished: true }
               && !(existing is { RemoveVanished: true } && existing.MaxDepth == request.MaxDepth && existing.Store == request.Store && existing.Ns == request.Ns
                    && existing.Remote == request.Remote && existing.RemoteStore == request.RemoteStore && existing.RemoteNs == request.RemoteNs);
    }

    private static IEnumerable<int?> Keeps(PbsJobRequest r) => [r.KeepLast, r.KeepHourly, r.KeepDaily, r.KeepWeekly, r.KeepMonthly, r.KeepYearly];

    /// <summary>
    ///     Fields sent to PBS (POST /config/{type} or PUT /config/{type}/{id}): on edit, without the identifier, and what has been
    ///     cleared goes into "delete" (one repeated key per field, as PBS expects).
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, string?>> JobForm(PbsJobRequest request, PbsJobConfigDto? existing)
    {
        ArgumentNullException.ThrowIfNull(request);
        var form = new List<KeyValuePair<string, string?>>();
        var delete = new List<string>();
        void Set(string key, string? value, bool had)
        {
            if (!string.IsNullOrEmpty(value))
                form.Add(new(key, value));
            else if (had)
                delete.Add(key);
        }

        string? Int(int? value) => value is > 0 ? value.Value.ToString(CultureInfo.InvariantCulture) : null;

        if (existing is null)
            form.Add(new("id", request.Id));
        form.Add(new("store", request.Store));
        form.Add(new("schedule", request.Schedule.Trim()));
        Set("ns", request.Ns, existing?.Ns.Length > 0);
        Set("comment", request.Comment?.Trim(), existing?.Comment is { Length: > 0 });
        Set("max-depth", request.MaxDepth?.ToString(CultureInfo.InvariantCulture), existing?.MaxDepth is not null);
        switch (request.Kind)
        {
            case PbsJobKind.Sync:
                form.Add(new("remote", request.Remote));
                form.Add(new("remote-store", request.RemoteStore));
                Set("remote-ns", request.RemoteNs, existing?.RemoteNs.Length > 0);
                form.Add(new("remove-vanished", request.RemoveVanished ? "true" : "false"));
                Set("rate-in", request.RateIn is > 0 ? $"{request.RateIn.Value.ToString(CultureInfo.InvariantCulture)} MiB" : null, existing?.RateIn is not null);
                break;
            case PbsJobKind.Prune:
                Set("keep-last", Int(request.KeepLast), existing?.KeepLast is not null);
                Set("keep-hourly", Int(request.KeepHourly), existing?.KeepHourly is not null);
                Set("keep-daily", Int(request.KeepDaily), existing?.KeepDaily is not null);
                Set("keep-weekly", Int(request.KeepWeekly), existing?.KeepWeekly is not null);
                Set("keep-monthly", Int(request.KeepMonthly), existing?.KeepMonthly is not null);
                Set("keep-yearly", Int(request.KeepYearly), existing?.KeepYearly is not null);
                break;
            default:
                form.Add(new("ignore-verified", request.IgnoreVerified ? "true" : "false"));
                Set("outdated-after", Int(request.OutdatedAfter), existing?.OutdatedAfter is not null);
                break;
        }

        form.AddRange(delete.Select(d => new KeyValuePair<string, string?>("delete", d)));
        return form;
    }

    /// <summary>PBS rate ("10 MiB", "512KiB", bytes alone) in rounded MiB/s; null if empty or unreadable.</summary>
    public static int? RateMib(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || RegexPatterns.PbsRate().Match(value) is not { Success: true } match)
            return null;
        var number = double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        var unit = match.Groups[2].Value.ToUpperInvariant();
        var bytes = number * (unit.Length > 0 ? unit[0] switch
        {
            'K' => unit.Contains('I', StringComparison.Ordinal) ? 1024d : 1000d,
            'M' => unit.Contains('I', StringComparison.Ordinal) ? 1024d * 1024 : 1e6,
            'G' => unit.Contains('I', StringComparison.Ordinal) ? 1024d * 1024 * 1024 : 1e9,
            'T' => unit.Contains('I', StringComparison.Ordinal) ? 1024d * 1024 * 1024 * 1024 : 1e12,
            _ => 1d
        } : 1d);
        return (int)Math.Max(1, Math.Round(bytes / (1024 * 1024)));
    }

    /// <summary>Invalid remote (null: valid): free name, server, port, identity, secret, fingerprint in the right format.</summary>
    public static string? RemoteRefusal(PbsRemoteRequest request, IReadOnlyCollection<PbsRemoteDto> remotes)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(remotes);
        if (Name(request.Name) is { } name)
            return name;
        if (remotes.Any(r => r.Name == request.Name))
            return F(Messages.PbsConfig_RemoteExists, request.Name);
        if (StorageAddRules.Server(request.Host) is { } host)
            return host;
        if (request.Port is < 1 or > 65535)
            return Messages.PbsConfig_Port;
        if (string.IsNullOrWhiteSpace(request.AuthId) || !RegexPatterns.PbsAuthId().IsMatch(request.AuthId.Trim()))
            return Messages.PbsConfig_AuthId;
        if (string.IsNullOrEmpty(request.Password) || request.Password.Length > 1024 || request.Password.Any(char.IsControl))
            return Messages.PbsConfig_Password;
        if (!string.IsNullOrWhiteSpace(request.Fingerprint) && !RegexPatterns.PbsFingerprint().IsMatch(request.Fingerprint.Trim()))
            return Messages.PbsConfig_Fingerprint;
        return Comment(request.Comment);
    }

    public static IReadOnlyList<KeyValuePair<string, string?>> RemoteForm(PbsRemoteRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var form = new List<KeyValuePair<string, string?>>
        {
            new("name", request.Name), new("host", request.Host.Trim()), new("auth-id", request.AuthId.Trim()), new("password", request.Password)
        };
        if (request.Port is { } port)
            form.Add(new("port", port.ToString(CultureInfo.InvariantCulture)));
        if (!string.IsNullOrWhiteSpace(request.Fingerprint))
            form.Add(new("fingerprint", request.Fingerprint.Trim().ToLowerInvariant()));
        if (!string.IsNullOrWhiteSpace(request.Comment))
            form.Add(new("comment", request.Comment.Trim()));
        return form;
    }

    /// <summary>Removing a remote: refused as long as a sync job uses it (it would fail every night).</summary>
    public static string? RemoteDeleteRefusal(string name, IReadOnlyCollection<PbsRemoteDto> remotes, IReadOnlyCollection<PbsJobConfigDto> jobs)
    {
        ArgumentNullException.ThrowIfNull(remotes);
        ArgumentNullException.ThrowIfNull(jobs);
        if (remotes.All(r => r.Name != name))
            return F(Messages.PbsConfig_RemoteNotFound, name);
        var users = jobs.Where(j => j.Kind == PbsJobKind.Sync && j.Remote == name).Select(j => j.Id).ToList();
        return users.Count > 0 ? F(Messages.PbsConfig_RemoteInUse, name, ObjectList.Block(users)) : null;
    }

    /// <summary>
    ///     Disk to format (action with no return): refused if it does not exist, if PBS does not call it "free" (mounted, LVM, ZFS, file system,
    ///     partitions), if it carries a partition or a datastore, or if its name has not been retyped.
    /// </summary>
    public static string? DiskRefusal(PbsDiskDto? disk, string wanted, string? confirm)
    {
        if (disk is null)
            return F(Messages.PbsConfig_DiskNotFound, wanted);
        if (!string.Equals(disk.Used, Unused, StringComparison.OrdinalIgnoreCase))
            return F(Messages.PbsConfig_DiskInUse, disk.Name, string.IsNullOrEmpty(disk.Used) ? "?" : disk.Used);
        if (disk.Partitions.Count > 0)
            return F(Messages.PbsConfig_DiskPartitions, disk.Name);
        if (disk.Datastore is { Length: > 0 } store)
            return F(Messages.PbsConfig_DiskInUse, disk.Name, store);
        return ConfirmNameRules.Matches(confirm, disk.Name) ? null : F(Messages.PbsConfig_DiskConfirm, disk.Name);
    }

    /// <summary>Directory of a datastore: safe absolute path, outside the system directories and not the root.</summary>
    public static string? PathRefusal(string? path)
    {
        var clean = path?.Trim().TrimEnd('/') ?? "";
        if (!RegexPatterns.PbsPath().IsMatch(clean))
            return Messages.PbsConfig_Path;
        if (clean.Split('/').Any(p => p is "." or ".."))
            return Messages.PbsConfig_Path;
        return _SystemRoots.Any(r => clean == r || clean.StartsWith(r + "/", StringComparison.Ordinal)) ? F(Messages.PbsConfig_PathSystem, clean) : null;
    }

    /// <summary>
    ///     Invalid new datastore (null: valid): free name, comment, cleanup, then disk (free, known file system, name retyped)
    ///     or directory (safe, neither inside nor above another datastore).
    /// </summary>
    public static string? DatastoreRefusal(PbsDatastoreRequest request, IReadOnlyCollection<PbsDatastoreConfigDto> datastores, IReadOnlyCollection<PbsDiskDto> disks)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(datastores);
        ArgumentNullException.ThrowIfNull(disks);
        if (Name(request.Name) is { } name)
            return name;
        if (datastores.Any(d => string.Equals(d.Name, request.Name, StringComparison.Ordinal)))
            return F(Messages.PbsConfig_DatastoreExists, request.Name);
        if (Comment(request.Comment) is { } comment)
            return comment;
        if (!string.IsNullOrWhiteSpace(request.GcSchedule) && Schedule(request.GcSchedule) is { } schedule)
            return schedule;
        switch (request.Source)
        {
            case PbsDatastoreSource.Disk:
                if (!Filesystems.Contains(request.Filesystem))
                    return Messages.PbsConfig_Filesystem;
                if (datastores.Any(d => d.Path == MountPoint(request.Name)))
                    return F(Messages.PbsConfig_PathUsed, MountPoint(request.Name), datastores.First(d => d.Path == MountPoint(request.Name)).Name);
                var disk = disks.FirstOrDefault(d => d.Name == request.Disk);
                // The name shown is now that of another disk (server restarted, disk replaced).
                if (disk is not null && !string.IsNullOrEmpty(request.DiskSerial) && !string.Equals(disk.Serial, request.DiskSerial, StringComparison.Ordinal))
                    return F(Messages.PbsConfig_DiskChanged, disk.Name);
                return DiskRefusal(disk, request.Disk ?? "", request.Confirm);
            case PbsDatastoreSource.Directory:
                if (PathRefusal(request.Path) is { } path)
                    return path;
                var wanted = request.Path!.Trim().TrimEnd('/');
                var clash = datastores.FirstOrDefault(d => Nested(d.Path.TrimEnd('/'), wanted) || Nested(wanted, d.Path.TrimEnd('/')));
                return clash is null ? null : F(Messages.PbsConfig_PathUsed, wanted, clash.Name);
            default:
                return Messages.PbsConfig_Source;
        }
    }

    /// <summary>Directory where PBS mounts a disk formatted for a datastore.</summary>
    public static string MountPoint(string name) => $"/mnt/datastore/{name}";

    private static bool Nested(string parent, string child) => child == parent || child.StartsWith(parent + "/", StringComparison.Ordinal);

    // A disk whose name ends with a digit (nvme0n1, md1) names its partitions "p" then digits (nvme0n1p2): nvme0n10 is another disk;
    // otherwise (sdb) the partitions are digits alone (sdb1).
    private static bool IsPartitionOf(string disk, string device)
    {
        if (!device.StartsWith(disk, StringComparison.Ordinal) || device.Length == disk.Length)
            return false;
        var suffix = device.AsSpan(disk.Length);
        if (disk.Length > 0 && char.IsDigit(disk[^1]))
            suffix = suffix[0] == 'p' ? suffix[1..] : [];
        return suffix.Length > 0 && suffix.IndexOfAnyExceptInRange('0', '9') < 0;
    }

    /// <summary>Datastore carried by a disk: the mount (GET disks/directory) whose device is this disk or one of its partitions.</summary>
    public static string? DatastoreOn(string devPath, IEnumerable<(string Device, string Path)> mounts, IEnumerable<PbsDatastoreConfigDto> datastores)
    {
        ArgumentNullException.ThrowIfNull(mounts);
        ArgumentNullException.ThrowIfNull(datastores);
        var paths = mounts.Where(m => m.Device == devPath || IsPartitionOf(devPath, m.Device)).Select(m => m.Path.TrimEnd('/')).ToList();
        return datastores.FirstOrDefault(d => paths.Contains(d.Path.TrimEnd('/')))?.Name;
    }

    /// <summary>The root then each namespace, in tree order: segment by segment, so a parent is followed by all its children ("client", "client/prod", then "client-old").</summary>
    public static IReadOnlyList<string> NamespaceTree(IEnumerable<string> namespaces)
    {
        ArgumentNullException.ThrowIfNull(namespaces);
        return [.. namespaces.Prepend("").Distinct(StringComparer.Ordinal).OrderBy(ns => ns.Split('/', StringSplitOptions.RemoveEmptyEntries), SegmentComparer.Instance)];
    }

    private sealed class SegmentComparer : IComparer<string[]>
    {
        public static SegmentComparer Instance { get; } = new();

        public int Compare(string[]? x, string[]? y)
        {
            x ??= [];
            y ??= [];
            for (var i = 0; i < Math.Min(x.Length, y.Length); i++)
            {
                if (string.CompareOrdinal(x[i], y[i]) is var order and not 0)
                    return order;
            }

            return x.Length.CompareTo(y.Length);
        }
    }

    /// <summary>Invalid new namespace (null: valid): safe name, valid parent, 7 levels at most, not already there.</summary>
    public static string? NamespaceRefusal(PbsNamespaceRequest request, IReadOnlyCollection<string> existing)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(existing);
        if (string.IsNullOrWhiteSpace(request.Name) || !RegexPatterns.PbsSafeId().IsMatch(request.Name))
            return Messages.Pbs_Validation_Namespace;
        if (PbsValidator.Namespace(request.Parent) is { } parent)
            return parent;
        if (request.Parent.Length > 0 && !existing.Contains(request.Parent))
            return F(Messages.PbsConfig_NamespaceParent, request.Parent);
        var full = Full(request);
        if (full.Split('/').Length > PbsValidator.MaxNamespaceDepth)
            return Messages.Pbs_Validation_Namespace;
        return existing.Contains(full) ? F(Messages.PbsConfig_NamespaceExists, full) : null;
    }

    /// <summary>"clients/lima": the parent and the name.</summary>
    public static string Full(PbsNamespaceRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.Parent.Length == 0 ? request.Name : $"{request.Parent}/{request.Name}";
    }

    /// <summary>Retention of a prune job not yet saved (preview).</summary>
    public static PbsRetention Retention(PbsPrunePreviewRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new PbsRetention
        {
            Store = request.Store, Ns = request.Ns.Trim('/'), MaxDepth = request.MaxDepth, KeepLast = request.KeepLast, KeepHourly = request.KeepHourly,
            KeepDaily = request.KeepDaily, KeepWeekly = request.KeepWeekly, KeepMonthly = request.KeepMonthly, KeepYearly = request.KeepYearly
        };
    }
}
