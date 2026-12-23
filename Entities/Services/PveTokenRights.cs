using Entities.Models;

namespace Entities.Services;

/// <summary>
///     "Check rights" of a PVE token: what the application can do with the effective privileges of the token, function
///     by function, and the paths where a deeper ACL replaces that of / (in Proxmox, the ACL closest to the path wins:
///     a role set on /nodes/pve-node-11 adds nothing, it replaces the role inherited from /). Read-only: nothing is written to Proxmox, the
///     fixes are commands to run in the shell of a node.
/// </summary>
public static class PveTokenRights
{
    /// <summary>Role name to replace when GET /access/acl does not say which one is set.</summary>
    public const string UnknownRole = "<rôle>";

    /// <summary>
    ///     Built-in Proxmox role (Administrator, NoAccess, PVE… family: reserved prefix): it cannot be modified, and widening it would give its
    ///     privileges to all who hold it. Never targeted by a fix command: the wilco role is created alongside.
    /// </summary>
    public static bool IsBuiltInRole(string role) =>
        role is "Administrator" or "NoAccess" || role.StartsWith("PVE", StringComparison.Ordinal);

    /// <summary>The token only holds built-in Proxmox roles on / (ACL read): the fix creates the wilco role.</summary>
    public static bool HoldsOnlyBuiltInRoles(IReadOnlyList<PveAclEntry>? acl, string tokenId) =>
        RootRolesOf(acl, tokenId).Count == 0 && AllRootRolesOf(acl, tokenId).Count > 0;

    /// <summary>A function, its family and its privileges, each on its path.</summary>
    public sealed record FunctionRule(TokenFunction Function, TokenRightFamily Family, IReadOnlyList<(string Privilege, TokenRightScope Scope)> Needs);

    /// <summary>The 21 functions checked, in screen order.</summary>
    public static readonly IReadOnlyList<FunctionRule> Catalog =
    [
        new(TokenFunction.VmInventory, TokenRightFamily.Read,
            [("VM.Audit", TokenRightScope.Vms), ("VM.GuestAgent.Audit", TokenRightScope.Vms), ("Pool.Audit", TokenRightScope.Root)]),
        new(TokenFunction.NodeStats, TokenRightFamily.Read, [("Sys.Audit", TokenRightScope.Nodes)]),
        new(TokenFunction.NodeLogs, TokenRightFamily.Read, [("Sys.Syslog", TokenRightScope.Nodes)]),
        new(TokenFunction.HealthCeph, TokenRightFamily.Read, [("Sys.Audit", TokenRightScope.Nodes)]),
        new(TokenFunction.Storages, TokenRightFamily.Read, [("Datastore.Audit", TokenRightScope.Storages)]),
        new(TokenFunction.TasksLogs, TokenRightFamily.Read, [("Sys.Audit", TokenRightScope.Nodes)]),
        new(TokenFunction.VmPower, TokenRightFamily.Vms, [("VM.PowerMgmt", TokenRightScope.Vms)]),
        new(TokenFunction.VmMigrate, TokenRightFamily.Vms, [("VM.Migrate", TokenRightScope.Vms)]),
        new(TokenFunction.VmSnapshots, TokenRightFamily.Vms, [("VM.Snapshot", TokenRightScope.Vms), ("VM.Snapshot.Rollback", TokenRightScope.Vms)]),
        new(TokenFunction.VmConsole, TokenRightFamily.Vms, [("VM.Console", TokenRightScope.Vms)]),
        new(TokenFunction.VmConfig, TokenRightFamily.Vms,
        [
            ("VM.Config.Disk", TokenRightScope.Vms), ("VM.Config.CDROM", TokenRightScope.Vms), ("VM.Config.HWType", TokenRightScope.Vms),
            ("VM.Config.Options", TokenRightScope.Vms), ("VM.Config.CPU", TokenRightScope.Vms), ("VM.Config.Memory", TokenRightScope.Vms),
            ("VM.Config.Network", TokenRightScope.Vms), ("VM.Config.Cloudinit", TokenRightScope.Vms)
        ]),
        new(TokenFunction.VmLifecycle, TokenRightFamily.Vms,
            [("VM.Allocate", TokenRightScope.Vms), ("VM.Clone", TokenRightScope.Vms), ("Datastore.AllocateSpace", TokenRightScope.Storages)]),
        new(TokenFunction.BackupRestore, TokenRightFamily.Backups, [("VM.Backup", TokenRightScope.Vms), ("Datastore.AllocateSpace", TokenRightScope.Storages)]),
        new(TokenFunction.NodeMaintenance, TokenRightFamily.Nodes,
            [("VM.Migrate", TokenRightScope.Vms), ("Sys.Audit", TokenRightScope.Nodes), ("Sys.Modify", TokenRightScope.Root)]),
        new(TokenFunction.NodeReboot, TokenRightFamily.Nodes, [("Sys.PowerMgmt", TokenRightScope.Nodes)]),
        new(TokenFunction.NodeUpdates, TokenRightFamily.Nodes, [("Sys.Modify", TokenRightScope.Nodes), ("Sys.Console", TokenRightScope.Nodes)]),
        new(TokenFunction.HaMaintenance, TokenRightFamily.Nodes, [("Sys.Audit", TokenRightScope.Root)]),
        new(TokenFunction.Ha, TokenRightFamily.Nodes, [("Sys.Audit", TokenRightScope.Root), ("Sys.Console", TokenRightScope.Root)]),
        new(TokenFunction.Sdn, TokenRightFamily.Network,
            [("SDN.Audit", TokenRightScope.Sdn), ("SDN.Allocate", TokenRightScope.Sdn), ("SDN.Use", TokenRightScope.Sdn)]),
        // PCI/USB mappings (Hardware, Datacenter > Mappings) and Proxmox notification targets: /mapping.
        new(TokenFunction.Mappings, TokenRightFamily.Nodes,
            [("Mapping.Audit", TokenRightScope.Mapping), (NodeDeviceRules.ModifyPrivilege, TokenRightScope.Mapping)]),
        // Move a VM from another datacenter (remote_migrate): the receiving token gets it on /.
        new(TokenFunction.Relocation, TokenRightFamily.Vms, [(RelocationRules.IncomingPrivilege, TokenRightScope.Root)])
    ];

    /// <summary>Privileges of the application role (<see cref="TokenCommands.PveRolePrivileges" />, single source).</summary>
    public static IReadOnlyList<string> RolePrivileges { get; } = TokenCommands.PveRolePrivileges.Split(',');

    /// <summary>What the API read: rights of the token, of its user (null: unreadable), ACL (null: unreadable), nodes, storages.</summary>
    /// <param name="TokenId">Token (utilisateur@realm!nom).</param>
    /// <param name="TokenPermissions">Path → effective privileges of the token (GET /access/permissions, completed path by path).</param>
    /// <param name="UserPermissions">Same rights for the token's user (GET /access/permissions?userid=…), null if unreadable.</param>
    /// <param name="Acl">Cluster ACL (GET /access/acl), null if unreadable.</param>
    /// <param name="Nodes">Cluster nodes.</param>
    /// <param name="Storages">Cluster storages.</param>
    public sealed record Input(
        string TokenId,
        IReadOnlyDictionary<string, IReadOnlySet<string>> TokenPermissions,
        IReadOnlyDictionary<string, IReadOnlySet<string>>? UserPermissions,
        IReadOnlyList<PveAclEntry>? Acl,
        IReadOnlyCollection<string> Nodes,
        IReadOnlyCollection<string> Storages)
    {
        /// <summary>Paths whose read timed out or failed: their rights are not stated ("Not checked").</summary>
        public IReadOnlySet<string> Unread { get; init; } = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>PVE major version (GET /version), null if unreadable. On PVE 8, VM.Monitor stands for VM.GuestAgent.Audit (PVE 9 privilege).</summary>
        public int? PveMajor { get; init; }
    }

    /// <summary>Major version from "8.4.1" or "9.0" (GET /version), null if unreadable.</summary>
    public static int? MajorOf(string? version) =>
        version is not null && int.TryParse(version.Split('.')[0], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var major) ? major : null;

    /// <summary>On PVE 8, VM.Monitor counts as VM.GuestAgent.Audit: the rights read are completed before the check, without false alert.</summary>
    private static Input Adapt(Input input)
    {
        if (input.PveMajor != 8)
            return input;
        IReadOnlySet<string> Map(IReadOnlySet<string> set) =>
            set.Contains(TokenCommands.Pve8GuestAgentPrivilege) ? new HashSet<string>(set, StringComparer.Ordinal) { TokenCommands.Pve9GuestAgentPrivilege } : set;
        return input with
        {
            TokenPermissions = input.TokenPermissions.ToDictionary(e => e.Key, e => Map(e.Value), StringComparer.Ordinal),
            UserPermissions = input.UserPermissions?.ToDictionary(e => e.Key, e => Map(e.Value), StringComparer.Ordinal)
        };
    }

    /// <summary>Roots of the ACL paths read one by one in addition to the base paths.</summary>
    private static readonly string[] _AclRoots = ["vms", "sdn", "mapping", "nodes", "storage", "pool"];

    /// <summary>
    ///     Paths to read, one call each: /, /vms, /sdn, /mapping, each node and storage, then the deeper paths where an ACL exists (VM,
    ///     SDN zone, pool), up to <paramref name="maxExtra" />. A path without an ACL inherits from its parent, it does not need to be read.
    /// </summary>
    public static IReadOnlyList<string> ReadPlan(IEnumerable<string> nodes, IEnumerable<string> storages, IEnumerable<string>? aclPaths, int maxExtra)
    {
        string[] basics = ["/", "/vms", "/sdn", NodeDeviceRules.MappingPath, .. nodes.Select(n => "/nodes/" + n), .. storages.Select(s => "/storage/" + s)];
        var extra = (aclPaths ?? []).Select(p => p.TrimEnd('/')).Where(p => p.Length > 1
                && _AclRoots.Contains(p.Split('/', StringSplitOptions.RemoveEmptyEntries)[0], StringComparer.Ordinal) && !basics.Contains(p, StringComparer.Ordinal))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Take(Math.Max(0, maxExtra));
        return [.. basics.Distinct(StringComparer.Ordinal), .. extra];
    }

    /// <summary>
    ///     The functions during the read: those whose paths are all read (or not planned, hence inherited) are evaluated, the others
    ///     stay "Pending".
    /// </summary>
    /// <param name="input">What has been read so far (<see cref="Input.TokenPermissions" />: the paths read; <see cref="Input.Unread" />: those
    /// timed out).</param>
    /// <param name="plan">All the paths that will be read (<see cref="ReadPlan" />).</param>
    public static IReadOnlyList<TokenFunctionCheckDto> Progress(Input input, IReadOnlyCollection<string> plan)
    {
        ArgumentNullException.ThrowIfNull(input);
        input = Adapt(input);
        var nodes = NodesOf(input);
        var settled = new HashSet<string>(input.TokenPermissions.Keys.Concat(input.Unread), StringComparer.Ordinal);
        return Catalog.Select(rule =>
            rule.Needs.SelectMany(n => PathsOf(n.Scope, input.TokenPermissions, nodes, input.Storages)).All(p => settled.Contains(p) || !plan.Contains(p))
                ? Check(rule, input.TokenPermissions, nodes, input.Storages, input.Unread)
                : new TokenFunctionCheckDto { Function = rule.Function, Family = rule.Family, State = TokenRightState.Pending }).ToList();
    }

    /// <summary>Global timeout of "Check rights": ten times the timeout of one read, beyond that the check stops.</summary>
    public static TimeSpan TotalTimeout(TimeSpan perRead) => perRead * 10;

    /// <summary>Margin left to the run to give its report after the global timeout, before the progress reading gives it in its place.</summary>
    public static readonly TimeSpan OverdueGrace = TimeSpan.FromSeconds(5);

    /// <summary>
    ///     A check launched at <paramref name="started" /> without a report after the global timeout plus <see cref="OverdueGrace" /> (run
    ///     blocked, read that never returns): it is closed automatically, never left "running" indefinitely.
    /// </summary>
    public static bool IsOverdue(DateTimeOffset started, DateTimeOffset now, TimeSpan perRead) => now - started > TotalTimeout(perRead) + OverdueGrace;

    /// <summary>
    ///     Report at the global timeout: the paths of the plan not yet read become "Not checked" like a timed out read, no function
    ///     stays waiting.
    /// </summary>
    public static PveTokenRightsDto TimedOut(Input input, IReadOnlyCollection<string> plan, DateTimeOffset checkedAt)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(plan);
        var unread = new HashSet<string>(input.Unread.Concat(plan.Where(p => !input.TokenPermissions.ContainsKey(p))), StringComparer.Ordinal);
        return Evaluate(input with { Unread = unread }, checkedAt);
    }

    /// <summary>Compares the rights read with the application functions, spots the masked paths and writes the commands.</summary>
    public static PveTokenRightsDto Evaluate(Input input, DateTimeOffset checkedAt)
    {
        ArgumentNullException.ThrowIfNull(input);
        var major = input.PveMajor;
        string privilegeOf(string p) => major == 8 && p == TokenCommands.Pve9GuestAgentPrivilege ? TokenCommands.Pve8GuestAgentPrivilege : p;
        input = Adapt(input);
        var token = input.TokenPermissions;
        var nodes = NodesOf(input);
        var functions = Catalog.Select(rule => Check(rule, token, nodes, input.Storages, input.Unread)).ToList();
        // Granted only if at least one read path remains; no path read: "Not checked", neither granted nor refused.
        var privileges = RolePrivileges.Select(p =>
        {
            var read = PathsOf(ScopeOf(p), token, nodes, input.Storages).Where(path => !input.Unread.Contains(path)).ToList();
            return new TokenPrivilegeDto { Privilege = privilegeOf(p), Granted = read.Count > 0 && read.All(path => At(token, path).Contains(p)), Unverified = read.Count == 0 };
        }).ToList();

        var user = TokenCommands.UserOf(input.TokenId);
        var aclKnown = input.Acl is { } acl && acl.Any(e => e.Path == "/" && Owns(e, input.TokenId, user));
        var separated = aclKnown
            ? input.Acl!.Any(e => e.Type == "token" && e.Ugid == input.TokenId)
            : input.UserPermissions is { } userMap && Differ(token, userMap, nodes, input.Storages);
        var roles = RootRolesOf(input.Acl, input.TokenId);

        var masked = Masked(token, nodes, input.Storages, input.Unread)
            .Select(m => m with { Commands = MaskCommands(m, input, user, aclKnown, separated) })
            .ToList();
        var rootMissing = RolePrivileges.Where(p => !At(token, "/").Contains(p)).ToList();
        var roleNames = roles.Count > 0 ? roles : [UnknownRole];
        // Built-in role alone (PVEAuditor of the "Read-only" token): never modified; the fix creates the wilco role and gives it.
        var add = rootMissing.Count == 0
            ? null
            : HoldsOnlyBuiltInRoles(input.Acl, input.TokenId) ? string.Join('\n', RoleCommands(input.TokenId, null, major))
            : string.Join('\n', roleNames.Select(r => $"pveum role modify {r} --append 1 --privs \"{string.Join(',', rootMissing).Replace(TokenCommands.Pve9GuestAgentPrivilege, privilegeOf(TokenCommands.Pve9GuestAgentPrivilege), StringComparison.Ordinal)}\""));
        var role = roles.Count > 0 ? roles[0] : null;

        return new PveTokenRightsDto
        {
            TokenId = input.TokenId, PermissionsRead = true, PrivilegesSeparated = separated, CheckedAt = checkedAt, Functions = functions,
            MaskedPaths = masked, Privileges = privileges, Role = role, AddPrivilegesCommand = add,
            CheckCommand = CheckCommand(input.TokenId, masked.Count > 0 ? masked[0].Path : "/"), RoleCommands = RoleCommands(input.TokenId, role, major)
        };
    }

    /// <summary>Check to run in the shell of a node: "pveum user token permissions u t --path … ".</summary>
    public static string CheckCommand(string tokenId, string path) =>
        $"pveum user token permissions {TokenCommands.Q(TokenCommands.UserOf(tokenId))} {TokenCommands.Q(TokenCommands.TokenNameOf(tokenId))} --path {path}";

    /// <summary>Full role on /: create (unknown role) or rewrite the role, give it to the user, then to the token.</summary>
    public static IReadOnlyList<string> RoleCommands(string tokenId, string? role, int? pveMajor = null)
    {
        // Identifier outside the safe format ("' ; $( )" permitted by validation): a comment alone, never a command to paste.
        if (!TokenCommands.IsSafeTokenId(tokenId))
            return [TokenCommands.Refused];
        var name = role ?? TokenCommands.PveRole;
        var privileges = TokenCommands.PveRolePrivilegesFor(pveMajor);
        return
        [
            role is null ? $"pveum role add {name} --privs \"{privileges}\"" : $"pveum role modify {name} --privs \"{privileges}\"",
            $"pveum acl modify / --users {TokenCommands.UserOf(tokenId)} --roles {name}",
            $"pveum acl modify / --tokens '{tokenId}' --roles {name}"
        ];
    }

    /// <summary>Path where each privilege is checked: VM.* on each VM, Datastore.* on each storage, SDN.* on /sdn, Sys.* on each node.</summary>
    public static TokenRightScope ScopeOf(string privilege) => privilege switch
    {
        _ when privilege.StartsWith("VM.", StringComparison.Ordinal) => TokenRightScope.Vms,
        _ when privilege.StartsWith("Datastore.", StringComparison.Ordinal) => TokenRightScope.Storages,
        _ when privilege.StartsWith("SDN.", StringComparison.Ordinal) => TokenRightScope.Sdn,
        _ when privilege.StartsWith("Mapping.", StringComparison.Ordinal) => TokenRightScope.Mapping,
        _ when privilege == RelocationRules.IncomingPrivilege => TokenRightScope.Root,
        _ when privilege.StartsWith("Sys.", StringComparison.Ordinal) => TokenRightScope.Nodes,
        _ => TokenRightScope.Root
    };

    /// <summary>Displayed path of a scope: /, /vms, /nodes, /storage, /sdn.</summary>
    public static string PathOf(TokenRightScope scope) => scope switch
    {
        TokenRightScope.Vms => "/vms",
        TokenRightScope.Nodes => "/nodes",
        TokenRightScope.Storages => "/storage",
        TokenRightScope.Sdn => "/sdn",
        TokenRightScope.Mapping => NodeDeviceRules.MappingPath,
        _ => "/"
    };

    /// <summary>
    ///     Privileges on a path: those read for this path, otherwise those of the closest parent path that was read (a path without an ACL
    ///     inherits), otherwise none.
    /// </summary>
    public static IReadOnlySet<string> At(IReadOnlyDictionary<string, IReadOnlySet<string>> map, string path)
    {
        for (var current = path; ; current = Parent(current))
        {
            if (map.TryGetValue(current, out var privileges))
                return privileges;
            if (current == "/")
                return _None;
        }
    }

    private static readonly IReadOnlySet<string> _None = new HashSet<string>(StringComparer.Ordinal);

    private static string Parent(string path)
    {
        var slash = path.TrimEnd('/').LastIndexOf('/');
        return slash <= 0 ? "/" : path[..slash];
    }

    private static List<string> NodesOf(Input input) =>
        input.Nodes.Concat(input.TokenPermissions.Keys.Where(k => k.StartsWith("/nodes/", StringComparison.Ordinal)).Select(k => k["/nodes/".Length..]))
            .Where(n => n.Length > 0 && !n.Contains('/', StringComparison.Ordinal)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

    /// <summary>Paths checked for a scope (at least one).</summary>
    private static List<string> PathsOf(TokenRightScope scope, IReadOnlyDictionary<string, IReadOnlySet<string>> map, IReadOnlyCollection<string> nodes,
        IReadOnlyCollection<string> storages)
    {
        List<string> Under(string root) =>
            [root, .. map.Keys.Where(k => k.StartsWith(root + "/", StringComparison.Ordinal)).Order(StringComparer.Ordinal)];

        return scope switch
        {
            TokenRightScope.Vms => Under("/vms"),
            TokenRightScope.Sdn => Under("/sdn"),
            TokenRightScope.Mapping => Under(NodeDeviceRules.MappingPath),
            TokenRightScope.Nodes => nodes.Count == 0 ? ["/nodes"] : [.. nodes.Select(n => "/nodes/" + n)],
            TokenRightScope.Storages => storages.Count == 0
                ? ["/storage"]
                : [.. storages.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(s => "/storage/" + s)],
            _ => ["/"]
        };
    }

    private static TokenFunctionCheckDto Check(FunctionRule rule, IReadOnlyDictionary<string, IReadOnlySet<string>> map, IReadOnlyCollection<string> nodes,
        IReadOnlyCollection<string> storages, IReadOnlySet<string> unread)
    {
        var unverified = false;
        var missing = new List<TokenMissingRightDto>();
        var anyComplete = false;
        foreach (var (privilege, scope) in rule.Needs)
        {
            var all = PathsOf(scope, map, nodes, storages);
            var paths = all.Where(p => !unread.Contains(p)).ToList();
            unverified |= paths.Count < all.Count;
            var lacking = paths.Where(p => !At(map, p).Contains(privilege)).ToList();
            if (lacking.Count == 0)
                continue;
            anyComplete |= lacking.Count == paths.Count;
            missing.Add(new TokenMissingRightDto { Privilege = privilege, Path = PathOf(scope), Where = lacking.Select(Leaf).ToList(), Of = paths.Count });
        }

        var state = missing.Count == 0 ? unverified ? TokenRightState.Unverified : TokenRightState.Granted : anyComplete ? TokenRightState.Missing : TokenRightState.Partial;
        return new TokenFunctionCheckDto { Function = rule.Function, Family = rule.Family, State = state, Missing = missing };
    }

    /// <summary>"/nodes/pve-node-11" → "pve-node-11"; "/vms" stays "/vms".</summary>
    private static string Leaf(string path)
    {
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 ? string.Join('/', parts[1..]) : path;
    }

    /// <summary>Prefix of the role privileges used under a path (Sys. under /nodes…); null: path outside this check.</summary>
    private static string? FamilyPrefix(string path) => path.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() switch
    {
        "nodes" => "Sys.",
        "vms" => "VM.",
        "storage" => "Datastore.",
        "sdn" => "SDN.",
        "pool" => "Pool.",
        _ => null
    };

    /// <summary>
    ///     Paths (read, or checked) that have lost privileges of / that are useful under them; a path that keeps exactly the rights of an
    ///     already masked parent is not repeated (the ACL is on the parent).
    /// </summary>
    private static List<MaskedPathDto> Masked(IReadOnlyDictionary<string, IReadOnlySet<string>> map, IReadOnlyCollection<string> nodes,
        IReadOnlyCollection<string> storages, IReadOnlySet<string> unread)
    {
        var root = At(map, "/");
        var candidates = map.Keys.Concat(nodes.Select(n => "/nodes/" + n)).Concat(storages.Select(s => "/storage/" + s))
            .Where(p => p != "/" && !unread.Contains(p)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        var masked = new List<MaskedPathDto>();
        foreach (var path in candidates)
        {
            if (FamilyPrefix(path) is not { } prefix)
                continue;
            var here = At(map, path);
            var lost = RolePrivileges.Where(p => p.StartsWith(prefix, StringComparison.Ordinal) && root.Contains(p) && !here.Contains(p)).ToList();
            if (lost.Count == 0 || masked.Any(m => path.StartsWith(m.Path + "/", StringComparison.Ordinal) && At(map, m.Path).SetEquals(here)))
                continue;
            masked.Add(new MaskedPathDto { Path = path, Remaining = here.Order(StringComparer.Ordinal).ToList(), Lost = lost });
        }

        return masked;
    }

    /// <summary>
    ///     "pveum acl delete" of a masked path: ACL read, those of the token and of the user on this path; otherwise, from the rights
    ///     of the user (also masked: ACL on the user; privilege-separated token that loses more: ACL on the token); nothing
    ///     readable: both, the role to be replaced.
    /// </summary>
    private static List<string> MaskCommands(MaskedPathDto masked, Input input, string user, bool aclKnown, bool separated)
    {
        if (!TokenCommands.IsSafeTokenId(input.TokenId))
            return [TokenCommands.Refused];
        var path = masked.Path;
        string Tokens(string roles) => $"pveum acl delete {path} --tokens '{input.TokenId}' --roles {roles}";
        string Users(string roles) => $"pveum acl delete {path} --users {user} --roles {roles}";

        if (aclKnown)
        {
            var here = input.Acl!.Where(e => e.Path == path).ToList();
            var lines = new List<string>();
            if (RolesOf(here, "token", input.TokenId) is { Length: > 0 } tokenRoles)
                lines.Add(Tokens(tokenRoles));
            if (RolesOf(here, "user", user) is { Length: > 0 } userRoles)
                lines.Add(Users(userRoles));
            if (lines.Count > 0)
                return lines;
        }

        if (input.UserPermissions is { } userMap)
        {
            var prefix = FamilyPrefix(path)!;
            var userRoot = At(userMap, "/");
            var userHere = At(userMap, path);
            var userLost = RolePrivileges.Where(p => p.StartsWith(prefix, StringComparison.Ordinal) && userRoot.Contains(p) && !userHere.Contains(p))
                .ToHashSet(StringComparer.Ordinal);
            var lines = new List<string>();
            if (separated && (userLost.Count == 0 || !masked.Lost.All(userLost.Contains)))
                lines.Add(Tokens(UnknownRole));
            if (userLost.Count > 0 || !separated)
                lines.Add(Users(UnknownRole));
            return lines;
        }

        return [Tokens(UnknownRole), Users(UnknownRole)];
    }

    private static string RolesOf(IEnumerable<PveAclEntry> entries, string type, string ugid) =>
        string.Join(',', entries.Where(e => e.Type == type && e.Ugid == ugid).Select(e => e.RoleId).Distinct(StringComparer.Ordinal));

    private static bool Owns(PveAclEntry entry, string tokenId, string user) =>
        (entry.Type == "token" && entry.Ugid == tokenId) || (entry.Type == "user" && entry.Ugid == user);

    /// <summary>
    ///     Roles of the token on / read in the ACL (those of the token first if it has its own privileges, then those of the user); empty if the ACL
    ///     is unreadable or names neither the token nor its user on / (never a guessed role: "Wilco-2" stays "Wilco-2").
    /// </summary>
    public static IReadOnlyList<string> RootRolesOf(IReadOnlyList<PveAclEntry>? acl, string tokenId) =>
        [.. AllRootRolesOf(acl, tokenId).Where(r => !IsBuiltInRole(r))];

    /// <summary>Roles of the token on /, built-in Proxmox roles included.</summary>
    private static IReadOnlyList<string> AllRootRolesOf(IReadOnlyList<PveAclEntry>? acl, string tokenId)
    {
        var user = TokenCommands.UserOf(tokenId);
        if (acl is null || !acl.Any(e => e.Path == "/" && Owns(e, tokenId, user)))
            return [];
        return RootRoles(acl, tokenId, user, acl.Any(e => e.Type == "token" && e.Ugid == tokenId));
    }

    /// <summary>Role targeted by a fix command: the first role of the token on /; "&lt;rôle&gt;" if the ACL is unreadable or silent (never another
    /// role).</summary>
    public static string CommandRole(IReadOnlyList<PveAclEntry>? acl, string tokenId) => RootRolesOf(acl, tokenId) is [var first, ..] ? first : UnknownRole;

    /// <summary>
    ///     Fix command for a refusal due to missing rights ("New VM"): the missing privileges added to the role of the token; a token that
    ///     only holds a built-in role (PVEAuditor…): the wilco role created and given, never a built-in role modified.
    /// </summary>
    public static string MissingRightsCommand(IReadOnlyList<PveAclEntry>? acl, string tokenId, string privileges) =>
        HoldsOnlyBuiltInRoles(acl, tokenId)
            ? string.Join(" && ", RoleCommands(tokenId, null))
            : $"pveum role modify {CommandRole(acl, tokenId)} --privs \"{privileges}\" --append 1";

    /// <summary>Roles set on /: those of the token first if it has its own privileges, then those of the user.</summary>
    private static List<string> RootRoles(IReadOnlyList<PveAclEntry> acl, string tokenId, string user, bool separated)
    {
        var root = acl.Where(e => e.Path == "/").ToList();
        var tokenRoles = root.Where(e => e.Type == "token" && e.Ugid == tokenId).Select(e => e.RoleId);
        var userRoles = root.Where(e => e.Type == "user" && e.Ugid == user).Select(e => e.RoleId);
        return (separated ? tokenRoles.Concat(userRoles) : userRoles.Concat(tokenRoles)).Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>The rights of the token differ from those of its user on a checked path (privilege-separated token).</summary>
    private static bool Differ(IReadOnlyDictionary<string, IReadOnlySet<string>> token, IReadOnlyDictionary<string, IReadOnlySet<string>> user,
        IReadOnlyCollection<string> nodes, IReadOnlyCollection<string> storages)
    {
        var paths = token.Keys.Concat(user.Keys).Concat(Enum.GetValues<TokenRightScope>().SelectMany(s => PathsOf(s, token, nodes, storages)))
            .Distinct(StringComparer.Ordinal);
        return paths.Any(p => !At(token, p).SetEquals(At(user, p)));
    }
}
