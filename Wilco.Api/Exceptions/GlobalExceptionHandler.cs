using System.Diagnostics;
using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Microsoft.AspNetCore.Diagnostics;
using Wilco.Api.Auth;
using Wilco.Api.Middleware;
using Wilco.Api.Services;
using Npgsql;

namespace Wilco.Api.Exceptions;

/// <summary>Global exception handler returning ApiResponse for a uniform contract.</summary>
internal sealed class GlobalExceptionHandler(ILogger<GlobalExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken ct)
    {
        var traceId = Activity.Current?.Id ?? httpContext.TraceIdentifier;
        var error = Describe(exception, traceId);

        if (error.Status >= 500 && exception is not ApiException)
            logger.LogError(exception, "Unhandled exception: {Message}", exception.Message);
        else if (error.Status >= 500)
            logger.LogWarning("Upstream error {StatusCode} {Code}: {Message}", error.Status, error.Error.Code, exception.Message);
        else
            logger.LogInformation("Client error {StatusCode} {Code}: {Message}", error.Status, error.Error.Code, exception.Message);

        if (exception is ApiException)
            error = error with { Error = await OwnTextAsync(httpContext, error.Error, CancellationToken.None) };
        httpContext.Items[SecurityAuditMiddleware.HandledErrorCodeKey] = error.Error.Code;
        httpContext.Response.StatusCode = error.Status;
        httpContext.Response.ContentType = "application/json";
        await httpContext.Response.WriteAsJsonAsync(ApiResponse<object>.Fail(error.Error), ct);
        return true;
    }

    /// <summary>
    ///     Error of an action on a datacenter they see partially ("Proxmox answered: …") without the nodes outside their
    ///     scope or their addresses; the raw text stays in the server log. Inventory unreadable: without technical details.
    /// </summary>
    private async Task<ErrorDetail> OwnTextAsync(HttpContext httpContext, ErrorDetail error, CancellationToken ct)
    {
        // The error handler empties the route values of the request; those of the action are in its feature.
        var route = httpContext.Features.Get<IExceptionHandlerFeature>()?.RouteValues ?? httpContext.Request.RouteValues;
        if (route["datacenterId"] is not string datacenterId
            || httpContext.RequestServices?.GetService<IAccessContext>()?.Current is not { } caller
            || httpContext.RequestServices?.GetService<IMaintenanceViews>() is not { } views)
            return error;
        var mine = int.TryParse(route["vmId"] as string, CultureInfo.InvariantCulture, out var vmId) ? new HashSet<int> { vmId } : null;
        var mask = await views.OwnTextMaskAsync(datacenterId, caller.Grants, mine, ct,
            Entities.Services.GuestMask.AskedIn(error.Message, route["node"] is string node ? [node] : null));
        if (mask is { IsEmpty: true })
            return error;
        logger.LogInformation("Erreur rendue masquée (périmètre partiel) : {Message} {Details}", error.Message, error.TechnicalDetails);
        return mask is null
            ? error with { TechnicalDetails = null }
            : error with { Message = mask.Text(error.Message), TechnicalDetails = mask.TextOrNull(error.TechnicalDetails) };
    }

    /// <summary>
    ///     HTTP code and error rendered for an exception (pure core). The message of an <see cref="ApiException" /> is written here, in the language of the
    ///     request, and not at construction (an error raised by a read-ahead, outside a request, would have frozen it in French).
    /// </summary>
    internal static (int Status, ErrorDetail Error) Describe(Exception exception, string traceId) => exception switch
    {
        ApiException api => (api.StatusCode, new ErrorDetail
        {
            Code = api.Code, Message = api.Text.ToString(), TechnicalDetails = api.TechnicalDetails, Context = api.Context, TraceId = traceId
        }),
        _ when IsDatabaseUnavailable(exception) => (StatusCodes.Status503ServiceUnavailable,
            new ErrorDetail { Code = ApiErrorCodes.DatabaseUnavailable, Message = Messages.Error_DatabaseUnavailable, TraceId = traceId }),
        // Body refused by Kestrel (too big, cut off, malformed): its own code (413, 400, 408), a client error, not a failure.
        BadHttpRequestException bad => (bad.StatusCode, new ErrorDetail
        {
            Code = ApiErrorCodes.BadRequest,
            Message = bad.StatusCode == StatusCodes.Status413PayloadTooLarge ? Messages.Error_RequestTooLarge : Messages.Error_RequestMalformed,
            TraceId = traceId
        }),
        // Value longer than its column (22001) that no validation saw: an error of the request, not a failure; the column and the SQL stay in the log.
        _ when IsValueTooLong(exception) => (StatusCodes.Status400BadRequest,
            new ErrorDetail { Code = ApiErrorCodes.ValidationError, Message = Messages.Error_ValueTooLong, TraceId = traceId }),
        // NUL character or invalid byte sequence (22021) in a search or filter text: an error of the request, not a failure; the SQL stays in the log.
        _ when IsInvalidText(exception) => (StatusCodes.Status400BadRequest,
            new ErrorDetail { Code = ApiErrorCodes.ValidationError, Message = Messages.Error_InvalidCharacter, TraceId = traceId }),
        // Value already taken (23505) that no prior check saw (simultaneous creations): a conflict, not a failure; the constraint and the SQL stay in the log.
        _ when IsUniqueViolation(exception) => (StatusCodes.Status409Conflict,
            new ErrorDetail { Code = ApiErrorCodes.Conflict, Message = Messages.Error_ValueAlreadyExists, TraceId = traceId }),
        TimeoutException => (504, new ErrorDetail { Code = "TIMEOUT", Message = Messages.Error_Timeout, TraceId = traceId }),
        OperationCanceledException => (499,
            new ErrorDetail { Code = "CLIENT_CLOSED_REQUEST", Message = Messages.Error_ClientClosedRequest, TraceId = traceId }),
        _ => (500, new ErrorDetail { Code = ApiErrorCodes.InternalError, Message = Messages.Error_Internal, TraceId = traceId })
    };

    /// <summary>A value too long for its column (SQLSTATE 22001), alone or wrapped by EF Core.</summary>
    internal static bool IsValueTooLong(Exception exception) => HasSqlState(exception, PostgresErrorCodes.StringDataRightTruncation);

    /// <summary>A text that the database refuses (SQLSTATE 22021: NUL character, invalid byte sequence), alone or wrapped by EF Core.</summary>
    internal static bool IsInvalidText(Exception exception) => HasSqlState(exception, PostgresErrorCodes.CharacterNotInRepertoire);

    /// <summary>A violated unique key or index (SQLSTATE 23505), alone or wrapped by EF Core.</summary>
    internal static bool IsUniqueViolation(Exception exception) => HasSqlState(exception, PostgresErrorCodes.UniqueViolation);

    private static bool HasSqlState(Exception exception, string sqlState)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is PostgresException postgres && postgres.SqlState == sqlState)
                return true;
        }

        return false;
    }

    /// <summary>
    ///     PostgreSQL database unreachable or saturated: a connection NpgsqlException (network, timeout, exhausted pool) or a transient error of the
    ///     server (shutting down, too many connections…), alone or wrapped by EF Core (DbUpdateException, InvalidOperationException of the
    ///     execution strategy). An error the server returns about the query itself (constraint, syntax) remains an internal error.
    /// </summary>
    internal static bool IsDatabaseUnavailable(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is NpgsqlException database)
                return database is not PostgresException || database.IsTransient;
        }

        return false;
    }
}
