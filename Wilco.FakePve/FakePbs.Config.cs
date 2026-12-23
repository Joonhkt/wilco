using System.Globalization;
using Microsoft.Extensions.Primitives;

namespace Wilco.FakePve;

/// <summary>
///     Configuration of the fake PBS (Jobs and Datastores tabs), in the real format: jobs (GET/POST /config/sync|prune|verify, PUT and
///     DELETE /config/{type}/{id}, repeated "delete"), remotes (/config/remote, never the password on reading), datastores
///     (/config/datastore, a "create-datastore" task), disks (GET /nodes/localhost/disks/list, disks/directory; POST disks/directory
///     formats an "unused" disk only, like PBS) and namespaces (POST /admin/datastore/{store}/namespace).
/// </summary>
public sealed partial class FakePbsState
{
    private static readonly string[] _ConfigKeys =
    [
        "store", "ns", "schedule", "comment", "max-depth", "remote", "remote-store", "remote-ns", "remove-vanished", "rate-in", "keep-last", "keep-hourly",
        "keep-daily", "keep-weekly", "keep-monthly", "keep-yearly", "ignore-verified", "outdated-after", "disable"
    ];

    private static readonly string[] _IntKeys = ["max-depth", "keep-last", "keep-hourly", "keep-daily", "keep-weekly", "keep-monthly", "keep-yearly", "outdated-after"];
    private static readonly string[] _RemoteRequired = ["name", "host", "auth-id", "password"];
    private static readonly string[] _RemoteOptional = ["port", "fingerprint", "comment"];
    private static readonly string[] _BoolKeys = ["remove-vanished", "ignore-verified", "disable"];
    private static readonly string[] _AclRequired = ["path", "role"];

    // Jobs: "type/id" → changed fields or created job; deleted ones.
    private readonly Dictionary<string, Dictionary<string, object?>> _JobChanges = new(StringComparer.Ordinal);
    private readonly HashSet<string> _CreatedJobs = new(StringComparer.Ordinal);
    private readonly HashSet<string> _DeletedJobs = new(StringComparer.Ordinal);
    private readonly List<Dictionary<string, object?>> _CreatedRemotes = [];
    private readonly HashSet<string> _DeletedRemotes = new(StringComparer.Ordinal);
    private readonly HashSet<string> _CreatedNamespaceKeys = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _CreatedStorePaths = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _GcSchedules = new(StringComparer.Ordinal);

    // Formatted disk → datastore mounted on it.
    private readonly Dictionary<string, string> _FormattedDisks = new(StringComparer.Ordinal);

    // Sync between two PBS: created accounts (userid → tokens), set ACLs (path|role|auth-id).
    private readonly Dictionary<string, List<string>> _CreatedUsers = new(StringComparer.Ordinal);
    private readonly HashSet<string> _Acls = new(StringComparer.Ordinal);

    /// <summary>Last form received by POST disks/directory (tests: the disk and file system sent).</summary>
    public IReadOnlyDictionary<string, string>? LastDiskDirectory { get; private set; }

    private IEnumerable<string> CreatedNamespaces(string store) =>
        _CreatedNamespaceKeys.Where(k => k.StartsWith(store + "|", StringComparison.Ordinal)).Select(k => k[(store.Length + 1)..]);

    /// <summary>Jobs of the API (admin and config): deleted ones removed, changed fields applied, created ones added (never run).</summary>
    private List<Dictionary<string, object?>> ApplyJobConfig(string type, List<Dictionary<string, object?>> seeded)
    {
        // GC is not a configuration job (gc-schedule of the datastore).
        if (type == "gc")
            return seeded;
        var list = seeded.Where(j => !_DeletedJobs.Contains($"{type}/{j["id"]}")).Select(j => new Dictionary<string, object?>(j)).ToList();
        foreach (var job in list)
        {
            if (_JobChanges.TryGetValue($"{type}/{job["id"]}", out var changes))
                Merge(job, changes);
        }

        list.AddRange(_CreatedJobs.Where(k => k.StartsWith(type + "/", StringComparison.Ordinal) && !_DeletedJobs.Contains(k))
            .Select(k => new Dictionary<string, object?>(_JobChanges[k]) { ["id"] = k[(type.Length + 1)..] }));
        return list;
    }

    private static void Merge(Dictionary<string, object?> job, Dictionary<string, object?> changes)
    {
        foreach (var (key, value) in changes)
        {
            if (value is null)
                job.Remove(key);
            else
                job[key] = value;
        }
    }

    /// <summary>GET /config/{type}: the job configuration (same rights as their list).</summary>
    internal List<Dictionary<string, object?>> JobConfigs(string authId, string type)
    {
        lock (_Lock)
        {
            return Jobs(authId, type).Select(j => j.Where(p => p.Key == "id" || _ConfigKeys.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value)).ToList();
        }
    }

    /// <summary>POST /config/{type} (create) or PUT /config/{type}/{id} (modify, repeated "delete" to empty a field).</summary>
    internal object? SaveJob(string authId, string type, string? id, IFormCollection form)
    {
        lock (_Lock)
        {
            var creating = id is null;
            // Like PBS: the schema refuses any unknown key (400 "parameter verification errors").
            RefuseUnknownKeys(form, _ConfigKeys.Append("id").Append("delete").Append("digest"));
            id ??= form["id"].ToString();
            if (string.IsNullOrEmpty(id))
                throw new FakePveException(400, "parameter verification errors", new Dictionary<string, string> { ["id"] = "property is missing and it is not optional" });
            var key = $"{type}/{id}";
            var current = Jobs(Options.TokenId, type).FirstOrDefault(j => (string?)j["id"] == id);
            if (creating && current is not null)
                throw new FakePveException(400, $"job '{id}' already exists.");
            if (!creating && current is null)
                throw new FakePveException(400, $"job '{id}' does not exist.");
            var store = form["store"].ToString() is { Length: > 0 } s ? s : (string?)current?["store"] ?? "";
            if (_Stores.All(x => x.Name != store))
                throw new FakePveException(400, $"datastore '{store}' does not exist");
            Require(authId, $"/datastore/{store}", "Datastore.Modify");
            if (type == "sync")
            {
                var remote = form["remote"].ToString() is { Length: > 0 } r ? r : (string?)current?["remote"] ?? "";
                if (Remotes(authId).All(x => (string?)x["name"] != remote))
                    throw new FakePveException(400, $"remote '{remote}' does not exist");
                Require(authId, $"/remote/{remote}", "Remote.Read");
            }

            if (type == "prune" && creating && string.IsNullOrEmpty(form["schedule"]))
                throw new FakePveException(400, "parameter verification errors", new Dictionary<string, string> { ["schedule"] = "property is missing and it is not optional" });

            var changes = _JobChanges.GetValueOrDefault(key) ?? new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var name in _ConfigKeys.Where(k => form.ContainsKey(k)))
                changes[name] = Value(name, form[name]);
            foreach (var deleted in form["delete"].SelectMany(d => (d ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)))
                changes[deleted] = null;
            _JobChanges[key] = changes;
            if (creating)
            {
                _CreatedJobs.Add(key);
                _DeletedJobs.Remove(key);
                // A created job: no null field (nothing to remove from a new job).
                foreach (var empty in changes.Where(c => c.Value is null).Select(c => c.Key).ToList())
                    changes.Remove(empty);
            }

            return null;
        }
    }

    private static void RefuseUnknownKeys(IFormCollection form, IEnumerable<string> allowed)
    {
        var known = allowed.ToHashSet(StringComparer.Ordinal);
        var unknown = form.Keys.Where(k => !known.Contains(k)).ToList();
        if (unknown.Count > 0)
            throw new FakePveException(400, "parameter verification errors",
                unknown.ToDictionary(k => k, _ => "schema does not allow additional properties", StringComparer.Ordinal));
    }

    private static object? Value(string key, StringValues value)
    {
        var text = value.ToString();
        if (_IntKeys.Contains(key))
            return int.Parse(text, CultureInfo.InvariantCulture);
        if (_BoolKeys.Contains(key))
            return text is "1" or "true";
        return text;
    }

    /// <summary>DELETE /config/{type}/{id}.</summary>
    internal void DeleteJob(string authId, string type, string id)
    {
        lock (_Lock)
        {
            var current = Jobs(Options.TokenId, type).FirstOrDefault(j => (string?)j["id"] == id)
                          ?? throw new FakePveException(400, $"job '{id}' does not exist.");
            Require(authId, $"/datastore/{current["store"]}", "Datastore.Modify");
            _DeletedJobs.Add($"{type}/{id}");
            _CreatedJobs.Remove($"{type}/{id}");
        }
    }

    /// <summary>Remotes: the one of the off-site sync, then those added through the API (never the password).</summary>
    private List<Dictionary<string, object?>> AllRemotes() =>
    [
        .. new[] { new Dictionary<string, object?> { ["name"] = "offsite", ["host"] = "172.23.0.20", ["auth-id"] = "sync@pbs", ["comment"] = "PBS hors site" } }
            .Concat(_CreatedRemotes).Where(r => !_DeletedRemotes.Contains((string)r["name"]!))
    ];

    /// <summary>POST /config/remote (Remote.Modify on /remote).</summary>
    internal void AddRemote(string authId, IFormCollection form)
    {
        lock (_Lock)
        {
            Require(authId, "/remote", "Remote.Modify");
            RefuseUnknownKeys(form, _RemoteRequired.Concat(_RemoteOptional));
            var name = form["name"].ToString();
            foreach (var required in _RemoteRequired.Where(k => string.IsNullOrEmpty(form[k])))
                throw new FakePveException(400, "parameter verification errors", new Dictionary<string, string> { [required] = "property is missing and it is not optional" });
            if (AllRemotes().Any(r => (string?)r["name"] == name))
                throw new FakePveException(400, $"remote '{name}' already exists.");
            var remote = new Dictionary<string, object?> { ["name"] = name, ["host"] = form["host"].ToString(), ["auth-id"] = form["auth-id"].ToString() };
            foreach (var optional in _RemoteOptional.Where(k => !string.IsNullOrEmpty(form[k])))
                remote[optional] = optional == "port" ? int.Parse(form[optional].ToString(), CultureInfo.InvariantCulture) : form[optional].ToString();
            _DeletedRemotes.Remove(name);
            _CreatedRemotes.RemoveAll(r => (string?)r["name"] == name);
            _CreatedRemotes.Add(remote);
        }
    }

    /// <summary>GET /access/users (Sys.Audit on /access/users): root@pam and the created accounts.</summary>
    internal List<Dictionary<string, object?>> Users(string authId, bool includeTokens = false)
    {
        lock (_Lock)
        {
            Require(authId, "/access/users", "Sys.Audit");
            return [.. _CreatedUsers.Keys.Prepend("root@pam").Select(u => UserRow(u, includeTokens))];
        }
    }

    /// <summary>GET /access/users/{userid}/token: its tokens (full identifier, like PBS), never the secret.</summary>
    internal List<Dictionary<string, object?>> Tokens(string authId, string userid)
    {
        lock (_Lock)
        {
            Require(authId, "/access/users", "Sys.Audit");
            if (!_CreatedUsers.TryGetValue(userid, out var tokens))
                throw new FakePveException(400, $"no such user '{userid}'");
            return [.. tokens.Select(t => new Dictionary<string, object?> { ["tokenid"] = $"{userid}!{t}", ["enable"] = true })];
        }
    }

    /// <summary>POST /access/users (Permissions.Modify on /access/users): refused if the account exists, like PBS.</summary>
    internal void CreateUser(string authId, IFormCollection form)
    {
        lock (_Lock)
        {
            Require(authId, "/access/users", "Permissions.Modify");
            var userid = form["userid"].ToString();
            if (!userid.Contains('@', StringComparison.Ordinal))
                throw new FakePveException(400, "parameter verification errors", new Dictionary<string, string> { ["userid"] = "value does not match the regex pattern" });
            if (userid == "root@pam" || !_CreatedUsers.TryAdd(userid, []))
                throw new FakePveException(400, $"user '{userid}' already exists.");
            if (!string.IsNullOrEmpty(form["comment"]))
                _UserComments[userid] = form["comment"].ToString();
        }
    }

    /// <summary>POST /access/users/{userid}/token/{name}: the secret returned only once ({ tokenid, value }), refused if the token exists.</summary>
    internal Dictionary<string, object?> CreateToken(string authId, string userid, string name, long expire = 0)
    {
        lock (_Lock)
        {
            Require(authId, "/access/users", "Permissions.Modify");
            if (!_CreatedUsers.TryGetValue(userid, out var tokens))
                throw new FakePveException(400, $"user '{userid}' does not exist.");
            if (tokens.Contains(name))
                throw new FakePveException(400, $"token '{name}' for user '{userid}' already exists.");
            tokens.Add(name);
            _TokenExpires[$"{userid}!{name}"] = expire;
            return new Dictionary<string, object?> { ["tokenid"] = $"{userid}!{name}", ["value"] = Guid.NewGuid().ToString() };
        }
    }

    /// <summary>DELETE /access/users/{userid}/token/{name}.</summary>
    internal void DeleteToken(string authId, string userid, string name)
    {
        lock (_Lock)
        {
            Require(authId, "/access/users", "Permissions.Modify");
            if (!_CreatedUsers.TryGetValue(userid, out var tokens) || !tokens.Remove(name))
                throw new FakePveException(400, $"no such token '{name}' for user '{userid}'");
            // Like PBS: the token's ACLs go with it.
            ForgetAuthId($"{userid}!{name}");
        }
    }

    /// <summary>PUT /access/acl (Permissions.Modify on /access/acl; "Unprivileged API tokens can't set ACL items" otherwise).</summary>
    internal void UpdateAcl(string authId, IFormCollection form)
    {
        lock (_Lock)
        {
            if (!Can(authId, "/access/acl", "Permissions.Modify"))
                throw new FakePveException(403, "Unprivileged API tokens can't set ACL items.");
            foreach (var required in _AclRequired.Where(k => string.IsNullOrEmpty(form[k])))
                throw new FakePveException(400, "parameter verification errors", new Dictionary<string, string> { [required] = "property is missing and it is not optional" });
            var target = form["auth-id"].ToString();
            var user = target.Split('!')[0];
            if (target.Length == 0 || (user != "root@pam" && !_CreatedUsers.ContainsKey(user)))
                throw new FakePveException(400, $"no such user '{target}'");
            var key = $"{form["path"]}|{form["role"]}|{target}";
            if (form["delete"].ToString() is "1" or "true")
            {
                _Acls.Remove(key);
                _AclPropagate.Remove(key);
                return;
            }

            _Acls.Add(key);
            _AclPropagate[key] = form["propagate"].ToString() is not ("0" or "false");
        }
    }

    /// <summary>DELETE /config/remote/{name}.</summary>
    internal void DeleteRemote(string authId, string name)
    {
        lock (_Lock)
        {
            Require(authId, "/remote", "Remote.Modify");
            if (AllRemotes().All(r => (string?)r["name"] != name))
                throw new FakePveException(400, $"remote '{name}' does not exist.");
            _DeletedRemotes.Add(name);
        }
    }

    /// <summary>GET /config/datastore: name, path, scheduled garbage collection, note.</summary>
    internal List<Dictionary<string, object?>> DatastoreConfigs(string authId)
    {
        lock (_Lock)
        {
            return VisibleStores(authId).Select(s => new Dictionary<string, object?>
            {
                ["name"] = s.Name, ["path"] = _CreatedStorePaths.GetValueOrDefault(s.Name) ?? $"/mnt/datastore/{s.Name}",
                ["gc-schedule"] = _GcSchedules.GetValueOrDefault(s.Name) ?? (_CreatedStorePaths.ContainsKey(s.Name) ? null : "daily"), ["comment"] = s.Comment
            }).ToList();
        }
    }

    /// <summary>POST /config/datastore (Datastore.Allocate on /datastore): the chunk store created by a task, like PBS 3 and 4.</summary>
    internal string CreateDatastore(string authId, IFormCollection form)
    {
        lock (_Lock)
        {
            Require(authId, "/datastore", "Datastore.Allocate");
            var name = form["name"].ToString();
            var path = form["path"].ToString();
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(path))
                throw new FakePveException(400, "parameter verification errors", new Dictionary<string, string> { ["path"] = "property is missing and it is not optional" });
            AddStore(name, path, form["comment"].ToString(), 4L << 40);
            if (!string.IsNullOrEmpty(form["gc-schedule"]))
                _GcSchedules[name] = form["gc-schedule"].ToString();
            return NewTask("create-datastore", name, authId, finished: true, "OK", DateTimeOffset.UtcNow, [$"Chunkstore create: 1%", "TASK OK"]);
        }
    }

    private void AddStore(string name, string path, string comment, long size)
    {
        if (_Stores.Any(s => s.Name == name))
            throw new FakePveException(400, $"datastore '{name}' already exists.");
        if (_CreatedStorePaths.ContainsValue(path) || _Stores.Any(s => $"/mnt/datastore/{s.Name}" == path))
            throw new FakePveException(400, $"datastore path '{path}' already in use.");
        _Stores.Add(new FakeStore(name, size, 0, 999, comment, null, 1.0));
        _CreatedStorePaths[name] = path;
    }

    /// <summary>PUT /config/datastore/{name}: only the scheduled garbage collection (gc-schedule) is followed.</summary>
    internal void UpdateDatastore(string authId, string name, IFormCollection form)
    {
        lock (_Lock)
        {
            EnsureStore(authId, name);
            Require(authId, $"/datastore/{name}", "Datastore.Modify");
            if (!string.IsNullOrEmpty(form["gc-schedule"]))
                _GcSchedules[name] = form["gc-schedule"].ToString();
        }
    }

    private sealed record FakeDisk(string Name, long Size, string Model, string Serial, string Used, string? MountedStore);

    private IEnumerable<FakeDisk> Disks()
    {
        yield return new FakeDisk("sda", 480L << 30, "Samsung SSD 870", "S6PNNS0T123456", "partitions", null);
        yield return new FakeDisk("sdb", 24L << 40, "PERC H755 RAID", "6b8ca3a0f1e2d3c4", "partitions", Backups);
        yield return new FakeDisk("sdd", 32L << 40, "PERC H755 RAID", "6b8ca3a0f1e2d3c5", "partitions", Archive);
        yield return _FormattedDisks.TryGetValue("sdc", out var store)
            ? new FakeDisk("sdc", 2L << 40, "WDC WD20EFZX", "WD-WX12A3456789", "partitions", store)
            : new FakeDisk("sdc", 2L << 40, "WDC WD20EFZX", "WD-WX12A3456789", "unused", null);
        yield return new FakeDisk("sde", 1L << 40, "ST1000NM0055", "ZBS1ABCD", "zfs", null);
    }

    /// <summary>GET /nodes/localhost/disks/list (Sys.Audit on /system/disks); partitions with include-partitions.</summary>
    internal List<Dictionary<string, object?>> DiskList(string authId, bool partitions)
    {
        lock (_Lock)
        {
            Require(authId, "/system/disks", "Sys.Audit");
            return Disks().Select(d =>
            {
                var disk = new Dictionary<string, object?>
                {
                    ["name"] = d.Name, ["devpath"] = $"/dev/{d.Name}", ["size"] = d.Size, ["model"] = d.Model, ["serial"] = d.Serial, ["used"] = d.Used,
                    ["disk-type"] = d.Name == "sda" ? "ssd" : "hdd", ["status"] = "passed", ["gpt"] = d.Used == "partitions", ["wearout"] = d.Name == "sda" ? 97 : null
                };
                if (partitions && d.Used == "partitions")
                {
                    disk["partitions"] = d.Name == "sda"
                        ? new[]
                        {
                            Partition("sda1", 512L << 20, "EFI", "vfat", true), Partition("sda2", (480L << 30) - (512L << 20), "LVM", null, false)
                        }
                        : [Partition($"{d.Name}1", d.Size, "filesystem", "ext4", true)];
                }

                return disk;
            }).ToList();
        }
    }

    private static Dictionary<string, object?> Partition(string name, long size, string used, string? filesystem, bool mounted) => new()
    {
        ["name"] = name, ["devpath"] = $"/dev/{name}", ["size"] = size, ["used"] = used, ["filesystem"] = filesystem, ["mounted"] = mounted, ["gpt"] = true
    };

    /// <summary>GET /nodes/localhost/disks/directory: the datastore mounts (systemd unit, path, device).</summary>
    internal List<Dictionary<string, object?>> DiskDirectories(string authId)
    {
        lock (_Lock)
        {
            Require(authId, "/system/disks", "Sys.Audit");
            return Disks().Where(d => d.MountedStore is not null).Select(d => new Dictionary<string, object?>
            {
                ["unitfile"] = $"/etc/systemd/system/mnt-datastore-{d.MountedStore}.mount", ["path"] = $"/mnt/datastore/{d.MountedStore}",
                ["device"] = $"/dev/{d.Name}1", ["filesystem"] = "ext4", ["options"] = "defaults", ["removable"] = false
            }).ToList();
        }
    }

    /// <summary>
    ///     POST /nodes/localhost/disks/directory (Sys.Modify on /system/disks, Datastore.Allocate with add-datastore): like PBS, refused
    ///     if the disk is not "unused"; otherwise formatted, mounted under /mnt/datastore/{name} and datastore created, by a task.
    /// </summary>
    internal string CreateDiskDirectory(string authId, IFormCollection form)
    {
        lock (_Lock)
        {
            Require(authId, "/system/disks", "Sys.Modify");
            LastDiskDirectory = form.ToDictionary(f => f.Key, f => f.Value.ToString(), StringComparer.Ordinal);
            var name = form["name"].ToString();
            var diskName = form["disk"].ToString();
            var disk = Disks().FirstOrDefault(d => d.Name == diskName) ?? throw new FakePveException(400, $"no such disk '{diskName}'");
            if (disk.Used != "unused")
                throw new FakePveException(400, $"disk '{diskName}' is already in use.");
            var add = form["add-datastore"].ToString() is "1" or "true";
            if (add)
            {
                Require(authId, "/datastore", "Datastore.Allocate");
                AddStore(name, $"/mnt/datastore/{name}", "", disk.Size);
            }

            _FormattedDisks[diskName] = name;
            return NewTask("dircreate", name, authId, finished: true, "OK", DateTimeOffset.UtcNow,
                [$"create datastore '{name}' on disk {diskName}", $"filesystem: {form["filesystem"]}", "TASK OK"]);
        }
    }

    /// <summary>POST /admin/datastore/{store}/namespace (Datastore.Modify): the parent must exist.</summary>
    internal object CreateNamespace(string authId, string store, IFormCollection form)
    {
        lock (_Lock)
        {
            EnsureStore(authId, store);
            Require(authId, $"/datastore/{store}", "Datastore.Modify");
            var parent = form["parent"].ToString().Trim('/');
            var name = form["name"].ToString();
            var existing = Namespaces(authId, store).Select(n => (string)n["ns"]!).ToHashSet(StringComparer.Ordinal);
            if (!existing.Contains(parent))
                throw new FakePveException(400, $"parent namespace '{parent}' does not exist");
            var full = parent.Length == 0 ? name : $"{parent}/{name}";
            if (existing.Contains(full))
                throw new FakePveException(400, $"namespace '{full}' already exists");
            _CreatedNamespaceKeys.Add($"{store}|{full}");
            return new Dictionary<string, object?> { ["ns"] = full };
        }
    }
}

internal static class FakePbsConfigApi
{
    public static void Map(RouteGroupBuilder api, FakePbsState state)
    {
        const string types = "{type:regex(^(sync|prune|verify)$)}";
        api.MapGet($"/config/{types}", (HttpContext context, string type) => FakePveApp.Data(state.JobConfigs(FakePbsState.AuthId(context), type)));
        api.MapPost($"/config/{types}", async (HttpContext context, string type) =>
            FakePveApp.Data(state.SaveJob(FakePbsState.AuthId(context), type, null, await context.Request.ReadFormAsync())));
        api.MapPut($"/config/{types}/{{id}}", async (HttpContext context, string type, string id) =>
            FakePveApp.Data(state.SaveJob(FakePbsState.AuthId(context), type, id, await context.Request.ReadFormAsync())));
        api.MapDelete($"/config/{types}/{{id}}", (HttpContext context, string type, string id) =>
        {
            state.DeleteJob(FakePbsState.AuthId(context), type, id);
            return FakePveApp.Data(null);
        });
        api.MapPost("/config/remote", async (HttpContext context) =>
        {
            state.AddRemote(FakePbsState.AuthId(context), await context.Request.ReadFormAsync());
            return FakePveApp.Data(null);
        });
        api.MapDelete("/config/remote/{name}", (HttpContext context, string name) =>
        {
            state.DeleteRemote(FakePbsState.AuthId(context), name);
            return FakePveApp.Data(null);
        });
        api.MapGet("/config/datastore", (HttpContext context) => FakePveApp.Data(state.DatastoreConfigs(FakePbsState.AuthId(context))));
        api.MapPost("/config/datastore", async (HttpContext context) =>
            FakePveApp.Data(state.CreateDatastore(FakePbsState.AuthId(context), await context.Request.ReadFormAsync())));
        api.MapPut("/config/datastore/{name}", async (HttpContext context, string name) =>
        {
            state.UpdateDatastore(FakePbsState.AuthId(context), name, await context.Request.ReadFormAsync());
            return FakePveApp.Data(null);
        });
        api.MapGet("/nodes/{node}/disks/list", (HttpContext context) =>
            FakePveApp.Data(state.DiskList(FakePbsState.AuthId(context), context.Request.Query["include-partitions"].ToString() is "1" or "true")));
        api.MapGet("/nodes/{node}/disks/directory", (HttpContext context) => FakePveApp.Data(state.DiskDirectories(FakePbsState.AuthId(context))));
        api.MapPost("/nodes/{node}/disks/directory", async (HttpContext context) =>
            FakePveApp.Data(state.CreateDiskDirectory(FakePbsState.AuthId(context), await context.Request.ReadFormAsync())));
        api.MapGet("/access/users", (HttpContext context) =>
            FakePveApp.Data(state.Users(FakePbsState.AuthId(context), context.Request.Query["include_tokens"].ToString() is "1" or "true")));
        api.MapDelete("/access/users/{userid}", (HttpContext context, string userid) =>
        {
            state.DeleteUser(FakePbsState.AuthId(context), userid);
            return FakePveApp.Data(null);
        });
        api.MapPut("/access/users/{userid}", async (HttpContext context, string userid) =>
        {
            state.UpdateUser(FakePbsState.AuthId(context), userid, await context.Request.ReadFormAsync());
            return FakePveApp.Data(null);
        });
        api.MapGet("/access/acl", (HttpContext context) => FakePveApp.Data(state.AclList(FakePbsState.AuthId(context))));
        api.MapGet("/access/users/{userid}/token", (HttpContext context, string userid) => FakePveApp.Data(state.Tokens(FakePbsState.AuthId(context), userid)));
        api.MapPost("/access/users", async (HttpContext context) =>
        {
            state.CreateUser(FakePbsState.AuthId(context), await context.Request.ReadFormAsync());
            return FakePveApp.Data(null);
        });
        api.MapPost("/access/users/{userid}/token/{name}", async (HttpContext context, string userid, string name) =>
        {
            var form = context.Request.HasFormContentType ? await context.Request.ReadFormAsync() : null;
            var expire = long.TryParse(form?["expire"].ToString(), CultureInfo.InvariantCulture, out var e) ? e : 0;
            return FakePveApp.Data(state.CreateToken(FakePbsState.AuthId(context), userid, name, expire));
        });
        api.MapDelete("/access/users/{userid}/token/{name}", (HttpContext context, string userid, string name) =>
        {
            state.DeleteToken(FakePbsState.AuthId(context), userid, name);
            return FakePveApp.Data(null);
        });
        api.MapPut("/access/acl", async (HttpContext context) =>
        {
            state.UpdateAcl(FakePbsState.AuthId(context), await context.Request.ReadFormAsync());
            return FakePveApp.Data(null);
        });
        api.MapPost("/admin/datastore/{store}/namespace", async (HttpContext context, string store) =>
            FakePveApp.Data(state.CreateNamespace(FakePbsState.AuthId(context), store, await context.Request.ReadFormAsync())));
    }
}
