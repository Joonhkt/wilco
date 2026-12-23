using System.Text.Json.Serialization;

namespace Entities.Models;

/// <summary>What the "Update packages" window updates: everything, security only, or one package (from a vulnerability).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PackageUpdateMode>))]
public enum PackageUpdateMode
{
    All,
    Security,
    Package
}

/// <summary>
///     When to automatically delete the snapshot taken before the update: never (by hand), right away if the QEMU agent confirms that all is
///     well ("0 min"), after an hour, a day, seven days, or a custom delay in hours.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<SnapshotAutoDelete>))]
public enum SnapshotAutoDelete
{
    Manual,
    Now,
    Hour,
    Day,
    Week,
    Custom
}

/// <summary>Where the automatic deletion of a snapshot stands: planned, done, cancelled, snapshot kept (silent agent…), or failed.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SnapshotAutoState>))]
public enum SnapshotAutoState
{
    Planned,
    Running,
    Done,
    Cancelled,
    Kept,
    Failed
}

/// <summary>Automatic deletion of a VM's snapshot, as shown by the job summary (stored in the database: survives a restart).</summary>
public sealed record SnapshotAutoDto
{
    public long Id { get; init; }
    public string DatacenterId { get; init; } = "";
    public int VmId { get; init; }
    public string Name { get; init; } = "";
    public GuestType Type { get; init; }
    public string Snapshot { get; init; } = "";
    public SnapshotAutoDelete Mode { get; init; }

    /// <summary>Planned time (never for "0 min" before the end of the update), null otherwise.</summary>
    public DateTimeOffset? DueAt { get; init; }

    public SnapshotAutoState State { get; init; }

    /// <summary>Date it was done or attempted (deleted, kept, failed, cancelled), null as long as it is planned.</summary>
    public DateTimeOffset? FinishedAt { get; init; }

    /// <summary>Why the snapshot is kept, or what failed; null otherwise.</summary>
    public string? Detail { get; init; }

    /// <summary>Custom delay in hours when <see cref="Mode" /> is <see cref="SnapshotAutoDelete.Custom" />.</summary>
    public int? Hours { get; init; }
}

/// <summary>An update offered by Windows Update: driver and version upgrade excluded from "Everything" by default.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<WindowsUpdateKind>))]
public enum WindowsUpdateKind
{
    Normal,
    Driver,
    Upgrade
}

/// <summary>A pending update in Windows Update: KB (or nothing for a driver), title, category, size, security.</summary>
public sealed record WindowsUpdateDto
{
    /// <summary>Windows Update identifier (to tick a driver or an upgrade, which have no KB).</summary>
    public string Id { get; init; } = "";

    public string? Kb { get; init; }
    public string Title { get; init; } = "";

    /// <summary>Readable category ("Security", "Critical", "Definitions", "Driver").</summary>
    public string Category { get; init; } = "";

    /// <summary>The category in each language ("fr", "en"), written at read time; the display uses the person's one.</summary>
    public IReadOnlyDictionary<string, string>? CategoryTexts { get; init; }

    public int SizeMb { get; init; }
    public WindowsUpdateKind Kind { get; init; }

    /// <summary>Security or Critical categories ("Security only").</summary>
    public bool Security { get; init; }
}

/// <summary>A program that winget would update ("7-Zip 24.08 → 25.01").</summary>
public sealed record WingetAppDto(string Name, string From, string To);

/// <summary>
///     VMs targeted by the window (one, the ticked ones, those of a vulnerability) and the packages of "one package" mode (with their
///     source).
/// </summary>
public sealed record GuestPackagesPlanRequest
{
    public IReadOnlyList<GuestTarget> Targets { get; init; } = [];

    /// <summary>"One package" mode: the package and those from the same source ("openssl", "libssl1.1"), otherwise empty.</summary>
    public IReadOnlyList<string> Packages { get; init; } = [];
}

/// <summary>A VM in the window: its system, its tool, its pending updates, its vulnerable packages, or the reason that excludes it.</summary>
public sealed record GuestPackagesGuestDto
{
    public string DatacenterId { get; init; } = "";
    public string DatacenterName { get; init; } = "";

    /// <summary>Protection of the datacenter (target card and arming of the window).</summary>
    public DatacenterProtection Protection { get; init; }

    public int VmId { get; init; }
    public string Name { get; init; } = "";
    public GuestType Type { get; init; }
    public string Node { get; init; } = "";
    public string? Pool { get; init; }

    /// <summary>System read with the software ("Ubuntu 20.04"), null if it is not read.</summary>
    public string? System { get; init; }

    /// <summary>Package tool ("apt", "dnf"), null if not known.</summary>
    public string? Manager { get; init; }

    /// <summary>Excluded (Windows, stopped, QEMU agent missing, SELinux, node script too old, template): the reason; null otherwise.</summary>
    public string? Blocked { get; init; }

    /// <summary>Pending updates (last reading), null: never read.</summary>
    public int? Pending { get; init; }

    /// <summary>Last reading of the pending updates failed: never "up to date" (Pending stays null).</summary>
    public bool PendingFailed { get; init; }

    /// <summary>Of which security ones (security repository, dnf --security), null: never read.</summary>
    public int? PendingSecurity { get; init; }

    public DateTimeOffset? PendingAt { get; init; }

    /// <summary>
    ///     What has a known vulnerability (last reading of the software), one line per software or source package like "Vulnerabilities detected"
    ///     on the page (<see cref="Entities.Services.SoftwareSheetRules.VulnerableNames" />).
    /// </summary>
    public IReadOnlyList<string> Vulnerable { get; init; } = [];

    /// <summary>Reading of the software ("According to the last software reading").</summary>
    public DateTimeOffset? SoftwareAt { get; init; }

    /// <summary>"One package" mode: installed version of the first requested package, null if it is not installed.</summary>
    public string? InstalledVersion { get; init; }

    /// <summary>Restart required (after an update, or read with the pending updates) and what asked for it.</summary>
    public bool RebootRequired { get; init; }

    public string? RebootReason { get; init; }

    /// <summary>
    ///     Snapshot impossible (a disk or mount point on a storage without snapshots, read by Proxmox): the reason, the box is greyed out and the
    ///     update runs without a snapshot; null otherwise (or not read).
    /// </summary>
    public string? SnapshotBlocked { get; init; }

    /// <summary>Windows VM: Windows Update through the QEMU agent (PowerShell) instead of apt or dnf.</summary>
    public bool Windows { get; init; }

    /// <summary>Windows VM: updates offered (last reading), including drivers and upgrades (excluded by default).</summary>
    public IReadOnlyList<WindowsUpdateDto> Updates { get; init; } = [];

    /// <summary>Windows VM: KBs recommended by the vulnerabilities (MSRC) that Windows Update does not offer at the last reading.</summary>
    public IReadOnlyList<string> MissingKbs { get; init; } = [];

    /// <summary>Windows VM: winget present (null: not read), and its programs to update.</summary>
    public bool? Winget { get; init; }

    public IReadOnlyList<WingetAppDto> WingetApps { get; init; } = [];
}

/// <summary>"Update packages" window: the target VMs and the name of the snapshot taken before ("avant-maj-2210-2031").</summary>
public sealed record GuestPackagesPlanDto
{
    public IReadOnlyList<GuestPackagesGuestDto> Guests { get; init; } = [];
    public string SnapshotName { get; init; } = "";

    /// <summary>Automatic deletion chosen by default (setting), "Manual" on a new database.</summary>
    public SnapshotAutoDelete DefaultAutoDelete { get; init; } = SnapshotAutoDelete.Manual;
}

/// <summary>
///     Launch: the VMs of a datacenter, the mode, the packages ("one package" mode), the snapshot before (ticked by default), the restart at
///     the end if required (unticked by default). One VM: a job with three steps; several: one job, one step per VM.
/// </summary>
public sealed record GuestPackagesRequest
{
    public IReadOnlyList<GuestTarget> Targets { get; init; } = [];
    public PackageUpdateMode Mode { get; init; } = PackageUpdateMode.All;
    public IReadOnlyList<string> Packages { get; init; } = [];

    /// <summary>"One package" mode: the package shown ("openssl") and the version that fixes it, for the title and the snapshot.</summary>
    public string? Package { get; init; }

    public string? Version { get; init; }
    public bool Snapshot { get; init; } = true;

    /// <summary>Automatic deletion of the snapshot; no effect without a snapshot. Manual by default.</summary>
    public SnapshotAutoDelete AutoDelete { get; init; } = SnapshotAutoDelete.Manual;

    /// <summary>Custom delay in hours (<see cref="SnapshotAutoDelete.Custom" />), ignored otherwise.</summary>
    public int? AutoDeleteHours { get; init; }

    public bool Reboot { get; init; }

    /// <summary>Windows VM: drivers or upgrades ticked one by one (Windows Update identifiers), in addition to "Everything".</summary>
    public IReadOnlyList<string> Include { get; init; } = [];

    /// <summary>Windows VM: programs too, through winget (unticked by default), after Windows Update.</summary>
    public bool Winget { get; init; }
}

/// <summary>A VM of a finished update: restart required (and why), snapshot kept.</summary>
public sealed record GuestPackagesOutcomeDto
{
    /// <summary>Identity held by the job's gate (markers of the VM at the time of the job), kept in memory only, never sent.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public GuestIdentity? Identity { get; init; }

    public string DatacenterId { get; init; } = "";
    public int VmId { get; init; }
    public string Name { get; init; } = "";
    public GuestType Type { get; init; }
    public bool Succeeded { get; init; }
    public int Updated { get; init; }
    public bool RebootRequired { get; init; }
    public string? RebootReason { get; init; }

    /// <summary>Restarted at the end (box ticked), otherwise false.</summary>
    public bool Rebooted { get; init; }

    /// <summary>Snapshot taken before, kept (to delete by hand), null without a snapshot.</summary>
    public string? Snapshot { get; init; }

    /// <summary>To look at despite the success (failed KB and its code), null otherwise.</summary>
    public string? Warning { get; init; }

    /// <summary>Windows VM: restarts done by wilco during the update.</summary>
    public int Reboots { get; init; }

    /// <summary>Windows VM: number of the restart after which the QEMU agent did not come back in time (tracking stopped, "Resume tracking"), null otherwise.</summary>
    public int? AgentLost { get; init; }

    /// <summary>Agent wait exceeded (minutes, setting at the time) when <see cref="AgentLost" /> is set.</summary>
    public int AgentWaitMinutes { get; init; }

    public bool Windows { get; init; }
}

/// <summary>Summary of a package update job (operation page): VMs to restart, snapshots kept.</summary>
public sealed record GuestPackagesJobDto
{
    public string JobId { get; init; } = "";
    public IReadOnlyList<GuestPackagesOutcomeDto> Guests { get; init; } = [];

    /// <summary>Automatic snapshot deletions of this job (one per VM), planned, done, cancelled or kept.</summary>
    public IReadOnlyList<SnapshotAutoDto> AutoDeletes { get; init; } = [];
}

/// <summary>VM page: restart required after an update (badge next to the state) and what asked for it.</summary>
public sealed record GuestPackagesStateDto
{
    public bool RebootRequired { get; init; }
    public string? RebootReason { get; init; }

    /// <summary>The action is possible on this VM, otherwise the reason (greyed out entry of the ⋯ menu).</summary>
    public string? Blocked { get; init; }

    public int? Pending { get; init; }
    public int? PendingSecurity { get; init; }

    /// <summary>Last reading of the pending updates failed: never "Up to date", the badge says "cannot read".</summary>
    public bool PendingFailed { get; init; }

    /// <summary>Windows VM: the menu says "Update Windows".</summary>
    public bool Windows { get; init; }

    /// <summary>Last reading of the pending updates, null: never read.</summary>
    public DateTimeOffset? PendingAt { get; init; }

    /// <summary>Windows VM: updates offered by Windows Update (Software tab › Pending updates).</summary>
    public IReadOnlyList<WindowsUpdateDto> Updates { get; init; } = [];

    /// <summary>Windows VM: winget present (null: not read), and its programs to update.</summary>
    public bool? Winget { get; init; }

    public IReadOnlyList<WingetAppDto> WingetApps { get; init; } = [];
}
