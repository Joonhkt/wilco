using System.Collections.Immutable;

namespace Entities.Services;

/// <summary>Item of <c>GET /access/users?full=1</c>.</summary>
public sealed record PveUser
{
    public string UserId { get; init; } = "";
    public string? Comment { get; init; }
    public IReadOnlyList<PveUserToken> Tokens { get; init; } = [];
}

public sealed record PveUserToken(string TokenId);

/// <summary>A task: its account or token, and when it ended (now, while it runs).</summary>
public sealed record ProxmoxAct(string By, DateTimeOffset At);

/// <summary>
///     Tasks of another {app} on a Proxmox: which accounts are those of a {app}, and what they did last. An account with a name of its own, chosen by
///     hand, is not recognised.
/// </summary>
public static class OtherWilcoRules
{
    /// <summary>
    ///     Whose tasks count: the accounts and tokens of a {app}, and the token just typed, which this one has never used. "@wilco" is a whole realm.
    ///     <paramref name="names" />: those that a {app} may have, as shown and as it writes them in an account.
    /// </summary>
    public static IReadOnlySet<string> Watched(IEnumerable<PveUser> users, string typed, IReadOnlyCollection<string> names)
    {
        bool IsName(string name) => names.Any(n => TokenCommands.IsAppRole(name, n));
        // Comment that {app} gives to its account, whatever its own name; or the name alone, as the old commands wrote it.
        bool IsMark(string comment) => comment.EndsWith(TokenCommands.PveUserTag, StringComparison.Ordinal) || names.Contains(comment);
        IEnumerable<string> Of(PveUser user)
        {
            var at = user.UserId.LastIndexOf('@');
            var (login, realm) = at < 0 ? ("", "") : (user.UserId[..at], user.UserId[(at + 1)..]);
            if (realm == IdentityPrep.Realm)
                return ["@" + IdentityPrep.Realm];
            if (IsName(login) || user.UserId == IdentityPrep.ProvisioningUser || IsMark(user.Comment?.Trim() ?? ""))
                return [user.UserId];
            return user.Tokens.Where(t => IsName(t.TokenId)).Select(t => $"{user.UserId}!{t.TokenId}");
        }

        return users.SelectMany(Of).Append(typed).ToImmutableSortedSet(StringComparer.Ordinal);
    }

    /// <summary><paramref name="user" /> of a task: "account@realm", or "account@realm!token".</summary>
    public static bool IsBy(string user, string watched)
    {
        var account = user.Split('!')[0];
        return user == watched || account == watched || (watched.StartsWith('@') && account.EndsWith(watched, StringComparison.Ordinal));
    }

    public static ProxmoxAct? LastAct(IEnumerable<(string User, long? EndTime)> tasks, DateTimeOffset now) =>
        tasks.Select(t => new ProxmoxAct(t.User, t.EndTime is { } end ? DateTimeOffset.FromUnixTimeSeconds(end) : now)).MaxBy(a => a.At);
}
