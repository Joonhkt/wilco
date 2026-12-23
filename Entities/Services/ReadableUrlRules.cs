using System.Globalization;
using Entities.Localization;

namespace Entities.Services;

/// <summary>Object targeted by a readable address.</summary>
public enum ReadableKind
{
    /// <summary>"/paris/vm/compta2": page of a VM or an LXC (name or number).</summary>
    Guest,

    /// <summary>"/paris/host/pve2": page of a node.</summary>
    Host,

    /// <summary>"/paris/inventory": inventory of the datacenter.</summary>
    Inventory
}

/// <summary>Split readable address: datacenter, object and its name, requested action ("?shutdown"), tab.</summary>
public sealed record ReadableUrl(string Datacenter, ReadableKind Kind, string? Name, string? Action, string? Tab, bool Stats = false);

/// <summary>
///     Readable addresses, in English, per object (pure core, tested): "/paris/vm/compta2", "/paris/host/pve2", "/paris/inventory",
///     with an action "?shutdown" ("?reboot", "?start", "?stop") that opens its confirmation. The datacenter is named by its name in
///     lowercase without accents ("paris-nord"), its identifier or its number; the VM by its name or its number.
/// </summary>
public static class ReadableUrlRules
{
    /// <summary>Actions accepted in the address of a VM: each opens the confirmation of the same button of the page.</summary>
    public static readonly IReadOnlyList<string> Actions = ["shutdown", "reboot", "start", "stop"];

    /// <summary>"Paris Nord" → "paris-nord": lowercase, accents removed, any other character becomes a dash.</summary>
    public static string Slug(string? name) => TextFold.Slug(name);

    /// <summary>
    ///     Splits the path and query of a readable address; null if it is not one. The action is a key without value
    ///     ("?shutdown") or "do=shutdown"; the tab, "tab=…".
    /// </summary>
    public static ReadableUrl? Parse(string? pathAndQuery)
    {
        var (path, query) = Split(pathAndQuery ?? "");
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToArray();
        // "vm", "host", "inventory" whatever the case ("/Labo/INVENTORY").
        if (parts.Length >= 2)
            parts[1] = parts[1].ToLowerInvariant();
        var keys = query.Split('&', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=', 2)).ToList();
        var action = keys.Select(k => k.Length == 1 ? k[0] : k[0] == "do" ? k[1] : null).FirstOrDefault(a => a is not null && Actions.Contains(a.ToLowerInvariant()))
            ?.ToLowerInvariant();
        var tab = keys.FirstOrDefault(k => k is ["tab", _])?[1];
        return parts switch
        {
            [var dc, "vm", var name] => new ReadableUrl(dc, ReadableKind.Guest, name, action, tab),
            [var dc, "host", var name] => new ReadableUrl(dc, ReadableKind.Host, name, null, tab),
            [var dc, "vm", var name, var stats] when stats.Equals("stats", StringComparison.OrdinalIgnoreCase) => new ReadableUrl(dc, ReadableKind.Guest, name, null, null, true),
            [var dc, "host", var name, var stats] when stats.Equals("stats", StringComparison.OrdinalIgnoreCase) => new ReadableUrl(dc, ReadableKind.Host, name, null, null, true),
            [var dc, "inventory"] => new ReadableUrl(dc, ReadableKind.Inventory, null, null, null),
            _ => null
        };
    }

    /// <summary>Targeted datacenter: by its name (as <see cref="Slug" />), its identifier or its number; null if none or several.</summary>
    public static string? FindDatacenter(IEnumerable<(string Id, string Name, int Number)> datacenters, string token)
    {
        ArgumentNullException.ThrowIfNull(datacenters);
        var list = datacenters.ToList();
        var slug = Slug(token);
        var found = list.Where(d => d.Id == token).Select(d => d.Id).ToList();
        if (found.Count == 0)
            found = [.. list.Where(d => Slug(d.Name) == slug && slug.Length > 0).Select(d => d.Id)];
        if (found.Count == 0 && int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            found = [.. list.Where(d => d.Number == number).Select(d => d.Id)];
        return found.Count == 1 ? found[0] : null;
    }

    /// <summary>Targeted VM: its number, otherwise its name (as <see cref="Slug" />); null if none or several.</summary>
    public static int? FindGuest(IEnumerable<(int VmId, string Name)> guests, string token)
    {
        ArgumentNullException.ThrowIfNull(guests);
        var list = guests.ToList();
        if (int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out var vmId))
            return list.Any(g => g.VmId == vmId) ? vmId : null;
        var slug = Slug(token);
        var found = list.Where(g => string.Equals(g.Name, token, StringComparison.OrdinalIgnoreCase)).Select(g => g.VmId).Distinct().ToList();
        if (found.Count == 0)
            found = [.. list.Where(g => slug.Length > 0 && Slug(g.Name) == slug).Select(g => g.VmId).Distinct()];
        return found.Count == 1 ? found[0] : null;
    }

    /// <summary>Numbers of the VMs that carry this name (to offer them when there are several).</summary>
    public static IReadOnlyList<int> Twins(IEnumerable<(int VmId, string Name)> guests, string token)
    {
        ArgumentNullException.ThrowIfNull(guests);
        var slug = Slug(token);
        return [.. guests.Where(g => string.Equals(g.Name, token, StringComparison.OrdinalIgnoreCase) || (slug.Length > 0 && Slug(g.Name) == slug))
            .Select(g => g.VmId).Distinct().Order()];
    }

    /// <summary>Targeted node, whatever the case; null if it does not exist.</summary>
    public static string? FindNode(IReadOnlyCollection<string> nodes, string token)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        return nodes.FirstOrDefault(n => n == token) ?? nodes.FirstOrDefault(n => string.Equals(n, token, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Readable address of a VM: "/paris/vm/compta2".</summary>
    public static string Guest(string datacenterName, string guestName) => $"/{Slug(datacenterName)}/vm/{Uri.EscapeDataString(guestName)}";

    /// <summary>Readable address of a node: "/paris/host/pve2".</summary>
    public static string Host(string datacenterName, string node) => $"/{Slug(datacenterName)}/host/{Uri.EscapeDataString(node)}";

    private static (string Path, string Query) Split(string value)
    {
        var hash = value.IndexOf('#', StringComparison.Ordinal);
        if (hash >= 0)
            value = value[..hash];
        var mark = value.IndexOf('?', StringComparison.Ordinal);
        return mark < 0 ? (value, "") : (value[..mark], value[(mark + 1)..]);
    }
}
