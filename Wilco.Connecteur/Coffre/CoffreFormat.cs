using System.Security.Cryptography;
using System.Text.Json;

namespace Wilco.Connecteur.Coffre;

/// <summary>
///     Vault file format (pure core): "WCF1" ‖ nonce (12) ‖ tag (16) ‖ JSON encrypted with AES-256-GCM, the header serving as
///     associated data. A wrong key or a changed byte: <see cref="CryptographicException" />, never an empty vault.
/// </summary>
internal static class CoffreFormat
{
    public const int TailleCle = 32;
    private const int TailleNonce = 12;
    private const int TailleEtiquette = 16;
    private static readonly byte[] _Entete = "WCF1"u8.ToArray();

    public static byte[] Chiffrer(IReadOnlyDictionary<string, string> secrets, ReadOnlySpan<byte> cle)
    {
        VerifierCle(cle);
        var clair = JsonSerializer.SerializeToUtf8Bytes(secrets.OrderBy(s => s.Key, StringComparer.Ordinal).ToDictionary(s => s.Key, s => s.Value));
        var resultat = new byte[_Entete.Length + TailleNonce + TailleEtiquette + clair.Length];
        _Entete.CopyTo(resultat, 0);
        var nonce = resultat.AsSpan(_Entete.Length, TailleNonce);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(cle, TailleEtiquette);
        aes.Encrypt(nonce, clair, resultat.AsSpan(_Entete.Length + TailleNonce + TailleEtiquette), resultat.AsSpan(_Entete.Length + TailleNonce, TailleEtiquette),
            _Entete);
        CryptographicOperations.ZeroMemory(clair);
        return resultat;
    }

    public static Dictionary<string, string> Dechiffrer(ReadOnlySpan<byte> contenu, ReadOnlySpan<byte> cle)
    {
        VerifierCle(cle);
        if (contenu.Length < _Entete.Length + TailleNonce + TailleEtiquette || !contenu[.._Entete.Length].SequenceEqual(_Entete))
            throw new CryptographicException("Fichier du coffre illisible (en-tête absent ou tronqué).");
        var nonce = contenu.Slice(_Entete.Length, TailleNonce);
        var etiquette = contenu.Slice(_Entete.Length + TailleNonce, TailleEtiquette);
        var chiffre = contenu[(_Entete.Length + TailleNonce + TailleEtiquette)..];
        var clair = new byte[chiffre.Length];
        try
        {
            using var aes = new AesGcm(cle, TailleEtiquette);
            aes.Decrypt(nonce, chiffre, etiquette, clair, _Entete);
            return JsonSerializer.Deserialize<Dictionary<string, string>>(clair) ?? [];
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clair);
        }
    }

    private static void VerifierCle(ReadOnlySpan<byte> cle)
    {
        if (cle.Length != TailleCle)
            throw new CryptographicException($"Clé du coffre de {cle.Length} octets (attendu : {TailleCle}).");
    }
}
