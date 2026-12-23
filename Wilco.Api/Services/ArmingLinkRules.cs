using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Pure core: answer link of a Teams "Allow / Deny" card. Signed (HMAC-SHA256) for a request, a
///     datacenter, an answer and a person (the owner of the requesting token), valid until the request expires; only one
///     answer is possible (the request leaves the pending state). It arms nothing by itself: the person signs in, and the "who can decide" rule remains.
/// </summary>
internal static class ArmingLinkRules
{
    /// <summary>"expiry.signature" (expiry in Unix seconds, signature in base64url).</summary>
    public static string Sign(byte[] key, long requestId, string datacenterId, bool grant, string personId, DateTimeOffset expiresAt)
    {
        var expires = expiresAt.ToUnixTimeSeconds();
        return expires.ToString(CultureInfo.InvariantCulture) + "." + Mac(key, requestId, datacenterId, grant, personId, expires);
    }

    /// <summary>True only for this link, this request, this answer, this person, before expiry.</summary>
    public static bool Verify(byte[] key, string? link, long requestId, string datacenterId, bool grant, string personId, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(link) || link.Split('.') is not [var head, var mac]
                                       || !long.TryParse(head, NumberStyles.None, CultureInfo.InvariantCulture, out var expires)
                                       || now.ToUnixTimeSeconds() >= expires)
            return false;
        var expected = Encoding.ASCII.GetBytes(Mac(key, requestId, datacenterId, grant, personId, expires));
        return CryptographicOperations.FixedTimeEquals(expected, Encoding.ASCII.GetBytes(mac));
    }

    private static string Mac(byte[] key, long requestId, string datacenterId, bool grant, string personId, long expires)
    {
        var text = string.Join('|', requestId.ToString(CultureInfo.InvariantCulture), datacenterId, grant ? "1" : "0", personId,
            expires.ToString(CultureInfo.InvariantCulture));
        return Convert.ToBase64String(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(text))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
