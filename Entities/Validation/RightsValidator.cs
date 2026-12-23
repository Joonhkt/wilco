using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Entities.Validation;

/// <summary>
///     Rules of accounts, groups, roles and assignments, shared by the UI and the API (which always revalidates). Passwords follow
///     <see cref="PasswordPolicy" />.
/// </summary>
public static partial class RightsValidator
{
    public static string? Login(string? value) =>
        value is not null && LoginRegex().IsMatch(value) ? null : Messages.Validation_Login;

    public static string? DisplayName(string? value) =>
        value is { Length: >= 2 and <= 100 } && value.Trim().Length == value.Length ? HiddenCharacters.NameError(value) : Messages.Validation_DisplayName;

    public static string? Email(string? value) =>
        string.IsNullOrEmpty(value) || (value.Length <= 200 && EmailRegex().IsMatch(value)) ? null : Messages.Validation_Email;

    public static string? GroupName(string? value) =>
        value is { Length: >= 2 and <= 60 } && value.Trim().Length == value.Length ? HiddenCharacters.NameError(value) : Messages.Validation_GroupName;

    public static string? EntraGroupId(string? value) =>
        string.IsNullOrEmpty(value) || Guid.TryParse(value, out _) ? null : Messages.Validation_EntraGroupId;

    public static string? User(UserUpsertRequest request) =>
        Login(request.Login) ?? DisplayName(request.DisplayName) ?? Email(request.Email);

    /// <summary>Break-glass account (Settings › Security): username and name, like an account of the Permissions page.</summary>
    public static string? BreakGlass(BreakGlassRequest request) =>
        Login(request.Login) ?? DisplayName(request.DisplayName);

    /// <summary>"My account": the person corrects their displayed name and e-mail, same rules as on the Permissions page.</summary>
    public static string? Account(MyAccountUpdateRequest request) =>
        DisplayName(request.DisplayName) ?? Email(request.Email);

    public static string? Group(GroupUpsertRequest request) =>
        GroupName(request.Name) ?? (request.Description.Length > 500 ? Messages.Validation_Description : null) ?? EntraGroupId(request.EntraGroupId);

    /// <summary>Maximum length of the label of a scope (database column).</summary>
    public const int ScopeLabelMaxLength = 200;

    /// <summary>
    ///     Chosen role (its existence is checked by the API); Blocked on "all"; never an old direct scope (<see cref="IsLegacyScope" />);
    ///     a client or group scope has an identifier; if the features of the role are known (<paramref name="roleFunctions" />), the role
    ///     gives at least one feature on this scope (Développeur: all or the lab).
    /// </summary>
    public static string? Assignment(AssignmentRequest request, IReadOnlyCollection<string>? roleFunctions = null, string? roleName = null)
    {
        if (string.IsNullOrWhiteSpace(request.Profile) || request.Profile.Length > 40)
            return Messages.Roles_Validation_Role;
        if (string.IsNullOrWhiteSpace(request.PrincipalId))
            return Messages.Validation_Principal;
        if (request.Profile == Profiles.AdminInfra && !Profiles.AllowsScope(request.Profile, request.ScopeType))
            return Messages.Validation_AdminScope;
        if (request.Profile == Profiles.Bloque)
            return request.ScopeType == ScopeType.All ? null : Messages.Validation_BlockedScope;
        // Direct rights (datacenter, pool, VM) refused: a right goes on "all" or an object group.
        if (IsLegacyScope(request.ScopeType))
            return Messages.Roles_Validation_LegacyScope;
        if (request.ScopeType is ScopeType.Client or ScopeType.Group && string.IsNullOrWhiteSpace(request.ScopeId))
            return Messages.Validation_ScopeId;
        if (request.ScopeId is { Length: > 100 })
            return Messages.Validation_ScopeId;
        if (request.ScopeLabel is { Length: > ScopeLabelMaxLength })
            return string.Format(CultureInfo.CurrentCulture, Messages.Validation_ScopeLabel, ScopeLabelMaxLength);

        var functions = roleFunctions ?? (FunctionCatalog.BuiltIn(request.Profile) is { } builtIn ? builtIn.Functions : null);
        if (functions is null || request.Profile == Profiles.AdminInfra)
            return null;
        var scopes = FunctionCatalog.ScopesOf(functions);
        var fitting = scopes.Where(s => !IsLegacyScope(s)).ToList();
        return scopes.Contains(request.ScopeType)
            ? null
            : string.Format(CultureInfo.CurrentCulture, Messages.Roles_Validation_Scope, roleName ?? request.Profile,
                fitting.Count == 0 ? Messages.Roles_Validation_Scope_OtherRole : string.Join(Messages.Roles_Validation_Scope_Or, fitting.Select(ScopeTypeLabel)));
    }

    /// <summary>
    ///     Old direct scope (datacenter, pool, VM): no longer given (API, group link, import), only read on
    ///     the earlier rights.
    /// </summary>
    public static bool IsLegacyScope(ScopeType scope) => scope is ScopeType.Datacenter or ScopeType.Pool or ScopeType.Vm;

    /// <summary>Name (2 to 60 characters), description (500 at most), at least one feature, all known.</summary>
    public static string? Role(RoleUpsertRequest request)
    {
        if (request.Name is not { Length: >= 2 and <= 60 } || request.Name.Trim().Length != request.Name.Length)
            return Messages.Roles_Validation_Name;
        if (HiddenCharacters.NameError(request.Name) is { } hidden)
            return hidden;
        if (request.Description.Length > 500)
            return Messages.Validation_Description;
        if (request.Functions.Count == 0)
            return Messages.Roles_Validation_NoFunction;
        return request.Functions.FirstOrDefault(f => !FunctionCatalog.IsKnown(f)) is { } unknown
            ? string.Format(CultureInfo.CurrentCulture, Messages.Roles_Validation_UnknownFunction, unknown)
            : null;
    }

    /// <summary>"a datacenter", "a pool"… (validation messages).</summary>
    public static string ScopeTypeLabel(ScopeType scope) => scope switch
    {
        ScopeType.All => Messages.Roles_ScopeType_All,
        ScopeType.Datacenter => Messages.Roles_ScopeType_Datacenter,
        ScopeType.Pool => Messages.Roles_ScopeType_Pool,
        ScopeType.Vm => Messages.Roles_ScopeType_Vm,
        ScopeType.Client => Messages.Roles_ScopeType_Client,
        ScopeType.Labo => Messages.Roles_ScopeType_Labo,
        ScopeType.Group => Messages.Roles_ScopeType_Group,
        _ => scope.ToString()
    };

    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{1,49}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex LoginRegex();

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex EmailRegex();
}
