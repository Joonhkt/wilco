namespace Wilco.FakePve;

/// <summary>Error returned the way Proxmox would: HTTP code + message in the reason and the body.</summary>
public sealed class FakePveException(int status, string message, IReadOnlyDictionary<string, string>? errors = null) : Exception(message)
{
    public int Status { get; } = status;

    /// <summary>Per-parameter errors of a 400 ("errors" in the Proxmox body: { "overrule-shutdown": "Not applicable for HA resources" }); null otherwise.</summary>
    public IReadOnlyDictionary<string, string>? Errors { get; } = errors;

    /// <summary>400 in the real Proxmox format: reason "Parameter verification failed." and the detail in "errors" ({ field: message }).</summary>
    public static FakePveException Param(string field, string message) =>
        new(400, "Parameter verification failed.", new Dictionary<string, string>(StringComparer.Ordinal) { [field] = message });
}

internal sealed class FakeNode
{
    public required string Name { get; init; }
    public required string Ip { get; init; }
    public int Cores { get; init; } = 32;
    public long MaxMem { get; init; } = 64L << 30;
    public long BaseMem { get; init; } = 6L << 30;
    public long MaxDisk { get; init; } = 100L << 30;
    public long Disk { get; init; } = 18L << 30;
    public bool Online { get; set; } = true;

    /// <summary>Node boot (uptime): reset to the time it comes back after a reboot.</summary>
    public DateTimeOffset StartedAt { get; set; }
}

internal sealed class FakeGuest
{
    public required int VmId { get; init; }
    public required string Type { get; init; }
    public required string Node { get; set; }
    public string Status
    {
        get;
        set
        {
            field = value;
            if (value == "stopped" && LockOnceStopped is { } next)
                (Lock, LockOnceStopped) = (next, null);
        }
    } = "stopped";

    /// <summary>Tests: lock set in the very instant the VM stops, before any reader sees it stopped (a backup that follows at once).</summary>
    public string? LockOnceStopped { get; set; }

    public DateTimeOffset StartedAt { get; set; }
    public string? Lock { get; set; }

    /// <summary>QEMU of the running process (running-qemu); null: the one installed on its node (reset to null at start and on migration).</summary>
    public string? RunningQemu { get; set; }

    /// <summary>
    ///     The lock also makes the read of the migration constraints (GET .../migrate: "VM is locked (backup)") be refused, like the real
    ///     Proxmox; false: only the migration itself is refused (the lock waiting tests).
    /// </summary>
    public bool LockRefusesPlan { get; set; }

    public bool Template { get; set; }

    /// <summary>VM creation ("meta: ctime"), set by the API that creates it; null: seeded VM, older than its backups.</summary>
    public DateTimeOffset? Created { get; init; }

    /// <summary>VM created before Proxmox 7: no "meta" line, creation date unknown (tests of the backup ownership rule).</summary>
    public bool WithoutMeta { get; set; }

    /// <summary>Resource pool (null: none).</summary>
    public string? Pool { get; set; }

    /// <summary>Configuration as returned by GET .../config (text values).</summary>
    public Dictionary<string, string> Config { get; } = new(StringComparer.Ordinal);

    /// <summary>Raw "lxc.*" lines of a container: GET …/config gives them as a list of pairs, under "lxc".</summary>
    public List<string[]> RawLxc { get; } = [];

    /// <summary>Pending config changes (GET …/pending): value at the next reboot, null for a pending deletion.</summary>
    public Dictionary<string, string?> Pending { get; } = new(StringComparer.Ordinal);

    public List<FakeSnapshot> Snapshots { get; } = [];

    /// <summary>
    ///     Unused volumes removed from the configuration but kept by a snapshot ("storage:volume"): like Proxmox, the unusedN key goes away,
    ///     the volume stays on the storage until the last snapshot is deleted.
    /// </summary>
    public List<string> SnapshotHeldVolumes { get; } = [];

    /// <summary>Cloud-init settings in the image (last regeneration); null: the image follows the configuration (nothing pending).</summary>
    public Dictionary<string, string>? CloudInitImage { get; set; }

    /// <summary>
    ///     Brand new VM, created from the application (ISO, image or cloud-init template): nothing installed (no service, no data volume);
    ///     only the demo derives its own from the VM number.
    /// </summary>
    public bool Fresh { get; set; }

    /// <summary>Linux system taken from the VM's ISO, image or template; null: derived from its number (<see cref="FakeSoftware.LinuxOs" />).</summary>
    public (string Id, string Name, string Pretty, string Version)? LinuxSystem { get; set; }

    /// <summary>Installation ISO of the VM created from the application: as long as it is in a drive, the QEMU agent does not answer.</summary>
    public string? InstallIso { get; set; }

    public string Name => Config.GetValueOrDefault(Type == "lxc" ? "hostname" : "name") ?? $"{Type}-{VmId}";
    public int Cores => int.TryParse(Config.GetValueOrDefault("cores"), out var cores) ? cores : 1;
    public long MaxMem => (long.TryParse(Config.GetValueOrDefault("memory"), out var mb) ? mb : 512) << 20;

    /// <summary>
    ///     RAM used: a stable fraction per VM, so that the dashboard does not flicker; with a balloon ("balloon", MB), a fraction of that
    ///     minimum, like a VM whose guest gives back the RAM it does not use.
    /// </summary>
    public long Mem => Status == "running" ? (long)(MemBasis * (0.25 + (VmId * 37 % 55) / 100.0)) : 0;

    private long MemBasis => long.TryParse(Config.GetValueOrDefault("balloon"), out var balloon) && balloon > 0 ? balloon << 20 : MaxMem;

    /// <summary>RAM given to the guest by the balloon (bytes) after a <c>balloon</c> monitor command; null: all the allocated RAM.</summary>
    public long? BalloonActual { get; set; }

    /// <summary>
    ///     RAM of the VM as seen by the host (PVE 9 <c>memhost</c>, bytes): by default the used amount plus half of the rest (guest cache never
    ///     given back), capped by the balloon RAM; an inflated balloon lowers it, and it stays low once the balloon is deflated (pages not touched again).
    /// </summary>
    public long? HostMem { get; set; }

    public long HostUsed => Math.Min(HostMem ?? Mem + (MaxMem - Mem) / 2, BalloonActual ?? MaxMem);

    /// <summary>The balloon driver responds: not for a Windows (VirtIO Balloon driver not installed) nor when the balloon is disabled (<c>balloon: 0</c>).</summary>
    public bool HasBalloonDriver => Type == "qemu" && Config.GetValueOrDefault("balloon") != "0"
        && !(Config.GetValueOrDefault("ostype") ?? "").StartsWith("win", StringComparison.Ordinal);

    public string Sid => (Type == "lxc" ? "ct:" : "vm:") + VmId;

    public IEnumerable<(string Key, string Storage, string Volume)> Disks()
    {
        foreach (var (key, value) in Config)
        {
            var isDisk = key == "rootfs" || key.StartsWith("mp", StringComparison.Ordinal) ||
                         (key.Length > 3 && (key.StartsWith("scsi", StringComparison.Ordinal) || key.StartsWith("virtio", StringComparison.Ordinal) ||
                                             key.StartsWith("sata", StringComparison.Ordinal) || key.StartsWith("ide", StringComparison.Ordinal) ||
                                             key.StartsWith("efidisk", StringComparison.Ordinal) || key.StartsWith("tpmstate", StringComparison.Ordinal) ||
                                             key.StartsWith("unused", StringComparison.Ordinal)));
            if (!isDisk || value.Contains("media=cdrom", StringComparison.Ordinal))
                continue;
            var spec = value.Split(',')[0];
            var colon = spec.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0)
                yield return (key, spec[..colon], spec[(colon + 1)..]);
        }
    }

    /// <summary>Size of all the VM's disks (sum of the "size=" of its configuration).</summary>
    public long DiskSize => Disks().Sum(d => SizeOf(d.Key));

    /// <summary>Size of a disk of the configuration ("size=32G"), 0 without a size.</summary>
    public long SizeOf(string key)
    {
        var size = Config[key].Split(',').FirstOrDefault(p => p.StartsWith("size=", StringComparison.Ordinal))?[5..] ?? "0";
        var unit = size.Length > 0 ? size[^1] : 'G';
        var number = double.TryParse(size.TrimEnd('K', 'M', 'G', 'T'), System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : 0;
        return (long)(number * (unit switch { 'T' => 1L << 40, 'G' => 1L << 30, 'M' => 1L << 20, 'K' => 1L << 10, _ => 1 }));
    }

    /// <summary>
    ///     "maxdisk" of /cluster/resources, like Proxmox: only the boot disk of a QEMU VM (first disk of the boot order,
    ///     otherwise the first disk), the rootfs of a container; never the sum of its disks.
    /// </summary>
    public long BootDiskSize
    {
        get
        {
            var disks = Disks().Where(d => !d.Key.StartsWith("unused", StringComparison.Ordinal) && !d.Key.StartsWith("efidisk", StringComparison.Ordinal)
                                           && !d.Key.StartsWith("tpmstate", StringComparison.Ordinal) && !d.Key.StartsWith("mp", StringComparison.Ordinal))
                .Select(d => d.Key).ToList();
            var order = Config.GetValueOrDefault("boot")?.Split(',').FirstOrDefault(p => p.StartsWith("order=", StringComparison.Ordinal))?[6..].Split(';') ?? [];
            var boot = order.FirstOrDefault(disks.Contains) ?? disks.Order(StringComparer.Ordinal).FirstOrDefault();
            return boot is null ? 0 : SizeOf(boot);
        }
    }
}

/// <summary>Snapshot; Config: the VM configuration at the time of the snapshot, put back by a rollback (like Proxmox).</summary>
internal sealed record FakeSnapshot(string Name, string? Description, long SnapTime, bool VmState, string? Parent, IReadOnlyDictionary<string, string>? Config = null);

internal sealed class FakeStorage
{
    public required string Id { get; init; }
    public required string Type { get; init; }
    public bool Shared { get; init; }
    public required string Content { get; set; }
    public long Total { get; init; }
    public long Used { get; set; }

    /// <summary>Nodes where the storage exists (null = all).</summary>
    public IReadOnlyList<string>? Nodes { get; set; }
    /// <summary>Fingerprint set by PUT /storage/{id} (pbs storage); null: that of the fake PBS; "": cleared (delete=fingerprint).</summary>
    public string? Fingerprint { get; set; }

    /// <summary>Own configuration of a storage added by POST /storage (server, export, datastore…), without the password.</summary>
    public IReadOnlyDictionary<string, object?>? Config { get; init; }

    /// <summary>"disable" set (POST or PUT /storage): declared, no longer mounted (active=0, enabled=0).</summary>
    public bool Disabled { get; set; }

    /// <summary>"prune-backups" set (POST or PUT /storage), null: none.</summary>
    public string? Prune { get; set; }

    /// <summary>Added storage that the nodes cannot mount (server unreachable, PBS password refused): active=0.</summary>
    public bool Unreachable { get; init; }

    public bool IsOn(string node) => Nodes is null || Nodes.Contains(node);
    public bool Accepts(string content) => Content.Split(',').Contains(content);
}

/// <summary>Backup of a storage; Verification: read from the fake PBS (linked "pbs" storage), null if not verified yet.</summary>
internal sealed record FakeBackup(string VolId, string Storage, int VmId, long CTime, long Size, string Format, string? Notes, bool Protected,
    string? Verification = null);

internal sealed class FakeTask
{
    public required string Upid { get; init; }
    public required string Node { get; init; }
    public required string Type { get; init; }
    public required string Id { get; init; }
    public required string User { get; init; }
    public DateTimeOffset Start { get; init; }
    public DateTimeOffset End { get; set; }
    public bool Finished { get; set; }

    /// <summary>Task of a demo story (shutdown of delta-web-01): never removed when the list exceeds its size.</summary>
    public bool Pinned { get; init; }

    /// <summary>Internal wait of the fake (an HA request being picked up by the local agent): never listed, as in Proxmox.</summary>
    public bool Hidden { get; set; }

    public string? ExitStatus { get; set; }
    public List<string> Log { get; } = [];

    /// <summary>Effect applied at the end of the task (VM state, snapshot, backup...).</summary>
    public Action? Effect { get; init; }

    /// <summary>
    ///     Lines written by the running task (elapsed time, total duration), in the Proxmox format: migration and disk move. Without
    ///     them, a generic progress line.
    /// </summary>
    public Func<TimeSpan, TimeSpan, IEnumerable<string>>? Live { get; set; }
}

internal sealed class FakeHaResource
{
    public required string Sid { get; init; }
    public string State { get; set; } = "started";
    public string? Comment { get; set; }
    public string? Group { get; set; }

    /// <summary>PVE 9: automatic return to the preferred node (failback); null: not set (Proxmox assumes 1).</summary>
    public int? Failback { get; set; }

    /// <summary>max_restart / max_relocate set at creation or update; null: not set (Proxmox does not list them).</summary>
    public int? MaxRestart { get; set; }

    public int? MaxRelocate { get; set; }

    /// <summary>State seen by the HA manager when it differs from the VM state ("migrate" during an HA migration), otherwise null.</summary>
    public string? CrmState { get; set; }
}
