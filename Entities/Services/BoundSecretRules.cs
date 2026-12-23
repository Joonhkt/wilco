namespace Entities.Services;

/// <summary>
///     Secret tied to a configured address (Loki, Prometheus, Grafana token): it is only sent to the address it was given for.
///     Changing the origin (scheme, host, port) erases it; it has to be given again for the new address.
/// </summary>
public static class BoundSecretRules
{
    /// <summary>Same origin (scheme, host ignoring case, port); two unreadable values: same text (spaces and trailing slash ignored).</summary>
    public static bool SameOrigin(string? before, string? after)
    {
        if (Uri.TryCreate(before?.Trim(), UriKind.Absolute, out var a) && Uri.TryCreate(after?.Trim(), UriKind.Absolute, out var b))
            return string.Equals(a.Scheme, b.Scheme, StringComparison.OrdinalIgnoreCase) && string.Equals(a.Host, b.Host, StringComparison.OrdinalIgnoreCase) && a.Port == b.Port;
        return string.Equals((before ?? "").Trim().TrimEnd('/'), (after ?? "").Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
    }
}
