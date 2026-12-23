using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>Uptime Kuma to Gatus migration: type, target and client deduced from a probe published by its status page (pure core).</summary>
public static partial class ProbeMigrationRules
{
    public static ProbeMigrationItem Map(UptimeMonitorDto monitor)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        var client = ClientOf(monitor);
        var url = monitor.Url?.Trim();
        if (string.IsNullOrEmpty(url))
            return new ProbeMigrationItem { MonitorId = monitor.Id, Name = monitor.Name, ClientCode = client, Reason = "no-address" };
        if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return Ready(monitor, client, ProbeType.Http, url);
        if (HostPortRegex().IsMatch(url))
            return Ready(monitor, client, ProbeType.Tcp, url);
        return Ready(monitor, client, ProbeType.Icmp, url);
    }

    private static ProbeMigrationItem Ready(UptimeMonitorDto m, string? client, ProbeType type, string target) => new()
    {
        MonitorId = m.Id, Name = m.Name, Ready = true, Type = type, Target = target, ClientCode = client
    };

    /// <summary>"client" label, otherwise the group of the status page, as a code (lowercase, digits, "-" and "_").</summary>
    public static string? ClientOf(UptimeMonitorDto monitor)
    {
        var tag = monitor.Tags.FirstOrDefault(t => string.Equals(t.Name, "client", StringComparison.OrdinalIgnoreCase))?.Value;
        var code = Code(string.IsNullOrWhiteSpace(tag) ? monitor.GroupName : tag);
        return code.Length == 0 ? null : code;
    }

    private static string Code(string? text) => string.IsNullOrWhiteSpace(text) ? "" : NotCodeRegex().Replace(text.Trim().ToLowerInvariant(), "-").Trim('-');

    [GeneratedRegex(@"^[A-Za-z0-9._-]+:\d{1,5}$", RegexOptions.CultureInvariant)]
    private static partial Regex HostPortRegex();

    [GeneratedRegex(@"[^a-z0-9_-]+", RegexOptions.CultureInvariant)]
    private static partial Regex NotCodeRegex();
}
