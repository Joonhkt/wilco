using System.Globalization;
using System.Text.Json;
using Entities.Services;
using Wilco.Connecteur.Proxmox;

namespace Wilco.Connecteur.Identite;

/// <summary>The provisioning actions on the accounts of a datacenter (real format of Proxmox VE 9), behind the provisioning token.</summary>
internal interface IProxmoxAccess
{
    Task<IReadOnlyList<ProxmoxActualUser>> ListUsersAsync(CancellationToken ct);

    Task<IReadOnlyList<ProxmoxActualGroup>> ListGroupsAsync(CancellationToken ct);

    /// <summary>Creates the user; <paramref name="group" /> null: member of no group (a client's account).</summary>
    Task CreateUserAsync(string userId, string? group, string comment, CancellationToken ct);

    /// <summary>Creates the token (<c>privsep=0</c>, with an end) and returns its secret, which Proxmox only shows once.</summary>
    Task<string> CreateTokenAsync(string userId, string tokenName, long expire, CancellationToken ct);

    Task DeleteTokenAsync(string userId, string tokenName, CancellationToken ct);

    Task DeleteUserAsync(string userId, CancellationToken ct);

    Task SetGroupAsync(string userId, string group, CancellationToken ct);

    Task EnableUserAsync(string userId, CancellationToken ct);

    /// <summary>Cluster ACLs and privileges of each role (check of the client accounts).</summary>
    Task<ProxmoxAclSnapshot> ListAclAsync(CancellationToken ct);

    /// <summary>
    ///     Sets (or removes, <paramref name="delete" />) the role <paramref name="role" /> for the user on <paramref name="path" />, propagated
    ///     per <see cref="ProxmoxIdentityRules.AclPropagate" />: only what <see cref="ProvisionnementPaths" /> allows.
    /// </summary>
    Task SetAclAsync(string path, string userId, string role, bool delete, CancellationToken ct);
}

/// <summary>
///     <see cref="IProxmoxAccess" /> over a transport (in practice <see cref="TransportProvisionnement" />). Reads the users of the "wilco"
///     realm with their tokens (<c>access/users?full=1</c>), the groups with their members and the privileges of their ACL.
/// </summary>
internal sealed class ProxmoxAccess(IProxmoxTransport http, TimeSpan timeout) : IProxmoxAccess
{
    public async Task<IReadOnlyList<ProxmoxActualUser>> ListUsersAsync(CancellationToken ct)
    {
        var data = await GetAsync("access/users?full=1", ct);
        var users = new List<ProxmoxActualUser>();
        foreach (var item in Items(data))
        {
            var id = JsonRead.Str(item, "userid");
            if (id is null || !id.EndsWith("@" + ProxmoxIdentityRules.Realm, StringComparison.Ordinal))
                continue;
            var tokens = item.TryGetProperty("tokens", out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray().Select(t => new ProxmoxActualToken(JsonRead.Str(t, "tokenid") ?? "", Number(t, "expire"))).Where(t => t.Name.Length > 0).ToList()
                : [];
            users.Add(new ProxmoxActualUser(id, JsonRead.Str(item, "comment"), Number(item, "enable", 1) != 0, Split(JsonRead.Str(item, "groups")), tokens));
        }

        return users;
    }

    public async Task<IReadOnlyList<ProxmoxActualGroup>> ListGroupsAsync(CancellationToken ct)
    {
        var groups = Items(await GetAsync("access/groups", ct)).ToList();
        var acl = Items(await GetAsync("access/acl", ct)).ToList();
        var roles = Items(await GetAsync("access/roles", ct)).Select(r => (Id: JsonRead.Str(r, "roleid") ?? "", Privs: Split(JsonRead.Str(r, "privs")))).ToList();
        var result = new List<ProxmoxActualGroup>();
        foreach (var group in groups)
        {
            var name = JsonRead.Str(group, "groupid");
            if (name is null)
                continue;
            // Members: the "users" field of the listing; if absent, the group detail ("members").
            var members = group.TryGetProperty("users", out _)
                ? Split(JsonRead.Str(group, "users"))
                : await MembersAsync(name, ct);
            // The roles of the group's ACL (all paths), expanded into privileges; the name of a forbidden role (Administrator) counts too.
            var granted = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in acl.Where(a => JsonRead.Str(a, "type") == "group" && JsonRead.Str(a, "ugid") == name))
            {
                var role = JsonRead.Str(entry, "roleid") ?? "";
                granted.Add(role);
                foreach (var privilege in roles.FirstOrDefault(r => r.Id == role).Privs ?? [])
                    granted.Add(privilege);
            }

            result.Add(new ProxmoxActualGroup(name, members, granted));
        }

        return result;
    }

    public Task CreateUserAsync(string userId, string? group, string comment, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, "access/users", group is null
            ? [new("userid", userId), new("comment", comment), new("enable", "1")]
            : [new("userid", userId), new("groups", group), new("comment", comment), new("enable", "1")], ct);

    public async Task<ProxmoxAclSnapshot> ListAclAsync(CancellationToken ct)
    {
        var entries = Items(await GetAsync("access/acl", ct)).Select(a => new ProxmoxAclEntry(JsonRead.Str(a, "path") ?? "", JsonRead.Str(a, "type") ?? "",
            JsonRead.Str(a, "ugid") ?? "", JsonRead.Str(a, "roleid") ?? "")).ToList();
        var roles = new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.Ordinal);
        foreach (var role in Items(await GetAsync("access/roles", ct)))
            if (JsonRead.Str(role, "roleid") is { Length: > 0 } id)
                roles[id] = Split(JsonRead.Str(role, "privs"));
        return new ProxmoxAclSnapshot(entries, roles);
    }

    public Task SetAclAsync(string path, string userId, string role, bool delete, CancellationToken ct) =>
        SendAsync(HttpMethod.Put, "access/acl", delete
            ? [new("path", path), new("users", userId), new("roles", role), new("delete", "1")]
            : [new("path", path), new("users", userId), new("roles", role), new("propagate", ProxmoxIdentityRules.AclPropagate(path))], ct);

    public async Task<string> CreateTokenAsync(string userId, string tokenName, long expire, CancellationToken ct)
    {
        var data = HttpProxmoxTransport.DataOf(await http.SendAsync(HttpMethod.Post, TokenPath(userId, tokenName),
            [new("privsep", "0"), new("expire", expire.ToString(CultureInfo.InvariantCulture))], null, timeout, ct));
        return JsonRead.Str(data, "value") is { Length: > 0 } secret ? secret : throw new InvalidOperationException("Proxmox n'a pas rendu le secret du jeton.");
    }

    public Task DeleteTokenAsync(string userId, string tokenName, CancellationToken ct) => SendAsync(HttpMethod.Delete, TokenPath(userId, tokenName), null, ct);

    public Task DeleteUserAsync(string userId, CancellationToken ct) => SendAsync(HttpMethod.Delete, UserPath(userId), null, ct);

    public Task SetGroupAsync(string userId, string group, CancellationToken ct) => SendAsync(HttpMethod.Put, UserPath(userId), [new("groups", group)], ct);

    public Task EnableUserAsync(string userId, CancellationToken ct) => SendAsync(HttpMethod.Put, UserPath(userId), [new("enable", "1")], ct);

    private static string UserPath(string userId) => "access/users/" + Uri.EscapeDataString(userId);

    private static string TokenPath(string userId, string tokenName) => UserPath(userId) + "/token/" + Uri.EscapeDataString(tokenName);

    private async Task<List<string>> MembersAsync(string group, CancellationToken ct)
    {
        var detail = await GetAsync("access/groups/" + Uri.EscapeDataString(group), ct);
        return detail.ValueKind == JsonValueKind.Object && detail.TryGetProperty("members", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Select(m => m.GetString() ?? "").Where(m => m.Length > 0).ToList()
            : [];
    }

    private async Task<JsonElement> GetAsync(string path, CancellationToken ct) =>
        HttpProxmoxTransport.DataOf(await http.SendAsync(HttpMethod.Get, path, null, null, timeout, ct));

    private async Task SendAsync(HttpMethod method, string path, IEnumerable<KeyValuePair<string, string?>>? form, CancellationToken ct) =>
        _ = await http.SendAsync(method, path, form, null, timeout, ct);

    private static IEnumerable<JsonElement> Items(JsonElement data) => data.ValueKind == JsonValueKind.Array ? data.EnumerateArray() : [];

    // Proxmox returns integers sometimes as numbers, sometimes as strings.
    private static long Number(JsonElement item, string name, long fallback = 0)
    {
        if (!item.TryGetProperty(name, out var value))
            return fallback;
        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt64(out var n) => n,
            JsonValueKind.String when long.TryParse(value.GetString(), CultureInfo.InvariantCulture, out var n) => n,
            _ => fallback
        };
    }

    private static List<string> Split(string? list) => (list ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
}
