using System.Collections.Concurrent;
using System.Globalization;

namespace Wilco.FakePve;

/// <summary>
///     Per-person Proxmox identities in the real Proxmox VE 9.2 format: the simulated token plays the provisioning token,
///     with the Proxmox refusals: realm other than "wilco" (<c>Realm.AllocateUser</c>), group outside "wilco-*"
///     (<c>User.Modify</c>), <c>enable</c> changed on a user of the realm (<c>User.Modify</c> on <c>/access/groups</c>), ACL
///     (<c>Permissions.Modify</c>). Created users and tokens live in memory; a token secret is only returned at its creation.
/// </summary>
public sealed partial class FakePveState
{
    private const string WilcoRealm = "wilco";

    private readonly object _IdentityLock = new();
    private readonly Dictionary<string, FakeIdentityUser> _IdentityUsers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _IdentityGroups = new(StringComparer.Ordinal)
    {
        ["wilco-admin-infra"] = "PVEAdmin", ["wilco-operateur-infra"] = "PVEVMAdmin", ["wilco-lecture-infra"] = "PVEAuditor",
        ["wilco-systeme"] = "PVEVMAdmin", ["wilco-labo"] = "PVEVMAdmin", ["wilco-modeles"] = "PVEVMAdmin",
        // Fine-grained scopes: group without an ACL (empty role), rights are set object by object.
        ["wilco-portee"] = ""
    };

    private readonly List<(string Group, string Member)> _IdentityExtraMembers = [];

    // ACLs set by the provisioning token: client role on a client's pool, profile roles of the fine-grained scopes.
    private readonly List<(string Path, string User, string Role)> _IdentityAcl = [];

    private const string ClientPrefix = "wilco-client-";
    private const string PortalRole = "wilco-portail";

    private static readonly Dictionary<string, (string Privs, int Special)> _IdentityRoles = new(StringComparer.Ordinal)
    {
        ["PVEAuditor"] = ("Datastore.Audit,Pool.Audit,Sys.Audit,VM.Audit", 0),
        ["PVEVMAdmin"] = ("Datastore.Audit,Pool.Audit,Sys.Audit,VM.Audit,VM.Console,VM.PowerMgmt,VM.Snapshot,VM.Config.Disk", 0),
        ["PVEAdmin"] = ("Datastore.Allocate,Pool.Allocate,Sys.Audit,Sys.Console,VM.Allocate,VM.Audit,VM.Console,VM.PowerMgmt", 0),
        ["Administrator"] = ("Permissions.Modify,Sys.Modify,Sys.Audit,VM.Allocate,VM.Audit", 0),
        [PortalRole] = ("VM.PowerMgmt", 0),
        // Profile roles (preparation: a role with the same name as the group), granted to people with a fine-grained scope.
        ["wilco-admin-infra"] = ("Datastore.Allocate,Pool.Allocate,Sys.Audit,Sys.Console,VM.Allocate,VM.Audit,VM.Console,VM.PowerMgmt", 0),
        ["wilco-operateur-infra"] = ("Datastore.Audit,Pool.Audit,Sys.Audit,VM.Audit,VM.Console,VM.PowerMgmt,VM.Snapshot,VM.Config.Disk", 0),
        ["wilco-operateur-infra-labo"] = ("Pool.Audit,VM.Audit,VM.PowerMgmt,VM.Console", 0),
        ["wilco-lecture-infra"] = ("Datastore.Audit,Pool.Audit,Sys.Audit,VM.Audit", 0),
        // Reduced role for storages and networks: use, not administer.
        ["wilco-ressources"] = ("Datastore.AllocateSpace,Datastore.Audit,SDN.Use,SDN.Audit", 0)
    };

    // Paths where the provisioning token holds Permissions.Modify ("Yes, bounded"), never "/".
    private static readonly string[] _AclRoots = ["/pool", "/vms", "/storage", "/sdn", "/nodes"];

    /// <summary>Test: the ACLs set for users of the "wilco" realm (path, user, role).</summary>
    public IReadOnlyList<(string Path, string User, string Role)> IdentityAcl()
    {
        lock (_IdentityLock)
            return [.. _IdentityAcl];
    }

    /// <summary>Test: one more ACL for a user (for example an extra role on a client's account, set by hand).</summary>
    public void SeedIdentityAcl(string path, string user, string role)
    {
        lock (_IdentityLock)
            _IdentityAcl.Add((path, user, role));
    }

    /// <summary>
    ///     PUT /access/acl: like Proxmox for the provisioning token, which holds <c>Permissions.Modify</c> on <c>/pool</c>, <c>/vms</c>,
    ///     <c>/storage</c>, <c>/sdn</c> and <c>/nodes</c> only: elsewhere (<c>/</c>, <c>/access</c>…) 403; unknown role: 400;
    ///     unknown user: 500. The fake only handles user ACLs (neither groups nor tokens: 403).
    /// </summary>
    internal IResult SetIdentityAcl(IReadOnlyDictionary<string, string> form)
    {
        var path = form.GetValueOrDefault("path") ?? "";
        var role = form.GetValueOrDefault("roles") ?? "";
        if (!_AclRoots.Any(r => path == r || path.StartsWith(r + "/", StringComparison.Ordinal)) || form.ContainsKey("groups") || form.ContainsKey("tokens"))
            throw new FakePveException(403, $"Permission check failed ({(path.Length == 0 ? "/" : path)}, Permissions.Modify)");
        if (!_IdentityRoles.ContainsKey(role))
            throw new FakePveException(400, "Parameter verification failed.", new Dictionary<string, string> { ["roles"] = $"role '{role}' does not exist" });
        var user = form.GetValueOrDefault("users") ?? "";
        lock (_IdentityLock)
        {
            RequireAclUser(user);
            _IdentityAcl.RemoveAll(a => a.Path == path && a.User == user && a.Role == role);
            if (form.GetValueOrDefault("delete") != "1")
                _IdentityAcl.Add((path, user, role));
        }

        return FakePveApp.Data(null);
    }

    private void RequireAclUser(string user)
    {
        if (!_IdentityUsers.ContainsKey(user))
            throw new FakePveException(500, $"user '{user}' does not exist");
    }

    /// <summary>
    ///     Right of a wilco realm account without a group on / (a client's account, person with a fine-grained scope) on a VM: a role that carries
    ///     the privilege on <c>/vms/&lt;n°&gt;</c> or on the VM's pool, otherwise 403 like Proxmox. Another caller is not checked here (the
    ///     application's token; a person in their profile's group, whose ACL is on /).
    /// </summary>
    internal void RequireClientRight(FakeGuest guest, string privilege)
    {
        var caller = Caller;
        var bang = caller.LastIndexOf('!');
        var user = bang > 0 ? caller[..bang] : caller;
        if (!IsWilcoUser(user))
            return;
        var vm = "/vms/" + guest.VmId.ToString(CultureInfo.InvariantCulture);
        lock (_IdentityLock)
        {
            if (!user.StartsWith(ClientPrefix, StringComparison.Ordinal) && _IdentityUsers.TryGetValue(user, out var person)
                                                                          && person.Groups.Any(g => _IdentityGroups.GetValueOrDefault(g) is { Length: > 0 }))
                return;
            if (_IdentityAcl.Any(a => a.User == user && (a.Path == vm || (guest.Pool is { } pool && a.Path == "/pool/" + pool))
                                      && _IdentityRoles.TryGetValue(a.Role, out var r) && r.Privs.Split(',').Contains(privilege)))
                return;
        }

        throw new FakePveException(403, $"Permission check failed ({vm}, {privilege})");
    }

    /// <summary>Test: one more group (for example a "wilco-*" group that would carry <c>Administrator</c>), and its members outside the realm.</summary>
    public void SeedIdentityGroup(string name, string roleId, params string[] foreignMembers)
    {
        lock (_IdentityLock)
        {
            _IdentityGroups[name] = roleId;
            _IdentityExtraMembers.AddRange(foreignMembers.Select(m => (name, m)));
        }
    }

    /// <summary>Test: a removed group (hookup script not replayed yet).</summary>
    public void RemoveIdentityGroup(string name)
    {
        lock (_IdentityLock)
            _IdentityGroups.Remove(name);
    }

    /// <summary>Test: the users of the "wilco" realm (identifier → groups, tokens).</summary>
    public IReadOnlyDictionary<string, (IReadOnlyList<string> Groups, IReadOnlyList<string> Tokens)> IdentityUsers()
    {
        lock (_IdentityLock)
            return _IdentityUsers.ToDictionary(u => u.Key, u => ((IReadOnlyList<string>)u.Value.Groups.ToList(), (IReadOnlyList<string>)u.Value.Tokens.Keys.Order(StringComparer.Ordinal).ToList()));
    }

    /// <summary>Test: the secret of a token as returned at its creation (to check that it is written nowhere else).</summary>
    public string? IdentityTokenSecret(string userId, string tokenName)
    {
        lock (_IdentityLock)
            return _IdentityUsers.TryGetValue(userId, out var user) && user.Tokens.TryGetValue(tokenName, out var token) ? token.Secret : null;
    }

    private static readonly AsyncLocal<string?> _Caller = new();

    /// <summary>
    ///     Token making the current request (<c>utilisateur!nom</c>): the application's, or that of a person of the wilco realm
    ///     ; tasks and console tickets bear its name, as on a real Proxmox.
    /// </summary>
    public string Caller => _Caller.Value ?? Options.TokenId;

    /// <summary>
    ///     Authenticates a request by the token of a person of the wilco realm ("PVEAPIToken=utilisateur!nom=secret"): active user,
    ///     known token, not expired, exact secret. Keeps the caller for the request (<see cref="Caller" />).
    /// </summary>
    internal bool AuthenticateIdentity(string header)
    {
        const string prefix = "PVEAPIToken=";
        if (!header.StartsWith(prefix, StringComparison.Ordinal) || header.LastIndexOf('=') is var eq && eq <= prefix.Length)
            return false;
        var tokenId = header[prefix.Length..eq];
        var secret = header[(eq + 1)..];
        var bang = tokenId.LastIndexOf('!');
        if (bang <= 0)
            return false;
        lock (_IdentityLock)
        {
            if (!_IdentityUsers.TryGetValue(tokenId[..bang], out var user) || !user.Enabled || !user.Tokens.TryGetValue(tokenId[(bang + 1)..], out var token)
                || (token.Expire > 0 && token.Expire < DateTimeOffset.UtcNow.ToUnixTimeSeconds())
                || !System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(token.Secret), System.Text.Encoding.UTF8.GetBytes(secret)))
                return false;
        }

        _Caller.Value = tokenId;
        return true;
    }

    private static bool IsWilcoUser(string userId) => userId.EndsWith("@" + WilcoRealm, StringComparison.Ordinal);

    /// <summary>Rows of GET /access/users for the "wilco" realm (with <c>groups</c> as a list and <c>tokens</c>, like <c>full=1</c>).</summary>
    internal List<Dictionary<string, object?>> AccessWilcoUsers()
    {
        lock (_IdentityLock)
            return _IdentityUsers.OrderBy(u => u.Key, StringComparer.Ordinal).Select(u => new Dictionary<string, object?>
            {
                ["userid"] = u.Key, ["enable"] = u.Value.Enabled ? 1 : 0, ["expire"] = 0, ["realm-type"] = "openid", ["comment"] = u.Value.Comment,
                ["groups"] = string.Join(',', u.Value.Groups),
                // null, not an empty list: what Proxmox answers for an account without a token.
                ["tokens"] = u.Value.Tokens.IsEmpty ? null : u.Value.Tokens.OrderBy(t => t.Key, StringComparer.Ordinal)
                    .Select(t => new Dictionary<string, object?> { ["tokenid"] = t.Key, ["expire"] = t.Value.Expire, ["privsep"] = 0 }).ToList()
            }).ToList();
    }

    /// <summary>PUT on a user of the "wilco" realm: groups are replaced, <c>enable</c> is refused.</summary>
    internal IResult UpdateWilcoUser(string userId, IReadOnlyDictionary<string, string>? form)
    {
        lock (_IdentityLock)
        {
            var user = RequireIdentityUser(userId);
            if (form is not null && form.ContainsKey("enable"))
                throw new FakePveException(403, "Permission check failed (/access/groups, User.Modify)");
            if (form is not null && form.TryGetValue("groups", out var groups))
            {
                var wanted = CheckIdentityGroups(groups);
                user.Groups.Clear();
                user.Groups.AddRange(wanted);
            }
        }

        return FakePveApp.Data(null);
    }

    internal IResult CreateWilcoUser(IReadOnlyDictionary<string, string> form)
    {
        var userId = form.GetValueOrDefault("userid") ?? throw new FakePveException(400, "Parameter verification failed.", new Dictionary<string, string> { ["userid"] = "property is missing and it is not optional" });
        var realm = userId.Contains('@', StringComparison.Ordinal) ? userId[(userId.LastIndexOf('@') + 1)..] : "";
        if (realm != WilcoRealm)
            throw new FakePveException(403, $"Permission check failed (/access/realm/{realm}, Realm.AllocateUser)");
        lock (_IdentityLock)
        {
            var groups = CheckIdentityGroups(form.GetValueOrDefault("groups") ?? "");
            if (_IdentityUsers.ContainsKey(userId))
                throw new FakePveException(500, $"user '{userId}' already exists");
            var user = new FakeIdentityUser { Comment = form.GetValueOrDefault("comment") ?? "", Enabled = form.GetValueOrDefault("enable") != "0" };
            user.Groups.AddRange(groups);
            _IdentityUsers[userId] = user;
        }

        return FakePveApp.Data(null);
    }

    internal IResult DeleteWilcoUser(string userId)
    {
        lock (_IdentityLock)
        {
            RequireIdentityUser(userId);
            _IdentityUsers.Remove(userId);
            // Proxmox removes the ACLs of a deleted user.
            _IdentityAcl.RemoveAll(a => a.User == userId);
        }

        return FakePveApp.Data(null);
    }

    internal IResult CreateWilcoToken(string userId, string name, IReadOnlyDictionary<string, string> form)
    {
        lock (_IdentityLock)
        {
            var user = RequireIdentityUser(userId);
            if (user.Tokens.ContainsKey(name))
                throw new FakePveException(500, $"Token already exists: {userId}!{name}");
            var expire = long.Parse(form.GetValueOrDefault("expire") ?? "0", CultureInfo.InvariantCulture);
            var token = new FakeIdentityToken { Expire = expire, Secret = Guid.NewGuid().ToString("D") };
            user.Tokens[name] = token;
            return FakePveApp.Data(new Dictionary<string, object?>
            {
                ["full-tokenid"] = $"{userId}!{name}", ["info"] = new Dictionary<string, object?> { ["privsep"] = form.GetValueOrDefault("privsep") ?? "1", ["expire"] = expire },
                ["value"] = token.Secret
            });
        }
    }

    internal IResult DeleteWilcoToken(string userId, string name)
    {
        lock (_IdentityLock)
        {
            if (!RequireIdentityUser(userId).Tokens.TryRemove(name, out _))
                throw new FakePveException(500, $"no such token ('{userId}!{name}')");
        }

        return FakePveApp.Data(null);
    }

    /// <summary>GET /access/groups: the "wilco-*" groups with their members (<c>users</c>, comma-separated list).</summary>
    internal List<Dictionary<string, object?>> AccessGroups()
    {
        lock (_IdentityLock)
            return _IdentityGroups.Keys.Order(StringComparer.Ordinal).Select(g => new Dictionary<string, object?>
            {
                ["groupid"] = g, ["comment"] = "", ["users"] = string.Join(',', IdentityMembers(g))
            }).ToList();
    }

    /// <summary>
    ///     GET /access/acl, as a real Proxmox returns it to the application's token: the token's user on <c>/</c> and, on each masked
    ///     node (FAKEPVE_MASKED_NODES), the two roles that replace those of <c>/</c> (see <see cref="Permissions" />); then the ACL of
    ///     each group, on <c>/</c>.
    /// </summary>
    internal List<Dictionary<string, object?>> AccessAcl()
    {
        static Dictionary<string, object?> Entry(string path, string type, string ugid, string role) =>
            new() { ["path"] = path, ["type"] = type, ["ugid"] = ugid, ["roleid"] = role, ["propagate"] = 1 };

        var bang = Options.TokenId.IndexOf('!', StringComparison.Ordinal);
        var user = bang > 0 ? Options.TokenId[..bang] : Options.TokenId;
        var acl = new List<Dictionary<string, object?>> { Entry("/", "user", user, "Administrator") };
        foreach (var node in Options.MaskedNodes)
            acl.AddRange([Entry("/nodes/" + node, "user", user, "WilcoApt"), Entry("/nodes/" + node, "user", user, "WilcoReboot")]);
        lock (_IdentityLock)
        {
            acl.AddRange(_IdentityGroups.Where(g => g.Value.Length > 0).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => Entry("/", "group", g.Key, g.Value)));
            acl.AddRange(_IdentityAcl.Select(a => Entry(a.Path, "user", a.User, a.Role)));
        }

        return acl;
    }

    /// <summary>GET /access/roles: role and privileges (comma-separated list).</summary>
    internal static List<Dictionary<string, object?>> AccessRoles() =>
        _IdentityRoles.Select(r => new Dictionary<string, object?> { ["roleid"] = r.Key, ["privs"] = r.Value.Privs, ["special"] = r.Value.Special }).ToList();

    private List<string> IdentityMembers(string group) =>
        [.. _IdentityUsers.Where(u => u.Value.Groups.Contains(group)).Select(u => u.Key), .. _IdentityExtraMembers.Where(m => m.Group == group).Select(m => m.Member)];

    private FakeIdentityUser RequireIdentityUser(string userId) =>
        _IdentityUsers.TryGetValue(userId, out var user) ? user : throw new FakePveException(500, $"no such user ('{userId}')");

    private List<string> CheckIdentityGroups(string groups)
    {
        var wanted = groups.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        foreach (var group in wanted)
        {
            if (!group.StartsWith("wilco-", StringComparison.Ordinal))
                throw new FakePveException(403, $"Permission check failed (/access/groups/{group}, User.Modify)");
            if (!_IdentityGroups.ContainsKey(group))
                throw new FakePveException(500, $"group '{group}' does not exist");
        }

        return wanted;
    }

    private sealed class FakeIdentityUser
    {
        public string Comment { get; init; } = "";
        public bool Enabled { get; init; } = true;
        public List<string> Groups { get; } = [];
        public ConcurrentDictionary<string, FakeIdentityToken> Tokens { get; } = new(StringComparer.Ordinal);
    }

    private sealed class FakeIdentityToken
    {
        public long Expire { get; init; }
        public string Secret { get; init; } = "";
    }
}

/// <summary>Routes of the fake cluster's Proxmox identities (FakePveState.Identites).</summary>
internal static class FakePveIdentityApi
{
    public static void Map(RouteGroupBuilder api, FakePveState state)
    {
        api.MapPost("/access/users", async (HttpRequest request) => state.CreateWilcoUser(await FakePveApp.FormAsync(request)));
        api.MapDelete("/access/users/{userid}", (string userid) => state.DeleteWilcoUser(userid));
        api.MapPost("/access/users/{userid}/token/{name}", async (string userid, string name, HttpRequest request) =>
            state.CreateWilcoToken(userid, name, await FakePveApp.FormAsync(request)));
        api.MapDelete("/access/users/{userid}/token/{name}", (string userid, string name) => state.DeleteWilcoToken(userid, name));
        api.MapGet("/access/groups", () => FakePveApp.Data(state.AccessGroups()));
        api.MapGet("/access/acl", () => FakePveApp.Data(state.AccessAcl()));
        api.MapGet("/access/roles", () => FakePveApp.Data(FakePveState.AccessRoles()));
        // The provisioning token holds Permissions.Modify on /pool, /vms, /storage, /sdn and /nodes only.
        api.MapPut("/access/acl", async (HttpRequest request) => state.SetIdentityAcl(await FakePveApp.FormAsync(request)));
    }
}
