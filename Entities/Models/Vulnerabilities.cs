namespace Entities.Models;

/// <summary>Severity of a vulnerability, from its CVSS score (thresholds from the Parameters); <see cref="Unknown" />: no score read.</summary>
public enum VulnerabilitySeverity
{
    Unknown,
    Low,
    Medium,
    High,
    Critical
}

/// <summary>
///     Risk of a piece of software, from least to most severe: its worst vulnerability, or its end of life (ranked between low and medium, like the
///     "end of life" section of the Vulnerabilities report).
/// </summary>
public enum SoftwareRisk
{
    None,
    Low,
    EndOfLife,
    Medium,
    High,
    Critical
}

/// <summary>Family of a piece of software (small line above its name).</summary>
public enum SoftwareCategory
{
    System,
    WebServer,
    Language,
    Database,
    Cache,
    Cms,
    Package
}

/// <summary>Support of a piece of software: supported (until a date), end of life (since), follows the system (distribution package), unknown.</summary>
public enum SupportState
{
    Unknown,
    Supported,
    EndOfLife,
    FollowsSystem
}

/// <summary>Support of a piece of software, according to endoflife.date.</summary>
/// <summary>
///     Vulnerability search for a piece of software or a package: the database answered, not yet (searched, in progress, unreachable), ignored
///     (Parameters › Vulnerabilities), or absent from the database (unsupported system, Windows programs).
/// </summary>
public enum VulnerabilityLookup
{
    Answered,
    Pending,
    Ignored,
    NotCovered
}

/// <summary>What a row with no vulnerability found shows: none, not searched yet, search in progress, database unreachable, ignored, not checked.</summary>
public enum VulnerabilityStatus
{
    None,
    NotSearched,
    Searching,
    Unreachable,
    Ignored,
    NotCovered
}

/// <summary>State of the database search for a VM: database queried, search in progress, next planned read, last failure.</summary>
public sealed record VulnerabilitySearchDto
{
    /// <summary>Database queried ("OSV", "MSRC").</summary>
    public string Base { get; init; } = "OSV";

    /// <summary>A search is running, or starts within the minute (VM read since the last one).</summary>
    public bool Running { get; init; }

    /// <summary>Next planned read, null: unknown.</summary>
    public DateTimeOffset? NextAt { get; init; }

    /// <summary>Last success and last failure of the database.</summary>
    public VulnerabilitySourceDto Source { get; init; } = new();
}

/// <summary>Text of a row with no vulnerability found: the case, the short word of the column, the sentence of the tooltip.</summary>
public sealed record VulnerabilityStatusText(VulnerabilityStatus Status, string Label, string Detail);

public sealed record SupportDto
{
    public SupportState State { get; init; }

    /// <summary>End of life: since this date; supported: until this date (null: no known date).</summary>
    public DateOnly? Date { get; init; }

    /// <summary>System followed ("Ubuntu 20.04") for a distribution package.</summary>
    public string? System { get; init; }
}

/// <summary>A known vulnerability of a piece of software or a package (OSV database).</summary>
public sealed record VulnerabilityDto
{
    /// <summary>Identifier shown: the CVE number if known ("CVE-2022-37454"), otherwise that of the database ("GHSA-…", "ALSA-…").</summary>
    public string Id { get; init; } = "";

    /// <summary>Identifier in OSV ("View on OSV" link).</summary>
    public string OsvId { get; init; } = "";

    public double? Score { get; init; }
    public VulnerabilitySeverity Severity { get; init; }

    /// <summary>Overview read from the database (in English), one sentence.</summary>
    public string Summary { get; init; } = "";

    /// <summary>
    ///     Full summary (in English): that of the database, otherwise its whole text (expanded detail); empty: read before this field was added,
    ///     the overview prevails.
    /// </summary>
    public string Details { get; init; } = "";

    /// <summary>Version of the package (from the query sent) that fixes it, null: none known.</summary>
    public string? Fixed { get; init; }

    /// <summary>The database has been read and gives no fixed version for this package ("no fix yet"); false without <see cref="Fixed" />: not read yet.</summary>
    public bool NoFix { get; init; }

    /// <summary>Links: its OSV page, NVD for a CVE, the advisory of the distribution or of GitHub.</summary>
    public IReadOnlyList<VulnerabilityLinkDto> Links { get; init; } = [];

    /// <summary>Update that fixes it (Windows, MSRC database: "KB5126655"), null: that of the OSV database.</summary>
    public string? FixedBy { get; init; }

    /// <summary>Page of the vulnerability (Windows: MSRC guide), null: that of OSV (<see cref="OsvId" />).</summary>
    public string? Link { get; init; }

    /// <summary>In CISA's list of exploited vulnerabilities (KEV): currently exploited.</summary>
    public bool Exploited { get; init; }

    /// <summary>Added to the KEV list on that day ("exploited since"), null: date unknown or not in the list.</summary>
    public DateOnly? ExploitedSince { get; init; }

    /// <summary>Probability of exploitation within 30 days (EPSS from FIRST, from 0 to 1), null: unknown.</summary>
    public double? Epss { get; init; }

    /// <summary>Distribution's opinion (Debian tracker): counted (by default), no published fix, minor; not affected: discarded.</summary>
    public VulnerabilityState State { get; init; }

    /// <summary>Why it is minor ("Debian: unimportant", "Debian: no security advisory"), null otherwise.</summary>
    public string? Reason { get; init; }

    /// <summary>Published on that day (OSV page), null: unknown.</summary>
    public DateOnly? Published { get; init; }

    /// <summary>Page of the vulnerability on the Debian security tracker, null: not a Debian package.</summary>
    public string? Tracker { get; init; }

    /// <summary>Known leads when no fix is published (version in trixie-backports, service to turn off).</summary>
    public IReadOnlyList<string> Hints { get; init; } = [];

    /// <summary>The fix came out on that day while it was waiting ("fix released on …"), null otherwise.</summary>
    public DateTimeOffset? FixSeenAt { get; init; }

    /// <summary>Mute that removes it from the count (reason, review date), null: counted.</summary>
    public VulnerabilityMuteDto? Mute { get; init; }
}

/// <summary>A link of a vulnerability ("OSV", "NVD", "Ubuntu", "GitHub") and its address.</summary>
public sealed record VulnerabilityLinkDto(string Label, string Url);

/// <summary>
///     Fix for a piece of software or a package ("What to do"): the highest version that fixes, how many of its vulnerabilities it fixes, the package
///     to update, the command to copy (package tool of the VM) and the installed packages it affects; the distribution for "no
///     fix yet in Debian 12".
/// </summary>
public sealed record FixDto
{
    /// <summary>Version that fixes (the highest among the fixed vulnerabilities), null: none known.</summary>
    public string? Version { get; init; }

    /// <summary>Vulnerabilities fixed by <see cref="Version" />.</summary>
    public int Fixed { get; init; }

    /// <summary>Vulnerabilities of the software (fixed or not).</summary>
    public int Total { get; init; }

    /// <summary>Vulnerabilities without a known fixed version although the database has been read ("no fix yet").</summary>
    public int Unfixed { get; init; }

    /// <summary>Package shown ("openssl", "php7.4"); null: not a distribution package (.NET from NuGet).</summary>
    public string? Package { get; init; }

    /// <summary>Installed packages to update ("openssl", "libssl1.1"), for the command and the future "Update" button.</summary>
    public IReadOnlyList<string> Packages { get; init; } = [];

    /// <summary>Command to copy ("apt install --only-upgrade openssl libssl1.1"), null: no package or unknown tool.</summary>
    public string? Command { get; init; }

    /// <summary>Distribution ("Debian 12"), null if unknown.</summary>
    public string? System { get; init; }

    /// <summary>Windows (MSRC database): KBs to install (<see cref="Packages" />, the first one in <see cref="Package" />), not a version.</summary>
    public bool Windows { get; init; }
}

/// <summary>
///     A piece of software read in a VM (VM page › Software, Vulnerabilities report): family, name, version, distribution package or path, exposed
///     version, support, vulnerabilities and what to do.
/// </summary>
public sealed record SoftwareDto
{
    /// <summary>Stable key ("php", "nginx", "ubuntu", "pkg:openssl").</summary>
    public string Key { get; init; } = "";

    public SoftwareCategory Category { get; init; }
    public string Name { get; init; } = "";
    public string Version { get; init; } = "";

    /// <summary>Distribution package that carries it ("php7.4-fpm"), null if it does not come from one.</summary>
    public string? Package { get; init; }

    /// <summary>Package version ("7.4.3-4ubuntu2.22").</summary>
    public string? PackageVersion { get; init; }

    /// <summary>Where it was read ("/var/www/boutique" for a CMS), otherwise null.</summary>
    public string? Path { get; init; }

    /// <summary>Version seen from outside (Server header, X-Powered-By, generator tag); "": hidden; null: not a web service.</summary>
    public string? Exposed { get; init; }

    public SupportDto Support { get; init; } = new();
    public SoftwareRisk Risk { get; init; }

    /// <summary>Worst severity of its vulnerabilities (Unknown: no known vulnerability).</summary>
    public VulnerabilitySeverity Severity { get; init; }

    /// <summary>Nombre de failles connues.</summary>
    public int Count { get; init; }

    /// <summary>Has the database answered for it (otherwise: not yet, ignored, absent from the database).</summary>
    public VulnerabilityLookup Lookup { get; init; }

    /// <summary>Vulnerabilities, from most to least severe.</summary>
    public IReadOnlyList<VulnerabilityDto> Vulnerabilities { get; init; } = [];

    /// <summary>Vulnerabilities not counted: minor according to the distribution, muted; collapsed.</summary>
    public IReadOnlyList<VulnerabilityDto> Aside { get; init; } = [];

    /// <summary>What to do ("Move to PHP 8.3", "Update the package"), null: nothing.</summary>
    public string? Advice { get; init; }

    /// <summary>End of life of the recommended version ("supported until 31/12/2027"), null if unknown.</summary>
    public DateOnly? AdviceUntil { get; init; }

    /// <summary>Search for this software on the OSV site, null if the database does not know it.</summary>
    public string? OsvLink { get; init; }

    /// <summary>Recommended version with the name ("PHP 8.3"), null: none.</summary>
    public string? Target { get; init; }

    /// <summary>Branch shown with the name ("PHP 7.4", "Ubuntu 20.04") for "PHP 7.4 is no longer supported", null if unknown.</summary>
    public string? Branch { get; init; }

    /// <summary>Product page on endoflife.date, null without a product.</summary>
    public string? EndOfLifeLink { get; init; }

    /// <summary>Fix (What to do), null without a vulnerability.</summary>
    public FixDto? Fix { get; init; }

    /// <summary>Open ports of the VM on which it listens, or whose site it serves (PHP behind nginx): exposed; empty: not exposed.</summary>
    public IReadOnlyList<int> Ports { get; init; } = [];

    /// <summary>
    ///     Windows system: vulnerabilities fixed by each KB, counted before the short list (<see cref="Vulnerabilities" /> reduced by the API);
    ///     empty: the list is complete.
    /// </summary>
    public IReadOnlyDictionary<string, int> KbCounts { get; init; } = new Dictionary<string, int>();
}

/// <summary>A package installed in a VM (Installed): name, version, vulnerabilities.</summary>
public sealed record PackageDto
{
    public string Name { get; init; } = "";
    public string Version { get; init; } = "";
    public VulnerabilitySeverity Severity { get; init; }
    public int Count { get; init; }

    /// <summary>Has the database answered for it (otherwise: not yet, ignored, absent from the database).</summary>
    public VulnerabilityLookup Lookup { get; init; }

    /// <summary>Source package ("openssl" for libssl1.1): one row of the Vulnerabilities report per source package.</summary>
    public string? Source { get; init; }

    /// <summary>The package carries software that is running (already shown in "What runs"): its source, otherwise null.</summary>
    public string? Software { get; init; }

    /// <summary>Its vulnerabilities, from most to least severe.</summary>
    public IReadOnlyList<VulnerabilityDto> Vulnerabilities { get; init; } = [];

    /// <summary>Vulnerabilities not counted: minor according to the distribution, muted; collapsed.</summary>
    public IReadOnlyList<VulnerabilityDto> Aside { get; init; } = [];

    /// <summary>Fix (What to do), null without a vulnerability.</summary>
    public FixDto? Fix { get; init; }
}

/// <summary>Software of a VM (VM page › Software): what runs, the installed packages, the time of the read or the reason of a failure.</summary>
public sealed record GuestSoftwareDto
{
    public string DatacenterId { get; init; } = "";
    public int VmId { get; init; }
    public string Name { get; init; } = "";
    public DateTimeOffset? ReadAt { get; init; }

    /// <summary>Could not be read: the reason, otherwise null.</summary>
    public string? Error { get; init; }

    /// <summary>Full system name read in the VM ("Debian GNU/Linux 13 (trixie)"), null if not read.</summary>
    public string? OsFull { get; init; }

    /// <summary>End of life of the VM's system, null if it is not read or if the branch is unknown.</summary>
    public OsSupportDto? OsSupport { get; init; }

    /// <summary>Kernel ("6.12.48+deb13-amd64"; Windows: "10.0.20348"; container: the node's one), null if it is not read.</summary>
    public string? Kernel { get; init; }

    /// <summary>The system then what runs, by family then by name.</summary>
    public IReadOnlyList<SoftwareDto> Software { get; init; } = [];

    /// <summary>Installed packages, those with a vulnerability first, then by name.</summary>
    public IReadOnlyList<PackageDto> Packages { get; init; } = [];

    /// <summary>Package tool ("dpkg", "rpm", "Windows"), null without any package read.</summary>
    public string? Manager { get; init; }

    /// <summary>
    ///     Packages not checked in the vulnerability database: the reason ("System not supported by the vulnerability database (Oracle Linux 9.4)",
    ///     packages not read), null if they are.
    /// </summary>
    public string? Notice { get; init; }

    /// <summary>Worst risk of the VM (running software and critical or high packages).</summary>
    public SoftwareRisk Risk { get; init; }

    /// <summary>Software at risk (badge of the tab).</summary>
    public int AtRisk { get; init; }

    /// <summary>Vulnerabilities known at this date (last read of the database), null: database never reached (vulnerabilities unknown).</summary>
    public DateTimeOffset? VulnerabilitiesAt { get; init; }

    /// <summary>Search in the vulnerability database: in progress, next read, last failure (text of the rows with no vulnerability found).</summary>
    public VulnerabilitySearchDto Search { get; init; } = new();

    /// <summary>Vulnerabilities counted, by number: fixable now, without a published fix; not counted: minor, muted.</summary>
    public VulnerabilityTally Tally { get; init; } = new();
}

/// <summary>Family of a system mentioned by the Vulnerabilities report: like the type badges of the Inventory, plus the nodes.</summary>
public enum GuestFamily
{
    Vm,
    Lxc,
    Docker,
    Node
}

/// <summary>A VM mentioned by a row of the report.</summary>
public sealed record GuestRefDto
{
    public string DatacenterId { get; init; } = "";
    public string DatacenterName { get; init; } = "";
    public int VmId { get; init; }
    public string Name { get; init; } = "";

    /// <summary>Pool of the VM (null: none or not read): "Update" on a row depends on its VMs (per-pool rights included).</summary>
    public string? Pool { get; init; }

    /// <summary>Node (host vulnerabilities): its name, null for a VM or LXC; <see cref="VmId" /> is then negative.</summary>
    public string? Node { get; init; }

    /// <summary>Family of the system: VM, LXC, Docker host or Proxmox node; never added together in the counts of the report.</summary>
    public GuestFamily Family { get; init; }

    /// <summary>System reduced to its family and major version ("Debian 12", "Windows Server 2022"), null if not read: "OS" filter of the report.</summary>
    public string? Os { get; init; }

    /// <summary>End of life of the system: reached or soon, according to endoflife.date; null: supported or unknown.</summary>
    public OsSupportDto? OsSupport { get; init; }

    /// <summary>Vulnerabilities report, row of a system: the version of the VM ("build 20348.2700", "12.5"), null elsewhere.</summary>
    public string? Build { get; init; }
}

/// <summary>A row of the Vulnerabilities report by software: software in one version, its worst vulnerability, its support, its VMs, what to do.</summary>
public sealed record VulnerableSoftwareDto
{
    public string Key { get; init; } = "";
    public SoftwareCategory Category { get; init; }
    public string Name { get; init; } = "";
    public string Version { get; init; } = "";
    public SoftwareRisk Risk { get; init; }
    public VulnerabilityDto? Worst { get; init; }
    public int Count { get; init; }
    public SupportDto Support { get; init; } = new();
    public IReadOnlyList<GuestRefDto> Guests { get; init; } = [];
    public string? Advice { get; init; }

    /// <summary>All its vulnerabilities (search by CVE).</summary>
    public IReadOnlyList<string> Ids { get; init; } = [];

    /// <summary>Its vulnerabilities, from most to least severe (expanded detail).</summary>
    public IReadOnlyList<VulnerabilityDto> Vulnerabilities { get; init; } = [];

    /// <summary>End of life of the recommended version, null if unknown.</summary>
    public DateOnly? AdviceUntil { get; init; }

    /// <summary>Recommended version with the name ("PHP 8.3"), null: none.</summary>
    public string? Target { get; init; }

    /// <summary>Branch shown with the name ("PHP 7.4"), null if unknown.</summary>
    public string? Branch { get; init; }

    /// <summary>Product page on endoflife.date, null without a product.</summary>
    public string? EndOfLifeLink { get; init; }

    /// <summary>Fix (What to do), null without a vulnerability.</summary>
    public FixDto? Fix { get; init; }

    /// <summary>Open ports on which it listens, on one of its VMs (exposed); empty: not exposed.</summary>
    public IReadOnlyList<int> Ports { get; init; } = [];

    /// <summary>Its VMs where it is exposed (<see cref="Ports" />).</summary>
    public IReadOnlyList<GuestRefDto> ExposedOn { get; init; } = [];
}

/// <summary>A row of the Vulnerabilities report by VM: the VM, its worst severity, the software involved.</summary>
public sealed record VulnerableGuestDto
{
    public GuestRefDto Guest { get; init; } = new();
    public SoftwareRisk Risk { get; init; }

    /// <summary>Software involved ("PHP 7.4.3"), from most to least severe.</summary>
    public IReadOnlyList<string> Software { get; init; } = [];

    /// <summary>"Fix": the packages or KBs that fix its vulnerabilities (empty: nothing fixable).</summary>
    public IReadOnlyList<string> Fixes { get; init; } = [];

    /// <summary>Windows VM: <see cref="Fixes" /> are KBs.</summary>
    public bool Windows { get; init; }

    /// <summary>Vulnerabilities of the VM by opinion: "Up to date, waiting for a fix" when nothing is fixable.</summary>
    public VulnerabilityTally Tally { get; init; } = new();
}

/// <summary>A running VM that was not read (Vulnerabilities report, "not read: why") and the reason.</summary>
public sealed record UnreadGuestDto
{
    public GuestRefDto Guest { get; init; } = new();
    public string Reason { get; init; } = "";

    /// <summary>Read blocked by the agent (guest-exec): the help says how to allow it.</summary>
    public bool ExecBlocked { get; init; }
}

/// <summary>State of a database read online (OSV, endoflife.date): last successful read, last failure.</summary>
public sealed record VulnerabilitySourceDto
{
    public DateTimeOffset? LastSuccess { get; init; }

    /// <summary>Last failure (after the last success), otherwise null.</summary>
    public DateTimeOffset? FailedAt { get; init; }

    /// <summary>Reason of the last failure ("timed out"), otherwise null.</summary>
    public string? Error { get; init; }
}

/// <summary>Vulnerabilities report: coverage, VMs not read, software at risk (by software and by VM), state of the databases.</summary>
public sealed record VulnerabilityReportDto
{
    /// <summary>Last read of the VMs (the most recent), null: none.</summary>
    public DateTimeOffset? ReadAt { get; init; }

    public int Read { get; init; }

    /// <summary>VMs read whose packages are read (<c>VulnerabilityRules.PackagesRead</c>): the Installed tile, like its page.</summary>
    public int PackagesRead { get; init; }

    /// <summary>VMs read in each datacenter (filter of the report).</summary>
    public IReadOnlyDictionary<string, int> ReadByDatacenter { get; init; } = new Dictionary<string, int>();

    public int Running { get; init; }

    /// <summary>Nodes read (host vulnerabilities): separate from the VMs, no longer counted by <see cref="Read" /> and <see cref="Running" />.</summary>
    public int ReadNodes { get; init; }

    public IReadOnlyList<UnreadGuestDto> Unread { get; init; } = [];

    /// <summary>Machines read (VMs and nodes, <see cref="GuestRefDto.Node" /> tells them apart): the coverage tiles follow the OS filter with them.</summary>
    public IReadOnlyList<GuestRefDto> ReadGuests { get; init; } = [];

    /// <summary>VMs read whose packages are not checked (unsupported system, packages not read) and the reason.</summary>
    public IReadOnlyList<UnreadGuestDto> Unchecked { get; init; } = [];
    public IReadOnlyList<VulnerableSoftwareDto> Software { get; init; } = [];
    public IReadOnlyList<VulnerableGuestDto> Guests { get; init; } = [];
    public VulnerabilitySourceDto Osv { get; init; } = new();
    public VulnerabilitySourceDto EndOfLife { get; init; } = new();

    /// <summary>Windows vulnerability database (MSRC).</summary>
    public VulnerabilitySourceDto Msrc { get; init; } = new();

    /// <summary>CISA's list of exploited vulnerabilities (KEV).</summary>
    public VulnerabilitySourceDto Kev { get; init; } = new();

    /// <summary>Exploitation probabilities from FIRST (EPSS).</summary>
    public VulnerabilitySourceDto Epss { get; init; } = new();

    /// <summary>Debian security tracker: vulnerabilities without a published fix, minor, not affected.</summary>
    public VulnerabilitySourceDto Debian { get; init; } = new();

    /// <summary>Datacenters shown (filter), by name.</summary>
    public IReadOnlyList<GuestRefDto> Datacenters { get; init; } = [];

    /// <summary>"Scan all VMs and LXCs" greyed out: the reason (a scan is already running), otherwise null.</summary>
    public string? ScanBlocked { get; init; }

    /// <summary>VMs up to date with vulnerabilities waiting for a fix from the distribution, by name.</summary>
    public IReadOnlyList<AwaitingGuestDto> Awaiting { get; init; } = [];

    /// <summary>Fixes released for vulnerabilities that were waiting, not installed yet (bell, "fix released on" line).</summary>
    public IReadOnlyList<FixAppearedDto> FixesAppeared { get; init; } = [];
}

/// <summary>"Scan all VMs and LXCs" started: VMs and LXCs read again, and the job that tracks it ("Scan started ›"; empty if it could not start).</summary>
public sealed record VulnerabilityScanStartDto
{
    public int Count { get; init; }
    public string JobId { get; init; } = "";
}

/// <summary>Software of a port (Reports › Services): engine and version, exposed version, risk.</summary>
public sealed record PortSoftwareDto
{
    public int Port { get; init; }

    /// <summary>Engine and version ("nginx 1.18.0 · PHP 7.4.3"), null: unknown.</summary>
    public string? Engine { get; init; }

    /// <summary>Version seen from outside; "": hidden; null: not a web service.</summary>
    public string? Exposed { get; init; }

    public SoftwareRisk Risk { get; init; }

    /// <summary>Key of the software that carries <see cref="Risk" /> ("nginx"), null without a risk.</summary>
    public string? Key { get; init; }

    /// <summary>The update of this software that wilco can run; null: none (no fix yet, not a package, end of support).</summary>
    public FixDto? Fix { get; init; }
}

/// <summary>Software of the ports of a VM (Reports › Services).</summary>
public sealed record GuestPortsSoftwareDto
{
    public string DatacenterId { get; init; } = "";
    public int VmId { get; init; }
    public IReadOnlyList<PortSoftwareDto> Ports { get; init; } = [];
}

/// <summary>A version of a package searched for on all VMs (Reports › Installed).</summary>
public sealed record InstalledVersionDto
{
    public string Version { get; init; } = "";
    public VulnerabilitySeverity Severity { get; init; }
    public int Count { get; init; }

    /// <summary>Systems of the VMs that have it ("Ubuntu 20.04").</summary>
    public IReadOnlyList<string> Systems { get; init; } = [];

    public IReadOnlyList<GuestRefDto> Guests { get; init; } = [];
}

/// <summary>Software in the list of everything (Reports › Installed): its VMs, its versions, the VMs to update, its most severe vulnerability.</summary>
public sealed record InstalledPackageDto
{
    public string Name { get; init; } = "";

    /// <summary>VMs that have it.</summary>
    public int Guests { get; init; }

    /// <summary>Different versions seen.</summary>
    public int Versions { get; init; }

    /// <summary>VMs to update: behind the most recent version of their system, or with a vulnerability.</summary>
    public int ToUpdate { get; init; }

    /// <summary>VMs whose version has a counted vulnerability.</summary>
    public int Vulnerable { get; init; }

    /// <summary>Severity of the worst vulnerability (without a vulnerability: <see cref="Count" /> at 0).</summary>
    public VulnerabilitySeverity Severity { get; init; }

    /// <summary>Vulnerabilities of the most affected version.</summary>
    public int Count { get; init; }

    /// <summary>Families of the VMs that have it ("Linux", "Windows").</summary>
    public IReadOnlyList<string> Families { get; init; } = [];
}

/// <summary>A choice of the System filter of Installed: a family ("Linux") or a system ("Debian 12"), its family and its VMs read.</summary>
public sealed record InstalledSystemDto(string Name, string Family, int Guests);

/// <summary>A package searched on all VMs, sorted by version (Reports › Installed).</summary>
public sealed record InstalledSearchDto
{
    public string Query { get; init; } = "";
    public DateTimeOffset? ReadAt { get; init; }

    /// <summary>VMs whose packages are read.</summary>
    public int Read { get; init; }

    /// <summary>Packages found (exact names), when the search finds several.</summary>
    public IReadOnlyList<string> Names { get; init; } = [];

    public IReadOnlyList<InstalledVersionDto> Versions { get; init; } = [];

    /// <summary>VMs that have it.</summary>
    public int Guests { get; init; }

    /// <summary>VMs to update: a version with a vulnerability, or behind the most recent one of its system.</summary>
    public int ToUpdate { get; init; }

    public IReadOnlyList<GuestRefDto> Datacenters { get; init; } = [];

    /// <summary>List of everything: one piece of software per row, those whose name contains the search (empty: all), Datacenter and System filters applied.</summary>
    public IReadOnlyList<InstalledPackageDto> Packages { get; init; } = [];

    /// <summary>Choices of the System filter (all VMs read, without a filter).</summary>
    public IReadOnlyList<InstalledSystemDto> Systems { get; init; } = [];
}

/// <summary>Support state of a system: unknown, supported, ending soon (below the threshold from the Parameters) or ended.</summary>
public enum OsSupportState
{
    Unknown,
    Supported,
    EndingSoon,
    Ended
}

/// <summary>End of life of a system: state, end date (LTS and ESU included, according to endoflife.date) and days left (ending soon).</summary>
public sealed record OsSupportDto(OsSupportState State, DateOnly? Date, int? DaysLeft);
