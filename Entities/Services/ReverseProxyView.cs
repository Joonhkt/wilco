using System.Text.Json.Serialization;
using Entities.Models;

namespace Entities.Services;

/// <summary>Certificate of a site (TLS column, "Certificate" filter): Let's Encrypt, HTTPS, No TLS.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReverseProxyTls>))]
public enum ReverseProxyTls
{
    LetsEncrypt,
    Https,
    None
}

/// <summary>Sort column of the list view.</summary>
public enum ReverseProxySort
{
    Site,
    Proxy,
    Target,
    Vm,
    Application,
    Tls,
    State
}

/// <summary>
///     One row of the list view (and one lane of the graph view): a site name, its proxy and its server. Sites grouped under an
///     application appear flat there; <see cref="Group" /> is the head site of the group.
/// </summary>
public sealed record ReverseProxyLine(
    string ProxyId,
    string ProxyName,
    string Host,
    IReadOnlyList<string> Targets,
    ReverseProxyTargetVmDto? Vm,
    string Application,
    ReverseProxyTls Tls,
    bool ApiOpen,
    ReverseProxySiteDto Group)
{
    private readonly string? _Key;

    /// <summary>
    ///     Stable key of a row (selection, @key): proxy, name, first server and application; <see cref="ReverseProxyView.Rows(ReverseProxyReadingDto)" />
    ///     adds a rank when two routes still share it (same name, same server), so that it stays unique.
    /// </summary>
    public string Key
    {
        get => _Key ?? BaseKey;
        init => _Key = value;
    }

    /// <summary>Key without the deduplication rank.</summary>
    public string BaseKey => $"{ProxyId}|{Host}|{(Targets.Count > 0 ? Targets[0] : "")}|{Application}";

    /// <summary>First destination server, empty if there is none.</summary>
    public string Target => Targets.Count > 0 ? Targets[0] : "";

    /// <summary>Site written by wilco (editable): its key; null for a hand-written site (read-only).</summary>
    public string? WilcoSite { get; init; }
}

/// <summary>A proxy in the list view: its group header and its rows (none if it needs configuring or has no site).</summary>
public sealed record ReverseProxyGroup(ReverseProxyReadingDto Reading, IReadOnlyList<ReverseProxyLine> Rows);

/// <summary>Graph and list views of the Reverse proxy page: flattening, search, sorting, grouping (pure core).</summary>
public static class ReverseProxyView
{
    private static readonly string[] _PublicNotes = ["public", "publique", "internet", "dmz", "externe", "external"];
    private static readonly string[] _InternalNotes = ["interne", "internal", "lan", "privé", "prive", "private", "intranet"];
    private static readonly string[] _InternalSuffixes = [".local", ".lan", ".internal", ".intra", ".corp", ".home", ".arpa", ".localdomain", ".localhost"];

    /// <summary>Certificate of a site: Let's Encrypt if the proxy has an ACME resolver, HTTPS otherwise, "No TLS" if the site is not on HTTPS.</summary>
    public static ReverseProxyTls TlsOf(bool siteTls, bool letsEncrypt) => !siteTls ? ReverseProxyTls.None : letsEncrypt ? ReverseProxyTls.LetsEncrypt : ReverseProxyTls.Https;

    /// <summary>Rows of a reading: each site, then the other names of its application, each with its server; nothing for an unreadable proxy.</summary>
    public static IReadOnlyList<ReverseProxyLine> Rows(ReverseProxyReadingDto reading)
    {
        ArgumentNullException.ThrowIfNull(reading);
        if (reading.State != ReverseProxyReadState.Read)
            return [];
        var rows = new List<ReverseProxyLine>();
        foreach (var site in reading.Sites)
        {
            rows.Add(Row(reading, site, site.Host, site.Targets, site.Tls) with { WilcoSite = site.WilcoSite });
            // Same server (same IP) as the head site: same VM.
            rows.AddRange(site.Members.Select(member => Row(reading, site, member.Host, member.Targets, member.Tls) with { WilcoSite = member.WilcoSite }));
        }

        // Two routes with the same name to the same server (HAProxy bk_app and bk_app_ssl, two Traefik routers with PathPrefix): rank added,
        // otherwise two identical @key values break the rendering.
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < rows.Count; i++)
        {
            var key = rows[i].BaseKey;
            var n = seen.GetValueOrDefault(key);
            seen[key] = n + 1;
            if (n > 0)
                rows[i] = rows[i] with { Key = $"{key}#{n}" };
        }

        return rows;
    }

    /// <summary>
    ///     Rows of the same wilco site on the same proxy as <paramref name="row" /> (its other names), including itself; alone for a hand-written
    ///     site. Removing or changing the target of a site affects all its names: they are ticked together (otherwise the window named only one).
    /// </summary>
    public static IReadOnlyList<ReverseProxyLine> SameSite(IReadOnlyList<ReverseProxyLine> all, ReverseProxyLine row)
    {
        ArgumentNullException.ThrowIfNull(all);
        ArgumentNullException.ThrowIfNull(row);
        if (row.WilcoSite is null)
            return [row];
        var same = all.Where(l => l.ProxyId == row.ProxyId && l.WilcoSite == row.WilcoSite).ToList();
        if (!same.Contains(row))
            same.Insert(0, row);
        return same;
    }

    /// <summary>Rows of the whole page, proxy after proxy.</summary>
    public static IReadOnlyList<ReverseProxyLine> Rows(ReverseProxyPageDto page)
    {
        ArgumentNullException.ThrowIfNull(page);
        return [.. page.Proxies.SelectMany(Rows)];
    }

    /// <summary>Proxy to configure: its configuration could not be read (HAProxy without SSH access, Traefik unreachable).</summary>
    public static bool NeedsSetup(ReverseProxyReadingDto reading)
    {
        ArgumentNullException.ThrowIfNull(reading);
        return reading.State != ReverseProxyReadState.Read;
    }

    /// <summary>
    ///     Proxies shown, in page order: single source of the graph and list views, so all the proxies,
    ///     including those to configure. Only list filters remove some: the proxy selection, then, when a row filter (search,
    ///     application, certificate) is active, those that have no matching row.
    /// </summary>
    public static IReadOnlyList<ReverseProxyGroup> Groups(ReverseProxyPageDto page, IReadOnlyList<ReverseProxyLine> shown, IReadOnlySet<string>? proxies = null, bool rowFilter = false)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(shown);
        return [.. page.Proxies
            .Where(p => proxies is not { Count: > 0 } || proxies.Contains(p.Proxy.Id))
            .Select(p => new ReverseProxyGroup(p, [.. shown.Where(r => r.ProxyId == p.Proxy.Id)]))
            .Where(g => g.Rows.Count > 0 || !rowFilter)];
    }

    /// <summary>Number of sites of a proxy, merged names included (what the collapsed groups threshold compares).</summary>
    public static int SiteCount(ReverseProxyReadingDto reading)
    {
        ArgumentNullException.ThrowIfNull(reading);
        return reading.Sites.Sum(s => 1 + Math.Max(s.Members.Count, s.Others.Count));
    }

    /// <summary>Above the threshold, application groups are collapsed and the flow scrolls within its window.</summary>
    public static bool IsLarge(ReverseProxyReadingDto reading, int collapseAbove) => SiteCount(reading) > Math.Max(1, collapseAbove);

    /// <summary>Proxies to fix: open API, unreadable configuration, or an old file to put back by hand.</summary>
    public static int ToFix(ReverseProxyPageDto page)
    {
        ArgumentNullException.ThrowIfNull(page);
        return page.Proxies.Count(p => p.ApiOpen || p.State != ReverseProxyReadState.Read || p.Error is { Length: > 0 });
    }

    /// <summary>
    ///     Entry of the flow: Internet or internal network. The word noted on the proxy ("public", "internal") first; otherwise Internet as soon
    ///     as a site has a public name (not in .local, .lan, .internal).
    /// </summary>
    public static bool IsPublic(ReverseProxyReadingDto reading)
    {
        ArgumentNullException.ThrowIfNull(reading);
        var note = (reading.Proxy.Note ?? "").ToLowerInvariant();
        var words = note.Split([' ', ',', ';', '/', '-', '·'], StringSplitOptions.RemoveEmptyEntries);
        if (words.Any(w => _InternalNotes.Contains(w, StringComparer.Ordinal)))
            return false;
        if (words.Any(w => _PublicNotes.Contains(w, StringComparer.Ordinal)))
            return true;
        var names = reading.Domains.Concat(reading.Sites.Select(s => s.Host)).Select(n => n.Trim().TrimEnd('.').ToLowerInvariant()).Where(n => n.Length > 0).ToList();
        return names.Any(n => n.Contains('.', StringComparison.Ordinal) && !_InternalSuffixes.Any(x => n.EndsWith(x, StringComparison.Ordinal)) && !IsAddress(n));
    }

    /// <summary>Free search: site name, server (IP:port), VM, application or proxy, case-insensitive.</summary>
    public static bool Matches(ReverseProxyLine row, string? search)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (string.IsNullOrWhiteSpace(search))
            return true;
        var words = search.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var text = string.Join(' ', [row.Host, .. row.Targets, row.Vm?.Name ?? "", row.Application, row.ProxyName]);
        return words.All(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Sorting of the list view; on a tie, by site name then server. Servers and addresses in numeric order (10.0.0.9 before 10.0.0.10).</summary>
    public static IReadOnlyList<ReverseProxyLine> Sort(IEnumerable<ReverseProxyLine> rows, ReverseProxySort sort, bool descending)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var comparer = Comparer<ReverseProxyLine>.Create((a, b) =>
        {
            var c = Compare(a, b, sort);
            if (descending)
                c = -c;
            return c != 0 ? c : Compare(a, b, ReverseProxySort.Site) is var s && s != 0 ? s : Natural(a.Target, b.Target);
        });
        return [.. rows.Order(comparer)];
    }

    /// <summary>Distinct applications (counter "40 sites, 16 applications").</summary>
    public static int ApplicationCount(IEnumerable<ReverseProxyLine> rows) =>
        rows.Select(r => r.Application).Where(a => a.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Count();

    /// <summary>"Natural" comparison: runs of digits compared as numbers.</summary>
    public static int Natural(string? a, string? b)
    {
        a ??= "";
        b ??= "";
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsAsciiDigit(a[i]) && char.IsAsciiDigit(b[j]))
            {
                var si = i;
                var sj = j;
                while (i < a.Length && char.IsAsciiDigit(a[i]))
                    i++;
                while (j < b.Length && char.IsAsciiDigit(b[j]))
                    j++;
                var na = a[si..i].TrimStart('0');
                var nb = b[sj..j].TrimStart('0');
                var c = na.Length != nb.Length ? na.Length.CompareTo(nb.Length) : string.CompareOrdinal(na, nb);
                if (c != 0)
                    return c;
                continue;
            }

            var d = char.ToLowerInvariant(a[i]).CompareTo(char.ToLowerInvariant(b[j]));
            if (d != 0)
                return d;
            i++;
            j++;
        }

        return (a.Length - i).CompareTo(b.Length - j);
    }

    private static int Compare(ReverseProxyLine a, ReverseProxyLine b, ReverseProxySort sort) => sort switch
    {
        ReverseProxySort.Site => Natural(SortHost(a.Host), SortHost(b.Host)),
        ReverseProxySort.Proxy => Natural(a.ProxyName, b.ProxyName),
        ReverseProxySort.Target => Natural(a.Target, b.Target),
        // Without VM last.
        ReverseProxySort.Vm => (a.Vm is null).CompareTo(b.Vm is null) is var n && n != 0 ? n : Natural(a.Vm?.Name, b.Vm?.Name),
        ReverseProxySort.Application => Natural(a.Application, b.Application),
        ReverseProxySort.Tls => a.Tls.CompareTo(b.Tls),
        ReverseProxySort.State => b.ApiOpen.CompareTo(a.ApiOpen),
        _ => 0
    };

    // The default server (empty name) after the others.
    private static string SortHost(string host) => host.Length == 0 ? "￿" : host;

    private static bool IsAddress(string name) => System.Net.IPAddress.TryParse(name, out _);

    private static ReverseProxyLine Row(ReverseProxyReadingDto reading, ReverseProxySiteDto site, string host, IReadOnlyList<string> targets, bool tls) =>
        new(reading.Proxy.Id, reading.Proxy.Name, host, targets, site.TargetVm, site.Application, TlsOf(tls, reading.LetsEncrypt), reading.ApiOpen, site);
}
