using System.Security.Cryptography;
using System.Text;
using Entities.Interfaces;
using Entities.Resources;
using Microsoft.Extensions.Configuration;

namespace Entities.Services;

/// <summary>
///     AES-256-GCM encryption of stored secrets. Bytes: IV[12] + ciphertext + tag[16]; text: "ENC:" + base64 of these bytes.
///     This format is that of the values already in the database: it never changes (fixed vectors in <c>EncryptionServiceTests</c>).
/// </summary>
public sealed class EncryptionService : IEncryptionService
{
    private const string Marker = "ENC:";
    private const int NonceBytes = 12;
    private const int TagBytes = 16;
    private const int KeyBytes = 32;
    private const string KeyHint = "Generer : openssl rand -base64 32";

    private readonly byte[] _MasterKey;

    public EncryptionService(IConfiguration configuration) => _MasterKey = ReadMasterKey(configuration["Encryption:MasterKey"]);

    public string? Encrypt(string? plaintext) =>
        plaintext is null ? null : Marker + Convert.ToBase64String(EncryptBytes(Encoding.UTF8.GetBytes(plaintext)));

    public string Decrypt(string ciphertext)
    {
        if (!IsEncrypted(ciphertext))
            throw new ArgumentException(Messages.Encryption_NotEncrypted, nameof(ciphertext));

        byte[] sealedBytes;
        try
        {
            sealedBytes = Convert.FromBase64String(ciphertext[Marker.Length..]);
        }
        catch (FormatException ex)
        {
            throw new ArgumentException(Messages.Encryption_InvalidBase64, nameof(ciphertext), ex);
        }

        return Encoding.UTF8.GetString(Open(sealedBytes, nameof(ciphertext)));
    }

    public byte[] EncryptBytes(byte[] plaintext)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        var sealedBytes = new byte[NonceBytes + plaintext.Length + TagBytes];
        var iv = sealedBytes.AsSpan(0, NonceBytes);
        RandomNumberGenerator.Fill(iv);
        using var aes = new AesGcm(_MasterKey, TagBytes);
        aes.Encrypt(iv, plaintext, sealedBytes.AsSpan(NonceBytes, plaintext.Length), sealedBytes.AsSpan(NonceBytes + plaintext.Length));
        return sealedBytes;
    }

    public byte[] DecryptBytes(byte[] combined)
    {
        ArgumentNullException.ThrowIfNull(combined);
        return Open(combined, nameof(combined));
    }

    public bool IsEncrypted(string? value) => value?.StartsWith(Marker, StringComparison.Ordinal) == true;

    /// <summary>Decrypts IV + ciphertext + tag; tampering, another key or too short bytes throw an <see cref="ArgumentException" />.</summary>
    private byte[] Open(ReadOnlySpan<byte> sealedBytes, string paramName)
    {
        if (sealedBytes.Length < NonceBytes + TagBytes)
            throw new ArgumentException(Messages.Encryption_TooShort, paramName);

        var plaintext = new byte[sealedBytes.Length - NonceBytes - TagBytes];
        using var aes = new AesGcm(_MasterKey, TagBytes);
        try
        {
            aes.Decrypt(sealedBytes[..NonceBytes], sealedBytes.Slice(NonceBytes, plaintext.Length), sealedBytes[^TagBytes..], plaintext);
        }
        catch (CryptographicException ex)
        {
            throw new ArgumentException(Messages.Encryption_DecryptFailed, paramName, ex);
        }

        return plaintext;
    }

    private static byte[] ReadMasterKey(string? keyBase64)
    {
        if (string.IsNullOrWhiteSpace(keyBase64))
            throw new InvalidOperationException(
                "Encryption:MasterKey requis : volume cles (fichier api/maitre, créé par le service cles) ou variable Encryption__MasterKey. " +
                "Devant une base existante, restaurer le volume cles depuis sa sauvegarde ; jamais de clé neuve.");

        byte[] key;
        try
        {
            key = Convert.FromBase64String(keyBase64);
        }
        catch (FormatException)
        {
            throw new InvalidOperationException($"Encryption:MasterKey n'est pas du Base64 valide. {KeyHint}");
        }

        return key.Length == KeyBytes
            ? key
            : throw new InvalidOperationException($"Encryption:MasterKey doit faire {KeyBytes} octets (256 bits), recu {key.Length}. {KeyHint}");
    }
}
