using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Ceiling of "Permissions and accounts": you only give what you have. A role is granted (to a person, a group, a linked directory group, on
///     an object group) only if the caller holds each of its functions on that scope or on a scope containing it; a role is only created or
///     modified with functions the caller holds; a right is only removed or changed if the caller could have granted it. Infra admin (all
///     functions on "all") has no ceiling.
/// </summary>
public static class GrantCeilingRules
{
    /// <summary>Functions named in a refusal; the following ones are counted ("+12").</summary>
    public const int NamedInRefusal = 3;

    /// <summary>Does the caller hold all functions on "all" (Infra admin)? They then have no ceiling.</summary>
    public static bool IsFullAdmin(IReadOnlyCollection<AccessGrant> caller)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var global = caller.Where(g => g.ScopeType == ScopeType.All).Select(g => g.Capability).ToHashSet(StringComparer.Ordinal);
        return Capabilities.All.Where(c => FunctionCatalog.ValidOn(c, ScopeType.All)).All(global.Contains);
    }

    /// <summary>
    ///     Functions of <paramref name="wanted" /> (rights given, removed or changed) that the caller does not hold on the same scope or on a
    ///     scope containing it, in catalog order; empty: allowed.
    /// </summary>
    public static IReadOnlyList<string> Missing(IReadOnlyCollection<AccessGrant> caller, IEnumerable<AccessGrant> wanted)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        return IsFullAdmin(caller)
            ? []
            : Ordered(wanted.Where(w => !AccessRules.Allows(caller, w.Capability, w.ScopeType, w.ScopeId, AccessRules.DatacenterOf(w.ScopeType, w.ScopeId)))
                .Select(w => w.Capability));
    }

    /// <summary>Functions of a role (and those they imply) that the caller holds nowhere: role created, modified, restored or deleted.</summary>
    public static IReadOnlyList<string> MissingFunctions(IReadOnlyCollection<AccessGrant> caller, IEnumerable<string> functions)
    {
        ArgumentNullException.ThrowIfNull(functions);
        if (IsFullAdmin(caller))
            return [];
        var held = caller.Select(g => g.Capability).ToHashSet(StringComparer.Ordinal);
        return Ordered(FunctionCatalog.Expand(functions).Where(f => !held.Contains(f)));
    }

    /// <summary>Functions of a role to check: Infra admin always has all functions, any other role its own.</summary>
    public static IReadOnlyList<string> RoleFunctions(string roleId, IReadOnlyList<string> functions) =>
        roleId == Profiles.AdminInfra ? Capabilities.All : functions;

    /// <summary>
    ///     Reason why the caller cannot grant this role (Permissions screen: role greyed out, reason in a tooltip); null if they can on at
    ///     least one scope.
    /// </summary>
    public static string? Reason(IReadOnlyCollection<AccessGrant>? caller, string roleId, IReadOnlyList<string> functions) =>
        caller is null ? null : Refusal(MissingFunctions(caller, RoleFunctions(roleId, functions)));

    /// <summary>Role offered in a list of the Permissions screen: greyed out, with the reason in a tooltip, if the caller cannot grant it.</summary>
    public static SelectOption<string> RoleOption(IReadOnlyCollection<AccessGrant>? caller, RoleDto role)
    {
        ArgumentNullException.ThrowIfNull(role);
        return Reason(caller, role.Id, role.Functions) is { } reason
            ? new SelectOption<string>(role.Id, role.Name) { Disabled = true, Title = reason }
            : new SelectOption<string>(role.Id, role.Name);
    }

    /// <summary>Refusal to display: "You cannot give a right you do not have: Arming."; null if nothing is missing.</summary>
    public static string? Refusal(IReadOnlyList<string> missing) => missing.Count == 0 ? null : Format(Messages.Rights_Error_CeilingGive, missing);

    /// <summary>Refusal of a removal or a change: "You cannot remove or change a right you do not have: Arming.".</summary>
    public static string? ChangeRefusal(IReadOnlyList<string> missing) => missing.Count == 0 ? null : Format(Messages.Rights_Error_CeilingChange, missing);

    /// <summary>Missing functions in plain text: the first three by name, the following ones counted.</summary>
    public static string Labels(IReadOnlyList<string> missing)
    {
        ArgumentNullException.ThrowIfNull(missing);
        var named = string.Join(", ", missing.Take(NamedInRefusal).Select(f => FunctionCatalog.Find(f)?.Label ?? f));
        return missing.Count > NamedInRefusal ? $"{named} +{missing.Count - NamedInRefusal}" : named;
    }

    private static string Format(string message, IReadOnlyList<string> missing) => string.Format(CultureInfo.CurrentCulture, message, Labels(missing));

    private static IReadOnlyList<string> Ordered(IEnumerable<string> functions) =>
        [.. functions.Distinct(StringComparer.Ordinal).OrderBy(FunctionCatalog.Rank)];
}
