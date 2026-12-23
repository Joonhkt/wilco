using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Wilco.Api.Services;

/// <summary>
///     Recognizes a PostgreSQL uniqueness refusal. A normal save raises it inside a <see cref="DbUpdateException" />, a bulk update
///     or delete (<c>ExecuteUpdate</c>, <c>ExecuteDelete</c>) raises the provider exception as is.
/// </summary>
public static class UniqueViolation
{
    /// <summary>Is the exception, or the one it wraps, a violation of a unique index or key?</summary>
    public static bool Is(Exception? exception) =>
        exception switch
        {
            PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } => true,
            DbUpdateException { InnerException: { } inner } => Is(inner),
            _ => false
        };
}
