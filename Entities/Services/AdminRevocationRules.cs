using System.Security.Cryptography;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Pure core of admin role removal: it only happens once confirmed by an admin other than the requester, before
///     the deadline; the link received by mail is a single-use token, tied to the request and to the admin who receives it.
/// </summary>
public static class AdminRevocationRules
{
    /// <summary>Token of the personal link (32 random bytes, base64url); only its hash is kept.</summary>
    public static string NewToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string Hash(string token) => TextRules.Sha256Hex(token ?? "");

    /// <summary>Rights page opened on the request (sign-in required first).</summary>
    public static string LinkPath(string token) => "/rights?removal=" + Uri.EscapeDataString(token);

    /// <summary>Refusal to confirm or reject the request (already handled, cancelled, expired, made by the caller), or null: allowed.</summary>
    public static string? Refusal(AdminRevocationStatus status, string requestedBy, string caller) => status switch
    {
        AdminRevocationStatus.Pending when string.Equals(requestedBy, caller, StringComparison.Ordinal) => Messages.Rights_Revocation_Error_Requester,
        AdminRevocationStatus.Pending => null,
        _ => Closed(status)
    };

    /// <summary>Refusal to cancel the request: only the person who made it can cancel it, while it is pending; null: allowed.</summary>
    public static string? CancelRefusal(AdminRevocationStatus status, string requestedBy, string caller) => status switch
    {
        AdminRevocationStatus.Pending when !string.Equals(requestedBy, caller, StringComparison.Ordinal) => Messages.Rights_Revocation_Error_NotRequester,
        AdminRevocationStatus.Pending => null,
        _ => Closed(status)
    };

    /// <summary>Request closed: expired, already confirmed, or cancelled (by the requester, rejected by an admin or automatically).</summary>
    private static string Closed(AdminRevocationStatus status) => status switch
    {
        AdminRevocationStatus.Expired => Messages.Rights_Revocation_Error_Expired,
        AdminRevocationStatus.Confirmed => Messages.Rights_Revocation_Error_Decided,
        _ => Messages.Rights_Revocation_Error_Cancelled
    };

    /// <summary>Refusal of the link: unknown, meant for another admin (<paramref name="linkAdmin" />), or already used; null: valid.</summary>
    public static string? LinkRefusal(string? linkAdmin, bool used, string caller) =>
        linkAdmin is null || !string.Equals(linkAdmin, caller, StringComparison.Ordinal) ? Messages.Rights_Revocation_Error_Link
        : used ? Messages.Rights_Revocation_Error_LinkUsed
        : null;
}
