using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>A VM read by "pkg-pending": tool, pending updates (packages), including security ones, reboot needed.</summary>
public sealed record PackagePendingRead(int VmId, string? Tool, IReadOnlyList<string> Packages, int Security, bool RebootRequired, string? RebootReason, bool Failed)
{
    /// <summary>Windows VM: offered updates, winget, group policy; null for Linux.</summary>
    public WindowsPendingRead? Windows { get; init; }
}

/// <summary>End of an update read by "pkg-status": apt or dnf code, reboot needed and what requires it.</summary>
public sealed record PackageRunEnd(int Code, bool RebootRequired, string? RebootReason)
{
    /// <summary>The script could not read it (neither needs-restarting, nor dnf, nor the rpm kernels): never "no", the answer is "unknown".</summary>
    public bool RebootUnknown { get; init; }
}

/// <summary>One reading of "pkg-status": the new output lines, the line to resume from, the end if there is one.</summary>
public sealed record PackageRunChunk(IReadOnlyList<string> Output, int Position, PackageRunEnd? End);

/// <summary>Progress read in the output: packages done out of the announced total (null as long as apt or dnf has not said it).</summary>
public sealed record PackageRunProgress(int Done, int? Total);

/// <summary>
///     Package updates in VMs: pure core, tested. Arguments of the "pkg-update", "pkg-status" and "pkg-pending" commands of the SSH
///     key script, reading of their responses, progress and summary taken from the apt and dnf output, name of the snapshot taken
///     before, reason that excludes a VM.
/// </summary>
public static partial class PackageUpdateRules
{
    /// <summary>Prefix of the snapshot taken before ("avant-maj-2210-2031", "avant-openssl-2210-2033").</summary>
    public const string SnapshotPrefix = "avant-";

    /// <summary>Identifier of an update in the VM (log /var/log/wilco-paquets-&lt;id&gt;.log): 12 hexadecimal characters.</summary>
    public static string RunId(Guid guid) => guid.ToString("N")[..12];

    /// <summary>Package name accepted by the script (Debian and rpm: letters, digits, + . _ -).</summary>
    public static bool IsPackageName(string? name) => name is not null && PackageNameRegex().IsMatch(name);

    /// <summary>Mode word sent to the script.</summary>
    public static string Wire(PackageUpdateMode mode) => mode switch
    {
        PackageUpdateMode.Security => "security",
        PackageUpdateMode.Package => "pkg",
        _ => "all"
    };

    /// <summary>
    ///     "pkg-update" argument (n:mode:id[:package,…]); null if it would be refused: number out of bounds, unreadable id, package with a
    ///     refused name, no or too many packages in "one package" mode, packages in another mode.
    /// </summary>
    public static string? UpdateArgument(int vmId, PackageUpdateMode mode, string runId, IReadOnlyList<string> packages)
    {
        ArgumentNullException.ThrowIfNull(packages);
        if (vmId is < 100 or > 999_999_999 || !RunIdRegex().IsMatch(runId ?? ""))
            return null;
        var names = packages.Distinct(StringComparer.Ordinal).ToList();
        if ((mode == PackageUpdateMode.Package) != (names.Count > 0) || names.Count > NodeSshRules.PackagesMax || !names.All(IsPackageName))
            return null;
        var argument = string.Create(CultureInfo.InvariantCulture, $"{vmId}:{Wire(mode)}:{runId}");
        return names.Count == 0 ? argument : $"{argument}:{string.Join(',', names)}";
    }

    /// <summary>"pkg-status" argument (n:id:line); null if it would be refused.</summary>
    public static string? StatusArgument(int vmId, string runId, int line) =>
        vmId is < 100 or > 999_999_999 || line < 0 || !RunIdRegex().IsMatch(runId ?? "") ? null
            : string.Create(CultureInfo.InvariantCulture, $"{vmId}:{runId}:{line}");

    /// <summary>
    ///     Snapshot taken before: "avant-maj-DDMM-HHMMSS" (Linux, Windows or both: a single name), or "avant-&lt;package&gt;-DDMM-HHMMSS"
    ///     in "one package" mode (characters refused by Proxmox replaced with "-", 40 characters at most).
    ///     Seconds included: two updates of the same VM in the same minute no longer collide with the name already taken.
    /// </summary>
    public static string SnapshotName(PackageUpdateMode mode, string? package, DateTimeOffset localNow) =>
        SnapshotPattern(mode, package, localNow.ToString("ddMM-HHmmss", CultureInfo.InvariantCulture));

    /// <summary>
    ///     Snapshot name with a given timestamp: the window shows the pattern ("avant-maj-DDMM-HHMMSS"), the real name is taken at launch
    ///     (the announced time may differ by a few seconds). <paramref name="stamp" /> is 11 characters like "ddMM-HHmmss".
    /// </summary>
    public static string SnapshotPattern(PackageUpdateMode mode, string? package, string stamp)
    {
        ArgumentNullException.ThrowIfNull(stamp);
        var what = mode == PackageUpdateMode.Package && !string.IsNullOrWhiteSpace(package)
            ? SnapshotCharRegex().Replace(package.Trim().ToLowerInvariant(), "-").Trim('-')
            : "maj";
        if (what.Length == 0)
            what = "maj";
        var max = 40 - SnapshotPrefix.Length - stamp.Length - 1;
        return $"{SnapshotPrefix}{(what.Length > max ? what[..max].TrimEnd('-') : what)}-{stamp}";
    }

    /// <summary>Response of "pkg-update": the tool ("apt", "dnf") if the update did start, otherwise null.</summary>
    public static string? Started(string output)
    {
        var lines = Lines(output);
        if (!lines.Any(l => l.StartsWith("started=", StringComparison.Ordinal)))
            return null;
        return lines.FirstOrDefault(l => l.StartsWith("tool=", StringComparison.Ordinal))?[5..] ?? "apt";
    }

    /// <summary>Response of "pkg-status": "out=" lines (without the prefix), "pos=", "end=code reboot why".</summary>
    public static PackageRunChunk ParseStatus(string output, int from)
    {
        var lines = Lines(output);
        var outLines = new List<string>();
        var position = from;
        PackageRunEnd? end = null;
        foreach (var line in lines)
        {
            if (line.StartsWith("out=", StringComparison.Ordinal))
                outLines.Add(line[4..]);
            else if (line.StartsWith("pos=", StringComparison.Ordinal) && int.TryParse(line[4..], NumberStyles.None, CultureInfo.InvariantCulture, out var pos))
                position = Math.Max(from, pos);
            else if (line.StartsWith("end=", StringComparison.Ordinal))
                end = ParseEnd(line[4..]);
        }

        return new PackageRunChunk(outLines, position, end);
    }

    /// <summary>"0 1 linux-image-5.4.0-218-generic libssl1.1": code, reboot needed (1, 0 or ? if unknown), what requires it.</summary>
    public static PackageRunEnd ParseEnd(string value)
    {
        var parts = (value ?? "").Trim().Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        var code = parts.Length > 0 && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var c) ? c : 1;
        var reboot = parts.Length > 1 && parts[1] == "1";
        var why = parts.Length > 2 ? RebootReason(parts[2]) : null;
        return new PackageRunEnd(code, reboot, reboot ? why : null) { RebootUnknown = parts.Length > 1 && parts[1] == "?" };
    }

    /// <summary>
    ///     What requires the reboot (/var/run/reboot-required.pkgs): the packages, the kernel first ("kernel linux-image-5.4.0-218,
    ///     libssl1.1"); null if nothing is said.
    /// </summary>
    public static string? RebootReason(string? packages)
    {
        var names = (packages ?? "").Split([' ', ',', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal).ToList();
        if (names.Count == 0)
            return null;
        var kernel = names.Where(n => n.StartsWith("linux-image", StringComparison.Ordinal) || n.StartsWith("kernel", StringComparison.Ordinal)).ToList();
        var rest = names.Except(kernel, StringComparer.Ordinal).ToList();
        var parts = kernel.Select(k => string.Format(CultureInfo.CurrentCulture, Messages.Packages_RebootKernel, KernelName(k))).Concat(rest).ToList();
        return string.Join(", ", parts);
    }

    private static string KernelName(string package) => KernelSuffixRegex().Replace(package, "");

    /// <summary>
    ///     Response of "pkg-pending": per VM ("guest=" … "guest-end="), the tool, the pending packages ("pend=name/suite…" from apt,
    ///     "pend=name.arch version" from dnf), the security ones (apt *-security suite, dnf "psec="), the reboot needed; a VM without
    ///     tool or package, with "exit=", has failed (Windows, agent absent). A VM's output comes from it: a VM that writes "guest=" can
    ///     only talk about a requested VM (<paramref name="asked" />), and only the first block of a VM counts.
    /// </summary>
    public static IReadOnlyList<PackagePendingRead> ParsePending(string output, IReadOnlyCollection<int>? asked = null)
    {
        var result = new List<PackagePendingRead>();
        var seen = new HashSet<int>();
        int? vm = null;
        string? tool = null;
        string? rebootWhy = null;
        var reboot = false;
        var failed = false;
        var packages = new List<string>();
        var security = new HashSet<string>(StringComparer.Ordinal);
        var dnfSecurity = new HashSet<string>(StringComparer.Ordinal);
        var raw = new List<string>();

        // Every line of the VM is kept (read later for Windows); those specific to Windows go no further.
        bool Windows(string line)
        {
            raw.Add(line);
            return line.StartsWith("wu", StringComparison.Ordinal) || line.StartsWith("wg=", StringComparison.Ordinal) || line.StartsWith("winget=", StringComparison.Ordinal);
        }

        void Flush()
        {
            if (vm is { } id)
            {
                if (ParseWindows(raw) is { } windows)
                {
                    // Windows: pending = what "All" installs (without drivers or upgrades), security = Security and Critical.
                    var normal = windows.Updates.Where(u => u.Kind == WindowsUpdateKind.Normal).ToList();
                    result.Add(new PackagePendingRead(id, "windows", [.. normal.Select(u => u.Kb ?? u.Id)], windows.Updates.Count(u => u.Security), reboot, rebootWhy,
                        failed && windows.Updates.Count == 0 && windows.Error is null && windows.Gpo is null) { Windows = windows });
                }
                else
                {
                    var names = packages.Distinct(StringComparer.Ordinal).ToList();
                    var secure = tool == "dnf" ? names.Count(n => dnfSecurity.Contains(n)) : names.Count(security.Contains);
                    result.Add(new PackagePendingRead(id, tool, names, secure, reboot, rebootWhy, failed && tool is null));
                }
            }

            (vm, tool, rebootWhy, reboot, failed) = (null, null, null, false, false);
            raw.Clear();
            packages.Clear();
            security.Clear();
            dnfSecurity.Clear();
        }

        foreach (var line in Lines(output))
        {
            if (line.StartsWith("guest=", StringComparison.Ordinal))
            {
                Flush();
                vm = int.TryParse(line[6..], NumberStyles.None, CultureInfo.InvariantCulture, out var id) && (asked is null || asked.Contains(id)) && seen.Add(id)
                    ? id
                    : null;
            }
            else if (vm is null)
                continue;
            else if (Windows(line))
                continue;
            else if (line.StartsWith("guest-end=", StringComparison.Ordinal))
                Flush();
            else if (line.StartsWith("tool=", StringComparison.Ordinal))
                tool = line[5..].Trim();
            else if (line.StartsWith("exit=", StringComparison.Ordinal))
                failed = true;
            else if (line.StartsWith("reboot=1", StringComparison.Ordinal))
                (reboot, rebootWhy) = (true, RebootReason(line[8..]));
            else if (line.StartsWith("psec=", StringComparison.Ordinal))
                dnfSecurity.Add(RpmName(line[5..].Trim()));
            else if (line.StartsWith("pend=", StringComparison.Ordinal))
            {
                var value = line[5..].Trim();
                if (value.Contains('/', StringComparison.Ordinal))
                {
                    // apt: "openssl/focal-updates,focal-security 1.1.1f-1ubuntu2.23 amd64 [upgradable from: …]".
                    var name = value[..value.IndexOf('/', StringComparison.Ordinal)];
                    var suites = value[(name.Length + 1)..].Split(' ', 2)[0];
                    packages.Add(name);
                    if (suites.Contains("-security", StringComparison.Ordinal))
                        security.Add(name);
                }
                else if (value.Split(' ', 2)[0] is { Length: > 0 } nameArch)
                {
                    // dnf: "openssl.x86_64 1:3.2.2-6.el9_5.2"; appliance: "pfSense 2.7.2_1", "py311-certifi 2024.8.30" without architecture.
                    var dot = IsAppliance(tool) ? -1 : nameArch.LastIndexOf('.');
                    packages.Add(dot > 0 ? nameArch[..dot] : nameArch);
                }
            }
        }

        Flush();
        return result;
    }

    /// <summary>Name of an rpm package from its NEVRA ("openssl-1:3.0.7-27.el9.x86_64" → "openssl").</summary>
    public static string RpmName(string nevra)
    {
        var value = nevra ?? "";
        for (var i = 0; i < 2; i++)
        {
            var dash = value.LastIndexOf('-');
            if (dash <= 0)
                return value;
            value = value[..dash];
        }

        return value;
    }

    /// <summary>
    ///     Progress from the output: apt announces "10 upgraded, 2 newly installed" then one "Setting up" per package; dnf "Upgrade  10
    ///     Packages" then one "Upgrading : " per package.
    /// </summary>
    public static PackageRunProgress Progress(IReadOnlyList<string> output)
    {
        ArgumentNullException.ThrowIfNull(output);
        int? total = null;
        var done = 0;
        foreach (var line in output)
        {
            if (AptSummaryRegex().Match(line) is { Success: true } apt)
                total = Int(apt.Groups[1].Value) + Int(apt.Groups[2].Value);
            else if (WindowsTotalRegex().Match(line) is { Success: true } windows)
                total = (total ?? 0) + Int(windows.Groups[1].Value);
            else if (KbLineRegex().IsMatch(line))
                done++;
            else if (DnfSummaryRegex().Match(line) is { Success: true } dnf)
                total = (total ?? 0) + Int(dnf.Groups[2].Value);
            else if (line.StartsWith("Setting up ", StringComparison.Ordinal) || DnfStepRegex().IsMatch(line))
                done++;
        }

        return new PackageRunProgress(total is { } t ? Math.Min(done, t) : done, total);
    }

    /// <summary>Updated packages, once finished: the announced total (0: nothing to do), otherwise the packages done.</summary>
    public static int Updated(IReadOnlyList<string> output)
    {
        ArgumentNullException.ThrowIfNull(output);
        // Windows: the installed KBs (a failed one does not count).
        if (output.Any(l => KbLineRegex().IsMatch(l)))
            return output.Count(l => KbLineRegex().Match(l) is { Success: true } m && m.Groups["state"].Value == "installed");
        var progress = Progress(output);
        return progress.Total ?? progress.Done;
    }

    /// <summary>Script codes: unreadable "qm guest exec" response (not JSON: silent agent, qm refusing).</summary>
    public const int ExitUnreadable = 125;

    /// <summary>Script codes: the command did not finish within the QEMU agent's timeout.</summary>
    public const int ExitTimeout = 124;

    /// <summary>Script codes: VM absent from the node, Windows VM, already started or log missing.</summary>
    public const int ExitRefused = 3;

    /// <summary>
    ///     Failure of a command run in a VM ("pkg-update", "pkg-status") translated, without changing the script: 125, 124 and 3 say what
    ///     to check (with the link to Help › Troubleshooting, <c>Help</c>); otherwise the SSH key message. The command's error output
    ///     (qm's exact message) is attached when it exists. 125 does not claim the agent is absent: its response could not be read.
    /// </summary>
    public static (string Message, bool Help) CommandFailure(int? exitCode, string? stderr, string? fallback)
    {
        if (VmMessage(stderr) is { } known)
            return (known, true);
        var text = exitCode switch
        {
            ExitUnreadable => Messages.Packages_Exit125,
            ExitTimeout => Messages.Packages_Exit124,
            ExitRefused => Messages.Packages_Exit3,
            _ => null
        };
        var said = stderr is { Length: > 0 } err
            ? " " + string.Format(CultureInfo.CurrentCulture, exitCode is ExitUnreadable or ExitTimeout ? Messages.Packages_QmSaid : Messages.Packages_NodeSaid, err)
            : "";
        return ((text ?? fallback ?? Messages.Packages_NotStarted) + said, text is not null);
    }

    /// <summary>Stable code written by the VM (in ASCII, Windows included): the update is already started.</summary>
    public const string VmAlreadyStarted = "already started";

    /// <summary>Stable code written by the VM: the log of this update does not exist in the VM.</summary>
    public const string VmNoLog = "no log";

    /// <summary>Stable code written by the VM: TrueNAS CORE, unsupported, never updated.</summary>
    public const string VmTrueNasCore = "truenas core: out of support";

    /// <summary>Appliance tools: pfSense, OPNsense, TrueNAS SCALE; TrueNAS CORE only recognized.</summary>
    public static bool IsAppliance(string? tool) => tool is "pfsense" or "opnsense" or "truenas" or "truenas-core";

    /// <summary>Stable code written by the Linux VM: neither apt nor dnf.</summary>
    public const string VmNoTool = "no apt or dnf";

    /// <summary>
    ///     Stable code written by the script: Windows VM whose QEMU agent answered too late (busy with Windows Update), nothing was
    ///     started; the reading waits for the next round instead of counting a failure.
    /// </summary>
    public const string VmAgentBusy = "agent busy";

    /// <summary>The script says the VM's QEMU agent is busy (<see cref="VmAgentBusy" />): to read again later, not a failure.</summary>
    public static bool AgentBusy(string? stderr) => stderr?.Contains(VmAgentBusy, StringComparison.Ordinal) == true;

    /// <summary>VM message (stable code, never translated by it) said in the application's language; null for another message.</summary>
    public static string? VmMessage(string? stderr) => stderr switch
    {
        null => null,
        _ when stderr.Contains(VmAlreadyStarted, StringComparison.Ordinal) => Messages.Packages_Vm_AlreadyStarted,
        _ when stderr.Contains(VmNoLog, StringComparison.Ordinal) => Messages.Packages_Vm_NoLog,
        _ when stderr.Contains(VmNoTool, StringComparison.Ordinal) => Messages.Packages_Vm_NoTool,
        _ when stderr.Contains(VmTrueNasCore, StringComparison.Ordinal) => Messages.Packages_Vm_TrueNasCore,
        _ when stderr.Contains(VmAgentBusy, StringComparison.Ordinal) => Messages.Packages_Vm_AgentBusy,
        _ => null
    };

    /// <summary>Readable reason of a failed update (apt or dnf code): dpkg busy, repositories unreachable, otherwise the code and the last line.</summary>
    public static string FailureReason(IReadOnlyList<string> output, int code)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (output.Any(l => l.Contains("Could not get lock", StringComparison.Ordinal) || l.Contains("dpkg was interrupted", StringComparison.Ordinal)))
            return Messages.Packages_Failed_DpkgBusy;
        // An appliance never moves up a level through wilco, and only knows "All".
        if (output.Select(l => ApplianceMajorRegex().Match(l)).LastOrDefault(m => m.Success) is { } major)
            return string.Format(CultureInfo.CurrentCulture, Messages.Packages_Failed_ApplianceMajor, major.Groups["from"].Value, major.Groups["to"].Value);
        if (output.Any(l => ApplianceModeRegex().IsMatch(l)))
            return Messages.Packages_Failed_ApplianceMode;
        // Before "repositories unreachable": an empty CentOS 8 mirrorlist also says "Failed to download metadata".
        if (YumCauses(output) is { Count: > 0 } yum)
            return string.Format(CultureInfo.CurrentCulture, Messages.Packages_Failed_Code, code, string.Join(Words.Semicolon, yum));
        if (output.Any(l => l.Contains("Temporary failure resolving", StringComparison.Ordinal) || l.Contains("Failed to download metadata", StringComparison.Ordinal)
                            || l.Contains("Cannot download repomd", StringComparison.Ordinal)))
            return Messages.Packages_Failed_Repos;
        if (AptCauses(output) is { Count: > 0 } causes)
            return string.Format(CultureInfo.CurrentCulture, Messages.Packages_Failed_Code, code, string.Join(Words.Semicolon, causes));
        var last = output.LastOrDefault(l => l.StartsWith("E: ", StringComparison.Ordinal) || l.StartsWith("Error", StringComparison.Ordinal))
                   ?? output.LastOrDefault(l => l.Trim().Length > 0 && !l.StartsWith("== fin", StringComparison.Ordinal));
        return string.Format(CultureInfo.CurrentCulture, Messages.Packages_Failed_Code, code, last?.Trim() ?? "");
    }

    /// <summary>
    ///     Readable causes of an apt failure on an end-of-life Debian: official suites without a Release ("dépôt en fin de vie : …"),
    ///     packages 404 on the security mirror or on another Debian mirror. Empty if nothing of the kind.
    /// </summary>
    public static IReadOnlyList<string> AptCauses(IReadOnlyList<string> output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var causes = new List<string>();
        if (EndOfLifeSuites(output) is { Count: > 0 } suites)
            causes.Add(string.Format(CultureInfo.CurrentCulture, Messages.Packages_Cause_Eol, string.Join(", ", suites)));
        var missing = Missing404(output);
        if (missing.Any(u => u.Contains("security", StringComparison.Ordinal) && !u.Contains("archive.", StringComparison.Ordinal)))
            causes.Add(Messages.Packages_Cause_MissingSecurity);
        if (missing.Any(u => !u.Contains("security", StringComparison.Ordinal)))
            causes.Add(Messages.Packages_Cause_Missing);
        // Archived by the script, and the archive does not serve these packages either: never a partial --fix-missing, the failure says so.
        if (missing.Any(u => u.StartsWith("http://archive.debian.org/debian-security", StringComparison.Ordinal)))
            causes.Add(Messages.Packages_Cause_SecurityGone);
        return causes;
    }

    /// <summary>
    ///     Readable causes of a dnf / yum failure on an end-of-life OS: families switched to their vault and still failing, families left
    ///     as is, RHEL refused by the Red Hat CDN (no public repository to switch to). Empty if nothing of the kind.
    /// </summary>
    public static IReadOnlyList<string> YumCauses(IReadOnlyList<string> output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var causes = new List<string>();
        var vault = output.Select(l => YumVaultRegex().Match(l)).Where(m => m.Success).Select(m => m.Groups["family"].Value).Distinct(StringComparer.Ordinal).ToList();
        if (vault.Count > 0)
            causes.Add(string.Format(CultureInfo.CurrentCulture, Messages.Packages_Cause_Vault, string.Join(", ", vault.Select(FamilyName))));
        var left = output.Select(l => EolLeftRegex().Match(l)).Where(m => m.Success)
            .SelectMany(m => m.Groups["what"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Where(f => _YumFamilies.Contains(f)).Distinct(StringComparer.Ordinal).ToList();
        if (left.Where(f => f != "rhel").ToList() is { Count: > 0 } others)
            causes.Add(string.Format(CultureInfo.CurrentCulture, Messages.Packages_Cause_Eol, string.Join(", ", others.Select(FamilyName))));
        if (left.Contains("rhel") || output.Any(l => l.Contains("cdn.redhat.com", StringComparison.Ordinal) && RedHatRefusedRegex().IsMatch(l)))
            causes.Add(Messages.Packages_Cause_RhelGone);
        return causes;
    }

    private static readonly HashSet<string> _YumFamilies = new(["centos", "almalinux", "rocky", "rhel"], StringComparer.Ordinal);

    private static string FamilyName(string family) => family switch
    {
        "centos" => "CentOS", "almalinux" => "AlmaLinux", "rocky" => "Rocky Linux", "rhel" => "RHEL", _ => family
    };

    /// <summary>
    ///     Windows Server whose even extended updates (ESU) are over as of 31/10/2026: 2003, 2008 (R2), 2012 (R2, ESU ended on
    ///     13/10/2026). Windows Update delivers nothing there any more: "0 KB" would be a false success.
    /// </summary>
    public static bool WindowsEndOfSupport(string? system) => system is not null && WindowsServerEolRegex().IsMatch(system);

    /// <summary>
    ///     Out-of-support Windows Server whose search delivers nothing (failed search, code 2 or higher, or nothing installed with code 0;
    ///     code 1 is one failed KB among installed KBs): the "out of support" failure, never a false success.
    ///     <paramref name="installed" />: KBs installed since the start of the job.
    /// </summary>
    public static bool WindowsOutOfSupportFailure(string? system, int code, int installed) => WindowsEndOfSupport(system) && (code >= 2 || (code == 0 && installed == 0));

    /// <summary>A requested reboot is only "done" if its Proxmox task ended well (or with warnings).</summary>
    public static bool RebootSucceeded(TaskState state) => state is TaskState.Ok or TaskState.Warning;

    /// <summary>
    ///     Official Debian suites (deb., security., ftp.*.debian.org) without a Release: "no longer has a Release file", or
    ///     "Err: … Release" followed by "404 Not Found". Same rules as the script, which switches them to archive.debian.org.
    /// </summary>
    public static IReadOnlyList<string> EndOfLifeSuites(IReadOnlyList<string> output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var suites = new SortedSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < output.Count; i++)
        {
            if (AptNoReleaseRegex().Match(output[i]) is { Success: true } gone && DebianMirrorRegex().IsMatch(gone.Groups["url"].Value))
                suites.Add(gone.Groups["suite"].Value);
            else if (AptErrRegex().Match(output[i]) is { Success: true } err && err.Groups["what"].Value is "Release" or "InRelease"
                     && Is404(output, i) && DebianMirrorRegex().IsMatch(err.Groups["url"].Value))
                suites.Add(err.Groups["suite"].Value);
        }

        return [.. suites];
    }

    /// <summary>Official Debian mirrors where a package answers 404 ("Err: " for a package followed by "404 Not Found").</summary>
    public static IReadOnlyList<string> Missing404(IReadOnlyList<string> output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var urls = new SortedSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < output.Count; i++)
        {
            if (AptErrRegex().Match(output[i]) is { Success: true } err && err.Groups["what"].Value is not ("Release" or "InRelease")
                && Is404(output, i) && (DebianMirrorRegex().IsMatch(err.Groups["url"].Value) || err.Groups["url"].Value.StartsWith("http://archive.debian.org/", StringComparison.Ordinal)
                    || err.Groups["url"].Value.StartsWith("http://old-releases.ubuntu.com/", StringComparison.Ordinal)))
                urls.Add(err.Groups["url"].Value);
        }

        return [.. urls];
    }

    private static bool Is404(IReadOnlyList<string> output, int i) => i + 1 < output.Count && Apt404Regex().IsMatch(output[i + 1]);

    /// <summary>
    ///     apt reached no repository (some "Err: ", no "Hit: " or "Get: "): "apt-get update" returns 0 anyway and "upgrade" sees nothing,
    ///     the update ends "OK, 0 packages" without having done anything (for example a container without DNS).
    /// </summary>
    public static bool ReposUnreachable(IReadOnlyList<string> output)
    {
        ArgumentNullException.ThrowIfNull(output);
        // Already known DNS failure (quick rerun): "Ign: " then "W: Failed to fetch …", without "Err: " (otherwise "OK, 0 packages" in 3 s).
        return output.Any(l => l.StartsWith("Err:", StringComparison.Ordinal) || l.StartsWith("W: Failed to fetch", StringComparison.Ordinal)
                               || l.StartsWith("W: Some index files failed to download", StringComparison.Ordinal))
               && !output.Any(l => l.StartsWith("Hit:", StringComparison.Ordinal) || l.StartsWith("Get:", StringComparison.Ordinal));
    }

    /// <summary>
    ///     "apt-get update" did not get the lists lock (another apt is reading them: another update, apt-daily) and nothing was updated:
    ///     the script ignores it ("|| true"), "upgrade" reads the old lists and returns 0, the update would end "OK, 0 packages" without
    ///     having done anything (for example a second update started 4 s after the first on the same CT).
    /// </summary>
    public static bool ListsLocked(IReadOnlyList<string> output)
    {
        ArgumentNullException.ThrowIfNull(output);
        return Updated(output) == 0 && output.Any(l => l.Contains("Could not get lock", StringComparison.Ordinal)
                                                       || l.Contains("Unable to lock directory", StringComparison.Ordinal));
    }

    /// <summary>
    ///     Pending updates to keep after a successful update: the reading of the VM again (<paramref name="reread" />) if it answered,
    ///     otherwise an empty list only in "all" mode (in "one package" or "security" mode, the rest is still waiting: null, the previous
    ///     reading is kept). A reboot announced by the end of the update is kept even if the new reading does not see it.
    /// </summary>
    public static PackagePendingRead? PendingAfterUpdate(int vmId, string tool, PackageUpdateMode mode, PackageRunEnd end, PackagePendingRead? reread)
    {
        ArgumentNullException.ThrowIfNull(end);
        var read = reread is { Failed: false } ? reread
            : mode == PackageUpdateMode.All ? new PackagePendingRead(vmId, tool, [], 0, end.RebootRequired, end.RebootReason, false)
            : null;
        return read is not null && end.RebootRequired && !read.RebootRequired ? read with { RebootRequired = true, RebootReason = end.RebootReason } : read;
    }

    /// <summary>"all", "security only", "openssl": the mode in a step title.</summary>
    public static string ModeLabel(PackageUpdateMode mode, string? package) => mode switch
    {
        PackageUpdateMode.Security => Messages.Packages_Mode_Security,
        PackageUpdateMode.Package => string.Format(CultureInfo.CurrentCulture, Messages.Packages_Mode_Package, package),
        _ => Messages.Packages_Mode_All
    };

    /// <summary>
    ///     Why the action is impossible on this VM, null if it is possible: template, Windows, stopped container or VM, QEMU agent absent
    ///     or execution blocked (SELinux confining the agent), SSH key absent or node not reached (<paramref name="ssh" />, the reason).
    /// </summary>
    public static string? Blocked(GuestType type, bool template, bool running, bool windows, bool agentMissing, bool execBlocked, string? ssh)
    {
        if (template)
            return Messages.Packages_Blocked_Template;
        if (windows)
            return Messages.Packages_Blocked_Windows;
        if (!running)
            return type == GuestType.Lxc ? Messages.Packages_Blocked_StoppedLxc : Messages.Packages_Blocked_Stopped;
        if (type == GuestType.Qemu && agentMissing)
            return Messages.Packages_Blocked_NoAgent;
        if (execBlocked)
            return Messages.Packages_Blocked_Selinux;
        return ssh;
    }

    /// <summary>
    ///     Reboot still needed: the VM is running and has not rebooted since it was found (its uptime covers that delay); a reboot,
    ///     wherever it comes from, clears it.
    /// </summary>
    public static bool StillRequired(DateTimeOffset since, bool running, long uptimeSeconds, DateTimeOffset now) =>
        running && uptimeSeconds >= (now - since).TotalSeconds - 60;

    /// <summary>
    ///     Context read by the script: SELinux confines the QEMU agent, which then cannot run rpm or dnf. The domain stays the same in
    ///     permissive mode: confined only if SELinux enforces its rules (<paramref name="enforcing" /> read by the script; not read, the
    ///     judgment is kept on the domain alone).
    /// </summary>
    public static bool Confined(string? context, bool? enforcing = null) =>
        enforcing != false && context?.Contains("virt_qemu_ga_t", StringComparison.Ordinal) == true;

    private static int Int(string value) => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;

    private static IReadOnlyList<string> Lines(string? output) =>
        (output ?? "").Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

    [GeneratedRegex(@"^E: The repository '(?<url>\S+) (?<suite>[a-z]+(?:-[a-z]+)*) Release' (?:no longer has|does not have) a Release file", RegexOptions.CultureInvariant)]
    private static partial Regex AptNoReleaseRegex();

    [GeneratedRegex(@"^(?:Err|Ign):\d+ (?<url>\S+) (?<suite>[a-z]+(?:-[a-z]+)*)(?:/\S*)? (?<what>\S+)", RegexOptions.CultureInvariant)]
    private static partial Regex AptErrRegex();

    [GeneratedRegex(@"^\s*404\s+Not Found", RegexOptions.CultureInvariant)]
    private static partial Regex Apt404Regex();

    [GeneratedRegex(@"^https?://(?:(?:deb|security|ftp\.[a-z0-9.-]+)\.debian\.org|(?:archive|security|[a-z]{2}\.archive)\.ubuntu\.com)(?:/|\z)", RegexOptions.CultureInvariant)]
    private static partial Regex DebianMirrorRegex();

    [GeneratedRegex($@"^{Product.Id}: archived repo: (?<family>centos|almalinux|rocky) -> vault", RegexOptions.CultureInvariant)]
    private static partial Regex YumVaultRegex();

    [GeneratedRegex($@"^{Product.Id}: end of life repo left as is: (?<what>.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex EolLeftRegex();

    [GeneratedRegex(@"\b(?:403|404)\b", RegexOptions.CultureInvariant)]
    private static partial Regex RedHatRefusedRegex();

    [GeneratedRegex(@"Windows Server (?:2003|2008|2012)\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex WindowsServerEolRegex();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9+._-]{0,99}\z", RegexOptions.CultureInvariant)]
    private static partial Regex PackageNameRegex();

    [GeneratedRegex(@"^[a-z0-9]{6,16}\z", RegexOptions.CultureInvariant)]
    private static partial Regex RunIdRegex();

    [GeneratedRegex("[^a-z0-9_-]+", RegexOptions.CultureInvariant)]
    private static partial Regex SnapshotCharRegex();

    [GeneratedRegex(@"-generic$|-amd64$|-cloud-amd64$", RegexOptions.CultureInvariant)]
    private static partial Regex KernelSuffixRegex();

    [GeneratedRegex(@"^(\d+) upgraded, (\d+) newly installed", RegexOptions.CultureInvariant)]
    private static partial Regex AptSummaryRegex();

    [GeneratedRegex(@"^to install: (\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex WindowsTotalRegex();

    [GeneratedRegex(@"^(Upgrade|Install)\s+(\d+) Packages?\b", RegexOptions.CultureInvariant)]
    private static partial Regex DnfSummaryRegex();

    [GeneratedRegex(@"^\s+(Upgrading|Installing)\s+:", RegexOptions.CultureInvariant)]
    private static partial Regex DnfStepRegex();

    /// <summary>Script line: major update of an appliance left aside ("wilco: major upgrade 2.7.2 -> 2.8.0 not run").</summary>
    [GeneratedRegex(@"^wilco: major upgrade (?<from>\S+) -> (?<to>\S+) not run", RegexOptions.CultureInvariant)]
    private static partial Regex ApplianceMajorRegex();

    /// <summary>Script line: mode other than "All" on an appliance ("mode security: not for pfsense").</summary>
    [GeneratedRegex(@"^mode [a-z]+: not for (pfsense|opnsense|truenas)$", RegexOptions.CultureInvariant)]
    private static partial Regex ApplianceModeRegex();
}

