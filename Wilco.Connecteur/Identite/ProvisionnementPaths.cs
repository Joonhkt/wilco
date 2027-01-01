using Wilco.Connecteur.Proxmox;

namespace Wilco.Connecteur.Identite;

/// <summary>
///     What the provisioning token can request from Proxmox (pure core, tested): the users of the "wilco" realm and
///     their tokens (<c>access/users</c>), and reading <c>access/groups</c>, <c>access/acl</c> and <c>access/roles</c> (to check the
///     rights of the groups). Writes on <c>access/acl</c> (bounded): a single <c>@wilco</c> account, a
///     <c>wilco-*</c> role, set or removed: <c>wilco-portail</c> to a client's account (<c>wilco-client-*@wilco</c>) on a pool only, or the role
///     of a profile to a person on a fine-grained scope path (<see cref="ProxmoxIdentityRules.IsPersonAclPath" />, never <c>/</c>); no
///     other (no group, no token, no other role, no other path). The creation account holds <c>Permissions.Modify</c> on <c>/pool</c>,
///     <c>/vms</c>, <c>/storage</c>, <c>/sdn</c> and <c>/nodes</c> only.
/// </summary>
internal static class ProvisionnementPaths
{
    private static readonly HashSet<string> _Lectures = new(StringComparer.Ordinal) { "groups", "acl", "roles" };

    /// <summary>True if the request is allowed (method, path, and for a write the form).</summary>
    public static bool Autorise(HttpMethod method, string? path, IEnumerable<KeyValuePair<string, string?>>? form = null)
    {
        if (!ProxmoxPaths.IsSafePath(path))
            return false;
        var parties = path!.Split('?', 2);
        var segments = parties[0].Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToList();
        if (segments.Count < 2 || segments[0] != "access")
            return false;
        var lecture = method == HttpMethod.Get;
        // Proxmox also reads URL parameters: no query on a write (the form alone is judged), "full" only on a read.
        if (parties.Length == 2 && (!lecture || !RequeteDeLecturePermise(parties[1])))
            return false;

        if (segments[1] == "acl" && method == HttpMethod.Put)
            return segments.Count == 2 && AclPermise(form);
        if (_Lectures.Contains(segments[1]))
            return lecture && segments.Count <= 3;
        if (segments[1] != "users" || segments.Count > 5)
            return false;
        if (!lecture && method != HttpMethod.Post && method != HttpMethod.Put && method != HttpMethod.Delete)
            return false;
        if (segments.Count >= 3 && !EstDuRealm(segments[2]))
            return false;
        if (segments.Count >= 4 && segments[3] != "token")
            return false;
        if (lecture)
            return true;

        var champs = form?.Where(kv => kv.Value is not null).ToDictionary(kv => kv.Key, kv => kv.Value!, StringComparer.Ordinal) ?? [];
        // Creation: the user is of the wilco realm and all its groups are "wilco-*"; modification: the groups only; token:
        // create, modify, delete that of a user of the realm.
        return segments.Count switch
        {
            2 => method == HttpMethod.Post && champs.TryGetValue("userid", out var id) && EstDuRealm(id) && GroupesPermis(champs),
            3 => method == HttpMethod.Delete || (method == HttpMethod.Put && GroupesPermis(champs)),
            5 => true,
            _ => false
        };
    }

    /// <summary>
    ///     Allowed ACL: exactly <c>path</c>, <c>users</c> (a single account), <c>roles</c> (a single role), then <c>propagate</c> (the value
    ///     wilco sets on this path) to add or <c>delete=1</c> to remove; no other field (neither <c>groups</c> nor <c>tokens</c>). Client:
    ///     <c>wilco-portail</c> on a safe pool, never the lab one. Person: <c>wilco-*</c> profile role on a fine-grained scope path, the reduced
    ///     role <c>wilco-ressources</c> on a storage or network only.
    /// </summary>
    private static bool AclPermise(IEnumerable<KeyValuePair<string, string?>>? form)
    {
        var champs = form?.ToList() ?? [];
        if (champs.Count != 4 || champs.Select(c => c.Key).Distinct(StringComparer.Ordinal).Count() != 4)
            return false;
        var d = champs.ToDictionary(c => c.Key, c => c.Value, StringComparer.Ordinal);
        if (d.GetValueOrDefault("path") is not { } chemin || d.GetValueOrDefault("users") is not { } compte || d.GetValueOrDefault("roles") is not { } role)
            return false;
        var mode = d.GetValueOrDefault("delete") == "1" || d.GetValueOrDefault("propagate") == ProxmoxIdentityRules.AclPropagate(chemin);
        if (ProxmoxIdentityRules.IsClientUser(compte))
            return mode && role == ProxmoxIdentityRules.PortalRole && chemin.StartsWith("/pool/", StringComparison.Ordinal)
                   && ProxmoxIdentityRules.ClientPoolPath(chemin[6..]) == chemin;
        return mode && ProxmoxIdentityRules.IsPersonAclUser(compte) && ProxmoxIdentityRules.IsPersonAcl(chemin, role);
    }

    // ";" also separates parameters for Proxmox: a second one would hide in the value of the first.
    private static bool RequeteDeLecturePermise(string requete) =>
        !requete.Contains(';', StringComparison.Ordinal)
        && requete.Split('&', StringSplitOptions.RemoveEmptyEntries).All(champ => Uri.UnescapeDataString(champ.Split('=', 2)[0]) == "full");

    private static bool EstDuRealm(string userId) => userId.EndsWith("@" + ProxmoxIdentityRules.Realm, StringComparison.Ordinal);

    private static bool GroupesPermis(Dictionary<string, string> champs) =>
        !champs.TryGetValue("groups", out var groupes)
        || groupes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).All(ProxmoxIdentityRules.IsGroupAllowed);
}

/// <summary>
///     Transport of the provisioning token: every request outside <see cref="ProvisionnementPaths" /> is refused before sending, reads
///     included (no fallback, no other API path).
/// </summary>
internal sealed class TransportProvisionnement(IProxmoxTransport http) : IProxmoxTransport
{
    public Task<System.Text.Json.JsonElement> SendAsync(HttpMethod method, string path, IEnumerable<KeyValuePair<string, string?>>? form, Func<HttpContent>? body,
        TimeSpan timeout, CancellationToken ct)
    {
        var champs = form?.ToList();
        return body is null && ProvisionnementPaths.Autorise(method, path, champs)
            ? http.SendAsync(method, path, champs, null, timeout, ct)
            : throw new InvalidOperationException($"Le jeton de provisionnement n'a pas le droit de faire {method} {path.Split('?', 2)[0]}.");
    }

    public Task<ProxmoxDownload> DownloadAsync(string path, IReadOnlyDictionary<string, string?>? query, TimeSpan timeout, CancellationToken ct) =>
        throw new InvalidOperationException("Le jeton de provisionnement ne télécharge rien.");

    public Task<IReadOnlyList<EntryPointProbe>> ProbeEntryPointsAsync(TimeSpan timeout, CancellationToken ct) => http.ProbeEntryPointsAsync(timeout, ct);
}
