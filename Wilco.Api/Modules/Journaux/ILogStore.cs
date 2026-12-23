using Entities.Models;
using Entities.Services;
using Wilco.Api.Auth;

namespace Wilco.Api.Modules.Journaux;

/// <summary>
///     Log storage behind the Logs module (modular monolith). <see cref="DirectLogStore" /> reads at the
///     source, on demand; <see cref="LokiLogStore" /> reads the nodes from Loki when it is configured (fallback to direct reading).
/// </summary>
public interface ILogStore
{
    /// <summary>
    ///     Lines of <paramref name="source" /> since <paramref name="since" />, read in the name of <paramref name="user" />. An unreadable source
    ///     returns its error in <see cref="LogStoreRead.Error" />, never an exception (except requested cancellation).
    ///     <paramref name="filter" />: page filters that the storage can apply at the source (Loki); it may return more lines, never fewer.
    /// </summary>
    Task<LogStoreRead> ReadAsync(LogSourceDto source, DateTimeOffset since, AppUser user, CancellationToken ct, LogStoreFilter? filter = null);

    /// <summary>
    ///     True if the storage applies the filter to <paramref name="source" /> (Loki): its lines then depend on the filters, and so does its
    ///     kept read. False for a read at the source, which returns the same lines whatever the filter.
    /// </summary>
    bool Filters(LogSourceDto source);
}

/// <summary>Read of a source: lines, or error (missing right, agent missing, read-only datacenter, slow or unreadable source).</summary>
public sealed record LogStoreRead(IReadOnlyList<LogEntry> Entries, string? Error, bool MissingRight = false, bool AgentAbsent = false, bool ReadOnly = false);
