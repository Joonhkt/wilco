using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Pure core of the "VMs not covered" block of a datacenter's backups and of a VM page: VMs (except
///     templates) that no active scheduled backup takes, backups that can take them in, and the request that adds them (the
///     rest of the backup unchanged).
/// </summary>
public static partial class BackupCoverageRules
{
    /// <summary>Active scheduled backup that takes this VM: its node (if it has one), then all (except excluded), its list or its pool.</summary>
    public static bool Covers(BackupJobDto job, GuestSummary guest)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(guest);
        if (!job.Enabled || (job.Node is { Length: > 0 } node && node != guest.Node))
            return false;
        return job.Selection switch
        {
            BackupSelection.All => !job.Excluded.Contains(guest.VmId),
            BackupSelection.Pool => job.Pool is { Length: > 0 } pool && guest.Pool == pool,
            _ => job.VmIds.Contains(guest.VmId)
        };
    }

    /// <summary>
    ///     Prefixes left out of coverage (Settings › Coverage: excluded prefixes, "test-, tmp-"): separated by commas,
    ///     semicolons or spaces, no duplicates; empty: none.
    /// </summary>
    public static IReadOnlyList<string> ParsePrefixes(string? setting) =>
        [.. (setting ?? "").Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>
    ///     Names by which the VM of a declared PBS server is recognized: the server name, and the host name of its address (full and
    ///     its first word: "https://pbs1.example.local:8007" → pbs1.example.local, pbs1); an IP address gives none.
    /// </summary>
    public static IReadOnlyList<string> PbsGuestNames(IEnumerable<(string Name, string? Url)> servers)
    {
        ArgumentNullException.ThrowIfNull(servers);
        var names = new List<string>();
        foreach (var (name, url) in servers)
        {
            names.Add(name);
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.HostNameType == UriHostNameType.Dns && uri.Host.Length > 0)
                names.AddRange([uri.Host, uri.Host.Split('.')[0]]);
        }

        return [.. names.Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>VM left out of coverage (test VM): its name starts with one of the configured prefixes, case does not matter.</summary>
    public static bool IsSkipped(GuestSummary guest, IReadOnlyList<string>? skippedPrefixes) => SkippingPrefix(guest, skippedPrefixes) is not null;

    /// <summary>Configured prefix that the VM name starts with (the first one); null if none.</summary>
    public static string? SkippingPrefix(GuestSummary guest, IReadOnlyList<string>? skippedPrefixes)
    {
        ArgumentNullException.ThrowIfNull(guest);
        return skippedPrefixes?.FirstOrDefault(p => guest.Name.StartsWith(p, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Uncovered VM ticked by default for adding: all, except those left out by their name (<see cref="IsSkipped" />).</summary>
    public static bool Preselected(GuestSummary guest, IReadOnlyList<string>? skippedPrefixes = null) => !IsSkipped(guest, skippedPrefixes);

    /// <summary>
    ///     VMs that their page reports as "not covered" (<see cref="GuestPlan.Alarm" />), by name: the same rule for the datacenter block;
    ///     no template, PBS, or test, tagged or stopped VM.
    /// </summary>
    public static IReadOnlyList<GuestSummary> Uncovered(IEnumerable<GuestSummary> guests, IReadOnlyList<BackupJobDto> jobs, IReadOnlyList<string>? pbsNames = null,
        IReadOnlyList<string>? skippedPrefixes = null)
    {
        ArgumentNullException.ThrowIfNull(guests);
        ArgumentNullException.ThrowIfNull(jobs);
        return [.. guests.Where(g => ForGuest(g, jobs, pbsNames, skippedPrefixes).Alarm).OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>
    ///     Backup that takes in the uncovered VMs in one click: an active backup on all nodes, by VM list (the longest one)
    ///     or "all except" (the exclusion is removed); null if there is none (a pool is not extended from here).
    /// </summary>
    public static BackupJobDto? Target(IReadOnlyList<BackupJobDto> jobs) => Candidates(jobs) is [var first, ..] ? first : null;

    /// <summary>
    ///     Scheduled backups that can take in uncovered VMs (choices of the "Add to" window): active, on all
    ///     nodes, by list or "all except" (a pool is not extended from here); the one from <see cref="Target" /> first, ticked by default.
    /// </summary>
    public static IReadOnlyList<BackupJobDto> Candidates(IReadOnlyList<BackupJobDto> jobs)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        return
        [
            .. jobs.Where(j => j.Enabled && string.IsNullOrEmpty(j.Node) && j.Selection != BackupSelection.Pool)
                .OrderBy(j => j.Selection == BackupSelection.VmIds ? 0 : 1).ThenByDescending(j => j.VmIds.Count)
        ];
    }

    /// <summary>
    ///     What a VM page says about its scheduled backups (Backups tab, its badge, the header); the VM that bears the name
    ///     of a declared PBS server (<paramref name="pbsNames" />) is the PBS itself, the one left out by its name
    ///     (<paramref name="skippedPrefixes" />) a test VM: gray, no alarm.
    /// </summary>
    public static GuestPlan ForGuest(GuestSummary guest, IReadOnlyList<BackupJobDto> jobs, IReadOnlyList<string>? pbsNames = null,
        IReadOnlyList<string>? skippedPrefixes = null)
    {
        ArgumentNullException.ThrowIfNull(guest);
        ArgumentNullException.ThrowIfNull(jobs);
        var covering = jobs.Where(j => Covers(j, guest)).ToList();
        var disabled = jobs.Where(j => !j.Enabled && Covers(j with { Enabled = true }, guest)).ToList();
        var state = guest.IsTemplate ? GuestPlanState.Template
            : covering.Count > 0 ? GuestPlanState.Covered
            : pbsNames?.Contains(guest.Name, StringComparer.OrdinalIgnoreCase) == true ? GuestPlanState.Pbs
            : IsSkipped(guest, skippedPrefixes) ? GuestPlanState.TestVm
            : BackupPolicy.ExcludingTag(guest) is not null ? GuestPlanState.Excluded
            : !guest.IsRunning ? GuestPlanState.Stopped
            : GuestPlanState.Uncovered;
        return new GuestPlan(state, covering, disabled, state is GuestPlanState.Template or GuestPlanState.Covered ? [] : Candidates(jobs));
    }

    /// <summary>VMs that a scheduled backup takes (or would take, once enabled), by name.</summary>
    public static IReadOnlyList<GuestSummary> Taken(BackupJobDto job, IEnumerable<GuestSummary> guests)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(guests);
        var on = job with { Enabled = true };
        return [.. guests.Where(g => Covers(on, g)).OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>The backup as is, enabled ("Enable" on a VM page): it takes all its VMs again.</summary>
    public static BackupJobRequest Activated(BackupJobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return WithGuests(job with { Enabled = true }, []) with { Digest = BackupJobRules.Digest(job) };
    }

    /// <summary>
    ///     Right missing from the token when Proxmox refuses the read ("Permission check failed (/, Sys.Audit)"): path and privilege; null
    ///     for another error (shown as is).
    /// </summary>
    public static (string Path, string Privilege)? MissingPrivilege(string? error)
    {
        var match = PermissionFailed().Match(error ?? "");
        return match.Success ? (match.Groups["path"].Value.Trim(), match.Groups["privilege"].Value.Trim()) : null;
    }

    /// <summary>
    ///     VMs to offer in "Add to" a scheduled backup, at the end of a creation, a clone or a move: in no
    ///     active scheduled backup, not a template, a PBS, a test VM or tagged as not backed up (stopped ones included: they have just arrived);
    ///     none without a backup that can take them in (<see cref="Candidates" />).
    /// </summary>
    public static IReadOnlyList<GuestSummary> ToOffer(IEnumerable<GuestSummary> guests, IReadOnlyList<BackupJobDto> jobs, IReadOnlyList<string>? pbsNames = null,
        IReadOnlyList<string>? skippedPrefixes = null)
    {
        ArgumentNullException.ThrowIfNull(guests);
        ArgumentNullException.ThrowIfNull(jobs);
        return Candidates(jobs).Count == 0
            ? []
            : [.. guests.Where(g => ForGuest(g, jobs, pbsNames, skippedPrefixes).State is GuestPlanState.Uncovered or GuestPlanState.Stopped)];
    }

    /// <summary>
    ///     VM created by a job that finished without failure (New VM, clone, LXC, script): its datacenter and number, read from the origin address
    ///     ("/datacenters/{dc}/vms/{number}", the page of the future VM); null for another job.
    /// </summary>
    public static (string DatacenterId, int VmId)? CreatedBy(JobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (job.Tool is not (ToolIds.NewVm or ToolIds.Clone or ToolIds.NewLxc or ToolIds.HelperScript) || job.State is not (JobState.Ok or JobState.Warning)
                                                                                      || CreatedOrigin().Match(job.Origin ?? "") is not { Success: true } match)
            return null;
        return int.TryParse(match.Groups["id"].ValueSpan, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id) && id > 0
            ? (Uri.UnescapeDataString(match.Groups["dc"].Value), id)
            : null;
    }

    [GeneratedRegex(@"^/datacenters/(?<dc>[^/?#]+)/vms/(?<id>\d+)$", RegexOptions.CultureInvariant)]
    private static partial Regex CreatedOrigin();

    [GeneratedRegex(@"Permission check failed \((?<path>[^,()]+),\s*(?<privilege>[^()]+)\)")]
    private static partial Regex PermissionFailed();

    /// <summary>The backup as is, with these VMs added (appended to the list, or removed from the exclusions).</summary>
    public static BackupJobRequest WithGuests(BackupJobDto job, IEnumerable<int> vmIds)
    {
        ArgumentNullException.ThrowIfNull(job);
        var added = vmIds.ToHashSet();
        return new BackupJobRequest
        {
            // Mode and compression missing: left missing, those of the node (vzdump.conf) keep applying.
            Id = job.Id, Enabled = job.Enabled, Schedule = job.Schedule ?? "", Storage = job.Storage ?? "", Mode = job.Mode ?? "",
            Compress = job.Compress ?? "", Selection = job.Selection,
            VmIds = job.Selection == BackupSelection.VmIds ? [.. job.VmIds.Concat(added).Distinct().Order()] : job.VmIds,
            Excluded = job.Selection == BackupSelection.All ? [.. job.Excluded.Where(id => !added.Contains(id))] : job.Excluded,
            Pool = job.Pool, Node = job.Node, KeepLast = job.KeepLast, KeepDaily = job.KeepDaily, KeepWeekly = job.KeepWeekly,
            KeepMonthly = job.KeepMonthly, NotesTemplate = job.NotesTemplate, Comment = job.Comment,
            // Fleecing kept: when missing from the request, Proxmox removed it ("delete=fleecing").
            FleecingStorage = job.FleecingStorage,
            Digest = BackupJobRules.Digest(job)
        };
    }
}

/// <summary>Where a VM stands with the scheduled backups of its datacenter.</summary>
public enum GuestPlanState
{
    /// <summary>At least one active scheduled backup takes it.</summary>
    Covered,

    /// <summary>No active one takes it although one is expected: reported in orange (tab, header), with "Add to".</summary>
    Uncovered,

    /// <summary>Template: no backup is expected.</summary>
    Template,

    /// <summary>The PBS itself (name of a declared PBS server): it keeps the backups, none is expected of it.</summary>
    Pbs,

    /// <summary>Test VM, left out by the start of its name (Settings › Coverage: excluded prefixes): neither reported nor ticked by default.</summary>
    TestVm,

    /// <summary>Tagged "nobackup" or "labo": deliberately not backed up.</summary>
    Excluded,

    /// <summary>Stopped, in none: gray, no alarm.</summary>
    Stopped
}

/// <summary>
///     Scheduled backups of a VM: those that take it, the disabled ones that would take it ("Enable"), and those that can
///     take it in ("Add to", the first one ticked by default).
/// </summary>
public sealed record GuestPlan(GuestPlanState State, IReadOnlyList<BackupJobDto> Covering, IReadOnlyList<BackupJobDto> Disabled,
    IReadOnlyList<BackupJobDto> Candidates)
{
    /// <summary>Orange signal ("not covered" badge, "Not in a scheduled backup" in the header).</summary>
    public bool Alarm => State == GuestPlanState.Uncovered;
}
