namespace Entities.Services;

/// <summary>
///     Secret tied to a configured address (Loki, Prometheus, Grafana token): it is only sent to the address it was given for.
///     Changing the origin (scheme, host, port) erases it; it has to be given again for the new address.
/// </summary>
public static class BoundSecretRules
{
    /// <summary>Same origin (scheme, host ignoring case, port); two unreadable values: same text (spaces and trailing slash ignored).</summary>
    public static bool SameOrigin(string? before, string? after) => string.Equals(Origin(before), Origin(after), StringComparison.Ordinal);

    /// <summary>Origin of an address, to compare it as text; an unreadable value: its text (spaces, trailing slash and case ignored).</summary>
    public static string Origin(string? address) =>
        (Uri.TryCreate(address?.Trim(), UriKind.Absolute, out var uri)
            ? $"{uri.Scheme}://{uri.Host}:{uri.Port.ToString(System.Globalization.CultureInfo.InvariantCulture)}"
            : (address ?? "").Trim().TrimEnd('/')).ToLowerInvariant();
}
