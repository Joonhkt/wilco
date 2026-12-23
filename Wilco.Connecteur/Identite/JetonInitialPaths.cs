using Entities.Services;
using Wilco.Connecteur.Proxmox;

namespace Wilco.Connecteur.Identite;

/// <summary>
///     What "wilco creates the token" targets ("New datacenter" wizard): the user and token name, the lab pool if it
///     is requested, the chosen access (it bounds the allowed roles and ACLs), the names of the wilco roles (those of the commands, or a free name
///     offered when a role of this name has other privileges).
/// </summary>
public sealed record JetonInitialCible(string UserId, string TokenName, string? LaboPool, PveTokenAccess Access = PveTokenAccess.Manage,
    string Role = TokenCommands.PveRole, string LaboRole = TokenCommands.PveLaboRole);

/// <summary>
///     What the session of a root account can request during "wilco creates the token" (pure core, tested): log in
///     (<c>access/ticket</c>), read the version, users and roles, create the targeted user, create only the wilco
///     roles with exactly the privileges of the commands, set their ACL (<c>/</c>; the lab pool for its role) to this user only, create this
///     token only
///     (<c>privsep=0</c>). Nothing else: no deletion, no modified role, no other user, no other role, no
///     other path.
/// </summary>
internal static class JetonInitialPaths
{
    private static readonly HashSet<string> _Ticket = new(StringComparer.Ordinal) { "username", "password", "tfa-challenge" };

    /// <summary>True if the request is allowed for this target (method, path, form fields).</summary>
    public static bool Autorise(JetonInitialCible cible, HttpMethod method, string? path, IEnumerable<KeyValuePair<string, string?>>? form = null)
    {
        if (!ProxmoxPaths.IsSafePath(path))
            return false;
        var parties = path!.Split('?', 2);
        var segments = parties[0].Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToList();
        var champs = (form ?? []).Where(kv => kv.Value is not null).ToList();
        if (champs.Select(c => c.Key).Distinct(StringComparer.Ordinal).Count() != champs.Count)
            return false;
        var d = champs.ToDictionary(c => c.Key, c => c.Value!, StringComparer.Ordinal);
        var requete = parties.Length == 2 ? parties[1] : null;

        if (method == HttpMethod.Get)
            return champs.Count == 0 && (segments, requete) switch
            {
                ([ "version" ], null) => true,
                ([ "access", "users" ], "full=1") => true,
                ([ "access", "roles" ], null) => true,
                // Rights already held by the wilco user (never taken over if they differ from the chosen access).
                ([ "access", "acl" ], null) => true,
                _ => false
            };
        if (requete is not null)
            return false;

        if (method == HttpMethod.Post)
            return segments switch
            {
                [ "access", "ticket" ] => d.Keys.All(_Ticket.Contains) && d.ContainsKey("username") && d.ContainsKey("password"),
                [ "access", "users" ] => d.Keys.All(k => k is "userid" or "comment") && d.GetValueOrDefault("userid") == cible.UserId,
                [ "access", "roles" ] => d.Count == 2 && RoleDeWilco(cible, d.GetValueOrDefault("roleid")) && PrivilegesDuRole(cible, d.GetValueOrDefault("roleid")!, d.GetValueOrDefault("privs")),
                [ "access", "users", var user, "token", var name ] => user == cible.UserId && name == cible.TokenName
                                                                     && d.Keys.All(k => k is "privsep" or "comment") && d.GetValueOrDefault("privsep") == "0",
                _ => false
            };

        if (method == HttpMethod.Put)
            return segments switch
            {
                [ "access", "acl" ] => d.Count == 4 && d.GetValueOrDefault("users") == cible.UserId && d.GetValueOrDefault("propagate") == "1"
                                       && AclPermise(cible, d.GetValueOrDefault("path"), d.GetValueOrDefault("roles")),
                _ => false
            };

        return false;
    }

    private static bool RoleDeWilco(JetonInitialCible cible, string? role) =>
        (role == cible.Role && cible.Access != PveTokenAccess.ReadOnly && TokenCommands.IsAppRole(role, TokenCommands.PveRole))
        || (cible.LaboPool is not null && role == cible.LaboRole && TokenCommands.IsAppRole(role, TokenCommands.PveLaboRole));

    /// <summary>Privileges of a created role: exactly those of the commands (wilco role on PVE 8 or 9, lab role), no more, no less.</summary>
    private static bool PrivilegesDuRole(JetonInitialCible cible, string role, string? privs) =>
        role == cible.LaboRole
            ? TokenCommands.SamePrivileges(TokenCommands.PveLaboRolePrivileges, privs)
            : TokenCommands.SamePrivileges(TokenCommands.PveRolePrivilegesFor(8), privs) || TokenCommands.SamePrivileges(TokenCommands.PveRolePrivilegesFor(9), privs);

    /// <summary>
    ///     The ACLs of the commands: on <c>/</c>, PVEAuditor for read-only, otherwise the wilco role; the lab role on the lab pool
    ///     only.
    /// </summary>
    private static bool AclPermise(JetonInitialCible cible, string? chemin, string? role) =>
        (chemin == "/" && (cible.Access == PveTokenAccess.ReadOnly ? role == TokenCommands.PveAuditorRole : RoleDeWilco(cible, role) && role == cible.Role))
        || (cible.LaboPool is not null && chemin == "/pool/" + cible.LaboPool && RoleDeWilco(cible, role) && role == cible.LaboRole);
}

/// <summary>Transport of "wilco creates the token": every request outside <see cref="JetonInitialPaths" /> is refused before sending, reads
/// included.</summary>
internal sealed class TransportJetonInitial(JetonInitialCible cible, IProxmoxTransport http) : IProxmoxTransport
{
    public Task<System.Text.Json.JsonElement> SendAsync(HttpMethod method, string path, IEnumerable<KeyValuePair<string, string?>>? form, Func<HttpContent>? body,
        TimeSpan timeout, CancellationToken ct)
    {
        var champs = form?.ToList();
        return body is null && JetonInitialPaths.Autorise(cible, method, path, champs)
            ? http.SendAsync(method, path, champs, null, timeout, ct)
            : throw new InvalidOperationException($"Jeton initial : {method} {path.Split('?', 2)[0]} refusé.");
    }

    public Task<ProxmoxDownload> DownloadAsync(string path, IReadOnlyDictionary<string, string?>? query, TimeSpan timeout, CancellationToken ct) =>
        throw new InvalidOperationException("Jeton initial : aucun téléchargement.");

    public Task<IReadOnlyList<EntryPointProbe>> ProbeEntryPointsAsync(TimeSpan timeout, CancellationToken ct) =>
        throw new InvalidOperationException("Jeton initial : aucune sonde.");
}
