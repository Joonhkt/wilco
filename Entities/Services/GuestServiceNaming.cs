using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Named services: web page title, databases read in the server or the container variable, Docker container and image of a published
///     port; unpublished container ports added as internal services. Pure core, tested.
/// </summary>
public static class GuestServiceNaming
{
    private sealed record ImageService(GuestServiceKind Kind, GuestServiceFamily Family, string Name);

    // Image name (without repository or version) → service: it wins over the port and over "docker-proxy".
    private static readonly Entities.Localization.PerLanguage<IReadOnlyDictionary<string, ImageService>> _Images = new(() => new Dictionary<string, ImageService>(StringComparer.OrdinalIgnoreCase)
    {
        ["postgres"] = new(GuestServiceKind.Database, GuestServiceFamily.Data, "PostgreSQL"),
        ["postgis"] = new(GuestServiceKind.Database, GuestServiceFamily.Data, "PostgreSQL"),
        ["mysql"] = new(GuestServiceKind.Database, GuestServiceFamily.Data, "MySQL"),
        ["mariadb"] = new(GuestServiceKind.Database, GuestServiceFamily.Data, "MariaDB"),
        ["redis"] = new(GuestServiceKind.Database, GuestServiceFamily.Data, "Redis"),
        ["valkey"] = new(GuestServiceKind.Database, GuestServiceFamily.Data, "Valkey"),
        ["mongo"] = new(GuestServiceKind.Database, GuestServiceFamily.Data, "MongoDB"),
        ["mssql-server"] = new(GuestServiceKind.Database, GuestServiceFamily.Data, "SQL Server"),
        ["elasticsearch"] = new(GuestServiceKind.Database, GuestServiceFamily.Data, "Elasticsearch"),
        ["memcached"] = new(GuestServiceKind.Database, GuestServiceFamily.Data, "Memcached"),
        ["rabbitmq"] = new(GuestServiceKind.Other, GuestServiceFamily.Other, "RabbitMQ"),
        ["nginx"] = new(GuestServiceKind.Web, GuestServiceFamily.Web, "nginx"),
        ["httpd"] = new(GuestServiceKind.Web, GuestServiceFamily.Web, "Apache"),
        ["caddy"] = new(GuestServiceKind.Web, GuestServiceFamily.Web, "Caddy"),
        ["traefik"] = new(GuestServiceKind.Web, GuestServiceFamily.Web, "Traefik"),
        ["grafana"] = new(GuestServiceKind.Web, GuestServiceFamily.Web, "Grafana"),
        ["prometheus"] = new(GuestServiceKind.Web, GuestServiceFamily.Web, "Prometheus"),
        ["guacamole"] = new(GuestServiceKind.Web, GuestServiceFamily.Web, "Apache Guacamole"),
        ["guacd"] = new(GuestServiceKind.Other, GuestServiceFamily.Remote, Messages.Services_RdpGateway)
    });

    /// <summary>
    ///     Services read, named: web title (port), databases (server of the VM, or variable of the container holding the port), container and
    ///     image; then the unpublished ports of the containers (internal), in display order.
    /// </summary>
    public static IReadOnlyList<GuestServiceDto> Name(IReadOnlyList<GuestServiceDto> services, GuestProbe probe)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(probe);
        var named = services.Select(s => Named(s, probe)).ToList();
        foreach (var container in probe.Containers)
        {
            foreach (var port in container.Ports.Where(p => p.HostPort is null))
            {
                var image = ByImage(container.Image);
                var byPort = GuestServiceRules.Describe(null, new GuestListener(port.ContainerPort, "", null));
                var kind = image?.Kind ?? byPort.Kind;
                named.Add(new GuestServiceDto
                {
                    Port = port.ContainerPort, Kind = kind, Family = image?.Family ?? byPort.Family, Name = image?.Name ?? container.Name,
                    Protocol = kind == GuestServiceKind.Web ? GuestServiceRules.TriesHttps(port.ContainerPort) ? "HTTPS" : "HTTP" : byPort.Protocol,
                    Container = container.Name, Image = container.Image, Internal = true, Databases = container.Databases
                });
            }
        }

        return GuestServiceRules.Order(named);
    }

    /// <summary>
    ///     Name of a website: the title of its page (title tag read by the probe), otherwise the container holding the port; null for another
    ///     service, or without either one ("Website").
    /// </summary>
    public static string? WebName(GuestServiceDto service)
    {
        ArgumentNullException.ThrowIfNull(service);
        if (service.Kind != GuestServiceKind.Web)
            return null;
        return !string.IsNullOrWhiteSpace(service.Title) ? service.Title : string.IsNullOrWhiteSpace(service.Container) ? null : service.Container;
    }

    /// <summary>Main text of a service: page title, "Databases: crm, rh", otherwise its name.</summary>
    public static string Label(GuestServiceDto service)
    {
        ArgumentNullException.ThrowIfNull(service);
        if (!string.IsNullOrEmpty(service.Title))
            return service.Title;
        return service.Databases.Count switch
        {
            0 => Text.T(service.Name),
            1 => string.Format(CultureInfo.CurrentCulture, Messages.Services_Database, service.Databases[0]),
            _ => string.Format(CultureInfo.CurrentCulture, Messages.Services_Databases, string.Join(", ", service.Databases))
        };
    }

    /// <summary>
    ///     Line under the main text: container, image, then the service ("container guacamole · guacamole/guacamole:1.5.5 · HTTP 8080");
    ///     without a container, the program and the port ("nginx · 80").
    /// </summary>
    public static string Sub(GuestServiceDto service)
    {
        ArgumentNullException.ThrowIfNull(service);
        var port = service.Port.ToString(CultureInfo.InvariantCulture);
        var main = string.Join(' ', new[] { service.Protocol, port }.Where(t => !string.IsNullOrEmpty(t)));
        if (service.Container is { } container)
            return string.Join(" · ", new[] { string.Format(CultureInfo.CurrentCulture, Messages.Services_Container, container), service.Image, main }
                .Where(t => !string.IsNullOrEmpty(t)));
        var label = Label(service);
        var shown = Text.T(service.Name);
        var name = label == shown ? service.Detail : shown;
        return string.Join(" · ", new[] { name, main }.Where(t => !string.IsNullOrEmpty(t)));
    }

    /// <summary>Service of an image ("postgres:16", "guacamole/guacd:1.5.5", "docker.io/library/nginx"); null if it is unknown.</summary>
    private static ImageService? ByImage(string? image)
    {
        var name = (image ?? "").Split('@')[0];
        var slash = name.LastIndexOf('/');
        name = slash >= 0 ? name[(slash + 1)..] : name;
        var colon = name.IndexOf(':', StringComparison.Ordinal);
        name = colon >= 0 ? name[..colon] : name;
        return _Images.Value.GetValueOrDefault(name);
    }

    private static GuestServiceDto Named(GuestServiceDto service, GuestProbe probe)
    {
        var container = probe.Containers.FirstOrDefault(c => c.Ports.Any(p => p.HostPort == service.Port));
        var image = container is null ? null : ByImage(container.Image);
        var named = service with
        {
            Title = probe.Titles.GetValueOrDefault(service.Port) ?? service.Title,
            Container = container?.Name,
            Image = container?.Image,
            Name = image?.Name ?? (container is not null && service.Detail == "docker-proxy" ? container.Name : service.Name),
            Detail = container is not null ? null : service.Detail
        };
        // Kind given by the image (postgres published on 15432, nginx on 8081): "to check", protocol and link follow the new kind.
        if (image is not null && named.Kind != image.Kind && image.Kind != GuestServiceKind.Other)
        {
            var web = image.Kind == GuestServiceKind.Web;
            named = named with
            {
                Kind = image.Kind, Family = image.Family, Review = image.Family == GuestServiceFamily.Data && named.AllInterfaces,
                Protocol = web ? GuestServiceRules.TriesHttps(named.Port) ? "HTTPS" : "HTTP" : null, Url = web ? named.Url : null
            };
        }
        var databases = container is { Databases.Count: > 0 }
            ? container.Databases
            : named.Name switch
            {
                "PostgreSQL" when container is null => [.. probe.Databases.Where(d => d.Engine == "pg").Select(d => d.Name)],
                "MySQL" or "MariaDB" when container is null => [.. probe.Databases.Where(d => d.Engine == "mysql").Select(d => d.Name)],
                _ => (IReadOnlyList<string>)[]
            };
        return named with { Databases = databases };
    }
}
