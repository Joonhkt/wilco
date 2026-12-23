using System.Globalization;
using System.Text;

namespace Entities.Services;

/// <summary>
///     Quick access links of a client's page (pure core): Guacamole link of a VM and portal link from their configurable templates
///     (tokens {base}, {vm}, {ip}, {client}), links to Semaphore and Uptime Kuma, .rdp file of a VM (address, port, optional
///     user; never a password).
/// </summary>
public static class ClientAccessLinks
{
    /// <summary>Guacamole link of a VM; null if the Guacamole address or the template is empty. Values are escaped for the URL.</summary>
    public static string? Guacamole(string? baseUrl, string? template, string vmName, string? ip, string clientCode)
    {
        if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(template))
            return null;
        return template.Trim()
            .Replace("{base}", baseUrl.Trim().TrimEnd('/'), StringComparison.Ordinal)
            .Replace("{vm}", Uri.EscapeDataString(vmName), StringComparison.Ordinal)
            .Replace("{ip}", Uri.EscapeDataString(ip ?? ""), StringComparison.Ordinal)
            .Replace("{client}", Uri.EscapeDataString(clientCode), StringComparison.Ordinal);
    }

    /// <summary>The client in the portal; null if the template is empty.</summary>
    public static string? Portal(string? template, string clientCode) =>
        string.IsNullOrWhiteSpace(template) ? null : template.Trim().Replace("{client}", Uri.EscapeDataString(clientCode), StringComparison.Ordinal);

    /// <summary>
    ///     Base of the links opened by the browser for a connector (Semaphore, Guacamole, Uptime Kuma): its public address if it is
    ///     set (proxy, name internal to the Docker network), otherwise the URL the API uses.
    /// </summary>
    public static string BrowserBase(string url, string? publicUrl) => string.IsNullOrWhiteSpace(publicUrl) ? url : publicUrl.Trim();

    /// <summary>Environments of the Semaphore project (web interface); null without an address or a project.</summary>
    public static string? Semaphore(string? url, int? project) =>
        string.IsNullOrWhiteSpace(url) || project is not { } p
            ? null
            : string.Create(CultureInfo.InvariantCulture, $"{url.Trim().TrimEnd('/')}/project/{p}/environment");

    /// <summary>Log of a Semaphore task (web interface, project history); null without an address.</summary>
    public static string? SemaphoreTask(string? url, int project, int task) =>
        string.IsNullOrWhiteSpace(url)
            ? null
            : string.Create(CultureInfo.InvariantCulture, $"{url.Trim().TrimEnd('/')}/project/{project}/history?t={task}");

    /// <summary>First Uptime Kuma status page; null without an address or a page.</summary>
    public static string? UptimeKuma(string? url, IEnumerable<string> statusPages)
    {
        ArgumentNullException.ThrowIfNull(statusPages);
        var page = statusPages.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p));
        return string.IsNullOrWhiteSpace(url) || page is null ? null : $"{url.Trim().TrimEnd('/')}/status/{Uri.EscapeDataString(page.Trim())}";
    }

    /// <summary>
    ///     Content of an .rdp file: address and port, suggested user name if it is set ({client} replaced), nothing else that is personal
    ///     (never a password nor a token).
    /// </summary>
    public static string RdpFile(string address, int port, string? user, string clientCode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(address);
        var host = address.Contains(':', StringComparison.Ordinal) ? $"[{address}]" : address;
        var text = new StringBuilder()
            .Append(CultureInfo.InvariantCulture, $"full address:s:{host}:{port}").Append("\r\n")
            .Append("prompt for credentials:i:1\r\n")
            .Append("administrative session:i:0\r\n")
            .Append("screen mode id:i:2\r\n")
            .Append("redirectclipboard:i:1\r\n")
            .Append("authentication level:i:2\r\n");
        if (!string.IsNullOrWhiteSpace(user))
            text.Append("username:s:").Append(user.Trim().Replace("{client}", clientCode, StringComparison.Ordinal)).Append("\r\n");
        return text.ToString();
    }

    /// <summary>Name of the .rdp file: that of the VM, reduced to letters, digits, hyphens and dots.</summary>
    public static string RdpFileName(string vmName)
    {
        ArgumentNullException.ThrowIfNull(vmName);
        var safe = new string([.. vmName.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '-')]).Trim('-', '.');
        return (safe.Length == 0 ? "vm" : safe) + ".rdp";
    }
}
