using System.Text.Json.Serialization;

namespace Entities.Models;

/// <summary>Storage type that "Add a storage" can create.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<StorageAddType>))]
public enum StorageAddType
{
    /// <summary>Partage NFS (disques, sauvegardes, ISO…).</summary>
    Nfs,

    /// <summary>Datastore of a Proxmox Backup Server (backups).</summary>
    Pbs,

    /// <summary>Partage SMB/CIFS (NAS, serveur Windows, Samba).</summary>
    Cifs,

    /// <summary>Folder that already exists on a node (only declared, never created).</summary>
    Dir,

    /// <summary>LVM-thin pool already created on a node (only declared).</summary>
    LvmThin,

    /// <summary>ZFS pool already created on a node (only declared).</summary>
    ZfsPool,

    /// <summary>CephFS (managed by Proxmox, or external Ceph: monitors and key).</summary>
    CephFs,

    /// <summary>Ceph RBD pool (VM and container disks).</summary>
    Rbd,

    /// <summary>iSCSI target (LUNs used directly, or base of an LVM).</summary>
    Iscsi,

    /// <summary>LVM volume group already created on a node (only declared).</summary>
    Lvm
}

/// <summary>
///     "Add a storage" (datacenter page): an NFS or a PBS created for the whole cluster (POST /storage, without nodes). The PBS
///     password goes to Proxmox (which keeps it in /etc/pve/priv) and is neither stored nor logged by wilco.
/// </summary>
public sealed record StorageAddRequest
{
    public StorageAddType Type { get; init; }

    /// <summary>Name of the storage in Proxmox (ID).</summary>
    public string Id { get; init; } = "";

    /// <summary>NFS or PBS server (name or IPv4).</summary>
    public string Server { get; init; } = "";

    /// <summary>NFS: exported path ("/export/vm").</summary>
    public string? Export { get; init; }

    /// <summary>NFS: version (auto, 3, 4, 4.1, 4.2), set as the "vers=" option except for "auto" (Proxmox negotiates).</summary>
    public string NfsVersion { get; init; } = "auto";

    /// <summary>NFS: accepted contents (images, rootdir, backup, iso, vztmpl). PBS: always backup.</summary>
    public IReadOnlyList<string> Content { get; init; } = [];

    /// <summary>PBS : datastore.</summary>
    public string? Datastore { get; init; }

    /// <summary>PBS: user ("sauvegarde@pbs") or token ("sauvegarde@pbs!pve").</summary>
    public string? Username { get; init; }

    /// <summary>PBS: password or token secret; never kept nor logged by wilco.</summary>
    public string? Password { get; init; }

    /// <summary>PBS: SHA-256 fingerprint of the server certificate.</summary>
    public string? Fingerprint { get; init; }

    /// <summary>PBS: namespace, optional (root otherwise). Ceph RBD: RADOS namespace, optional.</summary>
    public string? Namespace { get; init; }

    /// <summary>PBS: API port if it is not 8007 (empty: 8007).</summary>
    public int? Port { get; init; }

    /// <summary>SMB: share ("isos"), read from the server.</summary>
    public string? Share { get; init; }

    /// <summary>SMB : domaine, facultatif.</summary>
    public string? Domain { get; init; }

    /// <summary>SMB, CephFS: subfolder, optional ("/iso").</summary>
    public string? Subdir { get; init; }

    /// <summary>Directory: absolute path that already exists on each chosen node.</summary>
    public string? Path { get; init; }

    /// <summary>
    ///     Non-shared directory: wilco creates the folder on each chosen node where it is missing ("dir-create" of the SSH key); unchecked:
    ///     the folder must already exist.
    /// </summary>
    public bool CreateFolder { get; init; }

    /// <summary>Directory: the same folder is mounted on each node (network drive).</summary>
    public bool Shared { get; init; }

    /// <summary>LVM, LVM-thin: existing volume group.</summary>
    public string? VolumeGroup { get; init; }

    /// <summary>LVM-thin : pool fin existant.</summary>
    public string? ThinPool { get; init; }

    /// <summary>ZFS, Ceph RBD : pool existant.</summary>
    public string? Pool { get; init; }

    /// <summary>ZFS: thin provisioning ("sparse").</summary>
    public bool Sparse { get; init; }

    /// <summary>ZFS: block size ("16k"), empty: Proxmox's own.</summary>
    public string? BlockSize { get; init; }

    /// <summary>CephFS: name of the file system.</summary>
    public string? FsName { get; init; }

    /// <summary>Ceph RBD: disks through the kernel module (KRBD).</summary>
    public bool Krbd { get; init; }

    /// <summary>External Ceph only: monitors ("10.0.0.1 10.0.0.2"); empty: Ceph managed by Proxmox.</summary>
    public string? Monitors { get; init; }

    /// <summary>External Ceph: key (keyring or secret); passed to Proxmox, never kept nor logged by wilco.</summary>
    public string? Keyring { get; init; }

    /// <summary>iSCSI: portal ("10.0.0.60" or "10.0.0.60:3260").</summary>
    public string? Portal { get; init; }

    /// <summary>iSCSI: target (IQN), read from the portal.</summary>
    public string? Target { get; init; }

    /// <summary>iSCSI: LUNs used directly as VM disks (otherwise "none": base of an LVM).</summary>
    public bool UseLunsDirectly { get; init; } = true;

    /// <summary>Nodes where the storage exists; empty: all (shared types). Local types: at least one.</summary>
    public IReadOnlyList<string> Nodes { get; init; } = [];

    /// <summary>Enabled (unchecked: declared without being used, "disable").</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Backup retention (<see cref="StorageRetention" />), only if "backup" is one of the contents.</summary>
    public string Retention { get; init; } = StorageRetention.KeepAll;

    /// <summary>PBS: backup encryption; "None" by default.</summary>
    public PbsEncryptionMode Encryption { get; init; }

    /// <summary>PBS, "Paste a key": the proxmox-backup-client key (JSON, without a passphrase); never kept nor logged by wilco.</summary>
    public string? EncryptionKey { get; init; }

    /// <summary>Encrypted PBS: master public key (PEM), optional; the private key stays with the customer.</summary>
    public string? MasterPubKey { get; init; }

    /// <summary>The password and the keys are never displayed, even in a log: only their presence.</summary>
    public override string ToString() =>
        $"{nameof(StorageAddRequest)} {{ Type = {Type}, Id = {Id}, Server = {Server}, Export = {Export}, Datastore = {Datastore}, Username = {Username}, "
        + $"Password = {(string.IsNullOrEmpty(Password) ? "(vide)" : "***")}, Keyring = {(string.IsNullOrEmpty(Keyring) ? "(vide)" : "***")}, Encryption = {Encryption}, "
        + $"EncryptionKey = {(string.IsNullOrEmpty(EncryptionKey) ? "(vide)" : "***")} }}";
}

/// <summary>Backup encryption of a PBS storage.</summary>
public enum PbsEncryptionMode
{
    /// <summary>Backups not encrypted on the Proxmox side (default, as before).</summary>
    None,

    /// <summary>Proxmox creates the key ("autogen"); wilco shows it only once, and keeps it a short time in case the answer is lost.</summary>
    Generate,

    /// <summary>Key already used elsewhere, pasted into the window.</summary>
    Paste
}

/// <summary>
///     PBS storage added with a generated key: the job that adds it and the key, returned by this response only; no read
///     shows it.
/// </summary>
public sealed record StorageAddResultDto
{
    /// <summary>Job that checks the access; null when it could not start after the storage was added (<see cref="Warning" />).</summary>
    public required JobDto? Job { get; init; }

    /// <summary>Storage added and key given back, but what follows failed: why.</summary>
    public string? Warning { get; init; }

    /// <summary>Key generated by Proxmox (JSON); null if Proxmox did not return it.</summary>
    public string? EncryptionKey { get; init; }

    /// <summary>Key fingerprint ("4c:9a:e1:07:…").</summary>
    public string? Fingerprint { get; init; }

    /// <summary>The key is never displayed, even in a log.</summary>
    public override string ToString() =>
        $"{nameof(StorageAddResultDto)} {{ Job = {Job?.Id}, Fingerprint = {Fingerprint}, EncryptionKey = {(string.IsNullOrEmpty(EncryptionKey) ? "(vide)" : "***")} }}";
}

/// <summary>Share offered by an NFS server (GET /nodes/{node}/scan/nfs).</summary>
public sealed record NfsExportDto
{
    public required string Path { get; init; }

    /// <summary>Allowed clients ("10.0.0.0/24"), as announced by the server.</summary>
    public string? Clients { get; init; }
}

/// <summary>Certificate fingerprint of a PBS: the one pinned in wilco if the server is declared there, otherwise read from the server.</summary>
public sealed record StorageFingerprintDto
{
    public string? Fingerprint { get; init; }

    /// <summary>Fingerprint of the PBS declared in wilco (pinned), not merely read.</summary>
    public bool FromWilco { get; init; }

    /// <summary>
    ///     Presented certificate recognized by a public authority, host name included (Let's Encrypt or equivalent, renewed on its own): the
    ///     storage is added without a fingerprint, since a fingerprint would break the backups at renewal. The fingerprint read is still shown.
    /// </summary>
    public bool Trusted { get; init; }

    /// <summary>Reason why there is no fingerprint (server unreachable…).</summary>
    public string? Error { get; init; }
}

/// <summary>Backup retention of a storage ("prune-backups"): a few simple settings.</summary>
public static class StorageRetention
{
    /// <summary>Keep everything (Proxmox default): nothing is written.</summary>
    public const string KeepAll = "keep-all";

    /// <summary>The last 3.</summary>
    public const string Last3 = "keep-last=3";

    /// <summary>The last 7.</summary>
    public const string Last7 = "keep-last=7";

    /// <summary>7 days, 4 weeks, 6 months.</summary>
    public const string DailyWeeklyMonthly = "keep-daily=7,keep-weekly=4,keep-monthly=6";

    /// <summary>Setting made in Proxmox that is none of the choices above: left as is.</summary>
    public const string Custom = "custom";

    /// <summary>Choices offered, in order.</summary>
    public static IReadOnlyList<string> Choices { get; } = [KeepAll, Last3, Last7, DailyWeeklyMonthly];
}

/// <summary>SMB shares of a server (POST: the password travels in the body, never in a wilco address).</summary>
public sealed record CifsSharesRequest
{
    public string Server { get; init; } = "";
    public string? Username { get; init; }
    public string? Password { get; init; }
    public string? Domain { get; init; }

    public override string ToString() =>
        $"{nameof(CifsSharesRequest)} {{ Server = {Server}, Username = {Username}, Domain = {Domain}, Password = {(string.IsNullOrEmpty(Password) ? "(vide)" : "***")} }}";
}

/// <summary>What a node lists to fill in a field (LVM group, pool, CephFS, iSCSI target, SMB share): value, detail, alert.</summary>
public sealed record StorageScanItemDto
{
    public required string Value { get; init; }

    /// <summary>"1.8 TB", "3.4 TB free".</summary>
    public string? Detail { get; init; }

    /// <summary>Yellow alert (degraded ZFS pool…), null: nothing.</summary>
    public string? Warning { get; init; }
}
