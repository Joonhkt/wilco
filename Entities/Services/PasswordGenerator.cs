using System.Security.Cryptography;
using Entities.Validation;

namespace Entities.Services;

/// <summary>
///     Generated passwords, same recipe as those of the lab clones: cryptographic draw (<see cref="RandomNumberGenerator" />) in an
///     alphabet without ambiguous characters (no 0/O, no 1/l/I), with at least one uppercase, one lowercase, one digit and one symbol.
/// </summary>
public static class PasswordGenerator
{
    public const int DefaultLength = 16;
    public const string Upper = "ABCDEFGHJKLMNPQRSTUVWXYZ";
    public const string Lower = "abcdefghijkmnpqrstuvwxyz";
    public const string Digits = "23456789";
    public const string Symbols = "-_.!+=";
    public const string Alphabet = Upper + Lower + Digits + Symbols;

    /// <summary>Random password of <paramref name="length" /> characters (at least 4: one of each type).</summary>
    public static string Generate(int length = DefaultLength)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(length, 4);
        var chars = new char[length];
        chars[0] = Upper[RandomNumberGenerator.GetInt32(Upper.Length)];
        chars[1] = Lower[RandomNumberGenerator.GetInt32(Lower.Length)];
        chars[2] = Digits[RandomNumberGenerator.GetInt32(Digits.Length)];
        chars[3] = Symbols[RandomNumberGenerator.GetInt32(Symbols.Length)];
        RandomNumberGenerator.GetItems(Alphabet.AsSpan(), chars.AsSpan(4));
        RandomNumberGenerator.Shuffle(chars.AsSpan());
        return new string(chars);
    }

    /// <summary>
    ///     Temporary password of an account (creation, reset): compliant with the policy, hence without the account's login
    ///     (a draw that would contain it by chance is redone).
    /// </summary>
    public static string Temporary(string login)
    {
        string password;
        do
        {
            password = Generate();
        } while (PasswordPolicy.Validate(password, login) is not null);

        return password;
    }
}
