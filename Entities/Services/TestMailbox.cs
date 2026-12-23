using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace Entities.Services;

/// <summary>Test mailbox recognized behind an SMTP server: the mails stay there, nothing goes out.</summary>
public enum TestMailboxKind
{
    Mailpit,
    MailHog
}

/// <summary>
///     Pure rule of the test mailbox (Mailpit of the Lab): only a private address is probed, and the response of
///     the web interface identifies Mailpit (<c>/api/v1/info</c>) or MailHog (<c>/api/v2/messages</c>). No network call here.
/// </summary>
public static class TestMailbox
{
    /// <summary>Path of the Mailpit API that describes the server.</summary>
    public const string MailpitPath = "/api/v1/info";

    /// <summary>Path of the MailHog API that lists the messages.</summary>
    public const string MailHogPath = "/api/v2/messages";

    /// <summary>
    ///     Probeable SMTP host: private IP address (10/8, 172.16/12, 192.168/16, 127/8, ::1) or internal name ("localhost", a single word,
    ///     .local, .lan, .internal, .home.arpa). A public or link-local address (169.254, cloud metadata) is never probed.
    /// </summary>
    public static bool IsPrivateHost(string? host)
    {
        var name = host?.Trim().Trim('[', ']').TrimEnd('.').ToLowerInvariant();
        if (string.IsNullOrEmpty(name))
            return false;
        if (IPAddress.TryParse(name, out var ip))
            return IsPrivateAddress(ip);
        return name == "localhost" || !name.Contains('.', StringComparison.Ordinal)
               || name.EndsWith(".local", StringComparison.Ordinal) || name.EndsWith(".lan", StringComparison.Ordinal)
               || name.EndsWith(".internal", StringComparison.Ordinal) || name.EndsWith(".home.arpa", StringComparison.Ordinal);
    }

    /// <summary>
    ///     Probeable IP address: private (10/8, 172.16/12, 192.168/16, 127/8, ::1); link-local and the rest never are (written or
    ///     resolved address).
    /// </summary>
    public static bool IsPrivateAddress(IPAddress ip)
    {
        ArgumentNullException.ThrowIfNull(ip);
        ip = NetworkAddress.Plain(ip);
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            return IPAddress.IsLoopback(ip);
        var b = ip.GetAddressBytes();
        return b[0] == 10 || b[0] == 127 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168);
    }

    /// <summary>Which service answers on this path: Mailpit (version and statistics) or MailHog (total and list), otherwise null.</summary>
    public static TestMailboxKind? Recognize(string path, string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return null;
            var root = doc.RootElement;
            if (path == MailpitPath && root.TryGetProperty("Version", out var version) && version.ValueKind == JsonValueKind.String
                && root.TryGetProperty("RuntimeStats", out var stats) && stats.ValueKind == JsonValueKind.Object)
                return TestMailboxKind.Mailpit;
            if (path == MailHogPath && root.TryGetProperty("total", out var total) && total.ValueKind == JsonValueKind.Number
                && root.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
                return TestMailboxKind.MailHog;
        }
        catch (JsonException)
        {
        }

        return null;
    }

    /// <summary>Displayed name.</summary>
    public static string Name(TestMailboxKind kind) => kind == TestMailboxKind.Mailpit ? "Mailpit" : "MailHog";

    /// <summary>Address of the web interface (message box), opened in a new tab.</summary>
    public static string WebUrl(string host, int port)
    {
        var name = host.Trim().Trim('[', ']');
        return $"http://{(name.Contains(':', StringComparison.Ordinal) ? $"[{name}]" : name)}:{port}/";
    }
}
