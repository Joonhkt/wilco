namespace Entities.Constants;

/// <summary>
///     "Local" authentication mode: the web interface authenticates local accounts, then calls the API with a JWT
///     signed (HMAC-SHA256) with the shared key Authentication:LocalSigningKey. Both containers must have the same key.
/// </summary>
public static class LocalAuth
{
    public const string Issuer = "wilco-web";
    public const string Audience = "wilco-api";

    /// <summary>Subject of the interface's technical token, the only one whose WilcoWeb role counts.</summary>
    public const string WebSubject = "service:web";

    /// <summary>Minimum size of the shared key (decoded base64), in bytes.</summary>
    public const int MinSigningKeyBytes = 32;

    public static readonly TimeSpan TokenLifetime = TimeSpan.FromMinutes(15);

    /// <summary>Decoded key, or null if missing, malformed or too short.</summary>
    public static byte[]? DecodeSigningKey(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64))
            return null;
        try
        {
            var key = Convert.FromBase64String(base64.Trim());
            return key.Length >= MinSigningKeyBytes ? key : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
