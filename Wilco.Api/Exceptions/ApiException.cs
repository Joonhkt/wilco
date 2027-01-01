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

    /// <summary>Request sent to a connector whose answer never came (cut, timeout): a write may have been done.</summary>
    internal bool AnswerLost { get; init; }

    /// <summary>Code that a module gave ("conflict", "not-found"…), for the service that asked it: never in the answer of the API.</summary>
    internal string? ModuleCode { get; init; }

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

    internal static ApiException ConnectorUnavailable(string message, string? details = null, bool answerLost = false) =>
        new(ApiErrorCodes.ConnectorUnavailable, message, StatusCodes.Status502BadGateway, details) { AnswerLost = answerLost };

    /// <summary>Sign-in refused (provider, directory, stale return).</summary>
    internal static ApiException Unauthorized(string message) => new(ApiErrorCodes.Unauthorized, message, StatusCodes.Status401Unauthorized);

    /// <summary>Sign-in provider or directory unreachable: not a sign-in failure.</summary>
    internal static ApiException Unavailable(string message) => new(ApiErrorCodes.SignInUnavailable, message, StatusCodes.Status503ServiceUnavailable);

    internal static ApiException Locked(string message, string context) =>
        new(ApiErrorCodes.DatacenterLocked, message, StatusCodes.Status403Forbidden, context: context);
}

/// <summary>Write sent through a remote connector whose answer was lost: it may have been done, unlike any other refused state.</summary>
internal sealed class UnknownOutcomeException(string message) : ApiException(ApiErrorCodes.InvalidState, message, StatusCodes.Status409Conflict);

/// <summary>Command of a node refused by a remote connector that keeps another host key than <paramref name="seen" />: nothing was started.</summary>
internal sealed class OtherHostKeyException(string message, string seen) : ApiException(ApiErrorCodes.InvalidState, message, StatusCodes.Status409Conflict)
{
    public string Seen { get; } = seen;
}

/// <summary>
///     Migration refused only because of the target node's RAM (reserve kept free) while Proxmox allows it: a maintenance turns it into a
///     question to the person (move it anyway, shut it down, stop) instead of a failure.
/// </summary>
internal sealed class MigrationRamRefusedException(string message) : ApiException(ApiErrorCodes.InvalidState, message, StatusCodes.Status409Conflict);

/// <summary>Migration refused only because of snapshots on a local disk: a maintenance asks whether to delete them (taken since its checks) instead of failing.</summary>
internal sealed class MigrationSnapshotsRefusedException(string message) : ApiException(ApiErrorCodes.InvalidState, message, StatusCodes.Status409Conflict);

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

/// <summary>
///     Task sent to Semaphore, but its answer never came or cannot be read: it may be running. Never taken as a refusal: what goes with the task
///     (record, environment, lock) stays until the task is found or proven absent.
/// </summary>
internal sealed class SemaphoreLaunchUnknownException(string message, string? technicalDetails = null)
    : ApiException(ApiErrorCodes.ConnectorUnavailable, message, StatusCodes.Status502BadGateway, technicalDetails);

/// <summary>Job sent to Terrakube whose answer was lost: its plan may be there, like <see cref="SemaphoreLaunchUnknownException" />.</summary>
internal sealed class TerrakubeLaunchUnknownException(string message, string? technicalDetails = null)
    : ApiException(ApiErrorCodes.ConnectorUnavailable, message, StatusCodes.Status502BadGateway, technicalDetails);

/// <summary>Identity gate refused for lack of proof (a node unreachable since the confirmation), without any sign of another machine.</summary>
internal sealed class GuestIdentityUnprovenException(string message) : ApiException(ApiErrorCodes.InvalidState, message, StatusCodes.Status409Conflict);

/// <summary>Another machine took the number of a VM that wilco had just stopped: neither overwritten, nor deleted, nor started.</summary>
internal sealed class GuestReplacedException(string message) : ApiException(ApiErrorCodes.InvalidState, message, StatusCodes.Status409Conflict);

/// <summary>
///     Command in a VM not run for lack of the QEMU agent (script output "not started"): Logs does not run the VM again as long as its
///     recent reading can be reused.
/// </summary>
internal sealed class GuestAgentAbsentException(string message) : ApiException(ApiErrorCodes.ValidationError, message, StatusCodes.Status400BadRequest);
