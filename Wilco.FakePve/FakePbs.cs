using System.Globalization;
using System.Text;

namespace Wilco.FakePve;

/// <summary>
///     Fake Proxmox Backup Server 4, in the real format of its API: "backups" datastore with one namespace per cluster (VMs and CTs of the fake
///     clusters, including VM 106 of the first one with an inconsistent owner) and a root of old backups with 6-digit VMIDs
///     (undeclared cluster, including ct/103049 owned by root@pam); "archive" datastore almost full, in read-only maintenance; ~28
///     daily, weekly and monthly snapshots per group; jobs (prune, verification, sync, GC); tasks.
///     Two tokens: the application's one (Audit role on /, RemoteAudit on /remote, DatastoreAdmin on /datastore, Admin on
///     /system/tasks to stop other people's tasks, minus the privileges of FAKEPVE_DENY) and
///     <see cref="RestrictedTokenId" />, without any right: empty lists and 403, like a token that was not given any ACL.
/// </summary>
public sealed partial class FakePbsState
{
    /// <summary>Token without ACL (same secret as the application's one), for the tests of the rights diagnostics.</summary>
    public const string RestrictedTokenId = "nopriv@pbs!wilco";

    /// <summary>User of the PVE storages of type "pbs": normal owner of the groups.</summary>
    public const string BackupUser = "bkp@pbs";

    /// <summary>
    ///     Token of the "pbs" storage of the fake PVEs (same secret): it stands in for user <see cref="BackupUser" />, DatastoreBackup role
    ///     (Datastore.Backup on /datastore); the fake PVE reads and writes its backups with it (<c>FakePbsLink</c>).
    /// </summary>
    public const string BackupTokenId = BackupUser + "!pve";

    internal const string AuthIdKey = "fakepbs-auth-id";
    private const string Node = "pbs";
    private const string Backups = "backups";
    private const string Archive = "archive";
    private const string RootUser = "root@pam";

    /// <summary>Notes of the groups of the host configuration (backed up every night by wilco).</summary>
    private const string HostConfigComment = "Configuration de l'hôte (wilco)";

    /// <summary>"Audit" role of PBS: it does not give Remote.Audit ("RemoteAudit" role).</summary>
    private static readonly string[] _AuditPrivileges = ["Sys.Audit", "Datastore.Audit"];

    /// <summary>"RemoteAudit" role of PBS, granted on /remote.</summary>
    private static readonly string[] _RemoteAuditPrivileges = ["Remote.Audit"];

    private static readonly string[] _DatastoreAdminPrivileges =
        ["Datastore.Audit", "Datastore.Modify", "Datastore.Read", "Datastore.Verify", "Datastore.Backup", "Datastore.Prune"];

    /// <summary>"Admin" role of PBS (all privileges), granted on /system/tasks only: Sys.Modify to stop other people's tasks.</summary>
    private static readonly string[] _AdminPrivileges =
    [
        "Sys.Audit", "Sys.Modify", "Sys.PowerManagement", "Sys.PowerMgmt", "Sys.Console", "Datastore.Audit", "Datastore.Modify", "Datastore.Read", "Datastore.Verify",
        "Datastore.Backup", "Datastore.Prune", "Permissions.Modify", "Remote.Audit", "Remote.Modify", "Remote.Read", "Tape.Audit", "Tape.Modify",
        "Tape.Write", "Tape.Read", "Realm.Allocate"
    ];

    private readonly Lock _Lock = new();
    private readonly List<FakeStore> _Stores = [];
    private readonly List<FakeGroup> _Groups = [];
    private readonly List<FakeTask> _Tasks = [];
    private readonly Dictionary<string, string> _LastGc = new(StringComparer.Ordinal);

    // Deleted backups, changed protections and notes: key "datastore|ns|type|id|unix time".
    private readonly HashSet<string> _DeletedSnapshots = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _ProtectedSnapshots = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _SnapshotNotes = new(StringComparer.Ordinal);

    // Backups written by a fake PVE (POST …/fake-backup), newest first, per group "datastore|ns|type|id"; groups born
    // this way (without the generated backups).
    private readonly Dictionary<string, List<FakePushed>> _Pushed = new(StringComparer.Ordinal);
    private readonly HashSet<string> _PushedGroups = new(StringComparer.Ordinal);
    private readonly DateTimeOffset _Now = DateTimeOffset.UtcNow;
    private int _Counter;

    public FakePbsState(FakePveOptions options)
    {
        Options = options;
        _Stores.Add(new FakeStore(Backups, 24L << 40, 14L << 40, 210, "Sauvegardes quotidiennes des clusters", null, 9.6));
        // Live demo: "archive" at 69%, without maintenance, GC and verification succeeded; only the off-site sync fails.
        _Stores.Add(options.LiveDemo
            ? new FakeStore(Archive, 32L << 40, 22L << 40, 420, "Archives longue durée", null, 3.1)
            : new FakeStore(Archive, 32L << 40, 29L << 40, 20, "Archives longue durée", "type=read-only,message=\"Migration vers la nouvelle baie\"", 3.1));
        SeedGroups();
        SeedTasks();
    }

    public FakePveOptions Options { get; }

    /// <summary>Simulated wilco-maint script of the PBS (wilco maintenance SSH key): performance governor, nag banner present.</summary>
    internal FakeNodeShell Shell => field ??= new FakeNodeShell(Node, "pbs", Options.SshScriptVersion, "performance", ["performance", "powersave"], new FakeRouteSite(1, 20, 0));

    /// <summary>Node keys authorized for root by "qnetd-install" and not yet removed.</summary>
    public int QnetdKeys { get; private set; }

    /// <summary>
    ///     Command of the maintenance SSH key played without SSH on the PBS: "upgrade" (nothing to install, the nag banner comes back with
    ///     proxmox-widget-toolkit), "ha-enable" / "ha-disable" absent from a PBS; the others by the simulated script. Fixed host fingerprint.
    /// </summary>
    internal object FakeSsh(string? command, string? input = null)
    {
        const string hostKey = "SHA256:fake-pbs-host-key";
        switch (command)
        {
            case "upgrade":
                Shell.ToolkitReinstalled();
                return new { exit = 0, hostKey, output = new[] { "Reading package lists...", "0 upgraded, 0 newly installed, 0 to remove and 0 not upgraded." } };
            case "ha-enable" or "ha-disable":
                return new { exit = 127, hostKey, output = new[] { "ha-manager: not found" } };
            // The PBS hosting the qnetd; the node keys authorized for root, then removed.
            case not null when command.StartsWith("qnetd-install ", StringComparison.Ordinal) && Shell.Version >= 54:
                QnetdKeys = command["qnetd-install ".Length..].Split(',').Length;
                return new { exit = 0, hostKey, output = new[] { "qnetd=installed", "keys=added" } };
            case "qnetd-remove keys" or "qnetd-remove purge" when Shell.Version >= 54:
                QnetdKeys = 0;
                return new { exit = 0, hostKey, output = new[] { command == "qnetd-remove purge" ? "qnetd=removed" : "keys=removed" } };
            default:
                var answer = Shell.Run(command, input);
                return new { exit = answer.Exit, hostKey, output = answer.Output.ToArray() };
        }
    }

    /// <summary>Authenticates the request (application token or token without rights) and keeps its identity for the checks.</summary>
    public static bool Authenticate(HttpContext context, FakePveOptions options)
    {
        var header = context.Request.Headers.Authorization.ToString();
        foreach (var id in new[] { options.TokenId, RestrictedTokenId, BackupTokenId, ProvisioningTokenId })
        {
            if (!string.Equals(header, $"PBSAPIToken={id}:{options.TokenSecret}", StringComparison.Ordinal))
                continue;
            context.Items[AuthIdKey] = id;
            return true;
        }

        return false;
    }

    internal static string AuthId(HttpContext context) => context.Items[AuthIdKey] as string ?? "";

    // ------------------------------------------------------------------ droits

    /// <summary>Effective privileges of an identity on an ACL path.</summary>
    private HashSet<string> PrivilegesAt(string authId, string path)
    {
        var privileges = new HashSet<string>(StringComparer.Ordinal);
        if (authId == BackupTokenId && (path == "/datastore" || path.StartsWith("/datastore/", StringComparison.Ordinal)))
            privileges.Add("Datastore.Backup");
        // PBS identities: account creation token, Admin role on /access only.
        if (authId == ProvisioningTokenId && (path == "/access" || path.StartsWith("/access/", StringComparison.Ordinal)))
            privileges.UnionWith(["Sys.Audit", "Permissions.Modify"]);
        if (authId != Options.TokenId)
            return privileges;
        privileges.UnionWith(_AuditPrivileges);
        if (path == "/remote" || path.StartsWith("/remote/", StringComparison.Ordinal))
            privileges.UnionWith(_RemoteAuditPrivileges);
        if (path == "/datastore" || path.StartsWith("/datastore/", StringComparison.Ordinal))
            privileges.UnionWith(_DatastoreAdminPrivileges);
        if (path == "/system/tasks")
            privileges.UnionWith(_AdminPrivileges);
        // Jobs and Datastores tabs: remotes, datastores and disks managed by the application token.
        if (path == "/remote" || path.StartsWith("/remote/", StringComparison.Ordinal))
            privileges.UnionWith(["Remote.Modify", "Remote.Read"]);
        if (path == "/datastore")
            privileges.Add("Datastore.Allocate");
        if (path == "/system/disks")
            privileges.UnionWith(["Sys.Audit", "Sys.Modify"]);
        // Sync between two PBS: read account, its token and its role set by the application token on the source.
        if (path == "/access/users")
            privileges.UnionWith(["Sys.Audit", "Permissions.Modify"]);
        if (path == "/access/acl")
            privileges.Add("Permissions.Modify");
        // Reboot, shut down: Sys.PowerManagement on /system/status (Admin role on this path on PBS; Sys.Modify remains for /system/tasks only).
        if (path == "/system/status")
            privileges.Add("Sys.PowerManagement");
        privileges.ExceptWith(Options.DeniedPrivileges);
        return privileges;
    }

    private bool Can(string authId, string path, params string[] anyOf) => anyOf.Any(PrivilegesAt(authId, path).Contains);

    /// <summary>PBS refusal: 403 "permission check failed".</summary>
    private void Require(string authId, string path, params string[] anyOf)
    {
        if (!Can(authId, path, anyOf))
            throw new FakePveException(403, "permission check failed");
    }

    /// <summary>GET /access/permissions: path → { privilege: propagated } (booleans), for a given path or the default paths.</summary>
    internal Dictionary<string, object?> Permissions(string authId, string? path)
    {
        var paths = path is { Length: > 0 } ? [path] : new[] { "/", "/access", "/datastore", "/remote", "/system" };
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var p in paths)
        {
            var privileges = PrivilegesAt(authId, p);
            if (privileges.Count > 0)
                map[p] = privileges.Order(StringComparer.Ordinal).ToDictionary(x => x, _ => (object?)true);
        }

        return map;
    }

    // ------------------------------------------------------------------ datastores

    internal List<Dictionary<string, object?>> DatastoreUsage(string authId)
    {
        lock (_Lock)
        {
            Tick();
            return VisibleStores(authId).Select(s => new Dictionary<string, object?>
            {
                ["store"] = s.Name, ["total"] = s.Total, ["used"] = s.Used, ["avail"] = s.Total - s.Used,
                ["estimated-full-date"] = _Now.AddDays(s.FullInDays).ToUnixTimeSeconds()
            }).ToList();
        }
    }

    /// <summary>GET /admin/datastore: visible datastores, comment, maintenance mode (configuration format).</summary>
    internal List<Dictionary<string, object?>> DatastoreList(string authId)
    {
        lock (_Lock)
        {
            return VisibleStores(authId).Select(s => new Dictionary<string, object?> { ["store"] = s.Name, ["comment"] = s.Comment, ["maintenance"] = s.Maintenance })
                .ToList();
        }
    }

    internal Dictionary<string, object?> DatastoreStatus(string authId, string store)
    {
        lock (_Lock)
        {
            var s = EnsureStore(authId, store);
            var groups = _Groups.Where(g => g.Store == store).ToList();

            Dictionary<string, object?> Counts(string type)
            {
                var ofType = groups.Where(g => g.Type == type).ToList();
                return new Dictionary<string, object?> { ["groups"] = ofType.Count, ["snapshots"] = ofType.Sum(g => Times(g).Count) };
            }

            return new Dictionary<string, object?>
            {
                ["total"] = s.Total, ["used"] = s.Used, ["avail"] = s.Total - s.Used,
                ["gc-status"] = new Dictionary<string, object?>
                {
                    ["upid"] = _LastGc.GetValueOrDefault(store), ["index-file-count"] = groups.Sum(g => Times(g).Count),
                    ["index-data-bytes"] = (long)(s.Used * s.Dedup), ["disk-bytes"] = s.Used, ["disk-chunks"] = s.Used >> 22,
                    ["removed-bytes"] = 12L << 30, ["pending-bytes"] = 3L << 30
                },
                ["counts"] = new Dictionary<string, object?> { ["vm"] = Counts("vm"), ["ct"] = Counts("ct"), ["host"] = Counts("host") }
            };
        }
    }

    /// <summary>GET /admin/datastore/{store}/namespace: the root ("") then each namespace that contains groups.</summary>
    internal List<Dictionary<string, object?>> Namespaces(string authId, string store)
    {
        lock (_Lock)
        {
            EnsureStore(authId, store);
            return _Groups.Where(g => g.Store == store).Select(g => g.Ns).Append("").Concat(CreatedNamespaces(store)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
                .Select(ns => new Dictionary<string, object?> { ["ns"] = ns }).ToList();
        }
    }

    internal List<Dictionary<string, object?>> Groups(string authId, string store, string? ns)
    {
        lock (_Lock)
        {
            EnsureStore(authId, store);
            return _Groups.Where(g => g.Store == store && g.Ns == (ns ?? "")).Select(g =>
            {
                var times = Times(g);
                return new Dictionary<string, object?>
                {
                    ["backup-type"] = g.Type, ["backup-id"] = g.Id, ["last-backup"] = times[0].ToUnixTimeSeconds(), ["backup-count"] = times.Count,
                    ["files"] = Files(g.Type).Select(f => f.Name).ToArray(), ["owner"] = g.Owner, ["comment"] = g.Comment
                };
            }).ToList();
        }
    }

    internal List<Dictionary<string, object?>> Snapshots(string authId, string store, string? ns, string? type, string? id)
    {
        lock (_Lock)
        {
            // Unknown datastore: the real PBS answers 400 "Bad Request", without any other detail.
            if (_Stores.All(s => s.Name != store))
                throw new FakePveException(400, "Bad Request");
            EnsureStore(authId, store);
            var list = new List<Dictionary<string, object?>>();
            foreach (var g in _Groups.Where(g => g.Store == store && g.Ns == (ns ?? "") && (type is null || g.Type == type) && (id is null || g.Id == id)))
            {
                var times = AllTimes(g);
                var pushed = Pushed(g);
                for (var i = 0; i < times.Count; i++)
                {
                    if (_DeletedSnapshots.Contains(SnapshotKey(g, times[i])))
                        continue;
                    // Written by a fake PVE: its size and note, not verified yet; otherwise generated (j: rank among the generated ones).
                    var j = i - pushed.Count;
                    var size = j < 0 ? pushed[i].Size
                        : ShowcaseVmId(g) is { } vmid ? FakeBackupPlan.Size(vmid, j) / (g.Type == "ct" ? 4 : 1) : g.Size + j % 3 * (g.Size / 100);
                    var verification = j < 0 ? null : Verification(g, j);
                    var comment = j < 0 ? pushed[i].Notes ?? "" : j == 0 && g.Comment is not null ? g.Comment : "Sauvegarde nocturne";
                    list.Add(new Dictionary<string, object?>
                    {
                        ["backup-type"] = g.Type, ["backup-id"] = g.Id, ["backup-time"] = times[i].ToUnixTimeSeconds(),
                        ["comment"] = _SnapshotNotes.GetValueOrDefault(SnapshotKey(g, times[i])) ?? comment,
                        ["verification"] = verification is null
                            ? null
                            : new Dictionary<string, object?>
                            {
                                ["state"] = verification,
                                ["upid"] = string.Create(CultureInfo.InvariantCulture,
                                    $"UPID:{Node}:00001000:00002000:00000010:{times[i].AddHours(6).ToUnixTimeSeconds():X8}:verificationjob:{store}:{RootUser}:")
                            },
                        ["files"] = Files(g.Type)
                            .Select(f => new Dictionary<string, object?> { ["filename"] = f.Name, ["size"] = f.Ratio * size / 100, ["crypt-mode"] = "none" })
                            .ToList(),
                        ["size"] = size, ["owner"] = g.Owner, ["protected"] = IsProtected(g, times, i)
                    });
                }
            }

            return list;
        }
    }

    /// <summary>GET /admin/datastore/{store}/gc: status of the last GC.</summary>
    internal Dictionary<string, object?> GcStatus(string authId, string store)
    {
        lock (_Lock)
        {
            var s = EnsureStore(authId, store);
            Tick();
            return new Dictionary<string, object?>
            {
                ["upid"] = _LastGc.GetValueOrDefault(store), ["disk-bytes"] = s.Used, ["index-data-bytes"] = (long)(s.Used * s.Dedup),
                ["removed-bytes"] = 12L << 30
            };
        }
    }

    // ------------------------------------------------------------------ jobs

    internal List<Dictionary<string, object?>> Jobs(string authId, string type)
    {
        // Reentrant lock: SaveJob, RunJob and RunPrune already hold it; the reads of the API endpoint did not ("Collection was modified").
        lock (_Lock)
        {
            return JobsLocked(authId, type);
        }
    }

    private List<Dictionary<string, object?>> JobsLocked(string authId, string type)
    {
        var now = DateTimeOffset.UtcNow;
        List<Dictionary<string, object?>> jobs = type switch
        {
            "verify" =>
            [
                Job("v-backups-weekly", Backups, null, "sat 03:00", "OK", now.AddDays(-2), now.AddDays(5)),
                Job("v-archive", Archive, null, "monthly", Options.LiveDemo ? "OK" : "TASK ERROR: verification failed - please check the log for details",
                    now.AddDays(-11), now.AddDays(19))
            ],
            "prune" =>
            [
                .. new[] { Job("p-backups-root", Backups, "", "daily", "OK", now.AddHours(-20), now.AddHours(4)) }
                    .Concat(Options.PbsNamespaces.Select(ns => Job($"p-{ns}", Backups, ns, "daily", "OK", now.AddHours(-19), now.AddHours(5))))
                    .Select(j => new Dictionary<string, object?>(j) { ["keep-daily"] = 14, ["keep-weekly"] = 8, ["keep-monthly"] = 6 })
            ],
            "sync" =>
            [
                new Dictionary<string, object?>(Job("s-offsite", Archive, null, "sun 01:00", "TASK ERROR: remote 'offsite' unreachable (connection refused)",
                    now.AddDays(-4), now.AddDays(3))) { ["remote"] = "offsite", ["remote-store"] = Backups, ["remove-vanished"] = false }
            ],
            "gc" => _Stores.Select(s => new Dictionary<string, object?>
            {
                ["store"] = s.Name, ["schedule"] = "daily",
                ["last-run-state"] = s.Name == Archive && !Options.LiveDemo ? "TASK ERROR: no space left on device" : "OK",
                ["last-run-endtime"] = now.AddHours(s.Name == Archive ? -9 : -10).ToUnixTimeSeconds(), ["last-run-upid"] = _LastGc.GetValueOrDefault(s.Name),
                ["next-run"] = now.AddHours(14).ToUnixTimeSeconds(), ["duration"] = 2400, ["removed-bytes"] = 12L << 30, ["pending-bytes"] = 3L << 30
            }).ToList(),
            _ => throw new FakePveException(404, $"Path '/api2/json/admin/{type}' not found.")
        };
        // Jobs created, modified or deleted through the API (Jobs tab).
        jobs = ApplyJobConfig(type, jobs);
        // Like PBS: a job whose datastore the token cannot see is not listed.
        return jobs.Where(j => Can(authId, $"/datastore/{j["store"]}", "Datastore.Audit")).ToList();
    }

    // ------------------------------------------------------------------ actions

    /// <summary>
    ///     DELETE /admin/datastore/{store}/groups (backup-type, backup-id, ns): the group and its backups removed, Datastore.Modify (or
    ///     Datastore.Prune); protected backups: like PBS (BackupGroup::destroy), the others are removed anyway, then
    ///     refusal (error-on-protected) and group kept. PBS 4 response: the count.
    /// </summary>
    internal Dictionary<string, object?> DeleteGroup(string authId, string store, string? ns, string? type, string? id)
    {
        lock (_Lock)
        {
            EnsureStore(authId, store);
            Require(authId, $"/datastore/{store}", "Datastore.Modify", "Datastore.Prune");
            var group = _Groups.FirstOrDefault(g => g.Store == store && g.Ns == (ns ?? "") && g.Type == type && g.Id == id)
                        ?? throw new FakePveException(400, $"backup group '{type}/{id}' does not exist");
            var all = AllTimes(group);
            var alive = Enumerable.Range(0, all.Count).Where(i => !_DeletedSnapshots.Contains(SnapshotKey(group, all[i]))).ToList();
            if (alive.Any(i => IsProtected(group, all, i)))
            {
                foreach (var i in alive.Where(i => !IsProtected(group, all, i)))
                    _DeletedSnapshots.Add(SnapshotKey(group, all[i]));
                throw new FakePveException(400, "could not remove empty group directory due to protected snapshots");
            }
            var count = Times(group).Count;
            RemoveGroup(group);
            return new Dictionary<string, object?> { ["removed-groups"] = 1, ["removed-snapshots"] = count, ["protected-snapshots"] = 0 };
        }
    }

    /// <summary>DELETE /admin/datastore/{store}/snapshots: one backup removed (Datastore.Modify or Prune); protected: refused. Last one: group removed.</summary>
    internal object? DeleteSnapshot(string authId, string store, string? ns, string? type, string? id, long time)
    {
        lock (_Lock)
        {
            EnsureStore(authId, store);
            Require(authId, $"/datastore/{store}", "Datastore.Modify", "Datastore.Prune");
            var (group, all, index) = FindSnapshot(store, ns, type, id, time);
            if (IsProtected(group, all, index))
                throw new FakePveException(400, $"cannot remove protected snapshot '{type}/{id}/{time}'");
            var hex = string.Create(CultureInfo.InvariantCulture, $"{type}/{id}/{time:X8}");
            if (_Tasks.Any(t => t is { Type: "reader", Finished: false } && t.Id.EndsWith(hex, StringComparison.Ordinal)))
                throw new FakePveException(400, $"unable to acquire lock on snapshot directory - possibly running or in use");
            _DeletedSnapshots.Add(SnapshotKey(group, all[index]));
            if (Times(group).Count == 0)
                RemoveGroup(group);
            return null;
        }
    }

    /// <summary>PUT /admin/datastore/{store}/protected: protection set or removed (Datastore.Modify).</summary>
    internal object? SetProtected(string authId, string store, IReadOnlyDictionary<string, string> form)
    {
        lock (_Lock)
        {
            EnsureStore(authId, store);
            Require(authId, $"/datastore/{store}", "Datastore.Modify");
            var (group, all, index) = FindSnapshot(store, form.GetValueOrDefault("ns"), form.GetValueOrDefault("backup-type"), form.GetValueOrDefault("backup-id"),
                long.Parse(form.GetValueOrDefault("backup-time") ?? "0", CultureInfo.InvariantCulture));
            _ProtectedSnapshots[SnapshotKey(group, all[index])] = form.GetValueOrDefault("protected") is "true" or "1";
            return null;
        }
    }

    /// <summary>PUT /admin/datastore/{store}/notes: note of a backup (Datastore.Modify).</summary>
    internal object? SetNotes(string authId, string store, IReadOnlyDictionary<string, string> form)
    {
        lock (_Lock)
        {
            EnsureStore(authId, store);
            Require(authId, $"/datastore/{store}", "Datastore.Modify");
            var (group, all, index) = FindSnapshot(store, form.GetValueOrDefault("ns"), form.GetValueOrDefault("backup-type"), form.GetValueOrDefault("backup-id"),
                long.Parse(form.GetValueOrDefault("backup-time") ?? "0", CultureInfo.InvariantCulture));
            _SnapshotNotes[SnapshotKey(group, all[index])] = form.GetValueOrDefault("notes") ?? "";
            return null;
        }
    }

    /// <summary>POST /admin/datastore/{store}/change-owner: new owner of the group (Datastore.Modify).</summary>
    internal object? ChangeOwner(string authId, string store, IReadOnlyDictionary<string, string> form)
    {
        lock (_Lock)
        {
            EnsureStore(authId, store);
            Require(authId, $"/datastore/{store}", "Datastore.Modify");
            var (type, id) = (form.GetValueOrDefault("backup-type"), form.GetValueOrDefault("backup-id"));
            var index = _Groups.FindIndex(g => g.Store == store && g.Ns == (form.GetValueOrDefault("ns") ?? "") && g.Type == type && g.Id == id);
            if (index < 0)
                throw new FakePveException(400, $"backup group '{type}/{id}' does not exist");
            _Groups[index] = _Groups[index] with { Owner = form.GetValueOrDefault("new-owner") ?? "" };
            return null;
        }
    }

    /// <summary>
    ///     POST /admin/datastore/{store}/fake-backup (outside the API, demo): backup written by a fake PVE (ns, backup-type, backup-id,
    ///     backup-time, size, notes, protected), as its backup connection would do (Datastore.Backup): the group is born in the name of
    ///     <see cref="BackupUser" />; a group of another owner: refused like PBS. The same time twice: nothing more.
    /// </summary>
    internal object? PushBackup(string authId, string store, IReadOnlyDictionary<string, string> form)
    {
        lock (_Lock)
        {
            EnsureStore(authId, store);
            Require(authId, $"/datastore/{store}", "Datastore.Backup");
            var ns = form.GetValueOrDefault("ns") ?? "";
            var type = form.GetValueOrDefault("backup-type");
            var id = form.GetValueOrDefault("backup-id");
            if (type is not ("vm" or "ct") || string.IsNullOrEmpty(id)
                || !long.TryParse(form.GetValueOrDefault("backup-time"), NumberStyles.None, CultureInfo.InvariantCulture, out var unix)
                || !long.TryParse(form.GetValueOrDefault("size"), NumberStyles.None, CultureInfo.InvariantCulture, out var size))
                throw new FakePveException(400, "parameter verification failed");
            var group = _Groups.FirstOrDefault(g => g.Store == store && g.Ns == ns && g.Type == type && g.Id == id);
            if (group is null)
            {
                group = new FakeGroup(store, ns, type, id, BackupUser, 0, size, false, null);
                _Groups.Add(group);
                _PushedGroups.Add(GroupKey(group));
            }
            else if (group.Owner != BackupUser)
                throw new FakePveException(400, $"backup owner check failed ({BackupUser} != {group.Owner})");

            var time = DateTimeOffset.FromUnixTimeSeconds(unix);
            if (AllTimes(group).Contains(time))
                return null;
            var pushed = _Pushed.TryGetValue(GroupKey(group), out var list) ? list : _Pushed[GroupKey(group)] = [];
            pushed.Add(new FakePushed(time, size, form.GetValueOrDefault("notes"), form.GetValueOrDefault("protected") is "1" or "true"));
            pushed.Sort((a, b) => b.Time.CompareTo(a.Time));
            return null;
        }
    }

    private (FakeGroup Group, List<DateTimeOffset> All, int Index) FindSnapshot(string store, string? ns, string? type, string? id, long time)
    {
        var group = _Groups.FirstOrDefault(g => g.Store == store && g.Ns == (ns ?? "") && g.Type == type && g.Id == id)
                    ?? throw new FakePveException(400, $"backup group '{type}/{id}' does not exist");
        var all = AllTimes(group);
        var index = all.FindIndex(t => t.ToUnixTimeSeconds() == time);
        if (index < 0 || _DeletedSnapshots.Contains(SnapshotKey(group, all[index])))
            throw new FakePveException(400, $"backup snapshot '{type}/{id}/{time}' does not exist");
        return (group, all, index);
    }

    private static string SnapshotKey(FakeGroup g, DateTimeOffset time) =>
        string.Create(CultureInfo.InvariantCulture, $"{g.Store}|{g.Ns}|{g.Type}|{g.Id}|{time.ToUnixTimeSeconds()}");

    /// <summary>Protected: changed through the API, otherwise the monthly backups of the groups that keep some.</summary>
    private bool IsProtected(FakeGroup g, List<DateTimeOffset> all, int i) =>
        _ProtectedSnapshots.TryGetValue(SnapshotKey(g, all[i]), out var set) ? set
        : i < Pushed(g).Count ? Pushed(g)[i].Protected
        : g.ProtectMonthly && i >= all.Count - 6 && (i - Pushed(g).Count) % 2 == 0;

    /// <summary>
    ///     POST /admin/datastore/{store}/prune: prune of a group with the given retention (keep-*); the fake keeps the most recent ones
    ///     (sum of the keep-*) and the protected ones, and returns each backup with "keep" 0/1, like PBS.
    /// </summary>
    internal List<Dictionary<string, object?>> PruneGroup(string authId, string store, IReadOnlyDictionary<string, string> form)
    {
        lock (_Lock)
        {
            EnsureStore(authId, store);
            Require(authId, $"/datastore/{store}", "Datastore.Modify", "Datastore.Prune");
            var ns = form.GetValueOrDefault("ns") ?? "";
            var group = _Groups.FirstOrDefault(g => g.Store == store && g.Ns == ns && g.Type == form.GetValueOrDefault("backup-type") && g.Id == form.GetValueOrDefault("backup-id"))
                        ?? throw new FakePveException(400, "backup group does not exist");
            var keep = form.Where(f => f.Key.StartsWith("keep-", StringComparison.Ordinal)).Sum(f => int.Parse(f.Value, CultureInfo.InvariantCulture));
            if (keep == 0)
                throw new FakePveException(400, "no keep option specified");
            var all = AllTimes(group);
            var alive = Times(group).OrderByDescending(t => t).ToList();
            var result = new List<Dictionary<string, object?>>();
            for (var i = 0; i < alive.Count; i++)
            {
                var kept = i < keep || IsProtected(group, all, all.IndexOf(alive[i]));
                if (!kept)
                    _DeletedSnapshots.Add(SnapshotKey(group, alive[i]));
                result.Add(new Dictionary<string, object?> { ["backup-time"] = alive[i].ToUnixTimeSeconds(), ["keep"] = kept ? 1 : 0 });
            }

            return result;
        }
    }

    /// <summary>POST /admin/prune/{id}/run: a prune job run right away (Datastore.Modify or Prune on its datastore).</summary>
    internal string RunPrune(string authId, string id)
    {
        lock (_Lock)
        {
            var job = Jobs(authId, "prune").FirstOrDefault(j => (string?)j["id"] == id) ?? throw new FakePveException(404, $"prune job '{id}' does not exist");
            var store = (string)job["store"]!;
            Require(authId, $"/datastore/{store}", "Datastore.Modify", "Datastore.Prune");
            // Like PBS (do_prune_job): the task carries the datastore, and the namespace if it is not the root.
            var workerId = job.GetValueOrDefault("ns") is string { Length: > 0 } ns ? $"{store}:{ns}" : store;
            return NewTask("prunejob", workerId, authId, finished: false, null, DateTimeOffset.UtcNow, Log("prunejob", store, null));
        }
    }

    /// <summary>
    ///     POST /admin/verify/{id}/run and /admin/sync/{id}/run: the job run right away (like PBS: Datastore.Verify for a verification,
    ///     Datastore.Backup for a sync, on its datastore; "verificationjob" or "syncjob" task).
    /// </summary>
    internal string RunJob(string authId, string type, string id)
    {
        lock (_Lock)
        {
            var job = Jobs(authId, type).FirstOrDefault(j => (string?)j["id"] == id) ?? throw new FakePveException(404, $"{type} job '{id}' does not exist");
            var store = (string)job["store"]!;
            Require(authId, $"/datastore/{store}", type == "verify" ? "Datastore.Verify" : "Datastore.Backup");
            var (worker, workerId) = type == "verify" ? ("verificationjob", $"{store}:{id}") : ("syncjob", $"{job.GetValueOrDefault("remote") ?? "offsite"}:{job.GetValueOrDefault("remote-store") ?? "archive"}:{store}::{id}");
            return NewTask(worker, workerId, authId, finished: false, null, DateTimeOffset.UtcNow, Log(type, store, null));
        }
    }

    internal string StartGc(string authId, string store)
    {
        lock (_Lock)
        {
            EnsureStore(authId, store);
            Require(authId, $"/datastore/{store}", "Datastore.Modify");
            Tick();
            // Like PBS: only one GC at a time per datastore.
            if (_Tasks.Any(t => t is { Type: "garbage_collection", Finished: false } && t.Id == store))
                throw new FakePveException(400, "garbage collection already running");
            var upid = NewTask("garbage_collection", store, authId, finished: false, null, DateTimeOffset.UtcNow, Log("garbage_collection", store, null));
            _LastGc[store] = upid;
            return upid;
        }
    }

    internal string StartVerify(string authId, string store)
    {
        lock (_Lock)
        {
            EnsureStore(authId, store);
            Require(authId, $"/datastore/{store}", "Datastore.Verify", "Datastore.Backup");
            return NewTask("verify", store, authId, finished: false, null, DateTimeOffset.UtcNow, Log("verify", store, null));
        }
    }

    // ------------------------------------------------------------------ tasks and state

    /// <summary>Last power command received (POST /nodes/localhost/status); the fake server stays online.</summary>
    internal string? LastPowerCommand { get; private set; }

    /// <summary>POST /nodes/localhost/status (Sys.PowerManagement on /system/status): "reboot" or "shutdown", like PBS; nothing else.</summary>
    internal object? Power(string authId, string? command)
    {
        lock (_Lock)
        {
            Require(authId, "/system/status", "Sys.PowerManagement");
            if (command is not ("reboot" or "shutdown"))
                throw FakePveException.Param("command", $"value '{command}' is not defined in the enumeration.");
            LastPowerCommand = command;
            return null;
        }
    }

    internal Dictionary<string, object?> NodeStatus(string authId)
    {
        Require(authId, "/system/status", "Sys.Audit");
        return new Dictionary<string, object?>
        {
            ["cpu"] = 0.07, ["wait"] = 0.01, ["memory"] = new Dictionary<string, object?> { ["total"] = 64L << 30, ["used"] = 21L << 30, ["free"] = 43L << 30 },
            ["swap"] = new Dictionary<string, object?> { ["total"] = 8L << 30, ["used"] = 0, ["free"] = 8L << 30 }, ["uptime"] = 3456000,
            ["loadavg"] = new[] { 0.42, 0.38, 0.35 }, ["kversion"] = "Linux 6.14.8-2-pve #1 SMP PREEMPT_DYNAMIC PMX 6.14.8-2",
            ["cpuinfo"] = new Dictionary<string, object?> { ["cpus"] = 16, ["sockets"] = 1, ["model"] = "AMD EPYC 4344P 8-Core Processor" }
        };
    }

    /// <summary>
    ///     GET /nodes/localhost/rrd (Sys.Audit on /system/status): server history in PBS format ("time", "cpu" 0..1,
    ///     "memused" / "memtotal" in bytes), one point per step of the period, with the load of the nightly backups.
    /// </summary>
    internal List<Dictionary<string, object?>> NodeRrd(string authId, string? timeframe)
    {
        Require(authId, "/system/status", "Sys.Audit");
        return Rrd(timeframe, (i, wave) => new Dictionary<string, object?>
        {
            ["cpu"] = Math.Round(0.05 + 0.04 * wave + (i is >= 40 and <= 44 ? 0.3 : 0), 4), ["memtotal"] = 64L << 30,
            ["memused"] = Math.Round((21L << 30) * (0.9 + 0.15 * wave) + (i is >= 40 and <= 44 ? 6L << 30 : 0)),
            ["netin"] = Math.Round((2L << 20) * (1 + wave) + (i is >= 40 and <= 44 ? 180L << 20 : 0)),
            ["netout"] = Math.Round((1L << 20) * (1 + wave)),
            ["read_bytes"] = Math.Round((4L << 20) * (1 + wave) + (i is >= 34 and <= 38 ? 220L << 20 : 0)),
            ["write_bytes"] = Math.Round((3L << 20) * (1 + wave) + (i is >= 40 and <= 44 ? 160L << 20 : 0))
        });
    }

    /// <summary>
    ///     GET /admin/datastore/{store}/rrd (Datastore.Audit): datastore usage in PBS format ("total", "used",
    ///     "available" in bytes), which rises up to the current usage, with a peak before the nightly GC.
    /// </summary>
    internal List<Dictionary<string, object?>> DatastoreRrd(string authId, string store, string? timeframe)
    {
        lock (_Lock)
        {
            var s = EnsureStore(authId, store);
            return Rrd(timeframe, (i, _) =>
            {
                // Over 30 days, the last slots (not consolidated yet) come back without a value, as on a real PBS: only "time".
                if (timeframe == "month" && i < 3)
                    return new Dictionary<string, object?>();
                var used = Math.Min(s.Total, Math.Round(s.Used * (1 - 0.001 * i) + (i is >= 40 and <= 44 ? 0.03 * s.Total : 0)));
                return new Dictionary<string, object?>
                {
                    ["total"] = s.Total, ["used"] = used, ["available"] = s.Total - used,
                    // Throughput: the nightly backups write, the verification reads back before.
                    ["read_bytes"] = Math.Round((1L << 20) * (1.0 + i % 3) + (i is >= 34 and <= 38 ? 180L << 20 : 0)),
                    ["write_bytes"] = Math.Round((1L << 20) * (0.5 + i % 2) + (i is >= 40 and <= 44 ? 150L << 20 : 0))
                };
            });
        }
    }

    private static List<Dictionary<string, object?>> Rrd(string? timeframe, Func<int, double, Dictionary<string, object?>> point)
    {
        var step = FakePveState.RrdStep(timeframe);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / step * step;
        var points = new List<Dictionary<string, object?>>();
        for (var i = 69; i >= 0; i--)
        {
            var time = now - i * step;
            var values = point(i, 0.5 + 0.5 * Math.Sin(time / (double)step / 5.0));
            values["time"] = time;
            points.Add(values);
        }

        return points;
    }

    /// <summary>
    ///     GET /nodes/localhost/network (Sys.Audit on /system/network): in PBS format ("name", real booleans), one interface on the
    ///     administration network of the first fake cluster (10.0.100.20/24, gateway 10.0.100.1).
    /// </summary>
    internal List<Dictionary<string, object?>> Network(string authId)
    {
        Require(authId, "/system/network", "Sys.Audit");
        return
        [
            new() { ["name"] = "lo", ["type"] = "loopback", ["method"] = "loopback", ["active"] = true, ["autostart"] = true },
            new()
            {
                ["name"] = "eno1", ["type"] = "eth", ["method"] = "static", ["cidr"] = "10.0.100.20/24", ["gateway"] = "10.0.100.1", ["active"] = true,
                ["autostart"] = true
            },
            new() { ["name"] = "eno2", ["type"] = "eth", ["method"] = "manual", ["active"] = false, ["autostart"] = false }
        ];
    }

    /// <summary>GET /config/remote (Remote.Audit on /remote): a remote PBS for the off-site sync (never a password).</summary>
    internal List<Dictionary<string, object?>> Remotes(string authId)
    {
        Require(authId, "/remote", "Remote.Audit");
        lock (_Lock)
            return AllRemotes();
    }

    /// <summary>
    ///     GET /nodes/localhost/apt/update: pending packages (Sys.Audit on /system/apt), in PBS format (capitalized fields); a
    ///     new kernel is among them.
    /// </summary>
    internal List<Dictionary<string, object?>> AptUpdates(string authId)
    {
        Require(authId, "/system/apt", "Sys.Audit");
        if (Options.LiveDemo)
            return [];
        return
        [
            Package("proxmox-backup-client", "4.2.1-1", "4.2.2-1", "Proxmox Backup Client tools"),
            Package("proxmox-backup-server", "4.2.1-1", "4.2.2-1", "Proxmox Backup Server daemon with tools and GUI"),
            Package("proxmox-kernel-6.14.11-2-pve-signed", "", "6.14.11-2", "Proxmox Kernel Image (signed)")
        ];

        static Dictionary<string, object?> Package(string name, string old, string version, string title) => new()
        {
            ["Package"] = name, ["OldVersion"] = old, ["Version"] = version, ["Title"] = title, ["Origin"] = "Proxmox", ["Priority"] = "optional",
            ["Section"] = "admin", ["Arch"] = "amd64", ["Description"] = title
        };
    }

    /// <summary>
    ///     GET /nodes/localhost/tasks (proxmox-backup): all of them with Sys.Audit on /system/tasks, otherwise only those of the identity; newest
    ///     first, since and until filters (start, Unix seconds, bounds included), running (in progress only), start/limit slice.
    /// </summary>
    internal List<Dictionary<string, object?>> Tasks(string authId, int limit, int start = 0, long? since = null, long? until = null, bool running = false)
    {
        lock (_Lock)
        {
            Tick();
            var all = Can(authId, "/system/tasks", "Sys.Audit");
            return _Tasks.Where(t => (all || t.User == authId) && (!running || !t.Finished) && (since is null || t.Start.ToUnixTimeSeconds() >= since)
                                     && (until is null || t.Start.ToUnixTimeSeconds() <= until))
                .OrderByDescending(t => t.Start).Skip(Math.Max(0, start)).Take(limit).Select(t =>
            {
                var entry = new Dictionary<string, object?>
                {
                    ["upid"] = t.Upid, ["node"] = Node, ["worker_type"] = t.Type, ["worker_id"] = t.Id, ["user"] = t.User,
                    ["starttime"] = t.Start.ToUnixTimeSeconds()
                };
                if (t.Finished)
                {
                    entry["endtime"] = t.End.ToUnixTimeSeconds();
                    entry["status"] = t.ExitStatus;
                }

                return entry;
            }).ToList();
        }
    }

    internal Dictionary<string, object?> TaskStatus(string authId, string upid)
    {
        lock (_Lock)
        {
            Tick();
            var t = Find(authId, upid);
            var status = new Dictionary<string, object?>
            {
                ["upid"] = t.Upid, ["node"] = Node, ["type"] = t.Type, ["id"] = t.Id, ["user"] = t.User, ["starttime"] = t.Start.ToUnixTimeSeconds(),
                ["status"] = t.Finished ? "stopped" : "running"
            };
            if (t.Finished)
                status["exitstatus"] = t.ExitStatus;
            return status;
        }
    }

    /// <summary>GET …/tasks/{upid}/log: <paramref name="limit" /> lines from line <paramref name="start" /> (0: the first one).</summary>
    internal List<Dictionary<string, object?>> TaskLog(string authId, string upid, int start, int limit)
    {
        lock (_Lock)
        {
            Tick();
            var t = Find(authId, upid);
            var lines = new List<string>(t.Log) { t.Finished ? "TASK " + t.ExitStatus : "running..." };
            return FakePveApp.LogPage(lines, start, limit);
        }
    }

    /// <summary>
    ///     DELETE …/tasks/{upid}: like PBS, an identity stops its own tasks; those of others require Sys.Modify on
    ///     /system/tasks. An already finished task stays as it is.
    /// </summary>
    internal void StopTask(string authId, string upid)
    {
        lock (_Lock)
        {
            Tick();
            var t = Find(authId, upid);
            if (t.User != authId)
                Require(authId, "/system/tasks", "Sys.Modify");
            if (t.Finished)
                return;
            t.Finished = true;
            t.End = DateTimeOffset.UtcNow;
            t.ExitStatus = "task aborted";
            t.Log.Add("received abort request ...");
        }
    }

    // ------------------------------------------------------------------ data set

    /// <summary>
    ///     Groups: one namespace per cluster (VMs 100 to 114, CTs 200 to 202, two VMs deleted since), a root of old backups
    ///     with 6-digit VMIDs (undeclared cluster), and a host in "archive".
    /// </summary>
    private void SeedGroups()
    {
        for (var k = 0; k < Options.PbsNamespaces.Count; k++)
        {
            var ns = Options.PbsNamespaces[k];
            if (Options.Showcase)
            {
                SeedShowcaseGroups(ns, k == 0);
                continue;
            }

            for (var vmid = 100; vmid <= 114; vmid++)
            {
                // First cluster: VM 106 was backed up one day by root@pam (manual restore); since then, the backups of
                // bkp@pbs fail ("backup owner check failed"): its last backup is 3 days old.
                var mismatch = k == 0 && vmid == 106;
                _Groups.Add(new FakeGroup(Backups, ns, "vm", Id(vmid), mismatch ? RootUser : BackupUser, mismatch ? 3 : 0,
                    (8L << 30) + vmid % 17 * (1L << 30), vmid % 5 == 0, vmid == 101 ? "Base de données de développement" : null));
            }

            for (var ctid = 200; ctid <= 202; ctid++)
                _Groups.Add(new FakeGroup(Backups, ns, "ct", Id(ctid), BackupUser, 0, (1L << 30) + ctid % 5 * (256L << 20), false, null));
            foreach (var gone in new[] { 120, 121 })
                _Groups.Add(new FakeGroup(Backups, ns, "vm", Id(gone), BackupUser, 45 + gone % 10, 12L << 30, false, "VM supprimée"));
        }

        for (var i = 0; i < 60; i++)
        {
            var vmid = i < 20 ? 150011 + i * 7 : i < 40 ? 102109 + (i - 20) * 13 : 103049 + (i - 40) * 17;
            var type = vmid == 103049 || (i % 4 == 0 && i is not 0 and not 20) ? "ct" : "vm";
            var owner = vmid switch
            {
                103049 => RootUser,
                150067 => BackupUser + "!pve-cobalt",
                _ => BackupUser
            };
            var stale = i % 9 == 4 ? 12 + i % 5 : i % 3;
            _Groups.Add(new FakeGroup(Backups, "", type, Id(vmid), owner, stale, (type == "ct" ? 2L : 20L) << 30, i % 6 == 0,
                vmid == 103049 ? "deploy1" : i % 5 == 0 ? $"srv-{type}-{vmid}" : null));
        }

        _Groups.Add(new FakeGroup(Archive, "", "host", "fileserver", RootUser, 20, 400L << 30, true, "Serveur de fichiers (proxmox-backup-client)"));
        // Host configuration backed up every night by wilco (SSH key, proxmox-backup-client): "namespace/datacenter-node".
        foreach (var host in Options.PbsHostBackups)
        {
            var slash = host.LastIndexOf('/');
            _Groups.Add(new FakeGroup(Backups, slash < 0 ? "" : host[..slash], "host", host[(slash + 1)..], BackupUser, 0, 42L << 20, false, HostConfigComment));
        }

        return;

        static string Id(int vmid) => vmid.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    ///     Showcase demo: the groups of a cluster namespace follow its real VMs and the backup plan shared with the fake PVE
    ///     (<see cref="FakeBackupPlan" />); pve-metz namespace: the client VMs; first namespace: VM 106 with an inconsistent owner.
    /// </summary>
    private void SeedShowcaseGroups(string ns, bool first)
    {
        var metz = ns == "pve-metz";
        var vmids = metz ? FakeBackupPlan.MetzVmIds() : Enumerable.Range(100, 15);
        foreach (var vmid in vmids)
        {
            if (FakeBackupPlan.StaleDays(ns, vmid) is not { } stale)
                continue;
            var mismatch = first && vmid == 106;
            _Groups.Add(new FakeGroup(Backups, ns, "vm", vmid.ToString(CultureInfo.InvariantCulture), mismatch ? RootUser : BackupUser, stale,
                FakeBackupPlan.Size(vmid, 0), vmid % 5 == 0, null));
        }

        if (metz)
            return;
        for (var ctid = 200; ctid <= 202; ctid++)
            _Groups.Add(new FakeGroup(Backups, ns, "ct", ctid.ToString(CultureInfo.InvariantCulture), BackupUser, 0, FakeBackupPlan.Size(ctid, 0) / 4, false, null));
        foreach (var gone in new[] { 120, 121 })
            _Groups.Add(new FakeGroup(Backups, ns, "vm", gone.ToString(CultureInfo.InvariantCulture), BackupUser, 45 + gone % 10, 12L << 30, false, "VM supprimée"));
    }

    /// <summary>
    ///     Recent tasks: nightly backups (some failed), GC, verifications, prunes, sync, and a vzdump backup
    ///     in progress (started by the user of the PVE storages, not by the token: stopping it requires Sys.Modify on /system/tasks).
    /// </summary>
    private void SeedTasks()
    {
        var night = new DateTimeOffset(_Now.UtcDateTime.Date, TimeSpan.Zero).AddHours(1);
        if (night > _Now)
            night = night.AddDays(-1);

        var index = 0;
        foreach (var g in _Groups.Where(g => g is { Store: Backups, StaleDays: 0 }).Take(40))
        {
            // Showcase demo: at the time of the backup the fake PVE also lists, without failure (the refusal of VM 106 is on the PVE side).
            var start = ShowcaseVmId(g) is not null ? Times(g)[0] : night.AddMinutes(index * 2);
            index++;
            // Identifier in clear, like the task list of the real PBS ("backups:vm/100"); only the UPID escapes it (NewTask).
            var workerId = $"{Backups}:{(g.Ns.Length > 0 ? $"{g.Ns}/" : "")}{g.Type}/{g.Id}";
            var failed = index % 17 == 5 && !Options.Showcase && !Options.LiveDemo;
            NewTask("backup", workerId, g.Owner.Contains('!', StringComparison.Ordinal) ? g.Owner : BackupUser, finished: true,
                failed ? "backup ended with error: connection reset by peer" : "OK", start,
                Log("backup", $"{g.Type}/{g.Id}", failed ? "connection reset by peer" : null));
        }

        if (Options.PbsOpenReader?.Split('/') is [var readerType, var readerId] && Options.PbsNamespaces is [var readerNs, ..]
            && _Groups.FirstOrDefault(g => g.Store == Backups && g.Ns == readerNs && g.Type == readerType && g.Id == readerId) is { } read
            && Times(read) is [_, ..] readTimes)
        {
            // Like PBS: "store:ns:type/id/HEXTIME", opened by the identity of the PVE storage, in progress for an hour.
            var readerUpid = NewTask("reader", string.Create(CultureInfo.InvariantCulture, $"{Backups}:{readerNs}:{readerType}/{readerId}/{readTimes.Max().ToUnixTimeSeconds():X8}"),
                BackupUser, finished: false, null, _Now.AddMinutes(-3), []);
            _Tasks.First(t => t.Upid == readerUpid).End = DateTimeOffset.UtcNow.AddHours(1);
        }

        _LastGc[Backups] = NewTask("garbage_collection", Backups, RootUser, finished: true, "OK", _Now.AddHours(-10), Log("garbage_collection", Backups, null));
        _LastGc[Archive] = Options.LiveDemo
            ? NewTask("garbage_collection", Archive, RootUser, finished: true, "OK", _Now.AddHours(-9), Log("garbage_collection", Archive, null))
            : NewTask("garbage_collection", Archive, RootUser, finished: true, "TASK ERROR: no space left on device", _Now.AddHours(-9),
                Log("garbage_collection", Archive, "no space left on device"));
        NewTask("verificationjob", $"{Backups}:v-backups-weekly", RootUser, finished: true, "OK", _Now.AddDays(-2), Log("verify", Backups, null));
        if (Options.LiveDemo)
            NewTask("verificationjob", $"{Archive}:v-archive", RootUser, finished: true, "OK", _Now.AddDays(-11), Log("verify", Archive, null));
        else
            NewTask("verificationjob", $"{Archive}:v-archive", RootUser, finished: true, "verification failed - please check the log for details",
                _Now.AddDays(-11), Log("verify", Archive, "chunk 3f9a… is missing"));
        NewTask("prunejob", $"{Backups}:p-backups-root", RootUser, finished: true, "OK", _Now.AddHours(-20), Log("prune", Backups, null));
        NewTask("syncjob", $"offsite:archive:{Archive}::s-offsite", RootUser, finished: true, "OK", _Now.AddDays(-11), Log("sync", Archive, null));
        NewTask("syncjob", $"offsite:archive:{Archive}::s-offsite", RootUser, finished: true,
            "remote 'offsite' unreachable (connection refused)", _Now.AddDays(-4), Log("sync", Archive, "connection refused"));

        // Long backup in progress, from an identity other than the token: it does not finish by itself during the demo.
        var running = _Groups.First(g => g is { Store: Backups, Type: "vm" });
        var runningId = $"{Backups}:{(running.Ns.Length > 0 ? $"{running.Ns}/" : "")}vm/{running.Id}";
        var upid = NewTask("backup", runningId, BackupUser, finished: false, null, _Now.AddMinutes(-7),
            Log("backup", $"vm/{running.Id}", null).Take(3).ToList());
        // Showcase demo: it finishes like the one the fake PVE shows (manual backup of VM 100, a few minutes).
        _Tasks.First(t => t.Upid == upid).End = Options.Showcase ? _Now.AddMinutes(9) : _Now.AddHours(6);
    }

    private static List<string> Log(string type, string target, string? error)
    {
        var lines = type switch
        {
            "backup" =>
            [
                $"starting new backup on datastore '{Backups}' from ::ffff:10.0.100.11: \"{target}\"", "download 'index.json.blob' from previous backup.",
                "register chunks in 'drive-scsi0.img.fidx' from previous backup.", "created new fixed index 1 (\"drive-scsi0.img.fidx\")"
            ],
            "garbage_collection" => ["starting garbage collection on store " + target, "Start GC phase1 (mark used chunks)", "Start GC phase2 (sweep unused chunks)"],
            "verify" => [$"verify datastore {target}", "verify group vm/100 (28 snapshots)"],
            "prune" => [$"prune job on {target}", "retention options: --keep-daily 14 --keep-weekly 8 --keep-monthly 6"],
            _ => new List<string> { $"sync datastore '{target}' from 'offsite'" }
        };
        if (error is not null)
            lines.Add("ERROR: " + error);
        // Like PBS 3.3+: the summary of a successful sync (read by wilco for the copied volume).
        else if (type == "sync")
            lines.Add("Summary: sync job pulled 1.5 GiB in 300 chunks (average rate: 25.6 MiB/s)");
        return lines;
    }

    /// <summary>Backups of the group still there (without those deleted through the API).</summary>
    private List<DateTimeOffset> Times(FakeGroup g) => AllTimes(g).Where(t => !_DeletedSnapshots.Contains(SnapshotKey(g, t))).ToList();

    /// <summary>All the backups of the group, deleted ones included: those written by a fake PVE, then the generated ones.</summary>
    private List<DateTimeOffset> AllTimes(FakeGroup g) => [.. Pushed(g).Select(p => p.Time), .. _PushedGroups.Contains(GroupKey(g)) ? [] : SeededTimes(g)];

    private List<FakePushed> Pushed(FakeGroup g) => _Pushed.GetValueOrDefault(GroupKey(g)) ?? [];

    private static string GroupKey(FakeGroup g) => $"{g.Store}|{g.Ns}|{g.Type}|{g.Id}";

    /// <summary>Group removed, with the backups a fake PVE had written in it.</summary>
    private void RemoveGroup(FakeGroup g)
    {
        _Groups.Remove(g);
        _Pushed.Remove(GroupKey(g));
        _PushedGroups.Remove(GroupKey(g));
    }

    /// <summary>
    ///     Dates of the snapshots of a group, from the most recent to the oldest: 14 daily, 8 weekly, 6 monthly, shifted by
    ///     <see cref="FakeGroup.StaleDays" /> days for a group that no longer receives backups.
    /// </summary>
    private List<DateTimeOffset> SeededTimes(FakeGroup g)
    {
        if (ShowcaseVmId(g) is { } vmid)
            return [.. FakeBackupPlan.Times(vmid, g.StaleDays, _Now, g.Ns)];
        if (g is { Type: "host", Comment: HostConfigComment })
            return HostNights(g);
        if (g.Type == "host")
            return Enumerable.Range(0, 12).Select(w => _Now.AddDays(-g.StaleDays - w * 7)).ToList();
        var hash = g.Id.Sum(c => c) + g.Ns.Length;
        var last = new DateTimeOffset(_Now.UtcDateTime.Date, TimeSpan.Zero).AddDays(-g.StaleDays).AddHours(1 + hash % 4).AddMinutes(hash % 60);
        if (last > _Now)
            last = last.AddDays(-1);
        var days = Enumerable.Range(0, 14).Concat(Enumerable.Range(2, 8).Select(w => w * 7)).Concat(Enumerable.Range(2, 6).Select(m => m * 30));
        return days.Distinct().Order().Select(d => last.AddDays(-d)).ToList();
    }

    /// <summary>
    ///     Nightly copies of a host's configuration: every night at 01:10 UTC (03:10 in Paris in summer) over 14 days, newest
    ///     first; a node ending in "02" missed the night of 4 days ago (checkerboard of the node page).
    /// </summary>
    private List<DateTimeOffset> HostNights(FakeGroup g)
    {
        var today = new DateTimeOffset(_Now.UtcDateTime.Date, TimeSpan.Zero).AddHours(1).AddMinutes(10);
        return
        [
            .. Enumerable.Range(0, 15).Where(d => !(d == 4 && g.Id.EndsWith("02", StringComparison.Ordinal)))
                .Select(d => today.AddDays(-d)).Where(t => t <= _Now).Take(14)
        ];
    }

    /// <summary>VMID of a group of a cluster namespace, in the showcase demo (backup plan shared with the fake PVE); null otherwise.</summary>
    private int? ShowcaseVmId(FakeGroup g) =>
        Options.Showcase && g is { Store: Backups, Ns.Length: > 0, Type: "vm" or "ct" } && g.Comment != "VM supprimée"
                         && int.TryParse(g.Id, NumberStyles.None, CultureInfo.InvariantCulture, out var vmid)
            ? vmid
            : null;

    /// <summary>Verification of a snapshot, the same as that of the "pbs" storage of the fake PVE (<see cref="FakeBackupPlan.Verification" />).</summary>
    private static string? Verification(FakeGroup g, int index) => FakeBackupPlan.Verification(g.Id, index);

    private static (string Name, long Ratio)[] Files(string type) => type switch
    {
        "ct" => [("index.json.blob", 0), ("pct.conf.blob", 0), ("root.pxar.didx", 100)],
        "host" => [("index.json.blob", 0), ("data.pxar.didx", 100)],
        _ => [("index.json.blob", 0), ("qemu-server.conf.blob", 0), ("drive-scsi0.img.fidx", 100)]
    };

    private static Dictionary<string, object?> Job(string id, string store, string? ns, string schedule, string state, DateTimeOffset last, DateTimeOffset next)
    {
        var job = new Dictionary<string, object?>
        {
            ["id"] = id, ["store"] = store, ["schedule"] = schedule, ["last-run-state"] = state, ["last-run-endtime"] = last.ToUnixTimeSeconds(),
            ["next-run"] = next.ToUnixTimeSeconds()
        };
        if (ns is not null)
            job["ns"] = ns;
        return job;
    }

    private string NewTask(string type, string id, string user, bool finished, string? exitStatus, DateTimeOffset start, List<string> log)
    {
        var counter = ++_Counter;
        // Identifier in clear in the task (task list), escaped in the UPID, like PBS.
        var escaped = EscapeWorkerId(id);
        var upid = string.Create(CultureInfo.InvariantCulture,
            $"UPID:{Node}:{0x4E3 + counter:X8}:{0x1234 + counter:X8}:{counter:X8}:{start.ToUnixTimeSeconds():X8}:{type}:{escaped}:{user}:");
        var task = new FakeTask
        {
            Upid = upid, Node = Node, Type = type, Id = id, User = user, Start = start,
            End = finished ? start.AddMinutes(12) : start + Options.TaskDuration, Finished = finished, ExitStatus = exitStatus
        };
        task.Log.AddRange(log);
        _Tasks.Add(task);
        return upid;
    }

    /// <summary>
    ///     Identifier of a task as PBS writes it in the UPID (systemd unit escaping): "/" → "-", any character other
    ///     than a letter, digit, "_" or "." → \xNN (":" → \x3a, "-" → \x2d).
    /// </summary>
    internal static string EscapeWorkerId(string id)
    {
        var escaped = new StringBuilder(id.Length);
        for (var i = 0; i < id.Length; i++)
        {
            var c = id[i];
            if (c == '/')
                escaped.Append('-');
            else if ((i == 0 && c == '.') || !(c == '_' || c == '.' || char.IsAsciiLetterOrDigit(c)))
                escaped.Append(CultureInfo.InvariantCulture, $"\\x{(int)c:x2}");
            else
                escaped.Append(c);
        }

        return escaped.ToString();
    }

    private void Tick()
    {
        foreach (var task in _Tasks.Where(t => !t.Finished && t.End <= DateTimeOffset.UtcNow))
        {
            task.Finished = true;
            task.ExitStatus = "OK";
        }
    }

    /// <summary>Task readable by the identity: its own, or all of them with Sys.Audit on /system/tasks.</summary>
    private FakeTask Find(string authId, string upid)
    {
        var task = _Tasks.FirstOrDefault(t => t.Upid == upid) ?? throw new FakePveException(500, $"no such task '{upid}'");
        if (task.User != authId)
            Require(authId, "/system/tasks", "Sys.Audit");
        return task;
    }

    private IEnumerable<FakeStore> VisibleStores(string authId) => _Stores.Where(s => Can(authId, $"/datastore/{s.Name}", "Datastore.Audit", "Datastore.Backup"));

    /// <summary>Datastore readable by the identity (otherwise 403, like PBS, without saying whether it exists), then existing.</summary>
    private FakeStore EnsureStore(string authId, string store)
    {
        Require(authId, $"/datastore/{store}", "Datastore.Audit", "Datastore.Backup");
        return _Stores.FirstOrDefault(s => s.Name == store) ?? throw new FakePveException(400, $"datastore '{store}' does not exist");
    }

    /// <summary>Backup written by a fake PVE: time, size, note, protected.</summary>
    private sealed record FakePushed(DateTimeOffset Time, long Size, string? Notes, bool Protected);

    private sealed record FakeStore(string Name, long Total, long Used, int FullInDays, string Comment, string? Maintenance, double Dedup);

    /// <param name="Store">Datastore.</param>
    /// <param name="Ns">Namespace ("": root).</param>
    /// <param name="Type">vm, ct or host.</param>
    /// <param name="Id">VMID or host name.</param>
    /// <param name="Owner">Owner of the group.</param>
    /// <param name="StaleDays">Days since the last backup (0: backed up last night).</param>
    /// <param name="Size">Size of a snapshot.</param>
    /// <param name="ProtectMonthly">Protected monthly snapshots.</param>
    /// <param name="Comment">Notes of the group (first line).</param>
    private sealed record FakeGroup(string Store, string Ns, string Type, string Id, string Owner, int StaleDays, long Size, bool ProtectMonthly,
        string? Comment);
}

internal static class FakePbsApi
{
    public static void Map(RouteGroupBuilder api, FakePbsState state)
    {
        api.MapGet("/version", () => FakePveApp.Data(new Dictionary<string, object?> { ["version"] = "4.2.1", ["release"] = "4.2", ["repoid"] = "fakepbs" }));
        api.MapGet("/access/permissions", (HttpContext context, string? path) => FakePveApp.Data(state.Permissions(FakePbsState.AuthId(context), path)));
        api.MapGet("/status/datastore-usage", (HttpContext context) => FakePveApp.Data(state.DatastoreUsage(FakePbsState.AuthId(context))));
        // Server certificates (real format of GET /nodes/{nœud}/certificates/info): proxy.pem, the one of port 8007, imported, expiry close.
        api.MapGet("/nodes/{node}/certificates/info", (string node) => FakePveApp.Data(new[]
        {
            new Dictionary<string, object?>
            {
                ["filename"] = "proxy.pem", ["subject"] = $"/CN={node}.example.com", ["issuer"] = "/CN=Example Issuing CA",
                ["notbefore"] = DateTimeOffset.UtcNow.AddDays(-361).ToUnixTimeSeconds(), ["notafter"] = DateTimeOffset.UtcNow.AddDays(4).ToUnixTimeSeconds(),
                ["fingerprint"] = "5B:21:9C:44:0E:7A:D3:18:62:F0:AB:39:C5:7E:12:94:3D:88:B6:0F:41:E7:2C:95:A0:13:6D:F4:8B:27:CE:50", ["san"] = new[] { $"{node}.example.com" }
            }
        }));
        api.MapGet("/admin/datastore", (HttpContext context) => FakePveApp.Data(state.DatastoreList(FakePbsState.AuthId(context))));
        api.MapGet("/nodes/{node}/status", (HttpContext context) => FakePveApp.Data(state.NodeStatus(FakePbsState.AuthId(context))));
        api.MapPost("/nodes/{node}/status", async (HttpContext context) =>
            FakePveApp.Data(state.Power(FakePbsState.AuthId(context), (await FakePveApp.FormAsync(context.Request)).GetValueOrDefault("command"))));
        api.MapGet("/nodes/{node}/rrd", (HttpContext context, string? timeframe) => FakePveApp.Data(state.NodeRrd(FakePbsState.AuthId(context), timeframe)));
        api.MapGet("/nodes/{node}/apt/update", (HttpContext context) => FakePveApp.Data(state.AptUpdates(FakePbsState.AuthId(context))));
        api.MapGet("/nodes/{node}/network", (HttpContext context) => FakePveApp.Data(state.Network(FakePbsState.AuthId(context))));
        api.MapGet("/config/remote", (HttpContext context) => FakePveApp.Data(state.Remotes(FakePbsState.AuthId(context))));
        // Not a PBS API endpoint: the wilco maintenance SSH key played in the demo (read with GET, the rest with POST).
        api.MapGet("/nodes/{node}/fake-ssh", (string? command) => FakePveState.ReadOnlySsh(command)
            ? FakePveApp.Data(state.FakeSsh(command))
            : throw FakePveException.Param("command", $"'{command}' modifies the node: POST only"));
        api.MapPost("/nodes/{node}/fake-ssh", async (HttpRequest request) =>
        {
            var form = await FakePveApp.FormAsync(request);
            return FakePveApp.Data(state.FakeSsh(form.GetValueOrDefault("command"), form.GetValueOrDefault("input")));
        });

        var datastore = api.MapGroup("/admin/datastore/{store}");
        datastore.MapGet("/status", (HttpContext context, string store) => FakePveApp.Data(state.DatastoreStatus(FakePbsState.AuthId(context), store)));
        datastore.MapGet("/rrd", (HttpContext context, string store, string? timeframe) =>
            FakePveApp.Data(state.DatastoreRrd(FakePbsState.AuthId(context), store, timeframe)));
        datastore.MapGet("/namespace", (HttpContext context, string store) => FakePveApp.Data(state.Namespaces(FakePbsState.AuthId(context), store)));
        datastore.MapGet("/groups", (HttpContext context, string store, string? ns) => FakePveApp.Data(state.Groups(FakePbsState.AuthId(context), store, ns)));
        datastore.MapGet("/snapshots", (HttpContext context, string store, string? ns) =>
            FakePveApp.Data(state.Snapshots(FakePbsState.AuthId(context), store, ns, context.Request.Query["backup-type"].FirstOrDefault(),
                context.Request.Query["backup-id"].FirstOrDefault())));
        datastore.MapDelete("/groups", (HttpContext context, string store, string? ns) =>
            FakePveApp.Data(state.DeleteGroup(FakePbsState.AuthId(context), store, ns, context.Request.Query["backup-type"].FirstOrDefault(),
                context.Request.Query["backup-id"].FirstOrDefault())));
        datastore.MapDelete("/snapshots", (HttpContext context, string store, string? ns) =>
            FakePveApp.Data(state.DeleteSnapshot(FakePbsState.AuthId(context), store, ns, context.Request.Query["backup-type"].FirstOrDefault(),
                context.Request.Query["backup-id"].FirstOrDefault(),
                long.Parse(context.Request.Query["backup-time"].FirstOrDefault() ?? "0", CultureInfo.InvariantCulture))));
        datastore.MapPost("/fake-backup", async (HttpContext context, string store) =>
            FakePveApp.Data(state.PushBackup(FakePbsState.AuthId(context), store, await FakePveApp.FormAsync(context.Request))));
        datastore.MapPut("/protected", async (HttpContext context, string store) =>
            FakePveApp.Data(state.SetProtected(FakePbsState.AuthId(context), store, await FakePveApp.FormAsync(context.Request))));
        datastore.MapPut("/notes", async (HttpContext context, string store) =>
            FakePveApp.Data(state.SetNotes(FakePbsState.AuthId(context), store, await FakePveApp.FormAsync(context.Request))));
        datastore.MapPost("/prune", async (HttpContext context, string store) =>
            FakePveApp.Data(state.PruneGroup(FakePbsState.AuthId(context), store, await FakePveApp.FormAsync(context.Request))));
        datastore.MapPost("/change-owner", async (HttpContext context, string store) =>
            FakePveApp.Data(state.ChangeOwner(FakePbsState.AuthId(context), store, await FakePveApp.FormAsync(context.Request))));
        datastore.MapGet("/gc", (HttpContext context, string store) => FakePveApp.Data(state.GcStatus(FakePbsState.AuthId(context), store)));
        datastore.MapPost("/gc", (HttpContext context, string store) => FakePveApp.Data(state.StartGc(FakePbsState.AuthId(context), store)));
        datastore.MapPost("/verify", (HttpContext context, string store) => FakePveApp.Data(state.StartVerify(FakePbsState.AuthId(context), store)));

        api.MapPost("/admin/prune/{id}/run", (HttpContext context, string id) => FakePveApp.Data(state.RunPrune(FakePbsState.AuthId(context), id)));
        api.MapPost("/admin/{type:regex(^(verify|sync)$)}/{id}/run", (HttpContext context, string type, string id) =>
            FakePveApp.Data(state.RunJob(FakePbsState.AuthId(context), type, id)));
        api.MapGet("/admin/{type:regex(^(verify|prune|sync|gc)$)}", (HttpContext context, string type) =>
            FakePveApp.Data(state.Jobs(FakePbsState.AuthId(context), type)));
        FakePbsConfigApi.Map(api, state);
        api.MapGet("/nodes/{node}/tasks", (HttpContext context, int? limit, int? start, long? since, long? until, string? running) =>
            FakePveApp.Data(state.Tasks(FakePbsState.AuthId(context), limit ?? 50, start ?? 0, since, until, running is "1" or "true")));
        api.MapGet("/nodes/{node}/tasks/{upid}/status", (HttpContext context, string upid) =>
            FakePveApp.Data(state.TaskStatus(FakePbsState.AuthId(context), upid)));
        api.MapGet("/nodes/{node}/tasks/{upid}/log", (HttpContext context, string upid, int? start, int? limit) =>
            FakePveApp.Data(state.TaskLog(FakePbsState.AuthId(context), upid, start ?? 0, limit ?? 50)));
        api.MapDelete("/nodes/{node}/tasks/{upid}", (HttpContext context, string upid) =>
        {
            state.StopTask(FakePbsState.AuthId(context), upid);
            return FakePveApp.Data(null);
        });
    }
}
