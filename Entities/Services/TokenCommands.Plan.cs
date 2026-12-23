using System.Text.RegularExpressions;
using Entities.Localization;
using Entities.Resources;

namespace Entities.Services;

/// <summary>A role set by "wilco creates the token": its name, its privileges (null: built-in Proxmox role, never touched) and the ACL path.</summary>
public sealed record PveRoleGrant(string Role, string? Privileges, string Path);

/// <summary>
///     What "wilco creates the token" sets on a cluster: exactly what the wizard commands set (<see
///     cref="TokenCommands.PveScript(string, string, PveTokenAccess, string)" />).
/// </summary>
public sealed record PveTokenPlan(string UserId, string TokenName, IReadOnlyList<PveRoleGrant> Grants);

public static partial class TokenCommands
{
    /// <summary>
    ///     Plan of "wilco creates the token" ("New datacenter" wizard): same user, roles, privileges and paths as
    ///     the commands, taken from the same constants (no privilege list copied); the QEMU agent privilege follows the PVE version
    ///     read (<paramref name="pveMajor" />), like the script. User or name refused: <see cref="ArgumentException" />.
    /// </summary>
    public static PveTokenPlan PvePlan(string user, string tokenName, PveTokenAccess access, int? pveMajor, string laboPool = "labo", string? role = null,
        string? laboRole = null)
    {
        if (PveTokenError(user, tokenName) is { } error)
            throw new ArgumentException(error, nameof(user));
        role ??= PveRole;
        laboRole ??= PveLaboRole;
        if (!IsAppRole(role, PveRole) || !IsAppRole(laboRole, PveLaboRole))
            throw new ArgumentException(RoleNameError, nameof(role));
        var tokenId = PveTokenIdOf(user, tokenName);
        IReadOnlyList<PveRoleGrant> grants = access switch
        {
            PveTokenAccess.ReadOnly => [new PveRoleGrant(PveAuditorRole, null, "/")],
            PveTokenAccess.Manage => [new PveRoleGrant(role, PveRolePrivilegesFor(pveMajor), "/")],
            _ => [new PveRoleGrant(role, PveRolePrivilegesFor(pveMajor), "/"), new PveRoleGrant(laboRole, PveLaboRolePrivileges, "/pool/" + laboPool)]
        };
        return new PveTokenPlan(UserOf(tokenId), TokenNameOf(tokenId), grants);
    }

    /// <summary>
    ///     Existing role reused only if it has exactly the wanted privileges ("a,b,c" lists, free order): one more privilege would go
    ///     to the token, one less would require widening someone else's role; never completed.
    /// </summary>
    public static bool SamePrivileges(string wanted, string? actual) =>
        PrivilegeSet(wanted).SetEquals(PrivilegeSet(actual));

    private static HashSet<string> PrivilegeSet(string? privileges) =>
        (privileges ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);

    /// <summary>Role name of {app}: the role of the commands ("Wilco", "WilcoLabo") or a suggested free name ("Wilco-2" … "Wilco-9").</summary>
    public static bool IsAppRole(string? role, string baseRole) =>
        role is not null && (role == baseRole || (role.Length == baseRole.Length + 2 && role.StartsWith(baseRole + "-", StringComparison.Ordinal)
                                                  && role[^1] is >= '2' and <= '9'));

    /// <summary>Free name for a token already taken: "wilco" → "wilco-2", then "-3"… (null if everything is taken up to "-9").</summary>
    public static string? FreeTokenName(string tokenName, IReadOnlyCollection<string> taken)
    {
        var bare = SuffixPattern().Replace(tokenName, "");
        for (var i = 2; i <= 9; i++)
            if (!taken.Contains($"{bare}-{i}"))
                return $"{bare}-{i}";
        return null;
    }

    /// <summary>Refusal of a role name: those of the commands or a suggested free name ("Wilco-2").</summary>
    public static string RoleNameError => string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.TokenBootstrap_RoleName, PveRole, PveLaboRole);

    /// <summary>Mark of {app} in the comment of the user it creates: "wilco jeton-auto".</summary>
    public const string PveUserTag = "jeton-auto";

    /// <summary>
    ///     Comment set on the user of the token, by "wilco creates the token" as by the manual commands (the only case where an
    ///     existing user is reused).
    /// </summary>
    public static string PveUserComment => $"{AppIdentity.Name} {PveUserTag}";

    /// <summary>
    ///     Existing user reused only if it carries the mark of {app} (<see cref="PveUserComment" />), or the "wilco"
    ///     comment alone that the old manual commands wrote: another one may have permissions elsewhere, which a token with
    ///     <c>privsep=0</c> would inherit.
    /// </summary>
    public static bool PveUserCreatedByApp(string? comment) =>
        comment?.Trim() is { } text && (string.Equals(text, PveUserComment, StringComparison.Ordinal) || string.Equals(text, AppIdentity.Name, StringComparison.Ordinal));

    /// <summary>Free user in the same realm: "wilco@pve" → "wilco-2@pve", then "-3"… (null if everything is taken up to "-9").</summary>
    public static string? FreePveUser(string userId, IReadOnlyCollection<string> taken)
    {
        var at = userId.LastIndexOf('@');
        if (at <= 0)
            return null;
        var realm = userId[at..];
        var names = taken.Where(u => u.EndsWith(realm, StringComparison.Ordinal)).Select(u => u[..^realm.Length]).ToHashSet(StringComparer.Ordinal);
        return FreeTokenName(userId[..at], names) is { } free ? free + realm : null;
    }

    [GeneratedRegex(@"-\d\z")]
    private static partial Regex SuffixPattern();
}
