using System.Text.Json.Serialization;

namespace Entities.Models;

/// <summary>
///     Reason for a failure, as the API returns it in <see cref="ApiResponse{T}.Error" /> and as the interface shows it. Only the code and
///     the sentence are always there; the optional fields are not written when they are empty.
/// </summary>
public sealed record ErrorDetail
{
    /// <summary>Stable identifier of the failure, for the calling code (a constant of <see cref="ApiErrorCodes" />).</summary>
    public required string Code { get; init; }

    /// <summary>Sentence meant for the person.</summary>
    public required string Message { get; init; }

    /// <summary>Input refused: for each field concerned, its messages (with <see cref="ApiErrorCodes.ValidationError" />).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string[]>? ValidationErrors { get; init; }

    /// <summary>Request identifier, to match with the server logs.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TraceId { get; init; }

    /// <summary>Raw text to dig further: Proxmox response, exception message, command output.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TechnicalDetails { get; init; }

    /// <summary>Object the failure is about (datacenter, node, VM…).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Context { get; init; }

    /// <summary>Failure that originated in the interface itself (input, local exception), shown like those of the API.</summary>
    public static ErrorDetail FromMessage(string message, string? technicalDetails = null) =>
        new() { Code = ApiErrorCodes.LocalError, Message = message, TechnicalDetails = technicalDetails };
}
