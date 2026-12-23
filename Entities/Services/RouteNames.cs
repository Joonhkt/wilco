using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Table of address names for one kind of endpoint (pure core, tested): identifier ↔ lowercase name without accents
///     (<see cref="ReadableUrlRules.Slug" />). A name carried by two endpoints, empty, or equal to an identifier is not kept: their
///     address keeps the identifier.
/// </summary>
public sealed class RouteNameTable
{
    public static readonly RouteNameTable Empty = new(new Dictionary<string, string>(StringComparer.Ordinal));

    private readonly IReadOnlyDictionary<string, string> _Names;
    private readonly Dictionary<string, string> _Slugs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _Ids = new(StringComparer.Ordinal);

    private RouteNameTable(IReadOnlyDictionary<string, string> names)
    {
        _Names = names;
        var unique = names
            .Select(n => (Id: n.Key, Slug: ReadableUrlRules.Slug(n.Value)))
            .Where(n => n.Slug.Length > 0 && !names.ContainsKey(n.Slug))
            .GroupBy(n => n.Slug, StringComparer.Ordinal)
            .Where(g => g.Count() == 1)
            .Select(g => g.Single());
        foreach (var (id, slug) in unique)
        {
            _Slugs[id] = slug;
            _Ids[slug] = id;
        }
    }

    /// <summary>
    ///     Table of a list reloaded in full: it replaces the previous one, a deleted endpoint does not stay in it (a datacenter
    ///     recreated under the same name gets its address name back, a renaming frees the old name).
    /// </summary>
    public static RouteNameTable Of(IEnumerable<(string Id, string Name)> endpoints)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (id, name) in endpoints)
        {
            if (!string.IsNullOrEmpty(id))
                names[id] = name;
        }

        return new RouteNameTable(names);
    }

    /// <summary>
    ///     Table enriched by a partial list (that of a person's scope): the reloaded endpoints take their name; an old one
    ///     that is not reloaded stays, unless it carries the address name of a reloaded one (deleted then recreated under the same name: no more
    ///     ghost entry that would make the name ambiguous).
    /// </summary>
    public RouteNameTable With(IEnumerable<(string Id, string Name)> endpoints)
    {
        var read = Of(endpoints)._Names;
        var slugs = read.Values.Select(ReadableUrlRules.Slug).Where(slug => slug.Length > 0).ToHashSet(StringComparer.Ordinal);
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (id, name) in _Names.Where(n => !read.ContainsKey(n.Key) && !slugs.Contains(ReadableUrlRules.Slug(n.Value))))
            names[id] = name;
        foreach (var (id, name) in read)
            names[id] = name;
        return new RouteNameTable(names);
    }

    /// <summary>Address segment of an endpoint: its name if it is safe, its identifier otherwise.</summary>
    public string Segment(string id) => _Slugs.GetValueOrDefault(id) ?? id;

    /// <summary>Identifier targeted by an address segment (name or identifier); null if the table does not know it.</summary>
    public string? IdOf(string? segment) =>
        string.IsNullOrEmpty(segment) ? null
        : _Ids.TryGetValue(segment.ToLowerInvariant(), out var id) ? id
        : _Names.ContainsKey(segment) ? segment
        : null;
}

/// <summary>
///     Address names of datacenters and PBS servers: "/datacenters/dc-a" instead of "/datacenters/d4cad791…". Names are not
///     a secret and apply to everyone: the table is shared by the process, replaced at each reading of the list (API and
///     front end). An address by identifier always remains valid.
/// </summary>
public static class RouteNames
{
    private static RouteNameTable _Datacenters = RouteNameTable.Empty;
    private static RouteNameTable _Pbs = RouteNameTable.Empty;

    /// <summary>
    ///     False for integration tests: several APIs run there together with the same datacenter names, a shared table would make
    ///     links depend on the order of the tests (they keep the identifier).
    /// </summary>
    public static bool Enabled { get; set; } = true;

    /// <summary>
    ///     Endpoints read (datacenters or PBS servers): a complete list (<paramref name="complete" />, that of the database on the API side) replaces
    ///     the table; a list reduced to a person's scope (front end side) enriches it without erasing what it does not see.
    /// </summary>
    public static void Remember(EndpointKind kind, IEnumerable<(string Id, string Name)> endpoints, bool complete)
    {
        if (!Enabled)
            return;
        if (kind == EndpointKind.Pbs)
            _Pbs = complete ? RouteNameTable.Of(endpoints) : _Pbs.With(endpoints);
        else
            _Datacenters = complete ? RouteNameTable.Of(endpoints) : _Datacenters.With(endpoints);
    }

    /// <summary>Address segment of a datacenter: its name, otherwise its identifier.</summary>
    public static string Datacenter(string id) => _Datacenters.Segment(id);

    /// <summary>Identifier of a datacenter from the address (name or identifier); null if unknown.</summary>
    public static string? DatacenterId(string? segment) => _Datacenters.IdOf(segment);

    /// <summary>
    ///     Address "/datacenters/1/ceph?…" (the No. from the header) rewritten with the datacenter name ("/datacenters/labo/ceph?…"): same end
    ///     of address; null if the address is not "/datacenters/<paramref name="number" />…".
    /// </summary>
    public static string? DatacenterUrlWithName(string pathAndQuery, string number, string name)
    {
        ArgumentNullException.ThrowIfNull(pathAndQuery);
        var head = "/datacenters/" + number;
        if (!pathAndQuery.StartsWith(head, StringComparison.Ordinal) || (pathAndQuery.Length > head.Length && pathAndQuery[head.Length] is not ('/' or '?' or '#')))
            return null;
        return "/datacenters/" + Uri.EscapeDataString(name) + pathAndQuery[head.Length..];
    }

    /// <summary>Address segment of a PBS server: its name, otherwise its identifier.</summary>
    public static string Pbs(string id) => _Pbs.Segment(id);

    /// <summary>Identifier of a PBS server from the address (name or identifier); null if unknown.</summary>
    public static string? PbsId(string? segment) => _Pbs.IdOf(segment);

    /// <summary>
    ///     Identifier of the server whose "No." (the one in its page header) is this address segment: "/pbs/1" opens server No. 1; null
    ///     if the segment is not an integer or if no server has this number.
    /// </summary>
    public static string? IdByNumber(IEnumerable<DatacenterDto> servers, string? segment)
    {
        ArgumentNullException.ThrowIfNull(servers);
        if (!int.TryParse(segment, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number) || number <= 0)
            return null;
        return servers.FirstOrDefault(s => s.Number == number)?.Id;
    }
}
