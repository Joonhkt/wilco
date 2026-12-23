using System.Text.RegularExpressions;

namespace Entities.Services;

/// <summary>
///     Small French grammar rules for assembled texts (toasts, task banner): "de eval-test-1" becomes "d'eval-test-1" (elision before a
///     vowel; not before "h" or "y", which are ambiguous).
/// </summary>
public static partial class FrenchText
{
    /// <summary>Elision of "de" before a word starting with a vowel: "Création de eval-x" → "Création d'eval-x".</summary>
    public static string Elide(string? text) => string.IsNullOrEmpty(text) ? text ?? "" : OfVowelRegex().Replace(text, "$1'");

    /// <summary>"de X" or "d'X" depending on the first letter of <paramref name="name" />.</summary>
    public static string Of(string name) => Elide($"de {name}");

    [GeneratedRegex(@"(?<![\p{L}\p{N}'’-])([Dd])e (?=[aeiouAEIOUàâäéèêëîïôöûüÀÂÄÉÈÊËÎÏÔÖÛÜ])")]
    private static partial Regex OfVowelRegex();
}
