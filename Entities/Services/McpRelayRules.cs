namespace Entities.Services;

/// <summary>
///     "/mcp" relay from the interface to the API (only the interface is published): targeted address and headers copied in each direction.
///     Pure core, tested.
/// </summary>
public static class McpRelayRules
{
    /// <summary>"http://api:8080/mcp" from ApiBaseUrl ("http://api:8080/api"): the MCP server is at the root of the API.</summary>
    public static Uri Target(string? apiBaseUrl)
    {
        var root = (apiBaseUrl ?? "http://localhost:5078/api").TrimEnd('/');
        if (root.EndsWith("/api", StringComparison.OrdinalIgnoreCase))
            root = root[..^"/api".Length];
        return new Uri(root + "/mcp");
    }

    /// <summary>Header of the client request to forward to the API (token, negotiation, MCP session and version).</summary>
    public static bool ForwardsRequestHeader(string name) =>
        name.Equals("Authorization", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Accept", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Last-Event-ID", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("Mcp-", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    ///     Wait imposed by a 429 from the API (Retry-After header, in seconds): the relay itself answers 429 to this address until then,
    ///     without calling the API again; null: nothing to remember.
    /// </summary>
    public static TimeSpan? RetryAfter(int status, TimeSpan? retryAfter) =>
        status == 429 && retryAfter is { } wait && wait > TimeSpan.Zero ? wait : null;

    /// <summary>Header of the API response to return to the client (without the transport ones, which the web server sets itself).</summary>
    public static bool ForwardsResponseHeader(string name) =>
        !(name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase)
          || name.Equals("Connection", StringComparison.OrdinalIgnoreCase)
          || name.Equals("Keep-Alive", StringComparison.OrdinalIgnoreCase)
          || name.Equals("Server", StringComparison.OrdinalIgnoreCase)
          || name.Equals("Date", StringComparison.OrdinalIgnoreCase));
}
