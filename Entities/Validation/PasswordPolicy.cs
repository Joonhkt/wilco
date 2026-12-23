using System.Globalization;
using Entities.Resources;

namespace Entities.Validation;

/// <summary>Indicative strength of a password, for the UI indicator.</summary>
public enum PasswordStrength
{
    /// <summary>Refused by the policy.</summary>
    TooWeak,

    /// <summary>Accepted, without margin (minimum length and variety).</summary>
    Fair,

    /// <summary>Accepted with margin (longer, or all four character types).</summary>
    Good,

    /// <summary>Long and varied.</summary>
    Strong
}

/// <summary>A rule of the policy, and whether the current input meets it (list displayed under the field).</summary>
/// <param name="Text">Full rule (hover, screen reader).</param>
/// <param name="Met">The current input meets it.</param>
/// <param name="Short">Short label displayed ("12 caractères"), or null: <paramref name="Text" />.</param>
public sealed record PasswordRuleCheck(string Text, bool Met, string? Short = null)
{
    /// <summary>What the rule list displays.</summary>
    public string Label => Short ?? Text;
}

/// <summary>
///     Password policy of local accounts, shared by the UI (rules displayed, indicator) and the API (which always
///     revalidates): at least <see cref="MinLength" /> characters, <see cref="MinClasses" /> types out of four (lowercase, uppercase,
///     digit, symbol), without the account username, different from the current password.
/// </summary>
public static class PasswordPolicy
{
    public const int MinLength = 12;
    public const int MaxLength = 200;
    public const int MinClasses = 3;

    /// <summary>
    ///     Below this, the username is only refused if it is the whole password: like the Active Directory complexity rule,
    ///     a 2-character username cannot forbid every combination that contains it.
    /// </summary>
    private const int MinLoginLengthForContains = 3;

    /// <summary>First breach of the policy, or null if the password is accepted.</summary>
    /// <param name="password">New password.</param>
    /// <param name="login">Account username: the password must not contain it.</param>
    /// <param name="currentPassword">Current password (change by the person): the new one must differ from it.</param>
    public static string? Validate(string? password, string? login, string? currentPassword = null)
    {
        if (string.IsNullOrEmpty(password) || password.Length < MinLength)
            return string.Format(CultureInfo.CurrentCulture, Messages.Account_Password_TooShort, MinLength);
        if (password.Length > MaxLength)
            return string.Format(CultureInfo.CurrentCulture, Messages.Account_Password_TooLong, MaxLength);
        if (ClassCount(password) < MinClasses)
            return string.Format(CultureInfo.CurrentCulture, Messages.Account_Password_Classes, MinClasses);
        if (ContainsLogin(password, login))
            return Messages.Account_Password_ContainsLogin;
        return !string.IsNullOrEmpty(currentPassword) && string.Equals(password, currentPassword, StringComparison.Ordinal)
            ? Messages.Account_Password_SameAsCurrent
            : null;
    }

    /// <summary>Character types present: lowercase, uppercase, digit, symbol (everything else, space included).</summary>
    public static int ClassCount(string? password) =>
        string.IsNullOrEmpty(password)
            ? 0
            : (password.Any(char.IsLower) ? 1 : 0) + (password.Any(char.IsUpper) ? 1 : 0) + (password.Any(char.IsDigit) ? 1 : 0)
              + (password.Any(c => !char.IsLetterOrDigit(c)) ? 1 : 0);

    /// <summary>Does the password contain the username, case-insensitive? Very short username: equality only.</summary>
    public static bool ContainsLogin(string? password, string? login)
    {
        var name = login?.Trim();
        if (string.IsNullOrEmpty(password) || string.IsNullOrEmpty(name))
            return false;
        return name.Length >= MinLoginLengthForContains
            ? password.Contains(name, StringComparison.OrdinalIgnoreCase)
            : string.Equals(password, name, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Indicative strength: refused, fair, good or strong according to length and variety beyond the minimum.</summary>
    public static PasswordStrength Strength(string? password, string? login)
    {
        if (Validate(password, login) is not null)
            return PasswordStrength.TooWeak;

        var margin = (password!.Length >= 16 ? 1 : 0) + (password.Length >= 20 ? 1 : 0) + (ClassCount(password) == 4 ? 1 : 0);
        return margin switch
        {
            0 => PasswordStrength.Fair,
            1 => PasswordStrength.Good,
            _ => PasswordStrength.Strong
        };
    }

    /// <summary>
    ///     Rules as displayed by the UI (short label, full rule on hover), with the state of each for the current
    ///     input; the "different from the current one" rule only appears when the current password is known (change by the person).
    /// </summary>
    public static IReadOnlyList<PasswordRuleCheck> Checklist(string? password, string? login, string? currentPassword = null)
    {
        var value = password ?? "";
        var rules = new List<PasswordRuleCheck>
        {
            new(string.Format(CultureInfo.CurrentCulture, Messages.Account_Rule_Length, MinLength), value.Length is >= MinLength and <= MaxLength,
                string.Format(CultureInfo.CurrentCulture, Messages.Account_Rule_Length_Short, MinLength)),
            new(string.Format(CultureInfo.CurrentCulture, Messages.Account_Rule_Classes, MinClasses), ClassCount(value) >= MinClasses,
                string.Format(CultureInfo.CurrentCulture, Messages.Account_Rule_Classes_Short, MinClasses)),
            new(Messages.Account_Rule_Login, value.Length > 0 && !ContainsLogin(value, login), Messages.Account_Rule_Login_Short)
        };
        if (currentPassword is not null)
            rules.Add(new PasswordRuleCheck(Messages.Account_Rule_Current, value.Length > 0 && !string.Equals(value, currentPassword, StringComparison.Ordinal),
                Messages.Account_Rule_Current_Short));
        return rules;
    }
}
