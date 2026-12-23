using Entities.Models;

namespace Wilco.Api.Exceptions;

/// <summary>
///     Transient refusal of a maintenance start (backup running, another maintenance of the cluster): a 409 like the others, which a
///     schedule retries during its window instead of noting it refused.
/// </summary>
internal sealed class TransientRefusalException(string message) : ApiException(ApiErrorCodes.InvalidState, message, StatusCodes.Status409Conflict);
