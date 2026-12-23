using Entities.Localization;
using Entities.Models;

namespace Wilco.Api.Exceptions;

/// <summary>
///     Business exception with an HTTP code, a stable error code and technical details.
///     Turned into an <see cref="ApiResponse{T}" /> by <see cref="GlobalExceptionHandler" />.
/// </summary>
internal class ApiException(string code, string message, int statusCode, string? technicalDetails = null, string? context = null)
    : Exception(message)
{
    internal int StatusCode { get; } = statusCode;
    internal string Code { get; } = code;
    internal string? TechnicalDetails { get; } = technicalDetails;
    internal string? Context { get; } = context;

    /// <summary>
    ///     The message, rewritten in the language of its rendering when it comes from a Messages text (Proxmox errors): a background
    ///     check (Health) thus keeps it in French and English. Otherwise the message as is.
    /// </summary>
    internal LocalText Text { get; init; } = message;

    internal static ApiException NotFound(string message) => new(ApiErrorCodes.NotFound, message, StatusCodes.Status404NotFound);

    internal static ApiException BadRequest(string message, string? details = null) =>
        new(ApiErrorCodes.BadRequest, message, StatusCodes.Status400BadRequest, details);

    internal static ApiException Validation(string message) => new(ApiErrorCodes.ValidationError, message, StatusCodes.Status400BadRequest);

    internal static ApiException Conflict(string message) => new(ApiErrorCodes.Conflict, message, StatusCodes.Status409Conflict);

    /// <summary>Conflict with the running operation (link to its page in the technical details).</summary>
    internal static ApiException Conflict(string message, string details) => new(ApiErrorCodes.Conflict, message, StatusCodes.Status409Conflict, details);

    internal static ApiException Forbidden(string message) => new(ApiErrorCodes.Forbidden, message, StatusCodes.Status403Forbidden);

    internal static ApiException InvalidState(string message) => new(ApiErrorCodes.InvalidState, message, StatusCodes.Status409Conflict);

    /// <summary>Action put on hold for another admin: nothing is done (202), the request is named in the context.</summary>
    internal static ApiException AdminConfirmationPending(string message, string requestId) =>
        new(ApiErrorCodes.AdminConfirmationPending, message, StatusCodes.Status202Accepted, context: requestId);

    internal static ApiException ConfirmationRequired(string message) =>
        new(ApiErrorCodes.ConfirmationRequired, message, StatusCodes.Status400BadRequest);

    /// <summary>Arming refused on the code to type back (<see cref="ApiErrorCodes.ArmingCodeRequired" />, <c>…Wrong</c>, <c>…Expired</c>).</summary>
    internal static ApiException ArmingCode(string code, string message) => new(code, message, StatusCodes.Status400BadRequest);

    internal static ApiException ConnectorNotConfigured(string message) =>
        new(ApiErrorCodes.ConnectorNotConfigured, message, StatusCodes.Status409Conflict);

    internal static ApiException ConnectorUnavailable(string message, string? details = null) =>
        new(ApiErrorCodes.ConnectorUnavailable, message, StatusCodes.Status502BadGateway, details);

    /// <summary>Sign-in refused (provider, directory, stale return).</summary>
    internal static ApiException Unauthorized(string message) => new(ApiErrorCodes.Unauthorized, message, StatusCodes.Status401Unauthorized);

    /// <summary>Sign-in provider or directory unreachable: not a sign-in failure.</summary>
    internal static ApiException Unavailable(string message) => new(ApiErrorCodes.SignInUnavailable, message, StatusCodes.Status503ServiceUnavailable);

    internal static ApiException Locked(string message, string context) =>
        new(ApiErrorCodes.DatacenterLocked, message, StatusCodes.Status403Forbidden, context: context);
}

/// <summary>
///     Migration refused only because of the target node's RAM (reserve kept free) while Proxmox allows it: a maintenance turns it into a
///     question to the person (move it anyway, shut it down, stop) instead of a failure.
/// </summary>
internal sealed class MigrationRamRefusedException(string message) : ApiException(ApiErrorCodes.InvalidState, message, StatusCodes.Status409Conflict);

/// <summary>
///     Migration of a maintenance stopped before leaving: it would have put the destination node beyond the safeguard ("maintenance.ram.garde-fou"),
///     even when asked "anyway". The message says the node and the VM not moved.
/// </summary>
internal sealed class MaintenanceGuardRailException(string message) : ApiException(ApiErrorCodes.InvalidState, message, StatusCodes.Status409Conflict);

/// <summary>
///     Shutdown of a maintenance not sent: the machine that carries the number is no longer the one seen in the plan (deleted then recreated, renamed…).
///     Neither shut down nor started again by the maintenance; the message says the VM and the number.
/// </summary>
internal sealed class MaintenanceGuestReplacedException(string message) : ApiException(ApiErrorCodes.InvalidState, message, StatusCodes.Status409Conflict)
{
    /// <summary>Identity merely not proven (history of a node unreadable), not another machine: left running, never "not ours".</summary>
    public bool Unproven { get; init; }
}

/// <summary>Identity gate refused for lack of proof (a node unreachable since the confirmation), without any sign of another machine.</summary>
internal sealed class GuestIdentityUnprovenException(string message) : ApiException(ApiErrorCodes.InvalidState, message, StatusCodes.Status409Conflict);

/// <summary>
///     Command in a VM not run for lack of the QEMU agent (script output "not started"): Logs does not run the VM again as long as its
///     recent reading can be reused.
/// </summary>
internal sealed class GuestAgentAbsentException(string message) : ApiException(ApiErrorCodes.ValidationError, message, StatusCodes.Status400BadRequest);
