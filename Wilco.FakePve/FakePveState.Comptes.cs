using System.Collections.Concurrent;

namespace Wilco.FakePve;

/// <summary>
///     Accounts of the fake Proxmox (Health "Disable the accounts"): PUT /access/users/{userid} (<c>enable</c> 0/1, unknown account:
///     500 "no such user") and GET /nodes/{node}/syslog (<c>{ n, t }</c> lines of pvedaemon; with <c>until</c>, an older line).
/// </summary>
public sealed partial class FakePveState
{
    private readonly ConcurrentDictionary<string, bool> _DisabledUsers = new(StringComparer.Ordinal);

    /// <summary>Tests: accounts added to those of the fake cluster.</summary>
    internal List<Dictionary<string, object?>> OtherUsers { get; } = [];

    /// <summary>GET /access/users: the accounts of the fake cluster, those disabled by PUT with <c>enable=0</c>.</summary>
    internal List<Dictionary<string, object?>> AccessUsersNow()
    {
        var users = AccessUsers();
        users.AddRange(AccessWilcoUsers());
        users.AddRange(OtherUsers);
        foreach (var user in users)
        {
            // What Proxmox answers for an account without a token.
            user.TryAdd("tokens", null);
            if (user["userid"] is string id && _DisabledUsers.TryGetValue(id, out var disabled))
                user["enable"] = disabled ? 0 : 1;
        }

        return users;
    }

    /// <summary>PUT /access/users/{userid}: only <c>enable</c> is kept.</summary>
    internal IResult UpdateUser(string userid, IReadOnlyDictionary<string, string>? form)
    {
        if (IsWilcoUser(userid))
            return UpdateWilcoUser(userid, form);
        if (!AccessUsers().Any(u => Equals(u["userid"], userid)))
            throw new FakePveException(500, $"no such user ('{userid}')");
        if (form is not null && form.TryGetValue("enable", out var enable))
            _DisabledUsers[userid] = enable == "0";
        return FakePveApp.Data(null);
    }

    /// <summary>GET /nodes/{node}/syslog (pvedaemon service): root@pam and admin@pve logins; with <c>until</c>, the daemon startup.</summary>
    internal static List<Dictionary<string, object?>> Syslog(string node, string? until) =>
        until is not null
            ? [new() { ["n"] = 1, ["t"] = $"Jun 02 07:58:11 {node} pvedaemon[1105]: starting server" }]
            :
            [
                new() { ["n"] = 1, ["t"] = $"Oct 30 08:12:01 {node} pvedaemon[1208]: <root@pam> successful auth for user 'root@pam'" },
                new() { ["n"] = 2, ["t"] = $"Oct 30 09:40:27 {node} pvedaemon[1209]: <root@pam> successful auth for user 'admin@pve'" }
            ];
}
