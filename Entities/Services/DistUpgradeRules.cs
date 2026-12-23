using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>A major version upgrade supported (or not yet): from, to, Debian release names.</summary>
public sealed record DistUpgradeRule(DistUpgradeSystem System, int From, int To, string FromCodename, string ToCodename, bool Available)
{
    public string FromLabel => Label(From, FromCodename);
    public string ToLabel => Label(To, ToCodename);

    private string Label(int major, string codename) => System == DistUpgradeSystem.Debian
        ? string.Create(CultureInfo.InvariantCulture, $"Debian {major} ({codename})")
        : string.Create(CultureInfo.InvariantCulture, $"Proxmox VE {major} ({codename})");
}

/// <summary>An apt repository file read in the VM or on the node: path, kind, addresses and suites.</summary>
public sealed record AptSourceFile(string Path, AptSourceKind Kind, IReadOnlyList<string> Uris, IReadOnlyList<string> Suites)
{
    public string Name => System.IO.Path.GetFileName(Path);

    /// <summary>Third-party repository that wilco can restore for the target version: a file of its own in sources.list.d.</summary>
    public bool CanKeep => Path.StartsWith(DistUpgradeRules.SourcesDir, StringComparison.Ordinal) && DistUpgradeRules.IsRepoName(Name);
}

/// <summary>"dist-check" reading of a VM (or a node): system, free space, held packages, pending ones, failed units, repositories.</summary>
public sealed record DistCheckRead(
    string? Os,
    string? Version,
    string? Codename,
    long? FreeKb,
    long? BootFreeKb,
    IReadOnlyList<string> Held,
    int? Pending,
    int? FailedUnits,
    IReadOnlyList<AptSourceFile> Sources);

/// <summary>
///     Major version upgrade: table of the supported upgrades (Debian 11 → 12 and 12 → 13, Proxmox VE 8 → 9;
///     9 → 10 hidden as long as no wilco version has tried it on a real PVE 10), "dist-check" reading, kind of the repositories,
///     rewriting of the release name (exact mirror of the awk of the node script) and pre-upgrade checks. Everything is pure: nothing is written here.
/// </summary>
public static partial class DistUpgradeRules
{
    /// <summary>
    ///     VM whose reading failed: kept in the dialog, blocked with its reason (never removed without a word, the title and the count
    ///     stay right; it does not start).
    /// </summary>
    public static DistUpgradeStateDto Unreadable(GuestTarget target, string reason)
    {
        ArgumentNullException.ThrowIfNull(target);
        return new DistUpgradeStateDto
        {
            DatacenterId = target.DatacenterId, VmId = target.VmId, Name = string.Create(CultureInfo.InvariantCulture, $"VM {target.VmId}"), Blocked = reason
        };
    }

    /// <summary>Folder of the additional repository files.</summary>
    public const string SourcesDir = "/etc/apt/sources.list.d/";

    /// <summary>Maximum third-party repositories accepted per launch (script bound).</summary>
    public const int KeepMax = 20;

    /// <summary>Pending packages tolerated before the upgrade: none (the system must be up to date, Debian guide).</summary>
    public const int PendingMax = 0;

    /// <summary>Upgrade table: the only source of truth, without screen or setting.</summary>
    public static IReadOnlyList<DistUpgradeRule> Rules { get; } =
    [
        new(DistUpgradeSystem.Debian, 11, 12, "bullseye", "bookworm", true),
        new(DistUpgradeSystem.Debian, 12, 13, "bookworm", "trixie", true),
        new(DistUpgradeSystem.ProxmoxVe, 8, 9, "bookworm", "trixie", true),
        // Hidden: opened by a wilco version tried on a real PVE 10, never by a setting.
        new(DistUpgradeSystem.ProxmoxVe, 9, 10, "trixie", "forky", false)
    ];

    /// <summary>Upgrade available from this major version; null if none (or hidden).</summary>
    public static DistUpgradeRule? Next(DistUpgradeSystem system, int from) =>
        Rules.FirstOrDefault(r => r.System == system && r.From == from && r.Available);

    /// <summary>Upgrade offered to a VM according to its /etc/os-release read by the software reading (ID=debian, VERSION_ID=12); null otherwise.</summary>
    public static DistUpgradeRule? ForGuest(string? osId, string? versionId) =>
        string.Equals(osId, "debian", StringComparison.OrdinalIgnoreCase) && Major(versionId) is { } major ? Next(DistUpgradeSystem.Debian, major) : null;

    /// <summary>Upgrade offered to a node according to its Proxmox VE version ("8.4.1", "pve-manager/8.4.1/…"); null otherwise.</summary>
    public static DistUpgradeRule? ForNode(string? pveVersion) => Major(PveRelease(pveVersion)) is { } major ? Next(DistUpgradeSystem.ProxmoxVe, major) : null;

    /// <summary>"8.4.1" from a read version ("pve-manager/8.4.1/2a5fa54a8503f96d" or "8.4.1"); null if unreadable.</summary>
    public static string? PveRelease(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
            return null;
        var match = PveReleaseRegex().Match(version);
        return match.Success ? match.Groups[1].Value : null;
    }

    /// <summary>The node is on the latest 8 (8.4 or later): prerequisite of the Proxmox guide to move to 9.</summary>
    public static bool IsLatestMinor(string? pveVersion, DistUpgradeRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var release = PveRelease(pveVersion);
        if (release is null || !Version.TryParse(release.Contains('.', StringComparison.Ordinal) ? release : release + ".0", out var parsed))
            return false;
        return parsed.Major == rule.From && parsed >= new Version(rule.From, LatestMinor(rule));
    }

    /// <summary>Latest minor version required before upgrading (8.4 for 8 → 9).</summary>
    public static int LatestMinor(DistUpgradeRule rule) => rule is { System: DistUpgradeSystem.ProxmoxVe, From: 8 } ? 4 : 0;

    /// <summary>Ceph version required before the Proxmox VE upgrade (Squid 19 for PVE 9); null without requirement.</summary>
    public static int? CephMajorRequired(DistUpgradeRule rule) => rule is { System: DistUpgradeSystem.ProxmoxVe, From: 8 } ? 19 : null;

    /// <summary>Major Ceph versions by release name (min_mon_release_name of the monitors).</summary>
    public static int? CephMajor(string? release) => release?.Trim().ToLowerInvariant() switch
    {
        "pacific" => 16,
        "quincy" => 17,
        "reef" => 18,
        "squid" => 19,
        "tentacle" => 20,
        _ => null
    };

    /// <summary>
    ///     Ceph recent enough for the upgrade (Squid 19 for PVE 9) according to the minimum release name of the monitors: true without Ceph installed or
    ///     without requirement; false if Ceph is there but its version unreadable (never a blind "ok").
    /// </summary>
    public static bool CephReady(bool cephInstalled, string? monRelease, DistUpgradeRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (!cephInstalled || CephMajorRequired(rule) is not { } required)
            return true;
        return CephMajor(monRelease) is { } major && major >= required;
    }

    private static int? Major(string? version) =>
        version is not null && MajorRegex().Match(version) is { Success: true } m && int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var v)
            ? v
            : null;

    // ------------------------------------------------------------------ repositories

    /// <summary>Host of a repository address (http, https, tor+, mirror+), in lowercase; null if it is not an address.</summary>
    public static string? Host(string? uri)
    {
        var match = UriHostRegex().Match(uri ?? "");
        return match.Success ? match.Groups[1].Value.ToLowerInvariant() : null;
    }

    /// <summary>Official Debian mirror (debian.org and its subdomains: deb, security, ftp.xx (country mirrors), archive…).</summary>
    public static bool IsDebianHost(string? host) => host is not null && (host == "debian.org" || host.EndsWith(".debian.org", StringComparison.Ordinal));

    /// <summary>Proxmox repository (download.proxmox.com, enterprise.proxmox.com).</summary>
    public static bool IsProxmoxHost(string? host) => host is "download.proxmox.com" or "enterprise.proxmox.com";

    /// <summary>Kind of a file according to its addresses (mirror of the script's "dist_kind").</summary>
    public static AptSourceKind Kind(IEnumerable<string> uris)
    {
        ArgumentNullException.ThrowIfNull(uris);
        bool official = false, proxmox = false, third = false;
        foreach (var host in uris.Select(Host))
        {
            if (IsDebianHost(host))
                official = true;
            else if (IsProxmoxHost(host))
                proxmox = true;
            else
                third = true;
        }

        return third switch
        {
            true when official || proxmox => AptSourceKind.Mixed,
            true => AptSourceKind.ThirdParty,
            false when proxmox => AptSourceKind.Proxmox,
            false when official => AptSourceKind.Official,
            _ => AptSourceKind.Empty
        };
    }

    /// <summary>Repository file name accepted by the script (letters, digits, . _ -, ending with .list or .sources).</summary>
    public static bool IsRepoName(string? name) => name is not null && RepoNameRegex().IsMatch(name);

    /// <summary>
    ///     Release name replaced in a word: "bookworm" → "trixie", "bookworm-updates" → "trixie-updates"; any other word (address,
    ///     signed-by=…bookworm.gpg) unchanged. Mirror of the "sw" function of the script's awk.
    /// </summary>
    public static string SwapWord(string word, string from, string to)
    {
        ArgumentNullException.ThrowIfNull(word);
        if (word == from)
            return to;
        return word.StartsWith(from + "-", StringComparison.Ordinal) ? to + word[from.Length..] : word;
    }

    /// <summary>
    ///     Line rewritten for the target version: only the "deb" / "deb-src" lines (.list) and "Suites:" lines (.sources) change, word by word;
    ///     a changed line is rebuilt with single spaces (like awk), another one is returned as is (comments included).
    /// </summary>
    public static string SwapLine(string line, string from, string to)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (!SwappableLineRegex().IsMatch(line))
            return line;
        var words = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        var swapped = words.Select(w => SwapWord(w, from, to)).ToArray();
        return swapped.SequenceEqual(words, StringComparer.Ordinal) ? line : string.Join(' ', swapped);
    }

    /// <summary>Whole file rewritten (LF lines); identical if there is nothing to change.</summary>
    public static string Swap(string content, string from, string to)
    {
        ArgumentNullException.ThrowIfNull(content);
        return string.Join('\n', content.Split('\n').Select(l => SwapLine(l, from, to)));
    }

    /// <summary>"address suite" proposed for a third-party repository at the target version (one line per address, suites rewritten).</summary>
    public static string Describe(AptSourceFile file, string? from = null, string? to = null)
    {
        ArgumentNullException.ThrowIfNull(file);
        var suites = from is null || to is null ? file.Suites : file.Suites.Select(s => SwapWord(s, from, to)).ToList();
        return $"{string.Join(' ', file.Uris.Distinct(StringComparer.Ordinal))} {string.Join(' ', suites.Distinct(StringComparer.Ordinal))}".Trim();
    }

    /// <summary>Third-party repositories of a reading, each with its proposal for the target version.</summary>
    public static IReadOnlyList<DistRepoDto> ThirdParty(DistCheckRead read, DistUpgradeRule rule)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(rule);
        return
        [
            .. read.Sources.Where(s => s.Kind == AptSourceKind.ThirdParty).Select(s => new DistRepoDto
            {
                Name = s.Name, Path = s.Path, Current = Describe(s), Proposed = Describe(s, rule.FromCodename, rule.ToCodename), CanKeep = s.CanKeep
            })
        ];
    }

    /// <summary>Accepted repositories kept: only names of third-party files that were read, restorable, without duplicate;
    /// null if the request names another one.</summary>
    public static IReadOnlyList<string>? Keep(IReadOnlyList<string> requested, IReadOnlyList<DistRepoDto> repos)
    {
        ArgumentNullException.ThrowIfNull(requested);
        ArgumentNullException.ThrowIfNull(repos);
        var keep = requested.Distinct(StringComparer.Ordinal).ToList();
        if (keep.Count > KeepMax || keep.Any(k => !repos.Any(r => r.CanKeep && r.Name == k)))
            return null;
        return keep;
    }

    // ------------------------------------------------------------------ "dist-check" reading

    /// <summary>
    ///     Reading of "dist-check": "os=debian ver=12 code=bookworm", "free=KB", "boot=KB", "held=package", "pend=n", "failed=n",
    ///     then per file "file=path" followed by its "uri=address [suite]" and "suite=suite". Unknown lines ignored.
    /// </summary>
    public static DistCheckRead ParseCheck(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        string? os = null, version = null, codename = null;
        long? free = null, boot = null;
        int? pending = null, failed = null;
        var held = new List<string>();
        var files = new List<(string Path, List<string> Uris, List<string> Suites)>();
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.StartsWith("os=", StringComparison.Ordinal))
            {
                foreach (var part in line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    var (key, value) = Split(part);
                    switch (key)
                    {
                        case "os": os = Empty(value)?.ToLowerInvariant(); break;
                        case "ver": version = Empty(value); break;
                        case "code": codename = Empty(value); break;
                    }
                }

                continue;
            }

            var (k, v) = Split(line);
            switch (k)
            {
                case "free": free = Long(v); break;
                case "boot": boot = Long(v); break;
                case "pend": pending = (int?)Long(v); break;
                case "failed": failed = (int?)Long(v); break;
                case "held" when v.Length > 0: held.Add(v); break;
                case "file" when v.Length > 0: files.Add((v, [], [])); break;
                case "uri" when files.Count > 0:
                    var words = v.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (words.Length > 0)
                        files[^1].Uris.Add(words[0]);
                    if (words.Length > 1)
                        files[^1].Suites.Add(words[1]);
                    break;
                case "suite" when files.Count > 0 && v.Length > 0: files[^1].Suites.Add(v); break;
            }
        }

        return new DistCheckRead(os, version, codename, free, boot, held, pending, failed,
            [.. files.Select(f => new AptSourceFile(f.Path, Kind(f.Uris), f.Uris, f.Suites))]);

        static (string Key, string Value) Split(string s) => s.IndexOf('=', StringComparison.Ordinal) is var i and > 0 ? (s[..i], s[(i + 1)..].Trim()) : (s, "");
        static string? Empty(string s) => s.Length == 0 ? null : s;
        static long? Long(string s) => long.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
    }

    // ------------------------------------------------------------------ pre-upgrade checks

    /// <summary>
    ///     Checks of a Debian VM before the upgrade, in display order: system, up to date, held packages, space on / and /boot,
    ///     repositories (Proxmox or mixed: blocking; third-party: disabled then offered), snapshot possible. Nothing is written.
    /// </summary>
    public static IReadOnlyList<DistCheckLineDto> GuestChecks(DistCheckRead read, DistUpgradeRule rule, string? snapshotBlocked, long minFreeKb, long minBootKb)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(rule);
        var lines = new List<DistCheckLineDto>();
        var systemOk = read.Os == "debian" && read.Codename == rule.FromCodename;
        lines.Add(Line(Messages.Dist_Check_System, systemOk, systemOk ? rule.FromLabel : F(Messages.Dist_Check_SystemOther, $"{read.Os} {read.Version} {read.Codename}".Trim(), rule.FromLabel)));
        lines.Add(read.Pending switch
        {
            null => Line(Messages.Dist_Check_UpToDate, false, Messages.Dist_Check_Unread),
            <= PendingMax => Line(Messages.Dist_Check_UpToDate, true, Messages.Dist_Check_UpToDateOk),
            var n => Line(Messages.Dist_Check_UpToDate, false, F(Messages.Dist_Check_Pending, n))
        });
        lines.Add(read.Held.Count == 0
            ? Line(Messages.Dist_Check_Held, true, Messages.Dist_Check_HeldNone)
            : Line(Messages.Dist_Check_Held, false, F(Messages.Dist_Check_HeldSome, ObjectList.Block(read.Held.Take(5)))));
        lines.Add(read.FreeKb switch
        {
            null => Line(Messages.Dist_Check_Space, false, Messages.Dist_Check_Unread),
            var kb when kb >= minFreeKb => Line(Messages.Dist_Check_Space, true, F(Messages.Dist_Check_SpaceFree, Gb(kb.Value))),
            var kb => Line(Messages.Dist_Check_Space, false, F(Messages.Dist_Check_SpaceShort, Gb(kb!.Value), Gb(minFreeKb)))
        });
        if (read.BootFreeKb is { } bootKb)
            lines.Add(bootKb >= minBootKb
                ? Line(Messages.Dist_Check_Boot, true, F(Messages.Dist_Check_BootFree, bootKb / 1024))
                : Line(Messages.Dist_Check_Boot, false, F(Messages.Dist_Check_BootShort, bootKb / 1024, minBootKb / 1024)));
        lines.Add(SourcesLine(read, onNode: false));
        lines.Add(snapshotBlocked is null
            ? Line(Messages.Dist_Check_Snapshot, true, Messages.Dist_Check_SnapshotOk)
            : Line(Messages.Dist_Check_Snapshot, false, snapshotBlocked));
        return lines;
    }

    /// <summary>"Repositories" row: blocking if a file mixes Debian and a third party (or, in a VM, names Proxmox); warning if there are third parties.</summary>
    public static DistCheckLineDto SourcesLine(DistCheckRead read, bool onNode)
    {
        ArgumentNullException.ThrowIfNull(read);
        if (read.Sources.Count == 0 || read.Sources.All(s => s.Kind == AptSourceKind.Empty))
            return Line(Messages.Dist_Check_Repos, false, Messages.Dist_Check_ReposNone);
        if (read.Sources.FirstOrDefault(s => s.Kind == AptSourceKind.Mixed) is { } mixed)
            return Line(Messages.Dist_Check_Repos, false, F(Messages.Dist_Check_ReposMixed, mixed.Path));
        if (!onNode && read.Sources.FirstOrDefault(s => s.Kind == AptSourceKind.Proxmox) is { } proxmox)
            return Line(Messages.Dist_Check_Repos, false, F(Messages.Dist_Check_ReposProxmox, proxmox.Path));
        var third = read.Sources.Count(s => s.Kind == AptSourceKind.ThirdParty);
        return third == 0
            ? Line(Messages.Dist_Check_Repos, true, Messages.Dist_Check_ReposOfficial)
            : new DistCheckLineDto { Label = Messages.Dist_Check_Repos, Status = DistCheckStatus.Warning, Detail = F(Messages.Dist_Check_ReposThird, third) };
    }

    /// <summary>First blocking reason ("Check: detail"); null if everything allows launching.</summary>
    public static string? Blocked(IEnumerable<DistCheckLineDto> checks) =>
        checks.FirstOrDefault(c => c.Status == DistCheckStatus.Blocking) is { } line ? Words.Labeled(line.Label, line.Detail ?? "") : null;

    /// <summary>
    ///     Check after the upgrade: system read again on the target version, and no more failed systemd units than before; the reason otherwise.
    /// </summary>
    public static string? AfterCheck(DistCheckRead after, DistUpgradeRule rule, int? failedBefore)
    {
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(rule);
        if (after.Codename != rule.ToCodename)
            return F(Messages.Dist_After_StillOld, $"{after.Os} {after.Version} {after.Codename}".Trim(), rule.ToLabel);
        if (after.FailedUnits is { } now && now > (failedBefore ?? 0))
            return F(Messages.Dist_After_Units, now, failedBefore ?? 0);
        return null;
    }

    // ------------------------------------------------------------------ script arguments

    /// <summary>Argument of "dist-check": the VM number (100 to 999999999).</summary>
    public static string? CheckArgument(int vmId) => vmId is >= 100 and <= 999_999_999 ? vmId.ToString(CultureInfo.InvariantCulture) : null;

    /// <summary>
    ///     Argument of "dist-upgrade": "number:from:to:id[:file,…]"; null if a value is outside what the script accepts (nothing is sent).
    /// </summary>
    public static string? RunArgument(int vmId, DistUpgradeRule rule, string runId, IReadOnlyList<string> keep)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(keep);
        if (CheckArgument(vmId) is not { } vm || !CodenameRegex().IsMatch(rule.FromCodename) || !CodenameRegex().IsMatch(rule.ToCodename)
            || !RunIdRegex().IsMatch(runId) || keep.Count > KeepMax || keep.Any(k => !IsRepoName(k)))
            return null;
        var argument = $"{vm}:{rule.FromCodename}:{rule.ToCodename}:{runId}";
        return keep.Count == 0 ? argument : $"{argument}:{string.Join(',', keep)}";
    }

    /// <summary>Argument of "pve-repos" and "repo-back": "from:to[:file,…]"; null out of bounds.</summary>
    public static string? ReposArgument(DistUpgradeRule rule, IReadOnlyList<string> keep)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(keep);
        if (!CodenameRegex().IsMatch(rule.FromCodename) || !CodenameRegex().IsMatch(rule.ToCodename) || keep.Count > KeepMax || keep.Any(k => !IsRepoName(k)))
            return null;
        var argument = $"{rule.FromCodename}:{rule.ToCodename}";
        return keep.Count == 0 ? argument : $"{argument}:{string.Join(',', keep)}";
    }

    /// <summary>"wilco: repo …" lines of the script output (repositories disabled, restored, refused by apt, left disabled), for the summary.</summary>
    public static IReadOnlyList<string> RepoLines(IEnumerable<string> output) =>
        [.. (output ?? []).Select(l => l.Trim()).Where(l => l.StartsWith("wilco: repo ", StringComparison.Ordinal))];

    /// <summary>
    ///     Summary warning: third-party repositories left disabled (refused by the person, outside sources.list.d) or refused by apt for the
    ///     target version; null if all were restored (or if there were none). The other lines stay in the step output.
    /// </summary>
    public static string? RepoWarning(IEnumerable<string> output)
    {
        var off = RepoLines(output)
            .Where(l => l.StartsWith("wilco: repo left disabled: ", StringComparison.Ordinal) || l.StartsWith("wilco: repo refused by apt: ", StringComparison.Ordinal))
            .Select(l => l[(l.LastIndexOf(": ", StringComparison.Ordinal) + 2)..]).Distinct(StringComparer.Ordinal).ToList();
        return off.Count == 0 ? null : F(Messages.Dist_Repos_Off, ObjectList.Block(off));
    }

    /// <summary>Current script step ("wilco: step=full-upgrade"): the last one read; null otherwise.</summary>
    public static string? Step(IEnumerable<string> output) =>
        (output ?? []).Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("wilco: step=", StringComparison.Ordinal)) is { } line ? line["wilco: step=".Length..] : null;

    /// <summary>Name of the snapshot taken before the upgrade ("avant-trixie-20261112-1530", 40 characters at most, accepted by Proxmox).</summary>
    public static string SnapshotName(DistUpgradeRule rule, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return string.Create(CultureInfo.InvariantCulture, $"avant-{rule.ToCodename}-{now:yyyyMMdd-HHmm}");
    }

    /// <summary>
    ///     Reason for a failed end of "dist-upgrade" according to its code (10-14: refusal, nothing is touched; 20: apt-get update failed,
    ///     repositories put back; 21-22: packages partly changed) and whether the VM may have changed.
    /// </summary>
    public static (string Reason, bool Touched) Failure(int code) => code switch
    {
        10 => (Messages.Dist_Failed_NotFrom, false),
        11 or 12 => (Messages.Dist_Failed_Sources, false),
        13 => (Messages.Dist_Failed_Mixed, false),
        14 => (Messages.Dist_Failed_NoDebian, false),
        20 => (Messages.Dist_Failed_Update, false),
        21 or 22 => (F(Messages.Dist_Failed_Upgrade, code), true),
        _ => (F(Messages.Dist_Failed_Code, code), true)
    };

    private static DistCheckLineDto Line(string label, bool ok, string? detail) =>
        new() { Label = label, Status = ok ? DistCheckStatus.Ok : DistCheckStatus.Blocking, Detail = detail };

    private static string Gb(long kb) => (kb / 1024d / 1024d).ToString("0.#", CultureInfo.CurrentCulture);

    private static string F(string format, params object?[] args) => string.Format(CultureInfo.CurrentCulture, format, args);

    [GeneratedRegex(@"(?<![\d.])(\d{1,2})(?:\.|\z)")]
    private static partial Regex MajorRegex();

    [GeneratedRegex(@"(?:pve-manager/)?(\d{1,2}\.\d{1,2}(?:\.\d{1,3})?)")]
    private static partial Regex PveReleaseRegex();

    [GeneratedRegex(@"^(?:[a-z]+\+)?https?://([A-Za-z0-9.-]+)(?::\d+)?(?:/|\z)")]
    private static partial Regex UriHostRegex();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,80}\.(list|sources)\z")]
    private static partial Regex RepoNameRegex();

    [GeneratedRegex(@"^\s*(deb(-src)?\s|Suites:)")]
    private static partial Regex SwappableLineRegex();

    [GeneratedRegex(@"^[a-z]{3,12}\z")]
    private static partial Regex CodenameRegex();

    [GeneratedRegex(@"^[a-z0-9]{6,16}\z")]
    private static partial Regex RunIdRegex();
}
