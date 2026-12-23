namespace Entities.Models;

/// <summary>
///     JSON body of every API response. Three fields, always the same: the success flag, the payload of a successful
///     call, the reason for a refused call. The web interface thus has only one way to read a response.
/// </summary>
/// <typeparam name="T">Payload of a successful call.</typeparam>
public sealed record ApiResponse<T>
{
    /// <summary>True when the call succeeded: <see cref="Data" /> then carries the result and <see cref="Error" /> stays empty.</summary>
    public bool Success { get; init; }

    /// <summary>Result of a successful call.</summary>
    public T? Data { get; init; }

    /// <summary>Reason for a refused or failed call (stable code, readable sentence, optional details).</summary>
    public ErrorDetail? Error { get; init; }

    /// <summary>Response of a successful call.</summary>
    public static ApiResponse<T> Ok(T data) => new() { Success = true, Data = data };

    /// <summary>Response of a failed call, reason already built.</summary>
    public static ApiResponse<T> Fail(ErrorDetail error) => new() { Success = false, Error = error };

    /// <summary>Response of a failed call: code and sentence only.</summary>
    public static ApiResponse<T> Fail(string code, string errorMessage, string? traceId = null) =>
        Fail(Reason(code, errorMessage, technicalDetails: null, context: null, traceId));

    /// <summary>
    ///     Response of a failed call with, in addition to the sentence, what helps to understand it: the raw output of the called tool
    ///     (<paramref name="technicalDetails" />) and the targeted object (<paramref name="context" />: datacenter, node, VM).
    /// </summary>
    public static ApiResponse<T> FailWithDetails(string code, string errorMessage, string? technicalDetails, string? context = null, string? traceId = null) =>
        Fail(Reason(code, errorMessage, technicalDetails, context, traceId));

    private static ErrorDetail Reason(string code, string message, string? technicalDetails, string? context, string? traceId) =>
        new() { Code = code, Message = message, TechnicalDetails = technicalDetails, Context = context, TraceId = traceId };
}
