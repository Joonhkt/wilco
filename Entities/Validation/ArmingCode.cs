using System.Security.Cryptography;
using System.Text;

namespace Entities.Validation;

/// <summary>
///     Arming code to retype, rule shared by API + Blazor: its length (declared here only), its generation and the reading of the
///     input. The API always normalizes and rechecks what the UI sends.
/// </summary>
public static class ArmingCode
{
    /// <summary>Number of digits of the code.</summary>
    public const int Length = 4;

    /// <summary>New code of <see cref="Length" /> digits, drawn at random (cryptographic generator).</summary>
    public static string Generate() => RandomNumberGenerator.GetString("0123456789", Length);

    /// <summary>
    ///     Input brought back to ASCII digits: the top row of an AZERTY keyboard typed without Shift (<c>&amp;é"'(-è_çà</c>, and
    ///     <c>§</c> / <c>!</c> of Belgian and Mac keyboards) and digits of other scripts become their digit, spaces are
    ///     removed. Any other character is kept as is: the input is then not complete (<see cref="IsComplete" />).
    /// </summary>
    public static string Normalize(string? typed)
    {
        if (string.IsNullOrEmpty(typed))
            return "";

        var builder = new StringBuilder(typed.Length);
        foreach (var c in typed)
        {
            if (char.IsWhiteSpace(c))
                continue;
            var digit = AzertyDigit(c);
            if (digit < 0 && char.IsDigit(c))
                digit = (int)char.GetNumericValue(c);
            builder.Append(digit is >= 0 and <= 9 ? (char)('0' + digit) : c);
        }

        return builder.ToString();
    }

    /// <summary>True if the input, once normalized, counts exactly <see cref="Length" /> digits.</summary>
    public static bool IsComplete(string? typed) => Normalize(typed) is { Length: Length } code && code.All(char.IsAsciiDigit);

    private static int AzertyDigit(char c) => c switch
    {
        '&' => 1,
        'é' => 2,
        '"' => 3,
        '\'' => 4,
        '(' => 5,
        '-' or '§' => 6,
        'è' => 7,
        '_' or '!' => 8,
        'ç' => 9,
        'à' => 0,
        _ => -1
    };
}
