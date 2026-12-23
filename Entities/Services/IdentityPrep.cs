using System.Globalization;
using System.Text;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>A wilco role as the preparation reads it: identifier (gives the group <c>wilco-&lt;profil&gt;</c>), displayed name, ticked functions.</summary>
public sealed record IdentityPrepRole(string Id, string Name, IReadOnlyList<string> Functions);

/// <summary>
///     A <c>wilco-*</c> group to set up: its Proxmox privileges (empty: no ACL), the path of its ACL, and whether it is given on a fine
///     scope; <see cref="LaboPrivileges" />: those of its use of the Lab, set separately on the Lab pool only (role <c>&lt;groupe&gt;-labo</c>).
/// </summary>
/// <remarks>
///     <see cref="AclRole" /> and <see cref="LaboAclRole" />: roles that {app} gives to a person with a fine scope on their objects only
///     (pool, VM, storage, network, node), and on the Lab pool for a right on the Lab; null: none (the profile does not have these rights).
/// </remarks>
public sealed record IdentityPrepGroup(string Group, string Label, IReadOnlyList<string> Privileges, string Path, bool FineScope)
{
    public IReadOnlyList<string> LaboPrivileges { get; init; } = [];
    public string LaboPath { get; init; } = "";
    public string? AclRole { get; init; }
    public string? LaboAclRole { get; init; }
}

/// <summary>
///     "See the preparation" of Proxmox identities (pure core, tested): the complete list of root commands, filled in, each with its comment
///     line, then a check. Closed realm, group of the fine scopes, one <c>wilco-&lt;profil&gt;</c> group per profile that writes (and per
///     accepted account) with its role and ACL, roles and ACLs of the creation account. Never <c>Permissions.Modify</c> nor
///     <c>Sys.Modify</c> for a group; the creation account receives <c>Permissions.Modify</c> on <see cref="ScopePaths" /> only, never on
///     <c>/</c> ("Yes, bounded"): it sets there the <c>wilco-*</c> roles of the <c>@wilco</c> accounts, nothing else. The secret of the
///     creation token is never shown by wilco: Proxmox displays it once, it is pasted into wilco.
///     The constants here are the ones read by provisioning (<c>ProxmoxIdentityRules</c>): a single source.
/// </summary>
public static class IdentityPrep
{
    /// <summary>Realm of the wilco users.</summary>
    public const string Realm = "wilco";

    /// <summary>Prefix of the wilco groups, the only ones wilco can give to a person.</summary>
    public const string GroupPrefix = "wilco-";

    /// <summary>Group of the people with a fine scope (customer, pool, VM, Lab): it never receives an ACL.</summary>
    public const string FineScopeGroup = "wilco-portee";

    /// <summary>Prefix of the Proxmox account of a portal customer (<c>wilco-client-&lt;code&gt;@wilco</c>): member of no group.</summary>
    public const string ClientUserPrefix = "wilco-client-";

    /// <summary>Role of the customer accounts: only the privileges of the actions allowed on the portal, set on the customer's pool only.</summary>
    public const string PortalRole = "wilco-portail";

    /// <summary>
    ///     Reduced role of fine scopes on a storage or a network: use, not administer. Set instead of the profile role on
    ///     <c>/storage…</c> and <c>/sdn/…</c> only; never <c>Datastore.Allocate</c>, <c>SDN.Allocate</c>, <c>Sys.*</c> nor
    ///     <c>Permissions.Modify</c>. Privileges present on PVE 8 and 9.
    /// </summary>
    public const string ResourcesRole = "wilco-ressources";

    /// <summary>Privileges of <see cref="ResourcesRole" />: reserve space on a storage, plug a card into a network, read them.</summary>
    public static readonly IReadOnlyList<string> ResourcesPrivileges = ["Datastore.AllocateSpace", "Datastore.Audit", "SDN.Use", "SDN.Audit"];

    /// <summary>Account of the account creation token.</summary>
    public const string ProvisioningUser = "wilco-provision@pve";

    /// <summary>Name of the creation token.</summary>
    public const string ProvisioningTokenName = "provision";

    /// <summary>Full creation token (<c>wilco-provision@pve!provision</c>), the one wilco reads.</summary>
    public const string ProvisioningTokenId = ProvisioningUser + "!" + ProvisioningTokenName;

    /// <summary>
    ///     Closed OpenID realm (for trials): creating it does not contact the issuer, and nobody can sign in to the Proxmox interface with it
    ///     (a sign-in would bypass wilco's arming and veto). The <c>pve</c> type is refused for a new realm.
    /// </summary>
    public const string ClosedIssuer = "https://wilco-ferme.invalid";

    public const string ClosedClientId = "wilco-ferme";

    public const string RealmRole = "WilcoProvRealm";
    public const string GroupRole = "WilcoProvGroup";
    public const string ScopeRole = "WilcoProvScope";

    /// <summary>Privilege of the creation account on <c>/access/realm/wilco</c>: create the users of the realm.</summary>
    public const string RealmPrivilege = "Realm.AllocateUser";

    /// <summary>Privilege of the creation account on <c>/access/groups/wilco-*</c>: put a user in it.</summary>
    public const string GroupPrivilege = "User.Modify";

    /// <summary>
    ///     Privilege of the creation account on <see cref="ScopePaths" />: set and remove the ACLs of fine scopes and customers (bounded to
    ///     these paths). Proxmox then does not require holding the privileges of the role being set.
    /// </summary>
    public static readonly IReadOnlyList<string> ScopePrivileges = ["Permissions.Modify"];

    /// <summary>
    ///     Paths where the creation account sets the ACLs of fine scopes (propagated), never <c>/</c>; the provisioning guard only accepts an
    ///     ACL under these paths (<c>ProxmoxIdentityRules.IsPersonAclPath</c>).
    /// </summary>
    public static readonly IReadOnlyList<string> ScopePaths = ["/pool", "/vms", "/storage", "/sdn", "/nodes"];

    /// <summary>
    ///     Proxmox privileges of each portal action (name of the <c>securite.portail.gestes</c> setting), as tight as possible:
    ///     start and stop = <c>VM.PowerMgmt</c>; restarting a service = execution through the QEMU agent (<c>agent/exec</c>:
    ///     <c>VM.GuestAgent.Unrestricted</c> on PVE 9, <c>VM.Monitor</c> on PVE 8); restore = <c>VM.Backup</c> (in place), <c>VM.Allocate</c>
    ///     (copy in the customer's pool) and <c>VM.PowerMgmt</c> (stop before, start after). Never <c>Datastore.*</c>, <c>Sys.*</c>,
    ///     <c>SDN.*</c> nor <c>Permissions.Modify</c>. Reads stay with the read token: no <c>VM.Audit</c>.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string[]> PortalGesturePrivileges = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
    {
        ["demarrer"] = ["VM.PowerMgmt"],
        ["arreter"] = ["VM.PowerMgmt"],
        ["redemarrer"] = ["VM.PowerMgmt"],
        ["redemarrerservice"] = ["VM.GuestAgent.Unrestricted"],
        ["restaurer"] = ["VM.Backup", "VM.Allocate", "VM.PowerMgmt"]
    };

    /// <summary>Everything the <see cref="PortalRole" /> role can carry (all actions, and <c>VM.Monitor</c>, execution through the agent on PVE 8); beyond that, the pass is blocked.</summary>
    public static readonly IReadOnlyList<string> PortalPrivilegesMax =
        [.. PortalGesturePrivileges.Values.SelectMany(p => p).Append(TokenCommands.Pve8GuestAgentPrivilege).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    /// <summary>Privileges of the customer role for the allowed actions (<c>securite.portail.gestes</c> setting, comma-separated), sorted; empty: no action.</summary>
    public static IReadOnlyList<string> PortalPrivileges(string? gestures) =>
    [
        .. (gestures ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .SelectMany(g => PortalGesturePrivileges.GetValueOrDefault(g) ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
    ];

    /// <summary>Privileges and role that a wilco group must never carry: they would give control over the whole cluster.</summary>
    public static readonly IReadOnlyList<string> ForbiddenPrivileges = ["Permissions.Modify", "Sys.Modify", "Administrator"];

    /// <summary>Accepted accounts ("wilco-systeme", "wilco-labo", "wilco-modeles"): their profile gives the group of the same name.</summary>
    public static readonly IReadOnlyList<(string Login, string Profile)> AssumedAccounts =
        [("wilco-systeme", "Systeme"), ("wilco-labo", "Labo"), ("wilco-modeles", "Modeles")];

    /// <summary>
    ///     Privileges a group can carry: those of the application role (<see cref="TokenCommands.PveRolePrivileges" />, in this order), without
    ///     the forbidden ones, nor the QEMU agent privilege (its name changes between PVE 8 and 9; reads stay with the shared token).
    /// </summary>
    public static IReadOnlyList<string> Allowed { get; } =
        [.. TokenCommands.PveRolePrivileges.Split(',').Where(p => !ForbiddenPrivileges.Contains(p) && p != TokenCommands.Pve9GuestAgentPrivilege)];

    private static readonly string[] _Read = ["VM.Audit", "Datastore.Audit", "Pool.Audit", "Sys.Audit"];
    private static readonly string[] _Config = ["VM.Config.Disk", "VM.Config.CDROM", "VM.Config.HWType", "VM.Config.Options", "VM.Config.CPU", "VM.Config.Memory",
        "VM.Config.Network", "VM.Config.Cloudinit", "SDN.Use", "Datastore.AllocateSpace"];
    private static readonly string[] _Create = ["VM.Allocate", "VM.Clone", "Pool.Allocate", .. _Config];

    /// <summary>
    ///     Proxmox privileges of each wilco function that writes (as tight as possible; an absent function does not write to Proxmox with the
    ///     person's token).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string[]> CapabilityPrivileges = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        [Capabilities.Infrastructure] = _Read,
        [Capabilities.VmPower] = ["VM.PowerMgmt"],
        [Capabilities.VmConsole] = ["VM.Console"],
        [Capabilities.VmSnapshots] = ["VM.Snapshot", "VM.Snapshot.Rollback"],
        [Capabilities.VmSnapshotsDelete] = ["VM.Snapshot"],
        [Capabilities.VmBackups] = ["VM.Backup", "Datastore.AllocateSpace"],
        [Capabilities.VmMigrate] = ["VM.Migrate"],
        [Capabilities.VmHa] = ["Sys.Console"],
        [Capabilities.VmDisks] = ["VM.Config.Disk", "Datastore.AllocateSpace"],
        [Capabilities.VmConfig] = _Config,
        [Capabilities.VmCreate] = _Create,
        [Capabilities.Tools] = ["SDN.Audit", "SDN.Allocate", "SDN.Use", "Datastore.AllocateTemplate", "Datastore.Allocate"],
        [Capabilities.NodesUpdate] = ["Sys.Console", "Sys.Syslog"],
        [Capabilities.NodesMaintenance] = ["VM.Migrate", "Sys.PowerMgmt"],
        [Capabilities.LaboUse] = ["VM.Audit", "Pool.Audit", "VM.PowerMgmt", "VM.Console", "VM.Snapshot", "VM.Clone", "VM.Allocate", "VM.Config.Cloudinit", "Pool.Allocate"],
        [Capabilities.ClientsView] = _Read,
        [Capabilities.ClientsAccess] = ["VM.Console"],
        [Capabilities.ClientsOperate] = ["VM.PowerMgmt", "VM.Snapshot", "VM.Snapshot.Rollback", "VM.Backup", "Datastore.AllocateSpace"],
        [Capabilities.ClientsUpdate] = _Config,
        [Capabilities.ClientsDeploy] = _Create,
        [Capabilities.ClientsDestroy] = ["VM.Allocate"]
    };

    /// <summary>Functions of the accepted accounts: the system does everything the application does, the Lab its pool, the templates their VMs.</summary>
    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> _AssumedFunctions = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
    {
        ["Systeme"] = Capabilities.All,
        ["Labo"] = [Capabilities.LaboUse],
        ["Modeles"] = [Capabilities.Infrastructure, Capabilities.VmCreate, Capabilities.VmPower]
    };

    /// <summary>One more privilege of an accepted account: templates download their cloud image onto a storage.</summary>
    private static readonly IReadOnlyDictionary<string, string[]> _AssumedExtra = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["Modeles"] = [TokenCommands.IsoPrivilege]
    };

    private static readonly HashSet<string> _LaboFunctions = new(StringComparer.Ordinal) { Capabilities.LaboUse, Capabilities.LaboExtensions };

    /// <summary>
    ///     Group of the profile: <c>wilco-&lt;profil&gt;</c> in lowercase without accents, with a dash between words ("AdminInfra" gives
    ///     "wilco-admin-infra"). Null if the profile does not write (empty, Bloque) or has no usable character.
    /// </summary>
    public static string? GroupFor(string? profile, IReadOnlyDictionary<string, string>? names = null)
    {
        if (string.IsNullOrWhiteSpace(profile) || string.Equals(profile.Trim(), Profiles.Bloque, StringComparison.OrdinalIgnoreCase))
            return null;
        if (names?.GetValueOrDefault(profile.Trim()) is { } named && !IsReservedGroup(named))
            return named;
        var slug = Slug(profile);
        return slug.Length == 0 ? null : GroupPrefix + slug;
    }

    /// <summary>
    ///     Configured Proxmox groups (<see cref="Settings.ZoneSettings.IdentityRoleGroups" />): "Role: group", separated by ";" or line
    ///     breaks; only lowercase <c>wilco-*</c> groups (letters, digits, "-", "_", ".") are retained, the first one of a role wins. An absent
    ///     role keeps <c>wilco-&lt;rôle&gt;</c>.
    /// </summary>
    public static IReadOnlyDictionary<string, string> ParseRoleGroups(string? text)
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in (text ?? "").Split([';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var colon = entry.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0)
                continue;
            var (role, group) = (entry[..colon].Trim(), entry[(colon + 1)..].Trim());
            if (role.Length > 0 && IsGroupName(group) && !IsReservedGroup(group))
                names.TryAdd(role, group);
        }

        return names;
    }

    /// <summary>
    ///     Group that wilco keeps for itself (fine scopes, reduced resources role, portal role, accepted accounts): never the group of a role,
    ///     otherwise the preparation would give it one more role and ACL.
    /// </summary>
    public static bool IsReservedGroup(string group) =>
        group is FineScopeGroup or ResourcesRole or PortalRole || AssumedAccounts.Any(a => a.Login == group);

    /// <summary>First reserved group of the "Proxmox groups of the roles" setting (refused on save), null if there is none.</summary>
    public static string? ReservedRoleGroup(string? text) =>
        (text ?? "").Split([';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(e => e.IndexOf(':', StringComparison.Ordinal) is > 0 and var colon ? e[(colon + 1)..].Trim() : "")
        .FirstOrDefault(g => g.Length > 0 && IsReservedGroup(g));

    /// <summary>Privileges of a set of functions (implications included), in the order of the application role, without the forbidden ones.</summary>
    public static IReadOnlyList<string> PrivilegesOf(IEnumerable<string> functions, IEnumerable<string>? extra = null)
    {
        var all = FunctionCatalog.Expand(functions).ToHashSet(StringComparer.Ordinal);
        var wanted = Capabilities.All.All(all.Contains)
            ? Allowed.ToHashSet(StringComparer.Ordinal)
            : all.SelectMany(f => CapabilityPrivileges.GetValueOrDefault(f) ?? []).Concat(extra ?? []).ToHashSet(StringComparer.Ordinal);
        return [.. Allowed.Where(wanted.Contains)];
    }

    /// <summary>
    ///     Groups to set up, accepted accounts first, then one per wilco role that gives a group (Blocked gives none); a group name already
    ///     taken is only given once. Lab rights only go on the Lab pool; the others on / (Infra admin and the system: everything, on /).
    /// </summary>
    public static IReadOnlyList<IdentityPrepGroup> Groups(IEnumerable<IdentityPrepRole> roles, string laboPool = ClientRules.LaboPool,
        IReadOnlyDictionary<string, string>? names = null)
    {
        ArgumentNullException.ThrowIfNull(roles);
        var groups = new List<IdentityPrepGroup>();
        foreach (var (login, profile) in AssumedAccounts)
            groups.Add(new IdentityPrepGroup(login, login, PrivilegesOf(_AssumedFunctions[profile], _AssumedExtra.GetValueOrDefault(profile)),
                profile == "Labo" ? "/pool/" + laboPool : "/", false));
        foreach (var role in roles)
        {
            if (GroupFor(role.Id, names) is not { } group || group is ResourcesRole or FineScopeGroup or PortalRole || groups.Any(g => g.Group == group))
                continue;
            var functions = role.Id == Profiles.AdminInfra ? Capabilities.All : role.Functions;
            var fine = Profiles.LockedScopes(role.Id) is null;
            var labo = PrivilegesOf(functions.Where(_LaboFunctions.Contains));
            var main = PrivilegesOf(functions.Where(f => !_LaboFunctions.Contains(f)));
            var all = Capabilities.All.All(functions.Contains);
            if (main.Count == 0 || all)
                groups.Add(new IdentityPrepGroup(group, Clean(role.Name), main.Count == 0 ? labo : PrivilegesOf(functions), main.Count == 0 && labo.Count > 0 ? "/pool/" + laboPool : "/", fine)
                {
                    // Everything (Infra admin): its role applies everywhere; Lab only: its role only applies to the Lab pool.
                    AclRole = main.Count > 0 ? group : null, LaboAclRole = labo.Count > 0 ? group : null
                });
            else
                groups.Add(new IdentityPrepGroup(group, Clean(role.Name), main, "/", fine)
                {
                    LaboPrivileges = labo, LaboPath = labo.Count == 0 ? "" : "/pool/" + laboPool, AclRole = group, LaboAclRole = labo.Count == 0 ? null : group + "-labo"
                });
        }

        return groups;
    }

    /// <summary>The commands, in the order to paste them (as root on a cluster node): each with its comment line, the check at the end.</summary>
    /// <remarks>
    ///     <paramref name="portal" />: privileges of the role of the customer accounts (<see cref="PortalPrivileges" />); empty or null,
    ///     neither a role nor any additional right (no action allowed on the portal).
    /// </remarks>
    public static IReadOnlyList<IdentityPrepLine> Build(IReadOnlyList<IdentityPrepGroup> groups, IReadOnlyList<string>? portal = null)
    {
        ArgumentNullException.ThrowIfNull(groups);
        if ((portal ?? []).FirstOrDefault(p => !PortalPrivilegesMax.Contains(p, StringComparer.Ordinal)) is { } refused)
            throw new ArgumentException($"Privilège refusé pour {PortalRole} : {refused}", nameof(portal));
        foreach (var group in groups)
        {
            if (!IsGroupName(group.Group) || !IsSafePath(group.Path) || (group.LaboPrivileges.Count > 0 && !IsSafePath(group.LaboPath)))
                throw new ArgumentException($"Groupe ou chemin inutilisable : {group.Group} {group.Path}", nameof(groups));
            if (group.Privileges.Concat(group.LaboPrivileges).FirstOrDefault(p => ForbiddenPrivileges.Contains(p) || !Allowed.Contains(p)) is { } bad)
                throw new ArgumentException($"Privilège refusé pour {group.Group} : {bad}", nameof(groups));
        }

        var f = CultureInfo.CurrentCulture;
        var lines = new List<IdentityPrepLine>
        {
            new(string.Format(f, Messages.IdentityPrep_Realm, Realm),
                $"pvesh create /access/domains --realm {Realm} --type openid --issuer-url {ClosedIssuer} --client-id {ClosedClientId} --autocreate 0"),
            new(Messages.IdentityPrep_FineGroup, $"pvesh create /access/groups --groupid {FineScopeGroup} --comment \"Portées fines, sans ACL\"")
        };
        foreach (var group in groups)
        {
            lines.Add(new(string.Format(f, group.Privileges.Count == 0 ? Messages.IdentityPrep_GroupEmpty : Messages.IdentityPrep_Group, group.Label),
                $"pvesh create /access/groups --groupid {group.Group} --comment \"Groupe de profil\""));
            if (group.Privileges.Count == 0)
                continue;
            lines.Add(new(string.Format(f, Messages.IdentityPrep_GroupRole, group.Group),
                $"pvesh create /access/roles --roleid {group.Group} --privs {string.Join(',', group.Privileges)}"));
            lines.Add(new(string.Format(f, Messages.IdentityPrep_GroupAcl, group.Group, group.Path),
                $"pvesh set /access/acl --path {group.Path} --groups {group.Group} --roles {group.Group} --propagate 1"));
            if (group.LaboPrivileges.Count == 0)
                continue;
            var laboRole = group.Group + "-labo";
            lines.Add(new(string.Format(f, Messages.IdentityPrep_GroupLaboRole, laboRole),
                $"pvesh create /access/roles --roleid {laboRole} --privs {string.Join(',', group.LaboPrivileges)}"));
            lines.Add(new(string.Format(f, Messages.IdentityPrep_GroupAcl, laboRole, group.LaboPath),
                $"pvesh set /access/acl --path {group.LaboPath} --groups {group.Group} --roles {laboRole} --propagate 1"));
        }

        if (portal is { Count: > 0 })
            lines.Add(new(string.Format(f, Messages.IdentityPrep_PortalRole, PortalRole), PortalRoleCommand(portal)));
        lines.Add(new(string.Format(f, Messages.IdentityPrep_ResourcesRole, ResourcesRole),
            $"pvesh create /access/roles --roleid {ResourcesRole} --privs {string.Join(',', ResourcesPrivileges)}"));
        lines.Add(new(Messages.IdentityPrep_RealmRole, $"pvesh create /access/roles --roleid {RealmRole} --privs {RealmPrivilege}"));
        lines.Add(new(Messages.IdentityPrep_GroupModifyRole, $"pvesh create /access/roles --roleid {GroupRole} --privs {GroupPrivilege}"));
        lines.Add(new(Messages.IdentityPrep_ScopeRole, $"pvesh create /access/roles --roleid {ScopeRole} --privs {string.Join(',', ScopePrivileges)}"));
        lines.Add(new(Messages.IdentityPrep_User, $"pvesh create /access/users --userid {ProvisioningUser}"));
        lines.Add(new(string.Format(f, Messages.IdentityPrep_RealmAcl, Realm),
            $"pvesh set /access/acl --path /access/realm/{Realm} --users {ProvisioningUser} --roles {RealmRole} --propagate 0"));
        foreach (var group in (string[])[FineScopeGroup, .. groups.Select(g => g.Group)])
            lines.Add(new(string.Format(f, Messages.IdentityPrep_GroupModifyAcl, group),
                $"pvesh set /access/acl --path /access/groups/{group} --users {ProvisioningUser} --roles {GroupRole} --propagate 0"));
        foreach (var path in ScopePaths)
            lines.Add(new(string.Format(f, Messages.IdentityPrep_ScopeAcl, path),
                $"pvesh set /access/acl --path {path} --users {ProvisioningUser} --roles {ScopeRole} --propagate 1"));
        lines.Add(new(Messages.IdentityPrep_Token, $"pvesh create /access/users/{ProvisioningUser}/token/{ProvisioningTokenName} --privsep 0"));
        lines.Add(new(Messages.IdentityPrep_Check, "pveum acl list | grep wilco"));
        return lines;
    }

    /// <summary>
    ///     Portal role: execution through the QEMU agent carries <c>VM.GuestAgent.Unrestricted</c> on PVE 9 and <c>VM.Monitor</c> on PVE 8;
    ///     the command picks it according to <c>pveversion</c>, like those of the application token.
    /// </summary>
    private static string PortalRoleCommand(IReadOnlyList<string> portal)
    {
        const string agent = "VM.GuestAgent.Unrestricted";
        if (!portal.Contains(agent, StringComparer.Ordinal))
            return $"pvesh create /access/roles --roleid {PortalRole} --privs {string.Join(',', portal)}";
        var privileges = string.Join(',', portal.Select(p => p == agent ? "$GA" : p));
        return $"GA={agent}; pveversion | grep -q 'pve-manager/8' && GA={TokenCommands.Pve8GuestAgentPrivilege}; "
               + $"pvesh create /access/roles --roleid {PortalRole} --privs \"{privileges}\"";
    }

    /// <summary>The block to copy: each command preceded by its comment line.</summary>
    public static string Script(IEnumerable<IdentityPrepLine> lines) => string.Join('\n', lines.Select(l => l.Comment + "\n" + l.Command));

    /// <summary>wilco group name: "wilco-*" in lowercase, letters, digits, "-", "_" and "." (like Proxmox), a single rule for input and preparation.</summary>
    private static bool IsGroupName(string group) =>
        group.Length > GroupPrefix.Length && group.StartsWith(GroupPrefix, StringComparison.Ordinal)
        && group.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_' or '.');

    private static bool IsSafePath(string path) =>
        path == "/" || (path.StartsWith("/pool/", StringComparison.Ordinal) && path.Length > 6 && path[6..].All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'));

    /// <summary>Name displayed in a comment: on one line, without control characters (a role name never breaks the block).</summary>
    private static string Clean(string name) => new([.. name.Where(c => !char.IsControl(c))]);

    private static string Slug(string value)
    {
        var builder = new StringBuilder();
        var previousLower = false;
        foreach (var c in value.Trim().Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                continue;
            if (c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                if (char.IsUpper(c) && previousLower)
                    builder.Append('-');
                builder.Append(char.ToLowerInvariant(c));
                previousLower = char.IsLower(c) || char.IsDigit(c);
            }
            else
            {
                if (builder.Length > 0 && builder[^1] != '-')
                    builder.Append('-');
                previousLower = false;
            }
        }

        return builder.ToString().Trim('-');
    }
}
