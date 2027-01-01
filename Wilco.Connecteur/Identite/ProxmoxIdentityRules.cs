using System.Globalization;

namespace Wilco.Connecteur.Identite;

/// <summary>Where the person comes from: Entra ID (UPN), wilco local account, or LDAP directory.</summary>
public enum ProxmoxPersonKind
{
    Entra,
    Local,
    Directory,

    /// <summary>Assumed account of a processing with no person behind it (<c>wilco-systeme</c>, <c>wilco-labo</c>, <c>wilco-modeles</c>): a single
    /// token, its group of the same name.</summary>
    Assumed,

    /// <summary>
    ///     Account of a portal client: <c>wilco-client-&lt;code&gt;@wilco</c>, member of no group, a single token, the role
    ///     <c>wilco-portail</c> on the client's pool only (<see cref="ProxmoxIdentityWish.Pool" />).
    /// </summary>
    Client
}

/// <summary>
///     What wilco wants for a person: a single line per person (<see cref="ExternalId" /> = Entra oid, or key of the person
///     for a local or LDAP account). <see cref="Profile" /> empty or "Bloque": no write identity.
/// </summary>
/// <remarks><see cref="Principal" />: identifier of the person in wilco (that of the orders they sign), linked to their Proxmox user.</remarks>
/// <remarks><see cref="Pool" />: Proxmox pool of a client account (<see cref="ProxmoxPersonKind.Client" />), null for a person.</remarks>
/// <remarks>
///     <see cref="Acls" />: person with a fine-grained scope (no right on this whole datacenter, <see cref="Profile" /> empty): the roles to set
///     on their own objects only; their account goes into <c>wilco-portee</c>, without group ACL.
/// </remarks>
internal sealed record ProxmoxIdentityWish(ProxmoxPersonKind Kind, string ExternalId, string Login, string? Profile, bool Active, string? Principal = null,
    string? Pool = null, IReadOnlyList<ProxmoxAclWish>? Acls = null, string? Group = null);

/// <summary>An ACL wanted for a person with a fine-grained scope: Proxmox path (<c>/pool/web</c>, <c>/vms/104</c>…) and <c>wilco-*</c> role of
/// their profile.</summary>
internal sealed record ProxmoxAclWish(string Path, string Role);

/// <summary>A line of <c>GET /access/acl</c>: path, type (<c>user</c>, <c>group</c>, <c>token</c>), user or group, role.</summary>
internal sealed record ProxmoxAclEntry(string Path, string Type, string UgId, string RoleId);

/// <summary>The cluster ACLs and the privileges of each role, read with the provisioning token.</summary>
internal sealed record ProxmoxAclSnapshot(IReadOnlyList<ProxmoxAclEntry> Entries, IReadOnlyDictionary<string, IReadOnlyCollection<string>> Roles);

/// <summary>A token read on Proxmox (short name, without the user); <see cref="Expire" /> in Unix seconds, 0 = no end.</summary>
internal sealed record ProxmoxActualToken(string Name, long Expire);

/// <summary>A user of the "wilco" realm read on Proxmox (or of another realm, ignored by the plan).</summary>
internal sealed record ProxmoxActualUser(string UserId, string? Comment, bool Enabled, IReadOnlyList<string> Groups, IReadOnlyList<ProxmoxActualToken> Tokens);

/// <summary>A group read on Proxmox: members, and privileges or roles its ACL gives it (the reader expands them).</summary>
internal sealed record ProxmoxActualGroup(string Name, IReadOnlyList<string> Members, IReadOnlyCollection<string> GrantedPrivileges);

internal enum ProxmoxIdentityActionKind
{
    /// <summary>Creates the user (wilco realm, a single group, comment = original identifier); its tokens follow.</summary>
    CreateUser,

    /// <summary>Creates a token with <c>privsep=0</c> and an end (<see cref="ProxmoxIdentityAction.TokenExpire" />); the secret is only seen
    /// once.</summary>
    CreateToken,

    /// <summary>Replaces the user's groups with the single wanted group; no new secret.</summary>
    UpdateGroup,

    EnableUser,

    /// <summary>Deletes the user (after its tokens): <c>enable=0</c> is refused to the creation token, so a departure deletes it.</summary>
    DeleteUser,
    DeleteToken,

    /// <summary>Nothing is written: to report (<see cref="ProxmoxIdentityAction.Reason" />).</summary>
    Refuse,

    /// <summary>
    ///     Sets a role (<see cref="ProxmoxIdentityAction.Role" />) for an account on a path (<see cref="ProxmoxIdentityAction.Path" />):
    ///     <c>wilco-portail</c> for a client's account on its pool, or the profile role of a person with a fine-grained scope on one of their objects.
    /// </summary>
    GrantAcl,

    /// <summary>Removes this role from this path: pool that is no longer the client's, object that left the person's scope.</summary>
    RevokeAcl
}

internal enum ProxmoxIdentityRefusal
{
    None,

    /// <summary>Empty login or with a character that Proxmox refuses in an identifier (space, ":", "/", "!").</summary>
    UnusableLogin,

    /// <summary>Profile without a usable group name.</summary>
    UnusableProfile,

    /// <summary>Wanted group outside "wilco-*" or that would carry an administration right.</summary>
    GroupNotAllowed,

    /// <summary>Two lines for the same person, or two people for the same Proxmox identifier.</summary>
    Duplicate,

    /// <summary>The Proxmox identifier already exists for another person (different comment).</summary>
    OwnedByAnotherPerson,

    /// <summary>User of the wilco realm without original identifier: not created by wilco, not touched.</summary>
    UnknownUser
}

/// <summary>A step of the plan. The fields useless for a kind of step stay empty.</summary>
internal sealed record ProxmoxIdentityAction(
    ProxmoxIdentityActionKind Kind,
    string UserId,
    string? Group = null,
    string? Comment = null,
    string? TokenName = null,
    long? TokenExpire = null,
    ProxmoxIdentityRefusal Reason = ProxmoxIdentityRefusal.None,
    string? Path = null,
    string? Role = null)
{
    /// <summary>wilco tokens are always without privilege separation: they have exactly the rights of the group.</summary>
    public int Privsep { get; } = ProxmoxIdentityRules.NoPrivsep;

    /// <summary>Realm of the user (always "wilco").</summary>
    public string Realm { get; } = ProxmoxIdentityRules.Realm;

    public override string ToString() => $"{Kind} {UserId}{(TokenName is null ? "" : "!" + TokenName)}{(Group is null ? "" : " [" + Group + "]")}{(Path is null ? "" : " " + Role + " " + Path)}{(Reason == ProxmoxIdentityRefusal.None ? "" : " (" + Reason + ")")}";
}

internal enum ProxmoxGroupIssueKind
{
    /// <summary>A member of a wilco-* group is not of the wilco realm.</summary>
    ForeignMember,

    /// <summary>The group's ACL contains Permissions.Modify, Sys.Modify or Administrator.</summary>
    ForbiddenPrivilege,

    /// <summary>A client's account carries a role other than <c>wilco-portail</c>, or elsewhere than on a pool; or this role carries one privilege
    /// too many.</summary>
    ClientRightNotAllowed,

    /// <summary>
    ///     A person's account (wilco realm) carries an ACL that wilco does not set: role outside <c>wilco-*</c>, path outside the fine-grained scopes
    ///     (<c>/</c> included), or role carrying Permissions.Modify, Sys.Modify or Administrator.
    /// </summary>
    PersonRightNotAllowed
}

internal sealed record ProxmoxGroupIssue(string Group, ProxmoxGroupIssueKind Kind, string Detail);

/// <summary>
///     Per-person Proxmox identities ("Proxmox knows who does what", pure core, tested): Proxmox name of a person,
///     group of their profile, token names, action plan between what wilco wants and what Proxmox contains, group checks
///     (7, 8, 9 and 14). No Proxmox call: provisioning runs the plan.
/// </summary>
internal static class ProxmoxIdentityRules
{
    /// <summary>Value of <c>privsep</c> of the wilco tokens: 0, the token's rights are exactly those of the person's group.</summary>
    public const int NoPrivsep = 0;

    /// <summary>Realm of the wilco users.</summary>
    public const string Realm = Entities.Services.IdentityPrep.Realm;

    /// <summary>Prefix of the wilco groups, the only ones wilco can give to a person.</summary>
    public const string GroupPrefix = Entities.Services.IdentityPrep.GroupPrefix;

    /// <summary>Token of the person for the actions they do by hand.</summary>
    public const string PersonalToken = "wilco";

    /// <summary>Second token of the same person for their scheduled or automatic actions (<c>&lt;upn&gt;@wilco!auto</c>).</summary>
    public const string AutoToken = "auto";

    /// <summary>Provisioning token (account <c>wilco-provision@pve</c>, token <c>provision</c>): the only one to create the accounts of this
    /// realm.</summary>
    public const string ProvisioningTokenId = Entities.Services.IdentityPrep.ProvisioningTokenId;

    /// <summary>Profile that does not write: no Proxmox identity.</summary>
    public const string BlockedProfile = "Bloque";

    /// <summary>Privileges and role that a wilco group must never carry: they would give control over the whole cluster.</summary>
    public static readonly IReadOnlyList<string> ForbiddenPrivileges = Entities.Services.IdentityPrep.ForbiddenPrivileges;

    /// <summary>Tokens of a person, in creation order.</summary>
    public static readonly IReadOnlyList<string> TokenNames = [PersonalToken, AutoToken];

    /// <summary>Assumed accounts ("wilco-systeme", "wilco-labo", "wilco-modeles"): their profile gives the group of the same name, set with its ACL
    /// by the connection script.</summary>
    public static readonly IReadOnlyList<(string Login, string Profile)> AssumedAccounts = Entities.Services.IdentityPrep.AssumedAccounts;

    /// <summary>What wilco wants for its assumed accounts: always present, active, on each provisioned datacenter.</summary>
    internal static IReadOnlyList<ProxmoxIdentityWish> AssumedWishes() =>
        [.. AssumedAccounts.Select(a => new ProxmoxIdentityWish(ProxmoxPersonKind.Assumed, AssumedExternalId(a.Login), a.Login, a.Profile, true))];

    /// <summary>Original identifier (Proxmox comment) of an assumed account.</summary>
    public static string AssumedExternalId(string login) => "assume:" + login;

    /// <summary>Is the group that of an assumed account? (It is then missing because the connection script has not been replayed yet: nothing to
    /// report at each pass.)</summary>
    public static bool IsAssumedGroup(string? group) => AssumedAccounts.Any(a => GroupFor(a.Profile) == group);

    /// <summary>Tokens of a source: a person has two, an assumed account only one.</summary>
    public static IReadOnlyList<string> TokensFor(ProxmoxPersonKind kind) => kind is ProxmoxPersonKind.Assumed or ProxmoxPersonKind.Client ? [PersonalToken] : TokenNames;

    /// <summary>Original identifier (Proxmox comment) of a client's account.</summary>
    public static string ClientExternalId(string code) => "client:" + code;

    /// <summary>
    ///     Proxmox account of a portal client: <c>wilco-client-&lt;code&gt;@wilco</c>, from its code (never its displayed name). Null if the
    ///     code is empty or carries a character outside <c>a-z 0-9 . _ -</c> (refusal).
    /// </summary>
    public static string? ClientUserId(string? code) =>
        code is { Length: > 0 and <= 40 } && code[0] is >= 'a' and <= 'z' or >= '0' and <= '9'
                                            && code.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '_' or '-')
            ? $"{Entities.Services.IdentityPrep.ClientUserPrefix}{code}@{Realm}"
            : null;

    /// <summary>True if the user is a client's account (<see cref="ClientUserId" />).</summary>
    public static bool IsClientUser(string? userId) =>
        userId is not null && userId.StartsWith(Entities.Services.IdentityPrep.ClientUserPrefix, StringComparison.Ordinal) && InRealm(userId)
        && ClientUserId(userId[Entities.Services.IdentityPrep.ClientUserPrefix.Length..^(Realm.Length + 1)]) == userId;

    /// <summary>ACL path of a client's account: <c>/pool/&lt;pool&gt;</c>, null if the pool is empty, the lab one, or carries a doubtful
    /// character.</summary>
    public static string? ClientPoolPath(string? pool) =>
        pool is { Length: > 0 and <= 64 } && char.IsAsciiLetterOrDigit(pool[0]) && pool.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')
        && !string.Equals(pool, Entities.Services.ClientRules.LaboPool, StringComparison.OrdinalIgnoreCase)
            ? "/pool/" + pool
            : null;

    /// <summary>Group of the people with a fine-grained scope: no group ACL, their rights are set object by object.</summary>
    public const string FineScopeGroup = Entities.Services.IdentityPrep.FineScopeGroup;

    /// <summary>
    ///     Wanted group for a wish: the profile group, <see cref="FineScopeGroup" /> for an active person with a fine-grained scope (at least one
    ///     usable ACL), empty string for the account of an active client (no group), null otherwise (no identity). Blocked: null.
    /// </summary>
    public static string? WantedGroup(ProxmoxIdentityWish wish)
    {
        ArgumentNullException.ThrowIfNull(wish);
        if (wish.Kind == ProxmoxPersonKind.Client)
            return wish.Active && ClientPoolPath(wish.Pool) is not null ? "" : null;
        if (!wish.Active)
            return null;
        if ((wish.Group ?? GroupFor(wish.Profile)) is { } group)
            return group;
        return wish.Kind != ProxmoxPersonKind.Assumed && string.IsNullOrWhiteSpace(wish.Profile)
                                                       && wish.Acls is not null && wish.Acls.Any(a => IsPersonAcl(a.Path, a.Role))
            ? FineScopeGroup
            : null;
    }

    /// <summary>
    ///     Path a person ACL can target (guard of the provisioning token): under <c>/pool</c>, <c>/vms</c>,
    ///     <c>/storage</c>, <c>/sdn/zones</c> or <c>/nodes</c>, in the forms Proxmox accepts: <c>/pool/&lt;pool&gt;[/&lt;sous-pool&gt;…]</c>,
    ///     <c>/vms/&lt;n°&gt;</c>, <c>/storage</c> (all, takeover) or <c>/storage/&lt;id&gt;</c>, <c>/sdn/zones</c> (all, takeover) or
    ///     <c>/sdn/zones/&lt;zone&gt;[/&lt;vnet&gt;[/&lt;vlan&gt;]]</c>, <c>/nodes/&lt;nœud&gt;</c>. Never <c>/</c>, <c>/access</c>, <c>/pool</c>,
    ///     <c>/vms</c>, <c>/nodes</c> or <c>/sdn</c> as a whole.
    /// </summary>
    public static bool IsPersonAclPath(string? path)
    {
        if (path is null || path.Length > 200 || !path.StartsWith('/'))
            return false;
        var parts = path[1..].Split('/');
        if (parts.Any(p => p.Length == 0))
            return false;
        return parts[0] switch
        {
            "pool" => parts.Length is >= 2 and <= 4 && parts.Skip(1).All(p => Segment(p, true)),
            "vms" => parts.Length == 2 && parts[1].Length is >= 3 and <= 9 && parts[1][0] != '0' && parts[1].All(char.IsAsciiDigit),
            "storage" => parts.Length == 1 || (parts.Length == 2 && Segment(parts[1], true)),
            "nodes" => parts.Length == 2 && Segment(parts[1], true),
            "sdn" => parts.Length >= 2 && parts[1] == "zones" && parts.Length <= 5 && parts.Skip(2).Take(2).All(p => Segment(p, false))
                     && (parts.Length < 5 || (parts[4].Length is >= 1 and <= 4 && parts[4][0] != '0' && parts[4].All(char.IsAsciiDigit))),
            _ => false
        };
    }

    /// <summary>
    ///     Propagation of an ACL set by wilco: to the members of a pool, the VNets of a zone (and the VLANs of a VNet), or all the storages
    ///     of a takeover: yes; a VM, a storage, a node: no (nothing below).
    /// </summary>
    public static string AclPropagate(string path) =>
        path.StartsWith("/pool/", StringComparison.Ordinal) || path.StartsWith("/sdn/", StringComparison.Ordinal) || path == "/storage" ? "1" : "0";

    /// <summary>
    ///     Role a person ACL can carry: a <c>wilco-*</c> profile role, or the reduced role <see cref="ResourcesRole" />; never that
    ///     of the clients, of the fine-grained scopes or of an assumed account.
    /// </summary>
    public static bool IsPersonAclRole(string? role) =>
        role == ResourcesRole || (IsGroupAllowed(role) && role != PortalRole && role != FineScopeGroup && !IsAssumedGroup(role));

    /// <summary>Reduced role of storages and networks: use, not administer.</summary>
    public const string ResourcesRole = Entities.Services.IdentityPrep.ResourcesRole;

    /// <summary>Path of a storage or network (<c>/storage</c>, <c>/storage/&lt;id&gt;</c>, <c>/sdn/zones…</c>): the only place where
    /// <see cref="ResourcesRole" /> is set.</summary>
    public static bool IsResourcePath(string? path) =>
        path is not null && (path == "/storage" || path.StartsWith("/storage/", StringComparison.Ordinal) || path.StartsWith("/sdn/", StringComparison.Ordinal));

    /// <summary>
    ///     Allowed person ACL (provisioning guard, wish, check): fine-grained scope path, allowed role, and the reduced role
    ///     <see cref="ResourcesRole" /> only on a storage or network.
    /// </summary>
    public static bool IsPersonAcl(string? path, string? role) =>
        IsPersonAclPath(path) && IsPersonAclRole(role) && (role != ResourcesRole || IsResourcePath(path));

    /// <summary>Account of a person that wilco manages (wilco realm, neither client nor assumed account), a single identifier (without comma or
    /// space).</summary>
    public static bool IsPersonAclUser(string? userId) =>
        userId is { Length: > 7 and <= 200 } && InRealm(userId) && !IsClientUser(userId) && !userId.StartsWith(Entities.Services.IdentityPrep.ClientUserPrefix, StringComparison.Ordinal)
        && AssumedAccounts.All(a => userId != $"{a.Login}@{Realm}")
        && !userId.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is ',' or ';' or ':' or '/' or '!' or '=');

    // Segment of a Proxmox path: letters and digits, plus ". - _" for a pool, a storage, a node; zones and VNets: letters and digits only.
    private static bool Segment(string part, bool punctuation) =>
        part.Length is >= 1 and <= 64 && char.IsAsciiLetterOrDigit(part[0])
                                       && part.All(c => char.IsAsciiLetterOrDigit(c) || (punctuation && c is '-' or '_' or '.'));

    /// <summary>A token is renewed when it ends within the last sixth of its lifetime (15 days for 90) or has no end (never "without end").</summary>
    public static bool NeedsRotation(ProxmoxActualToken token, DateTimeOffset now, int rotationDays) =>
        token.Expire == 0 || token.Expire <= now.AddDays(Math.Max(1, rotationDays / 6)).ToUnixTimeSeconds();

    /// <summary>
    ///     True if the vault holds the valid secret of a token: secret present, and end noted at its creation equal to the one Proxmox
    ///     gives (a different end: token redone by another connector, this secret is no longer valid). Without a noted end (old vault):
    ///     kept, so as not to redo all tokens on update.
    /// </summary>
    public static bool SecretHeld(string? secret, string? recordedExpire, long actualExpire) =>
        !string.IsNullOrEmpty(secret)
        && (recordedExpire is null || string.Equals(recordedExpire, actualExpire.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal));

    /// <summary>
    ///     Proxmox identifier of the person. Entra: <c>&lt;upn&gt;@wilco</c> (lowercase). Local or LDAP account: <c>local~login@wilco</c> /
    ///     <c>ldap~login@wilco</c>, so that a login is never confused with a UPN or with that of the other source. Null if unusable.
    /// </summary>
    public static string? UserId(ProxmoxPersonKind kind, string? login)
    {
        var name = login?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(name) || name.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is ':' or '/' or '!'))
            return null;
        if (kind == ProxmoxPersonKind.Assumed)
            return AssumedAccounts.Any(a => a.Login == name) ? $"{name}@{Realm}" : null;
        if (kind == ProxmoxPersonKind.Client)
            return ClientUserId(login);
        if (kind == ProxmoxPersonKind.Entra && !name.Contains('@', StringComparison.Ordinal))
            return null;
        var prefix = kind switch { ProxmoxPersonKind.Local => "local~", ProxmoxPersonKind.Directory => "ldap~", _ => "" };
        return $"{prefix}{name}@{Realm}";
    }

    /// <summary>
    ///     wilco principal of a local account whose Proxmox user (<c>local~login@wilco</c>, comment = account identifier) is
    ///     deleted because the account no longer exists: <c>user:&lt;id&gt;</c>; null for any other source.
    /// </summary>
    public static string? DeletedLocalPrincipal(string userId, string? comment) =>
        userId.StartsWith("local~", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(comment) ? Entities.Services.AccountRules.LocalPrefix + comment : null;

    /// <summary>Full identifier of a token: <c>&lt;utilisateur&gt;!&lt;nom&gt;</c>.</summary>
    public static string TokenId(string userId, string tokenName) => $"{userId}!{tokenName}";

    /// <summary>
    ///     Group of the profile: <c>wilco-&lt;profil&gt;</c> in lowercase without accents, with a dash between words ("AdminInfra" gives
    ///     "wilco-admin-infra"). Null if the profile does not write (empty, Bloque) or has no usable character.
    /// </summary>
    public static string? GroupFor(string? profile)
        => Entities.Services.IdentityPrep.GroupFor(profile);

    /// <summary>Is the group one of those wilco can give: "wilco-*" in lowercase, safe characters? Its rights are checked on the ACL
    /// (<see cref="AuditGroups" />).</summary>
    public static bool IsGroupAllowed(string? group) =>
        group is { Length: > 6 } && group.StartsWith(GroupPrefix, StringComparison.Ordinal) && group != ResourcesRole
        && group.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_' or '.');

    /// <summary>End of a token, in Unix seconds: now plus the rotation (never "without end").</summary>
    public static long TokenExpire(DateTimeOffset now, int rotationDays)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(rotationDays, 1);
        return now.AddDays(rotationDays).ToUnixTimeSeconds();
    }

    /// <summary>
    ///     Steps for Proxmox to reflect what wilco wants. Only looks at the wilco realm. A wanted, active person with a group
    ///     gets their user, their single group and their two tokens; a person who left, is disabled, blocked or whose UPN changed has
    ///     their tokens then their user deleted (the creation token cannot disable; the task history keeps the name). A doubtful case gives a
    ///     <c>Refuse</c> and nothing else.
    ///     <paramref name="held" /> (user, token): false if THIS connector's vault does not have the valid secret of the token (datacenter
    ///     moved from one connector to another, or back): the token is then redone, like a renewal. Null: all kept.
    /// </summary>
    public static IReadOnlyList<ProxmoxIdentityAction> Plan(IEnumerable<ProxmoxIdentityWish> wishes, IEnumerable<ProxmoxActualUser> actual, DateTimeOffset now, int rotationDays,
        Func<string, ProxmoxActualToken, bool>? held = null)
    {
        ArgumentNullException.ThrowIfNull(wishes);
        ArgumentNullException.ThrowIfNull(actual);
        var expire = TokenExpire(now, rotationDays);
        var users = actual.Where(u => InRealm(u.UserId)).ToList();
        var actions = new List<ProxmoxIdentityAction>();

        var byKey = wishes.GroupBy(w => w.ExternalId, StringComparer.Ordinal).ToList();
        var kept = new HashSet<string>(StringComparer.Ordinal); // Proxmox identifiers that stay active
        var claimed = new HashSet<string>(StringComparer.Ordinal); // identifiers already assigned to a person in this plan
        var departed = new HashSet<string>(StringComparer.Ordinal); // identifiers of users to remove, already seen

        foreach (var perKey in byKey)
        {
            var wish = perKey.First();
            if (perKey.Count() > 1)
            {
                actions.Add(Refuse(UserId(wish.Kind, wish.Login) ?? wish.ExternalId, ProxmoxIdentityRefusal.Duplicate));
                continue;
            }

            var userId = UserId(wish.Kind, wish.Login);
            if (userId is null)
            {
                actions.Add(Refuse(wish.ExternalId, ProxmoxIdentityRefusal.UnusableLogin));
                continue;
            }

            // A client's account: no group (empty string), wanted as long as the client is active with a usable pool; person with a fine-grained
            // scope: "wilco-portee".
            var client = wish.Kind == ProxmoxPersonKind.Client;
            var wanted = WantedGroup(wish);
            if (!client && wish.Active && wanted is null && !string.IsNullOrWhiteSpace(wish.Profile) && !string.Equals(wish.Profile.Trim(), BlockedProfile, StringComparison.OrdinalIgnoreCase))
            {
                actions.Add(Refuse(userId, ProxmoxIdentityRefusal.UnusableProfile));
                continue;
            }

            if (wanted is not null && !client && !IsGroupAllowed(wanted))
            {
                actions.Add(Refuse(userId, ProxmoxIdentityRefusal.GroupNotAllowed));
                continue;
            }

            if (!claimed.Add(userId))
            {
                actions.Add(Refuse(userId, ProxmoxIdentityRefusal.Duplicate));
                continue;
            }

            var current = users.FirstOrDefault(u => string.Equals(u.UserId, userId, StringComparison.Ordinal));
            if (current is not null && !string.Equals(current.Comment, wish.ExternalId, StringComparison.Ordinal))
            {
                actions.Add(Refuse(userId, current.Comment is { Length: > 0 } ? ProxmoxIdentityRefusal.OwnedByAnotherPerson : ProxmoxIdentityRefusal.UnknownUser));
                continue;
            }

            if (wanted is null)
            {
                // Person without write identity (disabled, blocked, without group): what exists is removed, under their current name and under an old one.
                foreach (var old in users.Where(u => string.Equals(u.Comment, wish.ExternalId, StringComparison.Ordinal)))
                    if (departed.Add(old.UserId))
                        actions.AddRange(Leave(old));
                continue;
            }

            kept.Add(userId);
            if (current is null)
            {
                actions.Add(new ProxmoxIdentityAction(ProxmoxIdentityActionKind.CreateUser, userId, client ? null : wanted, wish.ExternalId));
                actions.AddRange(TokensFor(wish.Kind).Select(t => new ProxmoxIdentityAction(ProxmoxIdentityActionKind.CreateToken, userId, TokenName: t, TokenExpire: expire)));
            }
            else
            {
                if (!current.Enabled)
                    actions.Add(new ProxmoxIdentityAction(ProxmoxIdentityActionKind.EnableUser, userId));
                if (client ? current.Groups.Count != 0 : current.Groups.Count != 1 || !string.Equals(current.Groups[0], wanted, StringComparison.Ordinal))
                    actions.Add(new ProxmoxIdentityAction(ProxmoxIdentityActionKind.UpdateGroup, userId, wanted));
                var wantedTokens = TokensFor(wish.Kind);
                actions.AddRange(wantedTokens.Where(t => current.Tokens.All(x => x.Name != t))
                    .Select(t => new ProxmoxIdentityAction(ProxmoxIdentityActionKind.CreateToken, userId, TokenName: t, TokenExpire: expire)));
                // Renewal before the end, or secret missing from this vault: the old token goes, the new one takes its place (new secret in the
                // vault); a failure along the way is picked up at the next pass.
                foreach (var token in current.Tokens.Where(x => wantedTokens.Contains(x.Name)
                                                                && (NeedsRotation(x, now, rotationDays) || held?.Invoke(current.UserId, x) == false)))
                {
                    actions.Add(new ProxmoxIdentityAction(ProxmoxIdentityActionKind.DeleteToken, userId, TokenName: token.Name));
                    actions.Add(new ProxmoxIdentityAction(ProxmoxIdentityActionKind.CreateToken, userId, TokenName: token.Name, TokenExpire: expire));
                }
            }

            // UPN change: the old user of the same person (same comment) goes.
            foreach (var old in users.Where(u => string.Equals(u.Comment, wish.ExternalId, StringComparison.Ordinal) && !string.Equals(u.UserId, userId, StringComparison.Ordinal)))
                if (departed.Add(old.UserId))
                    actions.AddRange(Leave(old));
        }

        // Users no line claims any more: member gone or removed from the group.
        foreach (var user in users.OrderBy(u => u.UserId, StringComparer.Ordinal))
        {
            if (kept.Contains(user.UserId) || departed.Contains(user.UserId) || claimed.Contains(user.UserId))
                continue;
            if (string.IsNullOrEmpty(user.Comment))
            {
                actions.Add(Refuse(user.UserId, ProxmoxIdentityRefusal.UnknownUser));
                continue;
            }

            if (byKey.Any(g => g.Key == user.Comment))
                continue; // their person has a line processed above (refusal or departure already done)
            actions.AddRange(Leave(user));
        }

        return actions;
    }

    /// <summary>
    ///     Part of <paramref name="plan" /> that goes through while a group or a right is doubtful: what removes (departure, ACL or group taken
    ///     away), never what gives. A replacement (renewed token, new UPN) waits as a whole: removing the old one alone would cut a person
    ///     who stays.
    /// </summary>
    public static IReadOnlyList<ProxmoxIdentityAction> Withdrawals(IReadOnlyList<ProxmoxIdentityAction> plan, IEnumerable<ProxmoxActualUser> actual)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(actual);
        var renewed = plan.Where(a => a.Kind == ProxmoxIdentityActionKind.CreateToken).Select(a => (a.UserId, a.TokenName)).ToHashSet();
        var arriving = plan.Where(a => a.Kind == ProxmoxIdentityActionKind.CreateUser).Select(a => a.Comment).ToHashSet(StringComparer.Ordinal);
        var replaced = actual.Where(u => arriving.Contains(u.Comment)).Select(u => u.UserId).ToHashSet(StringComparer.Ordinal);
        return
        [
            .. plan.Where(a => a.Kind switch
            {
                ProxmoxIdentityActionKind.Refuse or ProxmoxIdentityActionKind.RevokeAcl => true,
                ProxmoxIdentityActionKind.UpdateGroup => a.Group is "",
                ProxmoxIdentityActionKind.DeleteToken => !replaced.Contains(a.UserId) && !renewed.Contains((a.UserId, a.TokenName)),
                ProxmoxIdentityActionKind.DeleteUser => !replaced.Contains(a.UserId),
                _ => false
            })
        ];
    }

    /// <summary>
    ///     Check: a "wilco-*" group with a member outside the wilco realm, or whose ACL carries Permissions.Modify, Sys.Modify
    ///     or Administrator. A non-empty list blocks what gives a right (<see cref="Withdrawals" />) and raises an alert.
    /// </summary>
    public static IReadOnlyList<ProxmoxGroupIssue> AuditGroups(IEnumerable<ProxmoxActualGroup> groups)
    {
        ArgumentNullException.ThrowIfNull(groups);
        var issues = new List<ProxmoxGroupIssue>();
        foreach (var group in groups.Where(g => g.Name.StartsWith(GroupPrefix, StringComparison.Ordinal)))
        {
            issues.AddRange(group.Members.Where(m => !InRealm(m)).Select(m => new ProxmoxGroupIssue(group.Name, ProxmoxGroupIssueKind.ForeignMember, m)));
            issues.AddRange(ForbiddenPrivileges.Where(p => group.GrantedPrivileges.Contains(p, StringComparer.Ordinal))
                .Select(p => new ProxmoxGroupIssue(group.Name, ProxmoxGroupIssueKind.ForbiddenPrivilege, p)));
        }

        return issues;
    }

    /// <summary>
    ///     ACLs set by wilco, through a single mechanism: each wanted, active client gets the role <c>wilco-portail</c> on
    ///     <c>/pool/&lt;son pool&gt;</c> and nowhere else; each person with a fine-grained scope (<see cref="WantedGroup" /> =
    ///     <see cref="FineScopeGroup" />), or in their profile group with a stronger right on a part of the datacenter, gets exactly their
    ///     <see cref="ProxmoxIdentityWish.Acls" /> whose path and role are allowed
    ///     (<see cref="IsPersonAclPath" />, <see cref="IsPersonAclRole" />) and whose role exists on this cluster without forbidden privilege.
    ///     What is no longer wanted is removed (client pool changed, scope reduced, person moved to their profile group). An account
    ///     refused or removed by <paramref name="plan" /> is not touched (Proxmox removes the ACLs of a deleted account). These steps follow the
    ///     plan (the account exists before its ACL); an ACL that wilco does not set is never removed here (<see cref="AuditAccounts" /> blocks).
    /// </summary>
    public static IReadOnlyList<ProxmoxIdentityAction> Acls(IEnumerable<ProxmoxIdentityWish> wishes, IReadOnlyList<ProxmoxIdentityAction> plan,
        ProxmoxAclSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(wishes);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(snapshot);
        var gone = plan.Where(a => a.Kind is ProxmoxIdentityActionKind.Refuse or ProxmoxIdentityActionKind.DeleteUser).Select(a => a.UserId)
            .ToHashSet(StringComparer.Ordinal);
        var wanted = new HashSet<(string User, string Path, string Role)>();
        foreach (var wish in wishes)
        {
            if (wish is { Kind: ProxmoxPersonKind.Client, Active: true })
            {
                if (ClientUserId(wish.Login) is { } client && ClientPoolPath(wish.Pool) is { } pool && !gone.Contains(client))
                    wanted.Add((client, pool, PortalRole));
                continue;
            }

            if (wish.Kind is ProxmoxPersonKind.Client or ProxmoxPersonKind.Assumed || !CarriesAcls(wish)
                || UserId(wish.Kind, wish.Login) is not { } user || !IsPersonAclUser(user) || gone.Contains(user))
                continue;
            foreach (var acl in wish.Acls ?? [])
                if (IsPersonAcl(acl.Path, acl.Role) && RoleUsable(acl.Role, snapshot))
                    wanted.Add((user, acl.Path, acl.Role));
        }

        var actual = snapshot.Entries.Where(e => e.Type == "user" && Managed(e)).Select(e => (User: e.UgId, e.Path, Role: e.RoleId)).ToHashSet();
        var actions = new List<ProxmoxIdentityAction>();
        actions.AddRange(wanted.Except(actual).OrderBy(w => w.User, StringComparer.Ordinal).ThenBy(w => w.Path, StringComparer.Ordinal).ThenBy(w => w.Role, StringComparer.Ordinal)
            .Select(w => new ProxmoxIdentityAction(ProxmoxIdentityActionKind.GrantAcl, w.User, Path: w.Path, Role: w.Role)));
        actions.AddRange(actual.Except(wanted).Where(a => !gone.Contains(a.User)).OrderBy(a => a.User, StringComparer.Ordinal).ThenBy(a => a.Path, StringComparer.Ordinal)
            .ThenBy(a => a.Role, StringComparer.Ordinal)
            .Select(a => new ProxmoxIdentityAction(ProxmoxIdentityActionKind.RevokeAcl, a.User, Path: a.Path, Role: a.Role)));
        return actions;
    }

    /// <summary>Roles that wanted ACLs ask for but this cluster does not have (preparation to replay): nothing is set for them.</summary>
    public static IReadOnlyList<string> MissingAclRoles(IEnumerable<ProxmoxIdentityWish> wishes, ProxmoxAclSnapshot snapshot) =>
    [
        .. wishes.Where(w => w.Kind is not (ProxmoxPersonKind.Client or ProxmoxPersonKind.Assumed) && CarriesAcls(w)).SelectMany(w => w.Acls ?? []).Select(a => a.Role)
            .Where(r => IsPersonAclRole(r) && !snapshot.Roles.ContainsKey(r)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
    ];

    // Person whose wish ACLs are set: fine-grained scope, or profile group (ACLs of the stronger rights on a part of the datacenter).
    private static bool CarriesAcls(ProxmoxIdentityWish wish) => WantedGroup(wish) is { Length: > 0 };

    // ACL that wilco manages, therefore can remove: client role on a pool of a client account, profile role of a person on an allowed path.
    private static bool Managed(ProxmoxAclEntry entry) =>
        (entry.RoleId == PortalRole && IsClientUser(entry.UgId) && entry.Path.StartsWith("/pool/", StringComparison.Ordinal))
        || (IsPersonAclUser(entry.UgId) && IsPersonAcl(entry.Path, entry.RoleId));

    // A role set for a person exists on the cluster and carries no forbidden privilege (it would give control over the object and beyond).
    // The reduced role only carries its privileges (Datastore.AllocateSpace, Datastore.Audit, SDN.Use, SDN.Audit): a role widened by hand is not set.
    private static bool RoleUsable(string role, ProxmoxAclSnapshot snapshot) =>
        snapshot.Roles.TryGetValue(role, out var privileges) && !privileges.Any(p => ForbiddenPrivileges.Contains(p, StringComparer.Ordinal))
        && (role != ResourcesRole || privileges.All(p => Entities.Services.IdentityPrep.ResourcesPrivileges.Contains(p, StringComparer.Ordinal)));

    /// <summary>
    ///     Check of the accounts of the wilco realm (like <see cref="AuditGroups" />, a problem blocks the pass). Client: only the role
    ///     <c>wilco-portail</c>, only on a pool, and this role only carries privileges of portal actions
    ///     (<see cref="Entities.Services.IdentityPrep.PortalPrivilegesMax" />). Person: only a <c>wilco-*</c> profile role, on a
    ///     fine-grained scope path (never <c>/</c>), without forbidden privilege; an assumed account carries no ACL in its own name.
    /// </summary>
    public static IReadOnlyList<ProxmoxGroupIssue> AuditAccounts(ProxmoxAclSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var issues = new List<ProxmoxGroupIssue>();
        foreach (var entry in snapshot.Entries.Where(e => e.Type == "user" && InRealm(e.UgId)))
        {
            if (IsClientUser(entry.UgId))
            {
                if (entry.RoleId != PortalRole || ClientPoolPath(entry.Path.StartsWith("/pool/", StringComparison.Ordinal) ? entry.Path[6..] : null) != entry.Path)
                    issues.Add(new ProxmoxGroupIssue(entry.UgId, ProxmoxGroupIssueKind.ClientRightNotAllowed, $"{entry.RoleId} {entry.Path}"));
                continue;
            }

            if (!IsPersonAclUser(entry.UgId) || !IsPersonAcl(entry.Path, entry.RoleId)
                || (snapshot.Roles.TryGetValue(entry.RoleId, out var privileges) && privileges.Any(p => ForbiddenPrivileges.Contains(p, StringComparer.Ordinal))))
                issues.Add(new ProxmoxGroupIssue(entry.UgId, ProxmoxGroupIssueKind.PersonRightNotAllowed, $"{entry.RoleId} {entry.Path}"));
        }

        if (snapshot.Roles.TryGetValue(ResourcesRole, out var resources))
            issues.AddRange(resources.Where(p => !Entities.Services.IdentityPrep.ResourcesPrivileges.Contains(p, StringComparer.Ordinal)).Order(StringComparer.Ordinal)
                .Select(p => new ProxmoxGroupIssue(ResourcesRole, ProxmoxGroupIssueKind.PersonRightNotAllowed, p)));
        if (snapshot.Roles.TryGetValue(PortalRole, out var portal))
            issues.AddRange(portal.Where(p => !Entities.Services.IdentityPrep.PortalPrivilegesMax.Contains(p, StringComparer.Ordinal)).Order(StringComparer.Ordinal)
                .Select(p => new ProxmoxGroupIssue(PortalRole, ProxmoxGroupIssueKind.ClientRightNotAllowed, p)));
        return issues;
    }

    /// <summary>Role of the client accounts.</summary>
    public const string PortalRole = Entities.Services.IdentityPrep.PortalRole;

    internal static bool InRealm(string userId) => userId.EndsWith("@" + Realm, StringComparison.Ordinal);

    private static ProxmoxIdentityAction Refuse(string userId, ProxmoxIdentityRefusal reason) =>
        new(ProxmoxIdentityActionKind.Refuse, userId, Reason: reason);

    /// <summary>Removal of a user: all its tokens deleted, then the user itself (a departure is never done through <c>enable=0</c>).</summary>
    private static IEnumerable<ProxmoxIdentityAction> Leave(ProxmoxActualUser user)
    {
        foreach (var token in user.Tokens)
            yield return new ProxmoxIdentityAction(ProxmoxIdentityActionKind.DeleteToken, user.UserId, TokenName: token.Name);
        yield return new ProxmoxIdentityAction(ProxmoxIdentityActionKind.DeleteUser, user.UserId);
    }
}
