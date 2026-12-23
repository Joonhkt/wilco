using Entities.Models;

namespace Entities.Services;

/// <summary>What the core knows about an enrolled remote connector: enough to draw its component, read without writing anything.</summary>
public sealed record EtatConnecteurFaits(
    string Id,
    string Nom,
    IReadOnlyList<string> Datacenters,
    bool Connecte,
    string? Version,
    DateTimeOffset? ConnecteDepuis,
    DateTimeOffset? DernierContact,
    DateTimeOffset? CertificatExpire,
    string? Adresse,
    EtatMiseAJourDto? MiseAJour = null);

/// <summary>
///     Diagram of the wilco status with N connectors: one component per enrolled connector (0, 1, 3, 6…), arranged without overlap
///     under the core, the diagram widening with their number.
/// </summary>
public static class EtatWilcoSchema
{
    public const int ConnectorWidth = 196;
    public const int ConnectorHeight = 86;
    public const int Gap = 22;
    public const int BaseWidth = 860;
    public const int RowY = 390;

    /// <summary>Approximate width of a character of the secondary text of a component (0.75 rem = 12 px), in px.</summary>
    private const double CharWidth = 6.6;

    /// <summary>Inner margin of a component (left + right), in px.</summary>
    private const int PiecePadding = 28;

    /// <summary>
    ///     Lines of the "version · ping · uptime" text of a component of width <paramref name="width" />: a single one if it fits in the component;
    ///     otherwise cut at the last "·" separator that keeps each line in the frame (an SVG text does not wrap by itself).
    /// </summary>
    public static IReadOnlyList<string> FactLines(string text, int width)
    {
        var capacity = (int)((width - PiecePadding) / CharWidth);
        if (text.Length <= capacity)
            return [text];
        var parts = text.Split(" · ");
        var lines = new List<string>();
        var current = "";
        foreach (var part in parts)
        {
            var next = current.Length == 0 ? part : current + " · " + part;
            if (current.Length > 0 && next.Length > capacity)
            {
                lines.Add(current);
                current = part;
            }
            else
                current = next;
        }

        lines.Add(current);
        return lines;
    }

    /// <summary>Diagram width, top offset (centered in the base 860) and abscissa of the connectors row.</summary>
    public static (int Width, int Ox, int RowX0) Of(int connectors)
    {
        var row = connectors * ConnectorWidth + Math.Max(0, connectors - 1) * Gap;
        var width = Math.Max(BaseWidth, row + 10);
        return (width, (width - BaseWidth) / 2, (width - row) / 2);
    }

    /// <summary>Rectangle of each connector, from left to right.</summary>
    public static IReadOnlyList<(int X, int Y, int W, int H)> ConnectorBoxes(int connectors)
    {
        var (_, _, x0) = Of(connectors);
        return [.. Enumerable.Range(0, connectors).Select(i => (x0 + i * (ConnectorWidth + Gap), RowY, ConnectorWidth, ConnectorHeight))];
    }

    /// <summary>One component per enrolled connector, sorted by name: the name chosen at enrollment, its datacenters, the version, the age of the tunnel and its state.</summary>
    public static IReadOnlyList<EtatPieceDto> ConnectorPieces(IEnumerable<EtatConnecteurFaits> connectors, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(connectors);
        return
        [
            .. connectors.OrderBy(c => c.Nom, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Id, StringComparer.Ordinal).Select(c => new EtatPieceDto
            {
                Id = "connector:" + c.Id, Kind = EtatPieceKind.Connector, Name = c.Nom.Length > 0 ? c.Nom : c.Id,
                Level = EtatWilcoRules.LinkLevel(c.Connecte, null, long.MaxValue), Version = c.Version,
                UptimeSeconds = c.Connecte && c.ConnecteDepuis is { } since ? (long)(now - since).TotalSeconds : null,
                LastContact = c.Connecte ? now : c.DernierContact, CertificateExpires = c.CertificatExpire, Address = c.Adresse,
                Datacenters = [.. c.Datacenters.Order(StringComparer.OrdinalIgnoreCase)], Update = c.MiseAJour
            })
        ];
    }

    /// <summary>Datacenters fitting in a component: "prod-a, prod-b", or "prod-a +2" beyond <paramref name="shown" />; empty if there are none.</summary>
    public static string DatacentersText(IReadOnlyList<string> datacenters, int shown = 2)
    {
        ArgumentNullException.ThrowIfNull(datacenters);
        return datacenters.Count <= shown ? string.Join(", ", datacenters) : string.Join(", ", datacenters.Take(shown)) + " +" + (datacenters.Count - shown);
    }
}
