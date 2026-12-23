using System.Security.Cryptography;
using System.Text;

namespace Entities.Services;

/// <summary>Verdict of the API startup about the master key fingerprint stored in the database.</summary>
public enum DecisionEmpreinte
{
    /// <summary>No fingerprint in the database: that of the current key is stored.</summary>
    Enregistrer,

    /// <summary>Same key as the one that encrypted the database.</summary>
    Conforme,

    /// <summary>Other key: the database would be unreadable, the API stops.</summary>
    Differente,

    /// <summary>No key facing a database that has one: the API stops, never a new key.</summary>
    Absente
}

/// <summary>
///     Fingerprint of the master key (HMAC-SHA256 of a fixed text, the key being the HMAC key): it reveals nothing about the key and lets the API
///     refuse a key different from the one that encrypted the database ("cles" volume lost then recreated, wrong volume restored).
/// </summary>
public static class EmpreinteCleMaitre
{
    private const string Version = "v1:";
    private static readonly byte[] _Texte = Encoding.UTF8.GetBytes("cle maitre empreinte v1");

    /// <summary>"v1:&lt;hex&gt;" fingerprint of the key (base64).</summary>
    public static string Calculer(string cleBase64) =>
        Version + Convert.ToHexStringLower(HMACSHA256.HashData(Convert.FromBase64String(cleBase64.Trim()), _Texte));

    public static DecisionEmpreinte Decider(string? stockee, string? cleBase64)
    {
        if (string.IsNullOrWhiteSpace(cleBase64))
            return DecisionEmpreinte.Absente;
        if (string.IsNullOrWhiteSpace(stockee))
            return DecisionEmpreinte.Enregistrer;
        var attendue = Encoding.ASCII.GetBytes(stockee.Trim());
        var actuelle = Encoding.ASCII.GetBytes(Calculer(cleBase64));
        return CryptographicOperations.FixedTimeEquals(attendue, actuelle) ? DecisionEmpreinte.Conforme : DecisionEmpreinte.Differente;
    }
}
