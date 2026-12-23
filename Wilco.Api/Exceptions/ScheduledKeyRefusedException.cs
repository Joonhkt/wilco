using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Wilco.Api.Exceptions;

/// <summary>
///     Refused run of a schedule made by an API/MCP key: the key is revoked, expired or deleted, or it no longer opens the
///     action or the target. A 403 like the others, which the audit row and the author's bell say comes from the key
///     (<see cref="ScheduledKeyRefusal" />).
/// </summary>
internal sealed class ScheduledKeyRefusedException(string message) : ApiException(ApiErrorCodes.Forbidden, message, StatusCodes.Status403Forbidden);

/// <summary>Refusal of a run of a key schedule: the text and the audit row that the author's bell takes up.</summary>
internal static class ScheduledKeyRefusal
{
    /// <summary>
    ///     A schedule made by a key (<paramref name="keyId" />) and refused for its rights (403) is said to be the key's; any other refusal,
    ///     and any schedule made by a person, stay as they are.
    /// </summary>
    public static Exception Of(Exception ex, long? keyId) =>
        keyId is not null && ex is ApiException { StatusCode: StatusCodes.Status403Forbidden } and not ScheduledKeyRefusedException
            ? new ScheduledKeyRefusedException(F(Messages.Schedule_Key_Refused, ex.Message))
            : ex;

    /// <summary>Audit text of the refusal: that of the key (taken up by the bell) or <paramref name="normal" />.</summary>
    public static string AuditKey(Exception ex, string normal) => ex is ScheduledKeyRefusedException ? nameof(Messages.Schedule_Audit_KeyRefused) : normal;
}
