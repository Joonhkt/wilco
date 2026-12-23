using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>Customer of a VM: code (link to its page) and company name.</summary>
public sealed record HealthClientRef(string Code, string Name);

/// <summary>
///     Pure core of the customer badge in Health: a point that targets a customer's VM (VM link, or all its items on VMs of the same
///     customer) carries that customer.
/// </summary>
public static partial class HealthClientRules
{
    /// <summary>The report with its points attached to their customer (blocks and flat list); unchanged without a known customer.</summary>
    public static HealthReportDto Tag(HealthReportDto report, IReadOnlyDictionary<(string DatacenterId, int VmId), HealthClientRef> clients)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(clients);
        if (clients.Count == 0)
            return report;
        return report with
        {
            Findings = [.. report.Findings.Select(f => Tag(f, clients))],
            Sections = [.. report.Sections.Select(s => s with { Findings = [.. s.Findings.Select(f => Tag(f, clients))] })]
        };
    }

    /// <summary>The point with its customer: that of the VM of its link, otherwise the one common to all its items, otherwise that of each item.</summary>
    public static HealthFindingDto Tag(HealthFindingDto finding, IReadOnlyDictionary<(string DatacenterId, int VmId), HealthClientRef> clients)
    {
        ArgumentNullException.ThrowIfNull(finding);
        ArgumentNullException.ThrowIfNull(clients);
        var client = ClientOf(finding.Link, clients);
        if (client is null && finding.Items.Count > 0)
        {
            var owners = finding.Items.Select(i => ClientOf(i.Link, clients)).ToList();
            if (owners.All(o => o is not null) && owners.Select(o => o!.Code).Distinct(StringComparer.Ordinal).Count() == 1)
                client = owners[0];
        }

        if (client is not null)
            return finding with { ClientCode = client.Code, ClientName = client.Name };
        // Several customers: one badge per VM, each with its customer.
        if (!finding.Items.Any(i => ClientOf(i.Link, clients) is not null))
            return finding;
        return finding with
        {
            Items = [.. finding.Items.Select(i => ClientOf(i.Link, clients) is { } owner ? i with { ClientCode = owner.Code, ClientName = owner.Name } : i)]
        };
    }

    /// <summary>Datacenter (identifier, whether the address names it or not) and VM number of a VM page link ("/datacenters/paris/vms/104"), null for another link.</summary>
    public static (string DatacenterId, int VmId)? GuestOf(string? link)
    {
        if (string.IsNullOrEmpty(link) || GuestLink().Match(link) is not { Success: true } m)
            return null;
        var segment = Uri.UnescapeDataString(m.Groups["dc"].Value);
        return (RouteNames.DatacenterId(segment) ?? segment, int.Parse(m.Groups["id"].Value, NumberStyles.None, CultureInfo.InvariantCulture));
    }

    private static HealthClientRef? ClientOf(string? link, IReadOnlyDictionary<(string DatacenterId, int VmId), HealthClientRef> clients) =>
        GuestOf(link) is { } guest && clients.TryGetValue(guest, out var client) ? client : null;

    [GeneratedRegex(@"^/datacenters/(?<dc>[^/?#]+)/vms/(?<id>\d{1,9})(?:[/?#]|$)", RegexOptions.CultureInvariant)]
    private static partial Regex GuestLink();
}
