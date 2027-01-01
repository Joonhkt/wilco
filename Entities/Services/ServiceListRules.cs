using System.Net;
using Entities.Models;

namespace Entities.Services;

/// <summary>Sortable columns of the service list (Reports › Services, "List" display).</summary>
public enum ServiceListColumn
{
    Vm,
    Service,
    Port,
    Address
}

/// <summary>One row of the list: a service of a VM, and what it does in plain words (<paramref name="Role" />).</summary>
public sealed record ServiceListRow(string DatacenterId, string DatacenterName, GuestServicesDto Guest, GuestServiceDto Service, string Role);

/// <summary>The services of the same VM, written only once in the list: <paramref name="Rows" /> sorted by the chosen column.</summary>
public sealed record ServiceListGroup(string DatacenterId, GuestServicesDto Guest, IReadOnlyList<ServiceListRow> Rows);

/// <summary>
///     Service list (pure core, tested): one row per service, sorted by column. VM and
///     service by name (case ignored), port as a number, IP address in address order (10.0.42.9 before 10.0.42.10); on a tie, the VM
///     then the port.
/// </summary>
public static class ServiceListRules
{
    /// <summary>Key of the "Cards / List" choice kept for the person (interface preferences).</summary>
    public const string DisplayPreference = "services-display";

    /// <summary>Value kept for "List" ("Cards": nothing).</summary>
    public const string ListValue = "list";

    /// <summary>Key of the "Vulnerability severity" choice kept for the person.</summary>
    public const string SeverityPreference = "services-severity";

    /// <summary>Value kept when the severity is hidden (shown: nothing).</summary>
    public const string HiddenValue = "hidden";

    public static IReadOnlyList<ServiceListRow> Sort(IEnumerable<ServiceListRow> rows, ServiceListColumn column, bool descending)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var comparer = Comparer<ServiceListRow>.Create((a, b) =>
        {
            var main = column switch
            {
                ServiceListColumn.Service => string.Compare(a.Role, b.Role, StringComparison.OrdinalIgnoreCase),
                ServiceListColumn.Port => a.Service.Port.CompareTo(b.Service.Port),
                ServiceListColumn.Address => CompareAddress(a.Guest.Address, b.Guest.Address),
                _ => string.Compare(a.Guest.Name, b.Guest.Name, StringComparison.OrdinalIgnoreCase)
            };
            return descending ? -main : main;
        });
        return rows.OrderBy(r => r, comparer)
            .ThenBy(r => r.Guest.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.Service.Port)
            .ToList();
    }

    /// <summary>
    ///     Rows grouped by VM (the VM is written only once): the groups follow the VM order (by name, reversed when "VM" is
    ///     sorted descending), the services of each group follow the sorted column (the port when it is the VM column).
    /// </summary>
    public static IReadOnlyList<ServiceListGroup> Group(IEnumerable<ServiceListRow> rows, ServiceListColumn column, bool descending)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var inside = column == ServiceListColumn.Vm ? ServiceListColumn.Port : column;
        var groups = rows.GroupBy(r => (r.DatacenterId, r.Guest.VmId))
            .Select(g => new ServiceListGroup(g.Key.DatacenterId, g.First().Guest, Sort(g, inside, column != ServiceListColumn.Vm && descending)))
            .OrderBy(g => g.Guest.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(g => g.DatacenterId, StringComparer.Ordinal)
            .ThenBy(g => g.Guest.VmId)
            .ToList();
        if (column == ServiceListColumn.Vm && descending)
            groups.Reverse();
        return groups;
    }

    /// <summary>The service and its port written only once ("Partage NFS · 2049"); a name that already carries the port ("Port 34409") stays as is.</summary>
    public static string Label(ServiceListRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var port = row.Service.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return CarriesNumber(row.Role, port) ? row.Role : $"{row.Role} · {port}";
    }

    /// <summary>The text contains this whole number, not a longer one that contains it ("80" is not in "8080").</summary>
    private static bool CarriesNumber(string text, string number)
    {
        for (var at = text.IndexOf(number, StringComparison.Ordinal); at >= 0; at = text.IndexOf(number, at + 1, StringComparison.Ordinal))
        {
            var before = at == 0 || !char.IsDigit(text[at - 1]);
            var after = at + number.Length >= text.Length || !char.IsDigit(text[at + number.Length]);
            if (before && after)
                return true;
        }

        return false;
    }

    /// <summary>IP addresses in their order (IPv4 before IPv6, byte by byte); an unreadable or empty address comes after, by text.</summary>
    internal static int CompareAddress(string? a, string? b)
    {
        var left = IPAddress.TryParse(a, out var x) ? x : null;
        var right = IPAddress.TryParse(b, out var y) ? y : null;
        if (left is null || right is null)
            return left is not null ? -1 : right is not null ? 1 : string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
        var l = left.GetAddressBytes();
        var r = right.GetAddressBytes();
        if (l.Length != r.Length)
            return l.Length.CompareTo(r.Length);
        for (var i = 0; i < l.Length; i++)
        {
            if (l[i] != r[i])
                return l[i].CompareTo(r[i]);
        }

        return 0;
    }
}
