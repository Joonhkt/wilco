using System.Globalization;
using System.Text.RegularExpressions;

namespace Wilco.FakePve;

/// <summary>
///     Adding a storage in the real format: POST /storage (nfs, pbs; without "nodes": the whole cluster; ID already taken: 500 "storage ID
///     '…' already defined"), GET /nodes/{node}/storage/{storage}/status (active 0/1), GET /nodes/{node}/scan/nfs (path, options). A server
///     in 10.255.x.x does not answer (scan: 500; added storage: active=0); nor does a PBS with password "refuse" (authentication).
///     The password is never kept by the fake (Proxmox stores it in /etc/pve/priv/storage/&lt;id&gt;.pw).
/// </summary>
public sealed partial class FakePveState
{
    /// <summary>PBS password that the fake refuses (storage added, but inactive on each node).</summary>
    public const string RejectedPbsPassword = "refuse";

    /// <summary>Shares that every reachable NFS server advertises.</summary>
    private static readonly string[] _NfsExports = ["/export/backup", "/export/iso", "/export/vm"];

    /// <summary>Cibles qu'annonce tout portail iSCSI joignable.</summary>
    private static readonly string[] _IscsiTargets = ["iqn.2026-01.com.example:vm", "iqn.2026-01.com.example:backup"];

    /// <summary>Shares that every reachable SMB server advertises (name, description).</summary>
    private static readonly (string, string)[] _CifsShares = [("backup", "Sauvegardes"), ("isos", "Images ISO"), ("vm", "")];

    private static bool Unanswered(string server) => server.StartsWith("10.255.", StringComparison.Ordinal);

    /// <summary>Tests: the next POST /storage creates the storage then answers 504 (lost response, timeout).</summary>
    private bool _LoseNextStorageAddAnswer;

    /// <summary>Tests: the storages cannot be listed any more, nor read.</summary>
    internal bool StoragesUnreadable { get; set; }

    private bool _ThenUnreadable;

    internal void LoseNextStorageAddAnswer(bool thenUnreadable = false)
    {
        lock (_Lock)
            (_LoseNextStorageAddAnswer, _ThenUnreadable) = (true, thenUnreadable);
    }

    internal void EnsureStoragesReadable()
    {
        if (StoragesUnreadable)
            throw new FakePveException(596, "Connection timed out");
    }

    internal bool TakeLostStorageAddAnswer()
    {
        lock (_Lock)
        {
            var lost = _LoseNextStorageAddAnswer;
            _LoseNextStorageAddAnswer = false;
            StoragesUnreadable |= lost && _ThenUnreadable;
            return lost;
        }
    }

    /// <summary>
    ///     POST /storage: nfs, pbs or dir ("nodes": limited to these nodes), fields checked like Proxmox. Real response: { storage, type },
    ///     plus <c>config.encryption-key</c> (the key as JSON) when a PBS is encrypted with "autogen"; the storage configuration
    ///     only keeps the fingerprint ("encryption-key") and "master-pubkey" at 1, like Proxmox (the key goes to /etc/pve/priv).
    /// </summary>
    internal Dictionary<string, object?> AddStorage(IReadOnlyDictionary<string, string> form)
    {
        lock (_Lock)
        {
            EnsureAllowed("/storage", "Datastore.Allocate");
            string Need(string key) => form.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
                ? value
                : throw FakePveException.Param($"{key}", $"property is missing and it is not optional");
            var id = Need("storage");
            if (!StorageIdRegex().IsMatch(id))
                throw FakePveException.Param("storage", $"invalid format - storage ID '{id}' contains illegal characters");
            if (_Storages.Any(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase)))
                throw new FakePveException(500, $"create storage failed: storage ID '{id}' already defined");
            var type = Need("type");
            var config = new Dictionary<string, object?>();
            IReadOnlyList<string>? nodes = null;
            if (form.GetValueOrDefault("nodes") is { Length: > 0 } list)
            {
                nodes = list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (nodes.FirstOrDefault(n => _Nodes.All(x => x.Name != n)) is { } unknown)
                    throw FakePveException.Param("nodes", $"no such cluster node '{unknown}'");
            }

            string? Optional(string key) => form.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value : null;
            var shared = true;
            var unreachable = false;
            long total = 8L * 1024 * 1024 * 1024 * 1024;
            string? generatedKey = null;
            switch (type)
            {
                // Local folder (fleecing, "Directory"): absolute path; create-base-path=0: the folder must exist
                // (created by "dir-create" on each node, otherwise inactive where it is missing — here: the whole storage).
                case "dir":
                    var path = Need("path");
                    if (!path.StartsWith('/'))
                        throw FakePveException.Param("path", $"value does not look like a valid absolute path: {path}");
                    config["path"] = path;
                    shared = Optional("shared") == "1";
                    total = 400L << 30;
                    unreachable = Optional("create-base-path") == "0" && path.StartsWith("/mnt/absent", StringComparison.Ordinal);
                    break;
                case "nfs":
                    config["server"] = Need("server");
                    (config["export"], config["path"]) = (Need("export"), $"/mnt/pve/{id}");
                    if (Optional("options") is { } options)
                        config["options"] = options;
                    unreachable = Unanswered((string)config["server"]!);
                    break;
                case "cifs":
                    config["server"] = Need("server");
                    (config["share"], config["path"]) = (Need("share"), $"/mnt/pve/{id}");
                    foreach (var key in new[] { "username", "domain", "subdir" })
                        if (Optional(key) is { } value)
                            config[key] = value;
                    // Like Proxmox: the password goes into /etc/pve/priv/storage/<id>.pw, never into the configuration.
                    unreachable = Unanswered((string)config["server"]!) || Optional("password") == RejectedPbsPassword;
                    break;
                case "pbs":
                    config["server"] = Need("server");
                    (config["datastore"], config["username"]) = (Need("datastore"), Need("username"));
                    var password = Need("password");
                    foreach (var key in new[] { "fingerprint", "namespace", "port" })
                        if (Optional(key) is { } value)
                            config[key] = value;
                    unreachable = Unanswered((string)config["server"]!) || password == RejectedPbsPassword;
                    if (form.GetValueOrDefault("encryption-key") is { Length: > 0 } encryption)
                    {
                        generatedKey = encryption == "autogen" ? FakeEncryptionKey() : encryption;
                        config["encryption-key"] = PastedKeyFingerprint(generatedKey) ?? "1";
                        if (encryption != "autogen")
                            generatedKey = null;
                    }

                    if (form.GetValueOrDefault("master-pubkey") is { Length: > 0 } master)
                    {
                        if (!IsBase64Pem(master))
                            throw new FakePveException(500, "create storage failed: could not decode master public key");
                        config["master-pubkey"] = 1;
                    }
                    break;
                case "iscsi":
                    (config["portal"], config["target"]) = (Need("portal"), Need("target"));
                    unreachable = Unanswered(Need("portal").Split(':')[0]);
                    break;
                case "lvm":
                    config["vgname"] = Need("vgname");
                    shared = false;
                    break;
                case "lvmthin":
                    (config["vgname"], config["thinpool"]) = (Need("vgname"), Need("thinpool"));
                    shared = false;
                    break;
                case "zfspool":
                    config["pool"] = Need("pool");
                    shared = false;
                    break;
                case "rbd":
                    config["pool"] = Need("pool");
                    if (Optional("monhost") is { } rbdMonitors)
                        config["monhost"] = rbdMonitors;
                    break;
                case "cephfs":
                    config["fs-name"] = Need("fs-name");
                    if (Optional("monhost") is { } fsMonitors)
                        config["monhost"] = fsMonitors;
                    break;
                default:
                    throw FakePveException.Param("type", $"value '{type}' does not have a value in the enumeration");
            }

            _Storages.Add(new FakeStorage
            {
                Id = id, Type = type, Shared = shared, Content = form.GetValueOrDefault("content") ?? "images", Total = total, Config = config,
                Unreachable = unreachable, Nodes = nodes, Disabled = Optional("disable") == "1", Prune = Optional("prune-backups")
            });
            var created = new Dictionary<string, object?> { ["storage"] = id, ["type"] = type };
            if (generatedKey is not null)
                created["config"] = new Dictionary<string, object?> { ["encryption-key"] = generatedKey };
            return created;
        }
    }

    /// <summary>Key that the fake "generates" (proxmox-backup-client key create --kdf none): 32 bytes, fingerprint derived from the key.</summary>
    private static string FakeEncryptionKey()
    {
        var data = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
        var fingerprint = string.Join(':', System.Security.Cryptography.SHA256.HashData(data).Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
        var now = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ssK", CultureInfo.InvariantCulture);
        return System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["kdf"] = null, ["created"] = now, ["modified"] = now, ["data"] = Convert.ToBase64String(data), ["fingerprint"] = fingerprint
        });
    }

    /// <summary>Pasted key: refused like Proxmox if it is not a JSON with "data"; its fingerprint, otherwise null.</summary>
    private static string? PastedKeyFingerprint(string key)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(key);
            if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object && doc.RootElement.TryGetProperty("data", out _))
                return doc.RootElement.TryGetProperty("fingerprint", out var f) ? f.GetString() : null;
        }
        catch (System.Text.Json.JsonException)
        {
        }

        throw new FakePveException(500, "create storage failed: Value does not seems like a valid, JSON formatted encryption key!");
    }

    private static bool IsBase64Pem(string value)
    {
        try
        {
            return System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(value)).Contains("PUBLIC KEY-----", StringComparison.Ordinal);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>GET /nodes/{node}/scan/cifs: shares of the server; password "refuse": 500 like Proxmox (NT_STATUS_LOGON_FAILURE).</summary>
    internal List<Dictionary<string, object?>> ScanCifs(string node, string? server, string? password)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            if (string.IsNullOrWhiteSpace(server))
                throw FakePveException.Param("server", "property is missing and it is not optional");
            if (Unanswered(server))
                throw new FakePveException(500, $"command '/usr/bin/smbclient -m smb3 -d 0 -L {server} -N' failed: exit code 1");
            if (password == RejectedPbsPassword)
                throw new FakePveException(500, "session setup failed: NT_STATUS_LOGON_FAILURE");
            // An error that quotes the request as it was sent (percent-encoded).
            if (password?.StartsWith("écho", StringComparison.Ordinal) == true)
                throw new FakePveException(500, $"proxy error on scan/cifs?password={Uri.EscapeDataString(password)}");
            return [.. _CifsShares
                .Select(s => new Dictionary<string, object?> { ["share"] = s.Item1, ["description"] = s.Item2 })];
        }
    }

    /// <summary>GET /nodes/{node}/scan/iscsi: targets advertised by the portal; unreachable: 500.</summary>
    internal List<Dictionary<string, object?>> ScanIscsi(string node, string? portal)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            if (string.IsNullOrWhiteSpace(portal))
                throw FakePveException.Param("portal", "property is missing and it is not optional");
            if (Unanswered(portal.Split(':')[0]))
                throw new FakePveException(500, $"command '/usr/bin/iscsiadm --mode discovery --type sendtargets --portal {portal}' failed: exit code 4");
            var full = portal.Contains(':', StringComparison.Ordinal) ? portal : $"{portal}:3260";
            return [.. _IscsiTargets
                .Select(t => new Dictionary<string, object?> { ["target"] = t, ["portal"] = full })];
        }
    }

    /// <summary>GET /nodes/{node}/scan/lvm and …/scan/lvmthin: a "vg-data" group with a "data" thin pool.</summary>
    internal List<Dictionary<string, object?>> ScanLvm(string node, string? vg)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            return vg is null
                ? [new Dictionary<string, object?> { ["vg"] = "vg-data", ["size"] = 1800L << 30, ["free"] = 200L << 30 }]
                : vg == "vg-data"
                    ? [new Dictionary<string, object?> { ["lv"] = "data", ["lv_size"] = 1600L << 30, ["used"] = 352L << 30, ["lv_type"] = "t" }]
                    : [];
        }
    }

    /// <summary>GET /nodes/{node}/disks/directory: folders mounted by Proxmox (a disk under /mnt/pve).</summary>
    internal List<Dictionary<string, object?>> DiskDirectories(string node)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            return [new Dictionary<string, object?> { ["path"] = "/mnt/pve/archives", ["device"] = "/dev/sdb1", ["type"] = "xfs", ["options"] = "defaults", ["unitfile"] = "/etc/systemd/system/mnt-pve-archives.mount" }];
        }
    }

    /// <summary>For the tests: configuration of a storage as GET /storage/{storage} returns it, as JSON.</summary>
    public string StorageConfigText(string id) => System.Text.Json.JsonSerializer.Serialize(StorageConfig(id));

    /// <summary>GET /nodes/{node}/storage/{storage}/status.</summary>
    internal Dictionary<string, object?> StorageStatus(string node, string id)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            var s = _Storages.FirstOrDefault(x => x.Id == id && x.IsOn(node)) ?? throw new FakePveException(500, $"storage '{id}' does not exist");
            var used = s.Unreachable ? 0 : UsedOn(s, node);
            return new Dictionary<string, object?>
            {
                ["type"] = s.Type, ["content"] = s.Content, ["active"] = s.Unreachable || s.Disabled ? 0 : 1, ["enabled"] = s.Disabled ? 0 : 1, ["shared"] = s.Shared ? 1 : 0,
                ["total"] = s.Unreachable ? 0 : s.Total, ["used"] = used, ["avail"] = s.Unreachable ? 0 : s.Total - used
            };
        }
    }

    /// <summary>GET /nodes/{node}/scan/nfs: shares advertised by showmount; server unreachable: 500 like Proxmox.</summary>
    internal List<Dictionary<string, object?>> ScanNfs(string node, string? server)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            if (string.IsNullOrWhiteSpace(server))
                throw FakePveException.Param("server", "property is missing and it is not optional");
            if (Unanswered(server))
                throw new FakePveException(500, $"command '/sbin/showmount --no-headers --exports {server}' failed: exit code 1");
            var clients = string.Create(CultureInfo.InvariantCulture, $"{SiteNet(Options.Seed, 0)}.0/24");
            return _NfsExports.Select(path => new Dictionary<string, object?> { ["path"] = path, ["options"] = clients }).ToList();
        }
    }

    [GeneratedRegex(@"^[a-z][a-z0-9\-_.]*[a-z0-9]$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex StorageIdRegex();
}

/// <summary>Routes for adding a storage (FakePveState.StorageAdd).</summary>
internal static class FakePveStorageAddApi
{
    public static void Map(RouteGroupBuilder api, FakePveState state)
    {
        api.MapPost("/storage", async (HttpRequest request) =>
        {
            var created = state.AddStorage(await FakePveApp.FormAsync(request));
            if (state.TakeLostStorageAddAnswer())
                throw new FakePveException(504, "gateway timeout");
            return FakePveApp.Data(created);
        });
        api.MapGet("/nodes/{node}/storage/{storage}/status", (string node, string storage) => FakePveApp.Data(state.StorageStatus(node, storage)));
        api.MapGet("/nodes/{node}/scan/nfs", (string node, string? server) => FakePveApp.Data(state.ScanNfs(node, server)));
        api.MapGet("/nodes/{node}/scan/cifs", (string node, string? server, string? password) => FakePveApp.Data(state.ScanCifs(node, server, password)));
        api.MapGet("/nodes/{node}/scan/iscsi", (string node, string? portal) => FakePveApp.Data(state.ScanIscsi(node, portal)));
        api.MapGet("/nodes/{node}/scan/lvm", (string node) => FakePveApp.Data(state.ScanLvm(node, null)));
        api.MapGet("/nodes/{node}/scan/lvmthin", (string node, string? vg) => FakePveApp.Data(state.ScanLvm(node, vg ?? "")));
        api.MapGet("/nodes/{node}/disks/directory", (string node) => FakePveApp.Data(state.DiskDirectories(node)));
    }
}
