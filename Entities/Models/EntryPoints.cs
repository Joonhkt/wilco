namespace Entities.Models;

/// <summary>
///     Entry node of an access point (main or fallback URL) as seen by the API: the one serving the requests, those down at the last
///     attempt. Fed by the requests themselves and by the Health page, which tries each URL.
/// </summary>
public sealed record EntryPointStatusDto
{
    public required string Url { get; init; }

    /// <summary>URL currently serving the requests (the main one as long as it responds).</summary>
    public bool Active { get; init; }

    /// <summary>Connection failing since this date (null: reachable, or not tried yet).</summary>
    public DateTimeOffset? DownSince { get; init; }

    /// <summary>Last connection failure, whose reason is in <see cref="LastError" />.</summary>
    public DateTimeOffset? LastFailure { get; init; }

    public string? LastError { get; init; }

    /// <summary>Last response obtained through this URL (request or check).</summary>
    public DateTimeOffset? LastSuccess { get; init; }
}

/// <summary>Connection test of an entry URL: the same probe as for the access point, on this URL only.</summary>
public sealed record EntryPointTestDto
{
    public required string Url { get; init; }
    public bool Success { get; init; }
    public string? ErrorMessage { get; init; }

    /// <summary>SHA-256 fingerprint of the certificate presented by this URL (each node has its own).</summary>
    public string? ObservedFingerprint { get; init; }

    /// <summary>Certificate of this URL trusted by the container's authorities, host name included.</summary>
    public bool PubliclyTrusted { get; init; }
}
