using System.Globalization;
using System.Text.Json;
using Entities.Services;
using Wilco.Connecteur.Proxmox;

namespace Wilco.Connecteur.Identite;

/// <summary>The actions of the identity pass on a PBS (real format of Proxmox Backup Server 4), behind the creation token.</summary>
internal interface IPbsIdentityAccess
{
    /// <summary>wilco accounts (people and technical account) with their tokens; the other accounts are not returned.</summary>
    Task<IReadOnlyList<ProxmoxActualUser>> ListUsersAsync(CancellationToken ct);

    /// <summary>ACL lines of the wilco accounts and their tokens.</summary>
    Task<IReadOnlyList<PbsActualAcl>> ListAclAsync(CancellationToken ct);

    /// <summary>Creates the account without a password (no login to the interface), comment = original identifier of the person.</summary>
    Task CreateUserAsync(string userId, string comment, CancellationToken ct);

    /// <summary>Creates the token with an end and returns its secret, which PBS only shows once.</summary>
    Task<string> CreateTokenAsync(string userId, string tokenName, long expire, CancellationToken ct);

    Task DeleteTokenAsync(string userId, string tokenName, CancellationToken ct);

    Task DeleteUserAsync(string userId, CancellationToken ct);

    Task EnableUserAsync(string userId, CancellationToken ct);

    /// <summary>Sets (or removes, <paramref name="remove" />) a role on a path for an account or a token.</summary>
    Task SetAclAsync(string authId, string path, string role, bool propagate, bool remove, CancellationToken ct);
}

/// <summary><see cref="IPbsIdentityAccess" /> over a transport (in practice <see cref="TransportProvisionnementPbs" />).</summary>
internal sealed class PbsIdentityAccess(IProxmoxTransport http, TimeSpan timeout) : IPbsIdentityAccess
{
    public async Task<IReadOnlyList<ProxmoxActualUser>> ListUsersAsync(CancellationToken ct)
    {
        var users = new List<ProxmoxActualUser>();
        foreach (var item in Items(await GetAsync("access/users?include_tokens=1", ct)))
        {
            var id = JsonRead.Str(item, "userid");
            if (!PbsIdentityRules.IsManaged(id))
                continue;
            var tokens = item.TryGetProperty("tokens", out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray().Select(t => new ProxmoxActualToken(TokenName(JsonRead.Str(t, "tokenid")), Number(t, "expire"))).Where(t => t.Name.Length > 0).ToList()
                : [];
            users.Add(new ProxmoxActualUser(id!, JsonRead.Str(item, "comment"), Bool(item, "enable", true), [], tokens));
        }

        return users;
    }

    public async Task<IReadOnlyList<PbsActualAcl>> ListAclAsync(CancellationToken ct) =>
    [
        .. Items(await GetAsync("access/acl", ct))
            .Where(a => JsonRead.Str(a, "ugid_type") is null or "user")
            .Select(a => new PbsActualAcl(JsonRead.Str(a, "path") ?? "", JsonRead.Str(a, "ugid") ?? "", JsonRead.Str(a, "roleid") ?? "", Bool(a, "propagate", true)))
            .Where(a => PbsIdentityRules.IsManagedAuthId(a.AuthId))
    ];

    public Task CreateUserAsync(string userId, string comment, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, "access/users", [new("userid", userId), new("comment", comment), new("enable", "1")], ct);

    public async Task<string> CreateTokenAsync(string userId, string tokenName, long expire, CancellationToken ct)
    {
        var data = HttpProxmoxTransport.DataOf(await http.SendAsync(HttpMethod.Post, TokenPath(userId, tokenName),
            [new("expire", expire.ToString(CultureInfo.InvariantCulture)), new("comment", "wilco")], null, timeout, ct));
        return JsonRead.Str(data, "value") is { Length: > 0 } secret ? secret : throw new InvalidOperationException("PBS n'a pas rendu le secret du jeton.");
    }

    public Task DeleteTokenAsync(string userId, string tokenName, CancellationToken ct) => SendAsync(HttpMethod.Delete, TokenPath(userId, tokenName), null, ct);

    public Task DeleteUserAsync(string userId, CancellationToken ct) => SendAsync(HttpMethod.Delete, UserPath(userId), null, ct);

    public Task EnableUserAsync(string userId, CancellationToken ct) => SendAsync(HttpMethod.Put, UserPath(userId), [new("enable", "1")], ct);

    public Task SetAclAsync(string authId, string path, string role, bool propagate, bool remove, CancellationToken ct)
    {
        var form = new List<KeyValuePair<string, string?>> { new("path", path), new("role", role), new("auth-id", authId), new("propagate", propagate ? "1" : "0") };
        if (remove)
            form.Add(new("delete", "1"));
        return SendAsync(HttpMethod.Put, "access/acl", form, ct);
    }

    private static string UserPath(string userId) => "access/users/" + Uri.EscapeDataString(userId);

    private static string TokenPath(string userId, string tokenName) => UserPath(userId) + "/token/" + Uri.EscapeDataString(tokenName);

    /// <summary>PBS returns the full token identifier (<c>compte!nom</c>): the name only.</summary>
    private static string TokenName(string? tokenId) => tokenId is null ? "" : tokenId[(tokenId.LastIndexOf('!') + 1)..];

    private async Task<JsonElement> GetAsync(string path, CancellationToken ct) =>
        HttpProxmoxTransport.DataOf(await http.SendAsync(HttpMethod.Get, path, null, null, timeout, ct));

    private async Task SendAsync(HttpMethod method, string path, IEnumerable<KeyValuePair<string, string?>>? form, CancellationToken ct) =>
        _ = await http.SendAsync(method, path, form, null, timeout, ct);

    private static IEnumerable<JsonElement> Items(JsonElement data) => data.ValueKind == JsonValueKind.Array ? data.EnumerateArray() : [];

    private static long Number(JsonElement item, string name)
    {
        if (!item.TryGetProperty(name, out var value))
            return 0;
        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt64(out var n) => n,
            JsonValueKind.String when long.TryParse(value.GetString(), CultureInfo.InvariantCulture, out var n) => n,
            _ => 0
        };
    }

    // PBS returns real booleans; a 0/1 is accepted too.
    private static bool Bool(JsonElement item, string name, bool fallback)
    {
        if (!item.TryGetProperty(name, out var value))
            return fallback;
        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number when value.TryGetInt64(out var n) => n != 0,
            JsonValueKind.String => value.GetString() is "1" or "true",
            _ => fallback
        };
    }
}

/// <summary>
///     What the PBS creation token can request (pure core, tested): read the accounts and ACLs; create, reactivate, delete a wilco
///     account and its <c>wilco</c> and <c>auto</c> tokens; set or remove an ACL of a wilco account or token, with the only
///     role-path pairs of <see cref="PbsIdentityRules.Allowed" />. Never another account (root, the team, the creation account itself), never
///     a password, never a group: this token carries Permissions.Modify, wilco bounds it here.
/// </summary>
internal static class PbsProvisionnementPaths
{
    private static readonly HashSet<string> _UserFields = new(StringComparer.Ordinal) { "userid", "comment", "enable" };
    private static readonly HashSet<string> _TokenFields = new(StringComparer.Ordinal) { "expire", "comment" };
    private static readonly HashSet<string> _AclFields = new(StringComparer.Ordinal) { "path", "role", "auth-id", "propagate", "delete" };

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
        if (parties.Length == 2 && !(lecture && segments.Count == 2 && segments[1] == "users" && parties[1] == "include_tokens=1"))
            return false;
        var champs = form?.Where(kv => kv.Value is not null).ToDictionary(kv => kv.Key, kv => kv.Value!, StringComparer.Ordinal) ?? [];

        if (segments[1] == "acl")
            return segments.Count == 2 && (lecture || (method == HttpMethod.Put && AclPermise(champs)));
        if (segments[1] != "users" || segments.Count > 5)
            return false;
        if (segments.Count >= 3 && !PbsIdentityRules.IsManaged(segments[2]))
            return false;
        return segments.Count switch
        {
            2 => lecture || (method == HttpMethod.Post && champs.Keys.All(_UserFields.Contains) && PbsIdentityRules.IsManaged(champs.GetValueOrDefault("userid"))),
            3 => method == HttpMethod.Delete || (method == HttpMethod.Put && champs.Count == 1 && champs.GetValueOrDefault("enable") == "1"),
            4 => lecture && segments[3] == "token",
            5 => segments[3] == "token" && ProxmoxIdentityRules.TokenNames.Contains(segments[4], StringComparer.Ordinal)
                                        && (method == HttpMethod.Delete || (method == HttpMethod.Post && champs.Keys.All(_TokenFields.Contains))),
            _ => false
        };
    }

    private static bool AclPermise(Dictionary<string, string> champs) =>
        champs.Keys.All(_AclFields.Contains)
        && PbsIdentityRules.IsManagedAuthId(champs.GetValueOrDefault("auth-id"))
        && PbsIdentityRules.Allowed(champs.GetValueOrDefault("role"), champs.GetValueOrDefault("path"))
        && champs.GetValueOrDefault("propagate") is null or "0" or "1"
        && champs.GetValueOrDefault("delete") is null or "1";
}

/// <summary>Transport of the PBS creation token: every request outside <see cref="PbsProvisionnementPaths" /> is refused before sending.</summary>
internal sealed class TransportProvisionnementPbs(IProxmoxTransport http) : IProxmoxTransport
{
    public Task<JsonElement> SendAsync(HttpMethod method, string path, IEnumerable<KeyValuePair<string, string?>>? form, Func<HttpContent>? body,
        TimeSpan timeout, CancellationToken ct)
    {
        var champs = form?.ToList();
        return body is null && PbsProvisionnementPaths.Autorise(method, path, champs)
            ? http.SendAsync(method, path, champs, null, timeout, ct)
            : throw new InvalidOperationException($"Le jeton de création PBS n'a pas le droit de faire {method} {path.Split('?', 2)[0]}.");
    }

    public Task<ProxmoxDownload> DownloadAsync(string path, IReadOnlyDictionary<string, string?>? query, TimeSpan timeout, CancellationToken ct) =>
        throw new InvalidOperationException("Le jeton de création PBS ne télécharge rien.");

    public Task<IReadOnlyList<EntryPointProbe>> ProbeEntryPointsAsync(TimeSpan timeout, CancellationToken ct) => http.ProbeEntryPointsAsync(timeout, ct);
}
