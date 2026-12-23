using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Streaming reader for the output of an apt / dpkg update (pure core, tested), line by line: total number of packages
///     ("N upgraded, M newly installed", or failing that the list "The following packages will be upgraded"), downloads ("Get:n"),
///     unpacking ("Unpacking"), configuration ("Setting up"), triggers, kernel and initramfs, current package, and the dpkg percentage
///     ("Progress: [ 45%]") when the total is missing. Line endings are normalized ("\r\n", progress bar with "\r": only the last
///     version of the line counts). An unknown output never causes a failure: <see cref="Snapshot" /> then returns "in progress" and the last
///     line. Progress: 10% for the download, 90% for unpacking and configuration (half a package each), never full before the end.
/// </summary>
public sealed partial class AptProgressParser
{
    /// <summary>Share of the package download in the progress; the rest goes to unpacking and configuration.</summary>
    public const double DownloadShare = 0.10;

    private const double Ceiling = 0.99;
    private const int LastLineMax = 120;

    private readonly HashSet<string> _Downloaded = new(StringComparer.Ordinal);
    private readonly HashSet<string> _Stages = new(StringComparer.Ordinal);
    private int? _HeaderTotal;
    private int _ListTotal;
    private bool _InList;
    private int? _DpkgPercent;
    private NodeUpgradePhase _Phase;
    private string? _Package;
    private string? _LastLine;
    private bool _Seen;

    /// <summary>Total number of packages: the apt header, failing that the announced list; 0: unknown.</summary>
    public int Total => _HeaderTotal ?? _ListTotal;

    /// <summary>Nothing to update ("0 upgraded, 0 newly installed").</summary>
    public bool NothingToDo => _HeaderTotal == 0;

    /// <summary>Reads a line (or a chunk of output with several lines); true if the progress changed.</summary>
    public bool Feed(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var before = Snapshot();
        foreach (var raw in text.Split('\n'))
        {
            // Carriage return: the progress bar rewrites the line, only its last version counts.
            var whole = raw.TrimEnd('\r');
            var line = whole[(whole.LastIndexOf('\r') + 1)..].TrimEnd();
            if (line.Trim().Length > 0)
                Read(line);
        }

        return Snapshot() != before;
    }

    /// <summary>Progress read; null as long as nothing has been read, or when there is nothing to update.</summary>
    public NodeUpgradeDto? Snapshot()
    {
        if (!_Seen || NothingToDo)
            return null;
        var total = Total;
        var stages = _Stages.Count;
        var done = Math.Min(total, stages / 2);
        return new NodeUpgradeDto(done, total, _Phase, _Package, total > 0 ? null : _LastLine, Fraction(total, _Downloaded.Count, stages));
    }

    /// <summary>Progress from 0 to 1: downloads (10%), then each "Unpacking" and each "Setting up" for half a package (90%); 99% at most.</summary>
    private double? Fraction(int total, int downloaded, int stages)
    {
        if (total <= 0)
            return _DpkgPercent is { } percent ? Math.Min(Ceiling, percent / 100.0) : null;
        var fraction = DownloadShare * Math.Min(1, downloaded / (double)total) + (1 - DownloadShare) * Math.Min(1, stages / (2.0 * total));
        return Math.Min(fraction, Ceiling);
    }

    private void Read(string raw)
    {
        _Seen = true;
        var line = raw.Trim();
        _LastLine = line.Length > LastLineMax ? line[..LastLineMax] : line;

        // Announced list: "The following packages will be upgraded:" then the names, indented.
        if (_InList)
        {
            if (char.IsWhiteSpace(raw[0]))
            {
                _ListTotal += line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
                return;
            }

            _InList = false;
        }

        if (Header().Match(line) is { Success: true } header)
        {
            _HeaderTotal = int.Parse(header.Groups[1].Value, CultureInfo.InvariantCulture) + int.Parse(header.Groups[2].Value, CultureInfo.InvariantCulture);
            // Index downloads and the lines before the header are not packages.
            _Downloaded.Clear();
            _Stages.Clear();
            _Phase = NodeUpgradePhase.Preparing;
            _Package = null;
            return;
        }

        if (line.StartsWith("The following", StringComparison.Ordinal) && line.EndsWith(':'))
        {
            _InList = line.Contains("will be upgraded", StringComparison.Ordinal) || line.Contains("will be installed", StringComparison.Ordinal);
            return;
        }

        if (Get().Match(line) is { Success: true } get)
        {
            if (_HeaderTotal is not null)
            {
                _Downloaded.Add(get.Groups["n"].Value);
                _Phase = NodeUpgradePhase.Downloading;
                if (GetName().Match(line) is { Success: true } named)
                    _Package = named.Groups["name"].Value;
            }

            return;
        }

        if (Stage().Match(line) is { Success: true } stage)
        {
            var name = stage.Groups["name"].Value;
            if (_HeaderTotal is not null)
                _Stages.Add(stage.Groups["verb"].Value + " " + name);
            _Package = name;
            _Phase = stage.Groups["verb"].Value == "Setting up" && IsKernelPackage(name) ? NodeUpgradePhase.Kernel
                : stage.Groups["verb"].Value == "Setting up" ? NodeUpgradePhase.Configuring : NodeUpgradePhase.Unpacking;
            return;
        }

        if (Triggers().Match(line) is { Success: true } triggers)
        {
            _Package = triggers.Groups["name"].Value;
            _Phase = NodeUpgradePhase.Triggers;
        }
        else if (Selecting().Match(line) is { Success: true } selecting)
        {
            _Package = selecting.Groups["name"].Value;
            _Phase = NodeUpgradePhase.Unpacking;
        }
        else if (Preparing().Match(line) is { Success: true } preparing)
        {
            _Package = preparing.Groups["name"].Value;
            _Phase = NodeUpgradePhase.Unpacking;
        }
        else if (line.StartsWith("Fetched ", StringComparison.Ordinal) && _HeaderTotal is not null)
            _Phase = NodeUpgradePhase.Unpacking;
        else if (KernelLine().IsMatch(line))
            _Phase = NodeUpgradePhase.Kernel;
        else if (DpkgProgress().Match(line) is { Success: true } progress)
            _DpkgPercent = int.Parse(progress.Groups[1].Value, CultureInfo.InvariantCulture);
    }

    /// <summary>Kernel package: its configuration generates the initramfs and the boot loader (long, with no further line).</summary>
    private static bool IsKernelPackage(string name) =>
        name.StartsWith("proxmox-kernel-", StringComparison.Ordinal) || name.StartsWith("pve-kernel-", StringComparison.Ordinal)
        || name.StartsWith("linux-image-", StringComparison.Ordinal);

    [GeneratedRegex(@"^(\d+) upgraded, (\d+) newly installed", RegexOptions.CultureInvariant)]
    private static partial Regex Header();

    [GeneratedRegex(@"^Get:(?<n>\d+) ", RegexOptions.CultureInvariant)]
    private static partial Regex Get();

    /// <summary>"Get:12 http://… trixie/main amd64 libc6 amd64 2.41-12 [2,758 kB]"; the index ("… amd64 Packages [408 kB]") has no package name.</summary>
    [GeneratedRegex(@"^Get:\d+ \S+ \S+ \S+ (?<name>[^\s\[]+) (?:all|amd64|arm64|i386|armhf|riscv64|ppc64el|s390x) \S+ \[", RegexOptions.CultureInvariant)]
    private static partial Regex GetName();

    [GeneratedRegex(@"^(?<verb>Unpacking|Setting up) (?<name>[^\s(]+)", RegexOptions.CultureInvariant)]
    private static partial Regex Stage();

    [GeneratedRegex(@"^Processing triggers for (?<name>[^\s(]+)", RegexOptions.CultureInvariant)]
    private static partial Regex Triggers();

    [GeneratedRegex(@"^Selecting previously unselected package (?<name>[^\s.]+)", RegexOptions.CultureInvariant)]
    private static partial Regex Selecting();

    /// <summary>"Preparing to unpack .../07-pve-manager_9.0.5_all.deb ...": the package is before the first "_".</summary>
    [GeneratedRegex(@"^Preparing to unpack (?:\S*/)?(?:\d+-)?(?<name>[^\s_/]+)_", RegexOptions.CultureInvariant)]
    private static partial Regex Preparing();

    [GeneratedRegex(@"^(update-initramfs|Generating grub|Found (linux image|initrd image)|Running hook|proxmox-boot-tool|pve-efiboot-tool|Copying (and configuring )?kernel|Re-executing)",
        RegexOptions.CultureInvariant)]
    private static partial Regex KernelLine();

    [GeneratedRegex(@"^Progress: \[\s*(\d{1,3})%\]", RegexOptions.CultureInvariant)]
    private static partial Regex DpkgProgress();
}
