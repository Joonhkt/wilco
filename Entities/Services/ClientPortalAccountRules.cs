using System.Globalization;
using System.Text;

namespace Entities.Services;

/// <summary>Client record as seen by the client directory group pass: code, name, and whether its environment is destroyed.</summary>
public sealed record ClientPortalClient(string Code, string Name, bool Destroyed);

/// <summary>
///     "client-&lt;name&gt;" group maintained by wilco for a client: object identifier (the key of the link), name set, the client's account if
///     there is one.
/// </summary>
public sealed record ClientPortalGroup(string Code, string GroupId, string GroupName, string? AccountId);

/// <summary>What the pass does: create a client's group, rename it (client renamed), or remove it (client deleted or destroyed).</summary>
public enum ClientPortalSyncKind
{
    Create,
    Rename,
    Remove,
}

/// <summary>One action of the pass: target client, expected group name, and the group already there (null for a creation).</summary>
public sealed record ClientPortalSyncStep(ClientPortalSyncKind Kind, string Code, string GroupName, ClientPortalGroup? Group);

/// <summary>
///     Pure rules of a client's portal account (one local account per client, not per person, member of the group
///     client-clientname): group name, sign-in address, group pass, refusal
///     of an account already held by another client. Access follows the group's object identifier, never its name.
/// </summary>
public static class ClientPortalAccountRules
{
    public const string GroupPrefix = "client-";

    /// <summary>Part of the name taken from the client, bounded so that "client-&lt;name&gt;" fits in Graph's mailNickname (64 characters).</summary>
    public const int SlugMax = 50;

    public const int EmailMax = 254;

    /// <summary>
    ///     Name of a client's group: "client-" then its name in lowercase without accents, each run of other characters turned into a hyphen,
    ///     limited to <see cref="SlugMax" />; a name without a letter or digit takes the client code.
    /// </summary>
    public static string GroupName(string clientName, string clientCode)
    {
        var slug = Slug(clientName);
        if (slug.Length == 0)
            slug = Slug(clientCode);
        return GroupPrefix + (slug.Length == 0 ? "sans-nom" : slug);
    }

    /// <summary>ASCII lowercase letters, digits and single hyphens, no hyphen at either end, at most <see cref="SlugMax" /> characters.</summary>
    public static string Slug(string? text)
    {
        var sb = new StringBuilder();
        foreach (var ch in (text ?? "").Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
                continue;
            var c = char.ToLowerInvariant(ch);
            if (c is >= 'a' and <= 'z' or >= '0' and <= '9')
                sb.Append(c);
            else if (sb.Length > 0 && sb[^1] != '-')
                sb.Append('-');
        }

        var slug = sb.ToString().Trim('-');
        return slug.Length <= SlugMax ? slug : slug[..SlugMax].TrimEnd('-');
    }

    /// <summary>
    ///     Sign-in address of the account (one-time code by email) in lowercase, or null if it is malformed: a single "@",
    ///     non-empty local part and domain, a dot in the domain, no space, quote, backslash or control
    ///     character, at most <see cref="EmailMax" /> characters.
    /// </summary>
    public static string? NormalizeEmail(string? email)
    {
        var e = (email ?? "").Trim().ToLowerInvariant();
        if (e.Length is 0 or > EmailMax || e.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '\'' or '"' or '\\' or '<' or '>' or ',' or ';'))
            return null;
        var at = e.IndexOf('@', StringComparison.Ordinal);
        if (at <= 0 || at != e.LastIndexOf('@') || at == e.Length - 1)
            return null;
        var domain = e[(at + 1)..];
        return domain.Contains('.', StringComparison.Ordinal) && !domain.StartsWith('.') && !domain.EndsWith('.') && !domain.Contains("..", StringComparison.Ordinal)
            ? e
            : null;
    }

    /// <summary>
    ///     Group pass: one group per active or disabled client (never for a destroyed environment), renamed when the client is,
    ///     removed when the record no longer exists or its environment is destroyed (action confirmed at deletion or destruction).
    /// </summary>
    public static IReadOnlyList<ClientPortalSyncStep> Plan(IReadOnlyList<ClientPortalClient> clients, IReadOnlyList<ClientPortalGroup> groups)
    {
        var parCode = groups.GroupBy(g => g.Code, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var vivants = clients.Where(c => !c.Destroyed).ToDictionary(c => c.Code, StringComparer.OrdinalIgnoreCase);
        var plan = new List<ClientPortalSyncStep>();
        foreach (var client in vivants.Values.OrderBy(c => c.Code, StringComparer.Ordinal))
        {
            var nom = GroupName(client.Name, client.Code);
            if (!parCode.TryGetValue(client.Code, out var groupe))
                plan.Add(new ClientPortalSyncStep(ClientPortalSyncKind.Create, client.Code, nom, null));
            else if (!string.Equals(groupe.GroupName, nom, StringComparison.Ordinal))
                plan.Add(new ClientPortalSyncStep(ClientPortalSyncKind.Rename, client.Code, nom, groupe));
        }

        plan.AddRange(groups.Where(g => !vivants.ContainsKey(g.Code)).OrderBy(g => g.Code, StringComparer.Ordinal)
            .Select(g => new ClientPortalSyncStep(ClientPortalSyncKind.Remove, g.Code, g.GroupName, g)));
        return plan;
    }

    /// <summary>
    ///     No account shared between clients: code of the other client whose group maintained by wilco already contains this account, or null.
    ///     Groups linked by hand (including partners) do not count. The account that wilco noted for a client (<paramref name="accountId" />) counts
    ///     too: the directory tells a new member late.
    /// </summary>
    public static string? OtherClient(IEnumerable<string> accountGroupIds, IReadOnlyList<ClientPortalGroup> managed, string code, string? accountId = null)
    {
        var siens = accountGroupIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return managed.Where(g => !string.Equals(g.Code, code, StringComparison.OrdinalIgnoreCase)
                                  && (siens.Contains(g.GroupId) || (accountId is not null && string.Equals(g.AccountId, accountId, StringComparison.OrdinalIgnoreCase))))
            .Select(g => g.Code).Order(StringComparer.Ordinal).FirstOrDefault();
    }

    /// <summary>An account removed from its client's group is deleted from the directory only if nothing else is attached to it (group, directory role).</summary>
    public static bool DeleteAccount(IEnumerable<string> remainingMemberships) => !remainingMemberships.Any();
}
