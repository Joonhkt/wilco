using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;
using Entities.Validation;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>State of a list read in "Add a storage" (shares, targets, pools, groups): reading, empty, or to choose.</summary>
public enum StoragePick
{
    Reading,
    Empty,
    Choose
}

/// <summary>
///     "Add a storage" (pure core, tested, shared by front end and API): validated request, POST /storage form (without "nodes": the whole
///     cluster), audit text without the password, and reading of GET /nodes/{node}/storage/{id}/status (active or not on a node).
/// </summary>
public static partial class StorageAddRules
{
    /// <summary>Waiting text of a read list: reading, empty ("nothing found"), or choices to make (never "nothing found" with results).</summary>
    public static StoragePick Pick(bool busy, int found) => busy ? StoragePick.Reading : found == 0 ? StoragePick.Empty : StoragePick.Choose;

    /// <summary>Contents of a "file" storage (NFS, SMB, directory), in display order.</summary>
    private static readonly string[] _FileContents = ["images", "rootdir", "backup", "iso", "vztmpl", "snippets", "import"];

    /// <summary>Contents accepted by each type, in display order (iSCSI: set by "use LUNs directly").</summary>
    public static IReadOnlyList<string> ContentsFor(StorageAddType type) => type switch
    {
        StorageAddType.Nfs or StorageAddType.Cifs or StorageAddType.Dir => _FileContents,
        StorageAddType.CephFs => ["backup", "iso", "vztmpl", "snippets", "import"],
        StorageAddType.Rbd or StorageAddType.Lvm or StorageAddType.LvmThin or StorageAddType.ZfsPool => ["images", "rootdir"],
        StorageAddType.Iscsi => ["images"],
        _ => ["backup"]
    };

    /// <summary>Contents ticked by default.</summary>
    public static IReadOnlyList<string> DefaultContents(StorageAddType type) => type switch
    {
        StorageAddType.Nfs or StorageAddType.Cifs => ["images", "backup"],
        StorageAddType.Rbd or StorageAddType.Lvm or StorageAddType.LvmThin or StorageAddType.ZfsPool => ["images", "rootdir"],
        StorageAddType.Iscsi => ["images"],
        _ => ["backup"]
    };

    /// <summary>Type that lives on a node (non-shared directory, LVM, LVM-thin, ZFS): at least one node chosen.</summary>
    public static bool IsLocal(StorageAddRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.Type is StorageAddType.Lvm or StorageAddType.LvmThin or StorageAddType.ZfsPool || request is { Type: StorageAddType.Dir, Shared: false };
    }

    /// <summary>Non-shared directory whose folder wilco creates on each chosen node ("dir-create").</summary>
    public static bool CreatesFolder(StorageAddRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request is { Type: StorageAddType.Dir, CreateFolder: true, Shared: false };
    }

    /// <summary>Type that reaches a server ("Server" field).</summary>
    public static bool HasServer(StorageAddType type) => type is StorageAddType.Nfs or StorageAddType.Pbs or StorageAddType.Cifs;

    /// <summary>"auto" NFS version: no "vers=" option, client and server negotiate (Proxmox default).</summary>
    public const string NfsAuto = "auto";

    /// <summary>Offered NFS versions: "auto" first, then the "vers=" option, most recent first.</summary>
    public static IReadOnlyList<string> NfsVersions { get; } = [NfsAuto, "4.2", "4.1", "4", "3"];

    /// <summary>API port of a PBS.</summary>
    public const int PbsPort = 8007;

    /// <summary>Server: host name or IPv4; null if it is valid.</summary>
    public static string? Server(string? value) =>
        string.IsNullOrWhiteSpace(value) || !ServerRegex().IsMatch(value.Trim()) ? Messages.StorageAdd_Server : null;

    /// <summary>
    ///     Invalid request (null: valid): name, name already taken in the cluster, server, then NFS (share, contents, version) or PBS
    ///     (datastore, user, password, fingerprint, namespace). Empty fingerprint accepted only for a PBS whose certificate is
    ///     recognized by a public authority (<paramref name="certificateTrusted" />: Let's Encrypt or equivalent, renewed on its own).
    /// </summary>
    public static string? Validate(StorageAddRequest request, IReadOnlyCollection<string> existingIds, bool certificateTrusted = false,
        IReadOnlyCollection<string>? clusterNodes = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(existingIds);
        // The name states its rule, like the other fields ("Invalid storage." said neither which one nor why).
        if (ProxmoxValidator.StorageId(request.Id.Trim()) is not null)
            return Messages.StorageAdd_Id;
        if (existingIds.Contains(request.Id.Trim(), StringComparer.OrdinalIgnoreCase))
            return F(Messages.StorageAdd_Taken, request.Id.Trim());
        if (HasServer(request.Type) && Server(request.Server) is { } server)
            return server;
        if (IsLocal(request) && request.Nodes.Count == 0)
            return Messages.StorageAdd_Nodes;
        if (clusterNodes is not null && request.Nodes.FirstOrDefault(n => !clusterNodes.Contains(n, StringComparer.Ordinal)) is { } unknown)
            return F(Messages.StorageAdd_UnknownNode, unknown);
        if (!StorageRetention.Choices.Contains(request.Retention, StringComparer.Ordinal))
            return Messages.StorageAdd_Retention;
        if (request.Type is not (StorageAddType.Pbs or StorageAddType.Iscsi) && ProxmoxValidator.StorageContents(request.Content, ContentsFor(request.Type)) is { } content)
            return content;
        return request.Type switch
        {
            StorageAddType.Nfs => ValidateNfs(request),
            StorageAddType.Pbs => ValidatePbs(request, certificateTrusted),
            StorageAddType.Cifs => ValidateCifs(request),
            StorageAddType.Dir => ProxmoxValidator.StoragePath(request.Path)
                                  ?? (CreatesFolder(request) && !ProxmoxValidator.IsCreatableDir(request.Path?.Trim()) ? Messages.StorageAdd_CreatablePath : null),
            StorageAddType.Lvm => !ProxmoxValidator.IsLvmName(request.VolumeGroup?.Trim()) ? Messages.StorageAdd_VolumeGroup : null,
            StorageAddType.LvmThin => !ProxmoxValidator.IsLvmName(request.VolumeGroup?.Trim()) ? Messages.StorageAdd_VolumeGroup
                : !ProxmoxValidator.IsLvmName(request.ThinPool?.Trim()) ? Messages.StorageAdd_ThinPool : null,
            StorageAddType.ZfsPool => !ProxmoxValidator.IsZfsName(request.Pool?.Trim()) ? Messages.StorageAdd_Pool : ProxmoxValidator.ZfsBlockSize(request.BlockSize),
            StorageAddType.CephFs => !ProxmoxValidator.IsZfsName(request.FsName?.Trim()) ? Messages.StorageAdd_FsName
                : !string.IsNullOrWhiteSpace(request.Subdir) && !ProxmoxValidator.IsAbsolutePath(request.Subdir.Trim()) ? Messages.StorageAdd_Subdir
                : ValidateExternalCeph(request),
            StorageAddType.Rbd => !ProxmoxValidator.IsLvmName(request.Pool?.Trim()) ? Messages.StorageAdd_Pool
                : !string.IsNullOrWhiteSpace(request.Namespace) && !NamespaceRegex().IsMatch(request.Namespace.Trim()) ? Messages.StorageAdd_Namespace
                : ValidateExternalCeph(request),
            _ => ProxmoxValidator.IscsiPortal(request.Portal) ?? ProxmoxValidator.IscsiTarget(request.Target)
        };
    }

    private static string? ValidateCifs(StorageAddRequest request)
    {
        if (ProxmoxValidator.CifsShare(request.Share) is { } share)
            return share;
        if ((ProxmoxValidator.CifsUser(request.Username) ?? ProxmoxValidator.CifsDomain(request.Domain)) is { } account)
            return account;
        if (request.Password is { } password && (password.Length > 256 || password.Any(char.IsControl)))
            return Messages.StorageAdd_Password;
        return string.IsNullOrWhiteSpace(request.Subdir) || ProxmoxValidator.IsAbsolutePath(request.Subdir.Trim()) ? null : Messages.StorageAdd_Subdir;
    }

    /// <summary>External Ceph (monitors typed in): valid monitors and key required; Ceph managed by Proxmox: nothing.</summary>
    private static string? ValidateExternalCeph(StorageAddRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Monitors))
            return null;
        if (ProxmoxValidator.CephMonitors(request.Monitors) is { } monitors)
            return monitors;
        if (!string.IsNullOrWhiteSpace(request.Username) && ProxmoxValidator.CifsUser(request.Username) is not null)
            return Messages.StorageAdd_CifsUser;
        return string.IsNullOrWhiteSpace(request.Keyring) || request.Keyring.Length > 4096 ? Messages.StorageAdd_Keyring : null;
    }

    private static string? ValidateNfs(StorageAddRequest request)
    {
        if (ProxmoxValidator.NfsExport(request.Export) is { } export)
            return export;
        return NfsVersions.Contains(request.NfsVersion, StringComparer.Ordinal) ? null : Messages.StorageAdd_NfsVersion;
    }

    private static string? ValidatePbs(StorageAddRequest request, bool certificateTrusted)
    {
        if (string.IsNullOrWhiteSpace(request.Datastore) || !DatastoreRegex().IsMatch(request.Datastore.Trim()))
            return Messages.StorageAdd_Datastore;
        if (string.IsNullOrWhiteSpace(request.Username) || !PbsUserRegex().IsMatch(request.Username.Trim()))
            return Messages.StorageAdd_Username;
        if (string.IsNullOrEmpty(request.Password) || request.Password.Length > 256 || request.Password.Any(char.IsControl))
            return Messages.StorageAdd_Password;
        if (string.IsNullOrWhiteSpace(request.Fingerprint) ? !certificateTrusted : ProxmoxValidator.TlsFingerprint(request.Fingerprint) is not null)
            return Messages.StorageAdd_Fingerprint;
        if (request.Port is { } port && port is < 1 or > 65535)
            return Messages.StorageAdd_Port;
        if (!string.IsNullOrWhiteSpace(request.Namespace) && !NamespaceRegex().IsMatch(request.Namespace.Trim()))
            return Messages.StorageAdd_Namespace;
        return PbsEncryptionRules.Validate(request);
    }

    /// <summary>
    ///     Fingerprint suggested for a PBS storage: the pinned one of the PBS declared in wilco first (unchanged); otherwise the certificate read, marked
    ///     as recognized when the declared PBS is in "Check" mode or the certificate read is signed by a public authority (Let's Encrypt or
    ///     equivalent): the storage is then added without a fingerprint. Nothing read or declared: the reason.
    /// </summary>
    public static StorageFingerprintDto PbsFingerprint(string? pinned, bool declaredVerify, string? seen, bool seenTrusted, string? failure) =>
        pinned is { Length: > 0 } ? new StorageFingerprintDto { Fingerprint = pinned, FromWilco = true }
        : seen is not null || declaredVerify ? new StorageFingerprintDto { Fingerprint = seen, Trusted = declaredVerify || seenTrusted, Error = seen is null ? failure : null }
        : new StorageFingerprintDto { Error = failure };

    /// <summary>
    ///     POST /storage form: without "nodes", the storage exists on all the nodes of the cluster. Common fields (nodes, disabled,
    ///     retention if backups are a content), then those of the type; an empty optional field is not sent. Local types:
    ///     declaration only (directory: "create-base-path=0", the folder must already exist).
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, string?>> Form(StorageAddRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var form = new List<KeyValuePair<string, string?>> { new("storage", request.Id.Trim()) };
        void Add(string key, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
                form.Add(new(key, value.Trim()));
        }

        var contents = string.Join(',', ContentsFor(request.Type).Where(request.Content.Contains));
        switch (request.Type)
        {
            case StorageAddType.Nfs:
                form.Add(new("type", "nfs"));
                Add("server", request.Server);
                form.Add(new("export", request.Export!.Trim()));
                form.Add(new("content", contents));
                if (request.NfsVersion != NfsAuto)
                    form.Add(new("options", $"vers={request.NfsVersion}"));
                break;
            case StorageAddType.Pbs:
                form.Add(new("type", "pbs"));
                Add("server", request.Server);
                form.Add(new("content", "backup"));
                form.Add(new("datastore", request.Datastore!.Trim()));
                form.Add(new("username", request.Username!.Trim()));
                form.Add(new("password", request.Password));
                // Without a fingerprint (recognized certificate, Let's Encrypt or equivalent): the node checks the certificate with its authorities, nothing
                // breaks at renewal.
                if (ProxmoxValidator.NormalizeFingerprint(request.Fingerprint) is { } fingerprint)
                    form.Add(new("fingerprint", fingerprint.ToLowerInvariant()));
                Add("namespace", request.Namespace);
                if (request.Port is { } port && port != PbsPort)
                    form.Add(new("port", port.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                // Encryption: "autogen" or the pasted key, and the master key; never in an audit text or a log.
                form.AddRange(PbsEncryptionRules.Form(request));
                break;
            case StorageAddType.Cifs:
                form.Add(new("type", "cifs"));
                Add("server", request.Server);
                form.Add(new("share", request.Share!.Trim()));
                Add("username", request.Username);
                // The password as is (spaces included): never trimmed, never logged.
                if (!string.IsNullOrEmpty(request.Password))
                    form.Add(new("password", request.Password));
                Add("domain", request.Domain);
                Add("subdir", request.Subdir);
                form.Add(new("content", contents));
                break;
            case StorageAddType.Dir:
                form.Add(new("type", "dir"));
                form.Add(new("path", request.Path!.Trim()));
                form.Add(new("create-base-path", "0"));
                if (request.Shared)
                    form.Add(new("shared", "1"));
                form.Add(new("content", contents));
                break;
            case StorageAddType.Lvm:
                // Declaration only: the group already exists on the chosen nodes (never "base": no volume created).
                form.Add(new("type", "lvm"));
                form.Add(new("vgname", request.VolumeGroup!.Trim()));
                form.Add(new("content", contents));
                break;
            case StorageAddType.LvmThin:
                form.Add(new("type", "lvmthin"));
                form.Add(new("vgname", request.VolumeGroup!.Trim()));
                form.Add(new("thinpool", request.ThinPool!.Trim()));
                form.Add(new("content", contents));
                break;
            case StorageAddType.ZfsPool:
                form.Add(new("type", "zfspool"));
                form.Add(new("pool", request.Pool!.Trim()));
                if (request.Sparse)
                    form.Add(new("sparse", "1"));
                Add("blocksize", request.BlockSize?.ToLowerInvariant());
                form.Add(new("content", contents));
                break;
            case StorageAddType.CephFs:
                form.Add(new("type", "cephfs"));
                form.Add(new("fs-name", request.FsName!.Trim()));
                Add("subdir", request.Subdir);
                AddExternalCeph(request, form, Add);
                form.Add(new("content", contents));
                break;
            case StorageAddType.Rbd:
                form.Add(new("type", "rbd"));
                form.Add(new("pool", request.Pool!.Trim()));
                if (request.Krbd)
                    form.Add(new("krbd", "1"));
                Add("namespace", request.Namespace);
                AddExternalCeph(request, form, Add);
                form.Add(new("content", contents));
                break;
            default:
                form.Add(new("type", "iscsi"));
                form.Add(new("portal", request.Portal!.Trim()));
                form.Add(new("target", request.Target!.Trim()));
                form.Add(new("content", request.UseLunsDirectly ? "images" : "none"));
                break;
        }

        if (request.Nodes.Count > 0)
            form.Add(new("nodes", string.Join(',', request.Nodes.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))));
        if (!request.Enabled)
            form.Add(new("disable", "1"));
        var backups = request.Type == StorageAddType.Pbs || request.Content.Contains("backup");
        if (backups && request.Retention != StorageRetention.KeepAll)
            form.Add(new("prune-backups", request.Retention));
        return form;
    }

    /// <summary>External Ceph only (monitors typed in): monitors, account ("admin" by default) and key, never trimmed or logged.</summary>
    private static void AddExternalCeph(StorageAddRequest request, List<KeyValuePair<string, string?>> form, Action<string, string?> add)
    {
        if (string.IsNullOrWhiteSpace(request.Monitors))
            return;
        form.Add(new("monhost", string.Join(' ', request.Monitors.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries))));
        add("username", string.IsNullOrWhiteSpace(request.Username) ? "admin" : request.Username);
        form.Add(new("keyring", request.Keyring));
    }

    /// <summary>What is added, in plain words, without the password or the key (job title, audit).</summary>
    public static string Describe(StorageAddRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var nodes = request.Nodes.Count > 0 ? $" ({string.Join(", ", request.Nodes)})" : "";
        return request.Type switch
        {
            StorageAddType.Nfs => $"NFS {request.Server.Trim()}:{request.Export?.Trim()} (vers={request.NfsVersion})",
            StorageAddType.Pbs => $"PBS {request.Server.Trim()}:{request.Datastore?.Trim()}"
                                  + (string.IsNullOrWhiteSpace(request.Namespace) ? "" : $"/{request.Namespace.Trim()}") + $" ({request.Username?.Trim()})"
                                  + (PbsEncryptionRules.Describe(request) is { Length: > 0 } encryption ? $", {encryption}" : ""),
            StorageAddType.Cifs => $"SMB //{request.Server.Trim()}/{request.Share?.Trim()}{request.Subdir?.Trim()}"
                                   + (string.IsNullOrWhiteSpace(request.Username) ? "" : $" ({request.Username.Trim()})"),
            StorageAddType.Dir => $"Répertoire {request.Path?.Trim()}{nodes}",
            StorageAddType.Lvm => $"LVM {request.VolumeGroup?.Trim()}{nodes}",
            StorageAddType.LvmThin => $"LVM-thin {request.VolumeGroup?.Trim()}/{request.ThinPool?.Trim()}{nodes}",
            StorageAddType.ZfsPool => $"ZFS {request.Pool?.Trim()}{nodes}",
            StorageAddType.CephFs => $"CephFS {request.FsName?.Trim()}" + (string.IsNullOrWhiteSpace(request.Monitors) ? "" : $" ({request.Monitors.Trim()})"),
            StorageAddType.Rbd => $"Ceph RBD {request.Pool?.Trim()}" + (string.IsNullOrWhiteSpace(request.Monitors) ? "" : $" ({request.Monitors.Trim()})"),
            _ => $"iSCSI {request.Portal?.Trim()} {request.Target?.Trim()}"
        };
    }

    /// <summary>Storage active on the node according to GET /nodes/{node}/storage/{id}/status (active 0/1, or boolean).</summary>
    public static bool IsActive(System.Text.Json.JsonElement status) =>
        status.ValueKind == System.Text.Json.JsonValueKind.Object && status.TryGetProperty("active", out var active)
        && (active.ValueKind == System.Text.Json.JsonValueKind.True
            || (active.ValueKind == System.Text.Json.JsonValueKind.Number && active.TryGetInt32(out var value) && value == 1));

    [GeneratedRegex(@"^([A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?)(\.[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?)*\z", RegexOptions.CultureInvariant)]
    private static partial Regex ServerRegex();

    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9._-]{0,31}\z", RegexOptions.CultureInvariant)]
    private static partial Regex DatastoreRegex();

    [GeneratedRegex(@"^[A-Za-z0-9._-]{1,64}@[A-Za-z0-9._-]{1,32}(![A-Za-z0-9._-]{1,64})?\z", RegexOptions.CultureInvariant)]
    private static partial Regex PbsUserRegex();

    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9._-]{0,31}(/[A-Za-z0-9_][A-Za-z0-9._-]{0,31}){0,6}\z", RegexOptions.CultureInvariant)]
    private static partial Regex NamespaceRegex();
}
