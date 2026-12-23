using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Validation;

namespace Entities.Services;

/// <summary>
///     Pure core of the break-glass account: local account set in Settings › Security, which always keeps Infra admin
///     on everything (its assignments and the Blocked role do not count), with a strong password drawn by the API, and the last of which cannot
///     be deleted.
/// </summary>
public static class BreakGlassRules
{
    /// <summary>Mention added to the audit detail of an admin action performed from a break-glass session.</summary>
    public const string AuditMark = "en session de secours";

    /// <summary>Length of the generated password: well beyond the policy (12), for an account kept in a vault.</summary>
    public const int PasswordLength = 24;

    /// <summary>Strong password, compliant with the policy (without the identifier).</summary>
    public static string NewPassword(string login)
    {
        string password;
        do
        {
            password = PasswordGenerator.Generate(PasswordLength);
        } while (PasswordPolicy.Validate(password, login) is not null);

        return password;
    }

    /// <summary>Rights of the break-glass account: Infra admin on everything, whatever it was given or had removed (Blocked included).</summary>
    public static IReadOnlyList<AssignmentDto> Assignments(string principalId) =>
        [new() { PrincipalType = PrincipalType.User, PrincipalId = principalId, Profile = Profiles.AdminInfra, ScopeType = ScopeType.All }];

    /// <summary>Refusal to delete: the last break-glass account stays (at least one is needed); null: allowed.</summary>
    public static string? DeleteRefusal(int breakGlassCount) => breakGlassCount <= 1 ? Messages.BreakGlass_Error_Last : null;
}
