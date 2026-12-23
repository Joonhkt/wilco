using System.Text.RegularExpressions;
using Entities.Constants;
using Entities.Models;
using Entities.Services;

namespace Wilco.Connecteur.Identite;

/// <summary>A wanted PBS right: built-in PBS role on an ACL path, propagated or not to the paths below.</summary>
internal sealed record PbsAclEntry(string Path, string Role, bool Propagate)
{
    public override string ToString() => $"{Role} {Path}{(Propagate ? "" : " (seul)")}";
}

/// <summary>An ACL line read on PBS (<c>GET /access/acl</c>): path, account or token, role, propagation.</summary>
internal sealed record PbsActualAcl(string Path, string AuthId, string Role, bool Propagate);

internal enum PbsAclActionKind
{
    /// <summary>Sets the role on the path for this account or token (<c>PUT /access/acl</c>).</summary>
    Set,

    /// <summary>Removes the role from the path for this account or token (<c>PUT /access/acl</c> with <c>delete=1</c>).</summary>
    Remove
}

/// <summary>An ACL step of the PBS pass.</summary>
internal sealed record PbsAclAction(PbsAclActionKind Kind, string AuthId, string Path, string Role, bool Propagate)
{
    public override string ToString() => $"{(Kind == PbsAclActionKind.Set ? "acl" : "-acl")} {Role} {Path}{(Propagate ? "" : " (seul)")}";
}

/// <summary>
///     PBS identities per person, on the model of the Proxmox identities,
///     pure core, tested. PBS has neither groups nor custom roles: each account gets its own ACLs, with only the built-in PBS
///     roles, on the narrowest path PBS can express; wilco keeps the fine-grained rule (<see cref="PbsReach" />).
///     <list type="bullet">
///         <item>accounts of the <c>pbs</c> realm without a password (nobody logs into the interface with them), named <c>wilco~&lt;nom&gt;@pbs</c>
///         after the person's Proxmox name (the <c>pbs</c> realm is shared with the team's accounts: the prefix says what belongs to
///         wilco), comment = original identifier of the person;</item>
///         <item>system orders go through <c>wilco-systeme@pbs</c> (lab and template processing too: a single technical account
///         on a PBS);</item>
///         <item>PBS takes the intersection of the rights of the account and its token: each ACL is set on the account AND on its tokens.</item>
///     </list>
/// </summary>
internal static partial class PbsIdentityRules
{
    /// <summary>Realm of the wilco accounts on PBS.</summary>
    public const string Realm = "pbs";

    /// <summary>Prefix of the personal accounts set by wilco in the <c>pbs</c> realm.</summary>
    public const string UserPrefix = "wilco~";

    /// <summary>Technical account of the system orders (background processing, scheduled actions without a person).</summary>
    public const string SystemUser = "wilco-systeme@" + Realm;

    /// <summary>Account creation account, set once by root ("See the preparation"), never touched by wilco.</summary>
    public const string ProvisioningUser = PbsIdentityPrep.ProvisioningUser;

    /// <summary>Account creation token (in the vault, never read back on screen).</summary>
    public const string ProvisioningTokenId = PbsIdentityPrep.ProvisioningTokenId;

    /// <summary>Built-in PBS role for the whole server ("all" or the member server): it also carries Permissions.Modify.</summary>
    public const string RoleAdmin = "Admin";

    /// <summary>Built-in PBS role of a datastore or namespace (backups: delete, protect, annotate, verify, prune, owner).</summary>
    public const string RoleDatastoreAdmin = "DatastoreAdmin";

    /// <summary>Fictitious profile given to the account plan (<see cref="ProxmoxIdentityRules.Plan" />): "has PBS rights here".</summary>
    internal const string PlanProfile = "pbs";

    /// <summary>Prefix of the PBS rights text in the "profil" field of a wish (tunnel contract unchanged).</summary>
    private const string WishPrefix = "pbs:";

    /// <summary>Maximum depth of a namespace on PBS (MAX_NAMESPACE_DEPTH).</summary>
    private const int MaxNamespaceDepth = 7;

    /// <summary>Maximum length of an account identifier on PBS.</summary>
    private const int MaxUserIdLength = 64;

    /// <summary>The assumed Proxmox account that becomes the technical account on a PBS.</summary>
    private static readonly string _SystemWilco = "wilco-systeme@" + ProxmoxIdentityRules.Realm;

    /// <summary>Rights of the technical account: those of the former server token (the whole server).</summary>
    public static IReadOnlyList<PbsAclEntry> SystemAcl { get; } = [new("/", RoleAdmin, true)];

    // ------------------------------------------------------------------ noms

    /// <summary>PBS account of a person (from their Proxmox name); technical account for the assumed account "wilco-systeme"; null if
    /// unusable.</summary>
    public static string? UserId(ProxmoxPersonKind kind, string? login) => FromWilco(ProxmoxIdentityRules.UserId(kind, login));

    /// <summary>PBS name of a Proxmox name of the wilco realm (<c>x@wilco</c> → <c>wilco~x@pbs</c>); null if too long for PBS or outside the
    /// realm.</summary>
    public static string? FromWilco(string? wilcoUserId)
    {
        if (wilcoUserId is null || !ProxmoxIdentityRules.InRealm(wilcoUserId))
            return null;
        if (wilcoUserId == _SystemWilco)
            return SystemUser;
        var name = wilcoUserId[..^(ProxmoxIdentityRules.Realm.Length + 1)];
        var id = $"{UserPrefix}{name}@{Realm}";
        return id.Length <= MaxUserIdLength ? id : null;
    }

    /// <summary>Proxmox name (for the account plan) of a wilco PBS account; null for an account that does not belong to wilco.</summary>
    public static string? ToWilco(string? pbsUserId)
    {
        if (pbsUserId is null)
            return null;
        if (pbsUserId == SystemUser)
            return _SystemWilco;
        var suffix = "@" + Realm;
        if (!pbsUserId.StartsWith(UserPrefix, StringComparison.Ordinal) || !pbsUserId.EndsWith(suffix, StringComparison.Ordinal))
            return null;
        var name = pbsUserId[UserPrefix.Length..^suffix.Length];
        return name.Length == 0 || name.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is ':' or '/' or '!') ? null : $"{name}@{ProxmoxIdentityRules.Realm}";
    }

    /// <summary>Account set by wilco (person or technical account): the only ones the creation token can touch.</summary>
    public static bool IsManaged(string? userId) => ToWilco(userId) is not null;

    /// <summary>wilco account, or one of its tokens (<c>wilco</c>, <c>auto</c>).</summary>
    public static bool IsManagedAuthId(string? authId)
    {
        if (string.IsNullOrEmpty(authId))
            return false;
        var parts = authId.Split('!');
        return parts.Length switch
        {
            1 => IsManaged(parts[0]),
            2 => IsManaged(parts[0]) && ProxmoxIdentityRules.TokenNames.Contains(parts[1], StringComparer.Ordinal),
            _ => false
        };
    }

    // ------------------------------------------------------------------ droits voulus

    /// <summary>
    ///     PBS rights of a person on a server, from their expanded wilco rights (roles, object groups) and the datacenter ↔
    ///     datastore links ("pbs" storages): only the "Act on PBS" function writes, reading keeps the server token.
    ///     <list type="bullet">
    ///         <item>"all" or the member server: <c>Admin</c> on <c>/</c> (settings, jobs, syncs, restart, disks, sync accounts:
    ///         Sys.*, Datastore.Allocate and Permissions.Modify only exist in Admin);</item>
    ///         <item>member datastore: <c>DatastoreAdmin</c> on <c>/datastore/&lt;store&gt;</c>; member namespace: on its path;</item>
    ///         <item>whole datacenter: <c>DatastoreAdmin</c> on the namespace each of its storages writes to; the root: on
    ///         <c>/datastore/&lt;store&gt;</c> without propagation (PBS cannot separate the root from the datastore: wilco refuses the rest).</item>
    ///     </list>
    ///     Blocked: no right (<see cref="AccessRules.Grants(IEnumerable{AssignmentDto})" /> returns an empty list).
    /// </summary>
    public static IReadOnlyList<PbsAclEntry> Acl(IReadOnlyCollection<AccessGrant> grants, string serverId, IEnumerable<PbsLink> links)
    {
        ArgumentNullException.ThrowIfNull(grants);
        ArgumentNullException.ThrowIfNull(links);
        var operate = grants.Where(g => g.Capability == Capabilities.PbsOperate).ToList();
        if (operate.Any(g => g.ScopeType == ScopeType.All || (g.ScopeType == ScopeType.PbsServer && g.ScopeId == serverId)))
            return [new PbsAclEntry("/", RoleAdmin, true)];

        var entries = new List<PbsAclEntry>();
        var prefix = serverId + "/";
        foreach (var grant in operate.Where(g => g.ScopeType == ScopeType.Datastore && g.ScopeId?.StartsWith(prefix, StringComparison.Ordinal) == true))
            if (DatastorePath(grant.ScopeId![prefix.Length..]) is { } path)
                entries.Add(new PbsAclEntry(path, RoleDatastoreAdmin, true));

        var whole = operate.Where(g => g.ScopeType == ScopeType.Datacenter && g.ScopeId is not null).Select(g => g.ScopeId!).ToHashSet(StringComparer.Ordinal);
        foreach (var link in links.Where(l => l.ServerId == serverId && whole.Contains(l.DatacenterId)))
        {
            var ns = link.Namespace.Trim('/');
            if (DatastorePath(ns.Length == 0 ? link.Datastore : $"{link.Datastore}/{ns}") is { } path)
                entries.Add(new PbsAclEntry(path, RoleDatastoreAdmin, ns.Length > 0));
        }

        return Normalize(entries);
    }

    /// <summary>The same text PBS expects: <c>/datastore/&lt;store&gt;[/&lt;ns&gt;…]</c>; null if a name is not a safe PBS name.</summary>
    internal static string? DatastorePath(string storeAndNamespace)
    {
        var parts = storeAndNamespace.Split('/');
        return parts.Length is >= 1 and <= MaxNamespaceDepth + 1 && parts.All(p => SafeName().IsMatch(p)) ? "/datastore/" + string.Join('/', parts) : null;
    }

    /// <summary>A path covered by another propagated path of the same role (or of Admin) disappears; a propagated path wins over the same one not
    /// propagated.</summary>
    internal static IReadOnlyList<PbsAclEntry> Normalize(IEnumerable<PbsAclEntry> entries)
    {
        var list = entries.Distinct().ToList();
        return
        [
            .. list.Where(e => !list.Any(o => !ReferenceEquals(o, e) && o != e && Covers(o, e)))
                .OrderBy(e => e.Path, StringComparer.Ordinal).ThenBy(e => e.Role, StringComparer.Ordinal)
        ];
    }

    private static bool Covers(PbsAclEntry wider, PbsAclEntry narrower)
    {
        if (wider.Role != narrower.Role && wider.Role != RoleAdmin)
            return false;
        if (wider.Path == narrower.Path)
            return wider.Propagate && (!narrower.Propagate || wider.Role != narrower.Role);
        return wider.Propagate && (wider.Path == "/" || narrower.Path.StartsWith(wider.Path + "/", StringComparison.Ordinal));
    }

    /// <summary>Role and path pair that wilco sets: Admin on <c>/</c>, DatastoreAdmin on a datastore or namespace. Nothing else.</summary>
    public static bool Allowed(string? role, string? path) =>
        (role == RoleAdmin && path == "/")
        || (role == RoleDatastoreAdmin && path is not null && path.StartsWith("/datastore/", StringComparison.Ordinal) && DatastorePath(path["/datastore/".Length..]) == path);

    // ------------------------------------------------------------------ wish (tunnel contract)

    /// <summary>Wanted rights written in the "profil" field of a wish: <c>pbs:&lt;rôle&gt; &lt;chemin&gt; &lt;0|1&gt;;…</c>; null if none (no
    /// account).</summary>
    public static string? Format(IReadOnlyCollection<PbsAclEntry> entries) =>
        entries.Count == 0 ? null : WishPrefix + string.Join(';', entries.Select(e => $"{e.Role} {e.Path} {(e.Propagate ? 1 : 0)}"));

    /// <summary>Rights read back from a wish: empty list if no profile; null if the text is not in the format, or carries a role or path that is
    /// not allowed.</summary>
    public static IReadOnlyList<PbsAclEntry>? Parse(string? profile)
    {
        if (string.IsNullOrWhiteSpace(profile))
            return [];
        if (!profile.StartsWith(WishPrefix, StringComparison.Ordinal))
            return null;
        var entries = new List<PbsAclEntry>();
        foreach (var part in profile[WishPrefix.Length..].Split(';'))
        {
            var fields = part.Split(' ');
            if (fields.Length != 3 || fields[2] is not ("0" or "1") || !Allowed(fields[0], fields[1]))
                return null;
            entries.Add(new PbsAclEntry(fields[1], fields[0], fields[2] == "1"));
        }

        return entries;
    }

    // ------------------------------------------------------------------ ACL plan

    /// <summary>
    ///     ACLs to set and remove for the accounts kept by the pass: for each one, the account and its wilco tokens receive exactly
    ///     its wanted rights (PBS takes the intersection account ∩ token); any other line of these accounts and tokens goes. Accounts that are
    ///     not in <paramref name="wanted" /> (refused, doubtful, gone) are not touched: a departure deletes the account, and PBS its ACLs.
    /// </summary>
    /// <remarks><paramref name="tokens" />: existing tokens of each kept account, after the account pass.</remarks>
    public static IReadOnlyList<PbsAclAction> PlanAcl(IReadOnlyDictionary<string, IReadOnlyList<PbsAclEntry>> wanted,
        IReadOnlyDictionary<string, IReadOnlyList<string>> tokens, IEnumerable<PbsActualAcl> actual)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(actual);
        var rows = actual.Where(a => IsManagedAuthId(a.AuthId)).ToList();
        var removes = new List<PbsAclAction>();
        var sets = new List<PbsAclAction>();
        foreach (var (user, entries) in wanted.OrderBy(w => w.Key, StringComparer.Ordinal))
        {
            var ids = new List<string> { user };
            ids.AddRange((tokens.GetValueOrDefault(user) ?? []).Where(t => ProxmoxIdentityRules.TokenNames.Contains(t, StringComparer.Ordinal)).Select(t => $"{user}!{t}"));
            foreach (var id in ids)
            {
                var mine = rows.Where(r => r.AuthId == id).ToList();
                removes.AddRange(mine.Where(r => !entries.Contains(new PbsAclEntry(r.Path, r.Role, r.Propagate)))
                    .Select(r => new PbsAclAction(PbsAclActionKind.Remove, id, r.Path, r.Role, r.Propagate)));
                sets.AddRange(entries.Where(e => !mine.Any(r => r.Path == e.Path && r.Role == e.Role && r.Propagate == e.Propagate))
                    .Select(e => new PbsAclAction(PbsAclActionKind.Set, id, e.Path, e.Role, e.Propagate)));
            }
        }

        return [.. removes, .. sets];
    }

    [GeneratedRegex("^[A-Za-z0-9_][A-Za-z0-9._-]{0,31}$")]
    private static partial Regex SafeName();
}
