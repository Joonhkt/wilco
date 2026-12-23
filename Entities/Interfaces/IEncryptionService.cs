namespace Entities.Interfaces;

/// <summary>
///     Encrypts the secrets kept in the database with the installation's master key (AES-256-GCM). An encrypted text value is recognized by
///     its <c>ENC:</c> prefix, followed by the base64 of the sealed bytes.
/// </summary>
public interface IEncryptionService
{
    /// <summary>Sealed text (<c>ENC:</c> + base64); null stays null.</summary>
    string? Encrypt(string? plaintext);

    /// <summary>Original text of an <c>ENC:</c> value; a value without the prefix, altered or sealed with another key is refused.</summary>
    string Decrypt(string ciphertext);

    /// <summary>Sealed bytes, without prefix: initialization vector, then ciphertext, then authentication tag.</summary>
    byte[] EncryptBytes(byte[] plaintext);

    /// <summary>Original bytes of <see cref="EncryptBytes" />; altered bytes or another key throw an exception.</summary>
    byte[] DecryptBytes(byte[] combined);

    /// <summary>True for a value that carries the <c>ENC:</c> prefix.</summary>
    bool IsEncrypted(string? value);
}
