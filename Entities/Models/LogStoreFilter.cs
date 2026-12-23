namespace Entities.Models;

/// <summary>
///     Filters of the Logs page handed to the store (Loki translates them into LogQL; direct reading ignores them). The store may return
///     more lines than requested, never fewer: the page always filters by itself afterwards.
/// </summary>
/// <param name="Terms">Free texts of the search (all present, case-insensitive).</param>
/// <param name="Levels">Ticked levels (page); empty: all.</param>
/// <param name="SearchLevels">Levels from the "niveau:…" search; empty: all.</param>
/// <param name="Until">End of the period (start: the <c>since</c> parameter of the read); null: now.</param>
public sealed record LogStoreFilter(
    IReadOnlyList<string> Terms,
    IReadOnlyList<LogLineLevel> Levels,
    IReadOnlyList<LogLineLevel> SearchLevels,
    DateTimeOffset? Until = null)
{
    public static LogStoreFilter None { get; } = new([], [], []);
}

/// <summary>State of Loki in Settings: configured or not, secret in the vault or not (never the secret).</summary>
public sealed record LokiStatusDto
{
    public bool Configured { get; init; }
    public bool HasSecret { get; init; }

    /// <summary>Result of the last test: null if Loki answers, otherwise the reason (filled in by the test only).</summary>
    public string? TestError { get; init; }
}

/// <summary>Loki password or token entered in Settings.</summary>
public sealed record LokiSecretRequest
{
    public required string Secret { get; init; }

    /// <summary>Never the secret in a log.</summary>
    public override string ToString() => "LokiSecretRequest { Secret = *** }";
}
